using System.Collections.Concurrent;
using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Sharing;

/// <summary>A move to another drive that's under way, that failed, or that has only just finished.</summary>
/// <param name="Paths">What's moving, as it was asked for. It's where it was until all of it has moved.</param>
/// <param name="To">What the folder it's going to is called.</param>
/// <param name="Error">Why it stopped, once it has. It's all still where it was, but for what had moved already.</param>
/// <param name="Finished">Whether all of it is there now. One that's no longer listed may have been stopped, or cut off.</param>
public sealed record FileMove(string Id, IReadOnlyList<string> Paths, string Destination, string To, long Done, long Total, string? Error, bool Finished);

/// <summary>
/// Moves from one drive to the other (docs/technical.md, An added drive), which go on without the page that asked for them.
/// Kept only while Uncloud runs: one that's cut off has changed nothing, and its copy is cleared away.
/// </summary>
public sealed class FileMoves(PeopleFiles people, ILogger<FileMoves> logger) : IDisposable
{
    private sealed record Moving(string Id, IReadOnlyList<string> Paths, string Destination, string To, MoveProgress Progress, CancellationTokenSource Stop)
    {
        public volatile string? Error;
        // When it finished, by the clock that only goes forward, or 0.
        public long Finished;
        public bool Running => Error is null && Finished == 0;
        public Task Done = Task.CompletedTask;
    }

    // Long enough for a page that's open to hear of it.
    private static readonly TimeSpan Said = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, List<Moving>> _byPerson = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _closing = new();

    /// <summary>What a person has moving, and what of it failed since they last said they'd seen that.</summary>
    public IReadOnlyList<FileMove> List(string personId)
    {
        if (!_byPerson.TryGetValue(personId, out var moves)) return [];
        lock (moves)
        {
            moves.RemoveAll(move => move.Finished != 0 && Environment.TickCount64 - move.Finished > Said.TotalMilliseconds);
            return moves.Select(Shown).ToArray();
        }
    }

    /// <summary>Starts one, having checked it isn't refused for anything that can be told now.</summary>
    public FileMove Start(UserAccount person, IReadOnlyList<string> paths, string? destination)
    {
        var moves = _byPerson.GetOrAdd(person.Id, _ => []);
        var to = destination?.Trim('/') ?? "";
        lock (moves)
        {
            foreach (var other in moves.Where(move => move.Running))
                if (paths.FirstOrDefault(path => other.Paths.Any(one => Within(path.Trim('/'), one) || Within(one, path.Trim('/')))) is { } twice)
                    throw new LibraryException($"“{twice[(twice.TrimEnd('/').LastIndexOf('/') + 1)..]}” is being moved already.", "busy");
            var moving = new Moving(Guid.NewGuid().ToString("N"), paths.Select(path => path.Trim('/')).ToArray(), to,
                to.Length == 0 ? "My files" : to[(to.LastIndexOf('/') + 1)..], new MoveProgress(), CancellationTokenSource.CreateLinkedTokenSource(_closing.Token));
            moves.Add(moving);
            moving.Done = Task.Run(() => RunAsync(person, moves, moving), CancellationToken.None);
            return Shown(moving);
        }
    }

    /// <summary>Stops one that's under way, leaving what hasn't moved where it was, or lets go of one that failed.</summary>
    public async Task StopAsync(string personId, string id)
    {
        if (!_byPerson.TryGetValue(personId, out var moves)) return;
        Moving? moving;
        lock (moves) moving = moves.FirstOrDefault(move => move.Id == id);
        if (moving is null) return;
        try { moving.Stop.Cancel(); }
        catch (ObjectDisposedException) { }
        await moving.Done;
        // One that was there before it could be stopped is still said to be.
        lock (moves) if (moving.Finished == 0) moves.Remove(moving);
    }

    private async Task RunAsync(UserAccount person, List<Moving> moves, Moving moving)
    {
        try
        {
            await people.For(person).MoveAsync(moving.Paths, moving.Destination, moving.Stop.Token, moving.Progress);
            lock (moves) moving.Finished = Math.Max(1, Environment.TickCount64);
        }
        catch (OperationCanceledException) { lock (moves) moves.Remove(moving); }
        catch (LibraryException error) { moving.Error = error.Message; }
        catch (Exception error)
        {
            logger.LogWarning(error, "Couldn’t move something to another drive");
            moving.Error = error is IOException or UnauthorizedAccessException
                ? "That couldn’t be moved. Check that the drive is connected, then try again." : "That couldn’t be moved. Try again.";
        }
        finally { moving.Stop.Dispose(); }
    }

    private static FileMove Shown(Moving moving) =>
        new(moving.Id, moving.Paths, moving.Destination, moving.To, moving.Progress.Done, moving.Progress.Total, moving.Error, moving.Finished != 0);

    private static bool Within(string path, string folder) => path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal);

    public void Dispose()
    {
        try { _closing.Cancel(); }
        catch (ObjectDisposedException) { return; }
        // What's half copied is taken away as each stops, if there's time.
        Task.WhenAll(_byPerson.Values.SelectMany(moves => { lock (moves) return moves.Select(move => move.Done).ToArray(); })).Wait(TimeSpan.FromSeconds(10));
        _closing.Dispose();
    }
}
