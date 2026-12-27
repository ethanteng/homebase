using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core.Calendar;
using Microsoft.Extensions.DependencyInjection;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// Signing in through Google from wherever the person is: pasted, caught on the host, or from the iPhone app. Nobody
/// finishes a sign-in but whoever started it, each token is refreshed as the app it was given to, and one Google ends
/// says so and can be connected again.
/// </summary>
public sealed class CalendarGoogleTests : IAsyncDisposable
{
    private readonly CalendarHousehold _home = new();

    public CalendarGoogleTests()
    {
        _home.Google.Add(_home.Google.Address, "Me", primary: true)
            .Put("one", TestGoogle.At("2026-12-14T09:00:00-08:00"), TestGoogle.At("2026-12-14T10:00:00-08:00"), "Planning");
        _home.Google.Add("holidays@group.v.calendar.google.com", "Holidays", role: "reader", refusesTokens: true)
            .Put("xmas", TestGoogle.Day("2026-12-25"), TestGoogle.Day("2026-12-26"), "Christmas Day");
        _home.Google.Add("old@group.calendar.google.com", "Old", selected: false);
        _home.Google.Add("busy@example.com", "Only busy times", role: "freeBusyReader");
    }

    public ValueTask DisposeAsync() => _home.DisposeAsync();

    private static async Task<JsonElement> StartAsync(HttpClient client, string? app = null) =>
        await Ok(await client.PostAsJsonAsync("/api/calendar/accounts/google", new { app }));

    private static Task<HttpResponseMessage> FinishAsync(HttpClient client, string? address, string? state = null) =>
        client.PostAsJsonAsync("/api/calendar/accounts/google/finish", new { address, state });

    private static async Task<JsonElement[]> AccountsAsync(HttpClient client) => [.. (await GetAsync(client, "accounts")).EnumerateArray()];

    private static string Page(JsonElement start) => start.GetProperty("url").GetString()!;

    [Fact]
    public async Task Pasting_the_address_the_browser_was_left_on_connects_the_account()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var google = (await GetAsync(owner, "providers")).EnumerateArray().Single(provider => provider.GetProperty("id").GetString() == "google");
        Assert.True(google.GetProperty("ready").GetBoolean());
        Assert.Equal(["desktop", "ios"], google.GetProperty("apps").EnumerateArray().Select(app => app.GetString()));

        var start = await StartAsync(owner);
        Assert.StartsWith("http://127.0.0.1:5210/", start.GetProperty("redirect").GetString());
        var asked = TestGoogle.Form(new Uri(Page(start)).Query.TrimStart('?'));
        Assert.Equal((TestGoogle.DesktopId, $"{TestGoogle.Read} {TestGoogle.Write}"), (asked["client_id"], asked["scope"]));
        Assert.Equal(start.GetProperty("state").GetString(), asked["state"]);

        var address = _home.Google.Approve(Page(start));
        var account = await Ok(await FinishAsync(owner, $"  {address}#  "));
        var id = account.GetProperty("id").GetString()!;
        await PassAsync(host, id, 1);

        Assert.Equal(_home.Google.Address, account.GetProperty("address").GetString());
        Assert.Equal(["2026-12-14T17:00:00Z Planning", "2026-12-25 Christmas Day"], await ScheduleAsync(owner, "2026-12-01", "2026-12-31"));
        var calendars = await CalendarsAsync(owner);
        Assert.Equal(["Holidays", "Me", "Old"], calendars.Keys.Order());
        bool Is(string calendar, string what) => calendars[calendar].GetProperty(what).GetBoolean();
        Assert.True(Is("Me", "busy") && Is("Me", "main") && Is("Me", "writable") && Is("Me", "shown"));
        Assert.False(Is("Holidays", "busy") || Is("Holidays", "writable"));
        // Unticked in Google Calendar, it starts out unticked here.
        Assert.False(Is("Old", "shown"));

        // Finished, the same paste sent twice is the same account, and the code isn't spent again.
        Assert.Equal(id, (await Ok(await FinishAsync(owner, address))).GetProperty("id").GetString());
        Assert.Single(_home.Internet.Requests, request => request.Path == "/token" && request.Body.Contains("authorization_code"));
        Assert.Empty(_home.Google.Revoked);
    }

    [Fact]
    public async Task Pasting_the_wrong_thing_says_so_and_can_be_put_right()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var start = await StartAsync(owner);
        var address = _home.Google.Approve(Page(start));

        Assert.Contains("127.0.0.1", await ProblemAsync(await FinishAsync(owner, "https://uncloud.life/")));
        Assert.Contains("127.0.0.1", await ProblemAsync(await FinishAsync(owner, "")));
        Assert.Contains("didn’t allow it", await ProblemAsync(await FinishAsync(owner, $"http://127.0.0.1:5210/?error=access_denied&state={start.GetProperty("state").GetString()}")));
        // Cut short, Google doesn't take the code; the whole of it, pasted after, is fine.
        Assert.Contains("Copy the whole address", await ProblemAsync(await FinishAsync(owner, address[..(address.IndexOf("&scope", StringComparison.Ordinal) - 2)])));
        // Or only the code, for the sign-in started last.
        await Ok(await FinishAsync(owner, Uri.UnescapeDataString(address.Split("code=")[1].Split('&')[0])));
        Assert.Single(await AccountsAsync(owner));
    }

    [Fact]
    public async Task A_sign_in_is_nobody_elses_to_finish_and_doesnt_last()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var address = _home.Google.Approve(Page(await StartAsync(owner)));

        Assert.Contains("from a different one", await ProblemAsync(await FinishAsync(member, address)));
        _home.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Contains("expired", await ProblemAsync(await FinishAsync(owner, address)));
        Assert.DoesNotContain(_home.Internet.Requests, request => request.Path == "/token");
    }

    [Fact]
    public async Task The_page_waiting_hears_when_its_sign_in_is_finished_somewhere_else()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var start = await StartAsync(owner);
        var waiting = $"accounts/google/{start.GetProperty("state").GetString()}";
        Assert.Equal(JsonValueKind.Null, (await GetAsync(owner, waiting)).GetProperty("account").ValueKind);

        // Nobody else is told how it's going, nor whether there is one.
        Assert.Contains("expired", await ProblemAsync(await member.GetAsync("/api/calendar/" + waiting), HttpStatusCode.NotFound));
        Assert.Contains("expired", await ProblemAsync(await owner.GetAsync("/api/calendar/accounts/google/nonsense"), HttpStatusCode.NotFound));

        await Ok(await FinishAsync(owner, _home.Google.Approve(Page(start))));
        Assert.Equal(_home.Google.Address, (await GetAsync(owner, waiting)).GetProperty("account").GetProperty("address").GetString());

        var late = await StartAsync(owner);
        _home.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.Contains("expired", await ProblemAsync(
            await owner.GetAsync($"/api/calendar/accounts/google/{late.GetProperty("state").GetString()}"), HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task Caught_on_the_host_it_finishes_for_the_person_who_started_it_where_they_started_it()
    {
        await using var host = _home.Host();
        await _home.OwnerAsync(host);
        // Uncloud open at localhost, where the session is.
        using var browser = host.NotFollowingRedirects();
        (await browser.PostAsJsonAsync("/api/session", new { username = "owner", password = TestHost.Password })).EnsureSuccessStatusCode();
        var caught = new Uri(_home.Google.Approve(Page(await StartAsync(browser)))).PathAndQuery;

        // Google sends the browser to 127.0.0.1, which has no session: it's taken back to where it started.
        using var google = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1" + caught);
        google.Headers.Add("Sec-Fetch-Site", "cross-site");
        using var stranger = host.NotFollowingRedirects();
        var back = await stranger.SendAsync(google);
        Assert.Equal("http://localhost" + caught, back.Headers.Location!.AbsoluteUri);
        Assert.DoesNotContain(_home.Internet.Requests, request => request.Path == "/token");

        // Without a session there either, nothing is connected: approving somebody else's sign-in gives them nothing.
        Assert.EndsWith("/?calendar=failed", (await stranger.GetAsync("http://localhost" + caught)).Headers.Location!.ToString());
        Assert.Empty(await AccountsAsync(browser));

        var connected = (await browser.GetAsync("http://localhost" + caught)).Headers.Location;
        var account = Assert.Single(await AccountsAsync(browser));
        Assert.EndsWith($"/?calendar=connected&calendarAccount={account.GetProperty("id").GetString()}", connected!.ToString());
        // Reopening the same callback returns the same result without using the code twice.
        Assert.Equal(connected, (await browser.GetAsync("http://localhost" + caught)).Headers.Location);
        var reconnect = new Uri(_home.Google.Approve(Page(await StartAsync(browser)))).PathAndQuery;
        Assert.EndsWith("/?calendar=connected", (await browser.GetAsync("http://localhost" + reconnect)).Headers.Location!.ToString());
        Assert.Equal(account.GetProperty("id").GetString(), Assert.Single(await AccountsAsync(browser)).GetProperty("id").GetString());
        Assert.EndsWith("/?calendar=expired", (await browser.GetAsync("/api/calendar/accounts/google/return?state=made-up&code=4/0A")).Headers.Location!.ToString());
        var start = await StartAsync(browser);
        Assert.EndsWith("/?calendar=denied", (await browser.GetAsync(
            $"/api/calendar/accounts/google/return?error=access_denied&state={start.GetProperty("state").GetString()}")).Headers.Location!.ToString());
    }

    [Fact]
    public async Task Each_account_is_refreshed_as_the_app_it_signed_in_through()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var start = await StartAsync(owner, "ios");
        Assert.Equal("com.googleusercontent.apps.1234-iphone:/oauth2redirect", start.GetProperty("redirect").GetString());
        var id = (await Ok(await FinishAsync(owner, _home.Google.Approve(Page(start))))).GetProperty("id").GetString()!;
        await PassAsync(host, id, 1);

        // An access token lasts an hour, and is asked for again when it's nearly up, or when Google stops taking it early.
        var refreshes = _home.Google.Refreshes;
        await LookAsync(host, id);
        Assert.Equal(refreshes, _home.Google.Refreshes);
        _home.Clock.Advance(TimeSpan.FromMinutes(56));
        await LookAsync(host, id);
        Assert.Equal(refreshes + 1, _home.Google.Refreshes);
        _home.Google.ExpireAccess();
        await LookAsync(host, id);
        Assert.Equal(refreshes + 2, _home.Google.Refreshes);
        Assert.Equal(0, host.Services.GetRequiredService<CalendarEngine>().Status(id)!.Failures);
    }

    [Fact]
    public async Task Boxes_left_unticked_are_said_and_the_sign_in_isnt_kept()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var address = _home.Google.Approve(Page(await StartAsync(owner)), TestGoogle.Write);

        Assert.Contains("boxes for your calendars checked", await ProblemAsync(await FinishAsync(owner, address)));
        Assert.Single(_home.Google.Revoked);
        Assert.Empty(await AccountsAsync(owner));
    }

    [Fact]
    public async Task A_sign_in_Google_has_ended_stops_until_its_connected_again_and_keeps_everything()
    {
        var id = "";
        await using (var host = _home.Host())
        {
            var owner = await _home.OwnerAsync(host);
            id = await _home.ConnectGoogleAsync(host, owner);
            var calendar = (await CalendarsAsync(owner))["Me"].GetProperty("id").GetInt64();
            await Ok(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{calendar}", new { color = "pink" }));

            _home.Google.EndAccess();
            _home.Clock.Advance(TimeSpan.FromHours(1));
            var engine = host.Services.GetRequiredService<CalendarEngine>();
            engine.Poke(id);
            await Until(() => engine.Status(id)!.State == CalendarCopyState.SignIn, () => engine.Status(id)!.State.ToString());
            var copy = Assert.Single(await AccountsAsync(owner)).GetProperty("copy");
            Assert.Equal("signin", copy.GetProperty("state").GetString());
            Assert.Contains("Connect it again", copy.GetProperty("problem").GetString());
            // What was copied is still there to read.
            Assert.Equal(2, (await ScheduleAsync(owner, "2026-12-01", "2026-12-31")).Length);
        }

        // Started again, the host remembers, and doesn't go on asking Google.
        var asked = _home.Internet.Requests.Count;
        await using (var host = _home.Host())
        {
            var owner = await host.SignInAsync("owner");
            Assert.Equal("signin", Assert.Single(await AccountsAsync(owner)).GetProperty("copy").GetProperty("state").GetString());
            Assert.Equal(asked, _home.Internet.Requests.Count);

            // Connected again, from the phone this time, it's the same account with the same choices.
            Assert.Equal(id, await _home.ConnectGoogleAsync(host, owner, "ios"));
            Assert.Equal("current", Assert.Single(await AccountsAsync(owner)).GetProperty("copy").GetProperty("state").GetString());
            Assert.Equal("pink", (await CalendarsAsync(owner))["Me"].GetProperty("color").GetString());
        }
    }

    [Fact]
    public async Task Disconnecting_takes_back_the_sign_in_unless_somebody_else_here_uses_it()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var mine = await _home.ConnectGoogleAsync(host, owner);
        var theirs = await _home.ConnectGoogleAsync(host, member);

        // Google takes back every sign-in to an account at once, which would end the other person's.
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{mine}"));
        Assert.Empty(_home.Google.Revoked);
        await LookAsync(host, theirs);
        await Ok(await member.DeleteAsync($"/api/calendar/accounts/{theirs}"));
        Assert.Single(_home.Google.Revoked);
    }

    [Fact]
    public async Task A_copy_of_Uncloud_without_its_Google_app_says_so()
    {
        await using var host = _home.Host(new GoogleApps(null, null, null));
        var owner = await _home.OwnerAsync(host);

        var google = (await GetAsync(owner, "providers")).EnumerateArray().Single(provider => provider.GetProperty("id").GetString() == "google");
        Assert.False(google.GetProperty("ready").GetBoolean());
        Assert.Contains("built without its Google app", await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/accounts/google", new { }), HttpStatusCode.Conflict));
        // An ID without its secret is no use, nor one that isn't an ID.
        Assert.Empty(new GoogleApps(TestGoogle.DesktopId, null, "nonsense").Kinds);
    }

    [Fact]
    public async Task Configuration_gives_the_host_its_Google_apps()
    {
        await using var host = new TestHost(_home.Config, settings: new Dictionary<string, string?>
        {
            ["Homebase:Calendar:Google:DesktopId"] = TestGoogle.DesktopId,
            ["Homebase:Calendar:Google:DesktopSecret"] = TestGoogle.DesktopSecret,
            ["Homebase:Calendar:Google:IosId"] = TestGoogle.IosId,
        });
        Assert.Equal(new GoogleApps(TestGoogle.DesktopId, TestGoogle.DesktopSecret, TestGoogle.IosId), host.Services.GetRequiredService<CalendarOptions>().Google);
    }
}
