using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;
using Homebase.Core.Calendar;
using Homebase.Core.Chat;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Calls;

/// <summary>A room: a call that's always there, at the same address.</summary>
/// <param name="Name">What it's called, or null for somebody's own until they've given it a name.</param>
/// <param name="Path">What its link ends in.</param>
/// <param name="Ask">Whether guests ask to be let in.</param>
/// <param name="Own">Whether it's the one everybody has, which can't be deleted.</param>
public sealed record CallRoom(string Id, string OwnerId, string? Name, string Path, bool Ask, bool Own);

/// <summary>A link to a call that isn't a room's: <c>event</c> or <c>now</c>, and whose it is.</summary>
public sealed record CallLink(string OwnerId, string Kind, DateTimeOffset MadeAt);

/// <summary>
/// Rooms and links to calls (docs/calls.md, Rooms and links), in the control database, so they're in the nightly backup and
/// gone with their person. A room's address can be guessed while its guests ask to be let in, and ends in something random
/// when they don't. Any other link is all there is to getting in, so it's long and random, and only its hash is kept.
/// </summary>
public sealed partial class CallRooms(ControlDatabase database)
{
    public const int MostRooms = 50;
    public const int LongestName = 60;
    public const string Event = "event";
    public const string Now = "now";
    /// <summary>How long the link of a call started there and then goes on opening it.</summary>
    private static readonly TimeSpan NowLasts = TimeSpan.FromDays(1);

    /// <summary>What's after /call/ in a link that isn't a room's: 16 random bytes, as base64url.</summary>
    [GeneratedRegex("^[A-Za-z0-9_-]{22}$")]
    private static partial Regex TokenPattern { get; }

    /// <summary>A link to one, wherever it's written, whichever Uncloud's it is.</summary>
    [GeneratedRegex(@"/call/([A-Za-z0-9_-]{22})(?![A-Za-z0-9_-])")]
    private static partial Regex LinkPattern { get; }

    /// <summary>What the link to a call in this ends in, or null when there isn't one.</summary>
    public static string? TokenIn(string? text) => text is not null && LinkPattern.Match(text) is { Success: true } found ? found.Groups[1].Value : null;

    // Rooms

    /// <summary>Somebody's rooms, their own first, which is made here if they haven't one yet.</summary>
    /// <param name="suggested">What its link could end in: a name they've chosen for their booking links, or one made from theirs.</param>
    public IReadOnlyList<CallRoom> Of(string userId, string? suggested)
    {
        using var connection = database.Open();
        var rooms = Read(connection, "WHERE user_id = $user ORDER BY own DESC, created_at, id", ("$user", userId));
        if (rooms.Any(room => room.Own)) return rooms;
        Free(suggested ?? "", path => Sql.Run(connection, null, """
            INSERT INTO call_rooms(id, user_id, path, own, created_at) VALUES ($id, $user, $path, 1, $now) ON CONFLICT DO NOTHING
            """, ("$id", Ids.New()), ("$user", userId), ("$path", path), ("$now", DateTimeOffset.UtcNow.ToString("O"))) > 0
            // Made by another request in between.
            || Read(connection, "WHERE user_id = $user AND own = 1", ("$user", userId)).Count > 0);
        return Read(connection, "WHERE user_id = $user ORDER BY own DESC, created_at, id", ("$user", userId));
    }

    public CallRoom Add(string userId, string? name)
    {
        var called = Name(name);
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var extra = Sql.Number(connection, transaction, "SELECT COUNT(*) FROM call_rooms WHERE user_id = $user AND own = 0", ("$user", userId));
        // Leave a slot for the personal room, even before its first listing creates it.
        if (extra >= MostRooms - 1)
            throw new LibraryException($"You can have up to {MostRooms} rooms. Delete one first.", "invalid");
        var id = Ids.New();
        Free(BookingWords.From(called, 40), path => Sql.Run(connection, transaction, """
            INSERT INTO call_rooms(id, user_id, name, path, created_at) VALUES ($id, $user, $name, $path, $now) ON CONFLICT DO NOTHING
            """, ("$id", id), ("$user", userId), ("$name", called), ("$path", path), ("$now", DateTimeOffset.UtcNow.ToString("O"))) > 0);
        var room = Read(connection, transaction, "WHERE id = $id", ("$id", id)).Single();
        transaction.Commit();
        return room;
    }

    /// <summary>
    /// Changes what's said of a room and leaves the rest. A new link has something random at its end, so the old one opens
    /// nothing. So does one whose guests stop asking to be let in, since all there is to getting in then is having it.
    /// </summary>
    /// <param name="name">Null to leave it. Somebody's own room can go back to having none.</param>
    public CallRoom Change(string userId, string id, string? name, bool? ask, bool newLink)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var was = Mine(connection, userId, id, transaction);
        var called = name is null ? was.Name : was.Own && string.IsNullOrWhiteSpace(name) ? null : Name(name);
        Sql.Run(connection, transaction, "UPDATE call_rooms SET name = $name, ask = $ask WHERE id = $id AND user_id = $user",
            ("$name", called), ("$ask", ask ?? was.Ask ? 1 : 0), ("$id", id), ("$user", userId));
        if (newLink || (was.Ask && ask == false))
        {
            var words = Ended().Match(was.Path) is { Success: true } ended ? ended.Groups[1].Value : was.Path;
            // As good as never taken, and it's tried again if it is.
            while (Sql.Run(connection, transaction, "UPDATE OR IGNORE call_rooms SET path = $path WHERE id = $id AND user_id = $user",
                       ("$path", $"{words}-{Ending()}"), ("$id", id), ("$user", userId)) == 0) { }
        }
        var room = Mine(connection, userId, id, transaction);
        transaction.Commit();
        return room;
    }

    public CallRoom Remove(string userId, string id)
    {
        using var connection = database.Open();
        var room = Mine(connection, userId, id);
        if (room.Own) throw new LibraryException("Your own room can’t be deleted. You can change its link.", "invalid");
        Sql.Run(connection, null, "DELETE FROM call_rooms WHERE id = $id", ("$id", id));
        return room;
    }

    /// <summary>The room at an address, or null.</summary>
    public CallRoom? Find(string path)
    {
        using var connection = database.Open();
        return Read(connection, "WHERE path = $path", ("$path", path.ToLowerInvariant())).FirstOrDefault();
    }

    public CallRoom? Room(string id)
    {
        using var connection = database.Open();
        return Read(connection, "WHERE id = $id", ("$id", id)).FirstOrDefault();
    }

    // Links

    /// <summary>A new link to a call of this person's, and what it ends in.</summary>
    public string NewLink(string userId, string kind)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        var now = DateTimeOffset.UtcNow;
        using var connection = database.Open();
        Sql.Run(connection, null, "DELETE FROM call_links WHERE kind = 'now' AND created_at < $old", ("$old", (now - NowLasts).ToString("O")));
        Sql.Run(connection, null, "INSERT INTO call_links(token_hash, user_id, kind, created_at) VALUES ($hash, $user, $kind, $now)",
            ("$hash", Hash(token)), ("$user", userId), ("$kind", kind), ("$now", now.ToString("O")));
        return token;
    }

    /// <summary>Whose a link is, or null for one nobody here made, or whose day is over. Whether its event is still there is the calendar's to say.</summary>
    public CallLink? FindLink(string? token)
    {
        if (token is null || !TokenPattern.IsMatch(token)) return null;
        using var connection = database.Open();
        var link = Sql.Rows(connection, null, "SELECT user_id, kind, created_at FROM call_links WHERE token_hash = $hash",
            reader => new CallLink(reader.GetString(0), reader.GetString(1), DateTimeOffset.Parse(reader.GetString(2), System.Globalization.CultureInfo.InvariantCulture)),
            ("$hash", Hash(token))).FirstOrDefault();
        return link is { Kind: Now } && link.MadeAt < DateTimeOffset.UtcNow - NowLasts ? null : link;
    }

    /// <summary>What a link is known by where the link itself isn't to be.</summary>
    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    // Words

    private static string Name(string? name)
    {
        var said = BookingService.Line(name);
        return said.Length is > 0 and <= LongestName ? said
            : throw new LibraryException(said.Length == 0 ? "Give the room a name." : $"Use a name of at most {LongestName} characters.", "invalid");
    }

    /// <summary>Tries these words as an address, then with a number, then with something random, until one is free.</summary>
    private static void Free(string words, Func<string, bool> take)
    {
        words = words.Trim('-');
        if (words.Length < 2) words = "room";
        if (take(words)) return;
        for (var number = 2; number < 10; number++)
            if (take($"{words}-{number}")) return;
        while (!take($"{words}-{Ending()}")) { }
    }

    /// <summary>12 letters and digits that aren't mistaken for one another: 59 bits.</summary>
    private static string Ending() => RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 12);

    [GeneratedRegex("^(.+)-[a-hjkmnp-z2-9]{12}$")]
    private static partial Regex Ended();

    private static CallRoom Mine(SqliteConnection connection, string userId, string id, SqliteTransaction? transaction = null) =>
        Read(connection, transaction, "WHERE id = $id AND user_id = $user", ("$id", id), ("$user", userId)).FirstOrDefault()
        ?? throw new LibraryException("That room isn’t here any more.", "not_found");

    private static List<CallRoom> Read(SqliteConnection connection, string where, params (string, object?)[] values) =>
        Read(connection, null, where, values);

    private static List<CallRoom> Read(SqliteConnection connection, SqliteTransaction? transaction, string where, params (string, object?)[] values) =>
        Sql.Rows(connection, transaction, $"SELECT id, user_id, name, path, ask, own FROM call_rooms {where}",
            reader => new CallRoom(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3),
                reader.GetInt64(4) != 0, reader.GetInt64(5) != 0), values);
}
