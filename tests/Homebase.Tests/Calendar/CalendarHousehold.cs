using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core.Calendar;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests.Calendar;

/// <summary>A host with calendars, and the services people connect them from, for one test.</summary>
internal sealed class CalendarHousehold : IAsyncDisposable
{
    private readonly string _temporary = Directory.CreateTempSubdirectory("homebase-calendar-").FullName;

    public CalendarHousehold() => Internet = new TestInternet(Dav, Google, Links, Other);

    public TestCalDav Dav { get; } = new();
    /// <summary>A server somebody runs themselves, at an address Uncloud doesn't know.</summary>
    public TestCalDav Other { get; } = new("dav.example.com", null);
    public TestGoogle Google { get; } = new();
    public TestLinks Links { get; } = new();
    public TestInternet Internet { get; }
    public TestClock Clock { get; } = new();
    /// <summary>The host's backups, as deleting past events asks about them: off, until a test says otherwise.</summary>
    public Homebase.Core.Mail.MailBackups Backups { get; set; } = new(false, null);

    public string Config => Path.Combine(_temporary, "Config");
    public string Files => Directory.CreateDirectory(Path.Combine(_temporary, "Files")).FullName;

    /// <summary>A host that looks only when it's asked to, so each test says when.</summary>
    public TestHost Host(GoogleApps? apps = null, IDictionary<string, string?>? settings = null, Homebase.Core.Sync.ISyncthingApi? syncthing = null,
        TimeSpan? retryAtMost = null, HttpMessageHandler? push = null, TimeSpan? revokeEvery = null,
        TimeSpan? blocksEvery = null, int deleteAtOnce = 250, Homebase.Core.Mail.MailOptions? mail = null,
        Homebase.Core.Reminders.ReminderOptions? reminders = null) => new(Config,
        settings: settings, syncthing: syncthing, mailPush: push, mail: mail, reminders: reminders,
        calendar: new CalendarOptions
        {
            Google = apps ?? new GoogleApps(TestGoogle.DesktopId, TestGoogle.DesktopSecret, TestGoogle.IosId),
            AskEvery = TimeSpan.FromMinutes(10),
            FeedEvery = TimeSpan.FromMinutes(10),
            PushGap = TimeSpan.Zero,
            RetryAfter = TimeSpan.FromMilliseconds(50),
            RetryAtMost = retryAtMost ?? TimeSpan.FromMilliseconds(200),
            RevokeEvery = revokeEvery ?? TimeSpan.FromMinutes(10),
            BlocksEvery = blocksEvery ?? TimeSpan.FromMinutes(10),
            Backups = () => Backups,
            DeleteAtOnce = deleteAtOnce,
            Clock = Clock,
            Internet = Internet,
        });

    /// <summary>The first person, with a folder for everybody's files and their calendar on.</summary>
    public async Task<HttpClient> OwnerAsync(TestHost host)
    {
        var owner = await host.SignUpAsync(calendar: true);
        await TestHost.SetHostRootAsync(owner, Files);
        return owner;
    }

    public object ICloud(string? password = null) => new { address = Dav.Address, password = password ?? Dav.Password };

    /// <summary>Connects something and waits for its first copy.</summary>
    public static async Task<string> ConnectAsync(TestHost host, HttpClient client, object request)
    {
        var response = await client.PostAsJsonAsync("/api/calendar/accounts", request);
        return await CopiedAsync(host, await Ok(response));
    }

    /// <summary>Signs in to Google as a person would who pastes the address, and waits for the first copy.</summary>
    public async Task<string> ConnectGoogleAsync(TestHost host, HttpClient client, string? app = null)
    {
        var start = await Ok(await client.PostAsJsonAsync("/api/calendar/accounts/google", new { app }));
        var finished = await client.PostAsJsonAsync("/api/calendar/accounts/google/finish", new { address = Google.Approve(start.GetProperty("url").GetString()!) });
        return await CopiedAsync(host, await Ok(finished));
    }

    private static async Task<string> CopiedAsync(TestHost host, JsonElement account)
    {
        var id = account.GetProperty("id").GetString()!;
        await PassAsync(host, id, 1);
        return id;
    }

    /// <summary>Has an account looked at again, and waits until it has been.</summary>
    public static async Task LookAsync(TestHost host, string account)
    {
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        var before = engine.Status(account)!.Passes;
        engine.Poke(account);
        await PassAsync(host, account, before + 1);
    }

    public static Task PassAsync(TestHost host, string account, int passes)
    {
        var engine = host.Services.GetRequiredService<CalendarEngine>();
        return Until(() => engine.Status(account)?.Passes >= passes,
            () => $"The account is {engine.Status(account)?.State}: {engine.Status(account)?.Problem}");
    }

    public static async Task Until(Func<bool> condition, Func<string> otherwise)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > giveUp) Assert.Fail(otherwise());
            await Task.Delay(10);
        }
    }

    public static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    public static async Task<string> ProblemAsync(HttpResponseMessage response, HttpStatusCode? status = null)
    {
        Assert.False(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        if (status is not null) Assert.Equal(status, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!;
    }

    public static Task<JsonElement> GetAsync(HttpClient client, string path) => client.GetFromJsonAsync<JsonElement>("/api/calendar/" + path);

    /// <summary>What's in the schedule in a range, as "start title", in order.</summary>
    public static async Task<string[]> ScheduleAsync(HttpClient client, string from, string to, string zone = "America/Los_Angeles") =>
        [.. (await GetAsync(client, $"events?from={from}&to={to}&zone={zone}")).GetProperty("events").EnumerateArray()
            .Select(each => $"{each.GetProperty("start").GetString()} {each.GetProperty("title").GetString()}")];

    /// <summary>Every calendar of every account they've connected, by its name: not their own Uncloud one, which everybody has.</summary>
    public static async Task<Dictionary<string, JsonElement>> CalendarsAsync(HttpClient client) =>
        (await GetAsync(client, "calendars")).EnumerateArray().Where(account => account.GetProperty("id").GetString() != CalendarAccount.OwnId).SelectMany(account => account.GetProperty("calendars").EnumerateArray())
            .ToDictionary(calendar => calendar.GetProperty("name").GetString()!);

    public async ValueTask DisposeAsync()
    {
        await Task.CompletedTask;
        try { Directory.Delete(_temporary, recursive: true); }
        catch (IOException) { }
    }
}
