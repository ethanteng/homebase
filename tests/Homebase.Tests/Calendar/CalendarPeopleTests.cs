using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core.Accounts;
using Homebase.Core.Calendar;
using Microsoft.Extensions.DependencyInjection;
using static Homebase.Tests.Calendar.CalendarHousehold;

namespace Homebase.Tests.Calendar;

/// <summary>What becomes of somebody's calendars and booking links when they're turned off or deleted (docs/calendar.md, Everybody's own).</summary>
public sealed class CalendarPeopleTests : IAsyncDisposable
{
    private const string Ten = "2027-03-01T18:00:00Z", Eleven = "2027-03-01T19:00:00Z";
    private readonly CalendarHousehold _home = new();
    private readonly TestGoogleCalendar _me;

    public CalendarPeopleTests()
    {
        _home.Clock.Advance(new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero) - DateTimeOffset.UtcNow);
        _me = _home.Google.Add(_home.Google.Address, "Me", primary: true);
    }

    public ValueTask DisposeAsync() => _home.DisposeAsync();

    /// <summary>A member with a Google calendar, and a meeting type people can book at /book/mel/coffee.</summary>
    private async Task<(HttpClient Owner, HttpClient Member, string Id, string Account)> MemberAsync(TestHost host)
    {
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var account = await _home.ConnectGoogleAsync(host, member);
        await Ok(await member.PutAsJsonAsync("/api/calendar/name", new { name = "mel" }));
        await Ok(await member.PostAsJsonAsync("/api/calendar/meeting-types", new
        {
            name = "Coffee", minutes = 60, zone = "America/Los_Angeles", notice = 0, hours = new[] { new { day = "monday", from = "09:00", to = "12:00" } },
        }));
        return (owner, member, Path.GetFileName(await TestHost.UserRootAsync(member)), account);
    }

    private static Task<HttpResponseMessage> BookAsync(HttpClient booker, string start) =>
        booker.PostAsJsonAsync("/api/book/mel/coffee", new { start, name = "Lee Park", email = "lee@example.com", request = Guid.NewGuid().ToString() });

    private static Task<HttpResponseMessage> SignInAsync(HttpClient owner, string id, bool blocked) => owner.PatchAsJsonAsync($"/api/users/{id}", new { disabled = blocked });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Links_of_somebody_turned_off_answer_as_links_that_never_were_until_theyre_on_again(bool signIn)
    {
        await using var host = _home.Host();
        var (owner, _, id, account) = await MemberAsync(host);
        var booker = host.Anonymous();
        var link = (await Ok(await BookAsync(booker, Ten))).GetProperty("manage").GetString();
        var never = await ProblemAsync(await booker.GetAsync("/api/book/nobody/coffee"), HttpStatusCode.NotFound);
        Task TurnAsync(bool on) => signIn ? Done(SignInAsync(owner, id, blocked: !on)) : TestHost.TurnCalendarAsync(owner, "member", on);

        await TurnAsync(on: false);
        Assert.Equal(never, await ProblemAsync(await booker.GetAsync("/api/book/mel"), HttpStatusCode.NotFound));
        Assert.Equal(never, await ProblemAsync(await BookAsync(booker, Eleven), HttpStatusCode.NotFound));
        foreach (var asked in new[] { booker.GetAsync($"/api/book/manage/{link}"), booker.PostAsJsonAsync($"/api/book/manage/{link}/cancel", new { }) })
            await ProblemAsync(await asked, HttpStatusCode.NotFound);
        // The meeting itself stays as it was.
        Assert.Single(_me.Events);
        Assert.DoesNotContain(_home.Google.Told, told => told.StartsWith("DELETE", StringComparison.Ordinal));

        await TurnAsync(on: true);
        await PassAsync(host, account, 1);
        Assert.Equal(Ten, (await Ok(await booker.GetAsync($"/api/book/manage/{link}"))).GetProperty("start").GetString());
        await Ok(await BookAsync(booker, Eleven));

        static async Task Done(Task<HttpResponseMessage> asked) => await Ok(await asked);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("blocked")]
    [InlineData("deleted")]
    public async Task Nothing_waiting_its_turn_is_written_for_somebody_turned_off_meanwhile(string how)
    {
        await using var host = _home.Host();
        var (owner, _, id, _) = await MemberAsync(host);
        var booker = host.Anonymous();
        var link = (await Ok(await BookAsync(booker, Ten))).GetProperty("manage").GetString();
        using var writing = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        _home.Google.Instead = request =>
        {
            if (request.Method != "POST" || !request.Path.EndsWith("/events", StringComparison.Ordinal)) return null;
            writing.Set();
            go.Wait(TimeSpan.FromSeconds(20));
            return TestGoogle.Error(HttpStatusCode.BadRequest, "invalid", "No");
        };
        // One is being written, and another booker's cancelling waits for it.
        var first = Task.Run(() => BookAsync(booker, Eleven));
        Assert.True(await Task.Run(() => writing.Wait(TimeSpan.FromSeconds(20))));
        var waiting = booker.PostAsJsonAsync($"/api/book/manage/{link}/cancel", new { });
        await Task.Delay(300);
        var turned = how switch
        {
            "off" => owner.PutAsJsonAsync($"/api/users/{id}/calendar", new { on = false }),
            "blocked" => SignInAsync(owner, id, blocked: true),
            _ => owner.DeleteAsync($"/api/users/{id}"),
        };
        // Deleting ends by telling Google, which the stand-in only hears once it has answered what it's being asked.
        var people = (Homebase.Core.Calendar.CalendarPeople)host.Services.GetService(typeof(Homebase.Core.Calendar.CalendarPeople))!;
        var users = (Homebase.Core.Accounts.UserStore)host.Services.GetService(typeof(Homebase.Core.Accounts.UserStore))!;
        await Until(() => users.Find(id) is not { IsActive: true } || !people.IsOn(id), () => "Still on");
        go.Set();
        await Ok(await turned);
        await first;
        await ProblemAsync(await waiting, HttpStatusCode.NotFound);
        Assert.Single(_me.Events);
        Assert.DoesNotContain(_home.Google.Told, told => told.StartsWith("DELETE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Deleting_somebody_turns_their_links_off_for_good()
    {
        await using var host = _home.Host();
        var (owner, _, id, _) = await MemberAsync(host);
        var booker = host.Anonymous();
        var link = (await Ok(await BookAsync(booker, Ten))).GetProperty("manage").GetString();

        await Ok(await owner.DeleteAsync($"/api/users/{id}"));
        foreach (var path in new[] { "mel", "mel/coffee", $"manage/{link}" })
            await ProblemAsync(await booker.GetAsync($"/api/book/{path}"), HttpStatusCode.NotFound);
        // Somebody new with the same username isn't them, and can't have their name either.
        var again = await host.AddUserAsync(owner, "member", calendar: true);
        Assert.Contains("Somebody else", await ProblemAsync(await again.PutAsJsonAsync("/api/calendar/name", new { name = "mel" })));
        await ProblemAsync(await booker.GetAsync($"/api/book/manage/{link}"), HttpStatusCode.NotFound);
        Assert.Single(_me.Events);
    }

    [Fact]
    public async Task Deleting_somebody_takes_back_their_sign_in_to_Google_unless_somebody_else_here_uses_it()
    {
        await using var host = _home.Host();
        var (owner, _, id, _) = await MemberAsync(host);
        var other = await host.AddUserAsync(owner, "other", calendar: true);
        var theirs = await _home.ConnectGoogleAsync(host, other);
        await Ok(await owner.DeleteAsync($"/api/users/{id}"));
        Assert.Empty(_home.Google.Revoked);
        await LookAsync(host, theirs);

        // Blocked, it's kept for when they're back.
        var otherId = Path.GetFileName(await TestHost.UserRootAsync(other));
        await Ok(await SignInAsync(owner, otherId, blocked: true));
        Assert.Empty(_home.Google.Revoked);
        await Ok(await owner.DeleteAsync($"/api/users/{otherId}"));
        Assert.Single(_home.Google.Revoked);
    }

    [Fact]
    public async Task A_calendar_copy_cannot_start_again_between_stopping_it_and_deleting_its_owner()
    {
        await using var host = _home.Host();
        var (_, _, id, account) = await MemberAsync(host);
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        var users = host.Services.GetRequiredService<UserStore>();
        await engine.LeaveAsync(id, () =>
        {
            // The account still exists, as when a connect finishes or the host starts its copies again.
            Assert.NotNull(users.Find(id));
            engine.StartFor(id);
            engine.StartAll();
            users.Delete(id);
        });

        Assert.Null(users.Find(id));
        Assert.Null(engine.Status(account));
    }

    [Fact]
    public async Task Deleting_a_member_waits_for_a_calendar_copy_already_stopping()
    {
        await using var host = _home.Host();
        var (_, _, id, account) = await MemberAsync(host);
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        var users = host.Services.GetRequiredService<UserStore>();
        var copying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishCopy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _home.Internet.InsteadAsync = async (request, _) =>
        {
            if (request.Method == "GET" && request.Path.EndsWith("/events", StringComparison.Ordinal))
            {
                copying.TrySetResult();
                await finishCopy.Task;
            }
            return null;
        };

        engine.Poke(account);
        Task stopping;
        Task deleting;
        bool deletedEarly;
        try
        {
            await copying.Task.WaitAsync(TimeSpan.FromSeconds(10));
            stopping = engine.StopForAsync(id);
            deleting = engine.LeaveAsync(id, () => users.Delete(id));
            deletedEarly = users.Find(id) is null;
        }
        finally { finishCopy.TrySetResult(); }

        await Task.WhenAll(stopping, deleting);
        Assert.False(deletedEarly);
        Assert.Null(users.Find(id));
        Assert.Null(engine.Status(account));
    }

    [Fact]
    public async Task Calendars_turned_on_again_before_theyve_stopped_go_on_being_copied()
    {
        await using var host = _home.Host();
        var (owner, _, id, account) = await MemberAsync(host);
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        var copying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishCopy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _home.Internet.InsteadAsync = async (request, _) =>
        {
            if (request.Method == "GET" && request.Path.EndsWith("/events", StringComparison.Ordinal))
            {
                copying.TrySetResult();
                await finishCopy.Task;
            }
            return null;
        };

        engine.Poke(account);
        Task<HttpResponseMessage> off;
        try
        {
            await copying.Task.WaitAsync(TimeSpan.FromSeconds(10));
            off = owner.PutAsJsonAsync($"/api/users/{id}/calendar", new { on = false });
            var people = host.Services.GetRequiredService<CalendarPeople>();
            await Until(() => !people.IsOn(id), () => "Still on");
            // Off is said before the copy is told to stop, so a moment for that.
            await Task.Delay(300);
            Assert.False(off.IsCompleted);
            await Ok(await owner.PutAsJsonAsync($"/api/users/{id}/calendar", new { on = true }));
        }
        finally { finishCopy.TrySetResult(); }

        await Ok(await off);
        await PassAsync(host, account, 1);
        await LookAsync(host, account);
    }

    [Fact]
    public async Task Calendars_of_somebody_who_wasnt_deleted_after_all_go_on_being_copied()
    {
        await using var host = _home.Host();
        var (_, _, id, account) = await MemberAsync(host);
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.LeaveAsync(id, () => throw new InvalidOperationException("No")));
        await PassAsync(host, account, 1);
        await LookAsync(host, account);
    }

    [Fact]
    public async Task Somebody_is_deleted_though_Google_cant_be_told()
    {
        await using var host = _home.Host();
        var (owner, _, id, _) = await MemberAsync(host);
        _home.Google.Instead = request => request.Path == "/revoke" ? throw new HttpRequestException("No route to host") : null;
        await Ok(await owner.DeleteAsync($"/api/users/{id}"));
        Assert.DoesNotContain((await owner.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray(), user => user.GetProperty("id").GetString() == id);
    }

    private static IReadOnlyList<GoogleLeaving> Leaving(TestHost host) => host.Services.GetRequiredService<CalendarAccountStore>().Leaving();

    /// <summary>Deletes a member while Google can't be reached, so what they signed in with is left to take back.</summary>
    private async Task<HttpClient> DeletedUnheardAsync(TestHost host)
    {
        var (owner, _, id, _) = await MemberAsync(host);
        _home.Google.Instead = request => request.Path == "/revoke" ? throw new HttpRequestException("No route to host") : null;
        await Ok(await owner.DeleteAsync($"/api/users/{id}"));
        Assert.Equal(_home.Google.Address, Assert.Single(Leaving(host)).Address);
        Assert.Empty(_home.Google.Revoked);
        return owner;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Google_is_told_as_soon_as_it_can_be_that_somebody_has_gone(bool deleted)
    {
        await using var host = _home.Host(revokeEvery: TimeSpan.FromMilliseconds(50));
        var (owner, member, id, account) = await MemberAsync(host);
        var asked = 0;
        _home.Google.Instead = request => request.Path == "/revoke" && ++asked < 4
            ? asked == 1 ? throw new HttpRequestException("No route to host") : TestGoogle.Error(HttpStatusCode.ServiceUnavailable, "backendError", "Try later")
            : null;
        await Ok(await (deleted ? owner.DeleteAsync($"/api/users/{id}") : member.DeleteAsync($"/api/calendar/accounts/{account}")));
        await Until(() => Leaving(host).Count == 0, () => $"Still to take back, asked {asked} times");
        Assert.Single(_home.Google.Revoked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_local_only_member_is_deleted_while_Google_revocation_waits_for_an_answer(bool retry)
    {
        await using var host = _home.Host(revokeEvery: TimeSpan.FromMilliseconds(50));
        var (owner, _, id, _) = await MemberAsync(host);
        var local = await host.AddUserAsync(owner, "local");
        var localId = Path.GetFileName(await TestHost.UserRootAsync(local));
        if (retry)
        {
            _home.Google.Instead = request => request.Path == "/revoke" ? throw new HttpRequestException("No route to host") : null;
            await Ok(await owner.DeleteAsync($"/api/users/{id}"));
            Assert.Single(Leaving(host));
        }

        var asking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _home.Internet.InsteadAsync = async (request, stop) =>
        {
            if (request.Path == "/revoke")
            {
                asking.TrySetResult();
                await answer.Task.WaitAsync(stop);
            }
            return null;
        };
        var googleDeletion = retry ? null : owner.DeleteAsync($"/api/users/{id}");
        Task<HttpResponseMessage> localDeletion;
        bool deletedWhileWaiting;
        try
        {
            await asking.Task.WaitAsync(TimeSpan.FromSeconds(10));
            _home.Google.Instead = null;
            localDeletion = owner.DeleteAsync($"/api/users/{localId}");
            deletedWhileWaiting = await Task.WhenAny(localDeletion, Task.Delay(TimeSpan.FromSeconds(3))) == localDeletion;
        }
        finally { answer.TrySetResult(); }

        await Ok(await localDeletion);
        if (googleDeletion is not null) await Ok(await googleDeletion);
        await Until(() => Leaving(host).Count == 0, () => "Still to take back");
        Assert.True(deletedWhileWaiting);
        Assert.Single(_home.Google.Revoked);
    }

    [Fact]
    public async Task A_member_is_deleted_during_their_first_Google_exchange()
    {
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var id = Path.GetFileName(await TestHost.UserRootAsync(member));
        var start = await Ok(await member.PostAsJsonAsync("/api/calendar/accounts/google", new { }));
        var address = _home.Google.Approve(start.GetProperty("url").GetString()!);
        var exchanging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _home.Internet.InsteadAsync = async (request, stop) =>
        {
            if (request.Path == "/token" && request.Body.Contains("authorization_code", StringComparison.Ordinal))
            {
                exchanging.TrySetResult();
                await answer.Task.WaitAsync(stop);
            }
            return null;
        };

        var connecting = member.PostAsJsonAsync("/api/calendar/accounts/google/finish", new { address });
        Task<HttpResponseMessage> deleting;
        bool deletedWhileWaiting;
        try
        {
            await exchanging.Task.WaitAsync(TimeSpan.FromSeconds(10));
            deleting = owner.DeleteAsync($"/api/users/{id}");
            deletedWhileWaiting = await Task.WhenAny(deleting, Task.Delay(TimeSpan.FromSeconds(3))) == deleting;
        }
        finally { answer.TrySetResult(); }

        await Ok(await deleting);
        using var finished = await connecting;
        Assert.True(deletedWhileWaiting);
        Assert.False(finished.IsSuccessStatusCode);
        Assert.Empty(host.Services.GetRequiredService<CalendarAccountStore>().For(id));
        Assert.Empty(Leaving(host));
        Assert.Single(_home.Google.Revoked);
    }

    [Fact]
    public async Task Google_is_told_once_the_host_starts_again()
    {
        await using (var host = _home.Host()) await DeletedUnheardAsync(host);
        _home.Google.Instead = null;
        await using var restarted = _home.Host();
        using var client = restarted.Anonymous();
        await Until(() => Leaving(restarted).Count == 0, () => "Still to take back");
        Assert.Single(_home.Google.Revoked);
    }

    [Fact]
    public async Task A_Google_account_connected_again_meanwhile_isnt_taken_back()
    {
        await using (var host = _home.Host())
        {
            var owner = await DeletedUnheardAsync(host);
            await _home.ConnectGoogleAsync(host, owner);
        }
        _home.Google.Instead = null;
        await using var restarted = _home.Host();
        using var client = restarted.Anonymous();
        await Until(() => Leaving(restarted).Count == 0, () => "Still to take back");
        Assert.Empty(_home.Google.Revoked);
    }

    [Fact]
    public async Task After_a_week_of_not_being_able_to_tell_Google_the_token_is_forgotten()
    {
        await using (var host = _home.Host()) await DeletedUnheardAsync(host);
        _home.Google.Instead = null;
        _home.Clock.Advance(TimeSpan.FromDays(7) + TimeSpan.FromMinutes(1));
        await using var restarted = _home.Host();
        using var client = restarted.Anonymous();
        await Until(() => Leaving(restarted).Count == 0, () => "Still to take back");
        Assert.Empty(_home.Google.Revoked);
    }

    [Fact]
    public async Task Whoever_stops_the_engine_waits_for_what_its_telling_Google()
    {
        await using var host = _home.Host(revokeEvery: TimeSpan.FromMilliseconds(50));
        await DeletedUnheardAsync(host);
        var asking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _home.Internet.InsteadAsync = async (request, _) =>
        {
            if (request.Path != "/revoke") return null;
            asking.TrySetResult();
            await answer.Task;
            return null;
        };
        await asking.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // A host that's stopping asks more than once, and gets rid of what the engine uses after any of them.
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        Task[] stopping = [engine.DisposeAsync().AsTask(), engine.DisposeAsync().AsTask()];
        var early = await Task.WhenAny([.. stopping, Task.Delay(300)]);
        answer.SetResult();
        await Task.WhenAll(stopping).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.DoesNotContain(early, stopping);
    }

    [Fact]
    public async Task A_sign_in_Google_had_ended_already_isnt_asked_about_again()
    {
        await using var host = _home.Host();
        var (owner, _, id, _) = await MemberAsync(host);
        _home.Google.Instead = request => request.Path == "/revoke"
            ? TestInternet.Text("{\"error\":\"invalid_token\",\"error_description\":\"Token expired or revoked\"}", "application/json", HttpStatusCode.BadRequest) : null;
        await Ok(await owner.DeleteAsync($"/api/users/{id}"));
        Assert.Empty(Leaving(host));
    }

    [Fact]
    public async Task Nothing_is_taken_back_from_somebody_who_wasnt_deleted_after_all()
    {
        await using var host = _home.Host();
        var (_, _, id, account) = await MemberAsync(host);
        var connector = host.Services.GetRequiredService<CalendarConnector>();
        Assert.Throws<InvalidOperationException>(() => { connector.Leave(id, () => throw new InvalidOperationException("No")); });
        Assert.Single(Leaving(host));
        Assert.Equal(0, await connector.TakeBackLeftAsync(CancellationToken.None));
        Assert.Empty(Leaving(host));
        Assert.Empty(_home.Google.Revoked);
        await LookAsync(host, account);
    }

    [Fact]
    public async Task Another_members_Google_exchange_waits_for_a_revocation_in_flight()
    {
        await using var host = _home.Host();
        var (owner, _, id, _) = await MemberAsync(host);
        var other = await host.AddUserAsync(owner, "other", calendar: true);
        var otherId = Path.GetFileName(await TestHost.UserRootAsync(other));
        var start = await Ok(await other.PostAsJsonAsync("/api/calendar/accounts/google", new { }));
        var address = _home.Google.Approve(start.GetProperty("url").GetString()!);

        var revoking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishRevocation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exchanging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _home.Internet.InsteadAsync = async (request, stop) =>
        {
            if (request.Path == "/revoke")
            {
                revoking.TrySetResult();
                await finishRevocation.Task.WaitAsync(stop);
            }
            if (request.Path == "/token" && request.Body.Contains("authorization_code", StringComparison.Ordinal))
                exchanging.TrySetResult();
            return null;
        };

        var deleting = owner.DeleteAsync($"/api/users/{id}");
        Task<GoogleConnection> connecting;
        bool overlapped;
        try
        {
            await revoking.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var connector = host.Services.GetRequiredService<CalendarConnector>();
            connecting = connector.FinishGoogleAsync(otherId, address, null, CancellationToken.None);
            overlapped = await Task.WhenAny(exchanging.Task, Task.Delay(300)) == exchanging.Task;
        }
        finally { finishRevocation.TrySetResult(); }

        await Ok(await deleting);
        Assert.Equal(_home.Google.Address, (await connecting).Account.Address);
        Assert.Single(_home.Google.Revoked);
        Assert.False(overlapped);
    }

    [Fact]
    public async Task Calendars_count_towards_their_owners_storage_and_give_the_room_back_once_disconnected()
    {
        var notes = new string('n', 4000);
        for (var each = 0; each < 500; each++)
            _me.Put($"event{each}", new { dateTime = "2027-03-02T18:00:00Z" }, new { dateTime = "2027-03-02T19:00:00Z" }, $"Event {each}", new { description = notes + each });
        await using var host = _home.Host();
        var owner = await _home.OwnerAsync(host);
        var member = await host.AddUserAsync(owner, "member", calendar: true);
        var account = await _home.ConnectGoogleAsync(host, member);
        var root = await TestHost.UserRootAsync(member);

        var copied = Homebase.Core.Accounts.UsageService.Walk(root);
        Assert.InRange(copied, 500 * 4000, 500 * 20_000);
        long Of(JsonElement people, string username) => people.EnumerateArray().First(user => user.GetProperty("username").GetString() == username).GetProperty("usedBytes").GetInt64();
        // Measured when their account was made, less than a minute ago.
        ((Homebase.Core.Accounts.UsageService)host.Services.GetService(typeof(Homebase.Core.Accounts.UsageService))!).Invalidate(root);
        var people = await owner.GetFromJsonAsync<JsonElement>("/api/users");
        Assert.True(Of(people, "member") >= 500 * 4000, $"{Of(people, "member")}");
        Assert.True(Of(people, "owner") < 500 * 4000, $"{Of(people, "owner")}");

        // All of it, for events that aren't added to Uncloud.
        await Ok(await member.PatchAsJsonAsync($"/api/calendar/accounts/{account}", new { adding = false }));
        await Ok(await member.DeleteAsync($"/api/calendar/accounts/{account}"));
        Assert.InRange(Homebase.Core.Accounts.UsageService.Walk(Path.Combine(root, ".calendar")), 0, 300_000);
        Assert.DoesNotContain("nnnnnnnn", string.Concat(Directory.GetFiles(Path.Combine(root, ".calendar")).Select(file => System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file)))));
    }

    [Fact]
    public async Task Startup_compacts_a_disconnected_copy_whose_rows_were_already_removed()
    {
        var notes = new string('n', 4000);
        for (var each = 0; each < 100; each++)
            _me.Put($"event{each}", new { dateTime = Ten }, new { dateTime = Eleven }, $"Event {each}", new { description = notes + each });
        string database;
        await using (var host = _home.Host())
        {
            var owner = await _home.OwnerAsync(host);
            var account = await _home.ConnectGoogleAsync(host, owner);
            var root = await TestHost.UserRootAsync(owner);
            var id = Path.GetFileName(root);
            var store = new CalendarStore(root);
            database = Path.Combine(store.Root, CalendarStore.DatabaseName);
            await host.Services.GetRequiredService<CalendarEngine>().StopForAsync(id);
            Assert.True(host.Services.GetRequiredService<CalendarAccountStore>().Remove(id, account));
            // The host stops after committing the deletion and before it can give the space back.
            using var index = store.Open();
            index.SetKeeping(account, CalendarKeeping.Usual with { Adding = false });
            Assert.True(index.Forget(account, DateTimeOffset.UtcNow));
            Assert.Equal([CalendarAccount.OwnId], index.Accounts());
        }
        var before = new FileInfo(database).Length;
        Assert.True(before >= 100 * notes.Length);

        await using var restarted = _home.Host();
        using var client = restarted.Anonymous();
        await Until(() => new FileInfo(database).Length < before, () => "Startup did not compact the calendar database");
    }

    [Fact]
    public async Task People_says_who_has_booking_links()
    {
        await using var host = _home.Host();
        var (owner, _, id, _) = await MemberAsync(host);
        var people = (await owner.GetFromJsonAsync<JsonElement>("/api/users")).EnumerateArray().ToDictionary(user => user.GetProperty("id").GetString()!, user => user.GetProperty("calendar").GetProperty("links").GetBoolean());
        Assert.True(people[id]);
        Assert.Single(people.Values, links => links);
    }
}
