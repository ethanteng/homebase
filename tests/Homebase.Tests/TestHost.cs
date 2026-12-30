using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Providers;
using Homebase.Core.Sync;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Homebase.Tests;

/// <summary>
/// One Uncloud host, started against a disposable preference directory. Every test that touches
/// the API goes through here, because nothing is reachable any more without signing in first.
/// </summary>
public sealed class TestHost : WebApplicationFactory<Program>
{
    public const string Password = "correct horse battery";

    private readonly Dictionary<string, string?> _settings;
    private readonly Func<string, IDropboxConnection>? _dropbox;
    private readonly ISyncthingApi? _syncthing;
    private readonly HttpMessageHandler? _backupService;
    private readonly IImageConverter _images;
    private readonly IPAddress _caller;
    private readonly Homebase.Server.IVault? _vault;
    private readonly Homebase.Core.Mail.MailOptions? _mail;
    private readonly Homebase.Core.Calendar.CalendarOptions? _calendar;
    private readonly HttpMessageHandler? _mailPush;
    private readonly Homebase.Core.Reminders.ReminderOptions? _reminders;
    private readonly Homebase.Core.Apps.AppOptions? _apps;
    private readonly Homebase.Core.Home.Places? _places;
    private readonly Homebase.Core.Home.WeatherOptions? _weather;
    private readonly Homebase.Core.Home.AskLincOptions? _linc;
    private readonly Homebase.Core.Calls.ICallServer? _callServer;
    private readonly Homebase.Core.Calls.CallOptions? _calls;

    static TestHost() =>
        // A real host hashes once a month; this suite signs in hundreds of times a run.
        PasswordHasher.Override = 1_000;

    /// <param name="caller">
    /// Where the browser is, as far as this host can tell. Loopback unless a test is about somebody
    /// reaching Uncloud from another machine.
    /// </param>
    /// <param name="backupService">Answers in place of Uncloud Backup's service, at https://backup.test/.</param>
    /// <param name="mail">The mail engine's options, in place of those read from configuration.</param>
    /// <param name="calendar">The calendar engine's options, in place of those read from configuration.</param>
    /// <param name="reminders">How phones that remind people are kept up, in place of how they usually are.</param>
    /// <param name="mailPush">Answers in place of the new-mail notification relay, at https://push.test/api/mail-push.</param>
    /// <param name="apps">How connected apps behave, with what stands in for the sites they're described on.</param>
    /// <param name="places">The cities and towns there are to choose from, in place of the world's.</param>
    /// <param name="weather">What stands in for MET Norway, and what time it is for the weather.</param>
    /// <param name="linc">What stands in for Ask Linc, and what time it is there.</param>
    /// <param name="callServer">What lets people into calls, in place of Uncloud's relay.</param>
    /// <param name="calls">How calls behave: what time it is, and how long they wait.</param>
    /// <param name="images">
    /// What makes JPEGs of photos browsers can't draw. None unless a test brings one, so the suite
    /// answers the same on a Mac, which has sips, as on Linux, which doesn't.
    /// </param>
    public TestHost(
        string configDirectory,
        Func<string, IDropboxConnection>? dropbox = null,
        IDictionary<string, string?>? settings = null,
        ISyncthingApi? syncthing = null,
        IPAddress? caller = null,
        HttpMessageHandler? backupService = null,
        IImageConverter? images = null,
        Homebase.Server.IVault? vault = null,
        Homebase.Core.Mail.MailOptions? mail = null,
        HttpMessageHandler? mailPush = null,
        Homebase.Core.Calendar.CalendarOptions? calendar = null,
        Homebase.Core.Reminders.ReminderOptions? reminders = null,
        Homebase.Core.Apps.AppOptions? apps = null,
        Homebase.Core.Home.Places? places = null,
        Homebase.Core.Home.WeatherOptions? weather = null,
        Homebase.Core.Home.AskLincOptions? linc = null,
        Homebase.Core.Calls.ICallServer? callServer = null,
        Homebase.Core.Calls.CallOptions? calls = null)
    {
        _images = images ?? new NoImageConverter();
        _caller = caller ?? IPAddress.Loopback;
        _settings = new Dictionary<string, string?>
        {
            ["Homebase:ConfigDirectory"] = configDirectory,
            // A developer with Syncthing installed must not have the suite start a real one.
            ["Homebase:Syncthing:Enabled"] = "false",
            // Nor a real password vault, for the same reason.
            ["Homebase:Vault:Enabled"] = "false",
            // Nor announce a test host to everybody else on the developer's network.
            ["Homebase:Announce"] = "false"
        };
        if (settings is not null)
            foreach (var (key, value) in settings) _settings[key] = value;
        _dropbox = dropbox;
        _syncthing = syncthing;
        _backupService = backupService;
        _vault = vault;
        _mail = mail;
        _calendar = calendar;
        _apps = apps;
        _places = places;
        _weather = weather;
        _linc = linc;
        _callServer = callServer;
        _calls = calls;
        _mailPush = mailPush;
        _reminders = reminders;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(_settings));
        // TestServer leaves the connection's remote address unset, and forwarded headers are only
        // believed when they come from a known proxy, so without this there is no proxy to be.
        builder.ConfigureTestServices(services =>
            services.AddSingleton<IStartupFilter>(new CallerAddress(_caller)));
        if (_dropbox is not null)
            builder.ConfigureTestServices(services =>
                services.AddSingleton<IDropboxApiFactory>(new StubDropboxFactory(_dropbox)));
        if (_syncthing is not null)
            builder.ConfigureTestServices(services => services.AddSingleton(_syncthing));
        if (_backupService is not null)
            builder.ConfigureTestServices(services => services.AddSingleton(
                new Homebase.Core.Backup.BackupServiceClient(new HttpClient(_backupService), new Uri("https://backup.test/"))));
        builder.ConfigureTestServices(services => services.AddSingleton(_images));
        // A password vault for People and the Passwords page to use, standing in for Vaultwarden.
        if (_vault is not null)
            builder.ConfigureTestServices(services => services.AddSingleton(_vault));
        // How the mail engine behaves: which test server's certificate it trusts, and minutes made into moments.
        if (_mail is not null)
            builder.ConfigureTestServices(services => services.AddSingleton(_mail));
        // How the calendar engine behaves: what stands in for Google and everybody else, and how long it waits.
        if (_calendar is not null)
            builder.ConfigureTestServices(services => services.AddSingleton(_calendar));
        // How connected apps behave: what stands in for their sites, and what time it is.
        if (_apps is not null)
            builder.ConfigureTestServices(services => services.AddSingleton(_apps));
        // Neither the weather nor Ask Linc is ever asked from a test: one that's about it says what answers.
        builder.ConfigureTestServices(services =>
        {
            if (_places is not null) services.AddSingleton(_places);
            services.AddSingleton(_weather ?? new Homebase.Core.Home.WeatherOptions { Handler = new NoRelay() });
            services.AddSingleton(_linc ?? new Homebase.Core.Home.AskLincOptions { Handler = new NoRelay() });
        });
        // Nor is Uncloud's relay for calls.
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(_calls ?? new Homebase.Core.Calls.CallOptions());
            services.AddSingleton(provider => _callServer ?? new Homebase.Core.Calls.CallRelay(new HttpClient(new NoRelay()), new Uri("https://calls.test/api/calls"),
                provider.GetRequiredService<ControlDatabase>(), provider.GetRequiredService<SecretProtector>()));
        });
        // Never Uncloud's own relay: a test that registers a phone says where its notifications go.
        builder.ConfigureTestServices(services => services.AddSingleton(provider => new Homebase.Core.Mail.MailPush(
            provider.GetRequiredService<Homebase.Core.Mail.MailDevices>(),
            new HttpClient(_mailPush ?? new NoRelay(), disposeHandler: _mailPush is null),
            new Uri("https://push.test/api/mail-push"), provider.GetRequiredService<Homebase.Core.Mail.MailOptions>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Homebase.Core.Mail.MailPush>>())));
        // And chat's, through the same.
        builder.ConfigureTestServices(services => services.AddSingleton(provider => new Homebase.Core.Chat.ChatPush(
            provider.GetRequiredService<Homebase.Core.Chat.ChatDevices>(),
            new HttpClient(_mailPush ?? new NoRelay(), disposeHandler: false),
            new Uri("https://push.test/api/mail-push"), provider.GetRequiredService<Homebase.Core.Chat.ChatOptions>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Homebase.Core.Chat.ChatPush>>())));
        // And bookings'.
        builder.ConfigureTestServices(services => services.AddSingleton(provider => new Homebase.Core.Calendar.BookingPush(
            provider.GetRequiredService<Homebase.Core.Calendar.BookingDevices>(),
            new HttpClient(_mailPush ?? new NoRelay(), disposeHandler: false),
            new Uri("https://push.test/api/mail-push"), provider.GetRequiredService<Homebase.Core.Calendar.CalendarOptions>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Homebase.Core.Calendar.BookingPush>>())));

        // And that somebody's at a room.
        builder.ConfigureTestServices(services => services.AddSingleton(provider => new Homebase.Core.Calls.CallPush(
            provider.GetRequiredService<Homebase.Core.Calls.CallDevices>(), provider.GetRequiredService<Homebase.Core.Calls.CallService>(),
            new HttpClient(_mailPush ?? new NoRelay(), disposeHandler: false),
            new Uri("https://push.test/api/mail-push"), provider.GetRequiredService<Homebase.Core.Calls.CallOptions>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Homebase.Core.Calls.CallPush>>())));

        // And what wakes phones that remind people, at once rather than in a moment. Only tests that are about it have a
        // look now and then, which would otherwise come in the middle of what they count.
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(_reminders ?? new Homebase.Core.Reminders.ReminderOptions { Every = Timeout.InfiniteTimeSpan });
            services.AddSingleton(provider => new Homebase.Core.Reminders.ReminderPush(
                provider.GetRequiredService<Homebase.Core.Reminders.ReminderDevices>(),
                new HttpClient(_mailPush ?? new NoRelay(), disposeHandler: false),
                new Uri("https://push.test/api/mail-push"), provider.GetRequiredService<Homebase.Core.Reminders.ReminderOptions>(),
                provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Homebase.Core.Reminders.ReminderPush>>()));
        });
    }

    /// <summary>A relay that's never there.</summary>
    private sealed class NoRelay : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No notification relay in tests.");
    }

    private sealed class NoImageConverter : IImageConverter
    {
        public bool Available => false;
        public Task ConvertAsync(string source, string destination, int longestSide, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("This host can’t convert pictures.");
    }

    /// <summary>A client that isn't signed in, but does carry the header mutations require.</summary>
    public HttpClient Anonymous()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Homebase-Request", "1");
        return client;
    }

    /// <summary>
    /// A client that stops at a redirect instead of following it. A provider callback answers with
    /// one, and where it sends the browser is the thing worth looking at.
    /// </summary>
    public HttpClient NotFollowingRedirects()
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Homebase-Request", "1");
        return client;
    }

    /// <summary>Creates the first account, which is this host's administrator, and signs in. <paramref name="mail"/>
    /// and <paramref name="calendar"/> turn those on for them, which are off for everybody until an administrator turns them on.</summary>
    public async Task<HttpClient> SignUpAsync(string username = "owner", string password = Password, bool mail = false, bool calendar = false)
    {
        var client = Anonymous();
        var response = await client.PostAsJsonAsync("/api/setup",
            new { username, displayName = username, password });
        response.EnsureSuccessStatusCode();
        if (mail) await TurnMailAsync(client, username, on: true);
        if (calendar) await TurnCalendarAsync(client, username, on: true);
        return client;
    }

    public async Task<HttpClient> SignInAsync(string username, string password = Password)
    {
        var client = Anonymous();
        var response = await client.PostAsJsonAsync("/api/session", new { username, password });
        response.EnsureSuccessStatusCode();
        return client;
    }

    /// <summary>Adds an account as the administrator, then signs in as it.</summary>
    public async Task<HttpClient> AddUserAsync(HttpClient admin, string username, bool isAdmin = false, bool mail = false, bool calendar = false)
    {
        var response = await admin.PostAsJsonAsync("/api/users",
            new { username, displayName = username, password = Password, isAdmin });
        response.EnsureSuccessStatusCode();
        if (mail) await TurnMailAsync(admin, username, on: true);
        if (calendar) await TurnCalendarAsync(admin, username, on: true);
        return await SignInAsync(username);
    }

    /// <summary>Turns mail on or off for somebody, as an administrator does under People.</summary>
    public static Task TurnMailAsync(HttpClient admin, string username, bool on) => TurnAsync(admin, username, "mail", on);

    /// <summary>The same, of their calendar.</summary>
    public static Task TurnCalendarAsync(HttpClient admin, string username, bool on) => TurnAsync(admin, username, "calendar", on);

    private static async Task TurnAsync(HttpClient admin, string username, string what, bool on)
    {
        var people = await admin.GetFromJsonAsync<JsonElement>("/api/users");
        var id = people.EnumerateArray().Single(person => person.GetProperty("username").GetString() == username)
            .GetProperty("id").GetString();
        var response = await admin.PutAsJsonAsync($"/api/users/{id}/{what}", new { on });
        response.EnsureSuccessStatusCode();
    }

    public static async Task SetHostRootAsync(HttpClient admin, string path)
    {
        var response = await admin.PutAsJsonAsync("/api/host", new { path });
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Where this client's own files live, which only the host gets to decide.</summary>
    public static async Task<string> UserRootAsync(HttpClient client)
    {
        var library = await client.GetFromJsonAsync<JsonElement>("/api/library");
        return library.GetProperty("rootPath").GetString()!;
    }

    private sealed class CallerAddress(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => builder =>
        {
            builder.Use(async (context, proceed) =>
            {
                context.Connection.RemoteIpAddress ??= address;
                await proceed(context);
            });
            next(builder);
        };
    }

    private sealed class StubDropboxFactory(Func<string, IDropboxConnection> forUser) : IDropboxApiFactory
    {
        public IDropboxConnection For(string userId) => forUser(userId);
        public void Forget(string userId) { }
    }
}
