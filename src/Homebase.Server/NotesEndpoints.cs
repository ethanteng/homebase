using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Notes;
using Homebase.Core.Sharing;
using Homebase.Core.Sync;
using Microsoft.AspNetCore.Http.Features;

namespace Homebase.Server;

/// <summary>
/// /api/notes (docs/notes.md): each person's own notes and to-dos, which are pages in their own files. Everything here
/// works from the session's account and nobody else's, and reaches only the pages that are notes or lists. Opening and
/// saving one is /api/files/page, as for any page.
/// </summary>
internal static class NotesEndpoints
{
    public static void MapNotes(this WebApplication app)
    {
        // Notes, the last changed first. reading is how many are still to be read and so listed by their files' names,
        // for an app to ask again in a moment.
        app.MapGet("/api/notes", async (string? notebook, string? q, string? before, int? limit, bool? favorites, CurrentUser user,
            UserWorkspaces workspaces, ShareLinks links, CancellationToken cancellationToken) =>
        {
            var page = await workspaces.For(user.Account).Notes.NotesAsync(notebook, q, before, limit, cancellationToken, favorites == true);
            var shared = Shared(links, user);
            return Results.Ok(new
            {
                notes = page.Notes.Select(note => new
                {
                    note.Path,
                    note.Title,
                    note.Words,
                    note.Notebook,
                    note.Changed,
                    note.Kind,
                    note.Editable,
                    shared = shared(note.Path),
                    note.Conflict,
                    note.Favorite
                }),
                page.Next,
                page.Reading
            });
        });

        // A new note, with what's typed so far. It's saved from then on as any page is.
        app.MapPost("/api/notes", async (NewNote request, HttpContext context, CurrentUser user, UserWorkspaces workspaces,
            UsageService usage, CancellationToken cancellationToken) =>
        {
            var workspace = workspaces.For(user.Account);
            var made = await workspace.Notes.CreateAsync(request.Notebook, request.Content, request.Sitting, request.Number,
                cancellationToken, supportsTaskPlans: request.SupportsTaskPlans, supportsTaskTurns: request.SupportsTaskTurns);
            usage.Invalidate(workspace.Root);
            context.Response.Headers.ETag = made.Tag;
            return Results.Ok(new { made.Path, etag = made.Tag, made.Merged });
        });

        // To Trash, with its pictures. It stops being shared, and its comments go with it, as for any file.
        app.MapDelete("/api/notes", (string? path, CurrentUser user, UserWorkspaces workspaces, SyncOwnership ownership, ShareLinks links,
            ShareComments comments, CancellationToken cancellationToken) =>
            DeleteAsync(user, links, comments, deleted =>
                workspaces.For(user.Account).Notes.DeleteAsync(path ?? "", Synced(ownership, user), deleted, cancellationToken)));

        // The file named for the note's title, asked for when somebody leaves the note rather than with every letter of it.
        app.MapPost("/api/notes/name", (string? path, HttpContext context, CurrentUser user, UserWorkspaces workspaces, SyncOwnership ownership,
            ShareLinks links, ShareComments comments, CancellationToken cancellationToken) =>
            MoveAsync(context, user, links, comments,
                workspaces.For(user.Account).Notes.NameAsync(path ?? "", Synced(ownership, user), cancellationToken)));

        app.MapPost("/api/notes/move", (string? path, MoveNote request, HttpContext context, CurrentUser user, UserWorkspaces workspaces,
            SyncOwnership ownership, ShareLinks links, ShareComments comments, CancellationToken cancellationToken) =>
            MoveAsync(context, user, links, comments,
                workspaces.For(user.Account).Notes.MoveAsync(path ?? "", request.Notebook, Synced(ownership, user), cancellationToken)));

        // Kept in the note itself, and no change to it: it has the date it had, and stays saved in an editor it's open in.
        app.MapPost("/api/notes/favorite", async (string? path, FavoriteNote request, CurrentUser user, UserWorkspaces workspaces,
            CancellationToken cancellationToken) =>
        {
            await workspaces.For(user.Account).Notes.FavoriteAsync(path ?? "", request.Favorite, cancellationToken);
            return Results.Ok(new { request.Favorite });
        });

        // A picture, as the request's body. It's beside the note when this answers, and in it once the note is saved with src.
        app.MapPost("/api/notes/pictures", async (string? path, string? name, Guid? uploadId, HttpContext context, CurrentUser user, UserWorkspaces workspaces,
            UsageService usage, CancellationToken cancellationToken) =>
        {
            // A photo can be larger than the default limit on a request. The library holds it to its own.
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = null;
            var workspace = workspaces.For(user.Account);
            var picture = await workspace.Notes.AddPictureAsync(path ?? "", name, context.Request.Body, context.Request.ContentLength, cancellationToken, uploadId);
            usage.Invalidate(workspace.Root);
            return Results.Ok(picture);
        });

        app.MapGet("/api/notes/notebooks", async (CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
            Results.Ok(await workspaces.For(user.Account).Notes.NotebooksAsync(cancellationToken)));

        app.MapPost("/api/notes/notebooks", async (NameIt request, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
            Results.Ok(await workspaces.For(user.Account).Notes.CreateNotebookAsync(request.Name, cancellationToken)));

        // Everything still to do, and what's been done since a moment: the start of the person's day, which only their app
        // knows, as it does which day that is. Every list comes with it, for the cards and for choosing one.
        app.MapGet("/api/notes/todos", async (DateTimeOffset? since, string? today, CurrentUser user, UserWorkspaces workspaces, ShareLinks links,
            CancellationToken cancellationToken) =>
        {
            var page = await workspaces.For(user.Account).Notes.TodosAsync(since, cancellationToken, Day(today));
            var shared = Shared(links, user);
            return Results.Ok(new
            {
                page.Todos,
                lists = page.Lists.Select(list => new { list.Path, list.Name, shared = shared(list.Path), list.Open, list.NoList }),
                archived = page.Archived.Select(list => new { list.Path, list.Name, shared = shared(list.Path), list.Open, list.NoList }),
                // That one can be moved by itself, for an app that can't be sure its host isn't an older one.
                turns = true,
                page.Reading
            });
        });

        // All of it, or only what was in one list, or only what had a day, for showing each where it would be.
        app.MapGet("/api/notes/todos/done", async (string? before, int? limit, string? list, bool? dated, CurrentUser user,
            UserWorkspaces workspaces, CancellationToken cancellationToken) =>
            Results.Ok(await workspaces.For(user.Account).Notes.DoneAsync(before, limit, cancellationToken, list, dated == true)));

        // What to remind the person of: to-dos with a time that has come today, not yet done nor seen, and those that come
        // within the hour; or days ahead, for a phone to have its system remind of them, as for events.
        app.MapGet("/api/notes/reminders", async (string? zone, int? days, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
            Results.Ok(await workspaces.For(user.Account).Notes.RemindersAsync(zone, days, cancellationToken)));

        // One has been seen, so nothing else shows it again.
        app.MapPost("/api/notes/reminders/seen", async (SeenTodo request, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
        {
            await workspaces.For(user.Account).Notes.RemindedAsync(request.Id, Day(request.Day), Time(request.Time), cancellationToken);
            return Results.Ok(new { seen = true });
        });

        app.MapPost("/api/notes/todos", async (NewTodo request, CurrentUser user, UserWorkspaces workspaces, UsageService usage,
            CancellationToken cancellationToken) =>
        {
            var workspace = workspaces.For(user.Account);
            var made = await workspace.Notes.AddAsync(request.Text, Day(request.Day), request.List, cancellationToken, request.Adding,
                Time(request.Time), Repeat(request.Repeat));
            usage.Invalidate(workspace.Root);
            return Results.Ok(made);
        });

        // What's said is changed, a day of null included, and the rest stays. Its id can be another afterwards: it goes by
        // what the to-do says and where it is.
        app.MapPatch("/api/notes/todos/{id}", async (string id, JsonElement request, CurrentUser user, UserWorkspaces workspaces,
            UsageService usage, CancellationToken cancellationToken) =>
        {
            var workspace = workspaces.For(user.Account);
            var changed = await workspace.Notes.ChangeAsync(id, Change(request), cancellationToken);
            usage.Invalidate(workspace.Root);
            return Results.Ok(changed);
        });

        // Among the rest for a day, or of a list, beside one that's there.
        app.MapPost("/api/notes/todos/{id}/place", async (string id, PlaceTodo request, CurrentUser user, UserWorkspaces workspaces,
            UsageService usage, CancellationToken cancellationToken) =>
        {
            var workspace = workspaces.For(user.Account);
            var placed = await workspace.Notes.PlaceAsync(id,
                new TodoPlace(Day(request.Day), request.List, request.After, request.Before, Day(request.Today)), cancellationToken);
            usage.Invalidate(workspace.Root);
            return Results.Ok(placed);
        });

        app.MapDelete("/api/notes/todos/{id}", async (string id, CurrentUser user, UserWorkspaces workspaces, UsageService usage,
            CancellationToken cancellationToken) =>
        {
            var workspace = workspaces.For(user.Account);
            var updatedIds = await workspace.Notes.RemoveAsync(id, cancellationToken);
            usage.Invalidate(workspace.Root);
            return Results.Ok(new { deleted = true, updatedIds });
        });

        app.MapPost("/api/notes/lists", async (NameIt request, CurrentUser user, UserWorkspaces workspaces, UsageService usage,
            CancellationToken cancellationToken) =>
        {
            var workspace = workspaces.For(user.Account);
            var made = await workspace.Notes.CreateListAsync(request.Name, cancellationToken);
            usage.Invalidate(workspace.Root);
            return Results.Ok(new { made.Path, made.Name, shared = false, made.Open, made.NoList });
        });

        // What's still to do in one list, for looking in one that's been put away.
        app.MapGet("/api/notes/lists", async (string? path, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
            Results.Ok(new { todos = await workspaces.For(user.Account).Notes.ListTodosAsync(path ?? "", cancellationToken) }));

        // Out of sight with everything in it, or back where it was. Nothing in it changes, and links to it go on working.
        app.MapPost("/api/notes/lists/archive", async (string? path, ArchiveList request, CurrentUser user, UserWorkspaces workspaces,
            CancellationToken cancellationToken) =>
        {
            await workspaces.For(user.Account).Notes.ArchiveListAsync(path ?? "", request.Archived, cancellationToken);
            return Results.Ok(new { request.Archived });
        });

        // After another list, or first.
        app.MapPost("/api/notes/lists/place", async (string? path, PlaceList request, CurrentUser user, UserWorkspaces workspaces,
            CancellationToken cancellationToken) =>
        {
            await workspaces.For(user.Account).Notes.PlaceListAsync(path ?? "", request.After, cancellationToken);
            return Results.Ok(new { placed = true });
        });

        app.MapPatch("/api/notes/lists", (string? path, NameIt request, HttpContext context, CurrentUser user, UserWorkspaces workspaces,
            SyncOwnership ownership, ShareLinks links, ShareComments comments, CancellationToken cancellationToken) =>
            MoveAsync(context, user, links, comments,
                workspaces.For(user.Account).Notes.RenameListAsync(path ?? "", request.Name, Synced(ownership, user), cancellationToken)));

        app.MapDelete("/api/notes/lists", (string? path, CurrentUser user, UserWorkspaces workspaces, SyncOwnership ownership, ShareLinks links,
            ShareComments comments, CancellationToken cancellationToken) =>
            DeleteAsync(user, links, comments, deleted =>
                workspaces.For(user.Account).Notes.DeleteListAsync(path ?? "", Synced(ownership, user), deleted, cancellationToken)));
    }

    /// <summary>A page under a new name or in a new place, with the links to it and its comments following.</summary>
    private static async Task<IResult> MoveAsync(
        HttpContext context, CurrentUser user, ShareLinks links, ShareComments comments, Task<PlacedPage> moving)
    {
        var placed = await moving;
        links.Follow(user.Id, placed.Moved);
        comments.Follow(user.Id, placed.Moved);
        context.Response.Headers.ETag = placed.Tag;
        return Results.Ok(new { placed.Path, etag = placed.Tag });
    }

    /// <summary>
    /// Things put in Trash, which stop being shared: each as it goes, so that one that fails partway lets go of what did go.
    /// </summary>
    private static async Task<IResult> DeleteAsync(CurrentUser user, ShareLinks links, ShareComments comments, Func<Action<string>, Task> delete)
    {
        var deleted = new List<string>();
        try { await delete(deleted.Add); }
        finally
        {
            links.Forget(user.Id, deleted);
            comments.Forget(user.Id, deleted);
        }
        return Results.Ok(new { deleted = true });
    }

    /// <summary>Whether one of the person's links reaches a page: one to it, or to a folder it's in.</summary>
    private static Func<string, bool> Shared(ShareLinks links, CurrentUser user)
    {
        var paths = links.List(user.Id).SelectMany(link => link.Paths).Distinct(StringComparer.Ordinal).ToArray();
        return path => paths.Any(shared => path == shared || path.StartsWith(shared + "/", StringComparison.Ordinal));
    }

    private static IReadOnlyCollection<string> Synced(SyncOwnership ownership, CurrentUser user) =>
        ownership.Folders(user.Id).Select(folder => folder.Path).ToArray();

    private static DateOnly? Day(string? text) =>
        string.IsNullOrEmpty(text) ? null : NotesService.Day(text) ?? throw new LibraryException("Choose a day, such as 2026-12-18.");

    private static string? Time(string? text) =>
        string.IsNullOrEmpty(text) ? null : NotesService.Time(text) ?? throw new LibraryException("Choose a time, such as 15:00.");

    private static string? Repeat(string? text) =>
        string.IsNullOrEmpty(text) ? null : NotesService.Repeat(text) ?? throw new LibraryException("Choose how often it repeats.");

    private static TodoChange Change(JsonElement request)
    {
        if (request.ValueKind != JsonValueKind.Object) throw Unclear();
        bool? done = null;
        string? text = null, list = null;
        DateOnly? day = null, today = null, turn = null;
        string? time = null, repeat = null;
        bool changesDay = false, changesTime = false, changesRepeat = false, changesTurn = false;
        foreach (var said in request.EnumerateObject())
            switch (said.Name)
            {
                case "done" when said.Value.ValueKind is JsonValueKind.True or JsonValueKind.False: done = said.Value.GetBoolean(); break;
                case "text" when said.Value.ValueKind == JsonValueKind.String: text = said.Value.GetString(); break;
                case "list" when said.Value.ValueKind == JsonValueKind.String: list = said.Value.GetString(); break;
                case "day" when said.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null:
                    changesDay = true;
                    day = Day(said.Value.GetString());
                    break;
                case "time" when said.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null:
                    changesTime = true;
                    time = Time(said.Value.GetString());
                    break;
                case "repeat" when said.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null:
                    changesRepeat = true;
                    repeat = Repeat(said.Value.GetString());
                    break;
                case "turn" when said.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null:
                    changesTurn = true;
                    turn = Day(said.Value.GetString());
                    break;
                case "today" when said.Value.ValueKind == JsonValueKind.String: today = Day(said.Value.GetString()); break;
                default: throw Unclear();
            }
        return new TodoChange(done, changesDay, day, text, list)
        {
            ChangesTime = changesTime, Time = time, ChangesRepeat = changesRepeat, Repeat = repeat,
            ChangesTurn = changesTurn, Turn = turn, Today = today
        };

        static LibraryException Unclear() => new("Say what to change: done, day, time, repeat, turn, text or list.");
    }
}

/// <summary>A to-do's reminder somebody has seen: the to-do, and the day and time it was for.</summary>
public sealed record SeenTodo(string? Id = null, string? Day = null, string? Time = null);

/// <param name="Notebook">The notebook's folder, or nothing for a note in none.</param>
/// <param name="Content">What's typed so far, as a page is saved.</param>
/// <param name="Sitting">The editor it's open in, which goes on to save it.</param>
public sealed record NewNote(
    string? Notebook, string? Content, string? Sitting = null, long Number = 0, bool SupportsTaskPlans = false,
    bool SupportsTaskTurns = false);
public sealed record MoveNote(string? Notebook);
public sealed record NameIt(string? Name);
/// <param name="Day">A day, as 2026-12-18, or nothing.</param>
/// <param name="List">The list's page.</param>
/// <param name="Adding">An id for this one to-do, the same each time it's sent, so that it's added once.</param>
/// <param name="Time">When on that day, as 15:00, and <paramref name="Repeat"/> how it comes back, as FREQ=WEEKLY;BYDAY=WE.</param>
public sealed record NewTodo(string? Text, string? Day, string? List, string? Adding = null, string? Time = null, string? Repeat = null);
/// <param name="Day">The day to put it on, or nothing to put it in a list, with the day it has.</param>
/// <param name="Today">The day it is where the person is.</param>
public sealed record PlaceTodo(string? Day, string? List, string? After, string? Before, string? Today);
public sealed record FavoriteNote(bool Favorite);
public sealed record ArchiveList(bool Archived);
/// <param name="After">The list it goes after, by its page, or nothing to be first.</param>
public sealed record PlaceList(string? After);
