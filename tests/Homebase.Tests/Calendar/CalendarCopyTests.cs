using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Homebase.Core.Calendar;
using Microsoft.Extensions.DependencyInjection;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// Keeping a copy current: what changed at the provider, however it says so, and nothing more asked for than that. A
/// provider that won't say what changed has its calendar copied whole again, which changes nothing that hasn't.
/// </summary>
public sealed class CalendarCopyTests : IAsyncDisposable
{
    private const string Link = "https://calendar.proton.me/api/calendar/v1/url/abc/calendar.ics?CacheKey=k";

    private readonly CalendarHousehold _home = new();

    /// <summary>It's the last of November here, with all of these still to come: past ones stay in Uncloud once they've gone (KeepingTests).</summary>
    public CalendarCopyTests() => _home.Clock.Advance(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero) - DateTimeOffset.UtcNow);

    public ValueTask DisposeAsync() => _home.DisposeAsync();

    private static Task<string[]> DecemberAsync(HttpClient client) => ScheduleAsync(client, "2026-12-01", "2027-01-01");

    private static async Task<long> CursorAsync(HttpClient client) => (await GetAsync(client, "changes")).GetProperty("cursor").GetInt64();

    private TestGoogleCalendar Mine() => _home.Google.Add(_home.Google.Address, "Me", primary: true);

    private static void Lunch(TestGoogleCalendar calendar, string id, int day, string title = "Lunch") =>
        calendar.Put(id, TestGoogle.At($"2026-12-{day:00}T12:00:00-08:00"), TestGoogle.At($"2026-12-{day:00}T13:00:00-08:00"), title);

    private int Asked(Func<TestRequest, bool> what) => _home.Internet.Requests.Count(what);

    [Fact]
    public async Task Google_is_asked_only_for_what_changed()
    {
        var mine = Mine();
        for (var day = 1; day <= 5; day++) Lunch(mine, $"e{day}", day);
        _home.Google.PageSize = 2;
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await _home.ConnectGoogleAsync(host, owner);
        Assert.Equal(5, (await DecemberAsync(owner)).Length);
        Assert.Equal(3, Asked(request => request.Path.EndsWith("/events", StringComparison.Ordinal)));

        mine.Delete("e1");
        Lunch(mine, "e2", 2, "Long lunch");
        Lunch(mine, "e6", 6);
        await LookAsync(host, id);

        Assert.Equal(["Long lunch", "Lunch", "Lunch", "Lunch", "Lunch"], (await DecemberAsync(owner)).Select(each => each.Split(' ', 2)[1]));
        Assert.Contains(_home.Internet.Requests, request => request.Url.Query.Contains("syncToken=v6", StringComparison.Ordinal));
        // Nothing changed, nothing is said to have.
        var cursor = await CursorAsync(owner);
        await LookAsync(host, id);
        Assert.Equal(cursor, await CursorAsync(owner));
    }

    [Fact]
    public async Task A_token_Google_wont_take_has_the_calendar_copied_whole_again()
    {
        var mine = Mine();
        Lunch(mine, "gone", 1);
        Lunch(mine, "kept", 2);
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await _home.ConnectGoogleAsync(host, owner);
        var kept = (await GetAsync(owner, "events?from=2026-12-02&to=2026-12-03")).GetProperty("events")[0].GetProperty("id").GetString();

        // Deleted long enough ago that Google no longer says so.
        mine.Events.Remove("gone");
        Lunch(mine, "new", 3);
        mine.Forgotten = 100;
        await LookAsync(host, id);

        Assert.Equal(["2026-12-02T20:00:00Z Lunch", "2026-12-03T20:00:00Z Lunch"], await DecemberAsync(owner));
        // What's the same is the same one, to anything that knew it.
        Assert.Equal("Lunch", (await GetAsync(owner, $"events/{kept}")).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Googles_own_calendars_are_copied_whole_less_often_and_dont_change_for_it()
    {
        Mine();
        _home.Google.Add("holidays", "Holidays", role: "reader", refusesTokens: true)
            .Put("xmas", TestGoogle.Day("2026-12-25"), TestGoogle.Day("2026-12-26"), "Christmas Day");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await _home.ConnectGoogleAsync(host, owner);
        var cursor = await CursorAsync(owner);
        int Whole() => Asked(request => request.Path.EndsWith("/holidays/events", StringComparison.Ordinal) && !request.Url.Query.Contains("syncToken"));

        for (var look = 0; look < 5; look++) await LookAsync(host, id);
        Assert.Equal(3, Whole());
        _home.Clock.Advance(TimeSpan.FromMinutes(16));
        await LookAsync(host, id);
        Assert.Equal(4, Whole());
        Assert.Equal(cursor, await CursorAsync(owner));

        // One that starts saying what changed is asked that, as any other is.
        _home.Google.Calendars["holidays"].RefusesTokens = false;
        _home.Clock.Advance(TimeSpan.FromMinutes(16));
        for (var look = 0; look < 3; look++) await LookAsync(host, id);
        Assert.Equal(4, Whole());
    }

    [Fact]
    public async Task Times_of_a_repeating_Google_event_follow_what_happens_to_them()
    {
        var mine = Mine();
        mine.Put("standup", TestGoogle.At("2026-12-07T09:00:00-08:00"), TestGoogle.At("2026-12-07T09:15:00-08:00"), "Standup",
            new { recurrence = new[] { "RRULE:FREQ=DAILY;COUNT=4" } });
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await _home.ConnectGoogleAsync(host, owner);
        Assert.Equal(4, (await DecemberAsync(owner)).Length);
        var ids = (await GetAsync(owner, "events?from=2026-12-01&to=2027-01-01")).GetProperty("events").EnumerateArray().Select(each => each.GetProperty("id").GetString()).ToList();

        // The second called off, the third moved to next week.
        mine.Put(JsonNode.Parse("""
            {"id":"standup_2","status":"cancelled","recurringEventId":"standup","originalStartTime":{"dateTime":"2026-12-08T09:00:00-08:00","timeZone":"America/Los_Angeles"}}
            """)!.AsObject());
        mine.Put("standup_3", TestGoogle.At("2026-12-16T15:00:00-08:00"), TestGoogle.At("2026-12-16T15:15:00-08:00"), "Standup, moved",
            new { recurringEventId = "standup", originalStartTime = TestGoogle.At("2026-12-09T09:00:00-08:00") });
        await LookAsync(host, id);

        Assert.Equal(["2026-12-07T17:00:00Z Standup", "2026-12-10T17:00:00Z Standup", "2026-12-16T23:00:00Z Standup, moved"], await DecemberAsync(owner));
        // Found where it went, and not where it was; known by the id it had, wherever it's looked for from.
        Assert.Equal(["2026-12-16T23:00:00Z Standup, moved"], await ScheduleAsync(owner, "2026-12-16", "2026-12-17"));
        var moved = await GetAsync(owner, $"events/{ids[2]}");
        Assert.Equal(("Standup, moved", true), (moved.GetProperty("title").GetString(), moved.GetProperty("repeating").GetBoolean()));
        await ProblemAsync(await owner.GetAsync($"/api/calendar/events/{ids[1]}"), HttpStatusCode.NotFound);

        // Deleted whole, it takes them all with it.
        mine.Delete("standup");
        await LookAsync(host, id);
        Assert.Empty(await DecemberAsync(owner));
    }

    [Fact]
    public async Task One_time_somebody_was_asked_to_of_anothers_event_is_shown_alone()
    {
        Mine().Put("theirs_1", TestGoogle.At("2026-12-09T09:00:00-08:00"), TestGoogle.At("2026-12-09T10:00:00-08:00"), "Guest spot",
            new { recurringEventId = "theirs", originalStartTime = TestGoogle.At("2026-12-09T09:00:00-08:00") });
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);

        var only = Assert.Single((await GetAsync(owner, "events?from=2026-12-01&to=2027-01-01")).GetProperty("events").EnumerateArray());
        Assert.Equal("Guest spot", (await GetAsync(owner, $"events/{only.GetProperty("id").GetString()}")).GetProperty("title").GetString());
    }

    [Fact]
    public async Task A_calendar_deleted_at_the_provider_goes_and_the_others_keep_what_was_chosen()
    {
        Lunch(Mine(), "mine", 1);
        Lunch(_home.Google.Add("club", "Club"), "club", 2, "Chess");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await _home.ConnectGoogleAsync(host, owner);
        var calendars = await CalendarsAsync(owner);
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{calendars["Me"].GetProperty("id").GetInt64()}", new { busy = false, color = "teal" }));

        _home.Google.Calendars.Remove("club");
        _home.Google.Calendars[_home.Google.Address].Name = "Ethan";
        await LookAsync(host, id);

        var left = Assert.Single(await CalendarsAsync(owner));
        Assert.Equal(("Ethan", false, "teal"), (left.Key, left.Value.GetProperty("busy").GetBoolean(), left.Value.GetProperty("color").GetString()));
        Assert.Single(await DecemberAsync(owner));

        // But an account that says it has none isn't believed: what was chosen would go with them.
        _home.Google.Calendars.Clear();
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        engine.Poke(id);
        await Until(() => engine.Status(id)!.Failures > 0, () => "It wasn't said.");
        Assert.Single(await DecemberAsync(owner));
    }

    [Fact]
    public async Task Google_asking_for_a_wait_is_given_it()
    {
        Lunch(Mine(), "mine", 1);
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await _home.ConnectGoogleAsync(host, owner);
        var engine = host.Services.GetRequiredService<CalendarEngine>();

        _home.Google.Instead = _ =>
        {
            var busy = TestGoogle.Error(HttpStatusCode.Forbidden, "rateLimitExceeded", "Rate Limit Exceeded");
            busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
            return busy;
        };
        engine.Poke(id);
        await Until(() => engine.Status(id)!.Failures > 0, () => "It didn't fail.");
        var asked = _home.Internet.Requests.Count;
        // Opening the schedule doesn't cut the wait short.
        await DecemberAsync(owner);
        await Task.Delay(400);
        Assert.Equal(asked, _home.Internet.Requests.Count);
        Assert.Contains("wait", Assert.Single((await GetAsync(owner, "accounts")).EnumerateArray()).GetProperty("copy").GetProperty("problem").GetString());
        Assert.Single(await DecemberAsync(owner));
    }

    [Fact]
    public async Task CalDAV_says_what_changed_since_last_time()
    {
        var home = _home.Dav.Calendars["home"] = new TestDavCalendar("Home");
        for (var day = 1; day <= 5; day++) home.Put($"{day}@x.ics", TestCalDav.Event($"{day}", $":202612{day:00}T170000Z", $"Day {day}"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, _home.ICloud());
        Assert.Equal(5, (await DecemberAsync(owner)).Length);

        // Nothing new: one request, to list the calendars, whose marks are as they were.
        var asked = _home.Internet.Requests.Count;
        await LookAsync(host, id);
        Assert.Equal(asked + 1, _home.Internet.Requests.Count);

        home.Delete("1@x.ics");
        home.Put("2@x.ics", TestCalDav.Event("2", ":20261202T180000Z", "Day 2, later"));
        home.Put("6.ics", TestCalDav.Event("6", ":20261206T170000Z", "Day 6"));
        // Given a part at a time, all of it is asked for.
        _home.Dav.ChangesAtOnce = 2;
        await LookAsync(host, id);

        Assert.Equal(["Day 2, later", "Day 3", "Day 4", "Day 5", "Day 6"], (await DecemberAsync(owner)).Select(each => each.Split(' ', 2)[1]));
        var fetched = _home.Internet.Requests.Last(request => request.Body.Contains("calendar-multiget"));
        Assert.Equal(2, fetched.Body.Split("<d:href>").Length - 1);
    }

    [Theory]
    // A token it has forgotten, no tokens, and neither tokens nor marks.
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task CalDAV_that_wont_say_has_only_what_differs_fetched(bool changes, bool marks)
    {
        (_home.Dav.OffersChanges, _home.Dav.OffersMarks) = (changes, marks);
        var home = _home.Dav.Calendars["home"] = new TestDavCalendar("Home");
        for (var day = 1; day <= 5; day++) home.Put($"{day}.ics", TestCalDav.Event($"{day}", $":202612{day:00}T170000Z", $"Day {day}"));
        home.Put("todo.ics", "BEGIN:VCALENDAR\r\nBEGIN:VTODO\r\nUID:t\r\nEND:VTODO\r\nEND:VCALENDAR\r\n");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, _home.ICloud());

        home.Delete("1.ics");
        home.Put("2.ics", TestCalDav.Event("2", ":20261202T180000Z", "Day 2, later"));
        _home.Dav.Forgotten = 1000;
        await LookAsync(host, id);

        Assert.Equal(["Day 2, later", "Day 3", "Day 4", "Day 5"], (await DecemberAsync(owner)).Select(each => each.Split(' ', 2)[1]));
        Assert.Single(_home.Internet.Requests.Last(request => request.Body.Contains("calendar-multiget")).Body.Split("<d:href>")[1..]);
        var cursor = await CursorAsync(owner);
        await LookAsync(host, id);
        Assert.Equal(cursor, await CursorAsync(owner));
    }

    [Theory]
    // To another of iCloud's servers, and to another place there too.
    [InlineData("p64-caldav.icloud.com", "/1234/calendars/")]
    [InlineData("p64-caldav.icloud.com", "/5678/calendars/")]
    public async Task Calendars_that_moved_server_are_the_same_calendars(string to, string home)
    {
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("1.ics", TestCalDav.Event("1", ":20261201T170000Z", "One"))
            .Put("2.ics", TestCalDav.Event("2", ":20261202T170000Z", "Two"));
        _home.Dav.Calendars["work"] = new TestDavCalendar("Work");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, _home.ICloud());
        var calendar = (await CalendarsAsync(owner))["Home"].GetProperty("id").GetInt64();
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{calendar}", new { busy = false, color = "pink" }));
        async Task<string?[]> Ids() => [.. (await GetAsync(owner, "events?from=2026-12-01&to=2027-01-01")).GetProperty("events").EnumerateArray()
            .Select(each => each.GetProperty("id").GetString())];
        var events = await Ids();

        _home.Dav.Move(to);
        _home.Dav.Home = home;
        _home.Dav.Calendars["home"].Put("3.ics", TestCalDav.Event("3", ":20261203T170000Z", "Three"));
        await LookAsync(host, id);

        // The same ones, with what was chosen, and the events that haven't changed known as they were.
        var now = (await CalendarsAsync(owner))["Home"];
        Assert.Equal((calendar, false, "pink"), (now.GetProperty("id").GetInt64(), now.GetProperty("busy").GetBoolean(), now.GetProperty("color").GetString()));
        Assert.Equal(events, (await Ids())[..2]);
        Assert.Equal(3, (await DecemberAsync(owner)).Length);
        Assert.Equal(0, host.Services.GetRequiredService<CalendarEngine>().Status(id)!.Failures);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_event_the_server_goes_wrong_on_isnt_taken_as_deleted(bool changes)
    {
        _home.Dav.OffersChanges = changes;
        var home = _home.Dav.Calendars["home"] = new TestDavCalendar("Home");
        for (var day = 1; day <= 4; day++) home.Put($"{day}.ics", TestCalDav.Event($"{day}", $":202612{day:00}T170000Z", $"Day {day}"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, _home.ICloud());
        async Task<string?> Problem() => (await CalendarsAsync(owner))["Home"].GetProperty("problem").GetString();

        home.Put("1.ics", TestCalDav.Event("1", ":20261201T180000Z", "Day 1, later"));
        home.Put("2.ics", TestCalDav.Event("2", ":20261202T180000Z", "Day 2, later"));
        home.Delete("3.ics");
        _home.Dav.Broken.Add("1.ics");
        await LookAsync(host, id);

        // Everything else is up to date, what it had of that one is kept, and it says so.
        Assert.Equal(["Day 1", "Day 2, later", "Day 4"], (await DecemberAsync(owner)).Select(each => each.Split(' ', 2)[1]));
        Assert.Contains("couldn’t give Uncloud 1 of this calendar’s events", await Problem());
        await LookAsync(host, id);
        Assert.Contains("Day 1", (await DecemberAsync(owner))[0]);

        // The change isn't lost: once the server can, it's there, though nothing has changed since.
        _home.Dav.Broken.Clear();
        await LookAsync(host, id);
        Assert.Equal(["Day 1, later", "Day 2, later", "Day 4"], (await DecemberAsync(owner)).Select(each => each.Split(' ', 2)[1]));
        Assert.Null(await Problem());
    }

    [Fact]
    public async Task Every_event_gone_at_once_is_asked_about_twice()
    {
        _home.Dav.OffersChanges = false;
        var home = _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("1.ics", TestCalDav.Event("1", ":20261201T170000Z", "One"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, _home.ICloud());

        home.Put("2.ics", TestCalDav.Event("2", ":20261202T170000Z", "Two"));
        _home.Dav.Blank = 1;
        await LookAsync(host, id);
        Assert.Equal(2, (await DecemberAsync(owner)).Length);

        // Deleted, every one of them, it's believed the second time.
        home.Delete("1.ics");
        home.Delete("2.ics");
        await LookAsync(host, id);
        Assert.Empty(await DecemberAsync(owner));
    }

    [Fact]
    public async Task A_calendar_whose_own_clock_changes_has_its_events_on_the_new_one()
    {
        static string Calendar(string zone) => string.Join("\r\n", "BEGIN:VCALENDAR", "VERSION:2.0", "X-WR-CALNAME:Family", $"X-WR-TIMEZONE:{zone}",
            "BEGIN:VEVENT", "UID:a", "DTSTART;TZID=Nobody Knows:20261201T090000", "SUMMARY:One", "END:VEVENT", "END:VCALENDAR", "");
        _home.Links.Set(Link, Calendar("Europe/Paris"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, new { link = Link });
        Assert.Equal(["2026-12-01T08:00:00Z One"], await DecemberAsync(owner));

        _home.Links.Set(Link, Calendar("America/New_York"));
        await LookAsync(host, id);
        Assert.Equal(["2026-12-01T14:00:00Z One"], await DecemberAsync(owner));
    }

    [Fact]
    public void Reading_a_copy_doesnt_wait_for_whoever_is_writing_to_it()
    {
        var root = Directory.CreateTempSubdirectory("homebase-calendar-").FullName;
        try
        {
            var store = new CalendarStore(root);
            using var writing = store.Open();
            writing.Together(() =>
            {
                writing.SetCalendars("account", [new FoundCalendar("", "Home", null, Owned: true, Writable: true)]);
                // Opened and read while the other is in the middle of a long write: at once, and as it was before.
                var watch = System.Diagnostics.Stopwatch.StartNew();
                using var reading = store.Open();
                Assert.Empty(reading.Calendars("account"));
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"It took {watch.Elapsed}.");
            });
            Assert.Single(store.Open().Calendars("account"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task A_password_refused_once_is_tried_again_and_three_times_isnt()
    {
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("1.ics", TestCalDav.Event("1", ":20261201T170000Z", "One"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, _home.ICloud());
        var engine = host.Services.GetRequiredService<CalendarEngine>();

        // iCloud does now and then, to a good one.
        _home.Dav.Refusing = 2;
        engine.Poke(id);
        await PassAsync(host, id, 2);

        _home.Dav.Password = "a new one";
        engine.Poke(id);
        await Until(() => engine.Status(id)!.State == CalendarCopyState.SignIn, () => engine.Status(id)!.State.ToString());
        var asked = _home.Internet.Requests.Count;
        engine.Poke(id);
        await Task.Delay(300);
        Assert.Equal(asked, _home.Internet.Requests.Count);

        // A wrong one again leaves it as it is; the right one starts it again.
        await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/accounts", _home.ICloud("not it")));
        Assert.Equal(id, await ConnectAsync(host, owner, _home.ICloud()));
        Assert.Equal("current", Assert.Single((await GetAsync(owner, "accounts")).EnumerateArray()).GetProperty("copy").GetProperty("state").GetString());
    }

    [Theory]
    [InlineData(false)]
    // While the account moves to another of iCloud's servers, too.
    [InlineData(true)]
    public async Task Incomplete_CalDAV_discovery_preserves_the_calendar_and_its_settings(bool moving)
    {
        var dav = _home.Dav;
        var family = dav.Calendars["family"] = new TestDavCalendar("Family")
            .Put("1.ics", TestCalDav.Event("1", ":20261201T170000Z", "One"));
        var work = dav.Calendars["work"] = new TestDavCalendar("Work");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await ConnectAsync(host, owner, _home.ICloud());
        var calendar = (await CalendarsAsync(owner))["Family"].GetProperty("id").GetInt64();
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{calendar}", new { busy = false, color = "pink" }));
        var engine = host.Services.GetRequiredService<CalendarEngine>();

        family.ResourceTypeForbidden = true;
        work.Put("2.ics", TestCalDav.Event("2", ":20261202T170000Z", "At work"));
        if (moving) dav.Move("p64-caldav.icloud.com");
        var cursor = await CursorAsync(owner);
        await LookAsync(host, account);

        // The other calendar is no worse for it, and this one says what's wrong with it.
        Assert.Equal(["2026-12-01T17:00:00Z One", "2026-12-02T17:00:00Z At work"], await DecemberAsync(owner));
        Assert.Equal(0, engine.Status(account)!.Failures);
        Assert.Contains(calendar, (await GetAsync(owner, $"changes?since={cursor}")).GetProperty("calendars").EnumerateArray().Select(each => each.GetInt64()));
        var kept = (await CalendarsAsync(owner))["Family"];
        Assert.Contains("couldn’t say anything about this calendar", kept.GetProperty("problem").GetString());
        Assert.Equal(calendar, kept.GetProperty("id").GetInt64());
        Assert.Equal("pink", kept.GetProperty("color").GetString());
        Assert.False(kept.GetProperty("busy").GetBoolean());

        // Said again, it's the one it was, caught up.
        family.ResourceTypeForbidden = false;
        family.Put("3.ics", TestCalDav.Event("3", ":20261203T170000Z", "Three"));
        await LookAsync(host, account);
        var back = (await CalendarsAsync(owner))["Family"];
        Assert.Equal((calendar, "pink"), (back.GetProperty("id").GetInt64(), back.GetProperty("color").GetString()));
        Assert.Null(back.GetProperty("problem").GetString());
        Assert.Equal(3, (await DecemberAsync(owner)).Length);

        lock (dav) dav.Calendars.Remove("family");
        await LookAsync(host, account);
        Assert.Equal(["Work"], (await CalendarsAsync(owner)).Keys);
        Assert.Equal(["2026-12-02T17:00:00Z At work"], await DecemberAsync(owner));
    }

    [Fact]
    public async Task An_event_that_never_comes_is_a_change_once_and_again_when_it_does()
    {
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("1.ics", TestCalDav.Event("1", ":20261201T170000Z", "One"))
            .Put("2.ics", TestCalDav.Event("2", ":20261202T170000Z", "Two"));
        _home.Dav.Broken.Add("2.ics");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        // From its very first copy, which isn't whole until the event comes.
        var id = await ConnectAsync(host, owner, _home.ICloud());
        async Task<string?> Problem() => (await CalendarsAsync(owner))["Home"].GetProperty("problem").GetString();
        Assert.NotNull(await Problem());

        // Told every look, an open page would read it all again, which asks for another look, for as long as it's open.
        var cursor = await CursorAsync(owner);
        for (var look = 0; look < 3; look++) await LookAsync(host, id);
        Assert.Equal(cursor, await CursorAsync(owner));

        _home.Dav.Broken.Clear();
        await LookAsync(host, id);
        Assert.Null(await Problem());
        Assert.Equal(2, (await DecemberAsync(owner)).Length);
        var whole = await CursorAsync(owner);
        Assert.NotEqual(cursor, whole);
        await LookAsync(host, id);
        Assert.Equal(whole, await CursorAsync(owner));
    }

    [Fact]
    public async Task Somebody_looking_hears_when_a_calendar_goes_wrong_and_when_its_right_again()
    {
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("1.ics", TestCalDav.Event("1", ":20261201T170000Z", "One"));
        _home.Dav.Calendars["work"] = new TestDavCalendar("Work");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, _home.ICloud());
        var home = (await CalendarsAsync(owner))["Home"].GetProperty("id").GetInt64();
        var cursor = await CursorAsync(owner);
        async Task HeardAsync(Task<JsonElement> waiting)
        {
            var heard = await waiting.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal([home], heard.GetProperty("calendars").EnumerateArray().Select(each => each.GetInt64()));
            cursor = heard.GetProperty("cursor").GetInt64();
        }

        // Nothing in it changed that could be read: only that it couldn't be.
        _home.Dav.Instead = request => request.Method == "REPORT" ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null;
        _home.Dav.Calendars["home"].Put("2.ics", TestCalDav.Event("2", ":20261202T170000Z", "Two"));
        var waiting = GetAsync(owner, $"changes?since={cursor}&wait=20");
        await LookAsync(host, id);
        await HeardAsync(waiting);
        Assert.Contains("error 500", (await CalendarsAsync(owner))["Home"].GetProperty("problem").GetString());

        _home.Dav.Instead = null;
        _home.Dav.Calendars["home"].Delete("2.ics");
        waiting = GetAsync(owner, $"changes?since={cursor}&wait=20");
        await LookAsync(host, id);
        await HeardAsync(waiting);
        Assert.Null((await CalendarsAsync(owner))["Home"].GetProperty("problem").GetString());
    }

    [Theory]
    // An error for one thing it was asked of the event, and no answer about the event at all.
    [InlineData("<d:response><d:href>{0}1.ics</d:href><d:propstat><d:prop><c:calendar-data/></d:prop><d:status>HTTP/1.1 500 Oops</d:status></d:propstat></d:response>")]
    [InlineData("")]
    public async Task An_event_a_server_goes_wrong_on_quietly_isnt_taken_as_deleted_either(string answer)
    {
        var home = _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("1.ics", TestCalDav.Event("1", ":20261201T170000Z", "One"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, _home.ICloud());

        home.Put("1.ics", TestCalDav.Event("1", ":20261201T180000Z", "One, later"));
        _home.Dav.Instead = request => !request.Body.Contains("calendar-multiget") ? null : TestInternet.Text(
            $"<d:multistatus xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\">{string.Format(System.Globalization.CultureInfo.InvariantCulture, answer, request.Path)}</d:multistatus>",
            "application/xml", HttpStatusCode.MultiStatus);
        await LookAsync(host, id);
        Assert.Equal(["2026-12-01T17:00:00Z One"], await DecemberAsync(owner));

        _home.Dav.Instead = null;
        await LookAsync(host, id);
        Assert.Equal(["2026-12-01T18:00:00Z One, later"], await DecemberAsync(owner));
    }

    [Fact]
    public async Task One_calendar_going_wrong_leaves_the_others_to_be()
    {
        _home.Dav.Calendars["bad"] = new TestDavCalendar("Bad").Put("1.ics", TestCalDav.Event("1", ":20261201T170000Z", "One"));
        _home.Dav.Calendars["good"] = new TestDavCalendar("Good").Put("2.ics", TestCalDav.Event("2", ":20261202T170000Z", "Two"));
        _home.Dav.Instead = request => request.Method == "REPORT" && request.Path.Contains("/bad/") ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null;
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, _home.ICloud());

        Assert.Equal(["2026-12-02T17:00:00Z Two"], await DecemberAsync(owner));
        var calendars = await CalendarsAsync(owner);
        Assert.Contains("error 500", calendars["Bad"].GetProperty("problem").GetString());
        Assert.Equal(JsonValueKind.Null, calendars["Good"].GetProperty("problem").ValueKind);

        _home.Dav.Instead = null;
        await LookAsync(host, id);
        Assert.Equal(2, (await DecemberAsync(owner)).Length);
        Assert.Equal(JsonValueKind.Null, (await CalendarsAsync(owner))["Bad"].GetProperty("problem").ValueKind);
    }

    [Fact]
    public async Task A_link_is_read_again_and_only_real_changes_are_changes()
    {
        static string Calendar(string stamp, string second) => string.Join("\r\n",
            "BEGIN:VCALENDAR", "VERSION:2.0", "X-WR-CALNAME:Family",
            "BEGIN:VEVENT", "UID:a", $"DTSTAMP:{stamp}", "DTSTART:20261201T170000Z", "SUMMARY:One", "END:VEVENT",
            "BEGIN:VEVENT", $"UID:{second}", $"DTSTAMP:{stamp}", "DTSTART:20261202T170000Z", $"SUMMARY:{second}", "END:VEVENT", "END:VCALENDAR", "");
        HttpResponseMessage Tagged(TestRequest request, string tag, string calendar)
        {
            if (request.IfNoneMatch == tag) return new HttpResponseMessage(HttpStatusCode.NotModified);
            var answer = TestInternet.Text(calendar, "text/calendar");
            answer.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(tag);
            return answer;
        }
        _home.Links.Set(Link, request => Tagged(request, "\"1\"", Calendar("20261201T000000Z", "two")));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await ConnectAsync(host, owner, new { link = Link });
        Assert.Equal(["2026-12-01T17:00:00Z One", "2026-12-02T17:00:00Z two"], await DecemberAsync(owner));
        Assert.Equal(["Family"], (await CalendarsAsync(owner)).Keys);
        var cursor = await CursorAsync(owner);

        await LookAsync(host, id);
        // Made afresh each time it's asked for, as Google's are, it says so in every event.
        _home.Links.Set(Link, request => Tagged(request, "\"2\"", Calendar("20261202T000000Z", "two")));
        await LookAsync(host, id);
        Assert.Equal(cursor, await CursorAsync(owner));

        _home.Links.Set(Link, request => Tagged(request, "\"3\"", Calendar("20261203T000000Z", "three")));
        await LookAsync(host, id);
        Assert.Equal(["2026-12-01T17:00:00Z One", "2026-12-02T17:00:00Z three"], await DecemberAsync(owner));

        // Turned off, or answering with a page, it isn't a calendar with nothing in it.
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        _home.Links.Set(Link, _ => TestInternet.Text("<html>Not shared</html>", "text/html"));
        engine.Poke(id);
        await Until(() => engine.Status(id)!.Failures > 0, () => "It didn't fail.");
        Assert.Equal(2, (await DecemberAsync(owner)).Length);
        Assert.Equal("failed", Assert.Single((await GetAsync(owner, "accounts")).EnumerateArray()).GetProperty("copy").GetProperty("state").GetString());
    }

    [Fact]
    public async Task With_nothing_to_reach_the_copy_is_still_there_and_it_carries_on_after()
    {
        Lunch(Mine(), "mine", 1);
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await _home.ConnectGoogleAsync(host, owner);
        var engine = host.Services.GetRequiredService<CalendarEngine>();

        _home.Internet.Down = true;
        engine.Poke(id);
        await Until(() => engine.Status(id)!.Failures > 1, () => "It didn't fail.");
        Assert.Single(await DecemberAsync(owner));
        _home.Internet.Down = false;
        await PassAsync(host, id, 2);
        Assert.Null(engine.Status(id)!.Problem);
    }

    [Fact]
    public async Task An_Uncloud_that_reads_events_better_reads_the_ones_it_has_again()
    {
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("1.ics", TestCalDav.Event("1", ":20261201T170000Z", "One",
            "ATTENDEE;PARTSTAT=DECLINED:mailto:someone@me.com"));
        string root;
        await using (var host = _home.Host())
        {
            var owner = await _home.OwnerAsync(host);
            await ConnectAsync(host, owner, _home.ICloud());
            root = await TestHost.UserRootAsync(owner);
        }
        var file = Path.Combine(root, ".calendar", "calendar.db");
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE events SET read = NULL, first = NULL; UPDATE meta SET value = 0 WHERE key = 'reading'";
            command.ExecuteNonQuery();
        }
        using var index = new CalendarStore(root).Open();
        var again = Assert.Single(index.Touching(0, long.MaxValue));
        Assert.Equal("One", again.Read.Main!.Title);
        // Still knowing which guest is them, by the other address iCloud said is theirs.
        Assert.Equal(CalendarAnswers.Declined, again.Read.Main.Answer);
    }
}
