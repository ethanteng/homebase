using Homebase.Core.Accounts;
using Homebase.Core.Notes;
using Homebase.Core.Pages;
using Homebase.Core.Sync;

namespace Homebase.Core.Sharing;

/// <summary>A file or a folder as somebody has it, called by what it's known by to them.</summary>
/// <param name="Owner">Whose it is, when it's somebody else's, or null for their own.</param>
/// <param name="Access">What they can do with it, when it's somebody else's.</param>
/// <param name="New">Whether it's been shared with them and they've yet to look at it.</param>
/// <param name="Leaves">Whether it's the very thing that's shared, and not something in it: they can have it off their list, and can't move, rename or delete it.</param>
/// <param name="Stays">Whether only its owner can move, rename or delete it, whatever the person can do with what's in it.</param>
/// <param name="With">Who here their own is shared with, by name.</param>
public sealed record PersonFile(
    LibraryEntry Entry, bool Favorite, NoteOwner? Owner, ShareAccess? Access, bool New, bool Leaves, bool Stays, IReadOnlyList<string> With);

/// <summary>Somebody else here, and what they can do with some files of the person's.</summary>
/// <param name="Access">What they've been given of each by itself, or null when they haven't been.</param>
/// <param name="Mixed">Whether it isn't the same for all of them, when there's more than one.</param>
/// <param name="Folder">The most they can do with it because a folder it's in is shared with them, or null when none is.</param>
public sealed record FilePerson(string Id, string Name, ShareAccess? Access, bool Mixed, ShareAccess? Folder);

/// <summary>Where a link in a page leads for whoever's reading it.</summary>
/// <param name="Place">What's there, which says where it opens.</param>
/// <param name="Path">What it's known by to them there.</param>
public sealed record LinkLead(LinkPlace Place, string Path);

public enum LinkPlace
{
    /// <summary>A note or a list, in Notes.</summary>
    Note,
    /// <summary>A web page among files, which may be a note too.</summary>
    Page,
    File,
    Folder,
    /// <summary>Something that comes along with the page, and is asked for as the page names it.</summary>
    Beside,
    /// <summary>Nothing of anybody's here: it opens as any link does.</summary>
    Web
}

/// <summary>Something of the person's that a page of theirs links to.</summary>
/// <param name="Name">What it's called: a note's title, or the name of a file or a folder.</param>
/// <param name="People">Who here has it already, by itself or in something that's shared with them.</param>
/// <param name="WithLink">Whether a public link to the page can already open it as a companion.</param>
public sealed record LinkedThing(string Path, string Name, bool IsDirectory, IReadOnlyList<string> People, bool WithLink);

/// <summary>The shareable linked targets, and whether more were found than could be returned.</summary>
public sealed record LinkedListing(IReadOnlyList<LinkedThing> Linked, bool Truncated = false);

/// <summary>Where a path that somebody sent leads, once it's known they may go there.</summary>
/// <param name="Path">Where it is in its owner's folder, which nobody else is ever told.</param>
/// <param name="Share">What's shared with them that it's in, or null for their own.</param>
/// <param name="Stays">Whether only its owner can move, rename or delete it.</param>
public sealed record FilePlace(UserAccount Owner, UserWorkspace Workspace, string Path, SharedFile? Share, ShareAccess Access, bool Stays)
{
    public LibraryService Library => Workspace.Library;
    public bool IsOwn => Share is null;
    public bool CanEdit => Access == ShareAccess.Edit;

    /// <summary>What something in the same owner's folder, here or under here, is known by to the person.</summary>
    public string Known(string path) => Share is null ? path : PersonFiles.Address(Share, path);

    public string Address => Known(Path);
}

/// <summary>Everybody's files as each person has them.</summary>
public sealed class PeopleFiles(
    UserWorkspaces workspaces, UserStore users, FileShares shares, NoteShares noteShares, PeopleNotes notes, FileFavorites favorites,
    FileFollowers followers, SyncOwnership ownership, UsageService usage)
{
    public PersonFiles For(UserAccount person) =>
        new(person, workspaces, users, shares, noteShares, notes, favorites, followers, ownership, usage);
}

/// <summary>
/// One person's files with what other people here share with them (docs/technical.md, Sharing with people here). What's shared
/// stays where it is, in its owner's folder, and is read and changed there: this finds it, says what the person may do with it,
/// and calls it by an address that says nothing of where it is. It's the one place that leads from what somebody sent to
/// another person's files.
///
/// An address is <c>.shared/</c>, which no path in anybody's files can start with, then the share, what the thing that's
/// shared is called, and where in it: <c>.shared/6b40865a…/Family photos/Maine/Boat.jpg</c>. What it's called is only there
/// for whoever reads it, and says nothing here, so an address goes on leading to a folder its owner has renamed since.
/// </summary>
public sealed class PersonFiles(
    UserAccount me, UserWorkspaces workspaces, UserStore users, FileShares shares, NoteShares noteShares, PeopleNotes notes,
    FileFavorites favorites, FileFollowers followers, SyncOwnership ownership, UsageService usage)
{
    private const string Prefix = ".shared/";

    /// <summary>Somebody who shares files with the person, and what.</summary>
    private sealed record Sharer(UserAccount Account, UserWorkspace Workspace, IReadOnlyList<SharedFile> Shares)
    {
        public NoteOwner Owner { get; } = new(Account.Id, Account.DisplayName);

        /// <summary>The most that's allowed of something by whatever's shared that it is, or is in.</summary>
        public ShareAccess? AccessTo(string path) => Shares.Where(share => Within(path, share.Path)).Max(share => (ShareAccess?)share.Access);

        /// <summary>
        /// Whether something's place and name are only its owner's to choose, as they are of the very thing that's shared, and of
        /// anything in a folder the person can't change. One folder can be shared to change in another that's only to look at, and
        /// be reached through either, so it's the folder it's in that decides.
        /// </summary>
        public bool Keeps(string path, SharedFile through) => path == through.Path || AccessTo(FolderOf(path)) != ShareAccess.Edit;
    }

    private UserWorkspace Mine => workspaces.For(me);

    private IReadOnlyList<Sharer>? _sharers;

    /// <summary>
    /// Everybody sharing files with the person. Somebody whose account is turned off shares nothing until it's on again, as
    /// their links lead nowhere.
    /// </summary>
    private IReadOnlyList<Sharer> Sharers => _sharers ??= InFiles(shares.With(me.Id), noteShares.With(me.Id)).GroupBy(share => share.OwnerId)
        .Select(group => users.Find(group.Key) is { IsActive: true } owner ? new Sharer(owner, workspaces.For(owner), group.ToArray()) : null)
        .OfType<Sharer>().ToArray();

    /// <summary>What's shared as files, and what's shared from My files that's kept as it is in Notes: one thing, in both places.</summary>
    private static IEnumerable<SharedFile> InFiles(IReadOnlyList<SharedFile> files, IReadOnlyList<NoteShare> notes) =>
        files.Concat(notes.Select(share => share.InFiles).OfType<SharedFile>());

    /// <summary>What the person shares from My files.</summary>
    private SharedFile[] ByMe() => InFiles(shares.By(me.Id), noteShares.By(me.Id)).ToArray();

    public static bool IsShared(string? path) => path?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    internal static string Address(SharedFile share, string path) => $"{Prefix}{share.Id}/{NameOf(share.Path)}{path[share.Path.Length..]}";

    /// <summary>
    /// Where a path somebody sent leads: in their own files, or in what's shared with them, if they can do as much there as
    /// they need to. Whether anything's there is for the library to say, as it is of their own.
    /// </summary>
    public FilePlace At(string? address, ShareAccess need = ShareAccess.View)
    {
        if (!IsShared(address)) return new FilePlace(me, Mine, address ?? "", null, ShareAccess.Edit, false);
        var (id, inside) = Split(address!);
        foreach (var sharer in Sharers)
        {
            if (sharer.Shares.FirstOrDefault(share => share.Id == id) is not { } share) continue;
            var path = inside.Length == 0 ? share.Path : $"{share.Path}/{inside}";
            var access = sharer.AccessTo(path)!.Value;
            if (access < need)
                throw new LibraryException(need == ShareAccess.Comment ? $"{sharer.Owner.Name} hasn’t shared this for comments."
                    : $"{sharer.Owner.Name} shared this only to look at.", "forbidden");
            return new FilePlace(sharer.Account, sharer.Workspace, path, share, access, sharer.Keeps(path, share));
        }
        throw NotShared();
    }

    /// <summary>What something in somebody's folder is known by to the person, or null when it isn't shared with them.</summary>
    public string? AddressOf(string ownerId, string path) => ownerId == me.Id ? path
        : Sharers.FirstOrDefault(sharer => sharer.Account.Id == ownerId)?.Shares.Where(share => Within(path, share.Path))
            .MaxBy(share => share.Path.Length) is { } nearest ? Address(nearest, path) : null;

    /// <summary>
    /// The access to each file a page names, including companions its owner approved when sharing the page: of a note, those
    /// that Notes knows to be its own.
    /// </summary>
    public async Task<Func<string, ShareAccess?>> PageFileAccessAsync(FilePlace page, CancellationToken cancellationToken)
    {
        if (page.IsOwn) return _ => ShareAccess.Edit;
        var sharer = Sharers.Single(one => one.Account.Id == page.Owner.Id);
        var alone = sharer.Shares.Where(share => share.Path == page.Path).ToArray();
        IReadOnlyList<string> ofNote = alone.Any(share => share.InNotes is not null)
            ? await notes.For(me).FoldersOfAsync(page.Owner.Id, page.Library, page.Path, cancellationToken) : [];
        return file =>
        {
            var direct = sharer.AccessTo(file);
            if (direct == ShareAccess.Edit || !PageSource.Companions(page.Path).Any(folder => PageSource.Inside(file, folder)))
                return direct;
            var companion = alone.Where(share => (share.InNotes is null ? Companions(share.Id) : ofNote).Any(folder => PageSource.Inside(file, folder)))
                .Max(share => (ShareAccess?)share.Access);
            return new[] { direct, companion }.Max();
        };
    }

    /// <summary>
    /// Where something in somebody's folder that a page of theirs links to is for the person, or null when it isn't shared with
    /// them. That the page links to it gives nobody anything: whoever can change the page can type any link in it.
    /// </summary>
    /// <param name="inNotes">Whether it's in Notes that the page is open, where a note that's there too opens.</param>
    public LinkLead? Lead(UserAccount owner, LibraryService library, string target, bool inNotes)
    {
        if (library.FindSpelled([target]) is not [{ } entry]) return null;
        var isPage = !entry.IsDirectory && PageSource.IsPage(entry.Path);
        var note = !isPage ? null : owner.Id != me.Id ? notes.For(me).AddressOf(owner.Id, entry.Path)
            : NotesService.Whereabouts(entry.Path) is null ? null : entry.Path;
        var file = AddressOf(owner.Id, entry.Path);
        if (note is not null && (inNotes || file is null)) return new LinkLead(LinkPlace.Note, note);
        return file is null ? null : new LinkLead(entry.IsDirectory ? LinkPlace.Folder : isPage ? LinkPlace.Page : LinkPlace.File, file);
    }

    private readonly Dictionary<string, IReadOnlyList<string>> _companions = new(StringComparer.Ordinal);

    private IReadOnlyList<string> Companions(string id)
    {
        if (!_companions.TryGetValue(id, out var paths))
            _companions[id] = paths = shares.Companions(id);
        return paths;
    }

    private static (string Id, string Inside) Split(string address)
    {
        var parts = address[Prefix.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? throw NotShared() : (parts[0], string.Join('/', parts.Skip(2)));
    }

    // ───────────────────────────── Looking ─────────────────────────────

    /// <summary>What's in a folder, the person's own or one that's shared with them.</summary>
    public async Task<(FilePlace Place, DirectoryListing Listing, PersonFile[] Files)> BrowseAsync(string? path, CancellationToken cancellationToken)
    {
        var place = At(path);
        var listing = await place.Library.BrowseAsync(place.Path, cancellationToken);
        return (place with { Path = listing.Path }, listing, Of(place, listing.Entries));
    }

    /// <summary>What's called something like what was typed, in a folder and in those under it.</summary>
    public (FilePlace Place, SearchResults Results, PersonFile[] Files) Search(string? path, string? query, CancellationToken cancellationToken)
    {
        var place = At(path);
        var results = place.Library.Search(place.Path, query, cancellationToken);
        return (place with { Path = results.Path }, results, Of(place, results.Entries));
    }

    /// <summary>Everything that's shared with the person, by itself: what's in a folder is under that.</summary>
    public PersonFile[] Shared() => Sharers.SelectMany(sharer =>
        sharer.Workspace.Library.FindAll(sharer.Shares.Select(share => share.Path))
            .Join(sharer.Shares, entry => entry.Path, share => share.Path, (entry, share) => Theirs(sharer, entry, share))).ToArray();

    /// <summary>
    /// The person's favorites, wherever each is. One with nothing there any more is left out, and is one again if it comes
    /// back; and so is one that isn't shared with them now.
    /// </summary>
    /// <param name="others">Whether other people's are among them, for an app that knows what they are.</param>
    public async Task<PersonFile[]> FavoritesAsync(bool others, CancellationToken cancellationToken)
    {
        PersonFile[] own;
        using (await favorites.BriefTurnAsync(me.Id, cancellationToken))
        {
            // In the same order each time, which the apps then sort by name: two in different folders can share one.
            var paths = favorites.Paths(me.Id).Order(StringComparer.OrdinalIgnoreCase);
            own = Of(At(""), Mine.Library.FindAll(paths));
        }
        if (!others) return own;
        return [.. own, .. from sharer in Sharers
            from kept in Starred[sharer.Account.Id]
            let nearest = sharer.Shares.Where(share => Within(kept, share.Path)).MaxBy(share => share.Path.Length)
            where nearest is not null
            let entry = sharer.Workspace.Library.Find(kept)
            where entry is not null
            select Theirs(sharer, entry, nearest)];
    }

    /// <summary>Makes something a favorite of the person's, or stops it being one, whosever it is.</summary>
    public async Task FavoriteAsync(string? path, bool favorite, CancellationToken cancellationToken)
    {
        if (IsShared(path))
        {
            var place = At(path);
            shares.Favorite(me.Id, place.Owner.Id, favorite ? place.Library.PathOf(place.Path) : place.Path, favorite);
            return;
        }
        using var turn = await favorites.BriefTurnAsync(me.Id, cancellationToken);
        // Only something there can be made one; anything can stop being one.
        if (favorite) favorites.Add(me.Id, Mine.Library.PathOf(path));
        else favorites.Remove(me.Id, path ?? "");
    }

    /// <summary>Whether the person has made a favorite of what's at a place.</summary>
    public bool IsFavorite(FilePlace place) => place.IsOwn ? OwnFavorites.Contains(place.Path) : Starred[place.Owner.Id].Contains(place.Path);

    private IReadOnlySet<string>? _ownFavorites;
    private IReadOnlySet<string> OwnFavorites => _ownFavorites ??= favorites.Paths(me.Id);

    private ILookup<string, string>? _starred;
    private ILookup<string, string> Starred => _starred ??= shares.Favorites(me.Id).ToLookup(one => one.OwnerId, one => one.Path);

    private ILookup<string, string>? _with;

    /// <summary>Who here each of the person's own is shared with, from My files or from Notes.</summary>
    private ILookup<string, string> With
    {
        get
        {
            if (_with is not null) return _with;
            var people = PersonNotes.Others(users, me).ToDictionary(one => one.Id, one => one.Name);
            return _with = shares.By(me.Id).Select(share => (share.Path, share.PersonId))
                .Concat(noteShares.By(me.Id).Select(share => (share.Path, share.PersonId)))
                .Where(one => people.ContainsKey(one.PersonId)).ToLookup(one => one.Path, one => people[one.PersonId]);
        }
    }

    /// <summary>Everything of the person's own that anybody here has, by where it is, from My files or from Notes.</summary>
    public string[] WithPeople() => With.Select(one => one.Key).Order(StringComparer.Ordinal).ToArray();

    private PersonFile[] Of(FilePlace place, IReadOnlyList<LibraryEntry> entries)
    {
        if (place.Share is not { } share)
            return entries.Select(entry => new PersonFile(entry, OwnFavorites.Contains(entry.Path), null, null, false, false, false,
                With[entry.Path].Distinct().Order(StringComparer.OrdinalIgnoreCase).ToArray())).ToArray();
        var sharer = Sharers.Single(one => one.Account.Id == place.Owner.Id);
        return entries.Select(entry => Theirs(sharer, entry, share)).ToArray();
    }

    /// <summary>Something of somebody else's as the person has it.</summary>
    private PersonFile Theirs(Sharer sharer, LibraryEntry entry, SharedFile share) => new(
        entry with { Path = Address(share, entry.Path) }, Starred[sharer.Account.Id].Contains(entry.Path), sharer.Owner,
        sharer.AccessTo(entry.Path), entry.Path == share.Path && !share.Seen, entry.Path == share.Path, sharer.Keeps(entry.Path, share), []);

    /// <summary>The person has looked at something that was shared with them, which then isn't new in Notes either.</summary>
    public void See(string? address)
    {
        var id = One(address).Id;
        shares.See(me.Id, id);
        noteShares.See(me.Id, id);
    }

    /// <summary>The person doesn't want something that's shared with them. Its owner's is as it was, and can be shared with them again.</summary>
    public void Leave(string? address)
    {
        var (id, inside) = One(address);
        if (inside.Length > 0)
            throw new LibraryException("This is in a folder that’s shared with you. Remove the folder instead.", "conflict");
        if (Sharers.All(sharer => sharer.Shares.All(share => share.Id != id))) throw NotShared();
        shares.Leave(me.Id, id);
        noteShares.Leave(me.Id, id);
    }

    private static (string Id, string Inside) One(string? address) => IsShared(address) ? Split(address!) : throw NotShared();

    /// <summary>
    /// How many things are newly shared with the person. One on a drive that's away, or that can't be looked for just now,
    /// is still counted: that doesn't say it's gone.
    /// </summary>
    public int News() => Unseen().Count;

    internal IReadOnlyList<SharedFile> Unseen() => Sharers.SelectMany(sharer => sharer.Shares.Where(share =>
    {
        if (share.Seen) return false;
        try { return sharer.Workspace.Library.FindAvailable(share.Path) is not null; }
        catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException) { return true; }
    })).ToArray();

    // ───────────────────────────── Sharing one's own ─────────────────────────────

    /// <summary>Everybody else here, and what each can do with some files and folders of the person's.</summary>
    public async Task<IReadOnlyList<FilePerson>> PeopleAsync(IReadOnlyList<string>? paths, CancellationToken cancellationToken) =>
        await PeopleAsync(await WhatAsync(paths, cancellationToken), cancellationToken);

    /// <summary>The most linked targets returned at once.</summary>
    private const int MostLinked = 500;

    /// <summary>
    /// What a page of the person's links to among their own files, for sharing it along with the page. What comes along
    /// anyway, its own pictures and files, isn't there, and nor is all of an app's notes at once.
    /// </summary>
    /// <param name="isHere">Whether a name is one this Uncloud is reached by.</param>
    public async Task<LinkedListing> LinkedAsync(string? path, Func<string, bool> isHere, CancellationToken cancellationToken)
    {
        var library = Mine.Library;
        var page = library.PathOf(path);
        if (!PageSource.IsPage(page)) return new([]);
        string html;
        try { html = (await library.ReadPageAsync(page, cancellationToken)).Html; }
        // One that can't be opened here shows nobody a link.
        catch (LibraryException error) when (error.Code is "too_large" or "unreadable") { return new([]); }
        var links = PageLinks.In(html).Select(href => (Href: href, Path: PageLinks.Leads(page, href, isHere)))
            .Where(link => link.Path is not null).ToArray();
        if (links.Length == 0) return new([]);
        // Only relative links can use a page's companion access, including when the page is shared by link.
        var relative = links.GroupBy(link => link.Path!, StringComparer.Ordinal)
            .Where(group => group.All(link => PageSource.Resolve(page, link.Href) == link.Path))
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);

        var (kept, linked, untouched) = await library.FoldersOfAsync(page, cancellationToken);
        var fileShares = shares.By(me.Id);
        var inNotes = noteShares.By(me.Id);
        var files = InFiles(fileShares, inNotes).ToArray();
        var pageFiles = fileShares.Where(share => share.Path == page).ToArray();
        var notebook = NotesService.Whereabouts(page)?.Notebook;
        var pageNotes = inNotes.Where(share => share.Path == page || share.Kind == NoteShareKind.Notebook && share.Path == notebook).ToArray();
        var noteFolders = kept.Concat(linked.Where(folder => pageNotes.Length == 0 || untouched || noteShares.Owns(me.Id, folder))).ToArray();
        var publicFolders = kept.Concat(linked).ToArray();
        var found = library.FindSpelled(links.Select(link => link.Path!).Distinct(StringComparer.Ordinal), cancellationToken).DistinctBy(entry => entry.Path)
            .Where(entry => entry.Path != page && !Along(entry) && !(entry.IsDirectory && IsArea(entry.Path))).Take(MostLinked + 1).ToArray();
        var shown = found.Take(MostLinked).ToArray();
        var titles = await Mine.Notes.TitlesAsync(shown.Select(entry => entry.Path).ToArray(), cancellationToken);
        var people = PersonNotes.Others(users, me).Select(person => person.Id).ToArray();
        return new(shown.Select(entry => new LinkedThing(entry.Path, titles.GetValueOrDefault(entry.Path) ?? entry.Name, entry.IsDirectory,
            people.Where(person => Has(person, entry)).ToArray(), Companion(entry, publicFolders))).ToArray(), found.Length > MostLinked);

        // A page in the folder of a page from Notion is one that was under it there, and is shared by itself.
        bool Companion(LibraryEntry entry, IEnumerable<string> folders) => !entry.IsDirectory && relative.Contains(entry.Path)
            && folders.Any(folder => PageSource.Inside(entry.Path, folder))
            && (!PageSource.IsPage(entry.Path) || PageSource.Inside(entry.Path, PageSource.Companions(page)[1]));

        // A newly written link doesn't expand an existing page share's companion grants. Offer those files explicitly.
        bool Along(LibraryEntry entry) => Companion(entry, publicFolders) && Companion(entry, noteFolders)
            && pageFiles.All(share => Companion(entry, Companions(share.Id)));

        bool Has(string person, LibraryEntry entry) => files.Any(share => share.PersonId == person && Within(entry.Path, share.Path))
            || inNotes.Any(share => share.PersonId == person && (share.Path == entry.Path
                || (share.Kind == NoteShareKind.Notebook && NotesService.Whereabouts(entry.Path)?.Notebook == share.Path)))
            || pageNotes.Any(share => share.PersonId == person && Companion(entry, noteFolders))
            || pageFiles.Any(share => share.PersonId == person && Companion(entry, Companions(share.Id)));
    }

    private static bool IsArea(string path) => NotesService.Areas.Any(area => area.Folder.Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>Shares files and folders of the person's with somebody here, changes what they can do with them, or stops.</summary>
    /// <param name="access">Null to stop.</param>
    /// <param name="fromNotes">Whether that's from Notes, where a note that's shared is only in Notes.</param>
    public async Task<IReadOnlyList<FilePerson>> ShareAsync(
        IReadOnlyList<string>? paths, string? personId, ShareAccess? access, CancellationToken cancellationToken, bool fromNotes = false)
    {
        var what = await WhatAsync(paths, cancellationToken);
        if (access is not null && (personId is null || personId == me.Id || users.Find(personId) is not { IsActive: true }))
            throw new LibraryException("That person isn’t here any more.", "not_found");
        foreach (var (path, inNotes) in what)
        {
            if (inNotes)
            {
                await notes.For(me).ShareAsync(path, personId, access, cancellationToken, files: !fromNotes || !PageSource.IsPage(path));
                // It can be shared as any folder is, from before there were notes in it, which sharing it makes the same share.
                if (access is null) shares.Stop(me.Id, personId ?? "", path);
                continue;
            }
            // Moved out of Notes since it was shared, it's still what it was for whoever has it, and is again if it's put back.
            var note = noteShares.By(me.Id).FirstOrDefault(share => share.PersonId == personId && share.Path == path && share.InFiles is not null);
            if (note is not null && access is { } now) noteShares.Share(me.Id, personId!, path, note.Kind, now);
            else if (access is { } level)
            {
                IReadOnlyList<string>? companions = null;
                if (PageSource.IsPage(path))
                {
                    companions = [];
                    if (shares.By(me.Id).All(share => share.Path != path))
                    {
                        try { companions = await Mine.Library.CompanionFoldersAsync(path, cancellationToken); }
                        // A page that can't be opened can still be shared for download.
                        catch (LibraryException error) when (error.Code is "too_large" or "unreadable") { }
                    }
                }
                shares.Share(me.Id, personId!, path, level, companions: companions);
            }
            else
            {
                shares.Stop(me.Id, personId ?? "", path);
                if (note is not null) noteShares.Stop(me.Id, personId ?? "", path);
            }
        }
        return await PeopleAsync(what, cancellationToken);
    }

    /// <summary>
    /// What's being shared, each where the drive has it. A note, a notebook or a to-do list is shared as it is from Notes, and
    /// is there for whoever it's shared with as well as in their files; everything else in those folders is files only.
    /// </summary>
    private async Task<IReadOnlyList<(string Path, bool InNotes)>> WhatAsync(IReadOnlyList<string>? paths, CancellationToken cancellationToken)
    {
        var what = new List<(string, bool)>();
        foreach (var path in Mine.Library.ShareablePaths(paths)) what.Add((path, await Mine.Notes.HasAsync(path, cancellationToken)));
        return what;
    }

    private async Task<IReadOnlyList<FilePerson>> PeopleAsync(IReadOnlyList<(string Path, bool InNotes)> what, CancellationToken cancellationToken)
    {
        var mine = ByMe();
        var each = new List<(string Path, IReadOnlyDictionary<string, PersonShare>? Notes)>();
        foreach (var (path, inNotes) in what)
            each.Add((path, inNotes ? (await notes.For(me).PeopleAsync(path, cancellationToken)).ToDictionary(one => one.Id) : null));
        return PersonNotes.Others(users, me).Select(person =>
        {
            var theirs = mine.Where(share => share.PersonId == person.Id).ToArray();
            var given = each.Select(one => new[] { one.Notes?.GetValueOrDefault(person.Id)?.Access,
                theirs.FirstOrDefault(share => share.Path == one.Path)?.Access }.Max()).Distinct().ToArray();
            var above = each.Count > 1 ? [] : theirs.Where(share => share.Path != each[0].Path && Within(each[0].Path, share.Path))
                .Select(share => (ShareAccess?)share.Access).Append(each[0].Notes?.GetValueOrDefault(person.Id)?.Notebook);
            return new FilePerson(person.Id, person.Name, given.Length == 1 ? given[0] : null, given.Length > 1, above.Max());
        }).ToArray();
    }

    /// <summary>Whether anybody here can comment on a file of the person's that isn't a note.</summary>
    public bool AnybodyComments(string path) => ByMe().Any(share => share.Access >= ShareAccess.Comment && Within(path, share.Path));

    /// <summary>
    /// A copy kept beside a page that changed while the person was typing in it. In a folder that's shared it's there for them
    /// already; beside a page shared by itself, it has to be shared with them too, or they'd never see it.
    /// </summary>
    /// <returns>
    /// What it's known by, or null when it was kept before and isn't shared with them now: asking again for what they were
    /// given once doesn't give it to them again.
    /// </returns>
    public string? KeepCopy(FilePlace beside, KeptCopy copy) => AddressOf(beside.Owner.Id, copy.Path) is { } there ? there
        : copy.Made && KeptAs(beside, copy.Path) is { } kept ? Address(kept, kept.Path) : null;

    private SharedFile? KeptAs(FilePlace beside, string path) => beside.Share?.InNotes is { } kind
        ? noteShares.Share(beside.Owner.Id, me.Id, path, kind, beside.Access, seen: true, files: true).InFiles
        : shares.Share(beside.Owner.Id, me.Id, path, beside.Access, seen: true);

    // ───────────────────────────── Changing ─────────────────────────────

    /// <summary>
    /// Copies files and folders into a folder, whosever each is. What's somebody else's is copied only by whoever can download
    /// it, and what's put in somebody else's folder is theirs, and takes their room.
    /// </summary>
    public async Task<IReadOnlyList<EditedEntry>> CopyAsync(IReadOnlyList<string>? paths, string? destination, CancellationToken cancellationToken)
    {
        var to = At(destination, ShareAccess.Edit);
        var copied = new List<EditedEntry>();
        var groups = ByOwner(paths);
        if (groups.Count > 1)
        {
            long needed = 0;
            foreach (var (from, its) in groups)
                Check(from, to, () => needed += to.Library.ValidateCopyFrom(from.Library, its, to.Path, cancellationToken));
            to.Library.RequireCopySpace(needed, to.Path);
        }
        foreach (var (from, its) in groups)
            copied.AddRange(await CopyAsync(from, its, to, cancellationToken));
        return copied;
    }

    private async Task<IReadOnlyList<EditedEntry>> CopyAsync(FilePlace from, IReadOnlyList<string>? paths, FilePlace to, CancellationToken cancellationToken)
    {
        var copied = await BusyAsync(from, () => BusyAsync(to, () =>
            to.Library.CopyFromAsync(from.Library, paths, to.Path, cancellationToken)));
        usage.Invalidate(to.Workspace.Root);
        return copied.Select(one => new EditedEntry(AddressOf(from.Owner.Id, one.From) ?? NameOf(one.From), to.Known(one.To))).ToArray();
    }

    /// <summary>
    /// Moves files and folders into a folder, whosever each is. From one person's files to another's, they're copied there and
    /// the originals go to the Trash of whoever had them, so that nobody loses anything because somebody else moved it.
    /// </summary>
    /// <param name="progress">Told how far it's got, when it goes to another drive and so takes a while.</param>
    public async Task<IReadOnlyList<EditedEntry>> MoveAsync(
        IReadOnlyList<string>? paths, string? destination, CancellationToken cancellationToken, MoveProgress? progress = null)
    {
        var to = At(destination, ShareAccess.Edit);
        var groups = ByOwner(paths, "move");
        var addresses = paths?.Any(IsShared) == true
            ? paths.ToLookup(path => At(path, ShareAccess.Edit).Owner.Id)
            : null;
        // From here it would be deleted once it's copied, and what's synced is kept where it is.
        if (to.Owner.Id != me.Id)
            foreach (var path in groups.Where(group => group.From.IsOwn).SelectMany(group => group.Paths ?? []))
                if (HasSynced(me, path.Trim('/')))
                    throw new LibraryException($"“{NameOf(path)}”, or something in it, syncs with your computers, so it can’t be moved to "
                        + "somebody else’s files. Copy it there instead.", "conflict");
        if (groups.Count > 1)
        {
            long needed = 0;
            foreach (var (from, its) in groups)
            {
                if (from.Owner.Id == to.Owner.Id)
                    Check(from, to, () => from.Library.ValidateMove(its, to.Path, Synced(from.Owner)));
                else
                {
                    Check(from, from, () => from.Library.ValidateDelete(its, Synced(from.Owner)));
                    Check(from, to, () => needed += to.Library.ValidateCopyFrom(from.Library, its, to.Path, cancellationToken));
                }
            }
            to.Library.RequireCopySpace(needed, to.Path);
        }
        var done = new List<EditedEntry>();
        foreach (var (from, its) in groups)
        {
            if (from.Owner.Id == to.Owner.Id)
            {
                done.AddRange((await MoveWithinAsync(from, its, to, addresses?[from.Owner.Id].ToArray(), progress, cancellationToken))
                    .Select(one => new EditedEntry(AddressOf(from.Owner.Id, one.From) ?? NameOf(one.From), to.Known(one.To))));
                continue;
            }
            done.AddRange(await CopyAsync(from, its, to, cancellationToken));
            // Not given up once they're there, even if whoever asked has gone, or there would be two of everything.
            try { await DeleteAsync(from, its, CancellationToken.None); }
            catch (LibraryException error)
            {
                throw new LibraryException($"The copies are there, but the originals couldn’t be taken away. {error.Message}", error.Code);
            }
        }
        return done;
    }

    /// <summary>
    /// Whether moving these there takes them from one drive to the other, and so as long as copying them does. It's refused
    /// here for whatever it would be refused for at once.
    /// </summary>
    public bool Crosses(IReadOnlyList<string>? paths, string? destination)
    {
        var to = At(destination, ShareAccess.Edit);
        var groups = ByOwner(paths, "move").Where(group => group.From.Owner.Id == to.Owner.Id && to.Library.Crosses(group.Paths, to.Path)).ToArray();
        foreach (var (from, its) in groups) Check(from, to, () => from.Library.ValidateMove(its, to.Path, Synced(from.Owner)));
        return groups.Length > 0;
    }

    /// <summary>
    /// A move in one person's files. Links to what's moved, comments on it and whoever it's shared with go with it, each item
    /// as it moves, so that a move that fails partway still takes along what did go.
    /// </summary>
    private async Task<IReadOnlyList<EditedEntry>> MoveWithinAsync(
        FilePlace from, IReadOnlyList<string>? paths, FilePlace to, IReadOnlyList<string>? addresses,
        MoveProgress? progress, CancellationToken cancellationToken)
    {
        // Copied to the other drive before anything's held, since that can take hours and everything else goes on meanwhile.
        using var carried = await BusyAsync(from, () => from.Library.CarryAsync(paths, to.Path, Synced(from.Owner), progress, cancellationToken));
        using var turn = await followers.TurnAsync(from.Owner.Id, cancellationToken);
        var moved = new List<EditedEntry>();
        try
        {
            return await BusyAsync(from, () => from.Library.MoveAsync(paths, to.Path, Synced(from.Owner), carried, cancellationToken,
                moved.Add, from.IsOwn && to.IsOwn ? null : Reauthorize));
        }
        finally { followers.Follow(from.Owner.Id, moved); }

        IDisposable Reauthorize()
        {
            var placement = shares.PlacementTurn(from.Owner.Id);
            try
            {
                _sharers = null;
                var destination = At(to.Address, ShareAccess.Edit);
                if (destination.Owner.Id != to.Owner.Id || destination.Path != to.Path)
                    throw new LibraryException("The destination has moved. Choose where to move the files again.", "conflict");
                var sources = (addresses ?? []).Select(address => At(address, ShareAccess.Edit)).ToArray();
                foreach (var source in sources) MayTake(source, "move");
                if (sources.Any(source => source.Owner.Id != from.Owner.Id)
                    || !sources.Select(source => source.Path).SequenceEqual(paths ?? []))
                    throw new LibraryException("The source has moved. Choose the files to move again.", "conflict");
                return placement;
            }
            catch
            {
                placement.Dispose();
                throw;
            }
        }
    }

    /// <summary>Gives a file or a folder a new name where it is, whosever it is.</summary>
    public async Task<EditedEntry> RenameAsync(string? path, string? name, CancellationToken cancellationToken)
    {
        var place = At(path, ShareAccess.Edit);
        MayTake(place, "rename");
        using var turn = await followers.TurnAsync(place.Owner.Id, cancellationToken);
        var renamed = await BusyAsync(place, () => place.Library.RenameAsync(place.IsOwn ? path : place.Path, name, Synced(place.Owner), cancellationToken));
        followers.Follow(place.Owner.Id, [renamed]);
        return new EditedEntry(place.Known(renamed.From), place.Known(renamed.To));
    }

    /// <summary>Makes an empty folder in another, whosever that is.</summary>
    public async Task<string> CreateFolderAsync(string? parent, string? name, CancellationToken cancellationToken)
    {
        var place = At(parent, ShareAccess.Edit);
        return place.Known(await BusyAsync(place, () => place.Library.CreateFolderAsync(place.Path, name, cancellationToken)));
    }

    /// <summary>Deletes files and folders, each into the Trash of whoever's it is.</summary>
    /// <returns>How many.</returns>
    public async Task<int> DeleteAsync(IReadOnlyList<string>? paths, CancellationToken cancellationToken)
    {
        var count = 0;
        var groups = ByOwner(paths, "delete");
        if (groups.Count > 1)
            foreach (var (from, its) in groups)
                Check(from, from, () => from.Library.ValidateDelete(its, Synced(from.Owner)));
        foreach (var (from, its) in groups) count += await DeleteAsync(from, its, cancellationToken);
        return count;
    }

    /// <summary>
    /// Only what the library says went into the bin is let go of, as it goes: a delete that stops partway lets go of what did
    /// go, and one that never starts — the drive unplugged, say — leaves every link alone.
    /// </summary>
    private async Task<int> DeleteAsync(FilePlace from, IReadOnlyList<string>? paths, CancellationToken cancellationToken)
    {
        using var turn = await followers.TurnAsync(from.Owner.Id, cancellationToken);
        var deleted = new List<string>();
        try { return await BusyAsync(from, () => from.Library.DeleteAsync(paths, Synced(from.Owner), cancellationToken, deleted.Add)); }
        finally { followers.Forget(from.Owner.Id, deleted); }
    }

    /// <summary>
    /// Where files sent from a browser are to go, when that's in somebody else's folder: they're gathered in the person's own
    /// until then. Null for a folder of their own.
    /// </summary>
    private (string? Destination, UploadInto? Into) Sending(string? destination)
    {
        if (!IsShared(destination)) return (destination, null);
        var place = At(destination, ShareAccess.Edit);
        return (place.Address, new UploadInto(place.Library, place.Path));
    }

    /// <summary>Puts what was sent where it goes, and says where everything went as the person knows it.</summary>
    public async Task<FinishedUpload> FinishUploadAsync(string? id, string? destination, bool merge, CancellationToken cancellationToken)
    {
        var place = At(destination, ShareAccess.Edit);
        // A move or rename holds this turn until share paths have followed it. Revocations do not wait for this turn,
        // so they can still take effect while the upload is waiting to enter the library's edit queue.
        using var following = place.IsOwn ? null : await followers.TurnAsync(place.Owner.Id, cancellationToken);
        var into = place.IsOwn ? null : new UploadInto(place.Library, place.Path);
        var finished = await BusyAsync(place, () => Mine.Library.FinishUploadAsync(id, destination, merge, cancellationToken,
            into, into is null ? null : Reauthorize));
        usage.Invalidate(Mine.Root);
        usage.Invalidate(place.Workspace.Root);
        return finished with { Items = finished.Items.Select(one => new EditedEntry(one.From, place.Known(one.To))).ToArray() };

        IDisposable Reauthorize()
        {
            var turn = shares.PlacementTurn(place.Owner.Id);
            try
            {
                _sharers = null;
                var current = At(destination, ShareAccess.Edit);
                if (current.Owner.Id != place.Owner.Id || current.Path != place.Path)
                    throw new LibraryException("The destination has moved. Choose where to add the files again.", "conflict");
                return turn;
            }
            catch
            {
                turn.Dispose();
                throw;
            }
        }
    }

    public Task<BegunUpload> BeginUploadAsync(
        string? destination, long bytes, bool merge, IReadOnlyList<UploadFile>? files, CancellationToken cancellationToken)
    {
        var (known, into) = Sending(destination);
        return BusyAsync(At(destination), () => Mine.Library.BeginUploadAsync(known, bytes, merge, files, cancellationToken, into));
    }

    /// <summary>
    /// What a request names, gathered by whose each is, with where each is in theirs. All of it has to be something the person
    /// can have, or take away, before anything's done to any of it.
    /// </summary>
    /// <param name="taking">What's to be done that takes it from where it is, or null when it stays there.</param>
    private IReadOnlyList<(FilePlace From, IReadOnlyList<string>? Paths)> ByOwner(IReadOnlyList<string>? paths, string? taking = null)
    {
        // One's own goes as it was sent, for the library to say what's wrong with it when something is.
        if (paths?.Any(IsShared) != true) return [(At(""), paths)];
        var places = paths.Select(path => At(path, ShareAccess.Edit)).ToArray();
        if (taking is not null)
            foreach (var place in places) MayTake(place, taking);
        return places.GroupBy(place => place.Owner.Id)
            .Select(group => (group.First(), (IReadOnlyList<string>?)group.Select(place => place.Path).ToArray())).ToArray();
    }

    /// <summary>
    /// Whether something of somebody else's can be moved, renamed or deleted by the person: anything in a folder they may
    /// change, but not what's shared itself, nor what its owner's computers know by where it is.
    /// </summary>
    private void MayTake(FilePlace place, string taking)
    {
        if (place.IsOwn) return;
        var (name, owner) = (NameOf(place.Path), place.Owner.DisplayName);
        if (place.Stays) throw new LibraryException($"“{name}” is {owner}’s, so only they can {taking} it.", "forbidden");
        if (HasSynced(place.Owner, place.Path))
            throw new LibraryException($"“{name}”, or something in it, syncs with {owner}’s computers, so only they can {taking} it.", "conflict");
    }

    private bool HasSynced(UserAccount owner, string path) => Synced(owner).Any(folder =>
        folder.Equals(path, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase));

    private IReadOnlyCollection<string> Synced(UserAccount owner) => ownership.Folders(owner.Id).Select(folder => folder.Path).ToArray();

    /// <summary>
    /// Asks the library, whose word for a folder that files are still arriving in names it: in somebody else's files it can be
    /// one that isn't shared.
    /// </summary>
    private static async Task<T> BusyAsync<T>(FilePlace place, Func<Task<T>> ask)
    {
        try { return await ask(); }
        catch (LibraryException error) when (!place.IsOwn && error.Code == "busy")
        {
            throw HiddenBusy();
        }
    }

    private static void Check(FilePlace from, FilePlace to, Action check)
    {
        try { check(); }
        catch (LibraryException error) when ((!from.IsOwn || !to.IsOwn) && error.Code == "busy")
        {
            throw HiddenBusy();
        }
    }

    private static LibraryException HiddenBusy() =>
        new("Uncloud is still bringing files into one of these folders, so nothing there can be changed yet. "
            + "Try again once that’s finished.", "busy");

    private static bool Within(string path, string folder) => path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal);

    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static string FolderOf(string path) => path[..Math.Max(path.LastIndexOf('/'), 0)];

    private static LibraryException NotShared() => new("This isn’t shared with you any more.", "not_found");
}
