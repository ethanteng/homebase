using System.Text;

namespace Homebase.Core.Calendar;

/// <summary>One event of an iCalendar file: its lines as they came, every changed time of it included.</summary>
/// <param name="Key">What to know it by next time: its UID, or for one without, its place among those.</param>
/// <param name="Text">A whole iCalendar file holding it alone, with the time zones it names that nobody else knows.</param>
internal sealed record IcsPart(string Key, string Text);

/// <summary>A calendar kept by a link, taken apart into its events.</summary>
internal sealed record IcsFeed(string? Name, string? Zone, IReadOnlyList<IcsPart> Events);

/// <summary>
/// iCalendar files as lines, before anything in them is read: a calendar kept by a link is one file of every event, and
/// each is kept on its own, as it was sent. So one event that can't be read costs that event, not the calendar.
/// </summary>
internal static class CalendarText
{
    /// <summary>Takes a calendar apart, or null for something that isn't one, such as a web page.</summary>
    public static IcsFeed? Split(string text)
    {
        var lines = Unfolded(text).ToList();
        if (lines.FindIndex(line => Is(line.Text, "BEGIN", "VCALENDAR")) < 0 || !lines.Any(line => Is(line.Text, "END", "VCALENDAR"))) return null;

        string? name = null, zone = null;
        var zones = new Dictionary<string, string>(StringComparer.Ordinal);
        var events = new Dictionary<string, List<(string Raw, HashSet<string> Zones)>>(StringComparer.Ordinal);
        var order = new List<string>();
        var nameless = 0;
        for (var at = 0; at < lines.Count; at++)
        {
            var line = lines[at].Text;
            if (Is(line, "BEGIN", "VTIMEZONE") && Block(lines, ref at, "VTIMEZONE") is { } block)
            {
                if (block.Lines.Select(inner => Value(inner, "TZID")).FirstOrDefault(value => value is not null) is { } id)
                    zones.TryAdd(id, block.Raw);
            }
            else if (Is(line, "BEGIN", "VEVENT") && Block(lines, ref at, "VEVENT") is { } found)
            {
                string? uid = null;
                var change = false;
                var named = new HashSet<string>(StringComparer.Ordinal);
                var depth = 0;
                foreach (var inner in found.Lines)
                {
                    // An alarm inside an event has lines of its own.
                    if (inner.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase)) depth++;
                    else if (inner.StartsWith("END:", StringComparison.OrdinalIgnoreCase)) depth--;
                    if (depth > 1) continue;
                    uid ??= Value(inner, "UID");
                    change |= Value(inner, "RECURRENCE-ID") is not null;
                    if (Zone(inner) is { } used) named.Add(used);
                }
                var key = string.IsNullOrWhiteSpace(uid) ? $"#{++nameless}" : uid.Trim();
                if (!change)
                {
                    // Two events with one UID aren't one event: calendars that write them mean both.
                    var plain = key;
                    for (var number = 2; events.TryGetValue(key, out var others) && others.Any(other => !Changes(other.Raw)); number++)
                        key = $"{plain}#{number}";
                }
                if (!events.TryGetValue(key, out var parts))
                {
                    events[key] = parts = [];
                    order.Add(key);
                }
                parts.Add((found.Raw, named));
            }
            else
            {
                name ??= Value(line, "X-WR-CALNAME") ?? Value(line, "NAME");
                zone ??= Value(line, "X-WR-TIMEZONE");
            }
        }

        return new IcsFeed(string.IsNullOrWhiteSpace(name) ? null : Unescape(name).Trim(), zone?.Trim(), [.. order.Select(key =>
        {
            var parts = events[key];
            var file = new StringBuilder("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Uncloud//Calendar//EN\r\n");
            foreach (var used in parts.SelectMany(part => part.Zones).Distinct(StringComparer.Ordinal))
                // One everybody knows needs no explaining, and would be most of what's kept.
                if (CalendarZones.Named(used) is null && zones.TryGetValue(used, out var explained)) file.Append(explained);
            foreach (var part in parts) file.Append(part.Raw);
            return new IcsPart(key, file.Append("END:VCALENDAR\r\n").ToString());
        })]);
    }

    /// <summary>
    /// The file without the lines that say only when it was made, which Google writes afresh each time it's asked:
    /// what's the same but for them hasn't changed.
    /// </summary>
    public static string WithoutStamps(string text) => string.Join('\n', Unfolded(text)
        .Select(line => line.Text)
        .Where(line => line.Length > 0 && Value(line, "DTSTAMP") is null));

    private static bool Changes(string raw) => Unfolded(raw).Any(line => Value(line.Text, "RECURRENCE-ID") is not null);

    /// <summary>The lines of a file with each one that was folded over several put back together, and as they came.</summary>
    internal static IEnumerable<(string Text, string Raw)> Unfolded(string text)
    {
        StringBuilder? whole = null, raw = null;
        foreach (var line in text.Split('\n'))
        {
            var clean = line.EndsWith('\r') ? line[..^1] : line;
            if (whole is not null && clean.Length > 0 && clean[0] is ' ' or '\t')
            {
                whole!.Append(clean, 1, clean.Length - 1);
                raw!.Append(clean).Append("\r\n");
                continue;
            }
            if (whole is not null) yield return (whole.ToString(), raw!.ToString());
            (whole, raw) = (null, null);
            if (clean.Length == 0) continue;
            whole = new StringBuilder(clean);
            raw = new StringBuilder(clean).Append("\r\n");
        }
        if (whole is not null) yield return (whole.ToString(), raw!.ToString());
    }

    /// <summary>The component starting at this line, or null for one that doesn't end. Leaves <paramref name="at"/> at its end.</summary>
    private static (IReadOnlyList<string> Lines, string Raw)? Block(List<(string Text, string Raw)> lines, ref int at, string component)
    {
        var inside = new List<string>();
        var raw = new StringBuilder();
        for (var end = at; end < lines.Count; end++)
        {
            inside.Add(lines[end].Text);
            raw.Append(lines[end].Raw);
            // Another like it before this one ends: this one was cut short, and the next is whole.
            if (end > at && Is(lines[end].Text, "BEGIN", component)) return null;
            if (!Is(lines[end].Text, "END", component)) continue;
            at = end;
            return (inside, raw.ToString());
        }
        return null;
    }

    internal static bool Is(string line, string name, string value) =>
        line.Length == name.Length + 1 + value.Length + (line.Length - line.TrimEnd().Length)
        && line.StartsWith(name + ":" + value, StringComparison.OrdinalIgnoreCase);

    /// <summary>What a line gives a property, or null when the line is for another.</summary>
    internal static string? Value(string line, string name)
    {
        if (!line.StartsWith(name, StringComparison.OrdinalIgnoreCase) || line.Length == name.Length) return null;
        if (line[name.Length] is not (':' or ';')) return null;
        var colon = Colon(line);
        return colon < 0 ? null : line[(colon + 1)..];
    }

    /// <summary>The time zone a line's time is in, as its TZID says.</summary>
    internal static string? Zone(string line)
    {
        var colon = Colon(line);
        if (colon < 0) return null;
        var at = line.IndexOf(";TZID=", 0, colon, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var value = line[(at + 6)..colon];
        if (value.StartsWith('"')) return value.IndexOf('"', 1) is var close and > 0 ? value[1..close] : null;
        return value.IndexOf(';') is var next and >= 0 ? value[..next] : value;
    }

    /// <summary>Where a line's value starts: its first colon that isn't in quotes.</summary>
    internal static int Colon(string line)
    {
        var quoted = false;
        for (var at = 0; at < line.Length; at++)
        {
            if (line[at] == '"') quoted = !quoted;
            else if (line[at] == ':' && !quoted) return at;
        }
        return -1;
    }

    private static string Unescape(string value)
    {
        var plain = new StringBuilder(value.Length);
        for (var at = 0; at < value.Length; at++)
        {
            if (value[at] != '\\' || at + 1 == value.Length) plain.Append(value[at]);
            else plain.Append(value[++at] is 'n' or 'N' ? ' ' : value[at]);
        }
        return plain.ToString();
    }
}
