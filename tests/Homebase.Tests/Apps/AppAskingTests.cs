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
/// An app asking to be let in: who it says it is, where it wants the answer, and what it's told.
/// </summary>
public sealed class AppAskingTests : AppTestBase
{
    [Fact]
    public async Task An_app_goes_by_its_sites_name_unless_its_one_Uncloud_knows_and_one_on_this_computer_says_so()
    {
        await using var app = CreateApp();
        var (ada, _, _) = await SetUpAsync(app);
        // It calls itself Claude, as anybody's document can.
        var stranger = await ada.GetFromJsonAsync<JsonElement>("/api/apps/ask" + Query(Stranger, "https://helper.example/back"));
        Assert.Equal("helper.example", stranger.GetProperty("name").GetString());

        var code = await ada.GetFromJsonAsync<JsonElement>("/api/apps/ask" + Query(Code, "http://localhost:53122/callback"));
        Assert.Equal("Claude Code", code.GetProperty("name").GetString());
        Assert.True(code.GetProperty("onThisComputer").GetBoolean());
    }

    [Fact]
    public async Task One_that_doesnt_say_properly_who_it_is_is_refused_without_being_answered()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);
        foreach (var (client, back) in new[]
        {
            // Somewhere it doesn't list, somewhere it lists that isn't its own site, and a near miss.
            (Claude, "https://claude.ai/elsewhere"),
            (Claude, "https://elsewhere.example/api/mcp/auth_callback"),
            (Claude, "http://claude.ai/api/mcp/auth_callback"),
            (Claude, "http://localhost:53122/callback"),
            (Stranger, "https://elsewhere.example/back"),
            (Code, "http://localhost:53122/elsewhere"),
            (Code, "http://localhost.elsewhere.example/callback"),
            (Code, " http://localhost:53122/callback"),
            (Code, "http:\\localhost:53122\\callback"),
            // Claude's own name, with a letter that only looks like one of its.
            ("https://cl\u0430ude.ai/oauth/mcp-oauth-client-metadata", "https://cl\u0430ude.ai/api/mcp/auth_callback"),
            // Not a document anybody could be shown, or fetched from here.
            ("claude", ClaudeReturn),
            ("http://claude.ai/oauth/mcp-oauth-client-metadata", ClaudeReturn),
            ("https://claude.ai/", ClaudeReturn),
            ("https://127.0.0.1/app.json", ClaudeReturn),
            ("https://claude.ai:8443/app.json", ClaudeReturn),
            ("https://localhost/app.json", ClaudeReturn),
            ("https://missing.example/app.json", "https://missing.example/back"),
        })
        {
            var query = Query(client, back);
            Assert.False((await ada.GetAsync("/api/apps/ask" + query)).IsSuccessStatusCode, query);
            Assert.False((await ada.PostAsJsonAsync("/api/apps/ask" + query, new { allow = true, accounts = new[] { home } })).IsSuccessStatusCode, query);
        }
    }

    [Fact]
    public async Task A_site_whose_name_looks_like_another_is_shown_as_what_it_is()
    {
        await using var app = CreateApp();
        var (ada, _, _) = await SetUpAsync(app);
        const string lookalike = "https://xn--clude-7pd.ai/app.json";
        _sites.Pages[lookalike] = () => Sites.Json(new { client_id = lookalike, client_name = "Claude", redirect_uris = new[] { "https://xn--clude-7pd.ai/back" } });
        var asked = await ada.GetFromJsonAsync<JsonElement>("/api/apps/ask" + Query(lookalike, "https://xn--clude-7pd.ai/back"));
        Assert.Equal("xn--clude-7pd.ai", asked.GetProperty("name").GetString());
        Assert.Equal("xn--clude-7pd.ai", asked.GetProperty("host").GetString());
    }

    [Fact]
    public async Task A_document_that_isnt_about_the_app_that_names_it_is_refused()
    {
        await using var app = CreateApp();
        var (ada, _, _) = await SetUpAsync(app);
        var bad = "https://bad.example/app.json";
        foreach (var page in new Func<HttpResponseMessage>[]
        {
            () => Sites.Json(new { client_id = Claude, client_name = "Claude", redirect_uris = new[] { "https://bad.example/back" } }),
            () => Sites.Json(new { client_id = bad, client_name = "Bad" }),
            () => Sites.Json(new { client_id = bad, client_name = "Bad", redirect_uris = Array.Empty<string>() }),
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") },
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"client_id":"{{bad}}","client_name":"\ud800","redirect_uris":["https://bad.example/back"]}""") },
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string(' ', 70_000) + "{}") },
            () => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(Claude) } },
        })
        {
            _sites.Pages[bad] = page;
            Assert.Equal(HttpStatusCode.BadRequest, (await ada.GetAsync("/api/apps/ask" + Query(bad, "https://bad.example/back"))).StatusCode);
        }
    }

    [Fact]
    public async Task Anything_else_wrong_is_the_apps_to_hear()
    {
        await using var app = CreateApp();
        var (ada, _, _) = await SetUpAsync(app);
        foreach (var (name, value, error) in new[]
        {
            ("response_type", "token", "unsupported_response_type"), ("code_challenge_method", "plain", "invalid_request"),
            ("code_challenge", null, "invalid_request"), ("resource", "https://elsewhere.example/mcp", "invalid_target"),
            ("scope", "files.write", "invalid_scope"),
        })
        {
            var asked = await ada.GetFromJsonAsync<JsonElement>("/api/apps/ask" + Query(instead: (name, value)));
            var back = new Uri(asked.GetProperty("back").GetString()!);
            Assert.StartsWith(ClaudeReturn + "?", back.AbsoluteUri);
            Assert.Equal(error, HttpUtility.ParseQueryString(back.Query)["error"]);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.GetAsync("/api/apps/ask" + Query() + "&redirect_uri=https://elsewhere.example")).StatusCode);

        var no = HttpUtility.ParseQueryString((await AnswerAsync(ada, Query(), false)).Query);
        Assert.Equal("access_denied", no["error"]);
        Assert.Null(no["code"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.PostAsJsonAsync("/api/apps/ask" + Query(), new { allow = true, accounts = Array.Empty<string>() })).StatusCode);
    }

    [Fact]
    public async Task Mail_only_consent_from_an_older_client_keeps_existing_notes_and_files_grants()
    {
        await using var host = CreateApp();
        var (ada, home, _) = await SetUpAsync(host);
        var root = await TestHost.UserRootAsync(ada);
        Directory.CreateDirectory(Path.Combine(root, "Private"));
        await using var connected = await UsingAsync(host, ada, notes: "read", files: "names", leftOut: "Private");
        var answer = await AnswerAsync(ada, Query(), true, home);
        (await TradeAsync(host, CodeIn(answer))).EnsureSuccessStatusCode();
        var apps = await ada.GetFromJsonAsync<JsonElement>("/api/apps");
        var connectedApp = apps.GetProperty("apps")[0];
        Assert.Equal("read", connectedApp.GetProperty("notes").GetString());
        Assert.Equal("names", connectedApp.GetProperty("files").GetString());
        var detail = await ada.GetFromJsonAsync<JsonElement>($"/api/apps/{connectedApp.GetProperty("id").GetString()}");
        Assert.Equal("Private", detail.GetProperty("leftOut")[0].GetString());
    }

    [Fact]
    public async Task Nobody_is_asked_until_theyre_signed_in_and_nothing_is_fetched_for_them()
    {
        await using var app = CreateApp();
        await SetUpAsync(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Anonymous().GetAsync("/api/apps/ask" + Query())).StatusCode);
        Assert.Empty(_sites.Asked);
    }
}
