using Homebase.Core.Accounts;

namespace Homebase.Core.Calendar;

/// <summary>
/// How somebody likes their calendar shown, wherever they open it: kept here rather than in one browser. Only which day
/// their weeks start on, so far.
/// </summary>
public sealed class CalendarPreferences(ControlDatabase database)
{
    private const string WeekStartKey = "calendar_week_start";

    private static readonly string[] WeekStarts = ["sunday", "monday"];

    /// <summary>The day this person's weeks start on, sunday or monday, or null until they've said.</summary>
    public string? WeekStart(string userId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM user_settings WHERE user_id = $user AND key = $key";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", WeekStartKey);
        // One kept by a newer Uncloud that this one doesn't know is as if they hadn't said.
        return command.ExecuteScalar() is string day && WeekStarts.Contains(day) ? day : null;
    }

    public void StartWeeksOn(string userId, string? day)
    {
        if (day is null || !WeekStarts.Contains(day)) throw new LibraryException("Weeks start on sunday or monday.", "invalid");
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO user_settings(user_id, key, value) VALUES ($user, $key, $value)
            ON CONFLICT(user_id, key) DO UPDATE SET value = excluded.value
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", WeekStartKey);
        command.Parameters.AddWithValue("$value", day);
        command.ExecuteNonQuery();
    }
}
