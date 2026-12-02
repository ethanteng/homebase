using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace Homebase.Core.Vault;

/// <summary>
/// The token Vaultwarden's admin page and API are behind. Uncloud makes it once, keeps it sealed
/// with host.key, and gives Vaultwarden only an Argon2 hash of it, so whatever can read
/// Vaultwarden's environment still can't sign in with what it finds there.
/// </summary>
public static class VaultAdminToken
{
    public static string Create() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>
    /// Argon2id in the PHC form Vaultwarden reads (<c>ADMIN_TOKEN=$argon2id$…</c>), with the
    /// parameters of the preset its own <c>vaultwarden hash</c> calls "bitwarden".
    /// </summary>
    public static string Hash(string token, byte[]? salt = null)
    {
        salt ??= RandomNumberGenerator.GetBytes(16);
        const int memory = 65540, iterations = 3, parallelism = 4;
        var generator = new Argon2BytesGenerator();
        generator.Init(new Argon2Parameters.Builder(Argon2Parameters.Argon2id)
            .WithVersion(Argon2Parameters.Version13)
            .WithMemoryAsKB(memory)
            .WithIterations(iterations)
            .WithParallelism(parallelism)
            .WithSalt(salt)
            .Build());
        var hash = new byte[32];
        generator.GenerateBytes(Encoding.UTF8.GetBytes(token), hash);
        return $"$argon2id$v=19$m={memory},t={iterations},p={parallelism}${Phc(salt)}${Phc(hash)}";
    }

    // PHC strings carry base64 without its padding.
    private static string Phc(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');
}

/// <summary>One account in the vault, as its admin API describes it.</summary>
/// <param name="Registered">
/// Whether whoever was invited has made the account yet. Until then there's an address and nothing
/// else: no master password, and nothing in it.
/// </param>
/// <param name="Memberships">The organizations it's in, once it has accepted joining them.</param>
public sealed record VaultAccount(
    string Id, string Email, bool Registered, bool Enabled, string? LastActive,
    IReadOnlyList<VaultMembership> Memberships)
{
    public VaultAccount(string id, string email, bool registered, bool enabled, string? lastActive)
        : this(id, email, registered, enabled, lastActive, []) { }
}

/// <summary>An account's place in an organization, such as the household's.</summary>
/// <param name="Confirmed">
/// Whether somebody who looks after the organization has confirmed them, which is what hands them
/// its key. Until then they're in it and can see nothing in it. With no mail, joining is accepted
/// at once, so this is the step left waiting.
/// </param>
/// <param name="Manages">Whether they own the organization or are an administrator of it.</param>
/// <param name="Owns">Whether they own it. Vaultwarden won't delete its last confirmed owner.</param>
public sealed record VaultMembership(string OrganizationId, string Name, bool Confirmed, bool Manages, bool Owns = false);

/// <summary>
/// Vaultwarden's admin API, over loopback: who has an account, and inviting somebody. It's behind
/// the token, which buys a cookie that lasts twenty minutes; Vaultwarden lets the same address try
/// the token only three times in five minutes, so the cookie is kept and the token only sent again
/// once Vaultwarden stops taking it.
/// </summary>
public sealed class VaultAdmin : IDisposable
{
    private readonly HttpClient _client;
    private readonly Func<string> _token;
    private readonly SemaphoreSlim _signingIn = new(1, 1);
    private bool _signedIn;

    public VaultAdmin(Uri vault, Func<string> token, HttpMessageHandler? handler = null)
    {
        _client = new HttpClient(handler ?? new SocketsHttpHandler
        {
            CookieContainer = new CookieContainer(),
            UseCookies = true,
            AllowAutoRedirect = false,
        })
        { BaseAddress = vault, Timeout = TimeSpan.FromSeconds(30) };
        _token = token;
    }

    public async Task<IReadOnlyList<VaultAccount>> Accounts(CancellationToken cancellation = default)
    {
        using var response = await Send(() => new HttpRequestMessage(HttpMethod.Get, "admin/users"), cancellation);
        await Succeeded(response, "list the vault's accounts", cancellation);
        var users = await JsonSerializer.DeserializeAsync<List<User>>(
            await response.Content.ReadAsStreamAsync(cancellation), cancellationToken: cancellation) ?? [];
        return users.Select(Describe).OrderBy(account => account.Email, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Lets <paramref name="email"/> make an account. With no mail set up, Vaultwarden notes the
    /// invitation rather than sending it, and an address it's noted may register although signing
    /// up is otherwise off.
    /// </summary>
    public async Task<VaultAccount> Invite(string email, CancellationToken cancellation = default)
    {
        email = email.Trim();
        if (!LooksLikeAnAddress(email))
            throw new LibraryException(
                "That doesn't look like an email address. Bitwarden's apps sign in with one, though nothing is ever sent to it.",
                "invalid_email");
        // An invitation taken back is an account turned off (Withdraw): inviting the address again
        // turns it back on.
        if ((await Accounts(cancellation)).FirstOrDefault(account =>
                string.Equals(account.Email, email, StringComparison.OrdinalIgnoreCase)) is { Registered: false, Enabled: false } taken)
        {
            await Enable(taken.Id, cancellation);
            return taken with { Enabled = true };
        }
        using var response = await Send(() => new HttpRequestMessage(HttpMethod.Post, "admin/invite")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { email }), Encoding.UTF8, "application/json"),
        }, cancellation);
        if (response.StatusCode == HttpStatusCode.Conflict)
            throw new LibraryException($"{email} already has an account in the vault, or an invitation.", "exists");
        await Succeeded(response, "invite " + email, cancellation);
        var user = await JsonSerializer.DeserializeAsync<User>(
            await response.Content.ReadAsStreamAsync(cancellation), cancellationToken: cancellation);
        return Describe(user ?? throw new LibraryException("The vault didn't say who it invited.", "vault_unavailable"));
    }

    /// <summary>
    /// Takes back an invitation nobody has taken up, by turning off the account it stands for
    /// rather than removing it. Vaultwarden can't be asked to remove an account only while it's still
    /// waiting to be made, and somebody could finish making theirs between its being looked at here
    /// and its being removed, which would take their new account and whatever is in it with it. Off,
    /// an invitation is no use: an account made from it stays off and can't sign in. Nothing is lost
    /// either way: inviting the address again turns it back on, and so does <see cref="Enable"/>.
    /// </summary>
    public async Task Withdraw(string id, CancellationToken cancellation = default)
    {
        var account = (await Accounts(cancellation)).FirstOrDefault(account => account.Id == id)
            ?? throw new LibraryException("There's no such invitation.", "not_found");
        if (account.Registered)
            throw new LibraryException(
                $"{account.Email} has made their account, so it holds their passwords now. It isn't an invitation to take back.",
                "registered");
        await Turn(account, "disable", "take back the invitation for", cancellation);
    }

    /// <summary>
    /// Deletes an account and everything in it, for good: what Uncloud does only when an
    /// administrator has said so twice. Items they shared into an organization stay in it.
    /// </summary>
    public async Task Delete(string id, CancellationToken cancellation = default)
    {
        var account = (await Accounts(cancellation)).FirstOrDefault(account => account.Id == id)
            ?? throw new LibraryException("There's no such account.", "not_found");
        await Turn(account, "delete", "delete the account of", cancellation);
    }

    /// <summary>Turns an account, or an invitation taken back, on again.</summary>
    public async Task Enable(string id, CancellationToken cancellation = default)
    {
        var account = (await Accounts(cancellation)).FirstOrDefault(account => account.Id == id)
            ?? throw new LibraryException("There's no such account.", "not_found");
        await Turn(account, "enable", "turn on the account for", cancellation);
    }

    /// <summary>
    /// Turns an account off: whoever it is is signed out of every Bitwarden app at once and can't sign
    /// in again until it's turned on. Everything in it stays.
    /// </summary>
    public async Task Disable(string id, CancellationToken cancellation = default)
    {
        var account = (await Accounts(cancellation)).FirstOrDefault(account => account.Id == id)
            ?? throw new LibraryException("There's no such account.", "not_found");
        await Turn(account, "disable", "turn off the account of", cancellation);
    }

    private async Task Turn(VaultAccount account, string how, string what, CancellationToken cancellation)
    {
        // Vaultwarden only routes these for a JSON request, though it reads nothing from it.
        using var response = await Send(
            () => new HttpRequestMessage(HttpMethod.Post, $"admin/users/{Uri.EscapeDataString(account.Id)}/{how}")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            }, cancellation);
        await Succeeded(response, $"{what} {account.Email}", cancellation);
    }

    private async Task<HttpResponseMessage> Send(Func<HttpRequestMessage> request, CancellationToken cancellation)
    {
        if (!_signedIn) await SignIn(cancellation);
        var response = await _client.SendAsync(request(), cancellation);
        if (response.StatusCode != HttpStatusCode.Unauthorized) return response;
        // The cookie ran out. Once more, with a new one.
        response.Dispose();
        _signedIn = false;
        await SignIn(cancellation);
        return await _client.SendAsync(request(), cancellation);
    }

    private async Task SignIn(CancellationToken cancellation)
    {
        await _signingIn.WaitAsync(cancellation);
        try
        {
            if (_signedIn) return;
            using var response = await _client.PostAsync("admin", new FormUrlEncodedContent(
                [new KeyValuePair<string, string>("token", _token())]), cancellation);
            // Right or wrong, Vaultwarden answers with a page; only the right token sets the cookie.
            var cookies = response.Headers.TryGetValues("Set-Cookie", out var set) ? set : [];
            if (!cookies.Any(cookie => cookie.StartsWith("VW_ADMIN=", StringComparison.Ordinal)))
                throw new LibraryException(
                    "The vault didn't take Uncloud's admin token. Turning Passwords off and on again starts it with the token Uncloud has.",
                    "vault_unavailable");
            _signedIn = true;
        }
        catch (HttpRequestException)
        {
            throw new LibraryException("The vault isn't answering. It may still be starting.", "vault_unavailable");
        }
        finally
        {
            _signingIn.Release();
        }
    }

    private static async Task Succeeded(HttpResponseMessage response, string what, CancellationToken cancellation)
    {
        if (response.IsSuccessStatusCode) return;
        var said = await response.Content.ReadAsStringAsync(cancellation);
        throw new LibraryException(
            $"The vault couldn't {what} ({(int)response.StatusCode}{(said.Length is > 0 and < 300 ? ": " + said : "")}).",
            "vault_unavailable");
    }

    public static bool LooksLikeAnAddress(string email) =>
        email.Length is > 2 and <= 254 && !email.Any(char.IsWhiteSpace) && email.IndexOf('@') is var at
        && at > 0 && at == email.LastIndexOf('@') && at < email.Length - 1;

    private static VaultAccount Describe(User user) =>
        new(user.Id, user.Email, Registered: user.Status != 1, Enabled: user.Enabled ?? true, user.LastActive,
            (user.Memberships ?? [])
                .Where(membership => membership.OrganizationId is { Length: > 0 })
                .Select(membership => new VaultMembership(
                    membership.OrganizationId!, membership.Name ?? "",
                    Confirmed: membership.Status == ConfirmedMembership,
                    Manages: membership.Type is OwnerMembership or AdminMembership,
                    Owns: membership.Type == OwnerMembership))
                .ToList());

    // Vaultwarden's MembershipStatus and MembershipType.
    private const int ConfirmedMembership = 2, OwnerMembership = 0, AdminMembership = 1;

    public void Dispose()
    {
        _client.Dispose();
        _signingIn.Dispose();
    }

    private sealed class User
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("email")] public string Email { get; set; } = "";
        // Vaultwarden's UserStatus: 0 enabled, 1 invited.
        [JsonPropertyName("_status")] public int Status { get; set; }
        [JsonPropertyName("userEnabled")] public bool? Enabled { get; set; }
        [JsonPropertyName("lastActive")] public string? LastActive { get; set; }
        // "organizationsNew" has the organizations an account has accepted joining, confirmed or not;
        // "organizations" only those it's been confirmed in.
        [JsonPropertyName("organizationsNew")] public List<Membership>? Memberships { get; set; }
    }

    private sealed class Membership
    {
        [JsonPropertyName("id")] public string? OrganizationId { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("status")] public int Status { get; set; }
        [JsonPropertyName("type")] public int Type { get; set; }
    }
}
