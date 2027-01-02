using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Homebase.Tests;

/// <summary>
/// An address of the household's own (docs/own-address.md): choosing it in Settings, what Uncloud does with it while it
/// works and once it doesn't, and that whoever arrives by it is somebody from outside. The tunnel's half is tested with
/// the tunnel, in tools/uncloud-tunnel.
/// </summary>
[Collection(nameof(RemoteAccessTests))]
public sealed class OwnAddressTests : IDisposable
{
    private const string Home = "home.tail9f3a.ts.net";
    private const string Own = "cloud.smithfamily.com";
    private const string Value = "home.tail9f3a.go.uncloud.life";

    private readonly string _temporary = Path.Combine(Path.GetTempPath(), $"uncloud-own-{Guid.NewGuid():N}");
    private readonly string _config;
    private readonly ConcurrentQueue<StandIn> _opened = new();
    private readonly HashSet<string> _places = [Value];

    public OwnAddressTests()
    {
        _config = Path.Combine(_temporary, "config");
        Directory.CreateDirectory(_config);
        OwnAddress.InDns = _places.Contains;
        Provide("builtin");
    }

    private void Provide(string provider) => RemoteAccess.Override = _ => new RemoteAccess(
        RemoteAccessOptions.From(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Homebase:RemoteAccess:Provider"] = provider }).Build(), _temporary),
        NullLogger.Instance, _ => { var tunnel = new StandIn(); _opened.Enqueue(tunnel); return tunnel; });

    private StandIn Tunnel => _opened.Last();

    private static HttpClient Through(TestHost app, string hostname, string from = "203.0.113.5")
    {
        var client = app.Anonymous();
        client.DefaultRequestHeaders.Host = hostname;
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        client.DefaultRequestHeaders.Add("X-Forwarded-For", from);
        client.DefaultRequestHeaders.Add("Origin", $"https://{hostname}");
        return client;
    }

    private static Task<JsonElement> Shown(HttpClient admin) => admin.GetFromJsonAsync<JsonElement>("/api/own-address");
    private static async Task<string?> PublicUrl(HttpClient admin) =>
        (await admin.GetFromJsonAsync<JsonElement>("/api/remote-access")).GetProperty("publicUrl").GetString();
    private static async Task Choose(HttpClient admin, string name = Own) =>
        (await admin.PutAsJsonAsync("/api/own-address", new { name })).EnsureSuccessStatusCode();

    [Fact]
    public async Task Choosing_one_shows_the_record_to_add_and_has_the_tunnel_carry_it()
    {
        using var app = new TestHost(_config);
        using var admin = await app.SignUpAsync("ada");

        var before = await Shown(admin);
        Assert.True(before.GetProperty("offered").GetBoolean());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("name").ValueKind);

        await Choose(admin, " https://Cloud.SmithFamily.com/files ");
        var shown = await Shown(admin);
        Assert.Equal(Own, shown.GetProperty("name").GetString());
        Assert.Equal("smithfamily.com", shown.GetProperty("domain").GetString());
        Assert.Equal("checking", shown.GetProperty("status").GetString());
        Assert.False(shown.GetProperty("opened").GetBoolean());
        var record = shown.GetProperty("record");
        Assert.Equal(("CNAME", "cloud", Value),
            (record.GetProperty("type").GetString(), record.GetProperty("name").GetString(), record.GetProperty("value").GetString()));
        Assert.Equal([Own], Tunnel.Carried);

        Tunnel.Say("missing", Own);
        Assert.Equal("missing", (await Shown(admin)).GetProperty("status").GetString());
        (await admin.PostAsync("/api/own-address/check", null)).EnsureSuccessStatusCode();
        Assert.Equal(1, Tunnel.Checked);
    }

    [Fact]
    public async Task Links_go_by_it_only_while_it_works()
    {
        using var app = new TestHost(_config);
        using var admin = await app.SignUpAsync("ada");
        await Choose(admin);
        Tunnel.Say("starting", Own);
        Assert.Equal($"https://{Home}", await PublicUrl(admin));

        Tunnel.Say("on", Own);
        Assert.Equal($"https://{Own}", await PublicUrl(admin));
        Assert.Equal($"https://{Own}", (await admin.GetFromJsonAsync<JsonElement>("/api/sync/reach")).GetProperty("address").GetString());
        // The one the tunnel has is still there to be shown.
        Assert.Equal($"https://{Home}", (await admin.GetFromJsonAsync<JsonElement>("/api/remote-access")).GetProperty("url").GetString());
        Assert.True((await Shown(admin)).GetProperty("opened").GetBoolean());

        Tunnel.Say("missing", Own);
        Assert.Equal($"https://{Home}", await PublicUrl(admin));
        // Which is how one that stopped is told from one still to come.
        Assert.True((await Shown(admin)).GetProperty("opened").GetBoolean());
    }

    [Fact]
    public async Task Whoever_arrives_by_it_is_somebody_from_outside()
    {
        using var app = new TestHost(_config);
        using (var fresh = app.Anonymous()) (await fresh.GetAsync("/api/health")).EnsureSuccessStatusCode();
        var remote = (RemoteAccess)app.Services.GetService(typeof(RemoteAccess))!;
        remote.CarryOwn(Own);

        // Before it's known to work, since the tunnel carries it before it can say so: nobody makes the first account.
        using var stranger = Through(app, Own);
        var setup = await stranger.PostAsJsonAsync("/api/setup",
            new { username = "mallory", displayName = "Mallory", password = TestHost.Password });
        Assert.Equal(HttpStatusCode.Forbidden, setup.StatusCode);

        using var admin = await app.SignUpAsync("ada");
        for (var guess = 0; guess < 12; guess++)
            await stranger.PostAsJsonAsync("/api/session", new { username = "somebody", password = "wrong" });
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await stranger.PostAsJsonAsync("/api/session", new { username = "ada", password = TestHost.Password })).StatusCode);

        // Somebody else there isn't held up by a stranger's guesses, and is given a cookie for https.
        using var person = Through(app, Own, "198.51.100.7");
        var signedIn = await person.PostAsJsonAsync("/api/session", new { username = "ada", password = TestHost.Password });
        signedIn.EnsureSuccessStatusCode();
        Assert.Contains("secure", Assert.Single(signedIn.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Removing_it_stops_it_at_once_and_leaves_the_tunnels_own()
    {
        using var app = new TestHost(_config);
        using var admin = await app.SignUpAsync("ada");
        await Choose(admin);
        Tunnel.Say("on", Own);

        (await admin.DeleteAsync("/api/own-address")).EnsureSuccessStatusCode();
        Assert.Equal([Own, null], Tunnel.Carried);
        Assert.Equal($"https://{Home}", await PublicUrl(admin));
        // What the tunnel was still saying about it is about nothing now.
        Tunnel.Say("on", Own);
        Assert.Equal($"https://{Home}", await PublicUrl(admin));
        using var late = Through(app, Own);
        Assert.Equal(HttpStatusCode.Forbidden, (await late.GetAsync("/api/health")).StatusCode);
        using var other = Through(app, Home);
        (await other.GetAsync("/api/health")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_failed_replacement_keeps_the_old_address_and_its_history()
    {
        using var app = new TestHost(_config);
        using var admin = await app.SignUpAsync("ada");
        await Choose(admin);
        Tunnel.Say("on", Own);

        using (var connection = new ControlDatabase(_config).Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TRIGGER refuse_new_address BEFORE INSERT ON host_settings
                WHEN NEW.key = 'own_address'
                BEGIN SELECT RAISE(ABORT, 'could not save the replacement'); END;
                """;
            command.ExecuteNonQuery();
        }

        using var failure = await admin.PutAsJsonAsync("/api/own-address", new { name = "files.example.com" });
        Assert.False(failure.IsSuccessStatusCode);
        var shown = await Shown(admin);
        Assert.Equal(Own, shown.GetProperty("name").GetString());
        Assert.True(shown.GetProperty("opened").GetBoolean());
        Assert.Equal([Own], Tunnel.Carried);
    }

    [Fact]
    public async Task It_comes_back_with_the_tunnel_and_with_Uncloud()
    {
        using (var app = new TestHost(_config))
        {
            using var admin = await app.SignUpAsync("ada");
            await Choose(admin);
            var first = Tunnel;
            first.Say("on", Own);

            first.Drop();
            await Until(() => Tunnel != first && Tunnel.Carried.Count > 0);
            Assert.Equal([Own], Tunnel.Carried);
            // Not until the new one says so, and never on the old one's word.
            first.Say("on", Own);
            Assert.Equal("checking", (await Shown(admin)).GetProperty("status").GetString());
            Tunnel.Say("on", Own);
            Assert.Equal($"https://{Own}", await PublicUrl(admin));
        }

        _opened.Clear();
        using var again = new TestHost(_config);
        using var back = await again.SignInAsync("ada");
        Assert.Equal([Own], Tunnel.Carried);
        Assert.True((await Shown(back)).GetProperty("opened").GetBoolean());
    }

    [Fact]
    public async Task It_goes_off_with_access_from_anywhere()
    {
        using var app = new TestHost(_config);
        using var admin = await app.SignUpAsync("ada");
        await Choose(admin);
        Tunnel.Say("on", Own);

        await ((RemoteAccess)app.Services.GetService(typeof(RemoteAccess))!).StopAsync();
        using var arriving = Through(app, Own);
        Assert.Equal(HttpStatusCode.Forbidden, (await arriving.GetAsync("/api/health")).StatusCode);
        var shown = await Shown(admin);
        Assert.False(shown.GetProperty("offered").GetBoolean());
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("status").ValueKind);
        // Kept, for when it's turned on again.
        Assert.Equal(Own, shown.GetProperty("name").GetString());
    }

    [Fact]
    public async Task It_is_only_offered_where_the_relay_has_a_place_for_this_home()
    {
        _places.Clear();
        using var app = new TestHost(_config);
        using var admin = await app.SignUpAsync("ada");
        Assert.False((await Shown(admin)).GetProperty("offered").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync("/api/own-address", new { name = Own })).StatusCode);
        Assert.Empty(Tunnel.Carried);
    }

    [Fact]
    public async Task A_temporary_DNS_error_does_not_cache_an_ineligible_home()
    {
        using var app = new TestHost(_config);
        using var admin = await app.SignUpAsync("ada");
        OwnAddress.InDns = _ => throw new SocketException((int)SocketError.TryAgain);
        using var failed = await admin.GetAsync("/api/own-address");
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);

        OwnAddress.InDns = _places.Contains;
        Assert.True((await Shown(admin)).GetProperty("offered").GetBoolean());
    }

    [Fact]
    public async Task Removing_it_asks_nothing_of_DNS_first()
    {
        using (var before = new TestHost(_config))
        {
            using var chooser = await before.SignUpAsync("ada");
            await Choose(chooser);
        }
        // Whoever removes it may be here by it, with only moments left to be answered in.
        using var app = new TestHost(_config);
        using var admin = await app.SignInAsync("ada");
        OwnAddress.InDns = _ => throw new SocketException((int)SocketError.TryAgain);
        using var removed = await admin.DeleteAsync("/api/own-address");
        removed.EnsureSuccessStatusCode();
        var shown = await removed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(shown.GetProperty("offered").GetBoolean());
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("name").ValueKind);
    }

    [Theory]
    [InlineData("203.0.113.7", true)]
    [InlineData("2001:db8::7", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::", false)]
    public void A_record_that_leads_nowhere_is_no_place(string address, bool somewhere) =>
        Assert.Equal(somewhere, OwnAddress.Somewhere(IPAddress.Parse(address)));

    [Fact]
    public async Task Somebody_elses_tunnel_has_none_to_offer()
    {
        Provide("tailscale");
        using var app = new TestHost(_config);
        using var admin = await app.SignUpAsync("ada");
        Assert.False((await Shown(admin)).GetProperty("offered").GetBoolean());
    }

    [Fact]
    public async Task Only_an_administrator_may_see_or_change_it()
    {
        using var app = new TestHost(_config);
        using var admin = await app.SignUpAsync("ada");
        using var member = await app.AddUserAsync(admin, "ben");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/own-address")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync("/api/own-address", new { name = Own })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync("/api/own-address")).StatusCode);
    }

    [Theory]
    [InlineData("cloud.smithfamily.com", "cloud.smithfamily.com", "smithfamily.com")]
    [InlineData("HTTPS://Cloud.Home.SmithFamily.com./files?x=1", "cloud.home.smithfamily.com", "smithfamily.com")]
    [InlineData("cloud.smith.co.uk", "cloud.smith.co.uk", "smith.co.uk")]
    [InlineData("cloud.smith.me.uk", "cloud.smith.me.uk", "smith.me.uk")]
    [InlineData("cloud.smith.me", "cloud.smith.me", "smith.me")]
    [InlineData("cloud.müller.de", "cloud.xn--mller-kva.de", "xn--mller-kva.de")]
    public void An_address_is_read_as_people_type_it(string typed, string name, string bought)
    {
        Assert.Equal(name, OwnAddress.Read(typed));
        Assert.Equal(bought, OwnAddress.Bought(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("cloud")]
    [InlineData("localhost")]
    [InlineData("192.168.1.10")]
    [InlineData("[::1]")]
    [InlineData("cloud smithfamily com")]
    [InlineData("cloud_1.smithfamily.com")]
    [InlineData("-cloud.smithfamily.com")]
    [InlineData("me@cloud.smithfamily.com")]
    [InlineData("cloud..smithfamily.com")]
    [InlineData("smithfamily.com")]
    [InlineData("smith.co.uk")]
    public void Anything_else_is_refused(string? typed) =>
        Assert.Throws<LibraryException>(() => OwnAddress.Read(typed));

    [Fact]
    public async Task Names_that_are_already_somebodys_are_refused()
    {
        using var app = new TestHost(_config);
        using var admin = await app.SignUpAsync("ada");
        foreach (var name in new[] { "other.tail9f3a.ts.net", Home, "a.go.uncloud.life", Value })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/own-address", new { name })).StatusCode);
        Assert.Empty(Tunnel.Carried);
    }

    [Fact]
    public async Task The_tunnel_program_is_asked_and_heard_a_line_at_a_time()
    {
        if (OperatingSystem.IsWindows()) return;
        var script = Path.Combine(_temporary, "tunnel.sh");
        File.WriteAllText(script, """
            echo "uncloud-tunnel: url=https://home.tail9f3a.ts.net"
            while read what name; do
              if [ "$what" = check ]; then echo "uncloud-tunnel: domain=on $last"; else last=$name; echo "uncloud-tunnel: domain=missing $name"; fi
            done
            """);
        await using var tunnel = new ProcessTunnel(new RemoteAccessOptions(RemoteAccessProvider.Builtin, null, null, "/bin/sh", $"\"{script}\"",
            _temporary, TimeSpan.FromSeconds(10)), NullLogger.Instance);
        var said = new ConcurrentQueue<OwnAddressState>();
        tunnel.OwnReported = said.Enqueue;
        Assert.Equal(Home, await tunnel.OpenAsync(5210, _ => { }, CancellationToken.None));
        tunnel.CarryOwn(Own);
        tunnel.CheckOwn();
        await Until(() => said.Count == 2);
        Assert.Equal([new(Own, "missing"), new(Own, "on")], said);
        await tunnel.DisposeAsync();
        tunnel.CarryOwn(null); // Gone, which is no trouble to anybody.
    }

    private static async Task Until(Func<bool> so)
    {
        for (var tries = 0; !so(); tries++)
        {
            Assert.True(tries < 400, "It never happened.");
            await Task.Delay(50);
        }
    }

    public void Dispose()
    {
        RemoteAccess.Override = null;
        OwnAddress.InDns = null;
        try { Directory.Delete(_temporary, true); } catch (IOException) { }
    }

    private sealed class StandIn : ITunnel
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<string?> _carried = new();

        public IReadOnlyCollection<string?> Carried => _carried;
        public int Checked { get; private set; }
        public Task Closed => _closed.Task;
        public Action<OwnAddressState>? OwnReported { get; set; }

        public Task<string> OpenAsync(int port, Action<Consent> asked, CancellationToken cancellationToken) => Task.FromResult(Home);
        public void CarryOwn(string? name) => _carried.Enqueue(name);
        public void CheckOwn() => Checked++;
        public void Say(string status, string name) => OwnReported?.Invoke(new OwnAddressState(name, status));
        public void Drop() => _closed.TrySetResult();
        public ValueTask DisposeAsync() { Drop(); return ValueTask.CompletedTask; }
    }
}
