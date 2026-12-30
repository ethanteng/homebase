using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core.Accounts;
using Homebase.Core.Calls;
using Microsoft.Extensions.Logging.Abstractions;

namespace Homebase.Tests;

/// <summary>
/// Somebody at a room, said on its owner's phones (docs/calls.md, The iPhone app): through the relay with <c>kind: "call"</c>
/// and nothing about who or which, only while nobody from the household is on, and never of anywhere but a room.
/// </summary>
public sealed class CallPushTests : IDisposable
{
    private static readonly string OwnerPhone = new('a', 64), LeoPhone = new('b', 64);
    private readonly string _root = Directory.CreateTempSubdirectory("homebase-call-push-").FullName;
    private readonly Relay _relay = new();

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private sealed class Relay : HttpMessageHandler
    {
        private readonly Lock _lock = new();
        private readonly List<string> _told = [];
        public string[] Take() { lock (_lock) { string[] told = [.. _told]; _told.Clear(); return told; } }
        public int Count { get { lock (_lock) return _told.Count; } }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            lock (_lock) _told.Add(body);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    private sealed class Server : ICallServer
    {
        public string Sources => "wss://video.test";
        public Task<CallPass> PassAsync(string call, string person, CancellationToken cancellationToken) => Task.FromResult(new CallPass("wss://video.test", "pass"));
        public Task RemoveAsync(string call, string person, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task EndAsync(string call, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class PushWithOverlappingArrival(CallDevices devices, HttpClient http)
        : PhonePush(devices, http, new Uri("https://push.test/api/mail-push"), "call", "somebody at a room",
            TimeSpan.Zero, TimeProvider.System, NullLogger.Instance)
    {
        public TaskCompletionSource Rechecked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _checks;

        protected override bool Worth(string userId)
        {
            if (Interlocked.Increment(ref _checks) == 1) Arrived(userId);
            else Rechecked.TrySetResult();
            return false;
        }
    }

    [Fact]
    public async Task A_new_arrival_during_an_obsolete_notifications_check_is_checked_again()
    {
        using var http = new HttpClient(_relay, disposeHandler: false);
        using var push = new PushWithOverlappingArrival(new CallDevices(new ControlDatabase(_root)), http);
        push.Arrived("owner");
        await push.Rechecked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(_relay.Take());
    }

    private async Task<(TestHost App, HttpClient Owner, string Room)> HostAsync(TimeSpan gap)
    {
        var app = new TestHost(Path.Combine(_root, "config"), mailPush: _relay, callServer: new Server(),
            calls: new CallOptions { Wait = TimeSpan.Zero, Every = TimeSpan.FromDays(1), PushGap = gap });
        var owner = await app.SignUpAsync(calendar: true);
        await TestHost.SetHostRootAsync(owner, Directory.CreateDirectory(Path.Combine(_root, "files")).FullName);
        // Not to be registered for calls while there are none.
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PutAsJsonAsync("/api/calls/device", new { token = OwnerPhone })).StatusCode);
        await OkAsync(owner.PutAsJsonAsync("/api/host/calls", new { on = true }));
        await OkAsync(owner.PutAsJsonAsync("/api/calls/device", new { token = OwnerPhone, sandbox = true }));
        var room = (await OkAsync(owner.GetAsync("/api/calls"))).GetProperty("rooms")[0].GetProperty("path").GetString()!;
        return (app, owner, room);
    }

    private static async Task<JsonElement> OkAsync(Task<HttpResponseMessage> asked)
    {
        using var answer = await asked;
        var body = await answer.Content.ReadAsStringAsync();
        Assert.True(answer.IsSuccessStatusCode, $"{(int)answer.StatusCode}: {body}");
        return JsonSerializer.Deserialize<JsonElement>(body);
    }

    private static Task<JsonElement> JoinAsync(HttpClient client, string path, string? name = null) =>
        OkAsync(client.PostAsJsonAsync($"/api/call/at/{path["/call/".Length..]}/join", new { name }));
    private static Task<JsonElement> SayAsync(HttpClient client, string what, JsonElement joined) =>
        OkAsync(client.PostAsJsonAsync($"/api/call/{what}", new { ticket = joined.GetProperty("ticket").GetString() }));

    /// <summary>What the relay was sent, once it's had time to be.</summary>
    private async Task<string[]> ToldAsync(int expected, int moment = 200)
    {
        for (var tries = 0; tries < 100 && _relay.Count < expected; tries++) await Task.Delay(20);
        // And a moment more, for anything that shouldn't have been sent.
        await Task.Delay(moment);
        return _relay.Take();
    }

    [Fact]
    public async Task A_guest_at_a_room_with_nobody_on_it_is_said_on_its_owners_phones_and_nothing_about_them()
    {
        var (app, owner, room) = await HostAsync(TimeSpan.Zero);
        await using var _ = app;
        var leo = await app.AddUserAsync(owner, "leo");
        await OkAsync(leo.PutAsJsonAsync("/api/calls/device", new { token = LeoPhone }));

        var ana = await JoinAsync(app.Anonymous(), room, "Ana");
        Assert.Equal("early", ana.GetProperty("state").GetString());
        var told = JsonSerializer.Deserialize<JsonElement>(Assert.Single(await ToldAsync(1)));
        Assert.Equal(["kind", "sandbox", "token"], told.EnumerateObject().Select(each => each.Name).Order());
        Assert.Equal(("call", OwnerPhone, true), (told.GetProperty("kind").GetString(), told.GetProperty("token").GetString(), told.GetProperty("sandbox").GetBoolean()));
        // Still waiting isn't coming again.
        await OkAsync(app.Anonymous().PostAsJsonAsync($"/api/call/at/{room["/call/".Length..]}/wait", new { ticket = ana.GetProperty("ticket").GetString() }));
        Assert.Empty(await ToldAsync(0));

        // With somebody from the household on, whoever it is, they're asked on the call itself.
        var on = await JoinAsync(leo, room);
        await JoinAsync(app.Anonymous(), room, "Ben");
        Assert.Empty(await ToldAsync(0));
        await SayAsync(leo, "leave", on);

        // Only a room is somewhere to come to at any time: a call that was started there and then isn't.
        var now = (await OkAsync(owner.PostAsJsonAsync("/api/calls", new { }))).GetProperty("path").GetString()!;
        await JoinAsync(app.Anonymous(), now, "Cy");
        Assert.Empty(await ToldAsync(0));

        // Turned off on the phone, it's told of nothing.
        await OkAsync(owner.DeleteAsync("/api/calls/device"));
        await JoinAsync(app.Anonymous(), room, "Di");
        Assert.Empty(await ToldAsync(0));
    }

    [Fact]
    public async Task Somebody_who_has_given_up_by_the_time_it_would_be_said_isnt_said()
    {
        var (app, _, room) = await HostAsync(TimeSpan.FromSeconds(1.5));
        await using var __ = app;
        var first = await JoinAsync(app.Anonymous(), room, "Ana");
        Assert.Single(await ToldAsync(1, moment: 0));
        await SayAsync(app.Anonymous(), "give-up", first);

        // Within the gap, so it waits, and there's nobody there once it's over.
        await SayAsync(app.Anonymous(), "give-up", await JoinAsync(app.Anonymous(), room, "Ana"));
        await Task.Delay(1700);
        Assert.Empty(await ToldAsync(0));

        // The next is said as ever, and two at once are one.
        await JoinAsync(app.Anonymous(), room, "Ben");
        await JoinAsync(app.Anonymous(), room, "Cy");
        Assert.Single(await ToldAsync(1));
    }
}
