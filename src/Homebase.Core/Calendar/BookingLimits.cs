using System.Net;
using System.Net.Sockets;

namespace Homebase.Core.Calendar;

/// <summary>
/// Keeps booking pages from being abused (docs/calendar.md, Keeping it from being abused): how often one address may
/// ask, and how many bookings one address and one link may make, each of which has somebody's calendar send an email.
/// The figures are in <see cref="CalendarOptions"/>. Counted in memory: a host that restarts starts again.
/// </summary>
public sealed class BookingLimits(CalendarOptions options)
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1), Hour = TimeSpan.FromHours(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, List<DateTimeOffset>> _counted = new(StringComparer.Ordinal);
    private DateTimeOffset _tidied;

    /// <summary>Counts an address asking for anything that has to be worked out, or says it's asked too often.</summary>
    public void Ask(IPAddress? address)
    {
        lock (_lock)
            if (!Take($"ask:{From(address)}", options.AsksAMinute, Minute)) throw TooMany("Too many requests. Wait a minute and try again.");
    }

    /// <summary>
    /// Whether a link that leads nowhere is to be counted against whoever asked for it: once a minute for the same one. A
    /// page is looked up as it's sent and again as it opens, and asking the same thing twice tells nobody anything new.
    /// </summary>
    public bool Missed(IPAddress? address, string link)
    {
        lock (_lock) return Take($"missed:{From(address)}:{link}", 1, Minute);
    }

    /// <summary>
    /// Counts a booking about to be made by an address through a link, or a move, which emails people as much. Undone only
    /// when it turns out there was nothing to make: one the provider wouldn't take has been asked of it all the same.
    /// </summary>
    internal Action Book(IPAddress? address, string link)
    {
        var (by, through) = ($"book:{From(address)}", $"link:{link}");
        lock (_lock)
        {
            if (Count(by, Hour) >= options.BookingsAnHour || Count(through, Hour) >= options.BookingsAnHourByLink)
                throw TooMany("There have been a lot of bookings in the last hour. Try again later.");
            var now = options.Clock.GetUtcNow();
            List(by).Add(now);
            List(through).Add(now);
            return () =>
            {
                lock (_lock)
                {
                    List(by).Remove(now);
                    List(through).Remove(now);
                }
            };
        }
    }

    private bool Take(string key, int most, TimeSpan within)
    {
        if (Count(key, within) >= most) return false;
        List(key).Add(options.Clock.GetUtcNow());
        return true;
    }

    private int Count(string key, TimeSpan within)
    {
        var now = options.Clock.GetUtcNow();
        if (now - _tidied > Hour)
        {
            // Nothing is counted for longer than an hour, so an address that's gone quiet is let go of.
            foreach (var quiet in _counted.Where(entry => entry.Value.All(at => now - at >= Hour)).Select(entry => entry.Key).ToList()) _counted.Remove(quiet);
            _tidied = now;
        }
        if (!_counted.TryGetValue(key, out var times)) return 0;
        times.RemoveAll(at => now - at >= within);
        return times.Count;
    }

    private List<DateTimeOffset> List(string key) => _counted.TryGetValue(key, out var times) ? times : _counted[key] = [];

    /// <summary>An address as it's counted. Somebody with an IPv6 one has 2^64 of them, all alike but for the second half.</summary>
    public static string From(IPAddress? address)
    {
        if (address is null) return "";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.AddressFamily == AddressFamily.InterNetworkV6 ? Convert.ToHexString(address.GetAddressBytes()[..8]) : address.ToString();
    }

    private static LibraryException TooMany(string why) => new(why, "too_many_attempts");
}
