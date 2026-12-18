using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Homebase.Core.Calendar;
using Homebase.Core.Mail;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>
/// What becomes of connected calendars' events (docs/calendar.md, Keeping events): which stay in the person's own calendar
/// once they've gone from their provider, and which past ones Uncloud deletes from it, and never does. It's the first of
/// March 2027 here, a Monday, at noon in UTC.
/// </summary>
public sealed class KeepingTests : IAsyncDisposable
{
    private static readonly DateTimeOffset Today = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly CalendarHousehold _home = new();
    private readonly TestGoogleCalendar _work;

    public KeepingTests()
    {
        _home.Clock.Advance(Today - DateTimeOffset.UtcNow);
        _work = _home.Google.Add(_home.Google.Address, "Work", primary: true);
    }

    public ValueTask DisposeAsync() => _home.DisposeAsync();

    private static object At(string time) => TestGoogle.At(time + "-08:00");

    /// <summary>An event an hour long, at ten in Los Angeles.</summary>
    private static void Event(TestGoogleCalendar calendar, string id, string day, string title, object? more = null) =>
        calendar.Put(id, At($"{day}T10:00:00"), At($"{day}T11:00:00"), title, More(id, more));

    private static JsonObject More(string id, object? more)
    {
        var json = more is null ? [] : JsonSerializer.SerializeToNode(more)!.AsObject();
        json["iCalUID"] ??= id + "@google.com";
        return json;
    }

    private static object Guests(bool mine, params string[] others) => new
    {
        organizer = mine ? (object)new { email = "someone@gmail.com", self = true } : new { email = others[0] },
        attendees = new object[] { new { email = "someone@gmail.com", self = true, organizer = mine, responseStatus = "accepted" } }
            .Concat(others.Select((email, at) => (object)new { email, displayName = email.Split('@')[0], organizer = !mine && at == 0, responseStatus = "accepted" })).ToArray(),
    };

    private static string[] There(TestGoogleCalendar calendar) =>
        [.. calendar.Events.Where(each => (string?)each.Value.Event["status"] != "cancelled").Select(each => each.Key).Order(StringComparer.Ordinal)];

    private static Task<string[]> ScheduleAsync(HttpClient client, string to = "2027-04-01") => CalendarHousehold.ScheduleAsync(client, "2026-03-01", to);

    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;

    /// <summary>The titles of what's in the person's own calendar, as opposed to in those they've connected.</summary>
    private static async Task<string[]> OwnAsync(HttpClient client)
    {
        var own = (await GetAsync(client, "calendars"))[0].GetProperty("calendars")[0].GetProperty("id").GetInt64();
        return [.. (await GetAsync(client, "events?from=2026-03-01&to=2027-04-01&zone=America/Los_Angeles")).GetProperty("events").EnumerateArray()
            .Where(each => each.GetProperty("calendar").GetInt64() == own).Select(each => Text(each, "title"))];
    }

    private static async Task<JsonElement> WholeAsync(HttpClient client, string title) =>
        await GetAsync(client, "events/" + Text((await GetAsync(client, "events?from=2026-03-01&to=2027-04-01&zone=America/Los_Angeles")).GetProperty("events")
            .EnumerateArray().First(each => Text(each, "title") == title), "id") + "?zone=America/Los_Angeles");

    private static Task<HttpResponseMessage> KeepAsync(HttpClient client, string account, object how) => client.PatchAsJsonAsync($"/api/calendar/accounts/{account}", how);

    private static async Task<JsonElement> KeepingAsync(HttpClient client, string account) =>
        (await GetAsync(client, "accounts")).EnumerateArray().Single(each => Text(each, "id") == account).GetProperty("keeping");

    private static readonly object After30Days = new { unit = "days", amount = 30 };

    /// <summary>A backup that reads everything, started now, and the next look after it, with what's deleted then.</summary>
    private async Task BackUpAsync(TestHost host, string account)
    {
        await LooksAsync(host, account);
        _home.Clock.Advance(TimeSpan.FromMinutes(5));
        _home.Backups = new MailBackups(true, _home.Clock.GetUtcNow());
        _home.Clock.Advance(TimeSpan.FromMinutes(5));
        await LooksAsync(host, account);
    }

    /// <summary>Deleting goes on after a look, so it's done by the time the one after that is.</summary>
    private static async Task LooksAsync(TestHost host, string account)
    {
        await LookAsync(host, account);
        await LookAsync(host, account);
    }

    [Fact]
    public async Task Disconnected_everything_of_the_persons_own_stays_as_it_was()
    {
        Event(_work, "kickoff", "2026-12-10", "Kickoff", new { location = "210 Water St", description = "Agreed the <b>spring</b> schedule.<br>And who's on it." });
        Event(_work, "review", "2027-03-10", "Review", Guests(true, "lee@example.com"));
        Event(_work, "offsite", "2027-03-12", "Offsite", Guests(false, "kim@example.com", "lee@example.com"));
        _work.Put("trip", TestGoogle.Day("2027-03-20"), TestGoogle.Day("2027-03-23"), "Trip", More("trip", null));
        // Every week, one time of it renamed and another called off; and so many times, which is how some say when it ends.
        Event(_work, "lesson", "2027-02-01", "Lesson", new { recurrence = new[] { "RRULE:FREQ=WEEKLY;BYDAY=MO" } });
        Event(_work, "lesson_20270208T180000Z", "2027-02-08", "Recital", new { recurringEventId = "lesson", originalStartTime = At("2027-02-08T10:00:00") });
        _work.Put(new JsonObject
        {
            ["id"] = "lesson_20270215T180000Z", ["status"] = "cancelled", ["recurringEventId"] = "lesson",
            ["originalStartTime"] = JsonSerializer.SerializeToNode(At("2027-02-15T10:00:00")),
        });
        Event(_work, "course", "2027-02-02", "Course", new { recurrence = new[] { "RRULE:FREQ=WEEKLY;COUNT=6" } });
        var holidays = _home.Google.Add("holidays", "US holidays", role: "reader");
        holidays.Put("day", TestGoogle.Day("2027-02-15"), TestGoogle.Day("2027-02-16"), "Presidents' Day", More("day", null));

        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        var before = (await ScheduleAsync(owner)).Where(each => !each.Contains("Presidents")).ToArray();
        Assert.Equal(4 + 8 + 6, before.Length);
        Assert.Equal((6, 0), ((await KeepingAsync(owner, account)).GetProperty("events").GetInt32(), (await KeepingAsync(owner, account)).GetProperty("kept").GetInt32()));
        // It's shown once, where it is.
        Assert.Empty(await OwnAsync(owner));

        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{account}"));
        Assert.Equal(before, await ScheduleAsync(owner));
        Assert.Equal(before.Length, (await OwnAsync(owner)).Length);
        Assert.Equal(["course", "day", "kickoff", "lesson", "lesson_20270208T180000Z", "offsite", "review", "trip"], [.. There(_work).Concat(There(holidays)).Order(StringComparer.Ordinal)]);

        var kickoff = await WholeAsync(owner, "Kickoff");
        Assert.Equal(("Work", "Google", "210 Water St", "Agreed the spring schedule.\nAnd who's on it.", JsonValueKind.Null), (Text(kickoff.GetProperty("from"), "calendar"),
            Text(kickoff.GetProperty("from"), "provider"), Text(kickoff, "location"), Text(kickoff.GetProperty("notes"), "text"), kickoff.GetProperty("link").ValueKind));
        Assert.True(kickoff.GetProperty("canEdit").GetBoolean());
        var offsite = await WholeAsync(owner, "Offsite");
        // Who's coming is still there to see, and there's nobody to answer any more.
        Assert.Equal(["kim@example.com", "lee@example.com", "someone@gmail.com"], offsite.GetProperty("guests").EnumerateArray().Select(guest => Text(guest, "email")).Order());
        Assert.Equal(("accepted", false), (Text(offsite, "answer"), offsite.GetProperty("canAnswer").GetBoolean()));
        Assert.Equal("FREQ=WEEKLY;BYDAY=TU;UNTIL=20270309", Text(await WholeAsync(owner, "Course"), "repeat"));

        // Connected again, each is where it is, once; but for one that's been changed here, which is the person's own now.
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/events/{Text(kickoff, "id")}", new { title = "Spring kickoff", version = Text(kickoff, "version") }));
        await _home.ConnectGoogleAsync(host, owner);
        Assert.Equal(["Spring kickoff"], await OwnAsync(owner));
        Assert.Equal([.. before, "2026-12-10T18:00:00Z Spring kickoff"], (await ScheduleAsync(owner)).Where(each => !each.Contains("Presidents")).OrderBy(each => each.Contains("Spring")));
    }

    [Fact]
    public async Task Gone_from_the_provider_what_has_been_stays_and_what_was_to_come_does_not()
    {
        var home = _home.Google.Add("home", "Home");
        Event(_work, "past", "2027-02-10", "Past");
        Event(_work, "moved", "2027-02-11", "Moved");
        Event(_work, "coming", "2027-03-10", "Coming");
        Event(_work, "weekly", "2027-02-01", "Weekly", new { recurrence = new[] { "RRULE:FREQ=WEEKLY;BYDAY=MO" } });
        Event(home, "supper", "2027-02-12", "Supper");
        Event(home, "party", "2027-03-12", "Party");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);

        foreach (var id in new[] { "past", "coming", "weekly" }) _work.Delete(id);
        var moved = _work.Events["moved"].Event.DeepClone().AsObject();
        _work.Delete("moved");
        home.Put(moved);
        await LookAsync(host, account);
        Assert.Equal(["2027-02-10T18:00:00Z Past", "2027-02-11T18:00:00Z Moved", "2027-02-12T18:00:00Z Supper", "2027-03-12T18:00:00Z Party"], await ScheduleAsync(owner));
        Assert.Equal(["Past"], await OwnAsync(owner));

        // A whole calendar that goes is as all of its events going.
        _home.Google.Calendars.Remove("home");
        await LookAsync(host, account);
        Assert.Equal(["2027-02-10T18:00:00Z Past", "2027-02-11T18:00:00Z Moved", "2027-02-12T18:00:00Z Supper"], await ScheduleAsync(owner));

        // Not added to Uncloud, they go as they do there.
        Event(_work, "other", "2027-02-13", "Other");
        await LookAsync(host, account);
        await Ok(await KeepAsync(owner, account, new { adding = false }));
        _work.Delete("other");
        await LookAsync(host, account);
        Assert.Equal(["Past", "Moved", "Supper"], await OwnAsync(owner));
    }

    [Fact]
    public async Task Past_events_are_deleted_once_a_backup_has_them_and_stay_in_Uncloud()
    {
        Event(_work, "old", "2026-11-10", "Old", new { description = "Notes" });
        Event(_work, "asked", "2026-11-11", "Asked to", Guests(false, "kim@example.com", "lee@example.com"));
        Event(_work, "alone", "2026-11-12", "Room booked", new
        {
            organizer = new { email = "someone@gmail.com", self = true },
            attendees = new object[] { new { email = "someone@gmail.com", self = true, organizer = true, responseStatus = "accepted" }, new { email = "room@example.com", resource = true } },
        });
        Event(_work, "ended", "2026-11-02", "Ended", new { recurrence = new[] { "RRULE:FREQ=WEEKLY;BYDAY=MO;UNTIL=20261130T235959Z" } });
        Event(_work, "ended_20261109T180000Z", "2026-11-09", "Changed", new { recurringEventId = "ended", originalStartTime = At("2026-11-09T10:00:00") });
        // These stay: one the person asked somebody to, one with too many guests to say, one that goes on, one that only ended
        // the other week, as did the last of another, and one still to come.
        Event(_work, "stay-mine", "2026-11-13", "Mine", Guests(true, "lee@example.com"));
        Event(_work, "stay-many", "2026-11-14", "Many", new { organizer = new { email = "someone@gmail.com", self = true }, attendeesOmitted = true,
            attendees = new object[] { new { email = "someone@gmail.com", self = true, organizer = true, responseStatus = "accepted" } } });
        Event(_work, "stay-on", "2026-11-02", "Goes on", new { recurrence = new[] { "RRULE:FREQ=MONTHLY" } });
        Event(_work, "stay-new", "2027-02-10", "New");
        Event(_work, "stay-late", "2026-11-02", "Late", new { recurrence = new[] { "RRULE:FREQ=WEEKLY;COUNT=14" } });
        Event(_work, "stay-come", "2027-03-10", "Coming");
        var shared = _home.Google.Add("shared", "Colleague", role: "writer");
        Event(shared, "theirs", "2026-11-10", "Theirs");

        _home.Backups = new MailBackups(true, Today.AddHours(-9));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        var before = await ScheduleAsync(owner);
        Assert.Equal(4, (await GetAsync(owner, $"accounts/{account}/past?unit=days&amount=30")).GetProperty("events").GetInt32());
        Assert.Equal(6, (await GetAsync(owner, $"accounts/{account}/past?unit=hours&amount=0")).GetProperty("events").GetInt32());

        await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));
        await LooksAsync(host, account);
        // The last backup was before this was asked for.
        Assert.Equal(11, There(_work).Length);

        // One copied since the backup began isn't in it.
        await BackUpAsync(host, account);
        string[] staying = ["stay-come", "stay-late", "stay-many", "stay-mine", "stay-new", "stay-on"];
        Assert.Equal(staying, There(_work));
        Assert.Equal(["theirs"], There(shared));
        Assert.Empty(_home.Google.Told);
        Assert.Equal(before, await ScheduleAsync(owner));
        Assert.Equal(["Asked to", "Changed", "Ended", "Ended", "Ended", "Ended", "Old", "Room booked"], (await OwnAsync(owner)).Order(StringComparer.Ordinal));
        Assert.Equal(4, (await KeepingAsync(owner, account)).GetProperty("kept").GetInt32());

        // And it goes on: one the backup had goes as soon as it's old enough, and one that isn't in any waits for the next.
        Event(_work, "late-add", "2026-11-20", "Added late");
        await LooksAsync(host, account);
        _home.Clock.Advance(TimeSpan.FromDays(12));
        await LooksAsync(host, account);
        Assert.Equal(["late-add", "stay-come", "stay-many", "stay-mine", "stay-on"], There(_work));
        await BackUpAsync(host, account);
        Assert.Equal(["stay-come", "stay-many", "stay-mine", "stay-on"], There(_work));
        Assert.Contains("2027-02-10T18:00:00Z New", await ScheduleAsync(owner));
    }

    /// <summary>Everybody given the owner's role in a calendar has it, and it's still only one person's.</summary>
    [Fact]
    public async Task Somebody_elses_calendar_is_never_emptied_or_taken_for_the_persons_own()
    {
        var partner = _home.Google.Add("partner@gmail.com", "Partner");
        partner.DataOwner = null;
        Event(partner, "theirs", "2026-11-10", "Partner's dentist");
        Event(partner, "asked", "2026-11-11", "Partner asked to", Guests(false, "kim@example.com"));
        var club = _home.Google.Add("club@group.calendar.google.com", "Club");
        club.DataOwner = "partner@gmail.com";
        Event(club, "chess", "2026-11-12", "Chess");
        // One Google doesn't say whose is isn't plainly anybody's: what's in it can be kept, and isn't deleted.
        var unsaid = _home.Google.Add("unsaid@group.calendar.google.com", "Unsaid");
        unsaid.DataOwner = null;
        Event(unsaid, "unsaid", "2026-11-13", "Unsaid");
        var mine = _home.Google.Add("mine@group.calendar.google.com", "Mine");
        Event(mine, "mine", "2026-11-14", "Mine");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        _home.Backups = new MailBackups(true, null);
        await Ok(await KeepAsync(owner, account, new { deleting = new { unit = "hours", amount = 0 } }));
        await BackUpAsync(host, account);
        Assert.Equal((["asked", "theirs"], ["chess"], ["unsaid"]), (There(partner), There(club), There(unsaid)), Three);
        Assert.Empty(There(mine));
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{account}"));
        Assert.Equal(["Mine", "Unsaid"], (await OwnAsync(owner)).Order());
    }

    private static readonly IEqualityComparer<(string[], string[], string[])> Three = EqualityComparer<(string[], string[], string[])>.Create(
        (one, other) => one.Item1.SequenceEqual(other.Item1) && one.Item2.SequenceEqual(other.Item2) && one.Item3.SequenceEqual(other.Item3), _ => 0);

    [Fact]
    public async Task What_is_kept_stays_whatever_becomes_of_the_same_event_anywhere_else()
    {
        // The same meeting in a colleague's calendar that's shared, and in another account whose events aren't added.
        var kim = _home.Google.Add("kim@example.com", "Kim", role: "reader");
        Event(_work, "met", "2026-11-10", "Met", Guests(false, "kim@example.com"));
        Event(kim, "met", "2026-11-10", "Met", Guests(false, "kim@example.com"));
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("met.ics", TestCalDav.Event("met@google.com", ":20261110T180000Z", "Met", "DTEND:20261110T190000Z"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        var other = await ConnectAsync(host, owner, _home.ICloud());
        await Ok(await KeepAsync(owner, other, new { adding = false }));
        _home.Backups = new MailBackups(true, null);
        await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));
        await BackUpAsync(host, account);
        Assert.Empty(There(_work));
        Assert.Equal(["Met"], await OwnAsync(owner));

        Event(kim, "more", "2026-11-11", "Something of Kim's");
        _home.Dav.Calendars["home"].Put("more.ics", TestCalDav.Event("more", ":20261112T180000Z", "More"));
        await LookAsync(host, account);
        await LookAsync(host, other);
        Assert.Equal(["Met"], await OwnAsync(owner));
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{other}"));
        Assert.Equal(["Met"], await OwnAsync(owner));
    }

    /// <summary>A rule Uncloud can't follow says it repeats, and not until when: as far as it's known it could be going on.</summary>
    [Fact]
    public async Task One_that_repeats_in_a_way_that_cannot_be_followed_is_never_deleted()
    {
        Event(_work, "odd", "2026-11-10", "Odd", new { recurrence = new[] { "RRULE:FREQ=MONTHLY;BYMONTHDAY=31;RSCALE=GREGORIAN;SKIP=BACKWARD" } });
        Event(_work, "quick", "2026-11-10", "Quick", new { recurrence = new[] { "RRULE:FREQ=MINUTELY;INTERVAL=30;UNTIL=20271110T000000Z" } });
        Event(_work, "both", "2026-11-10", "Both", new { recurrence = new[] { "RRULE:FREQ=WEEKLY;COUNT=90;UNTIL=20271110T000000Z" } });
        Event(_work, "dated", "2026-11-10", "Dated", new { recurrence = new[] { "RDATE;VALUE=DATE:20271110" } });
        Event(_work, "plain", "2026-11-10", "Plain");
        var home = _home.Dav.Calendars["home"] = new TestDavCalendar("Home")
            .Put("odd.ics", TestCalDav.Event("odd", ":20261110T180000Z", "Odd", "DTEND:20261110T190000Z", "RRULE:FREQ=MONTHLY;RSCALE=GREGORIAN;SKIP=BACKWARD"))
            .Put("plain.ics", TestCalDav.Event("plain", ":20261110T180000Z", "Plain", "DTEND:20261110T190000Z"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var google = await _home.ConnectGoogleAsync(host, owner);
        var icloud = await ConnectAsync(host, owner, _home.ICloud());
        _home.Backups = new MailBackups(true, null);
        // As an older Uncloud would have read them, which didn't say what it couldn't.
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(await TestHost.UserRootAsync(owner), ".calendar", "calendar.db")};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE events SET read = json_remove(read, '$.Main.Unclear') WHERE json_extract(read, '$.Main.Unclear')";
            Assert.InRange(command.ExecuteNonQuery(), 2, 5);
        }
        foreach (var account in new[] { google, icloud }) await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));
        await BackUpAsync(host, google);
        await BackUpAsync(host, icloud);
        Assert.Equal(["both", "dated", "odd", "quick"], There(_work));
        Assert.Equal(["odd.ics"], home.Events.Keys);
        // Deleted there by somebody else, it's kept rather than lost, though not all that's known of it is when it was first.
        _work.Delete("odd");
        await LookAsync(host, google);
        Assert.Contains("Odd", await OwnAsync(owner));
    }

    [Fact]
    public async Task One_time_of_somebody_elses_series_is_kept_as_any_past_event_is()
    {
        Event(_work, "theirs_20270208T180000Z", "2027-02-08", "Guest lecture", new { recurringEventId = "theirs", originalStartTime = At("2027-02-08T10:00:00") });
        Event(_work, "theirs_20270308T180000Z", "2027-03-08", "Next lecture", new { recurringEventId = "theirs", originalStartTime = At("2027-03-08T10:00:00") });
        // Over CalDAV it goes by the series' own name, which is what a whole series is called too.
        static string Time(string day, string title) => TestCalDav.Event("series", $":{day}T180000Z", title, $"DTEND:{day}T190000Z", $"RECURRENCE-ID:{day}T180000Z");
        var home = _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("one.ics", Time("20270209", "One time"))
            .Put("series.ics", TestCalDav.Event("series", ":20270105T180000Z", "Whole", "DTEND:20270105T190000Z", "RRULE:FREQ=WEEKLY;COUNT=2"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var google = await _home.ConnectGoogleAsync(host, owner);
        var icloud = await ConnectAsync(host, owner, _home.ICloud());
        void CallOff(string id) => _work.Put(new JsonObject { ["id"] = id, ["status"] = "cancelled", ["recurringEventId"] = "theirs", ["originalStartTime"] = _work.Events[id].Event["originalStartTime"]!.DeepClone() });
        CallOff("theirs_20270208T180000Z");
        CallOff("theirs_20270308T180000Z");
        home.Delete("one.ics");
        home.Delete("series.ics");
        await LookAsync(host, google);
        await LookAsync(host, icloud);
        Assert.Equal(["Guest lecture", "One time", "Whole", "Whole"], (await OwnAsync(owner)).Order());
        Assert.DoesNotContain("Next lecture", string.Join(',', await ScheduleAsync(owner)));
        // Asked to another time of it, the one that's been stays.
        home.Put("two.ics", Time("20270316", "Another time"));
        await LookAsync(host, icloud);
        Assert.Contains("One time", await OwnAsync(owner));
    }

    [Fact]
    public async Task One_that_has_been_changed_here_does_not_stand_in_for_the_one_at_the_provider()
    {
        Event(_work, "board", "2026-11-10", "Board", new { description = "What was agreed" });
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{await _home.ConnectGoogleAsync(host, owner)}"));
        var kept = await WholeAsync(owner, "Board");
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/events/{Text(kept, "id")}", new { notes = "", version = Text(kept, "version") }));
        var account = await _home.ConnectGoogleAsync(host, owner);
        Assert.Equal(2, (await ScheduleAsync(owner)).Length);
        _home.Backups = new MailBackups(true, null);
        await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));
        await BackUpAsync(host, account);
        Assert.Empty(There(_work));
        Assert.Equal(["Board", "Board"], await OwnAsync(owner));
        Assert.Equal(2, (await KeepingAsync(owner, account)).GetProperty("kept").GetInt32());
    }

    [Fact]
    public async Task Moving_from_one_service_to_another_does_not_double_everything()
    {
        Event(_work, "past", "2027-02-10", "Past");
        Event(_work, "coming", "2027-03-10", "Coming");
        Event(_work, "only", "2027-03-11", "Only here");
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home")
            .Put("past.ics", TestCalDav.Event("past@google.com", ":20270210T180000Z", "Past", "DTEND:20270210T190000Z"))
            .Put("coming.ics", TestCalDav.Event("coming@google.com", ":20270310T180000Z", "Coming", "DTEND:20270310T190000Z"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var google = await _home.ConnectGoogleAsync(host, owner);
        var icloud = await ConnectAsync(host, owner, _home.ICloud());
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{google}"));
        Assert.Equal(["2027-02-10T18:00:00Z Past", "2027-03-10T18:00:00Z Coming", "2027-03-11T18:00:00Z Only here"], await ScheduleAsync(owner));
        Assert.Equal(["Only here"], await OwnAsync(owner));
        // The other keeps its own from then on.
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{icloud}"));
        Assert.Equal(["Coming", "Only here", "Past"], (await OwnAsync(owner)).Order());
    }

    [Fact]
    public async Task A_link_connected_again_under_another_name_shows_its_events_once()
    {
        const string link = "https://calendar.example.com/climbing.ics";
        _home.Links.Set(link, _ => TestInternet.Text($"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:{Guid.NewGuid()}\r\nDTSTART:20270210T180000Z\r\nSUMMARY:Climb\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n", "text/calendar"));
        // Another with an event that goes by the same name, and isn't it.
        _home.Links.Set("https://other.example.com/a.ics", "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:1\r\nDTSTART:20270211T180000Z\r\nSUMMARY:One\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
        _home.Links.Set("https://other.example.com/b.ics", "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:1\r\nDTSTART:20270212T180000Z\r\nSUMMARY:Two\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        foreach (var (each, name) in new[] { (link, "Climbing"), ("https://other.example.com/a.ics", "Other") })
            await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{await ConnectAsync(host, owner, new { provider = "feed", link = each, name })}"));
        Assert.Equal(["Climb", "One"], await OwnAsync(owner));
        await ConnectAsync(host, owner, new { provider = "feed", link, name = "Wall" });
        await ConnectAsync(host, owner, new { provider = "feed", link = "https://other.example.com/b.ics", name = "Other" });
        Assert.Equal(["One"], await OwnAsync(owner));
        Assert.Equal(["2027-02-10T18:00:00Z Climb", "2027-02-11T18:00:00Z One", "2027-02-12T18:00:00Z Two"], await ScheduleAsync(owner));
    }

    [Fact]
    public async Task Kept_from_a_calendar_that_does_not_count_as_busy_it_does_not_start_to()
    {
        Event(_work, "match", "2027-03-10", "Match");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        await Ok(await owner.PatchAsJsonAsync($"/api/calendar/calendars/{(await CalendarsAsync(owner))["Work"].GetProperty("id").GetInt64()}", new { busy = false }));
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{account}"));
        Assert.False((await WholeAsync(owner, "Match")).GetProperty("busy").GetBoolean());
    }

    [Fact]
    public async Task One_put_back_at_the_provider_is_shown_once_and_never_deleted_again()
    {
        Event(_work, "old", "2026-11-10", "Old");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        _home.Backups = new MailBackups(true, null);
        await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));
        await BackUpAsync(host, account);
        Assert.Empty(There(_work));
        Assert.Equal(["Old"], await OwnAsync(owner));

        Event(_work, "old", "2026-11-10", "Old");
        await BackUpAsync(host, account);
        await BackUpAsync(host, account);
        Assert.Equal(["old"], There(_work));
        Assert.Empty(await OwnAsync(owner));
        Assert.Equal(["2026-11-10T18:00:00Z Old"], await ScheduleAsync(owner));
        // Deleted there by the person after all, it stays here as any past one does.
        _work.Delete("old");
        await LookAsync(host, account);
        Assert.Equal(["Old"], await OwnAsync(owner));
    }

    [Fact]
    public async Task Only_what_was_copied_is_deleted_and_trouble_stops_it_until_later()
    {
        for (var day = 1; day <= 5; day++) Event(_work, $"event{day}", $"2026-11-0{day}", $"Event {day}");
        await using var host = _home.Host(deleteAtOnce: 2);
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        _home.Backups = new MailBackups(true, null);
        await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));
        var asked = 0;
        // Changed at that very moment; not allowed, for good; and then Google wants to be left alone.
        _home.Google.Instead = request =>
        {
            if (request.Method != "DELETE") return null;
            asked++;
            if (request.Path.EndsWith("/event1", StringComparison.Ordinal) && _work.Events["event1"].Event["summary"]!.GetValue<string>() == "Event 1")
                Event(_work, "event1", "2026-11-01", "Event 1, changed");
            return request.Path.EndsWith("/event2", StringComparison.Ordinal) ? TestGoogle.Error(HttpStatusCode.Forbidden, "forbidden", "Not this one")
                : request.Path.EndsWith("/event4", StringComparison.Ordinal) && asked < 8 ? TestGoogle.Error(HttpStatusCode.Forbidden, "rateLimitExceeded", "Slow down") : null;
        };
        await BackUpAsync(host, account);
        Assert.Contains("event1", There(_work));
        Assert.Equal("Event 1, changed", _work.Events["event1"].Event["summary"]!.GetValue<string>());
        // Deleting going wrong is nothing to the copy.
        Assert.Equal("current", Text((await GetAsync(owner, "accounts"))[0].GetProperty("copy"), "state"));

        for (var tries = 0; tries < 12 && There(_work).Length > 1; tries++) await BackUpAsync(host, account);
        Assert.Equal(["event2"], There(_work));
        Assert.Equal(["Event 1, changed", "Event 3", "Event 4", "Event 5"], await OwnAsync(owner));
        Assert.Equal(5, (await ScheduleAsync(owner)).Length);
    }

    [Fact]
    public async Task An_event_restored_after_a_lost_delete_response_is_spared()
    {
        Event(_work, "old", "2026-11-10", "Old");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        _home.Backups = new MailBackups(true, null);
        await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));

        _home.Google.Instead = request =>
        {
            if (request.Method != "DELETE") return null;
            _work.Delete("old");
            throw new HttpRequestException("The connection closed before the response arrived.");
        };
        await BackUpAsync(host, account);
        Assert.Empty(There(_work));
        Assert.Equal(["Old"], await OwnAsync(owner));

        _home.Google.Instead = null;
        Event(_work, "restored", "2026-11-10", "Old", new { iCalUID = "old@google.com" });
        Event(_work, "another", "2026-11-11", "Another");
        await LooksAsync(host, account);
        var candidates = await GetAsync(owner, $"accounts/{account}/past?unit=days&amount=30");
        Assert.Equal(1, candidates.GetProperty("events").GetInt32());
        await BackUpAsync(host, account);

        Assert.Equal(["restored"], There(_work));
        Assert.Equal(["Another"], await OwnAsync(owner));
    }

    /// <summary>What went wrong on the way was never heard of at the other end, so it's not a reason to leave an event there for good.</summary>
    [Fact]
    public async Task One_whose_deleting_never_got_there_is_deleted_later()
    {
        Event(_work, "old", "2026-11-10", "Old");
        Event(_work, "older", "2026-11-09", "Older");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        _home.Backups = new MailBackups(true, null);
        await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));
        var tries = 0;
        _home.Google.Instead = request => request.Method != "DELETE" ? null : ++tries switch
        {
            1 => throw new HttpRequestException("There’s no network."),
            2 => TestGoogle.Error(HttpStatusCode.ServiceUnavailable, "backendError", "Try again"),
            _ => null,
        };
        await BackUpAsync(host, account);
        for (var look = 0; look < 12 && There(_work).Length > 0; look++) await BackUpAsync(host, account);
        Assert.Empty(There(_work));
        Assert.Equal(["Older", "Old"], await OwnAsync(owner));
    }

    /// <summary>Google keeps a time of a repeating event that has been changed as an event of its own, whose changing is nothing to the rest.</summary>
    [Fact]
    public async Task One_time_of_a_series_put_off_at_that_very_moment_stops_the_rest_being_deleted()
    {
        Event(_work, "first", "2026-11-01", "First");
        foreach (var (id, title) in new[] { ("lessons", "Lesson"), ("walks", "Walk") })
        {
            Event(_work, id, "2026-11-02", title, new { recurrence = new[] { "RRULE:FREQ=WEEKLY;COUNT=3" } });
            Event(_work, $"{id}_20261109T180000Z", "2026-11-09", title, new { recurringEventId = id, originalStartTime = At("2026-11-09T10:00:00") });
        }
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        _home.Backups = new MailBackups(true, null);
        await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));
        var changed = false;
        _home.Google.Instead = request =>
        {
            if (request.Method != "DELETE" || changed) return null;
            changed = true;
            // One put off until next week, and the other only called something else.
            Event(_work, "lessons_20261109T180000Z", "2027-03-09", "Lesson", new { recurringEventId = "lessons", originalStartTime = At("2026-11-09T10:00:00") });
            Event(_work, "walks_20261109T180000Z", "2026-11-09", "Long walk", new { recurringEventId = "walks", originalStartTime = At("2026-11-09T10:00:00") });
            return null;
        };
        await BackUpAsync(host, account);
        Assert.True(changed);
        Assert.Equal(["lessons", "lessons_20261109T180000Z", "walks", "walks_20261109T180000Z"], There(_work));
        Assert.Equal(["First"], await OwnAsync(owner));

        // The one that's over goes once a backup has it as it is now, and the other isn't over.
        await BackUpAsync(host, account);
        Assert.Equal(["lessons", "lessons_20261109T180000Z"], There(_work));
        Assert.Equal(["First", "Walk", "Long walk", "Walk"], await OwnAsync(owner));
        Assert.Contains("2027-03-09T18:00:00Z Lesson", await ScheduleAsync(owner));
    }

    [Fact]
    public async Task Not_added_to_Uncloud_past_events_are_lost_and_only_when_that_has_been_said()
    {
        Event(_work, "old", "2026-11-10", "Old");
        Event(_work, "mine", "2026-11-13", "Mine", Guests(true, "lee@example.com"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        Assert.Contains("deleted for good", await ProblemAsync(await KeepAsync(owner, account, new { adding = false, deleting = After30Days }), HttpStatusCode.Conflict));
        await LooksAsync(host, account);
        Assert.Equal((true, "never"), ((await KeepingAsync(owner, account)).GetProperty("adding").GetBoolean(), Text((await KeepingAsync(owner, account)).GetProperty("deleting"), "unit")));
        Assert.Equal(2, There(_work).Length);

        // Nothing is kept, so there's nothing for a backup to have.
        await Ok(await KeepAsync(owner, account, new { adding = false, deleting = After30Days, lose = true }));
        await LooksAsync(host, account);
        Assert.Equal(["mine"], There(_work));
        Assert.Equal(["2026-11-13T18:00:00Z Mine"], await ScheduleAsync(owner));
        Assert.Empty(await OwnAsync(owner));

        // Added after all, they are from now on, whether or not backups are on yet; and nothing goes until one has them.
        await Ok(await KeepAsync(owner, account, new { adding = true }));
        Event(_work, "next", "2026-11-14", "Next");
        await LooksAsync(host, account);
        Assert.Equal(["mine", "next"], There(_work));
        await BackUpAsync(host, account);
        Assert.Equal(["mine"], There(_work));
        Assert.Equal(["Next"], await OwnAsync(owner));
        Assert.Contains("deleted for good", await ProblemAsync(await KeepAsync(owner, account, new { adding = false }), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Nothing_is_deleted_while_backups_are_off()
    {
        Event(_work, "old", "2026-11-10", "Old");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        Assert.False((await KeepingAsync(owner, account)).GetProperty("backups").GetBoolean());
        Assert.Contains("backups need to be on", await ProblemAsync(await KeepAsync(owner, account, new { deleting = After30Days }), HttpStatusCode.Conflict));

        _home.Backups = new MailBackups(true, null);
        await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));
        _home.Clock.Advance(TimeSpan.FromMinutes(5));
        // Turned off since, or gone somewhere else since, whatever was backed up may be nowhere now.
        _home.Backups = new MailBackups(false, _home.Clock.GetUtcNow());
        await LooksAsync(host, account);
        Assert.Equal(["old"], There(_work));
        await Ok(await KeepAsync(owner, account, new { deleting = new { unit = "never" } }));
        await BackUpAsync(host, account);
        Assert.Equal(["old"], There(_work));
    }

    [Fact]
    public async Task A_CalDAV_recurrence_with_its_own_duration_is_spared()
    {
        var home = _home.Dav.Calendars["home"] = new TestDavCalendar("Home")
            .Put("period.ics", TestCalDav.Event("period", ":20270101T180000Z", "Period",
                "DTEND:20270101T190000Z", "RDATE;VALUE=PERIOD:20270110T180000Z/20270302T180000Z"))
            .Put("date.ics", TestCalDav.Event("date", ":20270101T180000Z", "Date",
                "DTEND:20270101T190000Z", "RDATE:20270110T180000Z"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await ConnectAsync(host, owner, _home.ICloud());
        _home.Backups = new MailBackups(true, null);
        await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));

        await BackUpAsync(host, account);

        Assert.Equal(["period.ics"], home.Events.Keys);
        Assert.Equal(["Date", "Date"], await OwnAsync(owner));
    }

    [Fact]
    public async Task What_somebody_else_wrote_as_Uncloud_would_is_nothing_once_it_is_kept()
    {
        // Said by whoever sent it to be an invitation from somebody at home, and somebody here by a name that isn't anybody's.
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home")
            .Put("party.ics", TestCalDav.Event("party", ":20270320T020000Z", "Party", "DTEND:20270320T040000Z", "ORGANIZER:mailto:kim@example.com",
                "X-UNCLOUD-INVITER:../../elsewhere", "ATTENDEE;PARTSTAT=ACCEPTED:mailto:kim@example.com",
                "ATTENDEE;X-UNCLOUD-USER=../../elsewhere;PARTSTAT=NEEDS-ACTION:mailto:someone@icloud.com"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await ConnectAsync(host, owner, _home.ICloud());
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{account}"));

        var party = await WholeAsync(owner, "Party");
        Assert.Equal((true, false), (party.GetProperty("canEdit").GetBoolean(), party.GetProperty("canAnswer").GetBoolean()));
        Assert.All(party.GetProperty("guests").EnumerateArray(), guest => Assert.Equal(JsonValueKind.Null, guest.GetProperty("user").ValueKind));
        await ProblemAsync(await owner.PostAsJsonAsync($"/api/calendar/events/{Text(party, "id")}/answer?zone=America/Los_Angeles", new { answer = "accepted" }),
            HttpStatusCode.BadRequest);
        await Ok(await owner.DeleteAsync($"/api/calendar/events/{Text(party, "id")}?zone=America/Los_Angeles"));
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(await TestHost.UserRootAsync(owner))!, "elsewhere")));
    }

    [Fact]
    public async Task Over_CalDAV_nobody_is_told_and_a_calendar_put_back_from_a_backup_loses_nothing()
    {
        var home = _home.Dav.Calendars["home"] = new TestDavCalendar("Home")
            .Put("old.ics", TestCalDav.Event("old", ":20261110T180000Z", "Old", "DTEND:20261110T190000Z"))
            .Put("asked.ics", TestCalDav.Event("asked", ":20261111T180000Z", "Asked to", "DTEND:20261111T190000Z", "ORGANIZER:mailto:kim@example.com",
                "ATTENDEE;PARTSTAT=ACCEPTED:mailto:kim@example.com", "ATTENDEE;PARTSTAT=ACCEPTED:mailto:someone@icloud.com"))
            .Put("mine.ics", TestCalDav.Event("mine", ":20261112T180000Z", "Mine", "DTEND:20261112T190000Z", "ORGANIZER:mailto:someone@icloud.com",
                "ATTENDEE;PARTSTAT=ACCEPTED:mailto:someone@icloud.com", "ATTENDEE:mailto:lee@example.com"))
            // Guests, and nobody said to have asked them: it isn't plain whose it is.
            .Put("unsaid.ics", TestCalDav.Event("unsaid", ":20261113T180000Z", "Unsaid", "DTEND:20261113T190000Z", "ATTENDEE:mailto:lee@example.com"))
            .Put("weekly.ics", TestCalDav.Event("weekly", ";TZID=America/Los_Angeles:20261102T100000", "Weekly", "RRULE:FREQ=WEEKLY;COUNT=3", "EXDATE;TZID=America/Los_Angeles:20261109T100000"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await ConnectAsync(host, owner, _home.ICloud());
        var before = await ScheduleAsync(owner);
        _home.Backups = new MailBackups(true, null);
        await Ok(await KeepAsync(owner, account, new { deleting = After30Days }));
        var database = Path.Combine(await TestHost.UserRootAsync(owner), ".calendar", "calendar.db");
        _home.Clock.Advance(TimeSpan.FromMinutes(5));
        await LooksAsync(host, account);
        new CalendarStore(await TestHost.UserRootAsync(owner)).CopyTo(database + ".backup");

        await BackUpAsync(host, account);
        Assert.Equal(["mine.ics", "unsaid.ics"], home.Events.Keys.Order());
        Assert.Equal(before, await ScheduleAsync(owner));
        Assert.Equal(["Asked to", "Old", "Weekly", "Weekly"], (await OwnAsync(owner)).Order());
        Assert.All(_home.Internet.Requests.Where(request => request.Method == "DELETE"), request => Assert.Equal("F", request.ScheduleReply));

        // The backup from before they were deleted has them where they were: gone from there, they stay all the same.
        var engine = (CalendarEngine)host.Services.GetService(typeof(CalendarEngine))!;
        var id = Path.GetFileName(await TestHost.UserRootAsync(owner));
        await engine.StopForAsync(id);
        foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(database + suffix);
        File.Move(database + ".backup", database);
        Assert.Empty(await OwnAsync(owner));
        engine.StartFor(id);
        await PassAsync(host, account, 1);
        Assert.Equal(before, await ScheduleAsync(owner));
        Assert.Equal(["Asked to", "Old", "Weekly", "Weekly"], (await OwnAsync(owner)).Order());
    }

    [Fact]
    public async Task A_calendars_link_can_only_be_added_from_and_not_over_and_over()
    {
        const string link = "https://calendar.example.com/climbing.ics";
        var read = 0;
        // Some give every event another name each time they're asked, and only go back so far.
        _home.Links.Set(link, _ =>
        {
            read++;
            return TestInternet.Text("BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + string.Concat(Enumerable.Range(1, 5).Where(day => day > read - 2).Select(day =>
                $"BEGIN:VEVENT\r\nUID:{Guid.NewGuid()}\r\nDTSTART:2027020{day}T180000Z\r\nDTEND:2027020{day}T190000Z\r\nSUMMARY:Climb {day}\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n", "text/calendar");
        });
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await ConnectAsync(host, owner, new { provider = "feed", link, name = "Climbing" });
        var before = await ScheduleAsync(owner);
        Assert.Equal(5, before.Length);
        for (var looks = 0; looks < 4; looks++) await LookAsync(host, account);
        Assert.Equal(before, await ScheduleAsync(owner));
        Assert.InRange((await OwnAsync(owner)).Length, 2, 4);

        var keeping = await KeepingAsync(owner, account);
        Assert.False(keeping.GetProperty("canDelete").GetBoolean());
        _home.Backups = new MailBackups(true, null);
        Assert.Contains("can’t be changed from Uncloud", await ProblemAsync(await KeepAsync(owner, account, new { deleting = After30Days }), HttpStatusCode.BadRequest));
    }

    /// <summary>An older Uncloud put back on the host adds events without what this one knows them by.</summary>
    [Fact]
    public async Task What_an_older_version_added_meanwhile_is_still_shown_once()
    {
        Event(_work, "past", "2027-02-10", "Past");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var account = await _home.ConnectGoogleAsync(host, owner);
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(await TestHost.UserRootAsync(owner), ".calendar", "calendar.db")};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE events SET uid = NULL, noted = NULL, noted_at = NULL; UPDATE calendars SET whose = 0 WHERE account <> 'uncloud'";
            Assert.True(command.ExecuteNonQuery() > 0);
        }
        await LookAsync(host, account);
        await Ok(await owner.DeleteAsync($"/api/calendar/accounts/{account}"));
        Assert.Equal(["Past"], await OwnAsync(owner));
        await _home.ConnectGoogleAsync(host, owner);
        Assert.Equal(["2027-02-10T18:00:00Z Past"], await ScheduleAsync(owner));
    }

    [Fact]
    public async Task What_becomes_of_an_accounts_events_is_its_owners_to_say()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var account = await _home.ConnectGoogleAsync(host, owner);
        await ProblemAsync(await KeepAsync(member, account, new { adding = false }), HttpStatusCode.NotFound);
        await ProblemAsync(await member.GetAsync($"/api/calendar/accounts/{account}/past?unit=days&amount=1"), HttpStatusCode.NotFound);
        await ProblemAsync(await KeepAsync(owner, "uncloud", new { adding = false }), HttpStatusCode.NotFound);
        await ProblemAsync(await KeepAsync(owner, account, new { deleting = new { unit = "fortnights", amount = 1 } }), HttpStatusCode.BadRequest);
        await ProblemAsync(await KeepAsync(owner, account, new { deleting = new { unit = "days", amount = -1 } }), HttpStatusCode.BadRequest);
        Assert.Equal(("Google", true), (Text((await GetAsync(owner, "accounts"))[0], "service"), (await KeepingAsync(owner, account)).GetProperty("adding").GetBoolean()));
    }
}
