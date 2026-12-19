using System.Text;
using Homebase.Core.Notes;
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
    /// How long a sitting goes on between one version of it that's kept and the next. Saved as it's typed, a page is
    /// replaced every few seconds by what the same person just wrote, and Trash isn't for that.
    /// </summary>
    public static readonly TimeSpan KeepOneOfASittingPer = TimeSpan.FromHours(1);

    /// <summary>Saves a page that isn't being saved as it's typed, and says which version it is now.</summary>
    public async Task<string> SavePageAsync(string path, string content, string? expected, CancellationToken cancellationToken) =>
        (await SavePageAsync(path, content, expected, sitting: null, number: 0, cancellationToken)).Tag;

    /// <summary>
    /// Saves what the editor sent as the page at <paramref name="path"/>, if the page is still the
    /// version tagged <paramref name="expected"/>: changed since — on a laptop it syncs with, say —
    /// it's left as it is, and the editor is told. Only pages Uncloud brought in or saved can be
    /// changed.
    /// </summary>
    /// <param name="sitting">
    /// Which open editor this is, for one that saves as it's typed (docs/notes.md, Saving as it's typed). A page changed
    /// since only by that editor's own saves, or by Uncloud ticking a line of it, is still saved: the first is a save
    /// whose answer was lost, and the second is made again to what arrived.
    /// </param>
    /// <param name="number">Which of that editor's saves this is, each more than the last, so one that arrives late undoes nothing.</param>
    /// <param name="making">
    /// Whether the editor is asking to have its note made, not having heard that it was. What it expects is then the version
    /// it was made as, and one that arrives after a later try is refused as a conflict, and not as a page that has changed.
    /// </param>
    /// <param name="today">The day it is where the editor is, for what repeats and was ticked in it to come back after.</param>
    /// <param name="supportsTaskPlans">Whether the editor preserves task times, repeats and ordering on a full-page save.</param>
    /// <param name="supportsTaskTurns">Whether it knows which day's turn one is that was moved. If it doesn't, they're kept for it.</param>
    /// <param name="supportsColumnWidths">Whether the editor preserves saved table column widths.</param>
    public async Task<SavedPage> SavePageAsync(
        string path, string content, string? expected, string? sitting, long number, CancellationToken cancellationToken,
        bool making = false, DateOnly? today = null, bool supportsTaskPlans = true,
        bool supportsTaskTurns = true, bool supportsColumnWidths = true)
    {
        if (string.IsNullOrEmpty(expected))
            throw new LibraryException("Open the page again, then make your change.", "stale");
        if (Encoding.UTF8.GetByteCount(content) > PageSource.Largest)
            throw new LibraryException("This page is too long to save here.", "too_large");
        sitting = Sitting(sitting);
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
                    "Uncloud can only edit pages imported from Evernote or Notion, or saved here.", "forbidden");
            var trail = Trail(item.Relative, before.Tag);
            var sent = PageSource.Tag(Encoding.UTF8.GetBytes(content));
            if (making && sitting is not null && trail.Late(sitting, number, sent))
                throw SavedAlready();
            var changes = trail.Since(expected, sitting, number, sent)
                ?? throw new LibraryException("This page changed since you opened it.", "stale");
            if (!supportsTaskPlans && TaskLines.Read(before.Html).Any(line =>
                line.Marks is { Time: not null } or { Repeat: not null } or { Order: not null }))
                throw new LibraryException("This version can’t save the to-dos in this note. Reload the page, or update the app.", "conflict");
            if (!supportsColumnWidths && PageMarkup.HasColumnWidths(before.Html))
                throw new LibraryException("This version can’t save the table widths in this note. Reload the page, or update the app.", "conflict");
            if (!supportsTaskTurns) body = TaskLines.KeepTurns(body, before.Html, changes);
            // Whatever repeats and was ticked in the editor has come back, which the editor hears of as it does of a tick elsewhere.
            var settled = TaskLines.Settle(body, today);
            var merged = changes.Aggregate(settled, (page, change) => TaskLines.Apply(page, change, loosely: true));

            var now = Clock.GetUtcNow();
            var bytes = Openable(PageDocument.Write(merged, before.Html, item.Name, now));
            var keepBefore = trail.Keeps(sitting, now);
            var bin = keepBefore ? BinFolder() : null;
            if (bin is not null)
            {
                Purge(bin);
                keepBefore = !BinnedLately(bin, item.Relative);
            }
            NeedRoomFor(bytes.LongLength + (keepBefore ? new FileInfo(fullPath).Length : 0), "remove something from the page");

            if (!await ReplaceAsync(temporary, fullPath, bytes, before.Tag, () =>
                {
                    if (keepBefore) CopyToBin(bin!, item);
                }, cancellationToken))
                throw new LibraryException("This page changed since you opened it.", "stale");
            var tag = PageSource.Tag(bytes);
            trail.Saved(tag, sitting, number, sent, now, kept: bin is not null);
            // One that saves its note by name knows what it is, so it won't ask for it to be made again.
            if (sitting is not null && _madeBy.TryGetValue(sitting, out var made))
                _madeBy[sitting] = made with { Number = Math.Max(made.Number, number), Done = made.Done || !making };
            return new SavedPage(tag, merged != body);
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
    /// Writes a page out of sight and puts it in place of the one there in one step, so the page is never missing:
    /// whatever syncs it sees it change. False, with nothing changed, when the page isn't the version expected any more:
    /// a laptop may have sent a newer one while this was written.
    /// </summary>
    /// <param name="before">Done once it's certain, just before the page is replaced.</param>
    private static async Task<bool> ReplaceAsync(
        string temporary, string fullPath, byte[] bytes, string expected, Action? before, CancellationToken cancellationToken)
    {
        PathPolicy.RejectLink(temporary);
        await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
        PathPolicy.RejectLink(fullPath);
        if (!File.Exists(fullPath) || PageSource.Tag(await ReadPage(fullPath, cancellationToken)) != expected) return false;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(fullPath));
        before?.Invoke();
        File.Move(temporary, fullPath, overwrite: true);
        return true;
    }

    /// <summary>
    /// Saves what the editor sent as a new page beside the one at <paramref name="path"/>, which is
    /// left as it is: for when that one changed while somebody was editing it, so neither is lost.
    /// Returns where the new one is, “Title copy.html” or the next free name.
    /// </summary>
    /// <param name="sitting">
    /// Which open editor is asking. The same one asking again to keep the same thing never heard that it was, and is told
    /// where it is rather than given another.
    /// </param>
    /// <param name="shareId">The edit link that authorized the request, or null for the owner.</param>
    public async Task<string> SavePageCopyAsync(
        string path, string content, CancellationToken cancellationToken, string? sitting = null, string? shareId = null) =>
        (await KeepPageCopyAsync(path, content, cancellationToken, sitting, shareId)).Path;

    /// <summary>The same, saying too whether it's kept now or was before.</summary>
    public async Task<KeptCopy> KeepPageCopyAsync(
        string path, string content, CancellationToken cancellationToken, string? sitting, string? shareId)
    {
        if (Encoding.UTF8.GetByteCount(content) > PageSource.Largest)
            throw new LibraryException("This page is too long to save here.", "too_large");
        sitting = Sitting(sitting);
        var body = PageMarkup.Render(content);
        var contentTag = sitting is null ? null : PageSource.Tag(Encoding.UTF8.GetBytes(content));

        await _edits.WaitAsync(cancellationToken);
        string? temporary = null;
        try
        {
            var fullPath = PathPolicy.Resolve(root, path);
            // The page it was beside can have gone since, but a retry still belongs to that source and edit link.
            var asked = (Relative(fullPath), shareId, sitting, contentTag);
            if (sitting is not null && _copies.TryGetValue(asked, out var kept) && File.Exists(PathPolicy.Resolve(root, kept)))
                return new KeptCopy(kept, Made: false);
            temporary = Temporary();
            if (!File.Exists(fullPath)) throw new LibraryException("This page is no longer here.", "not_found");
            var folder = Path.GetDirectoryName(fullPath)!;
            AwayFromImport([], folder, "added");
            var before = PageSource.Read(await ReadPage(fullPath, cancellationToken));
            if (!before.Editable)
                throw new LibraryException(
                    "Uncloud can only edit pages imported from Evernote or Notion, or saved here.", "forbidden");

            var name = Path.GetFileName(fullPath);
            var bytes = Openable(PageDocument.Write(body, before.Html, name, DateTimeOffset.UtcNow, copied: true));
            NeedRoomFor(bytes.LongLength, "remove something from the page");
            PathPolicy.RejectLink(temporary);
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(fullPath));
            var placed = Relative(Path.Combine(folder, Place(temporary, folder, name, isDirectory: false, copy: true)));
            if (sitting is not null)
            {
                if (_copies.Count >= TrailsKept) _copies.Clear();
                _copies[asked] = placed;
            }
            return new KeptCopy(placed, Made: true);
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
    /// A page as it's written, refused when it's longer than one that can be opened again. What's written is longer than
    /// what was sent, so a page that only just fitted could otherwise be saved once and never after.
    /// </summary>
    private static byte[] Openable(string page)
    {
        var bytes = new UTF8Encoding(false).GetBytes(page);
        return bytes.LongLength <= PageSource.Largest
            ? bytes
            : throw new LibraryException("This page is too long to save here.", "too_large");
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
            throw new LibraryException("This page is too long to open here. Download it instead.", "too_large");
        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous);
        var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length > PageSource.Largest)
            throw new LibraryException("This page is too long to open here. Download it instead.", "too_large");
        return buffer.ToArray();
    }
}
