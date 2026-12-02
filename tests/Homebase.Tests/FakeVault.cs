using System.Net;
using System.Text;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Vault;
using Homebase.Server;

namespace Homebase.Tests;

/// <summary>
/// Vaultwarden's admin API as far as Uncloud uses it: signing in with the token, which a cookie
/// then stands for, the list of accounts with the organizations each is in, inviting, turning an
/// account off and on, and deleting one.
/// </summary>
internal sealed class FakeVault : HttpMessageHandler
{
    public sealed class User(string id, string email, int status)
    {
        public string Id { get; } = id;
        public string Email { get; set; } = email;
        public int Status { get; set; } = status;
        public bool Enabled { get; set; } = true;
        public List<(string Id, string Name, int Status, int Type)> Organizations { get; } = [];
    }

    /// <summary>An account whose owner finishes making it just as it's turned off.</summary>
    public string? RegistersAsItIsTurnedOff { get; init; }

    public string Token { get; init; } = "the token";
    public bool CookieExpired { get; set; }
    public int SignIns { get; private set; }
    public List<string> Calls { get; } = [];
    public List<User> Users { get; } = [];
    private bool _signedIn;

    public VaultAdmin Admin() => new(new Uri("http://127.0.0.1:8396/"), () => "the token", this);

    public User Named(string email) => Users.Single(user => user.Email == email);

    /// <summary>Somebody who has made their account, as though in Bitwarden's app.</summary>
    public User Registered(string email)
    {
        var user = new User(Guid.NewGuid().ToString(), email, status: 0);
        Users.Add(user);
        return user;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        lock (Calls) Calls.Add($"{request.Method} {path}");
        if (request.Method == HttpMethod.Post && path == "/admin")
        {
            SignIns++;
            var page = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>the admin page</html>") };
            if (WebUtility.UrlDecode(await request.Content!.ReadAsStringAsync(cancellationToken)) == "token=" + Token)
            {
                page.Headers.Add("Set-Cookie", "VW_ADMIN=a-jwt; Path=/admin; HttpOnly; SameSite=Strict");
                _signedIn = true;
                CookieExpired = false;
            }
            return page;
        }
        if (!_signedIn || CookieExpired) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        lock (Users)
        {
            if (request.Method == HttpMethod.Get && path == "/admin/users")
                return Json(Users.Select(Describe).ToList());
        }
        if (request.Method == HttpMethod.Post && path == "/admin/invite")
        {
            var email = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))
                .RootElement.GetProperty("email").GetString()!;
            lock (Users)
            {
                if (Users.Any(user => user.Email == email.ToLowerInvariant()))
                    return new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("User already exists") };
                // Vaultwarden keeps addresses in lower case.
                var user = new User(Guid.NewGuid().ToString(), email.ToLowerInvariant(), status: 1);
                Users.Add(user);
                return Json(Describe(user));
            }
        }
        if (request.Method == HttpMethod.Post && path.StartsWith("/admin/users/", StringComparison.Ordinal))
        {
            Assert.Equal("application/json", request.Content?.Headers.ContentType?.MediaType);
            var parts = path["/admin/users/".Length..].Split('/');
            lock (Users)
            {
                var user = Users.SingleOrDefault(user => user.Id == parts[0]);
                if (user is null) return new HttpResponseMessage(HttpStatusCode.NotFound);
                switch (parts[1])
                {
                    case "disable":
                        if (user.Id == RegistersAsItIsTurnedOff) user.Status = 0;
                        user.Enabled = false;
                        break;
                    case "enable":
                        user.Enabled = true;
                        break;
                    case "delete":
                        Users.Remove(user);
                        break;
                    default:
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static Dictionary<string, object?> Describe(User user) => new()
    {
        ["id"] = user.Id, ["email"] = user.Email, ["_status"] = user.Status,
        ["userEnabled"] = user.Enabled, ["lastActive"] = null,
        // Accepted and confirmed: what Vaultwarden puts in organizationsNew.
        ["organizationsNew"] = user.Organizations
            .Where(organization => organization.Status >= 1)
            .Select(organization => new Dictionary<string, object?>
            {
                ["id"] = organization.Id, ["name"] = organization.Name,
                ["status"] = organization.Status, ["type"] = organization.Type,
            }).ToList(),
    };

    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    };
}

/// <summary>
/// The vault as People sees it (<see cref="IVault"/>), answering through <see cref="FakeVault"/>:
/// running unless a test stops it, and noting each time it's told who may make an organization.
/// </summary>
internal sealed class StandInVault(FakeVault fake) : IVault
{
    private readonly VaultAdmin _admin = fake.Admin();

    public bool Running { get; set; } = true;
    public int OrganizationCreatorChanges { get; private set; }

    public VaultState State => new(true, true, Running, Running ? null : "Uncloud is still starting the vault.",
        "https://home.tail9f3a.ts.net:8443");

    public VaultAdmin Admin => Running
        ? _admin
        : throw new LibraryException("Uncloud is still starting the vault.", "unavailable");

    /// <summary>Starts again whenever it's told who may make an organization, as Vaultwarden must.</summary>
    public bool RestartsForOrganizationCreators { get; init; }

    /// <summary>As the real one does: a vault that's starting is waited for, a little.</summary>
    public async Task<VaultAdmin> AdminAsync(CancellationToken cancellation = default)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!Running && DateTimeOffset.UtcNow < deadline) await Task.Delay(20, cancellation);
        return Admin;
    }

    public void OrganizationCreatorsChanged()
    {
        OrganizationCreatorChanges++;
        if (!RestartsForOrganizationCreators) return;
        Running = false;
        _ = Task.Delay(300).ContinueWith(_ => Start(), TaskScheduler.Default);
    }

    public event Action? Started;

    /// <summary>The vault starts, and answers.</summary>
    public void Start()
    {
        Running = true;
        Started?.Invoke();
    }
}
