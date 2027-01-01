using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using MailStore = Homebase.Core.Mail.MailStore;

namespace Homebase.Tests.Mail;

/// <summary>
/// Sending: through the account's own server, as its own address; replies joining their conversation; forwards with
/// what was attached; uploads attached; and a copy in Sent only where the provider doesn't keep one itself.
/// </summary>
public sealed class MailSendingTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();

    public MailSendingTests() =>
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private TestHost CreateApp(long? largest = null, Func<string, StorageReport?>? space = null, TimeSpan? timeout = null,
        TimeProvider? clock = null) =>
        new(Path.Combine(_temporary, "Config"), mail: new MailOptions
    {
        Clock = clock ?? TimeProvider.System,
        PinnedCertificates = [_server.Fingerprint],
        AskEvery = TimeSpan.FromSeconds(30),
        RetryAfter = TimeSpan.FromMilliseconds(200),
        Timeout = timeout ?? TimeSpan.FromSeconds(10),
        SentSettle = TimeSpan.FromMilliseconds(300),
        LargestSend = largest ?? 25L * 1024 * 1024,
        Space = space,
    });

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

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

    private static async Task<string[]> SubjectsAsync(HttpClient client, string mailbox) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations?mailbox={Uri.EscapeDataString(mailbox)}"))
            .GetProperty("conversations").EnumerateArray().Select(conversation => conversation.GetProperty("subject").GetString()!)];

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

    private static MimeMessage Parse(byte[] raw) => MimeMessage.Load(new MemoryStream(raw));

    private static bool? KeepsSent(string root, string id)
    {
        using var index = new MailStore(root).OpenIndex();
        return index.KeepsSent(id);
    }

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
    public async Task A_message_goes_out_as_the_accounts_own_and_is_filed_in_Sent_where_the_provider_doesnt()
    {
        _server.AddFolder("Sent", "\\Sent");
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);

        var response = await client.PostAsJsonAsync("/api/mail/send", new
        {
            account = id,
            to = new[] { "Ada <ada@elsewhere.test>" },
            cc = new[] { "bo@elsewhere.test" },
            bcc = new[] { "quiet@elsewhere.test" },
            subject = "Plans",
            html = "<p>Hello <b>Ada</b></p><p>See you</p>",
        });
        response.EnsureSuccessStatusCode();
        var sent = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.EndsWith("@example.test", sent.GetProperty("messageId").GetString());

        var message = Parse(Assert.Single(_server.Sent));
        Assert.Equal(_server.Address, message.From.Mailboxes.Single().Address);
        Assert.False(string.IsNullOrWhiteSpace(message.From.Mailboxes.Single().Name));
        Assert.Equal(["ada@elsewhere.test"], message.To.Mailboxes.Select(mailbox => mailbox.Address));
        Assert.Equal(["bo@elsewhere.test"], message.Cc.Mailboxes.Select(mailbox => mailbox.Address));
        Assert.Empty(message.Bcc);
        Assert.Contains("quiet@elsewhere.test", Assert.Single(_server.SentTo));
        Assert.Equal("Hello Ada\n\nSee you", message.TextBody!.Trim().ReplaceLineEndings("\n"));
        Assert.Contains("<b>Ada</b>", message.HtmlBody);

        // The provider doesn't keep a copy, so once it's had time to, the copy files one, read.
        await Until(() => _server.Uids("Sent").Count == 1, "It wasn't filed in Sent.");
        Assert.Contains("\\Seen", _server.FlagsOf("Sent", 1));
        Assert.Equal(message.MessageId, Parse(_server.Raw("Sent", 1)).MessageId);
        await Until(async () => (await SubjectsAsync(client, "sent")).SequenceEqual(["Plans"]), "It isn't in Sent here.");
        Assert.False(KeepsSent(root, id));

        // From now on it's filed without waiting to see.
        (await client.PostAsJsonAsync("/api/mail/send", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Again", text = "Hi" }))
            .EnsureSuccessStatusCode();
        await Until(() => _server.Uids("Sent").Count == 2, "The second wasn't filed in Sent.");
        // What waited to be filed goes only once the provider has said it has it, which is a moment after it does.
        var outgoing = Path.Combine(new MailStore(root).Root, id, "outgoing");
        await Until(() => Directory.GetFiles(outgoing).Length == 0, "What was filed is still waiting to be.");
    }

    [Fact]
    public async Task A_provider_that_files_its_own_copy_is_left_to()
    {
        _server.AddFolder("Sent", "\\Sent");
        _server.FilesSent = true;
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);

        (await client.PostAsJsonAsync("/api/mail/send", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Once", text = "Hi" }))
            .EnsureSuccessStatusCode();
        await Until(() => KeepsSent(root, id) == true, "It wasn't found that the provider keeps its own copy.");
        await LookAsync(app, id);
        Assert.Single(_server.Uids("Sent"));
        Assert.Equal(["Once"], await SubjectsAsync(client, "sent"));
    }

    [Fact]
    public async Task Gmail_keeps_its_own_copy_so_nothing_is_filed()
    {
        _server.Gmail = true;
        _server.FilesSent = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Sent Mail", "\\Sent");
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);

        (await client.PostAsJsonAsync("/api/mail/send", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "From Gmail", text = "Hi" }))
            .EnsureSuccessStatusCode();
        await Until(async () => (await SubjectsAsync(client, "sent")).SequenceEqual(["From Gmail"]), "It isn't in Sent here.");
        await LookAsync(app, id);
        Assert.Single(_server.Uids("[Gmail]/All Mail"));
        Assert.Empty(_server.Uids("[Gmail]/Sent Mail"));
        Assert.False(Directory.Exists(Path.Combine(new MailStore(root).Root, id, "outgoing")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_send_finishing_after_its_accounts_copy_was_deleted_keeps_nothing_of_it(bool theirs)
    {
        _server.AddFolder("Sent", "\\Sent");
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        var engine = app.Services.GetRequiredService<MailEngine>();
        var user = Path.GetFileName(root);
        var held = _server.HoldNextSend();
        // One somebody wrote, or one Uncloud wrote for them, such as an invitation.
        var sending = theirs
            ? client.PostAsJsonAsync("/api/mail/send", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Late", text = "Hi" })
            : engine.SendWrittenAsync(user, _server.Address, null, from =>
            {
                var message = new MimeMessage { Subject = "Late", Body = new TextPart("plain") { Text = "Hi" } };
                message.From.Add(from);
                message.To.Add(new MailboxAddress(null, "ada@elsewhere.test"));
                return message;
            }, CancellationToken.None) as Task;
        try
        {
            await held.Holding.WaitAsync(TimeSpan.FromSeconds(10));
            (await client.DeleteAsync($"/api/mail/accounts/{id}?keep=true")).EnsureSuccessStatusCode();
            (await client.DeleteAsync($"/api/mail/accounts/{id}?keep=false")).EnsureSuccessStatusCode();
        }
        finally { held.LetGo(); }

        // It went, and says so; only the copy to file in Sent isn't kept.
        await sending;
        if (sending is Task<HttpResponseMessage> answer) (await answer).EnsureSuccessStatusCode();
        Assert.Single(_server.Sent);
        Assert.False(Directory.Exists(Path.Combine(new MailStore(root).Root, id)));
        Assert.False(new MailStore(root).Keeps(id));
    }

    [Fact]
    public async Task A_message_says_who_replies_go_to_so_an_app_can_show_it_before_sending()
    {
        var notice = TestMailServer.Message("Newsletter", Monday, from: "News <news@elsewhere.test>", messageId: "news@elsewhere.test");
        notice.ReplyTo.Add(MimeKit.MailboxAddress.Parse("Replies <replies@elsewhere.test>"));
        _server.Deliver("INBOX", notice);
        await using var app = CreateApp();
        var (client, _, _) = await ConnectAsync(app);
        var conversation = (await client.GetFromJsonAsync<JsonElement>("/api/mail/conversations")).GetProperty("conversations")[0];
        var message = (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation.GetProperty("id").GetInt64()}"))
            .GetProperty("messages")[0];

        var replyTo = Assert.Single(message.GetProperty("replyTo").EnumerateArray());
        Assert.Equal("replies@elsewhere.test", replyTo.GetProperty("address").GetString());
        Assert.Equal("Replies", replyTo.GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_reply_goes_from_the_account_it_came_to_and_joins_its_conversation()
    {
        _server.AddFolder("Sent", "\\Sent");
        _server.FilesSent = true;
        var plans = TestMailServer.Message("Plans", Monday, from: "Ada <ada@elsewhere.test>", messageId: "plans@elsewhere.test");
        plans.References.Add("earlier@elsewhere.test");
        _server.Deliver("INBOX", plans);
        await using var app = CreateApp();
        var (client, _, _) = await ConnectAsync(app);
        var conversation = (await client.GetFromJsonAsync<JsonElement>("/api/mail/conversations")).GetProperty("conversations")[0];
        var answered = (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation.GetProperty("id").GetInt64()}"))
            .GetProperty("messages")[0].GetProperty("id").GetInt64();

        (await client.PostAsJsonAsync("/api/mail/send", new { inReplyTo = answered, text = "Yes!" })).EnsureSuccessStatusCode();

        var reply = Parse(Assert.Single(_server.Sent));
        Assert.Equal("Re: Plans", reply.Subject);
        Assert.Equal(["ada@elsewhere.test"], reply.To.Mailboxes.Select(mailbox => mailbox.Address));
        Assert.Equal("plans@elsewhere.test", reply.InReplyTo);
        Assert.Equal(["earlier@elsewhere.test", "plans@elsewhere.test"], reply.References);
        await Until(async () => (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation.GetProperty("id").GetInt64()}"))
                .GetProperty("messages").GetArrayLength() == 2, "The reply didn't join its conversation.");
    }

    [Fact]
    public async Task A_forward_carries_what_was_attached_and_an_upload_is_attached_once()
    {
        var invoice = TestMailServer.Message("Your invoice", Monday, from: "Shop <shop@elsewhere.test>");
        var body = new BodyBuilder { TextBody = "Attached." };
        body.Attachments.Add("invoice.pdf", "%PDF-1.4 a pretend invoice"u8.ToArray(), new ContentType("application", "pdf"));
        invoice.Body = body.ToMessageBody();
        _server.Deliver("INBOX", invoice);
        await using var app = CreateApp();
        var (client, _, _) = await ConnectAsync(app);
        var conversation = (await client.GetFromJsonAsync<JsonElement>("/api/mail/conversations")).GetProperty("conversations")[0];
        var forwarded = (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation.GetProperty("id").GetInt64()}"))
            .GetProperty("messages")[0].GetProperty("id").GetInt64();

        using var notes = new ByteArrayContent("Some notes."u8.ToArray());
        notes.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
        var uploaded = await (await client.PostAsync("/api/mail/uploads?name=notes.txt", notes)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("notes.txt", "text/plain", 11), (uploaded.GetProperty("name").GetString(), uploaded.GetProperty("type").GetString(),
            uploaded.GetProperty("size").GetInt32()));
        var upload = uploaded.GetProperty("id").GetString();

        (await client.PostAsJsonAsync("/api/mail/send", new
        {
            forward = forwarded, to = new[] { "bo@elsewhere.test" }, text = "For you.", attachments = new[] { upload },
        })).EnsureSuccessStatusCode();

        var sent = Parse(Assert.Single(_server.Sent));
        Assert.Equal("Fwd: Your invoice", sent.Subject);
        Assert.Equal(["invoice.pdf", "notes.txt"], sent.Attachments.Select(attachment => ((MimePart)attachment).FileName));
        Assert.Null(sent.InReplyTo);
        // Sent, the upload is let go of.
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/mail/send", new
        {
            forward = forwarded, to = new[] { "bo@elsewhere.test" }, attachments = new[] { upload },
        })).StatusCode);
    }

    [Fact]
    public async Task A_server_slow_to_take_a_message_is_waited_for()
    {
        // A big message can keep a server busy past the usual wait once it has all of it, scanning it or passing it on,
        // as Bridge does. Given up on then, it would be said not to have gone, and sent again.
        await using var app = CreateApp(timeout: TimeSpan.FromSeconds(1));
        var (client, id, _) = await ConnectAsync(app);
        var held = _server.HoldNextSend();
        var sending = client.PostAsJsonAsync("/api/mail/send", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Video", text = "Hi" });
        await held.Holding.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(TimeSpan.FromSeconds(3));
        held.LetGo();
        (await sending).EnsureSuccessStatusCode();
        Assert.Equal("Video", Parse(Assert.Single(_server.Sent)).Subject);
    }

    [Fact]
    public async Task A_send_goes_on_when_whoever_asked_stops_waiting()
    {
        // The web app sends in the background, and a phone puts an app away: a page closed or an app suspended once the
        // host has the message mustn't stop it halfway, or leave the draft to be sent again.
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var draft = (await (await client.PostAsJsonAsync("/api/mail/drafts", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Video" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var held = _server.HoldNextSend();
        using var away = new CancellationTokenSource();
        var sending = client.PostAsJsonAsync("/api/mail/send",
            new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Video", text = "Hi", draft }, away.Token);
        await held.Holding.WaitAsync(TimeSpan.FromSeconds(30));
        await away.CancelAsync();
        held.LetGo();
        await Until(async () => (await client.GetAsync($"/api/mail/drafts/{draft}")).StatusCode == HttpStatusCode.NotFound,
            "The draft wasn't thrown away once it was sent.");
        Assert.Equal("Video", Parse(Assert.Single(_server.Sent)).Subject);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
    }

    [Fact]
    public async Task A_draft_asked_for_again_with_the_same_words_goes_out_once()
    {
        // A phone gives up after a minute and the person sends again, or the page lost the answer and sends the draft
        // once more. The first is still going, or has already gone: it must not be delivered twice.
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var draft = (await (await client.PostAsJsonAsync("/api/mail/drafts", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Video", text = "Hi" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var body = new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Video", text = "Hi", draft };
        var held = _server.HoldNextSend();
        var first = client.PostAsJsonAsync("/api/mail/send", body);
        await held.Holding.WaitAsync(TimeSpan.FromSeconds(30));
        var second = client.PostAsJsonAsync("/api/mail/send", body);
        held.LetGo();
        (await first).EnsureSuccessStatusCode();
        (await second).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/mail/send", body)).EnsureSuccessStatusCode();
        Assert.Equal("Video", Parse(Assert.Single(_server.Sent)).Subject);
    }

    [Fact]
    public async Task A_draft_asked_for_again_with_different_words_goes_out_again()
    {
        // The same draft with different words is a different message, not the one already sent.
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var draft = (await (await client.PostAsJsonAsync("/api/mail/drafts", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Video", text = "Hi" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        (await client.PostAsJsonAsync("/api/mail/send", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Video", text = "Hi", draft }))
            .EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/mail/send", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Video", text = "Hi again", draft }))
            .EnsureSuccessStatusCode();
        Assert.Equal(new[] { "Video", "Video" }, _server.Sent.Select(raw => Parse(raw).Subject!).ToArray());
        Assert.Contains("Hi again", Encoding.UTF8.GetString(_server.Sent.Last()));
    }

    [Fact]
    public async Task A_draft_being_sent_says_so()
    {
        // An app that stopped hearing about a send reads its draft to know whether to wait.
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var draft = (await (await client.PostAsJsonAsync("/api/mail/drafts", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Video" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var held = _server.HoldNextSend();
        var sending = client.PostAsJsonAsync("/api/mail/send",
            new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Video", text = "Hi", draft });
        await held.Holding.WaitAsync(TimeSpan.FromSeconds(30));

        var kept = await client.GetFromJsonAsync<JsonElement>($"/api/mail/drafts/{draft}");
        Assert.True(kept.GetProperty("sending").GetBoolean());
        // So does the list, which a page reloaded or an app opened again reads first.
        var listed = Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/mail/drafts")).EnumerateArray());
        Assert.True(listed.GetProperty("sending").GetBoolean());

        held.LetGo();
        (await sending).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/mail/drafts/{draft}")).StatusCode);
        Assert.Equal("Video", Parse(Assert.Single(_server.Sent)).Subject);
    }

    [Fact]
    public async Task A_draft_that_couldnt_go_says_why()
    {
        // Said to an app that stopped hearing about the send, which would otherwise only know it lost the answer.
        var clock = new TestClock();
        await using var app = CreateApp(clock: clock);
        var (client, id, _) = await ConnectAsync(app);
        var draft = (await (await client.PostAsJsonAsync("/api/mail/drafts", new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Offer" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var fresh = await client.GetFromJsonAsync<JsonElement>($"/api/mail/drafts/{draft}");
        Assert.False(fresh.TryGetProperty("sending", out _) && fresh.GetProperty("sending").GetBoolean());
        Assert.False(fresh.TryGetProperty("notSent", out var none) && none.ValueKind == JsonValueKind.String);

        _server.RefuseMessagesWith = "free money";
        var refused = await client.PostAsJsonAsync("/api/mail/send",
            new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Offer", text = "free money", draft });
        Assert.False(refused.IsSuccessStatusCode);
        var said = (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString();

        var kept = await client.GetFromJsonAsync<JsonElement>($"/api/mail/drafts/{draft}");
        Assert.Equal(said, kept.GetProperty("notSent").GetString());
        Assert.False(kept.TryGetProperty("sending", out var sending) && sending.GetBoolean());
        // What's said is the host's to say: the draft's own file doesn't keep it.
        var file = Assert.Single(Directory.GetFiles(_temporary, $"{draft}.json", SearchOption.AllDirectories));
        Assert.DoesNotContain("NotSent", File.ReadAllText(file));
        // Said for an hour: long after that, nobody is waiting to be told.
        clock.Now += TimeSpan.FromMinutes(61);
        var later = await client.GetFromJsonAsync<JsonElement>($"/api/mail/drafts/{draft}");
        Assert.False(later.TryGetProperty("notSent", out var stale) && stale.ValueKind == JsonValueKind.String);
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/mail/drafts")).EnumerateArray().Single().TryGetProperty("sending", out _));

        // Sent again, it goes.
        _server.RefuseMessagesWith = null;
        (await client.PostAsJsonAsync("/api/mail/send",
            new { account = id, to = new[] { "ada@elsewhere.test" }, subject = "Offer", text = "Lunch?", draft })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/mail/drafts/{draft}")).StatusCode);
    }

    [Fact]
    public async Task What_cant_be_sent_is_said_in_words()
    {
        _server.RefuseRecipient = "nobody@elsewhere.test";
        await using var app = CreateApp(largest: 4000);
        var (client, id, _) = await ConnectAsync(app);

        async Task<(HttpStatusCode Status, string Detail)> Send(object draft)
        {
            var response = await client.PostAsJsonAsync("/api/mail/send", draft);
            var detail = response.IsSuccessStatusCode ? "" : (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!;
            return (response.StatusCode, detail);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { account = id, subject = "To nobody" })).Status);
        var bad = await Send(new { account = id, to = new[] { "not an address" } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
        Assert.Contains("isn’t a valid email address", bad.Detail);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { to = new[] { "ada@elsewhere.test" } })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(new { account = id, to = new[] { "ada@elsewhere.test" }, inReplyTo = 1, forward = 1 })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(new { account = "0123456789abcdef0123456789abcdef", to = new[] { "ada@elsewhere.test" } })).Status);
        var refused = await Send(new { account = id, to = new[] { "nobody@elsewhere.test" }, text = "Hello?" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
        Assert.Contains("wouldn’t send to nobody@elsewhere.test", refused.Detail);
        var large = await Send(new { account = id, to = new[] { "ada@elsewhere.test" }, text = new string('x', 5000) });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.Status);
        using var big = new ByteArrayContent(new byte[5000]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.PostAsync("/api/mail/uploads?name=big.bin", big)).StatusCode);
        Assert.Empty(_server.Sent);

        // Nobody sends from anybody else's account.
        var bo = await app.AddUserAsync(client, "bo", mail: true);
        Assert.Equal(HttpStatusCode.NotFound, (await bo.PostAsJsonAsync("/api/mail/send",
            new { account = id, to = new[] { "ada@elsewhere.test" }, text = "Not mine" })).StatusCode);
        Assert.Empty(_server.Sent);
    }

    [Fact]
    public async Task An_upload_stops_short_of_filling_the_drive()
    {
        await using var app = CreateApp(space: _ => new StorageReport(100, 1L << 40));
        var client = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(client, _host);

        using var notes = new ByteArrayContent(new byte[4096]);
        var response = await client.PostAsync("/api/mail/uploads?name=notes.txt", notes);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("isn’t room", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(await TestHost.UserRootAsync(client), ".mail", MailStore.UploadsName), "*",
            SearchOption.AllDirectories));
    }

    [Fact]
    public async Task An_upload_left_a_day_is_let_go_of()
    {
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        using var notes = new ByteArrayContent("Some notes."u8.ToArray());
        var uploaded = await (await client.PostAsync("/api/mail/uploads?name=notes.txt", notes)).Content.ReadFromJsonAsync<JsonElement>();
        var upload = uploaded.GetProperty("id").GetString()!;
        var directory = Path.Combine(root, ".mail", MailStore.UploadsName);
        foreach (var path in new[] { Path.Combine(directory, upload), Path.Combine(directory, upload + ".json") })
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-2));

        await LookAsync(app, id);
        Assert.False(File.Exists(Path.Combine(directory, upload)));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/mail/send", new
        {
            account = id, to = new[] { "ada@elsewhere.test" }, text = "Gone", attachments = new[] { upload },
        })).StatusCode);
        Assert.Empty(_server.Sent);
    }
}
