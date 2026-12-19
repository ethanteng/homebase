using System.Text.Json;
using Homebase.Core.Accounts;
using Homebase.Core.Chat;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Apps;

/// <summary>What it takes to undo a change of an app's.</summary>
/// <param name="Kept">What went into Trash for it: the note from before, or what was deleted.</param>
/// <param name="Notebook">The notebook a note was moved out of, empty for none.</param>
/// <param name="Name">What a notebook was called.</param>
public sealed record AppBack(IReadOnlyList<string>? Kept = null, string? Notebook = null, string? Name = null);

/// <summary>Something an app did to the person's notes or notebooks.</summary>
/// <param name="Path">Where what it changed is now, or was.</param>
/// <param name="LeftAs">What the note says if nobody has touched it since (<see cref="LibraryService.Says"/>).</param>
/// <param name="Undone">Whether it's been undone, which can itself be undone, for a note made or changed.</param>
/// <param name="Seen">Whether the person has put away the line about it on the note.</param>
public sealed record AppChange(
    string Id, string AppId, string AppName, string AppHost, DateTimeOffset At, string Kind, string Path, AppBack Back, string? LeftAs, string? Diff,
    bool Undone, bool Seen)
{
    public const string Made = "made";
    public const string Changed = "changed";
    public const string Deleted = "deleted";
    public const string Moved = "moved";
    public const string BookMade = "book-made";
    public const string BookNamed = "book-named";
    public const string BookDeleted = "book-deleted";

    /// <summary>Whether what it was done to is in Trash: deleted by the app, or made by it and then undone.</summary>
    public bool InTrash => Undone ? Kind is Made or BookMade : Kind is Deleted or BookDeleted;
}

/// <summary>What apps have changed, kept as long as it can be undone (docs/connected-apps.md, Undoing).</summary>
public sealed partial class ConnectedApps
{
    /// <summary>
    /// How long an app can go on changing a note it was the last to change, and have it be one change: it's one thing it was
    /// asked for, however many goes it took, and one thing to undo.
    /// </summary>
    public static readonly TimeSpan SameChange = TimeSpan.FromHours(1);

    /// <summary>Keeps a change, and says so among what the app has done.</summary>
    /// <param name="goesOn">The change this is more of, which it takes the place of.</param>
    /// <param name="what">What it was done to, and <paramref name="detail"/> where that is.</param>
    internal void Changed(string app, string kind, string path, AppBack back, string? leftAs, string? diff, string what, string detail, string? goesOn = null)
    {
        var id = goesOn ?? Ids.New();
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Sql.Run(connection, transaction, """
            INSERT INTO connected_app_changes(id, app_id, at, kind, path, back, left_as, diff)
            SELECT $id, id, $at, $kind, $path, $back, $left, $diff FROM connected_apps WHERE id = $app
            ON CONFLICT (id) DO UPDATE SET at = excluded.at, kind = excluded.kind, path = excluded.path, back = excluded.back,
                left_as = excluded.left_as, diff = excluded.diff, undone = 0, seen = 0
            """, ("$id", id), ("$app", app), ("$at", Sql.Time(Now)), ("$kind", kind), ("$path", path), ("$back", JsonSerializer.Serialize(back)),
            ("$left", leftAs), ("$diff", diff));
        Sql.Run(connection, transaction, "DELETE FROM connected_app_activity WHERE change_id = $id", ("$id", id));
        Note(connection, transaction, app, kind, what, detail, once: false, AppActivity.Notes, id);
        transaction.Commit();
    }

    /// <summary>The app's own last change to a note, if what it's about to do is more of the same.</summary>
    /// <param name="says">What the note says now: if that isn't what the app left, somebody has been at it in between.</param>
    internal AppChange? GoingOn(string app, string path, string says) =>
        Changes("c.app_id = $app AND c.path = $path AND c.undone = 0 AND c.seen = 0 AND c.kind IN ('made', 'changed') AND c.at > $then ORDER BY c.at DESC, c.rowid DESC LIMIT 1",
            ("$app", app), ("$path", path), ("$then", Sql.Time(Now - SameChange))).FirstOrDefault(change => change.LeftAs == says);

    /// <summary>One change of one of this person's apps'.</summary>
    internal AppChange Change(string userId, string id) =>
        Changes("a.user_id = $user AND c.id = $id", ("$user", userId), ("$id", id)).FirstOrDefault()
        ?? throw new LibraryException("That’s too long ago to undo.", "not_found");

    /// <summary>
    /// The last change to each of this person's notes that an app made and they've yet to put away, by where the note is. A
    /// note can have been changed since by other means than this Uncloud, so it's still to be held against what it says.
    /// </summary>
    public IReadOnlyDictionary<string, AppChange> Unseen(string userId) =>
        Changes("a.user_id = $user AND c.undone = 0 AND c.seen = 0 AND c.kind IN ('made', 'changed') ORDER BY c.at, c.rowid", ("$user", userId))
            .GroupBy(change => change.Path, StringComparer.Ordinal).ToDictionary(same => same.Key, same => same.Last(), StringComparer.Ordinal);

    /// <summary>Undone, or done again: where it is now, what that took, and how the note was left.</summary>
    internal void Undone(string id, bool undone, string path, AppBack back, string? leftAs) => Run(
        "UPDATE connected_app_changes SET undone = $undone, path = $path, back = $back, left_as = $left WHERE id = $id",
        ("$undone", undone ? 1 : 0), ("$path", path), ("$back", JsonSerializer.Serialize(back)), ("$left", leftAs), ("$id", id));

    /// <summary>Puts away the line about what apps did to a note: its person has dealt with that, or has gone on writing.</summary>
    public void See(string userId, string path) => Run("""
        UPDATE connected_app_changes SET seen = 1 WHERE path = $path AND seen = 0
            AND app_id IN (SELECT id FROM connected_apps WHERE user_id = $user)
        """, ("$path", path), ("$user", userId));

    private void Run(string command, params (string, object?)[] values)
    {
        using var connection = database.Open();
        Sql.Run(connection, null, command, values);
    }

    private List<AppChange> Changes(string where, params (string, object?)[] values)
    {
        using var connection = database.Open();
        return Changes(connection, null, where, values);
    }

    private static List<AppChange> Changes(SqliteConnection connection, SqliteTransaction? transaction, string where, params (string, object?)[] values) =>
        Sql.Rows(connection, transaction, $"""
            SELECT c.id, c.app_id, a.name, a.host, c.at, c.kind, c.path, c.back, c.left_as, c.diff, c.undone, c.seen
            FROM connected_app_changes c JOIN connected_apps a ON a.id = c.app_id WHERE {where}
            """, reader => new AppChange(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                DateTimeOffset.Parse(reader.GetString(4)), reader.GetString(5), reader.GetString(6),
                JsonSerializer.Deserialize<AppBack>(reader.GetString(7)) ?? new AppBack(), reader.Text(8), reader.Text(9),
                reader.GetInt64(10) != 0, reader.GetInt64(11) != 0), values);
}
