using System.Text;
using Homebase.Core.Pages;

namespace Homebase.Core;

/// <summary>
/// Pages: the web pages Uncloud brings in from Evernote and Notion, read for the app to show, and
/// saved again once somebody has changed one. A page is saved in place, so a link to it, the import
/// that brought it and the computers it syncs with all go on finding it where it was; the version
/// before goes to the bin.
/// </summary>
public sealed partial class LibraryService
{
    /// <summary>
    /// How long after one version of a page went to the bin the next save leaves it out, so a page
    /// saved now and then while somebody works on it doesn't fill the bin with nearly the same thing.
    /// </summary>
    public static readonly TimeSpan KeepOneVersionPer = TimeSpan.FromMinutes(10);

    /// <summary>A page in My files, read for showing: its text, where it came from, and a tag for this version.</summary>
    public async Task<PageRead> ReadPageAsync(string path, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var fullPath = PathPolicy.Resolve(root, path);
            if (!File.Exists(fullPath)) throw new LibraryException("This page is no longer available.", "not_found");
            return PageSource.Read(await ReadPage(fullPath, cancellationToken));
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Saves what the editor sent as the page at <paramref name="path"/>, if the page is still the
    /// version tagged <paramref name="expected"/>: changed since — on a laptop it syncs with, say —
    /// it's left as it is, and the editor is told. Only pages Uncloud brought in or saved can be
    /// changed. Returns the new version's tag.
    /// </summary>
    public async Task<string> SavePageAsync(string path, string content, string? expected, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(expected))
            throw new LibraryException("Open the page again, then make your change.", "stale");
        if (Encoding.UTF8.GetByteCount(content) > PageSource.Largest)
            throw new LibraryException("This page is too long to save here.", "too_large");
        // Read before taking a turn: it touches nothing on the disk.
        var body = PageMarkup.Render(content);

        await _edits.WaitAsync(cancellationToken);
        string? temporary = null;
        try
        {
            // Inside the turn, so a drive that's gone since the page was opened gives the turn back.
            temporary = Temporary();
            var fullPath = PathPolicy.Resolve(root, path);
            if (!File.Exists(fullPath)) throw new LibraryException("This page is no longer here.", "not_found");
            var item = new Item(Relative(fullPath), fullPath, IsDirectory: false);
            AwayFromImport([item], null, "changed");

            var before = PageSource.Read(await ReadPage(fullPath, cancellationToken));
            if (!before.Editable)
                throw new LibraryException(
                    "Uncloud can only change the pages it brought in from Evernote or Notion, and pages saved here.", "forbidden");
            if (before.Tag != expected)
                throw new LibraryException("This page changed since you opened it.", "stale");

            var bytes = new UTF8Encoding(false).GetBytes(PageDocument.Write(body, before.Html, item.Name, DateTimeOffset.UtcNow));
            var bin = BinFolder();
            Purge(bin);
            var keepBefore = !BinnedLately(bin, item.Relative);
            NeedRoomFor(bytes.LongLength + (keepBefore ? new FileInfo(fullPath).Length : 0), "take something out of the page");

            PathPolicy.RejectLink(temporary);
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(fullPath));

            // Looked at again just before: a laptop may have sent a newer one while this was written.
            PathPolicy.RejectLink(fullPath);
            if (!File.Exists(fullPath) || PageSource.Tag(await ReadPage(fullPath, cancellationToken)) != expected)
                throw new LibraryException("This page changed since you opened it.", "stale");
            if (keepBefore) CopyToBin(bin, item);
            // Replaced in one step, so the page is never missing: whatever syncs it sees it change.
            File.Move(temporary, fullPath, overwrite: true);
            return PageSource.Tag(bytes);
        }
        finally
        {
            try
            {
                if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
            }
            finally { _edits.Release(); }
        }
    }

    /// <summary>
    /// Saves what the editor sent as a new page beside the one at <paramref name="path"/>, which is
    /// left as it is: for when that one changed while somebody was editing it, so neither is lost.
    /// Returns where the new one is, “Title copy.html” or the next free name.
    /// </summary>
    public async Task<string> SavePageCopyAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (Encoding.UTF8.GetByteCount(content) > PageSource.Largest)
            throw new LibraryException("This page is too long to save here.", "too_large");
        var body = PageMarkup.Render(content);

        await _edits.WaitAsync(cancellationToken);
        string? temporary = null;
        try
        {
            temporary = Temporary();
            var fullPath = PathPolicy.Resolve(root, path);
            if (!File.Exists(fullPath)) throw new LibraryException("This page is no longer here.", "not_found");
            var folder = Path.GetDirectoryName(fullPath)!;
            AwayFromImport([], folder, "added");
            var before = PageSource.Read(await ReadPage(fullPath, cancellationToken));
            if (!before.Editable)
                throw new LibraryException(
                    "Uncloud can only change the pages it brought in from Evernote or Notion, and pages saved here.", "forbidden");

            var name = Path.GetFileName(fullPath);
            var bytes = new UTF8Encoding(false).GetBytes(PageDocument.Write(body, before.Html, name, DateTimeOffset.UtcNow));
            NeedRoomFor(bytes.LongLength, "take something out of the page");
            PathPolicy.RejectLink(temporary);
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(fullPath));
            var placed = Place(temporary, folder, name, isDirectory: false, copy: true);
            return Relative(Path.Combine(folder, placed));
        }
        finally
        {
            try
            {
                if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
            }
            finally { _edits.Release(); }
        }
    }

    /// <summary>Where a page is written before it's put in place: out of sight, on the same drive.</summary>
    private string Temporary() =>
        Path.Combine(Path.GetDirectoryName(PathPolicy.PrepareMetadata(root))!, $"page.{Guid.NewGuid():N}.tmp");

    /// <summary>The bytes of a page, or a refusal when it's too long to be one Uncloud opens.</summary>
    private static async Task<byte[]> ReadPage(string fullPath, CancellationToken cancellationToken)
    {
        if (!PageSource.IsPage(fullPath))
            throw new LibraryException("Only web pages open here.", "unreadable");
        if (new FileInfo(fullPath).Length > PageSource.Largest)
            throw new LibraryException("This page is too long to open here. Download it to open it.", "too_large");
        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous);
        var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length > PageSource.Largest)
            throw new LibraryException("This page is too long to open here. Download it to open it.", "too_large");
        return buffer.ToArray();
    }
}
