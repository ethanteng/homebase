using System.Diagnostics;
using System.Text.RegularExpressions;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MimeKit;
using MimeKit.Utils;

namespace MailSpike;

static partial class Commands
{
    /// <summary>Google's published limit on what IMAP may download from one Gmail account in a day.</summary>
    const long GmailImapBytesPerDay = 2500L * 1024 * 1024;

    static readonly (FolderAttributes Flag, string Name)[] SpecialFolders =
    [
        (FolderAttributes.Sent, "Sent"),
        (FolderAttributes.Drafts, "Drafts"),
        (FolderAttributes.Archive, "Archive"),
        (FolderAttributes.All, "All mail"),
        (FolderAttributes.Junk, "Junk"),
        (FolderAttributes.Trash, "Trash"),
        (FolderAttributes.Flagged, "Flagged"),
        (FolderAttributes.Important, "Important"),
    ];

    public static async Task<int> Check(Account account, Options options)
    {
        using var imap = Mail.NewImap(options);
        if (!await Mail.Connect(imap, account) || !await Mail.SignIn(imap, account, "to read mail"))
            return Report.Finish();

        await Report.Step("See what the IMAP server supports, signed in", () => DescribeImap(imap));

        IList<IMailFolder> folders = [];
        await Report.Step("List the folders, with how many messages each holds", async () =>
        {
            folders = await imap.GetFoldersAsync(imap.PersonalNamespaces[0], StatusItems.Count | StatusItems.Unread, subscribedOnly: false);
            DescribeFolders(imap, folders, options.Show);
        });

        var inbox = imap.Inbox;
        await Report.Step("Open the inbox read-only, so nothing is marked as read", async () =>
        {
            await inbox.OpenAsync(FolderAccess.ReadOnly);
            Report.Line($"{inbox.Count:N0} messages. UIDVALIDITY {inbox.UidValidity}, next UID {inbox.UidNext?.Id}" +
                        (imap.Capabilities.Contains(ImapCapability.CondStore) ? $", HIGHESTMODSEQ {inbox.HighestModSeq}" : "") + ".");
        });

        IList<IMessageSummary> newest = [];
        if (inbox.IsOpen && inbox.Count > 0)
        {
            var count = Math.Min(options.Count ?? 10, inbox.Count);
            await Report.Step($"Read the details of the newest {count}", async () =>
            {
                newest = await FetchNewest(imap, inbox, count);
                DescribeSummaries(imap, newest, options.Show);
                EstimateFirstCopy(newest, folders, account, options.Show);
            });
        }

        if (newest.Count > 0)
        {
            await Report.Step("Open the newest one whole", async () =>
            {
                using var message = await inbox.GetMessageAsync(newest[^1].UniqueId);
                DescribeMessage(message, newest[^1], options.Show);
            });
        }

        await Mail.Quietly(() => imap.DisconnectAsync(quit: true));

        using var smtp = Mail.NewSmtp(options);
        if (await Mail.Connect(smtp, account))
        {
            await Mail.SignIn(smtp, account, "to send (nothing is sent)");
            await Mail.Quietly(() => smtp.DisconnectAsync(quit: true));
        }

        return Report.Finish();
    }

    public static async Task<int> Watch(Account account, Options options)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(options.Minutes));
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };

        var imap = Mail.NewImap(options);
        try
        {
            if (!await Mail.Connect(imap, account) || !await Mail.SignIn(imap, account, "to read mail"))
                return Report.Finish();

            var label = FolderLabel(options);
            IMailFolder folder = imap.Inbox;
            if (!await Report.Step($"Open {label} read-only", async () =>
                {
                    folder = await FindFolder(imap, options.Folder);
                    await folder.OpenAsync(FolderAccess.ReadOnly);
                    Report.Line($"{Report.Count(folder.Count, "message", "messages")} in it now.");
                }))
            {
                return Report.Finish();
            }

            var idle = imap.Capabilities.Contains(ImapCapability.Idle);
            Console.WriteLine();
            Console.WriteLine($"Waiting up to {options.Minutes:0.#} minute{(options.Minutes == 1 ? "" : "s")} for new mail in {label}. " +
                              (idle
                                  ? "The server should say when some arrives (IDLE); it's also asked outright every 2 minutes, and at the end."
                                  : "The server has no IDLE, so it's asked every 30 seconds.") +
                              " Send something. Ctrl+C stops sooner.");

            var clock = Stopwatch.StartNew();
            var started = folder.Count;
            var validity = folder.UidValidity;
            var lastUid = await NewestUid(folder);
            var told = 0;
            var asked = 0;
            var drops = 0;

            // By UID, not by count: an arrival and a removal told together (Bridge passes on Proton's changes in
            // batches) leave the count where it was. Not cancelled by the deadline, so a message noticed as the
            // time runs out is still fetched and counted.
            async Task ReportArrivals(bool pushed)
            {
                if (folder.Count == 0) return;
                // "n:*" always answers with the newest message, even an old one, so only UIDs above lastUid count.
                var fresh = (await folder.FetchAsync(new UniqueIdRange(new UniqueId(lastUid + 1), UniqueId.MaxValue),
                        new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope)))
                    .Where(summary => summary.UniqueId.Id > lastUid)
                    .OrderBy(summary => summary.UniqueId.Id)
                    .ToList();
                foreach (var summary in fresh)
                {
                    if (pushed) told++;
                    else asked++;
                    var now = DateTimeOffset.Now;
                    var lag = summary.Envelope?.Date is { } sent ? $", {Report.Span(now - sent)} after its Date header" : "";
                    var how = pushed ? "the server said so" : "found by asking; the server hadn't said";
                    var who = options.Show ? $" · {From(summary)} · {summary.Envelope?.Subject}" : "";
                    Console.WriteLine($"   📬 {now:HH:mm:ss} a new message{lag}: {how}{who}");
                }
                if (fresh.Count > 0) lastUid = fresh[^1].UniqueId.Id;
            }

            while (!stop.IsCancellationRequested)
            {
                try
                {
                    if (!imap.IsAuthenticated)
                    {
                        await Mail.ConnectQuietly(imap, account, stop.Token);
                        folder = await FindFolder(imap, options.Folder, stop.Token);
                        await folder.OpenAsync(FolderAccess.ReadOnly, stop.Token);
                        Console.WriteLine($"   🔌 {DateTimeOffset.Now:HH:mm:ss} connected again.");
                        if (folder.UidValidity != validity)
                        {
                            // UIDs from before mean nothing now, so start again from the newest.
                            validity = folder.UidValidity;
                            lastUid = await NewestUid(folder, stop.Token);
                            Console.WriteLine("   ⚠️ the folder's UIDVALIDITY changed, so what came while away can't be told.");
                        }
                        // Whatever came in while the connection was down is already in the count: report it
                        // now, not after the next wait.
                        await ReportArrivals(pushed: false);
                    }

                    var pushed = await WaitForChange(imap, folder, idle, TimeSpan.FromMinutes(2), stop.Token);
                    // A server that said nothing is asked outright, so a late or missing push still shows up.
                    if (!pushed) await imap.NoOpAsync();
                    await ReportArrivals(pushed);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    drops++;
                    Console.WriteLine($"   ⚠️ {DateTimeOffset.Now:HH:mm:ss} lost the connection after {clock.Elapsed:h\\:mm\\:ss} " +
                                      $"({e.GetType().Name}: {e.Message}). Trying again in 5 seconds.");
                    imap.Dispose();
                    imap = Mail.NewImap(options);
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), stop.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }

            // A wait cut short by the deadline or Ctrl+C may have left an arrival unreported: ask once more.
            if (imap.IsAuthenticated && folder.IsOpen)
            {
                await Mail.Quietly(async () =>
                {
                    await imap.NoOpAsync();
                    await ReportArrivals(pushed: false);
                });
            }

            Console.WriteLine();
            Report.Line($"Watched for {clock.Elapsed:h\\:mm\\:ss}: {Report.Count(told + asked, "new message", "new messages")} " +
                        $"({told:N0} the server said so, {asked:N0} found by asking), " +
                        $"{Report.Count(drops, "lost connection", "lost connections")}.");
            Report.Line($"It held {started:N0} when watching began and {folder.Count:N0} at the end.");
            await Mail.Quietly(() => imap.DisconnectAsync(quit: true));
        }
        finally
        {
            imap.Dispose();
        }

        return Report.Finish();
    }

    public static async Task<int> Send(Account account, Options options)
    {
        var to = options.To ?? account.User;
        var toSelf = string.Equals(to, account.User, StringComparison.OrdinalIgnoreCase);
        Console.Write($"This sends one short message from {account.User} to {to}. Send it? [y/N] ");
        if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Nothing was sent.");
            return 0;
        }
        Console.WriteLine();

        using var imap = Mail.NewImap(options);
        if (!await Mail.Connect(imap, account) || !await Mail.SignIn(imap, account, "to read mail"))
            return Report.Finish();

        IMailFolder? sentFolder = null;
        await Report.Step("Find the Sent folder", async () =>
        {
            var folders = await imap.GetFoldersAsync(imap.PersonalNamespaces[0], StatusItems.None, subscribedOnly: false);
            sentFolder = folders.FirstOrDefault(f => f.Attributes.HasFlag(FolderAttributes.Sent));
            Report.Line(sentFolder is null
                ? "No folder is marked as Sent, so whether a copy is kept can't be told."
                : options.Show ? $"It's {sentFolder.FullName}." : "Found it; --show names it.");
        });

        var inbox = imap.Inbox;
        if (toSelf && !await Report.Step("Open the inbox read-only, to see the message come in", () => inbox.OpenAsync(FolderAccess.ReadOnly)))
            return Report.Finish();

        using var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(account.User));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = $"Uncloud mail check, {DateTime.Now:d MMM yyyy HH:mm:ss}";
        message.MessageId = MimeUtils.GenerateMessageId(account.User[(account.User.LastIndexOf('@') + 1)..]);
        message.Body = new TextPart("plain")
        {
            Text = "Uncloud's mail spike sent this, to check it can send as this account" +
                   (toSelf ? " and see the message arrive. " : ". ") + "You can delete it.",
        };

        using var smtp = Mail.NewSmtp(options);
        if (!await Mail.Connect(smtp, account) || !await Mail.SignIn(smtp, account, "to send"))
            return Report.Finish();

        var clock = new Stopwatch();
        if (!await Report.Step($"Send it to {to}", async () =>
            {
                var answer = await smtp.SendAsync(message);
                clock.Start();
                Report.Line($"The server answered: {answer.ResponseText.Trim()}" +
                            (answer.RejectedRecipients.Count > 0 ? $" It turned away {answer.RejectedRecipients.Count} recipients." : ""));
            }))
        {
            return Report.Finish();
        }
        await Mail.Quietly(() => smtp.DisconnectAsync(quit: true));

        if (toSelf)
        {
            await Report.Step("Wait for it to arrive in the inbox", async () =>
            {
                if (!await WaitForMessage(imap, inbox, message.MessageId, TimeSpan.FromMinutes(5)))
                    throw new TimeoutException("It hadn't arrived after 5 minutes.");
                Report.Line($"It arrived {Report.Seconds(clock.Elapsed)} after the server took it.");
            });
        }

        if (sentFolder is not null)
        {
            var folder = sentFolder;
            await Report.Step($"Look for the provider's own copy in {(options.Show ? folder.FullName : "the Sent folder")}", async () =>
            {
                await folder.OpenAsync(FolderAccess.ReadOnly);
                var found = await WaitForMessage(imap, folder, message.MessageId, TimeSpan.FromSeconds(30));
                Report.Line(found
                    ? "It's there: the provider keeps what's sent through it, so Uncloud needn't save a copy itself."
                    : "It isn't there after 30 seconds: Uncloud would have to save a copy in Sent itself.");
            });
        }

        Report.Line("The test message is left where it landed. Delete it whenever you like.");
        await Mail.Quietly(() => imap.DisconnectAsync(quit: true));
        return Report.Finish();
    }

    public static async Task<int> Sync(Account account, Options options)
    {
        using var imap = Mail.NewImap(options);
        if (!await Mail.Connect(imap, account) || !await Mail.SignIn(imap, account, "to read mail"))
            return Report.Finish();

        IMailFolder folder = imap.Inbox;
        if (!await Report.Step($"Open {FolderLabel(options)} read-only", async () =>
            {
                folder = await FindFolder(imap, options.Folder);
                await folder.OpenAsync(FolderAccess.ReadOnly);
                Report.Line($"{folder.Count:N0} messages.");
            }))
        {
            return Report.Finish();
        }

        var count = Math.Min(options.Count ?? 100, folder.Count);
        if (count == 0)
        {
            Report.Line("Nothing to download.");
            return Report.Finish();
        }

        // Made by mkdtemp, so only this macOS account can look inside.
        var directory = Directory.CreateTempSubdirectory("uncloud-mail-spike-").FullName;
        var downloaded = 0;
        long bytes = 0;
        try
        {
            await Report.Step($"Download the newest {count} whole, exactly as stored", async () =>
            {
                var clock = Stopwatch.StartNew();
                var summaries = await folder.FetchAsync(folder.Count - count, folder.Count - 1, new FetchRequest(MessageSummaryItems.UniqueId));
                foreach (var summary in summaries)
                {
                    await using (var source = await folder.GetStreamAsync(summary.UniqueId, string.Empty))
                    await using (var file = File.Create(Path.Combine(directory, $"{summary.UniqueId.Id}.eml")))
                    {
                        await source.CopyToAsync(file);
                        bytes += file.Length;
                    }

                    downloaded++;
                    if (downloaded % 25 == 0 && downloaded < count)
                        Report.Line($"{downloaded} of {count}, {Report.Bytes(bytes)} so far");
                }

                var seconds = Math.Max(clock.Elapsed.TotalSeconds, 0.001);
                Report.Line($"{downloaded} messages, {Report.Bytes(bytes)}: {downloaded / seconds:0.0} messages " +
                            $"and {Report.Bytes((long)(bytes / seconds))} a second.");
                if (account.Provider.IsGmail && bytes > 0)
                {
                    var perDay = (long)(GmailImapBytesPerDay / (bytes / (double)downloaded));
                    Report.Line($"At this size, Gmail's 2,500 MB a day allows about {perDay:N0} messages a day.");
                }
            });

            if (downloaded > 0)
            {
                await Report.Step("Read every one back with MimeKit", async () =>
                {
                    var unreadable = 0;
                    foreach (var path in Directory.EnumerateFiles(directory, "*.eml"))
                    {
                        try
                        {
                            await using var stream = File.OpenRead(path);
                            using var parsed = await MimeMessage.LoadAsync(stream);
                        }
                        catch (FormatException)
                        {
                            unreadable++;
                        }
                    }
                    if (unreadable > 0) throw new InvalidDataException($"{unreadable} of {downloaded} didn't parse.");
                    Report.Line($"All {downloaded} parsed.");
                });
            }
        }
        finally
        {
            if (options.Keep)
            {
                Report.Line($"The copies are in {directory}. Delete them when you're done.");
            }
            else
            {
                Directory.Delete(directory, recursive: true);
                Report.Line("The downloaded copies have been deleted.");
            }
        }

        await Mail.Quietly(() => imap.DisconnectAsync(quit: true));
        return Report.Finish();
    }

    static void DescribeImap(ImapClient imap)
    {
        var capabilities = imap.Capabilities;
        Report.Line(Mail.Lists(
        [
            ("IDLE", capabilities.Contains(ImapCapability.Idle)),
            ("CONDSTORE", capabilities.Contains(ImapCapability.CondStore)),
            ("QRESYNC", capabilities.Contains(ImapCapability.QuickResync)),
            ("UIDPLUS", capabilities.Contains(ImapCapability.UidPlus)),
            ("MOVE", capabilities.Contains(ImapCapability.Move)),
            ("SPECIAL-USE", capabilities.Contains(ImapCapability.SpecialUse)),
            ("COMPRESS", capabilities.Contains(ImapCapability.Compress)),
            ("OBJECTID", capabilities.Contains("OBJECTID")),
            ("X-GM-EXT-1", capabilities.Contains("X-GM-EXT-1")),
        ]));
        if (imap.AppendLimit is { } limit) Report.Line($"Takes messages up to {Report.Bytes(limit)} when saving one into a folder.");
    }

    static void DescribeFolders(ImapClient imap, IList<IMailFolder> folders, bool show)
    {
        var inbox = folders.FirstOrDefault(f => f.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase)) ?? imap.Inbox;
        Report.Line($"{Report.Count(folders.Count, "folder", "folders")}.");
        Report.Line(Row("Inbox", inbox));

        var marked = 0;
        foreach (var (flag, name) in SpecialFolders)
        {
            var folder = folders.FirstOrDefault(f => f.Attributes.HasFlag(flag));
            if (folder is null) continue;
            marked++;
            Report.Line(Row(name, folder));
        }
        if (marked == 0)
            Report.Line("None is marked as Sent, Trash and so on, so Uncloud would have to go by their names.");

        var rest = folders.Where(f => f != inbox && SpecialFolders.All(s => !f.Attributes.HasFlag(s.Flag))).ToList();
        if (show)
        {
            foreach (var folder in rest) Report.Line(Row("", folder));
        }
        else if (rest.Count > 0)
        {
            Report.Line($"{Report.Count(rest.Count, "other is", "others are")} left unnamed; --show names {(rest.Count == 1 ? "it" : "them")}.");
        }

        // A folder's name can be the account's own (a label, a parent folder), so it's shown only with --show.
        string Row(string label, IMailFolder folder) =>
            $"{label,-10} {(show ? $"{folder.FullName,-32} " : "")}{folder.Count,9:N0}" + (folder.Unread > 0 ? $", {folder.Unread:N0} unread" : "");
    }

    static async Task<IList<IMessageSummary>> FetchNewest(ImapClient imap, IMailFolder folder, int count)
    {
        var items = MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Size |
                    MessageSummaryItems.InternalDate | MessageSummaryItems.Flags;
        if (imap.Capabilities.Contains("X-GM-EXT-1"))
            items |= MessageSummaryItems.GMailMessageId | MessageSummaryItems.GMailThreadId | MessageSummaryItems.GMailLabels;
        if (imap.Capabilities.Contains(ImapCapability.CondStore)) items |= MessageSummaryItems.ModSeq;
        return await folder.FetchAsync(folder.Count - count, folder.Count - 1, new FetchRequest(items));
    }

    static void DescribeSummaries(ImapClient imap, IList<IMessageSummary> summaries, bool show)
    {
        var total = summaries.Sum(s => (long)(s.Size ?? 0));
        Report.Line($"{Report.Count(summaries.Count, "message", "messages")}, {Report.Bytes(total)} in all, about {Report.Bytes(total / Math.Max(1, summaries.Count))} each.");
        Report.Line($"{summaries.Count(s => s.Flags is { } flags && !flags.HasFlag(MessageFlags.Seen)):N0} of them unread.");

        if (imap.Capabilities.Contains("X-GM-EXT-1"))
        {
            var conversations = summaries.Select(s => s.GMailThreadId).Where(id => id is not null).Distinct().Count();
            var labelled = summaries.Count(s => s.GMailLabels is { Count: > 0 });
            Report.Line($"Gmail's own IDs came back: {Report.Count(conversations, "conversation", "conversations")} among them, " +
                        $"{labelled:N0} with labels besides the folder.");
        }

        if (!show) return;
        foreach (var summary in summaries)
            Report.Line($"{summary.InternalDate:yyyy-MM-dd HH:mm}  {Shorten(From(summary), 30),-30}  {Shorten(summary.Envelope?.Subject, 50)}");
    }

    /// <summary>A rough guess at a first full copy, from the newest messages' average size.</summary>
    static void EstimateFirstCopy(IList<IMessageSummary> sample, IList<IMailFolder> folders, Account account, bool show)
    {
        var sized = sample.Where(s => s.Size is not null).ToList();
        if (sized.Count == 0 || folders.Count == 0) return;

        var average = sized.Average(s => (double)s.Size!.Value);
        var all = folders.FirstOrDefault(f => f.Attributes.HasFlag(FolderAttributes.All));
        var messages = all?.Count ?? folders.Sum(f => (long)f.Count);
        var bytes = (long)(messages * average);
        var where = all is null ? "every folder" : show ? all.FullName : "the All mail folder";
        Report.Line($"Going by them, the {messages:N0} messages in {where} come to roughly {Report.Bytes(bytes)}.");

        if (account.Provider.IsGmail)
        {
            var days = Math.Max(1, (int)Math.Ceiling(bytes / (double)GmailImapBytesPerDay));
            Report.Line($"Gmail lets IMAP download 2,500 MB a day, so a first full copy would take about {days} day{(days == 1 ? "" : "s")}.");
        }
    }

    static void DescribeMessage(MimeMessage message, IMessageSummary summary, bool show)
    {
        var parts = message.BodyParts.ToList();
        var attachments = message.Attachments.Count();
        var pictures = parts.OfType<MimePart>().Count(p =>
            p.ContentType.MediaType.Equals("image", StringComparison.OrdinalIgnoreCase) && !p.IsAttachment);
        var html = message.HtmlBody;
        var text = message.TextBody;

        Report.Line($"{Report.Bytes(summary.Size ?? 0)} in {Report.Count(parts.Count, "part", "parts")}: {(html is null ? "no HTML" : "HTML")}, " +
                    $"{(text is null ? "no plain text" : "plain text")}, {Report.Count(attachments, "attachment", "attachments")}, " +
                    $"{Report.Count(pictures, "picture", "pictures")} inside it.");
        if (html is not null)
            Report.Line($"Its HTML asks for {Report.Count(RemotePicture().Matches(html).Count, "picture", "pictures")} from the internet, " +
                        "which Uncloud would hold back until asked.");

        var sealedAs = message.Body?.ContentType.MimeType.ToLowerInvariant() switch
        {
            "multipart/signed" => "signed",
            "multipart/encrypted" => "encrypted with PGP",
            "application/pkcs7-mime" or "application/x-pkcs7-mime" => "signed or encrypted with S/MIME",
            _ => null,
        };
        if (sealedAs is not null) Report.Line($"It's {sealedAs}.");
        if (show) Report.Line($"Subject: {message.Subject}");
    }

    /// <summary>Waits until the folder holds a message with this Message-ID, or the time is up.</summary>
    static async Task<bool> WaitForMessage(ImapClient imap, IMailFolder folder, string messageId, TimeSpan limit)
    {
        using var giveUp = new CancellationTokenSource(limit);
        var idle = imap.Capabilities.Contains(ImapCapability.Idle);
        while (true)
        {
            var found = await folder.SearchAsync(SearchQuery.HeaderContains("Message-ID", messageId));
            if (found.Count > 0) return true;
            if (giveUp.IsCancellationRequested) return false;
            try
            {
                // A short wait each time, so a message that lands between the search and the wait isn't missed for long.
                await WaitForChange(imap, folder, idle, TimeSpan.FromSeconds(10), giveUp.Token);
            }
            catch (OperationCanceledException)
            {
                // Time's up: one last search above.
            }
        }
    }

    /// <summary>Returns when the folder's message count changes, after <paramref name="longest"/>, or when stopped.</summary>
    /// <returns>Whether the server itself said the count changed, while IDLE was still waiting.</returns>
    static async Task<bool> WaitForChange(ImapClient imap, IMailFolder folder, bool idle, TimeSpan longest, CancellationToken stop)
    {
        if (!idle)
        {
            await Task.Delay(longest < TimeSpan.FromSeconds(30) ? longest : TimeSpan.FromSeconds(30), stop);
            await imap.NoOpAsync(stop);
            return false;
        }

        // Ending IDLE well within ten minutes: some servers drop a connection left idle longer than that.
        using var done = CancellationTokenSource.CreateLinkedTokenSource(stop);
        done.CancelAfter(longest);
        var pushed = false;
        void Changed(object? sender, EventArgs e)
        {
            // A count that changes only as IDLE is being ended was flushed out by ending it, not pushed.
            if (!done.IsCancellationRequested) pushed = true;
            done.Cancel();
        }
        folder.CountChanged += Changed;
        try
        {
            await imap.IdleAsync(done.Token);
        }
        finally
        {
            folder.CountChanged -= Changed;
        }
        return pushed;
    }

    /// <summary>The UID of the folder's newest message, or 0 for an empty folder.</summary>
    static async Task<uint> NewestUid(IMailFolder folder, CancellationToken cancellation = default)
    {
        if (folder.Count == 0) return 0;
        var newest = await folder.FetchAsync(folder.Count - 1, folder.Count - 1, new FetchRequest(MessageSummaryItems.UniqueId), cancellation);
        return newest.Count == 0 ? 0 : newest[0].UniqueId.Id;
    }

    /// <summary>INBOX by default; "all" is whichever folder is marked as holding all mail (Gmail's All Mail).</summary>
    static async Task<IMailFolder> FindFolder(ImapClient imap, string? name, CancellationToken cancellation = default)
    {
        if (name is null || name.Equals("INBOX", StringComparison.OrdinalIgnoreCase)) return imap.Inbox;
        if (!name.Equals("all", StringComparison.OrdinalIgnoreCase)) return await imap.GetFolderAsync(name, cancellation);

        var folders = await imap.GetFoldersAsync(imap.PersonalNamespaces[0], StatusItems.None, subscribedOnly: false, cancellation);
        return folders.FirstOrDefault(f => f.Attributes.HasFlag(FolderAttributes.All)) ??
               throw new InvalidOperationException("No folder here is marked as holding all mail, so --folder all can't be used.");
    }

    static string FolderLabel(Options options) =>
        options.Folder is null || options.Folder.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "the inbox"
        : options.Folder.Equals("all", StringComparison.OrdinalIgnoreCase) ? "the All mail folder"
        : options.Folder;

    static string From(IMessageSummary summary) =>
        summary.Envelope?.From.Mailboxes.FirstOrDefault()?.ToString() ?? "(nobody)";

    static string Shorten(string? text, int length) =>
        text is null ? "" : text.Length <= length ? text : text[..(length - 1)] + "…";

    [GeneratedRegex("""<img\b[^>]*\bsrc\s*=\s*["']?\s*https?://""", RegexOptions.IgnoreCase)]
    private static partial Regex RemotePicture();
}
