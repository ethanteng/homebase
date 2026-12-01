using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Sync;
using Homebase.Core.Vault;
using Homebase.Server;
using Microsoft.Extensions.Logging.Abstractions;

namespace Homebase.Tests;

/// <summary>
/// The password vault: the admin token Vaultwarden is given only the hash of, Uncloud's side of
/// Vaultwarden's admin API, the Vaultwarden Uncloud runs, and the Settings endpoints. A stand-in
/// answers for Vaultwarden's admin API, and a shell script is the Vaultwarden that's run.
/// </summary>
public sealed class VaultTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("homebase-vault-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void The_admin_token_reaches_Vaultwarden_only_as_an_Argon2_hash()
    {
        var token = VaultAdminToken.Create();
        Assert.Matches("^[0-9a-f]{64}$", token);

        var hash = VaultAdminToken.Hash(token);
        // The PHC form Vaultwarden's ADMIN_TOKEN reads, as its own `vaultwarden hash` makes it.
        Assert.Matches(@"^\$argon2id\$v=19\$m=65540,t=3,p=4\$[A-Za-z0-9+/]{22}\$[A-Za-z0-9+/]{43}$", hash);
        Assert.DoesNotContain(token, hash);
        // Salted afresh each time, and the same for the same salt.
        Assert.NotEqual(hash, VaultAdminToken.Hash(token));
        var salt = new byte[16];
        Assert.Equal(VaultAdminToken.Hash(token, salt), VaultAdminToken.Hash(token, salt));
    }

    [Fact]
    public async Task Uncloud_signs_in_to_the_vault_once_and_again_only_when_it_must()
    {
        // Vaultwarden lets one address try the token three times in five minutes, so a sign-in per
        // request would lock Uncloud out of its own vault within a minute of anybody using Settings.
        var vault = new FakeVault();
        using var admin = vault.Admin();

        await admin.Accounts();
        await admin.Accounts();
        Assert.Equal(1, vault.SignIns);

        // Twenty minutes on, the cookie has run out.
        vault.CookieExpired = true;
        await admin.Accounts();
        Assert.Equal(2, vault.SignIns);
    }

    [Fact]
    public async Task A_token_the_vault_won_t_take_is_said_plainly()
    {
        var vault = new FakeVault { Token = "a token Uncloud doesn't have" };
        using var admin = vault.Admin();

        var refused = await Assert.ThrowsAsync<LibraryException>(() => admin.Accounts());
        Assert.Equal("vault_unavailable", refused.Code);
        Assert.Contains("admin token", refused.Message);
    }

    [Fact]
    public async Task An_invitation_needs_an_address_and_only_one_per_address()
    {
        var vault = new FakeVault();
        using var admin = vault.Admin();

        var nonsense = await Assert.ThrowsAsync<LibraryException>(() => admin.Invite("not an address"));
        Assert.Equal("invalid_email", nonsense.Code);
        Assert.DoesNotContain(vault.Calls, call => call.EndsWith("/admin/invite"));

        var invited = await admin.Invite("  ada@example.com ");
        Assert.Equal("ada@example.com", invited.Email);
        Assert.False(invited.Registered);

        var again = await Assert.ThrowsAsync<LibraryException>(() => admin.Invite("ada@example.com"));
        Assert.Equal("exists", again.Code);
    }

    [Fact]
    public async Task Taking_an_invitation_back_turns_it_off_and_never_removes_anything()
    {
        var vault = new FakeVault();
        vault.Users.Add(new("made", "bo@example.com", status: 0));
        vault.Users.Add(new("waiting", "cy@example.com", status: 1));
        using var admin = vault.Admin();

        // An account somebody has made holds their passwords, and isn't an invitation.
        var refused = await Assert.ThrowsAsync<LibraryException>(() => admin.Withdraw("made"));
        Assert.Equal("registered", refused.Code);

        await admin.Withdraw("waiting");
        Assert.False(Assert.Single(await admin.Accounts(), account => account.Id == "waiting").Enabled);
        Assert.DoesNotContain(vault.Calls, call => call.EndsWith("/delete"));

        // Inviting the address again turns it back on, rather than being refused as already there.
        Assert.True((await admin.Invite("cy@example.com")).Enabled);
        Assert.True(Assert.Single(await admin.Accounts(), account => account.Id == "waiting").Enabled);
    }

    [Fact]
    public async Task Somebody_who_makes_their_account_as_it_is_taken_back_loses_nothing()
    {
        // Vaultwarden can't be asked to remove an account only while it's still waiting to be made,
        // and somebody can finish making theirs between its being looked at and its being taken
        // back. Removing it then would take their new account, and anything in it, with it.
        var vault = new FakeVault { RegistersAsItIsTurnedOff = "racing" };
        vault.Users.Add(new("racing", "dee@example.com", status: 1));
        using var admin = vault.Admin();

        await admin.Withdraw("racing");

        var theirs = Assert.Single(await admin.Accounts());
        Assert.True(theirs.Registered);
        Assert.False(theirs.Enabled);
        await admin.Enable("racing");
        Assert.True(Assert.Single(await admin.Accounts()).Enabled);
    }

    [Fact]
    public async Task The_vault_runs_as_Uncloud_sets_it_up_and_with_nothing_of_Uncloud_s_own()
    {
        if (OperatingSystem.IsWindows()) return;
        var port = FreePort();
        using var alive = Answer(port);
        // What Uncloud was started with is Uncloud's: its backup's credentials among it.
        Environment.SetEnvironmentVariable("Homebase__Backup__Password", "not Vaultwarden's to know");
        try
        {
            var setup = Setup(port, FakeVaultwarden("exec sleep 300"));
            using var process = new VaultProcess(setup, NullLogger.Instance, new HttpClient());
            await process.StartAsync(CancellationToken.None);
            await Until(() => Starts == 1 && process.IsReady);

            var told = Told();
            Assert.Equal("127.0.0.1", told["ROCKET_ADDRESS"]);
            Assert.Equal(port.ToString(), told["ROCKET_PORT"]);
            Assert.Equal(setup.Data, told["DATA_FOLDER"]);
            Assert.Equal(setup.WebVault, told["WEB_VAULT_FOLDER"]);
            Assert.Equal(setup.AdminTokenHash, told["ADMIN_TOKEN"]);
            Assert.Equal("false", told["SIGNUPS_ALLOWED"]);
            Assert.Equal("false", told["INVITATIONS_ALLOWED"]);
            Assert.Equal("false", told["PASSWORD_HINTS_ALLOWED"]);
            Assert.Equal("X-Forwarded-For", told["IP_HEADER"]);
            // Never a .env of its own: one that's set has to exist, so it's one that's always empty.
            Assert.Equal("/dev/null", told["ENV_FILE"]);
            Assert.DoesNotContain(told.Keys, key => key.StartsWith("Homebase__", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(setup.Data));
            await process.StopAsync(CancellationToken.None);
        }
        finally
        {
            Environment.SetEnvironmentVariable("Homebase__Backup__Password", null);
        }
    }

    [Fact]
    public async Task A_vault_that_stops_by_itself_is_started_again()
    {
        if (OperatingSystem.IsWindows()) return;
        var port = FreePort();
        using var alive = Answer(port);
        var crashed = Path.Combine(_root, "crashed");
        using var process = new VaultProcess(Setup(port, FakeVaultwarden(
            $"if [ -f '{crashed}' ]; then exec sleep 300; fi\ntouch '{crashed}'\nexit 3")), NullLogger.Instance, new HttpClient())
        {
            RestartAfter = [TimeSpan.FromMilliseconds(50)],
        };

        await process.StartAsync(CancellationToken.None);

        await Until(() => Starts == 2 && process.IsReady);
        await process.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_new_address_starts_it_again_at_once_with_that_address()
    {
        // Vaultwarden reads where it's reached only as it starts, and the tunnel says it once the
        // vault is already running. That isn't the vault failing, so nothing waits to start it again.
        if (OperatingSystem.IsWindows()) return;
        var port = FreePort();
        using var alive = Answer(port);
        using var process = new VaultProcess(Setup(port, FakeVaultwarden("exec sleep 300")), NullLogger.Instance, new HttpClient())
        {
            RestartAfter = [TimeSpan.FromHours(1)],
        };
        await process.StartAsync(CancellationToken.None);
        await Until(() => Starts == 1 && process.IsReady);
        Assert.Equal($"http://127.0.0.1:{port}", Told()["DOMAIN"]);

        process.Reconfigure("https://home.tail9f3a.ts.net:8443");

        await Until(() => Starts == 2 && process.IsReady);
        Assert.Equal("https://home.tail9f3a.ts.net:8443", Told()["DOMAIN"]);
        // The same again changes nothing.
        process.Reconfigure("https://home.tail9f3a.ts.net:8443");
        await Task.Delay(300);
        Assert.Equal(2, Starts);
        await process.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Settings_saved_on_Vaultwarden_s_own_admin_page_keep_it_from_starting()
    {
        // They'd overrule everything Uncloud says about how the vault is run.
        if (OperatingSystem.IsWindows()) return;
        var setup = Setup(FreePort(), FakeVaultwarden("exec sleep 300"));
        Directory.CreateDirectory(setup.Data);
        File.WriteAllText(Path.Combine(setup.Data, VaultProcess.OverridingConfig), "{\"signups_allowed\": true}");
        using var process = new VaultProcess(setup, NullLogger.Instance, new HttpClient());

        await process.StartAsync(CancellationToken.None);

        Assert.Equal(0, Starts);
        Assert.False(process.IsReady);
        Assert.Contains(VaultProcess.OverridingConfig, process.Unavailable);
    }

    [Fact]
    public async Task A_config_json_that_appears_while_the_vault_is_running_is_not_started_with()
    {
        // The next start is a new address, or the vault stopping. Either one would otherwise run
        // with the saved settings over Uncloud's, which is what refusing the file is for.
        if (OperatingSystem.IsWindows()) return;
        var port = FreePort();
        using var alive = Answer(port);
        var setup = Setup(port, FakeVaultwarden("exec sleep 300"));
        using var process = new VaultProcess(setup, NullLogger.Instance, new HttpClient())
        {
            RestartAfter = [TimeSpan.FromHours(1)],
        };
        await process.StartAsync(CancellationToken.None);
        await Until(() => Starts == 1 && process.IsReady);

        File.WriteAllText(Path.Combine(setup.Data, VaultProcess.OverridingConfig), "{\"signups_allowed\": true}");
        process.Reconfigure("https://home.tail9f3a.ts.net:8443");

        await Until(() => process.Unavailable?.Contains(VaultProcess.OverridingConfig) == true);
        await Task.Delay(300);
        Assert.Equal(1, Starts);
        Assert.False(process.IsReady);
    }

    [Fact]
    public void A_vault_left_running_from_before_is_known_by_its_program_alone()
    {
        var binary = Path.Combine(_root, "vaultwarden");
        var leftovers = VaultProcess.Leftovers(
        [
            new SyncthingProcess.RunningProcess(101, 1, binary),
            new SyncthingProcess.RunningProcess(102, 1, "/bin/sh " + binary),
            new SyncthingProcess.RunningProcess(103, 1, binary + "-other"),
            new SyncthingProcess.RunningProcess(104, 1, "/somewhere/else/vaultwarden"),
            new SyncthingProcess.RunningProcess(Environment.ProcessId, 1, binary),
        ], binary);

        Assert.Equal([101, 102], leftovers.Select(process => process.Id));
    }

    [Fact]
    public void The_vault_and_its_web_vault_are_found_where_the_app_and_the_host_put_them()
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "Uncloud.app", "Contents", "MacOS")).FullName;
        Assert.Null(VaultHost.Binary(null, app));
        Assert.Null(VaultHost.WebVault(null, app));

        File.WriteAllText(Path.Combine(app, "vaultwarden"), "");
        Assert.Equal(Path.Combine(app, "vaultwarden"), VaultHost.Binary(null, app));
        Assert.Null(VaultHost.Binary(Path.Combine(_root, "nowhere"), app));

        // In the app, the web vault is in Resources (package-macos-app.sh)…
        var resources = Directory.CreateDirectory(Path.Combine(_root, "Uncloud.app", "Contents", "Resources", "web-vault")).FullName;
        File.WriteAllText(Path.Combine(resources, "index.html"), "");
        Assert.Equal(resources, VaultHost.WebVault(null, app));
        // …and a host's own copy of the server has it beside it (uncloud-host.sh).
        var beside = Directory.CreateDirectory(Path.Combine(app, "web-vault")).FullName;
        File.WriteAllText(Path.Combine(beside, "index.html"), "");
        Assert.Equal(beside, VaultHost.WebVault(null, app));
    }

    [Fact]
    public async Task Only_an_administrator_reaches_the_vault_and_a_build_without_one_says_so()
    {
        using var app = new TestHost(Path.Combine(_root, "config"));
        using var admin = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(admin, Directory.CreateDirectory(Path.Combine(_root, "files")).FullName);
        using var member = await app.AddUserAsync(admin, "bo");

        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/host/vault")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsJsonAsync("/api/host/vault/invitations", new { email = "bo@example.com" })).StatusCode);

        // The test host carries no Vaultwarden.
        var state = await admin.GetFromJsonAsync<JsonElement>("/api/host/vault");
        Assert.False(state.GetProperty("carried").GetBoolean());
        Assert.False(state.GetProperty("on").GetBoolean());
        var turned = await admin.PutAsJsonAsync("/api/host/vault", new { enabled = true });
        Assert.Equal(HttpStatusCode.NotImplemented, turned.StatusCode);
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/api/host/vault")).GetProperty("on").GetBoolean());
    }

    private VaultSetup Setup(int port, string binary)
    {
        var web = Directory.CreateDirectory(Path.Combine(_root, "web-vault")).FullName;
        return new VaultSetup(Path.Combine(_root, "vault"), binary, web, port, VaultAdminToken.Hash("token", new byte[16]));
    }

    private string Started => Path.Combine(_root, "starts");
    private int Starts => File.Exists(Started) ? File.ReadAllLines(Started).Length : 0;

    /// <summary>What the stand-in Vaultwarden was last started with.</summary>
    private Dictionary<string, string> Told() =>
        File.ReadAllLines(Path.Combine(_root, "environment"))
            .Select(line => line.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .GroupBy(pair => pair[0])
            .ToDictionary(group => group.Key, group => group.Last()[1]);

    /// <summary>A Vaultwarden that notes each start and what it was started with, then does <paramref name="serving"/>.</summary>
    private string FakeVaultwarden(string serving)
    {
        var path = Path.Combine(_root, "vaultwarden");
        File.WriteAllText(path, $"""
            #!/bin/sh
            env > '{Path.Combine(_root, "environment")}'
            echo started >> '{Started}'
            {serving.Replace("\r\n", "\n")}

            """);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Answers /alive on the vault's port, as Vaultwarden would once it's up.</summary>
    private static HttpListener Answer(int port)
    {
        var listener = new HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                try
                {
                    var context = await listener.GetContextAsync();
                    context.Response.StatusCode = 200;
                    context.Response.Close();
                }
                catch (Exception) { return; }
            }
        });
        return listener;
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "It never happened.");
            await Task.Delay(50);
        }
    }

    /// <summary>
    /// Vaultwarden's admin API as far as Uncloud uses it: signing in with the token, which a cookie
    /// then stands for, the list of accounts, inviting, and deleting.
    /// </summary>
    private sealed class FakeVault : HttpMessageHandler
    {
        public sealed class User(string id, string email, int status)
        {
            public string Id { get; } = id;
            public string Email { get; } = email;
            public int Status { get; set; } = status;
            public bool Enabled { get; set; } = true;
        }

        /// <summary>An account whose owner finishes making it just as it's turned off.</summary>
        public string? RegistersAsItIsTurnedOff { get; init; }

        public string Token { get; init; } = "the token";
        public bool CookieExpired { get; set; }
        public int SignIns { get; private set; }
        public List<string> Calls { get; } = [];
        public List<User> Users { get; } = [];
        private bool _signedIn;

        public VaultAdmin Admin() => new(new Uri("http://127.0.0.1:8396/"), () => "the token", this);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Calls.Add($"{request.Method} {path}");
            if (request.Method == HttpMethod.Post && path == "/admin")
            {
                SignIns++;
                var page = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>the admin page</html>") };
                if (WebUtility.UrlDecode(await request.Content!.ReadAsStringAsync(cancellationToken)) == "token=" + Token)
                {
                    page.Headers.Add("Set-Cookie", "VW_ADMIN=a-jwt; Path=/admin; HttpOnly; SameSite=Strict");
                    _signedIn = true;
                    CookieExpired = false;
                }
                return page;
            }
            if (!_signedIn || CookieExpired) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            if (request.Method == HttpMethod.Get && path == "/admin/users")
                return Json(Users.Select(Describe));
            if (request.Method == HttpMethod.Post && path == "/admin/invite")
            {
                var email = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))
                    .RootElement.GetProperty("email").GetString()!;
                if (Users.Any(user => user.Email == email))
                    return new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("User already exists") };
                var user = new User(Guid.NewGuid().ToString(), email, status: 1);
                Users.Add(user);
                return Json(Describe(user));
            }
            if (request.Method == HttpMethod.Post && path.StartsWith("/admin/users/", StringComparison.Ordinal))
            {
                Assert.Equal("application/json", request.Content?.Headers.ContentType?.MediaType);
                var parts = path["/admin/users/".Length..].Split('/');
                var user = Users.Single(user => user.Id == parts[0]);
                switch (parts[1])
                {
                    case "disable":
                        if (user.Id == RegistersAsItIsTurnedOff) user.Status = 0;
                        user.Enabled = false;
                        break;
                    case "enable":
                        user.Enabled = true;
                        break;
                    case "delete":
                        Users.Remove(user);
                        break;
                    default:
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                }
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static object Describe(User user) => new Dictionary<string, object?>
        {
            ["id"] = user.Id, ["email"] = user.Email, ["_status"] = user.Status,
            ["userEnabled"] = user.Enabled, ["lastActive"] = null,
        };

        private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
    }
}
