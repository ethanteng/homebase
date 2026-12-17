using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Calendar;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// Connecting calendars by CalDAV and by link: found before anything is kept, a refusal said in words somebody can act
/// on, what unlocks them sealed for one person and one account, and nobody seeing anybody else's.
/// </summary>
public sealed class CalendarAccountTests : IAsyncDisposable
{
    private readonly CalendarHousehold _home = new();

    public CalendarAccountTests()
    {
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("a.ics", TestCalDav.Event("a", ":20261214T170000Z", "Dentist"));
        _home.Other.Calendars["work"] = new TestDavCalendar("Work");
    }

    public ValueTask DisposeAsync() => _home.DisposeAsync();

    private static async Task<JsonElement[]> AccountsAsync(HttpClient client) => [.. (await GetAsync(client, "accounts")).EnumerateArray()];

    [Fact]
    public async Task An_iCloud_account_is_found_from_its_address_wherever_its_calendars_are()
    {
        _home.Dav.Calendars["team"] = new TestDavCalendar("Team") { Owner = "/999/principal/", ReadOnly = true };
        _home.Dav.Calendars["tasks"] = new TestDavCalendar("Reminders") { Components = "VTODO" };
        _home.Dav.Calendars["holidays"] = new TestDavCalendar("Holidays") { Subscribed = true };
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);

        var id = await ConnectAsync(host, owner, _home.ICloud());

        var account = Assert.Single(await AccountsAsync(owner));
        Assert.Equal(id, account.GetProperty("id").GetString());
        Assert.Equal("icloud", account.GetProperty("provider").GetString());
        Assert.Equal(_home.Dav.Address, account.GetProperty("address").GetString());
        Assert.Equal("current", account.GetProperty("copy").GetProperty("state").GetString());
        Assert.Equal(1, account.GetProperty("copy").GetProperty("events").GetInt32());
        Assert.DoesNotContain("password", account.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // Only calendars with events, the person's own busy and somebody else's not, each marked differently.
        var calendars = await CalendarsAsync(owner);
        Assert.Equal(["Home", "Team"], calendars.Keys.Order());
        Assert.True(calendars["Home"].GetProperty("busy").GetBoolean());
        Assert.True(calendars["Home"].GetProperty("writable").GetBoolean());
        Assert.False(calendars["Team"].GetProperty("busy").GetBoolean());
        Assert.False(calendars["Team"].GetProperty("writable").GetBoolean());
        Assert.True(calendars["Team"].GetProperty("shown").GetBoolean());
        Assert.Equal(2, calendars.Values.Select(calendar => calendar.GetProperty("color").GetString()).Distinct().Count());

        // It only ever read.
        Assert.All(_home.Internet.Requests, request => Assert.Contains(request.Method, new[] { "GET", "PROPFIND", "REPORT" }));
        Assert.Contains("already connected", await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/accounts", _home.ICloud()), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task What_unlocks_an_account_is_kept_sealed_for_that_person_and_that_account()
    {
        const string link = "https://calendar.proton.me/api/calendar/v1/url/secret-link/calendar.ics?CacheKey=k&PassphraseKey=p";
        _home.Links.Set(link, TestCalDav.Event("p", ":20261214T170000Z", "Lunch"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var icloud = await ConnectAsync(host, owner, _home.ICloud());
        await ConnectAsync(host, owner, new { link });

        // Nowhere on the disk, the person's own copy included, nor in any answer.
        foreach (var file in Directory.EnumerateFiles(_home.Config).Concat(Directory.EnumerateFiles(_home.Files, "*", SearchOption.AllDirectories)))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var read = new MemoryStream();
            await stream.CopyToAsync(read);
            var text = Encoding.UTF8.GetString(read.ToArray());
            Assert.DoesNotContain(_home.Dav.Password, text);
            Assert.DoesNotContain("secret-link", text);
        }
        Assert.DoesNotContain("secret-link", (await GetAsync(owner, "accounts")).GetRawText() + (await GetAsync(owner, "calendars")).GetRawText());

        // Moved to somebody else's row, it doesn't open.
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var memberId = Path.GetFileName(await TestHost.UserRootAsync(member));
        using (var connection = host.Services.GetRequiredService<ControlDatabase>().Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE calendar_accounts SET user_id = $user WHERE id = $id";
            command.Parameters.AddWithValue("$user", memberId);
            command.Parameters.AddWithValue("$id", icloud);
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        var accounts = host.Services.GetRequiredService<CalendarAccountStore>();
        Assert.Null(accounts.Secret(accounts.Find(memberId, icloud)!));
    }

    [Fact]
    public async Task A_refusal_is_said_in_words_and_keeps_nothing()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        async Task<string> Refused(object request) => await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/accounts", request), HttpStatusCode.BadRequest);

        Assert.Contains("app-specific password", await Refused(_home.ICloud("my usual one")));
        Assert.Contains("email address", await Refused(new { address = "someone", password = "x" }));
        Assert.Contains("password", await Refused(new { address = _home.Dav.Address, password = " " }));
        Assert.Contains("which calendar service example.com uses", await Refused(new { address = "me@example.com", password = "x" }));
        Assert.Contains("signing in with Google", await Refused(new { address = "me@gmail.com", password = "x" }));
        Assert.Contains("Share with anyone", await Refused(new { address = "me@proton.me", password = "x" }));
        Assert.Contains("https://", await Refused(new { address = "me@example.com", password = "x", server = "http://dav.example.com" }));
        Assert.Contains("couldn’t find nowhere.example.com", await Refused(new { address = "me@example.com", password = "x", server = "nowhere.example.com" }));

        _home.Dav.Calendars.Clear();
        Assert.Contains("aren’t any calendars", await Refused(_home.ICloud()));
        Assert.Empty(await AccountsAsync(owner));
    }

    [Theory]
    [InlineData("caldav.icloud.com", null)]
    [InlineData("https://caldav.icloud.com/", "custom")]
    [InlineData("caldav.icloud.com", "icloud")]
    // The server its account is on today, which iCloud can change: it's found from the start each time.
    [InlineData("p52-caldav.icloud.com", null)]
    public async Task A_service_Uncloud_knows_is_that_service_when_its_server_is_typed_in(string server, string? provider)
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);

        await ConnectAsync(host, owner, new { address = _home.Dav.Address, password = _home.Dav.Password, server, provider });

        Assert.Equal("icloud", Assert.Single(await AccountsAsync(owner)).GetProperty("provider").GetString());
        Assert.Equal(["Home"], (await CalendarsAsync(owner)).Keys);
        // And the same one, however it's connected.
        Assert.Contains("already connected", await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/accounts", _home.ICloud())));
        Assert.Equal("zoho", CalendarProviders.At(new Uri("https://calendar.zoho.com/"))!.Id);
        Assert.Null(CalendarProviders.At(new Uri("https://calendar.zoho.eu/")));
        Assert.Null(CalendarProviders.At(new Uri("https://p52-caldav.icloud.com.example.com/")));
    }

    [Fact]
    public async Task Something_the_server_cant_describe_doesnt_stop_an_account_connecting()
    {
        _home.Dav.Calendars["odd"] = new TestDavCalendar("Odd") { ResourceTypeForbidden = true };
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);

        await ConnectAsync(host, owner, _home.ICloud());
        Assert.Equal(["Home"], (await CalendarsAsync(owner)).Keys);

        // But with nothing else there, it isn't said that there are no calendars.
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        lock (_home.Dav) _home.Dav.Calendars.Remove("home");
        Assert.Contains("couldn’t list your calendars just now", await ProblemAsync(await member.PostAsJsonAsync("/api/calendar/accounts", _home.ICloud())));
    }

    [Fact]
    public async Task A_server_typed_in_is_looked_through_for_calendars()
    {
        _home.Other.WellKnown = "/principal";
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);

        // However much of its address was typed.
        await ConnectAsync(host, owner, new { address = "someone@example.com", username = _home.Other.Address, password = _home.Other.Password, server = "dav.example.com" });

        var account = Assert.Single(await AccountsAsync(owner));
        Assert.Equal("custom", account.GetProperty("provider").GetString());
        Assert.Equal(["Work"], (await CalendarsAsync(owner)).Keys);
    }

    [Theory]
    [InlineData("https://caldav.icloud.com/", false)]
    [InlineData("https://other.example.com/", false)]
    [InlineData("https://dav.example.com:8443/", false)]
    [InlineData("https://other.example.com/", true)]
    public async Task A_custom_server_only_gets_a_password_on_its_configured_origin(string other, bool discovery)
    {
        if (discovery)
            _home.Other.Instead = request => request.Path == "/" ? TestInternet.Text($"""
                <d:multistatus xmlns:d="DAV:"><d:response><d:href>/</d:href><d:propstat><d:prop>
                <d:current-user-principal><d:href>{other}</d:href></d:current-user-principal>
                </d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response></d:multistatus>
                """, "application/xml", HttpStatusCode.MultiStatus) : null;
        else _home.Other.WellKnown = other;
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);

        var response = await owner.PostAsJsonAsync("/api/calendar/accounts", new { address = _home.Other.Address, password = _home.Other.Password, server = "https://dav.example.com" });

        Assert.Contains($"another site, {new Uri(other).Authority}", await ProblemAsync(response));
        Assert.All(_home.Internet.Requests, request => Assert.Equal("dav.example.com", request.Url.Authority));
    }

    [Theory]
    [InlineData("https://www.icloud.com/")]
    [InlineData("https://p-caldav.icloud.com/")]
    [InlineData("https://p52-caldav.icloud.com.example.com/")]
    [InlineData("https://p52-caldav.icloud.com:8443/")]
    public async Task An_iCloud_password_is_only_forwarded_to_known_caldav_origins(string other)
    {
        _home.Dav.WellKnown = other;
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);

        var response = await owner.PostAsJsonAsync("/api/calendar/accounts", _home.ICloud());

        Assert.Contains($"another site, {new Uri(other).Authority}", await ProblemAsync(response));
        Assert.All(_home.Internet.Requests, request => Assert.Equal("caldav.icloud.com", request.Url.Authority));
    }

    [Theory]
    [InlineData("https://localhost:5210/calendar.ics")]
    [InlineData("https://127.0.0.1/calendar.ics")]
    [InlineData("https://[::1]/calendar.ics")]
    [InlineData("https://0.0.0.0/calendar.ics")]
    public async Task The_host_is_never_asked_for_anything_itself(string link)
    {
        // With no stand-in for the internet: this is the real check, of where a name leads.
        using var http = new CalendarHttp(new CalendarOptions());
        var refused = await Assert.ThrowsAsync<LibraryException>(() => CalendarLink.ReadAsync(http, new Uri(link), null, null, CancellationToken.None));
        Assert.Equal("calendar_server", refused.Code);
    }

    [Fact]
    public async Task A_link_is_connected_once_it_opens_a_calendar()
    {
        const string link = "https://calendar.google.com/calendar/ical/someone/private-abc/basic.ics";
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        async Task<string> Refused(object request) => await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/accounts", request));

        _home.Links.Set(link, _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.Contains("may have been turned off", await Refused(new { link }));
        _home.Links.Set(link, _ => TestInternet.Text("<html>Sign in</html>", "text/html"));
        Assert.Contains("doesn’t open a calendar", await Refused(new { link }));
        Assert.Contains("https://", await Refused(new { link = "calendar.ics" }));
        Assert.Contains("secure", await Refused(new { link = "http://example.com/calendar.ics" }));
        Assert.Contains("from Proton Calendar", await Refused(new { link, provider = "proton" }));

        _home.Links.Set(link, TestCalDav.Event("g", ":20261214T170000Z", "Lunch"));
        await ConnectAsync(host, owner, new { link = link.Replace("https:", "webcal:"), name = "Family" });

        var account = Assert.Single(await AccountsAsync(owner));
        Assert.Equal(("feed", "feed", "calendar.google.com", "Family"), (account.GetProperty("provider").GetString(), account.GetProperty("kind").GetString(),
            account.GetProperty("address").GetString(), account.GetProperty("name").GetString()));
        var calendar = (await CalendarsAsync(owner))["Family"];
        // It counts as busy like any of the person's own, and can't be written to.
        Assert.True(calendar.GetProperty("busy").GetBoolean());
        Assert.False(calendar.GetProperty("writable").GetBoolean());
        Assert.Contains("already connected", await Refused(new { link }));
    }

    [Theory]
    [InlineData("https://calendar.example.com/private.ics")]
    [InlineData("https://calendar.proton.me/private.ics")]
    public async Task Concurrent_connections_to_one_link_keep_one_account(string link)
    {
        var bothFetching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fetching = 0;
        _home.Internet.InsteadAsync = async (request, stop) =>
        {
            if (request.Url.AbsoluteUri != link) return null;
            if (Interlocked.Increment(ref fetching) == 2) bothFetching.SetResult();
            await bothFetching.Task.WaitAsync(TimeSpan.FromSeconds(10), stop);
            return TestInternet.Text(TestCalDav.Event("g", ":20261214T170000Z", "Lunch"), "text/calendar");
        };
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);

        var responses = await Task.WhenAll(owner.PostAsJsonAsync("/api/calendar/accounts", new { link }),
            owner.PostAsJsonAsync("/api/calendar/accounts", new { link = link.Replace("https:", "webcal:") }));

        Assert.Single(responses, response => response.IsSuccessStatusCode);
        Assert.Contains("already connected", await ProblemAsync(Assert.Single(responses, response => !response.IsSuccessStatusCode), HttpStatusCode.Conflict));
        var account = Assert.Single(await AccountsAsync(owner));
        await PassAsync(host, account.GetProperty("id").GetString()!, 1);
        Assert.Equal(["2026-12-14T17:00:00Z Lunch"], await ScheduleAsync(owner, "2026-12-14", "2026-12-15"));
    }

    [Fact]
    public async Task Calendars_are_off_until_an_administrator_turns_them_on()
    {
        await using var host = _home.Host();
        var owner = await host.SignUpAsync();
        await TestHost.SetHostRootAsync(owner, _home.Files);

        Assert.Contains("turn it on under People", await ProblemAsync(await owner.GetAsync("/api/calendar/accounts"), HttpStatusCode.Forbidden));
        Assert.False((await owner.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("calendar").GetBoolean());
        await TestHost.TurnCalendarAsync(owner, "owner", on: true);
        Assert.True((await owner.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("calendar").GetBoolean());

        var id = await ConnectAsync(host, owner, _home.ICloud());
        var people = await owner.GetFromJsonAsync<JsonElement>("/api/users");
        var person = Assert.Single(people.EnumerateArray()).GetProperty("calendar");
        Assert.Equal((true, 1), (person.GetProperty("on").GetBoolean(), person.GetProperty("accounts").GetInt32()));

        // Off, it stops and keeps everything; on again, it starts where it stopped.
        await TestHost.TurnCalendarAsync(owner, "owner", on: false);
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        Assert.Null(engine.Status(id));
        await ProblemAsync(await owner.GetAsync("/api/calendar/events?from=2026-12-01&to=2026-12-31"), HttpStatusCode.Forbidden);
        await TestHost.TurnCalendarAsync(owner, "owner", on: true);
        await PassAsync(host, id, 1);
        Assert.Single(await ScheduleAsync(owner, "2026-12-01", "2026-12-31"));

        // Only an administrator's to turn.
        var member = await host.AddUserAsync(owner, "member");
        var memberId = Path.GetFileName(await TestHost.UserRootAsync(member));
        await ProblemAsync(await member.PutAsJsonAsync($"/api/users/{memberId}/calendar", new { on = true }), HttpStatusCode.Forbidden);
        await ProblemAsync(await host.Anonymous().GetAsync("/api/calendar/accounts"), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Somebody_turned_off_stops_and_somebody_deleted_goes_but_for_their_folder()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var id = await ConnectAsync(host, member, _home.ICloud());
        var root = await TestHost.UserRootAsync(member);
        var memberId = Path.GetFileName(root);
        var engine = host.Services.GetRequiredService<CalendarEngine>();

        await Ok(await owner.PatchAsJsonAsync($"/api/users/{memberId}", new { disabled = true }));
        Assert.Null(engine.Status(id));
        await Ok(await owner.PatchAsJsonAsync($"/api/users/{memberId}", new { disabled = false }));
        await PassAsync(host, id, 1);

        await Ok(await owner.DeleteAsync($"/api/users/{memberId}"));
        Assert.Null(engine.Status(id));
        Assert.Empty(host.Services.GetRequiredService<CalendarAccountStore>().For(memberId));
        Assert.True(File.Exists(Path.Combine(root, ".calendar", "calendar.db")));
        // Tidying up as the host starts leaves it too.
        await engine.RestartAllAsync();
        await engine.DisposeAsync();
        using var kept = new CalendarStore(root).Open();
        Assert.Equal(["Uncloud", "Home"], kept.Calendars().Select(calendar => calendar.Name));
    }

    [Fact]
    public async Task Nobody_reaches_anybody_elses()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var id = await ConnectAsync(host, owner, _home.ICloud());
        var calendar = (await CalendarsAsync(owner))["Home"].GetProperty("id").GetInt64();
        var dentist = (await GetAsync(owner, "events?from=2026-12-14&to=2026-12-15")).GetProperty("events")[0].GetProperty("id").GetString();

        Assert.Empty(await AccountsAsync(member));
        Assert.Empty(await CalendarsAsync(member));
        Assert.Empty(await ScheduleAsync(member, "2026-12-01", "2026-12-31"));
        await ProblemAsync(await member.GetAsync($"/api/calendar/events/{dentist}"), HttpStatusCode.NotFound);
        await ProblemAsync(await member.PatchAsJsonAsync($"/api/calendar/calendars/{calendar}", new { shown = false }), HttpStatusCode.NotFound);
        await ProblemAsync(await member.DeleteAsync($"/api/calendar/accounts/{id}"), HttpStatusCode.NotFound);
        Assert.Single(await AccountsAsync(owner));
    }

    [Fact]
    public async Task Disconnecting_deletes_the_copy_and_nothing_at_the_provider()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, _home.ICloud());
        var cursor = (await GetAsync(owner, "changes")).GetProperty("cursor").GetInt64();
        var calendar = (await CalendarsAsync(owner))["Home"].GetProperty("id").GetInt64();
        // Its events aren't added to Uncloud, where they'd stay (KeepingTests).
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/accounts/{id}", new { adding = false }));

        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{id}"));

        Assert.Empty(await AccountsAsync(owner));
        Assert.Empty(await ScheduleAsync(owner, "2026-12-01", "2026-12-31"));
        Assert.Single(_home.Dav.Calendars["home"].Events);
        // An open page hears that the calendar has gone.
        Assert.Equal([calendar], (await GetAsync(owner, $"changes?since={cursor}")).GetProperty("calendars").EnumerateArray().Select(each => each.GetInt64()));
        await using (var connection = new SqliteConnection($"Data Source={Path.Combine(await TestHost.UserRootAsync(owner), ".calendar", "calendar.db")};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT (SELECT COUNT(*) FROM events) + (SELECT COUNT(*) FROM calendars WHERE account <> 'uncloud') + (SELECT COUNT(*) FROM accounts)";
            Assert.Equal(0L, command.ExecuteScalar());
        }
        // And it can be connected again, from the start.
        await ConnectAsync(host, owner, _home.ICloud());
        Assert.Single(await ScheduleAsync(owner, "2026-12-01", "2026-12-31"));
    }

    [Fact]
    public async Task A_host_stopped_before_a_copy_was_deleted_deletes_it_when_it_starts()
    {
        string root;
        await using (var host = _home.Host())
        {
            var owner = await _home.OwnerAsync(host);
            var id = await ConnectAsync(host, owner, _home.ICloud());
            root = await TestHost.UserRootAsync(owner);
            host.Services.GetRequiredService<CalendarAccountStore>().Remove(Path.GetFileName(root), id);
        }
        await using var again = _home.Host();
        _ = again.Services;
        using var index = new CalendarStore(root).Open();
        await Until(() => index.Accounts() is [CalendarAccount.OwnId], () => "It's still there.");
    }
}
