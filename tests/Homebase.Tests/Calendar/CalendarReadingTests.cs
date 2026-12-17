using System.Globalization;
using Homebase.Core.Calendar;
using NodaTime;

namespace Homebase.Tests.Calendar;

/// <summary>
/// Reading what providers send, and working out when repeating events are: each on its own clock across a change of
/// clocks, less the times called off, with the times moved where they were moved to.
/// </summary>
public sealed class CalendarReadingTests
{
    private static readonly DateTimeZone Pacific = DateTimeZoneProviders.Tzdb["America/Los_Angeles"];

    private static string File(params string[] lines) =>
        string.Join("\r\n", ["BEGIN:VCALENDAR", "VERSION:2.0", .. lines, "END:VCALENDAR", ""]);

    private static string Event(params string[] lines) => string.Join("\r\n", ["BEGIN:VEVENT", "UID:one", .. lines, "END:VEVENT"]);

    private static ReadSeries Ics(string file, string? zone = null) => CalendarReading.Read(CalendarReading.Ics, file, ["me@example.com"], zone)!;

    private static ReadSeries Google(string json) => CalendarReading.Read(CalendarReading.Google, json, [], "America/Los_Angeles")!;

    /// <summary>When something is in a range, in UTC, or as days.</summary>
    private static string[] Times(ReadSeries series, string from, string to, DateTimeZone? viewer = null)
    {
        var zone = viewer ?? Pacific;
        Instant Day(string day) => zone.AtStartOfDay(LocalDate.FromDateOnly(DateOnly.Parse(day, CultureInfo.InvariantCulture))).ToInstant();
        return [.. CalendarRepeats.Between(series, Day(from), Day(to), zone).OrderBy(each => each.From).Select(each => each.Start.Day
            ? each.Start.At.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : each.From.ToString("uuuu-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture))];
    }

    [Fact]
    public void A_weekly_nine_o_clock_stays_at_nine_across_a_change_of_clocks()
    {
        var series = Ics(File(Event("DTSTART;TZID=America/Los_Angeles:20260302T090000", "DTEND;TZID=America/Los_Angeles:20260302T100000", "RRULE:FREQ=WEEKLY")));

        // Clocks went forward on 8 March 2026: nine in the morning was 17:00 in UTC, then 16:00.
        Assert.Equal(["2026-03-02T17:00Z", "2026-03-09T16:00Z", "2026-03-16T16:00Z"], Times(series, "2026-03-01", "2026-03-20"));
        // And the same for somebody looking from somewhere whose clocks change on another day.
        Assert.Equal(["2026-03-02T17:00Z", "2026-03-09T16:00Z", "2026-03-16T16:00Z"],
            Times(series, "2026-03-01", "2026-03-20", DateTimeZoneProviders.Tzdb["Europe/London"]));
    }

    [Fact]
    public void A_time_the_clocks_skip_is_an_hour_on_and_one_they_repeat_is_the_first()
    {
        var series = Ics(File(Event("DTSTART;TZID=America/Los_Angeles:20260307T023000", "DURATION:PT1H", "RRULE:FREQ=DAILY;COUNT=2")));
        Assert.Equal(["2026-03-07T10:30Z", "2026-03-08T10:30Z"], Times(series, "2026-03-01", "2026-03-20"));

        var autumn = Ics(File(Event("DTSTART;TZID=America/Los_Angeles:20261101T013000", "DURATION:PT1H")));
        Assert.Equal(["2026-11-01T08:30Z"], Times(autumn, "2026-10-30", "2026-11-03"));
    }

    [Fact]
    public void Times_called_off_and_moved_are_as_they_are_now()
    {
        var series = Ics(File(
            Event("DTSTART;TZID=America/Los_Angeles:20261201T090000", "DTEND;TZID=America/Los_Angeles:20261201T093000", "SUMMARY:Standup",
                "RRULE:FREQ=DAILY;UNTIL=20261206T170000Z", "EXDATE;TZID=America/Los_Angeles:20261202T090000"),
            // Moved from the 3rd to the 10th, past the last of them, its time given in UTC.
            Event("RECURRENCE-ID:20261203T170000Z", "DTSTART;TZID=America/Los_Angeles:20261210T140000", "DURATION:PT30M", "SUMMARY:Standup, late"),
            Event("RECURRENCE-ID;TZID=America/Los_Angeles:20261204T090000", "DTSTART;TZID=America/Los_Angeles:20261204T090000", "STATUS:CANCELLED")));

        Assert.Equal(["2026-12-01T17:00Z", "2026-12-05T17:00Z", "2026-12-06T17:00Z", "2026-12-10T22:00Z"], Times(series, "2026-12-01", "2026-12-31"));
        // Each is still known by when it was meant to be, wherever it went.
        var moved = new EventTime(new DateTime(2026, 12, 3, 17, 0, 0), false, CalendarZones.Utc);
        Assert.Equal("Standup, late", CalendarRepeats.Find(series, moved, Pacific)!.Event.Title);
        Assert.Null(CalendarRepeats.Find(series, moved with { At = new DateTime(2026, 12, 2, 17, 0, 0) }, Pacific));
        Assert.Null(CalendarRepeats.Find(series, moved with { At = new DateTime(2026, 12, 4, 17, 0, 0) }, Pacific));
        Assert.Null(CalendarRepeats.Find(series, moved with { At = new DateTime(2026, 12, 5, 18, 0, 0) }, Pacific));
        // What touches a later range is found even though the rules end before it.
        Assert.True(CalendarRepeats.Span(series)!.Value.Last > new DateTimeOffset(2026, 12, 10, 14, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds());
    }

    [Fact]
    public void Whole_days_are_the_same_days_everywhere_and_end_when_they_say()
    {
        var series = Ics(File(Event("DTSTART;VALUE=DATE:20261224", "DTEND;VALUE=DATE:20261227", "SUMMARY:Away")));
        foreach (var zone in new[] { "America/Los_Angeles", "Pacific/Auckland", "Pacific/Honolulu" })
        {
            var viewer = DateTimeZoneProviders.Tzdb[zone];
            Assert.Equal(["2026-12-24"], Times(series, "2026-12-26", "2026-12-27", viewer));
            Assert.Empty(Times(series, "2026-12-27", "2026-12-28", viewer));
            Assert.Empty(Times(series, "2026-12-23", "2026-12-24", viewer));
        }
        Assert.Equal(["2028-02-29", "2032-02-29"], Times(Ics(File(Event("DTSTART;VALUE=DATE:20240229", "RRULE:FREQ=YEARLY"))), "2027-01-01", "2033-01-01"));
    }

    [Theory]
    // A last day, for an event at a time, takes that day in.
    [InlineData("FREQ=DAILY;UNTIL=20261203", 3)]
    // A last moment in UTC is taken on the event's own clock: 17:00 there is 9 in the morning here.
    [InlineData("FREQ=DAILY;UNTIL=20261203T170000Z", 3)]
    [InlineData("FREQ=DAILY;UNTIL=20261203T165959Z", 2)]
    [InlineData("FREQ=DAILY;COUNT=2", 2)]
    // "For ever", as some calendars write it.
    [InlineData("FREQ=DAILY;UNTIL=99991231T235959Z", 31)]
    // Never again, however long it's looked for.
    [InlineData("FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=31", 1)]
    // Nobody's calendar: every second would keep the host busy for minutes, and it isn't tried.
    [InlineData("FREQ=SECONDLY", 1)]
    [InlineData("FREQ=DAILY;BYHOUR=0,1,2,3,4,5,6,7,8,9;BYMINUTE=0,1,2,3,4,5,6,7,8,9;BYSECOND=0,1,2,3", 1)]
    // Nor anything that isn't a rule.
    [InlineData("FREQ=SOMETIMES", 1)]
    [InlineData("FREQ=DAILY;INTERVAL=0", 1)]
    public void Rules_end_when_they_say_and_odd_ones_cost_only_themselves(string rule, int times)
    {
        var series = Ics(File(Event("DTSTART;TZID=America/Los_Angeles:20261201T090000", "DURATION:PT1H", "SUMMARY:It", $"RRULE:{rule}")));
        Assert.Equal(times, Times(series, "2026-12-01", "2027-01-01").Length);
    }

    [Fact]
    public void Extra_times_are_added_once()
    {
        var series = Ics(File(Event("DTSTART;TZID=America/Los_Angeles:20261201T090000", "DURATION:PT1H", "RRULE:FREQ=DAILY;COUNT=2",
            "RDATE;TZID=America/Los_Angeles:20261202T090000,20261215T110000", "RDATE;VALUE=PERIOD:20261216T170000Z/PT1H")));
        Assert.Equal(["2026-12-01T17:00Z", "2026-12-02T17:00Z", "2026-12-15T19:00Z", "2026-12-16T17:00Z"], Times(series, "2026-12-01", "2027-01-01"));
    }

    [Theory]
    [InlineData("America/New_York")]
    // As Outlook writes it, and as older programs do.
    [InlineData("Eastern Standard Time")]
    [InlineData("/freeassociation.sourceforge.net/America/New_York")]
    public void Time_zones_are_known_by_their_many_names(string name)
    {
        var series = Ics(File(Event($"DTSTART;TZID={name}:20260715T090000", "DURATION:PT1H")));
        Assert.Equal(["2026-07-15T13:00Z"], Times(series, "2026-07-01", "2026-08-01"));
    }

    [Fact]
    public void A_zone_nobody_knows_is_one_whose_clocks_do_the_same()
    {
        string[] zone =
        [
            "BEGIN:VTIMEZONE", "TZID:Customized Time Zone", "BEGIN:STANDARD", "DTSTART:16010101T020000", "TZOFFSETFROM:-0400", "TZOFFSETTO:-0500",
            "RRULE:FREQ=YEARLY;BYDAY=1SU;BYMONTH=11", "END:STANDARD", "BEGIN:DAYLIGHT", "DTSTART:16010101T020000", "TZOFFSETFROM:-0500", "TZOFFSETTO:-0400",
            "RRULE:FREQ=YEARLY;BYDAY=2SU;BYMONTH=3", "END:DAYLIGHT", "END:VTIMEZONE",
        ];
        var series = Ics(File([.. zone, Event("DTSTART;TZID=Customized Time Zone:20260715T090000", "DURATION:PT1H")]));
        Assert.Equal("America/New_York", series.Main!.Start.Zone);
        Assert.Equal(["2026-07-15T13:00Z"], Times(series, "2026-07-01", "2026-08-01"));

        // With nothing to go on, it's on the calendar's own clock.
        var lost = Ics(File(Event("DTSTART;TZID=Nowhere/Known:20260715T090000", "DURATION:PT1H")), "Europe/Paris");
        Assert.Equal(["2026-07-15T07:00Z"], Times(lost, "2026-07-01", "2026-08-01"));
    }

    [Fact]
    public void What_the_schedule_needs_is_read_from_iCalendar()
    {
        var read = Ics(File(Event("DTSTART;TZID=America/Los_Angeles:20261214T090000", "DTEND;TZID=America/New_York:20261214T170000",
            "SUMMARY:Flight\\, then dinner", "LOCATION:SFO", "DESCRIPTION:Gate 5\\nJoin https://us02web.zoom.us/j/123?pwd=a1.", "STATUS:TENTATIVE",
            "ORGANIZER;CN=Pat:mailto:pat@example.com", "ATTENDEE;CN=Me;PARTSTAT=DECLINED:mailto:Me@Example.com",
            "ATTENDEE;PARTSTAT=ACCEPTED;ROLE=OPT-PARTICIPANT:mailto:sam@example.com"))).Main!;

        Assert.Equal("Flight, then dinner", read.Title);
        Assert.Equal("SFO", read.Location);
        Assert.True(read.Tentative);
        Assert.True(read.Busy);
        Assert.Equal(CalendarAnswers.Declined, read.Answer);
        Assert.Equal("https://us02web.zoom.us/j/123?pwd=a1", read.Video);
        // Five hours in the air, whatever the clocks at each end say.
        Assert.Equal(Duration.FromHours(5), read.End.ToInstant(Pacific) - read.Start.ToInstant(Pacific));
        // The one who asked is among the guests, though the invitation doesn't list them.
        Assert.Equal([("Pat", true), ("Me", false), (null, false)], read.Guests.Select(guest => (guest.Name, guest.Organizer)));
        Assert.True(read.Guests[2].Optional);
    }

    [Theory]
    [InlineData("DTSTART;VALUE=DATE:20261214", null, false)]
    [InlineData("DTSTART;VALUE=DATE:20261214", "TRANSP:OPAQUE", true)]
    [InlineData("DTSTART:20261214T090000Z", null, true)]
    [InlineData("DTSTART:20261214T090000Z", "TRANSP:TRANSPARENT", false)]
    public void Whole_days_are_busy_only_when_they_say_so(string start, string? transparency, bool busy)
    {
        var read = Ics(File(Event([start, .. transparency is null ? Array.Empty<string>() : [transparency]])));
        Assert.Equal(busy, read.Main!.Busy);
    }

    [Fact]
    public void Googles_repeating_events_are_read_with_their_rules()
    {
        var series = Google("""
            {"id":"abc","status":"confirmed","summary":"Standup","transparency":"transparent",
             "start":{"dateTime":"2026-03-02T09:00:00-08:00","timeZone":"America/Los_Angeles"},
             "end":{"dateTime":"2026-03-02T09:30:00-08:00","timeZone":"America/Los_Angeles"},
             "recurrence":["EXDATE;TZID=America/Los_Angeles:20260309T090000","RRULE:FREQ=WEEKLY;UNTIL=20260324T065959Z;BYDAY=MO"],
             "hangoutLink":"https://meet.google.com/abc-defg-hij",
             "attendees":[{"email":"me@example.com","self":true,"responseStatus":"needsAction"},{"email":"room@example.com","resource":true}]}
            """);
        Assert.Equal(["2026-03-02T17:00Z", "2026-03-16T16:00Z", "2026-03-23T16:00Z"], Times(series, "2026-03-01", "2026-05-01"));
        Assert.False(series.Main!.Busy);
        Assert.Equal(CalendarAnswers.None, series.Main.Answer);
        Assert.Equal("https://meet.google.com/abc-defg-hij", series.Main.Video);
        Assert.Single(series.Main.Guests);

        var days = Google("""
            {"id":"d","status":"confirmed","start":{"date":"2026-12-01"},"end":{"date":"2026-12-02"},
             "recurrence":["RRULE:FREQ=DAILY;COUNT=4","EXDATE;VALUE=DATE:20261202","RDATE;VALUE=DATE:20261210"]}
            """);
        Assert.Equal(["2026-12-01", "2026-12-03", "2026-12-04", "2026-12-10"], Times(days, "2026-12-01", "2026-12-31"));
        Assert.True(days.Main!.Busy);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Sign in</html>")]
    [InlineData("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:x\r\nDTSTART:soon\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    [InlineData("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:x\r\nDTSTART:00010101T000000Z\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")]
    public void What_cant_be_read_is_nothing_rather_than_a_mistake(string body)
    {
        Assert.Null(CalendarReading.Read(CalendarReading.Ics, body, [], null));
        Assert.Null(CalendarReading.Read(CalendarReading.Google, body, [], null));
    }

    [Fact]
    public void An_event_written_as_never_ending_ends()
    {
        var series = Ics(File(Event("DTSTART:20261214T090000Z", "DTEND:99991231T235959Z")));
        Assert.NotNull(CalendarRepeats.Span(series));
        Assert.Single(Times(series, "2030-01-01", "2030-01-02"));
    }

    [Fact]
    public void One_odd_event_costs_itself_and_not_the_day()
    {
        var root = Directory.CreateTempSubdirectory("homebase-calendar-").FullName;
        try
        {
            var store = new CalendarStore(root);
            using (var index = store.Open())
            {
                index.SetCalendars("account", [new FoundCalendar("", "Home", null, Owned: true, Writable: true)]);
                var calendar = index.Calendars("account")[0];
                // Each time of it lasts thousands of years, so the later ones end past the last date there is.
                index.Put(calendar, [], "odd", null, CalendarReading.Ics,
                    File(Event("DTSTART:20200101T090000Z", "DTEND:99991231T235959Z", "SUMMARY:Odd", "RRULE:FREQ=YEARLY")));
                index.Put(calendar, [], "lunch", null, CalendarReading.Ics, File(Event("DTSTART:21501214T120000Z", "SUMMARY:Lunch")));
            }
            Assert.Contains(new CalendarReader(store, new CalendarOptions()).Events("2150-12-14", "2150-12-15", null).Events, each => each.Title == "Lunch");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_calendar_kept_by_a_link_is_taken_apart_into_its_events()
    {
        var feed = CalendarText.Split(File(
            "X-WR-CALNAME:Family\\, and friends", "X-WR-TIMEZONE:Europe/Paris",
            "BEGIN:VTIMEZONE", "TZID:Made Up", "BEGIN:STANDARD", "DTSTART:19700101T000000", "TZOFFSETFROM:+0300", "TZOFFSETTO:+0300", "END:STANDARD", "END:VTIMEZONE",
            "BEGIN:VTIMEZONE", "TZID:Europe/Paris", "BEGIN:STANDARD", "DTSTART:19700101T000000", "TZOFFSETFROM:+0100", "TZOFFSETTO:+0100", "END:STANDARD", "END:VTIMEZONE",
            "BEGIN:VEVENT", "UID:a", "DTSTART;TZID=Made Up:20261214T090000", "RRULE:FREQ=DAILY", "BEGIN:VALARM", "UID:alarm", "END:VALARM", "END:VEVENT",
            "BEGIN:VEVENT", "UID:b-with-a-long-na", " me", "DTSTART;TZID=Europe/Paris:20261214T090000", "END:VEVENT",
            "BEGIN:VEVENT", "UID:a", "RECURRENCE-ID;TZID=Made Up:20261215T090000", "DTSTART;TZID=Made Up:20261215T100000", "END:VEVENT",
            // Two with one name that aren't one event, and two with none.
            "BEGIN:VEVENT", "UID:a", "DTSTART:20261220T090000Z", "END:VEVENT",
            "BEGIN:VEVENT", "DTSTART:20261221T090000Z", "END:VEVENT",
            "BEGIN:VEVENT", "DTSTART:20261222T090000Z", "END:VEVENT",
            // Cut short, as a file can be; the next is whole.
            "BEGIN:VEVENT", "UID:cut", "BEGIN:VEVENT", "UID:whole", "DTSTART:20261223T090000Z", "END:VEVENT"))!;

        Assert.Equal("Family, and friends", feed.Name);
        Assert.Equal("Europe/Paris", feed.Zone);
        Assert.Equal(["a", "b-with-a-long-name", "a#2", "#1", "#2", "whole"], feed.Events.Select(each => each.Key));
        // Kept with the zone nobody else knows, and without the one everybody does.
        Assert.Contains("TZID:Made Up", feed.Events[0].Text);
        Assert.DoesNotContain("BEGIN:VTIMEZONE", feed.Events[1].Text);
        Assert.Equal(["2026-12-14T06:00Z", "2026-12-15T07:00Z", "2026-12-16T06:00Z"], Times(Ics(feed.Events[0].Text), "2026-12-13", "2026-12-17", DateTimeZone.Utc));
        Assert.Null(CalendarText.Split("<html>This calendar isn’t shared any more.</html>"));
    }

    [Theory]
    [InlineData("Gate 5 & <3\nSee https://example.com/a?b=1&c=2.",
        "Gate 5 &amp; &lt;3<br>See <a href=\"https://example.com/a?b=1&amp;c=2\" target=\"_blank\" rel=\"noopener noreferrer\">https://example.com/a?b=1&amp;c=2</a>.")]
    [InlineData("<b>Agenda</b>\n<a href=\"https://example.com/\">Notes</a>",
        "<b>Agenda</b><br><a href=\"https://example.com/\" target=\"_blank\" rel=\"noopener noreferrer\">Notes</a>")]
    [InlineData("<p onclick=\"x()\" style=\"color:red\">Hi<script>alert(1)</script><img src=\"https://example.com/seen.gif\"></p>", "<p>Hi</p>")]
    [InlineData("<a href=\"javascript:alert(1)\">a</a><a href=\"/api/users\">b</a><iframe src=\"https://example.com\"></iframe><br>", "<a>a</a><a>b</a><br>")]
    public void Notes_are_cleaned_and_keep_their_links(string notes, string html) => Assert.Equal(html, CalendarReader.Notes(notes).Html);

    [Fact]
    public void Notes_are_words_as_well() =>
        Assert.Equal("Agenda\nOne & two", CalendarReader.Notes("<b>Agenda</b><br>One &amp; two").Text);
}
