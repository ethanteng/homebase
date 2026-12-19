using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using Microsoft.Extensions.DependencyInjection;
using MailStore = Homebase.Core.Mail.MailStore;

namespace Homebase.Tests.Mail;

/// <summary>
/// Taking mail off the provider's server once Uncloud has a safe copy (docs/mail.md, Removing mail from the provider):
/// only after a backup that started once the message was copied and listed, and once the setting was chosen; never
/// Drafts; kept in Uncloud whatever the server says after, with what's done to it done here alone.
/// </summary>
public sealed class MailRemovalTests : IAsyncDisposable
{
    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();
    /// <summary>The host's backups, as the engine is told of them: on, and none made yet.</summary>
    private MailBackups _backups = new(true, null);

    private static readonly DateTimeOffset LongAgo = DateTimeOffset.UtcNow.AddDays(-60);

    public MailRemovalTests() =>
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private TestHost CreateApp(int removeBatch = 500) => new(Path.Combine(_temporary, "Config"), mail: new MailOptions
    {
        RemoveBatch = removeBatch,
        PinnedCertificates = [_server.Fingerprint],
        AskEvery = TimeSpan.FromSeconds(30),
        RetryAfter = TimeSpan.FromMilliseconds(200),
        Timeout = TimeSpan.FromSeconds(10),
        Backups = () => _backups,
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

    private static Task<HttpResponseMessage> ChooseAsync(HttpClient client, string id, string unit, int amount = 0) =>
        client.PatchAsJsonAsync($"/api/mail/accounts/{id}", new { removal = new { unit, amount } });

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

    /// <summary>
    /// Waits until everything on the account's server is copied and named in its removal list, mail delivered just now
    /// included. Until a look has read it, the index doesn't know of new mail, and what it does know may all be listed
    /// already: so a whole look first, then more until it's listed, which a look does once an earlier one has copied it.
    /// </summary>
    private static async Task ListedAsync(TestHost app, string root, string id)
    {
        for (var looks = 1; ; looks++)
        {
            await LookAsync(app, id);
            using var index = new MailStore(root).OpenIndex();
            var counts = index.Counts(id);
            if (counts.Downloaded == counts.Messages && index.Unlisted(id, 1).Count == 0) return;
            Assert.True(looks < 10, "The account's messages weren't all copied and listed.");
        }
    }

    /// <summary>A backup that read every file, starting now.</summary>
    private void BackedUp() => _backups = new MailBackups(true, DateTimeOffset.UtcNow.AddMilliseconds(1));

    private static async Task<long[]> ConversationsAsync(HttpClient client, string mailbox) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations?mailbox={Uri.EscapeDataString(mailbox)}"))
            .GetProperty("conversations").EnumerateArray().Select(conversation => conversation.GetProperty("id").GetInt64())];

    private static async Task<JsonElement> MessageAsync(HttpClient client, long conversation) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation}")).GetProperty("messages")[0];

    private static (long Id, string File, bool Downloaded, MailKit.MessageFlags Flags, DateTimeOffset? DeletedAt)? Find(string root,
        string id, string messageId)
    {
        using var index = new MailStore(root).OpenIndex();
        return index.Find(id, messageId);
    }

    /// <summary>Every command that changed something at the provider.</summary>
    private IReadOnlyList<string> Changes() =>
        [.. _server.Commands.Where(command => command.Replace("UID ", "", StringComparison.Ordinal).Split(' ')[0]
            is "STORE" or "MOVE" or "COPY" or "EXPUNGE" or "APPEND")];

    [Fact]
    public async Task A_message_leaves_only_after_a_backup_that_started_once_it_was_copied()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Old news", LongAgo, body: "porridge", messageId: "old@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        (await ChooseAsync(client, id, "hours")).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);

        // Backups on, but none since it was copied: it stays.
        await LookAsync(app, id);
        Assert.Single(_server.Uids("INBOX"));

        BackedUp();
        await LookAsync(app, id);
        Assert.Empty(_server.Uids("INBOX"));
        // Expunged from Trash too, so the room is free at once.
        Assert.Empty(_server.Uids("Trash"));
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));
        var message = await MessageAsync(client, conversation);
        Assert.True(message.GetProperty("onlyInUncloud").GetBoolean());
        Assert.Contains("porridge", message.GetProperty("text").GetString());

        // New mail since that backup waits for the next.
        _server.Deliver("INBOX", TestMailServer.Message("Fresh news", DateTimeOffset.UtcNow.AddMinutes(-5), messageId: "fresh@elsewhere.test"));
        await ListedAsync(app, root, id);
        await LookAsync(app, id);
        Assert.Single(_server.Uids("INBOX"));

        BackedUp();
        await LookAsync(app, id);
        Assert.Empty(_server.Uids("INBOX"));
        Assert.Equal(2, (await ConversationsAsync(client, "inbox")).Length);
        var account = (await client.GetFromJsonAsync<JsonElement>("/api/mail/accounts"))[0];
        Assert.Equal(2, account.GetProperty("copy").GetProperty("onlyInUncloud").GetInt64());
        Assert.Equal("hours", account.GetProperty("removal").GetProperty("unit").GetString());
        Assert.Equal(0, account.GetProperty("removal").GetProperty("amount").GetInt32());
    }

    [Fact]
    public async Task Mail_copied_before_the_setting_waits_for_the_first_backup_after_it()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Last year", LongAgo, messageId: "last@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        Assert.True(Find(root, id, "last@elsewhere.test")?.Downloaded);
        // A backup that read everything, once the message was copied but before anybody chose to remove anything.
        BackedUp();
        await Task.Delay(20);

        (await ChooseAsync(client, id, "days", 7)).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);
        await LookAsync(app, id);
        Assert.Single(_server.Uids("INBOX"));

        BackedUp();
        await LookAsync(app, id);
        Assert.Empty(_server.Uids("INBOX"));
    }

    [Fact]
    public async Task What_left_the_server_isnt_followed_into_Trash_even_once_its_folder_is_numbered_afresh()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Old", LongAgo, messageId: "old@elsewhere.test"));
        _server.Deliver("INBOX", TestMailServer.Message("Recent", DateTimeOffset.UtcNow.AddHours(-1), messageId: "recent@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        (await ChooseAsync(client, id, "weeks", 2)).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);
        BackedUp();
        await LookAsync(app, id);
        Assert.Single(_server.Uids("INBOX"));

        _server.Renumber("INBOX");
        await LookAsync(app, id);
        await LookAsync(app, id);

        Assert.Null(Find(root, id, "old@elsewhere.test")?.DeletedAt);
        Assert.Null(Find(root, id, "recent@elsewhere.test")?.DeletedAt);
        Assert.Equal(2, (await ConversationsAsync(client, "inbox")).Length);
        Assert.Empty(await ConversationsAsync(client, "trash"));
        // The one still there is found again where it is, not copied twice.
        using var index = new MailStore(root).OpenIndex();
        Assert.Equal(2, index.Counts(id).Messages);
        Assert.Single(_server.Uids("INBOX"));
    }

    [Fact]
    public async Task What_is_done_to_mail_that_left_the_server_is_done_in_Uncloud_alone()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.AddFolder("Archive", "\\Archive");
        _server.Deliver("INBOX", TestMailServer.Message("Postcard", LongAgo, messageId: "postcard@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        (await ChooseAsync(client, id, "months", 1)).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);
        BackedUp();
        await LookAsync(app, id);
        Assert.Empty(_server.Uids("INBOX"));
        var before = Changes().Count;

        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));
        foreach (var action in new[] { "read", "flag", "archive" })
            (await client.PostAsJsonAsync("/api/mail/messages/actions", new { action, conversations = new[] { conversation } }))
                .EnsureSuccessStatusCode();
        var message = await MessageAsync(client, conversation);
        Assert.False(message.GetProperty("unread").GetBoolean());
        Assert.True(message.GetProperty("flagged").GetBoolean());
        Assert.Empty(await ConversationsAsync(client, "inbox"));
        Assert.Equal([conversation], await ConversationsAsync(client, "archive"));

        (await client.PostAsJsonAsync("/api/mail/messages/actions", new { action = "delete", conversations = new[] { conversation } }))
            .EnsureSuccessStatusCode();
        Assert.Equal([conversation], await ConversationsAsync(client, "trash"));
        (await client.PostAsJsonAsync("/api/mail/messages/actions", new { action = "restore", conversations = new[] { conversation } }))
            .EnsureSuccessStatusCode();
        Assert.Equal([conversation], await ConversationsAsync(client, "archive"));

        await LookAsync(app, id);
        // Nothing was asked of the provider, nothing waits for it, and what the copy reads there undoes none of it.
        Assert.True(before == Changes().Count, string.Join("\n", Changes().Skip(before)));
        using (var index = new MailStore(root).OpenIndex()) Assert.Empty(index.Pending(id));
        Assert.True((await MessageAsync(client, conversation)).GetProperty("flagged").GetBoolean());
        Assert.Equal([conversation], await ConversationsAsync(client, "archive"));

        (await client.PostAsJsonAsync("/api/mail/messages/actions", new { action = "delete", conversations = new[] { conversation } }))
            .EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/mail/messages/actions", new { action = "forget", conversations = new[] { conversation } }))
            .EnsureSuccessStatusCode();
        Assert.Null(Find(root, id, "postcard@elsewhere.test"));
        Assert.Equal(before, Changes().Count);
    }

    [Fact]
    public async Task Drafts_stay_on_the_server()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.AddFolder("Drafts", "\\Drafts");
        _server.Deliver("INBOX", TestMailServer.Message("Letter", LongAgo));
        _server.Deliver("Drafts", TestMailServer.Message("Half written", LongAgo, from: _server.Address, to: "friend@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        (await ChooseAsync(client, id, "hours")).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);
        BackedUp();
        await LookAsync(app, id);

        Assert.Empty(_server.Uids("INBOX"));
        Assert.Single(_server.Uids("Drafts"));
    }

    [Fact]
    public async Task On_Gmail_All_Mail_and_Spam_both_leave()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Spam", "\\Junk");
        _server.AddFolder("[Gmail]/Trash", "\\Trash");
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Dinner", LongAgo), gmailId: 101, gmailThread: 101, labels: ["\\Inbox", "Family"]);
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Filed", LongAgo), gmailId: 102, gmailThread: 102);
        _server.Deliver("[Gmail]/Spam", TestMailServer.Message("Prize", LongAgo), gmailId: 103, gmailThread: 103);
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        (await ChooseAsync(client, id, "days", 30)).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);
        BackedUp();
        await LookAsync(app, id);

        Assert.Empty(_server.Uids("[Gmail]/All Mail"));
        Assert.Empty(_server.Uids("[Gmail]/Spam"));
        Assert.Empty(_server.Uids("[Gmail]/Trash"));
        // Each still where it was in Uncloud: the inbox, its label, All Mail and Spam.
        Assert.Single(await ConversationsAsync(client, "inbox"));
        Assert.Single(await ConversationsAsync(client, $"{id}:label:Family"));
        Assert.Equal(2, (await ConversationsAsync(client, "all")).Length);
        Assert.Single(await ConversationsAsync(client, "junk"));
        Assert.Empty(await ConversationsAsync(client, "trash"));
    }

    [Fact]
    public async Task A_reply_to_a_conversation_only_in_Uncloud_joins_it_though_Gmail_starts_one_of_its_own()
    {
        _server.Gmail = true;
        _server.FilesSent = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Trash", "\\Trash");
        _server.Deliver("[Gmail]/All Mail", TestMailServer.Message("Plans", LongAgo, from: "Ada <ada@elsewhere.test>", messageId: "plans@elsewhere.test"),
            gmailId: 101, gmailThread: 101, labels: ["\\Inbox"]);
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        (await ChooseAsync(client, id, "days", 30)).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);
        BackedUp();
        await LookAsync(app, id);
        Assert.Empty(_server.Uids("[Gmail]/All Mail"));
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));

        (await client.PostAsJsonAsync("/api/mail/send", new { inReplyTo = (await MessageAsync(client, conversation)).GetProperty("id").GetInt64(), text = "Yes!" }))
            .EnsureSuccessStatusCode();
        // Gmail files it in a conversation of its own, having nothing left to put it with: here it joins the one it answers.
        var reply = MimeKit.MimeMessage.Load(new MemoryStream(Assert.Single(_server.Sent))).MessageId;
        Assert.NotNull(reply);
        for (var looks = 1; Find(root, id, reply) is null; looks++)
        {
            Assert.True(looks < 10, "The reply wasn't copied.");
            await LookAsync(app, id);
        }
        Assert.Single(_server.Uids("[Gmail]/All Mail"));
        Assert.Equal([conversation], await ConversationsAsync(client, "all"));
        var messages = (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation}")).GetProperty("messages");
        Assert.Equal(["Plans", "Re: Plans"], messages.EnumerateArray().Select(message => message.GetProperty("subject").GetString()));
    }

    [Fact]
    public async Task Where_a_folder_of_all_mail_keeps_it_too_it_leaves_there_as_well()
    {
        // As Proton keeps every message in All Mail as well as its own folder.
        _server.AddFolder("All Mail", "\\All");
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver(TestMailServer.Message("Both places", LongAgo, messageId: "both@elsewhere.test"), "INBOX", "All Mail");
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        (await ChooseAsync(client, id, "days", 7)).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);
        BackedUp();
        await LookAsync(app, id);
        await LookAsync(app, id);

        Assert.Empty(_server.Uids("INBOX"));
        Assert.Empty(_server.Uids("All Mail"));
        Assert.Empty(_server.Uids("Trash"));
        Assert.Single(await ConversationsAsync(client, "inbox"));
        Assert.Null(Find(root, id, "both@elsewhere.test")?.DeletedAt);
    }

    [Fact]
    public async Task A_big_mailbox_leaves_a_batch_at_a_time()
    {
        _server.AddFolder("Trash", "\\Trash");
        for (var day = 0; day < 5; day++) _server.Deliver("INBOX", TestMailServer.Message($"Day {day}", LongAgo.AddDays(day)));
        await using var app = CreateApp(removeBatch: 2);
        var (client, id, root) = await ConnectAsync(app);
        (await ChooseAsync(client, id, "hours")).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);
        BackedUp();
        app.Services.GetRequiredService<MailEngine>().Poke(id);
        await MailCopyTests.Until(() => _server.Uids("INBOX").Count == 0, () => "The rest didn't follow the first batch.");
        Assert.Equal(5, (await ConversationsAsync(client, "inbox")).Length);
    }

    [Fact]
    public async Task How_many_would_leave_is_said_before_anything_is_chosen()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.AddFolder("Drafts", "\\Drafts");
        var now = DateTimeOffset.UtcNow;
        _server.Deliver("INBOX", TestMailServer.Message("Two months", now.AddDays(-60)));
        _server.Deliver("INBOX", TestMailServer.Message("Ten days", now.AddDays(-10)));
        _server.Deliver("INBOX", TestMailServer.Message("An hour", now.AddHours(-1)));
        var withheld = _server.Deliver("INBOX", TestMailServer.Message("Not copied yet", now.AddDays(-90)));
        _server.WithheldBodies[withheld] = true;
        _server.Deliver("Drafts", TestMailServer.Message("Draft", now.AddDays(-90), from: _server.Address));
        _server.Deliver("Trash", TestMailServer.Message("Deleted", now.AddDays(-90)));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);

        async Task<(long Messages, long NotCopied)> CountAsync(string unit, int amount)
        {
            var said = await client.GetFromJsonAsync<JsonElement>($"/api/mail/accounts/{id}/removal?unit={unit}&amount={amount}");
            Assert.True(said.GetProperty("backups").GetBoolean());
            return (said.GetProperty("messages").GetInt64(), said.GetProperty("notCopied").GetInt64());
        }

        Assert.Equal((1, 1), await CountAsync("days", 30));
        Assert.Equal((1, 1), await CountAsync("months", 1));
        Assert.Equal((2, 1), await CountAsync("weeks", 1));
        Assert.Equal((3, 1), await CountAsync("hours", 0));
        Assert.Equal((0, 0), await CountAsync("never", 0));
        Assert.Equal((0, 0), await CountAsync("years", 1));
    }

    [Fact]
    public async Task Nothing_is_offered_while_backups_are_off()
    {
        _backups = new MailBackups(false, null);
        _server.Deliver("INBOX", TestMailServer.Message("Letter", LongAgo));
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);

        var said = await client.GetFromJsonAsync<JsonElement>($"/api/mail/accounts/{id}/removal?unit=days&amount=30");
        Assert.False(said.GetProperty("backups").GetBoolean());
        var refused = await ChooseAsync(client, id, "days", 30);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("backups need to be on", await refused.Content.ReadAsStringAsync());
        // Turning it off is always allowed.
        (await ChooseAsync(client, id, "never")).EnsureSuccessStatusCode();
        var bad = await ChooseAsync(client, id, "fortnights", 2);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Turned_off_nothing_more_leaves_and_what_left_stays()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("First", LongAgo));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        (await ChooseAsync(client, id, "hours")).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);
        BackedUp();
        await LookAsync(app, id);
        Assert.Empty(_server.Uids("INBOX"));

        (await ChooseAsync(client, id, "never")).EnsureSuccessStatusCode();
        _server.Deliver("INBOX", TestMailServer.Message("Second", LongAgo));
        await LookAsync(app, id);
        BackedUp();
        await LookAsync(app, id);

        Assert.Single(_server.Uids("INBOX"));
        Assert.Equal(2, (await ConversationsAsync(client, "inbox")).Length);
    }

    [Fact]
    public async Task Turned_off_partway_what_is_still_on_the_server_follows_it_again()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Stays", LongAgo, messageId: "stays@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        (await ChooseAsync(client, id, "hours")).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);
        // The provider won't move it, so it's marked and still there when the setting is turned off.
        _server.RefuseChanges = true;
        BackedUp();
        await LookAsync(app, id);
        Assert.Single(_server.Uids("INBOX"));
        (await ChooseAsync(client, id, "never")).EnsureSuccessStatusCode();
        // A look already under way may have read the setting before it changed, so it's over before the provider
        // would let anything go.
        await LookAsync(app, id);
        _server.RefuseChanges = false;
        await LookAsync(app, id);

        Assert.Single(_server.Uids("INBOX"));
        var conversation = Assert.Single(await ConversationsAsync(client, "inbox"));
        Assert.False((await MessageAsync(client, conversation)).GetProperty("onlyInUncloud").GetBoolean());
        // It follows the provider again: deleted there, it goes into Uncloud's Trash.
        _server.Expunge("INBOX", _server.Uids("INBOX")[0]);
        await MailCopyTests.Until(() => Find(root, id, "stays@elsewhere.test")?.DeletedAt is not null,
            () => "It wasn't followed into Trash.");
    }

    [Fact]
    public async Task A_message_whose_file_went_missing_is_copied_again_not_taken_off()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Fragile", LongAgo, messageId: "fragile@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        var file = new MailStore(root).FileOf(id, Find(root, id, "fragile@elsewhere.test")!.Value.File);
        // The server waits to answer until the backup has started: choosing pokes the copy, which could otherwise copy
        // the file again and list it before then, and a backup that started after that would rightly let it go.
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.HoldCommands = hold.Task;
        try
        {
            File.Delete(file);
            (await ChooseAsync(client, id, "hours")).EnsureSuccessStatusCode();
            BackedUp();
        }
        finally
        {
            _server.HoldCommands = null;
            hold.TrySetResult();
        }
        await LookAsync(app, id);

        Assert.Single(_server.Uids("INBOX"));
        await MailCopyTests.Until(() => File.Exists(file), () => "It wasn't copied again.");
        await ListedAsync(app, root, id);
        BackedUp();
        await LookAsync(app, id);
        Assert.Empty(_server.Uids("INBOX"));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task A_message_arriving_with_the_Message_ID_of_one_being_taken_off_is_copied_not_taken_off()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.Deliver("INBOX", TestMailServer.Message("Plans", LongAgo, body: "the original", messageId: "same@elsewhere.test"));
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        (await ChooseAsync(client, id, "days", 7)).EnsureSuccessStatusCode();
        await ListedAsync(app, root, id);
        // The provider won't move it yet: it's marked to be taken off, and still there.
        _server.RefuseChanges = true;
        BackedUp();
        await LookAsync(app, id);
        Assert.Single(_server.Uids("INBOX"));

        // A list sends it back, with the same Message-ID, before the provider lets it go.
        _server.Deliver("INBOX", TestMailServer.Message("Plans", DateTimeOffset.UtcNow.AddMinutes(-1), body: "the echo",
            messageId: "same@elsewhere.test"));
        await LookAsync(app, id);
        _server.RefuseChanges = false;
        await LookAsync(app, id);

        // Only the one Uncloud copied and meant to take off has gone; the other is copied in its own right.
        var left = Assert.Single(_server.Uids("INBOX"));
        Assert.Contains("the echo", Encoding.UTF8.GetString(_server.Raw("INBOX", left)));
        await MailCopyTests.Until(() =>
        {
            using var index = new MailStore(root).OpenIndex();
            return index.Search("echo").Count == 1;
        }, () => "The message that came back wasn't copied.");
        using (var index = new MailStore(root).OpenIndex())
        {
            Assert.Equal(2, index.Counts(id).Messages);
            Assert.Equal(1, index.OnlyInUncloud(id));
        }
    }

    [Fact]
    public async Task A_disconnected_copy_put_back_from_a_backup_still_shows_the_folders_its_mail_was_in()
    {
        _server.AddFolder("Trash", "\\Trash");
        _server.AddFolder("Archive", "\\Archive");
        _server.AddFolder("Receipts");
        _server.Deliver("Archive", TestMailServer.Message("Filed", LongAgo));
        _server.Deliver("Receipts", TestMailServer.Message("Bakery", LongAgo));
        string id, root;
        await using (var app = CreateApp())
        {
            HttpClient client;
            (client, id, root) = await ConnectAsync(app);
            (await ChooseAsync(client, id, "hours")).EnsureSuccessStatusCode();
            await ListedAsync(app, root, id);
            BackedUp();
            await LookAsync(app, id);
            Assert.Empty(_server.Uids("Archive"));
            Assert.Empty(_server.Uids("Receipts"));
            // Disconnected, its copy kept.
            (await client.DeleteAsync($"/api/mail/accounts/{id}")).EnsureSuccessStatusCode();
        }
        foreach (var file in Directory.GetFiles(Path.Combine(root, MailStore.DirectoryName), MailStore.IndexName + "*"))
            File.Delete(file);

        await using (var app = CreateApp())
        {
            _ = app.Server;
            await MailCopyTests.Until(() =>
            {
                using var index = new MailStore(root).OpenIndex();
                return index.Counts(id).Messages == 2;
            }, () => "The kept copy wasn't put back in the index.");
            var client = await app.SignInAsync("owner");
            var boxes = await client.GetFromJsonAsync<JsonElement>("/api/mail/mailboxes");
            var account = boxes.GetProperty("accounts").EnumerateArray().Single(each => each.GetProperty("id").GetString() == id);
            var ids = account.GetProperty("mailboxes").EnumerateArray().Select(box => box.GetProperty("id").GetString()).ToList();
            Assert.Contains($"{id}:archive", ids);
            Assert.Contains($"{id}:folder:Receipts", ids);
            Assert.Single(await ConversationsAsync(client, $"{id}:folder:Receipts"));
            Assert.Single(await ConversationsAsync(client, $"{id}:archive"));
        }
    }

    [Fact]
    public async Task An_index_rebuilt_from_the_files_keeps_what_left_the_server()
    {
        // As after the host is put back from a backup, which leaves the index out.
        _server.AddFolder("Trash", "\\Trash");
        _server.AddFolder("Archive", "\\Archive");
        _server.Deliver("INBOX", TestMailServer.Message("Gone from the server", LongAgo, messageId: "gone@elsewhere.test"));
        _server.Deliver("Archive", TestMailServer.Message("Filed away", LongAgo, messageId: "filed@elsewhere.test"));
        _server.Deliver("INBOX", TestMailServer.Message("Still there", DateTimeOffset.UtcNow.AddHours(-1), messageId: "there@elsewhere.test"));
        string id, root;
        await using (var app = CreateApp())
        {
            HttpClient client;
            (client, id, root) = await ConnectAsync(app);
            (await ChooseAsync(client, id, "days", 30)).EnsureSuccessStatusCode();
            await ListedAsync(app, root, id);
            BackedUp();
            await LookAsync(app, id);
            Assert.Single(_server.Uids("INBOX"));
            Assert.Empty(_server.Uids("Archive"));
        }
        foreach (var file in Directory.GetFiles(Path.Combine(root, MailStore.DirectoryName), MailStore.IndexName + "*"))
            File.Delete(file);

        await using (var app = CreateApp())
        {
            _ = app.Server;
            await MailCopyTests.PassesAsync(app, id, 1);
            await LookAsync(app, id);
            var client = await app.SignInAsync("owner");
            Assert.Null(Find(root, id, "gone@elsewhere.test")?.DeletedAt);
            Assert.Null(Find(root, id, "filed@elsewhere.test")?.DeletedAt);
            Assert.Equal(2, (await ConversationsAsync(client, "inbox")).Length);
            var filed = Assert.Single(await ConversationsAsync(client, "archive"));
            Assert.True((await MessageAsync(client, filed)).GetProperty("onlyInUncloud").GetBoolean());
            Assert.Empty(await ConversationsAsync(client, "trash"));
        }
        using var index = new MailStore(root).OpenIndex();
        Assert.Equal(2, index.OnlyInUncloud(id));
        Assert.Single(_server.Uids("INBOX"));
    }
}
