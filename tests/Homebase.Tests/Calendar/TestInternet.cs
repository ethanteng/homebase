using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Homebase.Tests.Calendar;

/// <summary>What a test asked for, as a server would see it.</summary>
internal sealed record TestRequest(string Method, Uri Url, string? SignIn, string Body, string? Depth, string? IfNoneMatch, string? IfMatch = null,
    string? ScheduleReply = null)
{
    public string Path => Url.AbsolutePath;
}

/// <summary>Part of the internet that stands in for a service.</summary>
internal interface ITestSite
{
    bool Serves(string host);
    HttpResponseMessage Answer(TestRequest request);
}

/// <summary>
/// The internet, as far as the calendar engine can tell: each service answers at its real address, in memory, and
/// anywhere else isn't there. So what's tested is the addresses Uncloud really asks.
/// </summary>
internal sealed class TestInternet(params ITestSite[] sites) : HttpMessageHandler
{
    /// <summary>Everything asked for, in order.</summary>
    public ConcurrentQueue<TestRequest> Requests { get; } = new();

    /// <summary>When set, nothing can be reached.</summary>
    public bool Down { get; set; }
    public Func<TestRequest, CancellationToken, Task<HttpResponseMessage?>>? InsteadAsync { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        var request = new TestRequest(message.Method.Method, message.RequestUri!, message.Headers.Authorization?.ToString(),
            message.Content is null ? "" : await message.Content.ReadAsStringAsync(cancellationToken),
            message.Headers.TryGetValues("Depth", out var depth) ? depth.Single() : null,
            message.Headers.TryGetValues("If-None-Match", out var tag) ? tag.Single() : null,
            message.Headers.TryGetValues("If-Match", out var over) ? over.Single() : null,
            message.Headers.TryGetValues("Schedule-Reply", out var reply) ? reply.Single() : null);
        Requests.Enqueue(request);
        if (InsteadAsync is { } instead && await instead(request, cancellationToken) is { } response) return response;
        var site = sites.FirstOrDefault(site => site.Serves(request.Url.Host));
        if (Down || site is null) throw new HttpRequestException("Not there", new SocketException((int)SocketError.HostNotFound));
        lock (site) return site.Answer(request);
    }

    public static HttpResponseMessage Text(string text, string type = "text/plain", HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(text, Encoding.UTF8, type) };
}

/// <summary>Sites with a calendar at a link, each whatever the test says it is now.</summary>
internal sealed class TestLinks : ITestSite
{
    private readonly Dictionary<string, Func<TestRequest, HttpResponseMessage>> _links = new(StringComparer.Ordinal);

    public bool Serves(string host) => _links.Keys.Any(link => new Uri(link).Host == host);

    public HttpResponseMessage Answer(TestRequest request) =>
        _links.TryGetValue(request.Url.AbsoluteUri, out var answer) ? answer(request) : new HttpResponseMessage(HttpStatusCode.NotFound);

    public void Set(string link, Func<TestRequest, HttpResponseMessage> answer)
    {
        lock (this) _links[link] = answer;
    }

    public void Set(string link, string calendar) => Set(link, _ => TestInternet.Text(calendar, "text/calendar"));
}

/// <summary>A clock a test moves on itself.</summary>
internal sealed class TestClock : TimeProvider
{
    private long _ahead;

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + TimeSpan.FromTicks(Interlocked.Read(ref _ahead));

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ahead, by.Ticks);
}
