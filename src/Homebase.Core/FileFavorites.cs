using Homebase.Core.Accounts;

namespace Homebase.Core;

/// <summary>
/// The files and folders each person has made favorites of in My files (docs/technical.md, Favorites). They're kept by
/// where each is in that person's own folder, beside the accounts rather than with the files, so nobody else learns of
/// them and nothing about a file changes. One goes with its file when that's moved or renamed here, as a shared link does.
/// A note's favorite is something else: it's the note's own, kept in its page (docs/notes.md).
/// </summary>
public sealed class FileFavorites(ControlDatabase database)
{
    /// <summary>Where each of this account's favorites is, whether or not anything is there just now.</summary>
    public IReadOnlySet<string> Paths(string userId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path FROM file_favorites WHERE user_id = $user";
        command.Parameters.AddWithValue("$user", userId);
        using var reader = command.ExecuteReader();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) paths.Add(reader.GetString(0));
        return paths;
    }

    /// <summary>Makes a favorite of what's at <paramref name="path"/>, which the caller has made sure is this account's.</summary>
    public void Add(string userId, string path)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO file_favorites(user_id, path, added_at) VALUES ($user, $path, $added)";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$added", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    /// <summary>Stops it being one. Nothing needs to be there any more, or ever to have been a favorite.</summary>
    public void Remove(string userId, string path)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM file_favorites WHERE user_id = $user AND path = $path";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$path", string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries)));
        command.ExecuteNonQuery();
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
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var move in moves)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            // substr is 1-based: what follows the old path, kept under the new one.
            command.CommandText = """
                DELETE FROM file_favorites
                WHERE user_id = $user AND (path = $to OR substr(path, 1, length($to) + 1) = $to || '/');
                UPDATE file_favorites SET path = $to || substr(path, length($from) + 1)
                WHERE user_id = $user AND (path = $from OR substr(path, 1, length($from) + 1) = $from || '/');
                """;
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$from", move.From);
            command.Parameters.AddWithValue("$to", move.To);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>
    /// Things deleted from this account's folder. Neither they nor anything in them is a favorite any more, so whatever is
    /// given the same name next doesn't start as one, and they don't come back as favorites from the Trash.
    /// </summary>
    public void Forget(string userId, IEnumerable<string> deleted)
    {
        var gone = deleted.Select(path => path.Trim('/')).Where(path => path.Length > 0).ToArray();
        if (gone.Length == 0) return;
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var path in gone)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM file_favorites
                WHERE user_id = $user AND (path = $path OR substr(path, 1, length($path) + 1) = $path || '/')
                """;
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$path", path);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
