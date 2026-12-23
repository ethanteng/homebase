using System.Collections.Concurrent;

namespace Homebase.Core;

/// <summary>How far copying what's being moved to another drive has got.</summary>
public sealed class MoveProgress
{
    private long _done;
    private volatile string? _arriving;

    public long Total { get; internal set; }

    /// <summary>
    /// What has been copied, with what there is so far of the file being copied now: one can be most of what's moving.
    /// </summary>
    public long Done
    {
        get
        {
            var done = Interlocked.Read(ref _done);
            if (_arriving is { } path)
                try { done += new FileInfo(path) is { Exists: true } file ? file.Length : 0; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return Math.Min(done, Total);
        }
    }

    internal void Copying(string to) => _arriving = to;

    internal void Copied(long bytes)
    {
        _arriving = null;
        Interlocked.Add(ref _done, bytes);
    }
}

/// <summary>
/// The added drive in somebody's files (docs/technical.md, An added drive). Which of the two something is on goes by where
/// it is in My files, and whatever is put together out of sight before it's put in place is put together on the drive it's
/// going to, so that putting it there is a rename there as anywhere else.
///
/// What moves from one to the other can't be renamed. It's copied, which is slow, while everything goes on being used; and
/// then, in the edits' turn, what changed meanwhile is copied again, the copy takes its place, and the original goes. At no
/// moment is there not a whole one somewhere, and the original goes by way of the bin, where it stays if anything about it
/// changed at the very last.
/// </summary>
public sealed partial class LibraryService
{
    private DriveFolder? DriveOf(string fullPath) => DriveFolders.At(root) is { } drive && drive.Holds(fullPath) ? drive : null;

    /// <summary>The person's folders on each drive there is now: the main one, as null, and the added one if it's connected.</summary>
    private IEnumerable<DriveFolder?> Drives() => DriveFolders.At(root) is { Connected: true } drive ? [null, drive] : [null];

    /// <summary>Uncloud's own folder, out of sight, on a drive.</summary>
    private string Work(DriveFolder? drive)
    {
        drive?.Require();
        return Path.GetDirectoryName(PathPolicy.PrepareMetadata(drive?.Target ?? root))!;
    }

    /// <summary>Where something is put together out of sight before it's put in place, on the same drive as where it's going.</summary>
    private string Temporary(string fullPath, string what) => Path.Combine(Work(DriveOf(fullPath)), $"{what}.{Guid.NewGuid():N}.tmp");

    /// <summary>How much room there is on a drive. The added one is its own: what Uncloud is allotted is a share of the main one.</summary>
    private StorageReport? SpaceOn(DriveFolder? drive) => Space(drive?.Target ?? root);

    private static string Called(DriveFolder? drive) => drive is null ? "your Uncloud drive" : $"“{drive.Name}”";

    /// <summary>The person's folder on the added drive is where it is and called what it's called for as long as there's that drive.</summary>
    private static void KeepDrive(Item item, string verb)
    {
        if (DriveFolders.Of(item.FullPath)?.Link == item.FullPath)
            throw new LibraryException($"“{item.Name}” is a drive, so it can’t be {verb}. What’s in it can be.", "conflict");
    }

    // ───────────────────────────── From one drive to the other ─────────────────────────────

    /// <summary>What something was when it was copied. A copy of anything that isn't this any more is copied again.</summary>
    internal readonly record struct Stamp(bool IsDirectory, long Size, DateTime Changed, string? Leads);

    /// <summary>A copy on another drive, out of sight, and what everything in it was when it was copied, by where it is in it.</summary>
    internal sealed record Copied(string At, bool IsDirectory, Dictionary<string, Stamp> What);

    /// <summary>Copies made ahead of a move, by where each original is. Whatever of them the move didn't use goes.</summary>
    internal sealed class Carried : IDisposable
    {
        private readonly Dictionary<string, Copied> _copies = new(StringComparer.Ordinal);

        internal void Add(string original, Copied copy) => _copies[original] = copy;

        internal Copied? Take(string original) => _copies.Remove(original, out var copy) ? copy : null;

        public void Dispose()
        {
            foreach (var copy in _copies.Values) Drop(copy);
            _copies.Clear();
        }
    }

    /// <summary>Copies being put together now, by where, which clearing away what was left behind leaves alone.</summary>
    private static readonly ConcurrentDictionary<string, bool> Underway = new(StringComparer.Ordinal);

    /// <summary>Whether a move would take anything from one drive to the other, and so take as long as copying it.</summary>
    internal bool Crosses(IReadOnlyList<string>? paths, string? destination)
    {
        if (DriveFolders.At(root) is not { } drive || paths is null) return false;
        var into = drive.HoldsRelative(destination ?? "");
        return paths.Any(path => drive.HoldsRelative(path) != into);
    }

    /// <summary>
    /// Copies what a move would take to the other drive, with nothing else waiting for it, for <see cref="MoveAsync"/> to
    /// finish with. Nothing's in place yet, and nothing has gone from where it was.
    /// </summary>
    internal async Task<Carried> CarryAsync(
        IReadOnlyList<string>? paths, string? destination, IReadOnlyCollection<string> synced, MoveProgress? progress, CancellationToken cancellationToken)
    {
        var carried = new Carried();
        if (!Crosses(paths, destination)) return carried;
        string folder;
        Item[] items;
        await _edits.WaitAsync(cancellationToken);
        try
        {
            folder = Folder(destination);
            items = MoveItems(paths, folder, synced).Where(item => !DriveFolders.Together(item.FullPath, folder)).ToArray();
            ClearLeftBehind(DriveOf(folder));
        }
        finally { _edits.Release(); }
        try
        {
            var needed = items.Sum(item => Everything(item, cancellationToken));
            RequireMoveSpace(needed, folder);
            if (progress is not null) progress.Total = needed;
            foreach (var item in items) carried.Add(item.FullPath, Carry(item, folder, progress, cancellationToken));
            return carried;
        }
        catch
        {
            carried.Dispose();
            throw;
        }
    }

    private void RequireMoveSpace(long needed, string folder)
    {
        var drive = DriveOf(folder);
        var free = SpaceOn(drive)?.FreeBytes;
        if (!Storage.Fits(needed, free))
            throw new LibraryException(
                $"This would move {Storage.Describe(needed)} and only {Storage.Describe(free!.Value)} is free on "
                + $"{Called(drive)}. Make some room, or move less at once.", "unavailable");
    }

    /// <summary>The bytes of something with everything in it, seen or not, since all of it moves.</summary>
    private static long Everything(Item item, CancellationToken cancellationToken) =>
        Stamps(item.FullPath, item.IsDirectory, cancellationToken).Sum(one => one.Value.Size);

    private Copied Carry(Item item, string folder, MoveProgress? progress, CancellationToken cancellationToken)
    {
        var copy = new Copied(Temporary(folder, "move"), item.IsDirectory, new Dictionary<string, Stamp>(StringComparer.Ordinal));
        PathPolicy.RejectLink(copy.At);
        Underway[copy.At] = true;
        try
        {
            Renew(item.FullPath, copy, progress, cancellationToken);
            return copy;
        }
        catch
        {
            Drop(copy);
            throw;
        }
    }

    /// <summary>
    /// Makes a copy the same as its original is now: copies what isn't in it, or isn't as it was when it was copied, and takes
    /// out what isn't in the original any more.
    /// </summary>
    private static void Renew(string original, Copied copy, MoveProgress? progress, CancellationToken cancellationToken)
    {
        var now = Stamps(original, copy.IsDirectory, cancellationToken);
        // What has gone, the deepest first, and what has become something else, before what takes its place.
        foreach (var (path, was) in copy.What.Where(one => !now.TryGetValue(one.Key, out var there) || there.IsDirectory != one.Value.IsDirectory)
            .OrderByDescending(one => one.Key.Length).ToArray())
        {
            var at = Within(copy.At, path);
            if (was.IsDirectory) { if (Directory.Exists(at)) Directory.Delete(at, recursive: true); }
            else File.Delete(at);
            copy.What.Remove(path);
        }
        // A folder is always before what's in it.
        foreach (var (path, stamp) in now.OrderBy(one => one.Key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (copy.What.TryGetValue(path, out var had) && had == stamp) continue;
            var (from, to) = (Within(original, path), Within(copy.At, path));
            if (stamp.IsDirectory)
            {
                // CreateDirectory also succeeds when another spelling names an existing
                // directory on the destination volume. Never merge distinct source entries.
                if (Taken(to))
                    throw new LibraryException($"“{Path.GetFileName(from)}” has a name that conflicts on the destination drive.", "conflict");
                Directory.CreateDirectory(to);
                copy.What[path] = stamp;
                continue;
            }
            if (copy.What.Remove(path)) File.Delete(to);
            progress?.Copying(to);
            try
            {
                if (stamp.Leads is { } leads) File.CreateSymbolicLink(to, leads);
                else
                {
                    CopyFile(from, to);
                    Durable.Flush(to);
                }
                copy.What[path] = stamp;
            }
            // Gone since it was listed. Whether it's back is asked again before the original goes.
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException && !Path.Exists(from)) { }
            finally { progress?.Copied(stamp.Size); }
        }

        static string Within(string top, string path) => path.Length == 0 ? top : Path.Combine(top, path);
    }

    /// <summary>What something is now, with everything in it by where it is in it. A folder is only ever a folder: its date is of what's in it.</summary>
    private static Dictionary<string, Stamp> Stamps(string top, bool isDirectory, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, Stamp>(StringComparer.Ordinal);
        if (!isDirectory)
        {
            var file = new FileInfo(top);
            found[""] = new Stamp(false, file.Length, file.LastWriteTimeUtc, null);
            return found;
        }
        found[""] = new Stamp(true, 0, default, null);
        var folders = new Stack<(DirectoryInfo Folder, string Above)>([(new DirectoryInfo(top), "")]);
        while (folders.TryPop(out var next))
            // One that can't be read ends it: leaving it out would be losing it.
            foreach (var entry in next.Folder.EnumerateFileSystemInfos("*", Children))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = next.Above.Length == 0 ? entry.Name : $"{next.Above}/{entry.Name}";
                if (entry.LinkTarget is { } leads) found[path] = new Stamp(false, 0, default, leads);
                else if (entry is DirectoryInfo folder)
                {
                    found[path] = new Stamp(true, 0, default, null);
                    folders.Push((folder, path));
                }
                else
                    try { found[path] = new Stamp(false, ((FileInfo)entry).Length, entry.LastWriteTimeUtc, null); }
                    catch (FileNotFoundException) { }
            }
        return found;
    }

    /// <summary>Moves one thing to the other drive, in the edits' turn, with the copy that was made of it ahead if there was one.</summary>
    private string MoveOver(Item item, string folder, Carried? carried, CancellationToken cancellationToken)
    {
        var ahead = carried?.Take(item.FullPath);
        // A copy of what it was before it became something else.
        if (ahead is not null && ahead.IsDirectory != item.IsDirectory)
        {
            Drop(ahead);
            ahead = null;
        }
        if (ahead is null) RequireMoveSpace(Everything(item, cancellationToken), folder);
        var copy = ahead ?? Carry(item, folder, progress: null, cancellationToken);
        try
        {
            if (ahead is not null) Renew(item.FullPath, copy, progress: null, cancellationToken);
            var name = Place(copy.At, folder, item.Name, item.IsDirectory, copy: false);
            var placed = Path.Combine(folder, name);
            string bin;
            string gone;
            try
            {
                SettleCopy(item, copy, placed, folder);
                bin = BinFolder(DriveOf(item.FullPath));
                gone = ToBin(bin, item);
            }
            catch
            {
                // The original is still where it was, so it's the copy that goes.
                if (DestinationPresent(item, placed))
                {
                    if (item.IsDirectory) Directory.Move(placed, copy.At);
                    else File.Move(placed, copy.At);
                }
                throw;
            }
            // Out of anybody's reach now. If a computer that syncs it changed it in the moment before, it's kept in Trash.
            try
            {
                var original = Path.Combine(bin, gone, item.Name);
                var last = Stamps(original, item.IsDirectory, CancellationToken.None);
                if (DestinationPresent(item, placed) && last.Count == copy.What.Count
                    && last.All(one => copy.What.TryGetValue(one.Key, out var had) && had == one.Value))
                    Discard(bin, gone);
            }
            // It's moved all the same, and what's left of the original goes from Trash in its time.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return name;
        }
        finally { Drop(copy); }
    }

    private bool DestinationPresent(Item item, string placed) =>
        DriveOf(placed) is not { Connected: false }
        && (item.IsDirectory ? Directory.Exists(placed) : File.Exists(placed));

    private void SettleCopy(Item item, Copied copy, string placed, string folder)
    {
        if (item.IsDirectory) KeepFolders(item.FullPath, placed, copy.What);
        foreach (var (path, _) in copy.What.Where(one => one.Value.IsDirectory))
            Durable.Flush(path.Length == 0 ? placed : Path.Combine(placed, path), folder: true);
        Durable.Flush(folder, folder: true);
        Durable.Settle(folder);
        if (!DestinationPresent(item, placed))
            throw new LibraryException("The destination drive is unavailable. The original has been kept.", "unavailable");
    }

    /// <summary>Gives the folders in a copy the dates and permissions the originals have, now nothing more goes into them.</summary>
    private static void KeepFolders(string original, string copy, Dictionary<string, Stamp> what)
    {
        foreach (var path in what.Where(one => one.Value.IsDirectory).Select(one => one.Key).OrderByDescending(path => path.Length))
        {
            var (from, to) = path.Length == 0 ? (original, copy) : (Path.Combine(original, path), Path.Combine(copy, path));
            Directory.SetLastWriteTimeUtc(to, Directory.GetLastWriteTimeUtc(from));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(to, File.GetUnixFileMode(from));
        }
    }

    private static void Drop(Copied copy)
    {
        try { Drop(copy.At); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Its drive has gone, perhaps. Cleared away when it's next used.
        }
        finally { Underway.TryRemove(copy.At, out _); }
    }

    private static void Drop(string copy)
    {
        if (Directory.Exists(copy))
        {
            Backup.BackupService.MakeDeletable(copy);
            Directory.Delete(copy, recursive: true);
        }
        else File.Delete(copy);
    }

    /// <summary>Clears away copies on a drive that a move was still making when Uncloud stopped, or the drive went.</summary>
    private void ClearLeftBehind(DriveFolder? drive)
    {
        foreach (var left in new DirectoryInfo(Work(drive)).EnumerateFileSystemInfos("move.*.tmp"))
        {
            if (left.LinkTarget is not null || Underway.ContainsKey(left.FullName)) continue;
            try { Drop(left.FullName); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
