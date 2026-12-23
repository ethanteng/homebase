using System.Globalization;
using System.Text;

namespace Homebase.Core;

/// <summary>
/// One account's files. The root is fixed when this is made, from the session the request was
/// authenticated with, so no caller can point it at somebody else's folder. Each account gets
/// its own instance and its own gate, so one person browsing never holds up another.
/// </summary>
public sealed partial class LibraryService(string root, MetadataIndex index) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    // Copying, moving and deleting take turns with each other but not with browsing: a large copy
    // must not leave the folder unreadable while it runs. An import takes a turn too, to say where
    // it is about to write; see BeginImportAsync.
    private readonly SemaphoreSlim _edits = new(1, 1);
    // Where an import is writing, relative to the root, or null while none is.
    private volatile string? _arrivingIn;

    private sealed record Item(string Relative, string FullPath, bool IsDirectory)
    {
        public string Name => Path.GetFileName(FullPath);
    }

    public string Root => root;

    /// <summary>How much room the drive has, asked afresh each time. Replaceable, so a full drive can be pretended.</summary>
    public Func<string, StorageReport?> Space { get; init; } = Storage.For;

    public LibraryState State => new(root, new DirectoryInfo(root).Name);

    /// <summary>
    /// Makes the metadata database if this folder hasn't been opened before, and lets go of
    /// whatever has been in the bin past its time rather than waiting for somebody to look, and of
    /// uploads somebody walked away from.
    /// </summary>
    public void Initialize()
    {
        index.Initialize(root);
        // Both are tidied again whenever they are next used, so a folder that won't answer now is no
        // reason to refuse to open the library.
        foreach (var drive in Drives())
        {
            try { Purge(BinFolder(drive)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException) { }
            try { PurgeUploads(UploadsFolder(drive)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException) { }
            try { ClearLeftBehind(drive); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException) { }
        }
    }

    public async Task<DirectoryListing> BrowseAsync(string? relativePath, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var fullPath = PathPolicy.Resolve(root, relativePath);
            if (!Directory.Exists(fullPath)) throw new LibraryException("This folder is no longer available.", "not_found");
            var normalized = Relative(fullPath);
            var entries = new List<LibraryEntry>();
            var skipped = 0;
            var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0 };
            foreach (var entry in new DirectoryInfo(fullPath).EnumerateFileSystemInfos("*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Name.StartsWith('.')) continue;
                try
                {
                    // There whether or not its drive is, so that it can say it isn't.
                    if (normalized.Length == 0 && DriveFolders.Listed(entry) is { } drive)
                    {
                        entries.Add(new(entry.Name, entry.Name, true, null, entry.LastWriteTimeUtc) { DriveConnected = drive.Connected });
                        continue;
                    }
                    if (entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) { skipped++; continue; }
                    var isDirectory = entry.Attributes.HasFlag(FileAttributes.Directory);
                    var path = normalized.Length == 0 ? entry.Name : $"{normalized}/{entry.Name}";
                    entries.Add(new(entry.Name, path, isDirectory, isDirectory ? null : ((FileInfo)entry).Length, entry.LastWriteTimeUtc));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { skipped++; }
            }
            var listing = new DirectoryListing(normalized,
                entries.OrderByDescending(entry => entry.IsDirectory).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
                skipped, DateTimeOffset.UtcNow) { Drive = DriveFolders.At(root)?.Name };
            index.ReplaceDirectory(root, listing, cancellationToken);
            return listing;
        }
        finally { _gate.Release(); }
    }

    public async Task<(FileStream Stream, string Name)> OpenFileAsync(string path, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var fullPath = PathPolicy.Resolve(root, path);
            if (!File.Exists(fullPath)) throw new LibraryException("This file is no longer available.", "not_found");
            return (new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan), Path.GetFileName(fullPath));
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Marks the folder an import is about to write into, so edits keep out of it until
    /// <see cref="EndImport"/>. It takes the edits' own turn to do it: an edit already under way
    /// finishes first, and every edit after it sees the folder is taken. Asking a running job
    /// instead left a gap between an edit finding the folder free and an import starting to fill it.
    /// </summary>
    public async Task BeginImportAsync(string destination, CancellationToken cancellationToken)
    {
        await _edits.WaitAsync(cancellationToken);
        try { _arrivingIn = destination; }
        finally { _edits.Release(); }
    }

    /// <summary>
    /// Frees the folder again. It doesn't wait for a turn: an edit elsewhere may run for a while,
    /// and letting go only ever allows more.
    /// </summary>
    public void EndImport() => _arrivingIn = null;

    /// <summary>
    /// Copies files and folders into another folder, leaving the originals where they are. Nothing
    /// is ever overwritten: a copy whose name is taken arrives as “name copy”, the way Finder keeps
    /// both. Hidden entries and links inside a folder are left behind, as they are when browsing.
    /// </summary>
    public Task<IReadOnlyList<EditedEntry>> CopyAsync(
        IReadOnlyList<string>? paths, string? destination, CancellationToken cancellationToken) =>
        CopyFromAsync(this, paths, destination, cancellationToken);

    /// <summary>
    /// The same of files and folders in somebody else's folder, which whoever asks has been found to have
    /// (<see cref="Sharing.PersonFiles"/>). They go on being changed there meanwhile: only this folder's turn is taken, so
    /// that a long copy holds up nobody else.
    /// </summary>
    /// <returns>Where each was in the folder it's from, and where its copy is in this one.</returns>
    public async Task<IReadOnlyList<EditedEntry>> CopyFromAsync(
        LibraryService from, IReadOnlyList<string>? paths, string? destination, CancellationToken cancellationToken)
    {
        await _edits.WaitAsync(cancellationToken);
        try
        {
            var folder = Folder(destination);
            var items = CopyItems(from, paths, folder);
            RequireCopySpace(items.Sum(item => Measure(item, cancellationToken).Bytes), destination);

            var copied = new List<EditedEntry>();
            foreach (var item in items)
            {
                // Built out of sight in Uncloud's own folder and moved into place whole, so a copy
                // that fails or is abandoned partway never leaves half a folder behind. It is on the
                // drive it's going to, so the final move is a rename.
                var temporary = Temporary(folder, "copy");
                PathPolicy.RejectLink(temporary);
                try
                {
                    if (item.IsDirectory) CopyFolder(item.FullPath, temporary, cancellationToken);
                    else CopyFile(item.FullPath, temporary);
                    var name = Place(temporary, folder, item.Name, item.IsDirectory, copy: true);
                    copied.Add(new EditedEntry(item.Relative, Join(folder, name)));
                }
                finally
                {
                    if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true);
                    else if (File.Exists(temporary)) File.Delete(temporary);
                }
            }
            return copied;
        }
        finally { _edits.Release(); }
    }

    // Mixed-owner requests validate every group before any group starts to change the filesystem.
    internal long ValidateCopyFrom(LibraryService from, IReadOnlyList<string>? paths, string? destination, CancellationToken cancellationToken) =>
        CopyItems(from, paths, Folder(destination)).Sum(item => Measure(item, cancellationToken).Bytes);

    private IReadOnlyList<Item> CopyItems(LibraryService from, IReadOnlyList<string>? paths, string folder)
    {
        var items = from.Items(paths);
        from.AwayFromImport(items, null, "copied");
        AwayFromImport([], folder, "copied");
        return items;
    }

    internal void RequireCopySpace(long needed, string? destination)
    {
        var drive = DriveOf(Folder(destination));
        var free = SpaceOn(drive)?.FreeBytes;
        if (!Storage.Fits(needed, free))
            throw new LibraryException(
                $"This would copy {Storage.Describe(needed)} and only {Storage.Describe(free!.Value)} is free on "
                + $"{Called(drive)}. Make some room, or copy less at once.", "unavailable");
    }

    /// <summary>
    /// Moves files and folders into another folder. A name already taken there is kept, and the
    /// arrival becomes “name 2”. Something already in that folder stays where it is.
    /// </summary>
    /// <param name="synced">
    /// The folders this account syncs with its computers, relative to its root. One of those, or a
    /// folder holding one, can't be moved: Syncthing would lose the folder it was told to keep.
    /// </param>
    /// <param name="moved">
    /// Told of each item the moment it has moved, so that whatever follows it — a shared link — keeps
    /// up even when a later item in the same move fails and nothing is returned.
    /// </param>
    /// <param name="carried">Copies made ahead of what goes to another drive (<see cref="CarryAsync"/>).</param>
    public Task<IReadOnlyList<EditedEntry>> MoveAsync(
        IReadOnlyList<string>? paths, string? destination, IReadOnlyCollection<string> synced, CancellationToken cancellationToken,
        Action<EditedEntry>? moved = null) => MoveAsync(paths, destination, synced, carried: null, cancellationToken, moved);

    internal async Task<IReadOnlyList<EditedEntry>> MoveAsync(
        IReadOnlyList<string>? paths, string? destination, IReadOnlyCollection<string> synced, Carried? carried, CancellationToken cancellationToken,
        Action<EditedEntry>? moved, Func<IDisposable>? reauthorize = null)
    {
        await _edits.WaitAsync(cancellationToken);
        try
        {
            using var authorization = reauthorize?.Invoke();
            var folder = Folder(destination);
            var items = MoveItems(paths, folder, synced);

            var done = new List<EditedEntry>();
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Path.GetDirectoryName(item.FullPath) == folder) continue;
                var name = DriveFolders.Together(item.FullPath, folder)
                    ? Place(item.FullPath, folder, item.Name, item.IsDirectory, copy: false)
                    : MoveOver(item, folder, carried, cancellationToken);
                var entry = new EditedEntry(item.Relative, Join(folder, name));
                done.Add(entry);
                moved?.Invoke(entry);
            }
            return done;
        }
        finally { _edits.Release(); }
    }

    internal void ValidateMove(IReadOnlyList<string>? paths, string? destination, IReadOnlyCollection<string> synced) =>
        MoveItems(paths, Folder(destination), synced);

    private IReadOnlyList<Item> MoveItems(IReadOnlyList<string>? paths, string folder, IReadOnlyCollection<string> synced)
    {
        var items = Items(paths);
        AwayFromImport(items, folder, "moved");
        foreach (var item in items)
        {
            KeepDrive(item, "moved");
            if (item.IsDirectory && (folder == item.FullPath || folder.StartsWith(item.FullPath + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                throw new LibraryException($"“{item.Name}” can’t be moved into itself.");
            KeepSynced(item, synced, "moved");
        }
        return items;
    }

    /// <summary>
    /// Gives one file or folder a new name where it is. Unlike a copy or a move, the name is the
    /// whole point, so one already taken there is refused rather than changed.
    /// </summary>
    /// <param name="synced">As for <see cref="MoveAsync"/>: a synced folder, or one holding one, keeps its name.</param>
    /// <param name="notebook">Whether it's a notebook, which can't have the name of a folder for a note's pictures.</param>
    public async Task<EditedEntry> RenameAsync(
        string? path, string? name, IReadOnlyCollection<string> synced, CancellationToken cancellationToken, bool notebook = false)
    {
        await _edits.WaitAsync(cancellationToken);
        try
        {
            var item = Items(path is null ? null : [path]).Single();
            var newName = NewName(name);
            if (newName == item.Name) return new EditedEntry(item.Relative, item.Relative);
            AwayFromImport([item], null, "renamed");
            KeepDrive(item, "renamed");
            KeepSynced(item, synced, "renamed");
            var folder = Path.GetDirectoryName(item.FullPath)!;
            var to = Path.Combine(folder, newName);
            var taken = new LibraryException($"There’s already something called “{newName}” here. Choose another name.", "conflict");
            // Only a change of capitals may find its new name taken, and on a drive that ignores
            // case what it finds is itself. Anywhere else the move below refuses and says so.
            var recased = newName.Equals(item.Name, StringComparison.OrdinalIgnoreCase);
            if (!recased && Taken(to)) throw taken;
            if (notebook) KeepForPictures(folder, newName);
            try
            {
                if (item.IsDirectory) Directory.Move(item.FullPath, to);
                else File.Move(item.FullPath, to, overwrite: false);
            }
            catch (IOException) when (Taken(to)) { throw taken; }
            var renamed = new EditedEntry(item.Relative, Join(folder, newName));
            if (item.IsDirectory) FollowPages(renamed);
            return renamed;
        }
        finally { _edits.Release(); }
    }

    /// <summary>
    /// Makes an empty folder in <paramref name="parent"/>. As with a rename, the name is the whole
    /// point, so one already taken there is refused rather than changed.
    /// </summary>
    /// <returns>Where the new folder is, relative to the root.</returns>
    public async Task<string> CreateFolderAsync(string? parent, string? name, CancellationToken cancellationToken)
    {
        await _edits.WaitAsync(cancellationToken);
        try
        {
            var folder = Folder(parent);
            var newName = NewName(name);
            AwayFromImport([], folder, "added");
            var to = Path.Combine(folder, newName);
            // Making a folder that is already there succeeds without a word, so it is asked first.
            if (Taken(to))
                throw new LibraryException($"There’s already something called “{newName}” here. Choose another name.", "conflict");
            Directory.CreateDirectory(to);
            return Join(folder, newName);
        }
        finally { _edits.Release(); }
    }

    /// <summary>
    /// Deletes files, and folders with everything in them, into the bin: gone from My files at
    /// once, and for good after <see cref="KeepDeletedFor"/> unless put back first.
    /// </summary>
    /// <param name="synced">As for <see cref="MoveAsync"/>: a synced folder, or one holding one, stays.</param>
    /// <param name="deleted">
    /// Told of each item, by where it was, the moment it is in the bin: only those, so a delete that
    /// fails partway, or never starts because the drive is gone, reports only what really went.
    /// </param>
    /// <param name="kept">Given what each goes by in the bin, for putting back just those.</param>
    public async Task<int> DeleteAsync(
        IReadOnlyList<string>? paths, IReadOnlyCollection<string> synced, CancellationToken cancellationToken,
        Action<string>? deleted = null, ICollection<string>? kept = null)
    {
        await _edits.WaitAsync(cancellationToken);
        try { return DeleteLocked(paths, synced, cancellationToken, deleted, kept); }
        finally { _edits.Release(); }
    }

    private int DeleteLocked(
        IReadOnlyList<string>? paths, IReadOnlyCollection<string> synced, CancellationToken cancellationToken, Action<string>? deleted,
        ICollection<string>? kept)
    {
        var items = DeleteItems(paths, synced);
        // Each goes in the bin of the drive it's on, which is a rename however large it is.
        foreach (var drive in items.Select(item => DriveOf(item.FullPath)).Distinct()) Purge(BinFolder(drive));
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = ToBin(BinFolder(DriveOf(item.FullPath)), item);
            kept?.Add(id);
            deleted?.Invoke(item.Relative);
        }
        return items.Count;
    }

    internal void ValidateDelete(IReadOnlyList<string>? paths, IReadOnlyCollection<string> synced) =>
        DeleteItems(paths, synced);

    private IReadOnlyList<Item> DeleteItems(IReadOnlyList<string>? paths, IReadOnlyCollection<string> synced)
    {
        var items = Items(paths);
        AwayFromImport(items, null, "deleted");
        foreach (var item in items)
        {
            KeepDrive(item, "deleted");
            KeepSynced(item, synced, "deleted");
        }
        return items;
    }

    /// <summary>
    /// What a request names, checked the way browsing checks it and required to exist. Something
    /// inside a folder that is also named goes wherever the folder goes, so it is dropped here
    /// rather than found missing halfway through.
    /// </summary>
    private IReadOnlyList<Item> Items(IReadOnlyList<string>? paths)
    {
        if (paths is null || paths.Count == 0) throw new LibraryException("Choose at least one file or folder.");
        var items = new List<Item>();
        var listed = new Dictionary<string, FolderNames>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var fullPath = PathPolicy.Resolve(root, path);
            var relative = Relative(fullPath);
            if (relative.Length == 0) throw new LibraryException("Choose files or folders inside My files.");
            var isDirectory = Directory.Exists(fullPath);
            if (!isDirectory && !File.Exists(fullPath))
                throw new LibraryException($"“{Path.GetFileName(fullPath)}” is no longer here. Refresh and try again.", "not_found");
            fullPath = SpelledPath(fullPath, listed);
            relative = Relative(fullPath);
            if (items.All(item => item.FullPath != fullPath)) items.Add(new Item(relative, fullPath, isDirectory));
        }
        return items.Where(item => !items.Any(other => other.IsDirectory
            && item.FullPath.StartsWith(other.FullPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))).ToArray();
    }

    /// <summary>
    /// A name somebody typed, as a file or folder can be called here. One starting with a dot would
    /// vanish, since hidden entries are never shown; the rest are refused for meaning something to
    /// the filesystem, or to a Mac, that they don't mean to whoever typed them.
    /// </summary>
    private static string NewName(string? name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) throw new LibraryException("Type a name.");
        if (trimmed.StartsWith('.'))
            throw new LibraryException("A name can’t start with a dot, because Uncloud would hide it.");
        if (trimmed.IndexOfAny(['/', '\\', ':']) >= 0 || trimmed.Any(char.IsControl))
            throw new LibraryException("A name can’t contain /, \\ or :.");
        if (Encoding.UTF8.GetByteCount(trimmed) > MaxNameBytes) throw new LibraryException("That name is too long.");
        return trimmed;
    }

    private string Folder(string? destination)
    {
        var fullPath = PathPolicy.Resolve(root, destination);
        return Directory.Exists(fullPath)
            ? SpelledPath(fullPath)
            : throw new LibraryException("That folder is no longer here. Refresh and try again.", "not_found");
    }

    /// <summary>
    /// Refuses an edit that reaches the folder an import is writing into. The import makes the
    /// folders it needs as it goes, so moving or deleting there would be undone file by file — the
    /// folder brought back, or its files split between two places — and a copy would catch it half
    /// full. Everything else in the library can be changed meanwhile.
    /// </summary>
    private void AwayFromImport(IReadOnlyList<Item> items, string? destination, string verb)
    {
        if (_arrivingIn is not { Length: > 0 } area) return;
        var into = destination is not null && Within(Relative(destination), area);
        if (!into && !items.Any(item => Within(item.Relative, area) || Within(area, item.Relative))) return;
        var name = area[(area.LastIndexOf('/') + 1)..];
        throw new LibraryException(
            $"Uncloud is still bringing files into “{name}”, so nothing there can be {verb} yet. "
            + "Try again once that’s finished, or stop it.", "busy");
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    private static bool Within(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    private static void KeepSynced(Item item, IReadOnlyCollection<string> synced, string verb)
    {
        foreach (var folder in synced)
        {
            if (folder.Equals(item.Relative, StringComparison.OrdinalIgnoreCase))
                throw new LibraryException(
                    $"“{item.Name}” syncs with your computers, so it can’t be {verb} here. Stop syncing it in Computers first.",
                    "conflict");
            if (folder.StartsWith(item.Relative + "/", StringComparison.OrdinalIgnoreCase))
            {
                var inside = folder[(folder.LastIndexOf('/') + 1)..];
                throw new LibraryException(
                    $"“{item.Name}” contains “{inside}”, which syncs with your computers, so it can’t be {verb} here. "
                    + $"Stop syncing “{inside}” in Computers first.", "conflict");
            }
        }
    }

    /// <summary>
    /// Moves <paramref name="from"/> into <paramref name="folder"/> under the first free name, and
    /// says which. Neither move overwrites, so something arriving at that name in the meantime wins
    /// and the next name is tried.
    /// </summary>
    private static string Place(string from, string folder, string name, bool isDirectory, bool copy)
    {
        while (true)
        {
            var candidate = FreeName(folder, name, isDirectory, copy);
            var to = Path.Combine(folder, candidate);
            try
            {
                if (isDirectory) Directory.Move(from, to);
                else File.Move(from, to, overwrite: false);
                return candidate;
            }
            catch (IOException) when (Taken(to)) { }
        }
    }

    /// <summary>The longest name a Mac or Linux drive takes, in UTF-8 bytes.</summary>
    private const int MaxNameBytes = 255;

    /// <summary>
    /// The name itself when it is free, and otherwise the next of “name copy”, “name copy 2”… for
    /// a copy or “name 2”, “name 3”… for a move, with a file's extension kept at the end.
    /// </summary>
    private static string FreeName(string folder, string name, bool isDirectory, bool copy)
    {
        var stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isDirectory ? "" : Path.GetExtension(name);
        for (var attempt = 1; ; attempt++)
        {
            var candidate = attempt == 1 ? name
                : Fit(stem, copy ? $" copy{(attempt == 2 ? "" : $" {attempt - 1}")}" : $" {attempt}", extension);
            if (!Taken(Path.Combine(folder, candidate))) return candidate;
        }
    }

    /// <summary>
    /// The stem, suffix and extension as one name no longer than a drive allows. A name already at
    /// the limit gives up the end of its stem to make room, never part of a character, so keeping
    /// both still works; an extension too long to keep counts as part of the stem.
    /// </summary>
    internal static string Fit(string stem, string suffix, string extension)
    {
        var room = MaxNameBytes - Encoding.UTF8.GetByteCount(suffix + extension);
        if (room < 1)
        {
            stem += extension;
            extension = "";
            room = MaxNameBytes - Encoding.UTF8.GetByteCount(suffix);
        }
        if (Encoding.UTF8.GetByteCount(stem) <= room) return stem + suffix + extension;
        var kept = new StringBuilder();
        var used = 0;
        var elements = StringInfo.GetTextElementEnumerator(stem);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var size = Encoding.UTF8.GetByteCount(element);
            if (used + size > room) break;
            kept.Append(element);
            used += size;
        }
        return kept.ToString().TrimEnd() + suffix + extension;
    }

    // A dangling link isn't there as far as File.Exists is concerned, but its name is still taken.
    private static bool Taken(string path) =>
        File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

    /// <summary>Whether what is at <paramref name="path"/> is a link to somewhere else rather than a file or folder of its own.</summary>
    private static bool IsLink(string path)
    {
        var entry = new FileInfo(path);
        return entry.LinkTarget is not null || (Path.Exists(path) && entry.Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    private static readonly EnumerationOptions Children = new() { IgnoreInaccessible = false, AttributesToSkip = 0 };

    /// <summary>What browsing would leave out of a folder, and so what copying it leaves behind.</summary>
    private static bool Unseen(FileSystemInfo entry) =>
        entry.Name.StartsWith('.') || (entry.LinkTarget is not null && DriveFolders.Listed(entry) is { } drive ? !drive.Connected : IsOther(entry));

    private static bool IsOther(FileSystemInfo entry) =>
        entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>
    /// What a file or folder in My files holds, counted as browsing and copying see it: hidden
    /// entries and links left out. A folder is walked every time, since files reach it by routes
    /// Uncloud never sees, like a laptop syncing.
    /// </summary>
    public FolderSize Size(string? path, CancellationToken cancellationToken) =>
        Measure(Items(path is null ? null : [path]).Single(), cancellationToken);

    // A folder that can't be read is left out of a count rather than failing it. A copy still
    // refuses one, when it gets there.
    private static readonly EnumerationOptions Countable = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

    private static FolderSize Measure(Item item, CancellationToken cancellationToken)
    {
        if (!item.IsDirectory) return new FolderSize(new FileInfo(item.FullPath).Length, 1);
        long bytes = 0;
        var files = 0;
        var folders = new Stack<DirectoryInfo>([new DirectoryInfo(item.FullPath)]);
        while (folders.TryPop(out var folder))
            foreach (var entry in folder.EnumerateFileSystemInfos("*", Countable))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Unseen(entry)) continue;
                if (entry is DirectoryInfo directory) folders.Push(directory);
                else
                {
                    bytes += ((FileInfo)entry).Length;
                    files++;
                }
            }
        return new FolderSize(bytes, files);
    }

    private static void CopyFolder(string from, string to, CancellationToken cancellationToken)
    {
        var source = new DirectoryInfo(from);
        Directory.CreateDirectory(to);
        foreach (var entry in source.EnumerateFileSystemInfos("*", Children))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Unseen(entry)) continue;
            var target = Path.Combine(to, entry.Name);
            if (entry is DirectoryInfo) CopyFolder(entry.FullName, target, cancellationToken);
            else CopyFile(entry.FullName, target);
        }
        // Last, because filling the folder is itself a change to it.
        Directory.SetLastWriteTimeUtc(to, source.LastWriteTimeUtc);
    }

    /// <summary>A copy keeps the date it was last changed, which is the date people sort by.</summary>
    private static void CopyFile(string from, string to)
    {
        File.Copy(from, to, overwrite: false);
        File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from));
    }

    private string Relative(string fullPath)
    {
        var relative = Path.GetRelativePath(root, fullPath).Replace(Path.DirectorySeparatorChar, '/');
        return relative == "." ? "" : relative;
    }

    private string Join(string folder, string name) => Relative(Path.Combine(folder, name));

    public void Dispose()
    {
        _gate.Dispose();
        _edits.Dispose();
        _receiving.Dispose();
    }
}
