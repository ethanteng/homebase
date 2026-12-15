using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Homebase.Core.Calendar;

/// <summary>An event as Google lists it.</summary>
/// <param name="Series">For one time of a repeating event that was changed or called off, which event.</param>
/// <param name="Gone">Whether the event was deleted: all there is to keep of it is nothing.</param>
internal sealed record GoogleEvent(string Id, string? Tag, string? Series, bool Gone, string Body);

/// <summary>A page of a calendar's events, or of what changed in it.</summary>
/// <param name="Next">The next page, or null on the last.</param>
/// <param name="Token">On the last page, where to ask for changes from next time; null for a calendar Google gives none for.</param>
internal sealed record GooglePage(IReadOnlyList<GoogleEvent> Events, string? Next, string? Token);

/// <summary>Reading somebody's calendars through Google's Calendar API, which is JSON over HTTP.</summary>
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
    public async Task<IReadOnlyList<FoundCalendar>> CalendarsAsync(bool canWrite, CancellationToken cancellationToken)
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
                    Shown: main || CalendarReading.Flag(item, "selected")));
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
        var events = new List<GoogleEvent>();
        foreach (var item in Items(json))
        {
            if (CalendarReading.Text(item, "id") is not { Length: > 0 } id) continue;
            var series = CalendarReading.Text(item, "recurringEventId");
            events.Add(new GoogleEvent(id, CalendarReading.Text(item, "etag"), series,
                // One time of a repeating event called off is kept, as what says so.
                series is null && CalendarReading.Text(item, "status") == "cancelled", item.GetRawText()));
        }
        return new GooglePage(events, CalendarReading.Text(json, "nextPageToken"), CalendarReading.Text(json, "nextSyncToken"));
    }

    private async Task<CalendarAnswer> GetAsync(string url, CancellationToken cancellationToken)
    {
        for (var again = false; ; again = true)
        {
            var answer = await http.SendAsync(new CalendarAsk(HttpMethod.Get, new Uri(url))
            {
                SignIn = new AuthenticationHeaderValue("Bearer", await access(again, cancellationToken)),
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
            throw new CalendarBusyException("Google asked Uncloud to wait before trying again.", answer.RetryAfter);
        throw new LibraryException($"Google Calendar returned an error: {Describe(json, answer.Status)}", "calendar_unreachable");
    }

    internal const string Unticked =
        "Google didn’t give Uncloud access to your calendars. Connect Google again, and leave the boxes for your calendars ticked on its page.";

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
