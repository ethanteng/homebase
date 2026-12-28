using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Backup;
using Microsoft.Extensions.Logging.Abstractions;

namespace Homebase.Tests;

/// <summary>
/// A host joining Uncloud Backup: an invite spent for a credential, a password made here, storage
/// asked for until the household's is set up, every secret sealed with host.key, and backups going
/// where the service says without a restart. The service is a stand-in answering as
/// services/backup does.
/// </summary>
public sealed class BackupAccountTests : IDisposable
{
    private const string Invite = "K7QM-3XPD-9TWA-HF2R";
    private static readonly string Code = "^[2-9A-HJ-NP-Z]{5}(-[2-9A-HJ-NP-Z]{5}){5}$";

    private readonly string _temporary = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "homebase-tests", Guid.NewGuid().ToString("N"))).FullName;

    private string Config => Path.Combine(_temporary, "config");

    private BackupAccount Account(FakeBackupService service, string? config = null) =>
        new(new ControlDatabase(config ?? Config), new SecretProtector(config ?? Config),
            new BackupServiceClient(new HttpClient(service), new Uri("https://backup.test/")),
            NullLogger<BackupAccount>.Instance);

    /// <summary>Everything the host's database holds on disk, journal included.</summary>
    private string Kept() => string.Concat(Directory.GetFiles(Config, "homebase.db*")
        .Select(file => Encoding.UTF8.GetString(File.ReadAllBytes(file))));

    [Fact]
    public async Task Joining_spends_the_invite_for_a_credential_and_makes_a_password_and_storage_follows()
    {
        var service = new FakeBackupService { Pending = 2 };
        var account = Account(service);

        var joined = await account.JoinAsync($"  {Invite} ", "Mac mini", CancellationToken.None);

        var registering = service.Requests[0];
        Assert.Equal("/api/hosts", registering.Path);
        Assert.Equal("/api/host/recovery", service.Requests[1].Path);
        Assert.Equal(Invite, registering.Body.GetProperty("invite").GetString());
        Assert.Equal("Mac mini", registering.Body.GetProperty("name").GetString());
        Assert.Matches(Code, joined.Password);
        Assert.True(account.Joined);
        Assert.Null(account.Target);
        Assert.Equal("setting_up", account.Status.Storage);
        Assert.Equal("household-1", account.Status.Household);

        // Asked as often as it takes: twice told it's still being set up, then given it.
        Assert.Null((await account.RefreshStorageAsync(CancellationToken.None)).Storage);
        Assert.Null((await account.RefreshStorageAsync(CancellationToken.None)).Storage);
        var answer = await account.RefreshStorageAsync(CancellationToken.None);

        Assert.NotNull(answer.Storage);
        Assert.All(service.Requests.Skip(2), request =>
        {
            Assert.Equal("/api/host/storage", request.Path);
            Assert.Equal($"Bearer {service.Credential}", request.Authorization);
        });
        Assert.Equal(5, service.Requests.Count);
        Assert.Equal(new BackupTarget(
            "s3:https://s3.example/uncloud-household-1", joined.Password, "AKFAKE1", service.Secrets[0], "us-east-1"), account.Target);
        Assert.Equal("ready", account.Status.Storage);
        Assert.Equal("uncloud-household-1", account.Status.Bucket);
        // Kept sealed: none of the three secrets is anywhere in the database as it is.
        var kept = Kept();
        Assert.DoesNotContain(service.Credential!, kept);
        Assert.DoesNotContain(joined.Password, kept);
        Assert.DoesNotContain(service.Secrets[0], kept);
    }

    [Fact]
    public async Task A_code_isnt_lost_with_the_answer_to_joining()
    {
        var service = new FakeBackupService { AnswerDrops = true };
        var account = Account(service);

        await Assert.ThrowsAsync<LibraryException>(() => account.JoinAsync(Invite, "Mac mini", CancellationToken.None));
        Assert.False(account.Joined);
        Assert.DoesNotContain(service.Credential!, Kept());

        // Even after a restart, trying again is the same host asking.
        account = Account(service);
        await account.JoinAsync(Invite, "Mac mini", CancellationToken.None);

        Assert.True(account.Joined);
        await account.RefreshStorageAsync(CancellationToken.None);
        Assert.NotNull(account.Target);
    }

    [Fact]
    public async Task Paying_from_here_joins_once_its_paid_and_leaves_the_kit_to_be_asked_for()
    {
        var service = new FakeBackupService();
        var account = Account(service);

        var started = await account.StartCheckoutAsync(2, "year", CancellationToken.None);

        Assert.Equal("https://checkout.stripe.test/pay", started.Url);
        Assert.Equal((2, "year"), (account.Status.Checkout!.Tb, account.Status.Checkout.Billed));
        Assert.Matches("^[A-Za-z0-9_-]{43}$", service.Claim!);
        Assert.DoesNotContain(service.Claim!, Kept());
        Assert.Null(service.Requests[0].Authorization);
        // One at a time, whichever way in.
        foreach (var other in new Func<Task>[]
                 {
                     () => account.StartCheckoutAsync(1, "month", CancellationToken.None),
                     () => account.JoinAsync(Invite, null, CancellationToken.None),
                     () => account.RecoverAsync("RCVRY-1", "password", null, _ => Task.FromResult<bool?>(true), CancellationToken.None)
                 })
            Assert.Equal("conflict", (await Assert.ThrowsAsync<LibraryException>(other)).Code);

        Assert.Equal(("open", false), await Checked(account));
        service.Checkout = "processing";
        Assert.Equal(("processing", false), await Checked(account));
        Assert.False(account.Joined);

        // Paid, and the answer saying so is lost: asking again gets the same place.
        service.Checkout = "paid";
        service.AnswerDrops = true;
        await Assert.ThrowsAsync<LibraryException>(() => account.CheckCheckoutAsync(CancellationToken.None));
        Assert.NotNull(account.Status.Checkout);
        Assert.Equal(("paid", true), await Checked(account));

        Assert.True(account.Joined);
        Assert.Null(account.Status.RecoveryKitMadeAt);
        Assert.Matches(Code, (await account.MakeKitAsync(CancellationToken.None)).Password);
        Assert.Null(account.Status.Checkout);
        Assert.Equal(("paid", false), await Checked(account));

        static async Task<(string, bool)> Checked(BackupAccount account)
        {
            var answer = await account.CheckCheckoutAsync(CancellationToken.None);
            return (answer.State, answer.JustJoined);
        }
    }

    [Fact]
    public async Task A_failed_bank_payment_clears_the_checkout_and_allows_a_retry()
    {
        var service = new FakeBackupService();
        var account = Account(service);
        await account.StartCheckoutAsync(1, "month", CancellationToken.None);
        service.Checkout = "processing";
        Assert.Equal("processing", (await account.CheckCheckoutAsync(CancellationToken.None)).State);
        Assert.NotNull(account.Status.Checkout);

        service.Checkout = "failed";
        Assert.Equal("failed", (await account.CheckCheckoutAsync(CancellationToken.None)).State);
        Assert.Null(account.Status.Checkout);
        Assert.False(account.Joined);
        await account.StartCheckoutAsync(1, "month", CancellationToken.None);
        Assert.NotNull(account.Status.Checkout);
    }

    [Fact]
    public async Task A_payment_nobody_is_watching_still_joins()
    {
        var service = new FakeBackupService();
        var clock = new Clock();
        var account = new BackupAccount(new ControlDatabase(Config), new SecretProtector(Config),
            new BackupServiceClient(new HttpClient(service), new Uri("https://backup.test/")),
            NullLogger<BackupAccount>.Instance, clock);
        await account.StartCheckoutAsync(1, "month", CancellationToken.None);
        service.Checkout = "paid";

        // Somebody asked just now, and will again: the answer is theirs.
        await account.CheckUnwatchedCheckoutAsync(CancellationToken.None);
        Assert.False(account.Joined);

        clock.Now += TimeSpan.FromMinutes(3);
        service.Unreachable = true;
        await account.CheckUnwatchedCheckoutAsync(CancellationToken.None);
        Assert.NotNull(account.Status.Checkout);
        service.Unreachable = false;
        await account.CheckUnwatchedCheckoutAsync(CancellationToken.None);

        Assert.True(account.Joined);
        Assert.Null(account.Status.RecoveryKitMadeAt);
        Assert.Null(service.Recovery);
    }

    [Fact]
    public async Task A_payment_given_up_on_is_forgotten_unless_it_went_through()
    {
        var service = new FakeBackupService();
        var account = Account(service);
        await account.StartCheckoutAsync(1, "month", CancellationToken.None);
        await account.CancelCheckoutAsync(CancellationToken.None);
        Assert.Null(account.Status.Checkout);
        await account.CancelCheckoutAsync(CancellationToken.None);

        await account.StartCheckoutAsync(1, "month", CancellationToken.None);
        service.Checkout = "expired";
        Assert.Equal("expired", (await account.CheckCheckoutAsync(CancellationToken.None)).State);
        Assert.Null(account.Status.Checkout);

        await account.StartCheckoutAsync(1, "month", CancellationToken.None);
        service.Checkout = "paid";
        var refused = await Assert.ThrowsAsync<LibraryException>(() => account.CancelCheckoutAsync(CancellationToken.None));
        Assert.Equal("already_paid", refused.Code);
        Assert.True((await account.CheckCheckoutAsync(CancellationToken.None)).JustJoined);
    }

    [Theory]
    [InlineData(0, "month")]
    [InlineData(6, "year")]
    [InlineData(1, "week")]
    [InlineData(1, null)]
    public async Task Only_what_is_sold_can_be_paid_for(int tb, string? billed)
    {
        var service = new FakeBackupService();
        await Assert.ThrowsAsync<LibraryException>(() => Account(service).StartCheckoutAsync(tb, billed, CancellationToken.None));
        Assert.Empty(service.Requests);
    }

    [Fact]
    public async Task The_plan_is_kept_as_last_heard_and_an_ended_one_is_renewed_for_the_same_household()
    {
        var service = new FakeBackupService();
        var account = Account(service);
        await account.JoinAsync(Invite, "Mac mini", CancellationToken.None);
        Assert.Null(await account.RefreshPlanAsync(CancellationToken.None));
        Assert.False(account.Stopped);

        service.Plan = new { tb = 1, billed = "year", state = "active", renewsAt = "2027-12-27T00:00:00Z", usedBytes = 612_000_000_000, full = true };
        var plan = await account.RefreshPlanAsync(CancellationToken.None);
        Assert.Equal(new BackupPlan(1, "year", "active", DateTimeOffset.Parse("2027-12-27T00:00:00Z"), UsedBytes: 612_000_000_000, Full: true), plan);
        Assert.True(account.Stopped);
        service.Plan = new { tb = 1, billed = "year", state = "active", usedBytes = (long?)null };
        Assert.True((await account.RefreshPlanAsync(CancellationToken.None))!.Full);
        Assert.True(Account(service).Stopped);
        Assert.Equal("https://billing.stripe.test/plan", await account.PortalAsync("size", CancellationToken.None));
        service.PortalUrl = "javascript:alert(1)";
        await Assert.ThrowsAsync<LibraryException>(() => account.PortalAsync(null, CancellationToken.None));

        service.Plan = new { tb = 1, billed = "year", state = "ended", keptUntil = "2028-01-26T00:00:00Z", full = false };
        await account.RefreshPlanAsync(CancellationToken.None);
        service.Unreachable = true;
        await Assert.ThrowsAsync<LibraryException>(() => account.RefreshPlanAsync(CancellationToken.None));
        Assert.True(Account(service).Stopped);
        service.Unreachable = false;

        await account.StartCheckoutAsync(3, "month", CancellationToken.None);
        Assert.Equal($"Bearer {service.Credential}", service.Requests[^1].Authorization);
        service.Checkout = "paid";
        service.Plan = new { tb = 3, billed = "month", state = "active", full = false };
        var (state, justJoined) = await account.CheckCheckoutAsync(CancellationToken.None);

        Assert.Equal("paid", state);
        Assert.False(justJoined);
        Assert.Equal(3, account.Status.Plan!.Tb);
        Assert.False(account.Stopped);
        Assert.Equal("household-1", account.Status.Household);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-12-27T12:00:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task What_the_host_kept_is_no_use_without_its_host_key()
    {
        var service = new FakeBackupService();
        var account = Account(service);
        await account.JoinAsync(Invite, "Mac mini", CancellationToken.None);
        await account.RefreshStorageAsync(CancellationToken.None);
        Assert.NotNull(account.Target);

        // The database alone, as somebody who took a copy of it without host.key would have it.
        var elsewhere = Path.Combine(_temporary, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        foreach (var file in Directory.GetFiles(Config, "homebase.db*"))
            File.Copy(file, Path.Combine(elsewhere, Path.GetFileName(file)));

        var copied = Account(service, elsewhere);
        Assert.True(copied.Joined);
        Assert.Null(copied.Target);
        var refused = await Assert.ThrowsAsync<LibraryException>(() => copied.RefreshStorageAsync(CancellationToken.None));
        Assert.Equal("host_key", refused.Code);
    }

    [Fact]
    public async Task An_invite_the_service_turns_down_is_said_in_its_words_and_joins_nothing()
    {
        var service = new FakeBackupService();
        var account = Account(service);

        var refused = await Assert.ThrowsAsync<LibraryException>(() => account.JoinAsync("AAAA-AAAA-AAAA-AAAA", null, CancellationToken.None));
        var blank = await Assert.ThrowsAsync<LibraryException>(() => account.JoinAsync("  ", null, CancellationToken.None));

        Assert.Equal("invalid_invite", refused.Code);
        Assert.Equal(FakeBackupService.InvalidInvite, refused.Message);
        Assert.Equal("invalid_invite", blank.Code);
        Assert.False(account.Joined);
        Assert.Single(service.Requests);
    }

    [Fact]
    public async Task A_host_joins_once()
    {
        var service = new FakeBackupService();
        var account = Account(service);
        await account.JoinAsync(Invite, "Mac mini", CancellationToken.None);

        var again = await Assert.ThrowsAsync<LibraryException>(() => account.JoinAsync(Invite, "Mac mini", CancellationToken.None));

        Assert.Equal("conflict", again.Code);
        Assert.Equal(["/api/hosts", "/api/host/recovery"], service.Requests.Select(request => request.Path));
    }

    [Fact]
    public async Task Storage_still_being_set_up_says_how_far_it_has_got_and_when_to_ask_again()
    {
        var service = new FakeBackupService { Pending = int.MaxValue, RetryAfter = TimeSpan.FromSeconds(5) };
        var account = Account(service);
        await account.JoinAsync(Invite, "Mac mini", CancellationToken.None);

        var answer = await account.RefreshStorageAsync(CancellationToken.None);

        Assert.Null(answer.Storage);
        Assert.Equal(("setting_up", "storage"), (answer.State, answer.Step));
        Assert.Equal(TimeSpan.FromSeconds(5), answer.RetryAfter);
        Assert.Equal(3, service.Requests.Count);
        Assert.Equal("storage", account.Status.Step);
    }

    [Fact]
    public async Task A_service_out_of_reach_is_said_plainly()
    {
        var account = Account(new FakeBackupService { Unreachable = true });

        var refused = await Assert.ThrowsAsync<LibraryException>(() => account.JoinAsync(Invite, null, CancellationToken.None));

        Assert.Equal("unavailable", refused.Code);
        Assert.Contains("couldn’t reach Uncloud Backup", refused.Message);
        Assert.False(account.Joined);
    }

    [Fact]
    public async Task Backups_go_where_they_are_sent_once_there_is_somewhere_without_a_restart()
    {
        var database = new ControlDatabase(Config);
        var root = Directory.CreateDirectory(Path.Combine(_temporary, "root")).FullName;
        var host = new HostService(database, initial: root);
        Directory.CreateDirectory(Path.Combine(host.RootPath!, UserPaths.UsersDirectory, "alice"));
        File.WriteAllText(Path.Combine(host.RootPath!, UserPaths.UsersDirectory, "alice", "notes.txt"), "remember the milk");
        BackupTarget? target = null;
        var backups = new BackupService(database, host, Config, () => target, TestRestic.Path, new BackupPolicy(),
            NullLogger<BackupService>.Instance);

        Assert.False(backups.IsConfigured);
        target = new BackupTarget(Path.Combine(_temporary, "repository"), "correct horse battery");

        Assert.True(backups.IsConfigured);
        Assert.Equal(BackupOutcome.Succeeded, (await backups.RunAsync(CancellationToken.None)).LastOutcome);
    }

    [Fact]
    public async Task Only_an_administrator_joins_and_the_password_is_in_the_answer_once()
    {
        // Still being set up when the host joins, so its storage comes after the answer, in the
        // background, and with nightly backups off, which leaves backing up by hand.
        var service = new FakeBackupService { Pending = 1 };
        using var app = new TestHost(Path.Combine(_temporary, "api"), backupService: service,
            settings: new Dictionary<string, string?> { ["Homebase:Backup:Nightly"] = "false" });
        var admin = await app.SignUpAsync();
        var member = await app.AddUserAsync(admin, "member");

        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/host/backup/account")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsJsonAsync("/api/host/backup/account", new { invite = Invite })).StatusCode);
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/api/host/backup/account")).GetProperty("joined").GetBoolean());
        Assert.False((await admin.GetFromJsonAsync<JsonElement>("/api/host/backup")).GetProperty("configured").GetBoolean());

        var refused = await admin.PostAsJsonAsync("/api/host/backup/account", new { invite = "AAAA-AAAA-AAAA-AAAA" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains(FakeBackupService.InvalidInvite, await refused.Content.ReadAsStringAsync());

        var joined = await admin.PostAsJsonAsync("/api/host/backup/account", new { invite = Invite, name = "Mac mini" });

        Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
        var body = await joined.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Matches(Code, body.GetProperty("password").GetString());
        Assert.Equal("setting_up", body.GetProperty("account").GetProperty("storage").GetString());

        // Asked for as soon as the host joined, not after the minute a host with nowhere to back
        // up otherwise waits, and again as soon as the service says.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string? storage = null;
        while (storage != "ready" && clock.Elapsed < TimeSpan.FromSeconds(20))
        {
            await Task.Delay(100);
            storage = (await admin.GetFromJsonAsync<JsonElement>("/api/host/backup/account")).GetProperty("storage").GetString();
        }
        Assert.Equal("ready", storage);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
        var status = await admin.GetStringAsync("/api/host/backup/account");
        Assert.Contains("\"joined\":true", status);
        Assert.DoesNotContain(body.GetProperty("password").GetString()!, status);
        Assert.DoesNotContain(service.Secrets[0], status);
        Assert.DoesNotContain(service.Credential!, status);
        Assert.True((await admin.GetFromJsonAsync<JsonElement>("/api/host/backup")).GetProperty("configured").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsJsonAsync("/api/host/backup/account", new { invite = Invite })).StatusCode);
    }

    [Fact]
    public async Task Joining_comes_with_a_recovery_kit_and_a_new_kit_retires_the_old()
    {
        var service = new FakeBackupService();
        var account = Account(service);

        var joined = await account.JoinAsync(Invite, "Mac mini", CancellationToken.None);

        Assert.NotNull(joined.Kit);
        Assert.Equal(joined.Password, joined.Kit.Password);
        Assert.Equal(service.Recovery, joined.Kit.Recovery);
        Assert.Equal("household-1", joined.Kit.Household);
        Assert.Equal(DateTimeOffset.Parse("2026-10-18T12:00:00Z"), account.Status.RecoveryKitMadeAt);
        Assert.DoesNotContain(joined.Kit.Recovery, Kept());

        var again = await account.MakeKitAsync(CancellationToken.None);

        Assert.NotEqual(joined.Kit.Recovery, again.Recovery);
        Assert.Equal(service.Recovery, again.Recovery);
        Assert.Equal(joined.Password, again.Password);
    }

    [Fact]
    public async Task Joining_works_when_no_kit_can_be_made_yet_and_one_can_be_made_after()
    {
        var service = new FakeBackupService { RecoveryFails = true };
        var account = Account(service);

        var joined = await account.JoinAsync(Invite, "Mac mini", CancellationToken.None);

        Assert.Null(joined.Kit);
        Assert.True(account.Joined);
        Assert.Null(account.Status.RecoveryKitMadeAt);
        service.RecoveryFails = false;
        Assert.Equal(joined.Password, (await account.MakeKitAsync(CancellationToken.None)).Password);
        Assert.NotNull(account.Status.RecoveryKitMadeAt);
    }

    [Fact]
    public async Task A_new_host_takes_a_lost_ones_place_with_its_kit_and_starts_paused()
    {
        var service = new FakeBackupService { Recovery = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE-FFFFF" };
        var account = Account(service);
        const string password = "K7QMX-3XPD9-TWAHF-2RBCD-EFGHJ-KLMNP";

        var status = await account.RecoverAsync(service.Recovery, password, "New Mac", _ => Task.FromResult<bool?>(true), CancellationToken.None);

        Assert.True(status.Joined);
        Assert.True(status.Paused);
        Assert.Equal("ready", status.Storage);
        Assert.Equal(DateTimeOffset.Parse("2026-10-01T09:00:00Z"), status.RecoveryKitMadeAt);
        // Confirmed only once the password had opened the backup.
        Assert.Equal((1, 0), (service.Confirmed, service.Abandoned));
        Assert.Equal(password, account.Target?.Password);
        Assert.Equal($"Bearer {service.Credential}", service.Requests[^1].Authorization);
        Assert.DoesNotContain(password, Kept());
        // Joining woke whatever was waiting; resuming wakes it again, so the schedule goes on at once.
        // A second resume, as a double click sends, must not fail, and must not wake a second time.
        await account.NapAsync(TimeSpan.Zero, CancellationToken.None);
        account.Resume();
        account.Resume();
        Assert.False(account.Paused);
        Assert.True(await account.NapAsync(TimeSpan.Zero, CancellationToken.None));
        Assert.False(await account.NapAsync(TimeSpan.Zero, CancellationToken.None));
    }

    [Fact]
    public async Task A_kit_whose_password_doesnt_open_the_backup_leaves_the_host_as_it_was()
    {
        var service = new FakeBackupService { Recovery = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE-FFFFF" };
        var account = Account(service);

        var wrong = await Assert.ThrowsAsync<LibraryException>(() =>
            account.RecoverAsync(service.Recovery, "not the password", null, _ => Task.FromResult<bool?>(false), CancellationToken.None));
        var unknown = await Assert.ThrowsAsync<LibraryException>(() =>
            account.RecoverAsync("ZZZZZ-ZZZZZ-ZZZZZ-ZZZZZ-ZZZZZ-ZZZZZ", "password", null, _ => Task.FromResult<bool?>(true), CancellationToken.None));

        Assert.Equal("invalid_recovery", wrong.Code);
        Assert.Contains("doesn’t open this household’s backup", wrong.Message);
        Assert.Equal("invalid_recovery", unknown.Code);
        Assert.Equal(FakeBackupService.InvalidRecovery, unknown.Message);
        Assert.False(account.Joined);
        // The wrong password withdrew this host, so the household's hosts are as they were.
        Assert.Equal((0, 1), (service.Confirmed, service.Abandoned));
        // The same kit, with the right password, still works.
        Assert.True((await account.RecoverAsync(service.Recovery, "password", null, _ => Task.FromResult<bool?>(true), CancellationToken.None)).Joined);
    }

    [Fact]
    public async Task A_recovery_whose_password_cant_be_checked_yet_leaves_the_host_as_it_was()
    {
        // Storage not handed over, so there's nothing to try the password on.
        var waiting = new FakeBackupService { Recovery = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE-FFFFF", Pending = int.MaxValue };
        var account = Account(waiting);
        var unavailable = await Assert.ThrowsAsync<LibraryException>(() =>
            account.RecoverAsync(waiting.Recovery, "password", null, _ => Task.FromResult<bool?>(true), CancellationToken.None));
        Assert.Equal("unavailable", unavailable.Code);
        Assert.False(account.Joined);
        Assert.Equal((0, 1), (waiting.Confirmed, waiting.Abandoned));

        // Storage here, but the check itself fails.
        var service = new FakeBackupService { Recovery = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE-FFFFF" };
        var other = Account(service, Path.Combine(_temporary, "other"));
        await Assert.ThrowsAsync<LibraryException>(() => other.RecoverAsync(service.Recovery, "password", null,
            _ => throw new LibraryException("Uncloud couldn’t open the backup. Try again in a minute.", "unavailable"), CancellationToken.None));
        Assert.False(other.Joined);
        Assert.Null(other.Target);
        Assert.Equal((0, 1), (service.Confirmed, service.Abandoned));
    }

    [Fact]
    public async Task A_recovery_with_no_backup_to_try_the_password_on_leaves_the_host_as_it_was()
    {
        // Wiped, or never made: either way nothing has shown the password is right, and confirming
        // would shut out the household's other computers.
        var service = new FakeBackupService { Recovery = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE-FFFFF" };
        var account = Account(service);

        var missing = await Assert.ThrowsAsync<LibraryException>(() =>
            account.RecoverAsync(service.Recovery, "password", null, _ => Task.FromResult<bool?>(null), CancellationToken.None));

        Assert.Equal("unavailable", missing.Code);
        Assert.Contains("no backup in this household’s storage", missing.Message);
        Assert.False(account.Joined);
        Assert.Equal((0, 1), (service.Confirmed, service.Abandoned));
        // The same kit works once the backup has been brought back.
        Assert.True((await account.RecoverAsync(service.Recovery, "password", null, _ => Task.FromResult<bool?>(true), CancellationToken.None)).Joined);
    }

    [Fact]
    public async Task A_recovery_that_cant_confirm_withdraws_and_leaves_the_host_as_it_was()
    {
        var service = new FakeBackupService { Recovery = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE-FFFFF", ConfirmFails = true };
        var account = Account(service);

        var failed = await Assert.ThrowsAsync<LibraryException>(() =>
            account.RecoverAsync(service.Recovery, "password", null, _ => Task.FromResult<bool?>(true), CancellationToken.None));

        Assert.Equal("unavailable", failed.Code);
        Assert.False(account.Joined);
        Assert.Equal((0, 1), (service.Confirmed, service.Abandoned));
        service.ConfirmFails = false;
        Assert.True((await account.RecoverAsync(service.Recovery, "password", null, _ => Task.FromResult<bool?>(true), CancellationToken.None)).Joined);
        Assert.Equal(1, service.Confirmed);
    }

    [Fact]
    public async Task A_confirm_whose_answer_is_lost_still_leaves_the_host_joined()
    {
        var service = new FakeBackupService { Recovery = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE-FFFFF", ConfirmDrops = true };
        var account = Account(service);

        var status = await account.RecoverAsync(service.Recovery, "password", null, _ => Task.FromResult<bool?>(true), CancellationToken.None);

        Assert.True(status.Joined);
        Assert.True(status.Paused);
        Assert.Equal(1, service.Confirmed);
        Assert.Equal(0, service.Abandoned);
    }

    [Fact]
    public async Task An_account_saved_before_kits_still_opens()
    {
        var service = new FakeBackupService();
        var database = new ControlDatabase(Config);
        var account = new BackupAccount(database, new SecretProtector(Config),
            new BackupServiceClient(new HttpClient(service), new Uri("https://backup.test/")),
            NullLogger<BackupAccount>.Instance);
        await account.JoinAsync(Invite, "Mac mini", CancellationToken.None);

        using var saved = JsonDocument.Parse(database.Setting("backup_account")!);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in saved.RootElement.EnumerateObject())
            {
                if (property.Name is "RecoveryMadeAt" or "Paused") continue;
                property.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        database.SetSetting("backup_account", Encoding.UTF8.GetString(stream.ToArray()));

        var again = new BackupAccount(database, new SecretProtector(Config),
            new BackupServiceClient(new HttpClient(service), new Uri("https://backup.test/")),
            NullLogger<BackupAccount>.Instance);
        Assert.True(again.Joined);
        Assert.False(again.Paused);
        Assert.Null(again.Status.RecoveryKitMadeAt);
        Assert.Equal("household-1", again.Status.Household);
    }

    [Fact]
    public async Task A_failed_recovery_stays_unjoined_when_storage_is_asked_for_during_the_check()
    {
        var service = new FakeBackupService { Recovery = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE-FFFFF" };
        var account = Account(service);
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovering = account.RecoverAsync(service.Recovery, "not the password", null, async cancellationToken =>
        {
            checking.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return false;
        }, CancellationToken.None);

        await checking.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // The loop that asks for storage wakes as soon as a host joins. It must not be able to
        // save the account while the password is still being checked, or after the check fails.
        var refresh = account.RefreshStorageAsync(CancellationToken.None);
        var resume = Task.Run(account.Resume);
        Assert.NotSame(refresh, await Task.WhenAny(refresh, Task.Delay(TimeSpan.FromSeconds(2))));
        Assert.NotSame(resume, await Task.WhenAny(resume, Task.Delay(TimeSpan.FromSeconds(2))));

        release.TrySetResult();
        var wrong = await Assert.ThrowsAsync<LibraryException>(() => recovering);
        Assert.Equal("invalid_recovery", wrong.Code);
        Assert.False(account.Joined);
        var gone = await Assert.ThrowsAsync<LibraryException>(() => refresh);
        Assert.Equal("not_configured", gone.Code);
        await resume;
        Assert.False(account.Joined);
    }

    [Fact]
    public async Task A_recovered_host_backs_up_only_once_resumed_and_can_make_a_new_kit()
    {
        if (OperatingSystem.IsWindows()) return;
        // A restic that opens anything: the backup itself is the stand-in service's, not a real one.
        var restic = Path.Combine(_temporary, "restic");
        File.WriteAllText(restic, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(restic, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var service = new FakeBackupService { Recovery = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE-FFFFF" };
        using var app = new TestHost(Path.Combine(_temporary, "api"), backupService: service,
            settings: new Dictionary<string, string?> { ["Homebase:Backup:Nightly"] = "false", ["Homebase:Backup:Restic"] = restic });
        var admin = await app.SignUpAsync();
        var member = await app.AddUserAsync(admin, "member");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsJsonAsync("/api/host/backup/recover", new { recovery = service.Recovery, password = "p" })).StatusCode);

        var recovered = await admin.PostAsJsonAsync("/api/host/backup/recover", new { recovery = service.Recovery, password = "the kit's password" });

        Assert.Equal(HttpStatusCode.Created, recovered.StatusCode);
        Assert.True((await recovered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("account").GetProperty("paused").GetBoolean());
        var refused = await admin.PostAsync("/api/host/backup", null);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("paused", await refused.Content.ReadAsStringAsync());

        // Rebuilding from the backup is offered now, and only as asked for.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync("/api/host/backup/rebuild", new { snapshot = "0123456789abcdef" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await member.PostAsJsonAsync("/api/host/backup/rebuild", new { snapshot = "0123456789abcdef", confirm = true })).StatusCode);

        Assert.False((await (await admin.PostAsync("/api/host/backup/resume", null)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("paused").GetBoolean());
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync("/api/host/backup", null)).StatusCode);
        // Once it's backing up as itself, it's what's here that's the household's, not the backup.
        var late = await admin.PostAsJsonAsync("/api/host/backup/rebuild", new { snapshot = "0123456789abcdef", confirm = true });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Contains("hasn't backed up since", await late.Content.ReadAsStringAsync());

        var kit = await admin.PostAsync("/api/host/backup/kit", null);
        Assert.Equal(HttpStatusCode.Created, kit.StatusCode);
        var made = (await kit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("kit");
        Assert.Equal("the kit's password", made.GetProperty("password").GetString());
        Assert.Equal(service.Recovery, made.GetProperty("recovery").GetString());
    }

    [Fact]
    public async Task A_host_rebuilt_from_the_backup_keeps_this_ones_place_sealed_with_its_own_key()
    {
        var service = new FakeBackupService { Recovery = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE-FFFFF" };
        var account = Account(service);
        await account.RecoverAsync(service.Recovery, "the kit's password", "New Mac", _ => Task.FromResult<bool?>(true), CancellationToken.None);
        var here = account.Target!;
        // The lost host's database and key, from the backup, with the lost host's place in it.
        var rebuilt = Path.Combine(_temporary, "rebuilt");
        var lost = Account(new FakeBackupService(), rebuilt);
        await lost.JoinAsync(Invite, "Lost Mac", CancellationToken.None);

        Assert.True(BackupAccount.CarryOver(new ControlDatabase(Config), new SecretProtector(Config),
            new ControlDatabase(rebuilt), new SecretProtector(rebuilt)));

        var carried = Account(service, rebuilt);
        Assert.Equal(account.Status.Host, carried.Status.Host);
        Assert.Equal("New Mac", carried.Status.HostName);
        Assert.Equal("ready", carried.Status.Storage);
        // Nothing left to get back first: it backs up as the household's host.
        Assert.False(carried.Paused);
        Assert.Equal(here, carried.Target);
        // Sealed with the rebuilt host's key, not this one's.
        File.Delete(Path.Combine(rebuilt, "host.key"));
        Assert.Null(Account(service, rebuilt).Target);
        // A host with no place to carry over has none in the rebuilt one either.
        var nowhere = Path.Combine(_temporary, "nowhere");
        Assert.False(BackupAccount.CarryOver(new ControlDatabase(nowhere), new SecretProtector(nowhere),
            new ControlDatabase(rebuilt), new SecretProtector(rebuilt)));
    }

    public void Dispose()
    {
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Uncloud Backup's service, as far as a host sees it: one invite, then storage that's
/// <see cref="Pending"/> for so many asks before it's ready, each ready answer with a new key.
/// </summary>
internal sealed class FakeBackupService : HttpMessageHandler
{
    public const string InvalidInvite = "That invite code isn't one Uncloud Backup knows, or it has been used, or it has expired.";
    public const string InvalidRecovery = "That recovery token isn't one Uncloud Backup knows, or a newer kit has replaced it.";

    public sealed record Request(string Path, string? Authorization, JsonElement Body);

    public int Pending { get; set; }
    /// <summary>The household's recovery token, once one has been made, or set to stand for a kit from before.</summary>
    public string? Recovery { get; set; }
    public bool RecoveryFails { get; set; }
    /// <summary>A host let in with the token that hasn't yet confirmed or withdrawn.</summary>
    public string? Provisional { get; private set; }
    public bool ConfirmFails { get; set; }
    /// <summary>The service confirmed, and the answer never arrived.</summary>
    public bool ConfirmDrops { get; set; }
    public int Confirmed { get; private set; }
    public int Abandoned { get; private set; }
    public TimeSpan RetryAfter { get; set; } = TimeSpan.Zero;
    public bool Unreachable { get; set; }
    /// <summary>The service does what's asked, and the answer never arrives.</summary>
    public bool AnswerDrops { get; set; }
    /// <summary>How the checkout under way stands, and the secret it's claimed with.</summary>
    public string Checkout { get; set; } = "open";
    public string? Claim { get; private set; }
    public object? Plan { get; set; }
    public string? Credential { get; private set; }
    public List<string> Secrets { get; } = [];
    public List<Request> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Unreachable) throw new HttpRequestException("No such host is known.");
        var body = request.Content is null
            ? default
            : JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
        var path = request.RequestUri!.AbsolutePath;
        lock (Requests) Requests.Add(new Request(path, request.Headers.Authorization?.ToString(), body));

        switch (path)
        {
            // The same credential again is the same host, asking after an answer it never got.
            case "/api/hosts" when body.GetProperty("invite").GetString() == "K7QM-3XPD-9TWA-HF2R" && Its(body):
                return LetIn(body);
            case "/api/checkout":
                Claim = body.GetProperty("claim").GetString();
                Checkout = "open";
                return Answer(HttpStatusCode.Created, new { url = "https://checkout.stripe.test/pay", expiresAt = "2026-12-28T12:00:00Z" });
            case "/api/checkout/claim" when Claim is null || body.GetProperty("claim").GetString() != Claim:
                return Answer(HttpStatusCode.NotFound, new { error = new { code = "no_checkout", message = "That isn't a checkout Uncloud Backup knows." } });
            case "/api/checkout/claim" when Checkout == "paid" && !Renewing && Its(body):
                return LetIn(body);
            case "/api/checkout/claim" when Checkout == "failed":
                return Answer(HttpStatusCode.OK, new { state = "expired", reason = "payment_failed" });
            case "/api/checkout/claim":
                return Answer(HttpStatusCode.OK, new { state = Checkout });
            case "/api/checkout/cancel" when Checkout == "paid":
                return Answer(HttpStatusCode.Conflict, new { error = new { code = "already_paid", message = "That payment has gone through, so it can't be canceled here." } });
            case "/api/checkout/cancel":
                return Answer(HttpStatusCode.OK, new { state = "expired" });
            case "/api/host/plan" when request.Method == HttpMethod.Get && request.Headers.Authorization?.Parameter == Credential:
                return Answer(HttpStatusCode.OK, new { plan = Plan });
            case "/api/host/plan/portal" when request.Headers.Authorization?.Parameter == Credential:
                return Answer(HttpStatusCode.OK, new { url = PortalUrl });
            case "/api/hosts":
                return Answer(HttpStatusCode.Forbidden, new { error = new { code = "invite_invalid", message = InvalidInvite } });
            case "/api/hosts/recover" when Recovery is not null && body.GetProperty("recovery").GetString() == Recovery:
                // Let in provisionally: the household's host before goes on working until this confirms.
                Provisional = "credential-" + Guid.NewGuid().ToString("N");
                return Answer(HttpStatusCode.Created, new
                {
                    household = new { id = "household-1" },
                    host = new { id = "host-2", name = body.GetProperty("name").GetString() },
                    credential = Provisional,
                    recoveryMadeAt = "2026-10-01T09:00:00Z"
                });
            case "/api/host/recovery/confirm" when ConfirmFails:
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            case "/api/host/recovery/confirm" when ConfirmDrops && Provisional is not null && request.Headers.Authorization?.Parameter == Provisional:
                Credential = Provisional;
                Provisional = null;
                Confirmed++;
                throw new HttpRequestException("The connection was closed.");
            case "/api/host/recovery/confirm" when Provisional is not null && request.Headers.Authorization?.Parameter == Provisional:
                Credential = Provisional;
                Provisional = null;
                Confirmed++;
                return Answer(HttpStatusCode.OK, new { revoked = 1 });
            case "/api/host/recovery/confirm" when Credential is not null && request.Headers.Authorization?.Parameter == Credential:
                return Answer(HttpStatusCode.Conflict, new { error = new { code = "not_recovering", message = "This host isn't taking another's place." } });
            case "/api/host/recovery/abandon" when Provisional is not null && request.Headers.Authorization?.Parameter == Provisional:
                Provisional = null;
                Abandoned++;
                return Answer(HttpStatusCode.OK, new { withdrawn = true });
            case "/api/host/recovery/abandon" when Credential is not null && request.Headers.Authorization?.Parameter == Credential:
                return Answer(HttpStatusCode.Conflict, new { error = new { code = "not_recovering", message = "This host isn't taking another's place." } });
            case "/api/hosts/recover":
                return Answer(HttpStatusCode.Forbidden, new { error = new { code = "recovery_invalid", message = InvalidRecovery } });
            case "/api/host/recovery" when RecoveryFails:
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            case "/api/host/recovery" when Credential is not null && request.Headers.Authorization?.Parameter == Credential:
                Recovery = "RCVRY-" + string.Join("-", Enumerable.Range(0, 5).Select(_ => Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()));
                return Answer(HttpStatusCode.Created, new { recovery = Recovery, madeAt = "2026-10-18T12:00:00Z" });
            case "/api/host/storage" when (request.Headers.Authorization?.Parameter != Credential || Credential is null)
                                          && (request.Headers.Authorization?.Parameter != Provisional || Provisional is null):
                return Answer(HttpStatusCode.Unauthorized, new { error = new { code = "not_a_host", message = "That isn't the credential of a host Uncloud Backup knows." } });
            case "/api/host/storage" when Pending > 0:
                Pending--;
                var waiting = Answer(HttpStatusCode.Accepted, new { setup = new { state = "setting_up", step = "storage" } });
                waiting.Headers.RetryAfter = new RetryConditionHeaderValue(RetryAfter);
                return waiting;
            case "/api/host/storage":
                Secrets.Add("secret-" + Guid.NewGuid().ToString("N"));
                return Answer(HttpStatusCode.Created, new
                {
                    storage = new
                    {
                        endpoint = "https://s3.example", region = "us-east-1", bucket = "uncloud-household-1",
                        accessKeyId = $"AKFAKE{Secrets.Count}", secretAccessKey = Secrets[^1]
                    }
                });
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    public string PortalUrl { get; set; } = "https://billing.stripe.test/plan";
    private bool Renewing => Requests.Any(asked => asked is { Path: "/api/checkout", Authorization: not null });

    private bool Its(JsonElement body) => Credential is null || body.GetProperty("credential").GetString() == Credential;

    private HttpResponseMessage LetIn(JsonElement body)
    {
        Credential = body.GetProperty("credential").GetString();
        if (AnswerDrops)
        {
            AnswerDrops = false;
            throw new HttpRequestException("The connection was closed.");
        }
        return Answer(HttpStatusCode.Created, new
        {
            state = "paid",
            household = new { id = "household-1" },
            host = new { id = "host-1", name = body.GetProperty("name").GetString() },
            credential = Credential
        });
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, object body) =>
        new(status) { Content = JsonContent.Create(body) };
}
