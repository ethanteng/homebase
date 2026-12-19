using Homebase.Core.Reminders;

namespace Homebase.Server;

/// <summary>
/// What keeps the iPhone app up with things while it isn't open: the phones that remind people of their events and to-dos,
/// which are woken when what's coming changes (docs/calendar.md, Reminders), and the number on its icon (docs/ios.md, The
/// number on the icon). For everybody signed in, as notes and to-dos are: what Mail, Chat and Calendar add is only for who
/// has them.
/// </summary>
internal static class ReminderEndpoints
{
    public static void MapReminders(this WebApplication app)
    {
        // The phone this session is signed in on, as Mail's is registered: one for each session, gone with it, and removed by
        // the app when reminders are turned off there.
        app.MapPut("/api/reminders/device", (CalendarDeviceRequest request, CurrentUser user, ReminderDevices devices, ReminderWatch watch, ReminderOptions options) =>
        {
            devices.Register(user.Id, user.Token, request.Token ?? "", request.Sandbox == true, options.Clock.GetUtcNow());
            // What's coming from here on is what it's to be kept up with.
            watch.Poke(user.Id);
            return Results.Ok(new { registered = true });
        });
        app.MapDelete("/api/reminders/device", (CurrentUser user, ReminderDevices devices) =>
            Results.Ok(new { removed = devices.Forget(user.Token) }));

        // The number for the phone asking, of what it's told of and the person hasn't looked at since. Files that are shared
        // are in it for an app that says it shows them.
        app.MapGet("/api/badge", (bool? files, CurrentUser user, Badge badge) => Results.Ok(badge.For(user.Account, user.Token, files == true)));

        // They've looked at Mail, Chat or Calendar, here or in the web app. It answers with what the number is then.
        app.MapPost("/api/badge/looked", (Looked request, bool? files, CurrentUser user, Badge badge) =>
        {
            badge.Looked(user.Id, request.Section);
            return Results.Ok(badge.For(user.Account, user.Token, files == true));
        });
    }
}

/// <param name="Section">mail, chat or calendar.</param>
public sealed record Looked(string? Section = null);

/// <summary>Watches what people are to be reminded of for as long as the host runs.</summary>
public sealed class ReminderHost(ReminderWatch watch) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        watch.Start();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken) => await watch.DisposeAsync();
}
