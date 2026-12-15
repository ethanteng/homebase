using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>Answering invitations: the person's own answer, at its provider, and nothing else about the event.</summary>
public sealed class CalendarAnswerTests : IAsyncDisposable
{
    private readonly CalendarHousehold _home = new();

    public ValueTask DisposeAsync() => _home.DisposeAsync();

    private static object Guests(string answer = "needsAction") => new object[]
    {
        new { email = "pat@example.com", displayName = "Pat", organizer = true, responseStatus = "accepted" },
        new { email = "someone@gmail.com", self = true, responseStatus = answer, comment = "Running late" },
        new { email = "lee@example.com", responseStatus = "tentative" },
    };

    private static async Task<JsonElement> EventAsync(HttpClient client, string title, string from = "2026-12-14", string to = "2026-12-15")
    {
        var events = (await GetAsync(client, $"events?from={from}&to={to}&zone=America/Los_Angeles")).GetProperty("events").EnumerateArray();
        var id = events.First(each => each.GetProperty("title").GetString() == title).GetProperty("id").GetString();
        return await GetAsync(client, $"events/{id}?zone=America/Los_Angeles");
    }

    private static Task<HttpResponseMessage> AnswerAsync(HttpClient client, JsonElement to, string? answer, bool all = false) =>
        client.PostAsJsonAsync($"/api/calendar/events/{to.GetProperty("id").GetString()}/answer?zone=America/Los_Angeles", new { answer, all, start = to.GetProperty("start").GetString(), end = to.GetProperty("end").GetString() });

    private static string? Answer(JsonElement of) => of.GetProperty("answer").GetString();

    [Fact]
    public async Task An_answer_to_a_Google_event_changes_only_the_persons_own_and_tells_the_organizer()
    {
        var calendar = _home.Google.Add(_home.Google.Address, "Me", primary: true)
            .Put("plan", TestGoogle.At("2026-12-14T09:00:00-08:00"), TestGoogle.At("2026-12-14T10:00:00-08:00"), "Planning", new { attendees = Guests() })
            .Put("mine", TestGoogle.At("2026-12-14T11:00:00-08:00"), TestGoogle.At("2026-12-14T12:00:00-08:00"), "Mine", new
            {
                attendees = new object[] { new { email = "someone@gmail.com", self = true, organizer = true, responseStatus = "accepted" }, new { email = "lee@example.com" } },
            })
            .Put("alone", TestGoogle.At("2026-12-14T13:00:00-08:00"), TestGoogle.At("2026-12-14T14:00:00-08:00"), "Alone");
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);

        var plan = await EventAsync(owner, "Planning");
        Assert.True(plan.GetProperty("canAnswer").GetBoolean());
        var answered = await Ok(await AnswerAsync(owner, plan, "accepted"));
        Assert.Equal("accepted", Answer(answered));
        // At once, without waiting for the next look.
        Assert.Equal("accepted", Answer(await EventAsync(owner, "Planning")));
        Assert.Equal(["PATCH plan"], _home.Google.Told);
        var guests = calendar.Events["plan"].Event["attendees"]!.AsArray();
        Assert.Equal(["accepted", "accepted", "tentative"], guests.Select(guest => guest!["responseStatus"]!.GetValue<string>()));
        Assert.Equal("Running late", guests[1]!["comment"]!.GetValue<string>());

        // Their mind changed, and there's no other answer to give.
        Assert.Equal("declined", Answer(await Ok(await AnswerAsync(owner, plan, "declined"))));
        Assert.Contains("accepted, tentative or declined", await ProblemAsync(await AnswerAsync(owner, plan, "none"), HttpStatusCode.BadRequest));
        // What they organised, or nobody was asked to, isn't theirs to answer.
        foreach (var title in new[] { "Mine", "Alone" })
        {
            var other = await EventAsync(owner, title);
            Assert.False(other.GetProperty("canAnswer").GetBoolean());
            Assert.Contains("can’t be answered", await ProblemAsync(await AnswerAsync(owner, other, "accepted"), HttpStatusCode.BadRequest));
        }
    }

    [Fact]
    public async Task Somebody_elses_event_or_calendar_isnt_the_persons_to_answer_for()
    {
        _home.Google.Add(_home.Google.Address, "Me", primary: true);
        _home.Google.Add("boss@gmail.com", "Boss", role: "writer")
            .Put("review", TestGoogle.At("2026-12-14T09:00:00-08:00"), TestGoogle.At("2026-12-14T10:00:00-08:00"), "Review", new { attendees = Guests() });
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        await _home.ConnectGoogleAsync(host, owner);
        var review = await EventAsync(owner, "Review");
        Assert.False(review.GetProperty("canAnswer").GetBoolean());
        await ProblemAsync(await AnswerAsync(owner, review, "accepted"), HttpStatusCode.BadRequest);
        await ProblemAsync(await AnswerAsync(member, review, "accepted"), HttpStatusCode.NotFound);
        Assert.Empty(_home.Google.Told);
    }

    [Fact]
    public async Task One_time_of_a_repeating_Google_event_is_answered_apart_from_the_rest_or_with_it()
    {
        var calendar = _home.Google.Add(_home.Google.Address, "Me", primary: true)
            .Put("weekly", TestGoogle.At("2027-01-04T09:00:00-08:00"), TestGoogle.At("2027-01-04T10:00:00-08:00"), "Weekly", new { attendees = Guests(), recurrence = new[] { "RRULE:FREQ=WEEKLY" } })
            .Put("weekly_20270118T170000Z", TestGoogle.At("2027-01-18T11:00:00-08:00"), TestGoogle.At("2027-01-18T12:00:00-08:00"), "Weekly, later",
                new { attendees = Guests(), recurringEventId = "weekly", originalStartTime = TestGoogle.At("2027-01-18T09:00:00-08:00") });
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);

        var second = await EventAsync(owner, "Weekly", "2027-01-11", "2027-01-12");
        Assert.Equal("declined", Answer(await Ok(await AnswerAsync(owner, second, "declined"))));
        Assert.Equal(["PATCH weekly_20270111T170000Z"], _home.Google.Told);
        Assert.Equal("none", Answer(await EventAsync(owner, "Weekly", "2027-01-04", "2027-01-05")));
        Assert.Equal("declined", Answer(await EventAsync(owner, "Weekly", "2027-01-11", "2027-01-12")));

        // One that was moved has an id of its own already, and is answered by it.
        var later = await EventAsync(owner, "Weekly, later", "2027-01-18", "2027-01-19");
        Assert.Equal("tentative", Answer(await Ok(await AnswerAsync(owner, later, "tentative"))));
        Assert.Equal("PATCH weekly_20270118T170000Z", _home.Google.Told[^1]);

        // All of them is the event, and each time of it that's kept on its own.
        Assert.Equal("accepted", Answer(await Ok(await AnswerAsync(owner, second, "accepted", all: true))));
        foreach (var (title, day, next) in new[] { ("Weekly", "2027-01-04", "2027-01-05"), ("Weekly", "2027-01-11", "2027-01-12"), ("Weekly, later", "2027-01-18", "2027-01-19"), ("Weekly", "2027-01-25", "2027-01-26") })
            Assert.Equal("accepted", Answer(await EventAsync(owner, title, day, next)));
        Assert.Equal(3, calendar.Events.Count);
    }

    [Fact]
    public async Task All_occurrences_are_answered_and_a_partial_failure_can_be_retried_without_repeating_answers()
    {
        _home.Clock.Advance(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero) - DateTimeOffset.UtcNow);
        var calendar = _home.Google.Add(_home.Google.Address, "Me", primary: true)
            .Put("weekly", TestGoogle.At("2027-01-04T09:00:00-08:00"), TestGoogle.At("2027-01-04T10:00:00-08:00"), "Weekly",
                new { attendees = Guests(), recurrence = new[] { "RRULE:FREQ=WEEKLY" } });
        var ids = new List<string>();
        var first = new DateTimeOffset(2027, 1, 4, 9, 0, 0, TimeSpan.FromHours(-8));
        for (var week = 1; week <= 27; week++)
        {
            var when = first.AddDays(7 * week);
            var id = $"weekly_{when.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}";
            ids.Add(id);
            calendar.Put(id, TestGoogle.At($"{when.AddHours(2):yyyy-MM-dd'T'HH:mm:sszzz}"),
                TestGoogle.At($"{when.AddHours(3):yyyy-MM-dd'T'HH:mm:sszzz}"), "Weekly, later",
                new { attendees = Guests(), recurringEventId = "weekly", originalStartTime = TestGoogle.At($"{when:yyyy-MM-dd'T'HH:mm:sszzz}") });
        }
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);
        var plan = await EventAsync(owner, "Weekly", "2027-01-04", "2027-01-05");

        _home.Google.Instead = request => request.Method == "PATCH" && request.Path.EndsWith($"/{ids[0]}", StringComparison.Ordinal)
            ? TestGoogle.Error(HttpStatusCode.Forbidden, "forbidden", "Try again.")
            : null;
        var problem = await ProblemAsync(await AnswerAsync(owner, plan, "accepted", all: true), HttpStatusCode.BadRequest);
        Assert.Contains("some occurrences couldn’t be updated", problem);
        Assert.Contains($"PATCH {ids[^1]}", _home.Google.Told);
        Assert.DoesNotContain($"PATCH {ids[0]}", _home.Google.Told);

        _home.Google.Instead = null;
        Assert.Equal("accepted", Answer(await Ok(await AnswerAsync(owner, plan, "accepted", all: true))));
        Assert.Equal(ids.Append("weekly").Select(id => $"PATCH {id}").Order(), _home.Google.Told.Order());
    }

    [Fact]
    public async Task An_event_that_moved_meanwhile_is_shown_again_rather_than_answered()
    {
        var calendar = _home.Google.Add(_home.Google.Address, "Me", primary: true)
            .Put("plan", TestGoogle.At("2026-12-14T09:00:00-08:00"), TestGoogle.At("2026-12-14T10:00:00-08:00"), "Planning", new { attendees = Guests() });
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);
        var plan = await EventAsync(owner, "Planning");

        // Somebody else answering isn't a change to what's being answered.
        var others = calendar.Events["plan"].Event.DeepClone().AsObject();
        others["attendees"]![2]!["responseStatus"] = "accepted";
        others["etag"] = "\"other\"";
        calendar.Put(others);
        Assert.Equal("accepted", Answer(await Ok(await AnswerAsync(owner, plan, "accepted"))));
        Assert.Equal("accepted", calendar.Events["plan"].Event["attendees"]![2]!["responseStatus"]!.GetValue<string>());

        calendar.Put("plan", TestGoogle.At("2026-12-14T15:00:00-08:00"), TestGoogle.At("2026-12-14T16:00:00-08:00"), "Planning", new { attendees = Guests() });
        Assert.Contains("has changed", await ProblemAsync(await AnswerAsync(owner, plan, "accepted"), HttpStatusCode.PreconditionFailed));
        Assert.Equal("2026-12-14T23:00:00Z", (await EventAsync(owner, "Planning")).GetProperty("start").GetString());
        Assert.Equal("needsAction", calendar.Events["plan"].Event["attendees"]![1]!["responseStatus"]!.GetValue<string>());

        // Changed at the very moment it's answered, it's read again and the answer put on that.
        var once = true;
        _home.Google.Instead = request =>
        {
            if (request.Method == "PATCH" && once)
            {
                once = false;
                var now = calendar.Events["plan"].Event.DeepClone().AsObject();
                now["summary"] = "Planning, part two";
                now["etag"] = "\"newer\"";
                calendar.Put(now);
            }
            return null;
        };
        Assert.Equal("Planning, part two", (await Ok(await AnswerAsync(owner, await EventAsync(owner, "Planning"), "accepted"))).GetProperty("title").GetString());
        Assert.False(once);

        var two = await EventAsync(owner, "Planning, part two");
        calendar.Delete("plan");
        await ProblemAsync(await AnswerAsync(owner, two, "declined"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_answer_over_CalDAV_goes_back_in_the_event_as_it_was()
    {
        var calendar = _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("party.ics", TestCalDav.Event("party", ";TZID=America/Los_Angeles:20261214T180000", "Party",
            "DTEND;TZID=America/Los_Angeles:20261214T200000", "SEQUENCE:3", "X-SOMETHING;X-ODD=\"a:b;c\":Kept exactly, whatever it is",
            "ORGANIZER;CN=\"Pat: \"EMAIL=pat@example.com:mailto:pat@example.com".Replace(": \"EMAIL", "\";EMAIL", StringComparison.Ordinal),
            "ATTENDEE;CN=Pat;PARTSTAT=ACCEPTED:mailto:pat@example.com",
            // As iCloud writes its own people: by where they are on it, with their address beside.
            "ATTENDEE;CN=\"Some; One\";CUTYPE=INDIVIDUAL;EMAIL=\"someone@icloud.com\";PARTSTAT=NEEDS-ACTION;RSVP=TRUE;ROLE=REQ-PARTICIPANT:/1234/principal/",
            "BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER:-PT15M", "DTSTAMP:20200101T000000Z", "END:VALARM"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await ConnectAsync(host, owner, _home.ICloud());

        var party = await EventAsync(owner, "Party");
        Assert.Equal("none", Answer(party));
        var before = calendar.Events["party.ics"].Body;
        Assert.Equal("tentative", Answer(await Ok(await AnswerAsync(owner, party, "tentative"))));
        var after = calendar.Events["party.ics"].Body;
        string[] Lines(string body) => body.Replace("\r\n ", "", StringComparison.Ordinal).Split("\r\n");
        var changed = Lines(after).Zip(Lines(before)).Where(pair => pair.First != pair.Second).Select(pair => pair.First).ToArray();
        Assert.Equal(2, changed.Length);
        Assert.StartsWith("DTSTAMP:", changed[0]);
        Assert.Equal("ATTENDEE;CN=\"Some; One\";CUTYPE=INDIVIDUAL;EMAIL=\"someone@icloud.com\";PARTSTAT=TENTATIVE;RSVP=TRUE;ROLE=REQ-PARTICIPANT:/1234/principal/", changed[1]);
        Assert.Equal(Lines(before).Length, Lines(after).Length);
    }

    [Fact]
    public async Task One_time_of_a_repeating_event_over_CalDAV_gets_an_answer_of_its_own()
    {
        string[] people = ["ORGANIZER:mailto:pat@example.com", "ATTENDEE;PARTSTAT=ACCEPTED:mailto:pat@example.com", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:someone@icloud.com"];
        var calendar = _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("class.ics", TestCalDav.Event("class", ";TZID=America/Los_Angeles:20270301T090000", "Class",
            ["DTEND;TZID=America/Los_Angeles:20270301T100000", "RRULE:FREQ=WEEKLY;COUNT=5", "EXDATE;TZID=America/Los_Angeles:20270308T090000", .. people]));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await ConnectAsync(host, owner, _home.ICloud());

        // After the clocks change: nine o'clock there all the same.
        var third = await EventAsync(owner, "Class", "2027-03-15", "2027-03-16");
        Assert.Equal("2027-03-15T16:00:00Z", third.GetProperty("start").GetString());
        var answered = await Ok(await AnswerAsync(owner, third, "declined"));
        Assert.Equal(("declined", "2027-03-15T16:00:00Z", "2027-03-15T17:00:00Z"), (Answer(answered), answered.GetProperty("start").GetString(), answered.GetProperty("end").GetString()));
        Assert.Equal(third.GetProperty("id").GetString(), answered.GetProperty("id").GetString());
        var body = calendar.Events["class.ics"].Body;
        Assert.Contains("RECURRENCE-ID;TZID=America/Los_Angeles:20270315T090000\r\nDTSTART;TZID=America/Los_Angeles:20270315T090000\r\n", body);
        Assert.Contains("DTEND;TZID=America/Los_Angeles:20270315T100000\r\n", body);
        Assert.Single(body.Split("RRULE"), part => part.StartsWith(":FREQ", StringComparison.Ordinal));
        Assert.Equal(2, body.Split("EXDATE").Length);
        Assert.Equal("none", Answer(await EventAsync(owner, "Class", "2027-03-22", "2027-03-23")));

        // That time again, which is on its own now; then every one.
        Assert.Equal("tentative", Answer(await Ok(await AnswerAsync(owner, third, "tentative"))));
        Assert.Equal(3, calendar.Events["class.ics"].Body.Split("BEGIN:VEVENT").Length);
        await Ok(await AnswerAsync(owner, third, "accepted", all: true));
        foreach (var (from, to) in new[] { ("2027-03-01", "2027-03-02"), ("2027-03-15", "2027-03-16"), ("2027-03-29", "2027-03-30") })
            Assert.Equal("accepted", Answer(await EventAsync(owner, "Class", from, to)));
        Assert.Equal(3, calendar.Events["class.ics"].Body.Split("BEGIN:VEVENT").Length);
    }

    [Fact]
    public async Task What_a_provider_wont_have_is_said_and_nothing_here_changes()
    {
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("party.ics", TestCalDav.Event("party", ":20261214T180000Z", "Party", "DTEND:20261214T200000Z",
            "ORGANIZER:mailto:pat@example.com", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:someone@icloud.com"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await ConnectAsync(host, owner, _home.ICloud());
        var party = await EventAsync(owner, "Party");
        _home.Dav.Instead = request => request.Method == "PUT" ? new HttpResponseMessage(HttpStatusCode.Forbidden) : null;
        Assert.Contains("didn’t let Uncloud", await ProblemAsync(await AnswerAsync(owner, party, "accepted"), HttpStatusCode.BadRequest));
        _home.Dav.Instead = request => request.Method == "PUT" ? new HttpResponseMessage(HttpStatusCode.PreconditionFailed) : null;
        Assert.Contains("being changed", await ProblemAsync(await AnswerAsync(owner, party, "accepted"), HttpStatusCode.BadRequest));
        _home.Dav.Instead = null;
        Assert.Equal("none", Answer(await EventAsync(owner, "Party")));
    }

    [Fact]
    public async Task One_time_the_organizer_has_moved_isnt_answered_for_when_it_was()
    {
        var calendar = _home.Google.Add(_home.Google.Address, "Me", primary: true)
            .Put("weekly", TestGoogle.At("2027-01-04T09:00:00-08:00"), TestGoogle.At("2027-01-04T10:00:00-08:00"), "Weekly", new { attendees = Guests(), recurrence = new[] { "RRULE:FREQ=WEEKLY" } });
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await _home.ConnectGoogleAsync(host, owner);
        var second = await EventAsync(owner, "Weekly", "2027-01-11", "2027-01-12");
        // Not known of here yet: only the time itself says, and the event it's one of doesn't.
        calendar.Put("weekly_20270111T170000Z", TestGoogle.At("2027-01-11T19:00:00-08:00"), TestGoogle.At("2027-01-11T20:00:00-08:00"), "Weekly",
            new { attendees = Guests(), recurringEventId = "weekly", originalStartTime = TestGoogle.At("2027-01-11T09:00:00-08:00") });
        Assert.Contains("has changed", await ProblemAsync(await AnswerAsync(owner, second, "accepted"), HttpStatusCode.PreconditionFailed));
        Assert.Empty(_home.Google.Told);
        var now = await EventAsync(owner, "Weekly", "2027-01-11", "2027-01-12");
        Assert.Equal(("2027-01-12T03:00:00Z", "none"), (now.GetProperty("start").GetString(), Answer(now)));
        Assert.Equal("accepted", Answer(await Ok(await AnswerAsync(owner, now, "accepted"))));
    }

    [Fact]
    public async Task A_time_given_on_another_clock_is_answered_on_the_events_own()
    {
        var calendar = _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("odd.ics", TestCalDav.Event("odd", ";TZID=America/New_York:20270301T090000", "Odd",
            "DTEND;TZID=America/New_York:20270301T100000", "RDATE:20270303T150000Z", "ORGANIZER:mailto:pat@example.com", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:someone@icloud.com"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await ConnectAsync(host, owner, _home.ICloud());
        var extra = await EventAsync(owner, "Odd", "2027-03-03", "2027-03-04");
        Assert.Equal("declined", Answer(await Ok(await AnswerAsync(owner, extra, "declined"))));
        var body = calendar.Events["odd.ics"].Body;
        Assert.Contains("RECURRENCE-ID;TZID=America/New_York:20270303T100000\r\nDTSTART;TZID=America/New_York:20270303T100000\r\n", body);
        Assert.Contains("DTEND;TZID=America/New_York:20270303T110000\r\n", body);
        var events = (await GetAsync(owner, "events?from=2027-03-01&to=2027-03-08")).GetProperty("events").EnumerateArray().ToArray();
        Assert.Equal([("2027-03-01T14:00:00Z", "none"), ("2027-03-03T15:00:00Z", "declined")], events.Select(each => (each.GetProperty("start").GetString()!, Answer(each)!)));
    }

    [Fact]
    public async Task Answering_all_of_it_leaves_what_has_been_as_it_was_answered()
    {
        string[] people = ["ORGANIZER:mailto:pat@example.com", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:someone@icloud.com"];
        string Apart(string day, string answer) => string.Join("\r\n", "END:VEVENT", "BEGIN:VEVENT", "UID:class", "DTSTAMP:20261201T000000Z", $"RECURRENCE-ID:{day}T170000Z", $"DTSTART:{day}T180000Z",
            $"DTEND:{day}T190000Z", "SUMMARY:Class, moved", people[0], $"ATTENDEE;PARTSTAT={answer}:mailto:someone@icloud.com");
        var past = DateTime.UtcNow.AddDays(-14).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var coming = DateTime.UtcNow.AddDays(14).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var calendar = _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("class.ics", TestCalDav.Event("class", $":{past}T170000Z", "Class",
            [$"DTEND:{past}T180000Z", "RRULE:FREQ=WEEKLY", .. people, Apart(past, "DECLINED"), Apart(coming, "NEEDS-ACTION")]));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await ConnectAsync(host, owner, _home.ICloud());
        var next = DateTime.UtcNow.AddDays(7);
        var one = await EventAsync(owner, "Class", next.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), next.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        await Ok(await AnswerAsync(owner, one, "accepted", all: true));
        var parts = calendar.Events["class.ics"].Body.Split("BEGIN:VEVENT");
        Assert.Contains("PARTSTAT=ACCEPTED", parts[1]);
        Assert.Contains("PARTSTAT=DECLINED", parts[2]);
        Assert.Contains("PARTSTAT=ACCEPTED", parts[3]);
    }

    [Fact]
    public async Task All_of_an_event_over_CalDAV_is_answered_when_only_some_of_it_already_has_been()
    {
        _home.Clock.Advance(new DateTimeOffset(2027, 2, 1, 12, 0, 0, TimeSpan.Zero) - DateTimeOffset.UtcNow);
        _home.Dav.Calendars["home"] = new TestDavCalendar("Home").Put("class.ics", TestCalDav.Event("class", ":20270301T170000Z", "Class",
            "DTEND:20270301T180000Z", "RRULE:FREQ=WEEKLY;COUNT=5", "ORGANIZER:mailto:pat@example.com", "ATTENDEE;PARTSTAT=NEEDS-ACTION:mailto:someone@icloud.com"));
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        await ConnectAsync(host, owner, _home.ICloud());
        var first = await EventAsync(owner, "Class", "2027-03-01", "2027-03-02");
        await Ok(await AnswerAsync(owner, first, "accepted", all: true));
        await Ok(await AnswerAsync(owner, await EventAsync(owner, "Class", "2027-03-08", "2027-03-09"), "declined"));
        // Going after all, to every one of them.
        await Ok(await AnswerAsync(owner, first, "accepted", all: true));
        Assert.Equal("accepted", Answer(await EventAsync(owner, "Class", "2027-03-08", "2027-03-09")));
    }
}
