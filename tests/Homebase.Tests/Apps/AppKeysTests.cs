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
/// What an app's keys open, how long for, and what stops them.
/// </summary>
public sealed class AppKeysTests : AppTestBase
{
    [Fact]
    public async Task Its_key_opens_nothing_else_and_a_session_doesnt_open_mcp()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);
        var (access, renew) = await ConnectAsync(app, ada, home);

        var claude = With(app, access);
        claude.DefaultRequestHeaders.Add("X-Homebase-Request", "1");
        foreach (var path in new[] { "/api/mail/mailboxes", "/api/files", "/api/apps", "/api/library", "/api/host/apps" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await claude.GetAsync(path)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await claude.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user").ValueKind);
        // Nor as a cookie, which is what a session is.
        var cookie = app.Anonymous();
        cookie.DefaultRequestHeaders.Add("Cookie", $"uncloud_session={access}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await cookie.GetAsync("/api/files")).StatusCode);

        // Being signed in isn't a key; nor is the one it renews with.
        Assert.Equal(HttpStatusCode.Unauthorized, (await ada.PostAsJsonAsync("/mcp", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await With(app, renew).PostAsJsonAsync("/mcp", new { })).StatusCode);
    }

    [Fact]
    public async Task Keys_run_out_are_renewed_once_each_and_one_used_again_later_stops_everything()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);
        var (access, renew) = await ConnectAsync(app, ada, home);

        _clock.Advance(ConnectedApps.AccessLasts + TimeSpan.FromSeconds(1));
        var late = await With(app, access).PostAsJsonAsync("/mcp", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, late.StatusCode);
        Assert.Contains("invalid_token", late.Headers.WwwAuthenticate.ToString());

        await RefusedAsync("invalid_grant", await RenewAsync(app, renew, client: Code));
        await KeysAsync(await RenewAsync(app, renew));
        // Its answer was lost on the way, so it asks again with what it has.
        var (second, next) = await KeysAsync(await RenewAsync(app, renew));
        await using (var claude = await OpenAsync(app, second)) Assert.NotEmpty(Subjects(await CallAsync(claude, "search_mail")));

        var (third, last) = await KeysAsync(await RenewAsync(app, next));
        _clock.Advance(ConnectedApps.Grace + TimeSpan.FromSeconds(1));
        // Long after it was used: somebody else has it. Nothing that came of it works from here on.
        await RefusedAsync("invalid_grant", await RenewAsync(app, next));
        Assert.Equal(HttpStatusCode.Unauthorized, (await With(app, third).PostAsJsonAsync("/mcp", new { })).StatusCode);
        await RefusedAsync("invalid_grant", await RenewAsync(app, last));
        // It's still on the list, to be connected again with the same accounts.
        Assert.Single((await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps").EnumerateArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_superseded_or_older_renewal_stops_the_entire_connection(bool retryWithinGrace)
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);
        var (_, original) = await ConnectAsync(app, ada, home);
        var (firstAccess, first) = await KeysAsync(await RenewAsync(app, original));
        var (secondAccess, second) = await KeysAsync(await RenewAsync(app, retryWithinGrace ? original : first));
        // The first successor was superseded by a retry, or the original was replaced two rotations ago.
        await RefusedAsync("invalid_grant", await RenewAsync(app, retryWithinGrace ? first : original));
        foreach (var access in new[] { firstAccess, secondAccess })
            Assert.Equal(HttpStatusCode.Unauthorized, (await With(app, access).PostAsJsonAsync("/mcp", new { })).StatusCode);
        await RefusedAsync("invalid_grant", await RenewAsync(app, second));
    }

    [Fact]
    public async Task One_left_unused_for_long_enough_has_to_be_connected_again()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);
        var (_, renew) = await ConnectAsync(app, ada, home);
        _clock.Advance(ConnectedApps.UnusedLasts - TimeSpan.FromDays(1));
        var (_, next) = await KeysAsync(await RenewAsync(app, renew));
        _clock.Advance(ConnectedApps.UnusedLasts + TimeSpan.FromSeconds(1));
        await RefusedAsync("invalid_grant", await RenewAsync(app, next));
    }

    [Fact]
    public async Task A_code_is_good_once_for_its_own_app_and_for_two_minutes()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);

        var code = CodeIn(await AnswerAsync(ada, Query(), true, home));
        await RefusedAsync("invalid_grant", await TradeAsync(app, code, verifier: new string('w', 43)));
        await RefusedAsync("invalid_grant", await TradeAsync(app, code, client: Code));
        await RefusedAsync("invalid_grant", await TradeAsync(app, code, back: "https://claude.ai/elsewhere"));
        var (access, _) = await KeysAsync(await TradeAsync(app, code));
        // Used twice, somebody else saw it, so what it gave stops.
        await RefusedAsync("invalid_grant", await TradeAsync(app, code));
        Assert.Equal(HttpStatusCode.Unauthorized, (await With(app, access).PostAsJsonAsync("/mcp", new { })).StatusCode);

        var late = CodeIn(await AnswerAsync(ada, Query(), true, home));
        _clock.Advance(AppRequests.CodeLasts + TimeSpan.FromSeconds(1));
        await RefusedAsync("invalid_grant", await TradeAsync(app, late));
        await RefusedAsync("invalid_grant", await TradeAsync(app, "never made"));
        await RefusedAsync("unsupported_grant_type", await app.CreateClient().PostAsync("/oauth/token",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "password" })));
    }
}
