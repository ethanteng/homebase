using Homebase.Core.Apps;

namespace Homebase.Core.Sharing;

/// <summary>
/// Everything kept about a file by where it is, apart from the file: links to it, comments on it, whom it's shared with, its
/// star, and the folders apps are kept out of. It goes with the file when it's moved or renamed here, and most of it ends
/// when the file is deleted.
/// </summary>
public sealed class FileFollowers(ShareLinks links, ShareComments comments, NoteShares shares, FileShares files, FileFavorites favorites, ConnectedApps apps)
{
    /// <summary>A turn at moving or deleting this account's files, held until everything has followed (<see cref="FileFavorites.TurnAsync"/>).</summary>
    public Task<IDisposable> TurnAsync(string ownerId, CancellationToken cancellationToken) => favorites.TurnAsync(ownerId, cancellationToken);

    public void Follow(string ownerId, IReadOnlyList<EditedEntry> moved)
    {
        // First, since it's what keeps an app out of somewhere.
        apps.Follow(ownerId, moved);
        links.Follow(ownerId, moved);
        comments.Follow(ownerId, moved);
        shares.Follow(ownerId, moved);
        files.Follow(ownerId, moved);
        favorites.Follow(ownerId, moved);
    }

    /// <summary>
    /// Things put in Trash, which stop being shared. A folder an app is kept out of stays so, in case it's put back: what's
    /// in it then was never for the app.
    /// </summary>
    public void Forget(string ownerId, IReadOnlyCollection<string> deleted)
    {
        links.Forget(ownerId, deleted);
        comments.Forget(ownerId, deleted);
        shares.Forget(ownerId, deleted);
        files.Forget(ownerId, deleted);
        favorites.Forget(ownerId, deleted);
    }

    /// <summary>
    /// Whether deleting something would lose more than its file, which is all that Trash can put back: somebody can see it
    /// by a link or because it's shared with them, or has commented on it, or on something in it.
    /// </summary>
    public bool HasMore(string ownerId, string path) =>
        links.Reaching(ownerId, path).Count > 0 || Shared(ownerId).Any(shared => Within(path, shared)) || HasItsOwn(ownerId, path);

    /// <summary>
    /// Whether any of that is of the thing itself, or of something in it, and so ends with it. A folder it's in that's
    /// shared goes on being shared without it.
    /// </summary>
    public bool HasItsOwn(string ownerId, string path) =>
        links.List(ownerId).Any(link => link.AllPaths.Any(shared => Within(shared, path)))
        || Shared(ownerId).Any(shared => Within(shared, path))
        || comments.Any(ownerId, path);

    /// <summary>What this account shares with people here, from Notes and from My files.</summary>
    private IEnumerable<string> Shared(string ownerId) =>
        shares.By(ownerId).Select(share => share.Path).Concat(files.By(ownerId).Select(share => share.Path));

    /// <summary>Whether anybody can see something of this account's by a link, to it or to a folder it's in.</summary>
    public bool IsLinked(string ownerId, string path) => links.Reaching(ownerId, path).Count > 0;

    private static bool Within(string path, string folder) =>
        path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal);
}
