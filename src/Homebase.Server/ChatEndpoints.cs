using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Chat;
using Homebase.Core.Sharing;
using Microsoft.AspNetCore.Http.Features;

namespace Homebase.Server;

/// <summary>
/// The household's chat (docs/chat.md, The API): everything under /api/chat, for whoever has Chat, and under
/// /api/host/chat for administrators. Who's asking comes from the session and nothing else, and every conversation is
/// checked against them, so one they can't see answers <em>not found</em>. A route a guest can use takes a
/// <see cref="ChatAsker"/>; the rest take <see cref="CurrentUser"/>, which a guest never is.
/// </summary>
internal static class ChatEndpoints
{
    /// <param name="linkBase">Where links made here are opened: the host's address from outside, or this page's.</param>
    /// <param name="reachable">Whether anybody outside the house can open them, which needs Access from anywhere.</param>
    public static void MapChat(this WebApplication app, Func<HttpRequest, string> linkBase, Func<bool> reachable)
    {
        // Guests: invitations, joining, coming back, and Settings' list of them (docs/chat.md, Guests).
        app.MapChatGuests(linkBase, reachable);
        // Spaces: making them, letting people in, and the page at each one's address (docs/chat.md, Spaces).
        app.MapChatSpaces(linkBase, reachable);

        // The list: the person's conversations, the open channels they could join, and the people they can see.
        // The iPhone app says so (?app=iphone), and is given its own GIPHY key rather than the web's.
        app.MapGet("/api/chat", (string? app, ChatAsker asker, ChatService chat) =>
            Results.Ok(chat.Overview(asker.Caller, iphone: app == "iphone")));

        // A channel ({ name, topic, private, people }), or direct messages ({ kind: "direct", people }).
        app.MapPost("/api/chat/conversations", (NewChatConversation request, ChatAsker asker, ChatService chat) =>
            Results.Ok(request.Kind == ChatService.Direct
                ? chat.StartDirect(asker.Caller, request.People)
                // A guest writes to people, and makes nothing.
                : chat.CreateChannel(Caller(asker.Account ?? throw SignedOut()), request.Name, request.Topic, request.Private, request.People, request.Space)));
        app.MapGet("/api/chat/conversations/{id}", (string id, ChatAsker asker, ChatService chat) =>
            Results.Ok(chat.Conversation(asker.Caller, id)));
        app.MapPatch("/api/chat/conversations/{id}", (string id, ChangeChatConversation request, CurrentUser user, ChatService chat) =>
            Results.Ok(chat.Change(Caller(user), id, request.Name, request.Topic, request.Archived, request.Tags, request.ExpectedTags)));
        // Whether tags not saved yet (?tag=…, as many as there are) would let in guests of a channel this person isn't shown.
        app.MapGet("/api/chat/conversations/{id}/unseen", (string id, string[]? tag, CurrentUser user, ChatService chat) =>
            Results.Ok(new { unseen = chat.LetsInUnseen(Caller(user), id, tag ?? []) }));
        // A channel, with its messages and attachments, for good: an administrator's to do.
        app.MapDelete("/api/chat/conversations/{id}", (string id, CurrentUser user, ChatService chat) =>
        {
            chat.DeleteChannel(Caller(user), id);
            return Results.Ok(new { deleted = true });
        });
        // An open channel: any of them for an account, and for a guest one that shares a tag with a channel of theirs.
        app.MapPost("/api/chat/conversations/{id}/join", (string id, ChatAsker asker, ChatService chat) =>
            Results.Ok(chat.Join(asker.Caller, id)));
        app.MapPost("/api/chat/conversations/{id}/leave", (string id, ChatAsker asker, ChatService chat) =>
        {
            chat.Leave(asker.Caller, id);
            return Results.Ok(new { left = true });
        });
        app.MapPost("/api/chat/conversations/{id}/close", (string id, ChatAsker asker, ChatService chat) =>
        {
            chat.Close(asker.Caller, id);
            return Results.Ok(new { closed = true });
        });
        // Direct messages with a guest (docs/chat.md): accepting a request or turning it down, and blocking somebody or not.
        app.MapPost("/api/chat/conversations/{id}/answer", (string id, AnswerChatDirect request, ChatAsker asker, ChatService chat) =>
            Results.Ok(chat.AnswerDirect(asker.Caller, id, request.Accept)));
        app.MapPut("/api/chat/people/{person}/block", (string person, BlockChatPerson request, ChatAsker asker, ChatService chat) =>
        {
            chat.Block(asker.Caller, person, request.On);
            return Results.Ok(new { blocked = request.On });
        });
        app.MapPost("/api/chat/conversations/{id}/people", (string id, ChatPeopleRequest request, CurrentUser user, ChatService chat) =>
            Results.Ok(chat.AddPeople(Caller(user), id, request.People)));
        app.MapDelete("/api/chat/conversations/{id}/people/{person}", (string id, string person, CurrentUser user, ChatService chat) =>
        {
            chat.RemovePerson(Caller(user), id, person);
            return Results.Ok(new { removed = true });
        });

        // Messages: a page of them, newest unless before or after says where; sending one; and changing or deleting
        // one's own.
        app.MapGet("/api/chat/conversations/{id}/messages", (string id, long? before, long? after, int? limit, ChatAsker asker, ChatService chat) =>
            Results.Ok(chat.Messages(asker.Caller, id, before, after, limit)));
        app.MapPost("/api/chat/conversations/{id}/messages", (string id, PostChatMessage request, ChatAsker asker, ChatService chat) =>
            Results.Ok(chat.Post(asker.Caller, id, request.Body, request.Attachments, request.Thread, request.Shown == true, request.Gif)));
        app.MapPatch("/api/chat/messages/{id:long}", (long id, EditChatMessage request, ChatAsker asker, ChatService chat) =>
            Results.Ok(chat.Edit(asker.Caller, id, request.Body)));
        app.MapDelete("/api/chat/messages/{id:long}", (long id, ChatAsker asker, ChatService chat) =>
        {
            chat.Delete(asker.Caller, id);
            return Results.Ok(new { deleted = true });
        });
        app.MapPost("/api/chat/conversations/{id}/read", (string id, ReadChat request, ChatAsker asker, ChatService chat) =>
        {
            chat.Read(asker.Caller, id, request.To);
            return Results.Ok(new { read = true });
        });

        // Threads (docs/chat.md, Threads): one, from its message or any reply in it; how far the person has read in it;
        // following it or not; and the threads they follow, the newest reply first.
        app.MapGet("/api/chat/messages/{id:long}/thread", (long id, long? before, long? after, int? limit, ChatAsker asker,
                ChatService chat) =>
            Results.Ok(chat.Thread(asker.Caller, id, before, after, limit)));
        app.MapPost("/api/chat/messages/{id:long}/read", (long id, ReadChat request, ChatAsker asker, ChatService chat) =>
        {
            chat.ReadThread(asker.Caller, id, request.To);
            return Results.Ok(new { read = true });
        });
        app.MapPut("/api/chat/messages/{id:long}/follow", (long id, FollowChatThread request, ChatAsker asker, ChatService chat) =>
            Results.Ok(new { following = chat.Follow(asker.Caller, id, request.On) }));
        app.MapGet("/api/chat/threads", (long? before, int? limit, string? space, ChatAsker asker, ChatService chat) =>
            Results.Ok(chat.Threads(asker.Caller, before, limit, space)));

        // Reacting to a message with an emoji, or taking the reaction back (docs/chat.md, Reactions).
        app.MapPut("/api/chat/messages/{id:long}/reactions", (long id, ChatReactionRequest request, ChatAsker asker, ChatService chat) =>
            Results.Ok(chat.React(asker.Caller, id, request.Emoji, request.On)));

        // A file to attach, as the request body. As big as the chat allows, which it checks itself as the file arrives,
        // so the request's own limit is lifted.
        app.MapPost("/api/chat/uploads", async (string? name, HttpContext context, ChatAsker asker, ChatService chat,
            CancellationToken cancellationToken) =>
        {
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = null;
            return Results.Ok(await chat.UploadAsync(asker.Caller, context.Request.Body, name, cancellationToken));
        });
        // A copy of a file in the person's own folder, to attach. A copy: nothing the chat holds reaches into anybody's folder.
        app.MapPost("/api/chat/uploads/from-files", async (AttachFromFiles request, CurrentUser user, ChatService chat,
            UserWorkspaces workspaces, CancellationToken cancellationToken) =>
        {
            var (stream, name) = await workspaces.For(user.Account).Library.OpenFileAsync(request.Path ?? "", cancellationToken);
            await using (stream)
                return Results.Ok(await chat.UploadAsync(Caller(user), stream, name, cancellationToken));
        });

        // An attachment: shown, for the kinds a shared link shows, with nothing in it able to run; otherwise, or when
        // asked, downloaded. Kept in the browser a while, since an attachment never changes, but apart for each person.
        app.MapGet("/api/chat/attachments/{id}", (string id, bool? download, HttpContext context, ChatAsker asker, ChatService chat) =>
        {
            var (path, name, kind) = chat.Attachment(asker.Caller, id);
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            context.Response.Headers.CacheControl = "private, max-age=86400";
            context.Response.Headers.Vary = "Cookie";
            if (download != true && kind is not null && SharePreview.ContentType(name) is { } type)
            {
                context.Response.Headers.ContentSecurityPolicy = SharePreview.Policy(kind);
                context.Response.Headers.ContentDisposition =
                    new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("inline") { FileNameStar = name }.ToString();
                return Results.File(stream, type, enableRangeProcessing: true);
            }
            context.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
            return Results.File(stream, "application/octet-stream", name, enableRangeProcessing: true);
        });
        // A copy of an attachment in a folder of the person's own, under its own name, or "name 2" if that's taken.
        app.MapPost("/api/chat/attachments/{id}/save", async (string id, SaveChatAttachment request, CurrentUser user, ChatService chat,
            UserWorkspaces workspaces, UsageService usage, CancellationToken cancellationToken) =>
        {
            var (path, name, _) = chat.Attachment(Caller(user), id);
            var workspace = workspaces.For(user.Account);
            var library = workspace.Library;
            var size = new FileInfo(path).Length;
            var upload = await library.BeginUploadAsync(request.Folder, size, cancellationToken);
            try
            {
                await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536,
                                 FileOptions.Asynchronous | FileOptions.SequentialScan))
                    await library.ReceiveAsync(upload, name, stream, size, null, cancellationToken);
                var finished = await library.FinishUploadAsync(upload, request.Folder, merge: false, cancellationToken);
                usage.Invalidate(workspace.Root);
                return Results.Ok(new { items = finished.Items });
            }
            catch
            {
                await library.CancelUploadAsync(upload, CancellationToken.None);
                throw;
            }
        });

        // What changed since the cursor an earlier answer gave. With wait, up to 30 seconds go by before it answers that
        // nothing has, so the apps can stay current by asking again each time they're answered.
        app.MapGet("/api/chat/changes", async (long? since, int? wait, ChatAsker asker, ChatService chat, CancellationToken cancellationToken) =>
        {
            var caller = asker.Caller;
            var until = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(wait ?? 0, 0, 30));
            while (true)
            {
                var next = chat.NextChange();
                var changes = chat.Changes(caller, since);
                var left = until - DateTimeOffset.UtcNow;
                if (since is null || changes.Conversations.Count > 0 || changes.List || changes.Threads || changes.Many || changes.Reset
                    || left <= TimeSpan.Zero)
                    return Results.Ok(changes);
                // Asked again every few seconds whatever happens, for a change that came some other way.
                try { await next.WaitAsync(left < TimeSpan.FromSeconds(5) ? left : TimeSpan.FromSeconds(5), cancellationToken); }
                catch (TimeoutException) { }
            }
        });

        // What the person's phone is told of in a conversation: every message, mentions only, or nothing.
        app.MapPut("/api/chat/conversations/{id}/notify", (string id, ChatNotify request, CurrentUser user, ChatService chat) =>
            Results.Ok(chat.SetNotify(Caller(user), id, request.Notify)));

        // The phone this session is signed in on, to tell of new messages (docs/chat.md, Notifications): the push address
        // Mail registers too, and whether Apple's sandbox reaches it. One for each session, gone with it, and removed by
        // the app when chat notifications are turned off there.
        app.MapPut("/api/chat/device", (ChatDeviceRequest request, CurrentUser user, ChatDevices devices, ChatOptions options) =>
        {
            devices.Register(user.Id, user.Token, request.Token ?? "", request.Sandbox == true, options.Clock.GetUtcNow());
            return Results.Ok(new { registered = true });
        });
        app.MapDelete("/api/chat/device", (CurrentUser user, ChatDevices devices) =>
            Results.Ok(new { removed = devices.Forget(user.Token) }));

        // For administrators, under /api/host, which only they reach: every channel and how much the chat holds, never
        // what anybody wrote; and deleting a channel.
        app.MapGet("/api/host/chat", (ChatService chat) => Results.Ok(chat.Summary()));
        // GIFs from GIPHY: whether this host can have them, whether they're on, and their rating; and changing those.
        app.MapGet("/api/host/chat/gifs", (ChatGifs gifs) => Results.Ok(gifs.State));
        app.MapPut("/api/host/chat/gifs", (ChangeChatGifs request, ChatGifs gifs, ChatService chat) =>
        {
            var state = gifs.Change(request.On, request.Rating);
            // Apps keep what they were given until the list is read again, so they're told to.
            chat.SettingsChanged();
            return Results.Ok(state);
        });
        app.MapDelete("/api/host/chat/channels/{id}", (string id, ChatService chat) =>
        {
            chat.DeleteChannel(id);
            return Results.Ok(new { deleted = true });
        });
    }

    private static LibraryException SignedOut() => new("Sign in to Uncloud to continue.", "unauthenticated");

    /// <summary>Who's asking, from the session alone.</summary>
    private static ChatCaller Caller(CurrentUser user) => ChatGuestEndpoints.Caller(user);
}

public sealed record NewChatConversation(string? Kind, string? Name, string? Topic = null, bool Private = false, string[]? People = null,
    string? Space = null);
public sealed record ChangeChatConversation(string? Name = null, string? Topic = null, bool? Archived = null,
    string[]? Tags = null, string[]? ExpectedTags = null);
public sealed record AnswerChatDirect(bool Accept);
public sealed record BlockChatPerson(bool On);
public sealed record ChatPeopleRequest(string[]? People);
public sealed record PostChatMessage(string? Body, string[]? Attachments = null, long? Thread = null, bool? Shown = null,
    ChatGifInput? Gif = null);
public sealed record FollowChatThread(bool On);
public sealed record ChatReactionRequest(string? Emoji, bool On = true);
public sealed record ChangeChatGifs(bool? On = null, string? Rating = null);
public sealed record EditChatMessage(string? Body);
public sealed record ReadChat(long To);
public sealed record SaveChatAttachment(string? Folder);
public sealed record AttachFromFiles(string? Path);
public sealed record ChatNotify(string? Notify);
public sealed record ChatDeviceRequest(string? Token, bool? Sandbox = null);
