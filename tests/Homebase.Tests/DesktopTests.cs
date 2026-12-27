using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Sync;
using Uncloud.Desktop;

namespace Homebase.Tests;

/// <summary>
/// The Uncloud app on somebody's computer: a code and an address in, a ~/Uncloud kept in step
/// with the host out, and nothing for the person to install, copy or accept along the way.
/// </summary>
public sealed class DesktopTests : IDisposable
{
    private const string Laptop = "ZZZZZZZ-YYYYYYY-XXXXXXX-WWWWWWW-VVVVVVV-UUUUUUU-TTTTTTT-SSSSSSS";

    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeSyncthing _host = new();
    private readonly FakeSyncthing _computer = new();
    private readonly DesktopPaths _paths;

    public DesktopTests()
    {
        Directory.CreateDirectory(_temporary);
        _paths = new DesktopPaths(Path.Combine(_temporary, "AppData"), Path.Combine(_temporary, "Home", "Uncloud"));
    }

    [Fact]
    public void A_pairing_link_carries_the_address_and_the_code()
    {
        var link = PairingLink.Parse("uncloud://pair?address=https%3A%2F%2Fhome.example.ts.net&code=AB12C-DE34F");
        Assert.Equal(new Uri("https://home.example.ts.net"), link.Address);
        Assert.Equal("AB12C-DE34F", link.Code);
        Assert.Equal(link, PairingLink.Parse(link.ToLink()));

        // Typed by hand, an address without a scheme is taken as https, and a path is dropped.
        Assert.Equal(new Uri("https://uncloud.local:5210"), PairingLink.From(" uncloud.local:5210/files ", "x").Address);
        Assert.Equal(new Uri("http://192.168.1.10:5210"), PairingLink.From("http://192.168.1.10:5210", "x").Address);

        foreach (var bad in new[] { "", "https://example.com/pair?code=x", "uncloud://other?address=a&code=b", "uncloud://pair?address=ftp%3A%2F%2Fa&code=b", "uncloud://pair?address=a" })
            Assert.Throws<FormatException>(() => PairingLink.Parse(bad));
    }

    [Fact]
    public async Task A_code_from_the_web_pairs_the_app_and_it_syncs_the_whole_folder_into_home()
    {
        using var app = new TestHost(Path.Combine(_temporary, "Config"), syncthing: _host);
        using var owner = await app.SignUpAsync("ada");
        await TestHost.SetHostRootAsync(owner, PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName));
        var code = (await (await owner.PostAsync("/api/sync/pairing-codes", null)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("code").GetString()!;

        // The app talks to the same address the person opened Uncloud at, with no session.
        using var anonymous = app.CreateClient();
        var result = await new PairingClient(anonymous)
            .PairAsync(PairingLink.From(anonymous.BaseAddress!.ToString(), code), Laptop, "Ada’s MacBook", CancellationToken.None);

        Assert.Equal(FakeSyncthing.Self, result.HostDeviceId);
        Assert.Equal("ada", result.AccountName);
        var shared = Assert.Single(result.Folders);
        Assert.Equal([Laptop], _host.Folders[shared.Id].DeviceIds);
        Assert.Equal("Ada’s MacBook", _host.Devices[Laptop].Name);

        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(result, CancellationToken.None);

        Assert.Equal([FakeSyncthing.Self], _computer.Devices.Keys);
        // Syncthing doesn't set up the host's folders by itself: it can't put them where the host has them.
        Assert.DoesNotContain(FakeSyncthing.Self, _computer.AutoAccepting);
        var kept = _computer.Folders[shared.Id];
        Assert.Equal(_paths.Files, kept.Path);
        Assert.Equal([FakeSyncthing.Self], kept.DeviceIds);
        Assert.True(Directory.Exists(_paths.Files));

        // Doing it again — the app restarting mid-setup, say — changes nothing.
        await computer.ApplyAsync(result, CancellationToken.None);
        Assert.Single(_computer.Folders);
        Assert.Single(_computer.Devices);
    }

    [Fact]
    public async Task A_computer_asks_its_owner_approves_on_their_phone_and_it_syncs_the_whole_folder()
    {
        using var app = new TestHost(Path.Combine(_temporary, "Config"), syncthing: _host);
        using var owner = await app.SignUpAsync("ada");
        await TestHost.SetHostRootAsync(owner, PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName));
        using var anonymous = app.CreateClient();
        var client = new PairingClient(anonymous);
        var address = PairingLink.ParseAddress(anonymous.BaseAddress!.ToString());

        var request = await client.RequestAsync(address, Laptop, "Ada’s MacBook", CancellationToken.None);
        // The QR code leads to Uncloud's own page, at the address the app reached it at.
        Assert.Equal(new Uri(address, $"/?pair={request.Id}"), request.ApproveUrl);
        Assert.Null(await client.AnswerAsync(request, CancellationToken.None));

        // What the phone does once it has scanned the code and the person taps Add.
        (await owner.PostAsync($"/api/sync/pairing-requests/{request.Id}/approve", null)).EnsureSuccessStatusCode();

        var result = await client.AnswerAsync(request, CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal((FakeSyncthing.Self, "ada"), (result.HostDeviceId, result.AccountName));
        var shared = Assert.Single(result.Folders);
        Assert.Equal([Laptop], _host.Folders[shared.Id].DeviceIds);
        Assert.Equal("Ada’s MacBook", _host.Devices[Laptop].Name);
        // Collected once. Asking again means asking for a new one.
        await Assert.ThrowsAsync<PairingExpiredException>(() => client.AnswerAsync(request, CancellationToken.None));
    }

    [Fact]
    public async Task A_computer_its_owner_says_no_to_stops_asking_and_the_owner_sees_what_they_answered()
    {
        using var app = new TestHost(Path.Combine(_temporary, "Config"), syncthing: _host);
        using var owner = await app.SignUpAsync("ada");
        await TestHost.SetHostRootAsync(owner, PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName));
        using var anonymous = app.CreateClient();
        var client = new PairingClient(anonymous);
        var address = PairingLink.ParseAddress(anonymous.BaseAddress!.ToString());
        var request = await client.RequestAsync(address, Laptop, "Ada’s MacBook", CancellationToken.None);

        (await owner.PostAsync($"/api/sync/pairing-requests/{request.Id}/decline", null)).EnsureSuccessStatusCode();

        await Assert.ThrowsAsync<PairingDeclinedException>(() => client.AnswerAsync(request, CancellationToken.None));
        // Told once; asking again means asking anew.
        await Assert.ThrowsAsync<PairingExpiredException>(() => client.AnswerAsync(request, CancellationToken.None));
        // Opening the link again says what was answered, rather than that it's gone.
        var ask = await owner.GetFromJsonAsync<JsonElement>($"/api/sync/pairing-requests/{request.Id}");
        Assert.Equal("declined", ask.GetProperty("state").GetString());
        Assert.Empty(_host.Devices);
    }

    [Fact]
    public async Task An_Uncloud_from_before_computers_asked_is_told_apart_from_a_request_that_ran_out()
    {
        using var older = new HttpClient(new SameAnswer(HttpStatusCode.NotFound, "This endpoint doesn’t exist."));
        var client = new PairingClient(older);
        var address = new Uri("https://home.example.ts.net");

        // Not a request to replace with another, which would ask again forever.
        var refused = await Assert.ThrowsAsync<PairingException>(() => client.RequestAsync(address, Laptop, "Laptop", CancellationToken.None));
        Assert.IsNotType<PairingExpiredException>(refused);
        Assert.Contains("pairing code", refused.Message);
        await Assert.ThrowsAsync<PairingExpiredException>(() =>
            client.AnswerAsync(new PairingRequest(address, "gone", "secret", DateTimeOffset.UtcNow), CancellationToken.None));
    }

    [Fact]
    public async Task A_handshake_that_drops_is_tried_again_and_one_that_keeps_dropping_says_why()
    {
        var address = new Uri("https://home.example.ts.net");
        static Exception Dropped() => new HttpRequestException(HttpRequestError.SecureConnectionError,
            "The SSL connection could not be established, see inner exception.",
            new IOException("Received an unexpected EOF or 0 bytes from the transport stream."));

        // Once, as a first connection through Tailscale now and then is.
        var once = new Drops(Dropped, times: 1);
        using (var http = new HttpClient(once))
        {
            var request = await new PairingClient(http) { Pause = TimeSpan.Zero }
                .RequestAsync(address, Laptop, "Laptop", CancellationToken.None);
            Assert.Equal("ticket", request.Id);
            Assert.Equal(2, once.Sent);
        }

        // Every time: given up on, in words that say what happened rather than pointing at an
        // inner exception nobody looking at the window can see.
        var always = new Drops(Dropped, times: int.MaxValue);
        using (var http = new HttpClient(always))
        {
            var refused = await Assert.ThrowsAsync<PairingException>(() => new PairingClient(http) { Pause = TimeSpan.Zero }
                .RequestAsync(address, Laptop, "Laptop", CancellationToken.None));
            Assert.Contains("The SSL connection could not be established: Received an unexpected EOF", refused.Message);
            Assert.DoesNotContain("inner exception", refused.Message);
            Assert.Equal(3, always.Sent);
        }
    }

    [Fact]
    public async Task A_request_that_may_have_reached_Uncloud_is_not_sent_again()
    {
        // The connection went after the code did, so the code may already be spent.
        var ended = new Drops(() => new HttpRequestException(HttpRequestError.ResponseEnded, "The response ended prematurely."), times: int.MaxValue);
        using var http = new HttpClient(ended);

        await Assert.ThrowsAsync<PairingException>(() => new PairingClient(http) { Pause = TimeSpan.Zero }
            .PairAsync(PairingLink.From("https://home.example.ts.net", "AB12C-DE34F"), Laptop, "Laptop", CancellationToken.None));
        Assert.Equal(1, ended.Sent);
    }

    [Fact]
    public void The_announcement_carries_the_address_and_nothing_malformed_reads_as_one()
    {
        Assert.Equal("https://home.example.ts.net", Bonjour.UrlFrom(Bonjour.Txt("https://home.example.ts.net")));
        Assert.Null(Bonjour.UrlFrom(Bonjour.Txt(null)));
        Assert.Null(Bonjour.UrlFrom([]));
        // A length that runs past the end of the record.
        Assert.Null(Bonjour.UrlFrom([12, (byte)'u', (byte)'r', (byte)'l', (byte)'=']));
        Assert.Equal("https://a", Bonjour.UrlFrom([3, (byte)'v', (byte)'=', (byte)'2', 13, .. "url=https://a"u8]));
    }

    [Fact]
    public async Task A_host_announced_on_this_network_is_found_with_where_to_reach_it()
    {
        // Bonjour is macOS's; anywhere else nothing is announced and nothing found.
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Null(Bonjour.Announce(5299, "https://found.example.ts.net"));
            Assert.Empty(await Bonjour.FindAsync(TimeSpan.FromMilliseconds(100), CancellationToken.None));
            return;
        }
        var url = $"https://{Guid.NewGuid():N}.example.ts.net";
        using var announcement = Bonjour.Announce(5299, url);
        Assert.NotNull(announcement);
        Assert.Contains(await Bonjour.FindAsync(TimeSpan.FromSeconds(2), CancellationToken.None), host => host.Url == url);

        // A tunnel that comes up later is announced where the host already is.
        var moved = $"https://{Guid.NewGuid():N}.example.ts.net";
        announcement.Update(moved);
        Assert.Contains(await Bonjour.FindAsync(TimeSpan.FromSeconds(2), CancellationToken.None), host => host.Url == moved);
    }

    [Fact]
    public async Task A_refusal_from_Uncloud_reaches_the_person_in_its_own_words()
    {
        using var app = new TestHost(Path.Combine(_temporary, "Config"), syncthing: _host);
        using var owner = await app.SignUpAsync("ada");
        using var anonymous = app.CreateClient();

        var refused = await Assert.ThrowsAsync<PairingException>(() => new PairingClient(anonymous)
            .PairAsync(PairingLink.From(anonymous.BaseAddress!.ToString(), "AAAAA-AAAAA"), Laptop, "Laptop", CancellationToken.None));

        Assert.Contains("pairing code isn’t valid", refused.Message);
        Assert.Empty(_host.Devices);
    }

    [Fact]
    public async Task A_synced_folder_lands_where_it_is_on_the_host_so_two_of_the_same_name_stay_apart()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada",
        [
            new PairedFolder("uncloud-documents-1", "Documents", "Work/Documents"),
            new PairedFolder("uncloud-documents-2", "Documents", "Personal/Documents"),
            new PairedFolder("uncloud-taxes-3", "Taxes", "Taxes")
        ]), CancellationToken.None);

        Assert.Equal(Path.Combine(_paths.Files, "Work", "Documents"), _computer.Folders["uncloud-documents-1"].Path);
        Assert.Equal(Path.Combine(_paths.Files, "Personal", "Documents"), _computer.Folders["uncloud-documents-2"].Path);
        Assert.Equal(Path.Combine(_paths.Files, "Taxes"), _computer.Folders["uncloud-taxes-3"].Path);
    }

    [Fact]
    public async Task Folders_whose_names_differ_only_in_capitals_are_two_where_the_drive_has_them_as_two()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada",
            [new PairedFolder("uncloud-notes-1", "Notes", "Notes")]), CancellationToken.None);
        var sameDirectory = Directory.Exists(Path.Combine(_paths.Files, "notes"));
        HostConnected();
        _computer.Offers.Add(new SyncthingOffer("uncloud-notes-2", "notes", FakeSyncthing.Self));

        await computer.KeepInStepAsync(FakeSyncthing.Self, HostSays(new PairedFolder("uncloud-notes-2", "notes", "notes")), CancellationToken.None);

        // On most Macs they'd be the same files, so the second waits for the first to go.
        if (sameDirectory)
            Assert.DoesNotContain("uncloud-notes-2", _computer.Folders.Keys);
        else
            Assert.Equal(Path.Combine(_paths.Files, "notes"), _computer.Folders["uncloud-notes-2"].Path);
    }

    [Fact]
    public async Task A_folder_the_host_names_outside_home_is_refused()
    {
        var computer = new ComputerSync(_computer, _paths);
        foreach (var path in new[] { "../Desktop", "Work/../../.ssh", "./x", new string('é', 128) })
            await Assert.ThrowsAsync<InvalidDataException>(() => computer.ApplyAsync(
                new PairingResult(FakeSyncthing.Self, "Ada", [new PairedFolder("evil", "Evil", path)]), CancellationToken.None));
        Assert.Empty(_computer.Folders);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pairing_validates_the_whole_batch_before_adding_folders(bool dangling)
    {
        Directory.CreateDirectory(_paths.Files);
        var elsewhere = Path.Combine(_temporary, "Elsewhere");
        if (!dangling) Directory.CreateDirectory(elsewhere);
        Directory.CreateSymbolicLink(Path.Combine(_paths.Files, "Work"), elsewhere);
        var computer = new ComputerSync(_computer, _paths);

        await Assert.ThrowsAsync<LibraryException>(() => computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada",
            [new PairedFolder("notes", "Notes", "Notes"), new PairedFolder("docs", "Documents", "Work/Documents")]), CancellationToken.None));

        Assert.Empty(_computer.Devices);
        Assert.Empty(_computer.Folders);
        Assert.False(Directory.Exists(Path.Combine(_paths.Files, "Notes")));
        Assert.False(Path.Exists(Path.Combine(elsewhere, "Documents")));
    }

    [Fact]
    public async Task A_folder_offered_later_waits_until_its_path_no_longer_contains_a_link()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        HostConnected();
        var elsewhere = Directory.CreateDirectory(Path.Combine(_temporary, "Elsewhere")).FullName;
        var link = Path.Combine(_paths.Files, "Work");
        Directory.CreateSymbolicLink(link, elsewhere);
        _computer.Offers.Add(new SyncthingOffer("docs", "Documents", FakeSyncthing.Self));
        var host = HostSays(new PairedFolder("docs", "Documents", "Work/Documents"));

        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);

        Assert.Empty(_computer.Folders);
        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
        Directory.Delete(link);
        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);
        Assert.Equal(Path.Combine(link, "Documents"), _computer.Folders["docs"].Path);
    }

    [Fact]
    public async Task A_folder_offered_from_here_stays_where_it_is_and_waits_for_the_host()
    {
        var now = DateTimeOffset.UtcNow;
        var computer = new ComputerSync(_computer, _paths) { Now = () => now };
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        HostConnected();
        var projects = Directory.CreateDirectory(Path.Combine(_temporary, "Home", "projects")).FullName;

        var path = await computer.OfferAsync(projects, FakeSyncthing.Self, CancellationToken.None);

        var offered = Assert.Single(_computer.Folders.Values);
        Assert.Equal((path, "projects"), (offered.Path, offered.Label));
        Assert.EndsWith("/Home/projects", path);
        Assert.Equal([FakeSyncthing.Self], offered.DeviceIds);
        // One this host would show as somebody's to start, and one it holds back no part of.
        Assert.False(SyncService.IsOwnFolderId(offered.Id));
        Assert.Contains(".homebase", _computer.IgnoresWhenAdded[offered.Id]);

        // Not started there looks the same as stopped there, however long it lasts, and isn't.
        _computer.Progress[(offered.Id, FakeSyncthing.Self)] = new(SyncthingProgress.NotSharing, 0, 9, 1);
        for (var look = 0; look < 3; look++)
        {
            await computer.KeepInStepAsync(FakeSyncthing.Self, HostSays(), CancellationToken.None);
            now += ComputerSync.StoppedFor + ComputerSync.StoppedFor;
        }
        Assert.True(_computer.Folders.ContainsKey(offered.Id));
        var status = await computer.StatusAsync(FakeSyncthing.Self, CancellationToken.None);
        Assert.Equal([offered.Id], status.Waiting);
        Assert.False(status.Busy);
        Assert.Equal("Waiting for a folder to be started in Uncloud", status.Summary);

        // Started: this computer has everything already, so what's left is what the host hasn't got.
        _computer.Progress[(offered.Id, FakeSyncthing.Self)] = new(SyncthingProgress.Valid, 40, 9, 1);
        Assert.Equal("Syncing…", (await computer.StatusAsync(FakeSyncthing.Self, CancellationToken.None)).Summary);
        _computer.Progress.Clear();
        Assert.Equal("Up to date", (await computer.StatusAsync(FakeSyncthing.Self, CancellationToken.None)).Summary);

        // One still waiting is enough for it not to be.
        await computer.OfferAsync(Directory.CreateDirectory(Path.Combine(_temporary, "Home", "notes")).FullName, FakeSyncthing.Self, CancellationToken.None);
        _computer.Progress[(_computer.Folders.Values.Single(folder => folder.Label == "notes").Id, FakeSyncthing.Self)] = new(SyncthingProgress.NotSharing, 0, 9, 1);
        Assert.Equal(status.Summary, (await computer.StatusAsync(FakeSyncthing.Self, CancellationToken.None)).Summary);
    }

    [Fact]
    public async Task Two_commands_at_once_cannot_sync_one_folder_inside_another()
    {
        // Each command is a process of its own, with its own ComputerSync.
        ComputerSync first = new(_computer, _paths), second = new(_computer, _paths);
        await first.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        var inner = Directory.CreateDirectory(Path.Combine(_temporary, "Home", "work", "projects")).FullName;
        var adding = new TaskCompletionSource();
        _computer.HoldFolderAdds = adding.Task;

        var one = first.OfferAsync(inner, FakeSyncthing.Self, CancellationToken.None);
        var other = second.OfferAsync(Path.GetDirectoryName(inner)!, FakeSyncthing.Self, CancellationToken.None);
        await Task.Delay(300);
        Assert.False(other.IsCompleted);
        adding.SetResult();

        await one;
        Assert.Contains("inside the other", (await Assert.ThrowsAsync<LibraryException>(() => other)).Message);
        Assert.Equal("projects", Assert.Single(_computer.Folders.Values).Label);

        // Nor is one added once this computer has been disconnected.
        await first.ForgetAsync(FakeSyncthing.Self, CancellationToken.None);
        await Assert.ThrowsAsync<LibraryException>(() => second.OfferAsync(inner, FakeSyncthing.Self, CancellationToken.None));
        Assert.Empty(_computer.Folders);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task An_offer_keeps_metadata_guards_unless_Syncthing_rejected_it(bool saved, bool rejected)
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        var projects = Directory.CreateDirectory(Path.Combine(_temporary, "projects")).FullName;
        var ignore = Path.Combine(projects, SyncService.IgnoreFile);
        const string original = "*.bak\n";
        await File.WriteAllTextAsync(ignore, original);
        _computer.SaveFolderBeforeAddFailure = saved;
        _computer.FolderAddFailure = rejected
            ? new LibraryException("Syncthing refused that request.", "sync_failed")
            : new TaskCanceledException("No response from Syncthing.");

        Task<string> Offer() => computer.OfferAsync(projects, FakeSyncthing.Self, CancellationToken.None);
        if (saved)
        {
            var offered = await Offer();
            Assert.Equal(Assert.Single(_computer.Folders.Values).Path, offered);
        }
        else
        {
            await Assert.ThrowsAnyAsync<Exception>(Offer);
            Assert.Empty(_computer.Folders);
        }

        var rules = await File.ReadAllTextAsync(ignore);
        if (rejected) Assert.Equal(original, rules);
        else Assert.Contains(".homebase", rules);
    }

    [Fact]
    public async Task A_folder_can_be_stopped_by_its_original_path_after_it_is_replaced_with_a_link()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        var projects = Directory.CreateDirectory(Path.Combine(_temporary, "projects")).FullName;
        var path = await computer.OfferAsync(projects, FakeSyncthing.Self, CancellationToken.None);
        var destination = Path.Combine(_paths.Files, "moved");
        Directory.CreateDirectory(_paths.Files);
        Directory.Move(projects, destination);
        Directory.CreateSymbolicLink(projects, destination);

        Assert.Null(await computer.WithdrawAsync(destination, FakeSyncthing.Self, CancellationToken.None));
        Assert.Equal(path, (await computer.WithdrawAsync(projects, FakeSyncthing.Self, CancellationToken.None))?.Path);
        Assert.Empty(_computer.Folders);
        Assert.True(Directory.Exists(destination));
    }

    [Fact]
    public async Task Stopping_a_folder_respects_its_filesystems_case_rules()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        var projects = Directory.CreateDirectory(Path.Combine(_temporary, "projects")).FullName;
        var alternate = Path.Combine(_temporary, "PROJECTS");
        var caseInsensitive = Directory.Exists(alternate);
        if (!caseInsensitive) Directory.CreateDirectory(alternate);
        var path = await computer.OfferAsync(projects, FakeSyncthing.Self, CancellationToken.None);

        var stopped = await computer.WithdrawAsync(alternate, FakeSyncthing.Self, CancellationToken.None);
        if (caseInsensitive) Assert.Equal(path, stopped?.Path);
        else
        {
            Assert.Null(stopped);
            Assert.Equal(path, Assert.Single(_computer.Folders.Values).Path);
        }
    }

    [Fact]
    public async Task A_folder_this_computer_stopped_does_not_come_back_from_the_host()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        HostConnected();
        var projects = Directory.CreateDirectory(Path.Combine(_temporary, "Home", "projects")).FullName;
        await File.WriteAllTextAsync(Path.Combine(projects, "one.txt"), "one");
        await computer.OfferAsync(projects, FakeSyncthing.Self, CancellationToken.None);
        var id = Assert.Single(_computer.Folders.Keys);

        Assert.Null(await computer.WithdrawAsync(_temporary, FakeSyncthing.Self, CancellationToken.None));
        // Only when the host is known to have everything does it say so: the files here may be deleted going by that.
        foreach (var (progress, all, listed) in new (SyncthingProgress, bool, bool)[]
        {
            (new("unknown", 100, 0, 0), false, true),
            (new(SyncthingProgress.NotSharing, 0, 9, 1), false, false),
            (new(SyncthingProgress.Valid, 40, 9, 1), false, true),
            (new(SyncthingProgress.Valid, 100, 0, 0), true, true)
        })
        {
            if (_computer.Folders.Count == 0) await computer.OfferAsync(projects, FakeSyncthing.Self, CancellationToken.None);
            id = Assert.Single(_computer.Folders.Keys);
            _computer.Progress[(id, FakeSyncthing.Self)] = progress;
            if (progress.State == "unknown")
                Assert.NotEqual("Up to date", (await computer.StatusAsync(FakeSyncthing.Self, CancellationToken.None)).Summary);
            var stopped = (await computer.WithdrawAsync(projects + "/", FakeSyncthing.Self, CancellationToken.None))!.Value;
            Assert.Equal((all, listed), (stopped.AllOnHost, stopped.MayBeListed));
        }
        Assert.Empty(_computer.Folders);
        Assert.True(File.Exists(Path.Combine(projects, "one.txt")));

        // The host still shares it, and another computer's too, which is this one's to have.
        _computer.Offers.Add(new SyncthingOffer(id, "projects", FakeSyncthing.Self));
        _computer.Offers.Add(new SyncthingOffer("from-zzzzzzz-1", "photos", FakeSyncthing.Self));
        await computer.KeepInStepAsync(FakeSyncthing.Self,
            HostSays(new PairedFolder(id, "projects", "projects"), new PairedFolder("from-zzzzzzz-1", "photos", "photos")), CancellationToken.None);
        var kept = Assert.Single(_computer.Folders.Values);
        Assert.Equal(Path.Combine(_paths.Files, "photos"), kept.Path);
        Assert.False(computer.IsOffered(kept));
    }

    [Fact]
    public async Task Only_a_folder_of_the_persons_that_nothing_syncs_can_be_offered()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        var home = Path.Combine(_temporary, "Home");
        string Made(params string[] parts) => Directory.CreateDirectory(Path.Combine([home, .. parts])).FullName;
        Task<string> Offer(string folder) => computer.OfferAsync(folder, FakeSyncthing.Self, CancellationToken.None);
        async Task Refused(string folder, string why) =>
            Assert.Contains(why, (await Assert.ThrowsAsync<LibraryException>(() => Offer(folder))).Message);

        await File.WriteAllTextAsync(Path.Combine(home, "note.txt"), "");
        Made("theirs", ".stfolder");
        await Refused(Path.Combine(home, "missing"), "no folder");
        await Refused(Path.Combine(home, "note.txt"), "is a file");
        await Refused(Made("Uncloud", "Letters"), "Uncloud puts the folders you choose");
        await Refused(home, "own files");
        await Refused("/", "own files");
        await Refused(Path.Combine(home, "theirs"), "Another Syncthing");
        await Refused(Made("theirs", "child", "grandchild"), "Another Syncthing");
        await Offer(Made("theirs-old", "child"));
        await Refused(Directory.CreateDirectory(Path.Combine(_paths.AppData, "syncthing")).FullName, "own files");

        // A link leads to where the files are, which is what's kept, and not a way around any of that.
        var work = Made("disk", "work");
        Directory.CreateSymbolicLink(Path.Combine(home, "work"), Path.Combine("disk", "work"));
        Assert.EndsWith("/Home/disk/work", await Offer(Path.Combine(home, "work")));
        await Refused(work, "already syncs");
        await Refused(Made("disk", "work", "inner"), "inside the other");
        await Refused(Path.Combine(home, "disk"), "inside the other");
        Directory.CreateSymbolicLink(Path.Combine(home, "sneaky"), _paths.AppData);
        await Refused(Path.Combine(home, "sneaky"), "own files");
        // Above a link is above where it leads, as it is for the system, and not the folder beside the link.
        Made("Documents");
        Made("disk", "Documents");
        Assert.EndsWith("/Home/disk/Documents", await Offer(home + "/work/../Documents"));
        Assert.EndsWith("/Home/Documents", await Offer(home + "/./disk/../Documents/"));
        // Named alike isn't inside.
        await Offer(Made("disk", "work-old"));

        Directory.CreateSymbolicLink(Path.Combine(home, "round"), "about");
        Directory.CreateSymbolicLink(Path.Combine(home, "about"), "round");
        await Refused(Path.Combine(home, "round"), "too many links");
    }

    [Fact]
    public async Task A_computer_can_be_added_without_being_sent_anything()
    {
        using var app = new TestHost(Path.Combine(_temporary, "Config"), syncthing: _host);
        using var owner = await app.SignUpAsync("ada");
        await TestHost.SetHostRootAsync(owner, PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName));
        var code = (await (await owner.PostAsync("/api/sync/pairing-codes", null)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
        using var anonymous = app.CreateClient();

        var result = await new PairingClient(anonymous).PairAsync(
            PairingLink.From(anonymous.BaseAddress!.ToString(), code), Laptop, "garage", CancellationToken.None, everything: false);

        Assert.Empty(result.Folders);
        Assert.Empty(_host.Folders);
        Assert.True(_host.Devices.ContainsKey(Laptop));
    }

    private void HostConnected(bool connected = true) =>
        _computer.Devices[FakeSyncthing.Self] = _computer.Devices[FakeSyncthing.Self] with { Connected = connected };

    private static WhereFoldersGo HostSays(params PairedFolder[] folders) =>
        _ => Task.FromResult<IReadOnlyList<PairedFolder>?>(folders);

    [Fact]
    public async Task A_folder_synced_later_lands_where_it_is_on_the_host_not_under_its_name()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        HostConnected();
        // All Syncthing hears of it is that it's called Documents.
        _computer.Offers.Add(new SyncthingOffer("uncloud-documents-1", "Documents", FakeSyncthing.Self));
        var asked = 0;
        WhereFoldersGo host = _ =>
        {
            asked++;
            return Task.FromResult<IReadOnlyList<PairedFolder>?>([new PairedFolder("uncloud-documents-1", "Documents", "Work/Documents")]);
        };

        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);

        var kept = _computer.Folders["uncloud-documents-1"];
        Assert.Equal(Path.Combine(_paths.Files, "Work", "Documents"), kept.Path);
        Assert.Equal([FakeSyncthing.Self], kept.DeviceIds);
        var ignored = File.ReadAllText(Path.Combine(kept.Path, SyncService.IgnoreFile));
        Assert.Contains(".homebase", ignored);
        Assert.Contains(".mail", ignored);
        Assert.Contains(".calendar", ignored);
        // Placed, it isn't asked about again.
        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task A_folder_Uncloud_stops_syncing_stops_being_kept_here_and_its_files_stay()
    {
        var now = DateTimeOffset.UtcNow;
        var computer = new ComputerSync(_computer, _paths) { Now = () => now };
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", [new PairedFolder("root", "Uncloud", "")]), CancellationToken.None);
        var note = Path.Combine(_paths.Files, "note.txt");
        await File.WriteAllTextAsync(note, "mine");
        _computer.Progress[("root", FakeSyncthing.Self)] = new SyncthingProgress(SyncthingProgress.NotSharing, 40, 1_000, 615);
        WhereFoldersGo nothingToPlace = _ => throw new InvalidOperationException("Nothing here needed placing.");

        // Out of reach, what the host shares isn't known, however long that lasts.
        await computer.KeepInStepAsync(FakeSyncthing.Self, nothingToPlace, CancellationToken.None);
        now += ComputerSync.StoppedFor * 2;
        await computer.KeepInStepAsync(FakeSyncthing.Self, nothingToPlace, CancellationToken.None);
        Assert.True(_computer.Folders.ContainsKey("root"));

        // Connected, it has to go on being so for a while: just after pairing, the host can say so
        // for a moment about a folder it's about to share.
        HostConnected();
        await computer.KeepInStepAsync(FakeSyncthing.Self, nothingToPlace, CancellationToken.None);
        now += ComputerSync.StoppedFor - TimeSpan.FromSeconds(1);
        await computer.KeepInStepAsync(FakeSyncthing.Self, nothingToPlace, CancellationToken.None);
        Assert.True(_computer.Folders.ContainsKey("root"));

        now += TimeSpan.FromSeconds(1);
        await computer.KeepInStepAsync(FakeSyncthing.Self, nothingToPlace, CancellationToken.None);
        Assert.False(_computer.Folders.ContainsKey("root"));
        Assert.Equal("mine", await File.ReadAllTextAsync(note));
    }

    [Fact]
    public async Task All_of_the_files_after_one_folder_waits_for_that_one_to_go_then_lands_at_home_itself()
    {
        var now = DateTimeOffset.UtcNow;
        var computer = new ComputerSync(_computer, _paths) { Now = () => now };
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", [new PairedFolder("desktop", "Desktop", "Desktop")]), CancellationToken.None);
        HostConnected();
        // Desktop stopped on the host, and all of the files synced instead.
        _computer.Progress[("desktop", FakeSyncthing.Self)] = new SyncthingProgress(SyncthingProgress.NotSharing, 100, 0, 0);
        _computer.Offers.Add(new SyncthingOffer("root", "Uncloud", FakeSyncthing.Self));
        var host = HostSays(new PairedFolder("root", "Uncloud", ""));

        // Never around a folder still kept here: two Syncthing folders over the same files.
        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);
        Assert.False(_computer.Folders.ContainsKey("root"));

        now += ComputerSync.StoppedFor;
        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);
        Assert.False(_computer.Folders.ContainsKey("desktop"));
        // At ~/Uncloud itself, as on the host, not ~/Uncloud/Uncloud as its name would have it.
        Assert.Equal(_paths.Files, _computer.Folders["root"].Path);
    }

    [Fact]
    public async Task A_folder_Syncthing_put_under_its_ID_moves_to_where_it_belongs_once_nothing_is_there()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        HostConnected();
        // As Syncthing did by itself when ~/Uncloud/Desktop was already there, left from all of the
        // files having synced before.
        var misplaced = Directory.CreateDirectory(Path.Combine(_paths.Files, "uncloud-desktop-1")).FullName;
        await File.WriteAllTextAsync(Path.Combine(misplaced, "photo.jpg"), "sunset");
        await _computer.AddFolderAsync("uncloud-desktop-1", "Desktop", misplaced, [FakeSyncthing.Self], null, CancellationToken.None);
        var inTheWay = Directory.CreateDirectory(Path.Combine(_paths.Files, "Desktop")).FullName;
        await File.WriteAllTextAsync(Path.Combine(inTheWay, "other.txt"), "not the same files");
        var host = HostSays(new PairedFolder("uncloud-desktop-1", "Desktop", "Desktop"));

        // Whatever is there may not be the same files, so it isn't merged into.
        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);
        Assert.Equal(misplaced, _computer.Folders["uncloud-desktop-1"].Path);

        // Emptied, with only what Finder writes on opening a folder left in it, it's made way for.
        File.Delete(Path.Combine(inTheWay, "other.txt"));
        await File.WriteAllTextAsync(Path.Combine(inTheWay, ".DS_Store"), "Finder");
        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);

        var desktop = Path.Combine(_paths.Files, "Desktop");
        Assert.Equal(desktop, _computer.Folders["uncloud-desktop-1"].Path);
        Assert.Equal("sunset", await File.ReadAllTextAsync(Path.Combine(desktop, "photo.jpg")));
        Assert.Equal(["photo.jpg"], Directory.GetFiles(desktop).Select(Path.GetFileName));
        Assert.False(Directory.Exists(misplaced));
        // Stopped while it moved, and started again.
        Assert.False(_computer.Folders["uncloud-desktop-1"].Paused);
    }

    [Fact]
    public async Task A_folder_placed_by_name_under_a_host_that_couldnt_say_moves_once_it_can()
    {
        var now = DateTimeOffset.UtcNow;
        var computer = new ComputerSync(_computer, _paths) { Now = () => now };
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        HostConnected();
        _computer.Offers.Add(new SyncthingOffer("uncloud-documents-1", "Documents", FakeSyncthing.Self));
        var asked = 0;
        IReadOnlyList<PairedFolder>? answer = null;
        WhereFoldersGo host = _ =>
        {
            asked++;
            return Task.FromResult(answer);
        };

        // A host from before it could say: Documents goes by its name.
        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);
        var byName = Path.Combine(_paths.Files, "Documents");
        Assert.Equal(byName, _computer.Folders["uncloud-documents-1"].Path);
        await File.WriteAllTextAsync(Path.Combine(byName, "letter.txt"), "dear");

        // Nothing waits on checking it again, so a host that can't say isn't asked every few seconds.
        now += ComputerSync.AskAtMostEvery;
        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);
        Assert.Equal(1, asked);

        // Updated, the host says it's Work/Documents, and that's where it goes.
        answer = [new PairedFolder("uncloud-documents-1", "Documents", "Work/Documents")];
        now += ComputerSync.ConfirmAtMostEvery;
        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);

        Assert.Equal(2, asked);
        var there = Path.Combine(_paths.Files, "Work", "Documents");
        Assert.Equal(there, _computer.Folders["uncloud-documents-1"].Path);
        Assert.Equal("dear", await File.ReadAllTextAsync(Path.Combine(there, "letter.txt")));
        Assert.False(Directory.Exists(byName));
    }

    [Fact]
    public async Task A_folder_left_stopped_after_its_move_is_started_again_on_the_next_look()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        HostConnected();
        var misplaced = Directory.CreateDirectory(Path.Combine(_paths.Files, "uncloud-desktop-1")).FullName;
        await _computer.AddFolderAsync("uncloud-desktop-1", "Desktop", misplaced, [FakeSyncthing.Self], null, CancellationToken.None);
        var host = HostSays(new PairedFolder("uncloud-desktop-1", "Desktop", "Desktop"));

        // Syncthing out of reach just as the move ends.
        _computer.FailNextUnpause = true;
        await computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);
        Assert.Equal(Path.Combine(_paths.Files, "Desktop"), _computer.Folders["uncloud-desktop-1"].Path);
        Assert.True(_computer.Folders["uncloud-desktop-1"].Paused);

        // Moved, so no longer under its ID, and still started again — as it would be by a copy of
        // the app opened after one that closed part-way, knowing nothing of the move.
        await new ComputerSync(_computer, _paths).KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);
        Assert.False(_computer.Folders["uncloud-desktop-1"].Paused);
    }

    [Fact]
    public async Task Disconnecting_waits_for_a_look_under_way_so_nothing_it_sets_up_outlives_it()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        HostConnected();
        _computer.Offers.Add(new SyncthingOffer("uncloud-desktop-1", "Desktop", FakeSyncthing.Self));
        var asked = new TaskCompletionSource();
        var answer = new TaskCompletionSource<IReadOnlyList<PairedFolder>?>();
        WhereFoldersGo host = _ =>
        {
            asked.SetResult();
            return answer.Task;
        };

        // A look asks the host where Desktop goes, and the person disconnects meanwhile.
        var looking = computer.KeepInStepAsync(FakeSyncthing.Self, host, CancellationToken.None);
        await asked.Task;
        var forgetting = computer.ForgetAsync(FakeSyncthing.Self, CancellationToken.None);
        Assert.False(forgetting.IsCompleted);

        answer.SetResult([new PairedFolder("uncloud-desktop-1", "Desktop", "Desktop")]);
        await looking;
        await forgetting;

        Assert.Empty(_computer.Folders);
        Assert.Empty(_computer.Devices);
    }

    [Fact]
    public async Task Disconnecting_forgets_that_an_older_host_could_not_say_where_folders_go()
    {
        var now = DateTimeOffset.UtcNow;
        var computer = new ComputerSync(_computer, _paths) { Now = () => now };
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        HostConnected();
        _computer.Offers.Add(new SyncthingOffer("uncloud-desktop-1", "Desktop", FakeSyncthing.Self));
        // The host this computer is leaving can't say. Folders go by their name, for now.
        await computer.KeepInStepAsync(FakeSyncthing.Self, _ => Task.FromResult<IReadOnlyList<PairedFolder>?>(null), CancellationToken.None);
        Assert.Equal(Path.Combine(_paths.Files, "Desktop"), _computer.Folders["uncloud-desktop-1"].Path);

        await computer.ForgetAsync(FakeSyncthing.Self, CancellationToken.None);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        HostConnected();
        _computer.Offers.Add(new SyncthingOffer("uncloud-documents-1", "Documents", FakeSyncthing.Self));
        var asked = 0;
        await computer.KeepInStepAsync(FakeSyncthing.Self, _ =>
        {
            asked++;
            return Task.FromResult<IReadOnlyList<PairedFolder>?>(
                [new PairedFolder("uncloud-documents-1", "Documents", "Work/Documents")]);
        }, CancellationToken.None);

        // The new host is asked straight away, and the folder lands where that host has it —
        // not under its name, which is what the previous host left this computer doing.
        Assert.Equal(1, asked);
        Assert.Equal(Path.Combine(_paths.Files, "Work", "Documents"), _computer.Folders["uncloud-documents-1"].Path);
    }

    [Fact]
    public async Task A_host_out_of_reach_is_asked_again_later_and_one_from_before_it_could_say_has_folders_go_by_name()
    {
        var now = DateTimeOffset.UtcNow;
        var computer = new ComputerSync(_computer, _paths) { Now = () => now };
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", []), CancellationToken.None);
        HostConnected();
        _computer.Offers.Add(new SyncthingOffer("uncloud-desktop-1", "Desktop", FakeSyncthing.Self));
        var asked = 0;
        WhereFoldersGo unreachable = _ =>
        {
            asked++;
            throw new PairingException("Couldn’t reach Uncloud at home.example.");
        };

        await computer.KeepInStepAsync(FakeSyncthing.Self, unreachable, CancellationToken.None);
        await computer.KeepInStepAsync(FakeSyncthing.Self, unreachable, CancellationToken.None);
        Assert.Equal(1, asked);
        Assert.Empty(_computer.Folders);

        now += ComputerSync.AskAtMostEvery;
        await computer.KeepInStepAsync(FakeSyncthing.Self, _ => Task.FromResult<IReadOnlyList<PairedFolder>?>(null), CancellationToken.None);
        Assert.Equal(Path.Combine(_paths.Files, "Desktop"), _computer.Folders["uncloud-desktop-1"].Path);
    }

    [Fact]
    public async Task The_host_tells_the_app_where_its_folders_are_when_it_signs_for_it()
    {
        using var app = new TestHost(Path.Combine(_temporary, "Config"), syncthing: _host);
        using var ada = await app.SignUpAsync("ada");
        await TestHost.SetHostRootAsync(ada, PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName));
        var code = (await (await ada.PostAsync("/api/sync/pairing-codes", null)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("code").GetString()!;
        var laptop = SyncthingIdentity.Ed25519();
        using var anonymous = app.CreateClient();
        var address = PairingLink.ParseAddress(anonymous.BaseAddress!.ToString());
        var client = new PairingClient(anonymous);
        var result = await client.PairAsync(PairingLink.From(address.ToString(), code), laptop.DeviceId, "Ada’s MacBook", CancellationToken.None);

        // With no session: what it signs with its own key is its authority.
        Assert.Equal(result.Folders, await client.FoldersAsync(address, result.HostDeviceId, laptop.Certificate, laptop.Key, CancellationToken.None));

        // A computer this host doesn't have is told nothing, and nor is anything asked of an
        // Uncloud from before computers could ask: the app puts folders by name then.
        var stranger = SyncthingIdentity.Ed25519();
        Assert.Null(await client.FoldersAsync(address, result.HostDeviceId, stranger.Certificate, stranger.Key, CancellationToken.None));
        foreach (var older in new[] { HttpStatusCode.NotFound, HttpStatusCode.Unauthorized })
            Assert.Null(await new PairingClient(new HttpClient(new SameAnswer(older, "No.")))
                .FoldersAsync(new Uri("https://home.example"), result.HostDeviceId, laptop.Certificate, laptop.Key, CancellationToken.None));
    }

    [Fact]
    public async Task A_computer_already_syncing_with_one_Uncloud_refuses_to_pair_with_another()
    {
        new DesktopSettings { Mode = DesktopMode.Computer, Address = "https://first.example", AccountName = "Ada", HostDeviceId = FakeSyncthing.Self }.Save(_paths);
        await using var controller = new DesktopController(_paths, _temporary, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, new HttpClient());

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controller.PairAsync(PairingLink.From("https://second.example", "AB12C-DE34F"), "Laptop", CancellationToken.None));

        Assert.Contains("https://first.example", refused.Message);
        Assert.Equal("https://first.example", DesktopSettings.Load(_paths).Address);
    }

    [Fact]
    public async Task A_host_that_cannot_start_is_not_remembered_as_one()
    {
        // No server where the app looks for one: starting fails, as a taken port would.
        await using var controller = new DesktopController(_paths, Path.Combine(_temporary, "no-server-here"),
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, new HttpClient());

        await Assert.ThrowsAnyAsync<Exception>(() => controller.BecomeHostAsync(CancellationToken.None));

        Assert.Equal(DesktopMode.Unset, controller.Settings.Mode);
        Assert.Equal(DesktopMode.Unset, DesktopSettings.Load(_paths).Mode);
        Assert.Null(controller.Server);
    }

    [Fact]
    public async Task The_menu_bar_says_how_things_stand()
    {
        var computer = new ComputerSync(_computer, _paths);
        Assert.Equal("Not connected to an Uncloud", (await computer.StatusAsync(FakeSyncthing.Self, CancellationToken.None)).Summary);

        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", [new PairedFolder("root", "Uncloud", "")]), CancellationToken.None);
        Assert.Equal("Can’t reach your Uncloud right now", (await computer.StatusAsync(FakeSyncthing.Self, CancellationToken.None)).Summary);

        _computer.Devices[FakeSyncthing.Self] = _computer.Devices[FakeSyncthing.Self] with { Connected = true };
        Assert.Equal("Up to date", (await computer.StatusAsync(FakeSyncthing.Self, CancellationToken.None)).Summary);

        _computer.Folders["root"] = _computer.Folders["root"] with { State = "syncing" };
        var syncing = await computer.StatusAsync(FakeSyncthing.Self, CancellationToken.None);
        Assert.Equal(("Syncing…", true), (syncing.Summary, syncing.Busy));

        _computer.Folders["root"] = _computer.Folders["root"] with { State = "error", Error = "folder path missing" };
        Assert.Equal("Problem with Uncloud: folder path missing", (await computer.StatusAsync(FakeSyncthing.Self, CancellationToken.None)).Summary);

        await computer.PauseAsync(FakeSyncthing.Self, true, CancellationToken.None);
        Assert.Equal("Paused", (await computer.StatusAsync(FakeSyncthing.Self, CancellationToken.None)).Summary);
    }

    [Fact]
    public async Task Disconnecting_stops_syncing_and_leaves_the_files()
    {
        var computer = new ComputerSync(_computer, _paths);
        await computer.ApplyAsync(new PairingResult(FakeSyncthing.Self, "Ada", [new PairedFolder("root", "Uncloud", "")]), CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(_paths.Files, "note.txt"), "mine");

        await computer.ForgetAsync(FakeSyncthing.Self, CancellationToken.None);

        Assert.Empty(_computer.Folders);
        Assert.Empty(_computer.Devices);
        Assert.Equal("mine", await File.ReadAllTextAsync(Path.Combine(_paths.Files, "note.txt")));
    }

    [Fact]
    public async Task Disconnecting_has_the_host_let_this_computer_go_so_another_account_can_add_it()
    {
        using var app = new TestHost(Path.Combine(_temporary, "Config"), syncthing: _host);
        using var ada = await app.SignUpAsync("ada");
        await TestHost.SetHostRootAsync(ada, PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName));
        using var bo = await app.AddUserAsync(ada, "bo");
        async Task<string> CodeFor(HttpClient account) =>
            (await (await account.PostAsync("/api/sync/pairing-codes", null)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("code").GetString()!;

        // This computer's Syncthing, as Syncthing 2 sets it up, added to Ada's account.
        var laptop = SyncthingIdentity.Ed25519();
        laptop.WriteTo(_paths.Syncthing);
        using var anonymous = app.CreateClient();
        var address = anonymous.BaseAddress!.ToString().TrimEnd('/');
        var result = await new PairingClient(anonymous)
            .PairAsync(PairingLink.From(address, await CodeFor(ada)), laptop.DeviceId, "Ada’s MacBook", CancellationToken.None);
        var shared = Assert.Single(result.Folders);
        new DesktopSettings { Mode = DesktopMode.Computer, Address = address, AccountName = result.AccountName, HostDeviceId = result.HostDeviceId }.Save(_paths);

        await using (var controller = new DesktopController(_paths, _temporary, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, anonymous))
            // Nothing left to tell the person: the host let go too.
            Assert.Null(await controller.DisconnectAsync(CancellationToken.None));

        Assert.False(DesktopSettings.Load(_paths).IsPaired);
        Assert.False(_host.Devices.ContainsKey(laptop.DeviceId));
        Assert.DoesNotContain(laptop.DeviceId, _host.Folders[shared.Id].DeviceIds);
        Assert.Empty((await ada.GetFromJsonAsync<JsonElement>("/api/sync")).GetProperty("devices").EnumerateArray());

        // Which is the point: connecting it as somebody else now works, with nobody signing in as Ada.
        var again = await new PairingClient(anonymous)
            .PairAsync(PairingLink.From(address, await CodeFor(bo)), laptop.DeviceId, "Bo’s MacBook", CancellationToken.None);
        Assert.Equal("bo", again.AccountName);
    }

    [Fact]
    public async Task Disconnecting_says_which_account_to_remove_it_from_when_the_host_couldnt_be_told()
    {
        // A host that doesn't have this computer, or can't tell it's this one asking.
        using var app = new TestHost(Path.Combine(_temporary, "Config"), syncthing: _host);
        using var anonymous = app.CreateClient();
        SyncthingIdentity.Ed25519().WriteTo(_paths.Syncthing);
        new DesktopSettings { Mode = DesktopMode.Computer, Address = anonymous.BaseAddress!.ToString(), AccountName = "Uncloud Host", HostDeviceId = FakeSyncthing.Self }.Save(_paths);
        await using (var controller = new DesktopController(_paths, _temporary, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, anonymous))
        {
            var stillListed = await controller.DisconnectAsync(CancellationToken.None);
            Assert.Contains("may still list this computer in Computers for Uncloud Host", stillListed);
            Assert.Contains("sign in to Uncloud as Uncloud Host, open Computers and click Remove", stillListed);
            // Disconnected all the same.
            Assert.False(DesktopSettings.Load(_paths).IsPaired);
        }

        // An Uncloud from before computers could ask, paired before the app kept the account's
        // name: still said, without one.
        new DesktopSettings { Mode = DesktopMode.Computer, Address = "https://home.example", HostDeviceId = FakeSyncthing.Self }.Save(_paths);
        await using (var older = new DesktopController(_paths, _temporary, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
            new HttpClient(new SameAnswer(HttpStatusCode.NotFound, "This endpoint doesn’t exist."))))
            Assert.Contains("sign in to Uncloud as that account, open Computers and click Remove",
                await older.DisconnectAsync(CancellationToken.None));

        // And with no Syncthing key to sign with at all.
        Directory.Delete(_paths.Syncthing, true);
        new DesktopSettings { Mode = DesktopMode.Computer, Address = anonymous.BaseAddress!.ToString(), AccountName = "Ada", HostDeviceId = FakeSyncthing.Self }.Save(_paths);
        await using var keyless = new DesktopController(_paths, _temporary, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, anonymous);
        Assert.Contains("for Ada", await keyless.DisconnectAsync(CancellationToken.None));
    }

    [Fact]
    public void Settings_survive_a_restart_and_a_broken_file_starts_over()
    {
        new DesktopSettings { Mode = DesktopMode.Computer, Address = "https://home.example", HostDeviceId = FakeSyncthing.Self, AccountName = "Ada" }.Save(_paths);

        var loaded = DesktopSettings.Load(_paths);
        Assert.True(loaded.IsPaired);
        Assert.Equal(("https://home.example", "Ada"), (loaded.Address, loaded.AccountName));

        File.WriteAllText(_paths.SettingsFile, "{ not json");
        Assert.Equal(DesktopMode.Unset, DesktopSettings.Load(_paths).Mode);
    }

    [Fact]
    public void Opening_at_login_is_a_launch_agent_that_starts_the_app()
    {
        var item = new LoginItem(Path.Combine(_temporary, "LaunchAgents"), "/Applications/Uncloud & Co.app/Contents/MacOS/Uncloud");
        Assert.False(item.IsEnabled);

        item.Set(true);
        var plist = File.ReadAllText(item.PlistPath);
        Assert.Contains("<string>life.uncloud.app</string>", plist);
        // The path is escaped, so an app somewhere with an ampersand in its name still starts.
        Assert.Contains("/Applications/Uncloud &amp; Co.app/Contents/MacOS/Uncloud", plist);
        Assert.Contains("<key>RunAtLoad</key><true/>", plist);
        System.Xml.Linq.XDocument.Parse(plist);

        item.Set(false);
        Assert.False(item.IsEnabled);
    }

    [Fact]
    public async Task A_server_that_falls_over_is_explained_by_why_not_by_where()
    {
        // Windows has no shell to stand in for the server; CI runs this on Linux and macOS.
        if (!File.Exists("/bin/sh")) return;
        // What .NET prints when Kestrel can't have its port, down to the frame the menu used to show.
        var server = FakeServer(Path.Combine(_temporary, "crashes"), """
            #!/bin/sh
            echo 'Unhandled exception. System.IO.IOException: Failed to bind to address http://127.0.0.1:5210: address already in use.' >&2
            echo ' ---> Microsoft.AspNetCore.Connections.AddressInUseException: Address already in use' >&2
            echo '   at Program.<Main>$(String[] args) in /Users/runner/work/homebase/src/Homebase.Server/Program.cs:line 986' >&2
            exit 134
            """);
        await using var host = new HostServer(server, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            new HttpClient(), FreePort());

        var failure = await Assert.ThrowsAsync<IOException>(() => host.StartAsync(CancellationToken.None));

        Assert.Contains("address already in use", failure.Message);
        Assert.Equal("Failed to bind to address http://127.0.0.1:5210: address already in use.", host.LastError);
        Assert.DoesNotContain("Program.cs", host.LastError);
    }

    [Fact]
    public async Task Something_already_answering_is_not_taken_for_the_server_starting()
    {
        if (!File.Exists("/bin/sh")) return;
        // Something that isn't this app's server is already answering at its port — here, a
        // listener standing in for an Uncloud run from somewhere else. It isn't this app's to stop.
        var port = FreePort();
        using var other = Answer(port);
        var launched = Path.Combine(_temporary, "launched");
        var server = FakeServer(Path.Combine(_temporary, "never-started"), $"""
            #!/bin/sh
            touch '{launched}'
            sleep 30
            """);
        await using var host = new HostServer(server, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            new HttpClient(), port);

        // Launching beside it would only fail to bind, while the answer from the other one said
        // the new one was fine. It says what is wrong instead, before starting anything.
        var failure = await Assert.ThrowsAsync<IOException>(() => host.StartAsync(CancellationToken.None));

        Assert.Contains($"already using port {port}", failure.Message);
        Assert.Equal(failure.Message, host.LastError);
        Assert.False(host.IsRunning);
        Assert.False(File.Exists(launched));
        Assert.True(other.IsListening);
    }

    [Fact]
    public async Task A_server_an_earlier_copy_of_the_app_left_running_is_stopped_so_this_one_can_start()
    {
        // The case this is for, with the real server: one started the way the app starts it, whose
        // app went without stopping it, still holding the port.
        if (OperatingSystem.IsWindows() || !HasLsof || !HasPs) return;
        var port = FreePort();
        var settings = ServerSettings();
        var servers = AppContext.BaseDirectory;
        using var leftover = StartServer(servers, port, settings);
        using var http = new HttpClient();
        await Answering(http, port);

        await using var host = new HostServer(servers, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            http, port, settings);
        await host.StartAsync(CancellationToken.None);

        Assert.True(leftover.WaitForExit(10_000));
        Assert.True(host.IsRunning);
        (await http.GetAsync($"http://127.0.0.1:{port}/api/health")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_server_left_by_a_copy_of_the_app_an_update_replaced_is_stopped_too()
    {
        // How they really get left: a new build is installed over the app while its server runs.
        // The old app is moved aside and deleted, and from then on macOS no longer says where that
        // server's program is — so it is known by how it was started instead.
        if (OperatingSystem.IsWindows() || !HasLsof || !HasPs) return;
        var port = FreePort();
        var settings = ServerSettings();
        var bundle = Path.Combine(_temporary, "Uncloud.app");
        var servers = Path.Combine(bundle, "Contents", "MacOS");
        CopyServer(servers);
        using var leftover = StartServer(servers, port, settings);
        try
        {
            using var http = new HttpClient();
            await Answering(http, port);

            var replaced = Path.Combine(_temporary, "Uncloud.app.old");
            Directory.Move(bundle, replaced);
            CopyServer(servers);
            Directory.Delete(replaced, true);

            await using var host = new HostServer(servers, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
                http, port, settings);
            await host.StartAsync(CancellationToken.None);

            Assert.True(leftover.WaitForExit(10_000));
            Assert.True(host.IsRunning);
            (await http.GetAsync($"http://127.0.0.1:{port}/api/health")).EnsureSuccessStatusCode();
        }
        finally
        {
            if (!leftover.HasExited) leftover.Kill();
        }
    }

    [Fact]
    public async Task The_same_program_on_another_port_is_not_taken_for_the_one_in_the_way()
    {
        // What stops a leftover is its holding this app's port, not only its being the same
        // program: an Uncloud from this same place, started just the way the app starts it but
        // doing something else on another port, is left alone even while something else is in
        // the way here.
        if (OperatingSystem.IsWindows() || !HasLsof || !HasPs) return;
        var servers = AppContext.BaseDirectory;
        var settings = ServerSettings();
        var elsewherePort = FreePort();
        using var elsewhere = StartServer(servers, elsewherePort, settings);
        try
        {
            using var http = new HttpClient();
            await Answering(http, elsewherePort);
            var port = FreePort();
            using var other = Answer(port);

            await using var host = new HostServer(servers, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
                http, port, settings);
            await Assert.ThrowsAsync<IOException>(() => host.StartAsync(CancellationToken.None));

            Assert.False(elsewhere.HasExited);
            (await http.GetAsync($"http://127.0.0.1:{elsewherePort}/api/health")).EnsureSuccessStatusCode();
        }
        finally
        {
            if (!elsewhere.HasExited) elsewhere.Kill();
        }
    }

    [Fact]
    public void Only_this_apps_server_holding_its_port_is_taken_for_a_leftover()
    {
        const string server = "/Applications/Uncloud.app/Contents/MacOS/Homebase.Server";
        HostServer.RunningProcess[] running =
        [
            new(101, server),
            // The same, on another port.
            new(102, server),
            // The same program somewhere else: another copy of the app.
            new(103, "/Users/ada/Downloads/Uncloud.app/Contents/MacOS/Homebase.Server"),
            // Not as the app starts it.
            new(104, server + " --urls http://127.0.0.1:5210"),
            new(105, "/bin/sh " + server),
            new(106, server + "2"),
            // Not a server at all.
            new(107, "/usr/bin/python3 -m http.server 5210"),
            // This app itself, whatever it is called.
            new(Environment.ProcessId, server)
        ];
        HashSet<int> listening = [101, 103, 104, 105, 106, 107, Environment.ProcessId];

        Assert.Equal([101], HostServer.Leftovers(running, listening, server));
    }

    [Fact]
    public async Task The_server_stops_when_whoever_started_it_goes()
    {
        // The app holds one end of a pipe and never writes to it; the server reads the other. The
        // app going away, however it goes, is that end closing.
        using var app = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
        using var server = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, app.ClientSafePipeHandle);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _ = Homebase.Server.ParentWatch.StopWhenClosed(new StreamReader(server), () => stopped.TrySetResult());

        // Still there: nothing to do.
        await Task.Delay(300);
        Assert.False(stopped.Task.IsCompleted);

        app.Dispose();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static bool HasLsof => File.Exists("/usr/sbin/lsof") || File.Exists("/usr/bin/lsof");
    private static bool HasPs => File.Exists("/bin/ps") || File.Exists("/usr/bin/ps");

    /// <summary>A server of its own for a test: nothing synced, nothing announced, kept in the test's folder.</summary>
    private Dictionary<string, string> ServerSettings() => new()
    {
        ["Homebase__ConfigDirectory"] = Path.Combine(_temporary, "HostConfig"),
        ["Homebase__Syncthing__Enabled"] = "false",
        ["Homebase__Announce"] = "false"
    };

    /// <summary>The server this test run built, copied to <paramref name="directory"/> the way the app carries it.</summary>
    private static void CopyServer(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(directory, Path.GetRelativePath(AppContext.BaseDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    private static Process StartServer(string directory, int port, Dictionary<string, string> settings)
    {
        var start = new ProcessStartInfo(Path.Combine(directory, "Homebase.Server"))
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.Environment["Homebase__Port"] = port.ToString();
        foreach (var (name, value) in settings) start.Environment[name] = value;
        var process = Process.Start(start)!;
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static async Task Answering(HttpClient http, int port)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                if ((await http.GetAsync($"http://127.0.0.1:{port}/api/health")).IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            await Task.Delay(200);
        }
        throw new TimeoutException($"Nothing answered at port {port}.");
    }

    /// <summary>Something that isn't this app's server, answering at its port.</summary>
    private static System.Net.HttpListener Answer(int port)
    {
        var listener = new System.Net.HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                try { var context = await listener.GetContextAsync(); context.Response.StatusCode = 200; context.Response.Close(); }
                catch (Exception) { return; }
            }
        });
        return listener;
    }

    private static string FakeServer(string directory, string script)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "Homebase.Server");
        File.WriteAllText(path, script.Replace("\r\n", "\n") + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return directory;
    }

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>An Uncloud that answers everything the same way.</summary>
    private sealed class SameAnswer(HttpStatusCode status, string detail) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = JsonContent.Create(new { detail }) });
    }

    /// <summary>A connection that fails the first <paramref name="times"/> times, then a host that hands out a ticket.</summary>
    private sealed class Drops(Func<Exception> failure, int times) : HttpMessageHandler
    {
        public int Sent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            ++Sent <= times
                ? Task.FromException<HttpResponseMessage>(failure())
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PairingTicket("ticket", "secret", DateTimeOffset.UtcNow.AddMinutes(10)))
                });
    }

    public void Dispose()
    {
        try { Directory.Delete(_temporary, true); } catch (IOException) { }
    }
}
