using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Chat;

namespace Homebase.Server;

/// <summary>
/// Who's asking in Chat: an account, from its session, or a guest, from theirs (docs/chat.md, Signed in as a guest). A
/// route a guest may use asks for one of these; every other route asks for <see cref="CurrentUser"/>, which a guest never
/// is, so it answers them as it answers somebody not signed in at all.
/// </summary>
public sealed class ChatAsker
{
    internal const string GuestKey = "homebase.chat-guest";

    private ChatAsker(ChatCaller caller, CurrentUser? account, ChatGuestSession? guest)
    {
        Caller = caller;
        Account = account;
        Guest = guest;
    }

    public ChatCaller Caller { get; }
    public CurrentUser? Account { get; }
    public ChatGuestSession? Guest { get; }

    public static ValueTask<ChatAsker?> BindAsync(HttpContext context) => ValueTask.FromResult<ChatAsker?>(
        context.Items[CurrentUser.Key] is CurrentUser user ? new ChatAsker(ChatGuestEndpoints.Caller(user), user, null)
        : context.Items[GuestKey] is ChatGuestSession guest ? new ChatAsker(ChatGuestEndpoints.Caller(guest), null, guest)
        : throw new LibraryException("Sign in to Uncloud to continue.", "unauthenticated"));
}

/// <summary>
/// Guests (docs/chat.md, Guests): invitations into a channel, joining through one, coming back by a guest's own link,
/// and, for administrators, every guest and invitation and the switch for the host.
/// </summary>
internal static class ChatGuestEndpoints
{
    /// <summary>
    /// A guest's sign-in, apart from an account's. Sent only with requests to Chat's own API, so nothing else on the host
    /// ever sees it, let alone takes it for anybody.
    /// </summary>
    public const string GuestCookie = "uncloud_guest";
    private const string CookiePath = "/api/chat";

    public static ChatCaller Caller(CurrentUser user) => new(user.Id, user.Account.DisplayName, user.IsAdmin);
    public static ChatCaller Caller(ChatGuestSession guest) => new(guest.Guest.Id, guest.Guest.Name, IsAdmin: false, Guest: true);

    /// <summary>The cookie a guest's browser keeps, pushed out as their sign-in is.</summary>
    public static void Issue(HttpContext context, ChatGuestSession session) =>
        context.Response.Cookies.Append(GuestCookie, session.Token, new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = SameSiteMode.Lax,
            Secure = context.Request.IsHttps,
            Path = CookiePath,
            Expires = session.ExpiresAt
        });

    /// <param name="linkBase">Where the links made here are opened: the host's address from outside, or this page's.</param>
    /// <param name="reachable">Whether anybody outside the house can open them, which needs Access from anywhere.</param>
    public static void MapChatGuests(this WebApplication app, Func<HttpRequest, string> linkBase, Func<bool> reachable)
    {
        // ───────────── For whoever opens an invitation ─────────────

        // What an invitation is to, and who sent it, for the page that opens it, and who this browser is already.
        app.MapGet("/api/chat/join/{token}", (string token, HttpContext context, ChatGuests guests, ChatService chat,
            UserStore users, LoginThrottle throttle) =>
        {
            var account = context.Items[CurrentUser.Key] as CurrentUser;
            var guest = context.Items[ChatAsker.GuestKey] as ChatGuestSession;
            var who = account is not null ? Caller(account) : guest is not null ? Caller(guest) : null;
            var invitation = Open(token, who, context, guests, chat, throttle);
            var to = chat.InvitedTo(invitation.Conversation);
            return Results.Ok(new
            {
                channel = new { id = invitation.Conversation, name = to?.Name, topic = to?.Topic, people = to?.People ?? 0 },
                from = invitation.CreatedBy is { } by ? users.Find(by)?.DisplayName : null,
                account = account?.Account.DisplayName,
                guest = guest?.Guest.Name,
                // Already in it: the page opens the channel instead of asking for a name.
                joined = who is not null && chat.IsIn(who.Id, invitation.Conversation)
            });
        });

        // Joining: somebody signed in to Uncloud as themself, a guest already signed in on this browser as that guest,
        // and anybody else as a new guest with the name they give, signed in on this browser from then on.
        app.MapPost("/api/chat/join/{token}", (string token, JoinChat request, HttpContext context, ChatGuests guests,
            ChatService chat, LoginThrottle throttle) =>
        {
            var known = context.Items[CurrentUser.Key] is CurrentUser account ? Caller(account)
                : context.Items[ChatAsker.GuestKey] is ChatGuestSession guest ? Caller(guest)
                : null;
            var invitation = Open(token, known, context, guests, chat, throttle);
            if (known is not null)
            {
                var counted = !chat.IsIn(known.Id, invitation.Conversation);
                if (counted && !guests.Count(invitation)) throw NotOpen();
                try
                {
                    var (conversation, _) = chat.JoinByInvitation(known, invitation.Conversation);
                    return Results.Ok(new { conversation = conversation.Id, guest = known.Guest });
                }
                catch
                {
                    // Not in it after all: the place it took is given back.
                    if (counted) guests.Uncount(invitation);
                    throw;
                }
            }
            var name = ChatGuests.Name(request.Name);
            var email = string.IsNullOrWhiteSpace(request.Email) ? null : ChatGuests.Email(request.Email);
            if (!guests.Count(invitation)) throw NotOpen();
            ChatGuestSession session;
            try
            {
                session = guests.Create(name, invitation.CreatedBy, email);
            }
            catch (LibraryException refused)
            {
                // Nobody joined, so the place goes back. An address somebody else gave is a guess that found one, and
                // counts as a wrong password does, so joining isn't a way to look for them.
                guests.Uncount(invitation);
                if (refused.Code == "conflict") throttle.RecordFailure(null, context.Connection.RemoteIpAddress?.ToString());
                throw;
            }
            try
            {
                var (joined, _) = chat.JoinByInvitation(Caller(session), invitation.Conversation);
                Issue(context, session);
                // Their link to come back by, which the page shows them before their channel.
                return Results.Ok(new { conversation = joined.Id, guest = true, link = BackLink(context, session), reachable = reachable() });
            }
            catch
            {
                // The channel went in between: nobody to keep, and the place they took given back.
                guests.Remove(session.Guest.Id);
                guests.Uncount(invitation);
                throw;
            }
        });

        // Coming back by a guest's own link, on another device or a browser that forgot them.
        app.MapPost("/api/chat/back/{token}", (string token, HttpContext context, ChatGuests guests, LoginThrottle throttle) =>
            ComeBack(context, throttle, () =>
            {
                var (session, on) = guests.Back(token);
                return on
                    ? (session, "Ask whoever invited you for a new invitation.", "urn:uncloud:chat:unknown-personal-link")
                    : (null, "Chat guests are turned off on this Uncloud.", null);
            }));

        // Or by the email address they gave when they joined, with no invitation needed.
        app.MapPost("/api/chat/back", (ComeBackToChat request, HttpContext context, ChatGuests guests, LoginThrottle throttle) =>
            ComeBack(context, throttle, () => (guests.BackByEmail(request.Email), "Nobody here uses that email.", null)));

        static IResult ComeBack(HttpContext context, LoginThrottle throttle,
            Func<(ChatGuestSession? Session, string Detail, string? ProblemType)> find)
        {
            // Somebody signed in to Uncloud on this browser has their chat there. A guest's cookie set now would sit
            // unseen until they signed out, and then make this browser the guest without anybody choosing that.
            if (context.Items[CurrentUser.Key] is CurrentUser signedIn)
                return Results.Ok(new { name = (string?)null, account = signedIn.Account.DisplayName });
            var address = context.Connection.RemoteIpAddress?.ToString();
            throttle.RequireAllowed(null, address);
            var (session, detail, problemType) = find();
            if (session is null)
            {
                throttle.RecordFailure(null, address);
                if (problemType is not null) return Results.Problem(detail, statusCode: 404, type: problemType);
                throw new LibraryException(detail, "not_found");
            }
            Issue(context, session);
            return Results.Ok(new { name = (string?)session.Guest.Name, account = (string?)null });
        }

        string? BackLink(HttpContext context, ChatGuestSession session) => ChatGuestEndpoints.BackLink(linkBase(context.Request), session);

        // ───────────── A guest's own ─────────────

        // Who this browser is in Chat, and, for a guest, their link to come back by.
        app.MapGet("/api/chat/me", (ChatAsker asker, HttpContext context, ChatService chat) => Results.Ok(asker.Guest is { } guest
            ? new
            {
                kind = "guest",
                id = guest.Guest.Id,
                name = guest.Guest.Name,
                link = BackLink(context, guest),
                reachable = reachable(),
                // The address of the space they're waiting to be let into, if that's all there is for them yet.
                waiting = chat.WaitingAt(guest.Guest.Id)
            }
            : (object)new { kind = "account", id = asker.Caller.Id, name = asker.Caller.Name }));

        // A new link to come back by, signing out everywhere else.
        app.MapPost("/api/chat/me/link", (ChatAsker asker, HttpContext context, ChatGuests guests) =>
        {
            var guest = asker.Guest ?? throw OnlyGuests();
            var back = guests.NewBackLink(guest.Guest.Id, guest.Token);
            return Results.Ok(new { link = $"{linkBase(context.Request)}/c/back/{back}", reachable = reachable() });
        });

        // Signing this browser out. Their link still brings them back.
        app.MapDelete("/api/chat/me", (ChatAsker asker, HttpContext context, ChatGuests guests) =>
        {
            var guest = asker.Guest ?? throw OnlyGuests();
            guests.SignOut(guest.Token);
            context.Response.Cookies.Delete(GuestCookie, new CookieOptions
            {
                Path = CookiePath, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps
            });
            return Results.Ok(new { signedOut = true });
        });

        // ───────────── Invitations, for the people in a channel ─────────────

        app.MapGet("/api/chat/conversations/{id}/invitations", (string id, HttpContext context, CurrentUser user, ChatGuests guests,
            ChatService chat, UserStore users) =>
        {
            chat.RequireInviter(Caller(user), id);
            var now = DateTimeOffset.UtcNow;
            return Results.Ok(new
            {
                on = guests.On,
                reachable = reachable(),
                invitations = guests.Invitations(id).Where(invitation => invitation.IsOpen(now))
                    .Select(invitation => View(invitation, user.Id, users, linkBase(context.Request))).ToList()
            });
        });

        app.MapPost("/api/chat/conversations/{id}/invitations", (string id, NewChatInvitation request, HttpContext context,
            CurrentUser user, ChatGuests guests, ChatService chat, UserStore users) =>
        {
            chat.RequireInviter(Caller(user), id);
            TimeSpan? lasts = request.Lasts switch
            {
                "day" => TimeSpan.FromDays(1),
                "month" => TimeSpan.FromDays(30),
                "forever" => null,
                null or "week" => TimeSpan.FromDays(7),
                _ => throw new LibraryException("Choose how long the link lasts: a day, a week, a month, or until it’s turned off.", "invalid")
            };
            var invitation = guests.Invite(id, user.Id, lasts, request.MaxPeople);
            return Results.Ok(new { invitation = View(invitation, user.Id, users, linkBase(context.Request)), reachable = reachable() });
        });

        // Anybody in the channel can turn one off. Nobody who joined through it is taken out.
        app.MapDelete("/api/chat/invitations/{id}", (string id, CurrentUser user, ChatGuests guests, ChatService chat) =>
        {
            var invitation = guests.Invitation(id) ?? throw NoSuchInvitation();
            try { chat.RequireInviter(Caller(user), invitation.Conversation); }
            catch (LibraryException) { throw NoSuchInvitation(); }
            guests.TurnOff(id);
            return Results.Ok(new { turnedOff = true });
        });

        // ───────────── For administrators, under /api/host ─────────────

        // Every guest, the channels they're in, who asked them and when they were last there; and every open invitation.
        app.MapGet("/api/host/chat/guests", (ChatGuests guests, ChatService chat, UserStore users) =>
        {
            var channels = chat.GuestChannels();
            var spaces = chat.GuestSpaces();
            var names = users.List().ToDictionary(account => account.Id, account => account.DisplayName, StringComparer.Ordinal);
            var now = DateTimeOffset.UtcNow;
            return Results.Ok(new
            {
                on = guests.On,
                guests = guests.List().Select(guest => new
                {
                    guest.Id,
                    guest.Name,
                    invitedBy = guest.InvitedBy is { } by ? names.GetValueOrDefault(by) : null,
                    guest.CreatedAt,
                    guest.SeenAt,
                    guest.HasEmailRecovery,
                    channels = channels.GetValueOrDefault(guest.Id) ?? [],
                    space = spaces.TryGetValue(guest.Id, out var at) ? at.Space : null,
                    waiting = spaces.TryGetValue(guest.Id, out var standing) && standing.Waiting
                }).ToList(),
                invitations = guests.Invitations().Where(invitation => invitation.IsOpen(now)).Select(invitation => new
                {
                    invitation.Id,
                    channel = chat.InvitedTo(invitation.Conversation)?.Name,
                    createdBy = invitation.CreatedBy is { } by ? names.GetValueOrDefault(by) : null,
                    invitation.CreatedAt,
                    invitation.ExpiresAt,
                    invitation.MaxPeople,
                    invitation.Joined
                }).ToList()
            });
        });
        app.MapPut("/api/host/chat/guests", (TurnChatGuests request, ChatGuests guests) =>
        {
            guests.Turn(request.On);
            return Results.Ok(new { on = guests.On });
        });
        app.MapDelete("/api/host/chat/guests/{id}/email-recovery", (string id, ChatGuests guests) =>
        {
            guests.RevokeEmailRecovery(id);
            return Results.Ok(new { revoked = true });
        });
        app.MapDelete("/api/host/chat/guests/{id}", (string id, ChatService chat) =>
        {
            chat.RemoveGuest(id);
            return Results.Ok(new { removed = true });
        });
        app.MapDelete("/api/host/chat/invitations/{id}", (string id, ChatGuests guests) =>
        {
            if (guests.Invitation(id) is null) throw NoSuchInvitation();
            guests.TurnOff(id);
            return Results.Ok(new { turnedOff = true });
        });
    }

    /// <summary>
    /// The invitation a token is, if it's open and its channel can still be joined, or if whoever's asking is in that
    /// channel already, opening the link again from the group text. Anything else answers the same, and counts against
    /// the address it came from as a wrong password does, so nobody can go looking for invitations.
    /// </summary>
    private static ChatInvitation Open(string token, ChatCaller? who, HttpContext context, ChatGuests guests, ChatService chat,
        LoginThrottle throttle)
    {
        var address = context.Connection.RemoteIpAddress?.ToString();
        throttle.RequireAllowed(null, address);
        if (who is not null && guests.InvitationFor(token) is { } theirs && chat.IsIn(who.Id, theirs.Conversation)) return theirs;
        if (guests.Open(token) is { } invitation && chat.InvitedTo(invitation.Conversation) is not null) return invitation;
        throttle.RecordFailure(null, address);
        throw NotOpen();
    }

    /// <summary>A guest's link to come back by, or null when it can't be read any more.</summary>
    public static string? BackLink(string at, ChatGuestSession session) =>
        session.Guest.BackToken is { } back ? $"{at}/c/back/{back}" : null;

    private static object View(ChatInvitation invitation, string viewer, UserStore users, string at) => new
    {
        invitation.Id,
        url = invitation.Token is null ? null : $"{at}/c/{invitation.Token}",
        createdBy = invitation.CreatedBy is { } by ? users.Find(by)?.DisplayName : null,
        mine = invitation.CreatedBy == viewer,
        invitation.CreatedAt,
        invitation.ExpiresAt,
        invitation.MaxPeople,
        invitation.Joined
    };

    private static LibraryException NotOpen() =>
        new("This invitation isn’t open any more. Ask whoever sent it for another.", "not_found");

    private static LibraryException NoSuchInvitation() =>
        new("There’s no such invitation. It may have been turned off already.", "not_found");

    private static LibraryException OnlyGuests() =>
        new("Only guests sign in here. You’re signed in to Uncloud.", "invalid");
}

/// <param name="Email">An address to come back by, if they gave one. Nothing is ever sent to it.</param>
public sealed record JoinChat(string? Name = null, string? Email = null);
public sealed record ComeBackToChat(string? Email = null);
public sealed record NewChatInvitation(string? Lasts = null, int? MaxPeople = null);
public sealed record TurnChatGuests(bool On);
