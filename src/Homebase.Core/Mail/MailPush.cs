using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Mail;

/// <summary>
/// Tells people's phones that new mail has come (docs/mail.md, Notifications), through the relay at uncloud.life:
/// Apple takes a push for the app only from whoever holds the app's push key, and a host can't. The relay is given a
/// phone's push address and nothing else, and every notification says the same "New mail", so nothing about anybody's
/// mail leaves the host. Mail coming close together is one notification. A notification that doesn't get through isn't
/// tried again: the next mail sends another, and the app catches up when it's opened.
/// </summary>
public sealed class MailPush(MailDevices devices, HttpClient http, Uri relay, MailOptions options, ILogger<MailPush> logger)
    : IDisposable
{
    /// <summary>Uncloud's own relay, which every released build of the app is reached through.</summary>
    public static readonly Uri Relay = new("https://www.uncloud.life/api/mail-push");

    private static readonly TimeSpan SendLimit = TimeSpan.FromSeconds(15);

    private readonly Lock _lock = new();
    /// <summary>People with a notification on its way, waiting out <see cref="MailOptions.PushGap"/>.</summary>
    private readonly HashSet<string> _waiting = new(StringComparer.Ordinal);
    /// <summary>When each person's phones were last told, as <see cref="Environment.TickCount64"/>.</summary>
    private readonly Dictionary<string, long> _told = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// New mail has come for this person. Their phones are told at once, or, if they were told within
    /// <see cref="MailOptions.PushGap"/>, once it's gone by, of everything that came meanwhile together.
    /// </summary>
    public void Arrived(string userId)
    {
        lock (_lock)
            if (_stop.IsCancellationRequested || !_waiting.Add(userId)) return;
        _ = Task.Run(() => TellAsync(userId));
    }

    private async Task TellAsync(string userId)
    {
        var waiting = true;
        try
        {
            long wait;
            lock (_lock)
                wait = _told.TryGetValue(userId, out var told)
                    ? told + (long)options.PushGap.TotalMilliseconds - Environment.TickCount64
                    : 0;
            if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait), _stop.Token);
            // Mail that comes from here on is told of by the next one.
            lock (_lock)
            {
                _waiting.Remove(userId);
                _told[userId] = Environment.TickCount64;
            }
            waiting = false;
            foreach (var device in devices.For(userId, options.Clock.GetUtcNow())) await SendAsync(device);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogWarning(error, "Couldn't tell somebody's phones of new mail");
        }
        finally
        {
            if (waiting) lock (_lock) _waiting.Remove(userId);
        }
    }

    private async Task SendAsync(MailDevice device)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(SendLimit);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, relay)
            {
                Content = JsonContent.Create(new { token = device.Token, sandbox = device.Sandbox }),
            };
            using var response = await http.SendAsync(request, limit.Token);
            // The app deleted from that phone, or its notifications reset: it won't be reached at this address again.
            if (response.StatusCode == HttpStatusCode.Gone) devices.ForgetToken(device.Token);
            else if (!response.IsSuccessStatusCode)
                logger.LogWarning("The notification relay answered {Status}", (int)response.StatusCode);
        }
        catch (Exception error) when (error is HttpRequestException
                                          || (error is OperationCanceledException && !_stop.IsCancellationRequested))
        {
            logger.LogWarning("Couldn't reach the notification relay: {Reason}", error.Message);
        }
    }

    /// <summary>Stops telling anybody, as the host stops. Left undisposed: a notification still on its way may ask it.</summary>
    public void Dispose() => _stop.Cancel();
}
