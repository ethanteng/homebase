using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Homebase.Core;

/// <summary>
/// Files sent from the browser of whoever is signed in: from the computer or phone in front of them,
/// into their own folder on this host and nobody else's.
///
/// An upload arrives a file per request, so one that is stopped, or whose browser goes away, would
/// otherwise leave half a folder behind. Each is gathered instead in a folder of its own under the
/// account's <c>.homebase</c> — out of sight, never copied or synced, and on the same drive — and
/// moved into My files whole once the last file is in, the way a copy is. One whose page went away
/// partway is kept for a while, so that adding the same files again sends only what hadn't arrived.
/// </summary>
public sealed partial class LibraryService
{
    /// <summary>
    /// How long an upload nothing has arrived for is kept. Long enough for a slow connection to
    /// carry on; not so long that a tab closed partway holds on to its share of the drive.
    /// </summary>
    public static readonly TimeSpan KeepAbandonedUploadsFor = TimeSpan.FromDays(1);

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex UploadId();

    /// <summary>How often, in bytes written, a file arriving asks the drive again how much room is left.</summary>
    private const int AskDriveEvery = 1024 * 1024;

    /// <summary>How many files one account can have arriving at once.</summary>
    public const int ReceivingAtOnce = 8;

    private readonly SemaphoreSlim _receiving = new(ReceivingAtOnce, ReceivingAtOnce);

    /// <summary>How many files are arriving now for each upload, by its id.</summary>
    private readonly ConcurrentDictionary<string, int> _arriving = new();

    /// <summary>
    /// How long a file can go with nothing more of it arriving before it's given up on. A connection
    /// can go without either end hearing of it, and the file would otherwise wait for the rest of
    /// itself for ever, holding one of the account's turns. Shorter than the page waits before trying
    /// a file again, so the turn is back by then.
    /// </summary>
    public TimeSpan StalledAfter { get; init; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// How long an upload still counts as arriving after a file has, while nothing else is arriving
    /// yet. The next file isn't asked for until this one has been answered, so there's always a gap —
    /// a round trip, and on a slow tunnel that can be a few seconds. Without this, a page that asked
    /// in that gap would be told the upload had stopped, and could throw away one that's still going.
    /// Longer, too, than the page waits between tries of a file Uncloud didn't answer, half a minute,
    /// so a page still trying isn't taken for one that has gone. Adding the same files again doesn't
    /// wait out this gap: only a file actually arriving blocks that.
    /// </summary>
    public TimeSpan StillArrivingFor { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// When an upload with nothing in flight stops counting as arriving, by its id, in
    /// <see cref="Environment.TickCount64"/>.
    /// </summary>
    private readonly ConcurrentDictionary<string, long> _quietUntil = new();

    /// <summary>Where an upload is going, kept in it so it can still be put there once the page that began it has gone.</summary>
    private sealed record Intent(string? Destination, bool Merge);

    /// <summary>The name of the file in an upload saying where it's going: hidden, so it's never sent or placed.</summary>
    private const string IntentFile = ".upload.json";

    /// <summary>Starts an upload of files nothing is known of beforehand, which is never one picked up again.</summary>
    /// <returns>The id every file in this upload is sent under.</returns>
    public async Task<string> BeginUploadAsync(string? destination, long bytes, CancellationToken cancellationToken) =>
        (await BeginUploadAsync(destination, bytes, merge: false, files: null, cancellationToken)).Id;

    /// <summary>
    /// Starts an upload into <paramref name="destination"/>, refusing up front one the drive has no
    /// room for or that would land where an import is writing, rather than after it has been sent.
    /// When the same files were being added before and didn't all arrive, that upload is picked up
    /// instead, with which of them are there already, so that only the rest is sent.
    /// </summary>
    /// <param name="bytes">What the browser says it is about to send, all of it together.</param>
    /// <param name="merge">Whether it's to be finished by bringing what's there up to date, kept for after the page has gone.</param>
    /// <param name="files">What the browser is about to send, which is how an upload of the same files is found.</param>
    /// <param name="into">
    /// Where it goes when that's a folder in somebody else's files, which whoever asks may add to. It's gathered here all the
    /// same, so it's theirs to carry on with or throw away until it's there, and <paramref name="destination"/> is what that
    /// folder is known to them by.
    /// </param>
    public async Task<BegunUpload> BeginUploadAsync(
        string? destination, long bytes, bool merge, IReadOnlyList<UploadFile>? files, CancellationToken cancellationToken,
        UploadInto? into = null)
    {
        await _edits.WaitAsync(cancellationToken);
        try
        {
            var library = into?.Library ?? this;
            var folder = library.Folder(into is null ? destination : into.Path);
            library.AwayFromImport([], folder, "added");
            // Gathered on the drive it's going to, which is why only one gathered there before is picked up again.
            var uploads = UploadsFolder(SideOf(folder));
            PurgeUploads(uploads);
            var resumed = files is null ? null : Resumable(uploads, files);
            // What arrived before is on the drive already; only the rest needs room.
            NeedRoomFor(Math.Max(bytes - (resumed?.Bytes ?? 0), 0), "add less at once", uploads);
            var id = resumed?.Id ?? Guid.NewGuid().ToString("N");
            var upload = Path.Combine(uploads, id);
            Directory.CreateDirectory(upload);
            // Picked up again, it goes where it's being added now and is finished the way chosen now.
            var intent = Path.Combine(upload, IntentFile);
            PathPolicy.RejectLink(intent);
            File.WriteAllText(intent, JsonSerializer.Serialize(new Intent(into is null ? Relative(folder) : destination, merge), RecordFormat));
            return new BegunUpload(id, resumed?.Arrived ?? [], resumed?.Partly ?? []);
        }
        finally { _edits.Release(); }
    }

    /// <summary>
    /// An upload nobody finished — its page closed partway, or its connection gave out — every file of
    /// which is among <paramref name="files"/>, the same size and last changed at the same time: the
    /// same files being added again, of which only the rest need be sent. Where it was going before
    /// doesn't matter; the same files are the same files. One with a file arriving now is a page still
    /// sending it, and is left to that page. One that only just finished a file is not: the page that
    /// was sending it may have given up, and adding the same files again shouldn't have to wait.
    /// </summary>
    private (string Id, List<string> Arrived, List<PartArrived> Partly, long Bytes)? Resumable(
        string uploads, IReadOnlyList<UploadFile> files)
    {
        // Compared as the same characters however they were composed: a Mac's names often aren't
        // composed the way the browser's are.
        var sending = new Dictionary<string, UploadFile>(StringComparer.Ordinal);
        foreach (var file in files)
            if (file.Path is { Length: > 0 } path) sending.TryAdd(path.Normalize(NormalizationForm.FormC), file);
        if (sending.Count == 0) return null;
        // The latest first: the one most likely to be what's being added again.
        var candidates = new DirectoryInfo(uploads).EnumerateDirectories()
            .Where(upload => UploadId().IsMatch(upload.Name) && upload.LinkTarget is null && !Arriving(upload.Name) && !IsPhonePhoto(upload.FullName))
            .OrderByDescending(upload => upload.LastWriteTimeUtc)
            .ToArray();
        foreach (var upload in candidates)
        {
            List<string>? arrived = [];
            List<PartArrived> partly = [];
            long bytes = 0;
            try
            {
                var whole = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (path, there) in ArrivedIn(upload.FullName))
                {
                    var same = path.Normalize(NormalizationForm.FormC);
                    if (!sending.TryGetValue(same, out var file)
                        || file.Bytes != there.Length || When(file.Modified) is not { } changed
                        || (there.LastWriteTimeUtc - changed.UtcDateTime).Duration() > SameTime)
                    {
                        // Something in it isn't being sent now, so finishing it would add that too.
                        arrived = null;
                        break;
                    }
                    arrived.Add(file.Path!);
                    whole.Add(same);
                    bytes += there.Length;
                }
                if (arrived is null) continue;
                // Files sent in pieces of which only the start arrived: the same file carries on from there.
                var parts = new DirectoryInfo(Path.Combine(upload.FullName, ".parts"));
                var pieces = parts.Exists && parts.LinkTarget is null
                    ? parts.EnumerateFiles("*.piece").Where(piece => piece.LinkTarget is null)
                        .ToDictionary(piece => piece.Name, piece => piece.Length, StringComparer.Ordinal)
                    : [];
                if (pieces.Count > 0)
                    foreach (var (same, file) in sending)
                        if (!whole.Contains(same)
                            && pieces.TryGetValue(PieceName(same, file.Bytes, When(file.Modified)?.ToUnixTimeMilliseconds()), out var some)
                            && Short(some, file.Bytes) is > 0 and var usable)
                        {
                            partly.Add(new PartArrived(file.Path!, usable));
                            bytes += usable;
                        }
            }
            // Finished or thrown away while it was looked at.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            if (arrived.Count > 0 || partly.Count > 0) return (upload.Name, arrived, partly, bytes);
        }
        return null;
    }

    /// <summary>
    /// The uploads begun and never finished, with what of each arrived, for as long as they're kept:
    /// a page closed partway, or a connection that gave out. One with nothing in it isn't listed,
    /// having nothing to keep. One with a file arriving now, or that just finished one, is still being
    /// sent — by another page, perhaps — and says so, so it isn't offered to be thrown away in the
    /// gap before the next file.
    /// </summary>
    public IReadOnlyList<UnfinishedUpload> UnfinishedUploads(CancellationToken cancellationToken)
    {
        var cutoff = DateTime.UtcNow - KeepAbandonedUploadsFor;
        var unfinished = new List<UnfinishedUpload>();
        foreach (var upload in Drives().SelectMany(drive => new DirectoryInfo(UploadsFolder(drive)).EnumerateDirectories()))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Past its time it's as good as gone: the next upload begun clears it away.
            if (!UploadId().IsMatch(upload.Name) || upload.LinkTarget is not null || upload.LastWriteTimeUtc < cutoff) continue;
            // A phone carries on with its photos by itself.
            if (IsPhonePhoto(upload.FullName)) continue;
            try
            {
                var files = 0;
                long bytes = 0;
                foreach (var (_, file) in ArrivedIn(upload.FullName))
                {
                    files++;
                    bytes += file.Length;
                }
                // Files sent in pieces of which only the start arrived: adding the same file again carries on.
                var partly = 0;
                long partlyBytes = 0;
                var partlyNames = new List<string>();
                foreach (var (piece, path) in PiecesIn(Path.Combine(upload.FullName, ".parts")))
                {
                    var some = new FileInfo(piece) is { Exists: true } there ? there.Length : 0;
                    if (some == 0) continue;
                    partly++;
                    partlyBytes += some;
                    partlyNames.Add(path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? path);
                }
                if (files == 0 && partly == 0) continue;
                var names = Gathered(upload.FullName).Select(entry => entry.Name)
                    .Concat(partlyNames).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                Intent? intent = null;
                try { intent = JsonSerializer.Deserialize<Intent>(File.ReadAllText(Path.Combine(upload.FullName, IntentFile)), RecordFormat); }
                // Begun before uploads said where they were going, it can still be picked up, but not put anywhere by itself.
                catch (Exception error) when (error is FileNotFoundException or JsonException) { }
                var lastArrived = new DateTimeOffset(upload.LastWriteTimeUtc, TimeSpan.Zero);
                unfinished.Add(new UnfinishedUpload(upload.Name, intent?.Destination, intent?.Merge ?? false, names, files, bytes,
                    lastArrived, lastArrived + KeepAbandonedUploadsFor, ShownArriving(upload.Name), partly, partlyBytes));
            }
            // Finished or thrown away while it was looked at.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return unfinished.OrderByDescending(upload => upload.LastArrived).ToArray();
    }

    /// <summary>Every file that has arrived whole in an upload, by its path in it: not the parts still arriving, which are hidden.</summary>
    private static IEnumerable<(string Path, FileInfo File)> ArrivedIn(string upload)
    {
        var folders = new Stack<(DirectoryInfo Folder, string Above)>([(new DirectoryInfo(upload), "")]);
        while (folders.TryPop(out var next))
            foreach (var entry in next.Folder.EnumerateFileSystemInfos("*", Children))
            {
                if (Unseen(entry)) continue;
                var path = next.Above.Length == 0 ? entry.Name : $"{next.Above}/{entry.Name}";
                if (entry is DirectoryInfo folder) folders.Push((folder, path));
                else yield return (path, (FileInfo)entry);
            }
    }

    private bool Arriving(string id) => _arriving.TryGetValue(id, out var count) && count > 0;

    /// <summary>
    /// Whether a page should be told this upload is still being sent: a file is arriving now, or the
    /// last request for one just ended and the next hasn't started. That gap is
    /// <see cref="StillArrivingFor"/> — a minute, longer than the half-minute a page waits between
    /// tries — so a page still trying isn't offered to be thrown away.
    /// </summary>
    private bool ShownArriving(string id) => Arriving(id) || RecentlyQuiet(id);

    /// <summary>
    /// The gap after the last in-flight request ends, whether the file arrived or the attempt failed,
    /// during which <see cref="ShownArriving"/> stays true.
    /// </summary>
    private void NoteQuiet(string id)
    {
        var grace = StillArrivingFor;
        if (grace <= TimeSpan.Zero) return;
        _quietUntil[id] = Environment.TickCount64 + (long)grace.TotalMilliseconds;
    }

    private bool RecentlyQuiet(string id)
    {
        if (!_quietUntil.TryGetValue(id, out var until)) return false;
        if (Environment.TickCount64 < until) return true;
        _quietUntil.TryRemove(new(id, until));
        return false;
    }

    /// <summary>
    /// Keeps one file of an upload, at <paramref name="path"/> inside it: its name alone, or where it
    /// sits in a folder being uploaded. The same rules as anywhere in My files apply to that path.
    /// Sending a file again replaces what arrived of it before, so a failed one can simply be retried.
    /// </summary>
    /// <param name="length">How long the browser says the file is, when it says.</param>
    /// <param name="modified">When the file was last changed where it came from, which is the date people sort by.</param>
    /// <returns>How many bytes arrived.</returns>
    public async Task<long> ReceiveAsync(
        string? id, string? path, Stream content, long? length, DateTimeOffset? modified, CancellationToken cancellationToken)
    {
        // Not a turn of the edits: files arrive several at a time and an upload can take hours, and
        // nothing else reaches into the folder an upload is gathered in.
        var upload = Upload(id);
        var target = FileIn(upload, path);
        TakeReceivingTurn(id!);
        try
        {
            // A retry: what arrived of this file before is replaced, so it goes first and its room with it.
            if (File.Exists(target)) File.Delete(target);
            if (length is { } expected) NeedRoomFor(expected, "add less at once", upload);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            // Written somewhere of its own and moved into place once whole, so nothing else ever sees
            // it half-written: not a retry of it still arriving, which writes somewhere of its own too,
            // nor finishing the upload, which leaves this hidden folder behind.
            var arriving = Path.Combine(Parts(upload), Guid.NewGuid().ToString("N"));
            try
            {
                long written;
                await using (var file = new FileStream(arriving, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                    written = await TakeInAsync(content, file, upload, target, cancellationToken, cancellationToken);
                if (length is { } promised && written != promised)
                    throw new LibraryException(
                        $"Only part of “{Path.GetFileName(target)}” arrived. Try adding it again.", "unavailable");
                PutInPlace(arriving, target, modified);
                // Somebody is still sending to it, so it isn't one to clear away.
                Directory.SetLastWriteTimeUtc(upload, DateTime.UtcNow);
                return written;
            }
            catch
            {
                // Half a file is worse than none: it would look like the whole thing once placed. Its
                // folder is gone already if the upload was stopped or finished while it arrived.
                try { File.Delete(arriving); }
                catch (DirectoryNotFoundException) { }
                throw;
            }
        }
        finally { GiveBackReceivingTurn(id!); }
    }

    /// <summary>
    /// Keeps one piece of a file too big to send in one go — a notebook exported from Evernote, a
    /// long video — that is <paramref name="size"/> bytes in all, of which this request carries what
    /// starts at <paramref name="offset"/>. Over a connection that drops now and then, a file sent
    /// whole might never get there: each drop would start it again from nothing. Sent in pieces, a
    /// drop costs only what was on its way, because what arrived before it is kept: the piece is
    /// written after it, over anything of an earlier try at this same piece. The file is moved into
    /// place once the last of it is in, and until then is out of sight in the upload's hidden
    /// <c>.parts</c>, so finishing the upload never picks up half of one.
    /// </summary>
    /// <param name="length">How long the browser says this piece is, when it says.</param>
    /// <returns>How many bytes of this piece arrived.</returns>
    public async Task<long> ReceivePieceAsync(
        string? id, string? path, Stream content, long? length, DateTimeOffset? modified, long offset, long size,
        CancellationToken cancellationToken)
    {
        var upload = Upload(id);
        var target = FileIn(upload, path);
        var name = Path.GetFileName(target);
        if (offset < 0 || offset > size || length is { } said && (said < 0 || offset + said > size))
            throw new LibraryException($"That isn’t part of “{name}”.");
        TakeReceivingTurn(id!);
        var piece = Path.Combine(upload, ".parts", PieceName(path!, size, modified));
        Turn? turn = null;
        CancellationTokenSource? holder = null;
        try
        {
            // An earlier try at this file whose connection went without this end hearing gives way.
            (turn, holder) = await TakeFileTurnAsync(piece, cancellationToken);
            // Already given way — a newer try queued while this one waited for its turn. Stopping here,
            // before the file is cut back to this try's offset: that cut would throw away bytes the newer
            // try is about to carry on from, and this try then failing would leave a hole.
            if (holder.IsCancellationRequested)
            {
                if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
                throw new LibraryException($"“{name}” is being sent again, so this attempt stopped.", "timeout");
            }
            // The last piece arrived before and only the answer was lost: the file is whole already.
            if (offset > 0 && !File.Exists(piece) && Whole(target, size, modified)) return 0;
            // Starting again from the beginning: whatever is there from before goes first, and its room with it.
            if (offset == 0 && File.Exists(target)) File.Delete(target);
            NeedRoomFor(size - offset, "add less at once", upload);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(piece)) BeginPiece(upload, piece, path!);
            long written;
            await using (var file = new FileStream(piece, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                if (file.Length < offset)
                    throw new LibraryException(
                        $"Some of “{name}” that had arrived is missing. Add it again, and only what’s missing is sent.", "conflict");
                // Anything past where this piece starts is from an earlier try at it, cut off partway.
                file.SetLength(offset);
                file.Seek(offset, SeekOrigin.Begin);
                written = await TakeInAsync(content, file, upload, target, holder.Token, cancellationToken);
            }
            if (length is { } promised && written != promised)
                // Tried again, from the start of this piece: what came before it is still here.
                throw new LibraryException($"Only part of “{name}” arrived. It’s being sent again.", "timeout");
            if (offset + written > size)
            {
                File.Delete(piece);
                File.Delete(Named(piece));
                throw new LibraryException($"More of “{name}” arrived than expected. Add it again.");
            }
            if (offset + written == size)
            {
                PutInPlace(piece, target, modified);
                File.Delete(Named(piece));
            }
            Directory.SetLastWriteTimeUtc(upload, DateTime.UtcNow);
            return written;
        }
        finally
        {
            if (turn is not null) GiveBackFileTurn(piece, turn, holder!);
            GiveBackReceivingTurn(id!);
        }
    }

    /// <summary>
    /// How much of a file being sent in pieces is here: what a page asks after a piece went
    /// unanswered, so it carries on from there rather than from the start of that piece. All of it
    /// only once it's in its place in the upload — whole, with only the answer to its last piece lost.
    /// </summary>
    public long PieceArrived(string? id, string? path, long size, DateTimeOffset? modified)
    {
        var upload = Upload(id);
        var target = FileIn(upload, path);
        var piece = new FileInfo(Path.Combine(upload, ".parts", PieceName(path!, size, modified)));
        if (piece.Exists && piece.LinkTarget is null) return Short(piece.Length, size);
        return Whole(target, size, modified) ? size : 0;
    }

    /// <summary>
    /// How much of a file still arriving in pieces to say is here: never all of it. Every byte may
    /// have been written and the request stopped — or Uncloud restarted — before it was moved into
    /// place, and a file said to be whole there would never be sent the last of, nor be in the upload
    /// when it's finished. Its last byte sent again moves it into place.
    /// </summary>
    private static long Short(long arrived, long size) => Math.Max(0, Math.Min(arrived, size - 1));

    /// <summary>
    /// Where a file of an upload goes: <paramref name="path"/> inside it, refused by the same rules
    /// as anywhere in My files, before it goes anywhere near the drive.
    /// </summary>
    private string FileIn(string upload, string? path)
    {
        // Before the path goes anywhere near the drive, which would answer a name longer than it takes
        // with an error that reads as the drive having gone. Another device can allow one: a name in
        // Chinese, say, takes three bytes a character here.
        foreach (var part in (path ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (Encoding.UTF8.GetByteCount(part) > MaxNameBytes)
                throw new LibraryException($"“{part}” has a name too long for this Uncloud’s drive, so it can’t be added.");
        var target = PathPolicy.Resolve(upload, path,
            "This upload is no longer here. Start it again.",
            "A file can only go inside the folder it’s being added to.",
            "Names starting with a dot are hidden in Uncloud, so they can’t be added.");
        if (target == upload) throw new LibraryException("Say which file this is.");
        if (Directory.Exists(target))
            throw new LibraryException($"“{Path.GetFileName(target)}” is a folder in this upload already.", "conflict");
        // A drive that ignores capitals — a Mac's, usually — has one place for “photo.jpg” and
        // “Photo.jpg”, which a computer that doesn't can send side by side. The second is refused
        // rather than written over the first. The same name sent again is only ever a retry.
        if (TakenByAnother(target)) throw Indistinct(target);
        return target;
    }

    /// <summary>
    /// One of the account's turns at a file arriving, counted so that one still arriving is never
    /// picked up by another page, nor said to have stopped.
    /// </summary>
    private void TakeReceivingTurn(string id)
    {
        // A few at a time, which is all the page ever sends. Each file asks the drive how much room is
        // left only every so often, so without a limit enough small ones at once could all see the
        // same free space and, between them, take the room held back.
        if (!_receiving.Wait(0))
            throw new LibraryException("Too many files are arriving at once. Wait for some to finish, then try again.", "busy");
        _arriving.AddOrUpdate(id, 1, (_, count) => count + 1);
    }

    private void GiveBackReceivingTurn(string id)
    {
        // The last file to finish opens the gap before the next. Still say it's arriving, so a
        // page that asks in that gap doesn't offer to throw a live upload away.
        if (_arriving.AddOrUpdate(id, 0, (_, count) => count - 1) == 0 && _arriving.TryRemove(new(id, 0)))
            NoteQuiet(id);
        _receiving.Release();
    }

    /// <summary>
    /// Starts the file a file sent in pieces is written to, with its path written beside it: a piece's
    /// own name says nothing about which file it is, and the page that went away needs to be told what
    /// of which file arrived. Any other version of the same file in this upload — changed since an
    /// earlier try, so with a name of its own — goes: this one takes its place.
    /// </summary>
    private static void BeginPiece(string upload, string piece, string path)
    {
        var parts = Parts(upload);
        var same = path.Normalize(NormalizationForm.FormC);
        foreach (var (other, otherPath) in PiecesIn(parts))
            if (other != piece && otherPath.Normalize(NormalizationForm.FormC) == same)
            {
                File.Delete(other);
                File.Delete(Named(other));
            }
        var named = Named(piece);
        PathPolicy.RejectLink(named);
        File.WriteAllText(named, path);
    }

    /// <summary>Where the path of the file a piece file is part of is written.</summary>
    private static string Named(string piece) => Path.ChangeExtension(piece, ".path");

    /// <summary>The files sent in pieces in an upload's <c>.parts</c> that haven't been put in place, each with its path in the upload.</summary>
    private static IEnumerable<(string Piece, string Path)> PiecesIn(string parts)
    {
        if (!Directory.Exists(parts)) yield break;
        foreach (var named in new DirectoryInfo(parts).EnumerateFiles("*.path"))
        {
            if (named.LinkTarget is not null) continue;
            var piece = Path.ChangeExtension(named.FullName, ".piece");
            string path;
            try
            {
                if (!File.Exists(piece)) continue;
                path = File.ReadAllText(named.FullName);
            }
            // Put in place or thrown away while it was looked at.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            yield return (piece, path);
        }
    }

    /// <summary>The hidden folder in an upload where files are written until they're whole.</summary>
    private static string Parts(string upload)
    {
        var parts = Path.Combine(upload, ".parts");
        PathPolicy.RejectLink(parts);
        Directory.CreateDirectory(parts);
        return parts;
    }

    /// <summary>
    /// What a file sent in pieces is called while it arrives: the same for every piece of the same
    /// file — the same path, size and time last changed — and different for any other, so a file
    /// changed since an earlier try starts again rather than carrying on from the old one.
    /// </summary>
    internal static string PieceName(string path, long size, DateTimeOffset? modified) =>
        PieceName(path, size, modified?.ToUnixTimeMilliseconds());

    private static string PieceName(string path, long size, long? modified) =>
        Convert.ToHexStringLower(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{path.Normalize(NormalizationForm.FormC)}\n{size}\n{modified}"))) + ".piece";

    /// <summary>Whether <paramref name="target"/> is this file arrived whole: the same size and last changed at the same time.</summary>
    private static bool Whole(string target, long size, DateTimeOffset? modified)
    {
        var there = new FileInfo(target);
        return there.Exists && there.Length == size
            && (modified is not { } changed || (there.LastWriteTimeUtc - changed.UtcDateTime).Duration() <= SameTime);
    }

    /// <summary>Moves a file that has arrived whole from where it was written to its place in the upload.</summary>
    private static void PutInPlace(string arriving, string target, DateTimeOffset? modified)
    {
        if (modified is { } changed) File.SetLastWriteTimeUtc(arriving, changed.UtcDateTime);
        // Asked again now it's whole: one differing only in capitals may have arrived meanwhile.
        if (TakenByAnother(target)) throw Indistinct(target);
        File.Move(arriving, target, overwrite: true);
    }

    /// <summary>
    /// Writes what arrives of a file to <paramref name="file"/> until there's no more, never into the
    /// room held back. Counted as it arrives as well as checked up front: a request that doesn't say
    /// how long it is has no length to check. And the drive is asked again as it fills, because files
    /// arriving side by side — or an import, or a laptop syncing — each started from the same free
    /// space, and only the drive knows what they've taken between them.
    /// </summary>
    /// <param name="stop">Ends it early: the request going away, or a later try at the same file.</param>
    /// <param name="cancellationToken">The request going away, which isn't a reason to say anything.</param>
    /// <returns>How many bytes were written.</returns>
    private async Task<long> TakeInAsync(
        Stream content, FileStream file, string upload, string target, CancellationToken stop, CancellationToken cancellationToken)
    {
        var drive = DriveOf(upload);
        var free = SpaceOn(drive)?.FreeBytes;
        var room = Storage.Room(free);
        var keep = free - room;
        long written = 0;
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var buffer = new byte[81920];
        long sinceAsked = 0;
        for (;;)
        {
            quiet.CancelAfter(StalledAfter);
            int read;
            try { read = await content.ReadAsync(buffer, quiet.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new LibraryException(
                    $"Nothing more of “{Path.GetFileName(target)}” arrived for a while. Try adding it again.", "timeout");
            }
            if (read == 0) return written;
            written += read;
            sinceAsked += read;
            var full = written > room;
            if (sinceAsked >= AskDriveEvery)
            {
                sinceAsked = 0;
                full |= SpaceOn(drive)?.FreeBytes - read < keep;
                // Still arriving, however long one file takes, so not one to clear away.
                Directory.SetLastWriteTimeUtc(upload, DateTime.UtcNow);
            }
            if (full)
                throw new LibraryException(
                    $"There isn’t room on {Called(drive)} for “{Path.GetFileName(target)}”. "
                    + "Make some room, or add less at once.", "unavailable");
            await file.WriteAsync(buffer.AsMemory(0, read), stop);
        }
    }

    /// <summary>Whoever is writing one file sent in pieces, and how many requests want to.</summary>
    private sealed class Turn
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public CancellationTokenSource? Holder;
        public int Wanting;
    }

    /// <summary>The files being sent in pieces that a request is writing or waiting to write, by where they're written.</summary>
    private readonly Dictionary<string, Turn> _turns = new(StringComparer.Ordinal);

    /// <summary>
    /// The one turn at writing <paramref name="piece"/>. A page sends one file one piece at a time,
    /// so a request already writing it is an earlier try whose connection went without this end
    /// hearing — the page gave up on it and sent the piece again. It gives way at once rather than
    /// holding the file until it times out, and anything it wrote past where the new one starts is cut.
    /// </summary>
    private async Task<(Turn Turn, CancellationTokenSource Holder)> TakeFileTurnAsync(string piece, CancellationToken cancellationToken)
    {
        Turn turn;
        lock (_turns)
        {
            if (!_turns.TryGetValue(piece, out turn!)) _turns[piece] = turn = new Turn();
            turn.Wanting++;
            turn.Holder?.Cancel();
        }
        try { await turn.Gate.WaitAsync(cancellationToken); }
        catch
        {
            lock (_turns)
                if (--turn.Wanting == 0) _turns.Remove(piece);
            throw;
        }
        var holder = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_turns)
        {
            turn.Holder = holder;
            // Another try arrived between this one getting the turn and saying so: it's the newer.
            if (turn.Wanting > 1) holder.Cancel();
        }
        return (turn, holder);
    }

    private void GiveBackFileTurn(string piece, Turn turn, CancellationTokenSource holder)
    {
        lock (_turns)
        {
            if (turn.Holder == holder) turn.Holder = null;
            if (--turn.Wanting == 0) _turns.Remove(piece);
        }
        turn.Gate.Release();
        holder.Dispose();
    }

    /// <summary>When the browser says a file was last changed, unless it's a time it can't have meant.</summary>
    private static DateTimeOffset? When(long? modified) =>
        modified is > 0 and < 253402300800000 ? DateTimeOffset.FromUnixTimeMilliseconds(modified.Value) : null;

    /// <summary>How far apart two times a file was last changed can be and still be the same time: a
    /// drive formatted for Windows keeps them only to two seconds.</summary>
    private static readonly TimeSpan SameTime = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Says which of the files an upload is about to send are already in <paramref name="destination"/>,
    /// so that adding a folder again need only send what is new or has changed in it. A file counts as
    /// the same when its size and the time it was last changed both match, the way rsync judges it:
    /// reading every file on both sides to compare them would take longer than sending them.
    /// </summary>
    /// <param name="files">What the browser is about to send, each by where it sits in the upload.</param>
    public UploadComparison CompareUpload(string? destination, IReadOnlyList<UploadFile>? files, CancellationToken cancellationToken)
    {
        var folder = Folder(destination);
        // A folder that happens to be called what the added drive is arrives beside it, so nothing in that is what's being sent.
        var drive = folder == root ? DriveFolders.At(root) : null;
        // From the top of their files, which is where the added drive's folder is let through.
        var within = Relative(folder);
        string At(string path) => PathPolicy.Resolve(root, within.Length == 0 ? path : $"{within}/{path}");
        List<string> same = [], changed = [], newer = [];
        var tops = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file.Path is not { Length: > 0 } path || drive?.HoldsRelative(path) == true) continue;
            if (path.IndexOf('/') is > 0 and var slash) tops.Add(path[..slash]);
            FileInfo there;
            // A path Uncloud won't keep is refused on its own when it's sent; here it simply isn't there.
            try { there = new FileInfo(At(path)); }
            catch (Exception error) when (error is LibraryException or IOException) { continue; }
            if (!there.Exists) continue;
            var sent = When(file.Modified);
            // Without a time there's no telling it's the same, nor which is newer; sending it replaces
            // the one there, which the bin keeps.
            if (sent is null) changed.Add(path);
            else if (there.Length == file.Bytes && (there.LastWriteTimeUtc - sent.Value.UtcDateTime).Duration() <= SameTime)
                same.Add(path);
            // Changed here since: sending this one would put back what somebody changed it from.
            else if (there.LastWriteTimeUtc - sent.Value.UtcDateTime > SameTime) newer.Add(path);
            else changed.Add(path);
        }
        var folders = tops.Where(top =>
        {
            try { return Directory.Exists(At(top)); }
            catch (LibraryException) { return false; }
        }).Order(StringComparer.Ordinal).ToArray();
        return new UploadComparison(same, changed, newer, folders);
    }

    /// <summary>
    /// Moves everything an upload gathered into <paramref name="destination"/>. Nothing already there
    /// is overwritten: something arriving under a name that's taken becomes “name 2”, a folder
    /// included, the way Finder keeps both — unless the upload is to be merged, when a folder joins
    /// the one already there and a file takes the place of the one there, which goes to the bin.
    /// </summary>
    /// <param name="merge">
    /// Whether this is a folder added again, to bring what is new or changed in it into the copy
    /// already here. Only what differed was sent, so whatever wasn't is left as it is.
    /// </param>
    /// <param name="into">As for <see cref="BeginUploadAsync(string?, long, bool, IReadOnlyList{UploadFile}?, CancellationToken, UploadInto?)"/>.</param>
    /// <returns>Where everything went, in the folder of whoever's files it went into.</returns>
    public async Task<FinishedUpload> FinishUploadAsync(
        string? id, string? destination, bool merge, CancellationToken cancellationToken, UploadInto? into = null,
        Func<IDisposable>? authorize = null)
    {
        var library = into?.Library ?? this;
        await TakeTurnsAsync(library, cancellationToken);
        try
        {
            // A shared destination must still be authorized after waiting for both libraries.
            using var permission = authorize?.Invoke();
            var upload = Upload(id);
            var folder = library.Folder(into is null ? destination : into.Path);
            library.AwayFromImport([], folder, "added");
            upload = BringAcross(upload, SideOf(folder), cancellationToken);
            var placed = new List<EditedEntry>();
            var replaced = 0;
            // Not given up partway, even if whoever asked has gone: each move is a rename, so this is
            // quick, and stopping between two would leave some of the upload in My files and the rest
            // waiting to be thrown away.
            if (merge) replaced = library.Merge(upload, folder, "", library.BinFolder(library.DriveOf(folder)), placed);
            else
                foreach (var entry in Gathered(upload))
                {
                    var name = Place(entry.FullName, folder, entry.Name, entry is DirectoryInfo, copy: false);
                    placed.Add(new EditedEntry(entry.Name, library.Join(folder, name)));
                }
            // What arrived of a file sent in pieces can't be put in place without the rest, and isn't
            // thrown away with what was: the upload stays with only that in it, so adding the file again
            // carries on from there, and it's listed as unfinished until then, or for a day.
            if (PiecesIn(Path.Combine(upload, ".parts")).Any()) Directory.SetLastWriteTimeUtc(upload, DateTime.UtcNow);
            // A recursive delete removes a link it meets rather than following it.
            else Directory.Delete(upload, recursive: true);
            if (id is not null) _quietUntil.TryRemove(id, out _);
            return new FinishedUpload(placed, replaced);
        }
        finally
        {
            _edits.Release();
            if (library != this) library._edits.Release();
        }
    }

    /// <summary>
    /// The edits' turn here and in somebody else's folder together. Neither is held while the other's waited for: two people
    /// adding to each other's folders would each wait for the other for ever, and one's long copy would hold up both.
    /// </summary>
    private async Task TakeTurnsAsync(LibraryService other, CancellationToken cancellationToken)
    {
        var (waiting, free) = (this, other);
        await waiting._edits.WaitAsync(cancellationToken);
        if (other == this) return;
        while (!free._edits.Wait(0, CancellationToken.None))
        {
            waiting._edits.Release();
            (waiting, free) = (free, waiting);
            await waiting._edits.WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Moves what an upload gathered in <paramref name="from"/> into <paramref name="into"/>, joining a
    /// folder already there rather than arriving beside it, and taking the place of a file already
    /// there, which goes to the bin. Something arriving where the other kind is — a folder where there's
    /// a file, say — or where there's a link still arrives beside it, under a new name, and so does a
    /// file arriving where one was changed more recently than it.
    /// </summary>
    /// <param name="above">Where <paramref name="from"/> is in the upload; empty for the top of it.</param>
    /// <param name="placed">Where each thing at the top of the upload went, and anything deeper that took a new name.</param>
    /// <returns>How many files already there were replaced.</returns>
    private int Merge(string from, string into, string above, string bin, List<EditedEntry> placed)
    {
        var replaced = 0;
        foreach (var entry in Gathered(from))
        {
            var path = above.Length == 0 ? entry.Name : $"{above}/{entry.Name}";
            var target = Path.Combine(into, entry.Name);
            var name = entry.Name;
            var joining = entry is DirectoryInfo && Directory.Exists(target) && !IsLink(target);
            if (!joining)
            {
                // Asked again now, in the edits' turn: the comparison was made before anything was sent,
                // and a laptop syncing, or another browser, may have changed the one there since. One
                // changed more recently than what arrived is kept, and what arrived goes beside it.
                var replacing = entry is FileInfo arrived && File.Exists(target) && !IsLink(target)
                    && File.GetLastWriteTimeUtc(target) - arrived.LastWriteTimeUtc <= SameTime;
                // In beside the one it replaces before that goes to the bin, so that something going
                // wrong in between leaves both in the folder rather than neither.
                name = Place(entry.FullName, into, entry.Name, entry is DirectoryInfo, copy: false);
                if (replacing)
                {
                    ToBin(bin, new Item(Relative(target), target, IsDirectory: false));
                    replaced++;
                    try
                    {
                        File.Move(Path.Combine(into, name), target, overwrite: false);
                        name = entry.Name;
                    }
                    // Something took the name meanwhile: what arrived keeps the one it has, and says so.
                    catch (IOException) when (Taken(target)) { }
                }
            }
            if (above.Length == 0 || name != entry.Name) placed.Add(new EditedEntry(path, Join(into, name)));
            if (joining) replaced += Merge(entry.FullName, target, path, bin, placed);
        }
        return replaced;
    }

    /// <summary>What an upload has gathered in one of its folders, in a settled order.</summary>
    private static IEnumerable<FileSystemInfo> Gathered(string folder) =>
        new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Children)
            // Nothing an upload is sent can be hidden or a link; this is only never trusting that.
            .Where(entry => !Unseen(entry))
            .OrderBy(entry => entry.Name, StringComparer.Ordinal)
            // Read whole first, since what is read is then moved away.
            .ToArray();

    /// <summary>
    /// Throws away an upload and whatever of it had arrived. One that has already gone, finished or
    /// stopped, is no reason to complain: either way it isn't here.
    /// </summary>
    public async Task CancelUploadAsync(string? id, CancellationToken cancellationToken)
    {
        if (id is null || !UploadId().IsMatch(id)) throw new LibraryException("Uncloud doesn’t recognize that upload.", "not_found");
        await _edits.WaitAsync(cancellationToken);
        try
        {
            foreach (var drive in Drives())
            {
                var upload = Path.Combine(UploadsFolder(drive), id);
                PathPolicy.RejectLink(upload);
                if (Directory.Exists(upload)) Directory.Delete(upload, recursive: true);
            }
            _quietUntil.TryRemove(id, out _);
        }
        finally { _edits.Release(); }
    }

    /// <summary>
    /// Whether the drive answers to <paramref name="target"/> with a file of another name — the same
    /// apart from capitals, or accents written another way — which is some other file in this upload,
    /// not an earlier try at this one. Only looked into when something is there, which is rare.
    /// </summary>
    private static bool TakenByAnother(string target)
    {
        if (!File.Exists(target)) return false;
        var name = Path.GetFileName(target);
        return !Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(target)!)
            .Any(entry => Path.GetFileName(entry) == name);
    }

    private static LibraryException Indistinct(string target) => new(
        $"Another file here has the same name as “{Path.GetFileName(target)}” apart from capital letters, and this "
        + "Uncloud’s drive can’t keep both in one folder. Rename one of them and add it again.");

    /// <summary>Refuses something the drive has no room for, worded as what to do about it.</summary>
    /// <param name="at">Somewhere on the drive it's to go on.</param>
    private void NeedRoomFor(long bytes, string instead, string at)
    {
        var drive = DriveOf(at);
        var free = SpaceOn(drive)?.FreeBytes;
        if (!Storage.Fits(bytes, free))
            throw new LibraryException(
                $"This would add {Storage.Describe(bytes)} and only {Storage.Describe(free!.Value)} is free on "
                + $"{Called(drive)}. Make some room, or {instead}.", "unavailable");
    }

    /// <summary>
    /// The folder one upload is gathered in. An id is only ever matched and then joined to the
    /// uploads folder, so no request can name a folder of its own choosing.
    /// </summary>
    private string Upload(string? id)
    {
        if (id is null || !UploadId().IsMatch(id))
            throw new LibraryException("Uncloud doesn’t recognize that upload.", "not_found");
        foreach (var drive in Drives())
        {
            var upload = Path.Combine(UploadsFolder(drive), id);
            PathPolicy.RejectLink(upload);
            if (Directory.Exists(upload)) return upload;
        }
        throw new LibraryException("This upload is no longer here. Start it again.", "not_found");
    }

    /// <summary>This person's own folder on the drive a folder is on, whosever that is.</summary>
    private DriveFolder? SideOf(string folder) =>
        DriveFolders.Of(folder) is { } theirs ? DriveFolders.At(root) ?? throw theirs.Away() : null;

    /// <summary>
    /// An upload on the drive it's being finished on. It was gathered on the one it was going to, but the page that began it
    /// may have gone, and somewhere else been chosen since.
    /// </summary>
    private string BringAcross(string upload, DriveFolder? drive, CancellationToken cancellationToken)
    {
        if (DriveOf(upload)?.Marker == drive?.Marker) return upload;
        var there = Path.Combine(UploadsFolder(drive), Path.GetFileName(upload));
        var item = new Item("", upload, IsDirectory: true);
        NeedRoomFor(Everything(item, cancellationToken), "add less at once", there);
        var copy = Carry(item, there, progress: null, cancellationToken);
        try { Directory.Move(copy.At, there); }
        finally { Drop(copy); }
        Directory.Delete(upload, recursive: true);
        return there;
    }

    private string UploadsFolder(DriveFolder? drive)
    {
        var uploads = Path.Combine(Work(drive), "uploads");
        PathPolicy.RejectLink(uploads);
        Directory.CreateDirectory(uploads);
        return uploads;
    }

    /// <summary>Clears away uploads nothing has arrived for in <see cref="KeepAbandonedUploadsFor"/>.</summary>
    private static void PurgeUploads(string uploads)
    {
        var cutoff = DateTime.UtcNow - KeepAbandonedUploadsFor;
        foreach (var upload in new DirectoryInfo(uploads).EnumerateDirectories())
        {
            if (!UploadId().IsMatch(upload.Name) || upload.LastWriteTimeUtc >= cutoff) continue;
            try
            {
                if (upload.LinkTarget is null) upload.Delete(recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Tried again the next time an upload starts.
            }
        }
    }
}
