using System.Net;
using Microsoft.Data.Sqlite;
using MimeKit;

namespace Homebase.Core.Calendar;

/// <summary>What somebody asked to connect: an address and its app password, or the link to a calendar.</summary>
/// <param name="Server">Where its CalDAV is, for a service Uncloud doesn't know.</param>
/// <param name="Link">A calendar's iCalendar address: Proton's share link, or Google's secret one.</param>
/// <param name="Name">What to call a calendar kept by a link, when it doesn't say or says the wrong thing.</param>
public sealed record CalendarConnection(
    string? Address = null,
    string? Password = null,
    string? Provider = null,
    string? Server = null,
    string? Username = null,
    string? Link = null,
    string? Name = null);

/// <summary>
/// Connecting a calendar account: working out where it is, finding its calendars before anything is kept, and saying in
/// words what went wrong when it can't. An account already here that its provider stopped taking is connected again by
/// the same means, and keeps its copy and what was chosen for its calendars.
/// </summary>
public sealed class CalendarConnector : IDisposable
{
    private const int LongestName = 100;

    private readonly CalendarAccountStore _accounts;
    private readonly GoogleSignIn _google;
    private readonly CalendarHttp _http;
    private readonly CalendarOptions _options;
    // Keep local grant changes ordered with member deletion. GrantChanges also covers the requests to Google.
    private readonly Lock _accountChanges = new();

    public CalendarConnector(CalendarAccountStore accounts, GoogleSignIn google, CalendarOptions options)
    {
        _accounts = accounts;
        _google = google;
        _options = options;
        _http = new CalendarHttp(options);
    }

    public void Dispose() => _http.Dispose();

    public Task<CalendarAccount> ConnectAsync(string userId, CalendarConnection request, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(request.Link) && CalendarProviders.Find(request.Provider)?.Kind != CalendarKind.Feed
            ? CalDavAsync(userId, request, cancellationToken)
            : LinkAsync(userId, request, cancellationToken);

    private async Task<CalendarAccount> CalDavAsync(string userId, CalendarConnection request, CancellationToken cancellationToken)
    {
        var address = (request.Address ?? "").Trim();
        if (!MailboxAddress.TryParse(address, out var mailbox) || mailbox.Domain.Length == 0 || mailbox.Address != address)
            throw new LibraryException("Enter the email address to connect, such as you@example.com.", "calendar_address");
        var typed = Server(request.Server);
        var provider = request.Provider is { Length: > 0 }
            ? CalendarProviders.Find(request.Provider)
              ?? throw new LibraryException($"Uncloud doesn’t know a calendar service called {request.Provider}.", "calendar_address")
            : (typed is null ? CalendarProviders.ForAddress(address) : null)
              ?? (typed is not null ? CalendarProviders.Find(CalendarProviders.Custom)! : null)
              ?? throw new LibraryException($"Uncloud doesn’t know which calendar service {mailbox.Domain} uses. Choose it, or enter its CalDAV server.",
                  "calendar_server");
        if (provider.Kind == CalendarKind.Google)
            throw new LibraryException("Google calendars are connected by signing in with Google.", "calendar_google");
        if (provider.Kind == CalendarKind.Feed)
            throw new LibraryException($"{provider.Name} is connected with a link. {provider.Hint}", "calendar_link");
        if (typed is not null && CalendarProviders.At(typed) is { } known && (provider.Id == known.Id || provider.Id == CalendarProviders.Custom))
        {
            provider = known;
            // From where that service starts, unless it was said where on it to look. iCloud finds its own way to the
            // server an account is on, which can change, so one of those typed in isn't kept.
            if (typed.AbsolutePath == "/" || known.Id == CalendarProviders.ICloud) typed = known.Server;
        }
        var server = typed ?? provider.Server ?? throw new LibraryException("Enter the CalDAV server your calendar service says to use.", "calendar_server");

        var here = _accounts.For(userId).FirstOrDefault(account => account.Kind == CalendarKind.CalDav && account.Server == server
            && account.Address.Equals(address, StringComparison.OrdinalIgnoreCase));
        if (here is { NeedsSignIn: false }) throw new LibraryException($"{address} is already connected.", "conflict");
        // Copied from a page, an app password often brings a space along.
        var password = (request.Password ?? "").Trim();
        if (password.Length == 0) throw new LibraryException("Enter the account’s app password.", "calendar_password");
        var username = request.Username is { Length: > 0 } given ? given.Trim() : address;

        try
        {
            var dav = new CalDav(_http, provider, server, username, password);
            var found = await dav.FindAsync(address, cancellationToken);
            if (await dav.CalendarsAsync(found.Homes, cancellationToken) is not { Found.Count: > 0 })
                throw new LibraryException($"There aren’t any calendars in {address}.", "calendar_server");
        }
        catch (CalendarRefusedException refused) { throw new LibraryException(refused.Message, "calendar_sign_in"); }
        catch (CalendarBusyException busy) { throw new LibraryException(busy.Message, "calendar_unreachable"); }
        return here is not null
            ? _accounts.Renew(here, password, username, null)
            : _accounts.Add(userId, provider, address, password, server: server, username: username);
    }

    private async Task<CalendarAccount> LinkAsync(string userId, CalendarConnection request, CancellationToken cancellationToken)
    {
        var link = CalendarLink.Parse(request.Link);
        var asked = CalendarProviders.Find(request.Provider);
        var provider = CalendarProviders.Find(CalendarLink.IsProton(link) ? CalendarProviders.Proton : CalendarProviders.Feed)!;
        if (asked?.Id == CalendarProviders.Proton && provider.Id != CalendarProviders.Proton)
            throw new LibraryException($"That isn’t a link from Proton Calendar. {asked.Hint}", "calendar_link");
        _accounts.CheckLink(userId, link);
        var name = request.Name?.Trim();
        if (name?.Length > LongestName) throw new LibraryException($"Use a name of at most {LongestName} characters.", "invalid");
        try { await CalendarLink.ReadAsync(_http, link, null, null, cancellationToken); }
        catch (CalendarBusyException busy) { throw new LibraryException(busy.Message, "calendar_unreachable"); }
        // Only the site is kept in the clear, to say where it's from: anybody with the whole of it can read the calendar.
        return _accounts.Add(userId, provider, link.Host, link.AbsoluteUri, name: string.IsNullOrEmpty(name) ? null : name);
    }

    /// <summary>Finishes signing in through Google with the address the browser came back to, and keeps the account.</summary>
    public Task<GoogleConnection> FinishGoogleAsync(string userId, string? address, string? state, CancellationToken cancellationToken) =>
        _google.FinishAsync(userId, address, state, async (tokens, app, stop) =>
        {
            string? whose = null;
            try
            {
                if (!tokens.Scopes.Contains(GoogleSignIn.Read)) throw new LibraryException(GoogleApi.Unticked, "calendar_sign_in");
                if (tokens.Refresh is not { } refresh)
                    throw new LibraryException("Google didn’t let Uncloud stay signed in. Connect Google again.", "calendar_sign_in");
                whose = await new GoogleApi(_http, (_, _) => Task.FromResult(tokens.Access)).AddressAsync(stop);
                lock (_accountChanges)
                {
                    // Connected already, it's connected again: with a new token, which may be from the other of Uncloud's apps.
                    var here = _accounts.For(userId).FirstOrDefault(account => account.Kind == CalendarKind.Google
                        && account.Address.Equals(whose, StringComparison.OrdinalIgnoreCase));
                    return here is not null
                        ? new GoogleConnection(_accounts.Renew(here, refresh, null, app.Kind), Added: false)
                        : new GoogleConnection(_accounts.Add(userId, CalendarProviders.Find(CalendarProviders.Google)!, whose, refresh, googleApp: app.Kind), Added: true);
                }
            }
            catch (Exception error)
            {
                // Signed in and not kept, it isn't left signed in, unless that would end a sign-in that is.
                var leaving = Leaving(whose, tokens.Refresh ?? tokens.Access);
                // It may be the database that went wrong. Google is told all the same, if only once.
                try { _accounts.Leave(leaving); }
                catch (SqliteException) { }
                await TakeBackAsync(leaving, CancellationToken.None);
                throw error switch
                {
                    CalendarRefusedException refused => new LibraryException(refused.Message, "calendar_sign_in"),
                    CalendarBusyException busy => new LibraryException(busy.Message, "calendar_unreachable"),
                    _ => error,
                };
            }
        }, cancellationToken);

    /// <summary>
    /// Forgets an account of this person's, and tells Google it's done with. Its copy is the engine's to stop and throw
    /// away. Nothing is deleted from its provider.
    /// </summary>
    internal async Task ForgetAsync(CalendarAccount account)
    {
        if (account.Kind != CalendarKind.Google)
        {
            if (!_accounts.Remove(account.UserId, account.Id)) throw CalendarAccountStore.Missing();
            return;
        }

        await _google.GrantChanges.WaitAsync();
        try
        {
            List<GoogleLeaving> leaving;
            lock (_accountChanges)
            {
                leaving = Leaving([account]);
                if (!_accounts.Remove(account.UserId, account.Id)) throw CalendarAccountStore.Missing();
            }
            await TakeBackAsync(leaving);
        }
        finally { _google.GrantChanges.Release(); }
    }

    /// <summary>
    /// Deletes somebody after writing down their Google grants. Returns any revocation work to do after local cleanup.
    /// </summary>
    internal Func<Task>? Leave(string userId, Action deleteAccount)
    {
        List<string> pending;
        lock (_accountChanges)
        {
            pending = Leaving(_accounts.For(userId).Where(account => account.Kind == CalendarKind.Google))
                .Select(leaving => leaving.Id).ToList();
            deleteAccount();
        }
        return pending.Count == 0 ? null : () => TakeBackAfterLeavingAsync(pending);
    }

    private async Task TakeBackAfterLeavingAsync(IReadOnlyList<string> pending)
    {
        await _google.GrantChanges.WaitAsync();
        try
        {
            // The background retry may already have dealt with some of these while this waited.
            var leaving = pending.SelectMany(id => _accounts.Leaving(id)).ToList();
            await TakeBackAsync(leaving);
        }
        catch (SqliteException) { /* Still queued for the background retry. */ }
        finally { _google.GrantChanges.Release(); }
    }

    /// <summary>
    /// Tries again to tell Google about every sign-in it couldn't be told of, and forgets any that has waited too long.
    /// Returns how many those were.
    /// </summary>
    internal async Task<int> TakeBackLeftAsync(CancellationToken cancellationToken)
    {
        await _google.GrantChanges.WaitAsync(cancellationToken);
        try
        {
            var now = _options.Clock.GetUtcNow();
            var late = _accounts.Leaving().ToLookup(leaving => now - leaving.Since > _options.RevokeFor);
            foreach (var leaving in late[true]) _accounts.Left(leaving.Id);
            await Task.WhenAll(late[false].Select(leaving => TakeBackAsync(leaving, cancellationToken)));
            return late[true].Count();
        }
        finally { _google.GrantChanges.Release(); }
    }

    private GoogleLeaving Leaving(string? address, string token) =>
        new(Guid.NewGuid().ToString("N"), address, token, _options.Clock.GetUtcNow());

    /// <summary>
    /// Writes down the sign-ins to take back once these accounts have gone, while what unlocks them is still here. Should
    /// they not go after all, they're found still connected, and nothing is taken back.
    /// </summary>
    private List<GoogleLeaving> Leaving(IEnumerable<CalendarAccount> accounts)
    {
        var all = accounts.Select(account => (account.Address, Secret: _accounts.Secret(account))).Where(account => account.Secret is not null)
            .Select(account => Leaving(account.Address, account.Secret!)).ToList();
        foreach (var leaving in all) _accounts.Leave(leaving);
        return all;
    }

    private async Task TakeBackAsync(IEnumerable<GoogleLeaving> all) =>
        await Task.WhenAll(all.Select(leaving => TakeBackAsync(leaving, CancellationToken.None)));

    /// <summary>
    /// Takes one sign-in back, unless somebody here uses that Google account, when it goes with the last of theirs. Asked
    /// each time, and with <see cref="GoogleSignIn.GrantChanges"/> held: it may have been connected again meanwhile.
    /// </summary>
    private async Task TakeBackAsync(GoogleLeaving leaving, CancellationToken cancellationToken)
    {
        if (leaving.Token is null) return;
        try
        {
            lock (_accountChanges)
            {
                // A deletion may have written down this grant while its account was still here.
                if (_accounts.HasGoogle(leaving.Address))
                {
                    _accounts.Left(leaving.Id);
                    return;
                }
            }
            if (await _google.RevokeAsync(leaving.Token, cancellationToken)) _accounts.Left(leaving.Id);
        }
        // The account has gone already, which this mustn't undo. Still written down, it's tried again.
        catch (SqliteException) { }
    }

    /// <summary>The server somebody typed: a whole address, or only its name.</summary>
    private static Uri? Server(string? typed)
    {
        typed = typed?.Trim();
        if (string.IsNullOrEmpty(typed)) return null;
        if (!typed.Contains("://", StringComparison.Ordinal)) typed = "https://" + typed;
        if (!Uri.TryCreate(typed, UriKind.Absolute, out var url) || url.Host.Length == 0 || url.UserInfo.Length > 0)
            throw new LibraryException("That isn’t a server’s address. It looks like caldav.example.com.", "calendar_server");
        return url.Scheme == Uri.UriSchemeHttps ? new Uri(url.GetLeftPart(UriPartial.Path)) : throw CalendarHttp.NotSecure(url);
    }
}

/// <summary>A calendar kept by a link: the whole of it as one iCalendar file, read only.</summary>
internal static class CalendarLink
{
    /// <summary>A link somebody pasted, as an address to ask. Calendars' own webcal: is https by another name.</summary>
    public static Uri Parse(string? text)
    {
        text = (text ?? "").Trim().Trim('"', '<', '>');
        if (text.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) text = "https://" + text["webcal://".Length..];
        else if (text.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase)) text = "https://" + text["webcals://".Length..];
        if (!Uri.TryCreate(text, UriKind.Absolute, out var link) || link.Host.Length == 0 || link.Scheme is not ("https" or "http"))
            throw new LibraryException("Paste the calendar’s link, which starts with https:// or webcal://.", "calendar_link");
        return link.Scheme == Uri.UriSchemeHttps ? link : throw CalendarHttp.NotSecure(link);
    }

    public static bool IsProton(Uri link) =>
        link.Host.Equals("calendar.proton.me", StringComparison.OrdinalIgnoreCase)
        || link.Host.Equals("calendar.protonmail.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads it, or null when its site says it's the same as last time. Anything that isn't a calendar is refused, so a
    /// page saying a link has been turned off never reads as a calendar with nothing in it.
    /// </summary>
    public static async Task<(IcsFeed Feed, string? Tag, string? Modified)?> ReadAsync(CalendarHttp http, Uri link, string? tag, string? modified,
        CancellationToken cancellationToken)
    {
        var headers = new List<(string, string)> { ("Accept", "text/calendar, */*;q=0.5") };
        if (tag is not null) headers.Add(("If-None-Match", tag));
        if (modified is not null) headers.Add(("If-Modified-Since", modified));
        var answer = await http.SendAsync(new CalendarAsk(HttpMethod.Get, link) { Headers = headers }, link.Host, cancellationToken);
        if (answer.Status == HttpStatusCode.NotModified && (tag ?? modified) is not null) return null;
        if (answer.Status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            throw new CalendarBusyException($"{link.Host} asked Uncloud to wait before trying again.", answer.RetryAfter);
        if (answer.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new LibraryException("That link doesn’t open a calendar. It may have been turned off, or copied without all of it.", "calendar_link");
        if (!answer.Ok) throw new LibraryException($"{link.Host} returned error {(int)answer.Status}. Try again in a moment.", "calendar_unreachable");
        return CalendarText.Split(answer.Body) is { } feed
            ? (feed, answer.Tag, answer.Modified)
            : throw new LibraryException("That link doesn’t open a calendar. Copy the calendar’s iCal address, which usually ends in .ics.", "calendar_link");
    }
}
