using System.Collections.Concurrent;
using Homebase.Core.Accounts;
using Microsoft.Data.Sqlite;

namespace Homebase.Core;

/// <summary>
/// The files and folders each person has made favorites of in My files (docs/technical.md, Favorites). They're kept by
/// where each is in that person's own folder, beside the accounts rather than with the files, so nobody else learns of
/// them and nothing about a file changes. One goes with its file when that's moved or renamed here, as a shared link does.
/// Two places are the same one when the drive they're on says so: whatever their capitals on most Macs, and not on Linux.
/// A note's favorite is something else: it's the note's own, kept in its page (docs/notes.md).
/// </summary>
public sealed class FileFavorites(ControlDatabase database, HostService host)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _turns = new(StringComparer.Ordinal);

    /// <summary>How long listing favorites, or changing one, waits for files being moved or deleted.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    /// <summary>
    /// A turn at moving or deleting this account's files, held until their favorites have followed. Otherwise a star given
    /// to a file where it has just gone could be taken for one left there by something else.
    /// </summary>
    public async Task<IDisposable> TurnAsync(string userId, CancellationToken cancellationToken)
    {
        var turns = Turns(userId);
        await turns.WaitAsync(cancellationToken);
        return new Turn(turns);
    }

    /// <summary>
    /// The same for listing favorites or changing one, but only for as long as a move takes. Files wait their turn behind a
    /// copy, which can take an hour, and nothing has been moved until it's over, so there's nothing to wait for.
    /// </summary>
    public async Task<IDisposable> BriefTurnAsync(string userId, CancellationToken cancellationToken)
    {
        var turns = Turns(userId);
        return new Turn(await turns.WaitAsync(Patience, cancellationToken) ? turns : null);
    }

    private SemaphoreSlim Turns(string userId) => _turns.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));

    private sealed class Turn(SemaphoreSlim? turns) : IDisposable
    {
        public void Dispose() => turns?.Release();
    }

    /// <summary>Where each of this account's favorites is, whether or not anything is there just now.</summary>
    public IReadOnlySet<string> Paths(string userId)
    {
        using var connection = database.Open();
        return Read(connection, null, userId).ToHashSet(StringComparer.FromComparison(Names));
    }

    /// <summary>Makes a favorite of what's at <paramref name="path"/>, which the caller has made sure is this account's.</summary>
    public void Add(string userId, string path) => Change(userId, (names, paths, change) =>
    {
        if (paths.Any(kept => kept.Equals(path, names))) return;
        change(null, path);
    });

    /// <summary>Stops it being one. Nothing needs to be there any more, or ever to have been a favorite.</summary>
    public void Remove(string userId, string path)
    {
        var place = string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries));
        Change(userId, (names, paths, change) =>
        {
            foreach (var kept in paths.Where(kept => kept.Equals(place, names)).ToArray()) change(kept, null);
        });
    }

    /// <summary>
    /// Things moved or renamed in this account's folder: whichever of them, or of what's in them, are favorites still are.
    /// Nothing was where each has gone, or it couldn't have gone there, so a favorite still kept for that place was of
    /// something that has since left by a route Uncloud didn't see, and what's there now isn't one because that was.
    /// </summary>
    public void Follow(string userId, IEnumerable<EditedEntry> moved)
    {
        var moves = moved.Where(move => move.From != move.To).ToArray();
        if (moves.Length == 0) return;
        Change(userId, (names, paths, change) =>
        {
            foreach (var move in moves)
            {
                // A change of capitals alone goes to the place it came from, as far as some drives are concerned.
                var going = paths.Where(kept => Within(kept, move.From, names)).ToArray();
                foreach (var kept in paths.Except(going).Where(kept => Within(kept, move.To, names)).ToArray()) change(kept, null);
                foreach (var kept in going) change(kept, move.To + kept[move.From.Length..]);
            }
        });
    }

    /// <summary>
    /// Things deleted from this account's folder. Neither they nor anything in them is a favorite any more, so whatever is
    /// given the same name next doesn't start as one, and they don't come back as favorites from the Trash.
    /// </summary>
    public void Forget(string userId, IEnumerable<string> deleted)
    {
        var gone = deleted.Select(path => path.Trim('/')).Where(path => path.Length > 0).ToArray();
        if (gone.Length == 0) return;
        Change(userId, (names, paths, change) =>
        {
            foreach (var kept in paths.Where(kept => gone.Any(path => Within(kept, path, names))).ToArray()) change(kept, null);
        });
    }

    /// <summary>How names compare on the drive everybody's files are on.</summary>
    private StringComparison Names =>
        host.RootPath is { } root ? PathPolicy.NamesAt(Path.Combine(root, UserPaths.UsersDirectory)) : StringComparison.Ordinal;

    private static bool Within(string path, string folder, StringComparison names) =>
        path.Equals(folder, names) || path.StartsWith(folder + "/", names);

    /// <summary>
    /// Changes this account's favorites in one go: from what's kept to where it's kept from now on, either being null for
    /// one that's new or that goes. What's kept is as the changes so far have left it.
    /// </summary>
    private void Change(string userId, Action<StringComparison, IReadOnlyList<string>, Action<string?, string?>> change)
    {
        var names = Names;
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var paths = Read(connection, transaction, userId);
        change(names, paths, (from, to) =>
        {
            paths.RemoveAll(path => path == from || path == to);
            if (to is not null) paths.Add(to);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = (from, to) switch
            {
                (null, _) => "INSERT INTO file_favorites(user_id, path, added_at) VALUES ($user, $to, $now)",
                (_, null) => "DELETE FROM file_favorites WHERE user_id = $user AND path = $from",
                _ => "UPDATE OR REPLACE file_favorites SET path = $to WHERE user_id = $user AND path = $from"
            };
            command.Parameters.AddWithValue("$user", userId);
            if (from is not null) command.Parameters.AddWithValue("$from", from);
            if (to is not null) command.Parameters.AddWithValue("$to", to);
            if (from is null) command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
        });
        transaction.Commit();
    }

    private static List<string> Read(SqliteConnection connection, SqliteTransaction? transaction, string userId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT path FROM file_favorites WHERE user_id = $user";
        command.Parameters.AddWithValue("$user", userId);
        using var reader = command.ExecuteReader();
        var paths = new List<string>();
        while (reader.Read()) paths.Add(reader.GetString(0));
        return paths;
    }
}
