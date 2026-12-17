using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Homebase.Core.Calendar;

/// <summary>A sign-in through Google that's been started: where to send the browser, and what to know it by.</summary>
/// <param name="Url">Google's page.</param>
/// <param name="State">What Google gives back with it, which finishing it can name.</param>
/// <param name="Redirect">Where Google sends the browser afterwards, for an app that listens there.</param>
public sealed record GoogleStart(string Url, string State, string Redirect);

/// <summary>The account a Google sign-in completed for, and whether this sign-in first connected it.</summary>
public sealed record GoogleConnection(CalendarAccount Account, bool Added);

/// <summary>What came back from Google, from whatever somebody pasted or an app caught.</summary>
internal sealed record GoogleReturn(string? Code, string? State, string? Error)
{
    /// <summary>
    /// Reads the whole address the browser was left on, the part after its question mark, or the code alone.
    /// </summary>
    public static GoogleReturn Parse(string? text)
    {
        text = (text ?? "").Trim().Trim('"', '\'', '<', '>', ' ');
        var question = text.IndexOf('?');
        var query = question >= 0 ? text[(question + 1)..]
            : text.Contains("code=", StringComparison.Ordinal) || text.Contains("error=", StringComparison.Ordinal) ? text
            : null;
        // Without an address around it, only something shaped like Google's codes ("4/0A…") is taken as one, so a stray
        // paste doesn't spend the sign-in on a code Google will refuse.
        if (query is null)
        {
            var code = Uri.UnescapeDataString(text);
            return code.StartsWith("4/", StringComparison.Ordinal) && code.Length > 10 && !code.Any(char.IsWhiteSpace)
                ? new(code, null, null)
                : new(null, null, null);
        }
        var hash = query.IndexOf('#');
        if (hash >= 0) query = query[..hash];
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            if (equals > 0) values.TryAdd(pair[..equals], Uri.UnescapeDataString(pair[(equals + 1)..].Replace('+', ' ')));
        }
        string? Get(string key) => values.GetValueOrDefault(key) is { Length: > 0 } value ? value : null;
        return new(Get("code"), Get("state"), Get("error"));
    }
}

/// <summary>What Google gives for a code, or for a refresh token.</summary>
internal sealed record GoogleTokens(string Access, string? Refresh, IReadOnlySet<string> Scopes, TimeSpan Life);

/// <summary>
/// Signing in through Google (docs/calendar.md, Signing in through Google), with PKCE: the verifier is made here and
/// never leaves this computer, which is what makes a code that's pasted, or caught on another computer, worth nothing
/// to anybody else. A sign-in is the person's who started it and nobody else's to finish, is known by 256 random bits,
/// lasts 15 minutes and is finished once. It's kept in memory alone: one the host was restarted in the middle of is
/// started again.
/// </summary>
public sealed class GoogleSignIn : IDisposable
{
    internal const string Read = "https://www.googleapis.com/auth/calendar.readonly";
    internal const string Write = "https://www.googleapis.com/auth/calendar.events";

    private static readonly Uri TokenUrl = new("https://oauth2.googleapis.com/token");
    private static readonly Uri RevokeUrl = new("https://oauth2.googleapis.com/revoke");

    /// <summary>How many sign-ins one person can have under way, such as in several tabs.</summary>
    private const int MostAtOnce = 5;

    private readonly CalendarOptions _options;
    private readonly CalendarHttp _http;
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    // Until the authorization code is exchanged, we don't know which Google account it will sign in to.
    // Keep the exchange and local write together with any check that could revoke that account's grant.
    internal SemaphoreSlim GrantChanges { get; } = new(1);
    /// <summary>Done, and another put in its place, whenever a sign-in starts, finishes or is let go of.</summary>
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed record Pending(string UserId, string State, string Verifier, string Redirect, GoogleApp App, string? ReturnTo, DateTimeOffset At)
    {
        /// <summary>The code being finished with now, and how that goes, so the same one sent twice is used once.</summary>
        public (string Code, Task<GoogleConnection> Finishing)? Finishing { get; set; }
    }

    public GoogleSignIn(CalendarOptions options)
    {
        _options = options;
        _http = new CalendarHttp(options);
    }

    public void Dispose()
    {
        _http.Dispose();
        GrantChanges.Dispose();
    }

    /// <summary>Starts a sign-in for this person, as one of Uncloud's apps with Google.</summary>
    /// <param name="kind">desktop, or ios from the iPhone app.</param>
    /// <param name="loopback">Where on 127.0.0.1 the desktop app's sign-ins come back to.</param>
    /// <param name="returnTo">The address the person has Uncloud open at, to bring the browser back to when the host catches it.</param>
    public GoogleStart Start(string userId, string? kind, string loopback, string? returnTo)
    {
        kind = string.IsNullOrWhiteSpace(kind) ? GoogleApps.Desktop : kind.Trim().ToLowerInvariant();
        if (kind is not (GoogleApps.Desktop or GoogleApps.Ios)) throw new LibraryException("The app is desktop or ios.", "invalid");
        var app = _options.Google.Find(kind) ?? throw NotBuiltIn();
        var now = _options.Clock.GetUtcNow();
        var pending = new Pending(userId, Random(), Random(), kind == GoogleApps.Ios ? GoogleApps.IosRedirect(app.Id) : loopback, app, returnTo, now);
        lock (_lock)
        {
            foreach (var old in _pending.Values.Where(other => now - other.At > _options.SignInLimit).ToList()) _pending.Remove(old.State);
            foreach (var old in _pending.Values.Where(other => other.UserId == userId).OrderByDescending(other => other.At).Skip(MostAtOnce - 1).ToList())
                _pending.Remove(old.State);
            _pending[pending.State] = pending;
            Changed();
        }
        var query = new Dictionary<string, string>
        {
            ["client_id"] = app.Id,
            ["redirect_uri"] = pending.Redirect,
            ["response_type"] = "code",
            ["scope"] = $"{Read} {Write}",
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(pending.Verifier))),
            ["code_challenge_method"] = "S256",
            ["state"] = pending.State,
            // A refresh token, every time: an account connected again needs a new one.
            ["access_type"] = "offline",
            ["prompt"] = "consent",
        };
        return new GoogleStart(
            "https://accounts.google.com/o/oauth2/v2/auth?" + string.Join('&', query.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}")),
            pending.State, pending.Redirect);
    }

    /// <summary>
    /// Whose a sign-in that came back to this computer is, and where they had Uncloud open, or null for one this
    /// Uncloud didn't start or that took too long. Nothing is finished by asking.
    /// </summary>
    public (string UserId, string? ReturnTo)? Whose(string? state)
    {
        lock (_lock)
            return state is not null && _pending.TryGetValue(state, out var pending) && Alive(pending) ? (pending.UserId, pending.ReturnTo) : null;
    }

    /// <summary>
    /// The account one of this person's sign-ins ended with, or null while it's still under way. It may be finished
    /// somewhere else than where it was started: in the tab Google sent back to the host, or by an app that caught it.
    /// </summary>
    /// <exception cref="LibraryException">It isn't theirs, was never started, or took too long.</exception>
    public CalendarAccount? Finished(string userId, string? state)
    {
        lock (_lock)
        {
            if (state is null || !_pending.TryGetValue(state, out var pending) || pending.UserId != userId) throw Expired();
            if (pending.Finishing is { Finishing: { IsCompletedSuccessfully: true } finished }) return finished.Result.Account;
            return Alive(pending) ? null : throw Expired();
        }
    }

    /// <summary>
    /// Where on 127.0.0.1 Google will send the browser of this person's newest sign-in that isn't finished, or null with
    /// none under way: for the Uncloud app on one of their computers to listen there. Answered as soon as that isn't
    /// what the app has already, or once <paramref name="wait"/> is up.
    /// </summary>
    /// <param name="known">Where the app is listening now.</param>
    public async Task<string?> ReturningAsync(string userId, string? known, TimeSpan wait, CancellationToken cancellationToken)
    {
        var until = DateTimeOffset.UtcNow + wait;
        while (true)
        {
            string? redirect;
            Task changed;
            lock (_lock)
            {
                redirect = _pending.Values
                    .Where(pending => pending.UserId == userId && pending.App.Kind == GoogleApps.Desktop && Alive(pending)
                        && pending.Finishing is not { Finishing.IsCompletedSuccessfully: true })
                    .MaxBy(pending => pending.At)?.Redirect;
                changed = _changed.Task;
            }
            var left = until - DateTimeOffset.UtcNow;
            if (redirect != known || left <= TimeSpan.Zero) return redirect;
            // Looked at again every few seconds all the same: one that runs out says nothing.
            try { await changed.WaitAsync(left < TimeSpan.FromSeconds(5) ? left : TimeSpan.FromSeconds(5), cancellationToken); }
            catch (TimeoutException) { }
        }
    }

    private void Changed()
    {
        var before = _changed;
        _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        before.TrySetResult();
    }

    /// <summary>Lets go of this person's sign-ins, once they're turned off or deleted.</summary>
    public void Forget(string userId)
    {
        lock (_lock)
        {
            foreach (var pending in _pending.Values.Where(other => other.UserId == userId).ToList()) _pending.Remove(pending.State);
            Changed();
        }
    }

    /// <summary>
    /// Finishes one of this person's sign-ins with the address the browser came back to. A code Google refuses leaves
    /// the sign-in standing, so a paste that was cut short can be made again. The same one twice, as by a double click,
    /// is finished once and answered twice: Google ends a sign-in whose code is used again.
    /// </summary>
    /// <param name="keep">Keeps the account Google signed in to, with what it gave.</param>
    internal async Task<GoogleConnection> FinishAsync(string userId, string? address, string? state,
        Func<GoogleTokens, GoogleApp, CancellationToken, Task<GoogleConnection>> keep, CancellationToken cancellationToken)
    {
        var returned = GoogleReturn.Parse(address);
        if (returned.Error is not null)
            throw new LibraryException(returned.Error == "access_denied"
                ? "Google says you didn’t allow it, so nothing was connected."
                : $"Google didn’t finish signing in: {returned.Error}.", "calendar_sign_in");
        if (returned.Code is not { } code)
            throw new LibraryException("That isn’t the address Google sent you back to. Copy the whole address of the page that didn’t open, " +
                                       "which starts with http://127.0.0.1.", "calendar_sign_in");
        Pending pending;
        TaskCompletionSource<GoogleConnection> finishing;
        Task<GoogleConnection>? joined = null;
        lock (_lock)
        {
            var wanted = returned.State ?? state;
            // A code on its own doesn't say which sign-in it's from: the one started last.
            var found = wanted is not null
                ? _pending.GetValueOrDefault(wanted)
                : _pending.Values.Where(other => other.UserId == userId).MaxBy(other => other.At);
            if (found is null || found.UserId != userId || !Alive(found))
                throw Expired("calendar_sign_in");
            pending = found;
            finishing = new TaskCompletionSource<GoogleConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (pending.Finishing is { } going && going.Code == code) joined = going.Finishing;
            else if (pending.Finishing is { Finishing.IsCompleted: false })
                throw new LibraryException("That sign-in is being finished already.", "busy");
            else pending.Finishing = (code, finishing.Task);
        }
        if (joined is not null) return await joined.WaitAsync(cancellationToken);
        try
        {
            await GrantChanges.WaitAsync(cancellationToken);
            GoogleConnection connection;
            try
            {
                lock (_lock)
                    if (!_pending.ContainsKey(pending.State) || !Alive(pending)) throw Expired("calendar_sign_in");
                // Goes on though whoever asked stops waiting: the code is spent once Google has it.
                using var limit = new CancellationTokenSource(_options.Timeout * 2);
                connection = await keep(await ExchangeAsync(pending, code, limit.Token), pending.App, limit.Token);
            }
            finally { GrantChanges.Release(); }
            finishing.SetResult(connection);
            lock (_lock) Changed();
            return connection;
        }
        catch (Exception error)
        {
            var said = error as LibraryException ?? new LibraryException("Google didn’t finish signing in. Try again.", "calendar_sign_in");
            finishing.SetException(said);
            _ = finishing.Task.Exception;
            // Refused, the code can be given again as it ought to be; the sign-in itself is still good.
            lock (_lock) pending.Finishing = null;
            if (ReferenceEquals(said, error)) throw;
            throw said;
        }
    }

    private static LibraryException Expired(string code = "not_found") =>
        new("That sign-in has expired, or it’s from a different one. Connect Google again.", code);

    private bool Alive(Pending pending) => _options.Clock.GetUtcNow() - pending.At <= _options.SignInLimit;

    private async Task<GoogleTokens> ExchangeAsync(Pending pending, string code, CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = pending.App.Id,
            ["code"] = code,
            ["code_verifier"] = pending.Verifier,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = pending.Redirect,
        };
        var (answer, json) = await PostAsync(pending.App, form, cancellationToken);
        if (!answer.Ok)
            throw new LibraryException(CalendarReading.Text(json, "error") == "invalid_grant"
                ? "Google didn’t accept that. Copy the whole address and paste it again, or connect Google again."
                : $"Google didn’t finish signing in: {GoogleApi.Describe(json, answer.Status)}", "calendar_sign_in");
        return Tokens(json);
    }

    /// <summary>
    /// A new access token for an account, from the app its refresh token was given to. Refused for good once the person
    /// has taken Uncloud's access away, changed their password, or left it unused for six months.
    /// </summary>
    internal async Task<GoogleTokens> RefreshAsync(string? kind, string refresh, CancellationToken cancellationToken)
    {
        var app = _options.Google.Find(kind) ?? throw NotBuiltIn();
        var (answer, json) = await PostAsync(app, new Dictionary<string, string>
        {
            ["client_id"] = app.Id,
            ["refresh_token"] = refresh,
            ["grant_type"] = "refresh_token",
        }, cancellationToken);
        if (answer.Ok) return Tokens(json);
        // invalid_client is this host's own keys being wrong, which connecting again wouldn't mend.
        if (CalendarReading.Text(json, "error") is "invalid_grant" or "unauthorized_client")
            throw new CalendarRefusedException(Again, final: true);
        if (answer.Status == HttpStatusCode.TooManyRequests || (int)answer.Status >= 500)
            throw new CalendarBusyException("Google asked Uncloud to wait before trying again.", answer.RetryAfter);
        throw new LibraryException($"Google didn’t let Uncloud back in: {GoogleApi.Describe(json, answer.Status)}", "calendar_unreachable");
    }

    internal const string Again = "Google has ended Uncloud’s access to this account. Connect it again.";

    /// <summary>
    /// Tells Google that Uncloud is done with an account. False when it couldn't be told, or didn't do it, which is
    /// worth trying again; a sign-in that had ended already is as good as one ended now.
    /// </summary>
    internal async Task<bool> RevokeAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            var answer = await _http.SendAsync(Form(RevokeUrl, new Dictionary<string, string> { ["token"] = token }), "Google", limit.Token);
            return answer.Ok || CalendarReading.Text(GoogleApi.Json(answer.Body), "error") == "invalid_token";
        }
        catch (Exception error) when (error is LibraryException or OperationCanceledException) { return false; }
    }

    private async Task<(CalendarAnswer Answer, JsonElement Json)> PostAsync(GoogleApp app, Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        if (app.Secret is not null) form["client_secret"] = app.Secret;
        var answer = await _http.SendAsync(Form(TokenUrl, form), "Google", cancellationToken);
        return (answer, GoogleApi.Json(answer.Body));
    }

    private static CalendarAsk Form(Uri url, Dictionary<string, string> form) => new(HttpMethod.Post, url)
    {
        ContentType = "application/x-www-form-urlencoded",
        Body = string.Join('&', form.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}")),
    };

    private static GoogleTokens Tokens(JsonElement json) => new(
        CalendarReading.Text(json, "access_token") ?? throw new LibraryException("Google didn’t finish signing in. Try again.", "calendar_sign_in"),
        CalendarReading.Text(json, "refresh_token"),
        (CalendarReading.Text(json, "scope") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal),
        TimeSpan.FromSeconds(json.TryGetProperty("expires_in", out var life) && life.TryGetInt32(out var seconds) ? seconds : 3600));

    private static LibraryException NotBuiltIn() => new(
        "This copy of Uncloud was built without its Google app, so it can’t sign in to Google. You can still paste a calendar’s " +
        "secret iCal address from Google Calendar’s settings.", "not_configured");

    private static string Random() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
