using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core.Calendar;
using Microsoft.Extensions.DependencyInjection;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>The schedule, as the apps ask for it: every shown calendar together, in order, and what changed since.</summary>
public sealed class CalendarScheduleTests : IAsyncDisposable
{
    private readonly CalendarHousehold _home = new();

    public CalendarScheduleTests()
    {
        _home.Google.Add(_home.Google.Address, "Me", primary: true)
            .Put("plan", TestGoogle.At("2026-12-14T09:00:00-08:00"), TestGoogle.At("2026-12-14T10:00:00-08:00"), "Planning", new
            {
                description = "<b>Agenda</b><br>One<script>alert(1)</script>",
                location = "Room 5",
                hangoutLink = "https://meet.google.com/abc-defg-hij",
                attendees = new object[]
                {
                    new { email = "pat@example.com", displayName = "Pat", organizer = true, responseStatus = "accepted" },
                    new { email = "someone@gmail.com", self = true, responseStatus = "tentative" },
                },
            });
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home")
            .Put("trip.ics", TestCalDav.Event("trip", ";VALUE=DATE:20261214", "Trip", "DTEND;VALUE=DATE:20261216", "TRANSP:OPAQUE"))
            .Put("pill.ics", TestCalDav.Event("pill", ":20261201T080000", "Pill", "RRULE:FREQ=DAILY"))
            .Put("late.ics", TestCalDav.Event("late", ":20261215T073000Z", "Late show", "DTEND:20261215T093000Z"));
    }

    public ValueTask DisposeAsync() => _home.DisposeAsync();

    [Fact]
    public async Task Every_shown_calendar_is_together_in_order_in_the_persons_own_days()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);
        await ConnectAsync(host, owner, _home.ICloud());

        // The trip is all day wherever they are; the pill is at 8 wherever they are; the late show is at 11:30 at night here.
        Assert.Equal(["2026-12-14 Trip", "2026-12-14T16:00:00Z Pill", "2026-12-14T17:00:00Z Planning", "2026-12-15T07:30:00Z Late show"],
            await ScheduleAsync(owner, "2026-12-14", "2026-12-15"));
        // In London the show is the next morning's, and so is the pill eight hours sooner.
        Assert.Equal(["2026-12-14 Trip", "2026-12-15T07:30:00Z Late show", "2026-12-15T08:00:00Z Pill"],
            await ScheduleAsync(owner, "2026-12-15", "2026-12-16", "Europe/London"));
        // As moments, with their offsets, and what's already going on when the range starts.
        Assert.Equal(["2026-12-14 Trip", "2026-12-14T17:00:00Z Planning"],
            await ScheduleAsync(owner, Uri.EscapeDataString("2026-12-14T09:30:00-08:00"), "2026-12-14T19:00:00Z"));

        // A calendar hidden is out of it, and everybody looking hears.
        var cursor = (await GetAsync(owner, "events?from=2026-12-14&to=2026-12-15")).GetProperty("cursor").GetInt64();
        var home = (await CalendarsAsync(owner))["Home"].GetProperty("id").GetInt64();
        var changed = await Ok(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{home}", new { shown = false }));
        Assert.False(changed.GetProperty("shown").GetBoolean());
        Assert.True(changed.GetProperty("busy").GetBoolean());
        Assert.Equal(["2026-12-14T17:00:00Z Planning"], await ScheduleAsync(owner, "2026-12-14", "2026-12-15"));
        Assert.Equal([home], (await GetAsync(owner, $"changes?since={cursor}")).GetProperty("calendars").EnumerateArray().Select(each => each.GetInt64()));
        Assert.Contains("Choose one of these colors", await ProblemAsync(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{home}", new { color = "mauve" })));
        await ProblemAsync(await owner.PatchAsJsonAsync("/api/calendar/calendars/999", new { shown = true }), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Weeks_start_on_the_day_each_person_chooses_wherever_they_open_it()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        // Nothing until they've said, which leaves it to the browser.
        Assert.Equal(JsonValueKind.Null, (await GetAsync(owner, "settings")).GetProperty("weekStart").ValueKind);

        foreach (var day in new[] { "monday", "sunday", "monday" })
            Assert.Equal(day, (await Ok(await owner.PutAsJsonAsync("/api/calendar/settings", new { weekStart = day }))).GetProperty("weekStart").GetString());
        foreach (var other in new[] { "saturday", "Monday", "", null })
            Assert.Contains("sunday or monday", await ProblemAsync(await owner.PutAsJsonAsync("/api/calendar/settings", new { weekStart = other }), HttpStatusCode.BadRequest));
        Assert.Equal("monday", (await GetAsync(await host.SignInAsync("owner"), "settings")).GetProperty("weekStart").GetString());
        Assert.Equal(JsonValueKind.Null, (await GetAsync(member, "settings")).GetProperty("weekStart").ValueKind);
    }

    [Fact]
    public async Task Calendar_settings_refuse_requests_from_a_tab_left_on_a_different_account()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var ownerId = (await Ok(await owner.GetAsync("/api/session"))).GetProperty("user").GetProperty("id").GetString()!;
        const string header = "X-Homebase-Calendar-User";
        const string path = "/api/calendar/settings";

        using var save = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(new { weekStart = "monday" }) };
        save.Headers.Add(header, ownerId);
        Assert.Equal("monday", (await Ok(await owner.SendAsync(save))).GetProperty("weekStart").GetString());

        using var staleSave = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(new { weekStart = "sunday" }) };
        staleSave.Headers.Add(header, ownerId);
        await ProblemAsync(await member.SendAsync(staleSave), HttpStatusCode.Conflict);

        using var staleRead = new HttpRequestMessage(HttpMethod.Get, path);
        staleRead.Headers.Add(header, ownerId);
        await ProblemAsync(await member.SendAsync(staleRead), HttpStatusCode.Conflict);
        Assert.Equal(JsonValueKind.Null, (await GetAsync(member, "settings")).GetProperty("weekStart").ValueKind);
    }

    [Fact]
    public async Task A_calendar_can_have_any_of_the_colors_and_a_new_one_takes_one_that_isnt_taken()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await ConnectAsync(host, owner, _home.ICloud());
        var home = (await CalendarsAsync(owner))["Home"].GetProperty("id").GetInt64();
        foreach (var color in CalendarColors.All)
            Assert.Equal(color, (await Ok(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{home}", new { color }))).GetProperty("color").GetString());

        Assert.Equal(16, CalendarColors.All.Distinct().Count());
        // Mail's eight first, then the rest, then round again.
        Assert.Equal("blue", CalendarColors.Next([]));
        Assert.Equal("red", CalendarColors.Next([.. CalendarColors.All.Take(8)]));
        Assert.Equal("blue", CalendarColors.Next(CalendarColors.All));
    }

    [Fact]
    public async Task An_event_opens_to_all_it_is()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);
        await ConnectAsync(host, owner, _home.ICloud());
        var events = (await GetAsync(owner, "events?from=2026-12-14&to=2026-12-15&zone=America/Los_Angeles")).GetProperty("events").EnumerateArray()
            .ToDictionary(each => each.GetProperty("title").GetString()!);

        var plan = await GetAsync(owner, $"events/{events["Planning"].GetProperty("id").GetString()}");
        string? Text(string name) => plan.GetProperty(name).GetString();
        Assert.Equal(("2026-12-14T17:00:00Z", "2026-12-14T18:00:00Z", "America/Los_Angeles"), (Text("start"), Text("end"), Text("timeZone")));
        Assert.Equal(("Room 5", "https://meet.google.com/abc-defg-hij", "tentative"), (Text("location"), Text("video"), Text("answer")));
        Assert.StartsWith("https://www.google.com/calendar/event", Text("link"));
        Assert.Equal("<b>Agenda</b><br>One", plan.GetProperty("notes").GetProperty("html").GetString());
        Assert.Equal("Agenda\nOne", plan.GetProperty("notes").GetProperty("text").GetString());
        Assert.Equal(["Pat accepted True", "someone@gmail.com tentative False"], plan.GetProperty("guests").EnumerateArray().Select(guest =>
            $"{guest.GetProperty("name").GetString() ?? guest.GetProperty("email").GetString()} {guest.GetProperty("answer").GetString()} {guest.GetProperty("organizer").GetBoolean()}"));

        // One day of something at the same time on every clock, asked for from where it was seen.
        var pill = await GetAsync(owner, $"events/{events["Pill"].GetProperty("id").GetString()}?zone=America/Los_Angeles");
        Assert.Equal(("2026-12-14T16:00:00Z", true), (pill.GetProperty("start").GetString(), pill.GetProperty("repeating").GetBoolean()));
        var trip = await GetAsync(owner, $"events/{events["Trip"].GetProperty("id").GetString()}");
        Assert.Equal(("2026-12-14", "2026-12-16", true, true), (trip.GetProperty("start").GetString(), trip.GetProperty("end").GetString(),
            trip.GetProperty("allDay").GetBoolean(), trip.GetProperty("busy").GetBoolean()));

        foreach (var nothing in new[] { "0", "999", "nonsense", "1-nonsense", "1-20261214", $"{pill.GetProperty("id").GetString()![..1]}-20200101T080000" })
            await ProblemAsync(await owner.GetAsync($"/api/calendar/events/{nothing}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Google_events_keep_both_offsets_when_clocks_go_back()
    {
        var mine = _home.Google.Calendars[_home.Google.Address];
        mine.Put("early", TestGoogle.At("2026-11-01T01:30:00-07:00"), TestGoogle.At("2026-11-01T01:15:00-08:00"), "Early");
        mine.Put("late", TestGoogle.At("2026-11-01T01:30:00-08:00"), TestGoogle.At("2026-11-01T02:00:00-08:00"), "Late",
            new { recurrence = new[] { "RRULE:FREQ=MONTHLY;COUNT=6" } });
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);

        var events = (await GetAsync(owner, "events?from=2026-11-01&to=2026-11-02")).GetProperty("events").EnumerateArray().ToArray();
        Assert.Equal(["2026-11-01T08:30:00Z", "2026-11-01T09:30:00Z"], events.Select(each => each.GetProperty("start").GetString()));
        Assert.Equal(["2026-11-01T09:15:00Z", "2026-11-01T10:00:00Z"], events.Select(each => each.GetProperty("end").GetString()));
        var late = await GetAsync(owner, $"events/{events[1].GetProperty("id").GetString()}");
        Assert.Equal("2026-11-01T09:30:00Z", late.GetProperty("start").GetString());
        Assert.Equal(["2027-04-01T08:30:00Z Late"], await ScheduleAsync(owner, "2027-04-01", "2027-04-02"));
    }

    [Theory]
    [InlineData("RRULE:FREQ=HOURLY", null, true)]
    [InlineData("RRULE:FREQ=HOURLY;COUNT=1200;BYMINUTE=0", "RRULE:FREQ=HOURLY;COUNT=1200;BYMINUTE=30", true)]
    [InlineData("RRULE:FREQ=HOURLY;COUNT=2000", null, false)]
    public async Task The_schedule_says_when_expansion_reaches_a_limit(string rule, string? otherRule, bool truncated)
    {
        _home.Dav.Calendars["home"].Put("dense.ics", TestCalDav.Event("dense", ":20261101T000000Z", "Dense",
            otherRule is null ? [rule] : [rule, otherRule]));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await ConnectAsync(host, owner, _home.ICloud());

        var wide = await GetAsync(owner, "events?from=2026-11-01&to=2027-01-30");
        Assert.Equal(truncated, wide.GetProperty("truncated").GetBoolean());
        Assert.Equal(2000, wide.GetProperty("events").EnumerateArray().Count(each => each.GetProperty("title").GetString() == "Dense"));

        var narrow = await GetAsync(owner, "events?from=2026-11-01&to=2026-11-02");
        Assert.False(narrow.GetProperty("truncated").GetBoolean());
        Assert.Equal(otherRule is null ? 24 : 48, narrow.GetProperty("events").GetArrayLength());
    }

    [Theory]
    [InlineData("from=2026-12-14&to=2026-12-14")]
    [InlineData("from=2026-12-14&to=2026-12-13")]
    [InlineData("from=2020-01-01&to=2026-12-13")]
    [InlineData("from=2026-12-14")]
    [InlineData("from=today&to=tomorrow")]
    [InlineData("from=0001-01-01&to=0001-01-02")]
    // Whose nine o'clock isn't said.
    [InlineData("from=2026-12-14T09:00:00&to=2026-12-14T10:00:00")]
    [InlineData("from=2026-12-14&to=2026-12-15&zone=Mars/Olympus")]
    public async Task A_range_that_isnt_one_is_refused_in_words(string query)
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        Assert.NotEmpty(await ProblemAsync(await owner.GetAsync("/api/calendar/events?" + query), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Opening_the_schedule_has_a_fresh_look_and_whoever_is_waiting_hears_what_it_found()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = await _home.ConnectGoogleAsync(host, owner);
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        var passes = engine.Status(id)!.Passes;

        // Only just looked at, it isn't looked at again for being opened.
        var cursor = (await GetAsync(owner, "events?from=2026-12-01&to=2027-01-01")).GetProperty("cursor").GetInt64();
        await Task.Delay(100);
        Assert.Equal(passes, engine.Status(id)!.Passes);

        var waiting = GetAsync(owner, $"changes?since={cursor}&wait=20");
        _home.Google.Calendars[_home.Google.Address].Put("new", TestGoogle.Day("2026-12-20"), TestGoogle.Day("2026-12-21"), "New");
        await Task.Delay(100);
        Assert.False(waiting.IsCompleted);
        _home.Clock.Advance(TimeSpan.FromMinutes(1));
        await GetAsync(owner, "events?from=2026-12-01&to=2027-01-01");

        var heard = await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(heard.GetProperty("calendars").EnumerateArray());
        Assert.Equal(2, (await ScheduleAsync(owner, "2026-12-01", "2027-01-01")).Length);
        // Nothing since, and a cursor from a copy that's since been put back from a backup.
        var now = heard.GetProperty("cursor").GetInt64();
        Assert.Empty((await GetAsync(owner, $"changes?since={now}")).GetProperty("calendars").EnumerateArray());
        Assert.True((await GetAsync(owner, $"changes?since={now + 100}")).GetProperty("reset").GetBoolean());
    }
}
