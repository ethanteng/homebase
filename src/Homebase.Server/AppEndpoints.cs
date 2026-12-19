using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Apps;
using Homebase.Core.Mail;
using Microsoft.AspNetCore.Http.Features;

namespace Homebase.Server;

/// <summary>
/// Connected apps (docs/connected-apps.md): letting Claude, or another AI, search and read the mail somebody chooses.
/// What an app reaches is /mcp, with a key of its own, and /oauth/token, where it gets one; everything under /api here is
/// for the person whose apps they are, or the administrator, signed in as ever. An app is never a
/// <see cref="CurrentUser"/>, so no other route knows it from somebody not signed in at all.
/// </summary>
internal static class AppEndpoints
{
    internal const string CallerKey = "homebase.app";

    /// <summary>Where apps ask, and what their keys are for.</summary>
    private const string Mcp = "/mcp";
    private const string Token = "/oauth/token";
    /// <summary>The page that asks somebody whether to let an app in. It's the web app's own.</summary>
    private const string Ask = "/connect";
    private const string AboutMcp = "/.well-known/oauth-protected-resource";
    private const string AboutKeys = "/.well-known/oauth-authorization-server";

    public static void AddApps(this IServiceCollection services)
    {
        services.AddSingleton(new AppOptions());
        services.AddSingleton<ConnectedApps>();
        services.AddSingleton<AppClients>();
        services.AddSingleton<AppRequests>();
        services.AddSingleton<AppMail>();
        services.AddHttpContextAccessor();
        services.AddMcpServer(options =>
            {
                options.ServerInfo = new() { Name = "Uncloud", Version = typeof(AppEndpoints).Assembly.GetName().Version?.ToString(3) ?? "1" };
                options.ServerInstructions = AppTools.Instructions;
            })
            // Each request stands alone, with its own key checked: nothing is kept for an app between them.
            .WithHttpTransport(options => options.Stateless = true)
            .WithTools<AppTools>();
    }

    /// <summary>The address this Uncloud is open at for whoever is asking, which has been checked to be one of its own.</summary>
    private static string Here(HttpRequest request) => $"{request.Scheme}://{request.Host}";

    /// <summary>
    /// Keeps /mcp to apps with a key. One without is told where to get one, which is how connecting starts. No check of
    /// where a browser's request came from is needed, as there is for /api: it's the key that opens this, and a page
    /// elsewhere has none, nor does a browser send one by itself.
    /// </summary>
    public static void UseApps(this WebApplication app) => app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        var asking = path.StartsWithSegments(Mcp);
        if (!asking && !path.StartsWithSegments("/oauth") && !path.StartsWithSegments("/.well-known"))
        {
            await next(context);
            return;
        }
        context.Response.Headers.CacheControl = "no-store";
        var apps = context.RequestServices.GetRequiredService<ConnectedApps>();
        // Off, there's nothing here: not a sign-in page either, which is what any other address would answer with.
        if (!apps.On)
        {
            await Results.Problem("Apps can’t connect to this Uncloud. An admin can turn that on in Settings.", statusCode: 404).ExecuteAsync(context);
            return;
        }
        if (asking)
        {
            var said = context.Request.Headers.Authorization.ToString();
            var key = said.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? said[7..].Trim() : null;
            if (apps.Resolve(key) is not { } caller)
            {
                context.Response.Headers.WWWAuthenticate =
                    $"Bearer {(key is null ? "" : "error=\"invalid_token\", ")}resource_metadata=\"{Here(context.Request)}{AboutMcp}{Mcp}\", scope=\"{AppRequests.Scope}\"";
                await Results.Problem("Connect this app to Uncloud to continue.", statusCode: 401).ExecuteAsync(context);
                return;
            }
            if (!apps.Count(caller.App.Id))
            {
                context.Response.Headers.RetryAfter = "60";
                await Results.Problem("This app is asking too often. Wait a minute and try again.", statusCode: 429).ExecuteAsync(context);
                return;
            }
            context.Items[CallerKey] = caller;
            // Nothing an app asks is big. What it would send is refused before it's read.
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } most) most.MaxRequestBodySize = 256 * 1024;
        }
        await next(context);
    });

    /// <param name="address">Where other computers reach this Uncloud, or null while only its own network can.</param>
    public static void MapApps(this WebApplication app, Func<string?> address)
    {
        app.MapMcp(Mcp);
        app.MapGet("/.well-known/{**path}", () => Results.NotFound());
        app.MapMethods("/oauth/{**path}", ["GET", "POST"], () => Results.NotFound());

        // What an app reads first: what's at /mcp and who gives out its keys (RFC 9728), and how to ask them (RFC 8414).
        foreach (var path in new[] { AboutMcp, AboutMcp + Mcp })
            app.MapGet(path, (HttpRequest request) => Results.Json(new
            {
                resource = AppRequests.Resource(Here(request)),
                authorization_servers = new[] { Here(request) },
                scopes_supported = new[] { AppRequests.Scope },
                bearer_methods_supported = new[] { "header" },
                resource_name = "Uncloud",
            }));
        app.MapGet(AboutKeys, (HttpRequest request) => Results.Json(new
        {
            issuer = Here(request),
            authorization_endpoint = Here(request) + Ask,
            token_endpoint = Here(request) + Token,
            scopes_supported = new[] { AppRequests.Scope, "offline_access" },
            response_types_supported = new[] { "code" },
            response_modes_supported = new[] { "query" },
            grant_types_supported = new[] { "authorization_code", "refresh_token" },
            token_endpoint_auth_methods_supported = new[] { "none" },
            code_challenge_methods_supported = new[] { "S256" },
            client_id_metadata_document_supported = true,
            authorization_response_iss_parameter_supported = true,
        }));

        // An app trading its code for keys, or its last key for the next (RFC 6749). It proves itself with what it holds.
        app.MapPost(Token, async (HttpContext context, AppRequests requests, ConnectedApps apps) =>
        {
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } most) most.MaxRequestBodySize = 16 * 1024;
            if (!context.Request.HasFormContentType) return Refused("invalid_request");
            IFormCollection form;
            try { form = await context.Request.ReadFormAsync(context.RequestAborted); }
            catch (Exception error) when (error is InvalidDataException or BadHttpRequestException) { return Refused("invalid_request"); }
            string? One(string name) => form[name] is [var only] ? only : null;
            if (form["resource"].Any(resource => resource is { Length: > 0 } && !AppRequests.IsHere(resource, Here(context.Request))))
                return Refused("invalid_target");
            AppKeys? keys;
            try
            {
                switch (One("grant_type"))
                {
                    case "authorization_code":
                        keys = requests.Trade(One("code"), One("client_id"), One("redirect_uri"), One("code_verifier"));
                        break;
                    case "refresh_token":
                        keys = apps.Renew(One("refresh_token"), One("client_id"));
                        break;
                    default:
                        return Refused("unsupported_grant_type");
                }
            }
            // A mail account they chose was disconnected before the app came for its keys.
            catch (LibraryException error) when (error.Code == "not_found") { keys = null; }
            return keys is null
                ? Refused("invalid_grant")
                : Results.Json(new
                {
                    access_token = keys.Access,
                    token_type = "Bearer",
                    expires_in = (int)keys.Lasts.TotalSeconds,
                    refresh_token = keys.Renew,
                    scope = AppRequests.Scope,
                });
        });

        // ───────────── For the person ─────────────

        // Whether apps can be connected here, the address to give one, and those they have.
        app.MapGet("/api/apps", (HttpRequest request, CurrentUser user, ConnectedApps apps, MailPeople mail) => Results.Ok(new
        {
            on = apps.On,
            mail = mail.IsOn(user.Id),
            address = AppRequests.Resource((address() ?? Here(request)).TrimEnd('/')),
            // Claude and ChatGPT ask from their own computers, which only reach one that's open to the internet.
            reachable = address() is not null,
            apps = apps.On ? apps.For(user.Id).Select(Describe) : [],
        }));

        app.MapGet("/api/apps/{id}", (string id, CurrentUser user, ConnectedApps apps, MailAccountStore accounts) =>
            Results.Ok(Whole(apps.Find(user.Id, id), user, apps, accounts)));

        app.MapPatch("/api/apps/{id}", (string id, ChangeApp request, CurrentUser user, AppRequests requests, ConnectedApps apps, MailAccountStore accounts) =>
        {
            if (string.IsNullOrEmpty(request.Account) || request.On is not { } on)
                throw new LibraryException("Choose a mail account and whether the app may read it. Reload the page and try again.", "invalid");
            return Results.Ok(Whole(requests.SetMail(user.Id, id, request.Account, on), user, apps, accounts));
        });

        app.MapDelete("/api/apps/{id}", (string id, CurrentUser user, AppRequests requests) =>
        {
            requests.Disconnect(user.Id, id);
            return Results.Ok(new { disconnected = true });
        });

        // An app asking to be let in: what the page at /connect shows, from that page's own address. When it's the app that
        // asked wrongly, back is where to send the browser for it to hear so.
        app.MapGet("/api/apps/ask", async (HttpRequest request, CurrentUser user, AppRequests requests, ConnectedApps apps, MailAccountStore accounts,
            MailPeople mail, CancellationToken cancellationToken) =>
        {
            RequireOn(apps);
            AppRequest asked;
            try { asked = await requests.CheckAsync(name => request.Query[name], Here(request), cancellationToken); }
            catch (AppRefusedException refused) { return Results.Ok(new { back = refused.Back }); }
            var mine = mail.IsOn(user.Id) ? accounts.For(user.Id) : [];
            // What they chose the last time, for an app that's back; the only account there is, for somebody with one.
            var before = apps.FindClient(user.Id, asked.Client.Id)?.Mail ?? (mine.Count == 1 ? [mine[0].Id] : []);
            return Results.Ok(new
            {
                asked.Client.Name,
                asked.Client.Host,
                asked.OnThisComputer,
                mail = mail.IsOn(user.Id),
                accounts = mine.Select(account => Describe(account, before.Contains(account.Id))),
            });
        });

        app.MapPost("/api/apps/ask", async (AnswerApp answer, HttpRequest request, CurrentUser user, AppRequests requests, ConnectedApps apps,
            MailAccountStore accounts, MailPeople mail, CancellationToken cancellationToken) =>
        {
            RequireOn(apps);
            AppRequest asked;
            try { asked = await requests.CheckAsync(name => request.Query[name], Here(request), cancellationToken); }
            catch (AppRefusedException refused) { return Results.Ok(new { back = refused.Back }); }
            if (!answer.Allow) return Results.Ok(new { back = AppRequests.Refuse(asked) });
            if (!mail.IsOn(user.Id)) throw new LibraryException("Mail isn’t turned on for you. An admin can turn it on under People.", "forbidden");
            var chosen = (answer.Accounts ?? []).Distinct(StringComparer.Ordinal).ToList();
            if (chosen.Any(account => accounts.Find(user.Id, account) is null))
                throw new LibraryException("One of those mail accounts isn’t connected any more.", "not_found");
            return Results.Ok(new { back = requests.Allow(user.Id, asked, chosen) });
        });

        // ───────────── For an administrator ─────────────

        // The switch for the host, and who has connected something: not what, nor what it read.
        app.MapGet("/api/host/apps", (ConnectedApps apps, UserStore users) => Results.Ok(Host(apps, users, address())));
        app.MapPut("/api/host/apps", (TurnApps request, ConnectedApps apps, UserStore users) =>
        {
            apps.Turn(request.On);
            return Results.Ok(Host(apps, users, address()));
        });

        app.Services.GetRequiredService<ConnectedApps>().Tidy();
    }

    private static void RequireOn(ConnectedApps apps)
    {
        if (!apps.On) throw new LibraryException("Apps can’t connect to this Uncloud. An admin can turn that on in Settings.", "forbidden");
    }

    private static IResult Refused(string error) => Results.Json(new { error }, statusCode: 400);

    private static object Host(ConnectedApps apps, UserStore users, string? address) => new
    {
        apps.On,
        reachable = address is not null,
        people = apps.People().Select(id => users.Find(id)?.DisplayName).OfType<string>().Order(StringComparer.CurrentCultureIgnoreCase),
    };

    private static object Describe(ConnectedApp app) => new { app.Id, app.Name, app.Host, app.ConnectedAt, app.UsedAt, accounts = app.Mail.Count };

    private static object Describe(MailAccount account, bool on) => new { account.Id, account.Address, service = account.ProviderName, account.Color, on };

    private static object Whole(ConnectedApp app, CurrentUser user, ConnectedApps apps, MailAccountStore accounts) => new
    {
        app.Id,
        app.Name,
        app.Host,
        app.ConnectedAt,
        app.UsedAt,
        accounts = accounts.For(user.Id).Select(account => Describe(account, app.Mail.Contains(account.Id))),
        activity = apps.Activity(user.Id, app.Id),
    };
}

/// <summary>Which of the person's mail accounts an app can read from now on.</summary>
public sealed record ChangeApp(string? Account, bool? On);

/// <summary>Somebody's answer to an app asking to be let in, and for a yes, the mail accounts it can read.</summary>
public sealed record AnswerApp(bool Allow, IReadOnlyList<string>? Accounts = null);

public sealed record TurnApps(bool On);
