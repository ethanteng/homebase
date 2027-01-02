using System.Net;
using Homebase.Core;
using Homebase.Core.Accounts;
using Homebase.Core.Apps;
using Homebase.Core.Backup;
using Homebase.Core.Notes;
using Homebase.Core.Pages;
using Homebase.Core.Providers;
using Homebase.Core.Sharing;
using Homebase.Core.Sync;
using Homebase.Core.Vault;
using Homebase.Server;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.Sqlite;

// A published executable can be launched from Finder or any working directory.
var publishedAssets = Path.Combine(AppContext.BaseDirectory, "wwwroot");
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = Directory.Exists(publishedAssets) ? AppContext.BaseDirectory : null
});

// Remote access is settled before anything is served. The tunnel's address is the name this
// host answers to and the address Dropbox returns the browser to, so the binding below is built
// from it rather than corrected once requests are already arriving under it.
static string Join(string? existing, params string[] additions) => string.Join(',',
    (existing ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Concat(additions).Distinct(StringComparer.OrdinalIgnoreCase));

var defaultConfig = HostPaths.DefaultConfigDirectory;

// In the background, run by launchd in an account of its own, nobody reads what Uncloud prints, so
// it keeps its log in a file instead — one only that account and an administrator can open, since
// what it says can name somebody's files.
var logFile = builder.Configuration["Homebase:LogFile"] is { Length: > 0 } configuredLog
    ? new FileLoggerProvider(configuredLog)
    : null;
if (logFile is not null)
{
    builder.Logging.ClearProviders();
    builder.Logging.AddProvider(logFile);
}

// Read once before anything is started, so a missing certificate or an unreadable bind address
// is refused while there is still nothing running to clean up.
HostBinding.From(builder.Configuration);

var remoteLog = LoggerFactory.Create(logging =>
{
    if (logFile is not null) logging.AddProvider(logFile);
    else logging.AddConsole();
});
var remote = RemoteAccess.From(
    builder.Configuration,
    builder.Configuration["Homebase:ConfigDirectory"] ?? defaultConfig,
    remoteLog.CreateLogger("Homebase.RemoteAccess"));
// A tunnel still waiting to be allowed by a person answers with no address. Uncloud comes up
// anyway — everyone on the network is waiting for their files — and starts answering to the
// address as soon as the watch below hears it.
string? announcedUrl = null;
if (remote.IsEnabled)
{
    var announced = remote.Open(builder.Configuration.GetValue("Homebase:Port", 5210));
    var overlay = new Dictionary<string, string?>
    {
        // The tunnel client runs on this machine and reaches Uncloud over loopback: it is the
        // proxy, and naming it is what lets the https:// origin the browser sent be believed
        // while Kestrel itself is serving plain HTTP. This follows from remote access being
        // turned on rather than from an address having arrived — a tunnel allowed a minute from
        // now has to work without restarting the host everybody is already using.
        ["Homebase:TrustedProxies"] = Join(builder.Configuration["Homebase:TrustedProxies"], "127.0.0.1", "::1")
    };
    if (announced is { } name)
    {
        overlay["Homebase:AllowedHosts"] = Join(builder.Configuration["Homebase:AllowedHosts"], name);
        overlay["Homebase:PublicUrl"] = builder.Configuration["Homebase:PublicUrl"] is { Length: > 0 } configured
            ? configured
            : announcedUrl = $"https://{name}";
    }
    builder.Configuration.AddInMemoryCollection(overlay);
}

void StopTunnel() => remote.DisposeAsync().AsTask().GetAwaiter().GetResult();
// Something wrong in the settings can stop it anywhere on the way up, and the tunnel program would go on without it, in the
// way of the next start.
if (remote.IsEnabled) AppDomain.CurrentDomain.UnhandledException += (_, _) => StopTunnel();

var startup = HostBinding.From(builder.Configuration);
// Explicit binding: environment URLs must never decide who can reach the host's files.
builder.WebHost.ConfigureKestrel(options => options.Listen(startup.Address, startup.Port, listen =>
{
    if (startup.CertificatePath is not null)
        listen.UseHttps(startup.CertificatePath, startup.CertificatePassword);
}));
// Read through the container, not from the builder: a test host replaces this configuration
// after the builder is made, and reading it eagerly would quietly ignore that.
// A value built into this copy of the server from the environment it was built in (Homebase.Server.csproj), such as
// GIPHY's keys from CI's secrets; null when it was built without it.
static string? BuiltIn(string key) => typeof(Program).Assembly
    .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
    .Cast<System.Reflection.AssemblyMetadataAttribute>()
    .FirstOrDefault(metadata => metadata.Key == key)?.Value is { Length: > 0 } value ? value : null;

// What tells people's phones of something new for this host (docs/mail.md, Notifications): Uncloud's relay, or
// Homebase:Mail:PushRelay, for somebody running their own build of the app against their own.
static Uri PushRelay(IServiceProvider provider) =>
    provider.GetRequiredService<IConfiguration>()["Homebase:Mail:PushRelay"] is { Length: > 0 } relay ? new Uri(relay) : PhonePush.Relay;

static string ConfigDirectory(IServiceProvider provider, string fallback) =>
    provider.GetRequiredService<IConfiguration>()["Homebase:ConfigDirectory"] ?? fallback;

builder.Services.AddSingleton(remote);
builder.Services.AddSingleton(provider => HostBinding.From(provider.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton(provider => new ControlDatabase(ConfigDirectory(provider, defaultConfig)));
builder.Services.AddSingleton<OwnAddress>();
builder.Services.AddSingleton(provider => new SecretProtector(ConfigDirectory(provider, defaultConfig)));
builder.Services.AddSingleton(provider => new SettingsStore(ConfigDirectory(provider, defaultConfig)));
builder.Services.AddSingleton<UserStore>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<ShareLinks>();
builder.Services.AddSingleton<ShareComments>();
builder.Services.AddSingleton<NoteShares>();
builder.Services.AddSingleton<Homebase.Core.Notes.PeopleNotes>();
builder.Services.AddSingleton<FileFavorites>();
builder.Services.AddSingleton<FileShares>();
builder.Services.AddSingleton<FileFollowers>();
builder.Services.AddSingleton<PeopleFiles>();
builder.Services.AddSingleton<FileMoves>();
builder.Services.AddSingleton<ConnectorStore>();
// Mail (docs/mail.md): each person's own mail accounts. Mail servers this computer runs itself are refused unless
// their certificates are trusted: Proton Mail Bridge's from Settings (MailBridge), or any pinned in
// Homebase:Mail:Certificates.
builder.Services.AddSingleton<Homebase.Core.Mail.MailBridge>();
// Mail is taken off a provider's server only once a backup holds it, so the engine asks the backups.
builder.Services.AddSingleton(provider => Homebase.Core.Mail.MailOptions.From(
    provider.GetRequiredService<IConfiguration>()["Homebase:Mail:Certificates"],
    provider.GetRequiredService<Homebase.Core.Mail.MailBridge>(),
    () => provider.GetRequiredService<BackupService>().ForMail()));
builder.Services.AddSingleton<Homebase.Core.Mail.MailAccountStore>();
builder.Services.AddSingleton<Homebase.Core.Mail.MailPeople>();
builder.Services.AddSingleton<Homebase.Core.Mail.MailConnector>();
builder.Services.AddSingleton<Homebase.Core.Mail.MailDevices>();
// New-mail notifications on people's phones, through Uncloud's relay (docs/mail.md, Notifications).
builder.Services.AddSingleton(provider => new Homebase.Core.Mail.MailPush(
    provider.GetRequiredService<Homebase.Core.Mail.MailDevices>(), provider.GetRequiredService<HttpClient>(),
    PushRelay(provider), provider.GetRequiredService<Homebase.Core.Mail.MailOptions>(),
    provider.GetRequiredService<ILogger<Homebase.Core.Mail.MailPush>>()));
builder.Services.AddSingleton<Homebase.Core.Mail.MailAnswers>();
builder.Services.AddSingleton<Homebase.Core.Mail.MailEngine>();
builder.Services.AddHostedService<MailHost>();
// Calendars (docs/calendar.md): each person's own, copied from Google, CalDAV and calendars' links. Uncloud's Google apps
// are built in from CI's secrets, as GIPHY's keys are, unless configuration sets others, such as to develop with. The
// desktop app's ID and secret go together: one set here is never sent with the other built in.
builder.Services.AddSingleton(provider =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    var desktop = configuration["Homebase:Calendar:Google:DesktopId"];
    return new Homebase.Core.Calendar.CalendarOptions
    {
        Google = new Homebase.Core.Calendar.GoogleApps(
            desktop ?? BuiltIn("GoogleDesktopId"),
            desktop is null ? BuiltIn("GoogleDesktopSecret") : configuration["Homebase:Calendar:Google:DesktopSecret"],
            configuration["Homebase:Calendar:Google:IosId"] ?? BuiltIn("GoogleIosId")),
        // Past events are deleted from a provider only once a backup holds them, as mail is.
        Backups = () => provider.GetRequiredService<BackupService>().ForMail(),
    };
});
builder.Services.AddSingleton<Homebase.Core.Calendar.CalendarAccountStore>();
builder.Services.AddSingleton<Homebase.Core.Calendar.CalendarPeople>();
builder.Services.AddSingleton<Homebase.Core.Calendar.CalendarPreferences>();
builder.Services.AddSingleton<Homebase.Core.Calendar.GoogleSignIn>();
builder.Services.AddSingleton<Homebase.Core.Calendar.CalendarConnector>();
builder.Services.AddSingleton<Homebase.Core.Calendar.CalendarEngine>();
builder.Services.AddSingleton<Homebase.Core.Calendar.CalendarWriter>();
builder.Services.AddSingleton<Homebase.Core.Calendar.CalendarInvitations>();
builder.Services.AddSingleton<Homebase.Core.Calendar.OwnCalendar>();
builder.Services.AddSingleton<Homebase.Core.Calendar.CalendarPost>();
builder.Services.AddSingleton<Homebase.Core.Calendar.OwnGuests>();
builder.Services.AddSingleton<Homebase.Core.Calendar.BookingNames>();
builder.Services.AddSingleton<Homebase.Core.Calendar.BookingLimits>();
builder.Services.AddSingleton<Homebase.Core.Calendar.BookingDevices>();
// New-booking notifications on people's phones, through the relay Mail uses (docs/calendar.md, The iPhone app).
builder.Services.AddSingleton(provider => new Homebase.Core.Calendar.BookingPush(
    provider.GetRequiredService<Homebase.Core.Calendar.BookingDevices>(), provider.GetRequiredService<HttpClient>(),
    PushRelay(provider), provider.GetRequiredService<Homebase.Core.Calendar.CalendarOptions>(),
    provider.GetRequiredService<ILogger<Homebase.Core.Calendar.BookingPush>>()));
builder.Services.AddSingleton<Homebase.Core.Calendar.BookingService>();
builder.Services.AddSingleton<Homebase.Core.Calendar.BookingBlocks>();
builder.Services.AddHostedService<CalendarHost>();
// The household's chat (docs/chat.md), kept under the host's folder and drawing on the same share of the drive.
builder.Services.AddSingleton<Homebase.Core.Chat.ChatPeople>();
builder.Services.AddSingleton<Homebase.Core.Chat.ChatDeletions>();
builder.Services.AddSingleton(provider => new Homebase.Core.Chat.ChatOptions(provider.GetRequiredService<IConfiguration>()
    .GetValue("Homebase:Chat:MaxAttachmentBytes", Homebase.Core.Chat.ChatOptions.DefaultLargestAttachment))
{
    Space = provider.GetRequiredService<StorageAllotment>().Space,
    GuestBytesADay = provider.GetRequiredService<IConfiguration>()
        .GetValue("Homebase:Chat:GuestBytesADay", Homebase.Core.Chat.ChatOptions.DefaultGuestBytesADay),
    PushGap = TimeSpan.FromSeconds(provider.GetRequiredService<IConfiguration>().GetValue("Homebase:Chat:PushGapSeconds", 30))
});
builder.Services.AddSingleton<Homebase.Core.Chat.ChatGuests>();
// GIFs from GIPHY (docs/chat.md, GIFs): Uncloud's own keys, built in from CI's secrets, unless configuration sets others,
// such as a beta key to try them with.
builder.Services.AddSingleton(provider => new Homebase.Core.Chat.ChatGifs(provider.GetRequiredService<ControlDatabase>(),
    new Homebase.Core.Chat.ChatGifKeys(
        provider.GetRequiredService<IConfiguration>()["Homebase:Chat:Giphy:WebKey"] ?? BuiltIn("GiphyWebKey"),
        provider.GetRequiredService<IConfiguration>()["Homebase:Chat:Giphy:IosKey"] ?? BuiltIn("GiphyIosKey"))));
builder.Services.AddSingleton<Homebase.Core.Chat.ChatDevices>();
// Chat notifications on people's phones, through the relay Mail uses (docs/chat.md, Notifications).
builder.Services.AddSingleton(provider => new Homebase.Core.Chat.ChatPush(
    provider.GetRequiredService<Homebase.Core.Chat.ChatDevices>(), provider.GetRequiredService<HttpClient>(),
    PushRelay(provider), provider.GetRequiredService<Homebase.Core.Chat.ChatOptions>(),
    provider.GetRequiredService<ILogger<Homebase.Core.Chat.ChatPush>>()));
builder.Services.AddSingleton<Homebase.Core.Chat.ChatService>();
// Calls (docs/calls.md): through Uncloud's relay, which has a video server's key, or Homebase:Calls:Relay for another; or
// with a key of this host's own, in Homebase:Calls:LiveKit.
builder.Services.AddSingleton(_ => new Homebase.Core.Calls.CallOptions());
builder.Services.AddSingleton<Homebase.Core.Calls.ICallServer>(provider =>
{
    var settings = provider.GetRequiredService<IConfiguration>().GetSection("Homebase:Calls");
    var http = provider.GetRequiredService<HttpClient>();
    return Homebase.Core.Calls.CallKey.From(http, settings["LiveKit:Url"], settings["LiveKit:Key"], settings["LiveKit:Secret"])
        ?? (Homebase.Core.Calls.ICallServer)new Homebase.Core.Calls.CallRelay(http,
            settings["Relay"] is { Length: > 0 } relay ? new Uri(relay) : Homebase.Core.Calls.CallRelay.Address,
            provider.GetRequiredService<ControlDatabase>(), provider.GetRequiredService<SecretProtector>());
});
builder.Services.AddSingleton<Homebase.Core.Calls.CallRooms>();
builder.Services.AddSingleton<Homebase.Core.Calls.CalendarCalls>();
builder.Services.AddSingleton<Homebase.Core.Calls.CallService>();
builder.Services.AddSingleton<Homebase.Core.Calls.CallDevices>();
// Somebody at a room, said on people's phones through the relay Mail uses (docs/calls.md, The iPhone app).
builder.Services.AddSingleton(provider => new Homebase.Core.Calls.CallPush(
    provider.GetRequiredService<Homebase.Core.Calls.CallDevices>(), provider.GetRequiredService<Homebase.Core.Calls.CallService>(),
    provider.GetRequiredService<HttpClient>(), PushRelay(provider), provider.GetRequiredService<Homebase.Core.Calls.CallOptions>(),
    provider.GetRequiredService<ILogger<Homebase.Core.Calls.CallPush>>()));
builder.Services.AddSingleton<CallEndpoints.Places>();
builder.Services.AddHostedService<CallHost>();
// Phones that remind people themselves, woken through the same relay when what's coming changes (docs/calendar.md,
// Reminders), and the number on the app's icon.
builder.Services.AddSingleton(_ => new Homebase.Core.Reminders.ReminderOptions());
builder.Services.AddSingleton<Homebase.Core.Reminders.ReminderDevices>();
builder.Services.AddSingleton(provider => new Homebase.Core.Reminders.ReminderPush(
    provider.GetRequiredService<Homebase.Core.Reminders.ReminderDevices>(), provider.GetRequiredService<HttpClient>(),
    PushRelay(provider), provider.GetRequiredService<Homebase.Core.Reminders.ReminderOptions>(),
    provider.GetRequiredService<ILogger<Homebase.Core.Reminders.ReminderPush>>()));
builder.Services.AddSingleton<Homebase.Core.Reminders.ReminderWatch>();
builder.Services.AddSingleton<Homebase.Core.Reminders.Badge>();
builder.Services.AddHostedService<ReminderHost>();
// Each person's Home, with the weather and their Ask Linc on it (docs/home.md).
builder.Services.AddSingleton<Homebase.Core.Home.HomePages>();
builder.Services.AddSingleton(_ => new Homebase.Core.Home.Places());
builder.Services.AddSingleton(_ => new Homebase.Core.Home.WeatherOptions());
builder.Services.AddSingleton<Homebase.Core.Home.WeatherService>();
builder.Services.AddSingleton(provider => Homebase.Core.Home.AskLincOptions.At(provider.GetRequiredService<IConfiguration>()["Homebase:AskLinc:Address"]));
builder.Services.AddSingleton<Homebase.Core.Home.AskLincService>();
builder.Services.AddSingleton(_ => new Homebase.Core.Home.OpenClawOptions());
builder.Services.AddSingleton<Homebase.Core.Home.OpenClaw>();
// Claude, and others like it, reading what somebody lets them (docs/connected-apps.md).
builder.Services.AddApps(provider =>
    Homebase.Core.Files.FileReaderPrograms.Find(AppContext.BaseDirectory, ConfigDirectory(provider, defaultConfig)));
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddSingleton<UsageService>();
builder.Services.AddSingleton<IImageConverter, SipsImageConverter>();
builder.Services.AddSingleton<PhotoPreviews>();
builder.Services.AddSingleton<PhotoThumbnails>();
// How much of the drive an administrator lets Uncloud fill. Every account's workspace asks it,
// rather than the drive, how much room is left.
builder.Services.AddSingleton<StorageAllotment>();
// Running in an operating-system account of its own, which the Mac app sets Uncloud up in so that
// nobody signed in at the Mac can look through everybody's files. Nobody signs in to that account,
// so nothing here can open a window, and only folders opened to it can be used.
static bool OwnAccount(IServiceProvider provider) =>
    provider.GetRequiredService<IConfiguration>().GetValue("Homebase:OwnAccount", false);

builder.Services.AddSingleton(provider => new HostService(
    provider.GetRequiredService<ControlDatabase>(), provider.GetRequiredService<SettingsStore>(),
    provider.GetRequiredService<IConfiguration>()["Homebase:Root"])
{
    OwnAccount = OwnAccount(provider)
});
// A second drive, with a folder on it for everybody (docs/technical.md, An added drive).
builder.Services.AddSingleton<AddedDrive>();
builder.Services.AddSingleton<MetadataIndex>();
builder.Services.AddSingleton<ImportLog>();
builder.Services.AddSingleton<IFolderPicker>(provider => new NativeFolderPicker(onScreen: !OwnAccount(provider)));
// One shared client; downloads of large files need a generous timeout.
builder.Services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromMinutes(30) });
// Uncloud's own Dropbox app, which every account signs in through. Overridable so that somebody
// running their own build against their own app and relay isn't forced to edit source to do it.
builder.Services.AddSingleton(provider => new DropboxRelay(
    provider.GetRequiredService<IConfiguration>()["Homebase:Dropbox:RelayAppKey"],
    provider.GetRequiredService<IConfiguration>()["Homebase:Dropbox:RelayCallback"]));
builder.Services.AddSingleton<IDropboxApiFactory>(provider => new DropboxApiFactory(
    provider.GetRequiredService<HttpClient>(),
    provider.GetRequiredService<ConnectorStore>(),
    _ => provider.GetRequiredService<DropboxRelay>().AppKey));
// The folders on this computer people bring files in from. Read directly, unless this host runs
// in an account of its own that can't read them: then the Uncloud app signed in at the Mac reads
// them, over a socket only it and that account can open.
builder.Services.AddSingleton<IHostFolders>(provider =>
    provider.GetRequiredService<IConfiguration>()["Homebase:HostFolders:Socket"] is { Length: > 0 } socket
        ? new BridgedHostFolders(socket)
        : new LocalHostFolders());
builder.Services.AddSingleton(provider => new ImportPlaces(
    provider.GetRequiredService<ControlDatabase>(),
    provider.GetRequiredService<HostService>(),
    ConfigDirectory(provider, defaultConfig),
    provider.GetRequiredService<IHostFolders>()));
builder.Services.AddSingleton<UserWorkspaces>();
builder.Services.AddSingleton<DropboxAuthFlow>();
builder.Services.AddSingleton(provider => new SyncthingHost(
    ConfigDirectory(provider, defaultConfig),
    provider.GetRequiredService<IConfiguration>(),
    provider.GetRequiredService<ILogger<SyncthingHost>>(),
    provider.GetRequiredService<HttpClient>()));
builder.Services.AddSingleton<ISyncthingEndpoint>(provider => provider.GetRequiredService<SyncthingHost>());
builder.Services.AddHostedService(provider => provider.GetRequiredService<SyncthingHost>());
builder.Services.AddSingleton<ISyncthingApi, SyncthingApi>();
// The password vault (docs/vault.md): Vaultwarden, run while an administrator has it on.
builder.Services.AddSingleton(provider => new VaultHost(
    ConfigDirectory(provider, defaultConfig),
    provider.GetRequiredService<IConfiguration>(),
    provider.GetRequiredService<ControlDatabase>(),
    provider.GetRequiredService<SecretProtector>(),
    provider.GetRequiredService<RemoteAccess>(),
    provider.GetRequiredService<VaultLinks>(),
    provider.GetRequiredService<ILogger<VaultHost>>(),
    provider.GetRequiredService<HttpClient>()));
builder.Services.AddHostedService(provider => provider.GetRequiredService<VaultHost>());
builder.Services.AddSingleton<VaultLinks>();
builder.Services.AddSingleton<IVault>(provider => provider.GetRequiredService<VaultHost>());
// Whose each account in the vault is, and keeping each in step with its person here.
builder.Services.AddSingleton<VaultPeople>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<VaultPeople>());
// The host's backups go where Uncloud Backup says, once this host has joined it with an invite
// (Homebase:Backup:Service is the service, for trying a copy of it). A developer can point them at
// a restic repository in configuration instead (Homebase:Backup:Repository and :Password, and for
// S3-compatible storage :AccessKeyId, :SecretAccessKey and :Region), which comes first. Without
// either, nothing is backed up.
builder.Services.AddSingleton(provider => new BackupServiceClient(
    provider.GetRequiredService<HttpClient>(),
    new Uri(provider.GetRequiredService<IConfiguration>()["Homebase:Backup:Service"] is { Length: > 0 } service
        ? service
        : "https://backup.uncloud.life/")));
builder.Services.AddSingleton<BackupAccount>();
builder.Services.AddSingleton(provider =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    var repository = configuration["Homebase:Backup:Repository"];
    var password = configuration["Homebase:Backup:Password"];
    var configured = string.IsNullOrWhiteSpace(repository) || string.IsNullOrWhiteSpace(password)
        ? null
        : new BackupTarget(repository, password, configuration["Homebase:Backup:AccessKeyId"],
            configuration["Homebase:Backup:SecretAccessKey"], configuration["Homebase:Backup:Region"]);
    var account = provider.GetRequiredService<BackupAccount>();
    return new BackupService(
        provider.GetRequiredService<ControlDatabase>(), provider.GetRequiredService<HostService>(),
        ConfigDirectory(provider, defaultConfig), () => configured ?? account.Target,
        Restic.Binary(configuration["Homebase:Backup:Restic"], AppContext.BaseDirectory),
        new BackupPolicy(), provider.GetRequiredService<ILogger<BackupService>>())
    {
        ChatDeletions = provider.GetRequiredService<Homebase.Core.Chat.ChatDeletions>(),
        Drive = provider.GetRequiredService<AddedDrive>()
    };
});
builder.Services.AddHostedService<BackupHost>();
builder.Services.AddHostedService(provider => new DriveRequests(
    provider.GetRequiredService<AddedDrive>(), provider.GetRequiredService<BackupService>(),
    ConfigDirectory(provider, defaultConfig), provider.GetRequiredService<ILogger<DriveRequests>>()));
builder.Services.AddSingleton<SyncOwnership>();
builder.Services.AddSingleton<SyncService>();
builder.Services.AddSingleton<PairingCodes>();
builder.Services.AddSingleton<PairingRequests>();
builder.Services.AddSingleton<ComputerReleases>();
// An import's stage travels as its name, not as whichever number the enum happens to sit at.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
WebApplication app;
try
{
    app = builder.Build();
    // A rebuild from the backup that's ready is put in place now, before anything opens the
    // database and host.key it replaces (HostRebuild). Development reads the host key while the
    // app is built, which is before that swap, so the key already held is read again afterwards.
    if (HostRebuild.ApplyPending(app.Configuration["Homebase:ConfigDirectory"] ?? defaultConfig, app.Logger))
        app.Services.GetRequiredService<SecretProtector>().Reread();
}
catch { StopTunnel(); throw; }
// Whose folder on the added drive is whose, before anything looks in anybody's files or syncs them.
app.Services.GetRequiredService<AddedDrive>().OpenAll();
// Run by the menu-bar app, which holds the other end of standard input and never writes to it.
// When the app goes — quit, crash, force-quit — that end closes, and this stops with it instead of
// holding the port against the next copy of the app, which would then fail to start beside it.
if (app.Configuration.GetValue("Homebase:StopWhenInputCloses", false))
    _ = ParentWatch.StopWhenClosed(Console.In, app.Lifetime.StopApplication);
// Whatever runs Uncloud starts it again when it goes, but can't tell when it is stuck. This can.
Watchdog.Start(app);
var binding = app.Services.GetRequiredService<HostBinding>();
// The address this host is reached at from outside. Read per request rather than once, because a
// tunnel allowed a minute after startup has an address this host could not have known then. A name
// this host was actually given always wins: the tunnel is another way in, not a new identity. One
// somebody chose for it in Settings comes next, while it works, and then the tunnel's.
bool namedBeforehand = binding.PublicUrlConfigured && binding.PublicUrl != announcedUrl;
string PublicAddress() => (namedBeforehand ? null : remote.OwnUrl)
    ?? (binding.PublicUrlConfigured ? binding.PublicUrl : remote.State.Url ?? binding.PublicUrl);
var ownAddress = app.Services.GetRequiredService<OwnAddress>();
// Before the tunnel remembered below is opened, so it's asked to carry both from the start.
ownAddress.Resume();
var relay = app.Services.GetRequiredService<DropboxRelay>();
// Dropbox app keys somebody set for the host or for themselves, from before every account signed
// in through Uncloud's own app. Put away once, signing out the connections they made.
{
    var retired = DropboxAppKeyRetirement.Run(
        app.Services.GetRequiredService<ControlDatabase>(),
        app.Services.GetRequiredService<ConnectorStore>(),
        relay.AppKey,
        app.Configuration["Homebase:Dropbox:AppKey"]);
    if (retired > 0)
        app.Logger.LogInformation(
            "Signed {Count} account(s) out of Dropbox that had connected through an app key Uncloud no longer uses",
            retired);
}
// Why Uncloud's own Dropbox app can't finish a sign-in by itself for the browser asking, or null
// when it can. It ends by handing the sign-in to this host at its plain loopback address, so every
// way that hop can fail to arrive is a reason not to start down it. Connecting still works for
// them: the sign-in asks Dropbox for no return trip, and they paste the code Dropbox shows.
string? RelayCannotFinish(HttpContext context)
{
    // A host serving its own https is reached by a name its certificate was issued for, and the
    // loopback address is not usually one of them — the browser would stop at a certificate
    // warning rather than arrive. A certificate that does cover it can't be told apart from here.
    if (binding.IsSecure)
        return "This Uncloud answers on its own secure address, which Uncloud's own Dropbox app "
             + "can't hand a sign-in back to, so Dropbox will show a code to paste back instead.";
    return AtTheComputer(context) switch
    {
        null => "This Uncloud is behind a proxy, so it can't tell whether you're at the computer it "
              + "runs on. Dropbox will show a code to paste back instead.",
        false => "You're using Uncloud from a different computer than the one it runs on, so "
               + "Dropbox will show a code to paste back instead.",
        true => null
    };
}
// Whether the browser asking is on the computer Uncloud runs on, or null when that can't be told.
bool? AtTheComputer(HttpContext context)
{
    // Whoever arrives under the tunnel's name is reaching this host from outside. The tunnel passes
    // them on from loopback, with their own address beside it only if it sends one.
    if (remote.Answers(context.Request.Host.Host)) return false;
    // X-Forwarded-For is believed only from a tunnel Uncloud opened itself, so behind a proxy
    // somebody else configured the address below is the proxy's — often loopback, which would read
    // as "sitting at the machine" for somebody who is nowhere near it. With no tunnel, any proxy
    // named is somebody else's. With one, the tunnel's own loopback is named as well, so somebody
    // else's proxy is told apart by what it adds: a browser talking straight to Uncloud says
    // nothing about having been forwarded.
    if (binding.TrustedProxies.Count > 0 && (!remote.IsEnabled || WasForwarded(context.Request)))
        return null;
    // A dual-stack socket reports a local browser as ::ffff:127.0.0.1, which has to be read as
    // loopback or everybody at the machine reads as somewhere else.
    var from = context.Connection.RemoteIpAddress;
    if (from is { IsIPv4MappedToIPv6: true }) from = from.MapToIPv4();
    return from is not null && IPAddress.IsLoopback(from);
}
// Whether a proxy passed this request on: the headers it adds, or what this host kept of them once
// it believed them.
static bool WasForwarded(HttpRequest request) =>
    new[]
    {
        ForwardedHeadersDefaults.XForwardedForHeaderName, ForwardedHeadersDefaults.XForwardedHostHeaderName,
        ForwardedHeadersDefaults.XForwardedProtoHeaderName, ForwardedHeadersDefaults.XOriginalHostHeaderName,
        ForwardedHeadersDefaults.XOriginalProtoHeaderName, "Forwarded"
    }.Any(request.Headers.ContainsKey);
if (binding.Warning is { } warning) app.Logger.LogWarning("{Warning}", warning);
// A tunnel that drops is an outage of reaching this host from outside, never of the host, so
// this reopens in the background while everyone on the network carries on.
// What somebody turned on from the interface last time. Read here rather than before the
// application was built, because only the container knows which directory this host keeps its
// own things in — a test host's is not the one a person's would be. Nothing waits on it: the
// address arrives through the watch, as it does for a tunnel still to be allowed.
// A tunnel opened above didn't know about the vault yet. Carrying it means opening that tunnel
// again, and that opening watches itself. The watch below is the one startup always asks for;
// while the new tunnel is still opening it's a wait, not a second tunnel.
if (app.Services.GetRequiredService<VaultHost>().TunnelTarget is { } vaultTarget)
    remote.CarryVaultAsync(vaultTarget).GetAwaiter().GetResult();
// A provider named before launch settles it, including when it named none: somebody who turned
// this off where a web page cannot answer back must not find it on again because of something
// they set months ago and can no longer reach.
if (!remote.Options.FromEnvironment
    && app.Services.GetRequiredService<ControlDatabase>().Setting(HostPaths.RemoteAccessSetting) is { } kept
    && Enum.TryParse<RemoteAccessProvider>(kept, ignoreCase: true, out var remembered)
    && remembered is not RemoteAccessProvider.None)
    // Start keeps its own tunnel open for as long as its run lasts. Watching it from here as
    // well would leave two loops waiting on one tunnel, each opening a replacement when it
    // closed, and only one of those replacements held on to.
    remote.Start(binding.Port, remembered);
else
    remote.Watch(binding.Port);
// Lets the Uncloud app on a computer at home find this host by itself, so nobody types its
// address. Only somewhere another computer can actually reach is announced — the address this
// host was given, or its tunnel's — and that is asked again every few seconds, because a tunnel
// allowed after startup brings an address this host didn't have when it began announcing.
string? Reachable()
{
    var url = (namedBeforehand ? null : remote.OwnUrl) ?? (binding.PublicUrlConfigured ? binding.PublicUrl : remote.State.Url);
    return Uri.TryCreate(url, UriKind.Absolute, out var uri) && !uri.IsLoopback ? url : null;
}
if (app.Configuration.GetValue("Homebase:Announce", true)
    && Bonjour.Announce(binding.Port, Reachable()) is { } announcement)
    _ = Task.Run(async () =>
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(app.Lifetime.ApplicationStopping))
                announcement.Update(Reachable());
        }
        catch (OperationCanceledException) { }
        finally { announcement.Dispose(); }
    });
// Once Syncthing answers, bring its configuration in line with who owns what. Until then nothing
// syncs, so there is nothing to be out of line.
_ = app.Services.GetRequiredService<SyncthingHost>().Ready.ContinueWith(async _ =>
{
    var sync = app.Services.GetRequiredService<SyncService>();
    try { await sync.ReconcileAsync(app.Lifetime.ApplicationStopping); }
    catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException or OperationCanceledException)
    {
        app.Logger.LogWarning(error, "Couldn’t bring Syncthing in line with Uncloud’s accounts");
    }
    // What Syncthing has to leave free for Uncloud to stay within its allotment moves whenever
    // something else on the computer takes space or gives it back, which nothing here hears about.
    using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
    try
    {
        while (await timer.WaitForNextTickAsync(app.Lifetime.ApplicationStopping))
            try { await sync.HoldToAllotmentAsync(app.Lifetime.ApplicationStopping); }
            catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException)
            {
                app.Logger.LogWarning(error, "Couldn’t tell Syncthing how much of the drive to leave free");
            }
    }
    catch (OperationCanceledException) { }
}, TaskScheduler.Default);

const string SessionCookie = "uncloud_session";
// Reached without a session. Everything else is refused until somebody signs in.
string[] anonymous =
[
    "/api/health",
    "/api/session",
    "/api/setup",
    "/api/providers/dropbox/callback",
    // The Uncloud app on somebody's computer has no session. A pairing code is its authority, or
    // a request a signed-in person approves under /api/sync/pairing-requests, which isn't open.
    "/api/sync/pair",
    // Nor when it disconnects, asks where its folders go, or asks whether to catch a sign-in to Google:
    // what it signs with its own Syncthing key is its authority then.
    "/api/sync/computers/release-challenge",
    "/api/sync/computers/release",
    "/api/sync/computers/folders",
    "/api/sync/computers/sign-ins",
    // Files somebody shared by link, for whoever has the link. The link is the authority, for what it
    // shares and nothing beside or above that, and for only what it lets people do: look, comment, or
    // change pages too.
    "/api/shared",
    // An invitation into a channel, and a guest's own link to come back by (docs/chat.md, Guests). Each
    // token is the authority, for that one channel, or that one guest.
    "/api/chat/join",
    "/api/chat/back",
    // What a space's address shows, and joining it there or asking to (docs/chat.md, Spaces). Its channels stay
    // closed until somebody's in.
    ChatSpaceEndpoints.Open,
    // A browser on this computer back from signing in to Google, which comes to 127.0.0.1 whatever address Uncloud is
    // open at. It finishes nothing without the session of whoever started that sign-in.
    CalendarEndpoints.ReturnPath,
    // Booking pages, for people outside the house, and a booker's own link to what they booked (docs/calendar.md,
    // Booking links). They say when somebody can be booked, and nothing of what fills the rest of their time.
    BookingEndpoints.Open,
    // A call's own page (docs/calls.md). Its link gets somebody to the door, and what they're given on the way in is
    // their authority on that one call from then on.
    CallEndpoints.Open
];
// Reached only by an administrator: the host's own folder, and the accounts on it.
string[] administrative =
[
    "/api/host",
    "/api/users",
    "/api/folder-picker",
    "/api/remote-access",
    "/api/own-address"
];

// Behind a proxy that terminates TLS, Kestrel sees plain HTTP on a loopback address while the
// browser sent an https:// Origin. Without this the origin comparison below rejects every
// mutation — sign-in included — and the session cookie goes out without Secure. Only the proxies
// named in configuration are believed, and only about the scheme and host.
// Which proxies are believed, and about what. A tunnel Uncloud opened itself may be turned on
// long after this point, so the decision cannot be made once here: it is made per request, from
// whether the request arrived under the name a tunnel is carrying right now.
ForwardedHeadersOptions Forwarded(bool aboutTheClient)
{
    var forwarded = new ForwardedHeadersOptions
    {
        // The client's own address only for our own tunnel. Everything it carries reaches Kestrel
        // from loopback, so without this the sign-in throttle would count every person on the
        // internet into one bucket, and ten wrong guesses from anywhere would lock out every
        // account on the host, including whoever is sitting at it. A proxy somebody else
        // configured is believed about the scheme and host it was named for and nothing more:
        // anyone behind it can send that header themselves, and a fresh address per attempt would
        // dodge the throttle altogether.
        ForwardedHeaders = (aboutTheClient ? ForwardedHeaders.XForwardedFor : ForwardedHeaders.None)
            | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost,
        ForwardLimit = 1
    };
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
    foreach (var proxy in binding.TrustedProxies) forwarded.KnownProxies.Add(proxy);
    // The tunnel client runs on this machine and reaches Uncloud over loopback, so loopback is
    // the proxy whenever one could be carrying — whether or not an address had arrived by the
    // time this host started listening.
    if (!binding.TrustedProxies.Any(IPAddress.IsLoopback))
    {
        forwarded.KnownProxies.Add(IPAddress.Loopback);
        forwarded.KnownProxies.Add(IPAddress.IPv6Loopback);
    }
    // A forwarded host still has to be one this Uncloud answers to.
    foreach (var host in binding.AllowedHosts) forwarded.AllowedHosts.Add(host);
    return forwarded;
}

// The web app's security policy: nothing from anywhere but the host, and, in a copy of Uncloud built with GIPHY's keys,
// GIPHY's pictures and its search, which GIPHY requires to come straight from the browser (docs/chat.md, GIFs). It
// goes by the keys, not by whether GIFs are on: a page keeps the policy it was loaded with, so one loaded while GIFs
// were off couldn't show them once they're turned on. While they're off, the apps load nothing from GIPHY.
const string ContentPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
var contentPolicyWithGifs = ContentPolicy
    .Replace("img-src 'self' data:;",
        $"img-src 'self' data: {string.Join(' ', Homebase.Core.Chat.ChatGifs.PictureHosts.Order(StringComparer.Ordinal).Select(host => "https://" + host))};")
    .Replace("connect-src 'self';", $"connect-src 'self' {Homebase.Core.Chat.ChatGifs.SearchOrigin};");

var throughTheTunnel = Forwarded(aboutTheClient: true);
var throughAProxy = Forwarded(aboutTheClient: false);
app.UseWhen(context => remote.Answers(context.Request.Host.Host),
    branch => branch.UseForwardedHeaders(throughTheTunnel));
if (binding.TrustedProxies.Count > 0)
    app.UseWhen(context => !remote.Answers(context.Request.Host.Host),
        branch => branch.UseForwardedHeaders(throughAProxy));

app.Use(async (context, next) =>
{
    var request = context.Request;
    // Host validation also prevents DNS rebinding from turning a browser into a way in. An
    // unnamed tunnel comes back under a different address after a reconnect, so what it carries
    // now is asked as well as what was configured at startup.
    if (!binding.AllowedHosts.Contains(request.Host.Host) && !remote.Answers(request.Host.Host))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] =
        context.RequestServices.GetRequiredService<Homebase.Core.Chat.ChatGifs>().State.Available ? contentPolicyWithGifs : ContentPolicy;
    // A call's page alone may reach the video server, and only while calls are on (docs/calls.md).
    if (request.Path.StartsWithSegments(CallEndpoints.Page) && context.RequestServices.GetRequiredService<Homebase.Core.Calls.CallService>() is { On: true } calls)
        context.Response.Headers["Content-Security-Policy"] = ContentPolicy.Replace("connect-src 'self';", $"connect-src 'self' {calls.Sources};");
    // A shared link's address is the whole of its key, so nothing that shows one is to be indexed. Nor an
    // invitation into a channel, or a guest's link to come back by. A booking page can be guessed, and is nobody's but
    // whoever was sent it all the same.
    if (request.Path.StartsWithSegments("/s") || request.Path.StartsWithSegments("/api/shared")
        || request.Path.StartsWithSegments("/c") || request.Path.StartsWithSegments("/api/chat/join")
        || request.Path.StartsWithSegments("/api/chat/back") || request.Path.StartsWithSegments(ChatSpaceEndpoints.Open)
        || request.Path.StartsWithSegments("/book") || request.Path.StartsWithSegments(BookingEndpoints.Open)
        || request.Path.StartsWithSegments(CallEndpoints.Page) || request.Path.StartsWithSegments(CallEndpoints.Open))
        context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
    // Dropbox returns the browser here by redirect, so this one path is necessarily cross-site.
    // It carries no authority of its own: the state parameter names the account and is checked
    // before the code is used.
    // Google does too, to finish connecting a calendar, which takes the session of whoever started it.
    var providerCallback = request.Path.Equals("/api/providers/dropbox/callback") || request.Path.Equals(CalendarEndpoints.ReturnPath);
    if (request.Path.StartsWithSegments("/api") && !providerCallback)
    {
        context.Response.Headers.CacheControl = "no-store";
        var origin = request.Headers.Origin.ToString();
        var sameOrigin = origin.Length == 0 || (Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && uri.Scheme == request.Scheme && uri.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase));
        if (!sameOrigin || request.Headers["Sec-Fetch-Site"] == "cross-site"
            || (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) && request.Headers["X-Homebase-Request"] != "1"))
        {
            await Results.Problem("Open Uncloud and make this request from there.", statusCode: 403).ExecuteAsync(context);
            return;
        }
    }
    try { await next(context); }
    catch (Exception error) when (!context.Response.HasStarted && error is LibraryException or IOException or UnauthorizedAccessException or SqliteException or ArgumentException)
    {
        var (status, detail) = error switch
        {
            LibraryException library => (library.Code switch
            {
                "not_found" => 404,
                "unauthenticated" or "invalid_credentials" => 401,
                "forbidden" => 403,
                // A page saved from a version that's since changed.
                "stale" => 412,
                "too_large" => 413,
                "unreadable" => 415,
                "too_many_attempts" => 429,
                // A request that stopped arriving partway, which can be sent again.
                "timeout" => 408,
                "host_key" => 500,
                "not_configured" or "unavailable" or "busy" or "conflict"
                    or "provider_unconfigured" or "provider_disconnected" or "provider_auth" or "provider_failed"
                    or "invalid_device" or "no_devices" or "sync_unavailable" or "sync_failed"
                    or "already_paid" or "already_claimed" or "no_checkout" => 409,
                "unsupported" => 501,
                _ => 400
            }, library.Message),
            UnauthorizedAccessException => (403, "Uncloud can’t access this folder. Check its permissions and macOS privacy settings."),
            SqliteException => (500, "Uncloud couldn’t update its local index. Check disk space and folder permissions. Your files haven’t been changed."),
            ArgumentException => (400, "This folder path isn’t valid."),
            _ => (409, "The file or drive isn’t available. Check it in Finder and refresh.")
        };
        app.Logger.LogWarning(error, "Uncloud operation failed");
        await Results.Problem(detail, statusCode: status).ExecuteAsync(context);
    }
});

// Who is asking. Everything under /api that isn't on the anonymous list stops here without a
// live session, and the administrative list stops here for anybody who isn't one.
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (!path.StartsWithSegments("/api")) { await next(context); return; }

    var token = context.Request.Cookies[SessionCookie];
    if (context.RequestServices.GetRequiredService<SessionStore>().Resolve(token) is { } resolved)
    {
        context.Items[CurrentUser.Key] = new CurrentUser(resolved.Account, token!);
        // The stored expiry moved, so the browser is handed the same token with the new one;
        // otherwise it would discard a session it has been using all along.
        if (resolved.RenewedUntil is { } until) IssueSession(context, new AuthSession(token!, until));

        // Another tab can sign somebody else in on this browser, and what's still being saved here would then be
        // theirs. A page that says who it's for is told that they're signed out. One that doesn't is asked nothing,
        // as older apps aren't.
        if (context.Request.Headers.TryGetValue("X-Homebase-User", out var meant)
            && (meant.Count != 1 || !string.Equals(meant[0], resolved.Account.Id, StringComparison.Ordinal)))
        {
            await Results.Problem("Somebody else has signed in to Uncloud in this browser. Sign in again to go on.",
                statusCode: 401).ExecuteAsync(context);
            return;
        }
    }

    // A guest's own cookie, read for Chat and nothing else, and only when nobody is signed in with an
    // account on this browser. It never makes a CurrentUser, so no route outside Chat knows a guest
    // from somebody not signed in at all (docs/chat.md, Signed in as a guest).
    var guest = false;
    if (context.Items[CurrentUser.Key] is null && path.StartsWithSegments("/api/chat")
        && context.RequestServices.GetRequiredService<Homebase.Core.Chat.ChatGuests>()
            .Resolve(context.Request.Cookies[ChatGuestEndpoints.GuestCookie]) is { } signedIn)
    {
        context.Items[ChatAsker.GuestKey] = signedIn;
        if (signedIn.Renewed) ChatGuestEndpoints.Issue(context, signedIn);
        guest = true;
    }

    var open = anonymous.Any(allowed => path.StartsWithSegments(allowed)) || guest;
    if (!open && context.Items[CurrentUser.Key] is null)
    {
        await Results.Problem("Sign in to Uncloud to continue.", statusCode: 401).ExecuteAsync(context);
        return;
    }
    if (!open && administrative.Any(prefix => path.StartsWithSegments(prefix))
        && context.Items[CurrentUser.Key] is CurrentUser { IsAdmin: false })
    {
        await Results.Problem("Only an admin can do that.", statusCode: 403).ExecuteAsync(context);
        return;
    }
    // Mail is off for a person until an administrator turns it on for them under People (docs/mail.md).
    if (path.StartsWithSegments("/api/mail") && context.Items[CurrentUser.Key] is CurrentUser someone
        && !context.RequestServices.GetRequiredService<Homebase.Core.Mail.MailPeople>().IsOn(someone.Id))
    {
        await Results.Problem("Mail isn’t turned on for you. An admin can turn it on under People.",
            statusCode: 403).ExecuteAsync(context);
        return;
    }
    // Calendars are off for a person until an administrator turns them on, as Mail is (docs/calendar.md). A browser back
    // from Google is sent on its way by the route itself, which a page of JSON would leave somebody looking at.
    if (path.StartsWithSegments("/api/calendar") && !path.Equals(CalendarEndpoints.ReturnPath)
        && context.Items[CurrentUser.Key] is CurrentUser planner
        && !context.RequestServices.GetRequiredService<Homebase.Core.Calendar.CalendarPeople>().IsOn(planner.Id))
    {
        await Results.Problem("Calendar isn’t turned on for you. An admin can turn it on under People.",
            statusCode: 403).ExecuteAsync(context);
        return;
    }
    // Chat is on for everybody unless an administrator turns it off for somebody under People (docs/chat.md).
    if (path.StartsWithSegments("/api/chat") && context.Items[CurrentUser.Key] is CurrentUser talker
        && !context.RequestServices.GetRequiredService<Homebase.Core.Chat.ChatPeople>().IsOn(talker.Id))
    {
        await Results.Problem("Chat is turned off for you. An admin can turn it on under People.",
            statusCode: 403).ExecuteAsync(context);
        return;
    }
    await next(context);

    // A to-do is a line of a page, so whatever changes the person's files can change what they're to be reminded of. What's
    // looked at is whether it did, and only for somebody whose phone reminds them.
    if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && context.Response.StatusCode < 400
        && (path.StartsWithSegments("/api/notes") || path.StartsWithSegments("/api/files"))
        && context.Items[CurrentUser.Key] is CurrentUser changer)
    {
        var reminders = context.RequestServices.GetRequiredService<Homebase.Core.Reminders.ReminderWatch>();
        reminders.Poke(changer.Id);
        // It can have been a line of somebody else's list that they may change, whose owner is the one reminded of it, or a
        // file in a folder of theirs.
        foreach (var owner in context.RequestServices.GetRequiredService<NoteShares>().With(changer.Id)
                     .Where(share => share.Access == ShareAccess.Edit).Select(share => share.OwnerId)
                     .Concat(context.RequestServices.GetRequiredService<FileShares>().With(changer.Id)
                         .Where(share => share.Access == ShareAccess.Edit).Select(share => share.OwnerId)).Distinct())
            reminders.Poke(owner);
    }
});

// Connected apps come in by a door of their own, with a key that opens nothing else (docs/connected-apps.md).
app.UseApps();
// So does somebody's own OpenClaw (docs/openclaw.md).
app.UseOpenClaw();

static void IssueSession(HttpContext context, AuthSession session) =>
    context.Response.Cookies.Append(SessionCookie, session.Token, new CookieOptions
    {
        HttpOnly = true,
        IsEssential = true,
        // Lax, not Strict: Dropbox returns the browser by a top-level cross-site redirect, and
        // under Strict the cookie would be withheld for it and for the hop back into the app,
        // so connecting an account would look like being signed out. The defence against
        // cross-site requests is the Origin and X-Homebase-Request checks above, not this.
        SameSite = SameSiteMode.Lax,
        Secure = context.Request.IsHttps,
        Path = "/",
        Expires = session.ExpiresAt
    });

// A folder on this computer as one account sees it. Where it is on the disk is only its owner's
// to know; everybody else it is shared with sees its name and who shared it.
static object Place(ImportPlace place, string viewer, ImportPlaces places, Func<string, string> kind)
{
    var mine = place.OwnerId == viewer;
    return new
    {
        place.Id,
        place.Name,
        path = mine ? place.Path : null,
        kind = kind(place.Path),
        // Said plainly rather than discovered by trying: an unplugged drive is a normal thing for a
        // household to have, not an error.
        available = places.Available(place),
        mine,
        place.Shared,
        sharedBy = mine ? null : place.OwnerName,
        destination = place.DestinationPrefix
    };
}

static object Describe(UserAccount account) => new
{
    account.Id,
    account.Username,
    account.DisplayName,
    account.IsAdmin,
    account.CreatedAt,
    account.DisabledAt
};

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));

// The one call the app makes before anything else: whether this host has been set up at all,
// and who, if anybody, the browser is signed in as.
app.MapGet("/api/session", (HttpContext context, UserStore users, HostService host, Homebase.Core.Mail.MailPeople mailPeople,
    Homebase.Core.Calendar.CalendarPeople calendarPeople, Homebase.Core.Chat.ChatPeople chatPeople, Homebase.Core.Chat.ChatGuests chatGuests,
    Homebase.Core.Calls.CallService calls) =>
{
    var account = (context.Items[CurrentUser.Key] as CurrentUser)?.Account;
    return Results.Ok(new
    {
        setupNeeded = users.Count() == 0,
        hostConfigured = host.IsConfigured,
        user = account is null ? null : Describe(account),
        // Whether they have mail here, so the apps show it only to whoever does.
        mail = account is not null && mailPeople.IsOn(account.Id),
        // And their calendars.
        calendar = account is not null && calendarPeople.IsOn(account.Id),
        // And Chat, which is on unless an administrator turned it off for them.
        chat = account is not null && chatPeople.IsOn(account.Id),
        // Whether guests can come in, so the sign-in page offers them their chat. Said to whoever asks, as /c would say it.
        guests = chatGuests.On,
        // And calls, which are for everybody here once an administrator has turned them on.
        calls = account is not null && calls.On,
        callsAt = account is not null && calls.On ? LinkBase(context.Request) : null,
        // That this Uncloud takes photos from a phone, which everybody's can send: one from before it did says nothing.
        photos = account is not null
    });
});

app.MapPost("/api/session", (SignIn request, HttpContext context, UserStore users, SessionStore sessions, LoginThrottle throttle) =>
{
    var address = context.Connection.RemoteIpAddress?.ToString();
    throttle.RequireAllowed(request.Username, address);
    if (users.Authenticate(request.Username, request.Password) is not { } account)
    {
        throttle.RecordFailure(request.Username, address);
        // The same refusal either way: a sign-in form must not say which accounts exist.
        throw new LibraryException("That username and password don’t match.", "invalid_credentials");
    }
    throttle.RecordSuccess(request.Username, address);
    IssueSession(context, sessions.Create(account.Id));
    return Results.Ok(new { user = Describe(account) });
});

app.MapDelete("/api/session", (HttpContext context, SessionStore sessions) =>
{
    sessions.Delete(context.Request.Cookies[SessionCookie]);
    context.Response.Cookies.Delete(SessionCookie, new CookieOptions
    {
        Path = "/", SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps
    });
    return Results.Ok(new { signedOut = true });
});

// The first account on a fresh host, which is an administrator because somebody has to be.
// Open only while there are none: afterwards an administrator adds the rest.
app.MapPost("/api/setup", (CreateUser request, HttpContext context, UserStore users, SessionStore sessions, RemoteAccess access) =>
{
    // Until this succeeds there is nobody to refuse anybody, so whoever finds the address first
    // becomes the administrator of the host. A tunnel puts that address on the internet, so this
    // one door stays shut to it: the rest of Uncloud is reachable through the tunnel as ever.
    if (access.Answers(context.Request.Host.Host))
        throw new LibraryException(
            "Set up this Uncloud on the computer it runs on, or from a device on the same network. "
            + "The first account can’t be created over the internet.", "forbidden");

    // Checked and inserted as one transaction: until it succeeds this endpoint is open to
    // anybody, so two people racing a fresh host must not both come away administrators.
    var account = users.CreateFirstAdmin(request.Username, request.DisplayName, request.Password ?? "");
    IssueSession(context, sessions.Create(account.Id));
    return Results.Ok(new { user = Describe(account) });
});

app.MapPost("/api/account/password", (ChangePassword request, CurrentUser user, UserStore users, SessionStore sessions) =>
{
    if (users.Authenticate(user.Account.Username, request.CurrentPassword) is null)
        throw new LibraryException("That isn’t your current password.", "invalid_credentials");
    users.SetPassword(user.Id, request.NewPassword ?? "");
    // A changed password is a decision that everywhere else should be signed out.
    sessions.DeleteAllFor(user.Id, except: user.Token);
    return Results.Ok(new { changed = true });
});

app.MapGet("/api/library", (CurrentUser user, UserWorkspaces workspaces, HostService host, IFolderPicker picker) =>
{
    var state = workspaces.For(user.Account).Library.State;
    return Results.Ok(new
    {
        state.RootPath,
        state.Name,
        hostRoot = user.IsAdmin ? host.RootPath : null,
        canPickFolder = user.IsAdmin && picker.IsSupported
    });
});

app.MapGet("/api/storage", (CurrentUser user, UserWorkspaces workspaces, HostService host, UsageService usage, StorageAllotment allotment) =>
{
    var root = workspaces.For(user.Account).Root;
    // Free space is the volume's, or the share of it an administrator has allotted Uncloud, and
    // either way it is shared — that is the arrangement. What is this account's alone is how much
    // of it they are using.
    var report = allotment.Space(host.RequireRoot());
    return Results.Ok(new
    {
        freeBytes = report?.FreeBytes,
        totalBytes = report?.TotalBytes,
        usedBytes = usage.UsedBytes(root),
        // Whether the allotment, rather than the drive, is what is running out: what an
        // administrator does about it differs.
        capped = report?.Capped ?? false,
        // The added drive, by what its folder is called in this person's files. Its room is its own.
        drive = DriveFolders.At(root) is { } drive ? OnDrive(drive, usage) : null,
        // Which drive the rest is about, once there's another to tell it from.
        name = DriveFolders.At(root) is null ? null : Storage.NameOf(root)
    });
});

static object OnDrive(DriveFolder drive, UsageService usage)
{
    var room = drive.Connected ? Storage.For(drive.Target) : null;
    return new
    {
        drive.Name, connected = room is not null, freeBytes = room?.FreeBytes, totalBytes = room?.TotalBytes,
        usedBytes = room is null ? (long?)null : usage.UsedBytes(drive.Target)
    };
}

// My files, and what people here share with each other from it (docs/technical.md, Sharing with people here). Everything here
// works from the session's account: what's somebody else's is reached only by an address PersonFiles gave, which any of these
// takes as it does a path of the person's own, and only for what they were given of it.

// Each file says whether, and as what, the page can show it without it being downloaded; and whose it is and what can be
// done with it, or, of one's own, who here has it too.
static object Listed(PersonFile file)
{
    var entry = file.Entry;
    var preview = entry.IsDirectory ? null : SharePreview.Kind(entry.Name);
    return file.Owner is { } owner
        ? new
        {
            entry.Name, entry.Path, entry.IsDirectory, entry.Size, entry.ModifiedAt, preview, favorite = file.Favorite,
            owner, access = ShareAccessNames.Name(file.Access ?? ShareAccess.View), isNew = file.New, file.Leaves, file.Stays
        }
        : new
        {
            entry.Name, entry.Path, entry.IsDirectory, entry.Size, entry.ModifiedAt, preview, favorite = file.Favorite,
            people = file.With.Count > 0 ? file.With : null, entry.DriveConnected
        };
}

app.MapGet("/api/files", async (string? path, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
{
    var person = people.For(user.Account);
    var (place, listing, files) = await person.BrowseAsync(path, cancellationToken);
    return Results.Ok(new
    {
        path = place.Address,
        // The folder itself, for a star beside its name, and whose it is when it's somebody else's.
        favorite = person.IsFavorite(place),
        owner = place.IsOwn ? null : new Homebase.Core.Notes.NoteOwner(place.Owner.Id, place.Owner.DisplayName),
        access = place.IsOwn ? null : ShareAccessNames.Name(place.Access),
        // Whether what it's in has been shared since they last looked, which they're doing now.
        isNew = place.Share is { Seen: false },
        // What the added drive's folder is called, wherever in their files this is.
        drive = place.IsOwn ? listing.Drive : null,
        entries = files.Select(Listed),
        listing.SkippedCount,
        listing.IndexedAt
    });
});

// What in a folder, or any folder under it, is called something like what was typed.
app.MapGet("/api/files/search", (string? path, string? q, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
{
    var (place, results, files) = people.For(user.Account).Search(path, q, cancellationToken);
    return Results.Ok(new { path = place.Address, entries = files.Select(Listed), results.Complete });
});

// Your favorites, wherever each is: in My files, and, for an app that says it knows what they are, in what's shared with you.
// One with nothing there any more, taken away from a computer that syncs it, say, is left out, and is one again if it comes back.
app.MapGet("/api/files/favorites", async (bool? people, CurrentUser user, PeopleFiles everybody, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
    Results.Ok(new
    {
        entries = (await everybody.For(user.Account).FavoritesAsync(people == true, cancellationToken)).Select(Listed),
        drive = DriveFolders.At(workspaces.For(user.Account).Root)?.Name
    }));

app.MapPost("/api/files/favorite", async (string? path, FavoriteFile request, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
{
    await people.For(user.Account).FavoriteAsync(path, request.Favorite, cancellationToken);
    return Results.Ok(new { request.Favorite });
});

// Everything shared with the person from other people's files, each thing that was shared by itself.
app.MapGet("/api/files/shared", (CurrentUser user, PeopleFiles people) =>
    Results.Ok(new { entries = people.For(user.Account).Shared().Select(Listed) }));

app.MapPost("/api/files/shared/seen", (string? path, CurrentUser user, PeopleFiles people) =>
{
    people.For(user.Account).See(path);
    return Results.Ok(new { seen = true });
});

// Off the person's list, and no longer shared with them. Whoever's it is still has it.
app.MapDelete("/api/files/shared", (string? path, CurrentUser user, PeopleFiles people) =>
{
    people.For(user.Account).Leave(path);
    return Results.Ok(new { removed = true });
});

// Everybody else here, and what each can do with some files of the person's, all of them together.
app.MapPost("/api/files/people", async (SharedWith request, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
    Results.Ok(new { people = (await people.For(user.Account).PeopleAsync(request.Paths, cancellationToken)).Select(Sharing) }));

// One of them can do this with those from now on, or, with no access, nothing.
app.MapPut("/api/files/people", async (ShareWithPerson request, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
    Results.Ok(new
    {
        people = (await people.For(user.Account).ShareAsync(request.Paths, request.Person,
            string.IsNullOrEmpty(request.Access) ? null : ShareAccessNames.Parse(request.Access), cancellationToken, request.FromNotes)).Select(Sharing)
    }));

// What a page of the person's links to among their own, and who has each already, for sharing it along with the page.
app.MapGet("/api/files/linked", async (string? path, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
    Results.Ok(await people.For(user.Account).LinkedAsync(path, IsHere, cancellationToken)));

static object Sharing(FilePerson one) => new
{
    one.Id, one.Name, one.Mixed,
    access = one.Access is { } access ? ShareAccessNames.Name(access) : null,
    folder = one.Folder is { } folder ? ShareAccessNames.Name(folder) : null
};

// The same for a folder in My files, walked afresh each time.
app.MapGet("/api/files/size", (string? path, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
{
    var place = people.For(user.Account).At(path);
    return Results.Ok(place.Library.Size(place.Path, cancellationToken));
});

app.MapGet("/api/files/download", async (string path, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
{
    var place = people.For(user.Account).At(path);
    if (!place.CanEdit) throw OnlyShared();
    var (stream, name) = await place.Library.OpenFileAsync(place.Path, cancellationToken);
    // Always download arbitrary user content; HTML/SVG must never run on the app's origin.
    return Results.File(stream, "application/octet-stream", name, enableRangeProcessing: true);
});

static LibraryException OnlyShared() => new("This is shared with you only to look at. Only editors can download.", "forbidden");

// A file shown in the page rather than downloaded. The same few kinds as a shared link
// shows, under the same policy: nothing in My files runs on this address either.
app.MapGet("/api/files/file", (string path, HttpContext context, CurrentUser user, PeopleFiles people, PhotoPreviews previews, CancellationToken cancellationToken) =>
{
    var place = people.For(user.Account).At(path);
    return ShownFile.AnswerAsync(context, place.Library, place.Path, previews, cancellationToken);
});

// A picture a page shows, or a file it links to, named as the page names it, for a page somebody else shares: what's beside
// the page and its own, or in the folder that's shared, and nothing else of its owner's.
app.MapGet("/api/files/page-file", async (string? page, string? src, bool? download, HttpContext context, CurrentUser user, PeopleFiles people, PhotoPreviews previews, CancellationToken cancellationToken) =>
{
    var person = people.For(user.Account);
    var place = person.At(page);
    var library = place.Library;
    var target = PageSource.IsPage(place.Path) && PageSource.Resolve(place.Path, src) is { } resolved
        && library.Find(place.Path) is { IsDirectory: false } source && source.Path == place.Path
            ? resolved
            : throw new LibraryException("That isn’t in what’s shared with you.", "not_found");
    var access = (await person.PageFileAccessAsync(place, cancellationToken))(target)
        ?? throw new LibraryException("That isn’t in what’s shared with you.", "not_found");
    if (library.Find(target) is not { IsDirectory: false } found || found.Path != target)
        throw new LibraryException("That isn’t in what’s shared with you.", "not_found");
    if (download != true) return await ShownFile.AnswerAsync(context, library, target, previews, cancellationToken);
    if (access != ShareAccess.Edit) throw OnlyShared();
    var (stream, name) = await library.OpenFileAsync(target, cancellationToken);
    return Results.File(stream, "application/octet-stream", name, enableRangeProcessing: true);
});

// Where a link in a page leads for whoever's reading it. A link says where something is in the files of whoever wrote it,
// or is the address it opens at here, and either means nothing in anybody else's: this says what they have it by, if it's
// shared with them, and where it opens. The page is named as they have it, in Notes or among their files.
app.MapGet("/api/files/link", async (string? page, string? href, bool? notes, CurrentUser user, PeopleFiles people, PeopleNotes everybody, CancellationToken cancellationToken) =>
{
    var person = people.For(user.Account);
    var inNotes = notes == true;
    var (owner, library, path, its) = inNotes && PersonNotes.IsShared(page) ? InNotes() : InFiles();
    if (PageSource.IsPage(path) && PageLinks.Leads(path, href, IsHere) is { } target)
    {
        if (person.Lead(owner, library, target, inNotes) is { } lead) return Results.Ok(Led(lead));
        // A page that was under one from Notion is a page of its own, and isn't along with it.
        if (!PageSource.IsPage(target) && PageSource.Resolve(path, href) == target && (await its())(target) is not null) return Results.Ok(Led(new LinkLead(LinkPlace.Beside, "")));
    }
    // Its own person's link to what somebody else shares with them opens for them as it is.
    else if (PageLinks.IsWeb(href, host => owner.Id != user.Id && IsHere(host))) return Results.Ok(Led(new LinkLead(LinkPlace.Web, "")));
    throw new LibraryException(owner.Id == user.Id ? "This link leads to something that isn’t here any more."
        : $"What this links to isn’t shared with you. Ask {owner.DisplayName} to share it.", "not_found");

    (UserAccount, LibraryService, string, Func<Task<Func<string, ShareAccess?>>>) InNotes()
    {
        var reader = everybody.For(user.Account);
        var reached = reader.Reach(page);
        return (reached.Owner, reached.Workspace.Library, reached.Path, () => reader.FilesOfAsync(reached, cancellationToken));
    }

    (UserAccount, LibraryService, string, Func<Task<Func<string, ShareAccess?>>>) InFiles()
    {
        var place = person.At(page);
        return (place.Owner, place.Library, place.Path, () => person.PageFileAccessAsync(place, cancellationToken));
    }
});

static object Led(LinkLead lead) => new { place = lead.Place.ToString().ToLowerInvariant(), lead.Path };

// A web page, as text for the app to show — never as a page for the browser to open, so
// nothing in it runs here. The app shows only what its editor knows how to. It says where the page
// came from, which decides whether it can be changed, and which version it is, as an ETag.
app.MapGet("/api/files/page", async (string path, HttpContext context, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
{
    var person = people.For(user.Account);
    var place = person.At(path);
    var page = await place.Library.ReadPageAsync(place.Path, cancellationToken);
    var files = place.Library.AttachedTo(place.Path, page.Html, out var attachmentFolder);
    if (!place.IsOwn)
    {
        var given = await person.PageFileAccessAsync(place, cancellationToken);
        files = files.Where(file => PageSource.Resolve(place.Path, file.Href) is { } target && given(target) is not null).ToArray();
    }
    var editable = page.Editable && place.CanEdit;
    // What they can do with it is part of somebody else's, since that can change without the page changing.
    var tag = PageAnswers.WithFiles(place.IsOwn ? page.Tag : PageAnswers.SharedTag(page.Tag, editable), attachmentFolder, files);
    context.Response.Headers.ETag = tag;
    if (PageAnswers.AlreadyHas(context, tag)) return Results.StatusCode(StatusCodes.Status304NotModified);
    // What its owner has made of it isn't in what anybody else is sent.
    var html = place.IsOwn ? page.Html : PageDocument.Unlabelled(page.Html);
    return Results.Ok(new { html, kind = PageAnswers.Kind(page.Kind), editable, files, attachmentFolder, supportsColumnWidths = true });
});

// A page saved from the editor, in place of the version it was opened as, named in If-Match. One that saves as it's typed
// says which sitting it is and which of its saves this is.
app.MapPut("/api/files/page", async (string path, SavePage request, HttpContext context, CurrentUser user, PeopleFiles people, UsageService usage, ConnectedApps apps, CancellationToken cancellationToken) =>
{
    var place = people.For(user.Account).At(path, ShareAccess.Edit);
    var saved = await place.Library.SavePageAsync(place.Path, request.Content ?? "", PageAnswers.OwnTag(context.Request.Headers.IfMatch.ToString()),
        request.Sitting, request.Number, cancellationToken, today: Homebase.Core.Notes.NotesService.Day(request.Today),
        supportsTaskPlans: request.SupportsTaskPlans,
        supportsTaskTurns: request.SupportsTaskTurns, supportsColumnWidths: request.SupportsColumnWidths);
    usage.Invalidate(place.Workspace.Root);
    // Written on by its person, it isn't as an app left it any more, so there's no line about that over it.
    if (place.IsOwn) apps.See(user.Id, path);
    var tag = place.IsOwn ? saved.Tag : PageAnswers.SharedTag(saved.Tag, editable: true);
    context.Response.Headers.ETag = tag;
    return Results.Ok(new { etag = tag, saved.Merged, supportsColumnWidths = true });
});

// A page saved as a new one beside it, for when it changed while it was being edited: neither is lost.
app.MapPost("/api/files/page/copy", async (string path, SavePage request, CurrentUser user, PeopleFiles people, UsageService usage, CancellationToken cancellationToken) =>
{
    var person = people.For(user.Account);
    var place = person.At(path, ShareAccess.Edit);
    var kept = await place.Library.KeepPageCopyAsync(place.Path, request.Content ?? "", cancellationToken, request.Sitting, place.IsOwn ? null : user.Id);
    usage.Invalidate(place.Workspace.Root);
    return Results.Ok(new
    {
        path = person.KeepCopy(place, kept), name = kept.Path[(kept.Path.LastIndexOf('/') + 1)..], supportsColumnWidths = true
    });
});

// Copying, moving and deleting, in this account's own folder or in one that somebody lets them change. The folders an account
// syncs with its computers are Syncthing's to keep, so they are left where they are.
app.MapPost("/api/files/copy", async (EditFiles request, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
    Results.Ok(new { items = await people.For(user.Account).CopyAsync(request.Paths, request.Destination, cancellationToken) }));

app.MapPost("/api/files/move", async (EditFiles request, CurrentUser user, PeopleFiles people, FileMoves moves, CancellationToken cancellationToken) =>
{
    var person = people.For(user.Account);
    // To another drive it's copied, which can take hours: whoever knows how to follow that is told it's begun instead.
    return request is { Background: true, Paths: { } paths } && person.Crosses(paths, request.Destination)
        ? Results.Ok(new { items = Array.Empty<EditedEntry>(), moving = moves.Start(user.Account, paths, request.Destination) })
        : Results.Ok(new { items = await person.MoveAsync(request.Paths, request.Destination, cancellationToken) });
});

// What's moving to another drive, and how far it's got, for as long as it takes. Stopping one leaves it where it was.
app.MapGet("/api/files/moves", (CurrentUser user, FileMoves moves) => Results.Ok(new { moves = moves.List(user.Id) }));
app.MapDelete("/api/files/moves/{id}", async (string id, CurrentUser user, FileMoves moves) =>
{
    await moves.StopAsync(user.Id, id);
    return Results.Ok(new { moves = moves.List(user.Id) });
});

app.MapPost("/api/files/rename", async (RenameFile request, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
    Results.Ok(await people.For(user.Account).RenameAsync(request.Path, request.Name, cancellationToken)));

app.MapPost("/api/files/folder", async (NewFolder request, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
    Results.Ok(new { path = await people.For(user.Account).CreateFolderAsync(request.Path, request.Name, cancellationToken) }));

// Deleting moves things into the bin, which is still their owner's folder and still takes room,
// so nothing is freed until the bin lets go of it. Whatever was deleted stops being shared: a new
// file given its name later is a different file, and nobody chose to share that. Its comments go
// with it, so they aren't read as being about whatever is given its name next.
app.MapPost("/api/files/delete", async (EditFiles request, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
    Results.Ok(new { deleted = await people.For(user.Account).DeleteAsync(request.Paths, cancellationToken) }));

// Files sent from the browser, from whichever computer or phone somebody is using, into their own
// folder, or one that somebody lets them change. An
// upload is gathered out of sight a file at a time, always in their own, and put in place whole when it finishes. One
// of the same files that never finished is picked up instead, and says which of them it has.
app.MapPost("/api/uploads", async (BeginUpload request, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
    Results.Ok(await people.For(user.Account).BeginUploadAsync(
        request.Destination, request.Bytes, request.Merge, request.Files, cancellationToken)));

// Uploads that were begun and never finished — a page closed partway — for the next page to offer
// to pick up, put in place as they are, or throw away.
app.MapGet("/api/uploads", (CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
    Results.Ok(workspaces.For(user.Account).Library.UnfinishedUploads(cancellationToken)));

// Which of the files about to be sent are already where they're going, so that a folder added again
// need only send what is new or changed in it. Asked before the upload begins, and only ever read.
app.MapPost("/api/uploads/compare", (CompareUpload request, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
{
    var place = people.For(user.Account).At(request.Destination, ShareAccess.Edit);
    return Results.Ok(place.Library.CompareUpload(place.Path, request.Files, cancellationToken));
});

// One file of an upload, as the request body. The path says where it sits in the upload — its name,
// or its place in a folder being sent — and only ever inside it.
// A file too big to send in one go comes a piece at a time instead: `offset` says where in it this
// piece starts and `size` how big the whole file is, and it's put in place once the last piece is in.
app.MapPut("/api/uploads/{id}", async (string id, string? path, long? modified, long? offset, long? size, HttpContext context, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
{
    // A photo library's videos are far larger than the default limit on a request, and the drive's
    // free space is what decides whether one fits, which the upload checks for itself.
    if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        limit.MaxRequestBodySize = null;
    var library = workspaces.For(user.Account).Library;
    var changed = SentWhen(modified);
    var bytes = offset is null && size is null
        ? await library.ReceiveAsync(id, path, context.Request.Body, context.Request.ContentLength, changed, cancellationToken)
        : offset is { } from && size is { } whole
            ? await library.ReceivePieceAsync(id, path, context.Request.Body, context.Request.ContentLength, changed, from, whole, cancellationToken)
            : throw new LibraryException("Say where this piece of the file starts, and how big the file is.");
    return Results.Ok(new { bytes });
});

// How much of a file being sent in pieces has arrived, asked after a piece went unanswered so that
// the page carries on from there.
app.MapGet("/api/uploads/{id}/piece", (string id, string? path, long size, long? modified, CurrentUser user, UserWorkspaces workspaces) =>
    Results.Ok(new { bytes = workspaces.For(user.Account).Library.PieceArrived(id, path, size, SentWhen(modified)) }));

// A date the browser can't have meant is left out rather than refusing the file over it.
static DateTimeOffset? SentWhen(long? modified) =>
    modified is > 0 and < 253402300800000 ? DateTimeOffset.FromUnixTimeMilliseconds(modified.Value) : null;

app.MapPost("/api/uploads/{id}/finish", async (string id, FinishUpload request, CurrentUser user, PeopleFiles people, CancellationToken cancellationToken) =>
{
    var finished = await people.For(user.Account).FinishUploadAsync(id, request.Destination, request.Merge, cancellationToken);
    return Results.Ok(new { items = finished.Items, replaced = finished.Replaced });
});

app.MapDelete("/api/uploads/{id}", async (string id, CurrentUser user, UserWorkspaces workspaces, UsageService usage, CancellationToken cancellationToken) =>
{
    var workspace = workspaces.For(user.Account);
    await workspace.Library.CancelUploadAsync(id, cancellationToken);
    usage.Invalidate(workspace.Root);
    return Results.Ok(new { });
});

app.MapGet("/api/bin", async (CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
    Results.Ok(await workspaces.For(user.Account).Library.BinAsync(cancellationToken)));

app.MapPost("/api/bin/restore", async (BinItems request, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
    Results.Ok(new { items = await workspaces.For(user.Account).Library.RestoreAsync(request.Ids, cancellationToken) }));

app.MapPost("/api/bin/delete", async (BinItems request, CurrentUser user, UserWorkspaces workspaces, UsageService usage, CancellationToken cancellationToken) =>
{
    var workspace = workspaces.For(user.Account);
    var deleted = await workspace.Library.DeleteFromBinAsync(request.Ids, cancellationToken);
    usage.Invalidate(workspace.Root);
    return Results.Ok(new { deleted });
});

app.MapPost("/api/bin/empty", async (CurrentUser user, UserWorkspaces workspaces, UsageService usage, CancellationToken cancellationToken) =>
{
    var workspace = workspaces.For(user.Account);
    var deleted = await workspace.Library.EmptyBinAsync(cancellationToken);
    usage.Invalidate(workspace.Root);
    return Results.Ok(new { deleted });
});

// Sharing by link. Somebody picks files or folders of their own and gets an address anyone can open
// without an account, to look at them (Viewer), to comment on them as well (Commenter), or to change
// the pages they could change themselves and download (Editor). They can change that, or turn the
// link off, whenever they like; the address then stops working at once.

// Whether a name in an address is one this Uncloud is reached by, so that a link to it leads somewhere here.
bool IsHere(string host) => binding.AllowedHosts.Contains(host) || remote.Answers(host)
    || (binding.PublicUrlConfigured && Uri.TryCreate(binding.PublicUrl, UriKind.Absolute, out var given) && given.Host.Equals(host, StringComparison.OrdinalIgnoreCase));

// The address links are opened at: wherever other computers reach this Uncloud, or failing that the
// one this page is open at, which is the best there is and works at least here.
string LinkBase(HttpRequest request) => (Reachable() ?? $"{request.Scheme}://{request.Host}").TrimEnd('/');

// A link as its owner sees it: the address to send, and what it shares now, which may have gone.
static object LinkView(ShareLink link, LibraryService library, string at) => new
{
    link.Id,
    url = link.Token is null ? null : $"{at}/s/{link.Token}",
    access = ShareAccessNames.Name(link.Access),
    link.CreatedAt,
    items = link.Paths.Select(path => LinkedItem(library, path)),
    linked = link.Linked.Select(path => LinkedItem(library, path))
};

static object LinkedItem(LibraryService library, string path) => library.Find(path) is { } entry
    ? new { path, name = entry.Name, isDirectory = entry.IsDirectory, here = true }
    : new { path, name = path[(path.LastIndexOf('/') + 1)..], isDirectory = false, here = false };

app.MapGet("/api/shares", (HttpContext context, CurrentUser user, ShareLinks links, UserWorkspaces workspaces, PeopleFiles people) =>
{
    var library = workspaces.For(user.Account).Library;
    var at = LinkBase(context.Request);
    return Results.Ok(new
    {
        // Whether anybody outside this computer can open a link at all.
        reachable = Reachable() is not null,
        links = links.List(user.Id).Select(link => LinkView(link, library, at)),
        // What's shared with people here instead, or as well, for saying so before any of it is deleted.
        withPeople = people.For(user.Account).WithPeople()
    });
});

app.MapPost("/api/shares", (ShareFiles request, HttpContext context, CurrentUser user, ShareLinks links, UserWorkspaces workspaces) =>
{
    var library = workspaces.For(user.Account).Library;
    var link = links.Create(user.Id, library.ShareablePaths(request.Paths), ShareAccessNames.Parse(request.Access));
    return Results.Ok(LinkView(link, library, LinkBase(context.Request)));
});

// What people with it can do from now on, or, with linked, what else it leads to from the page it shares.
app.MapPatch("/api/shares/{id}", (string id, ChangeShare request, HttpContext context, CurrentUser user, ShareLinks links, UserWorkspaces workspaces) =>
{
    var library = workspaces.For(user.Account).Library;
    ShareAccess? access = request.Linked is null || request.Access is not null ? ShareAccessNames.Parse(request.Access) : null;
    Func<ShareLink, IReadOnlyList<string>>? leads = null;
    if (request.Linked is { } linked)
    {
        // One it leads to already stays, though it can't be found just now; any other has to be there. They're looked for
        // before it's changed, or everybody would wait for a drive that's slow to answer.
        var added = linked.Except(links.List(user.Id).FirstOrDefault(one => one.Id == id)?.Linked ?? [], StringComparer.Ordinal).ToArray();
        var there = added.Length == 0 ? [] : library.ShareablePaths(added);
        leads = now => [.. now.Linked.Intersect(linked, StringComparer.Ordinal).Union(there, StringComparer.Ordinal)];
    }
    var link = links.Change(user.Id, id, access, leads);
    return Results.Ok(LinkView(link, library, LinkBase(context.Request)));
});

app.MapDelete("/api/shares/{id}", (string id, CurrentUser user, ShareLinks links) =>
{
    links.Remove(user.Id, id);
    return Results.Ok(new { removed = true });
});

// What a link leads to, for whoever has it. None of this needs an account, so all of it starts from
// the link: whose files, and which of them. A link that was turned off, or whose owner can't sign in
// any more, is no link at all, and says nothing about which.
(ShareLink Link, UserAccount Owner, LibraryService Library) Shared(string token, ShareLinks links, UserStore users, UserWorkspaces workspaces) =>
    links.Find(token) is { } link && users.Find(link.UserId) is { IsActive: true } owner
        ? (link, owner, workspaces.For(owner).Library)
        : throw new LibraryException(
            "Nothing is shared at this address. The link may have been turned off, or part of it may be missing.", "not_found");

static LibraryException OnlyToLookAt() =>
    new("This link doesn’t allow downloading. Only editors can download.", "forbidden");

static LibraryException NotToComment() =>
    new("This link doesn’t allow comments.", "forbidden");

static LibraryException NotToChange() =>
    new("This link doesn’t allow editing.", "forbidden");

// Where a visitor asked to look, once it's known to be something the link actually shares. A hidden
// name, a link, or a path that climbs out is answered the same as a name that isn't there: saying
// which of those it was would tell them about files the link never listed.
static string SharedInside(ShareLink link, LibraryService library, string? path, string choose)
{
    var inside = link.Locate(path) ?? throw new LibraryException(choose);
    if (library.Find(inside) is null)
        throw new LibraryException("That isn’t in what was shared.", "not_found");
    return inside;
}

// One thing in a link as a visitor sees it: its name, and where it is inside what was shared — never
// where it is in its owner's folder.
static object Visible(string name, string path, LibraryEntry entry) => new
{
    name,
    path,
    entry.IsDirectory,
    entry.Size,
    entry.ModifiedAt,
    preview = entry.IsDirectory ? null : SharePreview.Kind(entry.Name)
};

// The top of a link: what it shares that's still there.
static object[] SharedItems(ShareLink link, LibraryService library) =>
    link.Items.Select(item => (item, entry: library.Find(item.Path)))
        .Where(found => found.entry is not null)
        .Select(found => Visible(found.item.Name, found.item.Name, found.entry!))
        .ToArray();

app.MapGet("/api/shared/{token}", (string token, ShareLinks links, UserStore users, UserWorkspaces workspaces) =>
{
    var (link, owner, library) = Shared(token, links, users, workspaces);
    return Results.Ok(new { sharedBy = owner.DisplayName, access = ShareAccessNames.Name(link.Access), items = SharedItems(link, library) });
});

app.MapGet("/api/shared/{token}/files", async (string token, string? path, ShareLinks links, UserStore users, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
{
    var (link, _, library) = Shared(token, links, users, workspaces);
    if (link.Locate(path) is not { } located)
        return Results.Ok(new { path = "", entries = SharedItems(link, library), skippedCount = 0 });
    if (library.Find(located) is null)
        throw new LibraryException("That isn’t in what was shared.", "not_found");
    var listing = await library.BrowseAsync(located, cancellationToken);
    var at = path!.Trim('/');
    return Results.Ok(new
    {
        path = at,
        entries = listing.Entries.Select(entry => Visible(entry.Name, $"{at}/{entry.Name}", entry)),
        listing.SkippedCount
    });
});

app.MapGet("/api/shared/{token}/size", (string token, string? path, ShareLinks links, UserStore users, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
{
    var (link, _, library) = Shared(token, links, users, workspaces);
    var inside = SharedInside(link, library, path, "Choose a folder in what was shared.");
    return Results.Ok(library.Size(inside, cancellationToken));
});

// A file shown in the page, for either kind of link. Only kinds that can't run anything on this
// address are ever shown; the rest are only downloaded, where the link allows that.
app.MapGet("/api/shared/{token}/file", (string token, string? path, HttpContext context, ShareLinks links, UserStore users, UserWorkspaces workspaces, PhotoPreviews previews, CancellationToken cancellationToken) =>
{
    var (link, _, library) = Shared(token, links, users, workspaces);
    var inside = SharedInside(link, library, path, "Choose a file in what was shared.");
    return ShownFile.AnswerAsync(context, library, inside, previews, cancellationToken);
});

// A shared web page, as text for the app to show, the same as one of your own. It can be changed
// through the link only when the link lets people edit, and only if its owner could change it.
app.MapGet("/api/shared/{token}/page", async (string token, string? path, HttpContext context, ShareLinks links, UserStore users, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
{
    var (link, _, library) = Shared(token, links, users, workspaces);
    var inside = SharedInside(link, library, path, "Choose a page in what was shared.");
    var page = await library.ReadPageAsync(inside, cancellationToken);
    var editable = link.CanEdit && page.Editable;
    // Access can change without changing the page bytes.
    var files = library.AttachedTo(inside, page.Html, out var attachmentFolder);
    var tag = PageAnswers.WithFiles(PageAnswers.SharedTag(page.Tag, editable), attachmentFolder, files);
    context.Response.Headers.CacheControl = "private, no-cache";
    context.Response.Headers.ETag = tag;
    if (PageAnswers.AlreadyHas(context, tag)) return Results.StatusCode(StatusCodes.Status304NotModified);
    return Results.Ok(new { html = page.Html, kind = PageAnswers.Kind(page.Kind), editable, files, attachmentFolder, supportsColumnWidths = true });
});

// A page saved by somebody with a link that lets people edit, exactly as its owner saves one: in
// place of the version it was opened as, which goes to its owner's Trash, and only if it hasn't
// changed since. Its owner's room is what it takes.
app.MapPut("/api/shared/{token}/page", async (string token, string? path, SavePage request, HttpContext context, ShareLinks links, UserStore users, UserWorkspaces workspaces, UsageService usage, CancellationToken cancellationToken) =>
{
    var (link, owner, library) = Shared(token, links, users, workspaces);
    if (!link.CanEdit) throw NotToChange();
    var inside = SharedInside(link, library, path, "Choose a page in what was shared.");
    // Editors can send what they opened (a shared representation tag) or the content tag from a prior save.
    var expected = PageAnswers.OwnTag(context.Request.Headers.IfMatch.ToString());
    var saved = await library.SavePageAsync(inside, request.Content ?? "", expected, request.Sitting, request.Number, cancellationToken,
        today: Homebase.Core.Notes.NotesService.Day(request.Today), supportsTaskPlans: request.SupportsTaskPlans,
        supportsTaskTurns: request.SupportsTaskTurns, supportsColumnWidths: request.SupportsColumnWidths);
    usage.Invalidate(workspaces.For(owner).Root);
    // The version as GET names it, so an editor left open can ask whether it's still that.
    var tag = PageAnswers.SharedTag(saved.Tag, editable: true);
    context.Response.Headers.ETag = tag;
    return Results.Ok(new { etag = tag, saved.Merged, supportsColumnWidths = true });
});

// A page saved as a new one beside it, for when it changed while it was being edited. Beside a page
// in a shared folder, the copy is in the link too; beside a page shared on its own, it's in its
// owner's folder only, for them to look at, and the link says it isn't in what was shared.
app.MapPost("/api/shared/{token}/page/copy", async (string token, string? path, SavePage request, ShareLinks links, UserStore users, UserWorkspaces workspaces, UsageService usage, CancellationToken cancellationToken) =>
{
    var (link, owner, library) = Shared(token, links, users, workspaces);
    if (!link.CanEdit) throw NotToChange();
    var inside = SharedInside(link, library, path, "Choose a page in what was shared.");
    var saved = await library.SavePageCopyAsync(inside, request.Content ?? "", cancellationToken, request.Sitting, link.Id);
    usage.Invalidate(workspaces.For(owner).Root);
    var name = saved[(saved.LastIndexOf('/') + 1)..];
    var at = path!.Trim('/');
    var folder = at.Contains('/') ? at[..at.LastIndexOf('/')] : null;
    return Results.Ok(new { path = folder is null ? null : $"{folder}/{name}", name, supportsColumnWidths = true });
});

// A picture a shared page shows, or a file it links to, named as the page names it. A page shared on
// its own keeps its pictures and files in a folder beside it, which the link doesn't share, so what's
// in that folder can be reached from the page too — and nothing else the link doesn't share.
app.MapGet("/api/shared/{token}/page-file", async (string token, string? page, string? src, bool? download, HttpContext context, ShareLinks links, UserStore users, UserWorkspaces workspaces, PhotoPreviews previews, CancellationToken cancellationToken) =>
{
    var (link, _, library) = Shared(token, links, users, workspaces);
    var pagePath = SharedInside(link, library, page, "Choose a page in what was shared.");
    var target = PageSource.IsPage(pagePath)
        && PageSource.Resolve(pagePath, src) is { } resolved
        // Capitals count, as they do to the drive, so a differently named folder never borrows this one's sharing.
        && (link.Reaches(resolved)
            || PageSource.Companions(pagePath).Any(folder => PageSource.Inside(resolved, folder)))
        && library.Find(resolved) is { IsDirectory: false }
            ? resolved
            : throw new LibraryException("That isn’t in what was shared.", "not_found");
    if (download != true) return await ShownFile.AnswerAsync(context, library, target, previews, cancellationToken);
    if (!link.CanDownload) throw OnlyToLookAt();
    var (stream, name) = await library.OpenFileAsync(target, cancellationToken);
    return Results.File(stream, "application/octet-stream", name, enableRangeProcessing: true);
});

// Where a link in a shared page leads, for whoever has the link to it: to what else that shares, by what they know it by.
app.MapGet("/api/shared/{token}/link", (string token, string? page, string? href, ShareLinks links, UserStore users, UserWorkspaces workspaces) =>
{
    var (link, _, library) = Shared(token, links, users, workspaces);
    var inside = SharedInside(link, library, page, "Choose a page in what was shared.");
    if (PageSource.IsPage(inside) && PageLinks.Leads(inside, href, IsHere) is { } target)
    {
        if (library.FindSpelled([target]) is [{ } entry] && link.Known(entry.Path) is { } known)
            return Results.Ok(Led(new LinkLead(entry.IsDirectory ? LinkPlace.Folder : PageSource.IsPage(entry.Path) ? LinkPlace.Page : LinkPlace.File, known)));
        if (!PageSource.IsPage(target) && PageSource.Resolve(inside, href) == target && PageSource.Companions(inside).Any(folder => PageSource.Inside(target, folder))
            && library.Find(target) is { IsDirectory: false })
            return Results.Ok(Led(new LinkLead(LinkPlace.Beside, "")));
    }
    else if (PageLinks.IsWeb(href, IsHere)) return Results.Ok(Led(new LinkLead(LinkPlace.Web, "")));
    throw new LibraryException("What this links to isn’t in what was shared.", "not_found");
});

app.MapGet("/api/shared/{token}/download", async (string token, string? path, ShareLinks links, UserStore users, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
{
    var (link, _, library) = Shared(token, links, users, workspaces);
    if (!link.CanDownload) throw OnlyToLookAt();
    var inside = SharedInside(link, library, path, "Choose a file in what was shared.");
    var (stream, name) = await library.OpenFileAsync(inside, cancellationToken);
    // A download, like every other: nothing anybody shares runs on this address.
    return Results.File(stream, "application/octet-stream", name, enableRangeProcessing: true);
});

// A folder in a link, or all of it, as one zip, written as it's read.
app.MapGet("/api/shared/{token}/zip", async (string token, string? path, HttpContext context, ShareLinks links, UserStore users, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
{
    var (link, owner, library) = Shared(token, links, users, workspaces);
    if (!link.CanDownload) throw OnlyToLookAt();
    (string Name, string Path)[] items;
    string zipName;
    if (link.Locate(path) is { } inside)
    {
        var entry = library.Find(inside) ?? throw new LibraryException("That’s no longer here.", "not_found");
        items = [(entry.Name, inside)];
        zipName = entry.Name;
    }
    else
    {
        items = link.Items.Where(item => library.Find(item.Path) is not null).Select(item => (item.Name, item.Path)).ToArray();
        if (items.Length == 0) throw new LibraryException("Nothing that was shared is here any more.", "not_found");
        zipName = items.Length == 1 ? items[0].Name : $"Shared by {owner.DisplayName}";
    }
    context.Response.ContentType = "application/zip";
    context.Response.Headers.ContentDisposition =
        new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileNameStar = $"{zipName}.zip" }.ToString();
    await library.ZipAsync(items, context.Response.Body, cancellationToken);
    return Results.Empty;
});

// Comments on files (docs/technical.md, Comments): through a link that lets people comment, and by
// the files' owner in My files. They belong to the file, so whoever can comment on it reads the same
// ones whichever link they came by. A link only to look at reads none, and leaves none.

// The key a browser keeps to delete its own comments again, sent with each request that needs it.
const string CommenterHeader = "X-Uncloud-Commenter";

// The file a link's visitor is commenting on, once it's known the link lets them and it's a file.
(ShareLink Link, UserAccount Owner, string Path) Commentable(string token, string? path, ShareLinks links, UserStore users, UserWorkspaces workspaces)
{
    var (link, owner, library) = Shared(token, links, users, workspaces);
    if (!link.CanComment) throw NotToComment();
    var inside = SharedInside(link, library, path, "Choose a file in what was shared.");
    var entry = library.Find(inside)!;
    if (entry.IsDirectory) throw new LibraryException("Choose a file to comment on.");
    return (link, owner, entry.Path);
}

static Func<ShareComment, bool> Visitors(HttpContext context)
{
    var key = ShareComments.Fingerprint(context.Request.Headers[CommenterHeader].ToString());
    return comment => !comment.ByOwner && key is not null && comment.AuthorKey == key;
}

app.MapGet("/api/shared/{token}/comments", (string token, string? path, HttpContext context, ShareLinks links, UserStore users, UserWorkspaces workspaces, ShareComments comments) =>
{
    var (_, owner, inside) = Commentable(token, path, links, users, workspaces);
    var mine = Visitors(context);
    return Results.Ok(new { comments = comments.List(owner.Id, inside).Select(comment => PageAnswers.Comment(comment, mine(comment))) });
});

app.MapPost("/api/shared/{token}/comments", (string token, string? path, NewComment request, HttpContext context, ShareLinks links, UserStore users, UserWorkspaces workspaces, ShareComments comments) =>
{
    var (link, owner, inside) = Commentable(token, path, links, users, workspaces);
    var writer = new CommentWriter(request.Author ?? "", IsOwner: false, context.Request.Headers[CommenterHeader].ToString(), link.Id);
    var comment = comments.Add(owner.Id, inside, new CommentDraft(request.Body, request.Quote, request.Prefix, request.Suffix, request.ReplyTo), writer);
    return Results.Ok(PageAnswers.Comment(comment, comment.AuthorKey is not null));
});

app.MapPost("/api/shared/{token}/comments/{id}/resolve", (string token, string id, string? path, ResolveComment request, HttpContext context, ShareLinks links, UserStore users, UserWorkspaces workspaces, ShareComments comments) =>
{
    var (_, owner, inside) = Commentable(token, path, links, users, workspaces);
    var comment = comments.Resolve(owner.Id, inside, id, request.Resolved, request.Name ?? "");
    return Results.Ok(PageAnswers.Comment(comment, Visitors(context)(comment)));
});

app.MapDelete("/api/shared/{token}/comments/{id}", (string token, string id, string? path, HttpContext context, ShareLinks links, UserStore users, UserWorkspaces workspaces, ShareComments comments) =>
{
    var (_, owner, inside) = Commentable(token, path, links, users, workspaces);
    comments.Remove(owner.Id, inside, id, Visitors(context));
    return Results.Ok(new { removed = true });
});

// The same for a file of your own, in My files: every comment on it, from every link, under your own
// name. Yours to resolve and delete, whoever wrote them. On one that somebody here shares with you to comment on, they're
// under your name too, and only yours are yours to delete.
static (FilePlace Place, string File) Commented(PeopleFiles people, CurrentUser user, string? path)
{
    var place = people.For(user.Account).At(path, ShareAccess.Comment);
    return place.Library.Find(place.Path) switch
    {
        null => throw new LibraryException("This file is no longer here.", "not_found"),
        { IsDirectory: true } => throw new LibraryException("Choose a file to comment on."),
        var entry => (place, entry.Path)
    };
}

static bool IsMine(ShareComment comment, FilePlace place, CurrentUser user) => place.IsOwn ? comment.ByOwner : comment.IsBy(user.Id);

app.MapGet("/api/files/comments", (string? path, CurrentUser user, PeopleFiles people, ShareComments comments, ShareLinks links,
    Homebase.Core.Notes.PeopleNotes notes) =>
{
    var (place, file) = Commented(people, user, path);
    return Results.Ok(new
    {
        comments = comments.List(place.Owner.Id, file).Select(comment => PageAnswers.Comment(comment, IsMine(comment, place, user))),
        // Whether anybody but its owner can comment on it now, through any link or as somebody it's shared with here.
        commenting = !place.IsOwn || links.Reaching(user.Id, file).Any(link => link.CanComment)
            || people.For(user.Account).AnybodyComments(file) || notes.For(user.Account).AnybodyComments(file)
    });
});

app.MapPost("/api/files/comments", (string? path, NewComment request, CurrentUser user, PeopleFiles people, ShareComments comments) =>
{
    var (place, file) = Commented(people, user, path);
    var comment = comments.Add(place.Owner.Id, file, new CommentDraft(request.Body, request.Quote, request.Prefix, request.Suffix, request.ReplyTo),
        place.IsOwn ? CommentWriter.Owner(user.Account.DisplayName) : CommentWriter.Person(user.Account.DisplayName, user.Id));
    return Results.Ok(PageAnswers.Comment(comment, true));
});

app.MapPost("/api/files/comments/{id}/resolve", (string id, string? path, ResolveComment request, CurrentUser user, PeopleFiles people, ShareComments comments) =>
{
    var (place, file) = Commented(people, user, path);
    var comment = comments.Resolve(place.Owner.Id, file, id, request.Resolved, user.Account.DisplayName);
    return Results.Ok(PageAnswers.Comment(comment, IsMine(comment, place, user)));
});

app.MapDelete("/api/files/comments/{id}", (string id, string? path, CurrentUser user, PeopleFiles people, ShareComments comments) =>
{
    var (place, file) = Commented(people, user, path);
    comments.Remove(place.Owner.Id, file, id, comment => place.IsOwn || comment.IsBy(user.Id));
    return Results.Ok(new { removed = true });
});

// What people have said lately on your files, for Shared links, with how many are new since you last
// looked: there's no other telling. Each says which file, in My files, and whether it's still there.
app.MapGet("/api/comments/recent", (CurrentUser user, UserWorkspaces workspaces, ShareComments comments) =>
{
    var library = workspaces.For(user.Account).Library;
    var (recent, unseen, seenAt) = comments.Recent(user.Id, 30);
    return Results.Ok(new
    {
        unseen,
        seenAt,
        comments = recent.Select(comment => new
        {
            comment.Id,
            comment.Path,
            name = comment.Path[(comment.Path.LastIndexOf('/') + 1)..],
            here = library.Find(comment.Path) is { IsDirectory: false },
            comment.Author,
            comment.Body,
            comment.Quote,
            reply = comment.ReplyTo is not null,
            comment.CreatedAt
        })
    });
});

app.MapGet("/api/comments/unseen", (CurrentUser user, ShareComments comments) =>
    Results.Ok(new { unseen = comments.Unseen(user.Id) }));

// Seen, up to the newest comment Shared links showed: one that arrived since stays new. Answers how
// many are still new, for the sidebar.
app.MapPost("/api/comments/seen", (SeenComments request, CurrentUser user, ShareComments comments) =>
{
    if (string.IsNullOrEmpty(request.Through)) throw new LibraryException("Say which comment was the newest one shown.");
    comments.MarkSeen(user.Id, request.Through);
    return Results.Ok(new { unseen = comments.Unseen(user.Id) });
});

// Each person's own files in this Uncloud's backups: which backups there are, what was in their
// folder in one, and restoring from it. Never anybody else's: the folder is found from the
// session's account, and nothing in a request can name another.
// Whether there are backups to look in at all, answered without asking the storage, so My files
// can say so on every visit without waiting.
app.MapGet("/api/backups/available", (BackupService backups) => Results.Ok(new { configured = backups.IsConfigured }));

// With what else of theirs the backups keep, which comes back only with the whole host: their mail
// (its copy is in their folder, but hidden, and the accounts are in the control database), and the
// password vault, theirs or, for an administrator without one, the household's.
app.MapGet("/api/backups", async (CurrentUser user, BackupService backups, Homebase.Core.Mail.MailAccountStore mail,
    VaultLinks vaultLinks, CancellationToken cancellationToken) =>
{
    if (!backups.IsConfigured) return Results.Ok(new { configured = false, backups = Array.Empty<object>() });
    var snapshots = await backups.SnapshotsAsync(cancellationToken);
    var vault = !backups.KeepsVault ? null
        : vaultLinks.ForUser(user.Id) is not null ? "yours"
        : user.IsAdmin ? "household"
        : null;
    return Results.Ok(new
    {
        configured = true,
        backups = snapshots.Reverse().Select(snapshot => new { id = snapshot.Id, time = snapshot.Time }),
        alsoKept = new { mail = mail.For(user.Id).Select(account => account.Address), passwords = vault }
    });
});

app.MapGet("/api/backups/{id}/files", async (string id, string? path, CurrentUser user, BackupService backups, CancellationToken cancellationToken) =>
    Results.Ok(await backups.BrowseAsync(id, user.Id, path, cancellationToken)));

app.MapPost("/api/backups/{id}/restore", async (string id, RestoreFromBackup request, CurrentUser user, UserWorkspaces workspaces, BackupService backups, UsageService usage, CancellationToken cancellationToken) =>
{
    var workspace = workspaces.For(user.Account);
    var library = workspace.Library;
    // Each arrives on the drive it goes back to, and nothing is put in place until all of it is here.
    var arriving = new List<string>();
    try
    {
        var restored = new List<RestoredItem>();
        foreach (var there in (request.Paths ?? []).GroupBy(library.RestoresOnDrive).DefaultIfEmpty())
        {
            var on = there is { Key: true } ? there.First() : "";
            arriving.Add(library.RestoreFolder(on));
            restored.AddRange(await backups.RestoreForAsync(
                id, user.Id, there?.ToArray(), arriving[^1], bytes => library.NeedRoomForRestore(bytes, on), cancellationToken));
        }
        return Results.Ok(new { items = await library.PutBackFromBackupAsync(restored, cancellationToken) });
    }
    finally
    {
        foreach (var folder in arriving)
        // Best effort. Once the restore has finished, a failure here must not replace that
        // success: the person would try again and get a second copy. If the restore failed,
        // this still leaves that failure as the answer.
        try { LibraryService.ForgetRestoreFolder(folder); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException)
        {
            app.Logger.LogWarning(error, "Couldn’t remove the folder a restore arrived in");
        }
        usage.Invalidate(workspace.Root);
    }
});

// Everything in one folder of one's own, as it was in a backup. What's here as it was stays and
// isn't fetched; what's gone comes back where it was; what's changed since stays, with the backup's
// copy beside it. Folders here are filled in rather than copied. The answer is counts of files.
app.MapPost("/api/backups/{id}/restore-all", async (string id, RestoreAllFromBackup request, CurrentUser user, UserWorkspaces workspaces, BackupService backups, UsageService usage, CancellationToken cancellationToken) =>
{
    var workspace = workspaces.For(user.Account);
    var library = workspace.Library;
    var arriving = new List<string>();
    try
    {
        // All of somebody's files are on both drives, and each part comes back on its own.
        List<string?> parts = [request.Path];
        if (string.IsNullOrEmpty(request.Path?.Trim('/')) && await backups.DriveInAsync(id, user.Id, cancellationToken) is { } drive) parts.Add(drive);
        var restored = new List<(RestoreAllPlan Plan, string? Folder)>();
        foreach (var part in parts)
        {
            RestoreAllPlan? plan = null;
            var on = part ?? "";
            arriving.Add(library.RestoreFolder(on));
            var folder = await backups.RestoreAllForAsync(id, user.Id, part, arriving[^1],
                (folder, found) => (plan = library.PlanRestoreAll(folder, found)).Paths, bytes => library.NeedRoomForRestore(bytes, on), cancellationToken);
            restored.Add((plan!, folder));
        }
        return Results.Ok(await library.MergeFromBackupAsync(
            restored.Select(part => (part.Plan.Folder, part.Folder, part.Plan.Unchanged)).ToArray(), cancellationToken));
    }
    finally
    {
        // Best effort, as for a restore of a few things.
        foreach (var folder in arriving)
        try { LibraryService.ForgetRestoreFolder(folder); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or LibraryException)
        {
            app.Logger.LogWarning(error, "Couldn’t remove the folder a restore arrived in");
        }
        usage.Invalidate(workspace.Root);
    }
});

app.MapGet("/api/providers/dropbox", (CurrentUser user, UserWorkspaces workspaces) =>
{
    var dropbox = workspaces.For(user.Account).Dropbox;
    return Results.Ok(new
    {
        configured = dropbox.IsConfigured,
        connected = dropbox.IsConnected,
        accountName = dropbox.AccountName
    });
});

app.MapPost("/api/providers/dropbox/connect", (HttpContext context, CurrentUser user, UserWorkspaces workspaces, DropboxAuthFlow flow) =>
{
    var appKey = workspaces.For(user.Account).Dropbox.AppKey;
    // Uncloud's own app can only hand a finished sign-in back at the loopback address, so where
    // that cannot arrive there is nowhere for Dropbox to return to at all — every address it would
    // return to has to be registered with the app beforehand, and the whole point of Uncloud's own
    // app is that nobody had to register anything. So ask Dropbox for no return trip: it shows the
    // code, and the person brings it back themselves. One paste, and it works from any computer.
    if (RelayCannotFinish(context) is not null)
        return Results.Ok(new
        {
            authorizeUrl = flow.BeginWithoutReturn(user.Id, appKey),
            // The page has to know to ask for the code rather than wait for a browser that is
            // never coming back.
            paste = true
        });
    return Results.Ok(new
    {
        authorizeUrl = flow.Begin(user.Id, appKey, relay.Callback,
            // Where to put them back afterwards. Dropbox returns the browser to the one registered
            // address, which may not be the one they are using.
            $"{context.Request.Scheme}://{context.Request.Host}",
            // The way home, on the end of the state: the relay hands the sign-in to this port.
            state => DropboxRelay.StateWithWayBack(state, binding.IsSecure, binding.Port)),
        paste = false
    });
});

// The other half of a sign-in that had nowhere to return to: the code, by hand. It arrives on a
// signed-in request, which is what says whose connection it becomes — there is no state to carry
// that, because there was no callback for a state to guard.
app.MapPost("/api/providers/dropbox/paste", async (PasteDropboxCode request, CurrentUser user, UserWorkspaces workspaces, DropboxAuthFlow flow, CancellationToken cancellationToken) =>
{
    var code = request.Code?.Trim();
    if (string.IsNullOrEmpty(code))
        throw new LibraryException("Paste the code Dropbox showed you.", "provider_auth");
    var (verifier, appKey) = flow.ClaimedBy(user.Id);
    // No redirect URI, because the sign-in was started without one. Dropbox checks the code against
    // what it was issued for, and it was issued for nothing.
    var workspace = workspaces.For(user.Account);
    await workspace.Dropbox.ConnectAsync(code, verifier, appKey, null, cancellationToken);
    // It may be a different Dropbox from the last, whose folder sizes are no longer this one's.
    workspace.SourceSizes.Forget(DropboxApi.ProviderName);
    // Only now: a code that Dropbox refused leaves the sign-in standing, so a mistyped one can be
    // typed again instead of costing a trip back to Dropbox.
    flow.Forget(user.Id);
    return Results.Ok(new { connected = true });
});

app.MapPost("/api/providers/dropbox/disconnect", (CurrentUser user, UserWorkspaces workspaces, DropboxAuthFlow flow) =>
{
    var workspace = workspaces.For(user.Account);
    workspace.Dropbox.Disconnect();
    workspace.SourceSizes.Forget(DropboxApi.ProviderName);
    flow.Forget(user.Id);
    return Results.Ok(new { connected = false });
});

// Dropbox sends the browser back here. Responses are redirects, not JSON, because a person is
// looking at them, and the account to connect comes from the state rather than from a cookie
// that a cross-site navigation may not carry.
app.MapGet("/api/providers/dropbox/callback", async (string? code, string? state, string? error, UserWorkspaces workspaces, DropboxAuthFlow flow, CancellationToken cancellationToken) =>
{
    // Where the person pressed Connect, if that address is one this Uncloud answers to. Anything
    // else is ignored in favour of a relative hop, so the return address can never become a way to
    // send somebody off this host.
    string Back(string? returnTo, string outcome)
    {
        if (returnTo is not null && Uri.TryCreate(returnTo, UriKind.Absolute, out var origin)
            && origin.Scheme is "http" or "https" && binding.AllowedHosts.Contains(origin.Host))
            return $"{origin.Scheme}://{origin.Authority}/?dropbox={outcome}";
        return $"/?dropbox={outcome}";
    }

    // Consumed first, and whatever the outcome: a refusal ends this attempt as surely as a
    // success does, and the state is the only thing that says which address to go back to.
    string? returnTo = null;
    string? verifier = null;
    string? userId = null;
    string? startedUnder = null;
    string? startedWith = null;
    try
    {
        (userId, verifier, returnTo, startedUnder, startedWith) = flow.Consume(state);
    }
    catch (LibraryException expired)
    {
        app.Logger.LogWarning(expired, "A Dropbox sign-in came back with a state Uncloud didn’t recognise");
    }
    if (error is not null || code is null) return Results.Redirect(Back(returnTo, "denied"));
    if (verifier is null || userId is null || startedUnder is null || startedWith is null)
        return Results.Redirect(Back(returnTo, "failed"));
    try
    {
        var workspace = workspaces.For(userId);
        await workspace.Dropbox.ConnectAsync(code, verifier, startedUnder, startedWith, cancellationToken);
        workspace.SourceSizes.Forget(DropboxApi.ProviderName);
        return Results.Redirect(Back(returnTo, "connected"));
    }
    catch (Exception failure) when (failure is LibraryException or HttpRequestException)
    {
        app.Logger.LogWarning(failure, "Dropbox sign-in failed");
        return Results.Redirect(Back(returnTo, "failed"));
    }
});

// Everywhere this account can bring files in from: its online accounts, the folders on this
// computer it added or somebody shared with everyone, and — for somebody who looks after this host —
// the folders worth offering that it hasn't added yet.
app.MapGet("/api/imports/sources", (HttpContext context, CurrentUser user, UserWorkspaces workspaces, ImportPlaces places, IFolderPicker picker) =>
{
    var workspace = workspaces.For(user.Account);
    var dropbox = workspace.Dropbox;
    var visible = places.VisibleTo(user.Id);
    var kind = visible.Count > 0 ? places.Kinds() : _ => "folder";
    return Results.Ok(new
    {
        // One entry per kind of online account, so the next one is a line here rather than a new
        // shape for the page to learn.
        accounts = new[]
        {
            new
            {
                id = DropboxApi.ProviderName,
                name = "Dropbox",
                configured = dropbox.IsConfigured,
                connected = dropbox.IsConnected,
                accountName = dropbox.AccountName,
                // Whether Connect can work from this browser. Uncloud's own Dropbox app only
                // finishes a sign-in on the computer it runs on; saying so before somebody presses
                // Connect is kinder than refusing them after.
                // Whether signing in finishes by itself here. Where it can't, connecting still
                // works — Dropbox shows a code to bring back by hand — so this decides what the
                // page promises, not whether it offers anything.
                oneClickHere = RelayCannotFinish(context) is null,
                // Where in this account's folder its files arrive, so the page can say so.
                destination = workspace.Source(DropboxApi.ProviderName).DestinationPrefix
            }
        },
        // Evernote can't be signed in to, but the export files its app saves can be brought in. They
        // go into this folder in My files, and the notebooks made from them go beside them.
        evernote = new { folder = EvernoteSource.FolderName },
        // iCloud, Google and Notion can't be signed in to either, but all three will put everything in
        // zips to download. Those go into a folder of their own in My files, and what's in them beside them.
        exports = workspace.Exports.Select(export => new { id = export.ProviderId, folder = export.DestinationPrefix }),
        places = visible.Select(place => Place(place, user.Id, places, kind)),
        suggestions = user.IsAdmin ? places.Suggestions(user.Id) : [],
        // Only somebody who looks after this host can read its folders. Anyone else is shown what
        // has been shared with them, and nothing about the rest of this computer.
        canAddFolders = user.IsAdmin,
        canPickFolder = user.IsAdmin && picker.IsSupported,
        // Whether the browser asking is on this computer, where its own files are already "this
        // device" and offering the host's folders as well would read as the same thing twice. Not
        // being able to tell counts as somewhere else, so nothing goes missing on a guess.
        atTheComputer = AtTheComputer(context) == true,
        // Why this computer's folders can't be read just now — on a Mac where Uncloud runs in an
        // account of its own, because the Uncloud app isn't open there to read them — or null.
        computerUnavailable = user.IsAdmin || visible.Count > 0 ? places.Unavailable() : null
    });
});

// Browsing one place. The id chooses among the places on the list; the path is relative to that
// place, so there is no way to name a folder outside one.
app.MapGet("/api/imports/sources/{sourceId}/files", async (string sourceId, string? path, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
    Results.Ok(await workspaces.For(user.Account).Source(sourceId).ListFolderAsync(path ?? "", cancellationToken)));

// A folder's size is asked for once it is on screen, not listed with it: measuring means going
// through everything under it, and the listing shouldn't wait for that.
app.MapGet("/api/imports/sources/{sourceId}/size", async (string sourceId, string? path, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
{
    var workspace = workspaces.For(user.Account);
    var source = workspace.Source(sourceId);
    // Evernote's sizes come from export files it has already read and keeps until they change, so
    // asking again costs nothing — and a notebook just added mustn't read as it was minutes ago.
    return Results.Ok(source is EvernoteSource or ExportSource
        ? await source.SizeAsync(path ?? "", cancellationToken)
        : await workspace.SourceSizes.MeasureAsync(source, path ?? "", cancellationToken));
});

// What came in from a place and isn't where it landed any more — deleted, in the bin, moved or
// renamed. Uncloud still remembers bringing it, so adding the place again leaves it out; somebody who
// deleted it to start over is told so, and can have it forgotten so it comes in again.
app.MapGet("/api/imports/sources/{sourceId}/gone", (string sourceId, CurrentUser user, UserWorkspaces workspaces) =>
{
    var workspace = workspaces.For(user.Account);
    return Results.Ok(workspace.Imports.Gone(workspace.Source(sourceId)));
});
app.MapPost("/api/imports/sources/{sourceId}/gone/forget", async (string sourceId, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
{
    var workspace = workspaces.For(user.Account);
    return Results.Ok(await workspace.Imports.ForgetGoneAsync(workspace.Source(sourceId), cancellationToken));
});

// The folder Evernote's export files are added to, made the first time somebody adds one: they're
// sent there like any other files, and an upload goes into a folder that is already there.
app.MapPost("/api/imports/evernote/folder", async (CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
    Results.Ok(new { path = await ExportFolderAsync(workspaces.For(user.Account).Library, EvernoteSource.FolderName, cancellationToken) }));

// The same for the zips iCloud, Google and Notion export.
app.MapPost("/api/imports/exports/{sourceId}/folder", async (string sourceId, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
{
    var workspace = workspaces.For(user.Account);
    var export = workspace.Export(sourceId) ?? throw new LibraryException("Uncloud doesn’t bring in exports from there.", "not_found");
    return Results.Ok(new { path = await ExportFolderAsync(workspace.Library, export.DestinationPrefix, cancellationToken) });
});

static async Task<string> ExportFolderAsync(LibraryService library, string name, CancellationToken cancellationToken)
{
    var folder = PathPolicy.Resolve(library.Root, name);
    if (!Directory.Exists(folder))
    {
        if (File.Exists(folder))
            throw new LibraryException($"A file called “{name}” is in the way in My files. Rename it, then try again.", "conflict");
        try
        {
            await library.CreateFolderAsync("", name, cancellationToken);
        }
        catch (LibraryException failure) when (failure.Code == "conflict" && Directory.Exists(folder))
        {
            // Made a moment ago by another page doing the same; it's there, which is all that was asked.
        }
    }
    return name;
}

app.MapGet("/api/imports", (CurrentUser user, UserWorkspaces workspaces) =>
    Results.Ok(workspaces.For(user.Account).Imports.Imported()));
// Starting an import answers immediately; the work itself is watched through the job below.
app.MapPost("/api/imports", (ImportRequest request, CurrentUser user, UserWorkspaces workspaces) =>
{
    var workspace = workspaces.For(user.Account);
    var sourceId = Sources.Name(request.Source);
    return Results.Ok(new
    {
        // Several things chosen side by side arrive as one import; one alone is the same thing.
        job = workspace.Jobs.Start(workspace.Source(sourceId), sourceId,
            request.RemotePaths is { Count: > 0 } several ? several : request.RemotePath is { } one ? [one] : [],
            request.Label)
    });
});
app.MapGet("/api/imports/job", (CurrentUser user, UserWorkspaces workspaces) =>
    Results.Ok(new { job = workspaces.For(user.Account).Jobs.Current }));
app.MapPost("/api/imports/job/cancel", (CurrentUser user, UserWorkspaces workspaces) =>
    Results.Ok(new { job = workspaces.For(user.Account).Jobs.Cancel() }));
app.MapGet("/api/imports/estimate", async (string remotePath, string? source, CurrentUser user, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
{
    var workspace = workspaces.For(user.Account);
    return Results.Ok(await workspace.Imports.MeasureAsync(
        workspace.Source(Sources.Name(source)), remotePath, cancellationToken));
});

// Where this host can be reached from outside the house, for the administrator to pass on.
app.MapGet("/api/remote-access", (RemoteAccess access) => Results.Ok(Reachability(access)));

// Turning it on and off, from the interface, on a host everybody is already using. Nothing is
// restarted: the tunnel opens or closes where it stands, and the answer says where things got to
// rather than where they will end up — a tunnel waiting to be allowed is still waiting when this
// returns, and Settings shows the link as soon as there is one.
app.MapPut("/api/remote-access", async (ReachFromAnywhere request, RemoteAccess access, ControlDatabase control) =>
{
    if (access.Options.FromEnvironment)
        throw new LibraryException(
            "Access from anywhere is set by Homebase__RemoteAccess__Provider when Uncloud starts, "
            + "so it can’t be changed here. Remove that setting to choose it here instead.", "conflict");

    var wanted = request.Enabled ? RemoteAccessProvider.Builtin : RemoteAccessProvider.None;
    control.SetSetting(HostPaths.RemoteAccessSetting, wanted.ToString().ToLowerInvariant());
    if (request.Enabled) access.Start(binding.Port, wanted);
    else await access.StopAsync();
    return Results.Ok(Reachability(access));
});

// An address of the household's own, beside the one the tunnel has (docs/own-address.md).
app.MapGet("/api/own-address", async (OwnAddress own, CancellationToken cancellationToken) =>
    Results.Ok(await own.DescribeAsync(cancellationToken)));
app.MapPut("/api/own-address", async (ChooseOwnAddress request, OwnAddress own, CancellationToken cancellationToken) =>
{
    await own.ChooseAsync(request.Name, binding.AllowedHosts, cancellationToken);
    return Results.Ok(await own.DescribeAsync(cancellationToken));
});
app.MapPost("/api/own-address/check", async (OwnAddress own, CancellationToken cancellationToken) =>
{
    own.Check();
    return Results.Ok(await own.DescribeAsync(cancellationToken));
});
app.MapDelete("/api/own-address", async (OwnAddress own, CancellationToken cancellationToken) =>
{
    own.Forget();
    // It had one until now. Whoever asked may be here by it, with only moments left to be answered in.
    return Results.Ok(await own.DescribeAsync(cancellationToken, offered: true));
});

object Reachability(RemoteAccess access)
{
    var state = access.State;
    return new
    {
        state.Provider, state.Hostname, state.Url, state.Status, state.Detail, state.SignInUrl,
        state.ApprovedUntil,
        PublicUrl = PublicAddress(),
        // An address of the household's own, while it opens this Uncloud.
        access.OwnUrl,
        // Whether this panel may change it at all, or something before launch already decided.
        CanChange = !access.Options.FromEnvironment
    };
}

app.MapGet("/api/host", (HostService host, IFolderPicker picker) =>
    Results.Ok(new { rootPath = host.RootPath, canPickFolder = picker.IsSupported }));

app.MapPut("/api/host", async (SelectRoot request, CurrentUser user, HostService host, AddedDrive drive, UsageService usage, ImportPlaces places, SyncService sync, Homebase.Core.Mail.MailEngine mail, Homebase.Core.Calendar.CalendarEngine calendar, CancellationToken cancellationToken) =>
{
    // Refused here rather than left to break later: a folder somebody on this host reads from
    // cannot also be where everybody's files live, or bringing files in would read across accounts.
    // Somebody else's folder is refused without being named, since it may be private to them.
    if (places.Conflicting(request.Path) is { } clash)
        throw new LibraryException(
            clash.OwnerId == user.Id
                ? $"You already add files from “{clash.Name}”, which contains this folder or is inside it. "
                  + $"Choose a different folder, or remove “{clash.Name}” from Add files first."
                : "Somebody here already adds files from a folder that contains this one or is inside it. Choose a different folder.",
            "conflict");
    drive.RequireApart(request.Path);
    var root = host.SelectRoot(request.Path);
    usage.Invalidate(root);
    drive.OpenAll();
    // Synced folders follow the host's folder. If Syncthing isn't up, this happens when it is;
    // if it refuses, the folder has still moved, and the next start tries again.
    try { await sync.ReconcileAsync(cancellationToken); }
    catch (LibraryException error) { app.Logger.LogWarning(error, "Couldn’t point synced folders at the new host folder"); }
    // Everybody's mail and calendars are copied into their folder, wherever that is now.
    await mail.RestartAllAsync();
    await calendar.RestartAllAsync();
    return Results.Ok(new { rootPath = root });
});

// What could stop this host staying on for everybody — going to sleep, a laptop's lid, its battery,
// a power cut, FileVault after a restart — for whoever looks after it, who is usually somewhere
// else when it matters. Read fresh each time; nothing here needs an administrator of the Mac.
app.MapGet("/api/host/power", async (IConfiguration configuration) =>
{
    var state = await Task.Run(() => HostPower.Read());
    if (state is null)
        return Results.Ok(new { @checked = false, findings = Array.Empty<PowerFinding>(), state });
    var findings = HostPower.Findings(state, File.Exists(HostPower.AwakeService),
        configuration.GetValue("Homebase:OwnAccount", false));
    return Results.Ok(new { @checked = true, findings, state });
});

// How much of the drive Uncloud may fill: all of it, a set amount, or a share. Shown with what the
// drive and Uncloud hold now, so whoever sets it can see what each choice comes to.
app.MapGet("/api/host/storage", (HostService host, StorageAllotment allotment, AddedDrive drive, UsageService usage) =>
    Results.Ok(HostStorage(host.RequireRoot(), allotment, drive.Current, usage)));

app.MapPut("/api/host/storage", async (SetAllotment request, HostService host, StorageAllotment allotment, AddedDrive drive, UsageService usage, SyncService sync, CancellationToken cancellationToken) =>
{
    var root = host.RequireRoot();
    allotment.Set(Allotment.From(request.Bytes, request.Percent));
    await HoldSyncToAllotment(sync, cancellationToken);
    return Results.Ok(HostStorage(root, allotment, drive.Current, usage));
});

// What computers send is held to the allotment too. Syncthing being down doesn't undo saving one:
// it is told when it next starts, and every ten minutes after.
async Task HoldSyncToAllotment(SyncService sync, CancellationToken cancellationToken)
{
    try { await sync.HoldToAllotmentAsync(cancellationToken); }
    catch (LibraryException error) { app.Logger.LogWarning(error, "Couldn’t tell Syncthing how much of the drive to leave free"); }
}

static object HostStorage(string root, StorageAllotment allotment, DriveRecord? added, UsageService usage)
{
    var addedRoom = added?.Space;
    var drive = allotment.Drive(root);
    var room = allotment.Space(root);
    return new
    {
        allotment = allotment.Current,
        driveFreeBytes = drive?.FreeBytes,
        driveTotalBytes = drive?.TotalBytes,
        uncloudBytes = allotment.Held(root),
        // What everybody here is shown, and what every write is checked against.
        freeBytes = room?.FreeBytes,
        totalBytes = room?.TotalBytes,
        capped = room?.Capped ?? false,
        added = added is null ? null : new
        {
            added.Name, path = added.Folder, connected = addedRoom is not null, freeBytes = addedRoom?.FreeBytes, totalBytes = addedRoom?.TotalBytes,
            usedBytes = addedRoom is null ? (long?)null : usage.UsedBytes(added.Folder)
        },
        name = added is null ? null : Storage.NameOf(root)
    };
}

// The host's backups: how the last one went, and backing up now. Under /api/host, so only an
// administrator reaches either.
app.MapGet("/api/host/backup", (BackupService backups) => Results.Ok(backups.Status));

// The password vault (docs/vault.md): on or off, whether it's running and where people reach it,
// and who may make an account in it. Under /api/host, so only an administrator reaches any of it.
app.MapGet("/api/host/vault", async (IVault vault, VaultPeople people) => Results.Ok(await VaultReport(vault, people)));
app.MapPut("/api/host/vault", async (TurnVault request, VaultHost host, IVault vault, VaultPeople people) =>
{
    if (request.Enabled) await host.TurnOnAsync();
    else await host.TurnOffAsync();
    return Results.Ok(await VaultReport(vault, people));
});
// The Passwords page, for anybody signed in: the vault as they see it. Their own account, where
// Bitwarden's apps reach it, and for an administrator the household's organization.
app.MapGet("/api/vault", async (CurrentUser user, VaultPeople people, CancellationToken cancellationToken) =>
    Results.Ok(await people.PageAsync(user.Account, cancellationToken)));

// People invites everybody now (VaultPeople). What's left here is for accounts that aren't
// anybody's: invitations made from here before People could, and the vaults of people deleted
// here, kept turned off. Taking an invitation back turns its account off rather than removing it
// (VaultAdmin.Withdraw); turning one on again covers an account made just as it was taken back.
app.MapDelete("/api/host/vault/invitations/{id}", async (string id, IVault vault, VaultPeople people) =>
{
    await people.WithdrawUnownedAsync(id);
    return Results.Ok(await VaultReport(vault, people));
});
app.MapPost("/api/host/vault/accounts/{id}/enable", async (string id, IVault vault, VaultPeople people) =>
{
    await people.EnableUnownedAsync(id);
    return Results.Ok(await VaultReport(vault, people));
});
app.MapPost("/api/host/vault/accounts/{id}/disable", async (string id, IVault vault, VaultPeople people) =>
{
    await people.DisableUnownedAsync(id);
    return Results.Ok(await VaultReport(vault, people));
});
app.MapDelete("/api/host/vault/accounts/{id}", async (string id, IVault vault, VaultPeople people) =>
{
    await people.DeleteUnownedAsync(id);
    return Results.Ok(await VaultReport(vault, people));
});

async Task<object> VaultReport(IVault vault, VaultPeople people)
{
    var state = vault.State;
    IReadOnlyList<object>? accounts = null;
    string? accountsDetail = null;
    if (state.Running)
    {
        try
        {
            var owners = people.Owners();
            accounts = (await vault.Admin.Accounts()).Select(account =>
            {
                var owner = owners.GetValueOrDefault(account.Id);
                return (object)new
                {
                    account.Id, account.Email, account.Registered, account.Enabled, account.LastActive,
                    // Whose it is here, and whether it was somebody's who has been deleted.
                    person = owner.Person,
                    formerly = owner.Formerly,
                };
            }).ToList();
        }
        catch (LibraryException error) { accountsDetail = error.Message; }
    }
    var tunnel = remote.Options.Provider;
    return new
    {
        state.Carried, state.On, state.Running, state.Detail, state.Address,
        // Whether people can reach it from outside: only Uncloud's own tunnel carries the vault,
        // and only while Access from anywhere is on.
        outside = tunnel is RemoteAccessProvider.None ? "off"
            : tunnel is RemoteAccessProvider.Builtin ? "on" : "unsupported",
        accounts,
        accountsDetail,
    };
}

app.MapPost("/api/host/backup", (BackupService backups, BackupAccount account, IHostApplicationLifetime lifetime) =>
{
    if (!backups.IsConfigured)
        return Results.Problem("Backups aren't set up on this Uncloud yet.", statusCode: 409);
    if (account.Paused)
        return Results.Problem("Backing up is paused while you restore from the backup. Resume backing up first.", statusCode: 409);
    if (account.Stopped)
        return Results.Problem("New backups are paused until your plan is sorted out. You can still restore everything.", statusCode: 409);
    // One already running is the one asked for: a second wouldn't back up anything the first won't.
    backups.TryStart(lifetime.ApplicationStopping);
    return Results.Accepted("/api/host/backup", backups.Status);
});

// The backups kept, oldest first: when each was made. Read from the storage, so a read-only account
// still answers.
app.MapGet("/api/host/backup/snapshots", async (BackupService backups, CancellationToken cancellationToken) =>
{
    if (!backups.IsConfigured)
        return Results.Problem("Backups aren't set up on this Uncloud yet.", statusCode: 409);
    var snapshots = await backups.SnapshotsAsync(cancellationToken);
    return Results.Ok(new { snapshots = snapshots.Select(snapshot => new { id = snapshot.Id, time = snapshot.Time }) });
});

// Checking the backup: the newest one, or a sample of it, restored somewhere of its own and
// compared with what's here byte for byte, then taken away again. The answer is counts only.
app.MapGet("/api/host/backup/check", (BackupService backups) => Results.Ok(backups.LastCheck));

app.MapPost("/api/host/backup/check", (BackupService backups, IHostApplicationLifetime lifetime) =>
{
    if (!backups.IsConfigured)
        return Results.Problem("Backups aren't set up on this Uncloud yet.", statusCode: 409);
    // One already running is the one asked for.
    backups.TryStartCheck(lifetime.ApplicationStopping);
    return Results.Accepted("/api/host/backup/check", backups.LastCheck);
});

// This host's place in Uncloud Backup: whether it has joined, and how its storage stands.
app.MapGet("/api/host/backup/account", (BackupAccount account) => Results.Ok(account.Status));

// Joining Uncloud Backup with an invite. The answer carries the password the backup is encrypted
// with, shown this once for whoever is joining to keep somewhere safe: without it, nobody can open
// the backup once this computer is gone. So it's answered as soon as the host has joined, with
// nothing after that could fail or be given up on first. The household's storage is asked for in
// the background (BackupHost), and GET says when it's there.
app.MapPost("/api/host/backup/account", async (JoinBackup request, BackupAccount account, CancellationToken cancellationToken) =>
{
    var joined = await account.JoinAsync(request.Invite, request.Name, cancellationToken);
    return Results.Created("/api/host/backup/account", new { password = joined.Password, kit = joined.Kit, account = joined.Account });
});

// Paying for a plan. It's paid at Stripe, in a tab of its own, so this answers with where. The host
// then waits: whoever is paying keeps asking how it stands, and the one told that it has just joined
// asks for the recovery kit.
app.MapPost("/api/host/backup/checkout", async (StartCheckout request, BackupAccount account, CancellationToken cancellationToken) =>
{
    var started = await account.StartCheckoutAsync(request.Tb ?? 0, request.Billed, cancellationToken);
    return Results.Created("/api/host/backup/account", new { url = started.Url, account = account.Status });
});

app.MapPost("/api/host/backup/checkout/check", async (BackupAccount account, CancellationToken cancellationToken) =>
{
    var (state, justJoined) = await account.CheckCheckoutAsync(cancellationToken);
    return Results.Ok(new { state, justJoined, account = account.Status });
});

app.MapDelete("/api/host/backup/checkout", async (BackupAccount account, CancellationToken cancellationToken) =>
{
    await account.CancelCheckoutAsync(cancellationToken);
    return Results.Ok(account.Status);
});

// The plan as it is now, asked of the service, and the way to Stripe's page for changing it.
app.MapPost("/api/host/backup/plan", async (BackupAccount account, CancellationToken cancellationToken) =>
{
    await account.RefreshPlanAsync(cancellationToken);
    return Results.Ok(account.Status);
});

app.MapPost("/api/host/backup/plan/portal", async (OpenPlan request, BackupAccount account, CancellationToken cancellationToken) =>
    Results.Ok(new { url = await account.PortalAsync(request.Open, cancellationToken) }));

// A new recovery kit: the backup's password, and a recovery token in place of any before it.
// Shown this once; whoever looks after the host keeps it somewhere away from this computer.
app.MapPost("/api/host/backup/kit", async (BackupAccount account, CancellationToken cancellationToken) =>
    Results.Created("/api/host/backup/kit", new { kit = await account.MakeKitAsync(cancellationToken), account = account.Status }));

// Taking a lost host's place with its household's recovery kit. The kit's password has to open the
// backup, or this host hasn't joined after all and can be given the kit again.
app.MapPost("/api/host/backup/recover", async (RecoverBackup request, BackupAccount account, BackupService backups, CancellationToken cancellationToken) =>
{
    var status = await account.RecoverAsync(request.Recovery, request.Password, request.Name, backups.OpensAsync, cancellationToken);
    return Results.Created("/api/host/backup/account", new { account = status });
});

// Backing up again, after a host that opened a lost one's backup has got back what it needs.
app.MapPost("/api/host/backup/resume", (BackupAccount account, BackupService backups) =>
{
    // Still being rebuilt: unpausing now would let a backup of what's here go up, and a rebuild
    // that then stops short would leave that as this host's backup.
    if (backups.LastRebuild.Running)
        return Results.Problem(
            "This Uncloud is being rebuilt from its backup, so it can't start backing up yet.",
            statusCode: 409);
    account.Resume();
    // Backing up as itself instead, so a rebuild that didn't finish isn't wanted.
    backups.ForgetRebuild();
    return Results.Ok(account.Status);
});

// Rebuilding this host from one of its backups: everybody's accounts and files as they were in it,
// in place of what's here, and then Uncloud starts again as that host. Only on a host that has taken
// a lost one's place and hasn't backed up anything of its own since, which is when it's wanted, and
// when nothing here is anybody's yet. What's here goes aside, not away.
app.MapGet("/api/host/backup/rebuild", (BackupService backups) => Results.Ok(backups.LastRebuild));

app.MapPost("/api/host/backup/rebuild", (RebuildFromBackup request, BackupService backups, BackupAccount account, IHostApplicationLifetime lifetime) =>
{
    if (!backups.IsConfigured)
        return Results.Problem("Backups aren't set up on this Uncloud yet.", statusCode: 409);
    if (account.Joined && !account.Paused)
        return Results.Problem(
            "Only an Uncloud that has just replaced a lost one, and hasn't backed up since, can be rebuilt from the backup.",
            statusCode: 409);
    if (string.IsNullOrWhiteSpace(request.Snapshot))
        return Results.Problem("Choose the backup to rebuild this Uncloud from.", statusCode: 400);
    if (request.Confirm != true)
        return Results.Problem("Rebuilding replaces everything on this Uncloud with what's in the backup. Confirm that's what you want.", statusCode: 400);
    // A moment's grace, longer than Settings takes to look again, so whoever asked hears that Uncloud
    // is about to start again before it stops. The Mac app, or launchd, starts it again; it then puts
    // the rebuild in place as it starts.
    backups.TryStartRebuild(request.Snapshot.Trim(), () => _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ =>
    {
        try { lifetime.StopApplication(); }
        catch (ObjectDisposedException) { }
    }, TaskScheduler.Default), lifetime.ApplicationStopping);
    return Results.Accepted("/api/host/backup/rebuild", backups.LastRebuild);
});

// What a v0 library left sitting at the top of the host's folder, belonging to no account.
app.MapGet("/api/host/unclaimed", (HostService host) =>
    Results.Ok(new { entries = UserPaths.Unclaimed(host.RequireRoot()) }));

app.MapPost("/api/host/unclaimed", async (CurrentUser user, HostService host, UserWorkspaces workspaces, UsageService usage, StorageAllotment allotment, SyncService sync, CancellationToken cancellationToken) =>
{
    var root = host.RequireRoot();
    var destination = workspaces.For(user.Account).Root;
    var moved = new List<string>();
    var skipped = new List<object>();
    foreach (var name in UserPaths.Unclaimed(root))
    {
        var from = Path.Combine(root, name);
        var to = Path.Combine(destination, name);
        if (File.Exists(to) || Directory.Exists(to))
        {
            // Uncloud never overwrites something it didn't write, here as anywhere else.
            skipped.Add(new { name, reason = "You already have something by that name." });
            continue;
        }
        try
        {
            // A rename on the same volume: the files never move and nothing is copied.
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
            moved.Add(name);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            app.Logger.LogWarning(failure, "Couldn’t move {Name} into an account folder", name);
            skipped.Add(new { name, reason = "Uncloud couldn’t move this one." });
        }
    }
    usage.Invalidate(destination);
    // Moved, not written: the drive's free space didn't change, so the allotment has to look again,
    // and what Syncthing leaves free moves with it.
    allotment.Invalidate();
    await HoldSyncToAllotment(sync, cancellationToken);
    return Results.Ok(new { moved, skipped });
});

app.MapPost("/api/folder-picker", async (IFolderPicker picker, CancellationToken cancellationToken) =>
    Results.Ok(new { path = await picker.ChooseAsync(cancellationToken) }));

// Adding a folder on this computer, which is administrative because only somebody who looks after
// this host may read its folders. What they add is theirs alone: nothing here shares it.
app.MapPost("/api/host/places", (AddPlace request, CurrentUser user, ImportPlaces places) =>
    Results.Ok(Place(places.Add(user.Id, request.Path, request.Name), user.Id, places, places.Kinds())));

// Sharing a folder with everyone here, or no longer sharing it. Only its owner can do either.
app.MapPatch("/api/host/places/{id}", (string id, SharePlace request, CurrentUser user, ImportPlaces places, UserWorkspaces workspaces) =>
{
    var place = places.SetShared(id, user.Id, request.Shared);
    // Anybody else partway through bringing it home was reading it on the strength of the share.
    if (!request.Shared) workspaces.CancelImportsFrom(place.Id, reader => reader != user.Id);
    return Results.Ok(Place(place, user.Id, places, places.Kinds()));
});

app.MapDelete("/api/host/places/{id}", (string id, CurrentUser user, ImportPlaces places, UserWorkspaces workspaces) =>
{
    var place = places.Remove(id, user.Id);
    // Taking the row away does not reach an import already running from it, which holds the folder
    // it started on. Removing a place has to actually stop the reading, not just the starting.
    var stopped = workspaces.CancelImportsFrom(place.Id);
    return Results.Ok(new { removed = true, stopped });
});

app.MapGet("/api/users", async (UserStore users, HostService host, UsageService usage, VaultPeople people,
    Homebase.Core.Mail.MailPeople mailPeople, Homebase.Core.Mail.MailAccountStore mailAccounts,
    Homebase.Core.Calendar.CalendarPeople calendarPeople, Homebase.Core.Calendar.CalendarAccountStore calendarAccounts,
    Homebase.Core.Calendar.BookingNames bookingNames, Homebase.Core.Chat.ChatPeople chatPeople, CancellationToken cancellationToken) =>
{
    // Whether each person has mail, and how many accounts they've connected: kept while it's off.
    var mailOn = mailPeople.On();
    // And the same of calendars, with whether they have booking links, which stop working when they're turned off.
    var calendarOn = calendarPeople.On();
    var links = bookingNames.Chosen();
    // Who Chat is turned off for, which is nobody until an administrator says.
    var chatOff = chatPeople.Off();
    // Each person's account in the password vault, if they have one: People turns it on and off.
    var vaults = await people.DescribeAsync(cancellationToken);
    var root = host.RootPath;
    // A walk of each account's folder, cached for a minute. Fine for a household; if a host ever
    // holds many accounts, this is the line to make lazy.
    long? Used(string id)
    {
        if (root is null) return null;
        try
        {
            var theirs = UserPaths.RootFor(root, id);
            return usage.UsedBytes(theirs) + (DriveFolders.At(theirs) is { Connected: true } drive ? usage.UsedBytes(drive.Target) : 0);
        }
        catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException)
        {
            // A drive that isn't plugged in is no reason to be unable to manage accounts.
            return null;
        }
    }
    return Results.Ok(users.List().Select(account => new
    {
        account.Id,
        account.Username,
        account.DisplayName,
        account.IsAdmin,
        account.CreatedAt,
        account.DisabledAt,
        usedBytes = Used(account.Id),
        vault = vaults.GetValueOrDefault(account.Id),
        mail = new { on = mailOn.Contains(account.Id), accounts = mailAccounts.For(account.Id).Count },
        calendar = new { on = calendarOn.Contains(account.Id), accounts = calendarAccounts.For(account.Id).Count, links = links.Contains(account.Id) },
        chat = new { on = !chatOff.Contains(account.Id) }
    }));
});

// Chat for one person (docs/chat.md): on, as it is for everybody to start with; or off, which keeps their conversations
// and messages for when it's on again.
app.MapPut("/api/users/{id}/chat", (string id, TurnPersonChat request, UserStore users, Homebase.Core.Chat.ChatPeople chatPeople,
    Homebase.Core.Chat.ChatService chat) =>
{
    if (users.Find(id) is null) throw new LibraryException("There’s no such account.", "not_found");
    chatPeople.Turn(id, request.On);
    // Everybody else's list says whether they can be written to.
    chat.PeopleChanged();
    return Results.Ok(new { on = request.On });
});

// Mail for one person (docs/mail.md, Everybody's own): on, which starts copying whatever accounts they've
// connected; or off, which stops their accounts copying and sending and keeps what's copied, and the accounts.
app.MapPut("/api/users/{id}/mail", async (string id, TurnPersonMail request, UserStore users,
    Homebase.Core.Mail.MailPeople mailPeople, Homebase.Core.Mail.MailAccountStore mailAccounts, Homebase.Core.Mail.MailEngine mail,
    Homebase.Core.Calendar.CalendarPost calendarPost) =>
{
    if (users.Find(id) is null) throw new LibraryException("There’s no such account.", "not_found");
    mailPeople.Turn(id, request.On);
    if (request.On)
    {
        mail.StartFor(id);
        calendarPost.Poke(id);
    }
    else await mail.StopForAsync(id);
    return Results.Ok(new { on = request.On, accounts = mailAccounts.For(id).Count });
});

// Calendars for one person (docs/calendar.md, Everybody's own), as Mail is: on, which starts copying whatever accounts
// they've connected; or off, which stops them and keeps what's copied, and the accounts.
app.MapPut("/api/users/{id}/calendar", async (string id, TurnPersonCalendar request, UserStore users,
    Homebase.Core.Calendar.CalendarPeople calendarPeople, Homebase.Core.Calendar.CalendarAccountStore calendarAccounts,
    Homebase.Core.Calendar.CalendarEngine calendar, Homebase.Core.Calendar.OwnGuests guests, Homebase.Core.Calendar.CalendarPost calendarPost) =>
{
    if (users.Find(id) is null) throw new LibraryException("There’s no such account.", "not_found");
    calendarPeople.Turn(id, request.On);
    if (request.On)
    {
        calendar.StartFor(id);
        calendarPost.Poke(id);
    }
    else await calendar.StopForAsync(id);
    // Copies of their events in other people's calendars go with it; and theirs of others' that went meanwhile.
    guests.TidySoon();
    return Results.Ok(new { on = request.On, accounts = calendarAccounts.For(id).Count });
});

// Passwords for one person (docs/vault.md, Invitations): on, with the address they'll sign in to
// the vault with, or on again; off, which keeps their vault; and deleting it, once it's off.
app.MapPut("/api/users/{id}/vault", async (string id, TurnPersonVault request, VaultPeople people, CancellationToken cancellationToken) =>
{
    // As the change left it: describing it again could find the vault starting again because of it.
    return Results.Ok(request.On
        ? await people.TurnOnAsync(id, request.Email, cancellationToken)
        : await people.TurnOffAsync(id, cancellationToken));
});
app.MapDelete("/api/users/{id}/vault", async (string id, VaultPeople people, CancellationToken cancellationToken) =>
{
    await people.DeleteAsync(id, cancellationToken);
    return Results.Ok(new { deleted = true });
});

app.MapPost("/api/users", (CreateUser request, UserStore users, UserWorkspaces workspaces, HostService host,
    Homebase.Core.Chat.ChatService chat) =>
{
    var account = users.Create(request.Username, request.DisplayName, request.Password ?? "", request.IsAdmin);
    // Made now so a new account's first sign-in finds a folder rather than an error.
    if (host.IsConfigured) workspaces.For(account);
    // Somebody new to write to, for everybody with Chat.
    chat.PeopleChanged();
    return Results.Ok(Describe(account));
});

// Somebody who no longer looks after this host no longer reads its folders, and nor does anyone
// they shared one with. An import already running holds the folder it started on, so stopping the
// starting isn't enough; whatever already arrived stays.
void StopReadingFoldersOf(IEnumerable<ImportPlace> theirs, UserWorkspaces workspaces)
{
    foreach (var place in theirs) workspaces.CancelImportsFrom(place.Id);
}

app.MapPatch("/api/users/{id}", async (string id, UpdateUser request, CurrentUser actor, UserStore users, SessionStore sessions, UserWorkspaces workspaces, DropboxAuthFlow flow, SyncService sync, ImportPlaces places, VaultPeople vaultPeople, Homebase.Core.Mail.MailEngine mail, Homebase.Core.Calendar.CalendarEngine calendar, Homebase.Core.Chat.ChatService chat, Homebase.Core.Calendar.OwnGuests guests, Homebase.Core.Calendar.CalendarPost calendarPost, CancellationToken cancellationToken) =>
{
    if (users.Find(id) is null) throw new LibraryException("There’s no such account.", "not_found");
    if (request.DisplayName is not null) users.SetDisplayName(id, request.DisplayName);
    if (request.Password is not null)
    {
        users.SetPassword(id, request.Password);
        sessions.DeleteAllFor(id, except: id == actor.Id ? actor.Token : null);
    }
    if (request.IsAdmin is { } admin) users.SetAdmin(id, admin);
    if (request.IsAdmin == false || request.Disabled == true)
        StopReadingFoldersOf(places.List().Where(place => place.OwnerId == id), workspaces);
    if (request.Disabled is { } disabled)
    {
        users.SetDisabled(id, disabled);
        if (disabled)
        {
            // Turning an account off takes effect now, not whenever its sessions expire.
            sessions.DeleteAllFor(id);
            workspaces.Forget(id);
            flow.Forget(id);
            // Their mail and calendars stop copying too, and start again when they're turned on. What's copied stays.
            await mail.StopForAsync(id);
            await calendar.StopForAsync(id);
        }
        else
        {
            mail.StartFor(id);
            calendar.StartFor(id);
            calendarPost.Poke(id);
        }
        // A disabled account's computers stop syncing too, and start again when it is enabled.
        // The account has changed either way; a Syncthing that refuses is caught up on next start.
        try { await sync.SuspendAsync(id, disabled, cancellationToken); }
        catch (LibraryException error) { app.Logger.LogWarning(error, "Couldn’t pause or resume {Id}'s computers", id); }
    }
    // Whatever happens to a person here happens to their vault: turned off, they're signed out of
    // Bitwarden too; and only administrators may make the household's organization.
    if (request.Disabled is not null || request.IsAdmin is not null) await vaultPeople.ChangedAsync(cancellationToken);
    // A new name, or somebody who can or can't be written to now, in everybody's Chat.
    if (request.DisplayName is not null || request.Disabled is not null) chat.PeopleChanged();
    if (request.Disabled is not null) guests.TidySoon();
    return Results.Ok(Describe(users.Find(id)!));
});

app.MapDelete("/api/users/{id}", async (string id, string? vault, UserStore users, SessionStore sessions, UserWorkspaces workspaces, DropboxAuthFlow flow, HostService host, SyncService sync, ImportPlaces places, VaultPeople vaultPeople, Homebase.Core.Mail.MailEngine mail, Homebase.Core.Calendar.CalendarEngine calendar, Homebase.Core.Chat.ChatService chat, Homebase.Core.Calendar.OwnGuests guests, AddedDrive added, CancellationToken cancellationToken) =>
{
    if (users.Find(id) is not { } leaving) throw new LibraryException("There’s no such account.", "not_found");
    // The last administrator can't be deleted. Said before anything else, so a no doesn't start
    // taking their computers off Syncthing.
    users.RequireDeletable(id);
    // Deleting the vault needs the vault to be answering. Said before their computers are taken
    // off, so a no leaves those as they are. LeavingAsync deletes it, once the account really goes.
    if (vault == "delete") await vaultPeople.EnsureVaultDeletableAsync(id, cancellationToken);
    // Read before the account goes, because its folders go with it.
    var theirs = places.List().Where(place => place.OwnerId == id).ToArray();
    Func<Task>? tellGoogle = null;
    // Syncthing first, and the vault only once that has finished and the account is about to go.
    // A delete that stops short — Syncthing isn't reachable, or it stops answering halfway — must
    // not destroy a password vault, or turn one off, for an account that stays. The vault goes with
    // them only when an administrator said so (?vault=delete); otherwise it's turned off and kept
    // as nobody's, to delete or give back from Settings.
    await sync.ForgetAsync(id, async () =>
    {
        await vaultPeople.LeavingAsync(id, deleteVault: vault == "delete", CancellationToken.None);
        // Their mail and calendars stop copying before their accounts and passwords go with them. Their copies stay in
        // their folder.
        await mail.StopForAsync(id);
        // Signed out first, so nothing new starts as them, and the account gone before the chat
        // follows it: a request already under way that would put them back in #general asks for
        // the account as it writes, and finds it gone (ChatService.AddPerson).
        tellGoogle = await calendar.LeaveAsync(id, () =>
        {
            sessions.DeleteAllFor(id);
            users.Delete(id);
        });
        // Out of every conversation. What they wrote stays, under the name they had.
        chat.Forget(id, leaving.DisplayName);
    }, cancellationToken);
    workspaces.Forget(id);
    StopReadingFoldersOf(theirs, workspaces);
    flow.Forget(id);
    // Copies of their events in other people's calendars go with them.
    guests.TidySoon();
    // Google can take a while to answer. The local deletion is committed and Syncthing's gate is free.
    if (tellGoogle is not null) await tellGoogle();
    // Their files are not Uncloud's to throw away. Say where they are instead.
    var folder = host.RootPath is { } root
        ? Path.Combine(root, UserPaths.UsersDirectory, id)
        : null;
    // And what they had on the added drive, which the folder only leads to.
    var onDrive = added.Current is { } drive ? Path.Combine(drive.Users, id) : null;
    return Results.Ok(new { deleted = true, filesRemainAt = folder, alsoAt = onDrive is not null && (!added.Current!.Connected || Directory.Exists(onDrive)) ? onDrive : null });
});

// Each account's own computers, and the folders it keeps the same on them. Nothing here takes a
// root or an owner from the request: both come from the session.
app.MapGet("/api/sync", async (CurrentUser user, SyncService sync, CancellationToken cancellationToken) =>
    Results.Ok(await sync.StatusAsync(user.Id, cancellationToken)));
app.MapPost("/api/sync/devices", async (PairDevice request, CurrentUser user, SyncService sync, CancellationToken cancellationToken) =>
{
    await sync.PairAsync(user.Id, request.DeviceId, request.Name, cancellationToken);
    return Results.Ok(await sync.StatusAsync(user.Id, cancellationToken));
});
app.MapDelete("/api/sync/devices/{deviceId}", async (string deviceId, CurrentUser user, SyncService sync, CancellationToken cancellationToken) =>
{
    await sync.UnpairAsync(user.Id, deviceId, cancellationToken);
    return Results.Ok(await sync.StatusAsync(user.Id, cancellationToken));
});
// A code for the Uncloud app on this person's computer, and the app redeeming it.
app.MapPost("/api/sync/pairing-codes", (CurrentUser user, PairingCodes codes) => Results.Ok(codes.Issue(user.Id)));
app.MapPost("/api/sync/pair", async (RedeemPairing request, HttpContext context, PairingCodes codes, UserWorkspaces workspaces, CancellationToken cancellationToken) =>
    Results.Ok(await codes.RedeemAsync(request.Code, request.DeviceId, request.Name,
        context.Connection.RemoteIpAddress?.ToString(),
        request.SyncEverything ? userId => workspaces.For(userId).Root : null, cancellationToken)));
// The other way round: the app on a computer asks, shows a QR code, and the person it belongs to
// scans it and approves while signed in. The app collects the answer with a secret only it holds.
app.MapPost("/api/sync/pair/requests", (OpenPairing request, HttpContext context, PairingRequests requests) =>
    Results.Ok(requests.Open(request.DeviceId, request.Name, request.SyncEverything,
        context.Connection.RemoteIpAddress?.ToString())));
app.MapPost("/api/sync/pair/requests/{id}/answer", (string id, CollectPairing request, PairingRequests requests) =>
    Results.Ok(requests.Answer(id, request.Secret)));
app.MapGet("/api/sync/pairing-requests/{id}", (string id, CurrentUser user, PairingRequests requests) =>
    Results.Ok(requests.Describe(id, user.Id)));
app.MapPost("/api/sync/pairing-requests/{id}/approve", async (string id, CurrentUser user, PairingRequests requests, UserWorkspaces workspaces, SyncService sync, CancellationToken cancellationToken) =>
{
    await requests.ApproveAsync(id, user.Id, userId => workspaces.For(userId).Root, cancellationToken);
    return Results.Ok(await sync.StatusAsync(user.Id, cancellationToken));
});
// No to a computer that asked, so it stops waiting and says it wasn't added.
app.MapPost("/api/sync/pairing-requests/{id}/decline", async (string id, CurrentUser user, PairingRequests requests, CancellationToken cancellationToken) =>
{
    await requests.DeclineAsync(id, user.Id, cancellationToken);
    return Results.Ok(new { declined = true });
});
// Whether other computers can reach this Uncloud, for Computers to say before anybody starts: the
// same address the app on a computer at home is told, or null while there is none.
app.MapGet("/api/sync/reach", (CurrentUser user) => Results.Ok(new { address = Reachable() }));
// The app on a computer letting it go from whichever account has it, as it disconnects, so it can
// be added to another. It proves it's that computer by signing the challenge with its Syncthing key.
app.MapPost("/api/sync/computers/release-challenge", (AskToRelease request, HttpContext context, ComputerReleases releases) =>
    Results.Ok(releases.Challenge(request.DeviceId, context.Connection.RemoteIpAddress?.ToString())));
app.MapPost("/api/sync/computers/release", async (ReleaseComputer request, HttpContext context, ComputerReleases releases, CancellationToken cancellationToken) =>
{
    await releases.ReleaseAsync(request.Certificate, request.Nonce, request.Signature,
        context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
    return Results.Ok(new { released = true });
});
// The app on a computer asking where the folders it's sent belong, signed the same way: Syncthing
// tells it only their names.
app.MapPost("/api/sync/computers/folders", async (ReleaseComputer request, HttpContext context, ComputerReleases releases, CancellationToken cancellationToken) =>
    Results.Ok(await releases.FoldersAsync(request.Certificate, request.Nonce, request.Signature,
        context.Connection.RemoteIpAddress?.ToString(), cancellationToken)));
// The app on a computer asking whether its person is signing in to Google for a calendar, signed the same way: where the
// browser will come back to, for the app to listen there and send it on here (docs/calendar.md, The Uncloud app catching
// it). Kept waiting until that's something else than it has. It finishes nothing, and is told nothing that could.
app.MapPost("/api/sync/computers/sign-ins", async (CatchSignIns request, HttpContext context, ComputerReleases releases,
    Homebase.Core.Calendar.GoogleSignIn google, CancellationToken cancellationToken) =>
{
    var owner = await releases.OwnerAsync(request.Certificate, request.Nonce, request.Signature,
        context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
    return Results.Ok(new
    {
        redirect = await google.ReturningAsync(owner, request.Listening, TimeSpan.FromSeconds(Math.Clamp(request.Wait, 0, 30)), cancellationToken)
    });
});
app.MapPost("/api/sync/folders", async (SyncFolderRequest request, CurrentUser user, UserWorkspaces workspaces, SyncService sync, CancellationToken cancellationToken) =>
    Results.Ok(await sync.ShareAsync(user.Id, workspaces.For(user.Account).Root, request.Path, request.DeviceIds, cancellationToken)));
app.MapPost("/api/sync/folders/accept", async (AcceptFolder request, CurrentUser user, UserWorkspaces workspaces, SyncService sync, CancellationToken cancellationToken) =>
    Results.Ok(await sync.AcceptAsync(user.Id, workspaces.For(user.Account).Root, request.FolderId, request.Path, cancellationToken)));
app.MapDelete("/api/sync/folders/{folderId}", async (string folderId, CurrentUser user, SyncService sync, CancellationToken cancellationToken) =>
{
    await sync.StopAsync(user.Id, folderId, cancellationToken);
    return Results.Ok(await sync.StatusAsync(user.Id, cancellationToken));
});

// Each person's own notes and to-dos (docs/notes.md).
app.MapNotes();
app.MapPhotos();
app.MapReminders();
app.MapHome();
app.MapOpenClaw(LinkBase);

// Each person's own mail accounts (docs/mail.md).
app.MapMail();

// Each person's own calendars (docs/calendar.md).
app.MapCalendar(LinkBase);

// And the links people outside the house book them from.
app.MapBooking(LinkBase, () => Reachable() is not null);

// The household's chat (docs/chat.md).
app.MapChat(LinkBase, () => Reachable() is not null);

// Calls, in rooms, events and Chat (docs/calls.md).
app.MapCalls(LinkBase, () => Reachable() is not null);

// Apps people here have connected, Claude and others like it (docs/connected-apps.md).
app.MapApps(Reachable);

app.Map("/api/{**path}", () => Results.Problem("This endpoint doesn’t exist.", statusCode: 404));
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapFallbackToFile("index.html");

app.Services.GetRequiredService<SessionStore>().PruneExpired();
// What the chat holds for accounts, messages and uploads that are gone, put right before anybody is
// answered. A chat that can't be read is no reason not to start: it says why when it's opened.
try { app.Services.GetRequiredService<Homebase.Core.Chat.ChatService>().Tidy(); }
catch (Exception error) when (error is LibraryException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
{
    app.Logger.LogWarning(error, "Couldn’t tidy the chat as the host started");
}
try { app.Run(); }
finally
{
    // Whether the host stopped for a reason or never managed to listen at all, the tunnel
    // program is a child of this process and stopping it is nobody else's job.
    StopTunnel();
    remoteLog.Dispose();
}

public sealed record SelectRoot(string Path);
/// <param name="Destination">The folder to copy or move into; unused by a delete. Empty is the top of My files.</param>
/// <param name="Background">Whether a move that takes a while may be answered before it's done, for <c>/api/files/moves</c> to follow.</param>
public sealed record EditFiles(IReadOnlyList<string>? Paths, string? Destination, bool Background = false);
public sealed record RenameFile(string? Path, string? Name);
/// <param name="Path">The folder to make the new one in. Empty is the top of My files.</param>
public sealed record NewFolder(string? Path, string? Name);
public sealed record FavoriteFile(bool Favorite);
public sealed record SharedWith(string[]? Paths);
/// <param name="Person">Who, by their account's id.</param>
/// <param name="Access">view, comment or edit, or nothing to stop sharing those with them.</param>
/// <param name="FromNotes">Whether it's from Notes, where a note that's shared is only in Notes.</param>
public sealed record ShareWithPerson(string[]? Paths, string? Person, string? Access, bool FromNotes = false);
/// <param name="Sitting">Which open editor is saving, for one that saves as it's typed (docs/notes.md).</param>
/// <param name="Number">Which of its saves this is, each more than the last.</param>
/// <param name="Today">The day it is where the editor is, as 2026-12-18, for what repeats and was ticked to come back after.</param>
public sealed record SavePage(
    string? Content, string? Sitting = null, long Number = 0, string? Today = null, bool SupportsTaskPlans = false,
    bool SupportsTaskTurns = false, bool SupportsColumnWidths = false);
/// <param name="Destination">The folder in My files the upload goes into. Empty is the top of My files.</param>
/// <param name="Bytes">What the browser is about to send, all of it together, so a drive without room says so first.</param>
/// <param name="Merge">Whether it's to bring what's there up to date when it's finished.</param>
/// <param name="Files">What's about to be sent, so that an upload of the same files that never finished can be picked up.</param>
public sealed record BeginUpload(string? Destination, long Bytes, bool Merge = false, IReadOnlyList<UploadFile>? Files = null);
/// <param name="Destination">The folder in My files the upload goes into, about to be asked what of it is there already.</param>
/// <param name="Files">Every file about to be sent.</param>
public sealed record CompareUpload(string? Destination, IReadOnlyList<UploadFile>? Files);
/// <param name="Destination">The folder in My files the upload goes into, checked again now it's arrived.</param>
/// <param name="Merge">Bring it into what's already there, as a folder added again, rather than beside it.</param>
public sealed record FinishUpload(string? Destination, bool Merge = false);
/// <param name="Ids">Things in the bin, by the ids it lists them with.</param>
public sealed record BinItems(IReadOnlyList<string>? Ids);
public sealed record ReachFromAnywhere(bool Enabled);
public sealed record TurnVault(bool Enabled);
public sealed record TurnPersonVault(bool On, string? Email);
public sealed record TurnPersonMail(bool On);
public sealed record TurnPersonCalendar(bool On);
public sealed record TurnPersonChat(bool On);
/// <summary>A set amount or a share of the drive for Uncloud; neither leaves it the whole drive.</summary>
public sealed record SetAllotment(long? Bytes, int? Percent);
public sealed record SignIn(string? Username, string? Password);
public sealed record CreateUser(string? Username, string? DisplayName, string? Password, bool IsAdmin = false);
public sealed record UpdateUser(string? DisplayName, string? Password, bool? IsAdmin, bool? Disabled);
public sealed record ChangePassword(string? CurrentPassword, string? NewPassword);
/// <summary>
/// Somewhere to bring files in from, as a request names it: a place's id, or "dropbox". Absent
/// means Dropbox, which is what the only source used to be.
/// </summary>
public static class Sources
{
    public static string Name(string? source) =>
        string.IsNullOrWhiteSpace(source) ? Homebase.Core.Providers.DropboxApi.ProviderName : source.Trim();
}

public sealed record ImportRequest(string? RemotePath, string? Label, string? Source, IReadOnlyList<string>? RemotePaths = null);
public sealed record AddPlace(string? Path, string? Name);
public sealed record JoinBackup(string? Invite, string? Name);
public sealed record StartCheckout(int? Tb, string? Billed);
public sealed record OpenPlan(string? Open);
public sealed record RecoverBackup(string? Recovery, string? Password, string? Name);
public sealed record RebuildFromBackup(string? Snapshot, bool? Confirm);
public sealed record RestoreFromBackup(IReadOnlyList<string>? Paths);
public sealed record RestoreAllFromBackup(string? Path);
public sealed record SharePlace(bool Shared);
/// <param name="Paths">Files and folders in My files, shared together under one link.</param>
/// <param name="CanDownload">Whether people with the link can download them, or only look.</param>
/// <param name="Access">What people with the link can do: <c>view</c>, <c>comment</c> or <c>edit</c>. Nothing is <c>view</c>.</param>
public sealed record ShareFiles(IReadOnlyList<string>? Paths, string? Access);
/// <param name="Linked">What else the link is to lead to, that the page it shares links to; left out to leave that as it is.</param>
public sealed record ChangeShare(string? Access, IReadOnlyList<string>? Linked = null);
/// <param name="Author">The name a comment through a link is signed with. A file's owner signs with their own.</param>
/// <param name="Quote">The words of a page the comment is about, with a little of what came before and after.</param>
/// <param name="ReplyTo">The comment this answers, instead.</param>
public sealed record NewComment(string? Body, string? Author, string? Quote, string? Prefix, string? Suffix, string? ReplyTo);
/// <param name="Name">Who is resolving it, for a comment read through a link.</param>
public sealed record ResolveComment(bool Resolved, string? Name);
/// <param name="Through">The newest comment Shared links showed: it, and every one before it, has been seen.</param>
public sealed record SeenComments(string? Through);
public sealed record PasteDropboxCode(string? Code);
public sealed record PairDevice(string DeviceId, string? Name);
public sealed record SyncFolderRequest(string? Path, IReadOnlyList<string>? DeviceIds);
public sealed record AcceptFolder(string FolderId, string? Path);
/// <param name="SyncEverything">The Uncloud app asks for this: bring the computer in on every folder the account syncs.</param>
public sealed record RedeemPairing(string? Code, string? DeviceId, string? Name, bool SyncEverything = false);
/// <param name="SyncEverything">As for <see cref="RedeemPairing"/>, once the request is approved.</param>
public sealed record OpenPairing(string? DeviceId, string? Name, bool SyncEverything = false);
public sealed record CollectPairing(string? Secret);
public sealed record AskToRelease(string? DeviceId);
/// <param name="Certificate">The computer's Syncthing certificate, as PEM: what its device ID is the hash of.</param>
/// <param name="Signature">The challenge, as <see cref="ComputerReleases.Message"/> has it, signed with that certificate's key.</param>
public sealed record ReleaseComputer(string? Certificate, string? Nonce, string? Signature);
/// <param name="Listening">Where the app is listening already, as an earlier answer said; null for nowhere.</param>
/// <param name="Wait">How many seconds to wait for that to be something else.</param>
public sealed record CatchSignIns(string? Certificate, string? Nonce, string? Signature, string? Listening = null, int Wait = 0);
public partial class Program;
