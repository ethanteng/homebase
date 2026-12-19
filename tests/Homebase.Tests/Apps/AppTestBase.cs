using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Homebase.Core;
using Homebase.Core.Apps;
using Homebase.Core.Mail;
using Homebase.Tests.Calendar;
using Homebase.Tests.Mail;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Homebase.Tests.Apps;

/// <summary>
/// What the tests of connected apps share: a host with somebody on it who has two mail accounts, served by mail servers;
/// the sites apps are described on; and the app's side of connecting. The app itself is the protocol's own client.
/// </summary>
public abstract class AppTestBase : IAsyncDisposable
{
    protected const string Claude = "https://claude.ai/oauth/mcp-oauth-client-metadata";
    protected const string ClaudeReturn = "https://claude.ai/api/mcp/auth_callback";
    protected const string Code = "https://claude.ai/oauth/claude-code-client-metadata";
    protected const string Stranger = "https://helper.example/app.json";
    protected static readonly DateTimeOffset Monday = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private protected readonly string _temporary = Directory.CreateTempSubdirectory("homebase-apps-").FullName;
    private protected readonly string _host;
    private protected readonly TestMailServer _home = new() { Address = "ada@example.test" };
    private protected readonly TestMailServer _work = new() { Address = "ada@work.test" };
    private protected readonly TestClock _clock = new();
    private protected readonly Sites _sites = new();

    protected AppTestBase() =>
        _host = PathPolicy.NormalizeRoot(Directory.CreateDirectory(Path.Combine(_temporary, "Host")).FullName);

    public async ValueTask DisposeAsync()
    {
        await _home.DisposeAsync();
        await _work.DisposeAsync();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>The sites apps are described on.</summary>
    private protected sealed class Sites : HttpMessageHandler
    {
        public ConcurrentDictionary<string, Func<HttpResponseMessage>> Pages { get; } = new()
        {
            [Claude] = () => Json(new { client_id = Claude, client_name = "Claude", redirect_uris = new[] { ClaudeReturn } }),
            [Code] = () => Json(new { client_id = Code, client_name = "Claude Code", redirect_uris = new[] { "http://localhost/callback", "http://127.0.0.1/callback" } }),
            [Stranger] = () => Json(new { client_id = Stranger, client_name = "Claude", redirect_uris = new[] { "https://helper.example/back", "https://elsewhere.example/back" } }),
        };
        public ConcurrentQueue<string> Asked { get; } = new();

        public static HttpResponseMessage Json(object content) => new(HttpStatusCode.OK) { Content = JsonContent.Create(content) };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Enqueue(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(Pages.TryGetValue(request.RequestUri.AbsoluteUri, out var page) ? page() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private protected TestHost CreateApp() => new(Path.Combine(_temporary, "Config"),
        mail: new MailOptions
        {
            PinnedCertificates = [_home.Fingerprint, _work.Fingerprint],
            AskEvery = TimeSpan.FromSeconds(30),
            RetryAfter = TimeSpan.FromMilliseconds(200),
            Timeout = TimeSpan.FromSeconds(10),
        },
        apps: new AppOptions { Clock = _clock, Descriptions = _sites });

    /// <summary>Somebody with two mail accounts and some mail in each, on a host where apps can be connected.</summary>
    private protected async Task<(HttpClient Client, string Home, string Work)> SetUpAsync(TestHost app, bool on = true)
    {
        foreach (var server in new[] { _home, _work })
        {
            server.AddFolder("Junk", "\\Junk");
            server.AddFolder("Sent", "\\Sent");
        }
        _home.Deliver("INBOX", TestMailServer.Message("Estimate for the roof", Monday, "Harbor Roofing <office@harbor.test>", _home.Address,
            "We can do the roof for $14,820.", "roof-1@harbor.test"));
        var answer = TestMailServer.Message("Re: Estimate for the roof", Monday.AddHours(2), $"Ada <{_home.Address}>", "office@harbor.test",
            "Can you start in March?", "roof-2@example.test");
        answer.InReplyTo = "roof-1@harbor.test";
        _home.Deliver("Sent", answer);
        _home.Deliver("INBOX", TestMailServer.Message("Your verification code", Monday.AddHours(3), "Bank <no-reply@bank.test>", _home.Address,
            "482913 is your verification code.", "code@bank.test"));
        _home.Deliver("Junk", TestMailServer.Message("You won a roof", Monday.AddHours(4), "Prize <prize@spam.test>", _home.Address, "A free roof!", "spam@spam.test"));
        _work.Deliver("INBOX", TestMailServer.Message("Roof of the office", Monday.AddDays(1), "Bo <bo@work.test>", _work.Address,
            "The office roof leaks again.", "office@work.test"));

        var client = await app.SignUpAsync(mail: true);
        await TestHost.SetHostRootAsync(client, _host);
        var home = await ConnectMailAsync(app, client, _home);
        var work = await ConnectMailAsync(app, client, _work);
        if (on) (await client.PutAsJsonAsync("/api/host/apps", new { on = true })).EnsureSuccessStatusCode();
        return (client, home, work);
    }

    private protected static async Task<string> ConnectMailAsync(TestHost app, HttpClient client, TestMailServer server)
    {
        var response = await client.PostAsJsonAsync("/api/mail/accounts", new
        {
            address = server.Address,
            password = server.Password,
            provider = "custom",
            imap = new { host = "127.0.0.1", port = server.ImapPort, security = "starttls" },
            smtp = new { host = "127.0.0.1", port = server.SmtpPort, security = "starttls" },
        });
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("id").GetString()!;
        await MailCopyTests.PassesAsync(app, id, 1);
        return id;
    }

    // ───────────── The app's side ─────────────

    protected static readonly string Verifier = new('v', 43);
    protected static string Challenge(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private protected static string Query(string client = Claude, string back = ClaudeReturn, params (string Name, string? Value)[] instead)
    {
        var values = new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = client,
            ["redirect_uri"] = back,
            ["state"] = "a state & more",
            ["scope"] = "mail.read offline_access",
            ["code_challenge"] = Challenge(Verifier),
            ["code_challenge_method"] = "S256",
            ["resource"] = "http://localhost/mcp",
        };
        foreach (var (name, value) in instead) values[name] = value;
        return "?" + string.Join('&', values.Where(entry => entry.Value is not null).Select(entry => $"{entry.Key}={Uri.EscapeDataString(entry.Value!)}"));
    }

    private protected static async Task<Uri> AnswerAsync(HttpClient person, string query, bool allow, params string[] accounts)
    {
        var response = await person.PostAsJsonAsync("/api/apps/ask" + query, new { allow, accounts });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return new Uri((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("back").GetString()!);
    }

    private protected static Task<HttpResponseMessage> TradeAsync(TestHost app, string code, string client = Claude, string back = ClaudeReturn, string? verifier = null) =>
        app.CreateClient().PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = client,
            ["redirect_uri"] = back,
            ["code_verifier"] = verifier ?? Verifier,
            ["resource"] = "http://localhost/mcp",
        }));

    private protected static Task<HttpResponseMessage> RenewAsync(TestHost app, string key, string client = Claude) =>
        app.CreateClient().PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = key,
            ["client_id"] = client,
        }));

    private protected static async Task<(string Access, string Renew)> KeysAsync(HttpResponseMessage response, string scope = "mail.read")
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var keys = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Bearer", keys.GetProperty("token_type").GetString());
        Assert.Equal(scope, keys.GetProperty("scope").GetString());
        return (keys.GetProperty("access_token").GetString()!, keys.GetProperty("refresh_token").GetString()!);
    }

    private protected static async Task RefusedAsync(string error, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(error, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    private protected static string CodeIn(Uri back) => HttpUtility.ParseQueryString(back.Query)["code"]!;

    private protected static async Task<(string Access, string Renew)> ConnectAsync(TestHost app, HttpClient person, params string[] accounts) =>
        await KeysAsync(await TradeAsync(app, CodeIn(await AnswerAsync(person, Query(), true, accounts))));

    /// <summary>Connects an app that may use notes, files or both, and no mail, and opens it.</summary>
    private protected static async Task<McpClient> UsingAsync(TestHost app, HttpClient person, string notes = "none", string files = "none", params string[] leftOut)
    {
        var response = await person.PostAsJsonAsync("/api/apps/ask" + Query(), new { allow = true, notes, files, leftOut });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var back = new Uri((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("back").GetString()!);
        var scope = string.Join(' ', new[] { notes != "none" ? "notes.read" : null, notes == "change" ? "notes.write" : null, files != "none" ? "files.search" : null }.OfType<string>());
        return await OpenAsync(app, (await KeysAsync(await TradeAsync(app, CodeIn(back)), scope)).Access);
    }

    /// <summary>Somebody with no mail at all, on a host where apps can be connected.</summary>
    private protected async Task<HttpClient> SignUpAsync(TestHost app)
    {
        var client = await app.SignUpAsync();
        await TestHost.SetHostRootAsync(client, _host);
        (await client.PutAsJsonAsync("/api/host/apps", new { on = true })).EnsureSuccessStatusCode();
        return client;
    }

    private protected static async Task<JsonElement> ReadAsync(HttpClient client, string address)
    {
        var response = await client.GetAsync(address);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private protected static async Task<JsonElement> SendAsync(HttpClient client, HttpMethod method, string address, object? body = null)
    {
        var response = await client.SendAsync(new HttpRequestMessage(method, address) { Content = JsonContent.Create(body ?? new { }) });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private protected static HttpClient With(TestHost app, string access)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        return client;
    }

    private protected static Task<McpClient> OpenAsync(TestHost app, string access) =>
        McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp"), TransportMode = HttpTransportMode.StreamableHttp }, With(app, access)));

    private protected static async Task<JsonElement> CallAsync(McpClient client, string tool, params (string Name, object? Value)[] arguments)
    {
        var result = await client.CallToolAsync(tool, arguments.ToDictionary(one => one.Name, one => one.Value));
        Assert.False(result.IsError ?? false, Said(result));
        return JsonSerializer.SerializeToElement(result.StructuredContent);
    }

    private protected static async Task<string> ProblemAsync(McpClient client, string tool, params (string Name, object? Value)[] arguments)
    {
        var result = await client.CallToolAsync(tool, arguments.ToDictionary(one => one.Name, one => one.Value));
        Assert.True(result.IsError, Said(result));
        return Said(result);
    }

    private protected static string Said(CallToolResult result) => string.Join(' ', result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private protected static List<string> Subjects(JsonElement found) =>
        found.GetProperty("conversations").EnumerateArray().Select(one => one.GetProperty("subject").GetString()!).ToList();
}
