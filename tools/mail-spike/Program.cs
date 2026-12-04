using System.Globalization;
using MailSpike;

const string usage = """
    mail-spike: can Uncloud read and send mail for an account somebody already has?

      dotnet run --project tools/mail-spike -- <command> --provider <name> --user <address> [options]

    Commands
      check   Sign in, see what the server supports, list the folders, read the newest messages'
              details, open the newest whole, and sign in to the sending server. Changes nothing.
      watch   Wait for new mail and say when each message arrives, and whether the server said so
              (IDLE) or it was found by asking.
      send    Send one short test message (to yourself unless --to), time it arriving, and look for
              the copy the provider keeps in Sent. Asks first.
      sync    Download the newest messages whole, time it, check each one parses, then delete them.

    Providers
      gmail, icloud, yahoo, fastmail, zoho (an @zoho.com address), zoho-domain (your own domain
      at Zoho), outlook, proton (Proton Mail Bridge on this Mac), custom

    Options
      --show           Also print senders, subjects and folder names. Left out by default, so the
                       output is safe to paste somewhere.
      --count <n>      How many messages check reads (10) or sync downloads (100).
      --folder <name>  The folder watch waits on and sync downloads from (INBOX). "all" is the
                       folder marked as holding all mail, such as Gmail's All Mail.
      --minutes <n>    How long watch waits (10).
      --to <address>   Who send sends to (yourself).
      --keep           sync keeps its downloaded copies and says where.
      --log <folder>   Write the IMAP and SMTP conversations there, passwords left out.

    The password is asked for, and never shown or kept. MAIL_PASSWORD skips the question.
    MAIL_IMAP=host:port and MAIL_SMTP=host:port replace a provider's servers (and are how custom is
    told them); MAIL_IMAP_TLS and MAIL_SMTP_TLS are ssl or starttls. MAIL_CERT_SHA256 accepts
    Bridge's own certificate, on this Mac only.
    """;

try
{
    var options = Options.Parse(args);
    if (options.Command == "help")
    {
        Console.WriteLine(usage);
        return 0;
    }

    var account = Account.From(options);
    Report.Provider = account.Provider;
    Console.WriteLine($"Mail spike · {options.Command} · {account.User} at {account.Provider.Name}");
    Console.WriteLine();

    return options.Command switch
    {
        "check" => await Commands.Check(account, options),
        "watch" => await Commands.Watch(account, options),
        "send" => await Commands.Send(account, options),
        "sync" => await Commands.Sync(account, options),
        _ => throw new UsageException($"\"{options.Command}\" isn't a command this knows."),
    };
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
    public string Command { get; private set; } = "check";
    public string? Provider { get; private set; }
    public string? User { get; private set; }
    public bool Show { get; private set; }
    public int? Count { get; private set; }
    public string? Folder { get; private set; }
    public double Minutes { get; private set; } = 10;
    public string? To { get; private set; }
    public bool Keep { get; private set; }
    public string? LogFolder { get; private set; }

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
                case "--provider": options.Provider = Value(); break;
                case "--user": options.User = Value(); break;
                case "--show": options.Show = true; break;
                case "--count": options.Count = Positive(name, Value()); break;
                case "--folder": options.Folder = Value(); break;
                case "--minutes": options.Minutes = Positive(name, Value()); break;
                case "--to": options.To = Value(); break;
                case "--keep": options.Keep = true; break;
                case "--log": options.LogFolder = Value(); break;
                case "--help" or "-h": options.Command = "help"; break;
                default: throw new UsageException($"{name} isn't an option this knows.");
            }
        }

        return options;
    }

    static int Positive(string name, string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number
            : throw new UsageException($"{name} must be a whole number above 0, not \"{value}\".");
}
