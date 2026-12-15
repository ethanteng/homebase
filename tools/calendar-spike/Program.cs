using System.Globalization;
using CalendarSpike;

const string usage = """
    calendar-spike: how does somebody connect Google Calendar to an Uncloud running on another computer?

      dotnet run --project tools/calendar-spike -- <command> [options]

    Commands
      serve    Play the host. Serves a page like Uncloud's Connect Google at --listen, for another
               computer or a phone to open, and catches sign-ins that end on this computer. Each
               sign-in that finishes reads the account's calendars, says how it went, and is revoked.
      catch    Play the Uncloud app on the other computer: catch the sign-in Google sends to
               127.0.0.1 there, and hand it to the host at --host.
      device   Ask for Google's sign-in for devices with calendar scopes, to see whether it allows them.

    Options
      --client desktop|ios  Which kind of Google app signs in (desktop). ios is the kind the iPhone app
                            would be, which Google returns to the app's own address.
      --listen <host:port>  Where serve's page is (0.0.0.0:8790: every network this computer is on).
      --port <n>            The 127.0.0.1 port Google returns a desktop app's sign-in to (53682).
      --host <url>          For catch: the address of serve's page, such as http://192.168.1.20:8790.
      --minutes <n>         How long serve or catch keeps going (30).
      --show                Also print calendar names. Left out by default, so the output is safe to paste.
      --keep                Don't revoke the sign-in at the end.
      --no-catch            serve doesn't catch sign-ins on this computer, so its own browsers can try
                            pasting, as another computer's would.

    Google's apps come from the environment, never the command line:
      GOOGLE_CLIENT_ID, GOOGLE_CLIENT_SECRET                the desktop app's
      GOOGLE_IOS_CLIENT_ID                                  the iOS app's, for --client ios
      GOOGLE_DEVICE_CLIENT_ID, GOOGLE_DEVICE_CLIENT_SECRET  the TVs and limited input app's, for device
    README.md says how to make them.
    """;

try
{
    var options = Options.Parse(args);
    switch (options.Command)
    {
        case "help":
            Console.WriteLine(usage);
            return 0;
        case "serve":
            return await Serve.Run(options);
        case "catch":
            return await Catch.Run(options);
        case "device":
            return await Device.Run(options);
        default:
            throw new UsageException($"\"{options.Command}\" isn't a command this knows.");
    }
}
catch (UsageException e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine();
    Console.Error.WriteLine(usage);
    return 2;
}

sealed class Options
{
    public string Command { get; private set; } = "serve";
    public string Client { get; private set; } = "desktop";
    public string Listen { get; private set; } = "0.0.0.0:8790";
    public int Port { get; private set; } = 53682;
    public string? Host { get; private set; }
    public double Minutes { get; private set; } = 30;
    public bool Show { get; private set; }
    public bool Keep { get; private set; }
    public bool NoCatch { get; private set; }

    public static Options Parse(string[] args)
    {
        var options = new Options();
        var i = 0;
        if (args.Length > 0 && !args[0].StartsWith('-')) options.Command = args[i++].ToLowerInvariant();

        while (i < args.Length)
        {
            var name = args[i++];
            string Value() => i < args.Length ? args[i++] : throw new UsageException($"{name} needs a value.");

            switch (name)
            {
                case "--client":
                    var client = Value().ToLowerInvariant();
                    options.Client = client is "desktop" or "ios" ? client : throw new UsageException("--client is desktop or ios.");
                    break;
                case "--listen": options.Listen = Value(); break;
                case "--port": options.Port = Positive(name, Value(), 65535); break;
                case "--host": options.Host = Value(); break;
                case "--minutes": options.Minutes = Positive(name, Value(), 24 * 60); break;
                case "--show": options.Show = true; break;
                case "--keep": options.Keep = true; break;
                case "--no-catch": options.NoCatch = true; break;
                case "--help" or "-h": options.Command = "help"; break;
                default: throw new UsageException($"{name} isn't an option this knows.");
            }
        }

        return options;
    }

    static int Positive(string name, string value, int most) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 && number <= most
            ? number
            : throw new UsageException($"{name} must be a whole number from 1 to {most}, not \"{value}\".");
}

sealed class UsageException(string message) : Exception(message);
