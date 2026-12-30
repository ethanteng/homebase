using Homebase.Core.Accounts;
using Homebase.Core.Calendar;

namespace Homebase.Core.Calls;

/// <summary>An event today that has a call.</summary>
/// <param name="Token">What the call's link ends in.</param>
/// <param name="With">Who else is invited: their names, or their addresses.</param>
public sealed record CallToday(string Event, string? Title, bool AllDay, string Start, string End, string Token, IReadOnlyList<string> With);

/// <summary>
/// Events that have a call (docs/calls.md, Rooms and links). A link opens for as long as its maker's calendar has an event
/// with it, which is asked of the calendar each time, so nothing has to be told when one is moved, copied or deleted.
/// </summary>
public sealed class CalendarCalls(CalendarEngine engine, CalendarPeople people, CallRooms rooms)
{
    /// <summary>What the event a link is in is called, or null when there's no such event any more. Empty for one with no name.</summary>
    public string? Title(string ownerId, string token)
    {
        if (!people.IsOn(ownerId) || !engine.StoreFor(ownerId).Exists) return null;
        using var index = engine.StoreFor(ownerId).Open();
        return index.Saying(token).SelectMany(row => row.Read.All)
            .Where(read => !read.Cancelled && Has(token, read.Video, read.Location, read.Notes))
            .Select(read => read.Title ?? "").FirstOrDefault();
    }

    /// <summary>Somebody's events today that have a call of this Uncloud's, their own or one they're invited to.</summary>
    /// <param name="day">Today, where they are: 2026-12-29.</param>
    public IReadOnlyList<CallToday> Today(string userId, DateOnly day, string? zone)
    {
        if (!people.IsOn(userId) || !engine.StoreFor(userId).Exists) return [];
        var reader = engine.ReaderFor(userId);
        var found = new List<CallToday>();
        foreach (var each in reader.Events($"{day:yyyy-MM-dd}", $"{day.AddDays(1):yyyy-MM-dd}", zone).Events)
        {
            if (each.Answer == CalendarAnswers.Declined || CallRooms.TokenIn(each.Video) is not { } token || rooms.FindLink(token) is null) continue;
            var guests = reader.Event(each.Id, zone).Guests.Where(guest => !guest.Self).Select(guest => guest.Name ?? guest.Email).OfType<string>();
            found.Add(new CallToday(each.Id, each.Title, each.AllDay, each.Start, each.End, token, [.. guests]));
        }
        return found;
    }

    private static bool Has(string token, params string?[] places) => places.Any(place => place?.Contains(token, StringComparison.Ordinal) == true);
}
