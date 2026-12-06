namespace Homebase.Core.Providers;

/// <summary>
/// One file or folder as the place it came from describes it. <paramref name="Path"/> is how that
/// place addresses the entry and is the key an import is recorded under; <paramref name="Rev"/> is
/// whatever the place uses to say "these contents changed". <paramref name="Detail"/> is anything
/// the place has to say about it that a size doesn't — how many notes are in a notebook, say.
/// <paramref name="Refreshable"/> marks a file the place makes itself from what it holds, such as
/// an album's page, which is brought again when what it's made from changes — in place of the copy
/// Uncloud wrote, and only while that copy is still exactly what Uncloud wrote.
/// </summary>
public sealed record SourceEntry(
    string Id,
    string Name,
    string Path,
    string DisplayPath,
    bool IsFolder,
    long? Size,
    string? Rev,
    DateTimeOffset? Modified,
    string? Detail = null,
    bool Refreshable = false);

/// <summary>
/// Somewhere files can be brought home from. The import engine knows only this much, so an online
/// account and a folder on the host's own disk go through exactly the same walk, room check,
/// download, and log.
///
/// Every path an implementation is handed came from one of its own listings, and an implementation
/// is responsible for refusing anything that reaches outside the place it stands for.
/// </summary>
public interface IImportSource
{
    /// <summary>What imports from here are recorded under, and so what "already home" means.</summary>
    string ProviderId { get; }

    /// <summary>The folder at the top of the library that files from here land in, such as Dropbox.</summary>
    string DestinationPrefix { get; }

    Task<SourceEntry> GetMetadataAsync(string path, CancellationToken cancellationToken);
    Task<IReadOnlyList<SourceEntry>> ListFolderAsync(string path, CancellationToken cancellationToken);
    Task<Stream> OpenAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Whether what arrives from here should carry the date the place gives each file. An export is
    /// read long after its files were made, and the day of the export is no use to anybody looking
    /// for last summer's photos.
    /// </summary>
    bool KeepsDates => false;

    /// <summary>
    /// Told when some of what the log says arrived from here has been forgotten, so anything this
    /// worked out from the log and kept — the names things landed under, say — is worked out again.
    /// </summary>
    void Forgot()
    {
    }

    /// <summary>
    /// What a folder here holds, counted the way an import collects it: every file beneath it,
    /// hidden ones left out. This walks the tree a folder at a time, which is right for a folder on
    /// this computer; a place that can list a whole tree in one go should do that instead.
    /// </summary>
    async Task<FolderSize> SizeAsync(string path, CancellationToken cancellationToken)
    {
        long bytes = 0;
        var files = 0;
        var folders = new Queue<string>([path]);
        while (folders.TryDequeue(out var folder))
            foreach (var child in await ListFolderAsync(folder, cancellationToken))
            {
                if (child.Name.StartsWith('.')) continue;
                if (child.IsFolder) folders.Enqueue(child.Path);
                else
                {
                    bytes += child.Size ?? 0;
                    files++;
                }
            }
        return new FolderSize(bytes, files);
    }
}
