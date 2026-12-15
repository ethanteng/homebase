using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Uncloud.Desktop;

/// <summary>
/// Asks the host where this computer should listen for a browser on its way back from Google, given where it's listening
/// now; null for nowhere. Waits until that's different, for a while.
/// </summary>
/// <exception cref="PairingException">The host couldn't be asked, or can't say.</exception>
public delegate Task<string?> WhereSignInsReturn(string? listening, CancellationToken cancellationToken);

/// <summary>
/// Catches a browser on this computer on its way back from signing in to Google for a calendar, and sends it on to the
/// host, so there's no address to copy and paste (docs/calendar.md, The Uncloud app catching it).
///
/// Google sends the browser to 127.0.0.1 on whatever computer it's on. This listens there, on 127.0.0.1 alone and only
/// while the host says the person this computer was added for is signing in. It finishes nothing: the browser goes on to
/// the one address this computer was added at, which came from neither the browser nor the host's answer, and the sign-in
/// is finished there only in the session of whoever started it.
/// </summary>
/// <param name="host">The address this computer was added at.</param>
public sealed class SignInCatcher(Uri host, WhereSignInsReturn ask, ILogger logger) : IAsyncDisposable
{
    /// <summary>The one path a browser back from Google comes to, as the host's own.</summary>
    public const string ReturnPath = "/api/calendar/accounts/google/return";

    /// <summary>How long after the host can't be reached it's asked again, at first; twice as long each time, up to <see cref="AgainAtMost"/>.</summary>
    internal TimeSpan AgainAfter { get; init; } = TimeSpan.FromSeconds(5);
    internal TimeSpan AgainAtMost { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How long a host that can't say is left before it's asked again: one from before it could, until it's updated.</summary>
    internal TimeSpan UnknownFor { get; init; } = TimeSpan.FromMinutes(30);

    private readonly CancellationTokenSource _stopping = new();
    private WebApplication? _listener;
    private Task _running = Task.CompletedTask;

    /// <summary>Where it's listening, as the host gave it, whether or not the port could be had; null for nowhere.</summary>
    internal string? Listening { get; private set; }

    public void Start() => _running = Task.Run(() => RunAsync(_stopping.Token));

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var again = AgainAfter;
        try
        {
            while (true)
            {
                TimeSpan wait;
                try
                {
                    var asked = DateTimeOffset.UtcNow;
                    var redirect = await ask(Listening, cancellationToken);
                    again = AgainAfter;
                    if (redirect != Listening) await MoveAsync(redirect, cancellationToken);
                    // A host that answers at once that nothing is different isn't asked over and over.
                    else if (DateTimeOffset.UtcNow - asked < TimeSpan.FromSeconds(1)) await Task.Delay(AgainAfter, cancellationToken);
                    continue;
                }
                catch (PairingException error) when (error.Status is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized)
                {
                    wait = UnknownFor;
                }
                // Out of reach, or something else answering in its place, such as a hotel's own page: asked again before long.
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    wait = again;
                    again = again * 2 < AgainAtMost ? again * 2 : AgainAtMost;
                }
                // What it was told no longer stands once the host can't be asked whether it does. Told again, it listens again.
                await MoveAsync(null, cancellationToken);
                await Task.Delay(wait, cancellationToken);
            }
        }
        // Closing, or disconnecting from that host.
        catch (Exception) when (cancellationToken.IsCancellationRequested) { }
    }

    /// <summary>Listens where the host says, and nowhere else.</summary>
    private async Task MoveAsync(string? redirect, CancellationToken cancellationToken)
    {
        await StopListeningAsync();
        Listening = redirect;
        if (redirect is null) return;
        if (PortOf(redirect) is not { } port)
        {
            logger.LogWarning("Uncloud asked this computer to listen somewhere it won’t");
            return;
        }
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        // The app decides when it closes, not this.
        builder.Services.AddSingleton<IHostLifetime, HostFoldersBridge.AppLifetime>();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port));
        var listener = builder.Build();
        listener.Run(context => Answer(context, port));
        try
        {
            await listener.StartAsync(cancellationToken);
            _listener = listener;
            logger.LogInformation("Waiting for a browser to come back from Google");
        }
        catch (Exception error)
        {
            await listener.DisposeAsync();
            if (error is OperationCanceledException) throw;
            // Something else here has the port: the address is pasted instead, as on a computer without the app.
            logger.LogInformation("Couldn’t wait for a browser to come back from Google: {Reason}", error.Message);
        }
    }

    /// <summary>The port of an address Google can send a browser back to here, or null for anything but that.</summary>
    internal static int? PortOf(string redirect) =>
        Uri.TryCreate(redirect, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttp && url.Host == "127.0.0.1"
        && url.Port >= 1024 && redirect == $"http://127.0.0.1:{url.Port}{ReturnPath}"
            ? url.Port
            : null;

    private Task Answer(HttpContext context, int port)
    {
        var request = context.Request;
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        // Asked for by this address and no name somebody else has pointed here.
        if (!HttpMethods.IsGet(request.Method) || request.Host.Value != $"127.0.0.1:{port}" || request.Path != ReturnPath
            || !request.QueryString.HasValue)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }
        context.Response.Redirect(new Uri(host, ReturnPath + request.QueryString.Value).AbsoluteUri);
        return Task.CompletedTask;
    }

    private async Task StopListeningAsync()
    {
        Listening = null;
        if (_listener is not { } listener) return;
        _listener = null;
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await listener.StopAsync(patience.Token); }
        catch (OperationCanceledException) { }
        await listener.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        await _running;
        await StopListeningAsync();
        _stopping.Dispose();
    }
}
