using System.Net;
using System.Text.Json;

namespace CalendarSpike;

// Google's sign-in for devices: the host shows a short code and the person types it at google.com/device,
// from any phone or computer, with nothing to copy back. It would be the easiest way of all, but Google
// lists the scopes it allows there and calendars aren't on the list. This asks, to be sure, and asks
// again for only an email address, so a refusal can be told apart from an app set up wrong.
static class Device
{
    const string CodeEndpoint = "https://oauth2.googleapis.com/device/code";

    public static async Task<int> Run(Options options)
    {
        var app = GoogleApp.Device();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        Console.WriteLine("Calendar spike · device");
        Console.WriteLine();

        var (status, json) = await Ask(http, app, Scopes.All);
        if ((int)status is < 200 or > 299)
        {
            Console.WriteLine($"Google refused a device sign-in for calendars: {GoogleOAuth.Describe(json, status)}");
            var (controlStatus, controlJson) = await Ask(http, app, "email");
            Console.WriteLine((int)controlStatus is >= 200 and <= 299
                ? "The same app may have one for just an email address, so it's the calendar scopes Google won't give this way."
                : $"The same app is refused for just an email address too ({GoogleOAuth.Describe(controlJson, controlStatus)}), "
                    + "so check it's a TVs and limited input app.");
            return 1;
        }

        // Allowed after all: finish it, so the spike can say what it's like.
        var deviceCode = json.GetProperty("device_code").GetString()!;
        var interval = json.TryGetProperty("interval", out var seconds) ? seconds.GetInt32() : 5;
        var expires = DateTimeOffset.UtcNow.AddSeconds(json.TryGetProperty("expires_in", out var life) ? life.GetInt32() : 1800);
        Console.WriteLine("Google allows it. On any phone or computer, open");
        Console.WriteLine($"  {json.GetProperty("verification_url").GetString()}");
        Console.WriteLine($"and type {json.GetProperty("user_code").GetString()}");
        Console.WriteLine();

        while (DateTimeOffset.UtcNow < expires)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval));
            var (pollStatus, poll) = await GoogleOAuth.PostForm(http, "https://oauth2.googleapis.com/token", new Dictionary<string, string>
            {
                ["client_id"] = app.ClientId,
                ["client_secret"] = app.ClientSecret!,
                ["device_code"] = deviceCode,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            }, CancellationToken.None);

            if (pollStatus == HttpStatusCode.OK)
            {
                var tokens = new Tokens(
                    poll.GetProperty("access_token").GetString()!,
                    poll.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() : null,
                    poll.TryGetProperty("scope", out var scope) ? scope.GetString() ?? "" : "");
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                    foreach (var line in await Reading.Run(http, app, tokens, options.Show, timeout.Token)) Console.WriteLine($"  {line}");
                    return 0;
                }
                catch (Exception e) when (e is GoogleException or HttpRequestException or OperationCanceledException)
                {
                    Console.WriteLine($"  Couldn't finish reading: {e.Message}");
                    return 1;
                }
                finally
                {
                    // Whether or not reading worked: a sign-in that was granted is taken back.
                    if (!options.Keep)
                        Console.WriteLine($"  {(await GoogleOAuth.RevokeQuietly(http, tokens) ? "Revoked the sign-in at the end." : GoogleOAuth.RevokeFailed)}");
                }
            }

            var error = poll.ValueKind == JsonValueKind.Object && poll.TryGetProperty("error", out var text) ? text.GetString() : null;
            if (error == "authorization_pending") continue;
            if (error == "slow_down")
            {
                interval += 5;
                continue;
            }
            Console.WriteLine($"Google ended it: {GoogleOAuth.Describe(poll, pollStatus)}");
            return 1;
        }

        Console.WriteLine("The code ran out before anybody typed it.");
        return 1;
    }

    static Task<(HttpStatusCode, JsonElement)> Ask(HttpClient http, GoogleApp app, string scope) =>
        GoogleOAuth.PostForm(http, CodeEndpoint, new Dictionary<string, string>
        {
            ["client_id"] = app.ClientId,
            ["scope"] = scope,
        }, CancellationToken.None);
}
