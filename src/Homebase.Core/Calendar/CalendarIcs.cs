using System.Globalization;
using System.Text;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>A meeting to put in somebody's calendar, with the person it's with as its guest.</summary>
/// <param name="Id">What Uncloud knows it by at the provider, chosen here so it can be found again: 32 lower-case hex digits.</param>
/// <param name="Zone">The time zone its times were offered in.</param>
/// <param name="Notes">As words, a line each; somebody outside the house may have written some of them.</param>
/// <param name="Meet">Whether Google is asked to make a Meet for it.</param>
/// <param name="GuestEmail">Null for a block, which has nobody in it.</param>
/// <param name="Others">Whoever else is asked to it, by their addresses.</param>
internal sealed record NewMeeting(string Id, string Title, Instant Start, Instant End, string Zone, string Notes, string? Location, bool Meet,
    string? Organizer, string GuestName, string? GuestEmail, IReadOnlyList<string> Others)
{
    /// <summary>
    /// The time of a meeting that's in another calendar, blocked out: what the meeting is called, marked private, with
    /// nobody asked to it and no reminder of its own.
    /// </summary>
    public static NewMeeting Block(string id, string title, Instant start, Instant end, string zone) => new(id, title, start, end, zone, "", null, false, null, "", null, []);

    public bool IsBlock => GuestEmail is null;
}

/// <summary>
/// Writing iCalendar (docs/calendar.md, Booking and Answering invitations). An event already there is changed by its
/// lines: only those that say what's changing are, and everything else a provider or somebody's other app keeps in it
/// goes back as it came.
/// </summary>
internal static class CalendarIcs
{
    private sealed record Line(string Text, string Raw);

    /// <summary>One event of a file: where its lines are, its own apart from any alarm's inside it.</summary>
    private sealed record Component(int From, int To, IReadOnlyList<int> Own);

    /// <summary>
    /// An event of the person's own calendar, whole, with every time of it that was changed beside it. Nothing but Uncloud
    /// has written to one, so it's written afresh each time rather than changed by its lines.
    /// </summary>
    public static string Own(string id, ReadSeries series, DateTimeOffset now) => File(null, [.. series.All.Select(each => Lines(id, each, now, false))]);

    /// <summary>
    /// An event of the person's own calendar as its guests are sent it: invited to (<c>REQUEST</c>), or told it's off
    /// (<c>CANCEL</c>). It's what's in the calendar, but for anything that's only the person's own: their reminders, and
    /// what Uncloud keeps in it for itself. Its times' zones go with it, so a calendar that doesn't know them by name can
    /// still put each time of a repeating one where it is.
    /// </summary>
    public static string Invitation(string id, ReadSeries series, string method, DateTimeOffset now)
    {
        var zones = series.All.SelectMany(each => (string?[])[each.Start.Zone, each.End.Zone, each.Original?.Zone])
            .OfType<string>().Where(zone => zone != CalendarZones.Utc).Distinct(StringComparer.Ordinal).ToList();
        return File(method, [.. series.All.Select(each => Lines(id, each, now, true))], zones);
    }

    /// <summary>One event of a file, or one time of it, as the person's calendar keeps it or as its guests are sent it.</summary>
    private static IEnumerable<string> Lines(string id, ReadEvent each, DateTimeOffset now, bool sent) => sent
        ? Lines(id, each with { Reminders = [], Inviter = null, Guests = [.. each.Guests.Select(guest => guest with { Self = false, User = null, Answered = 0 })] }, now, false)
            .Where(line => !line.StartsWith("X-UNCLOUD-", StringComparison.Ordinal))
        : (IEnumerable<string>)
    [
        $"UID:{id}",
        $"DTSTAMP:{Utc(now)}",
        .. each.Original is { } original ? [Timed("RECURRENCE-ID", original)] : (string[])[],
        Timed("DTSTART", each.Start),
        Timed("DTEND", each.End),
        .. each.Title is { } title ? [$"SUMMARY:{Escape(title)}"] : (string[])[],
        .. each.Location is { } location ? [$"LOCATION:{Escape(location)}"] : (string[])[],
        .. each.Notes is { } notes ? [$"DESCRIPTION:{Escape(notes)}"] : (string[])[],
        .. each.Link is { } link ? [$"URL:{link}"] : (string[])[],
        .. each.Video is { } video ? [$"CONFERENCE;VALUE=URI;FEATURE=VIDEO:{video}"] : (string[])[],
        .. each.Guests.Where(guest => guest.Organizer).Take(1).Select(guest => $"ORGANIZER{Named(guest.Name)}{Whose(guest)}:{Who(guest)}"),
        .. each.Guests.Select(guest => $"ATTENDEE{Named(guest.Name)};ROLE={(guest.Optional ? "OPT" : "REQ")}-PARTICIPANT;PARTSTAT=" +
            $"{(guest.Answer == CalendarAnswers.None ? "NEEDS-ACTION" : guest.Answer.ToUpperInvariant())}" +
            $"{(guest.Answer == CalendarAnswers.None && !guest.Organizer ? ";RSVP=TRUE" : "")}{Whose(guest)}" +
            $"{(guest.Answered > 0 ? FormattableString.Invariant($";{AnsweredAt}={guest.Answered}") : "")}{(guest.Self ? $";{Self}=TRUE" : "")}:{Who(guest)}"),
        .. each.Sequence > 0 ? [FormattableString.Invariant($"SEQUENCE:{each.Sequence}")] : (string[])[],
        .. each.Inviter is { } inviter ? [$"{Inviter}:{inviter}"] : (string[])[],
        .. each.Rules.Select(rule => $"RRULE:{rule}"),
        .. each.Also.Select(time => Timed("RDATE", time)),
        .. each.Except.Select(time => Timed("EXDATE", time)),
        each.Cancelled ? "STATUS:CANCELLED" : each.Tentative ? "STATUS:TENTATIVE" : "STATUS:CONFIRMED",
        each.Busy ? "TRANSP:OPAQUE" : "TRANSP:TRANSPARENT",
        .. each.Reminders.Count > 0 ? [$"{Since}:{Utc(Instant.FromUnixTimeSeconds(each.Saved))}"] : (string[])[],
        .. Alarms(each.Reminders, each.Title),
    ];

    /// <summary>An event's reminders, each an alarm inside it, as every calendar has them.</summary>
    private static IEnumerable<string> Alarms(IReadOnlyList<int> reminders, string? title) => reminders.SelectMany(minutes => (string[])
    [
        "BEGIN:VALARM",
        "ACTION:DISPLAY",
        $"DESCRIPTION:{Escape(title ?? "Reminder")}",
        FormattableString.Invariant($"TRIGGER:{(minutes > 0 ? "-" : "")}PT{Math.Abs(minutes)}M"),
        "END:VALARM",
    ]);

    /// <summary>What says which guest is the person, in an event of their own calendar that had guests where it was before.</summary>
    internal const string Self = "X-UNCLOUD-SELF";

    /// <summary>Who somebody at home is here, beside them among an event's guests.</summary>
    internal const string User = "X-UNCLOUD-USER";

    /// <summary>When a guest's answer was had, beside them.</summary>
    internal const string AnsweredAt = "X-UNCLOUD-ANSWERED";

    /// <summary>Who at home an invitation kept in the person's own calendar is from.</summary>
    internal const string Inviter = "X-UNCLOUD-INVITER";

    /// <summary>Who at home a guest or the organizer is, written beside them.</summary>
    private static string Whose(CalendarGuest guest) => guest.User is { } user && CalendarAccount.IsId(user) ? $";{User}={user}" : "";

    /// <summary>What says since when an event of the person's own calendar has reminded them as it does (<see cref="ReadEvent.Saved"/>).</summary>
    internal const string Since = "X-UNCLOUD-REMINDS-SINCE";

    /// <summary>A guest's address, or for one whose calendar didn't say, that there's none.</summary>
    /// <remarks>
    /// Always an address, as calendars read nothing else of a guest: one on a domain that can never be anybody's, for
    /// somebody with none (and for somebody at home, who they are here), which is read back as none.
    /// </remarks>
    private static string Who(CalendarGuest guest) =>
        guest.Email is { } email && !email.Any(letter => char.IsControl(letter) || char.IsWhiteSpace(letter)) ? $"mailto:{email}"
        : guest.User is { } user && CalendarAccount.IsId(user) ? $"mailto:{user}@{Nowhere}" : $"mailto:nobody@{Nowhere}";

    /// <summary>The domain of the addresses of guests who have none: <c>.invalid</c> is never anybody's (RFC 2606).</summary>
    internal const string Nowhere = "uncloud.invalid";

    /// <summary>A line with a time: a day, a moment in UTC, or a time on somewhere's clock, or on everybody's.</summary>
    private static string Timed(string name, EventTime time) =>
        time.Day ? $"{name};VALUE=DATE:{time.At.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}"
        // The second of two times the same on the clock can only be told from the first as a moment.
        : time.Zone == CalendarZones.Utc || time.OffsetSeconds is not null ? $"{name}:{Utc(time.ToInstant(DateTimeZone.Utc))}"
        : $"{name}{(time.Zone is { } zone ? $";TZID={zone}" : "")}:{time.At.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture)}";

    /// <summary>A new file with one meeting in it, for a server to send the invitation to its guests from, or with one block.</summary>
    /// <param name="organizer">
    /// The person's address at their provider, or null in their own calendar, which asks nobody: whoever booked it is coming.
    /// </param>
    /// <param name="reminders">How long before it the person is reminded of it, in their own calendar. Another's provider has its own way.</param>
    public static string Meeting(NewMeeting meeting, string? organizer, DateTimeOffset now, IReadOnlyList<int>? reminders = null) => File(null,
    [
        $"UID:{meeting.Id}",
        $"DTSTAMP:{Utc(now)}",
        $"CREATED:{Utc(now)}",
        $"DTSTART:{Utc(meeting.Start)}",
        $"DTEND:{Utc(meeting.End)}",
        "SEQUENCE:0",
        $"SUMMARY:{Escape(meeting.Title)}",
        .. meeting.Location is { } location ? [$"LOCATION:{Escape(location)}"] : (string[])[],
        .. meeting.IsBlock ? ["CLASS:PRIVATE"] : (string[])[$"DESCRIPTION:{Escape(meeting.Notes)}"],
        "STATUS:CONFIRMED",
        "TRANSP:OPAQUE",
        .. meeting.IsBlock || organizer is null ? [] : (string[])
        [
            $"ORGANIZER{Named(meeting.Organizer)}:mailto:{organizer}",
            $"ATTENDEE{Named(meeting.Organizer)};CUTYPE=INDIVIDUAL;ROLE=CHAIR;PARTSTAT=ACCEPTED:mailto:{organizer}",
        ],
        .. meeting.IsBlock ? [] : (string[])
        [
            $"ATTENDEE{Named(meeting.GuestName)};CUTYPE=INDIVIDUAL;ROLE=REQ-PARTICIPANT;{(organizer is null ? "PARTSTAT=ACCEPTED" : "PARTSTAT=NEEDS-ACTION;RSVP=TRUE")}:mailto:{meeting.GuestEmail}",
            .. meeting.Others.Select(email => $"ATTENDEE;CUTYPE=INDIVIDUAL;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:{email}"),
        ],
        .. meeting.IsBlock ? [] : Alarms(reminders ?? [], meeting.Title),
    ]);

    /// <summary>A meeting as a file for the booker to open in whatever calendar they use: theirs alone, with nobody to answer.</summary>
    public static string ToKeep(string id, string title, Instant start, Instant end, string? location, string notes, bool cancelled, DateTimeOffset now) => File("PUBLISH",
    [
        $"UID:{id}",
        $"DTSTAMP:{Utc(now)}",
        $"DTSTART:{Utc(start)}",
        $"DTEND:{Utc(end)}",
        $"SUMMARY:{Escape(title)}",
        .. location is not null ? [$"LOCATION:{Escape(location)}"] : (string[])[],
        $"DESCRIPTION:{Escape(notes)}",
        cancelled ? "STATUS:CANCELLED" : "STATUS:CONFIRMED",
    ]);

    private static string File(string? method, IEnumerable<string> lines) => File(method, [lines]);

    private static string File(string? method, IReadOnlyList<IEnumerable<string>> events, IReadOnlyList<string>? zones = null)
    {
        var file = new StringBuilder("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Uncloud//Calendar//EN\r\nCALSCALE:GREGORIAN\r\n");
        if (method is not null) file.Append("METHOD:").Append(method).Append("\r\n");
        foreach (var zone in zones ?? []) file.Append(Zone(zone));
        foreach (var lines in events)
        {
            file.Append("BEGIN:VEVENT\r\n");
            foreach (var line in lines) file.Append(Fold(line));
            file.Append("END:VEVENT\r\n");
        }
        return file.Append("END:VCALENDAR\r\n").ToString();
    }

    /// <summary>
    /// A time zone as a file says what its clocks do: what they do now, which is what a calendar that doesn't know it by its
    /// name needs. Nothing, for one that isn't known.
    /// </summary>
    private static string Zone(string zone)
    {
        if (CalendarZones.Find(zone) is null) return "";
        var calendar = new Ical.Net.Calendar();
        try { calendar.AddTimeZone(Ical.Net.CalendarComponents.VTimeZone.FromDateTimeZone(zone, DateTime.UtcNow.AddYears(-1), false)); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return ""; }
        var text = new Ical.Net.Serialization.CalendarSerializer().SerializeToString(calendar) ?? "";
        var (from, to) = (text.IndexOf("BEGIN:VTIMEZONE", StringComparison.Ordinal), text.IndexOf("END:VTIMEZONE", StringComparison.Ordinal));
        return from < 0 || to < 0 ? "" : text[from..(to + "END:VTIMEZONE".Length)].ReplaceLineEndings("\r\n") + "\r\n";
    }

    /// <summary>
    /// An event with the person's answer in it: to every time of it, or to one of a repeating event's. Null when the file
    /// doesn't have them among its guests, or that time in it.
    /// </summary>
    /// <param name="own">The person's addresses, which say which guest is them.</param>
    /// <param name="only">The one time answered for, as it was read from this same file; null for all of it.</param>
    /// <param name="changed">Whether that time is already kept on its own in the file, having been changed before.</param>
    public static string? Answered(string file, IReadOnlyCollection<string> own, string answer, Happening? only, bool changed, DateTimeOffset now)
    {
        var lines = Lines(file);
        var events = Events(lines);
        var said = answer switch
        {
            CalendarAnswers.Accepted => "ACCEPTED",
            CalendarAnswers.Declined => "DECLINED",
            CalendarAnswers.Tentative => "TENTATIVE",
            _ => throw new ArgumentOutOfRangeException(nameof(answer)),
        };
        if (only is null)
        {
            var any = false;
            foreach (var each in events)
                // A time of it that's kept apart and has been was answered as it was: that isn't to be rewritten.
                if (Find(lines, each, "RECURRENCE-ID") is null || Find(lines, each, "DTSTART") is not { } at || Time(lines[at].Text) is not { } time
                    || time.ToInstant(DateTimeZone.Utc) > Instant.FromDateTimeOffset(now))
                    any |= Answer(lines, each, own, said, now);
            return any ? Text(lines) : null;
        }
        if (only.Original is not { } original) return null;
        if (changed)
            return events.FirstOrDefault(each => Find(lines, each, "RECURRENCE-ID") is { } at && Time(lines[at].Text) is { } time && Same(time, original)) is { } one
                && Answer(lines, one, own, said, now)
                ? Text(lines)
                : null;

        // Its first answer of its own: that time is written beside the event, as it is but for the answer.
        if (events.FirstOrDefault(each => Find(lines, each, "RECURRENCE-ID") is null) is not { } main
            || Find(lines, main, "DTSTART") is not { } begins) return null;
        var apart = new List<Line>();
        for (var at = main.From; at <= main.To; at++)
        {
            var line = lines[at];
            if (!main.Own.Contains(at)) apart.Add(line);
            else if (at == begins)
            {
                if (At(line.Text, only.Start, only.Event.Start.Zone) is not { } start) return null;
                apart.Add(Made("RECURRENCE-ID" + start["DTSTART".Length..]));
                apart.Add(Made(start));
            }
            else if (Is(line.Text, "DTEND"))
            {
                if (At(line.Text, only.End, only.Event.End.Zone) is not { } end) return null;
                apart.Add(Made(end));
            }
            else if (!Is(line.Text, "RRULE") && !Is(line.Text, "RDATE") && !Is(line.Text, "EXDATE") && !Is(line.Text, "EXRULE")) apart.Add(line);
        }
        if (Events(apart) is not [var made] || !Answer(apart, made, own, said, now)) return null;
        lines.InsertRange(main.To + 1, apart);
        return Text(lines);
    }

    /// <summary>The meeting at another time. Null for one made to repeat since, which has no one time to move.</summary>
    /// <param name="asking">Whether its guests are to be asked again, as a provider does; in the person's own calendar nobody is.</param>
    public static string? Moved(string file, Instant start, Instant end, bool asking, DateTimeOffset now)
    {
        var lines = Lines(file);
        if (Events(lines) is not [var only] || Find(lines, only, "DTSTART") is not { } begins || Find(lines, only, "RRULE") is not null
            || Find(lines, only, "RDATE") is not null) return null;
        var organizer = Find(lines, only, "ORGANIZER") is { } by ? Who(lines[by].Text) : null;
        var kept = new List<Line>();
        var (sequence, place) = (0, 0);
        for (var at = 0; at < lines.Count; at++)
        {
            var line = lines[at];
            if (!only.Own.Contains(at)) kept.Add(line);
            else if (at == begins)
            {
                place = kept.Count;
                kept.Add(Made($"DTSTART:{Utc(start)}"));
                kept.Add(Made($"DTEND:{Utc(end)}"));
            }
            else if (Is(line.Text, "DTEND") || Is(line.Text, "DURATION")) { }
            else if (Is(line.Text, "SEQUENCE")) _ = int.TryParse(CalendarText.Value(line.Text, "SEQUENCE"), NumberStyles.None, CultureInfo.InvariantCulture, out sequence);
            else if (asking && Is(line.Text, "ATTENDEE") && Who(line.Text) is { } guest && !guest.Equals(organizer, StringComparison.OrdinalIgnoreCase))
                kept.Add(Made(With(With(line.Text, "PARTSTAT", "NEEDS-ACTION"), "RSVP", "TRUE")));
            else kept.Add(Stamp(line, now) ?? line);
        }
        // Higher each time it's moved, which is how the booker's calendar knows this one from the last.
        kept.Insert(place, Made(FormattableString.Invariant($"SEQUENCE:{sequence + 1}")));
        return Text(kept);
    }

    private static bool Answer(List<Line> lines, Component each, IReadOnlyCollection<string> own, string said, DateTimeOffset now)
    {
        var any = false;
        foreach (var at in each.Own)
            if (Is(lines[at].Text, "ATTENDEE") && Who(lines[at].Text) is { } guest && own.Contains(guest, StringComparer.OrdinalIgnoreCase))
            {
                lines[at] = Made(With(lines[at].Text, "PARTSTAT", said));
                any = true;
            }
        if (any)
            foreach (var at in each.Own) lines[at] = Stamp(lines[at], now) ?? lines[at];
        return any;
    }

    /// <summary>A line that says when the event was last written, saying now; null for any other.</summary>
    private static Line? Stamp(Line line, DateTimeOffset now) =>
        Is(line.Text, "DTSTAMP") ? Made($"DTSTAMP:{Utc(now)}") : Is(line.Text, "LAST-MODIFIED") ? Made($"LAST-MODIFIED:{Utc(now)}") : null;

    private static List<Line> Lines(string file) => [.. CalendarText.Unfolded(file).Select(line => new Line(line.Text, line.Raw))];

    private static string Text(IEnumerable<Line> lines) => string.Concat(lines.Select(line => line.Raw));

    private static List<Component> Events(List<Line> lines)
    {
        var events = new List<Component>();
        for (var at = 0; at < lines.Count; at++)
        {
            if (!CalendarText.Is(lines[at].Text, "BEGIN", "VEVENT")) continue;
            var (from, depth, own) = (at, 0, new List<int>());
            for (; at < lines.Count; at++)
            {
                var text = lines[at].Text;
                if (text.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase)) depth++;
                else if (text.StartsWith("END:", StringComparison.OrdinalIgnoreCase)) depth--;
                else if (depth == 1) own.Add(at);
                if (depth == 0) break;
            }
            if (at < lines.Count) events.Add(new Component(from, at, own));
        }
        return events;
    }

    private static int? Find(List<Line> lines, Component each, string name)
    {
        foreach (var at in each.Own)
            if (Is(lines[at].Text, name)) return at;
        return null;
    }

    private static bool Is(string line, string name) => CalendarText.Value(line, name) is not null;

    /// <summary>
    /// The same line for another time, written the way it was: a day, a moment in UTC, or a time on a clock, which is the
    /// clock the line names whichever one the time was given on. Null when there's no saying what that clock says.
    /// </summary>
    /// <param name="zone">The zone the line's own time was read as being in.</param>
    private static string? At(string line, EventTime time, string? zone)
    {
        var colon = CalendarText.Colon(line);
        if (!time.Day && !line.TrimEnd().EndsWith('Z') && time.Zone != zone)
        {
            if (zone is null || time.Zone is null) return null;
            time = EventTime.From(time.ToInstant(DateTimeZone.Utc), zone, DateTimeZone.Utc);
        }
        var value = time.Day
            ? time.At.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
            : line.TrimEnd().EndsWith('Z')
                ? Utc(time.ToInstant(DateTimeZone.Utc))
                : time.At.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        return line[..(colon + 1)] + value;
    }

    /// <summary>The time a line gives, its zone by the name everybody knows it by; null for one that can't be read.</summary>
    private static EventTime? Time(string line)
    {
        var value = line[(CalendarText.Colon(line) + 1)..].Trim();
        if (DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return new EventTime(day, true, null);
        var utc = value.EndsWith('Z');
        return DateTime.TryParseExact(utc ? value[..^1] : value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? new EventTime(at, false, utc ? CalendarZones.Utc : CalendarZones.Named(CalendarText.Zone(line)))
            : null;
    }

    /// <summary>Whether two are one time. One whose zone only its own file knows is known by what its clock says.</summary>
    private static bool Same(EventTime one, EventTime other) => one.Day || other.Day
        ? one.At.Date == other.At.Date
        : one.Zone is null || other.Zone is null ? one.At == other.At : one.ToInstant(DateTimeZone.Utc) == other.ToInstant(DateTimeZone.Utc);

    /// <summary>
    /// The address of a guest or the organizer, from its mailto:, or from beside it for a server that names its own
    /// people by where they are on it, as iCloud does.
    /// </summary>
    internal static string? Who(string line)
    {
        var value = line[(CalendarText.Colon(line) + 1)..].Trim();
        if (value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) value = Uri.UnescapeDataString(value[7..].Split('?')[0]).Trim();
        if (value.Contains('@')) return value;
        return Parameters(line).FirstOrDefault(each => each.Name.Equals("EMAIL", StringComparison.OrdinalIgnoreCase)).Value?.Trim('"');
    }

    /// <summary>The line with one of its parameters set, where it was or after the rest.</summary>
    private static string With(string line, string name, string value)
    {
        var colon = CalendarText.Colon(line);
        var parameters = Parameters(line);
        var at = parameters.FindIndex(each => each.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (at >= 0) parameters[at] = (name, value);
        else parameters.Add((name, value));
        var starts = line.IndexOf(';') is var semicolon and >= 0 && semicolon < colon ? semicolon : colon;
        return line[..starts] + string.Concat(parameters.Select(each => $";{each.Name}={each.Value}")) + line[colon..];
    }

    /// <summary>A line's parameters, each with its value as it's written, quotes and all.</summary>
    private static List<(string Name, string Value)> Parameters(string line)
    {
        var found = new List<(string, string)>();
        var colon = CalendarText.Colon(line);
        var (quoted, from) = (false, -1);
        for (var at = 0; at <= colon; at++)
        {
            if (line[at] == '"') quoted = !quoted;
            if (at != colon && (quoted || line[at] != ';')) continue;
            if (from >= 0 && line[from..at].Split('=', 2) is [var name, var value]) found.Add((name, value));
            from = at + 1;
        }
        return found;
    }

    private static Line Made(string text) => new(text, Fold(text));

    /// <summary>A line as a file has it: no longer than 75 bytes before it goes on on the next, and never broken inside a character.</summary>
    private static string Fold(string text)
    {
        var folded = new StringBuilder();
        var length = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (length + rune.Utf8SequenceLength > 75)
            {
                folded.Append("\r\n ");
                length = 1;
            }
            folded.Append(rune.ToString());
            length += rune.Utf8SequenceLength;
        }
        return folded.Append("\r\n").ToString();
    }

    private static string Named(string? name) =>
        // Quotes and control characters can't be written in a name at all.
        name is null ? "" : $";CN=\"{new string([.. name.Where(letter => letter != '"' && !char.IsControl(letter))])}\"";

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,")
        .Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\n");

    private static string Utc(DateTimeOffset at) => Utc(Instant.FromDateTimeOffset(at));
    private static string Utc(Instant at) => at.ToDateTimeUtc().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
}
