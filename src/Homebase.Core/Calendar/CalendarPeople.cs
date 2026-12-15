using Homebase.Core.Accounts;

namespace Homebase.Core.Calendar;

/// <summary>
/// Who has a calendar here (docs/calendar.md, Everybody's own). It's off for a person until an administrator turns it
/// on for them under People, as Mail is. Off, their accounts aren't copied, and nothing under /api/calendar answers
/// them; what's already copied, and the accounts themselves, are kept for when it's on again.
/// </summary>
public sealed class CalendarPeople(ControlDatabase database)
{
    /// <summary>The person's setting that says their calendar is on, with when it was turned on.</summary>
    internal const string Key = "calendar";

    public bool IsOn(string userId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM user_settings WHERE user_id = $user AND key = $key";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", Key);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    /// <summary>Everybody it's on for, for People to show at once.</summary>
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

    /// <summary>Turns it on or off for somebody who has an account here.</summary>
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
