using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Home;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Homebase.Tests;

/// <summary>
/// Somebody's money from Ask Linc on their Home (docs/home.md, Ask Linc): each person's own key, kept sealed and never said
/// again, asked with by the host alone; and what Ask Linc says, read so that nothing it doesn't know looks like nothing.
/// </summary>
public sealed class AskLincTests : IDisposable
{
    private const string Good = "linc_0123456789abcdef", Other = "linc_fedcba9876543210", First = AskLincService.First;
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 17, 41, 0, TimeSpan.Zero);

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-linc-").FullName;
    private readonly Linc _linc = new();
    private readonly Clock _clock = new() { Now = Now };

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Ask Linc, as the host sees it.</summary>
    private sealed class Linc : HttpMessageHandler
    {
        public List<(string Path, string? Key)> Asked { get; } = [];
        public HashSet<string> Keys { get; } = [Good, Other];
        public Func<string, (HttpStatusCode, string)?>? Instead { get; set; }
        public Func<string, string?, Task>? Before { get; set; }
        public Dictionary<string, object?> Summary { get; } = new()
        {
            ["currency"] = "USD", ["status"] = "current", ["asOf"] = "2026-12-22T12:00:00.000Z", ["oldestSourceAsOf"] = "2026-12-17T12:00:00.000Z",
            ["computedAt"] = "2026-12-22T12:05:00.000Z", ["netWorth"] = 1500.5, ["netWorthLeavesOut"] = Array.Empty<string>(), ["cash"] = 1000,
            ["investments"] = 800.5, ["debt"] = 300, ["homeValue"] = null, ["somethingNew"] = new { a = 1 },
            ["accounts"] = new object[]
            {
                new { id = "a", name = "Checking", institution = "Bank", group = "cash", type = "checking", balance = (double?)1000, currency = (string?)"USD", asOf = (string?)"2026-12-17T12:00:00.000Z", isStale = true },
                new { id = "b", name = "Old card", institution = (string?)null, group = "debt", type = "credit", balance = (double?)null, currency = (string?)null, asOf = (string?)"2026-12-22T12:00:00.000Z", isStale = false },
            },
            ["warnings"] = Array.Empty<object>()
        };
        public List<object> Points { get; } = [Point("2026-11-23", 1400), Point("2026-12-01", 1450), Point("2026-12-21", 1490)];
        public object[] Transactions { get; set; } =
        [
            new { id = "1", date = "2026-12-21", description = "GREEN HILL MKT 0042", merchant = (string?)"Green Hill Market", amount = (double?)-84.12, currency = "USD", type = "expense", category = (string?)"Groceries" },
            new { id = "2", date = "2026-12-19", description = "Transfer", merchant = (string?)null, amount = (double?)null, currency = "USD", type = "transfer_out", category = (string?)null },
            new { id = "3", date = "someday", description = "Nonsense", merchant = (string?)null, amount = (double?)1, currency = "USD", type = "income", category = (string?)null },
        ];

        public static object Point(string date, double? netWorth, string? status = "current", string[]? leavesOut = null, double? homeValue = null, string currency = "USD") =>
            new { date, currency, status, netWorth, netWorthLeavesOut = leavesOut ?? [], homeValue };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var key = request.Headers.Authorization is { Scheme: "Bearer" } said ? said.Parameter : null;
            var path = request.RequestUri!.PathAndQuery;
            Asked.Add((path, key));
            Assert.Equal("linc.test", request.RequestUri.Host);
            Assert.Equal("Uncloud/1.0 https://www.uncloud.life", request.Headers.UserAgent.ToString());
            if (Before is not null) await Before(path, key);
            var (status, body) = Instead?.Invoke(path) ?? (key is null || !Keys.Contains(key)
                ? (HttpStatusCode.Unauthorized, """{"error":"A valid API key is required."}""")
                : (HttpStatusCode.OK, JsonSerializer.Serialize(path.Split('?')[0] switch
                {
                    "/api/v1/summary" => Summary,
                    "/api/v1/history" => new { points = Points },
                    _ => (object)new { status = Summary["status"], oldestSourceAsOf = Summary["oldestSourceAsOf"], transactions = Transactions }
                })));
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private AskLincOptions Options => new() { Address = new Uri("https://linc.test"), Handler = _linc, Clock = _clock };

    private TestHost Host() => new(Path.Combine(_temporary, "Config"), linc: Options);

    private static Task<HttpResponseMessage> ConnectAsync(HttpClient client, string? key, string? name = null) =>
        client.PostAsJsonAsync("/api/home/linc", new { key, name });

    /// <summary>Connects one, and says where it's read.</summary>
    private static async Task<string> ConnectedAsync(HttpClient client, string key, string? name = null)
    {
        var response = await ConnectAsync(client, key, name);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return $"/api/home/linc/{(await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("added").GetString()}";
    }

    private static async Task<string[]> NamesAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/api/home")).GetProperty("linc").GetProperty("connections").EnumerateArray().Select(each => each.GetProperty("name").GetString()!)];

    private static async Task<JsonElement> ReadAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string? State(JsonElement answer) => answer.GetProperty("state").GetString();

    /// <summary>What's said to somebody connected, without a host around it.</summary>
    private async Task<LincSummary> SaidAsync() => (await Alone().SummaryAsync("u", First, default)).Said!;

    private AskLincService Alone()
    {
        var database = new ControlDatabase(Path.Combine(_temporary, "Alone"));
        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT OR IGNORE INTO users(id, username, display_name, password_hash, is_admin, created_at) VALUES ('u', 'u', 'U', '', 0, '')";
            command.ExecuteNonQuery();
        }
        var connectors = new ConnectorStore(database, new SecretProtector(Path.Combine(_temporary, "Alone")));
        connectors.Save("u", AskLincService.ProviderName, Good, null);
        return new AskLincService(Options, connectors, NullLogger<AskLincService>.Instance);
    }

    [Fact]
    public async Task Each_person_connects_their_own_and_the_key_is_never_said_again()
    {
        string at;
        await using (var app = Host())
        {
            var owner = await app.SignUpAsync();
            var sam = await app.AddUserAsync(owner, "sam");
            Assert.Equal("unset", State(await ReadAsync(owner, "/api/home/linc/first")));
            Assert.Equal("unset", State(await ReadAsync(owner, "/api/home/linc/first/transactions")));
            Assert.Empty(_linc.Asked);

            var connected = await ConnectAsync(owner, $" {Good}\n");
            Assert.Equal(HttpStatusCode.OK, connected.StatusCode);
            at = $"/api/home/linc/{(await connected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("added").GetString()}";
            var said = await ReadAsync(owner, at);
            Assert.Equal("ready", State(said));
            Assert.Equal(1500.5, said.GetProperty("said").GetProperty("netWorth").GetDouble());
            Assert.All(_linc.Asked, asked => Assert.Equal(Good, asked.Key));
            var home = await owner.GetStringAsync("/api/home");
            Assert.Equal(["Ask Linc"], await NamesAsync(owner));
            Assert.All(new[] { home, said.GetRawText(), await connected.Content.ReadAsStringAsync() }, each => Assert.DoesNotContain(Good, each));

            // An administrator's is no more anybody else's than theirs is the administrator's.
            Assert.Equal("unset", State(await ReadAsync(sam, at)));
            Assert.Empty(await NamesAsync(sam));
            Assert.Equal(HttpStatusCode.NotFound, (await sam.PutAsJsonAsync(at, new { name = "Mine" })).StatusCode);
            await sam.DeleteAsync(at);
            Assert.Equal("ready", State(await ReadAsync(owner, at)));
            foreach (var path in new[] { at, $"{at}/transactions" })
                Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync(path)).StatusCode);
        }
        SqliteConnection.ClearAllPools();
        // Nor is it in anything that's kept.
        foreach (var file in Directory.EnumerateFiles(_temporary, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain(Good, Encoding.Latin1.GetString(await File.ReadAllBytesAsync(file)));

        // It's still theirs when Uncloud starts again, until they take it away.
        await using var again = Host();
        var back = await again.SignInAsync("owner");
        Assert.Equal("ready", State(await ReadAsync(back, at)));
        Assert.Equal(HttpStatusCode.OK, (await back.DeleteAsync(at)).StatusCode);
        Assert.Equal("unset", State(await ReadAsync(back, at)));
    }

    [Fact]
    public async Task A_key_that_is_refused_changes_nothing()
    {
        await using var app = Host();
        var owner = await app.SignUpAsync();
        // What isn't one of Ask Linc's never leaves here.
        foreach (var key in new[] { null, "", "hunter2hunter2", "linc_", "linc_0123 456789abcdef", "linc_0123456789abcdef\r\nX: y", "linc_" + new string('a', 300) })
            Assert.Equal(HttpStatusCode.BadRequest, (await ConnectAsync(owner, key)).StatusCode);
        Assert.Empty(_linc.Asked);

        var at = await ConnectedAsync(owner, Good, "Personal");
        // The same whether it's another or in place of the last.
        foreach (var connect in new Func<string, Task<HttpResponseMessage>>[] { key => ConnectAsync(owner, key), key => owner.PutAsJsonAsync(at, new { key, name = "Changed" }) })
        {
            var refused = await connect("linc_notarealkeyatall");
            // Not 401, which would say they're signed out of Uncloud.
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("didn’t accept", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
            _linc.Instead = _ => (HttpStatusCode.BadGateway, "<html>");
            Assert.Equal(HttpStatusCode.Conflict, (await connect(Other)).StatusCode);
            _linc.Instead = _ => (HttpStatusCode.Forbidden, """{"error":"Verify your email."}""");
            Assert.Equal(HttpStatusCode.BadRequest, (await connect(Other)).StatusCode);
            _linc.Instead = null;
        }
        Assert.Equal(["Personal"], await NamesAsync(owner));
        Assert.Equal("ready", State(await ReadAsync(owner, at)));
        // Nothing in Ask Linc yet is nothing wrong with the key.
        _linc.Instead = _ => (HttpStatusCode.NotFound, """{"error":"No data yet.","code":"NO_DATA"}""");
        Assert.Equal("empty", State(await ReadAsync(owner, await ConnectedAsync(owner, Other))));
    }

    [Fact]
    public async Task Somebody_can_connect_several_and_each_widget_is_for_one()
    {
        await using var app = Host();
        var owner = await app.SignUpAsync();
        var personal = await ConnectedAsync(owner, Good);
        _linc.Summary["netWorth"] = 7;
        var business = await ConnectedAsync(owner, Other, " Business ");
        Assert.Equal(["Ask Linc", "Business"], await NamesAsync(owner));
        double Worth(JsonElement answer) => answer.GetProperty("said").GetProperty("netWorth").GetDouble();
        Assert.Equal((1500.5, 7), (Worth(await ReadAsync(owner, personal)), Worth(await ReadAsync(owner, business))));

        string Id(string at) => at.Split('/')[^1];
        var arranged = await owner.PutAsJsonAsync("/api/home", new { supportsLincAccounts = true, widgets = new object[]
        {
            new { kind = "linc-net-worth", size = "small", linc = Id(personal) }, new { kind = "linc-net-worth", size = "small", linc = Id(business) }, new { kind = "linc", size = "large" }
        } });
        Assert.Equal([Id(personal), Id(business), null], (await arranged.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("widgets").EnumerateArray().Select(each => each.GetProperty("linc").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync("/api/home", new { widgets = new[] { new { kind = "linc", size = "large", linc = "../x" } } })).StatusCode);

        // A pre-upgrade tab cannot erase account assignments by resizing or removing widgets.
        foreach (var stale in new object[][] { [new { kind = "linc-net-worth", size = "large" }], [] })
            Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync("/api/home", new { widgets = stale })).StatusCode);
        Assert.Equal([Id(personal), Id(business), null], (await owner.GetFromJsonAsync<JsonElement>("/api/home")).GetProperty("widgets").EnumerateArray().Select(each => each.GetProperty("linc").GetString()));
        // A current tab can deliberately remove them.
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("/api/home", new { supportsLincAccounts = true, widgets = Array.Empty<object>() })).StatusCode);

        // The same one twice would only be the same money twice.
        var twice = await ConnectAsync(owner, Good, "Again");
        Assert.Contains("“Ask Linc”", (await twice.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(business, new { key = Good })).StatusCode);

        // A name's changed without asking Ask Linc, and a key can stay the same.
        var asked = _linc.Asked.Count;
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(personal, new { key = "", name = "Personal" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(personal, new { name = new string('a', 41) })).StatusCode);
        Assert.Equal(asked, _linc.Asked.Count);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(personal, new { key = Good })).StatusCode);
        // Which comes first doesn't change with it.
        Assert.Equal(["Personal", "Business"], await NamesAsync(owner));

        await owner.DeleteAsync(personal);
        Assert.Equal(("unset", "ready"), (State(await ReadAsync(owner, personal)), State(await ReadAsync(owner, business))));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync(personal, new { key = Good })).StatusCode);
        Assert.Equal(["Business"], await NamesAsync(owner));
        // Without a name of their own, they're told apart by a number.
        await ConnectedAsync(owner, Good);
        _linc.Keys.Add("linc_athirdkeyofmine");
        await ConnectedAsync(owner, "linc_athirdkeyofmine");
        Assert.Equal(["Business", "Ask Linc", "Ask Linc 2"], await NamesAsync(owner));
    }

    [Fact]
    public async Task Retrying_a_connection_returns_its_saved_id_without_asking_the_provider_again()
    {
        await using var app = Host();
        var owner = await app.SignUpAsync();
        var connectionId = Guid.NewGuid().ToString("N");
        var request = new { key = Good, name = "Personal", connectionId };
        var first = await owner.PostAsJsonAsync("/api/home/linc", request);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(connectionId, (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("added").GetString());
        // The host saved the key, but the browser didn't receive the result and Ask Linc went offline.
        var asked = _linc.Asked.Count;
        _linc.Instead = _ => (HttpStatusCode.BadGateway, "<html>");
        var replay = await owner.PostAsJsonAsync("/api/home/linc", request);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(connectionId, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("added").GetString());
        Assert.Equal(asked, _linc.Asked.Count);
        Assert.Equal(["Personal"], await NamesAsync(owner));
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/home/linc", new { key = Other, connectionId })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/home/linc", new { key = Good, connectionId = "first" })).StatusCode);
        _linc.Instead = null;
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/home/linc", new { key = Good, connectionId = Guid.NewGuid().ToString("N") })).StatusCode);
    }

    [Fact]
    public async Task Connections_with_unreadable_secrets_can_be_replaced_or_removed()
    {
        await using var app = Host();
        var owner = await app.SignUpAsync();
        var other = await app.AddUserAsync(owner, "sam");
        var at = await ConnectedAsync(owner, Good, "Personal");
        var me = (await owner.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user").GetProperty("id").GetString()!;
        void Damage()
        {
            using var connection = app.Services.GetRequiredService<ControlDatabase>().Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE connectors SET secret = X'00' WHERE user_id = $user AND provider = $provider";
            command.Parameters.AddWithValue("$user", me);
            command.Parameters.AddWithValue("$provider", $"asklinc:{at.Split('/')[^1]}");
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        Damage();
        Assert.Equal("unset", State(await ReadAsync(owner, at)));
        await other.DeleteAsync(at);
        Assert.Equal(["Personal"], await NamesAsync(owner));
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(at, new { key = Other })).StatusCode);
        Assert.Equal("ready", State(await ReadAsync(owner, at)));
        Assert.Equal(["Personal"], await NamesAsync(owner));

        Damage();
        Assert.Equal(HttpStatusCode.OK, (await owner.DeleteAsync(at)).StatusCode);
        Assert.Empty(await NamesAsync(owner));
        Assert.Equal("unset", State(await ReadAsync(owner, at)));
        await ConnectedAsync(owner, Other);
    }

    [Fact]
    public async Task The_one_from_when_there_could_only_be_one_stays_what_its_widgets_are_for()
    {
        await using var app = Host();
        var owner = await app.SignUpAsync();
        var me = (await owner.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("user").GetProperty("id").GetString()!;
        app.Services.GetRequiredService<ConnectorStore>().Save(me, AskLincService.ProviderName, Good, null);
        await owner.PutAsJsonAsync("/api/home", new { widgets = new[] { new { kind = "linc-accounts", size = "large" }, new { kind = "date", size = "small" } } });
        async Task<string?[]> ForAsync() =>
            [.. (await owner.GetFromJsonAsync<JsonElement>("/api/home")).GetProperty("widgets").EnumerateArray().Select(each => each.GetProperty("linc").GetString())];
        Assert.Equal(new string?[] { First, null }, await ForAsync());
        Assert.Equal("ready", State(await ReadAsync(owner, "/api/home/linc/first")));
        await ConnectedAsync(owner, Other, "Business");
        Assert.Equal(["Ask Linc", "Business"], await NamesAsync(owner));

        // Once it's gone they're for nothing, rather than for somebody else's money.
        await owner.DeleteAsync("/api/home/linc/first");
        Assert.Equal(new string?[] { null, null }, await ForAsync());
        Assert.Equal(["Business"], await NamesAsync(owner));
    }

    [Fact]
    public async Task Several_widgets_are_one_request_every_few_minutes()
    {
        using var linc = Alone();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => linc.SummaryAsync("u", First, default)));
        _clock.Now = Now.AddMinutes(4);
        await linc.SummaryAsync("u", First, default);
        Assert.Equal(["/api/v1/summary", "/api/v1/history?from=2026-11-22"], _linc.Asked.Select(asked => asked.Path));
        _clock.Now = Now.AddMinutes(6);
        await linc.SummaryAsync("u", First, default);
        Assert.Equal(4, _linc.Asked.Count);
        await linc.TransactionsAsync("u", First, default);
        Assert.Equal("/api/v1/transactions?limit=10", _linc.Asked[^1].Path);
    }

    [Fact]
    public async Task What_it_last_said_stands_for_a_while_when_it_cannot_be_reached_but_not_once_the_key_is_refused()
    {
        using var linc = Alone();
        await linc.SummaryAsync("u", First, default);
        _linc.Instead = _ => (HttpStatusCode.TooManyRequests, """{"error":"Too many requests"}""");
        _clock.Now = Now.AddMinutes(30);
        var cached = await linc.SummaryAsync("u", First, default);
        Assert.Equal(LincState.Ready, cached.State);
        Assert.Equal(Now, cached.CachedAt);
        var asked = _linc.Asked.Count;
        Assert.Equal(Now, (await linc.SummaryAsync("u", First, default)).CachedAt);
        Assert.Equal(asked, _linc.Asked.Count);
        _clock.Now = Now.AddMinutes(61);
        Assert.Equal("unavailable", (await Assert.ThrowsAsync<LibraryException>(() => linc.SummaryAsync("u", First, default))).Code);

        _linc.Instead = null;
        _clock.Now = Now.AddMinutes(70);
        var recovered = await linc.SummaryAsync("u", First, default);
        Assert.Equal(LincState.Ready, recovered.State);
        Assert.Null(recovered.CachedAt);
        // Something on the way that refuses it isn't Ask Linc refusing the key.
        _linc.Instead = _ => (HttpStatusCode.Unauthorized, "<html>Blocked</html>");
        _clock.Now = Now.AddMinutes(80);
        Assert.Equal(LincState.Ready, (await linc.SummaryAsync("u", First, default)).State);
        _linc.Instead = null;
        _linc.Keys.Clear();
        _clock.Now = Now.AddMinutes(90);
        Assert.Equal((LincState.Refused, null), (await linc.SummaryAsync("u", First, default)) is var answer ? (answer.State, answer.Said) : default);
    }

    [Fact]
    public async Task A_failed_refresh_does_not_claim_the_account_is_still_empty()
    {
        using var linc = Alone();
        _linc.Instead = _ => (HttpStatusCode.NotFound, """{"error":"No data yet.","code":"NO_DATA"}""");
        Assert.Equal(LincState.Empty, (await linc.SummaryAsync("u", First, default)).State);
        _clock.Now = Now.AddMinutes(2);
        _linc.Instead = _ => (HttpStatusCode.BadGateway, "{}");
        Assert.Equal("unavailable", (await Assert.ThrowsAsync<LibraryException>(() => linc.SummaryAsync("u", First, default))).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_older_connection_cannot_overwrite_a_later_change(bool disconnect)
    {
        using var linc = Alone();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _linc.Before = (path, key) =>
        {
            if (path != "/api/v1/summary" || key != Other) return Task.CompletedTask;
            started.SetResult();
            return release.Task;
        };
        var pending = linc.ChangeAsync("u", First, Other, null, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            if (disconnect) linc.Disconnect("u", First);
            else await linc.ChangeAsync("u", First, Good, null, default);
        }
        finally { release.SetResult(); }
        Assert.Equal("conflict", (await Assert.ThrowsAsync<LibraryException>(() => pending)).Code);
        Assert.Equal(disconnect ? 0 : 1, linc.Connections("u").Count);
        _clock.Now = Now.AddMinutes(6);
        Assert.Equal(disconnect ? LincState.Unset : LincState.Ready, (await linc.SummaryAsync("u", First, default)).State);
        if (!disconnect) Assert.Equal(Good, _linc.Asked[^1].Key);
    }

    [Fact]
    public async Task An_answer_keeps_the_name_of_the_key_it_was_read_with()
    {
        using var linc = Alone();
        await linc.ChangeAsync("u", First, null, "Personal", default);
        await linc.AddAsync("u", Other, "Business", default);
        const string replacement = "linc_replacementkey";
        _linc.Keys.Add(replacement);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _linc.Before = (path, key) =>
        {
            if (key != Good || path != "/api/v1/summary") return Task.CompletedTask;
            started.SetResult();
            return release.Task;
        };
        var pending = linc.SummaryAsync("u", First, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try { await linc.ChangeAsync("u", First, replacement, "Savings", default); }
        finally { release.SetResult(); }
        Assert.Equal("Personal", (await pending).Called);
        Assert.Equal("Savings", (await linc.SummaryAsync("u", First, default)).Called);
        Assert.Equal("Savings", (await linc.TransactionsAsync("u", First, default)).Called);
    }

    [Fact]
    public async Task Another_key_starts_again()
    {
        await using var app = Host();
        var owner = await app.SignUpAsync();
        var at = await ConnectedAsync(owner, Good);
        await ReadAsync(owner, at);
        _linc.Summary["netWorth"] = 7;
        await owner.PutAsJsonAsync(at, new { key = Other });
        Assert.Equal(7, (await ReadAsync(owner, at)).GetProperty("said").GetProperty("netWorth").GetDouble());
        Assert.Equal(Other, _linc.Asked[^1].Key);
    }

    [Fact]
    public async Task What_is_not_known_is_never_zero()
    {
        _linc.Summary["debt"] = null;
        _linc.Summary["netWorthLeavesOut"] = new[] { "debt" };
        var said = await SaidAsync();
        Assert.Null(said.Debt);
        Assert.Equal(["debt"], said.LeavesOut);
        // Every day before counted a debt, so none can be compared.
        Assert.Empty(said.Points);
        Assert.Null(said.Change);
        Assert.Equal(new LincAccount("b", "Old card", null, "debt", null, null, null), said.Accounts[1]);
        Assert.Equal(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero), said.Accounts[0].Old);
        Assert.Null(said.Old);
    }

    [Fact]
    public async Task How_far_it_has_come_is_only_between_days_that_count_the_same_things()
    {
        _linc.Points.InsertRange(0,
        [
            Linc.Point("2026-11-22", 90, status: "partial"), Linc.Point("2026-11-22", 90, leavesOut: ["investments"]), Linc.Point("2026-11-22", 90, homeValue: 50),
            Linc.Point("2026-11-22", 90, currency: "EUR"), Linc.Point("2026-11-22", null), Linc.Point("never", 90)
        ]);
        _linc.Points.Add(Linc.Point("2026-12-10", 1460, status: null));
        var said = await SaidAsync();
        Assert.Equal(["2026-11-23 1400", "2026-12-01 1450", "2026-12-10 1460", "2026-12-21 1490", "2026-12-22 1500.5"],
            said.Points.Select(point => FormattableString.Invariant($"{point.Day} {point.NetWorth}")));
        Assert.Equal(new LincChange(100.5, 29), said.Change);
    }

    [Theory]
    [InlineData("stale", true, false)]
    [InlineData("partial", true, true)]
    [InlineData("unavailable", true, true)]
    public async Task What_is_old_or_missing_is_said(string status, bool old, bool missing)
    {
        _linc.Summary["status"] = status;
        _linc.Summary["warnings"] = new object[] { new { code = "reconnect-required", message = "1 connection needs to be reconnected." } };
        var said = await SaidAsync();
        Assert.Equal((old, missing, true), (said.Old is not null, said.Missing, said.Reconnect));
        // What's missing would look like a loss.
        Assert.Equal(missing, said.Change is null);
    }

    [Theory]
    [InlineData("current", LincState.Empty)]
    [InlineData("partial", LincState.Ready)]
    [InlineData("unavailable", LincState.Ready)]
    public async Task No_balances_are_only_empty_when_the_data_is_available(string status, string state)
    {
        _linc.Summary["status"] = status;
        _linc.Summary["netWorth"] = null;
        _linc.Summary["accounts"] = Array.Empty<object>();
        using var linc = Alone();
        var answer = await linc.SummaryAsync("u", First, default);
        Assert.Equal(state, answer.State);
        if (state == LincState.Ready)
        {
            Assert.True(answer.Said!.Missing);
            Assert.Null(answer.Said.NetWorth);
            Assert.Empty(answer.Said.Accounts);
        }
    }

    [Fact]
    public async Task The_largest_accounts_are_kept_and_the_full_count_is_reported()
    {
        _linc.Summary["accounts"] = Enumerable.Range(0, 201).Select(balance => new { id = balance.ToString(), balance }).ToArray();
        var said = await SaidAsync();
        Assert.Equal(201, said.AccountCount);
        Assert.Equal(200, said.Accounts.Count);
        Assert.Equal(200, said.Accounts[0].Balance);
        Assert.Equal(1, said.Accounts[^1].Balance);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.NotFound, """{"error":"No history yet.","code":"NO_DATA"}""")]
    public async Task A_history_that_cannot_be_read_leaves_the_rest(HttpStatusCode status, string body)
    {
        _linc.Instead = path => path.StartsWith("/api/v1/history") ? (status, body) : null;
        var said = await SaidAsync();
        Assert.Equal((1500.5, null), (said.NetWorth, said.Change));
        Assert.Empty(said.Points);
    }

    [Fact]
    public async Task Transactions_have_a_name_and_which_way_the_money_went()
    {
        using var linc = Alone();
        var said = (await linc.TransactionsAsync("u", First, default)).Said!;
        Assert.Equal(
            [new LincTransaction("1", "2026-12-21", "Green Hill Market", -84.12, "USD", "Groceries"), new LincTransaction("2", "2026-12-19", "Transfer", null, "USD", null)],
            said.Transactions);
    }

    [Theory]
    [InlineData("http://linc.example")]
    [InlineData("ftp://linc.example")]
    [InlineData("linc")]
    public void Keys_are_never_sent_where_they_could_be_read_on_the_way(string address) =>
        Assert.Throws<InvalidOperationException>(() => AskLincOptions.At(address));

    [Fact]
    public void It_can_be_somewhere_else()
    {
        Assert.Equal("https://finsight-backend-hrel.onrender.com/", AskLincOptions.At(" ").Address.ToString());
        Assert.Equal("https://linc.example/", AskLincOptions.At("https://linc.example").Address.ToString());
        Assert.Equal("http://127.0.0.1:5999/", AskLincOptions.At("http://127.0.0.1:5999").Address.ToString());
    }
}
