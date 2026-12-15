using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace CalendarSpike;

// Once signed in, what Uncloud would do first: see what was granted, stay signed in, list the
// calendars, copy every event, ask what changed since, and ask Google when the person is busy.
// Lines leave out calendar names unless --show, so they're safe to paste.
static class Reading
{
    public static async Task<List<string>> Run(HttpClient http, GoogleApp app, Tokens tokens, bool show, CancellationToken cancellationToken)
    {
        var lines = new List<string>();

        var granted = tokens.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var missing = Scopes.All.Split(' ').Where(scope => !granted.Contains(scope)).Select(Scopes.Short).ToList();
        lines.Add(missing.Count == 0
            ? "Google granted both scopes asked for."
            : $"Google left out {string.Join(" and ", missing)}: its box was unticked on Google's page.");

        if (tokens.RefreshToken is { } refresh)
        {
            try
            {
                await GoogleOAuth.Refresh(http, app, refresh, cancellationToken);
                lines.Add("A refresh token came back, and refreshing with it works, so Uncloud would stay connected.");
            }
            catch (GoogleException e)
            {
                lines.Add($"A refresh token came back, but refreshing with it failed: {e.Message}");
            }
        }
        else
        {
            lines.Add("No refresh token came back, so Uncloud couldn't stay connected.");
        }

        if (!granted.Contains(Scopes.Read))
        {
            lines.Add("Without calendar.readonly there's nothing more to read.");
            return lines;
        }

        var api = new CalendarApi(http, tokens.AccessToken);
        var calendars = await api.Calendars(cancellationToken);
        var roles = calendars.GroupBy(calendar => calendar.Role).Select(group => $"{group.Count()} {group.Key}");
        lines.Add($"{calendars.Count} calendars: {string.Join(", ", roles)}.");

        var copied = Stopwatch.StartNew();
        var synced = new List<(CalendarEntry Calendar, string Token)>();
        var total = 0;
        for (var i = 0; i < calendars.Count; i++)
        {
            var calendar = calendars[i];
            var name = show ? calendar.Name : $"Calendar {i + 1}";
            if (calendar.Role == "freeBusyReader")
            {
                lines.Add($"{name} ({calendar.Role}): busy times only, so no events to copy.");
                continue;
            }

            var copy = await api.EveryEvent(calendar.Id, cancellationToken);
            total += copy.Events;
            lines.Add($"{name} ({calendar.Role}{(calendar.Primary ? ", primary" : "")}): {copy.Events} events, "
                + $"{copy.Repeating} of them repeating, in {copy.Pages} {(copy.Pages == 1 ? "page" : "pages")}"
                + (copy.Stopped ? ", stopped at the spike's limit" : "")
                + (copy.SyncToken is null ? ", and no sync token" : "")
                + ".");
            if (copy.SyncToken is { } token) synced.Add((calendar, token));
        }
        lines.Add($"Copying all {total} events took {Seconds(copied.Elapsed)}.");

        var asked = Stopwatch.StartNew();
        var changes = 0;
        foreach (var (calendar, token) in synced) changes += await api.ChangesSince(calendar.Id, token, cancellationToken);
        lines.Add($"Asking what changed since, with each calendar's sync token: {changes} changes, in {Seconds(asked.Elapsed)}.");

        var now = DateTimeOffset.UtcNow;
        var (busy, errors) = await api.FreeBusy(calendars.Take(50).Select(calendar => calendar.Id).ToList(), now, now.AddDays(7), cancellationToken);
        lines.Add($"Google's free/busy for the next 7 days: {busy} busy stretches"
            + (errors > 0 ? $", and {errors} calendars it wouldn't answer for" : "") + ".");

        return lines;
    }

    static string Seconds(TimeSpan elapsed) => $"{elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s";
}

sealed record CalendarEntry(string Id, string Name, string Role, bool Primary);

sealed record EventCopy(int Events, int Repeating, int Pages, string? SyncToken, bool Stopped);

sealed class CalendarApi(HttpClient http, string accessToken)
{
    const string Base = "https://www.googleapis.com/calendar/v3";
    const int MostPages = 100;

    public async Task<List<CalendarEntry>> Calendars(CancellationToken cancellationToken)
    {
        var calendars = new List<CalendarEntry>();
        string? page = null;
        do
        {
            var json = await Get($"{Base}/users/me/calendarList?maxResults=250{PageToken(page)}", cancellationToken);
            foreach (var item in Items(json))
            {
                calendars.Add(new CalendarEntry(
                    Text(item, "id") ?? "",
                    Text(item, "summaryOverride") ?? Text(item, "summary") ?? "(no name)",
                    Text(item, "accessRole") ?? "unknown",
                    item.TryGetProperty("primary", out var primary) && primary.ValueKind == JsonValueKind.True));
            }
            page = Text(json, "nextPageToken");
        }
        while (page is not null);
        return calendars;
    }

    // Every event, with repeating ones as their rule and exceptions, the way Uncloud would keep them.
    // The last page carries the sync token to ask for changes with afterwards.
    public async Task<EventCopy> EveryEvent(string calendarId, CancellationToken cancellationToken)
    {
        int events = 0, repeating = 0, pages = 0;
        string? page = null, syncToken = null;
        do
        {
            var json = await Get($"{Events(calendarId)}?maxResults=2500&singleEvents=false{PageToken(page)}", cancellationToken);
            pages++;
            foreach (var item in Items(json))
            {
                events++;
                if (item.TryGetProperty("recurrence", out _)) repeating++;
            }
            page = Text(json, "nextPageToken");
            syncToken = Text(json, "nextSyncToken") ?? syncToken;
        }
        while (page is not null && pages < MostPages);
        return new EventCopy(events, repeating, pages, syncToken, page is not null);
    }

    public async Task<int> ChangesSince(string calendarId, string syncToken, CancellationToken cancellationToken)
    {
        var changes = 0;
        var pages = 0;
        string? page = null;
        do
        {
            var json = await Get($"{Events(calendarId)}?syncToken={Uri.EscapeDataString(syncToken)}{PageToken(page)}", cancellationToken);
            pages++;
            changes += Items(json).Count();
            page = Text(json, "nextPageToken");
        }
        while (page is not null && pages < MostPages);
        return changes;
    }

    public async Task<(int Busy, int Errors)> FreeBusy(IReadOnlyList<string> calendarIds, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        if (calendarIds.Count == 0) return (0, 0);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Base}/freeBusy")
        {
            Content = JsonContent.Create(new
            {
                timeMin = from.ToString("O", CultureInfo.InvariantCulture),
                timeMax = to.ToString("O", CultureInfo.InvariantCulture),
                items = calendarIds.Select(id => new { id }),
            }),
        };
        var json = await Send(request, cancellationToken);
        int busy = 0, errors = 0;
        if (json.TryGetProperty("calendars", out var calendars))
        {
            foreach (var calendar in calendars.EnumerateObject())
            {
                if (calendar.Value.TryGetProperty("busy", out var stretches)) busy += stretches.GetArrayLength();
                if (calendar.Value.TryGetProperty("errors", out var problems) && problems.GetArrayLength() > 0) errors++;
            }
        }
        return (busy, errors);
    }

    static string Events(string calendarId) => $"{Base}/calendars/{Uri.EscapeDataString(calendarId)}/events";

    static string PageToken(string? page) => page is null ? "" : $"&pageToken={Uri.EscapeDataString(page)}";

    static IEnumerable<JsonElement> Items(JsonElement json) =>
        json.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? items.EnumerateArray() : [];

    static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    async Task<JsonElement> Get(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        return await Send(request, cancellationToken);
    }

    async Task<JsonElement> Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await http.SendAsync(request, cancellationToken);
        var json = await GoogleOAuth.ReadJson(response, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new GoogleException($"Google Calendar answered {GoogleOAuth.Describe(json, response.StatusCode)}");
        return json;
    }
}
