using System.Text.Json;
using Homebase.Core.Mail;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>
/// What becomes of a connected account's events (docs/calendar.md, Keeping events): whether they're added to the
/// person's own calendar, and whether past ones are deleted from the provider.
/// </summary>
/// <param name="Deleting">How long after each has ended, as Mail has it for how long after each arrived.</param>
public sealed record CalendarKeeping(bool Adding, MailRemoval Deleting)
{
    /// <summary>What every account starts with, one connected before there was a choice among them.</summary>
    public static readonly CalendarKeeping Usual = new(true, MailRemoval.Off);
}

/// <summary>An account's keeping, with what it comes to.</summary>
/// <param name="Events">How many events there are to add: those of calendars that are the person's own.</param>
/// <param name="Kept">How many of this account's are only in Uncloud now.</param>
/// <param name="CanDelete">Whether any of its calendars can be written to, which deleting needs.</param>
public sealed record CalendarKeepingView(CalendarKeeping Keeping, long Events, long Kept, bool CanDelete);

/// <summary>Where an event of the person's own calendar was before it was only there.</summary>
/// <param name="Provider">What its service is called: Google, say.</param>
public sealed record KeptFrom(string Calendar, string Provider);

/// <summary>An event on its way out of a connected calendar, whole: a repeating one with every time of it that was changed.</summary>
/// <param name="Uid">What every calendar that has it calls it, or null for one that says nothing.</param>
/// <param name="Sent">What its provider sent, kept beside it as it was.</param>
/// <param name="First">When the event itself could first be and last be, without the times of it that Google keeps apart, as the copy has it.</param>
internal sealed record LeavingEvent(StoredCalendar Calendar, string Remote, string? Uid, string? Tag, ReadSeries Series, IReadOnlyList<RemoteEvent> Sent,
    long? First, long? Last)
{
    public string? Title => Series.All.First().Title;
}

/// <summary>Which events may leave their provider, and what they become in the person's own calendar.</summary>
internal static partial class PastEvents
{
    /// <summary>Where days end last: a whole day, or a time that's the same on every clock, is over everywhere once it is there.</summary>
    public static readonly DateTimeZone Everywhere = DateTimeZoneProviders.Tzdb["Etc/GMT+12"];

    private static readonly Instant Far = Instant.FromUtc(CalendarRepeats.LastYear, 1, 1, 0, 0);

    /// <summary>Whether all of an event had ended by a moment: nothing of one that repeats is still to come, or might be.</summary>
    /// <param name="viewer">Where its days end.</param>
    /// <param name="surely">Whether it has to be certain, as it does for deleting it: one that repeats in a way that can't be followed isn't.</param>
    public static bool IsOver(ReadSeries series, DateTimeOffset by, DateTimeZone viewer, bool surely)
    {
        if (series.All.All(each => each.Cancelled) || (surely && series.All.Any(each => each.Unclear))) return false;
        // One that goes on for ever, without working out when it's next.
        if (series.All.Any(each => each.Rules.Any(rule => !CalendarRepeats.Ends(rule)))) return false;
        var unsure = false;
        try { return !CalendarRepeats.Between(series, Instant.FromDateTimeOffset(by), Far, viewer, unsure: () => unsure = surely).Any() && !unsure; }
        catch (Exception error) when (error is ArgumentException or OverflowException) { return false; }
    }

    /// <summary>
    /// Whether deleting an event takes it from nobody else: one with no other guests, or one somebody else asked the
    /// person to, whose copy of it is theirs. When it isn't plain whose it is, it stays.
    /// </summary>
    public static bool IsTheirs(LeavingEvent leaving) => leaving.Series.All.Where(each => !each.Cancelled).All(each =>
    {
        var asked = each.Guests.Any(guest => guest is { Self: true, Organizer: false })
            && each.Guests.Any(guest => guest is { Self: false, Organizer: true, Email: not null });
        if (asked) return true;
        // Google leaves guests out when there are a great many, and says so.
        return each.Guests.All(guest => guest.Self) && !leaving.Sent.Any(sent => sent.Format == CalendarReading.Google && IsMissingGuests(sent.Body));
    });

    /// <summary>
    /// Whether everything its provider sent about when it repeats was read. It's asked of what was sent, rather than of what
    /// was made of that: an Uncloud from before this one can have read it without saying what it couldn't.
    /// </summary>
    public static bool IsReadWhole(LeavingEvent leaving) => leaving.Series.Main is not { } main
        || ((main.Rules.Count > 0 || !Rule().IsMatch(leaving.Sent[0].Body)) && (main.Also.Count > 0 || !Date().IsMatch(leaving.Sent[0].Body)));

    /// <summary>A line that says an event repeats, in a file or among Google's, which are strings in its JSON.</summary>
    [System.Text.RegularExpressions.GeneratedRegex("(^|\")RRULE[:;]", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Rule();

    [System.Text.RegularExpressions.GeneratedRegex("(^|\")RDATE[:;]", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Date();

    private static bool IsMissingGuests(string body) => CalendarReading.Flag(GoogleApi.Json(body), "attendeesOmitted");

    /// <summary>
    /// An event as the person's own calendar keeps one: by rules that end on a day, with notes that are words. Only one
    /// time of somebody else's series, which is all the person was asked to, is an event of its own there.
    /// </summary>
    public static IReadOnlyList<ReadSeries> AsOwn(LeavingEvent leaving)
    {
        ReadEvent Own(ReadEvent each) => each with
        {
            Notes = each.Notes is { } notes && CalendarReader.Notes(notes).Text is { Length: > 0 } words ? words : null,
            // One in a calendar that doesn't count as busy isn't to start counting.
            Busy = each.Busy && leaving.Calendar.Busy,
            // Google's link is to where it was.
            Link = leaving.Sent[0].Format == CalendarReading.Google ? null : each.Link,
            // What Uncloud says of its own events, said of one from somewhere else, is nothing: anybody could have.
            Inviter = null,
            Guests = [.. each.Guests.Select(guest => guest with { User = null, Answered = 0 })],
            // Where it was reminds them of it as that always has, and may go on to.
            Reminders = [],
        };
        if (leaving.Series.Main is not { } main)
            return [.. leaving.Series.Changed.Where(each => !each.Cancelled).Select(each => new ReadSeries(Own(each) with { Original = null, Rules = [], Also = [], Except = [] }, []))];
        if (main.Cancelled) return [];
        return
        [
            new ReadSeries(Own(main) with
            {
                Rules = [.. main.Rules.Select(rule => CalendarRepeats.ToADay(rule, main.Start))],
                // Times that were called off are times it isn't at.
                Except = [.. main.Except, .. leaving.Series.Changed.Where(each => each.Cancelled).Select(each => each.Original!)],
            }, [.. leaving.Series.Changed.Where(each => !each.Cancelled).Select(Own)]),
        ];
    }
}

/// <summary>What leaves connected calendars, and what's kept of it, in the database (docs/calendar.md, Keeping events).</summary>
internal sealed partial class CalendarIndex
{
    private const string KeepEvents = """
        -- What becomes of each account's events. One that isn't here is as they all start.
        CREATE TABLE IF NOT EXISTS keeping (
            account TEXT PRIMARY KEY, adding INTEGER NOT NULL DEFAULT 1, unit TEXT NOT NULL DEFAULT 'never', amount INTEGER NOT NULL DEFAULT 0,
            since TEXT,
            -- What its service is called, for what's kept of it once nothing else here knows the account.
            provider TEXT NOT NULL DEFAULT ''
        );
        -- Events of the person's own calendar that were in a connected one: which, what its provider sent, and the tag each
        -- had when it was kept, which it has until somebody changes it here. Its account has another id once it's connected again,
        -- so it's also known by whose that is there (who), and by what the provider knows the calendar by (place).
        CREATE TABLE IF NOT EXISTS kept (
            remote TEXT PRIMARY KEY, uid TEXT, account TEXT NOT NULL, who TEXT, place TEXT NOT NULL, provider TEXT NOT NULL, calendar TEXT NOT NULL,
            tag TEXT NOT NULL, sent TEXT NOT NULL, kept_at TEXT NOT NULL,
            -- What it was called and when it was there, to know it by beside its name: two can go by one.
            title TEXT, first INTEGER, last INTEGER,
            -- For a meeting booked through one of the person's links, which: its time can be blocked out somewhere else too.
            booking TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_kept_uid ON kept(uid);
        -- Events Uncloud doesn't delete from their provider: it has once already, and one that's there again was put back;
        -- or the provider wouldn't have it.
        CREATE TABLE IF NOT EXISTS spared (account TEXT NOT NULL, uid TEXT NOT NULL, PRIMARY KEY (account, uid));
        -- uid is what every calendar that has an event calls it. noted is its mark when it was last seen to be here, and
        -- noted_at when that was: a backup that started later has it as it is.
        ALTER TABLE events ADD COLUMN uid TEXT;
        ALTER TABLE events ADD COLUMN noted TEXT;
        ALTER TABLE events ADD COLUMN noted_at INTEGER;
        CREATE INDEX IF NOT EXISTS ix_events_uid ON events(uid);
        -- Whose each calendar is (Whose), which the next look at it finds out.
        ALTER TABLE calendars ADD COLUMN whose INTEGER NOT NULL DEFAULT 0;
        UPDATE calendars SET whose = owned;
        PRAGMA user_version = 6;
        """;

    public CalendarKeeping Keeping(string account)
    {
        using var command = Command("SELECT adding, unit, amount, since FROM keeping WHERE account = $account", ("$account", account));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new CalendarKeeping(reader.GetBoolean(0), new MailRemoval(reader.GetString(1), reader.GetInt32(2),
                reader.IsDBNull(3) ? null : DateTimeOffset.Parse(reader.GetString(3), System.Globalization.CultureInfo.InvariantCulture)))
            : CalendarKeeping.Usual;
    }

    public void SetKeeping(string account, CalendarKeeping keeping) => Execute("""
        INSERT INTO keeping(account, adding, unit, amount, since) VALUES ($account, $adding, $unit, $amount, $since)
        ON CONFLICT(account) DO UPDATE SET adding = excluded.adding, unit = excluded.unit, amount = excluded.amount, since = excluded.since
        """, ("$account", account), ("$adding", keeping.Adding), ("$unit", keeping.Deleting.Unit), ("$amount", keeping.Deleting.Amount),
        ("$since", keeping.Deleting.Since?.ToString("O")));

    /// <summary>Says what an account's service is called.</summary>
    public void SetProvider(string account, string provider) => Execute("""
        INSERT INTO keeping(account, provider) VALUES ($account, $provider) ON CONFLICT(account) DO UPDATE SET provider = excluded.provider
        WHERE provider <> excluded.provider
        """, ("$account", account), ("$provider", provider));

    private string ProviderOf(string account) => Word("SELECT provider FROM keeping WHERE account = $account", ("$account", account)) ?? "";

    public CalendarKeepingView KeepingOf(string account) => new(Keeping(account),
        Number("SELECT COUNT(*) FROM events e JOIN calendars c ON c.id = e.calendar WHERE c.account = $account AND c.whose > 0 AND e.series IS NULL",
            ("$account", account)) ?? 0,
        Number("SELECT COUNT(*) FROM kept k JOIN events e ON e.remote = k.remote JOIN calendars c ON c.id = e.calendar WHERE c.account = $own AND (k.account = $account OR k.who = $who)",
            ("$own", CalendarAccount.OwnId), ("$account", account), ("$who", WhoseAccount(account))) ?? 0,
        Calendars(account).Any(calendar => calendar is { Whose: Whose.Theirs, Writable: true }));

    /// <summary>Where an event of the person's own calendar was before, or null for one that was made there.</summary>
    public KeptFrom? KeptFrom(string remote)
    {
        using var command = Command("SELECT calendar, provider FROM kept WHERE remote = $remote", ("$remote", remote));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new KeptFrom(reader.GetString(0), reader.GetString(1)) : null;
    }

    /// <summary>The bookings whose meetings the person's own calendar has kept, from calendars that are no longer here.</summary>
    public IReadOnlySet<string> KeptBookings()
    {
        using var command = Command("SELECT k.booking FROM kept k JOIN events e ON e.remote = k.remote WHERE k.booking IS NOT NULL");
        using var reader = command.ExecuteReader();
        var bookings = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) bookings.Add(reader.GetString(0));
        return bookings;
    }

    /// <summary>
    /// Those of a calendar's events that are to be kept when they go from it, as they are now: asked before they're taken
    /// out. None of an account whose events aren't added, or of a calendar that isn't the person's own.
    /// </summary>
    /// <param name="remotes">What the provider knows those going by; null for all of them.</param>
    /// <param name="over">Only those that had ended by then: one still to come that goes from its provider isn't happening.</param>
    public IReadOnlyList<LeavingEvent> Leaving(StoredCalendar calendar, IEnumerable<string>? remotes, DateTimeOffset? over)
    {
        if (calendar.Whose == Whose.Others || calendar.Account == CalendarAccount.OwnId || !Keeping(calendar.Account).Adding) return [];
        var going = remotes is null
            ? Wholes(calendar, "")
            : remotes.Select(remote => Event(calendar.Id, remote)).OfType<StoredEvent>().Where(row => row.Series is null || Event(calendar.Id, row.Series) is null);
        var blocks = Blocks();
        // A day is over for the person once it is where their calendar is.
        var zone = CalendarZones.Find(calendar.Zone) ?? DateTimeZone.Utc;
        return [.. going.Select(row => Whole(calendar, row)).Where(each => !IsBlock(blocks, each) && (over is not { } by || PastEvents.IsOver(each.Series, by, zone, surely: false)))];
    }

    /// <summary>Whether it only blocks out the time of a meeting. One the person has made repeat since is theirs.</summary>
    private static bool IsBlock(IReadOnlyDictionary<string, string> blocks, LeavingEvent each) =>
        StoredBooking.IdOf(each.Remote) is { } id && blocks.ContainsKey(id) && BookingState.IsOne(each.Series);

    /// <summary>Events of a calendar that aren't one time of another that's here, in order.</summary>
    private List<StoredEvent> Wholes(StoredCalendar calendar, string where, params (string, object?)[] parameters) => Events($"""
        WHERE e.calendar = $calendar AND e.read IS NOT NULL
          AND (e.series IS NULL OR NOT EXISTS (SELECT 1 FROM events m WHERE m.calendar = e.calendar AND m.remote = e.series)) {where}
        ORDER BY e.first, e.id
        """, [("$calendar", calendar.Id), .. parameters]);

    private LeavingEvent Whole(StoredCalendar calendar, StoredEvent row)
    {
        var (_, series) = CalendarReader.Whole(this, row);
        List<RemoteEvent> sent = [Raw(calendar.Id, row.Remote)!];
        if (row.Read.Main is { Repeats: true }) sent.AddRange(ChangedTimes(calendar.Id, row.Remote).Select(time => Raw(calendar.Id, time.Remote)!));
        return new LeavingEvent(calendar, row.Remote, Uid(calendar.Id, row.Remote), sent[0].Tag, series, sent,
            Number("SELECT first FROM events WHERE id = $id", ("$id", row.Id)), Number("SELECT last FROM events WHERE id = $id", ("$id", row.Id)));
    }

    private string? Uid(long calendar, string remote) =>
        Word("SELECT uid FROM events WHERE calendar = $calendar AND remote = $remote", ("$calendar", calendar), ("$remote", remote)) is { Length: > 0 } uid ? uid : null;

    /// <summary>
    /// Keeps events that have just gone from where they were in the person's own calendar. Not one that's only been moved to
    /// another calendar of its account, nor one that's there already as it is: an event is in Uncloud once. One that another
    /// account has too is kept all the same, since that account's is its own to lose.
    /// </summary>
    /// <param name="disconnected">
    /// Whether it's their account that has gone, with nothing taken from where they are. Somebody moving from one service to
    /// another has everything in both, and what the other account keeps as well is in Uncloud already.
    /// </param>
    public void Adopt(IReadOnlyCollection<LeavingEvent> leaving, DateTimeOffset now, bool disconnected = false) => Together(() =>
    {
        if (leaving.Count == 0) return;
        var (own, provider) = (Own(), ProviderOf(leaving.First().Calendar.Account));
        var changed = false;
        foreach (var each in leaving)
        {
            if (IsElsewhere(own, each, disconnected)) continue;
            foreach (var series in PastEvents.AsOwn(each))
            {
                var (remote, tag) = (Guid.NewGuid().ToString("N"), OwnWriting.NewTag());
                Put(own, [], remote, tag, CalendarReading.Ics, CalendarIcs.Own(remote, series, now));
                Execute("""
                    INSERT INTO kept(remote, uid, account, who, place, provider, calendar, tag, sent, kept_at, booking, title, first, last)
                    VALUES ($remote, $uid, $account, $who, $place, $provider, $calendar, $tag, $sent, $now, $booking, $title, $first, $last)
                    """, ("$title", each.Title), ("$first", each.First), ("$last", each.Last), ("$who", WhoseAccount(each.Calendar.Account)), ("$place", PlaceOf(each.Calendar)), ("$booking", StoredBooking.IdOf(each.Remote) is { } id && Booking(id) is not null ? id : null), ("$remote", remote), ("$uid", each.Uid), ("$account", each.Calendar.Account), ("$provider", provider),
                    ("$calendar", each.Calendar.Name), ("$tag", tag), ("$now", now.ToString("O")),
                    ("$sent", JsonSerializer.Serialize(each.Sent.Select(sent => new { sent.Format, sent.Body }))));
                changed = true;
            }
        }
        if (changed) Touch(own.Id);
    });

    private bool IsElsewhere(StoredCalendar own, LeavingEvent leaving, bool disconnected)
    {
        // By the name every calendar has for it; or for a link, some of which give every event another each time they're read,
        // whatever that is. Either way only one that's called the same, at the same times.
        var link = leaving.Calendar.Remote.Length == 0;
        if (leaving.First is null || (leaving.Uid is null && !link)) return false;
        (string, object?)[] it = [("$first", leaving.First), ("$last", leaving.Last), ("$title", leaving.Title), .. link ? [] : ((string, object?)[])[("$uid", leaving.Uid)]];
        // One that's been changed here since isn't it any more, and is no reason to lose it as it is there.
        return Number($"""
                SELECT COUNT(*) FROM kept k JOIN events e ON e.calendar = $own AND e.remote = k.remote AND e.tag = k.tag
                WHERE {(link ? "" : "k.uid = $uid AND")} k.first = $first AND k.last IS $last AND k.title IS $title
                """, [.. it, ("$own", own.Id)]) > 0
            || Alike($"""
                {(link ? "" : "e.uid = $uid AND")} e.calendar IN (SELECT id FROM calendars WHERE whose > 0 AND (account = $account
                    OR ($disconnected AND account <> $ownAccount AND account NOT IN (SELECT account FROM keeping WHERE adding = 0))))
                """, leaving.First, leaving.Last, leaving.Title, [.. link ? [] : ((string, object?)[])[("$uid", leaving.Uid)], ("$account", leaving.Calendar.Account),
                    ("$disconnected", disconnected), ("$ownAccount", CalendarAccount.OwnId)]);
    }

    /// <summary>Whether there's an event at these times, called this.</summary>
    private bool Alike(string where, long? first, long? last, string? title, params (string, object?)[] parameters) =>
        Events($"WHERE e.first IS $first AND e.last IS $last AND e.read IS NOT NULL AND {where}", [("$first", first), ("$last", last), .. parameters])
            .Any(other => other.Read.All.First().Title == title);

    /// <summary>Whose an account is at its provider; null for a link, which doesn't say.</summary>
    private string? WhoseAccount(string account) => Account(account)?.Addresses.FirstOrDefault()?.ToLowerInvariant();

    /// <summary>The place of every calendar kept by a link, which says nothing that tells one from another.</summary>
    private const string Link = "link";

    /// <summary>What a calendar is known by at its provider, whichever of its servers it's on and whichever account it's read through.</summary>
    private static string PlaceOf(StoredCalendar calendar) =>
        calendar.Remote.Length == 0 ? Link : Uri.TryCreate(calendar.Remote, UriKind.Absolute, out var place) && place.Scheme == Uri.UriSchemeHttps ? place.AbsolutePath : calendar.Remote;

    /// <summary>
    /// Lets go of what was kept of events this calendar has again: it's where they were before, its account having been
    /// connected again or somebody having put one back, or another of that account's, where one has been moved to. They follow
    /// their provider, as they did. One that's been changed here since is the person's own.
    /// </summary>
    public bool Return(StoredCalendar calendar) => calendar.Whose != Whose.Others && Keeping(calendar.Account).Adding && Together(() =>
    {
        var own = Own();
        var (place, link) = (PlaceOf(calendar), calendar.Remote.Length == 0);
        var back = new List<(string Remote, string? Uid, string? Title, long? First, long? Last, bool Here)>();
        using (var command = Command($"""
                   SELECT k.remote, k.uid, k.title, k.first, k.last, k.place = $place
                   FROM kept k JOIN events o ON o.calendar = $own AND o.remote = k.remote AND o.tag = k.tag
                   WHERE (k.place = $place OR k.who = $who)
                     {(link ? "" : "AND k.uid IN (SELECT uid FROM events WHERE calendar = $calendar AND uid <> '' AND first IS NOT NULL)")}
                   """, [("$own", own.Id), ("$who", WhoseAccount(calendar.Account)), ("$place", place), .. link ? [] : ((string, object?)[])[("$calendar", calendar.Id)]]))
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                back.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetInt64(4), reader.GetBoolean(5) && !link));
        var gone = false;
        foreach (var each in back)
        {
            // In another calendar, or at a link, it's only the same one when it's as it was.
            if (!each.Here && !Alike($"e.calendar = $calendar {(link ? "" : "AND e.uid = $uid")}", each.First, each.Last, each.Title,
                    [("$calendar", calendar.Id), .. link ? [] : ((string, object?)[])[("$uid", each.Uid)]])) continue;
            gone |= Delete(own.Id, each.Remote);
        }
        if (gone) Touch(own.Id);
        return gone;
    });

    /// <summary>Doesn't delete this one from its provider, again or at all.</summary>
    public bool Spare(string account, string uid) =>
        Execute("INSERT OR IGNORE INTO spared(account, uid) VALUES ($account, $uid)", ("$account", account), ("$uid", uid)) > 0;

    /// <summary>The provider explicitly declined deletion, so the event can be tried again when eligible.</summary>
    public void AllowDeletion(string account, string uid) =>
        Execute("DELETE FROM spared WHERE account = $account AND uid = $uid", ("$account", account), ("$uid", uid));

    /// <summary>Writes down when each of an account's events was seen to be here as it is, for a backup that starts later to have it.</summary>
    public void Note(string account, DateTimeOffset now) => Execute("""
        UPDATE events SET noted = mark, noted_at = $now
        WHERE calendar IN (SELECT id FROM calendars WHERE account = $account) AND noted IS NOT mark
        """, ("$account", account), ("$now", now.ToUnixTimeMilliseconds()));

    /// <summary>
    /// An account's events that may be deleted from their provider, oldest first: over, in a calendar that's said to be the
    /// person's and can be written to, and theirs to delete.
    /// </summary>
    /// <param name="over">When they had to have ended by.</param>
    /// <param name="backedUp">When a backup that has to have them started; null when none has to.</param>
    public IEnumerable<LeavingEvent> Deletable(string account, DateTimeOffset over, DateTimeOffset? backedUp)
    {
        var (blocks, bookings) = (Blocks(), BookingIds());
        var open = OpenBlocks().Select(block => block.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var calendar in Calendars(account).Where(calendar => calendar is { Whose: Whose.Theirs, Writable: true, CopiedAt: not null, Problem: null }))
            foreach (var row in Wholes(calendar, """
                         AND (e.last IS NULL OR e.last <= $over) AND trim(IFNULL(e.tag, '*')) NOT IN ('', '*') AND e.uid <> ''
                         AND NOT EXISTS (SELECT 1 FROM spared s WHERE s.account = $account AND s.uid = e.uid)
                         AND ($backedUp IS NULL OR NOT EXISTS (
                             SELECT 1 FROM events p WHERE p.calendar = e.calendar AND (p.id = e.id OR p.series = e.remote)
                               AND (p.noted IS NOT p.mark OR p.noted_at >= $backedUp)))
                         """, ("$account", account), ("$backedUp", backedUp?.ToUnixTimeMilliseconds()),
                         // Kept as if every clock were UTC's, which none is more than a day from.
                         ("$over", over.AddDays(1).ToUnixTimeMilliseconds())))
            {
                // A block goes once its meeting has been seen to, and a booking has somebody else in it.
                if (StoredBooking.IdOf(row.Remote) is { } id && (open.Contains(id) || (bookings.Contains(id) && !blocks.ContainsKey(id)))) continue;
                var whole = Whole(calendar, row);
                if (PastEvents.IsOver(whole.Series, over, PastEvents.Everywhere, surely: true) && PastEvents.IsReadWhole(whole) && PastEvents.IsTheirs(whole)) yield return whole;
            }
    }

    /// <summary>An event Uncloud has just deleted from its provider, gone from the copy too, and kept when its account's are.</summary>
    public void Deleted(LeavingEvent each, bool adding, DateTimeOffset now) => Together(() =>
    {
        foreach (var sent in each.Sent) Delete(each.Calendar.Id, sent.Remote);
        if (adding && !IsBlock(Blocks(), each)) Adopt([each], now);
    });
}
