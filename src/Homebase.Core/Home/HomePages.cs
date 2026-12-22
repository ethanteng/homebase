using System.Text.Json;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;

namespace Homebase.Core.Home;

/// <summary>A widget on somebody's Home: which one, how big it is there, and where it's for.</summary>
/// <param name="Kind">What the web app calls it, such as "todos".</param>
/// <param name="Size">small, medium or large.</param>
/// <param name="Place">The city its weather or its time is for, where one's been chosen.</param>
/// <param name="Linc">Which of their Ask Lincs it's for, by its id. It may have been disconnected since.</param>
public sealed record HomeWidget(string Kind, string Size, Place? Place = null, string? Linc = null);

/// <summary>What somebody reads the weather in: null for whatever's usual where they are.</summary>
public sealed record HomeWeather(bool? Fahrenheit = null);

/// <summary>
/// Each person's Home (docs/home.md): which widgets are on it, in what order, how big and where each is for. There can be
/// several of a kind. Kept with their account, so it's the same in every browser. Which widgets there are is the web app's
/// to know: one it has never heard of, kept by a newer Uncloud, is kept here all the same and passed over there.
/// </summary>
public sealed partial class HomePages(ControlDatabase database)
{
    private readonly Lock _arranging = new();

    private const string WidgetsKey = "home_widgets", WeatherKey = "home_weather";

    /// <summary>Many more than anybody has, so that what's kept is never without end.</summary>
    public const int MostWidgets = 60;

    private static readonly string[] Sizes = ["small", "medium", "large"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("^[a-z][a-z0-9-]{0,39}$")]
    private static partial Regex Kind();

    [GeneratedRegex(@"\A[a-z0-9]{1,40}\z")]
    private static partial Regex Linc();

    /// <summary>The widgets on somebody's Home, in order, or null until they've changed what's on it to begin with.</summary>
    public IReadOnlyList<HomeWidget>? Widgets(string userId) => Read<List<HomeWidget>>(userId, WidgetsKey);

    public void Arrange(string userId, IReadOnlyList<HomeWidget?>? widgets, bool supportsLincAccounts)
    {
        if (widgets is null || widgets.Count > MostWidgets
            || widgets.Any(widget => widget?.Kind is null || !Kind().IsMatch(widget.Kind) || !Sizes.Contains(widget.Size)
                || widget.Linc is { } linc && !Linc().IsMatch(linc)))
            throw new LibraryException("That isn’t a Home that can be kept.", "invalid");
        lock (_arranging)
        {
            // A tab opened before account assignments existed cannot round-trip them, even for unrelated layout edits.
            if (!supportsLincAccounts && Widgets(userId)?.Any(widget => widget.Linc is not null) == true)
                throw new LibraryException("Reload Home before arranging widgets with Ask Linc accounts.", "conflict");
            Write(userId, WidgetsKey, widgets);
        }
    }

    public HomeWeather Weather(string userId) => Read<HomeWeather>(userId, WeatherKey) ?? new HomeWeather();

    public void SetWeather(string userId, HomeWeather weather) => Write(userId, WeatherKey, weather);

    private T? Read<T>(string userId, string key) where T : class
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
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
        using var command = connection.CreateCommand();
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
