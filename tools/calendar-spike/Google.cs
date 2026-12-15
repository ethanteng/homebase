using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace CalendarSpike;

// What Uncloud would ask for: every calendar and its events, to read, and adding events, for bookings.
static class Scopes
{
    public const string Read = "https://www.googleapis.com/auth/calendar.readonly";
    public const string Events = "https://www.googleapis.com/auth/calendar.events";
    public const string All = Read + " " + Events;

    public static string Short(string scope) => scope.Replace("https://www.googleapis.com/auth/", "", StringComparison.Ordinal);
}

// One of the apps registered with Google. Its ID and secret come from the environment, so they never
// reach a shell's history. A desktop app's secret isn't secret to Google, which says so, but it's
// still the user's to give.
sealed record GoogleApp(string Kind, string ClientId, string? ClientSecret, string RedirectUri)
{
    const string IdEnding = ".apps.googleusercontent.com";

    public static GoogleApp Desktop(int port) => new(
        "desktop",
        Env("GOOGLE_CLIENT_ID", "the desktop app's client ID"),
        Env("GOOGLE_CLIENT_SECRET", "the desktop app's client secret"),
        // Google takes any port on 127.0.0.1 for a desktop app, unregistered.
        $"http://127.0.0.1:{port}");

    public static GoogleApp Ios()
    {
        var id = Env("GOOGLE_IOS_CLIENT_ID", "the iOS app's client ID");
        if (!id.EndsWith(IdEnding, StringComparison.Ordinal))
            throw new UsageException($"GOOGLE_IOS_CLIENT_ID should end in {IdEnding}.");

        // An iOS app's sign-in returns to its client ID turned around, as an address only that app
        // opens: the iPhone app, in Uncloud. No secret: an iOS app has none.
        return new("ios", id, null, $"com.googleusercontent.apps.{id[..^IdEnding.Length]}:/oauth2redirect");
    }

    public static GoogleApp Device() => new(
        "device",
        Env("GOOGLE_DEVICE_CLIENT_ID", "the TVs and limited input app's client ID"),
        Env("GOOGLE_DEVICE_CLIENT_SECRET", "the TVs and limited input app's client secret"),
        "");

    static string Env(string name, string what) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value.Trim()
            : throw new UsageException($"Set {name} to {what}. README.md says where to find it.");
}

// A sign-in begun and not yet finished: what the host keeps while the browser is away at Google. The
// verifier never leaves this process, which is what makes a code that's pasted, or caught on another
// computer, worth nothing to anybody else.
sealed class PendingSignIn
{
    public required GoogleApp App { get; init; }
    public required string State { get; init; }
    public required string Verifier { get; init; }
    public required string AuthorizeUrl { get; init; }
    public DateTimeOffset Started { get; } = DateTimeOffset.UtcNow;

    public static PendingSignIn Start(GoogleApp app)
    {
        var verifier = RandomText();
        var state = RandomText();
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var query = new Dictionary<string, string>
        {
            ["client_id"] = app.ClientId,
            ["redirect_uri"] = app.RedirectUri,
            ["response_type"] = "code",
            ["scope"] = Scopes.All,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
            // A refresh token, every time, so the spike can check one comes back.
            ["access_type"] = "offline",
            ["prompt"] = "consent",
        };
        var url = "https://accounts.google.com/o/oauth2/v2/auth?"
            + string.Join('&', query.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));
        return new PendingSignIn { App = app, State = state, Verifier = verifier, AuthorizeUrl = url };
    }

    static string RandomText() => Base64Url(RandomNumberGenerator.GetBytes(32));

    static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

// What came back from Google, from whatever somebody pasted: the whole address the browser was left
// on, the part after the question mark, or the code alone.
sealed record Returned(string? Code, string? State, string? Error)
{
    public static Returned Parse(string text)
    {
        text = text.Trim().Trim('"', '\'', '<', '>', ' ');
        if (text.Length == 0) return new(null, null, null);

        var question = text.IndexOf('?');
        string? query = question >= 0 ? text[(question + 1)..]
            : text.Contains("code=", StringComparison.Ordinal) || text.Contains("error=", StringComparison.Ordinal) ? text
            : null;
        // Without an address around it, only something shaped like Google's codes ("4/0A…") is taken
        // as one, so a stray paste doesn't spend the sign-in on a code Google will refuse.
        if (query is null)
        {
            var code = Uri.UnescapeDataString(text);
            return code.StartsWith("4/", StringComparison.Ordinal) && code.Length > 10 && !code.Any(char.IsWhiteSpace)
                ? new(code, null, null)
                : new(null, null, null);
        }

        var hash = query.IndexOf('#');
        if (hash >= 0) query = query[..hash];
        var values = QueryHelpers.ParseQuery(query);
        string? Get(string key) => values.TryGetValue(key, out var value) && value.Count > 0 ? value[0] : null;
        return new(Get("code"), Get("state"), Get("error"));
    }
}

sealed record Tokens(string AccessToken, string? RefreshToken, string Scope);

sealed class GoogleException(string message) : Exception(message);

static class GoogleOAuth
{
    const string TokenEndpoint = "https://oauth2.googleapis.com/token";

    public static Task<Tokens> Exchange(HttpClient http, PendingSignIn signIn, string code, CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = signIn.App.ClientId,
            ["code"] = code,
            ["code_verifier"] = signIn.Verifier,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = signIn.App.RedirectUri,
        };
        if (signIn.App.ClientSecret is { } secret) form["client_secret"] = secret;
        return PostForTokens(http, form, cancellationToken);
    }

    public static Task<Tokens> Refresh(HttpClient http, GoogleApp app, string refreshToken, CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = app.ClientId,
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token",
        };
        if (app.ClientSecret is { } secret) form["client_secret"] = secret;
        return PostForTokens(http, form, cancellationToken);
    }

    public static async Task<bool> Revoke(HttpClient http, string token, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync(
            "https://oauth2.googleapis.com/revoke",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }),
            cancellationToken);
        return response.IsSuccessStatusCode;
    }

    // Called after any code that was exchanged, whatever happened next, so a sign-in whose reading
    // failed isn't left authorised. It has its own deadline: reading may have used up the other one.
    // Revoking the access token takes its refresh token with it, so either will do.
    public static async Task<bool> RevokeQuietly(HttpClient http, Tokens tokens)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return await Revoke(http, tokens.RefreshToken ?? tokens.AccessToken, timeout.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }

    public const string RevokeFailed = "Revoking the sign-in failed: remove it at myaccount.google.com/connections.";

    public static async Task<(HttpStatusCode Status, JsonElement Body)> PostForm(
        HttpClient http, string url, Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync(url, new FormUrlEncodedContent(form), cancellationToken);
        return (response.StatusCode, await ReadJson(response, cancellationToken));
    }

    public static async Task<Tokens> PostForTokens(HttpClient http, Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        var (status, json) = await PostForm(http, TokenEndpoint, form, cancellationToken);
        if ((int)status is < 200 or > 299) throw new GoogleException($"Google refused the code: {Describe(json, status)}");

        return new Tokens(
            json.GetProperty("access_token").GetString() ?? throw new GoogleException("Google sent no access token."),
            json.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() : null,
            json.TryGetProperty("scope", out var scope) ? scope.GetString() ?? "" : "");
    }

    // Google's errors are { error, error_description } from its sign-in, and { error: { message } }
    // from its APIs. Neither holds anything private, so both are safe to print.
    public static string Describe(JsonElement json, HttpStatusCode status)
    {
        if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var error))
        {
            if (error.ValueKind == JsonValueKind.String)
            {
                var description = json.TryGetProperty("error_description", out var text) ? text.GetString() : null;
                return description is { Length: > 0 } ? $"{error.GetString()} ({description})" : error.GetString() ?? "";
            }

            if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message))
                return $"{(int)status} {message.GetString()}";
        }

        return $"HTTP {(int)status}";
    }

    public static async Task<JsonElement> ReadJson(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }
}

static class Network
{
    public static bool PortFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
