using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Homebase.Tests.Calendar;

/// <summary>A calendar at the test's Google, with the version each of its events last changed at.</summary>
internal sealed class TestGoogleCalendar(string id, string name)
{
    public string Id { get; } = id;
    public string Name { get; set; } = name;
    public string Role { get; init; } = "owner";
    public bool Primary { get; init; }
    /// <summary>Whom Google says it belongs to, for a calendar that isn't somebody's first.</summary>
    public string? DataOwner { get; set; }
    public bool Selected { get; init; } = true;
    /// <summary>As Google's own calendars do: the token just given is refused (410).</summary>
    public bool RefusesTokens { get; set; }
    /// <summary>Tokens from before this are refused, as ones too old are.</summary>
    public int Forgotten { get; set; }
    public int Version { get; private set; } = 1;
    public Dictionary<string, (int At, JsonObject Event)> Events { get; } = new(StringComparer.Ordinal);

    public TestGoogleCalendar Put(string id, object start, object end, string title, object? more = null)
    {
        var json = new JsonObject
        {
            ["kind"] = "calendar#event", ["id"] = id, ["status"] = "confirmed", ["etag"] = $"\"{Version + 1}\"", ["summary"] = title,
            ["htmlLink"] = $"https://www.google.com/calendar/event?eid={id}",
            ["start"] = JsonSerializer.SerializeToNode(start), ["end"] = JsonSerializer.SerializeToNode(end),
        };
        if (more is not null)
            foreach (var (key, value) in JsonSerializer.SerializeToNode(more)!.AsObject().ToList()) json[key] = value?.DeepClone();
        return Put(json);
    }

    public TestGoogleCalendar Put(JsonObject json)
    {
        Events[json["id"]!.GetValue<string>()] = (++Version, json);
        return this;
    }

    /// <summary>Deletes an event, which Google goes on saying for those who ask what changed.</summary>
    public void Delete(string id) => Put(new JsonObject { ["kind"] = "calendar#event", ["id"] = id, ["status"] = "cancelled" });
}

/// <summary>
/// A stand-in for Google: signing in with PKCE, as either of Uncloud's apps, and the parts of its Calendar API that
/// Uncloud reads. As strict as Google is about which app a token is for, and a code being used once.
/// </summary>
internal sealed class TestGoogle : ITestSite
{
    public const string DesktopId = "desktop.apps.googleusercontent.com", DesktopSecret = "not-really-secret";
    public const string IosId = "1234-iphone.apps.googleusercontent.com";
    public const string Read = "https://www.googleapis.com/auth/calendar.readonly", Write = "https://www.googleapis.com/auth/calendar.events";

    private sealed record Code(string Client, string Challenge, string Redirect, string Scope);

    private readonly Dictionary<string, Code> _codes = new(StringComparer.Ordinal);
    /// <summary>Which app each refresh token was given to, and what it allows.</summary>
    private readonly Dictionary<string, (string Client, string Scope)> _refresh = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _access = new(StringComparer.Ordinal);
    private int _made;

    public string Address { get; set; } = "someone@gmail.com";
    public Dictionary<string, TestGoogleCalendar> Calendars { get; } = new(StringComparer.Ordinal);
    public int PageSize { get; set; } = 2500;
    public List<string> Revoked { get; } = [];
    /// <summary>What Google has emailed people about, as "POST id", "PATCH id" and "DELETE id".</summary>
    public List<string> Told { get; } = [];
    /// <summary>Whether it makes a Meet when it's asked to; null for an account it refuses the whole event for.</summary>
    public bool? MakesMeets { get; set; } = true;
    /// <summary>Whether it goes on making a Meet after it has answered.</summary>
    public bool MeetsLate { get; set; }
    public int Refreshes { get; private set; }
    /// <summary>When set, how it answers a request the test picks, in place of itself.</summary>
    public Func<TestRequest, HttpResponseMessage?>? Instead { get; set; }

    public TestGoogleCalendar Add(string id, string name, string role = "owner", bool primary = false, bool selected = true, bool refusesTokens = false) =>
        Calendars[id] = new TestGoogleCalendar(id, name)
        {
            Role = role, Primary = primary, Selected = selected, RefusesTokens = refusesTokens, DataOwner = primary ? null : role == "owner" ? Address : "somebody@gmail.com",
        };

    /// <summary>The person approving, on Google's page: the address the browser is then sent to.</summary>
    public string Approve(string page, string? scope = null)
    {
        var asked = Form(new Uri(page).Query.TrimStart('?'));
        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", page);
        Assert.Equal("code", asked["response_type"]);
        Assert.Equal("S256", asked["code_challenge_method"]);
        Assert.Equal("offline", asked["access_type"]);
        lock (this)
        {
            var code = $"4/0A-code-{++_made}";
            _codes[code] = new Code(asked["client_id"], asked["code_challenge"], asked["redirect_uri"], scope ?? asked["scope"]);
            return $"{asked["redirect_uri"]}?state={asked["state"]}&code={Uri.EscapeDataString(code)}&scope={Uri.EscapeDataString(scope ?? asked["scope"])}";
        }
    }

    /// <summary>The person taking Uncloud's access away, at their Google account.</summary>
    public void EndAccess()
    {
        lock (this)
        {
            _refresh.Clear();
            _access.Clear();
        }
    }

    /// <summary>Access tokens stopping before their time, as Google lets them.</summary>
    public void ExpireAccess()
    {
        lock (this) _access.Clear();
    }

    public bool Serves(string host) => host is "oauth2.googleapis.com" or "www.googleapis.com";

    public HttpResponseMessage Answer(TestRequest request)
    {
        if (Instead?.Invoke(request) is { } instead) return instead;
        if (request.Url.Host == "oauth2.googleapis.com") return request.Path == "/token" ? Token(Form(request.Body)) : Revoke(Form(request.Body)["token"]);
        if (request.SignIn is not { } signIn || !_access.TryGetValue(signIn["Bearer ".Length..], out var scope))
            return Error(HttpStatusCode.Unauthorized, "authError", "Invalid Credentials");
        if (!scope.Contains(Read, StringComparison.Ordinal)) return Error(HttpStatusCode.Forbidden, "insufficientPermissions", "Request had insufficient authentication scopes.");
        var query = Form(request.Url.Query.TrimStart('?'));
        var path = request.Url.AbsolutePath["/calendar/v3".Length..];
        if (path == "/calendars/primary") return Json(new { id = Address, summary = Address });
        if (path == "/users/me/calendarList")
            return Json(new
            {
                items = Calendars.Values.Select(calendar => new JsonObject
                {
                    ["id"] = calendar.Id, ["summary"] = calendar.Name, ["timeZone"] = "America/Los_Angeles", ["accessRole"] = calendar.Role,
                    ["primary"] = calendar.Primary ? true : null, ["selected"] = calendar.Selected ? true : null, ["dataOwner"] = calendar.DataOwner,
                }),
            });
        var parts = path.Split('/');
        if (parts is ["", "calendars", var id, "events"] && Calendars.TryGetValue(Uri.UnescapeDataString(id), out var found))
            return request.Method == "POST" ? Add(found, request, scope, query) : Events(found, query);
        if (parts is ["", "calendars", var of, "events", var one, "instances"] && Calendars.TryGetValue(Uri.UnescapeDataString(of), out var repeating))
            return Instances(repeating, Uri.UnescapeDataString(one), query["originalStart"]);
        if (parts is ["", "calendars", var its, "events", var which] && Calendars.TryGetValue(Uri.UnescapeDataString(its), out var calendar))
            return One(calendar, request, Uri.UnescapeDataString(which), scope, query);
        return Error(HttpStatusCode.NotFound, "notFound", "Not Found");
    }

    private HttpResponseMessage Add(TestGoogleCalendar calendar, TestRequest request, string scope, Dictionary<string, string> query)
    {
        if (!scope.Contains(Write, StringComparison.Ordinal)) return Error(HttpStatusCode.Forbidden, "insufficientPermissions", "Request had insufficient authentication scopes.");
        var json = JsonNode.Parse(request.Body)!.AsObject();
        var id = json["id"]!.GetValue<string>();
        Assert.Matches("^[a-v0-9]{5,1024}$", id);
        if (calendar.Events.ContainsKey(id)) return Error(HttpStatusCode.Conflict, "duplicate", "The requested identifier already exists.");
        if (json["conferenceData"] is JsonObject conference)
        {
            Assert.Equal("1", query["conferenceDataVersion"]);
            if (MakesMeets is null) return Error(HttpStatusCode.BadRequest, "invalid", "Invalid conference type value.");
            conference["createRequest"]!["status"] = new JsonObject { ["statusCode"] = MeetsLate ? "pending" : MakesMeets == true ? "success" : "failure" };
            if (MakesMeets == true && !MeetsLate)
            {
                json["hangoutLink"] = "https://meet.google.com/abc-defg-hij";
                conference["entryPoints"] = new JsonArray(new JsonObject { ["entryPointType"] = "video", ["uri"] = "https://meet.google.com/abc-defg-hij" });
            }
        }
        json["kind"] = "calendar#event";
        json["status"] = "confirmed";
        json["iCalUID"] = id + "@google.com";
        json["htmlLink"] = $"https://www.google.com/calendar/event?eid={id}";
        json["organizer"] = new JsonObject { ["email"] = Address, ["self"] = true };
        foreach (var guest in json["attendees"]?.AsArray() ?? []) guest!["responseStatus"] ??= "needsAction";
        return Kept(calendar, request, json, query);
    }

    private HttpResponseMessage One(TestGoogleCalendar calendar, TestRequest request, string id, string scope, Dictionary<string, string> query)
    {
        var found = calendar.Events.TryGetValue(id, out var there) ? there.Event : Instance(calendar, id);
        if (found is null) return Error(HttpStatusCode.NotFound, "notFound", "Not Found");
        if (request.Method == "GET") return Json(found);
        if (!scope.Contains(Write, StringComparison.Ordinal)) return Error(HttpStatusCode.Forbidden, "insufficientPermissions", "Request had insufficient authentication scopes.");
        if (found["status"]!.GetValue<string>() == "cancelled") return Error(HttpStatusCode.Gone, "deleted", "Resource has been deleted");
        if (request.IfMatch is { } over && over != found["etag"]!.GetValue<string>()) return Error(HttpStatusCode.PreconditionFailed, "conditionNotMet", "Precondition Failed");
        if (request.Method == "DELETE")
        {
            calendar.Delete(id);
            // The times of a repeating event go with it.
            foreach (var time in calendar.Events.Where(each => (string?)each.Value.Event["recurringEventId"] == id).Select(each => each.Key).ToList()) calendar.Events.Remove(time);
            if (Tells(found, query)) Told.Add($"DELETE {id}");
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        Assert.Equal("PATCH", request.Method);
        var changed = found.DeepClone().AsObject();
        // A list is put in place of the one there, all of it.
        foreach (var (key, value) in JsonNode.Parse(request.Body)!.AsObject().ToList()) changed[key] = value?.DeepClone();
        return Kept(calendar, request, changed, query);
    }

    private HttpResponseMessage Kept(TestGoogleCalendar calendar, TestRequest request, JsonObject json, Dictionary<string, string> query)
    {
        json["etag"] = $"\"{calendar.Version + 1}\"";
        calendar.Put(json);
        if (Tells(json, query)) Told.Add($"{request.Method} {json["id"]}");
        return Json(json);
    }

    /// <summary>Asked to, it emails an event's guests: nobody, for one with none.</summary>
    private static bool Tells(JsonObject json, Dictionary<string, string> query) =>
        query.GetValueOrDefault("sendUpdates") == "all" && json["attendees"] is JsonArray { Count: > 0 };

    /// <summary>The one time of a repeating event its rules put then, each with an id made of when that is.</summary>
    private static HttpResponseMessage Instances(TestGoogleCalendar calendar, string id, string original)
    {
        var instance = original.Length == 10
            ? $"{id}_{original.Replace("-", "", StringComparison.Ordinal)}"
            : $"{id}_{DateTimeOffset.Parse(original, CultureInfo.InvariantCulture).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}";
        var found = calendar.Events.TryGetValue(instance, out var kept) ? kept.Event : Instance(calendar, instance);
        return Json(new JsonObject { ["items"] = new JsonArray(found is null ? [] : [found.DeepClone()]) });
    }

    private static JsonObject? Instance(TestGoogleCalendar calendar, string id)
    {
        if (id.Split('_') is not [var series, var when] || !calendar.Events.TryGetValue(series, out var main)) return null;
        var json = main.Event.DeepClone().AsObject();
        json.Remove("recurrence");
        json["id"] = id;
        json["recurringEventId"] = series;
        if (when.Length == 8)
        {
            var day = DateOnly.ParseExact(when, "yyyyMMdd", CultureInfo.InvariantCulture);
            json["start"] = json["originalStartTime"] = new JsonObject { ["date"] = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
            json["end"] = new JsonObject { ["date"] = day.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
            return json;
        }
        static DateTimeOffset At(JsonNode time) => DateTimeOffset.Parse(time["dateTime"]!.GetValue<string>(), CultureInfo.InvariantCulture);
        var start = DateTimeOffset.ParseExact(when, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        JsonObject Time(DateTimeOffset at) => new() { ["dateTime"] = at.ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture), ["timeZone"] = main.Event["start"]!["timeZone"]!.DeepClone() };
        var lasts = At(json["end"]!) - At(json["start"]!);
        json["originalStartTime"] = Time(start);
        json["start"] = Time(start);
        json["end"] = Time(start + lasts);
        return json;
    }

    private HttpResponseMessage Events(TestGoogleCalendar calendar, Dictionary<string, string> query)
    {
        var since = query.TryGetValue("syncToken", out var token) ? int.Parse(token[1..], CultureInfo.InvariantCulture) : (int?)null;
        if (since is { } asked && (calendar.RefusesTokens || asked < calendar.Forgotten))
            return Error(HttpStatusCode.Gone, "fullSyncRequired", "Sync token is no longer valid, a full sync is required.");
        // Asked for the first time, a deleted event isn't there, but a called-off time of one that repeats is.
        var events = calendar.Events.Values.Where(entry => since is null
                ? entry.Event["status"]!.GetValue<string>() != "cancelled" || entry.Event["recurringEventId"] is not null
                : entry.At > since)
            .OrderBy(entry => entry.At).Select(entry => entry.Event).ToList();
        var from = query.TryGetValue("pageToken", out var page) ? int.Parse(page, CultureInfo.InvariantCulture) : 0;
        var more = from + PageSize < events.Count;
        return Json(new JsonObject
        {
            ["kind"] = "calendar#events",
            ["items"] = new JsonArray([.. events.Skip(from).Take(PageSize).Select(each => each.DeepClone())]),
            [more ? "nextPageToken" : "nextSyncToken"] = more ? (from + PageSize).ToString(CultureInfo.InvariantCulture) : $"v{calendar.Version}",
        });
    }

    private HttpResponseMessage Token(Dictionary<string, string> form)
    {
        // The desktop app sends its secret; an iPhone app has none to send.
        var client = form["client_id"];
        if (client == DesktopId ? form.GetValueOrDefault("client_secret") != DesktopSecret : client != IosId || form.ContainsKey("client_secret"))
            return Json(new { error = "invalid_client", error_description = "Unauthorized" }, HttpStatusCode.Unauthorized);
        string scope;
        string? refresh = null;
        if (form["grant_type"] == "authorization_code")
        {
            if (!_codes.Remove(form["code"], out var code) || code.Client != client || code.Redirect != form["redirect_uri"]
                || code.Challenge != Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_'))
                return Json(new { error = "invalid_grant", error_description = "Malformed auth code." }, HttpStatusCode.BadRequest);
            scope = code.Scope;
            refresh = $"1//refresh-{++_made}";
            _refresh[refresh] = (client, scope);
        }
        else
        {
            Refreshes++;
            if (!_refresh.TryGetValue(form["refresh_token"], out var given))
                return Json(new { error = "invalid_grant", error_description = "Token has been expired or revoked." }, HttpStatusCode.BadRequest);
            if (given.Client != client) return Json(new { error = "unauthorized_client", error_description = "Unauthorized" }, HttpStatusCode.Unauthorized);
            scope = given.Scope;
        }
        var access = $"ya29.access-{++_made}";
        _access[access] = scope;
        return Json(new JsonObject { ["access_token"] = access, ["expires_in"] = 3599, ["scope"] = scope, ["token_type"] = "Bearer", ["refresh_token"] = refresh });
    }

    private HttpResponseMessage Revoke(string token)
    {
        Revoked.Add(token);
        _refresh.Clear();
        _access.Clear();
        return Json(new { });
    }

    public static HttpResponseMessage Error(HttpStatusCode status, string reason, string message) =>
        Json(new { error = new { code = (int)status, message, errors = new[] { new { domain = "global", reason, message } } } }, status);

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        TestInternet.Text(JsonSerializer.Serialize(body), "application/json", status);

    internal static Dictionary<string, string> Form(string text) => text.Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')), StringComparer.Ordinal);

    /// <summary>A moment as Google writes one, on the clock somewhere.</summary>
    public static object At(string time, string zone = "America/Los_Angeles") => new { dateTime = time, timeZone = zone };

    public static object Day(string date) => new { date };
}
