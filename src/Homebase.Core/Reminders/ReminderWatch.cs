using System.Globalization;
using Homebase.Core.Accounts;
using Homebase.Core.Calendar;
using Homebase.Core.Notes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Reminders;

/// <summary>
/// Keeps phones up with what they're to remind people of (docs/calendar.md, Reminders). iOS says each reminder at its time
/// from what the app last heard is coming, so a phone whose app hasn't been opened since would miss what was made after, or
/// say what has moved. This looks at what's coming each time something could have changed it, and has the person's phones
/// look again when it isn't what it was. Only then: Apple lets through few of these, and one spent on nothing is one that
/// isn't there for a meeting in an hour.
/// </summary>
public sealed class ReminderWatch(ReminderDevices devices, ReminderPush push, CalendarEngine calendars, CalendarPeople calendarPeople,
    UserWorkspaces workspaces, UserStore users, ReminderOptions options, ILogger<ReminderWatch> logger) : IAsyncDisposable
{
    /// <summary>One thing somebody is to be reminded of, in all that its notification says, and when that is at the latest.</summary>
    private sealed record Coming(string Said, DateTimeOffset At);

    /// <summary>What was coming when somebody's phones were last made to look, or would have been.</summary>
    private sealed record Known(HashSet<Coming> Coming, DateTimeOffset Until, DateTimeOffset Woken);

    /// <summary>The last place on Earth to come to any time on the clock.</summary>
    private const string LastZone = "Etc/GMT+12";
    private static readonly TimeSpan LastOffset = TimeSpan.FromHours(-12);

    private readonly Dictionary<string, Known> _known = new(StringComparer.Ordinal);
    /// <summary>People with a phone that wasn't reached, which is still to look even if nothing is coming any more.</summary>
    private readonly HashSet<string> _owed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _waiting = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private Task _looking = Task.CompletedTask;

    public void Start()
    {
        calendars.PersonChanged += Poke;
        push.Unreached += Owe;
        _looking = LookNowAndThenAsync();
    }

    /// <summary>Something of this person's has changed that they could be reminded of. It's looked at in a moment.</summary>
    public void Poke(string userId)
    {
        lock (_lock)
            if (_stop.IsCancellationRequested || !_waiting.Add(userId)) return;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(options.Settle, _stop.Token); }
            catch (OperationCanceledException) { return; }
            finally { lock (_lock) _waiting.Remove(userId); }
            await LookAsync(userId);
        });
    }

    /// <summary>A phone wasn't reached, so the next look has it told whatever has or hasn't changed.</summary>
    private void Owe(string userId)
    {
        lock (_lock) _owed.Add(userId);
    }

    private async Task LookNowAndThenAsync()
    {
        var reconcile = true;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var people = devices.People(options.Clock.GetUtcNow());
                if (reconcile)
                {
                    // A phone registered before this run may still have reminders that were cancelled before we stopped.
                    // Make it look once even if there is nothing left, and keep retrying if the wake fails.
                    lock (_lock) _owed.UnionWith(people);
                    reconcile = false;
                    await Task.Yield();
                }
                foreach (var person in people) await LookAsync(person);
            }
            catch (Exception error) when (error is SqliteException or LibraryException or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(error, "Couldn't look for whose phones remind them");
            }
            try { await Task.Delay(options.Every, _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Looks at what's coming for somebody, and has their phones look if it isn't what they were last told of.</summary>
    internal async Task LookAsync(string userId)
    {
        try
        {
            await _turn.WaitAsync(_stop.Token);
            try
            {
                var now = options.Clock.GetUtcNow();
                if (devices.For(userId, now).Count == 0)
                {
                    lock (_lock)
                    {
                        _known.Remove(userId);
                        _owed.Remove(userId);
                    }
                    return;
                }
                var coming = await ComingAsync(userId, _stop.Token);
                Known? was;
                bool owed;
                lock (_lock) (was, owed) = (_known.GetValueOrDefault(userId), _owed.Remove(userId));
                var wake = owed || (was is null
                    ? coming.Any(one => one.At > now)
                    : Differs(was, coming, now) || (coming.Any(one => one.At > now) && now - was.Woken >= options.AtLeast));
                lock (_lock) _known[userId] = new Known(coming, now.AddDays(CalendarReader.MostDaysAhead), wake || was is null ? now : was.Woken);
                if (wake) push.Arrived(userId);
            }
            finally { _turn.Release(); }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        // Whatever is wrong with one person's, the rest are still to be looked at.
        catch (Exception error)
        {
            logger.LogWarning(error, "Couldn't look at what somebody is to be reminded of");
        }
    }

    /// <summary>
    /// Whether anything still to come is different. What has gone by since isn't a change, nor is what has only now come
    /// near enough to be looked at: a phone has a week to hear of that.
    /// </summary>
    private static bool Differs(Known was, HashSet<Coming> now, DateTimeOffset moment)
    {
        bool Counts(Coming one) => one.At > moment && one.At <= was.Until;
        return now.Any(one => Counts(one) && !was.Coming.Contains(one)) || was.Coming.Any(one => Counts(one) && !now.Contains(one));
    }

    private async Task<HashSet<Coming>> ComingAsync(string userId, CancellationToken cancellationToken)
    {
        var coming = new HashSet<Coming>();
        if (users.Find(userId) is not { IsActive: true } account) return coming;
        if (calendarPeople.IsOn(userId))
            // Only the phone knows where it is, and nine in the morning of an all-day event is later the further west that is.
            foreach (var (what, _, at) in calendars.ReaderFor(userId).Reminders(LastZone, CalendarReader.MostDaysAhead).Reminders)
                coming.Add(new Coming(string.Join('\n', "event", what.Id, at, what.Title, what.Location, what.Start),
                    DateTimeOffset.Parse(at, CultureInfo.InvariantCulture)));
        var furthest = DateOnly.FromDateTime(options.Clock.GetUtcNow().UtcDateTime).AddDays(CalendarReader.MostDaysAhead + 1);
        foreach (var todo in (await workspaces.For(account).Notes.UnseenTimedAsync(cancellationToken)).Where(todo => todo.Day <= furthest))
            // As late as it can be, for the same reason.
            coming.Add(new Coming(string.Join('\n', "to-do", todo.Id, todo.Day, todo.Time, todo.Text, todo.List, todo.Note),
                new DateTimeOffset(todo.Day!.Value.ToDateTime(TimeOnly.Parse(todo.Time!, CultureInfo.InvariantCulture)), LastOffset)));
        return coming;
    }

    public async ValueTask DisposeAsync()
    {
        calendars.PersonChanged -= Poke;
        push.Unreached -= Owe;
        await _stop.CancelAsync();
        await _looking;
    }
}
