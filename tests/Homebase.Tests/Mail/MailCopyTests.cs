using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using Homebase.Core.Sync;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests.Mail;

/// <summary>
/// The first copy of an account, made by the engine running inside the server: every followed folder's details
/// first, then the messages whole, newest first, several to a request, into the person's own folder, within Gmail's
/// daily allowance. Each test runs against its own small IMAP server on loopback.
/// </summary>
public sealed class MailCopyTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();

    public MailCopyTests() =>
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private string Config => Path.Combine(_temporary, "Config");

    /// <summary>
    /// Options for a test. Nothing of the allowance is kept back for new mail unless asked: the tests' messages are
    /// days old, and their allowances a few messages, which what's kept back by default would leave nothing of.
    /// </summary>
    private MailOptions Options(int batch = 25, long? gmailAllowance = null, long? batchBytes = null,
        Func<string, StorageReport?>? space = null, TimeSpan? lookLimit = null, long gmailNewMail = 0, long? gmailOpened = null) => new()
    {
        LookLimit = lookLimit ?? TimeSpan.FromMinutes(30),
        BatchBytes = batchBytes ?? 16L * 1024 * 1024,
        Space = space,
        PinnedCertificates = [_server.Fingerprint],
        AskEvery = TimeSpan.FromSeconds(30),
        RetryAfter = TimeSpan.FromMilliseconds(200),
        Timeout = TimeSpan.FromSeconds(10),
        BatchMessages = batch,
        GmailAllowance = gmailAllowance ?? MailOptions.GmailBytesPerDay,
        GmailNewMailReserve = gmailNewMail,
        GmailOpenedExtra = gmailOpened ?? MailOptions.GmailOpenedBytesPerDay,
    };

    private TestHost CreateApp(MailOptions? options = null) => new(Config, mail: options ?? Options());

    private object Connection() => new
    {
        address = _server.Address,
        password = _server.Password,
        provider = "custom",
        imap = new { host = "127.0.0.1", port = _server.ImapPort, security = "starttls" },
        smtp = new { host = "127.0.0.1", port = _server.SmtpPort, security = "starttls" },
    };

    /// <summary>Signs up, gives the host its folder, connects the test server's account, and waits for a first copy.</summary>
    private async Task<(HttpClient Client, string Id, string Root)> ConnectAsync(TestHost app)
    {
        var client = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(client, _host);
        var root = await TestHost.UserRootAsync(client);
        var response = await client.PostAsJsonAsync("/api/mail/accounts", Connection());
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!;
        await PassesAsync(app, id, 1);
        return (client, id, root);
    }

    /// <summary>Waits until the account's copy has been through at least this many times, and is current or paused.</summary>
    internal static async Task PassesAsync(TestHost app, string id, int passes)
    {
        var engine = app.Services.GetRequiredService<MailEngine>();
        await Until(() => engine.Status(id) is { State: MailCopyState.Current or MailCopyState.Paused } status && status.Passes >= passes,
            () => $"The copy is {engine.Status(id)?.State}: {engine.Status(id)?.Problem}");
    }

    /// <summary>
    /// Waits for the copy to be in this state between looks. Read once, straight after a pass, the state may already be
    /// the next pass's: the IDLE watcher asks for a look as soon as it connects.
    /// </summary>
    internal static Task SettledAsync(TestHost app, string id, MailCopyState state)
    {
        var engine = app.Services.GetRequiredService<MailEngine>();
        return Until(() => engine.Status(id)?.State == state,
            () => $"The copy is {engine.Status(id)?.State}, not {state}: {engine.Status(id)?.Problem}");
    }

    /// <summary>The account's copy as /api/mail/accounts shows it, once it says it's in this state.</summary>
    private static async Task<JsonElement> CopyAsync(HttpClient client, string state)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var copy = (await client.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray().Single().GetProperty("copy");
            if (copy.GetProperty("state").GetString() == state) return copy;
            if (DateTime.UtcNow > giveUp) Assert.Fail($"The copy is {copy.GetProperty("state").GetString()}, not {state}.");
            await Task.Delay(50);
        }
    }

    internal static async Task Until(Func<bool> condition, Func<string> otherwise)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > giveUp) Assert.Fail(otherwise());
            await Task.Delay(25);
        }
    }

    private static MailStore Store(string root) => new(root);

    /// <summary>The folder each body fetch was made in, and the UIDs it asked for, in the order they were asked.</summary>
    private List<(string Folder, uint[] Uids)> BodyFetches()
    {
        var fetches = new List<(string, uint[])>();
        // Which folder each connection has open: IDLE watchers open folders of their own beside the copy's.
        var open = new Dictionary<int, string>();
        foreach (var (session, command) in _server.SessionCommands)
        {
            var parts = command.Split(' ', 3);
            if (parts[0] is "EXAMINE" or "SELECT") open[session] = parts[1].Trim('"');
            if (command.StartsWith("UID FETCH ", StringComparison.Ordinal) && command.Contains("BODY.PEEK[]", StringComparison.Ordinal))
                fetches.Add((open.GetValueOrDefault(session, ""), Uids(command.Split(' ')[2])));
        }
        return fetches;
    }

    private static uint[] Uids(string set) =>
        set.Split(',').SelectMany(part =>
        {
            var ends = part.Split(':').Select(end => uint.Parse(end, CultureInfo.InvariantCulture)).ToArray();
            var (low, high) = (Math.Min(ends[0], ends[^1]), Math.Max(ends[0], ends[^1]));
            return Enumerable.Range((int)low, (int)(high - low + 1)).Select(uid => (uint)uid);
        }).ToArray();

    [Fact]
    public async Task A_first_copy_reads_every_folders_details_then_downloads_newest_first_into_the_persons_folder()
    {
        var sent = _server.AddFolder("Sent", "\\Sent");
        _server.AddFolder("Work");
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Oldest in the inbox", Monday.AddHours(1)), ["\\Seen"]);
        _server.Deliver("INBOX", TestMailServer.Message("Middle of the inbox", Monday.AddHours(2)));
        _server.Deliver("INBOX", TestMailServer.Message("Newest in the inbox", Monday.AddHours(3)));
        _server.Deliver("Sent", TestMailServer.Message("The newest of all", Monday.AddHours(4), from: _server.Address));
        _server.Deliver("Work", TestMailServer.Message("The oldest of all", Monday, body: "pineapple upside-down cake"));
        _server.Deliver("Trash", TestMailServer.Message("Thrown away", Monday.AddHours(5)));

        await using var app = CreateApp(Options(batch: 2));
        var (client, id, root) = await ConnectAsync(app);

        // Exactly as the server had them, in the person's own folder.
        var messages = Store(root).MessagesOf(id);
        Assert.StartsWith(Path.Combine(root, MailStore.DirectoryName), messages);
        Assert.Equal(5, Directory.GetFiles(messages, "*.eml").Length);
        var held = Directory.GetFiles(messages, "*.eml").Select(File.ReadAllBytes).ToList();
        foreach (var (folder, uid) in new[] { ("INBOX", 1u), ("INBOX", 2u), ("INBOX", 3u), ("Sent", 1u), ("Work", 1u) })
            Assert.Contains(held, bytes => bytes.SequenceEqual(_server.Raw(folder, uid)));
        Assert.Empty(Directory.GetFiles(messages, "*.part"));

        // Every folder's details before any message whole; then several to a request, newest first across folders.
        var commands = _server.SessionCommands.ToList();
        var firstBody = commands.FindIndex(entry => entry.Command.Contains("BODY.PEEK[]", StringComparison.Ordinal));
        var detailed = new HashSet<string>();
        var examined = new Dictionary<int, string>();
        foreach (var (session, command) in commands.Take(firstBody))
        {
            if (command.StartsWith("EXAMINE ", StringComparison.Ordinal)) examined[session] = command.Split(' ')[1];
            else if (command.StartsWith("UID FETCH", StringComparison.Ordinal)) detailed.Add(examined[session]);
        }
        Assert.Equal(["INBOX", "Sent", "Trash", "Work"], detailed.Order().ToArray());
        Assert.Equal(
            [("Sent", [1u]), ("INBOX", [3u]), ("INBOX", [1u, 2u]), ("Work", [1u])],
            BodyFetches().Select(fetch => (fetch.Folder, fetch.Uids.Order().ToArray())).ToList(),
            new FetchComparer());
        // Trash is followed, to see what's deleted, but not copied.
        Assert.Equal(sent.UidValidity, Store(root).OpenIndex().Folder(id, "Sent")!.UidValidity);

        using (var index = Store(root).OpenIndex())
        {
            var roles = index.Folders(id).ToDictionary(folder => folder.Name, folder => folder.Role);
            Assert.Equal(MailRoles.Inbox, roles["INBOX"]);
            Assert.Equal(MailRoles.Sent, roles["Sent"]);
            Assert.Null(roles["Work"]);
            Assert.Equal(MailRoles.Trash, roles["Trash"]);
            // What a message says can be searched for, across the person's accounts.
            Assert.Single(index.Search("pineapple"));
            Assert.Single(index.Search("Newest inbox"));
            Assert.Empty(index.Search("Thrown"));
        }

        var copy = await CopyAsync(client, "current");
        Assert.Equal(5, copy.GetProperty("messages").GetInt64());
        Assert.Equal(5, copy.GetProperty("downloaded").GetInt64());
    }

    private sealed class FetchComparer : IEqualityComparer<(string Folder, uint[] Uids)>
    {
        public bool Equals((string Folder, uint[] Uids) x, (string Folder, uint[] Uids) y) => x.Folder == y.Folder && x.Uids.SequenceEqual(y.Uids);
        public int GetHashCode((string Folder, uint[] Uids) obj) => obj.Folder.GetHashCode(StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_folder_is_for_comes_from_its_name_when_the_server_doesnt_mark_it()
    {
        _server.AdvertiseSpecialUse = false;
        _server.AddFolder("Sent Items");
        _server.AddFolder("Junk E-mail");
        _server.AddFolder("Deleted Items");
        _server.Deliver("Deleted Items", TestMailServer.Message("Thrown away", Monday));
        _server.Deliver("Junk E-mail", TestMailServer.Message("Win a prize", Monday));

        await using var app = CreateApp();
        var (_, id, root) = await ConnectAsync(app);

        using var index = Store(root).OpenIndex();
        var roles = index.Folders(id).ToDictionary(folder => folder.Name, folder => folder.Role);
        Assert.Equal(MailRoles.Sent, roles["Sent Items"]);
        Assert.Equal(MailRoles.Junk, roles["Junk E-mail"]);
        Assert.Equal(MailRoles.Trash, roles["Deleted Items"]);
        Assert.Equal((1, 1), (index.Counts(id).Messages, index.Counts(id).Downloaded));
        Assert.DoesNotContain(BodyFetches(), fetch => fetch.Folder.StartsWith("\"Deleted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Gmail_is_copied_from_All_Mail_and_Spam_each_message_once_with_its_labels()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Spam", "\\Junk");
        _server.AddFolder("[Gmail]/Trash", "\\Trash");
        _server.AddFolder("Family");
        var dinner = TestMailServer.Message("Dinner on Sunday", Monday);
        _server.Deliver("[Gmail]/All Mail", dinner, gmailId: 101, labels: ["\\Inbox", "Family"]);
        _server.Deliver("INBOX", dinner, gmailId: 101, labels: ["\\Inbox", "Family"]);
        _server.Deliver("Family", dinner, gmailId: 101, labels: ["\\Inbox", "Family"]);
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Sent by me", Monday.AddHours(1)), gmailId: 102, labels: ["\\Sent"]);
        _server.Deliver("[Gmail]/Spam", TestMailServer.Message("Win a prize", Monday.AddHours(2)), gmailId: 103);
        _server.Deliver("[Gmail]/Trash", TestMailServer.Message("Thrown away", Monday.AddHours(3)), gmailId: 104);

        await using var app = CreateApp();
        var (_, id, root) = await ConnectAsync(app);

        var files = Directory.GetFiles(Store(root).MessagesOf(id), "*.eml").Select(path => Path.GetFileName(path)!).Order().ToArray();
        Assert.Equal(["g65.eml", "g66.eml", "g67.eml"], files);
        // Labels are read from Gmail's label data, not by reading the folders they appear as.
        Assert.DoesNotContain(_server.Commands, command => command.Contains("EXAMINE Family", StringComparison.Ordinal));
        Assert.DoesNotContain(_server.Commands, command => command.Contains("EXAMINE \"[Gmail]/Trash\"", StringComparison.Ordinal));
        using var index = Store(root).OpenIndex();
        var found = Assert.Single(index.Search("Sunday"));
        Assert.Equal(["Family", "\\Inbox"], index.Labels(found));
        Assert.Equal([MailRoles.All, MailRoles.Junk], index.Folders(id).Select(folder => folder.Role!).Order().ToArray());
    }

    private void FourGmailMessages()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        for (var hour = 0; hour < 4; hour++)
            _server.Deliver("[Gmail]/All Mail", TestMailServer.Message($"Letter {hour}", Monday.AddHours(hour), body: new string('x', 4000),
                messageId: $"letter-{hour}@elsewhere.test"), gmailId: (ulong)(200 + hour));
    }

    [Fact]
    public async Task A_Gmail_account_is_copied_within_the_days_allowance_and_then_waits_for_tomorrow()
    {
        FourGmailMessages();
        var size = _server.Raw("[Gmail]/All Mail", 1).Length;

        await using var app = CreateApp(Options(batch: 1, gmailAllowance: size * 5 / 2));
        var (client, id, root) = await ConnectAsync(app);

        using (var index = Store(root).OpenIndex())
            Assert.Equal((4, 2), (index.Counts(id).Messages, index.Counts(id).Downloaded));
        await SettledAsync(app, id, MailCopyState.Paused);
        var status = app.Services.GetRequiredService<MailEngine>().Status(id)!;
        Assert.Equal(new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1), TimeSpan.Zero), status.PausedUntil);
        Assert.Contains("daily download limit for this Gmail account", status.Problem);
        // The newest two, since the past fills in behind.
        Assert.Equal([4u, 3u], BodyFetches().SelectMany(fetch => fetch.Uids).ToArray());

        // Looking again today downloads nothing that doesn't fit what's left, though new mail's details are still read.
        // Two looks, not one counted from the start: the IDLE watcher pokes as it connects, so a pass may already
        // have finished before this message arrived.
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Arrived later", Monday.AddDays(1), body: new string('y', 4000)), gmailId: 300);
        var engine = app.Services.GetRequiredService<MailEngine>();
        var passes = engine.Status(id)!.Passes;
        engine.Poke(id);
        await PassesAsync(app, id, passes + 1);
        engine.Poke(id);
        await PassesAsync(app, id, passes + 2);
        Assert.Equal(2, BodyFetches().Count);
        var copy = await CopyAsync(client, "paused");
        Assert.Equal(5, copy.GetProperty("messages").GetInt64());
        Assert.Equal(2, copy.GetProperty("downloaded").GetInt64());
        Assert.NotEqual(JsonValueKind.Null, copy.GetProperty("pausedUntil").ValueKind);
    }

    [Fact]
    public async Task New_mail_is_copied_from_what_is_kept_back_once_the_past_has_used_its_share()
    {
        FourGmailMessages();
        var size = _server.Raw("[Gmail]/All Mail", 1).Length;

        // A day's allowance of two and a half messages, one of which is kept back for new mail.
        await using var app = CreateApp(Options(batch: 1, gmailAllowance: size * 5 / 2, gmailNewMail: size));
        var (client, id, root) = await ConnectAsync(app);
        var engine = app.Services.GetRequiredService<MailEngine>();

        // The past has a message and a half of it: the newest, and then it waits for tomorrow.
        await SettledAsync(app, id, MailCopyState.Paused);
        var status = engine.Status(id)!;
        Assert.Equal(new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1), TimeSpan.Zero), status.PausedUntil);
        Assert.Contains("daily limit for downloading this Gmail account's older mail", status.Problem);
        Assert.Contains("New mail is still copied as it arrives", status.Problem);
        Assert.Equal([4u], BodyFetches().SelectMany(fetch => fetch.Uids).ToArray());

        // Mail that arrives now is still copied today, from what was kept back for it.
        var uid = _server.Deliver("[Gmail]/All Mail",
            TestMailServer.Message("Sent today", DateTimeOffset.UtcNow, body: "zinnia " + new string('z', 3993),
                messageId: "today@elsewhere.test"),
            gmailId: 300);
        await Until(() =>
        {
            using var index = Store(root).OpenIndex();
            return index.Counts(id).Downloaded == 2;
        }, () => $"The copy is {engine.Status(id)?.State}: {engine.Status(id)?.Problem}");
        using (var index = Store(root).OpenIndex())
            Assert.Single(index.Search("zinnia"));

        // The past still waits for tomorrow, and nothing older was asked for.
        await SettledAsync(app, id, MailCopyState.Paused);
        Assert.Contains("older mail", engine.Status(id)!.Problem);
        Assert.Equal([4u, uid], BodyFetches().SelectMany(fetch => fetch.Uids).ToArray());
        var copy = await CopyAsync(client, "paused");
        Assert.Equal(5, copy.GetProperty("messages").GetInt64());
        Assert.Equal(2, copy.GetProperty("downloaded").GetInt64());
    }

    /// <summary>The conversation of the one message with this subject.</summary>
    private static long ConversationOf(string root, string subject)
    {
        using var index = Store(root).OpenIndex();
        return index.ConversationOf(Assert.Single(index.Search(subject)))!.Value;
    }

    /// <summary>The only message of a conversation, as somebody opening it is shown it.</summary>
    private static async Task<JsonElement> OpenAsync(HttpClient client, long conversation) =>
        Assert.Single((await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation}"))
            .GetProperty("messages").EnumerateArray());

    [Fact]
    public async Task A_message_somebody_opens_is_downloaded_first_and_past_the_days_allowance()
    {
        FourGmailMessages();
        var size = _server.Raw("[Gmail]/All Mail", 1).Length;

        await using var app = CreateApp(Options(batch: 1, gmailAllowance: size * 5 / 2));
        var (client, id, root) = await ConnectAsync(app);
        var engine = app.Services.GetRequiredService<MailEngine>();
        await SettledAsync(app, id, MailCopyState.Paused);
        Assert.Equal([4u, 3u], BodyFetches().SelectMany(fetch => fetch.Uids).ToArray());

        // The oldest, opened: on its way at once, though the day's allowance is used up and it's last in line.
        var conversation = ConversationOf(root, "Letter 0");
        var waiting = await OpenAsync(client, conversation);
        Assert.False(waiting.GetProperty("downloaded").GetBoolean());
        Assert.Equal(MailCopy.OnItsWay, waiting.GetProperty("waiting").GetString());
        await Until(() =>
        {
            using var index = Store(root).OpenIndex();
            return index.Counts(id).Downloaded == 3;
        }, () => $"The copy is {engine.Status(id)?.State}: {engine.Status(id)?.Problem}");

        var opened = await OpenAsync(client, conversation);
        Assert.True(opened.GetProperty("downloaded").GetBoolean());
        Assert.Contains("xxxx", opened.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, opened.GetProperty("waiting").ValueKind);
        // Only it: the rest of the past still waits for tomorrow, and the day's count has it.
        await SettledAsync(app, id, MailCopyState.Paused);
        Assert.Equal([4u, 3u, 1u], BodyFetches().SelectMany(fetch => fetch.Uids).ToArray());
        using (var index = Store(root).OpenIndex())
            Assert.Equal(index.Counts(id).Bytes, index.Allowance(id, DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Bytes);
        Assert.Contains("daily download limit for this Gmail account", engine.Status(id)!.Problem);
    }

    [Fact]
    public async Task Opened_messages_more_than_a_batch_all_wait_their_turn()
    {
        // Two letters of one conversation, older than the rest, and a request takes one message: opening the
        // conversation asks for more than a batch of messages at once.
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        for (var hour = 0; hour < 2; hour++)
            _server.Deliver("[Gmail]/All Mail", TestMailServer.Message($"Thread {hour}", Monday.AddHours(hour), body: new string('x', 4000),
                messageId: $"thread-{hour}@elsewhere.test"), gmailId: (ulong)(100 + hour), gmailThread: 900);
        for (var hour = 2; hour < 4; hour++)
            _server.Deliver("[Gmail]/All Mail", TestMailServer.Message($"Letter {hour}", Monday.AddHours(hour), body: new string('x', 4000),
                messageId: $"letter-{hour}@elsewhere.test"), gmailId: (ulong)(200 + hour));
        var size = _server.Raw("[Gmail]/All Mail", 1).Length;

        await using var app = CreateApp(Options(batch: 1, gmailAllowance: size * 5 / 2));
        var (client, id, root) = await ConnectAsync(app);
        var engine = app.Services.GetRequiredService<MailEngine>();
        await SettledAsync(app, id, MailCopyState.Paused);
        Assert.Equal([4u, 3u], BodyFetches().SelectMany(fetch => fetch.Uids).ToArray());

        var messages = (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{ConversationOf(root, "Thread 0")}"))
            .GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal(2, messages.Count);
        Assert.All(messages, message => Assert.Equal(MailCopy.OnItsWay, message.GetProperty("waiting").GetString()));
        await Until(() =>
        {
            using var index = Store(root).OpenIndex();
            return index.Counts(id).Downloaded == 4;
        }, () => $"The copy is {engine.Status(id)?.State}: {engine.Status(id)?.Problem}");
        Assert.Equal([4u, 3u], BodyFetches().SelectMany(fetch => fetch.Uids).Take(2).ToArray());
        Assert.Equal([1u, 2u], BodyFetches().SelectMany(fetch => fetch.Uids).Skip(2).Order().ToArray());
    }

    [Fact]
    public async Task An_opened_message_Gmail_then_refuses_says_so_to_whoever_has_it_open()
    {
        FourGmailMessages();
        var size = _server.Raw("[Gmail]/All Mail", 1).Length;
        // Uncloud's own allowance stops after one message; Gmail's, at the next.
        _server.BodyAllowance = size * 3 / 2;

        await using var app = CreateApp(Options(batch: 1, gmailAllowance: size * 3 / 2));
        var (client, id, root) = await ConnectAsync(app);
        var engine = app.Services.GetRequiredService<MailEngine>();
        await SettledAsync(app, id, MailCopyState.Paused);
        Assert.Contains("daily download limit for this Gmail account", engine.Status(id)!.Problem);

        var conversation = ConversationOf(root, "Letter 0");
        var since = (await client.GetFromJsonAsync<JsonElement>("/api/mail/changes")).GetProperty("cursor").GetInt64();
        Assert.Equal(MailCopy.OnItsWay, (await OpenAsync(client, conversation)).GetProperty("waiting").GetString());
        await Until(() => engine.Status(id)?.Problem?.Contains("Gmail says", StringComparison.Ordinal) == true,
            () => $"The copy is {engine.Status(id)?.State}: {engine.Status(id)?.Problem}");

        // Nothing about the message itself changed, but its conversation is told of, so an app showing it reads it again.
        var changes = await client.GetFromJsonAsync<JsonElement>($"/api/mail/changes?since={since}");
        Assert.Contains(conversation, changes.GetProperty("conversations").EnumerateArray().Select(each => each.GetInt64()));
        var waiting = await OpenAsync(client, conversation);
        Assert.False(waiting.GetProperty("downloaded").GetBoolean());
        Assert.Equal(MailCopy.GmailRefused, waiting.GetProperty("waiting").GetString());
    }

    [Fact]
    public async Task Opening_a_message_doesnt_download_past_what_is_left_for_opened_mail()
    {
        FourGmailMessages();
        var size = _server.Raw("[Gmail]/All Mail", 1).Length;

        // Half a message left of the day's allowance, and a quarter more for what's opened: not enough for one.
        await using var app = CreateApp(Options(batch: 1, gmailAllowance: size * 5 / 2, gmailOpened: size / 4));
        var (client, id, root) = await ConnectAsync(app);
        var engine = app.Services.GetRequiredService<MailEngine>();
        await SettledAsync(app, id, MailCopyState.Paused);

        var waiting = await OpenAsync(client, ConversationOf(root, "Letter 0"));
        Assert.False(waiting.GetProperty("downloaded").GetBoolean());
        Assert.Equal(MailCopy.TodaysUsedUp, waiting.GetProperty("waiting").GetString());
        var passes = engine.Status(id)!.Passes;
        engine.Poke(id);
        await PassesAsync(app, id, passes + 1);
        Assert.Equal([4u, 3u], BodyFetches().SelectMany(fetch => fetch.Uids).ToArray());
    }

    [Fact]
    public async Task An_opened_message_bigger_than_the_drive_doesnt_hold_up_mail_that_fits()
    {
        // One large old letter, and a small one new enough to be copied from what's left of the day's allowance.
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        var large = _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Big letter", Monday, body: new string('L', 80_000),
            messageId: "big@elsewhere.test"), gmailId: 1);
        var small = _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Small letter", Monday.AddHours(3), body: new string('s', 2000),
            messageId: "small@elsewhere.test"), gmailId: 2);
        var largeSize = _server.Raw("[Gmail]/All Mail", large).Length;
        var smallSize = _server.Raw("[Gmail]/All Mail", small).Length;

        // Room for the large letter when it's opened, and afterwards only for a small one. The copy is held at its
        // next command, which the open asks for, until the drive has shrunk: the open itself has already seen the room.
        long FreeFor(long room) => (room * 10 + 8) / 9;
        var plenty = FreeFor(largeSize + 1024);
        var tight = FreeFor(smallSize * 2);
        Assert.True(Storage.Room(plenty) >= largeSize);
        Assert.True(Storage.Room(tight) >= smallSize * 2);
        Assert.True(Storage.Room(tight) < largeSize);
        var free = new long[1];
        free[0] = plenty;

        // The small letter uses the day's allowance. The large one is left, and may still be opened past it.
        await using var app = CreateApp(Options(batch: 1, gmailAllowance: smallSize * 4, gmailOpened: largeSize * 2,
            space: _ => new StorageReport(Volatile.Read(ref free[0]), 1L << 40)));
        var (client, id, root) = await ConnectAsync(app);
        var engine = app.Services.GetRequiredService<MailEngine>();
        await SettledAsync(app, id, MailCopyState.Paused);
        using (var index = Store(root).OpenIndex())
            Assert.Equal(1, index.Counts(id).Downloaded);

        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.HoldCommands = hold.Task;
        try
        {
            var waiting = await OpenAsync(client, ConversationOf(root, "Big letter"));
            Assert.False(waiting.GetProperty("downloaded").GetBoolean());
            Assert.Equal(MailCopy.OnItsWay, waiting.GetProperty("waiting").GetString());
            Volatile.Write(ref free[0], tight);
        }
        finally
        {
            _server.HoldCommands = null;
            hold.TrySetResult();
        }

        // Mail that fits what's left of the drive and the day is still copied. The large letter says why it isn't,
        // rather than staying at the head of every look and stopping the copy for want of room.
        var arrived = _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Arrived later", DateTimeOffset.UtcNow,
            body: "zinnia " + new string('z', 1993), messageId: "later@elsewhere.test"), gmailId: 3);
        await Until(() =>
        {
            using var index = Store(root).OpenIndex();
            return index.Search("zinnia").Count == 1;
        }, () => $"The copy is {engine.Status(id)?.State}: {engine.Status(id)?.Problem}");
        Assert.DoesNotContain(BodyFetches(), fetch => fetch.Uids.Contains(large));
        Assert.Contains(arrived, BodyFetches().SelectMany(fetch => fetch.Uids));
        var blocked = await OpenAsync(client, ConversationOf(root, "Big letter"));
        Assert.False(blocked.GetProperty("downloaded").GetBoolean());
        Assert.Equal(MailCopy.NoRoomForIt, blocked.GetProperty("waiting").GetString());
    }

    [Fact]
    public async Task Copying_stops_when_Gmail_says_the_allowance_is_used_up()
    {
        FourGmailMessages();
        _server.BodyAllowance = _server.Raw("[Gmail]/All Mail", 1).Length * 3 / 2;

        await using var app = CreateApp(Options(batch: 1));
        var (client, id, root) = await ConnectAsync(app);

        using (var index = Store(root).OpenIndex())
            Assert.Equal(1, index.Counts(id).Downloaded);
        await SettledAsync(app, id, MailCopyState.Paused);
        var status = app.Services.GetRequiredService<MailEngine>().Status(id)!;
        Assert.Contains("Gmail says today's download limit is used up", status.Problem);
        Assert.True(status.PausedUntil > DateTimeOffset.UtcNow.AddHours(23));

        // Gmail isn't asked again until then, not even for a message somebody opens, which says why.
        var asked = BodyFetches().Count;
        var waiting = await OpenAsync(client, ConversationOf(root, "Letter 0"));
        Assert.Equal(MailCopy.GmailRefused, waiting.GetProperty("waiting").GetString());
        app.Services.GetRequiredService<MailEngine>().Poke(id);
        await PassesAsync(app, id, 2);
        Assert.Equal(asked, BodyFetches().Count);
    }

    [Fact]
    public async Task A_message_the_server_doesnt_give_doesnt_hold_up_older_ones()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Oldest", Monday));
        _server.Deliver("INBOX", TestMailServer.Message("Middle", Monday.AddHours(1)));
        _server.Deliver("INBOX", TestMailServer.Message("Newest, and gone", Monday.AddHours(2)));
        _server.WithheldBodies[3] = true;

        await using var app = CreateApp(Options(batch: 1));
        var (_, id, root) = await ConnectAsync(app);

        using var index = Store(root).OpenIndex();
        Assert.Equal((3, 2), (index.Counts(id).Messages, index.Counts(id).Downloaded));
        // Asked for once in that look, then passed over rather than asked for again and again.
        Assert.Equal([3u, 2u, 1u], BodyFetches().SelectMany(fetch => fetch.Uids).Take(3).ToArray());
    }

    [Fact]
    public async Task One_persons_accounts_are_copied_side_by_side_into_one_index()
    {
        await using var other = new TestMailServer { Address = "other@example.test" };
        for (var hour = 0; hour < 120; hour++)
        {
            _server.Deliver("INBOX", TestMailServer.Message($"Mine {hour}", Monday.AddHours(hour), body: "marigold"));
            other.Deliver("INBOX", TestMailServer.Message($"Theirs {hour}", Monday.AddHours(hour), to: other.Address, body: "marigold"));
        }
        // Small chunks and batches, so the two copies' many short writes to the one index overlap.
        await using var app = new TestHost(Config, mail: new MailOptions
        {
            PinnedCertificates = [_server.Fingerprint, other.Fingerprint],
            AskEvery = TimeSpan.FromSeconds(30),
            RetryAfter = TimeSpan.FromMilliseconds(200),
            Timeout = TimeSpan.FromSeconds(10),
            BatchMessages = 3,
            DetailsChunk = 7,
        });
        var client = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(client, _host);
        var root = await TestHost.UserRootAsync(client);
        var ids = new List<string>();
        foreach (var server in new[] { _server, other })
        {
            var response = await client.PostAsJsonAsync("/api/mail/accounts", new
            {
                address = server.Address,
                password = server.Password,
                provider = "custom",
                imap = new { host = "127.0.0.1", port = server.ImapPort, security = "starttls" },
                smtp = new { host = "127.0.0.1", port = server.SmtpPort, security = "starttls" },
            });
            response.EnsureSuccessStatusCode();
            ids.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!);
        }

        foreach (var id in ids) await PassesAsync(app, id, 1);

        var engine = app.Services.GetRequiredService<MailEngine>();
        using var index = Store(root).OpenIndex();
        foreach (var id in ids)
        {
            Assert.Equal((120, 120), (index.Counts(id).Messages, index.Counts(id).Downloaded));
            // Neither ever had to start again for the other's writing.
            Assert.Equal(0, engine.Status(id)!.Failures);
        }
        Assert.Equal(240, index.Search("marigold", limit: 1000).Count);
    }

    [Fact]
    public async Task A_message_of_no_given_size_isnt_taken_past_the_days_allowance()
    {
        // A server that doesn't say how big its messages are: each is taken as the most a batch holds, alone.
        FourGmailMessages();
        _server.OmitSizes = true;
        var size = _server.Raw("[Gmail]/All Mail", 1).Length;

        await using var app = CreateApp(Options(gmailAllowance: size * 5 / 2, batchBytes: size * 2));
        var (_, id, root) = await ConnectAsync(app);

        using var index = Store(root).OpenIndex();
        Assert.Equal(1, index.Counts(id).Downloaded);
        Assert.Equal(size, index.Counts(id).Bytes);
        await SettledAsync(app, id, MailCopyState.Paused);
    }

    [Fact]
    public async Task Copying_stops_short_of_filling_the_drive_and_carries_on_when_theres_room()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Waiting for room", Monday, body: "periwinkle"));
        // The drive is all but full, as the host's allotment sees it.
        long free = 100;
        await using var app = CreateApp(Options(space: _ => new StorageReport(Interlocked.Read(ref free), 1L << 40)));
        var (client, id, root) = await ConnectAsync(app);

        var engine = app.Services.GetRequiredService<MailEngine>();
        await SettledAsync(app, id, MailCopyState.Paused);
        var status = engine.Status(id)!;
        Assert.Contains("There isn't room on your Uncloud drive", status.Problem);
        Assert.Null(status.PausedUntil);
        Assert.Empty(BodyFetches());
        using (var index = Store(root).OpenIndex())
            Assert.Equal((1, 0), (index.Counts(id).Messages, index.Counts(id).Downloaded));

        Interlocked.Exchange(ref free, 10L << 30);
        var passes = status.Passes;
        engine.Poke(id);
        await PassesAsync(app, id, passes + 1);

        await SettledAsync(app, id, MailCopyState.Current);
        Assert.Null(engine.Status(id)!.Problem);
        using (var index = Store(root).OpenIndex())
            Assert.Single(index.Search("periwinkle"));
        await CopyAsync(client, "current");
    }

    [Fact]
    public async Task A_server_that_stalls_partway_is_given_up_on_and_tried_again()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Stuck", Monday, body: "quicksand"));
        _server.StallBodies = true;
        await using var app = CreateApp(Options(lookLimit: TimeSpan.FromSeconds(1)));
        var client = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(client, _host);
        var root = await TestHost.UserRootAsync(client);
        var response = await client.PostAsJsonAsync("/api/mail/accounts", Connection());
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!;
        var engine = app.Services.GetRequiredService<MailEngine>();

        await Until(() => engine.Status(id) is { Failures: > 0 } status && status.Problem?.Contains("didn't respond in time") == true,
            () => $"The stalled look wasn't given up on: {engine.Status(id)?.State} {engine.Status(id)?.Problem}");

        _server.StallBodies = false;
        await Until(() =>
        {
            using var index = Store(root).OpenIndex();
            return index.Search("quicksand").Count == 1;
        }, () => "The look tried again didn't copy the message.");
    }

    [Fact]
    public async Task A_thrown_away_index_is_rebuilt_without_downloading_anything_twice()
    {
        _server.Deliver("INBOX", TestMailServer.Message("One", Monday));
        _server.Deliver("INBOX", TestMailServer.Message("Two", Monday.AddHours(1), body: "marmalade"));
        string id, root;
        await using (var app = CreateApp())
            (_, id, root) = await ConnectAsync(app);
        var served = _server.BodyBytesServed;

        foreach (var file in Directory.GetFiles(Path.Combine(root, MailStore.DirectoryName), MailStore.IndexName + "*"))
            File.Delete(file);

        // A host starting up copies every connected account, from where its copy has got.
        await using (var app = CreateApp())
        {
            _ = app.Server;
            await PassesAsync(app, id, 1);
        }
        Assert.Equal(served, _server.BodyBytesServed);
        using var index = Store(root).OpenIndex();
        Assert.Equal((2, 2), (index.Counts(id).Messages, index.Counts(id).Downloaded));
        Assert.Single(index.Search("marmalade"));
    }

    [Fact]
    public async Task A_kept_copy_is_searchable_again_after_its_index_is_lost()
    {
        // As after the host is put back from a backup, which leaves the index out: the account was disconnected and
        // its copy kept, so there's no server to read details from again, only the files.
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Holiday plans", Monday, body: "lighthouse"), gmailId: 0xabc);
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Receipt", Monday.AddHours(1), body: "umbrella"), gmailId: 0xabd);
        string id, root;
        await using (var app = CreateApp())
        {
            HttpClient client;
            (client, id, root) = await ConnectAsync(app);
            (await client.DeleteAsync($"/api/mail/accounts/{id}")).EnsureSuccessStatusCode();
        }
        foreach (var file in Directory.GetFiles(Path.Combine(root, MailStore.DirectoryName), MailStore.IndexName + "*"))
            File.Delete(file);

        await using (var app = CreateApp())
        {
            _ = app.Server;
            await Until(() =>
            {
                using var index = Store(root).OpenIndex();
                return index.Counts(id).Messages == 2;
            }, () => "The kept copy wasn't put back in the index.");
        }

        using var rebuilt = Store(root).OpenIndex();
        Assert.Equal(2, rebuilt.Counts(id).Downloaded);
        Assert.Single(rebuilt.Search("lighthouse"));
        Assert.Single(rebuilt.Search("Receipt umbrella"));
        Assert.Equal(["gabc", "gabd"], rebuilt.Files(id).Order().ToArray());
    }

    [Fact]
    public async Task Disconnecting_keeps_the_copy_unless_asked_to_delete_it()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Keep me", Monday));
        await using var app = CreateApp();
        var (client, first, root) = await ConnectAsync(app);

        (await client.DeleteAsync($"/api/mail/accounts/{first}")).EnsureSuccessStatusCode();
        Assert.Single(Directory.GetFiles(Store(root).MessagesOf(first), "*.eml"));
        Assert.Null(app.Services.GetRequiredService<MailEngine>().Status(first));

        var response = await client.PostAsJsonAsync("/api/mail/accounts", Connection());
        var second = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!;
        await PassesAsync(app, second, 1);
        (await client.DeleteAsync($"/api/mail/accounts/{second}?keep=false")).EnsureSuccessStatusCode();

        Assert.False(Directory.Exists(Path.Combine(root, MailStore.DirectoryName, second)));
        Assert.True(Directory.Exists(Path.Combine(root, MailStore.DirectoryName, first)));
        using var index = Store(root).OpenIndex();
        Assert.Equal(0, index.Counts(second).Messages);
        Assert.Equal(1, index.Counts(first).Messages);
    }

    [Fact]
    public async Task A_second_delete_is_refused_while_the_first_is_disconnecting()
    {
        var copying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = 0;
        await using var app = CreateApp(Options(space: _ =>
        {
            if (Volatile.Read(ref hold) != 0)
            {
                copying.TrySetResult();
                resume.Task.GetAwaiter().GetResult();
            }
            return new StorageReport(1L << 40, 1L << 40);
        }));
        _server.Deliver("INBOX", TestMailServer.Message("Already copied", Monday));
        var (client, kept, root) = await ConnectAsync(app);
        var engine = app.Services.GetRequiredService<MailEngine>();
        var route = $"/api/mail/accounts/{kept}?keep=false";
        Task<HttpResponseMessage> first;
        try
        {
            Volatile.Write(ref hold, 1);
            _server.Deliver("INBOX", TestMailServer.Message("Copy in progress", Monday.AddHours(1)));
            engine.Poke(kept);
            await copying.Task.WaitAsync(TimeSpan.FromSeconds(10));
            first = client.DeleteAsync(route);
            await Until(() => engine.Status(kept) is null, () => "The connected mail copy isn't stopping.");

            var second = await client.DeleteAsync(route).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
            Assert.True(Store(root).Keeps(kept));
        }
        finally { resume.TrySetResult(); }

        (await first).EnsureSuccessStatusCode();
        Assert.False(Store(root).Keeps(kept));
    }

    [Fact]
    public async Task A_copy_kept_after_disconnecting_can_be_deleted_later_by_its_owner_alone()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Here twice", Monday));
        var headerOnly = _server.Deliver("INBOX", TestMailServer.Message("Not downloaded", Monday.AddHours(1)));
        _server.WithheldBodies[headerOnly] = true;
        await using var app = CreateApp();
        var (client, kept, root) = await ConnectAsync(app);
        using (var index = Store(root).OpenIndex())
            Assert.Equal((2, 1), (index.Counts(kept).Messages, index.Counts(kept).Downloaded));
        (await client.DeleteAsync($"/api/mail/accounts/{kept}?keep=true")).EnsureSuccessStatusCode();
        // The same address connected again is another account, with a copy of its own.
        var response = await client.PostAsJsonAsync("/api/mail/accounts", Connection());
        var again = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!;
        await PassesAsync(app, again, 1);
        async Task<JsonElement[]> ListedAsync() => [.. (await client.GetFromJsonAsync<JsonElement>("/api/mail/mailboxes"))
            .GetProperty("accounts").EnumerateArray()];
        var listed = await ListedAsync();
        Assert.Equal([again, kept], listed.Select(account => account.GetProperty("id").GetString()));
        Assert.Equal(JsonValueKind.Null, listed[0].GetProperty("messages").ValueKind);
        Assert.Equal(1, listed[1].GetProperty("messages").GetInt64());
        Assert.Equal(0, listed[1].GetProperty("onlyInUncloud").GetInt64());
        var rebuilding = new MailReader(Store(root)).Mailboxes([], keptCountsReady: false).Accounts.Single(account => account.Id == kept);
        Assert.Null(rebuilding.Messages);
        Assert.Null(rebuilding.OnlyInUncloud);

        // Nobody else can, and it isn't deleted without saying so.
        var bo = await app.AddUserAsync(client, "bo", mail: true);
        Assert.Equal(HttpStatusCode.NotFound, (await bo.DeleteAsync($"/api/mail/accounts/{kept}?keep=false")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/mail/accounts/{kept}")).StatusCode);
        Assert.Single(Directory.GetFiles(Store(root).MessagesOf(kept), "*.eml"));

        var deleted = await client.DeleteAsync($"/api/mail/accounts/{kept}?keep=false");
        deleted.EnsureSuccessStatusCode();
        var said = await deleted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(said.GetProperty("disconnected").GetBoolean());
        Assert.True(said.GetProperty("copyDeleted").GetBoolean());

        Assert.False(Directory.Exists(Path.Combine(root, MailStore.DirectoryName, kept)));
        Assert.Equal(again, Assert.Single(await ListedAsync()).GetProperty("id").GetString());
        Assert.Single(Directory.GetFiles(Store(root).MessagesOf(again), "*.eml"));
        Assert.NotNull(app.Services.GetRequiredService<MailEngine>().Status(again));
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/mail/accounts/{kept}?keep=false")).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Deleting_a_copy_never_follows_a_link_out_of_the_mail_folder(bool whole)
    {
        if (OperatingSystem.IsWindows()) return;
        var account = new string('a', 32);
        var root = Directory.CreateDirectory(Path.Combine(_host, "linked")).FullName;
        var elsewhere = Directory.CreateDirectory(Path.Combine(_host, "elsewhere", account)).FullName;
        var theirs = Path.Combine(elsewhere, "theirs.txt");
        File.WriteAllText(theirs, "Not mail");
        var mail = Path.Combine(root, MailStore.DirectoryName);
        // The mail folder itself a link, or the account's folder in it.
        if (whole) Directory.CreateSymbolicLink(mail, Path.GetDirectoryName(elsewhere)!);
        else Directory.CreateSymbolicLink(Path.Combine(Directory.CreateDirectory(mail).FullName, account), elsewhere);

        Assert.Throws<LibraryException>(() => Store(root).Delete(account));
        Assert.True(File.Exists(theirs));
    }

    [Fact]
    public async Task A_kept_copy_whose_files_couldnt_be_deleted_is_still_listed_to_delete_again()
    {
        if (OperatingSystem.IsWindows()) return;
        _server.Deliver("INBOX", TestMailServer.Message("Stuck", Monday));
        await using var app = CreateApp();
        var (client, kept, root) = await ConnectAsync(app);
        (await client.DeleteAsync($"/api/mail/accounts/{kept}?keep=true")).EnsureSuccessStatusCode();
        var messages = Store(root).MessagesOf(kept);
        var mode = File.GetUnixFileMode(messages);
        File.SetUnixFileMode(messages, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.ThrowsAny<Exception>(() => Store(root).Delete(kept));
            using var index = Store(root).OpenIndex();
            Assert.Equal(1, index.Counts(kept).Messages);
        }
        finally { File.SetUnixFileMode(messages, mode); }

        (await client.DeleteAsync($"/api/mail/accounts/{kept}?keep=false")).EnsureSuccessStatusCode();
        Assert.False(Store(root).Keeps(kept));
    }

    [Fact]
    public async Task Turning_a_person_off_stops_their_mail_and_turning_them_on_starts_it()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Hello", Monday));
        await using var app = CreateApp();
        var admin = await app.SignUpAsync("ada", mail: true);
        await TestHost.SetHostRootAsync(admin, _host);
        var bo = await app.AddUserAsync(admin, "bo", mail: true);
        var response = await bo.PostAsJsonAsync("/api/mail/accounts", Connection());
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!;
        await PassesAsync(app, id, 1);
        var boId = (await bo.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user").GetProperty("id").GetString();
        var engine = app.Services.GetRequiredService<MailEngine>();

        (await admin.PatchAsJsonAsync($"/api/users/{boId}", new { disabled = true })).EnsureSuccessStatusCode();
        Assert.Null(engine.Status(id));

        (await admin.PatchAsJsonAsync($"/api/users/{boId}", new { disabled = false })).EnsureSuccessStatusCode();
        await PassesAsync(app, id, 1);

        // Their copy is in their folder, not the administrator's.
        Assert.False(Directory.Exists(Path.Combine(await TestHost.UserRootAsync(admin), MailStore.DirectoryName, id)));
    }

    [Fact]
    public async Task Mail_is_off_for_a_person_until_an_administrator_turns_it_on()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Hello", Monday));
        await using var app = CreateApp();
        var admin = await app.SignUpAsync("ada");
        await TestHost.SetHostRootAsync(admin, _host);
        var bo = await app.AddUserAsync(admin, "bo");
        var boId = (await bo.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user").GetProperty("id").GetString();
        var engine = app.Services.GetRequiredService<MailEngine>();

        // Off, which everybody starts as, the administrator too: nothing under /api/mail answers, and it says why.
        Assert.False((await bo.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("mail").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/mail/accounts")).StatusCode);
        var refused = await bo.PostAsJsonAsync("/api/mail/accounts", Connection());
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("An admin can turn it on under People",
            (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        Assert.Equal(0, _server.ImapSignIns);
        // Only an administrator turns it on, and only for somebody who's here.
        Assert.Equal(HttpStatusCode.Forbidden, (await bo.PutAsJsonAsync($"/api/users/{boId}/mail", new { on = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync("/api/users/nobody/mail", new { on = true })).StatusCode);

        // On: they connect an account, and it's copied.
        await TestHost.TurnMailAsync(admin, "bo", on: true);
        Assert.True((await bo.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("mail").GetBoolean());
        var response = await bo.PostAsJsonAsync("/api/mail/accounts", Connection());
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!;
        await PassesAsync(app, id, 1);
        var copy = Path.Combine(await TestHost.UserRootAsync(bo), MailStore.DirectoryName, id);
        Assert.True(Directory.Exists(copy));

        // Off again: the copy stops, nothing under /api/mail answers, and the account and its copy are kept.
        await TestHost.TurnMailAsync(admin, "bo", on: false);
        Assert.Null(engine.Status(id));
        Assert.Equal(HttpStatusCode.Forbidden, (await bo.GetAsync("/api/mail/conversations?mailbox=inbox")).StatusCode);
        var mail = (await admin.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray()
            .Single(person => person.GetProperty("username").GetString() == "bo").GetProperty("mail");
        Assert.False(mail.GetProperty("on").GetBoolean());
        Assert.Equal(1, mail.GetProperty("accounts").GetInt32());
        Assert.True(Directory.Exists(copy));

        // Turning the person off and on again leaves their mail off, as does Uncloud starting again.
        (await admin.PatchAsJsonAsync($"/api/users/{boId}", new { disabled = true })).EnsureSuccessStatusCode();
        (await admin.PatchAsJsonAsync($"/api/users/{boId}", new { disabled = false })).EnsureSuccessStatusCode();
        engine.StartAll();
        Assert.Null(engine.Status(id));

        // On again: the account copies again, from the copy it had.
        await TestHost.TurnMailAsync(admin, "bo", on: true);
        await PassesAsync(app, id, 1);
        // Turning them off signed them out.
        bo = await app.SignInAsync("bo");
        Assert.Single((await bo.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray());
    }

    [Fact]
    public async Task A_folder_already_syncing_keeps_the_copy_out()
    {
        await using var app = CreateApp();
        var client = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(client, _host);
        var root = await TestHost.UserRootAsync(client);
        var ignore = Path.Combine(root, SyncService.IgnoreFile);
        await File.WriteAllTextAsync(ignore, ".homebase\n(?d).DS_Store\n");

        app.Services.GetRequiredService<MailEngine>().StartAll();

        var lines = await File.ReadAllLinesAsync(ignore);
        Assert.Contains(".mail", lines);
        Assert.Contains(".homebase", lines);
    }
}
