using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Homebase.Core.Accounts;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace Homebase.Core.Mail;

/// <summary>
/// Where Proton Mail Bridge is on this computer, and the certificates an administrator has trusted it with. Bridge is
/// Proton's own app, installed and signed in on the host by whoever looks after it (docs/mail.md, Proton): it serves
/// each Proton account over IMAP and SMTP on this computer, with a certificate it makes itself, which nothing else
/// vouches for.
/// </summary>
/// <param name="Certificates">SHA-256 fingerprints, in capitals. None: Bridge isn't used, whatever the ports.</param>
public sealed record MailBridgeSettings(MailServer Imap, MailServer Smtp, IReadOnlyList<string> Certificates,
    DateTimeOffset? TrustedAt)
{
    public bool IsTrusted => Certificates.Count > 0;
}

/// <summary>What was found on one of Bridge's ports: how its TLS starts and the certificate it offered, or why nothing.</summary>
public sealed record MailBridgeFound(int Port, MailSecurity? Security, string? Certificate, string? Problem)
{
    public bool Answered => Certificate is not null;
}

/// <summary>What looking for Bridge on its two ports found.</summary>
public sealed record MailBridgeLook(MailBridgeFound Imap, MailBridgeFound Smtp)
{
    public bool Answered => Imap.Answered && Smtp.Answered;

    /// <summary>The certificates found, each once: Bridge offers the same one on both ports.</summary>
    public IReadOnlyList<string> Certificates =>
        [.. new[] { Imap.Certificate, Smtp.Certificate }.OfType<string>().Distinct(StringComparer.Ordinal)];
}

/// <summary>
/// Proton Mail Bridge as the host uses it, kept in the control database. Only an administrator trusts it, after looking
/// for it from Settings; until then the Proton choice can't connect, and nothing on this computer is reached for mail.
/// </summary>
public sealed class MailBridge(ControlDatabase database)
{
    internal const string Key = "mail_bridge";
    public const string Host = "127.0.0.1";

    /// <summary>Bridge's own defaults: STARTTLS on both, which its settings can change, as they can the ports.</summary>
    public static readonly MailServer DefaultImap = new(Host, 1143, MailSecurity.StartTls);
    public static readonly MailServer DefaultSmtp = new(Host, 1025, MailSecurity.StartTls);

    /// <summary>How long one port may take to answer when looking for Bridge: it's on this computer, or it isn't there.</summary>
    public static readonly TimeSpan LookLimit = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private MailBridgeSettings? _current;

    public MailBridgeSettings Current
    {
        get
        {
            lock (_lock) return _current ??= Read();
        }
    }

    public bool IsTrusted => Current.IsTrusted;

    public bool Trusts(string fingerprint) =>
        Current.Certificates.Contains(MailOptions.Fingerprint(fingerprint), StringComparer.Ordinal);

    /// <summary>Whether a server on this computer is where Bridge is: on one of the ports it's reached on.</summary>
    public bool IsBridge(MailServer server)
    {
        var current = Current;
        return server.Port == current.Imap.Port || server.Port == current.Smtp.Port;
    }

    /// <summary>Trusts Bridge as found on these ports, with these certificates, from now on.</summary>
    public MailBridgeSettings Trust(MailServer imap, MailServer smtp, IEnumerable<string> certificates, DateTimeOffset at)
    {
        var trusted = certificates.Select(MailOptions.Fingerprint).Where(print => print.Length == 64).Distinct().ToArray();
        if (trusted.Length == 0) throw new LibraryException("Look for Bridge first, to see the certificate it offers.", "invalid");
        return Save(new MailBridgeSettings(imap with { Host = Host }, smtp with { Host = Host }, trusted, at));
    }

    /// <summary>Stops trusting Bridge. Its ports are kept, so its accounts can say why they've stopped.</summary>
    public MailBridgeSettings StopUsing() => Save(Current with { Certificates = [], TrustedAt = null });

    private MailBridgeSettings Save(MailBridgeSettings settings)
    {
        lock (_lock)
        {
            database.SetSetting(Key, JsonSerializer.Serialize(new Stored(
                settings.Imap.Port, settings.Imap.Security, settings.Smtp.Port, settings.Smtp.Security,
                [.. settings.Certificates], settings.TrustedAt)));
            return _current = settings;
        }
    }

    private MailBridgeSettings Read()
    {
        Stored? stored = null;
        try
        {
            if (database.Setting(Key) is { } json) stored = JsonSerializer.Deserialize<Stored>(json);
        }
        catch (JsonException)
        {
            // Not something this wrote: Bridge is set up again from Settings.
        }
        if (stored is null) return new MailBridgeSettings(DefaultImap, DefaultSmtp, [], null);
        return new MailBridgeSettings(new MailServer(Host, stored.ImapPort, stored.ImapSecurity),
            new MailServer(Host, stored.SmtpPort, stored.SmtpSecurity), stored.Certificates ?? [], stored.TrustedAt);
    }

    private sealed record Stored(int ImapPort, MailSecurity ImapSecurity, int SmtpPort, MailSecurity SmtpSecurity,
        string[]? Certificates, DateTimeOffset? TrustedAt);

    /// <summary>
    /// Looks for Bridge on these ports of this computer, without signing in: a mail server's greeting and its TLS
    /// handshake are all that pass, so its certificate can be shown to whoever is to trust it. Bridge can start TLS at
    /// once or after STARTTLS, so both are tried; at once first, which a server that greets in plain text turns down at
    /// once, where the other way round would wait out a server that says nothing until TLS starts.
    /// </summary>
    public static async Task<MailBridgeLook> LookAsync(int imapPort, int smtpPort, CancellationToken cancellationToken,
        TimeSpan? limit = null)
    {
        var imap = LookAsync(() => new ImapClient(), imapPort, limit ?? LookLimit, cancellationToken);
        var smtp = LookAsync(() => new SmtpClient(), smtpPort, limit ?? LookLimit, cancellationToken);
        return new MailBridgeLook(await imap, await smtp);
    }

    private static async Task<MailBridgeFound> LookAsync(Func<MailService> client, int port, TimeSpan limit,
        CancellationToken cancellationToken)
    {
        if (port is < 1 or > 65535) return new MailBridgeFound(port, null, null, $"{port} isn't a port.");
        string? problem = null;
        foreach (var security in new[] { MailSecurity.Tls, MailSecurity.StartTls })
        {
            using var service = client();
            string? certificate = null;
            service.ServerCertificateValidationCallback = (_, offered, _, _) =>
            {
                if (offered is null) return false;
                using var loaded = X509CertificateLoader.LoadCertificate(offered.GetRawCertData());
                certificate = Convert.ToHexString(SHA256.HashData(loaded.RawData));
                return true;
            };
            service.Timeout = (int)limit.TotalMilliseconds;
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(limit);
            try
            {
                await service.ConnectAsync(Host, port,
                    security == MailSecurity.Tls ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls, budget.Token);
                // Within the same limit: a server that took the handshake may still never answer the goodbye.
                await MailSignIn.Quietly(() => service.DisconnectAsync(quit: true, budget.Token));
                if (certificate is not null) return new MailBridgeFound(port, security, certificate, null);
            }
            catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionRefused)
            {
                return new MailBridgeFound(port, null, null, $"Nothing is answering on port {port}.");
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                problem = error is OperationCanceledException or TimeoutException
                    ? $"Something is on port {port}, but it didn't respond like a mail server in time."
                    : $"Something is on port {port}, but it didn't respond like a mail server using TLS.";
            }
        }
        return new MailBridgeFound(port, null, null, problem);
    }
}
