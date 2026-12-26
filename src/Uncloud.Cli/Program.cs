using System.Reflection;
using System.Runtime.InteropServices;
using Homebase.Core;
using Microsoft.Extensions.Logging;
using Uncloud.Desktop;

namespace Uncloud.Cli;

/// <summary>
/// Uncloud on a Linux computer with no screen: what the Mac app does for somebody's computer, as a command. It keeps
/// ~/Uncloud in step with the host, with the Syncthing it carries, and has nothing of the host's in it.
/// </summary>
internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var paths = DesktopPaths.ForThisUser();
        var running = args is ["run", ..];
        using var stopping = new CancellationTokenSource();
        // Told to stop, it stops its Syncthing first. A hang-up is left alone when it runs by itself, which somebody
        // may have arranged to outlast their terminal.
        PosixSignal[] signals = running
            ? [PosixSignal.SIGINT, PosixSignal.SIGTERM]
            : [PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP];
        var registered = signals.Select(signal => PosixSignalRegistration.Create(signal, context =>
        {
            context.Cancel = true;
            stopping.Cancel();
        })).ToArray();

        using var loggers = LoggerFactory.Create(builder =>
        {
            builder.AddProvider(new FileLoggerProvider(paths.Log));
            // The journal too, when it's the service: that's where people look for why one stopped.
            if (running)
                builder.AddSystemdConsole().AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>(null, LogLevel.Information);
        });
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        try
        {
            return await new Commands(paths, AppContext.BaseDirectory, Stamped, http, loggers,
                new SystemdService(), Console.Out, Console.Error).RunAsync(args, stopping.Token);
        }
        finally
        {
            foreach (var registration in registered) registration.Dispose();
        }
    }

    /// <summary>"0.512 (abc1234)", or null in a build that wasn't packaged.</summary>
    private static string? Stamped =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            is { Length: > 0 } version && !version.StartsWith("1.0.0", StringComparison.Ordinal)
            ? version
            : null;
}
