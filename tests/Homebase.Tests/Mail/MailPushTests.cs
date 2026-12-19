using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Mail;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests.Mail;

/// <summary>
/// New-mail notifications (docs/mail.md, Notifications): a phone registered with its session is told, through the
/// relay, of mail that comes into the inbox once the copy is made, with nothing but its push address; and of nothing
/// else. Mail coming together is one notification, a phone Apple says is gone is forgotten, and signing out, or
/// turning notifications off, stops them.
/// </summary>
public sealed class MailPushTests : IAsyncDisposable
{
    private static readonly string Phone = new('a', 64);
    private static readonly string OtherPhone = new('b', 64);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly string _host;
    private readonly TestMailServer _server = new();
    private readonly Relay _relay = new();

    public MailPushTests() =>
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>The relay at uncloud.life, as the host sees it: keeping what it's sent, and answering as told.</summary>
    private sealed class Relay : HttpMessageHandler
    {
        private readonly Lock _lock = new();
        private readonly List<(Uri Address, JsonElement Body)> _told = [];

        public HttpStatusCode Answer { get; set; } = HttpStatusCode.OK;

        public IReadOnlyList<(Uri Address, JsonElement Body)> Told
        {
            get { lock (_lock) return _told.ToList(); }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
            lock (_lock) _told.Add((request.RequestUri!, body));
            return new HttpResponseMessage(Answer) { Content = new StringContent("{}") };
        }
    }

    /// <summary>Asking only every half a minute, so anything seen sooner was pushed; and no gap between notifications.</summary>
    private TestHost CreateApp(TimeSpan? gap = null) => new(Path.Combine(_temporary, "Config"), mailPush: _relay,
        mail: new MailOptions
        {
            PinnedCertificates = [_server.Fingerprint],
            AskEvery = TimeSpan.FromSeconds(30),
            RetryAfter = TimeSpan.FromMilliseconds(200),
            Timeout = TimeSpan.FromSeconds(10),
            PushGap = gap ?? TimeSpan.Zero,
        });

    /// <summary>Signs up, registers this phone first if there is one, and connects the test server's account.</summary>
    private async Task<(HttpClient Client, string Id)> ConnectAsync(TestHost app, string? phone = null)
    {
        var client = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(client, _host);
        if (phone is not null) await RegisterAsync(client, phone);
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

    private static async Task RegisterAsync(HttpClient client, string phone, bool sandbox = false) =>
        (await client.PutAsJsonAsync("/api/mail/device", new { token = phone, sandbox })).EnsureSuccessStatusCode();

    /// <summary>Makes sure a whole pass has started and finished since now, whatever was already under way.</summary>
    private static async Task LookAsync(TestHost app, string id)
    {
        var engine = app.Services.GetRequiredService<MailEngine>();
        var passes = engine.Status(id)!.Passes;
        engine.Poke(id);
        await MailCopyTests.PassesAsync(app, id, passes + 1);
        engine.Poke(id);
        await MailCopyTests.PassesAsync(app, id, passes + 2);
    }

    /// <summary>Whether the host still has this phone to tell of new mail.</summary>
    private static bool Remembers(TestHost app, string phone)
    {
        using var connection = app.Services.GetRequiredService<ControlDatabase>().Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM mail_devices WHERE token = $token";
        command.Parameters.AddWithValue("$token", phone);
        return (long)command.ExecuteScalar()! > 0;
    }

    private static Task Until(Func<bool> condition, string otherwise) => MailCopyTests.Until(condition, () => otherwise);

    private static MimeKit.MimeMessage Letter(string subject, DateTimeOffset? date = null, string from = "Friend <friend@elsewhere.test>") =>
        TestMailServer.Message(subject, date ?? DateTimeOffset.UtcNow, from: from);

    [Fact]
    public async Task The_phone_is_told_of_mail_that_comes_and_given_nothing_but_its_own_address()
    {
        _server.Deliver("INBOX", Letter("Already here"));
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app);
        await RegisterAsync(client, Phone.ToUpperInvariant());
        await LookAsync(app, id);
        // What the first copy finds was there already.
        Assert.Empty(_relay.Told);

        _server.Deliver("INBOX", Letter("Lunch on Friday?"));

        await Until(() => _relay.Told.Count == 1, "The phone wasn't told of new mail.");
        var (address, body) = Assert.Single(_relay.Told);
        Assert.Equal("https://push.test/api/mail-push", address.ToString());
        Assert.Equal(["sandbox", "token"], body.EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.Equal(Phone, body.GetProperty("token").GetString());
        Assert.False(body.GetProperty("sandbox").GetBoolean());
    }

    [Fact]
    public async Task Mail_that_isnt_new_mail_in_the_inbox_tells_nobody()
    {
        _server.AddFolder("Junk", "\\Junk");
        _server.AddFolder("Receipts");
        _server.Deliver("INBOX", Letter("Already here"));
        await using var app = CreateApp();
        var (_, id) = await ConnectAsync(app, Phone);

        _server.Deliver("Junk", Letter("Win a prize"));
        // Filed by a rule at the provider.
        _server.Deliver("Receipts", Letter("Your order"));
        _server.Deliver("INBOX", Letter("Read on the web already"), flags: ["\\Seen"]);
        _server.Deliver("INBOX", Letter("A note to myself", from: $"Me <{_server.Address}>"));
        // Moved into the inbox from somewhere the copy doesn't follow.
        _server.Deliver("INBOX", Letter("From last week", DateTimeOffset.UtcNow.AddDays(-7)));
        await LookAsync(app, id);
        Assert.Empty(_relay.Told);

        _server.Deliver("INBOX", Letter("Actually new"));
        await Until(() => _relay.Told.Count == 1, "New mail after the rest wasn't told of.");
    }

    [Fact]
    public async Task The_first_mail_into_an_inbox_that_was_empty_is_new_mail()
    {
        await using var app = CreateApp();
        var (_, id) = await ConnectAsync(app, Phone);
        await LookAsync(app, id);

        _server.Deliver("INBOX", Letter("The very first"));

        await Until(() => _relay.Told.Count == 1, "The first mail into an empty inbox wasn't told of.");
    }

    [Fact]
    public async Task On_Gmail_new_mail_is_what_comes_with_the_inbox_label()
    {
        _server.Gmail = true;
        _server.AddFolder("[Gmail]/All Mail", "\\All");
        _server.AddFolder("[Gmail]/Spam", "\\Junk");
        _server.Deliver("[Gmail]/All Mail", Letter("Already here"), gmailId: 101, labels: ["\\Inbox"]);
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app, Phone);
        async Task<int> BadgeAsync() => (await client.GetFromJsonAsync<JsonElement>("/api/badge")).GetProperty("mail").GetInt32();
        Assert.Equal(0, await BadgeAsync());

        // Skipped the inbox by a filter, and sent by the person.
        var newsletter = _server.Deliver("[Gmail]/All Mail", Letter("Newsletter"), gmailId: 102, labels: ["Newsletters"]);
        _server.Deliver("[Gmail]/All Mail", Letter("Sent by me", from: $"Me <{_server.Address}>"), gmailId: 103, labels: ["\\Sent"]);
        _server.Deliver("[Gmail]/Spam", Letter("Win a prize"), gmailId: 104);
        await LookAsync(app, id);
        Assert.Empty(_relay.Told);
        _server.SetLabels("[Gmail]/All Mail", newsletter, "\\Inbox", "Newsletters");
        await LookAsync(app, id);
        Assert.Empty(_relay.Told);
        Assert.Equal(0, await BadgeAsync());

        _server.Deliver("[Gmail]/All Mail", Letter("Dinner on Sunday"), gmailId: 105, labels: ["\\Inbox", "Family"]);
        await Until(() => _relay.Told.Count == 1, "Gmail's new inbox mail wasn't told of.");
        Assert.Equal(1, await BadgeAsync());
    }

    [Fact]
    public async Task Mail_held_in_all_mail_as_well_as_the_inbox_is_still_told_of()
    {
        // Listed ahead of the inbox, so the copy records it there first and finds it again in the inbox.
        _server.AddFolder("All Mail", "\\All", first: true);
        var already = Letter("Already here");
        _server.Deliver(already, "All Mail", "INBOX");
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app, Phone);
        async Task<int> BadgeAsync() => (await client.GetFromJsonAsync<JsonElement>("/api/badge")).GetProperty("mail").GetInt32();
        Assert.Equal(0, await BadgeAsync());
        await LookAsync(app, id);
        Assert.Empty(_relay.Told);

        var letter = Letter("Hello from both");
        _server.Deliver(letter, "All Mail", "INBOX");

        await Until(() => _relay.Told.Count == 1, "Mail held in All Mail as well as the inbox wasn't told of.");
        await LookAsync(app, id);
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        Assert.Single(_relay.Told);
        Assert.Equal(1, await BadgeAsync());
    }

    [Fact]
    public async Task Mail_coming_close_together_is_one_notification()
    {
        _server.Deliver("INBOX", Letter("Already here"));
        await using var app = CreateApp(gap: TimeSpan.FromSeconds(6));
        await ConnectAsync(app, Phone);

        _server.Deliver("INBOX", Letter("One"));
        await Until(() => _relay.Told.Count == 1, "The first wasn't told of at once.");
        _server.Deliver("INBOX", Letter("Two"));
        _server.Deliver("INBOX", Letter("Three"));
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Single(_relay.Told);

        // Once the gap has gone by, the two together.
        await Until(() => _relay.Told.Count == 2, "What came in the gap wasn't told of after it.");
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Equal(2, _relay.Told.Count);
    }

    [Fact]
    public async Task A_phone_Apple_says_is_gone_is_told_no_more()
    {
        _server.Deliver("INBOX", Letter("Already here"));
        _relay.Answer = HttpStatusCode.Gone;
        await using var app = CreateApp();
        var (_, id) = await ConnectAsync(app, Phone);

        _server.Deliver("INBOX", Letter("One"));
        await Until(() => _relay.Told.Count == 1, "The phone wasn't tried.");
        // The relay has it before its answer is back, and the phone is forgotten only then: mail coming in between
        // could still be told of to it.
        await Until(() => !Remembers(app, Phone), "The phone Apple says is gone wasn't forgotten.");
        _server.Deliver("INBOX", Letter("Two"));
        await LookAsync(app, id);
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.Single(_relay.Told);
    }

    [Fact]
    public async Task Signing_out_or_turning_notifications_off_stops_them()
    {
        _server.Deliver("INBOX", Letter("Already here"));
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app, Phone);
        var other = await app.SignInAsync("owner");
        await RegisterAsync(other, OtherPhone, sandbox: true);

        // Off on the first phone; the second signed out.
        var off = await client.DeleteAsync("/api/mail/device");
        off.EnsureSuccessStatusCode();
        Assert.True((await off.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("removed").GetBoolean());
        (await other.DeleteAsync("/api/session")).EnsureSuccessStatusCode();

        _server.Deliver("INBOX", Letter("Nobody to tell"));
        await LookAsync(app, id);
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.Empty(_relay.Told);
    }

    [Fact]
    public async Task A_phone_signed_in_again_is_told_once_and_for_the_sign_in_it_has_now()
    {
        _server.Deliver("INBOX", Letter("Already here"));
        await using var app = CreateApp();
        var (_, id) = await ConnectAsync(app, Phone);
        // The same phone, signed in again without signing out, as after the app was put back from a backup.
        var again = await app.SignInAsync("owner");
        await RegisterAsync(again, Phone, sandbox: true);

        _server.Deliver("INBOX", Letter("Once"));
        await Until(() => _relay.Told.Count == 1, "The phone wasn't told.");
        await LookAsync(app, id);
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        var (_, body) = Assert.Single(_relay.Told);
        Assert.True(body.GetProperty("sandbox").GetBoolean());
    }

    [Fact]
    public async Task The_number_on_the_icon_is_of_new_mail_that_has_not_been_read_nor_looked_at()
    {
        _server.Deliver("INBOX", Letter("There already"));
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app, Phone);
        async Task<int> BadgeAsync() => (await client.GetFromJsonAsync<JsonElement>("/api/badge")).GetProperty("mail").GetInt32();
        Assert.Equal(0, await BadgeAsync());

        _server.Deliver("INBOX", Letter("One"));
        // One that reached the provider before they looked, and the host only now, is as new to them.
        _server.Deliver("INBOX", Letter("Two", DateTimeOffset.UtcNow.AddMinutes(-20)));
        _server.Deliver("INBOX", Letter("Moved back in", DateTimeOffset.UtcNow.AddDays(-3)));
        _server.Deliver("INBOX", Letter("To myself", from: $"Me <{_server.Address}>"));
        await LookAsync(app, id);
        Assert.Equal(2, await BadgeAsync());

        (await client.PostAsJsonAsync("/api/badge/looked", new { section = "mail" })).EnsureSuccessStatusCode();
        Assert.Equal(0, await BadgeAsync());
    }

    [Fact]
    public async Task Mail_not_told_of_as_new_stays_out_of_the_badge_when_moved_or_marked_unread()
    {
        _server.AddFolder("Receipts");
        await using var app = CreateApp();
        var (client, id) = await ConnectAsync(app, Phone);
        async Task<int> BadgeAsync() => (await client.GetFromJsonAsync<JsonElement>("/api/badge")).GetProperty("mail").GetInt32();
        Assert.Equal(0, await BadgeAsync());

        var filed = _server.Deliver("Receipts", Letter("Your order"));
        var read = _server.Deliver("INBOX", Letter("Already read"), flags: ["\\Seen"]);
        await LookAsync(app, id);
        Assert.Equal(0, await BadgeAsync());

        _server.Move("Receipts", filed, "INBOX");
        _server.SetFlags("INBOX", read);
        await LookAsync(app, id);
        Assert.Equal(0, await BadgeAsync());
        Assert.Empty(_relay.Told);

        _server.Deliver("INBOX", Letter("New mail"));
        await LookAsync(app, id);
        Assert.Equal(1, await BadgeAsync());
    }

    [Fact]
    public async Task Only_a_push_address_is_taken()
    {
        await using var app = CreateApp();
        var client = await app.SignUpAsync(mail: true);
        foreach (var token in new[] { "", "nonsense", new string('a', 63), new string('g', 64), new string('a', 201) })
        {
            var response = await client.PutAsJsonAsync("/api/mail/device", new { token });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        // Like the rest of mail, only for somebody it's on for.
        var without = await app.AddUserAsync(client, "guest");
        Assert.False((await without.PutAsJsonAsync("/api/mail/device", new { token = Phone })).IsSuccessStatusCode);
    }
}
