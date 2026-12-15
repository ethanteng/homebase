using System.Net;
using System.Text;
using System.Xml.Linq;

namespace Homebase.Tests.Calendar;

/// <summary>A calendar on the test server: its events, and every change to them in order, as a server keeps them.</summary>
internal sealed class TestDavCalendar(string name)
{
    private readonly List<(int At, string File)> _log = [];

    public string Name { get; set; } = name;
    public Dictionary<string, (string Tag, string Body)> Events { get; } = new(StringComparer.Ordinal);
    public string Components { get; init; } = "VEVENT";
    public string? Owner { get; init; }
    public bool ReadOnly { get; init; }
    public bool Subscribed { get; init; }
    public bool ResourceTypeForbidden { get; set; }
    public string? Zone { get; init; }
    public int Version { get; private set; } = 1;

    public TestDavCalendar Put(string file, string body)
    {
        Version++;
        Events[file] = ($"\"{Version}\"", body);
        _log.Add((Version, file));
        return this;
    }

    public void Delete(string file)
    {
        Version++;
        Events.Remove(file);
        _log.Add((Version, file));
    }

    public IReadOnlyList<(int At, string File)> Since(int version) => [.. _log.Where(change => change.At > version)
        .GroupBy(change => change.File).Select(group => group.Last()).OrderBy(change => change.At)];
}

/// <summary>
/// A small CalDAV server (RFC 4791), laid out as iCloud's is: signed in to at one address, with the account's calendars
/// at another. What it offers can be turned off, to be as servers that don't.
/// </summary>
internal sealed class TestCalDav(string host = "caldav.icloud.com", string? homeHost = "p52-caldav.icloud.com") : ITestSite
{
    /// <summary>Moves the account's calendars to another of the service's servers.</summary>
    public void Move(string to) => homeHost = to;

    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace Cal = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace Cs = "http://calendarserver.org/ns/";

    public string Address { get; } = "someone@icloud.com";
    public string Password { get; set; } = "abcd-efgh-ijkl-mnop";
    public Dictionary<string, TestDavCalendar> Calendars { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether it says what changed since a token (sync-collection).</summary>
    public bool OffersChanges { get; set; } = true;
    /// <summary>Whether each calendar has a mark that changes when it does (getctag).</summary>
    public bool OffersMarks { get; set; } = true;
    /// <summary>Tokens from before this it has forgotten.</summary>
    public int Forgotten { get; set; }
    /// <summary>The most changes it gives at once, as a part of them.</summary>
    public int? ChangesAtOnce { get; set; }
    /// <summary>How many of the next requests it refuses the password of, right as it is.</summary>
    public int Refusing { get; set; }
    /// <summary>Events it goes wrong on, whatever it's asked of them, by their files' names.</summary>
    public HashSet<string> Broken { get; } = new(StringComparer.Ordinal);
    /// <summary>How many of the next listings of a calendar it answers with nothing, for no reason.</summary>
    public int Blank { get; set; }
    /// <summary>Where the account's calendars are, which iCloud can change.</summary>
    public string Home { get; set; } = "/1234/calendars/";
    /// <summary>Somewhere else a sign-in is sent.</summary>
    public string? WellKnown { get; set; }
    /// <summary>When set, how it answers a request the test picks, in place of itself.</summary>
    public Func<TestRequest, HttpResponseMessage?>? Instead { get; set; }

    public bool Serves(string asked) => asked == host || (homeHost is not null && asked.EndsWith("-caldav.icloud.com", StringComparison.Ordinal));

    public HttpResponseMessage Answer(TestRequest request)
    {
        if (Instead?.Invoke(request) is { } instead) return instead;
        var signIn = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Address}:{Password}"));
        if (request.SignIn != signIn || Refusing-- > 0) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        if (Refusing < 0) Refusing = 0;

        if (request.Path == "/.well-known/caldav")
        {
            if (WellKnown is null) return new HttpResponseMessage(HttpStatusCode.NotFound);
            var moved = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
            moved.Headers.Location = new Uri(WellKnown, UriKind.RelativeOrAbsolute);
            return moved;
        }
        var body = request.Body.Length > 0 && request.Method != "PUT" ? XElement.Parse(request.Body[request.Body.IndexOf("?>", StringComparison.Ordinal)..][2..]) : null;
        if (request.Method == "PROPFIND" && request.Path is "/" or "/principal")
            return Many(new XElement(Dav + "response", new XElement(Dav + "href", request.Path),
                Properties(new XElement(Dav + "current-user-principal", new XElement(Dav + "href", "/1234/principal/")))));
        if (request.Method == "PROPFIND" && request.Path == "/1234/principal/")
            return Many(new XElement(Dav + "response", new XElement(Dav + "href", request.Path), Properties(
                new XElement(Cal + "calendar-home-set", new XElement(Dav + "href", homeHost is null ? Home : $"https://{homeHost}:443{Home}")),
                new XElement(Cal + "calendar-user-address-set", new XElement(Dav + "href", $"mailto:{Address}"),
                    new XElement(Dav + "href", "mailto:Someone%40me.com"), new XElement(Dav + "href", "/1234/principal/")))));
        if (homeHost is not null && request.Url.Host != homeHost) return new HttpResponseMessage(HttpStatusCode.NotFound);
        if (request.Method == "PROPFIND" && request.Path == Home)
        {
            Assert.Equal("1", request.Depth);
            return Many([new XElement(Dav + "response", new XElement(Dav + "href", Home), Properties(
                    new XElement(Dav + "resourcetype", new XElement(Dav + "collection")))),
                .. Calendars.Select(entry => Describe(Home + entry.Key + "/", entry.Value))]);
        }
        if (request.Method is "PUT" or "DELETE" && request.Path.StartsWith(Home, StringComparison.Ordinal)
            && request.Path[Home.Length..].Split('/') is [var name, var file] && Calendars.TryGetValue(name, out var into))
            return Write(request, into, Uri.UnescapeDataString(file));
        if (request.Method != "REPORT" || !request.Path.StartsWith(Home, StringComparison.Ordinal)
            || !Calendars.TryGetValue(request.Path[Home.Length..].TrimEnd('/'), out var calendar))
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        return body!.Name.LocalName switch
        {
            "sync-collection" => Changes(request, calendar, body),
            "calendar-query" when Blank-- > 0 => Many(),
            "calendar-query" => Many([.. calendar.Events.Where(entry => entry.Value.Body.Contains("BEGIN:VEVENT", StringComparison.Ordinal))
                .Select(entry => Broken.Contains(entry.Key) ? Wrong(request.Path + entry.Key) : Entry(request.Path + entry.Key, entry.Value.Tag, null))]),
            "calendar-multiget" => Many([.. body.Elements(Dav + "href").Select(href =>
            {
                var file = Uri.UnescapeDataString(href.Value[request.Path.Length..]);
                if (Broken.Contains(file)) return Wrong(href.Value);
                return calendar.Events.TryGetValue(file, out var found)
                    ? Entry(href.Value, found.Tag, found.Body)
                    : new XElement(Dav + "response", new XElement(Dav + "href", href.Value), new XElement(Dav + "status", "HTTP/1.1 404 Not Found"));
            })]),
            _ => new HttpResponseMessage(HttpStatusCode.NotImplemented),
        };
    }

    /// <summary>Writing an event, or deleting one: only over the version it was asked to be, as a server that has tags does.</summary>
    private static HttpResponseMessage Write(TestRequest request, TestDavCalendar calendar, string file)
    {
        if (calendar.ReadOnly) return new HttpResponseMessage(HttpStatusCode.Forbidden);
        var there = calendar.Events.TryGetValue(file, out var found);
        if ((request.IfNoneMatch == "*" && there) || (request.IfMatch is { } over && (!there || found.Tag != over)))
            return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
        if (request.Method == "DELETE")
        {
            if (!there) return new HttpResponseMessage(HttpStatusCode.NotFound);
            calendar.Delete(file);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        Assert.Contains("BEGIN:VEVENT", request.Body, StringComparison.Ordinal);
        Assert.All(request.Body.Split("\r\n"), line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75, line));
        calendar.Put(file, request.Body);
        return new HttpResponseMessage(there ? HttpStatusCode.NoContent : HttpStatusCode.Created);
    }

    private HttpResponseMessage Changes(TestRequest request, TestDavCalendar calendar, XElement body)
    {
        Assert.Equal("0", request.Depth);
        var token = int.Parse(body.Element(Dav + "sync-token")!.Value.Split('/')[^1], System.Globalization.CultureInfo.InvariantCulture);
        if (!OffersChanges || token < Forgotten) return new HttpResponseMessage(HttpStatusCode.Forbidden);
        var changes = calendar.Since(token);
        var part = ChangesAtOnce is { } most && changes.Count > most ? changes.Take(most).ToList() : changes;
        var parts = part.Select(change => Broken.Contains(change.File) ? Wrong(request.Path + change.File) : calendar.Events.TryGetValue(change.File, out var found)
            ? Entry(request.Path + change.File, found.Tag, null)
            : new XElement(Dav + "response", new XElement(Dav + "href", request.Path + change.File),
                new XElement(Dav + "status", "HTTP/1.1 404 Not Found"))).ToList();
        if (part.Count < changes.Count)
            parts.Add(new XElement(Dav + "response", new XElement(Dav + "href", request.Path),
                new XElement(Dav + "status", "HTTP/1.1 507 Insufficient Storage")));
        return Many([.. parts, new XElement(Dav + "sync-token", Token(part.Count < changes.Count ? part[^1].At : calendar.Version))]);
    }

    private static XElement Wrong(string href) => new(Dav + "response", new XElement(Dav + "href", href),
        new XElement(Dav + "status", "HTTP/1.1 500 Internal Server Error"));

    private static string Token(int version) => $"http://test/sync/{version}";

    private XElement Describe(string href, TestDavCalendar calendar)
    {
        var type = new XElement(Dav + "resourcetype", new XElement(Dav + "collection"), new XElement(Cal + "calendar"));
        if (calendar.Subscribed) type = new XElement(Dav + "resourcetype", new XElement(Dav + "collection"), new XElement(Cal + "calendar"), new XElement(Cs + "subscribed"));
        else if (calendar.Owner is not null) type.Add(new XElement(Cs + "shared"));
        var privileges = calendar.ReadOnly ? new[] { "read" } : ["read", "write"];
        var properties = new List<XElement>
        {
            new(Dav + "displayname", calendar.Name),
            new(Dav + "owner", new XElement(Dav + "href", calendar.Owner ?? "/1234/principal/")),
            new(Dav + "current-user-principal", new XElement(Dav + "href", "/1234/principal/")),
            new(Dav + "current-user-privilege-set", privileges.Select(name => new XElement(Dav + "privilege", new XElement(Dav + name)))),
            new(Cal + "supported-calendar-component-set", new XElement(Cal + "comp", new XAttribute("name", calendar.Components))),
        };
        if (!calendar.ResourceTypeForbidden) properties.Add(type);
        if (calendar.Zone is not null)
            properties.Add(new XElement(Cal + "calendar-timezone", $"BEGIN:VCALENDAR\r\nBEGIN:VTIMEZONE\r\nTZID:{calendar.Zone}\r\nEND:VTIMEZONE\r\nEND:VCALENDAR\r\n"));
        if (OffersMarks) properties.Add(new XElement(Cs + "getctag", $"mark-{calendar.Version}"));
        if (OffersChanges) properties.Add(new XElement(Dav + "sync-token", Token(calendar.Version)));
        return new XElement(Dav + "response", new XElement(Dav + "href", href), Properties([.. properties]),
            calendar.ResourceTypeForbidden ? new XElement(Dav + "propstat", new XElement(Dav + "prop", new XElement(Dav + "resourcetype")),
                new XElement(Dav + "status", "HTTP/1.1 403 Forbidden")) : null,
            new XElement(Dav + "propstat", new XElement(Dav + "prop", new XElement(Cal + "calendar-description")), new XElement(Dav + "status", "HTTP/1.1 404 Not Found")));
    }

    private static XElement Entry(string href, string tag, string? body) => new(Dav + "response", new XElement(Dav + "href", href),
        Properties([new XElement(Dav + "getetag", tag), .. body is null ? Array.Empty<XElement>() : [new XElement(Cal + "calendar-data", body)]]));

    private static XElement Properties(params XElement[] properties) =>
        new(Dav + "propstat", new XElement(Dav + "prop", properties), new XElement(Dav + "status", "HTTP/1.1 200 OK"));

    private static HttpResponseMessage Many(params XElement[] parts) => TestInternet.Text(
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + new XElement(Dav + "multistatus", parts), "application/xml", HttpStatusCode.MultiStatus);

    /// <summary>An event as Apple's Calendar writes one.</summary>
    public static string Event(string uid, string start, string title, params string[] more) => string.Join("\r\n",
    [
        "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Apple Inc.//macOS 27.2//EN", "CALSCALE:GREGORIAN",
        "BEGIN:VEVENT", $"UID:{uid}", "DTSTAMP:20261201T000000Z", $"DTSTART{start}", $"SUMMARY:{title}", .. more, "END:VEVENT", "END:VCALENDAR", "",
    ]);
}
