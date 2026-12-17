using System.Globalization;
using Homebase.Core.Accounts;

namespace Homebase.Core.Calendar;

/// <summary>
/// How somebody likes their calendar, wherever they open it: kept here rather than in one browser. Which day their weeks
/// start on, and how long before a new event they're reminded of it.
/// </summary>
public sealed class CalendarPreferences(ControlDatabase database)
{
    private const string WeekStartKey = "calendar_week_start", RemindersKey = "calendar_reminders";

    private static readonly string[] WeekStarts = ["sunday", "monday"];

    /// <summary>The day this person's weeks start on, sunday or monday, or null until they've said.</summary>
    public string? WeekStart(string userId) =>
        // One kept by a newer Uncloud that this one doesn't know is as if they hadn't said.
        Read(userId, WeekStartKey) is { } day && WeekStarts.Contains(day) ? day : null;

    /// <summary>How many minutes before it starts they're reminded of a new event, unless they say otherwise for it; none for not at all.</summary>
    public IReadOnlyList<int> Reminders(string userId)
    {
        if (Read(userId, RemindersKey) is not { } kept) return Reminding.Usual;
        try { return Reminding.Read([.. kept.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(minutes => int.Parse(minutes, NumberStyles.None, CultureInfo.InvariantCulture))], false); }
        catch (Exception error) when (error is FormatException or OverflowException or LibraryException) { return Reminding.Usual; }
    }

    /// <summary>Keeps what they've said, all of it or none. What's null stays as it is.</summary>
    public void Set(string userId, string? weekStart, IReadOnlyList<int>? reminders)
    {
        if (weekStart is null && reminders is null || weekStart is not null && !WeekStarts.Contains(weekStart)) throw new LibraryException("Weeks start on sunday or monday.", "invalid");
        var usual = reminders is null ? null : Reminding.Read(reminders, false);
        if (weekStart is not null) Write(userId, WeekStartKey, weekStart);
        if (usual is not null) Write(userId, RemindersKey, string.Join(',', usual.Select(minutes => minutes.ToString(CultureInfo.InvariantCulture))));
    }

    private string? Read(string userId, string key)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM user_settings WHERE user_id = $user AND key = $key";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }

    private void Write(string userId, string key, string value)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO user_settings(user_id, key, value) VALUES ($user, $key, $value)
            ON CONFLICT(user_id, key) DO UPDATE SET value = excluded.value
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }
}
