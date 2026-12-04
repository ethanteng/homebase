using Homebase.Core;
using Homebase.Core.Mail;

namespace Homebase.Server;

/// <summary>
/// /api/mail (docs/mail.md): each person's own mail accounts. Everything here works from the session's account and
/// nobody else's; somebody else's mail account answers as one that doesn't exist.
/// </summary>
internal static class MailEndpoints
{
    public static void MapMail(this WebApplication app)
    {
        // The services Uncloud knows the servers of, for a form to offer.
        app.MapGet("/api/mail/providers", () => Results.Ok(MailProviders.All.Select(provider => new
        {
            provider.Id,
            provider.Name,
            imap = Describe(provider.Imap),
            smtp = Describe(provider.Smtp),
            hint = provider.SignInHint,
        })));

        // The person's accounts, each with how far its copy has got.
        app.MapGet("/api/mail/accounts", (CurrentUser user, MailAccountStore accounts, MailEngine engine) =>
            Results.Ok(accounts.For(user.Id).Select(account => Describe(account, engine))));

        // Signs in to both servers before anything is kept, and says what went wrong in words if it can't. Copying
        // starts at once.
        app.MapPost("/api/mail/accounts", async (ConnectMail request, CurrentUser user, MailConnector connector, MailEngine engine,
            CancellationToken cancellationToken) =>
        {
            var (account, check) = await connector.ConnectAsync(user.Id, request.ToConnection(), cancellationToken);
            engine.Start(account);
            return Results.Ok(new { account = Describe(account, engine), gmail = check.IsGmail, folders = check.Folders });
        });

        // Disconnecting stops the account and forgets its password. Its copy stays unless keep=false says to delete it.
        app.MapDelete("/api/mail/accounts/{id}", async (string id, bool? keep, CurrentUser user, MailAccountStore accounts,
            MailEngine engine) =>
        {
            if (accounts.Find(user.Id, id) is null) throw new LibraryException("There’s no such mail account.", "not_found");
            await engine.StopAsync(id);
            accounts.Remove(user.Id, id);
            var deleted = keep == false;
            if (deleted) engine.StoreFor(user.Id).Delete(id);
            return Results.Ok(new { disconnected = true, copyDeleted = deleted });
        });
    }

    private static object Describe(MailAccount account, MailEngine engine)
    {
        var progress = engine.Progress(account);
        return new
        {
            account.Id,
            account.Address,
            provider = account.ProviderId,
            providerName = account.ProviderName,
            imap = Describe(account.Imap),
            smtp = Describe(account.Smtp),
            account.AddedAt,
            copy = new
            {
                state = progress.State.ToString().ToLowerInvariant(),
                progress.Messages,
                progress.Downloaded,
                progress.Bytes,
                // In Uncloud's own Trash: deleted at the provider, kept here for 30 days.
                inTrash = progress.Deleted,
                progress.Problem,
                progress.PausedUntil,
                progress.CheckedAt,
            },
        };
    }

    private static object? Describe(MailServer? server) => server is null
        ? null
        : new { server.Host, server.Port, security = server.Security == MailSecurity.Tls ? "tls" : "starttls" };
}

/// <summary>A server as a request gives it. Security is "tls" (from the start) or "starttls".</summary>
public sealed record MailServerRequest(string? Host, int? Port, string? Security);

/// <summary>Connecting a mail account: the address, its password, and the service or servers when Uncloud can't tell them.</summary>
public sealed record ConnectMail(
    string? Address,
    string? Password,
    string? Provider = null,
    MailServerRequest? Imap = null,
    MailServerRequest? Smtp = null,
    string? Username = null)
{
    internal MailConnection ToConnection() => new(Address, Password, Provider, Server(Imap, 993), Server(Smtp, 465), Username);

    private static MailServer? Server(MailServerRequest? request, int port)
    {
        if (request is null) return null;
        var security = (request.Security ?? "").Trim().ToLowerInvariant() switch
        {
            "" or "tls" or "ssl" => MailSecurity.Tls,
            "starttls" => MailSecurity.StartTls,
            _ => throw new LibraryException("A server's security is tls or starttls.", "mail_servers"),
        };
        return new MailServer(request.Host ?? "", request.Port ?? port, security);
    }
}
