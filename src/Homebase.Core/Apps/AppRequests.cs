using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Homebase.Core.Apps;

/// <summary>An app asking somebody to let it in, checked, and waiting for their answer.</summary>
public sealed record AppRequest(AppClient Client, string Return, string? State, string Challenge, string Issuer)
{
    /// <summary>Whether the answer goes to a program on the computer the browser is on, which could be any there.</summary>
    public bool OnThisComputer => AppClient.IsThisComputer(new Uri(Return));
}

/// <summary>A request that can't be put to anybody, whose app is told why, at the address it asked to be answered at.</summary>
public sealed class AppRefusedException(string back) : Exception
{
    public string Back { get; } = back;
}

/// <summary>
/// Asking and answering (docs/connected-apps.md, Connecting): OAuth 2.1's authorization code with PKCE, for apps that are
/// known by the document that describes them. The request travels in the page's address and is checked again when it's
/// answered, so nothing is kept for one nobody answers. A yes makes a code, good once and for two minutes, which the app
/// trades for its keys.
/// </summary>
public sealed partial class AppRequests(AppClients clients, ConnectedApps apps, AppOptions options)
{
    /// <summary>
    /// What an app can ask for. Whatever it asks for, its person is asked about all of it, and it's what they choose that
    /// counts, then and from then on: they can change it later, with no need for the app to ask again.
    /// </summary>
    public static readonly IReadOnlyList<string> Scopes = ["mail.read", "notes.read", "notes.write", "files.search"];
    public static readonly string Scope = string.Join(' ', Scopes);

    /// <summary>What an app has been let do, as the protocol says it.</summary>
    public static string Granted(AppMay may) => string.Join(' ', new[]
    {
        may.Mail.Count > 0 ? "mail.read" : null,
        may.Notes != AppNotes.None ? "notes.read" : null,
        may.Notes == AppNotes.Change ? "notes.write" : null,
        may.Files != AppFiles.None ? "files.search" : null
    }.OfType<string>());

    public static readonly TimeSpan CodeLasts = TimeSpan.FromMinutes(2);
    private const int MostCodes = 1000;

    // A SHA-256 as base64url, and what it may be the hash of (RFC 7636).
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial Regex ChallengePattern { get; }
    [GeneratedRegex("^[A-Za-z0-9._~-]{43,128}$")]
    private static partial Regex VerifierPattern { get; }

    private sealed class Pending(string user, AppRequest request, AppMay may, DateTimeOffset until)
    {
        public string User { get; } = user;
        public AppRequest Request { get; } = request;
        public AppMay May { get; } = may;
        public DateTimeOffset Until { get; } = until;
        /// <summary>Set once it's traded, under the grant lock: whether it was, and the keys that came of it.</summary>
        public bool Used { get; set; }
        public string? Key { get; set; }
    }

    // A code is a grant that hasn't been installed yet. Serialize approval, exchange and owner edits,
    // so an outstanding approval cannot undo a later change to the same app.
    private readonly object _grants = new();
    private readonly Dictionary<string, Pending> _codes = new(StringComparer.Ordinal);

    private DateTimeOffset Now => options.Clock.GetUtcNow();

    /// <summary>Where an app's requests go, which is what its keys are for.</summary>
    public static string Resource(string issuer) => issuer + "/mcp";

    /// <summary>
    /// A request as its address has it. One that doesn't say properly who's asking, or where to answer, is refused here,
    /// to whoever opened it; anything else wrong is the app's to hear.
    /// </summary>
    /// <param name="values">Every value the address gives for a name, since one given twice is a mistake or a trick.</param>
    /// <param name="issuer">The address this Uncloud is open at.</param>
    public async Task<AppRequest> CheckAsync(Func<string, IReadOnlyList<string?>> values, string issuer, CancellationToken cancellationToken)
    {
        string? One(string name) => values(name) switch
        {
            [] => null,
            [var only] => only,
            _ => throw new LibraryException("This link isn’t one an app would send you with. Go back to the app and try again.", "invalid"),
        };
        var client = await clients.FindAsync(One("client_id"), cancellationToken);
        var back = One("redirect_uri");
        if (!client.ReturnsTo(back))
            throw new LibraryException($"This link would send the answer somewhere {client.Host} doesn’t list, so Uncloud won’t use it.", "invalid");
        var state = One("state");
        AppRefusedException Refused(string error, string why) => new(Back(back!, issuer, state, ("error", error), ("error_description", why)));

        if (One("response_type") != "code") throw Refused("unsupported_response_type", "Uncloud answers with a code.");
        if (One("code_challenge_method") != "S256" || One("code_challenge") is not { } challenge || !ChallengePattern.IsMatch(challenge))
            throw Refused("invalid_request", "Uncloud needs PKCE with S256.");
        if (One("resource") is { Length: > 0 } resource && !IsHere(resource, issuer))
            throw Refused("invalid_target", "That isn’t this Uncloud.");
        if (One("scope") is { Length: > 0 } scope && !scope.Split(' ').Any(Scopes.Contains) && scope.Split(' ').Any(one => one != "offline_access"))
            throw Refused("invalid_scope", $"Uncloud only has {string.Join(", ", Scopes)}.");
        return new AppRequest(client, back!, state, challenge, issuer);
    }

    /// <summary>Whether this names where Uncloud's apps ask, however its end is written.</summary>
    public static bool IsHere(string resource, string issuer) =>
        string.Equals(resource.TrimEnd('/'), Resource(issuer), StringComparison.OrdinalIgnoreCase)
        || string.Equals(resource.TrimEnd('/'), issuer, StringComparison.OrdinalIgnoreCase);

    /// <summary>Somebody's yes, for what they've chosen: where to send their browser, with the code the app trades in.</summary>
    public string Allow(string userId, AppRequest request, AppMay may)
    {
        if (may.Nothing) throw new LibraryException("Choose at least one thing for the app to use.", "invalid");
        if (may.LeftOut.Count > ConnectedApps.MostLeftOut) throw ConnectedApps.TooManyLeftOut();
        lock (_grants)
        {
            foreach (var (old, pending) in _codes)
                if (Now >= pending.Until) _codes.Remove(old);
            if (_codes.Count >= MostCodes) throw new LibraryException("Too many apps are being connected. Try again in a few minutes.", "too_many_attempts");
            var code = ConnectedApps.NewToken();
            _codes[ConnectedApps.Fingerprint(code)] = new Pending(userId, request, may, Now + CodeLasts);
            return Back(request.Return, request.Issuer, request.State, ("code", code));
        }
    }

    /// <summary>Somebody's no: where to send their browser, for the app to hear it.</summary>
    public static string Refuse(AppRequest request) =>
        Back(request.Return, request.Issuer, request.State, ("error", "access_denied"), ("error_description", "They chose not to."));

    /// <summary>
    /// The keys a code is good for, or null when it isn't: used already, run out, or not this app's to use. One used
    /// twice was seen by somebody else, so what it gave the first time stops too.
    /// </summary>
    /// <returns>What the app has been let do as well, to be told of.</returns>
    public (AppKeys Keys, AppMay May)? Trade(string? code, string? client, string? back, string? verifier)
    {
        if (string.IsNullOrEmpty(code)) return null;
        lock (_grants)
        {
            if (!_codes.TryGetValue(ConnectedApps.Fingerprint(code), out var pending)) return null;
            if (pending.Used)
            {
                if (pending.Key is { } key) apps.Forget(key);
                return null;
            }
            if (Now >= pending.Until || !apps.On || client != pending.Request.Client.Id || back != pending.Request.Return
                || verifier is null || !VerifierPattern.IsMatch(verifier) || !Proves(verifier, pending.Request.Challenge))
                return null;
            var (made, keys) = apps.Connect(pending.User, pending.Request.Client, pending.May);
            pending.Used = true;
            pending.Key = made;
            Invalidate(pending.User, pending.Request.Client.Id);
            return (keys, pending.May);
        }
    }

    public ConnectedApp SetMail(string userId, string id, string account, bool on) => Set(userId, () => apps.SetMail(userId, id, account, on));

    public ConnectedApp SetNotes(string userId, string id, AppNotes notes) => Set(userId, () => apps.SetNotes(userId, id, notes));

    public ConnectedApp SetFiles(string userId, string id, AppFiles files) => Set(userId, () => apps.SetFiles(userId, id, files));

    public ConnectedApp SetLeftOut(string userId, string id, string path, bool leftOut) =>
        Set(userId, () => apps.SetLeftOut(userId, id, path, leftOut));

    private ConnectedApp Set(string userId, Func<ConnectedApp> change)
    {
        lock (_grants)
        {
            var app = change();
            Invalidate(userId, app.Client);
            return app;
        }
    }

    public void Disconnect(string userId, string id)
    {
        lock (_grants)
        {
            if (apps.Disconnect(userId, id) is { } client) Invalidate(userId, client);
        }
    }

    /// <summary>Forget untraded approvals while retaining used codes for replay detection.</summary>
    private void Invalidate(string userId, string client)
    {
        foreach (var (code, pending) in _codes)
            if (!pending.Used && pending.User == userId && pending.Request.Client.Id == client)
                _codes.Remove(code);
    }

    private static bool Proves(string verifier, string challenge)
    {
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(challenge));
    }

    /// <summary>The app's own address with the answer on it, what it sent to know its request by, and who's answering (RFC 9207).</summary>
    private static string Back(string address, string issuer, string? state, params (string Name, string Value)[] answer)
    {
        var said = new StringBuilder(address).Append(address.Contains('?') ? '&' : '?');
        foreach (var (name, value) in answer) said.Append(name).Append('=').Append(Uri.EscapeDataString(value)).Append('&');
        if (state is not null) said.Append("state=").Append(Uri.EscapeDataString(state)).Append('&');
        return said.Append("iss=").Append(Uri.EscapeDataString(issuer)).ToString();
    }
}
