using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;

namespace MailSpike;

/// <summary>Making connections, as reported steps or quietly (when watch connects again after a drop).</summary>
static class Mail
{
    public static ImapClient NewImap(Options options) =>
        options.LogFolder is null ? new ImapClient() : new ImapClient(Logger(options.LogFolder, "imap.log"));

    public static SmtpClient NewSmtp(Options options) =>
        options.LogFolder is null ? new SmtpClient() : new SmtpClient(Logger(options.LogFolder, "smtp.log"));

    static ProtocolLogger Logger(string folder, string file)
    {
        Directory.CreateDirectory(folder);
        return new ProtocolLogger(Path.Combine(folder, file), append: true) { RedactSecrets = true, LogTimestamps = true };
    }

    public static Task<bool> Connect(ImapClient imap, Account account) =>
        Connect(imap, account.Imap, account, () => SignInMethods(imap));

    public static Task<bool> Connect(SmtpClient smtp, Account account) =>
        Connect(smtp, account.Smtp, account, () =>
        {
            SignInMethods(smtp);
            var features = new (string Name, bool Has)[]
            {
                ("8BITMIME", smtp.Capabilities.Contains(SmtpCapability.EightBitMime)),
                ("SMTPUTF8", smtp.Capabilities.Contains(SmtpCapability.UTF8)),
                ("CHUNKING", smtp.Capabilities.Contains(SmtpCapability.Chunking)),
                ("PIPELINING", smtp.Capabilities.Contains(SmtpCapability.Pipelining)),
                ("DSN", smtp.Capabilities.Contains(SmtpCapability.Dsn)),
                ("REQUIRETLS", smtp.Capabilities.Contains(SmtpCapability.RequireTLS)),
            };
            Report.Line(Lists(features));
            if (smtp.Capabilities.Contains(SmtpCapability.Size) && smtp.MaxSize > 0)
                Report.Line($"Takes messages up to {Report.Bytes(smtp.MaxSize)}, attachments included.");
        });

    static async Task<bool> Connect(MailService service, Endpoint endpoint, Account account, Action describe)
    {
        var certificate = new CertificateCheck(endpoint, account.PinnedCertificate);
        service.ServerCertificateValidationCallback = certificate.Validate;
        service.Timeout = 60_000;

        return await Report.Step($"Reach {endpoint}", async () =>
        {
            try
            {
                await service.ConnectAsync(endpoint.Host, endpoint.Port, endpoint.Security);
            }
            finally
            {
                certificate.Describe(service);
                certificate.ExplainRefusal();
            }
            describe();
        });
    }

    public static Task<bool> SignIn(MailService service, Account account, string purpose) =>
        Report.Step($"Sign in as {account.User} {purpose}", () => service.AuthenticateAsync(account.User, account.Password));

    public static async Task ConnectQuietly(ImapClient imap, Account account, CancellationToken cancellation)
    {
        var certificate = new CertificateCheck(account.Imap, account.PinnedCertificate);
        imap.ServerCertificateValidationCallback = certificate.Validate;
        await imap.ConnectAsync(account.Imap.Host, account.Imap.Port, account.Imap.Security, cancellation);
        await imap.AuthenticateAsync(account.User, account.Password, cancellation);
    }

    /// <summary>For goodbyes: a server that has already hung up has nothing more to say.</summary>
    public static async Task Quietly(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception)
        {
            // Nothing to report: the work this was tidying up after is done.
        }
    }

    public static string Lists(IEnumerable<(string Name, bool Has)> features)
    {
        var all = features.ToList();
        var has = all.Where(f => f.Has).Select(f => f.Name).ToList();
        var lacks = all.Where(f => !f.Has).Select(f => f.Name).ToList();
        return $"Has: {(has.Count == 0 ? "none of these" : string.Join(", ", has))}. " +
               $"Lacks: {(lacks.Count == 0 ? "nothing asked about" : string.Join(", ", lacks))}.";
    }

    static void SignInMethods(MailService service) =>
        Report.Line($"Sign-in methods offered: {(service.AuthenticationMechanisms.Count == 0 ? "none yet" : string.Join(", ", service.AuthenticationMechanisms))}");
}
