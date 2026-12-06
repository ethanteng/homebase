using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace Homebase.Core.Mail;

/// <summary>A picture from the internet, fetched by the host for a message somebody asked to see the pictures of.</summary>
public sealed record MailPicture(byte[] Content, string Type);

/// <summary>
/// Fetches the pictures a message asks for from the internet, when its reader asks to see them, so the sender learns
/// the host's address at most, never the phone's or where it is. A message is somebody else's: what it asks the host
/// to fetch could be on the home network or the tailnet, so every address a name leads to is checked as it's
/// connected to, redirects included, and only addresses on the internet are reached. Only pictures come back, and
/// not big ones.
/// </summary>
public sealed class MailPictures : IDisposable
{
    public const long Largest = 10 * 1024 * 1024;

    private readonly HttpClient _client;
    private readonly TimeSpan _deadline;

    public MailPictures(MailOptions options)
    {
        _deadline = options.PictureDeadline;
        var handler = new SocketsHttpHandler
        {
            // A proxy would make the connection on its own terms, past the check below.
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 3,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken);
                var allowed = addresses.Where(address => options.PicturesFromThisNetwork || IsOnTheInternet(address)).ToArray();
                if (allowed.Length == 0)
                    throw new LibraryException("That picture isn’t on the internet, so Uncloud won’t fetch it.", "forbidden");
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
        };
        // The deadline and the limit on size are kept while the picture is read, below: the client's own stop at its
        // headers, which is as far as they'd reach.
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        // Nothing that says who's asking, or from where.
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible)");
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
    }

    public void Dispose() => _client.Dispose();

    public async Task<MailPicture> FetchAsync(string url, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new LibraryException("That picture isn’t on the web.", "not_found");
        // One deadline from asking to the last byte, so a site that answers at once and then sends nothing can't
        // keep the request open.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_deadline);
        try
        {
            using var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
                throw new LibraryException($"The picture’s site returned error {(int)response.StatusCode}.", "unavailable");
            var type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
            if (type is null || !type.StartsWith("image/", StringComparison.Ordinal))
                throw new LibraryException("That isn’t a picture.", "unreadable");
            if (response.Content.Headers.ContentLength > Largest)
                throw new LibraryException("That picture is too big to fetch.", "too_large");
            // Counted as it's read, decompressed: a site needn't say how big it is, nor say it truthfully.
            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var content = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, deadline.Token)) > 0)
            {
                if (content.Length + read > Largest) throw new LibraryException("That picture is too big to fetch.", "too_large");
                content.Write(buffer, 0, read);
            }
            return new MailPicture(content.ToArray(), type);
        }
        catch (HttpRequestException error) when (error.InnerException is LibraryException refused)
        {
            throw refused;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LibraryException("The picture’s site took too long.", "unavailable");
        }
        catch (Exception error) when (error is HttpRequestException or SocketException or IOException)
        {
            throw new LibraryException("The picture’s site couldn’t be reached.", "unavailable");
        }
    }

    /// <summary>
    /// An address on the internet: not this computer, the home network, the tailnet (CGNAT, and unique local
    /// addresses), link-local, multicast, or the ranges kept for documentation, testing and the future.
    /// </summary>
    private static readonly byte[] Nat64 = [0x00, 0x64, 0xff, 0x9b, 0, 0, 0, 0, 0, 0, 0, 0];

    public static bool IsOnTheInternet(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return !(b[0] is 0 or 10 or 127 || b[0] >= 224
                     || (b[0] == 100 && b[1] >= 64 && b[1] < 128)
                     || (b[0] == 169 && b[1] == 254)
                     || (b[0] == 172 && b[1] >= 16 && b[1] < 32)
                     || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)
                     || (b[0] == 192 && b[1] == 168)
                     || (b[0] == 198 && b[1] is 18 or 19)
                     || (b[0] == 198 && b[1] == 51 && b[2] == 100)
                     || (b[0] == 203 && b[1] == 0 && b[2] == 113));
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return false;
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.IPv6None) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal
            || address.IsIPv6UniqueLocal || address.IsIPv6Multicast)
            return false;
        var bytes = address.GetAddressBytes();
        // An IPv4 address carried inside an IPv6 one is judged as itself: NAT64's (64:ff9b::/96), which an IPv6-only
        // network's DNS64 gives for every site that has only IPv4, and 6to4's (2002::/16).
        if (bytes[..12].SequenceEqual(Nat64)) return IsOnTheInternet(new IPAddress(bytes[12..]));
        // Otherwise global unicast only (2000::/3), and of that not documentation (2001:db8::/32).
        if ((bytes[0] & 0xE0) != 0x20) return false;
        if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0D && bytes[3] == 0xB8) return false;
        if (bytes[0] == 0x20 && bytes[1] == 0x02) return IsOnTheInternet(new IPAddress(bytes[2..6]));
        return true;
    }
}
