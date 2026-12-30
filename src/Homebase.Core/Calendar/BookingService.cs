using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;
using MimeKit;
using NodaTime;
using Homebase.Core.Calls;

namespace Homebase.Core.Calendar;

/// <summary>Where a meeting is, in as much as whoever is asking may know.</summary>
/// <param name="Kind"><c>meet</c>, <c>call</c> for one of Uncloud's own, <c>video</c> for another, <c>place</c>, or <c>phone</c> for a call to the booker.</param>
/// <param name="Text">The place, or the number; and once it's booked, the call's address.</param>
public sealed record BookingPlace(string Kind, string? Text);

/// <summary>A person's booking page: who they are, and what they can be booked for.</summary>
/// <param name="Path">Their part of the address as it is now, which the one asked for may have been before.</param>
public sealed record BookingPage(string With, string Path, IReadOnlyList<BookingPageType> Types);

public sealed record BookingPageType(string Path, string Name, string About, int Minutes, BookingPlace Place);

/// <summary>One thing to book, before a time is chosen.</summary>
/// <param name="Invitees">The most people it can invite, whoever books among them.</param>
/// <param name="Next">The first time there is, or null when there's none.</param>
/// <param name="Until">The last day it can be booked on, in its own time zone.</param>
public sealed record BookingOffer(string With, string Person, string Path, string Name, string About, int Minutes, BookingPlace Place, string Zone,
    IReadOnlyList<MeetingQuestion> Questions, int Invitees, string? Next, string Until);

/// <summary>What a booker sends.</summary>
/// <param name="Request">The page's own id for it, the same each time it's sent, so it's booked once.</param>
/// <param name="Others">Whoever else they're inviting, by their addresses.</param>
/// <param name="Instead">The ids of what the same page sent before and couldn't be told had been booked, which this is in place of.</param>
public sealed record BookingRequest(string? Start = null, string? Name = null, string? Email = null, string? Phone = null,
    IReadOnlyDictionary<string, string?>? Answers = null, string? Request = null, IReadOnlyList<string?>? Instead = null, IReadOnlyList<string?>? Others = null);

/// <summary>A booking as its booker sees it.</summary>
/// <param name="Others">Everybody else who was invited, by their addresses.</param>
/// <param name="State"><c>booked</c>, <c>cancelled</c>, or <c>past</c>.</param>
/// <param name="CancelledBy"><c>booker</c> or <c>person</c>.</param>
/// <param name="Movable">Whether another time can be chosen for it.</param>
/// <param name="Cancellable">Whether it can be cancelled from here: not one the person has made more of since, or whose calendar is no longer here.</param>
/// <param name="Manage">What their link to it ends in.</param>
/// <param name="Invited">Whether the calendar it's in has invited them, by email: not one in the person's own Uncloud calendar.</param>
public sealed record BookedMeeting(string With, string Type, string About, string Start, string End, BookingPlace Place, string Zone, string Name,
    string Email, IReadOnlyList<string> Others, string State, string? CancelledBy, string? Reason, bool Movable, bool Cancellable, string? Manage, bool Invited);

/// <summary>
/// Booking (docs/calendar.md, Booking links): each person's meeting types, the pages people outside the house book them
/// from, and the bookings, each an event in the person's own calendar whose provider sends the invitation.
/// </summary>
public sealed partial class BookingService(UserStore users, CalendarPeople people, CalendarAccountStore accounts, CalendarEngine engine, CalendarWriter writer,
    BookingNames names, BookingLimits limits, SecretProtector protector, CalendarOptions options, ILogger<BookingService> logger, BookingPush? push = null,
    BookingBlocks? blocks = null, OwnGuests? guests = null, CallService? calls = null, CallRooms? rooms = null)
{
    /// <summary>The most days of free times asked for at once: a month, and the weeks either side that its page shows.</summary>
    public const int MostDays = 42;

    /// <summary>What the booker's own link is called in the invitation.</summary>
    internal const string ManageWords = "Cancel or reschedule:";

    private readonly Lock _lock = new();
    /// <summary>Serializes bookings with local event writes so availability stays valid until the booking is reserved.</summary>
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
        if (type.Settings.Where == MeetingPlaces.Call && calls?.On != true) return "Calls are turned off here, so whoever books this can’t join one.";
        return Unknown(index, userId, type.Settings) is { } why ? $"{why}, and until it is there are no times to book."
            : type.MeetRefused ? "Google didn’t make a Meet for the last booking." : null;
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

    /// <summary>
    /// Makes another like a meeting type, just after it among them: called what it's called and "copy", with an address
    /// from that, and turned off, so nobody books it before it's been changed. Turned off, it needn't be bookable as it is,
    /// as turning one off needn't, so a copy of one that has something wrong with it can still be made.
    /// </summary>
    public JsonObject CopyType(string userId, string id, string at)
    {
        using var index = engine.StoreFor(userId).Open();
        return index.Together(() =>
        {
            var types = index.MeetingTypes();
            var from = types.FirstOrDefault(type => type.Id == id) ?? throw NoType();
            var last = types.Last(type => type.Family == from.Family);
            var stem = from.CopyStem ?? BookingWords.CopyStem(from.Settings.Name);
            var made = from.Settings with { Name = BookingWords.Copy(from.Settings.Name, [.. types.Select(type => type.Settings.Name)], stem), On = false };
            var copy = Guid.NewGuid().ToString("N");
            var path = BookingWords.From(made.Name, 50) is { Length: > 0 } words ? words : "meeting";
            for (var number = 1; !index.SetMeetingType(copy, made, number == 1 ? path : $"{path}-{number}", from.CreatedAt); number++) { }
            index.SetMeetingCopy(copy, last, stem, made.Name);
            var view = Describe(index, userId, names.NameOf(userId), at, index.MeetingTypes().First(type => type.Id == copy));
            view["insertAfter"] = last.Id;
            return view;
        });
    }

    private void Place(CalendarIndex index, string id, MeetingSettings settings, string path)
    {
        if (!BookingWords.IsPath(path)) throw new LibraryException("Use lower-case letters, digits and hyphens for the end of the link, such as 30-minutes.", "invalid");
        if (!index.SetMeetingType(id, settings, path, Now)) throw new LibraryException("Another of your booking links has that address, or had it.", "invalid");
    }

    /// <summary>
    /// The calendar a first meeting type is booked into: the main one that can be, of Google's if there is one, for its
    /// Meet, and the person's own only when there's no other, since nobody who books is emailed from that.
    /// </summary>
    private (StoredCalendar Calendar, CalendarAccount Account)? Usual(CalendarIndex index, string userId)
    {
        var known = accounts.For(userId).Append(CalendarAccount.Own(userId)).ToDictionary(account => account.Id, StringComparer.Ordinal);
        return index.Calendars().Where(calendar => calendar is { Writable: true, Owned: true } && known.ContainsKey(calendar.Account))
            .Select(calendar => ((StoredCalendar, CalendarAccount)?)(calendar, known[calendar.Account]))
            .OrderByDescending(each => each!.Value.Item2.Kind == CalendarKind.Google).ThenBy(each => each!.Value.Item2.Kind == CalendarKind.Own)
            .ThenByDescending(each => each!.Value.Item1.Main).FirstOrDefault();
    }

    private MeetingSettings Allowed(CalendarIndex index, string userId, MeetingSettings settings)
    {
        if (index.Calendar(settings.Calendar) is not { Writable: true } calendar || accounts.Find(userId, calendar.Account) is not { } account)
            throw new LibraryException("Choose a calendar for bookings to go into that Uncloud can write to.", "invalid");
        if (settings.Where == MeetingPlaces.Meet && account.Kind != CalendarKind.Google)
            throw new LibraryException("A Google Meet needs bookings to go into a Google calendar.", "invalid");
        if (settings.Where == MeetingPlaces.Call) calls?.RequireOn();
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
            .Where(state => state.State != BookingState.Lost && state.End > start && state.Start < end).OrderBy(state => state.Start)
            .Select(state => BookingView.Of(index, state))];
    }

    /// <summary>Cancels one of the person's bookings, as its booker could: its event goes, and its provider tells them.</summary>
    public async Task<BookingView> CancelAsync(string userId, string id, string? reason, CancellationToken cancellationToken)
    {
        using var turn = await TurnAsync(userId, cancellationToken);
        using var index = engine.StoreFor(userId).Open();
        var booking = index.Booking(id) ?? throw new LibraryException("There’s no such booking.", "not_found");
        return BookingView.Of(index, await CancelAsync(index, userId, booking, BookingState.Person, reason));
    }

    private async Task<BookingState> CancelAsync(CalendarIndex index, string userId, StoredBooking booking, string by, string? reason)
    {
        var now = Of(index, booking);
        // Asked twice, or cancelled meanwhile: it's done either way.
        if (!now.On) return now;
        if (now.Repeats) throw Repeating();
        if (now.End.ToDateTimeOffset() <= Now) throw new LibraryException("That meeting has already been.", "invalid");
        var (calendar, account) = Held(now, userId);
        // Whose doing it is, and why, kept before it's done: when the provider's answer is lost, the copy finds it gone.
        booking = booking with { CancelledBy = by, Reason = Lines(reason, 500) is { Length: > 0 } why ? why : null };
        index.SetBooking(booking);
        // As it was, for whoever booked it to be told it's off: in the person's own calendar, it's gone once it's removed.
        var was = calendar.Remote == CalendarAccount.OwnId ? index.Event(calendar.Id, now.Remote)?.Read : null;
        bool there;
        try
        {
            there = await writer.DoAsync(account, async (writing, limit) =>
            {
                // Read first, and again if somebody is changing it at that moment, so it's the meeting that's there that goes.
                for (var tries = 0; tries < 3; tries++)
                    if (await writing.ReadAsync(calendar.Remote, now.Remote, limit) is not { } found) return false;
                    else if (!IsOne(found, calendar)) throw Repeating();
                    else if (await writing.RemoveAsync(calendar.Remote, found, limit)) return true;
                throw new LibraryException("That meeting is being changed. Try again in a moment.", "calendar_unreachable");
            });
        }
        catch (LibraryException error) when (error.Code != "calendar_unreachable")
        {
            // It's still there, and nobody's cancelling was it.
            index.SetBooking(booking with { CancelledBy = null, Reason = null });
            throw;
        }
        var cancelled = booking with { State = StoredBooking.Cancelled, Start = now.Start.ToDateTimeOffset(), End = now.End.ToDateTimeOffset(), CancelledAt = Now };
        index.Together(() =>
        {
            if (booking.Details.Emailed is { } from && was is not null && users.Find(userId) is { } owner)
                guests?.Booked(index, userId, from, now.Remote, $"{booking.Details.Type} – {Shown(owner)}", booking.Details.Zone, CalendarLetters.Kind.Cancelled, was);
            // One whose provider turns out never to have had it was never a booking to have cancelled.
            if (!there && booking.State == StoredBooking.Writing) index.RemoveBooking(booking.Id);
            else index.SetBooking(cancelled);
            index.Drop(calendar.Id, now.Remote);
        });
        engine.Changed(userId);
        return Of(index, cancelled);
    }

    /// <summary>
    /// Whether an event at its provider is the one meeting that was booked. Made to repeat, it's the person's whole series,
    /// and one that can't be read could be: neither is a button's, or a booker's link's, to delete or move.
    /// </summary>
    private static bool IsOne(RemoteEvent there, StoredCalendar calendar) =>
        BookingState.IsOne(CalendarReading.Read(there.Format, there.Body, [], calendar.Zone));

    private static LibraryException Repeating() => new("This meeting repeats now, so it can only be changed in the calendar it’s in.", "invalid");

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
        return new BookingPage(Shown(owner), current,
            [.. types.Select(type => new BookingPageType(type.Path, type.Settings.Name, type.Settings.About, type.Settings.Minutes, Offered(type.Settings)))]);
    }

    /// <summary>
    /// What a page is called, for a link to it that's shown before it's opened: the web app calls it the same once it is.
    /// Without a path, the person's own page.
    /// </summary>
    public string Title(string name, string? path)
    {
        var (owner, _) = Owner(name);
        using var index = engine.StoreFor(owner.Id).Open();
        var what = path is not null ? Open(index, path).Settings.Name
            : index.MeetingTypes().Any(type => type.Settings is { On: true, Listed: true }) ? "Book a time" : throw NotThere();
        return Shown(owner) is { Length: > 0 } who ? $"{what} with {who}" : what;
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
        return new BookingOffer(Shown(owner), current, type.Path, settings.Name, settings.About, settings.Minutes, Offered(settings), settings.Zone,
            settings.Questions, settings.Invitees, next is { } first ? Moments.Said(first) : null, until.ToString("uuuu-MM-dd", CultureInfo.InvariantCulture));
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
        if (before is not null && Of(index, before) is { State: StoredBooking.Booked or StoredBooking.Cancelled } kept)
            return Booked(index, owner, Found(index, owner.Id, kept));
        var wanted = before is null
            ? Wanted(settings, request)
            : new Wants(Instant.FromDateTimeOffset(before.Start), before.Name, before.Email, before.Details.Others ?? [], before.Details.Phone, before.Details.Answers);
        if (before is not null && Moments.Read(request.Start) != wanted.Start) throw new LibraryException("Reload the page and try again.", "invalid");
        if (before is not null)
        {
            // A retry can only write the event that was originally attempted, wherever the link now sends new bookings.
            settings = settings with { Calendar = before.Calendar, Minutes = (int)(before.End - before.Start).TotalMinutes,
                Zone = before.Details.Zone, Before = before.Details.Before, After = before.Details.After };
            type = type with { Settings = settings };
        }

        // Something went wrong, and they've chosen another time since: what may have been booked then is let go of first.
        foreach (var earlier in (request.Instead ?? []).Take(10).Where(earlier => earlier != request.Request).Distinct())
            if (earlier is not null && index.BookingAsked(type.Id, earlier) is { } other)
                try { await CancelAsync(index, owner.Id, other, BookingState.Booker, null); }
                catch (LibraryException error)
                {
                    logger.LogWarning(error, "What a booker sent before couldn't be let go of");
                    // One the person has made something else of since is theirs now, and nothing to this.
                    if (error.Code != "invalid") throw NotNow();
                }

        if (Target(index, owner.Id, settings) is not { } target || (before is not null && target.Calendar.Remote != before.CalendarRemote))
            throw before is null ? NotFree() : NotNow();
        if (before is null && !IsFree(index, owner.Id, type, wanted.Start, null)) throw NotFree();
        var uncount = limits.Book(address, type.Id);
        var since = Now;
        var looked = await engine.LookAsync(LookAt(index, settings, target.Calendar), options.LastLook);
        var held = before is null ? null : Of(index, before);
        if (held is { State: StoredBooking.Booked or StoredBooking.Cancelled }) return Booked(index, owner, Found(index, owner.Id, held));

        var id = before?.Id ?? Guid.NewGuid().ToString("N");
        var token = before is null ? BookingNames.NewToken() : protector.Open(before.Token, Context(owner.Id, id)) ?? throw NotNow();
        var details = before?.Details ?? new BookingDetails(settings.Name, settings.About, settings.Where, settings.Where switch
            {
                MeetingPlaces.Address => settings.Address,
                // A call of its own, whose link opens for as long as the event has it.
                MeetingPlaces.Call when rooms is not null => $"{at}/call/{rooms.NewLink(owner.Id, CallRooms.Event)}",
                _ => null,
            }, null,
            wanted.Phone, settings.Zone, settings.Before, settings.After, wanted.Answers, wanted.Others.Count > 0 ? wanted.Others : null);
        var booking = before ?? new StoredBooking(id, type.Id, request.Request, StoredBooking.Writing, wanted.Start.ToDateTimeOffset(),
            (wanted.Start + Duration.FromMinutes(settings.Minutes)).ToDateTimeOffset(), target.Calendar.Id, target.Calendar.Remote, "", wanted.Name, wanted.Email,
            details, protector.Seal(token, Context(owner.Id, id)), Now, Now);
        var meeting = new NewMeeting(id, $"{details.Type} – {wanted.Name}", wanted.Start, Instant.FromDateTimeOffset(booking.End), details.Zone,
            Notes(details, $"{at}/book/manage/{token}"), details.Where switch
            {
                MeetingPlaces.Address or MeetingPlaces.Call => details.Address,
                MeetingPlaces.Phone => details.Phone,
                _ => null,
            }, details.Where == MeetingPlaces.Meet, Shown(owner), wanted.Name, wanted.Email, wanted.Others);
        // A copy may already know that the provider moved the first write to another calendar.
        var reading = held is { Event: not null, Calendar: { } foundCalendar }
            ? (Calendar: foundCalendar, Account: accounts.Find(owner.Id, foundCalendar.Account) ?? throw NotNow())
            : target;
        RemoteEvent written;
        var making = false;
        try
        {
            written = await writer.DoAsync(reading.Account, async (writing, limit) =>
            {
                if (before is not null)
                {
                    var remote = held?.Event?.Remote ?? before.Remote;
                    if (await writing.ReadAsync(reading.Calendar.Remote, remote, limit) is { } found)
                    {
                        making = writing.IsMaking(found);
                        return found;
                    }
                }
                // Only a new write needs fresh availability. A lost acknowledgement can be recovered even while a busy calendar is down.
                if (reading.Calendar.Id != target.Calendar.Id || !Fresh(index, settings, target.Calendar.Id, looked, since))
                {
                    uncount();
                    throw NotNow();
                }
                if (!IsFree(index, owner.Id, type, wanted.Start, held))
                {
                    uncount();
                    throw NotFree();
                }
                // The invitation contains the manage link, so keep it and the booking before sending.
                names.AddLink(token, owner.Id, id);
                booking = booking with { Remote = writing.PlaceFor(target.Calendar.Remote, id), WrittenAt = Now };
                index.Together(() =>
                {
                    index.SetBooking(booking);
                    // As the booking link is now: what's changed of it later is for what's booked from then on.
                    if (before is null)
                        foreach (var calendar in Blocked(index, settings, target.Calendar)) index.WantBlock(id, calendar);
                });
                if (settings.Block) blocks?.Wake(owner.Id);
                var added = await writing.AddAsync(target.Calendar.Remote, meeting, limit);
                making = writing.IsMaking(added);
                return added;
            });
        }
        catch (LibraryException error) when (error.Code != "conflict")
        {
            logger.LogWarning(error, "A booking couldn't be written to calendar account {Account}", reading.Account.Id);
            // Refused the first time it's asked, it isn't there. Anything else leaves that to be seen, and the time held
            // until it is: an earlier try can have got there, whatever is said of this one.
            if (error.Code == "calendar_refused" && before is null)
            {
                index.RemoveBooking(id);
                names.RemoveLink(token);
            }
            engine.Poke(reading.Account.Id);
            throw NotNow();
        }
        var read = CalendarReading.Read(written.Format, written.Body, [], reading.Calendar.Zone)?.Main;
        var video = details.Where == MeetingPlaces.Meet ? read?.Video : null;
        var zone = CalendarZones.Find(details.Zone) ?? DateTimeZone.Utc;
        // Booked into the person's own calendar, whoever booked it is emailed from the person's own Mail, where they have it.
        var emailed = reading.Calendar.Remote == CalendarAccount.OwnId && before?.Details.Emailed is null ? guests?.Senders(owner.Id).FirstOrDefault()?.Address
            : before?.Details.Emailed;
        booking = booking with { State = StoredBooking.Booked, Calendar = reading.Calendar.Id, CalendarRemote = reading.Calendar.Remote,
            Remote = written.Remote, WrittenAt = Now, Details = details with { Video = video, Emailed = emailed },
            Start = read?.Start.ToInstant(zone).ToDateTimeOffset() ?? booking.Start, End = read?.End.ToInstant(zone).ToDateTimeOffset() ?? booking.End };
        index.Together(() =>
        {
            index.SetBooking(booking);
            index.Keep(reading.Calendar.Id, written);
            // Still being made, it isn't refused: the copy has it once it's there.
            if (details.Where == MeetingPlaces.Meet && type.Settings.Where == MeetingPlaces.Meet && !making)
                index.SetMeetRefused(type.Id, video is null);
            if (emailed is not null && before?.Details.Emailed is null)
                guests?.Booked(index, owner.Id, emailed, written.Remote, $"{details.Type} – {Shown(owner)}", details.Zone, CalendarLetters.Kind.New, null);
        });
        engine.Changed(owner.Id);
        push?.Arrived(owner.Id);
        return Booked(index, owner, Of(index, booking));
    }

    /// <summary>
    /// A booking whose provider's answer was lost, found since in the copy as its page sends it again. The person hasn't
    /// been told of it, which they are once: it's kept as booked from then.
    /// </summary>
    private BookingState Found(CalendarIndex index, string userId, BookingState state)
    {
        if (state is not { State: StoredBooking.Booked, Booking.State: StoredBooking.Writing }) return state;
        index.SetBooking(state.Booking with { State = StoredBooking.Booked });
        push?.Arrived(userId);
        return state;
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
        // Theirs to ask for, rather than to do, once the person has made something else of it.
        if (state.On && !Cancellable(owner.Id, state)) throw new LibraryException($"This can’t be cancelled from here any more. Ask {Shown(owner)} to.", "invalid");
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
        var since = Now;
        var looked = await engine.LookAsync(LookAt(index, type.Settings, state.Calendar!), options.LastLook);
        // The person may have cancelled it, or moved it, since.
        state = Known(index, id);
        if (Movable(index, owner.Id, state) is not { } current)
        {
            uncount();
            throw NotFree();
        }
        type = current;
        if (!Fresh(index, type.Settings, state.Calendar!.Id, looked, since))
        {
            uncount();
            throw new LibraryException("This couldn’t be moved just now. Try again in a moment.", "calendar_unreachable");
        }
        if (!IsFree(index, owner.Id, type, start, state))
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
                    if (await writing.ReadAsync(calendar.Remote, state.Remote, limit) is not { } there)
                        throw new LibraryException("That meeting isn’t in the calendar any more.", "calendar_refused");
                    else if (!IsOne(there, calendar)) throw Repeating();
                    else if (await writing.MoveAsync(calendar.Remote, there, start, end, type.Settings.Zone, limit) is { } kept) return kept;
                throw new LibraryException("That meeting is being changed. Try again in a moment.", "calendar_unreachable");
            });
        }
        catch (LibraryException error)
        {
            logger.LogWarning(error, "A booking couldn't be moved in calendar account {Account}", account.Id);
            engine.Poke(account.Id);
            throw new LibraryException("This couldn’t be moved just now. Try again in a moment.", "calendar_unreachable");
        }
        var booking = state.Booking with { State = StoredBooking.Booked, Start = start.ToDateTimeOffset(), End = end.ToDateTimeOffset(), WrittenAt = Now,
            // Where it is now, when the person has moved it to another of their calendars; and nobody is cancelling it.
            Calendar = calendar.Id, CalendarRemote = calendar.Remote, Remote = moved.Remote, CancelledBy = null, Reason = null };
        index.Together(() =>
        {
            index.SetBooking(booking);
            index.Keep(calendar.Id, moved);
            if (booking.Details.Emailed is { } from && calendar.Remote == CalendarAccount.OwnId)
                guests?.Booked(index, owner.Id, from, moved.Remote, $"{booking.Details.Type} – {Shown(owner)}", booking.Details.Zone, CalendarLetters.Kind.Changed, null);
        });
        engine.Changed(owner.Id);
        return Booked(index, owner, Of(index, booking));
    }

    /// <summary>
    /// A booking as a calendar file, for a booker whose provider's invitation doesn't come or isn't wanted. One that wasn't
    /// invited has nothing else with their link to it, so it's in this.
    /// </summary>
    /// <param name="at">Where that link is opened.</param>
    public string File(string token, string at)
    {
        var (owner, id) = Manager(token);
        using var index = engine.StoreFor(owner.Id).Open();
        var state = Known(index, id);
        var details = state.Booking.Details;
        var place = Agreed(details, state.Event);
        // The id Google gives what's added with one, so the invitation and this are one event in the booker's calendar.
        // Invited by a provider, rather than from the person's own Mail with the event's own name and their link in it.
        var invited = state.Booking.CalendarRemote != CalendarAccount.OwnId;
        var uid = invited && state.Booking.Remote == id ? $"{id}@google.com" : id;
        return CalendarIcs.ToKeep(uid, $"{details.Type} – {Shown(owner)}", state.Start, state.End, place.Text,
            invited ? details.About : Notes(details with { Answers = [] }, $"{at}/book/manage/{token}"),
            state.State == StoredBooking.Cancelled, Now);
    }

    // How all of it is worked out

    private BookedMeeting Booked(CalendarIndex index, UserAccount owner, BookingState state)
    {
        var booking = state.Booking;
        return new BookedMeeting(Shown(owner), booking.Details.Type, booking.Details.About, Moments.Said(state.Start), Moments.Said(state.End),
            Agreed(booking.Details, state.Event), booking.Details.Zone, booking.Name, booking.Email, booking.Details.Others ?? [],
            !state.On ? StoredBooking.Cancelled : state.End.ToDateTimeOffset() <= Now ? "past" : StoredBooking.Booked,
            state.CancelledBy, state.CancelledBy == BookingState.Booker ? booking.Reason : null, Movable(index, owner.Id, state) is not null,
            Cancellable(owner.Id, state), protector.Open(booking.Token, Context(owner.Id, booking.Id)), Invited(state));
    }

    /// <summary>Whether whoever booked it hears of it, and of what becomes of it, from the calendar it's in.</summary>
    internal static bool Invited(BookingState state) => state.Booking.CalendarRemote != CalendarAccount.OwnId || state.Booking.Details.Emailed is not null;

    /// <summary>What to call the person to whoever is booking them. They have a name by the time anybody can.</summary>
    private string Shown(UserAccount owner) => names.Shown(owner) ?? "";

    /// <summary>Whether it's still one meeting, in a calendar that can be written to.</summary>
    private bool Cancellable(string userId, BookingState state) =>
        state is { On: true, Repeats: false, Calendar: { } calendar } && state.End.ToDateTimeOffset() > Now && accounts.Find(userId, calendar.Account) is { NeedsSignIn: false };

    /// <summary>What a booking can be moved among the times of: its meeting type, while that's still to be booked and it hasn't begun.</summary>
    private StoredMeetingType? Movable(CalendarIndex index, string userId, BookingState state) =>
        Cancellable(userId, state) && state.Start.ToDateTimeOffset() > Now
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

    /// <summary>
    /// The calendars a booking's time is blocked out on besides the one it goes into: those it can't be booked over that
    /// can be written to, each once though two of the person's accounts have it.
    /// </summary>
    private static IEnumerable<StoredCalendar> Blocked(CalendarIndex index, MeetingSettings settings, StoredCalendar into) => !settings.Block ? []
        : Counted(index, settings).Where(calendar => calendar.Writable && StoredBlock.NameOf(calendar) != StoredBlock.NameOf(into))
            .OrderByDescending(calendar => calendar.Owned).DistinctBy(StoredBlock.NameOf);

    private static HashSet<string> LookAt(CalendarIndex index, MeetingSettings settings, StoredCalendar destination) =>
        Counted(index, settings).Append(destination).Select(calendar => calendar.Account).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Whether every calendar that's needed was looked at just now. An account's look can finish with one of its calendars
    /// not read, and can find a new one. One with an event in it that its server can't give was read all the same: that
    /// event stays as it was last known, and would otherwise stop every booking for as long as it's there.
    /// </summary>
    private static bool Fresh(CalendarIndex index, MeetingSettings settings, long destination, IReadOnlySet<string> looked, DateTimeOffset since) =>
        index.Calendar(destination) is { } target && Counted(index, settings).Append(target)
            .All(calendar => looked.Contains(calendar.Account) && calendar.CheckedAt >= since);

    /// <summary>
    /// Why there's no saying when the person is free, for them to put right, or null when there is: a calendar that counts
    /// has never been copied, or can't be any more. Nothing is offered then, since nothing could be booked.
    /// </summary>
    private string? Unknown(CalendarIndex index, string userId, MeetingSettings settings)
    {
        var known = accounts.For(userId).ToDictionary(account => account.Id, StringComparer.Ordinal);
        foreach (var calendar in Counted(index, settings))
        {
            if (known.GetValueOrDefault(calendar.Account) is { NeedsSignIn: true } account) return $"{account.Name ?? account.Address} has to be connected again";
            if (calendar.CopiedAt is null) return $"{calendar.Name} hasn’t been copied yet";
            if (Now - calendar.CheckedAt > options.KnownFor) return $"{calendar.Name} hasn’t been readable for a while";
        }
        return null;
    }

    private bool IsFree(CalendarIndex index, string userId, StoredMeetingType type, Instant start, BookingState? except) =>
        Free(index, userId, type, start, start + Duration.FromMilliseconds(1), except).Contains(start);

    private IReadOnlyList<Instant> Free(CalendarIndex index, string userId, StoredMeetingType type, Instant from, Instant to, BookingState? except)
    {
        var counted = Counted(index, type.Settings);
        if (Target(index, userId, type.Settings) is null || Unknown(index, userId, type.Settings) is not null) return [];
        return BookingTimes.Free(type.Settings, InTheWay(index, type, counted, from, to, except), Instant.FromDateTimeOffset(Now), from, to);
    }

    private InTheWay InTheWay(CalendarIndex index, StoredMeetingType type, List<StoredCalendar> counted, Instant from, Instant to, BookingState? except)
    {
        // Whole days and times on nobody's clock are the person's own, which is where the meeting type is.
        var viewer = CalendarZones.Find(type.Settings.Zone) ?? DateTimeZone.Utc;
        var (early, late) = (from - Duration.FromDays(2), to + Duration.FromDays(2));
        var busy = new List<Taken>();
        var done = new HashSet<long>();
        // A booking is counted below, whatever calendars its time is blocked out on, and one being moved isn't in its own way.
        var blockedOut = index.Blocks();
        foreach (var stored in index.Touching([.. counted.Select(calendar => calendar.Id)], (early - Duration.FromDays(2)).ToUnixTimeMilliseconds(), (late + Duration.FromDays(2)).ToUnixTimeMilliseconds()))
        {
            var (row, series) = CalendarReader.Whole(index, stored);
            if (!done.Add(row.Id) || (except?.Event is { } own && own.Id == row.Id) || CalendarReader.BlockOf(blockedOut, row, series) is not null) continue;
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
        MeetingPlaces.Call => new BookingPlace("call", null),
        MeetingPlaces.Phone => new BookingPlace("phone", null),
        _ => BookingWords.HasLink(settings.Address) ? new BookingPlace("video", null) : new BookingPlace("place", settings.Address),
    };

    /// <param name="now">Its event, whose Meet can have been made since it was booked.</param>
    private static BookingPlace Agreed(BookingDetails details, StoredEvent? now) => details.Where switch
    {
        MeetingPlaces.Meet => new BookingPlace("meet", now?.Read.Main?.Video ?? details.Video),
        MeetingPlaces.Call => new BookingPlace("call", details.Address),
        MeetingPlaces.Phone => new BookingPlace("phone", details.Phone),
        _ => CalendarReading.Web(details.Address) is { } call ? new BookingPlace("video", call) : new BookingPlace("place", details.Address),
    };

    private sealed record Wants(Instant Start, string Name, string Email, IReadOnlyList<string> Others, string? Phone, IReadOnlyList<BookingAnswer> Answers);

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
        if (!IsAddress(email)) throw Invalid("Enter your email address, such as you@example.com.");
        // One left blank is nobody, and one typed twice is one person.
        var others = (request.Others ?? []).Select(other => (other ?? "").Trim()).Where(other => other.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(other => !other.Equals(email, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.FirstOrDefault(other => !IsAddress(other)) is { } wrong) throw Invalid($"“{(wrong.Length > 60 ? wrong[..60] + "…" : wrong)}” isn’t an email address.");
        if (others.Count >= settings.Invitees)
            throw Invalid(settings.Invitees == 1 ? "Only you can be invited to this." : $"At most {settings.Invitees} people can be invited, you among them.");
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
        return new Wants(start, name, email, others, phone, answers);
    }

    /// <summary>Whether this is one address, with nothing in it that would be anything else in an invitation.</summary>
    private static bool IsAddress(string email) =>
        email.Length <= 254 && MailboxAddress.TryParse(email, out var mailbox) && mailbox.Address == email && mailbox.Domain.Contains('.')
        && !email.Any(letter => char.IsWhiteSpace(letter) || char.IsControl(letter) || letter is '"' or ';' or ':' or ',' or '<' or '>');

    /// <summary>What goes in the event's notes: what it's for, what the booker said, and their link.</summary>
    private static string Notes(BookingDetails details, string link)
    {
        var said = details.Answers.Select(answer => answer.Answer.Contains('\n') ? $"{answer.Question}\n{answer.Answer}" : $"{answer.Question}: {answer.Answer}");
        var parts = new[] { details.About, string.Join('\n', said), $"{ManageWords} {link}" };
        // Never taken for HTML by whatever shows them: words is all they are.
        return string.Join("\n\n", parts.Where(part => part.Length > 0)).Replace('<', '‹').Replace('>', '›');
    }

    /// <summary>One line of words, with nothing in it that isn't one.</summary>
    internal static string Line(string? text) =>
        string.Join(' ', new string([.. (text ?? "").Select(letter => char.IsControl(letter) ? ' ' : letter)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string Lines(string? text, int most)
    {
        var lines = new string([.. (text ?? "").Replace("\r\n", "\n").Where(letter => letter == '\n' || !char.IsControl(letter))]).Trim();
        return lines.Length > most ? lines[..most] : lines;
    }

    internal async Task<IDisposable> TurnAsync(string userId, CancellationToken cancellationToken)
    {
        SemaphoreSlim turns;
        lock (_lock) turns = _turns.TryGetValue(userId, out var known) ? known : _turns[userId] = new SemaphoreSlim(1, 1);
        if (!await turns.WaitAsync(TimeSpan.FromMinutes(1), cancellationToken)) throw new LibraryException("Uncloud is busy updating the calendar. Try again in a moment.", "calendar_unreachable");
        // Turned off or deleted while this waited, nothing more is written for them.
        try { Active(userId); }
        catch
        {
            turns.Release();
            throw;
        }
        return new Turn(turns);
    }

    private sealed class Turn(SemaphoreSlim turns) : IDisposable
    {
        public void Dispose() => turns.Release();
    }

    private static string Context(string userId, string booking) => $"{userId}:booking:{booking}";

    private static LibraryException NotThere() => new("There’s nothing to book here. Check the link, or ask whoever sent it for another.", "not_found");
    private static LibraryException NotNow() => new("This couldn’t be booked just now. Try again in a moment.", "calendar_unreachable");
    private static LibraryException NotFree() => new("That time isn’t free any more. Choose another.", "conflict");
    private static LibraryException NotAMoment() => new("Give a moment with its offset, such as 2026-12-14T09:00:00Z.", "invalid");

    [GeneratedRegex("^[A-Za-z0-9-]{16,64}$")]
    private static partial Regex Asked();

    [GeneratedRegex(@"^[0-9+(][0-9+().\-/ x#]{4,39}$")]
    private static partial Regex Phone();

    [GeneratedRegex(@"://|\bwww\.|\b[a-z0-9-]+\.(com|net|org|io|ru|cn|xyz|top|info|biz|shop|site|online|link|co)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();
}
