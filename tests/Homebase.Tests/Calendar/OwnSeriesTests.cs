using Homebase.Core.Calendar;
using Homebase.Core.Notes;
using NodaTime;

namespace Homebase.Tests.Calendar;

/// <summary>
/// Changing a repeating event of the person's own calendar, worked out on what was read of it and written out and read
/// again each time, as it's kept: one time of it, that and the rest, or all.
/// </summary>
public sealed class OwnSeriesTests
{
    private const string Here = "America/Los_Angeles";
    private static readonly DateTimeZone Zone = DateTimeZoneProviders.Tzdb[Here];
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static EventTime At(string text, string? zone = Here) => text.Length == 10
        ? new EventTime(DateTime.Parse(text), true, null)
        : new EventTime(DateTime.Parse(text), false, zone);

    /// <summary>As it is once it's been kept and read back, which is what's changed next.</summary>
    private static ReadSeries Kept(ReadSeries series) =>
        Assert.IsType<ReadSeries>(CalendarReading.Read(CalendarReading.Ics, CalendarIcs.Own("0123456789abcdef0123456789abcdef", series, Now), [], null));

    private static ReadSeries Piano(string rule = "FREQ=WEEKLY;BYDAY=MO", string start = "2026-12-07T16:30", string end = "2026-12-07T17:30") =>
        Kept(new ReadSeries(new ReadEvent { Title = "Piano", Location = "14 Alder St", Start = At(start), End = At(end), Busy = true, Rules = rule.Length > 0 ? [rule] : [] }, []));

    /// <summary>When it is from the start of December to the end of January, as "MM-dd HH:mm title".</summary>
    private static string[] Times(ReadSeries? series, string until = "2027-01-20") => series is null ? [] :
    [
        .. CalendarRepeats.Between(series, At("2026-12-01T00:00").ToInstant(Zone), At(until + "T00:00").ToInstant(Zone), Zone).OrderBy(each => each.From)
            .Select(each => each.Start.Day ? $"{each.Start.At:MM-dd} {each.Event.Title}" : $"{each.From.InZone(Zone).ToDateTimeUnspecified():MM-dd HH:mm} {each.Event.Title}"),
    ];

    private static Happening Seen(ReadSeries series, string at) =>
        CalendarRepeats.Between(series, At(at).ToInstant(Zone), At(at).ToInstant(Zone) + Duration.FromMilliseconds(1), Zone).Single();

    private static (ReadSeries Now, ReadSeries? Before) Change(ReadSeries series, string at, Which which, EventEdit edit)
    {
        var (now, before) = OwnSeries.Change(series, Seen(series, at), which, edit);
        return (Kept(now), before is null ? null : Kept(before));
    }

    private static EventEdit To(string start, string end) => new(Start: At(start), End: At(end));

    [Fact]
    public void What_is_written_is_read_back_as_it_was()
    {
        var whole = new ReadEvent
        {
            Title = "Trip; with, everything \\ and more", Location = "Über Straße 1, München", Notes = "First line\nsecond, longer than seventy-five bytes so that it has to be folded somewhere: ☕️☕️☕️",
            Start = At("2026-12-24"), End = At("2026-12-27"), Busy = false, Rules = ["FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=24;UNTIL=20301231"], Except = [At("2027-12-24")],
        };
        var read = Kept(new ReadSeries(whole, [whole with { Title = "Not that year", Original = At("2028-12-24"), Start = At("2028-12-26"), End = At("2028-12-27"), Rules = [], Except = [] }]));
        var main = read.Main!;
        Assert.Equal((whole.Title, whole.Location, whole.Notes, whole.Start, whole.End, false), (main.Title, main.Location, main.Notes, main.Start, main.End, main.Busy));
        Assert.Equal(whole.Rules[0], CalendarRepeats.Plain(Assert.Single(main.Rules), main.Start)?.Text);
        Assert.Equal(At("2027-12-24"), Assert.Single(main.Except));
        Assert.Equal((At("2028-12-24"), At("2028-12-26"), "Not that year"), (read.Changed[0].Original, read.Changed[0].Start, read.Changed[0].Title));

        // On its own clock, not the world's, so it stays at its time when the clocks change; or on the world's, where that's whose it is.
        Assert.Equal(At("2026-12-07T16:30"), Piano().Main!.Start);
        Assert.Equal(CalendarZones.Utc, Kept(new ReadSeries(whole with { Start = At("2026-12-07T16:30", CalendarZones.Utc), End = At("2026-12-07T17:30", CalendarZones.Utc), Rules = [], Except = [] }, [])).Main!.Start.Zone);
    }

    [Fact]
    public void One_time_is_changed_and_the_rest_stay()
    {
        var (now, before) = Change(Piano(), "2026-12-14T16:30", Which.One, To("2026-12-15T10:00", "2026-12-15T11:00") with { Title = "Recital" });
        Assert.Null(before);
        Assert.Equal(["12-07 16:30 Piano", "12-15 10:00 Recital", "12-21 16:30 Piano", "12-28 16:30 Piano"], Times(now, "2027-01-01"));
        // And again, as it is by now.
        (now, _) = Change(now, "2026-12-15T10:00", Which.One, new EventEdit(Title: "Concert"));
        Assert.Equal(["12-07 16:30 Piano", "12-15 10:00 Concert", "12-21 16:30 Piano", "12-28 16:30 Piano"], Times(now, "2027-01-01"));
        Assert.Single(now.Changed);
    }

    [Fact]
    public void All_of_them_go_where_the_one_looked_at_goes()
    {
        var (now, before) = Change(Piano(), "2026-12-14T16:30", Which.All, To("2026-12-15T17:00", "2026-12-15T17:45"));
        Assert.Null(before);
        Assert.Equal("FREQ=WEEKLY;BYDAY=TU", CalendarRepeats.Plain(now.Main!.Rules[0], now.Main.Start)?.Text);
        Assert.Equal(["12-08 17:00 Piano", "12-15 17:00 Piano", "12-22 17:00 Piano"], Times(now, "2026-12-29"));
        Assert.Equal(TimeSpan.FromMinutes(45), now.Main.End.At - now.Main.Start.At);

        // One on a date of each month is on the date it went to.
        var rent = Piano("FREQ=MONTHLY;BYMONTHDAY=10", "2026-12-10T09:00", "2026-12-10T10:00");
        Assert.Equal(["12-12 09:00 Piano", "01-12 09:00 Piano"], Times(Change(rent, "2027-01-10T09:00", Which.All, To("2027-01-12T09:00", "2027-01-12T10:00")).Now));
    }

    [Fact]
    public void What_was_changed_or_left_out_of_a_series_stays_so_when_all_of_it_changes()
    {
        var series = Change(Piano(), "2026-12-14T16:30", Which.One, To("2026-12-15T10:00", "2026-12-15T11:00") with { Title = "Recital" }).Now;
        series = Change(series, "2026-12-21T16:30", Which.One, new EventEdit(Notes: "Bring the score.")).Now;
        series = Kept(OwnSeries.Without(series, Seen(series, "2026-12-28T16:30"), Which.One)!);
        var now = Change(series, "2027-01-04T16:30", Which.All, To("2027-01-06T15:00", "2027-01-06T16:00") with { Location = "Home", Title = "Lesson" }).Now;
        // The one moved and renamed is where and what it was made. The one given notes goes with the rest, and keeps them.
        Assert.Equal(["12-09 15:00 Lesson", "12-15 10:00 Recital", "12-23 15:00 Lesson", "01-06 15:00 Lesson", "01-13 15:00 Lesson"], Times(now));
        Assert.All(now.All, each => Assert.Equal("Home", each.Location));
        Assert.Equal("Bring the score.", now.Changed.Single(each => each.Title == "Lesson").Notes);

        // Asked of the one that had been moved, off the days it repeats on, it's as they say, and the rest stay on those.
        now = Change(series, "2026-12-15T10:00", Which.All, To("2026-12-16T10:00", "2026-12-16T11:00")).Now;
        Assert.Equal(["12-07 10:00 Piano", "12-16 10:00 Recital", "12-21 10:00 Piano", "01-04 10:00 Piano", "01-11 10:00 Piano", "01-18 10:00 Piano"], Times(now));
    }

    /// <summary>Monday at six in Los Angeles is Tuesday in Tokyo, and stays a Monday wherever it's changed from.</summary>
    [Fact]
    public void Changed_from_another_time_zone_it_stays_on_its_own_clock()
    {
        const string there = "Asia/Tokyo";
        var series = Kept(OwnSeries.Without(Piano(start: "2026-12-07T18:00", end: "2026-12-07T19:00"), Seen(Piano(start: "2026-12-07T18:00", end: "2026-12-07T19:00"), "2026-12-21T18:00"), Which.One)!);
        var noon = new EventEdit(Start: At("2026-12-15T12:00", there), End: At("2026-12-15T13:00", there));
        Assert.Equal(["12-07 19:00 Piano", "12-14 19:00 Piano", "12-28 19:00 Piano", "01-04 19:00 Piano"], Times(Change(series, "2026-12-14T18:00", Which.All, noon).Now, "2027-01-05"));
        var (later, before) = Change(series, "2026-12-14T18:00", Which.Later, noon);
        Assert.Equal((["12-07 18:00 Piano"], ["12-14 19:00 Piano", "12-28 19:00 Piano", "01-04 19:00 Piano"]), (Times(before), Times(later, "2027-01-05")), Both);
        Assert.Equal(["12-07 18:00 Piano", "12-14 19:00 Piano", "12-28 18:00 Piano"], Times(Change(series, "2026-12-14T18:00", Which.One, noon).Now, "2027-01-01"));
        // Late enough there to be the next day here, they're all a day on, the one left out included.
        var (tuesdays, _) = Change(series, "2026-12-14T18:00", Which.All, new EventEdit(Start: At("2026-12-15T18:00", there), End: At("2026-12-15T19:00", there)));
        Assert.Equal((Here, "FREQ=WEEKLY;BYDAY=TU"), (tuesdays.Main!.Start.Zone, tuesdays.Main.Rules[0]));
        Assert.Equal(["12-08 01:00 Piano", "12-15 01:00 Piano", "12-29 01:00 Piano", "01-05 01:00 Piano"], Times(tuesdays, "2027-01-06"));
    }

    [Fact]
    public void One_on_a_date_goes_to_the_date_it_is_moved_to_in_every_month_that_has_it()
    {
        var rent = Piano("FREQ=MONTHLY;BYMONTHDAY=30", "2026-09-30", "2026-10-01");
        rent = Change(rent, "2026-12-30", Which.One, new EventEdit(Title: "Rent and deposit")).Now;
        rent = Kept(OwnSeries.Without(rent, Seen(rent, "2027-01-30"), Which.One)!);
        var now = Change(rent, "2026-10-30", Which.All, To("2026-10-31", "2026-11-01")).Now;
        Assert.Equal(("FREQ=MONTHLY;BYMONTHDAY=31", At("2026-10-31")), (now.Main!.Rules[0], now.Main.Start));
        Assert.Equal(["12-31 Rent and deposit", "03-31 Piano", "05-31 Piano"], Times(now, "2027-06-01"));

        // Into the next month, every one of them goes into the next.
        Assert.Equal(["12-02 Piano", "01-02 Rent and deposit", "03-02 Piano", "04-02 Piano"], Times(Change(rent, "2026-10-30", Which.All, To("2026-11-02", "2026-11-03")).Now, "2027-04-10"));
        // The 29th of February is a date of its own, and the first of March isn't.
        var leap = Piano("FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=29", "2024-02-29", "2024-03-01");
        Assert.Equal(["03-01 Piano"], Times(Change(leap, "2028-02-29", Which.All, To("2028-03-01", "2028-03-02")).Now, "2027-12-01"));
    }

    [Fact]
    public void Days_chosen_apart_from_the_one_moved_stay_as_they_are()
    {
        var standup = Piano("FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR", "2026-12-07T09:00", "2026-12-07T09:15");
        // Friday's, to the Monday after at ten: that one is where they said, and it's still every weekday, at ten.
        var (now, before) = Change(standup, "2026-12-11T09:00", Which.Later, To("2026-12-14T10:30", "2026-12-14T10:45"));
        Assert.Equal(["12-07 09:00 Piano", "12-08 09:00 Piano", "12-09 09:00 Piano", "12-10 09:00 Piano"], Times(before));
        Assert.Equal(["12-14 10:30 Piano", "12-14 10:30 Piano", "12-15 10:30 Piano", "12-16 10:30 Piano"], Times(now, "2026-12-17"));
        Assert.Equal("FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR", now.Main!.Rules[0]);
        (now, _) = Change(standup, "2026-12-09T09:00", Which.All, To("2026-12-12T09:00", "2026-12-12T09:15"));
        Assert.Equal(["12-07 09:00 Piano", "12-08 09:00 Piano", "12-10 09:00 Piano", "12-11 09:00 Piano", "12-12 09:00 Piano", "12-14 09:00 Piano"], Times(now, "2026-12-15"));
    }

    /// <summary>It ends when it did, unless moving would leave out its last or add one past it.</summary>
    [Theory]
    [InlineData("20261231", "2026-12-15", "20261231", 4)]
    [InlineData("20261228", "2026-12-15", "20261229", 4)]
    [InlineData("20261228", "2026-12-13", "20261228", 4)]
    [InlineData("20261227", "2026-12-13", "20261226", 3)]
    [InlineData("20261228", "2026-12-21", "20270104", 4)]
    public void Moved_it_is_on_as_many_days_as_it_was(string until, string to, string ends, int times)
    {
        var (now, _) = Change(Piano($"FREQ=WEEKLY;BYDAY=MO;UNTIL={until}"), "2026-12-14T16:30", Which.All, To($"{to}T16:30", $"{to}T17:30"));
        Assert.Contains($";UNTIL={ends}", now.Main!.Rules[0]);
        Assert.Equal(times, Times(now, "2027-03-01").Length);
    }

    [Fact]
    public void By_another_rule_it_begins_on_the_first_day_of_that()
    {
        static EventEdit Every(string rule) => new(Repeats: true, Repeat: RepeatRule.Of(rule));
        Assert.Equal(["12-21 16:30 Piano", "01-21 16:30 Piano"], Times(Change(Piano(), "2026-12-21T16:30", Which.All, Every("FREQ=MONTHLY;BYMONTHDAY=21")).Now, "2027-02-01"));
        Assert.Equal(["12-08 16:30 Piano", "12-10 16:30 Piano", "12-15 16:30 Piano"], Times(Change(Piano(), "2026-12-07T16:30", Which.All, Every("FREQ=WEEKLY;BYDAY=TU,TH")).Now, "2026-12-17"));
        // Moved back as well, it begins there.
        Assert.Equal(["12-03 10:00 Piano", "01-03 10:00 Piano"],
            Times(Change(Piano(), "2026-12-07T16:30", Which.All, To("2026-12-03T10:00", "2026-12-03T11:00") with { Repeats = true, Repeat = RepeatRule.Of("FREQ=MONTHLY;BYMONTHDAY=3") }).Now));
    }

    [Fact]
    public void This_one_and_later_become_an_event_of_their_own()
    {
        var series = Change(Piano(), "2026-12-28T16:30", Which.One, new EventEdit(Title: "Recital")).Now;
        series = Kept(OwnSeries.Without(series, Seen(series, "2026-12-14T16:30"), Which.One)!);
        var (now, before) = Change(series, "2026-12-21T16:30", Which.Later, To("2026-12-21T18:00", "2026-12-21T19:00"));
        Assert.Equal(["12-07 16:30 Piano"], Times(before));
        Assert.Equal(["12-21 18:00 Piano", "12-28 18:00 Recital", "01-04 18:00 Piano"], Times(now, "2027-01-08"));
        Assert.Equal("FREQ=WEEKLY;BYDAY=MO;UNTIL=20261220", CalendarRepeats.Plain(before!.Main!.Rules[0], before.Main.Start)?.Text);

        // From its first on is all of it, and one with nothing left before it leaves nothing behind.
        Assert.Null(Change(series, "2026-12-07T16:30", Which.Later, new EventEdit(Title: "Lesson")).Before);
        var gone = Kept(OwnSeries.Without(Piano(), Seen(Piano(), "2026-12-07T16:30"), Which.One)!);
        Assert.Null(Change(gone, "2026-12-14T16:30", Which.Later, new EventEdit(Title: "Lesson")).Before);
        // It still ends when it did.
        Assert.Equal(["12-14 16:30 Lesson", "12-21 16:30 Lesson"], Times(Change(Piano("FREQ=WEEKLY;BYDAY=MO;UNTIL=20261225"), "2026-12-14T16:30", Which.Later, new EventEdit(Title: "Lesson")).Now));
    }

    [Theory]
    [InlineData("2026-12-07T19:30", new[] { "12-07 16:30 Piano" })]
    [InlineData("2026-12-08T19:30", new[] { "12-07 16:30 Piano", "12-07 19:30 Piano", "12-08 16:30 Piano" })]
    public void A_split_keeps_earlier_times_on_the_same_day(string at, string[] earlier)
    {
        var series = Piano("FREQ=DAILY;BYHOUR=16,19;BYMINUTE=30");
        var seen = Seen(series, at);

        Assert.Equal(earlier, Times(Kept(OwnSeries.Without(series, seen, Which.Later)!)));
        var (now, before) = Change(series, at, Which.Later, new EventEdit(Title: "Lesson"));
        Assert.Equal(earlier, Times(before));
        Assert.Equal(at[5..10] + " 19:30 Lesson", Times(now)[0]);
    }

    /// <summary>Its times can go anywhere in their days, so where a rule ends is a day, unless it has more than one in each.</summary>
    [Theory]
    [InlineData("FREQ=MONTHLY;BYDAY=1MO", "2027-01-04T16:30", "12-07")]
    [InlineData("FREQ=WEEKLY;BYDAY=MO;BYMONTH=12,1", "2026-12-14T16:30", "12-07")]
    public void What_is_left_before_a_split_does_not_gain_a_day_by_moving(string rule, string at, string only)
    {
        var before = Kept(OwnSeries.Without(Piano(rule), Seen(Piano(rule), at), Which.Later)!);
        Assert.Equal([$"{only} 16:30 Piano"], Times(before));
        Assert.Equal([$"{only} 10:00 Piano"], Times(Change(before, "2026-12-07T16:30", Which.All, To("2026-12-07T10:00", "2026-12-07T11:00")).Now));
    }

    [Fact]
    public void The_cutoff_does_not_move_forward_on_the_day_clocks_skip_an_hour()
    {
        var series = Piano("FREQ=DAILY;BYHOUR=1,3;BYMINUTE=0", "2027-03-13T01:00", "2027-03-13T01:30");
        var before = Kept(OwnSeries.Without(series, Seen(series, "2027-03-14T03:00"), Which.Later)!);
        Assert.Equal(["03-13 01:00 Piano", "03-13 03:00 Piano", "03-14 01:00 Piano"], Times(before, "2027-03-16"));
    }

    [Fact]
    public void How_it_repeats_can_change_start_and_stop()
    {
        var once = Piano("");
        var (now, _) = Change(once, "2026-12-07T16:30", Which.All, new EventEdit(Repeats: true, Repeat: RepeatRule.Of("FREQ=DAILY;UNTIL=20261209")));
        Assert.Equal(["12-07 16:30 Piano", "12-08 16:30 Piano", "12-09 16:30 Piano"], Times(now));
        Assert.Equal(["12-08 16:30 Piano"], Times(Change(now, "2026-12-08T16:30", Which.All, new EventEdit(Repeats: true)).Now));

        // Stopping from one on leaves what was before it, and that one.
        var (last, before) = Change(Piano(), "2026-12-21T16:30", Which.Later, new EventEdit(Repeats: true));
        Assert.Equal((["12-07 16:30 Piano", "12-14 16:30 Piano"], ["12-21 16:30 Piano"]), (Times(before), Times(last)), Both);

        // On other days, what was changed or left out of the old ones is nothing to it; ending sooner, it's what's after that.
        var series = Change(Piano(), "2026-12-14T16:30", Which.One, new EventEdit(Title: "Recital")).Now;
        Assert.Equal(["12-07 16:30 Piano", "12-21 16:30 Piano", "01-04 16:30 Piano", "01-18 16:30 Piano"],
            Times(Change(series, "2026-12-07T16:30", Which.All, new EventEdit(Repeats: true, Repeat: RepeatRule.Of("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO"))).Now));
        Assert.Equal(["12-07 16:30 Piano", "12-14 16:30 Recital"],
            Times(Change(series, "2026-12-07T16:30", Which.All, new EventEdit(Repeats: true, Repeat: RepeatRule.Of("FREQ=WEEKLY;BYDAY=MO;UNTIL=20261220"))).Now));
    }

    private static readonly IEqualityComparer<(string[], string[])> Both =
        EqualityComparer<(string[], string[])>.Create((one, other) => one.Item1.SequenceEqual(other.Item1) && one.Item2.SequenceEqual(other.Item2), _ => 0);

    [Fact]
    public void Days_become_times_and_times_days()
    {
        var (days, _) = Change(Piano(), "2026-12-14T16:30", Which.All, To("2026-12-14", "2026-12-15"));
        Assert.Equal(["12-07 Piano", "12-14 Piano", "12-21 Piano"], Times(days, "2026-12-28"));
        var seen = CalendarRepeats.Find(days, At("2026-12-14"), Zone)!;
        var (times, _) = OwnSeries.Change(days, seen, Which.All, To("2026-12-16T08:00", "2026-12-16T09:00"));
        Assert.Equal(["12-09 08:00 Piano", "12-16 08:00 Piano", "12-23 08:00 Piano"], Times(Kept(times), "2026-12-28"));
    }

    [Fact]
    public void Deleting_one_later_ones_or_all_leaves_the_rest()
    {
        var series = Change(Piano(), "2026-12-28T16:30", Which.One, To("2026-12-29T10:00", "2026-12-29T11:00")).Now;
        ReadSeries? Without(string at, Which which) => OwnSeries.Without(series, Seen(series, at), which);
        Assert.Equal(["12-07 16:30 Piano", "12-21 16:30 Piano", "12-29 10:00 Piano"], Times(Without("2026-12-14T16:30", Which.One), "2027-01-01"));
        Assert.Equal(["12-07 16:30 Piano", "12-14 16:30 Piano", "12-21 16:30 Piano"], Times(Without("2026-12-29T10:00", Which.One), "2027-01-01"));
        Assert.Equal(["12-07 16:30 Piano", "12-14 16:30 Piano"], Times(Without("2026-12-21T16:30", Which.Later)));
        Assert.Null(Without("2026-12-14T16:30", Which.All));
        Assert.Null(Without("2026-12-07T16:30", Which.Later));

        // The last of them gone, there's no event.
        var two = Piano("FREQ=WEEKLY;BYDAY=MO;UNTIL=20261214");
        var one = Kept(OwnSeries.Without(two, Seen(two, "2026-12-07T16:30"), Which.One)!);
        Assert.Equal(["12-14 16:30 Piano"], Times(one));
        Assert.Null(OwnSeries.Without(one, Seen(one, "2026-12-14T16:30"), Which.One));
    }

    [Fact]
    public void A_weekly_time_stays_at_its_time_across_a_change_of_clocks()
    {
        var series = Piano("FREQ=WEEKLY;BYDAY=MO", "2027-03-01T09:00", "2027-03-01T10:00");
        var (now, before) = Change(series, "2027-03-15T09:00", Which.Later, To("2027-03-15T10:00", "2027-03-15T11:00"));
        Assert.Equal(["03-01 09:00 Piano", "03-08 09:00 Piano"], Times(before, "2027-04-01"));
        Assert.Equal(["03-15 10:00 Piano", "03-22 10:00 Piano", "03-29 10:00 Piano"], Times(now, "2027-04-01"));
    }

    /// <summary>One from another calendar can repeat in ways there are no words for here, which it goes on doing.</summary>
    [Fact]
    public void One_that_repeats_in_a_way_there_are_no_words_for_goes_on_as_it_did()
    {
        var first = Kept(new ReadSeries(Piano("FREQ=MONTHLY;BYDAY=1MO").Main! with { Also = [At("2026-12-23T16:30")], Video = "https://meet.google.com/abc-defg-hij",
            Guests = [new CalendarGuest("Kim", "kim@example.com", CalendarAnswers.Accepted, true, false, false), new CalendarGuest(null, "me@example.com", CalendarAnswers.Declined, false, true, true)] }, []));
        Assert.Equal((CalendarAnswers.Declined, "https://meet.google.com/abc-defg-hij"), (first.Main!.Answer, first.Main.Video));
        Assert.Equal([("Kim", "kim@example.com", true, false), (null, "me@example.com", false, true)], first.Main.Guests.Select(guest => (guest.Name, guest.Email!, guest.Organizer, guest.Self)));
        Assert.Equal(["12-07 16:30 Piano", "12-23 16:30 Piano", "01-04 16:30 Piano", "02-01 16:30 Piano"], Times(first, "2027-03-01"));

        Assert.Equal(["12-07 18:00 Piano", "12-23 18:00 Piano", "01-04 18:00 Piano", "02-01 18:00 Piano"], Times(Change(first, "2026-12-07T16:30", Which.All, To("2026-12-07T18:00", "2026-12-07T19:00")).Now, "2027-03-01"));
        var (now, before) = Change(first, "2027-01-04T16:30", Which.Later, new EventEdit(Title: "Lesson"));
        Assert.Equal((["12-07 16:30 Piano", "12-23 16:30 Piano"], ["01-04 16:30 Lesson", "02-01 16:30 Lesson"]), (Times(before, "2027-03-01"), Times(now, "2027-03-01")), Both);
        Assert.Equal(["12-07 16:30 Piano", "12-23 16:30 Piano"], Times(OwnSeries.Without(first, Seen(first, "2027-01-04T16:30"), Which.Later), "2027-03-01"));
        Assert.Equal(["12-07 16:30 Piano", "01-04 16:30 Piano"], Times(Kept(OwnSeries.Without(first, Seen(first, "2026-12-23T16:30"), Which.One)!)));
    }

    [Theory]
    [InlineData("FREQ=WEEKLY;BYDAY=MO", "FREQ=WEEKLY;BYDAY=MO")]
    [InlineData("FREQ=WEEKLY;COUNT=3", "FREQ=WEEKLY;UNTIL=20261221")]
    [InlineData("FREQ=WEEKLY;UNTIL=20261222T003000Z;BYDAY=MO", "FREQ=WEEKLY;BYDAY=MO;UNTIL=20261221")]
    [InlineData("FREQ=WEEKLY;UNTIL=20261222T002959Z;BYDAY=MO", "FREQ=WEEKLY;BYDAY=MO;UNTIL=20261220")]
    [InlineData("FREQ=WEEKLY;UNTIL=20261222", "FREQ=WEEKLY;UNTIL=20261222")]
    [InlineData("FREQ=DAILY;COUNT=99999", "FREQ=DAILY;COUNT=99999")]
    // Several a day, ending partway through one: that day's others aren't to come back.
    [InlineData("FREQ=DAILY;BYHOUR=16,19;BYMINUTE=30;COUNT=3", "FREQ=DAILY;BYHOUR=16,19;BYMINUTE=30;UNTIL=20261209T003000Z")]
    [InlineData("FREQ=HOURLY;INTERVAL=3;COUNT=2", "FREQ=HOURLY;INTERVAL=3;UNTIL=20261208T033000Z")]
    [InlineData("FREQ=DAILY;BYHOUR=16,19;BYMINUTE=30;UNTIL=20261209T003000Z", "FREQ=DAILY;BYHOUR=16,19;BYMINUTE=30;UNTIL=20261209T003000Z")]
    public void However_a_rule_says_it_ends_it_is_by_a_day(string rule, string day)
    {
        var start = At("2026-12-07T16:30");
        Assert.Equal(day, CalendarRepeats.ToADay(rule, start));
        Assert.Equal(Times(Piano(rule)), Times(Piano(day)));
    }

    [Theory]
    [InlineData("FREQ=WEEKLY", "FREQ=WEEKLY;BYDAY=MO")]
    [InlineData("FREQ=WEEKLY;WKST=SU;INTERVAL=1;BYDAY=WE,MO", "FREQ=WEEKLY;BYDAY=MO,WE")]
    [InlineData("FREQ=MONTHLY", "FREQ=MONTHLY;BYMONTHDAY=7")]
    [InlineData("FREQ=YEARLY", "FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=7")]
    [InlineData("BYDAY=TU;UNTIL=20270105;FREQ=WEEKLY;INTERVAL=3", "FREQ=WEEKLY;INTERVAL=3;BYDAY=TU;UNTIL=20270105")]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;WKST=SU;BYDAY=SU", null)]
    [InlineData("FREQ=WEEKLY;COUNT=3", null)]
    [InlineData("FREQ=MONTHLY;BYDAY=1MO", null)]
    [InlineData("FREQ=HOURLY", null)]
    [InlineData("FREQ=WEEKLY;UNTIL=20270105T080000Z", null)]
    [InlineData("nonsense", null)]
    public void A_rule_is_said_in_words_when_there_are_words_for_it(string rule, string? plain) =>
        Assert.Equal(plain, CalendarRepeats.Plain(rule, At("2026-12-07T16:30"))?.Text);
}
