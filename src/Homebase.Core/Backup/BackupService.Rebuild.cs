using System.ComponentModel;
using System.Text.Json;
using Homebase.Core.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Backup;

public sealed partial class BackupService
{
    private readonly Lock _rebuildLock = new();
    private BackupRebuild _rebuild = new();

    public BackupRebuild LastRebuild
    {
        get
        {
            BackupRebuild current;
            lock (_rebuildLock) current = _rebuild;
            var rebuilt = Rebuilt();
            return current with { RebuiltAt = rebuilt?.At, RebuiltFrom = rebuilt?.From };
        }
    }

    /// <summary>
    /// Starts rebuilding this host from one of its backups, in the background, unless a rebuild is
    /// under way already. Everybody's accounts and files come back as they were in it, and once all of
    /// it is here and ready, <paramref name="restart"/> is asked to stop Uncloud, which starts again
    /// as that host. No backup is made from here on: one now would be of the host being replaced.
    /// </summary>
    public bool TryStartRebuild(string snapshot, Action restart, CancellationToken stopping)
    {
        lock (_rebuildLock)
        {
            if (_rebuild.Running) return false;
            if (!IsConfigured) throw new LibraryException("Backups aren't set up on this Uncloud.", "backup_not_configured");
            if (!_gate.Wait(0))
                throw new LibraryException("A backup is running. Rebuild once it finishes.", "conflict");
            _rebuild = new BackupRebuild { Running = true, Stage = "restoring", Started = _time.GetUtcNow() };
        }
        _ = RebuildInBackground(snapshot, restart, stopping);
        return true;
    }

    private async Task RebuildInBackground(string snapshot, Action restart, CancellationToken stopping)
    {
        if (await RebuildOrSayWhyNotAsync(snapshot, stopping) is { } message)
        {
            // Nothing has been put in place, and backing up can go on. What came back from the backup
            // is kept, out of everybody's way, for trying again to carry on from.
            try
            {
                Clear(Path.Combine(_configDirectory, HostRebuild.ReadyName));
                if (_host.RootPath is { } root && Directory.Exists(Path.Combine(root, HostRebuild.StagingName))
                    && Directory.EnumerateFileSystemEntries(Path.Combine(root, HostRebuild.StagingName)).Any())
                    message += " What was restored so far is saved, so trying again picks up from there.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Got ready for a rebuild nobody will put in place: nothing to stop backing up for.
                _logger.LogWarning(error, "Couldn't tidy away a rebuild that didn't finish");
            }
            Report(rebuild => rebuild with { Running = false, Stage = null, Message = message });
            _gate.Release();
            return;
        }
        // Ready, and said to be: from here it's put in place whenever Uncloud next starts, whatever
        // stops it. The backup stays held until then.
        Report(rebuild => rebuild with { Stage = "restarting" });
        _logger.LogWarning("Everything from the backup is ready. Uncloud stops now, to start again as the host in it");
        restart();
    }

    /// <summary>
    /// Takes away what a rebuild that didn't finish got back, once it isn't wanted: this host is
    /// backing up as itself instead. In the background, since it can be all of a household's files.
    /// </summary>
    public void ForgetRebuild()
    {
        lock (_rebuildLock)
        {
            if (_rebuild.Running) return;
            _rebuild = new BackupRebuild();
        }
        if (_host.RootPath is not { } root || !Directory.Exists(Path.Combine(root, HostRebuild.StagingName))) return;
        _ = Task.Run(() =>
        {
            try { Clear(Path.Combine(root, HostRebuild.StagingName)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(error, "Couldn't take away what a rebuild that didn't finish got back");
            }
        });
    }

    /// <summary>Gets the rebuild ready, or says why it couldn't be, for a person.</summary>
    private async Task<string?> RebuildOrSayWhyNotAsync(string snapshot, CancellationToken stopping)
    {
        string message;
        try
        {
            await RebuildAsync(snapshot, stopping);
            return null;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            message = "Uncloud was stopped before the rebuild was finished. Nothing here has changed.";
        }
        catch (Win32Exception error)
        {
            _logger.LogWarning(error, "restic couldn't be started");
            message = $"Uncloud couldn't start restic ({_binary}). Nothing here has changed.";
        }
        catch (LibraryException error)
        {
            message = error.Message;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or SqliteException)
        {
            // What went wrong can name somebody's file.
            _logger.LogWarning(error, "The rebuild from the backup stopped short");
            message = "Uncloud couldn't finish getting everything ready from the backup. Nothing here has changed. Uncloud's log says why.";
        }
        catch (Exception error)
        {
            _logger.LogError(error, "The rebuild from the backup stopped with something unexpected");
            message = "Uncloud couldn't finish getting everything ready from the backup. Nothing here has changed. Uncloud's log says why.";
        }
        return message;
    }

    /// <summary>
    /// Restores the whole of one backup into the host's folder, out of everybody's way, and gets the
    /// database and host.key in it ready to be put in place: they're the lost host's, but this one's
    /// folder, and nothing of the computers that synced with that host, which this one isn't.
    /// </summary>
    private async Task RebuildAsync(string snapshot, CancellationToken cancellationToken)
    {
        var root = _host.RootPath
            ?? throw new LibraryException("This Uncloud doesn't have a folder yet. Choose one, then rebuild.", "not_configured");
        var restic = Open();
        var staging = Path.Combine(root, HostRebuild.StagingName);
        BackupSnapshot chosen;
        string host, target;
        string? users, chat;
        DriveToRebuild? drive;
        string? driveTarget = null;
        // Held from choosing the backup until it's restored, as a restore is: tidying the backup
        // meanwhile could take away what's being read.
        await _maintenance.WaitAsync(cancellationToken);
        try
        {
            var all = await SnapshotsAsync(restic, cancellationToken);
            var ours = all
                .Where(known => known.Id == snapshot || (snapshot.Length >= 8 && known.Id.StartsWith(snapshot, StringComparison.Ordinal)))
                .ToList();
            if (ours.Count != 1) throw new LibraryException("That isn’t one of this Uncloud’s backups.", "not_found");
            chosen = ours[0];
            // Where the host's own things were staged when this backup was made (StageHost).
            host = HostIn(chosen)
                ?? throw new LibraryException(
                    "This backup is from before Uncloud included accounts in its backups, so it can’t rebuild this Uncloud. "
                    + "Restore what you need from Backups instead.", "not_found");
            drive = await DriveToRebuildAsync(restic, ours: all, chosen, cancellationToken);
            users = MainUsersIn(chosen, drive?.Drive);
            chat = chosen.Paths.Select(path => path.TrimEnd('/')).FirstOrDefault(path => Path.GetFileName(path) == Chat.ChatStore.DirectoryName);

            var measured = await restic.RunAsync(["--no-lock", "stats", "--json", "--mode", "restore-size", chosen.Id], _policy.ForgetLimit, cancellationToken);
            if (!measured.Succeeded) throw Unreadable(measured, "measure the backup", _policy.ForgetLimit);
            // What came back from another backup is no use to this one; what came back from this one, on
            // a go that didn't finish, is where this one carries on from.
            target = Path.Combine(staging, chosen.Id);
            // What was on the drive is in the same backup, unless it was away that night.
            var elsewhere = drive is not null && drive.Snapshot.Id != chosen.Id ? drive : null;
            driveTarget = drive is null ? null : Path.Combine(staging, drive.Snapshot.Id);
            if (Directory.Exists(staging))
                foreach (var other in Directory.EnumerateFileSystemEntries(staging).Where(entry => entry != target && entry != driveTarget).ToList())
                {
                    if (Directory.Exists(other)) Clear(other);
                    else File.Delete(other);
                }
            using (var stats = JsonDocument.Parse(string.Join('\n', measured.Output)))
            {
                var bytes = stats.RootElement.GetProperty("total_size").GetInt64() + (elsewhere?.Bytes ?? 0);
                var files = stats.RootElement.GetProperty("total_file_count").GetInt64() + (elsewhere?.Files ?? 0);
                Report(rebuild => rebuild with { Snapshot = chosen.Id, SnapshotTime = chosen.Time, Files = files, Bytes = bytes });
                var back = new[] { target, driveTarget }.Distinct().Where(Directory.Exists).Sum(folder => new DirectoryInfo(folder!)
                    .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(file => file.Length));
                var free = Storage.For(root)?.FreeBytes;
                if (!Storage.Fits(Math.Max(0, bytes - back), free))
                    throw new LibraryException(
                        $"There isn’t room to rebuild from this backup. It needs {Storage.Describe(bytes)}, but only "
                        + $"{Storage.Describe(Math.Max(0, Storage.Room(free) ?? 0))} is free on this Uncloud’s drive.",
                        "insufficient_storage");
            }

            foreach (var folder in elsewhere is null ? [staging, target] : new[] { staging, target, driveTarget! })
            {
                Directory.CreateDirectory(folder);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            // A file already back as it is in the backup, by its size and time, isn't fetched again.
            var restored = await restic.RunAsync(
                ["--no-lock", "restore", "--json", "--overwrite", "if-changed", chosen.Id, "--target", target],
                _policy.RebuildLimit, cancellationToken, line => Progress(line));
            if (!restored.Succeeded) throw Unreadable(restored, "restore from the backup", _policy.RebuildLimit);
            if (elsewhere is not null)
            {
                var (files, bytes) = (LastRebuild.FilesRestored ?? 0, LastRebuild.BytesRestored ?? 0);
                restored = await restic.RunAsync(
                    ["--no-lock", "restore", "--json", "--overwrite", "if-changed", elsewhere.Snapshot.Id, "--target", driveTarget!,
                        "--include", Pattern(elsewhere.Drive.Users)],
                    _policy.RebuildLimit, cancellationToken, line => Progress(line, files, bytes));
                if (!restored.Succeeded) throw Unreadable(restored, "restore from the backup", _policy.RebuildLimit);
            }
        }
        finally
        {
            _maintenance.Release();
        }

        Report(rebuild => rebuild with { Stage = "preparing" });
        var stagedHost = Restored(target, host);
        var key = Path.Combine(stagedHost, "host.key");
        if (!File.Exists(Path.Combine(stagedHost, "homebase.db")) || !File.Exists(key) || new FileInfo(key).Length != 32)
            throw new LibraryException(
                "This backup is missing the accounts or the key that unlocks them, so it can’t rebuild this Uncloud.", "not_found");

        // Beside the database it replaces, so putting it in place is only a rename.
        var ready = Path.Combine(_configDirectory, HostRebuild.ReadyName);
        Clear(ready);
        Directory.CreateDirectory(ready);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(ready, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var name in new[] { "homebase.db", "host.key" })
        {
            File.Copy(Path.Combine(stagedHost, name), Path.Combine(ready, name));
            Private(Path.Combine(ready, name));
        }
        // The password vault, for a host that had one, comes back with the accounts it goes with.
        CopyFolder(Path.Combine(stagedHost, VaultFolder), Path.Combine(ready, VaultFolder));
        var rebuilt = new ControlDatabase(ready);
        using (var connection = rebuilt.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT COUNT(*) FROM users WHERE is_admin = 1 AND disabled_at IS NULL";
            if (Convert.ToInt64(command.ExecuteScalar()) == 0)
                throw new LibraryException("This backup has no admin account, so it can’t rebuild this Uncloud.", "not_found");
            // Paired computers are paired with Syncthing on the lost host, which a backup doesn't hold:
            // each is paired again with this one. Codes made there for pairing go with them.
            // Apps that read mail are connected again too: each has had a new key since the backup, and one somebody took
            // off after it must not come back (docs/connected-apps.md, Keys). The same goes for somebody's OpenClaw.
            command.CommandText = "DELETE FROM sync_folders; DELETE FROM sync_devices; DELETE FROM pairing_codes; DELETE FROM connected_apps; DELETE FROM openclaw_links; DELETE FROM openclaw_codes; DELETE FROM drive_folders;";
            command.ExecuteNonQuery();
        }
        rebuilt.SetSetting(HostService.RootKey, root);
        // The lost host's other drive isn't this one's. What was on it is among everybody's files here.
        rebuilt.RemoveSetting(AddedDrive.SettingKey);
        rebuilt.SetSetting(HostRebuild.RebuiltKey, JsonSerializer.Serialize(new HostRebuild.Rebuilt(_time.GetUtcNow(), chosen.Time, chosen.Id)));

        var restoredUsers = users is null ? null : Restored(target, users);
        // The chat, for a host that had one: its attachments as they were backed up, and its database put back among
        // them from where it was staged with the host's.
        var restoredChat = chat is null ? null : Restored(target, chat);
        var stagedChat = Path.Combine(stagedHost, Chat.ChatStore.DatabaseName);
        if (File.Exists(stagedChat))
        {
            if (restoredChat is null || !Directory.Exists(restoredChat))
                restoredChat = Directory.CreateDirectory(Path.Combine(target, "chat-from-backup")).FullName;
            var database = Path.Combine(restoredChat, Chat.ChatStore.DatabaseName);
            File.Copy(stagedChat, database, overwrite: true);
            Private(database);
            // The copy is a whole database on its own. A write-ahead log restored beside the live one
            // belongs to that other file: opened with this copy, SQLite would replay it over the snapshot.
            foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            {
                var sidecar = database + suffix;
                if (File.Exists(sidecar)) File.Delete(sidecar);
            }
        }
        restoredUsers = PutBackCalendars(Path.Combine(stagedHost, CalendarsFolder), restoredUsers, target);
        if (drive is not null) restoredUsers = PutBackDrive(drive.Drive, Restored(driveTarget!, drive.Drive.Users), restoredUsers, target);
        HostRebuild.MarkReady(_configDirectory, new PendingRebuild(
            root, restoredUsers is not null && Directory.Exists(restoredUsers) ? restoredUsers : null, staging,
            HostRebuild.AsideStamp(_configDirectory, root, _time.GetUtcNow()), "ready",
            restoredChat is not null && Directory.Exists(restoredChat) ? restoredChat : null));
        _logger.LogWarning("Rebuild from backup {Snapshot} of {Time} is ready", chosen.Id, chosen.Time);
    }

    /// <summary>
    /// Puts everybody's calendars back among their files, from where they were staged with the host's own things.
    /// Returns the folder of everybody's files, made here when the backup had none but did have calendars.
    /// </summary>
    private static string? PutBackCalendars(string staged, string? users, string target)
    {
        if (!Directory.Exists(staged)) return users;
        // Each is named by whose it is, and none of those starts with a dot: "..db" would otherwise lead out of here.
        foreach (var copy in Directory.EnumerateFiles(staged, "*.db").Where(copy => !Path.GetFileName(copy).StartsWith('.')).ToList())
        {
            if (users is null || !Directory.Exists(users)) users = Directory.CreateDirectory(Path.Combine(target, "users-from-backup")).FullName;
            var folder = Path.Combine(users, Path.GetFileNameWithoutExtension(copy), Calendar.CalendarStore.DirectoryName);
            // Nothing restored from somebody's folder says where this goes.
            PathPolicy.RejectLink(Path.GetDirectoryName(folder)!);
            PathPolicy.RejectLink(folder);
            PrivateFolder(folder);
            var database = Path.Combine(folder, Calendar.CalendarStore.DatabaseName);
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
                if (File.Exists(database + suffix)) File.Delete(database + suffix);
            File.Copy(copy, database);
            Private(database);
        }
        return users;
    }

    /// <summary>How far restic has got restoring, as it says.</summary>
    private void Progress(string line, long files = 0, long bytes = 0)
    {
        try
        {
            using var status = JsonDocument.Parse(line);
            var root = status.RootElement;
            long? Number(string name) => root.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : null;
            Report(rebuild => rebuild with
            {
                FilesRestored = files + Number("files_restored") ?? rebuild.FilesRestored,
                BytesRestored = bytes + Number("bytes_restored") ?? rebuild.BytesRestored
            });
        }
        catch (JsonException)
        {
            // Only progress: the restore goes on without it.
        }
    }

    private void Report(Func<BackupRebuild, BackupRebuild> change)
    {
        lock (_rebuildLock) _rebuild = change(_rebuild);
    }

    private HostRebuild.Rebuilt? Rebuilt()
    {
        var saved = _database.Setting(HostRebuild.RebuiltKey);
        if (saved is null) return null;
        try { return JsonSerializer.Deserialize<HostRebuild.Rebuilt>(saved); }
        catch (JsonException) { return null; }
    }
}
