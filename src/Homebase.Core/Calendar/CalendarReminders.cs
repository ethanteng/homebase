using NodaTime;
using NodaTime.Text;

namespace Homebase.Core.Calendar;

/// <summary>A time to remind somebody of an event.</summary>
/// <param name="Event">The event, as the schedule has it: one time of one that repeats.</param>
/// <param name="Minutes">How long before it that is.</param>
/// <param name="At">When, in UTC.</param>
public sealed record CalendarReminder(CalendarEventView Event, int Minutes, string At);

/// <summary>What there is to remind somebody of now and for a little while on.</summary>
/// <param name="Now">What the time is here, for a page whose own clock is wrong.</param>
public sealed record CalendarRemindersDue(string Now, IReadOnlyList<CalendarReminder> Reminders);

/// <summary>
/// How long before an event its person is reminded of it (docs/calendar.md, Reminders), in minutes before it starts. An
/// all-day event starts as its day does, and is reminded of in the morning, so on the day itself that's less than none.
/// </summary>
internal static class Reminding
{
    /// <summary>The most an event can have.</summary>
    public const int Most = 5;

    private const int Day = 24 * 60, Longest = 28 * Day, Morning = 9 * 60;

    /// <summary>How long there is from the first reminder there can be until what it's of.</summary>
    public static readonly Duration Furthest = Duration.FromMinutes(Longest);

    /// <summary>What a new event has until somebody says otherwise, as many calendars do.</summary>
    public static readonly IReadOnlyList<int> Usual = [10];

    /// <summary>What was asked for, the last to come first, each once.</summary>
    /// <param name="days">Whether it's for all-day events, or null when that isn't known yet.</param>
    public static IReadOnlyList<int> Read(IReadOnlyList<int> said, bool? days)
    {
        IReadOnlyList<int> read = [.. said.Distinct().Order()];
        if (read.Count > Most) throw Invalid($"Choose at most {Most} reminders.");
        if (read.Any(minutes => minutes <= -Day || minutes > Longest)) throw Invalid("A reminder can be at most 4 weeks before.");
        if (days == false && read.Any(minutes => minutes < 0)) throw Invalid("A reminder can’t be after it starts.");
        return read;
    }

    /// <summary>
    /// The same for an event that's all day, or no longer is: as many days before, in the morning, and back again.
    /// </summary>
    public static IReadOnlyList<int> For(bool days, bool were, IReadOnlyList<int> reminders) => days == were ? reminders
        : [.. reminders.Select(minutes => days ? minutes / Day * Day - Morning : minutes > 0 ? (minutes + Day - 1) / Day * Day : Usual[0]).Distinct().Order()];

    /// <summary>
    /// Reminders said while looking at one time of a repeating event, for the rest when they're the other kind, all day or
    /// not: what they had already is as they had it, and what's new as many days before.
    /// </summary>
    public static IReadOnlyList<int> Toward(bool days, bool said, IReadOnlyList<int> asked, IReadOnlyList<int> had) => days == said ? asked
        : [.. asked.SelectMany(each => had.Where(old => For(said, days, [old]).Contains(each)).DefaultIfEmpty(int.MinValue)
            .Select(old => old == int.MinValue ? For(days, said, [each])[0] : old)).Distinct().Order()];

    /// <summary>When that is. Days are the clock's, so a day before something at nine is nine, whatever the clocks did between.</summary>
    public static Instant At(EventTime start, int minutes, DateTimeZone viewer)
    {
        if (start.Day) return viewer.AtLeniently(LocalDateTime.FromDateTime(start.At).PlusMinutes(-minutes)).ToInstant();
        var moment = start.ToInstant(viewer);
        return minutes > 0 && minutes % Day == 0
            ? viewer.AtLeniently(moment.InZone(viewer).LocalDateTime.PlusDays(-minutes / Day)).ToInstant()
            : moment - Duration.FromMinutes(minutes);
    }

    private static LibraryException Invalid(string why) => new(why, "invalid");
}

public sealed partial class CalendarReader
{
    /// <summary>How far ahead reminders are told of: what's open shows each on time, though it asks only now and then.</summary>
    private static readonly Duration Ahead = Duration.FromHours(1);

    /// <summary>The furthest ahead they can be asked for, as a phone does that has the system remind for it while it's closed.</summary>
    public const int MostDaysAhead = 8;

    /// <summary>
    /// What to remind somebody of: every reminder whose time has come and that they haven't been shown, of events of their
    /// own calendar that aren't over, and those that come soon. Where an event has had several, the last is the one to show.
    /// </summary>
    /// <param name="days">How many days ahead, for the system to remind of on its own; none for the next hour.</param>
    public CalendarRemindersDue Reminders(string? zone, int? days = null)
    {
        if (days is < 1 or > MostDaysAhead) throw new LibraryException($"Ask for reminders up to {MostDaysAhead} days ahead.", "invalid");
        var viewer = Viewer(zone);
        var now = Instant.FromDateTimeOffset(options.Clock.GetUtcNow());
        if (!store.Exists) return new CalendarRemindersDue(InstantPattern.ExtendedIso.Format(now), []);
        using var index = store.Open();
        var (last, slack) = (now + (days is { } ahead ? Duration.FromDays(ahead) : Ahead), Duration.FromDays(2));
        var seen = index.Reminded();
        var found = new List<(Instant At, CalendarReminder Reminder)>();
        foreach (var row in index.Touching([index.Own().Id], (now - slack).ToUnixTimeMilliseconds(), (last + Reminding.Furthest + slack).ToUnixTimeMilliseconds()))
        {
            if (row.Read.All.SelectMany(each => each.Reminders).DefaultIfEmpty(int.MinValue).Max() is not (> int.MinValue and var most)) continue;
            try
            {
                foreach (var happening in CalendarRepeats.Between(row.Read, now, last + Duration.FromMinutes(Math.Max(most, 0)) + Duration.FromDays(1), viewer).Take(CalendarRepeats.Most))
                {
                    if (happening.Event.Reminders.Count == 0 || happening.To <= now) continue;
                    var booked = index.BookingOf(row.Remote) is not null;
                    var view = View(row, row.Read, happening, booked);
                    // One whose time had gone by when the person said when it is, or to be reminded of it, has nothing to tell
                    // them. A meeting is when somebody else said, so they're told of that however late.
                    var since = booked ? Instant.MinValue : Instant.FromUnixTimeSeconds(happening.Event.Saved);
                    foreach (var minutes in happening.Event.Reminders)
                        if (Reminding.At(happening.Start, minutes, viewer) is var at && at >= since && at <= last
                            && !(seen.TryGetValue((row.Id, TimeOf(view.Id)), out var until) && UpTo(happening, at, viewer) <= until))
                            found.Add((at, new CalendarReminder(view, minutes, InstantPattern.ExtendedIso.Format(at))));
                }
            }
            catch (Exception error) when (error is ArgumentException or OverflowException) { }
        }
        return new CalendarRemindersDue(InstantPattern.ExtendedIso.Format(now), [.. found.OrderBy(each => each.At).ThenBy(each => each.Reminder.Event.Id, StringComparer.Ordinal).Select(each => each.Reminder)]);
    }

    /// <summary>How many meetings somebody has booked with them since a moment, and that are still to be.</summary>
    public int BookedSince(DateTimeOffset since)
    {
        if (!store.Exists) return 0;
        using var index = store.Open();
        return index.BookedSince(since, options.Clock.GetUtcNow());
    }

    /// <summary>Says somebody has seen a reminder, with any before it of the same event, so it isn't shown again wherever they look.</summary>
    /// <param name="id">The event, as the reminder has it. One that has gone since has nothing more to show.</param>
    public void Reminded(string? id, string? at, string? zone)
    {
        if (InstantPattern.ExtendedIso.Parse(at ?? "") is not { Success: true, Value: var until }) throw new LibraryException("Say which reminder has been seen.", "invalid");
        if (!store.Exists) return;
        using var index = store.Open();
        index.Together(() =>
        {
            try
            {
                var (row, _, happening) = Find(index, id ?? "", Viewer(zone));
                if (row.Calendar != index.Own().Id) return;
                index.Reminded(row.Id, TimeOf(id!), UpTo(happening, until, Viewer(zone)), happening.To, Instant.FromDateTimeOffset(options.Clock.GetUtcNow()));
            }
            catch (LibraryException gone) when (gone.Code == "not_found") { }
        });
    }

    /// <summary>
    /// A moment up to which an event's reminders have been seen. An all-day one's are by the clock wherever somebody is, so
    /// nine in the morning that was seen in New York has been seen in Los Angeles.
    /// </summary>
    private static long UpTo(Happening happening, Instant at, DateTimeZone viewer) =>
        (happening.Start.Day ? at.InZone(viewer).LocalDateTime.InUtc().ToInstant() : at).ToUnixTimeMilliseconds();

    /// <summary>Which time of a repeating event an id is of; nothing, for one that's only once.</summary>
    private static string TimeOf(string id) => id.Split('-', 2) is [_, var time] ? time : "";
}

internal sealed partial class CalendarIndex
{
    /// <summary>The reminders that have been seen: of one time of an event, every one up to a moment.</summary>
    private const string KeepReminded = """
        CREATE TABLE IF NOT EXISTS reminded (
            event INTEGER NOT NULL REFERENCES events(id) ON DELETE CASCADE,
            -- Which time of it, as its id has it; empty for one that's only once.
            time TEXT NOT NULL,
            -- Up to when, as if the clock there were UTC's for an all-day one; and when what they're of is over and this can
            -- go. In milliseconds since 1970.
            until INTEGER NOT NULL, ends INTEGER NOT NULL,
            PRIMARY KEY (event, time)
        );
        PRAGMA user_version = 7;
        """;

    /// <summary>Up to when events' reminders have been seen, by the event and which time of it.</summary>
    public IReadOnlyDictionary<(long Event, string Time), long> Reminded()
    {
        using var command = Command("SELECT event, time, until FROM reminded");
        using var reader = command.ExecuteReader();
        var seen = new Dictionary<(long, string), long>();
        while (reader.Read()) seen[(reader.GetInt64(0), reader.GetString(1))] = reader.GetInt64(2);
        return seen;
    }

    /// <summary>Says the same of another event as of this, which some of its times have just become.</summary>
    public void RemindedToo(long id, long other) =>
        Execute("INSERT OR IGNORE INTO reminded(event, time, until, ends) SELECT $other, time, until, ends FROM reminded WHERE event = $event", ("$event", id), ("$other", other));

    /// <summary>Moves dismissals to their new recurrence IDs inside the caller's calendar transaction.</summary>
    public void RemapReminded(long id, IReadOnlyList<(string From, string To)> renamed)
    {
        // Recurrence IDs start with a digit. Move all source rows aside before writing any destination,
        // since one occurrence's new ID can be another occurrence's old ID.
        foreach (var (from, _) in renamed)
            Execute("UPDATE reminded SET time = '!' || time WHERE event = $event AND time = $from", ("$event", id), ("$from", from));
        foreach (var (from, to) in renamed)
            Execute("UPDATE OR REPLACE reminded SET time = $to WHERE event = $event AND time = '!' || $from", ("$event", id), ("$from", from), ("$to", to));
    }

    /// <summary>Takes back that any reminder of an event has been seen.</summary>
    public void NotReminded(long calendar, string remote) =>
        Execute("DELETE FROM reminded WHERE event = (SELECT id FROM events WHERE calendar = $calendar AND remote = $remote)", ("$calendar", calendar), ("$remote", remote));

    public void Reminded(long id, string time, long until, Instant ends, Instant now)
    {
        Execute("DELETE FROM reminded WHERE ends < $before", ("$before", (now - Duration.FromDays(2)).ToUnixTimeMilliseconds()));
        Execute("""
            INSERT INTO reminded(event, time, until, ends) VALUES ($event, $time, $until, $ends)
            ON CONFLICT (event, time) DO UPDATE SET until = MAX(until, excluded.until), ends = excluded.ends
            """, ("$event", id), ("$time", time), ("$until", until), ("$ends", ends.ToUnixTimeMilliseconds()));
    }
}
