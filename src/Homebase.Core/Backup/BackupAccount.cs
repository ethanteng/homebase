using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Backup;

/// <summary>Where a host backs up, as Uncloud Backup's service handed it out.</summary>
public sealed record BackupStorage(string Endpoint, string Region, string Bucket, string AccessKeyId, string SecretAccessKey);

/// <summary>
/// What the service said when asked for this host's storage: the storage, or that its household is
/// still being set up (or setting it up keeps failing), and when to ask again.
/// </summary>
public sealed record StorageAnswer(BackupStorage? Storage, string? State, string? Step, TimeSpan RetryAfter);

/// <summary>
/// A host the service has just let in: its household, itself, and the credential it's known by, and
/// when the household's recovery kit in use was made, where there is one.
/// </summary>
public sealed record BackupRegistration(
    string HouseholdId, string HostId, string HostName, string Credential, DateTimeOffset? RecoveryMadeAt = null);

/// <summary>
/// The plan a household pays for, as the service last described it. <c>State</c> is <c>active</c>,
/// <c>canceling</c> (paid for until <c>EndsAt</c>), <c>past_due</c> (a payment failed, and there's until
/// <c>PayBy</c> to put it right), <c>unpaid</c> or <c>ended</c>.
/// </summary>
public sealed record BackupPlan(
    int Tb, string Billed, string State, DateTimeOffset? RenewsAt = null, DateTimeOffset? EndsAt = null,
    DateTimeOffset? KeptUntil = null, DateTimeOffset? PayBy = null, long? UsedBytes = null, bool? Full = null)
{
    /// <summary>Whether the storage takes nothing new: it's full, or isn't being paid for. Restoring still works.</summary>
    public bool Stopped => Full == true || State is "unpaid" or "ended";
}

/// <summary>Where to pay for a plan, and until when.</summary>
public sealed record BackupCheckout(string Url, DateTimeOffset? ExpiresAt);

/// <summary>
/// How a checkout stands: <c>open</c>, <c>processing</c> (a bank payment on its way), <c>expired</c>,
/// <c>failed</c> or <c>paid</c>, with this host's place in a new household if that's what was paid for.
/// </summary>
public sealed record BackupClaim(string State, BackupRegistration? Registration);

/// <summary>
/// Uncloud Backup's service (services/backup in this repository), as a host talks to it. Its errors
/// come back as <c>{ error: { code, message } }</c>, with words meant for a person.
/// </summary>
public sealed class BackupServiceClient(HttpClient http, Uri service)
{
    /// <summary>Setting a household up can take the service most of a minute, in one request.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(90);

    public Uri Service => service;

    /// <summary>
    /// Joins with an invite, or the code a plan came with: the household and this host are made. The
    /// credential is this host's own, so asking again with it gets the same place, not a refusal.
    /// </summary>
    public async Task<BackupRegistration> RegisterAsync(string invite, string name, string credential, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("api/hosts", null, new { invite, name, credential }, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Created)
            throw await RefusalAsync(response, "join Uncloud Backup", cancellationToken);
        return Registration(await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken));
    }

    /// <summary>
    /// Starts a checkout for a plan. <paramref name="claim"/> is a secret of this host's, which it asks
    /// about the checkout with. With a credential, the plan is for the household it's in already.
    /// </summary>
    public async Task<BackupCheckout> StartCheckoutAsync(
        int tb, string billed, string claim, string? credential, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("api/checkout", credential, new { tb, billed, claim }, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Created)
            throw await RefusalAsync(response, "start a payment", cancellationToken);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        return new BackupCheckout(WebAddress(body), Moment(body, "expiresAt"));
    }

    /// <summary>How a checkout stands, and this host's place in a household once it's paid.</summary>
    public async Task<BackupClaim> ClaimAsync(string claim, string name, string credential, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("api/checkout/claim", null, new { claim, name, credential }, cancellationToken);
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
            throw await RefusalAsync(response, "check on the payment", cancellationToken);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var state = body.GetProperty("state").GetString()!;
        if (state == "expired" && body.TryGetProperty("reason", out var reason) && reason.GetString() == "payment_failed")
            state = "failed";
        return new BackupClaim(state,
            response.StatusCode == HttpStatusCode.Created ? Registration(body) : null);
    }

    /// <summary>Gives up on a checkout. One that's been paid is refused, as <c>already_paid</c>.</summary>
    public async Task CancelCheckoutAsync(string claim, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("api/checkout/cancel", null, new { claim }, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
            throw await RefusalAsync(response, "cancel the payment", cancellationToken);
    }

    /// <summary>The plan this host's household is on, or null if it joined with an invite.</summary>
    public async Task<BackupPlan?> PlanAsync(string credential, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("api/host/plan", credential, null, cancellationToken, HttpMethod.Get);
        if (response.StatusCode != HttpStatusCode.OK)
            throw await RefusalAsync(response, "look up this household’s plan", cancellationToken);
        var plan = (await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken)).GetProperty("plan");
        return plan.Deserialize<BackupPlan>(JsonSerializerOptions.Web);
    }

    /// <summary>The address of Stripe's page for changing the plan, or its <c>card</c> or <c>size</c>.</summary>
    public async Task<string> PortalAsync(string credential, string? open, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("api/host/plan/portal", credential, new { open }, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
            throw await RefusalAsync(response, "open your plan", cancellationToken);
        return WebAddress(await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken));
    }

    /// <summary>An address to send somebody's browser to, which has to be a web page's.</summary>
    private static string WebAddress(JsonElement body) =>
        body.GetProperty("url").GetString() is { } url && url.StartsWith("https://", StringComparison.Ordinal)
            ? url
            : throw new LibraryException("Uncloud Backup didn’t say where to pay. Try again in a minute.", "unavailable");

    private static DateTimeOffset? Moment(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetDateTimeOffset() : null;

    private static BackupRegistration Registration(JsonElement body) => new(
        body.GetProperty("household").GetProperty("id").GetString()!,
        body.GetProperty("host").GetProperty("id").GetString()!,
        body.GetProperty("host").GetProperty("name").GetString()!,
        body.GetProperty("credential").GetString()!,
        Moment(body, "recoveryMadeAt"));

    /// <summary>A new recovery token for this host's household, in place of any before it.</summary>
    public async Task<(string Recovery, DateTimeOffset MadeAt)> IssueRecoveryAsync(string credential, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("api/host/recovery", credential, new { }, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Created)
            throw await RefusalAsync(response, "make a recovery kit", cancellationToken);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        return (body.GetProperty("recovery").GetString()!, body.GetProperty("madeAt").GetDateTimeOffset());
    }

    /// <summary>
    /// The first of recovery's two steps: with the household's recovery token, this host is let in
    /// provisionally, with a credential of its own, to try the kit's password. The household's
    /// other hosts stay until it confirms. A recovery already under way is retired by this one.
    /// </summary>
    public async Task<BackupRegistration> RecoverAsync(string recovery, string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("api/hosts/recover", null, new { recovery, name }, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Created)
            throw await RefusalAsync(response, "open the household's backup", cancellationToken);
        return Registration(await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken));
    }

    /// <summary>
    /// The second step, the kit's password having opened the backup: this host takes the lost
    /// one's place, and the household's other hosts are revoked, their keys removed.
    /// </summary>
    public async Task ConfirmRecoveryAsync(string credential, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("api/host/recovery/confirm", credential, new { }, cancellationToken);
        if (response.StatusCode == HttpStatusCode.OK) return;
        var failure = await RefusalAsync(response, "replace the lost Uncloud", cancellationToken);
        // A repeat, after the first answer was lost: this host is already the household's host.
        if (failure.Code == "not_recovering") return;
        throw failure;
    }

    /// <summary>
    /// Instead of the second step, the kit's password not having opened the backup: only this host
    /// is retired. The household's hosts are as they were.
    /// </summary>
    public async Task AbandonRecoveryAsync(string credential, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("api/host/recovery/abandon", credential, new { }, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
            throw await RefusalAsync(response, "cancel the recovery", cancellationToken);
    }

    /// <summary>
    /// Asks where to back up. Once the household is set up, the answer carries a new key, and any key
    /// this host had before stops working.
    /// </summary>
    public async Task<StorageAnswer> StorageAsync(string credential, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("api/host/storage", credential, null, cancellationToken);
        var retry = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(10);
        if (response.StatusCode == HttpStatusCode.Created)
        {
            var storage = (await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken)).GetProperty("storage");
            string Text(string name) => storage.GetProperty(name).GetString()!;
            return new StorageAnswer(
                new BackupStorage(Text("endpoint"), Text("region"), Text("bucket"), Text("accessKeyId"), Text("secretAccessKey")),
                "ready", null, TimeSpan.Zero);
        }
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            var setup = (await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken)).GetProperty("setup");
            return new StorageAnswer(null, setup.GetProperty("state").GetString(), setup.GetProperty("step").GetString(), retry);
        }
        throw await RefusalAsync(response, "get this Uncloud's backup storage", cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(
        string path, string? credential, object? body, CancellationToken cancellationToken, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, new Uri(service, path));
        if (credential is not null) request.Headers.Authorization = new("Bearer", credential);
        request.Content = body is null ? null : JsonContent.Create(body);
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(Patience);
        try
        {
            return await http.SendAsync(request, patience.Token);
        }
        catch (HttpRequestException)
        {
            throw new LibraryException(
                "Uncloud couldn’t reach Uncloud Backup. Check this computer’s internet connection, then try again.", "unavailable");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LibraryException("Uncloud Backup isn’t responding. Try again in a minute.", "unavailable");
        }
    }

    private static async Task<LibraryException> RefusalAsync(HttpResponseMessage response, string doing, CancellationToken cancellationToken)
    {
        string? code = null;
        string? message = null;
        try
        {
            var error = (await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken)).GetProperty("error");
            code = error.GetProperty("code").GetString();
            message = error.GetProperty("message").GetString();
        }
        catch (Exception unreadable) when (unreadable is JsonException or KeyNotFoundException or InvalidOperationException
                                               or NotSupportedException)
        {
            // Not the service's own answer: something in between, or a page. Said by its status below.
        }
        return code switch
        {
            "invite_invalid" => new LibraryException(message ?? "Uncloud Backup didn’t accept that invite code.", "invalid_invite"),
            "recovery_invalid" => new LibraryException(message ?? "Uncloud Backup didn’t accept that recovery token.", "invalid_recovery"),
            "not_a_host" => new LibraryException(
                "Uncloud Backup no longer recognizes this Uncloud. Ask for a new invite to join again.", "conflict"),
            "already_paid" or "already_claimed" or "no_checkout" => new LibraryException(message ?? "That payment can’t be used.", code),
            "has_plan" or "no_plan" => new LibraryException(message ?? "This household’s plan can’t be changed here.", "conflict"),
            "not_recovering" => new LibraryException(
                message ?? "This Uncloud isn’t replacing another one.", "not_recovering"),
            _ => new LibraryException(
                $"Uncloud couldn’t {doing}: {message ?? $"Uncloud Backup returned error {(int)response.StatusCode}."}", "unavailable")
        };
    }
}

/// <summary>How this host stands with Uncloud Backup, for whoever looks after it.</summary>
public sealed record BackupAccountStatus
{
    public bool Joined { get; init; }
    public string? Service { get; init; }
    public string? Household { get; init; }
    public string? Host { get; init; }
    public string? HostName { get; init; }
    public DateTimeOffset? JoinedAt { get; init; }
    /// <summary><c>ready</c>, or how setting the household's storage up stands: <c>setting_up</c> or <c>failing</c>.</summary>
    public string? Storage { get; init; }
    /// <summary>Which part of setting up it's at, until it's ready.</summary>
    public string? Step { get; init; }
    public string? Bucket { get; init; }
    /// <summary>When the household's recovery kit in use was made, or null if none has been.</summary>
    public DateTimeOffset? RecoveryKitMadeAt { get; init; }
    /// <summary>
    /// Whether backing up waits to be resumed: a host that opened a lost one's backup with its kit
    /// doesn't add to it until whoever looks after it has got back what they need.
    /// </summary>
    public bool Paused { get; init; }
    /// <summary>The plan the household pays for, as last heard, or null if it joined with an invite.</summary>
    public BackupPlan? Plan { get; init; }
    /// <summary>A payment somebody has started and not finished, or null.</summary>
    public PendingCheckout? Checkout { get; init; }
}

/// <summary>A payment that has been started here: what for, and where to go on with it.</summary>
public sealed record PendingCheckout(string Url, int Tb, string Billed, DateTimeOffset StartedAt);

/// <summary>How a payment stands, and whether this very asking is what let the host into a household.</summary>
public sealed record CheckoutAnswer(string State, bool JustJoined);

/// <summary>
/// What gets a household's backup back when the host is gone: the password the backup is encrypted
/// with, and the token the service takes in place of the lost host's credential. Shown once each
/// time one is made; making another retires it.
/// </summary>
public sealed record BackupKit(string Password, string Recovery, string Household, DateTimeOffset MadeAt);

/// <summary>A host that has just joined, and the password its backup will be encrypted with, in a kit if one could be made.</summary>
public sealed record BackupJoined(string Password, BackupKit? Kit, BackupAccountStatus Account);

/// <summary>
/// This host's place in Uncloud Backup. Joining with an invite gets it a credential the service
/// knows it by, and makes the password its backup is encrypted with, which only this host and
/// whoever looks after it ever hold. Once its household's storage is set up, it has where to back up
/// and a key of its own to get there. Every secret is sealed with host.key, as connector tokens are.
/// </summary>
public sealed class BackupAccount(
    ControlDatabase database, SecretProtector protector, BackupServiceClient service, ILogger<BackupAccount> logger,
    TimeProvider? time = null)
{
    internal const string Key = "backup_account";
    private const string JoiningKey = "backup_joining";
    private const string CheckoutKey = "backup_checkout";
    private const string CredentialContext = "backup:credential";
    private const string PasswordContext = "backup:password";
    private const string StorageContext = "backup:storage";
    private const string ClaimContext = "backup:claim";
    /// <summary>How lately Settings has to have asked about a payment for it to be left to it.</summary>
    private static readonly TimeSpan Watched = TimeSpan.FromMinutes(2);
    // Read out and typed from a recovery kit some day, so it leaves out what's easily misread (0 and
    // O, 1 and I), in groups of five: 30 characters from 32 is 150 bits.
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _changing = new(1, 1);
    // Let go when the host joins, or resumes backing up, so whatever is waiting on either goes on now.
    private readonly SemaphoreSlim _joined = new(0, 1);

    // When somebody with Settings open last asked about a payment.
    private DateTimeOffset _asked = DateTimeOffset.MinValue;

    public bool Joined => Load() is not null;

    /// <summary>Whether the plan, as last heard, stops anything new being backed up.</summary>
    public bool Stopped => Load()?.Plan?.Stopped == true;

    /// <summary>Where to back up, once the household's storage is set up; until then, null.</summary>
    public BackupTarget? Target
    {
        get
        {
            if (Load() is not { Storage: { } storage } saved) return null;
            var password = Open(saved.Password, PasswordContext);
            var secret = Open(storage.SecretAccessKey, StorageContext);
            if (password is null || secret is null) return null;
            return new BackupTarget($"s3:{storage.Endpoint.TrimEnd('/')}/{storage.Bucket}", password, storage.AccessKeyId, secret, storage.Region);
        }
    }

    public BackupAccountStatus Status => Load() is not { } saved
        ? new BackupAccountStatus { Checkout = Pending }
        : new BackupAccountStatus
        {
            Joined = true,
            Service = saved.Service,
            Household = saved.Household,
            Host = saved.Host,
            HostName = saved.HostName,
            JoinedAt = saved.JoinedAt,
            Storage = saved.Storage is not null ? "ready" : saved.SetupState ?? "setting_up",
            Step = saved.Storage is null ? saved.SetupStep : null,
            Bucket = saved.Storage?.Bucket,
            RecoveryKitMadeAt = saved.RecoveryMadeAt,
            Paused = saved.Paused,
            Plan = saved.Plan,
            Checkout = Pending
        };

    private PendingCheckout? Pending => LoadCheckout() is { } started
        ? new PendingCheckout(started.Url, started.Tb, started.Billed, started.StartedAt)
        : null;

    public bool Paused => Load()?.Paused == true;

    /// <summary>
    /// Joins Uncloud Backup with an invite, or the code a plan came with. The password in the answer is
    /// what the backup is encrypted with: shown to whoever is joining, once, to keep somewhere safe,
    /// since without it nobody can open the backup when this computer is gone.
    /// </summary>
    public async Task<BackupJoined> JoinAsync(string? invite, string? name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(invite))
            throw new LibraryException("Enter your code for Uncloud Backup.", "invalid_invite");
        await _changing.WaitAsync(cancellationToken);
        try
        {
            if (Joined) throw new LibraryException("This Uncloud has already joined Uncloud Backup.", "conflict");
            RefuseWhilePaying();
            var registration = await service.RegisterAsync(invite.Trim(), HostName(name), JoiningCredential(), cancellationToken);
            var password = JoinedHeld(registration);
            // The password goes in a kit with the household's recovery token, if one can be had now.
            // If not, joining has worked all the same, and a kit can be made later.
            BackupKit? kit = null;
            try { kit = await KitHeldAsync(cancellationToken); }
            catch (LibraryException error)
            {
                logger.LogWarning("Joined Uncloud Backup, but no recovery kit could be made yet: {Message}", error.Message);
            }
            return new BackupJoined(password, kit, Status);
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>A payment may have gone through without this host having heard, so nothing else is started over it.</summary>
    private void RefuseWhilePaying()
    {
        if (LoadCheckout() is not null)
            throw new LibraryException("There’s a payment waiting. Finish it or cancel it first.", "conflict");
    }

    private static string HostName(string? name)
    {
        var chosen = string.IsNullOrWhiteSpace(name) ? Environment.MachineName : name.Trim();
        return chosen[..Math.Min(chosen.Length, 100)];
    }

    /// <summary>
    /// The credential this host will join with, made and kept before it's ever sent. If the service
    /// lets the host in and the answer is lost, trying again sends the same one and gets the same
    /// place: a code that has been paid for isn't spent for nothing.
    /// </summary>
    private string JoiningCredential()
    {
        if (database.Setting(JoiningKey) is { } kept && Open(kept, CredentialContext) is { } credential) return credential;
        credential = NewSecret();
        database.SetSetting(JoiningKey, Seal(credential, CredentialContext));
        return credential;
    }

    private static string NewSecret() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>This host has been let in: what it was given is kept, and it makes the backup's password.</summary>
    private string JoinedHeld(BackupRegistration registration)
    {
        var password = NewPassword();
        // Kept before anything else can go wrong: the code is spent, and this credential is now the
        // only way back in.
        Save(new Saved(
            service.Service.ToString(), registration.HouseholdId, registration.HostId, registration.HostName,
            _time.GetUtcNow(), Seal(registration.Credential, CredentialContext), Seal(password, PasswordContext),
            null, "setting_up", null));
        database.RemoveSetting(JoiningKey);
        database.RemoveSetting(CheckoutKey);
        logger.LogInformation("Joined Uncloud Backup as host {Host} of household {Household}", registration.HostId, registration.HouseholdId);
        if (_joined.CurrentCount == 0) _joined.Release();
        return password;
    }

    /// <summary>
    /// Starts paying for a plan: for a new household, or for the one this host is in, if it joined with
    /// an invite or its plan ended. Answers with where to pay. Until that's settled there's one payment
    /// under way at a time, so nobody pays twice.
    /// </summary>
    public async Task<PendingCheckout> StartCheckoutAsync(int tb, string? billed, CancellationToken cancellationToken)
    {
        if (tb is < 1 or > 5 || billed is not ("month" or "year"))
            throw new LibraryException("Choose a size, and whether to pay monthly or yearly.", "invalid");
        await _changing.WaitAsync(cancellationToken);
        try
        {
            RefuseWhilePaying();
            var saved = Load();
            var claim = NewSecret();
            var checkout = await service.StartCheckoutAsync(
                tb, billed, claim, saved is null ? null : Credential(saved), cancellationToken);
            _asked = _time.GetUtcNow();
            database.SetSetting(CheckoutKey, JsonSerializer.Serialize(new SavedCheckout(
                Seal(claim, ClaimContext), checkout.Url, tb, billed, _asked, saved is not null)));
            return Pending!;
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>
    /// How the payment under way stands. Once it's paid, this host joins, or its household's plan is
    /// the new one, and nothing is under way any more. A recovery kit is shown once, and this is asked
    /// over and over by a page that may be gone before its answer comes, so no kit is made here:
    /// whoever hears that the host has just joined asks for one.
    /// </summary>
    public async Task<CheckoutAnswer> CheckCheckoutAsync(CancellationToken cancellationToken)
    {
        _asked = _time.GetUtcNow();
        await _changing.WaitAsync(cancellationToken);
        try { return await CheckCheckoutHeldAsync(cancellationToken); }
        finally { _changing.Release(); }
    }

    /// <summary>
    /// The same with nobody looking, for a payment made after Settings was closed. Settings then says
    /// there's no recovery kit yet, as it does of any host without one.
    /// </summary>
    public async Task CheckUnwatchedCheckoutAsync(CancellationToken cancellationToken)
    {
        if (LoadCheckout() is null || _time.GetUtcNow() - _asked < Watched) return;
        await _changing.WaitAsync(cancellationToken);
        try { await CheckCheckoutHeldAsync(cancellationToken); }
        catch (LibraryException error)
        {
            logger.LogWarning("Couldn't check on the payment for Uncloud Backup: {Message}", error.Message);
        }
        finally { _changing.Release(); }
    }

    private async Task<CheckoutAnswer> CheckCheckoutHeldAsync(CancellationToken cancellationToken)
    {
        // Settled since whoever is asking last looked.
        if (LoadCheckout() is not { } started) return new CheckoutAnswer(Joined ? "paid" : "expired", false);
        // It was for a new household and this host has one now. If this was paid too, the service emails its code.
        if (Joined && !started.Renewal)
        {
            database.RemoveSetting(CheckoutKey);
            return new CheckoutAnswer("paid", false);
        }
        if (Open(started.Claim, ClaimContext) is not { } claim)
        {
            database.RemoveSetting(CheckoutKey);
            throw new LibraryException("Uncloud’s host key can’t unlock that payment. If you paid, your code is on its way by email.", "host_key");
        }
        BackupClaim answer;
        try
        {
            answer = await service.ClaimAsync(claim, HostName(null), JoiningCredential(), cancellationToken);
        }
        catch (LibraryException error) when (error.Code is "no_checkout" or "already_claimed")
        {
            database.RemoveSetting(CheckoutKey);
            throw;
        }
        if (answer.Registration is { } registration)
        {
            JoinedHeld(registration);
            return new CheckoutAnswer("paid", true);
        }
        if (answer.State is not ("paid" or "expired" or "failed")) return new CheckoutAnswer(answer.State, false);
        database.RemoveSetting(CheckoutKey);
        if (answer.State == "paid")
        {
            await RefreshPlanHeldAsync(cancellationToken);
            // Backing up may have been waiting for this.
            if (_joined.CurrentCount == 0) _joined.Release();
        }
        return new CheckoutAnswer(answer.State, false);
    }

    /// <summary>Gives up on the payment under way. One that has gone through is refused, and stays to be checked on.</summary>
    public async Task CancelCheckoutAsync(CancellationToken cancellationToken)
    {
        await _changing.WaitAsync(cancellationToken);
        try
        {
            if (LoadCheckout() is not { } started) return;
            if (Open(started.Claim, ClaimContext) is { } claim)
            {
                try { await service.CancelCheckoutAsync(claim, cancellationToken); }
                catch (LibraryException error) when (error.Code == "no_checkout") { }
            }
            database.RemoveSetting(CheckoutKey);
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Asks the service about the household's plan, and keeps the answer.</summary>
    public async Task<BackupPlan?> RefreshPlanAsync(CancellationToken cancellationToken)
    {
        await _changing.WaitAsync(cancellationToken);
        try { return await RefreshPlanHeldAsync(cancellationToken); }
        finally { _changing.Release(); }
    }

    private async Task<BackupPlan?> RefreshPlanHeldAsync(CancellationToken cancellationToken)
    {
        if (Load() is not { } saved) return null;
        var plan = await service.PlanAsync(Credential(saved), cancellationToken);
        if (plan is { Full: null } && saved.Plan?.Full is { } lastKnown)
            plan = plan with { Full = lastKnown };
        Save(saved with { Plan = plan });
        return plan;
    }

    /// <summary>The address of Stripe's page for this household's plan, or its <c>card</c> or <c>size</c>.</summary>
    public Task<string> PortalAsync(string? open, CancellationToken cancellationToken) =>
        service.PortalAsync(Credential(Load() ?? throw NotJoined()), open, cancellationToken);

    private static LibraryException NotJoined() => new("This Uncloud hasn’t joined Uncloud Backup.", "not_configured");

    private string Credential(Saved saved) => Open(saved.Credential, CredentialContext) ?? throw new LibraryException(
        "Uncloud’s host key can’t unlock what it saved for Uncloud Backup. Restore host.key, or ask for a new invite.", "host_key");

    /// <summary>
    /// A new recovery kit: the backup's password, and a new recovery token in place of any before
    /// it, which stops working. Shown once; whoever looks after the host keeps it.
    /// </summary>
    public async Task<BackupKit> MakeKitAsync(CancellationToken cancellationToken)
    {
        await _changing.WaitAsync(cancellationToken);
        try { return await KitHeldAsync(cancellationToken); }
        finally { _changing.Release(); }
    }

    private async Task<BackupKit> KitHeldAsync(CancellationToken cancellationToken)
    {
        var saved = Load() ?? throw NotJoined();
        var credential = Open(saved.Credential, CredentialContext);
        var password = Open(saved.Password, PasswordContext);
        if (credential is null || password is null)
            throw new LibraryException(
                "Uncloud’s host key can’t unlock what it saved for Uncloud Backup. Restore host.key, or ask for a new invite.", "host_key");
        var (recovery, madeAt) = await service.IssueRecoveryAsync(credential, cancellationToken);
        Save(saved with { RecoveryMadeAt = madeAt });
        return new BackupKit(password, recovery, saved.Household, madeAt);
    }

    /// <summary>
    /// Takes a lost host's place in its household with the household's recovery kit, in two steps,
    /// so a mistyped password never costs the household the host it has. The token lets this host in
    /// provisionally, with a credential of its own; then, once the kit's password has opened the
    /// backup, it confirms, and only then are the household's other hosts revoked. If the password
    /// doesn't open it, this host withdraws instead, and the others are as they were. Backing up
    /// starts paused, so nothing this host has yet is added to the
    /// backup before what's needed from it has been got back. It counts as joined only once
    /// <paramref name="opens"/> has said the kit's password opens the backup. Anything short of that,
    /// whether storage that isn't handed over, a check that can't be made, no backup there to check
    /// against (wiped, or never made) or a password the backup doesn't take, and this host forgets it
    /// joined, so the kit can be given again: its token goes on working until a new kit replaces it.
    /// The account stays held until that check is done: asking for storage the moment a host joins
    /// would otherwise save it again after it had been forgotten.
    /// </summary>
    public async Task<BackupAccountStatus> RecoverAsync(
        string? recovery, string? password, string? name, Func<CancellationToken, Task<bool?>> opens, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(recovery))
            throw new LibraryException("Type in the recovery token from the household’s recovery kit.", "invalid_recovery");
        if (string.IsNullOrWhiteSpace(password))
            throw new LibraryException("Type in the backup password from the household’s recovery kit.", "invalid_recovery");
        await _changing.WaitAsync(cancellationToken);
        try
        {
            if (Joined) throw new LibraryException("This Uncloud has already joined Uncloud Backup.", "conflict");
            RefuseWhilePaying();
            var registration = await service.RecoverAsync(recovery.Trim(), HostName(name), cancellationToken);
            Save(new Saved(
                service.Service.ToString(), registration.HouseholdId, registration.HostId, registration.HostName,
                _time.GetUtcNow(), Seal(registration.Credential, CredentialContext), Seal(password.Trim(), PasswordContext),
                null, "setting_up", null, RecoveryMadeAt: registration.RecoveryMadeAt, Paused: true));
            logger.LogInformation("Took a lost host's place in household {Household} as host {Host}", registration.HouseholdId, registration.HostId);
            var accepted = false;
            try
            {
                // The household is set up already, so its storage is usually there at once.
                await RefreshStorageHeldAsync(cancellationToken);
                if (Target is null)
                    throw new LibraryException(
                        "Uncloud Backup couldn’t connect this Uncloud to the household’s storage, so the kit couldn’t be "
                        + "checked. Try again in a minute. The kit still works.", "unavailable");
                var opened = await opens(cancellationToken);
                if (opened is null)
                    throw new LibraryException(
                        "There’s no backup in this household’s storage to recover. If there should be, it may still be "
                        + "recoverable: email hello@uncloud.life. The kit still works.", "unavailable");
                if (opened == false)
                    throw new LibraryException(
                        "That password doesn’t open this household’s backup. Check it against the recovery kit, then try again.", "invalid_recovery");
                await service.ConfirmRecoveryAsync(registration.Credential, cancellationToken);
                accepted = true;
            }
            catch (Exception error)
            {
                if (!accepted)
                {
                    // Withdrawn, so the household's hosts stay as they were. If the service can't be
                    // reached to say so, it retires this one by itself within the hour. not_recovering
                    // means the confirm landed and its answer was lost: this host is the household's
                    // host, and forgetting it would throw away the only credential left.
                    try { await service.AbandonRecoveryAsync(registration.Credential, CancellationToken.None); }
                    catch (LibraryException withdraw) when (withdraw.Code == "not_recovering")
                    {
                        accepted = true;
                    }
                    catch (LibraryException withdraw)
                    {
                        logger.LogWarning("Couldn't withdraw from household {Household}: {Message}", registration.HouseholdId, withdraw.Message);
                    }
                }
                if (!accepted)
                {
                    ForgetHeld();
                    throw;
                }
                logger.LogWarning("Recovery confirm for household {Household} landed, but its answer didn't: {Message}",
                    registration.HouseholdId, error.Message);
            }
            // Only now is this host joined, so whatever is waiting to ask for its storage asks now.
            if (_joined.CurrentCount == 0) _joined.Release();
            return Status;
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Lets backing up go on: nightly again, and by hand.</summary>
    public void Resume()
    {
        _changing.Wait();
        try
        {
            if (Load() is not { } saved) return;
            var wake = saved.Paused;
            Save(saved with { Paused = false });
            // The nightly schedule picks up at once, not at its next look. Said while this is held,
            // as it is when the host joins: two resumes at once would otherwise both find the wait
            // unreleased, and the second would fail.
            if (wake && _joined.CurrentCount == 0) _joined.Release();
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Forgets this host's place in Uncloud Backup, as if it had never joined.</summary>
    public void Forget()
    {
        _changing.Wait();
        try { ForgetHeld(); }
        finally { _changing.Release(); }
    }

    private void ForgetHeld() => database.RemoveSetting(Key);

    /// <summary>
    /// Carries the place in Uncloud Backup kept in <paramref name="from"/> over to <paramref name="to"/>,
    /// each secret sealed again with the key <paramref name="to"/> is opened with. A host rebuilt from
    /// its backup keeps the place the host rebuilding it has, which the service knows, not the lost
    /// host's from the backup, which taking its place revoked; and it backs up again, nothing being
    /// left to get back first. Says whether there was a place to carry over that its key opened.
    /// </summary>
    public static bool CarryOver(ControlDatabase from, SecretProtector fromKey, ControlDatabase to, SecretProtector toKey)
    {
        Saved? saved = null;
        try { saved = from.Setting(Key) is { } text ? JsonSerializer.Deserialize<Saved>(text) : null; }
        catch (JsonException) { }
        string? Again(string sealedText, string context)
        {
            try
            {
                return fromKey.Open(Convert.FromBase64String(sealedText), context) is { } secret
                    ? Convert.ToBase64String(toKey.Seal(secret, context))
                    : null;
            }
            catch (FormatException) { return null; }
        }
        if (saved is null || Again(saved.Credential, CredentialContext) is not { } credential
            || Again(saved.Password, PasswordContext) is not { } password)
            return false;
        // A storage key that doesn't open is asked for again, as it is before there's ever been one.
        var storage = saved.Storage is { } kept && Again(kept.SecretAccessKey, StorageContext) is { } secretKey
            ? kept with { SecretAccessKey = secretKey }
            : null;
        to.SetSetting(Key, JsonSerializer.Serialize(saved with
        {
            Credential = credential, Password = password, Storage = storage,
            SetupState = storage is null ? "setting_up" : saved.SetupState, Paused = false
        }));
        return true;
    }

    /// <summary>
    /// Asks the service for this host's storage, once. When it's ready the answer carries a new key,
    /// kept in place of any before it, which then stops working.
    /// </summary>
    public async Task<StorageAnswer> RefreshStorageAsync(CancellationToken cancellationToken)
    {
        await _changing.WaitAsync(cancellationToken);
        try { return await RefreshStorageHeldAsync(cancellationToken); }
        finally { _changing.Release(); }
    }

    /// <summary>As <see cref="RefreshStorageAsync"/>, for a caller that already holds the change lock.</summary>
    private async Task<StorageAnswer> RefreshStorageHeldAsync(CancellationToken cancellationToken)
    {
        var saved = Load() ?? throw NotJoined();
        var credential = Credential(saved);
        var answer = await service.StorageAsync(credential, cancellationToken);
        Save(answer.Storage is { } storage
            ? saved with
            {
                Storage = new SavedStorage(storage.Endpoint, storage.Region, storage.Bucket, storage.AccessKeyId,
                    Seal(storage.SecretAccessKey, StorageContext), _time.GetUtcNow()),
                SetupState = null,
                SetupStep = null
            }
            : saved with { SetupState = answer.State, SetupStep = answer.Step });
        return answer;
    }

    /// <summary>
    /// Waits <paramref name="wait"/>, or less if the host joins or resumes backing up meanwhile. Says
    /// whether either happened.
    /// </summary>
    public Task<bool> NapAsync(TimeSpan wait, CancellationToken cancellationToken) =>
        _joined.WaitAsync(wait, cancellationToken);

    private static string NewPassword()
    {
        // 256 is a multiple of 32, so taking each byte modulo 32 favours no character.
        var characters = RandomNumberGenerator.GetBytes(30).Select(value => Alphabet[value % Alphabet.Length]).ToArray();
        return string.Join('-', characters.Chunk(5).Select(group => new string(group)));
    }

    private string Seal(string secret, string context) => Convert.ToBase64String(protector.Seal(secret, context));

    private string? Open(string sealedText, string context)
    {
        try { return protector.Open(Convert.FromBase64String(sealedText), context); }
        catch (FormatException) { return null; }
    }

    private Saved? Load()
    {
        var text = database.Setting(Key);
        if (text is null) return null;
        try { return JsonSerializer.Deserialize<Saved>(text); }
        catch (JsonException) { return null; }
    }

    private SavedCheckout? LoadCheckout()
    {
        if (database.Setting(CheckoutKey) is not { } text) return null;
        try { return JsonSerializer.Deserialize<SavedCheckout>(text); }
        catch (JsonException) { return null; }
    }

    private void Save(Saved saved) => database.SetSetting(Key, JsonSerializer.Serialize(saved));

    /// <summary>As kept in the host's settings. Every secret in it is sealed.</summary>
    private sealed record Saved(
        string Service, string Household, string Host, string HostName, DateTimeOffset JoinedAt,
        string Credential, string Password, SavedStorage? Storage, string? SetupState, string? SetupStep,
        DateTimeOffset? RecoveryMadeAt = null, bool Paused = false, BackupPlan? Plan = null);

    /// <summary>A payment under way. Its claim, which gets this host its household, is sealed.</summary>
    private sealed record SavedCheckout(string Claim, string Url, int Tb, string Billed, DateTimeOffset StartedAt, bool Renewal);

    private sealed record SavedStorage(
        string Endpoint, string Region, string Bucket, string AccessKeyId, string SecretAccessKey, DateTimeOffset IssuedAt);
}
