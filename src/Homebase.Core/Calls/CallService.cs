using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Homebase.Core.Accounts;
using Homebase.Core.Calendar;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Calls;

/// <summary>How calls behave. Tests make its minutes moments.</summary>
public sealed record CallOptions
{
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    /// <summary>How long guests can stay once the last of the household has gone.</summary>
    public TimeSpan GuestsAlone { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>How long after a page was last heard from it's counted out.</summary>
    public TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(45);
    /// <summary>How long a page's question waits for something to have changed.</summary>
    public TimeSpan Wait { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>How often it's seen to that what's over is.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>The least time between one notification of somebody at a room and the next, for each person.</summary>
    public TimeSpan PushGap { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>Somewhere a call can be: a room, an event, a conversation, or one started there and then.</summary>
/// <param name="Key">What it's known by here, the same each time: <c>room:</c>, <c>link:</c> or <c>chat:</c> and which.</param>
/// <param name="Title">What it's called to whoever is on it.</param>
/// <param name="Path">Where its page is: /call/…</param>
/// <param name="Ask">Whether guests ask to be let in.</param>
/// <param name="OwnerId">Whose it is; null for a conversation's, which is everybody's in it.</param>
public sealed record CallPlace(string Key, string Title, string Path, bool Ask, string? OwnerId)
{
    public const string Room = "room:", Link = "link:", Chat = "chat:";
}

/// <summary>Whoever is at a call's page. Somebody with an account here is of the household; anybody else is a guest.</summary>
/// <param name="Guest">For a guest of a channel, who they are there.</param>
public sealed record CallCaller(string Name, string? UserId, string? Guest = null);

public sealed record CallPerson(string Id, string Name, bool Guest);

/// <summary>Somebody at the door.</summary>
public sealed record CallKnock(string Id, string Name);

/// <summary>What came of asking to join.</summary>
/// <param name="State"><c>in</c>; <c>asking</c>, to be let in; <c>early</c>, with nobody from the household on yet; or <c>away</c>, turned away.</param>
/// <param name="Ticket">What this page says who it is with from now on.</param>
/// <param name="Id">What the video server knows them by.</param>
/// <param name="Key">What the call is encrypted with, which only whoever is let in is given.</param>
/// <param name="Started">Whether they started it, rather than joined it.</param>
public sealed record CallAnswer(string State, string? Ticket = null, string? Id = null, string? Url = null, string? Pass = null, string? Key = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Started { get; init; }
}

/// <summary>A call as somebody on it sees it.</summary>
/// <param name="State"><c>on</c>; <c>over</c>, which it is; <c>removed</c>, which they've been; or <c>left</c>.</param>
/// <param name="Version">What to ask again with, to hear when it's different.</param>
/// <param name="Knocking">Who is asking to be let in, for the household to answer.</param>
/// <param name="EndsAt">When it ends, unless somebody from the household comes back.</param>
public sealed record CallView(string State, long Version, IReadOnlyList<CallPerson> People, IReadOnlyList<CallKnock> Knocking, DateTimeOffset? EndsAt = null);

/// <summary>A call that's going on, for the pages that offer to join it.</summary>
/// <param name="UserIds">Who has been on it, of the household.</param>
public sealed record CallNow(CallPlace Place, DateTimeOffset StartedAt, IReadOnlyList<CallPerson> People, IReadOnlySet<string> UserIds);

/// <summary>
/// Calls that are going on, and who's on them (docs/calls.md). They're only in memory: each page says every few seconds
/// that it's still there, and what it says it with is enough to know the call again after this host has restarted, so a
/// restart ends nobody's. The pictures and sound go through the video server, which this only lets people into.
/// </summary>
public sealed class CallService : IDisposable
{
    public const int MostPeople = 10;
    /// <summary>The most calls at once, for the whole host.</summary>
    public const int MostCalls = 2;
    public const int LongestName = 60;
    private const int MostKnocking = 20;
    /// <summary>The most waiting at one place from one address, so nobody can keep everybody else from asking.</summary>
    private const int MostKnockingFrom = 6;
    private const int KnocksAnHour = 30;
    /// <summary>How long a page's ticket is any good for.</summary>
    private static readonly TimeSpan TicketLasts = TimeSpan.FromDays(1);
    /// <summary>One started again this soon, as by reloading the page, is the same one to anybody who's told of it.</summary>
    private static readonly TimeSpan Again = TimeSpan.FromMinutes(2);
    /// <summary>How long a place has to be gone before its call is over: a calendar being read again is back within moments.</summary>
    private static readonly TimeSpan Gone = TimeSpan.FromMinutes(1);
    /// <summary>What the video server couldn't be asked is asked again this often, and given up after this long.</summary>
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(10), GiveUpAfter = TimeSpan.FromHours(1);
    /// <summary>By when every pass to a call that's over has run out, the video server's minute's grace included.</summary>
    private static readonly TimeSpan PassesOut = TimeSpan.FromMinutes(4);
    /// <summary>Where somebody stands on a call that's waiting for the household to be heard from.</summary>
    private const string Unheard = "unheard";
    private const string OnKey = "calls_on", TicketContext = "call ticket", WaitContext = "call wait";

    private readonly ControlDatabase _database;
    private readonly SecretProtector _protector;
    private readonly UserStore _users;
    private readonly ICallServer _server;
    private readonly CallOptions _options;
    private readonly ILogger<CallService> _logger;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Door> _doors = new(StringComparer.Ordinal);
    /// <summary>Calls that were ended, so a page that hasn't heard doesn't bring one back.</summary>
    private readonly Dictionary<string, DateTimeOffset> _over = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<DateTimeOffset>> _knocks = new(StringComparer.Ordinal);
    /// <summary>What the video server has been asked to do and hasn't yet said it has.</summary>
    private readonly Dictionary<string, Chore> _chores = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();
    private Task _sweeping = Task.CompletedTask;

    public CallService(ControlDatabase database, SecretProtector protector, UserStore users, ICallServer server, CallOptions options, ILogger<CallService> logger)
    {
        (_database, _protector, _users, _server, _options, _logger) = (database, protector, users, server, options, logger);
    }

    /// <summary>
    /// Whether somebody still belongs at a place, by the key of the place and who they are. It's asked of everybody who has
    /// been let in, whether or not their page is heard from: somebody taken out of a channel, or whose account is turned
    /// off, is off its call within moments.
    /// </summary>
    public Func<string, string, bool>? Belongs { get; set; }

    /// <summary>A place as it is now, or null once it's gone: a room that's deleted or has a new link, or an event that isn't there.</summary>
    public Func<CallPlace, CallPlace?>? Find { get; set; }

    /// <summary>A place's call has started, ended, or has somebody more or fewer on it.</summary>
    public event Action<string>? Changed;

    /// <summary>Somebody has come to a room that nobody from the household is on. Told with whose room it is.</summary>
    public event Action<string>? Came;

    private DateTimeOffset Now => _options.Clock.GetUtcNow();

    /// <summary>What the call's page may connect to besides this host.</summary>
    public string Sources => _server.Sources;

    // For the host

    /// <summary>Whether this host has calls. Off until an administrator turns them on: they go through a company outside the house.</summary>
    public bool On => _database.Setting(OnKey) is not null;

    public void Turn(bool on)
    {
        if (on)
        {
            if (!On) _database.SetSetting(OnKey, Now.ToString("O"));
            return;
        }
        _database.RemoveSetting(OnKey);
        List<string> places;
        lock (_lock) places = [.. _doors.Keys];
        foreach (var place in places) End(place);
    }

    public void RequireOn()
    {
        if (!On) throw new LibraryException("Calls aren’t turned on here. An admin can turn them on in Settings.", "forbidden");
    }

    // Joining

    /// <summary>
    /// Lets somebody into the call at a place, starting it if they're of the household and it isn't going on, or has them
    /// wait: until somebody from the household is on, and until they're let in, where guests ask to be.
    /// </summary>
    public async Task<CallAnswer> JoinAsync(CallPlace place, CallCaller caller, IPAddress? address, CancellationToken cancellationToken)
    {
        RequireOn();
        var name = Name(caller.Name);
        Live? live = null;
        Person? person = null;
        var started = false;
        CallAnswer? wait = null;
        var early = false;
        lock (_lock)
        {
            var door = DoorTo(place);
            if (caller.UserId is null && !MayWalkIn(door))
            {
                Knock(address);
                var from = BookingLimits.From(address);
                if (TooMany(door, from)) throw new LibraryException("Too many people are waiting to join. Try again in a few minutes.", "too_many_attempts");
                var waiting = new Waiting(NewId(8), name, caller.Guest, from) { Seen = Now };
                door.Waiting.Add(waiting);
                door.Pulse();
                wait = Wait(door, waiting);
                early = door.Live?.Household != true;
            }
            else (live, person, started) = Enter(door, name, caller.UserId, caller.Guest);
        }
        if (wait is null) return await LetInAsync(place, live!, person!, started, cancellationToken);
        if (early && IsRoom(place) && place.OwnerId is { } owner)
            // Whatever hears of it, they're at the door.
            try { Came?.Invoke(owner); }
            catch (Exception error) { _logger.LogWarning(error, "Couldn't say that somebody is at a room"); }
        return wait;
    }

    private static bool IsRoom(CallPlace place) => place.Key.StartsWith(CallPlace.Room, StringComparison.Ordinal);

    /// <summary>Whether anybody is waiting at a room of this person's with nobody from the household on it.</summary>
    public bool IsWaitedFor(string userId)
    {
        lock (_lock)
            return _doors.Values.Any(door => IsRoom(door.Place) && door.Place.OwnerId == userId && door.Live?.Household != true
                && door.Waiting.Any(each => Now - each.Seen < _options.Quiet));
    }

    private static bool TooMany(Door door, string from) =>
        door.Waiting.Count >= MostKnocking || door.Waiting.Count(each => each.From == from) >= MostKnockingFrom;

    /// <summary>Asks again, for somebody waiting: answered once they're in or turned away, or in a little while whatever has happened.</summary>
    public async Task<CallAnswer> WaitAsync(CallPlace place, string? ticket, CancellationToken cancellationToken)
    {
        RequireOn();
        var said = Open<WaitTicket>(ticket, WaitContext) is { } known && known.Place == place.Key ? known : throw Lost();
        var until = Now + _options.Wait;
        lock (_lock) DoorTo(place);
        while (true)
        {
            Task next;
            (Door Door, Waiting Waiting, Live Live, Person Person)? entered = null;
            lock (_lock)
            {
                var door = DoorAt(place);
                var waiting = door.Waiting.FirstOrDefault(each => each.Id == said.Id);
                if (waiting is null)
                {
                    if (door.TurnedAway.ContainsKey(said.Id)) return new CallAnswer("away");
                    // This host has restarted, or they were out of touch for a while.
                    if (TooMany(door, said.From)) throw Lost();
                    door.Waiting.Add(waiting = new Waiting(said.Id, said.Name, said.Guest, said.From));
                    door.Pulse();
                }
                waiting.Seen = Now;
                // Nobody walks in by a link that has been changed since they were asked to wait at it.
                if ((MayWalkIn(door) && door.Place.Path == place.Path) || (waiting.LetIn && door.Live?.Household == true))
                {
                    var (live, person, _) = Enter(door, waiting.Name, null, waiting.Guest);
                    entered = (door, waiting, live, person);
                    door.Waiting.Remove(waiting);
                    door.Pulse();
                }
                // Told as soon as there's somebody to ask, or no longer is.
                else if (Now >= until || StateOf(door) != said.State) return Wait(door, waiting);
                next = door.Next;
            }
            if (entered is { } here)
            {
                try { return await LetInAsync(place, here.Live, here.Person, false, cancellationToken); }
                catch
                {
                    lock (_lock)
                    {
                        // Keep the host's decision when issuing a pass failed, unless the guest cancelled, the call ended, or they've
                        // been taken off it since.
                        if (here.Door.Live == here.Live && !here.Live.Removed.Contains(here.Person.Id) && !here.Door.TurnedAway.ContainsKey(said.Id)
                            && here.Door.Waiting.All(each => each.Id != said.Id))
                        {
                            here.Waiting.Seen = Now;
                            here.Door.Waiting.Add(here.Waiting);
                            here.Door.Pulse();
                        }
                    }
                    throw;
                }
            }
            await PatientlyAsync(next, until, cancellationToken);
        }
    }

    /// <summary>Stops waiting.</summary>
    public void GiveUp(string? ticket)
    {
        if (Open<WaitTicket>(ticket, WaitContext) is not { } said) return;
        lock (_lock)
        {
            if (!_doors.TryGetValue(said.Place, out var door)) return;
            door.Waiting.RemoveAll(each => each.Id == said.Id);
            // Their page's last question is still waiting to be answered, and would have them at the door again.
            door.TurnedAway[said.Id] = Now;
            door.Pulse();
        }
    }

    /// <summary>A new way in for somebody already on it whose line dropped, as who they were.</summary>
    public async Task<CallAnswer> AgainAsync(string? ticket, CancellationToken cancellationToken)
    {
        RequireOn();
        var said = Said(ticket);
        if (!Allowed(said.Place, said.User, said.Guest)) throw new LibraryException("You’re not on this call any more.", "forbidden");
        var place = PlaceOf(said);
        Live live;
        Person person;
        lock (_lock)
        {
            var stands = Standing(said, place, out var door, back: true);
            if (stands == Unheard) throw CallRelay.NotNow();
            if (stands is not null) throw IsOver();
            live = door!.Live!;
            person = live.People[said.Id];
        }
        return await LetInAsync(place!, live, person, null, cancellationToken);
    }

    // On a call

    /// <summary>
    /// Says a page is still there, and answers when who's on the call or at the door isn't what it was, or in a little while.
    /// </summary>
    public async Task<CallView> BeatAsync(string? ticket, long version, CancellationToken cancellationToken)
    {
        var said = Said(ticket);
        if (!On) return Gone("over");
        if (!Allowed(said.Place, said.User, said.Guest))
        {
            lock (_lock) PutOff(said.Place, said.Call, said.Id);
            return Gone("removed");
        }
        var place = PlaceOf(said);
        var until = Now + _options.Wait;
        while (true)
        {
            Task next;
            lock (_lock)
            {
                var stands = Standing(said, place, out var door);
                if (stands is not null and not Unheard) return Gone(stands);
                if (door!.Version != version || Now >= until)
                    return stands == Unheard
                        // On it still, as far as anybody here knows, for as long as guests may be on their own.
                        ? new CallView("on", door.Version, [new CallPerson(said.Id, said.Name, true)], [], door.Unheard!.UnheardSince + _options.GuestsAlone)
                        : new CallView("on", door.Version, [.. door.Live!.People.Values.Select(each => each.View)],
                            said.User is null ? [] : [.. door.Waiting.Where(each => !each.LetIn && MustAsk(door)).Select(each => new CallKnock(each.Id, each.Name))],
                            door.Live.Household ? null : door.Live.AloneSince + _options.GuestsAlone);
                next = door.Next;
            }
            await PatientlyAsync(next, until, cancellationToken);
        }

        static CallView Gone(string state) => new(state, 0, [], []);
    }

    public void Leave(string? ticket)
    {
        var said = Said(ticket);
        lock (_lock)
        {
            if (!_doors.TryGetValue(said.Place, out var door) || door.Known is not { } live || live.Id != said.Call) return;
            live.Left.Add(said.Id);
            if (live.People.Remove(said.Id)) Fewer(door);
        }
    }

    /// <summary>Lets somebody at the door in, or turns them away, which only somebody from the household may.</summary>
    public void Answer(string? ticket, string? id, bool letIn)
    {
        var (_, door) = Host(ticket);
        lock (_lock)
        {
            // Answered by somebody else, or gone.
            if (door.Waiting.FirstOrDefault(each => each.Id == id) is not { } waiting) return;
            if (letIn) waiting.LetIn = true;
            else
            {
                door.Waiting.Remove(waiting);
                door.TurnedAway[waiting.Id] = Now;
            }
            door.Pulse();
        }
    }

    /// <summary>
    /// Takes a guest off, which only somebody from the household may. For the rest of that call guests ask to be let in,
    /// wherever it is, so they don't come straight back by the same link.
    /// </summary>
    public async Task RemoveAsync(string? ticket, string? id, CancellationToken cancellationToken)
    {
        var (live, door) = Host(ticket);
        lock (_lock)
        {
            if (id is null) return;
            if (live.Held.TryGetValue(id, out var held))
            {
                if (held.User is not null) throw new LibraryException("Only guests can be taken off a call.", "invalid");
                live.Ask = true;
                TakeOff(door, live, id);
            }
            // Pressed again because the video server couldn't be asked the first time, it's asked again.
            else if (!_chores.ContainsKey(Removing(live.Id, id))) return;
            Later(Removing(live.Id, id), token => _server.RemoveAsync(live.Id, id, token), Retry);
        }
        await _server.RemoveAsync(live.Id, id, cancellationToken);
        lock (_lock) _chores.Remove(Removing(live.Id, id));
    }

    // For the pages that lead to calls

    public IReadOnlyList<CallNow> Happening()
    {
        lock (_lock)
            return [.. _doors.Values.Where(door => door.Live is { People.Count: > 0 }).OrderBy(door => door.Live!.StartedAt).Select(door =>
                new CallNow(door.Place, door.Live!.StartedAt, [.. door.Live.People.Values.Select(each => each.View)], door.Live.Users.ToHashSet(StringComparer.Ordinal)))];
    }

    /// <summary>How many are on the call at a place, or 0 when there isn't one.</summary>
    public int Count(string place)
    {
        lock (_lock) return _doors.TryGetValue(place, out var door) ? door.Live?.People.Count ?? 0 : 0;
    }

    /// <summary>Who's asking to be let in somewhere.</summary>
    public IReadOnlyList<string> AtTheDoor(string place)
    {
        lock (_lock) return _doors.TryGetValue(place, out var door) ? [.. door.Waiting.Select(each => each.Name)] : [];
    }

    /// <summary>
    /// Has a place as it is now, once it's been given another name or its guests no longer ask. Whoever is waiting at a link
    /// it no longer has is turned away, since having that one isn't having the new one.
    /// </summary>
    public void Update(CallPlace place)
    {
        lock (_lock)
            if (_doors.TryGetValue(place.Key, out var door))
            {
                if (door.Place.Path != place.Path) TurnAway(door);
                door.Place = place;
                door.Pulse();
            }
    }

    /// <summary>Ends the call at a place, for everybody on it, and has nobody waiting for it: the place is gone, or its link is.</summary>
    public void End(string place)
    {
        lock (_lock)
        {
            if (!_doors.TryGetValue(place, out var door)) return;
            TurnAway(door);
            Over(door);
        }
    }

    private void TurnAway(Door door)
    {
        foreach (var waiting in door.Waiting) door.TurnedAway[waiting.Id] = Now;
        door.Waiting.Clear();
    }

    /// <summary>Counts somebody trying an address, so they can't be gone through.</summary>
    private void Knock(IPAddress? address)
    {
        var from = BookingLimits.From(address);
        var times = _knocks.TryGetValue(from, out var known) ? known : _knocks[from] = [];
        times.RemoveAll(at => Now - at >= TimeSpan.FromHours(1));
        if (times.Count >= KnocksAnHour) throw new LibraryException("That’s a lot of tries. Wait a while, then try again.", "too_many_attempts");
        times.Add(Now);
    }

    // Keeping it going

    public void Start() => _sweeping = Task.Run(async () =>
    {
        using var timer = new PeriodicTimer(_options.Every);
        try
        {
            while (await timer.WaitForNextTickAsync(_stopping.Token))
                try { Sweep(); }
                catch (Exception error) { _logger.LogError(error, "Couldn't see to the calls going on"); }
        }
        catch (OperationCanceledException) { }
    });

    /// <summary>
    /// Counts out whoever hasn't been heard from, takes off whoever isn't to be there any more, and ends calls guests have
    /// been alone on for long enough, or whose place is gone.
    /// </summary>
    public void Sweep()
    {
        List<(Door Door, Live Live, CallPlace Place, List<KeyValuePair<string, Holder>> Held)> going;
        lock (_lock) going = [.. _doors.Values.Where(door => door.Known is not null).Select(door => (door, door.Known!, door.Place, door.Known!.Held.ToList()))];
        // Looked up outside the lock, which nobody should have to wait for.
        var seen = going.Select(each => (each.Door, each.Live, Gone: Sure(() => Find is not null && Find(each.Place) is null),
            Off: each.Held.Where(one => Sure(() => !Allowed(each.Place.Key, one.Value.User, one.Value.Guest))).Select(one => one.Key).ToList())).ToList();
        lock (_lock)
        {
            var now = Now;
            foreach (var (door, live, gone, off) in seen)
            {
                foreach (var id in off) PutOff(door.Place.Key, live.Id, id);
                live.GoneSince = gone ? live.GoneSince ?? now : null;
                if (now - live.GoneSince >= Gone && door.Known == live) End(door.Place.Key);
            }
            foreach (var door in _doors.Values.ToList())
            {
                if (door.Waiting.RemoveAll(each => now - each.Seen > _options.Quiet) > 0) door.Pulse();
                foreach (var old in door.TurnedAway.Where(each => now - each.Value > TimeSpan.FromHours(1)).Select(each => each.Key).ToList()) door.TurnedAway.Remove(old);
                if (door.Live is { } live)
                {
                    var quiet = live.People.Values.Where(each => now - each.Seen > _options.Quiet).ToList();
                    foreach (var person in quiet) live.People.Remove(person.Id);
                    // Everybody going quiet at once is this host being out of touch, not the call being over, which goes on without
                    // it. Known again as soon as one of the household gets through, it ends if none does. Guests aren't waited for.
                    if (quiet.Any(each => each.UserId is not null) && live.People.Count == 0) SetAside(door);
                    else if (quiet.Count > 0) Fewer(door);
                    if (door.Live is { Household: false } alone && now - alone.AloneSince >= _options.GuestsAlone) Over(door);
                }
                if (door.Unheard is { } unheard && now - unheard.UnheardSince >= _options.GuestsAlone) Over(door);
                if (door.Known is null && door.Waiting.Count == 0 && door.TurnedAway.Count == 0 && now - door.EndedAt > Again) _doors.Remove(door.Place.Key);
            }
            foreach (var call in _over.Where(each => now - each.Value > TicketLasts).Select(each => each.Key).ToList()) _over.Remove(call);
            foreach (var from in _knocks.Where(each => each.Value.All(at => now - at >= TimeSpan.FromHours(1))).Select(each => each.Key).ToList()) _knocks.Remove(from);
            foreach (var (key, chore) in _chores.ToList())
                if (now >= chore.Until) _chores.Remove(key);
                else if (!chore.Busy && now >= chore.Next) Do(key, chore);
        }
    }

    /// <summary>What can't be found out just now isn't a reason to end anything.</summary>
    private bool Sure(Func<bool> asked)
    {
        try { return asked(); }
        catch (Exception error)
        {
            _logger.LogWarning(error, "Couldn't look up who a call going on is for");
            return false;
        }
    }

    public async Task StopAsync()
    {
        Dispose();
        await _sweeping;
    }

    /// <summary>A host can stop what it runs twice, and once after disposing of it, so either can come again.</summary>
    public void Dispose() => _stopping.Cancel();

    // Under the lock

    /// <summary>The door of a place that has just been looked up, so what it's called, and whether guests ask, is as it is now.</summary>
    private Door DoorTo(CallPlace place)
    {
        var door = DoorAt(place);
        door.Place = place;
        return door;
    }

    private Door DoorAt(CallPlace place) => _doors.TryGetValue(place.Key, out var door) ? door : _doors[place.Key] = new Door(place);

    private static bool MustAsk(Door door) => door.Place.Ask || door.Live?.Ask == true;

    /// <summary>Whether a guest can come in without anybody saying so: never before somebody from the household is on.</summary>
    private static bool MayWalkIn(Door door) => door.Live?.Household == true && !MustAsk(door);

    /// <summary>Whether a call that's been set aside is known to be the household's, rather than only by what a guest's ticket says.</summary>
    private static bool MayComeBack(Door door) => door.Unheard is { Users.Count: > 0 };

    private (Live Live, Person Person, bool Started) Enter(Door door, string name, string? userId, string? guest)
    {
        var started = false;
        if (door.Live is not { } live)
        {
            // One that some of the household were on, and have only been out of touch with, is the one they come back to. One
            // only a guest's ticket speaks of could be yesterday's, and whoever has it is to ask like anybody else.
            if (MayComeBack(door)) live = BringBack(door);
            else
            {
                // One that's set aside is still going at the video server and may be back any moment, so it's one of them.
                if (_doors.Values.Count(each => each.Live is not null || MayComeBack(each)) >= MostCalls) throw Busy();
                started = Now - door.EndedAt > Again;
                if (door.Unheard is not null) Over(door);
                live = door.Live = new Live(NewId(16), NewId(32), Now);
            }
        }
        if (live.People.Count >= MostPeople) throw Full();
        var person = new Person(NewId(8), name, userId, guest) { Seen = Now };
        Add(door, live, person);
        return (live, person, started);
    }

    private void Add(Door door, Live live, Person person)
    {
        live.People[person.Id] = person;
        live.Held[person.Id] = new Holder(person.UserId, person.Guest);
        if (person.UserId is not null) live.Users.Add(person.UserId);
        More(live);
        door.Pulse();
        Tell(door);
    }

    /// <summary>
    /// Where a page's ticket stands: null when they're on the call, <see cref="Unheard"/> when it's known only by what guests
    /// say, or why they aren't on it.
    /// </summary>
    /// <param name="place">Where it is, or null when that's gone.</param>
    /// <param name="back">Whether they mean to be on it, though they've said they left.</param>
    private string? Standing(CallTicket said, CallPlace? place, out Door? door, bool back = false)
    {
        door = null;
        if (place is null || _over.ContainsKey(said.Call)) return "over";
        door = DoorAt(place);
        if (KnownBy(door, said) is not { } live) return "over";
        if (live.Removed.Contains(said.Id)) return "removed";
        if (live.Left.Contains(said.Id))
        {
            if (!back) return "left";
            live.Left.Remove(said.Id);
        }
        if (door.Live is null)
        {
            live.Held[said.Id] = new Holder(said.User, said.Guest);
            // Only the household can have a call go on: a guest's ticket is good for a day, and the call may not have been.
            if (said.User is null) return Unheard;
            BringBack(door);
        }
        if (!live.People.ContainsKey(said.Id)) Add(door, live, new Person(said.Id, said.Name, said.User, said.Guest));
        live.People[said.Id].Seen = Now;
        return null;
    }

    /// <summary>The call a ticket is to, if it's the one here. After a restart nothing is known but what the tickets say, and the latest call is right.</summary>
    private Live? KnownBy(Door door, CallTicket said)
    {
        var live = door.Known;
        if (live?.Id == said.Call) return live;
        if (live is not null)
        {
            if (said.Began <= live.StartedAt || (door.Live is not null && said.User is null)) return null;
            Over(door);
        }
        return door.Unheard = new Live(said.Call, said.Key, said.Began) { UnheardSince = Now };
    }

    private static void More(Live live) => live.AloneSince = live.Household ? null : live.AloneSince;

    private void Fewer(Door door)
    {
        if (door.Live is not { } live) return;
        if (live.People.Count == 0)
        {
            Over(door);
            return;
        }
        if (!live.Household) live.AloneSince ??= Now;
        door.Pulse();
        Tell(door);
    }

    /// <summary>Keeps what's known of a call nobody has been heard from on, until one of the household is or it's been too long.</summary>
    private void SetAside(Door door)
    {
        door.Live!.UnheardSince = Now;
        (door.Live, door.Unheard, door.EndedAt) = (null, door.Live, Now);
        door.Pulse();
        Tell(door);
    }

    private static Live BringBack(Door door)
    {
        var live = door.Unheard!;
        live.UnheardSince = null;
        (door.Live, door.Unheard) = (live, null);
        return live;
    }

    private void Over(Door door)
    {
        if (door.Known is { } live)
        {
            _over[live.Id] = Now;
            (door.Live, door.Unheard, door.EndedAt) = (null, null, Now);
            // Whoever is still connected, having closed nothing, is let go of too. And once more when no pass to it is any good,
            // since the video server makes a call again for whoever comes with one.
            Later(Ending(live.Id), token => _server.EndAsync(live.Id, token), TimeSpan.Zero);
            Later(Ending(live.Id) + " again", token => _server.EndAsync(live.Id, token), PassesOut);
            Tell(door);
        }
        door.Pulse();
    }

    /// <summary>Takes somebody off who isn't to be on it any more, here and at the video server, whether or not it's a call this host knows.</summary>
    private void PutOff(string place, string call, string id)
    {
        if (_doors.TryGetValue(place, out var door) && door.Known is { } live && live.Id == call) TakeOff(door, live, id);
        if (!_over.ContainsKey(call)) Later(Removing(call, id), token => _server.RemoveAsync(call, id, token), TimeSpan.Zero);
    }

    private void TakeOff(Door door, Live live, string id)
    {
        live.Removed.Add(id);
        live.Held.Remove(id);
        if (live.People.Remove(id)) Fewer(door);
    }

    // What the video server is asked to do, until it has

    private static string Ending(string call) => $"end {call}";
    private static string Removing(string call, string id) => $"remove {call} {id}";

    private void Later(string key, Func<CancellationToken, Task> what, TimeSpan after)
    {
        var chore = _chores[key] = new Chore(what, Now + GiveUpAfter) { Next = Now + after };
        if (after <= TimeSpan.Zero) Do(key, chore);
    }

    private void Do(string key, Chore chore)
    {
        chore.Busy = true;
        _ = Task.Run(async () =>
        {
            var done = false;
            try
            {
                await chore.What(CancellationToken.None);
                done = true;
            }
            catch (Exception error) when (error is LibraryException or HttpRequestException or OperationCanceledException)
            {
                _logger.LogWarning(error, "The video server couldn't be asked to end a call or take somebody off it, and will be again");
            }
            lock (_lock)
            {
                (chore.Busy, chore.Next) = (false, Now + Retry);
                if (done && _chores.TryGetValue(key, out var still) && still == chore) _chores.Remove(key);
            }
        });
    }

    /// <summary>Outside the lock, and never holding up whoever it was.</summary>
    private void Tell(Door door)
    {
        if (Changed is { } changed) _ = Task.Run(() =>
        {
            try { changed(door.Place.Key); }
            catch (Exception error) { _logger.LogWarning(error, "Somebody couldn't be told who's on a call"); }
        });
    }

    // Between the two

    /// <param name="started">Whether they started it, or null for somebody who's on it already.</param>
    private async Task<CallAnswer> LetInAsync(CallPlace place, Live live, Person person, bool? started, CancellationToken cancellationToken)
    {
        CallPass pass;
        try { pass = await _server.PassAsync(live.Id, person.Id, cancellationToken); }
        catch
        {
            // They aren't on it after all, and if it was only ever them, there's no call.
            lock (_lock)
                if (started is not null && _doors.TryGetValue(place.Key, out var door) && door.Live == live && live.People.Remove(person.Id))
                {
                    live.Held.Remove(person.Id);
                    if (live.People.Count > 0) Fewer(door);
                    else if (live.Held.Count > 0) SetAside(door);
                    else
                    {
                        (door.Live, door.EndedAt) = (null, started == true ? DateTimeOffset.MinValue : Now);
                        door.Pulse();
                        Tell(door);
                    }
                }
            throw;
        }
        lock (_lock)
        {
            // It can have ended, or they can have been taken off it, while the pass was on its way.
            var over = _over.ContainsKey(live.Id);
            if (over) Later(Ending(live.Id), token => _server.EndAsync(live.Id, token), TimeSpan.Zero);
            else if (live.Removed.Contains(person.Id)) Later(Removing(live.Id, person.Id), token => _server.RemoveAsync(live.Id, person.Id, token), TimeSpan.Zero);
            if (over || live.Removed.Contains(person.Id)) throw IsOver();
        }
        var ticket = Seal(new CallTicket(place.Key, place.Title, place.Path, place.Ask, place.OwnerId, live.Id, live.Key, live.StartedAt, person.Id, person.Name, person.UserId, person.Guest, Now), TicketContext);
        return new CallAnswer("in", ticket, person.Id, pass.Url, pass.Pass, live.Key) { Started = started == true };
    }

    private static string StateOf(Door door) => door.Live?.Household == true ? "asking" : "early";

    private CallAnswer Wait(Door door, Waiting waiting) =>
        new(StateOf(door), Seal(new WaitTicket(door.Place.Key, waiting.Id, waiting.Name, waiting.Guest, waiting.From, StateOf(door), Now), WaitContext));

    private async Task PatientlyAsync(Task next, DateTimeOffset until, CancellationToken cancellationToken)
    {
        var left = until - Now;
        if (left <= TimeSpan.Zero) return;
        // Looked at again now and then whatever happens, so nobody is counted out while their page is waiting on this.
        try { await next.WaitAsync(left < TimeSpan.FromSeconds(5) ? left : TimeSpan.FromSeconds(5), _options.Clock, cancellationToken); }
        catch (TimeoutException) { }
    }

    private bool Allowed(string place, string? user, string? guest) => (user is null || _users.Find(user) is { IsActive: true })
        && ((user ?? guest) is not { } who || Belongs?.Invoke(place, who) != false);

    /// <summary>The call a page is on, for something only the household may do.</summary>
    private (Live Live, Door Door) Host(string? ticket)
    {
        var said = Said(ticket);
        if (said.User is null || !Allowed(said.Place, said.User, said.Guest)) throw new LibraryException("Only somebody from here can do that.", "forbidden");
        var place = PlaceOf(said);
        lock (_lock) return Standing(said, place, out var door) is null ? (door!.Live!, door) : throw IsOver();
    }

    // Tickets. Sealed under host.key, so they say what this host said, to nobody but this host.

    private sealed record CallTicket(string Place, string Title, string Path, bool Ask, string? Owner, string Call, string Key, DateTimeOffset Began,
        string Id, string Name, string? User, string? Guest, DateTimeOffset Made) : IMade;

    private sealed record WaitTicket(string Place, string Id, string Name, string? Guest, string From, string State, DateTimeOffset Made) : IMade;

    private interface IMade { DateTimeOffset Made { get; } }

    private string Seal<T>(T said, string context) => Base64Url.EncodeToString(_protector.Seal(JsonSerializer.Serialize(said), context));

    private T? Open<T>(string? ticket, string context) where T : class, IMade
    {
        if (ticket is not { Length: > 0 and < 4096 } || !Base64Url.IsValid(ticket)) return null;
        return _protector.Open(Base64Url.DecodeFromChars(ticket), context) is { } said && JsonSerializer.Deserialize<T>(said) is { } read
            && Now - read.Made < TicketLasts ? read : null;
    }

    private CallTicket Said(string? ticket) => Open<CallTicket>(ticket, TicketContext) ?? throw Lost();

    /// <summary>
    /// Where a ticket's call is, or null when that's gone. A ticket has it as it was, so a call this host doesn't know, as after
    /// a restart, has its place looked up again.
    /// </summary>
    private CallPlace? PlaceOf(CallTicket said)
    {
        lock (_lock)
            if (_doors.TryGetValue(said.Place, out var door) && door.Known?.Id == said.Call) return door.Place;
        var was = new CallPlace(said.Place, said.Title, said.Path, said.Ask, said.Owner);
        return Find is null ? was : Find(was);
    }

    public static string Name(string? name)
    {
        var said = BookingService.Line(name);
        return said.Length is > 0 and <= LongestName ? said
            : throw new LibraryException(said.Length == 0 ? "Say who you are." : $"Use a name of at most {LongestName} characters.", "invalid");
    }

    internal static LibraryException Full() => new($"This call is full. It takes {MostPeople} people.", "conflict");
    internal static LibraryException Busy() => new($"There are already {MostCalls} calls going on here. Try again when one is over.", "conflict");
    private static LibraryException IsOver() => new("That call is over.", "not_found");
    private static LibraryException Lost() => new("Reload the page and try again.", "not_found");

    private static string NewId(int bytes) => RandomNumberGenerator.GetHexString(bytes * 2, lowercase: true);

    private sealed class Person(string id, string name, string? userId, string? guest)
    {
        public string? Guest => guest;
        public string Id => id;
        public string Name => name;
        public string? UserId => userId;
        public DateTimeOffset Seen { get; set; }
        public CallPerson View => new(id, name, userId is null);
    }

    private sealed class Waiting(string id, string name, string? guest, string from)
    {
        public string From => from;
        public string? Guest => guest;
        public string Id => id;
        public string Name => name;
        public bool LetIn { get; set; }
        public DateTimeOffset Seen { get; set; }
    }

    private sealed class Live(string id, string key, DateTimeOffset startedAt)
    {
        public string Id => id;
        public string Key => key;
        public DateTimeOffset StartedAt => startedAt;
        public Dictionary<string, Person> People { get; } = new(StringComparer.Ordinal);
        /// <summary>Everybody with a way in, heard from or not, who the video server could still have on it.</summary>
        public Dictionary<string, Holder> Held { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Users { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Removed { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Left { get; } = new(StringComparer.Ordinal);
        /// <summary>Whether guests ask to be let in from now on, whatever the place says.</summary>
        public bool Ask { get; set; }
        public DateTimeOffset? AloneSince { get; set; }
        /// <summary>Since when none of the household has been heard from, on one that's been set aside.</summary>
        public DateTimeOffset? UnheardSince { get; set; }
        /// <summary>Since when its place hasn't been there.</summary>
        public DateTimeOffset? GoneSince { get; set; }
        public bool Household => People.Values.Any(each => each.UserId is not null);
    }

    private sealed record Holder(string? User, string? Guest);

    private sealed class Chore(Func<CancellationToken, Task> what, DateTimeOffset until)
    {
        public Func<CancellationToken, Task> What => what;
        public DateTimeOffset Until => until;
        public DateTimeOffset Next { get; set; }
        public bool Busy { get; set; }
    }

    /// <summary>Somewhere a call can be, with the call if there is one, and who's waiting.</summary>
    private sealed class Door(CallPlace place)
    {
        private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CallPlace Place { get; set; } = place;
        public Live? Live { get; set; }
        /// <summary>One that may be going on, though none of the household has been heard from. Never there as well as the other.</summary>
        public Live? Unheard { get; set; }
        public Live? Known => Live ?? Unheard;
        public DateTimeOffset EndedAt { get; set; } = DateTimeOffset.MinValue;
        public List<Waiting> Waiting { get; } = [];
        public Dictionary<string, DateTimeOffset> TurnedAway { get; } = new(StringComparer.Ordinal);
        /// <summary>Never the same twice, whichever start of this host it is, so a page that asks after a restart is answered.</summary>
        public long Version { get; private set; } = RandomNumberGenerator.GetInt32(1, int.MaxValue);
        public Task Next => _next.Task;

        public void Pulse()
        {
            Version++;
            var done = _next;
            _next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            done.TrySetResult();
        }
    }
}
