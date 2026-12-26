using System.Formats.Tar;
using System.IO.Compression;

namespace Homebase.Core.Home;

/// <summary>
/// What OpenClaw connects to an Uncloud with (src/openclaw-plugin, docs/openclaw.md), as the package it installs. The host
/// hands it out itself, so the two always go together, and there's nothing to publish anywhere.
/// </summary>
public static class OpenClawPlugin
{
    private const string Prefix = "Homebase.Core.Home.openclaw/";
    private static readonly Lazy<byte[]> Made = new(Make);

    public static byte[] Package => Made.Value;

    private static byte[] Make()
    {
        var assembly = typeof(OpenClawPlugin).Assembly;
        using var made = new MemoryStream();
        using (var zip = new GZipStream(made, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var tar = new TarWriter(zip, TarEntryFormat.Ustar))
            foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(Prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
            {
                using var file = assembly.GetManifestResourceStream(name)!;
                tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "package/" + name[Prefix.Length..])
                {
                    DataStream = file,
                    Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                    ModificationTime = DateTimeOffset.UnixEpoch.AddYears(56)
                });
            }
        return made.ToArray();
    }
}
