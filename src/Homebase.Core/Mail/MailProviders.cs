using System.Net;
using MailKit.Security;

namespace Homebase.Core.Mail;

/// <summary>Whether a server's TLS starts as soon as it's reached, or after STARTTLS.</summary>
public enum MailSecurity
{
    Tls,
    StartTls,
}

/// <summary>One server to reach for an account: where it is, and how its TLS starts.</summary>
public sealed record MailServer(string Host, int Port, MailSecurity Security)
{
    /// <summary>
    /// This computer itself, by its name. Only something the host runs, such as Proton's Bridge, is ever here. Where a
    /// name leads is checked again when it's reached, since any name can be made to resolve here.
    /// </summary>
    public bool IsLoopback =>
        Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(Host, out var address) && IsThisComputer(address));

    /// <summary>An address that reaches this computer: loopback, or the unspecified address, which connects here too.</summary>
    public static bool IsThisComputer(IPAddress address) =>
        IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
        || (address.IsIPv4MappedToIPv6 && IsThisComputer(address.MapToIPv4()));

    internal SecureSocketOptions Socket =>
        Security == MailSecurity.Tls ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;

    public override string ToString() => $"{Host}:{Port}";
}

/// <summary>A mail service people already have, with the servers its own apps use and what it wants to sign in.</summary>
/// <param name="SignInHint">What to say when the service refuses the password: which password it wants, and where it's made.</param>
/// <param name="ImapHint">Where IMAP is turned on, for a service that lets it be turned off.</param>
/// <param name="ServerName">
/// What to call its servers in what's said about them, where their address would mean nothing to anybody: Proton's
/// are Bridge, on this computer.
/// </param>
public sealed record MailProvider(
    string Id,
    string Name,
    MailServer? Imap,
    MailServer? Smtp,
    string SignInHint,
    string? ImapHint = null,
    string? ServerName = null)
{
    /// <summary>What to call this server of the provider's in words.</summary>
    public string Named(MailServer server) => ServerName ?? server.Host;
}

public static partial class MailProviders
{
    [System.Text.RegularExpressions.GeneratedRegex(@"^yahoo\.(com|co\.[a-z]{2}|com\.[a-z]{2}|[a-z]{2})$")]
    private static partial System.Text.RegularExpressions.Regex YahooDomain();

    private static MailServer Tls(string host, int port) => new(host, port, MailSecurity.Tls);
    private static MailServer StartTls(string host, int port) => new(host, port, MailSecurity.StartTls);

    private const string ZohoSignIn =
        "Zoho needs your account password, or an application-specific password if you use two-factor " +
        "authentication. Make one in Zoho's account settings, under Security.";
    private const string ZohoImap =
        "Turn IMAP on in Zoho Mail's settings, under Mail Accounts. Zoho's free plan may not include IMAP, but " +
        "its paid plans do.";

    public const string Gmail = "gmail";
    public const string Proton = "proton";
    public const string Custom = "custom";

    /// <summary>The services Uncloud knows the servers of. Outlook.com isn't here: it takes no passwords from other apps.</summary>
    public static readonly IReadOnlyList<MailProvider> All =
    [
        new(Gmail, "Gmail", Tls("imap.gmail.com", 993), Tls("smtp.gmail.com", 465),
            "Gmail needs an app password, not your Google password. Turn on 2-Step Verification, then make one at " +
            "myaccount.google.com/apppasswords.",
            "Turn IMAP on in Gmail's settings, under Forwarding and POP/IMAP."),
        new("icloud", "iCloud Mail", Tls("imap.mail.me.com", 993), StartTls("smtp.mail.me.com", 587),
            "iCloud needs an app-specific password. Make one at account.apple.com, under Sign-In and Security."),
        new("yahoo", "Yahoo Mail", Tls("imap.mail.yahoo.com", 993), Tls("smtp.mail.yahoo.com", 465),
            "Yahoo needs an app password. Make one under Account Security in your Yahoo account."),
        new("fastmail", "Fastmail", Tls("imap.fastmail.com", 993), Tls("smtp.fastmail.com", 465),
            "Fastmail needs an app password. Make one in Fastmail's Settings, under Privacy & Security."),
        new("zoho", "Zoho Mail", Tls("imap.zoho.com", 993), Tls("smtp.zoho.com", 465), ZohoSignIn, ZohoImap),
        // Addresses on somebody's own domain are served from other hosts, and other regions from other domains
        // (zoho.eu, zoho.in…), which are typed in as servers of their own.
        new("zoho-domain", "Zoho Mail on your own domain", Tls("imappro.zoho.com", 993), Tls("smtppro.zoho.com", 465),
            ZohoSignIn, ZohoImap),
        // Proton has no IMAP of its own: Proton Mail Bridge, Proton's app, serves it on the host once an administrator
        // has installed it there and trusted it in Settings (MailBridge), which says where it is now.
        new(Proton, "Proton Mail", MailBridge.DefaultImap, MailBridge.DefaultSmtp,
            "Use the password Proton Mail Bridge shows for this account, not your Proton password. Also check that the " +
            "account is signed in to Bridge.",
            ServerName: "Proton Mail Bridge"),
        new(Custom, "Other", null, null, "Check the address, the password and the servers."),
    ];

    /// <summary>The provider with this id, or null.</summary>
    public static MailProvider? Find(string? id) =>
        All.FirstOrDefault(provider => provider.Id.Equals(id?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The provider an address is plainly at, from its domain, or null when the domain doesn't say.</summary>
    public static MailProvider? ForAddress(string address)
    {
        var domain = address[(address.LastIndexOf('@') + 1)..].Trim().ToLowerInvariant();
        var id = domain switch
        {
            "gmail.com" or "googlemail.com" => Gmail,
            "icloud.com" or "me.com" or "mac.com" => "icloud",
            "ymail.com" or "rocketmail.com" => "yahoo",
            // yahoo.com and the country domains Yahoo uses (yahoo.co.uk, yahoo.com.au, yahoo.fr…), not any name under them.
            _ when YahooDomain().IsMatch(domain) => "yahoo",
            "fastmail.com" or "fastmail.fm" => "fastmail",
            "zoho.com" or "zohomail.com" => "zoho",
            "proton.me" or "protonmail.com" or "protonmail.ch" or "pm.me" => Proton,
            _ => null,
        };
        return Find(id);
    }
}
