using Homebase.Core;
using Homebase.Core.Calendar;
using Homebase.Core.Calls;
using Homebase.Core.Mail;

namespace Homebase.Server;

/// <summary>
/// /api/calendar (docs/calendar.md): each person's own calendars, to read, to answer what they've been asked to, and to
/// make and change events of the one that's Uncloud's own.
/// Everything here works from the session's account and nobody else's; somebody else's calendar account, calendar or
/// event answers as one that doesn't exist.
/// </summary>
internal static class CalendarEndpoints
{
    private const string SettingsUserHeader = "X-Homebase-Calendar-User";

    // A different tab can switch the browser's cookie while this tab still has a choice waiting to save.
    // An omitted header keeps the settings API available to older clients.
    private static void CheckSettingsUser(HttpContext context, CurrentUser user)
    {
        if (context.Request.Headers.TryGetValue(SettingsUserHeader, out var expected)
            && (expected.Count != 1 || !string.Equals(expected[0], user.Id, StringComparison.Ordinal)))
            throw new LibraryException("The signed-in account changed. Reload Calendar to continue.", "conflict");
    }

    /// <summary>
    /// Where Google sends the browser after a sign-in as Uncloud's desktop app, on 127.0.0.1: the host itself, when the
    /// browser is on it. It carries no authority of its own (<see cref="ReturnAsync"/>).
    /// </summary>
    public const string ReturnPath = "/api/calendar/accounts/google/return";

    /// <param name="linkBase">Where links made here are opened: the host's address from outside, or this page's.</param>
    public static void MapCalendar(this WebApplication app, Func<HttpRequest, string> linkBase)
    {
        // The services Uncloud knows how to reach, for a form to offer. Google isn't ready in a copy of Uncloud built
        // without its Google app; apps says which kinds of sign-in it can start.
        app.MapGet("/api/calendar/providers", (CalendarOptions options) => Results.Ok(CalendarProviders.All.Select(provider => new
        {
            provider.Id,
            provider.Name,
            kind = provider.Kind.ToString().ToLowerInvariant(),
            server = provider.Server?.Host,
            provider.Hint,
            ready = provider.Kind != CalendarKind.Google || options.Google.Kinds.Count > 0,
            apps = provider.Kind == CalendarKind.Google ? options.Google.Kinds : null,
        })));

        // The person's accounts, each with how far its copy has got.
        app.MapGet("/api/calendar/accounts", (CurrentUser user, CalendarAccountStore accounts, CalendarEngine engine) =>
            Results.Ok(accounts.For(user.Id).Select(account => Describe(account, engine))));

        // An address and app password, for CalDAV, or a calendar's link. Its calendars are found before anything is kept,
        // and what went wrong is said in words if they can't be. Copying starts at once. One whose provider stopped taking
        // what Uncloud had is connected again this way, and keeps its copy.
        app.MapPost("/api/calendar/accounts", async (CalendarConnection request, CurrentUser user, CalendarEngine engine,
            CancellationToken cancellationToken) =>
            Results.Ok(Describe(await engine.ConnectAsync(user.Id, request, cancellationToken), engine)));

        // Starts signing in through Google: where to send the browser, the state that finishing it can name, and where
        // Google sends the browser afterwards, for an app that catches it there. app is desktop, or ios from the iPhone app.
        app.MapPost("/api/calendar/accounts/google", (StartGoogle? request, HttpContext context, CurrentUser user, GoogleSignIn google,
            HostBinding binding) =>
            Results.Ok(google.Start(user.Id, request?.App, $"http://127.0.0.1:{binding.Port}{ReturnPath}",
                // Only ever an address this host answers to, as every request's is.
                $"{context.Request.Scheme}://{context.Request.Host}")));

        // Finishes it, with the whole address the browser came back to: pasted, or caught by an app.
        app.MapPost("/api/calendar/accounts/google/finish", async (FinishGoogle request, CurrentUser user, CalendarEngine engine,
            CancellationToken cancellationToken) =>
            Results.Ok(Describe((await engine.FinishGoogleAsync(user.Id, request.Address, request.State, cancellationToken)).Account, engine)));

        // How one that was started stands, for the page waiting on it: it may be finished in another tab, the one Google
        // sent back to this computer. account is null until it is.
        app.MapGet("/api/calendar/accounts/google/{state}", (string state, CurrentUser user, GoogleSignIn google, CalendarEngine engine) =>
            Results.Ok(new { account = google.Finished(user.Id, state) is { } account ? Describe(account, engine) : null }));

        app.MapGet(ReturnPath, ReturnAsync);

        // What becomes of an account's events: whether they're added to the person's own calendar, and how long after they
        // end past ones are deleted from the provider. lose is said when they'd be deleted and not added, by whoever has
        // been told that they're then gone for good.
        app.MapPatch("/api/calendar/accounts/{id}", (string id, UpdateCalendarAccount request, CurrentUser user, CalendarAccountStore accounts, CalendarEngine engine) =>
        {
            var account = Connected(accounts, user, id);
            engine.Keep(account, request.Adding, request.Deleting is { } deleting ? MailRemoval.Choose(deleting.Unit, deleting.Amount) : null, request.Lose);
            return Results.Ok(Describe(account, engine));
        });

        // How many past events a setting would delete from the provider now, asked before it's saved.
        app.MapGet("/api/calendar/accounts/{id}/past", (string id, string? unit, int? amount, CurrentUser user, CalendarAccountStore accounts, CalendarEngine engine) =>
            Results.Ok(new { events = engine.CountPast(Connected(accounts, user, id), MailRemoval.Choose(unit, amount)) }));

        // Disconnecting stops the account, forgets what unlocks it and deletes its copy, but for events that are added to the
        // person's own calendar, which stay in that. Nothing is deleted at its provider.
        app.MapDelete("/api/calendar/accounts/{id}", async (string id, CurrentUser user, CalendarAccountStore accounts, CalendarEngine engine) =>
        {
            await engine.DisconnectAsync(Connected(accounts, user, id));
            return Results.Ok(new { disconnected = true });
        });

        // Every calendar, by account, in the order each account lists them: the person's own Uncloud one, which is always
        // there and isn't among the accounts they've connected, and then those.
        app.MapGet("/api/calendar/calendars", (CurrentUser user, CalendarAccountStore accounts, CalendarEngine engine) =>
        {
            var calendars = engine.ReaderFor(user.Id).Calendars().ToLookup(calendar => calendar.Account, StringComparer.Ordinal);
            return Results.Ok(accounts.For(user.Id).Prepend(CalendarAccount.Own(user.Id)).Select(account => new
            {
                account.Id,
                account.Address,
                account.Name,
                provider = account.ProviderId,
                providerName = account.Provider.Name,
                calendars = calendars[account.Id],
            }));
        });

        // Whether it's shown in the schedule, whether its events stop people booking those times, and what it's marked with.
        app.MapPatch("/api/calendar/calendars/{id:long}", (long id, UpdateCalendar request, CurrentUser user, CalendarEngine engine) =>
            Results.Ok(engine.Choose(user.Id, id, request.Shown, request.Busy, request.Color)));

        // How the person likes it, on whatever they open it: the day their weeks start on, null until they've said, and how
        // many minutes before a new event they're reminded of it. What a change leaves out stays as it is.
        app.MapGet("/api/calendar/settings", (HttpContext context, CurrentUser user, CalendarPreferences preferences) =>
        {
            CheckSettingsUser(context, user);
            return Results.Ok(new { weekStart = preferences.WeekStart(user.Id), reminders = preferences.Reminders(user.Id) });
        });
        app.MapPut("/api/calendar/settings", (CalendarSettings request, HttpContext context, CurrentUser user, CalendarPreferences preferences) =>
        {
            CheckSettingsUser(context, user);
            preferences.Set(user.Id, request.WeekStart, request.Reminders);
            return Results.Ok(new { weekStart = preferences.WeekStart(user.Id), reminders = preferences.Reminders(user.Id) });
        });

        // What's in a range, repeats expanded, from every calendar that's shown. from and to are days or moments; zone is
        // where the person is, which says when their days start. Asking has the accounts looked at now, so what's new
        // since their last look comes a moment later, through /changes.
        app.MapGet("/api/calendar/events", (string? from, string? to, string? zone, CurrentUser user, CalendarEngine engine) =>
        {
            var schedule = engine.ReaderFor(user.Id).Events(from, to, zone);
            engine.Freshen(user.Id);
            return Results.Ok(schedule);
        });

        app.MapGet("/api/calendar/events/{id}", (string id, string? zone, CurrentUser user, CalendarEngine engine) =>
            Results.Ok(engine.ReaderFor(user.Id).Event(id, zone)));

        // Events of the person's own calendar. A new one says when it is; a change says only what's changing, and for one that
        // repeats, which of them: one, later for it and every one after it, or all.
        app.MapPost("/api/calendar/events", async (EventDraft request, string? zone, HttpContext context, CurrentUser user, OwnCalendar own, CallService calls, CallRooms rooms,
                CancellationToken cancellationToken) =>
            Results.Ok(await own.AddAsync(user.Id, WithCall(request, context, user, calls, rooms), zone, cancellationToken)));
        app.MapPatch("/api/calendar/events/{id}", async (string id, EventDraft request, string? zone, HttpContext context, CurrentUser user, OwnCalendar own, CallService calls,
                CallRooms rooms, CancellationToken cancellationToken) =>
            Results.Ok(await own.ChangeAsync(user.Id, id, WithCall(request, context, user, calls, rooms), zone, cancellationToken)));

        // One that's to have a call has the link to it as its location, so it's in the invitation however that's read.
        EventDraft WithCall(EventDraft draft, HttpContext context, CurrentUser user, CallService calls, CallRooms rooms)
        {
            if (!draft.Call) return draft;
            calls.RequireOn();
            return draft with { Location = $"{linkBase(context.Request)}{CallEndpoints.Page}/{rooms.NewLink(user.Id, CallRooms.Event)}" };
        }
        app.MapDelete("/api/calendar/events/{id}", (string id, string? which, string? version, string? zone, CurrentUser user, OwnCalendar own) =>
        {
            own.Remove(user.Id, id, which, version, zone);
            return Results.Ok(new { deleted = true });
        });

        // Who can be invited while a name is typed: people at home whose calendar is on, then people from the person's mail.
        app.MapGet("/api/calendar/guests", (string? q, CurrentUser user, OwnGuests guests) => Results.Ok(guests.Offer(user.Id, q)));

        // Where invitations can be sent from: the person's mail accounts and their aliases that work, the first first. None
        // for somebody without Mail, who can invite only people at home.
        app.MapGet("/api/calendar/senders", (CurrentUser user, OwnGuests guests) => Results.Ok(guests.Senders(user.Id)));

        // What to remind the person of, of events of their own calendar: those whose time has come and that haven't been seen,
        // and those coming within the hour, which whatever's open shows on time by now, the host's clock.
        // Days ahead too, for a phone to have its system remind of them while the app is closed.
        app.MapGet("/api/calendar/reminders", (string? zone, int? days, CurrentUser user, CalendarEngine engine) =>
            Results.Ok(engine.ReaderFor(user.Id).Reminders(zone, days)));

        // One has been seen, and any before it of the same event, so nothing else shows it again.
        app.MapPost("/api/calendar/reminders/seen", (SeenReminder request, string? zone, CurrentUser user, CalendarEngine engine) =>
        {
            engine.ReaderFor(user.Id).Reminded(request.Event, request.At, zone);
            return Results.Ok(new { seen = true });
        });

        // Answers an event the person was asked to, in their own calendar, whose provider tells whoever asked them. For one
        // that repeats, all says whether it's every time of it or only the one whose id this is.
        app.MapPost("/api/calendar/events/{id}/answer", async (string id, AnswerEvent request, string? zone, CurrentUser user, CalendarInvitations invitations) =>
            Results.Ok(await invitations.AnswerAsync(user.Id, id, request.Answer, request.All, request.Start, request.End, zone)));

        // The phone this session is signed in on, to tell when somebody books a time (docs/calendar.md, The iPhone app), as
        // Mail's is: one for each session, gone with it, and removed by the app when they're turned off there.
        app.MapPut("/api/calendar/device", (CalendarDeviceRequest request, CurrentUser user, BookingDevices devices, CalendarOptions options) =>
        {
            devices.Register(user.Id, user.Token, request.Token ?? "", request.Sandbox == true, options.Clock.GetUtcNow());
            return Results.Ok(new { registered = true });
        });
        app.MapDelete("/api/calendar/device", (CurrentUser user, BookingDevices devices) =>
            Results.Ok(new { removed = devices.Forget(user.Token) }));

        // What changed since the cursor an earlier answer gave. With wait, up to 30 seconds go by before it answers that
        // nothing has, so the apps can stay current by asking again each time it's answered.
        app.MapGet("/api/calendar/changes", async (long? since, int? wait, CurrentUser user, CalendarEngine engine,
            CancellationToken cancellationToken) =>
        {
            var reader = engine.ReaderFor(user.Id);
            var until = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(wait ?? 0, 0, 30));
            while (true)
            {
                var next = engine.NextChange(user.Id);
                var changes = reader.Changes(since);
                var left = until - DateTimeOffset.UtcNow;
                if (since is null || changes.Calendars.Count > 0 || changes.Reset || left <= TimeSpan.Zero) return Results.Ok(changes);
                // Asked again every few seconds whatever happens, for a change that came some other way.
                try { await next.WaitAsync(left < TimeSpan.FromSeconds(5) ? left : TimeSpan.FromSeconds(5), cancellationToken); }
                catch (TimeoutException) { }
            }
        });
    }

    /// <summary>
    /// A browser on the host's own computer, back from Google. It comes to 127.0.0.1, where it may have no session: the
    /// person may have Uncloud open as localhost, or by its name. So this finishes nothing for a state alone, which
    /// anybody could have started and sent to somebody else to approve. It brings the browser back to where that sign-in
    /// was started, and finishes it there for the session of the person who started it.
    /// </summary>
    private static async Task<IResult> ReturnAsync(HttpContext context, GoogleSignIn google, CalendarPeople people, CalendarEngine engine,
        ILogger<CalendarEngine> logger)
    {
        // Nothing here is to be kept by the browser, or say where it came from.
        context.Response.Headers.CacheControl = "no-store";
        IResult Back(string? origin, string outcome) => Results.Redirect($"{origin}/?calendar={outcome}");

        var here = $"{context.Request.Scheme}://{context.Request.Host}";
        if (google.Whose(context.Request.Query["state"]) is not { } started) return Back(null, "expired");
        if (context.Items[CurrentUser.Key] is CurrentUser user && user.Id == started.UserId)
        {
            if (!people.IsOn(user.Id)) return Back(null, "failed");
            try
            {
                var connection = await engine.FinishGoogleAsync(user.Id, $"{here}{context.Request.Path}{context.Request.QueryString}", null, context.RequestAborted);
                return connection.Added
                    ? Results.Redirect($"/?calendar=connected&calendarAccount={Uri.EscapeDataString(connection.Account.Id)}")
                    : Back(null, "connected");
            }
            catch (LibraryException error)
            {
                logger.LogWarning(error, "A Google sign-in couldn't be finished");
                return Back(null, context.Request.Query["error"] == "access_denied" ? "denied" : "failed");
            }
        }
        return started.ReturnTo is { } origin && !origin.Equals(here, StringComparison.OrdinalIgnoreCase)
            ? Results.Redirect($"{origin}{ReturnPath}{context.Request.QueryString}")
            : Back(null, "failed");
    }

    private static CalendarAccount Connected(CalendarAccountStore accounts, CurrentUser user, string id) =>
        accounts.Find(user.Id, id) is { Kind: not CalendarKind.Own } account ? account : throw new LibraryException("There’s no such calendar account.", "not_found");

    private static object Describe(CalendarAccount account, CalendarEngine engine)
    {
        var progress = engine.Progress(account);
        var keeping = engine.Keeping(account);
        return new
        {
            account.Id,
            account.Address,
            // What the person called a calendar kept by a link.
            account.Name,
            provider = account.ProviderId,
            providerName = account.Provider.Name,
            kind = account.Kind.ToString().ToLowerInvariant(),
            // What it was connected with, but for its password, for connecting it again.
            server = account.Server?.AbsoluteUri,
            account.Username,
            account.AddedAt,
            copy = new
            {
                state = progress.State.ToString().ToLowerInvariant(),
                progress.Events,
                progress.Problem,
                progress.CheckedAt,
            },
            // What to call where its events are, beside them: Google.
            account.Service,
            keeping = new
            {
                keeping.Keeping.Adding,
                deleting = new { keeping.Keeping.Deleting.Unit, keeping.Keeping.Deleting.Amount },
                keeping.Events,
                keeping.Kept,
                keeping.CanDelete,
                backups = engine.BackupsOn,
            },
        };
    }
}

/// <summary>Starting a sign-in through Google, as Uncloud's desktop app or its iPhone one.</summary>
public sealed record StartGoogle(string? App = null);

/// <summary>Finishing one: the address the browser came back to, and the state it was started with if that doesn't say.</summary>
public sealed record FinishGoogle(string? Address, string? State = null);

/// <summary>The person's answer to an event: accepted, tentative or declined.</summary>
/// <param name="All">For one that repeats, every time of it rather than only this one.</param>
/// <param name="Start">When it starts as the person saw it, and <paramref name="End"/> when it ends: one that has moved since isn't answered.</param>
public sealed record AnswerEvent(string? Answer = null, bool All = false, string? Start = null, string? End = null);

/// <summary>How somebody likes their calendar.</summary>
/// <param name="WeekStart">sunday or monday.</param>
/// <param name="Reminders">How many minutes before a new event they're reminded of it; none for not at all.</param>
public sealed record CalendarSettings(string? WeekStart = null, IReadOnlyList<int>? Reminders = null);

/// <summary>A reminder somebody has seen: the event, and when the reminder was for.</summary>
public sealed record SeenReminder(string? Event = null, string? At = null);

/// <summary>The push address Apple gave the app on a phone, and whether Apple's sandbox reaches it.</summary>
public sealed record CalendarDeviceRequest(string? Token, bool? Sandbox = null);

/// <summary>Changes to what becomes of an account's events. What's left out stays as it is.</summary>
/// <param name="Lose">That past events deleted from the provider are to be lost, when they aren't added to Uncloud.</param>
public sealed record UpdateCalendarAccount(bool? Adding = null, CalendarDeleting? Deleting = null, bool Lose = false);

/// <summary>How long after they end past events are deleted from the provider: never, or so many hours, days, weeks, months or years.</summary>
public sealed record CalendarDeleting(string? Unit = null, int? Amount = null);

/// <summary>Changes to a calendar's settings. What's left out stays as it is.</summary>
public sealed record UpdateCalendar(bool? Shown = null, bool? Busy = null, string? Color = null);
