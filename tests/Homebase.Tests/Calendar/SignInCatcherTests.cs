using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Uncloud.Desktop;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// The Uncloud app on somebody's computer catching a browser back from Google (docs/calendar.md, The Uncloud app catching
/// it): only while the person it was added for is signing in, only on 127.0.0.1, only to send it on to the host, where
/// the sign-in is finished in the session of whoever started it or not at all.
/// </summary>
public sealed class SignInCatcherTests : IAsyncDisposable
{
    private readonly CalendarHousehold _home = new();
    private readonly int _port = FreePort();
    private readonly HttpClient _google = new(new HttpClientHandler { AllowAutoRedirect = false });

    public SignInCatcherTests() => _home.Google.Add(_home.Google.Address, "Me", primary: true);

    public async ValueTask DisposeAsync()
    {
        _google.Dispose();
        await _home.DisposeAsync();
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private string Redirect => $"http://127.0.0.1:{_port}{SignInCatcher.ReturnPath}";

    private static SignInCatcher Catcher(Uri host, WhereSignInsReturn ask) =>
        new(host, ask, NullLogger.Instance) { AgainAfter = TimeSpan.FromMilliseconds(20), AgainAtMost = TimeSpan.FromMilliseconds(50) };

    /// <summary>A host that says what it's told to, and otherwise keeps the app waiting, as a real one does.</summary>
    private sealed class Says
    {
        private readonly SemaphoreSlim _said = new(0);
        private string? _redirect;

        public void Now(string? redirect)
        {
            _redirect = redirect;
            _said.Release();
        }

        public async Task<string?> AskAsync(string? listening, CancellationToken cancellationToken)
        {
            while (_redirect == listening) await _said.WaitAsync(cancellationToken);
            return _redirect;
        }
    }

    private async Task<bool> AnswersAsync()
    {
        try
        {
            using var answer = await _google.GetAsync(Redirect);
            return true;
        }
        // Met as it's closing, a connection can be gone before it's looked at, which comes as the socket's own error.
        catch (Exception error) when (error is HttpRequestException or SocketException or IOException) { return false; }
    }

    private async Task UntilAsync(bool answers)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(20);
        while (await AnswersAsync() != answers)
        {
            Assert.True(DateTime.UtcNow < giveUp, answers ? "Nothing is listening." : "Something is still listening.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_sign_in_started_on_a_computer_with_the_app_is_finished_with_nothing_to_paste()
    {
        var syncthing = new FakeSyncthing();
        await using var host = _home.Host(settings: new Dictionary<string, string?> { ["Homebase:Port"] = _port.ToString() }, syncthing: syncthing);
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);

        // The owner's laptop, added to their account.
        var code = (await Ok(await owner.PostAsync("/api/sync/pairing-codes", null))).GetProperty("code").GetString()!;
        var laptop = SyncthingIdentity.Ed25519();
        using var app = host.CreateClient();
        var address = PairingLink.ParseAddress(app.BaseAddress!.ToString());
        var client = new PairingClient(app);
        var paired = await client.PairAsync(PairingLink.From(address.ToString(), code), laptop.DeviceId, "Laptop", CancellationToken.None);
        Task<string?> Ask(string? listening, TimeSpan wait, CancellationToken cancellationToken, SyncthingIdentity? computer = null) =>
            client.SignInsAsync(address, paired.HostDeviceId, (computer ?? laptop).Certificate, (computer ?? laptop).Key, listening, wait, cancellationToken);

        // It's told of nobody's sign-ins but its own person's, and a computer this host doesn't have is told nothing.
        await Ok(await member.PostAsJsonAsync("/api/calendar/accounts/google", new { }));
        Assert.Null(await Ask(null, TimeSpan.Zero, CancellationToken.None));
        Assert.Equal(HttpStatusCode.NotFound,
            (await Assert.ThrowsAsync<PairingExpiredException>(() => Ask(null, TimeSpan.Zero, CancellationToken.None, SyncthingIdentity.Ed25519()))).Status);

        await using var catcher = Catcher(address, (listening, cancellationToken) => Ask(listening, TimeSpan.FromSeconds(20), cancellationToken));
        catcher.Start();
        using var browser = host.NotFollowingRedirects();
        (await browser.PostAsJsonAsync("/api/session", new { username = "owner", password = TestHost.Password })).EnsureSuccessStatusCode();
        var start = await Ok(await browser.PostAsJsonAsync("/api/calendar/accounts/google", new { }));
        Assert.Equal(Redirect, start.GetProperty("redirect").GetString());
        await UntilAsync(answers: true);

        // Google sends the browser to 127.0.0.1 on this computer, the app sends it on to the host, and it's finished there.
        var back = _home.Google.Approve(start.GetProperty("url").GetString()!);
        using var caught = await _google.GetAsync(back);
        Assert.Equal(HttpStatusCode.Redirect, caught.StatusCode);
        Assert.Equal(new Uri(address, new Uri(back).PathAndQuery).AbsoluteUri, caught.Headers.Location!.AbsoluteUri);
        Assert.DoesNotContain(_home.Internet.Requests, request => request.Path == "/token");
        // Followed by somebody else's browser, it connects nothing.
        using var stranger = host.NotFollowingRedirects();
        Assert.EndsWith("/?calendar=failed", (await stranger.GetAsync(caught.Headers.Location)).Headers.Location!.ToString());
        var connected = (await browser.GetAsync(caught.Headers.Location)).Headers.Location;
        var account = (await GetAsync(browser, "accounts"))[0];
        Assert.EndsWith($"/?calendar=connected&calendarAccount={account.GetProperty("id").GetString()}", connected!.ToString());
        Assert.Equal(_home.Google.Address, account.GetProperty("address").GetString());

        // Finished, there's nothing to listen for.
        await UntilAsync(answers: false);
    }

    [Fact]
    public async Task It_listens_only_while_the_host_says_and_sends_a_browser_nowhere_but_there()
    {
        var says = new Says();
        await using var catcher = Catcher(new Uri("https://home.example"), says.AskAsync);
        catcher.Start();
        Assert.False(await AnswersAsync());

        says.Now(Redirect);
        await UntilAsync(answers: true);
        using var caught = await _google.GetAsync($"{Redirect}?state=s&code=4%2F0A&next=https%3A%2F%2Felsewhere.example");
        Assert.Equal($"https://home.example{SignInCatcher.ReturnPath}?state=s&code=4%2F0A&next=https%3A%2F%2Felsewhere.example",
            caught.Headers.Location!.AbsoluteUri);
        Assert.True(caught.Headers.CacheControl!.NoStore);

        // Anything else asked of it, it isn't there for: another path, another way of asking, or a name pointed at this computer.
        async Task<HttpStatusCode> AskedAsync(HttpMethod method, string url, string? name = null)
        {
            using var request = new HttpRequestMessage(method, url);
            if (name is not null) request.Headers.Host = name;
            using var answer = await _google.SendAsync(request);
            Assert.Null(answer.Headers.Location);
            return answer.StatusCode;
        }
        var query = $"{Redirect}?state=s";
        Assert.Equal(HttpStatusCode.NotFound, await AskedAsync(HttpMethod.Get, $"http://127.0.0.1:{_port}/?state=s"));
        Assert.Equal(HttpStatusCode.NotFound, await AskedAsync(HttpMethod.Get, Redirect));
        Assert.Equal(HttpStatusCode.NotFound, await AskedAsync(HttpMethod.Post, query));
        Assert.Equal(HttpStatusCode.NotFound, await AskedAsync(HttpMethod.Get, query, $"elsewhere.example:{_port}"));
        Assert.Equal(HttpStatusCode.RequestUriTooLong, await AskedAsync(HttpMethod.Get, $"{query}&long={new string('x', 8 * 1024)}"));

        says.Now(null);
        await UntilAsync(answers: false);
    }

    [Fact]
    public async Task A_port_something_else_has_is_left_to_it_and_the_next_sign_in_is_still_caught()
    {
        var says = new Says();
        var taken = new TcpListener(IPAddress.Loopback, _port);
        taken.Start();
        await using var catcher = Catcher(new Uri("https://home.example"), says.AskAsync);
        catcher.Start();
        says.Now(Redirect);
        await Until(() => catcher.Listening == Redirect, () => "The app never heard.");
        says.Now(null);
        await Until(() => catcher.Listening is null, () => "The app never heard.");
        taken.Stop();
        says.Now(Redirect);
        await UntilAsync(answers: true);
    }

    [Fact]
    public async Task A_host_out_of_reach_is_asked_again_and_one_that_cant_say_is_left_alone()
    {
        var asked = 0;
        await using (var catcher = Catcher(new Uri("https://home.example"), (_, _) =>
            Interlocked.Increment(ref asked) switch
            {
                1 => throw new PairingException("Couldn’t reach Uncloud."),
                // A page that isn't the host's, as a network that wants signing in to first gives.
                2 => throw new JsonException("'<' is an invalid start of a value."),
                3 => throw new TaskCanceledException("Too long."),
                _ => Task.FromResult<string?>(Redirect),
            }))
        {
            catcher.Start();
            await UntilAsync(answers: true);
        }
        Assert.False(await AnswersAsync());

        asked = 0;
        await using var older = Catcher(new Uri("https://home.example"), (_, _) =>
        {
            Interlocked.Increment(ref asked);
            throw new PairingException("Sign in to Uncloud to continue.", HttpStatusCode.Unauthorized);
        });
        older.Start();
        await Task.Delay(300);
        Assert.Equal(1, asked);
    }

    [Theory]
    [InlineData("http://127.0.0.1:5210/api/calendar/accounts/google/return", 5210)]
    [InlineData("http://127.0.0.1:80/api/calendar/accounts/google/return", null)]
    [InlineData("https://127.0.0.1:5210/api/calendar/accounts/google/return", null)]
    [InlineData("http://0.0.0.0:5210/api/calendar/accounts/google/return", null)]
    [InlineData("http://192.168.1.5:5210/api/calendar/accounts/google/return", null)]
    [InlineData("http://localhost:5210/api/calendar/accounts/google/return", null)]
    [InlineData("http://127.0.0.1:5210/", null)]
    [InlineData("http://127.0.0.1:5210/api/calendar/accounts/google/return?next=1", null)]
    [InlineData("nonsense", null)]
    public void It_listens_at_nothing_but_the_way_back_on_this_computer(string redirect, int? port) =>
        Assert.Equal(port, SignInCatcher.PortOf(redirect));
}
