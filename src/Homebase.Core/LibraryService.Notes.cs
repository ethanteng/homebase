using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Notes;
using Homebase.Core.Pages;
using Homebase.Core.Providers;

namespace Homebase.Core;

/// <summary>A picture kept beside a note.</summary>
/// <param name="Path">Where it is in My files.</param>
/// <param name="Src">What the note calls it by: its address from the page.</param>
public sealed record NotePicture(string Path, string Src);

/// <summary>A file kept beside a note, attached to it.</summary>
/// <param name="Path">Where it is in My files.</param>
/// <param name="Src">What the note calls it by: its address from the page.</param>
public sealed record NoteFile(string Path, string Src, long Size);

/// <summary>A page that was made, or has a new name or place.</summary>
/// <param name="Moved">What went where, the page and any folder of its own, for shared links and comments to follow.</param>
/// <param name="Merged">As for <see cref="SavedPage"/>, of a page that had been made already.</param>
public sealed record PlacedPage(string Path, string Tag, IReadOnlyList<EditedEntry> Moved, bool Merged = false);

/// <summary>
/// What Notes and To-Dos do to files (docs/notes.md): making pages, changing one line of one, keeping pictures beside
/// them, and giving them new names and places along with those. Which pages are notes and what's in them is
/// <see cref="NotesService"/>'s; everything here takes its turn with every other edit of the account's folder.
/// </summary>
public sealed partial class LibraryService
{
    /// <summary>What a note is called until it says something.</summary>
    public const string Untitled = "Untitled note";

    /// <summary>
    /// The longest name made from a title, in UTF-8 bytes: as Evernote's notes have, with room left for a number, an
    /// ending and the name of the pictures' folder.
    /// </summary>
    private const int LongestTitleName = 180;

    private const string PicturesSuffix = " files";

    /// <summary>The largest picture a note takes.</summary>
    public const long LargestPicture = 50 * 1024 * 1024;

    /// <summary>The largest file that can be attached to a note: as Chat takes, since it comes the same way.</summary>
    public const long LargestAttached = 100 * 1024 * 1024;

    /// <summary>How many attached files are looked up for one page. One with more shows the rest without their sizes.</summary>
    private const int MostAttached = 500;

    /// <summary>How many pages' latest versions are remembered at once.</summary>
    private const int TrailsKept = 500;

    /// <summary>The time, replaceable so that an hour can pass in a test.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    // Read and written only with a turn at the edits.
    private readonly Dictionary<string, PageTrail> _trails = new(StringComparer.Ordinal);
    private long _trailUses;
    /// <summary>The note a sitting made, so that asking twice, having never heard the answer, makes one note.</summary>
    /// <param name="Tag">The version it was made as.</param>
    /// <param name="Number">The highest of the sitting's saves so far.</param>
    /// <param name="Done">Whether there's no asking for it again: the editor has saved it, so it knows, or it's been renamed.</param>
    private sealed record Made(string Path, string Tag, long Number, bool Done);

    private readonly Dictionary<string, Made> _madeBy = new(StringComparer.Ordinal);

    /// <summary>The copies kept lately beside pages that had changed, by the sitting that asked and what it said.</summary>
    private readonly Dictionary<(string Source, string? ShareId, string? Sitting, string? ContentTag), string> _copies = new();

    /// <summary>What the pictures and files added lately are called, by the note each is beside and the id it was sent with.</summary>
    private readonly Dictionary<(string Note, Guid Upload), string> _added = new();

    /// <summary>
    /// What a folder at the top of My files is really called, or null when there isn't one. On a drive that ignores
    /// capitals “notes” is the Notes folder, and everything in it is then listed as being in “notes”.
    /// </summary>
    public string? TopFolder(string name)
    {
        PathPolicy.Resolve(root, "");
        string? alike = null;
        foreach (var folder in new DirectoryInfo(root).EnumerateDirectories("*", Countable))
        {
            if (Unseen(folder)) continue;
            if (folder.Name == name) return name;
            if (folder.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) alike = folder.Name;
        }
        var asked = Path.Combine(root, name);
        return alike is not null && Directory.Exists(asked) && !IsLink(asked) ? alike : null;
    }

    /// <summary>
    /// Makes a page saying this in a folder at the top of My files or one directly in it, under the first free name for
    /// its title.
    /// </summary>
    /// <param name="area">The folder at the top, made if it isn't there.</param>
    /// <param name="folder">A folder that's there already, instead.</param>
    /// <param name="name">The page's exact name, without its ending, refused when it's taken. Null names it for its title.</param>
    public async Task<PlacedPage> CreatePageAsync(
        string area, string? folder, string? name, string? content, string? sitting, long number, CancellationToken cancellationToken)
    {
        content ??= "";
        if (Encoding.UTF8.GetByteCount(content) > PageSource.Largest)
            throw new LibraryException("This page is too long to save here.", "too_large");
        sitting = Sitting(sitting);
        var body = PageMarkup.Render(content);
        // A list is called what somebody typed, held to what any file can be called.
        var exact = name is null ? null : PageName(name);

        await _edits.WaitAsync(cancellationToken);
        string? temporary = null;
        string? made = null;
        try
        {
            string into;
            if (folder is null) (into, made) = EnsureTop(area);
            else into = Folder(folder);
            temporary = Temporary(into, "page");
            AwayFromImport([], into, "added");

            while (true)
            {
                var stem = exact ?? FreePageName(into, TitleName(NoteReading.TitleOf(body)), [PicturesSuffix], own: null);
                var file = stem + ".html";
                var to = Path.Combine(into, file);
                if (exact is not null && PageTaken(into, stem, [PicturesSuffix], own: null))
                    throw new LibraryException($"There’s already something called “{exact}” here. Choose another name.", "conflict");
                var now = Clock.GetUtcNow();
                var bytes = Openable(PageDocument.Write(body, "", file, now, created: now, named: exact is null ? file : null));
                NeedRoomFor(bytes.LongLength, "remove something from the page", into);
                PathPolicy.RejectLink(temporary);
                await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
                // Something may have arrived under that name since it was free; the page in hand says the name, so it's written again.
                try { File.Move(temporary, to, overwrite: false); }
                catch (IOException) when (Taken(to)) { continue; }
                made = null;
                var path = Relative(to);
                var tag = PageSource.Tag(bytes);
                _trails.Remove(path);
                Trail(path, "").Saved(tag, sitting, number, PageSource.Tag(Encoding.UTF8.GetBytes(content)), now, kept: false);
                if (sitting is not null)
                {
                    if (_madeBy.Count >= TrailsKept) _madeBy.Clear();
                    _madeBy[sitting] = new Made(path, tag, number, Done: false);
                }
                return new PlacedPage(path, tag, []);
            }
        }
        finally
        {
            try
            {
                if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
                // Made for a page that then couldn't be written. Not deleted if anything has arrived in it since.
                if (made is not null) RemoveIfEmpty(made);
            }
            finally { _edits.Release(); }
        }
    }

    /// <summary>
    /// The note a sitting has made already and is the last to have saved, with the version it was made as, or null. An editor
    /// asking again for a new note never heard that it has one, nor of anything done to it since. Refused when it's a try
    /// the editor gave up on, arriving after a later one: it would only make a second note.
    /// </summary>
    public async Task<(string Path, string Tag)?> MadeByAsync(string? sitting, long number, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(sitting)) return null;
        await _edits.WaitAsync(cancellationToken);
        try
        {
            if (!_madeBy.TryGetValue(sitting, out var made)) return null;
            if (number < made.Number || (made.Done && number == made.Number)) throw SavedAlready();
            return !made.Done && _trails.GetValueOrDefault(made.Path) is { } trail && trail.Ends(sitting)
                && File.Exists(PathPolicy.Resolve(root, made.Path))
                    ? (made.Path, made.Tag)
                    : null;
        }
        finally { _edits.Release(); }
    }

    /// <summary>
    /// Makes an empty folder in one at the top of My files, which is made too if it isn't there. As
    /// <see cref="CreateFolderAsync"/>, a name that's taken is refused, and so is the name of a note's pictures' folder.
    /// </summary>
    public async Task<string> CreateFolderInAsync(string area, string? name, CancellationToken cancellationToken)
    {
        var newName = NewName(name);
        await _edits.WaitAsync(cancellationToken);
        string? made = null;
        try
        {
            string into;
            (into, made) = EnsureTop(area);
            AwayFromImport([], into, "added");
            KeepForPictures(into, newName);
            var to = Path.Combine(into, newName);
            if (Taken(to))
                throw new LibraryException($"There’s already something called “{newName}” here. Choose another name.", "conflict");
            Directory.CreateDirectory(to);
            made = null;
            return Relative(to);
        }
        finally
        {
            try
            {
                if (made is not null) RemoveIfEmpty(made);
            }
            finally { _edits.Release(); }
        }
    }

    /// <summary>
    /// Changes one line of a page where it is, and nothing else in it. What to change is worked out from the page as it
    /// is at that moment; if a newer one arrives while it's written, it's worked out again from that.
    /// </summary>
    /// <param name="change">What to do, given the page's lines, or null when there's nothing to change.</param>
    /// <param name="keep">Whether something is lost by it, so that the page from before is kept as a save's is.</param>
    /// <returns>The page as it is now.</returns>
    internal Task<string> ChangeLineAsync(
        string path, Func<IReadOnlyList<TaskLine>, LineChange?> change, bool keep, CancellationToken cancellationToken) =>
        ChangeLinesAsync(path, lines => change(lines) is { } one ? [one] : [], keep, cancellationToken);

    /// <summary>As <see cref="ChangeLineAsync"/>, with several lines changed at once, in the order they're given.</summary>
    internal Task<string> ChangeLinesAsync(
        string path, Func<IReadOnlyList<TaskLine>, IReadOnlyList<LineChange>> change, bool keep, CancellationToken cancellationToken) =>
        ChangePartAsync(path, before =>
        {
            // Only Uncloud's own pages write a line in the one way this reads it.
            if (before.Kind != PageKind.Uncloud)
                throw new LibraryException("Uncloud can only change to-dos in pages saved here.", "forbidden");
            var made = change(TaskLines.Read(before.Html));
            return (made.Aggregate(before.Html, (page, one) => TaskLines.Apply(page, one, loosely: false)), made);
        }, keep, asItWas: false, cancellationToken);

    /// <summary>
    /// Says something of a page in its head (<see cref="PageDocument.Labelled"/>), or stops saying it. Nothing in the page
    /// is different for it, so it has the date it had, and an editor it's open in goes on saving as though nothing happened.
    /// </summary>
    internal Task LabelPageAsync(string path, string label, string? said, CancellationToken cancellationToken) =>
        ChangePartAsync(path, before => before.Editable
            ? (PageDocument.Labelled(before.Html, label, said), [])
            : throw new LibraryException("Uncloud can only do that with notes imported from Evernote or Notion, or saved here.", "forbidden"),
            keep: false, asItWas: true, cancellationToken);

    /// <param name="change">
    /// What the page is to be, and what was done to its lines for that, to be done again to what an editor with an earlier
    /// version of it sends.
    /// </param>
    /// <param name="asItWas">Whether the file keeps its date, which some notes go by.</param>
    private async Task<string> ChangePartAsync(
        string path, Func<PageRead, (string Page, IReadOnlyList<LineChange> Made)> change, bool keep, bool asItWas, CancellationToken cancellationToken)
    {
        await _edits.WaitAsync(cancellationToken);
        string? temporary = null;
        try
        {
            var fullPath = PathPolicy.Resolve(root, path);
            temporary = Temporary(fullPath, "page");
            for (var attempt = 1; ; attempt++)
            {
                if (!File.Exists(fullPath)) throw new LibraryException("This page is no longer here.", "not_found");
                var item = new Item(Relative(fullPath), fullPath, IsDirectory: false);
                AwayFromImport([item], null, "changed");
                var before = PageSource.Read(await ReadPage(fullPath, cancellationToken));
                var (page, made) = change(before);
                if (page == before.Html) return page;

                var bytes = new UTF8Encoding(false).GetBytes(page);
                if (bytes.LongLength > PageSource.Largest)
                    throw new LibraryException("This page is too long to save here.", "too_large");
                string? bin = null;
                if (keep)
                {
                    bin = BinFolder(DriveOf(fullPath));
                    Purge(bin);
                    if (BinnedLately(bin, item.Relative)) bin = null;
                }
                NeedRoomFor(bytes.LongLength + (bin is null ? 0 : new FileInfo(fullPath).Length), "delete something you don’t need", fullPath);
                var trail = Trail(item.Relative, before.Tag);
                if (await ReplaceAsync(temporary, fullPath, bytes, before.Tag, () =>
                    {
                        if (bin is not null) CopyToBin(bin, item);
                        if (asItWas) File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(fullPath));
                    }, cancellationToken))
                {
                    trail.Changed(PageSource.Tag(bytes), made);
                    return page;
                }
                if (attempt == 3)
                    throw new LibraryException("This page is being changed somewhere else. Try again in a moment.", "busy");
            }
        }
        finally
        {
            try
            {
                if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
            }
            finally { _edits.Release(); }
        }
    }

    /// <summary>
    /// Names a note's file for its title, if Uncloud chose the name it has. One somebody renamed keeps the name they
    /// gave it, as does one that came with a name of its own.
    /// </summary>
    /// <param name="takes">
    /// Whether a folder beside it goes along, when it's not its owner naming it: one that's the note's only by a link they can
    /// have typed isn't theirs to move. Null for every one that's the note's.
    /// </param>
    public Task<PlacedPage> NamePageAsync(
        string path, IReadOnlyCollection<string> synced, CancellationToken cancellationToken, Func<string, bool>? takes = null) =>
        RelocateAsync(path, synced, "renamed", (folder, name, html) =>
        {
            if (!NamedByUncloud(html, name)) return null;
            var stem = Path.GetFileNameWithoutExtension(name);
            var wanted = TitleName(NoteReading.Of(html).Title);
            // “Lisbon 2” is what a second “Lisbon” is called, so it's named for its title already.
            if (stem == wanted || (stem.StartsWith(wanted + " ", StringComparison.Ordinal) && Number().IsMatch(stem[(wanted.Length + 1)..])))
                return null;
            return (folder, wanted, false);
        }, cancellationToken, takes);

    /// <summary>Gives a page exactly this name, without its ending, and takes its pictures' folder along. Refused when it's taken.</summary>
    public Task<PlacedPage> RenamePageAsync(
        string path, string? name, IReadOnlyCollection<string> synced, CancellationToken cancellationToken)
    {
        var exact = PageName(name);
        return RelocateAsync(path, synced, "renamed",
            (folder, old, _) => Path.GetFileNameWithoutExtension(old) == exact ? null : (folder, exact, true), cancellationToken);
    }

    /// <summary>
    /// Gives a notebook's folder exactly this name, with everything in it, and says what was moved. A page from Notion keeps
    /// what's under it in a folder of its own name, which is a notebook too: the page is renamed along with that, or
    /// everything it shows from there and links to would be gone from it. Refused when the name's taken.
    /// </summary>
    public async Task<IReadOnlyList<EditedEntry>> RenameNotebookAsync(
        string path, string? name, IReadOnlyCollection<string> synced, CancellationToken cancellationToken)
    {
        foreach (var page in new[] { path + ".html", path + ".htm" })
            if (await KeepsFolderAsync(page, cancellationToken))
                return (await RenamePageAsync(page, name, synced, cancellationToken)).Moved;
        return [await RenameAsync(path, name, synced, cancellationToken, notebook: true)];
    }

    /// <summary>Whether a folder is what a page beside it keeps under it, as a page from Notion does.</summary>
    internal async Task<bool> IsKeptByPageAsync(string folder, CancellationToken cancellationToken) =>
        await KeepsFolderAsync(folder + ".html", cancellationToken) || await KeepsFolderAsync(folder + ".htm", cancellationToken);

    /// <summary>Whether there's a page here that the folder of its own name belongs to.</summary>
    private async Task<bool> KeepsFolderAsync(string page, CancellationToken cancellationToken)
    {
        var fullPath = PathPolicy.Resolve(root, page);
        try
        {
            if (File.GetAttributes(fullPath).HasFlag(FileAttributes.Directory)) return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        // If a possible parent can't be read, leave both paths alone instead of breaking its links.
        return Beside(fullPath, PageSource.Read(await ReadPage(fullPath, cancellationToken)).Html).Contains("");
    }

    /// <summary>
    /// What's remembered of the pages in a folder goes with it under its new name, so that an editor that never heard its
    /// last save was made, or its new note, is still known when it asks again.
    /// </summary>
    private void FollowPages(EditedEntry folder)
    {
        string? Now(string path) => PageSource.Inside(path, folder.From) ? folder.To + path[folder.From.Length..] : null;
        foreach (var path in _trails.Keys.ToArray())
            if (Now(path) is { } now && _trails.Remove(path, out var trail)) _trails[now] = trail;
        foreach (var (sitting, made) in _madeBy.ToArray())
            if (Now(made.Path) is { } now) _madeBy[sitting] = made with { Path = now };
    }

    /// <summary>Moves a note into another folder along with what it keeps beside it, under its own name or the next free one.</summary>
    /// <param name="area">The folder at the top of My files to move it to, made if it isn't there.</param>
    /// <param name="folder">A folder that's there already, instead.</param>
    public async Task<PlacedPage> MovePageAsync(
        string path, string area, string? folder, IReadOnlyCollection<string> synced, CancellationToken cancellationToken)
    {
        string? made = null;
        try
        {
            return await RelocateAsync(path, synced, "moved", (from, name, _) =>
            {
                string into;
                if (folder is null) (into, made) = EnsureTop(area);
                else into = Folder(folder);
                return into == from ? null : (into, Path.GetFileNameWithoutExtension(name), false);
            }, cancellationToken);
        }
        catch
        {
            if (made is not null) RemoveIfEmpty(made);
            throw;
        }
    }

    /// <summary>
    /// Puts a page under another name, in another folder, or both, with the folders it keeps beside it, as one thing:
    /// what it calls its pictures by is changed to match, and if any part of it fails, what was done is undone.
    /// </summary>
    /// <param name="choose">
    /// Where it goes, by its folder, its name and what it says: a folder, a name without its ending, and whether that
    /// name is the whole point, so that one taken is refused rather than numbered. Null leaves it.
    /// </param>
    private async Task<PlacedPage> RelocateAsync(
        string path, IReadOnlyCollection<string> synced, string verb,
        Func<string, string, string, (string Folder, string Stem, bool Exactly)?> choose, CancellationToken cancellationToken,
        Func<string, bool>? takes = null)
    {
        await _edits.WaitAsync(cancellationToken);
        string? temporary = null;
        try
        {
            var fullPath = PathPolicy.Resolve(root, path);
            temporary = Temporary(fullPath, "page");
            if (!File.Exists(fullPath)) throw new LibraryException("This page is no longer here.", "not_found");
            var item = new Item(Relative(fullPath), fullPath, IsDirectory: false);
            AwayFromImport([item], null, verb);
            var before = PageSource.Read(await ReadPage(fullPath, cancellationToken));
            var from = Path.GetDirectoryName(fullPath)!;
            if (choose(from, item.Name, before.Html) is not { } chosen) return new PlacedPage(item.Relative, before.Tag, []);
            var (into, wanted, exactly) = chosen;
            AwayFromImport([], into, verb);
            // It and the folders beside it go together, by being renamed, which nothing is from one drive to another.
            if (!DriveFolders.Together(fullPath, into))
                throw new LibraryException($"“{item.Name}” is on another drive. Move it in Files instead.", "conflict");

            var oldStem = Path.GetFileNameWithoutExtension(item.Name);
            var ending = Path.GetExtension(item.Name);
            var beside = Beside(fullPath, before.Html).Where(suffix => takes?.Invoke(Join(from, oldStem + suffix)) != false).ToArray();
            foreach (var suffix in beside) KeepSynced(new Item(Join(from, oldStem + suffix), Path.Combine(from, oldStem + suffix), true), synced, verb);
            // Its pictures' folder has to be free where it's going even if it has none yet.
            var suffixes = beside.Append(PicturesSuffix).Distinct().ToArray();
            var own = into == from ? oldStem : null;
            if (exactly && PageTaken(into, wanted, suffixes, own, ending))
                throw new LibraryException($"There’s already something called “{wanted}” here. Choose another name.", "conflict");
            var stem = exactly ? wanted : FreePageName(into, wanted, suffixes, own, ending);

            var page = before.Html;
            if (stem != oldStem)
            {
                foreach (var suffix in beside) page = Repoint(page, oldStem + suffix, stem + suffix);
                // Still Uncloud's name for it, if it was.
                if (NamedByUncloud(page, item.Name)) page = PageDocument.Renamed(page, stem + ending);
            }
            // As it is to the byte, if nothing in it has to change.
            var bytes = page == before.Html ? await ReadPage(fullPath, cancellationToken) : Openable(page);
            NeedRoomFor(bytes.LongLength, "delete something you don’t need", fullPath);
            PathPolicy.RejectLink(temporary);
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(fullPath));
            // Being somewhere else isn't being changed, and some notes go by their file's date.
            File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(fullPath));

            PathPolicy.RejectLink(fullPath);
            if (!File.Exists(fullPath) || PageSource.Tag(await ReadPage(fullPath, cancellationToken)) != before.Tag)
                throw new LibraryException("This page is being changed somewhere else. Try again in a moment.", "busy");

            var to = Path.Combine(into, stem + ending);
            var undo = new Stack<Action>();
            var moved = new List<EditedEntry>();
            // Not given up partway, even if whoever asked has gone: these are renames, and stopping between two would
            // leave a note without its pictures.
            try
            {
                foreach (var suffix in beside)
                {
                    var (oldFolder, newFolder) = (Path.Combine(from, oldStem + suffix), Path.Combine(into, stem + suffix));
                    Directory.Move(oldFolder, newFolder);
                    undo.Push(() => Directory.Move(newFolder, oldFolder));
                    moved.Add(new EditedEntry(Relative(oldFolder), Relative(newFolder)));
                }
                moved.Insert(0, new EditedEntry(item.Relative, Relative(to)));
                // Free when it was chosen, so what's there is the page itself under a name that differs in capitals.
                if (Taken(to) && into == from && stem.Equals(oldStem, StringComparison.OrdinalIgnoreCase))
                {
                    File.Move(fullPath, to, overwrite: false);
                    undo.Push(() => File.Move(to, fullPath, overwrite: false));
                    File.Move(temporary, to, overwrite: true);
                }
                else
                {
                    // Put in its new place before it's taken out of its old one, rather than renamed: a page that can't
                    // be renamed is copied instead, and then it's there twice when that fails too.
                    File.Move(temporary, to, overwrite: false);
                    undo.Push(() => File.Delete(to));
                    File.Delete(fullPath);
                }
            }
            catch
            {
                while (undo.TryPop(out var back))
                    try { back(); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        // The rest is still put back: the drive may only have refused this one.
                    }
                throw;
            }
            var tag = PageSource.Tag(bytes);
            if (_trails.Remove(item.Relative, out var trail))
            {
                trail.Renamed(tag);
                _trails[Relative(to)] = trail;
                // What's been done to it since it was made is forgotten with its old name, so it can't be told any more what an
                // editor that never heard of it would undo. That editor gets a note of its own.
                foreach (var sitting in _madeBy.Where(made => made.Value.Path == item.Relative).Select(made => made.Key).ToArray())
                    _madeBy[sitting] = _madeBy[sitting] with { Done = true };
            }
            foreach (var folder in moved.Skip(1)) FollowPages(folder);
            return new PlacedPage(Relative(to), tag, moved);
        }
        finally
        {
            try
            {
                if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
            }
            finally { _edits.Release(); }
        }
    }

    /// <summary>Trashes a page and its companion folders together, leaving folders that hold other notes in place.</summary>
    internal async Task DeletePageAsync(
        string path, IReadOnlyCollection<string> synced, Action<string> deleted, CancellationToken cancellationToken,
        ICollection<string>? kept = null, Action<IReadOnlyList<string>>? validate = null)
    {
        await _edits.WaitAsync(cancellationToken);
        try
        {
            var fullPath = PathPolicy.Resolve(root, path);
            if (!File.Exists(fullPath)) throw new LibraryException("This page is no longer here.", "not_found");
            var folder = Path.GetDirectoryName(fullPath)!;
            var stem = Path.GetFileNameWithoutExtension(fullPath);
            var paths = new List<string> { Relative(fullPath) };
            string html;
            // A page that can't be read here can still be deleted.
            try { html = PageSource.Read(await ReadPage(fullPath, cancellationToken)).Html; }
            catch (LibraryException) { html = ""; }
            foreach (var suffix in Beside(fullPath, html))
                if (suffix == PicturesSuffix || !HoldsPages(Path.Combine(folder, stem + suffix)))
                    paths.Add(Join(folder, stem + suffix));
            validate?.Invoke(paths);
            DeleteLocked(paths, synced, cancellationToken, deleted, kept);
        }
        finally { _edits.Release(); }
    }

    /// <summary>Keeps a picture beside a note once it's known to be one, and says what the note is to call it by.</summary>
    /// <param name="uploadId">As for <see cref="KeepBesideAsync"/>.</param>
    public async Task<NotePicture> AddPictureAsync(
        string path, string? name, Stream content, long? length, CancellationToken cancellationToken, Guid? uploadId = null,
        Func<Task<(FileStream Stream, string Name)>>? openSource = null)
    {
        var kept = await KeepBesideAsync(path, name, content, length, LargestPicture, "A picture in a note", called => async arrived =>
            NotePictures.Ending(await NotePictures.StartAsync(arrived, cancellationToken)) is { } ending
                ? NotePictures.Name(called, ending, LongestTitleName)
                : throw new LibraryException("Uncloud can’t show this picture. It shows JPEG, PNG, GIF, WebP, AVIF and HEIC.", "unreadable"),
            uploadId, cancellationToken, openSource);
        return new NotePicture(kept.Path, kept.Src);
    }

    /// <summary>Keeps a file of any kind but a web page beside a note, and says what the note is to call it by.</summary>
    /// <param name="uploadId">As for <see cref="KeepBesideAsync"/>.</param>
    public Task<NoteFile> AttachFileAsync(
        string path, string? name, Stream content, long? length, CancellationToken cancellationToken, Guid? uploadId = null,
        Func<Task<(FileStream Stream, string Name)>>? openSource = null) =>
        KeepBesideAsync(path, name, content, length, LargestAttached, "A file in a note", called =>
        {
            // Refused before it's sent, when it's to be.
            var safe = NoteFiles.Name(called, LongestTitleName);
            return _ => Task.FromResult(safe);
        }, uploadId, cancellationToken, openSource);

    /// <summary>
    /// The files a page has attached that are there to be opened, with how large each is: those it links to in the folder
    /// that's its own, by the address it has for each.
    /// </summary>
    public IReadOnlyList<AttachedFile> AttachedTo(string path, string html) => AttachedTo(path, html, out _);

    public IReadOnlyList<AttachedFile> AttachedTo(string path, string html, out string? attachmentFolder)
    {
        var folder = Path.GetFileNameWithoutExtension(path) + PicturesSuffix;
        attachmentFolder = null;
        // Most pages have none, and needn't be read for it.
        if (!html.Contains("href", StringComparison.OrdinalIgnoreCase)) return [];
        var hrefs = Into(html, folder).Where(address => address.Name == "href").Select(address => address.Value).Distinct().Take(MostAttached).ToArray();
        if (hrefs.Length == 0) return [];
        attachmentFolder = folder;
        try
        {
            var page = PathPolicy.Resolve(root, path);
            var beside = Path.Combine(Path.GetDirectoryName(page)!, folder);
            // A notebook somebody called that isn't the page's, and what's in it isn't for whoever only has the page.
            if (!Directory.Exists(beside) || IsLink(beside) || !CanKeepPicturesIn(page, html, beside)) return [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException) { return []; }
        var found = new List<AttachedFile>();
        foreach (var href in hrefs)
            try
            {
                if (PageSource.Resolve(path, href) is not { } file || !PageSource.Inside(file, PageSource.Companions(path)[1])) continue;
                var there = new FileInfo(PathPolicy.Resolve(root, file));
                if (there.Exists && there.LinkTarget is null) found.Add(new AttachedFile(href, there.Length));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException)
            {
                // Not known to be there: the page still says what it's called.
            }
        return found;
    }

    /// <summary>
    /// Keeps something beside a note, in the folder a note's pictures and files are in, and says what the note is to call
    /// it by. It arrives the way an upload does, out of sight and held to the drive's room as it comes, and is put beside
    /// the note only once it's whole.
    /// </summary>
    /// <param name="what">What's said to be too large, if it is.</param>
    /// <param name="name">What to call it, given where it has arrived, or a refusal of what it turns out to be.</param>
    /// <param name="openSource">For a copy, opens the original only if this upload hasn't already arrived.</param>
    /// <param name="uploadId">
    /// Which one this is, the same each time it's sent. One sent again by an editor that never heard it had arrived is the
    /// one that's there, rather than another.
    /// </param>
    private async Task<NoteFile> KeepBesideAsync(
        string path, string? called, Stream content, long? length, long largest, string what,
        Func<string?, Func<string, Task<string>>> name, Guid? uploadId, CancellationToken cancellationToken,
        Func<Task<(FileStream Stream, string Name)>>? openSource)
    {
        var chooseName = openSource is null ? name(called) : null;
        if (openSource is null && length > largest) throw TooLarge();
        var page = PathPolicy.Resolve(root, path);
        if (!File.Exists(page) || !PageSource.IsPage(page)) throw new LibraryException("This note is no longer here.", "not_found");
        var parent = Path.GetDirectoryName(page)!;
        var folder = Path.Combine(parent, Path.GetFileNameWithoutExtension(page) + PicturesSuffix);
        if (Encoding.UTF8.GetByteCount(Path.GetFileName(folder)) > MaxNameBytes)
            throw new LibraryException("This note’s name is too long to keep anything beside it. Rename it, then try again.", "conflict");

        if (uploadId is not null)
        {
            await _edits.WaitAsync(cancellationToken);
            try
            {
                PathPolicy.Resolve(root, path);
                PathPolicy.RejectLink(folder);
                if (Existing() is { } kept)
                {
                    await CheckDestination();
                    return Result(kept);
                }
            }
            finally { _edits.Release(); }
        }

        var source = openSource is null ? default : await openSource();
        await using var copied = source.Stream;
        if (copied is not null)
        {
            content = copied;
            length = copied.Length;
            chooseName = name(source.Name);
        }
        if (length > largest) throw TooLarge();
        var upload = await BeginUploadAsync(Relative(parent), length ?? 0, cancellationToken);
        try
        {
            const string arriving = "file";
            await ReceiveAsync(upload, arriving, new UpTo(content, largest, TooLarge), length, null, cancellationToken);
            var arrived = FileIn(Upload(upload), arriving);
            var filename = await chooseName!(arrived);

            await _edits.WaitAsync(cancellationToken);
            string? made = null;
            try
            {
                // The note may have been deleted or renamed, or an earlier attempt may have finished.
                await CheckDestination();
                if (Existing() is { } kept) return Result(kept);
                if (!Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                    made = folder;
                }
                var placed = Place(arrived, folder, filename, isDirectory: false, copy: false);
                made = null;
                if (uploadId is { } id)
                {
                    if (_added.Count >= TrailsKept) _added.Clear();
                    _added[(Relative(page), id)] = placed;
                }
                return Result(placed);
            }
            finally
            {
                try
                {
                    if (made is not null) RemoveIfEmpty(made);
                }
                finally { _edits.Release(); }
            }
        }
        finally
        {
            // Whatever happened, what it was gathered in goes.
            try { await CancelUploadAsync(upload, CancellationToken.None); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException)
            {
                // Cleared away with other abandoned uploads.
            }
        }

        async Task CheckDestination()
        {
            PathPolicy.Resolve(root, path);
            if (!File.Exists(page)) throw new LibraryException("This note is no longer here.", "not_found");
            AwayFromImport([], parent, "added");
            var read = PageSource.Read(await ReadPage(page, cancellationToken));
            if (!read.Editable)
                throw new LibraryException(
                    "Uncloud can only edit pages imported from Evernote or Notion, or saved here.", "forbidden");
            PathPolicy.RejectLink(folder);
            if (File.Exists(folder))
                throw new LibraryException(
                    $"There’s a file called “{Path.GetFileName(folder)}” where this note’s pictures and files go. Move or rename it, then try again.",
                    "conflict");
            if (Directory.Exists(folder) && !CanKeepPicturesIn(page, read.Html, folder))
                throw new LibraryException(
                    $"“{Path.GetFileName(folder)}” contains other notes. Move or rename it before adding anything to this note.",
                    "conflict");
        }

        string? Existing()
        {
            if (uploadId is not { } id || !_added.TryGetValue((Relative(page), id), out var placed)) return null;
            var target = Path.Combine(folder, placed);
            PathPolicy.RejectLink(target);
            return File.Exists(target) ? placed : null;
        }

        NoteFile Result(string placed) => new(Join(folder, placed),
            $"{Uri.EscapeDataString(Path.GetFileName(folder))}/{Uri.EscapeDataString(placed)}", new FileInfo(Path.Combine(folder, placed)).Length);

        LibraryException TooLarge() => new($"{what} can be up to {Storage.Describe(largest)}.", "too_large");
    }

    /// <summary>The versions Uncloud has written lately of the page at this path, which is this version now.</summary>
    private PageTrail Trail(string path, string tag)
    {
        if (!_trails.TryGetValue(path, out var trail) || trail.Tag != tag)
        {
            if (trail is null && _trails.Count >= TrailsKept) _trails.Remove(_trails.MinBy(entry => entry.Value.Used).Key);
            _trails[path] = trail = new PageTrail(tag);
        }
        trail.Used = ++_trailUses;
        return trail;
    }

    private static LibraryException SavedAlready() => new("More of this note has been saved already.", "conflict");

    /// <summary>What a request calls itself by, or null when it doesn't.</summary>
    internal static string? Sitting(string? id) =>
        string.IsNullOrEmpty(id) ? null
        : id.Length <= 64 ? id
        : throw new LibraryException("Open the page again, then make your change.");

    /// <summary>A folder at the top of My files, made if it isn't there, and where it is if it was made.</summary>
    private (string Folder, string? Made) EnsureTop(string name)
    {
        if (TopFolder(name) is { } there) return (PathPolicy.Resolve(root, there), null);
        var fullPath = PathPolicy.Resolve(root, name);
        if (Taken(fullPath))
            throw new LibraryException($"There’s a file called “{name}” where that folder goes. Move or rename it, then try again.", "conflict");
        Directory.CreateDirectory(fullPath);
        return (fullPath, fullPath);
    }

    private static void RemoveIfEmpty(string folder)
    {
        try { Directory.Delete(folder, recursive: false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Something has arrived in it, so it isn't only what was made here.
        }
    }

    /// <summary>A title as a file can be called on any computer it syncs to.</summary>
    private static string TitleName(string? title)
    {
        var name = EvernoteSource.Clean(title ?? "", LongestTitleName);
        return name.Length == 0 ? Untitled : name;
    }

    /// <summary>
    /// Whether a page's file still has the name Uncloud gave it, which the page says. Compared as the same characters
    /// however they were composed: some drives hand back an accent apart from its letter.
    /// </summary>
    private static bool NamedByUncloud(string html, string name) =>
        PageDocument.Said(PageSource.Head(html), "filename") is { } named
        && named.Normalize(NormalizationForm.FormC) == name.Normalize(NormalizationForm.FormC);

    /// <summary>A name somebody typed for a page, without its ending.</summary>
    private static string PageName(string? name)
    {
        var typed = NewName(name);
        return Encoding.UTF8.GetByteCount(typed) <= LongestTitleName ? typed : throw new LibraryException("That name is too long.");
    }

    /// <summary>
    /// The first of “name”, “name 2”… that no page has in this folder, and whose folders beside it would be nobody else's.
    /// </summary>
    /// <param name="own">The name of the page being named, when it's in this folder already: what it has isn't taken from it.</param>
    private static string FreePageName(
        string folder, string stem, IReadOnlyCollection<string> suffixes, string? own, string ending = ".html")
    {
        for (var attempt = 1; ; attempt++)
        {
            // Cut short where a number would make it, or its pictures' folder, longer than a drive allows.
            var candidate = attempt == 1 ? stem : Fit(stem, $" {attempt}", PicturesSuffix)[..^PicturesSuffix.Length];
            if (!PageTaken(folder, candidate, suffixes, own, ending)) return candidate;
        }
    }

    /// <summary>
    /// Whether a page can't be called this here, for there being one already or a folder where one of its own would go.
    /// A name that differs from another only in capitals, or in how its accents are composed, is taken too, even on a drive
    /// that tells them apart: the folder may sync to a computer that doesn't.
    /// </summary>
    private static bool PageTaken(
        string folder, string stem, IReadOnlyCollection<string> suffixes, string? own, string ending = ".html")
    {
        static string Plainly(string name) => name.Normalize(NormalizationForm.FormC);
        var wanted = suffixes.Select(suffix => Plainly(stem + suffix)).Append(Plainly(stem + ending)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var its = own is null ? [] : suffixes.Select(suffix => own + suffix).Append(own + ending).ToHashSet(StringComparer.Ordinal);
        var found = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Countable).Select(entry => entry.Name)
            .Where(name => wanted.Contains(Plainly(name))).ToArray();
        return found.Any(name => !its.Contains(name))
            // Whatever the listing says, a name the drive won't give isn't free.
            || (found.Length == 0 && suffixes.Select(suffix => stem + suffix).Append(stem + ending).Any(name => Taken(Path.Combine(folder, name))));
    }

    /// <summary>Refuses a notebook a name that a folder for a note's pictures would have.</summary>
    private static void KeepForPictures(string folder, string name)
    {
        if (PicturesOf(folder, name) is { } note)
            throw new LibraryException($"“{name}” is where the pictures and files in the note “{note}” are kept. Choose another name.", "conflict");
    }

    /// <summary>The note whose pictures a folder of this name here would be taken for, or null.</summary>
    private static string? PicturesOf(string folder, string name)
    {
        if (!name.EndsWith(PicturesSuffix, StringComparison.OrdinalIgnoreCase)) return null;
        var stem = name[..^PicturesSuffix.Length];
        return stem.Length > 0 && (File.Exists(Path.Combine(folder, stem + ".html")) || File.Exists(Path.Combine(folder, stem + ".htm")))
            ? stem
            : null;
    }

    /// <summary>The folders beside a page that are its own, by how that's known (<see cref="FoldersOfAsync"/>).</summary>
    /// <param name="Kept">Those that are whatever the page says: Uncloud's for its pictures and files, with no web pages in it.</param>
    /// <param name="Linked">Those that are only because the page shows or links to something in them.</param>
    /// <param name="Untouched">
    /// Whether the page is as it was brought in, never saved from the editor, so that its links are nobody's here. The
    /// editor says in the head of every page it saves that it's Uncloud's, which nothing typed in one can change.
    /// </param>
    internal sealed record PageFolders(IReadOnlyList<string> Kept, IReadOnlyList<string> Linked, bool Untouched);

    /// <summary>
    /// The folders beside a page that are its own, for saying what somebody it's shared with has along with it. The page
    /// isn't read unless there's a folder that only its links could make its own.
    /// </summary>
    internal async Task<PageFolders> FoldersOfAsync(string path, CancellationToken cancellationToken)
    {
        if (!PageSource.IsPage(path)) return new([], [], false);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var page = PathPolicy.Resolve(root, path);
            if (!File.Exists(page)) return new([], [], false);
            var own = Path.Combine(Path.GetDirectoryName(page)!, Path.GetFileNameWithoutExtension(page));
            var pictures = own + PicturesSuffix;
            var there = Directory.Exists(pictures) && !IsLink(pictures);
            var kept = there && !HoldsPages(pictures) ? new[] { Relative(pictures) } : [];
            if (!Directory.Exists(own) && (!there || kept.Length > 0)) return new(kept, [], false);
            PageRead read;
            try { read = PageSource.Read(await ReadPage(page, cancellationToken)); }
            // One that can't be opened here shows nobody anything.
            catch (LibraryException error) when (error.Code is "too_large" or "unreadable") { return new(kept, [], false); }
            return new(kept, Beside(page, read.Html).Select(suffix => Relative(own + suffix)).Except(kept).ToArray(), read.Kind != PageKind.Uncloud);
        }
        finally { _gate.Release(); }
    }

    /// <summary>The actual companion folders of a page, to record when its owner shares it.</summary>
    internal async Task<IReadOnlyList<string>> CompanionFoldersAsync(string path, CancellationToken cancellationToken)
    {
        if (!PageSource.IsPage(path)) return [];
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var page = PathPolicy.Resolve(root, path);
            if (!File.Exists(page)) return [];
            var html = PageSource.Read(await ReadPage(page, cancellationToken)).Html;
            var stem = Path.GetFileNameWithoutExtension(page);
            var folder = Path.GetDirectoryName(page)!;
            return Beside(page, html).Select(suffix => Relative(Path.Combine(folder, stem + suffix))).ToArray();
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// The folders beside a page that are its own, by what their names add to its: “ files”, where Uncloud keeps a note's
    /// pictures and what was attached to it, unless it's a notebook somebody called that (<see cref="CanKeepPicturesIn"/>);
    /// and for a page from Notion the one of its own name, if it shows or links to something in it. That could also be a
    /// notebook beside a note of the same name at the top of Notes: there, only one with no pages in it is the note's.
    /// </summary>
    private IEnumerable<string> Beside(string page, string html)
    {
        var folder = Path.GetDirectoryName(page)!;
        var stem = Path.GetFileNameWithoutExtension(page);
        var pictures = Path.Combine(folder, stem + PicturesSuffix);
        if (Directory.Exists(pictures) && !IsLink(pictures) && CanKeepPicturesIn(page, html, pictures))
            yield return PicturesSuffix;
        var own = Path.Combine(folder, stem);
        if (Directory.Exists(own) && !IsLink(own) && RefersInto(html, stem)
            && (Path.GetDirectoryName(folder) != root || !Relative(folder).Equals(NotesService.NotesFolder, StringComparison.OrdinalIgnoreCase)
                || !HoldsPages(own)))
            yield return "";
    }

    /// <summary>
    /// Whether the “ files” folder beside a page is the page's, and not a notebook somebody called that. One with no web
    /// pages in it is. One with some can be too, since anything at all may have been attached to a note in Evernote, and it
    /// stays the note's wherever the note is moved to and once it's been changed here; but only if the page links into it,
    /// nothing in it is a note, and the page wasn't made here, where no web page is ever put beside one (<see cref="NoteFiles"/>).
    /// </summary>
    /// <remarks>
    /// Where Evernote's notes land, a page's link alone is enough: the index leaves those folders out without looking in
    /// them (<see cref="NotesIndex"/>).
    /// </remarks>
    private bool CanKeepPicturesIn(string page, string html, string folder) =>
        !HoldsPages(folder)
        || (RefersInto(html, Path.GetFileName(folder))
            && ((TopFolder(EvernoteSource.FolderName) is { } evernote
                    && Relative(page).StartsWith(evernote + "/", StringComparison.Ordinal))
                || (PageDocument.Said(PageSource.Head(html), "filename") is null && !HoldsNotes(folder))));

    /// <summary>
    /// Whether the web pages beside a page, in the folder that would be its, are attached to it rather than notes
    /// themselves. The same answer moving and deleting the page goes by.
    /// </summary>
    /// <param name="path">A page the index has, in My files.</param>
    internal async Task<bool> HasPagesAttachedAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var page = PathPolicy.Resolve(root, path);
            var folder = Path.Combine(Path.GetDirectoryName(page)!, Path.GetFileNameWithoutExtension(page) + PicturesSuffix);
            return Directory.Exists(folder) && !IsLink(folder) && HoldsPages(folder)
                && CanKeepPicturesIn(page, PageSource.Read(await ReadPage(page, cancellationToken)).Html, folder);
        }
        // Not known to be attached, they're listed: a note is never to go missing.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException) { return false; }
    }

    /// <summary>
    /// Whether any web page in a folder is a note: one Uncloud brought in or saved. So is one that can't be read, for all
    /// anybody knows, and one in a folder inside it, since what's attached to a note is never any deeper.
    /// </summary>
    private static bool HoldsNotes(string folder)
    {
        try
        {
            foreach (var entry in new DirectoryInfo(folder).GetFileSystemInfos("*", Children))
            {
                if (Unseen(entry)) continue;
                if (entry is DirectoryInfo ? HoldsPages(entry.FullName) : PageSource.IsPage(entry.Name) && IsNote(entry.FullName)) return true;
            }
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Whether a web page says, at its start, that it's one Uncloud's editor may change.</summary>
    private static bool IsNote(string page)
    {
        using var file = new FileStream(page, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // What says so is first in the head of every page Uncloud writes, so a long one needn't all be read.
        var start = new byte[Math.Min(file.Length, 128 * 1024)];
        var length = file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        return PageSource.IsEditable(PageSource.KindOf(Encoding.UTF8.GetString(start, 0, length)));
    }

    private static bool HoldsPages(string folder)
    {
        var folders = new Stack<DirectoryInfo>([new DirectoryInfo(folder)]);
        while (folders.TryPop(out var next))
        {
            FileSystemInfo[] entries;
            try
            {
                if (Unseen(next)) continue;
                entries = next.GetFileSystemInfos("*", Children);
            }
            catch (DirectoryNotFoundException) { continue; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
            foreach (var entry in entries)
            {
                if (Unseen(entry)) continue;
                if (entry is DirectoryInfo inner) folders.Push(inner);
                else if (PageSource.IsPage(entry.Name)) return true;
            }
        }
        return false;
    }

    /// <summary>Every address in a page that starts in a folder of this name beside it.</summary>
    private static IEnumerable<PageAttribute> Into(string html, string folder) =>
        PageMarks.Read(html)
            .Where(mark => mark.Kind == PageMarkKind.Start)
            .SelectMany(mark => PageMarks.Attributes(html, mark))
            .Where(attribute => attribute.Name is "src" or "href" && FirstFolder(attribute.Value) == folder);

    private static bool RefersInto(string html, string folder) => Into(html, folder).Any();

    private static string? FirstFolder(string address)
    {
        if (address.StartsWith("./", StringComparison.Ordinal)) address = address[2..];
        var slash = address.IndexOf('/');
        if (slash <= 0) return null;
        try { return Uri.UnescapeDataString(address[..slash]); }
        catch (UriFormatException) { return null; }
    }

    /// <summary>The page with what it shows and links to in one folder beside it pointed at another.</summary>
    private static string Repoint(string html, string from, string to)
    {
        var page = new StringBuilder(html.Length + 64);
        var at = 0;
        foreach (var address in Into(html, from))
        {
            var value = address.Value.StartsWith("./", StringComparison.Ordinal) ? address.Value[2..] : address.Value;
            page.Append(html, at, address.At - at)
                .Append(PageMarkup.Escape(Uri.EscapeDataString(to) + value[value.IndexOf('/')..]));
            at = address.End;
        }
        return page.Append(html, at, html.Length - at).ToString();
    }

    /// <summary>What arrives, refused once there's more of it than there may be.</summary>
    private sealed class UpTo(Stream inner, long most, Func<Exception> refused) : Stream
    {
        private long _read;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            _read += read;
            return _read > most ? throw refused() : read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [GeneratedRegex("^[0-9]{1,6}$")]
    private static partial Regex Number();
}
