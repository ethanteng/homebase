using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// Being reminded of events of the person's own calendar, through the API. It starts on the first of March 2027, a Monday,
/// at four in the morning in Los Angeles, where the clocks go forward on the 14th.
/// </summary>
public sealed class RemindersTests : IAsyncDisposable
{
    private const string Here = "America/Los_Angeles";

    private readonly CalendarHousehold _home = new();

    public RemindersTests() => At("2027-03-01T12:00:00Z");

    public ValueTask DisposeAsync() => _home.DisposeAsync();

    /// <summary>Makes it a certain time. The clock goes on from there.</summary>
    private void At(string moment) => _home.Clock.Advance(DateTimeOffset.Parse(moment) - _home.Clock.GetUtcNow());

    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;
    private static string Minutes(JsonElement of) => string.Join(' ', of.GetProperty("reminders").EnumerateArray().Select(each => each.GetInt32()));

    private static object Timed(string title, string start, string end, int[]? reminders = null, string? repeat = null) =>
        new { title, allDay = false, start, end, zone = Here, reminders, repeat };
    private static object Days(string title, string start, string end, int[]? reminders = null) => new { title, allDay = true, start, end, reminders };

    private static async Task<JsonElement> AddAsync(HttpClient client, object draft) => await Ok(await client.PostAsJsonAsync($"/api/calendar/events?zone={Here}", draft));
    private static Task<HttpResponseMessage> ChangeAsync(HttpClient client, string id, object draft) => client.PatchAsJsonAsync($"/api/calendar/events/{id}?zone={Here}", draft);
    private static Task<JsonElement> EventAsync(HttpClient client, string id) => GetAsync(client, $"events/{id}?zone={Here}");

    /// <summary>What there is to remind somebody of, as "when title".</summary>
    private static async Task<string[]> DueAsync(HttpClient client, string zone = Here) =>
        [.. (await GetAsync(client, $"reminders?zone={zone}")).GetProperty("reminders").EnumerateArray().Select(each => $"{Text(each, "at")} {Text(each.GetProperty("event"), "title")}")];

    private static async Task SeenAsync(HttpClient client, string id, string at) => await Ok(await client.PostAsJsonAsync($"/api/calendar/reminders/seen?zone={Here}", new { @event = id, at }));

    [Fact]
    public async Task A_new_event_has_the_persons_usual_reminder_unless_they_say_otherwise()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);

        Assert.Equal("10", Minutes(await GetAsync(owner, "settings")));
        Assert.Equal("10", Minutes(await AddAsync(owner, Timed("Dentist", "2027-03-02T08:30", "2027-03-02T09:30"))));
        Assert.Empty(Minutes(await AddAsync(owner, Timed("Lunch", "2027-03-02T12:00", "2027-03-02T13:00", []))));
        Assert.Equal("0 30 1440", Minutes(await AddAsync(owner, Timed("Flight", "2027-03-02T14:00", "2027-03-02T16:00", [1440, 30, 0, 30]))));
        // For one that's all day, it's nine on the day itself.
        Assert.Equal("-540", Minutes(await AddAsync(owner, Days("Holiday", "2027-03-05", "2027-03-06"))));

        // Said on its own, the day their weeks start on stays as it was, and the other way round.
        await Ok(await owner.PutAsJsonAsync("/api/calendar/settings", new { weekStart = "monday" }));
        var settings = await Ok(await owner.PutAsJsonAsync("/api/calendar/settings", new { reminders = new[] { 2880 } }));
        Assert.Equal(("monday", "2880"), (Text(settings, "weekStart"), Minutes(settings)));
        Assert.Equal("2880", Minutes(await Ok(await owner.PutAsJsonAsync("/api/calendar/settings", new { weekStart = "sunday" }))));
        Assert.Equal("2880", Minutes(await AddAsync(owner, Timed("Recital", "2027-03-09T18:00", "2027-03-09T19:00"))));
        Assert.Equal("2340", Minutes(await AddAsync(owner, Days("Fair", "2027-03-09", "2027-03-10"))));
        Assert.Empty(Minutes(await Ok(await owner.PutAsJsonAsync("/api/calendar/settings", new { reminders = Array.Empty<int>() }))));
        Assert.Empty(Minutes(await AddAsync(owner, Timed("Walk", "2027-03-09T18:00", "2027-03-09T19:00"))));
        Assert.Equal("10", Minutes(await GetAsync(member, "settings")));

        // What can't be is said, and nothing of it is kept.
        foreach (var wrong in new[] { [-5], [50_000], new[] { 1, 2, 3, 4, 5, 6 } })
        {
            await ProblemAsync(await owner.PutAsJsonAsync("/api/calendar/settings", new { weekStart = "monday", reminders = wrong }), HttpStatusCode.BadRequest);
            await ProblemAsync(await owner.PostAsJsonAsync($"/api/calendar/events?zone={Here}", Timed("Never", "2027-03-03T08:30", "2027-03-03T09:30", wrong)), HttpStatusCode.BadRequest);
        }
        await ProblemAsync(await owner.PutAsJsonAsync("/api/calendar/settings", new { }), HttpStatusCode.BadRequest);
        Assert.Equal("sunday", Text(await GetAsync(owner, "settings"), "weekStart"));
        Assert.DoesNotContain(await ScheduleAsync(owner, "2027-03-03", "2027-03-04"), each => each.Contains("Never"));
    }

    [Fact]
    public async Task A_phone_is_told_of_those_days_ahead_for_its_system_to_remind_of_while_it_is_closed()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await AddAsync(owner, Timed("Dentist", "2027-03-01T08:30", "2027-03-01T09:30", [30]));
        await AddAsync(owner, Timed("Lesson", "2027-03-02T09:00", "2027-03-02T10:00", [60], repeat: "FREQ=WEEKLY;BYDAY=TU"));
        await AddAsync(owner, Timed("Far off", "2027-03-20T09:00", "2027-03-20T10:00", [10]));
        // The web's are those whose time has come, and those within the hour: none, four hours before the first.
        Assert.Empty(await DueAsync(owner));
        string[] ahead = [.. (await GetAsync(owner, $"reminders?zone={Here}&days=8")).GetProperty("reminders").EnumerateArray()
            .Select(each => $"{Text(each, "at")} {Text(each.GetProperty("event"), "title")}")];
        // The next week's lesson is reminded of four hours after eight days from now.
        Assert.Equal(["2027-03-01T16:00:00Z Dentist", "2027-03-02T16:00:00Z Lesson"], ahead);
        await ProblemAsync(await owner.GetAsync($"/api/calendar/reminders?zone={Here}&days=9"), HttpStatusCode.BadRequest);
        await ProblemAsync(await owner.GetAsync($"/api/calendar/reminders?zone={Here}&days=0"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task One_is_told_of_from_its_time_until_it_is_seen_or_the_event_is_over()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var dentist = Text(await AddAsync(owner, Timed("Dentist", "2027-03-02T08:30", "2027-03-02T09:30", [30, 1440])), "id");

        Assert.Empty(await DueAsync(owner));
        // A little early, so that whatever's open shows it on time.
        At("2027-03-01T16:00:00Z");
        Assert.Equal(["2027-03-01T16:30:00Z Dentist"], await DueAsync(owner));
        At("2027-03-01T20:00:00Z");
        var due = (await GetAsync(owner, $"reminders?zone={Here}"));
        Assert.StartsWith("2027-03-01T20:00:0", Text(due, "now"));
        Assert.Equal((1440, dentist, "2027-03-02T16:30:00Z"), (due.GetProperty("reminders")[0].GetProperty("minutes").GetInt32(), Text(due.GetProperty("reminders")[0].GetProperty("event"), "id"),
            Text(due.GetProperty("reminders")[0].GetProperty("event"), "start")));
        Assert.Empty(await DueAsync(member));

        // Seen by its owner and nobody else, it's gone wherever they look, and the next one isn't.
        await SeenAsync(member, dentist, "2027-03-01T16:30:00Z");
        Assert.Single(await DueAsync(owner));
        await SeenAsync(owner, dentist, "2027-03-01T16:30:00Z");
        Assert.Empty(await DueAsync(await host.SignInAsync("owner")));
        At("2027-03-02T16:05:00Z");
        Assert.Equal(["2027-03-02T16:00:00Z Dentist"], await DueAsync(owner));
        // Sent late, from somewhere that was away, the first says nothing of the second.
        await SeenAsync(owner, dentist, "2027-03-01T16:30:00Z");
        Assert.Single(await DueAsync(owner));

        At("2027-03-02T17:00:00Z");
        Assert.Single(await DueAsync(owner));
        At("2027-03-02T17:30:01Z");
        Assert.Empty(await DueAsync(owner));

        // One that isn't there has nothing to show, which is what was asked for.
        await Ok(await owner.DeleteAsync($"/api/calendar/events/{dentist}"));
        await SeenAsync(owner, dentist, "2027-03-02T16:00:00Z");
        await SeenAsync(owner, "nothing", "2027-03-02T16:00:00Z");
        await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/reminders/seen", new { @event = dentist, at = "soon" }), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Anonymous().GetAsync("/api/calendar/reminders")).StatusCode);
    }

    [Fact]
    public async Task One_whose_time_had_gone_by_when_the_event_was_made_or_changed_is_not_told_of()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        At("2027-03-02T01:00:00Z");
        var made = await AddAsync(owner, Timed("Dentist", "2027-03-02T08:30", "2027-03-02T09:30", [30, 1440]));
        Assert.Empty(await DueAsync(owner));
        // Every day, a week before: the first seven have gone by already.
        await AddAsync(owner, Timed("Pills", "2027-03-02T07:00", "2027-03-02T07:05", [10080], "FREQ=DAILY"));
        Assert.Empty(await DueAsync(owner));

        At("2027-03-02T16:10:00Z");
        Assert.Equal(["2027-03-02T15:00:00Z Pills", "2027-03-02T16:00:00Z Dentist"], await DueAsync(owner));
        // Put off to the afternoon by somebody who was just told, they're told again when that comes.
        var later = await Ok(await ChangeAsync(owner, Text(made, "id"), new { allDay = false, start = "2027-03-02T15:00", end = "2027-03-02T16:00", zone = Here }));
        Assert.Equal("30 1440", Minutes(later));
        Assert.Equal(["2027-03-02T15:00:00Z Pills"], await DueAsync(owner));
        At("2027-03-02T22:31:00Z");
        Assert.Contains("2027-03-02T22:30:00Z Dentist", await DueAsync(owner));
    }

    [Fact]
    public async Task Days_before_are_the_clocks_and_an_all_day_event_is_for_the_morning()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        // The clocks go forward at two on Sunday the 14th.
        await AddAsync(owner, Timed("Church", "2027-03-14T09:00", "2027-03-14T10:00", [1440]));
        await AddAsync(owner, Timed("Brunch", "2027-03-14T09:30", "2027-03-14T11:00", [1439]));
        await AddAsync(owner, Days("Pi day", "2027-03-14", "2027-03-15", [-540, 900]));
        At("2027-03-13T17:30:00Z");
        Assert.Equal(["2027-03-13T16:31:00Z Brunch", "2027-03-13T17:00:00Z Church", "2027-03-13T17:00:00Z Pi day"], await DueAsync(owner));
        // Nine in the morning, which is an hour sooner than it was the day before; and wherever they are by then.
        At("2027-03-14T15:30:00Z");
        Assert.Contains("2027-03-14T16:00:00Z Pi day", await DueAsync(owner));
        Assert.Contains("2027-03-14T13:00:00Z Pi day", await DueAsync(owner, "America/New_York"));
        // It's still going until their day ends.
        At("2027-03-15T06:30:00Z");
        Assert.Equal(["2027-03-13T17:00:00Z Pi day", "2027-03-14T16:00:00Z Pi day"], await DueAsync(owner));
        At("2027-03-15T07:00:01Z");
        Assert.Empty(await DueAsync(owner));
    }

    [Fact]
    public async Task Each_time_of_a_repeating_event_has_its_own()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await AddAsync(owner, Timed("Stand-up", "2027-03-02T09:00", "2027-03-02T09:15", [10], "FREQ=DAILY"));

        At("2027-03-02T16:55:00Z");
        await SeenAsync(owner, await OnAsync(owner, 2), "2027-03-02T16:50:00Z");
        Assert.Empty(await DueAsync(owner));
        At("2027-03-03T16:55:00Z");
        Assert.Equal(["2027-03-03T16:50:00Z Stand-up"], await DueAsync(owner));

        // One of them changed, then that and the rest, then all of them.
        Assert.Equal("60", Minutes(await Ok(await ChangeAsync(owner, await OnAsync(owner, 5), new { which = "one", reminders = new[] { 60 } }))));
        Assert.Equal(("10", "60", "10"), (Minutes(await EventAsync(owner, await OnAsync(owner, 4))), Minutes(await EventAsync(owner, await OnAsync(owner, 5))), Minutes(await EventAsync(owner, await OnAsync(owner, 6)))));
        Assert.Equal("0", Minutes(await Ok(await ChangeAsync(owner, await OnAsync(owner, 6), new { which = "all", reminders = new[] { 0 } }))));
        // What was changed of one stays changed.
        Assert.Equal(("0", "60"), (Minutes(await EventAsync(owner, await OnAsync(owner, 4))), Minutes(await EventAsync(owner, await OnAsync(owner, 5)))));
        Assert.Empty(Minutes(await Ok(await ChangeAsync(owner, await OnAsync(owner, 8), new { which = "later", reminders = Array.Empty<int>() }))));
        Assert.Equal(("0", ""), (Minutes(await EventAsync(owner, await OnAsync(owner, 7))), Minutes(await EventAsync(owner, await OnAsync(owner, 9)))));
        At("2027-03-05T16:05:00Z");
        Assert.Equal(["2027-03-05T16:00:00Z Stand-up"], await DueAsync(owner));
        At("2027-03-09T17:05:00Z");
        Assert.Empty(await DueAsync(owner));
    }

    [Fact]
    public async Task Made_all_day_and_back_it_is_as_many_days_before()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = Text(await AddAsync(owner, Timed("Trip", "2027-03-09T08:30", "2027-03-09T09:30", [30, 2880])), "id");
        var days = new { allDay = true, start = "2027-03-09", end = "2027-03-10" };
        var hours = new { allDay = false, start = "2027-03-09T08:30", end = "2027-03-09T09:30", zone = Here };
        Assert.Equal("-540 2340", Minutes(await Ok(await ChangeAsync(owner, id, days))));
        Assert.Equal("10 2880", Minutes(await Ok(await ChangeAsync(owner, id, hours))));
        Assert.Contains("after it starts", await ProblemAsync(await ChangeAsync(owner, id, new { reminders = new[] { -540 } }), HttpStatusCode.BadRequest));
        // Of a series too, with one of them at a time of its own, which stays at it.
        var first = Text(await AddAsync(owner, Timed("Camp", "2027-03-16T08:00", "2027-03-16T09:00", [30], "FREQ=DAILY;UNTIL=20270318")), "id");
        var second = Text((await GetAsync(owner, $"events?from=2027-03-17&to=2027-03-18&zone={Here}")).GetProperty("events")[0], "id");
        await Ok(await ChangeAsync(owner, second, new { which = "one", allDay = false, start = "2027-03-17T10:00", end = "2027-03-17T11:00", zone = Here }));
        await Ok(await ChangeAsync(owner, first, new { which = "all", allDay = true, start = "2027-03-16", end = "2027-03-17" }));
        var camp = (await GetAsync(owner, $"events?from=2027-03-16&to=2027-03-19&zone={Here}")).GetProperty("events").EnumerateArray().Select(each => (Text(each, "start"), Text(each, "id"))).ToList();
        Assert.Equal(["2027-03-16", "2027-03-17T17:00:00Z", "2027-03-18"], camp.Select(each => each.Item1));
        Assert.Equal(("-540", "10", "-540"), (Minutes(await EventAsync(owner, camp[0].Item2)), Minutes(await EventAsync(owner, camp[1].Item2)), Minutes(await EventAsync(owner, camp[2].Item2))));
    }

    private static async Task<string> OnAsync(HttpClient client, int day) =>
        Text((await GetAsync(client, $"events?from=2027-03-{day:00}&to=2027-03-{day + 1:00}&zone={Here}")).GetProperty("events")[0], "id");

    /// <summary>What reminds of each of these days' events.</summary>
    private static async Task<string[]> EachAsync(HttpClient client, params int[] days)
    {
        var each = new List<string>();
        foreach (var day in days) each.Add(Minutes(await EventAsync(client, await OnAsync(client, day))));
        return [.. each];
    }

    [Fact]
    public async Task What_is_said_of_an_all_day_time_is_something_else_of_the_rest()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await AddAsync(owner, Timed("Stand-up", "2027-03-08T09:00", "2027-03-08T09:15", [10], "FREQ=DAILY"));
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 10), new { which = "one", allDay = true, start = "2027-03-10", end = "2027-03-11", reminders = new[] { -540 } }));
        // Off for all of them, it's off for that one too, which had only what the rest have in an all-day event's way.
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 9), new { which = "all", reminders = Array.Empty<int>() }));
        Assert.Equal(["", "", ""], await EachAsync(owner, 9, 10, 11));
        // Chosen while looking at the all-day one, as the form has it there.
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 10), new { which = "all", reminders = new[] { -540, 900 } }));
        Assert.Equal(["10 1440", "-540 900", "10 1440"], await EachAsync(owner, 9, 10, 11));
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 10), new { which = "later", reminders = new[] { 2340 } }));
        Assert.Equal(["10 1440", "2340", "2880"], await EachAsync(owner, 9, 10, 11));
    }

    [Fact]
    public async Task Nothing_else_that_changes_makes_one_that_has_not_been_seen_go_or_one_that_has_come_back()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await AddAsync(owner, Timed("Review", "2027-03-10T09:00", "2027-03-10T10:00", [1440], "FREQ=DAILY"));
        At("2027-03-09T18:00:00Z");
        string[] due = ["2027-03-09T17:00:00Z Review"];
        Assert.Equal(due, await DueAsync(owner));
        // Another time of it changed, another deleted, and this one given a place.
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 20), new { which = "one", location = "Room 4" }));
        await Ok(await owner.DeleteAsync($"/api/calendar/events/{await OnAsync(owner, 21)}?which=one&zone={Here}"));
        Assert.Equal(due, await DueAsync(owner));
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 10), new { which = "one", location = "Room 5" }));
        Assert.Equal(due, await DueAsync(owner));
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 12), new { which = "all", notes = "Bring figures" }));
        Assert.Equal(due, await DueAsync(owner));

        // Seen, it stays seen, though the rest from there on become another event, with another name.
        await SeenAsync(owner, await OnAsync(owner, 10), "2027-03-09T17:00:00Z");
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 10), new { which = "later", title = "Figures" }));
        Assert.Empty(await DueAsync(owner));
        // At another time, or more often, what's gone by has gone by, and what's to come hasn't.
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 10), new { which = "all", allDay = false, start = "2027-03-10T08:00", end = "2027-03-10T09:00", zone = Here }));
        Assert.Empty(await DueAsync(owner));
        At("2027-03-10T17:30:00Z");
        Assert.Equal(["2027-03-10T16:00:00Z Figures"], await DueAsync(owner));
    }

    [Fact]
    public async Task Pending_reminders_survive_a_change_to_the_series_end_date()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await AddAsync(owner, Timed("Stand-up", "2027-03-08T09:00", "2027-03-08T09:15", [10], "FREQ=DAILY;UNTIL=20270312"));
        At("2027-03-09T16:55:00Z");
        string[] due = ["2027-03-09T16:50:00Z Stand-up"];
        Assert.Equal(due, await DueAsync(owner));

        await Ok(await ChangeAsync(owner, await OnAsync(owner, 9), new { which = "all", repeat = "FREQ=DAILY;UNTIL=20270319" }));
        Assert.Equal(due, await DueAsync(owner));
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 9), new { which = "all", repeat = "FREQ=DAILY;UNTIL=20270310" }));
        Assert.Equal(due, await DueAsync(owner));

        // Changing how it reminds still drops a reminder whose time went by.
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 9), new { which = "all", reminders = new[] { 15 } }));
        Assert.Empty(await DueAsync(owner));
    }

    [Fact]
    public async Task Dismissals_follow_both_exceptions_when_their_old_and_new_recurrence_ids_overlap()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await AddAsync(owner, Timed("Stand-up", "2027-03-08T09:00", "2027-03-08T09:15", [2880], "FREQ=DAILY"));
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 10), new { which = "one", allDay = false, start = "2027-03-10T11:00", end = "2027-03-10T11:15", zone = Here }));
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 11), new { which = "one", allDay = false, start = "2027-03-11T11:00", end = "2027-03-11T11:15", zone = Here }));
        At("2027-03-09T19:05:00Z");
        Assert.Contains("2027-03-08T19:00:00Z Stand-up", await DueAsync(owner));
        Assert.Contains("2027-03-09T19:00:00Z Stand-up", await DueAsync(owner));
        await SeenAsync(owner, await OnAsync(owner, 10), "2027-03-08T19:00:00Z");
        await SeenAsync(owner, await OnAsync(owner, 11), "2027-03-09T19:00:00Z");

        await Ok(await ChangeAsync(owner, await OnAsync(owner, 12), new { which = "all", allDay = false, start = "2027-03-13T09:00", end = "2027-03-13T09:15", zone = Here }));
        var due = await DueAsync(owner);
        Assert.DoesNotContain("2027-03-08T19:00:00Z Stand-up", due);
        Assert.DoesNotContain("2027-03-09T19:00:00Z Stand-up", due);
    }

    [Fact]
    public async Task One_seen_of_a_time_that_stays_where_it_was_stays_seen_when_the_rest_move()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await AddAsync(owner, Timed("Stand-up", "2027-03-08T09:00", "2027-03-08T09:15", [1440], "FREQ=DAILY"));
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 10), new { which = "one", allDay = false, start = "2027-03-10T11:00", end = "2027-03-10T11:15", zone = Here }));
        At("2027-03-09T19:05:00Z");
        Assert.Equal(["2027-03-09T19:00:00Z Stand-up"], await DueAsync(owner));
        await SeenAsync(owner, await OnAsync(owner, 10), "2027-03-09T19:00:00Z");
        At("2027-03-09T20:00:00Z");
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 11), new { which = "all", allDay = false, start = "2027-03-11T10:00", end = "2027-03-11T10:15", zone = Here }));
        Assert.Equal("2027-03-10T19:00:00Z", Text((await GetAsync(owner, $"events?from=2027-03-10&to=2027-03-11&zone={Here}")).GetProperty("events")[0], "start"));
        Assert.Empty(await DueAsync(owner));
        // And from one on, which is another event.
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 9), new { which = "later", allDay = false, start = "2027-03-09T08:00", end = "2027-03-09T08:15", zone = Here }));
        Assert.Empty(await DueAsync(owner));
    }

    [Fact]
    public async Task What_the_rest_had_is_what_they_have_when_more_is_said_from_a_time_of_the_other_kind()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await AddAsync(owner, Timed("Stand-up", "2027-03-08T09:00", "2027-03-08T09:15", [30], "FREQ=DAILY"));
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 10), new { which = "one", allDay = true, start = "2027-03-10", end = "2027-03-11", reminders = new[] { -540 } }));
        await Ok(await ChangeAsync(owner, await OnAsync(owner, 10), new { which = "all", reminders = new[] { -540, 900 } }));
        Assert.Equal(["30 1440", "-540 900", "30 1440"], await EachAsync(owner, 9, 10, 11));
    }

    [Fact]
    public async Task A_meeting_somebody_else_books_or_moves_is_told_of_however_late()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await Ok(await owner.PutAsJsonAsync("/api/calendar/settings", new { reminders = new[] { 1440 } }));
        await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam", shown = "Sam Rivera" }));
        await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = "Coffee", minutes = 60, zone = Here, notice = 0, hours = new[] { new { day = "tuesday", from = "08:00", to = "17:00" }, new { day = "wednesday", from = "08:00", to = "17:00" } }, address = "Blue Door Café" }));
        var booker = host.Anonymous();
        At("2027-03-01T20:00:00Z");
        var booked = await Ok(await booker.PostAsJsonAsync("/api/book/sam/coffee", new { start = "2027-03-02T18:00:00Z", name = "Lee Park", email = "lee@example.com", request = Guid.NewGuid().ToString() }));
        Assert.Equal(["2027-03-01T18:00:00Z Coffee – Lee Park"], await DueAsync(owner));
        await SeenAsync(owner, await OnAsync(owner, 2), "2027-03-01T18:00:00Z");
        Assert.Empty(await DueAsync(owner));
        // Sooner than it was, which they haven't been told.
        await Ok(await booker.PostAsJsonAsync($"/api/book/manage/{Text(booked, "manage")}/move", new { start = "2027-03-02T17:00:00Z" }));
        Assert.Equal(["2027-03-01T17:00:00Z Coffee – Lee Park"], await DueAsync(owner));
    }

    [Fact]
    public async Task An_all_day_one_seen_in_one_place_has_been_seen_further_west()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = Text(await AddAsync(owner, Days("Holiday", "2027-03-05", "2027-03-06", [-540, -1080])), "id");
        At("2027-03-05T14:05:00Z");
        Assert.Equal(["2027-03-05T14:00:00Z Holiday"], await DueAsync(owner, "America/New_York"));
        await Ok(await owner.PostAsJsonAsync("/api/calendar/reminders/seen?zone=America/New_York", new { @event = id, at = "2027-03-05T14:00:00Z" }));
        Assert.Empty(await DueAsync(owner, "America/New_York"));
        At("2027-03-05T17:05:00Z");
        Assert.Empty(await DueAsync(owner));
        // The evening's is still to come, wherever they are by then.
        At("2027-03-06T02:05:00Z");
        Assert.Equal(["2027-03-06T02:00:00Z Holiday"], await DueAsync(owner));
    }

    [Fact]
    public async Task What_is_booked_into_it_is_a_new_event_and_what_comes_from_elsewhere_is_not()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await Ok(await owner.PutAsJsonAsync("/api/calendar/settings", new { reminders = new[] { 60 } }));
        await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam", shown = "Sam Rivera" }));
        await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", new { name = "Coffee", minutes = 60, zone = Here, notice = 0, hours = new[] { new { day = "tuesday", from = "08:00", to = "17:00" } }, address = "Blue Door Café" }));
        var booker = host.Anonymous();
        var booked = await Ok(await booker.PostAsJsonAsync("/api/book/sam/coffee", new { start = "2027-03-02T18:00:00Z", name = "Lee Park", email = "lee@example.com", request = Guid.NewGuid().ToString() }));
        var meeting = (await GetAsync(owner, $"events?from=2027-03-02&to=2027-03-03&zone={Here}")).GetProperty("events")[0];
        Assert.Equal("60", Minutes(await EventAsync(owner, Text(meeting, "id"))));
        // Whoever booked it has a file of it for their own calendar, which the person's reminder is no part of.
        Assert.DoesNotContain("VALARM", await booker.GetStringAsync($"/api/book/manage/{Text(booked, "manage")}/calendar"));
        await Ok(await booker.PostAsJsonAsync($"/api/book/manage/{Text(booked, "manage")}/move", new { start = "2027-03-02T20:00:00Z" }));
        At("2027-03-02T19:05:00Z");
        Assert.Equal(["2027-03-02T19:00:00Z Coffee – Lee Park"], await DueAsync(owner));

        // Another calendar's app reminds them of what's in that, and may still once it's here as well.
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("party.ics", TestCalDav.Event("party", ":20270303T200000Z", "Party", "DTEND:20270303T210000Z",
            "BEGIN:VALARM\r\nACTION:DISPLAY\r\nTRIGGER:-P1D\r\nDESCRIPTION:Party\r\nEND:VALARM"));
        var account = await ConnectAsync(host, owner, _home.ICloud());
        Assert.Single(await DueAsync(owner));
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{account}"));
        var party = (await GetAsync(owner, $"events?from=2027-03-03&to=2027-03-04&zone={Here}")).GetProperty("events")[0];
        Assert.Equal("Party", Text(party, "title"));
        Assert.Empty(Minutes(await EventAsync(owner, Text(party, "id"))));
        Assert.Single(await DueAsync(owner));
    }

    [Fact]
    public async Task One_seen_is_remembered_across_a_restart_and_a_calendar_from_before_reminders_is_kept()
    {
        string id, database;
        await using (var host = _home.Host())
        {
            var owner = await _home.OwnerAsync(host);
            id = Text(await AddAsync(owner, Timed("Dentist", "2027-03-01T08:30", "2027-03-01T09:30", [30])), "id");
            database = Path.Combine(await TestHost.UserRootAsync(owner), ".calendar", "calendar.db");
            At("2027-03-01T16:05:00Z");
            Assert.Single(await DueAsync(owner));
            await SeenAsync(owner, id, "2027-03-01T16:00:00Z");
        }
        await using (var host = _home.Host()) Assert.Empty(await DueAsync(await host.SignInAsync("owner")));

        await using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE reminded; PRAGMA user_version = 6;";
            await command.ExecuteNonQueryAsync();
        }
        await using (var host = _home.Host())
        {
            var owner = await host.SignInAsync("owner");
            Assert.Equal(["2027-03-01T16:00:00Z Dentist"], await DueAsync(owner));
            Assert.Equal("30", Minutes(await EventAsync(owner, id)));
        }
    }
}
