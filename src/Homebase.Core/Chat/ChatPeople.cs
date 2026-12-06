using Homebase.Core.Accounts;

namespace Homebase.Core.Chat;

/// <summary>
/// Who has Chat here (docs/chat.md, Decisions). Unlike Mail, it's on for everybody unless an administrator turns it off
/// for somebody under People, since a chat is only worth having if everybody's in it. So what's kept is who it's off
/// for. Off, nothing under /api/chat answers them, and their conversations and messages are kept for when it's on again.
/// </summary>
public sealed class ChatPeople(ControlDatabase database)
{
    /// <summary>The person's setting that says Chat is off for them, with when it was turned off.</summary>
    internal const string OffKey = "chat_off";

    public bool IsOn(string userId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM user_settings WHERE user_id = $user AND key = $key";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", OffKey);
        return Convert.ToInt64(command.ExecuteScalar()) == 0;
    }

    /// <summary>Everybody Chat is off for, for People and the chat to read at once.</summary>
    public IReadOnlySet<string> Off()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT user_id FROM user_settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", OffKey);
        using var reader = command.ExecuteReader();
        var off = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) off.Add(reader.GetString(0));
        return off;
    }

    /// <summary>Turns Chat on or off for somebody who has an account here.</summary>
    public void Turn(string userId, bool on)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = on
            ? "DELETE FROM user_settings WHERE user_id = $user AND key = $key"
            // Already off stays off from when it was first turned off.
            : "INSERT OR IGNORE INTO user_settings(user_id, key, value) VALUES ($user, $key, $value)";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", OffKey);
        command.Parameters.AddWithValue("$value", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }
}
