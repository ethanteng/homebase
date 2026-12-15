using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>Some time that's taken.</summary>
internal readonly record struct Taken(Instant From, Instant To)
{
    public bool Touches(Instant from, Instant to) => From < to && To > from;
}

/// <summary>What stands in the way of a meeting type's times.</summary>
/// <param name="Busy">What its buffers have to be clear of, as well as itself: everything else in the calendars that count.</param>
/// <param name="Kept">What only the meeting itself has to be clear of: other bookings with the time kept free around them.</param>
/// <param name="Booked">When each booking of this type starts, for how many a day it allows.</param>
internal sealed record InTheWay(IReadOnlyList<Taken> Busy, IReadOnlyList<Taken> Kept, IReadOnlyList<Instant> Booked);

/// <summary>
/// When something can be booked (docs/calendar.md, Free times): its hours, day by day in its own time zone, less
/// what's too soon or too far off, what would touch anything busy, and days that have as many as it allows.
/// </summary>
internal static class BookingTimes
{
    /// <summary>The free start times from one moment to another, in order.</summary>
    public static IReadOnlyList<Instant> Free(MeetingSettings type, InTheWay way, Instant now, Instant from, Instant to)
    {
        var zone = CalendarZones.Find(type.Zone) ?? DateTimeZone.Utc;
        var earliest = Instant.Max(from, now + Duration.FromMinutes(type.Notice));
        // So many days ahead, the whole of the last one included.
        var last = now.InZone(zone).Date.PlusDays(type.Ahead);
        var length = Duration.FromMinutes(type.Minutes);
        var (before, after) = (Duration.FromMinutes(type.Before), Duration.FromMinutes(type.After));
        var full = way.Booked.GroupBy(start => start.InZone(zone).Date).Where(day => day.Count() >= type.Most).Select(day => day.Key).ToHashSet();
        var busy = way.Busy.OrderBy(taken => taken.From).ToArray();

        var free = new SortedSet<Instant>();
        for (var day = earliest.InZone(zone).Date; day <= last && zone.AtStartOfDay(day).ToInstant() < to; day = day.PlusDays(1))
        {
            if (full.Contains(day)) continue;
            foreach (var (opens, closes) in type.HoursOn(day.ToDateOnly()))
            {
                var end = At(day, closes);
                for (var minute = opens; minute + type.Minutes <= closes || Fits(day, minute); minute += type.Every ?? type.Minutes)
                {
                    // A time the clocks skip that night isn't one to meet at.
                    if (zone.MapLocal(Clock(day, minute)) is not { Count: > 0 } there) continue;
                    var start = there.First().ToInstant();
                    if (start < earliest || start >= to || start + length > end) continue;
                    if (busy.Any(taken => taken.Touches(start - before, start + length + after))) continue;
                    if (way.Kept.Any(taken => taken.Touches(start, start + length))) continue;
                    free.Add(start);
                }

                // On a night the clocks go back there's an hour more than the clock on the wall says.
                bool Fits(LocalDate on, int minute) => minute < closes && At(on, minute) + length <= end;
            }
        }
        return [.. free];

        Instant At(LocalDate day, int minute) => zone.AtLeniently(Clock(day, minute)).ToInstant();
        static LocalDateTime Clock(LocalDate day, int minute) => day.AtMidnight().PlusMinutes(minute);
    }
}
