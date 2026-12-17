using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core.Calendar;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// Everybody's own Uncloud calendar, through the API: its events made, changed and deleted, kept through whatever becomes
/// of the rest, and booked into. It's the first of March 2027 here, a Monday, four in the morning in Los Angeles.
/// </summary>
public sealed class OwnCalendarTests : IAsyncDisposable
{
    private const string Here = "America/Los_Angeles";

    private readonly CalendarHousehold _home = new();

    public OwnCalendarTests() => _home.Clock.Advance(new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero) - DateTimeOffset.UtcNow);

    public ValueTask DisposeAsync() => _home.DisposeAsync();

    private static object Dentist(string? id = null, string? repeat = null) =>
        new { id, title = " Dentist ", allDay = false, start = "2027-03-02T08:30", end = "2027-03-02T09:30", zone = Here, location = "300 Grove St", notes = "Bring the form.\nAnd the card.", repeat };

    private static Task<HttpResponseMessage> AddAsync(HttpClient client, object draft) => client.PostAsJsonAsync($"/api/calendar/events?zone={Here}", draft);
    private static Task<HttpResponseMessage> ChangeAsync(HttpClient client, string id, object draft) => client.PatchAsJsonAsync($"/api/calendar/events/{id}?zone={Here}", draft);
    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, string id, string more = "") => client.DeleteAsync($"/api/calendar/events/{id}?zone={Here}{more}");
    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;

    private static async Task<JsonElement> OwnAsync(HttpClient client) =>
        (await GetAsync(client, "calendars")).EnumerateArray().Single(account => Text(account, "provider") == "uncloud").GetProperty("calendars").EnumerateArray().Single();

    [Fact]
    public async Task Everybody_has_a_calendar_of_their_own_with_nothing_connected()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);

        var own = await OwnAsync(owner);
        Assert.Equal(("Uncloud", "uncloud", true, true, true, true), (Text(own, "name"), Text(own, "account"), own.GetProperty("shown").GetBoolean(),
            own.GetProperty("busy").GetBoolean(), own.GetProperty("owned").GetBoolean(), own.GetProperty("writable").GetBoolean()));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (own.GetProperty("checkedAt").ValueKind, own.GetProperty("problem").ValueKind));
        // It isn't something they connected, so there's nothing to disconnect, and nobody is offered it to connect.
        Assert.Equal(0, (await GetAsync(owner, "accounts")).GetArrayLength());
        await ProblemAsync(await owner.DeleteAsync("/api/calendar/accounts/uncloud"), HttpStatusCode.NotFound);
        Assert.DoesNotContain((await GetAsync(owner, "providers")).EnumerateArray(), provider => Text(provider, "id") == "uncloud");
        await ProblemAsync(await owner.PostAsJsonAsync("/api/calendar/accounts", new { provider = "uncloud", address = "sam@example.com", password = "x" }), HttpStatusCode.BadRequest);

        var made = await Ok(await AddAsync(owner, Dentist()));
        Assert.Equal(("Dentist", "2027-03-02T16:30:00Z", "2027-03-02T17:30:00Z", Here, "300 Grove St"),
            (Text(made, "title"), Text(made, "start"), Text(made, "end"), Text(made, "timeZone"), Text(made, "location")));
        Assert.Equal("Bring the form.\nAnd the card.", Text(made.GetProperty("notes"), "text"));
        Assert.Equal((true, true, false), (made.GetProperty("canEdit").GetBoolean(), made.GetProperty("busy").GetBoolean(), made.GetProperty("canAnswer").GetBoolean()));
        Assert.Equal(["2027-03-02T16:30:00Z Dentist"], await ScheduleAsync(owner, "2027-03-01", "2027-03-08"));
        // What looks like HTML is what they typed, to see and to change.
        var markup = (await Ok(await ChangeAsync(owner, Text(made, "id"), new { notes = "Wrap it in <div>\nand <b>go</b>" }))).GetProperty("notes");
        Assert.Equal(("Wrap it in <div>\nand <b>go</b>", true), (Text(markup, "text"), Text(markup, "html").Contains("&lt;div&gt;<br>and &lt;b&gt;go&lt;/b&gt;")));

        // Nobody else sees it, or can do anything to it.
        Assert.Empty(await ScheduleAsync(member, "2027-03-01", "2027-03-08"));
        await ProblemAsync(await ChangeAsync(member, Text(made, "id"), new { title = "Mine" }), HttpStatusCode.NotFound);
        await ProblemAsync(await DeleteAsync(member, Text(made, "id")), HttpStatusCode.NotFound);
        await ProblemAsync(await AddAsync(host.Anonymous(), Dentist()), HttpStatusCode.Unauthorized);

        // Its color and whether it's shown are theirs to choose, as any calendar's are.
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{own.GetProperty("id").GetInt64()}", new { shown = false, color = "plum" }));
        Assert.Empty(await ScheduleAsync(owner, "2027-03-01", "2027-03-08"));
        Assert.Equal("plum", Text(await OwnAsync(owner), "color"));
    }

    [Fact]
    public async Task An_event_is_changed_and_deleted_but_never_over_somebody_elses_change()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var cursor = (await GetAsync(owner, "changes")).GetProperty("cursor").GetInt64();
        var made = await Ok(await AddAsync(owner, Dentist()));
        var id = Text(made, "id");
        Assert.Equal([(await OwnAsync(owner)).GetProperty("id").GetInt64()], (await GetAsync(owner, $"changes?since={cursor}")).GetProperty("calendars").EnumerateArray().Select(each => each.GetInt64()));

        // Only what's said changes, and nothing said of one is taken to be nothing.
        var changed = await Ok(await ChangeAsync(owner, id, new { title = "Dentist, Dr. Wu", location = "", version = Text(made, "version") }));
        Assert.Equal((id, "Dentist, Dr. Wu", JsonValueKind.Null, "2027-03-02T16:30:00Z", "Bring the form.\nAnd the card."),
            (Text(changed, "id"), Text(changed, "title"), changed.GetProperty("location").ValueKind, Text(changed, "start"), Text(changed.GetProperty("notes"), "text")));
        Assert.Contains("has changed", await ProblemAsync(await ChangeAsync(owner, id, new { title = "Doctor", version = Text(made, "version") }), HttpStatusCode.PreconditionFailed));
        await ProblemAsync(await DeleteAsync(owner, id, $"&version={Text(made, "version")}"), HttpStatusCode.PreconditionFailed);

        changed = await Ok(await ChangeAsync(owner, id, new { allDay = true, start = "2027-03-04", end = "2027-03-06", busy = false }));
        Assert.Equal((true, "2027-03-04", "2027-03-06", false), (changed.GetProperty("allDay").GetBoolean(), Text(changed, "start"), Text(changed, "end"), changed.GetProperty("busy").GetBoolean()));

        await Ok(await DeleteAsync(owner, id, $"&version={Text(changed, "version")}"));
        Assert.Empty(await ScheduleAsync(owner, "2027-03-01", "2027-03-08"));
        await ProblemAsync(await DeleteAsync(owner, id), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task One_sent_twice_is_there_once()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var id = Guid.NewGuid().ToString("N");
        var made = await Ok(await AddAsync(owner, Dentist(id)));
        await Ok(await ChangeAsync(owner, Text(made, "id"), new { title = "Dentist, moved" }));
        // Its answer lost, it's sent again after somebody has changed it: that stays changed.
        Assert.Equal((Text(made, "id"), "Dentist, moved"), (await Ok(await AddAsync(owner, Dentist(id)))) is var again ? (Text(again, "id"), Text(again, "title")) : default);
        Assert.Single(await ScheduleAsync(owner, "2027-03-01", "2027-03-08"));
    }

    [Fact]
    public async Task A_repeating_event_is_changed_one_at_a_time_from_one_on_or_altogether()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var made = await Ok(await AddAsync(owner, Dentist(repeat: "FREQ=WEEKLY;BYDAY=TU")));
        Assert.Equal(("FREQ=WEEKLY;BYDAY=TU", true), (Text(made, "repeat"), made.GetProperty("repeating").GetBoolean()));
        async Task<string> IdAsync(string day) => Text((await GetAsync(owner, $"events?from={day}&to={DateOnly.Parse(day).AddDays(1):yyyy-MM-dd}&zone={Here}")).GetProperty("events")[0], "id");
        Assert.Equal(Text(made, "id"), await IdAsync("2027-03-02"));

        Assert.Contains("one, later or all", await ProblemAsync(await ChangeAsync(owner, await IdAsync("2027-03-09"), new { title = "Other" }), HttpStatusCode.BadRequest));
        // The clocks go forward on the 14th, and it stays at half past eight.
        await Ok(await ChangeAsync(owner, await IdAsync("2027-03-09"), new { which = "one", title = "Check-up" }));
        await Ok(await DeleteAsync(owner, await IdAsync("2027-03-16"), "&which=one"));
        var later = await Ok(await ChangeAsync(owner, await IdAsync("2027-03-23"), new { which = "later", title = "Orthodontist" }));
        Assert.Equal(("2027-03-23T15:30:00Z", "Orthodontist"), (Text(later, "start"), Text(later, "title")));
        Assert.Equal(["2027-03-02T16:30:00Z Dentist", "2027-03-09T16:30:00Z Check-up", "2027-03-23T15:30:00Z Orthodontist", "2027-03-30T15:30:00Z Orthodontist"],
            await ScheduleAsync(owner, "2027-03-01", "2027-04-01"));

        await Ok(await DeleteAsync(owner, Text(later, "id"), "&which=all"));
        await Ok(await ChangeAsync(owner, Text(made, "id"), new { which = "all", repeat = "" }));
        Assert.Equal(["2027-03-02T16:30:00Z Dentist"], await ScheduleAsync(owner, "2027-03-01", "2027-04-01"));
    }

    /// <summary>It's when they said it starts, and then on the days it repeats on.</summary>
    [Fact]
    public async Task One_that_starts_on_a_day_it_does_not_repeat_on_is_there_that_day_too()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var made = await Ok(await AddAsync(owner, Dentist(repeat: "FREQ=WEEKLY;BYDAY=MO,FR")));
        Assert.Equal(["2027-03-02T16:30:00Z Dentist", "2027-03-05T16:30:00Z Dentist", "2027-03-08T16:30:00Z Dentist"], await ScheduleAsync(owner, "2027-03-01", "2027-03-09"));
        await Ok(await ChangeAsync(owner, Text(made, "id"), new { which = "one", title = "First" }));
        Assert.Equal(["2027-03-02T16:30:00Z First", "2027-03-05T16:30:00Z Dentist"], await ScheduleAsync(owner, "2027-03-01", "2027-03-06"));
    }

    /// <summary>As calendars everywhere have it, and whoever is sent one of these later will see it: a to-do is on the month's last day instead.</summary>
    [Fact]
    public async Task One_on_the_31st_skips_a_month_without_it()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await Ok(await AddAsync(owner, new { title = "Rent", allDay = true, start = "2027-03-31", end = "2027-04-01", repeat = "FREQ=MONTHLY;BYMONTHDAY=31" }));
        Assert.Equal(["2027-03-31 Rent", "2027-05-31 Rent", "2027-07-31 Rent"], await ScheduleAsync(owner, "2027-03-01", "2027-08-01"));
    }

    [Fact]
    public async Task An_edit_from_the_second_occurrence_cannot_restore_the_deleted_first()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var made = await Ok(await AddAsync(owner, Dentist(repeat: "FREQ=WEEKLY;BYDAY=TU")));
        await Ok(await DeleteAsync(owner, Text(made, "id"), "&which=one"));
        var second = (await GetAsync(owner, "events?from=2027-03-09&to=2027-03-10")).GetProperty("events")[0];
        var changed = await Ok(await ChangeAsync(owner, Text(second, "id"), new { which = "later", repeat = "FREQ=DAILY" }));

        Assert.Equal("2027-03-09T16:30:00Z", Text(changed, "start"));
        Assert.Empty(await ScheduleAsync(owner, "2027-03-02", "2027-03-09"));
        Assert.Equal(["2027-03-09T16:30:00Z Dentist", "2027-03-10T16:30:00Z Dentist"], await ScheduleAsync(owner, "2027-03-09", "2027-03-11"));
    }

    /// <summary>Its first time deleted, the next can be a lifetime away, or for the 29th of February every 99 years, four.</summary>
    [Theory]
    [InlineData("2027-03-02", "FREQ=YEARLY;INTERVAL=30;BYMONTH=3;BYMONTHDAY=2", "2057-03-02")]
    [InlineData("2028-02-29", "FREQ=YEARLY;INTERVAL=99;BYMONTH=2;BYMONTHDAY=29", "2424-02-29")]
    public async Task One_that_is_next_a_long_way_off_is_still_found(string day, string repeat, string next)
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var draft = new { id = new string('a', 32), title = "Anniversary", allDay = true, start = day, end = DateOnly.Parse(day).AddDays(1).ToString("yyyy-MM-dd"), repeat };
        var made = await Ok(await AddAsync(owner, draft));
        await Ok(await DeleteAsync(owner, Text(made, "id"), "&which=one"));

        // Sent again, and then changed, it's answered by the time it's next at.
        var again = await Ok(await AddAsync(owner, draft));
        Assert.Equal(next, Text(again, "start"));
        var changed = await Ok(await ChangeAsync(owner, Text(again, "id"), new { which = "all", title = "Golden anniversary" }));
        Assert.Equal((next, "Golden anniversary"), (Text(changed, "start"), Text(changed, "title")));
    }

    [Fact]
    public async Task Changing_the_whole_series_returns_the_remaining_override()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var made = await Ok(await AddAsync(owner, Dentist(repeat: "FREQ=DAILY;UNTIL=20270304")));
        var events = (await GetAsync(owner, "events?from=2027-03-02&to=2027-03-05")).GetProperty("events");
        var middle = Text(events[1], "id");
        await Ok(await ChangeAsync(owner, middle, new { which = "one", title = "Check-up" }));
        await Ok(await DeleteAsync(owner, Text(made, "id"), "&which=one"));
        await Ok(await DeleteAsync(owner, Text(events[2], "id"), "&which=one"));

        var changed = await Ok(await ChangeAsync(owner, middle, new { which = "all", title = "Follow-up" }));
        Assert.Equal((middle, "Follow-up"), (Text(changed, "id"), Text(changed, "title")));
        Assert.Equal(["2027-03-03T16:30:00Z Follow-up"], await ScheduleAsync(owner, "2027-03-02", "2027-03-05"));
    }

    [Fact]
    public async Task Busy_event_writes_wait_for_the_booking_turn()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var made = await Ok(await AddAsync(owner, Dentist()));
        var userId = Text((await owner.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user"), "id");
        var booking = host.Services.GetRequiredService<BookingService>();
        var calendar = host.Services.GetRequiredService<OwnCalendar>();
        Task<CalendarEventWhole> adding, changing;
        using (await booking.TurnAsync(userId, CancellationToken.None))
        {
            adding = calendar.AddAsync(userId, new EventDraft(Title: "Appointment", AllDay: true, Start: "2027-03-05", End: "2027-03-06"), Here, CancellationToken.None);
            changing = calendar.ChangeAsync(userId, Text(made, "id"), new EventDraft(Title: "Check-up"), Here, CancellationToken.None);
            Assert.False(adding.IsCompleted);
            Assert.False(changing.IsCompleted);
            Assert.Equal(["2027-03-02T16:30:00Z Dentist"], await ScheduleAsync(owner, "2027-03-01", "2027-03-08"));
        }
        Assert.Equal("Appointment", (await adding).Title);
        Assert.Equal("Check-up", (await changing).Title);
    }

    public static TheoryData<string, object> Wrong => new()
    {
        { "when it starts", new { title = "Nothing said" } },
        { "together", new { start = "2027-03-02T08:30" } },
        { "end after", new { allDay = false, start = "2027-03-02T08:30", end = "2027-03-02T08:30", zone = Here } },
        { "end after", new { allDay = true, start = "2027-03-02", end = "2027-03-02" } },
        { "time zone", new { allDay = false, start = "2027-03-02T08:30", end = "2027-03-02T09:30" } },
        { "time zone", new { allDay = false, start = "2027-03-02T08:30", end = "2027-03-02T09:30", zone = "Nowhere/Else" } },
        { "2026-12-16T14:00", new { allDay = false, start = "2027-03-02", end = "2027-03-03", zone = Here } },
        { "its days", new { allDay = true, start = "2027-03-02T08:30", end = "2027-03-02T09:30" } },
        { "its days", new { allDay = true, start = "0012-03-02", end = "0012-03-03" } },
        { "repeat something", new { allDay = true, start = "2027-03-02", end = "2027-03-03", repeat = "FREQ=MINUTELY" } },
        { "stop repeating before", new { allDay = true, start = "2027-03-02", end = "2027-03-03", repeat = "FREQ=DAILY;UNTIL=20270301" } },
        { "32 lower-case", new { id = "mine", allDay = true, start = "2027-03-02", end = "2027-03-03" } },
        { "characters for the title", new { allDay = true, start = "2027-03-02", end = "2027-03-03", title = new string('a', 501) } },
        { "characters for the notes", new { allDay = true, start = "2027-03-02", end = "2027-03-03", notes = new string('a', 20_001) } },
    };

    [Theory, MemberData(nameof(Wrong))]
    public async Task What_cannot_be_kept_is_said_in_words(string why, object draft)
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        Assert.Contains(why, await ProblemAsync(await AddAsync(owner, draft), HttpStatusCode.BadRequest));
        Assert.Empty(await ScheduleAsync(owner, "2027-03-01", "2027-03-08"));
    }

    [Fact]
    public async Task Somebody_elses_calendar_is_not_changed_from_here()
    {
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home");
        _home.Dav.Calendars["home"].Put("trip.ics", "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:trip\r\nDTSTART:20270303T170000Z\r\nDTEND:20270303T180000Z\r\nSUMMARY:Trip\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await ConnectAsync(host, owner, _home.ICloud());
        var trip = (await GetAsync(owner, "events?from=2027-03-01&to=2027-03-08")).GetProperty("events")[0];
        Assert.False((await GetAsync(owner, $"events/{Text(trip, "id")}")).GetProperty("canEdit").GetBoolean());
        Assert.Contains("can’t be changed from here", await ProblemAsync(await ChangeAsync(owner, Text(trip, "id"), new { title = "Holiday" }), HttpStatusCode.BadRequest));
        await ProblemAsync(await DeleteAsync(owner, Text(trip, "id")), HttpStatusCode.BadRequest);
    }

    /// <summary>
    /// Its events are nowhere else. Whatever is tidied up when an account is disconnected, or a host starts and finds
    /// calendars of accounts it doesn't know, isn't this.
    /// </summary>
    [Fact]
    public async Task Nothing_that_tidies_up_calendars_takes_it_away()
    {
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home");
        string config, id;
        await using (var host = _home.Host())
        {
            var owner = await _home.OwnerAsync(host);
            id = Text(await Ok(await AddAsync(owner, Dentist())), "id");
            var account = await ConnectAsync(host, owner, _home.ICloud());
            await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{account}"));
            Assert.Single(await ScheduleAsync(owner, "2027-03-01", "2027-03-08"));
            config = Directory.GetFiles(_home.Files, CalendarStore.DatabaseName, SearchOption.AllDirectories).Single();
        }
        await using (var again = _home.Host())
        {
            var owner = await again.SignInAsync("owner");
            // Starting looks for what's left of accounts that have gone.
            await Task.Delay(300);
            Assert.Equal("Dentist", Text(await GetAsync(owner, $"events/{id}"), "title"));
        }
        // As an Uncloud from before this one would, put back on the host.
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = config, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys = ON; DELETE FROM calendars WHERE account = 'uncloud'; SELECT COUNT(*) FROM events";
            Assert.Equal(1L, command.ExecuteScalar());
        }
    }

    [Fact]
    public async Task It_is_in_the_way_of_bookings_blocked_out_by_them_and_booked_into()
    {
        _home.Google.Add(_home.Google.Address, "Me", primary: true);
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var booker = host.Anonymous();
        await Ok(await owner.PutAsJsonAsync("/api/calendar/name", new { name = "sam", shown = "Sam Rivera" }));
        async Task<JsonElement> TypeAsync(object settings) => await Ok(await owner.PostAsJsonAsync("/api/calendar/meeting-types", settings));
        async Task<string[]> TimesAsync(string path) =>
            [.. (await Ok(await booker.GetAsync($"/api/book/sam/{path}/times?from=2027-03-02&to=2027-03-03&zone={Here}"))).GetProperty("times").EnumerateArray().Select(time => time.GetString()!)];
        var hours = new[] { new { day = "tuesday", from = "08:00", to = "12:00" } };

        // With nothing else connected, it's what bookings go into.
        var own = (await OwnAsync(owner)).GetProperty("id").GetInt64();
        var type = await TypeAsync(new { name = "Coffee", minutes = 60, zone = Here, notice = 0, hours, address = "Blue Door Café" });
        Assert.Equal((own, JsonValueKind.Null), (type.GetProperty("calendar").GetInt64(), type.GetProperty("problem").ValueKind));
        await Ok(await AddAsync(owner, Dentist()));
        Assert.Equal(["2027-03-02T18:00:00Z", "2027-03-02T19:00:00Z"], await TimesAsync("coffee"));
        await Ok(await AddAsync(owner, new { title = "Not busy", allDay = false, start = "2027-03-02T10:00", end = "2027-03-02T11:00", zone = Here, busy = false }));
        Assert.Contains("2027-03-02T18:00:00Z", await TimesAsync("coffee"));

        var booked = await Ok(await booker.PostAsJsonAsync("/api/book/sam/coffee", new { start = "2027-03-02T18:00:00Z", name = "Lee Park", email = "lee@example.com", request = Guid.NewGuid().ToString() }));
        // Nobody emails them, which the page has to know, and their link is in the file they're given instead.
        Assert.False(booked.GetProperty("invited").GetBoolean());
        var manage = $"/api/book/manage/{Text(booked, "manage")}";
        var file = (await booker.GetStringAsync($"{manage}/calendar")).Replace("\r\n ", "");
        Assert.Contains($"/book/manage/{Text(booked, "manage")}", file);
        Assert.DoesNotContain("@google.com", file);
        Assert.Equal(["2027-03-02T19:00:00Z"], await TimesAsync("coffee"));

        var meeting = (await GetAsync(owner, $"events?from=2027-03-02&to=2027-03-03&zone={Here}")).GetProperty("events").EnumerateArray().Single(each => each.GetProperty("booking").GetBoolean());
        var whole = await GetAsync(owner, $"events/{Text(meeting, "id")}");
        Assert.Equal(("Coffee – Lee Park", false, false), (Text(whole, "title"), whole.GetProperty("canEdit").GetBoolean(), whole.GetProperty("booked").GetProperty("invited").GetBoolean()));
        Assert.Equal(("Lee Park", "accepted"), (Text(whole.GetProperty("guests")[0], "name"), Text(whole.GetProperty("guests")[0], "answer")));
        await ProblemAsync(await ChangeAsync(owner, Text(meeting, "id"), new { title = "Tea" }), HttpStatusCode.BadRequest);

        // Moved by whoever booked it, they're still coming; and cancelled, it's gone.
        var moved = await Ok(await booker.PostAsJsonAsync($"{manage}/move", new { start = "2027-03-02T19:00:00Z" }));
        Assert.Equal("2027-03-02T19:00:00Z", Text(moved, "start"));
        Assert.Equal("accepted", Text((await GetAsync(owner, $"events/{Text(meeting, "id")}")).GetProperty("guests")[0], "answer"));
        await Ok(await booker.PostAsJsonAsync($"{manage}/cancel", new { }));
        Assert.DoesNotContain("2027-03-02T19:00:00Z Coffee – Lee Park", await ScheduleAsync(owner, "2027-03-02", "2027-03-03"));

        // Once there's a calendar that does email people, that's the one a new link starts with, and this one's time is blocked out.
        await _home.ConnectGoogleAsync(host, owner);
        type = await TypeAsync(new { name = "Call", minutes = 60, zone = Here, notice = 0, hours, block = true });
        Assert.NotEqual(own, type.GetProperty("calendar").GetInt64());
        booked = await Ok(await booker.PostAsJsonAsync("/api/book/sam/call", new { start = "2027-03-02T19:00:00Z", name = "Lee Park", email = "lee@example.com", request = Guid.NewGuid().ToString() }));
        Assert.True(booked.GetProperty("invited").GetBoolean());
        var store = host.Services.GetRequiredService<CalendarEngine>().StoreFor((await owner.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user").GetProperty("id").GetString()!);
        await Until(() =>
        {
            using var index = store.Open();
            return index.OpenBlocks().Any(block => block.Calendar == own && block.State == StoredBlock.Kept);
        }, () => "Its time was never blocked out in the person's own calendar.");
        // The meeting is in the schedule once.
        Assert.Single(await ScheduleAsync(owner, "2027-03-02", "2027-03-03"), each => each.Contains("Call – Lee Park"));
    }
}
