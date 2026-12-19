using Homebase.Core.Accounts;
using Homebase.Core.Chat;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Sharing;

public enum NoteShareKind { Note, Notebook, List }

/// <summary>A note, a notebook or a to-do list that somebody shares with another person here.</summary>
/// <param name="Path">What it is, inside its owner's folder. Never shown to whoever it's shared with.</param>
/// <param name="Seen">Whether they've looked at it since.</param>
public sealed record NoteShare(string Id, string OwnerId, string PersonId, string Path, NoteShareKind Kind, ShareAccess Access, bool Seen);

/// <summary>What somebody has made of a note or a list that's another person's, which is theirs alone.</summary>
/// <param name="Place">Where it is among their lists, or null when they haven't put it anywhere.</param>
public sealed record NoteMark(string OwnerId, string Path, bool Favorite, bool Archived, long? Place);

/// <summary>
/// What people here share with each other from Notes and To-dos (docs/notes.md, Sharing with people). It's kept with the
/// accounts and not with anybody's files, and goes with what's shared when that's moved or renamed, as a link does.
/// Nothing here decides who may share what, or whether it's still there: <see cref="Notes.PersonNotes"/> does.
/// </summary>
public sealed class NoteShares(ControlDatabase database)
{
    /// <summary>How many of somebody's latest moves are remembered, for an editor that still has the address from before.</summary>
    private const int MovesKept = 200;

    private readonly Dictionary<string, List<EditedEntry>> _moves = new(StringComparer.Ordinal);

    /// <summary>What's shared with somebody, by whom it's from and the longest shared first.</summary>
    public IReadOnlyList<NoteShare> With(string personId) => Read("person_id = $id", personId);

    /// <summary>What somebody shares.</summary>
    public IReadOnlyList<NoteShare> By(string ownerId) => Read("owner_id = $id", ownerId);

    /// <summary>One that's shared with this person, or null.</summary>
    public NoteShare? Find(string personId, string id) => With(personId).FirstOrDefault(share => share.Id == id);

    /// <summary>
    /// Shares something with somebody, or changes what they can do with it. It's new to them only the first time: being
    /// able to do more or less with it doesn't make it another.
    /// </summary>
    /// <param name="seen">Whether they know of it already, having made it themselves.</param>
    public NoteShare Share(string ownerId, string personId, string path, NoteShareKind kind, ShareAccess access, bool seen = false)
    {
        using var connection = database.Open();
        Sql.Run(connection, null, """
            INSERT INTO note_shares(id, owner_id, person_id, path, kind, access, created_at, seen_at)
            VALUES ($id, $owner, $person, $path, $kind, $access, $now, $seen)
            ON CONFLICT(owner_id, person_id, path) DO UPDATE SET access = excluded.access, kind = excluded.kind
            """, ("$id", Guid.NewGuid().ToString("N")), ("$owner", ownerId), ("$person", personId), ("$path", path),
            ("$kind", kind.ToString().ToLowerInvariant()), ("$access", ShareAccessNames.Name(access)),
            ("$now", Sql.Time(DateTimeOffset.UtcNow)), ("$seen", seen ? Sql.Time(DateTimeOffset.UtcNow) : null));
        return Sql.Rows(connection, null, $"{Columns} WHERE owner_id = $owner AND person_id = $person AND path = $path", Row,
            ("$owner", ownerId), ("$person", personId), ("$path", path)).Single();
    }

    /// <summary>Stops sharing something with somebody, if it was.</summary>
    public void Stop(string ownerId, string personId, string path)
    {
        using var connection = database.Open();
        Sql.Run(connection, null, "DELETE FROM note_shares WHERE owner_id = $owner AND person_id = $person AND path = $path",
            ("$owner", ownerId), ("$person", personId), ("$path", path));
    }

    /// <summary>Whoever it's shared with doesn't want it. It's as though it had never been shared with them.</summary>
    public void Leave(string personId, string id)
    {
        using var connection = database.Open();
        Sql.Run(connection, null, "DELETE FROM note_shares WHERE id = $id AND person_id = $person", ("$id", id), ("$person", personId));
    }

    /// <summary>They've looked at it, so it's not new any more.</summary>
    public void See(string personId, string id)
    {
        using var connection = database.Open();
        Sql.Run(connection, null, "UPDATE note_shares SET seen_at = $now WHERE id = $id AND person_id = $person AND seen_at IS NULL",
            ("$now", Sql.Time(DateTimeOffset.UtcNow)), ("$id", id), ("$person", personId));
    }

    /// <summary>Everything somebody has made of what's other people's.</summary>
    public IReadOnlyList<NoteMark> Marks(string personId)
    {
        using var connection = database.Open();
        return Sql.Rows(connection, null, "SELECT owner_id, path, favorite, archived, place FROM note_marks WHERE person_id = $id",
            row => new NoteMark(row.GetString(0), row.GetString(1), row.GetInt64(2) != 0, row.GetInt64(3) != 0,
                row.IsDBNull(4) ? null : row.GetInt64(4)), ("$id", personId));
    }

    /// <summary>Changes one thing somebody has made of a page, and leaves the rest as it is.</summary>
    public void Mark(string personId, string ownerId, string path, bool? favorite = null, bool? archived = null, long? place = null)
    {
        using var connection = database.Open();
        Sql.Run(connection, null, """
            INSERT INTO note_marks(person_id, owner_id, path, favorite, archived, place)
            VALUES ($person, $owner, $path, IFNULL($favorite, 0), IFNULL($archived, 0), $place)
            ON CONFLICT(person_id, owner_id, path) DO UPDATE SET
                favorite = IFNULL($favorite, favorite), archived = IFNULL($archived, archived), place = IFNULL($place, place)
            """, ("$person", personId), ("$owner", ownerId), ("$path", path), ("$favorite", favorite is { } star ? star ? 1 : 0 : null),
            ("$archived", archived is { } away ? away ? 1 : 0 : null), ("$place", place));
    }

    /// <summary>
    /// Things moved or renamed in this account's folder. Whatever's shared of them, or of what's in them, goes with them, and
    /// so does what people have made of it.
    /// </summary>
    public void Follow(string ownerId, IEnumerable<EditedEntry> moved)
    {
        var moves = moved.Where(move => move.From != move.To).ToArray();
        if (moves.Length == 0) return;
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var move in moves)
            foreach (var table in Tables)
                // What's still said of the new name is of something that isn't there any more, or this couldn't have it.
                Sql.Run(connection, transaction, $"""
                    UPDATE OR REPLACE {table} SET path = CASE WHEN path = $from THEN $to ELSE $to || substr(path, length($from) + 1) END
                    WHERE owner_id = $owner AND {Within("$from")}
                    """, ("$owner", ownerId), ("$from", move.From), ("$to", move.To));
        transaction.Commit();
        lock (_moves)
        {
            if (!_moves.TryGetValue(ownerId, out var kept)) _moves[ownerId] = kept = [];
            kept.AddRange(moves);
            if (kept.Count > MovesKept) kept.RemoveRange(0, kept.Count - MovesKept);
        }
    }

    /// <summary>Things deleted from this account's folder, which nobody is shared any more, nor once they're back from Trash.</summary>
    public void Forget(string ownerId, IEnumerable<string> deleted)
    {
        var gone = deleted.Select(path => path.Trim('/')).Where(path => path.Length > 0).ToArray();
        if (gone.Length == 0) return;
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var path in gone)
            foreach (var table in Tables)
                Sql.Run(connection, transaction, $"DELETE FROM {table} WHERE owner_id = $owner AND {Within("$path")}",
                    ("$owner", ownerId), ("$path", path));
        transaction.Commit();
    }

    /// <summary>
    /// Where something that was here has gone lately, or null when it hasn't moved as far as is known: a note in a shared
    /// notebook is named for its title by its owner while somebody else has it open under the name before.
    /// </summary>
    public string? Moved(string ownerId, string path)
    {
        var now = path;
        lock (_moves)
            foreach (var move in _moves.GetValueOrDefault(ownerId) ?? [])
                if (now == move.From) now = move.To;
                else if (now.StartsWith(move.From + "/", StringComparison.Ordinal)) now = move.To + now[move.From.Length..];
        return now == path ? null : now;
    }

    private static readonly string[] Tables = ["note_shares", "note_marks"];

    private static string Within(string path) => $"(path = {path} OR substr(path, 1, length({path}) + 1) = {path} || '/')";

    private const string Columns = "SELECT id, owner_id, person_id, path, kind, access, seen_at IS NOT NULL FROM note_shares";

    private IReadOnlyList<NoteShare> Read(string where, string id)
    {
        using var connection = database.Open();
        return Sql.Rows(connection, null, $"{Columns} WHERE {where} ORDER BY owner_id, created_at, id", Row, ("$id", id));
    }

    private static NoteShare Row(SqliteDataReader row) => new(row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3),
        row.GetString(4) switch { "notebook" => NoteShareKind.Notebook, "list" => NoteShareKind.List, _ => NoteShareKind.Note },
        // A word from a newer version is taken as the least there is.
        row.GetString(5) switch { "comment" => ShareAccess.Comment, "edit" => ShareAccess.Edit, _ => ShareAccess.View },
        row.GetInt64(6) != 0);
}
