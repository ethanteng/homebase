using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Notes;
using Homebase.Core.Pages;
using Homebase.Core.Sharing;
using Homebase.Core.Sync;
using Microsoft.AspNetCore.Http.Features;

namespace Homebase.Server;

/// <summary>
/// /api/notes (docs/notes.md): each person's notes and to-dos, which are pages in their own files, and those other people
/// here share with them. Everything here works from the session's account: what's somebody else's is reached only by an
/// address <see cref="PersonNotes"/> gave, and only for what they were given of it. Opening and saving one's own is
/// /api/files/page, as for any page; one of somebody else's is /api/notes/shared/page.
/// </summary>
internal static class NotesEndpoints
{
    public static void MapNotes(this WebApplication app)
    {
        // Notes, the last changed first. reading is how many are still to be read and so listed by their files' names,
        // for an app to ask again in a moment. Other people's are among them only for an app that says it knows what they
        // are (people), since one from before they could be shared would take them for files of the person's own.
        app.MapGet("/api/notes", async (string? notebook, string? q, string? before, int? limit, bool? favorites, bool? people, bool? shared,
            CurrentUser user, PeopleNotes everybody, UserWorkspaces workspaces, ShareLinks links, CancellationToken cancellationToken) =>
        {
            var person = everybody.For(user.Account);
            var page = people == true
                ? await person.NotesAsync(notebook, q, before, limit, favorites == true, shared == true, cancellationToken)
                : Alone(await workspaces.For(user.Account).Notes.NotesAsync(notebook, q, before, limit, cancellationToken, favorites == true));
            var (linked, withPeople) = (Linked(links, user), person.WithPeople());
            return Results.Ok(new
            {
                notes = page.Notes.Select(one => new
                {
                    one.Note.Path,
                    one.Note.Title,
                    one.Note.Words,
                    one.Note.Notebook,
                    one.Note.Changed,
                    one.Note.Kind,
                    one.Note.Editable,
                    shared = one.Owner is null && linked(one.Note.Path),
                    withPeople = one.Owner is null && withPeople(one.Note.Path),
                    one.Note.Conflict,
                    one.Note.Favorite,
                    one.Owner,
                    access = Access(one.Access),
                    isNew = one.New,
                    one.Leaves
                }),
                page.Next,
                page.Reading
            });
        });

        // A new note, with what's typed so far. It's saved from then on as any page is.
        app.MapPost("/api/notes", async (NewNote request, HttpContext context, CurrentUser user, PeopleNotes everybody, UserWorkspaces workspaces,
            UsageService usage, CancellationToken cancellationToken) =>
        {
            var theirs = PersonNotes.IsShared(request.Notebook);
            var person = everybody.For(user.Account);
            var (workspace, notebook) = theirs ? person.NotebookToWriteIn(request.Notebook!) : (workspaces.For(user.Account), request.Notebook);
            var made = await workspace.Notes.CreateAsync(notebook, request.Content, request.Sitting, request.Number,
                cancellationToken, supportsTaskPlans: request.SupportsTaskPlans, supportsTaskTurns: request.SupportsTaskTurns,
                onlyThere: theirs, supportsColumnWidths: request.SupportsColumnWidths);
            usage.Invalidate(workspace.Root);
            var tag = theirs ? PageAnswers.SharedTag(made.Tag, editable: true) : made.Tag;
            context.Response.Headers.ETag = tag;
            return Results.Ok(new { path = theirs ? person.AddressOf(workspace.UserId, made.Path) : made.Path, etag = tag, made.Merged, supportsColumnWidths = true });
        });

        // To Trash, with its pictures. It stops being shared, and its comments go with it, as for any file.
        app.MapDelete("/api/notes", (string? path, CurrentUser user, UserWorkspaces workspaces, SyncOwnership ownership, ShareLinks links,
            ShareComments comments, NoteShares shares, FileFavorites favorites, CancellationToken cancellationToken) =>
            DeleteAsync(user, links, comments, shares, favorites, deleted =>
                workspaces.For(user.Account).Notes.DeleteAsync(path ?? "", Synced(ownership, user.Id), deleted, cancellationToken), cancellationToken));

        // The file named for the note's title, asked for when somebody leaves the note rather than with every letter of it.
        // Somebody else's is named too when it's whoever may change it that leaves it, and it keeps the address they have for
        // it, unless it's in a notebook, where a note goes by its name.
        app.MapPost("/api/notes/name", async (string? path, HttpContext context, CurrentUser user, PeopleNotes everybody, UserWorkspaces workspaces,
            SyncOwnership ownership, ShareLinks links, ShareComments comments, NoteShares shares, FileFavorites favorites, CancellationToken cancellationToken) =>
        {
            if (!PersonNotes.IsShared(path))
                return await MoveAsync(context, user.Id, links, comments, shares, favorites,
                    () => workspaces.For(user.Account).Notes.NameAsync(path ?? "", Synced(ownership, user.Id), cancellationToken), cancellationToken);
            var person = everybody.For(user.Account);
            var page = person.Reach(path, ShareAccess.Edit);
            using var turn = await favorites.TurnAsync(page.Owner.Id, cancellationToken);
            var placed = await page.Workspace.Notes.NameAsync(page.Path, Synced(ownership, page.Owner.Id), cancellationToken);
            Follow(page.Owner.Id, placed.Moved, links, comments, shares, favorites);
            var tag = PageAnswers.SharedTag(placed.Tag, editable: true);
            context.Response.Headers.ETag = tag;
            return Results.Ok(new { path = person.Again().AddressOf(page.Owner.Id, placed.Path) ?? page.Address, etag = tag });
        });

        app.MapPost("/api/notes/move", (string? path, MoveNote request, HttpContext context, CurrentUser user, UserWorkspaces workspaces,
            SyncOwnership ownership, ShareLinks links, ShareComments comments, NoteShares shares, FileFavorites favorites, CancellationToken cancellationToken) =>
            MoveAsync(context, user.Id, links, comments, shares, favorites,
                () => workspaces.For(user.Account).Notes.MoveAsync(path ?? "", request.Notebook, Synced(ownership, user.Id), cancellationToken), cancellationToken));

        // Kept in the note itself, and no change to it: it has the date it had, and stays saved in an editor it's open in. Of
        // somebody else's note it's kept apart from it, since it's nobody's favorite but whoever says so.
        app.MapPost("/api/notes/favorite", async (string? path, FavoriteNote request, CurrentUser user, PeopleNotes everybody,
            CancellationToken cancellationToken) =>
        {
            await everybody.For(user.Account).FavoriteAsync(path ?? "", request.Favorite, cancellationToken);
            return Results.Ok(new { request.Favorite });
        });

        // A picture or a file, as the request's body, or one that's in My files already, which is copied. It's beside the note
        // when this answers, and in it once the note is saved with src.
        app.MapPost("/api/notes/pictures", (string? path, string? name, Guid? uploadId, string? from, HttpContext context, CurrentUser user,
                PeopleNotes everybody, UserWorkspaces workspaces, UsageService usage, CancellationToken cancellationToken) =>
            AddAsync(path, name, from, context, user, everybody, workspaces, usage, async (notes, page, called, content, length, shared, openSource) =>
            {
                var picture = await notes.AddPictureAsync(page, called, content, length, cancellationToken, uploadId, openSource);
                return shared ? new { picture.Src } : picture;
            }, cancellationToken));

        app.MapPost("/api/notes/files", (string? path, string? name, Guid? uploadId, string? from, HttpContext context, CurrentUser user,
                PeopleNotes everybody, UserWorkspaces workspaces, UsageService usage, CancellationToken cancellationToken) =>
            AddAsync(path, name, from, context, user, everybody, workspaces, usage, async (notes, page, called, content, length, shared, openSource) =>
            {
                var file = await notes.AttachFileAsync(page, called, content, length, cancellationToken, uploadId, openSource);
                return shared ? new { file.Src, file.Size } : file;
            }, cancellationToken));

        app.MapGet("/api/notes/notebooks", async (CurrentUser user, PeopleNotes everybody, ShareLinks links, CancellationToken cancellationToken) =>
        {
            var person = everybody.For(user.Account);
            var books = await person.NotebooksAsync(cancellationToken);
            var (linked, withPeople) = (Linked(links, user), person.WithPeople());
            return Results.Ok(new
            {
                notebooks = books.Own.Notebooks.Select(book => new
                    { book.Path, book.Name, book.From, book.Notes, shared = linked(book.Path), withPeople = withPeople(book.Path) }),
                books.Own.Notes,
                books.Own.Reading,
                sharedNotebooks = books.Shared.Select(book => new { book.Path, book.Name, book.Owner, access = Access(book.Access), isNew = book.New }),
                books.AnyShared,
                books.Others
            });
        });

        app.MapPost("/api/notes/notebooks", async (NameIt request, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
        {
            var made = await workspaces.For(user.Account).Notes.CreateNotebookAsync(request.Name, cancellationToken);
            return Results.Ok(new { made.Path, made.Name, made.From, made.Notes, shared = false, withPeople = false });
        });

        // Everything in it goes with it, and links to any of that, comments and whoever it's shared with follow.
        app.MapPatch("/api/notes/notebooks", async (string? path, NameIt request, CurrentUser user, PeopleNotes everybody, UserWorkspaces workspaces,
            SyncOwnership ownership, ShareLinks links, ShareComments comments, NoteShares shares, FileFavorites favorites, CancellationToken cancellationToken) =>
        {
            using var turn = await favorites.TurnAsync(user.Id, cancellationToken);
            var (book, moved) = await workspaces.For(user.Account).Notes.RenameNotebookAsync(path, request.Name, Synced(ownership, user.Id), cancellationToken);
            Follow(user.Id, moved, links, comments, shares, favorites);
            return Results.Ok(new
            {
                book.Path, book.Name, book.From, book.Notes, shared = Linked(links, user)(book.Path),
                withPeople = everybody.For(user.Account).WithPeople()(book.Path)
            });
        });

        // Everything still to do, and what's been done since a moment: the start of the person's day, which only their app
        // knows, as it does which day that is. Every list comes with it, for the cards and for choosing one. Lists that are
        // shared with them are among them for an app that says it knows what they are, as with notes.
        app.MapGet("/api/notes/todos", async (DateTimeOffset? since, string? today, bool? people, CurrentUser user, PeopleNotes everybody,
            UserWorkspaces workspaces, ShareLinks links, CancellationToken cancellationToken) =>
        {
            var person = everybody.For(user.Account);
            var page = people == true
                ? await person.TodosAsync(since, Day(today), cancellationToken)
                : Alone(await workspaces.For(user.Account).Notes.TodosAsync(since, cancellationToken, Day(today)));
            var (linked, withPeople) = (Linked(links, user), person.WithPeople());
            object Said(PersonList one) => new
            {
                one.List.Path, one.List.Name, shared = one.Owner is null && linked(one.List.Path),
                withPeople = one.Owner is null && withPeople(one.List.Path), one.List.Open, one.List.NoList,
                one.Owner, access = Access(one.Access), isNew = one.New
            };
            return Results.Ok(new
            {
                page.Todos,
                lists = page.Lists.Select(Said),
                archived = page.Archived.Select(Said),
                // That one can be moved by itself, for an app that can't be sure its host isn't an older one.
                turns = true,
                page.Reading
            });
        });

        // All of it, or only what was in one list, or only what had a day, for showing each where it would be.
        app.MapGet("/api/notes/todos/done", async (string? before, int? limit, string? list, bool? dated, bool? people, CurrentUser user,
            PeopleNotes everybody, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
            Results.Ok(people == true
                ? await everybody.For(user.Account).DoneAsync(before, limit, list, dated == true, cancellationToken)
                : await workspaces.For(user.Account).Notes.DoneAsync(before, limit, cancellationToken, list, dated == true)));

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

        // Into one of the person's lists, or somebody else's that they may change. What it takes is its owner's room.
        app.MapPost("/api/notes/todos", async (NewTodo request, CurrentUser user, PeopleNotes everybody, UsageService usage,
            CancellationToken cancellationToken) =>
        {
            var (made, into) = await everybody.For(user.Account).AddAsync(request.Text, Day(request.Day), request.List, request.Adding,
                Time(request.Time), Repeat(request.Repeat), cancellationToken);
            usage.Invalidate(into.Root);
            return Results.Ok(made);
        });

        // What's said is changed, a day of null included, and the rest stays. Its id can be another afterwards: it goes by
        // what the to-do says and where it is.
        app.MapPatch("/api/notes/todos/{id}", async (string id, JsonElement request, CurrentUser user, PeopleNotes everybody,
            UsageService usage, CancellationToken cancellationToken) =>
        {
            var (changed, where) = await everybody.For(user.Account).ChangeAsync(id, Change(request), cancellationToken);
            foreach (var workspace in where) usage.Invalidate(workspace.Root);
            return Results.Ok(changed);
        });

        // Among the rest for a day, or of a list, beside one that's there.
        app.MapPost("/api/notes/todos/{id}/place", async (string id, PlaceTodo request, CurrentUser user, PeopleNotes everybody,
            UsageService usage, CancellationToken cancellationToken) =>
        {
            var (placed, where) = await everybody.For(user.Account).PlaceAsync(id,
                new TodoPlace(Day(request.Day), request.List, request.After, request.Before, Day(request.Today)), cancellationToken);
            foreach (var workspace in where) usage.Invalidate(workspace.Root);
            return Results.Ok(placed);
        });

        app.MapDelete("/api/notes/todos/{id}", async (string id, CurrentUser user, PeopleNotes everybody, UsageService usage,
            CancellationToken cancellationToken) =>
        {
            var (updatedIds, where) = await everybody.For(user.Account).RemoveAsync(id, cancellationToken);
            usage.Invalidate(where.Root);
            return Results.Ok(new { deleted = true, updatedIds });
        });

        app.MapPost("/api/notes/lists", async (NameIt request, CurrentUser user, UserWorkspaces workspaces, UsageService usage,
            CancellationToken cancellationToken) =>
        {
            var workspace = workspaces.For(user.Account);
            var made = await workspace.Notes.CreateListAsync(request.Name, cancellationToken);
            usage.Invalidate(workspace.Root);
            return Results.Ok(new
            {
                made.Path, made.Name, shared = false, withPeople = false, made.Open, made.NoList,
                owner = (NoteOwner?)null, access = (string?)null, isNew = false
            });
        });

        // What's still to do in one list, for looking in one that's been put away.
        app.MapGet("/api/notes/lists", async (string? path, CurrentUser user, PeopleNotes everybody, CancellationToken cancellationToken) =>
            Results.Ok(new { todos = await everybody.For(user.Account).ListTodosAsync(path ?? "", cancellationToken) }));

        // Out of the person's sight with everything in it, or back where it was. Nothing in it changes, links to it go on
        // working, and whoever else has it still does.
        app.MapPost("/api/notes/lists/archive", async (string? path, ArchiveList request, CurrentUser user, PeopleNotes everybody,
            CancellationToken cancellationToken) =>
        {
            await everybody.For(user.Account).ArchiveListAsync(path ?? "", request.Archived, cancellationToken);
            return Results.Ok(new { request.Archived });
        });

        // After another list, or first.
        app.MapPost("/api/notes/lists/place", async (string? path, PlaceList request, CurrentUser user, PeopleNotes everybody,
            CancellationToken cancellationToken) =>
        {
            await everybody.For(user.Account).PlaceListAsync(path ?? "", request.After, cancellationToken);
            return Results.Ok(new { placed = true });
        });

        app.MapPatch("/api/notes/lists", (string? path, NameIt request, HttpContext context, CurrentUser user, UserWorkspaces workspaces,
            SyncOwnership ownership, ShareLinks links, ShareComments comments, NoteShares shares, FileFavorites favorites, CancellationToken cancellationToken) =>
            MoveAsync(context, user.Id, links, comments, shares, favorites,
                () => workspaces.For(user.Account).Notes.RenameListAsync(path ?? "", request.Name, Synced(ownership, user.Id), cancellationToken), cancellationToken));

        app.MapDelete("/api/notes/lists", (string? path, CurrentUser user, UserWorkspaces workspaces, SyncOwnership ownership, ShareLinks links,
            ShareComments comments, NoteShares shares, FileFavorites favorites, CancellationToken cancellationToken) =>
            DeleteAsync(user, links, comments, shares, favorites, deleted =>
                workspaces.For(user.Account).Notes.DeleteListAsync(path ?? "", Synced(ownership, user.Id), deleted, cancellationToken), cancellationToken));

        MapSharing(app);
    }

    /// <summary>Sharing notes, notebooks and lists with other people here (docs/notes.md, Sharing with people), and what's shared with one.</summary>
    private static void MapSharing(WebApplication app)
    {
        // Everybody else here, and what each can do with something of the person's.
        app.MapGet("/api/notes/people", async (string? path, CurrentUser user, PeopleNotes everybody, CancellationToken cancellationToken) =>
            Results.Ok(People(await everybody.For(user.Account).PeopleAsync(path, cancellationToken))));

        // One of them can do this with it from now on, or, with no access, nothing.
        app.MapPut("/api/notes/people", async (string? path, SharePerson request, CurrentUser user, PeopleNotes everybody, CancellationToken cancellationToken) =>
            Results.Ok(People(await everybody.For(user.Account).ShareAsync(path, request.Person,
                string.IsNullOrEmpty(request.Access) ? null : ShareAccessNames.Parse(request.Access), cancellationToken))));

        // How much is shared with the person that they've yet to look at, for a mark on Notes and one on To-dos.
        app.MapGet("/api/notes/shared/new", (CurrentUser user, PeopleNotes everybody) =>
        {
            var (notes, lists) = everybody.For(user.Account).News();
            return Results.Ok(new { notes, lists });
        });

        app.MapPost("/api/notes/shared/seen", (string? path, CurrentUser user, PeopleNotes everybody) =>
        {
            everybody.For(user.Account).See(path);
            return Results.Ok(new { seen = true });
        });

        // Off the person's list, and no longer shared with them. Whoever's it is still has it.
        app.MapDelete("/api/notes/shared", (string? path, CurrentUser user, PeopleNotes everybody) =>
        {
            everybody.For(user.Account).Leave(path);
            return Results.Ok(new { removed = true });
        });

        // A note of somebody else's, opened and saved as one's own is. What its owner has made of it isn't in what's sent.
        app.MapGet("/api/notes/shared/page", async (string? path, HttpContext context, CurrentUser user, PeopleNotes everybody,
            CancellationToken cancellationToken) =>
        {
            var person = everybody.For(user.Account);
            var page = person.Reach(path);
            var read = await page.Workspace.Library.ReadPageAsync(page.Path, cancellationToken);
            var editable = page.CanEdit && read.Editable;
            var favorite = person.IsFavorite(page);
            var files = page.Workspace.Library.AttachedTo(page.Path, read.Html, out var attachmentFolder);
            var tag = PageAnswers.WithFiles(PageAnswers.PersonTag(read.Tag, editable, favorite), attachmentFolder, files);
            context.Response.Headers.CacheControl = "private, no-cache";
            context.Response.Headers.ETag = tag;
            if (PageAnswers.AlreadyHas(context, tag)) return Results.StatusCode(StatusCodes.Status304NotModified);
            return Results.Ok(new
            {
                html = PageDocument.Unlabelled(read.Html), kind = PageAnswers.Kind(read.Kind), editable, favorite,
                files,
                attachmentFolder,
                supportsColumnWidths = true
            });
        });

        app.MapPut("/api/notes/shared/page", async (string? path, SavePage request, HttpContext context, CurrentUser user, PeopleNotes everybody,
            UsageService usage, CancellationToken cancellationToken) =>
        {
            var page = everybody.For(user.Account).Reach(path, ShareAccess.Edit);
            var saved = await page.Workspace.Library.SavePageAsync(page.Path, request.Content ?? "",
                PageAnswers.OwnTag(context.Request.Headers.IfMatch.ToString()), request.Sitting, request.Number, cancellationToken,
                today: NotesService.Day(request.Today), supportsTaskPlans: request.SupportsTaskPlans, supportsTaskTurns: request.SupportsTaskTurns,
                supportsColumnWidths: request.SupportsColumnWidths);
            usage.Invalidate(page.Workspace.Root);
            // This answer doesn't carry favorite state, so a subsequent conditional GET must refresh it.
            var tag = PageAnswers.SharedTag(saved.Tag, editable: true);
            context.Response.Headers.ETag = tag;
            return Results.Ok(new { etag = tag, saved.Merged, supportsColumnWidths = true });
        });

        // Kept beside it, in its owner's files, where both of them have it.
        app.MapPost("/api/notes/shared/page/copy", async (string? path, SavePage request, CurrentUser user, PeopleNotes everybody,
            UsageService usage, CancellationToken cancellationToken) =>
        {
            var person = everybody.For(user.Account);
            var page = person.Reach(path, ShareAccess.Edit);
            var kept = await page.Workspace.Library.KeepPageCopyAsync(page.Path, request.Content ?? "", cancellationToken, request.Sitting, user.Id);
            usage.Invalidate(page.Workspace.Root);
            return Results.Ok(new { path = person.KeepCopy(page, kept), name = kept.Path[(kept.Path.LastIndexOf('/') + 1)..], supportsColumnWidths = true });
        });

        // A picture a shared note shows, or a file it links to, as the note names it: what's beside the note and its own, or
        // in the notebook that's shared, and nothing else of its owner's.
        app.MapGet("/api/notes/shared/page-file", async (string? page, string? src, bool? download, HttpContext context, CurrentUser user,
            PeopleNotes everybody, PhotoPreviews previews, CancellationToken cancellationToken) =>
        {
            var reached = everybody.For(user.Account).Reach(page);
            var library = reached.Workspace.Library;
            var target = PageSource.Resolve(reached.Path, src) is { } resolved && await reached.HoldsAsync(resolved, cancellationToken)
                && library.Find(resolved) is { IsDirectory: false } found && found.Path == resolved
                    ? resolved
                    : throw new LibraryException("That isn’t in what’s shared with you.", "not_found");
            if (download != true) return await ShownFile.AnswerAsync(context, library, target, previews, cancellationToken);
            if (!reached.CanEdit) throw OnlyToLookAt();
            var (stream, name) = await library.OpenFileAsync(target, cancellationToken);
            return Results.File(stream, "application/octet-stream", name, enableRangeProcessing: true);
        });

        app.MapGet("/api/notes/shared/download", async (string? path, CurrentUser user, PeopleNotes everybody, CancellationToken cancellationToken) =>
        {
            var page = everybody.For(user.Account).Reach(path);
            if (!page.CanEdit) throw OnlyToLookAt();
            var (stream, name) = await page.Workspace.Library.OpenFileAsync(page.Path, cancellationToken);
            return Results.File(stream, "application/octet-stream", name, enableRangeProcessing: true);
        });

        // Comments on it, under the person's own name: the same ones its owner reads, and whoever has a link to it.
        app.MapGet("/api/notes/shared/comments", (string? path, CurrentUser user, PeopleNotes everybody, ShareComments comments) =>
        {
            var page = everybody.For(user.Account).Reach(path, ShareAccess.Comment);
            return Results.Ok(new
                { comments = comments.List(page.Owner.Id, page.Path).Select(comment => PageAnswers.Comment(comment, comment.IsBy(user.Id))), commenting = true });
        });

        app.MapPost("/api/notes/shared/comments", (string? path, NewComment request, CurrentUser user, PeopleNotes everybody, ShareComments comments) =>
        {
            var page = everybody.For(user.Account).Reach(path, ShareAccess.Comment);
            var comment = comments.Add(page.Owner.Id, page.Path, new CommentDraft(request.Body, request.Quote, request.Prefix, request.Suffix, request.ReplyTo),
                CommentWriter.Person(user.Account.DisplayName, user.Id));
            return Results.Ok(PageAnswers.Comment(comment, true));
        });

        app.MapPost("/api/notes/shared/comments/{id}/resolve", (string id, string? path, ResolveComment request, CurrentUser user,
            PeopleNotes everybody, ShareComments comments) =>
        {
            var page = everybody.For(user.Account).Reach(path, ShareAccess.Comment);
            var comment = comments.Resolve(page.Owner.Id, page.Path, id, request.Resolved, user.Account.DisplayName);
            return Results.Ok(PageAnswers.Comment(comment, comment.IsBy(user.Id)));
        });

        app.MapDelete("/api/notes/shared/comments/{id}", (string id, string? path, CurrentUser user, PeopleNotes everybody, ShareComments comments) =>
        {
            var page = everybody.For(user.Account).Reach(path, ShareAccess.Comment);
            comments.Remove(page.Owner.Id, page.Path, id, comment => comment.IsBy(user.Id));
            return Results.Ok(new { removed = true });
        });
    }

    /// <param name="add">
    /// Adds it to a note, by where that is for whoever's it is, and says what the note is to call it by. Where it is in
    /// somebody else's files isn't said.
    /// </param>
    private static async Task<IResult> AddAsync(
        string? path, string? name, string? from, HttpContext context, CurrentUser user, PeopleNotes everybody, UserWorkspaces workspaces,
        UsageService usage, Func<NotesService, string, string?, Stream, long?, bool, Func<Task<(FileStream Stream, string Name)>>?, Task<object>> add, CancellationToken cancellationToken)
    {
        // A photo can be larger than the default limit on a request. The library holds it to its own.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = null;
        var page = PersonNotes.IsShared(path) ? everybody.For(user.Account).Reach(path, ShareAccess.Edit) : null;
        var workspace = page?.Workspace ?? workspaces.For(user.Account);
        var at = page?.Path ?? path ?? "";
        // Always out of the person's own files, whoever's note it's for. Open it only if the upload hasn't arrived.
        Func<Task<(FileStream Stream, string Name)>>? openSource = from is null ? null
            : () => workspaces.For(user.Account).Library.OpenFileAsync(from, cancellationToken);
        var added = await add(workspace.Notes, at, name, context.Request.Body, context.Request.ContentLength, page is not null, openSource);
        usage.Invalidate(workspace.Root);
        return Results.Ok(added);
    }

    private static LibraryException OnlyToLookAt() =>
        new("This is shared with you only to look at. Only editors can download.", "forbidden");

    private static object People(IReadOnlyList<PersonShare> people) => new
    {
        people = people.Select(one => new { one.Id, one.Name, access = Access(one.Access), notebook = Access(one.Notebook) })
    };

    private static string? Access(ShareAccess? access) => access is { } level ? ShareAccessNames.Name(level) : null;

    /// <summary>A page of the person's own and nobody else's, as an app from before there could be others has it.</summary>
    private static PersonNotesPage Alone(NotesPage page) =>
        new(page.Notes.Select(note => new PersonNote(note, null, null, false, false)).ToArray(), page.Next, page.Reading);

    private static PersonTodos Alone(TodoPage page)
    {
        static PersonList[] Own(IReadOnlyList<TodoList> lists) => lists.Select(list => new PersonList(list, null, null, false)).ToArray();
        return new PersonTodos(page.Todos, Own(page.Lists), Own(page.Archived), page.Reading);
    }

    /// <summary>A page under a new name or in a new place, with the links to it, its comments and whoever it's shared with following.</summary>
    private static async Task<IResult> MoveAsync(
        HttpContext context, string ownerId, ShareLinks links, ShareComments comments, NoteShares shares, FileFavorites favorites, Func<Task<PlacedPage>> moving, CancellationToken cancellationToken)
    {
        using var turn = await favorites.TurnAsync(ownerId, cancellationToken);
        var placed = await moving();
        Follow(ownerId, placed.Moved, links, comments, shares, favorites);
        context.Response.Headers.ETag = placed.Tag;
        return Results.Ok(new { placed.Path, etag = placed.Tag });
    }

    private static void Follow(string ownerId, IReadOnlyList<EditedEntry> moved, ShareLinks links, ShareComments comments, NoteShares shares,
        FileFavorites favorites)
    {
        links.Follow(ownerId, moved);
        comments.Follow(ownerId, moved);
        shares.Follow(ownerId, moved);
        favorites.Follow(ownerId, moved);
    }

    /// <summary>
    /// Things put in Trash, which stop being shared: each as it goes, so that one that fails partway lets go of what did go.
    /// </summary>
    private static async Task<IResult> DeleteAsync(
        CurrentUser user, ShareLinks links, ShareComments comments, NoteShares shares, FileFavorites favorites,
        Func<Action<string>, Task> delete, CancellationToken cancellationToken)
    {
        using var turn = await favorites.TurnAsync(user.Id, cancellationToken);
        var deleted = new List<string>();
        try { await delete(deleted.Add); }
        finally
        {
            links.Forget(user.Id, deleted);
            comments.Forget(user.Id, deleted);
            shares.Forget(user.Id, deleted);
            favorites.Forget(user.Id, deleted);
        }
        return Results.Ok(new { deleted = true });
    }

    /// <summary>Whether one of the person's links reaches a page: one to it, or to a folder it's in.</summary>
    private static Func<string, bool> Linked(ShareLinks links, CurrentUser user)
    {
        var paths = links.List(user.Id).SelectMany(link => link.Paths).Distinct(StringComparer.Ordinal).ToArray();
        return path => paths.Any(shared => path == shared || path.StartsWith(shared + "/", StringComparison.Ordinal));
    }

    private static IReadOnlyCollection<string> Synced(SyncOwnership ownership, string ownerId) =>
        ownership.Folders(ownerId).Select(folder => folder.Path).ToArray();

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
    bool SupportsTaskTurns = false, bool SupportsColumnWidths = false);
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
/// <param name="Person">Who, by their account's id.</param>
/// <param name="Access">view, comment or edit, or nothing to stop sharing it with them.</param>
public sealed record SharePerson(string? Person, string? Access);
public sealed record ArchiveList(bool Archived);
/// <param name="After">The list it goes after, by its page, or nothing to be first.</param>
public sealed record PlaceList(string? After);
