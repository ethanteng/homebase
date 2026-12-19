using System.Security.Cryptography;
using System.Text;
using Homebase.Core.Notes;
using Homebase.Core.Pages;

namespace Homebase.Core;

/// <summary>A page as a connected app has left it, or as it was put back.</summary>
/// <param name="Html">The page as it is now.</param>
/// <param name="Kept">What the version before goes by in the bin, or null when it wasn't kept.</param>
internal sealed record WrittenPage(string Html, string? Kept);

/// <summary>
/// What connected apps do to notes, and undoing it (docs/connected-apps.md, Undoing). Unlike somebody's typing, each thing
/// an app does to a page leaves the version from before in the bin whatever went there lately, since it's what the change
/// is undone with.
/// </summary>
public sealed partial class LibraryService
{
    /// <summary>What a page says, apart from anything its head says of it, as a fingerprint: the same for as long as nobody changes it.</summary>
    internal static string Says(string html) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(NoteMarkdown.Body(html) ?? html)));

    /// <summary>
    /// Gives a page Uncloud saved another body, worked out from the one it has at that moment. An editor it's open in finds
    /// it changed, as if it had been on another computer.
    /// </summary>
    /// <param name="keep">Whether the version before is kept, given what the page is. It isn't when that's already been done.</param>
    internal async Task<WrittenPage> WriteBodyAsync(
        string path, Func<string, string> write, Func<string, bool> keep, CancellationToken cancellationToken) =>
        await WriteVersionAsync(path, (page, _) =>
        {
            if (NoteMarkdown.Body(page.Html) is not { } body)
                throw new LibraryException("Only notes made or changed in Uncloud can be changed.", "forbidden");
            return (TaskLines.Settle(write(body), today: null), null, keep(page.Html));
        }, cancellationToken);

    /// <summary>
    /// Puts the version of a page that's in the bin back in its place, and the one that's there in the bin, so that this can
    /// be undone the same way. Refused once the page isn't as it was left, since what's been typed since would go.
    /// </summary>
    /// <param name="kept">The version's name in the bin.</param>
    /// <param name="left">What the page says if nobody has changed it since (<see cref="Says"/>).</param>
    internal async Task<WrittenPage> SwapVersionAsync(string path, string kept, string left, CancellationToken cancellationToken) =>
        await WriteVersionAsync(path, (page, bin) =>
        {
            if (Says(page.Html) != left)
                throw new LibraryException("This note has been changed since, so that can’t be undone here. How it was before is in Trash.", "stale");
            var (_, record, item) = Chosen(bin, [kept])[0];
            var before = PageSource.Read(File.ReadAllBytes(item)).Html;
            // It may have had another name, and then so did the folder its pictures are in.
            var (was, now) = (Path.GetFileNameWithoutExtension(record.Path), Path.GetFileNameWithoutExtension(path));
            if (was != now) before = Repoint(before, was + PicturesSuffix, now + PicturesSuffix);
            return (NoteMarkdown.Body(before) ?? throw new LibraryException("How this note was can’t be read any more.", "unreadable"), kept, true);
        }, cancellationToken);

    /// <summary>
    /// Every file in My files as it is now, by where it is, with its size and when it was changed, and nothing opened. What
    /// browsing leaves out is left out here too, and so is whatever can't be looked at just then.
    /// </summary>
    internal IEnumerable<(string Path, long Size, long Changed)> Files(CancellationToken cancellationToken)
    {
        var folders = new Stack<DirectoryInfo>([new DirectoryInfo(PathPolicy.Resolve(root, ""))]);
        while (folders.TryPop(out var folder))
        {
            FileSystemInfo[] entries;
            try { entries = folder.GetFileSystemInfos("*", Countable); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (string, long, long)? found = null;
                try
                {
                    if (Unseen(entry)) continue;
                    if (entry is DirectoryInfo inside) folders.Push(inside);
                    else found = (Relative(entry.FullName), ((FileInfo)entry).Length, entry.LastWriteTimeUtc.Ticks);
                }
                // Gone since it was listed, or a name that isn't text.
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
                if (found is { } file) yield return file;
            }
        }
    }

    /// <summary>Where something in My files is on this computer, having checked it's nowhere else.</summary>
    internal string FullPath(string path) => PathPolicy.Resolve(root, path);

    /// <summary>Whether there's room for something of Uncloud's own that can do without.</summary>
    internal bool HasRoomFor(long bytes) => Space(root) is not { } report || report.FreeBytes > bytes + (1L << 30);

    /// <summary>A page that's in the bin, or null when it isn't any more.</summary>
    internal async Task<string?> KeptPageAsync(string kept, CancellationToken cancellationToken)
    {
        await _edits.WaitAsync(cancellationToken);
        try { return PageSource.Read(await File.ReadAllBytesAsync(Chosen(BinFolder(), [kept])[0].Item, cancellationToken)).Html; }
        catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException) { return null; }
        finally { _edits.Release(); }
    }

    /// <summary>Whether there's nothing at all in a folder, seen or unseen but for what macOS leaves in any.</summary>
    internal bool IsEmpty(string path)
    {
        var folder = PathPolicy.Resolve(root, path);
        return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).All(entry => Path.GetFileName(entry) == ".DS_Store");
    }

    /// <param name="write">The page's new body, what in the bin to let go of now that it's back, and whether to keep the version there is.</param>
    private async Task<WrittenPage> WriteVersionAsync(
        string path, Func<PageRead, string, (string Body, string? Used, bool Keep)> write, CancellationToken cancellationToken)
    {
        await _edits.WaitAsync(cancellationToken);
        string? temporary = null;
        try
        {
            temporary = Temporary();
            var fullPath = PathPolicy.Resolve(root, path);
            for (var attempt = 1; ; attempt++)
            {
                if (!File.Exists(fullPath)) throw new LibraryException("This note is no longer here.", "not_found");
                var item = new Item(Relative(fullPath), fullPath, IsDirectory: false);
                AwayFromImport([item], null, "changed");
                var before = PageSource.Read(await ReadPage(fullPath, cancellationToken));
                var bin = BinFolder();
                Purge(bin);
                var (body, used, keep) = write(before, bin);
                if (body == NoteMarkdown.Body(before.Html)) return new WrittenPage(before.Html, null);

                var page = PageDocument.Write(body, before.Html, item.Name, Clock.GetUtcNow());
                var bytes = Openable(page);
                NeedRoomFor(bytes.LongLength + (keep ? new FileInfo(fullPath).Length : 0), "delete something you don’t need");
                var trail = Trail(item.Relative, before.Tag);
                string? kept = null;
                if (await ReplaceAsync(temporary, fullPath, bytes, before.Tag, () =>
                    {
                        if (keep) kept = CopyToBin(bin, item);
                    }, cancellationToken))
                {
                    trail.Saved(PageSource.Tag(bytes), null, 0, "", Clock.GetUtcNow(), kept: true);
                    if (used is not null) Discard(bin, used);
                    return new WrittenPage(page, kept);
                }
                // Changed while it was being written, by a computer it syncs with: worked out again from that.
                if (attempt == 3) throw new LibraryException("This note is being changed somewhere else. Try again in a moment.", "busy");
            }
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
}
