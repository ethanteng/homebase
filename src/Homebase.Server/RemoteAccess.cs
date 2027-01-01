using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Homebase.Core;

namespace Homebase.Server;

/// <summary>Which service carries traffic from the public internet to this host.</summary>
public enum RemoteAccessProvider { None, Builtin, Tailscale, Cloudflare }

/// <summary>
/// How this host is reached from outside the house. A tunnel is an outbound connection to a
/// service that already owns a name and a certificate, so nothing is forwarded at the router,
/// no port is opened to the internet, and no certificate has to be obtained here or renewed.
/// The tunnel is also where TLS ends, which is why turning this on trusts loopback as a proxy:
/// the tunnel client runs on this machine and connects to Uncloud over it.
/// </summary>
public sealed record RemoteAccessOptions(
    RemoteAccessProvider Provider,
    string? Hostname,
    string? Tunnel,
    string? Command,
    string? Arguments,
    string StateDirectory,
    TimeSpan Timeout,
    // Said before launch, rather than turned on from the interface. Somebody who set an
    // environment variable meant it, and a switch on a web page does not get to contradict them.
    bool FromEnvironment = false,
    // Where the password vault listens on this computer, for Uncloud's own tunnel to carry on
    // port 8443 of the same name, or null while the vault is off (docs/vault.md).
    Uri? Vault = null,
    // Another relay than Uncloud's for an address of the household's own, and the key it signs with: for running one's
    // own, and for trying a new one (docs/own-address.md). The tunnel knows Uncloud's.
    string? OwnRelay = null,
    string? OwnRelayKey = null)
{
    public bool IsEnabled => Provider is not RemoteAccessProvider.None;

    /// <summary>
    /// Whether this tunnel will say nothing about where it ended up. Only a Cloudflare tunnel
    /// named beforehand: its address lives in Cloudflare's configuration rather than in anything
    /// it prints.
    /// </summary>
    public bool AnnouncesNothing =>
        Provider is RemoteAccessProvider.Cloudflare && Tunnel is { Length: > 0 };

    /// <summary>The address the tunnel is expected to announce, so another URL in the same
    /// output — a documentation link in a banner — is never mistaken for this host's.</summary>
    public Regex Announcement => Provider switch
    {
        RemoteAccessProvider.Builtin => BuiltinAddress,
        RemoteAccessProvider.Tailscale => TailscaleAddress,
        RemoteAccessProvider.Cloudflare => CloudflareAddress,
        _ => throw new InvalidOperationException("Remote access is off.")
    };

    /// <summary>
    /// A link somebody has to follow before this host is allowed onto the tailnet, when the
    /// program says so. Only Uncloud's own tunnel does: the others are signed in before Uncloud
    /// ever runs them, and have nobody to ask.
    /// </summary>
    public Regex? SignInPrompt => Provider is RemoteAccessProvider.Builtin ? BuiltinSignIn : null;

    /// <summary>
    /// A link somebody has to follow before the tailnet may be reached from the public internet.
    /// A second yes, asked after the first has been given and about a different thing: signing in
    /// says this host is yours, and this says the outside world may knock.
    /// </summary>
    public Regex? AllowPrompt => Provider is RemoteAccessProvider.Builtin ? BuiltinAllow : null;

    /// <summary>
    /// The program's own account of why it is giving up, written for the person who can do
    /// something about it. Anything else it printed is a log line, and belongs in the log.
    /// </summary>
    public Regex? TroubleReport => Provider is RemoteAccessProvider.Builtin ? BuiltinTrouble : null;

    /// <summary>
    /// Where the tunnel carries the password vault, said after the address and only when it was
    /// given the vault to carry. Only Uncloud's own tunnel carries one.
    /// </summary>
    public Regex? VaultAnnouncement => Provider is RemoteAccessProvider.Builtin ? BuiltinVault : null;

    /// <summary>
    /// When the service will want this host approved again, or "never": said after sign-in,
    /// and again whenever it changes.
    /// </summary>
    public Regex? ExpiryReport => Provider is RemoteAccessProvider.Builtin ? BuiltinExpiry : null;

    /// <summary>
    /// How an address of the household's own is doing, and which, said each time it changes. Only Uncloud's own tunnel
    /// carries one.
    /// </summary>
    public Regex? OwnReport => Provider is RemoteAccessProvider.Builtin ? BuiltinOwn : null;

    // Uncloud's own tunnel says what it means rather than being read between the lines.
    private static readonly Regex BuiltinAddress =
        new(@"^uncloud-tunnel: url=https://([^\s/]+)/?$", RegexOptions.Multiline);
    private static readonly Regex BuiltinSignIn =
        new(@"^uncloud-tunnel: signin=(\S+)$", RegexOptions.Multiline);
    private static readonly Regex BuiltinAllow =
        new(@"^uncloud-tunnel: allow=(\S+)$", RegexOptions.Multiline);
    private static readonly Regex BuiltinTrouble =
        new(@"^uncloud-tunnel: trouble=(.+)$", RegexOptions.Multiline);
    private static readonly Regex BuiltinExpiry =
        new(@"^uncloud-tunnel: expires=(never|\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z)$", RegexOptions.Multiline);
    private static readonly Regex BuiltinVault =
        new(@"^uncloud-tunnel: vault=(https://[^\s/]+)/?$", RegexOptions.Multiline);
    private static readonly Regex BuiltinOwn =
        new(@"^uncloud-tunnel: domain=(missing|different|starting|on|unreachable) (\S+)$", RegexOptions.Multiline);
    private static readonly Regex TailscaleAddress =
        new(@"https://([A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.ts\.net)", RegexOptions.IgnoreCase);
    private static readonly Regex CloudflareAddress =
        new(@"https://([A-Za-z0-9-]+\.trycloudflare\.com)", RegexOptions.IgnoreCase);

    public string Executable => Command is { Length: > 0 } ? Command : Provider switch
    {
        // Beside the application, because Uncloud ships it: there is nothing for anybody to
        // install and nothing to find on the PATH.
        RemoteAccessProvider.Builtin => Path.Combine(AppContext.BaseDirectory,
            OperatingSystem.IsWindows() ? "uncloud-tunnel.exe" : "uncloud-tunnel"),
        RemoteAccessProvider.Tailscale => "tailscale",
        RemoteAccessProvider.Cloudflare => "cloudflared",
        _ => throw new InvalidOperationException("Remote access is off.")
    };

    /// <summary>
    /// What to run. Overridable in full, because these are other people's command lines and a
    /// version that wants different flags must not mean waiting for a new Uncloud.
    /// </summary>
    public string ArgumentsFor(int port)
    {
        if (Arguments is { Length: > 0 } custom) return custom.Replace("{port}", port.ToString());
        return Provider switch
        {
            RemoteAccessProvider.Builtin =>
                $"-target http://127.0.0.1:{port} -state \"{StateDirectory}\" -hostname {Hostname ?? "uncloud"}"
                + (Vault is { } vault ? $" -vault {vault}" : "")
                + (OwnRelay is { } relay ? $" -relay {relay}" : "")
                + (OwnRelayKey is { } key ? $" -relay-key {key}" : ""),
            RemoteAccessProvider.Tailscale => $"funnel {port}",
            RemoteAccessProvider.Cloudflare when Tunnel is { Length: > 0 } tunnel =>
                $"tunnel --url http://127.0.0.1:{port} run {tunnel}",
            RemoteAccessProvider.Cloudflare => $"tunnel --url http://127.0.0.1:{port}",
            _ => throw new InvalidOperationException("Remote access is off.")
        };
    }

    public static RemoteAccessOptions From(IConfiguration configuration, string stateDirectory)
    {
        var name = (configuration["Homebase:RemoteAccess:Provider"] ?? "none").Trim();
        if (name.Length == 0) name = "none";
        if (!Enum.TryParse<RemoteAccessProvider>(name, ignoreCase: true, out var provider))
            throw new LibraryException(
                "Homebase__RemoteAccess__Provider must be none, builtin, tailscale or cloudflare, "
                + $"not “{name}”.");

        // People paste the whole address; only the name in it is a host header.
        var hostname = configuration["Homebase:RemoteAccess:Hostname"]?.Trim().TrimEnd('/');
        if (hostname is { Length: > 0 } && hostname.Contains("//", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(hostname, UriKind.Absolute, out var url))
                throw new LibraryException(
                    $"Homebase__RemoteAccess__Hostname isn’t an address Uncloud can read: “{hostname}”.");
            hostname = url.Host;
        }
        if (hostname is { Length: 0 }) hostname = null;

        var tunnel = configuration["Homebase:RemoteAccess:Tunnel"]?.Trim();
        if (tunnel is { Length: 0 }) tunnel = null;
        // A named Cloudflare tunnel carries its hostname in Cloudflare's own configuration, and
        // announces nothing on startup. Uncloud has to be told, or it would refuse every request
        // arriving under a name it doesn't answer to.
        if (provider is RemoteAccessProvider.Cloudflare && tunnel is not null && hostname is null)
            throw new LibraryException(
                "Uncloud needs to know the hostname of a named Cloudflare tunnel. Set "
                + "Homebase__RemoteAccess__Hostname to the address people will open, such as "
                + "Homebase__RemoteAccess__Hostname=files.example.com.",
                "not_configured");

        // Long enough for Uncloud's own tunnel to be issued its first certificate, which it waits
        // for before it will say where it is — and gives up on, saying why, a little before this.
        var seconds = configuration.GetValue("Homebase:RemoteAccess:TimeoutSeconds", 180);
        if (seconds < 1)
            throw new LibraryException("Homebase__RemoteAccess__TimeoutSeconds must be at least 1.");

        return new RemoteAccessOptions(provider, hostname, tunnel,
            configuration["Homebase:RemoteAccess:Command"]?.Trim(),
            configuration["Homebase:RemoteAccess:Arguments"],
            // Beside the accounts and the host key, because it is the same kind of thing: what
            // this installation is, rather than anything belonging to the files.
            Path.Combine(stateDirectory, "tunnel"),
            TimeSpan.FromSeconds(seconds),
            // A provider named before launch is a decision already taken, whether it named one
            // or said none: either way the interface reports it rather than overruling it.
            FromEnvironment: configuration["Homebase:RemoteAccess:Provider"] is { Length: > 0 },
            OwnRelay: OnTheCommandLine("Relay"),
            OwnRelayKey: OnTheCommandLine("RelayKey"));

        string? OnTheCommandLine(string name)
        {
            if (configuration[$"Homebase:OwnAddress:{name}"]?.Trim() is not { Length: > 0 } given) return null;
            return Regex.IsMatch(given, @"^[A-Za-z0-9.+/=,-]+\z") ? given
                : throw new LibraryException($"Homebase__OwnAddress__{name} isn’t something Uncloud can use: “{given}”.");
        }
    }
}

/// <summary>
/// One run of a tunnel. Opening answers with the public hostname it now carries; <see cref="Closed"/>
/// completes when it stops carrying anything, which is the signal to open another.
/// </summary>
public interface ITunnel : IAsyncDisposable
{
    /// <summary>
    /// Opens the tunnel and answers with the public name it now carries. <paramref name="asked"/>
    /// is called whenever the tunnel wants something of a person instead — more than once in a
    /// run, in general, because the second thing is only asked once the first has been given.
    /// </summary>
    Task<string> OpenAsync(int port, Action<Consent> asked, CancellationToken cancellationToken);
    Task Closed { get; }

    /// <summary>
    /// Where the tunnel carries the password vault, once it says, which is after the address. A
    /// tunnel that carries none never says.
    /// </summary>
    Task<string> VaultAddress => NeverSaid;

    /// <summary>
    /// When this host has to be approved again, which is when its address stops working. Null for a
    /// tunnel that hasn't said, or that goes on for as long as it's wanted.
    /// </summary>
    DateTimeOffset? ApprovedUntil => null;

    /// <summary>
    /// Has the tunnel carry an address of the household's own as well, or stop. It stays open throughout: whoever is
    /// asking is likely here through it.
    /// </summary>
    void CarryOwn(string? name) { }

    /// <summary>Has it look again now at whether that address is ready, rather than when it next would.</summary>
    void CheckOwn() { }

    /// <summary>Said as that address gets somewhere: how it is, and which.</summary>
    Action<OwnAddressState>? OwnReported { get => null; set { } }

    private static readonly Task<string> NeverSaid = new TaskCompletionSource<string>().Task;
}

/// <summary>
/// Something a person has to go and do before the tunnel can carry anything, and the link that
/// does it. <see cref="Kind"/> is the status Uncloud reports while it waits, because what is
/// being waited for is the only useful thing to say about waiting.
/// </summary>
public sealed record Consent(string Kind, string Url)
{
    /// <summary>Allowing this host onto the tailnet at all.</summary>
    public const string SignIn = "needs_sign_in";

    /// <summary>Allowing that tailnet to be reached from the public internet.</summary>
    public const string Funnel = "needs_funnel";
}

/// <summary>
/// An address of the household's own, such as cloud.smithfamily.com, and how it is (docs/own-address.md).
/// </summary>
public sealed record OwnAddressState(string Name, string Status)
{
    /// <summary>The tunnel hasn't said yet.</summary>
    public const string Checking = "checking";

    /// <summary>It opens this Uncloud. The others are the tunnel's own words: missing, different, starting, unreachable.</summary>
    public const string On = "on";
}

/// <summary>
/// What the tunnel itself said was wrong, in words it meant for a person rather than a log. It
/// is quoted back to whoever is looking at the settings panel, because they are the only one who
/// can act on it and “trying again” has never told anybody anything.
/// </summary>
public sealed class TunnelTrouble(string message) : Exception(message);

/// <summary>What the administrator is shown, and what the host check consults.</summary>
public sealed record RemoteAccessState(
    string Provider, string? Hostname, string? Url, string Status, string? Detail, string? SignInUrl,
    string? VaultUrl, DateTimeOffset? ApprovedUntil);

/// <summary>
/// Keeps a tunnel open for as long as Uncloud is running. The hostname is settled before the
/// first request is served, so the ordinary host allowlist, public URL and proxy trust are all
/// built from it; afterwards this is what lets a tunnel that reconnects under a different name
/// — an unnamed Cloudflare tunnel does — keep being answered.
/// </summary>
public sealed class RemoteAccess(
    RemoteAccessOptions options,
    ILogger logger,
    Func<RemoteAccessOptions, ITunnel>? tunnels = null) : IAsyncDisposable
{
    /// <summary>
    /// Replaced by the test suite, which must not run anybody's tunnel program. It replaces the
    /// whole of this rather than the configuration it is read from, because a test host's
    /// settings are added while the application is being built — after the address has had to be
    /// settled, and so too late to be read here.
    /// </summary>
    internal static Func<IConfiguration, RemoteAccess>? Override { get; set; }

    public static RemoteAccess From(IConfiguration configuration, string stateDirectory, ILogger logger) =>
        Override?.Invoke(configuration)
        ?? new RemoteAccess(RemoteAccessOptions.From(configuration, stateDirectory), logger);

    private readonly Func<RemoteAccessOptions, ITunnel> _tunnels = tunnels ?? (each => new ProcessTunnel(each, logger));
    // The process is shutting down, which ends every run and allows no more.
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _gate = new();
    // This time the tunnel was turned on. Turning it off cancels this one and leaves a new one
    // for next time, so a watch still finishing the last run cannot speak for the next.
    private CancellationTokenSource? _run;
    private RemoteAccessOptions _options = options;
    private ITunnel? _tunnel;
    private string? _hostname;
    private string _status = "off";
    private string? _detail;
    private string? _signIn;
    // Where the tunnel carries the password vault, while it does.
    private string? _vault;
    // The run being watched, so it's never watched twice.
    private CancellationTokenSource? _watching;
    // Set while Start's open is still getting its tunnel in place. A watch that begins in that
    // gap — startup asks for one without waiting — must wait for it rather than opening one of
    // its own, or two tunnels would run and only one of them anything would be holding on to.
    private bool _opening;
    // The port Uncloud is carried from, once a tunnel has been asked for, so one can be opened
    // again with the vault to carry as well.
    private int? _port;
    // An opening that is waiting on a person rather than on a program. Startup does not hold
    // the host offline for it, so it is kept here for the watch to finish.
    private Task<string>? _pending;
    // Read on every request, written when a tunnel settles: a field rather than the lock below,
    // so the host check costs nothing on a host nobody is reaching from outside.
    private volatile string? _answering;
    // An address of the household's own, and how it is. Read on every request too.
    private volatile OwnAddressState? _own;

    public RemoteAccessOptions Options { get { lock (_gate) return _options; } }

    /// <summary>Whether a tunnel is wanted at all — configured, or turned on since.</summary>
    public bool IsEnabled { get { lock (_gate) return _options.IsEnabled; } }

    /// <summary>Whether a tunnel is carrying traffic right now, which is a different question.</summary>
    public bool IsCarrying => _answering is not null;

    public RemoteAccessState State
    {
        get
        {
            lock (_gate)
                return new RemoteAccessState(
                    _options.Provider.ToString().ToLowerInvariant(),
                    _hostname,
                    _hostname is null ? null : $"https://{_hostname}",
                    _status,
                    _detail,
                    _signIn,
                    _vault,
                    _hostname is null ? null : _tunnel?.ApprovedUntil);
        }
    }

    /// <summary>Said each time a tunnel starts carrying the password vault, with where.</summary>
    public event Action<string>? VaultCarried;

    /// <summary>
    /// Has Uncloud's own tunnel carry the password vault from <paramref name="target"/> on this
    /// computer, or stop carrying it. A tunnel only takes that as it opens, so one that's open is
    /// opened again: a few seconds without the way in from outside.
    /// </summary>
    public async Task CarryVaultAsync(Uri? target)
    {
        int? port;
        RemoteAccessProvider provider;
        lock (_gate)
        {
            if (_options.Vault == target) return;
            _options = _options with { Vault = target };
            port = _run is null ? null : _port;
            provider = _options.Provider;
        }
        if (provider is not RemoteAccessProvider.Builtin || port is not int open) return;
        logger.LogInformation(target is null
            ? "Opening the tunnel again without the password vault"
            : "Opening the tunnel again to carry the password vault as well");
        await StopAsync();
        Start(open, provider);
    }

    /// <summary>
    /// Whether a request arriving under this name is one the tunnel brought in. That's so of an address of the household's
    /// own from the moment there is one, not once it's known to work: the tunnel carries it before it can say so, and
    /// whoever comes by it is as far away as anybody.
    /// </summary>
    public bool Answers(string host) =>
        _answering is { } announced && (announced.Equals(host, StringComparison.OrdinalIgnoreCase)
            || _own is { } own && own.Name.Equals(host, StringComparison.OrdinalIgnoreCase));

    /// <summary>The address of the household's own, if there is one, and how it is.</summary>
    public OwnAddressState? Own => _own;

    /// <summary>That address while it opens this Uncloud, for links to be made with.</summary>
    public string? OwnUrl => _own is { Status: OwnAddressState.On } own ? $"https://{own.Name}" : null;

    /// <summary>Said each time the household's own address starts to open this Uncloud.</summary>
    public event Action<string>? OwnOpened;

    /// <summary>
    /// Has Uncloud's own tunnel carry an address of the household's own beside the one it has, or stop. Kept for every
    /// tunnel opened from now on, so it comes back with Access from anywhere.
    /// </summary>
    public void CarryOwn(string? name)
    {
        lock (_gate)
        {
            if (_own?.Name == name) return;
            _own = name is null ? null : new OwnAddressState(name, OwnAddressState.Checking);
            if (_answering is not null) _tunnel?.CarryOwn(name);
        }
    }

    /// <summary>Looks again now at whether that address is ready.</summary>
    public void CheckOwn()
    {
        lock (_gate)
            if (_own is not null && _answering is not null) _tunnel?.CheckOwn();
    }

    private void OwnSaid(ITunnel tunnel, OwnAddressState said)
    {
        lock (_gate)
        {
            // One that has been replaced, or was still on its way when somebody chose another address.
            if (!ReferenceEquals(_tunnel, tunnel) || _answering is null || _own?.Name != said.Name) return;
            _own = said;
        }
        logger.LogInformation("This Uncloud’s own address, {Name}: {Status}", said.Name, said.Status);
        if (said.Status == OwnAddressState.On) OwnOpened?.Invoke(said.Name);
    }

    /// <summary>
    /// Opens the tunnel and waits for its address. Blocking, and deliberately so: everything
    /// downstream — which names this host answers to, where Dropbox returns the browser — is
    /// decided from the address, and deciding it after requests had started would mean serving
    /// some of them under rules that were about to change.
    ///
    /// Answers null when the tunnel is waiting to be allowed by a person instead. That is not a
    /// failure and must not hold the host offline: everyone on the network is still waiting for
    /// their files while somebody goes to find their phone. The address arrives later, through
    /// <see cref="Watch"/>, and is answered to from the moment it does.
    /// </summary>
    public string? Open(int port)
    {
        // Startup is single-threaded and has no synchronisation context, so waiting here cannot
        // deadlock, and there is nothing else for this thread to be doing yet.
        lock (_gate) _port = port;
        var (run, settings) = Begin();
        return OpenOnceAsync(port, run, settings).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Turns remote access on after the host is already serving, for somebody who asked for it
    /// from the interface rather than before launch. Nothing waits on the answer: a tunnel that
    /// needs allowing takes as long as the person does, and the sign-in link is reported through
    /// <see cref="State"/> as soon as there is one.
    /// </summary>
    public void Start(int port, RemoteAccessProvider provider)
    {
        CancellationTokenSource run;
        RemoteAccessOptions settings;
        // Claimed in one step. Two people pressing the same switch at once must not leave two
        // tunnels running, only one of which anything is holding on to.
        lock (_gate)
        {
            if (_run is not null) return;
            _port = port;
            _options = _options with { Provider = provider };
            run = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            _run = run;
            settings = _options;
            // Claimed before the open starts, so a watch that arrives first doesn't open a second
            // tunnel beside this one. Cleared once this run's open has the tunnel in place, or has
            // given up; a later run's claim is left alone.
            _opening = true;
        }
        _ = Task.Run(async () =>
        {
            try { await OpenOnceAsync(port, run, settings); }
            catch (Exception failure)
            {
                // Turned off while it was still opening. Whatever stopped it has already said so,
                // and a run that is over has nothing left to say about the state: reporting
                // "reconnecting" over that would leave a switch nobody could turn back on.
                if (run.IsCancellationRequested) return;
                logger.LogWarning(failure, "Couldn’t open a tunnel to this Uncloud");
                Settle(null, "reconnecting", Retrying(failure));
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_run, run)) _opening = false;
                }
            }
            if (run.IsCancellationRequested) return;
            Watch(port, run, settings);
        });
    }

    /// <summary>
    /// Turns it off again. The host keeps serving everyone on the network throughout; what stops
    /// is the way in from outside, and the name it answered to stops being one at once.
    /// </summary>
    public async Task StopAsync()
    {
        CancellationTokenSource? run;
        ITunnel? tunnel;
        lock (_gate)
        {
            run = _run;
            tunnel = _tunnel;
            _run = null; _tunnel = null; _pending = null; _opening = false;
            _options = _options with { Provider = RemoteAccessProvider.None };
        }
        if (run is not null)
        {
            await run.CancelAsync();
            run.Dispose();
        }
        if (tunnel is not null) await Retire(tunnel);
        Settle(null, "off", null);
        lock (_gate) _signIn = null;
    }

    private (CancellationTokenSource Run, RemoteAccessOptions Options) Begin()
    {
        var run = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        lock (_gate) { _run = run; return (run, _options); }
    }

    private async Task<string?> OpenOnceAsync(int port, CancellationTokenSource run, RemoteAccessOptions settings)
    {
        var tunnel = _tunnels(settings);
        lock (_gate) { _tunnel = tunnel; _status = "opening"; _detail = null; }
        // Signalled by the first thing a person is asked for, which stops the clock below. A
        // deadline is for a program that has gone wrong, and somebody who has gone to find their
        // phone has not gone wrong.
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var opening = tunnel.OpenAsync(port, Asked(asked), run.Token);
        try
        {
            var settled = await Task.WhenAny(opening, asked.Task, Task.Delay(settings.Timeout, run.Token));

            if (ReferenceEquals(settled, opening))
            {
                var hostname = await opening;
                Settle(hostname, "on", null);
                logger.LogInformation("Uncloud is reachable from anywhere at https://{Hostname}", hostname);
                return hostname;
            }

            if (ReferenceEquals(settled, asked.Task))
            {
                // Whatever was asked for is already on the state, put there by Ask as the tunnel
                // said it; the watch below sees this through to an address.
                lock (_gate) _pending = opening;
                return null;
            }

            throw new LibraryException(
                $"{settings.Executable} didn’t report an address within {settings.Timeout.TotalSeconds:0} "
                + "seconds. Check that it’s signed in and can reach the internet, or turn off Access "
                + "from anywhere.", "not_configured");
        }
        catch (Exception failure)
        {
            // Nothing else will come back for this: a tunnel program left running would outlive
            // the host it was started for and keep a name pointed at a port with nothing behind it.
            lock (_gate) { if (ReferenceEquals(_tunnel, tunnel)) _tunnel = null; }
            await Retire(tunnel);
            if (failure is LibraryException) throw;
            if (failure is OperationCanceledException && !run.IsCancellationRequested)
                throw new LibraryException(
                    $"{settings.Executable} stopped before it opened a tunnel.", "unavailable");
            throw;
        }
    }

    /// <summary>
    /// Reopens the tunnel for as long as this run lasts. A tunnel that drops is an outage of
    /// reaching the host from outside, never of the host: everyone on the network keeps working
    /// while this retries.
    /// </summary>
    public void Watch(int port)
    {
        CancellationTokenSource? run;
        RemoteAccessOptions settings;
        lock (_gate) { run = _run; settings = _options; }
        if (run is not null) Watch(port, run, settings);
    }

    private void Watch(int port, CancellationTokenSource run, RemoteAccessOptions settings)
    {
        if (!settings.IsEnabled) return;
        // One watch to a run. Two would each replace the tunnel when it closed, and leave one of the
        // replacements running with nothing holding on to it: as when startup asks for a watch on a
        // run that opening the tunnel again for the password vault has already started watching.
        lock (_gate)
        {
            if (ReferenceEquals(_watching, run)) return;
            _watching = run;
        }
        _ = Task.Run(async () =>
        {
            var backoff = TimeSpan.FromSeconds(2);
            while (!run.IsCancellationRequested)
            {
                ITunnel? current;
                Task<string>? pending;
                bool stillOpening;
                lock (_gate) { current = _tunnel; pending = _pending; stillOpening = _opening; }

                if (pending is not null)
                {
                    // No deadline on a person. A startup timeout is for a program that has gone
                    // wrong; somebody walking off to find their phone has not gone wrong.
                    try
                    {
                        var allowed = await pending.WaitAsync(run.Token);
                        lock (_gate) { _pending = null; _signIn = null; }
                        Settle(allowed, "on", null);
                        backoff = TimeSpan.FromSeconds(2);
                        logger.LogInformation(
                            "Uncloud was allowed onto the internet and is reachable at https://{Hostname}", allowed);
                        continue;
                    }
                    catch (OperationCanceledException) when (run.IsCancellationRequested) { return; }
                    catch (Exception failure)
                    {
                        logger.LogWarning(failure, "The tunnel Uncloud was waiting to be allowed never opened");
                        lock (_gate) { _pending = null; _signIn = null; }
                        // Said here as well as below, because this is the one somebody is
                        // watching: they have just followed a link, and a stale one left on the
                        // page would be the only thing they were told about what happened next.
                        Settle(null, "reconnecting", Retrying(failure));
                    }
                }
                else if (current is not null)
                {
                    try { await current.Closed.WaitAsync(run.Token); }
                    catch (OperationCanceledException) { return; }
                    catch (Exception failure) { logger.LogWarning(failure, "The tunnel to this Uncloud stopped"); }
                    if (run.IsCancellationRequested) return;
                    Settle(null, "reconnecting", "The connection dropped. Uncloud is reconnecting.");
                }
                else if (stillOpening)
                {
                    // This run's tunnel is still being opened. Opening another would leave two, and
                    // only one of them anything is holding on to: as when startup asks for a watch
                    // while the vault is still reopening the tunnel.
                    try { await Task.Delay(TimeSpan.FromMilliseconds(50), run.Token); }
                    catch (OperationCanceledException) { return; }
                    continue;
                }

                // Whatever it was, it is not the current tunnel any more. Waiting on a tunnel
                // that failed to open would be waiting on a program that timed out but is still
                // running, or one that never started, and neither will ever say so — which would
                // end the retries for good on the first failure.
                lock (_gate) { if (ReferenceEquals(_tunnel, current)) _tunnel = null; }
                if (current is not null) await Retire(current);

                try { await Task.Delay(backoff, run.Token); }
                catch (OperationCanceledException) { return; }
                backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, 60));

                ITunnel? next = null;
                try
                {
                    next = _tunnels(settings);
                    var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var opening = next.OpenAsync(port, Asked(asked), run.Token);
                    lock (_gate) _tunnel = next;

                    var reopened = await Task.WhenAny(
                        opening, asked.Task, Task.Delay(settings.Timeout, run.Token));

                    if (ReferenceEquals(reopened, asked.Task))
                    {
                        // Asked for something again. A kept identity spares the sign-in; the
                        // tailnet's permission to be reached from outside is asked for once and
                        // then never again, which is how a run that died on it gets past it.
                        lock (_gate) _pending = opening;
                        continue;
                    }
                    if (!ReferenceEquals(reopened, opening))
                        throw new LibraryException(
                            $"{settings.Executable} didn’t report an address in time.", "unavailable");

                    var hostname = await opening;
                    Settle(hostname, "on", null);
                    backoff = TimeSpan.FromSeconds(2);
                    logger.LogInformation("Uncloud is reachable from anywhere again at https://{Hostname}", hostname);
                }
                catch (OperationCanceledException) when (run.IsCancellationRequested) { return; }
                catch (Exception failure)
                {
                    logger.LogWarning(failure, "Couldn’t open a tunnel to this Uncloud; trying again");
                    lock (_gate) { if (ReferenceEquals(_tunnel, next)) _tunnel = null; }
                    if (next is not null) await Retire(next);
                    Settle(null, "reconnecting", Retrying(failure));
                }
            }
        });
    }

    private async Task Retire(ITunnel tunnel)
    {
        try { await tunnel.DisposeAsync(); }
        catch (Exception failure) { logger.LogWarning(failure, "Couldn’t stop a tunnel that had already gone"); }
    }

    /// <summary>
    /// Hands the tunnel a way to say a person is needed. The task is what stops the opening
    /// clock; <see cref="Ask"/> is what puts the link on the page, and happens every time, not
    /// only the first, because the second thing is asked once the first has been given.
    /// </summary>
    private Action<Consent> Asked(TaskCompletionSource waiting) =>
        consent => { Ask(consent); waiting.TrySetResult(); };

    private void Ask(Consent consent)
    {
        lock (_gate)
        {
            _signIn = consent.Url;
            _status = consent.Kind;
            _detail = consent.Kind == Consent.Funnel
                ? "Tailscale needs your approval to open this tailnet to the internet."
                : "Uncloud is waiting for you to approve it.";
        }
        logger.LogInformation(
            "Uncloud is waiting for somebody to allow it ({What}). Open {Link} to allow it, or "
            + "find the same link under Settings.", consent.Kind, consent.Url);
    }

    /// <summary>
    /// What to tell somebody while this retries. A tunnel that explained itself is quoted word
    /// for word: it is the only thing that knows what went wrong, and the person reading the
    /// panel is the only one who can do anything about it.
    /// </summary>
    private static string Retrying(Exception failure) =>
        Said(failure) is { Length: > 0 } words
            ? $"{words} Uncloud is trying again."
            : "Uncloud couldn’t connect and is trying again.";

    private static string? Said(Exception? failure) => failure switch
    {
        null => null,
        TunnelTrouble trouble => trouble.Message,
        _ => Said(failure.InnerException)
    };

    private void Settle(string? hostname, string status, string? detail)
    {
        ITunnel? tunnel;
        lock (_gate)
        {
            _hostname = hostname; _status = status; _detail = detail;
            if (hostname is null) _vault = null;
            tunnel = _tunnel;
            _answering = hostname;
            // Whatever was known of the household's own address was this tunnel's, or the last one's, to say.
            if (_own is { } before) _own = before with { Status = OwnAddressState.Checking };
            if (hostname is not null && tunnel is not null)
            {
                tunnel.OwnReported = said => OwnSaid(tunnel, said);
                if (_own is { } own) tunnel.CarryOwn(own.Name);
            }
        }
        if (hostname is null || tunnel is null) return;
        ListenForVault(tunnel);
    }

    /// <summary>
    /// Takes where this tunnel carries the vault once it says, unless another has replaced it by
    /// then, which would say for itself.
    /// </summary>
    private void ListenForVault(ITunnel tunnel) => _ = tunnel.VaultAddress.ContinueWith(said =>
    {
        if (!said.IsCompletedSuccessfully) return;
        lock (_gate)
        {
            if (!ReferenceEquals(_tunnel, tunnel)) return;
            _vault = said.Result;
        }
        logger.LogInformation("The password vault is reachable from anywhere at {Vault}", said.Result);
        VaultCarried?.Invoke(said.Result);
    }, TaskScheduler.Default);

    public async ValueTask DisposeAsync()
    {
        if (!_shutdown.IsCancellationRequested) await _shutdown.CancelAsync();
        ITunnel? tunnel;
        CancellationTokenSource? run;
        lock (_gate)
        {
            tunnel = _tunnel;
            run = _run;
            _tunnel = null; _run = null; _pending = null; _opening = false; _signIn = null; _status = "off"; _hostname = null; _vault = null;
        }
        _answering = null;
        run?.Dispose();
        if (tunnel is not null) await tunnel.DisposeAsync();
        _shutdown.Dispose();
    }
}

/// <summary>
/// A tunnel that is somebody else's program. Uncloud runs it, reads the address out of what it
/// prints, and stops it on the way out so a funnel never outlives the host it was opened for.
/// </summary>
public sealed class ProcessTunnel(RemoteAccessOptions options, ILogger logger) : ITunnel
{
    private const int Remembered = 20;

    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _address = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _vault = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // The last thing the program said. An address is one line out of dozens, and everything a
    // failure to sign in or to reach the service would have explained is in the rest of them.
    private readonly Queue<string> _recent = new();
    // Completes when both output streams have ended, which is how the last thing the program
    // said is known to have been read. The process itself goes first, and the readers catch up.
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _streamsOpen = 2;
    private Action<Consent>? _asked;
    // Each thing is asked of a person once. The program repeats itself while it waits, and
    // whoever is looking at the panel is already looking at the link.
    private int _askedToSignIn;
    private int _askedToAllow;
    // The one line the program wrote for a person rather than for a log, if it wrote one.
    private string? _trouble;
    private Process? _process;
    private readonly object _telling = new();
    private string? _domainCommand;
    private bool _checkRequested;
    private bool _writing;
    // When this host has to be approved again, in ticks, or 0 for never. Written by whichever thread
    // reads the line and read by whoever asks.
    private long _approvedUntil;

    public DateTimeOffset? ApprovedUntil =>
        Interlocked.Read(ref _approvedUntil) is > 0 and var ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    public Task Closed => _closed.Task;
    public Task<string> VaultAddress => _vault.Task;

    public Action<OwnAddressState>? OwnReported { get; set; }
    public void CarryOwn(string? name) => Tell(name is null ? "domain" : $"domain {name}");
    public void CheckOwn() => Tell(null);

    // Keep only the latest selection and one check while the child is busy, or is too old to read these commands.
    private void Tell(string? domainCommand)
    {
        if (options.Provider is not RemoteAccessProvider.Builtin || _process is not { } process) return;
        lock (_telling)
        {
            if (domainCommand is null) _checkRequested = true;
            else _domainCommand = domainCommand;
            if (_writing) return;
            _writing = true;
            _ = Task.Run(() => WriteCommandsAsync(process));
        }
    }

    private async Task WriteCommandsAsync(Process process)
    {
        try
        {
            while (true)
            {
                string? domain;
                bool check;
                lock (_telling)
                {
                    domain = _domainCommand;
                    check = _checkRequested;
                    if (domain is null && !check)
                    {
                        _writing = false;
                        return;
                    }
                    _domainCommand = null;
                    _checkRequested = false;
                }
                if (domain is not null) await process.StandardInput.WriteLineAsync(domain);
                if (check) await process.StandardInput.WriteLineAsync("check");
                await process.StandardInput.FlushAsync();
            }
        }
        catch (Exception failure) when (failure is IOException or InvalidOperationException)
        {
            // It has gone. The one opened after it is told for itself.
            logger.LogDebug(failure, "Couldn’t ask anything of the tunnel");
        }
    }

    public async Task<string> OpenAsync(int port, Action<Consent> asked, CancellationToken cancellationToken)
    {
        _asked = asked;
        var start = new ProcessStartInfo(options.Executable)
        {
            Arguments = options.ArgumentsFor(port),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // What's asked of Uncloud's own tunnel while it runs. Nothing is ever said to the others.
            RedirectStandardInput = options.Provider is RemoteAccessProvider.Builtin,
            UseShellExecute = false
        };
        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, line) => Read(line.Data);
        process.ErrorDataReceived += (_, line) => Read(line.Data);
        process.Exited += (_, _) =>
        {
            // Read now, while the process is still ours to ask.
            var code = process.ExitCode;
            _ = Task.Run(async () =>
            {
                // A program is gone before the readers have finished with what it left in the
                // pipes, and the line it left there is usually the one saying why. Explaining
                // the ending without it is how a person ends up watching a spinner over a wall.
                await Task.WhenAny(_drained.Task, Task.Delay(TimeSpan.FromSeconds(5)));
                _address.TrySetException(Ended(code));
                _closed.TrySetResult();
            });
        };
        _process = process;

        try { process.Start(); }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new LibraryException(
                $"Uncloud couldn’t run “{options.Executable}”. Install it and make sure it’s on the "
                + "PATH, or set Homebase__RemoteAccess__Command to where it is.", "not_configured");
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        // A named Cloudflare tunnel announces no address of its own, so its configured hostname
        // is the answer already and there would be nothing to wait for but the first failure.
        // Nothing else: under the builtin provider a hostname is the name to ask the tailnet
        // for, and taking it as an answer would report a tunnel nobody had allowed as open.
        if (options.AnnouncesNothing && options.Hostname is { Length: > 0 } configured)
            return configured;
        return await _address.Task.WaitAsync(cancellationToken);
    }

    private void Read(string? line)
    {
        if (line is null)
        {
            // The end of one of the two streams: nothing more will arrive on it.
            if (Interlocked.Decrement(ref _streamsOpen) == 0) _drained.TrySetResult();
            return;
        }
        lock (_recent)
        {
            _recent.Enqueue(line);
            while (_recent.Count > Remembered) _recent.Dequeue();
        }
        logger.LogDebug("{Executable}: {Line}", options.Executable, line);
        if (options.TroubleReport?.Match(line) is { Success: true } wrong)
        {
            Volatile.Write(ref _trouble, wrong.Groups[1].Value);
            // Ended here rather than when the process is seen to go, because the two are read on
            // different threads and the program says this on its way out: waiting for the exit to
            // explain the exit is a race the explanation loses about as often as it wins.
            _address.TrySetException(new TunnelTrouble(wrong.Groups[1].Value));
        }
        Ask(Consent.SignIn, options.SignInPrompt, line, ref _askedToSignIn);
        Ask(Consent.Funnel, options.AllowPrompt, line, ref _askedToAllow);
        // Said after the address, so read before what follows stops reading once there is one.
        if (options.VaultAnnouncement?.Match(line) is { Success: true } vault)
            _vault.TrySetResult(vault.Groups[1].Value);
        if (options.OwnReport?.Match(line) is { Success: true } own)
            OwnReported?.Invoke(new OwnAddressState(own.Groups[2].Value, own.Groups[1].Value));
        if (options.ExpiryReport?.Match(line) is { Success: true } expiry)
            Interlocked.Exchange(ref _approvedUntil,
                DateTimeOffset.TryParse(expiry.Groups[1].Value, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var until) ? until.UtcTicks : 0);
        if (_address.Task.IsCompleted) return;
        if (options.Announcement.Match(line) is { Success: true } found)
            _address.TrySetResult(found.Groups[1].Value);
    }

    /// <summary>Passes on one kind of request for a person, the first time the program makes it.</summary>
    private void Ask(string kind, Regex? pattern, string line, ref int already)
    {
        if (pattern?.Match(line) is not { Success: true } found) return;
        // Standard output and standard error are read on separate threads, so the claim on this
        // one has to be taken rather than checked.
        if (Interlocked.Exchange(ref already, 1) != 0) return;
        _asked?.Invoke(new Consent(kind, found.Groups[1].Value));
    }

    /// <summary>
    /// Why this run ended. A program that explained itself is quoted, so the explanation can
    /// reach the panel; anything else leaves the whole of what it said, for the log.
    /// </summary>
    private Exception Ended(int code) =>
        Volatile.Read(ref _trouble) is { Length: > 0 } trouble
            ? new TunnelTrouble(trouble)
            : new LibraryException(
                $"{options.Executable} stopped with code {code} instead of opening a tunnel, "
                + $"saying:{Environment.NewLine}{Said()}", "unavailable");

    private string Said()
    {
        lock (_recent) return _recent.Count == 0 ? "nothing at all." : string.Join(Environment.NewLine, _recent);
    }

    public async ValueTask DisposeAsync()
    {
        // Whether or not the program is still here: a watch on the vault's address holds this
        // tunnel until the address arrives, and a tunnel that never carries one never says.
        _vault.TrySetCanceled();
        var process = Interlocked.Exchange(ref _process, null);
        if (process is null) return;
        // Stopped before it ever gave an address — a timeout, most often. Whatever it did say is
        // the only account of why, and this is the last moment anybody can be told.
        if (!_address.Task.IsCompletedSuccessfully)
            logger.LogWarning("{Executable} never opened a tunnel, saying:{Break}{Said}",
                options.Executable, Environment.NewLine, Said());
        try
        {
            if (!process.HasExited)
            {
                // The whole tree: cloudflared and tailscale both leave children behind. Not .NET's own
                // tree kill, which can hang up the Mac app this server runs under: see ProcessTree.
                ProcessTree.Kill(process);
                await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
            }
        }
        catch (Exception failure) when (failure is InvalidOperationException or NotSupportedException
            or System.ComponentModel.Win32Exception or OperationCanceledException or AggregateException)
        {
            // Already gone, or refusing to go. Either way there is nothing left to wait for.
        }
        finally
        {
            _closed.TrySetResult();
            _address.TrySetCanceled();
            _vault.TrySetCanceled();
            process.Dispose();
        }
    }
}
