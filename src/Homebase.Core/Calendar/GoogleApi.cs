using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Homebase.Core.Calendar;

/// <summary>An event as Google lists it.</summary>
/// <param name="Series">For one time of a repeating event that was changed or called off, which event.</param>
/// <param name="Gone">Whether the event was deleted: all there is to keep of it is nothing.</param>
/// <param name="CalledOff">Whether it's one time of a repeating event that isn't happening.</param>
internal sealed record GoogleEvent(string Id, string? Tag, string? Series, bool Gone, string Body, bool CalledOff = false);

/// <summary>A page of a calendar's events, or of what changed in it.</summary>
/// <param name="Next">The next page, or null on the last.</param>
/// <param name="Token">On the last page, where to ask for changes from next time; null for a calendar Google gives none for.</param>
internal sealed record GooglePage(IReadOnlyList<GoogleEvent> Events, string? Next, string? Token);

/// <summary>Somebody's calendars through Google's Calendar API, which is JSON over HTTP: reading them, and writing one event at a time.</summary>
/// <param name="access">A token that works now; asked again with true when Google refuses the last one.</param>
internal sealed class GoogleApi(CalendarHttp http, Func<bool, CancellationToken, Task<string>> access)
{
    private const string Base = "https://www.googleapis.com/calendar/v3";

    /// <summary>The address of the Google account, which is the id of its primary calendar.</summary>
    public async Task<string> AddressAsync(CancellationToken cancellationToken)
    {
        var json = Ok(await GetAsync($"{Base}/calendars/primary", cancellationToken));
        return CalendarReading.Text(json, "id") is { Length: > 0 } id
            ? id
            : throw new LibraryException("Google didn’t say which account that is. Try again.", "calendar_sign_in");
    }

    /// <summary>Every calendar in the account with events to read. Ones that only say when somebody's busy have none.</summary>
    /// <param name="address">The address of the Google account.</param>
    public async Task<IReadOnlyList<FoundCalendar>> CalendarsAsync(string address, bool canWrite, CancellationToken cancellationToken)
    {
        var calendars = new List<FoundCalendar>();
        string? page = null;
        do
        {
            var json = Ok(await GetAsync($"{Base}/users/me/calendarList?maxResults=250{Page(page)}", cancellationToken));
            foreach (var item in Items(json))
            {
                var role = CalendarReading.Text(item, "accessRole");
                if (CalendarReading.Text(item, "id") is not { Length: > 0 } id || role is not ("owner" or "writer" or "reader")) continue;
                var main = CalendarReading.Flag(item, "primary");
                calendars.Add(new FoundCalendar(id,
                    CalendarReading.Text(item, "summaryOverride") ?? CalendarReading.Text(item, "summary") ?? "Calendar",
                    CalendarZones.Named(CalendarReading.Text(item, "timeZone")), role == "owner", canWrite && role is "owner" or "writer", main,
                    // One the person has unticked in Google Calendar starts out unticked here too.
                    Shown: main || CalendarReading.Flag(item, "selected"),
                    // Several people can have the owner's role in one, which Google says isn't the same as its being theirs: a
                    // calendar other than somebody's first has one owner, whom it names.
                    Whose: role != "owner" ? Whose.Others : main ? Whose.Theirs
                        : CalendarReading.Text(item, "dataOwner") is { } owner ? owner.Equals(address, StringComparison.OrdinalIgnoreCase) ? Whose.Theirs : Whose.Others
                        // Somebody's first calendar goes by their address, and this isn't this person's.
                        : id.EndsWith("@group.calendar.google.com", StringComparison.OrdinalIgnoreCase) ? Whose.Seems : Whose.Others));
            }
            page = CalendarReading.Text(json, "nextPageToken");
        }
        while (page is not null);
        return calendars;
    }

    /// <summary>
    /// A page of every event in a calendar, or with a token of what changed since it; repeating ones as their rule, with
    /// each time of them that was changed beside it. Null when Google won't say what changed since that token (410),
    /// and wants the calendar read whole again.
    /// </summary>
    public async Task<GooglePage?> EventsAsync(string calendar, string? token, string? page, CancellationToken cancellationToken)
    {
        var since = token is null ? "" : $"&syncToken={Uri.EscapeDataString(token)}";
        var answer = await GetAsync($"{Base}/calendars/{Uri.EscapeDataString(calendar)}/events?maxResults=2500{since}{Page(page)}", cancellationToken);
        if (answer.Status == HttpStatusCode.Gone && token is not null) return null;
        var json = Ok(answer);
        return new GooglePage([.. Items(json).Select(Event).OfType<GoogleEvent>()],
            CalendarReading.Text(json, "nextPageToken"), CalendarReading.Text(json, "nextSyncToken"));
    }

    private static GoogleEvent? Event(JsonElement item)
    {
        if (CalendarReading.Text(item, "id") is not { Length: > 0 } id) return null;
        var series = CalendarReading.Text(item, "recurringEventId");
        // One time of a repeating event called off is kept, as what says so.
        var cancelled = CalendarReading.Text(item, "status") == "cancelled";
        return new GoogleEvent(id, CalendarReading.Text(item, "etag"), series, series is null && cancelled, item.GetRawText(), series is not null && cancelled);
    }

    /// <summary>One event as it is now, or null when it isn't there. Google goes on answering for a deleted one, as gone.</summary>
    public async Task<GoogleEvent?> EventAsync(string calendar, string id, CancellationToken cancellationToken)
    {
        var answer = await GetAsync(Place(calendar, id), cancellationToken);
        return answer.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone ? null : Event(Ok(answer));
    }

    /// <summary>One time of a repeating event, by when its rules put it: a day, or a moment with its offset. Null when it has none then.</summary>
    public async Task<GoogleEvent?> TimeAsync(string calendar, string series, string original, CancellationToken cancellationToken)
    {
        var answer = await GetAsync($"{Place(calendar, series)}/instances?originalStart={Uri.EscapeDataString(original)}", cancellationToken);
        return answer.Status is HttpStatusCode.NotFound or HttpStatusCode.Gone ? null : Items(Ok(answer)).Select(Event).FirstOrDefault();
    }

    /// <summary>Adds an event, its guests told by Google. Null when there's one with its id already.</summary>
    public async Task<GoogleEvent?> AddAsync(string calendar, JsonObject body, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(HttpMethod.Post,
            $"{Base}/calendars/{Uri.EscapeDataString(calendar)}/events?sendUpdates=all&conferenceDataVersion=1", body, null, cancellationToken);
        return answer.Status == HttpStatusCode.Conflict ? null : Event(Written(answer));
    }

    /// <summary>Changes these parts of an event, if it's still the one with this tag, its guests or organiser told by Google. Null when it isn't.</summary>
    public async Task<GoogleEvent?> ChangeAsync(string calendar, string id, string tag, JsonObject body, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(HttpMethod.Patch, $"{Place(calendar, id)}?sendUpdates=all&conferenceDataVersion=1", body, tag, cancellationToken);
        return answer.Status is HttpStatusCode.PreconditionFailed or HttpStatusCode.NotFound or HttpStatusCode.Gone ? null : Event(Written(answer));
    }

    /// <summary>Deletes an event, if it's still the one with this tag. One that's gone already is as good; false when it's changed.</summary>
    /// <param name="tell">Whether Google tells its guests.</param>
    public async Task<bool> DeleteAsync(string calendar, string id, string tag, CancellationToken cancellationToken, bool tell = true)
    {
        var answer = await SendAsync(HttpMethod.Delete, $"{Place(calendar, id)}?sendUpdates={(tell ? "all" : "none")}", null, tag, cancellationToken);
        if (answer.Status == HttpStatusCode.PreconditionFailed) return false;
        if (!answer.Ok && answer.Status is not (HttpStatusCode.NotFound or HttpStatusCode.Gone)) Written(answer);
        return true;
    }

    private static string Place(string calendar, string id) =>
        $"{Base}/calendars/{Uri.EscapeDataString(calendar)}/events/{Uri.EscapeDataString(id)}";

    /// <summary>What Google made of something written, or its no: one it gave for a reason is final, and isn't asked again.</summary>
    private static JsonElement Written(CalendarAnswer answer)
    {
        try { return Ok(answer); }
        catch (LibraryException error) when ((int)answer.Status < 500) { throw new LibraryException(error.Message, "calendar_refused"); }
    }

    private Task<CalendarAnswer> GetAsync(string url, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, url, null, null, cancellationToken);

    private async Task<CalendarAnswer> SendAsync(HttpMethod method, string url, JsonObject? body, string? tag, CancellationToken cancellationToken)
    {
        for (var again = false; ; again = true)
        {
            var answer = await http.SendAsync(new CalendarAsk(method, new Uri(url))
            {
                SignIn = new AuthenticationHeaderValue("Bearer", await access(again, cancellationToken)),
                Body = body?.ToJsonString(),
                ContentType = "application/json; charset=utf-8",
                Headers = tag is null ? [] : [("If-Match", tag)],
            }, "Google Calendar", cancellationToken);
            // An access token can stop working before its hour is up.
            if (answer.Status != HttpStatusCode.Unauthorized || again) return answer;
        }
    }

    /// <summary>An answer's JSON, or why there's none, in words.</summary>
    private static JsonElement Ok(CalendarAnswer answer)
    {
        var json = Json(answer.Body);
        if (answer.Ok && json.ValueKind == JsonValueKind.Object) return json;
        var reason = Reason(json);
        if (answer.Status == HttpStatusCode.Unauthorized) throw new CalendarRefusedException(GoogleSignIn.Again, final: true);
        if (reason is "insufficientPermissions" or "ACCESS_TOKEN_SCOPE_INSUFFICIENT") throw new CalendarRefusedException(Unticked, final: true);
        if (answer.Status == HttpStatusCode.TooManyRequests || (int)answer.Status >= 500
            || reason is "rateLimitExceeded" or "userRateLimitExceeded" or "quotaExceeded" or "dailyLimitExceeded")
            throw new CalendarBusyException("Google asked Uncloud to wait before trying again.", answer.RetryAfter, rejected: (int)answer.Status < 500);
        throw new LibraryException($"Google Calendar returned an error: {Describe(json, answer.Status)}", "calendar_unreachable");
    }

    internal const string Unticked =
        "Google didn’t give Uncloud access to your calendars. Connect Google again, and leave the boxes for your calendars checked on its page.";

    internal static JsonElement Json(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.Clone();
        }
        catch (JsonException) { return default; }
    }

    /// <summary>
    /// Google's errors in its own words: <c>{ error, error_description }</c> from its sign-in, and
    /// <c>{ error: { message } }</c> from its APIs. Neither holds anything private.
    /// </summary>
    internal static string Describe(JsonElement json, HttpStatusCode status)
    {
        if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var error))
        {
            if (error.ValueKind == JsonValueKind.String)
                return CalendarReading.Text(json, "error_description") is { Length: > 0 } text ? $"{error.GetString()} ({text})" : error.GetString() ?? "";
            if (CalendarReading.Text(error, "message") is { } message) return message;
        }
        return $"error {(int)status}";
    }

    private static string? Reason(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
        && error.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
            ? errors.EnumerateArray().Select(each => CalendarReading.Text(each, "reason")).FirstOrDefault(reason => reason is not null)
            : null;

    private static string Page(string? page) => page is null ? "" : $"&pageToken={Uri.EscapeDataString(page)}";

    private static IEnumerable<JsonElement> Items(JsonElement json) =>
        json.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? items.EnumerateArray() : [];
}
