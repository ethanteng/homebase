using Homebase.Core.Accounts;
using Homebase.Core.Chat;
using Homebase.Core.Pages;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Sharing;

public enum NoteShareKind { Note, Notebook, List }

/// <summary>A note, a notebook or a to-do list that somebody shares with another person here.</summary>
/// <param name="Path">What it is, inside its owner's folder. Never shown to whoever it's shared with.</param>
/// <param name="Seen">Whether they've looked at it since.</param>
/// <param name="Files">Whether it was shared from My files, and so is in theirs as well as in Notes or To-dos.</param>
public sealed record NoteShare(
    string Id, string OwnerId, string PersonId, string Path, NoteShareKind Kind, ShareAccess Access, bool Seen, bool Files = false)
{
    /// <summary>
    /// It as something in the files of whoever has it, or null when it's only in Notes. The folder of all of an app's notes is
    /// shared as a notebook for the notes straight in it, and not for everything it holds.
    /// </summary>
    internal SharedFile? InFiles => Files && !IsPartOfFolder(Kind, Path)
        ? new SharedFile(Id, OwnerId, PersonId, Path, Access, Seen, Kind) : null;

    /// <summary>Whether it's only the notes straight in a folder that are shared, and not the folder with everything in it.</summary>
    internal static bool IsPartOfFolder(NoteShareKind kind, string path) => kind == NoteShareKind.Notebook
        && Notes.NotesService.Areas.Any(area => area.Folder.Equals(path, StringComparison.OrdinalIgnoreCase));
}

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
    /// able to do more or less with it doesn't make it another. Nor does being notes: a folder that was shared as files before
    /// there was a note in it is the same share, by the address they have for it, and in their files still. The folder of all
    /// of an app's notes isn't the same thing as the notes straight in it, and can be shared as both.
    /// </summary>
    /// <param name="seen">Whether they know of it already, having made it themselves.</param>
    /// <param name="files">Whether it's shared from My files. Once it has been it stays in theirs, wherever it's changed from.</param>
    public NoteShare Share(
        string ownerId, string personId, string path, NoteShareKind kind, ShareAccess access, bool seen = false, bool files = false)
    {
        using var turn = database.Sharing.Take(ownerId);
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var now = Sql.Time(DateTimeOffset.UtcNow);
        var (was, since, looked) = NoteShare.IsPartOfFolder(kind, path) ? default : Sql.Rows(connection, transaction,
            "SELECT id, created_at, seen_at FROM file_shares WHERE owner_id = $owner AND person_id = $person AND path = $path",
            row => ((string?)row.GetString(0), row.GetString(1), row.IsDBNull(2) ? null : row.GetString(2)),
            ("$owner", ownerId), ("$person", personId), ("$path", path)).FirstOrDefault();
        Sql.Run(connection, transaction, """
            INSERT INTO note_shares(id, owner_id, person_id, path, kind, access, created_at, seen_at, in_files)
            VALUES ($id, $owner, $person, $path, $kind, $access, $now, $seen, $files)
            ON CONFLICT(owner_id, person_id, path) DO UPDATE SET access = excluded.access, kind = excluded.kind,
                seen_at = IFNULL(seen_at, excluded.seen_at), in_files = MAX(in_files, excluded.in_files)
            """, ("$id", was ?? Guid.NewGuid().ToString("N")), ("$owner", ownerId), ("$person", personId), ("$path", path),
            ("$kind", kind.ToString().ToLowerInvariant()), ("$access", ShareAccessNames.Name(access)),
            ("$now", since ?? now), ("$seen", looked ?? (seen ? now : null)), ("$files", files || was is not null ? 1 : 0));
        if (was is not null) Sql.Run(connection, transaction, "DELETE FROM file_shares WHERE id = $id", ("$id", was));
        var share = Sql.Rows(connection, transaction, $"{Columns} WHERE owner_id = $owner AND person_id = $person AND path = $path", Row,
            ("$owner", ownerId), ("$person", personId), ("$path", path)).Single();
        transaction.Commit();
        return share;
    }

    /// <summary>Stops sharing something with somebody, if it was.</summary>
    public void Stop(string ownerId, string personId, string path)
    {
        using var turn = database.Sharing.Take(ownerId);
        using var connection = database.Open();
        Sql.Run(connection, null, "DELETE FROM note_shares WHERE owner_id = $owner AND person_id = $person AND path = $path",
            ("$owner", ownerId), ("$person", personId), ("$path", path));
    }

    /// <summary>Whoever it's shared with doesn't want it. It's as though it had never been shared with them.</summary>
    public void Leave(string personId, string id)
    {
        if (Find(personId, id) is not { } share) return;
        using var turn = database.Sharing.Take(share.OwnerId);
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
        using var turn = database.Sharing.Take(ownerId);
        var moves = OwnersPaths.Follow(database, Tables, ownerId, moved);
        if (moves.Length == 0) return;
        lock (_moves)
        {
            if (!_moves.TryGetValue(ownerId, out var kept)) _moves[ownerId] = kept = [];
            kept.AddRange(moves);
            if (kept.Count > MovesKept) kept.RemoveRange(0, kept.Count - MovesKept);
        }
    }

    /// <summary>
    /// Things deleted from this account's folder, which nobody is shared any more, nor once they're back from Trash. A folder
    /// that was a deleted page's own isn't that of the next page to have its name.
    /// </summary>
    public void Forget(string ownerId, IReadOnlyCollection<string> deleted)
    {
        using var turn = database.Sharing.Take(ownerId);
        OwnersPaths.Forget(database, Tables, ownerId, deleted);
        using var connection = database.Open();
        foreach (var folder in deleted.Where(PageSource.IsPage).SelectMany(PageSource.Companions))
            Sql.Run(connection, null, "DELETE FROM note_folders WHERE owner_id = $owner AND path = $path", ("$owner", ownerId), ("$path", folder));
    }

    /// <summary>
    /// Keeps that folders beside notes of somebody's are those notes' own. Only for what nobody else can have had a hand in:
    /// <see cref="Notes.PersonNotes"/> knows when that is.
    /// </summary>
    public void Own(string ownerId, IEnumerable<string> folders)
    {
        using var connection = database.Open();
        foreach (var folder in folders)
            Sql.Run(connection, null, "INSERT OR IGNORE INTO note_folders(owner_id, path) VALUES ($owner, $path)", ("$owner", ownerId), ("$path", folder));
    }

    /// <summary>Whether a folder of somebody's is known to be the own of the note it's beside.</summary>
    public bool Owns(string ownerId, string folder)
    {
        using var connection = database.Open();
        return Sql.Rows(connection, null, "SELECT 1 FROM note_folders WHERE owner_id = $owner AND path = $path", row => row.GetInt64(0),
            ("$owner", ownerId), ("$path", folder)).Count > 0;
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

    private static readonly string[] Tables = ["note_shares", "note_marks", "note_folders"];

    private const string Columns = "SELECT id, owner_id, person_id, path, kind, access, seen_at IS NOT NULL, in_files FROM note_shares";

    private IReadOnlyList<NoteShare> Read(string where, string id)
    {
        using var connection = database.Open();
        return Sql.Rows(connection, null, $"{Columns} WHERE {where} ORDER BY owner_id, created_at, id", Row, ("$id", id));
    }

    private static NoteShare Row(SqliteDataReader row) => new(row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3),
        row.GetString(4) switch { "notebook" => NoteShareKind.Notebook, "list" => NoteShareKind.List, _ => NoteShareKind.Note },
        ShareAccessNames.Kept(row.GetString(5)), row.GetInt64(6) != 0, row.GetInt64(7) != 0);
}
