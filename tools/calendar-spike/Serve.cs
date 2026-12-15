using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CalendarSpike;

// The host's side. Uncloud would do this in /api/calendar, behind its sign-in; here it's a page on the
// network for the length of the spike, guarded only by each sign-in's random state.
static class Serve
{
    public static async Task<int> Run(Options options)
    {
        var app = options.Client == "ios" ? GoogleApp.Ios() : GoogleApp.Desktop(options.Port);

        // On the host's own computer a desktop app's sign-in comes back to 127.0.0.1, so the host
        // catches it itself, as Uncloud would. Not if something else has the port: on one computer,
        // that's catch, playing the app on another. And not with --no-catch, so that this computer's
        // own browsers end on a page that won't open, as any other computer's would, to paste from.
        var portFree = Network.PortFree(options.Port);
        var catchHere = app.Kind == "desktop" && portFree && !options.NoCatch;

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        var urls = new List<string> { $"http://{options.Listen}" };
        if (catchHere) urls.Add($"http://127.0.0.1:{options.Port}");
        builder.WebHost.UseUrls([.. urls]);
        var web = builder.Build();

        using var signIns = new SignIns(app, options.Show, options.Keep);

        web.Use(async (context, next) =>
        {
            if (catchHere && context.Connection.LocalPort == options.Port)
            {
                await CatchHere(context, signIns);
                return;
            }
            await next(context);
        });
        web.MapGet("/", () => Results.Content(Page.Connect(app.Kind), "text/html; charset=utf-8"));
        web.MapPost("/start", () =>
        {
            var signIn = signIns.Start();
            return Results.Json(new { signIn.State, signIn.AuthorizeUrl });
        });
        web.MapPost("/finish", async (FinishRequest request) =>
            Results.Json(await signIns.Finish(request.Address ?? "", request.State, request.Via ?? "pasted")));
        web.MapPost("/clicked", (string state) =>
        {
            signIns.Clicked(state);
            return Results.NoContent();
        });
        web.MapGet("/status", (string state) => Results.Json(signIns.Status(state)));

        try
        {
            await web.StartAsync();
        }
        catch (IOException e)
        {
            Console.Error.WriteLine($"Couldn't listen on {options.Listen}: {e.Message}");
            return 1;
        }

        Console.WriteLine($"Calendar spike · serve · Google's {app.Kind} app");
        Console.WriteLine();
        Console.WriteLine("Open this on the other computer or phone:");
        foreach (var address in Addresses(options.Listen)) Console.WriteLine($"  {address}");
        Console.WriteLine();
        Console.WriteLine(
            app.Kind != "desktop" ? $"Google returns this app's sign-ins to {app.RedirectUri}, which only an app opens."
            : catchHere ? $"Sign-ins that end on this computer are caught here, on 127.0.0.1:{options.Port}."
            : !portFree ? $"Port {options.Port} is taken, so sign-ins that end on this computer go to whatever has it (catch, if it's running)."
            : $"Not catching sign-ins (--no-catch): a browser on this computer ends on a page that won't open, as on any other, so pasting can be tried here.");
        Console.WriteLine($"Stops after {options.Minutes} minutes, or Ctrl+C.");
        Console.WriteLine();

        try
        {
            await Task.Delay(TimeSpan.FromMinutes(options.Minutes), web.Lifetime.ApplicationStopping);
        }
        catch (OperationCanceledException)
        {
        }
        await web.StopAsync();
        return 0;
    }

    static async Task CatchHere(HttpContext context, SignIns signIns)
    {
        var query = context.Request.Query;
        if (!query.ContainsKey("code") && !query.ContainsKey("error"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var status = await signIns.Finish($"http://127.0.0.1{context.Request.Path}{context.Request.QueryString}", null, "here");
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync(Page.Done(status));
    }

    // 0.0.0.0 is every network this computer is on, so give an address on each.
    static IEnumerable<string> Addresses(string listen)
    {
        var colon = listen.LastIndexOf(':');
        var host = colon > 0 ? listen[..colon] : listen;
        var port = colon > 0 ? listen[(colon + 1)..] : "80";
        if (host is not ("0.0.0.0" or "*" or "+"))
        {
            yield return $"http://{listen}";
            yield break;
        }

        foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up || network.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var address in network.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork) yield return $"http://{address.Address}:{port}";
            }
        }
        yield return $"http://localhost:{port} (on this computer)";
    }
}

sealed record FinishRequest(string? Address, string? State, string? Via);

// Seconds counts from `Since`: Connect, once the page has said it was clicked, otherwise the page opening.
sealed record FinishStatus(string Stage, string? Way, double? Seconds, string? Since, IReadOnlyList<string> Lines, string? Problem);

// Every sign-in begun, by its state, until it finishes or 30 minutes pass.
sealed class SignIns(GoogleApp app, bool show, bool keep) : IDisposable
{
    readonly Lock gate = new();
    readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };

    sealed class Entry(PendingSignIn signIn)
    {
        public PendingSignIn SignIn { get; } = signIn;
        public string Stage { get; set; } = "waiting";
        public string? Way { get; set; }
        public double? Seconds { get; set; }
        public string? Since { get; set; }
        public DateTimeOffset? Clicked { get; set; }
        public List<string> Lines { get; } = [];
        public string? Problem { get; set; }

        public FinishStatus Status() => new(Stage, Way, Seconds, Since, [.. Lines], Problem);
    }

    public PendingSignIn Start()
    {
        var signIn = PendingSignIn.Start(app);
        lock (gate)
        {
            foreach (var old in entries.Where(pair => DateTimeOffset.UtcNow - pair.Value.SignIn.Started > TimeSpan.FromMinutes(30)).ToList())
                entries.Remove(old.Key);
            entries[signIn.State] = new Entry(signIn);
        }
        Console.WriteLine($"{Now()} A sign-in began ({signIn.State[..6]}…).");
        return signIn;
    }

    // The page begins a sign-in as it opens, so that Connect can be a plain link, and says when
    // Connect is clicked, so that how long it took doesn't count however long the page sat there.
    // A second click counts from then.
    public void Clicked(string state)
    {
        lock (gate)
        {
            if (entries.TryGetValue(state, out var entry) && entry.Stage == "waiting") entry.Clicked = DateTimeOffset.UtcNow;
        }
    }

    public FinishStatus Status(string state)
    {
        lock (gate)
        {
            return entries.TryGetValue(state, out var entry)
                ? entry.Status()
                : new FinishStatus("unknown", null, null, null, [], "That sign-in isn't one this began, or it's more than 30 minutes old.");
        }
    }

    // `via` is how the address got here: "here" (the host caught it), "app" (catch, on the other
    // computer, caught it) or "pasted". `pageState` is the page's own sign-in, for a code pasted alone.
    public async Task<FinishStatus> Finish(string address, string? pageState, string via)
    {
        var returned = Returned.Parse(address);
        var state = returned.State ?? pageState;
        Entry? entry;
        lock (gate)
        {
            if (state is null || !entries.TryGetValue(state, out entry))
                return new FinishStatus("unknown", null, null, null, [],
                    "That address isn't from a sign-in this began. Paste the whole address Google left the page on.");

            if (entry.Stage != "waiting") return entry.Status();

            // A paste that's missing its code is a mistake to fix, not the end of the sign-in.
            if (returned.Error is null && returned.Code is null)
            {
                entry.Problem = "There's no code in that. Paste the whole address Google left the page on.";
                return entry.Status();
            }

            entry.Stage = "finishing";
            entry.Problem = null;
            entry.Way = via switch
            {
                "here" => "this computer catching it",
                "app" => "the app on the other computer catching it",
                _ => "the address being pasted",
            };
            entry.Seconds = Math.Round((DateTimeOffset.UtcNow - (entry.Clicked ?? entry.SignIn.Started)).TotalSeconds);
            entry.Since = entry.Clicked is null ? "the page opened" : "Connect";
        }

        Console.WriteLine($"{Now()} Finished by {entry.Way}, {entry.Seconds} s after {entry.Since}.");
        if (returned.State is null) Add(entry, "Only the code came back, without the state, so the page's own sign-in was assumed.");

        if (returned.Error is { } error)
        {
            return End(entry, "failed", error == "access_denied"
                ? "Google says the sign-in was turned down on its page."
                : $"Google ended the sign-in with {error}.");
        }

        Tokens? tokens = null;
        var stage = "failed";
        string? problem = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            tokens = await GoogleOAuth.Exchange(http, entry.SignIn, returned.Code!, timeout.Token);
            Add(entry, $"Exchanged the code for tokens, as Google's {app.Kind} app.");
            foreach (var line in await Reading.Run(http, app, tokens, show, timeout.Token)) Add(entry, line);
            stage = "connected";
        }
        catch (GoogleException e)
        {
            problem = e.Message;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            problem = $"Couldn't finish talking to Google: {e.Message}";
        }
        finally
        {
            // Whether or not reading worked: a sign-in that was granted is taken back.
            if (tokens is not null && !keep)
                Add(entry, await GoogleOAuth.RevokeQuietly(http, tokens) ? "Revoked the sign-in at the end." : GoogleOAuth.RevokeFailed);
        }
        return End(entry, stage, problem);
    }

    void Add(Entry entry, string line)
    {
        Console.WriteLine($"  {line}");
        lock (gate) entry.Lines.Add(line);
    }

    FinishStatus End(Entry entry, string stage, string? problem)
    {
        if (problem is not null) Console.WriteLine($"  {problem}");
        lock (gate)
        {
            entry.Stage = stage;
            entry.Problem = problem;
            return entry.Status();
        }
    }

    static string Now() => DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    public void Dispose() => http.Dispose();
}
