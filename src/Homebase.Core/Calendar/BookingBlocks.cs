using Homebase.Core.Accounts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using NodaTime;

namespace Homebase.Core.Calendar;

/// <summary>
/// Blocks out the time of what's booked on the person's other calendars (docs/calendar.md, Blocking out the time), and
/// keeps each block as its meeting is: moved when that moves, gone when it's cancelled. It's done after the booking, so
/// nobody booking waits on a calendar the meeting isn't in, and one that can't be written to is tried again until the
/// meeting has been.
/// </summary>
public sealed class BookingBlocks(UserStore users, CalendarPeople people, CalendarAccountStore accounts, CalendarEngine engine, CalendarWriter writer,
    HostService host, CalendarOptions options, ILogger<BookingBlocks> logger) : IAsyncDisposable
{
    /// <summary>One person's blocks being seen to, and whether something has happened since that began.</summary>
    private sealed class Going
    {
        public bool Again { get; set; }
        public Task Done { get; set; } = Task.CompletedTask;
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Going> _going = new(StringComparer.Ordinal);
    /// <summary>Those with nothing to see to, when they were last looked at: nearly everybody, whose calendars can change all the time.</summary>
    private readonly HashSet<string> _idle = new(StringComparer.Ordinal);
    /// <summary>Those that couldn't be written, by their ids: how many times running, and when to try again.</summary>
    private readonly Dictionary<string, (int Times, DateTimeOffset Until)> _waiting = new(StringComparer.Ordinal);
    /// <summary>When each person's are next to be tried again.</summary>
    private readonly Dictionary<string, DateTimeOffset> _later = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();
    private Task _looking = Task.CompletedTask;
    private Task? _disposing;

    private DateTimeOffset Now => options.Clock.GetUtcNow();

    /// <summary>Starts seeing to everybody's: whenever something changes in their calendars, and every few minutes whatever happens.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_disposing is not null || !_looking.IsCompleted) return;
            engine.PersonChanged += Hear;
            _looking = Task.Run(LookAsync);
        }
    }

    private async Task LookAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            try
            {
                foreach (var person in people.On()) Wake(person);
            }
            catch (SqliteException error) { logger.LogWarning(error, "Couldn't look for booked time to block out"); }
            try { await Task.Delay(options.BlocksEvery, _stopping.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Something has changed in this person's calendars, which is nothing to anybody with no time blocked out.</summary>
    private void Hear(string userId)
    {
        lock (_lock)
            if (_idle.Contains(userId)) return;
        Wake(userId);
    }

    /// <summary>Sees to this person's, now or once what's being done for them is: for whoever has just had one wanted, too.</summary>
    public void Wake(string userId)
    {
        lock (_lock)
        {
            if (_disposing is not null) return;
            if (_going.TryGetValue(userId, out var going))
            {
                going.Again = true;
                return;
            }
            _going[userId] = going = new Going();
            going.Done = Task.Run(() => KeepAsync(userId, going));
        }
    }

    private async Task KeepAsync(string userId, Going going)
    {
        while (true)
        {
            try { await SettleAsync(userId); }
            catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or LibraryException)
            {
                logger.LogWarning(error, "Couldn't see to the time somebody's bookings block out");
            }
            lock (_lock)
            {
                if (going.Again && _disposing is null)
                {
                    going.Again = false;
                    continue;
                }
                _going.Remove(userId);
                return;
            }
        }
    }

    private async Task SettleAsync(string userId)
    {
        if (!host.IsConfigured) return;
        var store = engine.StoreFor(userId);
        if (!store.Exists) return;
        using var index = store.Open();
        var checkedCancellations = new Dictionary<string, (long Version, long Calendar, bool Confirmed)>(StringComparer.Ordinal);
        TimeSpan? again = null;
        var open = index.OpenBlocks();
        // One wanted since this read them has woken it again, and it comes back to find it.
        lock (_lock) _ = open.Count == 0 ? _idle.Add(userId) : _idle.Remove(userId);
        foreach (var block in open)
        {
            // Turned off or deleted since this began, nothing more is written for them.
            if (_stopping.IsCancellationRequested || !Active(userId)) return;
            if (await SettleAsync(index, userId, block, checkedCancellations) is { } wait && (again is null || wait < again)) again = wait;
        }
        if (again is { } later) _ = LaterAsync(userId, later);
    }

    private async Task LaterAsync(string userId, TimeSpan wait)
    {
        var at = DateTimeOffset.UtcNow + wait;
        lock (_lock)
        {
            // Something is to wake it by then already, as when it has been woken since for another reason.
            if (_later.TryGetValue(userId, out var sooner) && sooner <= at) return;
            _later[userId] = at;
        }
        try { await Task.Delay(wait, _stopping.Token); }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException) { return; }
        lock (_lock)
            if (_later.TryGetValue(userId, out var next) && next == at) _later.Remove(userId);
        Wake(userId);
    }

    /// <summary>Makes one block as its meeting is now. Returns how long to wait before trying again, when that couldn't be done.</summary>
    private async Task<TimeSpan?> SettleAsync(CalendarIndex index, string userId, StoredBlock block,
        Dictionary<string, (long Version, long Calendar, bool Confirmed)> checkedCancellations)
    {
        BookingState? ReadMeeting() =>
            index.Booking(block.Booking) is { } booking ? BookingState.Of(index, booking, Now, options.JustWritten) : null;
        var version = index.DataVersion();
        var meeting = ReadMeeting();
        if (MissingFromCopy(meeting) is { } source)
        {
            // A move can disappear from the source before the destination is copied. Look again after seeing the gap.
            if (!checkedCancellations.TryGetValue(block.Booking, out var check)
                || check.Version != version || check.Calendar != source.Id || index.DataVersion() != version)
            {
                var looked = await engine.LookAsync(new HashSet<string>(StringComparer.Ordinal) { source.Account }, options.LastLook);
                if (_stopping.IsCancellationRequested || !Active(userId)) return null;
                version = index.DataVersion();
                var complete = looked.Contains(source.Account) &&
                    index.Calendars(source.Account).Where(calendar => calendar.Writable || calendar.Id == source.Id)
                        .All(calendar => calendar is { CopiedAt: not null, Problem: null });
                meeting = ReadMeeting();
                if (MissingFromCopy(meeting) is { } missing)
                {
                    check = (version, missing.Id, complete && missing.Id == source.Id && index.DataVersion() == version);
                    checkedCancellations[block.Booking] = check;
                }
                else checkedCancellations.Remove(block.Booking);
            }
            if (MissingFromCopy(meeting) is not null && !check.Confirmed) return null;
        }
        else checkedCancellations.Remove(block.Booking);
        // Its own provider may or may not have it. Whichever it is will be known soon.
        if (meeting is { State: StoredBooking.Writing }) return null;
        var now = Now;
        var over = meeting is null || meeting.End.ToDateTimeOffset() <= now;
        var blocksFutureTime = block.End > now;
        var calendar = index.CalendarOf(block);
        var on = meeting is { On: true };
        // Moved by the person into the calendar this is in, the meeting itself takes up the time there, for as long as it is.
        var itself = on && calendar is not null && meeting!.Calendar is { } its && StoredBlock.NameOf(its) == StoredBlock.NameOf(calendar);
        var wanted = on && !itself;
        if (!on && block.State == StoredBlock.Wanted)
        {
            index.RemoveBlock(block.Id);
            return null;
        }
        // Over, it's as it is for good: one that should have gone and couldn't be taken away among them. But a failed move
        // may leave the block at a later time than the meeting, and that's tried for as long as it can still block time.
        if (over && !blocksFutureTime && (on || calendar is null || block.Failed))
        {
            index.SetBlock(block with { State = StoredBlock.Done, Failed = false });
            return null;
        }
        if (itself && block.Failed)
        {
            // The meeting is there, so its time is taken, whatever couldn't be done about this.
            block = block with { Failed = false };
            index.SetBlock(block);
            Say(index, userId, meeting);
        }
        if (itself && block.State == StoredBlock.Wanted) return null;
        // A whole series of the person's isn't what was booked.
        if (wanted && meeting!.Repeats) return null;
        // A reconnected calendar has a new ID. Warnings need that ID even if the next write fails too.
        if (calendar is not null && block.Calendar != calendar.Id)
        {
            block = block with { Calendar = calendar.Id };
            index.SetBlock(block);
        }
        if (wanted && block.State == StoredBlock.Kept && block.Start == meeting!.Start.ToDateTimeOffset() && block.End == meeting.End.ToDateTimeOffset())
        {
            // The meeting can have come back to when this is, after this couldn't go with it.
            if (block.Failed)
            {
                index.SetBlock(block with { Failed = false });
                Say(index, userId, meeting);
            }
            return null;
        }
        if (calendar is null || accounts.Find(userId, calendar.Account) is not { } account)
        {
            // A block already at the right time needs no write, even while its calendar is disconnected.
            if (wanted && !over && !block.Failed)
            {
                index.FailBlock(block.Id);
                Say(index, userId, meeting);
            }
            return null;
        }
        lock (_lock)
            // What's left of it, rather than nothing: whoever woke this may have been a moment early.
            if (_waiting.TryGetValue(block.Id, out var waiting) && waiting.Until - Now is var left && left > TimeSpan.Zero) return left;

        try
        {
            if (!calendar.Writable) throw new LibraryException($"{calendar.Name} can’t be written to any more.", "calendar_refused");
            if (!wanted || block.State == StoredBlock.Removing || (over && block.State == StoredBlock.Writing))
                await RemoveAsync(index, account, calendar, block, again: on && !over && (itself || block.State == StoredBlock.Removing));
            else if (block.State == StoredBlock.Kept) await MoveAsync(index, account, calendar, block, meeting!);
            else await AddAsync(index, account, calendar, block, meeting!);
        }
        catch (LibraryException error)
        {
            int times;
            TimeSpan wait;
            lock (_lock)
            {
                times = _waiting.GetValueOrDefault(block.Id).Times;
                wait = options.RetryAfter * Math.Pow(2, Math.Min(times, 10));
                if (wait > options.RetryAtMost) wait = options.RetryAtMost;
                _waiting[block.Id] = (times + 1, Now + wait);
            }
            // Said once, rather than each time it's tried again.
            logger.Log(times > 0 ? LogLevel.Debug : LogLevel.Warning, error, "The time of a booking couldn't be blocked out in calendar account {Account}", account.Id);
            if (itself) return wait;
            index.FailBlock(block.Id);
            if (!block.Failed) Say(index, userId, meeting);
            return wait;
        }
        lock (_lock) _waiting.Remove(block.Id);
        if (block.Failed) Say(index, userId, meeting);
        else engine.Changed(userId);
        return null;
    }

    /// <summary>
    /// Tells whoever has the meeting open that a block of it has gone wrong, or come right: it's the meeting that says so,
    /// whose own calendar hasn't changed.
    /// </summary>
    private void Say(CalendarIndex index, string userId, BookingState? meeting)
    {
        if (meeting?.Calendar is { } its) index.Touch(its.Id);
        engine.Changed(userId);
    }

    // Cancellations Uncloud has written are definitive, even before the calendar copy catches up.
    private static StoredCalendar? MissingFromCopy(BookingState? meeting) =>
        meeting is { State: StoredBooking.Cancelled or BookingState.Lost, Booking.State: not StoredBooking.Cancelled } ? meeting.Calendar : null;

    private async Task AddAsync(CalendarIndex index, CalendarAccount account, StoredCalendar calendar, StoredBlock block, BookingState meeting)
    {
        var asked = block with { State = StoredBlock.Writing, Calendar = calendar.Id, Start = meeting.Start.ToDateTimeOffset(), End = meeting.End.ToDateTimeOffset() };
        // Kept before it's asked for: should the answer be lost, it may be there to take away. One that is isn't added twice.
        index.SetBlock(asked);
        var booked = meeting.Booking;
        var added = await writer.DoAsync(account, (writing, limit) => writing.AddAsync(calendar.Remote,
            NewMeeting.Block(block.Id, $"{booked.Details.Type} – {booked.Name}", meeting.Start, meeting.End, booked.Details.Zone), limit));
        // One found there from before may be from when the meeting was at another time.
        var read = CalendarReading.Read(added.Format, added.Body, [], calendar.Zone)?.Main;
        var zone = CalendarZones.Find(booked.Details.Zone) ?? DateTimeZone.Utc;
        Keep(index, calendar, asked with
        {
            State = StoredBlock.Kept,
            Failed = false,
            Start = read?.Start.ToInstant(zone).ToDateTimeOffset() ?? asked.Start,
            End = read?.End.ToInstant(zone).ToDateTimeOffset() ?? asked.End,
        }, added);
    }

    private async Task MoveAsync(CalendarIndex index, CalendarAccount account, StoredCalendar calendar, StoredBlock block, BookingState meeting)
    {
        var (moved, _) = await ChangeAsync(account, calendar, block, (writing, there, limit) =>
            writing.MoveAsync(calendar.Remote, there, meeting.Start, meeting.End, meeting.Booking.Details.Zone, limit));
        // Deleted there by the person, or made something else of, it's as they want it.
        if (moved is null) index.RemoveBlock(block.Id);
        else Keep(index, calendar, block with { Calendar = calendar.Id, Failed = false, Start = meeting.Start.ToDateTimeOffset(), End = meeting.End.ToDateTimeOffset() }, moved);
    }

    /// <param name="again">Whether it's to be there again should the meeting leave this calendar, which takes another: a provider doesn't have an id twice.</param>
    private async Task RemoveAsync(CalendarIndex index, CalendarAccount account, StoredCalendar calendar, StoredBlock block, bool again)
    {
        var (removed, missing) = await ChangeAsync(account, calendar, block, async (writing, there, limit) =>
        {
            // Keep the intent before asking: the provider may remove it and lose its answer.
            if (again && block.State != StoredBlock.Removing)
            {
                block = block with { State = StoredBlock.Removing };
                index.SetBlock(block);
            }
            return await writing.RemoveAsync(calendar.Remote, there, limit) ? there : null;
        });
        index.Together(() =>
        {
            index.RemoveBlock(block.Id);
            if ((removed?.Remote ?? missing) is not { } gone) return; // The person made the event their own.
            index.Drop(calendar.Id, gone);
            if (again && block.State is StoredBlock.Removing or StoredBlock.Writing) index.WantBlock(block.Booking, calendar);
        });
    }

    /// <summary>Changes the block, reports its address if absent, or leaves it alone if it's the person's own by now.</summary>
    private Task<(RemoteEvent? Changed, string? Missing)> ChangeAsync(CalendarAccount account, StoredCalendar calendar, StoredBlock block,
        Func<CalendarWriting, RemoteEvent, CancellationToken, Task<RemoteEvent?>> change) =>
        writer.DoAsync<(RemoteEvent?, string?)>(account, async (writing, limit) =>
    {
        // Read first, and again if somebody is changing it at that moment, as a booking is.
        var place = writing.PlaceFor(calendar.Remote, block.Id);
        for (var tries = 0; tries < 3; tries++)
        {
            if (await writing.ReadAsync(calendar.Remote, place, limit) is not { } there) return (null, place);
            if (!BookingState.IsOne(CalendarReading.Read(there.Format, there.Body, [], calendar.Zone))) return (null, null);
            if (await change(writing, there, limit) is { } changed) return (changed, null);
        }
        throw new LibraryException("That event is being changed. Try again in a moment.", "calendar_unreachable");
    });

    private static void Keep(CalendarIndex index, StoredCalendar calendar, StoredBlock block, RemoteEvent written) => index.Together(() =>
    {
        index.SetBlock(block);
        index.Keep(calendar.Id, written);
    });

    private bool Active(string userId) => users.Find(userId) is { IsActive: true } && people.IsOn(userId);

    /// <summary>Stops, and waits for what's being written to have been, however many ask.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_lock) return new ValueTask(_disposing ??= Task.Run(StopAsync));
    }

    private async Task StopAsync()
    {
        engine.PersonChanged -= Hear;
        await _stopping.CancelAsync();
        Task[] going;
        lock (_lock) going = [_looking, .. _going.Values.Select(each => each.Done)];
        await Task.WhenAll(going);
        _stopping.Dispose();
    }
}
