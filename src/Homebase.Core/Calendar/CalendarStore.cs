using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Calendar;

/// <summary>A calendar as a look at its account finds it.</summary>
/// <param name="Remote">What the provider knows it by: Google's id, or where it is on a CalDAV server; empty for a link's.</param>
/// <param name="Owned">Whether it's the person's own, or one they have every right to that its owner does, rather than one shared with them or subscribed to.</param>
/// <param name="Main">The calendar the account opens with.</param>
/// <param name="Shown">Whether it starts out shown in the schedule.</param>
/// <param name="Token">Where its changes have got to at the provider, for one that says as it's listed.</param>
/// <param name="Tag">A mark that changes when anything in it does, for one that has one.</param>
/// <param name="Whose">Whose it is, as far as its provider says; as <paramref name="Owned"/> has it when that's all there is to go by.</param>
internal sealed record FoundCalendar(string Remote, string Name, string? Zone, bool Owned, bool Writable, bool Main = false,
    bool Shown = true, string? Token = null, string? Tag = null, Whose? Whose = null)
{
    public Whose Belongs => Whose ?? (Owned ? Calendar.Whose.Seems : Calendar.Whose.Others);
}

/// <summary>
/// Whose a calendar is. Having every right to somebody else's, as a partner can be given, isn't its being the person's
/// own: their events aren't kept for it, and above all aren't deleted.
/// </summary>
internal enum Whose
{
    Others = 0,
    /// <summary>The person's, as far as its provider says, which isn't enough to delete anything by.</summary>
    Seems = 1,
    /// <summary>The person's, and said to be.</summary>
    Theirs = 2,
}

/// <summary>A calendar in the copy, with the person's settings for it and how far its copy has got.</summary>
/// <param name="Token">Where to ask for changes from, next time.</param>
/// <param name="Refusals">How many times in a row the provider hasn't said what changed since the token it gave.</param>
internal sealed record StoredCalendar(long Id, string Account, string Remote, string Name, string? Zone, bool Owned, bool Writable,
    bool Main, bool Shown, bool Busy, string Color, string? Token, string? Tag, string? Modified, int Refusals,
    DateTimeOffset? CopiedAt, DateTimeOffset? CheckedAt, string? Problem, Whose Whose);

/// <summary>What a look found out about an account itself: the person's addresses there, and where its calendars are.</summary>
internal sealed record StoredAccount(IReadOnlyList<string> Addresses, IReadOnlyList<Uri> Homes);

/// <summary>An event in the copy, as it was read.</summary>
/// <param name="Series">For one time of a repeating event that Google keeps apart from it, which event.</param>
internal sealed record StoredEvent(long Id, long Calendar, string Remote, string? Series, ReadSeries Read, string? Tag);

/// <summary>
/// One person's copy of their calendars, beside their files: <c>.calendar/calendar.db</c> (docs/calendar.md, Where it's
/// kept). Every event is in it as its provider sent it, with what the schedule needs beside it. It isn't an index that
/// can be made again: what the person chose for each calendar is only here.
/// </summary>
public sealed class CalendarStore
{
    public const string DirectoryName = ".calendar";
    public const string DatabaseName = "calendar.db";

    private readonly string _root;

    public CalendarStore(string userRoot)
    {
        PathPolicy.Resolve(userRoot, "");
        _root = Path.Combine(userRoot, DirectoryName);
    }

    public string Root => _root;

    /// <summary>Whether there's a copy here at all, without making one. Nothing on the way is a link.</summary>
    public bool Exists
    {
        get
        {
            if (!Directory.Exists(_root)) return false;
            PathPolicy.RejectLink(_root);
            return File.Exists(Path.Combine(_root, DatabaseName));
        }
    }

    internal CalendarIndex Open()
    {
        PathPolicy.RejectLink(_root);
        Directory.CreateDirectory(_root);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            PathPolicy.RejectLink(Path.Combine(_root, DatabaseName + suffix));
        return new CalendarIndex(Path.Combine(_root, DatabaseName));
    }

    /// <summary>Copies the database somewhere else, whole however busy it is: for the host's backup.</summary>
    internal void CopyTo(string path)
    {
        using var index = Open();
        index.CopyTo(path);
    }
}

/// <summary>One person's calendar database, open.</summary>
internal sealed partial class CalendarIndex : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    private readonly SqliteConnection _connection;
    private SqliteTransaction? _transaction;
    private List<Action> _afterwards = [];

    public CalendarIndex(string path)
    {
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            _connection.Open();
            // Only when it isn't there yet: making it, even when there's nothing to make, waits for whoever is writing, and
            // a calendar's first copy can be writing for a while.
            if (Number("PRAGMA user_version") is < Layout) Upgrade();
            Execute("PRAGMA foreign_keys = ON");
            if (Number("SELECT value FROM meta WHERE key = 'reading'") is not { } read || read < CalendarReading.Version) ReadAgain();
            // An Uncloud from before they were named can have put some in since.
            else if (Number("SELECT 1 FROM events WHERE uid IS NULL LIMIT 1") is not null) NameEvents();
            // Looked for each time, rather than made once with the rest: an Uncloud from before this one can have been here since.
            if (Number("SELECT COUNT(*) FROM calendars WHERE account = $own", ("$own", CalendarAccount.OwnId)) is 0) MakeOwn();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    private const int Layout = 9;

    private void Upgrade()
    {
        if (Number("PRAGMA user_version") is < 3) Execute("PRAGMA journal_mode = WAL");
        Together(() =>
        {
            if (Number("PRAGMA user_version") is < 3) Execute(Schema);
            if (Number("PRAGMA user_version") is < 4) Execute(BlockCalendarNames);
            if (Number("PRAGMA user_version") is < 5) Execute(KeepOwn);
            if (Number("PRAGMA user_version") is < 6) Execute(KeepEvents);
            if (Number("PRAGMA user_version") is < 7) Execute(KeepReminded);
            if (Number("PRAGMA user_version") is < 8) Execute(KeepLetters);
            if (Number("PRAGMA user_version") is < 9) Execute(KeepMeetingCopies);
        });
    }

    private const string KeepMeetingCopies = """
        -- Copies share the original's created_at. Their family survives its original and each copy keeps its position.
        -- Keep the name they were given beside the full stem in case it was shortened.
        CREATE TABLE IF NOT EXISTS meeting_copies (
            type TEXT PRIMARY KEY REFERENCES meeting_types(id) ON DELETE CASCADE,
            family TEXT NOT NULL, position INTEGER NOT NULL, stem TEXT NOT NULL, name TEXT NOT NULL
        );
        PRAGMA user_version = 9;
        """;

    private const string Schema = """
        -- What a look at each account found out about it: the person's addresses there, which say which guest is them,
        -- and for CalDAV where its calendars are, so it isn't asked every time.
        CREATE TABLE IF NOT EXISTS accounts (
            account TEXT PRIMARY KEY, addresses TEXT NOT NULL, homes TEXT NOT NULL
        );
        -- Never an id again once it's gone, so what knew a calendar or an event by its id can't find another.
        CREATE TABLE IF NOT EXISTS calendars (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            account TEXT NOT NULL, remote TEXT NOT NULL,
            name TEXT NOT NULL, zone TEXT, owned INTEGER NOT NULL, writable INTEGER NOT NULL, main INTEGER NOT NULL,
            place INTEGER NOT NULL,
            -- The person's own settings (docs/calendar.md, Connecting calendars).
            shown INTEGER NOT NULL, busy INTEGER NOT NULL, color TEXT NOT NULL,
            -- How far its copy has got: where to ask for changes from; the mark it had, or for a link its ETag and
            -- Last-Modified; how many times running the provider wouldn't say what changed.
            token TEXT, tag TEXT, modified TEXT, refusals INTEGER NOT NULL DEFAULT 0,
            copied_at TEXT, checked_at TEXT, problem TEXT,
            UNIQUE (account, remote)
        );
        CREATE TABLE IF NOT EXISTS events (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            calendar INTEGER NOT NULL REFERENCES calendars(id) ON DELETE CASCADE,
            -- Google's id for it, where it is on a CalDAV server, or its UID in a calendar kept by a link.
            remote TEXT NOT NULL, tag TEXT,
            -- As the provider sent it: iCalendar (ics), or Google's JSON (google). mark is a digest of it, less what only
            -- says when it was sent.
            format TEXT NOT NULL, body TEXT NOT NULL, mark TEXT NOT NULL,
            -- For one time of a repeating event that Google keeps on its own, the event.
            series TEXT,
            -- What the schedule needs of it, read from body by CalendarReading, whose version is in meta. Null when it
            -- can't be read. first and last are when any of it could be, in milliseconds since 1970 as if every clock were
            -- UTC's: no first for an event that's never, no last for one that goes on.
            read TEXT, first INTEGER, last INTEGER,
            UNIQUE (calendar, remote)
        );
        CREATE INDEX IF NOT EXISTS ix_events_first ON events(first);
        CREATE INDEX IF NOT EXISTS ix_events_series ON events(calendar, series) WHERE series IS NOT NULL;
        -- The last change to each calendar, numbered, so the apps can ask what changed since they last looked. One that's
        -- gone keeps its number, so they hear that too.
        CREATE TABLE IF NOT EXISTS changes (calendar INTEGER PRIMARY KEY, seq INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS ix_changes_seq ON changes(seq);
        CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value INTEGER NOT NULL);
        INSERT OR IGNORE INTO meta(key, value) VALUES ('changes', 0);
        -- The person's meeting types (docs/calendar.md, Booking links), each with its settings as MeetingSettings has them.
        -- meet_refused is 1 once Google wouldn't make a Meet for one that asks for it, until it does.
        CREATE TABLE IF NOT EXISTS meeting_types (
            id TEXT PRIMARY KEY, settings TEXT NOT NULL, meet_refused INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL
        );
        -- Each one's part of its address. current is the one its link has; any it had before leads to it.
        CREATE TABLE IF NOT EXISTS meeting_paths (
            path TEXT PRIMARY KEY,
            type TEXT NOT NULL REFERENCES meeting_types(id) ON DELETE CASCADE,
            current INTEGER NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_meeting_paths_type ON meeting_paths(type);
        -- What's been booked, as it was when it was. Where the event is now, and whether it's still there, is the copy's to
        -- say: the person can move it or delete it in their own calendar. type outlives the meeting type itself.
        CREATE TABLE IF NOT EXISTS bookings (
            id TEXT PRIMARY KEY,
            type TEXT NOT NULL,
            -- The page's own id for it, so one sent twice is kept once.
            request TEXT NOT NULL,
            -- writing until its provider has it, then booked; or cancelled, from here or by the booker's link.
            state TEXT NOT NULL,
            starts INTEGER NOT NULL, ends INTEGER NOT NULL,
            -- The calendar it's in, by its id here and by what its provider knows it by, and the event in it.
            calendar INTEGER NOT NULL, calendar_remote TEXT NOT NULL, remote TEXT NOT NULL,
            name TEXT NOT NULL, email TEXT NOT NULL,
            -- What it was, and the booker's answers, as BookingDetails has them.
            details TEXT NOT NULL,
            -- The booker's link to it, sealed under host.key, so one sent twice is answered twice the same.
            token BLOB NOT NULL,
            booked_at TEXT NOT NULL, written_at TEXT NOT NULL,
            cancelled_by TEXT, reason TEXT, cancelled_at TEXT,
            UNIQUE (type, request)
        );
        CREATE INDEX IF NOT EXISTS ix_bookings_ends ON bookings(ends);
        -- Where else a booking's time is blocked out (docs/calendar.md, Blocking out the time): an event in each of those
        -- calendars, with an id of its own that says what it is. Nothing cascades from a booking to these: one can still be
        -- there to take away once its booking has gone.
        CREATE TABLE IF NOT EXISTS blocks (
            id TEXT PRIMARY KEY, booking TEXT NOT NULL,
            -- The calendar it's in, by its id here and by what its provider knows it by.
            calendar INTEGER NOT NULL, calendar_remote TEXT NOT NULL,
            -- wanted until it's been asked for; writing until its provider has it; then kept; and done once the meeting has been.
            state TEXT NOT NULL,
            -- When it was last written to be, which is how it's known that the meeting has moved since.
            starts INTEGER, ends INTEGER,
            -- 1 while it can't be made as its meeting is.
            failed INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IF NOT EXISTS ix_blocks_booking ON blocks(booking);
        PRAGMA user_version = 3;
        """;

    private const string BlockCalendarNames = """
        ALTER TABLE blocks ADD COLUMN calendar_name TEXT;
        UPDATE blocks SET calendar_name = (SELECT name FROM calendars WHERE id = blocks.calendar);
        CREATE INDEX IF NOT EXISTS ix_blocks_calendar ON blocks(calendar);
        PRAGMA user_version = 4;
        """;

    /// <summary>
    /// The person's own calendar is never thrown away: its events are nowhere else to copy again. An Uncloud from before
    /// it, put back on the host, throws away the calendars of accounts it doesn't know as it starts, and this stops that too.
    /// </summary>
    private const string KeepOwn = $"""
        CREATE TRIGGER IF NOT EXISTS keep_own BEFORE DELETE ON calendars WHEN OLD.account = '{CalendarAccount.OwnId}'
        BEGIN SELECT RAISE(IGNORE); END;
        PRAGMA user_version = 5;
        """;

    private void MakeOwn() => Together(() =>
    {
        if (Calendars(CalendarAccount.OwnId).Count > 0) return;
        Execute("""
            INSERT INTO calendars(account, remote, name, owned, writable, main, place, shown, busy, color)
            VALUES ($own, $own, 'Uncloud', 1, 1, 1, 0, 1, 1, $color)
            """, ("$own", CalendarAccount.OwnId), ("$color", CalendarColors.Next(Calendars().Select(other => other.Color).ToList())));
        Touch(Number("SELECT last_insert_rowid()")!.Value);
    });

    /// <summary>The person's own calendar, which is always here.</summary>
    public StoredCalendar Own() => Calendars(CalendarAccount.OwnId)[0];

    public void Dispose() => _connection.Dispose();

    /// <summary>Does this all at once or not at all, with nobody else writing meanwhile.</summary>
    public T Together<T>(Func<T> work)
    {
        if (_transaction is not null) return work();
        // Locked for writing from the start: two that read first and then both write can't both go on.
        using var transaction = _connection.BeginTransaction(deferred: false);
        _transaction = transaction;
        List<Action> then;
        T result;
        try
        {
            result = work();
            transaction.Commit();
        }
        finally
        {
            _transaction = null;
            (then, _afterwards) = (_afterwards, []);
        }
        foreach (var each in then) each();
        return result;
    }

    /// <summary>
    /// Does something once what's being written is there for anything else to read: at once outside <see cref="Together{T}"/>,
    /// and inside it once it's done, unless it isn't.
    /// </summary>
    public void Afterwards(Action action)
    {
        if (_transaction is null) action();
        else _afterwards.Add(action);
    }

    public void Together(Action work) => Together(() =>
    {
        work();
        return true;
    });

    public void CopyTo(string path)
    {
        using var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        copy.Open();
        _connection.BackupDatabase(copy);
    }

    public StoredAccount? Account(string account)
    {
        using var command = Command("SELECT addresses, homes FROM accounts WHERE account = $account", ("$account", account));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new StoredAccount(JsonSerializer.Deserialize<string[]>(reader.GetString(0)) ?? [],
                [.. (JsonSerializer.Deserialize<string[]>(reader.GetString(1)) ?? []).Select(home => new Uri(home))])
            : null;
    }

    public void SetAccount(string account, StoredAccount found)
    {
        var had = Account(account);
        if (had is not null && had.Addresses.SequenceEqual(found.Addresses) && had.Homes.SequenceEqual(found.Homes)) return;
        Execute("INSERT OR REPLACE INTO accounts(account, addresses, homes) VALUES ($account, $addresses, $homes)",
            ("$account", account), ("$addresses", JsonSerializer.Serialize(found.Addresses)),
            ("$homes", JsonSerializer.Serialize(found.Homes.Select(home => home.AbsoluteUri))));
    }

    private const string CalendarColumns =
        "id, account, remote, name, zone, owned, writable, main, shown, busy, color, token, tag, modified, refusals, copied_at, checked_at, problem, whose";

    /// <summary>Every calendar, or one account's, in the order their accounts list them.</summary>
    public IReadOnlyList<StoredCalendar> Calendars(string? account = null) =>
        ReadCalendars("WHERE $account IS NULL OR account = $account ORDER BY place, id", ("$account", account));

    public StoredCalendar? Calendar(long id) => ReadCalendars("WHERE id = $id", ("$id", id)).FirstOrDefault();

    private List<StoredCalendar> ReadCalendars(string where, params (string, object?)[] parameters)
    {
        using var command = Command($"SELECT {CalendarColumns} FROM calendars {where}", parameters);
        using var reader = command.ExecuteReader();
        var calendars = new List<StoredCalendar>();
        while (reader.Read())
        {
            string? Text(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
            // The person's own is the calendar itself rather than a copy of one, so what's here is always how it is now.
            DateTimeOffset? When(int column) => reader.GetString(1) == CalendarAccount.OwnId ? DateTimeOffset.MaxValue
                : Text(column) is { } at ? DateTimeOffset.Parse(at, CultureInfo.InvariantCulture) : null;
            calendars.Add(new StoredCalendar(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), Text(4),
                reader.GetBoolean(5), reader.GetBoolean(6), reader.GetBoolean(7), reader.GetBoolean(8), reader.GetBoolean(9),
                reader.GetString(10), Text(11), Text(12), Text(13), reader.GetInt32(14), When(15), When(16), Text(17), (Whose)reader.GetInt32(18)));
        }
        return calendars;
    }

    /// <summary>
    /// Keeps the account's calendars as they were just found: new ones with the settings they start with, the rest with
    /// theirs, and none of those no longer there. What somebody chose for a calendar is never changed by its provider.
    /// </summary>
    /// <param name="unsure">Where there may be calendars the provider couldn't say enough about just now: any here stay as they are.</param>
    /// <param name="leaving">Told of each that's no longer there, before it goes.</param>
    public void SetCalendars(string account, IReadOnlyList<FoundCalendar> found, IReadOnlyCollection<string>? unsure = null,
        Action<StoredCalendar>? leaving = null) => Together(() =>
    {
        FollowMoved(account, found);
        // By how each ends, as one that moved server while it couldn't be read is known only by that.
        var staying = (unsure ?? []).Select(End).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var known = Calendars(account).ToDictionary(calendar => calendar.Remote, StringComparer.Ordinal);
        foreach (var gone in known.Values.Where(calendar => found.All(other => other.Remote != calendar.Remote)
                     && !(End(calendar.Remote) is { } end && staying.Contains(end))))
        {
            leaving?.Invoke(gone);
            Remove(gone.Id);
        }
        for (var place = 0; place < found.Count; place++)
        {
            var calendar = found[place];
            if (known.TryGetValue(calendar.Remote, out var kept))
            {
                if (kept.Name == calendar.Name && kept.Zone == calendar.Zone && kept.Owned == calendar.Owned
                    && kept.Writable == calendar.Writable && kept.Main == calendar.Main && kept.Whose == calendar.Belongs)
                {
                    Execute("UPDATE calendars SET place = $place WHERE id = $id", ("$place", place), ("$id", kept.Id));
                    continue;
                }
                Execute("""
                    UPDATE calendars SET name = $name, zone = $zone, owned = $owned, writable = $writable, main = $main, place = $place, whose = $whose
                    WHERE id = $id
                    """, ("$whose", (int)calendar.Belongs), ("$name", calendar.Name), ("$zone", calendar.Zone), ("$owned", calendar.Owned), ("$writable", calendar.Writable),
                    ("$main", calendar.Main), ("$place", place), ("$id", kept.Id));
                // A time whose zone nobody knows is on the calendar's own clock.
                if (kept.Zone != calendar.Zone) ReadAgain(Calendar(kept.Id)!);
                Touch(kept.Id);
                continue;
            }
            var color = CalendarColors.Next(Calendars().Select(other => other.Color).ToList());
            Execute("""
                INSERT INTO calendars(account, remote, name, zone, owned, writable, main, place, shown, busy, color, whose)
                VALUES ($account, $remote, $name, $zone, $owned, $writable, $main, $place, $shown, $busy, $color, $whose)
                """, ("$whose", (int)calendar.Belongs), ("$account", account), ("$remote", calendar.Remote), ("$name", calendar.Name), ("$zone", calendar.Zone),
                ("$owned", calendar.Owned), ("$writable", calendar.Writable), ("$main", calendar.Main), ("$place", place),
                // The person's own calendars count as busy; a holiday or a colleague's meeting isn't theirs to be busy for.
                ("$shown", calendar.Shown), ("$busy", calendar.Owned), ("$color", color));
            Touch(Number("SELECT last_insert_rowid()")!.Value);
        }
    });

    /// <summary>
    /// Knows calendars by where they are now, when their account has moved to another server, as iCloud's do now and then:
    /// the same calendars, with what was chosen for them, and the same events. Each is the one of those no longer where
    /// they were that ends the same way, under the account's new home.
    /// </summary>
    private void FollowMoved(string account, IReadOnlyList<FoundCalendar> found)
    {
        var known = Calendars(account);
        var missing = known.Where(calendar => found.All(other => other.Remote != calendar.Remote)).ToList();
        foreach (var calendar in found.Where(other => known.All(calendar => calendar.Remote != other.Remote)))
        {
            if (End(calendar.Remote) is not { } end || missing.Where(other => End(other.Remote) == end).ToList() is not [var was]
                || found.Count(other => End(other.Remote) == end) != 1) continue;
            var (from, to) = (new Uri(was.Remote).AbsolutePath, new Uri(calendar.Remote).AbsolutePath);
            // What the old server said of its changes means nothing to the new one; its events' tags say what's the same.
            Execute("UPDATE calendars SET remote = $remote, token = NULL, tag = NULL WHERE id = $id", ("$remote", calendar.Remote), ("$id", was.Id));
            Execute("UPDATE bookings SET calendar_remote = $remote WHERE calendar = $id", ("$remote", calendar.Remote), ("$id", was.Id));
            if (from == to) continue;
            foreach (var table in new[] { "events", "bookings" })
                Execute($"UPDATE {table} SET remote = $to || substr(remote, length($from) + 1) WHERE calendar = $id AND substr(remote, 1, length($from)) = $from",
                    ("$to", to), ("$from", from), ("$id", was.Id));
        }
    }

    /// <summary>The last part of where a calendar is on a CalDAV server, which it keeps wherever it moves; null for any other.</summary>
    private static string? End(string remote) => remote.Contains('/', StringComparison.Ordinal) ? remote.TrimEnd('/').Split('/')[^1] : null;

    /// <summary>Changes what the person has chosen for a calendar. What's null stays as it is. False when it isn't here.</summary>
    public bool Choose(long calendar, bool? shown, bool? busy, string? color) => Together(() =>
    {
        if (Calendar(calendar) is not { } now) return false;
        var (newShown, newBusy, newColor) = (shown ?? now.Shown, busy ?? now.Busy, color ?? now.Color);
        if ((newShown, newBusy, newColor) == (now.Shown, now.Busy, now.Color)) return true;
        Execute("UPDATE calendars SET shown = $shown, busy = $busy, color = $color WHERE id = $id",
            ("$shown", newShown), ("$busy", newBusy), ("$color", newColor), ("$id", calendar));
        Touch(calendar);
        return true;
    });

    /// <summary>
    /// Says how far a calendar's copy has got, now that it's been looked at whole. That's a change when it's the first
    /// time, or when something was wrong with it before: whoever is looking at it sees that too.
    /// </summary>
    public void Looked(long calendar, DateTimeOffset at, string? token, string? tag, string? modified = null, int refusals = 0) => Together(() =>
    {
        var before = Calendar(calendar);
        Execute("""
            UPDATE calendars SET token = $token, tag = $tag, modified = $modified, refusals = $refusals, problem = NULL,
                                 checked_at = $at, copied_at = COALESCE(copied_at, $at)
            WHERE id = $id
            """, ("$token", token), ("$tag", tag), ("$modified", modified), ("$refusals", refusals), ("$at", at.ToString("O")), ("$id", calendar));
        if (before is { CopiedAt: null } or { Problem: not null }) Touch(calendar);
    });

    /// <summary>
    /// Says why a calendar, or some of it, couldn't be read just now, while the rest of its account could. A change when
    /// it's a new reason, and not each time it's still the same one, which would have an open page read it all again.
    /// </summary>
    /// <param name="read">When all but some of its events were read, for one that's otherwise up to date.</param>
    public void Failed(long calendar, string problem, DateTimeOffset? read = null) => Together(() =>
    {
        if (read is { } at)
            Execute("UPDATE calendars SET checked_at = $at, copied_at = COALESCE(copied_at, $at) WHERE id = $id", ("$at", at.ToString("O")), ("$id", calendar));
        if (Execute("UPDATE calendars SET problem = $problem WHERE id = $id AND problem IS NOT $problem", ("$problem", problem), ("$id", calendar)) > 0)
            Touch(calendar);
    });

    /// <summary>Forgets where a calendar's changes have got to, so it's copied whole at the next look.</summary>
    public void Restart(long calendar) => Execute("UPDATE calendars SET token = NULL, tag = NULL WHERE id = $id", ("$id", calendar));

    /// <summary>The tag each of a calendar's events had when it was copied, by what the provider knows it by.</summary>
    public Dictionary<string, string?> Tags(long calendar)
    {
        using var command = Command("SELECT remote, tag FROM events WHERE calendar = $calendar", ("$calendar", calendar));
        using var reader = command.ExecuteReader();
        var tags = new Dictionary<string, string?>(StringComparer.Ordinal);
        while (reader.Read()) tags[reader.GetString(0)] = reader.IsDBNull(1) ? null : reader.GetString(1);
        return tags;
    }

    /// <summary>
    /// Keeps an event as its provider sent it. Says whether it's any different from the one here: a calendar copied
    /// whole again, as Google's own are each time, hasn't changed for that.
    /// </summary>
    public bool Put(StoredCalendar calendar, IReadOnlyCollection<string> own, string remote, string? tag, string format, string body,
        string? series = null)
    {
        var mark = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            format == CalendarReading.Ics ? CalendarText.WithoutStamps(body) : body)));
        using (var find = Command("SELECT mark, tag FROM events WHERE calendar = $calendar AND remote = $remote",
                   ("$calendar", calendar.Id), ("$remote", remote)))
        using (var reader = find.ExecuteReader())
            if (reader.Read() && reader.GetString(0) == mark)
            {
                var had = reader.IsDBNull(1) ? null : reader.GetString(1);
                reader.Close();
                if (had != tag)
                    Execute("UPDATE events SET tag = $tag WHERE calendar = $calendar AND remote = $remote",
                        ("$tag", tag), ("$calendar", calendar.Id), ("$remote", remote));
                return false;
            }
        var (read, first, last) = Needed(format, body, own, calendar.Zone);
        Execute("""
            INSERT INTO events(calendar, remote, tag, format, body, mark, series, read, first, last, uid)
            VALUES ($calendar, $remote, $tag, $format, $body, $mark, $series, $read, $first, $last, $uid)
            ON CONFLICT (calendar, remote) DO UPDATE SET tag = excluded.tag, format = excluded.format, body = excluded.body,
                mark = excluded.mark, series = excluded.series, read = excluded.read, first = excluded.first, last = excluded.last, uid = excluded.uid
            """, ("$calendar", calendar.Id), ("$remote", remote), ("$tag", tag), ("$format", format), ("$body", body), ("$mark", mark),
            ("$series", series), ("$read", read), ("$first", first), ("$last", last), ("$uid", Named(calendar, remote, format, body)));
        return true;
    }

    /// <summary>
    /// What every calendar that has an event calls it. In one kept by a link it's what it's known by here, which tells two
    /// that the link calls the same apart; nothing, for one that only goes by its place among others.
    /// </summary>
    private static string Named(StoredCalendar calendar, string remote, string format, string body) =>
        calendar.Remote.Length > 0 ? CalendarReading.Uid(format, body) : remote.StartsWith('#') ? "" : remote;

    /// <summary>An event as it's kept, whole, or null when it isn't here.</summary>
    public RemoteEvent? Raw(long calendar, string remote)
    {
        using var command = Command("SELECT tag, format, body, series FROM events WHERE calendar = $calendar AND remote = $remote",
            ("$calendar", calendar), ("$remote", remote));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new RemoteEvent(remote, reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3))
            : null;
    }

    /// <summary>Takes out an event that's gone from where it was, with where it was before that. False when it wasn't here.</summary>
    public bool Delete(long calendar, string remote)
    {
        if (Execute("DELETE FROM events WHERE calendar = $calendar AND remote = $remote", ("$calendar", calendar), ("$remote", remote)) == 0) return false;
        // Nothing but the person's own has an id of this kind, so this is nothing to any other.
        Execute("DELETE FROM kept WHERE remote = $remote", ("$remote", remote));
        return true;
    }

    /// <summary>What the schedule needs of an event: what was read of it, and when any of it could be.</summary>
    private static (string? Read, long? First, long? Last) Needed(string format, string body, IReadOnlyCollection<string> own, string? zone)
    {
        if (CalendarReading.Read(format, body, own, zone) is not { } series) return (null, null, null);
        (long First, long? Last)? span;
        try { span = CalendarRepeats.Span(series); }
        // A date past the last there is, once its length is added.
        catch (Exception error) when (error is ArgumentException or OverflowException) { return (null, null, null); }
        return (JsonSerializer.Serialize(series, Json), span?.First, span?.Last);
    }

    /// <summary>Reads every event again from what its provider sent, for a copy made by an Uncloud that read them differently.</summary>
    private void ReadAgain() => Together(() =>
    {
        if (Number("SELECT value FROM meta WHERE key = 'reading'") is { } read && read >= CalendarReading.Version) return;
        foreach (var calendar in Calendars())
        {
            ReadAgain(calendar);
            Touch(calendar.Id);
        }
        Execute("INSERT OR REPLACE INTO meta(key, value) VALUES ('reading', $version)", ("$version", CalendarReading.Version));
    });

    /// <summary>Names every event that isn't yet.</summary>
    private void NameEvents() => Together(() =>
    {
        foreach (var calendar in Calendars())
            foreach (var id in Numbers("SELECT id FROM events WHERE calendar = $calendar AND uid IS NULL", ("$calendar", calendar.Id)))
            {
                string name;
                using (var one = Command("SELECT format, body, remote FROM events WHERE id = $id", ("$id", id)))
                using (var reader = one.ExecuteReader())
                    name = reader.Read() ? Named(calendar, reader.GetString(2), reader.GetString(0), reader.GetString(1)) : "";
                Execute("UPDATE events SET uid = $uid WHERE id = $id", ("$uid", name), ("$id", id));
            }
    });

    private void ReadAgain(StoredCalendar calendar)
    {
        var own = Account(calendar.Account)?.Addresses ?? [];
        // One at a time: a calendar whole can be more than there's any need to hold at once.
        foreach (var id in Numbers("SELECT id FROM events WHERE calendar = $calendar", ("$calendar", calendar.Id)))
        {
            string format, body, remote;
            using (var one = Command("SELECT format, body, remote FROM events WHERE id = $id", ("$id", id)))
            using (var reader = one.ExecuteReader())
            {
                if (!reader.Read()) continue;
                (format, body, remote) = (reader.GetString(0), reader.GetString(1), reader.GetString(2));
            }
            var (again, first, last) = Needed(format, body, own, calendar.Zone);
            Execute("UPDATE events SET read = $read, first = $first, last = $last, uid = $uid WHERE id = $id",
                ("$read", again), ("$first", first), ("$last", last), ("$uid", Named(calendar, remote, format, body)), ("$id", id));
        }
    }

    private const string EventColumns = "e.id, e.calendar, e.remote, e.series, e.read, e.tag";

    /// <summary>Events of shown calendars that might be at some time between these, in milliseconds since 1970.</summary>
    public IReadOnlyList<StoredEvent> Touching(long from, long to) => Events("""
        JOIN calendars c ON c.id = e.calendar
        WHERE c.shown = 1 AND e.first < $to AND (e.last IS NULL OR e.last >= $from) AND e.read IS NOT NULL
        """, ("$from", from), ("$to", to));

    /// <summary>The same of these calendars, whether or not they're shown.</summary>
    public IReadOnlyList<StoredEvent> Touching(IReadOnlyCollection<long> calendars, long from, long to) => Events($"""
        WHERE e.calendar IN ({string.Join(',', calendars.Select(id => id.ToString(CultureInfo.InvariantCulture)))})
          AND e.first < $to AND (e.last IS NULL OR e.last >= $from) AND e.read IS NOT NULL
        """, ("$from", from), ("$to", to));

    public StoredEvent? Event(long id) => Events("WHERE e.id = $id AND e.read IS NOT NULL", ("$id", id)).FirstOrDefault();

    /// <summary>
    /// What of the person's own calendar may be a copy of somebody else's at home, which they were invited to: those that say
    /// who invited them, on a line of its own, which a name or notes can't be. Each is read to be sure.
    /// </summary>
    public IReadOnlyList<StoredEvent> Copies() =>
        Events($"WHERE e.calendar = $calendar AND e.body LIKE '%' || char(10) || '{CalendarIcs.Inviter}:%' AND e.read IS NOT NULL", ("$calendar", Own().Id));

    /// <summary>What of the person's own calendar may have guests at home, besides copies: each is read to be sure.</summary>
    public IReadOnlyList<StoredEvent> Inviting() =>
        Events($"WHERE e.calendar = $calendar AND e.body LIKE '%{CalendarIcs.User}=%' AND e.body NOT LIKE '%' || char(10) || '{CalendarIcs.Inviter}:%' AND e.read IS NOT NULL",
            ("$calendar", Own().Id));

    /// <summary>What has these words anywhere in what the schedule needs of it, in any calendar, shown or not.</summary>
    public IReadOnlyList<StoredEvent> Saying(string words) => Events("WHERE instr(e.read, $words) > 0", ("$words", words));

    /// <summary>The event of a calendar that its provider knows by this.</summary>
    public StoredEvent? Event(long calendar, string remote) =>
        Events("WHERE e.calendar = $calendar AND e.remote = $remote AND e.read IS NOT NULL", ("$calendar", calendar), ("$remote", remote))
            .FirstOrDefault();

    /// <summary>The times of a repeating event that Google keeps on their own.</summary>
    public IReadOnlyList<StoredEvent> ChangedTimes(long calendar, string series) =>
        Events("WHERE e.calendar = $calendar AND e.series = $series AND e.read IS NOT NULL", ("$calendar", calendar), ("$series", series));

    private List<StoredEvent> Events(string where, params (string, object?)[] parameters)
    {
        using var command = Command($"SELECT {EventColumns} FROM events e {where}", parameters);
        using var reader = command.ExecuteReader();
        var events = new List<StoredEvent>();
        while (reader.Read())
            events.Add(new StoredEvent(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), JsonSerializer.Deserialize<ReadSeries>(reader.GetString(4), Json)!, reader.IsDBNull(5) ? null : reader.GetString(5)));
        return events;
    }

    /// <summary>How many events of an account's are here.</summary>
    public long Count(string account) => Number(
        "SELECT COUNT(*) FROM events WHERE calendar IN (SELECT id FROM calendars WHERE account = $account)", ("$account", account)) ?? 0;

    /// <summary>Where the numbered changes have got to.</summary>
    public long Cursor() => Number("SELECT value FROM meta WHERE key = 'changes'") ?? 0;

    /// <summary>Changes when another connection commits, including a calendar copy that is still in progress.</summary>
    public long DataVersion() => Number("PRAGMA data_version")!.Value;

    /// <summary>The calendars changed since a cursor, those since gone included.</summary>
    public IReadOnlyList<long> ChangedSince(long cursor) =>
        Numbers("SELECT calendar FROM changes WHERE seq > $since ORDER BY seq", ("$since", cursor));

    /// <summary>Numbers a change to a calendar: to it, or to anything in it.</summary>
    public void Touch(long calendar) => Together(() =>
    {
        Execute("UPDATE meta SET value = value + 1 WHERE key = 'changes'");
        Execute("INSERT OR REPLACE INTO changes(calendar, seq) VALUES ($calendar, (SELECT value FROM meta WHERE key = 'changes'))",
            ("$calendar", calendar));
    });

    /// <summary>
    /// Throws away the copy of an account: its calendars, their events and what was chosen for them. Its events are in the
    /// person's own calendar from then on, when they're ones that are added to it.
    /// </summary>
    public bool Forget(string account, DateTimeOffset now) => account != CalendarAccount.OwnId && Together(() =>
    {
        var calendars = Calendars(account);
        var leaving = calendars.SelectMany(calendar => Leaving(calendar, null, null)).ToList();
        foreach (var calendar in calendars) Remove(calendar.Id);
        Adopt(leaving, now, disconnected: true);
        foreach (var table in new[] { "accounts", "keeping", "spared" }) Execute($"DELETE FROM {table} WHERE account = $account", ("$account", account));
        if (calendars.Count > 0)
            Execute("INSERT OR REPLACE INTO meta(key, value) VALUES ('compact', $change)", ("$change", Cursor()));
        return calendars.Count > 0;
    });

    /// <summary>
    /// Gives back the room of what's been thrown away. SQLite keeps it for what comes next, with what was there still in
    /// the file to be read.
    /// </summary>
    public void GiveBack()
    {
        if (Number("SELECT value FROM meta WHERE key = 'compact'") is not { } change) return;
        using var command = Command("VACUUM");
        // Somebody may be writing, and this isn't worth keeping anybody waiting for.
        command.CommandTimeout = 5;
        command.ExecuteNonQuery();
        using (var checkpoint = Command("PRAGMA wal_checkpoint(TRUNCATE)"))
        {
            checkpoint.CommandTimeout = 5;
            using var result = checkpoint.ExecuteReader();
            if (!result.Read() || result.GetInt64(0) != 0) return; // A reader can still hold the WAL open.
        }
        // Another disconnect may have committed while the database was being compacted.
        Execute("DELETE FROM meta WHERE key = 'compact' AND value = $change", ("$change", change));
    }

    /// <summary>The accounts this copy has anything of.</summary>
    public IReadOnlyList<string> Accounts()
    {
        using var command = Command("SELECT account FROM accounts UNION SELECT account FROM calendars");
        using var reader = command.ExecuteReader();
        var accounts = new List<string>();
        while (reader.Read()) accounts.Add(reader.GetString(0));
        return accounts;
    }

    private void Remove(long calendar)
    {
        Execute("UPDATE blocks SET calendar_name = (SELECT name FROM calendars WHERE id = $id) WHERE calendar = $id", ("$id", calendar));
        Execute("DELETE FROM calendars WHERE id = $id", ("$id", calendar));
        Touch(calendar);
    }

    private SqliteCommand Command(string text, params (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = text;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private int Execute(string text, params (string, object?)[] parameters)
    {
        using var command = Command(text, parameters);
        return command.ExecuteNonQuery();
    }

    private List<long> Numbers(string text, params (string, object?)[] parameters)
    {
        using var command = Command(text, parameters);
        using var reader = command.ExecuteReader();
        var numbers = new List<long>();
        while (reader.Read()) numbers.Add(reader.GetInt64(0));
        return numbers;
    }

    private long? Number(string text, params (string, object?)[] parameters)
    {
        using var command = Command(text, parameters);
        return command.ExecuteScalar() is long value ? value : null;
    }
}
