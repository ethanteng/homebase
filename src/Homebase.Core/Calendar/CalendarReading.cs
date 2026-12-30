using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>
/// Reads what providers send into the events the schedule shows: iCalendar, as CalDAV and links give it, and Google's
/// own JSON. An event that can't be read is null, kept as it came for an Uncloud that reads better, and costs nobody
/// the rest of their calendar.
/// </summary>
internal static partial class CalendarReading
{
    /// <summary>Raised when events are read differently, so copies from before are read again from what was sent.</summary>
    public const int Version = 7;

    public const string Ics = "ics";
    public const string Google = "google";

    /// <param name="own">The person's addresses at the provider, which say which guest is them.</param>
    /// <param name="zone">The calendar's own time zone, for a time whose zone nobody knows.</param>
    public static ReadSeries? Read(string format, string body, IReadOnlyCollection<string> own, string? zone)
    {
        try
        {
            return format == Google ? FromGoogle(body, zone) : FromIcs(body, own, zone);
        }
        // Whatever somebody else's software wrote, and however Ical.Net takes it, it's this one event that can't be read.
        catch (Exception error) when (error is not (OutOfMemoryException or LibraryException))
        {
            return null;
        }
    }

    /// <summary>What every calendar that has an event calls it, or nothing when it isn't said.</summary>
    public static string Uid(string format, string body)
    {
        if (format == Google)
            // Every time of a repeating event has its name, so one that's kept on its own goes by the id that's only its.
            return GoogleApi.Json(body) is { ValueKind: JsonValueKind.Object } json
                ? (Text(json, "recurringEventId") is null ? Text(json, "iCalUID") : null) ?? Text(json, "id") ?? ""
                : "";
        string? name = null, time = null, first = null;
        var depth = 0;
        foreach (var (line, _) in CalendarText.Unfolded(body))
        {
            if (CalendarText.Is(line, "BEGIN", "VEVENT")) (depth, time) = (1, null);
            else if (depth > 0 && line.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase)) depth++;
            else if (depth > 0 && line.StartsWith("END:", StringComparison.OrdinalIgnoreCase))
            {
                if (--depth > 0) continue;
                // The event itself, which every changed time of it here is part of.
                if (time is null) return name ?? "";
                first ??= time;
            }
            else if (depth == 1)
            {
                name ??= CalendarText.Value(line, "UID")?.Trim();
                time ??= CalendarText.Value(line, "RECURRENCE-ID")?.Trim();
            }
        }
        // Only some times of somebody else's series, which goes by the same name: it's those that this is.
        return name is null ? "" : first is null ? name : $"{name}#{first}";
    }

    private static ReadSeries? FromIcs(string body, IReadOnlyCollection<string> own, string? zone)
    {
        Ical.Net.Calendar? calendar;
        var unclear = false;
        try { calendar = Ical.Net.Calendar.Load(body); }
        // A rule that isn't one, which Ical.Net won't have the rest of the file for: the event is still when it starts.
        catch (Exception error) when (error is not OutOfMemoryException && Rules().IsMatch(body))
        {
            calendar = Ical.Net.Calendar.Load(Rules().Replace(body, ""));
            unclear = true;
        }
        if (calendar is null) return null;
        var zones = new Zones(calendar, zone);
        ReadEvent? main = null;
        var changed = new List<ReadEvent>();
        foreach (var each in calendar.Events)
        {
            if (Event(each, own, zones) is not { } read) continue;
            if (read.Original is not null) changed.Add(read);
            else main ??= read with { Unclear = unclear || read.Unclear };
        }
        return main is null && changed.Count == 0 ? null : new ReadSeries(main, changed);
    }

    private static ReadEvent? Event(CalendarEvent each, IReadOnlyCollection<string> own, Zones zones)
    {
        if (zones.Time(each.Start) is not { } start) return null;
        EventTime end;
        if (zones.Time(each.DtEnd) is { } said && said.Day == start.Day) end = said;
        else if (each.Duration is { } lasts)
        {
            // Days are the clock's, so they're added to it; hours are hours.
            var days = lasts.Sign * ((lasts.Weeks ?? 0) * 7 + (lasts.Days ?? 0));
            var time = lasts.Sign * new TimeSpan(lasts.Hours ?? 0, lasts.Minutes ?? 0, lasts.Seconds ?? 0);
            var later = start with { At = start.At.AddDays(days) };
            end = start.Day || time == TimeSpan.Zero
                ? later
                : EventTime.From(later.ToInstant(DateTimeZone.Utc) + NodaTime.Duration.FromTimeSpan(time), start.Zone, DateTimeZone.Utc);
        }
        else end = start.Day ? start with { At = start.At.AddDays(1) } : start;

        var organizer = Address(each.Organizer?.Value, each.Organizer);
        var organizing = each.Organizer?.Parameters.Get(CalendarIcs.User);
        bool IsOwn(string? address) => address is not null && own.Contains(address, StringComparer.OrdinalIgnoreCase);
        // From their lines: Ical.Net's own list of them can't be read at all when one of them isn't an address it knows.
        var attendees = each.Properties.AllOf("ATTENDEE").SelectMany(property => property.Values ?? []).OfType<Attendee>().ToList();
        var guests = attendees.Select(guest =>
        {
            var email = Address(guest.Value, guest);
            var user = guest.Parameters.Get(CalendarIcs.User);
            return new CalendarGuest(Blank(guest.CommonName) is { } name && !name.Equals(email, StringComparison.OrdinalIgnoreCase) ? name : null,
                email, CalendarAnswers.Of(guest.ParticipationStatus),
                (organizer is not null && organizer.Equals(email, StringComparison.OrdinalIgnoreCase)) || (organizing is not null && organizing == user),
                // In the person's own calendar, which has no address of theirs to go by, it's said.
                IsOwn(email) || guest.Parameters.Get(CalendarIcs.Self) is not null,
                string.Equals(guest.Role, "OPT-PARTICIPANT", StringComparison.OrdinalIgnoreCase))
            {
                User = user,
                Answered = long.TryParse(guest.Parameters.Get(CalendarIcs.AnsweredAt), NumberStyles.None, CultureInfo.InvariantCulture, out var answered) ? answered : 0,
            };
        }).ToList();
        if (organizer is not null && guests.Count > 0 && !guests.Any(guest => guest.Organizer))
            guests.Insert(0, new CalendarGuest(Blank(each.Organizer?.CommonName), organizer, CalendarAnswers.Accepted, true, IsOwn(organizer), false));

        var notes = Blank(each.Description);
        var location = Blank(each.Location);
        string? Extra(string name) => Blank(each.Properties.FirstOrDefault(property => property.Name == name)?.Value?.ToString());
        var link = Web(each.Url?.ToString());
        var periods = each.RecurrenceDates.GetAllPeriods().ToList();
        var also = each.RecurrenceDates.GetAllDates().Concat(periods.Select(period => period.StartTime)).Select(zones.Time).ToList();
        var shown = string.Equals(each.Transparency, "OPAQUE", StringComparison.OrdinalIgnoreCase);
        var free = string.Equals(each.Transparency, "TRANSPARENT", StringComparison.OrdinalIgnoreCase);
        var reminders = each.Alarms.Select(Before).OfType<int>().Distinct().Order().ToList();
        return new ReadEvent
        {
            Title = Blank(each.Summary),
            Start = start,
            End = end,
            Cancelled = string.Equals(each.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase),
            Tentative = string.Equals(each.Status, "TENTATIVE", StringComparison.OrdinalIgnoreCase),
            // A whole day counts only when it's said to: a birthday or somebody's holiday usually says nothing.
            Busy = start.Day ? shown : !free,
            Answer = guests.FirstOrDefault(guest => guest.Self) is { } me ? me.Organizer ? CalendarAnswers.Accepted : me.Answer : null,
            Location = location,
            Notes = notes,
            Link = link,
            Video = CalendarVideo.Find(Extra("CONFERENCE"), Extra("X-GOOGLE-CONFERENCE"), Extra("X-MICROSOFT-SKYPETEAMSMEETINGURL"),
                location, link, notes),
            Guests = guests,
            Rules = [.. each.Properties.AllOf("RRULE").Select(rule => rule.Value?.ToString()).OfType<string>()],
            Also = [.. also.OfType<EventTime>().Where(time => time.Day == start.Day)],
            // A day, for an event at a time, doesn't say when that day it is.
            // A recurrence period can end at a different time than the duration we use for a listed start.
            Unclear = periods.Count > 0 || also.Any(time => time?.Day != start.Day),
            Except = [.. each.ExceptionDates.GetAllDates().Select(zones.Time).OfType<EventTime>()],
            Original = zones.Time(each.RecurrenceIdentifier?.StartTime),
            Reminders = reminders,
            Sequence = Math.Max(each.Sequence, 0),
            Inviter = Extra(CalendarIcs.Inviter),
            Saved = reminders.Count > 0 && DateTimeOffset.TryParseExact(Extra(CalendarIcs.Since), "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var since)
                ? since.ToUnixTimeSeconds() : 0,
        };
    }

    /// <summary>How many minutes before its event an alarm is, or null for one that isn't so long before it.</summary>
    private static int? Before(Alarm alarm)
    {
        if (alarm.Trigger is not { IsRelative: true, Duration: { } lasts } trigger || !string.Equals(alarm.Action, "DISPLAY", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trigger.Related, "END", StringComparison.OrdinalIgnoreCase)) return null;
        // Each part of it has the sign of the whole.
        var minutes = -((((lasts.Weeks ?? 0) * 7L + (lasts.Days ?? 0)) * 24 + (lasts.Hours ?? 0)) * 60 + (lasts.Minutes ?? 0));
        return minutes is >= int.MinValue and <= int.MaxValue ? (int)minutes : null;
    }

    private static ReadSeries? FromGoogle(string body, string? zone)
    {
        using var document = JsonDocument.Parse(body);
        var item = document.RootElement;
        var cancelled = Text(item, "status") == "cancelled";
        var original = GoogleTime(item, "originalStartTime", zone);
        if (GoogleTime(item, "start", zone) is not { } start)
        {
            // One time of a repeating event that was called off: all Google says is which.
            return cancelled && original is not null
                ? new ReadSeries(null, [new ReadEvent { Start = original, End = original, Original = original, Cancelled = true }])
                : null;
        }
        var end = GoogleTime(item, "end", zone) is { } said && said.Day == start.Day
            ? said
            : start.Day ? start with { At = start.At.AddDays(1) } : start;

        JsonElement? organizer = item.TryGetProperty("organizer", out var who) && who.ValueKind == JsonValueKind.Object ? who : null;
        var guests = new List<CalendarGuest>();
        if (item.TryGetProperty("attendees", out var attendees) && attendees.ValueKind == JsonValueKind.Array)
            foreach (var guest in attendees.EnumerateArray())
            {
                // A room is where it is, not who's coming.
                if (Flag(guest, "resource")) continue;
                guests.Add(new CalendarGuest(Blank(Text(guest, "displayName")), Text(guest, "email"),
                    CalendarAnswers.Of(Text(guest, "responseStatus")), Flag(guest, "organizer"), Flag(guest, "self"), Flag(guest, "optional")));
            }
        if (organizer is { } asked && guests.Count > 0 && !guests.Any(guest => guest.Organizer))
            guests.Insert(0, new CalendarGuest(Blank(Text(asked, "displayName")), Text(asked, "email"), CalendarAnswers.Accepted, true,
                Flag(asked, "self"), false));

        string? video = null;
        if (item.TryGetProperty("conferenceData", out var conference) && conference.ValueKind == JsonValueKind.Object
            && conference.TryGetProperty("entryPoints", out var entries) && entries.ValueKind == JsonValueKind.Array)
            video = entries.EnumerateArray().Where(entry => Text(entry, "entryPointType") == "video")
                .Select(entry => Web(Text(entry, "uri"))).FirstOrDefault(address => address is not null);
        var notes = Blank(Text(item, "description"));
        var location = Blank(Text(item, "location"));

        var read = new ReadEvent
        {
            Title = Blank(Text(item, "summary")),
            Start = start,
            End = end,
            Cancelled = cancelled,
            Tentative = Text(item, "status") == "tentative",
            Busy = Text(item, "transparency") != "transparent",
            Answer = guests.FirstOrDefault(guest => guest.Self)?.Answer,
            Location = location,
            Notes = notes,
            Link = Web(Text(item, "htmlLink")),
            Video = video ?? Web(Text(item, "hangoutLink")) ?? CalendarVideo.Find(location, notes),
            Guests = guests,
            Original = original,
        };
        if (original is not null) return new ReadSeries(null, [read]);
        if (item.TryGetProperty("recurrence", out var recurrence) && recurrence.ValueKind == JsonValueKind.Array)
        {
            // iCalendar's own lines (RRULE, RDATE and EXDATE), read as they are there.
            var lines = recurrence.EnumerateArray().Select(line => line.ValueKind == JsonValueKind.String ? line.GetString() : null)
                .OfType<string>().Where(line => !line.Contains('\n') && !line.Contains('\r')).ToList();
            var first = start.Day
                ? ";VALUE=DATE:" + start.At.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
                : ":" + start.At.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
            var repeats = FromIcs($"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:repeats\r\nDTSTART{first}\r\n" +
                                  string.Join("\r\n", lines) + "\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n", [], start.Zone ?? zone)?.Main;
            read = repeats is null
                // It repeats all the same, though not in a way that can be read: its changed times still belong to it.
                ? read with { Rules = [.. lines.Where(line => line.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase)).Select(line => line[6..])] }
                : read with
                {
                    Rules = repeats.Rules,
                    // Days for a whole-day event, whichever way they were written.
                    Also = [.. repeats.Also.Select(time => Whole(time, start))],
                    Except = [.. repeats.Except.Select(time => Whole(time, start))],
                    Unclear = repeats.Unclear,
                };
        }
        return new ReadSeries(read, []);
    }

    private static EventTime Whole(EventTime time, EventTime start) =>
        start.Day ? new EventTime(time.At.Date, true, null) : time.Day || time.Zone is not null ? time : time with { Zone = start.Zone };

    private static EventTime? GoogleTime(JsonElement item, string name, string? zone)
    {
        if (!item.TryGetProperty(name, out var time) || time.ValueKind != JsonValueKind.Object) return null;
        if (Text(time, "date") is { } date)
            return DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? Sane(new EventTime(day, true, null))
                : null;
        if (Text(time, "dateTime") is not { } text
            || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment)) return null;
        var where = CalendarZones.Named(Text(time, "timeZone")) ?? CalendarZones.Named(zone) ?? CalendarZones.Utc;
        return moment.Year > CalendarRepeats.LastYear
            ? Sane(new EventTime(moment.DateTime, false, where))
            : Sane(EventTime.From(Instant.FromDateTimeOffset(moment), where, DateTimeZone.Utc));
    }

    /// <summary>
    /// A time in a year an event can be in: null for one before there were any, and the last of them for one later,
    /// which is how some calendars write that something never ends.
    /// </summary>
    private static EventTime? Sane(EventTime time) =>
        time.At.Year < CalendarRepeats.FirstYear ? null
        : time.At.Year > CalendarRepeats.LastYear ? time with { At = new DateTime(CalendarRepeats.LastYear, 1, 1), OffsetSeconds = null }
        : time;

    internal static string? Text(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    internal static bool Flag(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>An address on the web, to open; nothing else is made a link.</summary>
    internal static string? Web(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? uri.AbsoluteUri : null;

    /// <summary>
    /// The email address of a calendar user, from its mailto:, or from beside it for a server that names its own people
    /// by where they are on it, as iCloud does.
    /// </summary>
    private static string? Address(Uri? user, CalendarDataType? said)
    {
        var text = user?.OriginalString ?? "";
        if (text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) text = text[7..];
        text = Uri.UnescapeDataString(text.Split('?')[0]).Trim();
        // One that's nobody's, written for a guest who has no address.
        if (text.EndsWith("@" + CalendarIcs.Nowhere, StringComparison.OrdinalIgnoreCase)) return null;
        if (text.Contains('@')) return text;
        return said?.Parameters.Get("EMAIL")?.Trim('"') is { } email && email.Contains('@') ? email : null;
    }

    /// <summary>The lines of a file that say how an event repeats, folded ones whole.</summary>
    [GeneratedRegex(@"^(RRULE|EXRULE)[:;].*(\r?\n[ \t].*)*\r?\n", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Rules();

    /// <summary>The time zones one file's times are in, as their IANA names.</summary>
    private sealed class Zones(Ical.Net.Calendar calendar, string? fallback)
    {
        private readonly Dictionary<string, string> _known = new(StringComparer.Ordinal);

        public EventTime? Time(CalDateTime? time)
        {
            if (time is null) return null;
            var at = DateTime.SpecifyKind(time.Value, DateTimeKind.Unspecified);
            if (!time.HasTime) return Sane(new EventTime(at.Date, true, null));
            if (time.IsUtc) return Sane(new EventTime(at, false, CalendarZones.Utc));
            return Sane(new EventTime(at, false, time.TzId is { Length: > 0 } id ? Named(id) : null));
        }

        private string Named(string id)
        {
            if (_known.TryGetValue(id, out var known)) return known;
            return _known[id] = CalendarZones.Named(id) ?? Explained(id) ?? CalendarZones.Named(fallback) ?? CalendarZones.Utc;
        }

        /// <summary>A zone the file explains itself, as Exchange does one somebody made up: a place whose clocks do the same.</summary>
        private string? Explained(string id)
        {
            if (calendar.TimeZones.FirstOrDefault(zone => zone.TzId == id) is not { } zone) return null;
            if (CalendarZones.Named(zone.Location) is { } location) return location;
            // The latest of each kind: earlier ones are what the clocks used to do.
            Ical.Net.VTimeZoneInfo? Latest(string name) => zone.TimeZoneInfos.Where(info => info.Name == name && info.OffsetTo is not null)
                .OrderBy(info => info.Start?.Value ?? DateTime.MinValue).LastOrDefault();
            var daylight = Latest("DAYLIGHT");
            if ((Latest("STANDARD") ?? daylight)?.OffsetTo?.Offset is not { } standard) return null;
            return CalendarZones.Like(standard, daylight?.OffsetTo?.Offset, daylight?.RecurrenceRule?.ByMonth.FirstOrDefault() is { } month and > 0
                ? month
                : daylight?.Start?.Value.Month);
        }
    }
}

/// <summary>A video call's address, wherever an event puts it: a property of its own, its location, or somewhere in its notes.</summary>
internal static partial class CalendarVideo
{
    public static string? Find(params string?[] places)
    {
        foreach (var place in places)
        {
            if (place is null) continue;
            foreach (Match match in Call().Matches(place))
            {
                var address = System.Net.WebUtility.HtmlDecode(match.Value).TrimEnd('.', ',', ';', ':', '!', ')', ']', '\'');
                if (CalendarReading.Web(address) is { } found) return found;
            }
        }
        return null;
    }

    // An Uncloud's own call first, wherever it is (docs/calls.md): one tried on its own computer has no TLS.
    [GeneratedRegex(@"https?://[^\s/<>""]+/call/[A-Za-z0-9_-]{22}(?![A-Za-z0-9_-])|https://(?:(?:[a-z0-9-]+\.)*zoom\.us/(?:j|my|w|s)/|meet\.google\.com/[a-z]|teams\.microsoft\.com/(?:l/meetup-join|meet)/|" +
                    @"teams\.live\.com/meet/|(?:[a-z0-9-]+\.)*webex\.com/|facetime\.apple\.com/join|whereby\.com/|meet\.jit\.si/|" +
                    @"meet\.goto\.com/|meet\.proton\.me/)[^\s<>""]*", RegexOptions.IgnoreCase)]
    private static partial Regex Call();
}
