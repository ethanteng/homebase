using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Home;

namespace Homebase.Tests;

/// <summary>
/// Home (docs/home.md): each person's own widgets, kept with their account; and the weather, asked of MET Norway by the host
/// alone, as seldom as it says and no more precisely than it needs.
/// </summary>
public sealed class HomeTests : IDisposable
{
    /// <summary>As scripts/places.mjs makes them, the biggest first.</summary>
    private const string World = """
        2968815	Paris	Île-de-France		FR	France	48.85	2.35	Europe/Paris
        5746545	Portland	Oregon	OR	US	United States	45.52	-122.68	America/Los_Angeles
        3448439	São Paulo			BR	Brazil	-23.55	-46.64	America/Sao_Paulo
        4975802	Portland	Maine	ME	US	United States	43.66	-70.26	America/New_York
        4717560	Paris	Texas	TX	US	United States	33.66	-95.56	America/Chicago
        1	Port	Somewhere		AA	Aland	10.00	10.00	Etc/UTC
        """;

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 17, 41, 0, TimeSpan.Zero);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-home-").FullName;
    private readonly Norway _norway = new();
    private readonly Clock _clock = new(Now);

    public void Dispose()
    {
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>MET Norway, as the host sees it.</summary>
    private sealed class Norway : HttpMessageHandler
    {
        public List<HttpRequestMessage> Asked { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Body { get; set; } = Series(new DateTimeOffset(2026, 12, 22, 17, 0, 0, TimeSpan.Zero));
        public DateTimeOffset Expires { get; set; } = Now.AddMinutes(40);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request);
            var answer = new HttpResponseMessage(Status) { Content = new StringContent(Status == HttpStatusCode.OK ? Body : "") };
            answer.Content.Headers.Expires = Expires;
            answer.Content.Headers.TryAddWithoutValidation("Last-Modified", "Tue, 22 Dec 2026 17:12:09 GMT");
            return Task.FromResult(answer);
        }

        /// <summary>Hourly for two days, then every six hours: as warm as the hour is late, and cloudier each day.</summary>
        public static string Series(DateTimeOffset from)
        {
            var times = Enumerable.Range(0, 48).Select(hour => from.AddHours(hour)).ToList();
            var later = from.AddHours(48);
            later = later.AddHours((6 - later.Hour % 6) % 6);
            times.AddRange(Enumerable.Range(0, 28).Select(step => later.AddHours(6 * step)));
            return JsonSerializer.Serialize(new
            {
                properties = new
                {
                    timeseries = times.Select((time, index) => new
                    {
                        time = time.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                        data = new Dictionary<string, object>
                        {
                            ["instant"] = new { details = new { air_temperature = time.Hour / 2.0 } },
                            ["next_6_hours"] = new
                            {
                                summary = new { symbol_code = "cloudy" },
                                details = new { air_temperature_max = time.Hour / 2.0 + 1, air_temperature_min = time.Hour / 2.0 - 1 }
                            }
                        }.Concat(index < 48 ? [new("next_1_hours", new { summary = new { symbol_code = "partlycloudy_day" } })] : Array.Empty<KeyValuePair<string, object>>())
                            .ToDictionary()
                    })
                }
            });
        }
    }

    private static Places Known() => new(() =>
    {
        var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(Encoding.UTF8.GetBytes(World));
        packed.Position = 0;
        return packed;
    });

    private TestHost Host(Places? places = null) =>
        new(Path.Combine(_temporary, "Config"), places: places ?? Known(), weather: new WeatherOptions { Handler = _norway, Clock = _clock });

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<HttpResponseMessage> ArrangeAsync(HttpClient client, params object[] widgets) =>
        client.PutAsJsonAsync("/api/home", new { widgets });

    [Fact]
    public async Task Each_person_arranges_their_own_Home()
    {
        await using var app = Host();
        var owner = await app.SignUpAsync();
        var other = await app.AddUserAsync(owner, "sam");
        Assert.Equal(JsonValueKind.Null, (await owner.GetFromJsonAsync<JsonElement>("/api/home")).GetProperty("widgets").ValueKind);

        // One this host has never heard of is kept too, for the web app to know.
        var kept = await ReadAsync(await ArrangeAsync(owner, new { kind = "todos", size = "large" }, new { kind = "tide-times", size = "small" }));
        Assert.Equal(["todos large", "tide-times small"], Said(kept));
        Assert.Equal(["todos large", "tide-times small"], Said(await owner.GetFromJsonAsync<JsonElement>("/api/home")));
        Assert.Equal(JsonValueKind.Null, (await other.GetFromJsonAsync<JsonElement>("/api/home")).GetProperty("widgets").ValueKind);

        // An empty one is somebody's choice, and isn't the same as never having said.
        Assert.Empty(Said(await ReadAsync(await ArrangeAsync(owner))));

        static string[] Said(JsonElement home) => [.. home.GetProperty("widgets").EnumerateArray()
            .Select(widget => $"{widget.GetProperty("kind").GetString()} {widget.GetProperty("size").GetString()}")];
    }

    [Fact]
    public async Task What_is_not_a_Home_is_refused_and_changes_nothing()
    {
        await using var app = Host();
        var owner = await app.SignUpAsync();
        await ReadAsync(await ArrangeAsync(owner, new { kind = "date", size = "small" }));

        object?[] wrong =
        [
            new { widgets = (object?)null },
            new { widgets = new object?[] { null } },
            new { widgets = new[] { new { kind = "date", size = "huge" } } },
            new { widgets = new[] { new { kind = "<b>", size = "small" } } },
            new { widgets = new[] { new { kind = "date" } } },
            new { widgets = new[] { new { kind = "weather", size = "small", place = 99 } } },
            new { widgets = Enumerable.Range(0, HomePages.MostWidgets + 1).Select(number => new { kind = $"w{number}", size = "small" }) },
        ];
        foreach (var home in wrong) Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync("/api/home", home)).StatusCode);
        Assert.Equal("date", (await owner.GetFromJsonAsync<JsonElement>("/api/home")).GetProperty("widgets")[0].GetProperty("kind").GetString());

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/api/home")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/api/home/weather")).StatusCode);
    }

    [Fact]
    public async Task There_can_be_several_of_a_widget_each_for_its_own_place()
    {
        await using var app = Host();
        var owner = await app.SignUpAsync();
        const int paris = 2968815, oregon = 5746545;
        var arranged = new object[]
        {
            new { kind = "weather", size = "medium", place = oregon }, new { kind = "weather", size = "small", place = paris },
            new { kind = "clock", size = "small", place = paris }, new { kind = "clock", size = "small" },
        };
        string[] kept = ["weather Portland America/Los_Angeles", "weather Paris Europe/Paris", "clock Paris Europe/Paris", "clock  "];
        Assert.Equal(kept, Said(await ReadAsync(await ArrangeAsync(owner, arranged))));
        Assert.Equal(kept, Said(await owner.GetFromJsonAsync<JsonElement>("/api/home")));

        // A forecast each, whichever is asked for.
        await owner.GetFromJsonAsync<JsonElement>($"/api/home/weather?place={oregon}");
        await owner.GetFromJsonAsync<JsonElement>($"/api/home/weather?place={paris}");
        Assert.Equal(["?lat=45.52&lon=-122.68", "?lat=48.85&lon=2.35"], _norway.Asked.Select(asked => asked.RequestUri!.Query));

        static string[] Said(JsonElement home) => [.. home.GetProperty("widgets").EnumerateArray().Select(widget =>
            widget.GetProperty("place") is { ValueKind: JsonValueKind.Object } place
                ? $"{widget.GetProperty("kind").GetString()} {place.GetProperty("name").GetString()} {place.GetProperty("zone").GetString()}"
                : $"{widget.GetProperty("kind").GetString()}  ")];
    }

    [Fact]
    public async Task A_place_that_has_left_the_list_stays_on_the_Home_it_is_on()
    {
        const int paris = 2968815;
        await using (var before = Host())
            await ReadAsync(await ArrangeAsync(await before.SignUpAsync(), new { kind = "clock", size = "small", place = paris }));

        await using var app = Host(new Places(() => null));
        var owner = await app.SignInAsync("owner");
        var kept = await ReadAsync(await ArrangeAsync(owner, new { kind = "date", size = "small" }, new { kind = "clock", size = "small", place = paris }));
        Assert.Equal("Paris", kept.GetProperty("widgets")[1].GetProperty("place").GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await ArrangeAsync(owner, new { kind = "clock", size = "small", place = 5746545 })).StatusCode);
    }

    [Theory]
    [InlineData("port", "Port Somewhere, Portland Oregon, Portland Maine")]
    [InlineData("Portland, me", "Portland Maine")]
    [InlineData("portland, united", "Portland Oregon, Portland Maine")]
    [InlineData("sao pau", "São Paulo")]
    [InlineData("PARIS,texas", "Paris Texas")]
    [InlineData("p", "")]
    [InlineData("land", "")]
    [InlineData(null, "")]
    public void Places_are_found_by_how_they_start(string? typed, string found) =>
        Assert.Equal(found, string.Join(", ", Known().Search(typed).Select(place => $"{place.Name} {place.Region}".TrimEnd())));

    /// <summary>The world's own, as they're built into the host.</summary>
    [Theory]
    [InlineData("Portland, Me", "Portland", "Maine", "US")]
    [InlineData("washington, d.c.", "Washington", "District of Columbia", "US")]
    [InlineData("saint louis, mo", "St. Louis", "Missouri", "US")]
    [InlineData("st louis, us", "St. Louis", "Missouri", "US")]
    [InlineData("lodz", "Łódź", "Łódź Voivodeship", "PL")]
    [InlineData("TROMSO", "Tromsø", "Troms", "NO")]
    [InlineData("xian", "Xi’an", "Shaanxi", "CN")]
    [InlineData("zurich", "Zürich", null, "CH")]
    public void The_worlds_places_are_found_as_theyre_typed(string typed, string name, string? region, string country)
    {
        var found = new Places().Search(typed).First();
        Assert.Equal((name, region, country), (found.Name, found.Region, found.Country));
    }

    [Fact]
    public void Every_place_in_the_world_keeps_a_time_the_host_knows()
    {
        using var packed = typeof(Places).Assembly.GetManifestResourceStream(Places.Resource)!;
        using var reader = new StreamReader(new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionMode.Decompress));
        var lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t')).ToList();
        Assert.True(lines.Count > 30_000);
        Assert.All(lines, line => Assert.Equal(9, line.Length));
        Assert.All(lines.Select(line => line[8]).Distinct(), zone => Assert.NotNull(NodaTime.DateTimeZoneProviders.Tzdb.GetZoneOrNull(zone)));
    }

    [Fact]
    public async Task The_weather_is_for_the_place_chosen_in_that_places_own_hours()
    {
        await using var app = Host();
        var owner = await app.SignUpAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/home/weather")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync("/api/home/weather?place=99")).StatusCode);
        Assert.Empty(_norway.Asked);

        // 17:41 UTC is 9:41 in Oregon.
        var weather = await owner.GetFromJsonAsync<JsonElement>("/api/home/weather?place=5746545");
        Assert.Equal(8.5, weather.GetProperty("temperature").GetDouble());
        Assert.Equal("partlycloudy_day", weather.GetProperty("symbol").GetString());
        Assert.Equal([10, 11, 12], weather.GetProperty("hours").EnumerateArray().Take(3).Select(hour => hour.GetProperty("hour").GetInt32()));
        Assert.Equal(["2026-12-23", "2026-12-24", "2026-12-25", "2026-12-26", "2026-12-27"],
            weather.GetProperty("days").EnumerateArray().Select(day => day.GetProperty("day").GetString()));
        Assert.All(weather.GetProperty("days").EnumerateArray(), day => Assert.True(day.GetProperty("high").GetDouble() > day.GetProperty("low").GetDouble()));

        var asked = Assert.Single(_norway.Asked);
        Assert.Equal("https://api.met.no/weatherapi/locationforecast/2.0/complete?lat=45.52&lon=-122.68", asked.RequestUri!.ToString());
        Assert.Equal("Uncloud/1.0 https://www.uncloud.life", asked.Headers.UserAgent.ToString());
    }

    [Fact]
    public async Task What_the_weather_is_read_in_is_each_persons_own()
    {
        await using var app = Host();
        var owner = await app.SignUpAsync();
        var other = await app.AddUserAsync(owner, "sam");
        Assert.True(Said(await ReadAsync(await owner.PutAsJsonAsync("/api/home/weather", new { fahrenheit = true }))).GetBoolean());
        Assert.True(Said(await owner.GetFromJsonAsync<JsonElement>("/api/home")).GetBoolean());
        Assert.Equal(JsonValueKind.Null, Said(await other.GetFromJsonAsync<JsonElement>("/api/home")).ValueKind);

        static JsonElement Said(JsonElement home) => home.GetProperty("weather").GetProperty("fahrenheit");
    }

    [Fact]
    public async Task It_is_asked_again_only_once_it_says_there_is_something_newer()
    {
        using var service = new WeatherService(new WeatherOptions { Handler = _norway, Clock = _clock }, Microsoft.Extensions.Logging.Abstractions.NullLogger<WeatherService>.Instance);
        var portland = Known().Find(5746545)!;
        // Everybody at once is one request.
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => service.ForAsync(portland, default)));
        _clock.Now = _norway.Expires.AddSeconds(-1);
        await service.ForAsync(portland, default);
        Assert.Single(_norway.Asked);

        // As it was, said again: what's kept still stands.
        _norway.Status = HttpStatusCode.NotModified;
        _clock.Now = _norway.Expires.AddMinutes(6);
        _norway.Expires = _clock.Now.AddMinutes(30);
        Assert.NotEmpty((await service.ForAsync(portland, default)).Hours);
        Assert.Equal(2, _norway.Asked.Count);
        Assert.Equal("Tue, 22 Dec 2026 17:12:09 GMT", Assert.Single(_norway.Asked[1].Headers.GetValues("If-Modified-Since")));
    }

    [Fact]
    public async Task Earlier_today_still_counts_towards_the_days_high_and_low()
    {
        using var service = new WeatherService(new WeatherOptions { Handler = _norway, Clock = _clock }, Microsoft.Extensions.Logging.Abstractions.NullLogger<WeatherService>.Instance);
        var portland = Known().Find(5746545)!;
        // The six hours after 23:00 UTC, the warmest there are, are the afternoon and evening in Oregon.
        Assert.Equal(12.5, (await service.ForAsync(portland, default)).High);
        _clock.Now = new DateTimeOffset(2026, 12, 23, 5, 30, 0, TimeSpan.Zero);
        _norway.Body = Norway.Series(new DateTimeOffset(2026, 12, 23, 5, 0, 0, TimeSpan.Zero));
        _norway.Expires = _clock.Now.AddMinutes(30);
        var evening = await service.ForAsync(portland, default);
        Assert.Equal(2.5, evening.Temperature);
        Assert.Equal(12.5, evening.High);
        Assert.Equal("2026-12-23", evening.Days[0].Day);
    }

    [Fact]
    public async Task When_it_cannot_be_reached_the_last_forecast_stands_for_a_while_and_it_is_left_alone()
    {
        using var service = new WeatherService(new WeatherOptions { Handler = _norway, Clock = _clock }, Microsoft.Extensions.Logging.Abstractions.NullLogger<WeatherService>.Instance);
        var paris = Known().Find(2968815)!;
        _norway.Status = HttpStatusCode.TooManyRequests;
        Assert.Equal("unavailable", (await Assert.ThrowsAsync<LibraryException>(() => service.ForAsync(paris, default))).Code);
        await Assert.ThrowsAsync<LibraryException>(() => service.ForAsync(paris, default));
        Assert.Single(_norway.Asked);

        _norway.Status = HttpStatusCode.OK;
        _clock.Now = Now.AddMinutes(11);
        Assert.NotEmpty((await service.ForAsync(paris, default)).Hours);
        _norway.Status = HttpStatusCode.ServiceUnavailable;
        _clock.Now = Now.AddHours(3);
        Assert.Equal(20.0 / 2, (await service.ForAsync(paris, default)).Temperature);
        _clock.Now = Now.AddHours(13);
        await Assert.ThrowsAsync<LibraryException>(() => service.ForAsync(paris, default));
    }

    [Fact]
    public async Task A_host_built_without_the_worlds_cities_offers_no_weather()
    {
        await using var app = Host(new Places(() => null));
        var owner = await app.SignUpAsync();
        Assert.False((await owner.GetFromJsonAsync<JsonElement>("/api/home")).GetProperty("weather").GetProperty("available").GetBoolean());
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement>("/api/home/places?q=portland")).GetProperty("places").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/home/weather")).StatusCode);
        Assert.Empty(_norway.Asked);
    }
}
