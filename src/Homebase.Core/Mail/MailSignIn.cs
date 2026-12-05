using System.Net;
using System.Net.Sockets;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Homebase.Core.Mail;

/// <summary>What signing in to an account's servers found out about them.</summary>
/// <param name="IsGmail">Gmail's own extensions are there: its message, conversation and label ids.</param>
public sealed record MailCheck(bool IsGmail, bool Idle, bool CondStore, int Folders);

/// <summary>What somebody asked to connect: an address and its password, and where its servers are if Uncloud can't tell.</summary>
public sealed record MailConnection(
    string? Address,
    string? Password,
    string? Provider = null,
    MailServer? Imap = null,
    MailServer? Smtp = null,
    string? Username = null);

/// <summary>
/// Connecting a mail account: working out its servers, signing in to both before anything is kept, and saying in words
/// what went wrong when it can't. Nothing is stored for an account whose servers didn't both take its password.
/// </summary>
public sealed class MailConnector(MailAccountStore accounts, MailOptions options)
{
    public async Task<(MailAccount Account, MailCheck Check)> ConnectAsync(string userId, MailConnection request,
        CancellationToken cancellationToken)
    {
        var address = (request.Address ?? "").Trim();
        if (!MailboxAddress.TryParse(address, out var mailbox) || mailbox.Domain.Length == 0 || mailbox.Address != address)
            throw new LibraryException("Enter the email address to connect, such as you@example.com.", "mail_address");
        if (accounts.For(userId).Any(account => account.Address.Equals(address, StringComparison.OrdinalIgnoreCase)))
            throw new LibraryException($"{address} is already connected.", "conflict");

        var provider = request.Provider is { Length: > 0 }
            ? MailProviders.Find(request.Provider) ?? throw new LibraryException(
                $"Uncloud doesn't know a mail service called {request.Provider}.", "mail_address")
            : MailProviders.ForAddress(address)
              ?? (request.Imap is not null || request.Smtp is not null ? MailProviders.Find(MailProviders.Custom)! : null)
              ?? throw new LibraryException(
                  $"Uncloud can't tell who keeps the mail for {mailbox.Domain}. Choose your mail service, or give its IMAP and SMTP servers.",
                  "mail_servers");
        var (imapGiven, smtpGiven) = (request.Imap ?? provider.Imap, request.Smtp ?? provider.Smtp);
        if (provider.Id == MailProviders.Proton)
        {
            // Wherever Bridge is now, whatever was asked.
            if (options.Bridge is not { IsTrusted: true } bridge) throw MailSignIn.BridgeNotSetUp();
            (imapGiven, smtpGiven) = (bridge.Current.Imap, bridge.Current.Smtp);
        }
        var imap = Server(imapGiven, "IMAP", "reading");
        var smtp = Server(smtpGiven, "SMTP", "sending");

        var password = request.Password ?? "";
        // Google shows app passwords in groups of four, and people paste them that way.
        if (provider.Id == MailProviders.Gmail) password = string.Concat(password.Where(c => !char.IsWhiteSpace(c)));
        if (password.Length == 0) throw new LibraryException("Enter the account's password.", "mail_password");
        var username = request.Username is { Length: > 0 } given ? given.Trim() : address;

        var check = await MailSignIn.CheckAsync(provider, imap, smtp, username, password, options, cancellationToken);
        return (accounts.Add(userId, address, provider.Id, username, imap, smtp, password), check);
    }

    private MailServer Server(MailServer? server, string kind, string purpose)
    {
        if (server is null || string.IsNullOrWhiteSpace(server.Host))
            throw new LibraryException($"Give the {kind} server, for {purpose} mail.", "mail_servers");
        var host = server.Host.Trim();
        if (host.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or '@') || server.Port is < 1 or > 65535)
            throw new LibraryException($"{host}:{server.Port} isn't a server Uncloud can reach for {purpose} mail.", "mail_servers");
        var result = server with { Host = host };
        if (result.IsLoopback && !options.AllowsHere(result)) throw MailSignIn.NotHere(result, kind, options);
        return result;
    }
}

/// <summary>Signing in to an account's servers, and putting what they answer into words.</summary>
internal static class MailSignIn
{
    public static async Task<MailCheck> CheckAsync(MailProvider provider, MailServer imapServer, MailServer smtpServer,
        string username, string password, MailOptions options, CancellationToken cancellationToken)
    {
        MailCheck check;
        var alerts = new List<string>();
        // Async reads, and the TLS handshake, ignore the socket's own timeout. One limit covers finding the
        // server, the handshake and signing in. The caller's token still stops it at once; this one only runs out.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(options.Timeout);
        var token = budget.Token;
        using (var imap = new ImapClient())
        {
            try
            {
                await ConnectAsync(imap, provider, imapServer, options, token);
                imap.Alert += (_, e) => alerts.Add(e.Message);
                await imap.AuthenticateAsync(username, password, token);
                var folders = await imap.GetFoldersAsync(Personal(imap, provider, imapServer), StatusItems.None, subscribedOnly: false, token);
                await imap.Inbox.OpenAsync(FolderAccess.ReadOnly, token);
                check = new MailCheck(
                    imap.Capabilities.Contains("X-GM-EXT-1"),
                    imap.Capabilities.Contains(ImapCapability.Idle),
                    imap.Capabilities.Contains(ImapCapability.CondStore),
                    folders.Count);
                await Quietly(() => imap.DisconnectAsync(quit: true, CancellationToken.None));
            }
            catch (Exception error) when (error is not LibraryException && !cancellationToken.IsCancellationRequested)
            {
                throw Explain(error, provider, imapServer, "reading", alerts);
            }
        }

        using var smtp = new SmtpClient();
        try
        {
            await ConnectAsync(smtp, provider, smtpServer, options, token);
            if (!smtp.Capabilities.Contains(SmtpCapability.Authentication))
                throw new LibraryException(
                    $"{smtpServer.Host} doesn't let mail programs sign in to send, so Uncloud couldn't send as this account. " +
                    "Check which SMTP server your mail service says to use.", "mail_sign_in");
            await smtp.AuthenticateAsync(username, password, token);
            await Quietly(() => smtp.DisconnectAsync(quit: true, CancellationToken.None));
        }
        catch (Exception error) when (error is not LibraryException && !cancellationToken.IsCancellationRequested)
        {
            throw Explain(error, provider, smtpServer, "sending", []);
        }
        return check;
    }

    /// <summary>Where the account's own folders are: the server's personal namespace, which a server may fail to name.</summary>
    public static FolderNamespace Personal(ImapClient imap, MailProvider provider, MailServer server) =>
        imap.PersonalNamespaces.Count > 0
            ? imap.PersonalNamespaces[0]
            : throw new LibraryException(
                $"{provider.Named(server)} didn't say where this account's folders are, so Uncloud can't read them. " +
                (provider.Id == MailProviders.Proton ? LookAgain : "Check the IMAP server your mail service says to use."),
                "mail_sign_in");

    public static LibraryException ThisComputer(string kind) => new(
        $"The {kind} server is this computer itself, which Uncloud doesn't use as a mail server. Give the server your mail " +
        "service told you to use.", "mail_servers");

    public static LibraryException BridgeNotSetUp() => new(
        "Proton Mail works through Proton Mail Bridge on the Mac Uncloud runs on, and it isn't set up there. An " +
        "administrator sets it up in Settings, under Proton Mail.", "mail_bridge");

    /// <summary>Why a server on this computer can't be used: Bridge's ports while Bridge isn't trusted, or anything else.</summary>
    public static LibraryException NotHere(MailServer server, string kind, MailOptions options) =>
        options.Bridge is { IsTrusted: false } bridge && bridge.IsBridge(server) ? BridgeNotSetUp() : ThisComputer(kind);

    /// <summary>
    /// Reaches a server, with Uncloud's own certificate check. Where its name leads is what counts: a name that resolves
    /// to this computer is refused unless the host has pinned a certificate or it's Bridge, trusted, and then only those
    /// certificates are taken.
    /// The connection is made to the addresses checked, so the name can't be made to lead elsewhere in between.
    /// Proton's accounts are reached only while an administrator trusts Bridge, whatever the host's configuration pins:
    /// stopping Bridge in Settings stops them, and a pin is not accepted in place of the certificate Bridge was trusted with.
    /// </summary>
    public static async Task ConnectAsync(MailService service, MailProvider provider, MailServer server, MailOptions options,
        CancellationToken cancellationToken)
    {
        if (provider.Id == MailProviders.Proton && options.Bridge is not { IsTrusted: true }) throw BridgeNotSetUp();
        var addresses = IPAddress.TryParse(server.Host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(server.Host, cancellationToken);
        if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
        var local = server.IsLoopback || addresses.Any(MailServer.IsThisComputer);
        if (local && !options.AllowsHere(server)) throw NotHere(server, service is SmtpClient ? "SMTP" : "IMAP", options);

        var certificate = new MailCertificateCheck(server, options, local, provider.Id == MailProviders.Proton);
        service.ServerCertificateValidationCallback = certificate.Validate;
        service.Timeout = (int)options.Timeout.TotalMilliseconds;
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        // One limit for reaching the server, its greeting and the TLS handshake: async reads ignore the socket's own
        // timeout, so a server that accepts and then says nothing would otherwise hold whoever is connecting for good,
        // the copy of an account as much as somebody connecting one.
        using var connecting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connecting.CancelAfter(options.Timeout);
        try
        {
            await socket.ConnectAsync(local ? addresses.Where(MailServer.IsThisComputer).ToArray() : addresses, server.Port,
                connecting.Token);
            await service.ConnectAsync(socket, server.Host, server.Port, server.Socket, connecting.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            socket.Dispose();
            throw new TimeoutException($"{server} didn't answer in time.");
        }
        catch (SslHandshakeException) when (certificate.Refusal is { } refusal)
        {
            socket.Dispose();
            throw new LibraryException(refusal + " Uncloud didn't send it the password.", "mail_certificate");
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>For goodbyes: a server that has already hung up has nothing more to say.</summary>
    public static async Task Quietly(Func<Task> action)
    {
        try { await action(); }
        catch (Exception) { /* The work this tidied up after is done. */ }
    }

    /// <summary>What went wrong reaching or signing in to a server, in words somebody connecting their account can act on.</summary>
    public static LibraryException Explain(Exception error, MailProvider provider, MailServer server, string purpose,
        IReadOnlyList<string> alerts)
    {
        var said = string.Join(" ", alerts.Append(error.Message).Where(text => text.Length > 0).Distinct());
        var name = provider.Named(server);
        return error switch
        {
            AuthenticationException => Refused(said, provider, server, purpose),
            ImapCommandException imap when ImapOff(imap.ResponseText) || PlanWithoutImap(imap.ResponseText) =>
                Refused(imap.ResponseText, provider, server, purpose),
            SmtpCommandException smtp => new LibraryException(
                $"{name} answered {(int)smtp.StatusCode} when Uncloud tried to sign in for {purpose}: {smtp.Message}", "mail_sign_in"),
            ImapCommandException imap => new LibraryException(
                $"{name} answered {imap.Response} when Uncloud tried {purpose} mail: {imap.ResponseText}", "mail_sign_in"),
            SocketException socket => new LibraryException(Unreachable(socket, provider, server), "mail_unreachable"),
            // A handshake that was given up on looks like a TLS failure, but the cause is the time running out.
            SslHandshakeException handshake when GaveUp(handshake) => GaveUp(provider, server),
            SslHandshakeException when provider.Id == MailProviders.Proton => new LibraryException(
                $"Uncloud reached Proton Mail Bridge on port {server.Port} but couldn't start a secure connection: Bridge's " +
                $"settings may have changed. {LookAgain}", "mail_unreachable"),
            SslHandshakeException => new LibraryException(
                $"Uncloud reached {server.Host} on port {server.Port} but couldn't start a secure connection. Check the port, and " +
                "whether this server starts TLS at once or after STARTTLS.", "mail_unreachable"),
            ImapProtocolException or SmtpProtocolException when provider.Id == MailProviders.Proton => new LibraryException(
                $"What's on port {server.Port} didn't answer as Proton Mail Bridge should. {LookAgain}", "mail_unreachable"),
            ImapProtocolException or SmtpProtocolException => new LibraryException(
                $"{server} didn't answer as a mail server for {purpose} should. Check the server and port.", "mail_unreachable"),
            TimeoutException or OperationCanceledException or IOException => GaveUp(provider, server),
            _ => new LibraryException($"Uncloud couldn't connect for {purpose} mail: {error.Message}", "mail_unreachable"),
        };
    }

    private const string LookAgain = "An administrator can look for Bridge again in Settings, under Proton Mail.";

    private const string BridgeOpen =
        "Make sure Bridge is open on the Mac Uncloud runs on, and signed in. It only runs while somebody is logged in " +
        "to that Mac.";

    private static LibraryException Refused(string said, MailProvider provider, MailServer server, string purpose)
    {
        string words;
        if (Contains(said, "application-specific password", "app password", "app-specific password", "application specific password"))
            words = $"{provider.Name} wants an app password here, not your usual password. {provider.SignInHint}";
        else if (PlanWithoutImap(said))
            words = $"This {provider.Name} account's plan doesn't include IMAP, which Uncloud needs to keep a copy of its mail. " +
                    (provider.ImapHint ?? "A plan that includes it would work.");
        else if (ImapOff(said))
            words = "IMAP is turned off for this account, and Uncloud needs it to keep a copy of its mail. " +
                    (provider.ImapHint ?? "Turn it on in your mail service's settings, then try again.");
        else
            words = $"{provider.Named(server)} didn't accept that address and password for {purpose} mail. {provider.SignInHint}" +
                    (Generic(said) ? "" : $" It said: “{said}”");
        return new LibraryException(words, "mail_sign_in");
    }

    private static LibraryException GaveUp(MailProvider provider, MailServer server) => new(
        provider.Id == MailProviders.Proton
            ? $"Proton Mail Bridge didn't answer in time. {BridgeOpen}"
            : $"{server.Host} didn't answer in time. Check the server and port, or try again in a moment.", "mail_unreachable");

    /// <summary>Whether this failed because the time ran out, including when a handshake wraps that.</summary>
    private static bool GaveUp(Exception error)
    {
        for (var current = error; current is not null; current = current.InnerException)
            if (current is OperationCanceledException or TimeoutException) return true;
        return false;
    }

    private static bool ImapOff(string text) =>
        Contains(text, "not enabled for imap", "imap access is disabled", "imap is disabled", "enable imap", "imap access is not enabled",
            "imap is not enabled", "imap has been disabled", "yet to enable imap", "imap is turned off");

    private static bool PlanWithoutImap(string text) =>
        Contains(text, "imap") && Contains(text, "plan", "upgrade", "not available", "subscription");

    // "No such user" is Bridge's, for an address it isn't signed in to or a password it didn't make.
    private static bool Generic(string text) =>
        text.Length == 0 || Contains(text, "authentication failed", "invalid credentials", "not accepted", "authenticationfailed",
            "no such user");

    private static bool Contains(string text, params string[] phrases) =>
        phrases.Any(phrase => text.Contains(phrase, StringComparison.OrdinalIgnoreCase));

    private static string Unreachable(SocketException socket, MailProvider provider, MailServer server) => socket.SocketErrorCode switch
    {
        SocketError.ConnectionRefused or SocketError.TimedOut when provider.Id == MailProviders.Proton =>
            $"Proton Mail Bridge isn't answering on port {server.Port}. {BridgeOpen}",
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain =>
            $"Uncloud couldn't find {server.Host}. Check the server's name.",
        SocketError.ConnectionRefused =>
            $"{server.Host} refused a connection on port {server.Port}. Check the port.",
        SocketError.TimedOut =>
            $"{server.Host} didn't answer on port {server.Port}. Check the port, or try again in a moment.",
        _ => $"Uncloud couldn't reach {server.Host} on port {server.Port}: {socket.Message}",
    };
}
