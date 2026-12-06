using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Vault;

namespace Homebase.Server;

/// <summary>One person's account in the vault, as People shows it.</summary>
/// <param name="Off">Passwords turned off for them: their account stays, turned off.</param>
/// <param name="Registered">Whether they've made the account yet; null while the vault isn't answering.</param>
/// <param name="Enabled">Whether it can be signed in to now; null while the vault isn't answering.</param>
public sealed record PersonVault(string Email, bool Off, bool? Registered, bool? Enabled);

/// <summary>Somebody in an organization who's waiting for it to hand them its key.</summary>
public sealed record WaitingMember(string Name, string Email);

/// <summary>An organization in the vault, the household's most likely, and who in it waits to be confirmed.</summary>
public sealed record VaultOrganization(string Id, string Name, int Members, IReadOnlyList<WaitingMember> Waiting);

/// <summary>Somebody with Passwords, for whoever sets up the household's organization to add.</summary>
/// <param name="Organizations">The ids of the organizations they've joined.</param>
public sealed record VaultMember(string Name, string Email, bool? Registered, IReadOnlyList<string> Organizations);

/// <summary>The household's organizations and who to add to them, for an administrator.</summary>
public sealed record VaultHousehold(IReadOnlyList<VaultOrganization> Organizations, IReadOnlyList<VaultMember> People);

/// <summary>What the Passwords page shows the person signed in.</summary>
/// <param name="On">Whether the vault is on for this Uncloud at all.</param>
/// <param name="Address">Where Bitwarden's apps reach it, while the tunnel carries it.</param>
/// <param name="Account">Their own account in it, if they have one.</param>
/// <param name="Admins">Who to ask for Passwords, for somebody who hasn't got it.</param>
/// <param name="Household">For an administrator: the organizations and who to add to them.</param>
public sealed record PasswordsPage(
    bool On, bool Running, string? Detail, string? Address, PersonVault? Account,
    IReadOnlyList<string> Admins, VaultHousehold? Household);

/// <summary>
/// Which person here each account in the vault is (docs/vault.md, People and accounts), and keeping
/// each account as its person is: on for somebody who has Passwords and can sign in here, off for
/// anybody else. Whatever happens to a person here happens to their vault.
///
/// Turning an account on or off goes through Vaultwarden, which may not be running when somebody's
/// changed here. So each change is first written down here (<see cref="VaultLinks"/>), and the vault
/// is made to match it: straight away if it's running, as soon as it starts if not, and every few
/// minutes besides, in case it was changed some other way.
/// </summary>
public sealed class VaultPeople(IVault vault, VaultLinks links, UserStore users, ILogger<VaultPeople> logger)
    : IHostedService, IDisposable
{
    internal static TimeSpan Every { get; set; } = TimeSpan.FromMinutes(10);

    // One change at a time, so making the vault match never races a change being made.
    private readonly SemaphoreSlim _changing = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();

    public Task StartAsync(CancellationToken cancellationToken)
    {
        vault.Started += OnStarted;
        // Already answering, it won't say so again until it starts again: catch up now rather than
        // in ten minutes, so nobody turned off here can sign in to Bitwarden meanwhile.
        if (vault.State.Running) OnStarted();
        _ = Task.Run(async () =>
        {
            while (!_stopping.IsCancellationRequested)
            {
                try { await Task.Delay(Every, _stopping.Token); }
                catch (OperationCanceledException) { return; }
                await CatchUpAsync();
            }
        });
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        vault.Started -= OnStarted;
        // The host may have let this go already, as it stops.
        try { _stopping.Cancel(); }
        catch (ObjectDisposedException) { }
        return Task.CompletedTask;
    }

    private void OnStarted() => _ = Task.Run(CatchUpAsync);

    /// <summary>Makes the vault match what's written down, saying nothing if it can't yet.</summary>
    internal async Task CatchUpAsync()
    {
        try
        {
            await _changing.WaitAsync(_stopping.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException) { return; }
        try { await MatchAsync(_stopping.Token); }
        catch (Exception error) when (error is LibraryException or HttpRequestException or OperationCanceledException)
        {
            logger.LogWarning(error, "Couldn't bring the vault's accounts into line with People yet");
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Each person's account, by their id, for People.</summary>
    public async Task<IReadOnlyDictionary<string, PersonVault>> DescribeAsync(CancellationToken cancellation = default)
    {
        var accounts = await AccountsIfRunning(cancellation);
        return links.List()
            .Where(link => link.UserId is not null)
            .ToDictionary(link => link.UserId!, link => Describe(link, accounts));
    }

    /// <summary>
    /// Who each account in the vault belongs to, for Settings: a person's name, or null for one
    /// that's nobody's. <paramref name="Formerly"/> marks an account whose person was deleted here.
    /// </summary>
    public IReadOnlyDictionary<string, (string? Person, bool Formerly)> Owners()
    {
        var names = users.List().ToDictionary(user => user.Id, user => user.DisplayName);
        return links.List().ToDictionary(
            link => link.VaultId,
            link => link.UserId is { } id && names.TryGetValue(id, out var name) ? ((string?)name, false) : (null, true));
    }

    /// <summary>The Passwords page, for <paramref name="me"/>.</summary>
    public async Task<PasswordsPage> PageAsync(UserAccount me, CancellationToken cancellation = default)
    {
        var state = vault.State;
        var admins = users.List().Where(user => user.IsAdmin && user.IsActive).Select(user => user.DisplayName).ToList();
        if (!state.Carried || !state.On)
            return new PasswordsPage(false, false, null, null, null, admins, null);
        var accounts = await AccountsIfRunning(cancellation);
        var all = links.List();
        var mine = all.FirstOrDefault(link => link.UserId == me.Id);
        return new PasswordsPage(
            true, state.Running, state.Detail, state.Address,
            mine is null ? null : Describe(mine, accounts),
            admins,
            me.IsAdmin && accounts is not null ? Household(accounts, all) : null);
    }

    private VaultHousehold Household(IReadOnlyList<VaultAccount> accounts, IReadOnlyList<VaultLink> all)
    {
        var people = users.List().ToDictionary(user => user.Id);
        var byVault = all.Where(link => link.UserId is not null && people.ContainsKey(link.UserId))
            .ToDictionary(link => link.VaultId, link => people[link.UserId!]);
        string NameOf(VaultAccount account) =>
            byVault.TryGetValue(account.Id, out var person) ? person.DisplayName : account.Email;

        var organizations = accounts
            .SelectMany(account => account.Memberships.Select(membership => (account, membership)))
            .GroupBy(pair => pair.membership.OrganizationId)
            .Select(group => new VaultOrganization(
                group.Key,
                group.First().membership.Name,
                group.Count(),
                group.Where(pair => !pair.membership.Confirmed)
                    .Select(pair => new WaitingMember(NameOf(pair.account), pair.account.Email))
                    .OrderBy(member => member.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList()))
            .OrderBy(organization => organization.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var byId = accounts.ToDictionary(account => account.Id);
        var members = all
            .Where(link => !link.IsOff && link.UserId is not null && people.TryGetValue(link.UserId, out var person) && person.IsActive)
            .Select(link =>
            {
                byId.TryGetValue(link.VaultId, out var account);
                return new VaultMember(
                    people[link.UserId!].DisplayName, link.Email, account?.Registered,
                    account?.Memberships.Select(membership => membership.OrganizationId).ToList() ?? []);
            })
            .OrderBy(member => member.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return new VaultHousehold(organizations, members);
    }

    /// <summary>
    /// Passwords on for somebody: an account in the vault at <paramref name="email"/>, made now if
    /// there isn't one, or theirs again if it was turned off. One already there at that address
    /// becomes theirs, unless it's somebody else's: an invitation from Settings, or the account of
    /// somebody deleted here, who may have been them.
    /// </summary>
    public async Task<PersonVault> TurnOnAsync(string userId, string? email, CancellationToken cancellation = default)
    {
        var person = users.Find(userId) ?? throw new LibraryException("There’s no such account.", "not_found");
        await _changing.WaitAsync(cancellation);
        try
        {
            var theirs = links.ForUser(userId);
            var remembered = theirs?.Email;
            // An account gone from the vault since (deleted on its own admin page, or a vault restored
            // from before it) is followed or forgotten first, so it's invited again rather than
            // turned on in name only.
            if (theirs is not null && vault.State.Running)
            {
                await MatchAsync(cancellation);
                theirs = links.ForUser(userId);
            }
            email = email?.Trim();
            if (theirs is null && string.IsNullOrEmpty(email)) email = remembered;
            if (theirs is not null)
            {
                if (!string.IsNullOrEmpty(email) && !string.Equals(email, theirs.Email, StringComparison.OrdinalIgnoreCase))
                    throw new LibraryException(
                        $"{person.DisplayName}’s vault is at {theirs.Email}. To use another address, delete that vault first.",
                        "exists");
                links.SetOff(userId, false);
            }
            else
            {
                if (string.IsNullOrEmpty(email) || !VaultAdmin.LooksLikeAnAddress(email))
                    throw new LibraryException(
                        "That doesn't look like an email address. Bitwarden's apps use it to sign in, but nothing is sent to it.",
                        "invalid_email");
                var admin = await vault.AdminAsync(cancellation);
                var there = (await admin.Accounts(cancellation)).FirstOrDefault(account =>
                    string.Equals(account.Email, email, StringComparison.OrdinalIgnoreCase));
                if (there is not null)
                {
                    if (links.ForVault(there.Id) is { UserId: { } other } && other != userId)
                        throw new LibraryException(
                            $"{there.Email} already belongs to {users.Find(other)?.DisplayName ?? "somebody else"} in the vault.", "exists");
                    links.Link(there.Id, userId, there.Email);
                }
                else
                {
                    var made = await admin.Invite(email, cancellation);
                    links.Link(made.Id, userId, made.Email);
                }
            }
            await MatchIfRunningAsync(cancellation);
            var now = links.ForUser(userId) ?? throw new LibraryException(
                $"The vault no longer has {person.DisplayName}’s account. Turn Passwords on for them again.", "conflict");
            var described = Describe(now, await AccountsIfRunning(cancellation));
            // Last, because it may start the vault again: whatever this needed it for is done.
            vault.OrganizationCreatorsChanged();
            return described;
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>
    /// Passwords off for somebody: their account is turned off, which signs them out of every
    /// Bitwarden app, and everything in it stays for when it's turned on again.
    /// </summary>
    public async Task<PersonVault?> TurnOffAsync(string userId, CancellationToken cancellation = default)
    {
        if (users.Find(userId) is null) throw new LibraryException("There’s no such account.", "not_found");
        await _changing.WaitAsync(cancellation);
        try
        {
            if (links.ForUser(userId) is null) return null;
            links.SetOff(userId, true);
            await MatchIfRunningAsync(cancellation);
            // Bringing the vault into line can find their account gone from it, and forget it: then
            // there's nothing left to turn off, or to say.
            var described = links.ForUser(userId) is { } theirs
                ? Describe(theirs, await AccountsIfRunning(cancellation))
                : null;
            vault.OrganizationCreatorsChanged();
            return described;
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>
    /// Deletes somebody's vault and everything in it. Only for one turned off, and only once an
    /// administrator has said so twice; the vault has to be running to do it.
    /// </summary>
    public async Task DeleteAsync(string userId, CancellationToken cancellation = default)
    {
        var person = users.Find(userId) ?? throw new LibraryException("There’s no such account.", "not_found");
        await _changing.WaitAsync(cancellation);
        try
        {
            var theirs = links.ForUser(userId) ?? throw new LibraryException(
                $"{person.DisplayName} has no vault to delete.", "not_found");
            if (!theirs.IsOff)
                throw new LibraryException($"Turn Passwords off for {person.DisplayName} first.", "conflict");
            await Erase(theirs, cancellation);
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>
    /// Deleting <paramref name="userId"/> along with their vault needs the vault to be answering.
    /// Said before their computers are taken off Syncthing, so a refusal leaves those as they are.
    /// Somebody with no vault can be deleted either way.
    /// </summary>
    public async Task EnsureVaultDeletableAsync(string userId, CancellationToken cancellation = default)
    {
        if (links.ForUser(userId) is not { } theirs) return;
        var accounts = await (await vault.AdminAsync(cancellation)).Accounts(cancellation);
        RequireNotLastOwner(theirs.VaultId, accounts, users.Find(userId)?.DisplayName ?? theirs.Email);
    }

    /// <summary>
    /// Vaultwarden won't delete the last confirmed owner of an organization, which would leave it
    /// with nobody who can run it. Said before anything is changed, with what to do instead.
    /// </summary>
    private static void RequireNotLastOwner(string vaultId, IReadOnlyList<VaultAccount> accounts, string name)
    {
        if (accounts.FirstOrDefault(account => account.Id == vaultId) is not { } account) return;
        foreach (var owned in account.Memberships.Where(membership => membership.Owns && membership.Confirmed))
        {
            var owners = accounts.Count(other => other.Memberships.Any(membership =>
                membership.OrganizationId == owned.OrganizationId && membership.Owns && membership.Confirmed));
            if (owners <= 1)
                throw new LibraryException(
                    $"{name} is the only owner of {owned.Name} in the vault, so their vault can’t be deleted. "
                    + "Make somebody else an owner in the web vault first.", "conflict");
        }
    }

    /// <summary>
    /// Before somebody's deleted here: their vault goes with them if an administrator said so, and
    /// otherwise stays, turned off, as nobody's, for an administrator to delete or give back later.
    /// </summary>
    public async Task LeavingAsync(string userId, bool deleteVault, CancellationToken cancellation = default)
    {
        await _changing.WaitAsync(cancellation);
        try
        {
            if (links.ForUser(userId) is not { } theirs) return;
            if (deleteVault)
            {
                await Erase(theirs, cancellation);
                return;
            }
            links.SetOff(userId, true);
            // Off now if the vault can be reached; if not, it's turned off as soon as it starts,
            // because its row is kept with nobody's name on it.
            try { await MatchIfRunningAsync(cancellation); }
            catch (LibraryException error) { logger.LogWarning(error, "Couldn't turn off the vault of somebody being deleted yet"); }
            vault.OrganizationCreatorsChanged();
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Somebody here was turned off or on, or became or stopped being an administrator.</summary>
    public async Task ChangedAsync(CancellationToken cancellation = default)
    {
        await _changing.WaitAsync(cancellation);
        try
        {
            try { await MatchIfRunningAsync(cancellation); }
            catch (LibraryException error) { logger.LogWarning(error, "Couldn't bring the vault into line with People yet"); }
            vault.OrganizationCreatorsChanged();
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>
    /// From Settings: an account that isn't anybody's here turned on. One that was somebody's who
    /// was deleted stops being kept off for them. A person's own is turned on from People.
    /// </summary>
    public async Task EnableUnownedAsync(string vaultId, CancellationToken cancellation = default)
    {
        await _changing.WaitAsync(cancellation);
        try
        {
            RequireUnowned(vaultId, "turned on");
            await (await vault.AdminAsync(cancellation)).Enable(vaultId, cancellation);
            links.Forget(vaultId);
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>
    /// From Settings: an account that isn't anybody's here turned off, such as one turned on from
    /// here before: the undo on the same screen. It can be turned on again, or deleted.
    /// </summary>
    public async Task DisableUnownedAsync(string vaultId, CancellationToken cancellation = default)
    {
        await _changing.WaitAsync(cancellation);
        try
        {
            RequireUnowned(vaultId, "turned off");
            await (await vault.AdminAsync(cancellation)).Disable(vaultId, cancellation);
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>From Settings: an invitation that isn't anybody's here taken back.</summary>
    public async Task WithdrawUnownedAsync(string vaultId, CancellationToken cancellation = default)
    {
        await _changing.WaitAsync(cancellation);
        try
        {
            RequireUnowned(vaultId, "taken back");
            await (await vault.AdminAsync(cancellation)).Withdraw(vaultId, cancellation);
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>From Settings: an account that isn't anybody's here, turned off, deleted.</summary>
    public async Task DeleteUnownedAsync(string vaultId, CancellationToken cancellation = default)
    {
        await _changing.WaitAsync(cancellation);
        try
        {
            RequireUnowned(vaultId, "deleted");
            var admin = await vault.AdminAsync(cancellation);
            var account = (await admin.Accounts(cancellation)).FirstOrDefault(account => account.Id == vaultId)
                ?? throw new LibraryException("There's no such account.", "not_found");
            if (account.Enabled)
                throw new LibraryException($"Turn {account.Email} off before deleting it.", "conflict");
            RequireNotLastOwner(vaultId, await admin.Accounts(cancellation), account.Email);
            await admin.Delete(vaultId, cancellation);
            links.Forget(vaultId);
        }
        finally
        {
            _changing.Release();
        }
    }

    private void RequireUnowned(string vaultId, string what)
    {
        if (links.ForVault(vaultId) is { UserId: { } owner } && users.Find(owner) is { } person)
            throw new LibraryException(
                $"That account belongs to {person.DisplayName}, so it can only be {what} from People.", "conflict");
    }

    private async Task Erase(VaultLink theirs, CancellationToken cancellation)
    {
        var admin = await vault.AdminAsync(cancellation);
        RequireNotLastOwner(theirs.VaultId, await admin.Accounts(cancellation),
            theirs.UserId is { } userId && users.Find(userId) is { } person ? person.DisplayName : theirs.Email);
        var gone = new List<string> { theirs.VaultId };
        try { await admin.Delete(theirs.VaultId, cancellation); }
        catch (LibraryException error) when (error.Code == "not_found")
        {
            // Gone from the vault (deleted on its own admin page, or a vault restored from before
            // this id). One made again at the same address, that nobody else has, is still theirs.
            var same = (await admin.Accounts(cancellation)).FirstOrDefault(account =>
                string.Equals(account.Email, theirs.Email, StringComparison.OrdinalIgnoreCase));
            var owner = same is null ? null : links.ForVault(same.Id)?.UserId;
            if (same is not null && (owner is null || owner == theirs.UserId))
            {
                await admin.Delete(same.Id, cancellation);
                gone.Add(same.Id);
            }
            else if (same is not null)
                logger.LogWarning("Not deleting {Email}: that account belongs to somebody else", theirs.Email);
        }
        foreach (var id in gone.Distinct()) links.Forget(id);
        vault.OrganizationCreatorsChanged();
    }

    private async Task MatchIfRunningAsync(CancellationToken cancellation)
    {
        if (vault.State.Running) await MatchAsync(cancellation);
    }

    /// <summary>
    /// Each account somebody here has, on or off as it should be. An account gone from the vault
    /// (deleted on Vaultwarden's own admin page, or a vault restored from before it was made) is
    /// followed to another at the same address, if there is one nobody else has, and otherwise
    /// forgotten. Accounts that are nobody's here are left as they are.
    /// </summary>
    private async Task MatchAsync(CancellationToken cancellation)
    {
        var admin = vault.Admin;
        var accounts = await admin.Accounts(cancellation);
        var byId = accounts.ToDictionary(account => account.Id);
        var people = users.List().ToDictionary(user => user.Id);
        var readdressed = false;
        foreach (var link in links.List())
        {
            if (!byId.TryGetValue(link.VaultId, out var account))
            {
                links.Forget(link.VaultId);
                var same = accounts.FirstOrDefault(other =>
                    string.Equals(other.Email, link.Email, StringComparison.OrdinalIgnoreCase)
                    && links.ForVault(other.Id) is null);
                if (same is null || link.UserId is null)
                {
                    logger.LogWarning("The vault no longer has {Email}'s account", link.Email);
                    continue;
                }
                links.Link(same.Id, link.UserId, same.Email);
                if (link.IsOff) links.SetOff(link.UserId, true);
                account = same;
            }
            // Somebody can change the address they sign in with in the web vault. It's theirs that's
            // shown, that the household's organization invites, and that may make one.
            if (!string.Equals(account.Email, link.Email, StringComparison.Ordinal))
            {
                links.SetEmail(account.Id, account.Email);
                readdressed = true;
                logger.LogInformation("{Old} signs in to the vault as {New} now", link.Email, account.Email);
            }
            var wanted = !link.IsOff && link.UserId is { } id && people.TryGetValue(id, out var person) && person.IsActive;
            if (account.Enabled == wanted) continue;
            if (wanted) await admin.Enable(account.Id, cancellation);
            else await admin.Disable(account.Id, cancellation);
            logger.LogInformation("Turned {Email}'s account in the vault {How}", account.Email, wanted ? "on" : "off");
        }
        // Last, because it may start the vault again.
        if (readdressed) vault.OrganizationCreatorsChanged();
    }

    private async Task<IReadOnlyList<VaultAccount>?> AccountsIfRunning(CancellationToken cancellation)
    {
        if (!vault.State.Running) return null;
        try { return await vault.Admin.Accounts(cancellation); }
        catch (LibraryException error)
        {
            logger.LogDebug(error, "The vault didn't say who has an account");
            return null;
        }
    }

    private static PersonVault Describe(VaultLink link, IReadOnlyList<VaultAccount>? accounts)
    {
        var account = accounts?.FirstOrDefault(account => account.Id == link.VaultId);
        return new PersonVault(link.Email, link.IsOff, account?.Registered, account?.Enabled);
    }

    // Registered as itself and as a hosted service, so it's let go of twice.
    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _stopping.Cancel();
        _changing.Dispose();
        _stopping.Dispose();
    }
}
