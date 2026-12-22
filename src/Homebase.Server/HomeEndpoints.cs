using Homebase.Core;
using Homebase.Core.Home;

namespace Homebase.Server;

/// <summary>
/// Each person's Home, the web app's first page (docs/home.md): what's on it, and the weather. What the other widgets show
/// comes from Mail, Calendar, Chat and Notes themselves, as those pages get it.
/// </summary>
internal static class HomeEndpoints
{
    public static void MapHome(this WebApplication app)
    {
        app.MapGet("/api/home", (CurrentUser user, HomePages home, Places places) => Results.Ok(Say(user, home, places)));

        app.MapPut("/api/home", (ArrangeHome request, CurrentUser user, HomePages home, Places places) =>
        {
            home.Arrange(user.Id, request.Widgets?.Select(widget => widget is null ? null
                : new HomeWidget(widget.Kind!, widget.Size!, widget.Place is { } id ? Where(id, user, home, places) : null)).ToList());
            return Results.Ok(Say(user, home, places));
        });

        app.MapGet("/api/home/places", (string? q, CurrentUser user, Places places) =>
            Results.Ok(new { places = places.Search(q).Select(Say) }));

        app.MapPut("/api/home/weather", (ReadWeatherIn request, CurrentUser user, HomePages home, Places places) =>
        {
            home.SetWeather(user.Id, new HomeWeather(request.Fahrenheit));
            return Results.Ok(Say(user, home, places));
        });

        app.MapGet("/api/home/weather", async (int? place, CurrentUser user, HomePages home, Places places, WeatherService weather, CancellationToken cancellationToken) =>
            places.Any && place is { } id
                ? Results.Ok(await weather.ForAsync(Where(id, user, home, places), cancellationToken))
                : throw new LibraryException("Choose a place for the weather.", "not_found"));
    }

    /// <summary>A place by its number: one in the list, or that's on their Home from when it was.</summary>
    private static Place Where(int id, CurrentUser user, HomePages home, Places places) =>
        places.Find(id) ?? home.Widgets(user.Id)?.FirstOrDefault(widget => widget.Place?.Id == id)?.Place
            ?? throw new LibraryException("Choose a place from the list.", "invalid");

    private static object Say(CurrentUser user, HomePages home, Places places) => new
    {
        widgets = home.Widgets(user.Id)?.Select(widget => new { widget.Kind, widget.Size, place = widget.Place is { } place ? Say(place) : null }),
        weather = new { available = places.Any, home.Weather(user.Id).Fahrenheit }
    };

    private static object Say(Place place) => new { place.Id, place.Name, place.Region, place.Country, place.Zone };
}

public sealed record ArrangeHome(IReadOnlyList<ArrangeWidget?>? Widgets = null);

/// <param name="Place">The number of the city it's for, if it's for one.</param>
public sealed record ArrangeWidget(string? Kind = null, string? Size = null, int? Place = null);

public sealed record ReadWeatherIn(bool? Fahrenheit = null);
