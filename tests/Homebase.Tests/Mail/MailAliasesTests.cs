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
        await using var app = CreateApp(wait: TimeSpan.FromSeconds(1));
        var (client, id, _) = await ConnectAsync(app);

        // The first check's message never arrives, so it's still looking when the alias goes and comes back.
        (await AddAsync(client, id, Alias)).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/api/mail/accounts/{id}/aliases/{Uri.EscapeDataString(Alias)}")).EnsureSuccessStatusCode();
        _server.DeliversToSelf = true;
        var again = await AddAsync(client, id, Alias);
        again.EnsureSuccessStatusCode();
        Assert.Equal(MailAliasStates.Checking, (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString());
        Assert.Equal(MailAliasStates.Works, (await CheckedAsync(client, id)).GetProperty("state").GetString());

        // Once the first check has given up, what it found isn't written over the new alias's.
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        Assert.Equal(MailAliasStates.Works, (await AliasesAsync(client, id)).Single().GetProperty("state").GetString());
        Assert.Equal(2, _server.Sent.Count);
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
