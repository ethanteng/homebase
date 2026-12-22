using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Home;

/// <summary>Where Ask Linc answers, and what time it is.</summary>
public sealed class AskLincOptions
{
    /// <summary>Ask Linc's API (docs/home.md, Ask Linc).</summary>
    public Uri Address { get; init; } = new("https://finsight-backend-hrel.onrender.com");

    /// <summary>What stands in for the internet in tests.</summary>
    public HttpMessageHandler? Handler { get; init; }

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Another address, which has to keep what's sent to it from being read on the way: the keys go there.</summary>
    public static AskLincOptions At(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return new();
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var at) || !(at.Scheme == Uri.UriSchemeHttps || at.Scheme == Uri.UriSchemeHttp && at.IsLoopback))
            throw new InvalidOperationException("Homebase:AskLinc:Address has to be an https address, or one on this computer.");
        return new() { Address = at };
    }
}

/// <summary>What there is to show from Ask Linc.</summary>
public static class LincState
{
    /// <summary>No key's been given.</summary>
    public const string Unset = "unset";
    /// <summary>Ask Linc doesn't take the key any more.</summary>
    public const string Refused = "refused";
    /// <summary>Their address isn't verified at Ask Linc.</summary>
    public const string Unverified = "unverified";
    /// <summary>They have nothing in Ask Linc yet.</summary>
    public const string Empty = "empty";
    public const string Ready = "ready";
}

/// <summary>
/// Somebody's money as Ask Linc last had it. Anything null isn't known, which is never the same as zero, and debts are what's
/// owed, above zero.
/// </summary>
/// <param name="LeavesOut">The kinds of balance its net worth is missing: cash, investments or debt.</param>
/// <param name="Old">The day its oldest balance is from, where that's too long ago or some are missing.</param>
/// <param name="Missing">Whether something couldn't be read, so that accounts may be missing.</param>
/// <param name="Reconnect">Whether a bank has to be connected again in Ask Linc.</param>
/// <param name="Change">How far net worth has come in the last 30 days, where the days can be compared.</param>
public sealed record LincSummary(string Currency, double? NetWorth, IReadOnlyList<string> LeavesOut, double? Cash, double? Investments, double? Debt,
    double? HomeValue, DateTimeOffset? Old, bool Missing, bool Reconnect, LincChange? Change, IReadOnlyList<LincPoint> Points, IReadOnlyList<LincAccount> Accounts, int AccountCount);

public sealed record LincChange(double Amount, int Days);

public sealed record LincPoint(string Day, double NetWorth);

/// <param name="Old">When its balance is from, where that's too long ago.</param>
public sealed record LincAccount(string Id, string? Name, string? Institution, string Group, double? Balance, string? Currency, DateTimeOffset? Old);

public sealed record LincTransactions(DateTimeOffset? Old, bool Missing, IReadOnlyList<LincTransaction> Transactions);

/// <param name="Amount">Above zero for money that came in, below for what went out.</param>
public sealed record LincTransaction(string Id, string Day, string? Name, double? Amount, string? Currency, string? Category);

/// <summary>One of the Ask Lincs somebody has connected, by what they call it.</summary>
public sealed record LincConnection(string Id, string Name);

/// <param name="Called">The account's name when there are several, captured with the key used for the answer.</param>
public sealed record LincAnswer<T>(string State, T? Said = null, DateTimeOffset? CachedAt = null, string? Called = null) where T : class;

/// <summary>
/// Somebody's money, from their own Ask Linc accounts (docs/home.md, Ask Linc). They give this Uncloud a key to each that can only
/// read, which is kept sealed as their other accounts' are and never given back to a browser. The host does the asking,
/// and only while one of their widgets is being looked at. What's said is kept in memory alone, for a few minutes.
/// </summary>
public sealed partial class AskLincService(AskLincOptions options, ConnectorStore connectors, ILogger<AskLincService> log) : IDisposable
{
    public const string ProviderName = "asklinc";

    /// <summary>The one connected while there could only be one. Widgets put out then don't say which they're for, and are for it.</summary>
    public const string First = "first";

    private const string Unnamed = "Ask Linc";

    /// <summary>Ask Linc has nothing newer than its own last look at the banks, so there's no use asking often.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5), AfterFailing = TimeSpan.FromMinutes(1), TooOld = TimeSpan.FromHours(1);
    private const int Days = 30, MostTransactions = 10, MostAccounts = 200, MostText = 200, MostConnections = 20, MostName = 40;

    private readonly HttpClient _client = Client(options);
    private readonly ConcurrentDictionary<(string UserId, string Id), Connection> _connections = new();

    // Serialize changes to the saved keys and what's cached for them, but never hold the lock during a provider request.
    private readonly Lock _changing = new();

    private sealed class Connection
    {
        public long Revision;
        public Kept? Kept;
    }

    /// <summary>What's been said to one key. Another key starts again, so nothing said to one is shown for the next.</summary>
    private sealed class Kept(string key)
    {
        public readonly string Key = key;
        public readonly Said<LincSummary> Summary = new();
        public readonly Said<LincTransactions> Transactions = new();
    }

    private sealed class Said<T> where T : class
    {
        public readonly SemaphoreSlim Turn = new(1, 1);
        public LincAnswer<T>? Answer;
        public DateTimeOffset Fetched = DateTimeOffset.MinValue;
        public DateTimeOffset Next = DateTimeOffset.MinValue;
    }

    /// <summary>An answer from Ask Linc about the account rather than from it.</summary>
    private sealed class NotReady(string state) : Exception
    {
        public string State { get; } = state;
    }

    /// <summary>As Ask Linc makes them. Something else in the field, such as a password that a browser filled in, never leaves here.</summary>
    [GeneratedRegex(@"\Alinc_[A-Za-z0-9_-]{8,200}\z")]
    private static partial Regex Key();

    private static HttpClient Client(AskLincOptions options)
    {
        var client = new HttpClient(options.Handler ?? new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            // The key is for this address and no other.
            AllowAutoRedirect = false,
            UseCookies = false
        }, options.Handler is null)
        {
            // It can have to wake up first.
            Timeout = TimeSpan.FromSeconds(45),
            MaxResponseContentBufferSize = 4 * 1024 * 1024
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Uncloud/1.0 https://www.uncloud.life");
        return client;
    }

    /// <summary>The Ask Lincs somebody has connected, the first of them first.</summary>
    public IReadOnlyList<LincConnection> Connections(string userId) =>
        [.. connectors.Held(userId, ProviderName).Select(held =>
            new LincConnection(held.Provider == ProviderName ? First : held.Provider[(ProviderName.Length + 1)..], held.AccountName ?? Unnamed))];

    /// <summary>Connects another Ask Linc, once it has taken the key.</summary>
    public async Task<LincConnection> AddAsync(string userId, string? typed, string? name, CancellationToken cancellationToken, string? connectionId = null)
    {
        var called = Called(name);
        var id = connectionId ?? Guid.NewGuid().ToString("N");
        if (!Guid.TryParseExact(id, "N", out var parsed) || parsed.ToString("N") != id)
            throw new LibraryException("That isn’t an Ask Linc connection id.", "invalid");
        var key = typed?.Trim();
        // A response can have gone missing after the connection was saved, even if Ask Linc is now unreachable.
        lock (_changing)
        {
            if (Replayed(userId, id, key, Connections(userId)) is { } previous) return previous;
        }
        var kept = await TryAsync(typed, cancellationToken);
        lock (_changing)
        {
            var others = Connections(userId);
            // Another attempt with the same id may have finished while the provider was answering.
            if (Replayed(userId, id, key, others) is { } previous) return previous;
            if (others.Count >= MostConnections) throw new LibraryException("That’s as many Ask Linc accounts as there can be.", "invalid");
            OnlyOnce(userId, kept.Key, others);
            for (var number = 1; called is null; number++)
            {
                var next = number == 1 ? Unnamed : $"{Unnamed} {number}";
                if (!others.Any(other => string.Equals(other.Name, next, StringComparison.OrdinalIgnoreCase))) called = next;
            }
            var added = new LincConnection(id, called);
            connectors.Save(userId, Provider(added.Id), kept.Key, added.Name);
            _connections[(userId, added.Id)] = new Connection { Kept = kept };
            return added;
        }
    }

    /// <summary>Gives one of them another name, or another key once Ask Linc has taken it. A key that's refused leaves both as they were.</summary>
    public async Task ChangeAsync(string userId, string id, string? typed, string? name, CancellationToken cancellationToken)
    {
        var called = Called(name);
        Connection connection;
        long revision;
        lock (_changing)
        {
            // A stored connection can need a replacement key even when its sealed secret can't be opened.
            if (!Connections(userId).Any(each => each.Id == id)) throw Gone();
            connection = _connections.GetOrAdd((userId, id), _ => new Connection());
            revision = ++connection.Revision;
        }
        var kept = string.IsNullOrWhiteSpace(typed) ? null : await TryAsync(typed, cancellationToken);
        lock (_changing)
        {
            if (connection.Revision != revision)
                throw new LibraryException("The Ask Linc connection changed while this key was being checked. Try again.", "conflict");
            if (Connections(userId).FirstOrDefault(each => each.Id == id) is not { } now) throw Gone();
            if (kept is null)
            {
                if (called is not null) connectors.Rename(userId, Provider(id), called);
                return;
            }
            OnlyOnce(userId, kept.Key, Connections(userId).Where(other => other.Id != id));
            connectors.Save(userId, Provider(id), kept.Key, called ?? now.Name);
            connection.Kept = kept;
        }
    }

    public void Disconnect(string userId, string id)
    {
        lock (_changing)
        {
            connectors.Clear(userId, Provider(id));
            // Whoever is still trying a key for it finds that it's changed.
            if (!_connections.TryRemove((userId, id), out var connection)) return;
            connection.Revision++;
            connection.Kept = null;
        }
    }

    public async Task<LincAnswer<LincSummary>> SummaryAsync(string userId, string id, CancellationToken cancellationToken)
    {
        var (kept, called) = Of(userId, id);
        return kept is null ? new LincAnswer<LincSummary>(LincState.Unset, Called: called)
            : (await SayAsync(kept.Summary, () => SummaryAsync(kept.Key), cancellationToken)) with { Called = called };
    }

    public async Task<LincAnswer<LincTransactions>> TransactionsAsync(string userId, string id, CancellationToken cancellationToken)
    {
        var (kept, called) = Of(userId, id);
        return kept is null ? new LincAnswer<LincTransactions>(LincState.Unset, Called: called)
            : (await SayAsync(kept.Transactions, () => TransactionsAsync(kept.Key), cancellationToken)) with { Called = called };
    }

    private static string Provider(string id) => id == First ? ProviderName : $"{ProviderName}:{id}";

    private static LibraryException Gone() => new("That Ask Linc account isn’t connected any more.", "not_found");

    /// <summary>A name as it's kept, or null where none was given.</summary>
    private static string? Called(string? name)
    {
        var called = name?.Trim() ?? "";
        if (called.Length > MostName || called.Any(char.IsControl)) throw new LibraryException($"A name can have up to {MostName} characters.", "invalid");
        return called.Length == 0 ? null : called;
    }

    private LincConnection? Replayed(string userId, string id, string? key, IReadOnlyList<LincConnection> others)
    {
        if (others.FirstOrDefault(other => other.Id == id) is not { } previous) return null;
        if (key is not null && connectors.LoadSecret(userId, Provider(id)) == key) return previous;
        throw new LibraryException("That connection has changed since this request was made. Check your Ask Linc accounts.", "conflict");
    }

    private void OnlyOnce(string userId, string key, IEnumerable<LincConnection> others)
    {
        if (others.FirstOrDefault(other => connectors.LoadSecret(userId, Provider(other.Id)) == key) is { } same)
            throw new LibraryException($"That key is already connected, as “{same.Name}”.", "invalid");
    }

    /// <summary>What Ask Linc says to a key that's new here, or why it can't be kept.</summary>
    private async Task<Kept> TryAsync(string? typed, CancellationToken cancellationToken)
    {
        var key = typed?.Trim() ?? "";
        if (!Key().IsMatch(key)) throw new LibraryException("That isn’t an Ask Linc key. They start with “linc_”.", "invalid");
        var kept = new Kept(key);
        var answer = await SayAsync(kept.Summary, () => SummaryAsync(key), cancellationToken);
        if (answer.State == LincState.Refused) throw new LibraryException("Ask Linc didn’t accept that key.", "invalid");
        if (answer.State == LincState.Unverified) throw new LibraryException("Verify your email address in Ask Linc first.", "invalid");
        return kept;
    }

    private (Kept? Kept, string? Called) Of(string userId, string id)
    {
        lock (_changing)
        {
            // Capture the name and the key together. A change while Ask Linc is answering cannot relabel its old data.
            var connections = Connections(userId);
            var current = connections.FirstOrDefault(each => each.Id == id);
            var called = connections.Count > 1 ? current?.Name : null;
            if (current is null || connectors.LoadSecret(userId, Provider(id)) is not { } key) return (null, called);
            var connection = _connections.GetOrAdd((userId, id), _ => new Connection());
            if (connection.Kept?.Key != key)
                connection.Kept = new Kept(key);
            return (connection.Kept, called);
        }
    }

    /// <summary>Several widgets at once are one request, which whoever asked first going away doesn't stop.</summary>
    private async Task<LincAnswer<T>> SayAsync<T>(Said<T> said, Func<Task<T>> read, CancellationToken cancellationToken) where T : class
    {
        await said.Turn.WaitAsync(cancellationToken);
        try
        {
            var now = options.Clock.GetUtcNow();
            if (now >= said.Next)
            {
                try
                {
                    said.Answer = new LincAnswer<T>(LincState.Ready, await read());
                    said.Fetched = now;
                    said.Next = now + Fresh;
                }
                catch (NotReady answer)
                {
                    said.Answer = new LincAnswer<T>(answer.State);
                    said.Fetched = now;
                    said.Next = now + (answer.State == LincState.Empty ? AfterFailing : Fresh);
                }
                catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or IOException
                    or KeyNotFoundException or InvalidOperationException or FormatException)
                {
                    log.LogWarning("Ask Linc couldn’t be read: {Reason}", error.Message);
                    said.Next = now + AfterFailing;
                    // A failed refresh cannot establish that an account is empty or unavailable for a particular reason.
                    said.Answer = said.Answer is { State: LincState.Ready } last
                        ? last with { CachedAt = said.Fetched }
                        : null;
                }
            }
            if (said.Answer is null || now - said.Fetched > TooOld) throw new LibraryException("Ask Linc can’t be reached right now.", "unavailable");
            return said.Answer;
        }
        finally { said.Turn.Release(); }
    }

    private async Task<JsonDocument> GetAsync(string key, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(options.Address, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsByteArrayAsync();
        if (response.IsSuccessStatusCode) return JsonDocument.Parse(body);
        // Only Ask Linc's own word for it: something in between can refuse a request too, and says nothing about the key.
        if (Error(body) is { } code)
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized: throw new NotReady(LincState.Refused);
                case HttpStatusCode.Forbidden: throw new NotReady(LincState.Unverified);
                case HttpStatusCode.NotFound when code == "NO_DATA": throw new NotReady(LincState.Empty);
            }
        throw new HttpRequestException($"It answered {(int)response.StatusCode}.");
    }

    /// <summary>The code with an error of Ask Linc's own, empty where it has none, or null for anything else.</summary>
    private static string? Error(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return Text(document.RootElement, "error") is null ? null : Text(document.RootElement, "code") ?? "";
        }
        catch (JsonException) { return null; }
    }

    private async Task<LincSummary> SummaryAsync(string key)
    {
        var from = options.Clock.GetUtcNow().UtcDateTime.AddDays(-Days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var now = await GetAsync(key, "/api/v1/summary");
        var root = now.RootElement;
        var accounts = List(root, "accounts").Select(account => new LincAccount(
            Text(account, "id") ?? "", Text(account, "name"), Text(account, "institution"), Text(account, "group") ?? "other", Number(account, "balance"),
            Text(account, "currency"), account.TryGetProperty("isStale", out var stale) && stale.ValueKind == JsonValueKind.True ? Time(account, "asOf") : null)).ToList();
        var netWorth = Number(root, "netWorth");
        var (old, missing) = Age(root);
        if (netWorth is null && accounts.Count == 0 && !missing && old is null) throw new NotReady(LincState.Empty);

        var currency = Text(root, "currency") ?? "USD";
        var leavesOut = LeavesOut(root);
        var homeValue = Number(root, "homeValue");
        var points = new List<LincPoint>();
        // What it was before is worth having without, so a history that can't be read doesn't take the rest with it.
        if (netWorth is { } worth)
        {
            try
            {
                using var history = await GetAsync(key, $"/api/v1/history?from={from}");
                points = Comparable(history.RootElement, currency, leavesOut, homeValue is not null);
            }
            catch (NotReady answer) when (answer.State == LincState.Empty)
            {
                // No history yet says nothing about the current balances.
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or IOException or KeyNotFoundException or InvalidOperationException)
            {
                log.LogWarning("Ask Linc’s history couldn’t be read: {Reason}", error.Message);
            }
            // The line ends at the number beside it.
            if (points.Count > 0 && !missing)
            {
                var day = (Time(root, "computedAt") ?? options.Clock.GetUtcNow()).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (string.CompareOrdinal(day, points[^1].Day) > 0) points.Add(new LincPoint(day, worth));
                else points[^1] = points[^1] with { NetWorth = worth };
            }
        }
        // A total with something missing isn't a loss.
        LincChange? change = null;
        if (!missing && points.Count > 1 && netWorth is { } latest)
            change = new LincChange(latest - points[0].NetWorth, DayOf(points[^1].Day).DayNumber - DayOf(points[0].Day).DayNumber);
        return new LincSummary(currency, netWorth, leavesOut, Number(root, "cash"), Number(root, "investments"), Number(root, "debt"), homeValue,
            old, missing, List(root, "warnings").Any(warning => Text(warning, "code") == "reconnect-required"), change, points,
            [.. accounts.OrderByDescending(account => account.Balance).Take(MostAccounts)], accounts.Count);
    }

    private async Task<LincTransactions> TransactionsAsync(string key)
    {
        using var document = await GetAsync(key, $"/api/v1/transactions?limit={MostTransactions}");
        var (old, missing) = Age(document.RootElement);
        return new LincTransactions(old, missing, [.. List(document.RootElement, "transactions").Where(each => IsDay(Text(each, "date"))).Take(MostTransactions)
            .Select(each => new LincTransaction(Text(each, "id") ?? "", Text(each, "date")!, Text(each, "merchant") ?? Text(each, "description"),
                Number(each, "amount"), Text(each, "currency"), Text(each, "category")))]);
    }

    /// <summary>
    /// The days whose net worth counts the same things as today's does. One recorded while a bank couldn't be read, or before
    /// a kind of balance or a home was known, would look like money lost or made.
    /// </summary>
    private static List<LincPoint> Comparable(JsonElement history, string currency, IReadOnlyList<string> leavesOut, bool home)
    {
        var points = new List<LincPoint>();
        foreach (var point in List(history, "points"))
        {
            if (Text(point, "status") is "partial" or "unavailable" || Text(point, "date") is not { } day || !IsDay(day)
                || Number(point, "netWorth") is not { } worth || Text(point, "currency") != currency
                || !LeavesOut(point).Order().SequenceEqual(leavesOut.Order()) || Number(point, "homeValue") is not null != home) continue;
            points.Add(new LincPoint(day, worth));
        }
        return [.. points.DistinctBy(point => point.Day).OrderBy(point => point.Day, StringComparer.Ordinal).TakeLast(Days + 2)];
    }

    /// <summary>The day the oldest of it's from, when that's worth saying, and whether anything may be missing.</summary>
    private static (DateTimeOffset? Old, bool Missing) Age(JsonElement said) => Text(said, "status") switch
    {
        "partial" or "unavailable" => (Time(said, "oldestSourceAsOf"), true),
        "stale" => (Time(said, "oldestSourceAsOf"), false),
        _ => (null, false)
    };

    private static List<string> LeavesOut(JsonElement said) =>
        !said.TryGetProperty("netWorthLeavesOut", out var kinds) || kinds.ValueKind != JsonValueKind.Array ? []
            : [.. kinds.EnumerateArray().Where(kind => kind.ValueKind == JsonValueKind.String).Select(kind => kind.GetString()!).Where(kind => kind is "cash" or "investments" or "debt")];

    private static IEnumerable<JsonElement> List(JsonElement said, string name) =>
        said.ValueKind == JsonValueKind.Object && said.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(each => each.ValueKind == JsonValueKind.Object) : [];

    private static string? Text(JsonElement said, string name) =>
        said.ValueKind == JsonValueKind.Object && said.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() is { Length: > 0 } text
            ? text.Length > MostText ? text[..MostText] : text : null;

    private static double? Number(JsonElement said, string name) =>
        said.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

    private static DateTimeOffset? Time(JsonElement said, string name) =>
        DateTimeOffset.TryParse(Text(said, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    private static bool IsDay(string? day) => DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static DateOnly DayOf(string day) => DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public void Dispose() => _client.Dispose();
}
