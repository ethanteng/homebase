using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Mail;

/// <summary>How far one account's copy has got, as its owner sees it.</summary>
public sealed record MailProgress(
    MailCopyState State,
    long Messages,
    long Downloaded,
    long Bytes,
    string? Problem,
    DateTimeOffset? PausedUntil,
    DateTimeOffset? CheckedAt);

/// <summary>
/// The host's mail engine: a copy running for every connected account of everybody whose Uncloud account is turned on,
/// each into its owner's own folder. Accounts are copied side by side, so two people's Gmail each get their own daily
/// allowance and their own turn.
/// </summary>
public sealed class MailEngine(MailAccountStore accounts, HostService host, MailOptions options, ILoggerFactory loggers)
    : IAsyncDisposable
{
    private readonly Dictionary<string, MailCopy> _copies = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private bool _disposed;

    /// <summary>Starts every account that should be running and isn't.</summary>
    public void StartAll()
    {
        foreach (var account in accounts.Active()) Start(account);
    }

    public void Start(MailAccount account)
    {
        lock (_lock)
        {
            if (_disposed || _copies.ContainsKey(account.Id)) return;
            var copy = new MailCopy(account, accounts, () => StoreFor(account.UserId), options,
                loggers.CreateLogger<MailCopy>());
            _copies[account.Id] = copy;
            copy.Start();
        }
    }

    /// <summary>Starts this person's accounts, after they're turned on again.</summary>
    public void StartFor(string userId)
    {
        foreach (var account in accounts.Active().Where(account => account.UserId == userId)) Start(account);
    }

    /// <summary>Stops one account's copy, and waits for it to have stopped.</summary>
    public async Task StopAsync(string accountId)
    {
        MailCopy? copy;
        lock (_lock) _copies.Remove(accountId, out copy);
        if (copy is not null) await copy.DisposeAsync();
    }

    /// <summary>Stops everything of this person's, after they're turned off or deleted. What's copied stays.</summary>
    public async Task StopForAsync(string userId)
    {
        var theirs = accounts.For(userId).Select(account => account.Id).ToHashSet();
        List<MailCopy> stopping;
        lock (_lock)
        {
            stopping = _copies.Where(entry => theirs.Contains(entry.Key)).Select(entry => entry.Value).ToList();
            foreach (var id in theirs) _copies.Remove(id);
        }
        foreach (var copy in stopping) await copy.DisposeAsync();
    }

    /// <summary>Starts every copy again, after the host's folder moves: each person's copy is wherever their folder is now.</summary>
    public async Task RestartAllAsync()
    {
        List<MailCopy> stopping;
        lock (_lock)
        {
            stopping = [.. _copies.Values];
            _copies.Clear();
        }
        foreach (var copy in stopping) await copy.DisposeAsync();
        StartAll();
    }

    /// <summary>Asks an account's copy to look now.</summary>
    public void Poke(string accountId)
    {
        lock (_lock)
            if (_copies.TryGetValue(accountId, out var copy)) copy.Poke();
    }

    public MailCopyStatus? Status(string accountId)
    {
        lock (_lock) return _copies.TryGetValue(accountId, out var copy) ? copy.Status : null;
    }

    public MailProgress Progress(MailAccount account)
    {
        var status = Status(account.Id);
        (long Messages, long Downloaded, long Bytes) counts = (0, 0, 0);
        if (host.IsConfigured)
        {
            using var index = StoreFor(account.UserId).OpenIndex();
            counts = index.Counts(account.Id);
        }
        return new MailProgress(status?.State ?? MailCopyState.Stopped, counts.Messages, counts.Downloaded, counts.Bytes,
            status?.Problem, status?.PausedUntil, status?.CheckedAt);
    }

    /// <summary>
    /// This person's copy of their mail, in their own folder. The folder comes from the account's owner, never from a
    /// request, as every other way into somebody's files does.
    /// </summary>
    public MailStore StoreFor(string userId) => new(UserPaths.RootFor(host.RequireRoot(), userId));

    public async ValueTask DisposeAsync()
    {
        List<MailCopy> stopping;
        lock (_lock)
        {
            _disposed = true;
            stopping = [.. _copies.Values];
            _copies.Clear();
        }
        foreach (var copy in stopping) await copy.DisposeAsync();
    }
}
