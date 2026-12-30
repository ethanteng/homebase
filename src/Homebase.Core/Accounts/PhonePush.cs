using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Accounts;

/// <summary>A phone to tell of something new: the address Apple gave the app on it, and whether Apple's sandbox reaches it.</summary>
public sealed record PhoneDevice(string Token, bool Sandbox);

/// <summary>
/// The phones one kind of notification goes to, each kind in a table of its own in the control database, so each can be
/// turned off on its own in the app. Each phone belongs to the sign-in that registered it and goes with it, so signing
/// out, changing the password, or the session running out stops notifications there without the phone having to say.
/// </summary>
/// <param name="table">A table's name, never anything from outside: it goes into the queries as it is.</param>
public abstract class PhoneDevices(ControlDatabase database, string table)
{
    /// <summary>Whether this is shaped like a push address: hex, 32 bytes today, and up to 100 by what Apple says.</summary>
    public static bool IsToken(string? token) =>
        token is { Length: >= 64 and <= 200 } && token.All(char.IsAsciiHexDigit);

    /// <summary>
    /// The phone signed in with this session, at this push address. One for each session. A phone already registered
    /// under another session, as after signing out and in again, or as somebody else, is told only of this one's.
    /// </summary>
    public void Register(string userId, string session, string token, bool sandbox, DateTimeOffset now)
    {
        if (!IsToken(token)) throw new LibraryException("That isn’t a push address from Apple.", "invalid");
        token = token.ToLowerInvariant();
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            DELETE FROM {table} WHERE token = $token AND session <> $session;
            INSERT INTO {table}(session, user_id, token, sandbox, added_at) VALUES ($session, $user, $token, $sandbox, $now)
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

    /// <summary>Stops telling the phone signed in with this session, as when notifications are turned off there.</summary>
    public bool Forget(string session) =>
        Execute($"DELETE FROM {table} WHERE session = $session", "$session", SessionStore.Fingerprint(session)) > 0;

    /// <summary>Stops telling a phone Apple says is gone: the app deleted, or its notifications reset.</summary>
    public void ForgetToken(string token) =>
        Execute($"DELETE FROM {table} WHERE token = $token", "$token", token.ToLowerInvariant());

    /// <summary>Whether the phone signed in with this session is one to tell.</summary>
    public bool Has(string session)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT 1 FROM {table} WHERE session = $session";
        command.Parameters.AddWithValue("$session", SessionStore.Fingerprint(session));
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Everybody with a phone to tell whose sign-in is still good.</summary>
    public IReadOnlyList<string> People(DateTimeOffset now)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT DISTINCT d.user_id FROM {table} d JOIN sessions s ON s.token_hash = d.session AND s.user_id = d.user_id
            WHERE s.expires_at > $now
            """;
        command.Parameters.AddWithValue("$now", now.ToString("O"));
        using var reader = command.ExecuteReader();
        var people = new List<string>();
        while (reader.Read()) people.Add(reader.GetString(0));
        return people;
    }

    /// <summary>The phones to tell this person on: those whose sign-in is still good.</summary>
    public IReadOnlyList<PhoneDevice> For(string userId, DateTimeOffset now)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT d.token, d.sandbox FROM {table} d JOIN sessions s ON s.token_hash = d.session
            WHERE d.user_id = $user AND s.user_id = $user AND s.expires_at > $now
            ORDER BY d.added_at
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$now", now.ToString("O"));
        using var reader = command.ExecuteReader();
        var devices = new List<PhoneDevice>();
        while (reader.Read()) devices.Add(new PhoneDevice(reader.GetString(0), reader.GetInt64(1) != 0));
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
/// Tells people's phones that something has come, through the relay at uncloud.life: Apple takes a push for the app only
/// from whoever holds the app's push key, and a host can't. The relay is given a phone's push address and which kind
/// this is, and every notification of a kind says the same, so nothing of what came leaves the host. What comes close
/// together is one notification, at most one in each <paramref name="gap"/> for each person. One that doesn't get through
/// isn't tried again: the next sends another, and the app catches up when it's opened.
/// </summary>
/// <param name="kind">What the relay calls this kind; null for mail, the first there was.</param>
/// <param name="of">What these are of, for the log.</param>
public abstract class PhonePush(PhoneDevices devices, HttpClient http, Uri relay, string? kind, string of, TimeSpan gap,
    TimeProvider clock, ILogger logger) : IDisposable
{
    /// <summary>Uncloud's own relay, which every released build of the app is reached through.</summary>
    public static readonly Uri Relay = new("https://www.uncloud.life/api/mail-push");

    private static readonly TimeSpan SendLimit = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly Lock _lock = new();
    /// <summary>People with a notification on its way, waiting out the gap.</summary>
    private readonly HashSet<string> _waiting = new(StringComparer.Ordinal);
    /// <summary>When each person's phones were last told, as <see cref="Environment.TickCount64"/>.</summary>
    private readonly Dictionary<string, long> _told = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// Something has come for this person. Their phones are told at once, or, if they were told within the gap, once it's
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
                wait = _told.TryGetValue(userId, out var last)
                    ? last + (long)gap.TotalMilliseconds - Environment.TickCount64
                    : 0;
            if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait), _stop.Token);
            lock (_lock)
            {
                // An arrival during the check needs its own turn, even if this one is no longer worth sending.
                _waiting.Remove(userId);
                waiting = false;
                if (!Worth(userId)) return;
                _told[userId] = Environment.TickCount64;
            }
            var told = true;
            foreach (var device in devices.For(userId, clock.GetUtcNow())) told &= await SendAsync(device);
            if (!told) Missed(userId);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogWarning(error, "Couldn't tell somebody's phones of {Something}", of);
            Missed(userId);
        }
        finally
        {
            if (waiting) lock (_lock) _waiting.Remove(userId);
        }
    }

    /// <summary>Whether this person is still to be told, once the gap has gone by, for a kind that can be over by then.</summary>
    protected virtual bool Worth(string userId) => true;

    /// <summary>One didn't get through to one of this person's phones, for a kind that can't leave it at that.</summary>
    protected virtual void Missed(string userId) { }

    /// <summary>Whether the relay took it, or said the phone is gone, which nothing more can be done about.</summary>
    private async Task<bool> SendAsync(PhoneDevice device)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(SendLimit);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, relay)
            {
                Content = JsonContent.Create(new { token = device.Token, sandbox = device.Sandbox, kind }, options: Json),
            };
            using var response = await http.SendAsync(request, limit.Token);
            // The app deleted from that phone, or its notifications reset: it won't be reached at this address again.
            if (response.StatusCode == HttpStatusCode.Gone) devices.ForgetToken(device.Token);
            else if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("The notification relay answered {Status}", (int)response.StatusCode);
                return false;
            }
            return true;
        }
        catch (Exception error) when (error is HttpRequestException
                                          || (error is OperationCanceledException && !_stop.IsCancellationRequested))
        {
            logger.LogWarning("Couldn't reach the notification relay: {Reason}", error.Message);
            return false;
        }
    }

    /// <summary>Stops telling anybody, as the host stops. Left undisposed: a notification still on its way may ask it.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        GC.SuppressFinalize(this);
    }
}
