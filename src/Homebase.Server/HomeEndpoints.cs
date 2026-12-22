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
            home.Arrange(user.Id, request.Widgets);
            return Results.Ok(Say(user, home, places));
        });

        app.MapGet("/api/home/places", (string? q, CurrentUser user, Places places) =>
            Results.Ok(new { places = places.Search(q).Select(Say) }));

        app.MapPut("/api/home/weather", (ChooseWeather request, CurrentUser user, HomePages home, Places places) =>
        {
            var weather = home.Weather(user.Id);
            if (request.Place is { } id)
                weather = weather with { Place = places.Find(id) ?? throw new LibraryException("Choose a place from the list.", "invalid") };
            if (request.Fahrenheit is { } fahrenheit) weather = weather with { Fahrenheit = fahrenheit };
            home.SetWeather(user.Id, weather);
            return Results.Ok(Say(user, home, places));
        });

        app.MapGet("/api/home/weather", async (CurrentUser user, HomePages home, Places places, WeatherService weather, CancellationToken cancellationToken) =>
            places.Any && home.Weather(user.Id).Place is { } place
                ? Results.Ok(await weather.ForAsync(place, cancellationToken))
                : throw new LibraryException("Choose a place for the weather.", "not_found"));
    }

    private static object Say(CurrentUser user, HomePages home, Places places)
    {
        var weather = home.Weather(user.Id);
        return new
        {
            widgets = home.Widgets(user.Id),
            weather = new { available = places.Any, place = weather.Place is { } place ? Say(place) : null, fahrenheit = weather.Fahrenheit }
        };
    }

    private static object Say(Place place) => new { place.Id, place.Name, place.Region, place.Country };
}

public sealed record ArrangeHome(IReadOnlyList<HomeWidget?>? Widgets = null);

/// <summary>What isn't said stays as it is.</summary>
public sealed record ChooseWeather(int? Place = null, bool? Fahrenheit = null);
