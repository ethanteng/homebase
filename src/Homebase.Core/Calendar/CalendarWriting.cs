using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Homebase.Core.Accounts;
using NodaTime;
using NodaTime.Text;

namespace Homebase.Core.Calendar;

/// <summary>An event as its provider has it now, to keep in the copy as any other is.</summary>
/// <param name="Series">For one time of a repeating event that Google keeps on its own, the event.</param>
internal sealed record RemoteEvent(string Remote, string? Tag, string Format, string Body, string? Series = null);

/// <summary>
/// Writing to one account's calendars (docs/calendar.md, Booking and Answering invitations), the same whoever keeps
/// them. Nothing is written over a version of an event that wasn't read first: where somebody has changed it
/// meanwhile, the answer is null, and it's for the caller to read it again.
/// </summary>
internal abstract class CalendarWriting
{
    /// <summary>What the provider will know a new event by, for an id of Uncloud's own.</summary>
    public abstract string PlaceFor(string calendar, string id);

    /// <summary>An event as it is now, or null when it has gone.</summary>
    public abstract Task<RemoteEvent?> ReadAsync(string calendar, string remote, CancellationToken cancellationToken);

    /// <summary>
    /// Puts a meeting in a calendar, whose provider invites its guest. One that's there already, from being asked for
    /// twice or from an answer that got lost, isn't put in again: it's answered as it is.
    /// </summary>
    public abstract Task<RemoteEvent> AddAsync(string calendar, NewMeeting meeting, CancellationToken cancellationToken);

    /// <summary>Moves a meeting, its provider telling its guest. Null when it isn't as it was read.</summary>
    public abstract Task<RemoteEvent?> MoveAsync(string calendar, RemoteEvent now, Instant start, Instant end, string zone, CancellationToken cancellationToken);

    /// <summary>Deletes a meeting, its provider telling its guest. False when it isn't as it was read.</summary>
    public abstract Task<bool> RemoveAsync(string calendar, RemoteEvent now, CancellationToken cancellationToken);

    /// <summary>One time of a repeating event, for a provider that keeps each as an event of its own; null for one that keeps them in the event.</summary>
    public virtual Task<RemoteEvent?> TimeAsync(string calendar, RemoteEvent series, EventTime original, CancellationToken cancellationToken) =>
        Task.FromResult<RemoteEvent?>(null);

    /// <summary>Whether the provider is still making the video call that was asked for.</summary>
    public virtual bool IsMaking(RemoteEvent written) => false;

    /// <summary>Gives the person's answer to an event they were asked to, its provider telling the organiser.</summary>
    /// <param name="own">The person's addresses there, which say which guest is them.</param>
    /// <param name="only">One time of a repeating event, as it was read from <paramref name="now"/>; null for the whole of it.</param>
    /// <param name="changed">Whether that time is kept on its own already.</param>
    /// <returns>The event to keep; null when it isn't as it was read.</returns>
    public abstract Task<RemoteEvent?> AnswerAsync(string calendar, RemoteEvent now, IReadOnlyCollection<string> own, string answer, Happening? only,
        bool changed, CancellationToken cancellationToken);

    /// <summary>A server that gives an event no tag can't be told which version is being written over, so nothing is.</summary>
    protected static string Tag(RemoteEvent now) =>
        string.IsNullOrWhiteSpace(now.Tag) || now.Tag.Trim() == "*"
            ? throw new LibraryException("Your calendar’s server doesn’t say when an event changes, so Uncloud can’t safely change it.", "calendar_refused")
            : now.Tag;

    protected static LibraryException NotAsked() => new("You aren’t among this event’s guests, so there’s nobody to answer.", "calendar_refused");
}

/// <summary>Through Google's API, which tells an event's people of what's done to it.</summary>
internal sealed class GoogleWriting(GoogleApi google) : CalendarWriting
{
    // Google takes ids of digits and the letters a to v, which hex is.
    public override string PlaceFor(string calendar, string id) => id;

    public override async Task<RemoteEvent?> ReadAsync(string calendar, string remote, CancellationToken cancellationToken) =>
        await google.EventAsync(calendar, remote, cancellationToken) is { Gone: false } found ? Kept(found) : null;

    public override async Task<RemoteEvent> AddAsync(string calendar, NewMeeting meeting, CancellationToken cancellationToken)
    {
        JsonObject Body(bool meet)
        {
            var body = new JsonObject
            {
                ["id"] = meeting.Id,
                ["summary"] = meeting.Title,
                ["start"] = Time(meeting.Start, meeting.Zone),
                ["end"] = Time(meeting.End, meeting.Zone),
                // The meeting itself reminds the person, once.
                ["reminders"] = new JsonObject { ["useDefault"] = !meeting.IsBlock },
            };
            if (meeting.IsBlock)
            {
                body["visibility"] = "private";
                return body;
            }
            // Google reads notes as HTML, so what somebody typed is written as the words it is.
            body["description"] = string.Join("<br>", meeting.Notes.Split('\n').Select(System.Net.WebUtility.HtmlEncode));
            body["attendees"] = new JsonArray([new JsonObject { ["email"] = meeting.GuestEmail, ["displayName"] = meeting.GuestName },
                .. meeting.Others.Select(email => new JsonObject { ["email"] = email })]);
            if (meeting.Location is not null) body["location"] = meeting.Location;
            if (meet)
                body["conferenceData"] = new JsonObject
                {
                    ["createRequest"] = new JsonObject
                    {
                        ["requestId"] = meeting.Id,
                        ["conferenceSolutionKey"] = new JsonObject { ["type"] = "hangoutsMeet" },
                    },
                };
            return body;
        }

        GoogleEvent? added;
        try { added = await google.AddAsync(calendar, Body(meeting.Meet), cancellationToken); }
        // Some accounts can't have a Meet made, and Google won't have the rest of it either: the meeting matters more.
        catch (LibraryException error) when (meeting.Meet && error.Code == "calendar_refused")
        {
            added = await google.AddAsync(calendar, Body(meet: false), cancellationToken);
        }
        added ??= await google.EventAsync(calendar, meeting.Id, cancellationToken);
        if (added is null or { Gone: true }) throw new LibraryException("Google Calendar didn’t keep that booking. Try again.", "calendar_unreachable");
        // Google can still be making the Meet as it answers. A moment or two is all it takes.
        for (var tries = 0; meeting.Meet && tries < 3 && Pending(added.Body); tries++)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(700), cancellationToken);
                added = await google.EventAsync(calendar, meeting.Id, cancellationToken) ?? added;
            }
            // It's booked whatever becomes of asking; the copy has the Meet once it's next looked at.
            catch (Exception error) when (error is LibraryException or CalendarBusyException or CalendarRefusedException or OperationCanceledException) { break; }
        }
        return Kept(added);
    }

    public override bool IsMaking(RemoteEvent written) => Pending(written.Body);

    private static bool Pending(string body) => GoogleApi.Json(body) is { ValueKind: JsonValueKind.Object } json
        && json.TryGetProperty("conferenceData", out var conference) && conference.TryGetProperty("createRequest", out var request)
        && request.TryGetProperty("status", out var status) && CalendarReading.Text(status, "statusCode") == "pending";

    public override async Task<RemoteEvent?> MoveAsync(string calendar, RemoteEvent now, Instant start, Instant end, string zone, CancellationToken cancellationToken) =>
        await google.ChangeAsync(calendar, now.Remote, Tag(now), new JsonObject { ["start"] = Time(start, zone), ["end"] = Time(end, zone) }, cancellationToken)
            is { Gone: false } moved ? Kept(moved) : null;

    public override Task<bool> RemoveAsync(string calendar, RemoteEvent now, CancellationToken cancellationToken) =>
        google.DeleteAsync(calendar, now.Remote, Tag(now), cancellationToken);

    public override async Task<RemoteEvent?> AnswerAsync(string calendar, RemoteEvent now, IReadOnlyCollection<string> own, string answer, Happening? only,
        bool changed, CancellationToken cancellationToken)
    {
        var json = JsonNode.Parse(now.Body)!.AsObject();
        if (json["attendees"] is not JsonArray attendees
            || attendees.OfType<JsonObject>().FirstOrDefault(guest => guest["self"]?.GetValueKind() == JsonValueKind.True) is not { } me) throw NotAsked();
        me["responseStatus"] = answer;
        var body = new JsonObject();
        if (json["attendeesOmitted"]?.GetValueKind() == JsonValueKind.True)
        {
            // Too many guests to have been given them all: only the person's own answer is sent, and said to be.
            body["attendeesOmitted"] = true;
            body["attendees"] = new JsonArray(me.DeepClone());
        }
        else body["attendees"] = attendees.DeepClone();
        return await google.ChangeAsync(calendar, now.Remote, Tag(now), body, cancellationToken) is { } kept ? Kept(kept) : null;
    }

    /// <summary>Google gives each time of a repeating event an id of its own, found by when its rules put it.</summary>
    public override async Task<RemoteEvent?> TimeAsync(string calendar, RemoteEvent series, EventTime original, CancellationToken cancellationToken)
    {
        var when = original.Day
            ? original.At.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : InstantPattern.ExtendedIso.Format(original.ToInstant(DateTimeZone.Utc));
        return await google.TimeAsync(calendar, series.Remote, when, cancellationToken) is { } time ? Kept(time) : throw CalendarReader.Missing();
    }

    private static RemoteEvent Kept(GoogleEvent found) => new(found.Id, found.Tag, CalendarReading.Google, found.Body, found.Series);

    private static JsonObject Time(Instant at, string zone)
    {
        var there = at.InZone(CalendarZones.Find(zone) ?? DateTimeZone.Utc);
        return new JsonObject { ["dateTime"] = OffsetDateTimePattern.Rfc3339.Format(there.ToOffsetDateTime()), ["timeZone"] = zone };
    }
}

/// <summary>Over CalDAV, whose servers that handle invitations tell an event's people of what's written (RFC 6638).</summary>
internal sealed class CalDavWriting(CalDav dav, string organizer, TimeProvider clock) : CalendarWriting
{
    public override string PlaceFor(string calendar, string id) => CalDav.PlaceFor(calendar, id);

    public override async Task<RemoteEvent?> ReadAsync(string calendar, string remote, CancellationToken cancellationToken)
    {
        var (events, gone) = await dav.EventsAsync(calendar, [new DavEntry(remote, remote, null)], cancellationToken);
        if (events.FirstOrDefault(each => each.Key == remote) is { Body: { } body } found) return new RemoteEvent(remote, found.Tag, CalendarReading.Ics, body);
        return gone.Contains(remote) ? null : throw new LibraryException("Your calendar’s server couldn’t give Uncloud that event just now. Try again.", "calendar_unreachable");
    }

    public override async Task<RemoteEvent> AddAsync(string calendar, NewMeeting meeting, CancellationToken cancellationToken)
    {
        var place = PlaceFor(calendar, meeting.Id);
        var body = CalendarIcs.Meeting(meeting, organizer, clock.GetUtcNow());
        var made = await dav.WriteAsync(calendar, place, null, body, cancellationToken);
        return made
            ? await AsKeptAsync(calendar, place, body, cancellationToken)
            : await ReadAsync(calendar, place, cancellationToken) ?? throw new LibraryException("Your calendar’s server didn’t keep that booking. Try again.", "calendar_unreachable");
    }

    public override async Task<RemoteEvent?> MoveAsync(string calendar, RemoteEvent now, Instant start, Instant end, string zone, CancellationToken cancellationToken)
    {
        var body = CalendarIcs.Moved(now.Body, start, end, asking: true, clock.GetUtcNow())
            ?? throw new LibraryException("This meeting repeats now, so it can’t be moved from here.", "calendar_refused");
        return await dav.WriteAsync(calendar, now.Remote, Tag(now), body, cancellationToken) ? await AsKeptAsync(calendar, now.Remote, body, cancellationToken) : null;
    }

    public override Task<bool> RemoveAsync(string calendar, RemoteEvent now, CancellationToken cancellationToken) =>
        dav.DeleteAsync(calendar, now.Remote, Tag(now), cancellationToken);

    public override async Task<RemoteEvent?> AnswerAsync(string calendar, RemoteEvent now, IReadOnlyCollection<string> own, string answer, Happening? only,
        bool changed, CancellationToken cancellationToken)
    {
        var body = CalendarIcs.Answered(now.Body, own, answer, only, changed, clock.GetUtcNow()) ?? throw NotAsked();
        return await dav.WriteAsync(calendar, now.Remote, Tag(now), body, cancellationToken) ? await AsKeptAsync(calendar, now.Remote, body, cancellationToken) : null;
    }

    /// <summary>
    /// What the server made of something written, which can be more than was sent. It's written whatever becomes of
    /// asking: then it's kept as it was sent, without a tag, and read again at the next look.
    /// </summary>
    private async Task<RemoteEvent> AsKeptAsync(string calendar, string place, string body, CancellationToken cancellationToken)
    {
        try
        {
            if (await ReadAsync(calendar, place, cancellationToken) is { } kept) return kept;
        }
        catch (Exception error) when (error is LibraryException or CalendarBusyException or CalendarRefusedException or OperationCanceledException) { }
        return new RemoteEvent(place, null, CalendarReading.Ics, body);
    }
}

/// <summary>
/// In the person's own calendar, which is here: what's written is kept at once, by the same rules as at a provider, and
/// nobody is told of it.
/// </summary>
/// <param name="reminders">How long before a meeting booked into it the person is reminded of it, as of any new event.</param>
internal sealed class OwnWriting(CalendarIndex index, TimeProvider clock, IReadOnlyList<int> reminders) : CalendarWriting
{
    private readonly StoredCalendar _own = index.Own();

    /// <summary>A new mark for what's written, which says whether it's been written over since.</summary>
    public static string NewTag() => Guid.NewGuid().ToString("N");

    public override string PlaceFor(string calendar, string id) => id;

    public override Task<RemoteEvent?> ReadAsync(string calendar, string remote, CancellationToken cancellationToken) =>
        Task.FromResult(index.Raw(_own.Id, remote));

    public override Task<RemoteEvent> AddAsync(string calendar, NewMeeting meeting, CancellationToken cancellationToken) => Task.FromResult(index.Together(() =>
    {
        if (index.Raw(_own.Id, meeting.Id) is { } there) return there;
        var added = new RemoteEvent(meeting.Id, NewTag(), CalendarReading.Ics, CalendarIcs.Meeting(meeting, null, clock.GetUtcNow(), reminders));
        index.Keep(_own.Id, added);
        return added;
    }));

    public override Task<RemoteEvent?> MoveAsync(string calendar, RemoteEvent now, Instant start, Instant end, string zone, CancellationToken cancellationToken) =>
        Task.FromResult(index.Together(() =>
        {
            if (index.Raw(_own.Id, now.Remote)?.Tag != now.Tag) return null;
            var body = CalendarIcs.Moved(now.Body, start, end, asking: false, clock.GetUtcNow())
                ?? throw new LibraryException("This meeting repeats now, so it can’t be moved from here.", "calendar_refused");
            var moved = now with { Tag = NewTag(), Body = body };
            index.Keep(_own.Id, moved);
            // It's whoever booked it that moved it, so what its person had seen was of another time.
            index.NotReminded(_own.Id, moved.Remote);
            return moved;
        }));

    public override Task<bool> RemoveAsync(string calendar, RemoteEvent now, CancellationToken cancellationToken) => Task.FromResult(index.Together(() =>
    {
        if (index.Raw(_own.Id, now.Remote) is not { } there || there.Tag != now.Tag) return false;
        index.Drop(_own.Id, now.Remote);
        return true;
    }));

    public override Task<RemoteEvent?> AnswerAsync(string calendar, RemoteEvent now, IReadOnlyCollection<string> own, string answer, Happening? only,
        bool changed, CancellationToken cancellationToken) => throw NotAsked();
}

/// <summary>Opens an account to write to, and puts into words what goes wrong while it's written to.</summary>
public sealed class CalendarWriter(CalendarAccountStore accounts, GoogleSignIn google, HostService host, CalendarOptions options, CalendarPreferences preferences) : IDisposable
{
    private readonly CalendarHttp _http = new(options);

    public void Dispose() => _http.Dispose();

    /// <summary>
    /// Does this to an account's calendars. It goes on to the end though whoever asked stops waiting: what's written
    /// is written, and has to be kept here too. What went wrong comes back in words; <c>calendar_unreachable</c> when
    /// there's no knowing whether it was done.
    /// </summary>
    internal async Task<T> DoAsync<T>(CalendarAccount account, Func<CalendarWriting, CancellationToken, Task<T>> work)
    {
        if (account.Kind == CalendarKind.Own)
        {
            using var index = new CalendarStore(UserPaths.RootFor(host.RequireRoot(), account.UserId)).Open();
            return await work(new OwnWriting(index, options.Clock, preferences.Reminders(account.UserId)), CancellationToken.None);
        }
        if (account.NeedsSignIn || accounts.Secret(account) is not { } secret)
            throw new LibraryException($"{account.Provider.Name} has to be connected again.", "calendar_refused");
        using var limit = new CancellationTokenSource(options.WriteLimit);
        try { return await work(Open(account, secret), limit.Token); }
        catch (CalendarRefusedException refused) { throw new LibraryException(refused.Message, "calendar_refused"); }
        catch (CalendarBusyException busy) { throw new LibraryException(busy.Message, "calendar_unreachable"); }
        catch (OperationCanceledException)
        {
            throw new LibraryException($"{account.Provider.Name} didn’t respond in time. Try again in a moment.", "calendar_unreachable");
        }
    }

    private CalendarWriting Open(CalendarAccount account, string secret)
    {
        switch (account.Kind)
        {
            case CalendarKind.Google:
                string? token = null;
                return new GoogleWriting(new GoogleApi(_http, async (another, cancellationToken) =>
                    another || token is null ? token = (await google.RefreshAsync(account.GoogleApp, secret, cancellationToken)).Access : token));
            case CalendarKind.CalDav:
                return new CalDavWriting(new CalDav(_http, account.Provider, account.Server!, account.Username ?? account.Address, secret), account.Address, options.Clock);
            default:
                throw new LibraryException("Nothing can be written to a calendar that’s kept by a link.", "calendar_refused");
        }
    }
}
