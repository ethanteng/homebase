using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Sync;

/// <summary>
/// Keeps folders in an account's space the same on that person's own computers, so a file added,
/// changed or deleted on a laptop is added, changed or deleted here too, and the other way round.
/// </summary>
/// <remarks>
/// The peer protocol is Syncthing's, and there is one Syncthing for the whole host with one
/// configuration that knows nothing about accounts. What makes it per-account is here: every
/// computer and every folder is recorded against the account that added it, every call is
/// answered from that record, and a folder can only ever be made inside the caller's own root.
/// </remarks>
public sealed partial class SyncService(
    ISyncthingApi syncthing,
    SyncOwnership ownership,
    HostService host,
    UserStore users,
    ILogger<SyncService> logger,
    StorageAllotment? allotment = null)
{
    public const string IgnoreFile = ".stignore";

    // Everything that changes Syncthing's configuration, one at a time, so two requests can't
    // both decide a folder is free and both add it.
    private readonly SemaphoreSlim _gate = new(1, 1);

    [GeneratedRegex("^[A-Z2-7]{56}$")]
    private static partial Regex DeviceIdPattern { get; }

    /// <summary>
    /// A computer another account already has, refused with the way to move it rather than leaving
    /// the person stuck: whoever has it lets it go from Computers. Not saying whose: which
    /// computers other people have is theirs to know.
    /// </summary>
    /// <param name="justNow">Whether it was added there moments ago, while this person was being asked.</param>
    public static LibraryException HeldByAnotherAccount(bool justNow = false) => new(
        $"That computer {(justNow ? "has just been" : "is already")} added to another account on this Uncloud. "
        + "To add it to this account instead, sign in as the account that has it, open Computers and click Remove "
        + "next to it, then try again.", "conflict");

    public async Task<SyncStatus> StatusAsync(string userId, CancellationToken cancellationToken)
    {
        var devices = ownership.Devices(userId);
        var folders = ownership.Folders(userId);
        if (!syncthing.IsAvailable)
            // What this account has set up is still worth showing when Syncthing isn't running.
            return new SyncStatus(false, syncthing.Unavailable, null,
                devices.Select(device => new SyncDevice(device.DeviceId, device.Name, false, null)).ToArray(),
                folders.Select(folder => new SyncFolder(folder.FolderId, folder.Path, Label(folder.Path),
                    [], null, null, 0, 0)).ToArray(),
                []);

        var mine = devices.Select(device => device.DeviceId).ToHashSet(StringComparer.Ordinal);
        var live = (await syncthing.DevicesAsync(cancellationToken)).ToDictionary(device => device.DeviceId);
        var liveFolders = (await syncthing.FoldersAsync(cancellationToken)).ToDictionary(folder => folder.Id);
        var offers = await syncthing.OffersAsync(cancellationToken);

        var shown = new List<SyncFolder>();
        foreach (var folder in folders)
        {
            if (!liveFolders.TryGetValue(folder.FolderId, out var state))
            {
                shown.Add(new SyncFolder(folder.FolderId, folder.Path, Label(folder.Path), [], null, null, 0, 0));
                continue;
            }
            var computers = state.DeviceIds.Where(mine.Contains).ToArray();
            // This Uncloud being idle only means it has everything. Whether each computer does is
            // a separate question, and a big folder takes a computer far longer than it took here.
            var progress = new List<SyncProgress>();
            foreach (var deviceId in computers)
                if (await syncthing.ProgressAsync(folder.FolderId, deviceId, cancellationToken) is { } got)
                    progress.Add(new SyncProgress(deviceId, got.State, got.Completion, got.NeedBytes, got.NeedItems, got.NeedDeletes));
            shown.Add(new SyncFolder(folder.FolderId, folder.Path, Label(folder.Path), computers,
                state.State, state.Error, state.Files, state.Bytes, state.WaitingForRoom, progress));
        }

        return new SyncStatus(true, null,
            await syncthing.DeviceIdAsync(cancellationToken),
            devices.Select(device => live.TryGetValue(device.DeviceId, out var state)
                ? new SyncDevice(device.DeviceId, device.Name, state.Connected, state.Address)
                : new SyncDevice(device.DeviceId, device.Name, false, null)).ToArray(),
            shown,
            // Only offers made by this account's own computers, for folders nobody here has yet —
            // and never a folder this Uncloud shared itself. A computer goes on offering back a
            // folder that was stopped here, since stopping leaves its copy where it is; taking that
            // "offer" would only start the stopped folder again, so it isn't one.
            offers.Where(offer => mine.Contains(offer.DeviceId) && !liveFolders.ContainsKey(offer.FolderId)
                    && !IsOwnFolderId(offer.FolderId))
                .Select(offer => new SyncOffer(offer.FolderId, offer.Label, offer.DeviceId,
                    devices.First(device => device.DeviceId == offer.DeviceId).Name))
                .ToArray());
    }

    /// <summary>Lets one of this person's computers connect to the host.</summary>
    public async Task PairAsync(string userId, string deviceId, string? name, CancellationToken cancellationToken)
    {
        Require();
        var id = NormalizeDeviceId(deviceId);
        if (id == await syncthing.DeviceIdAsync(cancellationToken))
            throw new LibraryException("That’s this Uncloud’s own ID. Use the one from your computer.", "invalid_device");
        var label = string.IsNullOrWhiteSpace(name) ? "My computer" : name.Trim();
        if (label.Length > 64) label = label[..64];

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (ownership.FindDevice(id) is { } owned)
                throw owned.UserId == userId
                    ? new LibraryException("That computer is already paired.", "conflict")
                    : HeldByAnotherAccount();

            if (!ownership.ClaimDevice(userId, id, label))
                throw new LibraryException("That computer is already paired.", "conflict");
            try
            {
                var existing = (await syncthing.DevicesAsync(cancellationToken)).FirstOrDefault(device => device.DeviceId == id);
                if (existing is null) await syncthing.AddDeviceAsync(id, label, cancellationToken);
                else if (existing.Paused) await syncthing.PauseDeviceAsync(id, false, cancellationToken);
            }
            catch
            {
                ownership.ReleaseDevice(id);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stops a computer syncing with the host. Nothing on either side is deleted.</summary>
    public async Task UnpairAsync(string userId, string deviceId, CancellationToken cancellationToken)
    {
        Require();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var device = OwnedDevice(userId, deviceId);
            var live = await syncthing.FoldersAsync(cancellationToken);
            foreach (var folder in ownership.Folders(userId))
                if (live.FirstOrDefault(entry => entry.Id == folder.FolderId) is { } state && state.DeviceIds.Contains(device.DeviceId))
                    await syncthing.SetFolderDevicesAsync(folder.FolderId,
                        state.DeviceIds.Where(id => id != device.DeviceId).ToArray(), cancellationToken);
            if ((await syncthing.DevicesAsync(cancellationToken)).Any(entry => entry.DeviceId == device.DeviceId))
                await syncthing.RemoveDeviceAsync(device.DeviceId, cancellationToken);
            ownership.ReleaseDevice(device.DeviceId);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Offers a folder in this account's space to its computers. An empty path is the whole
    /// account folder: Uncloud's own index lives there, and is kept out by an ignore file written
    /// before Syncthing ever sees the folder.
    /// </summary>
    public async Task<SyncFolder> ShareAsync(string userId, string userRoot, string? relativePath, IReadOnlyList<string>? deviceIds, CancellationToken cancellationToken)
    {
        Require();
        var path = NormalizePath(relativePath);
        NotOnDrive(userRoot, path);
        var fullPath = PathPolicy.Resolve(userRoot, path);
        if (!Directory.Exists(fullPath))
            throw new LibraryException("That folder isn’t in your Uncloud folder.", "not_found");

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var mine = ownership.Devices(userId);
            string[] targets = deviceIds is { Count: > 0 }
                ? deviceIds.Select(id => OwnedDevice(userId, id).DeviceId).Distinct().ToArray()
                : mine.Select(device => device.DeviceId).ToArray();
            if (targets.Length == 0)
                throw new LibraryException("Pair one of your computers before syncing a folder.", "no_devices");

            RejectOverlap(userId, path);
            var id = FolderId(userId, path);
            if ((await syncthing.FoldersAsync(cancellationToken)).Any(folder => folder.Id == id))
                throw new LibraryException("That folder is already syncing.", "conflict");

            return await AddAsync(userId, id, path, fullPath, targets, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Brings a newly paired computer in on everything this account syncs, so it needs no folder
    /// accepted by hand: every folder already synced is sent to it too, and an account syncing
    /// nothing yet starts syncing its whole folder. What the computer should set up comes back.
    /// </summary>
    public async Task<IReadOnlyList<SyncFolder>> IncludeAsync(string userId, string userRoot, string deviceId, CancellationToken cancellationToken)
    {
        Require();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var device = OwnedDevice(userId, deviceId).DeviceId;
            var folders = ownership.Folders(userId);
            if (folders.Count == 0)
                return [await AddAsync(userId, FolderId(userId, ""), "", PathPolicy.Resolve(userRoot, ""), [device], cancellationToken)];

            var live = (await syncthing.FoldersAsync(cancellationToken)).ToDictionary(folder => folder.Id);
            var included = new List<SyncFolder>();
            foreach (var folder in folders)
            {
                // A record Syncthing has lost is reconciliation's to tidy, not something to hand out.
                if (!live.TryGetValue(folder.FolderId, out var state)) continue;
                if (!state.DeviceIds.Contains(device))
                    await syncthing.SetFolderDevicesAsync(folder.FolderId, [.. state.DeviceIds, device], cancellationToken);
                included.Add(new SyncFolder(folder.FolderId, folder.Path, Label(folder.Path),
                    [.. state.DeviceIds.Append(device).Distinct()], state.State, state.Error, state.Files, state.Bytes));
            }
            return included;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Every folder this account shares with one of its computers, with where it is in the
    /// account's folder: what the computer needs to keep each at the same place. Syncthing itself
    /// only tells the computer a folder's name.
    /// </summary>
    public async Task<IReadOnlyList<PairedFolder>> SharedWithAsync(string userId, string deviceId, CancellationToken cancellationToken)
    {
        Require();
        var device = OwnedDevice(userId, deviceId).DeviceId;
        var live = (await syncthing.FoldersAsync(cancellationToken)).ToDictionary(folder => folder.Id);
        return ownership.Folders(userId)
            .Where(folder => live.TryGetValue(folder.FolderId, out var state) && state.DeviceIds.Contains(device))
            .Select(folder => new PairedFolder(folder.FolderId, Label(folder.Path), folder.Path))
            .ToArray();
    }

    /// <summary>
    /// Takes up a folder one of this person's computers has offered, so what is on that computer
    /// arrives here and stays in step. Syncthing offers and waits; without this nothing moves.
    /// </summary>
    public async Task<SyncFolder> AcceptAsync(string userId, string userRoot, string folderId, string? relativePath, CancellationToken cancellationToken)
    {
        Require();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var mine = ownership.Devices(userId).Select(device => device.DeviceId).ToHashSet(StringComparer.Ordinal);
            // An offer from somebody else's computer is answered exactly as one that doesn't exist.
            var offers = (await syncthing.OffersAsync(cancellationToken))
                .Where(offer => offer.FolderId == folderId && mine.Contains(offer.DeviceId))
                .ToArray();
            if (offers.Length == 0)
                throw new LibraryException("None of your computers is offering that folder.", "not_found");
            if (ownership.FindFolder(folderId) is not null
                || (await syncthing.FoldersAsync(cancellationToken)).Any(folder => folder.Id == folderId))
                throw new LibraryException("That folder is already syncing.", "conflict");
            // The same echo Status leaves off the list. Stopping a folder this Uncloud shared
            // leaves the copy on the computer, which offers it back; taking that offer would only
            // start the stopped folder again.
            if (IsOwnFolderId(folderId))
                throw new LibraryException(
                    "That folder came from this Uncloud. To sync it again, choose it under What stays in sync.",
                    "conflict");

            // The offered label comes from the other computer, so it gets this account's rules too.
            var path = NormalizePath(relativePath ?? offers[0].Label);
            if (path.Length == 0)
                throw new LibraryException("Choose a folder inside your Uncloud folder to keep this in.", "unsupported");
            NotOnDrive(userRoot, path);
            RejectOverlap(userId, path);
            var fullPath = PathPolicy.Resolve(userRoot, path);
            Directory.CreateDirectory(fullPath);
            PathPolicy.RejectLink(fullPath);

            return await AddAsync(userId, folderId, path, fullPath,
                offers.Select(offer => offer.DeviceId).Distinct().ToArray(), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stops syncing a folder. The files stay here, and stay on the computers too.</summary>
    public async Task StopAsync(string userId, string folderId, CancellationToken cancellationToken)
    {
        Require();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var folder = ownership.Folders(userId).FirstOrDefault(entry => entry.FolderId == folderId)
                ?? throw new LibraryException("You aren’t syncing that folder.", "not_found");
            if ((await syncthing.FoldersAsync(cancellationToken)).Any(entry => entry.Id == folder.FolderId))
                await syncthing.RemoveFolderAsync(folder.FolderId, cancellationToken);
            ownership.ReleaseFolder(folder.FolderId);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Stops or restarts every computer an account paired, when it is disabled or enabled. If
    /// Syncthing can't be reached now, <see cref="ReconcileAsync"/> does it when it can.
    /// </summary>
    public async Task SuspendAsync(string userId, bool suspended, CancellationToken cancellationToken)
    {
        var devices = ownership.Devices(userId);
        if (devices.Count == 0 || !syncthing.IsAvailable) return;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var live = (await syncthing.DevicesAsync(cancellationToken)).ToDictionary(device => device.DeviceId);
            foreach (var device in devices)
                if (live.TryGetValue(device.DeviceId, out var state) && state.Paused != suspended)
                    await syncthing.PauseDeviceAsync(device.DeviceId, suspended, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Deletes an account's syncing along with the account. The account's folder stays, as it
    /// always does, but nothing may carry on writing into it afterwards — so if Syncthing can't be
    /// reached to be told, the account isn't deleted.
    /// </summary>
    /// <remarks>
    /// Syncthing is cleaned up first and <paramref name="deleteAccount"/> runs last, because deleting
    /// the account cascades away the records that say what to clean up. Each record goes only once
    /// its computer or folder is gone from Syncthing, so a failure part-way leaves an account whose
    /// remaining records are exactly what is left to do, and deleting it again finishes the job.
    /// Anything that must not happen unless the account really goes belongs in
    /// <paramref name="deleteAccount"/>, not before this.
    /// </remarks>
    public Task ForgetAsync(string userId, Action deleteAccount, CancellationToken cancellationToken) =>
        ForgetAsync(userId, () =>
        {
            deleteAccount();
            return Task.CompletedTask;
        }, cancellationToken);

    /// <inheritdoc cref="ForgetAsync(string, Action, CancellationToken)"/>
    public async Task ForgetAsync(string userId, Func<Task> deleteAccount, CancellationToken cancellationToken)
    {
        var devices = ownership.Devices(userId);
        var folders = ownership.Folders(userId);
        if ((devices.Count > 0 || folders.Count > 0) && !syncthing.IsAvailable)
            throw new LibraryException(
                "This account still syncs with its computers, and Uncloud can’t reach Syncthing to stop that. Try again once Syncthing is running.",
                "sync_unavailable");

        // An account that won't be deleted (the last administrator, say) keeps its computers.
        users.RequireDeletable(userId);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Once started, a closed browser tab is no reason to stop half-way.
            var uncancelled = CancellationToken.None;
            if (devices.Count > 0 || folders.Count > 0)
            {
                var liveFolders = (await syncthing.FoldersAsync(uncancelled)).Select(folder => folder.Id).ToHashSet();
                foreach (var folder in folders)
                {
                    if (liveFolders.Contains(folder.FolderId))
                        await syncthing.RemoveFolderAsync(folder.FolderId, uncancelled);
                    ownership.ReleaseFolder(folder.FolderId);
                }
                var liveDevices = (await syncthing.DevicesAsync(uncancelled)).Select(device => device.DeviceId).ToHashSet();
                foreach (var device in devices)
                {
                    if (liveDevices.Contains(device.DeviceId))
                        await syncthing.RemoveDeviceAsync(device.DeviceId, uncancelled);
                    ownership.ReleaseDevice(device.DeviceId);
                }
            }
            await deleteAccount();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Brings Syncthing's configuration back in line with what Uncloud recorded: run when
    /// Syncthing comes up and when the host's folder moves. Folders follow the host's folder,
    /// disabled accounts' computers stay paused, every folder keeps versions, and folders set up
    /// before syncing was per-account are given to the account whose folder they are in.
    /// </summary>
    public async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        if (!syncthing.IsAvailable || host.RootPath is not { } hostRoot) return;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var usersDirectory = Path.Combine(hostRoot, UserPaths.UsersDirectory);
            var liveFolders = await syncthing.FoldersAsync(cancellationToken);
            var liveDevices = (await syncthing.DevicesAsync(cancellationToken)).ToDictionary(device => device.DeviceId);

            foreach (var folder in liveFolders.Where(folder => ownership.FindFolder(folder.Id) is null))
            {
                var relative = Path.GetRelativePath(usersDirectory, folder.Path);
                if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)) continue;
                var parts = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                if (users.Find(parts[0]) is null)
                {
                    // Syncing into the folder of an account that no longer exists: whatever left
                    // it there, nobody may keep writing into it.
                    logger.LogWarning("Stopped synced folder {Folder}, which belonged to a deleted account", folder.Id);
                    await syncthing.RemoveFolderAsync(folder.Id, cancellationToken);
                    continue;
                }
                if (parts.Length < 2) continue;
                var owner = parts[0];
                if (!ownership.ClaimFolder(owner, folder.Id, string.Join('/', parts[1..]))) continue;
                logger.LogInformation("Gave synced folder {Folder} to the account whose folder it is in", folder.Id);
                foreach (var deviceId in folder.DeviceIds)
                    if (ownership.FindDevice(deviceId) is null && liveDevices.TryGetValue(deviceId, out var device))
                        ownership.ClaimDevice(owner, deviceId, device.Name);
            }

            foreach (var folder in ownership.Folders())
            {
                var state = liveFolders.FirstOrDefault(entry => entry.Id == folder.FolderId);
                if (state is null)
                {
                    logger.LogWarning("Synced folder {Folder} is no longer in Syncthing's configuration", folder.FolderId);
                    ownership.ReleaseFolder(folder.FolderId);
                    continue;
                }
                // Moving the host's folder moves where every account's folders are. If the new
                // one doesn't hold them, Syncthing finds no folder marker and stops rather than
                // treating an empty folder as everything having been deleted.
                var expected = Path.Combine([usersDirectory, folder.UserId, .. folder.Path.Split('/', StringSplitOptions.RemoveEmptyEntries)]);
                if (!string.Equals(state.Path, expected, StringComparison.Ordinal))
                    await syncthing.SetFolderPathAsync(folder.FolderId, expected, cancellationToken);
                if (!state.Versioned) await syncthing.KeepVersionsAsync(folder.FolderId, cancellationToken);
                if (Directory.Exists(expected)) GuardMetadata(expected);
            }


            foreach (var device in ownership.Devices())
            {
                var disabled = users.Find(device.UserId) is not { IsActive: true };
                if (!liveDevices.TryGetValue(device.DeviceId, out var state))
                {
                    if (!disabled) await syncthing.AddDeviceAsync(device.DeviceId, device.Name, cancellationToken);
                    continue;
                }
                if (state.Paused != disabled)
                    await syncthing.PauseDeviceAsync(device.DeviceId, disabled, cancellationToken);
            }

            // Last, so a Syncthing that refuses it has still had everything above put right. Asked
            // again rather than reusing the list above: folders of deleted accounts are gone.
            await HoldAsync(await syncthing.FoldersAsync(cancellationToken), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Tells Syncthing how much of the drive to leave free in every folder, so what computers send
    /// stops at the storage allotment as everything else Uncloud writes does. Run when the allotment
    /// changes and every so often after, because what has to be left free moves when something
    /// else on the computer takes space or gives it back.
    /// </summary>
    public async Task HoldToAllotmentAsync(CancellationToken cancellationToken)
    {
        if (allotment is null || !syncthing.IsAvailable || ownership.Folders().Count == 0) return;
        // Measured afresh first if the last walk has gone stale, and outside the gate, since a walk
        // can take a while: answering from the old walk would leave whatever changed since for the
        // next time round.
        await Task.Run(allotment.Refresh, cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await HoldAsync(await syncthing.FoldersAsync(cancellationToken), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task HoldAsync(IReadOnlyList<SyncthingFolder> folders, CancellationToken cancellationToken)
    {
        // Only folders Uncloud keeps for somebody. Anything else in Syncthing's configuration is
        // left as it is, here as everywhere: it may not even be on the same drive.
        var ours = folders.Where(folder => ownership.FindFolder(folder.Id) is not null).ToArray();
        // Nothing synced, nothing to tell — and no reason to measure what Uncloud holds.
        if (allotment is null || ours.Length == 0) return;
        var keep = allotment.KeepFree();
        foreach (var folder in ours)
            if (!CloseEnough(folder.KeepFree, keep))
                await syncthing.SetKeepFreeAsync(folder.Id, keep, cancellationToken);
    }

    /// <summary>
    /// Whether a folder already leaves about what it should. Changing a folder's configuration
    /// restarts it in Syncthing, so it isn't done for every few megabytes something else on the
    /// computer writes or deletes — only past the room Uncloud holds back from its own writes.
    /// </summary>
    internal static bool CloseEnough(long? leaves, long? wanted) =>
        leaves is { } now ? wanted is { } bytes && Math.Abs(now - bytes) < Storage.Headroom : wanted is null;

    /// <summary>A stable id per account and path, so the same folder is recognisable again.</summary>
    public static string FolderId(string userId, string relativePath)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}\n{relativePath.ToLowerInvariant()}"));
        var slug = new string(Label(relativePath).ToLowerInvariant()
            .Select(character => char.IsAsciiLetterOrDigit(character) ? character : '-').ToArray()).Trim('-');
        if (slug.Length > 24) slug = slug[..24].Trim('-');
        if (slug.Length == 0) slug = "folder";
        return $"uncloud-{slug}-{Convert.ToHexString(digest)[..12].ToLowerInvariant()}";
    }

    /// <summary>
    /// Whether a folder ID is one an Uncloud made (<see cref="FolderId"/>), rather than one somebody
    /// chose in Syncthing on their own computer, or with <c>uncloud sync</c> on Linux, whose IDs start
    /// with <c>from-</c>. The Mac app never makes folders of its own.
    /// </summary>
    public static bool IsOwnFolderId(string folderId) => folderId.StartsWith("uncloud-", StringComparison.Ordinal);

    /// <summary>What the folder is called on the other computer, which is where it lands by default.</summary>
    public static string Label(string relativePath) =>
        relativePath.Length == 0 ? "Uncloud" : relativePath[(relativePath.LastIndexOf('/') + 1)..];

    /// <summary>
    /// Syncthing shows IDs in eight dashed groups but accepts them without; people paste either.
    /// The checksum characters are Syncthing's to verify.
    /// </summary>
    public static string NormalizeDeviceId(string? deviceId)
    {
        var compact = new string((deviceId ?? "").Where(character => character is not ('-' or ' ')).ToArray())
            .Trim().ToUpperInvariant();
        if (!DeviceIdPattern.IsMatch(compact))
            throw new LibraryException(
                "That doesn’t look like a device ID. Copy the whole ID from Syncthing on your computer.", "invalid_device");
        return string.Join('-', Enumerable.Range(0, 8).Select(group => compact.Substring(group * 7, 7)));
    }

    private static string NormalizePath(string? relativePath) =>
        string.Join('/', (relativePath ?? "").Trim().Split('/', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// One folder synced inside another would be two Syncthing folders fighting over the same
    /// files, so a folder can't be synced inside one already synced, or around one.
    /// </summary>
    private void RejectOverlap(string userId, string path)
    {
        foreach (var existing in ownership.Folders(userId))
        {
            var a = existing.Path;
            if (a.Equals(path, StringComparison.OrdinalIgnoreCase))
                throw new LibraryException("That folder is already syncing.", "conflict");
            if (a.Length == 0 || path.StartsWith(a + "/", StringComparison.OrdinalIgnoreCase))
                throw new LibraryException($"That folder is inside {Label(a)}, which already syncs.", "conflict");
            if (path.Length == 0 || a.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase))
                throw new LibraryException($"That folder holds {Label(a)}, which already syncs on its own. Stop syncing it first.", "conflict");
        }
    }

    private async Task<SyncFolder> AddAsync(string userId, string id, string path, string fullPath, string[] devices, CancellationToken cancellationToken)
    {
        // Written before Syncthing knows the folder exists, so its first scan already skips
        // Uncloud's index. Copying a live SQLite database between machines corrupts it.
        GuardMetadata(fullPath);
        if (!ownership.ClaimFolder(userId, id, path))
            throw new LibraryException("That folder is already syncing.", "conflict");
        try
        {
            // Held to the allotment from the start, not from the next time anybody looks.
            await syncthing.AddFolderAsync(id, Label(path), fullPath, devices, allotment?.KeepFree(), cancellationToken);
        }
        catch
        {
            ownership.ReleaseFolder(id);
            throw;
        }
        return new SyncFolder(id, path, Label(path), devices, null, null, 0, 0);
    }

    /// <summary>
    /// Keeps Uncloud's own metadata out of a synced folder, adding to whatever ignore rules are
    /// already there rather than replacing them.
    /// </summary>
    public static void GuardMetadata(string folderPath, string? driveName = null)
    {
        var file = Path.Combine(folderPath, IgnoreFile);
        PathPolicy.RejectLink(file);
        var lines = File.Exists(file) ? File.ReadAllLines(file).ToList() : [];
        // .mail is the copy of somebody's mail, index included, and .calendar of their calendars. Same reason as
        // .homebase: each is a live database, and a deletion on a computer would delete the copy here.
        string[] required = [".homebase", ".mail", ".calendar", "(?d).DS_Store"];
        var missing = required.Where(pattern => !lines.Contains(pattern)).ToArray();
        // The folder on the added drive, at the top of somebody's files, is there for them and no computer of theirs. The
        // first rule that fits is the one Syncthing goes by, so nothing already in the file may come before it.
        driveName ??= DriveFolders.At(folderPath)?.Name;
        var apart = driveName is not null ? Apart(driveName).Where(rule => !lines.Contains(rule)).ToArray() : [];
        if (missing.Length == 0 && apart.Length == 0) return;
        if (lines.Count == 0) lines.Add("// Written by Uncloud. .homebase, .mail and .calendar are its own, and must never be synced.");
        lines.AddRange(missing);
        lines.InsertRange(0, apart);
        File.WriteAllLines(file, lines);
    }

    /// <summary>Lets something at the top of a folder sync again that was kept out of it as the added drive's.</summary>
    internal static void LetSync(string folderPath, string name)
    {
        var file = Path.Combine(folderPath, IgnoreFile);
        PathPolicy.RejectLink(file);
        if (!File.Exists(file)) return;
        var lines = File.ReadAllLines(file);
        var apart = Apart(name);
        var kept = lines.Where(line => !apart.Contains(line)).ToArray();
        if (kept.Length < lines.Length) File.WriteAllLines(file, kept);
    }

    /// <summary>
    /// The rules that leave out one thing at the top of a synced folder, whatever is in its name. Some drives keep an accent
    /// apart from its letter however the name was given, so a name with one is there both ways.
    /// </summary>
    private static string[] Apart(string name) =>
        new[] { name, name.Normalize(NormalizationForm.FormC), name.Normalize(NormalizationForm.FormD) }.Distinct(StringComparer.Ordinal)
            .Select(one => "/" + string.Concat(one.Select(letter => letter is '*' or '?' or '[' or ']' or '{' or '}' or '\\' ? $"\\{letter}" : letter.ToString())))
            .ToArray();

    private static void NotOnDrive(string userRoot, string path)
    {
        if (DriveFolders.At(userRoot) is { } drive && drive.HoldsRelative(path))
            throw new LibraryException($"What’s in “{drive.Name}” isn’t synced to computers.", "unsupported");
    }

    /// <summary>
    /// The same for every account's whole folder that's already synced. A folder synced from now on is guarded as it's
    /// added; this covers one that started syncing before there was mail, or calendars, to keep out of it. Run before
    /// either is written. A folder that's a link, or under one, isn't followed: what's there isn't Uncloud's to change.
    /// </summary>
    public static void GuardAccounts(string hostRoot, ILogger logger)
    {
        try
        {
            var users = PathPolicy.Resolve(hostRoot, UserPaths.UsersDirectory);
            if (!Directory.Exists(users)) return;
            foreach (var userRoot in Directory.EnumerateDirectories(users))
            {
                try
                {
                    PathPolicy.RejectLink(userRoot);
                    if (File.Exists(Path.Combine(userRoot, IgnoreFile))) GuardMetadata(userRoot);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException)
                {
                    logger.LogWarning(error, "Couldn't keep mail and calendars out of a synced folder");
                }
            }
        }
        // The host's folder isn't there, or went while it was being read.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException)
        {
            logger.LogWarning(error, "Couldn't look for synced folders to keep mail and calendars out of");
        }
    }

    private SyncOwnership.Device OwnedDevice(string userId, string deviceId)
    {
        string id;
        try { id = NormalizeDeviceId(deviceId); }
        catch (LibraryException) { throw new LibraryException("That isn’t one of your computers.", "not_found"); }
        return ownership.FindDevice(id) is { } device && device.UserId == userId
            ? device
            : throw new LibraryException("That isn’t one of your computers.", "not_found");
    }

    private void Require()
    {
        if (!syncthing.IsAvailable)
            throw new LibraryException(
                syncthing.Unavailable ?? "Syncthing isn’t running, so Uncloud can’t reach your computers.", "sync_unavailable");
    }
}
