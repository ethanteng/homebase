using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace MailSpike;

/// <summary>
/// Numbered, timed steps, each marked ✅ or ❌. A step that fails says why in words and the run goes on wherever
/// later steps still mean something. Nothing printed names anybody but the account's own address unless --show.
/// </summary>
static class Report
{
    static int number;
    static int worked;
    static int failed;

    public static Provider? Provider { get; set; }

    public static async Task<bool> Step(string title, Func<Task> action)
    {
        Console.WriteLine($"{++number}. {title}");
        var watch = Stopwatch.StartNew();
        try
        {
            await action();
            worked++;
            Console.WriteLine($"   ✅ {Seconds(watch.Elapsed)}");
            return true;
        }
        catch (Exception e) when (e is not UsageException)
        {
            failed++;
            Console.WriteLine($"   ❌ {Seconds(watch.Elapsed)}: {Explain(e)}");
            return false;
        }
    }

    public static Task<bool> Step(string title, Action action) => Step(title, () =>
    {
        action();
        return Task.CompletedTask;
    });

    public static void Line(string text) => Console.WriteLine($"   {text}");

    public static int Finish()
    {
        Console.WriteLine();
        Console.WriteLine(failed == 0
            ? $"All {worked} steps worked."
            : $"{worked} of {worked + failed} steps worked; {failed} didn't.");
        return failed == 0 ? 0 : 1;
    }

    public static string Seconds(TimeSpan elapsed) =>
        elapsed.TotalSeconds < 10 ? $"{elapsed.TotalSeconds:0.00} s" : $"{elapsed.TotalSeconds:0.0} s";

    /// <summary>A gap that may be seconds or days, such as how long ago a message was sent.</summary>
    public static string Span(TimeSpan span) => span.Duration() switch
    {
        { TotalSeconds: < 120 } => Seconds(span),
        { TotalMinutes: < 120 } => $"{span.TotalMinutes:0} min",
        { TotalHours: < 48 } => $"{span.TotalHours:0.0} h",
        _ => $"{span.TotalDays:0.0} days",
    };

    public static string Count(long count, string one, string many) => $"{count:N0} {(count == 1 ? one : many)}";

    public static string Bytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0.0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.0} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.00} GB",
    };

    static string Explain(Exception e) => e switch
    {
        AuthenticationException => $"the server refused the sign-in ({e.Message}). {Provider?.SignInHint}",
        SslHandshakeException { InnerException: { } inner } when inner.Message.Contains("ValidationCallback") =>
            "the certificate was refused, for the reason above.",
        SslHandshakeException { InnerException: { } inner } => $"TLS didn't work out: {inner.Message}",
        SslHandshakeException => "TLS didn't work out.",
        SocketException socket => $"couldn't connect ({socket.SocketErrorCode}: {socket.Message}).",
        ImapCommandException imap => $"the IMAP server answered {imap.Response}: {imap.ResponseText}",
        SmtpCommandException smtp => $"the SMTP server answered {(int)smtp.StatusCode}: {smtp.Message}",
        ServiceNotConnectedException => "the connection had already closed.",
        OperationCanceledException or TimeoutException => "it took too long, and was given up on.",
        _ => $"{e.GetType().Name}: {e.Message}",
    };
}

/// <summary>
/// Checks a server's certificate the ordinary way, and records what it was. A chain that is sound apart from
/// an unanswered revocation check is accepted, as browsers generally do: Gmail's certificates name a CRL but
/// no OCSP responder, and .NET on macOS reports their revocation status as unknown. On loopback only, a
/// certificate nobody vouches for
/// (Proton Mail Bridge makes its own) is accepted when its SHA-256 matches MAIL_CERT_SHA256.
/// </summary>
sealed class CertificateCheck(Endpoint endpoint, string? pinned)
{
    const X509ChainStatusFlags RevocationUnanswered =
        X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation;

    public string? Fingerprint { get; private set; }
    public string? Name { get; private set; }
    public string? Issuer { get; private set; }
    public DateTime? Until { get; private set; }
    public SslPolicyErrors Errors { get; private set; }
    public string? ChainProblems { get; private set; }
    public bool AcceptedByPin { get; private set; }
    public bool RevocationUnchecked { get; private set; }

    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        Errors = errors;
        if (certificate is not null)
        {
            using var loaded = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            Fingerprint = Convert.ToHexString(SHA256.HashData(loaded.RawData));
            Name = loaded.GetNameInfo(X509NameType.DnsName, forIssuer: false);
            Issuer = loaded.GetNameInfo(X509NameType.SimpleName, forIssuer: true);
            Until = loaded.NotAfter;
        }

        var statuses = chain?.ChainStatus ?? [];
        if (statuses.Length > 0) ChainProblems = string.Join(", ", statuses.Select(s => s.Status).Distinct());

        if (errors == SslPolicyErrors.None) return true;
        if (errors == SslPolicyErrors.RemoteCertificateChainErrors && statuses.Length > 0 &&
            statuses.All(s => (s.Status & ~RevocationUnanswered) == X509ChainStatusFlags.NoError))
        {
            RevocationUnchecked = true;
            return true;
        }
        if (endpoint.IsLoopback && pinned is not null && Fingerprint is not null &&
            string.Equals(Normalize(pinned), Fingerprint, StringComparison.OrdinalIgnoreCase))
        {
            AcceptedByPin = true;
            return true;
        }
        return false;
    }

    public void Describe(MailService service)
    {
        if (Name is not null)
            Report.Line($"Certificate for {Name}, from {Issuer}, good until {Until:yyyy-MM-dd}" +
                        (AcceptedByPin ? ", accepted because it matches MAIL_CERT_SHA256" : ""));
        if (RevocationUnchecked)
            Report.Line("Its chain checks out, but whether it has been revoked couldn't be found out on this Mac, " +
                        "so it was accepted on its chain alone.");
        if (service.IsConnected && service.IsSecure)
            Report.Line($"{service.SslProtocol}, {service.SslCipherSuite}");
    }

    /// <summary>What to say when the certificate was refused, so the person can decide whether to pin it.</summary>
    public void ExplainRefusal()
    {
        if (Errors == SslPolicyErrors.None || AcceptedByPin || RevocationUnchecked || Fingerprint is null) return;
        Report.Line($"This Mac doesn't trust the certificate ({Errors}{(ChainProblems is null ? "" : $": {ChainProblems}")}). " +
                    $"Its SHA-256 is {Fingerprint}.");
        if (endpoint.IsLoopback)
            Report.Line("Proton Mail Bridge makes its own certificate, so this is expected of it. If this is Bridge, " +
                        $"run again with MAIL_CERT_SHA256={Fingerprint}");
    }

    static string Normalize(string fingerprint) => string.Concat(fingerprint.Where(char.IsAsciiHexDigit));
}
