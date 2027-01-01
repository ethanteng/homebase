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
        // The services Uncloud knows the servers of, for a form to offer. Proton's are wherever Bridge is, and it isn't
        // ready until an administrator has trusted Bridge.
        app.MapGet("/api/mail/providers", (MailBridge bridge) => Results.Ok(MailProviders.All.Select(provider =>
        {
            var proton = provider.Id == MailProviders.Proton;
            return new
            {
                provider.Id,
                provider.Name,
                imap = Describe(proton ? bridge.Current.Imap : provider.Imap),
                smtp = Describe(proton ? bridge.Current.Smtp : provider.Smtp),
                hint = provider.SignInHint,
                ready = !proton || bridge.IsTrusted,
            };
        })));

        // Proton Mail Bridge on this computer (docs/mail.md, Proton), which an administrator installs and signs in to
        // there, then trusts from Settings. Under /api/host, so only an administrator reaches any of it, and whether
        // mail is on for them doesn't matter. Looking for Bridge only connects to its ports for their certificate:
        // nobody's password is sent.
        app.MapGet("/api/host/mail/bridge", async (MailBridge bridge, MailAccountStore accounts, CancellationToken cancellationToken) =>
        {
            var current = bridge.Current;
            var look = current.IsTrusted
                ? await MailBridge.LookAsync(current.Imap.Port, current.Smtp.Port, cancellationToken)
                : null;
            return Results.Ok(Describe(current, accounts, look));
        });

        app.MapPost("/api/host/mail/bridge/look", async (LookForMailBridge request, MailBridge bridge,
            CancellationToken cancellationToken) =>
        {
            var current = bridge.Current;
            var look = await MailBridge.LookAsync(request.ImapPort ?? current.Imap.Port, request.SmtpPort ?? current.Smtp.Port,
                cancellationToken);
            return Results.Ok(Describe(look, current));
        });

        // Trusts Bridge as found on these ports now, with the certificate the administrator was shown: looked for again,
        // so what's trusted is what's there. Proton accounts move to these ports and start again.
        app.MapPut("/api/host/mail/bridge", async (TrustMailBridge request, MailBridge bridge, MailAccountStore accounts,
            MailEngine engine, MailOptions options, CancellationToken cancellationToken) =>
        {
            var current = bridge.Current;
            var look = await MailBridge.LookAsync(request.ImapPort ?? current.Imap.Port, request.SmtpPort ?? current.Smtp.Port,
                cancellationToken);
            if (!look.Answered)
                throw new LibraryException(
                    $"Proton Mail Bridge isn't responding on those ports. {look.Imap.Problem ?? look.Smtp.Problem}", "mail_bridge");
            var shown = (request.Certificates ?? []).Select(MailOptions.Fingerprint).ToHashSet(StringComparer.Ordinal);
            if (!shown.SetEquals(look.Certificates))
                throw new LibraryException(
                    "Bridge offered a different certificate from the one shown, so nothing was trusted. Look for Bridge again.",
                    "conflict");
            var trusted = bridge.Trust(
                new MailServer(MailBridge.Host, look.Imap.Port, look.Imap.Security!.Value),
                new MailServer(MailBridge.Host, look.Smtp.Port, look.Smtp.Security!.Value),
                look.Certificates, options.Clock.GetUtcNow());
            accounts.MoveTo(MailProviders.Proton, trusted.Imap, trusted.Smtp);
            await engine.RestartAtAsync(MailProviders.Proton);
            return Results.Ok(Describe(trusted, accounts, look));
        });

        // Stops trusting Bridge. Proton accounts stop copying and sending, and say why; what's copied stays, and they
        // carry on once Bridge is trusted again.
        app.MapDelete("/api/host/mail/bridge", async (MailBridge bridge, MailAccountStore accounts, MailEngine engine) =>
        {
            var stopped = bridge.StopUsing();
            await engine.RestartAtAsync(MailProviders.Proton);
            return Results.Ok(Describe(stopped, accounts, null));
        });

        // The person's accounts, each with how far its copy has got.
        // With the other addresses each may send as, and what checking them found.
        app.MapGet("/api/mail/accounts", (CurrentUser user, MailAccountStore accounts, MailEngine engine) =>
        {
            var aliases = engine.AliasesFor(user.Id);
            var signatures = accounts.SignaturesFor(user.Id);
            return Results.Ok(accounts.For(user.Id).Select(account =>
                Describe(account, engine, aliases[account.Id], accounts.RemovalOf(account.Id), signatures.GetValueOrDefault(account.Id))));
        });

        // Changes an account's settings. removal says whether its mail is taken off the provider's server once Uncloud
        // has a safe copy (docs/mail.md, Removing mail from the provider): {"unit": "never"}, or a number of hours, days,
        // weeks, months or years after each message arrived, 0 being right away. Refused while backups are off. color is
        // what the apps mark it with, one of MailColors (docs/mail.md, Account colors).
        app.MapPatch("/api/mail/accounts/{id}", (string id, UpdateMailAccount request, CurrentUser user, MailAccountStore accounts,
            MailEngine engine) =>
        {
            var account = accounts.Find(user.Id, id) ?? throw new LibraryException("There’s no such mail account.", "not_found");
            if (request.Color is not null) account = accounts.SetColor(account, request.Color);
            var removal = request.Removal is { } asked
                ? engine.SetRemoval(account, MailRemoval.Choose(asked.Unit, asked.Amount))
                : accounts.RemovalOf(account.Id);
            return Results.Ok(Describe(account, engine, engine.Aliases(account), removal, accounts.Signatures(account)));
        });

        // What goes below a message from one of the account's addresses (docs/mail.md, Signatures): its own address, or one
        // of its aliases. As HTML, from the web app, or as words and pictures, from the iPhone app; replies says whether
        // replies and forwards get it too. Deleted, its own address has none, and an alias uses the account's again.
        app.MapPut("/api/mail/accounts/{id}/signatures/{address}", (string id, string address, MailSignatureRequest request,
            CurrentUser user, MailAccountStore accounts, MailEngine engine) =>
        {
            var account = accounts.Find(user.Id, id) ?? throw new LibraryException("There’s no such mail account.", "not_found");
            engine.SetSignature(account, address, request.Html, request.Text, request.Pictures, request.Replies ?? true);
            return Results.Ok(Describe(account, engine, engine.Aliases(account), accounts.RemovalOf(account.Id), accounts.Signatures(account)));
        });
        app.MapDelete("/api/mail/accounts/{id}/signatures/{address}", (string id, string address, CurrentUser user,
            MailAccountStore accounts, MailEngine engine) =>
        {
            var account = accounts.Find(user.Id, id) ?? throw new LibraryException("There’s no such mail account.", "not_found");
            accounts.RemoveSignature(account, address);
            return Results.Ok(Describe(account, engine, engine.Aliases(account), accounts.RemovalOf(account.Id), accounts.Signatures(account)));
        });

        // A picture for a signature, as the request body: a PNG, JPEG or GIF, small enough to go with every message. A
        // signature names it by the url this gives back, and it goes inside each message that has it.
        app.MapPost("/api/mail/pictures", async (HttpContext context, CurrentUser user, MailEngine engine,
            CancellationToken cancellationToken) =>
        {
            var picture = await engine.SavePictureAsync(user.Id, context.Request.Body, cancellationToken);
            return Results.Ok(new { picture.Id, url = MailSignatures.PictureUrl(picture.Id), picture.Type, picture.Size });
        });
        app.MapGet("/api/mail/pictures/{id}", (string id, HttpContext context, CurrentUser user, MailEngine engine) =>
        {
            var picture = engine.StoreFor(user.Id).Picture(id) ?? throw new LibraryException("That picture isn’t here any more.", "not_found");
            Seal(context, "private, max-age=86400");
            return Results.File(picture.Path, picture.Type);
        });

        // What a removal setting would take off the server, asked before it's saved: messages copied, which go after the
        // next backup, and those still to copy, which follow. With whether backups are on, which it needs.
        app.MapGet("/api/mail/accounts/{id}/removal", (string id, string? unit, int? amount, CurrentUser user, MailAccountStore accounts,
            MailEngine engine) =>
        {
            var account = accounts.Find(user.Id, id) ?? throw new LibraryException("There’s no such mail account.", "not_found");
            var chosen = unit is null ? accounts.RemovalOf(account.Id) : MailRemoval.Choose(unit, amount);
            var (copied, notCopied) = engine.RemovalCount(account, chosen);
            return Results.Ok(new { backups = engine.BackupsOn, messages = copied, notCopied });
        });

        // Signs in to both servers before anything is kept, and says what went wrong in words if it can't. Copying
        // starts at once.
        app.MapPost("/api/mail/accounts", async (ConnectMail request, CurrentUser user, MailConnector connector, MailEngine engine,
            CancellationToken cancellationToken) =>
        {
            var (account, check) = await connector.ConnectAsync(user.Id, request.ToConnection(), cancellationToken);
            // As their accounts start when mail is turned on for them: one turned off meanwhile doesn't start.
            engine.StartFor(user.Id);
            return Results.Ok(new { account = Describe(account, engine, [], MailRemoval.Off, null), gmail = check.IsGmail, folders = check.Folders });
        });

        // Another address the account may send as (docs/mail.md, Sending as an alias), with a name to send it under if
        // it isn't the person's own. Checked at once, in the background, by sending the account a message from it.
        app.MapPost("/api/mail/accounts/{id}/aliases", (string id, AddMailAlias request, CurrentUser user, MailAccountStore accounts,
            MailEngine engine, MailOptions options) =>
        {
            var account = accounts.Find(user.Id, id) ?? throw new LibraryException("There’s no such mail account.", "not_found");
            var alias = accounts.AddAlias(account, request.Address, request.Name, options.Clock.GetUtcNow());
            return Results.Ok(Describe(engine.CheckAlias(account, alias.Address, user.Account.DisplayName)));
        });

        // Checks again whether the account can send as one of its aliases. Nothing more while it's being checked already.
        app.MapPost("/api/mail/accounts/{id}/aliases/{address}/check", (string id, string address, CurrentUser user,
            MailAccountStore accounts, MailEngine engine) =>
        {
            var account = accounts.Find(user.Id, id) ?? throw new LibraryException("There’s no such mail account.", "not_found");
            return Results.Ok(Describe(engine.CheckAlias(account, address, user.Account.DisplayName)));
        });

        app.MapDelete("/api/mail/accounts/{id}/aliases/{address}", (string id, string address, CurrentUser user, MailAccountStore accounts) =>
        {
            if (accounts.Find(user.Id, id) is null || !accounts.RemoveAlias(id, address))
                throw new LibraryException("That account doesn’t send as that address.", "not_found");
            return Results.Ok(new { removed = true });
        });

        // Disconnecting stops the account and forgets its password. Its copy stays unless keep=false says to delete it,
        // which it can say later too, of a copy kept when its account was disconnected.
        app.MapDelete("/api/mail/accounts/{id}", async (string id, bool? keep, CurrentUser user, MailAccountStore accounts,
            MailEngine engine) =>
        {
            var connected = accounts.Find(user.Id, id) is not null;
            if (connected)
            {
                await engine.StopAsync(id);
                accounts.Remove(user.Id, id);
            }
            var deleted = keep == false && await engine.DeleteCopyAsync(user.Id, id);
            if (!connected && !deleted) throw new LibraryException("There’s no such mail account.", "not_found");
            return Results.Ok(new { disconnected = connected, copyDeleted = keep == false });
        });

        // Reading. Everything comes from the person's own copy, so a kept copy of a disconnected account is read too.
        // Every mailbox: all accounts' together, then each account's own, with what's unread.
        app.MapGet("/api/mail/mailboxes", (CurrentUser user, MailAccountStore accounts, MailEngine engine) =>
            Results.Ok(engine.ReaderFor(user.Id).Mailboxes(accounts.For(user.Id))));

        // A page of a mailbox's conversations, newest first. q narrows it to those that match.
        // ids= asks about those conversations alone, for a list catching up on what it shows further down. unread=true is
        // for those with something unread alone, as Home shows.
        app.MapGet("/api/mail/conversations", (string? mailbox, string? q, string? before, int? limit, string? ids, bool? unread,
            CurrentUser user, MailEngine engine) =>
            Results.Ok(engine.ReaderFor(user.Id).Conversations(mailbox ?? MailRoles.Inbox, Query(q), before, limit ?? 50, Ids(ids), unread == true)));

        app.MapGet("/api/mail/conversations/{id:long}", async (long id, CurrentUser user, MailEngine engine,
            CancellationToken cancellationToken) =>
            Results.Ok(await engine.OpenAsync(user.Id, id, cancellationToken)));

        // Across all the person's accounts, or within one mailbox.
        app.MapGet("/api/mail/search", (string? q, string? mailbox, string? before, int? limit, string? ids, CurrentUser user,
            MailEngine engine) =>
            Results.Ok(engine.ReaderFor(user.Id).Conversations(mailbox, Query(q) ?? "", before, limit ?? 50, Ids(ids))));

        // People to offer while an address is typed in To, Cc or Bcc: from the person's own mail, whose name or address
        // starts with each word of q, those they've written to first. Never their own addresses.
        app.MapGet("/api/mail/people", (string? q, int? limit, CurrentUser user, MailAccountStore accounts, MailEngine engine) =>
        {
            var mine = accounts.For(user.Id);
            var own = mine.Select(account => account.Address)
                .Concat(engine.AliasesFor(user.Id).SelectMany(group => group).Select(alias => alias.Address))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Results.Ok(engine.ReaderFor(user.Id).People(q, own, limit ?? MailReader.MostSuggested));
        });

        // A message to show, for the web app's frame: its HTML cleaned, or its text. With pictures=true, the pictures it
        // asks for from the internet are shown, as the host's own copies. The page gets a policy of its own in place of
        // the app's: framed by the app alone, no scripts, its own inline styles, and nothing loaded from anywhere but
        // the host. It's same-origin so its pictures are asked for with the person's session, which is safe only
        // because nothing in it can run.
        app.MapGet("/api/mail/messages/{id:long}/body", async (long id, bool? pictures, HttpContext context, CurrentUser user,
            MailEngine engine, CancellationToken cancellationToken) =>
        {
            var html = await engine.ReaderFor(user.Id).BodyAsync(id, pictures == true, cancellationToken);
            context.Response.Headers["Content-Security-Policy"] = MessagePolicy;
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Content(html, "text/html; charset=utf-8");
        });

        // One of a message's parts by its number: an attachment to download, or a picture the message was sent with.
        app.MapGet("/api/mail/messages/{id:long}/attachments/{part:int}", async (long id, int part, HttpContext context,
            CurrentUser user, MailEngine engine, CancellationToken cancellationToken) =>
        {
            var content = await engine.ReaderFor(user.Id).PartAsync(id, part, cancellationToken);
            Seal(context, "private, max-age=3600");
            return Results.File(content.Content, content.Type, content.Name);
        });

        // A picture from the internet the message asks for, fetched by the host now, so the sender sees the host's
        // address at most. Only pictures the message itself names, by their number in it.
        app.MapGet("/api/mail/messages/{id:long}/pictures/{number:int}", async (long id, int number, HttpContext context,
            CurrentUser user, MailEngine engine, CancellationToken cancellationToken) =>
        {
            var picture = await engine.ReaderFor(user.Id).PictureAsync(id, number, cancellationToken);
            Seal(context, "private, max-age=86400");
            // Shown by the message's img all the same; opened on its own (an SVG, say), it's downloaded, not a page.
            return Results.File(picture.Content, picture.Type, $"picture-{number + 1}");
        });

        // Read, unread, flag, unflag, archive, delete, restore, forget (delete forever, from Trash), spam, notspam, move (to
        // folder) or label/unlabel (with label), for messages and whole conversations at once. Done in the copy at once,
        // and at the provider at its next look.
        app.MapPost("/api/mail/messages/actions", (MailActionRequest request, CurrentUser user, MailAccountStore accounts,
            MailEngine engine) =>
            Results.Ok(engine.Act(user.Id, accounts.For(user.Id), (request.Action ?? "").Trim().ToLowerInvariant(),
                request.Messages ?? [], request.Conversations ?? [], request.Folder ?? request.Label)));

        // A file to attach to a message being written, as the request body; name says what it's called. Sending names it
        // by the id this gives back. One not sent within a day is let go of.
        app.MapPost("/api/mail/uploads", async (string? name, HttpContext context, CurrentUser user, MailEngine engine,
            CancellationToken cancellationToken) =>
            Results.Ok(await engine.UploadAsync(user.Id, context.Request.Body, name, context.Request.ContentType, cancellationToken)));

        // A new message, a reply (inReplyTo) or a forward (forward), sent as one of the person's own accounts, with their
        // name on it.
        app.MapPost("/api/mail/send", async (MailDraft draft, CurrentUser user, MailAccountStore accounts, MailEngine engine,
            CancellationToken cancellationToken) =>
            Results.Ok(await engine.SendAsync(user.Id, accounts.For(user.Id), user.Account.DisplayName, draft, cancellationToken)));

        // Drafts, kept on the host as they're written until they're sent or thrown away. Not in the copy's index: a file
        // each beside it, so a rebuilt index or a backup put back keeps them.
        app.MapGet("/api/mail/drafts", (CurrentUser user, MailEngine engine) => Results.Ok(engine.Drafts(user.Id)));
        app.MapGet("/api/mail/drafts/{id}", (string id, CurrentUser user, MailEngine engine) =>
            Results.Ok(engine.Draft(user.Id, id)));
        app.MapPost("/api/mail/drafts", (MailDraftWrite draft, CurrentUser user, MailEngine engine, MailOptions options) =>
            Results.Ok(engine.StoreFor(user.Id).SaveDraft(null, draft, options.Clock.GetUtcNow())));
        app.MapPut("/api/mail/drafts/{id}", (string id, MailDraftWrite draft, CurrentUser user, MailEngine engine, MailOptions options) =>
            Results.Ok(engine.StoreFor(user.Id).SaveDraft(id, draft, options.Clock.GetUtcNow())));
        app.MapDelete("/api/mail/drafts/{id}", (string id, CurrentUser user, MailEngine engine) =>
        {
            if (!engine.StoreFor(user.Id).DeleteDraft(id)) throw new LibraryException("That draft isn’t here any more.", "not_found");
            return Results.Ok(new { deleted = true });
        });

        // The phone this session is signed in on, to tell when new mail comes (docs/mail.md, Notifications): the push
        // address Apple gave the app there, and whether it's a build from Xcode, which Apple's sandbox reaches. One for
        // each session, gone with it, and removed by the app when notifications are turned off there.
        app.MapPut("/api/mail/device", (MailDeviceRequest request, CurrentUser user, MailDevices devices, MailOptions options) =>
        {
            devices.Register(user.Id, user.Token, request.Token ?? "", request.Sandbox == true, options.Clock.GetUtcNow());
            return Results.Ok(new { registered = true });
        });
        app.MapDelete("/api/mail/device", (CurrentUser user, MailDevices devices) =>
            Results.Ok(new { removed = devices.Forget(user.Token) }));

        // What changed since the cursor an earlier answer gave. With wait, up to 30 seconds go by before it answers
        // that nothing has, so the web app can stay current by asking again each time it's answered.
        app.MapGet("/api/mail/changes", async (long? since, int? wait, CurrentUser user, MailEngine engine,
            CancellationToken cancellationToken) =>
        {
            var reader = engine.ReaderFor(user.Id);
            var until = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(wait ?? 0, 0, 30));
            while (true)
            {
                var next = engine.NextChange(user.Id);
                var changes = reader.Changes(since);
                var left = until - DateTimeOffset.UtcNow;
                if (since is null || changes.Conversations.Count > 0 || changes.Many || changes.Reset || left <= TimeSpan.Zero)
                    return Results.Ok(changes);
                // Asked again every few seconds whatever happens, for a change that came some other way.
                try { await next.WaitAsync(Shortest(left, TimeSpan.FromSeconds(5)), cancellationToken); }
                catch (TimeoutException) { }
            }
        });
    }

    /// <summary>A message shown in the web app's frame.</summary>
    private const string MessagePolicy =
        "sandbox allow-same-origin allow-popups allow-popups-to-escape-sandbox; default-src 'none'; img-src 'self' data:; " +
        "style-src 'unsafe-inline'; font-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'self'";

    /// <summary>
    /// Something somebody sent, served as itself: if it's opened rather than downloaded or shown as a picture, it's a
    /// page of its own where nothing runs and nothing loads. Kept in the browser for a while, since a message's parts
    /// don't change, but apart for each person: every copy numbers its messages from the start, so one person's
    /// attachment is the same address as another's, and this computer's browser would otherwise hand the first
    /// person's to whoever signed in next.
    /// </summary>
    private static void Seal(HttpContext context, string cacheControl)
    {
        context.Response.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'";
        context.Response.Headers.CacheControl = cacheControl;
        context.Response.Headers.Vary = "Cookie";
    }

    private static string? Query(string? q) => string.IsNullOrWhiteSpace(q) ? null : q.Trim();

    /// <summary>Conversations named by their ids, comma between, or null when none are named.</summary>
    private static IReadOnlyCollection<long>? Ids(string? ids)
    {
        if (ids is null) return null;
        var parsed = new HashSet<long>();
        foreach (var part in ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (long.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id))
                parsed.Add(id);
            else throw new LibraryException("Conversations are named by their numbers, a comma between.", "invalid");
        return parsed;
    }

    private static TimeSpan Shortest(TimeSpan one, TimeSpan other) => one < other ? one : other;

    private static object Describe(MailAlias alias, MailSignature? signature = null) => new
    {
        alias.Address,
        alias.Name,
        alias.State,
        alias.Detail,
        alias.CheckedAt,
        // Its own signature, empty for none; null while it uses its account's.
        signature = Describe(signature),
    };

    private static object? Describe(MailSignature? signature) => signature is null ? null : new
    {
        signature.Html,
        signature.Text,
        signature.Replies,
        pictures = signature.Pictures.Select(picture => new { picture.Id, picture.Width, picture.Alt }),
    };

    private static object Describe(MailAccount account, MailEngine engine, IEnumerable<MailAlias> aliases, MailRemoval removal,
        IReadOnlyDictionary<string, MailSignature>? signatures)
    {
        var progress = engine.Progress(account);
        return new
        {
            account.Id,
            account.Address,
            aliases = aliases.Select(alias => Describe(alias, signatures?.GetValueOrDefault(alias.Address))),
            // What goes below a message from its own address, or null for nothing.
            signature = Describe(signatures?.GetValueOrDefault(account.Address)),
            provider = account.ProviderId,
            providerName = account.ProviderName,
            // The provider as a sentence names it: "Remove from Gmail".
            account.ServiceName,
            // What the apps mark it with: one of MailColors, chosen or given when it was connected.
            account.Color,
            // Whether its mail is taken off the provider's server, how long after it arrives, and since when.
            removal = new { removal.Unit, removal.Amount, removal.Since },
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
                // Taken off the provider's server by Uncloud: here alone, so deleting the copy deletes them for good.
                progress.OnlyInUncloud,
                progress.Problem,
                progress.PausedUntil,
                progress.CheckedAt,
            },
        };
    }

    private static object Describe(MailBridgeSettings bridge, MailAccountStore accounts, MailBridgeLook? look) => new
    {
        trusted = bridge.IsTrusted,
        imap = Describe(bridge.Imap),
        smtp = Describe(bridge.Smtp),
        bridge.Certificates,
        bridge.TrustedAt,
        // Everybody's Proton accounts, which all go through Bridge.
        accounts = accounts.At(MailProviders.Proton).Count,
        look = look is null ? null : Describe(look, bridge),
    };

    private static object Describe(MailBridgeLook look, MailBridgeSettings bridge) => new
    {
        look.Answered,
        imap = Describe(look.Imap),
        smtp = Describe(look.Smtp),
        look.Certificates,
        // What's there now is what's trusted: the same certificates, on the same ports, starting TLS the same way.
        trusted = look.Answered && bridge.IsTrusted
            && look.Certificates.All(certificate => bridge.Certificates.Contains(certificate, StringComparer.Ordinal))
            && Same(look.Imap, bridge.Imap) && Same(look.Smtp, bridge.Smtp),
    };

    private static bool Same(MailBridgeFound found, MailServer server) => found.Port == server.Port && found.Security == server.Security;

    private static object Describe(MailBridgeFound found) => new
    {
        found.Port,
        security = found.Security switch
        {
            MailSecurity.Tls => "tls",
            MailSecurity.StartTls => "starttls",
            _ => null,
        },
        found.Certificate,
        found.Problem,
    };

    private static object? Describe(MailServer? server) => server is null
        ? null
        : new { server.Host, server.Port, security = server.Security == MailSecurity.Tls ? "tls" : "starttls" };
}

/// <summary>Where to look for Proton Mail Bridge on this computer: the ports it's set to, if not those Uncloud knows.</summary>
public sealed record LookForMailBridge(int? ImapPort = null, int? SmtpPort = null);

/// <summary>Trusting Bridge on these ports with the certificates the administrator was shown there.</summary>
public sealed record TrustMailBridge(int? ImapPort = null, int? SmtpPort = null, string[]? Certificates = null);

/// <summary>The phone a session is signed in on: its push address from Apple, and whether Apple's sandbox reaches it.</summary>
public sealed record MailDeviceRequest(string? Token, bool? Sandbox = null);

/// <summary>Changes to a mail account's settings. What's left out stays as it is.</summary>
public sealed record UpdateMailAccount(MailRemovalRequest? Removal = null, string? Color = null);

/// <summary>
/// Whether mail is taken off the provider's server once Uncloud has a safe copy: unit never, or hours, days, weeks, months
/// or years after it arrived, as many as amount; 0 is right away.
/// </summary>
public sealed record MailRemovalRequest(string? Unit, int? Amount = null);

/// <summary>Another address a mail account may send as, and the name to send it under, if not the person's own.</summary>
public sealed record AddMailAlias(string? Address, string? Name = null);

/// <summary>A signature: as HTML, or as words with pictures below them, and whether replies and forwards get it.</summary>
public sealed record MailSignatureRequest(string? Html = null, string? Text = null, MailSignaturePicture[]? Pictures = null,
    bool? Replies = null);

/// <summary>Something to do to messages, and to every message of the conversations named.</summary>
/// <param name="Folder">Where to move them, for move.</param>
/// <param name="Label">Which Gmail label, for label and unlabel.</param>
public sealed record MailActionRequest(string? Action, long[]? Messages, long[]? Conversations, string? Folder = null, string? Label = null);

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
