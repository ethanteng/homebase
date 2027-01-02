using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Homebase.Core;
using Microsoft.Extensions.Logging;

namespace Uncloud.Desktop;

/// <summary>
/// The menu-bar app. Everything it does goes through <see cref="DesktopController"/>; this only
/// keeps the menu honest about how things stand and opens the setup window when there's no
/// setup yet.
/// </summary>
public sealed class App : Application
{
    internal static DesktopPaths Paths { get; set; } = DesktopPaths.ForThisUser();
    internal static string ServerDirectory { get; set; } = AppContext.BaseDirectory;
    internal static string? StartupLink { get; set; }

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    // One menu for the app's whole life, whose items change. On macOS the menu-bar item is bound
    // to the first menu it's given, and handing it another one throws — which, at startup, is a
    // crash before anything appears.
    private readonly NativeMenu _menu = new();
    private DesktopController _controller = null!;
    private ILoggerFactory _loggers = null!;
    private ILogger _logger = null!;
    private TrayIcon _tray = null!;
    private WindowIcon _plainIcon = null!;
    // The same cloud with a dot on it: there's an update, and the menu says which.
    private WindowIcon _updateIcon = null!;
    private string? _shownMenu;
    private SetupWindow? _setup;
    private string _status = "Starting…";
    private bool _paused;
    // Until it has, the setup window may still be on its way, and nothing else should open first.
    private bool _started;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Default;
        Name = "Uncloud";
    }

    public override void OnFrameworkInitializationCompleted()
    {
        _loggers = LoggerFactory.Create(builder => builder.AddProvider(new FileLoggerProvider(Paths.Log)));
        _logger = _loggers.CreateLogger("Uncloud.App");
        // A menu-bar app that quits over one failed click leaves people with nothing to click. What
        // went wrong goes in the log, and the app carries on.
        Dispatcher.UIThread.UnhandledException += (_, unhandled) =>
        {
            _logger.LogCritical(unhandled.Exception, "Unhandled error");
            unhandled.Handled = true;
        };
        _controller = new DesktopController(Paths, ServerDirectory, _loggers, _http,
            updates: new UpdateCheck(_http, SetupWindow.VersionNumber, RuntimeInformation.OSArchitecture));

        _plainIcon = Asset("tray.png");
        _updateIcon = Asset("tray-update.png");
        _tray = new TrayIcon
        {
            Icon = _plainIcon,
            ToolTipText = "Uncloud",
            IsVisible = true,
            Menu = _menu
        };
        // Black on transparent, so macOS tints it to suit a light or dark menu bar.
        MacOSProperties.SetIsTemplateIcon(_tray, true);
        TrayIcon.SetIcons(this, [_tray]);

        // A pairing link clicked in Uncloud's web page opens here, already filled in.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            activatable.Activated += (_, activation) =>
            {
                if (activation is ProtocolActivatedEventArgs { Kind: ActivationKind.OpenUri } opened)
                    Dispatcher.UIThread.Post(() => ShowSetup(opened.Uri.ToString()));
            };

        RebuildMenu();
        // Once the app is running, so anything that goes wrong starting reaches the log above.
        Dispatcher.UIThread.Post(async () => await StartAsync());
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += async (_, _) =>
        {
            await RefreshAsync();
            await CheckForUpdateAsync();
        };
        timer.Start();
        base.OnFrameworkInitializationCompleted();
    }

    private async Task StartAsync()
    {
        try
        {
            await _controller.StartAsync(CancellationToken.None);
        }
        catch (Exception error)
        {
            _logger.LogError(error, "Uncloud couldn’t start");
            _status = error.Message;
        }
        if (_controller.Settings.Mode is DesktopMode.Unset || StartupLink is not null) ShowSetup(StartupLink);
        // A host still running as whoever is signed in here is asked once, after an update, whether
        // to keep everyone's files private. After that the menu offers it.
        else if (_controller.CanKeepPrivate && !_controller.Settings.AskedToKeepPrivate)
        {
            _controller.AskedToKeepPrivate();
            ShowSetup(null, SetupStart.KeepPrivate);
        }
        // The app was updated, and Uncloud itself — which runs from a copy only an administrator can
        // change — waits for a password to follow it.
        else if (_controller.RunsInOwnAccount && _controller.NeedsUpdate)
            ShowSetup(null, SetupStart.Update);
        _started = true;
        await RefreshAsync();
    }

    /// <summary>
    /// Says once, in a window, that there's a newer Uncloud to download, and in the menu from then on
    /// until it's installed. Opening the window records that, including when it was opened from the
    /// menu. Never over the setup window, which may be in the middle of something: it waits until
    /// that's closed. Left open until a later version is out, the window offers that one instead.
    /// </summary>
    private async Task CheckForUpdateAsync()
    {
        await _controller.CheckForUpdateAsync(CancellationToken.None);
        if (_started && _setup is null && _controller.ShouldAnnounceUpdate)
            ShowSetup(null, SetupStart.NewVersion);
        _setup?.RefreshNewVersion();
        RebuildMenu();
    }

    private async Task RefreshAsync()
    {
        try
        {
            switch (_controller.Settings.Mode)
            {
                case DesktopMode.Computer:
                    var status = await _controller.StatusAsync(CancellationToken.None);
                    _status = status.Summary;
                    _paused = status.Summary == "Paused";
                    break;
                case DesktopMode.Host:
                    await _controller.KeepServerRunningAsync(CancellationToken.None);
                    _status = await _controller.HostStatusAsync(CancellationToken.None);
                    await _controller.CheckPowerAsync(CancellationToken.None);
                    break;
                default:
                    _status = "Not set up yet";
                    break;
            }
        }
        catch (Exception error)
        {
            _logger.LogWarning(error, "Couldn’t check how syncing is going");
            _status = error.Message;
        }
        RebuildMenu();
    }

    private static WindowIcon Asset(string name) => new(AssetLoader.Open(new Uri($"avares://Uncloud/Assets/{name}")));

    private void RebuildMenu()
    {
        // A newer Uncloud to download, or one downloaded that Uncloud itself still waits for a password to follow.
        var icon = _controller.AvailableUpdate is not null || _controller.RunsInOwnAccount && _controller.NeedsUpdate
            ? _updateIcon : _plainIcon;
        if (_tray.Icon != icon) _tray.Icon = icon;

        var menu = new List<NativeMenuItemBase>();
        menu.Add(new NativeMenuItem(_status) { IsEnabled = false });
        // Whatever could stop the host staying on for everybody, said where the person looking after
        // it looks. What Keep This Mac Awake puts right is put right from the item below.
        if (_controller.Settings.Mode is DesktopMode.Host)
            foreach (var finding in _controller.PowerFindings)
                menu.Add(new NativeMenuItem("⚠︎ " + finding.Title) { IsEnabled = false });
        // Not while another window is open: choosing this would close that one, including Finish
        // updating, which doesn't come back until the next time the app opens. And not before
        // start-up has decided whether a window is coming.
        if (_started && _setup is null && _controller.AvailableUpdate is { } update)
            menu.Add(Item($"Uncloud {update.Version} Is Available…", () => ShowSetup(null, SetupStart.NewVersion)));
        menu.Add(new NativeMenuItemSeparator());
        var settings = _controller.Settings;
        switch (settings.Mode)
        {
            case DesktopMode.Computer:
                if (settings.AccountName is { } account)
                    menu.Add(new NativeMenuItem($"Signed in as {account}") { IsEnabled = false });
                menu.Add(Item("Open Uncloud Folder", () => Open(Paths.Files)));
                // Handlers read how things stand when clicked: an item that didn't change stays in
                // the menu, however long ago it was made.
                if (settings.Address is not null)
                    menu.Add(Item("Open Uncloud in Browser", () => Open(_controller.Settings.Address ?? "")));
                menu.Add(new NativeMenuItemSeparator());
                menu.Add(Item(_paused ? "Resume Syncing" : "Pause Syncing",
                    () => Guard(() => _controller.PauseAsync(!_paused, CancellationToken.None))));
                menu.Add(Item("Disconnect This Computer…", () => ShowSetup(null, SetupStart.Disconnect)));
                break;
            case DesktopMode.Host when _controller.RunsInOwnAccount:
                // Said, ticked, where people look for it: whether anybody signed in here can look
                // through everybody's files.
                menu.Add(new NativeMenuItem("Everyone’s Files Are Private")
                {
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = true,
                    IsEnabled = false
                });
                menu.Add(Item("Open Uncloud", () => Open(DesktopController.HostAddress.ToString())));
                // Its settings are its own account's, so they're changed where everybody else
                // changes them, in Settings.
                menu.Add(Item("Access From Anywhere…", () => Open(new Uri(DesktopController.HostAddress, "/?settings").ToString())));
                menu.Add(Item("Use Another Folder…", () => ShowSetup(null, SetupStart.UseAnotherFolder)));
                // The Uncloud that's running has to be one that knows of drives.
                menu.Add(Item("Add a Drive…", () => ShowSetup(null, _controller.NeedsUpdate ? SetupStart.Update : SetupStart.AddDrive)));
                // Ticked while it does; either way, changing it asks for an administrator's password.
                var awake = new NativeMenuItem("Keep This Mac Awake")
                {
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = _controller.KeepsAwake
                };
                awake.Click += (_, _) => ShowSetup(null, SetupStart.KeepAwake);
                menu.Add(awake);
                if (_controller.NeedsUpdate)
                    menu.Add(Item("Update Uncloud…", () => ShowSetup(null, SetupStart.Update)));
                menu.Add(new NativeMenuItemSeparator());
                menu.Add(Item("Turn Off Uncloud on This Mac…", () => ShowSetup(null, SetupStart.TurnOff)));
                break;
            case DesktopMode.Host:
                menu.Add(Item("Open Uncloud", () => Open(_controller.Server?.Address.ToString() ?? DesktopController.HostAddress.ToString())));
                if (_controller.CanKeepPrivate)
                {
                    // Not ticked until it's done: Uncloud still runs as whoever is signed in here.
                    var keep = new NativeMenuItem("Keep Everyone’s Files Private…")
                    {
                        ToggleType = MenuItemToggleType.CheckBox,
                        IsChecked = false
                    };
                    keep.Click += (_, _) => ShowSetup(null, SetupStart.KeepPrivate);
                    menu.Add(keep);
                }
                var reach = new NativeMenuItem("Access From Anywhere")
                {
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = _controller.ReachFromAnywhere
                };
                reach.Click += async (_, _) => await Guard(() =>
                    _controller.SetReachFromAnywhereAsync(!_controller.ReachFromAnywhere, CancellationToken.None));
                menu.Add(reach);
                if (_controller.Server is not { IsRunning: true })
                    menu.Add(Item("Start Uncloud Again", () => Guard(() => _controller.RestartServerAsync(CancellationToken.None))));
                break;
            default:
                menu.Add(Item("Set Up Uncloud…", () => ShowSetup(null)));
                break;
        }
        menu.Add(new NativeMenuItemSeparator());
        var login = LoginItem.ForThisUser(Environment.ProcessPath ?? "Uncloud");
        if (OperatingSystem.IsMacOS())
        {
            var atLogin = new NativeMenuItem("Open at Login") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = login.IsEnabled };
            atLogin.Click += (_, _) => { login.Set(!login.IsEnabled); RebuildMenu(); };
            menu.Add(atLogin);
        }
        // Uncloud itself carries on without the menu when it runs in an account of its own.
        menu.Add(Item(_controller.RunsInOwnAccount ? "Quit Uncloud Menu" : "Quit Uncloud", Quit));

        // Only when something changed: the status is checked every few seconds, and replacing the
        // items each time would redraw a menu somebody might have open.
        var shown = string.Join('\n', menu.Select(item => item is NativeMenuItem { Header: var header } entry
            ? $"{header}|{entry.IsChecked}|{entry.IsEnabled}"
            : "—"));
        if (shown == _shownMenu) return;
        _shownMenu = shown;
        _menu.Items.Clear();
        foreach (var item in menu) _menu.Items.Add(item);
    }

    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error)
        {
            _logger.LogWarning(error, "A menu action failed");
            _status = error.Message;
        }
        await RefreshAsync();
    }

    private void ShowSetup(string? link, SetupStart start = SetupStart.Next)
    {
        _setup?.Close();
        _setup = new SetupWindow(_controller, link, start);
        _setup.Closed += async (_, _) =>
        {
            _setup = null;
            await RefreshAsync();
        };
        _setup.Show();
        _setup.Activate();
        // Now, rather than at the next refresh: what the menu offers depends on whether a window is open.
        RebuildMenu();
    }

    private static NativeMenuItem Item(string header, Action action)
    {
        var item = new NativeMenuItem(header);
        item.Click += (_, _) => action();
        return item;
    }

    private static NativeMenuItem Item(string header, Func<Task> action)
    {
        var item = new NativeMenuItem(header);
        item.Click += async (_, _) => await action();
        return item;
    }

    internal static void Open(string target)
    {
        try
        {
            if (Directory.Exists(target) || target.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// <summary>Shows a file in Finder.</summary>
    internal static void Reveal(string file) => Run("-R", file);

    /// <summary>Opens macOS's list of what may use everything on this Mac, drives included.</summary>
    internal static void OpenFullDiskAccess() => Run("x-apple.systempreferences:com.apple.preference.security?Privacy_AllFiles");

    private static void Run(params string[] what)
    {
        if (!OperatingSystem.IsMacOS()) return;
        try { Process.Start("/usr/bin/open", what).Dispose(); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private async void Quit()
    {
        _tray.IsVisible = false;
        try { await _controller.DisposeAsync(); }
        catch (Exception error) { _logger.LogWarning(error, "Couldn’t stop everything cleanly"); }
        _loggers.Dispose();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }
}
