using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Mail;
using Microsoft.Data.Sqlite;

namespace Homebase.Tests.Mail;

/// <summary>
/// Connecting a mail account: both servers are signed in to before anything is kept, a refusal is said in words
/// somebody can act on, the password is sealed for one person and one account, and nobody sees anybody else's.
/// Each test runs against its own small IMAP and SMTP server on loopback.
/// </summary>
public sealed class MailAccountTests : IAsyncDisposable
{
    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-mail-").FullName;
    private readonly TestMailServer _server = new();

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private string Config => Path.Combine(_temporary, "Config");

    private TestHost CreateApp(string? pinned = null) =>
        new(Config, settings: new Dictionary<string, string?> { ["Homebase:Mail:Certificates"] = pinned ?? _server.Fingerprint });

    /// <summary>The test server, as somebody would type it in for a service Uncloud doesn't know.</summary>
    private object Connection(string? password = null, string provider = "custom", string host = "127.0.0.1") => new
    {
        address = _server.Address,
        password = password ?? _server.Password,
        provider,
        imap = new { host, port = _server.ImapPort, security = "starttls" },
        smtp = new { host, port = _server.SmtpPort, security = "starttls" },
    };

    private static async Task<string> ProblemAsync(HttpResponseMessage response)
    {
        Assert.False(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        return problem.GetProperty("detail").GetString()!;
    }

    [Fact]
    public async Task Connecting_signs_in_to_both_servers_before_keeping_the_account()
    {
        await using var app = CreateApp();
        var client = await app.SignUpAsync(mail: true);

        var response = await client.PostAsJsonAsync("/api/mail/accounts", Connection());
        response.EnsureSuccessStatusCode();
        var connected = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(_server.Address, connected.GetProperty("account").GetProperty("address").GetString());
        Assert.Equal(1, _server.ImapSignIns);
        Assert.Equal(1, _server.SmtpSignIns);

        var accounts = await client.GetFromJsonAsync<JsonElement>("/api/mail/accounts");
        var account = Assert.Single(accounts.EnumerateArray());
        Assert.Equal(_server.Address, account.GetProperty("address").GetString());
        Assert.Equal(_server.ImapPort, account.GetProperty("imap").GetProperty("port").GetInt32());
        Assert.False(account.TryGetProperty("password", out _));

        // Connected twice is connected once.
        var again = await client.PostAsJsonAsync("/api/mail/accounts", Connection());
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("already connected", await ProblemAsync(again));
    }

    [Fact]
    public async Task The_password_is_kept_sealed_not_as_it_was_typed()
    {
        await using var app = CreateApp();
        var client = await app.SignUpAsync(mail: true);
        (await client.PostAsJsonAsync("/api/mail/accounts", Connection())).EnsureSuccessStatusCode();

        foreach (var file in Directory.EnumerateFiles(Config))
        {
            var bytes = await File.ReadAllBytesAsync(file);
            Assert.DoesNotContain(_server.Password, Encoding.UTF8.GetString(bytes));
        }
    }

    [Fact]
    public async Task A_wrong_password_keeps_nothing_and_says_so()
    {
        await using var app = CreateApp();
        var client = await app.SignUpAsync(mail: true);

        var response = await client.PostAsJsonAsync("/api/mail/accounts", Connection(password: "not it"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("didn't accept that address and password for reading mail", await ProblemAsync(response));
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray());
    }

    [Theory]
    // What Gmail says, word for word, to a Google password where an app password is wanted.
    [InlineData("[ALERT] Application-specific password required: https://support.google.com/accounts/answer/185833 (Failure)",
        "Gmail needs an app password here")]
    // And to an account with IMAP turned off.
    [InlineData("[ALERT] Your account is not enabled for IMAP use. Please visit your Gmail settings page and enable your account for IMAP access. (Failure)",
        "IMAP is turned off for this account")]
    // As a plan without IMAP might put it.
    [InlineData("IMAP access is not available on your current plan. Upgrade to use it.",
        "plan doesn't include IMAP")]
    public async Task A_refusal_for_a_reason_is_said_in_words(string refusal, string words)
    {
        _server.ImapRefusal = refusal;
        await using var app = CreateApp();
        var client = await app.SignUpAsync(mail: true);

        var response = await client.PostAsJsonAsync("/api/mail/accounts", Connection(provider: MailProviders.Gmail));

        var detail = await ProblemAsync(response);
        Assert.Contains(words, detail);
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray());
    }

    [Fact]
    public async Task Sending_refused_after_reading_was_accepted_keeps_nothing()
    {
        _server.SmtpRefusal = "Username and Password not accepted.";
        await using var app = CreateApp();
        var client = await app.SignUpAsync(mail: true);

        var response = await client.PostAsJsonAsync("/api/mail/accounts", Connection());

        Assert.Contains("didn't accept that address and password for sending mail", await ProblemAsync(response));
        Assert.Equal(1, _server.ImapSignIns);
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray());
    }

    [Fact]
    public async Task A_server_on_this_computer_is_used_only_with_its_certificate_pinned()
    {
        // A host that has pinned nothing refuses this computer as a mail server outright: nobody can point an
        // account at another service the host runs.
        await using (var unpinned = new TestHost(Config))
        {
            var client = await unpinned.SignUpAsync(mail: true);
            var refused = await client.PostAsJsonAsync("/api/mail/accounts", Connection());
            Assert.Contains("is this computer itself", await ProblemAsync(refused));
            // Nor by a name that only leads here: what counts is where it leads, not what it says.
            refused = await client.PostAsJsonAsync("/api/mail/accounts", Connection(host: "localhost."));
            Assert.Contains("is this computer itself", await ProblemAsync(refused));
        }
        Assert.Empty(_server.Commands);

        // A host that has pinned another certificate refuses this one before the password is sent.
        await using (var app = CreateApp(pinned: new string('A', 64)))
        {
            var client = await app.SignInAsync("owner");
            var refused = await client.PostAsJsonAsync("/api/mail/accounts", Connection());
            var detail = await ProblemAsync(refused);
            Assert.Contains("hasn't been told to trust", detail);
            Assert.Contains(_server.Fingerprint, detail);
        }
        Assert.DoesNotContain("LOGIN", _server.Commands);
        Assert.Equal(0, _server.ImapSignIns);

        // With its certificate pinned, a name leading here is held to the pin as the address is.
        await using (var app = CreateApp())
        {
            var client = await app.SignInAsync("owner");
            (await client.PostAsJsonAsync("/api/mail/accounts", Connection(host: "localhost."))).EnsureSuccessStatusCode();
        }
        Assert.Equal(1, _server.ImapSignIns);
    }

    [Fact(Timeout = 15000)]
    public async Task A_server_that_accepts_and_then_says_nothing_is_given_up_on()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accepted = listener.AcceptTcpClientAsync();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        // A pin lets the connection reach this computer; the stall is the handshake, after TCP has succeeded.
        var options = new MailOptions { Timeout = TimeSpan.FromMilliseconds(500), PinnedCertificates = [new string('A', 64)] };
        var server = new MailServer("127.0.0.1", port, MailSecurity.Tls);
        var started = DateTime.UtcNow;
        try
        {
            var error = await Assert.ThrowsAsync<LibraryException>(() => MailSignIn.CheckAsync(
                MailProviders.Find(MailProviders.Custom)!, server, server, "a@b.test", "secret", options, CancellationToken.None));
            var elapsed = DateTime.UtcNow - started;
            Assert.InRange(elapsed, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(8));
            Assert.NotEqual("mail_servers", error.Code);
            Assert.Contains("didn't respond in time", error.Message);
        }
        finally
        {
            listener.Stop();
            try
            {
                using var client = await accepted.WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch (Exception) { /* The accept ends when the listener does. */ }
        }
    }

    [Fact]
    public async Task Uncloud_says_when_it_cant_tell_where_an_address_keeps_its_mail()
    {
        await using var app = CreateApp();
        var client = await app.SignUpAsync(mail: true);

        var response = await client.PostAsJsonAsync("/api/mail/accounts",
            new { address = "someone@own-domain.example", password = "secret" });

        Assert.Contains("doesn't know which mail service own-domain.example uses", await ProblemAsync(response));
        Assert.Equal("gmail", MailProviders.ForAddress("ada@gmail.com")?.Id);
        Assert.Equal("icloud", MailProviders.ForAddress("ada@me.com")?.Id);
        Assert.Equal("yahoo", MailProviders.ForAddress("ada@yahoo.co.uk")?.Id);
        Assert.Equal("yahoo", MailProviders.ForAddress("ada@yahoo.com.au")?.Id);
        Assert.Equal("yahoo", MailProviders.ForAddress("ada@yahoo.fr")?.Id);
        Assert.Null(MailProviders.ForAddress("ada@yahoo.example.com"));
        Assert.Null(MailProviders.ForAddress("ada@own-domain.example"));
    }

    [Fact]
    public async Task Nobody_sees_or_disconnects_anybody_elses_mail_accounts()
    {
        await using var app = CreateApp();
        var ada = await app.SignUpAsync("ada", mail: true);
        var bo = await app.AddUserAsync(ada, "bo", mail: true);
        var response = await ada.PostAsJsonAsync("/api/mail/accounts", Connection());
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString();

        Assert.Empty((await bo.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await bo.DeleteAsync($"/api/mail/accounts/{id}")).StatusCode);
        Assert.Single((await ada.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray());

        Assert.Equal(HttpStatusCode.OK, (await ada.DeleteAsync($"/api/mail/accounts/{id}")).StatusCode);
        Assert.Empty((await ada.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray());
    }

    [Fact]
    public async Task A_server_that_doesnt_say_where_its_folders_are_is_said_in_words()
    {
        _server.NoPersonalNamespace = true;
        await using var app = CreateApp();
        var client = await app.SignUpAsync(mail: true);

        var response = await client.PostAsJsonAsync("/api/mail/accounts", Connection());

        Assert.Contains("didn't say where this account's folders are", await ProblemAsync(response));
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray());
    }

    [Fact(Timeout = 15000)]
    public async Task Reaching_a_server_that_says_nothing_is_given_up_on_for_whoever_is_connecting()
    {
        // The copy of an account connects the same way as connecting one does, after STARTTLS as much as with TLS.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accepted = listener.AcceptTcpClientAsync();
        var server = new MailServer("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, MailSecurity.StartTls);
        var options = new MailOptions { Timeout = TimeSpan.FromMilliseconds(500), PinnedCertificates = [new string('A', 64)] };
        using var imap = new MailKit.Net.Imap.ImapClient();

        await Assert.ThrowsAsync<TimeoutException>(() => MailSignIn.ConnectAsync(imap, MailProviders.Find(MailProviders.Custom)!, server, options, CancellationToken.None));
        (await accepted).Dispose();
    }

    [Fact]
    public void A_host_from_before_mail_had_a_switch_keeps_it_on_for_whoever_had_connected_an_account()
    {
        var database = new ControlDatabase(Path.Combine(_temporary, "Before"));
        var users = new UserStore(database);
        var ada = users.Create("ada", "Ada", TestHost.Password, isAdmin: true);
        var bo = users.Create("bo", "Bo", TestHost.Password, isAdmin: false);
        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            // As a host was then: an account of Ada's, and nothing said about who has mail.
            command.CommandText = """
                INSERT INTO mail_accounts(id, user_id, address, provider, username, imap_host, imap_port, imap_security,
                    smtp_host, smtp_port, smtp_security, secret, added_at)
                VALUES ('before', $ada, 'ada@example.test', 'custom', 'ada', 'imap.example.test', 993, 'tls',
                    'smtp.example.test', 465, 'tls', x'00', '2026-12-04T00:00:00.0000000+00:00');
                DELETE FROM user_settings WHERE key = 'mail';
                DELETE FROM host_settings WHERE key = 'mail_people';
                """;
            command.Parameters.AddWithValue("$ada", ada.Id);
            command.ExecuteNonQuery();
        }

        var people = new MailPeople(database);
        Assert.True(people.IsOn(ada.Id));
        Assert.False(people.IsOn(bo.Id));
        // Only the once: turned off after that, it stays off.
        people.Turn(ada.Id, on: false);
        Assert.False(new MailPeople(database).IsOn(ada.Id));
        Assert.Empty(new MailPeople(database).On());
    }

    [Fact]
    public async Task An_account_is_marked_with_a_color_its_owner_can_change()
    {
        await using var app = CreateApp();
        var client = await app.SignUpAsync(mail: true);
        (await client.PostAsJsonAsync("/api/mail/accounts", Connection())).EnsureSuccessStatusCode();
        var account = Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray());
        var id = account.GetProperty("id").GetString();
        Assert.Equal("blue", account.GetProperty("color").GetString());

        var changed = await client.PatchAsJsonAsync($"/api/mail/accounts/{id}", new { color = "teal" });
        changed.EnsureSuccessStatusCode();
        Assert.Equal("teal", (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("color").GetString());
        account = Assert.Single((await client.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray());
        Assert.Equal("teal", account.GetProperty("color").GetString());
        // Its removal setting is left as it was.
        Assert.Equal("never", account.GetProperty("removal").GetProperty("unit").GetString());

        var refused = await client.PatchAsJsonAsync($"/api/mail/accounts/{id}", new { color = "chartreuse" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Choose one of these colors", await ProblemAsync(refused));
    }

    [Fact]
    public void A_new_account_takes_the_first_color_none_of_its_owners_others_has()
    {
        var database = new ControlDatabase(Config);
        var users = new UserStore(database);
        var ada = users.CreateFirstAdmin("ada", "Ada", TestHost.Password);
        var bo = users.Create("bo", "Bo", TestHost.Password, isAdmin: false);
        var store = new MailAccountStore(database, new SecretProtector(Config));
        var server = new MailServer("imap.example.test", 993, MailSecurity.Tls);
        MailAccount Add(string userId, string address) =>
            store.Add(userId, address, MailProviders.Custom, address, server, server, "secret");

        var first = Add(ada.Id, "one@example.test");
        Assert.Equal("blue", first.Color);
        store.SetColor(Add(ada.Id, "two@example.test"), "green");
        // Orange is the first none of Ada's has; Bo's are his own and start again at blue.
        Assert.Equal("orange", Add(ada.Id, "three@example.test").Color);
        Assert.Equal("blue", Add(bo.Id, "bo@example.test").Color);
        Assert.Equal(["blue", "green", "orange"], store.For(ada.Id).Select(account => account.Color));

        // Every color once, then round again.
        foreach (var number in Enumerable.Range(4, 5)) Add(ada.Id, $"{number}@example.test");
        Assert.Equal(MailColors.All.Order(), store.For(ada.Id).Select(account => account.Color).Order());
        Assert.Equal("blue", Add(ada.Id, "nine@example.test").Color);

        Assert.Equal("invalid", Assert.Throws<LibraryException>(() => store.SetColor(first, "chartreuse")).Code);
    }

    [Fact]
    public void Accounts_from_before_colors_could_be_chosen_keep_the_ones_they_were_shown_with()
    {
        var database = new ControlDatabase(Config);
        var users = new UserStore(database);
        var ada = users.CreateFirstAdmin("ada", "Ada", TestHost.Password);
        var bo = users.Create("bo", "Bo", TestHost.Password, isAdmin: false);
        var store = new MailAccountStore(database, new SecretProtector(Config));
        var server = new MailServer("imap.example.test", 993, MailSecurity.Tls);
        foreach (var number in Enumerable.Range(1, 7))
            store.Add(ada.Id, $"{number}@example.test", MailProviders.Custom, $"{number}@example.test", server, server, "secret");
        store.Add(bo.Id, "bo@example.test", MailProviders.Custom, "bo@example.test", server, server, "secret");
        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            // As a host was then, with nothing to say what color each is.
            command.CommandText = "ALTER TABLE mail_accounts DROP COLUMN color";
            command.ExecuteNonQuery();
        }

        // In the order each person connected them, as the web app gave them out: six, then round again.
        Assert.Equal(["blue", "orange", "green", "purple", "pink", "teal", "blue"],
            store.For(ada.Id).Select(account => account.Color));
        Assert.Equal("blue", Assert.Single(store.For(bo.Id)).Color);
    }

    [Fact]
    public void One_address_is_connected_once_whatever_its_case()
    {
        var database = new ControlDatabase(Config);
        var ada = new UserStore(database).CreateFirstAdmin("ada", "Ada", TestHost.Password);
        var store = new MailAccountStore(database, new SecretProtector(Config));
        var server = new MailServer("imap.example.test", 993, MailSecurity.Tls);
        store.Add(ada.Id, "ada@example.test", MailProviders.Custom, "ada@example.test", server, server, "secret");

        var again = Assert.Throws<LibraryException>(() =>
            store.Add(ada.Id, "Ada@Example.test", MailProviders.Custom, "Ada@Example.test", server, server, "secret"));
        Assert.Equal("conflict", again.Code);
    }

    [Fact]
    public void A_sealed_password_opens_only_for_its_own_person_and_account()
    {
        var database = new ControlDatabase(Config);
        var users = new UserStore(database);
        var ada = users.CreateFirstAdmin("ada", "Ada", TestHost.Password);
        var bo = users.Create("bo", "Bo", TestHost.Password, isAdmin: false);
        var store = new MailAccountStore(database, new SecretProtector(Config));
        var server = new MailServer("imap.example.test", 993, MailSecurity.Tls);
        var adas = store.Add(ada.Id, "ada@example.test", MailProviders.Custom, "ada@example.test", server, server, "ada's secret");
        var bos = store.Add(bo.Id, "bo@example.test", MailProviders.Custom, "bo@example.test", server, server, "bo's secret");
        Assert.Equal("ada's secret", store.Password(adas));

        // Ada's sealed password copied onto Bo's account doesn't open there.
        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE mail_accounts SET secret = (SELECT secret FROM mail_accounts WHERE id = $ada) WHERE id = $bo";
            command.Parameters.AddWithValue("$ada", adas.Id);
            command.Parameters.AddWithValue("$bo", bos.Id);
            command.ExecuteNonQuery();
        }
        Assert.Null(store.Password(bos));

        // Nor does her account, handed to Bo.
        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE mail_accounts SET user_id = $bo WHERE id = $ada";
            command.Parameters.AddWithValue("$ada", adas.Id);
            command.Parameters.AddWithValue("$bo", bo.Id);
            command.ExecuteNonQuery();
        }
        Assert.Null(store.Password(store.Find(bo.Id, adas.Id)!));
        Assert.Null(store.Find(ada.Id, adas.Id));

        // Deleting a person takes their mail accounts, and the passwords, with them.
        users.Delete(bo.Id);
        Assert.Empty(store.For(bo.Id));
        using var check = database.Open();
        using var count = check.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM mail_accounts";
        Assert.Equal(0L, (long)count.ExecuteScalar()!);
    }
}
