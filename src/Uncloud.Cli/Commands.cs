using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using Homebase.Core;
using Homebase.Core.Sync;
using Microsoft.Extensions.Logging;
using QRCoder;
using Uncloud.Desktop;

namespace Uncloud.Cli;

/// <summary>
/// The commands. <c>run</c> is the service: it holds the lock and this computer's Syncthing for as long as it's up.
/// <c>connect</c> and <c>disconnect</c> do their work while it's stopped, holding the lock themselves. <c>status</c>,
/// <c>pause</c> and <c>resume</c> need no lock: they ask the Syncthing it runs, over loopback, with that Syncthing's own key.
/// </summary>
internal sealed class Commands(
    DesktopPaths paths, string program, string? version, HttpClient http, ILoggerFactory loggers,
    IBackgroundService service, TextWriter output, TextWriter errors)
{
    public const int Fine = 0;
    public const int Failed = 1;
    public const int Misused = 2;
    /// <summary>What <c>status</c> ends with on a computer that isn't connected, for scripts/linux/install.sh to go by.</summary>
    public const int NotConnected = 3;

    public const string Installer = "curl -fsSL https://www.uncloud.life/linux.sh | sh";

    private const string Help = """
        Keeps ~/Uncloud on this computer in step with your Uncloud.

          uncloud connect ADDRESS   Connect to the Uncloud at this address
          uncloud status            How syncing is going
          uncloud pause             Stop syncing for now
          uncloud resume            Start syncing again
          uncloud disconnect        Stop syncing for good. Files in ~/Uncloud stay
          uncloud version           Which version this is
          uncloud run               Sync until stopped, where there's no systemd to do it

        Options for connect:
          --code CODE               Use a pairing code from Computers, instead of approving
          --name NAME               What to call this computer in Uncloud
        """;

    /// <summary>How often the host is asked whether somebody has approved this computer.</summary>
    internal TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How often the service looks at how things stand, which is also what sets up folders synced later. As the Mac app does.</summary>
    internal TimeSpan Look { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Whether to draw a QR code: only for somebody looking.</summary>
    internal bool Draws { get; init; } = !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("TERM") is not (null or "" or "dumb");

    private readonly ILogger _logger = loggers.CreateLogger("Uncloud");

    private string? Number => version?.Split(' ')[0];

    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        try
        {
            switch (args)
            {
                case ["connect", .. var rest]: return await ConnectAsync(rest, cancellationToken);
                case ["status"]: return await StatusAsync(cancellationToken);
                case ["pause"]: return await PauseAsync(true, cancellationToken);
                case ["resume"]: return await PauseAsync(false, cancellationToken);
                case ["disconnect"]: return await DisconnectAsync(cancellationToken);
                case ["run"]: return await KeepRunningAsync(cancellationToken);
                case ["version" or "--version"]:
                    output.WriteLine($"Uncloud {version ?? "(built from source)"}");
                    return Fine;
                case ["self-test"]: return await SelfTestAsync(cancellationToken);
                case [] or ["help" or "--help" or "-h"]:
                    output.WriteLine(Help);
                    return Fine;
                default:
                    errors.WriteLine($"Uncloud has no command “{string.Join(' ', args)}”. Run uncloud help to see what it has.");
                    return Misused;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            errors.WriteLine("Stopped.");
            return Failed;
        }
        catch (Exception error) when (error is PairingException or LibraryException or InvalidOperationException
            or HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _logger.LogError(error, "uncloud {Command} failed", args[0]);
            errors.WriteLine(error.Message);
            return Failed;
        }
    }

    // --- connect ---

    private async Task<int> ConnectAsync(string[] args, CancellationToken cancellationToken)
    {
        string? typed = null, code = null, name = null;
        for (var at = 0; at < args.Length; at++)
        {
            if (args[at] is "--code" or "--name" && at + 1 < args.Length)
            {
                if (args[at] == "--code") code = args[++at];
                else name = args[++at];
            }
            else if (typed is null && !args[at].StartsWith('-')) typed = args[at];
            else return Misuse();
        }
        if (typed is null) return Misuse();
        Uri address;
        try { address = PairingLink.ParseAddress(typed); }
        catch (FormatException error)
        {
            errors.WriteLine(error.Message);
            return Misused;
        }

        RefuseIfPaired();
        using (Hold())
        {
            RefuseIfPaired();
            PathPolicy.RejectLink(paths.Files);
            RefuseAnothersFolder();
            if (Directory.Exists(paths.Files) && Directory.EnumerateFileSystemEntries(paths.Files).Any())
                output.WriteLine($"{paths.Files} already has files in it. They’ll be added to your Uncloud.\n");
            await using var controller = Controller();
            name = string.IsNullOrWhiteSpace(name) ? DesktopController.ComputerName() : name.Trim();
            var result = code is null
                ? await ApprovedAsync(controller, address, name, cancellationToken)
                : await controller.PairAsync(PairingLink.From(address.ToString(), code), name, cancellationToken);
            output.WriteLine($"Connected to {result.AccountName}’s files, which will be in {paths.Files}.");
        }
        return await StartServiceAsync();

        void RefuseIfPaired()
        {
            if (DesktopSettings.Load(paths) is { IsPaired: true } paired)
                throw new InvalidOperationException(
                    $"This computer already syncs with {paired.AccountName ?? "an Uncloud"} at {paired.Address}. To change that, run uncloud disconnect first.");
        }
    }

    private int Misuse()
    {
        errors.WriteLine("Use it like this: uncloud connect https://uncloud.example.ts.net");
        return Misused;
    }

    /// <summary>Asks to be added, says where to approve it, and waits until somebody has.</summary>
    private async Task<PairingResult> ApprovedAsync(DesktopController controller, Uri address, string name, CancellationToken cancellationToken)
    {
        while (true)
        {
            var request = await controller.RequestPairingAsync(address, name, cancellationToken);
            output.WriteLine($"To add this computer ({name}), open this on your phone or another computer:\n\n  {request.ApproveUrl}\n");
            if (Draws) output.WriteLine(Qr(request.ApproveUrl));
            output.WriteLine("Waiting for you to approve it…");
            while (true)
            {
                await Task.Delay(Poll, cancellationToken);
                try
                {
                    if (await controller.CollectPairingAsync(request, cancellationToken) is { } result) return result;
                }
                catch (PairingExpiredException)
                {
                    output.WriteLine("\nThat ran out before anybody approved it. Here’s a new one.\n");
                    break;
                }
                // Out of reach for a moment is no reason to stop waiting for somebody to pick up their phone.
                catch (PairingException error) when (error is not PairingDeclinedException && error.Status is null)
                {
                    _logger.LogWarning("Couldn’t ask whether this computer was approved: {Reason}", error.Message);
                }
            }
        }
    }

    /// <summary>
    /// The link as a QR code, two rows of it to a line, in black on white whatever the terminal's own colours are: a
    /// code drawn light on dark is one some phones can't read.
    /// </summary>
    internal static string Qr(Uri link)
    {
        using var generator = new QRCodeGenerator();
        using var code = generator.CreateQrCode(link.ToString(), QRCodeGenerator.ECCLevel.L);
        var rows = code.ModuleMatrix;
        bool Dark(int row, int column) => row < rows.Count && rows[row][column];
        var lines = Enumerable.Range(0, (rows.Count + 1) / 2).Select(line =>
            "  \e[38;5;16;48;5;231m" + string.Concat(Enumerable.Range(0, rows.Count).Select(column =>
                (Dark(line * 2, column), Dark(line * 2 + 1, column)) switch
                {
                    (true, true) => '█',
                    (true, false) => '▀',
                    (false, true) => '▄',
                    _ => ' '
                })) + "\e[0m");
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>
    /// ~/Uncloud kept by a Syncthing somebody set up by hand, as people did before there was this. Two over the same
    /// files would each take the other's changes for the person's.
    /// </summary>
    private void RefuseAnothersFolder()
    {
        if (!Path.Exists(Path.Combine(paths.Files, ".stfolder"))) return;
        throw new InvalidOperationException(
            $"Another Syncthing already syncs {paths.Files}. Remove that folder in it first, which leaves the files where they are. "
            + $"If you already have, delete {Path.Combine(paths.Files, ".stfolder")} and try again.");
    }

    private async Task<int> StartServiceAsync()
    {
        if (!await service.IsAvailableAsync())
        {
            output.WriteLine("There’s no systemd here to keep Uncloud running, so nothing syncs until you start it: uncloud run");
            return Fine;
        }
        if (await service.StartAsync() is { } problem)
        {
            errors.WriteLine($"It’s connected, but Uncloud couldn’t start: {problem}\nTo try again: systemctl --user enable --now {SystemdService.Name}");
            return Failed;
        }
        output.WriteLine("Syncing has started. To see how it’s going: uncloud status");
        if (!await service.OutlastSignOutAsync())
            output.WriteLine("\nTo keep syncing after you sign out, and whenever this computer starts, run this once:\n\n  sudo loginctl enable-linger \"$USER\"");
        return Fine;
    }

    // --- status, pause, resume ---

    private async Task<int> StatusAsync(CancellationToken cancellationToken)
    {
        var settings = DesktopSettings.Load(paths);
        if (!settings.IsPaired) return SayNotConnected();
        var status = await AskAsync(async sync => await sync.StatusAsync(settings.HostDeviceId!, cancellationToken));
        output.WriteLine(status?.Summary ?? NotRunning);
        output.WriteLine($"  Account  {settings.AccountName} at {settings.Address}");
        var counts = status is { Folders: { Count: > 0 } folders } && folders.All(folder => folder.StatusKnown)
            ? $" ({Size(folders)})"
            : "";
        output.WriteLine($"  Folder   {paths.Files}{counts}");
        output.WriteLine($"  Version  {version ?? "built from source"}");
        // What the service found when it last looked, so asking how syncing goes waits on nobody else's server.
        if (UpdateCheck.IsNewer(settings.AnnouncedUpdate, Number))
            output.WriteLine($"\nUncloud {settings.AnnouncedUpdate} is available. To update:\n\n  {Installer}");
        var well = status is not null && status.Folders.All(folder => folder.StatusKnown && folder.Error is null)
            && (status.Connected || status.Summary == "Paused");
        return well ? Fine : Failed;
    }

    private async Task<int> PauseAsync(bool paused, CancellationToken cancellationToken)
    {
        var settings = DesktopSettings.Load(paths);
        if (!settings.IsPaired) return SayNotConnected();
        var done = await AskAsync(async sync =>
        {
            await sync.PauseAsync(settings.HostDeviceId!, paused, cancellationToken);
            return "";
        });
        if (done is null)
        {
            errors.WriteLine(NotRunning);
            return Failed;
        }
        output.WriteLine(paused ? "Paused. To start again: uncloud resume" : "Syncing again.");
        return Fine;
    }

    private const string NotRunning = "Uncloud isn’t running. To start it: systemctl --user start uncloud";

    private int SayNotConnected()
    {
        output.WriteLine("This computer isn’t connected to an Uncloud. To connect it: uncloud connect ADDRESS");
        return NotConnected;
    }

    /// <summary>Asks the Syncthing the service runs. Null when there's none running to ask.</summary>
    private async Task<T?> AskAsync<T>(Func<ComputerSync, Task<T>> ask) where T : class
    {
        if (Running.At(paths.Syncthing, DesktopController.ComputerSyncthingPort) is not { } running) return null;
        try { return await ask(new ComputerSync(new SyncthingApi(http, running), paths)); }
        catch (Exception error) when (error is HttpRequestException or LibraryException)
        {
            _logger.LogInformation("Couldn’t ask Syncthing: {Reason}", error.Message);
            return null;
        }
    }

    /// <summary>The Syncthing on this home, for asking rather than running: its address and key, as its configuration has them.</summary>
    private sealed record Running(Uri? BaseAddress, string? ApiKey) : ISyncthingEndpoint
    {
        public bool IsReady => true;
        public string? Unavailable => null;

        public static Running? At(string home, int port)
        {
            try
            {
                var key = XDocument.Load(Path.Combine(home, "config.xml")).Root?.Element("gui")?.Element("apikey")?.Value;
                return string.IsNullOrEmpty(key) ? null : new Running(new Uri($"http://127.0.0.1:{port}"), key);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException) { return null; }
        }
    }

    private static string Size(IReadOnlyList<SyncthingFolder> folders)
    {
        var files = folders.Sum(folder => (long)folder.Files);
        double size = folders.Sum(folder => folder.Bytes);
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        var unit = 0;
        for (; size >= 1000 && unit < units.Length - 1; unit++) size /= 1000;
        return string.Create(CultureInfo.InvariantCulture,
            $"{files:N0} {(files == 1 ? "file" : "files")}, {(unit == 0 ? size.ToString("0", CultureInfo.InvariantCulture) : size.ToString("0.#", CultureInfo.InvariantCulture))} {units[unit]}");
    }

    // --- disconnect ---

    private async Task<int> DisconnectAsync(CancellationToken cancellationToken)
    {
        if (!DesktopSettings.Load(paths).IsPaired) return SayNotConnected();
        var restart = await service.IsAvailableAsync() && await service.IsRunningAsync();
        if (restart && await service.StopAsync() is { } problem)
            throw new InvalidOperationException($"Couldn’t stop Uncloud to disconnect it: {problem}");
        string? left;
        try
        {
            using (Hold())
            {
                await using var controller = Controller();
                await controller.StartAsync(cancellationToken);
                left = await controller.DisconnectAsync(cancellationToken);
            }
        }
        catch
        {
            // Still connected, so it goes on as it was.
            if (restart && DesktopSettings.Load(paths).IsPaired && await service.StartAsync() is { } again)
                errors.WriteLine($"Uncloud couldn’t start again: {again}");
            throw;
        }
        output.WriteLine($"Disconnected. Everything in {paths.Files} is still there.");
        if (left is not null) output.WriteLine($"\n{left}");
        return Fine;
    }

    // --- run ---

    private async Task<int> KeepRunningAsync(CancellationToken cancellationToken)
    {
        if (!DesktopSettings.Load(paths).IsPaired) return SayNotConnected();
        using var held = Hold();
        if (!DesktopSettings.Load(paths).IsPaired) return SayNotConnected();
        _logger.LogInformation("Uncloud {Version} is starting", version ?? "(built from source)");
        await using (var controller = Controller())
        {
            string? shown = null;
            // Told to stop, even while it's still starting, is how this ends well: systemd takes anything else for a failure.
            try
            {
                await controller.StartAsync(cancellationToken);
                NotifyReady(Environment.GetEnvironmentVariable("NOTIFY_SOCKET"));
                while (true)
                {
                    try
                    {
                        var summary = (await controller.StatusAsync(cancellationToken)).Summary;
                        if (summary != shown) _logger.LogInformation("{Status}", summary);
                        shown = summary;
                        await controller.CheckForUpdateAsync(cancellationToken);
                        if (controller.ShouldAnnounceUpdate)
                        {
                            _logger.LogInformation("To update: {Installer}", Installer);
                            controller.AnnouncedUpdate();
                        }
                    }
                    catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                    {
                        _logger.LogWarning(error, "Couldn’t check how syncing is going");
                    }
                    await Task.Delay(Look, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception error)
            {
                _logger.LogError(error, "Uncloud couldn’t start");
                errors.WriteLine(error.Message);
                return Failed;
            }
        }
        _logger.LogInformation("Uncloud has stopped");
        return Fine;
    }

    /// <summary>Lets systemd finish starting the service after Syncthing has answered.</summary>
    private static void NotifyReady(string? address)
    {
        if (string.IsNullOrEmpty(address)) return;
        if (address[0] == '@') address = "\0" + address[1..];
        using var socket = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
        socket.SendTo("READY=1"u8, new UnixDomainSocketEndPoint(address));
    }

    /// <summary>
    /// Whether this copy can run on this computer at all: what it needs of the system's own libraries, and its Syncthing.
    /// The installer asks before it replaces a copy that works.
    /// </summary>
    private async Task<int> SelfTestAsync(CancellationToken cancellationToken)
    {
        try { using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); }
        catch (Exception error) when (error is PlatformNotSupportedException or TypeInitializationException or DllNotFoundException or CryptographicException)
        {
            errors.WriteLine("Uncloud needs OpenSSL, which this computer doesn’t have. On Debian and Ubuntu: sudo apt install openssl");
            return Failed;
        }
        var syncthing = SyncthingProcess.Binary(null, program);
        try
        {
            using var asked = Process.Start(new ProcessStartInfo(syncthing, "--version") { RedirectStandardOutput = true, UseShellExecute = false })!;
            output.WriteLine((await asked.StandardOutput.ReadToEndAsync(cancellationToken)).Trim());
            await asked.WaitForExitAsync(cancellationToken);
            return asked.ExitCode == 0 ? Fine : Failed;
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            errors.WriteLine($"Syncthing can’t run on this computer: {error.Message}");
            return Failed;
        }
    }

    private DesktopController Controller() => new(paths, program, loggers, http,
        updates: UpdateCheck.ForLinux(http, Number), catchSignIns: false);

    /// <summary>Holds this computer's Uncloud, for one thing to work on it at a time: two would each start a Syncthing on the same folder and port.</summary>
    private FileStream Hold()
    {
        Directory.CreateDirectory(paths.AppData);
        // Syncthing's key is in here, which is all it takes to be this computer.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(paths.AppData, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try { return new FileStream(Path.Combine(paths.AppData, "app.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Uncloud is already running on this computer. Stop that one first."); }
    }
}
