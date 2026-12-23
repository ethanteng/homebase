using Homebase.Core.Backup;

namespace Homebase.Core;

/// <summary>
/// What restoring everything in one folder needs from a backup: what to fetch, a folder named
/// coming back whole, and how many files here are already as the backup has them.
/// </summary>
public sealed record RestoreAllPlan(string Folder, IReadOnlyList<string> Paths, int Unchanged);

/// <summary>
/// How restoring everything in a folder went, in files: those that came back where they were,
/// those that came back beside a newer copy under a name of their own, and those already as they
/// were; and folders that came back with no files in them, which none of those counts.
/// </summary>
public sealed record RestoredAll(string Folder, int Back, int Beside, int Unchanged, int EmptyFolders);

/// <summary>
/// Files coming back from a backup. restic restores them out of sight in the account's own
/// <c>.homebase</c> folder, on the same drive, and from there they're put in place the way the bin
/// puts things back: where they were, the folders above them made again if they've gone, and a
/// name taken there since kept, the one coming back becoming “name 2”. Nothing is overwritten,
/// so restoring an older copy of something never costs the newer one.
/// </summary>
public sealed partial class LibraryService
{
    /// <summary>
    /// Where something that was at a path in a backup comes back to: there, unless that's on the added drive and it isn't
    /// connected. It may never be again, which is what a backup is for, so it comes back to a folder on the main drive.
    /// </summary>
    private string ComesBackTo(string path)
    {
        if (DriveFolders.At(root) is not { Connected: false } drive || !drive.HoldsRelative(path)) return path;
        var parts = path.Split('/', 2);
        var instead = Fit(drive.Name, " from backup", "");
        return parts.Length == 1 ? instead : $"{instead}/{parts[1]}";
    }

    /// <summary>The drive something restored to a path in My files goes on: null for the main one.</summary>
    private DriveFolder? ComesBackOn(string path) =>
        DriveFolders.At(root) is { Connected: true } drive && drive.HoldsRelative(path) ? drive : null;

    /// <summary>
    /// Whether something restored to a path in My files goes on the added drive. A folder of their own that had the drive's
    /// name before there was one comes back beside it.
    /// </summary>
    public bool RestoresOnDrive(string path) => path.Trim('/').Contains('/') && ComesBackOn(path) is not null;

    /// <summary>A folder of its own for one restore to arrive in.</summary>
    /// <param name="on">Where in My files it's for, which says which drive it arrives on.</param>
    public string RestoreFolder(string on = "")
    {
        var restoring = Path.Combine(Work(ComesBackOn(on)), "restoring");
        PathPolicy.RejectLink(restoring);
        var folder = Path.Combine(restoring, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return folder;
    }

    /// <summary>Refuses a restore there isn't room for, before anything is fetched.</summary>
    public void NeedRoomForRestore(long bytes, string on = "") => NeedRoomFor(bytes, "restore less at once", ComesBackOn(on)?.Target ?? root);

    /// <summary>Refuses to put something in place from another drive than the one it arrived on: that came or went meanwhile.</summary>
    private static void SameDrive(string arrived, string folder)
    {
        if (!DriveFolders.Together(arrived, folder))
            throw new LibraryException("A drive was connected or disconnected while that was being restored. Try again.", "unavailable");
    }

    /// <summary>Puts what was restored in place, and says where each went.</summary>
    public async Task<IReadOnlyList<EditedEntry>> PutBackFromBackupAsync(IReadOnlyList<RestoredItem> items, CancellationToken cancellationToken)
    {
        await _edits.WaitAsync(cancellationToken);
        try
        {
            var placed = items.Select(item => (Item: item, Folder: Path.GetDirectoryName(PathPolicy.Resolve(root, ComesBackTo(item.Path)))!)).ToArray();
            // Everything is looked at before anything is moved, so a restore either puts all of it
            // back or none of it, and trying again never makes a second copy of what came first.
            foreach (var (item, folder) in placed)
            {
                AwayFromImport([], folder, "restored");
                SameDrive(item.Restored, folder);
                var name = Path.GetFileName(item.Path);
                if (item.IsDirectory ? !Directory.Exists(item.Restored) : !File.Exists(item.Restored))
                    throw new LibraryException($"“{name}” couldn’t be restored from the backup. Try again in a minute.", "unavailable");
                for (var above = folder; above.Length > root.Length; above = Path.GetDirectoryName(above)!)
                    if (File.Exists(above))
                        throw new LibraryException(
                            $"“{name}” was in a folder called “{Path.GetFileName(above)}”, and there’s a file by that name "
                            + "there now. Move or rename the file, then try again.", "conflict");
            }

            var restored = new List<EditedEntry>();
            // Not abandoned partway. The slow work, fetching, is already done, and these are
            // renames: stopping after the first would leave a partial restore, and trying again
            // would copy what had already come back.
            foreach (var (item, folder) in placed)
            {
                Directory.CreateDirectory(folder);
                var placedAs = Place(item.Restored, folder, Path.GetFileName(item.Path), item.IsDirectory, copy: false);
                restored.Add(new EditedEntry(item.Path, Join(folder, placedAs)));
            }
            return restored;
        }
        finally { _edits.Release(); }
    }

    /// <summary>
    /// What of everything in <paramref name="folder"/> in a backup has to come back: what's gone
    /// from here, and what's changed here since, whose copy from the backup will come back beside
    /// it. A file that's here as the backup has it stays, and isn't fetched, nor is a file or folder
    /// whose copy from the backup an earlier restore already put beside it. Something hidden that's here
    /// already stays as it is too, however it differs: it's for the programs that keep it, and a
    /// second copy beside it would only be in their way. A folder with nothing of it staying here is
    /// fetched whole, one thing to ask for rather than every file in it.
    /// </summary>
    public RestoreAllPlan PlanRestoreAll(string folder, IReadOnlyList<BackedUpNode> nodes)
    {
        var children = nodes.ToLookup(node => ParentOf(node.Path), StringComparer.Ordinal);
        // Where the folder comes back to, which everything in it goes by.
        var top = ComesBackTo(folder);
        var paths = new List<string>();

        // How many files here are as they were, how many have to come back, and whether anything
        // here is staying, which keeps a folder from being fetched whole.
        (int Kept, int Needed, bool Stays) Visit(string directory, bool isHere)
        {
            int kept = 0, needed = 0;
            var stays = false;
            foreach (var node in children[directory])
            {
                var full = Path.Combine(root, top + node.Path[folder.Length..]);
                if (isHere && NameOf(node.Path).StartsWith('.') && Taken(full))
                {
                    stays = true;
                    continue;
                }
                if (!node.IsDirectory)
                {
                    if (isHere && AlreadyHere(full, node.Size, node.Modified))
                    {
                        kept++;
                        stays = true;
                    }
                    else
                    {
                        needed++;
                        paths.Add(node.Path);
                    }
                    continue;
                }
                // Something else has its name here, and a copy of it an earlier restore put beside
                // that is still as the backup has it: it's here already.
                if (isHere && Taken(full) && !FillsIn(full) && HeldBeside(node.Path, full))
                {
                    kept += Shown(node.Path);
                    stays = true;
                    continue;
                }
                var start = paths.Count;
                var inside = isHere && FillsIn(full);
                var (k, n, s) = Visit(node.Path, inside);
                kept += k;
                needed += n;
                stays |= s;
                if (!s && (n > 0 || !inside))
                {
                    paths.RemoveRange(start, paths.Count - start);
                    paths.Add(node.Path);
                }
            }
            return (kept, needed, stays);
        }

        // Whether everything in a folder of the backup's is in the folder at there as the backup
        // has it, judged as above: something hidden that's there counts.
        bool Holds(string backedUp, string there)
        {
            foreach (var child in children[backedUp])
            {
                var at = Path.Combine(there, NameOf(child.Path));
                if (NameOf(child.Path).StartsWith('.') && Taken(at)) continue;
                if (child.IsDirectory ? !IsFolder(at) || !Holds(child.Path, at) : !AlreadyHere(at, child.Size, child.Modified))
                    return false;
            }
            return true;
        }

        // Whether a folder of the backup's came back beside whatever took its name, under one of the
        // names a restore gives it, and is still all there.
        bool HeldBeside(string backedUp, string full)
        {
            var parent = Path.GetDirectoryName(full)!;
            var name = Path.GetFileName(full);
            for (var attempt = 2; ; attempt++)
            {
                var candidate = Path.Combine(parent, Fit(name, $" {attempt}", ""));
                if (!Taken(candidate)) return false;
                if (IsFolder(candidate) && Holds(backedUp, candidate)) return true;
            }
        }

        // How many files of a folder's in the backup My files would show: nothing hidden, nor in it.
        int Shown(string backedUp) =>
            children[backedUp].Where(child => !NameOf(child.Path).StartsWith('.')).Sum(child => child.IsDirectory ? Shown(child.Path) : 1);

        var here = true;
        var at = root;
        foreach (var part in top.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            at = Path.Combine(at, part);
            here = here && IsFolder(at);
        }
        var (unchanged, _, _) = Visit(folder, here);
        return new RestoreAllPlan(folder, paths, unchanged);
    }

    /// <summary>
    /// Puts everything restored from a backup for <paramref name="folder"/>, in
    /// <paramref name="restored"/>, in place there: what's gone where it was, the folders above
    /// made again if they've gone, and what's changed here since beside it under a name of its own.
    /// Nothing here is overwritten, and a folder that's here is filled in rather than copied.
    /// </summary>
    public Task<RestoredAll> MergeFromBackupAsync(string folder, string? restored, int unchanged, CancellationToken cancellationToken) =>
        MergeFromBackupAsync([(folder, restored, unchanged)], cancellationToken);

    /// <summary>Validates the complete set of staged restores before placing any of them, in one edit turn.</summary>
    public async Task<RestoredAll> MergeFromBackupAsync(
        IReadOnlyList<(string Folder, string? Restored, int Unchanged)> parts, CancellationToken cancellationToken)
    {
        await _edits.WaitAsync(cancellationToken);
        try
        {
            var ready = parts.Select(part => (Folder: ComesBackTo(part.Folder), part.Restored, part.Unchanged)).ToArray();
            var destinations = ready.Select(part => part.Restored is null ? null : Validate(part.Folder, part.Restored)).ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            RestoredAll? all = null;
            for (var index = 0; index < ready.Length; index++)
            {
                var (folder, restored, unchanged) = ready[index];
                var one = restored is null
                    ? new RestoredAll(folder, 0, 0, unchanged, 0)
                    : MergeFromBackup(folder, restored, destinations[index]!, unchanged);
                all = all is null ? one : all with
                {
                    Back = all.Back + one.Back, Beside = all.Beside + one.Beside, Unchanged = all.Unchanged + one.Unchanged,
                    EmptyFolders = all.EmptyFolders + one.EmptyFolders
                };
            }
            return all ?? new RestoredAll("", 0, 0, 0, 0);
        }
        finally { _edits.Release(); }

        string Validate(string folder, string restored)
        {
            var into = PathPolicy.Resolve(root, folder);
            AwayFromImport([], into, "restored");
            if (_arrivingIn is { Length: > 0 } area && (folder.Length == 0 || Within(area, folder)))
                throw new LibraryException(
                    $"Uncloud is still bringing files into “{NameOf(area)}”, so everything here can’t be restored yet. "
                    + "Try again once that’s finished, or stop it.", "busy");
            if (!Directory.Exists(restored))
                throw new LibraryException("Uncloud couldn’t restore that from the backup. Try again in a minute.", "unavailable");
            SameDrive(restored, into);
            for (var above = into; above.Length > root.Length; above = Path.GetDirectoryName(above)!)
                if (File.Exists(above))
                    throw new LibraryException(
                        $"There’s a file called “{Path.GetFileName(above)}” where a folder was. Move or rename the file, then try again.",
                        "conflict");

            return into;
        }
    }

    private RestoredAll MergeFromBackup(string folder, string restored, string into, int unchanged)
    {
        // Not abandoned partway. The slow work, fetching, is already done, and these are
        // renames: stopping after the first would leave a partial restore.
        Directory.CreateDirectory(into);
        int back = 0, beside = 0, empty = 0;
        void Merge(string from, string to)
        {
            foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos())
            {
                var name = entry.Name;
                var there = Path.Combine(to, name);
                var hidden = name.StartsWith('.');
                if (hidden && Taken(there)) continue;
                var isDirectory = entry is DirectoryInfo && entry.LinkTarget is null;
                if (isDirectory && FillsIn(there))
                {
                    Merge(entry.FullName, there);
                    continue;
                }
                if (!isDirectory && entry.LinkTarget is null && AlreadyHere(there, ((FileInfo)entry).Length, entry.LastWriteTimeUtc))
                {
                    if (!hidden) unchanged++;
                    continue;
                }
                var counted = hidden || entry.LinkTarget is not null ? 0 : isDirectory ? FilesIn(entry.FullName) : 1;
                var placedAs = Place(entry.FullName, to, name, entry is DirectoryInfo, copy: false);
                if (isDirectory && !hidden && counted == 0) empty++;
                else if (placedAs == name) back += counted;
                else beside += counted;
            }
        }
        Merge(restored, into);
        return new RestoredAll(folder, back, beside, unchanged, empty);
    }

    /// <summary>
    /// Whether the file a backup holds for <paramref name="path"/> is here already: there as it was,
    /// or beside a newer copy under a name an earlier restore gave it, so restoring everything again
    /// doesn't make another.
    /// </summary>
    private static bool AlreadyHere(string path, long size, DateTimeOffset modified)
    {
        if (!Taken(path)) return false;
        if (!IsLink(path) && BackupService.SameAsBackedUp(new FileInfo(path), size, modified)) return true;
        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var attempt = 2; ; attempt++)
        {
            var candidate = Path.Combine(folder, Fit(stem, $" {attempt}", extension));
            if (!Taken(candidate)) return false;
            if (!IsLink(candidate) && BackupService.SameAsBackedUp(new FileInfo(candidate), size, modified)) return true;
        }
    }

    /// <summary>
    /// Whether there's a folder of its own at <paramref name="path"/>, not a link to one, unless that's to the added drive.
    /// </summary>
    private static bool IsFolder(string path) =>
        Directory.Exists(path) && (!IsLink(path) || DriveFolders.Of(path) is { Connected: true } drive && drive.Link == path && drive.IsAt(path));

    /// <summary>
    /// Whether a folder in a backup is filled in at <paramref name="path"/>, rather than put beside what's there. One that had
    /// the added drive's name before there was one isn't what's on the drive, which comes back on its own.
    /// </summary>
    private static bool FillsIn(string path) => IsFolder(path) && DriveFolders.Together(Path.GetDirectoryName(path)!, path);

    /// <summary>How many files are in a folder, at any depth, leaving out anything hidden, as My files does.</summary>
    private static int FilesIn(string folder)
    {
        var count = 0;
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            if (entry.Name.StartsWith('.') || entry.LinkTarget is not null) continue;
            count += entry is DirectoryInfo ? FilesIn(entry.FullName) : 1;
        }
        return count;
    }

    private static string ParentOf(string path) => path.LastIndexOf('/') is var at and >= 0 ? path[..at] : "";

    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    /// <summary>
    /// Takes away whatever of a restore is left in its folder: anything that couldn't be put in
    /// place, or all of it if the restore stopped. restic gives back read-only files and folders as
    /// they were, which deleting would otherwise refuse.
    /// </summary>
    public static void ForgetRestoreFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        PathPolicy.RejectLink(folder);
        Backup.BackupService.MakeDeletable(folder);
        Directory.Delete(folder, recursive: true);
    }
}
