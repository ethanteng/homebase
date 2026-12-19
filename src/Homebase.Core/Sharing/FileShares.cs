using System.Collections.Concurrent;
using Homebase.Core.Accounts;
using Homebase.Core.Chat;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Sharing;

/// <summary>A file or a folder that somebody shares with another person here.</summary>
/// <param name="Path">Where it is in its owner's folder. Never shown to whoever it's shared with.</param>
/// <param name="Seen">Whether they've looked at it since.</param>
public sealed record SharedFile(string Id, string OwnerId, string PersonId, string Path, ShareAccess Access, bool Seen);

/// <summary>
/// The files and folders people here share with each other from My files (docs/technical.md, Sharing with people here). It's
/// kept with the accounts and not with anybody's files, and goes with what's shared when that's moved or renamed, as a link
/// does. Nothing here decides who may share what, or whether it's still there: <see cref="PersonFiles"/> does. What's in
/// Notes is shared there (<see cref="NoteShares"/>), however somebody came to share it.
/// </summary>
public sealed class FileShares(ControlDatabase database)
{
    private readonly ConcurrentDictionary<string, object> _changes = new(StringComparer.Ordinal);

    // Final upload placement is synchronous. Hold the same owner's turn as share changes for that short phase only,
    // after the library edit locks have been acquired.
    internal IDisposable PlacementTurn(string ownerId)
    {
        var gate = _changes.GetOrAdd(ownerId, _ => new object());
        Monitor.Enter(gate);
        return new Turn(gate);
    }

    private sealed class Turn(object gate) : IDisposable
    {
        public void Dispose() => Monitor.Exit(gate);
    }

    private static readonly string[] Tables = ["file_shares", "file_share_favorites", "file_share_companions"];

    /// <summary>What's shared with somebody, by whom it's from and the longest shared first.</summary>
    public IReadOnlyList<SharedFile> With(string personId) => Read("person_id = $id", personId);

    /// <summary>What somebody shares.</summary>
    public IReadOnlyList<SharedFile> By(string ownerId) => Read("owner_id = $id", ownerId);

    /// <summary>
    /// Shares something with somebody, or changes what they can do with it. It's new to them only the first time: being
    /// able to do more or less with it doesn't make it another.
    /// </summary>
    /// <param name="seen">Whether they know of it already, having made it themselves.</param>
    public SharedFile Share(string ownerId, string personId, string path, ShareAccess access, bool seen = false,
        IReadOnlyList<string>? companions = null)
    {
        using var turn = PlacementTurn(ownerId);
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var id = Guid.NewGuid().ToString("N");
        var now = Sql.Time(DateTimeOffset.UtcNow);
        Sql.Run(connection, transaction, """
            INSERT INTO file_shares(id, owner_id, person_id, path, access, created_at, seen_at)
            VALUES ($id, $owner, $person, $path, $access, $now, $seen)
            ON CONFLICT(owner_id, person_id, path) DO UPDATE SET access = excluded.access
            """, ("$id", id), ("$owner", ownerId), ("$person", personId), ("$path", path),
            ("$access", ShareAccessNames.Name(access)), ("$now", now), ("$seen", seen ? now : null));
        var share = Sql.Rows(connection, transaction, $"{Columns} WHERE owner_id = $owner AND person_id = $person AND path = $path", Row,
            ("$owner", ownerId), ("$person", personId), ("$path", path)).Single();
        // Once a page is shared, its current HTML may have been written by a recipient. Retain only the companion
        // grants already approved, even when the owner shares it with another person.
        if (share.Id == id && companions is not null)
        {
            var earlier = Sql.Rows(connection, transaction, """
                SELECT DISTINCT c.path FROM file_shares s
                LEFT JOIN file_share_companions c ON c.share_id = s.id
                WHERE s.owner_id = $owner AND s.path = $path AND s.id <> $id
                """, row => row.IsDBNull(0) ? null : row.GetString(0),
                ("$owner", ownerId), ("$path", path), ("$id", id));
            var approved = earlier.Count > 0 ? earlier.OfType<string>() : companions;
            foreach (var companion in approved)
                Sql.Run(connection, transaction, "INSERT INTO file_share_companions(share_id, owner_id, path) VALUES ($share, $owner, $path)",
                    ("$share", id), ("$owner", ownerId), ("$path", companion));
        }
        transaction.Commit();
        return share;
    }

    /// <summary>The companion folders approved for a particular page share.</summary>
    public IReadOnlyList<string> Companions(string shareId)
    {
        using var connection = database.Open();
        return Sql.Rows(connection, null, "SELECT path FROM file_share_companions WHERE share_id = $id",
            row => row.GetString(0), ("$id", shareId));
    }

    /// <summary>Stops sharing something with somebody, if it was.</summary>
    public void Stop(string ownerId, string personId, string path)
    {
        using var turn = PlacementTurn(ownerId);
        using var connection = database.Open();
        Sql.Run(connection, null, "DELETE FROM file_shares WHERE owner_id = $owner AND person_id = $person AND path = $path",
            ("$owner", ownerId), ("$person", personId), ("$path", path));
    }

    /// <summary>Whoever it's shared with doesn't want it. It's as though it had never been shared with them.</summary>
    public void Leave(string personId, string id)
    {
        if (With(personId).FirstOrDefault(share => share.Id == id) is not { } share) return;
        using var turn = PlacementTurn(share.OwnerId);
        using var connection = database.Open();
        Sql.Run(connection, null, "DELETE FROM file_shares WHERE id = $id AND person_id = $person", ("$id", id), ("$person", personId));
    }

    /// <summary>They've looked at it, so it's not new any more.</summary>
    public void See(string personId, string id)
    {
        using var connection = database.Open();
        Sql.Run(connection, null, "UPDATE file_shares SET seen_at = $now WHERE id = $id AND person_id = $person AND seen_at IS NULL",
            ("$now", Sql.Time(DateTimeOffset.UtcNow)), ("$id", id), ("$person", personId));
    }

    /// <summary>What somebody has made a favorite of that's other people's: whose each is, and where it is in their folder.</summary>
    public IReadOnlyList<(string OwnerId, string Path)> Favorites(string personId)
    {
        using var connection = database.Open();
        return Sql.Rows(connection, null, "SELECT owner_id, path FROM file_share_favorites WHERE person_id = $id ORDER BY path",
            row => (row.GetString(0), row.GetString(1)), ("$id", personId));
    }

    /// <summary>
    /// Makes something of somebody else's a favorite of this person's, or stops it being one. It's kept here and not with
    /// their own (<see cref="FileFavorites"/>), since it's where its owner has it, and goes with it when they move it.
    /// </summary>
    public void Favorite(string personId, string ownerId, string path, bool favorite)
    {
        using var connection = database.Open();
        Sql.Run(connection, null, favorite
                ? "INSERT OR IGNORE INTO file_share_favorites(person_id, owner_id, path) VALUES ($person, $owner, $path)"
                : "DELETE FROM file_share_favorites WHERE person_id = $person AND owner_id = $owner AND path = $path",
            ("$person", personId), ("$owner", ownerId), ("$path", path));
    }

    /// <summary>
    /// Things moved or renamed in this account's folder. Whatever's shared of them, or of what's in them, goes with them, and
    /// so does whose favorites they are.
    /// </summary>
    public void Follow(string ownerId, IEnumerable<EditedEntry> moved)
    {
        using var turn = PlacementTurn(ownerId);
        OwnersPaths.Follow(database, Tables, ownerId, moved);
    }

    /// <summary>Things deleted from this account's folder, which nobody is shared any more, nor once they're back from Trash.</summary>
    public void Forget(string ownerId, IEnumerable<string> deleted)
    {
        using var turn = PlacementTurn(ownerId);
        OwnersPaths.Forget(database, Tables, ownerId, deleted);
    }

    private const string Columns = "SELECT id, owner_id, person_id, path, access, seen_at IS NOT NULL FROM file_shares";

    private IReadOnlyList<SharedFile> Read(string where, string id)
    {
        using var connection = database.Open();
        return Sql.Rows(connection, null, $"{Columns} WHERE {where} ORDER BY owner_id, created_at, id", Row, ("$id", id));
    }

    private static SharedFile Row(SqliteDataReader row) => new(row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3),
        ShareAccessNames.Kept(row.GetString(4)), row.GetInt64(5) != 0);
}

/// <summary>What's kept of one person's things by where each is in their folder, in tables with an owner and a path.</summary>
internal static class OwnersPaths
{
    /// <summary>Things moved or renamed: what's kept of them, or of what's in them, is of where they are now.</summary>
    /// <returns>The ones that did go somewhere.</returns>
    public static EditedEntry[] Follow(ControlDatabase database, string[] tables, string ownerId, IEnumerable<EditedEntry> moved)
    {
        var moves = moved.Where(move => move.From != move.To).ToArray();
        if (moves.Length == 0) return moves;
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var move in moves)
            foreach (var table in tables)
                // What's still said of the new name is of something that isn't there any more, or this couldn't have it.
                Sql.Run(connection, transaction, $"""
                    UPDATE OR REPLACE {table} SET path = CASE WHEN path = $from THEN $to ELSE $to || substr(path, length($from) + 1) END
                    WHERE owner_id = $owner AND {Within("$from")}
                    """, ("$owner", ownerId), ("$from", move.From), ("$to", move.To));
        transaction.Commit();
        return moves;
    }

    /// <summary>Things deleted: nothing is kept of them, nor of what was in them.</summary>
    public static void Forget(ControlDatabase database, string[] tables, string ownerId, IEnumerable<string> deleted)
    {
        var gone = deleted.Select(path => path.Trim('/')).Where(path => path.Length > 0).ToArray();
        if (gone.Length == 0) return;
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var path in gone)
            foreach (var table in tables)
                Sql.Run(connection, transaction, $"DELETE FROM {table} WHERE owner_id = $owner AND {Within("$path")}",
                    ("$owner", ownerId), ("$path", path));
        transaction.Commit();
    }

    private static string Within(string path) => $"(path = {path} OR substr(path, 1, length({path}) + 1) = {path} || '/')";
}
