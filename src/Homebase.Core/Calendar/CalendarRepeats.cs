using System.Globalization;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;
using Homebase.Core.Notes;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>
/// Works out when a repeating event is (docs/calendar.md, Keeping a copy). Its rules are worked out on the clock where
/// the event is and each time they give is then placed on the world's, so a weekly 9 o'clock stays at 9 o'clock either
/// side of a change of clocks, whatever zone the host is in.
/// </summary>
internal static class CalendarRepeats
{
    /// <summary>The most times one event is shown at in one range, for a rule that gives far more than anybody's does.</summary>
    public const int Most = 2000;

    /// <summary>The years an event can be in: dates outside them are mistakes, or ways of saying never.</summary>
    public const int FirstYear = 1600, LastYear = 9900;

    /// <summary>How long a rule is looked through for its next time before it's taken to have none, such as 31 February.</summary>
    private static readonly EvaluationOptions Limit = new() { MaxUnmatchedIncrementsLimit = 10_000 };

    /// <summary>
    /// Every time this is at that touches the range, its changed times as they are now, its cancelled ones left out.
    /// </summary>
    /// <param name="unsure">Told when a rule can't be followed, or can't be to its end, so there may be times that aren't given.</param>
    public static IEnumerable<Happening> Between(ReadSeries series, Instant from, Instant to, DateTimeZone viewer, Action? limitReached = null,
        Action? unsure = null)
    {
        if (series.Main is { } main)
        {
            if (!main.Repeats && series.Changed.Count == 0)
            {
                if (!main.Cancelled && At(main, main.Start, viewer, null) is var only && Touches(only, from, to)) yield return only;
                yield break;
            }
            if (!main.Cancelled)
            {
                var changed = new Times(series.Changed.Select(change => change.Original).OfType<EventTime>(), viewer);
                foreach (var happening in Unchanged(main, from, to, viewer, limitReached, unsure))
                    if (!changed.Has(happening.Start)) yield return happening;
            }
        }
        foreach (var change in series.Changed)
        {
            if (change.Cancelled) continue;
            var happening = At(change, change.Start, viewer, change.Original);
            if (Touches(happening, from, to)) yield return happening;
        }
    }

    /// <summary>One time of it by when its rules put it, or null when it isn't at that time, or no longer is.</summary>
    public static Happening? Find(ReadSeries series, EventTime original, DateTimeZone viewer)
    {
        var named = new Times([original], viewer);
        foreach (var change in series.Changed)
            if (change.Original is { } was && named.Has(was))
                return change.Cancelled ? null : At(change, change.Start, viewer, change.Original);
        if (series.Main is not { Cancelled: false } main) return null;
        var at = original.ToInstant(viewer);
        return Unchanged(main, at, at + NodaTime.Duration.FromMilliseconds(1), viewer).FirstOrDefault(happening => named.Has(happening.Start));
    }

    /// <summary>
    /// The first moment any of it could be at and the last, in milliseconds since 1970 as if every clock were UTC's, for
    /// finding what might touch a range; no last one for an event that goes on. Null when none of it is ever at all.
    /// </summary>
    public static (long First, long? Last)? Span(ReadSeries series)
    {
        long? first = null, last = null;
        var goesOn = false;
        foreach (var part in series.All.Where(part => !part.Cancelled))
        {
            var happening = At(part, part.Start, DateTimeZone.Utc, null);
            Widen(happening.From, happening.To);
            foreach (var also in part.Also)
            {
                var other = At(part, also, DateTimeZone.Utc, null);
                Widen(other.From, other.To);
            }
            foreach (var rule in part.Rules)
            {
                // What ends by a date is known to. What ends by a count isn't worked out here; looking further costs little.
                if (Rule(rule, part.Start) is not { Until: { } until }) goesOn |= Rule(rule, part.Start) is not null;
                else
                {
                    var end = EventTime.Utc(until.Value) with { Zone = part.Start.Zone };
                    var ends = At(part, end, DateTimeZone.Utc, null);
                    Widen(ends.From, ends.To + NodaTime.Duration.FromDays(1));
                }
            }
        }
        return first is null ? null : (first.Value, goesOn ? null : last);

        void Widen(Instant start, Instant end)
        {
            first = Math.Min(first ?? long.MaxValue, start.ToUnixTimeMilliseconds());
            last = Math.Max(last ?? long.MinValue, end.ToUnixTimeMilliseconds());
        }
    }

    /// <summary>
    /// A rule as Uncloud's own say how often something is, which have words to be shown in, or null for one that's more than
    /// they can say. What a rule leaves to the event's first day, such as which day of the week it's on, is said of it.
    /// </summary>
    public static RepeatRule? Plain(string rule, EventTime start)
    {
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in rule.Split(';', StringSplitOptions.RemoveEmptyEntries))
            if (part.Split('=', 2) is not [var name, var value] || !parts.TryAdd(name, value)) return null;
        var unit = parts.GetValueOrDefault("FREQ")?.ToUpperInvariant();
        // Which day weeks start on says nothing unless some of them are skipped.
        if (parts.Remove("WKST", out var weeks) && weeks != "MO" && parts.GetValueOrDefault("INTERVAL") is not (null or "1")) return null;
        if (parts.GetValueOrDefault("INTERVAL") == "1") parts.Remove("INTERVAL");
        var bare = !parts.Keys.Any(name => name.StartsWith("BY", StringComparison.OrdinalIgnoreCase));
        if (bare && unit == "WEEKLY") parts["BYDAY"] = start.At.DayOfWeek.ToString()[..2].ToUpperInvariant();
        if (bare && unit is "MONTHLY" or "YEARLY") parts["BYMONTHDAY"] = start.At.Day.ToString(CultureInfo.InvariantCulture);
        if (bare && unit == "YEARLY") parts["BYMONTH"] = start.At.Month.ToString(CultureInfo.InvariantCulture);
        string[] order = ["FREQ", "INTERVAL", "BYDAY", "BYMONTH", "BYMONTHDAY", "UNTIL"];
        return parts.Keys.All(name => order.Contains(name, StringComparer.OrdinalIgnoreCase))
            ? RepeatRule.Of(string.Join(';', order.Where(parts.ContainsKey).Select(name => $"{name}={parts[name].ToUpperInvariant()}")))
            : null;
    }

    /// <summary>Whether a rule says when it ends, by a day or by how many times it gives.</summary>
    public static bool Ends(string rule) => Parts(rule).Any(part => IsEnd(part) && part[(part.IndexOf('=') + 1)..].Length > 0);

    /// <summary>A rule that gives no time at or after a split, without moving an earlier end.</summary>
    public static string NoLaterThan(string rule, EventTime start, EventTime first)
    {
        // Subtract on the timeline for a zoned event, so a skipped clock hour doesn't move the cutoff forward.
        var last = first.Zone is null || first.Day
            ? first with { At = first.At.AddTicks(-1) }
            : EventTime.From(first.ToInstant(DateTimeZone.Utc) - NodaTime.Duration.FromTicks(1), first.Zone, DateTimeZone.Utc);
        if (Rule(rule, start) is { } read)
        {
            if (read.Until is { } until && until.Value <= last.At) return rule;
            if (read.Count is > 0)
            {
                // When the rule already gives all its times before the split, keep its count.
                var prior = Given(rule, start, start.At, last.At, out _);
                if (prior.Count == read.Count) return rule;
            }
        }
        if (IsSeveralADay(rule, start)) return EndingAt(rule, last);
        // By the day, so its times can still go anywhere in theirs: the split's own is out, unless what it's split at is later in it.
        var day = DateOnly.FromDateTime(first.At);
        return EndingOn(rule, first.Day || first.At.TimeOfDay <= start.At.TimeOfDay ? day.AddDays(-1) : day);
    }

    /// <summary>Whether a rule can give more than one time in a day.</summary>
    private static bool IsSeveralADay(string rule, EventTime start) => !start.Day && Rule(rule, start) is { } read
        && (read.Frequency == FrequencyType.Hourly || read.ByHour.Count > 1 || read.ByMinute.Count > 1 || read.BySecond.Count > 1);

    /// <summary>A rule that ends on a day, wherever it ended before.</summary>
    private static string EndingOn(string rule, DateOnly last) => EndingBy(rule, last.ToString("yyyyMMdd", CultureInfo.InvariantCulture));

    /// <summary>A rule that ends at a moment, said as it is in UTC, or on the clock for one that's the same on everybody's.</summary>
    private static string EndingAt(string rule, EventTime last) => EndingBy(rule, last.Zone is null
        ? last.At.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture)
        : last.ToInstant(DateTimeZone.Utc).ToDateTimeUtc().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));

    private static string EndingBy(string rule, string until) => string.Join(';', Parts(rule).Where(part => !IsEnd(part)).Append($"UNTIL={until}"));

    /// <summary>
    /// A rule that gives the same times, and ends on a day: that of its last, for one that ended after so many times or at a
    /// moment. One that gives several a day ends at the last of them instead, since the rest of that day's would come back;
    /// and one that gives too many to count is as it was.
    /// </summary>
    public static string ToADay(string rule, EventTime start)
    {
        if (!Ends(rule) || Rule(rule, start) is not { } read) return rule;
        var several = IsSeveralADay(rule, start);
        if (read.Until is { } until)
        {
            if (several) return rule;
            var last = DateOnly.FromDateTime(until.Value);
            // Before the time of day it's at, that day has none.
            return EndingOn(rule, !start.Day && until.HasTime && until.Value.TimeOfDay < start.At.TimeOfDay ? last.AddDays(-1) : last);
        }
        var times = Given(rule, start, start.At, new DateTime(LastYear, 1, 1), out var more);
        if (more || times.Count == 0) return rule;
        return several ? EndingAt(rule, start with { At = times[^1], OffsetSeconds = null }) : EndingOn(rule, DateOnly.FromDateTime(times[^1]));
    }

    private static string[] Parts(string rule) => rule.Split(';', StringSplitOptions.RemoveEmptyEntries);

    private static bool IsEnd(string part) =>
        part.StartsWith("UNTIL=", StringComparison.OrdinalIgnoreCase) || part.StartsWith("COUNT=", StringComparison.OrdinalIgnoreCase);

    private static bool Touches(Happening happening, Instant from, Instant to) =>
        happening.From < to && (happening.To > from || (happening.To == happening.From && happening.From >= from));

    /// <summary>The event as it would be starting at <paramref name="start"/>, as long as it is.</summary>
    private static Happening At(ReadEvent read, EventTime start, DateTimeZone viewer, EventTime? original)
    {
        EventTime end;
        if (start.Day) end = start with { At = start.At.AddDays(Days(read)) };
        else
        {
            var long_ = read.End.ToInstant(viewer) - read.Start.ToInstant(viewer);
            if (long_ < NodaTime.Duration.Zero) long_ = NodaTime.Duration.Zero;
            end = EventTime.From(start.ToInstant(viewer) + long_, read.End.Zone ?? start.Zone, viewer);
        }
        return new Happening(read, start, end, start.ToInstant(viewer), end.ToInstant(viewer), original);
    }

    private static int Days(ReadEvent read) => Math.Max(1, (read.End.At.Date - read.Start.At.Date).Days);

    /// <summary>The times the event's own rules give, less those it isn't at. Its first is one, whether or not its rules say so.</summary>
    private static IEnumerable<Happening> Unchanged(ReadEvent main, Instant from, Instant to, DateTimeZone viewer, Action? limitReached = null,
        Action? unsure = null)
    {
        var except = new Times(main.Except, viewer);
        // On the event's own clock, with a day either side for where that is and how long it lasts.
        var zone = main.Start.Day ? viewer : CalendarZones.Find(main.Start.Zone) ?? (main.Start.Zone is null ? viewer : DateTimeZone.Utc);
        var lasts = At(main, main.Start, viewer, null) is var first ? first.To - first.From : NodaTime.Duration.Zero;
        var early = Clock(from - lasts, zone, -1);
        var late = Clock(to, zone, 1);

        var starts = new SortedSet<DateTime> { main.Start.At };
        foreach (var rule in main.Rules)
        {
            var times = Given(rule, main.Start, early, late, out var truncated, unsure);
            foreach (var at in times) starts.Add(at);
            if (truncated)
            {
                limitReached?.Invoke();
                unsure?.Invoke();
            }
        }

        // Two rules, or a rule and a time added by hand, can give the same one.
        var given = new HashSet<Instant>();
        foreach (var start in starts.Select(at => at == main.Start.At ? main.Start : main.Start with { At = at, OffsetSeconds = null }).Concat(main.Also))
        {
            if (except.Has(start)) continue;
            var happening = At(main, start, viewer, start);
            if (Touches(happening, from, to) && given.Add(happening.From)) yield return happening;
        }
    }

    private static DateTime Clock(Instant instant, DateTimeZone zone, int days)
    {
        // Kept well inside what a date can be, for a range or an event at the edge of it.
        var floor = Instant.FromUtc(1, 1, 3, 0, 0);
        var ceiling = Instant.FromUtc(9999, 12, 28, 0, 0);
        return Instant.Min(Instant.Max(instant, floor), ceiling).InZone(zone).ToDateTimeUnspecified().AddDays(days);
    }

    /// <summary>The times on the clock a rule gives from <paramref name="early"/> to <paramref name="late"/>, in order.</summary>
    private static IReadOnlyList<DateTime> Given(string text, EventTime start, DateTime early, DateTime late, out bool truncated, Action? unsure = null)
    {
        truncated = false;
        var times = new List<DateTime>();
        if (Rule(text, start) is not { } rule)
        {
            unsure?.Invoke();
            return times;
        }
        try
        {
            var repeating = new CalendarEvent { Start = Plain(start.At, start.Day), RecurrenceRule = rule };
            foreach (var given in repeating.GetOccurrences(Plain(early, start.Day), Limit))
            {
                var at = given.Period.StartTime.Value;
                if (at > late) break;
                if (times.Count == Most)
                {
                    truncated = true;
                    break;
                }
                times.Add(DateTime.SpecifyKind(at, DateTimeKind.Unspecified));
            }
        }
        // It has no more however long it's looked for, or only past the last date there is: those it gave are its times.
        catch (Exception error) when (error is EvaluationException or ArgumentException or InvalidOperationException or OverflowException) { unsure?.Invoke(); }
        return times;
    }

    /// <summary>
    /// A rule as it's worked out here: its last time on the event's own clock, as the rest of it is. Null for one that
    /// can't be read, or that gives a time every minute or more, which no calendar's event is and which would keep the
    /// host busy for minutes.
    /// </summary>
    private static RecurrenceRule? Rule(string text, EventTime start)
    {
        RecurrenceRule rule;
        try { rule = new RecurrencePattern(text); }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidOperationException or OverflowException) { return null; }
        if (rule.Frequency is FrequencyType.Secondly or FrequencyType.Minutely) return null;
        if (Math.Max(1, rule.ByHour.Count) * Math.Max(1, rule.ByMinute.Count) * Math.Max(1, rule.BySecond.Count) > 96) return null;
        // Some calendars write "for ever" as the last day there is.
        if (rule.Until is { Year: > LastYear }) rule.Until = null;
        if (rule.Until is { } until)
        {
            DateTime last;
            if (start.Day) last = until.Value.Date;
            // A day, for an event at a time: that day's is the last, whatever time it's at.
            else if (!until.HasTime) last = until.Value.Date.AddDays(1).AddSeconds(-1);
            else if (until.IsUtc && start.Zone is not null)
                last = EventTime.From(EventTime.Utc(until.Value).ToInstant(DateTimeZone.Utc), start.Zone, DateTimeZone.Utc).At;
            else last = until.Value;
            rule.Until = Plain(last, start.Day);
        }
        return rule;
    }

    /// <summary>
    /// A time on the event's clock as Ical.Net is given it: as UTC, whose clocks never change, so nothing it works out
    /// depends on a time zone, the host's included.
    /// </summary>
    private static CalDateTime Plain(DateTime at, bool day) => day
        ? new CalDateTime(DateOnly.FromDateTime(at))
        : new CalDateTime(DateTime.SpecifyKind(at, DateTimeKind.Utc), CalDateTime.UtcTzId, true);

    /// <summary>Times to find another among: the same moment, or for a day among times, any that day.</summary>
    private sealed class Times
    {
        private readonly HashSet<Instant> _moments = [];
        private readonly HashSet<DateTime> _days = [];
        private readonly DateTimeZone _viewer;

        public Times(IEnumerable<EventTime> times, DateTimeZone viewer)
        {
            _viewer = viewer;
            foreach (var time in times)
            {
                if (time.Day) _days.Add(time.At.Date);
                else _moments.Add(time.ToInstant(viewer));
            }
        }

        public bool Has(EventTime time) =>
            _days.Contains(time.At.Date) || (!time.Day && _moments.Contains(time.ToInstant(_viewer)));
    }
}
