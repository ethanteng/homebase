using Homebase.Core.Accounts;

namespace Homebase.Core.Mail;

/// <summary>A phone to tell of new mail: the address Apple gave the app on it, and whether Apple's sandbox reaches it.</summary>
public sealed record MailDevice(string Token, bool Sandbox);

/// <summary>
/// The phones each person's new-mail notifications go to (docs/mail.md, Notifications), in the control database. Each
/// belongs to the sign-in that registered it and goes with it, so signing out, changing the password, or the session
/// running out stops notifications on that phone without the phone having to say.
/// </summary>
public sealed class MailDevices(ControlDatabase database)
{
    /// <summary>Whether this is shaped like a push address: hex, 32 bytes today, and up to 100 by what Apple says.</summary>
    public static bool IsToken(string? token) =>
        token is { Length: >= 64 and <= 200 } && token.All(char.IsAsciiHexDigit);

    /// <summary>
    /// The phone signed in with this session, at this push address. One for each session. A phone already registered
    /// under another session, as after signing out and in again, or as somebody else, is told only of this one's mail.
    /// </summary>
    public void Register(string userId, string session, string token, bool sandbox, DateTimeOffset now)
    {
        if (!IsToken(token)) throw new LibraryException("That isn’t a push address from Apple.", "invalid");
        token = token.ToLowerInvariant();
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM mail_devices WHERE token = $token AND session <> $session;
            INSERT INTO mail_devices(session, user_id, token, sandbox, added_at) VALUES ($session, $user, $token, $sandbox, $now)
            ON CONFLICT(session) DO UPDATE SET token = excluded.token, sandbox = excluded.sandbox, added_at = excluded.added_at;
            """;
        command.Parameters.AddWithValue("$session", SessionStore.Fingerprint(session));
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$token", token);
        command.Parameters.AddWithValue("$sandbox", sandbox ? 1 : 0);
        command.Parameters.AddWithValue("$now", now.ToString("O"));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>Stops telling the phone signed in with this session, as when notifications are turned off there.</summary>
    public bool Forget(string session) =>
        Execute("DELETE FROM mail_devices WHERE session = $session", "$session", SessionStore.Fingerprint(session)) > 0;

    /// <summary>Stops telling a phone Apple says is gone: the app deleted, or its notifications reset.</summary>
    public void ForgetToken(string token) =>
        Execute("DELETE FROM mail_devices WHERE token = $token", "$token", token.ToLowerInvariant());

    /// <summary>The phones to tell of this person's new mail: those whose sign-in is still good.</summary>
    public IReadOnlyList<MailDevice> For(string userId, DateTimeOffset now)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.token, d.sandbox FROM mail_devices d JOIN sessions s ON s.token_hash = d.session
            WHERE d.user_id = $user AND s.user_id = $user AND s.expires_at > $now
            ORDER BY d.added_at
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$now", now.ToString("O"));
        using var reader = command.ExecuteReader();
        var devices = new List<MailDevice>();
        while (reader.Read()) devices.Add(new MailDevice(reader.GetString(0), reader.GetInt64(1) != 0));
        return devices;
    }

    private int Execute(string sql, string name, string value)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue(name, value);
        return command.ExecuteNonQuery();
    }
}
