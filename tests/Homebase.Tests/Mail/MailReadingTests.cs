using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using MailKit;
using Microsoft.Data.Sqlite;
using MimeKit;
using MailStore = Homebase.Core.Mail.MailStore;

namespace Homebase.Tests.Mail;

/// <summary>
/// Reading the copy: messages put into conversations, mailboxes for every account together and each on its own, pages
/// of conversations newest first, a conversation's messages, search, and what changed since the apps last asked.
/// </summary>
public sealed class MailReadingTests : IAsyncDisposable
{
    private const string Account = "0123456789abcdef0123456789abcdef";
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();

    public MailReadingTests() =>
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private static MessageDetails Details(uint uid, string? messageId, string? inReplyTo = null, DateTimeOffset? received = null,
        string subject = "Hello", ulong? gmailId = null, ulong? thread = null, MessageFlags flags = MessageFlags.None,
        IReadOnlyList<string>? labels = null) =>
        new(uid, messageId, inReplyTo, gmailId, thread, subject, "Friend <friend@elsewhere.test>", "someone@example.test",
            received ?? Monday, received ?? Monday, 100, flags, null, labels);

    private MailStore Store() => new(Directory.CreateDirectory(Path.Combine(_temporary, "Person")).FullName);

    private static long ConversationOf(MailIndex index, string messageId) =>
        index.ConversationOf(index.Find(Account, messageId)!.Value.Id)!.Value;

    [Fact]
    public void Replies_join_their_conversation_whichever_arrives_first()
    {
        var store = Store();
        using var index = store.OpenIndex();
        index.SetFolders(Account, [("INBOX", MailRoles.Inbox)]);
        index.Record(Account, "INBOX", 1, Details(1, "first@elsewhere.test", subject: "Plans"));
        // The answer to the answer arrives before the answer it answers.
        index.Record(Account, "INBOX", 1, Details(3, "third@elsewhere.test", inReplyTo: "<second@elsewhere.test>", subject: "Re: Plans"));
        Assert.NotEqual(ConversationOf(index, "first@elsewhere.test"), ConversationOf(index, "third@elsewhere.test"));

        index.Record(Account, "INBOX", 1, Details(2, "second@elsewhere.test", inReplyTo: "first@elsewhere.test", subject: "Re: Plans"));
        var conversation = ConversationOf(index, "first@elsewhere.test");
        Assert.Equal(conversation, ConversationOf(index, "second@elsewhere.test"));
        Assert.Equal(conversation, ConversationOf(index, "third@elsewhere.test"));
        // Under the first one's number, as the older conversation of the two.
        Assert.Equal(index.Find(Account, "first@elsewhere.test")!.Value.Id, conversation);

        // The same subject alone doesn't make a conversation.
        index.Record(Account, "INBOX", 1, Details(4, "fourth@elsewhere.test", subject: "Plans"));
        Assert.NotEqual(conversation, ConversationOf(index, "fourth@elsewhere.test"));
    }

    [Fact]
    public void References_read_when_a_message_is_downloaded_join_what_In_Reply_To_alone_did_not()
    {
        using var index = Store().OpenIndex();
        index.SetFolders(Account, [("INBOX", MailRoles.Inbox)]);
        index.Record(Account, "INBOX", 1, Details(1, "start@elsewhere.test"));
        // It answers a message this account never got, which answered the first.
        var late = index.Record(Account, "INBOX", 1, Details(2, "late@elsewhere.test", inReplyTo: "missing@elsewhere.test"));
        Assert.NotEqual(ConversationOf(index, "start@elsewhere.test"), ConversationOf(index, "late@elsewhere.test"));

        index.Downloaded(late, "", "", 100, ["<start@elsewhere.test>", "<missing@elsewhere.test>"]);
        Assert.Equal(ConversationOf(index, "start@elsewhere.test"), ConversationOf(index, "late@elsewhere.test"));
    }

    [Fact]
    public void Gmail_conversations_are_Gmails_own()
    {
        using var index = Store().OpenIndex();
        index.SetFolders(Account, [("[Gmail]/All Mail", MailRoles.All)]);
        index.Record(Account, "[Gmail]/All Mail", 1, Details(1, "a@elsewhere.test", gmailId: 1, thread: 1));
        index.Record(Account, "[Gmail]/All Mail", 1, Details(2, "b@elsewhere.test", gmailId: 2, thread: 1));
        // It answers the first, but Gmail put it in a conversation of its own, as Gmail does when the subject changes.
        index.Record(Account, "[Gmail]/All Mail", 1, Details(3, "c@elsewhere.test", inReplyTo: "a@elsewhere.test", gmailId: 3, thread: 3));

        Assert.Equal(ConversationOf(index, "a@elsewhere.test"), ConversationOf(index, "b@elsewhere.test"));
        Assert.NotEqual(ConversationOf(index, "a@elsewhere.test"), ConversationOf(index, "c@elsewhere.test"));
    }

    [Fact]
    public void Gmails_own_conversations_learned_after_a_rebuild_take_apart_what_replies_put_together()
    {
        using var index = Store().OpenIndex();
        index.SetFolders(Account, [("[Gmail]/All Mail", MailRoles.All)]);
        // Read back from their files after the index was thrown away: both answer the first, so for now they're with it.
        index.Restore(Account, "g1", Details(0, "a@elsewhere.test", gmailId: 1), "", "");
        index.Restore(Account, "g2", Details(0, "b@elsewhere.test", inReplyTo: "a@elsewhere.test", gmailId: 2), "", "");
        index.Restore(Account, "g3", Details(0, "c@elsewhere.test", inReplyTo: "a@elsewhere.test", gmailId: 3), "", "");
        Assert.Single(new[] { "a", "b", "c" }.Select(name => ConversationOf(index, $"{name}@elsewhere.test")).Distinct());

        // Gmail keeps the second apart (its subject changed, say), and the third with the first.
        index.Record(Account, "[Gmail]/All Mail", 1, Details(1, "a@elsewhere.test", gmailId: 1, thread: 1));
        index.Record(Account, "[Gmail]/All Mail", 1, Details(2, "b@elsewhere.test", inReplyTo: "a@elsewhere.test", gmailId: 2, thread: 2));
        index.Record(Account, "[Gmail]/All Mail", 1, Details(3, "c@elsewhere.test", inReplyTo: "a@elsewhere.test", gmailId: 3, thread: 1));

        var first = ConversationOf(index, "a@elsewhere.test");
        Assert.Equal(first, ConversationOf(index, "c@elsewhere.test"));
        Assert.NotEqual(first, ConversationOf(index, "b@elsewhere.test"));
        // Each conversation is numbered by one of its own messages.
        Assert.Equal(index.Find(Account, "a@elsewhere.test")!.Value.Id, first);
        Assert.Equal(index.Find(Account, "b@elsewhere.test")!.Value.Id, ConversationOf(index, "b@elsewhere.test"));
    }

    [Fact]
    public async Task A_message_not_yet_downloaded_says_who_its_to_and_who_else_and_one_that_cant_be_read_is_still_kept()
    {
        var store = Store();
        using (var index = store.OpenIndex())
        {
            index.SetFolders(Account, [("INBOX", MailRoles.Inbox)]);
            index.Record(Account, "INBOX", 1, Details(1, "waiting@elsewhere.test") with
            {
                Recipients = "Ada <ada@example.test>", Cc = "Bo <bo@example.test>",
            });
            var unreadable = index.Record(Account, "INBOX", 1, Details(2, "unreadable@elsewhere.test", received: Monday.AddHours(1)));
            index.Downloaded(unreadable, "", "", 0);
            // Nothing MimeKit can make a message of.
            File.WriteAllBytes(store.FileOf(Account, index.Find(Account, "unreadable@elsewhere.test")!.Value.File), []);
        }

        var reader = new MailReader(store);
        var waiting = await reader.ConversationAsync(reader.Conversations("inbox", "bo", null, 10).Conversations.Single().Id, CancellationToken.None);
        var message = Assert.Single(waiting.Messages);
        Assert.False(message.Downloaded);
        Assert.Equal(["ada@example.test"], message.To.Select(person => person.Address));
        Assert.Equal(["bo@example.test"], message.Cc.Select(person => person.Address));

        var page = reader.Conversations("inbox", null, null, 10);
        var kept = Assert.Single((await reader.ConversationAsync(page.Conversations[0].Id, CancellationToken.None)).Messages);
        Assert.True(kept.Downloaded);
        Assert.Null(kept.Text);
    }

    [Fact]
    public void Conversations_are_newest_first_whatever_offset_each_server_gave_its_times_in()
    {
        var store = Store();
        using (var index = store.OpenIndex())
        {
            index.SetFolders(Account, [("INBOX", MailRoles.Inbox)]);
            index.Record(Account, "INBOX", 1, Details(1, "nine@elsewhere.test", received: Monday, subject: "Nine in London"));
            // Eight in New York is one in the afternoon in London, and sorts after nine as text.
            index.Record(Account, "INBOX", 1, Details(2, "eight@elsewhere.test",
                received: new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.FromHours(-5)), subject: "Eight in New York"));
            index.Record(Account, "INBOX", 1, Details(3, "early@elsewhere.test", received: Monday.AddHours(-1), subject: "Eight in London"));
        }

        var reader = new MailReader(store);
        var first = reader.Conversations("inbox", null, null, 2);
        Assert.Equal(["Eight in New York", "Nine in London"], first.Conversations.Select(conversation => conversation.Subject));
        Assert.NotNull(first.Next);
        var second = reader.Conversations("inbox", null, first.Next, 2);
        Assert.Equal(["Eight in London"], second.Conversations.Select(conversation => conversation.Subject));
        Assert.Null(second.Next);
    }

    [Fact]
    public void Conversations_asked_about_by_id_are_those_still_in_the_mailbox()
    {
        var store = Store();
        using (var index = store.OpenIndex())
        {
            index.SetFolders(Account, [("INBOX", MailRoles.Inbox), ("Archive", MailRoles.Archive)]);
            index.Record(Account, "INBOX", 1, Details(1, "one@elsewhere.test", received: Monday, subject: "Still here"));
            index.Record(Account, "INBOX", 1, Details(2, "two@elsewhere.test", received: Monday.AddHours(-1), subject: "Also here"));
            index.Record(Account, "Archive", 1, Details(3, "three@elsewhere.test", received: Monday.AddHours(-2), subject: "Archived"));
        }

        var reader = new MailReader(store);
        var ids = reader.Conversations(null, null, null, 10).Conversations.ToDictionary(conversation => conversation.Subject!, conversation => conversation.Id);
        var asked = reader.Conversations("inbox", null, null, 50, [ids["Also here"], ids["Archived"], 999_999]);
        Assert.Equal(["Also here"], asked.Conversations.Select(conversation => conversation.Subject));
        Assert.Null(asked.Next);
        // A search asks the same way: only those that still match.
        Assert.Empty(reader.Conversations(null, "nothing-like-this", null, 50, [ids["Still here"]]).Conversations);
        Assert.Equal(["Still here"], reader.Conversations(null, "still", null, 50, [ids["Still here"], ids["Also here"]])
            .Conversations.Select(conversation => conversation.Subject));
        Assert.Throws<LibraryException>(() => reader.Conversations("inbox", null, null, 50, Enumerable.Range(1, 101).Select(id => (long)id).ToList()));
    }

    [Fact]
    public void Only_what_is_unread_there_can_be_asked_for_by_the_newest_of_it()
    {
        var store = Store();
        using (var index = store.OpenIndex())
        {
            index.SetFolders(Account, [("INBOX", MailRoles.Inbox), ("Archive", MailRoles.Archive)]);
            index.Record(Account, "INBOX", 1, Details(1, "old@elsewhere.test", subject: "Old and new", received: Monday));
            index.Record(Account, "INBOX", 1, Details(2, "read@elsewhere.test", subject: "Read", received: Monday.AddHours(3), flags: MessageFlags.Seen));
            index.Record(Account, "INBOX", 1, Details(3, "new@elsewhere.test", subject: "New", received: Monday.AddHours(1)));
            // Answered since, but what's unread in it is from before the other.
            index.Record(Account, "INBOX", 1, Details(4, "answer@elsewhere.test", inReplyTo: "old@elsewhere.test", subject: "Re: Old and new",
                received: Monday.AddHours(2), flags: MessageFlags.Seen));
            index.Record(Account, "Archive", 1, Details(1, "away@elsewhere.test", subject: "Put away", received: Monday.AddHours(4)));
        }
        var reader = new MailReader(store);
        string[] Unread(string? before, int limit, out string? next)
        {
            var page = reader.Conversations("inbox", null, before, limit, unread: true);
            next = page.Next;
            Assert.All(page.Conversations, conversation => Assert.True(conversation.Unread));
            return [.. page.Conversations.Select(conversation => conversation.Subject!)];
        }
        Assert.Equal(3, reader.Conversations("inbox", null, null, 10).Conversations.Count);
        Assert.Equal(2, Unread(null, 10, out _).Length);
        Assert.Equal("New", Assert.Single(Unread(null, 1, out var rest)));
        Assert.Contains("ld and new", Assert.Single(Unread(rest, 1, out rest)));
        Assert.Null(rest);
    }

    [Fact]
    public void Only_what_really_changed_is_counted_as_changed()
    {
        var store = Store();
        long first;
        using (var index = store.OpenIndex())
        {
            index.SetFolders(Account, [("INBOX", MailRoles.Inbox)]);
            first = index.Record(Account, "INBOX", 1, Details(1, "one@elsewhere.test"));
            index.Record(Account, "INBOX", 1, Details(2, "two@elsewhere.test"));
        }
        var reader = new MailReader(store);
        var cursor = reader.Changes(null).Cursor;
        Assert.Equal([first, first + 1], reader.Changes(0).Conversations.Order());

        using (var index = store.OpenIndex())
        {
            // Read again as it was: the same place, flags and labels.
            index.Record(Account, "INBOX", 1, Details(1, "one@elsewhere.test"));
            index.UpdateFlags(Account, "INBOX", 1, MessageFlags.None, null, null);
        }
        Assert.Equal(cursor, reader.Changes(cursor).Cursor);
        Assert.Empty(reader.Changes(cursor).Conversations);

        using (var index = store.OpenIndex()) index.UpdateFlags(Account, "INBOX", 1, MessageFlags.Seen, null, null);
        var changed = reader.Changes(cursor);
        Assert.Equal([first], changed.Conversations);
        Assert.Empty(reader.Changes(changed.Cursor).Conversations);

        // A cursor from before the index was thrown away and numbered afresh says to read everything again.
        Assert.True(reader.Changes(changed.Cursor + 100).Reset);
    }

    [Fact]
    public void An_index_from_before_conversations_is_brought_up_to_date_in_place()
    {
        var store = Store();
        Directory.CreateDirectory(store.Root);
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(store.Root, MailStore.IndexName)};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                {LayoutOne}
                INSERT INTO folders(account, name, role) VALUES ('{Account}', 'INBOX', 'inbox');
                INSERT INTO messages(id, account, file, downloaded, message_id, in_reply_to, subject, received_at, flags)
                VALUES (1, '{Account}', 'a-1-1', 0, 'one@elsewhere.test', NULL, 'Plans', '2026-11-30T09:00:00.0000000+00:00', 1),
                       (2, '{Account}', 'a-1-2', 0, 'two@elsewhere.test', 'one@elsewhere.test', 'Re: Plans', '2026-11-30T08:00:00.0000000-05:00', 0),
                       (3, '{Account}', 'a-1-3', 0, 'three@elsewhere.test', NULL, 'Other', '2026-11-30T10:00:00.0000000+00:00', 1);
                INSERT INTO locations(account, folder, uid, message) VALUES ('{Account}', 'INBOX', 1, 1), ('{Account}', 'INBOX', 2, 2),
                    ('{Account}', 'INBOX', 3, 3);
                """;
            command.ExecuteNonQuery();
        }

        var reader = new MailReader(store);
        var page = reader.Conversations("inbox", null, null, 10);
        // The reply at one in London is the newest; it and what it answers are one conversation, under the first's number.
        Assert.Equal([1L, 3L], page.Conversations.Select(conversation => conversation.Id));
        Assert.Equal(2, page.Conversations[0].Messages);
        Assert.True(page.Conversations[0].Unread);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 13, 0, 0, TimeSpan.Zero), page.Conversations[0].Latest);
        // What the upgrade wrote isn't a change to tell the apps of.
        Assert.Empty(reader.Changes(0).Conversations);
        using var index = store.OpenIndex();
        Assert.Equal(5L, index.Layout());
    }

    [Fact]
    public void A_mailbox_is_one_Uncloud_named()
    {
        Assert.Equal(new MailboxKey(null, "inbox", null), MailboxKey.Parse("inbox"));
        Assert.Equal(new MailboxKey(Account, "folder", "Receipts:2026"), MailboxKey.Parse($"{Account}:folder:Receipts:2026"));
        foreach (var id in new[] { "", "outbox", "nobody:inbox", $"{Account}:folder:", $"{Account}:outbox", $"{Account}:shelf:Receipts" })
            Assert.Equal("not_found", Assert.Throws<LibraryException>(() => MailboxKey.Parse(id)).Code);
    }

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
        await TestHost.SetHostRootAsync(client, _host);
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

    private static MimeMessage Invoice()
    {
        var invoice = TestMailServer.Message("Your invoice", Monday.AddHours(3), from: "Shop <shop@elsewhere.test>",
            messageId: "invoice@elsewhere.test");
        var body = new BodyBuilder { HtmlBody = "<html><head><style>p { color: red }</style></head><body><p>The <b>invoice</b> is attached.</p><p>Thank you</p></body></html>" };
        body.Attachments.Add("invoice.pdf", "%PDF-1.4 a pretend invoice"u8.ToArray(), new ContentType("application", "pdf"));
        invoice.Body = body.ToMessageBody();
        return invoice;
    }

    private static string[] Subjects(JsonElement page) =>
        [.. page.GetProperty("conversations").EnumerateArray().Select(conversation => conversation.GetProperty("subject").GetString()!)];

    [Fact]
    public async Task Mailboxes_conversations_and_messages_are_read_through_the_API()
    {
        _server.AddFolder("Sent", "\\Sent");
        _server.AddFolder("Receipts");
        _server.Deliver("INBOX", TestMailServer.Message("Plans", Monday, from: "Ada <ada@elsewhere.test>", messageId: "plans@elsewhere.test"));
        var reply = TestMailServer.Message("Re: Plans", Monday.AddHours(1), from: "Me <someone@example.test>", to: "ada@elsewhere.test",
            messageId: "reply@example.test");
        reply.InReplyTo = "plans@elsewhere.test";
        _server.Deliver("Sent", reply, flags: ["\\Seen"]);
        _server.Deliver("INBOX", Invoice());
        _server.Deliver("Receipts", TestMailServer.Message("Old receipt", Monday.AddDays(-30)), flags: ["\\Seen"]);
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app);

        var mailboxes = await client.GetFromJsonAsync<JsonElement>("/api/mail/mailboxes");
        var inbox = mailboxes.GetProperty("together").EnumerateArray().First();
        Assert.Equal(("inbox", 2), (inbox.GetProperty("id").GetString(), inbox.GetProperty("unread").GetInt32()));
        var account = mailboxes.GetProperty("accounts").EnumerateArray().Single();
        Assert.Equal((id, true), (account.GetProperty("id").GetString(), account.GetProperty("connected").GetBoolean()));
        var boxes = account.GetProperty("mailboxes").EnumerateArray().Select(box => box.GetProperty("id").GetString()).ToList();
        Assert.Equal([$"{id}:inbox", $"{id}:starred", $"{id}:sent", $"{id}:all", $"{id}:trash", $"{id}:folder:Receipts"], boxes);

        var page = await client.GetFromJsonAsync<JsonElement>("/api/mail/conversations?mailbox=inbox&limit=1");
        Assert.Equal(["Your invoice"], Subjects(page));
        var invoice = page.GetProperty("conversations")[0];
        Assert.True(invoice.GetProperty("attachments").GetBoolean());
        Assert.StartsWith("The invoice is attached.", invoice.GetProperty("snippet").GetString());
        var next = page.GetProperty("next").GetString();
        page = await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations?mailbox=inbox&limit=1&before={next}");
        Assert.Equal(["Plans"], Subjects(page));
        var plans = page.GetProperty("conversations")[0];
        // The answer in Sent is part of the conversation, though only the first message is in the inbox.
        Assert.Equal(2, plans.GetProperty("messages").GetInt32());
        Assert.Equal(["Ada", "Me"], plans.GetProperty("from").EnumerateArray().Select(name => name.GetString()));
        Assert.Equal(Monday, plans.GetProperty("latest").GetDateTimeOffset());
        // The words of the message it's dated by, not of the later answer in Sent.
        Assert.Equal("About Plans.", plans.GetProperty("snippet").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);
        var sent = await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations?mailbox={id}:sent");
        Assert.Equal(["Plans"], Subjects(sent));
        Assert.Equal("About Re: Plans.", sent.GetProperty("conversations")[0].GetProperty("snippet").GetString());
        Assert.Equal(["Old receipt"], Subjects(await client.GetFromJsonAsync<JsonElement>(
            $"/api/mail/conversations?mailbox={Uri.EscapeDataString($"{id}:folder:Receipts")}")));

        var conversation = await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{plans.GetProperty("id").GetInt64()}");
        var messages = conversation.GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal(["About Plans.", "About Re: Plans."], messages.Select(message => message.GetProperty("text").GetString()));
        Assert.Equal(["INBOX", "Sent"], messages.Select(message => message.GetProperty("folders")[0].GetString()));
        Assert.Equal([true, false], messages.Select(message => message.GetProperty("unread").GetBoolean()));
        Assert.Equal("ada@elsewhere.test", messages[0].GetProperty("from")[0].GetProperty("address").GetString());

        var shown = (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{invoice.GetProperty("id").GetInt64()}"))
            .GetProperty("messages")[0];
        Assert.True(shown.GetProperty("html").GetBoolean());
        Assert.Equal("The invoice is attached.\n\nThank you", shown.GetProperty("text").GetString());
        var attachment = Assert.Single(shown.GetProperty("attachments").EnumerateArray());
        Assert.Equal(("invoice.pdf", "application/pdf"), (attachment.GetProperty("name").GetString(), attachment.GetProperty("type").GetString()));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/mail/conversations?mailbox=outbox")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/mail/conversations?before=yesterday")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/mail/conversations/999999")).StatusCode);
    }

    [Fact]
    public async Task Search_finds_words_in_HTML_and_the_start_of_words()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Plans", Monday));
        _server.Deliver("INBOX", Invoice());
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app);

        Assert.Equal(["Your invoice"], Subjects(await client.GetFromJsonAsync<JsonElement>("/api/mail/search?q=invoi")));
        Assert.Equal(["Your invoice"], Subjects(await client.GetFromJsonAsync<JsonElement>("/api/mail/search?q=attached+shop")));
        Assert.Equal(["Your invoice"], Subjects(await client.GetFromJsonAsync<JsonElement>($"/api/mail/search?q=invoice.pdf&mailbox={id}:inbox")));
        Assert.Empty(Subjects(await client.GetFromJsonAsync<JsonElement>("/api/mail/search?q=nowhere")));
        Assert.Empty(Subjects(await client.GetFromJsonAsync<JsonElement>("/api/mail/search?q=%22")));
        Assert.Empty(Subjects(await client.GetFromJsonAsync<JsonElement>($"/api/mail/search?q=invoice&mailbox={id}:trash")));
    }

    [Fact]
    public async Task Gmail_mailboxes_come_from_its_labels()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Spam", "\\Junk");
        var dinner = TestMailServer.Message("Dinner on Sunday", Monday, messageId: "dinner@elsewhere.test");
        _server.Deliver("[Gmail]/All Mail", dinner, gmailId: 101, gmailThread: 101, labels: ["\\Inbox", "Family"]);
        var answer = TestMailServer.Message("Re: Dinner on Sunday", Monday.AddHours(1), from: "someone@example.test");
        _server.Deliver("[Gmail]/All Mail", answer, gmailId: 102, gmailThread: 101, labels: ["\\Sent"], flags: ["\\Seen"]);
        _server.Deliver("[Gmail]/Spam", TestMailServer.Message("Win a prize", Monday.AddHours(2)), gmailId: 103);
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app);

        var account = (await client.GetFromJsonAsync<JsonElement>("/api/mail/mailboxes")).GetProperty("accounts")[0];
        Assert.True(account.GetProperty("gmail").GetBoolean());
        var boxes = account.GetProperty("mailboxes").EnumerateArray()
            .ToDictionary(box => box.GetProperty("id").GetString()!, box => box.GetProperty("name").GetString());
        Assert.Equal(["Inbox", "Starred", "Sent", "Drafts", "All Mail", "Spam", "Trash", "Family"], boxes.Values);

        foreach (var mailbox in new[] { "inbox", $"{id}:sent", $"{id}:label:Family", $"{id}:all" })
        {
            var page = await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations?mailbox={Uri.EscapeDataString(mailbox)}");
            Assert.Equal(["Dinner on Sunday"], Subjects(page));
            Assert.Equal(2, page.GetProperty("conversations")[0].GetProperty("messages").GetInt32());
            Assert.Equal(["Family"], page.GetProperty("conversations")[0].GetProperty("labels").EnumerateArray().Select(label => label.GetString()));
        }
        Assert.Equal(["Win a prize"], Subjects(await client.GetFromJsonAsync<JsonElement>("/api/mail/conversations?mailbox=junk")));
    }

    [Fact]
    public async Task Changes_are_waited_for_and_told_as_soon_as_mail_arrives()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Before", Monday));
        await using var app = CreateApp();
        var (client, _) = await ConnectAsync(app);
        var cursor = (await client.GetFromJsonAsync<JsonElement>("/api/mail/changes")).GetProperty("cursor").GetInt64();

        var waiting = client.GetFromJsonAsync<JsonElement>($"/api/mail/changes?since={cursor}&wait=25");
        await Task.Delay(300);
        Assert.False(waiting.IsCompleted);
        _server.Deliver("INBOX", TestMailServer.Message("Late news", Monday.AddHours(1)));

        var changes = await waiting.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(changes.GetProperty("cursor").GetInt64() > cursor);
        var subjects = new List<string?>();
        foreach (var conversation in changes.GetProperty("conversations").EnumerateArray())
            subjects.Add((await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation.GetInt64()}"))
                .GetProperty("subject").GetString());
        Assert.Equal(["Late news"], subjects);
    }

    [Fact]
    public async Task Nobody_reads_anybody_elses_mail()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Private", Monday));
        await using var app = CreateApp();
        var (ada, _) = await ConnectAsync(app);
        var bo = await app.AddUserAsync(ada, "bo", mail: true);
        var id = (await ada.GetFromJsonAsync<JsonElement>("/api/mail/conversations")).GetProperty("conversations")[0].GetProperty("id").GetInt64();

        Assert.Equal(HttpStatusCode.NotFound, (await bo.GetAsync($"/api/mail/conversations/{id}")).StatusCode);
        Assert.Empty((await bo.GetFromJsonAsync<JsonElement>("/api/mail/conversations")).GetProperty("conversations").EnumerateArray());
        Assert.Empty((await bo.GetFromJsonAsync<JsonElement>("/api/mail/search?q=private")).GetProperty("conversations").EnumerateArray());
        Assert.Empty((await bo.GetFromJsonAsync<JsonElement>("/api/mail/mailboxes")).GetProperty("accounts").EnumerateArray());
    }

    /// <summary>The index as the first version of the engine made it.</summary>
    private const string LayoutOne = """
        PRAGMA journal_mode = WAL;
        CREATE TABLE folders (
            account TEXT NOT NULL, name TEXT NOT NULL, role TEXT,
            uid_validity INTEGER NOT NULL DEFAULT 0, last_uid INTEGER NOT NULL DEFAULT 0,
            highest_modseq INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (account, name)
        );
        CREATE TABLE messages (
            id INTEGER PRIMARY KEY,
            account TEXT NOT NULL, file TEXT NOT NULL, downloaded INTEGER NOT NULL DEFAULT 0,
            message_id TEXT, in_reply_to TEXT, gmail_id INTEGER, gmail_thread INTEGER,
            subject TEXT, sender TEXT, recipients TEXT, sent_at TEXT, received_at TEXT NOT NULL,
            size INTEGER NOT NULL DEFAULT 0, flags INTEGER NOT NULL DEFAULT 0, keywords TEXT,
            deleted_at TEXT, left_from TEXT,
            UNIQUE (account, file)
        );
        CREATE INDEX ix_messages_message_id ON messages(account, message_id);
        CREATE INDEX ix_messages_gmail ON messages(account, gmail_id);
        CREATE INDEX ix_messages_waiting ON messages(account, downloaded, received_at);
        CREATE INDEX ix_messages_deleted ON messages(deleted_at);
        CREATE TABLE locations (
            account TEXT NOT NULL, folder TEXT NOT NULL, uid INTEGER NOT NULL,
            message INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            PRIMARY KEY (account, folder, uid)
        );
        CREATE INDEX ix_locations_message ON locations(message);
        CREATE TABLE labels (
            message INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            label TEXT NOT NULL,
            PRIMARY KEY (message, label)
        );
        CREATE TABLE allowance (
            account TEXT PRIMARY KEY, day TEXT NOT NULL, bytes INTEGER NOT NULL, paused_until TEXT
        );
        CREATE VIRTUAL TABLE search USING fts5(
            sender, recipients, subject, body, attachments, tokenize = 'unicode61 remove_diacritics 2'
        );
        PRAGMA user_version = 1;
        """;
}
