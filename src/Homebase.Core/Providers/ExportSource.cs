using System.Collections.Concurrent;
using System.Globalization;

namespace Homebase.Core.Providers;

/// <summary>One zip that has been added to an export's folder, and what it holds.</summary>
/// <param name="Problem">Why it can't be read as a zip at all, or null when it can.</param>
public sealed record ExportZip(string File, string FileName, IReadOnlyList<ZipItem> Items, int Unreadable, string? Problem);

/// <summary>
/// One file an export brings home. <paramref name="Key"/> is which file it is, the same however the
/// export was split into parts and in every export of the same account, so a file is never brought
/// twice; <paramref name="Folder"/> and <paramref name="Name"/> are where it would like to go, which
/// is only settled once every other file has a name too.
/// </summary>
/// <param name="Date">
/// When it was taken or last changed, for the file to carry once it's home, or null when nothing in
/// the export says.
/// </param>
public sealed record ExportFile(string Key, string Folder, string Name, ExportZip Zip, ZipItem Item, DateTimeOffset? Date)
{
    /// <summary>
    /// How it's made over on its way home, for a page whose links name other files by where they
    /// were in the export rather than where they land; null when it arrives exactly as it is.
    /// </summary>
    public ExportRewrite? Rewrite { get; init; }
}

/// <summary>
/// Makes a file over on its way home: a page whose links have to follow the files they point at to
/// where those landed. <paramref name="Apply"/> is given the file as it is in the zip, the folder it
/// lands in, and where any other file lands, by its key — or null for a key that isn't anywhere.
/// </summary>
/// <param name="MostAdded">
/// The most it can grow by, so the room it takes isn't counted short of what arrives: what's put at
/// its top, and an allowance for any link that gets longer.
/// </param>
/// <param name="Largest">Files bigger than this are brought as they are, not read whole to be made over.</param>
public sealed record ExportRewrite(
    int MostAdded,
    Func<byte[], string, Func<string, string?>, byte[]> Apply,
    long Largest = 64L << 20);

/// <summary>
/// An album, by the keys of the photos and videos in it. Photos arrive once each, in the folder for
/// the year they were taken, so an album becomes a page that shows its photos where they are rather
/// than a second copy of every one of them.
/// </summary>
public sealed record ExportAlbum(string Key, string Name, IReadOnlyList<string> Files);

/// <summary>What one kind of export makes of the zips added to its folder.</summary>
/// <param name="Details">What to say about each folder at the top, such as how many photos are in it.</param>
/// <param name="Notes">
/// Zips to mention by name, with what to say: ones that aren't this kind of export, parts that are
/// missing, and ones with files in them that can't be read.
/// </param>
public sealed record ExportReading(
    IReadOnlyList<ExportFile> Files,
    IReadOnlyDictionary<string, string> Details,
    IReadOnlyDictionary<string, string> Notes,
    IReadOnlyList<ExportAlbum>? Albums = null);

/// <summary>How one service lays out the zips it exports, and so where everything in them belongs.</summary>
public interface IExportLayout
{
    /// <summary>What imports from it are recorded under.</summary>
    string ProviderId { get; }

    /// <summary>The folder in My files its zips are added to, and what's in them goes into.</summary>
    string FolderName { get; }

    /// <summary>
    /// Whether a zip at the very top of one of its zips is a part of the export rather than a file in
    /// it, as when a whole Notion workspace comes as one zip holding another. Such a zip is packed
    /// too tightly to read in place, so it is unpacked once, out of sight, and read from there.
    /// </summary>
    bool OpensZipsInside => false;

    /// <summary>
    /// Works out what the zips hold together. Files can refer to each other across zips — a photo
    /// in one, its details in another — so this always sees every zip at once.
    /// </summary>
    ExportReading Read(IReadOnlyList<ExportZip> zips, CancellationToken cancellationToken);

    /// <summary>
    /// The same, knowing where what has already arrived from this folder's zips landed, by key, inside
    /// <see cref="FolderName"/>: for a layout that has changed where it puts things, so what comes in a
    /// newer export still goes beside what's there. What has arrived stays where it is whatever this says.
    /// </summary>
    ExportReading Read(IReadOnlyList<ExportZip> zips, IReadOnlyDictionary<string, string> arrived,
        CancellationToken cancellationToken) => Read(zips, cancellationToken);
}

/// <summary>
/// An export downloaded from somewhere that can't be signed in to, as somewhere to bring things home
/// from: zips somebody has added to a folder of their own files, such as iCloud. What the zips hold
/// is read in place, and arrives in that same folder sorted the way its layout says — photos by
/// year, documents in the folders they had — with each file carrying the date it was taken or last
/// changed rather than the day it was exported. The zips themselves stay where they are until
/// somebody deletes them.
///
/// Like the notebooks Evernote's export files become, a file is known by a key that says which
/// file it is, and its name is only where it lands. A file that has arrived keeps the name it
/// arrived with, and one that hasn't never takes a name an arrived one has — so adding a part that
/// was missing, or a newer export of the same account, brings only what's new, under names of its
/// own, and nothing twice.
///
/// Every path this hands out is made of names it chose itself, and is only ever looked up among
/// them, never joined onto a folder on disk.
/// </summary>
public sealed class ExportSource(
    string libraryRoot, ImportLog log, IExportLayout layout, Func<string, StorageReport?>? space = null) : IImportSource
{
    /// <summary>
    /// How much room a write has. The account's allotment when there is one, and the drive otherwise:
    /// the same question every other write asks.
    /// </summary>
    private readonly Func<string, StorageReport?> _space = space ?? Storage.For;

    /// <summary>
    /// Where a zip found inside an export is unpacked, under the account's <c>.homebase</c>.
    /// Backups leave it out: it is made again from the zip it came from.
    /// </summary>
    public const string UnpackedDirectory = "exports";

    /// <summary>Files are known by a path that starts with this, which no folder's name can.</summary>
    private const string FileMark = "/:";

    /// <summary>A zip that isn't this kind of export, shown so it isn't silently left out.</summary>
    private const string OtherMark = "/?";

    /// <summary>Bytes, as disks count them, a name may have before " 2" and its ending.</summary>
    private const int LongestName = 180;

    /// <summary>The folder album pages go in, beside the photos.</summary>
    public const string AlbumsFolder = "Albums";

    public string ProviderId => layout.ProviderId;
    public string DestinationPrefix => layout.FolderName;
    public bool KeepsDates => true;

    private readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<ExportZip>>>> _zips = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private (string Key, Lazy<Task<ExportReading>> Reading)? _reading;
    private (ExportReading Reading, Tree Tree)? _named;

    /// <summary>
    /// Bumped when arrived files are forgotten. Naming that was already under way read the log as it
    /// was, and must not put that layout back afterwards: the next look would keep it.
    /// </summary>
    private int _epoch;

    /// <summary>
    /// A file with where it lands, relative to the export's folder: one of the export's own, or the
    /// page an album becomes.
    /// </summary>
    private sealed record Landed(string Key, string Folder, string Name, ExportFile? File, ExportAlbum? Album)
    {
        public string Path => Folder.Length == 0 ? Name : $"{Folder}/{Name}";

        /// <summary>An album's page, worked out once everything it shows has a name.</summary>
        public string? Page { get; init; }

        /// <summary>
        /// An album's page that has arrived and can't be read back, so isn't brought again: a new
        /// one would show only what these zips hold, and a page only ever gains photos.
        /// </summary>
        public bool Frozen { get; init; }

        public long Size => File is { } exported
            ? exported.Item.Size + (Rewritten(exported) ? exported.Rewrite!.MostAdded : 0)
            : System.Text.Encoding.UTF8.GetByteCount(Page ?? "");
    }

    /// <summary>Whether a file is made over on its way home, rather than brought exactly as it is.</summary>
    private static bool Rewritten(ExportFile file) => file.Rewrite is { } rewrite && file.Item.Size <= rewrite.Largest;

    /// <summary>Everything named, by folder: what each folder holds, files and the folders under it.</summary>
    private sealed record Tree(
        IReadOnlyDictionary<string, Landed> Files,
        IReadOnlyDictionary<string, List<string>> Folders,
        IReadOnlyDictionary<string, List<Landed>> FilesIn);

    /// <summary>What the export holds, for somebody looking at it before adding it.</summary>
    public async Task<ExportReading> ReadAsync(CancellationToken cancellationToken)
    {
        var zips = new List<ExportZip>();
        foreach (var file in Zips())
            zips.AddRange(await ZipAsync(file, cancellationToken));
        ForgetUnpacked();

        var key = string.Join('\n', zips.Select(zip => $"{zip.File}\t{zip.Items.Count}\t{Revision(new FileInfo(zip.File))}"));
        Lazy<Task<ExportReading>> reading;
        lock (_lock)
        {
            if (_reading is not { } current || current.Key != key)
            {
                // Read once for everybody asking, and not abandoned because the first to ask went away.
                var snapshot = zips.ToArray();
                // What has arrived is asked for only when the zips change, never once for each file.
                current = (key, new Lazy<Task<ExportReading>>(() => Task.Run(() =>
                    WithUnreadable(layout.Read(snapshot, ArrivedHere(), CancellationToken.None), snapshot))));
                _reading = current;
            }
            reading = current.Reading;
        }
        try
        {
            return await reading.Value.WaitAsync(cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            lock (_lock)
                if (_reading is { } failed && ReferenceEquals(failed.Reading, reading))
                    _reading = null;
            throw;
        }
    }

    /// <summary>
    /// Some of what arrived has been forgotten. How the zips are read, and every name, depend on what
    /// has arrived, so both are worked out again rather than kept from before.
    /// </summary>
    public void Forgot()
    {
        lock (_lock)
        {
            _reading = null;
            _named = null;
            _epoch++;
        }
    }

    /// <summary>Where each file already brought home from this export's folder landed, by its key, inside that folder.</summary>
    private Dictionary<string, string> ArrivedHere()
    {
        var prefix = layout.FolderName + "/";
        var here = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (remote, local) in log.Arrived(libraryRoot, ProviderId))
            if (remote.StartsWith(FileMark, StringComparison.Ordinal) && local.StartsWith(prefix, StringComparison.Ordinal))
                here.TryAdd(remote[FileMark.Length..], local[prefix.Length..]);
        return here;
    }

    /// <summary>
    /// The layout's reading, with a word about each zip that has files in it that can't be read —
    /// ones whose names reach outside the zip, links, or entries too damaged to make out — so they
    /// aren't left out without anybody knowing.
    /// </summary>
    private static ExportReading WithUnreadable(ExportReading reading, IReadOnlyList<ExportZip> zips)
    {
        var notes = new Dictionary<string, string>(reading.Notes, StringComparer.Ordinal);
        foreach (var zip in zips)
            if (zip.Unreadable > 0 && !notes.ContainsKey(zip.FileName))
                notes[zip.FileName] = zip.Unreadable == 1
                    ? "1 file in this zip can’t be read."
                    : $"{zip.Unreadable:N0} files in this zip can’t be read.";
        return reading with { Notes = notes };
    }

    public async Task<SourceEntry> GetMetadataAsync(string path, CancellationToken cancellationToken)
    {
        var (reading, tree) = await NamedAsync(afresh: true, cancellationToken);
        if (path.StartsWith(OtherMark, StringComparison.Ordinal))
            return reading.Notes.TryGetValue(path[OtherMark.Length..], out var why)
                ? Other(path[OtherMark.Length..], why)
                : throw Gone();
        if (path.StartsWith(FileMark, StringComparison.Ordinal))
            return tree.Files.TryGetValue(path[FileMark.Length..], out var file) ? Describe(file) : throw Gone();
        var folder = Folder(path);
        if (folder.Length == 0) return new SourceEntry("/", layout.FolderName, "/", "/", true, null, null, null);
        if (!tree.Folders.ContainsKey(folder) && !Said(reading, folder)) throw Gone();
        return Describe(reading, folder);
    }

    public async Task<IReadOnlyList<SourceEntry>> ListFolderAsync(string path, CancellationToken cancellationToken)
    {
        if (path.StartsWith(FileMark, StringComparison.Ordinal)) throw Gone();
        // A zip that isn't this export holds nothing to bring.
        if (path.StartsWith(OtherMark, StringComparison.Ordinal)) return [];
        var folder = Folder(path);
        var (reading, tree) = await NamedAsync(afresh: folder.Length == 0, cancellationToken);
        if (folder.Length > 0 && !tree.Folders.ContainsKey(folder)) return Said(reading, folder) ? [] : throw Gone();

        var entries = new List<SourceEntry>();
        if (tree.Folders.TryGetValue(folder, out var folders))
            entries.AddRange(folders.Select(child => Describe(reading, child)));
        if (folder.Length == 0)
            // A folder with something to say and nothing in it, such as photos Apple left out, is
            // still shown, so what it says is seen.
            entries.AddRange(reading.Details.Keys.Where(said => Said(reading, said) && !tree.Folders.ContainsKey(said))
                .Select(said => Describe(reading, said)));
        if (tree.FilesIn.TryGetValue(folder, out var files))
            entries.AddRange(files.Select(Describe));
        entries.Sort((one, two) =>
            one.IsFolder != two.IsFolder ? (one.IsFolder ? -1 : 1) : StringComparer.OrdinalIgnoreCase.Compare(one.Name, two.Name));
        if (folder.Length == 0)
            // Zips that aren't this export are shown, with why, so a wrong one isn't silently ignored.
            entries.AddRange(reading.Notes.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => Other(pair.Key, pair.Value)));
        return entries;
    }

    /// <summary>Whether a folder at the top has something said about it, whether or not anything is in it.</summary>
    private static bool Said(ExportReading reading, string folder) => !folder.Contains('/') && reading.Details.ContainsKey(folder);

    private static SourceEntry Other(string zip, string why) =>
        new(OtherMark + zip, zip, OtherMark + zip, "/" + zip, true, null, null, null, why);

    /// <summary>What a folder holds, worked out from what has already been read rather than by walking it.</summary>
    public async Task<FolderSize> SizeAsync(string path, CancellationToken cancellationToken)
    {
        var (_, tree) = await NamedAsync(afresh: false, cancellationToken);
        if (path.StartsWith(OtherMark, StringComparison.Ordinal)) return new FolderSize(0, 0);
        if (path.StartsWith(FileMark, StringComparison.Ordinal))
            return tree.Files.TryGetValue(path[FileMark.Length..], out var one) ? new FolderSize(one.Size, 1) : throw Gone();
        var folder = Folder(path);
        var prefix = folder.Length == 0 ? "" : folder + "/";
        long bytes = 0;
        var count = 0;
        foreach (var file in tree.Files.Values)
            if (prefix.Length == 0 || file.Folder == folder || file.Folder.StartsWith(prefix, StringComparison.Ordinal))
            {
                bytes += file.Size;
                count++;
            }
        return new FolderSize(bytes, count);
    }

    public async Task<Stream> OpenAsync(string path, CancellationToken cancellationToken)
    {
        if (!path.StartsWith(FileMark, StringComparison.Ordinal)) throw Gone();
        var (_, tree) = await NamedAsync(afresh: false, cancellationToken);
        if (!tree.Files.TryGetValue(path[FileMark.Length..], out var file)) throw Gone();
        if (file.File is not { } exported)
            return new MemoryStream(System.Text.Encoding.UTF8.GetBytes(file.Page ?? ""), writable: false);
        if (!Rewritten(exported)) return ZipIndex.Open(exported.Zip.File, exported.Item);

        var bytes = new byte[exported.Item.Size];
        await using (var original = ZipIndex.Open(exported.Zip.File, exported.Item))
        {
            await original.ReadExactlyAsync(bytes, cancellationToken);
            // Read to the end, so a page that isn't what its zip says fails here rather than arriving.
            if (await original.ReadAsync(new byte[1], cancellationToken) != 0)
                throw new LibraryException(ZipIndex.DamagedMessage, "invalid");
        }
        // Where every other file lands is settled in the same tree as this one's own name, so a link
        // and the file it points at can never disagree.
        var made = exported.Rewrite!.Apply(bytes, file.Folder,
            key => tree.Files.TryGetValue(key, out var other) ? other.Path : null);
        return new MemoryStream(made, writable: false);
    }

    /// <summary>
    /// Every file with the name it has, or will have. Worked out afresh whenever somebody starts from
    /// the top, which every import does, and otherwise kept: asking the log for every file would make
    /// a large export take as long as the square of its size.
    /// </summary>
    private async Task<(ExportReading Reading, Tree Tree)> NamedAsync(bool afresh, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Taken before the log is read. A forget that lands while this is working changes it,
            // and the layout this worked out is then thrown away rather than kept.
            int epoch;
            lock (_lock)
                epoch = _epoch;
            var reading = await ReadAsync(cancellationToken);
            lock (_lock)
            {
                // Forgotten while the zips were being read: that reading still describes where
                // things used to land. Start over rather than naming from it.
                if (epoch != _epoch) continue;
                if (!afresh && _named is { } kept && ReferenceEquals(kept.Reading, reading))
                    return kept;
            }
            var tree = Name(reading, log.Arrived(libraryRoot, ProviderId), layout.FolderName, ShownBefore);
            lock (_lock)
            {
                if (epoch != _epoch) continue;
                _named = (reading, tree);
                return (reading, tree);
            }
        }
    }

    /// <summary>
    /// Names every file. One that has arrived keeps the name it arrived with. The rest take the name
    /// they'd like, never one an arrived file has, and files that would share one are numbered, in
    /// the order of their keys so the same export always names the same way. Names are compared
    /// ignoring case, as a Mac's disk does.
    /// </summary>
    /// <param name="shownBefore">
    /// What an album's page that has already arrived shows, by where it landed, or null when that
    /// can't be told. A page only ever gains photos: one added again with a part missing, or after
    /// its zips were deleted, still shows everything it did.
    /// </param>
    private static Tree Name(ExportReading reading, IReadOnlyDictionary<string, string> arrived, string prefix,
        Func<string, IReadOnlyList<(string Path, string Name)>?> shownBefore)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (remote, local) in arrived)
        {
            if (!local.StartsWith(prefix + "/", StringComparison.Ordinal)) continue;
            var landed = local[(prefix.Length + 1)..];
            taken.Add(landed);
            if (remote.StartsWith(FileMark, StringComparison.Ordinal)) kept.TryAdd(remote[FileMark.Length..], landed);
        }

        var files = new Dictionary<string, Landed>(StringComparer.Ordinal);
        Landed Place(string key, string wantedFolder, string wantedName, ExportFile? file, ExportAlbum? album)
        {
            if (kept.TryGetValue(key, out var landed))
            {
                var split = landed.LastIndexOf('/');
                return new Landed(key, split < 0 ? "" : landed[..split], landed[(split + 1)..], file, album);
            }
            var folder = string.Join('/', wantedFolder.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => Clean(part, "Untitled folder")));
            var (stem, ending) = Split(Clean(wantedName, "Untitled"));
            var candidate = stem;
            for (var number = 2; !taken.Add(Join(folder, candidate + ending)); number++) candidate = $"{stem} {number}";
            return new Landed(key, folder, candidate + ending, file, album);
        }

        foreach (var file in reading.Files.OrderBy(file => file.Key, StringComparer.Ordinal))
            if (!files.ContainsKey(file.Key))
                files[file.Key] = Place(file.Key, file.Folder, file.Name, file, null);
        // Pages last: what they show has to have its name first.
        foreach (var album in (reading.Albums ?? []).OrderBy(album => album.Key, StringComparer.Ordinal))
        {
            if (files.ContainsKey(album.Key)) continue;
            var shown = album.Files.Select(key => files.GetValueOrDefault(key))
                .OfType<Landed>().Where(landed => landed.File is not null).DistinctBy(landed => landed.Key).ToArray();
            if (shown.Length == 0) continue;
            var page = Place(album.Key, AlbumsFolder, Clean(album.Name, "Album") + ".html", null, album);
            var before = kept.ContainsKey(album.Key) ? shownBefore(page.Path) : [];
            var showing = (before ?? []).Concat(shown.Select(landed => (landed.Path, landed.Name)))
                .DistinctBy(photo => photo.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            files[album.Key] = page with
            {
                Page = AlbumPage.Render(album.Name, prefix, page.Folder, showing),
                Frozen = before is null,
            };
        }

        var folders = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var filesIn = new Dictionary<string, List<Landed>>(StringComparer.Ordinal);
        foreach (var file in files.Values)
        {
            if (!filesIn.TryGetValue(file.Folder, out var here)) filesIn[file.Folder] = here = [];
            here.Add(file);
            for (var child = file.Folder; child.Length > 0;)
            {
                var split = child.LastIndexOf('/');
                var parent = split < 0 ? "" : child[..split];
                if (!folders.TryGetValue(parent, out var children)) folders[parent] = children = [];
                if (children.Contains(child)) break;
                children.Add(child);
                // The folder itself has to be known even when it holds no files of its own.
                folders.TryAdd(child, []);
                child = parent;
            }
        }
        return new Tree(files, folders, filesIn);
    }

    private static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    /// <summary>The largest album page that is read back to find what it shows.</summary>
    public long LargestPage { get; init; } = 16 << 20;

    /// <summary>
    /// What the page that landed at a place in the export's folder shows: nothing if it isn't there,
    /// and null if it can't be read back, which leaves it as it is.
    /// </summary>
    private IReadOnlyList<(string Path, string Name)>? ShownBefore(string landed)
    {
        try
        {
            var full = PathPolicy.Resolve(libraryRoot, $"{layout.FolderName}/{landed}");
            var file = new FileInfo(full);
            if (!file.Exists) return [];
            if (file.Length > LargestPage) return null;
            var folder = landed.LastIndexOf('/') is var split and >= 0 ? landed[..split] : "";
            return AlbumPage.Shown(File.ReadAllText(full), folder);
        }
        catch (Exception failure) when (failure is LibraryException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A name as a file can be called, or <paramref name="otherwise"/> when nothing of it is left.</summary>
    private static string Clean(string name, string otherwise) =>
        EvernoteSource.Clean(name, LongestName) is { Length: > 0 } cleaned ? cleaned : otherwise;

    /// <summary>A file's name as the part to number and its ending, which the number goes before.</summary>
    private static (string Stem, string Ending) Split(string name)
    {
        var dot = name.LastIndexOf('.');
        // No ending, a name that is all ending, or something after a dot too long to be one.
        if (dot <= 0 || name.Length - dot > 12) return (name, "");
        return (name[..dot], name[dot..]);
    }

    private static SourceEntry Describe(Landed file)
    {
        var path = FileMark + file.Key;
        if (file.File is not { } exported)
        {
            var page = System.Text.Encoding.UTF8.GetBytes(file.Page ?? "");
            // Made here from what the zips hold, so brought again when that changes: an album with
            // photos in a part added later shows them once that part is in.
            return new SourceEntry(path, file.Name, path, "/" + file.Path, false, page.Length,
                $"{page.Length}-{Crc32.Append(0, page).ToString("x8", CultureInfo.InvariantCulture)}", null,
                Refreshable: !file.Frozen);
        }
        var item = exported.Item;
        // When nothing says when a photo was taken, it has no date to carry: the zip's own is only
        // when the export was made.
        return new SourceEntry(path, file.Name, path, "/" + file.Path, false, file.Size,
            $"{item.Size}-{item.Crc.ToString("x8", CultureInfo.InvariantCulture)}", exported.Date);
    }

    private static SourceEntry Describe(ExportReading reading, string folder)
    {
        var path = "/" + folder;
        var name = folder[(folder.LastIndexOf('/') + 1)..];
        return new SourceEntry(path, name, path, path, true, null, null, null,
            reading.Details.TryGetValue(folder, out var detail) ? detail : null);
    }

    /// <summary>The zips in the export's folder. Links and hidden files are left out, as they are everywhere in Uncloud.</summary>
    private IReadOnlyList<FileInfo> Zips()
    {
        var folder = PathPolicy.Resolve(libraryRoot, layout.FolderName);
        if (!Directory.Exists(folder)) return [];
        return new DirectoryInfo(folder)
            .EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true, ReturnSpecialDirectories = false })
            .Where(file => !file.Name.StartsWith('.')
                           && file.LinkTarget is null && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)
                           && file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Which version of a file this is. A part that couldn't be unpacked isn't there to have one.</summary>
    private static string Revision(FileInfo file) => file.Exists ? $"{file.Length}-{file.LastWriteTimeUtc.Ticks}" : "none";

    private const string CantOpen =
        "Uncloud can’t open this zip file. If it was still downloading, add it again once it’s done.";

    /// <summary>
    /// One zip's table of contents, and those of any parts inside it, read once and kept until the
    /// zip changes.
    /// </summary>
    private async Task<IReadOnlyList<ExportZip>> ZipAsync(FileInfo file, CancellationToken cancellationToken)
    {
        var key = $"{file.FullName}\n{Revision(file)}";
        foreach (var stale in _zips.Keys)
            if (stale.StartsWith(file.FullName + "\n", StringComparison.Ordinal) && stale != key)
                _zips.TryRemove(stale, out _);
        var reading = _zips.GetOrAdd(key, _ => new Lazy<Task<IReadOnlyList<ExportZip>>>(() => Task.Run(() => Open(file))));
        IReadOnlyList<ExportZip> zips;
        try
        {
            zips = await reading.Value.WaitAsync(cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Not kept: a zip that couldn't be read just now is tried again next time.
            _zips.TryRemove(key, out _);
            throw;
        }
        // Nor is a part that couldn't be unpacked for want of room, or for the disk not answering:
        // next time, it's tried again.
        if (zips.Any(zip => zip.Problem is { } problem
                            && (problem.StartsWith(NoRoom, StringComparison.Ordinal) || problem == NotNow)))
            _zips.TryRemove(key, out _);
        return zips;
    }

    private const string NoRoom = "There isn’t room on your Uncloud drive to open this.";
    private const string NotNow = "Uncloud couldn’t open this just now. Try again in a moment.";

    /// <summary>What one zip in the export's folder holds: itself, and any parts of the export inside it.</summary>
    private IReadOnlyList<ExportZip> Open(FileInfo file)
    {
        ZipContents contents;
        try
        {
            contents = ZipIndex.Read(file.FullName);
        }
        catch (InvalidDataException)
        {
            return [new ExportZip(file.FullName, file.Name, [], 0, CantOpen)];
        }
        var parts = layout.OpensZipsInside
            ? contents.Items.Where(item => !item.Path.Contains('/') && item.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToArray()
            : [];
        if (parts.Length == 0) return [new ExportZip(file.FullName, file.Name, contents.Items, contents.Unreadable, null)];

        var zips = new List<ExportZip>();
        // The zip is nearly always only the parts, and then is nothing in itself; anything else in it
        // is read too, and so is said, along with anything in it that can't be read.
        var rest = contents.Items.Where(item => !parts.Contains(item)).ToArray();
        if (rest.Length > 0 || contents.Unreadable > 0)
            zips.Add(new ExportZip(file.FullName, file.Name, rest, contents.Unreadable, null));
        // Each part is called by the zip it came in, which is the one somebody added and would know.
        foreach (var part in parts) zips.Add(Unpacked(file, part, parts.Length == 1 ? file.Name : $"{file.Name} ({part.Path})"));
        return zips;
    }

    /// <summary>Where parts found inside the export's zips are unpacked to: Uncloud's own folder, out of sight.</summary>
    private string UnpackedFolder() =>
        Path.Combine(Path.GetDirectoryName(PathPolicy.PrepareMetadata(libraryRoot))!, UnpackedDirectory, layout.ProviderId);

    /// <summary>
    /// The start of the name of every part unpacked from a zip, as the zip is now: so a zip replaced
    /// by another is unpacked again, and what was unpacked from one that has gone can be told at a
    /// glance, without reading anything.
    /// </summary>
    private static string UnpackedFrom(FileInfo outer) => Hash($"{outer.FullName}\n{Revision(outer)}", 32);

    private static string Hash(string text, int length) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..length]
            .ToLowerInvariant();

    /// <summary>
    /// A part of the export that came inside one of its zips, unpacked the first time it's needed and
    /// read from there: a zip packed inside another can't be read in place.
    /// </summary>
    private ExportZip Unpacked(FileInfo outer, ZipItem part, string called)
    {
        var folder = UnpackedFolder();
        var which = $"{UnpackedFrom(outer)}-{Hash(part.Path, 8)}";
        var target = Path.Combine(folder, which + ".zip");
        var temporary = Path.Combine(folder, $"{which}.{Guid.NewGuid():N}.tmp");
        try
        {
            if (!File.Exists(target))
            {
                Directory.CreateDirectory(folder);
                PathPolicy.RejectLink(folder);
                // The allotment, when there is one — not the raw drive. This copy is a write like any other.
                if (!Storage.Fits(part.Size, _space(folder)?.FreeBytes))
                    return new ExportZip(target, called, [], 0, $"{NoRoom} It needs {Storage.Describe(part.Size)}.");
                using (var from = ZipIndex.Open(outer.FullName, part))
                using (var to = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                    from.CopyTo(to);
                // Somebody else asking at the same moment may have got there first, with the same zip.
                File.Move(temporary, target, overwrite: true);
            }
            var contents = ZipIndex.Read(target);
            return new ExportZip(target, called, contents.Items, contents.Unreadable, null);
        }
        catch (InvalidDataException)
        {
            return new ExportZip(target, called, [], 0, CantOpen);
        }
        catch (LibraryException failure)
        {
            // Damaged on the way down, or with a password: either way, said rather than half read.
            return new ExportZip(target, called, [], 0, failure.Message);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return new ExportZip(target, called, [], 0, NotNow);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <summary>
    /// Throws away parts unpacked from zips that have since gone or changed, so what's out of sight
    /// doesn't go on taking room nobody can see.
    /// </summary>
    /// <remarks>
    /// Done whenever the export is read, and when Uncloud starts, so a zip deleted from My files by
    /// somebody who never comes back to this export doesn't leave what came out of it behind.
    /// </remarks>
    public void ForgetUnpacked()
    {
        if (!layout.OpensZipsInside) return;
        var folder = UnpackedFolder();
        if (!Directory.Exists(folder)) return;
        var kept = Zips().Select(UnpackedFrom).ToHashSet(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(folder, "*.zip"))
            if (!kept.Contains(Path.GetFileNameWithoutExtension(file).Split('-')[0]))
                try
                {
                    File.Delete(file);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    // Tried again next time.
                }
    }

    private static string Folder(string path) => string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries));

    private LibraryException Gone() => new($"This isn’t in your {layout.FolderName} zip files any more.", "not_found");
}
