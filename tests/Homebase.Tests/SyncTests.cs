using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Sync;
using Microsoft.Extensions.Logging.Abstractions;

namespace Homebase.Tests;

/// <summary>
/// Syncing one account's folders with that person's own computers, through a Syncthing whose
/// configuration is shared by the whole host. Every test here is about one of two things: what
/// changes on a laptop reaches the host, and nobody reaches anybody else's.
/// </summary>
public sealed class SyncTests : IDisposable
{
    private const string Laptop = "ZZZZZZZ-YYYYYYY-XXXXXXX-WWWWWWW-VVVVVVV-UUUUUUU-TTTTTTT-SSSSSSS";
    private const string Desktop = "QQQQQQQ-RRRRRRR-SSSSSSS-TTTTTTT-UUUUUUU-VVVVVVV-WWWWWWW-XXXXXXX";

    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeSyncthing _syncthing = new();
    private readonly UserStore _users;
    private readonly HostService _host;
    private readonly SyncOwnership _ownership;
    private readonly SyncService _sync;
    private readonly UserAccount _ada;
    private readonly UserAccount _bo;
    private readonly string _adaRoot;
    private readonly string _boRoot;

    static SyncTests() => PasswordHasher.Override = 1_000;

    public SyncTests()
    {
        Directory.CreateDirectory(_temporary);
        var database = new ControlDatabase(Path.Combine(_temporary, "Config"));
        _users = new UserStore(database);
        _host = new HostService(database);
        _host.SelectRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);
        _ownership = new SyncOwnership(database);
        _sync = new SyncService(_syncthing, _ownership, _host, _users, NullLogger<SyncService>.Instance);
        _ada = _users.CreateFirstAdmin("ada", "Ada", TestHost.Password);
        _bo = _users.Create("bo", "Bo", TestHost.Password, false);
        _adaRoot = UserPaths.RootFor(_host.RequireRoot(), _ada.Id);
        _boRoot = UserPaths.RootFor(_host.RequireRoot(), _bo.Id);
        Directory.CreateDirectory(Path.Combine(_adaRoot, "Documents", "Taxes"));
        Directory.CreateDirectory(Path.Combine(_adaRoot, ".homebase"));
    }

    [Fact]
    public async Task Pairing_checks_the_device_id_and_accepts_it_however_it_was_copied()
    {
        foreach (var id in new[] { "", "not-a-device-id", "AAAAAAA-BBBBBBB", Laptop.Replace('Z', '1') })
            Assert.Equal("invalid_device", (await Assert.ThrowsAsync<LibraryException>(
                () => _sync.PairAsync(_ada.Id, id, null, CancellationToken.None))).Code);
        // The host's own ID is a mistake worth naming rather than a computer to pair with.
        Assert.Equal("invalid_device", (await Assert.ThrowsAsync<LibraryException>(
            () => _sync.PairAsync(_ada.Id, FakeSyncthing.Self, null, CancellationToken.None))).Code);

        await _sync.PairAsync(_ada.Id, Laptop.Replace("-", "").ToLowerInvariant(), " Ada’s laptop ", CancellationToken.None);

        Assert.Equal("Ada’s laptop", Assert.Single(_syncthing.Devices).Value.Name);
        Assert.True(_syncthing.Devices.ContainsKey(Laptop));
        Assert.Equal("conflict", (await Assert.ThrowsAsync<LibraryException>(
            () => _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None))).Code);
    }

    [Fact]
    public async Task A_computer_belongs_to_one_account_and_the_refusal_says_nothing_about_whose()
    {
        await _sync.PairAsync(_ada.Id, Laptop, "Ada’s laptop", CancellationToken.None);

        var refused = await Assert.ThrowsAsync<LibraryException>(
            () => _sync.PairAsync(_bo.Id, Laptop, "Mine now", CancellationToken.None));

        Assert.Equal("conflict", refused.Code);
        Assert.DoesNotContain("ada", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(_ada.Id, _ownership.FindDevice(Laptop)!.UserId);
        Assert.Equal("Ada’s laptop", _syncthing.Devices[Laptop].Name);
    }

    [Fact]
    public async Task A_computer_another_account_has_is_refused_with_how_to_move_it_and_moves_once_let_go()
    {
        // Added to the wrong account by whoever happened to be signed in on the phone that approved it.
        await _sync.PairAsync(_ada.Id, Laptop, "Bo’s laptop", CancellationToken.None);

        var refused = await Assert.ThrowsAsync<LibraryException>(
            () => _sync.PairAsync(_bo.Id, Laptop, "Bo’s laptop", CancellationToken.None));
        Assert.Equal("conflict", refused.Code);
        Assert.Contains("sign in as the account that has it, open Computers and click Remove next to it, then try again",
            refused.Message);

        // Done as it says: the account that has it removes it, and then it can be added.
        await _sync.UnpairAsync(_ada.Id, Laptop, CancellationToken.None);
        await _sync.PairAsync(_bo.Id, Laptop, "Bo’s laptop", CancellationToken.None);

        Assert.Equal(_bo.Id, _ownership.FindDevice(Laptop)!.UserId);
        Assert.Empty((await _sync.StatusAsync(_ada.Id, CancellationToken.None)).Devices);
        Assert.Equal(Laptop, Assert.Single((await _sync.StatusAsync(_bo.Id, CancellationToken.None)).Devices).DeviceId);
    }

    [Fact]
    public async Task Each_account_sees_only_its_own_computers_folders_and_offers()
    {
        await _sync.PairAsync(_ada.Id, Laptop, "Ada’s laptop", CancellationToken.None);
        await _sync.ShareAsync(_ada.Id, _adaRoot, "Documents", null, CancellationToken.None);
        _syncthing.Offers.Add(new SyncthingOffer("ada-photos", "Photos", Laptop));
        await _sync.PairAsync(_bo.Id, Desktop, "Bo’s desktop", CancellationToken.None);

        var bo = await _sync.StatusAsync(_bo.Id, CancellationToken.None);
        var ada = await _sync.StatusAsync(_ada.Id, CancellationToken.None);

        Assert.Equal(Desktop, Assert.Single(bo.Devices).DeviceId);
        Assert.Empty(bo.Folders);
        Assert.Empty(bo.Offers);
        Assert.Equal(Laptop, Assert.Single(ada.Devices).DeviceId);
        Assert.Equal("Documents", Assert.Single(ada.Folders).Path);
        Assert.Equal("ada-photos", Assert.Single(ada.Offers).FolderId);
        Assert.Equal(FakeSyncthing.Self, bo.HostDeviceId);
    }

    [Fact]
    public async Task A_folder_stopped_here_isnt_shown_as_offered_when_the_computer_still_has_it()
    {
        await _sync.PairAsync(_ada.Id, Laptop, "Ada’s laptop", CancellationToken.None);
        var everything = await _sync.ShareAsync(_ada.Id, _adaRoot, "", null, CancellationToken.None);
        await _sync.StopAsync(_ada.Id, everything.Id, CancellationToken.None);
        // The laptop kept its copy, as stopping says it will, and goes on offering it back.
        _syncthing.Offers.Add(new SyncthingOffer(everything.Id, "Uncloud", Laptop));
        // A folder somebody made in Syncthing on their computer is still an offer.
        _syncthing.Offers.Add(new SyncthingOffer("abcde-12345", "Photos", Laptop));

        var status = await _sync.StatusAsync(_ada.Id, CancellationToken.None);
        Assert.Equal("abcde-12345", Assert.Single(status.Offers).FolderId);
        // Hidden from the list, and refused if asked for anyway: it would only start again.
        var refused = await Assert.ThrowsAsync<LibraryException>(
            () => _sync.AcceptAsync(_ada.Id, _adaRoot, everything.Id, "Again", CancellationToken.None));
        Assert.Equal("conflict", refused.Code);
        Assert.False(_syncthing.Folders.ContainsKey(everything.Id));
    }

    [Fact]
    public async Task The_whole_account_folder_syncs_both_ways_without_ever_carrying_the_index()
    {
        await _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None);

        var folder = await _sync.ShareAsync(_ada.Id, _adaRoot, "", null, CancellationToken.None);

        var configured = _syncthing.Folders[folder.Id];
        Assert.Equal(_adaRoot, configured.Path);
        Assert.Equal("Uncloud", configured.Label);
        Assert.Equal([Laptop], configured.DeviceIds);
        // The ignore file was already there when Syncthing first saw the folder, so there is no
        // first scan that could pick up a live SQLite database.
        var ignored = _syncthing.IgnoresWhenAdded[folder.Id]!.Split('\n').Select(line => line.Trim()).ToList();
        Assert.Contains(".homebase", ignored);
        Assert.Contains(".mail", ignored);
        Assert.Contains(".calendar", ignored);
        Assert.True(configured.Versioned);
    }

    [Fact]
    public void Folders_already_syncing_keep_mail_and_calendars_out_and_links_arent_followed()
    {
        var host = Directory.CreateTempSubdirectory("homebase-guard-").FullName;
        try
        {
            string Folder(params string[] parts)
            {
                var folder = Directory.CreateDirectory(Path.Combine([host, .. parts])).FullName;
                File.WriteAllText(Path.Combine(folder, SyncService.IgnoreFile), "*.tmp\n");
                return folder;
            }
            string Ignored(string folder) => File.ReadAllText(Path.Combine(folder, SyncService.IgnoreFile));
            var theirs = Folder("root", "users", "ada");
            var elsewhere = Folder("elsewhere");
            Directory.CreateSymbolicLink(Path.Combine(host, "root", "users", "linked"), elsewhere);

            SyncService.GuardAccounts(Path.Combine(host, "root"), NullLogger.Instance);
            Assert.Contains(".mail", Ignored(theirs));
            Assert.Contains(".calendar", Ignored(theirs));
            Assert.Equal("*.tmp\n", Ignored(elsewhere));

            // Nor is the folder of everybody's, when that's the link.
            var outside = Folder("outside", "bo");
            Directory.CreateDirectory(Path.Combine(host, "other"));
            Directory.CreateSymbolicLink(Path.Combine(host, "other", "users"), Path.Combine(host, "outside"));
            SyncService.GuardAccounts(Path.Combine(host, "other"), NullLogger.Instance);
            Assert.Equal("*.tmp\n", Ignored(outside));
            // And a host whose folder isn't there starts all the same.
            SyncService.GuardAccounts(Path.Combine(host, "gone"), NullLogger.Instance);
        }
        finally { Directory.Delete(host, recursive: true); }
    }

    [Fact]
    public async Task An_existing_ignore_file_is_added_to_rather_than_replaced()
    {
        await _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None);
        var ignore = Path.Combine(_adaRoot, "Documents", SyncService.IgnoreFile);
        await File.WriteAllTextAsync(ignore, "*.tmp\n");

        await _sync.ShareAsync(_ada.Id, _adaRoot, "Documents", null, CancellationToken.None);
        SyncService.GuardMetadata(Path.Combine(_adaRoot, "Documents"));

        var lines = await File.ReadAllLinesAsync(ignore);
        Assert.Equal("*.tmp", lines[0]);
        Assert.Single(lines, line => line == ".homebase");
        Assert.Single(lines, line => line == ".mail");
        Assert.Single(lines, line => line == ".calendar");
    }

    [Fact]
    public async Task Syncing_stays_inside_the_account_folder()
    {
        await _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None);
        await _sync.PairAsync(_bo.Id, Desktop, null, CancellationToken.None);

        foreach (var path in new[] { "../outside", "Documents/../../outside", ".homebase", "Documents/.hidden", $"../{_bo.Id}", "../../users" })
            await Assert.ThrowsAsync<LibraryException>(() => _sync.ShareAsync(_ada.Id, _adaRoot, path, null, CancellationToken.None));
        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(
            () => _sync.ShareAsync(_ada.Id, _adaRoot, "Missing", null, CancellationToken.None))).Code);
        Assert.Empty(_syncthing.Folders);
    }

    [Fact]
    public async Task A_folder_can_only_go_to_your_own_computers()
    {
        Assert.Equal("no_devices", (await Assert.ThrowsAsync<LibraryException>(
            () => _sync.ShareAsync(_ada.Id, _adaRoot, "Documents", null, CancellationToken.None))).Code);
        await _sync.PairAsync(_bo.Id, Desktop, null, CancellationToken.None);

        // Naming somebody else's computer gets the same answer as naming one that doesn't exist.
        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(
            () => _sync.ShareAsync(_ada.Id, _adaRoot, "Documents", [Desktop], CancellationToken.None))).Code);
        Assert.Empty(_syncthing.Folders);
    }

    [Fact]
    public async Task Folders_inside_or_around_one_already_syncing_are_refused()
    {
        await _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None);
        await _sync.ShareAsync(_ada.Id, _adaRoot, "Documents", null, CancellationToken.None);

        foreach (var path in new[] { "Documents", "Documents/Taxes", "" })
            Assert.Equal("conflict", (await Assert.ThrowsAsync<LibraryException>(
                () => _sync.ShareAsync(_ada.Id, _adaRoot, path, null, CancellationToken.None))).Code);
        Assert.Single(_syncthing.Folders);
    }

    [Fact]
    public void The_same_path_in_two_accounts_is_two_different_folders()
    {
        Assert.NotEqual(SyncService.FolderId(_ada.Id, "Documents"), SyncService.FolderId(_bo.Id, "Documents"));
        Assert.Equal(SyncService.FolderId(_ada.Id, "Documents"), SyncService.FolderId(_ada.Id, "documents"));
        Assert.StartsWith("uncloud-documents-", SyncService.FolderId(_ada.Id, "Documents"));
    }

    [Fact]
    public async Task A_folder_offered_by_your_computer_is_kept_where_you_say()
    {
        await _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None);
        _syncthing.Offers.Add(new SyncthingOffer("laptop-desktop", "Desktop", Laptop));

        var folder = await _sync.AcceptAsync(_ada.Id, _adaRoot, "laptop-desktop", "From laptop/Desktop", CancellationToken.None);

        Assert.Equal("From laptop/Desktop", folder.Path);
        Assert.True(Directory.Exists(Path.Combine(_adaRoot, "From laptop", "Desktop")));
        Assert.Equal(Path.Combine(_adaRoot, "From laptop", "Desktop"), _syncthing.Folders["laptop-desktop"].Path);
        Assert.Equal([Laptop], _syncthing.Folders["laptop-desktop"].DeviceIds);
        Assert.NotNull(_syncthing.IgnoresWhenAdded["laptop-desktop"]);
    }

    [Fact]
    public async Task Another_accounts_offer_cannot_be_taken_up_and_an_offered_name_gets_the_same_rules()
    {
        await _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None);
        await _sync.PairAsync(_bo.Id, Desktop, null, CancellationToken.None);
        _syncthing.Offers.Add(new SyncthingOffer("ada-photos", "Photos", Laptop));
        _syncthing.Offers.Add(new SyncthingOffer("sneaky", "../escape", Desktop));

        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(
            () => _sync.AcceptAsync(_bo.Id, _boRoot, "ada-photos", "Photos", CancellationToken.None))).Code);
        // The label comes from the other computer, so it is held to this account's rules too.
        await Assert.ThrowsAsync<LibraryException>(() => _sync.AcceptAsync(_bo.Id, _boRoot, "sneaky", null, CancellationToken.None));
        Assert.Equal("unsupported", (await Assert.ThrowsAsync<LibraryException>(
            () => _sync.AcceptAsync(_bo.Id, _boRoot, "sneaky", "/", CancellationToken.None))).Code);
        Assert.Empty(_syncthing.Folders);
        Assert.False(Directory.Exists(Path.Combine(_host.RequireRoot(), UserPaths.UsersDirectory, "escape")));
    }

    [Fact]
    public async Task Stopping_a_folder_leaves_its_files_and_only_its_owner_can()
    {
        await _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None);
        var folder = await _sync.ShareAsync(_ada.Id, _adaRoot, "Documents", null, CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(_adaRoot, "Documents", "note.txt"), "keep me");

        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(
            () => _sync.StopAsync(_bo.Id, folder.Id, CancellationToken.None))).Code);
        Assert.Single(_syncthing.Folders);

        await _sync.StopAsync(_ada.Id, folder.Id, CancellationToken.None);

        Assert.Empty(_syncthing.Folders);
        Assert.Empty(_ownership.Folders(_ada.Id));
        Assert.Equal("keep me", await File.ReadAllTextAsync(Path.Combine(_adaRoot, "Documents", "note.txt")));
    }

    [Fact]
    public async Task Unpairing_takes_the_computer_off_every_folder_and_only_its_owner_can()
    {
        await _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None);
        await _sync.PairAsync(_ada.Id, Desktop, null, CancellationToken.None);
        var folder = await _sync.ShareAsync(_ada.Id, _adaRoot, "Documents", null, CancellationToken.None);

        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(
            () => _sync.UnpairAsync(_bo.Id, Laptop, CancellationToken.None))).Code);

        await _sync.UnpairAsync(_ada.Id, Laptop, CancellationToken.None);

        Assert.False(_syncthing.Devices.ContainsKey(Laptop));
        Assert.Equal([Desktop], _syncthing.Folders[folder.Id].DeviceIds);
        Assert.Null(_ownership.FindDevice(Laptop));
    }

    [Fact]
    public async Task A_disabled_accounts_computers_stop_syncing_until_it_is_enabled()
    {
        await _sync.PairAsync(_bo.Id, Desktop, null, CancellationToken.None);

        await _sync.SuspendAsync(_bo.Id, true, CancellationToken.None);
        Assert.True(_syncthing.Devices[Desktop].Paused);

        await _sync.SuspendAsync(_bo.Id, false, CancellationToken.None);
        Assert.False(_syncthing.Devices[Desktop].Paused);

        // Disabled while Syncthing wasn't listening: caught up as soon as it is.
        _users.SetDisabled(_bo.Id, true);
        await _sync.ReconcileAsync(CancellationToken.None);
        Assert.True(_syncthing.Devices[Desktop].Paused);
    }

    [Fact]
    public async Task Deleting_an_account_stops_everything_it_synced_but_not_while_syncthing_is_unreachable()
    {
        await _sync.PairAsync(_bo.Id, Desktop, null, CancellationToken.None);
        Directory.CreateDirectory(Path.Combine(_boRoot, "Notes"));
        await _sync.ShareAsync(_bo.Id, _boRoot, "Notes", null, CancellationToken.None);

        _syncthing.Down = "Syncthing isn’t running.";
        Assert.Equal("sync_unavailable", (await Assert.ThrowsAsync<LibraryException>(
            () => _sync.ForgetAsync(_bo.Id, () => _users.Delete(_bo.Id), CancellationToken.None))).Code);
        Assert.NotNull(_users.Find(_bo.Id));

        _syncthing.Down = null;
        await _sync.ForgetAsync(_bo.Id, () => _users.Delete(_bo.Id), CancellationToken.None);

        Assert.Null(_users.Find(_bo.Id));
        Assert.Empty(_syncthing.Folders);
        Assert.Empty(_syncthing.Devices);
        Assert.Empty(_ownership.Devices());
    }

    [Fact]
    public async Task A_deletion_that_fails_part_way_keeps_the_account_and_what_is_left_to_undo()
    {
        await _sync.PairAsync(_bo.Id, Desktop, null, CancellationToken.None);
        Directory.CreateDirectory(Path.Combine(_boRoot, "Notes"));
        await _sync.ShareAsync(_bo.Id, _boRoot, "Notes", null, CancellationToken.None);
        _syncthing.FailNextDeviceRemoval = true;

        await Assert.ThrowsAsync<LibraryException>(
            () => _sync.ForgetAsync(_bo.Id, () => _users.Delete(_bo.Id), CancellationToken.None));

        // The folder went; the computer didn't, and the record of it is still there to finish with.
        Assert.NotNull(_users.Find(_bo.Id));
        Assert.Empty(_syncthing.Folders);
        Assert.Equal(_bo.Id, _ownership.FindDevice(Desktop)!.UserId);

        await _sync.ForgetAsync(_bo.Id, () => _users.Delete(_bo.Id), CancellationToken.None);

        Assert.Null(_users.Find(_bo.Id));
        Assert.Empty(_syncthing.Devices);
    }

    [Fact]
    public async Task A_folder_left_syncing_into_a_deleted_accounts_space_is_stopped()
    {
        _syncthing.Folders["orphan"] = new SyncthingFolder("orphan", "Orphan",
            Path.Combine(_host.RequireRoot(), UserPaths.UsersDirectory, "gone-account-id", "Notes"), [], "idle", null, 0, 0, true);

        await _sync.ReconcileAsync(CancellationToken.None);

        Assert.False(_syncthing.Folders.ContainsKey("orphan"));
    }

    [Fact]
    public async Task An_account_that_cannot_be_deleted_keeps_syncing()
    {
        await _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None);

        // Ada is the only administrator, so deleting her is refused, and her laptop stays paired.
        await Assert.ThrowsAsync<LibraryException>(
            () => _sync.ForgetAsync(_ada.Id, () => _users.Delete(_ada.Id), CancellationToken.None));

        Assert.True(_syncthing.Devices.ContainsKey(Laptop));
    }

    [Fact]
    public async Task Folders_from_before_syncing_was_per_account_go_to_the_account_they_are_in()
    {
        // What the administrator-only version left behind: in Syncthing, owned by nobody.
        Directory.CreateDirectory(Path.Combine(_boRoot, "Old share"));
        _syncthing.Devices[Desktop] = new SyncthingDevice(Desktop, "Bo’s desktop", false, null, false);
        _syncthing.Folders["homebase-old"] = new SyncthingFolder("homebase-old", "Old share",
            Path.Combine(_boRoot, "Old share"), [Desktop], "idle", null, 0, 0, false);
        _syncthing.Folders["elsewhere"] = new SyncthingFolder("elsewhere", "Elsewhere",
            _temporary, [], "idle", null, 0, 0, false);

        await _sync.ReconcileAsync(CancellationToken.None);

        var adopted = Assert.Single(_ownership.Folders());
        Assert.Equal((_bo.Id, "Old share"), (adopted.UserId, adopted.Path));
        Assert.Equal(_bo.Id, _ownership.FindDevice(Desktop)!.UserId);
        Assert.True(_syncthing.Folders["homebase-old"].Versioned);
        Assert.True(File.Exists(Path.Combine(_boRoot, "Old share", SyncService.IgnoreFile)));
        // A folder outside every account's space is left alone and shown to nobody.
        Assert.False(_syncthing.Folders["elsewhere"].Versioned);
        Assert.Empty((await _sync.StatusAsync(_ada.Id, CancellationToken.None)).Folders);
    }

    [Fact]
    public async Task Moving_the_hosts_folder_moves_where_synced_folders_point()
    {
        await _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None);
        var folder = await _sync.ShareAsync(_ada.Id, _adaRoot, "Documents/Taxes", null, CancellationToken.None);

        var moved = _host.SelectRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Moved")).FullName);
        await _sync.ReconcileAsync(CancellationToken.None);

        Assert.Equal(Path.Combine(moved, UserPaths.UsersDirectory, _ada.Id, "Documents", "Taxes"),
            _syncthing.Folders[folder.Id].Path);
    }

    [Fact]
    public async Task Without_syncthing_the_panel_still_shows_what_you_set_up_and_changes_are_refused()
    {
        await _sync.PairAsync(_ada.Id, Laptop, "Ada’s laptop", CancellationToken.None);
        _syncthing.Down = "Syncthing isn’t installed.";

        var status = await _sync.StatusAsync(_ada.Id, CancellationToken.None);

        Assert.False(status.Available);
        Assert.Equal("Syncthing isn’t installed.", status.Detail);
        Assert.Equal("Ada’s laptop", Assert.Single(status.Devices).Name);
        Assert.Equal("sync_unavailable", (await Assert.ThrowsAsync<LibraryException>(
            () => _sync.PairAsync(_ada.Id, Desktop, null, CancellationToken.None))).Code);
    }

    private PairingCodes Codes(Func<DateTimeOffset>? now = null)
    {
        var database = new ControlDatabase(Path.Combine(_temporary, "Config"));
        return new PairingCodes(database, _sync, _ownership, _users, _syncthing) { Now = now ?? (() => DateTimeOffset.UtcNow) };
    }

    [Fact]
    public async Task A_pairing_code_pairs_the_computer_with_the_account_that_asked_for_it()
    {
        var codes = Codes();
        var issued = codes.Issue(_bo.Id);
        Assert.Matches("^[0-9A-Z]{5}-[0-9A-Z]{5}$", issued.Code);

        // Typed in lower case, without the dash, with letters people read as digits.
        var typed = issued.Code.Replace("-", "").ToLowerInvariant().Replace('0', 'o').Replace('1', 'l');
        var result = await codes.RedeemAsync(typed, Laptop, "Bo’s laptop", "10.0.0.5", null, CancellationToken.None);

        Assert.Equal(FakeSyncthing.Self, result.HostDeviceId);
        Assert.Equal("Bo", result.AccountName);
        Assert.Equal(_bo.Id, _ownership.FindDevice(Laptop)!.UserId);
        Assert.Equal("Bo’s laptop", _syncthing.Devices[Laptop].Name);
    }

    [Fact]
    public async Task A_code_works_once_and_a_new_one_replaces_the_last()
    {
        var codes = Codes();
        var first = codes.Issue(_bo.Id);
        var second = codes.Issue(_bo.Id);

        Assert.Equal("invalid_code", (await Assert.ThrowsAsync<LibraryException>(
            () => codes.RedeemAsync(first.Code, Laptop, null, null, null, CancellationToken.None))).Code);
        await codes.RedeemAsync(second.Code, Laptop, null, null, null, CancellationToken.None);
        Assert.Equal("invalid_code", (await Assert.ThrowsAsync<LibraryException>(
            () => codes.RedeemAsync(second.Code, Desktop, null, null, null, CancellationToken.None))).Code);
        Assert.Null(_ownership.FindDevice(Desktop));
    }

    [Fact]
    public async Task An_expired_code_or_a_disabled_accounts_code_does_nothing()
    {
        var now = DateTimeOffset.UtcNow;
        var codes = Codes(() => now);
        var stale = codes.Issue(_bo.Id);
        now += PairingCodes.Lifetime + TimeSpan.FromSeconds(1);
        Assert.Equal("invalid_code", (await Assert.ThrowsAsync<LibraryException>(
            () => codes.RedeemAsync(stale.Code, Laptop, null, null, null, CancellationToken.None))).Code);

        var fresh = codes.Issue(_bo.Id);
        _users.SetDisabled(_bo.Id, true);
        Assert.Equal("invalid_code", (await Assert.ThrowsAsync<LibraryException>(
            () => codes.RedeemAsync(fresh.Code, Laptop, null, null, null, CancellationToken.None))).Code);
        Assert.Empty(_syncthing.Devices);
    }

    [Fact]
    public async Task A_mistake_that_isnt_the_codes_fault_does_not_use_it_up()
    {
        var codes = Codes();
        await _sync.PairAsync(_ada.Id, Desktop, null, CancellationToken.None);
        var issued = codes.Issue(_bo.Id);

        Assert.Equal("invalid_device", (await Assert.ThrowsAsync<LibraryException>(
            () => codes.RedeemAsync(issued.Code, "not-a-device", null, null, null, CancellationToken.None))).Code);
        // Somebody else's computer can't be claimed with a code either, and the app is told how to move it.
        var refused = await Assert.ThrowsAsync<LibraryException>(
            () => codes.RedeemAsync(issued.Code, Desktop, null, null, null, CancellationToken.None));
        Assert.Equal("conflict", refused.Code);
        Assert.Contains("open Computers and click Remove", refused.Message);
        Assert.DoesNotContain("ada", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(_ada.Id, _ownership.FindDevice(Desktop)!.UserId);

        await codes.RedeemAsync(issued.Code, Laptop, null, null, null, CancellationToken.None);
        Assert.Equal(_bo.Id, _ownership.FindDevice(Laptop)!.UserId);
    }

    [Fact]
    public async Task The_app_is_brought_in_on_the_whole_folder_when_nothing_syncs_yet()
    {
        var codes = Codes();
        var issued = codes.Issue(_ada.Id);

        var result = await codes.RedeemAsync(issued.Code, Laptop, "Ada’s laptop", null, _ => _adaRoot, CancellationToken.None);

        var folder = Assert.Single(result.Folders);
        Assert.Equal(("", "Uncloud"), (folder.Path, folder.Label));
        Assert.Equal(_adaRoot, _syncthing.Folders[folder.Id].Path);
        Assert.Equal([Laptop], _syncthing.Folders[folder.Id].DeviceIds);
        Assert.NotNull(_syncthing.IgnoresWhenAdded[folder.Id]);
    }

    [Fact]
    public async Task A_second_computer_gets_every_folder_the_first_already_syncs()
    {
        await _sync.PairAsync(_ada.Id, Desktop, null, CancellationToken.None);
        var documents = await _sync.ShareAsync(_ada.Id, _adaRoot, "Documents", null, CancellationToken.None);
        var codes = Codes();

        var result = await codes.RedeemAsync(codes.Issue(_ada.Id).Code, Laptop, null, null, _ => _adaRoot, CancellationToken.None);

        Assert.Equal(documents.Id, Assert.Single(result.Folders).Id);
        Assert.Equal([Desktop, Laptop], _syncthing.Folders[documents.Id].DeviceIds);
        // Nothing else was started: what already syncs is what the new computer gets.
        Assert.Single(_syncthing.Folders);
    }

    [Fact]
    public async Task Pairing_without_asking_for_everything_changes_no_folder()
    {
        await _sync.PairAsync(_ada.Id, Desktop, null, CancellationToken.None);
        var documents = await _sync.ShareAsync(_ada.Id, _adaRoot, "Documents", null, CancellationToken.None);
        var codes = Codes();

        var result = await codes.RedeemAsync(codes.Issue(_ada.Id).Code, Laptop, null, null, null, CancellationToken.None);

        Assert.Empty(result.Folders);
        Assert.Equal([Desktop], _syncthing.Folders[documents.Id].DeviceIds);
    }

    [Fact]
    public async Task Guessing_codes_is_throttled_by_address()
    {
        var codes = Codes();
        var real = codes.Issue(_bo.Id);
        for (var attempt = 0; attempt < 10; attempt++)
            await Assert.ThrowsAsync<LibraryException>(
                () => codes.RedeemAsync("AAAAA-AAAAA", Laptop, null, "10.0.0.9", null, CancellationToken.None));

        Assert.Equal("too_many_attempts", (await Assert.ThrowsAsync<LibraryException>(
            () => codes.RedeemAsync(real.Code, Laptop, null, "10.0.0.9", null, CancellationToken.None))).Code);
        // Another address isn't held up by that one's guessing.
        await codes.RedeemAsync(real.Code, Laptop, null, "10.0.0.10", null, CancellationToken.None);
    }

    private PairingRequests Requests(Func<DateTimeOffset>? now = null) =>
        new(_sync, _ownership, _users, _syncthing) { Now = now ?? (() => DateTimeOffset.UtcNow) };

    /// <summary>A computer's device ID for each number, so a test can have as many as it likes.</summary>
    private static string Computer(int number) =>
        $"{(char)('A' + number / 26)}{(char)('A' + number % 26)}{new string('Q', 54)}";

    [Fact]
    public async Task A_computer_that_asks_is_added_to_whoever_approves_it_and_collects_that_once()
    {
        var requests = Requests();
        var ticket = requests.Open(Laptop.Replace("-", "").ToLowerInvariant(), " Ada’s laptop ", true, "10.0.0.5");
        Assert.Equal(("Ada’s laptop", PairingRequests.Waiting), (requests.Describe(ticket.Id, _ada.Id).Name, requests.Describe(ticket.Id, _ada.Id).State));

        // Nobody has said yes yet, so nothing has changed.
        Assert.False(requests.Answer(ticket.Id, ticket.Secret).Approved);
        Assert.Null(_ownership.FindDevice(Laptop));

        await requests.ApproveAsync(ticket.Id, _ada.Id, _ => _adaRoot, CancellationToken.None);
        Assert.Equal(_ada.Id, _ownership.FindDevice(Laptop)!.UserId);
        Assert.Equal("Ada’s laptop", _syncthing.Devices[Laptop].Name);

        // The id in the QR code is on the screen for anybody to read; collecting needs the secret.
        Assert.Equal("not_found", Assert.Throws<LibraryException>(() => requests.Answer(ticket.Id, "guess")).Code);
        var answer = requests.Answer(ticket.Id, ticket.Secret);
        Assert.True(answer.Approved);
        Assert.Equal((FakeSyncthing.Self, "Ada"), (answer.Result!.HostDeviceId, answer.Result.AccountName));
        var folder = Assert.Single(answer.Result.Folders);
        Assert.Equal(_adaRoot, _syncthing.Folders[folder.Id].Path);
        Assert.Equal([Laptop], _syncthing.Folders[folder.Id].DeviceIds);

        // Handed over once, and then gone for the computer.
        Assert.Equal("not_found", Assert.Throws<LibraryException>(() => requests.Answer(ticket.Id, ticket.Secret)).Code);
        // Whoever approved sees it was added if they open the link again; nobody else learns anything.
        Assert.Equal(PairingRequests.Added, requests.Describe(ticket.Id, _ada.Id).State);
        Assert.Equal("not_found", Assert.Throws<LibraryException>(() => requests.Describe(ticket.Id, _bo.Id)).Code);
        // Approving again, from that second look, is the same yes.
        await requests.ApproveAsync(ticket.Id, _ada.Id, _ => _adaRoot, CancellationToken.None);
    }

    [Fact]
    public async Task Saying_no_tells_the_computer_once_and_the_code_cant_be_approved_after()
    {
        var requests = Requests();
        var ticket = requests.Open(Laptop, "Laptop", true, "10.0.0.5");

        await requests.DeclineAsync(ticket.Id, _ada.Id, CancellationToken.None);
        // Twice is harmless: a second tap.
        await requests.DeclineAsync(ticket.Id, _ada.Id, CancellationToken.None);
        Assert.Equal(PairingRequests.Declined, requests.Describe(ticket.Id, _ada.Id).State);
        Assert.Equal("not_found", Assert.Throws<LibraryException>(() => requests.Describe(ticket.Id, _bo.Id)).Code);

        // Nobody can turn it into a yes afterwards, the person who said no included.
        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(
            () => requests.ApproveAsync(ticket.Id, _bo.Id, _ => _boRoot, CancellationToken.None))).Code);
        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(
            () => requests.ApproveAsync(ticket.Id, _ada.Id, _ => _adaRoot, CancellationToken.None))).Code);
        Assert.Null(_ownership.FindDevice(Laptop));

        // The computer hears it once, and then the request is gone for it.
        Assert.Equal("not_found", Assert.Throws<LibraryException>(() => requests.Answer(ticket.Id, "guess")).Code);
        var answer = requests.Answer(ticket.Id, ticket.Secret);
        Assert.True(answer.Declined);
        Assert.False(answer.Approved);
        Assert.Equal("not_found", Assert.Throws<LibraryException>(() => requests.Answer(ticket.Id, ticket.Secret)).Code);
    }

    [Fact]
    public async Task A_computer_already_added_cant_be_said_no_to()
    {
        var requests = Requests();
        var ticket = requests.Open(Laptop, "Laptop", false, null);
        await requests.ApproveAsync(ticket.Id, _ada.Id, _ => _adaRoot, CancellationToken.None);

        var refused = await Assert.ThrowsAsync<LibraryException>(
            () => requests.DeclineAsync(ticket.Id, _ada.Id, CancellationToken.None));
        Assert.Equal("conflict", refused.Code);
        Assert.Contains("click Remove", refused.Message);
        // Somebody else is told nothing about it.
        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(
            () => requests.DeclineAsync(ticket.Id, _bo.Id, CancellationToken.None))).Code);
        Assert.True(requests.Answer(ticket.Id, ticket.Secret).Approved);
    }

    [Fact]
    public async Task A_no_from_another_tab_waits_for_a_yes_already_pairing_the_computer()
    {
        var requests = Requests();
        var ticket = requests.Open(Laptop, "Laptop", true, null);
        var slow = new TaskCompletionSource();
        _syncthing.HoldDeviceAdds = slow.Task;

        // Yes in one tab, held while Syncthing adds the computer; no in another, meanwhile.
        var yes = requests.ApproveAsync(ticket.Id, _ada.Id, _ => _adaRoot, CancellationToken.None);
        var no = requests.DeclineAsync(ticket.Id, _ada.Id, CancellationToken.None);
        await Task.Delay(50);
        Assert.False(no.IsCompleted);

        slow.SetResult();
        await yes;
        // The yes came first and the computer is syncing, so the no is refused and nothing disagrees.
        Assert.Equal("conflict", (await Assert.ThrowsAsync<LibraryException>(() => no)).Code);
        Assert.Equal(_ada.Id, _ownership.FindDevice(Laptop)!.UserId);
        Assert.Equal(PairingRequests.Added, requests.Describe(ticket.Id, _ada.Id).State);
        Assert.True(requests.Answer(ticket.Id, ticket.Secret).Approved);
    }

    [Fact]
    public async Task Requests_already_answered_dont_count_against_new_ones()
    {
        var requests = Requests();
        for (var computer = 0; computer < PairingRequests.MostFromOneAddress; computer++)
        {
            var ticket = requests.Open(Computer(computer), null, false, "10.0.0.9");
            await requests.ApproveAsync(ticket.Id, _ada.Id, _ => _adaRoot, CancellationToken.None);
            requests.Answer(ticket.Id, ticket.Secret);
        }
        // A household setting up its computers one after another from the same address.
        requests.Open(Computer(50), null, false, "10.0.0.9");
    }

    [Fact]
    public async Task An_approved_request_stays_approved_and_nobody_else_can_take_it()
    {
        var requests = Requests();
        var ticket = requests.Open(Laptop, "Laptop", false, null);

        await requests.ApproveAsync(ticket.Id, _bo.Id, _ => _boRoot, CancellationToken.None);
        // A second tap on a slow phone is the same yes.
        await requests.ApproveAsync(ticket.Id, _bo.Id, _ => _boRoot, CancellationToken.None);
        Assert.Equal("conflict", (await Assert.ThrowsAsync<LibraryException>(
            () => requests.ApproveAsync(ticket.Id, _ada.Id, _ => _adaRoot, CancellationToken.None))).Code);

        Assert.Equal(_bo.Id, _ownership.FindDevice(Laptop)!.UserId);
        Assert.Equal("Bo", requests.Answer(ticket.Id, ticket.Secret).Result!.AccountName);
    }

    [Fact]
    public async Task Somebody_elses_computer_cant_be_claimed_by_approving_its_request()
    {
        await _sync.PairAsync(_ada.Id, Desktop, null, CancellationToken.None);
        var requests = Requests();
        var ticket = requests.Open(Desktop, "Desktop", true, null);

        var refused = await Assert.ThrowsAsync<LibraryException>(
            () => requests.ApproveAsync(ticket.Id, _bo.Id, _ => _boRoot, CancellationToken.None));
        Assert.Equal("conflict", refused.Code);
        Assert.Contains("open Computers and click Remove", refused.Message);
        Assert.DoesNotContain("ada", refused.Message, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(_ada.Id, _ownership.FindDevice(Desktop)!.UserId);
        Assert.False(requests.Answer(ticket.Id, ticket.Secret).Approved);
        Assert.Empty(_syncthing.Folders);
    }

    [Fact]
    public async Task A_request_runs_out_and_asking_again_replaces_it()
    {
        var now = DateTimeOffset.UtcNow;
        var requests = Requests(() => now);
        var first = requests.Open(Laptop, null, false, null);
        var second = requests.Open(Laptop, null, false, null);

        // Only the code on the computer's screen now can be approved.
        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(
            () => requests.ApproveAsync(first.Id, _bo.Id, _ => _boRoot, CancellationToken.None))).Code);
        Assert.Equal("A computer", requests.Describe(second.Id, _bo.Id).Name);

        now += PairingRequests.Lifetime + TimeSpan.FromSeconds(1);
        Assert.Equal("not_found", Assert.Throws<LibraryException>(() => requests.Describe(second.Id, _bo.Id)).Code);
        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(
            () => requests.ApproveAsync(second.Id, _bo.Id, _ => _boRoot, CancellationToken.None))).Code);
        Assert.Equal("not_found", Assert.Throws<LibraryException>(() => requests.Answer(second.Id, second.Secret)).Code);
        Assert.Null(_ownership.FindDevice(Laptop));
    }

    [Fact]
    public void Asking_without_a_session_is_bounded()
    {
        var requests = Requests();
        Assert.Equal("invalid_device", Assert.Throws<LibraryException>(
            () => requests.Open("not-a-device", null, false, "10.0.0.9")).Code);

        for (var computer = 0; computer < PairingRequests.MostFromOneAddress; computer++)
            requests.Open(Computer(computer), null, false, "10.0.0.9");
        Assert.Equal("too_many_attempts", Assert.Throws<LibraryException>(
            () => requests.Open(Computer(99), null, false, "10.0.0.9")).Code);

        // Other addresses aren't held up by that one, until the host has all it will keep waiting.
        for (var computer = PairingRequests.MostFromOneAddress; computer < PairingRequests.MostWaiting; computer++)
            requests.Open(Computer(computer), null, false, $"10.0.1.{computer / PairingRequests.MostFromOneAddress}");
        Assert.Equal("busy", Assert.Throws<LibraryException>(
            () => requests.Open(Computer(100), null, false, "10.0.2.1")).Code);
    }

    private ComputerReleases Releases(Func<DateTimeOffset>? now = null) =>
        new(_sync, _ownership, _syncthing) { Now = now ?? (() => DateTimeOffset.UtcNow) };

    /// <summary>What the Uncloud app on a computer does as it disconnects: asks, signs, sends.</summary>
    private static async Task ReleaseAsync(ComputerReleases releases, SyncthingIdentity computer, string? address = null)
    {
        var challenge = releases.Challenge(computer.DeviceId, address);
        await releases.ReleaseAsync(computer.Certificate, challenge.Nonce,
            ComputerReleases.Sign(computer.Key, ComputerReleases.Message(FakeSyncthing.Self, computer.DeviceId, challenge.Nonce)),
            address, CancellationToken.None);
    }

    [Fact]
    public void Device_ids_are_worked_out_from_the_certificate_as_Syncthing_does()
    {
        Assert.Equal(SyncthingIdentity.FromSyncthingDeviceId, ComputerReleases.DeviceIdOf(SyncthingIdentity.FromSyncthingCertificate));
        // Each is a well-formed device ID, check characters and all.
        foreach (var computer in new[] { SyncthingIdentity.Ed25519(), SyncthingIdentity.Ecdsa(), SyncthingIdentity.Rsa() })
            Assert.Equal(computer.DeviceId, SyncService.NormalizeDeviceId(computer.DeviceId));

        foreach (var notOne in new[] { null, "", "not a certificate", SyncthingIdentity.Ed25519().Key,
                     "-----BEGIN CERTIFICATE-----\nbm90IGEgY2VydGlmaWNhdGU=\n-----END CERTIFICATE-----" })
            Assert.Null(ComputerReleases.DeviceIdOf(notOne));
    }

    [Fact]
    public async Task A_computer_that_signs_with_its_own_key_is_let_go_and_can_be_added_to_another_account()
    {
        // Ed25519 as Syncthing 2 makes it, and the kinds earlier ones made.
        foreach (var computer in new[] { SyncthingIdentity.Ed25519(), SyncthingIdentity.Ecdsa(), SyncthingIdentity.Rsa() })
        {
            await _sync.PairAsync(_ada.Id, computer.DeviceId, "Ada’s laptop", CancellationToken.None);
            var folder = Assert.Single(await _sync.IncludeAsync(_ada.Id, _adaRoot, computer.DeviceId, CancellationToken.None));

            await ReleaseAsync(Releases(), computer, "10.0.0.5");

            // As if Ada had clicked Remove: nothing of hers is shared with it any more.
            Assert.Null(_ownership.FindDevice(computer.DeviceId));
            Assert.False(_syncthing.Devices.ContainsKey(computer.DeviceId));
            Assert.DoesNotContain(computer.DeviceId, _syncthing.Folders[folder.Id].DeviceIds);

            await _sync.PairAsync(_bo.Id, computer.DeviceId, "Bo’s laptop now", CancellationToken.None);
            Assert.Equal(_bo.Id, _ownership.FindDevice(computer.DeviceId)!.UserId);
            await _sync.UnpairAsync(_bo.Id, computer.DeviceId, CancellationToken.None);
        }
    }

    [Fact]
    public async Task Letting_go_is_refused_alike_for_the_wrong_key_a_used_challenge_and_a_computer_this_host_doesnt_have()
    {
        var laptop = SyncthingIdentity.Ed25519();
        var stranger = SyncthingIdentity.Ed25519();
        await _sync.PairAsync(_ada.Id, laptop.DeviceId, "Ada’s laptop", CancellationToken.None);
        var now = DateTimeOffset.UtcNow;
        var releases = Releases(() => now);
        string Signed(SyncthingIdentity by, string nonce, string host = FakeSyncthing.Self, string? deviceId = null) =>
            ComputerReleases.Sign(by.Key, ComputerReleases.Message(host, deviceId ?? laptop.DeviceId, nonce));
        var refusals = new List<LibraryException>();
        async Task Refused(string? certificate, string nonce, string? signature) =>
            refusals.Add(await Assert.ThrowsAsync<LibraryException>(
                () => releases.ReleaseAsync(certificate, nonce, signature, null, CancellationToken.None)));

        // Laptop's certificate, which anybody it ever connected to has seen, signed with another key.
        var challenge = releases.Challenge(laptop.DeviceId, null);
        await Refused(laptop.Certificate, challenge.Nonce, Signed(stranger, challenge.Nonce));
        // A challenge is good for one try, so the right signature doesn't help after a wrong one.
        await Refused(laptop.Certificate, challenge.Nonce, Signed(laptop, challenge.Nonce));

        // Another computer's certificate and key, for a challenge Laptop was given.
        challenge = releases.Challenge(laptop.DeviceId, null);
        await Refused(stranger.Certificate, challenge.Nonce, Signed(stranger, challenge.Nonce, deviceId: stranger.DeviceId));

        // Signed for another host, or something that isn't a signature at all.
        challenge = releases.Challenge(laptop.DeviceId, null);
        await Refused(laptop.Certificate, challenge.Nonce, Signed(laptop, challenge.Nonce, host: SyncthingIdentity.Ed25519().DeviceId));
        challenge = releases.Challenge(laptop.DeviceId, null);
        await Refused(laptop.Certificate, challenge.Nonce, "not a signature");
        await Refused(laptop.Certificate, "made-up", Signed(laptop, "made-up"));

        // A challenge that ran out.
        challenge = releases.Challenge(laptop.DeviceId, null);
        now += ComputerReleases.Lifetime + TimeSpan.FromSeconds(1);
        await Refused(laptop.Certificate, challenge.Nonce, Signed(laptop, challenge.Nonce));
        Assert.Equal(_ada.Id, _ownership.FindDevice(laptop.DeviceId)!.UserId);

        // A computer this host doesn't have, signing properly.
        challenge = releases.Challenge(stranger.DeviceId, null);
        await Refused(stranger.Certificate, challenge.Nonce, Signed(stranger, challenge.Nonce, deviceId: stranger.DeviceId));

        // Done right, it's let go; sent again once Ada has added it back, the same release is refused.
        challenge = releases.Challenge(laptop.DeviceId, null);
        var signature = Signed(laptop, challenge.Nonce);
        await releases.ReleaseAsync(laptop.Certificate, challenge.Nonce, signature, null, CancellationToken.None);
        await _sync.PairAsync(_ada.Id, laptop.DeviceId, "Ada’s laptop", CancellationToken.None);
        await Refused(laptop.Certificate, challenge.Nonce, signature);
        Assert.Equal(_ada.Id, _ownership.FindDevice(laptop.DeviceId)!.UserId);

        // Every refusal says the same, so none tells which computers this host has.
        Assert.Equal(9, refusals.Count);
        Assert.All(refusals, refusal => Assert.Equal("not_found", refusal.Code));
        Assert.Single(refusals.Select(refusal => refusal.Message).Distinct());
    }

    [Fact]
    public async Task A_computer_that_signs_for_it_is_told_where_its_own_folders_are_and_nothing_else()
    {
        var laptop = SyncthingIdentity.Ed25519();
        var stranger = SyncthingIdentity.Ed25519();
        await _sync.PairAsync(_ada.Id, laptop.DeviceId, "Ada’s laptop", CancellationToken.None);
        await _sync.PairAsync(_ada.Id, Desktop, "Ada’s desktop", CancellationToken.None);
        Directory.CreateDirectory(Path.Combine(_adaRoot, "Work", "Documents"));
        Directory.CreateDirectory(Path.Combine(_adaRoot, "Pictures"));
        await _sync.ShareAsync(_ada.Id, _adaRoot, "Work/Documents", null, CancellationToken.None);
        await _sync.ShareAsync(_ada.Id, _adaRoot, "Documents/Taxes", [laptop.DeviceId], CancellationToken.None);
        // Ada's, but not shared with the laptop, so not the laptop's to know about.
        await _sync.ShareAsync(_ada.Id, _adaRoot, "Pictures", [Desktop], CancellationToken.None);
        var releases = Releases();
        string Signed(SyncthingIdentity by, string nonce, Func<string, string, string, byte[]> message) =>
            ComputerReleases.Sign(by.Key, message(FakeSyncthing.Self, by.DeviceId, nonce));

        var challenge = releases.Challenge(laptop.DeviceId, null);
        var folders = await releases.FoldersAsync(laptop.Certificate, challenge.Nonce,
            Signed(laptop, challenge.Nonce, ComputerReleases.FoldersMessage), null, CancellationToken.None);

        // Where each is, which Syncthing on the laptop is never told: only that both are called Documents and Taxes.
        Assert.Equal([("Documents/Taxes", "Taxes"), ("Work/Documents", "Documents")],
            folders.Select(folder => (folder.Path, folder.Label)).Order());
        Assert.All(folders, folder => Assert.Equal(SyncService.FolderId(_ada.Id, folder.Path), folder.Id));

        // A signature made for letting go isn't one for this, nor the other way round.
        challenge = releases.Challenge(laptop.DeviceId, null);
        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(() => releases.FoldersAsync(laptop.Certificate,
            challenge.Nonce, Signed(laptop, challenge.Nonce, ComputerReleases.Message), null, CancellationToken.None))).Code);
        challenge = releases.Challenge(laptop.DeviceId, null);
        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(() => releases.ReleaseAsync(laptop.Certificate,
            challenge.Nonce, Signed(laptop, challenge.Nonce, ComputerReleases.FoldersMessage), null, CancellationToken.None))).Code);
        Assert.Equal(_ada.Id, _ownership.FindDevice(laptop.DeviceId)!.UserId);

        // Nor does a computer this host doesn't have learn anything, signing properly.
        challenge = releases.Challenge(stranger.DeviceId, null);
        Assert.Equal("not_found", (await Assert.ThrowsAsync<LibraryException>(() => releases.FoldersAsync(stranger.Certificate,
            challenge.Nonce, Signed(stranger, challenge.Nonce, ComputerReleases.FoldersMessage), null, CancellationToken.None))).Code);
    }

    [Fact]
    public async Task Status_says_how_far_each_computer_has_got_not_only_that_this_Uncloud_has_everything()
    {
        await _sync.PairAsync(_ada.Id, Laptop, "Ada’s laptop", CancellationToken.None);
        await _sync.PairAsync(_ada.Id, Desktop, "Ada’s desktop", CancellationToken.None);
        var shared = await _sync.ShareAsync(_ada.Id, _adaRoot, "Documents", null, CancellationToken.None);
        _syncthing.Progress[(shared.Id, Laptop)] = new SyncthingProgress(SyncthingProgress.Valid, 10.2, 23_800_958_563, 2139);
        // Deletions are a separate count from files. They still have to be carried across.
        _syncthing.Progress[(shared.Id, Desktop)] = new SyncthingProgress(SyncthingProgress.NotSharing, 0, 26_504_024_098, 2332, 4);

        var folder = Assert.Single((await _sync.StatusAsync(_ada.Id, CancellationToken.None)).Folders);

        Assert.Equal("idle", folder.State);
        var computers = folder.Computers!.ToDictionary(computer => computer.DeviceId);
        Assert.Equal(new SyncProgress(Laptop, SyncthingProgress.Valid, 10.2, 23_800_958_563, 2139), computers[Laptop]);
        Assert.Equal(SyncthingProgress.NotSharing, computers[Desktop].State);
        Assert.Equal(4, computers[Desktop].NeedDeletes);
        Assert.Equal(2, computers.Count);
    }

    [Fact]
    public async Task Asking_to_be_let_go_is_bounded_and_says_nothing_about_which_computers_there_are()
    {
        var releases = Releases();
        await _sync.PairAsync(_ada.Id, Laptop, null, CancellationToken.None);
        Assert.Equal("invalid_device", Assert.Throws<LibraryException>(() => releases.Challenge("not-a-device", null)).Code);
        // Handed out alike for a computer this host has and one it doesn't.
        releases.Challenge(Laptop, "10.0.0.9");
        releases.Challenge(Desktop, "10.0.0.9");

        for (var computer = 2; computer < ComputerReleases.MostFromOneAddress; computer++)
            releases.Challenge(Computer(computer), "10.0.0.9");
        Assert.Equal("too_many_attempts", Assert.Throws<LibraryException>(() => releases.Challenge(Computer(99), "10.0.0.9")).Code);
        for (var computer = ComputerReleases.MostFromOneAddress; computer < ComputerReleases.MostWaiting; computer++)
            releases.Challenge(Computer(computer), $"10.0.1.{computer / ComputerReleases.MostFromOneAddress}");
        Assert.Equal("busy", Assert.Throws<LibraryException>(() => releases.Challenge(Computer(100), "10.0.2.1")).Code);

        // Refusals from one address hold it up, and nobody else.
        releases = Releases();
        var laptop = SyncthingIdentity.Ed25519();
        await _sync.PairAsync(_ada.Id, laptop.DeviceId, null, CancellationToken.None);
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var challenge = releases.Challenge(laptop.DeviceId, "10.0.0.9");
            await Assert.ThrowsAsync<LibraryException>(
                () => releases.ReleaseAsync(laptop.Certificate, challenge.Nonce, "wrong", "10.0.0.9", CancellationToken.None));
        }
        Assert.Equal("too_many_attempts", Assert.Throws<LibraryException>(() => releases.Challenge(laptop.DeviceId, "10.0.0.9")).Code);
        await ReleaseAsync(releases, laptop, "10.0.0.10");
        Assert.Null(_ownership.FindDevice(laptop.DeviceId));
    }

    public void Dispose()
    {
        try { Directory.Delete(_temporary, true); } catch (IOException) { }
    }
}
