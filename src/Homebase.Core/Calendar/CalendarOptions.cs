namespace Homebase.Core.Calendar;

/// <summary>
/// How the host's calendar engine behaves. How often it looks is all here, so it can be changed in one place
/// (docs/calendar.md, Keeping a copy); the tests make minutes into moments.
/// </summary>
public sealed class CalendarOptions
{
    /// <summary>Uncloud's apps with Google, as this host has them.</summary>
    public GoogleApps Google { get; init; } = new(null, null, null);

    /// <summary>How often Google's and CalDAV's calendars are asked what's changed.</summary>
    public TimeSpan AskEvery { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How often a calendar kept by a link is read again: the whole of it, unless it hasn't changed.</summary>
    public TimeSpan FeedEvery { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// How often a calendar Google won't say what changed in is copied whole: its own, such as holidays and birthdays,
    /// which hardly change.
    /// </summary>
    public TimeSpan WholeEvery { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>How recently an account must have been looked at for opening the schedule not to have it looked at again.</summary>
    public TimeSpan FreshFor { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The same, for a calendar kept by a link, which is read whole each time.</summary>
    public TimeSpan FeedFreshFor { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How long after something goes wrong an account is tried again, at first; twice as long each time after.</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The longest an account that keeps going wrong waits to be tried again.</summary>
    public TimeSpan RetryAtMost { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>How long a server may take over one request, from asking to the last of its answer.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The longest one look through an account may take before it's given up on and tried again.</summary>
    public TimeSpan LookLimit { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>The longest writing one thing to a calendar may take, such as a booking, with somebody waiting on it.</summary>
    public TimeSpan WriteLimit { get; init; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// How long a booking waits for the calendars it has to be free in to be looked at once more.
    /// </summary>
    public TimeSpan LastLook { get; init; } = TimeSpan.FromSeconds(12);

    /// <summary>
    /// How long a calendar can go without being looked at before there's no saying from its copy when somebody is free.
    /// Longer than the longest wait between looks, so one that only went wrong now and then never gets there.
    /// </summary>
    public TimeSpan KnownFor { get; init; } = TimeSpan.FromHours(2);

    /// <summary>
    /// How long a booking just written is taken to be as Uncloud wrote it, whatever the copy says: a look that started
    /// before it was written can finish after, and not have it.
    /// </summary>
    public TimeSpan JustWritten { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How often everybody's blocked-out times are looked over, for what nothing else says: a meeting the person moved
    /// just after it was booked, or somebody turned on again.
    /// </summary>
    public TimeSpan BlocksEvery { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How many times a minute one address may ask a booking page for times.</summary>
    public int AsksAMinute { get; init; } = 60;

    /// <summary>How many bookings an hour one address may make, and how many may be made through one link.</summary>
    public int BookingsAnHour { get; init; } = 5;
    public int BookingsAnHourByLink { get; init; } = 20;

    /// <summary>How long after telling somebody's phones of a booking until they're told of another: those meanwhile are told of together.</summary>
    public TimeSpan PushGap { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a sign-in through Google may take, from starting it to coming back.</summary>
    public TimeSpan SignInLimit { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>How often Google is told again that Uncloud is done with an account, when it couldn't be told at the time.</summary>
    public TimeSpan RevokeEvery { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// How long that goes on, and so the longest a token is kept once its account has gone. Taking one back ends every
    /// sign-in through Uncloud's app to that Google account, one made since to somebody's own Uncloud among them, so it
    /// isn't left to happen weeks later, nor by a host put back from an old backup.
    /// </summary>
    public TimeSpan RevokeFor { get; init; } = TimeSpan.FromDays(7);

    /// <summary>
    /// The host's backups, as deleting past events from a provider needs them (docs/calendar.md, Deleting past events).
    /// Without it, backups are taken to be off.
    /// </summary>
    public Func<Mail.MailBackups>? Backups { get; init; }

    internal Mail.MailBackups BackupsNow() => Backups?.Invoke() ?? new Mail.MailBackups(false, null);

    /// <summary>The most events deleted from a provider between one look at an account and the next.</summary>
    public int DeleteAtOnce { get; init; } = 250;

    /// <summary>How many events a CalDAV server is asked for in one request.</summary>
    public int Batch { get; init; } = 50;

    /// <summary>
    /// How many times in a row a CalDAV server may refuse the password before Uncloud stops trying it: not the first,
    /// which iCloud now and then does to a good one, nor for ever, which can lock an account.
    /// </summary>
    public int Refusals { get; init; } = 3;

    /// <summary>The most one answer may be, such as the whole of a calendar kept by a link.</summary>
    public long LargestAnswer { get; init; } = 50L * 1024 * 1024;

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Answers in place of Google and everybody else on the internet: for tests.</summary>
    internal HttpMessageHandler? Internet { get; init; }
}

/// <summary>
/// Uncloud's apps with Google (docs/calendar.md, Signing in through Google): the desktop one, which the browser comes
/// back from to 127.0.0.1, and the iPhone app's, which comes back to the app. Null for one this copy of Uncloud was
/// built without. A desktop app's secret isn't one to Google, which says so, but it asks for it all the same.
/// </summary>
public sealed record GoogleApps(string? DesktopId, string? DesktopSecret, string? IosId)
{
    public const string Desktop = "desktop";
    public const string Ios = "ios";

    private const string IdEnding = ".apps.googleusercontent.com";

    /// <summary>The kinds of app a sign-in can be started as here.</summary>
    public IReadOnlyList<string> Kinds =>
    [
        .. Find(Desktop) is null ? (string[])[] : [Desktop],
        .. Find(Ios) is null ? (string[])[] : [Ios],
    ];

    internal GoogleApp? Find(string? kind) => kind switch
    {
        Desktop when DesktopId is { Length: > 0 } id && DesktopSecret is { Length: > 0 } secret => new GoogleApp(Desktop, id, secret),
        Ios when IosId is { } id && id.EndsWith(IdEnding, StringComparison.Ordinal) && id.Length > IdEnding.Length =>
            new GoogleApp(Ios, id, null),
        _ => null,
    };

    /// <summary>
    /// Where Google sends the iPhone app's sign-ins: its client ID turned around, an address only that app opens.
    /// </summary>
    internal static string IosRedirect(string id) => $"com.googleusercontent.apps.{id[..^IdEnding.Length]}:/oauth2redirect";
}

/// <summary>One of Uncloud's apps with Google. An iPhone app has no secret.</summary>
internal sealed record GoogleApp(string Kind, string Id, string? Secret);
