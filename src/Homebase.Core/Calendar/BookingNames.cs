using System.Security.Cryptography;
using System.Text;
using Homebase.Core.Accounts;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Calendar;

/// <summary>
/// Whose booking page is whose, in the host's own database, so one is found without opening everybody's calendar
/// (docs/calendar.md, Names in the address): the name each person chose, any they had before, what bookers see them
/// called, and each booker's link to their own booking.
/// </summary>
public sealed class BookingNames(ControlDatabase database)
{
    /// <summary>What somebody said to call them, kept only while it isn't what they'd be called anyway.</summary>
    private const string ShownKey = "booking_shown";

    private const int MostShown = 100;

    /// <summary>The name this person's links are made with, or null until they've chosen one.</summary>
    public string? NameOf(string userId)
    {
        using var connection = database.Open();
        using var command = Command(connection, "SELECT name FROM booking_names WHERE user_id = $user AND current = 1", ("$user", userId));
        return command.ExecuteScalar() as string;
    }

    /// <summary>Everybody who has chosen one, and so can have links out there.</summary>
    public IReadOnlySet<string> Chosen()
    {
        using var connection = database.Open();
        using var command = Command(connection, "SELECT user_id FROM booking_names WHERE current = 1 AND user_id IS NOT NULL");
        using var reader = command.ExecuteReader();
        var people = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) people.Add(reader.GetString(0));
        return people;
    }

    /// <summary>Whose a name is, now or before, with the name their links have now. Null for one nobody here has, or whose owner has gone.</summary>
    public (string UserId, string Name)? Find(string? name)
    {
        if (!BookingWords.IsName(name)) return null;
        using var connection = database.Open();
        using var command = Command(connection, """
            SELECT now.user_id, now.name FROM booking_names asked JOIN booking_names now ON now.user_id = asked.user_id AND now.current = 1
            WHERE asked.name = $name
            """, ("$name", name));
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), reader.GetString(1)) : null;
    }

    /// <summary>Why this person can't have a name, in words, or null when they can.</summary>
    public string? WhyNot(string userId, string? name)
    {
        using var connection = database.Open();
        return WhyNot(connection, null, userId, name);
    }

    private static string? WhyNot(SqliteConnection connection, SqliteTransaction? transaction, string userId, string? name)
    {
        if (!BookingWords.IsName(name)) return "Use 2 to 40 lower-case letters, digits and hyphens, starting with a letter.";
        if (BookingWords.IsKept(name!)) return "Uncloud keeps that name for itself. Choose another.";
        using var command = Command(connection, "SELECT username FROM users WHERE id = $user", ("$user", userId));
        command.Transaction = transaction;
        if (command.ExecuteScalar() is string username && username.Equals(name, StringComparison.OrdinalIgnoreCase))
            return "That’s the username you sign in with, which is better kept to yourself. Choose another.";
        using var taken = Command(connection, "SELECT COUNT(*) FROM booking_names WHERE name = $name AND user_id IS NOT $user", ("$name", name), ("$user", userId));
        taken.Transaction = transaction;
        return Convert.ToInt64(taken.ExecuteScalar()) > 0 ? "Somebody else here has that name. Choose another." : null;
    }

    /// <summary>
    /// What to call somebody to whoever books them: what they said to, or else what their account shows. One that was never
    /// given a name shows its username, which is half of signing in, so theirs is made from the name in their links
    /// instead, and is null until they have one.
    /// </summary>
    public string? Shown(UserAccount owner)
    {
        using var connection = database.Open();
        using var command = Command(connection, "SELECT value FROM user_settings WHERE user_id = $user AND key = $key", ("$user", owner.Id), ("$key", ShownKey));
        return command.ExecuteScalar() as string ?? Unsaid(owner, NameOf(owner.Id));
    }

    private static string? Unsaid(UserAccount owner, string? name) => owner.DisplayName.Equals(owner.Username, StringComparison.OrdinalIgnoreCase)
        ? name is null ? null : string.Join(' ', name.Split('-').Select(word => char.ToUpperInvariant(word[0]) + word[1..]))
        : owner.DisplayName;

    /// <summary>Gives this person a name. The one they had goes on leading to them.</summary>
    /// <param name="shown">What bookers see them called: null leaves it as it is, and nothing but spaces goes back to what it would be.</param>
    public void Choose(UserAccount owner, string? name, string? shown = null)
    {
        var userId = owner.Id;
        name = name?.Trim();
        if (shown is not null) shown = BookingService.Line(shown);
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (WhyNot(connection, transaction, userId, name) is { } why) throw new LibraryException(why, "invalid");
        // The same as it would be anyway isn't kept, so an account given another name is still called by it, however long it is.
        var unsaid = shown is "" || shown == BookingService.Line(Unsaid(owner, name));
        if (!unsaid && shown?.Length > MostShown) throw new LibraryException($"Use a name of at most {MostShown} characters.", "invalid");
        Execute("UPDATE booking_names SET current = 0 WHERE user_id = $user AND current = 1", ("$user", userId));
        Execute("""
            INSERT INTO booking_names(name, user_id, current, created_at) VALUES ($name, $user, 1, $now)
            ON CONFLICT(name) DO UPDATE SET current = 1
            """, ("$name", name), ("$user", userId), ("$now", DateTimeOffset.UtcNow.ToString("O")));
        if (unsaid)
            Execute("DELETE FROM user_settings WHERE user_id = $user AND key = $key", ("$user", userId), ("$key", ShownKey));
        else if (shown is not null)
            Execute("""
                INSERT INTO user_settings(user_id, key, value) VALUES ($user, $key, $value)
                ON CONFLICT(user_id, key) DO UPDATE SET value = excluded.value
                """, ("$user", userId), ("$key", ShownKey), ("$value", shown));
        transaction.Commit();

        void Execute(string text, params (string, object?)[] parameters)
        {
            using var command = Command(connection, text, parameters);
            command.Transaction = transaction;
            command.ExecuteNonQuery();
        }
    }

    /// <summary>A name to offer this person: from what their account is called, and one they could have.</summary>
    public string? Suggest(string userId, string displayName)
    {
        // Their first name, or all of it, or with a number: whichever is free first.
        var whole = BookingWords.From(displayName, 34);
        var first = whole.Split('-')[0];
        return new[] { first, whole }.Concat(Enumerable.Range(2, 8).Select(number => $"{whole}-{number}"))
            .FirstOrDefault(name => WhyNot(userId, name) is null);
    }

    // Bookers' links

    /// <summary>A new token for a booker's link: 32 random bytes, as a shared link's are. Only its hash is kept here.</summary>
    internal static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal void AddLink(string token, string userId, string booking)
    {
        using var connection = database.Open();
        using var command = Command(connection, "INSERT OR REPLACE INTO booking_manage(token_hash, user_id, booking_id) VALUES ($hash, $user, $booking)",
            ("$hash", Hash(token)), ("$user", userId), ("$booking", booking));
        command.ExecuteNonQuery();
    }

    internal void RemoveLink(string token)
    {
        using var connection = database.Open();
        using var command = Command(connection, "DELETE FROM booking_manage WHERE token_hash = $hash", ("$hash", Hash(token)));
        command.ExecuteNonQuery();
    }

    /// <summary>Which booking a booker's link is to, and whose calendar it's in.</summary>
    internal (string UserId, string Booking)? FindLink(string? token)
    {
        if (token is not { Length: 43 }) return null;
        using var connection = database.Open();
        using var command = Command(connection, "SELECT user_id, booking_id FROM booking_manage WHERE token_hash = $hash", ("$hash", Hash(token)));
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), reader.GetString(1)) : null;
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static SqliteCommand Command(SqliteConnection connection, string text, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = text;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
}
