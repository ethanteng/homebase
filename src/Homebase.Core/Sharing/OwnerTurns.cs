using System.Collections.Concurrent;

namespace Homebase.Core.Sharing;

/// <summary>
/// One account's turn at a time: for changing who has what of theirs, and for putting in their folder what somebody else
/// sent, so that nothing's put there for somebody who stopped having it a moment before. It's given back by whoever took it,
/// on the same thread, so nothing is waited for meanwhile.
/// </summary>
internal sealed class OwnerTurns
{
    private readonly ConcurrentDictionary<string, object> _owners = new(StringComparer.Ordinal);

    public IDisposable Take(string ownerId)
    {
        var gate = _owners.GetOrAdd(ownerId, _ => new object());
        Monitor.Enter(gate);
        return new Turn(gate);
    }

    private sealed class Turn(object gate) : IDisposable
    {
        public void Dispose() => Monitor.Exit(gate);
    }
}
