using Homebase.Core.Providers;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Accounts;

/// <summary>
/// The isolation boundary, and the only way to reach anybody's files. A handler asks for the
/// workspace of the account the request was authenticated as; it cannot ask for any other, and
/// it cannot name a folder. Everything downstream — path resolution, imports, provider tokens —
/// then works from a root this class chose.
/// </summary>
public sealed class UserWorkspaces(
    HostService host,
    MetadataIndex index,
    ImportLog log,
    IDropboxApiFactory dropbox,
    ImportPlaces places,
    ILoggerFactory loggers,
    StorageAllotment? allotment = null,
    AddedDrive? drive = null)
{
    private readonly Dictionary<string, UserWorkspace> _workspaces = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private string? _builtFor;

    public UserWorkspace For(UserAccount account) => For(account.Id);

    public UserWorkspace For(string userId)
    {
        var root = host.RequireRoot();
        // Reading the host's folder and settling which workspace belongs to it happen together,
        // so a folder changed mid-request can't leave a workspace pointing at the old one. The
        // lock is only contended on an account's first request or a change of folder; making a
        // workspace opens a SQLite file, which is why it is not held for every request.
        lock (_lock)
        {
            // Moving the host's folder invalidates every root at once. The workspaces built
            // against the old one are dropped rather than disposed: a request already inside one
            // has to be able to finish on it, and a running import finishes where it started.
            if (_builtFor != root)
            {
                foreach (var key in _workspaces.Keys) dropbox.Forget(key);
                _workspaces.Clear();
                _builtFor = root;
            }
            if (_workspaces.TryGetValue(userId, out var existing)) return existing;
            var own = UserPaths.RootFor(root, userId);
            // Their files are theirs to have whatever's wrong with the added drive, or with making its folder.
            try { drive?.Open(userId, own); }
            catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException)
            {
                loggers.CreateLogger<UserWorkspaces>().LogWarning(error, "Couldn’t open somebody’s folder on the added drive");
            }
            var workspace = new UserWorkspace(
                userId, own, index, log, dropbox.For(userId), places, loggers,
                allotment is null ? null : allotment.Space);
            _workspaces[userId] = workspace;
            return workspace;
        }
    }

    /// <summary>
    /// Drops one account's workspace, after it is disabled or deleted. Any import it had running
    /// is stopped first: the background work holds its own workspace and a cached access token,
    /// so without this it would carry on downloading into a folder whose owner has just had their
    /// access taken away. Whatever already arrived stays, as it does for any stopped import.
    /// </summary>
    public void Forget(string userId)
    {
        UserWorkspace? workspace;
        lock (_lock)
        {
            _workspaces.Remove(userId, out workspace);
        }
        workspace?.Jobs.Cancel();
        workspace?.Notes.Dispose();
        dropbox.Forget(userId);
    }

    /// <summary>
    /// Stops every import running from one place, after it is taken off the list or stops being
    /// shared. Changing the row is not enough on its own: a running import holds the source it
    /// started with, which carries the folder it resolved to and never asks again, so it would carry
    /// on reading a folder that is no longer anybody's to read — the very case somebody removing or
    /// unsharing a folder by mistake is trying to stop. Whatever already arrived stays, as it does
    /// for any stopped import.
    ///
    /// <paramref name="sourceId"/> is the place's id, as a request names it and a job records it.
    /// <paramref name="affected"/> picks out whose imports to stop; everyone's, when it is absent.
    /// </summary>
    public int CancelImportsFrom(string sourceId, Func<string, bool>? affected = null)
    {
        UserWorkspace[] workspaces;
        lock (_lock) workspaces = _workspaces.Values.ToArray();
        var stopped = 0;
        foreach (var workspace in workspaces)
            if (workspace.Jobs.Current is { Running: true } job && job.SourceId == sourceId
                && (affected is null || affected(workspace.UserId)))
            {
                workspace.Jobs.Cancel();
                stopped++;
            }
        return stopped;
    }
}
