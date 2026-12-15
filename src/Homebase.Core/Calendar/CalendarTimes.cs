using NodaTime;
using NodaTime.TimeZones;

namespace Homebase.Core.Calendar;

/// <summary>When something starts or ends, as its provider says it: a day, or a time on the clock somewhere.</summary>
/// <param name="At">The day, at midnight, or the time on the clock there.</param>
/// <param name="Day">Whether it's a whole day, wherever somebody is.</param>
/// <param name="Zone">The IANA name of the time zone whose clock it is; null for a day, or a time that's the same on every clock.</param>
/// <param name="OffsetSeconds">The offset of an exact instant when the clock alone doesn't identify it.</param>
internal sealed record EventTime(DateTime At, bool Day, string? Zone, int? OffsetSeconds = null)
{
    /// <summary>The moment it is, for somebody in <paramref name="viewer"/>, whose days and floating times are their own.</summary>
    public Instant ToInstant(DateTimeZone viewer)
    {
        if (Day) return viewer.AtStartOfDay(LocalDate.FromDateTime(At)).ToInstant();
        var local = LocalDateTime.FromDateTime(At);
        if (OffsetSeconds is { } offset) return local.WithOffset(Offset.FromSeconds(offset)).ToInstant();
        var zone = Zone is null ? viewer : CalendarZones.Find(Zone) ?? DateTimeZone.Utc;
        // A time a change of clocks skips is taken as it would have been before it; one it repeats, as the first.
        return zone.AtLeniently(local).ToInstant();
    }

    /// <summary>The same moment's time on the clock in a zone, or for somebody in <paramref name="viewer"/> without one.</summary>
    public static EventTime From(Instant instant, string? zone, DateTimeZone viewer)
    {
        var where = zone is null ? viewer : CalendarZones.Find(zone) ?? DateTimeZone.Utc;
        var there = instant.InZone(where);
        int? offset = where.AtLeniently(there.LocalDateTime).ToInstant() == instant ? null : there.Offset.Seconds;
        return new EventTime(there.ToDateTimeUnspecified(), false, zone, offset);
    }

    public static EventTime Utc(DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Unspecified), false, CalendarZones.Utc);
}

/// <summary>
/// Time zones by the many names calendars give them, as their IANA ones: those names themselves, Windows's, which
/// Outlook and Exchange write, an IANA name with something in front, and for a name nobody else knows, a zone whose
/// clocks do what the calendar says its do.
/// </summary>
internal static class CalendarZones
{
    public const string Utc = "Etc/UTC";

    private static readonly IDateTimeZoneProvider Known = DateTimeZoneProviders.Tzdb;

    public static DateTimeZone? Find(string? id) => id is null ? null : Known.GetZoneOrNull(id);

    /// <summary>The IANA name for a name a calendar gives, or null when nothing says.</summary>
    public static string? Named(string? name)
    {
        name = name?.Trim().Trim('"');
        if (string.IsNullOrEmpty(name)) return null;
        if (name is "Z" or "UTC" or "GMT" or "Etc/GMT") return Utc;
        if (Known.GetZoneOrNull(name) is not null) return name;
        if (TzdbDateTimeZoneSource.Default.WindowsToTzdbIds.TryGetValue(name, out var windows)) return windows;
        // "/freeassociation.sourceforge.net/Europe/London" and "/mozilla.org/20050126_1/America/New_York".
        var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var skip = 1; skip < parts.Length; skip++)
            if (Known.GetZoneOrNull(string.Join('/', parts[skip..])) is not null && parts.Length - skip >= 2)
                return string.Join('/', parts[skip..]);
        return null;
    }

    /// <summary>
    /// Places whose clocks stand for everywhere that does as they do, for a zone known only by what its clocks do: how
    /// far from UTC they are in winter and in summer, and which half of the year summer is in.
    /// </summary>
    private static readonly string[] Places =
    [
        "America/New_York", "America/Chicago", "America/Denver", "America/Los_Angeles", "America/Anchorage", "America/Halifax",
        "America/St_Johns", "Pacific/Honolulu", "Europe/London", "Europe/Berlin", "Europe/Helsinki", "Australia/Sydney",
        "Australia/Adelaide", "Pacific/Auckland", "America/Santiago",
    ];

    /// <summary>A zone whose clocks are this far from UTC, in standard and in daylight time when they change.</summary>
    /// <param name="month">The month daylight time starts in, which says which half of the world it is.</param>
    public static string? Like(TimeSpan standard, TimeSpan? daylight, int? month)
    {
        if (daylight is null || daylight == standard)
        {
            if (standard == TimeSpan.Zero) return Utc;
            // Etc/GMT's names are the wrong way round: Etc/GMT+5 is five hours behind.
            if (standard.Minutes == 0 && Find($"Etc/GMT{(standard < TimeSpan.Zero ? "+" : "-")}{Math.Abs(standard.Hours)}") is { } whole)
                return whole.Id;
            var name = $"UTC{(standard < TimeSpan.Zero ? "-" : "+")}{standard:hh\\:mm}";
            return Find(name)?.Id;
        }
        var north = month is null or < 7;
        var (winter, summer) = (Instant.FromUtc(2026, 1, 15, 12, 0), Instant.FromUtc(2026, 7, 15, 12, 0));
        return Places.FirstOrDefault(place =>
        {
            var zone = Known[place];
            return zone.GetUtcOffset(north ? winter : summer).ToTimeSpan() == standard
                   && zone.GetUtcOffset(north ? summer : winter).ToTimeSpan() == daylight;
        });
    }
}
