using Homebase.Core.Accounts;
using Homebase.Core.Sync;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Mail;

/// <summary>How far one account's copy has got, as its owner sees it.</summary>
public sealed record MailProgress(
    MailCopyState State,
    long Messages,
    long Downloaded,
    long Bytes,
    long Deleted,
    string? Problem,
    DateTimeOffset? PausedUntil,
    DateTimeOffset? CheckedAt);

/// <summary>
/// The host's mail engine: a copy running for every connected account of everybody whose Uncloud account is turned on,
/// each into its owner's own folder. Accounts are copied side by side, so two people's Gmail each get their own daily
/// allowance and their own turn.
/// </summary>
/// <param name="allotment">How much of the drive Uncloud may fill, which mail keeps within as uploads and imports do.</param>
public sealed class MailEngine(MailAccountStore accounts, HostService host, MailOptions options, ILoggerFactory loggers,
    StorageAllotment? allotment = null)
    : IAsyncDisposable
{
    private readonly Dictionary<string, MailCopy> _copies = new(StringComparer.Ordinal);
    /// <summary>For each person, what finishes the next time anything in their copy changes.</summary>
    private readonly Dictionary<string, TaskCompletionSource> _changes = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly MailPictures _pictures = new(options);
    private Task _rebuilding = Task.CompletedTask;
    private bool _disposed;

    /// <summary>
    /// Starts every account that should be running and isn't, and puts the copies of accounts no longer connected back
    /// in their owners' indexes where they're missing, as after the host is put back from a backup.
    /// </summary>
    public void StartAll()
    {
        // Before any copy is written: a folder already syncing would otherwise pick up .mail, including
        // the live index, and a deletion of it on a computer would delete the copy here.
        KeepMailOutOfSync();
        foreach (var account in accounts.Active()) Start(account);
        lock (_lock)
            if (!_disposed && _rebuilding.IsCompleted) _rebuilding = Task.Run(() => RebuildKeptAsync(_stop.Token));
    }

    /// <summary>
    /// Adds <c>.mail</c> to the ignore file of every account folder that is already synced. A folder
    /// synced from now on is guarded when it is added; this covers one that started syncing before mail did.
    /// </summary>
    private void KeepMailOutOfSync()
    {
        if (host.RootPath is not { } root) return;
        var users = Path.Combine(root, UserPaths.UsersDirectory);
        if (!Directory.Exists(users)) return;
        foreach (var userRoot in Directory.EnumerateDirectories(users))
        {
            if (!File.Exists(Path.Combine(userRoot, SyncService.IgnoreFile))) continue;
            try { SyncService.GuardMetadata(userRoot); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException)
            {
                loggers.CreateLogger<MailEngine>().LogWarning(error, "Couldn't keep mail out of a synced folder");
            }
        }
    }

    private async Task RebuildKeptAsync(CancellationToken stop)
    {
        if (host.RootPath is not { } root) return;
        var users = Path.Combine(root, UserPaths.UsersDirectory);
        if (!Directory.Exists(users)) return;
        try
        {
            foreach (var userRoot in Directory.EnumerateDirectories(users))
            {
                var mail = Path.Combine(userRoot, MailStore.DirectoryName);
                if (!MailAccount.IsId(Path.GetFileName(userRoot)) || !Directory.Exists(mail)) continue;
                var connected = accounts.For(Path.GetFileName(userRoot)).Select(account => account.Id).ToHashSet();
                var store = new MailStore(userRoot);
                foreach (var kept in Directory.EnumerateDirectories(mail).Select(Path.GetFileName).OfType<string>())
                    if (MailAccount.IsId(kept) && !connected.Contains(kept)) await store.RebuildAsync(kept, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException
                                          or Microsoft.Data.Sqlite.SqliteException)
        {
            loggers.CreateLogger<MailEngine>().LogWarning(error, "Couldn't put kept mail back in its index");
        }
    }

    public void Start(MailAccount account)
    {
        lock (_lock)
        {
            if (_disposed || _copies.ContainsKey(account.Id)) return;
            var copy = new MailCopy(account, accounts, () => StoreFor(account.UserId), options,
                loggers.CreateLogger<MailCopy>(), options.Space ?? (allotment is null ? Storage.For : allotment.Space),
                () => Changed(account.UserId));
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
        (long Messages, long Downloaded, long Bytes, long Deleted) counts = (0, 0, 0, 0);
        if (host.IsConfigured)
        {
            using var index = StoreFor(account.UserId).OpenIndex();
            counts = index.Counts(account.Id);
        }
        return new MailProgress(status?.State ?? MailCopyState.Stopped, counts.Messages, counts.Downloaded, counts.Bytes,
            counts.Deleted, status?.Problem, status?.PausedUntil, status?.CheckedAt);
    }

    /// <summary>
    /// Finishes the next time anything in this person's copy changes. Asked for before looking at what has changed
    /// already, so a change in between isn't missed.
    /// </summary>
    public Task NextChange(string userId)
    {
        lock (_lock)
        {
            if (!_changes.TryGetValue(userId, out var next))
                _changes[userId] = next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return next.Task;
        }
    }

    /// <summary>Tells whoever is waiting on this person's copy that it has changed.</summary>
    public void Changed(string userId)
    {
        TaskCompletionSource? next;
        lock (_lock) _changes.Remove(userId, out next);
        next?.TrySetResult();
    }

    /// <summary>Reading this person's copy: their mailboxes, conversations, search and changes.</summary>
    public MailReader ReaderFor(string userId) => new(StoreFor(userId), _pictures);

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
            if (_disposed) return;
            _disposed = true;
            stopping = [.. _copies.Values];
            _copies.Clear();
        }
        await _stop.CancelAsync();
        foreach (var copy in stopping) await copy.DisposeAsync();
        await _rebuilding;
        _stop.Dispose();
        _pictures.Dispose();
    }
}
