using System.Buffers.Text;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Homebase.Core.Accounts;

namespace Homebase.Core.Calls;

/// <summary>What a browser joins a call with.</summary>
/// <param name="Url">The video server it connects to: wss://…</param>
/// <param name="Pass">Lets one person into one call, and nothing else, for a couple of minutes.</param>
public sealed record CallPass(string Url, string Pass);

/// <summary>
/// Whoever holds the video server's key (docs/calls.md, The shape of it): Uncloud's relay, or this host with one of its
/// own. It's told made-up ids for a call and a person, and never a name, nor the key the call is encrypted with.
/// </summary>
public interface ICallServer
{
    /// <summary>What a page may connect to besides this host, for its security policy.</summary>
    string Sources { get; }

    /// <param name="call">32 hex digits, made up for this one call.</param>
    /// <param name="person">16 hex digits, made up for this person on it.</param>
    Task<CallPass> PassAsync(string call, string person, CancellationToken cancellationToken);
    Task RemoveAsync(string call, string person, CancellationToken cancellationToken);
    Task EndAsync(string call, CancellationToken cancellationToken);
}

/// <summary>Uncloud's relay, api/calls.js, for a host with no LiveKit key of its own, which is how they come.</summary>
public sealed class CallRelay(HttpClient http, Uri relay, ControlDatabase database, SecretProtector protector) : ICallServer
{
    public static readonly Uri Address = new("https://www.uncloud.life/api/calls");
    private const string SecretKey = "calls_relay_secret";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private readonly Lock _lock = new();

    // The relay's LiveKit, which sends each browser on to the nearest of its own servers.
    public string Sources => "https://*.livekit.cloud wss://*.livekit.cloud";

    public async Task<CallPass> PassAsync(string call, string person, CancellationToken cancellationToken)
    {
        using var answer = await AskAsync("join", call, person, cancellationToken);
        if (answer.IsSuccessStatusCode && await ReadAsync(answer, cancellationToken) is { } said
            && said.TryGetProperty("url", out var url) && said.TryGetProperty("pass", out var pass)
            && Uri.TryCreate(url.GetString(), UriKind.Absolute, out var address) && address.Scheme == "wss"
            && address.Host.EndsWith(".livekit.cloud", StringComparison.OrdinalIgnoreCase) && pass.GetString() is { Length: > 0 } token)
            return new CallPass(address.GetLeftPart(UriPartial.Authority), token);
        if ((int)answer.StatusCode == 409 && await ReadAsync(answer, cancellationToken) is { } refused && refused.TryGetProperty("why", out var why))
            throw why.GetString() == "full" ? CallService.Full() : CallService.Busy();
        throw NotNow();
    }

    public async Task RemoveAsync(string call, string person, CancellationToken cancellationToken) => await DoAsync("remove", call, person, cancellationToken);
    public async Task EndAsync(string call, CancellationToken cancellationToken) => await DoAsync("end", call, null, cancellationToken);

    private async Task DoAsync(string what, string call, string? person, CancellationToken cancellationToken)
    {
        using var answer = await AskAsync(what, call, person, cancellationToken);
        if (!answer.IsSuccessStatusCode) throw NotNow();
    }

    private async Task<HttpResponseMessage> AskAsync(string what, string call, string? person, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Patience);
        try
        {
            return await http.PostAsJsonAsync(relay, new { @do = what, secret = Secret(), call, person }, limit.Token);
        }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw NotNow();
        }
    }

    /// <summary>
    /// What the relay tells this host's calls from every other's by: long, random, made once, and never sent to anybody on
    /// a call. Made again if it can't be read any more, which only means calls going on then can't be ended from here.
    /// </summary>
    private string Secret()
    {
        lock (_lock)
        {
            if (database.Setting(SecretKey) is { } kept && protector.Open(Convert.FromBase64String(kept), SecretKey) is { } known) return known;
            var made = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            database.SetSetting(SecretKey, Convert.ToBase64String(protector.Seal(made, SecretKey)));
            return made;
        }
    }

    internal static async Task<JsonElement?> ReadAsync(HttpResponseMessage answer, CancellationToken cancellationToken)
    {
        try { return await answer.Content.ReadFromJsonAsync<JsonElement>(cancellationToken) is { ValueKind: JsonValueKind.Object } said ? said : null; }
        catch (Exception error) when (error is JsonException or HttpRequestException or NotSupportedException) { return null; }
    }

    internal static LibraryException NotNow() => new("Calls can’t be reached just now. Try again in a moment.", "unavailable");
}

/// <summary>
/// A LiveKit of this household's own, its cloud's or a server they run (Homebase:Calls:LiveKit), whose key is here, so the
/// relay is never asked. api/calls.js does the same for everybody else.
/// </summary>
public sealed class CallKey(HttpClient http, Uri address, string key, string secret, TimeProvider? clock = null) : ICallServer
{
    /// <summary>Only getting in needs the pass: LiveKit gives whoever is in a newer one. Short, so one kept is no use to somebody taken off.</summary>
    private static readonly TimeSpan Lasts = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    /// <summary>How many seconds LiveKit keeps a call nobody has joined, and one everybody has left.</summary>
    private const int NobodyCame = 180, EverybodyLeft = 20;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>One from what's configured, or null when nothing is. Without TLS only for a server on this computer.</summary>
    public static CallKey? From(HttpClient http, string? url, string? key, string? secret)
    {
        if (string.IsNullOrWhiteSpace(url) && string.IsNullOrWhiteSpace(key) && string.IsNullOrWhiteSpace(secret)) return null;
        var given = url?.Trim() ?? "";
        // The same address as a web page's is the same server.
        if (given.StartsWith("http", StringComparison.OrdinalIgnoreCase)) given = "ws" + given[4..];
        return Uri.TryCreate(given, UriKind.Absolute, out var address)
            && (address.Scheme == "wss" || (address.Scheme == "ws" && address.IsLoopback))
            && key?.Trim() is { Length: > 0 } known && secret?.Trim() is { Length: > 0 } held
                ? new CallKey(http, address, known, held)
                : throw new InvalidOperationException("Homebase:Calls:LiveKit needs Url (wss://…), Key and Secret, all from the same LiveKit project.");
    }

    private string Web => (address.Scheme == "wss" ? "https://" : "http://") + address.Authority;

    public string Sources => address.Host.EndsWith(".livekit.cloud", StringComparison.OrdinalIgnoreCase)
        ? "https://*.livekit.cloud wss://*.livekit.cloud"
        : $"{Web} {address.GetLeftPart(UriPartial.Authority)}";

    public async Task<CallPass> PassAsync(string call, string person, CancellationToken cancellationToken)
    {
        // Made first, or found if it's there, for a project that doesn't make one for whoever comes. A wrong key is heard of here too.
        await AskAsync("CreateRoom", new { roomCreate = true },
            new { name = call, max_participants = CallService.MostPeople, empty_timeout = NobodyCame, departure_timeout = EverybodyLeft }, cancellationToken);
        return new CallPass(address.GetLeftPart(UriPartial.Authority),
            Sign(new { room = call, roomJoin = true, canPublish = true, canSubscribe = true, canPublishData = false }, person,
                // Should it have gone meanwhile, it's made again with these, so LiveKit holds to the number itself.
                new { maxParticipants = CallService.MostPeople, emptyTimeout = NobodyCame, departureTimeout = EverybodyLeft }));
    }

    // The time has LiveKit's cloud refuse every pass they were given before it, without a minute's grace.
    public Task RemoveAsync(string call, string person, CancellationToken cancellationToken) => AskAsync("RemoveParticipant",
        new { room = call, roomAdmin = true }, new { room = call, identity = person, revoke_token_ts = _clock.GetUtcNow().ToUnixTimeSeconds() }, cancellationToken);

    public Task EndAsync(string call, CancellationToken cancellationToken) =>
        AskAsync("DeleteRoom", new { roomCreate = true }, new { room = call }, cancellationToken);

    private async Task AskAsync(string what, object grant, object body, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Patience);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Web}/twirp/livekit.RoomService/{what}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Sign(grant, null, null));
        request.Content = JsonContent.Create(body);
        try
        {
            using var answer = await http.SendAsync(request, limit.Token);
            if ((int)answer.StatusCode is 401 or 403) throw new LibraryException("LiveKit doesn’t take the key this Uncloud was given.", "unavailable");
            // Somebody who has left already, or a call that's over, is as it was asked to be.
            if (!answer.IsSuccessStatusCode && !((int)answer.StatusCode == 404 && what is "DeleteRoom" or "RemoveParticipant"))
                throw CallRelay.NotNow();
        }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw CallRelay.NotNow();
        }
    }

    private string Sign(object video, string? person, object? room)
    {
        var now = _clock.GetUtcNow();
        var claims = new Dictionary<string, object>
        {
            ["iss"] = key,
            // A little early, for a clock that isn't quite right.
            ["nbf"] = now.AddSeconds(-30).ToUnixTimeSeconds(),
            ["exp"] = now.Add(Lasts).ToUnixTimeSeconds(),
            ["video"] = video,
        };
        if (person is not null) claims["sub"] = person;
        if (room is not null) claims["roomConfig"] = room;
        var body = $"{Part(new { alg = "HS256", typ = "JWT" })}.{Part(claims)}";
        return $"{body}.{Base64Url.EncodeToString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)))}";
    }

    private static string Part(object what) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(what));
}
