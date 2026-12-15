using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>
/// A booking as it stands. It's an event in the person's own calendar, which they can move or delete there as they
/// would any other, so the copy of that calendar says when it is now and whether it's still on.
/// </summary>
/// <param name="State">One of <see cref="StoredBooking"/>'s, or <see cref="Lost"/>.</param>
/// <param name="CancelledBy"><see cref="Booker"/> or <see cref="Person"/>, once it's been cancelled.</param>
/// <param name="Calendar">The calendar it's in, or null for one that's no longer here.</param>
/// <param name="Event">Its event in the copy, when that's there to be read.</param>
internal sealed record BookingState(StoredBooking Booking, string State, Instant Start, Instant End, string? CancelledBy, StoredCalendar? Calendar, StoredEvent? Event)
{
    /// <summary>Its provider never had it: what was being written when something went wrong came to nothing.</summary>
    public const string Lost = "lost";

    /// <summary>Who cancelled one: whoever booked it, by their link, or the person it's with.</summary>
    public const string Booker = "booker", Person = "person";

    /// <summary>Whether its time is taken by it.</summary>
    public bool On => State is StoredBooking.Booked or StoredBooking.Writing;

    public static BookingState Of(CalendarIndex index, StoredBooking booking, DateTimeOffset now, TimeSpan justWritten)
    {
        // An account disconnected and connected again has its calendars anew, known by what their provider calls them.
        var calendar = index.Calendar(booking.Calendar) ?? index.Calendars().FirstOrDefault(other => other.Remote == booking.CalendarRemote && other.Writable);
        var found = calendar is null ? null : index.Event(calendar.Id, booking.Remote);
        BookingState As(string state, string? by = null) =>
            new(booking, state, Instant.FromDateTimeOffset(booking.Start), Instant.FromDateTimeOffset(booking.End), by, calendar, found);

        if (booking.State == StoredBooking.Cancelled) return As(StoredBooking.Cancelled, booking.CancelledBy);
        if (calendar is null) return As(booking.State == StoredBooking.Writing ? Lost : StoredBooking.Booked);
        // A look that began before this was written can end after it, and not have it, or have it as it was.
        if (now - booking.WrittenAt < justWritten) return As(booking.State);
        if (found?.Read.Main is { } main)
            return main.Cancelled
                ? As(StoredBooking.Cancelled, Person)
                : As(StoredBooking.Booked) with { Start = main.Start.ToInstant(DateTimeZone.Utc), End = main.End.ToInstant(DateTimeZone.Utc) };
        if (index.Holds(calendar.Id, booking.Remote)) return As(StoredBooking.Booked);
        // Not there, as far as the copy knows: which is only so once it's been looked at since.
        if (calendar.CheckedAt is not { } at || at - booking.WrittenAt < justWritten) return As(booking.State);
        return booking.State == StoredBooking.Writing ? As(Lost) : As(StoredBooking.Cancelled, Person);
    }
}

/// <summary>A booking as the person it's with sees it.</summary>
/// <param name="Type">What was booked: the meeting type's name, as it was.</param>
/// <param name="State"><c>booked</c> or <c>cancelled</c>.</param>
/// <param name="CancelledBy"><c>booker</c> or <c>person</c>.</param>
/// <param name="Event">What to open it in the schedule by, while it's there.</param>
public sealed record BookingView(string Id, string Type, string Start, string End, string Name, string Email, string? Phone,
    IReadOnlyList<BookingAnswer> Answers, string State, string? CancelledBy, string? Reason, string? Event)
{
    internal static BookingView Of(BookingState state) => new(state.Booking.Id, state.Booking.Details.Type, Moments.Said(state.Start), Moments.Said(state.End),
        state.Booking.Name, state.Booking.Email, state.Booking.Details.Phone, state.Booking.Details.Answers,
        state.State == StoredBooking.Cancelled ? StoredBooking.Cancelled : StoredBooking.Booked, state.CancelledBy, state.Booking.Reason,
        state.Event is { Read.Main: not null } found ? found.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
}

/// <summary>Moments as the API has them, in UTC.</summary>
internal static class Moments
{
    public static string Said(Instant moment) => NodaTime.Text.InstantPattern.ExtendedIso.Format(moment);

    /// <summary>A moment with its offset, or null for anything else, or one in no year anything is in.</summary>
    public static Instant? Read(string? text) =>
        NodaTime.Text.OffsetDateTimePattern.ExtendedIso.Parse(text ?? "") is { Success: true, Value: var moment }
        && moment.Year is > CalendarRepeats.FirstYear and < CalendarRepeats.LastYear
            ? moment.ToInstant()
            : null;
}
