using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Html.Dom;
using Ganss.Xss;
using Homebase.Core.Mail;
using NodaTime;
using NodaTime.Text;

namespace Homebase.Core.Calendar;

/// <summary>A calendar, as its owner sees it.</summary>
/// <param name="Busy">Whether its events stop people booking those times.</param>
/// <param name="Problem">Why it couldn't be read the last time, while the rest of its account could.</param>
public sealed record CalendarView(long Id, string Account, string Name, bool Shown, bool Busy, string Color, bool Owned, bool Writable,
    bool Main, DateTimeOffset? CheckedAt, string? Problem);

/// <summary>One event at one time, as the schedule shows it.</summary>
/// <param name="Id">What to ask for the whole of it by: a repeating event's says which time.</param>
/// <param name="Start">The moment it starts, in UTC, or for a whole day, the day: 2026-12-14.</param>
/// <param name="End">The moment it ends, or the day after its last.</param>
/// <param name="TimeZone">The zone its provider gives it in, or null for a whole day or a time that's the same on every clock.</param>
/// <param name="Busy">Whether it takes up the time: not marked free, nor declined.</param>
/// <param name="Answer">What the person has answered, or null for an event nobody asked them to.</param>
/// <param name="Booking">Whether it was booked through one of the person's links.</param>
public record CalendarEventView(string Id, long Calendar, string? Title, bool AllDay, string Start, string End, string? TimeZone,
    string? Location, bool Busy, bool Tentative, string? Answer, bool Repeating, bool Booking, string? Video);

/// <summary>An event's notes: as HTML that's safe to show, and as words.</summary>
public sealed record CalendarNotes(string Html, string Text);

/// <summary>One event whole.</summary>
/// <param name="Link">Where it is at its provider, or the address it names.</param>
/// <param name="CanAnswer">Whether the person was asked to it, and can answer from here.</param>
/// <param name="Booked">Who booked it and what they said, when it was booked through one of the person's links.</param>
/// <param name="Repeat">How it repeats, as a to-do's is said (FREQ=WEEKLY;BYDAY=MO), or null when it doesn't or that can't say it.</param>
/// <param name="CanEdit">Whether it's the person's own, to change and delete here.</param>
/// <param name="Version">What to send with a change to one of those, to know that nothing else has changed it meanwhile.</param>
public sealed record CalendarEventWhole(string Id, long Calendar, string? Title, bool AllDay, string Start, string End, string? TimeZone,
    string? Location, bool Busy, bool Tentative, string? Answer, bool Repeating, bool Booking, string? Video,
    CalendarNotes? Notes, IReadOnlyList<CalendarGuest> Guests, string? Link, bool CanAnswer, BookingView? Booked, string? Repeat, bool CanEdit, string? Version)
    : CalendarEventView(Id, Calendar, Title, AllDay, Start, End, TimeZone, Location, Busy, Tentative, Answer, Repeating, Booking, Video)
{
    /// <summary>Where one of the person's own was before it was only there; null for one that was made there, or is somewhere else.</summary>
    public KeptFrom? From { get; init; }

    /// <summary>How many minutes before it starts the person is reminded of one of their own; less than none for an all-day one's own day.</summary>
    public IReadOnlyList<int> Reminders { get; init; } = [];
}

/// <summary>What's in a range, and where the changes had got to when it was read.</summary>
public sealed record CalendarSchedule(long Cursor, IReadOnlyList<CalendarEventView> Events)
{
    /// <summary>Recurrence expansion reached a limit and the range may be incomplete.</summary>
    public bool Truncated { get; init; }
}

/// <summary>What changed since a cursor: the calendars to read again, one that can't be found having gone.</summary>
/// <param name="Reset">The cursor is from before the copy was put back from a backup: read everything again.</param>
public sealed record CalendarChanges(long Cursor, IReadOnlyList<long> Calendars, bool Reset);

/// <summary>Reads one person's copy of their calendars. Everything it answers with comes from there, never from a provider.</summary>
public sealed partial class CalendarReader(CalendarStore store, CalendarOptions options)
{
    /// <summary>The longest range to read at once: a year, and the weeks either side that its first and last months show.</summary>
    public const int MostDays = 400;

    public IReadOnlyList<CalendarView> Calendars()
    {
        using var index = store.Open();
        return [.. index.Calendars().Select(View)];
    }

    internal static CalendarView View(StoredCalendar calendar) => new(calendar.Id, calendar.Account, calendar.Name, calendar.Shown, calendar.Busy,
        calendar.Color, calendar.Owned, calendar.Writable, calendar.Main,
        // The person's own isn't looked at, being here.
        calendar.Account == CalendarAccount.OwnId ? null : calendar.CheckedAt, calendar.Problem);

    /// <summary>
    /// What's in a range, in every calendar that's shown, repeats expanded, in order.
    /// </summary>
    /// <param name="from">A day, which starts at midnight in <paramref name="zone"/>, or a moment with its offset.</param>
    /// <param name="zone">Where the person is, by its IANA name, which says when their days start and end; UTC when they don't say.</param>
    public CalendarSchedule Events(string? from, string? to, string? zone)
    {
        var viewer = Viewer(zone);
        var (start, end) = Range(from, to, zone, MostDays);
        using var index = store.Open();
        // Read before the events are, so a change made meanwhile is told of after this rather than lost.
        var cursor = index.Cursor();
        var booked = index.BookingIds();
        var blocks = index.Blocks();
        // A meeting is in the schedule itself, unless the calendar it's in now isn't shown, or isn't here.
        var itself = new Dictionary<string, bool>(StringComparer.Ordinal);
        var kept = blocks.Count > 0 && index.Own().Shown ? index.KeptBookings() : new HashSet<string>();
        bool IsShown(string booking) => itself.TryGetValue(booking, out var known) ? known : itself[booking] = kept.Contains(booking) || (index.Booking(booking) is { } meeting
            && BookingState.Of(index, meeting, options.Clock.GetUtcNow(), options.JustWritten).Calendar is { Shown: true });
        var slack = (long)TimeSpan.FromDays(2).TotalMilliseconds;
        var found = new Dictionary<string, (Happening Happening, CalendarEventView View)>(StringComparer.Ordinal);
        var done = new HashSet<long>();
        var truncated = false;
        Action markTruncated = () => truncated = true;
        // Everywhere's days and floating times are within a day of UTC's, as these are kept.
        foreach (var stored in index.Touching(start.ToUnixTimeMilliseconds() - slack, end.ToUnixTimeMilliseconds() + slack))
        {
            var (row, series) = Whole(index, stored);
            if (!done.Add(row.Id) || (BlockOf(blocks, row, series) is { } blocked && IsShown(blocked))) continue;
            try
            {
                var count = 0;
                foreach (var happening in CalendarRepeats.Between(series, start, end, viewer, markTruncated))
                {
                    if (count++ == CalendarRepeats.Most)
                    {
                        truncated = true;
                        break;
                    }
                    var view = View(row, series, happening, StoredBooking.IdOf(row.Remote) is { } booking && booked.Contains(booking));
                    found.TryAdd(view.Id, (happening, view));
                }
            }
            // A date past the last there is, from something somebody else's software wrote: it costs that event, not the day.
            catch (Exception error) when (error is ArgumentException or OverflowException) { }
        }
        return new CalendarSchedule(cursor, [.. found.Values.OrderBy(each => each.Happening.From).ThenByDescending(each => each.View.AllDay)
            .ThenBy(each => each.Happening.To).ThenBy(each => each.View.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(each => each.View.Id, StringComparer.Ordinal).Select(each => each.View)])
        {
            Truncated = truncated,
        };
    }

    /// <summary>The booking an event blocks out the time of; null for any other, and for what the person has made of one since.</summary>
    internal static string? BlockOf(IReadOnlyDictionary<string, string> blocks, StoredEvent row, ReadSeries series) =>
        blocks.Count > 0 && StoredBooking.IdOf(row.Remote) is { } id && BookingState.IsOne(series) ? blocks.GetValueOrDefault(id) : null;

    /// <summary>A range somebody asked for, as moments: from one day, or one moment, to another, at most so many days on.</summary>
    internal static (Instant Start, Instant End) Range(string? from, string? to, string? zone, int most)
    {
        var viewer = Viewer(zone);
        var (start, end) = (When(from, viewer), When(to, viewer));
        if (end <= start) throw new LibraryException("The range has to end after it starts.", "invalid");
        // A day more than that many times 24 hours, when the clocks go back in it.
        if (end - start > NodaTime.Duration.FromDays(most) + NodaTime.Duration.FromHours(2)) throw new LibraryException($"Ask for at most {most} days at once.", "invalid");
        return (start, end);
    }

    /// <summary>One event whole, by the id the schedule gave it.</summary>
    public CalendarEventWhole Event(string id, string? zone)
    {
        using var index = store.Open();
        return Event(index, id, Viewer(zone));
    }

    internal CalendarEventWhole Event(CalendarIndex index, string id, DateTimeZone viewer)
    {
        var (row, series, happening) = Find(index, id, viewer);
        var booking = index.BookingOf(row.Remote);
        var view = View(row, series, happening, booking is not null);
        var calendar = index.Calendar(row.Calendar);
        var canEdit = calendar is not null && OwnCalendar.CanEdit(index, calendar, row);
        return new CalendarEventWhole(view.Id, view.Calendar, view.Title, view.AllDay, view.Start, view.End, view.TimeZone, view.Location,
            view.Busy, view.Tentative, view.Answer, view.Repeating, view.Booking, view.Video,
            // The booker's own link is in the invitation for them. The person it's with cancels it here as themself.
            happening.Event.Notes is { } said && (booking is null ? said : BookersLink().Replace(said, "")) is { Length: > 0 } notes
                ? calendar?.Account == CalendarAccount.OwnId ? Plain(notes) : Notes(notes) : null,
            Guests(index, calendar, row, happening.Event), happening.Event.Link,
            calendar is not null && CanAnswer(calendar, happening.Event),
            booking is null ? null : BookingView.Of(index, BookingState.Of(index, booking, options.Clock.GetUtcNow(), options.JustWritten)),
            series.Main is { Rules: [var rule], Also.Count: 0 } main ? CalendarRepeats.Plain(rule, main.Start)?.Text : null,
            canEdit, canEdit ? row.Tag : null)
        {
            From = canEdit ? index.KeptFrom(row.Remote) : null,
            Reminders = calendar?.Account == CalendarAccount.OwnId ? happening.Event.Reminders : [],
        };
    }

    /// <summary>An event's guests, with why the email to any of them won't go, of the person's own: the rest aren't theirs to send.</summary>
    private static IReadOnlyList<CalendarGuest> Guests(CalendarIndex index, StoredCalendar? calendar, StoredEvent row, ReadEvent read)
    {
        if (calendar?.Account != CalendarAccount.OwnId || read.Guests.Count == 0 || read.Inviter is not null) return read.Guests;
        var unsent = index.Unsent(row.Remote);
        return unsent.Count == 0 ? read.Guests
            : [.. read.Guests.Select(guest => guest.Email is { } email && unsent.TryGetValue(email, out var why) && !guest.Organizer ? guest with { Unsent = why } : guest)];
    }

    /// <summary>What the schedule knows an event by: for one that repeats, at one of its times, or its first when that isn't said.</summary>
    internal static string IdOf(StoredEvent row, EventTime? at, DateTimeZone viewer) =>
        row.Read.Main is { Repeats: true }
            ? $"{row.Id}-{Name(at ?? First(row.Read, viewer) ?? throw Missing())}" : row.Id.ToString(CultureInfo.InvariantCulture);

    /// <summary>A visible time of a repeating event, even if every unmodified occurrence has been deleted.</summary>
    private static EventTime? First(ReadSeries series, DateTimeZone viewer)
    {
        var from = series.Main!.Start.ToInstant(viewer) - NodaTime.Duration.FromDays(1);
        // A little at first, which is nearly always enough, and then as far as anything can be: every 99 years is a way to repeat.
        var last = Instant.FromUtc(CalendarRepeats.LastYear, 1, 1, 0, 0);
        for (var days = 32; from < last; days *= 4)
        {
            var to = from + NodaTime.Duration.FromDays(days);
            if (CalendarRepeats.Between(series, from, Instant.Min(to, last), viewer).FirstOrDefault()?.Original is { } first) return first;
            if (to >= last) break;
        }
        return series.Changed.FirstOrDefault(each => !each.Cancelled)?.Original;
    }

    /// <summary>The event an id is of, and which time of it, or that there's none any more.</summary>
    internal static (StoredEvent Row, ReadSeries Series, Happening Happening) Find(CalendarIndex index, string id, DateTimeZone viewer)
    {
        var parts = id.Split('-', 2);
        if (!long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number)) throw Missing();
        var (row, series) = Whole(index, index.Event(number) ?? throw Missing());
        Happening? happening;
        if (parts.Length == 2) happening = Named(parts[1]) is { } original ? CalendarRepeats.Find(series, original, viewer) : null;
        else happening = series.Main is { Repeats: false, Cancelled: false } main
            ? CalendarRepeats.Between(series with { Changed = [] }, main.Start.ToInstant(viewer),
                main.Start.ToInstant(viewer) + NodaTime.Duration.FromMilliseconds(1), viewer).FirstOrDefault()
            : null;
        return (row, series, happening ?? throw Missing());
    }

    /// <summary>
    /// Whether an event is one the person was asked to, rather than one of their own, in a calendar of theirs that can be
    /// written to. In somebody else's calendar, shared with them, the answer is that somebody's to give.
    /// </summary>
    internal static bool CanAnswer(StoredCalendar calendar, ReadEvent read) => read.Guests.Any(guest => guest is { Self: true, Organizer: false })
        // In their own, only an invitation from somebody else at home, whose answer goes to them.
        && (calendar.Account == CalendarAccount.OwnId ? read.Inviter is not null : calendar is { Owned: true, Writable: true });

    public CalendarChanges Changes(long? since)
    {
        using var index = store.Open();
        var cursor = index.Cursor();
        if (since is not { } after) return new CalendarChanges(cursor, [], false);
        // Further on than the copy has got: it was put back from a backup.
        return after > cursor ? new CalendarChanges(cursor, [], true) : new CalendarChanges(cursor, index.ChangedSince(after), false);
    }

    /// <summary>
    /// A row as the event it's part of: one time of a repeating event that Google keeps apart belongs to that event,
    /// if the person has it, and the event has every such time.
    /// </summary>
    internal static (StoredEvent Row, ReadSeries Series) Whole(CalendarIndex index, StoredEvent stored)
    {
        var row = stored.Series is { } of && index.Event(stored.Calendar, of) is { Read.Main: not null } main ? main : stored;
        if (row.Read.Main is not { Repeats: true }) return (row, row.Read);
        var changed = index.ChangedTimes(row.Calendar, row.Remote).SelectMany(time => time.Read.Changed).ToList();
        return (row, changed.Count == 0 ? row.Read : row.Read with { Changed = [.. row.Read.Changed, .. changed] });
    }

    private static CalendarEventView View(StoredEvent row, ReadSeries series, Happening happening, bool booking)
    {
        var read = happening.Event;
        return new CalendarEventView(
            happening.Original is { } original ? $"{row.Id}-{Name(original)}" : row.Id.ToString(CultureInfo.InvariantCulture),
            row.Calendar, read.Title, happening.Start.Day, Said(happening.Start, happening.From), Said(happening.End, happening.To),
            happening.Start.Zone, read.Location, read.Busy && read.Answer != CalendarAnswers.Declined, read.Tentative, read.Answer,
            happening.Original is not null || series.Main is { Repeats: true }, booking, read.Video);
    }

    internal static string Said(EventTime time, Instant moment) => time.Day
        ? time.At.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        : InstantPattern.ExtendedIso.Format(moment);

    /// <summary>When a repeating event's rules put one of its times, as its id has it: a day, a moment in UTC, or a time on any clock.</summary>
    internal static string Name(EventTime original)
    {
        if (original.Day) return original.At.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return original.Zone is null
            ? original.At.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture)
            : original.ToInstant(DateTimeZone.Utc).ToDateTimeUtc().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
    }

    private static EventTime? Named(string name)
    {
        static bool Is(string text, string format, out DateTime at) =>
            DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out at)
            && at.Year is >= CalendarRepeats.FirstYear and <= CalendarRepeats.LastYear;
        if (Is(name, "yyyyMMdd", out var day)) return new EventTime(day, true, null);
        if (Is(name, "yyyyMMdd'T'HHmmss", out var floating)) return new EventTime(floating, false, null);
        return name.EndsWith('Z') && Is(name[..^1], "yyyyMMdd'T'HHmmss", out var at) ? new EventTime(at, false, CalendarZones.Utc) : null;
    }

    internal static DateTimeZone Viewer(string? zone) => string.IsNullOrWhiteSpace(zone)
        ? DateTimeZone.Utc
        : CalendarZones.Find(CalendarZones.Named(zone)) ?? throw new LibraryException($"Uncloud doesn’t know a time zone called {zone}.", "invalid");

    private static Instant When(string? text, DateTimeZone viewer)
    {
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && Sane(day.Year))
            return viewer.AtStartOfDay(LocalDate.FromDateOnly(day)).ToInstant();
        // With its offset: a moment that doesn't say could be the host's, which is nobody's.
        if (OffsetDateTimePattern.ExtendedIso.Parse(text ?? "") is { Success: true, Value: var moment } && Sane(moment.Year)) return moment.ToInstant();
        throw new LibraryException("Give from and to as days, such as 2026-12-14, or as moments, such as 2026-12-14T09:00:00Z.", "invalid");

        static bool Sane(int year) => year is > CalendarRepeats.FirstYear and < CalendarRepeats.LastYear;
    }

    internal static LibraryException Missing() => new("That event isn’t here any more.", "not_found");

    private static readonly string[] Kept =
        ["a", "b", "i", "u", "s", "strong", "em", "br", "p", "div", "span", "ul", "ol", "li", "blockquote", "pre", "code", "h1", "h2", "h3", "h4", "h5", "h6"];

    /// <summary>Notes that are words and nothing else, as they are in the person's own calendar: what looks like HTML there is what they typed.</summary>
    private static CalendarNotes Plain(string notes) => new(MailHtml.FromText(notes).Replace("\r\n", "\n").Replace("\n", "<br>"), notes);

    /// <summary>
    /// An event's notes, which somebody else may have written: as words, and as HTML with nothing in it but words, how
    /// they're set out, and links to the web. Google's can be HTML, or words with a little of it among them.
    /// </summary>
    internal static CalendarNotes Notes(string notes)
    {
        if (!Markup().IsMatch(notes)) return Plain(notes);
        // Lines in it are lines, unless it says where they end itself.
        var html = LineEnds().IsMatch(notes) ? notes : notes.Replace("\r\n", "\n").Replace("\n", "<br>");
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        foreach (var tag in Kept) sanitizer.AllowedTags.Add(tag);
        sanitizer.AllowedAttributes.Clear();
        sanitizer.AllowedAttributes.Add("href");
        sanitizer.AllowedCssProperties.Clear();
        sanitizer.AllowedSchemes.Clear();
        foreach (var scheme in new[] { "http", "https", "mailto", "tel" }) sanitizer.AllowedSchemes.Add(scheme);
        // What's inside something not kept is words all the same, but for a script's or a style's.
        sanitizer.KeepChildNodes = true;
        // Nothing relative, which would lead into the host.
        sanitizer.FilterUrl += (_, e) =>
        {
            if (!Uri.TryCreate(e.OriginalUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mailto" or "tel"))
                e.SanitizedUrl = null;
        };
        sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is not IHtmlAnchorElement anchor || !anchor.HasAttribute("href")) return;
            anchor.SetAttribute("target", "_blank");
            anchor.SetAttribute("rel", "noopener noreferrer");
        };
        return new CalendarNotes(sanitizer.Sanitize(Scripts().Replace(html, "")), MailText.LinesFromHtml(html) ?? "");
    }

    [GeneratedRegex(@"(?:\s|<br\s*/?>)*" + BookingService.ManageWords + @" (?:<a\b[^>]*>)?https?://[^\s<]+/book/manage/[A-Za-z0-9_-]{43}(?:</a>)?", RegexOptions.IgnoreCase)]
    private static partial Regex BookersLink();

    [GeneratedRegex(@"</?(a|b|i|u|s|strong|em|br|p|div|span|ul|ol|li|blockquote|pre|code|h[1-6]|table|tr|td|tbody|font|html|html-blob|body|img|style|script)\b[^>]*>",
        RegexOptions.IgnoreCase)]
    private static partial Regex Markup();

    [GeneratedRegex(@"<(br|p|div|li|tr)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LineEnds();

    [GeneratedRegex(@"<(script|style|head|title)\b[^>]*>.*?(</\1\s*>|$)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Scripts();
}
