using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Chat;

namespace Homebase.Server;

/// <summary>
/// Spaces (docs/chat.md, Spaces): for administrators, making and changing them and answering who asks to join; and for
/// whoever opens a space's address, what it is, and joining it or asking to.
/// </summary>
internal static class ChatSpaceEndpoints
{
    /// <summary>Where a space's page asks, without a session. Administrators' own routes are under /api/chat/spaces.</summary>
    public const string Open = "/api/chat/space";

    public static void MapChatSpaces(this WebApplication app, Func<HttpRequest, string> linkBase, Func<bool> reachable)
    {
        // ───────────── For administrators, which ChatService checks ─────────────

        // What every space's address starts with, and whether it works for anybody else yet.
        app.MapGet("/api/chat/spaces", (HttpContext context, CurrentUser user, ChatGuests guests) =>
        {
            if (!user.IsAdmin) throw new LibraryException("Only an admin can do that.", "forbidden");
            return Results.Ok(new { at = $"{linkBase(context.Request)}/c/", on = guests.On, reachable = reachable() });
        });
        app.MapPost("/api/chat/spaces", (ChatSpaceInput request, CurrentUser user, ChatService chat) =>
            Results.Ok(chat.MakeSpace(ChatGuestEndpoints.Caller(user), request)));
        app.MapPatch("/api/chat/spaces/{id}", (string id, ChatSpaceInput request, CurrentUser user, ChatService chat) =>
            Results.Ok(chat.ChangeSpace(ChatGuestEndpoints.Caller(user), id, request)));
        // Its channels stay, with everybody in them.
        app.MapDelete("/api/chat/spaces/{id}", (string id, CurrentUser user, ChatService chat) =>
        {
            chat.EndSpace(ChatGuestEndpoints.Caller(user), id);
            return Results.Ok(new { ended = true });
        });
        app.MapGet("/api/chat/spaces/{id}/requests", (string id, CurrentUser user, ChatService chat) =>
            Results.Ok(new { requests = chat.Requests(ChatGuestEndpoints.Caller(user), id) }));
        app.MapPost("/api/chat/spaces/{id}/requests/{person}", (string id, string person, AnswerChatRequest request, CurrentUser user,
            ChatService chat) =>
        {
            chat.AnswerRequest(ChatGuestEndpoints.Caller(user), id, person, request.LetIn);
            return Results.Ok(new { answered = true });
        });

        // ───────────── For whoever opens a space's address ─────────────

        // What it is, and how this browser stands with it. The page asks again while somebody waits, by its id, which
        // stays the same when its address is changed.
        app.MapGet(Open + "/{slug}", (string slug, HttpContext context, ChatGuests guests, ChatService chat, LoginThrottle throttle) =>
        {
            var account = context.Items[CurrentUser.Key] as CurrentUser;
            var guest = context.Items[ChatAsker.GuestKey] as ChatGuestSession;
            var who = account?.Id ?? guest?.Guest.Id;
            var space = At(slug, who, context, guests, chat, throttle);
            return Results.Ok(new
            {
                space = new { space.Id, space.Name, space.Slug, space.About, space.Joining, space.Question, space.People, space.Channels },
                account = account?.Account.DisplayName,
                guest = guest?.Guest.Name,
                space.Standing,
                space.Start,
                // Theirs to keep while they wait: nothing is sent to them when they're let in.
                link = space.Standing == "waiting" && guest is not null ? ChatGuestEndpoints.BackLink(linkBase(context.Request), guest) : null,
                reachable = reachable()
            });
        });

        // Joining, or asking to. Somebody signed in to Uncloud joins as themself, as they could from Chat; a guest already
        // signed in here as that guest; whoever gives an email a guest here gave, as that guest, since it's all it takes to
        // come back; and anybody else as a new guest.
        app.MapPost(Open + "/{slug}", (string slug, EnterChatSpace request, HttpContext context, ChatGuests guests, ChatService chat,
            LoginThrottle throttle) =>
        {
            var account = context.Items[CurrentUser.Key] as CurrentUser;
            var here = context.Items[ChatAsker.GuestKey] as ChatGuestSession;
            var address = context.Connection.RemoteIpAddress?.ToString();
            var space = At(slug, account?.Id ?? here?.Guest.Id, context, guests, chat, throttle);
            if (account is not null)
            {
                var (standing, start) = chat.EnterSpace(ChatGuestEndpoints.Caller(account), space.Id, space.Slug, answer: null);
                return Results.Ok(new { standing, start, link = (string?)null, isNew = false, reachable = reachable() });
            }

            var email = here is not null || string.IsNullOrWhiteSpace(request.Email) ? null : ChatGuests.Email(request.Email);
            var back = email is null ? null : guests.BackByEmail(email);
            var session = here ?? back;
            var counted = false;
            var created = false;
            try
            {
                if (session is null && email is not null && string.IsNullOrWhiteSpace(request.Name))
                    throw new LibraryException("Nobody here uses that email yet. Say what people should call you.", "invalid");
                var name = session is null ? ChatGuests.Name(request.Name) : null;
                if (session is null || chat.StandingAt(session.Guest.Id, space.Id) is null)
                {
                    if (!guests.CountAtSpace(space.Id))
                        throw new LibraryException($"A lot of people are joining {space.Name} right now. Try again in an hour.", "too_many_attempts");
                    counted = true;
                }
                if (session is null)
                {
                    session = guests.Create(name!, invitedBy: null, email);
                    created = true;
                }
                var (standing, start) = chat.EnterSpace(ChatGuestEndpoints.Caller(session), space.Id, space.Slug, request.Answer);
                if (here is null) ChatGuestEndpoints.Issue(context, session);
                return Results.Ok(new
                {
                    standing,
                    start,
                    link = ChatGuestEndpoints.BackLink(linkBase(context.Request), session),
                    isNew = created,
                    reachable = reachable()
                });
            }
            catch
            {
                // A successful new registration uses a place in the space's hourly allowance. An unsuccessful
                // registration with an unknown email also has to count as a guess, even when it included a name.
                if (email is not null && back is null) throttle.RecordFailure(null, address);
                // Neither in nor waiting after all: nobody new to keep, no sign-in left behind, and the place given back.
                if (created) guests.Remove(session!.Guest.Id);
                else if (back is not null) guests.SignOut(back.Token);
                if (counted) guests.UncountAtSpace(space.Id);
                throw;
            }
        });
    }

    /// <summary>
    /// The space at an address, if guests are on and there's anything to join there. Anything else answers the same, and
    /// counts against where it came from as a wrong password does, so nobody can go looking for spaces.
    /// </summary>
    private static ChatSpaceDoor At(string slug, string? who, HttpContext context, ChatGuests guests, ChatService chat, LoginThrottle throttle)
    {
        var address = context.Connection.RemoteIpAddress?.ToString();
        throttle.RequireAllowed(null, address);
        if (guests.On && chat.SpaceAt(slug, who) is { } space) return space;
        throttle.RecordFailure(null, address);
        throw ChatService.NotJoinable();
    }
}

/// <param name="Name">What people should call somebody new.</param>
/// <param name="Email">An address to come back by, or the one a guest here gave before. Nothing is ever sent to it.</param>
/// <param name="Answer">What they answered, if the space asks something.</param>
public sealed record EnterChatSpace(string? Name = null, string? Email = null, string? Answer = null);
public sealed record AnswerChatRequest(bool LetIn);
