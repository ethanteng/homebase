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
/// Whose an app is, what an administrator can see and do, and everything that stops it.
/// </summary>
public sealed class AppOwnerTests : AppTestBase
{
    [Fact]
    public async Task Each_persons_apps_are_their_own()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);
        await ConnectAsync(app, ada, home);
        var id = (await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps")[0].GetProperty("id").GetString();

        var bo = await app.AddUserAsync(ada, "bo", isAdmin: true, mail: true);
        Assert.Empty((await bo.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await bo.GetAsync($"/api/apps/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bo.PatchAsJsonAsync($"/api/apps/{id}", new { account = home, on = true })).StatusCode);
        (await bo.DeleteAsync($"/api/apps/{id}")).EnsureSuccessStatusCode();
        Assert.Single((await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps").EnumerateArray());
        // Nor can an app be given somebody else's mail.
        Assert.Equal(HttpStatusCode.NotFound, (await bo.PostAsJsonAsync("/api/apps/ask" + Query(), new { allow = true, accounts = new[] { home } })).StatusCode);

        // An administrator is told who, and no more.
        var told = await bo.GetFromJsonAsync<JsonElement>("/api/host/apps");
        Assert.Equal(["owner"], told.GetProperty("people").EnumerateArray().Select(person => person.GetString()));
        Assert.DoesNotContain("laude", told.GetRawText());
        var cy = await app.AddUserAsync(ada, "cy");
        Assert.Equal(HttpStatusCode.Forbidden, (await cy.GetAsync("/api/host/apps")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cy.PutAsJsonAsync("/api/host/apps", new { on = false })).StatusCode);
    }

    [Fact]
    public async Task Disconnecting_stops_it_at_once_and_so_does_turning_its_person_or_their_mail_off()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);
        var (access, renew) = await ConnectAsync(app, ada, home);
        var id = (await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps")[0].GetProperty("id").GetString();

        await using (var claude = await OpenAsync(app, access))
        {
            await TestHost.TurnMailAsync(ada, "owner", on: false);
            Assert.Contains("Mail is turned off", await ProblemAsync(claude, "search_mail"));
            await TestHost.TurnMailAsync(ada, "owner", on: true);
            Assert.NotEmpty(Subjects(await CallAsync(claude, "search_mail")));
        }

        var bo = await app.AddUserAsync(ada, "bo", isAdmin: true);
        var owner = (await ada.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user").GetProperty("id").GetString();
        (await bo.PatchAsJsonAsync($"/api/users/{owner}", new { disabled = true })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await With(app, access).PostAsJsonAsync("/mcp", new { })).StatusCode);
        await RefusedAsync("invalid_grant", await RenewAsync(app, renew));
        (await bo.PatchAsJsonAsync($"/api/users/{owner}", new { disabled = false })).EnsureSuccessStatusCode();

        ada = await app.SignInAsync("owner");
        (await ada.DeleteAsync($"/api/apps/{id}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await With(app, access).PostAsJsonAsync("/mcp", new { })).StatusCode);
        await RefusedAsync("invalid_grant", await RenewAsync(app, renew));
    }

    [Fact]
    public async Task Its_off_until_an_administrator_turns_it_on_and_off_again_keeps_whats_connected()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app, on: false);
        Assert.False((await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("on").GetBoolean());
        foreach (var path in new[] { "/mcp", "/.well-known/oauth-protected-resource", "/.well-known/oauth-authorization-server", "/oauth/token" })
            Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ada.GetAsync("/api/apps/ask" + Query())).StatusCode);

        (await ada.PutAsJsonAsync("/api/host/apps", new { on = true })).EnsureSuccessStatusCode();
        var (access, renew) = await ConnectAsync(app, ada, home);
        (await ada.PutAsJsonAsync("/api/host/apps", new { on = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await With(app, access).PostAsJsonAsync("/mcp", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RenewAsync(app, renew)).StatusCode);

        (await ada.PutAsJsonAsync("/api/host/apps", new { on = true })).EnsureSuccessStatusCode();
        await using var claude = await OpenAsync(app, access);
        Assert.NotEmpty(Subjects(await CallAsync(claude, "search_mail")));
    }

    [Fact]
    public async Task Connected_again_its_the_same_app_with_what_was_chosen_now_and_stays_connected_elsewhere()
    {
        await using var app = CreateApp();
        var (ada, home, work) = await SetUpAsync(app);
        var (first, _) = await ConnectAsync(app, ada, home);
        var asked = await ada.GetFromJsonAsync<JsonElement>("/api/apps/ask" + Query());
        Assert.Equal([true, false], asked.GetProperty("accounts").EnumerateArray().Select(account => account.GetProperty("on").GetBoolean()));

        await ConnectAsync(app, ada, work);
        Assert.Single((await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps").EnumerateArray());
        await using var claude = await OpenAsync(app, first);
        Assert.Equal(["Roof of the office"], Subjects(await CallAsync(claude, "search_mail")));
    }

    [Fact]
    public async Task Account_edits_from_stale_tabs_do_not_restore_other_grants()
    {
        await using var app = CreateApp();
        var (ada, home, work) = await SetUpAsync(app);
        var (access, _) = await ConnectAsync(app, ada, home, work);
        var id = (await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps")[0].GetProperty("id").GetString();
        (await ada.PatchAsJsonAsync($"/api/apps/{id}", new { account = work, on = false })).EnsureSuccessStatusCode();
        // The other tab still shows both accounts as enabled, but only switches Home off.
        var reply = await ada.PatchAsJsonAsync($"/api/apps/{id}", new { account = home, on = false });
        reply.EnsureSuccessStatusCode();
        Assert.All((await reply.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accounts").EnumerateArray(),
            account => Assert.False(account.GetProperty("on").GetBoolean()));
        await using var claude = await OpenAsync(app, access);
        Assert.Contains("isn’t allowed to read any mail account", await ProblemAsync(claude, "search_mail"));
        // A cached client sending the old whole-list shape must fail closed.
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.PatchAsJsonAsync($"/api/apps/{id}", new { accounts = new[] { work } })).StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pending_approvals_cannot_undo_later_permission_changes(bool disconnect)
    {
        await using var app = CreateApp();
        var (ada, home, work) = await SetUpAsync(app);
        var (access, _) = await ConnectAsync(app, ada, home, work);
        var code = CodeIn(await AnswerAsync(ada, Query(), true, home, work));
        var id = (await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps")[0].GetProperty("id").GetString();
        if (disconnect) (await ada.DeleteAsync($"/api/apps/{id}")).EnsureSuccessStatusCode();
        else (await ada.PatchAsJsonAsync($"/api/apps/{id}", new { account = work, on = false })).EnsureSuccessStatusCode();
        await RefusedAsync("invalid_grant", await TradeAsync(app, code));
        var connected = (await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps").EnumerateArray().ToList();
        if (disconnect) Assert.Empty(connected);
        else Assert.Equal(1, Assert.Single(connected).GetProperty("accounts").GetInt32());
        // Fresh consent is still honored.
        await ConnectAsync(app, ada, work);
        Assert.Single((await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps").EnumerateArray());
    }

    [Fact]
    public async Task Trading_a_code_invalidates_other_pending_approvals_for_the_same_app()
    {
        await using var app = CreateApp();
        var (ada, home, work) = await SetUpAsync(app);
        var old = CodeIn(await AnswerAsync(ada, Query(), true, home, work));
        await ConnectAsync(app, ada, home);
        await RefusedAsync("invalid_grant", await TradeAsync(app, old));
        var connected = Assert.Single((await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps").EnumerateArray());
        Assert.Equal(1, connected.GetProperty("accounts").GetInt32());
    }

    [Fact]
    public async Task One_that_asks_too_often_is_told_to_wait()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);
        await ConnectAsync(app, ada, home);
        var apps = app.Services.GetRequiredService<ConnectedApps>();
        var id = (await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps")[0].GetProperty("id").GetString()!;
        for (var time = 0; time < ConnectedApps.RequestsAMinute; time++) Assert.True(apps.Count(id));
        Assert.False(apps.Count(id));
        Assert.True(apps.Count("another"));
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(apps.Count(id));
    }

    [Fact]
    public async Task What_it_did_is_kept_for_a_month_and_only_so_much_of_it()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);
        await ConnectAsync(app, ada, home);
        var apps = app.Services.GetRequiredService<ConnectedApps>();
        var owner = (await ada.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user").GetProperty("id").GetString()!;
        var id = apps.For(owner).Single().Id;
        for (var time = 0; time < ConnectedApps.MostActivity + 5; time++) apps.Note(id, AppActivity.Searched, $"“{time}”", "0 conversations");
        var kept = (await ada.GetFromJsonAsync<JsonElement>($"/api/apps/{id}")).GetProperty("activity").EnumerateArray().ToList();
        Assert.Equal(ConnectedApps.MostActivity, kept.Count);
        Assert.Equal($"“{ConnectedApps.MostActivity + 4}”", kept[0].GetProperty("what").GetString());
        Assert.Equal("“5”", kept[^1].GetProperty("what").GetString());
        _clock.Advance(ConnectedApps.ActivityKept + TimeSpan.FromMinutes(1));
        Assert.Empty(apps.Activity(owner, id));
    }
}
