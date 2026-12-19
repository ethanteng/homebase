using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using MailKit;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using MailStore = Homebase.Core.Mail.MailStore;

namespace Homebase.Tests.Mail;

/// <summary>
/// Uncloud's All Mail (docs/mail.md, All Mail): everything in the copy but Uncloud's Trash and Junk, the same for every
/// provider, for each account and for all of them together; read newest first a page at a time without grouping every
/// message there is, which a large copy is checked for.
/// </summary>
public sealed class MailAllMailTests(ITestOutputHelper output) : IAsyncDisposable
{
    private const string Account = "0123456789abcdef0123456789abcdef";
    private const string Gmail = "fedcba9876543210fedcba9876543210";
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly TestMailServer _server = new();

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private MailStore Store() => new(Directory.CreateDirectory(Path.Combine(_temporary, "Person")).FullName);

    private static MessageDetails Details(uint uid, string messageId, int hour, string? subject = null, ulong? gmailId = null,
        IReadOnlyList<string>? labels = null, MessageFlags flags = MessageFlags.None) =>
        new(uid, messageId, null, gmailId, gmailId, subject ?? messageId, "Friend <friend@elsewhere.test>", "someone@example.test",
            Monday.AddHours(hour), Monday.AddHours(hour), 100, flags, null, labels);

    private static string[] Subjects(MailReader reader, string mailbox, string? query = null) =>
        [.. reader.Conversations(mailbox, query, null, 100).Conversations.Select(conversation => conversation.Subject!).Order()];

    /// <summary>
    /// An account like most: an inbox, Sent, Drafts, Archive, a folder of its own, Junk and Trash, and no folder of all
    /// mail. And a Gmail account, whose labels are its mailboxes.
    /// </summary>
    private static MailStore Filled(MailStore store)
    {
        using var index = store.OpenIndex();
        index.SetFolders(Account, [("INBOX", MailRoles.Inbox), ("Sent", MailRoles.Sent), ("Drafts", MailRoles.Drafts),
            ("Archive", MailRoles.Archive), ("Projects", null), ("Junk", MailRoles.Junk), ("Trash", MailRoles.Trash)]);
        index.Record(Account, "INBOX", 1, Details(1, "inbox@elsewhere.test", 1));
        index.Record(Account, "Sent", 1, Details(1, "sent@elsewhere.test", 2));
        index.Record(Account, "Drafts", 1, Details(1, "draft@elsewhere.test", 3));
        index.Record(Account, "Archive", 1, Details(1, "archived@elsewhere.test", 4));
        index.Record(Account, "Projects", 1, Details(1, "filed@elsewhere.test", 5));
        // In two folders: one message, there once.
        index.Record(Account, "INBOX", 1, Details(2, "both@elsewhere.test", 6));
        index.Record(Account, "Projects", 1, Details(2, "both@elsewhere.test", 6));
        index.Record(Account, "Junk", 1, Details(1, "junk@elsewhere.test", 7));
        index.Record(Account, "Trash", 1, Details(1, "binned@elsewhere.test", 8));
        index.Record(Account, "INBOX", 1, Details(3, "deleted-here@elsewhere.test", 9));

        index.SetFolders(Gmail, [("[Gmail]/All Mail", MailRoles.All), ("[Gmail]/Spam", MailRoles.Junk)]);
        index.Record(Gmail, "[Gmail]/All Mail", 1, Details(1, "g-inbox@elsewhere.test", 10, gmailId: 1, labels: [@"\Inbox"]));
        index.Record(Gmail, "[Gmail]/All Mail", 1, Details(2, "g-family@elsewhere.test", 11, gmailId: 2, labels: ["Family"]));
        index.Record(Gmail, "[Gmail]/All Mail", 1, Details(3, "g-sent@elsewhere.test", 12, gmailId: 3, labels: [@"\Sent"]));
        index.Record(Gmail, "[Gmail]/All Mail", 1, Details(4, "g-draft@elsewhere.test", 13, gmailId: 4, labels: [@"\Draft"]));
        index.Record(Gmail, "[Gmail]/All Mail", 1, Details(5, "g-archived@elsewhere.test", 14, gmailId: 5));
        index.Record(Gmail, "[Gmail]/Spam", 1, Details(1, "g-spam@elsewhere.test", 15, gmailId: 6));
        // Only in Trash at the provider: in Uncloud's Trash once settled.
        index.Settle(Account, Monday.AddDays(1));
        index.Settle(Gmail, Monday.AddDays(1));
        return store;
    }

    /// <summary>Puts a message into Uncloud's Trash, or makes it one Uncloud took off the server and keeps.</summary>
    private static void Change(MailStore store, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(store.Root, MailStore.IndexName)};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string[] Mine => ["archived@elsewhere.test", "both@elsewhere.test", "draft@elsewhere.test", "filed@elsewhere.test",
        "inbox@elsewhere.test", "kept@elsewhere.test", "sent@elsewhere.test"];

    private static string[] Gmails => ["g-archived@elsewhere.test", "g-draft@elsewhere.test", "g-family@elsewhere.test",
        "g-inbox@elsewhere.test", "g-sent@elsewhere.test"];

    private static MailStore WithKept(MailStore store)
    {
        Filled(store);
        // Deleted in Uncloud; and one Uncloud took off the server, in Archive when it left; and one it took off from Junk.
        Change(store, $"""
            UPDATE messages SET deleted_at = '2026-12-01T00:00:00Z' WHERE message_id = 'deleted-here@elsewhere.test';
            INSERT INTO messages(account, file, message_id, subject, received_at, received, conversation, removed)
            VALUES ('{Account}', 'kept-1', 'kept@elsewhere.test', 'kept@elsewhere.test', '2026-11-30T09:00:00Z', 1, NULL, 1),
                   ('{Account}', 'kept-2', 'kept-junk@elsewhere.test', 'kept-junk@elsewhere.test', '2026-11-30T09:00:00Z', 2, NULL, 1);
            UPDATE messages SET conversation = id WHERE file IN ('kept-1', 'kept-2');
            INSERT INTO kept(message, folder, role) SELECT id, 'Archive', 'archive' FROM messages WHERE file = 'kept-1';
            INSERT INTO kept(message, folder, role) SELECT id, 'Junk', 'junk' FROM messages WHERE file = 'kept-2';
            INSERT INTO search(rowid, sender, recipients, subject, body, attachments)
            SELECT id, '', '', subject, '', '' FROM messages WHERE file IN ('kept-1', 'kept-2');
            """);
        return store;
    }

    [Fact]
    public void All_Mail_is_everything_but_Trash_and_Junk_for_each_account_and_together()
    {
        var reader = new MailReader(WithKept(Store()));

        Assert.Equal(Mine, Subjects(reader, $"{Account}:all"));
        Assert.Equal(Gmails, Subjects(reader, $"{Gmail}:all"));
        Assert.Equal([.. Mine.Concat(Gmails).Order()], Subjects(reader, "all"));
        // What's left out is where it was.
        Assert.Equal(["binned@elsewhere.test", "deleted-here@elsewhere.test"], Subjects(reader, $"{Account}:trash"));
        Assert.Equal(["g-spam@elsewhere.test", "junk@elsewhere.test", "kept-junk@elsewhere.test"], Subjects(reader, "junk"));
        // The message in two folders is one conversation of one message.
        var both = reader.Conversations($"{Account}:all", null, null, 100).Conversations.Single(each => each.Subject == "both@elsewhere.test");
        Assert.Equal(1, both.Messages);
    }

    [Fact]
    public void Every_account_has_All_Mail_after_Drafts_and_before_Junk_with_nothing_counted()
    {
        var reader = new MailReader(Filled(Store()));
        var boxes = reader.Mailboxes([]);

        Assert.Equal(["Inbox", "Starred", "Sent", "Drafts", "All Mail", "Junk", "Trash"], boxes.Together.Select(box => box.Name));
        var all = boxes.Together.Single(box => box.Role == MailRoles.All);
        Assert.Equal(("all", (long?)null), (all.Id, all.Unread));

        // No folder of all mail at this provider; all the same, as at Gmail.
        var mine = boxes.Accounts.Single(account => account.Id == Account).Mailboxes;
        Assert.Equal(["Inbox", "Starred", "Sent", "Drafts", "Archive", "All Mail", "Junk", "Trash", "Projects"], mine.Select(box => box.Name));
        Assert.Equal((Account + ":all", (long?)null), mine.Where(box => box.Role == MailRoles.All).Select(box => (box.Id, box.Unread)).Single());
        var gmail = boxes.Accounts.Single(account => account.Id == Gmail).Mailboxes;
        Assert.Equal(["Inbox", "Starred", "Sent", "Drafts", "All Mail", "Spam", "Trash", "Family"], gmail.Select(box => box.Name));
        // Inbox still counts what's unread, as before.
        Assert.Equal(4, boxes.Together.Single(box => box.Role == MailRoles.Inbox).Unread);
    }

    [Fact]
    public void Searching_All_Mail_finds_what_it_holds_and_nothing_in_Trash_or_Junk()
    {
        var reader = new MailReader(WithKept(Store()));

        Assert.Equal(["g-sent@elsewhere.test", "sent@elsewhere.test"], Subjects(reader, "all", "sent"));
        Assert.Equal(["sent@elsewhere.test"], Subjects(reader, $"{Account}:all", "sent"));
        Assert.Equal(["kept@elsewhere.test"], Subjects(reader, "all", "kept"));
        Assert.Empty(Subjects(reader, "all", "junk"));
        Assert.Empty(Subjects(reader, "all", "binned"));
        Assert.Equal(["g-spam@elsewhere.test"], Subjects(reader, null!, "spam"));
    }

    [Fact]
    public void Archived_Gmail_mail_marked_as_junk_leaves_All_Mail_at_once_and_the_apps_are_told()
    {
        var store = Filled(Store());
        var reader = new MailReader(store);
        long id;
        using (var index = store.OpenIndex()) id = index.Find(Gmail, "g-archived@elsewhere.test")!.Value.Id;
        var cursor = reader.Changes(null).Cursor;

        // Nothing of it changes but what's waiting for Gmail: no inbox label to take off, and All Mail is where it stays
        // until Gmail has moved it to Spam.
        using (var index = store.OpenIndex()) index.Act(id, MailActionKinds.Spam, null, Monday.AddDays(2), queue: true, delete: (_, _) => { });
        Assert.DoesNotContain("g-archived@elsewhere.test", Subjects(reader, $"{Gmail}:all"));
        var changed = reader.Changes(cursor);
        long conversation;
        using (var index = store.OpenIndex()) conversation = index.ConversationOf(id)!.Value;
        Assert.Equal([conversation], changed.Conversations);

        // Undone, as when Gmail refuses: back, and told of again.
        Change(store, "DELETE FROM actions");
        Assert.Contains("g-archived@elsewhere.test", Subjects(reader, $"{Gmail}:all"));
        Assert.Equal([conversation], reader.Changes(changed.Cursor).Conversations);
    }

    [Fact]
    public void Once_the_provider_has_moved_it_to_Junk_dropping_the_action_leaves_it_out_of_All_Mail()
    {
        var store = Filled(Store());
        var reader = new MailReader(store);
        long archived;
        long inbox;
        using (var index = store.OpenIndex())
        {
            archived = index.Find(Gmail, "g-archived@elsewhere.test")!.Value.Id;
            inbox = index.Find(Account, "inbox@elsewhere.test")!.Value.Id;
        }

        // Archived Gmail mail stays in the provider's All Mail until Junk is read, so the action was all that kept it
        // out. A plain inbox message loses that place at once and would otherwise be nowhere, which All Mail holds.
        void Finish(string account, long message, MailPlace junk)
        {
            using var index = store.OpenIndex();
            index.Act(message, MailActionKinds.Spam, null, Monday.AddDays(2), queue: true, delete: (_, _) => { });
            var action = index.Pending(account).Single(pending => pending.Message == message).Id;
            index.SpamFinished(account, message, action, [junk]);
        }

        Finish(Gmail, archived, new MailPlace("[Gmail]/Spam", MailRoles.Junk, 1, 99));
        Finish(Account, inbox, new MailPlace("Junk", MailRoles.Junk, 1, 99));

        Assert.DoesNotContain("g-archived@elsewhere.test", Subjects(reader, $"{Gmail}:all"));
        Assert.DoesNotContain("inbox@elsewhere.test", Subjects(reader, $"{Account}:all"));
        Assert.DoesNotContain("g-archived@elsewhere.test", Subjects(reader, "all"));
        Assert.Equal(["g-archived@elsewhere.test", "g-spam@elsewhere.test", "inbox@elsewhere.test", "junk@elsewhere.test"],
            Subjects(reader, "junk"));
    }

    [Fact]
    public void Gmail_spam_marked_not_junk_is_back_in_All_Mail_at_once_on_the_server_or_kept()
    {
        var store = Filled(Store());
        // Labelled Spam as Gmail says it: one still on Gmail's server, one Uncloud took off and keeps, whose labels it
        // doesn't read again.
        using (var index = store.OpenIndex())
            index.Record(Gmail, "[Gmail]/Spam", 1, Details(2, "g-labelled@elsewhere.test", 16, gmailId: 7, labels: [@"\Spam"]));
        Change(store, $"""
            INSERT INTO messages(account, file, message_id, gmail_id, subject, received_at, received, conversation, removed)
            VALUES ('{Gmail}', 'kept-spam', 'g-kept-spam@elsewhere.test', 8, 'g-kept-spam@elsewhere.test', '2026-11-30T09:00:00Z', 3, NULL, 1);
            UPDATE messages SET conversation = id WHERE file = 'kept-spam';
            INSERT INTO kept(message, folder, role) SELECT id, '[Gmail]/Spam', 'junk' FROM messages WHERE file = 'kept-spam';
            INSERT INTO labels(message, label) SELECT id, '\Spam' FROM messages WHERE file = 'kept-spam';
            INSERT INTO search(rowid, sender, recipients, subject, body, attachments)
            SELECT id, '', '', subject, '', '' FROM messages WHERE file = 'kept-spam';
            """);
        var reader = new MailReader(store);
        Assert.Equal(["g-kept-spam@elsewhere.test", "g-labelled@elsewhere.test", "g-spam@elsewhere.test"], Subjects(reader, $"{Gmail}:junk"));

        using (var index = store.OpenIndex())
            foreach (var messageId in new[] { "g-labelled@elsewhere.test", "g-kept-spam@elsewhere.test" })
                index.Act(index.Find(Gmail, messageId)!.Value.Id, MailActionKinds.NotSpam, null, Monday.AddDays(2), queue: true,
                    delete: (_, _) => { });

        Assert.Equal(["g-spam@elsewhere.test"], Subjects(reader, $"{Gmail}:junk"));
        Assert.Equal(["g-inbox@elsewhere.test", "g-kept-spam@elsewhere.test", "g-labelled@elsewhere.test"], Subjects(reader, $"{Gmail}:inbox"));
        Assert.Equal([.. Gmails.Append("g-kept-spam@elsewhere.test").Append("g-labelled@elsewhere.test").Order()],
            Subjects(reader, $"{Gmail}:all"));
    }

    [Fact]
    public void Pages_of_All_Mail_are_each_conversation_once_newest_first_by_its_newest_message_in_it()
    {
        var store = Store();
        using (var index = store.OpenIndex())
        {
            index.SetFolders(Account, [("INBOX", MailRoles.Inbox), ("Junk", MailRoles.Junk)]);
            index.SetFolders(Gmail, [("[Gmail]/All Mail", MailRoles.All)]);
            for (uint number = 1; number <= 60; number++)
            {
                // Conversations of one to three messages, some arriving at the same moment as another's.
                var hour = (int)(number / 2);
                var details = Details(number, $"m{number}@elsewhere.test", hour) with
                {
                    InReplyTo = number % 3 == 0 ? $"m{number - 1}@elsewhere.test" : null,
                };
                // Its newest message in Junk: the conversation is dated by the one before.
                index.Record(Account, number % 9 == 0 ? "Junk" : "INBOX", 1, details);
                index.Record(Gmail, "[Gmail]/All Mail", 1, Details(number, $"g{number}@elsewhere.test", hour, gmailId: number));
            }
        }
        Change(store, "UPDATE messages SET deleted_at = '2026-12-01T00:00:00Z' WHERE message_id IN ('m20@elsewhere.test', 'g7@elsewhere.test')");

        var reader = new MailReader(store);
        foreach (var mailbox in new[] { "all", $"{Account}:all", $"{Gmail}:all" })
        {
            var read = new List<(long, DateTimeOffset)>();
            string? before = null;
            do
            {
                var page = reader.Conversations(mailbox, null, before, 7);
                read.AddRange(page.Conversations.Select(conversation => (conversation.Id, conversation.Latest)));
                before = page.Next;
            } while (before is not null);
            Assert.Equal(Expected(store, mailbox), read);
        }
    }

    /// <summary>Every conversation of All Mail in order, worked out the plain way: grouping every message in it.</summary>
    private static List<(long, DateTimeOffset)> Expected(MailStore store, string mailbox)
    {
        var account = mailbox.Contains(':') ? mailbox.Split(':')[0] : null;
        using var connection = new SqliteConnection($"Data Source={Path.Combine(store.Root, MailStore.IndexName)};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT m.conversation, MAX(m.received) FROM messages m
            WHERE m.conversation IS NOT NULL AND {MailIndex.InAllMail("m")}{(account is null ? "" : " AND m.account = $account")}
            GROUP BY m.conversation ORDER BY 2 DESC, 1 DESC
            """;
        if (account is not null) command.Parameters.AddWithValue("$account", account);
        using var reader = command.ExecuteReader();
        var expected = new List<(long, DateTimeOffset)>();
        while (reader.Read()) expected.Add((reader.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1))));
        return expected;
    }

    [Fact]
    public void A_page_of_All_Mail_in_a_large_copy_walks_an_index_and_comes_quickly()
    {
        const int Messages = 150_000;
        var store = Store();
        using (var index = store.OpenIndex())
        {
            index.SetFolders(Account, [("INBOX", MailRoles.Inbox), ("Archive", MailRoles.Archive), ("Junk", MailRoles.Junk)]);
            index.SetFolders(Gmail, [("[Gmail]/All Mail", MailRoles.All)]);
        }
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(store.Root, MailStore.IndexName)};Pooling=False"))
        {
            connection.Open();
            using var transaction = connection.BeginTransaction();
            using var message = connection.CreateCommand();
            message.CommandText = """
                INSERT INTO messages(id, account, file, received_at, received, conversation, deleted_at, flags)
                VALUES ($id, $account, $file, '2026-11-30T09:00:00Z', $received, $conversation, $deleted, 1)
                """;
            using var location = connection.CreateCommand();
            location.CommandText = "INSERT INTO locations(account, folder, uid, message) VALUES ($account, $folder, $id, $id)";
            var start = Monday.ToUnixTimeMilliseconds();
            for (var id = 1; id <= Messages; id++)
            {
                // A fifth of it Gmail's; conversations of about three; a little in Junk and in Uncloud's Trash.
                var account = id % 5 == 0 ? Gmail : Account;
                message.Parameters.Clear();
                message.Parameters.AddWithValue("$id", id);
                message.Parameters.AddWithValue("$account", account);
                message.Parameters.AddWithValue("$file", $"f-{id}");
                message.Parameters.AddWithValue("$received", start + id * 60_000L);
                message.Parameters.AddWithValue("$conversation", id - id % 3 + (id % 3 == 0 ? 0 : 3) + (account == Gmail ? 1_000_000 : 0));
                message.Parameters.AddWithValue("$deleted", id % 97 == 0 ? "2026-12-01T00:00:00Z" : DBNull.Value);
                message.ExecuteNonQuery();
                location.Parameters.Clear();
                location.Parameters.AddWithValue("$account", account);
                location.Parameters.AddWithValue("$folder", account == Gmail ? "[Gmail]/All Mail" : id % 41 == 0 ? "Junk" : id % 2 == 0 ? "Archive" : "INBOX");
                location.Parameters.AddWithValue("$id", id);
                location.ExecuteNonQuery();
            }
            transaction.Commit();
        }

        using (var index = store.OpenIndex())
            foreach (var (account, later) in new[] { ((string?)null, false), (null, true), (Account, false), (Gmail, true) })
            {
                var plan = index.AllMailPlan(account, later);
                output.WriteLine(string.Join(Environment.NewLine, plan));
                // Newest first along an index on when they arrived, stopping once the page is full; not every message
                // gathered up and sorted.
                Assert.Contains(plan, step => step.Contains(account is null ? "ix_messages_received" : "ix_messages_account_received"));
                Assert.DoesNotContain(plan, step => step.Contains("USE TEMP B-TREE FOR ORDER BY"));
                // Whether something newer is in the conversation, along the conversation's own messages.
                Assert.Contains(plan, step => step.StartsWith("SEARCH n USING INDEX ix_messages_conversation"));
            }

        // An app's page, of the accounts it may read (docs/connected-apps.md): the same, of both and of one, with a few held back.
        using (var index = store.OpenIndex())
            foreach (var accounts in new[] { new[] { Account, Gmail }, [Gmail] })
            {
                var within = new MailWithin(accounts);
                var plan = index.AppPlan(MailRoles.All, within, null);
                output.WriteLine(string.Join(Environment.NewLine, plan));
                Assert.Contains(plan, step => step.Contains("ix_messages_received"));
                Assert.DoesNotContain(plan, step => step.Contains("USE TEMP B-TREE FOR ORDER BY"));
                var clock = Stopwatch.StartNew();
                var page = index.AppPage(MailRoles.All, within, null, null, 50, (_, _) => false);
                output.WriteLine($"An app's page of {accounts.Length}: {clock.Elapsed.TotalMilliseconds:0} ms");
                Assert.Equal(Expected(store, accounts.Length == 1 ? $"{Gmail}:all" : "all").Take(50).Select(one => one.Item1), page.Select(one => one.Conversation));
                foreach (var (what, place, some) in new[]
                {
                    ("before a day, far back", MailRoles.All, within with { Until = Monday.AddDays(10) }),
                    ("of the inbox", MailRoles.Inbox, within),
                })
                {
                    clock.Restart();
                    index.AppPage(place, some, null, null, 50, (_, _) => false);
                    output.WriteLine($"The same, {what}: {clock.Elapsed.TotalMilliseconds:0} ms");
                }
            }

        var reader = new MailReader(store);
        foreach (var mailbox in new[] { "all", $"{Account}:all", $"{Gmail}:all" })
        {
            var clock = Stopwatch.StartNew();
            var expected = Expected(store, mailbox);
            output.WriteLine($"{mailbox}: grouping every message in it took {clock.Elapsed.TotalMilliseconds:0} ms");
            clock.Restart();
            var first = reader.Conversations(mailbox, null, null, 50);
            var firstTook = clock.Elapsed;
            Assert.Equal(expected.Take(50), first.Conversations.Select(conversation => (conversation.Id, conversation.Latest)));

            // A page far down, as after scrolling a long way.
            var (conversation, latest) = expected[expected.Count / 2];
            clock.Restart();
            var deep = reader.Conversations(mailbox, null, $"{latest.ToUnixTimeMilliseconds()}.{conversation}", 50);
            var deepTook = clock.Elapsed;
            Assert.Equal(expected.Skip(expected.Count / 2 + 1).Take(50), deep.Conversations.Select(each => (each.Id, each.Latest)));
            output.WriteLine($"{mailbox}: {expected.Count} conversations; first page {firstTook.TotalMilliseconds:0} ms, one halfway {deepTook.TotalMilliseconds:0} ms");
            // Generous, for a slow machine running other tests at once: a page takes milliseconds.
            Assert.True(firstTook < TimeSpan.FromSeconds(2) && deepTook < TimeSpan.FromSeconds(2), $"{mailbox} took {firstTook} and {deepTook}.");
        }
    }

    // What the provider does: against a test server, through the API.

    private TestHost CreateApp() => new(Path.Combine(_temporary, "Config"), mail: new MailOptions
    {
        PinnedCertificates = [_server.Fingerprint],
        AskEvery = TimeSpan.FromSeconds(30),
        RetryAfter = TimeSpan.FromMilliseconds(200),
        Timeout = TimeSpan.FromSeconds(10),
    });

    private async Task<(HttpClient Client, string Id)> ConnectAsync(TestHost app)
    {
        var client = await app.SignUpAsync(mail: true);
        var host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);
        await TestHost.SetHostRootAsync(client, host);
        var response = await client.PostAsJsonAsync("/api/mail/accounts", new
        {
            address = _server.Address,
            password = _server.Password,
            provider = "custom",
            imap = new { host = "127.0.0.1", port = _server.ImapPort, security = "starttls" },
            smtp = new { host = "127.0.0.1", port = _server.SmtpPort, security = "starttls" },
        });
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!;
        await MailCopyTests.PassesAsync(app, id, 1);
        return (client, id);
    }

    private static async Task<string[]> SubjectsAsync(HttpClient client, string mailbox) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations?mailbox={Uri.EscapeDataString(mailbox)}"))
            .GetProperty("conversations").EnumerateArray().Select(conversation => conversation.GetProperty("subject").GetString()!).Order()];

    private static async Task<long> ConversationAsync(HttpClient client, string mailbox, string subject) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations?mailbox={Uri.EscapeDataString(mailbox)}"))
            .GetProperty("conversations").EnumerateArray().Single(each => each.GetProperty("subject").GetString() == subject)
            .GetProperty("id").GetInt64();

    private static async Task ActAsync(HttpClient client, string action, long conversation) =>
        (await client.PostAsJsonAsync("/api/mail/messages/actions", new { action, conversations = new[] { conversation } }))
        .EnsureSuccessStatusCode();

    private static async Task LookAsync(TestHost app, string id)
    {
        var engine = app.Services.GetRequiredService<MailEngine>();
        var passes = engine.Status(id)!.Passes;
        engine.Poke(id);
        await MailCopyTests.PassesAsync(app, id, passes + 1);
        engine.Poke(id);
        await MailCopyTests.PassesAsync(app, id, passes + 2);
    }

    [Fact]
    public async Task A_provider_whose_All_Mail_holds_its_Trash_has_Uncloud_s_All_Mail_without_it()
    {
        // As Zoho's and Proton's do: a message in Trash is in All Mail too.
        _server.AddFolder("All Mail", "\\All");
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver(TestMailServer.Message("Kept", Monday, messageId: "kept@elsewhere.test"), "INBOX", "All Mail");
        _server.Deliver(TestMailServer.Message("Binned", Monday.AddHours(1), messageId: "binned@elsewhere.test"), "Trash", "All Mail");
        _server.Deliver(TestMailServer.Message("Filed", Monday.AddHours(2), messageId: "filed@elsewhere.test"), "All Mail");
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app);

        Assert.Equal(["Filed", "Kept"], await SubjectsAsync(client, $"{id}:all"));
        Assert.Equal(["Filed", "Kept"], await SubjectsAsync(client, "all"));
        Assert.Equal(["Binned"], await SubjectsAsync(client, "trash"));
        // Listed once, where everyone's is, and not again among its folders.
        var mailboxes = await client.GetFromJsonAsync<JsonElement>("/api/mail/mailboxes");
        var names = mailboxes.GetProperty("accounts")[0].GetProperty("mailboxes").EnumerateArray()
            .Select(box => box.GetProperty("name").GetString()).ToList();
        Assert.Single(names, name => name == "All Mail");
    }

    [Fact]
    public async Task What_s_done_in_All_Mail_is_done_as_anywhere_and_archived_mail_stays_there()
    {
        // No folder of all mail at this provider.
        _server.AddFolder("Sent", "\\Sent");
        _server.AddFolder("Archive", "\\Archive");
        _server.AddFolder("Junk", "\\Junk");
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("To archive", Monday, messageId: "archive@elsewhere.test"));
        _server.Deliver("INBOX", TestMailServer.Message("To delete", Monday.AddHours(1), messageId: "delete@elsewhere.test"));
        _server.Deliver("INBOX", TestMailServer.Message("To junk", Monday.AddHours(2), messageId: "junk@elsewhere.test"));
        _server.Deliver("Sent", TestMailServer.Message("Written", Monday.AddHours(3), messageId: "sent@elsewhere.test"));
        _server.Deliver("Junk", TestMailServer.Message("Offer", Monday.AddHours(4), messageId: "offer@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app);
        Assert.Equal(["To archive", "To delete", "To junk", "Written"], await SubjectsAsync(client, $"{id}:all"));

        await ActAsync(client, MailActionKinds.Archive, await ConversationAsync(client, $"{id}:all", "To archive"));
        await ActAsync(client, MailActionKinds.Delete, await ConversationAsync(client, $"{id}:all", "To delete"));
        await ActAsync(client, MailActionKinds.Spam, await ConversationAsync(client, $"{id}:all", "To junk"));
        Assert.Equal(["To archive", "Written"], await SubjectsAsync(client, $"{id}:all"));
        Assert.DoesNotContain("To archive", await SubjectsAsync(client, "inbox"));

        // And so once the provider has done it too.
        await LookAsync(app, id);
        Assert.Single(_server.Uids("Archive"));
        Assert.Equal(["To archive", "Written"], await SubjectsAsync(client, $"{id}:all"));
        Assert.Equal(["To archive", "Written"], await SubjectsAsync(client, "all"));
        Assert.Equal(["To archive"], await SubjectsAsync(client, $"{id}:archive"));
        Assert.Equal(["To delete"], await SubjectsAsync(client, "trash"));
        Assert.Equal(["Offer", "To junk"], await SubjectsAsync(client, "junk"));
    }

    [Fact]
    public async Task Gmails_All_Mail_is_Uncloud_s_without_Spam_or_Trash()
    {
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Spam", "\\Junk");
        _server.AddFolder("[Gmail]/Trash", "\\Trash");
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("In the inbox", Monday), gmailId: 101, gmailThread: 101, labels: ["\\Inbox"]);
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Labelled", Monday.AddHours(1)), gmailId: 102, gmailThread: 102, labels: ["Family"]);
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Archived", Monday.AddHours(2)), gmailId: 103, gmailThread: 103);
        _server.Deliver("[Gmail]/Spam", TestMailServer.Message("Spam", Monday.AddHours(3)), gmailId: 104, gmailThread: 104);
        _server.Deliver("[Gmail]/Trash", TestMailServer.Message("Binned", Monday.AddHours(4)), gmailId: 105, gmailThread: 105);
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app);

        Assert.Equal(["Archived", "In the inbox", "Labelled"], await SubjectsAsync(client, $"{id}:all"));
        Assert.Equal(["Archived", "In the inbox", "Labelled"], await SubjectsAsync(client, "all"));
        Assert.Equal(["Spam"], await SubjectsAsync(client, "junk"));
    }
}
