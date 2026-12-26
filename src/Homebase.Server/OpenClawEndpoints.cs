using Homebase.Core;
using Homebase.Core.Home;
using Microsoft.AspNetCore.Http.Features;

namespace Homebase.Server;

/// <summary>
/// Somebody's own OpenClaw, talked to from Home (docs/openclaw.md). What OpenClaw reaches is /openclaw, with a key of its
/// own; everything under /api here is for the person whose it is, signed in as ever. It's never a <see cref="CurrentUser"/>,
/// so no other route knows it from somebody not signed in at all.
/// </summary>
internal static class OpenClawEndpoints
{
    private const string Door = "/openclaw";
    private const string CallerKey = "homebase.openclaw";
    private const string NeedsHttps = "Open your Uncloud over HTTPS to connect OpenClaw. Use its secure remote access address or a trusted HTTPS proxy.";
    /// <summary>The longest anything waits here before it's answered that there's nothing new.</summary>
    private const int LongestWait = 30;
    /// <summary>How often something waiting looks again whatever happens: for a key that's no good any more, or an OpenClaw that's gone.</summary>
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Keeps /openclaw to those with a key, but for the package it's installed from and where a code is traded for one. What's
    /// refused says it's Uncloud that refuses it: OpenClaw gives up only for that, and tries again for anything else.
    /// </summary>
    public static void UseOpenClaw(this WebApplication app) => app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        if (!path.StartsWithSegments(Door)) { await next(context); return; }
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            await Refuse(context, 403, NeedsHttps);
            return;
        }
        // A long reply is the most it has to send. What's bigger is refused before it's read.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } most) most.MaxRequestBodySize = 1024 * 1024;
        var claw = context.RequestServices.GetRequiredService<OpenClaw>();
        try
        {
            if (!path.Equals(Door + "/uncloud.tgz") && !path.Equals(Door + "/connect"))
            {
                if (claw.Resolve(Key(context.Request)) is not { } caller)
                {
                    await Refuse(context, 401, "This OpenClaw isn’t connected to Uncloud any more. Get a new code from the OpenClaw card on Home.");
                    return;
                }
                if (!claw.Count(caller))
                {
                    context.Response.Headers.RetryAfter = "60";
                    await Refuse(context, 429, "OpenClaw is asking too often. Wait a minute and try again.");
                    return;
                }
                context.Items[CallerKey] = caller;
            }
            await next(context);
            // What it sent couldn't be read, which sending it again won't change.
            if (!context.Response.HasStarted && context.Response.StatusCode is 400 or 413 or 415)
                await Refuse(context, context.Response.StatusCode, "Uncloud couldn’t read that.");
        }
        // The same, as it's told of in development.
        catch (BadHttpRequestException error) when (!context.Response.HasStarted)
        {
            await Refuse(context, error.StatusCode, "Uncloud couldn’t read that.");
        }
        catch (LibraryException error) when (!context.Response.HasStarted)
        {
            await Refuse(context, error.Code switch { "not_connected" => 401, "not_found" => 404, "conflict" => 409, "too_many_attempts" => 429, _ => 400 }, error.Message);
        }
    });

    private static string? Key(HttpRequest request)
    {
        var said = request.Headers.Authorization.ToString();
        return said.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? said[7..].Trim() : null;
    }

    private static Task Refuse(HttpContext context, int status, string detail) =>
        Results.Json(new { uncloud = true, detail }, statusCode: status).ExecuteAsync(context);

    private static OpenClawCaller Caller(HttpContext context) => (OpenClawCaller)context.Items[CallerKey]!;

    /// <param name="address">The preferred address where other computers reach this Uncloud.</param>
    public static void MapOpenClaw(this WebApplication app, Func<HttpRequest, string> address)
    {
        // ───────────── For OpenClaw ─────────────

        app.MapGet(Door + "/uncloud.tgz", () => Results.File(OpenClawPlugin.Package, "application/gzip", "uncloud.tgz"));

        app.MapPost(Door + "/connect", (ClawConnect request, HttpContext context, OpenClaw claw) =>
        {
            claw.Connect(request.Code, request.Key, request.Name, request.Version, context.Connection.RemoteIpAddress?.ToString() ?? "");
            return Results.Ok(new { connected = true });
        });

        app.MapGet(Door + "/next", async (string? run, string? seen, int? wait, HttpContext context, OpenClaw claw) =>
        {
            var caller = Caller(context);
            var until = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(wait ?? 0, 0, LongestWait));
            using var here = claw.Waits(caller);
            while (true)
            {
                var next = claw.NextForIt(caller.UserId);
                if (claw.Next(caller, run, seen) is { } now) return Results.Ok(now);
                var left = until - DateTimeOffset.UtcNow;
                if (left <= TimeSpan.Zero) return Results.Ok(new OpenClawNext(seen!, [], [], []));
                try { await next.WaitAsync(left < Look ? left : Look, context.RequestAborted); }
                catch (TimeoutException) { }
                // Disconnected while it waited, or its person turned off.
                if (claw.Resolve(Key(context.Request)) is null)
                    return Results.Json(new { uncloud = true, detail = "This OpenClaw isn’t connected to Uncloud any more." }, statusCode: 401);
            }
        });

        app.MapPost(Door + "/take", (ClawTake request, HttpContext context, OpenClaw claw) =>
        {
            var caller = Caller(context);
            return Results.Ok(new { message = new { request.Id, text = claw.Take(caller, request.Run, request.Id), from = caller.PersonName } });
        });

        app.MapPost(Door + "/say", (ClawSay request, HttpContext context, OpenClaw claw) =>
        {
            claw.Say(Caller(context), request.Run, request.Id, request.To, request.Text, request.Doing, request.Done);
            return Results.Ok(new { said = true });
        });

        app.MapPost(Door + "/finish", (ClawEnd request, HttpContext context, OpenClaw claw) =>
        {
            claw.Finish(Caller(context), request.Run, request.Id, request.How);
            return Results.Ok(new { finished = true });
        });

        app.MapPost(Door + "/ask", (ClawAsk request, HttpContext context, OpenClaw claw) =>
        {
            claw.Ask(Caller(context), request.Run, request.Id, request.Command, request.Folder, request.Lasts);
            return Results.Ok(new { asked = true });
        });

        app.MapPost(Door + "/settle", (ClawEnd request, HttpContext context, OpenClaw claw) =>
        {
            claw.Settle(Caller(context), request.Id, request.How);
            return Results.Ok(new { settled = true });
        });

        // Not the web app's page, which is what any other address would answer with.
        app.MapFallback(Door + "/{**path}", () => Results.Json(new { uncloud = true, detail = "There’s nothing here." }, statusCode: 404));

        // ───────────── For the person ─────────────

        // What's different since the cursor an earlier answer gave. With wait, it isn't answered until something is.
        app.MapGet("/api/home/openclaw", async (string? since, int? wait, CurrentUser user, OpenClaw claw, CancellationToken cancellationToken) =>
        {
            var until = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(wait ?? 0, 0, LongestWait));
            while (true)
            {
                var next = claw.NextForPerson(user.Id);
                var changes = claw.Changes(user.Id, since);
                var left = until - DateTimeOffset.UtcNow;
                if (changes.Cursor != since || left <= TimeSpan.Zero) return Results.Ok(changes);
                try { await next.WaitAsync(left < Look ? left : Look, cancellationToken); }
                catch (TimeoutException) { }
            }
        });

        app.MapGet("/api/home/openclaw/before", (long number, CurrentUser user, OpenClaw claw) => Results.Ok(new { messages = claw.Before(user.Id, number) }));

        app.MapPost("/api/home/openclaw", (SendClaw request, CurrentUser user, OpenClaw claw) => Results.Ok(claw.Send(user.Id, request.Id, request.Text)));

        app.MapPost("/api/home/openclaw/{id}/stop", (string id, CurrentUser user, OpenClaw claw) =>
        {
            claw.Stop(user.Id, id);
            return Results.Ok(new { stopped = true });
        });

        app.MapPost("/api/home/openclaw/{id}/decide", (string id, DecideClaw request, CurrentUser user, OpenClaw claw) =>
        {
            claw.Decide(user.Id, id, request.Allow);
            return Results.Ok(new { decided = true });
        });

        app.MapPost("/api/home/openclaw/code", (HttpRequest request, CurrentUser user, OpenClaw claw) =>
        {
            if (!request.IsHttps) return Results.Problem(NeedsHttps, statusCode: 403);
            request.HttpContext.Response.Headers.CacheControl = "no-store";
            var preferred = address(request);
            var secureAddress = Uri.TryCreate(preferred, UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
                ? uri.GetLeftPart(UriPartial.Authority)
                : $"https://{request.Host.ToUriComponent()}";
            var (code, expires) = claw.NewCode(user.Id);
            return Results.Ok(new { code, expires, address = secureAddress });
        });

        app.MapDelete("/api/home/openclaw", (CurrentUser user, OpenClaw claw) =>
        {
            claw.Disconnect(user.Id);
            return Results.Ok(new { disconnected = true });
        });
    }
}

public sealed record ClawConnect(string? Code = null, string? Key = null, string? Name = null, string? Version = null);
public sealed record ClawTake(string? Run = null, string? Id = null);
public sealed record ClawSay(string? Run = null, string? Id = null, string? To = null, string? Text = null, string? Doing = null, bool Done = false);
public sealed record ClawEnd(string? Run = null, string? Id = null, string? How = null);

/// <param name="Lasts">How many seconds it waits to be told.</param>
public sealed record ClawAsk(string? Run = null, string? Id = null, string? Command = null, string? Folder = null, int Lasts = 0);

/// <param name="Id">Chosen by the browser, and kept the same on retries.</param>
public sealed record SendClaw(string? Id = null, string? Text = null);

public sealed record DecideClaw(bool Allow = false);
