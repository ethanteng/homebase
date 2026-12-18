using System.Globalization;
using Homebase.Core.Notes;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>Which times of a repeating event something is done to.</summary>
internal enum Which
{
    One,
    /// <summary>The one it's asked of and every one after it.</summary>
    Later,
    All,
}

/// <summary>What's changing in an event of the person's own calendar. What's null stays as it is.</summary>
/// <param name="Title">Empty for none, as the location and notes are.</param>
/// <param name="Start">When the one being looked at is to start, with <paramref name="End"/> beside it.</param>
/// <param name="Reminders">As the one being looked at has them, which for an all-day event aren't what they are for another.</param>
/// <param name="Now">When it's being changed, in seconds since 1970.</param>
/// <param name="Guests">Who's invited now, but for the person: those already invited keep what they've answered.</param>
/// <param name="Organizer">The person, as their guests know them: who sends the invitations, and from which address.</param>
/// <param name="Repeats">Whether how it repeats is changing: to <paramref name="Repeat"/>, which is null for not at all.</param>
internal sealed record EventEdit(string? Title = null, string? Location = null, string? Notes = null, bool? Busy = null,
    EventTime? Start = null, EventTime? End = null, bool Repeats = false, RepeatRule? Repeat = null, IReadOnlyList<int>? Reminders = null, long Now = 0,
    IReadOnlyList<CalendarGuest>? Guests = null, CalendarGuest? Organizer = null);

/// <summary>
/// Changing events of the person's own calendar, repeating ones among them (docs/calendar.md, Uncloud's own calendar).
/// It's worked out here on what was read of one, and what comes of it is written whole.
/// </summary>
internal static class OwnSeries
{
    /// <summary>Changes one time of it, or every one, going by the time the person was looking at.</summary>
    /// <returns>The event as it is now; and, when only some of it changed, the rest of it as it was, if there's any left.</returns>
    public static (ReadSeries Now, ReadSeries? Before) Change(ReadSeries series, Happening seen, Which which, EventEdit edit)
    {
        // One that repeats stays on its own clock, wherever it's changed from: its rule is of the days there.
        if (seen.Original is not null && edit is { Start: { } start, End: { } end })
            edit = edit with { Start = On(start, series.Main!.Start), End = On(end, series.Main.Start) };
        if (seen.Original is not { } original || which == Which.All) return (All(series, seen, edit), null);
        if (which == Which.One) return (One(series, seen, original, edit), null);
        return (All(From(series, original), seen, edit), Before(series, original));
    }

    /// <summary>What's left of it without one time, or that and every later one. Null when there's nothing left, or it's all to go.</summary>
    public static ReadSeries? Without(ReadSeries series, Happening seen, Which which)
    {
        if (seen.Original is not { } original || which == Which.All) return null;
        if (which == Which.Later) return Before(series, original);
        var left = new ReadSeries(series.Main! with { Except = [.. series.Main.Except.Where(time => !Same(time, original)), original] },
            [.. series.Changed.Where(each => !Same(each.Original!, original))]);
        return Any(left) ? left : null;
    }

    private static ReadSeries One(ReadSeries series, Happening seen, EventTime original, EventEdit edit)
    {
        var one = Words(seen.Event, edit) with
        {
            Start = edit.Start ?? seen.Start, End = edit.End ?? seen.End, Original = original, Rules = [], Also = [], Except = [],
        };
        one = one with { Saved = Since(one, seen.Event, seen.Start, edit) };
        var changed = series with { Changed = [.. series.Changed.Where(each => !Same(each.Original!, original)), one] };
        // Who's invited is who's invited to every time of it, however it's changed: invited to one, a guest would be sent all of it.
        return edit.Guests is null && edit.Organizer is null ? changed
            : new ReadSeries(changed.Main is null ? null : changed.Main with { Guests = Invited(changed.Main.Guests, edit) },
                [.. changed.Changed.Select(each => each with { Guests = Invited(each.Guests, edit) })]);
    }

    private static ReadSeries All(ReadSeries series, Happening seen, EventEdit edit)
    {
        var main = series.Main!;
        // Once, or no longer more than that: it's when the person was looking at it, or when they've said.
        if (seen.Original is not { } original || edit is { Repeats: true, Repeat: null })
        {
            var once = Words(seen.Event, edit) with
            {
                Start = edit.Start ?? seen.Start, End = edit.End ?? seen.End, Original = null, Rules = edit.Repeat is { } often ? [often.Text] : [], Also = [], Except = [],
            };
            return new ReadSeries(once with { Saved = edit.Repeats ? edit.Now : Since(once, seen.Event, seen.Start, edit) }, []);
        }

        var rule = main.Rules is [var only] ? CalendarRepeats.Plain(only, main.Start) : null;
        var moving = new Moving(rule, main, On(seen.Start, main.Start), edit.Start, edit.End);
        var after = edit.Repeats ? edit.Repeat : moving.Rule;
        // Times changed or left out are of the days it was on: on others, they're nothing to it.
        var same = after is null || moving.Rule?.Pattern == after.Pattern;
        var start = same ? moving.Begins() : moving.Begins(after!);
        // What was said of one that's all day is something else of the rest when they aren't, and the other way round.
        var looking = (edit.Start ?? seen.Start).Day;
        var had = Reminding.For(start.Day, main.Start.Day, main.Reminders);
        var now = Words(main, edit with { Reminders = edit.Reminders is { } asked ? Reminding.Toward(start.Day, looking, asked, had) : null }) with { Start = start, End = same && edit.Start is null ? main.End : moving.End(start), Rules = after is null ? main.Rules : [after.Text] };
        // Changing only when the same pattern ends leaves existing reminders as they were.
        now = now with { Saved = same ? Since(now, main, main.Start, edit) : edit.Now };
        if (!same) return new ReadSeries(now with { Also = [], Except = [] }, []);

        bool Is(EventTime time) => after?.Until is not { } last || Date(time) <= last;
        var changed = new List<ReadEvent>();
        foreach (var each in series.Changed)
        {
            if (moving.Start(each.Original!) is not { } put || !Is(put)) continue;
            // What was changed of one stays changed, and what wasn't goes with the rest. The one they were looking at is as they've said.
            var looked = Same(original, each.Original!);
            var asItWas = each.Start.Day == each.Original!.Day && Same(each.Start, each.Original) && Lasts(each) == Lasts(main);
            var one = each with
            {
                Original = put,
                Title = each.Title == main.Title || (looked && edit.Title is not null) ? now.Title : each.Title,
                Location = each.Location == main.Location || (looked && edit.Location is not null) ? now.Location : each.Location,
                Notes = each.Notes == main.Notes || (looked && edit.Notes is not null) ? now.Notes : each.Notes,
                Busy = each.Busy == main.Busy || (looked && edit.Busy is not null) ? now.Busy : each.Busy,
                // Who's invited is who's invited to every time of it.
                Guests = Invited(each.Guests, edit),
            };
            if (edit.Start is not null && looked) one = one with { Start = edit.Start, End = edit.End! };
            else if (edit.Start is not null && asItWas) one = one with { Start = put, End = moving.End(put) };
            one = one with
            {
                Reminders = looked && edit.Reminders is { } said ? Reminding.For(one.Start.Day, looking, said)
                    : each.Reminders.SequenceEqual(Reminding.For(each.Start.Day, main.Start.Day, main.Reminders)) ? Reminding.For(one.Start.Day, start.Day, now.Reminders)
                    : Reminding.For(one.Start.Day, each.Start.Day, each.Reminders),
            };
            changed.Add(one with { Saved = Since(one, each, each.Start, edit) });
        }
        // Sent to a day the rest don't follow it to, such as a weekday's to a Saturday, it's there on its own.
        if (edit.Start is { } wanted && !series.Changed.Any(each => Same(original, each.Original!)) && moving.Start(original) is { } its && !Same(its, wanted))
            changed.Add(now with { Saved = edit.Now, Original = its, Start = wanted, End = edit.End!, Rules = [], Also = [], Except = [] });
        return new ReadSeries(now with
        {
            Also = [.. main.Also.Select(moving.Start).OfType<EventTime>()],
            Except = [.. main.Except.Select(moving.Start).OfType<EventTime>().Where(Is)],
        }, changed);
    }

    /// <summary>It, up to but excluding this time of it. Null when there's nothing before it.</summary>
    private static ReadSeries? Before(ReadSeries series, EventTime original)
    {
        var main = series.Main!;
        if (!Earlier(main.Start, original)) return null;
        var first = On(original, main.Start);
        var last = Date(first);
        if (first.Day || first.At.TimeOfDay <= main.Start.At.TimeOfDay) last = last.AddDays(-1);
        var before = new ReadSeries(main with
        {
            Rules = [.. main.Rules.Select(rule => CalendarRepeats.Plain(rule, main.Start) is { } plain
                ? plain.EndingOn(plain.Until < last ? plain.Until : last).Text
                : CalendarRepeats.NoLaterThan(rule, main.Start, first))],
            Also = [.. main.Also.Where(time => Earlier(time, original))],
            Except = [.. main.Except.Where(time => Earlier(time, original))],
        }, [.. series.Changed.Where(each => Earlier(each.Original!, original))]);
        return Any(before) ? before : null;
    }

    /// <summary>It, from this time of it on, as an event of its own.</summary>
    private static ReadSeries From(ReadSeries series, EventTime original)
    {
        var main = series.Main!;
        var first = On(original, main.Start);
        return new ReadSeries(main with
        {
            Start = first,
            End = first with { At = first.At + (main.End.At - main.Start.At), OffsetSeconds = null, Zone = main.End.Zone },
            Also = [.. main.Also.Where(time => !Earlier(time, original))],
            Except = [.. main.Except.Where(time => !Earlier(time, original))],
        }, [.. series.Changed.Where(each => !Earlier(each.Original!, original))]);
    }

    /// <summary>Whether there's any time it's still at.</summary>
    public static bool Any(ReadSeries series) => CalendarRepeats.Span(series) is { } span
        && (span.Last is not { } last || CalendarRepeats.Between(series, Instant.FromUnixTimeMilliseconds(span.First),
            Instant.FromUnixTimeMilliseconds(last) + Duration.FromDays(1), DateTimeZone.Utc).Any());

    private static ReadEvent Words(ReadEvent read, EventEdit edit) => read with
    {
        Title = Said(edit.Title, read.Title),
        Location = Said(edit.Location, read.Location),
        Notes = Said(edit.Notes, read.Notes),
        Busy = edit.Busy ?? read.Busy,
        Reminders = edit.Reminders ?? Reminding.For((edit.Start ?? read.Start).Day, read.Start.Day, read.Reminders),
        Guests = Invited(read.Guests, edit),
    };

    /// <summary>
    /// Who's invited: as said, each who was already keeping what they answered, with the person first as organizer; or as
    /// it was, sent from wherever's said now. With nobody else invited, there's no organizer either.
    /// </summary>
    internal static IReadOnlyList<CalendarGuest> Invited(IReadOnlyList<CalendarGuest> had, EventEdit edit)
    {
        if (edit.Guests is null && edit.Organizer is null) return had;
        var organizer = edit.Organizer ?? had.FirstOrDefault(guest => guest.Organizer);
        List<CalendarGuest> others = edit.Guests is { } said
            ? [.. said.Select(guest => had.FirstOrDefault(was => !was.Organizer && was.Is(guest)) is { } was ? was with { Name = guest.Name ?? was.Name } : guest)]
            : [.. had.Where(guest => !guest.Organizer)];
        return others.Count == 0 || organizer is null ? [] : [organizer, .. others];
    }

    /// <summary>
    /// Since when it reminds as it does: now, when when it is or what reminds of it has changed, and otherwise as it was. A
    /// new name or place, or something about another time of it, doesn't make a reminder that hasn't been seen go.
    /// </summary>
    private static long Since(ReadEvent now, ReadEvent was, EventTime start, EventEdit edit) =>
        now.Start.Day == start.Day && Same(now.Start, start) && now.Reminders.SequenceEqual(was.Reminders) ? was.Saved : edit.Now;

    private static string? Said(string? now, string? before) => now is null ? before : now.Length == 0 ? null : now;

    private static TimeSpan Lasts(ReadEvent read) => read.End.At - read.Start.At;

    private static bool Same(EventTime one, EventTime other) => one.Day || other.Day
        ? one.At.Date == other.At.Date
        : one.ToInstant(DateTimeZone.Utc) == other.ToInstant(DateTimeZone.Utc);

    private static bool Earlier(EventTime one, EventTime than) => one.Day || than.Day
        ? one.At.Date < than.At.Date
        : one.ToInstant(DateTimeZone.Utc) < than.ToInstant(DateTimeZone.Utc);

    /// <summary>A time as the clock another is on says it.</summary>
    private static EventTime On(EventTime time, EventTime clock) =>
        time.Day || time.Zone == clock.Zone || clock.Zone is null ? time : EventTime.From(time.ToInstant(DateTimeZone.Utc), clock.Zone, DateTimeZone.Utc);

    private static DateOnly Date(EventTime time) => DateOnly.FromDateTime(time.At);

    /// <summary>
    /// Every time of an event going where one of them went, as far as its rule goes by the day that one was on: every
    /// Monday's to Tuesdays when it goes to a Tuesday, and every month's on the 30th to the 31sts when it goes to one.
    /// Otherwise they stay on their days, and only the time of day and how long it is go with it.
    /// </summary>
    /// <param name="from">When the one looked at was, on its own clock, as all of these are.</param>
    /// <param name="start">When it's to be, or null when that isn't changing.</param>
    private sealed class Moving
    {
        private readonly ReadEvent _main;
        private readonly EventTime? _start;
        private readonly TimeSpan _lasts;
        private readonly DateOnly _began;
        private readonly int _days, _months, _date;
        private readonly bool _along;

        public Moving(RepeatRule? rule, ReadEvent main, EventTime from, EventTime? start, EventTime? end)
        {
            (_main, _start, _began) = (main, start, Date(main.Start));
            _lasts = start is null ? Lasts(main) : end!.At - start.At;
            var (was, to) = (Date(from), Date(start ?? from));
            (_days, _months, _date) = (to.DayNumber - was.DayNumber, (to.Year - was.Year) * 12 + to.Month - was.Month, rule?.Dated == true ? to.Day : 0);
            _along = _days != 0 && rule?.GoesBy(was) == true;
            Rule = _along ? Kept(rule!, rule!.Follow(was, to)) : rule;
        }

        /// <summary>The rule, for where they go. It's on as many days as it was: none is past its last day by moving, and none is new before it.</summary>
        public RepeatRule? Rule { get; }

        private RepeatRule Kept(RepeatRule was, RepeatRule now)
        {
            if (was.Until is not { Year: < CalendarRepeats.LastYear } until) return now;
            if (was.Last(_began, until) is { } last && Put(last) is { } ends && ends > until) return now.EndingOn(ends);
            return was.First(_began, until.AddDays(1)) is { } next && Put(next) is { } begins && begins <= until ? now.EndingOn(begins.AddDays(-1)) : now;
        }

        /// <summary>Where a day of it goes, or null when there's no such day, as there's no 31st of every month.</summary>
        private DateOnly? Put(DateOnly day)
        {
            if (!_along) return day;
            if (_date == 0) return day.AddDays(_days);
            var month = Month(day);
            return _date <= DateTime.DaysInMonth(month.Year, month.Month) ? month.AddDays(_date - 1) : null;
        }

        private DateOnly Month(DateOnly day) => new DateOnly(day.Year, day.Month, 1).AddMonths(_months);

        private EventTime At(DateOnly day)
        {
            var time = _start ?? _main.Start;
            return time with { At = day.ToDateTime(TimeOnly.FromDateTime(time.At)), OffsetSeconds = null };
        }

        public EventTime? Start(EventTime time) => _start is null ? time : Put(Date(On(time, _main.Start))) is { } day ? At(day) : null;

        public EventTime End(EventTime start) => start with { At = start.At + _lasts, OffsetSeconds = null };

        /// <summary>When the first of them is.</summary>
        public EventTime Begins() => Start(_main.Start) ?? At(Rule!.First(Month(_began), Month(_began)) ?? _began);

        /// <summary>When the first is by another rule: the first day of that from where the first of them would have gone.</summary>
        public EventTime Begins(RepeatRule other)
        {
            var day = _began.AddDays(_days);
            return At(other.First(day, day) ?? day);
        }
    }
}
