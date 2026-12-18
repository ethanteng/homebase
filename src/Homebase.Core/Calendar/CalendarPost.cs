using Homebase.Core.Accounts;
using Homebase.Core.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>
/// Sends the emails to guests of people's own events (docs/calendar.md, Guests), from each person's own Mail account,
/// after the event is kept: nobody waits on a mail server to save one, and what couldn't go is tried again, or said.
/// </summary>
public sealed class CalendarPost(UserStore users, CalendarPeople people, CalendarEngine engine, MailEngine mail, CalendarOptions options,
    ILogger<CalendarPost> logger) : IAsyncDisposable
{
    /// <summary>How many times one is tried before it's said not to have gone: a day and more, at the longest waits.</summary>
    private const int MostTries = 12;

    private readonly Lock _lock = new();
    private readonly HashSet<string> _waiting = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();
    private TaskCompletionSource _poked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _running = Task.CompletedTask;
    private bool _started;
    private Task? _disposing;

    private Instant Now => Instant.FromDateTimeOffset(options.Clock.GetUtcNow());

    /// <summary>Starts sending: whatever was waiting when the host stopped, and from then on whatever's posted.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_started || _disposing is not null) return;
            _started = true;
            _running = Task.Run(RunAsync);
        }
    }

    /// <summary>Something's been posted for this person, to send now.</summary>
    public void Poke(string userId)
    {
        lock (_lock)
        {
            _waiting.Add(userId);
            _poked.TrySetResult();
        }
    }

    private async Task RunAsync()
    {
        // Whoever had something waiting when the host stopped.
        try { foreach (var person in people.On()) lock (_lock) _waiting.Add(person); }
        catch (SqliteException error) { logger.LogWarning(error, "Couldn't look for invitations waiting to be emailed"); }
        var later = new Dictionary<string, Instant>(StringComparer.Ordinal);
        while (!_stopping.IsCancellationRequested)
        {
            string[] now;
            Task poked;
            lock (_lock)
            {
                foreach (var (person, at) in later.Where(each => each.Value <= Now).ToList())
                {
                    _waiting.Add(person);
                    later.Remove(person);
                }
                now = [.. _waiting];
                _waiting.Clear();
                if (now.Length == 0 && _poked.Task.IsCompleted) _poked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                poked = _poked.Task;
            }
            foreach (var person in now)
            {
                if (_stopping.IsCancellationRequested) return;
                try
                {
                    if (await SendAsync(person) is { } next) later[person] = next;
                    else later.Remove(person);
                }
                catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or LibraryException)
                {
                    logger.LogWarning(error, "Couldn't send somebody's invitations");
                    later[person] = Now + Duration.FromTimeSpan(options.RetryAtMost);
                }
            }
            if (now.Length > 0) continue;
            var wait = later.Count == 0 ? TimeSpan.FromMinutes(10) : (later.Values.Min() - Now).ToTimeSpan();
            if (wait < TimeSpan.Zero) continue;
            try { await poked.WaitAsync(wait, _stopping.Token); }
            catch (TimeoutException) { }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Sends what's due of one person's, and says when there's next any to try.</summary>
    private async Task<Instant?> SendAsync(string userId)
    {
        if (users.Find(userId) is not { IsActive: true } person || !people.IsOn(userId)) return null;
        var store = engine.StoreFor(userId);
        if (!store.Exists) return null;
        IReadOnlyList<Letter> due;
        Instant? next;
        using (var index = store.Open()) (due, next) = index.Letters(Now, 25);
        var said = false;
        var paused = false;
        foreach (var letter in due)
        {
            if (_stopping.IsCancellationRequested) return next;
            // Calendar turned off, or the account disabled, since these were read: what's left waits, as Mail turned off's does.
            if (users.Find(userId) is not { IsActive: true } || !people.IsOn(userId))
            {
                paused = true;
                break;
            }
            string? why = null;
            Instant? again = null;
            try
            {
                await mail.SendWrittenAsync(userId, letter.From, person.DisplayName,
                    from => CalendarLetters.Write(letter, from, options.Clock.GetUtcNow()), _stopping.Token);
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { return next; }
            // Leave the letter pending, without counting a try. Switching Mail back on wakes the outbox.
            catch (LibraryException error) when (error.Code == "mail_paused")
            {
                paused = true;
                break;
            }
            catch (LibraryException refused) when (refused.Code is "mail_recipient" or "mail_refused" or "host_key" or "invalid")
            {
                why = refused.Message;
            }
            catch (LibraryException error)
            {
                why = error.Message;
                // Half a minute, then longer each time, at most a few hours apart.
                var wait = TimeSpan.FromTicks(Math.Min(options.RetryAfter.Ticks << Math.Min(letter.Tries, 20), TimeSpan.FromHours(3).Ticks));
                if (letter.Tries + 1 < MostTries) again = Now + Duration.FromTimeSpan(wait);
            }
            using var written = store.Open();
            if (why is null) written.Sent(letter.Id);
            else
            {
                written.NotSent(letter.Id, why, again);
                if (again is null) said = true;
                if (again is { } at && (next is null || at < next)) next = at;
                logger.LogInformation("An invitation from {User} couldn't be emailed: {Why}", userId, why);
            }
        }
        // Their event says who it couldn't go to.
        if (said) engine.Changed(userId);
        return paused ? null : due.Count == 25 ? Now : next;
    }

    /// <summary>Stops, once, however many ask: the host stopping and its services going both do.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_lock) return new ValueTask(_disposing ??= Task.Run(StopAsync));
    }

    private async Task StopAsync()
    {
        await _stopping.CancelAsync();
        try { await _running; }
        catch (OperationCanceledException) { }
    }
}
