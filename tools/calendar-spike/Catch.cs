using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CalendarSpike;

// The Uncloud app on somebody's own computer, as it could be: listening on 127.0.0.1 where Google
// sends a desktop app's sign-in, and handing what arrives to the host it's paired with. The real app
// would talk to its host over the paired, signed-in connection; here it's plain HTTP to serve's page.
// Either way it sends only to that one host, so a sign-in somebody else started can't be sent to them.
static class Catch
{
    public static async Task<int> Run(Options options)
    {
        if (options.Host is null || !Uri.TryCreate(options.Host, UriKind.Absolute, out var host) || host.Scheme is not ("http" or "https"))
            throw new UsageException("catch needs --host, the address serve printed, such as http://192.168.1.20:8790.");

        if (!Network.PortFree(options.Port))
        {
            Console.Error.WriteLine($"Something on this computer already has port {options.Port}. Stop it, or give both serve and catch another --port.");
            return 1;
        }

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{options.Port}");
        var web = builder.Build();
        using var http = new HttpClient { BaseAddress = host, Timeout = TimeSpan.FromMinutes(5) };

        web.MapGet("/", async (HttpContext context) =>
        {
            var query = context.Request.Query;
            if (!query.ContainsKey("code") && !query.ContainsKey("error")) return Results.NotFound();

            Console.WriteLine($"{DateTime.Now:HH:mm:ss} Caught a sign-in. Handing it to {host}.");
            FinishStatus? status;
            try
            {
                using var response = await http.PostAsJsonAsync("/finish", new
                {
                    address = $"http://127.0.0.1:{options.Port}/{context.Request.QueryString}",
                    via = "app",
                });
                status = await response.Content.ReadFromJsonAsync<FinishStatus>();
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                status = new FinishStatus("failed", null, null, null, [], $"Couldn't reach the host at {host}: {e.Message}");
            }

            Console.WriteLine($"  {(status?.Stage == "connected" ? "Connected." : status?.Problem ?? "No answer.")}");
            return Results.Content(Page.Done(status), "text/html; charset=utf-8");
        });

        await web.StartAsync();
        Console.WriteLine($"Calendar spike · catch · listening on 127.0.0.1:{options.Port}, handing sign-ins to {host}");
        Console.WriteLine($"Now open serve's page in a browser on this computer. Stops after {options.Minutes} minutes, or Ctrl+C.");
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
}
