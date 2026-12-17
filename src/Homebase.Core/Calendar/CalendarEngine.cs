using Homebase.Core.Accounts;
using Homebase.Core.Mail;
using Homebase.Core.Sync;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Calendar;

/// <summary>How far one account's copy has got, as its owner sees it.</summary>
public sealed record CalendarProgress(CalendarCopyState State, long Events, string? Problem, DateTimeOffset? CheckedAt);

/// <summary>
/// The host's calendar engine: a copy running for every connected account of everybody whose Uncloud account is turned
/// on and who has a calendar here, each into its owner's own folder.
/// </summary>
public sealed class CalendarEngine(CalendarAccountStore accounts, CalendarConnector connector, GoogleSignIn google, HostService host,
    CalendarOptions options, ILoggerFactory loggers, StorageAllotment? allotment = null) : IAsyncDisposable
{
    private readonly CalendarHttp _http = new(options);
    private readonly Dictionary<string, CalendarCopy> _copies = new(StringComparer.Ordinal);
    /// <summary>Copies told to stop that haven't yet, so whoever needs them gone waits for one somebody else is stopping.</summary>
    private readonly HashSet<CalendarCopy> _ending = [];
    /// <summary>People being deleted, whose copies mustn't start again before they've gone.</summary>
    private readonly HashSet<string> _leaving = new(StringComparer.Ordinal);
    /// <summary>For each person, what finishes the next time anything in their copy changes.</summary>
    private readonly Dictionary<string, TaskCompletionSource> _changes = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private Task _tidying = Task.CompletedTask;
    private Task _takingBack = Task.CompletedTask;
    private readonly CancellationTokenSource _stopping = new();
    private volatile bool _disposed;
    private Task? _disposing;

    private ILogger Logger => loggers.CreateLogger<CalendarEngine>();

    /// <summary>Starts every account that should be running and isn't.</summary>
    public void StartAll()
    {
        // Before any copy is written: a folder already syncing would otherwise pick up .calendar, a live database, and a
        // deletion of it on a computer would delete the copy here.
        if (host.RootPath is { } root) SyncService.GuardAccounts(root, Logger);
        // Beside the rest: opening everybody's copy can take a while, when it's one to read again.
        lock (_lock)
        {
            if (_disposed) return;
            foreach (var account in accounts.Active()) Start(account);
            if (_tidying.IsCompleted) _tidying = Task.Run(ForgetDisconnected);
            if (_takingBack.IsCompleted) _takingBack = Task.Run(TakeBackLeftAsync);
        }
    }

    /// <summary>Goes on telling Google about the sign-ins it couldn't be told of at the time, for as long as the host runs.</summary>
    private async Task TakeBackLeftAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                if (await connector.TakeBackLeftAsync(_stopping.Token) is > 0 and var late)
                    Logger.LogWarning("Google couldn't be told that Uncloud is done with {Count} of its accounts, and won't be asked again. " +
                        "Whoever each belongs to can take Uncloud's access away in their Google account.", late);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) when (error is SqliteException or LibraryException or IOException or UnauthorizedAccessException)
            {
                Logger.LogWarning(error, "Couldn't look for Google accounts to let go of");
            }
            try { await Task.Delay(options.RevokeEvery, _stopping.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Throws away what's left of accounts no longer connected, for a host that stopped between forgetting one and its
    /// copy. Only for people who are still here: somebody deleted leaves their folder as it was.
    /// </summary>
    private void ForgetDisconnected()
    {
        if (!host.IsConfigured) return;
        IReadOnlyList<string> people;
        try { people = accounts.People(); }
        catch (SqliteException error)
        {
            Logger.LogWarning(error, "Couldn't look for calendars to tidy up");
            return;
        }
        foreach (var person in people)
        {
            if (_disposed) return;
            try
            {
                var root = Path.Combine(host.RequireRoot(), UserPaths.UsersDirectory, person);
                if (!Directory.Exists(root) || !new CalendarStore(root).Exists) continue;
                using var index = StoreFor(person).Open();
                // What's here first, then who's connected: one connected in between is known before anything of it is here.
                var here = index.Accounts();
                var connected = accounts.For(person).Select(account => account.Id).Append(CalendarAccount.OwnId).ToHashSet(StringComparer.Ordinal);
                foreach (var account in here.Where(account => !connected.Contains(account))) index.Forget(account, options.Clock.GetUtcNow());
                // A previous shutdown or failed compaction can leave space to reclaim even after all rows were removed.
                index.GiveBack();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException or SqliteException)
            {
                Logger.LogWarning(error, "Couldn't tidy up somebody's calendars");
            }
        }
    }

    // Called under _lock, from the same active-account read that selected this account.
    private void Start(CalendarAccount account)
    {
        // Not one waiting to be connected again: its provider has said no, and asking again can do harm.
        if (account.NeedsSignIn || _leaving.Contains(account.UserId) || _copies.ContainsKey(account.Id)) return;
        var copy = new CalendarCopy(account, accounts, () => StoreFor(account.UserId), options, _http, google,
            allotment is null ? Storage.For : allotment.Space, loggers.CreateLogger<CalendarCopy>(), () => Changed(account.UserId));
        _copies[account.Id] = copy;
        copy.Start();
    }

    /// <summary>Starts this person's accounts, after they or their calendar are turned on again.</summary>
    public void StartFor(string userId)
    {
        lock (_lock)
        {
            if (_disposed || _leaving.Contains(userId)) return;
            foreach (var account in accounts.Active().Where(account => account.UserId == userId)) Start(account);
        }
    }

    /// <summary>Stops everything of this person's, after they're turned off or deleted. What's copied stays.</summary>
    public async Task StopForAsync(string userId)
    {
        google.Forget(userId);
        await StopAsync(account => account.UserId == userId);
    }

    /// <summary>
    /// Stops somebody's calendars before deleting them. Returns any work to tell Google after local cleanup.
    /// </summary>
    public async Task<Func<Task>?> LeaveAsync(string userId, Action deleteAccount)
    {
        lock (_lock)
            if (!_leaving.Add(userId)) throw new LibraryException("This account is already being deleted.", "busy");
        var gone = false;
        try
        {
            await StopForAsync(userId);
            var tellGoogle = connector.Leave(userId, deleteAccount);
            gone = true;
            return tellGoogle;
        }
        finally
        {
            lock (_lock) _leaving.Remove(userId);
            // Staying after all, their calendars go on being copied, with any connected meanwhile.
            if (!gone) StartFor(userId);
        }
    }

    /// <summary>Starts every copy again, after the host's folder moves: each person's copy is wherever their folder is now.</summary>
    public async Task RestartAllAsync()
    {
        await StopAsync(_ => true);
        StartAll();
    }

    /// <summary>Stops these accounts' copies, or everybody's, and waits for them to have stopped.</summary>
    private async Task StopAsync(Func<CalendarAccount, bool> matches)
    {
        List<CalendarCopy> stopping;
        lock (_lock)
        {
            foreach (var copy in _copies.Values.Where(copy => matches(copy.Account)).ToList())
            {
                // Out of the way at once: turned on again before this one has stopped, an account has another started.
                _copies.Remove(copy.Account.Id);
                _ending.Add(copy);
            }
            // Those somebody else is stopping among them.
            stopping = [.. _ending.Where(copy => matches(copy.Account))];
        }
        foreach (var copy in stopping)
        {
            await copy.DisposeAsync();
            lock (_lock) _ending.Remove(copy);
        }
    }

    /// <summary>Connects an account, or connects one again, and starts its copy.</summary>
    public async Task<CalendarAccount> ConnectAsync(string userId, CalendarConnection request, CancellationToken cancellationToken) =>
        await ConnectedAsync(await connector.ConnectAsync(userId, request, cancellationToken));

    /// <summary>Finishes signing in through Google, and starts the account's copy.</summary>
    public async Task<GoogleConnection> FinishGoogleAsync(string userId, string? address, string? state, CancellationToken cancellationToken)
    {
        var connection = await connector.FinishGoogleAsync(userId, address, state, cancellationToken);
        await ConnectedAsync(connection.Account);
        return connection;
    }

    private async Task<CalendarAccount> ConnectedAsync(CalendarAccount account)
    {
        // One connected again was running on what it had before, or had stopped for want of better.
        await StopAsync(copy => copy.Id == account.Id);
        // As their accounts start when their calendar is turned on for them: one turned off meanwhile doesn't start.
        StartFor(account.UserId);
        return account;
    }

    /// <summary>
    /// Disconnects an account: forgets it and what unlocks it, stops its copy, and deletes that. Forgotten first, so
    /// nothing can start it again meanwhile; a host stopped before the copy goes deletes it when it next starts. Its events
    /// stay, in the person's own calendar, when they're added to it.
    /// </summary>
    public async Task DisconnectAsync(CalendarAccount account)
    {
        await connector.ForgetAsync(account);
        await StopAsync(copy => copy.Id == account.Id);
        if (!host.IsConfigured) return;
        using (var index = StoreFor(account.UserId).Open())
        {
            index.Forget(account.Id, options.Clock.GetUtcNow());
            try { index.GiveBack(); }
            catch (SqliteException error) { Logger.LogWarning(error, "Couldn't give back the room a disconnected calendar took"); }
        }
        Changed(account.UserId);
    }

    internal const string BackupsFirst =
        "Uncloud’s backups need to be on first, so there’s always a second copy of what’s deleted. An admin can turn them on in Settings, under Backup.";

    /// <summary>Whether the host's backups are on, which deleting past events that are kept in Uncloud needs.</summary>
    public bool BackupsOn => options.BackupsNow().On;

    public CalendarKeepingView Keeping(CalendarAccount account)
    {
        if (!host.IsConfigured) return new CalendarKeepingView(CalendarKeeping.Usual, 0, 0, false);
        using var index = StoreFor(account.UserId).Open();
        return index.KeepingOf(account.Id);
    }

    /// <summary>How many of an account's events are past, and may be deleted from its provider, by a setting somebody is thinking of.</summary>
    public int CountPast(CalendarAccount account, MailRemoval deleting)
    {
        if (!deleting.On) return 0;
        using var index = StoreFor(account.UserId).Open();
        return index.Deletable(account.Id, deleting.Cutoff(options.Clock.GetUtcNow()), null).Count();
    }

    /// <summary>
    /// Changes what becomes of an account's events (docs/calendar.md, Keeping events). What's null stays as it is.
    /// </summary>
    /// <param name="lose">Whether the person has said that events deleted from the provider are to be lost, as they are when they aren't added to Uncloud.</param>
    public void Keep(CalendarAccount account, bool? adding, MailRemoval? deleting, bool lose)
    {
        using var index = StoreFor(account.UserId).Open();
        var backups = BackupsOn;
        index.Together(() =>
        {
            var now = index.KeepingOf(account.Id);
            var (before, next) = (now.Keeping, new CalendarKeeping(adding ?? now.Keeping.Adding, deleting ?? now.Keeping.Deleting));
            var same = next.Deleting.Same(before.Deleting);
            if (same && next.Adding == before.Adding) return;
            if (next.Deleting.On)
            {
                if (!now.CanDelete) throw new LibraryException("These calendars can’t be changed from Uncloud, so nothing can be deleted from them.", "invalid");
                if (!next.Adding && !lose)
                    throw new LibraryException("Past events would be deleted for good: they’re not being added to Uncloud. Say that they’re to be lost, or add them.", "conflict");
                // Adding them, while they're being deleted, only ever keeps more.
                if (next.Adding && !same && !backups) throw new LibraryException(BackupsFirst, "conflict");
            }
            // Nothing goes until a backup since the person last said what's to.
            index.SetKeeping(account.Id, next with { Deleting = next.Deleting with { Since = next.Deleting.On ? options.Clock.GetUtcNow() : null } });
        });
        Poke(account.Id);
        Changed(account.UserId);
    }

    /// <summary>Asks an account's copy to look now.</summary>
    internal void Poke(string accountId)
    {
        lock (_lock)
            if (_copies.TryGetValue(accountId, out var copy)) copy.Poke();
    }

    /// <summary>
    /// Has these accounts looked at once more, all at the same time, and waits for that no longer than this: for a
    /// booking, which has to know what was added a moment ago. Returns the accounts whose look completed, the person's
    /// own calendar among them: there's nowhere else to look for what's in that.
    /// </summary>
    internal async Task<HashSet<string>> LookAsync(IReadOnlySet<string> accountIds, TimeSpan limit)
    {
        List<KeyValuePair<string, CalendarCopy>> copies;
        lock (_lock) copies = [.. _copies.Where(entry => accountIds.Contains(entry.Key))];
        var results = await Task.WhenAll(copies.Select(async entry => (entry.Key, Passed: await entry.Value.LookAsync(limit))));
        return results.Where(result => result.Passed).Select(result => result.Key).Concat(accountIds.Where(id => id == CalendarAccount.OwnId))
            .ToHashSet(StringComparer.Ordinal);
    }

    public CalendarCopyStatus? Status(string accountId)
    {
        lock (_lock) return _copies.TryGetValue(accountId, out var copy) ? copy.Status : null;
    }

    public CalendarProgress Progress(CalendarAccount account)
    {
        var status = Status(account.Id);
        long events = 0;
        if (host.IsConfigured)
        {
            using var index = StoreFor(account.UserId).Open();
            events = index.Count(account.Id);
        }
        if (status is null && account.NeedsSignIn)
            return new CalendarProgress(CalendarCopyState.SignIn, events,
                $"{account.Provider.Name} no longer accepts what Uncloud has for this account. Connect it again.", null);
        return new CalendarProgress(status?.State ?? CalendarCopyState.Stopped, events, status?.Problem, status?.CheckedAt);
    }

    /// <summary>Has every account of this person's looked at now, but for any that only just was: their schedule is open.</summary>
    public void Freshen(string userId)
    {
        var theirs = accounts.For(userId).Select(account => account.Id).ToHashSet(StringComparer.Ordinal);
        lock (_lock)
            foreach (var (id, copy) in _copies)
                if (theirs.Contains(id)) copy.Freshen();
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

    /// <summary>Told whose copy has changed, each time one does, for what has to follow it.</summary>
    internal event Action<string>? PersonChanged;

    /// <summary>Tells whoever is waiting on this person's copy that it has changed.</summary>
    public void Changed(string userId)
    {
        TaskCompletionSource? next;
        lock (_lock) _changes.Remove(userId, out next);
        next?.TrySetResult();
        PersonChanged?.Invoke(userId);
    }

    /// <summary>Changes what this person has chosen for one of their calendars.</summary>
    public CalendarView Choose(string userId, long calendar, bool? shown, bool? busy, string? color)
    {
        if (color is not null && !CalendarColors.IsColor(color))
            throw new LibraryException($"Choose one of these colors: {string.Join(", ", CalendarColors.All)}.", "invalid");
        using var index = StoreFor(userId).Open();
        if (!index.Choose(calendar, shown, busy, color)) throw new LibraryException("There’s no such calendar.", "not_found");
        Changed(userId);
        return CalendarReader.View(index.Calendar(calendar)!);
    }

    /// <summary>Reading this person's copy: their calendars, their schedule and what changed.</summary>
    public CalendarReader ReaderFor(string userId) => new(StoreFor(userId), options);

    /// <summary>
    /// This person's copy of their calendars, in their own folder. The folder comes from the account's owner, never from
    /// a request, as every other way into somebody's files does.
    /// </summary>
    public CalendarStore StoreFor(string userId) => new(UserPaths.RootFor(host.RequireRoot(), userId));

    /// <summary>
    /// Stops everything, and waits for it to have stopped, however many ask: a host on its way down can ask more than
    /// once, and gets rid of what this uses as soon as any of them is answered.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            _disposed = true;
            return new ValueTask(_disposing ??= Task.Run(StopEverythingAsync));
        }
    }

    private async Task StopEverythingAsync()
    {
        await _stopping.CancelAsync();
        await StopAsync(_ => true);
        await _tidying;
        await _takingBack;
        _stopping.Dispose();
        _http.Dispose();
    }
}
