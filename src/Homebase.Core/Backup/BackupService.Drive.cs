using System.Text.Json;
using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Backup;

public sealed partial class BackupService
{
    // On a snapshot made while the drive wasn't connected, so what's on it isn't in it; and on one made while everybody's
    // files weren't there. Neither is counted among the ones that are whole when older ones are forgotten.
    private const string DriveAwayTag = "drive-away";
    private const string FilesAwayTag = "files-away";
    private const string DriveFile = "drive.json";

    /// <summary>The drive that was added to this host, where there is one.</summary>
    public AddedDrive? Drive { get; init; }

    /// <summary>
    /// The added drive as a backup has it: what it was called, where everybody's folders on it were, and what each was called
    /// in its owner's files. Kept in the backup itself, since the host that opens it may never have had the drive.
    /// </summary>
    private sealed record BackedUpDrive(string Name, string Users, IReadOnlyDictionary<string, string> Folders)
    {
        public string FolderOf(string userId) => Folders.GetValueOrDefault(userId) ?? Name;
    }

    /// <summary>Where one account's files are in a snapshot, on both drives.</summary>
    private sealed record Held(BackupSnapshot Snapshot, string Main, string? DriveName, string? OnDrive)
    {
        /// <summary>Where something in My files is in the snapshot.</summary>
        public string Full(string relative)
        {
            if (relative.Length == 0) return Main;
            if (DriveName is null || !IsOnDrive(relative)) return $"{Main}/{relative}";
            return $"{OnDrive}{relative[DriveName.Length..]}";
        }

        /// <summary>Where something in the snapshot was in My files.</summary>
        public string Relative(string full) =>
            DriveName is not null && (full == OnDrive || full.StartsWith(OnDrive + "/", StringComparison.Ordinal))
                ? DriveName + full[OnDrive!.Length..]
                : full[(Main.Length + 1)..];

        public bool IsOnDrive(string relative) =>
            DriveName is not null && (relative == DriveName || relative.StartsWith(DriveName + "/", StringComparison.Ordinal));
    }

    /// <summary>
    /// Watches for the drive going away while a backup reads it. One that's back by the end had gone all the same, and what
    /// restic asked for meanwhile isn't in the backup.
    /// </summary>
    private sealed class DriveWatch : IAsyncDisposable
    {
        private readonly DriveRecord _drive;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task<bool> _watching;

        public DriveWatch(DriveRecord drive, TimeSpan every)
        {
            _drive = drive;
            _watching = Task.Run(async () =>
            {
                while (drive.Connected)
                {
                    try { await Task.Delay(every, _stop.Token); }
                    catch (OperationCanceledException) { return true; }
                }
                return false;
            });
        }

        public async Task<bool> StayedAsync()
        {
            await _stop.CancelAsync();
            return await _watching && _drive.Connected;
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _watching;
            _stop.Dispose();
        }
    }

    /// <summary>What everybody's folder on the drive was called in a backup for this account, or null when it had none in it.</summary>
    public async Task<string?> DriveInAsync(string snapshot, string userId, CancellationToken cancellationToken)
    {
        var restic = Open();
        var held = await AccountInAsync(restic, snapshot, userId, cancellationToken);
        if (held.OnDrive is null) return null;
        var listed = await restic.RunAsync(
            ["--no-lock", "ls", "--json", held.Snapshot.Id, Path.GetDirectoryName(held.OnDrive)!], _policy.OpenLimit, cancellationToken);
        if (!listed.Succeeded) throw Unreadable(listed, "read what's in the backup", _policy.OpenLimit);
        return Nodes(listed.Output).Any(node => node.IsDirectory && node.Path == held.OnDrive) ? held.DriveName : null;
    }

    /// <summary>Says in what's staged of the host what the drive is, for whoever opens the backup.</summary>
    private static void StageDrive(DriveRecord drive, IReadOnlyDictionary<string, string> names, string host)
    {
        var path = Path.Combine(host, DriveFile);
        File.WriteAllText(path, JsonSerializer.Serialize(new BackedUpDrive(drive.Name, drive.Users, names)));
        Private(path);
    }

    /// <summary>
    /// The drive as it was when a snapshot was made, or null when there was none. Only asked of a snapshot that says there was
    /// one: it has everybody's folders in two places, or was made while the drive was away.
    /// </summary>
    private async Task<BackedUpDrive?> DriveInAsync(Restic restic, BackupSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (!snapshot.Has(DriveAwayTag) && UsersIn(snapshot).Count() < 2) return null;
        var host = HostIn(snapshot) ?? throw new LibraryException("Uncloud couldn’t read what’s in that backup.", "unavailable");
        var read = await restic.RunAsync(["--no-lock", "dump", snapshot.Id, $"{host}/{DriveFile}"], _policy.OpenLimit, cancellationToken);
        if (!read.Succeeded) throw Unreadable(read, "read what's in the backup", _policy.OpenLimit);
        try
        {
            return JsonSerializer.Deserialize<BackedUpDrive>(string.Join('\n', read.Output)) is { Name.Length: > 0, Users.Length: > 0, Folders: not null } drive
                ? drive
                : throw new JsonException("The drive isn't described.");
        }
        catch (JsonException error)
        {
            _logger.LogWarning(error, "What backup {Snapshot} says of the added drive can't be read", snapshot.Id);
            throw new LibraryException("Uncloud couldn’t read what’s in that backup.", "unavailable");
        }
    }

    private static IEnumerable<string> UsersIn(BackupSnapshot snapshot) =>
        snapshot.Paths.Select(path => path.TrimEnd('/')).Where(path => Path.GetFileName(path) == UserPaths.UsersDirectory);

    /// <summary>Everybody's files on the main drive, which are the only ones in a snapshot without the added one.</summary>
    private static string? MainUsersIn(BackupSnapshot snapshot, BackedUpDrive? drive) =>
        UsersIn(snapshot).FirstOrDefault(path => path != drive?.Users);

    /// <summary>Where the host's own things were staged when a snapshot was made (StageHost).</summary>
    private static string? HostIn(BackupSnapshot snapshot) =>
        snapshot.Paths.Select(path => path.TrimEnd('/')).FirstOrDefault(path =>
            Path.GetFileName(path) == "host" && Path.GetFileName(Path.GetDirectoryName(path)) == "backup");

    /// <summary>
    /// The snapshot a backup of these places is made beside. restic takes the last one of the very same places, which there
    /// isn't when a drive has just been added or has gone, and would then read every file again.
    /// </summary>
    private async Task<string?> ParentAsync(Restic restic, IReadOnlyCollection<string> places, CancellationToken cancellationToken)
    {
        var snapshots = await SnapshotsAsync(restic, cancellationToken);
        return (snapshots.LastOrDefault(known => places.All(known.Paths.Contains)) ?? snapshots.LastOrDefault())?.Id;
    }

    /// <summary>
    /// Forgets the backups that something was missing from once they're older than any that's kept for its age. They're counted
    /// apart from the whole ones, so nothing newer of their own kind would ever push the last of them out.
    /// </summary>
    private async Task<ResticResult?> ForgetPartialAsync(Restic restic, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var old = (await SnapshotsAsync(restic, cancellationToken))
            .Where(known => (known.Has(DriveAwayTag) || known.Has(FilesAwayTag)) && known.Time < now.AddMonths(-_policy.KeepMonthly))
            .Select(known => known.Id).ToArray();
        return old.Length == 0 ? null : await restic.RunAsync(["forget", .. old], _policy.ForgetLimit, cancellationToken);
    }

    // ───────────────────────────── Rebuilding without the drive ─────────────────────────────

    /// <summary>The snapshot what was on the drive comes back from, and how much that is.</summary>
    private sealed record DriveToRebuild(BackedUpDrive Drive, BackupSnapshot Snapshot, long Files, long Bytes);

    /// <summary>
    /// What a rebuild brings back of the added drive: from the backup chosen, or when the drive was away that night, from the
    /// last before it that has it. Null when there was no drive, or no backup was made of it.
    /// </summary>
    private async Task<DriveToRebuild?> DriveToRebuildAsync(
        Restic restic, IReadOnlyList<BackupSnapshot> ours, BackupSnapshot chosen, CancellationToken cancellationToken)
    {
        if (await DriveInAsync(restic, chosen, cancellationToken) is not { } drive) return null;
        var from = ours.LastOrDefault(known => known.Time <= chosen.Time && UsersIn(known).Contains(drive.Users));
        if (from is null) return null;
        var listed = await restic.RunAsync(["--no-lock", "ls", "--json", "--recursive", from.Id, drive.Users], _policy.ForgetLimit, cancellationToken);
        if (!listed.Succeeded) throw Unreadable(listed, "measure the backup", _policy.ForgetLimit);
        var files = Nodes(listed.Output).Where(node => !node.IsDirectory).ToArray();
        return new DriveToRebuild(drive, from, files.Length, files.Sum(file => file.Size));
    }

    /// <summary>
    /// Puts what everybody had on the added drive among their other files, in an ordinary folder called what the drive's was:
    /// the host being rebuilt has no such drive. What they'd deleted there goes in Trash with the rest.
    /// </summary>
    private static string? PutBackDrive(BackedUpDrive drive, string restored, string? users, string target)
    {
        if (!Directory.Exists(restored)) return users;
        foreach (var theirs in new DirectoryInfo(restored).EnumerateDirectories().Where(folder => folder.LinkTarget is null).ToList())
        {
            if (users is null || !Directory.Exists(users)) users = Directory.CreateDirectory(Path.Combine(target, "users-from-backup")).FullName;
            var person = Path.Combine(users, theirs.Name);
            PathPolicy.RejectLink(person);
            PrivateFolder(person);
            var hidden = Path.Combine(theirs.FullName, ".homebase");
            var bin = new DirectoryInfo(Path.Combine(hidden, "bin"));
            if (bin.Exists && bin.LinkTarget is null && new FileInfo(hidden).LinkTarget is null)
            {
                var own = Path.Combine(person, ".homebase");
                PathPolicy.RejectLink(own);
                PrivateFolder(own);
                var into = Path.Combine(own, "bin");
                PathPolicy.RejectLink(into);
                PrivateFolder(into);
                // What each was is written in a file beside it.
                foreach (var deleted in bin.EnumerateFileSystemInfos().Where(entry => entry.LinkTarget is null).ToList())
                {
                    var to = Path.Combine(into, deleted.Name);
                    // Each is named by chance, so one that's there came back on a go that didn't finish.
                    if (deleted is not DirectoryInfo) File.Move(deleted.FullName, to, overwrite: true);
                    else
                    {
                        if (Directory.Exists(to)) Clear(to);
                        MoveRestored(deleted.FullName, to);
                    }
                }
            }
            if (Directory.Exists(hidden)) Clear(hidden);
            // Nothing of theirs has that name in the backup, where the link had it.
            var place = Path.Combine(person, drive.FolderOf(theirs.Name));
            if (Directory.Exists(place) && new FileInfo(place).LinkTarget is null) Clear(place);
            MoveRestored(theirs.FullName, place);
        }
        return users;
    }

    /// <summary>
    /// A folder can't be moved to another while it can't be written in, which restic gives back as it was. It's as it was again
    /// once it's there.
    /// </summary>
    private static void MoveRestored(string from, string to)
    {
        if (OperatingSystem.IsWindows()) { Directory.Move(from, to); return; }
        var mode = File.GetUnixFileMode(from);
        File.SetUnixFileMode(from, mode | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Move(from, to);
        File.SetUnixFileMode(to, mode);
    }
}
