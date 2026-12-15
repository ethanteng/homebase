using Homebase.Core.Calendar;
using NodaTime;
using NodaTime.Text;

namespace Homebase.Tests.Calendar;

/// <summary>When something can be booked, worked out from its hours and what's in the way.</summary>
public sealed class BookingTimesTests
{
    private static readonly DateTimeZone Pacific = DateTimeZoneProviders.Tzdb["America/Los_Angeles"];
    // Monday, at four in the morning there.
    private static readonly Instant Now = Instant.FromUtc(2027, 3, 1, 12, 0);

    private static MeetingSettings Type(int minutes = 60, params (string Day, string From, string To)[] hours) => new()
    {
        Name = "Call", Minutes = minutes, Zone = "America/Los_Angeles", Notice = 0,
        Hours = [.. (hours.Length == 0 ? [("monday", "09:00", "12:00")] : hours).Select(span => new MeetingHours(span.Item1, span.Item2, span.Item3))],
    };

    private static Instant At(string there) => Pacific.AtLeniently(LocalDateTimePattern.CreateWithInvariantCulture("uuuu-MM-dd HH:mm").Parse(there).Value).ToInstant();

    private static Taken Between(string from, string to) => new(At(from), At(to));

    /// <summary>The free times on a day there, as the clock on the wall has them.</summary>
    private static string Free(MeetingSettings type, string day = "2027-03-01", Taken[]? busy = null, Taken[]? kept = null, string[]? booked = null, Instant? now = null)
    {
        var from = At(day + " 00:00");
        return string.Join(' ', BookingTimes.Free(type, new InTheWay(busy ?? [], kept ?? [], [.. (booked ?? []).Select(At)]), now ?? Now, from, from + Duration.FromHours(25))
            .Where(start => start.InZone(Pacific).Date == from.InZone(Pacific).Date)
            .Select(start => LocalTimePattern.CreateWithInvariantCulture("HH:mm").Format(start.InZone(Pacific).TimeOfDay)));
    }

    [Fact]
    public void Its_hours_are_marked_off_by_how_long_it_is_or_how_often_it_starts()
    {
        Assert.Equal("09:00 10:00 11:00", Free(Type()));
        Assert.Equal("09:00 09:30 10:00 10:30 11:00", Free(Type() with { Every = 30 }));
        Assert.Equal("09:00 09:45 10:30 11:15", Free(Type(45)));
        Assert.Equal("", Free(Type(), "2027-03-02"));
        Assert.Equal("09:00 13:00 14:00", Free(Type(60, ("monday", "13:00", "15:00"), ("monday", "09:00", "10:30"))));
        // To midnight, and not past the end of what was asked for.
        Assert.Equal("22:30 23:00 23:30", Free(Type(30, ("monday", "22:30", "24:00"))));
    }

    [Fact]
    public void Nothing_too_soon_or_too_far_off()
    {
        var early = At("2027-03-01 09:10");
        Assert.Equal("10:00 11:00", Free(Type(), now: early));
        Assert.Equal("11:00", Free(Type() with { Notice = 60 }, now: early));
        Assert.Equal("10:00 11:00", Free(Type() with { Notice = 50 }, now: early));
        // Seven days ahead is all of next Monday, whatever time it is now; six isn't any of it.
        Assert.Equal("09:00 10:00 11:00", Free(Type() with { Ahead = 7 }, "2027-03-08", now: early));
        Assert.Equal("", Free(Type() with { Ahead = 6 }, "2027-03-08", now: early));
    }

    [Fact]
    public void Nothing_that_would_touch_something_busy_or_the_time_kept_free_around_it()
    {
        Assert.Equal("09:00 11:00", Free(Type(), busy: [Between("2027-03-01 10:15", "2027-03-01 10:30")]));
        // Straight after one ends, and up to when one starts.
        Assert.Equal("10:00", Free(Type(), busy: [Between("2027-03-01 08:00", "2027-03-01 10:00"), Between("2027-03-01 11:00", "2027-03-01 12:00")]));
        Assert.Equal("11:00", Free(Type() with { Before = 15 }, busy: [Between("2027-03-01 08:00", "2027-03-01 10:00")]));
        Assert.Equal("09:00", Free(Type() with { After = 15 }, busy: [Between("2027-03-01 11:00", "2027-03-01 12:00")]));
        // Another booking's own time kept free may be shared with this one's, but not met in.
        Taken[] other = [Between("2027-03-01 10:00", "2027-03-01 10:30")], kept = [Between("2027-03-01 09:30", "2027-03-01 11:00")];
        Assert.Equal("11:00", Free(Type() with { Before = 30 }, busy: other, kept: kept));
        Assert.Equal("09:00 11:30", Free(Type(30) with { Every = 30 }, busy: other, kept: [Between("2027-03-01 09:30", "2027-03-01 11:30")]));
    }

    [Fact]
    public void A_day_with_as_many_as_it_allows_has_no_more_and_others_do()
    {
        var two = Type() with { Most = 2 };
        Assert.Equal("09:00 10:00 11:00", Free(two, booked: ["2027-03-01 09:00"]));
        Assert.Equal("", Free(two, booked: ["2027-03-01 09:00", "2027-03-01 16:00"]));
        Assert.Equal("09:00 10:00 11:00", Free(two, "2027-03-08", booked: ["2027-03-01 09:00", "2027-03-01 16:00"]));
    }

    [Fact]
    public void A_different_day_has_its_own_hours_or_none()
    {
        var type = Type() with { Days = [new MeetingDay("2027-03-08", []), new MeetingDay("2027-03-09", [new MeetingSpan("15:00", "17:00")])] };
        Assert.Equal("", Free(type, "2027-03-08"));
        Assert.Equal("15:00 16:00", Free(type, "2027-03-09"));
        Assert.Equal("09:00 10:00 11:00", Free(type, "2027-03-15"));
    }

    [Fact]
    public void The_clocks_changing_skips_no_meeting_and_doubles_none()
    {
        // Two until three isn't there on 14 March 2027, and one until two is there twice on 7 November.
        var night = Type(30, ("sunday", "01:00", "04:00"));
        Assert.Equal("01:00 01:30 03:00 03:30", Free(night, "2027-03-14"));
        Assert.Equal("01:00 01:30 02:00 02:30 03:00 03:30", Free(night with { Ahead = 365 }, "2027-11-07"));
        // Nine in the morning is nine in the morning, either side of it.
        var weekly = Type();
        Assert.Equal(At("2027-03-08 09:00") + Duration.FromHours(7 * 24 - 1),
            BookingTimes.Free(weekly, new InTheWay([], [], []), Now, At("2027-03-15 00:00"), At("2027-03-16 00:00"))[0]);
    }
}
