using System.IO.Compression;

namespace Homebase.Core;

/// <summary>
/// What sharing by link needs from one account's files: which of them can be shared, what each is
/// now, and a folder of them as one zip. Everything goes through the same path policy as browsing,
/// so a link can only ever lead to what its owner could open themselves.
/// </summary>
public sealed partial class LibraryService
{
    /// <summary>
    /// The files and folders a request names, as they're kept for a link: each one there, inside My
    /// files and not the whole of it, and something inside another of them left out, since the other
    /// already shares it.
    /// </summary>
    public IReadOnlyList<string> ShareablePaths(IReadOnlyList<string>? paths) =>
        Items(paths).Select(item => item.Relative).ToArray();

    /// <summary>
    /// Where one file or folder a request names is: there, inside My files, and not the whole of it. Spelled as the drive
    /// has it and so as browsing lists it, since a drive that ignores capitals finds it however they were sent.
    /// </summary>
    public string PathOf(string? path) => Items(path is null ? null : [path]).Single().Relative;

    /// <summary>What's at each of these paths, by its name as the drive has it, leaving out any with nothing there.</summary>
    public IReadOnlyList<LibraryEntry> FindSpelled(IEnumerable<string> paths) => FindSpelled(paths, CancellationToken.None).ToArray();

    /// <summary>Finds spelled paths lazily, so callers looking for a limited number can stop early.</summary>
    public IEnumerable<LibraryEntry> FindSpelled(IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        var listed = new Dictionary<string, FolderNames>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Find(path) is null) continue;
            LibraryEntry? entry;
            try { entry = Find(Relative(SpelledPath(PathPolicy.Resolve(root, path), listed))); }
            // Gone since, or it can't be looked at just now.
            catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException) { continue; }
            if (entry is not null) yield return entry;
        }
    }

    /// <param name="listed">Folders looked in already for the same request, which can name thousands of things in one.</param>
    private string SpelledPath(string fullPath, Dictionary<string, FolderNames>? listed = null)
    {
        // The added drive may tell capitals apart where the main one doesn't, or the other way round. Its folder's own name
        // is as Uncloud gave it already.
        var drive = DriveOf(fullPath);
        if (PathPolicy.NamesAt(drive?.Target ?? root) == StringComparison.Ordinal) return fullPath;
        listed ??= new Dictionary<string, FolderNames>(StringComparer.Ordinal);
        var at = drive?.Link ?? root;
        foreach (var part in (fullPath == at ? "" : Path.GetRelativePath(at, fullPath)).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!listed.TryGetValue(at, out var names)) listed.Add(at, names = new FolderNames(at));
            at = Path.Combine(at, names.Spelled(part)
                ?? throw new LibraryException("That file or folder is no longer here. Refresh and try again.", "not_found"));
        }
        return at;
    }

    /// <summary>What everything in a folder is called, for finding one by a name spelled another way.</summary>
    private sealed class FolderNames
    {
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _loosely = new(StringComparer.OrdinalIgnoreCase);

        public FolderNames(string folder)
        {
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Children))
            {
                _names.Add(entry.Name);
                _loosely.TryAdd(Normalized(entry.Name), entry.Name);
            }
        }

        public string? Spelled(string name) => _names.Contains(name) ? name : _loosely.GetValueOrDefault(Normalized(name));
    }

    /// <summary>What is at this path in My files now, or null when nothing is, or nothing may be.</summary>
    public LibraryEntry? Find(string path)
    {
        try
        {
            return FindAvailable(path);
        }
        catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>What is at a path, distinguishing an absent item from a drive or file that cannot be checked.</summary>
    internal LibraryEntry? FindAvailable(string path)
    {
        PathPolicy.Resolve(root, "");
        try
        {
            var fullPath = PathPolicy.Resolve(root, path);
            var relative = Relative(fullPath);
            if (relative.Length == 0) return null;
            // The Exists methods hide access and I/O failures as well as missing files.
            var attributes = File.GetAttributes(fullPath);
            var drive = DriveOf(fullPath);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) && drive?.Link != fullPath) return null;
            if (attributes.HasFlag(FileAttributes.Directory))
                return new LibraryEntry(Path.GetFileName(fullPath), relative, true, null, Directory.GetLastWriteTimeUtc(fullPath))
                {
                    DriveConnected = drive?.Link == fullPath ? drive.Connected : null
                };
            var file = new FileInfo(fullPath);
            return new LibraryEntry(file.Name, relative, false, file.Length, file.LastWriteTimeUtc);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException
            || error is LibraryException { Code: "invalid_path" })
        {
            // Nor is anything when the added drive went away during the lookup, which isn't the same as its not being there.
            if (DriveFolders.At(root) is { } added && added.HoldsRelative(path)) added.Require();
            // Missing items and paths that cannot be shared (including symbolic links) are not present.
            return null;
        }
        finally
        {
            // If the drive went away during the lookup, its contents are unknown.
            PathPolicy.Resolve(root, "");
        }
    }

    /// <summary>
    /// What is at each of these now, leaving out any with nothing there, and any that can't be read, which mustn't hide the
    /// rest. A drive that isn't connected, or goes while they're being looked for, is said to be, rather than everything on
    /// it seeming to have gone.
    /// </summary>
    public IReadOnlyList<LibraryEntry> FindAll(IEnumerable<string> paths)
    {
        PathPolicy.Resolve(root, "");
        var entries = paths.Select(Find).OfType<LibraryEntry>().ToArray();
        PathPolicy.Resolve(root, "");
        return entries;
    }

    // What's already squeezed gains nothing from being squeezed again, and a slow host has better things to do.
    private static readonly HashSet<string> Compressed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".heic", ".heif", ".mp4", ".m4v", ".mov",
        ".webm", ".mkv", ".avi", ".mp3", ".m4a", ".aac", ".ogg", ".opus", ".flac", ".zip", ".gz", ".7z",
        ".rar", ".bz2", ".xz", ".dmg", ".pdf", ".docx", ".xlsx", ".pptx", ".pages", ".numbers", ".key"
    };

    /// <summary>
    /// Writes these as one zip, each under its name: a file as itself, a folder with everything in it.
    /// What browsing leaves out — hidden entries and links — is left out here too. The zip is written as
    /// it's read, so nothing is gathered on the drive first, however big it is. A file that can't be
    /// opened is left out rather than ending the rest. One that fails once reading it has begun ends the
    /// zip, which the browser reports as a download that failed: part of it is already on its way, and
    /// carrying on would put a file in the zip cut short as though it were whole.
    /// </summary>
    /// <param name="items">Under what name each goes in the zip, and where it is in My files.</param>
    public async Task ZipAsync(IReadOnlyList<(string Name, string Path)> items, Stream output, CancellationToken cancellationToken)
    {
        var resolved = items.Select(item => (item.Name, FullPath: PathPolicy.Resolve(root, item.Path))).ToArray();
        var deferred = new DeferredWrites(output);
        await using (var zip = await ZipArchive.CreateAsync(deferred, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken))
        {
            foreach (var (name, fullPath) in resolved)
            {
                if (Directory.Exists(fullPath)) await AddFolderAsync(zip, new DirectoryInfo(fullPath), name, cancellationToken);
                else if (File.Exists(fullPath)) await AddFileAsync(zip, new FileInfo(fullPath), name, cancellationToken);
            }
        }
        // The zip's own directory, at the end, is among what it writes without waiting.
        await deferred.FlushAsync(cancellationToken);
    }

    /// <summary>
    /// A zip being written to somebody's browser. ZipArchive still writes a few small things without
    /// waiting — each file's sizes after it, and the directory at the end — and a web server won't let
    /// anything block on the network, so those are held here and sent ahead of the next write that
    /// can wait. The files themselves are written by waiting, so only those few bytes are ever held.
    /// </summary>
    private sealed class DeferredWrites(Stream inner) : Stream
    {
        private readonly MemoryStream _held = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => _held.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _held.Write(buffer);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await SendHeldAsync(cancellationToken);
            await inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await SendHeldAsync(cancellationToken);
            await inner.FlushAsync(cancellationToken);
        }

        // Nothing can be sent without waiting, so it's kept for the next FlushAsync.
        public override void Flush() { }

        private async Task SendHeldAsync(CancellationToken cancellationToken)
        {
            if (_held.Length == 0) return;
            await inner.WriteAsync(_held.GetBuffer().AsMemory(0, (int)_held.Length), cancellationToken);
            _held.SetLength(0);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static async Task AddFolderAsync(ZipArchive zip, DirectoryInfo folder, string name, CancellationToken cancellationToken)
    {
        var any = false;
        foreach (var entry in folder.EnumerateFileSystemInfos("*", Countable).OrderBy(entry => entry.Name, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Unseen(entry)) continue;
            any = true;
            if (entry is DirectoryInfo inner) await AddFolderAsync(zip, inner, $"{name}/{inner.Name}", cancellationToken);
            else await AddFileAsync(zip, (FileInfo)entry, $"{name}/{entry.Name}", cancellationToken);
        }
        // An empty folder is still something that was shared.
        if (!any) zip.CreateEntry($"{name}/").LastWriteTime = ZipTime(folder.LastWriteTimeUtc);
    }

    private static async Task AddFileAsync(ZipArchive zip, FileInfo file, string name, CancellationToken cancellationToken)
    {
        FileStream source;
        try
        {
            source = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return;
        }
        await using (source)
        {
            var entry = zip.CreateEntry(name,
                Compressed.Contains(file.Extension) ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
            entry.LastWriteTime = ZipTime(file.LastWriteTimeUtc);
            await using var into = await entry.OpenAsync(cancellationToken);
            await source.CopyToAsync(into, cancellationToken);
        }
    }

    /// <summary>A zip can only say dates from 1980 to 2107.</summary>
    private static DateTimeOffset ZipTime(DateTime utc)
    {
        var earliest = new DateTime(1980, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var latest = new DateTime(2107, 12, 30, 0, 0, 0, DateTimeKind.Utc);
        return new DateTimeOffset(utc < earliest ? earliest : utc > latest ? latest : utc);
    }
}
