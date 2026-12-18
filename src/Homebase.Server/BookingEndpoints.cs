using System.Text;
using System.Text.Json.Nodes;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Calendar;
using Microsoft.Data.Sqlite;

namespace Homebase.Server;

/// <summary>
/// Booking links (docs/calendar.md, Booking links). Under /api/calendar, each person's own: their name in the address, their
/// meeting types and what's been booked. Under /api/book, the pages people outside the house book from, which need no
/// session: the address is what they go by, and a booker's own link is the whole of the key to their booking.
/// </summary>
internal static class BookingEndpoints
{
    /// <summary>What's answered without a session.</summary>
    public const string Open = "/api/book";

    /// <summary>What a booker's own link has where a name would be.</summary>
    private const string Manage = "manage";

    /// <param name="linkBase">Where the links made here are opened: the host's address from outside, or this page's.</param>
    /// <param name="reachable">Whether anybody outside the house can open them, which needs Access from anywhere.</param>
    public static void MapBooking(this WebApplication app, Func<HttpRequest, string> linkBase, Func<bool> reachable)
    {
        // ───────────── The person's own ─────────────

        // Their name in the address, or one to offer until they've chosen, and what bookers see them called. With try,
        // whether they could have that one in the address.
        app.MapGet("/api/calendar/name", (HttpContext context, string? @try, CurrentUser user, BookingNames names) =>
        {
            if (@try is not null) return Results.Ok(new { name = @try, problem = names.WhyNot(user.Id, @try) });
            var name = names.NameOf(user.Id);
            return Results.Ok(Named(context, user, names, name));
        });
        app.MapPut("/api/calendar/name", (ChooseName request, HttpContext context, CurrentUser user, BookingNames names) =>
        {
            names.Choose(user.Account, request.Name, request.Shown);
            return Results.Ok(Named(context, user, names, names.NameOf(user.Id)));
        });

        object Named(HttpContext context, CurrentUser user, BookingNames names, string? name) => new
        {
            name,
            shown = names.Shown(user.Account),
            suggestion = name is null ? names.Suggest(user.Id, user.Account.DisplayName) : null,
            // What a link starts with, whoever's it is.
            at = $"{linkBase(context.Request)}/book/",
            reachable = reachable(),
        };

        app.MapGet("/api/calendar/meeting-types", (HttpContext context, CurrentUser user, BookingService bookings) =>
            Results.Ok(bookings.Types(user.Id, linkBase(context.Request))));
        app.MapPost("/api/calendar/meeting-types", (JsonObject request, HttpContext context, CurrentUser user, BookingService bookings) =>
            Results.Ok(bookings.AddType(user.Id, request, linkBase(context.Request))));
        // What's said is changed, null included, and the rest stays.
        app.MapPatch("/api/calendar/meeting-types/{id}", (string id, JsonObject request, HttpContext context, CurrentUser user, BookingService bookings) =>
            Results.Ok(bookings.ChangeType(user.Id, id, request, linkBase(context.Request))));
        // Another like it, just after it and turned off, with a name and an address of its own.
        app.MapPost("/api/calendar/meeting-types/{id}/duplicate", (string id, HttpContext context, CurrentUser user, BookingService bookings) =>
            Results.Ok(bookings.CopyType(user.Id, id, linkBase(context.Request))));
        // Its link stops at once. What's been booked through it stays.
        app.MapDelete("/api/calendar/meeting-types/{id}", (string id, CurrentUser user, BookingService bookings) =>
        {
            bookings.RemoveType(user.Id, id);
            return Results.Ok(new { deleted = true });
        });

        // What's been booked, from now on unless it's said from when.
        app.MapGet("/api/calendar/bookings", (string? from, string? to, CurrentUser user, BookingService bookings) =>
            Results.Ok(bookings.Bookings(user.Id, from, to)));
        app.MapPost("/api/calendar/bookings/{id}/cancel", async (string id, CancelBooking? request, CurrentUser user, BookingService bookings,
            CancellationToken cancellationToken) =>
            Results.Ok(await bookings.CancelAsync(user.Id, id, request?.Reason, cancellationToken)));

        // ───────────── For bookers ─────────────

        // The page itself, sent with what it's for in its title, so a link in a message says so before it's opened. Whatever
        // stops that being known, such as a link that leads nowhere or somebody guessing at them, the page is sent as the rest
        // of the web app is, and says what's wrong once it's open. A booker's own link is theirs, and names nobody.
        app.MapMethods("/book/{name}/{type?}", [HttpMethods.Get, HttpMethods.Head], async (string name, string? type, HttpContext context,
            IWebHostEnvironment web, BookingService bookings, BookingLimits limits, LoginThrottle throttle, CancellationToken cancellationToken) =>
        {
            var file = web.WebRootFileProvider.GetFileInfo("index.html");
            if (!file.Exists) return Results.NotFound();
            using var reader = new StreamReader(file.CreateReadStream());
            var page = await reader.ReadToEndAsync(cancellationToken);
            (name, type) = (name.ToLowerInvariant(), type?.ToLowerInvariant());
            if (name != Manage)
                try
                {
                    limits.Ask(context.Connection.RemoteIpAddress);
                    page = BookingPreview.Named(page, Known(context, throttle, limits, Link(name, type), () => bookings.Title(name, type)));
                }
                catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException or SqliteException) { }
            // Its scripts are named by version, so one kept from before would ask for ones that have gone.
            context.Response.Headers.CacheControl = "no-cache";
            return Results.Content(page, "text/html; charset=utf-8");
        });

        app.MapGet(Open + "/{name}", (string name, HttpContext context, BookingService bookings, BookingLimits limits, LoginThrottle throttle) =>
        {
            limits.Ask(context.Connection.RemoteIpAddress);
            return Results.Ok(Known(context, throttle, limits, Link(name), () => bookings.Page(name)));
        });

        app.MapGet(Open + "/{name}/{type}", (string name, string type, HttpContext context, BookingService bookings, BookingLimits limits, LoginThrottle throttle) =>
        {
            limits.Ask(context.Connection.RemoteIpAddress);
            return Results.Ok(Known(context, throttle, limits, Link(name, type), () => bookings.Offer(name, type)));
        });

        // The free start times in a range of at most 42 days, as moments: the page shows them in whatever zone the booker is in.
        app.MapGet(Open + "/{name}/{type}/times", (string name, string type, string? from, string? to, string? zone, HttpContext context,
            BookingService bookings, BookingLimits limits, LoginThrottle throttle) =>
        {
            limits.Ask(context.Connection.RemoteIpAddress);
            return Results.Ok(new { times = Known(context, throttle, limits, Link(name, type), () => bookings.Times(name, type, from, to, zone)) });
        });

        app.MapPost(Open + "/{name}/{type}", async (string name, string type, BookingRequest request, HttpContext context, BookingService bookings,
            BookingLimits limits, LoginThrottle throttle, CancellationToken cancellationToken) =>
        {
            var address = context.Connection.RemoteIpAddress;
            limits.Ask(address);
            return Results.Ok(await KnownAsync(context, throttle, limits, Link(name, type), () => bookings.BookAsync(name, type, request, address, linkBase(context.Request), cancellationToken)));
        });

        app.MapGet(Open + "/manage/{token}", (string token, HttpContext context, BookingService bookings, BookingLimits limits, LoginThrottle throttle) =>
        {
            limits.Ask(context.Connection.RemoteIpAddress);
            return Results.Ok(Known(context, throttle, limits, Link(Manage, token), () => bookings.Managed(token)));
        });

        app.MapGet(Open + "/manage/{token}/times", (string token, string? from, string? to, string? zone, HttpContext context,
            BookingService bookings, BookingLimits limits, LoginThrottle throttle) =>
        {
            limits.Ask(context.Connection.RemoteIpAddress);
            return Results.Ok(new { times = Known(context, throttle, limits, Link(Manage, token), () => bookings.ManagedTimes(token, from, to, zone)) });
        });

        // The meeting as a calendar file, to open in whatever calendar the booker uses.
        app.MapGet(Open + "/manage/{token}/calendar", (string token, HttpContext context, BookingService bookings, BookingLimits limits, LoginThrottle throttle) =>
        {
            limits.Ask(context.Connection.RemoteIpAddress);
            return Results.File(Encoding.UTF8.GetBytes(Known(context, throttle, limits, Link(Manage, token), () => bookings.File(token, linkBase(context.Request)))), "text/calendar; charset=utf-8", "meeting.ics");
        });

        app.MapPost(Open + "/manage/{token}/cancel", async (string token, CancelBooking? request, HttpContext context, BookingService bookings,
            BookingLimits limits, LoginThrottle throttle, CancellationToken cancellationToken) =>
        {
            limits.Ask(context.Connection.RemoteIpAddress);
            return Results.Ok(await KnownAsync(context, throttle, limits, Link(Manage, token), () => bookings.CancelManagedAsync(token, request?.Reason, cancellationToken)));
        });

        app.MapPost(Open + "/manage/{token}/move", async (string token, MoveBooking request, HttpContext context, BookingService bookings,
            BookingLimits limits, LoginThrottle throttle, CancellationToken cancellationToken) =>
        {
            var address = context.Connection.RemoteIpAddress;
            limits.Ask(address);
            return Results.Ok(await KnownAsync(context, throttle, limits, Link(Manage, token), () => bookings.MoveManagedAsync(token, request.Start, address, cancellationToken)));
        });
    }

    /// <summary>
    /// An address that leads nowhere counts against whoever asked as a wrong password does, so nobody can go looking for
    /// people who take bookings, or for somebody's booking.
    /// </summary>
    private static async Task<T> KnownAsync<T>(HttpContext context, LoginThrottle throttle, BookingLimits limits, string link, Func<Task<T>> work)
    {
        // As these pages' other limits count it: somebody with an IPv6 address has more of them than could ever be slowed.
        var address = BookingLimits.From(context.Connection.RemoteIpAddress);
        try { throttle.RequireAllowed(null, address); }
        catch (LibraryException) { throw new LibraryException("Too many links that don’t lead anywhere. Wait a few minutes and try again.", "too_many_attempts"); }
        try { return await work(); }
        catch (LibraryException error) when (error.Code == "not_found")
        {
            if (limits.Missed(context.Connection.RemoteIpAddress, link)) throttle.RecordFailure(null, address);
            throw;
        }
    }

    private static T Known<T>(HttpContext context, LoginThrottle throttle, BookingLimits limits, string link, Func<T> work) =>
        KnownAsync(context, throttle, limits, link, () => Task.FromResult(work())).GetAwaiter().GetResult();

    /// <summary>A link as its misses are counted, the same for the page and for what the page asks.</summary>
    private static string Link(string name, string? rest = null) => $"{name}/{rest}".ToLowerInvariant();
}

public sealed record ChooseName(string? Name = null, string? Shown = null);
public sealed record CancelBooking(string? Reason = null);
public sealed record MoveBooking(string? Start = null);
