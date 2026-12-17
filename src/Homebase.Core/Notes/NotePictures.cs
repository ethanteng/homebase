using Homebase.Core.Providers;

namespace Homebase.Core.Notes;

/// <summary>
/// What a picture sent to a note is, read from how the file itself starts. A browser's word for it, or its name's
/// ending, is only somebody's claim, and the ending is what the file is sent as when it's shown.
/// </summary>
internal static class NotePictures
{
    private static readonly Dictionary<string, string[]> Endings = new(StringComparer.Ordinal)
    {
        [".jpg"] = [".jpg", ".jpeg"],
        [".heic"] = [".heic", ".heif"]
    };

    // The possible values returned by Ending, for finding an existing upload without reading its body again.
    public static IReadOnlyList<string> AcceptedEndings { get; } = [".jpg", ".png", ".gif", ".webp", ".avif", ".heic"];

    public static async Task<byte[]> StartAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var start = new byte[32];
        return start[..await file.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellationToken)];
    }

    /// <summary>The ending of a picture that starts like this, or null when it isn't one a note can hold.</summary>
    public static string? Ending(ReadOnlySpan<byte> start)
    {
        if (start.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return ".jpg";
        if (start.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])) return ".png";
        if (start.StartsWith("GIF87a"u8) || start.StartsWith("GIF89a"u8)) return ".gif";
        if (start.Length >= 12 && start.StartsWith("RIFF"u8) && start[8..].StartsWith("WEBP"u8)) return ".webp";
        // AVIF and HEIC are the same kind of file, told apart by what it says it is.
        if (start.Length >= 12 && start[4..].StartsWith("ftyp"u8))
        {
            for (var at = 8; at + 4 <= start.Length; at += at == 8 ? 8 : 4)
            {
                var brand = start.Slice(at, 4);
                if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8)) return ".avif";
                if (brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8) || brand.SequenceEqual("heim"u8)
                    || brand.SequenceEqual("heis"u8) || brand.SequenceEqual("hevc"u8)) return ".heic";
            }
        }
        return null;
    }

    /// <summary>What to call it: the name it came with, with an ending that says what it is.</summary>
    public static string Name(string? name, string ending, int longest)
    {
        var typed = (name ?? "").Replace('\\', '/');
        typed = typed[(typed.LastIndexOf('/') + 1)..];
        var its = Path.GetExtension(typed).ToLowerInvariant();
        var right = Endings.GetValueOrDefault(ending) is { } same ? same.Contains(its) : its == ending;
        var stem = EvernoteSource.Clean(Path.GetFileNameWithoutExtension(typed), longest);
        return (stem.Length == 0 ? "Picture" : stem) + (right ? its : ending);
    }
}
