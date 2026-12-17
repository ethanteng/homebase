using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Homebase.Core.Calendar;

/// <summary>An event on a CalDAV server: where it is, as the server writes that, and its tag.</summary>
/// <param name="Key">Where it is, written the one way, since a server can write it one way here and another there.</param>
internal sealed record DavEntry(string Key, string Href, string? Tag);

/// <summary>The calendars of an account, as its server lists them.</summary>
/// <param name="Unsure">
/// Where there's something the server couldn't say enough about just now to know whether it's a calendar, or which: not
/// one to read, nor, when it's one already copied, one that's gone.
/// </param>
internal sealed record DavCalendars(IReadOnlyList<FoundCalendar> Found, IReadOnlyList<string> Unsure);

/// <summary>What changed in a calendar since a token.</summary>
internal sealed record DavChanges(IReadOnlyList<DavEntry> Changed, IReadOnlyList<string> Gone, string? Token);

/// <summary>
/// Reading somebody's calendars over CalDAV (RFC 4791), signed in to with an app password: finding them, from the
/// account's principal to its calendar home to each calendar in it, and then each calendar's events, by what changed
/// where the server says (RFC 6578) and by their tags where it doesn't. And writing one event at a time
/// (<see cref="CalDavWriting"/>), only ever over the version of it that was read.
/// </summary>
internal sealed class CalDav(CalendarHttp http, CalendarProvider provider, Uri server, string username, string password)
{
    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace Cal = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace Cs = "http://calendarserver.org/ns/";

    private static readonly HttpMethod PropFind = new("PROPFIND");
    private static readonly HttpMethod Report = new("REPORT");

    private readonly AuthenticationHeaderValue _signIn =
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));

    /// <summary>What to call the server in words: the service, or the server somebody typed.</summary>
    private string Name => provider.Id == CalendarProviders.Custom ? server.Host : provider.Name;

    /// <summary>
    /// Finds where the account's calendars are, and the person's addresses there. From the server's own address, or the
    /// place every server is meant to answer at (<c>/.well-known/caldav</c>, RFC 6764).
    /// </summary>
    public async Task<StoredAccount> FindAsync(string address, CancellationToken cancellationToken)
    {
        // What was typed first, when it says where on the server.
        var starts = new List<Uri>();
        if (server.AbsolutePath != "/") starts.Add(server);
        starts.Add(new Uri(server, "/.well-known/caldav"));
        starts.Add(new Uri(server, "/"));

        foreach (var start in starts)
        {
            var answer = await AskAsync(PropFind, start, 0, Properties("<d:current-user-principal/><c:calendar-home-set/><d:resourcetype/>"), cancellationToken);
            if (!answer.Ok || Parse(answer) is not { Count: > 0 } found) continue;
            var here = found[0];
            var principal = Hrefs(here, Dav + "current-user-principal", answer.Url).FirstOrDefault();
            var homes = Hrefs(here, Cal + "calendar-home-set", answer.Url);
            IReadOnlyList<string> addresses = [];
            if (principal is not null)
            {
                var about = await AskAsync(PropFind, principal, 0, Properties("<c:calendar-home-set/><c:calendar-user-address-set/>"), cancellationToken);
                if (about.Ok && Parse(about) is { Count: > 0 } said)
                {
                    if (Hrefs(said[0], Cal + "calendar-home-set", about.Url) is { Count: > 0 } theirs) homes = theirs;
                    addresses = Addresses(said[0]);
                }
            }
            // Somebody can type in the address of their calendars themselves.
            else if (homes.Count == 0 && start == server && here.Is(Dav + "collection")) homes = [answer.Url];
            if (homes.Count == 0) continue;
            return new StoredAccount([.. addresses.Prepend(address).Distinct(StringComparer.OrdinalIgnoreCase)], homes);
        }
        throw new LibraryException($"Uncloud couldn’t find any calendars at {server.Host}. Check the server your calendar service says to use " +
                                   "for CalDAV.", "calendar_server");
    }

    /// <summary>Every calendar of events in the account, or null when its home isn't where it was.</summary>
    public async Task<DavCalendars?> CalendarsAsync(IReadOnlyList<Uri> homes, CancellationToken cancellationToken)
    {
        var calendars = new List<FoundCalendar>();
        var unsure = new HashSet<string>(StringComparer.Ordinal);
        foreach (var home in homes)
        {
            var answer = await AskAsync(PropFind, home, 1, Properties(
                "<d:resourcetype/><d:displayname/><d:owner/><d:current-user-principal/><d:current-user-privilege-set/><d:sync-token/>" +
                "<s:getctag/><c:supported-calendar-component-set/><c:calendar-timezone/>"), cancellationToken);
            if (answer.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden or HttpStatusCode.MethodNotAllowed) return null;
            foreach (var each in Read(answer))
            {
                if (each.Status is 404 or 410) continue;
                var place = new Uri(answer.Url, each.Href);
                var typed = each.Property(Dav + "resourcetype") is not null;
                // A subscription to a calendar elsewhere has nothing in it here, only where it is.
                if (typed && (!each.Is(Cal + "calendar") || each.Is(Cs + "subscribed"))) continue;
                // What it is, or what it's called and whose it is, went wrong. The others in the account are no worse for it.
                if (!typed || each.Broken || each.Status is >= 300)
                {
                    unsure.Add(Same(place));
                    continue;
                }
                if (each.Property(Cal + "supported-calendar-component-set") is { } kinds && kinds.Elements(Cal + "comp").Any()
                    && kinds.Elements(Cal + "comp").All(kind => !"VEVENT".Equals((string?)kind.Attribute("name"), StringComparison.OrdinalIgnoreCase)))
                    continue;
                var owner = Hrefs(each, Dav + "owner", answer.Url).FirstOrDefault();
                var me = Hrefs(each, Dav + "current-user-principal", answer.Url).FirstOrDefault();
                var mine = !each.Is(Cs + "shared") && (owner is null || me is null || Key(owner.AbsolutePath) == Key(me.AbsolutePath));
                calendars.Add(new FoundCalendar(Same(place), Text(each, Dav + "displayname") ?? "Calendar",
                    ZoneOf(Text(each, Cal + "calendar-timezone")), mine, Writable(each.Property(Dav + "current-user-privilege-set")),
                    Token: Text(each, Dav + "sync-token"), Tag: Text(each, Cs + "getctag"),
                    Whose: !mine ? Whose.Others : owner is null || me is null ? Whose.Seems : Whose.Theirs));
            }
        }
        if (calendars.Count == 0 && unsure.Count > 0)
            throw new LibraryException($"{Name} couldn’t list your calendars just now. Try again in a moment.", "calendar_unreachable");
        return new DavCalendars([.. calendars.DistinctBy(calendar => calendar.Remote, StringComparer.Ordinal)], [.. unsure]);
    }

    /// <summary>What changed in a calendar since a token, or null when the server won't say from there.</summary>
    public async Task<DavChanges?> ChangesAsync(string calendar, string token, CancellationToken cancellationToken)
    {
        var url = new Uri(calendar);
        var changed = new Dictionary<string, DavEntry>(StringComparer.Ordinal);
        var gone = new HashSet<string>(StringComparer.Ordinal);
        // A server can give what changed a part at a time, each with a token to go on from.
        for (var part = 0; part < 1000; part++)
        {
            // Depth 0, which RFC 6578 asks for: how far down to look is in sync-level.
            var answer = await AskAsync(Report, url, 0,
                $"<d:sync-collection xmlns:d=\"DAV:\"><d:sync-token>{Escape(token)}</d:sync-token><d:sync-level>1</d:sync-level>" +
                "<d:prop><d:getetag/></d:prop></d:sync-collection>", cancellationToken);
            // A token it no longer knows (RFC 6578 says 403 or 409), or a report it doesn't do after all.
            if ((int)answer.Status is >= 400 and < 500 or 501) return null;
            var said = Read(answer, out var root);
            var more = false;
            foreach (var each in said)
            {
                var key = Key(new Uri(answer.Url, each.Href).AbsolutePath);
                if (key == Key(url.AbsolutePath))
                {
                    more |= each.Status == (int)HttpStatusCode.InsufficientStorage;
                    continue;
                }
                if (each.Status is 404 or 410)
                {
                    gone.Add(key);
                    changed.Remove(key);
                }
                else
                {
                    // One it went wrong finding out about changed all the same, and is asked for with the rest. Passed
                    // over, it would never be heard of again: the next token is from after it.
                    changed[key] = new DavEntry(key, each.Href, Text(each, Dav + "getetag"));
                    gone.Remove(key);
                }
            }
            var next = (string?)root.Element(Dav + "sync-token");
            if (string.IsNullOrEmpty(next)) return null;
            if (!more || next == token) return new DavChanges([.. changed.Values], [.. gone], next);
            token = next;
        }
        return null;
    }

    /// <summary>
    /// Every event in a calendar, with its tag and not what it says. One the server went wrong finding out about is
    /// there, without a tag: only one it doesn't list, or says is gone, isn't.
    /// </summary>
    public async Task<IReadOnlyList<DavEntry>> EntriesAsync(string calendar, CancellationToken cancellationToken)
    {
        var url = new Uri(calendar);
        var answer = await AskAsync(Report, url, 1,
            "<c:calendar-query xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:prop><d:getetag/></d:prop>" +
            "<c:filter><c:comp-filter name=\"VCALENDAR\"><c:comp-filter name=\"VEVENT\"/></c:comp-filter></c:filter></c:calendar-query>",
            cancellationToken);
        return [.. Read(answer).Where(each => each.Status is not (404 or 410))
            .Select(each => new DavEntry(Key(new Uri(answer.Url, each.Href).AbsolutePath), each.Href, Text(each, Dav + "getetag")))
            .Where(entry => entry.Key != Key(url.AbsolutePath))
            .DistinctBy(entry => entry.Key, StringComparer.Ordinal)];
    }

    /// <summary>
    /// What these events say, and which have gone meanwhile. One in neither is one the server couldn't give just now,
    /// which says nothing about whether it's there.
    /// </summary>
    public async Task<(IReadOnlyList<(string Key, string? Tag, string Body)> Events, IReadOnlyList<string> Gone)> EventsAsync(string calendar, IReadOnlyCollection<DavEntry> entries,
        CancellationToken cancellationToken)
    {
        var answer = await AskAsync(Report, new Uri(calendar), 1,
            "<c:calendar-multiget xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:prop><d:getetag/><c:calendar-data/></d:prop>" +
            string.Concat(entries.Select(entry => $"<d:href>{Escape(entry.Href)}</d:href>")) + "</c:calendar-multiget>", cancellationToken);
        var events = new List<(string, string?, string)>();
        var gone = new List<string>();
        foreach (var each in Read(answer))
        {
            var key = Key(new Uri(answer.Url, each.Href).AbsolutePath);
            if (Text(each, Cal + "calendar-data") is { } body) events.Add((key, Text(each, Dav + "getetag"), body));
            else if (each.Status is 404 or 410) gone.Add(key);
        }
        return (events, gone);
    }

    /// <summary>Where a new event goes in a calendar, as its key.</summary>
    public static string PlaceFor(string calendar, string id) => Key(new Uri(new Uri(calendar), id + ".ics").AbsolutePath);

    /// <summary>
    /// Writes an event: over the one with this tag, or, without one, where there's none yet. False when that isn't what's
    /// there: somebody changed it, or there's one already.
    /// </summary>
    public async Task<bool> WriteAsync(string calendar, string key, string? tag, string body, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(new CalendarAsk(HttpMethod.Put, new Uri(new Uri(calendar), key))
        {
            Body = body,
            ContentType = "text/calendar; charset=utf-8",
            Headers = [tag is null ? ("If-None-Match", "*") : ("If-Match", tag)],
        }, cancellationToken);
        if (answer.Status == HttpStatusCode.PreconditionFailed) return false;
        if (answer.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone && tag is not null) return false;
        return answer.Ok ? true : throw NotWritten(answer);
    }

    /// <summary>Deletes an event, if it's still the one with this tag. One that's gone already is as good; false when it's changed.</summary>
    /// <param name="tell">Whether whoever asked the person to it hears that they're not coming, from a server that tells them (RFC 6638).</param>
    public async Task<bool> DeleteAsync(string calendar, string key, string tag, CancellationToken cancellationToken, bool tell = true)
    {
        var answer = await SendAsync(new CalendarAsk(HttpMethod.Delete, new Uri(new Uri(calendar), key))
        {
            Headers = tell ? [("If-Match", tag)] : [("If-Match", tag), ("Schedule-Reply", "F")],
        }, cancellationToken);
        if (answer.Status == HttpStatusCode.PreconditionFailed) return false;
        return answer.Ok || answer.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone ? true : throw NotWritten(answer);
    }

    /// <summary>The server's no. Its own trouble, a 5xx, says nothing about whether it did it before that.</summary>
    private LibraryException NotWritten(CalendarAnswer answer) => answer.Status switch
    {
        HttpStatusCode.Forbidden or HttpStatusCode.MethodNotAllowed => new($"{Name} didn’t let Uncloud change that calendar.", "calendar_refused"),
        HttpStatusCode.InsufficientStorage => new($"There isn’t room in {Name} for that.", "calendar_refused"),
        _ => new($"{Name} returned error {(int)answer.Status} when Uncloud wrote to your calendar.",
            (int)answer.Status >= 500 ? "calendar_unreachable" : "calendar_refused"),
    };

    private Task<CalendarAnswer> AskAsync(HttpMethod method, Uri url, int depth, string body, CancellationToken cancellationToken) =>
        SendAsync(new CalendarAsk(method, url)
        {
            Body = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + body,
            Headers = [("Depth", depth.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("Prefer", "return=minimal")],
        }, cancellationToken);

    private async Task<CalendarAnswer> SendAsync(CalendarAsk ask, CancellationToken cancellationToken)
    {
        var url = ask.Url;
        // A server's own answers lead from one address to the next, and a password goes only to the service it's for.
        if (url.Scheme != Uri.UriSchemeHttps) throw CalendarHttp.NotSecure(url);
        if (!AllowsSignIn(url))
            throw new LibraryException($"{Name} says your calendars are at another site, {url.Authority}, so Uncloud didn’t sign in there. " +
                                       "If that’s right, enter it as the server.", "calendar_server");
        var answer = await http.SendAsync(ask with { SignIn = _signIn, AllowsSignIn = AllowsSignIn }, Name, cancellationToken);
        if (answer.Status == HttpStatusCode.Unauthorized)
            throw new CalendarRefusedException($"{Name} didn’t accept that address and password. {provider.Hint}");
        if (answer.Status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            throw new CalendarBusyException($"{Name} asked Uncloud to wait before trying again.", answer.RetryAfter,
                rejected: answer.Status == HttpStatusCode.TooManyRequests);
        return answer;
    }

    private bool AllowsSignIn(Uri url) => CalendarHttp.SameOrigin(server, url)
        || (provider.Id == CalendarProviders.ICloud && IsICloudOrigin(server) && IsICloudOrigin(url));

    /// <summary>Whether an address is one of iCloud's calendar servers: the one to start from, or a numbered one it sends accounts to.</summary>
    internal static bool IsICloudOrigin(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort) return false;
        var host = url.IdnHost;
        if (host.Equals("caldav.icloud.com", StringComparison.OrdinalIgnoreCase)) return true;
        const string suffix = "-caldav.icloud.com";
        if (host.Length <= suffix.Length + 1 || host[0] != 'p' || !host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return false;
        return host.AsSpan(1, host.Length - suffix.Length - 1).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    private static string Properties(string names) =>
        $"<d:propfind xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\" xmlns:s=\"http://calendarserver.org/ns/\"><d:prop>{names}</d:prop></d:propfind>";

    private static string Escape(string text) => new XText(text).ToString();

    /// <summary>One thing a server's answer is about: where it is, how that went when it says, and what it said of it.</summary>
    /// <param name="Broken">Whether the server went wrong finding out about it.</param>
    private sealed record Part(string Href, int? Status, IReadOnlyDictionary<XName, XElement> Properties, bool Broken)
    {
        public XElement? Property(XName name) => Properties.GetValueOrDefault(name);
        public bool Is(XName type) => Property(Dav + "resourcetype")?.Element(type) is not null;
    }

    private IReadOnlyList<Part> Read(CalendarAnswer answer) => Read(answer, out _);

    /// <summary>The parts of an answer that ought to be one, or what it was instead, in words.</summary>
    private IReadOnlyList<Part> Read(CalendarAnswer answer, out XElement root)
    {
        if (!answer.Ok)
            throw new LibraryException($"{Name} returned error {(int)answer.Status} when Uncloud asked for your calendars.", "calendar_unreachable");
        return Parse(answer, out root) ?? throw new LibraryException(
            $"{Name} didn’t respond like a calendar server. Check the server your calendar service says to use for CalDAV.", "calendar_server");
    }

    private static IReadOnlyList<Part>? Parse(CalendarAnswer answer) => Parse(answer, out _);

    private static IReadOnlyList<Part>? Parse(CalendarAnswer answer, out XElement root)
    {
        root = new XElement("none");
        try
        {
            // Nothing in it is fetched or expanded, whatever it declares.
            using var reader = XmlReader.Create(new StringReader(answer.Body.TrimStart()),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false });
            root = XElement.Load(reader);
        }
        catch (XmlException) { return null; }
        if (root.Name != Dav + "multistatus") return null;
        var parts = new List<Part>();
        foreach (var response in root.Elements(Dav + "response"))
        {
            if (((string?)response.Element(Dav + "href"))?.Trim() is not { Length: > 0 } href || !Uri.TryCreate(answer.Url, href, out _)) continue;
            var properties = new Dictionary<XName, XElement>();
            foreach (var found in response.Elements(Dav + "propstat").Where(found => Status(found) is null or (>= 200 and < 300)))
                foreach (var property in found.Elements(Dav + "prop").Elements()) properties.TryAdd(property.Name, property);
            parts.Add(new Part(href, Status(response), properties,
                response.Elements(Dav + "propstat").Append(response).Any(said => Status(said) is >= 500 and not (int)HttpStatusCode.InsufficientStorage)));
        }
        return parts;
    }

    /// <summary>The number in "HTTP/1.1 404 Not Found", or null where there's none.</summary>
    private static int? Status(XElement element) =>
        ((string?)element.Element(Dav + "status"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, var number, ..]
        && int.TryParse(number, out var status) ? status : null;

    private static string? Text(Part part, XName name) =>
        part.Property(name)?.Value is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private static IReadOnlyList<Uri> Hrefs(Part part, XName name, Uri from) =>
        [.. (part.Property(name)?.Elements(Dav + "href") ?? []).Select(href => Uri.TryCreate(from, href.Value.Trim(), out var url) ? url : null).OfType<Uri>()];

    private static IReadOnlyList<string> Addresses(Part part) =>
        [.. (part.Property(Cal + "calendar-user-address-set")?.Elements(Dav + "href") ?? []).Select(href => href.Value.Trim())
            .Where(href => href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && href.Length > 7)
            .Select(href => Uri.UnescapeDataString(href[7..]))];

    /// <summary>Whether the person can write to a calendar. One whose server doesn't say is taken to be theirs to.</summary>
    private static bool Writable(XElement? privileges) => privileges is null || privileges.Elements(Dav + "privilege").Elements()
        .Any(privilege => privilege.Name == Dav + "all" || privilege.Name == Dav + "write" || privilege.Name == Dav + "write-content"
                          || privilege.Name == Dav + "bind");

    private static string? ZoneOf(string? definition)
    {
        if (definition is null) return null;
        var id = definition.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.StartsWith("TZID:", StringComparison.OrdinalIgnoreCase));
        return CalendarZones.Named(id?[5..]);
    }

    private static string Same(Uri place) => new Uri(place, Key(place.AbsolutePath)).AbsoluteUri;

    /// <summary>A path written the one way: "a@b.ics" and "a%40b.ics" are one place.</summary>
    private static string Key(string path) => string.Join('/', path.Split('/').Select(part => Uri.EscapeDataString(Uri.UnescapeDataString(part))));
}
