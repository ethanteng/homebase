using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using MailKit;
using Microsoft.Extensions.DependencyInjection;
using MailStore = Homebase.Core.Mail.MailStore;

namespace Homebase.Tests.Mail;

/// <summary>
/// Drafts kept on the host: saved, changed, listed and thrown away through the API; their attachments kept as long as
/// they are; sent and gone; and what one answers found again by its Message-ID once the index has numbered everything
/// afresh. Each test runs against its own small IMAP and SMTP server on loopback.
/// </summary>
public sealed class MailDraftsTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();

    public MailDraftsTests() =>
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
        SentSettle = TimeSpan.FromMilliseconds(300),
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
    public async Task A_draft_is_kept_changed_and_listed_and_goes_once_its_sent_with_its_attachments_kept_till_then()
    {
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        using var notes = new ByteArrayContent("Some notes."u8.ToArray());
        var upload = (await (await client.PostAsync("/api/mail/uploads?name=notes.txt", notes)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetString()!;

        var saved = await (await client.PostAsJsonAsync("/api/mail/drafts", new
        {
            account = id, to = new[] { "ada@elsewhere.test" }, subject = "Plans", html = "<p>Friday?</p>", text = "Friday?",
            attachments = new[] { upload },
        })).Content.ReadFromJsonAsync<JsonElement>();
        var draft = saved.GetProperty("id").GetString()!;
        Assert.Equal("new", saved.GetProperty("kind").GetString());
        Assert.Equal("notes.txt", saved.GetProperty("attachments")[0].GetProperty("name").GetString());
        // A file each, beside the copy, out of the index.
        Assert.True(File.Exists(Path.Combine(root, ".mail", MailStore.DraftsName, draft + ".json")));

        (await client.PutAsJsonAsync($"/api/mail/drafts/{draft}", new
        {
            account = id, to = new[] { "ada@elsewhere.test" }, subject = "Plans for Friday", html = "<p>Friday at noon?</p>",
            text = "Friday at noon?", attachments = new[] { upload },
        })).EnsureSuccessStatusCode();
        var listed = Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/mail/drafts")).EnumerateArray());
        Assert.Equal("Plans for Friday", listed.GetProperty("subject").GetString());
        Assert.Equal("Friday at noon?", listed.GetProperty("snippet").GetString());
        Assert.Equal(1, listed.GetProperty("attachments").GetInt32());
        Assert.Equal("<p>Friday at noon?</p>",
            (await client.GetFromJsonAsync<JsonElement>($"/api/mail/drafts/{draft}")).GetProperty("html").GetString());

        // A day goes by: what a draft names is kept as long as the draft is, when uploads nobody kept go.
        using var other = new ByteArrayContent("Other notes."u8.ToArray());
        var loose = (await (await client.PostAsync("/api/mail/uploads?name=other.txt", other)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetString()!;
        var uploads = Path.Combine(root, ".mail", MailStore.UploadsName);
        foreach (var name in new[] { upload, upload + ".json", loose, loose + ".json" })
            File.SetLastWriteTimeUtc(Path.Combine(uploads, name), DateTime.UtcNow.AddDays(-2));
        await LookAsync(app, id);
        Assert.True(File.Exists(Path.Combine(uploads, upload)));
        Assert.False(File.Exists(Path.Combine(uploads, loose)));

        (await client.PostAsJsonAsync("/api/mail/send", new
        {
            account = id, to = new[] { "ada@elsewhere.test" }, subject = "Plans for Friday", text = "Friday at noon?",
            attachments = new[] { upload }, draft,
        })).EnsureSuccessStatusCode();
        Assert.Single(_server.Sent);
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/mail/drafts")).EnumerateArray());
        Assert.False(File.Exists(Path.Combine(uploads, upload)));
    }

    [Fact]
    public async Task A_draft_thrown_away_is_gone_and_nobody_else_sees_it()
    {
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var draft = (await (await client.PostAsJsonAsync("/api/mail/drafts", new { account = id, subject = "Secret" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var bo = await app.AddUserAsync(client, "bo", mail: true);
        Assert.Empty((await bo.GetFromJsonAsync<JsonElement>("/api/mail/drafts")).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await bo.GetAsync($"/api/mail/drafts/{draft}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bo.DeleteAsync($"/api/mail/drafts/{draft}")).StatusCode);

        (await client.DeleteAsync($"/api/mail/drafts/{draft}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/mail/drafts/{draft}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"/api/mail/drafts/{draft}", new { subject = "Again" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/mail/drafts/..%2F..%2Fsecrets")).StatusCode);
    }

    [Fact]
    public async Task Saving_one_draft_from_two_places_at_once_keeps_one_save_whole()
    {
        var store = new MailStore(Directory.CreateDirectory(Path.Combine(_temporary, "Person")).FullName);
        var id = store.SaveDraft(null, new MailDraftWrite(Subject: "First"), Monday).Id;
        var subjects = Enumerable.Range(1, 40).Select(number => $"Save {number} " + new string('x', 20_000)).ToList();

        await Task.WhenAll(subjects.Select(subject => Task.Run(() => store.SaveDraft(id, new MailDraftWrite(Subject: subject), Monday))));

        // Every save went through, the draft is one of them whole, and nothing is left half written beside it.
        Assert.Contains(store.Draft(id).Subject, subjects);
        Assert.Equal([$"{id}.json"], Directory.GetFiles(Path.Combine(store.Root, MailStore.DraftsName)).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_forward_opened_again_says_what_it_passes_on()
    {
        var invoice = TestMailServer.Message("Your invoice", Monday, from: "Shop <shop@elsewhere.test>");
        var body = new MimeKit.BodyBuilder { TextBody = "Attached." };
        body.Attachments.Add("invoice.pdf", "%PDF-1.4 a pretend invoice"u8.ToArray(), new MimeKit.ContentType("application", "pdf"));
        invoice.Body = body.ToMessageBody();
        _server.Deliver("INBOX", invoice);
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var conversation = (await client.GetFromJsonAsync<JsonElement>("/api/mail/conversations")).GetProperty("conversations")[0];
        var forwarded = (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation.GetProperty("id").GetInt64()}"))
            .GetProperty("messages")[0].GetProperty("id").GetInt64();

        var saved = await (await client.PostAsJsonAsync("/api/mail/drafts", new { account = id, kind = "forward", forward = forwarded, subject = "Fwd: Your invoice" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var draft = saved.GetProperty("id").GetString();
        var opened = await client.GetFromJsonAsync<JsonElement>($"/api/mail/drafts/{draft}");
        Assert.Equal(["invoice.pdf"], opened.GetProperty("passing").EnumerateArray().Select(name => name.GetString()));

        // Read from the message as it's opened, not kept with the draft.
        var kept = File.ReadAllText(Directory.GetFiles(_host, $"{draft}.json", SearchOption.AllDirectories).Single());
        Assert.DoesNotContain("invoice.pdf", kept);
        // Not a forward, nothing passed on.
        var reply = await (await client.PostAsJsonAsync("/api/mail/drafts", new { account = id, inReplyTo = forwarded, subject = "Re: Your invoice" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var replied = await client.GetFromJsonAsync<JsonElement>($"/api/mail/drafts/{reply.GetProperty("id").GetString()}");
        Assert.Equal(JsonValueKind.Null, replied.GetProperty("passing").ValueKind);
    }

    [Fact]
    public async Task A_draft_keeps_everybody_named_though_sending_takes_100_at_most()
    {
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var many = Enumerable.Range(1, 150).Select(number => $"person{number}@elsewhere.test").ToArray();
        var draft = await (await client.PostAsJsonAsync("/api/mail/drafts", new { account = id, to = many, subject = "Everybody" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var again = await client.GetFromJsonAsync<JsonElement>($"/api/mail/drafts/{draft.GetProperty("id").GetString()}");
        Assert.Equal(many, again.GetProperty("to").EnumerateArray().Select(person => person.GetString()));

        // Sending it says why it can't go, rather than going to the first 100.
        var sent = await client.PostAsJsonAsync("/api/mail/send", new { account = id, to = many, text = "Hello", draft = draft.GetProperty("id").GetString() });
        Assert.Equal(HttpStatusCode.BadRequest, sent.StatusCode);
        Assert.Contains("more than 100 people", (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
    }

    [Fact]
    public void A_draft_answering_a_message_with_no_Message_ID_finds_it_by_where_its_kept()
    {
        const string account = "0123456789abcdef0123456789abcdef";
        var store = new MailStore(Directory.CreateDirectory(Path.Combine(_temporary, "Person")).FullName);
        MessageDetails details(uint uid, string? messageId, string subject) => new(uid, messageId, null, null, null, subject,
            "Ada <ada@elsewhere.test>", "someone@example.test", Monday, Monday, 100, MessageFlags.None, null, null);
        long first;
        using (var index = store.OpenIndex())
        {
            index.SetFolders(account, [("INBOX", MailRoles.Inbox)]);
            first = index.Record(account, "INBOX", 1, details(1, null, "No Message-ID"));
        }
        var draft = store.SaveDraft(null, new MailDraftWrite(Account: account, Text: "Yes!", InReplyTo: first), Monday);
        Assert.Null(draft.Answers);
        Assert.NotNull(draft.Source);

        // Rebuilt, and its old number given to another message.
        long again;
        using (var index = store.OpenIndex())
        {
            index.Forget(account);
            index.SetFolders(account, [("INBOX", MailRoles.Inbox)]);
            Assert.Equal(first, index.Record(account, "INBOX", 1, details(2, "other@elsewhere.test", "Other")));
            again = index.Record(account, "INBOX", 1, details(1, null, "No Message-ID"));
        }
        Assert.Equal(again, store.Draft(draft.Id).InReplyTo);
        Assert.False(store.Draft(draft.Id).Lost);
        // Saved with the number it had, which now names the other message: still the one it's for.
        Assert.Equal(again, store.SaveDraft(draft.Id, new MailDraftWrite(Account: account, Text: "Yes, noon.", InReplyTo: first), Monday).InReplyTo);

        using (var index = store.OpenIndex()) index.Forget(account);
        Assert.True(store.Draft(draft.Id).Lost);
        // Saving while it can't be found says so, the same as opening it, and keeps where it was.
        var keptWhileGone = store.SaveDraft(draft.Id, new MailDraftWrite(Account: account, Text: "Yes, still."), Monday);
        Assert.True(keptWhileGone.Lost);
        Assert.Null(keptWhileGone.InReplyTo);
        Assert.NotNull(keptWhileGone.Source);
    }

    [Fact]
    public void A_draft_finds_what_it_answers_again_once_the_index_numbers_it_afresh()
    {
        const string account = "0123456789abcdef0123456789abcdef";
        var store = new MailStore(Directory.CreateDirectory(Path.Combine(_temporary, "Person")).FullName);
        MessageDetails details(uint uid, string messageId, string subject) => new(uid, messageId, null, null, null, subject,
            "Ada <ada@elsewhere.test>", "someone@example.test", Monday, Monday, 100, MessageFlags.None, null, null);
        long first;
        using (var index = store.OpenIndex())
        {
            index.SetFolders(account, [("INBOX", MailRoles.Inbox)]);
            first = index.Record(account, "INBOX", 1, details(1, "plans@elsewhere.test", "Plans"));
        }
        var draft = store.SaveDraft(null, new MailDraftWrite(Account: account, Text: "Yes!", InReplyTo: first), Monday);
        Assert.Equal("reply", draft.Kind);
        Assert.Equal("plans@elsewhere.test", draft.Answers);

        // Rebuilt: the same message, numbered afresh.
        long again;
        using (var index = store.OpenIndex())
        {
            index.Forget(account);
            index.SetFolders(account, [("INBOX", MailRoles.Inbox)]);
            // Read back in another order, as a rebuild from the files may.
            index.Record(account, "INBOX", 1, details(2, "other@elsewhere.test", "Other"));
            again = index.Record(account, "INBOX", 1, details(1, "plans@elsewhere.test", "Plans"));
        }
        Assert.NotEqual(first, again);
        var found = store.Draft(draft.Id);
        Assert.Equal(again, found.InReplyTo);
        Assert.False(found.Lost);

        // Saved again with the number it had, which the rebuild may have given to the other message.
        var saved = store.SaveDraft(draft.Id, new MailDraftWrite(Account: account, Text: "Yes, noon.", InReplyTo: first), Monday);
        Assert.Equal(again, saved.InReplyTo);
        Assert.Equal("plans@elsewhere.test", saved.Answers);
        // And when the sheet was told not to trust the number, and leaves it out.
        var kept = store.SaveDraft(draft.Id, new MailDraftWrite(Account: account, Kind: "reply", Text: "Yes, noon."), Monday);
        Assert.Equal(again, kept.InReplyTo);
        Assert.Equal("plans@elsewhere.test", kept.Answers);

        // Gone altogether: said, not guessed, and a later save still keeps the words and which message it was.
        using (var index = store.OpenIndex()) index.Forget(account);
        Assert.True(store.Draft(draft.Id).Lost);
        var still = store.SaveDraft(draft.Id, new MailDraftWrite(Account: account, Kind: "reply", Text: "Still here."), Monday);
        Assert.Equal("Still here.", still.Text);
        Assert.Equal("plans@elsewhere.test", still.Answers);
        Assert.True(still.Lost);

        Assert.True(store.Draft(draft.Id).Lost);

        // A new draft passing on a message that isn't here now keeps its words and the Message-ID, is said to be lost
        // when it's opened, so it can't go without what it passes on, and is found again once the message is back.
        var passing = store.SaveDraft(null,
            new MailDraftWrite(Account: account, Kind: "forward", Text: "See below.", Answers: "plans@elsewhere.test"), Monday);
        Assert.Null(passing.Forward);
        Assert.True(passing.Lost);
        var opened = store.Draft(passing.Id);
        Assert.True(opened.Lost);
        Assert.Null(opened.Forward);
        long back;
        using (var index = store.OpenIndex())
        {
            index.SetFolders(account, [("INBOX", MailRoles.Inbox)]);
            back = index.Record(account, "INBOX", 1, details(1, "plans@elsewhere.test", "Plans"));
        }
        var returned = store.Draft(passing.Id);
        Assert.False(returned.Lost);
        Assert.Equal(back, returned.Forward);
        Assert.Null(returned.InReplyTo);
        // And the reply kept earlier is found again with it.
        Assert.False(store.Draft(draft.Id).Lost);
    }

    [Fact]
    public void Sending_follows_the_draft_when_its_number_was_given_to_another_message()
    {
        const string account = "0123456789abcdef0123456789abcdef";
        var store = new MailStore(Directory.CreateDirectory(Path.Combine(_temporary, "Sending")).FullName);
        MessageDetails details(uint uid, string? messageId, string subject) => new(uid, messageId, null, null, null, subject,
            "Ada <ada@elsewhere.test>", "someone@example.test", Monday, Monday, 100, MessageFlags.None, null, null);
        long first;
        using (var index = store.OpenIndex())
        {
            index.SetFolders(account, [("INBOX", MailRoles.Inbox)]);
            first = index.Record(account, "INBOX", 1, details(1, null, "No Message-ID"));
        }
        var draft = store.SaveDraft(null, new MailDraftWrite(Account: account, Kind: "forward", Text: "See below.", Forward: first), Monday);

        long again;
        using (var index = store.OpenIndex())
        {
            index.Forget(account);
            index.SetFolders(account, [("INBOX", MailRoles.Inbox)]);
            Assert.Equal(first, index.Record(account, "INBOX", 1, details(2, "other@elsewhere.test", "Other")));
            again = index.Record(account, "INBOX", 1, details(1, null, "No Message-ID"));
        }

        var sending = new MailDraft(Account: account, To: ["bo@elsewhere.test"], Text: "See below.", Forward: first, Draft: draft.Id);
        var corrected = store.ForSend(sending);
        Assert.Equal(again, corrected.Forward);
        Assert.Null(corrected.InReplyTo);
        // The number still names it, so what was asked stands.
        Assert.Equal(again, store.ForSend(sending with { Forward = again }).Forward);
        // Left without a number, it goes as a message of its own.
        var own = store.ForSend(sending with { Forward = null });
        Assert.Null(own.Forward);
        Assert.Null(own.InReplyTo);

        using (var index = store.OpenIndex()) index.Forget(account);
        var gone = Assert.Throws<LibraryException>(() => store.ForSend(sending));
        Assert.Equal("not_found", gone.Code);
    }
}
