using System.Net;
using System.Text;
using MailKit.Security;

namespace MailSpike;

/// <summary>One server to reach: where it is, and whether TLS starts at once or after STARTTLS.</summary>
sealed record Endpoint(string Host, int Port, SecureSocketOptions Security)
{
    public bool IsLoopback =>
        Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(Host, out var address) && IPAddress.IsLoopback(address));

    public override string ToString() =>
        $"{Host}:{Port}, {(Security == SecureSocketOptions.SslOnConnect ? "TLS from the start" : "TLS after STARTTLS")}";
}

/// <summary>A mail service people already have, with the servers its own apps would use.</summary>
sealed record Provider(string Name, Endpoint Imap, Endpoint Smtp, string SignInHint, bool IsGmail = false);

static class Providers
{
    const string ZohoHint =
        "Zoho wants IMAP turned on first, in Zoho Mail's Settings under Mail Accounts, and an application-specific " +
        "password if you sign in with two-factor authentication. Its free plan reportedly has no IMAP at all. An " +
        "account in another region is on another domain: set MAIL_IMAP=imappro.zoho.eu:993 and " +
        "MAIL_SMTP=smtppro.zoho.eu:465, for example (imap and smtp for an @zoho address).";

    static Endpoint Ssl(string host, int port) => new(host, port, SecureSocketOptions.SslOnConnect);
    static Endpoint StartTls(string host, int port) => new(host, port, SecureSocketOptions.StartTls);

    public static readonly IReadOnlyDictionary<string, Provider> All = new Dictionary<string, Provider>(StringComparer.OrdinalIgnoreCase)
    {
        ["gmail"] = new("Gmail", Ssl("imap.gmail.com", 993), Ssl("smtp.gmail.com", 465),
            "Gmail wants an app password here, not your Google password: turn on 2-Step Verification, then make " +
            "one at myaccount.google.com/apppasswords. If it still says no, check IMAP isn't turned off in Gmail's " +
            "settings, under Forwarding and POP/IMAP.",
            IsGmail: true),
        ["icloud"] = new("iCloud Mail", Ssl("imap.mail.me.com", 993), StartTls("smtp.mail.me.com", 587),
            "iCloud wants an app-specific password, made at account.apple.com under Sign-In and Security."),
        ["yahoo"] = new("Yahoo Mail", Ssl("imap.mail.yahoo.com", 993), Ssl("smtp.mail.yahoo.com", 465),
            "Yahoo wants an app password, made under Account Security in your Yahoo account."),
        ["fastmail"] = new("Fastmail", Ssl("imap.fastmail.com", 993), Ssl("smtp.fastmail.com", 465),
            "Fastmail wants an app password, made in Settings under Privacy & Security."),
        // Zoho serves personal @zoho.com addresses and addresses on your own domain from different hosts,
        // and accounts in other regions from other domains (zoho.eu, zoho.in…): MAIL_IMAP and MAIL_SMTP name those.
        ["zoho"] = new("Zoho Mail (an @zoho.com address)", Ssl("imap.zoho.com", 993), Ssl("smtp.zoho.com", 465),
            ZohoHint),
        ["zoho-domain"] = new("Zoho Mail (your own domain)", Ssl("imappro.zoho.com", 993), Ssl("smtppro.zoho.com", 465),
            ZohoHint),
        ["outlook"] = new("Outlook.com", Ssl("outlook.office365.com", 993), StartTls("smtp-mail.outlook.com", 587),
            "Outlook.com no longer takes passwords from other apps, only a sign-in through Microsoft, which this " +
            "spike doesn't do yet. A refusal here is the expected result."),
        // Proton's own servers speak only Proton's API. Bridge, on this Mac, turns that into IMAP and SMTP on
        // loopback: the first free ports from 1143 and 1025, STARTTLS, with a certificate it made itself.
        ["proton"] = new("Proton Mail, through Bridge", StartTls("127.0.0.1", 1143), StartTls("127.0.0.1", 1025),
            "Sign in with your Proton address and the password Bridge shows for it (Bridge's own, not your Proton " +
            "password). If Bridge says other ports than 1143 and 1025, set MAIL_IMAP=127.0.0.1:<port> and " +
            "MAIL_SMTP=127.0.0.1:<port>. Bridge only runs on paid Proton plans."),
        ["custom"] = new("Your own servers", Ssl("", 993), StartTls("", 587),
            "Check the address and password, and which servers MAIL_IMAP and MAIL_SMTP name."),
    };
}

/// <summary>Everything a command needs to reach and sign in to one account.</summary>
sealed class Account
{
    public required Provider Provider { get; init; }
    public required Endpoint Imap { get; init; }
    public required Endpoint Smtp { get; init; }
    public required string User { get; init; }
    public required string Password { get; init; }
    public string? PinnedCertificate { get; init; }

    public static Account From(Options options)
    {
        if (options.Provider is null || !Providers.All.TryGetValue(options.Provider, out var provider))
            throw new UsageException($"--provider must be one of: {string.Join(", ", Providers.All.Keys)}.");
        if (string.IsNullOrWhiteSpace(options.User))
            throw new UsageException("--user must be the address to sign in as.");

        var imap = Override(provider.Imap, "MAIL_IMAP", "MAIL_IMAP_TLS");
        var smtp = Override(provider.Smtp, "MAIL_SMTP", "MAIL_SMTP_TLS");
        if (imap.Host.Length == 0 || smtp.Host.Length == 0)
            throw new UsageException("--provider custom needs MAIL_IMAP=host:port and MAIL_SMTP=host:port.");

        var password = ReadPassword($"Password for {options.User} at {provider.Name}: ");
        // Google shows app passwords in groups of four, and people paste them that way.
        if (provider.IsGmail) password = string.Concat(password.Where(c => !char.IsWhiteSpace(c)));
        if (password.Length == 0) throw new UsageException("No password was given.");

        return new Account
        {
            Provider = provider,
            Imap = imap,
            Smtp = smtp,
            User = options.User.Trim(),
            Password = password,
            PinnedCertificate = Environment.GetEnvironmentVariable("MAIL_CERT_SHA256"),
        };
    }

    static Endpoint Override(Endpoint preset, string addressVariable, string tlsVariable)
    {
        var result = preset;
        var address = Environment.GetEnvironmentVariable(addressVariable);
        if (!string.IsNullOrWhiteSpace(address))
        {
            var colon = address.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(address[(colon + 1)..], out var port))
                throw new UsageException($"{addressVariable} must be host:port, not \"{address}\".");
            result = result with { Host = address[..colon], Port = port };
        }

        var tls = Environment.GetEnvironmentVariable(tlsVariable);
        if (!string.IsNullOrWhiteSpace(tls))
        {
            result = result with
            {
                Security = tls.Trim().ToLowerInvariant() switch
                {
                    "ssl" or "tls" => SecureSocketOptions.SslOnConnect,
                    "starttls" => SecureSocketOptions.StartTls,
                    _ => throw new UsageException($"{tlsVariable} must be ssl or starttls, not \"{tls}\"."),
                },
            };
        }

        return result;
    }

    /// <summary>Asks for the password without showing it. Nothing keeps it beyond this run.</summary>
    static string ReadPassword(string prompt)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("MAIL_PASSWORD");
        if (!string.IsNullOrEmpty(fromEnvironment)) return fromEnvironment;

        Console.Error.Write(prompt);
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";

        var typed = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (typed.Length > 0) typed.Length--;
                continue;
            }
            if (!char.IsControl(key.KeyChar)) typed.Append(key.KeyChar);
        }
        Console.Error.WriteLine();
        return typed.ToString();
    }
}

sealed class UsageException(string message) : Exception(message);
