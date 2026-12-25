using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Backup;

namespace Homebase.Server;

/// <summary>
/// Adds the drive that somebody at the host asks for (docs/technical.md, An added drive). A drive has to be opened to Uncloud's
/// account by an administrator of the computer, so it's asked for there and nowhere else: the script that opens it
/// (uncloud-host.sh add-drive) leaves what it's called and where it is in Uncloud's own folder, which nobody else can write
/// in, and waits here for how it went. The request is three lines, a name for it, the folder and what the drive is called; the
/// answer is that name again, then "added", "refused", or "blocked" when macOS reports "Operation not permitted",
/// then why.
/// </summary>
public sealed class DriveRequests(AddedDrive drives, BackupService backups, string directory, ILogger<DriveRequests> logger) : BackgroundService
{
    public const string RequestName = "add-drive";
    public const string WorkingName = "add-drive.working";
    public const string AnswerName = "add-drive.answer";

    private static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Yield();
            Finish();
            while (!stoppingToken.IsCancellationRequested)
            {
                Look();
                await Task.Delay(Every, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>Answers a request that Uncloud was stopped in the middle of, by whether the drive is there now.</summary>
    private void Finish()
    {
        if (Read(WorkingName) is { } left)
            Answer(left.Id, drives.Current is { } drive && SamePlace(drive.Folder, left.Folder) ? null
                : "Uncloud was stopped before the drive was added. Try again.");
        Remove(WorkingName);
    }

    internal void Look()
    {
        if (!File.Exists(At(RequestName))) return;
        // Taken by moving it, so whoever asked can take it back only while nothing has begun.
        try { File.Move(At(RequestName), At(WorkingName), overwrite: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(At(RequestName))) logger.LogWarning(error, "Couldn’t take up a request to add a drive");
            return;
        }
        if (Read(WorkingName) is { } asked)
        {
            string? refused = null;
            var blocked = false;
            try
            {
                // One made now would be of a host with half a drive.
                if (backups.Status.Running || backups.LastRebuild.Running)
                    throw new LibraryException("Uncloud is backing up. Add the drive once that’s finished.", "busy");
                var drive = drives.Add(asked.Folder, asked.Name);
                logger.LogInformation("Added the drive {Name}, at {Folder}", drive.Name, drive.Folder);
            }
            catch (LibraryException error) { refused = error.Message; }
            catch (Exception error) when (MacPrivacy.OperationNotPermitted(error))
            {
                logger.LogWarning(error, "macOS didn’t let Uncloud use a drive");
                (blocked, refused) = (true, "macOS won’t let Uncloud write to that folder. Check that the folder is unlocked and the drive is writable. "
                    + $"If {MacPrivacy.Service} is off under Full Disk Access, turn it on, then try again.");
            }
            catch (Exception error)
            {
                logger.LogError(error, "Couldn’t add a drive");
                refused = "Uncloud couldn’t use that drive. Uncloud’s log says why.";
            }
            Answer(asked.Id, refused, blocked);
        }
        Remove(WorkingName);
    }

    private static bool SamePlace(string one, string other)
    {
        try { return one == PathPolicy.NormalizeRoot(other); }
        catch (LibraryException) { return false; }
    }

    private (string Id, string Folder, string Name)? Read(string name)
    {
        try
        {
            var path = At(name);
            PathPolicy.RejectLink(path);
            return File.Exists(path) && File.ReadAllLines(path) is [{ Length: > 0 } id, { Length: > 0 } folder, var called, ..] ? (id, folder, called) : null;
        }
        catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "A request to add a drive couldn’t be read");
            return null;
        }
    }

    /// <summary>Written whole before it's there to be read.</summary>
    private void Answer(string id, string? refused, bool blocked = false)
    {
        try
        {
            var writing = At(AnswerName + ".new");
            File.WriteAllText(writing, refused is null ? $"{id}\nadded\n" : $"{id}\n{(blocked ? "blocked" : "refused")}\n{refused.ReplaceLineEndings(" ")}\n");
            File.Move(writing, At(AnswerName), overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogError(error, "Couldn’t say how adding a drive went");
        }
    }

    private void Remove(string name)
    {
        try { File.Delete(At(name)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { logger.LogWarning(error, "Couldn’t tidy away {File}", name); }
    }

    private string At(string name) => Path.Combine(directory, name);
}
