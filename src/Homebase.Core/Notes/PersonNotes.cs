using Homebase.Core.Accounts;
using Homebase.Core.Pages;
using Homebase.Core.Sharing;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Notes;

/// <summary>Whose something shared is.</summary>
public sealed record NoteOwner(string Id, string Name);

/// <param name="Owner">Whose it is, when it's shared with the person, or null for their own.</param>
/// <param name="Access">What they can do with it, when it's somebody else's.</param>
/// <param name="New">Whether it's been shared with them and they've yet to look at it.</param>
/// <param name="Leaves">Whether it's shared by itself, so that they can have it off their list. One in a shared notebook goes with that.</param>
public sealed record PersonNote(Note Note, NoteOwner? Owner, ShareAccess? Access, bool New, bool Leaves);

public sealed record PersonNotesPage(IReadOnlyList<PersonNote> Notes, string? Next, int Reading);

public sealed record SharedNotebook(string Path, string Name, NoteOwner Owner, ShareAccess Access, bool New);

/// <param name="Shared">Other people's that are shared with the person.</param>
/// <param name="AnyShared">Whether anything in Notes is, a notebook or a note.</param>
/// <param name="Others">Whether there's anybody else here to share with.</param>
public sealed record PersonNotebooks(NotebookList Own, IReadOnlyList<SharedNotebook> Shared, bool AnyShared, bool Others);

public sealed record PersonList(TodoList List, NoteOwner? Owner, ShareAccess? Access, bool New);

public sealed record PersonTodos(IReadOnlyList<Todo> Todos, IReadOnlyList<PersonList> Lists, IReadOnlyList<PersonList> Archived, int Reading);

/// <summary>Somebody else here, and what they can do with something of the person's.</summary>
/// <param name="Access">What they've been given of it by itself, or null when it isn't shared with them.</param>
/// <param name="Notebook">What they can do with it because the notebook it's in is shared with them, or null when that isn't.</param>
public sealed record PersonShare(string Id, string Name, ShareAccess? Access, ShareAccess? Notebook);

/// <summary>A page of somebody else's that the person has asked for, once it's known they may.</summary>
/// <param name="Path">Where it is in its owner's folder, which nobody else is ever told.</param>
/// <param name="Address">What it's known by to the person.</param>
/// <param name="Notebook">The notebook it's in, when that's shared with them too.</param>
public sealed record ReachedPage(
    UserAccount Owner, UserWorkspace Workspace, string Path, string Address, ShareAccess Access, NoteShare Share, NoteShare? Notebook)
{
    /// <summary>
    /// What its notebook lets the person do with something in there, or null when it's not in one that's shared. A folder of
    /// a whole other app's notes, which notes straight in it have for a notebook, holds other notebooks too, so being in
    /// there isn't enough.
    /// </summary>
    internal ShareAccess? InNotebook(string path) =>
        Notebook is { } book && book.Path.Contains('/') && PageSource.Inside(path, book.Path) ? book.Access : null;

    public bool CanEdit => Access == ShareAccess.Edit;
    public bool CanComment => Access >= ShareAccess.Comment;
}

/// <summary>Everybody's notes and to-dos as each person has them.</summary>
public sealed class PeopleNotes(UserWorkspaces workspaces, UserStore users, NoteShares shares)
{
    public PersonNotes For(UserAccount person) => new(person, workspaces, users, shares);
}

/// <summary>
/// One person's notes and to-dos with what other people here share with them among their own (docs/notes.md, Sharing with
/// people). What's shared stays where it is, in its owner's files, and is read and changed there: this finds it, says what
/// the person may do with it, and calls it by an address that says nothing of where it is.
///
/// An address is <c>.shared/</c>, which no path in anybody's files can start with, then the share. A note or a list shared
/// by itself is <c>.shared/&lt;share&gt;.html</c>, whatever its owner comes to call it; a notebook is
/// <c>.shared/&lt;share&gt;</c>, and a note in one is under that by where it is in it.
/// </summary>
public sealed class PersonNotes(UserAccount me, UserWorkspaces workspaces, UserStore users, NoteShares shares)
{
    private const string Prefix = ".shared/";
    private const string Ending = ".html";

    /// <summary>Somebody who shares things with the person, and what.</summary>
    private sealed record Sharer(UserAccount Account, UserWorkspace Workspace, IReadOnlyList<NoteShare> Shares)
    {
        public NoteOwner Owner { get; } = new(Account.Id, Account.DisplayName);
        public IReadOnlyList<NoteShare> Of(NoteShareKind kind) => Shares.Where(share => share.Kind == kind).ToArray();
    }

    private NotesService Own => workspaces.For(me).Notes;

    private IReadOnlyList<Sharer>? _sharers;

    /// <summary>
    /// Everybody sharing something with the person. Somebody whose account is turned off shares nothing until it's on again,
    /// as their links lead nowhere.
    /// </summary>
    private IReadOnlyList<Sharer> Sharers => _sharers ??= shares.With(me.Id).GroupBy(share => share.OwnerId)
        .Select(group => users.Find(group.Key) is { IsActive: true } owner ? new Sharer(owner, workspaces.For(owner), group.ToArray()) : null)
        .OfType<Sharer>().ToArray();

    private ILookup<string, NoteMark>? _marks;
    private NoteMark? Mark(string ownerId, string path) =>
        (_marks ??= shares.Marks(me.Id).ToLookup(mark => mark.OwnerId))[ownerId].FirstOrDefault(mark => mark.Path == path);

    public static bool IsShared(string? path) => path?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    private static string Address(NoteShare share) => share.Kind == NoteShareKind.Notebook ? Prefix + share.Id : Prefix + share.Id + Ending;

    // ───────────────────────────── Notes ─────────────────────────────

    /// <summary>Notes, the last changed first: the person's own and those shared with them, together.</summary>
    /// <param name="notebook">One of their notebooks, or one that's shared with them, or null for every note.</param>
    /// <param name="shared">Only what's shared with them.</param>
    public async Task<PersonNotesPage> NotesAsync(
        string? notebook, string? query, string? before, int? limit, bool favorites, bool shared, CancellationToken cancellationToken)
    {
        var most = Math.Clamp(limit ?? 200, 1, NotesService.MostAtOnce);
        var after = Spot.Of(before);
        var only = IsShared(notebook) ? Notebook(notebook!) : null;
        var asked = new NotesAsked(only is null ? notebook : null, query, favorites, most + 1);

        var found = new List<Placed<PersonNote>>();
        var reading = 0;
        if (!shared && only is null)
        {
            (var own, reading) = await Own.NoteRowsAsync(asked with { After = after?.For("") }, cancellationToken);
            found.AddRange(own.Select(row => new Placed<PersonNote>(new PersonNote(row.Note, null, null, false, false), row.At, row.Id, "")));
        }
        if (only is not null || string.IsNullOrEmpty(notebook))
            foreach (var (rows, remaining) in await Task.WhenAll(Sharers.Select(sharer => From(sharer))))
            {
                found.AddRange(rows);
                reading += remaining;
            }

        var page = InOrder(found).Take(most + 1).ToArray();
        return new PersonNotesPage(page.Take(most).Select(one => one.What).ToArray(), page.Length > most ? page[most - 1].Cursor : null, reading);

        async Task<(IReadOnlyList<Placed<PersonNote>> Rows, int Reading)> From(Sharer sharer)
        {
            var notes = only is null ? sharer.Of(NoteShareKind.Note) : [];
            var books = sharer.Of(NoteShareKind.Notebook).Where(share => only is null || share.Id == only.Id).ToArray();
            if (notes.Count + books.Length == 0) return ([], 0);
            return await OfOthersAsync<(IReadOnlyList<Placed<PersonNote>>, int)>(([], 0), async () =>
            {
                var theirs = asked with
                {
                    // Whose favorite a note is, its page says only of its owner.
                    Favorites = false,
                    After = after?.For(sharer.Account.Id),
                    Only = new NotesReached(notes.Select(share => share.Path).ToArray(), books.Select(share => share.Path).ToArray(),
                        favorites ? Favorites(sharer) : null)
                };
                var (rows, remaining) = await sharer.Workspace.Notes.NoteRowsAsync(theirs, cancellationToken);
                return (rows.Select(row => new Placed<PersonNote>(Note(sharer, row.Note), row.At, row.Id, sharer.Account.Id)).ToArray(), remaining);
            });
        }

        string[] Favorites(Sharer sharer) => shares.Marks(me.Id)
            .Where(mark => mark.OwnerId == sharer.Account.Id && mark.Favorite).Select(mark => mark.Path).ToArray();
    }

    /// <summary>A note of somebody else's as the person has it.</summary>
    private PersonNote Note(Sharer sharer, Note note)
    {
        var book = sharer.Shares.FirstOrDefault(share => share.Kind == NoteShareKind.Notebook && share.Path == note.Notebook);
        var alone = sharer.Shares.FirstOrDefault(share => share.Kind == NoteShareKind.Note && share.Path == note.Path);
        // Shared both ways, it's known by itself, so that it's the same one whatever its owner calls it, and can be all that either lets it.
        var access = Most(alone, book);
        return new PersonNote(note with
            {
                Path = alone is not null ? Address(alone) : $"{Address(book!)}{note.Path[book!.Path.Length..]}",
                Notebook = book is null ? null : Address(book),
                Editable = note.Editable && access == ShareAccess.Edit,
                Favorite = Mark(sharer.Account.Id, note.Path)?.Favorite == true
            },
            // Of a notebook that's new, each note says so, or nothing in a list of them all would say what is.
            sharer.Owner, access, alone is { Seen: false } || book is { Seen: false }, alone is not null);
    }

    private static ShareAccess Most(NoteShare? one, NoteShare? other) =>
        (ShareAccess)Math.Max((int)(one?.Access ?? ShareAccess.View), (int)(other?.Access ?? ShareAccess.View));

    /// <summary>The person's notebooks, and those that are shared with them.</summary>
    public async Task<PersonNotebooks> NotebooksAsync(CancellationToken cancellationToken)
    {
        var own = await Own.NotebooksAsync(cancellationToken);
        var books = Sharers.SelectMany(sharer => sharer.Of(NoteShareKind.Notebook)
                .Where(share => Shows(sharer, share))
                .Select(share => new SharedNotebook(Address(share), NameOf(share.Path), sharer.Owner, share.Access, !share.Seen)))
            .OrderBy(book => book.Name, StringComparer.OrdinalIgnoreCase).ThenBy(book => book.Owner.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        return new PersonNotebooks(own, books, books.Length > 0 || Sharers.Any(sharer => sharer.Of(NoteShareKind.Note).Any(share => Shows(sharer, share))),
            users.List().Any(user => user.IsActive && user.Id != me.Id));
    }

    /// <summary>Makes a note a favorite of the person's, or stops it being one, whoever's it is.</summary>
    public async Task FavoriteAsync(string path, bool favorite, CancellationToken cancellationToken)
    {
        if (!IsShared(path)) await Own.FavoriteAsync(path, favorite, cancellationToken);
        else if (Reach(path) is var page) shares.Mark(me.Id, page.Owner.Id, page.Path, favorite: favorite);
    }

    /// <summary>Whether the person has made a page of somebody else's a favorite.</summary>
    public bool IsFavorite(ReachedPage page) => Mark(page.Owner.Id, page.Path)?.Favorite == true;

    // ───────────────────────────── One of somebody else's ─────────────────────────────

    /// <summary>
    /// A page the person has asked for by its address, if it's shared with them: a note or a list, and nothing else that's
    /// in its owner's files.
    /// </summary>
    public ReachedPage Reach(string? address, ShareAccess need = ShareAccess.View)
    {
        var (id, inside) = Split(address);
        foreach (var sharer in Sharers)
            if (sharer.Shares.FirstOrDefault(share => share.Id == id) is { } share)
            {
                if (share.Kind == NoteShareKind.Notebook ? inside is null : inside is not null) break;
                var path = inside is null ? share.Path : $"{share.Path}/{inside}";
                if (!Here(sharer, path))
                {
                    // Renamed by its owner while it was open here.
                    if (inside is null || shares.Moved(sharer.Account.Id, path) is not { } moved || !Here(sharer, moved)) break;
                    path = moved;
                }
                // Where it is says what it is, and which notebook it's in now.
                if (NotesService.Whereabouts(path) is not { } where || where.List != (share.Kind == NoteShareKind.List)) break;
                var book = sharer.Shares.FirstOrDefault(one => one.Kind == NoteShareKind.Notebook && one.Path == where.Notebook);
                var alone = sharer.Shares.FirstOrDefault(one => one.Kind != NoteShareKind.Notebook && one.Path == path);
                if ((alone ?? book) is null) break;
                var access = Most(alone, book);
                if (access < need)
                    throw new LibraryException(need == ShareAccess.Comment ? $"{sharer.Owner.Name} hasn’t shared this for comments."
                        : $"{sharer.Owner.Name} shared this only to look at.", "forbidden");
                return new ReachedPage(sharer.Account, sharer.Workspace, path,
                    alone is not null ? Address(alone) : $"{Address(book!)}{path[book!.Path.Length..]}", access, alone ?? book!, book);
            }
        throw NotShared();
    }

    /// <summary>
    /// What the person can do with each file a page of somebody else's names, by where it is, or null for one they don't have
    /// along with it. What's the page's own is theirs as the page is, and whatever else is in a notebook that's shared as that is.
    /// </summary>
    public async Task<Func<string, ShareAccess?>> FilesOfAsync(ReachedPage page, CancellationToken cancellationToken)
    {
        var own = await FoldersOfAsync(page.Owner.Id, page.Workspace.Library, page.Path, cancellationToken);
        return file => own.Any(folder => PageSource.Inside(file, folder)) ? page.Access : page.InNotebook(file);
    }

    /// <summary>Whether a folder beside a page of somebody else's goes along when the person gives the page another name.</summary>
    public async Task<Func<string, bool>> TakesAlongAsync(ReachedPage page, CancellationToken cancellationToken)
    {
        var own = await FoldersOfAsync(page.Owner.Id, page.Workspace.Library, page.Path, cancellationToken);
        return folder => own.Contains(folder) || page.InNotebook(folder) == ShareAccess.Edit;
    }

    /// <summary>
    /// The folders beside a page of somebody else's that are its own. One that's so only because the page links into it has to
    /// be known for it from before anybody else could have typed that, or an editor could have any folder of its owner's by
    /// calling the note what that's called. It's known from when its owner shared it (<see cref="SettleAsync"/>), or now, when
    /// the page is still as it was brought in.
    /// </summary>
    internal async Task<IReadOnlyList<string>> FoldersOfAsync(string ownerId, LibraryService library, string path, CancellationToken cancellationToken)
    {
        var (kept, linked, untouched) = await library.FoldersOfAsync(path, cancellationToken);
        var known = linked.Where(folder => shares.Owns(ownerId, folder)).ToArray();
        if (known.Length == linked.Count || !untouched) return [.. kept, .. known];
        shares.Own(ownerId, linked);
        return [.. kept, .. linked];
    }

    /// <summary>Whether there's a page there, named in the one way its path is written and no other that leads to it.</summary>
    private static bool Here(Sharer sharer, string path, bool requireAvailable = false) =>
        PageSource.IsPage(path) && Find(sharer, path, requireAvailable) is { IsDirectory: false } found && found.Path == path;

    private static LibraryEntry? Find(Sharer sharer, string path, bool requireAvailable) => requireAvailable
        ? sharer.Workspace.Library.FindAvailable(path) : sharer.Workspace.Library.Find(path);

    /// <summary>
    /// Whether something that's shared is still there as what it was shared as. Its owner can move a note out of Notes, or a
    /// notebook into another, and it goes on being shared for when it's back, but there's nothing of it to see meanwhile.
    /// </summary>
    private static bool Shows(Sharer sharer, NoteShare share, bool requireAvailable = false) => share.Kind == NoteShareKind.Notebook
        // The notebook that a note in that folder would be in.
        ? NotesService.Whereabouts($"{share.Path}/note{Ending}")?.Notebook == share.Path && Find(sharer, share.Path, requireAvailable) is { IsDirectory: true }
        : NotesService.Whereabouts(share.Path) is { } where && where.List == (share.Kind == NoteShareKind.List) && Here(sharer, share.Path, requireAvailable);

    /// <summary>A shared notebook the person has asked for by its address.</summary>
    private NoteShare Notebook(string address, ShareAccess need = ShareAccess.View)
    {
        var id = address.Trim('/')[Prefix.Length..];
        foreach (var sharer in Sharers)
            if (sharer.Of(NoteShareKind.Notebook).FirstOrDefault(share => share.Id == id) is { } share && Shows(sharer, share))
                return share.Access >= need ? share : throw new LibraryException($"{sharer.Owner.Name} shared this only to look at.", "forbidden");
        throw new LibraryException("That notebook isn’t shared with you any more.", "not_found");
    }

    /// <summary>Whose a shared notebook is and where it is, for making a note in it.</summary>
    public (UserWorkspace Workspace, string Path) NotebookToWriteIn(string address)
    {
        var share = Notebook(address, ShareAccess.Edit);
        return (Sharers.Single(sharer => sharer.Account.Id == share.OwnerId).Workspace, share.Path);
    }

    /// <summary>What a page of somebody else's is known by, if it's shared with the person.</summary>
    public string? AddressOf(string ownerId, string path) =>
        Sharers.FirstOrDefault(sharer => sharer.Account.Id == ownerId) is { } owner && NotesService.Whereabouts(path) is { } where
            ? owner.Shares.FirstOrDefault(share => share.Path == path) is { } alone ? Address(alone)
                : owner.Shares.FirstOrDefault(share => share.Kind == NoteShareKind.Notebook && share.Path == where.Notebook) is { } book
                    ? $"{Address(book)}{path[book.Path.Length..]}" : null
            : null;

    /// <summary>The same person, with whatever's been shared or moved since.</summary>
    public PersonNotes Again() => new(me, workspaces, users, shares);

    /// <summary>
    /// A copy kept beside a page that changed while the person was typing in it. Beside one that's in a shared notebook it's
    /// there for them already; beside one shared by itself, it has to be shared with them too, or they'd never see it.
    /// </summary>
    /// <returns>
    /// What it's known by, or null when it was kept before and isn't shared with them now: asking again for what they were
    /// given once doesn't give it to them again.
    /// </returns>
    public string? KeepCopy(ReachedPage beside, KeptCopy copy) => AddressOf(beside.Owner.Id, copy.Path) is { } there ? there
        : copy.Made ? Address(shares.Share(beside.Owner.Id, me.Id, copy.Path, beside.Share.Kind, beside.Access, seen: true, beside.Share.Files)) : null;

    /// <summary>
    /// The person has looked at something that was shared with them: a notebook, or any note in it, which is then no newer than
    /// that one. A note that's shared by itself can be in a notebook that is too, and has been looked at as both.
    /// </summary>
    public void See(string? address)
    {
        var mine = shares.With(me.Id);
        if (mine.FirstOrDefault(share => share.Id == Split(address).Id) is not { } seen) return;
        shares.See(me.Id, seen.Id);
        if (seen.Kind == NoteShareKind.Note && NotesService.Whereabouts(seen.Path)?.Notebook is { } book
            && mine.FirstOrDefault(share => share.Kind == NoteShareKind.Notebook && share.OwnerId == seen.OwnerId && share.Path == book) is { } its)
            shares.See(me.Id, its.Id);
    }

    /// <summary>The person doesn't want something that's shared with them. Its owner's is as it was, and can be shared with them again.</summary>
    public void Leave(string? address)
    {
        var (id, inside) = Split(address);
        if (inside is not null)
            throw new LibraryException("This note is in a notebook that’s shared with you. Remove the notebook instead.", "conflict");
        if (shares.Find(me.Id, id) is null) throw NotShared();
        shares.Leave(me.Id, id);
    }

    /// <summary>How many things are newly shared with the person in Notes, and how many lists.</summary>
    public (int Notes, int Lists) News()
    {
        var unseen = Unseen();
        var lists = unseen.Count(share => share.Kind == NoteShareKind.List);
        return (unseen.Count - lists, lists);
    }

    /// <summary>What's newly shared with the person in Notes and To-dos.</summary>
    internal IReadOnlyList<NoteShare> Unseen() =>
        Sharers.SelectMany(sharer => sharer.Shares.Where(share => !share.Seen && MayShow(sharer, share))).ToArray();

    /// <summary>
    /// Whether something that's shared is there, or can't be looked for just now: a drive that's away or a folder that can't
    /// be read doesn't say it's gone, nor keep the rest from being counted.
    /// </summary>
    private static bool MayShow(Sharer sharer, NoteShare share)
    {
        try { return Shows(sharer, share, requireAvailable: true); }
        catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException) { return true; }
    }

    private static (string Id, string? Inside) Split(string? address)
    {
        if (!IsShared(address)) throw NotShared();
        var rest = address!.Trim('/')[Prefix.Length..];
        var slash = rest.IndexOf('/');
        return slash < 0
            ? (rest.EndsWith(Ending, StringComparison.Ordinal) ? rest[..^Ending.Length] : rest, null)
            : (rest[..slash], rest[(slash + 1)..]);
    }

    // ───────────────────────────── Sharing one's own ─────────────────────────────

    /// <summary>Everybody else here, and what each can do with a note, a notebook or a list of the person's.</summary>
    public async Task<IReadOnlyList<PersonShare>> PeopleAsync(string? path, CancellationToken cancellationToken)
    {
        var kind = await Own.KindAsync(path, cancellationToken);
        return People(path!.Trim('/'), kind);
    }

    private IReadOnlyList<PersonShare> People(string path, NoteShareKind kind)
    {
        var mine = shares.By(me.Id);
        var book = kind == NoteShareKind.Note ? NotesService.Whereabouts(path)?.Notebook : null;
        return Others(users, me).Select(person => new PersonShare(person.Id, person.Name,
            mine.FirstOrDefault(share => share.PersonId == person.Id && share.Path == path)?.Access,
            book is null ? null : mine.FirstOrDefault(share => share.PersonId == person.Id && share.Path == book)?.Access)).ToArray();
    }

    /// <summary>
    /// Everybody else here, for sharing something with, by name. Two people can have the same one, and then each is told
    /// apart by the one they sign in with.
    /// </summary>
    internal static IReadOnlyList<NoteOwner> Others(UserStore users, UserAccount me)
    {
        var others = users.List().Where(user => user.IsActive && user.Id != me.Id).ToArray();
        var twice = others.GroupBy(user => user.DisplayName, StringComparer.OrdinalIgnoreCase).Where(same => same.Count() > 1)
            .Select(same => same.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return others.OrderBy(user => user.DisplayName, StringComparer.OrdinalIgnoreCase).Select(user => new NoteOwner(user.Id,
            twice.Contains(user.DisplayName) ? $"{user.DisplayName} ({user.Username})" : user.DisplayName)).ToArray();
    }

    /// <summary>Shares something of the person's with somebody here, changes what they can do with it, or stops.</summary>
    /// <param name="access">Null to stop.</param>
    /// <param name="files">Whether that's from My files, which has it there for them too.</param>
    public async Task<IReadOnlyList<PersonShare>> ShareAsync(
        string? path, string? personId, ShareAccess? access, CancellationToken cancellationToken, bool files = false)
    {
        var kind = await Own.KindAsync(path, cancellationToken);
        var what = path!.Trim('/');
        if (access is not { } level) shares.Stop(me.Id, personId ?? "", what);
        else
        {
            if (personId is null || personId == me.Id || users.Find(personId) is not { IsActive: true })
                throw new LibraryException("That person isn’t here any more.", "not_found");
            await SettleAsync(what, kind, cancellationToken);
            shares.Share(me.Id, personId, what, kind, level, files: files);
        }
        return People(what, kind);
    }

    /// <summary>
    /// Keeps which folders are a note's own before anybody else has it, or each note's in a notebook, while the person is the
    /// only one who can have written what it links to. Of one that's shared already, it stays as it was known then, whatever
    /// can be done with it now: whoever it's only for looking at may have been able to change it before.
    /// </summary>
    private async Task SettleAsync(string path, NoteShareKind kind, CancellationToken cancellationToken)
    {
        if (kind == NoteShareKind.List) return;
        var shared = shares.By(me.Id).Select(share => share.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var note in kind == NoteShareKind.Note ? [path] : await Own.PathsInAsync(path, cancellationToken))
            if (!shared.Contains(note) && !(NotesService.Whereabouts(note)?.Notebook is { } book && shared.Contains(book))
                && await workspaces.For(me).Library.FoldersOfAsync(note, cancellationToken) is { Linked.Count: > 0 } folders)
                shares.Own(me.Id, folders.Linked);
    }

    /// <summary>Whether a page or a notebook of the person's is shared with anybody here, by itself or with the notebook it's in.</summary>
    public Func<string, bool> WithPeople()
    {
        var mine = shares.By(me.Id);
        var paths = mine.Select(share => share.Path).ToHashSet(StringComparer.Ordinal);
        return path => paths.Contains(path) || (NotesService.Whereabouts(path) is { Notebook: { } book } && paths.Contains(book));
    }

    /// <summary>Whether anybody here can comment on a page of the person's.</summary>
    public bool AnybodyComments(string path) => NotesService.Whereabouts(path) is { } where
        && shares.By(me.Id).Any(share => share.Access >= ShareAccess.Comment && (share.Path == path || share.Path == where.Notebook));

    // ───────────────────────────── To-dos ─────────────────────────────

    /// <summary>The person's to-dos and lists, with the lists that are shared with them, and what's in those, among their own.</summary>
    public async Task<PersonTodos> TodosAsync(DateTimeOffset? since, DateOnly? today, CancellationToken cancellationToken)
    {
        var own = await Own.SeenAsync(since, null, cancellationToken);
        var rows = own.Rows.ToList();
        var lists = own.Lists.Select(list => (List: new PersonList(list.List, null, null, false), list.Archived, list.Place)).ToList();
        foreach (var (sharer, seen) in await Task.WhenAll(Sharers.Where(sharer => sharer.Of(NoteShareKind.List).Count > 0).Select(SeenAsync)))
            foreach (var share in sharer.Of(NoteShareKind.List))
            {
                if (seen?.Lists.FirstOrDefault(list => list.List.Path == share.Path).List is not { } list) continue;
                var mark = Mark(sharer.Account.Id, share.Path);
                lists.Add((new PersonList(list with { Path = Address(share), NoList = false }, sharer.Owner, share.Access, !share.Seen),
                    mark?.Archived == true, mark?.Place));
                if (mark?.Archived != true)
                    rows.AddRange(seen.Rows.Where(row => row.Todo.Path == share.Path).Select(row => (Known(share, row.Todo), row.Order)));
            }

        async Task<(Sharer, TodosSeen?)> SeenAsync(Sharer sharer) => (sharer, await OfOthersAsync<TodosSeen?>(null, async () =>
            await sharer.Workspace.Notes.SeenAsync(since, sharer.Of(NoteShareKind.List).Select(share => share.Path).ToArray(), cancellationToken)));

        return new PersonTodos(
            TodoOrder.Arrange(rows.Select(row => (NotesService.Upcoming(row.Todo, today), row.Order)), today).ToArray(),
            Ordered(lists.Where(list => !list.Archived)).Select(list => list.List).ToArray(),
            lists.Where(list => list.Archived).Select(list => list.List).OrderBy(list => list.List.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            own.Reading);
    }

    /// <summary>Lists in the order the person has them: what's in none, then those they've put in order, then the rest by name.</summary>
    private static IEnumerable<(PersonList List, bool Archived, long? Place)> Ordered(IEnumerable<(PersonList List, bool Archived, long? Place)> lists) =>
        lists.OrderBy(list => !list.List.List.NoList).ThenBy(list => list.Place ?? long.MaxValue)
            .ThenBy(list => list.List.List.Name, StringComparer.OrdinalIgnoreCase).ThenBy(list => list.List.List.Path, StringComparer.Ordinal);

    /// <summary>A to-do of somebody else's as the person has it.</summary>
    private static Todo Known(NoteShare share, Todo todo) => todo with { Id = Known(share, todo.Id), Path = Address(share) };

    private static string Known(NoteShare share, string id) => $"{share.Id}.{id}";

    /// <summary>What's still to do in one list, put away or not.</summary>
    public async Task<IReadOnlyList<Todo>> ListTodosAsync(string path, CancellationToken cancellationToken)
    {
        if (!IsShared(path)) return await Own.ListTodosAsync(path, cancellationToken);
        var page = Reach(path);
        return (await page.Workspace.Notes.ListTodosAsync(page.Path, cancellationToken)).Select(todo => Known(page.Share, todo)).ToArray();
    }

    /// <summary>What's been done, the last first: all of it, only what was in one list, or only what had a day.</summary>
    public async Task<DonePage> DoneAsync(string? before, int? limit, string? list, bool dated, CancellationToken cancellationToken)
    {
        var most = Math.Clamp(limit ?? 200, 1, NotesService.MostAtOnce);
        var after = Spot.Of(before);
        var found = new List<Placed<Todo>>();
        if (!IsShared(list))
            found.AddRange((await Own.DoneRowsAsync(after?.For(""), most + 1, list, dated, null, cancellationToken))
                .Select(row => new Placed<Todo>(row.Todo, row.At, row.Id, "")));
        if (list is null || IsShared(list))
        {
            var only = list is null ? null : Reach(list).Share;
            foreach (var sharer in Sharers)
            {
                var those = sharer.Of(NoteShareKind.List).Where(share => only is null ? Mark(sharer.Account.Id, share.Path)?.Archived != true : share.Id == only.Id).ToArray();
                if (those.Length == 0) continue;
                found.AddRange(await OfOthersAsync<IReadOnlyList<Placed<Todo>>>([], async () =>
                    (await sharer.Workspace.Notes.DoneRowsAsync(after?.For(sharer.Account.Id), most + 1, null, dated, those.Select(share => share.Path).ToArray(), cancellationToken))
                    .Select(row => new Placed<Todo>(Known(those.First(share => share.Path == row.Todo.Path), row.Todo), row.At, row.Id, sharer.Account.Id)).ToArray()));
            }
        }
        var page = InOrder(found).Take(most + 1).ToArray();
        return new DonePage(page.Take(most).Select(one => one.What).ToArray(), page.Length > most ? page[most - 1].Cursor : null);
    }

    /// <summary>Where a list is, and a way of saying a to-do of it as the person has it.</summary>
    private (UserWorkspace Workspace, string? Path, Func<Todo, Todo> Say) List(string? list)
    {
        if (!IsShared(list)) return (workspaces.For(me), list, todo => todo);
        var page = Reach(list, ShareAccess.Edit);
        return (page.Workspace, page.Path, todo => Known(page.Share, todo));
    }

    /// <summary>The same of a to-do, by the id the person has for it.</summary>
    private async Task<(UserWorkspace Workspace, string Id, NoteShare? Share, Func<Todo, Todo> Say)> OneAsync(string id, CancellationToken cancellationToken)
    {
        var dot = id.IndexOf('.');
        if (dot < 0) return (workspaces.For(me), id, null, todo => todo);
        var share = Sharers.SelectMany(sharer => sharer.Of(NoteShareKind.List)).FirstOrDefault(share => share.Id == id[..dot]) ?? throw NotShared();
        var (workspace, path, say) = List(Address(share));
        var its = id[(dot + 1)..];
        // Its owner's own id for it finds it in any of their lists and notes, and whoever asks is who says which list it's
        // in. One that's anywhere else is as though there were none.
        if ((await workspace.Notes.TodoAsync(its, cancellationToken)).Path != path) throw NotesService.NoSuchTodo();
        return (workspace, its, share, say);
    }

    /// <summary>Adds a to-do at the end of a list. Says whose it's in too, whose room it takes.</summary>
    public async Task<(Todo Todo, UserWorkspace In)> AddAsync(string? text, DateOnly? day, string? list, string? adding, string? time, string? repeat,
        CancellationToken cancellationToken)
    {
        var (workspace, path, say) = List(list);
        return (say(await workspace.Notes.AddAsync(text, day, path, cancellationToken, adding, time, repeat, evenArchived: IsShared(list))), workspace);
    }

    /// <summary>Changes a to-do, which can be to move it to another list, the person's own or somebody else's.</summary>
    public async Task<(Todo Todo, IReadOnlyList<UserWorkspace> In)> ChangeAsync(string id, TodoChange change, CancellationToken cancellationToken)
    {
        var (workspace, its, _, say) = await OneAsync(id, cancellationToken);
        if (change.List is null) return (say(await workspace.Notes.ChangeAsync(its, change, cancellationToken)), [workspace]);
        var to = List(change.List);
        var there = change with { List = to.Path ?? "", EvenArchived = IsShared(change.List) };
        return to.Workspace == workspace
            ? (to.Say(await workspace.Notes.ChangeAsync(its, there, cancellationToken)), [workspace])
            : (to.Say(await workspace.Notes.MoveAsync(its, to.Workspace.Notes, to.Path, there, cancellationToken)), [workspace, to.Workspace]);
    }

    /// <summary>Puts a to-do among others: on a day, with what's in everybody's lists, or in a list.</summary>
    public async Task<(Todo Todo, IReadOnlyList<UserWorkspace> In)> PlaceAsync(string id, TodoPlace place, CancellationToken cancellationToken)
    {
        var (workspace, its, share, say) = await OneAsync(id, cancellationToken);
        if (place.Day is { } day)
        {
            var from = new List<TodosFrom> { new(Own, null, todo => todo.Id, _ => true) };
            var used = new List<UserWorkspace> { workspaces.For(me) };
            foreach (var sharer in Sharers)
            {
                var those = sharer.Of(NoteShareKind.List).Where(one => one.Id == share?.Id || Mark(sharer.Account.Id, one.Path)?.Archived != true).ToArray();
                if (those.Length == 0) continue;
                from.Add(new TodosFrom(sharer.Workspace.Notes, those.Select(one => one.Path).ToArray(),
                    todo => Known(those.First(one => one.Path == todo.Path), todo.Id),
                    path => those.Any(one => one.Path == path && one.Access == ShareAccess.Edit)));
                used.Add(sharer.Workspace);
            }
            return (NotesService.Upcoming(say(await NotesService.PlaceOnAsync(from, id, day, place, cancellationToken)), place.Today), used);
        }

        var to = place.List is null ? (Workspace: workspace, Path: (string?)null, Say: say) : List(place.List);
        // What it goes beside is in the list it goes to.
        var there = place with
        {
            List = to.Path, EvenArchived = IsShared(place.List) || (place.List is null && share is not null),
            After = await BesideAsync(place.After), Before = await BesideAsync(place.Before)
        };
        if (to.Workspace == workspace) return (to.Say(await workspace.Notes.PlaceAsync(its, there, cancellationToken)), [workspace]);
        var moved = await workspace.Notes.MoveAsync(its, to.Workspace.Notes, to.Path,
            new TodoChange(null, false, null, null, to.Path) { EvenArchived = there.EvenArchived, Today = place.Today }, cancellationToken);
        if (there.After is null && there.Before is null) return (to.Say(moved), [workspace, to.Workspace]);
        try { moved = await to.Workspace.Notes.PlaceAsync(moved.Id, there with { List = null }, cancellationToken); }
        // It's in the list, and what it was to go beside has gone since: it stays at the end.
        catch (LibraryException error) when (error.Code == "not_found") { }
        return (to.Say(moved), [workspace, to.Workspace]);

        async Task<string?> BesideAsync(string? other)
        {
            if (other is null) return null;
            try
            {
                var (where, known, _, _) = await OneAsync(other, cancellationToken);
                return where == to.Workspace ? known : throw NotesService.NoSuchTodo();
            }
            // Gone already from the list it's being moved to, it goes to the end there too.
            catch (LibraryException error) when (error.Code == "not_found" && to.Workspace != workspace) { return null; }
        }
    }

    /// <summary>Takes a to-do out of its list, and says what others that say the same are known by now.</summary>
    public async Task<(IReadOnlyDictionary<string, string>? Updated, UserWorkspace In)> RemoveAsync(string id, CancellationToken cancellationToken)
    {
        var (workspace, its, share, _) = await OneAsync(id, cancellationToken);
        var updated = await workspace.Notes.RemoveAsync(its, cancellationToken);
        return (share is null || updated is null ? updated
            : updated.ToDictionary(pair => Known(share, pair.Key), pair => Known(share, pair.Value)), workspace);
    }

    /// <summary>Puts a list out of the person's sight, or has it back. Somebody else's is out of nobody else's.</summary>
    public async Task ArchiveListAsync(string path, bool archived, CancellationToken cancellationToken)
    {
        if (!IsShared(path)) await Own.ArchiveListAsync(path, archived, cancellationToken);
        else if (Reach(path) is var page) shares.Mark(me.Id, page.Owner.Id, page.Path, archived: archived);
    }

    /// <summary>Puts a list after another, or ahead of all of them, whosever they are.</summary>
    public async Task PlaceListAsync(string path, string? after, CancellationToken cancellationToken)
    {
        var (_, lists, _) = await Own.SeenAsync(null, null, cancellationToken);
        var all = lists.Where(list => !list.Archived && !list.List.NoList).Select(list => (list.List.Path, list.List.Name, list.Place))
            .Concat(from sharer in Sharers
                from share in sharer.Of(NoteShareKind.List)
                let mark = Mark(sharer.Account.Id, share.Path)
                where mark?.Archived != true && sharer.Workspace.Library.Find(share.Path) is not null
                select (Path: Address(share), Name: Path.GetFileNameWithoutExtension(share.Path), mark?.Place))
            .OrderBy(list => list.Place ?? long.MaxValue).ThenBy(list => list.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(list => list.Path, StringComparer.Ordinal).ToList();
        if (all.FindIndex(list => list.Path == path.Trim('/')) is not (>= 0 and var from)) throw new LibraryException("This list is no longer here.", "not_found");
        var moving = all[from];
        all.RemoveAt(from);
        var at = after is null ? 0 : all.FindIndex(list => list.Path == after.Trim('/')) + 1;
        if (after is not null && at == 0) throw new LibraryException("This list is no longer here.", "not_found");
        all.Insert(at, moving);
        // There are never so many that each can't simply be numbered, and only those whose number is another are written.
        for (var index = 0; index < all.Count; index++)
        {
            if (all[index].Place == index + 1) continue;
            if (!IsShared(all[index].Path)) await Own.NumberListAsync(all[index].Path, index + 1, cancellationToken);
            else if (Reach(all[index].Path) is var page) shares.Mark(me.Id, page.Owner.Id, page.Path, place: index + 1);
        }
    }

    // ───────────────────────────── Several people's together ─────────────────────────────

    /// <summary>
    /// Something that can fail for what's somebody else's without the person's own going with it: a page of theirs on a
    /// drive that's just been unplugged, say. What can't be had of it isn't there for now.
    /// </summary>
    private static async Task<T> OfOthersAsync<T>(T without, Func<Task<T>> ask)
    {
        try { return await ask(); }
        catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException or SqliteException) { return without; }
    }

    /// <summary>Something from one person's index: when it was, its row there, and whose that is, or nothing for one's own.</summary>
    private sealed record Placed<T>(T What, long At, long Id, string Whose)
    {
        public string Cursor => Whose.Length == 0 ? NotesService.Cursor(At, Id) : $"{NotesService.Cursor(At, Id)}.{Whose}";
    }

    /// <summary>The last first, and of two from the same moment one's own ahead of others', each person's as their index has them.</summary>
    private static IEnumerable<Placed<T>> InOrder<T>(IEnumerable<Placed<T>> found) => found.OrderByDescending(one => one.At)
        .ThenBy(one => one.Whose, StringComparer.Ordinal).ThenByDescending(one => one.Id);

    /// <summary>The last one of a page of several people's, for the next to go on from.</summary>
    private sealed record Spot(long At, long Id, string Whose)
    {
        public static Spot? Of(string? before)
        {
            if (string.IsNullOrEmpty(before)) return null;
            var parts = before.Split('.', 3);
            var (at, id) = NotesService.Cursor(string.Join('.', parts.Take(2)))!.Value;
            return new Spot(at, id, parts.Length == 3 ? parts[2] : "");
        }

        /// <summary>
        /// Where that leaves one person's: after that very one for whoever's it was, and for anybody else after all from its
        /// moment when theirs come first, or before them.
        /// </summary>
        public (long At, long Id) For(string whose) => string.CompareOrdinal(whose, Whose) switch
        {
            0 => (At, Id),
            > 0 => (At, long.MaxValue),
            _ => (At, long.MinValue)
        };
    }

    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static LibraryException NotShared() => new("This isn’t shared with you any more.", "not_found");
}
