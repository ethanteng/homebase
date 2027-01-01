using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Mail;

namespace Homebase.Tests.Mail;

/// <summary>
/// Proton Mail through Proton Mail Bridge, which an administrator installs on the host and trusts from Settings
/// (docs/mail.md, Proton). The test mail server stands in for Bridge: on this computer, with a certificate nothing
/// vouches for, starting TLS after STARTTLS as Bridge does.
/// </summary>
public sealed class MailBridgeTests : IAsyncDisposable
{
    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-bridge-").FullName;
    private readonly TestMailServer _bridge = new() { Address = "someone@proton.me", Password = "a bridge password" };

    public async ValueTask DisposeAsync()
    {
        await _bridge.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private string Config => Path.Combine(_temporary, "Config");

    /// <summary>An administrator of a host with a folder, so accounts' copies run.</summary>
    private async Task<HttpClient> CopyingAsync(TestHost app)
    {
        var admin = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(admin, Directory.CreateDirectory(Path.Combine(_temporary, "Root")).FullName);
        return admin;
    }

    private object Proton(string? password = null, string? provider = MailProviders.Proton) => new
    {
        address = _bridge.Address,
        password = password ?? _bridge.Password,
        provider,
    };

    private static async Task<string> ProblemAsync(HttpResponseMessage response)
    {
        Assert.False(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        return problem.GetProperty("detail").GetString()!;
    }

    private static async Task<JsonElement> LookAsync(HttpClient admin, TestMailServer server)
    {
        var response = await admin.PostAsJsonAsync("/api/host/mail/bridge/look",
            new { imapPort = server.ImapPort, smtpPort = server.SmtpPort });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> TrustAsync(HttpClient admin, TestMailServer server, string? certificate = null)
    {
        var response = await admin.PutAsJsonAsync("/api/host/mail/bridge",
            new { imapPort = server.ImapPort, smtpPort = server.SmtpPort, certificates = new[] { certificate ?? server.Fingerprint } });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public void Proton_addresses_choose_Proton_which_is_served_by_Bridge_on_this_computer()
    {
        foreach (var address in new[] { "a@proton.me", "a@protonmail.com", "a@protonmail.ch", "a@pm.me" })
            Assert.Equal(MailProviders.Proton, MailProviders.ForAddress(address)?.Id);
        Assert.Null(MailProviders.ForAddress("a@proton.me.example.test"));

        var proton = MailProviders.Find(MailProviders.Proton)!;
        Assert.Equal(new MailServer("127.0.0.1", 1143, MailSecurity.StartTls), proton.Imap);
        Assert.Equal(new MailServer("127.0.0.1", 1025, MailSecurity.StartTls), proton.Smtp);
        Assert.Equal("Proton Mail Bridge", proton.Named(proton.Imap!));
    }

    [Fact]
    public async Task Proton_says_Bridge_isnt_set_up_until_an_administrator_trusts_it()
    {
        await using var app = new TestHost(Config);
        var admin = await app.SignUpAsync(mail: true);

        var providers = await admin.GetFromJsonAsync<JsonElement>("/api/mail/providers");
        var proton = providers.EnumerateArray().Single(provider => provider.GetProperty("id").GetString() == MailProviders.Proton);
        Assert.False(proton.GetProperty("ready").GetBoolean());

        // Chosen, or worked out from the address, Proton can't connect yet, and this computer isn't reached at all.
        Assert.Contains("isn't set up there", await ProblemAsync(await admin.PostAsJsonAsync("/api/mail/accounts", Proton())));
        Assert.Contains("isn't set up there",
            await ProblemAsync(await admin.PostAsJsonAsync("/api/mail/accounts", Proton(provider: null))));
        Assert.Empty(_bridge.Commands);

        var bridge = await admin.GetFromJsonAsync<JsonElement>("/api/host/mail/bridge");
        Assert.False(bridge.GetProperty("trusted").GetBoolean());
        Assert.Equal(1143, bridge.GetProperty("imap").GetProperty("port").GetInt32());
        Assert.Equal(1025, bridge.GetProperty("smtp").GetProperty("port").GetInt32());
        Assert.Equal(JsonValueKind.Null, bridge.GetProperty("look").ValueKind);
    }

    [Fact]
    public async Task Looking_for_Bridge_shows_its_certificate_without_sending_any_password()
    {
        await using var app = new TestHost(Config);
        var admin = await app.SignUpAsync(mail: true);

        var look = await LookAsync(admin, _bridge);

        Assert.True(look.GetProperty("answered").GetBoolean());
        Assert.False(look.GetProperty("trusted").GetBoolean());
        Assert.Equal("starttls", look.GetProperty("imap").GetProperty("security").GetString());
        Assert.Equal("starttls", look.GetProperty("smtp").GetProperty("security").GetString());
        Assert.Equal([_bridge.Fingerprint], look.GetProperty("certificates").EnumerateArray().Select(item => item.GetString()));
        Assert.DoesNotContain(_bridge.Commands, command => command.StartsWith("LOGIN", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, _bridge.ImapSignIns);
        Assert.Equal(0, _bridge.SmtpSignIns);
        // Looking trusts nothing.
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/api/host/mail/bridge")).GetProperty("trusted").GetBoolean());
    }

    [Fact]
    public async Task Looking_where_nothing_answers_says_so()
    {
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();

        var look = await MailBridge.LookAsync(port, _bridge.SmtpPort, CancellationToken.None);

        Assert.False(look.Answered);
        Assert.Equal($"Nothing is answering on port {port}.", look.Imap.Problem);
        Assert.True(look.Smtp.Answered);
    }

    [Fact]
    public async Task Only_an_administrator_looks_for_or_trusts_Bridge()
    {
        await using var app = new TestHost(Config);
        var admin = await app.SignUpAsync(mail: true);
        var bo = await app.AddUserAsync(admin, "bo", mail: true);

        Assert.Equal(HttpStatusCode.Forbidden, (await bo.GetAsync("/api/host/mail/bridge")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bo.PostAsJsonAsync("/api/host/mail/bridge/look",
            new { imapPort = _bridge.ImapPort, smtpPort = _bridge.SmtpPort })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bo.PutAsJsonAsync("/api/host/mail/bridge",
            new { imapPort = _bridge.ImapPort, smtpPort = _bridge.SmtpPort, certificates = new[] { _bridge.Fingerprint } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bo.DeleteAsync("/api/host/mail/bridge")).StatusCode);
        Assert.Empty(_bridge.Commands);
    }

    [Fact]
    public async Task Trusting_Bridge_lets_everybody_connect_Proton_with_their_Bridge_password()
    {
        await using var app = new TestHost(Config);
        var admin = await app.SignUpAsync(mail: true);
        var bo = await app.AddUserAsync(admin, "bo", mail: true);

        // A certificate other than the one Bridge offers isn't trusted, whatever the administrator sends.
        var wrong = await admin.PutAsJsonAsync("/api/host/mail/bridge",
            new { imapPort = _bridge.ImapPort, smtpPort = _bridge.SmtpPort, certificates = new[] { new string('A', 64) } });
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        Assert.Contains("different certificate", await ProblemAsync(wrong));

        var trusted = await TrustAsync(admin, _bridge);
        Assert.True(trusted.GetProperty("trusted").GetBoolean());
        Assert.True(trusted.GetProperty("look").GetProperty("trusted").GetBoolean());
        Assert.Equal(_bridge.ImapPort, trusted.GetProperty("imap").GetProperty("port").GetInt32());
        var again = await admin.GetFromJsonAsync<JsonElement>("/api/host/mail/bridge");
        Assert.True(again.GetProperty("look").GetProperty("trusted").GetBoolean());

        var providers = await bo.GetFromJsonAsync<JsonElement>("/api/mail/providers");
        var proton = providers.EnumerateArray().Single(provider => provider.GetProperty("id").GetString() == MailProviders.Proton);
        Assert.True(proton.GetProperty("ready").GetBoolean());
        Assert.Equal(_bridge.ImapPort, proton.GetProperty("imap").GetProperty("port").GetInt32());

        // Bridge doesn't know a password it didn't make: said as Bridge, not as 127.0.0.1, and without its own words.
        var refused = await ProblemAsync(await bo.PostAsJsonAsync("/api/mail/accounts", Proton(password: "my proton password")));
        Assert.StartsWith("Proton Mail Bridge didn't accept that address and password for reading mail.", refused);
        Assert.Contains("not your Proton password", refused);
        Assert.DoesNotContain("127.0.0.1", refused);

        // Worked out from the address, with Bridge's own password: kept, at Bridge's ports.
        var response = await bo.PostAsJsonAsync("/api/mail/accounts", Proton(provider: null));
        response.EnsureSuccessStatusCode();
        var account = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account");
        Assert.Equal(MailProviders.Proton, account.GetProperty("provider").GetString());
        Assert.Equal("127.0.0.1", account.GetProperty("imap").GetProperty("host").GetString());
        Assert.Equal(_bridge.SmtpPort, account.GetProperty("smtp").GetProperty("port").GetInt32());
        Assert.Equal(1, (await admin.GetFromJsonAsync<JsonElement>("/api/host/mail/bridge")).GetProperty("accounts").GetInt32());
    }

    [Fact]
    public async Task Trusting_Bridge_lets_this_computer_be_used_on_its_ports_only()
    {
        await using var other = new TestMailServer();
        await using var app = new TestHost(Config);
        var admin = await app.SignUpAsync(mail: true);
        await TrustAsync(admin, _bridge);

        // Another service here, under Other, is still refused before anything is said to it.
        var refused = await admin.PostAsJsonAsync("/api/mail/accounts", new
        {
            address = other.Address,
            password = other.Password,
            provider = MailProviders.Custom,
            imap = new { host = "127.0.0.1", port = other.ImapPort, security = "starttls" },
            smtp = new { host = "127.0.0.1", port = other.SmtpPort, security = "starttls" },
        });
        Assert.Contains("is this computer itself", await ProblemAsync(refused));
        Assert.Empty(other.Commands);
    }

    [Fact]
    public async Task Bridge_moved_to_other_ports_takes_its_Proton_accounts_with_it()
    {
        await using var app = new TestHost(Config);
        var admin = await CopyingAsync(app);
        await TrustAsync(admin, _bridge);
        (await admin.PostAsJsonAsync("/api/mail/accounts", Proton())).EnsureSuccessStatusCode();

        // Bridge set to other ports, or reinstalled with a new certificate: trusted again where it is now.
        await using var moved = new TestMailServer { Address = _bridge.Address, Password = _bridge.Password };
        var look = await LookAsync(admin, moved);
        Assert.True(look.GetProperty("answered").GetBoolean());
        Assert.False(look.GetProperty("trusted").GetBoolean());
        await TrustAsync(admin, moved);

        var account = (await admin.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray().Single();
        Assert.Equal(moved.ImapPort, account.GetProperty("imap").GetProperty("port").GetInt32());
        Assert.Equal(moved.SmtpPort, account.GetProperty("smtp").GetProperty("port").GetInt32());
        // Its copy starts again there, and signs in with the password it was connected with.
        await Eventually(() => moved.ImapSignIns > 0);
    }

    [Fact]
    public async Task A_host_stopped_before_its_Proton_accounts_moved_moves_them_when_it_starts()
    {
        await using (var app = new TestHost(Config))
        {
            var admin = await CopyingAsync(app);
            await TrustAsync(admin, _bridge);
            (await admin.PostAsJsonAsync("/api/mail/accounts", Proton())).EnsureSuccessStatusCode();
        }
        // As if Bridge had been trusted on these ports and the host stopped before its accounts were moved.
        using (var connection = new ControlDatabase(Config).Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE mail_accounts SET imap_port = 1143, smtp_port = 1025";
            command.ExecuteNonQuery();
        }

        await using (var app = new TestHost(Config))
        {
            var admin = await app.SignInAsync("owner");
            var account = (await admin.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray().Single();
            Assert.Equal(_bridge.ImapPort, account.GetProperty("imap").GetProperty("port").GetInt32());
            Assert.Equal(_bridge.SmtpPort, account.GetProperty("smtp").GetProperty("port").GetInt32());
        }
    }

    [Fact]
    public async Task Bridge_not_saying_where_folders_are_is_said_as_Bridge()
    {
        _bridge.NoPersonalNamespace = true;
        await using var app = new TestHost(Config);
        var admin = await app.SignUpAsync(mail: true);
        await TrustAsync(admin, _bridge);

        var refused = await ProblemAsync(await admin.PostAsJsonAsync("/api/mail/accounts", Proton()));

        Assert.StartsWith("Proton Mail Bridge didn't say where this account's folders are", refused);
        Assert.Contains("look for Bridge again", refused);
    }

    [Fact]
    public async Task Stopping_using_Bridge_stops_Proton_accounts_and_says_why()
    {
        await using var app = new TestHost(Config);
        var admin = await CopyingAsync(app);
        await TrustAsync(admin, _bridge);
        (await admin.PostAsJsonAsync("/api/mail/accounts", Proton())).EnsureSuccessStatusCode();

        var response = await admin.DeleteAsync("/api/host/mail/bridge");
        response.EnsureSuccessStatusCode();
        var stopped = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(stopped.GetProperty("trusted").GetBoolean());
        // Where it was is kept, so its accounts can say what's wrong.
        Assert.Equal(_bridge.ImapPort, stopped.GetProperty("imap").GetProperty("port").GetInt32());

        string? problem = null;
        await Eventually(async () =>
        {
            var account = (await admin.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray().Single();
            problem = account.GetProperty("copy").GetProperty("problem").GetString();
            return problem is not null;
        });
        Assert.Contains("isn't set up there", problem);
        // And the account stays, for when Bridge is trusted again.
        Assert.Single((await admin.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray());
    }

    [Fact]
    public async Task Stopping_using_Bridge_stops_Proton_accounts_though_the_hosts_configuration_pins_its_certificate()
    {
        // As a host set up before Settings could trust Bridge: its certificate pinned in the configuration too.
        await using var app = new TestHost(Config,
            settings: new Dictionary<string, string?> { ["Homebase:Mail:Certificates"] = _bridge.Fingerprint });
        var admin = await CopyingAsync(app);
        await TrustAsync(admin, _bridge);
        (await admin.PostAsJsonAsync("/api/mail/accounts", Proton())).EnsureSuccessStatusCode();
        await Eventually(() => _bridge.ImapSignIns > 1);

        (await admin.DeleteAsync("/api/host/mail/bridge")).EnsureSuccessStatusCode();

        string? problem = null;
        await Eventually(async () =>
        {
            var account = (await admin.GetFromJsonAsync<JsonElement>("/api/mail/accounts")).EnumerateArray().Single();
            problem = account.GetProperty("copy").GetProperty("problem").GetString();
            return problem is not null;
        });
        Assert.Contains("isn't set up there", problem);
        var signIns = _bridge.ImapSignIns;
        await Task.Delay(500);
        Assert.Equal(signIns, _bridge.ImapSignIns);
    }

    [Fact(Timeout = 15000)]
    public async Task Looking_for_Bridge_gives_up_on_a_goodbye_that_never_comes()
    {
        // Takes TLS and greets, then says nothing more, not even to LOGOUT.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        var silent = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(stop.Token);
            await using var tls = new System.Net.Security.SslStream(client.GetStream());
            await tls.AuthenticateAsServerAsync(_bridge.Certificate);
            await tls.WriteAsync("* OK [CAPABILITY IMAP4rev1 AUTH=PLAIN] ready\r\n"u8.ToArray(), stop.Token);
            var buffer = new byte[1024];
            while (await tls.ReadAsync(buffer, stop.Token) > 0) { }
        });

        // The limit covers the handshake as well as the goodbye, and a busy computer can take over a second on that.
        var look = await MailBridge.LookAsync(port, _bridge.SmtpPort, CancellationToken.None, TimeSpan.FromSeconds(4))
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(_bridge.Fingerprint, look.Imap.Certificate);
        Assert.Equal(MailSecurity.Tls, look.Imap.Security);
        await stop.CancelAsync();
        try { await silent; }
        catch (Exception error) when (error is OperationCanceledException or IOException) { }
    }

    [Fact]
    public async Task A_new_certificate_from_Bridge_is_refused_before_the_password_is_sent()
    {
        var database = new ControlDatabase(Config);
        var user = new UserStore(database).CreateFirstAdmin("ada", "Ada", TestHost.Password);
        var bridge = new MailBridge(database);
        // Trusted as it was, with the certificate it had before it was reinstalled.
        bridge.Trust(new MailServer(MailBridge.Host, _bridge.ImapPort, MailSecurity.StartTls),
            new MailServer(MailBridge.Host, _bridge.SmtpPort, MailSecurity.StartTls), [new string('B', 64)], DateTimeOffset.UtcNow);
        var connector = new MailConnector(new MailAccountStore(database, new SecretProtector(Config)),
            MailOptions.From(null, bridge));

        var refused = await Assert.ThrowsAsync<LibraryException>(() =>
            connector.ConnectAsync(user.Id, new MailConnection(_bridge.Address, _bridge.Password, MailProviders.Proton), CancellationToken.None));

        Assert.Equal("mail_certificate", refused.Code);
        Assert.Contains("Proton Mail Bridge offered a different certificate", refused.Message);
        Assert.Contains(_bridge.Fingerprint, refused.Message);
        Assert.Equal(0, _bridge.ImapSignIns);
    }

    [Fact]
    public async Task A_pinned_certificate_does_not_stand_in_for_the_one_Bridge_was_trusted_with()
    {
        // The host's configuration pins the certificate this stand-in offers. Bridge was trusted with another.
        // The pin must not be enough: the Bridge password would otherwise be sent to whoever is on Bridge's ports.
        var database = new ControlDatabase(Config);
        var user = new UserStore(database).CreateFirstAdmin("ada", "Ada", TestHost.Password);
        var bridge = new MailBridge(database);
        bridge.Trust(new MailServer(MailBridge.Host, _bridge.ImapPort, MailSecurity.StartTls),
            new MailServer(MailBridge.Host, _bridge.SmtpPort, MailSecurity.StartTls), [new string('B', 64)], DateTimeOffset.UtcNow);
        var connector = new MailConnector(new MailAccountStore(database, new SecretProtector(Config)),
            MailOptions.From(_bridge.Fingerprint, bridge));

        var refused = await Assert.ThrowsAsync<LibraryException>(() =>
            connector.ConnectAsync(user.Id, new MailConnection(_bridge.Address, _bridge.Password, MailProviders.Proton), CancellationToken.None));

        Assert.Equal("mail_certificate", refused.Code);
        Assert.Contains("different certificate", refused.Message);
        Assert.DoesNotContain("127.0.0.1", refused.Message);
        Assert.Equal(0, _bridge.ImapSignIns);
        Assert.Equal(0, _bridge.SmtpSignIns);
    }

    [Fact]
    public async Task Bridge_not_running_is_said_as_Bridge()
    {
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        var database = new ControlDatabase(Config);
        var user = new UserStore(database).CreateFirstAdmin("ada", "Ada", TestHost.Password);
        var bridge = new MailBridge(database);
        bridge.Trust(new MailServer(MailBridge.Host, port, MailSecurity.StartTls),
            new MailServer(MailBridge.Host, _bridge.SmtpPort, MailSecurity.StartTls), [_bridge.Fingerprint], DateTimeOffset.UtcNow);
        var connector = new MailConnector(new MailAccountStore(database, new SecretProtector(Config)),
            MailOptions.From(null, bridge));

        var refused = await Assert.ThrowsAsync<LibraryException>(() =>
            connector.ConnectAsync(user.Id, new MailConnection(_bridge.Address, _bridge.Password, MailProviders.Proton), CancellationToken.None));

        Assert.StartsWith($"Proton Mail Bridge isn't responding on port {port}.", refused.Message);
        Assert.Contains("Make sure Bridge is open", refused.Message);
    }

    [Fact]
    public void What_was_trusted_is_kept_for_the_next_start()
    {
        var database = new ControlDatabase(Config);
        var imap = new MailServer(MailBridge.Host, 2143, MailSecurity.Tls);
        var smtp = new MailServer(MailBridge.Host, 2025, MailSecurity.StartTls);
        new MailBridge(database).Trust(imap, smtp, [_bridge.Fingerprint.ToLowerInvariant()], DateTimeOffset.UtcNow);

        var again = new MailBridge(database);
        Assert.True(again.IsTrusted);
        Assert.True(again.Trusts(_bridge.Fingerprint));
        Assert.Equal(imap, again.Current.Imap);
        Assert.Equal(smtp, again.Current.Smtp);
        Assert.True(again.IsBridge(new MailServer("localhost", 2025, MailSecurity.StartTls)));
        Assert.False(again.IsBridge(new MailServer("localhost", 22, MailSecurity.StartTls)));

        again.StopUsing();
        var stopped = new MailBridge(database);
        Assert.False(stopped.IsTrusted);
        Assert.Equal(imap, stopped.Current.Imap);
    }

    private static async Task Eventually(Func<bool> condition) => await Eventually(() => Task.FromResult(condition()));

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("It didn't happen in time.");
            await Task.Delay(50);
        }
    }
}
