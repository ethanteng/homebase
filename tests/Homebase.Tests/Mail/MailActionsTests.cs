using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using Microsoft.Extensions.DependencyInjection;
using MailStore = Homebase.Core.Mail.MailStore;

namespace Homebase.Tests.Mail;

/// <summary>
/// What people do in Uncloud: shown done at once, done at the provider at the copy's next look, and undone in the copy
/// when the provider refuses.
/// </summary>
public sealed class MailActionsTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();

    public MailActionsTests() =>
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private TestHost CreateApp() => new(Path.Combine(_temporary, "Config"), mail: new MailOptions
    {
        PinnedCertificates = [_server.Fingerprint],
        AskEvery = TimeSpan.FromSeconds(30),
        RetryAfter = TimeSpan.FromMilliseconds(200),
        Timeout = TimeSpan.FromSeconds(10),
    });

    private async Task<(HttpClient Client, string Id, string Root)> ConnectAsync(TestHost app)
    {
        var client = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(client, _host);
        var root = await TestHost.UserRootAsync(client);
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
        return (client, id, root);
    }

    private static async Task<long[]> ConversationsAsync(HttpClient client, string mailbox) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations?mailbox={Uri.EscapeDataString(mailbox)}"))
            .GetProperty("conversations").EnumerateArray().Select(conversation => conversation.GetProperty("id").GetInt64())];

    private static Task<HttpResponseMessage> ActAsync(HttpClient client, string action, long conversation, string? folder = null,
        string? label = null) =>
        client.PostAsJsonAsync("/api/mail/messages/actions", new { action, conversations = new[] { conversation }, folder, label });

    private static async Task<JsonElement> MessageAsync(HttpClient client, long conversation) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation}")).GetProperty("messages")[0];

    /// <summary>Waits until something is so, checking the API each time.</summary>
    private static async Task Until(Func<Task<bool>> condition, string otherwise)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            if (DateTime.UtcNow > giveUp) Assert.Fail(otherwise);
            await Task.Delay(50);
        }
    }

    private static Task Until(Func<bool> condition, string otherwise) => Until(() => Task.FromResult(condition()), otherwise);

    /// <summary>Makes sure a whole look has started and finished since now, whatever was already under way.</summary>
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
    public async Task Not_junk_takes_a_conversation_out_of_junk_though_some_of_it_was_never_there()
    {
        _server.AddFolder("Junk", "\\Junk");
        _server.Deliver("INBOX", TestMailServer.Message("Plans", Monday, messageId: "plans@elsewhere.test"));
        var answer = TestMailServer.Message("Re: Plans", Monday.AddHours(1), messageId: "answer@elsewhere.test");
        answer.InReplyTo = "plans@elsewhere.test";
        // A spam filter's guess about one message of the conversation.
        _server.Deliver("Junk", answer);
        _server.Deliver("INBOX", TestMailServer.Message("Elsewhere", Monday.AddHours(2)));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "junk"));
        Assert.Contains(conversation, await ConversationsAsync(client, "inbox"));

        (await ActAsync(client, MailActionKinds.NotSpam, conversation)).EnsureSuccessStatusCode();
        Assert.Empty(await ConversationsAsync(client, "junk"));
        await Until(() => _server.Uids("Junk").Count == 0 && _server.Uids("INBOX").Count == 3,
            "The message in Junk wasn't moved to the inbox at the provider.");

        // Nothing of it in Junk: said, rather than nothing done.
        var elsewhere = (await ConversationsAsync(client, "inbox")).Single(each => each != conversation);
        var refused = await ActAsync(client, MailActionKinds.NotSpam, elsewhere);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("isn’t in Junk", await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Read_and_flagged_are_shown_at_once_and_done_at_the_provider()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Hello", Monday));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        (await ActAsync(client, MailActionKinds.Read, conversation)).EnsureSuccessStatusCode();
        Assert.False((await MessageAsync(client, conversation)).GetProperty("unread").GetBoolean());
        await Until(() => _server.FlagsOf("INBOX", 1).Contains("\\Seen"), "The provider wasn't told it was read.");

        (await ActAsync(client, MailActionKinds.Flag, conversation)).EnsureSuccessStatusCode();
        Assert.True((await MessageAsync(client, conversation)).GetProperty("flagged").GetBoolean());
        await Until(() => _server.FlagsOf("INBOX", 1).Contains("\\Flagged"), "The provider wasn't told it was flagged.");
        Assert.Equal([conversation], await ConversationsAsync(client, "starred"));

        (await ActAsync(client, MailActionKinds.Unread, conversation)).EnsureSuccessStatusCode();
        await Until(() => !_server.FlagsOf("INBOX", 1).Contains("\\Seen"), "The provider wasn't told it was unread.");
        // And it stays as the provider now has it, look after look.
        await LookAsync(app, id);
        Assert.True((await MessageAsync(client, conversation)).GetProperty("unread").GetBoolean());
    }

    [Fact]
    public async Task Archived_mail_leaves_the_inbox_for_the_Archive_folder()
    {
        _server.AddFolder("Archive", "\\Archive");
        _server.Deliver("INBOX", TestMailServer.Message("Done with", Monday));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        (await ActAsync(client, MailActionKinds.Archive, conversation)).EnsureSuccessStatusCode();
        Assert.Empty(await ConversationsAsync(client, "inbox"));
        await Until(() => _server.Uids("INBOX").Count == 0 && _server.Uids("Archive").Count == 1, "It wasn't moved to Archive.");
        await Until(async () => (await ConversationsAsync(client, $"{id}:archive")).Length == 1, "It wasn't found in Archive.");
        Assert.Empty(await ConversationsAsync(client, "trash"));
    }

    [Fact]
    public async Task Without_an_Archive_folder_archiving_says_so()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Nowhere to go", Monday));
        await using var app = CreateApp();
        var (client, _, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        var response = await ActAsync(client, MailActionKinds.Archive, conversation);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("no Archive folder", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        Assert.Equal([conversation], await ConversationsAsync(client, "inbox"));
    }

    [Fact]
    public async Task Deleted_mail_goes_to_the_providers_Trash_comes_back_and_is_deleted_forever()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.AddFolder("Receipts");
        _server.Deliver("INBOX", TestMailServer.Message("Unwanted", Monday, body: "marmalade"));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        (await ActAsync(client, MailActionKinds.Delete, conversation)).EnsureSuccessStatusCode();
        Assert.Empty(await ConversationsAsync(client, "inbox"));
        Assert.Equal([conversation], await ConversationsAsync(client, "trash"));
        await Until(() => _server.Uids("INBOX").Count == 0 && _server.Uids("Trash").Count == 1, "It wasn't moved to the provider's Trash.");
        await LookAsync(app, id);
        Assert.Equal([conversation], await ConversationsAsync(client, "trash"));

        (await ActAsync(client, MailActionKinds.Restore, conversation)).EnsureSuccessStatusCode();
        await Until(() => _server.Uids("INBOX").Count == 1 && _server.Uids("Trash").Count == 0, "It wasn't put back in the inbox.");
        await Until(async () => (await ConversationsAsync(client, "inbox")).Length == 1, "It isn't back in the inbox here.");
        Assert.Empty(await ConversationsAsync(client, "trash"));

        // Moved to a folder, then deleted again and deleted forever.
        conversation = (await ConversationsAsync(client, "inbox")).Single();
        (await ActAsync(client, MailActionKinds.Move, conversation, folder: "Receipts")).EnsureSuccessStatusCode();
        await Until(() => _server.Uids("Receipts").Count == 1, "It wasn't moved to the folder.");
        await Until(async () => (await ConversationsAsync(client, $"{id}:folder:Receipts")).Length == 1, "It isn't in the folder here.");
        conversation = (await ConversationsAsync(client, $"{id}:folder:Receipts")).Single();
        (await ActAsync(client, MailActionKinds.Delete, conversation)).EnsureSuccessStatusCode();
        await Until(() => _server.Uids("Trash").Count == 1, "It wasn't moved to the provider's Trash again.");
        using (var index = new MailStore(root).OpenIndex())
            Assert.Single(Directory.GetFiles(new MailStore(root).MessagesOf(id)));

        (await ActAsync(client, MailActionKinds.Forget, conversation)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/mail/conversations/{conversation}")).StatusCode);
        Assert.Empty(Directory.GetFiles(new MailStore(root).MessagesOf(id)));
        await Until(() => _server.Uids("Trash").Count == 0, "It wasn't deleted from the provider's Trash.");
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/mail/search?q=marmalade")).GetProperty("conversations").EnumerateArray());
    }

    [Fact]
    public async Task Gmails_labels_inbox_and_Trash_are_changed_at_Gmail()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Spam", "\\Junk");
        _server.AddFolder("[Gmail]/Trash", "\\Trash");
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Dinner", Monday), gmailId: 101, gmailThread: 101, labels: ["\\Inbox"]);
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        (await ActAsync(client, MailActionKinds.Label, conversation, label: "Family")).EnsureSuccessStatusCode();
        Assert.Equal([conversation], await ConversationsAsync(client, $"{id}:label:Family"));
        await Until(() => _server.LabelsOf("[Gmail]/All Mail", 1).Contains("Family"), "Gmail wasn't told the label.");

        (await ActAsync(client, MailActionKinds.Archive, conversation)).EnsureSuccessStatusCode();
        Assert.Empty(await ConversationsAsync(client, "inbox"));
        await Until(() => !_server.LabelsOf("[Gmail]/All Mail", 1).Contains("\\Inbox"), "Gmail's inbox label wasn't taken off.");
        Assert.Equal([conversation], await ConversationsAsync(client, $"{id}:all"));

        (await ActAsync(client, MailActionKinds.Delete, conversation)).EnsureSuccessStatusCode();
        await Until(() => _server.Uids("[Gmail]/All Mail").Count == 0 && _server.Uids("[Gmail]/Trash").Count == 1, "It wasn't moved to Gmail's Trash.");
        Assert.Equal([conversation], await ConversationsAsync(client, "trash"));

        // Put back from Gmail's Trash, which the copy finds by Gmail's own id.
        (await ActAsync(client, MailActionKinds.Restore, conversation)).EnsureSuccessStatusCode();
        await Until(() => _server.Uids("[Gmail]/All Mail").Count == 1 && _server.Uids("[Gmail]/Trash").Count == 0, "It wasn't put back.");
        await Until(async () => (await ConversationsAsync(client, "inbox")).Length == 1, "It isn't back in the inbox here.");
        Assert.Empty(await ConversationsAsync(client, "trash"));
    }

    [Fact]
    public async Task A_Gmail_message_in_Trash_can_still_be_flagged_there()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Trash", "\\Trash");
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Later", Monday), gmailId: 101, gmailThread: 101, labels: ["\\Inbox"]);
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        (await ActAsync(client, MailActionKinds.Delete, conversation)).EnsureSuccessStatusCode();
        await Until(() => _server.Uids("[Gmail]/All Mail").Count == 0 && _server.Uids("[Gmail]/Trash").Count == 1,
            "It wasn't moved to Gmail's Trash.");
        await LookAsync(app, id);

        // A conversation in Trash is only expanded for restore and forget. The message itself can still be flagged.
        var message = (await MessageAsync(client, conversation)).GetProperty("id").GetInt64();
        var flagged = await client.PostAsJsonAsync("/api/mail/messages/actions",
            new { action = MailActionKinds.Flag, messages = new[] { message } });
        flagged.EnsureSuccessStatusCode();
        Assert.Equal(1, (await flagged.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("messages").GetInt32());
        var trashed = Assert.Single(_server.Uids("[Gmail]/Trash"));
        await Until(() => _server.FlagsOf("[Gmail]/Trash", trashed).Contains("\\Flagged"), "Gmail wasn't told it was flagged in Trash.");
        Assert.True((await MessageAsync(client, conversation)).GetProperty("flagged").GetBoolean());
    }

    /// <summary>Stops the account's copy, so what's asked for waits; the returned account starts it again.</summary>
    private static async Task<MailAccount> HoldAsync(TestHost app, string id)
    {
        var account = app.Services.GetRequiredService<MailAccountStore>().Active().Single(candidate => candidate.Id == id);
        await app.Services.GetRequiredService<MailEngine>().StopAsync(id);
        return account;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actions_asked_for_one_after_another_act_on_the_message_where_the_last_left_it(bool serverSaysWhere)
    {
        _server.AddFolder("Archive", "\\Archive");
        _server.AddFolder("Trash", "\\Trash");
        _server.OmitCopyUid = !serverSaysWhere;
        _server.Deliver("INBOX", TestMailServer.Message("Archived, then deleted", Monday, messageId: "first@elsewhere.test"));
        _server.Deliver("INBOX", TestMailServer.Message("Deleted, then put back", Monday.AddHours(1), messageId: "second@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversations = await ConversationsAsync(client, "inbox");
        var (back, first) = (conversations[0], conversations[1]);

        // Both asked for before the provider has done either.
        var account = await HoldAsync(app, id);
        (await ActAsync(client, MailActionKinds.Archive, first)).EnsureSuccessStatusCode();
        (await ActAsync(client, MailActionKinds.Delete, first)).EnsureSuccessStatusCode();
        (await ActAsync(client, MailActionKinds.Delete, back)).EnsureSuccessStatusCode();
        (await ActAsync(client, MailActionKinds.Restore, back)).EnsureSuccessStatusCode();
        app.Services.GetRequiredService<MailEngine>().Start(account);

        await Until(() => _server.Uids("Trash").Count == 1 && _server.Uids("Archive").Count == 0 && _server.Uids("INBOX").Count == 1,
            "They weren't done where the action before left the message.");
        await LookAsync(app, id);
        Assert.Equal([first], await ConversationsAsync(client, "trash"));
        Assert.Single(await ConversationsAsync(client, "inbox"));
    }

    [Fact]
    public async Task Gmail_actions_asked_for_one_after_another_find_the_message_by_Gmails_id()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Trash", "\\Trash");
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Gone", Monday), gmailId: 101, gmailThread: 101, labels: ["\\Inbox"]);
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        var account = await HoldAsync(app, id);
        (await ActAsync(client, MailActionKinds.Archive, conversation)).EnsureSuccessStatusCode();
        (await ActAsync(client, MailActionKinds.Delete, conversation)).EnsureSuccessStatusCode();
        app.Services.GetRequiredService<MailEngine>().Start(account);

        await Until(() => _server.Uids("[Gmail]/All Mail").Count == 0 && _server.Uids("[Gmail]/Trash").Count == 1, "It wasn't deleted at Gmail.");
        await LookAsync(app, id);
        Assert.Equal([conversation], await ConversationsAsync(client, "trash"));
    }

    [Fact]
    public async Task An_action_after_a_move_still_happens_when_the_connection_drops_between_them()
    {
        _server.AddFolder("Archive", "\\Archive");
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Archived, then the line dropped", Monday, messageId: "dropped@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        var account = await HoldAsync(app, id);
        (await ActAsync(client, MailActionKinds.Archive, conversation)).EnsureSuccessStatusCode();
        (await ActAsync(client, MailActionKinds.Delete, conversation)).EnsureSuccessStatusCode();
        // The archive is done, then the connection dies before the delete. The next look has to delete it from Archive.
        _server.DropAfterChanges = 1;
        app.Services.GetRequiredService<MailEngine>().Start(account);

        await Until(() => _server.Uids("Trash").Count == 1 && _server.Uids("Archive").Count == 0 && _server.Uids("INBOX").Count == 0,
            $"Inbox {_server.Uids("INBOX").Count}, Archive {_server.Uids("Archive").Count}, Trash {_server.Uids("Trash").Count}.");
        await LookAsync(app, id);
        Assert.Equal([conversation], await ConversationsAsync(client, "trash"));
    }

    [Fact]
    public async Task An_action_after_one_the_provider_refuses_still_happens_where_the_message_is()
    {
        _server.AddFolder("Archive", "\\Archive");
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Archive refused, delete stands", Monday));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        var account = await HoldAsync(app, id);
        (await ActAsync(client, MailActionKinds.Archive, conversation)).EnsureSuccessStatusCode();
        (await ActAsync(client, MailActionKinds.Delete, conversation)).EnsureSuccessStatusCode();
        _server.RefuseNextChanges = 1;
        app.Services.GetRequiredService<MailEngine>().Start(account);

        await Until(() => _server.Uids("Trash").Count == 1 && _server.Uids("INBOX").Count == 0 && _server.Uids("Archive").Count == 0,
            $"Inbox {_server.Uids("INBOX").Count}, Archive {_server.Uids("Archive").Count}, Trash {_server.Uids("Trash").Count}.");
        await LookAsync(app, id);
        Assert.Equal([conversation], await ConversationsAsync(client, "trash"));
    }

    [Fact]
    public async Task Gmail_marks_a_deleted_message_read_in_Trash()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Trash", "\\Trash");
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Read after deleting", Monday), gmailId: 101, gmailThread: 101, labels: ["\\Inbox"]);
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        // By message, not by conversation: a conversation's read is what's outside Trash, and this one is already in it.
        var message = (await MessageAsync(client, conversation)).GetProperty("id").GetInt64();
        var account = await HoldAsync(app, id);
        (await client.PostAsJsonAsync("/api/mail/messages/actions", new { action = "delete", messages = new[] { message } })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/mail/messages/actions", new { action = "read", messages = new[] { message } })).EnsureSuccessStatusCode();
        app.Services.GetRequiredService<MailEngine>().Start(account);

        await Until(() => _server.Uids("[Gmail]/Trash") is [var uid] && _server.FlagsOf("[Gmail]/Trash", uid).Contains("\\Seen"),
            "Gmail's Trash wasn't told it was read.");
        await LookAsync(app, id);
        Assert.False((await MessageAsync(client, conversation)).GetProperty("unread").GetBoolean());
        Assert.Equal([conversation], await ConversationsAsync(client, "trash"));
    }

    [Fact]
    public async Task Deleting_forever_straight_after_deleting_finds_it_in_the_providers_Trash()
    {
        // The server doesn't say where it moved it, and the copy hasn't read Trash since: only its Message-ID finds it.
        _server.AddFolder("Trash", "\\Trash");
        _server.OmitCopyUid = true;
        _server.Deliver("INBOX", TestMailServer.Message("Regretted", Monday, messageId: "regretted@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        var account = await HoldAsync(app, id);
        (await ActAsync(client, MailActionKinds.Delete, conversation)).EnsureSuccessStatusCode();
        (await ActAsync(client, MailActionKinds.Forget, conversation)).EnsureSuccessStatusCode();
        app.Services.GetRequiredService<MailEngine>().Start(account);

        await Until(() => _server.Uids("INBOX").Count == 0 && _server.Uids("Trash").Count == 0,
            "It wasn't deleted forever at the provider.");
    }

    [Fact]
    public async Task Deleting_forever_by_Message_ID_leaves_a_message_whose_Message_ID_only_contains_it()
    {
        // The server's search finds "ba@…" for "a@…": only the one that is exactly a@… goes.
        _server.AddFolder("Trash", "\\Trash");
        _server.OmitCopyUid = true;
        _server.Deliver("Trash", TestMailServer.Message("Somebody else's", Monday, messageId: "ba@elsewhere.test"));
        _server.Deliver("INBOX", TestMailServer.Message("Regretted", Monday.AddHours(1), messageId: "a@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        var account = await HoldAsync(app, id);
        (await ActAsync(client, MailActionKinds.Delete, conversation)).EnsureSuccessStatusCode();
        (await ActAsync(client, MailActionKinds.Forget, conversation)).EnsureSuccessStatusCode();
        app.Services.GetRequiredService<MailEngine>().Start(account);

        await Until(() => _server.Uids("INBOX").Count == 0 && _server.Uids("Trash").Count == 1, "It wasn't deleted forever, alone.");
        await LookAsync(app, id);
        Assert.Equal("ba@elsewhere.test", MimeKit.MimeMessage.Load(new MemoryStream(_server.Raw("Trash", _server.Uids("Trash").Single()))).MessageId);
    }

    [Fact]
    public async Task Deleting_forever_is_refused_whole_before_any_file_goes()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("In Trash", Monday));
        _server.Deliver("INBOX", TestMailServer.Message("Not in Trash", Monday.AddHours(1)));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        var conversations = await ConversationsAsync(client, "inbox");
        (await ActAsync(client, MailActionKinds.Delete, conversations[1])).EnsureSuccessStatusCode();
        await Until(() => _server.Uids("Trash").Count == 1, "It wasn't moved to the provider's Trash.");

        var messages = new List<long>();
        foreach (var conversation in conversations) messages.Add((await MessageAsync(client, conversation)).GetProperty("id").GetInt64());
        var refused = await client.PostAsJsonAsync("/api/mail/messages/actions", new { action = "forget", messages });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        Assert.Equal(2, Directory.GetFiles(new MailStore(root).MessagesOf(id)).Length);
        Assert.Equal([conversations[1]], await ConversationsAsync(client, "trash"));
        Assert.True((await MessageAsync(client, conversations[1])).GetProperty("downloaded").GetBoolean());
        Assert.Single(_server.Uids("Trash"));
    }

    [Fact]
    public async Task What_the_provider_refuses_goes_back_to_how_it_is_there()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Stubborn", Monday));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));
        _server.RefuseChanges = true;
        var engine = app.Services.GetRequiredService<MailEngine>();

        // Shown done while the copy hasn't tried yet; a copy that's running could try, be refused and undo it first.
        var account = await HoldAsync(app, id);
        (await ActAsync(client, MailActionKinds.Delete, conversation)).EnsureSuccessStatusCode();
        Assert.Equal([conversation], await ConversationsAsync(client, "trash"));
        engine.Start(account);
        await Until(async () => (await ConversationsAsync(client, "inbox")).Length == 1 && (await ConversationsAsync(client, "trash")).Length == 0,
            "The refused delete wasn't undone.");

        account = await HoldAsync(app, id);
        (await ActAsync(client, MailActionKinds.Read, conversation)).EnsureSuccessStatusCode();
        Assert.False((await MessageAsync(client, conversation)).GetProperty("unread").GetBoolean());
        engine.Start(account);
        await Until(async () => (await MessageAsync(client, conversation)).GetProperty("unread").GetBoolean(), "The refused read wasn't undone.");
        Assert.Single(_server.Uids("INBOX"));
    }

    [Fact]
    public async Task A_kept_copy_can_only_have_its_Trash_emptied_and_nobody_acts_on_anybody_elses_mail()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Kept", Monday));
        _server.Deliver("INBOX", TestMailServer.Message("Also kept", Monday.AddHours(1)));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversations = await ConversationsAsync(client, "inbox");
        (await ActAsync(client, MailActionKinds.Delete, conversations[0])).EnsureSuccessStatusCode();
        await Until(() => _server.Uids("Trash").Count == 1, "It wasn't moved to the provider's Trash.");

        // Somebody else's conversation is nothing to them, and somebody else's message isn't there.
        var bo = await app.AddUserAsync(client, "bo", mail: true);
        var acted = await (await ActAsync(bo, MailActionKinds.Read, conversations[1])).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, acted.GetProperty("messages").GetInt32());
        var theirs = (await MessageAsync(client, conversations[1])).GetProperty("id").GetInt64();
        Assert.Equal(HttpStatusCode.NotFound, (await bo.PostAsJsonAsync("/api/mail/messages/actions",
            new { action = "read", messages = new[] { theirs } })).StatusCode);
        Assert.True((await MessageAsync(client, conversations[1])).GetProperty("unread").GetBoolean());

        (await client.DeleteAsync($"/api/mail/accounts/{id}?keep=true")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await ActAsync(client, MailActionKinds.Read, conversations[1])).StatusCode);
        (await ActAsync(client, MailActionKinds.Forget, conversations[0])).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/mail/conversations/{conversations[0]}")).StatusCode);
        Assert.Equal([conversations[1]], await ConversationsAsync(client, "inbox"));
    }

    [Fact]
    public async Task What_isnt_possible_is_said_in_words()
    {
        _server.Deliver("INBOX", TestMailServer.Message("Plain", Monday));
        await using var app = CreateApp();
        var (client, _, _) = await ConnectAsync(app);
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        Assert.Equal(HttpStatusCode.BadRequest, (await ActAsync(client, "shred", conversation)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ActAsync(client, MailActionKinds.Move, conversation, folder: "Nowhere")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ActAsync(client, MailActionKinds.Label, conversation, label: "Family")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/mail/messages/actions",
            new { action = "forget", messages = new[] { (await MessageAsync(client, conversation)).GetProperty("id").GetInt64() } })).StatusCode);
        // Of a conversation, forget means what's in its Trash: here nothing.
        var nothing = await (await ActAsync(client, MailActionKinds.Forget, conversation)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, nothing.GetProperty("messages").GetInt32());
        Assert.Equal([conversation], await ConversationsAsync(client, "inbox"));
    }
}
