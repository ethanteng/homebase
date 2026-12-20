using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Backup;

/// <summary>
/// How the last check of the backup went: what was restored from it, and how that compared with
/// what's here. Only counts, never names: what's in everybody's files isn't the administrator's to
/// read, and checking the backup mustn't make it so.
/// </summary>
public sealed record BackupCheck
{
    public bool Running { get; init; }
    public DateTimeOffset? Started { get; init; }
    public DateTimeOffset? Finished { get; init; }
    /// <summary>Whether everything restored came back as it was. Null when there was nothing to check.</summary>
    public bool? Passed { get; init; }
    /// <summary>What happened, for a person, when there's anything to say.</summary>
    public string? Message { get; init; }
    public string? Snapshot { get; init; }
    public DateTimeOffset? SnapshotTime { get; init; }
    /// <summary>Everybody's files in the backup, and how many of them this check restored.</summary>
    public long? FilesInBackup { get; init; }
    public long? BytesInBackup { get; init; }
    public long? Files { get; init; }
    public long? Bytes { get; init; }
    /// <summary>Whether only a sample was restored, the backup being bigger than a check restores.</summary>
    public bool Sampled { get; init; }
    /// <summary>Restored, and the same byte for byte as the file here.</summary>
    public long? Matched { get; init; }
    /// <summary>Changed here since the backup, so there's nothing the same to compare with.</summary>
    public long? ChangedSince { get; init; }
    /// <summary>Gone from here since the backup.</summary>
    public long? GoneSince { get; init; }
    /// <summary>Restored, but not the same as a file here that hasn't changed since: the backup is wrong.</summary>
    public long? Mismatched { get; init; }
    /// <summary>In the backup, asked for, and not restored.</summary>
    public long? Missing { get; init; }
    /// <summary>Whether host.key came back as it is: a host rebuilt from the backup needs it to open its secrets.</summary>
    public bool? HostKeyMatched { get; init; }
}

public sealed partial class BackupService
{
    private const string CheckKey = "backup_check";
    private readonly SemaphoreSlim _checking = new(1, 1);
    private volatile bool _checkRunning;

    /// <summary>One file in a snapshot, as restic lists it.</summary>
    private sealed record SnapshotFile(string Path, long Size, DateTimeOffset Modified);

    public BackupCheck LastCheck => LoadCheck() with { Running = _checkRunning };

    /// <summary>Starts a check in the background unless one is running. Says whether it started one.</summary>
    public bool TryStartCheck(CancellationToken stopping)
    {
        if (!IsConfigured || !_checking.Wait(0)) return false;
        _checkRunning = true;
        _ = CheckInBackground(stopping);
        return true;
    }

    /// <summary>Checks the backup now and waits for it, unless a check is running already, which isn't waited for.</summary>
    public Task<BackupCheck> CheckAsync(CancellationToken cancellationToken) =>
        IsConfigured && _checking.Wait(0) ? CheckHeldAsync(cancellationToken) : Task.FromResult(LastCheck);

    private async Task CheckInBackground(CancellationToken stopping)
    {
        try { await CheckHeldAsync(stopping); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            _logger.LogError(error, "The backup check stopped with something unexpected");
        }
    }

    private async Task<BackupCheck> CheckHeldAsync(CancellationToken cancellationToken)
    {
        _checkRunning = true;
        try
        {
            var started = _time.GetUtcNow();
            BackupCheck result;
            try { result = await RunCheckAsync(started, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                result = new BackupCheck { Started = started, Passed = false, Message = "Uncloud was stopped during the check." };
            }
            catch (Win32Exception error)
            {
                _logger.LogWarning(error, "restic couldn't be started");
                result = new BackupCheck { Started = started, Passed = false, Message = $"Uncloud couldn't start restic ({_binary})." };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException or JsonException)
            {
                // What went wrong can name somebody's file, and the answer is counts only.
                _logger.LogWarning(error, "The backup couldn't be checked");
                result = new BackupCheck { Started = started, Passed = false, Message = "Uncloud couldn't finish checking the backup. Uncloud's log says why." };
            }
            result = result with { Finished = _time.GetUtcNow() };
            SaveCheck(result);
            _logger.LogInformation("Backup check finished: {Passed}. {Matched} matched, {Mismatched} different, {Missing} missing",
                result.Passed, result.Matched, result.Mismatched, result.Missing);
            return result;
        }
        finally
        {
            _checkRunning = false;
            _checking.Release();
        }
    }

    /// <summary>
    /// Restores the newest backup, or a sample of it, somewhere of its own, and compares what comes
    /// back with what's here, byte for byte. What's restored is taken away again however it ends.
    /// </summary>
    private async Task<BackupCheck> RunCheckAsync(DateTimeOffset started, CancellationToken cancellationToken)
    {
        var restic = Open();
        var scratch = Path.Combine(_directory, "check");
        var patterns = Path.Combine(_directory, "check-include.txt");
        try
        {
            BackupCheck result;
            List<SnapshotFile> chosen;
            SnapshotFile? hostKey;
            // Held from choosing which backup to restore until it's restored, as a restore is: a
            // backup finishing meanwhile forgets older backups and prunes, and either could take
            // away what this is reading, which would then look like a backup that can't be restored.
            await _maintenance.WaitAsync(cancellationToken);
            try
            {
                var nothing = new BackupCheck { Started = started, Message = "There's no backup to check yet." };
                var opened = await restic.RunAsync(["--no-lock", "cat", "config"], _policy.OpenLimit, cancellationToken);
                if (opened.NoRepository)
                {
                    if (!HasBackedUpTo(restic.Repository)) return nothing;
                    InvalidateMissingRepository(restic.Repository);
                    return new BackupCheck { Started = started, Passed = false, Message = Missing };
                }
                if (!opened.Succeeded) return Failed(started, opened, "open the backup", _policy.OpenLimit);
                var snapshots = await SnapshotsAsync(restic, cancellationToken);
                if (snapshots.Count == 0) return nothing;
                var snapshot = snapshots[^1];

                var listed = await restic.RunAsync(["--no-lock", "ls", "--json", snapshot.Id], _policy.ForgetLimit, cancellationToken);
                if (!listed.Succeeded) return Failed(started, listed, "read what's in the backup", _policy.ForgetLimit);
                var files = SnapshotFiles(listed.Output);
                var staged = Path.Combine(_directory, "host");
                hostKey = files.FirstOrDefault(file => file.Path == Path.Combine(staged, "host.key"));
                var everyone = files.Where(file => !Under(file.Path, staged)).ToList();
                var total = everyone.Sum(file => file.Size);
                var whole = everyone.Count <= _policy.CheckFiles && total <= _policy.CheckBytes;
                chosen = whole ? everyone : Sample(everyone);
                result = new BackupCheck
                {
                    Started = started, Snapshot = snapshot.Id, SnapshotTime = snapshot.Time,
                    FilesInBackup = everyone.Count, BytesInBackup = total,
                    Files = chosen.Count, Bytes = chosen.Sum(file => file.Size), Sampled = !whole
                };

                Clear(scratch);
                Directory.CreateDirectory(scratch);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                // Room for all of it, and a little over: a check mustn't be what fills the drive.
                var needed = (whole ? files.Sum(file => file.Size) : result.Bytes!.Value + (hostKey?.Size ?? 0)) + 64L * 1024 * 1024;
                if (new DriveInfo(Path.GetPathRoot(scratch)!).AvailableFreeSpace < needed)
                    return result with { Passed = false, Message = "There isn't room on this computer to restore what the check needs. Free some space, then try again." };

                List<string> arguments = ["--no-lock", "restore", snapshot.Id, "--target", scratch];
                if (!whole)
                {
                    var asked = hostKey is null ? chosen : chosen.Append(hostKey);
                    File.WriteAllLines(patterns, asked.Select(file => Pattern(file.Path)));
                    arguments.AddRange(["--include-file", patterns]);
                }
                var restored = await restic.RunAsync(arguments, _policy.RestoreLimit, cancellationToken);
                if (!restored.Succeeded)
                    return Failed(started, restored, "restore from the backup", _policy.RestoreLimit) with
                    {
                        Snapshot = result.Snapshot, SnapshotTime = result.SnapshotTime
                    };
            }
            finally
            {
                _maintenance.Release();
                if (File.Exists(patterns)) File.Delete(patterns);
            }

            long matched = 0, changed = 0, gone = 0, mismatched = 0, missing = 0;
            foreach (var file in chosen)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var back = Restored(scratch, file.Path);
                var here = new FileInfo(file.Path);
                try
                {
                    if (!File.Exists(back))
                    {
                        missing++;
                        _logger.LogWarning("The backup check didn't get back {Path}", file.Path);
                    }
                    else if (!here.Exists) gone++;
                    else if (!SameAsBackedUp(here, file.Size, file.Modified)) changed++;
                    else if (await SameAsync(back, here.FullName, cancellationToken)) matched++;
                    else
                    {
                        mismatched++;
                        _logger.LogWarning("The backup check got back {Path} different from the file here, which hasn't changed since", file.Path);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Gone or unreadable here partway through: nothing the same to compare with.
                    if (File.Exists(file.Path)) changed++;
                    else gone++;
                    _logger.LogInformation(error, "The backup check couldn't compare {Path}", file.Path);
                }
            }
            bool? keyMatched = hostKey is null ? null
                : File.Exists(Path.Combine(_configDirectory, "host.key")) && File.Exists(Restored(scratch, hostKey.Path))
                  && await SameAsync(Restored(scratch, hostKey.Path), Path.Combine(_configDirectory, "host.key"), cancellationToken);

            result = result with
            {
                Matched = matched, ChangedSince = changed, GoneSince = gone, Mismatched = mismatched, Missing = missing,
                HostKeyMatched = keyMatched,
                Passed = mismatched == 0 && missing == 0 && keyMatched != false
            };
            return keyMatched == false
                ? result with { Message = "The backup's copy of host.key doesn't match this one, so an Uncloud rebuilt from this backup couldn't unlock its saved passwords and connections." }
                : result;
        }
        finally
        {
            Clear(scratch);
        }
    }

    /// <summary>
    /// A check restic couldn't finish. What restic said can name somebody's file, and a check's
    /// answer is counts, never names, so that goes to the log and the answer says only what was
    /// being done, or that the storage was too slow or said no.
    /// </summary>
    private BackupCheck Failed(DateTimeOffset started, ResticResult result, string doing, TimeSpan limit)
    {
        _logger.LogWarning("restic couldn't {Doing} for the check (exit {Code}{TimedOut}): {Said}",
            doing, result.ExitCode, result.TimedOut ? ", timed out" : "", result.Said(5));
        return new BackupCheck
        {
            Started = started,
            Passed = false,
            Message = result.TimedOut || result.Refused
                ? Explain(result, doing, limit)
                : $"Uncloud couldn't {doing}. Uncloud's log says why."
        };
    }

    /// <summary>
    /// Files the check can ask for by name, at random, within the policy. A name restic would read
    /// as something else in a pattern file isn't asked for: one with a $ in it is taken for a variable.
    /// </summary>
    private List<SnapshotFile> Sample(List<SnapshotFile> files)
    {
        var candidates = files.Where(file => Askable(file.Path)).ToArray();
        RandomNumberGenerator.Shuffle(candidates.AsSpan());
        var chosen = new List<SnapshotFile>();
        long bytes = 0;
        foreach (var file in candidates)
        {
            if (chosen.Count >= _policy.CheckFiles) break;
            if (bytes + file.Size > _policy.CheckBytes) continue;
            chosen.Add(file);
            bytes += file.Size;
        }
        return chosen;
    }

    private static bool Askable(string path) =>
        !path.Contains('$') && !path.Contains('\n') && !path.Contains('\r') && path == path.Trim();

    /// <summary>A path as a restic pattern that matches it and nothing else.</summary>
    private static string Pattern(string path) => Regex.Replace(path, @"[\\*?\[]", @"\$0");

    /// <summary>Where restic puts a backed-up path when restoring into <paramref name="target"/>: the whole path, beneath it.</summary>
    private static string Restored(string target, string path) => Path.Combine(target, path.TrimStart('/'));

    private static bool Under(string path, string folder) =>
        path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal);

    private static List<SnapshotFile> SnapshotFiles(IReadOnlyList<string> lines) =>
        Nodes(lines).Where(node => !node.IsDirectory).Select(node => new SnapshotFile(node.Path, node.Size, node.Modified)).ToList();

    /// <summary>restic's times carry nanoseconds, two places more than .NET reads.</summary>
    private static DateTimeOffset Time(string text) =>
        DateTimeOffset.Parse(Regex.Replace(text, @"(\.\d{7})\d+", "$1"), CultureInfo.InvariantCulture);

    private static async Task<bool> SameAsync(string one, string other, CancellationToken cancellationToken)
    {
        if (new FileInfo(one).Length != new FileInfo(other).Length) return false;
        await using var first = File.OpenRead(one);
        await using var second = File.OpenRead(other);
        var a = await SHA256.HashDataAsync(first, cancellationToken);
        var b = await SHA256.HashDataAsync(second, cancellationToken);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static void Clear(string folder)
    {
        if (!Directory.Exists(folder)) return;
        MakeDeletable(folder);
        Directory.Delete(folder, recursive: true);
    }

    /// <summary>
    /// restic restores files and folders as they were, read-only ones included, which deleting
    /// would refuse. Links are passed by rather than followed: restic restores a link as a link,
    /// and following one would change whatever it points at, wherever that is.
    /// </summary>
    internal static void MakeDeletable(string folder)
    {
        var walk = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        if (!OperatingSystem.IsWindows())
            foreach (var directory in Directory.EnumerateDirectories(folder, "*", walk))
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var file in Directory.EnumerateFiles(folder, "*", walk))
            File.SetAttributes(file, FileAttributes.Normal);
    }

    private BackupCheck LoadCheck()
    {
        var saved = _database.Setting(CheckKey);
        if (saved is null) return new BackupCheck();
        try { return JsonSerializer.Deserialize<BackupCheck>(saved, Json) ?? new BackupCheck(); }
        catch (JsonException) { return new BackupCheck(); }
    }

    private void SaveCheck(BackupCheck check) =>
        _database.SetSetting(CheckKey, JsonSerializer.Serialize(check with { Running = false }, Json));
}
