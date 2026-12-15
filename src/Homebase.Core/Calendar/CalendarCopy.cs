using Microsoft.Extensions.Logging;

namespace Homebase.Core.Calendar;

/// <summary>Where one account's copy has got to.</summary>
public enum CalendarCopyState
{
    Starting,
    /// <summary>Being looked at for the first time.</summary>
    Copying,
    /// <summary>Caught up, and waiting for its next look.</summary>
    Current,
    /// <summary>Something went wrong, said in <see cref="CalendarCopyStatus.Problem"/>; it will try again.</summary>
    Failed,
    /// <summary>Its provider no longer takes what Uncloud has: it has to be connected again.</summary>
    SignIn,
    Stopped,
}

/// <summary>What one account's copy is doing, for the person whose it is to see.</summary>
public sealed class CalendarCopyStatus
{
    private volatile string? _problem;
    private int _passes;
    private int _failures;

    public CalendarCopyState State { get; internal set; } = CalendarCopyState.Starting;
    public string? Problem { get => _problem; internal set => _problem = value; }
    public DateTimeOffset? CheckedAt { get; internal set; }
    /// <summary>How many times the account has been looked through.</summary>
    public int Passes => Volatile.Read(ref _passes);
    /// <summary>How many times a look went wrong.</summary>
    public int Failures => Volatile.Read(ref _failures);

    internal void Passed(DateTimeOffset at)
    {
        (CheckedAt, Problem, State) = (at, null, CalendarCopyState.Current);
        Interlocked.Increment(ref _passes);
    }

    internal void Failed(string problem, CalendarCopyState state = CalendarCopyState.Failed)
    {
        (Problem, State) = (problem, state);
        Interlocked.Increment(ref _failures);
    }
}

/// <summary>
/// Copies one calendar account and keeps the copy current (docs/calendar.md, Keeping a copy). Each look finds the
/// account's calendars, then what changed in each: from Google and CalDAV servers that say, only that; from the rest,
/// what's different. Everything comes in before anything is written, a calendar at a time, so a look that stops partway
/// leaves each calendar as it was or as it is. It never writes to a provider: <see cref="CalendarWriter"/> does that.
/// </summary>
internal sealed class CalendarCopy : IAsyncDisposable
{
    private readonly CalendarAccount _account;
    private readonly CalendarAccountStore _accounts;
    private readonly Func<CalendarStore> _store;
    private readonly CalendarOptions _options;
    private readonly CalendarHttp _http;
    private readonly GoogleSignIn _google;
    private readonly Func<string, StorageReport?> _space;
    private readonly ILogger _logger;
    /// <summary>Told after anything changes in the copy, so somebody waiting hears at once.</summary>
    private readonly Action _changed;
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource _poked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _asking = new();
    /// <summary>Who's waiting for a look that hasn't begun yet.</summary>
    private List<TaskCompletionSource<bool>> _asked = [];
    /// <summary>Finishes when somebody asks for a look, for one waiting to be tried again after going wrong.</summary>
    private TaskCompletionSource _wanted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Whether something has only just gone wrong, or the provider asked to be left a while.</summary>
    private volatile bool _resting;
    private Task? _running;
    private Task? _stopping;
    /// <summary>Google's token for now, and when to ask for another.</summary>
    private (GoogleTokens Tokens, DateTimeOffset Until)? _access;

    public CalendarCopy(CalendarAccount account, CalendarAccountStore accounts, Func<CalendarStore> store, CalendarOptions options,
        CalendarHttp http, GoogleSignIn google, Func<string, StorageReport?> space, ILogger logger, Action changed)
    {
        (_account, _accounts, _store, _options, _http) = (account, accounts, store, options, http);
        (_google, _space, _logger, _changed) = (google, space, logger, changed);
    }

    public CalendarCopyStatus Status { get; } = new();
    internal CalendarAccount Account => _account;

    private DateTimeOffset Now => _options.Clock.GetUtcNow();

    public void Start() => _running ??= Task.Run(() => RunAsync(_stop.Token));

    /// <summary>Asks for a look now rather than at its next turn. One going wrong keeps to its wait.</summary>
    public void Poke() => _poked.TrySetResult();

    /// <summary>Asks for a look now, unless it's only just had one: for the schedule being opened, which can be often.</summary>
    public void Freshen()
    {
        var fresh = _account.Kind == CalendarKind.Feed ? _options.FeedFreshFor : _options.FreshFor;
        if (Status.State == CalendarCopyState.Current && Status.CheckedAt is { } at && Now - at >= fresh) Poke();
    }

    /// <summary>
    /// Has the account looked at from now, rather than by a look that's begun already, and says whether it went right
    /// within this long. One that's going wrong is tried again sooner than it would be, with somebody waiting to know,
    /// but not at once, nor before its provider said to.
    /// </summary>
    public async Task<bool> LookAsync(TimeSpan limit)
    {
        if (_resting || Status.State is CalendarCopyState.SignIn or CalendarCopyState.Stopped) return false;
        var asked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_asking)
        {
            _asked.Add(asked);
            _wanted.TrySetResult();
        }
        Poke();
        try { return await asked.Task.WaitAsync(limit); }
        catch (TimeoutException) { return false; }
    }

    /// <summary>Takes whoever is waiting for the look about to begin, or to hear there won't be one.</summary>
    private List<TaskCompletionSource<bool>> Asked()
    {
        lock (_asking)
        {
            var asked = _asked;
            _asked = [];
            if (_wanted.Task.IsCompleted) _wanted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return asked;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_asking) return new ValueTask(_stopping ??= StopAsync());
    }

    private async Task StopAsync()
    {
        if (!_stop.IsCancellationRequested) await _stop.CancelAsync();
        if (_running is not null)
        {
            try { await _running; }
            catch (OperationCanceledException) { /* Stopped, as asked. */ }
        }
        Status.State = CalendarCopyState.Stopped;
        foreach (var asked in Asked()) asked.TrySetResult(false);
        _stop.Dispose();
    }

    private async Task RunAsync(CancellationToken stop)
    {
        var retry = _options.RetryAfter;
        var refusals = 0;
        while (!stop.IsCancellationRequested)
        {
            TimeSpan wait;
            var asked = Asked();
            var looked = false;
            var soon = true;
            try
            {
                // What unlocks it now, read each time: nothing that does is kept longer than it's used.
                var secret = _accounts.Secret(_account) ?? throw new LibraryException(
                    "Uncloud can no longer read what it saved for this account. Disconnect it and connect it again.", "host_key");
                try
                {
                    using var look = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    look.CancelAfter(_options.LookLimit);
                    if (Status.Passes == 0) Status.State = CalendarCopyState.Copying;
                    await LookAsync(secret, forBooking: asked.Count > 0, look.Token);
                }
                catch (CalendarRefusedException refused)
                {
                    if (!refused.Final && ++refusals < _options.Refusals) throw;
                    // No use trying it again as it is, and for a password, harm: some services lock an account that's
                    // tried too often. It waits to be connected again, here and after the host restarts.
                    _accounts.Refused(_account, secret);
                    _logger.LogWarning("Calendar account {Account} has to be connected again", _account.Id);
                    Status.Failed(refused.Message, CalendarCopyState.SignIn);
                    return;
                }
                Status.Passed(Now);
                looked = true;
                foreach (var each in asked) each.TrySetResult(true);
                (retry, refusals) = (_options.RetryAfter, 0);
                await WaitAsync(_account.Kind == CalendarKind.Feed ? _options.FeedEvery : _options.AskEvery, stop);
                continue;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                if (error is not CalendarRefusedException) refusals = 0;
                Status.Failed(Words(error));
                _logger.LogWarning(error, "Couldn't copy calendar account {Account}", _account.Id);
                // As long as it asked for, when it's asked for longer, but not for ever.
                wait = error is CalendarBusyException { After: { } after } && after > retry ? Shorter(after, TimeSpan.FromHours(6)) : retry;
                retry = Shorter(retry * 2, _options.RetryAtMost);
                soon = error is not CalendarBusyException;
            }
            finally
            {
                if (!looked)
                    foreach (var each in asked) each.TrySetResult(false);
            }
            try { await RestAsync(wait, soon, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Leaves an account that went wrong this long, or only a moment when somebody is waiting to know and it may be tried that soon.</summary>
    private async Task RestAsync(TimeSpan wait, bool soon, CancellationToken stop)
    {
        var moment = soon ? Shorter(wait, _options.RetryAfter) : wait;
        _resting = true;
        try { await Task.Delay(moment, stop); }
        finally { _resting = false; }
        if (moment >= wait) return;
        Task wanted;
        lock (_asking) wanted = _wanted.Task;
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(stop);
        await Task.WhenAny(wanted, Task.Delay(wait - moment, waiting.Token));
        await waiting.CancelAsync();
        stop.ThrowIfCancellationRequested();
    }

    private static TimeSpan Shorter(TimeSpan one, TimeSpan other) => one < other ? one : other;

    private string Words(Exception error) => error switch
    {
        LibraryException or CalendarBusyException or CalendarRefusedException => error.Message,
        OperationCanceledException => $"{_account.Provider.Name} didn’t respond in time.",
        Microsoft.Data.Sqlite.SqliteException => "Uncloud couldn’t write to your calendars’ copy. Check that its drive has room.",
        IOException or UnauthorizedAccessException => "Uncloud couldn’t open your calendars’ copy. Check that its drive is connected.",
        _ => "Uncloud couldn’t read this account’s calendars. It will try again.",
    };

    /// <summary>Waits until it's time to look again, or something says to look now.</summary>
    private async Task WaitAsync(TimeSpan longest, CancellationToken stop)
    {
        var poked = _poked.Task;
        if (!poked.IsCompleted)
        {
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(stop);
            await Task.WhenAny(poked, Task.Delay(longest, waiting.Token));
            await waiting.CancelAsync();
        }
        stop.ThrowIfCancellationRequested();
        if (poked.IsCompleted) _poked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private async Task LookAsync(string secret, bool forBooking, CancellationToken stop)
    {
        var store = _store();
        if (Storage.Room(_space(Path.GetDirectoryName(store.Root)!)?.FreeBytes) is <= 0)
            throw new LibraryException("There isn’t room on your Uncloud’s drive to copy your calendars. Make some room and it will carry on.", "insufficient_storage");
        using var index = store.Open();
        switch (_account.Kind)
        {
            case CalendarKind.Google:
                await GoogleAsync(index, secret, forBooking, stop);
                break;
            case CalendarKind.CalDav:
                await CalDavAsync(index, secret, stop);
                break;
            default:
                await LinkAsync(index, secret, stop);
                break;
        }
    }

    /// <summary>
    /// Looks at each of the account's calendars in turn. One that can't be read says why and leaves the others to be;
    /// the account itself being refused, or its server being busy, stops the look.
    /// </summary>
    private async Task EachAsync(CalendarIndex index, Func<StoredCalendar, Task> look)
    {
        var calendars = index.Calendars(_account.Id);
        var failed = new List<LibraryException>();
        foreach (var calendar in calendars)
        {
            try { await look(calendar); }
            catch (LibraryException error)
            {
                _logger.LogWarning(error, "Couldn't copy calendar {Calendar} of account {Account}", calendar.Id, _account.Id);
                Tell(index, () => index.Failed(calendar.Id, error.Message));
                failed.Add(error);
            }
        }
        // All of them failing alike is the account's trouble, not each calendar's.
        if (failed.Count > 0 && failed.Count == calendars.Count) throw new LibraryException(failed[0].Message, "calendar_unreachable");
    }

    /// <summary>Keeps what a look found the account's calendars to be, telling whoever's waiting when they're any different.</summary>
    private void Found(CalendarIndex index, IReadOnlyList<FoundCalendar> calendars, IReadOnlyCollection<string>? unsure = null)
    {
        if (calendars.Count == 0)
            // Not taken as every calendar having been deleted, which would throw away what was chosen for each.
            throw new LibraryException($"{_account.Provider.Name} says there aren’t any calendars in this account.", "calendar_server");
        Tell(index, () => index.SetCalendars(_account.Id, calendars, unsure));
    }

    /// <summary>Does some writing, and tells whoever's waiting when it changed anything.</summary>
    private void Tell(CalendarIndex index, Action write)
    {
        var before = index.Cursor();
        write();
        if (index.Cursor() != before) _changed();
    }

    // Google

    private async Task GoogleAsync(CalendarIndex index, string secret, bool forBooking, CancellationToken stop)
    {
        async Task<string> Access(bool another, CancellationToken cancellationToken)
        {
            if (!another && _access is { } now && Now < now.Until) return now.Tokens.Access;
            var tokens = await _google.RefreshAsync(_account.GoogleApp, secret, cancellationToken);
            // Asked for again a little before it runs out, so none runs out on its way to Google.
            _access = (tokens, Now + tokens.Life - TimeSpan.FromMinutes(5));
            return tokens.Access;
        }
        var google = new GoogleApi(_http, Access);
        await Access(false, stop);
        index.SetAccount(_account.Id, new StoredAccount([_account.Address], []));
        Found(index, await google.CalendarsAsync(_access!.Value.Tokens.Scopes.Contains(GoogleSignIn.Write), stop));
        await EachAsync(index, calendar => GoogleCalendarAsync(index, google, calendar, forBooking, stop));
    }

    /// <summary>
    /// Brings a Google calendar's copy up to date: what changed since the last look, or all of it, the first time and
    /// whenever Google won't say what changed. Its own calendars, such as holidays, never do, so they're read whole
    /// less often.
    /// </summary>
    private async Task GoogleCalendarAsync(CalendarIndex index, GoogleApi google, StoredCalendar calendar, bool forBooking, CancellationToken stop)
    {
        if (!forBooking && calendar.Refusals >= 2 && calendar.Problem is null && Now - calendar.CheckedAt < _options.WholeEvery) return;
        var token = calendar.Token;
        var refusals = calendar.Refusals;
        string[] own = [_account.Address];
        while (true)
        {
            var events = new List<GoogleEvent>();
            string? page = null, next = null;
            var refused = false;
            do
            {
                if (await google.EventsAsync(calendar.Remote, token, page, stop) is not { } got)
                {
                    refused = true;
                    break;
                }
                events.AddRange(got.Events);
                (page, next) = (got.Next, got.Token);
            }
            while (page is not null);
            if (refused)
            {
                (token, refusals) = (null, refusals + 1);
                continue;
            }
            Tell(index, () => index.Together(() =>
            {
                var changed = false;
                foreach (var each in events)
                    changed |= each.Gone
                        ? index.Delete(calendar.Id, each.Id)
                        : index.Put(calendar, own, each.Id, each.Tag, CalendarReading.Google, each.Body, each.Series);
                if (token is null)
                {
                    // All there is: whatever else is here has gone from there.
                    var there = events.Where(each => !each.Gone).Select(each => each.Id).ToHashSet(StringComparer.Ordinal);
                    foreach (var remote in index.Tags(calendar.Id).Keys.Where(remote => !there.Contains(remote))) changed |= index.Delete(calendar.Id, remote);
                }
                // Deleted whole, a repeating event takes the times of it that were changed along.
                foreach (var each in events.Where(each => each.Gone))
                    foreach (var time in index.ChangedTimes(calendar.Id, each.Id)) changed |= index.Delete(calendar.Id, time.Remote);
                // Once a token has worked, the calendar is one Google says changes for after all. One it gives no token for
                // is as one whose token it refuses.
                index.Looked(calendar.Id, Now, next, null, refusals: token is not null ? 0 : next is null ? refusals + 1 : refusals);
                if (changed) index.Touch(calendar.Id);
            }));
            return;
        }
    }

    // CalDAV

    private async Task CalDavAsync(CalendarIndex index, string secret, CancellationToken stop)
    {
        var dav = new CalDav(_http, _account.Provider, _account.Server!, _account.Username ?? _account.Address, secret);
        var account = index.Account(_account.Id);
        DavCalendars? calendars = null;
        // Where they were last time, and looked for again when they aren't there: iCloud moves accounts now and then.
        if (account is { Homes.Count: > 0 }) calendars = await dav.CalendarsAsync(account.Homes, stop);
        if (calendars is null)
        {
            account = await dav.FindAsync(_account.Address, stop);
            calendars = await dav.CalendarsAsync(account.Homes, stop)
                ?? throw new LibraryException($"{_account.Provider.Name} didn’t say where your calendars are.", "calendar_server");
            index.SetAccount(_account.Id, account);
        }
        Found(index, calendars.Found, calendars.Unsure);
        var found = calendars.Found.ToDictionary(calendar => calendar.Remote, StringComparer.Ordinal);
        await EachAsync(index, calendar => found.TryGetValue(calendar.Remote, out var now)
            ? CalDavCalendarAsync(index, dav, calendar, now, account!.Addresses, stop)
            : throw new LibraryException($"{_account.Provider.Name} couldn’t say anything about this calendar just now. What was copied " +
                                         "is still here, and it will ask again.", "calendar_unreachable"));
    }

    /// <summary>
    /// Brings a CalDAV calendar's copy up to date: nothing when its mark is the one it had; what changed since the last
    /// look, where the server says; otherwise the events whose tags aren't the ones they had. The token and mark kept
    /// are from before the events were read, so a change made meanwhile is found next time, and only kept once every event
    /// they cover is: one the server couldn't give is asked for again at the next look.
    /// </summary>
    private async Task CalDavCalendarAsync(CalendarIndex index, CalDav dav, StoredCalendar calendar, FoundCalendar found,
        IReadOnlyCollection<string> own, CancellationToken stop)
    {
        var unchanged = calendar.CopiedAt is not null
            && ((found.Tag is not null && found.Tag == calendar.Tag) || (found.Token is not null && found.Token == calendar.Token));
        if (unchanged)
        {
            Tell(index, () => index.Looked(calendar.Id, Now, calendar.Token, calendar.Tag));
            return;
        }

        var token = found.Token;
        IReadOnlyList<DavEntry> fetch;
        IReadOnlyList<string> gone;
        if (calendar is { Token: { } since, CopiedAt: not null } && await dav.ChangesAsync(calendar.Remote, since, stop) is { } changes)
        {
            (fetch, gone, token) = (changes.Changed, changes.Gone, changes.Token);
            var had = index.Tags(calendar.Id);
            fetch = [.. fetch.Where(entry => entry.Tag is null || !had.TryGetValue(entry.Key, out var tag) || tag != entry.Tag)];
        }
        else
        {
            // Whole again, or the first time, or a server that only has tags: the events that aren't as they were.
            var there = await dav.EntriesAsync(calendar.Remote, stop);
            var had = index.Tags(calendar.Id);
            // Every event gone at once is asked about again before it's believed.
            if (there.Count == 0 && had.Count > 0) there = await dav.EntriesAsync(calendar.Remote, stop);
            fetch = [.. there.Where(entry => entry.Tag is null || !had.TryGetValue(entry.Key, out var tag) || tag != entry.Tag)];
            var keys = there.Select(entry => entry.Key).ToHashSet(StringComparer.Ordinal);
            gone = [.. had.Keys.Where(key => !keys.Contains(key))];
        }

        var missed = 0;
        foreach (var batch in fetch.Chunk(Math.Max(1, _options.Batch)))
        {
            var (events, left) = await dav.EventsAsync(calendar.Remote, batch, stop);
            var said = events.Select(each => each.Key).Concat(left).ToHashSet(StringComparer.Ordinal);
            missed += batch.Count(entry => !said.Contains(entry.Key));
            Tell(index, () => index.Together(() =>
            {
                var changed = false;
                foreach (var (key, tag, body) in events)
                    // A calendar can have things to do in it too, which aren't events.
                    changed |= body.Contains("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase)
                        ? index.Put(calendar, own, key, tag, CalendarReading.Ics, body)
                        : index.Delete(calendar.Id, key);
                // Gone between being listed and being asked for.
                foreach (var key in left) changed |= index.Delete(calendar.Id, key);
                if (changed) index.Touch(calendar.Id);
            }));
        }
        Tell(index, () => index.Together(() =>
        {
            var changed = false;
            foreach (var key in gone) changed |= index.Delete(calendar.Id, key);
            if (missed == 0) index.Looked(calendar.Id, Now, token, found.Tag);
            else
                index.Failed(calendar.Id, $"{_account.Provider.Name} couldn’t give Uncloud {missed} of this calendar’s events. " +
                                          "The rest are up to date, and it will ask for those again.", Now);
            if (changed) index.Touch(calendar.Id);
        }));
    }

    // A calendar kept by a link

    private async Task LinkAsync(CalendarIndex index, string secret, CancellationToken stop)
    {
        var known = index.Calendars(_account.Id).FirstOrDefault();
        var read = await CalendarLink.ReadAsync(_http, CalendarLink.Parse(secret), known?.Tag, known?.Modified, stop);
        if (read is not { } got)
        {
            Tell(index, () => index.Looked(known!.Id, Now, null, known.Tag, known.Modified));
            return;
        }
        var feed = got.Feed;
        // Its settings start as for a calendar of the person's own: it's theirs, or they chose to have it here.
        index.SetAccount(_account.Id, new StoredAccount([], []));
        Found(index, [new FoundCalendar("", _account.Name ?? feed.Name ?? _account.Provider.Name, CalendarZones.Named(feed.Zone),
            Owned: true, Writable: false, Main: true)]);
        var calendar = index.Calendars(_account.Id)[0];
        Tell(index, () => index.Together(() =>
        {
            var changed = false;
            foreach (var each in feed.Events) changed |= index.Put(calendar, [], each.Key, null, CalendarReading.Ics, each.Text);
            var there = feed.Events.Select(each => each.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var key in index.Tags(calendar.Id).Keys.Where(key => !there.Contains(key))) changed |= index.Delete(calendar.Id, key);
            index.Looked(calendar.Id, Now, null, got.Tag, got.Modified);
            if (changed) index.Touch(calendar.Id);
        }));
    }
}
