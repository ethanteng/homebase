using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Mail;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using MailStore = Homebase.Core.Mail.MailStore;

namespace Homebase.Tests.Mail;

/// <summary>
/// Other addresses an account may send as (docs/mail.md, Sending as an alias): kept per account, and each checked by
/// sending the account a message from it, which is read for its From and then deleted for good, there and here.
/// </summary>
public sealed class MailAliasesTests : IAsyncDisposable
{
    private const string Alias = "hello@alias.test";

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();

    public MailAliasesTests() =>
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private TestHost CreateApp(TimeSpan? wait = null) => new(Path.Combine(_temporary, "Config"), mail: new MailOptions
    {
        PinnedCertificates = [_server.Fingerprint],
        AskEvery = TimeSpan.FromSeconds(30),
        RetryAfter = TimeSpan.FromMilliseconds(200),
        Timeout = TimeSpan.FromSeconds(10),
        SentSettle = TimeSpan.FromMilliseconds(300),
        AliasCheckWait = wait ?? TimeSpan.FromSeconds(20),
        AliasCheckEvery = TimeSpan.FromMilliseconds(100),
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

    private static async Task<JsonElement[]> AliasesAsync(HttpClient client, string id) =>
        [.. (await client.GetFromJsonAsync<JsonElement[]>("/api/mail/accounts"))!
            .Single(account => account.GetProperty("id").GetString() == id).GetProperty("aliases").EnumerateArray()];

    /// <summary>The alias once its check has finished, whatever it found.</summary>
    private static async Task<JsonElement> CheckedAsync(HttpClient client, string id, string address = Alias)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var alias = (await AliasesAsync(client, id)).Single(each => each.GetProperty("address").GetString() == address);
            if (alias.GetProperty("state").GetString() != MailAliasStates.Checking) return alias;
            if (DateTime.UtcNow > giveUp) Assert.Fail("The check didn't finish.");
            await Task.Delay(50);
        }
    }

    private static async Task<HttpResponseMessage> AddAsync(HttpClient client, string id, string address, string? name = null) =>
        await client.PostAsJsonAsync($"/api/mail/accounts/{id}/aliases", new { address, name });

    private static async Task LookAsync(TestHost app, string id)
    {
        var engine = app.Services.GetRequiredService<MailEngine>();
        var passes = engine.Status(id)!.Passes;
        engine.Poke(id);
        await MailCopyTests.PassesAsync(app, id, passes + 1);
        engine.Poke(id);
        await MailCopyTests.PassesAsync(app, id, passes + 2);
    }

    private static int Kept(string root, string id)
    {
        using var index = new MailStore(root).OpenIndex();
        return (int)index.Counts(id).Messages;
    }

    private static MimeMessage Parse(byte[] raw) => MimeMessage.Load(new MemoryStream(raw));

    private static async Task Until(Func<bool> condition, string otherwise)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > giveUp) Assert.Fail(otherwise);
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task An_alias_the_provider_sends_as_works_and_its_check_leaves_nothing_behind()
    {
        _server.AddFolder("Sent", "\\Sent");
        _server.AddFolder("Junk", "\\Junk");
        _server.FilesSent = true;
        _server.DeliversToSelf = true;
        _server.SendsAs = [Alias];
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);

        var added = await AddAsync(client, id, Alias, "Hello desk");
        added.EnsureSuccessStatusCode();
        Assert.Equal(MailAliasStates.Checking, (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString());
        var alias = await CheckedAsync(client, id);
        Assert.Equal(MailAliasStates.Works, alias.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, alias.GetProperty("detail").ValueKind);
        Assert.Equal("Hello desk", alias.GetProperty("name").GetString());
        Assert.NotEqual(JsonValueKind.Null, alias.GetProperty("checkedAt").ValueKind);

        // Sent as a message from the alias will be: from it, under its name, to the account itself; the envelope's
        // sender the account's own address.
        var sent = Parse(Assert.Single(_server.Sent));
        Assert.Equal(Alias, sent.From.Mailboxes.Single().Address);
        Assert.Equal("Hello desk", sent.From.Mailboxes.Single().Name);
        Assert.Equal([_server.Address], sent.To.Mailboxes.Select(mailbox => mailbox.Address));
        Assert.Equal(_server.Address, Assert.Single(_server.SentFrom));
        Assert.Equal("auto-generated", sent.Headers["Auto-Submitted"]);

        // Deleted where it arrived and where the provider kept what it sent, and never kept here, even after a look.
        Assert.Empty(_server.Uids("INBOX"));
        Assert.Empty(_server.Uids("Sent"));
        await LookAsync(app, id);
        Assert.Equal(0, Kept(root, id));
    }

    [Fact]
    public async Task An_alias_the_provider_refuses_is_said_to_be_refused_in_its_words()
    {
        _server.DeliversToSelf = true;
        _server.SendsAs = [];
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);

        (await AddAsync(client, id, Alias)).EnsureSuccessStatusCode();
        var alias = await CheckedAsync(client, id);
        Assert.Equal(MailAliasStates.Refused, alias.GetProperty("state").GetString());
        Assert.Contains("Not authorised to send from this header address", alias.GetProperty("detail").GetString());
        Assert.Empty(_server.Sent);
        Assert.Empty(_server.Uids("INBOX"));
    }

    [Fact]
    public async Task Gmail_sending_from_the_accounts_own_address_instead_is_said_and_both_copies_go()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Spam", "\\Junk");
        _server.AddFolder("[Gmail]/Trash", "\\Trash");
        _server.FilesSent = true;
        _server.DeliversToSelf = true;
        _server.SendsAs = [];
        _server.RewritesFrom = true;
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);

        (await AddAsync(client, id, Alias)).EnsureSuccessStatusCode();
        var alias = await CheckedAsync(client, id);
        Assert.Equal(MailAliasStates.Rewritten, alias.GetProperty("state").GetString());
        var detail = alias.GetProperty("detail").GetString()!;
        Assert.Contains($"Gmail sent it from {_server.Address} instead", detail);
        Assert.Contains("Send mail as", detail);

        // Moved to Gmail's Trash and deleted there, as Gmail has a message deleted for good.
        Assert.Empty(_server.Uids("[Gmail]/All Mail"));
        Assert.Empty(_server.Uids("[Gmail]/Trash"));
        await LookAsync(app, id);
        Assert.Equal(0, Kept(root, id));
    }

    [Fact]
    public async Task An_alias_whose_message_never_arrives_is_left_unchecked_and_can_be_checked_again()
    {
        await using var app = CreateApp(wait: TimeSpan.FromMilliseconds(500));
        var (client, id, _) = await ConnectAsync(app);

        (await AddAsync(client, id, Alias)).EnsureSuccessStatusCode();
        var alias = await CheckedAsync(client, id);
        Assert.Equal(MailAliasStates.Unchecked, alias.GetProperty("state").GetString());
        Assert.Contains("hadn’t arrived", alias.GetProperty("detail").GetString());

        _server.DeliversToSelf = true;
        var again = await client.PostAsync($"/api/mail/accounts/{id}/aliases/{Uri.EscapeDataString(Alias)}/check", null);
        again.EnsureSuccessStatusCode();
        Assert.Equal(MailAliasStates.Works, (await CheckedAsync(client, id)).GetProperty("state").GetString());
        Assert.Equal(2, _server.Sent.Count);
        Assert.Empty(_server.Uids("INBOX"));
    }

    /// <summary>An alias the check found works, without sending a check.</summary>
    private static MailAccountStore Working(TestHost app, string root, string id, string address = Alias, string? name = null)
    {
        var store = app.Services.GetRequiredService<MailAccountStore>();
        // A person's folder is named by their id.
        var account = store.Find(Path.GetFileName(root), id)!;
        store.AddAlias(account, address, name, DateTimeOffset.UtcNow);
        store.SetAlias(id, address, MailAliasStates.Works, null, DateTimeOffset.UtcNow);
        return store;
    }

    private static async Task<(HttpStatusCode Status, string Detail)> SendAsync(HttpClient client, object draft)
    {
        var response = await client.PostAsJsonAsync("/api/mail/send", draft);
        var detail = response.IsSuccessStatusCode ? "" : (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!;
        return (response.StatusCode, detail);
    }

    [Fact]
    public async Task A_message_goes_from_an_alias_that_works_and_from_no_other()
    {
        _server.AddFolder("Sent", "\\Sent");
        _server.SendsAs = [Alias];
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        var store = Working(app, root, id, name: "Hello desk");

        var sent = await SendAsync(client, new { account = id, from = "HELLO@alias.test", to = new[] { "ada@elsewhere.test" }, subject = "From the desk", text = "Hi" });
        Assert.Equal(HttpStatusCode.OK, sent.Status);
        var message = Parse(Assert.Single(_server.Sent));
        Assert.Equal(Alias, message.From.Mailboxes.Single().Address);
        Assert.Equal("Hello desk", message.From.Mailboxes.Single().Name);
        // The envelope's sender is the account's own, as the provider expects; the copy filed in Sent is the alias's.
        Assert.Equal(_server.Address, Assert.Single(_server.SentFrom));
        await Until(() => _server.Uids("Sent").Count == 1, "It wasn't filed in Sent.");
        Assert.Equal(Alias, Parse(_server.Raw("Sent", _server.Uids("Sent")[0])).From.Mailboxes.Single().Address);

        // The account's own address named outright is the account's own; an address it doesn't send as, or one not
        // seen to work, isn't sent from.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, new { account = id, from = _server.Address, to = new[] { "ada@elsewhere.test" }, text = "Own" })).Status);
        Assert.Equal(_server.Address, Parse(_server.Sent.Last()).From.Mailboxes.Single().Address);
        var stranger = await SendAsync(client, new { account = id, from = "someone@else.test", to = new[] { "ada@elsewhere.test" }, text = "No" });
        Assert.Equal(HttpStatusCode.BadRequest, stranger.Status);
        Assert.Contains("doesn’t send as someone@else.test", stranger.Detail);
        foreach (var (state, words) in new[]
                 {
                     (MailAliasStates.Unchecked, "hasn’t been confirmed to work"),
                     (MailAliasStates.Refused, "won’t send as"),
                     (MailAliasStates.Rewritten, "instead of hello@alias.test"),
                 })
        {
            store.SetAlias(id, Alias, state, null, DateTimeOffset.UtcNow);
            var refused = await SendAsync(client, new { account = id, from = Alias, to = new[] { "ada@elsewhere.test" }, text = "No" });
            Assert.Equal(HttpStatusCode.Conflict, refused.Status);
            Assert.Contains(words, refused.Detail);
        }
        Assert.Equal(2, _server.Sent.Count);
    }

    [Fact]
    public async Task An_alias_the_provider_starts_refusing_is_checked_again_and_found_refused()
    {
        _server.SendsAs = [Alias];
        _server.DeliversToSelf = true;
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        var store = Working(app, root, id);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, new { account = id, from = Alias, to = new[] { "ada@elsewhere.test" }, text = "One" })).Status);

        // Taken away at the provider, which refuses rather than rewrites: said, and a check of its own confirms it.
        _server.SendsAs = [];
        var refused = await SendAsync(client, new { account = id, from = Alias, to = new[] { "ada@elsewhere.test" }, text = "Two" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
        Assert.Contains("Not authorised to send from this header address", refused.Detail);
        var alias = (await CheckedAsync(client, id)).GetProperty("state").GetString();
        Assert.Equal(MailAliasStates.Refused, alias);
        Assert.Contains("Not authorised to send from this header address", store.Alias(id, Alias)!.Detail);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, new { account = id, from = Alias, to = new[] { "ada@elsewhere.test" }, text = "Three" })).Status);

        // Refused for somebody it's to, the alias isn't to blame.
        store.SetAlias(id, Alias, MailAliasStates.Works, null, DateTimeOffset.UtcNow);
        _server.SendsAs = [Alias];
        _server.RefuseRecipient = "nobody@elsewhere.test";
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, new { account = id, from = Alias, to = new[] { "nobody@elsewhere.test" }, text = "Four" })).Status);
        Assert.Equal(MailAliasStates.Works, store.Alias(id, Alias)!.State);
    }

    [Fact]
    public async Task A_message_refused_for_what_it_says_leaves_its_alias_working()
    {
        _server.SendsAs = [Alias];
        _server.DeliversToSelf = true;
        _server.RefuseMessagesWith = "a sure thing";
        _server.DeferMessagesWith = "later please";
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        var store = Working(app, root, id);

        // Refused for what it says: the alias is checked again with a message of its own, which goes, so it still works.
        var refused = await SendAsync(client, new { account = id, from = Alias, to = new[] { "ada@elsewhere.test" }, text = "It's a sure thing" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
        Assert.Contains("rejected as spam", refused.Detail);
        Assert.Equal(MailAliasStates.Works, (await CheckedAsync(client, id)).GetProperty("state").GetString());

        // Only asked to try later: said so, and the alias isn't touched.
        var deferred = await SendAsync(client, new { account = id, from = Alias, to = new[] { "ada@elsewhere.test" }, text = "later please" });
        Assert.Equal(HttpStatusCode.BadRequest, deferred.Status);
        Assert.Contains("couldn’t send it just now", deferred.Detail);
        Assert.Equal(MailAliasStates.Works, store.Alias(id, Alias)!.State);
        Assert.Single(_server.Sent);
    }

    [Fact]
    public async Task An_alias_Gmail_stops_sending_as_is_noticed_from_its_own_copy_of_what_was_sent()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Sent Mail", "\\Sent");
        _server.FilesSent = true;
        await using var app = CreateApp();
        var (client, id, root) = await ConnectAsync(app);
        var store = Working(app, root, id);

        // While Gmail sends as it, nothing changes once the copy has what was sent.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, new { account = id, from = Alias, to = new[] { "ada@elsewhere.test" }, subject = "One", text = "Hi" })).Status);
        await LookAsync(app, id);
        Assert.Equal(MailAliasStates.Works, store.Alias(id, Alias)!.State);

        // Its Send mail as taken away, Gmail sends from the account's own address without a word; the copy sees it.
        _server.SendsAs = [];
        _server.RewritesFrom = true;
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, new { account = id, from = Alias, to = new[] { "ada@elsewhere.test" }, subject = "Two", text = "Hi" })).Status);
        await LookAsync(app, id);
        var alias = store.Alias(id, Alias)!;
        Assert.Equal(MailAliasStates.Rewritten, alias.State);
        Assert.Contains($"Gmail sent a message from {_server.Address} instead", alias.Detail);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, new { account = id, from = Alias, to = new[] { "ada@elsewhere.test" }, text = "Three" })).Status);
    }

    [Fact]
    public async Task A_draft_keeps_the_address_its_from_and_a_message_says_who_it_was_delivered_to()
    {
        var arrived = TestMailServer.Message("For the desk", new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero),
            from: "Ada <ada@elsewhere.test>", messageId: "desk@elsewhere.test");
        arrived.Headers.Add("Delivered-To", Alias);
        arrived.Headers.Add("Delivered-To", _server.Address);
        _server.Deliver("INBOX", arrived);
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);

        var conversation = (await client.GetFromJsonAsync<JsonElement>("/api/mail/conversations")).GetProperty("conversations")[0];
        var message = (await client.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{conversation.GetProperty("id").GetInt64()}"))
            .GetProperty("messages")[0];
        Assert.Equal([Alias, _server.Address], message.GetProperty("deliveredTo").EnumerateArray().Select(each => each.GetString()));

        var kept = await (await client.PostAsJsonAsync("/api/mail/drafts", new { account = id, from = $" {Alias} ", subject = "Desk" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var again = await client.GetFromJsonAsync<JsonElement>($"/api/mail/drafts/{kept.GetProperty("id").GetString()}");
        Assert.Equal(Alias, again.GetProperty("from").GetString());
    }

    [Fact]
    public async Task A_message_whose_sender_cant_be_read_says_nothing_about_the_alias()
    {
        _server.DeliversToSelf = true;
        _server.StripsFrom = true;
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);

        (await AddAsync(client, id, Alias)).EnsureSuccessStatusCode();
        var alias = await CheckedAsync(client, id);
        Assert.Equal(MailAliasStates.Unchecked, alias.GetProperty("state").GetString());
        Assert.Contains("couldn’t be read", alias.GetProperty("detail").GetString());
        Assert.Empty(_server.Uids("INBOX"));
    }

    [Fact]
    public async Task An_alias_removed_and_added_again_mid_check_is_checked_afresh_and_keeps_its_own_news()
    {
        _server.DeliversToSelf = true;
        await using var app = CreateApp();
        var (client, id, _) = await ConnectAsync(app);
        var engine = app.Services.GetRequiredService<MailEngine>();

        // The first check's message is held on its way, so that check is still going when the alias goes and comes back.
        var first = _server.HoldNextSend();
        (await AddAsync(client, id, Alias)).EnsureSuccessStatusCode();
        await first.Holding.WaitAsync(TimeSpan.FromSeconds(30));
        (await client.DeleteAsync($"/api/mail/accounts/{id}/aliases/{Uri.EscapeDataString(Alias)}")).EnsureSuccessStatusCode();
        var second = _server.HoldNextSend();
        var again = await AddAsync(client, id, Alias);
        again.EnsureSuccessStatusCode();
        Assert.Equal(MailAliasStates.Checking, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString());
        await second.Holding.WaitAsync(TimeSpan.FromSeconds(30));

        // The first check's message is refused while the new check is still going: what it found isn't the new alias's.
        _server.SendsAs = [];
        first.LetGo();
        await Until(() => engine.ChecksRunning == 1, "The first check didn't finish.");
        Assert.Equal(MailAliasStates.Checking, (await AliasesAsync(client, id)).Single().GetProperty("state").GetString());

        // The new check's message goes, and arrives from the alias.
        _server.SendsAs = null;
        second.LetGo();
        var found = await CheckedAsync(client, id);
        Assert.True(found.GetProperty("state").GetString() == MailAliasStates.Works, found.ToString());
        Assert.Single(_server.Sent);
    }

    [Fact]
    public async Task Aliases_are_plain_addresses_of_ones_own_accounts_and_go_with_the_account()
    {
        await using var app = CreateApp(wait: TimeSpan.FromMilliseconds(200));
        var (client, id, root) = await ConnectAsync(app);

        async Task<(HttpStatusCode Status, string Detail)> Add(string address, string? name = null)
        {
            var response = await AddAsync(client, id, address, name);
            var detail = response.IsSuccessStatusCode ? "" : (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!;
            return (response.StatusCode, detail);
        }

        var own = await Add(_server.Address.ToUpperInvariant());
        Assert.Equal(HttpStatusCode.BadRequest, own.Status);
        Assert.Contains("own address", own.Detail);
        Assert.Equal(HttpStatusCode.BadRequest, (await Add("not an address")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Add("Hello <hello@alias.test>")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Add(Alias, new string('n', 101))).Status);
        Assert.Equal(HttpStatusCode.OK, (await Add(Alias)).Status);
        await CheckedAsync(client, id);
        Assert.Equal(HttpStatusCode.Conflict, (await Add("HELLO@alias.test")).Status);

        // Nobody else can see, add to, check or remove another person's.
        var bo = await app.AddUserAsync(client, "bo", mail: true);
        Assert.Equal(HttpStatusCode.NotFound, (await bo.PostAsJsonAsync($"/api/mail/accounts/{id}/aliases", new { address = "bo@alias.test" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bo.PostAsync($"/api/mail/accounts/{id}/aliases/{Alias}/check", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bo.DeleteAsync($"/api/mail/accounts/{id}/aliases/{Alias}")).StatusCode);
        Assert.Single(await AliasesAsync(client, id));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/mail/accounts/{id}/aliases/other@alias.test/check", null)).StatusCode);

        // One said to be checking with no check running, as after the host stopped partway, is unchecked.
        var store = app.Services.GetRequiredService<MailAccountStore>();
        store.SetAlias(id, Alias, MailAliasStates.Checking, null, DateTimeOffset.UtcNow);
        Assert.Equal(MailAliasStates.Unchecked, (await AliasesAsync(client, id)).Single().GetProperty("state").GetString());

        // At most twenty.
        // A person's folder is named by their id.
        var account = store.Find(Path.GetFileName(root), id)!;
        for (var number = 1; number < MailAccountStore.MostAliases; number++)
            store.AddAlias(account, $"desk{number}@alias.test", null, DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Add("one-more@alias.test")).Status);

        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync($"/api/mail/accounts/{id}/aliases/{Uri.EscapeDataString(Alias)}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/mail/accounts/{id}/aliases/{Alias}")).StatusCode);
        Assert.DoesNotContain(await AliasesAsync(client, id), alias => alias.GetProperty("address").GetString() == Alias);

        // Disconnected, the account's aliases go with it.
        (await client.DeleteAsync($"/api/mail/accounts/{id}")).EnsureSuccessStatusCode();
        Assert.Empty(store.Aliases(id));
    }
}
