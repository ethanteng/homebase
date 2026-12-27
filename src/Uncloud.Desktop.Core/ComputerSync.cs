using System.Diagnostics;
using System.Text;
using Homebase.Core;
using Homebase.Core.Sync;
using Microsoft.Extensions.Logging;

namespace Uncloud.Desktop;

/// <summary>How this computer's copy stands, in words for the menu bar.</summary>
public sealed record ComputerStatus(bool Connected, bool Busy, string Summary, IReadOnlyList<SyncthingFolder> Folders)
{
    /// <summary>The IDs of folders offered from here that nobody has started in Uncloud yet.</summary>
    public IReadOnlyList<string> Waiting { get; init; } = [];

    /// <summary>The IDs of offered folders whose progress on the host couldn't be checked.</summary>
    public IReadOnlyList<string> UnknownProgress { get; init; } = [];
}

/// <summary>
/// Where the folders the host shares with this computer are in the account's folder, as the host
/// says when asked; null when it can't say, being from before it could.
/// </summary>
/// <exception cref="PairingException">The host couldn't be asked just now.</exception>
public delegate Task<IReadOnlyList<PairedFolder>?> WhereFoldersGo(CancellationToken cancellationToken);

/// <summary>
/// This computer's side of syncing: its own Syncthing, set up to keep ~/Uncloud in step with the
/// one host it paired with and nobody else.
/// </summary>
public sealed class ComputerSync(ISyncthingApi syncthing, DesktopPaths paths, ILogger? logger = null)
{
    /// <summary>
    /// How long the host has to go on saying it no longer shares a folder before this computer stops
    /// keeping it. Just after pairing the host can say so for a moment about a folder it is about to
    /// share, and stopping would only start the folder over.
    /// </summary>
    public static readonly TimeSpan StoppedFor = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How soon the host is asked again where a folder goes when one is waiting to be set up or
    /// moved, and its last answer didn't say.
    /// </summary>
    public static readonly TimeSpan AskAtMostEvery = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How soon it's asked again only to check folders already kept here that it hasn't placed since
    /// the app opened: ones set up by name under a host that couldn't say then, which a host that
    /// can say now has somewhere else. Nothing waits on that, so a host that still can't say, or
    /// can't be reached, isn't asked every few seconds.
    /// </summary>
    public static readonly TimeSpan ConfirmAtMostEvery = TimeSpan.FromHours(1);

    /// <summary>The clock, replaceable so waiting can be tested without waiting.</summary>
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    // A folder's place never changes on the host: its ID is made from it. So an answer is kept.
    private readonly Dictionary<string, PairedFolder> _places = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _notShared = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _askedAt = DateTimeOffset.MinValue;
    private bool _hostCantSay;
    private bool _autoAcceptOff;
    private StringComparison? _names;

    /// <summary>
    /// Sets this computer up for what pairing returned: the host as the only device it talks to,
    /// and the host's folders under ~/Uncloud. Folders the host shares later are set up by
    /// <see cref="KeepInStepAsync"/>. Running it again changes nothing that is already right.
    /// </summary>
    public async Task ApplyAsync(PairingResult pairing, CancellationToken cancellationToken)
    {
        // Not alongside a look already under way, which could set the same folder up as well.
        await _gate.WaitAsync(cancellationToken);
        try { await ApplyGatedAsync(pairing, cancellationToken); }
        finally { _gate.Release(); }
    }

    private async Task ApplyGatedAsync(PairingResult pairing, CancellationToken cancellationToken)
    {
        // Pairing is a host saying where its folders are. What a previous one couldn't say, and
        // whether this process already turned auto-accept off for that one, doesn't decide the next.
        _hostCantSay = false;
        _askedAt = DateTimeOffset.MinValue;
        _autoAcceptOff = false;
        _notShared.Clear();

        PathPolicy.RejectLink(paths.Files);
        var offered = pairing.Folders.Select(folder => (Folder: folder, Path: FolderPath(folder))).ToArray();
        Directory.CreateDirectory(paths.Files);
        if ((await syncthing.DevicesAsync(cancellationToken)).All(device => device.DeviceId != pairing.HostDeviceId))
            await syncthing.AddDeviceAsync(pairing.HostDeviceId, "Uncloud", cancellationToken);
        await StopAcceptingByItselfAsync(pairing.HostDeviceId, cancellationToken);

        var kept = (await syncthing.FoldersAsync(cancellationToken)).ToList();
        foreach (var (folder, path) in offered)
        {
            _places[folder.Id] = folder;
            if (kept.Any(existing => existing.Id == folder.Id || Overlap(existing.Path, path))) continue;
            kept.Add(await AddAsync(folder, path, pairing.HostDeviceId, cancellationToken));
        }
    }

    /// <summary>
    /// Keeps the folders here the ones the host shares with this computer, each at the same place
    /// under ~/Uncloud as on the host. Run whenever the app looks: a folder synced later from
    /// Computers is set up here; one stopped there stops being kept here, its files left where they
    /// are; and one Syncthing put under its ID, as it did by itself when a folder of the same name
    /// was in the way — or one put under its name by a host that couldn't say where it went — is
    /// moved to where it belongs once nothing is there.
    /// </summary>
    /// <param name="whereTheyGo">Asks the host, only when there is something it hasn't placed yet.</param>
    public async Task KeepInStepAsync(string hostDeviceId, WhereFoldersGo whereTheyGo, CancellationToken cancellationToken)
    {
        if (!syncthing.IsAvailable || !await _gate.WaitAsync(0, cancellationToken)) return;
        try
        {
            await StopAcceptingByItselfAsync(hostDeviceId, cancellationToken);
            var folders = await syncthing.FoldersAsync(cancellationToken);
            // This app pauses a folder only while moving it, so one of the host's still paused is a
            // move whose end didn't reach Syncthing, or the app closing part-way. Nothing else would
            // ever start it again: Resume in the menu is for the host, not a folder.
            foreach (var folder in folders.Where(folder => folder.Paused && folder.DeviceIds.Contains(hostDeviceId)))
            {
                await syncthing.PauseFolderAsync(folder.Id, false, cancellationToken);
                logger?.LogInformation("Started {Folder} again, which was left stopped", folder.Id);
            }

            var host = (await syncthing.DevicesAsync(cancellationToken)).FirstOrDefault(device => device.DeviceId == hostDeviceId);
            // What the host shares is only known while it's connected. Not sharing has to be seen
            // throughout, so a gap starts the wait again.
            if (host is not { Connected: true, Paused: false })
            {
                _notShared.Clear();
                return;
            }

            var kept = new List<SyncthingFolder>();
            foreach (var folder in folders)
            {
                // A folder of this computer's own isn't the host's to take away, and one nobody there has started yet
                // looks just like one that was stopped.
                if (folder.DeviceIds.Contains(hostDeviceId) && !IsOffered(folder) && await StoppedOnHostAsync(folder.Id, hostDeviceId, cancellationToken))
                {
                    await syncthing.RemoveFolderAsync(folder.Id, cancellationToken);
                    _notShared.Remove(folder.Id);
                    logger?.LogInformation("Stopped keeping {Folder}, which Uncloud no longer syncs with this computer", folder.Id);
                    continue;
                }
                kept.Add(folder);
            }

            var offers = (await syncthing.OffersAsync(cancellationToken))
                .Where(offer => offer.DeviceId == hostDeviceId && kept.All(folder => folder.Id != offer.FolderId))
                .DistinctBy(offer => offer.FolderId)
                .ToArray();
            // The host goes on offering back a folder this computer stopped, which would bring it all in again here.
            if (offers.Any(offer => offer.FolderId.StartsWith(OfferedPrefix, StringComparison.Ordinal)))
            {
                var mine = OfferedFrom(await syncthing.DeviceIdAsync(cancellationToken));
                offers = offers.Where(offer => !offer.FolderId.StartsWith(mine, StringComparison.Ordinal)).ToArray();
            }
            // Only where Syncthing would have put a folder by itself, or this app by name: anywhere
            // else is where the host said, and its place never changes.
            var movable = kept.Where(folder => folder.DeviceIds.Contains(hostDeviceId)
                && (Under(folder, folder.Id) || Under(folder, folder.Label))).ToArray();
            // A folder offered or under its ID is waiting on the answer; one only to be checked isn't.
            var waiting = offers.Select(offer => offer.FolderId)
                .Concat(movable.Where(folder => Under(folder, folder.Id)).Select(folder => folder.Id))
                .Any(id => !_places.ContainsKey(id));
            if (waiting || movable.Any(folder => !_places.ContainsKey(folder.Id)))
                await AskAsync(waiting ? AskAtMostEvery : ConfirmAtMostEvery, whereTheyGo, cancellationToken);

            foreach (var folder in movable)
            {
                if (PlaceOf(folder.Id, folder.Label) is not { } place) continue;
                if (await MoveAsync(folder, place, kept, cancellationToken) is { } moved)
                    kept[kept.IndexOf(folder)] = moved;
            }
            foreach (var offer in offers)
            {
                if (PlaceOf(offer.FolderId, offer.Label) is not { } place) continue;
                if (await AcceptAsync(place, hostDeviceId, kept, cancellationToken) is { } accepted) kept.Add(accepted);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Folders the host shares are set up here by this app, at the place the host has them.
    /// Syncthing's own way puts one under its name, and under its ID when that name is taken.
    /// </summary>
    private async Task StopAcceptingByItselfAsync(string hostDeviceId, CancellationToken cancellationToken)
    {
        if (_autoAcceptOff) return;
        await syncthing.AutoAcceptFromAsync(hostDeviceId, false, cancellationToken);
        _autoAcceptOff = true;
    }

    private async Task<bool> StoppedOnHostAsync(string folderId, string hostDeviceId, CancellationToken cancellationToken)
    {
        if (await syncthing.ProgressAsync(folderId, hostDeviceId, cancellationToken) is not { State: SyncthingProgress.NotSharing })
        {
            _notShared.Remove(folderId);
            return false;
        }
        if (!_notShared.TryGetValue(folderId, out var since))
        {
            _notShared[folderId] = Now();
            return false;
        }
        return Now() - since >= StoppedFor;
    }

    /// <summary>Asks the host where its folders go, unless it was asked within <paramref name="atMostEvery"/>.</summary>
    private async Task AskAsync(TimeSpan atMostEvery, WhereFoldersGo whereTheyGo, CancellationToken cancellationToken)
    {
        if (Now() - _askedAt < atMostEvery) return;
        _askedAt = Now();
        IReadOnlyList<PairedFolder>? answer;
        try { answer = await whereTheyGo(cancellationToken); }
        catch (PairingException error)
        {
            logger?.LogWarning("Couldn’t ask Uncloud where its folders go: {Reason}", error.Message);
            return;
        }
        _hostCantSay = answer is null;
        foreach (var place in answer ?? []) _places[place.Id] = place;
    }

    /// <summary>
    /// Where a folder belongs, as the host last said. A host from before it could say has each
    /// folder go under its name, as Syncthing would have put it; null until the host has answered.
    /// </summary>
    private PairedFolder? PlaceOf(string folderId, string label) =>
        _places.TryGetValue(folderId, out var known) ? known
        : _hostCantSay ? new PairedFolder(folderId, label, label)
        : null;

    /// <summary>Whether a folder is at ~/Uncloud/<paramref name="name"/>.</summary>
    private bool Under(SyncthingFolder folder, string name) => SamePlace(folder.Path, Path.Combine(paths.Files, name));

    private async Task<SyncthingFolder?> AcceptAsync(PairedFolder place, string hostDeviceId, List<SyncthingFolder> kept, CancellationToken cancellationToken)
    {
        if (TargetFor(place, kept, except: null) is not { } path) return null;
        return await AddAsync(place, path, hostDeviceId, cancellationToken);
    }

    private const string OfferedPrefix = "from-";

    /// <summary>
    /// What the ID of every folder this computer offers starts with, so it knows one when the host names it. Never
    /// <c>uncloud-</c>, which is what the host's own start with (<see cref="SyncService.IsOwnFolderId"/>).
    /// </summary>
    private static string OfferedFrom(string deviceId) => $"{OfferedPrefix}{deviceId.Split('-')[0].ToLowerInvariant()}-";

    /// <summary>
    /// Whether a folder is one offered from here (<see cref="OfferAsync"/>), kept where it was. One another computer
    /// offered, or this one did before it was last disconnected, comes back from the host like any of its own, under ~/Uncloud.
    /// </summary>
    public bool IsOffered(SyncthingFolder folder) =>
        folder.Id.StartsWith(OfferedPrefix, StringComparison.Ordinal)
        && !Holds(Trim(paths.Files), Trim(folder.Path))
        && !Holds(Real(paths.Files), Trim(folder.Path));

    /// <summary>
    /// Offers the host a folder of this computer's, wherever it is, to keep in step both ways. Nothing moves until
    /// somebody starts it under Computers, which is also where it's said where it goes.
    /// </summary>
    /// <returns>Where the folder really is.</returns>
    public async Task<string> OfferAsync(string folder, string hostDeviceId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var changing = await ChangingAsync(cancellationToken);
            // Disconnected while this waited.
            if ((await syncthing.DevicesAsync(cancellationToken)).All(device => device.DeviceId != hostDeviceId))
                throw new LibraryException("This computer isn’t connected to an Uncloud.", "not_found");
            var kept = await syncthing.FoldersAsync(cancellationToken);
            var path = Offerable(folder, kept.Select(known => known.Path));
            var id = OfferedFrom(await syncthing.DeviceIdAsync(cancellationToken)) + Guid.NewGuid().ToString("N")[..12];
            var ignore = Path.Combine(path, SyncService.IgnoreFile);
            PathPolicy.RejectLink(ignore);
            var had = Path.Exists(ignore) ? await File.ReadAllBytesAsync(ignore, cancellationToken) : null;
            SyncService.GuardMetadata(path);
            try { await syncthing.AddFolderAsync(id, Path.GetFileName(path), path, [hostDeviceId], null, cancellationToken); }
            catch (Exception error) when (error is LibraryException or HttpRequestException or OperationCanceledException)
            {
                var saved = await OfferWasSavedAsync(id);
                // After a lost response the POST may still be running. Keep the guards unless
                // Syncthing answered with an error and the configuration confirms the folder is absent.
                if (saved == false && error is LibraryException { Code: "sync_failed" })
                {
                    PathPolicy.RejectLink(ignore);
                    if (had is null) File.Delete(ignore);
                    else await File.WriteAllBytesAsync(ignore, had, CancellationToken.None);
                }
                if (saved != true) throw;
            }
            logger?.LogInformation("Offered {Path} as {Folder}", path, id);
            return path;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool?> OfferWasSavedAsync(string id)
    {
        using var checking = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            return (await syncthing.FoldersAsync(checking.Token)).Any(folder => folder.Id == id);
        }
        catch (Exception error) when (error is LibraryException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            logger?.LogWarning(error, "Couldn’t confirm whether Syncthing saved {Folder}", id);
            return null;
        }
    }

    /// <summary>Stops keeping a folder offered from here in step. Null when it isn't one. Its files stay on both sides.</summary>
    /// <returns>
    /// Where it is, whether the host is known to have all of it, and whether it may still list it. Not knowing is never
    /// taken for having it all, since somebody may delete the files here going by that.
    /// </returns>
    public async Task<(string Path, bool AllOnHost, bool MayBeListed)?> WithdrawAsync(string folder, string hostDeviceId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var changing = await ChangingAsync(cancellationToken);
            var offered = (await syncthing.FoldersAsync(cancellationToken)).Where(IsOffered).ToArray();
            var requested = Path.TrimEndingDirectorySeparator(Path.IsPathFullyQualified(folder)
                ? folder : Path.Combine(Environment.CurrentDirectory, folder));
            var found = AtPath(requested);
            // Try the configured path before resolving the final component, which may now be a link to somewhere else.
            if (found is null && Path.GetDirectoryName(requested) is { } parent)
                found = AtPath(Path.Combine(Real(parent), Path.GetFileName(requested)));
            found ??= AtPath(Real(folder));
            if (found is null) return null;

            var path = Trim(found.Path);
            var progress = await syncthing.ProgressAsync(found.Id, hostDeviceId, cancellationToken);
            await syncthing.RemoveFolderAsync(found.Id, cancellationToken);
            logger?.LogInformation("Stopped keeping {Folder} at {Path}", found.Id, path);
            return (path,
                found.State == "idle" && progress is { State: SyncthingProgress.Valid, NeedItems: 0, NeedBytes: 0, NeedDeletes: 0 },
                progress is not { State: SyncthingProgress.NotSharing });

            SyncthingFolder? AtPath(string candidate) => offered.FirstOrDefault(known =>
            {
                var stored = Trim(known.Path);
                return stored == candidate || (stored.Equals(candidate, StringComparison.OrdinalIgnoreCase)
                    && PathPolicy.NamesAt(stored) == StringComparison.OrdinalIgnoreCase);
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Where a folder really is, if it can be offered: a folder of the person's, that nothing here syncs already and that
    /// holds none of Uncloud's own things.
    /// </summary>
    /// <param name="others">The folders kept here already.</param>
    public string Offerable(string folder, IEnumerable<string> others)
    {
        var path = Real(folder);
        if (!Directory.Exists(path))
            throw new LibraryException(File.Exists(path) ? $"{path} is a file. Uncloud syncs folders." : $"There’s no folder at {path}.", "not_found");
        if (Holds(Real(paths.Files), path))
            throw new LibraryException($"{path} is in {paths.Files}, where Uncloud puts the folders you choose under Computers.");
        // Syncthing's key and index are in the second. Sent to the host, they'd be this computer's to anybody there.
        if (Holds(path, Real(paths.Files)) || Overlaps(path, Real(paths.AppData)))
            throw new LibraryException($"{path} has Uncloud’s own files in it. Choose a folder inside it instead.");
        foreach (var other in others.Select(known => Real(known)))
        {
            if (Holds(path, other) && Holds(other, path)) throw new LibraryException($"{path} already syncs.", "conflict");
            if (Overlaps(path, other)) throw new LibraryException($"{path} and {other} can’t both sync: one is inside the other.", "conflict");
        }
        for (string? root = path; root is not null; root = Path.GetDirectoryName(root))
        {
            var marker = Path.Combine(root, ".stfolder");
            if (Path.Exists(marker))
                throw new LibraryException($"Another Syncthing already syncs {root}. Remove that folder in it first, which leaves the files where they are. "
                    + $"If you already have, delete {marker} and try again.", "conflict");
        }
        return path;

        static bool Overlaps(string first, string second) => Holds(first, second) || Holds(second, first);
    }

    /// <summary>Whether <paramref name="inner"/> is <paramref name="outer"/> or in it, by the rules for names of the drive it's on.</summary>
    private static bool Holds(string outer, string inner)
    {
        if (inner == outer || inner.StartsWith(Path.EndsInDirectorySeparator(outer) ? outer : outer + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return true;
        return (inner.Equals(outer, StringComparison.OrdinalIgnoreCase)
                || inner.StartsWith(outer + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            && Directory.Exists(outer) && PathPolicy.NamesAt(outer) == StringComparison.OrdinalIgnoreCase;
    }

    /// <summary>
    /// Where a path leads, a step at a time as the system goes: a link is followed before the <c>..</c> after it, which
    /// is the folder above where it led and not above the link. So what's checked, shown and kept is where the files
    /// are, and nothing later follows a link.
    /// </summary>
    private static string Real(string path)
    {
        var from = Path.IsPathRooted(path) ? path : Path.Combine(Environment.CurrentDirectory, path);
        var root = Path.GetPathRoot(from)!;
        var at = root;
        var ahead = new Stack<string>(Steps(from).Reverse());
        var followed = 0;
        while (ahead.TryPop(out var step))
        {
            if (step == ".") continue;
            if (step == "..")
            {
                at = Path.GetDirectoryName(at) ?? root;
                continue;
            }
            var next = Path.Combine(at, step);
            if (new FileInfo(next).LinkTarget is not { } target)
            {
                at = next;
                continue;
            }
            // As many as Linux follows.
            if (++followed > 40) throw new LibraryException($"{path} has too many links on the way to it.");
            if (Path.IsPathRooted(target)) at = root;
            foreach (var part in Steps(target).Reverse()) ahead.Push(part);
        }
        return at;

        static IEnumerable<string> Steps(string path) =>
            path[(Path.GetPathRoot(path) ?? "").Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>How long one command waits for another to finish changing which folders sync.</summary>
    private static readonly TimeSpan ChangingPatience = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Holds the folders of this computer's own for one change at a time, whichever process makes it: each command is
    /// one of its own, and two that looked before either had added its folder could sync one inside the other.
    /// </summary>
    private async Task<FileStream> ChangingAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.AppData);
        var file = Path.Combine(paths.AppData, "folders.lock");
        var since = Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (since.Elapsed < ChangingPatience) { await Task.Delay(100, cancellationToken); }
            catch (IOException) { throw new LibraryException("Something else is changing which folders sync. Try again in a moment.", "busy"); }
        }
    }

    private async Task<SyncthingFolder> AddAsync(PairedFolder place, string path, string hostDeviceId, CancellationToken cancellationToken)
    {
        RejectLinks(path);
        Directory.CreateDirectory(path);
        SyncService.GuardMetadata(path);
        await syncthing.AddFolderAsync(place.Id, place.Label, path, [hostDeviceId], null, cancellationToken);
        logger?.LogInformation("Now keeping {Folder} at {Path}", place.Id, path);
        return new SyncthingFolder(place.Id, place.Label, path, [hostDeviceId], null, null, 0, 0, true);
    }

    /// <summary>
    /// Moves a folder to where it belongs, stopped while it goes so Syncthing neither writes into it
    /// nor finds it missing. Only into a place with nothing in it yet: whatever is there may not be
    /// the same files, and isn't merged into them.
    /// </summary>
    private async Task<SyncthingFolder?> MoveAsync(SyncthingFolder folder, PairedFolder place, List<SyncthingFolder> kept, CancellationToken cancellationToken)
    {
        if (TargetFor(place, kept, except: folder.Id) is not { } target || SamePlace(target, folder.Path))
            return null;
        try
        {
            RejectLinks(folder.Path);
            if (!Directory.Exists(folder.Path) || !Vacant(target)) return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException)
        {
            logger?.LogWarning(error, "Couldn’t inspect {Folder} before moving it", folder.Id);
            return null;
        }

        await syncthing.PauseFolderAsync(folder.Id, true, cancellationToken);
        // Once stopped, it is put back or moved, whatever the app is asked meanwhile.
        var uncancelled = CancellationToken.None;
        var moved = false;
        try
        {
            RejectLinks(folder.Path);
            RejectLinks(target);
            Clear(target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(folder.Path, target);
            moved = true;
            await syncthing.SetFolderPathAsync(folder.Id, target, uncancelled);
            logger?.LogInformation("Moved {Folder} to {Path}", folder.Id, target);
            return folder with { Path = target };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException)
        {
            logger?.LogWarning(error, "Couldn’t move {Folder} to {Path}", folder.Id, target);
            if (moved)
                try { Directory.Move(target, folder.Path); }
                catch (Exception again) when (again is IOException or UnauthorizedAccessException)
                {
                    logger?.LogWarning(again, "Couldn’t put {Folder} back at {Path}", folder.Id, folder.Path);
                }
            return null;
        }
        finally
        {
            try { await syncthing.PauseFolderAsync(folder.Id, false, uncancelled); }
            // Left for the next look, which starts any of the host's folders it finds stopped.
            catch (Exception error) when (error is LibraryException or HttpRequestException or TaskCanceledException)
            {
                logger?.LogWarning(error, "Couldn’t start {Folder} again after moving it; trying again on the next look", folder.Id);
            }
        }
    }

    private const string FinderMetadata = ".DS_Store";

    /// <summary>
    /// Nothing there, or a folder with nothing in it but what Finder writes on opening it, which
    /// isn't synced anyway: as good as nothing to move a folder into.
    /// </summary>
    private static bool Vacant(string path) =>
        !File.Exists(path) && (!Directory.Exists(path) || Directory.EnumerateFileSystemEntries(path)
            .All(entry => Path.GetFileName(entry) == FinderMetadata && File.Exists(entry)));

    /// <summary>
    /// Makes way for a folder at a <see cref="Vacant"/> place. One by one, and the folder itself
    /// without recursing, so anything put there since it was looked at stops the move instead.
    /// </summary>
    private static void Clear(string path)
    {
        if (!Directory.Exists(path)) return;
        var finder = Path.Combine(path, FinderMetadata);
        if (File.Exists(finder)) File.Delete(finder);
        Directory.Delete(path, recursive: false);
    }

    /// <summary>
    /// Where a folder goes here, unless that would put it inside another folder kept here or around
    /// one — two Syncthing folders over the same files. Then it waits for that one to go.
    /// </summary>
    private string? TargetFor(PairedFolder place, IEnumerable<SyncthingFolder> kept, string? except)
    {
        string target;
        try { target = FolderPath(place); }
        catch (Exception error) when (error is InvalidDataException or LibraryException)
        {
            logger?.LogWarning("{Reason}", error.Message);
            return null;
        }
        return kept.Any(folder => folder.Id != except && Overlap(folder.Path, target)) ? null : target;
    }

    /// <summary>
    /// All of the account at ~/Uncloud itself; a single folder of it at the same place under
    /// ~/Uncloud as on the host, so Work/Documents and Personal/Documents stay two folders. The
    /// path comes from the host, so it is held to staying inside ~/Uncloud all the same.
    /// </summary>
    public string FolderPath(PairedFolder folder)
    {
        var parts = folder.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(part => part is "." or ".." || part.Contains('\\') || part.Contains('\0')
            || Encoding.UTF8.GetByteCount(part) > 255))
            throw new InvalidDataException($"Uncloud offered a folder this computer won’t keep: “{folder.Path}”.");
        var path = Path.Combine([paths.Files, .. parts]);
        RejectLinks(path);
        PathPolicy.RejectLink(Path.Combine(path, SyncService.IgnoreFile));
        return path;
    }

    private void RejectLinks(string path)
    {
        // The system chooses the home directory. Nothing at or below its Uncloud entry may redirect writes.
        var root = Trim(paths.Files);
        path = Trim(path);
        if (path != root && !path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new LibraryException("A sync folder must be inside this computer’s Uncloud folder.");
        PathPolicy.RejectLink(root);
        var entry = root;
        foreach (var part in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            entry = Path.Combine(entry, part);
            PathPolicy.RejectLink(entry);
        }
    }

    /// <summary>
    /// Whether Desktop and desktop are one folder here, as on most Macs, or two, as on Linux: taken for one there, the
    /// second would wait for ever for the first to go. Asked of the drive once, when there's a ~/Uncloud to ask about.
    /// </summary>
    private StringComparison Names
    {
        get
        {
            if (_names is { } known) return known;
            if (!Directory.Exists(paths.Files)) return StringComparison.Ordinal;
            PathPolicy.RejectLink(paths.Files);
            // The sync root may be a mount point, so its parent's lookup rules can differ from its own.
            var name = $".uncloud-case-{Guid.NewGuid():N}";
            using var probe = new FileStream(Path.Combine(paths.Files, name), FileMode.CreateNew, FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.DeleteOnClose);
            return (_names = File.Exists(Path.Combine(paths.Files, name.ToUpperInvariant()))
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal).Value;
        }
    }

    private static string Trim(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private bool SamePlace(string first, string second)
    {
        string a = Trim(first), b = Trim(second);
        return a == b || a.Equals(b, StringComparison.OrdinalIgnoreCase) && Names == StringComparison.OrdinalIgnoreCase;
    }

    private bool Overlap(string first, string second)
    {
        string a = Trim(first), b = Trim(second);
        return Overlaps(StringComparison.Ordinal)
            || Overlaps(StringComparison.OrdinalIgnoreCase) && Names == StringComparison.OrdinalIgnoreCase;

        bool Overlaps(StringComparison comparison) => a.Equals(b, comparison)
            || b.StartsWith(a + Path.DirectorySeparatorChar, comparison)
            || a.StartsWith(b + Path.DirectorySeparatorChar, comparison);
    }

    public async Task<ComputerStatus> StatusAsync(string hostDeviceId, CancellationToken cancellationToken)
    {
        if (!syncthing.IsAvailable)
            return new ComputerStatus(false, false, syncthing.Unavailable ?? "Starting…", []);
        var host = (await syncthing.DevicesAsync(cancellationToken)).FirstOrDefault(device => device.DeviceId == hostDeviceId);
        var folders = await syncthing.FoldersAsync(cancellationToken);
        var connected = host is { Connected: true };

        if (host is null) return new ComputerStatus(false, false, "Not connected to an Uncloud", folders);
        if (host.Paused) return new ComputerStatus(false, false, "Paused", folders);
        if (folders.FirstOrDefault(folder => folder.Error is not null) is { } broken)
            return new ComputerStatus(connected, false, $"Problem with {broken.Label}: {broken.Error}", folders);
        if (!connected) return new ComputerStatus(false, false, "Can’t reach your Uncloud right now", folders);
        if (folders.FirstOrDefault(folder => !folder.StatusKnown) is { } unknown)
            return new ComputerStatus(true, false, $"Couldn’t check sync status for {unknown.Label}", folders);
        if (folders.Count == 0) return new ComputerStatus(true, false, "Connected — nothing syncing yet", folders);
        var busy = folders.Any(folder => folder.State is not ("idle" or null));
        // A folder from here has everything from the start. How it's going is how far the host has got.
        var waiting = new List<string>();
        var unknownProgress = new List<string>();
        string? progressProblem = null;
        foreach (var folder in folders.Where(IsOffered))
        {
            var progress = await syncthing.ProgressAsync(folder.Id, hostDeviceId, cancellationToken);
            if (progress is { State: SyncthingProgress.NotSharing }) waiting.Add(folder.Id);
            else if (progress is not { State: SyncthingProgress.Valid })
            {
                unknownProgress.Add(folder.Id);
                progressProblem ??= $"Couldn’t check sync progress on Uncloud for {folder.Label}";
            }
            else if (progress is { NeedItems: > 0 } or { NeedBytes: > 0 } or { NeedDeletes: > 0 }) busy = true;
        }
        var summary = progressProblem ?? (busy ? "Syncing…" : waiting.Count > 0 ? "Waiting for a folder to be started in Uncloud" : "Up to date");
        return new ComputerStatus(true, busy, summary, folders) { Waiting = waiting, UnknownProgress = unknownProgress };
    }

    public async Task PauseAsync(string hostDeviceId, bool paused, CancellationToken cancellationToken)
    {
        if ((await syncthing.DevicesAsync(cancellationToken)).Any(device => device.DeviceId == hostDeviceId))
            await syncthing.PauseDeviceAsync(hostDeviceId, paused, cancellationToken);
    }

    /// <summary>Stops syncing with the host. Everything in ~/Uncloud stays where it is.</summary>
    public async Task ForgetAsync(string hostDeviceId, CancellationToken cancellationToken)
    {
        // After any look already under way: a folder it sets up after these are listed would
        // outlive the disconnect, and pairing again leaves a folder it already has as it is.
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var changing = await ChangingAsync(cancellationToken);
            foreach (var folder in await syncthing.FoldersAsync(cancellationToken))
                await syncthing.RemoveFolderAsync(folder.Id, cancellationToken);
            if ((await syncthing.DevicesAsync(cancellationToken)).Any(device => device.DeviceId == hostDeviceId))
                await syncthing.RemoveDeviceAsync(hostDeviceId, cancellationToken);
            _places.Clear();
            _notShared.Clear();
            _hostCantSay = false;
            _askedAt = DateTimeOffset.MinValue;
            _autoAcceptOff = false;
        }
        finally
        {
            _gate.Release();
        }
    }
}
