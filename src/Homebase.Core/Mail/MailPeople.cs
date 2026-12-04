using Homebase.Core.Accounts;

namespace Homebase.Core.Mail;

/// <summary>
/// Who has mail here (docs/mail.md, Everybody's own). It's off for a person until an administrator turns it on for
/// them under People. Off, their accounts don't copy or send, and nothing under /api/mail answers them; what's
/// already copied, and the accounts themselves, are kept for when it's on again.
/// </summary>
public sealed class MailPeople(ControlDatabase database)
{
    /// <summary>The person's setting that says mail is on for them, with when it was turned on.</summary>
    internal const string Key = "mail";

    public bool IsOn(string userId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM user_settings WHERE user_id = $user AND key = $key";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", Key);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    /// <summary>Everybody mail is on for, for People to show at once.</summary>
    public IReadOnlySet<string> On()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT user_id FROM user_settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", Key);
        using var reader = command.ExecuteReader();
        var on = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) on.Add(reader.GetString(0));
        return on;
    }

    /// <summary>Turns mail on or off for somebody who has an account here.</summary>
    public void Turn(string userId, bool on)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = on
            // Already on stays on from when it was first turned on.
            ? "INSERT OR IGNORE INTO user_settings(user_id, key, value) VALUES ($user, $key, $value)"
            : "DELETE FROM user_settings WHERE user_id = $user AND key = $key";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", Key);
        command.Parameters.AddWithValue("$value", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }
}
