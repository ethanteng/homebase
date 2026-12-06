namespace Homebase.Core.Chat;

/// <summary>
/// Attachments' files, deleted with their messages and channels, held back while a backup is being taken. A backup
/// copies <c>chat.db</c> first and reads the attachments after, so a file deleted in between would be missing from a
/// backup whose database still has its message: a host rebuilt from it would show an attachment that isn't there.
/// While anything holds this, files to delete wait, and they're deleted once the last hold is let go.
/// </summary>
public sealed class ChatDeletions
{
    private readonly object _lock = new();
    private readonly List<string> _waiting = [];
    private int _holds;

    /// <summary>Holds deletions back until what's given back is disposed.</summary>
    public IDisposable Hold()
    {
        lock (_lock) _holds++;
        return new Release(this);
    }

    /// <summary>Deletes these files now, or as soon as nothing holds deletions back.</summary>
    public void Delete(IEnumerable<string> paths)
    {
        List<string> now;
        lock (_lock)
        {
            if (_holds > 0)
            {
                _waiting.AddRange(paths);
                return;
            }
            now = [.. paths];
        }
        Remove(now);
    }

    private void Released()
    {
        List<string> now;
        lock (_lock)
        {
            _holds--;
            if (_holds > 0 || _waiting.Count == 0) return;
            now = [.. _waiting];
            _waiting.Clear();
        }
        Remove(now);
    }

    private static void Remove(IEnumerable<string> paths)
    {
        foreach (var path in paths)
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private sealed class Release(ChatDeletions owner) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) owner.Released();
        }
    }
}
