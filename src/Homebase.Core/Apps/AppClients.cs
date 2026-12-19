using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Homebase.Core.Chat;
using Homebase.Core.Mail;

namespace Homebase.Core.Apps;

/// <summary>An app as the document it's known by describes it.</summary>
/// <param name="Id">That document's address.</param>
/// <param name="Name">What to call it: what it calls itself if it's from a site Uncloud knows, and otherwise the site.</param>
public sealed record AppClient(string Id, string Name, string Host, IReadOnlyList<string> Returns)
{
    /// <summary>
    /// Whether the app may be sent back here: an address it gave, exactly, on its own site, or on the computer the
    /// browser is on, where an app listens on whichever port it was given.
    /// </summary>
    public bool ReturnsTo(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0) return false;
        if (IsThisComputer(uri))
            // Written the one way, since it's the browser that reads it next, and not as this does.
            return uri.AbsoluteUri == address && Returns.Any(given => Uri.TryCreate(given, UriKind.Absolute, out var one) && IsThisComputer(one)
                && one.Host.Equals(uri.Host, StringComparison.OrdinalIgnoreCase) && one.PathAndQuery == uri.PathAndQuery);
        // On its own site, so the site somebody is shown is the one that gets the answer.
        return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.IdnHost.Equals(Host, StringComparison.OrdinalIgnoreCase)
            && Returns.Contains(address, StringComparer.Ordinal);
    }

    /// <summary>An app on the same computer as the browser. Any program there could be the one listening.</summary>
    public static bool IsThisComputer(Uri uri) => uri.Scheme == Uri.UriSchemeHttp && uri.Host is "localhost" or "127.0.0.1" or "[::1]";
}

/// <summary>
/// Finds out what an app is from the address it gives as its name (an OAuth Client ID Metadata Document): a small piece
/// of JSON on its own site, which says what it's called and where to send somebody back. Nothing is registered here, so
/// there's nothing for a stranger to fill up. It's fetched only for somebody signed in, only over HTTPS from the
/// internet, never from the home network, and without following it anywhere else.
/// </summary>
public sealed class AppClients : IDisposable
{
    private const int Largest = 64 * 1024;
    private const int LongestName = 60;
    private const int MostKept = 100;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Sites whose own word for what their app is called is taken. Anybody can write "Claude" in a document, so an app
    /// from anywhere else goes by its site's name.
    /// </summary>
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase) { "claude.ai", "claude.com", "chatgpt.com" };

    private readonly ConcurrentDictionary<string, (AppClient Client, DateTimeOffset Until)> _found = new(StringComparer.Ordinal);
    private readonly HttpClient _client;
    private readonly TimeProvider _clock;

    public AppClients(AppOptions options)
    {
        _clock = options.Clock;
        _client = new HttpClient(options.Descriptions ?? new SocketsHttpHandler
        {
            // A proxy would make the connection on its own terms, past the check below.
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
                var allowed = addresses.Where(MailPictures.IsOnTheInternet).ToArray();
                if (allowed.Length == 0) throw new HttpRequestException("That app’s site isn’t on the internet.");
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        }, disposeHandler: options.Descriptions is null) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("Uncloud");
        _client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public void Dispose() => _client.Dispose();

    public async Task<AppClient> FindAsync(string? id, CancellationToken cancellationToken)
    {
        var uri = Address(id);
        var now = _clock.GetUtcNow();
        if (_found.TryGetValue(id!, out var known) && now < known.Until) return known.Client;
        var client = Describe(id!, uri, await FetchAsync(uri, cancellationToken));
        foreach (var (old, entry) in _found)
            if (now >= entry.Until) _found.TryRemove(old, out _);
        if (_found.Count < MostKept) _found[id!] = (client, now + Kept);
        return client;
    }

    /// <summary>
    /// An app's name for itself has to be a page on a site: HTTPS, at its usual port, by name, with a path, and written one
    /// way. In plain letters, since a site's name in others can look just like one somebody trusts: it's shown as xn--….
    /// </summary>
    private static Uri Address(string? id) =>
        id is { Length: > 0 and <= 500 } && id.All(char.IsAscii) && Uri.TryCreate(id, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.') && uri.UserInfo.Length == 0
        && uri.Fragment.Length == 0 && uri.AbsolutePath.Length > 1 && uri.AbsoluteUri == id
            ? uri
            : throw new LibraryException(
                "This app can’t connect to Uncloud: it doesn’t say what it is in a way Uncloud understands. An up-to-date version of it may.", "invalid");

    private async Task<byte[]> FetchAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Deadline);
        try
        {
            using var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode != HttpStatusCode.OK) throw Unreadable(uri);
            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var content = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await body.ReadAsync(buffer, deadline.Token)) > 0)
            {
                if (content.Length + read > Largest) throw Unreadable(uri);
                content.Write(buffer, 0, read);
            }
            return content.ToArray();
        }
        catch (Exception error) when (error is HttpRequestException or SocketException or IOException
            || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new LibraryException($"Uncloud couldn’t reach {uri.Host} to check this app. Try again in a moment.", "unavailable");
        }
    }

    private static AppClient Describe(string id, Uri uri, byte[] content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "client_id") != id || Text(root, "client_name") is not { } called
                || !root.TryGetProperty("redirect_uris", out var returns) || returns.ValueKind != JsonValueKind.Array)
                throw Unreadable(uri);
            var addresses = returns.EnumerateArray().Where(one => one.ValueKind == JsonValueKind.String)
                .Select(one => one.GetString()!).Take(50).ToList();
            if (addresses.Count == 0) throw Unreadable(uri);
            var name = ChatService.Plain(called);
            if (name.Length > LongestName) name = name[..LongestName];
            return new AppClient(id, Known.Contains(uri.IdnHost) && name.Length > 0 ? name : uri.IdnHost, uri.IdnHost, addresses);
        }
        // Not JSON, or text in it that isn't any.
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw Unreadable(uri);
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static LibraryException Unreadable(Uri uri) =>
        new($"{uri.Host} doesn’t say what this app is in a way Uncloud can check, so it can’t be connected.", "invalid");
}
