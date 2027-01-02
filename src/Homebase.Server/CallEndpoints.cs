using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Calendar;
using Homebase.Core.Calls;
using Homebase.Core.Chat;

namespace Homebase.Server;

/// <summary>
/// Calls (docs/calls.md). Under /api/calls, for accounts: what's happening, today's, and rooms. Under /api/call, which needs
/// no session: a call's own page, where the link is what gets somebody to the door, and what they're given on their way in
/// says who they are from then on. A conversation's call is under Chat's own API, which is where a guest of a channel is
/// known; and the switch for the host is under /api/host.
/// </summary>
internal static class CallEndpoints
{
    /// <summary>What's answered without a session.</summary>
    public const string Open = "/api/call";

    /// <summary>The call page's address, the only one that may reach the video server.</summary>
    public const string Page = "/call";

    /// <param name="linkBase">Where links made here are opened: the host's address from outside, or this page's.</param>
    /// <param name="reachable">Whether anybody outside the house can open them, which needs Access from anywhere.</param>
    public static void MapCalls(this WebApplication app, Func<HttpRequest, string> linkBase, Func<bool> reachable)
    {
        // ───────────── For the household ─────────────

        // What's happening now that they could join, their events today with a call, and their rooms.
        app.MapGet("/api/calls", (DateOnly? day, string? zone, HttpContext context, CurrentUser user, CallService calls, CallRooms rooms,
            CalendarCalls calendar, BookingNames names, ChatService chat, ChatPeople chatters) =>
        {
            calls.RequireOn();
            var today = calendar.Today(user.Id, day ?? DateOnly.FromDateTime(DateTime.UtcNow), zone);
            var invited = today.Select(each => KeyOf(each.Token)).ToHashSet(StringComparer.Ordinal);
            var chats = chatters.IsOn(user.Id);
            // A conversation's is for whoever is in it now, whoever has been on it. Anybody here can walk into a room, and any other
            // is for whoever has its link.
            var now = calls.Happening().Where(call => call.Place.Key.StartsWith(CallPlace.Chat, StringComparison.Ordinal)
                ? chats && chat.IsIn(user.Id, call.Place.Key[CallPlace.Chat.Length..])
                : call.Place.Key.StartsWith(CallPlace.Room, StringComparison.Ordinal) || call.UserIds.Contains(user.Id) || call.Place.OwnerId == user.Id || invited.Contains(call.Place.Key));
            var at = linkBase(context.Request);
            return Results.Ok(new
            {
                at,
                reachable = reachable(),
                now = now.Select(call => new
                {
                    title = call.Place.Title, path = call.Place.Path, startedAt = call.StartedAt, people = call.People.Select(person => person.Name),
                }),
                today = today.Select(each => new
                {
                    id = each.Event, title = each.Title, allDay = each.AllDay, start = each.Start, end = each.End, path = $"{Page}/{each.Token}", with = each.With,
                    on = calls.Count(KeyOf(each.Token)),
                }),
                rooms = rooms.Of(user.Id, Suggested(user, names)).Select(room => View(room, at, calls)),
            });
        });

        // A call there and then, and the link to it.
        app.MapPost("/api/calls", (HttpContext context, CurrentUser user, CallService calls, CallRooms rooms) =>
        {
            calls.RequireOn();
            var path = $"{Page}/{rooms.NewLink(user.Id, CallRooms.Now)}";
            return Results.Ok(new { path, link = linkBase(context.Request) + path });
        });

        app.MapPost("/api/calls/rooms", (NewCallRoom request, HttpContext context, CurrentUser user, CallService calls, CallRooms rooms) =>
        {
            calls.RequireOn();
            return Results.Ok(View(rooms.Add(user.Id, request.Name), linkBase(context.Request), calls));
        });
        app.MapPatch("/api/calls/rooms/{id}", (string id, ChangeCallRoom request, HttpContext context, CurrentUser user, CallService calls, CallRooms rooms, Places places) =>
        {
            calls.RequireOn();
            var room = rooms.Change(user.Id, id, request.Name, request.Ask, request.NewLink);
            // Whoever has the old link isn't to be on the call by it either.
            if (request.NewLink) calls.End(CallPlace.Room + id);
            else if (places.Of(room) is { } place) calls.Update(place);
            return Results.Ok(View(room, linkBase(context.Request), calls));
        });
        app.MapDelete("/api/calls/rooms/{id}", (string id, CurrentUser user, CallService calls, CallRooms rooms) =>
        {
            calls.RequireOn();
            rooms.Remove(user.Id, id);
            calls.End(CallPlace.Room + id);
            return Results.Ok(new { deleted = true });
        });

        // The phone this session is signed in on, to tell when somebody's at a room of theirs (docs/calls.md, The iPhone app),
        // as Mail's is: one for each session, gone with it, and removed by the app when they're turned off there.
        app.MapPut("/api/calls/device", (CallDeviceRequest request, CurrentUser user, CallService calls, CallDevices devices, CallOptions options) =>
        {
            calls.RequireOn();
            devices.Register(user.Id, user.Token, request.Token ?? "", request.Sandbox == true, options.Clock.GetUtcNow());
            return Results.Ok(new { registered = true });
        });
        app.MapDelete("/api/calls/device", (CurrentUser user, CallDevices devices) => Results.Ok(new { removed = devices.Forget(user.Token) }));

        // ───────────── The call's own page ─────────────

        // What a link is to, and who this browser is already: a guest says who they are, and may have to ask to be let in.
        app.MapGet(Open + "/at/{path}", (string path, HttpContext context, Places places) =>
        {
            var place = places.At(path, context);
            var name = Account(context)?.Account.DisplayName;
            return Results.Ok(new { title = place.Title, name, guest = name is null, ask = name is null && place.Ask, link = linkBase(context.Request) + place.Path });
        });
        app.MapPost(Open + "/at/{path}/join", async (string path, JoinCall request, HttpContext context, Places places, CallService calls, CancellationToken cancellationToken) =>
            Results.Ok(await calls.JoinAsync(places.At(path, context), Caller(Account(context), request.Name), context.Connection.RemoteIpAddress, cancellationToken)));
        app.MapPost(Open + "/at/{path}/wait", async (string path, CallTicketRequest request, HttpContext context, Places places, CallService calls, CancellationToken cancellationToken) =>
            Results.Ok(await calls.WaitAsync(places.At(path, context), request.Ticket, cancellationToken)));

        // The same for a conversation's, for whoever is in it, a channel's guests included. Starting one says so there.
        const string conversation = "/api/chat/conversations/{id}/call";
        app.MapGet(conversation, (string id, ChatAsker asker, Places places) =>
            Results.Ok(new { title = places.Conversation(asker.Caller, id).Title, name = asker.Caller.Name, guest = asker.Caller.Guest, ask = false, link = (string?)null }));
        app.MapPost(conversation + "/join", async (string id, HttpContext context, ChatAsker asker, Places places, CallService calls, ChatService chat,
            CancellationToken cancellationToken) =>
        {
            var place = places.Conversation(asker.Caller, id);
            var answer = await calls.JoinAsync(place, new CallCaller(Clip(asker.Caller.Name), asker.Account?.Id, asker.Account is null ? asker.Caller.Id : null), context.Connection.RemoteIpAddress, cancellationToken);
            // They're on it by now, so not being able to say so there is no reason to keep from them how to get in.
            try { if (answer.Started) chat.CallStarted(asker.Caller, id); }
            catch (Exception error) { app.Logger.LogWarning(error, "Couldn't say in a conversation that a call has started there"); }
            return Results.Ok(answer);
        });
        app.MapPost(conversation + "/wait", async (string id, CallTicketRequest request, ChatAsker asker, Places places, CallService calls, CancellationToken cancellationToken) =>
            Results.Ok(await calls.WaitAsync(places.Conversation(asker.Caller, id), request.Ticket, cancellationToken)));

        // From here on a page goes by the ticket it was given, wherever the call is. A page that closes says so on its way out.
        app.MapPost(Open + "/beat", async (BeatCall request, CallService calls, CancellationToken cancellationToken) =>
            Results.Ok(await calls.BeatAsync(request.Ticket, request.Version, cancellationToken)));
        app.MapPost(Open + "/again", async (CallTicketRequest request, CallService calls, CancellationToken cancellationToken) =>
            Results.Ok(await calls.AgainAsync(request.Ticket, cancellationToken)));
        app.MapPost(Open + "/leave", (CallTicketRequest request, CallService calls) => { calls.Leave(request.Ticket); return Results.Ok(new { done = true }); });
        app.MapPost(Open + "/give-up", (CallTicketRequest request, CallService calls) => { calls.GiveUp(request.Ticket); return Results.Ok(new { done = true }); });
        app.MapPost(Open + "/answer", (AnswerKnock request, CallService calls) => { calls.Answer(request.Ticket, request.Id, request.LetIn); return Results.Ok(new { done = true }); });
        app.MapPost(Open + "/remove", async (AnswerKnock request, CallService calls, CancellationToken cancellationToken) =>
        {
            await calls.RemoveAsync(request.Ticket, request.Id, cancellationToken);
            return Results.Ok(new { done = true });
        });

        // ───────────── For administrators ─────────────

        app.MapGet("/api/host/calls", (CallService calls) => Results.Ok(new { on = calls.On, reachable = reachable() }));
        app.MapPut("/api/host/calls", (TurnCalls request, CallService calls, ChatService chat) =>
        {
            calls.Turn(request.On);
            // Chat's apps show its button by what its list says.
            chat.SettingsChanged();
            return Results.Ok(new { on = calls.On, reachable = reachable() });
        });
    }

    private static object View(CallRoom room, string at, CallService calls) => new
    {
        id = room.Id, name = room.Name, own = room.Own, ask = room.Ask, path = $"{Page}/{room.Path}", link = $"{at}{Page}/{room.Path}",
        on = calls.Count(CallPlace.Room + room.Id), waiting = calls.AtTheDoor(CallPlace.Room + room.Id),
    };

    /// <summary>What their own room's link could end in: the name they've chosen for their booking links, or one from theirs.</summary>
    private static string? Suggested(CurrentUser user, BookingNames names) => names.NameOf(user.Id) ?? names.Suggest(user.Id, user.Account.DisplayName);

    private static string KeyOf(string token) => CallPlace.Link + CallRooms.Hash(token);

    private static CurrentUser? Account(HttpContext context) => context.Items[CurrentUser.Key] as CurrentUser;

    private static CallCaller Caller(CurrentUser? account, string? name) => account is null ? new CallCaller(name ?? "", null) : new CallCaller(Clip(account.Account.DisplayName), account.Id);

    private static string Clip(string name) => name.Length <= CallService.LongestName ? name : name[..CallService.LongestName];

    /// <summary>Where a call is, from its address. One that leads nowhere is counted as a wrong password is, so they can't be gone through.</summary>
    internal sealed class Places(CallService calls, CallRooms rooms, CalendarCalls calendar, UserStore users, BookingNames names, ChatService chat, LoginThrottle throttle)
    {
        public CallPlace At(string path, HttpContext context)
        {
            calls.RequireOn();
            var address = context.Connection.RemoteIpAddress?.ToString();
            var known = Account(context) is not null;
            if (!known) throttle.RequireAllowed(null, address);
            if (Find(path) is { } place) return place;
            if (!known) throttle.RecordFailure(null, address);
            throw new LibraryException("This link doesn’t lead to a call any more.", "not_found");
        }

        private CallPlace? Find(string path)
        {
            // Asked before rooms are, so nobody can give a room the address of an event's call and have its guests.
            if (rooms.FindLink(path) is not { } link) return rooms.Find(path) is { } room ? Of(room) : null;
            if (users.Find(link.OwnerId) is not { IsActive: true }) return null;
            var title = link.Kind == CallRooms.Now ? "" : calendar.Title(link.OwnerId, path);
            return title is null ? null : new CallPlace(KeyOf(path), title.Length > 0 ? title : "Call", $"{Page}/{path}", false, link.OwnerId);
        }

        public CallPlace? Of(CallRoom room) => users.Find(room.OwnerId) is { IsActive: true } owner
            ? new CallPlace(CallPlace.Room + room.Id, room.Name ?? (names.Shown(owner) is { } shown ? $"{shown}’s room" : "Room"), $"{Page}/{room.Path}", room.Ask, owner.Id)
            : null;

        /// <summary>A place as it is now, or null once it's gone, its link is, or whoever's it is has no account any more.</summary>
        public CallPlace? Now(CallPlace was)
        {
            // Who is in a conversation is asked of each person, and there's nobody in one that's gone.
            if (was.Key.StartsWith(CallPlace.Chat, StringComparison.Ordinal)) return was;
            return Find(was.Path[(Page.Length + 1)..]) is { } now && now.Key == was.Key ? now : null;
        }

        public CallPlace Conversation(ChatCaller caller, string id)
        {
            calls.RequireOn();
            return new CallPlace(CallPlace.Chat + id, chat.CallTitle(caller, id), $"{Page}/chat/{id}", false, null);
        }
    }
}

/// <summary>Keeps calls going with the host, Chat and its conversations' calls knowing of each other, and phones told of who comes.</summary>
internal sealed class CallHost(CallService calls, CallEndpoints.Places places, ChatService chat, ChatPeople people, CallPush push) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        calls.Changed += Tell;
        calls.Came += push.Arrived;
        // Whoever leaves a conversation, is taken out of it, or can't be written to in it any more, leaves its call. Any other place is anybody's who was let in.
        calls.Belongs = (place, who) => !place.StartsWith(CallPlace.Chat, StringComparison.Ordinal)
            || (chat.CanCall(who, place[CallPlace.Chat.Length..]) && people.IsOn(who));
        calls.Find = places.Now;
        calls.Start();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        calls.Changed -= Tell;
        calls.Came -= push.Arrived;
        await calls.StopAsync();
    }

    private void Tell(string place)
    {
        if (place.StartsWith(CallPlace.Chat, StringComparison.Ordinal)) chat.CallChanged(place[CallPlace.Chat.Length..]);
    }
}

public sealed record CallDeviceRequest(string? Token, bool? Sandbox = null);
public sealed record NewCallRoom(string? Name);
public sealed record ChangeCallRoom(string? Name = null, bool? Ask = null, bool NewLink = false);
public sealed record JoinCall(string? Name = null);
public sealed record CallTicketRequest(string? Ticket);
public sealed record BeatCall(string? Ticket, long Version = 0);
/// <param name="Id">Whoever is at the door, or on the call.</param>
public sealed record AnswerKnock(string? Ticket, string? Id, bool LetIn = false);
public sealed record TurnCalls(bool On);
