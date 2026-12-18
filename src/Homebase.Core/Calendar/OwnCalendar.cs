using System.Globalization;
using Homebase.Core.Accounts;
using Homebase.Core.Notes;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>An event of the person's own calendar, as a page or an app sends one. What's left out stays as it is.</summary>
/// <param name="Id">A new one's own id, the same each time it's sent, so one sent twice is there once: 32 lower-case hex digits.</param>
/// <param name="Title">Empty for none, as the location and notes can be.</param>
/// <param name="AllDay">Whether <paramref name="Start"/> and <paramref name="End"/> are days. The three are said together.</param>
/// <param name="Start">2026-12-16T14:00, on the clock in <paramref name="Zone"/>, or the day, 2026-12-16.</param>
/// <param name="End">When it ends, or the day after its last, as events are read.</param>
/// <param name="Zone">Whose clock it is, by its IANA name. A repeating event stays at its time there when the clocks change.</param>
/// <param name="Repeat">FREQ=WEEKLY;BYDAY=WE, as a to-do's, or empty for not at all.</param>
/// <param name="Reminders">How many minutes before it starts to remind the person of it; none for not at all. Left out of a new one, it's what they usually have.</param>
/// <param name="Which">For one that repeats, what's changing: <c>one</c>, <c>later</c> for it and every one after it, or <c>all</c>.</param>
/// <param name="Version">The event as it was when it was opened: one that has been changed since isn't written over.</param>
public sealed record EventDraft(string? Id = null, string? Title = null, bool? AllDay = null, string? Start = null, string? End = null, string? Zone = null,
    string? Repeat = null, string? Location = null, string? Notes = null, bool? Busy = null, IReadOnlyList<int>? Reminders = null, string? Which = null, string? Version = null);

/// <summary>
/// The person's own calendar (docs/calendar.md, Uncloud's own calendar): its events are made, changed and deleted here,
/// and kept nowhere else. They're in the same database as the copies of their other calendars, so the schedule, free times
/// and bookings read them as they do any.
/// </summary>
public sealed class OwnCalendar(CalendarEngine engine, CalendarOptions options, BookingService bookings, CalendarPreferences preferences, StorageAllotment? allotment = null)
{
    private const int LongestTitle = 500, LongestLocation = 1000, LongestNotes = 20_000;

    /// <summary>Adds an event.</summary>
    /// <param name="zone">Where the person is, for the answer.</param>
    public async Task<CalendarEventWhole> AddAsync(string userId, EventDraft draft, string? zone, CancellationToken cancellationToken)
    {
        var edit = Read(draft);
        if (edit is not { Start: { } start, End: { } end }) throw Invalid("Say when it starts and ends.");
        if (draft.Id is not null && !CalendarAccount.IsId(draft.Id)) throw Invalid("Give it an id of 32 lower-case hex digits, or none.");
        var store = engine.StoreFor(userId);
        CheckRoom(store);
        var viewer = CalendarReader.Viewer(zone);
        using var turn = await bookings.TurnAsync(userId, cancellationToken);
        using var index = store.Open();
        var calendar = index.Own();
        var remote = draft.Id ?? Guid.NewGuid().ToString("N");
        var shown = index.Together(() =>
        {
            // Sent again because the answer was lost, it's there already, as it was made or as it has been changed since.
            if (index.Holds(calendar.Id, remote)) return Shown(userId, index, calendar, remote, null, viewer);
            var made = new ReadEvent
            {
                Title = edit.Title is { Length: > 0 } title ? title : null,
                Location = edit.Location is { Length: > 0 } location ? location : null,
                Notes = edit.Notes is { Length: > 0 } notes ? notes : null,
                Busy = edit.Busy ?? true,
                Start = start,
                End = end,
                Rules = edit.Repeat is { } repeat ? [repeat.Text] : [],
                Reminders = edit.Reminders ?? Reminding.For(start.Day, false, preferences.Reminders(userId)),
                Saved = edit.Now,
            };
            Keep(index, calendar, remote, new ReadSeries(made, []));
            return Shown(userId, index, calendar, remote, null, viewer);
        });
        engine.Changed(userId);
        return shown;
    }

    /// <summary>Changes an event, or of one that repeats, one time of it, or that and the rest.</summary>
    /// <param name="id">The event as the schedule has it, which for a repeating one says which time.</param>
    public async Task<CalendarEventWhole> ChangeAsync(string userId, string id, EventDraft draft, string? zone, CancellationToken cancellationToken)
    {
        var edit = Read(draft);
        var store = engine.StoreFor(userId);
        CheckRoom(store);
        var viewer = CalendarReader.Viewer(zone);
        using var turn = await bookings.TurnAsync(userId, cancellationToken);
        using var index = store.Open();
        var shown = index.Together(() =>
        {
            var (own, row, series, seen) = Opened(index, id, draft.Version, viewer);
            var which = Asked(seen, draft.Which);
            if (edit.Repeat?.Until is { } last && last < DateOnly.FromDateTime((edit.Start ?? seen.Start).At)) throw Invalid("It can’t stop repeating before it starts.");
            var (now, before) = OwnSeries.Change(series, seen, which, edit);
            if (!OwnSeries.Any(now)) throw Invalid("It can’t stop repeating before it starts.");
            if (before is null)
            {
                Keep(index, own, row.Remote, now);
                Renamed(index, row.Id, series, now);
                return Shown(userId, index, own, row.Remote, which == Which.One ? seen.Original : null, viewer);
            }
            // What was before it stays the event it was, and the rest is another.
            Keep(index, own, row.Remote, before);
            var rest = Guid.NewGuid().ToString("N");
            Keep(index, own, rest, now);
            // What's been seen of those times has been, whichever event they're part of.
            var other = index.Event(own.Id, rest)!.Id;
            index.RemindedToo(row.Id, other);
            Renamed(index, other, series, now);
            return Shown(userId, index, own, rest, null, viewer);
        });
        engine.Changed(userId);
        return shown;
    }

    /// <summary>Deletes an event, or of one that repeats, one time of it, or that and the rest.</summary>
    public void Remove(string userId, string id, string? which, string? version, string? zone)
    {
        using var index = engine.StoreFor(userId).Open();
        index.Together(() =>
        {
            var (own, row, series, seen) = Opened(index, id, version, CalendarReader.Viewer(zone));
            if (OwnSeries.Without(series, seen, Asked(seen, which)) is { } left) Keep(index, own, row.Remote, left);
            else index.Drop(own.Id, row.Remote);
        });
        engine.Changed(userId);
    }

    /// <summary>
    /// Whether an event is the person's own to change here: one of their own calendar, but for a meeting booked through a
    /// link of theirs, which its booker has been given a time for.
    /// </summary>
    internal static bool CanEdit(CalendarIndex index, StoredCalendar calendar, StoredEvent row) =>
        calendar.Account == CalendarAccount.OwnId && index.BookingOf(row.Remote) is null;

    private static (StoredCalendar Own, StoredEvent Row, ReadSeries Series, Happening Seen) Opened(CalendarIndex index, string id, string? version, DateTimeZone viewer)
    {
        var (row, series, seen) = CalendarReader.Find(index, id, viewer);
        var calendar = index.Calendar(row.Calendar) ?? throw CalendarReader.Missing();
        if (!CanEdit(index, calendar, row)) throw Invalid("This event can’t be changed from here.");
        if (version is not null && version != row.Tag) throw new LibraryException("This event has changed. Look at it again, then make your change.", "stale");
        return (calendar, row, series, seen);
    }

    /// <summary>
    /// Keeps what's been seen of a changed time of it whose name has changed, though it hasn't: when the rest of it moves, a
    /// time that stays where it was is known by when it would have been now.
    /// </summary>
    private static void Renamed(CalendarIndex index, long id, ReadSeries was, ReadSeries now)
    {
        static bool Same(EventTime one, EventTime other) => one.Day == other.Day
            && (one.Day ? one.At.Date == other.At.Date : one.ToInstant(DateTimeZone.Utc) == other.ToInstant(DateTimeZone.Utc));
        var renamed = new List<(string From, string To)>();
        foreach (var part in now.Changed)
            if (part.Original is { } to && was.Changed.FirstOrDefault(old => old.Saved == part.Saved && Same(old.Start, part.Start) && old.Original is { } from && !Same(from, to))
                    is { Original: { } from })
                renamed.Add((CalendarReader.Name(from), CalendarReader.Name(to)));
        index.RemapReminded(id, renamed);
    }

    private static Which Asked(Happening seen, string? which) => which switch
    {
        // There's only the one.
        _ when seen.Original is null => Which.All,
        "one" => Which.One,
        "later" => Which.Later,
        "all" => Which.All,
        _ => throw Invalid("This event repeats. Say whether it’s one, later or all of them."),
    };

    private void Keep(CalendarIndex index, StoredCalendar calendar, string remote, ReadSeries series)
    {
        foreach (var each in series.All) Reminding.Read(each.Reminders, each.Start.Day);
        index.Keep(calendar.Id, new RemoteEvent(remote, OwnWriting.NewTag(), CalendarReading.Ics, CalendarIcs.Own(remote, series, options.Clock.GetUtcNow())));
        // Never kept unseen: what couldn't be read back would be in the calendar with nothing to show it was.
        if (index.Event(calendar.Id, remote) is null) throw Invalid("Uncloud can’t keep an event then. Choose another time.");
    }

    /// <summary>An event just written, at the time that was asked for, or its first.</summary>
    private CalendarEventWhole Shown(string userId, CalendarIndex index, StoredCalendar calendar, string remote, EventTime? at, DateTimeZone viewer)
    {
        var row = index.Event(calendar.Id, remote) ?? throw CalendarReader.Missing();
        return engine.ReaderFor(userId).Event(index, CalendarReader.IdOf(row, at, viewer), viewer);
    }

    private EventEdit Read(EventDraft draft)
    {
        var (start, end) = Times(draft);
        RepeatRule? repeat = null;
        if (draft.Repeat is { Length: > 0 } rule) repeat = RepeatRule.Of(rule) ?? throw Invalid("Uncloud doesn’t know how to repeat something like that.");
        if (repeat?.Until is { } last && start is not null && last < DateOnly.FromDateTime(start.At)) throw Invalid("It can’t stop repeating before it starts.");
        return new EventEdit(Line(draft.Title, LongestTitle, "title"), Line(draft.Location, LongestLocation, "location"), Lines(draft.Notes), draft.Busy,
            start, end, draft.Repeat is not null, repeat, draft.Reminders is { } reminders ? Reminding.Read(reminders, draft.AllDay) : null,
            options.Clock.GetUtcNow().ToUnixTimeSeconds());
    }

    private static (EventTime? Start, EventTime? End) Times(EventDraft draft)
    {
        if (draft is { AllDay: null, Start: null, End: null }) return (null, null);
        if (draft is not { AllDay: { } days, Start: { } from, End: { } to }) throw Invalid("Say whether it’s all day, when it starts and when it ends together.");
        if (days)
        {
            if (Day(from) is not { } first || Day(to) is not { } after) throw Invalid("Give an all-day event its days, such as 2026-12-16.");
            return after > first ? (new EventTime(first, true, null), new EventTime(after, true, null)) : throw Invalid("It has to end after it starts.");
        }
        if (CalendarZones.Named(draft.Zone) is not { } zone) throw Invalid("Say which time zone its times are in, such as America/Los_Angeles.");
        if (Clock(from) is not { } start || Clock(to) is not { } end) throw Invalid("Give its times as 2026-12-16T14:00.");
        var (begins, ends) = (new EventTime(start, false, zone), new EventTime(end, false, zone));
        return ends.ToInstant(DateTimeZone.Utc) > begins.ToInstant(DateTimeZone.Utc) ? (begins, ends) : throw Invalid("It has to end after it starts.");

        static DateTime? Day(string text) => Is(text, "yyyy-MM-dd");
        static DateTime? Clock(string text) => Is(text, "yyyy-MM-dd'T'HH:mm");
        static DateTime? Is(string text, string format) => DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            && at.Year is > CalendarRepeats.FirstYear and < CalendarRepeats.LastYear ? at : null;
    }

    private static string? Line(string? text, int most, string what)
    {
        if (text is null) return null;
        var line = BookingService.Line(text);
        return line.Length <= most ? line : throw Invalid($"Use at most {most:N0} characters for the {what}.");
    }

    private static string? Lines(string? text)
    {
        if (text is null) return null;
        var lines = new string([.. text.Replace("\r\n", "\n").Replace('\r', '\n').Where(letter => letter is '\n' or '\t' || !char.IsControl(letter))]).Trim();
        return lines.Length <= LongestNotes ? lines : throw Invalid($"Use at most {LongestNotes:N0} characters for the notes.");
    }

    private void CheckRoom(CalendarStore store)
    {
        Func<string, StorageReport?> space = allotment is null ? Storage.For : allotment.Space;
        if (Storage.Room(space(Path.GetDirectoryName(store.Root)!)?.FreeBytes) is <= 0)
            throw new LibraryException("There isn’t room on your Uncloud’s drive for this. Make some room and try again.", "insufficient_storage");
    }

    private static LibraryException Invalid(string why) => new(why, "invalid");
}
