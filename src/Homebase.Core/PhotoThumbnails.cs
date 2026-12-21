using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Homebase.Core.Notes;
using Microsoft.Extensions.Logging;

namespace Homebase.Core;

/// <summary>
/// Small JPEGs of what's in the camera roll, for a screen of them (docs/ios.md, Backing up photos). The phone that sends a photo
/// or video sends one with it, since a host may have no way to make one, and has none for a video. One for a picture that
/// came some other way is made here the first time it's asked for, where this host can.
///
/// They're kept under the account's <c>.homebase</c>, and backed up with the rest of it: one of a video can't be made again.
/// Each is called for its photo's contents, size and when it was taken, so it stays with the photo after a move.
/// A path-specific reference avoids rereading every original on each camera roll request.
/// </summary>
public sealed class PhotoThumbnails(IImageConverter converter, ILogger<PhotoThumbnails> logger)
{
    /// <summary>Where they're kept, inside the account's <c>.homebase</c>.</summary>
    public const string FolderName = "thumbnails";

    /// <summary>The longest side of one made here. A phone sends a square of its own.</summary>
    public const int LongestSide = 480;

    /// <summary>The largest one a phone may send, which is several times what one needs.</summary>
    public const int MostBytes = 256 * 1024;

    /// <summary>How long one is kept once its photo isn't in the camera roll: longer than Trash keeps the photo.</summary>
    public static readonly TimeSpan KeepAfter = TimeSpan.FromDays(31);

    /// <summary>How long one photo may take, and how long one that couldn't be made is left before it's tried again.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(1), RetryAfter = TimeSpan.FromHours(1);

    /// <summary>What one says it was last changed while its photo is there, so that any other date is when it was found gone.</summary>
    private static readonly DateTime Wanted = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly SemaphoreSlim _converting = new(2, 2);
    private readonly ConcurrentDictionary<string, Lazy<Task>> _making = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> _failed = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> _tidied = new(StringComparer.Ordinal);

    /// <summary>Metadata only narrows the candidates; the digest distinguishes their contents.</summary>
    internal static string Prefix(long size, long taken) =>
        string.Create(CultureInfo.InvariantCulture, $"{size:x}-{(long)Math.Floor(taken / 1000d):x}-");

    internal static string Prefix(FileInfo photo) => Prefix(photo.Length, Milliseconds(photo));

    private static bool IsDigest(string? digest) => digest is { Length: 64 } && digest.All(char.IsAsciiHexDigit);

    internal static string PrefixOf(string key) => key.Length > 64 && key[^65] == '-' && IsDigest(key[^64..]) ? key[..^64] : "";

    private static string ReferenceFolder(string root)
    {
        var folder = Path.Combine(Folder(root), "by-path");
        PathPolicy.RejectLink(folder);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string Reference(string root, FileInfo photo)
    {
        var relative = Path.GetRelativePath(root, photo.FullName);
        var metadata = string.Create(CultureInfo.InvariantCulture,
            $"{relative}\n{photo.Length}\n{photo.LastWriteTimeUtc.Ticks}\n{photo.CreationTimeUtc.Ticks}");
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(metadata))) + ".ref";
        return Path.Combine(ReferenceFolder(root), name);
    }

    /// <summary>The thumbnail's content identity. A renamed file can discover its old thumbnail by hashing it once.</summary>
    internal static string Key(string root, FileInfo photo) => Prefix(photo) + Digest(root, photo);

    /// <summary>
    /// The digest of a photo's contents when it's been read before, as it still is where it still is, and null otherwise. What
    /// goes over the whole camera roll asks this and never reads the photos: after a restore, or once they've been moved, that
    /// would be every one of them, for as long as that takes.
    /// </summary>
    internal static string? Known(string root, FileInfo photo)
    {
        var reference = Reference(root, photo);
        PathPolicy.RejectLink(reference);
        return new FileInfo(reference) is { Exists: true, Length: 64 } && File.ReadAllText(reference) is var known && IsDigest(known) ? known : null;
    }

    /// <summary>The digest of a photo's contents, read once and kept for as long as it's as it is, where it is.</summary>
    /// <param name="verifiedHash">What it has just been found to be, so that it needn't be read again.</param>
    internal static string Digest(string root, FileInfo photo, string? verifiedHash = null)
    {
        var reference = Reference(root, photo);
        var digest = verifiedHash ?? Known(root, photo);
        var save = digest is null || verifiedHash is not null;
        if (digest is null)
        {
            PathPolicy.RejectLink(photo.FullName);
            using var contents = new FileStream(photo.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            digest = Convert.ToHexStringLower(SHA256.HashData(contents));
        }
        digest = digest.ToLowerInvariant();
        if (save)
        {
            var part = reference + $".{Guid.NewGuid():N}.part";
            try
            {
                File.WriteAllText(part, digest);
                File.Move(part, reference, overwrite: true);
            }
            finally { File.Delete(part); }
        }
        return digest;
    }

    /// <summary>
    /// How long the videos in the camera roll are, by what their thumbnails are called. One that hasn't been read since it was
    /// moved or put back is told by its size and when it was taken, as long as nothing else has the same.
    /// </summary>
    internal sealed class Lengths(string root)
    {
        private readonly IReadOnlyDictionary<string, int> _seconds = Seconds(root);
        private ILookup<string, int>? _byPrefix;

        public int? Of(FileInfo video, bool alone)
        {
            if (_seconds.Count == 0) return null;
            _byPrefix ??= _seconds.ToLookup(one => PrefixOf(one.Key), one => one.Value, StringComparer.Ordinal);
            var alike = _byPrefix[Prefix(video)].ToArray();
            if (alike.Length == 0) return null;
            try
            {
                if (Known(root, video) is { } digest) return _seconds.TryGetValue(Prefix(video) + digest, out var seconds) ? seconds : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException) { }
            return alone && alike.Length == 1 ? alike[0] : null;
        }
    }

    /// <summary>When a photo was taken, which is when its file says it was last changed, in milliseconds since 1970.</summary>
    internal static long Milliseconds(FileInfo photo) => new DateTimeOffset(photo.LastWriteTimeUtc).ToUnixTimeMilliseconds();

    private static string FileName(string key, int? seconds) =>
        seconds is >= 0 ? string.Create(CultureInfo.InvariantCulture, $"{key}_{seconds}.jpg") : key + ".jpg";

    /// <summary>
    /// Keeps the one a phone sent with a photo that's just been put in place. It's a convenience: whatever's wrong with it,
    /// the photo has arrived.
    /// </summary>
    internal static void Keep(string root, FileInfo photo, int? seconds, string? sent, string? verifiedHash = null)
    {
        try
        {
            if (sent is null || sent.Length > MostBytes * 4 / 3 + 4) return;
            var jpeg = new byte[MostBytes + 3];
            if (!Convert.TryFromBase64String(sent, jpeg, out var length) || length > MostBytes || NotePictures.Ending(jpeg.AsSpan(0, length)) != ".jpg") return;
            var folder = Folder(root);
            var key = Prefix(photo) + Digest(root, photo, verifiedHash);
            var part = Path.Combine(folder, $"{Guid.NewGuid():N}.part.jpg");
            File.WriteAllBytes(part, jpeg[..length]);
            try { PutInPlace(part, Path.Combine(folder, FileName(key, seconds))); }
            finally { File.Delete(part); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException) { }
    }

    /// <summary>How long each video is whose thumbnail says, by <see cref="Key"/>.</summary>
    private static IReadOnlyDictionary<string, int> Seconds(string root)
    {
        var seconds = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            foreach (var path in Directory.EnumerateFiles(Folder(root), "*_*.jpg"))
            {
                var file = new FileInfo(path);
                if (file.LinkTarget is not null || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var name = Path.GetFileNameWithoutExtension(path);
                var at = name.IndexOf('_');
                if (int.TryParse(name.AsSpan(at + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var length)) seconds[name[..at]] = length;
            }
        }
        // They only say more about what's listed, which is listed either way.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException) { }
        return seconds;
    }

    /// <summary>
    /// The one of a photo or video, one of the account's files, opened already: made now if there isn't one, and null when this
    /// host can't make one.
    /// </summary>
    public async Task<string?> ForAsync(string root, FileStream photo, CancellationToken cancellationToken)
    {
        var source = new FileInfo(photo.Name);
        var folder = Folder(root);
        if ((!converter.Available || !IsPicture(source.Name)) && !Directory.EnumerateFiles(folder, Prefix(source) + "*.jpg").Any()) return null;
        var key = Key(root, source);
        var jpeg = Path.Combine(folder, key + ".jpg");
        if (Here(jpeg)) return jpeg;
        if (Directory.EnumerateFiles(folder, key + "_*.jpg").FirstOrDefault() is { } video && Here(video)) return video;
        if (!converter.Available || !IsPicture(source.Name)) return null;
        if (_failed.TryGetValue(jpeg, out var failed))
        {
            if (DateTime.UtcNow - failed < RetryAfter) return null;
            _failed.TryRemove(jpeg, out _);
        }
        var making = _making.GetOrAdd(jpeg, _ => new Lazy<Task>(() => MakeAsync(source.FullName, jpeg, folder)));
        try
        {
            // Somebody who stops waiting doesn't stop it being made: the next look finds it ready.
            await making.Value.WaitAsync(cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(error, "Couldn’t make a thumbnail of a photo");
            return null;
        }
        return Here(jpeg) ? jpeg : null;
    }

    /// <summary>Whether there's one here to be shown: never a link, which would show whatever it leads to.</summary>
    private static bool Here(string jpeg)
    {
        PathPolicy.RejectLink(jpeg);
        return File.Exists(jpeg);
    }

    private static bool IsPicture(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is not (".mov" or ".mp4" or ".m4v" or ".qt" or ".3gp" or ".3g2" or ".avi" or ".mkv" or ".webm"
            or ".mts" or ".m2ts" or ".mpg" or ".mpeg" or ".mp" or ".wmv");

    private async Task MakeAsync(string source, string jpeg, string folder)
    {
        await Task.Yield();
        var part = Path.Combine(folder, $"{Guid.NewGuid():N}.part.jpg");
        await _converting.WaitAsync();
        try
        {
            using var limit = new CancellationTokenSource(Limit);
            await converter.ConvertAsync(source, part, LongestSide, limit.Token);
            PutInPlace(part, jpeg);
        }
        catch
        {
            // Noted before it stops being made, so nobody asking in between starts it again.
            _failed[jpeg] = DateTime.UtcNow;
            throw;
        }
        finally
        {
            _converting.Release();
            _making.TryRemove(jpeg, out _);
            try { File.Delete(part); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Lets go, once a day at most, of those whose photos have been gone from the camera roll for <see cref="KeepAfter"/>: a
    /// photo somebody deleted for good isn't to be left here small. One put back from Trash meanwhile still has its own.
    /// </summary>
    /// <param name="photos">Everything in the camera roll.</param>
    public void Tidy(string root, IReadOnlyList<RollPhoto> photos)
    {
        var now = DateTime.UtcNow;
        if (_tidied.TryGetValue(root, out var last) && now - last < TimeSpan.FromDays(1)) return;
        _tidied[root] = now;
        try
        {
            var files = new DirectoryInfo(Folder(root)).EnumerateFiles().ToArray();
            var prefixes = files.Select(file => PrefixOf(Path.GetFileNameWithoutExtension(file.Name).Split('_')[0])).ToHashSet(StringComparer.Ordinal);
            var there = new HashSet<string>(StringComparer.Ordinal);
            var references = new HashSet<string>(StringComparer.Ordinal);
            // Of photos not read since they were moved or put back: any like it may be its own, so all of those stay.
            var unsure = new HashSet<string>(StringComparer.Ordinal);
            foreach (var photo in photos.Where(photo => prefixes.Contains(Prefix(photo.Size, photo.Taken))))
            {
                try
                {
                    var original = new FileInfo(PathPolicy.Resolve(root, photo.Path));
                    if (!original.Exists) continue;
                    if (Known(root, original) is { } digest) there.Add(Prefix(original) + digest);
                    else unsure.Add(Prefix(photo.Size, photo.Taken));
                    references.Add(Reference(root, original));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException)
                { unsure.Add(Prefix(photo.Size, photo.Taken)); }
            }
            foreach (var file in files)
                try
                {
                    // Nothing here makes one, and dating it would date what it leads to.
                    if (file.LinkTarget is not null || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (file.Name.EndsWith(".part.jpg", StringComparison.Ordinal))
                    {
                        // One an hour old was left by a host that stopped partway.
                        if (now - file.LastWriteTimeUtc > TimeSpan.FromHours(1)) file.Delete();
                        continue;
                    }
                    var key = Path.GetFileNameWithoutExtension(file.Name).Split('_')[0];
                    if (there.Contains(key))
                    {
                        if (file.LastWriteTimeUtc != Wanted) file.LastWriteTimeUtc = Wanted;
                    }
                    else if (unsure.Contains(PrefixOf(key))) continue;
                    else if (file.LastWriteTimeUtc == Wanted) file.LastWriteTimeUtc = now;
                    else if (now - file.LastWriteTimeUtc > KeepAfter) file.Delete();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            foreach (var reference in new DirectoryInfo(ReferenceFolder(root)).EnumerateFiles())
                if (reference.LinkTarget is null && !reference.Attributes.HasFlag(FileAttributes.ReparsePoint)
                    && !references.Contains(reference.FullName) && now - reference.LastWriteTimeUtc > KeepAfter) reference.Delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException)
        {
            logger.LogWarning(error, "Couldn’t tidy away old thumbnails");
        }
    }

    private static void PutInPlace(string part, string jpeg)
    {
        PathPolicy.RejectLink(jpeg);
        File.SetLastWriteTimeUtc(part, Wanted);
        File.Move(part, jpeg, overwrite: true);
    }

    private static string Folder(string root)
    {
        var folder = Path.Combine(Path.GetDirectoryName(PathPolicy.PrepareMetadata(root))!, FolderName);
        PathPolicy.RejectLink(folder);
        Directory.CreateDirectory(folder);
        return folder;
    }
}
