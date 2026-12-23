using Homebase.Core.Files;
using Homebase.Core.Mail;
using System.Text.Json;
using System.Text.Json.Serialization;
using Homebase.Core.Accounts;
using Homebase.Core.Providers;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Backup;

public enum BackupOutcome
{
    /// <summary>Everything was backed up.</summary>
    Succeeded,
    /// <summary>A backup was made, but some files couldn't be read and aren't in it.</summary>
    Partial,
    /// <summary>The storage said no. Why isn't known here: full, or a key that no longer works.</summary>
    Refused,
    /// <summary>restic was stopped at its time limit.</summary>
    TimedOut,
    Failed
}

/// <summary>How the host's backups stand: the last run, and the last one that worked.</summary>
public sealed record BackupStatus
{
    public bool Configured { get; init; }
    public bool Running { get; init; }
    public DateTimeOffset? LastStarted { get; init; }
    public DateTimeOffset? LastFinished { get; init; }
    public BackupOutcome? LastOutcome { get; init; }
    /// <summary>What happened, for a person, when there's anything to say.</summary>
    public string? Message { get; init; }
    public DateTimeOffset? LastSucceeded { get; init; }
    /// <summary>
    /// When the last backup that read every file started: anything saved before then is in it. A backup that couldn't
    /// read some files (Partial) leaves this as it was. Mail is taken off a provider's server only once it's in one.
    /// </summary>
    public DateTimeOffset? LastComplete { get; init; }
    /// <summary>Which storage that backup went to, as a fingerprint of its address, so one somewhere else doesn't count.</summary>
    public string? CompleteIn { get; init; }
    /// <summary>The snapshot the last successful run made.</summary>
    public string? Snapshot { get; init; }
    public long? FilesNew { get; init; }
    public long? FilesChanged { get; init; }
    /// <summary>What the last run added to the storage, after deduplication and compression.</summary>
    public long? BytesAdded { get; init; }
    public long? TotalFiles { get; init; }
    public long? TotalBytes { get; init; }
    public DateTimeOffset? LastPruned { get; init; }
}

/// <summary>One snapshot in the backup.</summary>
public sealed record BackupSnapshot(string Id, DateTimeOffset Time, IReadOnlyList<string> Paths, IReadOnlyList<string>? Tags = null)
{
    internal bool Has(string tag) => Tags?.Contains(tag) == true;
}

/// <summary>How much is kept, how often it's tidied, and how long each step may take.</summary>
public sealed record BackupPolicy
{
    public int KeepDaily { get; init; } = 7;
    public int KeepWeekly { get; init; } = 4;
    public int KeepMonthly { get; init; } = 12;
    /// <summary>
    /// Pruning rewrites part of the repository, and under object lock every object it rewrites
    /// stays behind, locked and billed. So it's rare, and restic's own tolerance of unused space
    /// (5%) is left alone rather than forcing rewrites.
    /// </summary>
    public TimeSpan PruneEvery { get; init; } = TimeSpan.FromDays(7);
    /// <summary>How often the added drive is looked for while it's being backed up. One that's pulled out and put back is away for longer.</summary>
    public TimeSpan DriveLooks { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>Opening the repository, unlocking it, making it. Short, so a store that keeps restic retrying is noticed.</summary>
    public TimeSpan OpenLimit { get; init; } = TimeSpan.FromMinutes(2);
    /// <summary>A first backup of a big library over a slow connection takes hours; restic carries on from where a stopped one got to.</summary>
    public TimeSpan BackupLimit { get; init; } = TimeSpan.FromHours(12);
    public TimeSpan ForgetLimit { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan PruneLimit { get; init; } = TimeSpan.FromHours(2);
    public TimeSpan RestoreLimit { get; init; } = TimeSpan.FromHours(12);
    /// <summary>
    /// A rebuild restores all of a household's backup over a home connection, which for a big library
    /// is days. Tried again, it carries on from what has come back already.
    /// </summary>
    public TimeSpan RebuildLimit { get; init; } = TimeSpan.FromDays(4);
    /// <summary>
    /// How much a check of the backup restores and compares. A backup within both is restored whole;
    /// a bigger one is checked by a random sample within them, a different one each time.
    /// </summary>
    public int CheckFiles { get; init; } = 2_000;
    public long CheckBytes { get; init; } = 2L * 1024 * 1024 * 1024;
}

/// <summary>
/// Backs the host up with restic: everybody's files, and a consistent copy of what makes the host
/// itself (the control database and host.key), into the repository it's given. One backup runs at
/// a time; asking for another while one runs gets the one that's running.
/// </summary>
/// <remarks>
/// Where backups go is asked for each time, since a host that joins Uncloud Backup gets somewhere
/// while it runs. Without anywhere, nothing here does anything.
/// </remarks>
public sealed partial class BackupService
{
    // restic picks the snapshot a backup builds on by host and paths. A fixed name keeps that working
    // when the computer is renamed, and the tag tells these from anything else in the repository.
    internal const string HostName = "uncloud";
    internal const string Tag = "uncloud";
    private const string StatusKey = "backup_status";
    // Every storage this host has had a backup in, as fingerprints of their addresses: what tells a backup that has
    // gone missing from one not made yet. All of them, since backups can be sent somewhere else and back again. Kept
    // apart from the status, so a run that's stopped doesn't lose it.
    private const string RepositoriesKey = "backup_repositories";
    private const string Missing =
        "The backups already made are missing from the storage. Uncloud hasn't started over, because they may still "
        + "be recoverable. Email hello@uncloud.life for help.";

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly ControlDatabase _database;
    private readonly HostService _host;
    private readonly string _configDirectory;
    private readonly string _directory;
    private readonly Func<BackupTarget?> _target;
    private readonly string _binary;
    private readonly BackupPolicy _policy;
    private readonly ILogger<BackupService> _logger;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // A restore takes no lock in the repository, so restic can't keep a prune from rewriting what it's
    // reading. On this host, this does: forgetting and pruning wait for a restore, and a restore for
    // them. A backup adding to the repository needs neither, and goes on beside a restore.
    private readonly SemaphoreSlim _maintenance = new(1, 1);
    private readonly Lock _repositories = new();
    // A check may find the repository missing while a backup is still running. Keep that
    // observation through the backup's final status write, even if restic reported success.
    private readonly Lock _status = new();
    private readonly HashSet<string> _missingDuringBackup = [];
    private volatile bool _running;

    public BackupService(
        ControlDatabase database, HostService host, string configDirectory, BackupTarget? target, string resticBinary,
        BackupPolicy policy, ILogger<BackupService> logger, TimeProvider? time = null)
        : this(database, host, configDirectory, () => target, resticBinary, policy, logger, time)
    {
    }

    public BackupService(
        ControlDatabase database, HostService host, string configDirectory, Func<BackupTarget?> target, string resticBinary,
        BackupPolicy policy, ILogger<BackupService> logger, TimeProvider? time = null)
    {
        _database = database;
        _host = host;
        _configDirectory = configDirectory;
        _directory = Path.Combine(configDirectory, "backup");
        _target = target;
        _binary = resticBinary;
        _policy = policy;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public bool IsConfigured => _target() is not null;

    /// <summary>Holds back deleting the chat's attachments while a backup reads them, where the host has a chat.</summary>
    public Chat.ChatDeletions? ChatDeletions { get; init; }

    public BackupStatus Status => Load() with { Configured = IsConfigured, Running = _running };

    /// <summary>
    /// The backups as taking mail off a provider's server needs them: whether they're on, and when the last backup
    /// that read every file started, if it went where backups go now. One made somewhere else doesn't count: that
    /// storage may be gone.
    /// </summary>
    public MailBackups ForMail()
    {
        var on = IsConfigured;
        var status = Load();
        var here = on && status.CompleteIn is { } where && where == Fingerprint(_target()?.Repository);
        return new MailBackups(on, here ? status.LastComplete : null);
    }

    private static string? Fingerprint(string? repository) => repository is null
        ? null
        : Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(repository)))[..16];

    /// <summary>
    /// Whether this host has had a backup in this storage. Older versions kept only the storage of the last
    /// complete backup. If they made only partial backups, their location is unknown, so missing storage
    /// cannot safely be initialized until a repository has been identified.
    /// </summary>
    private bool HasBackedUpTo(string repository)
    {
        var status = Load();
        var known = Repositories(status);
        return known.Contains(Fingerprint(repository)!) ||
            (known.Count == 0 && (status.LastSucceeded is not null || status.Snapshot is not null));
    }

    private void RememberRepository(string repository)
    {
        // A kit can be tried while a backup is starting, and neither may lose what the other adds.
        lock (_repositories)
        {
            var known = Repositories(Load());
            known.Add(Fingerprint(repository)!);
            // Saved even when it's not new: it may have been known only from the status, which moves on.
            _database.SetSetting(RepositoriesKey, string.Join(' ', known));
        }
    }

    private HashSet<string> Repositories(BackupStatus status)
    {
        HashSet<string> known = [.. (_database.Setting(RepositoriesKey) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        if (status.CompleteIn is { } complete) known.Add(complete);
        return known;
    }

    private static BackupStatus WithoutCompleteIn(BackupStatus status, string fingerprint) =>
        status.CompleteIn == fingerprint ? status with { LastComplete = null, CompleteIn = null } : status;

    private void InvalidateMissingRepository(string repository)
    {
        RememberRepository(repository);
        var fingerprint = Fingerprint(repository)!;
        lock (_status)
        {
            _missingDuringBackup.Add(fingerprint);
            var status = Load();
            Save(WithoutCompleteIn(status, fingerprint));
        }
    }

    /// <summary>Starts a backup in the background unless one is running. Says whether it started one.</summary>
    public bool TryStart(CancellationToken stopping)
    {
        if (!IsConfigured || !_gate.Wait(0)) return false;
        // Said before returning, so whoever asked sees it running straight away.
        _running = true;
        _ = InBackground(stopping);
        return true;
    }

    private async Task InBackground(CancellationToken stopping)
    {
        // Nobody waits on this, so nothing it throws would be heard any other way.
        try { await RunHeldAsync(stopping); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            _logger.LogError(error, "The backup stopped with something unexpected");
        }
    }

    /// <summary>Backs up now and waits for it, unless one is running already, which isn't waited for.</summary>
    public Task<BackupStatus> RunAsync(CancellationToken cancellationToken) =>
        IsConfigured && _gate.Wait(0) ? RunHeldAsync(cancellationToken) : Task.FromResult(Status);

    /// <summary>
    /// This Uncloud's snapshots in the backup, oldest first, and nobody else's that may share the
    /// repository. Read without a lock, so a read-only account still answers.
    /// </summary>
    public Task<IReadOnlyList<BackupSnapshot>> SnapshotsAsync(CancellationToken cancellationToken) =>
        SnapshotsAsync(Open(), cancellationToken);

    private async Task<IReadOnlyList<BackupSnapshot>> SnapshotsAsync(Restic restic, CancellationToken cancellationToken)
    {
        var result = await restic.RunAsync(
            ["--no-lock", "snapshots", "--json", "--host", HostName, "--tag", Tag], _policy.OpenLimit, cancellationToken);
        if (!result.Succeeded) throw new LibraryException(Explain(result, "list the backups", _policy.OpenLimit), "backup");
        using var document = JsonDocument.Parse(string.Join('\n', result.Output));
        return document.RootElement.EnumerateArray()
            .Select(snapshot => new BackupSnapshot(
                snapshot.GetProperty("id").GetString()!,
                snapshot.GetProperty("time").GetDateTimeOffset(),
                snapshot.GetProperty("paths").EnumerateArray().Select(path => path.GetString()!).ToArray(),
                snapshot.TryGetProperty("tags", out var tags) ? tags.EnumerateArray().Select(tag => tag.GetString()!).ToArray() : null))
            .OrderBy(snapshot => snapshot.Time)
            .ToArray();
    }

    /// <summary>
    /// Restores <paramref name="snapshot"/>, or only the paths in <paramref name="include"/>, into
    /// <paramref name="target"/>, beneath which restic recreates each backed-up path in full. Without a
    /// lock: taking one is a write, and an account that's read-only refuses it.
    /// </summary>
    public async Task RestoreAsync(string snapshot, string target, IReadOnlyList<string>? include, CancellationToken cancellationToken)
    {
        var restic = Open();
        await _maintenance.WaitAsync(cancellationToken);
        try
        {
            // Only one of this Uncloud's own, named in full or by an unambiguous prefix of at least
            // the eight characters restic shows: never another client's that shares the repository.
            var ours = (await SnapshotsAsync(restic, cancellationToken))
                .Where(known => known.Id == snapshot || (snapshot.Length >= 8 && known.Id.StartsWith(snapshot, StringComparison.Ordinal)))
                .ToList();
            if (ours.Count != 1)
                throw new LibraryException("That isn't one of this Uncloud's backups.", "backup_snapshot");
            List<string> arguments = ["--no-lock", "restore", ours[0].Id, "--target", target];
            // Each is a pattern to restic, so a name with [ or * in it is escaped to mean only itself.
            foreach (var path in include ?? []) arguments.AddRange(["--include", Pattern(path)]);
            var result = await restic.RunAsync(arguments, _policy.RestoreLimit, cancellationToken);
            if (!result.Succeeded) throw new LibraryException(Explain(result, "restore from the backup", _policy.RestoreLimit), "backup");
        }
        finally
        {
            _maintenance.Release();
        }
    }

    private async Task<BackupStatus> RunHeldAsync(CancellationToken cancellationToken)
    {
        _running = true;
        try
        {
            var started = _time.GetUtcNow();
            BackupStatus previous;
            lock (_status)
            {
                _missingDuringBackup.Clear();
                previous = Load();
                Save(previous with { LastStarted = started });
            }
            _logger.LogInformation("Backing up to {Repository}", _target()?.Repository);
            BackupStatus finished;
            try { finished = await BackUpAsync(previous with { LastStarted = started }, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                finished = previous with
                {
                    LastStarted = started, LastOutcome = BackupOutcome.Failed,
                    Message = "Uncloud was stopped during the backup. The next backup picks up where this one left off."
                };
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                _logger.LogWarning(error, "restic couldn't be started");
                finished = previous with
                {
                    LastStarted = started, LastOutcome = BackupOutcome.Failed,
                    Message = _binary == "restic"
                        ? "This build of Uncloud doesn't include restic, and there isn't one installed. Run scripts/fetch-restic.sh."
                        : $"Uncloud couldn't start restic ({_binary})."
                };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException or LibraryException)
            {
                _logger.LogWarning(error, "The backup couldn't be made");
                finished = previous with { LastStarted = started, LastOutcome = BackupOutcome.Failed, Message = error.Message };
            }
            finished = finished with { LastFinished = _time.GetUtcNow() };
            lock (_status)
            {
                if (finished.CompleteIn is { } complete && _missingDuringBackup.Contains(complete))
                    finished = WithoutCompleteIn(finished, complete);
                Save(finished);
            }
            _logger.LogInformation("Backup finished: {Outcome}. {Message}", finished.LastOutcome, finished.Message);
            return Status;
        }
        finally
        {
            _running = false;
            _gate.Release();
        }
    }

    private async Task<BackupStatus> BackUpAsync(BackupStatus status, CancellationToken cancellationToken)
    {
        if (_host.RootPath is not { } root)
            return status with { LastOutcome = BackupOutcome.Failed, Message = "There's nothing to back up yet: this Uncloud has no folder." };
        var restic = Open();

        // A lock left by a backup that was stopped would hold up this one. unlock only takes away
        // locks that are stale, so it's safe to ask every time.
        var unlocked = await restic.RunAsync(["unlock"], _policy.OpenLimit, cancellationToken);
        if (!unlocked.Succeeded && !unlocked.NoRepository) return Failure(status, unlocked, "open the backup", _policy.OpenLimit);

        var opened = await restic.RunAsync(["cat", "config"], _policy.OpenLimit, cancellationToken);
        if (opened.NoRepository)
        {
            // Storage that has had this host's backup in it and now shows none has been wiped, or had everything in
            // it hidden. A new backup over it would look like success while the old versions behind it expired.
            if (HasBackedUpTo(restic.Repository))
            {
                _logger.LogError("The backup repository at {Repository} is missing, so nothing was backed up", restic.Repository);
                // Nothing counts as backed up there any more, so no mail is taken off a provider's server on the
                // strength of a backup that's gone. That forgets where it was, so it's noted here first.
                RememberRepository(restic.Repository);
                return WithoutCompleteIn(status, Fingerprint(restic.Repository)!) with { LastOutcome = BackupOutcome.Failed, Message = Missing };
            }
            var begun = await restic.RunAsync(["init"], _policy.OpenLimit, cancellationToken);
            if (!begun.Succeeded) return Failure(status, begun, "make the backup", _policy.OpenLimit);
            _logger.LogInformation("Made a new backup repository at {Repository}", restic.Repository);
        }
        else if (!opened.Succeeded)
        {
            return Failure(status, opened, "open the backup", _policy.OpenLimit);
        }
        RememberRepository(restic.Repository);

        // The added drive, which nobody may be able to read tonight. What's on it is then left out, and said to be, rather
        // than an empty place where it was being backed up as if everything had been deleted.
        if (Drive?.Current is not { } drive) return await TidiedAsync(await BackUpAsync(restic, root, status, null, withDrive: false, cancellationToken));
        if (!drive.Connected) return await TidiedAsync(await BackUpAsync(restic, root, status, drive, withDrive: false, cancellationToken));
        BackupStatus made;
        bool stayed;
        await using (var watch = new DriveWatch(drive, _policy.DriveLooks))
        {
            made = await BackUpAsync(restic, root, status, drive, withDrive: true, cancellationToken);
            stayed = await watch.StayedAsync();
        }
        if (stayed || !Made(made)) return await TidiedAsync(made);
        // It went while it was being read, so the backup has some of what's on it and not the rest. That isn't one to keep.
        _logger.LogWarning("The added drive went away during the backup, so it's made again without it");
        if (made.Snapshot is { } broken)
        {
            await _maintenance.WaitAsync(cancellationToken);
            try
            {
                var forgotten = await restic.RunAsync(["forget", broken], _policy.ForgetLimit, cancellationToken);
                if (!forgotten.Succeeded) return Failure(status, forgotten, "take back a backup the drive went away from", _policy.ForgetLimit);
            }
            finally { _maintenance.Release(); }
        }
        return await TidiedAsync(await BackUpAsync(restic, root, status, drive, withDrive: false, cancellationToken));

        // Only once it's known that the backup is one to keep: until then it would count as the day's, and a good one from
        // earlier that day would be forgotten for it.
        async Task<BackupStatus> TidiedAsync(BackupStatus backedUp)
        {
            if (!Made(backedUp)) return backedUp;
            await _maintenance.WaitAsync(cancellationToken);
            try { return await TidyAsync(restic, backedUp, backedUp.LastSucceeded!.Value, cancellationToken); }
            finally { _maintenance.Release(); }
        }
    }

    private static bool Made(BackupStatus status) => status.LastOutcome is BackupOutcome.Succeeded or BackupOutcome.Partial;

    /// <summary>Makes one backup, and leaves older ones as they are.</summary>
    private async Task<BackupStatus> BackUpAsync(
        Restic restic, string root, BackupStatus status, DriveRecord? drive, bool withDrive, CancellationToken cancellationToken)
    {
        var host = StageHost();
        var now = _time.GetUtcNow();
        List<string> arguments =
        [
            "backup", "--json", "--host", HostName, "--tag", Tag,
            // Stamped with the same clock as the status, which restic reads as local time.
            "--time", now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            // What's rebuilt from the files themselves, and uploads still arriving, which are
            // either finished into place by the next backup or thrown away.
            "--exclude", "**/.homebase/index.db", "--exclude", "**/.homebase/index.db-*",
            "--exclude", $"**/.homebase/{FilesIndex.FileName}", "--exclude", $"**/.homebase/{FilesIndex.FileName}-*",
            "--exclude", "**/.homebase/uploads", "--exclude", $"**/.homebase/{PhotoPreviews.FolderName}",
            // A zip unpacked from inside an export, made again from the zip the person added.
            "--exclude", $"**/.homebase/{ExportSource.UnpackedDirectory}",
            // What's being restored from a backup into somebody's folder, on its way into place.
            "--exclude", "**/.homebase/restoring",
            // A copy on its way to the other drive, whose original is still where it was.
            "--exclude", "**/.homebase/move.*.tmp",
            // The mail index is rebuilt from the messages beside it (docs/mail.md); a message still arriving is
            // downloaded again.
            "--exclude", $"**/{MailStore.DirectoryName}/{MailStore.IndexName}", "--exclude", $"**/{MailStore.DirectoryName}/{MailStore.IndexName}-*",
            "--exclude", $"**/{MailStore.DirectoryName}/*/messages/*.part",
            // Everybody's calendars are staged as consistent copies below, as the chat's database is.
            "--exclude", $"**/{Calendar.CalendarStore.DirectoryName}/{Calendar.CalendarStore.DatabaseName}",
            "--exclude", $"**/{Calendar.CalendarStore.DirectoryName}/{Calendar.CalendarStore.DatabaseName}-*"
        ];
        // The chat's attachments as they are, and its database as a consistent copy staged with the host's own, since
        // somebody may be writing at any moment (docs/chat.md, Where it's kept). Attachments on their way are left out.
        var chat = Path.Combine(root, Chat.ChatStore.DirectoryName);
        var hasChat = Directory.Exists(chat) && new FileInfo(chat).LinkTarget is null;
        // From copying the database until restic has read the attachments, none are deleted: one deleted in between
        // would be missing from a backup whose database still has its message.
        using var holding = hasChat ? ChatDeletions?.Hold() : null;
        if (hasChat)
        {
            StageChat(root, host);
            arguments.AddRange([
                "--exclude", Path.Combine(chat, Chat.ChatStore.DatabaseName),
                "--exclude", Path.Combine(chat, Chat.ChatStore.DatabaseName + "-*"),
                "--exclude", Path.Combine(chat, Chat.ChatStore.UploadsName)]);
        }
        var users = Path.Combine(root, UserPaths.UsersDirectory);
        var calendarsMissed = StageCalendars(users, host);
        List<string> places = [];
        var hasUsers = Directory.Exists(users);
        if (hasUsers) places.Add(users);
        else arguments.AddRange(["--tag", FilesAwayTag]);
        if (hasChat) places.Add(chat);
        places.Add(host);
        if (drive is not null)
        {
            var names = Drive!.Names();
            StageDrive(drive, names, host);
            // What leads there isn't what's there, which is backed up from where it is and comes back as a folder.
            foreach (var (person, name) in names)
                if (Path.Combine(users, person, name) is var link && new FileInfo(link).LinkTarget is not null)
                    arguments.AddRange(["--exclude", Pattern(link)]);
            if (withDrive && hasUsers) places.Add(drive.Users);
            else arguments.AddRange(["--tag", DriveAwayTag]);
            if (await ParentAsync(restic, places, cancellationToken) is { } parent) arguments.AddRange(["--parent", parent]);
        }
        arguments.AddRange(places);
        var backup = await restic.RunAsync(arguments, _policy.BackupLimit, cancellationToken);
        // restic's 3 means it made a snapshot but couldn't read everything.
        if (!backup.Succeeded && backup.ExitCode != 3) return Failure(status, backup, "back up", _policy.BackupLimit);

        var summary = Summary(backup);
        var unread = backup.Output.Count(line => line.Contains("\"message_type\":\"error\"", StringComparison.Ordinal));
        var missed = unread + calendarsMissed;
        var unreadable = backup.ExitCode == 3 || calendarsMissed > 0;
        var away = drive is not null && !withDrive;
        var partial = unreadable || away;
        status = status with
        {
            LastOutcome = partial ? BackupOutcome.Partial : BackupOutcome.Succeeded,
            LastComplete = partial ? status.LastComplete : now,
            CompleteIn = partial ? status.CompleteIn : Fingerprint(restic.Repository),
            Message = Join(
                away ? $"“{drive!.Name}” wasn’t connected, so what’s on it isn’t in this backup. Backups made of it before are kept." : null,
                unreadable
                    ? $"Backed up, but {missed} {(missed == 1 ? "file" : "files")} couldn't be read and aren't in it. Uncloud's log says which."
                    : null),
            LastSucceeded = now,
            Snapshot = Text(summary, "snapshot_id"),
            FilesNew = Number(summary, "files_new"),
            FilesChanged = Number(summary, "files_changed"),
            BytesAdded = Number(summary, "data_added_packed") ?? Number(summary, "data_added"),
            TotalFiles = Number(summary, "total_files_processed"),
            TotalBytes = Number(summary, "total_bytes_processed")
        };
        if (unread > 0)
            foreach (var line in backup.Output.Where(line => line.Contains("\"message_type\":\"error\"", StringComparison.Ordinal)))
                _logger.LogWarning("restic couldn't read: {Line}", line);
        return status;
    }

    /// <summary>
    /// Forgets snapshots the policy no longer keeps and, weekly, gives back the space they took. Worth
    /// doing, but not worth failing a backup that's been made over.
    /// </summary>
    private async Task<BackupStatus> TidyAsync(Restic restic, BackupStatus status, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var forget = await restic.RunAsync(
        [
            "forget", "--host", HostName, "--tag", Tag,
            "--keep-daily", $"{_policy.KeepDaily}", "--keep-weekly", $"{_policy.KeepWeekly}",
            "--keep-monthly", $"{_policy.KeepMonthly}",
            // restic counts backups of different places apart, which would leave the last from before a drive was added kept
            // for good. With a drive, the whole ones are counted together, and the ones it was away from apart from those.
            .. Drive?.Current is null ? Array.Empty<string>() : ["--group-by", "host,tags"]
        ], _policy.ForgetLimit, cancellationToken);
        if (forget.Succeeded && Drive?.Current is not null && await ForgetPartialAsync(restic, now, cancellationToken) is { } partial) forget = partial;
        if (!forget.Succeeded)
            return status with { Message = Join(status.Message, $"Older backups weren't tidied away: {Explain(forget, "tidy older backups", _policy.ForgetLimit)}") };

        if (status.LastPruned is { } pruned && now - pruned < _policy.PruneEvery) return status;
        var prune = await restic.RunAsync(["prune"], _policy.PruneLimit, cancellationToken);
        return prune.Succeeded
            ? status with { LastPruned = now }
            : status with { Message = Join(status.Message, $"Space from older backups wasn't freed up: {Explain(prune, "free up space", _policy.PruneLimit)}") };
    }

    /// <summary>
    /// What makes this host itself, put where the backup can take it: a copy of the control database
    /// made by SQLite, so it's consistent however busy the host is, and the key its secrets are sealed
    /// with. A new host rebuilt from the backup needs both.
    /// </summary>
    private string StageHost()
    {
        var host = Path.Combine(_directory, "host");
        if (Directory.Exists(host)) Directory.Delete(host, recursive: true);
        Directory.CreateDirectory(host);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(host, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var copy = Path.Combine(host, "homebase.db");
        using (var source = _database.Open())
        using (var destination = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString()))
        {
            destination.Open();
            source.BackupDatabase(destination);
        }
        Private(copy);
        foreach (var name in new[] { "host.key", "settings.json" })
        {
            var from = Path.Combine(_configDirectory, name);
            if (!File.Exists(from)) continue;
            File.Copy(from, Path.Combine(host, name));
            Private(Path.Combine(host, name));
        }
        StageVault(Path.Combine(host, VaultFolder));
        return host;
    }

    /// <summary>
    /// The chat's database, copied by SQLite as the control database is, beside it in what's staged of the host. A
    /// rebuild puts it back in the chat's folder (<see cref="HostRebuild"/>).
    /// </summary>
    private static void StageChat(string root, string host)
    {
        var copy = Path.Combine(host, Chat.ChatStore.DatabaseName);
        using (var source = new Chat.ChatStore(root).Open())
        using (var destination = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString()))
        {
            destination.Open();
            source.BackupDatabase(destination);
        }
        Private(copy);
    }

    /// <summary>In what's staged of the host: everybody's calendars, each named by whose it is.</summary>
    internal const string CalendarsFolder = "calendars";

    /// <summary>
    /// Everybody's calendars, copied by SQLite as the chat's database is, since any can be written to at any moment
    /// (docs/calendar.md, Where it's kept). A rebuild puts each back in its owner's folder. One that can't be read is
    /// one person's, so it doesn't cost everybody else their backup. Returns how many couldn't.
    /// </summary>
    private int StageCalendars(string users, string host)
    {
        if (!Directory.Exists(users) || new DirectoryInfo(users).LinkTarget is not null) return 0;
        var staged = Path.Combine(host, CalendarsFolder);
        var missed = 0;
        foreach (var userRoot in Directory.EnumerateDirectories(users))
        {
            var copy = Path.Combine(staged, Path.GetFileName(userRoot) + ".db");
            try
            {
                // Somebody's folder that's a link isn't theirs to have made, and isn't followed; restic doesn't either.
                if (new DirectoryInfo(userRoot).LinkTarget is not null || Path.GetFileName(userRoot).StartsWith('.')) continue;
                var store = new Calendar.CalendarStore(userRoot);
                if (!store.Exists) continue;
                PrivateFolder(staged);
                store.CopyTo(copy);
                Private(copy);
            }
            catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or LibraryException)
            {
                // Their folder went while this was looking, and their calendars with it: there's nothing to have missed.
                if (Directory.Exists(userRoot))
                {
                    _logger.LogWarning(error, "Somebody's calendars couldn't be copied for the backup ({User})", Path.GetFileName(userRoot));
                    missed++;
                }
                // Half a database is worse than none: put back, it would be all that person had.
                foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
                    if (File.Exists(copy + suffix)) File.Delete(copy + suffix);
            }
        }
        return missed;
    }

    /// <summary>The password vault's folder in the preference directory (docs/vault.md).</summary>
    public const string VaultFolder = "vault";

    /// <summary>Whether this host has a password vault for its backups to take, as <see cref="StageVault"/> decides.</summary>
    public bool KeepsVault => File.Exists(Path.Combine(_configDirectory, VaultFolder, "db.sqlite3"));

    /// <summary>
    /// The password vault, if this host has one: its database, copied by SQLite as the control
    /// database is, so it's whole however busy the vault is; the key it signs sessions with; and the
    /// encrypted files people attached or sent. Staged with the host, so the backup is given the same
    /// paths as ever and restic goes on building on the last one. Its icon cache and scratch space
    /// are made again as they're needed, and aren't taken.
    /// </summary>
    private void StageVault(string staged)
    {
        var vault = Path.Combine(_configDirectory, VaultFolder);
        var database = Path.Combine(vault, "db.sqlite3");
        if (!File.Exists(database)) return;
        PrivateFolder(staged);
        var copy = Path.Combine(staged, "db.sqlite3");
        // Read-write, as reading a database in WAL mode needs, but never created: a vault that has
        // gone between looking and opening stays gone.
        using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 30 }.ToString()))
        using (var destination = new SqliteConnection(
                   new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString()))
        {
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);
        }
        Private(copy);
        foreach (var key in Directory.EnumerateFiles(vault, "rsa_key*"))
        {
            File.Copy(key, Path.Combine(staged, Path.GetFileName(key)));
            Private(Path.Combine(staged, Path.GetFileName(key)));
        }
        foreach (var name in new[] { "attachments", "sends" })
            CopyFolder(Path.Combine(vault, name), Path.Combine(staged, name));
    }

    /// <summary>Copies a folder's files and folders, but not links, keeping every copy private.</summary>
    internal static void CopyFolder(string from, string to)
    {
        if (!Directory.Exists(from) || new DirectoryInfo(from).LinkTarget is not null) return;
        PrivateFolder(to);
        foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            if (entry.LinkTarget is not null) continue;
            var target = Path.Combine(to, entry.Name);
            if (entry is DirectoryInfo) CopyFolder(entry.FullName, target);
            else
            {
                File.Copy(entry.FullName, target);
                Private(target);
            }
        }
    }

    private static void PrivateFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void Private(string file)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private Restic Open()
    {
        var target = _target() ?? throw new LibraryException("Backups aren't set up on this Uncloud.", "backup_not_configured");
        var cache = Path.Combine(_directory, "cache");
        Directory.CreateDirectory(cache);
        return new Restic(_binary, target, cache, _logger);
    }

    private BackupStatus Failure(BackupStatus status, ResticResult result, string doing, TimeSpan limit)
    {
        // The message is for a person and stays general; what restic said is for whoever reads the log.
        _logger.LogWarning("restic couldn't {Doing} (exit {Code}{TimedOut}): {Said}",
            doing, result.ExitCode, result.TimedOut ? ", timed out" : "", result.Said(5));
        return status with
        {
            LastOutcome = result.TimedOut ? BackupOutcome.TimedOut : result.Refused ? BackupOutcome.Refused : BackupOutcome.Failed,
            Message = Explain(result, doing, limit)
        };
    }

    private static string Explain(ResticResult result, string doing, TimeSpan limit) =>
        result.TimedOut
            ? $"Trying to {doing} took longer than {Describe(limit)}, so it was stopped. The backup storage may not be responding."
            : result.Refused
                ? $"The backup storage refused to let Uncloud {doing}. It may be full, or this Uncloud's key may no longer work."
                : $"Uncloud couldn't {doing}: {result.Said()}";

    private static string Describe(TimeSpan limit) =>
        limit.TotalHours >= 1 ? $"{limit.TotalHours:0.#} hours" : limit.TotalMinutes >= 1 ? $"{limit.TotalMinutes:0.#} minutes" : $"{limit.TotalSeconds:0.#} seconds";

    private static string? Join(string? first, string? second) => first is null ? second : second is null ? first : $"{first} {second}";

    private static JsonElement? Summary(ResticResult result)
    {
        foreach (var line in result.Output.Reverse())
        {
            if (!line.Contains("\"message_type\":\"summary\"", StringComparison.Ordinal)) continue;
            try { return JsonDocument.Parse(line).RootElement.Clone(); }
            catch (JsonException) { }
        }
        return null;
    }

    private static string? Text(JsonElement? element, string name) =>
        element is { } value && value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    private static long? Number(JsonElement? element, string name) =>
        element is { } value && value.TryGetProperty(name, out var number) && number.TryGetInt64(out var result) ? result : null;

    private BackupStatus Load()
    {
        var saved = _database.Setting(StatusKey);
        if (saved is null) return new BackupStatus();
        try { return JsonSerializer.Deserialize<BackupStatus>(saved, Json) ?? new BackupStatus(); }
        catch (JsonException) { return new BackupStatus(); }
    }

    private void Save(BackupStatus status) =>
        _database.SetSetting(StatusKey, JsonSerializer.Serialize(status with { Configured = false, Running = false }, Json));
}

/// <summary>When the next backup is due.</summary>
public static class BackupSchedule
{
    /// <summary>
    /// The next <paramref name="hour"/> o'clock in <paramref name="zone"/>, nightly. Sooner if the
    /// last backup that worked is more than a day old, so a host that was off overnight catches up
    /// soon after it's back, but not if one was tried in the last few hours, so a backup that keeps
    /// failing isn't retried over and over.
    /// </summary>
    public static DateTimeOffset Next(
        DateTimeOffset now, TimeZoneInfo zone, int hour, DateTimeOffset? lastSucceeded, DateTimeOffset? lastStarted)
    {
        var overdue = lastSucceeded is null || now - lastSucceeded.Value > TimeSpan.FromHours(26);
        var triedLately = lastStarted is { } started && now - started < TimeSpan.FromHours(6);
        if (overdue && !triedLately) return now + TimeSpan.FromMinutes(5);

        var local = TimeZoneInfo.ConvertTime(now, zone);
        var tonight = new DateTime(local.Year, local.Month, local.Day, hour, 0, 0, DateTimeKind.Unspecified);
        var next = new DateTimeOffset(tonight, zone.GetUtcOffset(tonight));
        if (next <= now) next = new DateTimeOffset(tonight.AddDays(1), zone.GetUtcOffset(tonight.AddDays(1)));
        return next;
    }
}
