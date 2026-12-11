using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Homebase.Core.Mail;

/// <summary>
/// How the host's mail engine behaves. The defaults are what docs/mail.md settled; a host only sets anything here to
/// pin the certificate of a mail server it runs itself, and the tests to make minutes into moments. Proton Mail Bridge
/// is trusted from Settings instead, through <see cref="Bridge"/>.
/// </summary>
public sealed class MailOptions
{
    /// <summary>Gmail lets IMAP download 2,500 MB a day from each account; Uncloud keeps to about 1.5 GB of it.</summary>
    public const long GmailBytesPerDay = 1536L * 1024 * 1024;

    /// <summary>
    /// How much of that is kept back for new mail: about 3,000 messages of the usual size, more than a day brings.
    /// </summary>
    public const long GmailNewMailBytesPerDay = 256L * 1024 * 1024;

    /// <summary>
    /// How much more than that the messages somebody opens may download, so one is there to read at once: still well
    /// short of Gmail's own limit, so the phone and other mail apps aren't cut off.
    /// </summary>
    public const long GmailOpenedBytesPerDay = 256L * 1024 * 1024;

    /// <summary>
    /// SHA-256 fingerprints of certificates accepted from servers on this computer, and only from there: Proton's
    /// Bridge makes its own, which nothing else vouches for. A server on loopback is refused without one, so nobody
    /// can point their mail account at another service the host runs. Pinned here, from the host's configuration,
    /// any port on this computer may be used.
    /// </summary>
    public IReadOnlyCollection<string> PinnedCertificates { get; init; } = [];

    /// <summary>
    /// Proton Mail Bridge, once an administrator has trusted it in Settings: its certificates are accepted on this
    /// computer too, but only on Bridge's own ports.
    /// </summary>
    public MailBridge? Bridge { get; init; }

    /// <summary>How long a server may take to answer before it is given up on.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long a server may take over a message being sent, once signed in: taking each part of it, and answering once
    /// it has all of it, which a big one can keep it busy past <see cref="Timeout"/> (scanning it, or Bridge passing it
    /// on to Proton). Given up on then, a message the server went on to send would be said not to have gone, and sent
    /// again; RFC 5321 (4.5.3.2) asks a client to wait 10 minutes for that answer for the same reason.
    /// </summary>
    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How much may be downloaded from one Gmail account in a day.</summary>
    public long GmailAllowance { get; init; } = GmailBytesPerDay;

    /// <summary>
    /// How much of <see cref="GmailAllowance"/> only new mail may use. Copying the past stops short of it, so it can't
    /// spend the whole day's allowance and leave mail that arrives later that day waiting until the next.
    /// </summary>
    public long GmailNewMailReserve { get; init; } = GmailNewMailBytesPerDay;

    /// <summary>How far past <see cref="GmailAllowance"/> the messages somebody opens may still be downloaded, in a day.</summary>
    public long GmailOpenedExtra { get; init; } = GmailOpenedBytesPerDay;

    /// <summary>How recently a message must have arrived to count as new mail, which may use what's kept back for it.</summary>
    public TimeSpan NewMailFor { get; init; } = TimeSpan.FromDays(1);

    /// <summary>
    /// The longest one look through an account may take before it's given up on and tried again. Downloading ends a
    /// look after <see cref="AskEvery"/>, so only a first read of a very large folder, or a server that has stalled,
    /// comes near it.
    /// </summary>
    public TimeSpan LookLimit { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>How often each account is asked what's changed, whether or not IDLE has said.</summary>
    public TimeSpan AskEvery { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How often each folder's UIDs are compared with the copy's, to learn what was deleted: Gmail and Zoho have no
    /// QRESYNC to say. It's also done whenever a folder holds a different number of messages than the copy knows of.
    /// </summary>
    public TimeSpan CompareEvery { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>How long after something goes wrong an account is tried again, at first.</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How many messages' bodies are asked for in one request, at most.</summary>
    public int BatchMessages { get; init; } = 25;

    /// <summary>How many bytes of bodies are asked for in one request, at most (one message bigger than this goes alone).</summary>
    public long BatchBytes { get; init; } = 16L * 1024 * 1024;

    /// <summary>How many messages' details are asked for in one request.</summary>
    public int DetailsChunk { get; init; } = 500;

    /// <summary>How long messages deleted at the provider stay in Uncloud's Trash.</summary>
    public TimeSpan KeepDeleted { get; init; } = TimeSpan.FromDays(30);

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Where room on the drive is asked about, in place of the host's allotment: for tests.</summary>
    public Func<string, StorageReport?>? Space { get; init; }

    /// <summary>
    /// Whether this server on this computer may be used: any, when the host's configuration pins a certificate; Bridge,
    /// on its own ports, once an administrator has trusted it; nothing else.
    /// </summary>
    public bool AllowsHere(MailServer server) =>
        PinnedCertificates.Count > 0 || (Bridge is { IsTrusted: true } bridge && bridge.IsBridge(server));

    /// <summary>Whether a certificate offered on this computer is one the host has pinned, or Bridge's as trusted.</summary>
    public bool Trusts(string fingerprint) =>
        PinnedCertificates.Contains(fingerprint, StringComparer.OrdinalIgnoreCase) || Bridge?.Trusts(fingerprint) == true;

    /// <summary>
    /// Whether pictures in mail may be fetched from this computer and the networks it's on, not only the internet.
    /// Only for tests, whose picture servers are here.
    /// </summary>
    internal bool PicturesFromThisNetwork { get; init; }

    /// <summary>
    /// How long after a send to look whether the provider filed its own copy in Sent, the first time an account sends:
    /// long enough for one that does to have done it, so the copy doesn't file a second.
    /// </summary>
    public TimeSpan SentSettle { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a check of an address to send as waits for the message it sent the account to arrive.</summary>
    public TimeSpan AliasCheckWait { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How often that check looks whether it has arrived.</summary>
    public TimeSpan AliasCheckEvery { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The most one message may be, attachments and all, as most mail services take.</summary>
    public long LargestSend { get; init; } = 25L * 1024 * 1024;

    /// <summary>
    /// How long after a person's phones are told of new mail before they're told again: mail coming meanwhile is told
    /// of together, once it's gone by.
    /// </summary>
    public TimeSpan PushGap { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The host's backups, as taking mail off a provider's server needs them (MailRemoval.cs). Without it, nothing is
    /// ever taken off: backups are taken to be off.
    /// </summary>
    public Func<MailBackups>? Backups { get; init; }

    /// <summary>How many messages one look takes off a provider's server at most, before it carries on at the next.</summary>
    public int RemoveBatch { get; init; } = 500;

    /// <summary>The host's backups as they stand, or off when nothing says.</summary>
    internal MailBackups BackupsNow() => Backups?.Invoke() ?? new MailBackups(false, null);

    /// <summary>How long fetching a picture from the internet may take, from asking to its last byte.</summary>
    public TimeSpan PictureDeadline { get; init; } = TimeSpan.FromSeconds(20);

    public static string Fingerprint(string text) => string.Concat(text.Where(char.IsAsciiHexDigit)).ToUpperInvariant();

    public static MailOptions From(string? pinned, MailBridge? bridge = null, Func<MailBackups>? backups = null) => new()
    {
        Bridge = bridge,
        Backups = backups,
        PinnedCertificates = (pinned ?? "")
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Fingerprint).Where(print => print.Length == 64).ToArray(),
    };
}

/// <summary>
/// Checks a mail server's certificate the ordinary way, with two allowances found by the spike. A chain that is sound
/// apart from an unanswered revocation check is accepted, as browsers do: Gmail's certificates name a CRL but no OCSP
/// responder, and .NET on macOS calls their revocation status unknown. And on loopback only, a certificate nobody
/// vouches for is accepted when the host has pinned its SHA-256, or an administrator has trusted it as Bridge's;
/// nothing else on loopback is.
/// </summary>
/// <param name="local">Whether the server is reached on this computer, by its name or by where its name led.</param>
/// <param name="proton">
/// A Proton account. It takes only the certificate an administrator trusted for Bridge: a pin in the host's
/// configuration is for some other server on this computer, and must not be enough to receive a Bridge password.
/// </param>
internal sealed class MailCertificateCheck(MailServer server, MailOptions options, bool local, bool proton = false)
{
    private const X509ChainStatusFlags RevocationUnanswered =
        X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation;

    /// <summary>Why the last certificate was refused, in words, or null.</summary>
    public string? Refusal { get; private set; }

    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        Refusal = null;
        if (certificate is null)
        {
            Refusal = $"{server.Host} offered no certificate.";
            return false;
        }

        if (local)
        {
            using var loaded = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            var fingerprint = Convert.ToHexString(SHA256.HashData(loaded.RawData));
            // Proton ignores pins. Trusts() accepts either, which is right for any other server on this computer.
            var accepted = proton ? options.Bridge?.Trusts(fingerprint) == true : options.Trusts(fingerprint);
            if (accepted) return true;
            Refusal = options.Bridge is { IsTrusted: true } bridge && bridge.IsBridge(server)
                ? $"Proton Mail Bridge offered a different certificate from the one this Uncloud trusts (SHA-256 {fingerprint}). " +
                  "Bridge makes a new one when it's reinstalled or reset. An admin can trust it in Settings, under Proton Mail."
                : $"The mail server on this computer offered a certificate this Uncloud hasn't been told to trust (SHA-256 {fingerprint}).";
            return false;
        }

        if (errors == SslPolicyErrors.None) return true;
        var statuses = chain?.ChainStatus ?? [];
        if (errors == SslPolicyErrors.RemoteCertificateChainErrors && statuses.Length > 0 &&
            statuses.All(status => (status.Status & ~RevocationUnanswered) == X509ChainStatusFlags.NoError))
            return true;

        Refusal = errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)
            ? $"{server.Host}'s certificate is for another name, so it may not be the server it says it is."
            : $"{server.Host}'s certificate couldn't be trusted ({string.Join(", ", statuses.Select(status => status.Status).Distinct())}).";
        return false;
    }
}
