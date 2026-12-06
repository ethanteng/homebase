using System.Net;
using System.Net.Http.Json;
using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Chat;

/// <summary>A phone to tell of new messages: the address Apple gave the app on it, and whether Apple's sandbox reaches it.</summary>
public sealed record ChatDevice(string Token, bool Sandbox);

/// <summary>
/// The phones each person's chat notifications go to (docs/chat.md, Notifications), in the control database. The same
/// push address Mail registers, kept apart so each can be turned off on its own under Account. Each belongs to the
/// sign-in that registered it and goes with it, as Mail's do.
/// </summary>
public sealed class ChatDevices(ControlDatabase database)
{
    /// <summary>
    /// The phone signed in with this session, at this push address. One for each session; a phone registered under
    /// another session is told only of this one's messages.
    /// </summary>
    public void Register(string userId, string session, string token, bool sandbox, DateTimeOffset now)
    {
        if (!Mail.MailDevices.IsToken(token)) throw new LibraryException("That isn’t a push address from Apple.", "invalid");
        token = token.ToLowerInvariant();
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM chat_devices WHERE token = $token AND session <> $session;
            INSERT INTO chat_devices(session, user_id, token, sandbox, added_at) VALUES ($session, $user, $token, $sandbox, $now)
            ON CONFLICT(session) DO UPDATE SET token = excluded.token, sandbox = excluded.sandbox, added_at = excluded.added_at;
            """;
        command.Parameters.AddWithValue("$session", SessionStore.Fingerprint(session));
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$token", token);
        command.Parameters.AddWithValue("$sandbox", sandbox ? 1 : 0);
        command.Parameters.AddWithValue("$now", now.ToString("O"));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>Stops telling the phone signed in with this session, as when chat notifications are turned off there.</summary>
    public bool Forget(string session) =>
        Execute("DELETE FROM chat_devices WHERE session = $session", "$session", SessionStore.Fingerprint(session)) > 0;

    /// <summary>Stops telling a phone Apple says is gone.</summary>
    public void ForgetToken(string token) =>
        Execute("DELETE FROM chat_devices WHERE token = $token", "$token", token.ToLowerInvariant());

    /// <summary>The phones to tell of this person's new messages: those whose sign-in is still good.</summary>
    public IReadOnlyList<ChatDevice> For(string userId, DateTimeOffset now)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.token, d.sandbox FROM chat_devices d JOIN sessions s ON s.token_hash = d.session
            WHERE d.user_id = $user AND s.user_id = $user AND s.expires_at > $now
            ORDER BY d.added_at
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$now", now.ToString("O"));
        using var reader = command.ExecuteReader();
        var devices = new List<ChatDevice>();
        while (reader.Read()) devices.Add(new ChatDevice(reader.GetString(0), reader.GetInt64(1) != 0));
        return devices;
    }

    private int Execute(string sql, string name, string value)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue(name, value);
        return command.ExecuteNonQuery();
    }
}

/// <summary>
/// Tells people's phones that a message has come for them (docs/chat.md, Notifications), through the relay Mail uses, which
/// says "New message" for <c>kind: "chat"</c> and nothing more: nobody's name, nothing anybody wrote, leaves the host.
/// Messages coming close together are one notification, at most one every <see cref="ChatOptions.PushGap"/> for each
/// person. One that doesn't get through isn't tried again: the next message sends another, and the app catches up.
/// </summary>
public sealed class ChatPush(ChatDevices devices, HttpClient http, Uri relay, ChatOptions options, ILogger<ChatPush> logger)
    : IDisposable
{
    private static readonly TimeSpan SendLimit = TimeSpan.FromSeconds(15);

    private readonly Lock _lock = new();
    private readonly HashSet<string> _waiting = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _told = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// A message has come for this person. Their phones are told at once, or, if they were told within the gap, once it's
    /// gone by, of everything that came meanwhile together.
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
            logger.LogWarning(error, "Couldn't tell somebody's phones of a new message");
        }
        finally
        {
            if (waiting) lock (_lock) _waiting.Remove(userId);
        }
    }

    private async Task SendAsync(ChatDevice device)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(SendLimit);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, relay)
            {
                Content = JsonContent.Create(new { token = device.Token, sandbox = device.Sandbox, kind = "chat" }),
            };
            using var response = await http.SendAsync(request, limit.Token);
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

    /// <summary>Stops telling anybody, as the host stops.</summary>
    public void Dispose() => _stop.Cancel();
}
