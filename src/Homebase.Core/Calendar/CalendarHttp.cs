using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Homebase.Core.Mail;

namespace Homebase.Core.Calendar;

/// <summary>Something to ask a calendar's server.</summary>
/// <param name="SignIn">What signs in to it, sent to no other server than the one it's for.</param>
internal sealed record CalendarAsk(HttpMethod Method, Uri Url)
{
    public AuthenticationHeaderValue? SignIn { get; init; }
    public string? Body { get; init; }
    public string ContentType { get; init; } = "application/xml; charset=utf-8";
    public IReadOnlyList<(string Name, string Value)> Headers { get; init; } = [];
}

/// <summary>What it answered, read whole.</summary>
/// <param name="Url">Where the answer came from, after any redirects.</param>
internal sealed record CalendarAnswer(Uri Url, HttpStatusCode Status, string Body, string? Tag, string? Modified, TimeSpan? RetryAfter)
{
    public bool Ok => (int)Status is >= 200 and < 300;
}

/// <summary>A server that asked not to be asked again for a while.</summary>
internal sealed class CalendarBusyException(string message, TimeSpan? after) : Exception(message)
{
    public TimeSpan? After { get; } = after;
}

/// <summary>A server that won't take what Uncloud signs in with.</summary>
/// <param name="final">Whether there's no use trying again, as when Google has ended the sign-in.</param>
internal sealed class CalendarRefusedException(string message, bool final = false) : Exception(message)
{
    public bool Final { get; } = final;
}

/// <summary>
/// Asking calendars' servers, which people name themselves by typing a server or pasting a link. Only over https, with
/// a certificate that's good, since a password or a whole calendar is in what's sent. Never this computer itself, so
/// nobody can have the host ask its own services for anything: where a name leads is checked as it's connected to,
/// redirects included, and a server on the internet can't send Uncloud to one on the home network. A redirect to
/// another site isn't followed with a password. Answers are read whole, up to a limit, within one time limit.
/// </summary>
internal sealed class CalendarHttp : IDisposable
{
    private const int MostRedirects = 5;

    private readonly CalendarOptions _options;
    /// <summary>Reaches servers on the internet and nothing else.</summary>
    private readonly HttpClient _internet;
    /// <summary>Reaches the home network as well, for a server somebody keeps there.</summary>
    private readonly HttpClient _network;

    public CalendarHttp(CalendarOptions options)
    {
        _options = options;
        _internet = Client(MailPictures.IsOnTheInternet);
        _network = Client(address => !MailServer.IsThisComputer(address) && !IsLinkLocal(address));
    }

    private HttpClient Client(Func<IPAddress, bool> allowed)
    {
        var client = new HttpClient(_options.Internet ?? new SocketsHttpHandler
        {
            // A proxy would make the connection on its own terms, past the check below.
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var found = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
                var reachable = found.Where(allowed).ToArray();
                if (reachable.Length == 0) throw NotThere(context.DnsEndPoint.Host);
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(reachable, context.DnsEndPoint.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        }, disposeHandler: _options.Internet is null)
        {
            // The time limit covers reading the answer too, below.
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Uncloud/1.0");
        return client;
    }

    public void Dispose()
    {
        _internet.Dispose();
        _network.Dispose();
    }

    /// <summary>
    /// Asks, following redirects. What goes wrong on the way comes back in words; what the server answers, whatever it
    /// is, comes back as it is.
    /// </summary>
    /// <param name="name">What to call the server in words.</param>
    public async Task<CalendarAnswer> SendAsync(CalendarAsk ask, string name, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_options.Timeout);
        var url = ask.Url;
        try
        {
            if (url.Scheme != Uri.UriSchemeHttps) throw NotSecure(url);
            var client = await ClientForAsync(url, limit.Token);
            for (var redirects = 0; ; redirects++)
            {
                using var request = new HttpRequestMessage(ask.Method, url);
                request.Headers.Authorization = ask.SignIn;
                foreach (var (header, value) in ask.Headers) request.Headers.TryAddWithoutValidation(header, value);
                if (ask.Body is not null)
                {
                    request.Content = new StringContent(ask.Body, Encoding.UTF8);
                    request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(ask.ContentType);
                }
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    var next = new Uri(url, location);
                    if (redirects == MostRedirects)
                        throw new LibraryException($"{name} kept sending Uncloud from one address to another.", "calendar_unreachable");
                    if (next.Scheme != Uri.UriSchemeHttps) throw NotSecure(next);
                    if (ask.SignIn is not null && !SameService(ask.Url, next))
                        throw new LibraryException($"{name} sent Uncloud to another site, {next.Host}, so Uncloud didn’t sign in there. " +
                                                   "If that’s where your calendars are, enter it as the server.", "calendar_server");
                    url = next;
                    continue;
                }
                var body = await ReadAsync(response.Content, name, limit.Token);
                return new CalendarAnswer(url, response.StatusCode, body, response.Headers.ETag?.ToString(),
                    response.Content.Headers.TryGetValues("Last-Modified", out var modified) ? modified.FirstOrDefault() : null,
                    After(response.Headers.RetryAfter));
            }
        }
        catch (Exception error) when (error is not LibraryException && !cancellationToken.IsCancellationRequested)
        {
            throw Explain(error, url, name);
        }
    }

    /// <summary>
    /// Whether a server is one that a sign-in to another was meant for: the same one, or another of the same service's,
    /// as iCloud's calendars are at p52-caldav.icloud.com once signed in to at caldav.icloud.com.
    /// </summary>
    internal static bool SameService(Uri one, Uri other)
    {
        if (one.Host.Equals(other.Host, StringComparison.OrdinalIgnoreCase)) return true;
        if (one.HostNameType != UriHostNameType.Dns || other.HostNameType != UriHostNameType.Dns) return false;
        static string? Parent(string host)
        {
            var labels = host.Split('.');
            // Below example.com at least, and not only a country's second level, such as co.uk.
            return labels.Length >= 3 && !(labels.Length == 3 && labels[1].Length <= 3 && labels[2].Length == 2)
                ? string.Join('.', labels[1..])
                : null;
        }
        return Parent(one.Host) is { } parent && parent.Equals(Parent(other.Host), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The client for a server somebody named: the home network's only for one that's there.</summary>
    private async Task<HttpClient> ClientForAsync(Uri url, CancellationToken cancellationToken)
    {
        if (_options.Internet is not null) return _internet;
        var addresses = IPAddress.TryParse(url.Host.Trim('[', ']'), out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(url.Host, cancellationToken);
        if (addresses.Any(MailServer.IsThisComputer)) throw NotThere(url.Host);
        return addresses.Length > 0 && addresses.All(address => !MailPictures.IsOnTheInternet(address)) ? _network : _internet;
    }

    private async Task<string> ReadAsync(HttpContent content, string name, CancellationToken cancellationToken)
    {
        LibraryException TooLarge() => new($"{name} sent more than {Storage.Describe(_options.LargestAnswer)} at once, which is too much " +
                                           "for one calendar.", "too_large");
        if (content.Headers.ContentLength > _options.LargestAnswer) throw TooLarge();
        await using var body = await content.ReadAsStreamAsync(cancellationToken);
        using var read = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        // Counted as it's read, decompressed: a server needn't say how much it will send, nor say it truthfully.
        while ((count = await body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (read.Length + count > _options.LargestAnswer) throw TooLarge();
            read.Write(buffer, 0, count);
        }
        var text = Encoding.UTF8.GetString(read.GetBuffer(), 0, (int)read.Length);
        return text.StartsWith('﻿') ? text[1..] : text;
    }

    private TimeSpan? After(RetryConditionHeaderValue? value) =>
        value?.Delta ?? (value?.Date is { } date ? date - _options.Clock.GetUtcNow() : null);

    private static bool IsLinkLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.IsIPv6LinkLocal || (address.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes() is [169, 254, ..]);
    }

    internal static LibraryException NotSecure(Uri url) => new(
        $"Uncloud only reads calendars over a secure address, one that starts with https://, and {url.Host}’s doesn’t.", "calendar_server");

    private static LibraryException NotThere(string host) => new(
        $"Uncloud won’t look for calendars at {host}. Enter the server your calendar service says to use.", "calendar_server");

    /// <summary>What went wrong reaching a server, in words somebody connecting their calendar can act on.</summary>
    private static LibraryException Explain(Exception error, Uri url, string name)
    {
        for (var inner = error; inner is not null; inner = inner.InnerException)
        {
            switch (inner)
            {
                case LibraryException said:
                    return said;
                case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain }:
                    return new LibraryException($"Uncloud couldn’t find {url.Host}. Check the server’s name.", "calendar_unreachable");
                case System.Security.Authentication.AuthenticationException:
                    return new LibraryException($"{url.Host}’s certificate couldn’t be trusted, so Uncloud didn’t send it anything.",
                        "calendar_certificate");
                case OperationCanceledException or TimeoutException:
                    return new LibraryException($"{name} didn’t respond in time. Try again in a moment.", "calendar_unreachable");
            }
        }
        return new LibraryException($"Uncloud couldn’t reach {name}: {error.Message}", "calendar_unreachable");
    }
}
