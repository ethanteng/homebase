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
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Homebase.Tests.Apps;

/// <summary>
/// Letting an app read mail, the whole way: it's told where to ask, somebody says yes for the accounts they choose, it
/// trades that for keys, and it searches and reads those accounts and nothing else.
/// </summary>
public sealed class AppReadingTests : AppTestBase
{
    [Fact]
    public async Task An_app_without_a_key_is_told_where_to_ask()
    {
        await using var app = CreateApp();
        await SetUpAsync(app);
        var stranger = app.CreateClient();

        var refused = await stranger.PostAsJsonAsync("/mcp", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal("Bearer resource_metadata=\"http://localhost/.well-known/oauth-protected-resource/mcp\", scope=\"mail.read notes.read notes.write files.search\"",
            refused.Headers.WwwAuthenticate.ToString());

        var about = await stranger.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/mcp");
        Assert.Equal("http://localhost/mcp", about.GetProperty("resource").GetString());
        Assert.Equal("http://localhost", about.GetProperty("authorization_servers")[0].GetString());

        var keys = await stranger.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server");
        Assert.Equal("http://localhost", keys.GetProperty("issuer").GetString());
        Assert.Equal("http://localhost/connect", keys.GetProperty("authorization_endpoint").GetString());
        Assert.Equal("http://localhost/oauth/token", keys.GetProperty("token_endpoint").GetString());
        // What Claude looks for before it uses the document that describes it.
        Assert.True(keys.GetProperty("client_id_metadata_document_supported").GetBoolean());
        Assert.Equal("none", keys.GetProperty("token_endpoint_auth_methods_supported")[0].GetString());
        Assert.Equal("S256", keys.GetProperty("code_challenge_methods_supported")[0].GetString());

        // Nothing else is there, rather than the web app's page.
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync("/.well-known/openid-configuration")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync("/oauth/token")).StatusCode);
    }

    [Fact]
    public void An_app_connected_when_there_was_only_mail_may_do_no_more_until_its_person_says_so()
    {
        var (config, id) = (Path.Combine(_temporary, "Before"), Homebase.Core.Chat.Ids.New());
        Directory.CreateDirectory(config);
        using (var connection = new Homebase.Core.Accounts.ControlDatabase(config).Open())
        using (var command = connection.CreateCommand())
        {
            // As version 19 had it.
            command.CommandText = $"""
                DROP TABLE connected_app_changes; DROP TABLE connected_app_left_out;
                ALTER TABLE connected_apps DROP COLUMN notes; ALTER TABLE connected_apps DROP COLUMN files;
                ALTER TABLE connected_app_activity DROP COLUMN area; ALTER TABLE connected_app_activity DROP COLUMN change_id;
                INSERT INTO users(id, username, display_name, password_hash, is_admin, created_at) VALUES ('ada', 'ada', 'Ada', 'x', 1, '2026-12-01T00:00:00+00:00');
                INSERT INTO connected_apps VALUES ('{id}', 'ada', 'https://claude.ai/x', 'Claude', 'claude.ai', '2026-12-18T00:00:00+00:00', NULL);
                INSERT INTO connected_app_activity(app_id, at, kind, what, detail) VALUES ('{id}', '2099-12-18T00:00:00.0000000+00:00', 'searched', 'roof', '1 conversation');
                PRAGMA user_version = 19;
                """;
            command.ExecuteNonQuery();
        }

        var apps = new ConnectedApps(new Homebase.Core.Accounts.ControlDatabase(config), new AppOptions());
        var app = Assert.Single(apps.For("ada"));
        Assert.Equal((AppNotes.None, AppFiles.None, 0), (app.May.Notes, app.May.Files, app.May.LeftOut.Count));
        var did = Assert.Single(apps.Activity("ada", id));
        Assert.Equal((AppActivity.Mail, null), (did.Area, did.Change));
    }

    [Fact]
    public async Task Somebody_says_yes_for_the_accounts_they_choose_and_the_app_reads_those_and_no_others()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);

        var asked = await ada.GetFromJsonAsync<JsonElement>("/api/apps/ask" + Query());
        Assert.Equal("Claude", asked.GetProperty("name").GetString());
        Assert.Equal("claude.ai", asked.GetProperty("host").GetString());
        Assert.False(asked.GetProperty("onThisComputer").GetBoolean());
        Assert.Equal([false, false], asked.GetProperty("accounts").EnumerateArray().Select(account => account.GetProperty("on").GetBoolean()));

        var back = await AnswerAsync(ada, Query(), true, home);
        Assert.StartsWith(ClaudeReturn + "?", back.AbsoluteUri);
        var answer = HttpUtility.ParseQueryString(back.Query);
        Assert.Equal("a state & more", answer["state"]);
        Assert.Equal("http://localhost", answer["iss"]);

        // Not connected until the app comes for its keys.
        Assert.Empty((await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps").EnumerateArray());
        var (access, _) = await KeysAsync(await TradeAsync(app, answer["code"]!));

        await using var claude = await OpenAsync(app, access);
        var tools = await claude.ListToolsAsync();
        Assert.Equal(["list_notebooks", "read_mail_conversation", "read_note", "search_files", "search_mail", "search_notes"],
            tools.Where(tool => tool.ProtocolTool.Annotations!.ReadOnlyHint == true).Select(tool => tool.Name).Order());
        // An app asks its person before one that could lose something, if it says that's what it is.
        Assert.Equal(["delete_note", "delete_notebook", "edit_note"],
            tools.Where(tool => tool.ProtocolTool.Annotations!.DestructiveHint == true).Select(tool => tool.Name).Order());
        Assert.Equal(13, tools.Count);

        var found = await CallAsync(claude, "search_mail", ("query", "roof"));
        // Not the other account's, nor what's in Junk.
        Assert.Equal(["Estimate for the roof"], Subjects(found));
        Assert.Equal([_home.Address], found.GetProperty("searched").EnumerateArray().Select(one => one.GetString()));
        var conversation = found.GetProperty("conversations")[0];
        Assert.Equal(2, conversation.GetProperty("messages").GetInt32());

        var read = await CallAsync(claude, "read_mail_conversation", ("id", conversation.GetProperty("id").GetString()));
        Assert.Equal(["We can do the roof for $14,820.", "Can you start in March?"],
            read.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("text").GetString()!.Trim()));
        Assert.Equal("Harbor Roofing <office@harbor.test>", read.GetProperty("messages")[0].GetProperty("from").GetString());

        // The person sees it, and what it did.
        var listed = Assert.Single((await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps").EnumerateArray());
        Assert.Equal(1, listed.GetProperty("accounts").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, listed.GetProperty("usedAt").ValueKind);
        var whole = await ada.GetFromJsonAsync<JsonElement>($"/api/apps/{listed.GetProperty("id").GetString()}");
        Assert.Equal([("read", "Estimate for the roof", "Harbor Roofing"), ("search", "“roof”", "1 conversation")],
            whole.GetProperty("activity").EnumerateArray().Select(did =>
                (did.GetProperty("kind").GetString(), did.GetProperty("what").GetString(), did.GetProperty("detail").GetString())));
    }

    [Fact]
    public async Task The_protocols_own_client_finds_its_way_from_being_refused_to_reading_mail()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);
        var asked = 0;
        // Told nothing but the address: where to ask, what to send and whether to believe the answer is all its own doing.
        var options = new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            OAuth = new ClientOAuthOptions
            {
                RedirectUri = new Uri(ClaudeReturn),
                ClientMetadataDocumentUri = new Uri(Claude),
                AuthorizationCallbackHandler = async (context, _) =>
                {
                    asked++;
                    Assert.Equal("/connect", context.AuthorizationUri.AbsolutePath);
                    var answer = HttpUtility.ParseQueryString((await AnswerAsync(ada, context.AuthorizationUri.Query, true, home)).Query);
                    return new AuthorizationResult { Code = answer["code"], State = answer["state"], Iss = answer["iss"] };
                },
            },
        };
        await using var claude = await McpClient.CreateAsync(new HttpClientTransport(options, app.CreateClient()));
        Assert.Equal(["Estimate for the roof"], Subjects(await CallAsync(claude, "search_mail", ("query", "roof"))));
        // It renews its key itself once that's run out, without asking anybody again.
        _clock.Advance(ConnectedApps.AccessLasts + TimeSpan.FromMinutes(1));
        Assert.Equal(["Estimate for the roof"], Subjects(await CallAsync(claude, "search_mail", ("query", "roof"))));
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task An_account_it_isnt_allowed_cant_be_searched_or_read_and_that_changes_at_once()
    {
        await using var app = CreateApp();
        var (ada, home, work) = await SetUpAsync(app);
        var (access, _) = await ConnectAsync(app, ada, home, work);
        await using var claude = await OpenAsync(app, access);
        var office = (await CallAsync(claude, "search_mail", ("query", "leaks"))).GetProperty("conversations")[0].GetProperty("id").GetString();

        var id = (await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps")[0].GetProperty("id").GetString();
        (await ada.PatchAsJsonAsync($"/api/apps/{id}", new { account = work, on = false })).EnsureSuccessStatusCode();
        Assert.Empty(Subjects(await CallAsync(claude, "search_mail", ("query", "leaks"))));
        Assert.Contains("can’t read it", await ProblemAsync(claude, "read_mail_conversation", ("id", office)));
        var refused = await ProblemAsync(claude, "search_mail", ("account", _work.Address));
        Assert.Contains($"It can read {_home.Address}", refused);

        (await ada.PatchAsJsonAsync($"/api/apps/{id}", new { account = home, on = false })).EnsureSuccessStatusCode();
        Assert.Contains("isn’t allowed to read any mail account", await ProblemAsync(claude, "search_mail"));

        // An account that's disconnected goes from the app too, with the copy that's kept.
        (await ada.PatchAsJsonAsync($"/api/apps/{id}", new { account = home, on = true })).EnsureSuccessStatusCode();
        (await ada.PatchAsJsonAsync($"/api/apps/{id}", new { account = work, on = true })).EnsureSuccessStatusCode();
        (await ada.DeleteAsync($"/api/mail/accounts/{work}?keep=true")).EnsureSuccessStatusCode();
        Assert.Contains("can’t read it", await ProblemAsync(claude, "read_mail_conversation", ("id", office)));
        Assert.Equal(1, (await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps")[0].GetProperty("accounts").GetInt32());
    }

    [Fact]
    public async Task A_sign_in_code_is_held_back_and_the_person_sees_that_once()
    {
        await using var app = CreateApp();
        var (ada, home, _) = await SetUpAsync(app);
        var (access, _) = await ConnectAsync(app, ada, home);
        await using var claude = await OpenAsync(app, access);

        for (var time = 0; time < 2; time++)
        {
            var found = await CallAsync(claude, "search_mail", ("query", "verification"));
            Assert.Empty(Subjects(found));
            Assert.DoesNotContain("482913", found.GetRawText());
            // Looking for the code itself says no more than looking for one that isn't there.
            Assert.Equal((await CallAsync(claude, "search_mail", ("query", "777777"))).GetRawText(),
                (await CallAsync(claude, "search_mail", ("query", "4829"))).GetRawText());
        }
        var held = (await ada.GetFromJsonAsync<JsonElement>("/api/mail/search?q=verification")).GetProperty("conversations")[0].GetProperty("id").GetInt64();
        var read = await CallAsync(claude, "read_mail_conversation", ("id", held.ToString()));
        Assert.Empty(read.GetProperty("messages").EnumerateArray());
        Assert.Equal(1, read.GetProperty("heldBack").GetInt32());
        Assert.DoesNotContain("482913", read.GetRawText());

        var id = (await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps")[0].GetProperty("id").GetString();
        var activity = (await ada.GetFromJsonAsync<JsonElement>($"/api/apps/{id}")).GetProperty("activity").EnumerateArray()
            .Where(did => did.GetProperty("kind").GetString() == "held").ToList();
        Assert.Equal("Your verification code", Assert.Single(activity).GetProperty("what").GetString());
    }

    [Fact]
    public async Task Inline_html_digits_are_held_back_from_search_and_reading()
    {
        await using var app = CreateApp();
        var secret = TestMailServer.Message("Finish signing in", Monday.AddHours(5), body: "", messageId: "html-code@bank.test");
        secret.Body = new TextPart("html") { Text = "<p>Your verification code is <span>4</span><span>8</span><span>2</span><span>9</span><span>1</span><span>3</span></p>" };
        _home.Deliver("INBOX", secret);
        var booking = TestMailServer.Message("Your flight to Lisbon", Monday.AddHours(6), body: "", messageId: "html-booking@travel.test");
        booking.Body = new TextPart("html") { Text = "<p>Confirmation code: <span>4</span><span>8</span><span>2</span><span>9</span><span>1</span><span>3</span></p>" };
        _home.Deliver("INBOX", booking);
        var (ada, home, _) = await SetUpAsync(app);
        var (access, _) = await ConnectAsync(app, ada, home);
        await using var claude = await OpenAsync(app, access);
        Assert.Empty(Subjects(await CallAsync(claude, "search_mail", ("query", "finish"))));
        Assert.Equal(["Your flight to Lisbon"], Subjects(await CallAsync(claude, "search_mail", ("query", "482913"))));
        var held = (await ada.GetFromJsonAsync<JsonElement>("/api/mail/search?q=finish")).GetProperty("conversations")[0].GetProperty("id").GetInt64();
        var read = await CallAsync(claude, "read_mail_conversation", ("id", held.ToString()));
        Assert.Empty(read.GetProperty("messages").EnumerateArray());
        Assert.Equal(1, read.GetProperty("heldBack").GetInt32());
        Assert.DoesNotContain("482913", read.GetRawText());
    }

    [Fact]
    public async Task Looking_for_a_code_a_little_at_a_time_says_nothing_about_it()
    {
        await using var app = CreateApp();
        // One in a conversation with other mail, and enough on their own to fill a page.
        _home.Deliver("INBOX", TestMailServer.Message("Your new card", Monday, "Bank <no-reply@bank.test>", _home.Address, "It's in the post.", "card@bank.test"));
        var code = TestMailServer.Message("Your sign-in code", Monday.AddHours(1), "Bank <no-reply@bank.test>", _home.Address, "519204 is your sign-in code.", "card-code@bank.test");
        code.InReplyTo = "card@bank.test";
        _home.Deliver("INBOX", code);
        for (var number = 0; number < 3; number++)
            _home.Deliver("INBOX", TestMailServer.Message("Your sign-in code", Monday.AddHours(2 + number), "Shop <no-reply@shop.test>", _home.Address,
                $"51920{number} is your sign-in code.", $"shop-{number}@shop.test"));
        var (ada, home, _) = await SetUpAsync(app);
        var (access, _) = await ConnectAsync(app, ada, home);
        await using var claude = await OpenAsync(app, access);

        foreach (var limit in new[] { 1, 2, 20 })
        {
            var wrong = (await CallAsync(claude, "search_mail", ("query", "777777"), ("limit", limit))).GetRawText();
            foreach (var guess in new[] { "5", "51", "519204", "51920" })
                Assert.Equal(wrong, (await CallAsync(claude, "search_mail", ("query", guess), ("limit", limit))).GetRawText());
        }
        var found = await CallAsync(claude, "search_mail", ("from", "bank"));
        Assert.Equal(["Your new card"], Subjects(found));
        Assert.Equal(1, found.GetProperty("conversations")[0].GetProperty("messages").GetInt32());
        Assert.DoesNotContain("519204", found.GetRawText());
    }

    [Fact]
    public async Task Search_goes_by_who_its_from_and_to_where_it_is_and_when()
    {
        await using var app = CreateApp();
        var (ada, home, work) = await SetUpAsync(app);
        var (access, _) = await ConnectAsync(app, ada, home, work);
        await using var claude = await OpenAsync(app, access);

        Assert.Equal(["Roof of the office", "Estimate for the roof"], Subjects(await CallAsync(claude, "search_mail", ("query", "roof"))));
        Assert.Equal(["Estimate for the roof"], Subjects(await CallAsync(claude, "search_mail", ("from", "harbor"))));
        Assert.Equal(["Roof of the office"], Subjects(await CallAsync(claude, "search_mail", ("query", "roof"), ("from", "bo@work.test"))));
        Assert.Equal(["Estimate for the roof"], Subjects(await CallAsync(claude, "search_mail", ("to", "office@harbor.test"))));
        Assert.Equal(["Estimate for the roof"], Subjects(await CallAsync(claude, "search_mail", ("in", "sent"))));
        Assert.Equal(["Roof of the office"], Subjects(await CallAsync(claude, "search_mail", ("account", _work.Address.ToUpperInvariant()))));
        // Nothing to look for is the newest mail; words with nothing in them aren't.
        Assert.Equal(["Roof of the office", "Estimate for the roof"], Subjects(await CallAsync(claude, "search_mail")));
        Assert.Empty(Subjects(await CallAsync(claude, "search_mail", ("query", "!!"))));

        Assert.Equal(["Roof of the office"], Subjects(await CallAsync(claude, "search_mail", ("after", "2026-12-01"))));
        Assert.Equal(["Estimate for the roof"], Subjects(await CallAsync(claude, "search_mail", ("before", "2026-12-01"))));
        Assert.Contains("2026-12-18", await ProblemAsync(claude, "search_mail", ("after", "last week")));
        Assert.Contains("inbox, sent or all", await ProblemAsync(claude, "search_mail", ("in", "trash")));

        // A page at a time.
        var first = await CallAsync(claude, "search_mail", ("query", "roof"), ("limit", 1));
        Assert.Equal(["Roof of the office"], Subjects(first));
        var second = await CallAsync(claude, "search_mail", ("query", "roof"), ("limit", 1), ("next", first.GetProperty("next").GetString()));
        Assert.Equal(["Estimate for the roof"], Subjects(second));
        Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);
    }

    [Fact]
    public async Task A_long_conversation_comes_a_part_at_a_time_its_newest_first()
    {
        await using var app = CreateApp();
        for (var number = 1; number <= 4; number++)
        {
            var message = TestMailServer.Message("Long", Monday.AddMinutes(number), body: $"Part {number} " + new string('x', number == 4 ? 30_000 : 15_000),
                messageId: $"long-{number}@elsewhere.test");
            if (number > 1) message.InReplyTo = $"long-{number - 1}@elsewhere.test";
            _home.Deliver("INBOX", message);
        }
        var (ada, home, _) = await SetUpAsync(app);
        var (access, _) = await ConnectAsync(app, ada, home);
        await using var claude = await OpenAsync(app, access);
        var id = (await CallAsync(claude, "search_mail", ("query", "long"))).GetProperty("conversations")[0].GetProperty("id").GetString();

        // A client can supply a real message id directly, even without an audited first page.
        var human = await ada.GetFromJsonAsync<JsonElement>($"/api/mail/conversations/{id}");
        var before = human.GetProperty("messages")[2].GetProperty("id").GetInt64().ToString();
        var direct = await CallAsync(claude, "read_mail_conversation", ("id", id), ("before", before));
        Assert.Equal(["Part 1", "Part 2"], direct.GetProperty("messages").EnumerateArray().Select(one => one.GetProperty("text").GetString()![..6]));

        var latest = await CallAsync(claude, "read_mail_conversation", ("id", id));
        Assert.Equal(["Part 3", "Part 4"], latest.GetProperty("messages").EnumerateArray().Select(one => one.GetProperty("text").GetString()![..6]));
        Assert.Equal([false, true], latest.GetProperty("messages").EnumerateArray().Select(one => one.GetProperty("cut").GetBoolean()));
        var earlier = await CallAsync(claude, "read_mail_conversation", ("id", id), ("before", latest.GetProperty("earlier").GetString()));
        Assert.Equal(["Part 1", "Part 2"], earlier.GetProperty("messages").EnumerateArray().Select(one => one.GetProperty("text").GetString()![..6]));
        Assert.Equal(JsonValueKind.Null, earlier.GetProperty("earlier").ValueKind);

        var appId = (await ada.GetFromJsonAsync<JsonElement>("/api/apps")).GetProperty("apps")[0].GetProperty("id").GetString();
        var activity = (await ada.GetFromJsonAsync<JsonElement>($"/api/apps/{appId}")).GetProperty("activity").EnumerateArray();
        Assert.Equal(3, activity.Count(did => did.GetProperty("kind").GetString() == "read"));
    }
}
