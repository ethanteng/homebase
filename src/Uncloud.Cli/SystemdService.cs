using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Uncloud.Cli;

/// <summary>What keeps Uncloud running when nobody is signed in.</summary>
internal interface IBackgroundService
{
    /// <summary>Whether there is one to use here: not in a container, say, or where the installer couldn't set it up.</summary>
    Task<bool> IsAvailableAsync();
    Task<bool> IsRunningAsync();
    /// <summary>Starts it now and whenever this computer starts. What went wrong when it couldn't, or null.</summary>
    Task<string?> StartAsync();
    /// <summary>Stops it, and has it stay stopped. What went wrong when it couldn't, or null.</summary>
    Task<string?> StopAsync();
    /// <summary>Has it start with this computer, and stay when its person signs out. False when that takes an administrator.</summary>
    Task<bool> OutlastSignOutAsync();
}

/// <summary>
/// The service scripts/linux/install.sh puts in place: one of this person's own under systemd, so nothing about it
/// needs an administrator, and their files are only ever touched as them.
/// </summary>
internal sealed class SystemdService : IBackgroundService
{
    public const string Name = "uncloud.service";

    private static string Unit => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "systemd", "user", Name);

    public async Task<bool> IsAvailableAsync() =>
        OperatingSystem.IsLinux() && File.Exists(Unit) && (await RunAsync("systemctl", "--user", "show-environment")).Code == 0;

    public async Task<bool> IsRunningAsync() =>
        (await RunAsync("systemctl", "--user", "show", "--property=ActiveState", "--value", Name)).Said.Trim()
            is "active" or "activating" or "reloading" or "refreshing" or "deactivating";

    public async Task<string?> StartAsync() => Failed(await RunAsync("systemctl", "--user", "enable", "--now", Name));

    public async Task<string?> StopAsync() => Failed(await RunAsync("systemctl", "--user", "disable", "--now", Name));

    public async Task<bool> OutlastSignOutAsync()
    {
        // Asked for by number: a name can be anything, and there may be none in the environment.
        var user = geteuid().ToString();
        if (await LingersAsync(user)) return true;
        await RunAsync("loginctl", "--no-ask-password", "enable-linger", user);
        return await LingersAsync(user);
    }

    private static async Task<bool> LingersAsync(string user) =>
        (await RunAsync("loginctl", "show-user", user, "--property=Linger")).Said.Trim() == "Linger=yes";

    private static string? Failed((int Code, string Said) result) =>
        result.Code == 0 ? null : result.Said.Trim() is { Length: > 0 } said ? said : $"systemctl failed ({result.Code}).";

    private static async Task<(int Code, string Said)> RunAsync(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // How systemctl finds this person's own systemd. Some ways of signing in leave it out.
        var runtime = $"/run/user/{geteuid()}";
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")) && Directory.Exists(runtime))
            start.Environment["XDG_RUNTIME_DIR"] = runtime;
        try
        {
            using var process = Process.Start(start);
            if (process is null) return (-1, "");
            var said = process.StandardOutput.ReadToEndAsync();
            var complained = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (process.ExitCode, await said + await complained);
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, $"There’s no {program} on this computer."); }
    }

    [DllImport("libc")]
    private static extern uint geteuid();
}
