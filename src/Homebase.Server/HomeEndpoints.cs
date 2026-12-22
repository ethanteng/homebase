using Homebase.Core;
using Homebase.Core.Home;

namespace Homebase.Server;

/// <summary>
/// Each person's Home, the web app's first page (docs/home.md): what's on it, the weather, and their money from Ask Linc.
/// What the other widgets show comes from Mail, Calendar, Chat and Notes themselves, as those pages get it.
/// </summary>
internal static class HomeEndpoints
{
    public static void MapHome(this WebApplication app)
    {
        app.MapGet("/api/home", (CurrentUser user, HomePages home, Places places, AskLincService linc) => Results.Ok(Say(user, home, places, linc)));

        app.MapPut("/api/home", (ArrangeHome request, CurrentUser user, HomePages home, Places places, AskLincService linc) =>
        {
            home.Arrange(user.Id, request.Widgets?.Select(widget => widget is null ? null
                : new HomeWidget(widget.Kind!, widget.Size!, widget.Place is { } id ? Where(id, user, home, places) : null)).ToList());
            return Results.Ok(Say(user, home, places, linc));
        });

        app.MapGet("/api/home/places", (string? q, CurrentUser user, Places places) =>
            Results.Ok(new { places = places.Search(q).Select(Say) }));

        app.MapPut("/api/home/weather", (ReadWeatherIn request, CurrentUser user, HomePages home, Places places, AskLincService linc) =>
        {
            home.SetWeather(user.Id, new HomeWeather(request.Fahrenheit));
            return Results.Ok(Say(user, home, places, linc));
        });

        app.MapGet("/api/home/weather", async (int? place, CurrentUser user, HomePages home, Places places, WeatherService weather, CancellationToken cancellationToken) =>
            places.Any && place is { } id
                ? Results.Ok(await weather.ForAsync(Where(id, user, home, places), cancellationToken))
                : throw new LibraryException("Choose a place for the weather.", "not_found"));

        app.MapPut("/api/home/linc", async (ConnectAskLinc request, CurrentUser user, AskLincService linc, CancellationToken cancellationToken) =>
        {
            await linc.ConnectAsync(user.Id, request.Key, cancellationToken);
            return Results.Ok(new { connected = true });
        });

        app.MapDelete("/api/home/linc", (CurrentUser user, AskLincService linc) =>
        {
            linc.Disconnect(user.Id);
            return Results.Ok(new { connected = false });
        });

        app.MapGet("/api/home/linc", async (CurrentUser user, AskLincService linc, HttpResponse response, CancellationToken cancellationToken) =>
            NotKept(response, await linc.SummaryAsync(user.Id, cancellationToken)));

        app.MapGet("/api/home/linc/transactions", async (CurrentUser user, AskLincService linc, HttpResponse response, CancellationToken cancellationToken) =>
            NotKept(response, await linc.TransactionsAsync(user.Id, cancellationToken)));
    }

    /// <summary>Somebody's money isn't for a browser to keep.</summary>
    private static IResult NotKept<T>(HttpResponse response, LincAnswer<T> answer) where T : class
    {
        response.Headers.CacheControl = "no-store";
        return Results.Ok(answer);
    }

    /// <summary>A place by its number: one in the list, or that's on their Home from when it was.</summary>
    private static Place Where(int id, CurrentUser user, HomePages home, Places places) =>
        places.Find(id) ?? home.Widgets(user.Id)?.FirstOrDefault(widget => widget.Place?.Id == id)?.Place
            ?? throw new LibraryException("Choose a place from the list.", "invalid");

    private static object Say(CurrentUser user, HomePages home, Places places, AskLincService linc) => new
    {
        widgets = home.Widgets(user.Id)?.Select(widget => new { widget.Kind, widget.Size, place = widget.Place is { } place ? Say(place) : null }),
        weather = new { available = places.Any, home.Weather(user.Id).Fahrenheit },
        linc = new { connected = linc.Connected(user.Id) }
    };

    private static object Say(Place place) => new { place.Id, place.Name, place.Region, place.Country, place.Zone };
}

public sealed record ArrangeHome(IReadOnlyList<ArrangeWidget?>? Widgets = null);

/// <param name="Place">The number of the city it's for, if it's for one.</param>
public sealed record ArrangeWidget(string? Kind = null, string? Size = null, int? Place = null);

public sealed record ReadWeatherIn(bool? Fahrenheit = null);

/// <param name="Key">One that Ask Linc made for them, which can only read.</param>
public sealed record ConnectAskLinc(string? Key = null);
