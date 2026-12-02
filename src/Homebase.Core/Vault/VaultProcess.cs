using System.Diagnostics;
using Homebase.Core.Sync;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Vault;

/// <summary>What Vaultwarden is run with: where it keeps the vault, and how it's set up.</summary>
/// <param name="Data">Its own folder: the database, its key, attachments. Nothing else uses it.</param>
/// <param name="Binary">The vaultwarden Uncloud carries.</param>
/// <param name="WebVault">The web vault it serves, or null for a build without one.</param>
/// <param name="Port">Its loopback port, which only the tunnel and Uncloud reach.</param>
/// <param name="AdminTokenHash">The Argon2 hash of Uncloud's admin token, never the token.</param>
public sealed record VaultSetup(string Data, string Binary, string? WebVault, int Port, string AdminTokenHash);

/// <summary>
/// What Vaultwarden is told that changes while it runs. It reads each only as it starts, so a change
/// starts it again.
/// </summary>
/// <param name="Domain">The address people reach it at, which it builds its links from; null for this computer only.</param>
/// <param name="OrganizationCreators">
/// Who may make an organization: Vaultwarden's <c>ORG_CREATION_USERS</c>, a list of addresses, or
/// <c>none</c>. Uncloud's administrators, so the household's organization is made by somebody who
/// looks after it (docs/vault.md).
/// </param>
public sealed record VaultChoices(string? Domain, string OrganizationCreators)
{
    public static VaultChoices Initial { get; } = new(null, "none");
}

/// <summary>
/// One Vaultwarden, run as a child process on a loopback port of its own, with its data in a folder
/// of its own, set up entirely by Uncloud in its environment: started again if it stops by itself,
/// and stopped with its parent. One an earlier Uncloud left running is stopped before another is
/// started. Vaultwarden reads its public address only when it starts, so a new one starts it again.
/// </summary>
public sealed class VaultProcess(VaultSetup setup, ILogger logger, HttpClient client) : IDisposable
{
    private Process? _process;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Held while Vaultwarden is started or stopped, so one is never started after stopping began.
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stopping = new();
    private bool _stopped;
    // Set while one is stopped to start it again with a new address, which isn't it failing.
    private bool _replacing;
    private VaultChoices _choices = VaultChoices.Initial;
    private DateTimeOffset _startedAt;
    private int _failures;

    /// <summary>How long to wait before starting it again, as for Syncthing: longer each time it
    /// stops again soon after starting, then every few minutes.</summary>
    internal IReadOnlyList<TimeSpan> RestartAfter { get; init; } =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];

    internal TimeSpan SettledAfter { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How many of the last lines it printed are logged when it stops by itself.</summary>
    internal const int SaidKept = 20;

    /// <summary>
    /// What Vaultwarden's admin page writes when somebody saves settings there. It overrules the
    /// environment, so with one there Uncloud would no longer be saying how the vault is run.
    /// </summary>
    public const string OverridingConfig = "config.json";

    public Uri BaseAddress { get; } = new($"http://127.0.0.1:{setup.Port}/");
    public bool IsReady { get; private set; }
    public string? Unavailable { get; private set; } = "Uncloud is still starting the vault.";
    /// <summary>Completes once Vaultwarden answers, and never if it doesn't.</summary>
    public Task Ready => _ready.Task;

    /// <summary>Said each time it answers after starting, the first time and each time again.</summary>
    public event Action? Answering;

    /// <summary>
    /// Everything Vaultwarden is told, as docs/vault.md sets out: on loopback, with signing up and
    /// its own invitations off, no mail, and the client's address taken from what the tunnel says.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> Settings(VaultSetup setup, VaultChoices choices)
    {
        var domain = choices.Domain;
        var settings = new Dictionary<string, string>
        {
            ["ROCKET_ADDRESS"] = "127.0.0.1",
            ["ROCKET_PORT"] = setup.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["DATA_FOLDER"] = setup.Data,
            // Until the tunnel says where it's carried, this computer. As localhost, because the
            // web vault refuses a server it reaches over plain HTTP anywhere else, 127.0.0.1 included.
            ["DOMAIN"] = domain ?? $"http://localhost:{setup.Port}",
            ["SIGNUPS_ALLOWED"] = "false",
            ["SIGNUPS_VERIFY"] = "false",
            ["INVITATIONS_ALLOWED"] = "false",
            ["PASSWORD_HINTS_ALLOWED"] = "false",
            ["EMERGENCY_ACCESS_ALLOWED"] = "true",
            ["IP_HEADER"] = "X-Forwarded-For",
            ["ORG_CREATION_USERS"] = choices.OrganizationCreators,
            ["ADMIN_TOKEN"] = setup.AdminTokenHash,
            // Vaultwarden would also read settings from a .env file in its working directory. An
            // ENV_FILE that's set must exist or it won't start, so it's one that's always empty.
            ["ENV_FILE"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
        };
        if (setup.WebVault is { } web) settings["WEB_VAULT_FOLDER"] = web;
        else settings["WEB_VAULT_ENABLED"] = "false";
        return settings;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(setup.Data);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(setup.Data, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Serve();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            Unavailable = $"Uncloud couldn’t start the vault ({setup.Binary}).";
            logger.LogWarning(error, "Vault unavailable");
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// The address people reach the vault at, which Vaultwarden builds its links from. It only reads
    /// it as it starts, so a running one is started again with the new one.
    /// </summary>
    public void Reconfigure(string? domain) => Change(choices => choices with { Domain = domain });

    /// <summary>Who may make an organization in it (<see cref="VaultChoices.OrganizationCreators"/>).</summary>
    public void AllowOrganizationsFrom(string creators) =>
        Change(choices => choices with { OrganizationCreators = creators });

    // Each change is made to what it's told now, under the lock, so two at once don't undo each other.
    private void Change(Func<VaultChoices, VaultChoices> change)
    {
        Process? running;
        VaultChoices before;
        VaultChoices choices;
        lock (_gate)
        {
            before = _choices;
            choices = change(before);
            if (choices == before) return;
            _choices = choices;
            running = _process is { HasExited: false } process && !_stopped ? process : null;
            _replacing = running is not null;
        }
        if (running is null) return;
        var why = before.Domain != choices.Domain ? "its new address" : "who may make an organization";
        logger.LogInformation("Starting the vault again for {Why}", why);
        IsReady = false;
        Unavailable = $"Uncloud is starting the vault again with {why}.";
        try { ProcessTree.Kill(running); }
        catch (Exception error) when (error is InvalidOperationException or SystemException)
        {
            logger.LogWarning(error, "The vault didn’t stop to be started again");
        }
    }

    private void Serve()
    {
        lock (_gate)
        {
            if (_stopped) return;
        }
        // Checked on every start, not only the first. A config.json written while the vault is
        // running — Vaultwarden's admin page does, when somebody saves there — would otherwise
        // be how the next start, a new address or a crash, is run: it overrules the environment.
        if (File.Exists(Path.Combine(setup.Data, OverridingConfig)))
        {
            Unavailable = $"Uncloud didn’t start the vault, because there’s a {OverridingConfig} in its folder "
                + $"({setup.Data}) that would overrule how Uncloud sets it up. Vaultwarden’s admin page writes one; "
                + "move it out of that folder and turn Passwords off and on again.";
            logger.LogWarning("Not starting the vault: {File} is in its folder", OverridingConfig);
            return;
        }
        StopLeftovers();
        var start = new ProcessStartInfo(setup.Binary)
        {
            WorkingDirectory = setup.Data,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // What Uncloud was started with is Uncloud's: its backup's credentials among it.
        foreach (var inherited in start.Environment.Keys.Where(key => key.StartsWith("Homebase__", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(inherited);
        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var said = new LastLines(SaidKept);
        // Drained, or Vaultwarden blocks on its next line once the pipe is full.
        process.OutputDataReceived += (_, line) =>
        {
            if (line.Data is not { Length: > 0 }) return;
            logger.LogDebug("vaultwarden: {Line}", line.Data);
            said.Add(line.Data);
        };
        process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is not { Length: > 0 }) return;
            logger.LogDebug("vaultwarden: {Line}", line.Data);
            said.Add(line.Data);
        };
        process.Exited += (_, _) => Stopped(process, said);
        DateTimeOffset started;
        lock (_gate)
        {
            if (_stopped)
            {
                process.Dispose();
                return;
            }
            // The address is read in the same step that starts it and makes it the one Reconfigure
            // sees. Read any earlier, an address that arrived in between would be taken as already
            // given to a vault that was started without it, and never given to it.
            foreach (var (key, value) in Settings(setup, _choices)) start.Environment[key] = value;
            started = DateTimeOffset.UtcNow;
            try { process.Start(); }
            catch
            {
                process.Dispose();
                throw;
            }
            _process?.Dispose();
            _process = process;
            _startedAt = started;
        }
        logger.LogInformation("Starting the vault from {Binary}", setup.Binary);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _ = WaitForReadyAsync(process);
    }

    private void Stopped(Process process, LastLines said)
    {
        int failures;
        bool replacing;
        lock (_gate)
        {
            if (_stopped || !ReferenceEquals(process, _process)) return;
            replacing = _replacing;
            _replacing = false;
            if (!replacing) _failures = DateTimeOffset.UtcNow - _startedAt >= SettledAfter ? 1 : _failures + 1;
            failures = _failures;
        }
        IsReady = false;
        if (replacing)
        {
            _ = Task.Run(() => Again(1, wait: false));
            return;
        }
        int? code = null;
        try { code = process.ExitCode; }
        catch (InvalidOperationException) { }
        Unavailable = failures == 1
            ? "The vault stopped, and Uncloud is starting it again."
            : "The vault keeps stopping. Uncloud keeps starting it again, and what it said is in Uncloud’s log.";
        _ = Task.Run(async () =>
        {
            using (var patience = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            {
                try { await process.WaitForExitAsync(patience.Token); }
                catch (Exception error) when (error is OperationCanceledException or InvalidOperationException) { }
            }
            var last = said.ToArray();
            logger.LogWarning("The vault stopped by itself, with exit code {Code}. Starting it again in {Wait}. {Said}",
                code, RestartWait(failures), last.Length == 0
                    ? "It said nothing."
                    : "The last it said:" + string.Concat(last.Select(line => Environment.NewLine + "  " + line)));
            await Again(failures, wait: true);
        });
    }

    /// <summary>Starts it again, waiting first unless it was stopped on purpose, for as long as it takes.</summary>
    private async Task Again(int failures, bool wait)
    {
        for (var attempt = failures; ; attempt++)
        {
            if (wait)
            {
                try { await Task.Delay(RestartWait(attempt), _stopping.Token); }
                catch (OperationCanceledException) { return; }
            }
            wait = true;
            try
            {
                Serve();
                return;
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException
                or UnauthorizedAccessException or InvalidOperationException)
            {
                Unavailable = $"Uncloud couldn’t start the vault again ({setup.Binary}), and keeps trying.";
                logger.LogWarning(error, "The vault didn’t start again. Trying again in {Wait}", RestartWait(attempt + 1));
            }
        }
    }

    private TimeSpan RestartWait(int failures) => RestartAfter[Math.Min(failures, RestartAfter.Count) - 1];

    /// <summary>
    /// Stops a Vaultwarden from this binary that's still running from before: one an earlier Uncloud
    /// started and went without stopping. It would hold the port, and its answering would make the
    /// new one look ready while the new one gave up. Vaultwarden takes no arguments, so it's known
    /// by its program alone; one host runs one vault.
    /// </summary>
    private void StopLeftovers()
    {
        if (OperatingSystem.IsWindows()) return;
        var leftovers = Leftovers(SyncthingProcess.Running(), setup.Binary);
        foreach (var leftover in leftovers)
        {
            try
            {
                using var process = Process.GetProcessById(leftover.Id);
                ProcessTree.Kill(process);
                process.WaitForExit(5000);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException
                or System.ComponentModel.Win32Exception) { }
        }
        if (leftovers.Count > 0)
            logger.LogWarning("Stopped a vault an earlier copy of Uncloud left running (process {Ids})",
                string.Join(", ", leftovers.Select(process => process.Id)));
    }

    internal static IReadOnlyList<SyncthingProcess.RunningProcess> Leftovers(
        IEnumerable<SyncthingProcess.RunningProcess> running, string binary)
    {
        var path = Path.GetFullPath(binary);
        return running.Where(process => process.Id != Environment.ProcessId
            && (process.CommandLine == path || process.CommandLine.EndsWith(" " + path, StringComparison.Ordinal)))
            .ToList();
    }

    private async Task WaitForReadyAsync(Process process)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            if (HasExited(process)) return;
            try
            {
                // The shared client waits half an hour. This is a liveness check, once a second,
                // and a vault that accepts the connection and never answers must not hold it that long.
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(2));
                using var response = await client.GetAsync(new Uri(BaseAddress, "alive"), limit.Token);
                if (response.IsSuccessStatusCode && !HasExited(process))
                {
                    IsReady = true;
                    Unavailable = null;
                    _ready.TrySetResult();
                    try { Answering?.Invoke(); }
                    catch (Exception error) { logger.LogWarning(error, "Something waiting for the vault to answer failed"); }
                    return;
                }
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            {
                if (_stopping.IsCancellationRequested) return;
            }
            try { await Task.Delay(TimeSpan.FromSeconds(1), _stopping.Token); }
            catch (OperationCanceledException) { return; }
        }
        if (!HasExited(process))
            Unavailable = "The vault started but doesn’t answer. What it said is in Uncloud’s log.";
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var process = Stop();
        IsReady = false;
        Unavailable = "The vault is off.";
        if (process is null || HasExited(process)) return;
        try
        {
            ProcessTree.Kill(process);
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (Exception error) when (error is InvalidOperationException or SystemException)
        {
            logger.LogWarning(error, "The vault did not stop cleanly");
        }
    }

    private Process? Stop()
    {
        Process? process;
        lock (_gate)
        {
            _stopped = true;
            process = _process;
        }
        _stopping.Cancel();
        return process;
    }

    public void Dispose()
    {
        Stop();
        _process?.Dispose();
        _stopping.Dispose();
    }

    private sealed class LastLines(int count)
    {
        private readonly Queue<string> _lines = new();

        public void Add(string line)
        {
            lock (_lines)
            {
                _lines.Enqueue(line);
                if (_lines.Count > count) _lines.Dequeue();
            }
        }

        public string[] ToArray()
        {
            lock (_lines) return [.. _lines];
        }
    }
}
