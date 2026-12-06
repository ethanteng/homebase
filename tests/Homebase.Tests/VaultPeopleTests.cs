using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core.Accounts;
using Homebase.Core.Sync;
using Homebase.Core.Vault;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// Passwords under People (docs/vault.md, People and accounts): which person each account in the
/// vault is, and each account kept as its person is, through the endpoints People, Settings and the
/// Passwords page use. A stand-in answers for Vaultwarden's admin API.
/// </summary>
public sealed class VaultPeopleTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("homebase-vault-people-").FullName;
    private readonly FakeVault _fake = new();
    private readonly StandInVault _vault;
    private readonly TestHost _app;

    public VaultPeopleTests()
    {
        _vault = new StandInVault(_fake);
        _app = new TestHost(Path.Combine(_root, "config"), vault: _vault);
    }

    public void Dispose()
    {
        _app.Dispose();
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public async Task Passwords_for_somebody_invites_their_address_and_it_is_theirs()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        var id = await IdOf(admin, "bo");

        var on = await admin.PutAsJsonAsync($"/api/users/{id}/vault", new { on = true, email = " Bo@Example.com " });
        on.EnsureSuccessStatusCode();

        // Vaultwarden keeps the address in lower case, and that's the one shown.
        var invited = _fake.Named("bo@example.com");
        Assert.Equal(1, invited.Status);
        var vault = await VaultOf(admin, "bo");
        Assert.Equal("bo@example.com", vault.GetProperty("email").GetString());
        Assert.False(vault.GetProperty("off").GetBoolean());
        Assert.False(vault.GetProperty("registered").GetBoolean());
        Assert.True(vault.GetProperty("enabled").GetBoolean());

        // Settings says whose it is.
        var account = Assert.Single((await admin.GetFromJsonAsync<JsonElement>("/api/host/vault")).GetProperty("accounts").EnumerateArray());
        Assert.Equal("bo", account.GetProperty("person").GetString());

        // And Bo's Passwords page has it.
        var page = await bo.GetFromJsonAsync<JsonElement>("/api/vault");
        Assert.True(page.GetProperty("on").GetBoolean());
        Assert.Equal("https://home.tail9f3a.ts.net:8443", page.GetProperty("address").GetString());
        Assert.Equal("bo@example.com", page.GetProperty("account").GetProperty("email").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("household").ValueKind);
    }

    [Fact]
    public async Task Giving_people_Passwords_one_after_another_waits_out_the_vault_starting_again()
    {
        // The first administrator given Passwords may make the household's organization, which
        // Vaultwarden learns only as it starts: so it starts again, just as the next person is given it.
        var fake = new FakeVault();
        var vault = new StandInVault(fake) { RestartsForOrganizationCreators = true };
        using var app = new TestHost(Path.Combine(_root, "restarting"), vault: vault);
        using var admin = await app.SignUpAsync();
        using var bo = await app.AddUserAsync(admin, "bo");

        var mine = await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "owner")}/vault", new { on = true, email = "owner@example.com" });
        mine.EnsureSuccessStatusCode();
        // What was asked for was done before the vault started again, so it's all there to say.
        Assert.True((await mine.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("enabled").GetBoolean());
        Assert.False(vault.Running);

        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}/vault", new { on = true, email = "bo@example.com" }))
            .EnsureSuccessStatusCode();
        Assert.Equal(["owner@example.com", "bo@example.com"], fake.Users.Select(user => user.Email));
    }

    [Fact]
    public async Task Only_an_administrator_gives_anybody_Passwords()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        var id = await IdOf(admin, "bo");

        Assert.Equal(HttpStatusCode.Forbidden,
            (await bo.PutAsJsonAsync($"/api/users/{id}/vault", new { on = true, email = "bo@example.com" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bo.DeleteAsync($"/api/users/{id}/vault")).StatusCode);
        Assert.Empty(_fake.Users);
    }

    [Fact]
    public async Task An_address_already_in_the_vault_becomes_theirs_unless_it_is_somebody_else_s()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        using var cy = await _app.AddUserAsync(admin, "cy");
        // Invited from Settings before People could, and made since.
        var before = _fake.Registered("bo@example.com");

        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}/vault", new { on = true, email = "bo@example.com" }))
            .EnsureSuccessStatusCode();
        Assert.Single(_fake.Users);
        Assert.True((await VaultOf(admin, "bo")).GetProperty("registered").GetBoolean());

        var taken = await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "cy")}/vault", new { on = true, email = "BO@example.com" });
        Assert.Equal(HttpStatusCode.BadRequest, taken.StatusCode);
        Assert.Contains("already belongs to bo", await taken.Content.ReadAsStringAsync());
        Assert.Equal(before.Id, Assert.Single(_fake.Users).Id);
    }

    [Fact]
    public async Task Off_keeps_their_vault_signed_out_and_on_again_gives_it_back()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        var id = await IdOf(admin, "bo");
        (await admin.PutAsJsonAsync($"/api/users/{id}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        var theirs = _fake.Named("bo@example.com");
        theirs.Status = 0;

        (await admin.PutAsJsonAsync($"/api/users/{id}/vault", new { on = false })).EnsureSuccessStatusCode();
        Assert.False(theirs.Enabled);
        var off = await VaultOf(admin, "bo");
        Assert.True(off.GetProperty("off").GetBoolean());
        // Off for them, the Passwords page has nothing to say to Bo but who to ask.
        var page = await bo.GetFromJsonAsync<JsonElement>("/api/vault");
        Assert.True(page.GetProperty("account").GetProperty("off").GetBoolean());

        // Another address isn't how it's given back.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync($"/api/users/{id}/vault", new { on = true, email = "robert@example.com" })).StatusCode);
        (await admin.PutAsJsonAsync($"/api/users/{id}/vault", new { on = true })).EnsureSuccessStatusCode();
        Assert.True(theirs.Enabled);
        Assert.Same(theirs, Assert.Single(_fake.Users));
    }

    [Fact]
    public async Task A_vault_is_deleted_only_once_it_is_off()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        var id = await IdOf(admin, "bo");
        (await admin.PutAsJsonAsync($"/api/users/{id}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/users/{id}/vault")).StatusCode);
        Assert.Single(_fake.Users);

        (await admin.PutAsJsonAsync($"/api/users/{id}/vault", new { on = false })).EnsureSuccessStatusCode();
        (await admin.DeleteAsync($"/api/users/{id}/vault")).EnsureSuccessStatusCode();
        Assert.Empty(_fake.Users);
        Assert.Equal(JsonValueKind.Null, (await PersonOf(admin, "bo")).GetProperty("vault").ValueKind);
    }

    [Fact]
    public async Task Somebody_who_can_t_sign_in_here_can_t_sign_in_to_their_vault()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        var id = await IdOf(admin, "bo");
        (await admin.PutAsJsonAsync($"/api/users/{id}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        var theirs = _fake.Named("bo@example.com");

        (await admin.PatchAsJsonAsync($"/api/users/{id}", new { disabled = true })).EnsureSuccessStatusCode();
        Assert.False(theirs.Enabled);
        // Still theirs, and still on for them, for when they can sign in again.
        Assert.False((await VaultOf(admin, "bo")).GetProperty("off").GetBoolean());

        (await admin.PatchAsJsonAsync($"/api/users/{id}", new { disabled = false })).EnsureSuccessStatusCode();
        Assert.True(theirs.Enabled);
    }

    [Fact]
    public async Task What_changes_while_the_vault_is_down_happens_to_it_when_it_starts()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        var id = await IdOf(admin, "bo");
        (await admin.PutAsJsonAsync($"/api/users/{id}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        var theirs = _fake.Named("bo@example.com");

        _vault.Running = false;
        (await admin.PatchAsJsonAsync($"/api/users/{id}", new { disabled = true })).EnsureSuccessStatusCode();
        Assert.True(theirs.Enabled);
        // People still says whose it is, without what only the vault knows.
        var vault = await VaultOf(admin, "bo");
        Assert.Equal(JsonValueKind.Null, vault.GetProperty("enabled").ValueKind);

        _vault.Start();
        await Until(() => !theirs.Enabled);
    }

    [Fact]
    public async Task A_person_deleted_here_leaves_their_vault_off_and_nobody_s_unless_it_goes_too()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        using var cy = await _app.AddUserAsync(admin, "cy");
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "cy")}/vault", new { on = true, email = "cy@example.com" })).EnsureSuccessStatusCode();
        var bos = _fake.Named("bo@example.com");

        (await admin.DeleteAsync($"/api/users/{await IdOf(admin, "bo")}")).EnsureSuccessStatusCode();
        Assert.False(bos.Enabled);
        var account = (await admin.GetFromJsonAsync<JsonElement>("/api/host/vault")).GetProperty("accounts")
            .EnumerateArray().Single(account => account.GetProperty("email").GetString() == "bo@example.com");
        Assert.Equal(JsonValueKind.Null, account.GetProperty("person").ValueKind);
        Assert.True(account.GetProperty("formerly").GetBoolean());

        // Kept off, however often the vault is brought into line.
        _vault.Start();
        await Task.Delay(200);
        Assert.False(bos.Enabled);

        (await admin.DeleteAsync($"/api/users/{await IdOf(admin, "cy")}?vault=delete")).EnsureSuccessStatusCode();
        Assert.DoesNotContain(_fake.Users, user => user.Email == "cy@example.com");

        // From Settings, the one left can be deleted, being off and nobody's.
        (await admin.DeleteAsync($"/api/host/vault/accounts/{bos.Id}")).EnsureSuccessStatusCode();
        Assert.Empty(_fake.Users);
    }

    [Fact]
    public async Task Settings_turns_on_only_an_account_that_is_nobody_s_and_stops_keeping_it_off()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        using var cy = await _app.AddUserAsync(admin, "cy");
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "cy")}/vault", new { on = true, email = "cy@example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}/vault", new { on = false })).EnsureSuccessStatusCode();
        var bos = _fake.Named("bo@example.com");

        var refused = await admin.PostAsync($"/api/host/vault/accounts/{bos.Id}/enable", null);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("from People", await refused.Content.ReadAsStringAsync());
        Assert.False(bos.Enabled);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/host/vault/accounts/{bos.Id}")).StatusCode);

        var cys = _fake.Named("cy@example.com");
        (await admin.DeleteAsync($"/api/users/{await IdOf(admin, "cy")}")).EnsureSuccessStatusCode();
        (await admin.PostAsync($"/api/host/vault/accounts/{cys.Id}/enable", null)).EnsureSuccessStatusCode();
        Assert.True(cys.Enabled);
        _vault.Start();
        await Task.Delay(200);
        Assert.True(cys.Enabled);
    }

    [Fact]
    public async Task Only_administrators_with_Passwords_may_make_the_household_s_organization()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        using var di = await _app.AddUserAsync(admin, "di", isAdmin: true);
        var links = new VaultLinks(new ControlDatabase(Path.Combine(_root, "config")));
        Assert.Equal("none", links.OrganizationCreators());

        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        Assert.Equal("none", links.OrganizationCreators());
        var told = _vault.OrganizationCreatorChanges;
        Assert.True(told > 0);

        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "di")}/vault", new { on = true, email = "Di@Example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "owner")}/vault", new { on = true, email = "owner@example.com" })).EnsureSuccessStatusCode();
        Assert.Equal("di@example.com,owner@example.com", links.OrganizationCreators());

        // Stepping down, being turned off and having Passwords turned off each take somebody off it.
        (await admin.PatchAsJsonAsync($"/api/users/{await IdOf(admin, "di")}", new { isAdmin = false })).EnsureSuccessStatusCode();
        Assert.Equal("owner@example.com", links.OrganizationCreators());
        (await admin.PatchAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}", new { isAdmin = true })).EnsureSuccessStatusCode();
        (await admin.PatchAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}", new { disabled = true })).EnsureSuccessStatusCode();
        Assert.Equal("owner@example.com", links.OrganizationCreators());
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "owner")}/vault", new { on = false })).EnsureSuccessStatusCode();
        Assert.Equal("none", links.OrganizationCreators());
        Assert.True(_vault.OrganizationCreatorChanges > told);
    }

    [Fact]
    public async Task An_administrator_s_Passwords_page_shows_who_waits_to_be_confirmed()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        using var cy = await _app.AddUserAsync(admin, "cy");
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "owner")}/vault", new { on = true, email = "owner@example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        // The household's organization: its owner, Bo waiting to be confirmed, and Cy, who hasn't
        // got Passwords, nowhere in it.
        _fake.Named("owner@example.com").Organizations.Add(("org", "The Tengs", 2, 0));
        _fake.Named("bo@example.com").Organizations.Add(("org", "The Tengs", 1, 2));

        var household = (await admin.GetFromJsonAsync<JsonElement>("/api/vault")).GetProperty("household");
        var organization = Assert.Single(household.GetProperty("organizations").EnumerateArray());
        Assert.Equal("The Tengs", organization.GetProperty("name").GetString());
        Assert.Equal(2, organization.GetProperty("members").GetInt32());
        var waiting = Assert.Single(organization.GetProperty("waiting").EnumerateArray());
        Assert.Equal("bo", waiting.GetProperty("name").GetString());
        Assert.Equal(["bo", "owner"], household.GetProperty("people").EnumerateArray().Select(person => person.GetProperty("name").GetString()));

        // Nobody else sees the household's, and somebody without Passwords sees only who to ask.
        Assert.Equal(JsonValueKind.Null, (await bo.GetFromJsonAsync<JsonElement>("/api/vault")).GetProperty("household").ValueKind);
        var theirs = await cy.GetFromJsonAsync<JsonElement>("/api/vault");
        Assert.Equal(JsonValueKind.Null, theirs.GetProperty("account").ValueKind);
        Assert.Equal(["owner"], theirs.GetProperty("admins").EnumerateArray().Select(name => name.GetString()));
    }

    [Fact]
    public async Task Deleting_a_vault_follows_an_account_made_again_at_the_same_address()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        using var cy = await _app.AddUserAsync(admin, "cy");
        var boId = await IdOf(admin, "bo");
        (await admin.PutAsJsonAsync($"/api/users/{boId}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{boId}/vault", new { on = false })).EnsureSuccessStatusCode();

        // Deleted on Vaultwarden's own admin page and made again there, before catch-up has followed it.
        _fake.Users.Clear();
        var again = _fake.Registered("bo@example.com");
        (await admin.DeleteAsync($"/api/users/{boId}/vault")).EnsureSuccessStatusCode();
        Assert.DoesNotContain(_fake.Users, user => user.Id == again.Id);
        Assert.Equal(JsonValueKind.Null, (await PersonOf(admin, "bo")).GetProperty("vault").ValueKind);

        // The same address already given to somebody else is theirs, and isn't deleted with Bo.
        // Linked directly, so catch-up doesn't follow Bo's vanished id onto Cy's account first.
        (await admin.PutAsJsonAsync($"/api/users/{boId}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{boId}/vault", new { on = false })).EnsureSuccessStatusCode();
        _fake.Users.Clear();
        var cys = _fake.Registered("bo@example.com");
        new VaultLinks(new ControlDatabase(Path.Combine(_root, "config"))).Link(cys.Id, await IdOf(admin, "cy"), cys.Email);
        (await admin.DeleteAsync($"/api/users/{boId}/vault")).EnsureSuccessStatusCode();
        Assert.Equal(cys.Id, Assert.Single(_fake.Users).Id);
        Assert.Equal("bo@example.com", (await PersonOf(admin, "cy")).GetProperty("vault").GetProperty("email").GetString());
        Assert.Equal(JsonValueKind.Null, (await PersonOf(admin, "bo")).GetProperty("vault").ValueKind);
    }

    [Fact]
    public async Task Deleting_somebody_leaves_their_vault_when_the_delete_cannot_finish()
    {
        var syncthing = new FakeSyncthing { Down = "Syncthing isn’t running." };
        var fake = new FakeVault();
        var vault = new StandInVault(fake);
        using var app = new TestHost(Path.Combine(_root, "sync-down"), syncthing: syncthing, vault: vault);
        using var admin = await app.SignUpAsync();
        using var bo = await app.AddUserAsync(admin, "bo");
        var id = await IdOf(admin, "bo");
        (await admin.PutAsJsonAsync($"/api/users/{id}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        // A computer of theirs is what makes the delete wait on Syncthing.
        Assert.True(app.Services.GetRequiredService<SyncOwnership>().ClaimDevice(id, FakeSyncthing.Self, "Laptop"));

        var deleted = await admin.DeleteAsync($"/api/users/{id}?vault=delete");
        Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
        Assert.True(fake.Named("bo@example.com").Enabled);
        var kept = (await PersonOf(admin, "bo")).GetProperty("vault");
        Assert.Equal("bo@example.com", kept.GetProperty("email").GetString());
        Assert.False(kept.GetProperty("off").GetBoolean());
    }

    [Fact]
    public async Task An_account_gone_from_the_vault_is_followed_to_its_address_or_forgotten()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        using var cy = await _app.AddUserAsync(admin, "cy");
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "cy")}/vault", new { on = true, email = "cy@example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}/vault", new { on = false })).EnsureSuccessStatusCode();

        // Deleted on Vaultwarden's own admin page, and Bo's made again there, turned on.
        _fake.Users.Clear();
        var again = _fake.Registered("bo@example.com");
        _vault.Start();
        await Until(() => !again.Enabled);

        Assert.True((await VaultOf(admin, "bo")).GetProperty("off").GetBoolean());
        Assert.Equal(JsonValueKind.Null, (await PersonOf(admin, "cy")).GetProperty("vault").ValueKind);
    }

    [Fact]
    public async Task An_address_changed_in_the_web_vault_is_the_one_shown_and_allowed_to_make_the_organization()
    {
        using var admin = await _app.SignUpAsync();
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "owner")}/vault", new { on = true, email = "owner@example.com" })).EnsureSuccessStatusCode();
        var links = new VaultLinks(new ControlDatabase(Path.Combine(_root, "config")));
        Assert.Equal("owner@example.com", links.OrganizationCreators());
        var told = _vault.OrganizationCreatorChanges;

        _fake.Named("owner@example.com").Email = "ethan@example.com";
        _vault.Start();
        await Until(() => links.OrganizationCreators() == "ethan@example.com");

        Assert.Equal("ethan@example.com", (await VaultOf(admin, "owner")).GetProperty("email").GetString());
        await Until(() => _vault.OrganizationCreatorChanges > told);
    }

    [Fact]
    public async Task Passwords_for_somebody_whose_account_vanished_from_the_vault_starts_again_or_stops_quietly()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        using var cy = await _app.AddUserAsync(admin, "cy");
        var boId = await IdOf(admin, "bo");
        var cyId = await IdOf(admin, "cy");
        (await admin.PutAsJsonAsync($"/api/users/{boId}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{cyId}/vault", new { on = true, email = "cy@example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{boId}/vault", new { on = false })).EnsureSuccessStatusCode();

        // Bo's deleted on Vaultwarden's own admin page, before anything here noticed. Turned on
        // again, Bo's invited afresh, at the address they had.
        _fake.Users.Remove(_fake.Named("bo@example.com"));
        (await admin.PutAsJsonAsync($"/api/users/{boId}/vault", new { on = true })).EnsureSuccessStatusCode();
        var made = _fake.Named("bo@example.com");
        Assert.Equal(1, made.Status);
        Assert.True(made.Enabled);
        Assert.False((await VaultOf(admin, "bo")).GetProperty("off").GetBoolean());

        // Then Cy's. Turned off, there's nothing left to turn off, and nothing goes wrong saying so.
        _fake.Users.Remove(_fake.Named("cy@example.com"));
        var off = await admin.PutAsJsonAsync($"/api/users/{cyId}/vault", new { on = false });
        off.EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await PersonOf(admin, "cy")).GetProperty("vault").ValueKind);
    }

    [Fact]
    public async Task The_only_owner_of_an_organization_keeps_their_vault_until_somebody_else_owns_it()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        using var cy = await _app.AddUserAsync(admin, "cy");
        var boId = await IdOf(admin, "bo");
        (await admin.PutAsJsonAsync($"/api/users/{boId}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "cy")}/vault", new { on = true, email = "cy@example.com" })).EnsureSuccessStatusCode();
        var bos = _fake.Named("bo@example.com");
        bos.Status = 0;
        bos.Organizations.Add(("org", "The Tengs", 2, 0));
        (await admin.PutAsJsonAsync($"/api/users/{boId}/vault", new { on = false })).EnsureSuccessStatusCode();

        // Vaultwarden won't, and Uncloud says so before changing anything.
        var refused = await admin.DeleteAsync($"/api/users/{boId}/vault");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("only owner of The Tengs", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/users/{boId}?vault=delete")).StatusCode);
        Assert.Contains(_fake.Users, user => user.Id == bos.Id);
        Assert.Equal("bo@example.com", (await VaultOf(admin, "bo")).GetProperty("email").GetString());

        // Somebody else confirmed as an owner too, and it goes.
        var cys = _fake.Named("cy@example.com");
        cys.Status = 0;
        cys.Organizations.Add(("org", "The Tengs", 2, 0));
        (await admin.DeleteAsync($"/api/users/{boId}?vault=delete")).EnsureSuccessStatusCode();
        Assert.DoesNotContain(_fake.Users, user => user.Id == bos.Id);
    }

    [Fact]
    public async Task Settings_turns_off_an_account_that_is_nobody_s()
    {
        using var admin = await _app.SignUpAsync();
        using var bo = await _app.AddUserAsync(admin, "bo");
        (await admin.PutAsJsonAsync($"/api/users/{await IdOf(admin, "bo")}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
        // Made before People could, and nobody's here.
        var stray = _fake.Registered("stray@example.com");

        (await admin.PostAsync($"/api/host/vault/accounts/{stray.Id}/disable", null)).EnsureSuccessStatusCode();
        Assert.False(stray.Enabled);

        var bos = _fake.Named("bo@example.com");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/host/vault/accounts/{bos.Id}/disable", null)).StatusCode);
        Assert.True(bos.Enabled);
    }

    [Fact]
    public async Task A_vault_already_answering_as_Uncloud_starts_is_brought_into_line_at_once()
    {
        var config = Path.Combine(_root, "again");
        var fake = new FakeVault();
        string bo;
        using (var first = new TestHost(config, vault: new StandInVault(fake)))
        {
            using var admin = await first.SignUpAsync();
            using var _ = await first.AddUserAsync(admin, "bo");
            bo = await IdOf(admin, "bo");
            (await admin.PutAsJsonAsync($"/api/users/{bo}/vault", new { on = true, email = "bo@example.com" })).EnsureSuccessStatusCode();
            (await admin.PutAsJsonAsync($"/api/users/{bo}/vault", new { on = false })).EnsureSuccessStatusCode();
        }
        // Turned on again on Vaultwarden's own admin page while Uncloud was stopped.
        var theirs = fake.Named("bo@example.com");
        theirs.Enabled = true;

        using var second = new TestHost(config, vault: new StandInVault(fake));
        using var anyone = second.Anonymous();
        await Until(() => !theirs.Enabled);
    }

    private static async Task<string> IdOf(HttpClient admin, string username) =>
        (await PersonOf(admin, username)).GetProperty("id").GetString()!;

    private static async Task<JsonElement> PersonOf(HttpClient admin, string username) =>
        (await admin.GetFromJsonAsync<JsonElement>("/api/users"))
            .EnumerateArray().Single(person => person.GetProperty("username").GetString() == username);

    private static async Task<JsonElement> VaultOf(HttpClient admin, string username) =>
        (await PersonOf(admin, username)).GetProperty("vault");

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "It never happened.");
            await Task.Delay(50);
        }
    }
}
