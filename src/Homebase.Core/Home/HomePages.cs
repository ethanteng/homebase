using System.Text.Json;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;
using Microsoft.Data.Sqlite;

namespace Homebase.Core.Home;

/// <summary>A widget on somebody's Home: which one, and how big it is there.</summary>
/// <param name="Kind">What the web app calls it, such as "todos".</param>
/// <param name="Size">small, medium or large.</param>
public sealed record HomeWidget(string Kind, string Size);

/// <summary>Where somebody's weather is for, and what they read it in: null for whatever's usual where they are.</summary>
public sealed record HomeWeather(Place? Place = null, bool? Fahrenheit = null);

/// <summary>
/// Each person's Home (docs/home.md): which widgets are on it, in what order and how big, and where their weather is for.
/// Kept with their account, so it's the same in every browser. Which widgets there are is the web app's to know: one it
/// has never heard of, kept by a newer Uncloud, is kept here all the same and passed over there.
/// </summary>
public sealed partial class HomePages(ControlDatabase database)
{
    private const string WidgetsKey = "home_widgets", WeatherKey = "home_weather";

    /// <summary>Many more than anybody has, so that what's kept is never without end.</summary>
    public const int MostWidgets = 60;

    private static readonly string[] Sizes = ["small", "medium", "large"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("^[a-z][a-z0-9-]{0,39}$")]
    private static partial Regex Kind();

    /// <summary>The widgets on somebody's Home, in order, or null until they've changed what's on it to begin with.</summary>
    public IReadOnlyList<HomeWidget>? Widgets(string userId) => Read<List<HomeWidget>>(userId, WidgetsKey);

    public void Arrange(string userId, IReadOnlyList<HomeWidget?>? widgets)
    {
        if (widgets is null || widgets.Count > MostWidgets
            || widgets.Any(widget => widget?.Kind is null || !Kind().IsMatch(widget.Kind) || !Sizes.Contains(widget.Size))
            || widgets.DistinctBy(widget => widget!.Kind).Count() != widgets.Count)
            throw new LibraryException("That isn’t a Home that can be kept.", "invalid");
        Write(userId, WidgetsKey, widgets);
    }

    public HomeWeather Weather(string userId) => Read<HomeWeather>(userId, WeatherKey) ?? new HomeWeather();

    public void SetWeather(string userId, Place? place, bool? fahrenheit)
    {
        using var connection = database.Open();
        // A city and its units can be chosen independently, even from two browsers at once.
        using var transaction = connection.BeginTransaction(deferred: false);
        var weather = Read<HomeWeather>(connection, userId, WeatherKey, transaction) ?? new HomeWeather();
        Write(connection, userId, WeatherKey, new HomeWeather(place ?? weather.Place, fahrenheit ?? weather.Fahrenheit), transaction);
        transaction.Commit();
    }

    private T? Read<T>(string userId, string key) where T : class
    {
        using var connection = database.Open();
        return Read<T>(connection, userId, key);
    }

    private static T? Read<T>(SqliteConnection connection, string userId, string key, SqliteTransaction? transaction = null) where T : class
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM user_settings WHERE user_id = $user AND key = $key";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", key);
        if (command.ExecuteScalar() is not string kept) return null;
        // What can't be read is as if they'd never said.
        try { return JsonSerializer.Deserialize<T>(kept, Json); }
        catch (JsonException) { return null; }
    }

    private void Write<T>(string userId, string key, T value)
    {
        using var connection = database.Open();
        Write(connection, userId, key, value);
    }

    private static void Write<T>(SqliteConnection connection, string userId, string key, T value, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO user_settings(user_id, key, value) VALUES ($user, $key, $value)
            ON CONFLICT(user_id, key) DO UPDATE SET value = excluded.value
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(value, Json));
        command.ExecuteNonQuery();
    }
}
