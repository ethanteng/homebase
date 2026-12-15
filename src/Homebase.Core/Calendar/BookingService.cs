using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;
using MimeKit;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>Where a meeting is, in as much as whoever is asking may know.</summary>
/// <param name="Kind"><c>meet</c>, <c>video</c> for another call, <c>place</c>, or <c>phone</c> for a call to the booker.</param>
/// <param name="Text">The place, or the number; and once it's booked, the call's address.</param>
public sealed record BookingPlace(string Kind, string? Text);

/// <summary>A person's booking page: who they are, and what they can be booked for.</summary>
/// <param name="Path">Their part of the address as it is now, which the one asked for may have been before.</param>
public sealed record BookingPage(string With, string Path, IReadOnlyList<BookingPageType> Types);

public sealed record BookingPageType(string Path, string Name, string About, int Minutes, BookingPlace Place);

/// <summary>One thing to book, before a time is chosen.</summary>
/// <param name="Next">The first time there is, or null when there's none.</param>
/// <param name="Until">The last day it can be booked on, in its own time zone.</param>
public sealed record BookingOffer(string With, string Person, string Path, string Name, string About, int Minutes, BookingPlace Place, string Zone,
    IReadOnlyList<MeetingQuestion> Questions, string? Next, string Until);

/// <summary>What a booker sends.</summary>
/// <param name="Request">The page's own id for it, the same each time it's sent, so it's booked once.</param>
public sealed record BookingRequest(string? Start = null, string? Name = null, string? Email = null, string? Phone = null,
    IReadOnlyDictionary<string, string?>? Answers = null, string? Request = null);

/// <summary>A booking as its booker sees it.</summary>
/// <param name="State"><c>booked</c>, <c>cancelled</c>, or <c>past</c>.</param>
/// <param name="CancelledBy"><c>booker</c> or <c>person</c>.</param>
/// <param name="Movable">Whether another time can be chosen for it.</param>
/// <param name="Manage">What their link to it ends in.</param>
public sealed record BookedMeeting(string With, string Type, string About, string Start, string End, BookingPlace Place, string Zone, string Name,
    string Email, string State, string? CancelledBy, string? Reason, bool Movable, string? Manage);

/// <summary>
/// Booking (docs/calendar.md, Booking links): each person's meeting types, the pages people outside the house book them
/// from, and the bookings, each an event in the person's own calendar whose provider sends the invitation.
/// </summary>
public sealed partial class BookingService(UserStore users, CalendarPeople people, CalendarAccountStore accounts, CalendarEngine engine, CalendarWriter writer,
    BookingNames names, BookingLimits limits, SecretProtector protector, CalendarOptions options, ILogger<BookingService> logger)
{
    /// <summary>The most days of free times asked for at once: a month, and the weeks either side that its page shows.</summary>
    public const int MostDays = 42;

    /// <summary>What the booker's own link is called in the invitation.</summary>
    internal const string ManageWords = "Cancel or reschedule:";

    private readonly Lock _lock = new();
    /// <summary>One booking at a time for each person, so two people can't take the same time at once.</summary>
    private readonly Dictionary<string, SemaphoreSlim> _turns = new(StringComparer.Ordinal);

    private DateTimeOffset Now => options.Clock.GetUtcNow();

    // The person's own meeting types

    /// <summary>The person's meeting types as they see them, each with where it's booked and what's wrong with it, if anything is.</summary>
    /// <param name="at">Where the links are opened: https://… with nothing after it.</param>
    public IReadOnlyList<JsonObject> Types(string userId, string at)
    {
        using var index = engine.StoreFor(userId).Open();
        var name = names.NameOf(userId);
        return [.. index.MeetingTypes().Select(type => Describe(index, userId, name, at, type))];
    }

    private JsonObject Describe(CalendarIndex index, string userId, string? name, string at, StoredMeetingType type)
    {
        var view = System.Text.Json.JsonSerializer.SerializeToNode(type.Settings, MeetingSettings.Json)!.AsObject();
        view["id"] = type.Id;
        view["path"] = type.Path;
        view["link"] = name is null ? null : $"{at}/book/{name}/{type.Path}";
        view["problem"] = Problem(index, userId, type);
        return view;
    }

    /// <summary>Why a meeting type can't be booked as it's meant to be, for the person to put right.</summary>
    private string? Problem(CalendarIndex index, string userId, StoredMeetingType type)
    {
        if (index.Calendar(type.Settings.Calendar) is not { Writable: true } calendar || accounts.Find(userId, calendar.Account) is not { } account)
            return "Choose a calendar for bookings to go into.";
        if (account.NeedsSignIn) return $"{account.Address} has to be connected again before this can be booked.";
        return type.MeetRefused ? "Google didn’t make a Meet for the last booking." : null;
    }

    /// <summary>Makes a meeting type, with the settings one starts with for whatever isn't said.</summary>
    public JsonObject AddType(string userId, JsonObject settings, string at)
    {
        using var index = engine.StoreFor(userId).Open();
        var start = new MeetingSettings();
        if (Usual(index, userId) is { } usual)
            start = start with { Calendar = usual.Calendar.Id, Where = usual.Account.Kind == CalendarKind.Google ? MeetingPlaces.Meet : MeetingPlaces.Address };
        else if (settings["calendar"] is null) throw new LibraryException("Connect a calendar that can be booked into first.", "invalid");
        var made = Allowed(index, userId, start.With(settings));
        var id = Guid.NewGuid().ToString("N");
        var asked = (string?)settings["path"];
        if (asked is null)
        {
            var path = BookingWords.From(made.Name, 50) is { Length: > 0 } words ? words : "meeting";
            for (var number = 1; !index.SetMeetingType(id, made, number == 1 ? path : $"{path}-{number}", Now); number++) { }
        }
        else Place(index, id, made, asked);
        return Describe(index, userId, names.NameOf(userId), at, index.MeetingTypes().First(type => type.Id == id));
    }

    /// <summary>Changes what's said of a meeting type and leaves the rest.</summary>
    public JsonObject ChangeType(string userId, string id, JsonObject settings, string at)
    {
        using var index = engine.StoreFor(userId).Open();
        var now = index.MeetingTypes().FirstOrDefault(type => type.Id == id) ?? throw NoType();
        var changed = now.Settings.With(settings);
        // Turning one off has to work whatever else has become of it.
        Place(index, id, changed.On ? Allowed(index, userId, changed) : changed, (string?)settings["path"] ?? now.Path);
        return Describe(index, userId, names.NameOf(userId), at, index.MeetingTypes().First(type => type.Id == id));
    }

    public void RemoveType(string userId, string id)
    {
        using var index = engine.StoreFor(userId).Open();
        if (!index.RemoveMeetingType(id)) throw NoType();
    }

    private void Place(CalendarIndex index, string id, MeetingSettings settings, string path)
    {
        if (!BookingWords.IsPath(path)) throw new LibraryException("Use lower-case letters, digits and hyphens for the end of the link, such as 30-minutes.", "invalid");
        if (!index.SetMeetingType(id, settings, path, Now)) throw new LibraryException("Another of your booking links has that address, or had it.", "invalid");
    }

    /// <summary>The calendar a first meeting type is booked into: the main one that can be, of Google's if there is one, for its Meet.</summary>
    private (StoredCalendar Calendar, CalendarAccount Account)? Usual(CalendarIndex index, string userId)
    {
        var known = accounts.For(userId).ToDictionary(account => account.Id, StringComparer.Ordinal);
        return index.Calendars().Where(calendar => calendar is { Writable: true, Owned: true } && known.ContainsKey(calendar.Account))
            .Select(calendar => ((StoredCalendar, CalendarAccount)?)(calendar, known[calendar.Account]))
            .OrderByDescending(each => each!.Value.Item2.Kind == CalendarKind.Google).ThenByDescending(each => each!.Value.Item1.Main).FirstOrDefault();
    }

    private MeetingSettings Allowed(CalendarIndex index, string userId, MeetingSettings settings)
    {
        if (index.Calendar(settings.Calendar) is not { Writable: true } calendar || accounts.Find(userId, calendar.Account) is not { } account)
            throw new LibraryException("Choose a calendar for bookings to go into that Uncloud can write to.", "invalid");
        if (settings.Where == MeetingPlaces.Meet && account.Kind != CalendarKind.Google)
            throw new LibraryException("A Google Meet needs bookings to go into a Google calendar.", "invalid");
        // One whose account has been disconnected since has nothing to be busy with.
        return settings.Busy is null ? settings : settings with { Busy = [.. settings.Busy.Where(id => index.Calendar(id) is not null)] };
    }

    private static LibraryException NoType() => new("There’s no such booking link. It may have been deleted already.", "not_found");

    // The person's own bookings

    /// <summary>The person's bookings that start in a range, cancelled ones included, in order.</summary>
    public IReadOnlyList<BookingView> Bookings(string userId, string? from, string? to)
    {
        var start = from is null ? Instant.FromDateTimeOffset(Now) : Moments.Read(from) ?? throw NotAMoment();
        var end = to is null ? Instant.MaxValue : Moments.Read(to) ?? throw NotAMoment();
        using var index = engine.StoreFor(userId).Open();
        // One that has begun is still on until it ends.
        return [.. index.BookingsAfter(start.ToDateTimeOffset()).Select(booking => Of(index, booking))
            .Where(state => state.State != BookingState.Lost && state.End > start && state.Start < end).OrderBy(state => state.Start).Select(BookingView.Of)];
    }

    /// <summary>Cancels one of the person's bookings, as its booker could: its event goes, and its provider tells them.</summary>
    public async Task<BookingView> CancelAsync(string userId, string id, string? reason, CancellationToken cancellationToken)
    {
        using var turn = await TurnAsync(userId, cancellationToken);
        using var index = engine.StoreFor(userId).Open();
        var booking = index.Booking(id) ?? throw new LibraryException("There’s no such booking.", "not_found");
        return BookingView.Of(await CancelAsync(index, userId, booking, BookingState.Person, reason));
    }

    private async Task<BookingState> CancelAsync(CalendarIndex index, string userId, StoredBooking booking, string by, string? reason)
    {
        var now = Of(index, booking);
        // Asked twice, or cancelled meanwhile: it's done either way.
        if (!now.On) return now;
        if (now.End.ToDateTimeOffset() <= Now) throw new LibraryException("That meeting has already been.", "invalid");
        var (calendar, account) = Held(now, userId);
        await writer.DoAsync(account, async (writing, limit) =>
        {
            // Read first, and again if somebody is changing it at that moment, so it's the meeting that's there that goes.
            for (var tries = 0; ; tries++)
                if (await writing.ReadAsync(calendar.Remote, booking.Remote, limit) is not { } there || await writing.RemoveAsync(calendar.Remote, there, limit)) return true;
                else if (tries == 2) throw new LibraryException("That meeting is being changed. Try again in a moment.", "calendar_unreachable");
        });
        var cancelled = booking with
        {
            State = StoredBooking.Cancelled, Start = now.Start.ToDateTimeOffset(), End = now.End.ToDateTimeOffset(),
            CancelledBy = by, Reason = Lines(reason, 500) is { Length: > 0 } why ? why : null, CancelledAt = Now,
        };
        index.Together(() =>
        {
            index.SetBooking(cancelled);
            index.Drop(calendar.Id, booking.Remote);
        });
        engine.Changed(userId);
        return Of(index, cancelled);
    }

    private (StoredCalendar Calendar, CalendarAccount Account) Held(BookingState state, string userId) =>
        state.Calendar is { } calendar && accounts.Find(userId, calendar.Account) is { } account
            ? (calendar, account)
            : throw new LibraryException("The calendar this meeting is in isn’t connected to Uncloud any more, so change it there.", "calendar_refused");

    private BookingState Of(CalendarIndex index, StoredBooking booking) => BookingState.Of(index, booking, Now, options.JustWritten);

    // For bookers

    /// <summary>A person's page, with whatever they've put on it. One with nothing on it answers as one that never was.</summary>
    public BookingPage Page(string name)
    {
        var (owner, current) = Owner(name);
        using var index = engine.StoreFor(owner.Id).Open();
        var types = index.MeetingTypes().Where(type => type.Settings is { On: true, Listed: true }).ToList();
        if (types.Count == 0) throw NotThere();
        return new BookingPage(owner.DisplayName, current,
            [.. types.Select(type => new BookingPageType(type.Path, type.Settings.Name, type.Settings.About, type.Settings.Minutes, Offered(type.Settings)))]);
    }

    public BookingOffer Offer(string name, string path)
    {
        var (owner, current) = Owner(name);
        using var index = engine.StoreFor(owner.Id).Open();
        var type = Open(index, path);
        var settings = type.Settings;
        var zone = CalendarZones.Find(settings.Zone) ?? DateTimeZone.Utc;
        var now = Instant.FromDateTimeOffset(Now);
        var until = now.InZone(zone).Date.PlusDays(settings.Ahead);
        // A month at a time, since the first is nearly always in the first of them.
        Instant? next = null;
        for (var from = now; next is null && from < zone.AtStartOfDay(until.PlusDays(1)).ToInstant(); from += Duration.FromDays(MostDays))
            next = Free(index, owner.Id, type, from, from + Duration.FromDays(MostDays), null).Select(start => (Instant?)start).FirstOrDefault();
        return new BookingOffer(owner.DisplayName, current, type.Path, settings.Name, settings.About, settings.Minutes, Offered(settings), settings.Zone,
            settings.Questions, next is { } first ? Moments.Said(first) : null, until.ToString("uuuu-MM-dd", CultureInfo.InvariantCulture));
    }

    /// <summary>The free start times in a range.</summary>
    /// <param name="from">A day in <paramref name="zone"/>, or a moment.</param>
    public IReadOnlyList<string> Times(string name, string path, string? from, string? to, string? zone)
    {
        var (owner, _) = Owner(name);
        using var index = engine.StoreFor(owner.Id).Open();
        return Times(index, owner.Id, Open(index, path), from, to, zone, null);
    }

    private List<string> Times(CalendarIndex index, string userId, StoredMeetingType type, string? from, string? to, string? zone, BookingState? except)
    {
        var (start, end) = CalendarReader.Range(from, to, zone, MostDays);
        return [.. Free(index, userId, type, start, end, except).Select(Moments.Said)];
    }

    /// <summary>
    /// Books a time (docs/calendar.md, Booking). One sent twice is booked once and answered twice. What went wrong at the
    /// person's provider is theirs to know, and the booker is only told it can't be booked just now.
    /// </summary>
    /// <param name="at">Where links are opened, for the booker's own.</param>
    public async Task<BookedMeeting> BookAsync(string name, string path, BookingRequest request, IPAddress? address, string at, CancellationToken cancellationToken)
    {
        var (owner, _) = Owner(name);
        using var turn = await TurnAsync(owner.Id, cancellationToken);
        using var index = engine.StoreFor(owner.Id).Open();
        var type = Open(index, path);
        var settings = type.Settings;
        if (request.Request is null || !Asked().IsMatch(request.Request)) throw new LibraryException("Reload the page and try again.", "invalid");

        var before = index.BookingAsked(type.Id, request.Request);
        if (before is not null && Of(index, before) is { State: StoredBooking.Booked or StoredBooking.Cancelled } kept) return Booked(index, owner, kept);
        var wanted = Wanted(settings, request);
        if (before is not null && before.Start != wanted.Start.ToDateTimeOffset()) throw new LibraryException("Reload the page and try again.", "invalid");

        var held = before is null ? null : Of(index, before);
        if (!IsFree(index, owner.Id, type, wanted.Start, held) || Target(index, owner.Id, settings) is not { } target) throw NotFree();
        var uncount = limits.Book(address, type.Id);
        // Whatever was added a moment ago has to be known of before this is.
        await engine.LookAsync([.. Counted(index, settings).Append(target.Calendar).Select(calendar => calendar.Account).Distinct()], options.LastLook);
        if (!IsFree(index, owner.Id, type, wanted.Start, held))
        {
            uncount();
            throw NotFree();
        }

        var token = before is null ? BookingNames.NewToken() : protector.Open(before.Token, Context(owner.Id, before.Id)) ?? BookingNames.NewToken();
        var id = before?.Id ?? Guid.NewGuid().ToString("N");
        var details = new BookingDetails(settings.Name, settings.About, settings.Where, settings.Where == MeetingPlaces.Address ? settings.Address : null, null,
            wanted.Phone, settings.Zone, settings.Before, settings.After, wanted.Answers);
        var booking = new StoredBooking(id, type.Id, request.Request, StoredBooking.Writing, wanted.Start.ToDateTimeOffset(),
            (wanted.Start + Duration.FromMinutes(settings.Minutes)).ToDateTimeOffset(), target.Calendar.Id, target.Calendar.Remote, "", wanted.Name, wanted.Email,
            details, protector.Seal(token, Context(owner.Id, id)), Now, Now);
        // The link is in the invitation, so it has to work by the time that arrives.
        names.AddLink(token, owner.Id, id);
        var meeting = new NewMeeting(id, $"{settings.Name} – {wanted.Name}", wanted.Start, Instant.FromDateTimeOffset(booking.End), settings.Zone,
            Notes(details, $"{at}/book/manage/{token}"), settings.Where switch
            {
                MeetingPlaces.Address => settings.Address,
                MeetingPlaces.Phone => wanted.Phone,
                _ => null,
            }, settings.Where == MeetingPlaces.Meet, owner.DisplayName, wanted.Name, wanted.Email);
        RemoteEvent written;
        try
        {
            written = await writer.DoAsync(target.Account, (writing, limit) =>
            {
                // Kept before it's written, with where it will be: a host that stops here finds out at its next look.
                booking = booking with { Remote = writing.PlaceFor(target.Calendar.Remote, id) };
                index.SetBooking(booking);
                return writing.AddAsync(target.Calendar.Remote, meeting, limit);
            });
        }
        catch (LibraryException error)
        {
            logger.LogWarning(error, "A booking couldn't be written to calendar account {Account}", target.Account.Id);
            // Refused, it isn't there. Anything else leaves that to be seen, and the time held until it is.
            if (error.Code == "calendar_refused")
            {
                index.RemoveBooking(id);
                names.RemoveLink(token);
                uncount();
            }
            engine.Poke(target.Account.Id);
            throw new LibraryException("This couldn’t be booked just now. Try again in a moment.", "calendar_unreachable");
        }
        var read = CalendarReading.Read(written.Format, written.Body, [], target.Calendar.Zone)?.Main;
        var video = settings.Where == MeetingPlaces.Meet ? read?.Video : null;
        booking = booking with { State = StoredBooking.Booked, Remote = written.Remote, WrittenAt = Now, Details = details with { Video = video } };
        index.Together(() =>
        {
            index.SetBooking(booking);
            index.Keep(target.Calendar.Id, written);
            if (settings.Where == MeetingPlaces.Meet) index.SetMeetRefused(type.Id, video is null);
        });
        engine.Changed(owner.Id);
        return Booked(index, owner, Of(index, booking));
    }

    /// <summary>A booking by its booker's own link.</summary>
    public BookedMeeting Managed(string token)
    {
        var (owner, id) = Manager(token);
        using var index = engine.StoreFor(owner.Id).Open();
        return Booked(index, owner, Known(index, id));
    }

    /// <summary>The times it could be moved to, its own among them: what it takes up now is its to give.</summary>
    public IReadOnlyList<string> ManagedTimes(string token, string? from, string? to, string? zone)
    {
        var (owner, id) = Manager(token);
        using var index = engine.StoreFor(owner.Id).Open();
        var state = Known(index, id);
        return Movable(index, owner.Id, state) is { } type ? Times(index, owner.Id, type, from, to, zone, state) : [];
    }

    public async Task<BookedMeeting> CancelManagedAsync(string token, string? reason, CancellationToken cancellationToken)
    {
        var (owner, id) = Manager(token);
        using var turn = await TurnAsync(owner.Id, cancellationToken);
        using var index = engine.StoreFor(owner.Id).Open();
        var state = Known(index, id);
        try { return Booked(index, owner, await CancelAsync(index, owner.Id, state.Booking, BookingState.Booker, reason)); }
        catch (LibraryException error) when (error.Code is "calendar_refused" or "calendar_unreachable")
        {
            logger.LogWarning(error, "A booking couldn't be cancelled");
            throw new LibraryException("This couldn’t be cancelled just now. Try again in a moment.", "calendar_unreachable");
        }
    }

    public async Task<BookedMeeting> MoveManagedAsync(string token, string? to, IPAddress? address, CancellationToken cancellationToken)
    {
        var (owner, id) = Manager(token);
        var start = Moments.Read(to) ?? throw NotAMoment();
        using var turn = await TurnAsync(owner.Id, cancellationToken);
        using var index = engine.StoreFor(owner.Id).Open();
        var state = Known(index, id);
        var type = Movable(index, owner.Id, state) ?? throw new LibraryException("This can’t be moved any more.", "invalid");
        // Sent twice, or the time it's at already.
        if (state.Start == start) return Booked(index, owner, state);
        if (!IsFree(index, owner.Id, type, start, state)) throw NotFree();
        var uncount = limits.Book(address, type.Id);
        await engine.LookAsync([.. Counted(index, type.Settings).Append(state.Calendar!).Select(calendar => calendar.Account).Distinct()], options.LastLook);
        // The person may have cancelled it, or moved it, since.
        state = Known(index, id);
        if (Movable(index, owner.Id, state) is null || !IsFree(index, owner.Id, type, start, state))
        {
            uncount();
            throw NotFree();
        }
        var end = start + Duration.FromMinutes(type.Settings.Minutes);
        var (calendar, account) = Held(state, owner.Id);
        RemoteEvent moved;
        try
        {
            moved = await writer.DoAsync(account, async (writing, limit) =>
            {
                for (var tries = 0; tries < 3; tries++)
                    if (await writing.ReadAsync(calendar.Remote, state.Booking.Remote, limit) is not { } there)
                        throw new LibraryException("That meeting isn’t in the calendar any more.", "calendar_refused");
                    else if (await writing.MoveAsync(calendar.Remote, there, start, end, type.Settings.Zone, limit) is { } kept) return kept;
                throw new LibraryException("That meeting is being changed. Try again in a moment.", "calendar_unreachable");
            });
        }
        catch (LibraryException error)
        {
            logger.LogWarning(error, "A booking couldn't be moved in calendar account {Account}", account.Id);
            if (error.Code == "calendar_refused") uncount();
            engine.Poke(account.Id);
            throw new LibraryException("This couldn’t be moved just now. Try again in a moment.", "calendar_unreachable");
        }
        var booking = state.Booking with { State = StoredBooking.Booked, Start = start.ToDateTimeOffset(), End = end.ToDateTimeOffset(), WrittenAt = Now };
        index.Together(() =>
        {
            index.SetBooking(booking);
            index.Keep(calendar.Id, moved);
        });
        engine.Changed(owner.Id);
        return Booked(index, owner, Of(index, booking));
    }

    /// <summary>A booking as a calendar file, for a booker whose provider's invitation doesn't come or isn't wanted.</summary>
    public string File(string token)
    {
        var (owner, id) = Manager(token);
        using var index = engine.StoreFor(owner.Id).Open();
        var state = Known(index, id);
        var details = state.Booking.Details;
        var place = Agreed(details);
        // The id Google gives what's added with one, so the invitation and this are one event in the booker's calendar.
        var uid = state.Booking.Remote == id ? $"{id}@google.com" : id;
        return CalendarIcs.ToKeep(uid, $"{details.Type} – {owner.DisplayName}", state.Start, state.End, place.Text, details.About,
            state.State == StoredBooking.Cancelled, Now);
    }

    // How all of it is worked out

    private BookedMeeting Booked(CalendarIndex index, UserAccount owner, BookingState state)
    {
        var booking = state.Booking;
        return new BookedMeeting(owner.DisplayName, booking.Details.Type, booking.Details.About, Moments.Said(state.Start), Moments.Said(state.End),
            Agreed(booking.Details), booking.Details.Zone, booking.Name, booking.Email,
            !state.On ? StoredBooking.Cancelled : state.End.ToDateTimeOffset() <= Now ? "past" : StoredBooking.Booked,
            state.CancelledBy, state.CancelledBy == BookingState.Booker ? booking.Reason : null, Movable(index, owner.Id, state) is not null,
            protector.Open(booking.Token, Context(owner.Id, booking.Id)));
    }

    /// <summary>What a booking can be moved among the times of: its meeting type, while that's still to be booked and it hasn't begun.</summary>
    private StoredMeetingType? Movable(CalendarIndex index, string userId, BookingState state) =>
        state.On && state.Start.ToDateTimeOffset() > Now && state.Calendar is { } calendar && accounts.Find(userId, calendar.Account) is { NeedsSignIn: false }
            ? index.MeetingTypes().FirstOrDefault(type => type.Id == state.Booking.Type && type.Settings.On)
            : null;

    private BookingState Known(CalendarIndex index, string id) =>
        index.Booking(id) is { } booking && Of(index, booking) is { State: not BookingState.Lost } state ? state : throw NotThere();

    /// <summary>Whose page this is, while it's anybody's: somebody turned off, or whose calendar is, has none.</summary>
    private (UserAccount Owner, string Name) Owner(string name) =>
        names.Find(name) is { } found ? (Active(found.UserId), found.Name) : throw NotThere();

    private (UserAccount Owner, string Booking) Manager(string token) =>
        names.FindLink(token) is { } found ? (Active(found.UserId), found.Booking) : throw NotThere();

    private UserAccount Active(string userId) => users.Find(userId) is { IsActive: true } owner && people.IsOn(userId) ? owner : throw NotThere();

    private static StoredMeetingType Open(CalendarIndex index, string path) =>
        BookingWords.IsPath(path) && index.MeetingTypeAt(path) is { Settings.On: true } type ? type : throw NotThere();

    /// <summary>The calendar a meeting type is booked into, if it can be just now.</summary>
    private (StoredCalendar Calendar, CalendarAccount Account)? Target(CalendarIndex index, string userId, MeetingSettings settings) =>
        index.Calendar(settings.Calendar) is { Writable: true } calendar && accounts.Find(userId, calendar.Account) is { NeedsSignIn: false } account ? (calendar, account) : null;

    private static List<StoredCalendar> Counted(CalendarIndex index, MeetingSettings settings) =>
        [.. index.Calendars().Where(calendar => settings.Busy?.Contains(calendar.Id) ?? calendar.Busy)];

    private bool IsFree(CalendarIndex index, string userId, StoredMeetingType type, Instant start, BookingState? except) =>
        Free(index, userId, type, start, start + Duration.FromMilliseconds(1), except).Contains(start);

    private IReadOnlyList<Instant> Free(CalendarIndex index, string userId, StoredMeetingType type, Instant from, Instant to, BookingState? except)
    {
        var counted = Counted(index, type.Settings);
        // Until every one of them has been copied, there's no knowing when the person is free.
        if (Target(index, userId, type.Settings) is null || counted.Any(calendar => calendar.CopiedAt is null)) return [];
        return BookingTimes.Free(type.Settings, InTheWay(index, type, counted, from, to, except), Instant.FromDateTimeOffset(Now), from, to);
    }

    private InTheWay InTheWay(CalendarIndex index, StoredMeetingType type, List<StoredCalendar> counted, Instant from, Instant to, BookingState? except)
    {
        // Whole days and times on nobody's clock are the person's own, which is where the meeting type is.
        var viewer = CalendarZones.Find(type.Settings.Zone) ?? DateTimeZone.Utc;
        var (early, late) = (from - Duration.FromDays(2), to + Duration.FromDays(2));
        var busy = new List<Taken>();
        var done = new HashSet<long>();
        foreach (var stored in index.Touching([.. counted.Select(calendar => calendar.Id)], (early - Duration.FromDays(2)).ToUnixTimeMilliseconds(), (late + Duration.FromDays(2)).ToUnixTimeMilliseconds()))
        {
            var (row, series) = CalendarReader.Whole(index, stored);
            if (!done.Add(row.Id) || (except?.Event is { } own && own.Id == row.Id)) continue;
            try
            {
                foreach (var happening in CalendarRepeats.Between(series, early, late, viewer))
                    if (happening.Event is { Busy: true, Answer: not CalendarAnswers.Declined } && happening.From < happening.To)
                        busy.Add(new Taken(happening.From, happening.To));
            }
            // A date past the last there is, from something somebody else's software wrote.
            catch (Exception error) when (error is ArgumentException or OverflowException) { }
        }
        var (kept, booked) = (new List<Taken>(), new List<Instant>());
        foreach (var state in index.BookingsAfter(early.ToDateTimeOffset()).Where(booking => booking.Id != except?.Booking.Id).Select(booking => Of(index, booking)).Where(state => state.On))
        {
            // Taken whether or not the calendar it went into is one that counts.
            busy.Add(new Taken(state.Start, state.End));
            kept.Add(new Taken(state.Start - Duration.FromMinutes(state.Booking.Details.Before), state.End + Duration.FromMinutes(state.Booking.Details.After)));
            if (state.Booking.Type == type.Id) booked.Add(state.Start);
        }
        return new InTheWay(busy, kept, booked);
    }

    /// <summary>Where a meeting would be, before it's booked: a call's own address is for whoever books.</summary>
    private static BookingPlace Offered(MeetingSettings settings) => settings.Where switch
    {
        MeetingPlaces.Meet => new BookingPlace("meet", null),
        MeetingPlaces.Phone => new BookingPlace("phone", null),
        _ => CalendarReading.Web(settings.Address) is null ? new BookingPlace("place", settings.Address) : new BookingPlace("video", null),
    };

    private static BookingPlace Agreed(BookingDetails details) => details.Where switch
    {
        MeetingPlaces.Meet => new BookingPlace("meet", details.Video),
        MeetingPlaces.Phone => new BookingPlace("phone", details.Phone),
        _ => CalendarReading.Web(details.Address) is { } call ? new BookingPlace("video", call) : new BookingPlace("place", details.Address),
    };

    private sealed record Wants(Instant Start, string Name, string Email, string? Phone, IReadOnlyList<BookingAnswer> Answers);

    /// <summary>What a booker sent, checked against what they were asked.</summary>
    private static Wants Wanted(MeetingSettings settings, BookingRequest request)
    {
        static LibraryException Invalid(string why) => new(why, "invalid");
        var start = Moments.Read(request.Start) ?? throw NotAMoment();
        var name = Line(request.Name);
        if (name.Length is 0 or > 100) throw Invalid("Enter your name.");
        // It's in the title of an email to whatever address was typed, which is no place for somebody's advertisement.
        if (WebAddress().IsMatch(name)) throw Invalid("Enter your name, without a web address.");
        var email = (request.Email ?? "").Trim();
        if (email.Length > 254 || !MailboxAddress.TryParse(email, out var mailbox) || mailbox.Address != email || !mailbox.Domain.Contains('.')
            || email.Any(letter => char.IsWhiteSpace(letter) || char.IsControl(letter) || letter is '"' or ';' or ':' or ',' or '<' or '>'))
            throw Invalid("Enter your email address, such as you@example.com.");
        string? phone = null;
        if (settings.Where == MeetingPlaces.Phone)
        {
            phone = Line(request.Phone);
            if (!Phone().IsMatch(phone) || phone.Count(char.IsAsciiDigit) < 5) throw Invalid("Enter a phone number to be called on.");
        }
        var answers = new List<BookingAnswer>();
        foreach (var question in settings.Questions)
        {
            var said = request.Answers?.GetValueOrDefault(question.Id);
            var answer = question.Long ? Lines(said, 2000) : Line(said);
            if (!question.Long && answer.Length > 300) answer = answer[..300];
            if (answer.Length == 0 && question.Required) throw Invalid($"Answer “{question.Label}”.");
            if (answer.Length > 0) answers.Add(new BookingAnswer(question.Label, answer));
        }
        return new Wants(start, name, email, phone, answers);
    }

    /// <summary>What goes in the event's notes: what it's for, what the booker said, and their link.</summary>
    private static string Notes(BookingDetails details, string link)
    {
        var said = details.Answers.Select(answer => answer.Answer.Contains('\n') ? $"{answer.Question}\n{answer.Answer}" : $"{answer.Question}: {answer.Answer}");
        var parts = new[] { details.About, string.Join('\n', said), $"{ManageWords} {link}" };
        // Never taken for HTML by whatever shows them: words is all they are.
        return string.Join("\n\n", parts.Where(part => part.Length > 0)).Replace('<', '‹').Replace('>', '›');
    }

    /// <summary>One line of words, with nothing in it that isn't one.</summary>
    private static string Line(string? text) =>
        string.Join(' ', new string([.. (text ?? "").Select(letter => char.IsControl(letter) ? ' ' : letter)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string Lines(string? text, int most)
    {
        var lines = new string([.. (text ?? "").Replace("\r\n", "\n").Where(letter => letter == '\n' || !char.IsControl(letter))]).Trim();
        return lines.Length > most ? lines[..most] : lines;
    }

    private async Task<IDisposable> TurnAsync(string userId, CancellationToken cancellationToken)
    {
        SemaphoreSlim turns;
        lock (_lock) turns = _turns.TryGetValue(userId, out var known) ? known : _turns[userId] = new SemaphoreSlim(1, 1);
        if (!await turns.WaitAsync(TimeSpan.FromMinutes(1), cancellationToken)) throw new LibraryException("Uncloud is busy with other bookings. Try again in a moment.", "calendar_unreachable");
        return new Turn(turns);
    }

    private sealed class Turn(SemaphoreSlim turns) : IDisposable
    {
        public void Dispose() => turns.Release();
    }

    private static string Context(string userId, string booking) => $"{userId}:booking:{booking}";

    private static LibraryException NotThere() => new("There’s nothing to book here. Check the link, or ask whoever sent it for another.", "not_found");
    private static LibraryException NotFree() => new("That time isn’t free any more. Choose another.", "conflict");
    private static LibraryException NotAMoment() => new("Give a moment with its offset, such as 2026-12-14T09:00:00Z.", "invalid");

    [GeneratedRegex("^[A-Za-z0-9-]{16,64}$")]
    private static partial Regex Asked();

    [GeneratedRegex(@"^[0-9+(][0-9+().\-/ x#]{4,39}$")]
    private static partial Regex Phone();

    [GeneratedRegex(@"://|\bwww\.|\b[a-z0-9-]+\.(com|net|org|io|ru|cn|xyz|top|info|biz|shop|site|online|link|co)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();
}
