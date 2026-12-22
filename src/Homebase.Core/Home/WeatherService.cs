using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NodaTime;

namespace Homebase.Core.Home;

/// <summary>Where forecasts come from, and what time it is.</summary>
public sealed class WeatherOptions
{
    /// <summary>MET Norway's forecast for anywhere (docs/home.md, Weather).</summary>
    public Uri Service { get; init; } = new("https://api.met.no/weatherapi/locationforecast/2.0/complete");

    /// <summary>What stands in for the internet in tests.</summary>
    public HttpMessageHandler? Handler { get; init; }

    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>Temperatures are in Celsius, and days and hours are the place's own.</summary>
/// <param name="Symbol">MET Norway's name for the weather, such as partlycloudy_day.</param>
public sealed record Forecast(double Temperature, string? Symbol, double High, double Low, IReadOnlyList<ForecastHour> Hours, IReadOnlyList<ForecastDay> Days);

public sealed record ForecastHour(int Hour, double Temperature, string? Symbol);

public sealed record ForecastDay(string Day, double High, double Low, string? Symbol);

/// <summary>
/// The weather, from MET Norway (docs/home.md, Weather). The host asks for it, and only when somebody's Home is showing it, so
/// what MET Norway sees is this Uncloud and a place to within a kilometre or so, and never anybody's browser. As its terms
/// ask, what it says is kept until it says there's something newer, each request says what's asking, and nothing's asked
/// again for a while after something goes wrong.
/// </summary>
public sealed class WeatherService(WeatherOptions options, ILogger<WeatherService> log) : IDisposable
{
    private static readonly TimeSpan Usual = TimeSpan.FromMinutes(30), Least = TimeSpan.FromMinutes(10), TooOld = TimeSpan.FromHours(12);
    private const int MostHours = 12, MostDays = 5;

    private readonly HttpClient _client = Client(options);
    private readonly ConcurrentDictionary<(double, double), Kept> _kept = new();

    private sealed record Point(DateTimeOffset At, double Temperature, string? Hour, string? Later, double? High, double? Low);

    private sealed class Kept
    {
        public readonly SemaphoreSlim Turn = new(1, 1);
        public IReadOnlyList<Point> Points = [];
        public DateTimeOffset Fetched = DateTimeOffset.MinValue;
        public DateTimeOffset Next = DateTimeOffset.MinValue;
        public string? Modified;
    }

    private static HttpClient Client(WeatherOptions options)
    {
        var client = new HttpClient(options.Handler ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }, options.Handler is null)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        // Who's asking, and where to find them, which its terms ask for. Nothing about whose Uncloud this is.
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Uncloud/1.0 https://www.uncloud.life");
        return client;
    }

    public async Task<Forecast> ForAsync(Place place, CancellationToken cancellationToken)
    {
        var where = (Math.Round(place.Latitude, 2), Math.Round(place.Longitude, 2));
        var kept = _kept.GetOrAdd(where, _ => new Kept());
        await kept.Turn.WaitAsync(cancellationToken);
        try
        {
            var now = options.Clock.GetUtcNow();
            if (now >= kept.Next) await RefreshAsync(kept, where, place.Zone, now);
            if (kept.Points.Count == 0 || now - kept.Fetched > TooOld)
                throw new LibraryException("The weather can’t be reached right now.", "unavailable");
            return Say(kept.Points, place.Zone, now);
        }
        finally { kept.Turn.Release(); }
    }

    /// <summary>Not stopped by whoever asked going away: others can be waiting for the same.</summary>
    private async Task RefreshAsync(Kept kept, (double Latitude, double Longitude) where, string zone, DateTimeOffset now)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(options.Service, string.Create(CultureInfo.InvariantCulture,
                $"?lat={where.Latitude}&lon={where.Longitude}")));
            // Given back exactly as it was said.
            if (kept.Modified is not null) request.Headers.TryAddWithoutValidation("If-Modified-Since", kept.Modified);
            using var response = await _client.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.NotModified)
            {
                response.EnsureSuccessStatusCode();
                await using var body = await response.Content.ReadAsStreamAsync();
                var points = Read(await JsonDocument.ParseAsync(body));
                if (points.Count == 0) throw new JsonException("No forecast in the answer.");
                // The forecast starts from now. What was said of earlier today is kept, for the day's high and low.
                var today = Day(now, zone);
                kept.Points = [.. kept.Points.Where(point => point.At < points[0].At && Day(point.At, zone) == today), .. points];
                kept.Modified = response.Content.Headers.TryGetValues("Last-Modified", out var modified) ? modified.First() : null;
            }
            kept.Fetched = now;
            var until = response.Content.Headers.Expires ?? now + Usual;
            // A little later than it says, and never the same for every Uncloud, so they don't all ask at once.
            kept.Next = (until > now + Least ? until : now + Least) + TimeSpan.FromSeconds(Random.Shared.Next(0, 300));
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or IOException
            or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            log.LogWarning("The weather couldn’t be fetched: {Reason}", error.Message);
            kept.Next = now + Least;
        }
    }

    private static List<Point> Read(JsonDocument document)
    {
        using var _ = document;
        var points = new List<Point>();
        foreach (var at in document.RootElement.GetProperty("properties").GetProperty("timeseries").EnumerateArray())
        {
            var data = at.GetProperty("data");
            if (!data.GetProperty("instant").GetProperty("details").TryGetProperty("air_temperature", out var temperature)) continue;
            var six = data.TryGetProperty("next_6_hours", out var hours) ? hours : (JsonElement?)null;
            double? Of(string name) =>
                six is { } said && said.TryGetProperty("details", out var details) && details.TryGetProperty(name, out var value) ? value.GetDouble() : null;
            points.Add(new Point(at.GetProperty("time").GetDateTimeOffset(), temperature.GetDouble(), Symbol(data, "next_1_hours"),
                Symbol(data, "next_6_hours") ?? Symbol(data, "next_12_hours"), Of("air_temperature_max"), Of("air_temperature_min")));
        }
        return points;
    }

    private static string? Symbol(JsonElement data, string period) =>
        data.TryGetProperty(period, out var said) && said.TryGetProperty("summary", out var summary) && summary.TryGetProperty("symbol_code", out var code)
            ? code.GetString() : null;

    private static ZonedDateTime Local(DateTimeOffset at, string zone) =>
        Instant.FromDateTimeOffset(at).InZone(DateTimeZoneProviders.Tzdb.GetZoneOrNull(zone) ?? DateTimeZone.Utc);

    private static LocalDate Day(DateTimeOffset at, string zone) => Local(at, zone).Date;

    private static Forecast Say(IReadOnlyList<Point> points, string zone, DateTimeOffset now)
    {
        var current = points.LastOrDefault(point => point.At <= now) ?? points[0];
        var hours = points.Where(point => point.At > now && point.Hour is not null).Take(MostHours)
            .Select(point => new ForecastHour(Local(point.At, zone).Hour, point.Temperature, point.Hour)).ToList();
        var today = Day(now, zone);
        var days = points.GroupBy(point => Day(point.At, zone)).Where(day => day.Key >= today).OrderBy(day => day.Key).Select(day =>
        {
            // What's said of the six hours after a moment counts where they're all in the day.
            var whole = day.Where(point => Day(point.At.AddHours(5), zone) == day.Key).ToList();
            // The day's own weather is the middle of it, where it says.
            var middle = day.Where(point => (point.Later ?? point.Hour) is not null).MinBy(point => Math.Abs(Local(point.At, zone).Hour - 12));
            return (day.Key, Last: day.Max(point => Local(point.At, zone).Hour),
                Said: new ForecastDay(day.Key.ToString("uuuu-MM-dd", CultureInfo.InvariantCulture),
                    day.Select(point => point.Temperature).Concat(whole.Select(point => point.High).OfType<double>()).Max(),
                    day.Select(point => point.Temperature).Concat(whole.Select(point => point.Low).OfType<double>()).Min(),
                    middle?.Later ?? middle?.Hour));
        }).ToList();
        var here = days.FirstOrDefault(day => day.Key == today).Said;
        return new Forecast(current.Temperature, current.Hour ?? current.Later, here?.High ?? current.Temperature, here?.Low ?? current.Temperature, hours,
            // The last day there's a forecast for can be only the start of it.
            [.. days.Where(day => day.Key > today && day.Last >= 12).Take(MostDays).Select(day => day.Said)]);
    }

    public void Dispose() => _client.Dispose();
}
