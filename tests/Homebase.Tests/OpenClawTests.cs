using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Home;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// Somebody's own OpenClaw on their Home (docs/openclaw.md): connected once with a code, for a key that opens only its
/// own conversation; and never handed the same message twice, because it can run things.
/// </summary>
public sealed class OpenClawTests : IDisposable
{
    private static readonly string Key = new('k', 43), OtherKey = new('o', 43);
    private static readonly string Run = Id('a'), Again = Id('b');

    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-claw-").FullName;
    private readonly Clock _clock = new() { Now = new(2026, 12, 25, 17, 0, 0, TimeSpan.Zero) };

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

    private static string Id(char of) => new(of, 32);

    private (OpenClaw Claw, UserAccount Sam, UserStore Users, ControlDatabase Database) Make()
    {
        var database = new ControlDatabase(_temporary);
        var users = new UserStore(database);
        var sam = users.CreateFirstAdmin("sam", "Sam", TestHost.Password);
        return (new OpenClaw(database, new OpenClawOptions { Clock = _clock }), sam, users, database);
    }

    private static OpenClawCaller Connected(OpenClaw claw, string userId, string? key = null, string run = "")
    {
        claw.Connect(claw.NewCode(userId).Code, key ?? Key, "workshop.lan", "2026.4.10", "1.1.1.1");
        var caller = claw.Resolve(key ?? Key)!;
        claw.Next(caller, run.Length > 0 ? run : Run, "");
        return caller;
    }

    private static string Refused(Action what) => Assert.Throws<LibraryException>(what).Code;
    private static OpenClawMessage Only(OpenClaw claw, string userId, string id) => claw.Changes(userId, null).Messages.Single(message => message.Id == id);

    [Fact]
    public void A_code_connects_one_openclaw_once()
    {
        var (claw, sam, _, database) = Make();
        var (code, expires) = claw.NewCode(sam.Id);
        Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}$", code);
        Assert.Equal(_clock.Now.AddMinutes(10), expires);
        // Typed by hand, it's the same code.
        claw.Connect(code.ToLowerInvariant().Replace("-", " "), Key, "workshop.lan", "1", "1.1.1.1");
        Assert.Equal("workshop", claw.Link(sam.Id)!.Name);
        // Its answer was lost, and it asks again with the same key; nobody else can with the same code.
        claw.Connect(code, Key, "workshop", "1", "1.1.1.1");
        Assert.Equal("not_found", Refused(() => claw.Connect(code, OtherKey, "else", "1", "1.1.1.1")));
        Assert.Null(claw.Resolve(OtherKey));
        Assert.Equal("Sam", claw.Resolve(Key)!.PersonName);
        // Neither the key nor the code is kept.
        database.Open().Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(_temporary, "homebase.db*"))
        {
            var kept = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file));
            Assert.DoesNotContain(Key, kept);
            Assert.DoesNotContain(code, kept);
            Assert.DoesNotContain(code.Replace("-", ""), kept);
        }
    }

    [Fact]
    public void A_code_runs_out_is_replaced_and_cant_be_guessed_at()
    {
        var (claw, sam, _, _) = Make();
        var first = claw.NewCode(sam.Id).Code;
        var second = claw.NewCode(sam.Id).Code;
        Assert.Equal("not_found", Refused(() => claw.Connect(first, Key, "x", "1", "1.1.1.1")));
        _clock.Now += TimeSpan.FromMinutes(10);
        Assert.Equal("not_found", Refused(() => claw.Connect(second, Key, "x", "1", "1.1.1.1")));
        for (var tries = 0; tries < 8; tries++) Refused(() => claw.Connect("AAAA-AAAA", Key, "x", "1", "1.1.1.1"));
        var good = claw.NewCode(sam.Id).Code;
        _clock.Now += TimeSpan.FromSeconds(1);
        for (var tries = 0; tries < 10; tries++) Assert.Throws<LibraryException>(() => claw.Connect("AAAA-AAAA", Key, "x", "1", "1.1.1.1"));
        Assert.Equal("too_many_attempts", Refused(() => claw.Connect(good, Key, "x", "1", "1.1.1.1")));
        // Somewhere else isn't held up by it, and neither is this after a minute.
        claw.Connect(good, Key, "x", "1", "2.2.2.2");
        Assert.Equal("invalid", Refused(() => claw.Connect(good, "short", "x", "1", "2.2.2.2")));
    }

    [Fact]
    public void A_message_is_handed_over_once_and_its_answer_is_shown_as_its_written()
    {
        var (claw, sam, _, _) = Make();
        var it = Connected(claw, sam.Id);
        var message = Id('1');
        claw.Send(sam.Id, message, " Is the disk full? ");
        claw.Send(sam.Id, message, "Is the disk full?");
        Assert.Equal([message], claw.Next(it, Run, "")!.Messages);
        Assert.Equal("Is the disk full?", claw.Take(it, Run, message));
        // The answer to that was lost: it's the same start of it asking, so it's still its own to answer.
        Assert.Equal("Is the disk full?", claw.Take(it, Run, message));
        Assert.Empty(claw.Next(it, Run, "")!.Messages);
        var cursor = claw.Changes(sam.Id, null).Cursor;
        claw.Say(it, Run, Id('2'), message, "", "exec", done: false);
        Assert.Equal("exec", Assert.Single(claw.Changes(sam.Id, cursor).Messages).Doing);
        claw.Say(it, Run, Id('2'), message, "It’s 71%", null, done: false);
        var so = Assert.Single(claw.Changes(sam.Id, cursor).Messages);
        Assert.Equal(("writing", "It’s 71%", null), (so.State, so.Text, so.Doing));
        claw.Say(it, Run, Id('2'), message, "It’s 71% full.", null, done: true);
        // One that was late changes nothing.
        claw.Say(it, Run, Id('2'), message, "It’s", null, done: false);
        claw.Finish(it, Run, message, "done");
        claw.Finish(it, Run, message, "failed");
        Assert.Equal([(message, "done"), (Id('2'), "done")], claw.Changes(sam.Id, null).Messages.Select(each => (each.Id, each.State)));
        Assert.Equal("It’s 71% full.", Only(claw, sam.Id, Id('2')).Text);
        Assert.Equal("conflict", Refused(() => claw.Take(it, Run, message)));
    }

    [Fact]
    public void What_it_was_doing_when_it_started_again_isnt_done_twice()
    {
        var (claw, sam, _, _) = Make();
        var it = Connected(claw, sam.Id);
        claw.Send(sam.Id, Id('1'), "Clear the cache");
        claw.Send(sam.Id, Id('2'), "And then?");
        claw.Take(it, Run, Id('1'));
        claw.Say(it, Run, Id('3'), Id('1'), "Clearing", null, done: false);
        claw.Ask(it, Run, "ask-1", "rm -rf cache", "/home", 1800);
        var next = claw.Next(it, Again, "")!;
        Assert.Equal([Id('2')], next.Messages);
        Assert.Equal(["interrupted", "waiting", "cut", "expired"], claw.Changes(sam.Id, null).Messages.Select(each => each.State));
        Assert.Equal("Clearing", Only(claw, sam.Id, Id('3')).Text);
        // A decision that wasn't confirmed before restart may already have been applied.
        claw.Ask(it, Again, "ask-2", "ls", null, 1800);
        claw.Ask(it, Again, "ask-3", "rm x", null, 1800);
        claw.Decide(sam.Id, "ask-2", allow: true);
        claw.Decide(sam.Id, "ask-3", allow: false);
        claw.Next(it, Run, "");
        claw.Next(it, Again, "");
        Assert.Equal(("unconfirmed", "unconfirmed"), (Only(claw, sam.Id, "ask-2").State, Only(claw, sam.Id, "ask-3").State));
        // The start before it is told to leave them alone.
        Assert.Equal("conflict", Refused(() => claw.Take(it, Run, Id('2'))));
        Assert.Equal("conflict", Refused(() => claw.Say(it, Run, Id('4'), Id('1'), "Done", null, true)));
        Assert.Equal("And then?", claw.Take(it, Again, Id('2')));
    }

    [Fact]
    public void Nothing_is_missed_when_the_host_starts_again()
    {
        var (claw, sam, _, database) = Make();
        var it = Connected(claw, sam.Id);
        for (var i = 0; i < 5; i++) { claw.Send(sam.Id, Id((char)('1' + i)), "hello"); claw.Stop(sam.Id, Id((char)('1' + i))); }
        var seen = claw.Next(it, Run, "")!.Seen;
        Assert.Null(claw.Next(it, Run, seen));
        var cursor = claw.Changes(sam.Id, null).Cursor;
        var after = new OpenClaw(database, new OpenClawOptions { Clock = _clock });
        after.Send(sam.Id, Id('9'), "are you there?");
        Assert.Equal([Id('9')], after.Next(it, Run, seen)!.Messages);
        var changes = after.Changes(sam.Id, cursor);
        Assert.True(changes.Reset);
        Assert.Equal(6, changes.Messages.Count);
    }

    [Fact]
    public void Stopping_takes_back_one_thats_waiting_and_stops_one_thats_being_answered()
    {
        var (claw, sam, _, _) = Make();
        var it = Connected(claw, sam.Id);
        claw.Send(sam.Id, Id('1'), "one");
        claw.Send(sam.Id, Id('2'), "two");
        claw.Take(it, Run, Id('1'));
        claw.Stop(sam.Id, Id('1'));
        claw.Stop(sam.Id, Id('2'));
        var next = claw.Next(it, Run, "")!;
        Assert.Empty(next.Messages);
        Assert.Equal([Id('1')], next.Stops);
        claw.Finish(it, Run, Id('1'), "stopped");
        Assert.All(claw.Changes(sam.Id, null).Messages, message => Assert.Equal("stopped", message.State));
        Assert.Empty(claw.Next(it, Run, "")!.Stops);
    }

    [Fact]
    public void A_command_is_run_only_when_they_say_and_they_say_once()
    {
        var (claw, sam, _, _) = Make();
        var it = Connected(claw, sam.Id);
        claw.Ask(it, Run, "ask-1", "mv a b", "/home", 1800);
        claw.Ask(it, Run, "ask-1", "something else", "/", 1800);
        var ask = Only(claw, sam.Id, "ask-1");
        Assert.Equal(("ask", "mv a b", "/home", "waiting"), (ask.Kind, ask.Text, ask.Folder, ask.State));
        Assert.Empty(claw.Next(it, Run, "")!.Decisions);
        claw.Decide(sam.Id, "ask-1", allow: false);
        Assert.Equal("conflict", Refused(() => claw.Decide(sam.Id, "ask-1", allow: true)));
        Assert.Equal([new OpenClawDecision("ask-1", false)], claw.Next(it, Run, "")!.Decisions);
        claw.Settle(it, "ask-1", "denied");
        Assert.Empty(claw.Next(it, Run, "")!.Decisions);
        // One that's run out can't be allowed any more.
        claw.Ask(it, Run, "ask-2", "mv c d", null, 60);
        _clock.Now += TimeSpan.FromSeconds(60);
        Assert.Equal("conflict", Refused(() => claw.Decide(sam.Id, "ask-2", allow: true)));
        Assert.Equal("expired", Only(claw, sam.Id, "ask-2").State);
        // Nobody could agree to what isn't all there.
        Assert.Equal("invalid", Refused(() => claw.Ask(it, Run, "ask-3", new string('x', OpenClaw.LongestMessage + 1), null, 60)));
    }

    [Theory]
    [InlineData("unconfirmed")]
    [InlineData("expired")]
    public void A_missing_approval_acknowledgement_can_be_corrected_by_the_gateway(string report)
    {
        var (claw, sam, _, _) = Make();
        var it = Connected(claw, sam.Id);
        claw.Ask(it, Run, "ask-1", "ls", null, 600);
        claw.Decide(sam.Id, "ask-1", allow: true);
        claw.Settle(it, "ask-1", report);
        Assert.Equal("unconfirmed", Only(claw, sam.Id, "ask-1").State);
        Assert.Empty(claw.Next(it, Run, "")!.Decisions);

        claw.Settle(it, "ask-1", "allowed");
        claw.Settle(it, "ask-1", "unconfirmed");
        claw.Settle(it, "ask-1", "expired");
        Assert.Equal("allowed", Only(claw, sam.Id, "ask-1").State);
    }

    [Fact]
    public void A_message_waits_for_it_to_be_back_but_not_for_ever()
    {
        var (claw, sam, _, _) = Make();
        Assert.Equal("conflict", Refused(() => claw.Send(sam.Id, Id('1'), "hello")));
        var it = Connected(claw, sam.Id);
        Assert.True(claw.Link(sam.Id)!.Here);
        var cursor = claw.Changes(sam.Id, null).Cursor;
        _clock.Now += TimeSpan.FromSeconds(30);
        Assert.False(claw.Link(sam.Id)!.Here);
        Assert.NotEqual(cursor, claw.Changes(sam.Id, cursor).Cursor);
        using (claw.Waits(it))
        {
            _clock.Now += TimeSpan.FromSeconds(30);
            Assert.True(claw.Link(sam.Id)!.Here);
        }
        claw.Send(sam.Id, Id('1'), "first");
        _clock.Now += TimeSpan.FromMinutes(30);
        claw.Send(sam.Id, Id('2'), "second");
        _clock.Now += TimeSpan.FromMinutes(30);
        Assert.Equal([Id('2')], claw.Next(it, Run, "")!.Messages);
        Assert.Equal("unsent", Only(claw, sam.Id, Id('1')).State);
        Assert.Equal("conflict", Refused(() => claw.Take(it, Run, Id('1'))));
    }

    [Fact]
    public void Disconnected_or_replaced_its_key_opens_nothing_and_what_was_said_stays()
    {
        var (claw, sam, users, _) = Make();
        var it = Connected(claw, sam.Id);
        claw.Send(sam.Id, Id('1'), "hello");
        claw.Take(it, Run, Id('1'));
        claw.Say(it, Again, Id('2'), null, "The backup finished.", null, true);
        Connected(claw, sam.Id, OtherKey);
        Assert.Null(claw.Resolve(Key));
        Assert.Equal(["interrupted", "done"], claw.Changes(sam.Id, null).Messages.Select(each => each.State));
        claw.Disconnect(sam.Id);
        Assert.Null(claw.Resolve(OtherKey));
        var changes = claw.Changes(sam.Id, null);
        Assert.Null(changes.Link);
        Assert.Equal(2, changes.Messages.Count);
        // Somebody who's turned off has no OpenClaw here either, until they're turned on again.
        var ana = users.Create("ana", "Ana", TestHost.Password, isAdmin: false);
        Connected(claw, ana.Id);
        users.SetDisabled(ana.Id, true);
        Assert.Null(claw.Resolve(Key));
        users.SetDisabled(ana.Id, false);
        Assert.NotNull(claw.Resolve(Key));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_page_thats_open_is_told_what_was_cut_short_when_its_replaced_or_disconnected(bool replaced)
    {
        var (claw, sam, _, _) = Make();
        var it = Connected(claw, sam.Id);
        claw.Send(sam.Id, Id('1'), "hello");
        claw.Take(it, Run, Id('1'));
        claw.Say(it, Run, Id('2'), Id('1'), "Looking", null, false);
        claw.Send(sam.Id, Id('3'), "and this");
        var cursor = claw.Changes(sam.Id, null).Cursor;
        if (replaced) Connected(claw, sam.Id, OtherKey); else claw.Disconnect(sam.Id);
        var changes = claw.Changes(sam.Id, cursor);
        Assert.False(changes.Reset);
        Assert.Equal(["interrupted", "cut", "unsent"], changes.Messages.Select(each => each.State));
    }

    [Theory]
    [InlineData("disconnect")]
    [InlineData("replace")]
    [InlineData("disable")]
    public void A_caller_resolved_before_revocation_cannot_publish_or_poll(string revoke)
    {
        var (claw, owner, users, _) = Make();
        var sam = revoke == "disable" ? users.Create("ana", "Ana", TestHost.Password, isAdmin: false) : owner;
        var stale = Connected(claw, sam.Id);
        if (revoke == "disconnect") claw.Disconnect(sam.Id);
        else if (revoke == "replace") Connected(claw, sam.Id, OtherKey);
        else users.SetDisabled(sam.Id, true);

        Assert.Equal("not_connected", Refused(() => claw.Say(stale, Run, Id('1'), null, "A late update", null, true)));
        Assert.Equal("not_connected", Refused(() => claw.Next(stale, Again, "")));
        Assert.Empty(claw.Changes(sam.Id, null).Messages);

        if (revoke == "replace")
        {
            var current = claw.Resolve(OtherKey)!;
            claw.Send(sam.Id, Id('2'), "hello");
            Assert.Equal("hello", claw.Take(current, Run, Id('2')));
        }
    }

    [Fact]
    public void One_persons_is_nobody_elses()
    {
        var (claw, sam, users, _) = Make();
        var ana = users.Create("ana", "Ana", TestHost.Password, isAdmin: false);
        var his = Connected(claw, sam.Id);
        var hers = Connected(claw, ana.Id, OtherKey);
        claw.Send(sam.Id, Id('1'), "mine");
        claw.Ask(his, Run, "ask-1", "ls", null, 600);
        Assert.Empty(claw.Changes(ana.Id, null).Messages);
        Assert.Empty(claw.Next(hers, Run, "")!.Messages);
        Assert.Equal("conflict", Refused(() => claw.Take(hers, Run, Id('1'))));
        Assert.Equal("conflict", Refused(() => claw.Decide(ana.Id, "ask-1", true)));
        claw.Stop(ana.Id, Id('1'));
        claw.Settle(hers, "ask-1", "allowed");
        Assert.All(claw.Changes(sam.Id, null).Messages, message => Assert.Equal("waiting", message.State));
    }

    [Fact]
    public void A_reset_keeps_actionable_messages_older_than_the_latest_history_page()
    {
        var (claw, sam, _, _) = Make();
        var it = Connected(claw, sam.Id);
        var working = Id('1');
        var waiting = Id('2');
        var canceled = Id('3');
        claw.Send(sam.Id, working, "Working");
        claw.Take(it, Run, working);
        claw.Send(sam.Id, waiting, "Waiting");
        claw.Ask(it, Run, "ask-1", "ls", null, 600);
        claw.Send(sam.Id, canceled, "Canceled");
        claw.Stop(sam.Id, canceled);
        for (var i = 10; i < 10 + OpenClaw.PageSize; i++)
            claw.Say(it, Run, i.ToString("x32"), null, "A reminder", null, true);

        var reset = claw.Changes(sam.Id, "old.cursor");
        Assert.True(reset.Reset);
        Assert.Equal(OpenClaw.PageSize, reset.Messages.Count);
        Assert.Equal([working, waiting, "ask-1"], reset.Pending!.Select(message => message.Id));
        Assert.Equal([working, waiting, "ask-1", canceled], claw.Before(sam.Id, reset.Messages[0].Number).Select(message => message.Id));
        Assert.Null(claw.Changes(sam.Id, reset.Cursor).Pending);
    }

    [Fact]
    public void Only_so_much_is_kept_and_the_rest_is_read_a_page_at_a_time()
    {
        var (claw, sam, _, database) = Make();
        var it = Connected(claw, sam.Id);
        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 2005)
                INSERT INTO openclaw_messages(user_id, id, kind, text, at, state) SELECT $user, 'm' || i, 'reply', 'x', '2026-12-25T00:00:00.0000000+00:00', 'done' FROM n
                """;
            command.Parameters.AddWithValue("$user", sam.Id);
            command.ExecuteNonQuery();
        }
        claw.Say(it, Run, Id('2'), null, "The newest", null, true);
        var page = claw.Changes(sam.Id, null).Messages;
        Assert.Equal(OpenClaw.PageSize, page.Count);
        Assert.Equal("The newest", page[^1].Text);
        var before = claw.Before(sam.Id, page[0].Number);
        Assert.Equal(page[0].Number - 1, before[^1].Number);
        var seen = 0;
        for (var number = long.MaxValue; claw.Before(sam.Id, number) is { Count: > 0 } more; number = more[0].Number) seen += more.Count;
        Assert.Equal(OpenClaw.MostKept, seen);
    }

    [Fact]
    public void The_package_is_what_openclaw_installs()
    {
        using var tar = new TarReader(new GZipStream(new MemoryStream(OpenClawPlugin.Package), CompressionMode.Decompress));
        var files = new Dictionary<string, string>();
        while (tar.GetNextEntry() is { } entry) files[entry.Name] = new StreamReader(entry.DataStream!).ReadToEnd();
        Assert.Equal(["package/channel.js", "package/index.js", "package/link.js", "package/openclaw.plugin.json", "package/package.json", "package/setup-entry.js"], files.Keys.Order());
        Assert.Equal("uncloud", JsonDocument.Parse(files["package/openclaw.plugin.json"]).RootElement.GetProperty("id").GetString());
    }

    [Fact]
    public async Task Over_the_network_its_key_opens_its_own_door_and_no_other()
    {
        await using var host = new TestHost(_temporary);
        var sam = await host.SignUpAsync("sam");
        var claw = host.CreateClient();
        async Task<JsonElement> Said(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
        {
            Assert.Equal(status, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await sam.PostAsync("/api/home/openclaw/code", null)).StatusCode);
        Assert.True((await Said(await claw.GetAsync("/openclaw/uncloud.tgz"), HttpStatusCode.Forbidden)).GetProperty("uncloud").GetBoolean());
        Assert.True((await Said(await claw.PostAsJsonAsync("/openclaw/connect", new { code = "NOPE-NOPE", key = Key }), HttpStatusCode.Forbidden)).GetProperty("uncloud").GetBoolean());
        using var secureClaw = host.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        Assert.Equal("application/gzip", (await secureClaw.GetAsync("/openclaw/uncloud.tgz")).Content.Headers.ContentType!.MediaType);
        foreach (var path in new[] { "/openclaw/next", "/openclaw/anything" })
            Assert.True((await Said(await secureClaw.GetAsync(path), HttpStatusCode.Unauthorized)).GetProperty("uncloud").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Anonymous().GetAsync("/api/home/openclaw")).StatusCode);
        var code = await Said(await sam.PostAsync("https://localhost/api/home/openclaw/code", null));
        Assert.Equal("https://localhost", code.GetProperty("address").GetString());
        Assert.True((await Said(await secureClaw.PostAsJsonAsync("/openclaw/connect", new { code = "NOPE-NOPE", key = Key }), HttpStatusCode.NotFound)).GetProperty("uncloud").GetBoolean());
        await Said(await secureClaw.PostAsJsonAsync("/openclaw/connect", new { code = code.GetProperty("code").GetString(), key = Key, name = "workshop" }));

        secureClaw.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        claw.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        await Said(await claw.GetAsync($"/openclaw/next?run={Run}"), HttpStatusCode.Forbidden);
        var first = await Said(await secureClaw.GetAsync($"/openclaw/next?run={Run}&seen=&wait=0"));
        // Its key is nobody's session, and nobody's session is its key.
        Assert.Equal(HttpStatusCode.Unauthorized, (await secureClaw.GetAsync("/api/home/openclaw")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await secureClaw.GetAsync("/api/library")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await sam.GetAsync($"https://localhost/openclaw/next?run={Run}")).StatusCode);

        // It hears of a message as it's sent, and their browser of the answer.
        var waiting = secureClaw.GetAsync($"/openclaw/next?run={Run}&seen={first.GetProperty("seen").GetString()}&wait=25");
        await Said(await sam.PostAsJsonAsync("/api/home/openclaw", new { id = Id('1'), text = "Is the disk full?" }));
        Assert.Equal(Id('1'), (await Said(await waiting.WaitAsync(TimeSpan.FromSeconds(4)))).GetProperty("messages")[0].GetString());
        var message = (await Said(await secureClaw.PostAsJsonAsync("/openclaw/take", new { run = Run, id = Id('1') }))).GetProperty("message");
        Assert.Equal("sam", message.GetProperty("from").GetString());
        await Said(await secureClaw.PostAsJsonAsync("/openclaw/take", new { run = Again, id = Id('1') }), HttpStatusCode.Conflict);
        var cursor = (await Said(await sam.GetAsync("/api/home/openclaw"))).GetProperty("cursor").GetString();
        var hearing = sam.GetAsync($"/api/home/openclaw?since={cursor}&wait=25");
        await Said(await secureClaw.PostAsJsonAsync("/openclaw/say", new { run = Run, id = Id('2'), to = Id('1'), text = "No.", done = true }));
        Assert.Equal("No.", (await Said(await hearing.WaitAsync(TimeSpan.FromSeconds(4)))).GetProperty("messages")[0].GetProperty("text").GetString());

        // What can't be read is refused for good, so it isn't sent for ever.
        var half = new StringContent("{\"text\":\"\\ud83d\"}", System.Text.Encoding.UTF8, "application/json");
        Assert.True((await Said(await secureClaw.PostAsync("/openclaw/say", half), HttpStatusCode.BadRequest)).GetProperty("uncloud").GetBoolean());

        // Disconnected, it's told while it waits.
        var seen = (await Said(await secureClaw.GetAsync($"/openclaw/next?run={Run}&seen=&wait=0"))).GetProperty("seen").GetString();
        waiting = secureClaw.GetAsync($"/openclaw/next?run={Run}&seen={seen}&wait=25");
        await Said(await sam.DeleteAsync("/api/home/openclaw"));
        await Said(await waiting.WaitAsync(TimeSpan.FromSeconds(4)), HttpStatusCode.Unauthorized);
        Assert.Equal(JsonValueKind.Null, (await Said(await sam.GetAsync("/api/home/openclaw"))).GetProperty("link").ValueKind);
    }
}
