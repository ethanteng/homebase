using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Uncloud.Desktop;

namespace Homebase.Tests;

/// <summary>
/// The Mac app setting the host up to run Uncloud in an account of its own: what it asks the
/// script to do, how it carries a folder's name there and back intact, and what it does — and
/// doesn't — run itself once the service is there. The script itself needs an administrator, so
/// it is run for real in CI rather than here.
/// </summary>
public sealed class HostInstallTests : IAsyncDisposable
{
    private readonly string _temporary = Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"));
    private readonly DesktopPaths _paths;
    private readonly string _hostConfig;
    private readonly FakeInstall _install = new();
    private readonly InstallCodeCheck _codes = new();
    private readonly List<DesktopController> _controllers = [];

    public HostInstallTests()
    {
        Directory.CreateDirectory(_temporary);
        _paths = new DesktopPaths(Path.Combine(_temporary, "AppData"), Path.Combine(_temporary, "Home", "Uncloud"));
        _hostConfig = Path.Combine(_temporary, "Homebase");
    }

    private DesktopController Controller(Func<Homebase.Core.PowerState?>? power = null)
    {
        var controller = new DesktopController(_paths, Path.Combine(_temporary, "no-server-here"),
            NullLoggerFactory.Instance, new HttpClient(_codes, disposeHandler: false), _install, _hostConfig, power ?? (() => null));
        _controllers.Add(controller);
        return controller;
    }

    // Everything a folder's name might hold that means something to a shell or to AppleScript.
    private const string Awkward = "/Volumes/Ada’s \"Drive\"/it's \\ $HOME `here` & <there> 写真";

    [Fact]
    public async Task A_folder_name_reaches_the_script_exactly_as_it_was_chosen()
    {
        // A stand-in for the script that says back what it was given, one argument a line.
        var script = Path.Combine(_temporary, "says back.sh");
        await File.WriteAllTextAsync(script, "printf '%s\\n' \"$@\"\n");
        var command = HostInstall.ShellCommand(script, "prepare", [("--folder", Awkward)]);

        var said = await RunAsync("/bin/sh", "-c", command);
        Assert.Equal(["prepare", "--folder", Awkward], said.TrimEnd('\n').Split('\n'));

        // And through AppleScript, as the app runs it, minus the administrator.
        if (!OperatingSystem.IsMacOS()) return;
        var apple = HostInstall.AppleScript(command, "Uncloud wants to “check” \\ this")
            .Replace(" with prompt \"Uncloud wants to “check” \\\\ this\" with administrator privileges", "");
        said = await RunAsync("/usr/bin/osascript", "-e", apple);
        Assert.Equal(["prepare", "--folder", Awkward], said.TrimEnd('\n').Split('\n'));
    }

    [Fact]
    public async Task In_Terminal_the_script_gets_the_same_folder_name_and_the_app_hears_how_it_went()
    {
        // Run as Terminal would run it, minus sudo, which needs a person to type a password.
        var script = Path.Combine(_temporary, "says back.sh");
        await File.WriteAllTextAsync(script, "printf '%s\\n' \"$@\"; echo 'and a complaint' >&2; exit \"${EXIT:-0}\"\n");
        var command = HostInstall.ShellCommand(script, "prepare", [("--folder", Awkward)]);
        var result = Path.Combine(_temporary, "result");
        var error = Path.Combine(_temporary, "error");
        var status = Path.Combine(_temporary, "status");
        var decision = Path.Combine(_temporary, "decision");
        var terminal = Path.Combine(_temporary, "Uncloud.command");
        await File.WriteAllTextAsync(terminal, HostInstall.TerminalScript(command, result, error, status, decision)
            .Replace("sudo -v", "true").Replace("sudo -n ", "").Replace("clear\n", ""));

        await RunAsync("/bin/bash", terminal);
        Assert.Equal("0", (await File.ReadAllTextAsync(status)).Trim());
        Assert.Equal(["prepare", "--folder", Awkward], (await File.ReadAllTextAsync(result)).TrimEnd('\n').Split('\n'));
        Assert.Equal("and a complaint", (await File.ReadAllTextAsync(error)).Trim());
        // It went ahead, and said so first, so a cancel arriving now can't pretend it didn't.
        Assert.False(HostInstall.Decide(decision));

        // A failure is told apart, with what the script said.
        File.Delete(status);
        File.Delete(decision);
        await File.WriteAllTextAsync(terminal, "export EXIT=3\n" + await File.ReadAllTextAsync(terminal));
        await RunAsync("/bin/bash", terminal);
        Assert.Equal("3", (await File.ReadAllTextAsync(status)).Trim());
    }

    [Fact]
    public async Task Closing_Terminal_after_the_command_begins_still_reports_its_result()
    {
        var script = Path.Combine(_temporary, "adding.sh");
        await File.WriteAllTextAsync(script, "kill -HUP \"$PPID\"\necho 'drive result'\nexit 77\n");
        var result = Path.Combine(_temporary, "result");
        var status = Path.Combine(_temporary, "status");
        var decision = Path.Combine(_temporary, "decision");
        var terminal = Path.Combine(_temporary, "Uncloud.command");
        await File.WriteAllTextAsync(terminal, HostInstall.TerminalScript(
                HostInstall.ShellCommand(script, "add-drive", []), result,
                Path.Combine(_temporary, "error"), status, decision)
            .Replace("sudo -v", "true").Replace("sudo -n ", "").Replace("clear\n", ""));

        await RunAsync("/bin/bash", terminal);
        Assert.Equal("run", (await File.ReadAllTextAsync(decision)).Trim());
        Assert.Equal("77", (await File.ReadAllTextAsync(status)).Trim());
        Assert.Equal("drive result", (await File.ReadAllTextAsync(result)).Trim());
    }

    [Fact]
    public async Task Cancelling_before_Terminal_begins_means_it_never_does()
    {
        // The app cancelled while Terminal was still waiting for a password. Typing it afterwards
        // changes nothing: the script finds the decision already made, and doesn't run.
        var ran = Path.Combine(_temporary, "ran");
        var script = Path.Combine(_temporary, "would change things.sh");
        await File.WriteAllTextAsync(script, $"touch {HostInstall.Quote(ran)}\n");
        var status = Path.Combine(_temporary, "status");
        var decision = Path.Combine(_temporary, "decision");
        var terminal = Path.Combine(_temporary, "Uncloud.command");
        await File.WriteAllTextAsync(terminal, HostInstall.TerminalScript(
                HostInstall.ShellCommand(script, "install", []), Path.Combine(_temporary, "result"),
                Path.Combine(_temporary, "error"), status, decision)
            .Replace("sudo -v", "true").Replace("sudo -n ", "").Replace("clear\n", ""));

        Assert.True(HostInstall.Decide(decision));
        await RunAsync("/bin/bash", terminal);
        Assert.Equal("cancelled", (await File.ReadAllTextAsync(status)).Trim());
        Assert.False(File.Exists(ran));
    }

    /// <summary>A controller for a new host, its install code already accepted.</summary>
    private async Task<DesktopController> NewHostAsync()
    {
        var controller = Controller();
        Assert.True(await controller.AcceptInstallCodeAsync(InstallCodeCheck.Right, CancellationToken.None));
        return controller;
    }

    [Fact]
    public async Task Each_step_can_ask_for_the_password_in_Terminal_instead()
    {
        var controller = await NewHostAsync();
        await controller.BecomeHostAsync(null, CancellationToken.None, inTerminal: true);
        Assert.True(_install.LastInTerminal);
        await controller.KeepPrivateAsync(null, CancellationToken.None);
        Assert.False(_install.LastInTerminal);
        await controller.PrepareFolderAsync("/Volumes/Big", CancellationToken.None, inTerminal: true);
        Assert.True(_install.LastInTerminal);
        await controller.KeepAwakeAsync(true, CancellationToken.None, inTerminal: true);
        Assert.True(_install.LastInTerminal);
        await controller.TurnOffAsync(CancellationToken.None, inTerminal: true);
        Assert.True(_install.LastInTerminal);
    }

    [Fact]
    public void What_the_script_says_reaches_the_person_and_cancelling_is_not_an_error()
    {
        var failed = HostInstall.Failure(
            "0:301: execution error: “Big” is formatted as ExFAT, which can’t keep files private to one account. (1)\n");
        Assert.IsType<InvalidOperationException>(failed);
        Assert.Equal("“Big” is formatted as ExFAT, which can’t keep files private to one account.", failed.Message);

        Assert.IsType<OperationCanceledException>(HostInstall.Failure("0:301: execution error: User canceled. (-128)"));
        Assert.Equal("Something unexpected", HostInstall.Failure("Something unexpected\n").Message);
    }

    [Fact]
    public async Task The_program_a_service_runs_is_read_from_its_description()
    {
        var plist = Path.Combine(_temporary, "service.plist");
        await File.WriteAllTextAsync(plist, """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key><string>life.uncloud.host</string>
              <key>ProgramArguments</key><array><string>/Applications/Tom &amp; Ada/Uncloud.app/Contents/MacOS/Homebase.Server</string></array>
            </dict>
            </plist>
            """);
        Assert.Equal("/Applications/Tom & Ada/Uncloud.app/Contents/MacOS/Homebase.Server", HostInstall.ValueIn(plist, "ProgramArguments"));
        Assert.Equal("life.uncloud.host", HostInstall.ValueIn(plist, "Label"));
        Assert.Null(HostInstall.ValueIn(plist, "CFBundleVersion"));
        Assert.Null(HostInstall.ValueIn(Path.Combine(_temporary, "missing.plist"), "ProgramArguments"));
    }

    [Fact]
    public void Only_a_copy_in_Applications_sets_the_service_up()
    {
        // Run from the disk image or Downloads, the service would start Uncloud from somewhere gone
        // by tomorrow.
        var install = new HostInstall("/Volumes/Uncloud/Uncloud.app/Contents/MacOS");
        Assert.Equal("/Volumes/Uncloud/Uncloud.app", install.App);
        Assert.False(install.Packaged);
        Assert.NotNull(install.CannotInstall);
        Assert.False(install.IsInstalled);
    }

    [Fact]
    public async Task A_new_host_is_set_up_in_its_own_account_and_the_app_runs_no_server_of_its_own()
    {
        var controller = await NewHostAsync();
        Assert.True(controller.AsksWhereFilesGo);

        await controller.BecomeHostAsync("/Volumes/Big", CancellationToken.None);

        var installed = Assert.Single(_install.Installs);
        Assert.Equal(("/Volumes/Big", (string?)null), installed);
        Assert.Equal(DesktopMode.Host, DesktopSettings.Load(_paths).Mode);
        Assert.True(controller.RunsInOwnAccount);
        Assert.Null(controller.Server);
        Assert.False(controller.ReachFromAnywhere);
        // Its settings aren't this person's to change from out here any more.
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetReachFromAnywhereAsync(true, CancellationToken.None));

        // Opened again, it leaves Uncloud to the service.
        var reopened = Controller();
        await reopened.StartAsync(CancellationToken.None);
        Assert.Null(reopened.Server);
        Assert.True(reopened.RunsInOwnAccount);
        Assert.False(reopened.CanKeepPrivate);
    }

    [Fact]
    public async Task A_host_that_ran_as_its_person_takes_its_settings_with_it()
    {
        WriteAccountDatabase();
        new DesktopSettings { Mode = DesktopMode.Host }.Save(_paths);
        _install.Installed = false;
        var controller = Controller();

        // Its files stay where they are, so nobody is asked where they go.
        Assert.False(controller.AsksWhereFilesGo);
        Assert.True(controller.CanKeepPrivate);

        await controller.KeepPrivateAsync(null, CancellationToken.None);
        Assert.Equal((null, _hostConfig), Assert.Single(_install.Installs));
        Assert.True(controller.RunsInOwnAccount);
        Assert.False(controller.CanKeepPrivate);
    }

    [Fact]
    public async Task Not_typing_the_password_changes_nothing()
    {
        _install.Refusal = new OperationCanceledException();
        var controller = await NewHostAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => controller.BecomeHostAsync(null, CancellationToken.None));
        Assert.Equal(DesktopMode.Unset, DesktopSettings.Load(_paths).Mode);
        Assert.False(controller.RunsInOwnAccount);
    }

    [Fact]
    public async Task A_copy_that_cant_set_the_service_up_says_why_before_asking_for_anything()
    {
        _install.CannotInstall = "Drag Uncloud into your Applications folder first.";
        var controller = Controller();
        Assert.Equal(_install.CannotInstall, controller.CannotSetUpPrivately);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.BecomeHostAsync(null, CancellationToken.None));
        Assert.Equal(_install.CannotInstall, refused.Message);
        Assert.Empty(_install.Installs);
        // Not even the install code: once it's been moved, it's opened again, and the code with it.
        Assert.Empty(_codes.Asked);
    }

    [Fact]
    public async Task A_new_host_waits_for_an_install_code_and_a_wrong_one_changes_nothing()
    {
        var controller = Controller();
        Assert.True(controller.NeedsInstallCode);
        // Asking must not create a database, which would then look like a host that already ran.
        Assert.False(File.Exists(Path.Combine(_hostConfig, "homebase.db")));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.BecomeHostAsync(null, CancellationToken.None));
        Assert.Contains("install code", refused.Message);
        Assert.Empty(_install.Installs);

        // A file put there by hand is not a host that already ran. An empty one is a database SQLite
        // will finish, and setup would move it in and start a new host.
        Directory.CreateDirectory(_hostConfig);
        await File.WriteAllTextAsync(Path.Combine(_hostConfig, "homebase.db"), "");
        Assert.True(controller.NeedsInstallCode);
        File.Delete(Path.Combine(_hostConfig, "homebase.db"));
        WriteDatabase("CREATE TABLE notes (id TEXT)");
        Assert.True(controller.NeedsInstallCode);
        foreach (var leftover in Directory.GetFiles(_hostConfig, "homebase.db*")) File.Delete(leftover);
        WriteDatabase("CREATE TABLE users (id TEXT)");
        Assert.True(controller.NeedsInstallCode);
        foreach (var leftover in Directory.GetFiles(_hostConfig, "homebase.db*")) File.Delete(leftover);

        Assert.False(await controller.AcceptInstallCodeAsync("ZZZZ-ZZZZ-ZZZZ-ZZZZ", CancellationToken.None));
        Assert.False(await controller.AcceptInstallCodeAsync("   ", CancellationToken.None));
        Assert.True(controller.NeedsInstallCode);
        // Only what was typed goes, trimmed; a blank one isn't sent at all.
        Assert.Equal(["ZZZZ-ZZZZ-ZZZZ-ZZZZ"], _codes.Asked);

        Assert.True(await controller.AcceptInstallCodeAsync($" {InstallCodeCheck.Right.ToLowerInvariant()} ", CancellationToken.None));
        Assert.False(controller.NeedsInstallCode);
        await controller.BecomeHostAsync(null, CancellationToken.None);
        Assert.Single(_install.Installs);
        Assert.Equal(DesktopMode.Host, DesktopSettings.Load(_paths).Mode);

        // Accepted for as long as the app is open, not for good.
        _install.Installed = false;
        new DesktopSettings().Save(_paths);
        Assert.True(Controller().NeedsInstallCode);
    }

    [Fact]
    public async Task A_code_that_cant_be_checked_says_so_and_isnt_taken_as_right()
    {
        var controller = Controller();
        _codes.Failure = new HttpRequestException("No route to host");
        var offline = await Assert.ThrowsAsync<InstallCodeException>(() => controller.AcceptInstallCodeAsync(InstallCodeCheck.Right, CancellationToken.None));
        Assert.Contains("internet", offline.Message);

        _codes.Failure = null;
        _codes.Status = HttpStatusCode.ServiceUnavailable;
        await Assert.ThrowsAsync<InstallCodeException>(() => controller.AcceptInstallCodeAsync(InstallCodeCheck.Right, CancellationToken.None));
        _codes.Status = HttpStatusCode.OK;
        _codes.Body = "<html>not the answer</html>";
        await Assert.ThrowsAsync<InstallCodeException>(() => controller.AcceptInstallCodeAsync(InstallCodeCheck.Right, CancellationToken.None));
        Assert.True(controller.NeedsInstallCode);

        // The window going away mid-check stops it, rather than being reported as a problem.
        _codes.Status = null;
        _codes.Body = null;
        using var closed = new CancellationTokenSource();
        await closed.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.AcceptInstallCodeAsync(InstallCodeCheck.Right, closed.Token));
    }

    [Fact]
    public void Only_a_new_host_needs_an_install_code()
    {
        // One that ran as its person, or was turned off with everything kept, was set up once already.
        _install.HasKeptHost = true;
        Assert.False(Controller().NeedsInstallCode);
        _install.HasKeptHost = false;
        WriteAccountDatabase();
        Assert.False(Controller().NeedsInstallCode);
        foreach (var leftover in Directory.GetFiles(_hostConfig, "homebase.db*")) File.Delete(leftover);
        // As the app leaves it: the journal is WAL, and a check must not need to write beside it.
        WriteDatabase("PRAGMA journal_mode=WAL; CREATE TABLE users (id TEXT); INSERT INTO users (id) VALUES ('ada');");
        Assert.False(Controller().NeedsInstallCode);
        foreach (var leftover in Directory.GetFiles(_hostConfig, "homebase.db*")) File.Delete(leftover);
        Assert.True(Controller().NeedsInstallCode);

        // Nor does a build run from source, which sets no host up in an account of its own.
        var fromSource = new DesktopController(_paths, Path.Combine(_temporary, "no-server-here"), NullLoggerFactory.Instance,
            new HttpClient(_codes, disposeHandler: false), new HostInstall(Path.Combine(_temporary, "no-server-here")), _hostConfig, () => null);
        _controllers.Add(fromSource);
        Assert.False(fromSource.NeedsInstallCode);
    }

    [Fact]
    public void The_app_checks_codes_with_uncloud_life_itself()
    {
        Assert.Equal(new Uri("https://www.uncloud.life/api/install-code"), InstallCodes.Endpoint);
    }

    [Fact]
    public async Task An_updated_app_asks_to_bring_Uncloud_itself_up_to_date()
    {
        // Uncloud runs from a copy only an administrator can change, so the app being updated
        // doesn't reach it until somebody here gives the password.
        new DesktopSettings { Mode = DesktopMode.Host }.Save(_paths);
        _install.Installed = true;
        _install.Version = "v2";
        _install.InstalledVersion = "v2";
        var controller = Controller();
        Assert.False(controller.NeedsUpdate);

        _install.InstalledVersion = "v1";
        Assert.True(controller.NeedsUpdate);
        Assert.Contains("Update Uncloud", await controller.HostStatusAsync(CancellationToken.None));

        // So does a copy that has gone missing.
        _install.InstalledVersion = "v2";
        _install.InstalledServer = Path.Combine(_temporary, "Server", "Homebase.Server");
        Assert.True(controller.NeedsUpdate);
        Assert.Contains("Update Uncloud", await controller.HostStatusAsync(CancellationToken.None));

        await controller.KeepPrivateAsync(null, CancellationToken.None);
        Assert.Single(_install.Installs);
    }

    [Fact]
    public void A_host_turned_off_with_everything_kept_is_picked_up_rather_than_asked_about_again()
    {
        // Its files and settings are still there, locked to Uncloud's account. Asking where files go
        // would hand over a folder that is never used, while the old one carried on.
        _install.HasKeptHost = true;
        var controller = Controller();
        Assert.True(controller.HasKeptHost);
        Assert.False(controller.AsksWhereFilesGo);
    }

    [Fact]
    public async Task Turning_it_off_forgets_this_Mac_was_the_host()
    {
        new DesktopSettings { Mode = DesktopMode.Host }.Save(_paths);
        _install.Installed = true;
        var controller = Controller();

        await controller.TurnOffAsync(CancellationToken.None);
        Assert.Equal(1, _install.Uninstalls);
        Assert.Equal(DesktopMode.Unset, DesktopSettings.Load(_paths).Mode);
    }

    [Fact]
    public async Task A_new_host_kept_awake_is_never_asked_about_it_again()
    {
        var controller = await NewHostAsync();
        Assert.True(controller.OffersToKeepAwake);

        await controller.BecomeHostAsync(null, CancellationToken.None, awake: true);

        Assert.Equal(true, Assert.Single(_install.AwakeAsked));
        Assert.True(controller.KeepsAwake);
        Assert.False(controller.OffersToKeepAwake);
        Assert.True(DesktopSettings.Load(_paths).AskedToKeepAwake);
    }

    [Fact]
    public async Task A_host_from_before_is_offered_it_once_and_a_no_is_remembered()
    {
        // Set up before Uncloud could keep a Mac awake. The next update asks, because the password
        // is being asked for anyway.
        new DesktopSettings { Mode = DesktopMode.Host }.Save(_paths);
        _install.Installed = true;
        var controller = Controller();
        Assert.True(controller.OffersToKeepAwake);
        Assert.False(controller.KeepsAwake);

        // An update that wasn't asked about it leaves the Mac as it is, and still offers next time.
        await controller.KeepPrivateAsync(null, CancellationToken.None);
        Assert.Null(_install.AwakeAsked[^1]);
        Assert.True(controller.OffersToKeepAwake);

        // Unticked: it stays as it was, and isn't offered again on the next update.
        await controller.KeepPrivateAsync(null, CancellationToken.None, awake: false);
        Assert.Equal(false, _install.AwakeAsked[^1]);
        Assert.False(controller.KeepsAwake);
        Assert.False(Controller().OffersToKeepAwake);
    }

    [Fact]
    public async Task The_menu_keeps_it_awake_and_lets_it_sleep_again()
    {
        new DesktopSettings { Mode = DesktopMode.Host }.Save(_paths);
        _install.Installed = true;
        var controller = Controller();

        await controller.KeepAwakeAsync(true, CancellationToken.None);
        Assert.True(controller.KeepsAwake);
        Assert.False(controller.OffersToKeepAwake);

        await controller.KeepAwakeAsync(false, CancellationToken.None);
        Assert.False(controller.KeepsAwake);
        // Said no to, from the menu: not offered again on updating.
        Assert.False(controller.OffersToKeepAwake);
    }

    [Fact]
    public async Task Only_a_host_in_its_own_account_is_kept_awake()
    {
        // One that runs as the person signed in here has nothing set up for it to run as.
        new DesktopSettings { Mode = DesktopMode.Host }.Save(_paths);
        _install.Installed = false;
        var controller = Controller();

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.KeepAwakeAsync(true, CancellationToken.None));
        Assert.False(_install.KeepsAwake);
    }

    [Fact]
    public async Task Turning_it_off_lets_the_Mac_sleep_again()
    {
        new DesktopSettings { Mode = DesktopMode.Host, AskedToKeepAwake = true }.Save(_paths);
        _install.Installed = true;
        _install.KeepsAwake = true;
        var controller = Controller();
        Assert.True(controller.KeepsAwake);

        await controller.TurnOffAsync(CancellationToken.None);

        Assert.False(controller.KeepsAwake);
        // Turned on again, it is asked afresh.
        Assert.True(controller.OffersToKeepAwake);
    }

    [Fact]
    public void The_script_is_told_to_keep_the_Mac_awake_only_when_somebody_chose()
    {
        Assert.Contains(("--awake", "on"), HostInstall.InstallOptions("/Applications/Uncloud.app", "ada", null, null, true));
        Assert.Contains(("--awake", "off"), HostInstall.InstallOptions("/Applications/Uncloud.app", "ada", null, null, false));
        Assert.DoesNotContain(HostInstall.InstallOptions("/Applications/Uncloud.app", "ada", "/Volumes/Big", null, null),
            option => option.Flag == "--awake");
    }

    [Theory]
    [InlineData("/Volumes/The Honeypot", "/Volumes/The Honeypot")]
    [InlineData("/Volumes/The Honeypot/Uncloud/Films", "/Volumes/The Honeypot")]
    [InlineData("/Volumes/", null)]
    [InlineData("/Volumes", null)]
    [InlineData("/VolumesOther/Big", null)]
    [InlineData("/Users/Shared/Uncloud", null)]
    public void What_is_on_a_drive_is_told_from_what_is_on_the_Mac(string folder, string? drive) =>
        Assert.Equal(drive, HostInstall.OnDrive(folder));

    [Fact]
    public void An_option_can_be_one_that_says_nothing_more() =>
        Assert.Equal("/bin/bash '/a b.sh' add-drive --folder '/Volumes/The Honeypot' --restart",
            HostInstall.ShellCommand("/a b.sh", "add-drive", [("--folder", "/Volumes/The Honeypot"), ("--restart", null)]));

    [Theory]
    [InlineData("Operation not permitted", "no-drive", false)]
    // The drive is there to be looked at, and only something about it isn't: the script says what.
    [InlineData("Permission denied", "0", true)]
    [InlineData("", "0", true)]
    public async Task Terminal_stops_before_the_password_when_macOS_keeps_it_from_the_drive(string complaint, string outcome, bool runs)
    {
        // An ls that says what macOS would, and what it was asked to look at.
        var tools = Directory.CreateDirectory(Path.Combine(_temporary, "tools")).FullName;
        var looked = Path.Combine(_temporary, "looked");
        await File.WriteAllTextAsync(Path.Combine(tools, "ls"),
            $"#!/bin/bash\nprintf '%s' \"$1\" >{HostInstall.Quote(looked)}\n"
            + (complaint.Length > 0 ? $"echo \"ls: $1: {complaint}\" >&2; exit 1\n" : "echo 'Operation not permitted.txt'\n"));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path.Combine(tools, "ls"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var asked = Path.Combine(_temporary, "asked");
        var ran = Path.Combine(_temporary, "ran");
        var status = Path.Combine(_temporary, "status");
        var terminal = Path.Combine(_temporary, "Uncloud.command");
        await File.WriteAllTextAsync(terminal, $"PATH={HostInstall.Quote(tools)}:$PATH\n" + HostInstall.TerminalScript(
                "touch " + HostInstall.Quote(ran), Path.Combine(_temporary, "result"), Path.Combine(_temporary, "error"),
                status, Path.Combine(_temporary, "decision"), drive: Awkward)
            .Replace("sudo -v", "touch " + HostInstall.Quote(asked)).Replace("sudo -n ", "").Replace("clear\n", ""));

        await RunAsync("/bin/bash", terminal);

        Assert.Equal(Awkward, await File.ReadAllTextAsync(looked));
        Assert.Equal(outcome, (await File.ReadAllTextAsync(status)).Trim());
        Assert.Equal(runs, File.Exists(asked));
        Assert.Equal(runs, File.Exists(ran));
    }

    [Fact]
    public async Task Terminal_says_what_the_password_is_for()
    {
        var terminal = Path.Combine(_temporary, "Uncloud.command");
        await File.WriteAllTextAsync(terminal, HostInstall.TerminalScript(
                "true", Path.Combine(_temporary, "result"), Path.Combine(_temporary, "error"),
                Path.Combine(_temporary, "status"), Path.Combine(_temporary, "decision"),
                "Uncloud wants to keep this Mac awake, so everyone’s “files” can't be $LOST.")
            .Replace("sudo -v", "true").Replace("sudo -n ", "").Replace("clear\n", ""));

        var output = await RunAsync("/bin/bash", terminal);

        Assert.StartsWith("Uncloud wants to keep this Mac awake, so everyone’s “files” can't be $LOST. It needs an administrator’s password.\n", output);
    }

    [Fact]
    public async Task The_menu_says_what_could_stop_the_host_and_looks_again_once_that_changes()
    {
        // A desktop as it comes: it would go to sleep after ten minutes.
        var asleep = new Homebase.Core.PowerState(10, false, false, false, false, true, true, []);
        var reads = 0;
        new DesktopSettings { Mode = DesktopMode.Host }.Save(_paths);
        _install.Installed = true;
        var controller = Controller(() => { reads++; return asleep; });

        await controller.CheckPowerAsync(CancellationToken.None);
        var sleeps = Assert.Single(controller.PowerFindings);
        Assert.Equal("sleeps", sleeps.Code);
        Assert.True(sleeps.InMenu);

        // Asked every few seconds by the menu, it reads the Mac again only now and then.
        await controller.CheckPowerAsync(CancellationToken.None);
        Assert.Equal(1, reads);

        // Kept awake from here, it looks again straight away, and there's nothing left to say.
        await controller.KeepAwakeAsync(true, CancellationToken.None);
        await controller.CheckPowerAsync(CancellationToken.None);
        Assert.Equal(2, reads);
        Assert.Empty(controller.PowerFindings);
    }

    [Fact]
    public async Task FileVault_is_left_to_Settings_rather_than_said_in_the_menu_for_good()
    {
        // On for most Macs, and nothing to put right: a line that never went away would stop being read.
        var locked = new Homebase.Core.PowerState(10, false, false, false, true, true, false, []);
        new DesktopSettings { Mode = DesktopMode.Host }.Save(_paths);
        _install.Installed = true;
        var controller = Controller(() => locked);

        await controller.CheckPowerAsync(CancellationToken.None);

        Assert.Equal(["sleeps", "no_autorestart"], controller.PowerFindings.Select(finding => finding.Code));
        Assert.Contains("filevault", Homebase.Core.HostPower.Findings(locked, false, true).Select(finding => finding.Code));
    }

    [Fact]
    public async Task Only_the_host_is_told_about_staying_on()
    {
        // Somebody's own laptop needn't stay on for anybody.
        var laptop = new Homebase.Core.PowerState(10, false, true, true, false, false, null, []);
        var controller = Controller(() => laptop);

        await controller.CheckPowerAsync(CancellationToken.None);
        Assert.Empty(controller.PowerFindings);
        // Though setting it up as the host is told it's a laptop, to say what keeping it awake can't do.
        Assert.True(controller.Power?.HasBattery);
    }

    /// <summary>A database with an account in it, as a host that ran as this person would have.</summary>
    private void WriteAccountDatabase() => WriteDatabase("CREATE TABLE users (id TEXT); INSERT INTO users (id) VALUES ('ada');");

    private void WriteDatabase(string sql)
    {
        Directory.CreateDirectory(_hostConfig);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={Path.Combine(_hostConfig, "homebase.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static async Task<string> RunAsync(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, error);
        return output;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var controller in _controllers) await controller.DisposeAsync();
        try { Directory.Delete(_temporary, true); } catch (IOException) { }
    }

    /// <summary>
    /// uncloud.life as the app checks install codes with it: one code is right and the rest wrong,
    /// unless it's told to fail. Anything else goes where it was sent.
    /// </summary>
    private sealed class InstallCodeCheck() : DelegatingHandler(new HttpClientHandler())
    {
        public const string Right = "K7QM-3XPD-9TWA-HF2R";
        public List<string> Asked { get; } = [];
        public Exception? Failure { get; set; }
        public HttpStatusCode? Status { get; set; }
        public string? Body { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri != InstallCodes.Endpoint) return await base.SendAsync(request, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Post, request.Method);
            if (Failure is not null) throw Failure;
            var code = (await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken)).GetProperty("code").GetString()!;
            Asked.Add(code);
            if (Body is not null) return new HttpResponseMessage(Status ?? HttpStatusCode.OK) { Content = new StringContent(Body) };
            if (Status is { } status) return new HttpResponseMessage(status);
            var right = string.Equals(code, Right, StringComparison.OrdinalIgnoreCase);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { valid = right }) };
        }
    }

    private sealed class FakeInstall : IHostInstall
    {
        public bool Packaged => true;
        public string? CannotInstall { get; set; }
        public bool Installed { get; set; }
        public bool IsInstalled => Installed;
        public bool HasKeptHost { get; set; }
        public string? InstalledServer { get; set; }
        public string? InstalledVersion { get; set; }
        public string? Version { get; set; }
        // Somewhere nothing is listening, rather than the real one on a Mac that is a host.
        public string BridgeSocket { get; } = Path.Combine(Path.GetTempPath(), "uc-" + Guid.NewGuid().ToString("N")[..8], "b.sock");
        public IReadOnlyList<string> Private { get; } = [];
        public Exception? Refusal { get; set; }
        public bool LastInTerminal { get; private set; }
        public List<(string? Root, string? Legacy)> Installs { get; } = [];
        /// <summary>What each install was told about keeping the Mac awake, in order.</summary>
        public List<bool?> AwakeAsked { get; } = [];
        public int Uninstalls { get; private set; }
        public bool KeepsAwake { get; set; }

        public Task InstallAsync(string? root, string? legacyConfig, CancellationToken cancellationToken, bool inTerminal = false,
            bool? awake = null)
        {
            LastInTerminal = inTerminal;
            if (Refusal is not null) throw Refusal;
            Installs.Add((root, legacyConfig));
            AwakeAsked.Add(awake);
            if (awake is { } keep) KeepsAwake = keep;
            Installed = true;
            return Task.CompletedTask;
        }

        public Task KeepAwakeAsync(bool awake, CancellationToken cancellationToken, bool inTerminal = false)
        {
            LastInTerminal = inTerminal;
            if (Refusal is not null) throw Refusal;
            KeepsAwake = awake;
            return Task.CompletedTask;
        }

        public Task AddDriveAsync(string drive, CancellationToken cancellationToken, bool restart = false) => Task.CompletedTask;

        public Task<string> PrepareAsync(string folder, CancellationToken cancellationToken, bool inTerminal = false)
        {
            LastInTerminal = inTerminal;
            return Task.FromResult(Path.Combine(folder, "Uncloud"));
        }

        public Task UninstallAsync(CancellationToken cancellationToken, bool inTerminal = false)
        {
            LastInTerminal = inTerminal;
            Uninstalls++;
            Installed = false;
            KeepsAwake = false;
            return Task.CompletedTask;
        }
    }
}
