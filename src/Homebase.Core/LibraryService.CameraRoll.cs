using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Homebase.Core.Providers;

namespace Homebase.Core;

/// <summary>One file of a photo a phone is backing up.</summary>
public sealed record PhoneFile(string? Name, long Bytes, string? Sha256 = null);

/// <summary>A photo or video a phone is backing up.</summary>
/// <param name="Id">What the phone knows it by, the same each time it's sent: 32 letters and digits.</param>
/// <param name="Taken">When it was taken, in milliseconds since 1970, or null when the phone doesn't know.</param>
/// <param name="Files">Its files, the one that's shown first. A Live Photo has two, called the same but for their endings.</param>
/// <param name="Thumbnail">A small JPEG of it, as base64. The phone can make one of a video, which this host may have no way to.</param>
/// <param name="Seconds">How long it is, when it's a video.</param>
public sealed record PhonePhoto(string? Id, long? Taken, IReadOnlyList<PhoneFile>? Files, string? Thumbnail = null, int? Seconds = null);

/// <summary>What's here already of a photo a phone is about to send.</summary>
/// <param name="Here">Whether all of it is in the camera roll, so there's nothing to send.</param>
/// <param name="Arrived">How much of each of its files has arrived, for sending to carry on from.</param>
public sealed record PhotoArrival(string Id, bool Here, IReadOnlyList<long> Arrived);

/// <summary>Where a photo a phone sent was put, or null when not all of it had arrived, so it's to be sent again.</summary>
public sealed record KeptPhoto(string Id, string? Path);

/// <summary>A photo or video in the camera roll.</summary>
/// <param name="Taken">When it was taken, in milliseconds since 1970.</param>
/// <param name="Kind"><c>photo</c>, <c>video</c>, or <c>live</c> for a photo with its moment beside it.</param>
/// <param name="Seconds">How long a video is, when that's known.</param>
public sealed record RollPhoto(string Path, long Size, long Taken, string Kind, int? Seconds);

/// <summary>
/// Photos and videos backed up from a phone (docs/ios.md, Backing up photos), into <c>Camera roll</c> and a folder in it for
/// each year. They're ordinary files, called what the phone called them, last changed when they were taken; nothing else
/// says what's there, so one moved, renamed or put back from a backup is what it is wherever that leaves it.
///
/// Each is gathered out of sight as an upload is, and put in place only once all of it has arrived. A photo that's here
/// already, by its name, size, when it was taken and verified contents, isn't kept twice: an answer can be lost, and the app deleted and
/// installed again.
/// </summary>
public sealed partial class LibraryService
{
    /// <summary>The folder in My files that photos are backed up into.</summary>
    public const string CameraRollFolder = "Camera roll";

    /// <summary>How many photos one request can be about.</summary>
    public const int PhotosAtOnce = 100;

    /// <summary>The longest name a photo keeps, in bytes, less its ending: with room for a number after it.</summary>
    private const int LongestPhotoName = 180;

    /// <summary>
    /// Says of an upload that it's a photo a phone is sending. The phone carries on with it by itself, so it's no
    /// unfinished upload for a page to offer.
    /// </summary>
    private const string PhotoMark = ".photo";

    private static bool IsPhonePhoto(string upload) => File.Exists(Path.Combine(upload, PhotoMark));

    private sealed record SentFile(string Name, long Bytes, string? Sha256);

    /// <summary>A photo as asked about, once what the phone says of it has been looked at.</summary>
    private sealed record Sent(string Id, DateTimeOffset? Taken, IReadOnlyList<SentFile> Files, string? Thumbnail, int? Seconds)
    {
        public string Stem => Path.GetFileNameWithoutExtension(Files[0].Name);
    }

    /// <summary>
    /// Says what's here of some photos a phone is about to send, and makes ready for the rest. One that's there already
    /// needn't be sent, and one that was partway carries on.
    /// </summary>
    public async Task<IReadOnlyList<PhotoArrival>> BeginPhotosAsync(IReadOnlyList<PhonePhoto>? photos, CancellationToken cancellationToken)
    {
        var asked = Asked(photos);
        await _edits.WaitAsync(cancellationToken);
        try
        {
            var uploads = UploadsFolder(null);
            PurgeUploads(uploads);
            var years = new Dictionary<string, YearFolder>(StringComparer.Ordinal);
            var answers = new List<PhotoArrival>();
            var coming = new List<string>();
            long needed = 0;
            foreach (var photo in asked)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Year(years, photo).Find(photo, photo.Files.Select(file => file.Sha256).ToArray()) is { Whole: true })
                {
                    answers.Add(new PhotoArrival(photo.Id, true, photo.Files.Select(file => file.Bytes).ToArray()));
                    continue;
                }
                var upload = Path.Combine(uploads, photo.Id);
                PathPolicy.RejectLink(upload);
                var arrived = Directory.Exists(upload)
                    ? photo.Files.Select(file => PhotoArrived(photo, upload, file)).ToArray()
                    : new long[photo.Files.Count];
                needed += photo.Files.Sum(file => file.Bytes) - arrived.Sum();
                coming.Add(upload);
                answers.Add(new PhotoArrival(photo.Id, false, arrived));
            }
            // Before anything's made ready, so that a drive with no room for them is said at once.
            if (coming.Count > 0) NeedRoomFor(needed, "back up less", root);
            foreach (var upload in coming)
            {
                Directory.CreateDirectory(upload);
                var mark = Path.Combine(upload, PhotoMark);
                PathPolicy.RejectLink(mark);
                File.WriteAllBytes(mark, []);
                Directory.SetLastWriteTimeUtc(upload, DateTime.UtcNow);
            }
            return answers;
        }
        finally { _edits.Release(); }
    }

    private long PhotoArrived(Sent photo, string upload, SentFile file)
    {
        var arrived = PieceArrived(photo.Id, file.Name, file.Bytes, photo.Taken);
        var target = Path.Combine(upload, file.Name);
        if (arrived == file.Bytes && file.Sha256 is not null && File.Exists(target)
            && !Matches(target, file.Sha256))
        {
            // A previously gathered file may have the same metadata but different contents. Start it again.
            File.Delete(target);
            return 0;
        }
        return arrived;
    }

    private static string Digest(string path)
    {
        PathPolicy.RejectLink(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static bool Matches(string path, string hash) => Digest(path).Equals(hash, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Keeps what a phone sends of one file of a photo, from <paramref name="offset"/> on, until all of the photo is here.
    /// </summary>
    /// <returns>How many bytes of it arrived.</returns>
    public Task<long> ReceivePhotoAsync(
        string? id, string? name, Stream content, long? length, long? taken, long offset, long size, CancellationToken cancellationToken) =>
        ReceivePieceAsync(id, PhotoName(name), content, length, WhenTaken(taken), offset, size, cancellationToken);

    /// <summary>
    /// Puts photos that have arrived in the camera roll. One that's there already, sent again because the answer never got
    /// back, is the one that's there. One that hasn't all arrived is left, for the phone to send the rest.
    /// </summary>
    public async Task<IReadOnlyList<KeptPhoto>> KeepPhotosAsync(IReadOnlyList<PhonePhoto>? photos, CancellationToken cancellationToken)
    {
        var asked = Asked(photos);
        await _edits.WaitAsync(cancellationToken);
        try
        {
            var uploads = UploadsFolder(null);
            var years = new Dictionary<string, YearFolder>(StringComparer.Ordinal);
            // Not given up partway, even if whoever asked has gone: each is a rename or two.
            return asked.Select(photo => new KeptPhoto(photo.Id, Keep(photo, Path.Combine(uploads, photo.Id), Year(years, photo)))).ToArray();
        }
        finally { _edits.Release(); }
    }

    /// <summary>Puts one photo in its year's folder, and says where the file that's shown is.</summary>
    private string? Keep(Sent photo, string upload, YearFolder year)
    {
        PathPolicy.RejectLink(upload);
        var gathered = photo.Files.Select(file => Path.Combine(upload, file.Name)).ToArray();
        // Older clients don't supply a digest. They must transfer the bytes before we can compare them.
        var hashes = photo.Files.Select((file, i) => file.Sha256 ??
            (Whole(gathered[i], file.Bytes, photo.Taken) ? Digest(gathered[i]) : null)).ToArray();
        while (true)
        {
            var place = year.Find(photo, hashes);
            for (var i = 0; i < gathered.Length; i++)
                if (!place.Here[i] && (!Whole(gathered[i], photo.Files[i].Bytes, photo.Taken)
                    || hashes[i] is not { } hash || !Matches(gathered[i], hash))) return null;
            if (!place.Whole)
            {
                AwayFromImport([], year.FullPath, "added");
                year.Make();
            }
            try
            {
                for (var i = 0; i < gathered.Length; i++)
                    if (!place.Here[i]) File.Move(gathered[i], Path.Combine(year.FullPath, place.Names[i]), overwrite: false);
            }
            // Something took the name meanwhile, on a computer this folder syncs with, say: looked at again, and given the next.
            catch (IOException) when (place.Names.Where((_, i) => !place.Here[i]).Any(name => Taken(Path.Combine(year.FullPath, name))))
            {
                year.Look();
                continue;
            }
            var shown = Path.Combine(year.FullPath, place.Names[0]);
            year.Look();
            // What they've just been found to be is kept, so that being asked about them again doesn't read them again.
            for (var i = 0; i < gathered.Length; i++)
                try { PhotoThumbnails.Digest(root, new FileInfo(Path.Combine(year.FullPath, place.Names[i])), hashes[i]); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException) { }
            PhotoThumbnails.Keep(root, new FileInfo(shown), photo.Seconds, photo.Thumbnail, hashes[0]);
            // A recursive delete removes a link it meets rather than following it.
            if (Directory.Exists(upload)) Directory.Delete(upload, recursive: true);
            _quietUntil.TryRemove(photo.Id, out _);
            return Relative(shown);
        }
    }

    /// <summary>
    /// The camera roll, the last taken first. A Live Photo's moment and a photo's raw original are the photo's, and aren't
    /// listed beside it.
    /// </summary>
    public IReadOnlyList<RollPhoto> CameraRoll(CancellationToken cancellationToken)
    {
        var top = PathPolicy.Resolve(root, CameraRollFolder);
        if (!Directory.Exists(top)) return [];
        var photos = new List<RollPhoto>();
        var videos = new List<(int At, FileInfo File)>();
        var folders = new Stack<string>([top]);
        while (folders.TryPop(out var folder))
        {
            var files = new List<FileInfo>();
            try
            {
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Children))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (Unseen(entry)) continue;
                        if (entry is DirectoryInfo) folders.Push(entry.FullName);
                        else if (IsPhoto(entry.Name) && ((FileInfo)entry).Exists) files.Add((FileInfo)entry);
                    }
                    // Gone, or not to be read, since it was listed.
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
            // The folder went away while it was read, or can't be: the rest are still there.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            foreach (var together in files.GroupBy(file => Same(Path.GetFileNameWithoutExtension(file.Name)), StringComparer.OrdinalIgnoreCase))
                foreach (var one in OfOnePhoto(together))
                {
                    var best = one.Min(file => Rank(file.Name));
                    foreach (var file in one.Where(file => Rank(file.Name) == best))
                    {
                        if (best == 2) videos.Add((photos.Count, file));
                        photos.Add(new RollPhoto(Relative(file.FullName), file.Length, PhotoThumbnails.Milliseconds(file),
                            best == 2 ? "video" : one.Any(other => Rank(other.Name) == 2) ? "live" : "photo", null));
                    }
                }
        }
        var lengths = new PhotoThumbnails.Lengths(root);
        foreach (var alike in videos.GroupBy(video => PhotoThumbnails.Prefix(video.File), StringComparer.Ordinal))
        {
            var alone = alike.Count() == 1;
            foreach (var (at, file) in alike) photos[at] = photos[at] with { Seconds = lengths.Of(file, alone) };
        }
        return photos.OrderByDescending(photo => photo.Taken).ThenBy(photo => photo.Path, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Files called the same but for their endings, in lots that were taken at the same moment.</summary>
    private static IEnumerable<List<FileInfo>> OfOnePhoto(IEnumerable<FileInfo> files)
    {
        List<FileInfo>? lot = null;
        foreach (var file in files.OrderBy(file => file.LastWriteTimeUtc))
        {
            if (lot is not null && file.LastWriteTimeUtc - lot[0].LastWriteTimeUtc <= SameTime) lot.Add(file);
            else
            {
                if (lot is not null) yield return lot;
                lot = [file];
            }
        }
        if (lot is not null) yield return lot;
    }

    /// <summary>Whether it's a kind of file a phone's photo library holds, by its ending: more than an export does.</summary>
    private static bool IsPhoto(string name) => ExportPhotos.IsMedia(name) || Rank(name) < 2;

    /// <summary>
    /// Which copy of this person's files this is, for a phone to know when they've been put back from a backup that may be
    /// from before it sent some of its photos. It's kept with what's arriving, which no backup has in it, so what's put back
    /// is given another.
    /// </summary>
    public string LibraryMark()
    {
        var file = Path.Combine(UploadsFolder(null), ".library");
        PathPolicy.RejectLink(file);
        for (var attempt = 0; ; attempt++)
        {
            if (File.Exists(file) && File.ReadAllText(file) is { Length: 32 } mark) return mark;
            var part = file + "." + Guid.NewGuid().ToString("N");
            File.WriteAllText(part, Guid.NewGuid().ToString("N"));
            // Whichever of two asked at once is there first is it. One cut short is written over.
            try { File.Move(part, file, overwrite: attempt > 0); }
            catch (IOException) when (File.Exists(file)) { File.Delete(part); }
        }
    }

    /// <summary>Which of a photo's files is shown for it: a picture, before a raw one, before a video.</summary>
    private static int Rank(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".jpe" or ".png" or ".gif" or ".webp" or ".heic" or ".heif" or ".avif" or ".bmp" or ".tif" or ".tiff"
            or ".jxl" or ".jp2" or ".j2k" or ".jpf" or ".jpx" or ".psd" or ".heics" or ".heifs" or ".avci" or ".avcs" or ".ico" or ".tga" or ".exr" => 0,
        ".dng" or ".cr2" or ".cr3" or ".nef" or ".arw" or ".orf" or ".raf" or ".rw2" or ".srw" or ".pef" => 1,
        _ => 2
    };

    /// <summary>The same characters however they were composed: a Mac's names often aren't composed the way a phone's are.</summary>
    private static string Same(string name) => name.Normalize(NormalizationForm.FormC);

    private YearFolder Year(Dictionary<string, YearFolder> years, Sent photo)
    {
        var name = ExportPhotos.Year(photo.Taken);
        return years.TryGetValue(name, out var known) ? known : years[name] = new YearFolder(this, name);
    }

    /// <summary>One year's folder in the camera roll, and what's in it by name, read once for all the photos of a request.</summary>
    private sealed class YearFolder
    {
        private readonly LibraryService _library;
        private readonly string _name;
        private Dictionary<string, List<FileSystemInfo>> _there = new(StringComparer.OrdinalIgnoreCase);

        public string FullPath { get; private set; }

        public YearFolder(LibraryService library, string name)
        {
            (_library, _name) = (library, name);
            FullPath = PathPolicy.Resolve(library.Root, $"{CameraRollFolder}/{name}");
            Look();
        }

        /// <summary>Reads what's in it, again if it has changed.</summary>
        public void Look()
        {
            var there = new Dictionary<string, List<FileSystemInfo>>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(FullPath))
                foreach (var entry in new DirectoryInfo(FullPath).EnumerateFileSystemInfos("*", Children))
                {
                    var stem = Same(Path.GetFileNameWithoutExtension(entry.Name));
                    if (there.TryGetValue(stem, out var alike)) alike.Add(entry);
                    else there[stem] = [entry];
                }
            _there = there;
        }

        /// <summary>Makes the folder if there isn't one. A file that has its name is somebody's, and stays as it is.</summary>
        public void Make()
        {
            var above = _library.Root;
            foreach (var part in (string[])[CameraRollFolder, _name])
            {
                above = Path.Combine(above, part);
                PathPolicy.RejectLink(above);
                if (File.Exists(above))
                    throw new LibraryException($"There’s a file called “{part}” where your photos go. Rename it, then back up again.", "conflict");
                Directory.CreateDirectory(above);
            }
        }

        /// <summary>What a photo's files are called here, and which of them are here already.</summary>
        public sealed record Placing(IReadOnlyList<string> Names, IReadOnlyList<bool> Here)
        {
            public bool Whole => Here.All(here => here);
        }

        /// <summary>
        /// Where a photo goes: under its own name, or the first of “name 2”, “name 3”… that nothing else has. All its files
        /// get the same. When all of it's under a name already it's there, whatever else has the name too, such as a JPEG
        /// somebody made of it; otherwise what has the name is only ever some of the same photo. Capitals don't tell names
        /// apart, on a drive where they would as well: the folder may sync to a computer where they don't.
        /// </summary>
        public Placing Find(Sent photo, IReadOnlyList<string?> hashes)
        {
            for (var number = 1; ; number++)
            {
                var stem = number == 1 ? photo.Stem : string.Create(CultureInfo.InvariantCulture, $"{photo.Stem} {number}");
                var names = photo.Files.Select(file => stem + Path.GetExtension(file.Name)).ToArray();
                if (!_there.TryGetValue(Same(stem), out var alike)) return new Placing(names, new bool[names.Length]);
                var here = new bool[names.Length];
                var others = false;
                foreach (var entry in alike)
                    if (!IsOf(photo, entry, hashes, names, here)) others = true;
                if (!others || here.All(one => one))
                {
                    // Use the spelling on disk, including the common stem for any missing companion.
                    var actualStem = Path.GetFileNameWithoutExtension(names[Array.IndexOf(here, true)]);
                    for (var i = 0; i < names.Length; i++)
                        if (!here[i]) names[i] = actualStem + Path.GetExtension(names[i]);
                    return new Placing(names, here);
                }
            }
        }

        /// <summary>Whether something with a photo's name is one of its files, or goes with them.</summary>
        private bool IsOf(Sent photo, FileSystemInfo entry, IReadOnlyList<string?> hashes, string[] names, bool[] here)
        {
            if (entry is not FileInfo file || Unseen(file) || !file.Exists) return false;
            if (photo.Taken is { } taken && (file.LastWriteTimeUtc - taken.UtcDateTime).Duration() > SameTime) return false;
            for (var i = 0; i < here.Length; i++)
                if (file.Extension.Equals(Path.GetExtension(photo.Files[i].Name), StringComparison.OrdinalIgnoreCase))
                {
                    if (here[i] || file.Length != photo.Files[i].Bytes || hashes[i] is not { } hash
                        || !PhotoThumbnails.Digest(_library.Root, file).Equals(hash, StringComparison.OrdinalIgnoreCase)) return false;
                    names[i] = file.Name;
                    return here[i] = true;
                }
            // A file of a different extension may belong to another photo; never infer identity from its date.
            return false;
        }
    }

    private static IReadOnlyList<Sent> Asked(IReadOnlyList<PhonePhoto>? photos)
    {
        if (photos is not { Count: > 0 }) throw new LibraryException("Say which photos these are.");
        if (photos.Count > PhotosAtOnce) throw new LibraryException($"That’s more than {PhotosAtOnce} photos at once.");
        var asked = photos.Select(photo =>
        {
            if (photo.Id is null || !UploadId().IsMatch(photo.Id)) throw new LibraryException("Uncloud doesn’t recognize that photo.");
            if (photo.Files is not { Count: > 0 and <= 4 }) throw new LibraryException("Say which files this photo has.");
            var files = photo.Files.Select(file =>
            {
                if (file.Bytes < 0) throw new LibraryException("Say how big this photo is.");
                if (file.Sha256 is { } hash && (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)))
                    throw new LibraryException("That isn’t a photo’s content hash.");
                return new SentFile(PhotoName(file.Name), file.Bytes, file.Sha256);
            }).ToArray();
            var stem = Path.GetFileNameWithoutExtension(files[0].Name);
            if (files.Any(file => Path.GetFileNameWithoutExtension(file.Name) != stem)
                || files.DistinctBy(file => Path.GetExtension(file.Name), StringComparer.OrdinalIgnoreCase).Count() != files.Length)
                throw new LibraryException("A photo’s files are called the same but for their endings.");
            return new Sent(photo.Id, WhenTaken(photo.Taken), files, photo.Thumbnail, photo.Seconds);
        }).ToArray();
        if (asked.DistinctBy(photo => photo.Id).Count() != asked.Length) throw new LibraryException("The same photo is there twice.");
        return asked;
    }

    /// <summary>What a photo's file is called: what the phone calls it, as a file can be called on any computer it syncs to.</summary>
    private static string PhotoName(string? name)
    {
        var ending = Path.GetExtension(EvernoteSource.Clean(name ?? "", int.MaxValue));
        if (!IsPhoto(ending)) throw new LibraryException("That isn’t a photo or a video.", "unreadable");
        var stem = EvernoteSource.Clean(Path.GetFileNameWithoutExtension(EvernoteSource.Clean(name!, int.MaxValue)), LongestPhotoName);
        return (stem.Length == 0 ? "Photo" : stem) + ending;
    }

    /// <summary>
    /// When a photo was taken, unless it's a time it can't have been. A scan of an old one can be from long before 1970, but
    /// not from before a drive can say so.
    /// </summary>
    private static DateTimeOffset? WhenTaken(long? milliseconds) =>
        milliseconds is >= -2145916800000 and < 253402300800000 ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds.Value) : null;
}
