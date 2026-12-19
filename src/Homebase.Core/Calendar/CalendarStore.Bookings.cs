using System.Globalization;
using System.Text.Json;

namespace Homebase.Core.Calendar;

/// <summary>A meeting type, as it's kept.</summary>
/// <param name="Path">Its part of its address now.</param>
/// <param name="MeetRefused">Whether Google wouldn't make a Meet for the last booking of it.</param>
internal sealed record StoredMeetingType(string Id, string Path, MeetingSettings Settings, bool MeetRefused,
    DateTimeOffset CreatedAt, string Family, long Position, string? CopyStem);

/// <summary>An answer a booker gave, beside what was asked, which can have changed since.</summary>
public sealed record BookingAnswer(string Question, string Answer);

/// <summary>What was booked, as it was then: the meeting type can change, or go, and this is still what was agreed to.</summary>
/// <param name="Type">What the meeting type was called.</param>
/// <param name="Where">One of <see cref="MeetingPlaces"/>.</param>
/// <param name="Address">Where it is, for one with an address.</param>
/// <param name="Video">The Meet made for it, if Google had made it by then.</param>
/// <param name="Phone">The booker's phone number, for a call to them.</param>
/// <param name="Before">Minutes kept free before it, and after.</param>
/// <param name="Others">Everybody the booker invited besides themself, by their addresses; null for nobody.</param>
/// <param name="Emailed">From which of the person's addresses whoever booked it was emailed, booked into their own calendar,
/// which has no provider to: what becomes of it is emailed from there too.</param>
internal sealed record BookingDetails(string Type, string About, string Where, string? Address, string? Video, string? Phone, string Zone,
    int Before, int After, IReadOnlyList<BookingAnswer> Answers, IReadOnlyList<string>? Others = null, string? Emailed = null);

/// <summary>A booking, as it's kept.</summary>
internal sealed record StoredBooking(string Id, string Type, string Request, string State, DateTimeOffset Start, DateTimeOffset End,
    long Calendar, string CalendarRemote, string Remote, string Name, string Email, BookingDetails Details, byte[] Token,
    DateTimeOffset BookedAt, DateTimeOffset WrittenAt, string? CancelledBy = null, string? Reason = null, DateTimeOffset? CancelledAt = null)
{
    /// <summary>On its way to its provider, which may or may not have it yet.</summary>
    public const string Writing = "writing";
    public const string Booked = "booked";
    public const string Cancelled = "cancelled";

    /// <summary>What its provider knows a booking's event by in one of its calendars: what goes before the booking's id, and after.</summary>
    public static (string Before, string After) PlaceIn(StoredCalendar calendar)
    {
        if (!calendar.Remote.Contains('/', StringComparison.Ordinal)) return ("", "");
        const string end = ".ics";
        return (CalDav.PlaceFor(calendar.Remote, "")[..^end.Length], end);
    }

    /// <summary>The id a booking's event was given, from what its provider knows the event by: Google by that, and a CalDAV server by a file of that name.</summary>
    public static string? IdOf(string remote)
    {
        var name = remote.EndsWith(".ics", StringComparison.Ordinal) ? remote[(remote.LastIndexOf('/') + 1)..^4] : remote;
        return CalendarAccount.IsId(name) ? name : null;
    }
}

/// <summary>A booking's time, blocked out in another of the person's calendars (<see cref="BookingBlocks"/>).</summary>
/// <param name="Id">What its event is known by there, which is how it's told from anything of the person's own.</param>
/// <param name="Start">When it was last written to be.</param>
internal sealed record StoredBlock(string Id, string Booking, long Calendar, string CalendarRemote, string State, DateTimeOffset? Start = null,
    DateTimeOffset? End = null, bool Failed = false)
{
    public const string Wanted = "wanted";
    /// <summary>On its way to its provider, which may or may not have it yet.</summary>
    public const string Writing = "writing";
    public const string Kept = "kept";
    /// <summary>Being removed while the meeting is in this calendar. A new block is wanted if the meeting leaves.</summary>
    public const string Removing = "removing";
    /// <summary>The meeting has been, so it stays as it is.</summary>
    public const string Done = "done";

    /// <summary>
    /// What tells one calendar from another, whichever account it's read through: Google calls a calendar that two of the
    /// person's accounts have the same in both, and one over CalDAV is its own server's.
    /// </summary>
    public static (string, string) NameOf(StoredCalendar calendar) =>
        (calendar.Remote.Contains('/', StringComparison.Ordinal) ? calendar.Account : "", calendar.Remote);
}

internal sealed partial class CalendarIndex
{
    /// <summary>Every meeting type, in the order they were made, with each family's copies together.</summary>
    public IReadOnlyList<StoredMeetingType> MeetingTypes()
    {
        using var command = Command("""
            SELECT t.id, p.path, t.settings, t.meet_refused, t.created_at,
                COALESCE(c.family, t.id), COALESCE(c.position, 0), c.stem, c.name
            FROM meeting_types t JOIN meeting_paths p ON p.type = t.id AND p.current = 1
            LEFT JOIN meeting_copies c ON c.type = t.id
            ORDER BY t.created_at, COALESCE(c.family, t.id), COALESCE(c.position, 0), t.id
            """);
        using var reader = command.ExecuteReader();
        var types = new List<StoredMeetingType>();
        while (reader.Read())
        {
            var settings = MeetingSettings.Read(reader.GetString(2));
            // A renamed copy is copied under its new name. Otherwise remember the stem even if it had to be shortened.
            var stem = !reader.IsDBNull(8) && settings.Name == reader.GetString(8) ? reader.GetString(7) : null;
            types.Add(new StoredMeetingType(reader.GetString(0), reader.GetString(1), settings, reader.GetBoolean(3),
                DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.GetString(5), reader.GetInt64(6), stem));
        }
        return types;
    }

    /// <summary>The meeting type an address leads to, whether it's the one its link has now or one it had.</summary>
    public StoredMeetingType? MeetingTypeAt(string path) =>
        Word("SELECT type FROM meeting_paths WHERE path = $path", ("$path", path)) is { } id ? MeetingTypes().FirstOrDefault(type => type.Id == id) : null;

    /// <summary>
    /// Keeps a meeting type, new or changed, with its part of its address. The one it had goes on leading to it. False
    /// when that part is another's, now or before.
    /// </summary>
    public bool SetMeetingType(string id, MeetingSettings settings, string path, DateTimeOffset now) => Together(() =>
    {
        if (Word("SELECT type FROM meeting_paths WHERE path = $path", ("$path", path)) is { } other && other != id) return false;
        // What went wrong with a Meet was with it as it was.
        Execute("""
            INSERT INTO meeting_types(id, settings, created_at) VALUES ($id, $settings, $now)
            ON CONFLICT(id) DO UPDATE SET settings = excluded.settings, meet_refused = 0
            """, ("$id", id), ("$settings", settings.Write()), ("$now", now.ToString("O")));
        Execute("UPDATE meeting_paths SET current = 0 WHERE type = $id AND path <> $path", ("$id", id), ("$path", path));
        Execute("INSERT INTO meeting_paths(path, type, current) VALUES ($path, $id, 1) ON CONFLICT(path) DO UPDATE SET current = 1",
            ("$path", path), ("$id", id));
        return true;
    });

    /// <summary>Remembers the copy's place in its family even if the original or an earlier copy goes away.</summary>
    public void SetMeetingCopy(string id, StoredMeetingType last, string stem, string name) => Execute("""
        INSERT INTO meeting_copies(type, family, position, stem, name) VALUES ($id, $family, $position, $stem, $name)
        """, ("$id", id), ("$family", last.Family), ("$position", last.Position + 1), ("$stem", stem), ("$name", name));

    public void SetMeetRefused(string type, bool refused) =>
        Execute("UPDATE meeting_types SET meet_refused = $refused WHERE id = $id AND meet_refused <> $refused", ("$refused", refused), ("$id", type));

    /// <summary>Throws away a meeting type, and the addresses it had. Bookings of it stay.</summary>
    public bool RemoveMeetingType(string id) => Execute("DELETE FROM meeting_types WHERE id = $id", ("$id", id)) > 0;

    private const string BookingColumns =
        "id, type, request, state, starts, ends, calendar, calendar_remote, remote, name, email, details, token, booked_at, written_at, cancelled_by, reason, cancelled_at";

    /// <summary>
    /// Bookings that could end after this, with a day to spare: as they were made, or when the person has moved their
    /// event to since, in whichever of their calendars it is now (<see cref="BookingState.Of"/>).
    /// </summary>
    public IReadOnlyList<StoredBooking> BookingsAfter(DateTimeOffset from)
    {
        var places = new List<string> { "(e.calendar = bookings.calendar AND e.remote = bookings.remote)" };
        var parameters = new List<(string, object?)> { ("$from", from.AddDays(-1).ToUnixTimeMilliseconds()) };
        foreach (var calendar in Calendars())
        {
            // Each by the name its event would have there, so every one is looked up rather than looked for.
            var (before, after) = StoredBooking.PlaceIn(calendar);
            var at = calendar.Id.ToString(CultureInfo.InvariantCulture);
            places.Add($"(e.calendar = {at} AND e.remote = $before{at} || bookings.id || $after{at})");
            parameters.AddRange([($"$before{at}", before), ($"$after{at}", after)]);
        }
        return Bookings($"""
            WHERE ends > $from OR EXISTS (SELECT 1 FROM events e WHERE (e.last IS NULL OR e.last > $from) AND ({string.Join(" OR ", places)}))
            ORDER BY starts, id
            """, [.. parameters]);
    }

    /// <summary>One booking, by its id.</summary>
    public StoredBooking? Booking(string id) => Bookings("WHERE id = $id", ("$id", id)).FirstOrDefault();

    public StoredBooking? BookingAsked(string type, string request) =>
        Bookings("WHERE type = $type AND request = $request", ("$type", type), ("$request", request)).FirstOrDefault();

    /// <summary>
    /// The booking an event in the copy is of, by the id Uncloud gave it, which it keeps when the person moves it to
    /// another of their calendars, or connects its account again.
    /// </summary>
    public StoredBooking? BookingOf(string remote) => StoredBooking.IdOf(remote) is { } id ? Booking(id) : null;

    /// <summary>Whether there's an event in the copy by what its provider knows it by, even one that can't be read.</summary>
    public bool Holds(long calendar, string remote) =>
        Number("SELECT COUNT(*) FROM events WHERE calendar = $calendar AND remote = $remote", ("$calendar", calendar), ("$remote", remote)) > 0;

    /// <summary>
    /// Keeps an event just written to its provider, so it's in the copy at once rather than at the next look. Not when
    /// its calendar has gone from here meanwhile, as when the account was disconnected.
    /// </summary>
    public void Keep(long calendar, RemoteEvent kept) => Together(() =>
    {
        if (Calendar(calendar) is not { } here) return;
        if (Put(here, Account(here.Account)?.Addresses ?? [], kept.Remote, kept.Tag, kept.Format, kept.Body, kept.Series)) Touch(calendar);
    });

    /// <summary>Takes out an event just deleted at its provider.</summary>
    public void Drop(long calendar, string remote) => Together(() =>
    {
        if (Delete(calendar, remote)) Touch(calendar);
    });

    /// <summary>How many meetings booked since a moment are still to be.</summary>
    public int BookedSince(DateTimeOffset since, DateTimeOffset now)
    {
        using var command = Command($"SELECT COUNT(*) FROM bookings WHERE state = '{StoredBooking.Booked}' AND booked_at > $since AND ends > $now",
            ("$since", since.ToUniversalTime().ToString("O")), ("$now", now.ToUnixTimeMilliseconds()));
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Every booking's id, to know their events by (<see cref="StoredBooking.IdOf"/>).</summary>
    public IReadOnlySet<string> BookingIds()
    {
        using var command = Command("SELECT id FROM bookings");
        using var reader = command.ExecuteReader();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) ids.Add(reader.GetString(0));
        return ids;
    }

    public void SetBooking(StoredBooking booking) => Execute($"""
        INSERT OR REPLACE INTO bookings({BookingColumns})
        VALUES ($id, $type, $request, $state, $starts, $ends, $calendar, $calendarRemote, $remote, $name, $email, $details, $token, $booked, $written, $by, $reason, $cancelled)
        """, ("$id", booking.Id), ("$type", booking.Type), ("$request", booking.Request), ("$state", booking.State),
        ("$starts", booking.Start.ToUnixTimeMilliseconds()), ("$ends", booking.End.ToUnixTimeMilliseconds()), ("$calendar", booking.Calendar),
        ("$calendarRemote", booking.CalendarRemote), ("$remote", booking.Remote), ("$name", booking.Name), ("$email", booking.Email),
        ("$details", JsonSerializer.Serialize(booking.Details, Json)), ("$token", booking.Token), ("$booked", booking.BookedAt.ToString("O")),
        ("$written", booking.WrittenAt.ToString("O")), ("$by", booking.CancelledBy), ("$reason", booking.Reason), ("$cancelled", booking.CancelledAt?.ToString("O")));

    /// <summary>Forgets a booking its provider never had, with the blocks that were to follow it.</summary>
    public void RemoveBooking(string id) => Together(() =>
    {
        Execute("DELETE FROM blocks WHERE booking = $id AND state = 'wanted'", ("$id", id));
        Execute("DELETE FROM bookings WHERE id = $id", ("$id", id));
    });

    /// <summary>Has a booking's time blocked out in this calendar too, once it's booked.</summary>
    public void WantBlock(string booking, StoredCalendar calendar) =>
        SetBlock(new StoredBlock(Guid.NewGuid().ToString("N"), booking, calendar.Id, calendar.Remote, StoredBlock.Wanted));

    public void SetBlock(StoredBlock block) => Execute("""
        INSERT OR REPLACE INTO blocks(id, booking, calendar, calendar_remote, state, starts, ends, failed, calendar_name)
        VALUES ($id, $booking, $calendar, $remote, $state, $starts, $ends, $failed,
                COALESCE((SELECT name FROM calendars WHERE id = $calendar), (SELECT calendar_name FROM blocks WHERE id = $id)))
        """, ("$id", block.Id), ("$booking", block.Booking), ("$calendar", block.Calendar), ("$remote", block.CalendarRemote), ("$state", block.State),
        ("$starts", block.Start?.ToUnixTimeMilliseconds()), ("$ends", block.End?.ToUnixTimeMilliseconds()), ("$failed", block.Failed));

    public void FailBlock(string id) => Execute("UPDATE blocks SET failed = 1 WHERE id = $id", ("$id", id));

    public void RemoveBlock(string id) => Execute("DELETE FROM blocks WHERE id = $id", ("$id", id));

    /// <summary>Every block whose meeting hasn't been yet, or that has still to go.</summary>
    public IReadOnlyList<StoredBlock> OpenBlocks()
    {
        using var command = Command("SELECT id, booking, calendar, calendar_remote, state, starts, ends, failed FROM blocks WHERE state <> 'done' ORDER BY booking, id");
        using var reader = command.ExecuteReader();
        var blocks = new List<StoredBlock>();
        while (reader.Read())
        {
            DateTimeOffset? At(int column) => reader.IsDBNull(column) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(column));
            blocks.Add(new StoredBlock(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3), reader.GetString(4), At(5), At(6), reader.GetBoolean(7)));
        }
        return blocks;
    }

    /// <summary>The calendar a block is in, which an account disconnected and connected again has anew; null while it isn't here.</summary>
    public StoredCalendar? CalendarOf(StoredBlock block) =>
        Calendar(block.Calendar) ?? Calendars().FirstOrDefault(calendar => calendar.Remote == block.CalendarRemote && calendar.Writable);

    /// <summary>Every block's id, to know its event by, with the booking it's of.</summary>
    public IReadOnlyDictionary<string, string> Blocks()
    {
        using var command = Command("SELECT id, booking FROM blocks");
        using var reader = command.ExecuteReader();
        var blocks = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read()) blocks.Add(reader.GetString(0), reader.GetString(1));
        return blocks;
    }

    /// <summary>The calendars a booking's time couldn't be blocked out on, by name.</summary>
    public IReadOnlyList<string> Unblocked(string booking)
    {
        using var command = Command("""
            SELECT COALESCE(calendars.name, blocks.calendar_name, 'a disconnected calendar')
            FROM blocks LEFT JOIN calendars ON calendars.id = blocks.calendar
            WHERE blocks.booking = $booking AND blocks.failed = 1 AND blocks.state <> 'done'
            ORDER BY calendars.id IS NULL, calendars.place, blocks.calendar, blocks.id
            """, ("$booking", booking));
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read()) names.Add(reader.GetString(0));
        return names;
    }

    private List<StoredBooking> Bookings(string where, params (string, object?)[] parameters)
    {
        using var command = Command($"SELECT {BookingColumns} FROM bookings {where}", parameters);
        using var reader = command.ExecuteReader();
        var bookings = new List<StoredBooking>();
        while (reader.Read())
        {
            string? Text(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
            static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
            bookings.Add(new StoredBooking(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
                reader.GetInt64(6), reader.GetString(7), reader.GetString(8), reader.GetString(9), reader.GetString(10),
                JsonSerializer.Deserialize<BookingDetails>(reader.GetString(11), Json)!, (byte[])reader.GetValue(12),
                At(reader.GetString(13)), At(reader.GetString(14)), Text(15), Text(16), Text(17) is { } at ? At(at) : null));
        }
        return bookings;
    }

    private string? Word(string text, params (string, object?)[] parameters)
    {
        using var command = Command(text, parameters);
        return command.ExecuteScalar() as string;
    }
}
