using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Vault;

namespace Homebase.Server;

/// <summary>What Settings shows about the password vault.</summary>
/// <param name="Carried">Whether this build of Uncloud has Vaultwarden in it at all.</param>
/// <param name="On">Whether an administrator has turned it on.</param>
/// <param name="Running">Whether it's answering now.</param>
/// <param name="Detail">Why it isn't, in words for a person.</param>
/// <param name="Address">Where people reach it from anywhere, once the tunnel carries it.</param>
public sealed record VaultState(bool Carried, bool On, bool Running, string? Detail, string? Address);

/// <summary>
/// The vault as People and the Passwords page use it (<see cref="VaultPeople"/>): how it stands, its
/// admin API while it runs, and being told when who may make an organization has changed.
/// </summary>
public interface IVault
{
    VaultState State { get; }

    /// <summary>Vaultwarden's admin API, while the vault is running; otherwise it says why not.</summary>
    VaultAdmin Admin { get; }

    /// <summary>
    /// The admin API, waiting a little first for a vault that's on but still starting: once more, as
    /// it is after somebody's given Passwords changes who may make an organization.
    /// </summary>
    Task<VaultAdmin> AdminAsync(CancellationToken cancellation = default);

    /// <summary>Somebody's Passwords, or whether they look after this Uncloud, has changed.</summary>
    void OrganizationCreatorsChanged();

    /// <summary>Said each time the vault answers after starting.</summary>
    event Action? Started;
}

/// <summary>
/// The host's password vault (docs/vault.md): Vaultwarden, run while an administrator has it on,
/// carried by Uncloud's own tunnel on port 8443 of the host's name, set up by Uncloud alone. Off,
/// nothing runs and nothing is carried; its folder is left as it is.
/// </summary>
public sealed class VaultHost(
    string configDirectory,
    IConfiguration configuration,
    ControlDatabase control,
    SecretProtector secrets,
    RemoteAccess remote,
    VaultLinks links,
    ILogger<VaultHost> logger,
    HttpClient client) : IVault, IHostedService, IDisposable
{
    public const string Setting = "vault";
    private const string TokenSetting = "vault_admin_token";
    private const string TokenContext = "vault:admin-token";
    // The address the vault was last reached at, so it starts with it rather than being started
    // again once the tunnel says it.
    private const string AddressSetting = "vault_address";

    private readonly SemaphoreSlim _turning = new(1, 1);
    private readonly int _port = configuration.GetValue("Homebase:Vault:Port", 8396);
    // Off for a test host, so nothing it does runs a real Vaultwarden.
    private readonly bool _allowed = configuration.GetValue("Homebase:Vault:Enabled", true);
    private readonly string? _binary = Binary(configuration["Homebase:Vault:Path"], AppContext.BaseDirectory);
    private readonly string? _webVault = WebVault(configuration["Homebase:Vault:WebVault"], AppContext.BaseDirectory);
    private VaultProcess? _process;
    private VaultAdmin? _admin;

    public event Action? Started;

    /// <summary>The vault's folder: everything in it, and nothing else.</summary>
    public string Data => Path.Combine(configDirectory, "vault");

    /// <summary>Where the vault listens, on this computer only.</summary>
    public Uri Loopback => new($"http://127.0.0.1:{_port}/");

    /// <summary>Whether this build has Vaultwarden to run.</summary>
    public bool Carried => _allowed && _binary is not null;

    public bool IsOn => control.Setting(Setting) == "on";

    /// <summary>
    /// The vaultwarden beside the server, which is where publish-macos.sh puts it and uncloud-host.sh
    /// copies it, or one configured. There's nothing to fall back to: none is ever installed.
    /// </summary>
    internal static string? Binary(string? configured, string applicationDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return File.Exists(configured) ? configured : null;
        var bundled = Path.Combine(applicationDirectory, "vaultwarden");
        return File.Exists(bundled) ? bundled : null;
    }

    /// <summary>
    /// The web vault: beside the server for a host that copied it there (uncloud-host.sh) or a
    /// build run from source, or in the app's Resources, where package-macos-app.sh puts it.
    /// </summary>
    internal static string? WebVault(string? configured, string applicationDirectory)
    {
        string[] candidates = string.IsNullOrWhiteSpace(configured)
            ? [Path.Combine(applicationDirectory, "web-vault"),
               Path.GetFullPath(Path.Combine(applicationDirectory, "..", "Resources", "web-vault"))]
            : [configured];
        return candidates.FirstOrDefault(folder => File.Exists(Path.Combine(folder, "index.html")));
    }

    public VaultState State
    {
        get
        {
            var on = IsOn;
            var process = _process;
            var detail = !Carried ? "This version of Uncloud doesn’t include the password vault."
                : !on ? null
                : process?.Unavailable;
            return new VaultState(Carried, on, process?.IsReady == true, detail, remote.State.VaultUrl);
        }
    }

    /// <summary>
    /// Vaultwarden's admin API, while the vault is running.
    /// </summary>
    public VaultAdmin Admin => _admin is { } admin && _process?.IsReady == true
        ? admin
        : throw new LibraryException(IsOn
            ? _process?.Unavailable ?? "The vault isn’t running yet."
            : "Passwords are off on this Uncloud.", "unavailable");

    /// <summary>How long a change waits for a vault that's starting. Vaultwarden takes a second or two.</summary>
    internal static TimeSpan StartingWait { get; set; } = TimeSpan.FromSeconds(20);

    public async Task<VaultAdmin> AdminAsync(CancellationToken cancellation = default)
    {
        var deadline = DateTimeOffset.UtcNow + StartingWait;
        while (IsOn && _process is { IsReady: false } && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellation);
        return Admin;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        remote.VaultCarried += TakeAddress;
        if (!Carried || !IsOn) return;
        await StartVaultAsync(cancellationToken);
    }

    /// <summary>
    /// What the tunnel has to know before it opens: where to carry the vault from, while it's on.
    /// Told at startup, so the first tunnel carries it rather than being opened again for it.
    /// </summary>
    public Uri? TunnelTarget => Carried && IsOn ? Loopback : null;

    public async Task TurnOnAsync(CancellationToken cancellationToken = default)
    {
        if (!Carried)
            throw new LibraryException("This version of Uncloud doesn’t include the password vault.", "unsupported");
        await _turning.WaitAsync(cancellationToken);
        try
        {
            control.SetSetting(Setting, "on");
            if (_process is null) await StartVaultAsync(cancellationToken);
        }
        finally
        {
            _turning.Release();
        }
        await remote.CarryVaultAsync(Loopback);
    }

    /// <summary>Stops the vault and the tunnel carrying it. Everything in it is kept.</summary>
    public async Task TurnOffAsync(CancellationToken cancellationToken = default)
    {
        await _turning.WaitAsync(cancellationToken);
        try
        {
            control.RemoveSetting(Setting);
            await StopVaultAsync(cancellationToken);
        }
        finally
        {
            _turning.Release();
        }
        await remote.CarryVaultAsync(null);
    }

    private async Task StartVaultAsync(CancellationToken cancellationToken)
    {
        var token = Token();
        var process = new VaultProcess(
            new VaultSetup(Data, _binary!, _webVault, _port, VaultAdminToken.Hash(token)), logger, client);
        // The tunnel may already have said where the vault is carried, before this was listening:
        // that happens while the host is still coming up, and the vault starts after. Remembered,
        // so the next start has it even if the tunnel says nothing further.
        var address = remote.State.VaultUrl ?? control.Setting(AddressSetting);
        if (address is not null && control.Setting(AddressSetting) != address)
            control.SetSetting(AddressSetting, address);
        process.Reconfigure(address);
        process.AllowOrganizationsFrom(links.OrganizationCreators());
        process.Answering += () => Started?.Invoke();
        _admin?.Dispose();
        _admin = new VaultAdmin(Loopback, () => token);
        _process = process;
        if (_webVault is null)
            logger.LogWarning("The vault is starting without its web vault, which this build doesn't have beside it");
        await process.StartAsync(cancellationToken);
    }

    private async Task StopVaultAsync(CancellationToken cancellationToken)
    {
        var process = _process;
        _process = null;
        _admin?.Dispose();
        _admin = null;
        if (process is null) return;
        await process.StopAsync(cancellationToken);
        process.Dispose();
    }

    /// <summary>
    /// The admin token, made the first time and kept sealed with host.key, which goes into the
    /// backup with it. One that host.key no longer opens is replaced: it only ever opened the
    /// admin page, which Uncloud alone uses, and the vault is started with the new one's hash.
    /// </summary>
    private string Token()
    {
        if (control.Setting(TokenSetting) is { } kept)
        {
            try
            {
                if (secrets.Open(Convert.FromBase64String(kept), TokenContext) is { } token) return token;
            }
            catch (FormatException) { }
            logger.LogWarning("host.key doesn't open the vault's admin token; making a new one");
        }
        var made = VaultAdminToken.Create();
        control.SetSetting(TokenSetting, Convert.ToBase64String(secrets.Seal(made, TokenContext)));
        return made;
    }

    /// <summary>
    /// Who may make an organization is Uncloud's administrators who have Passwords. Vaultwarden reads
    /// that as it starts, so a change starts it again, which is rare: somebody becoming an
    /// administrator, or one getting Passwords.
    /// </summary>
    public void OrganizationCreatorsChanged() => _process?.AllowOrganizationsFrom(links.OrganizationCreators());

    // The tunnel carries the vault at an address: Vaultwarden builds links from it, and is started
    // again to take a new one. Kept, so a host that's restarted starts the vault with it.
    private void TakeAddress(string address)
    {
        if (control.Setting(AddressSetting) != address) control.SetSetting(AddressSetting, address);
        _process?.Reconfigure(address);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        remote.VaultCarried -= TakeAddress;
        await StopVaultAsync(cancellationToken);
    }

    public void Dispose()
    {
        _process?.Dispose();
        _admin?.Dispose();
        _turning.Dispose();
    }
}
