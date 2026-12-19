using Homebase.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace Homebase.Core.Reminders;

/// <summary>How phones are kept up with what they're to remind people of, where a test wants it otherwise.</summary>
public sealed record ReminderOptions
{
    /// <summary>How long after something changes it's looked at, so that what's done in one go is one change.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How often what's coming is looked at whatever happens, for files changed on a synced computer.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>How often each person's phones may be woken. Apple lets through only a few in an hour.</summary>
    public TimeSpan PushGap { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long a phone with something coming is left without being woken, though nothing has changed: it has a week's
    /// reminders, and whoever never opens the app would run out of them.
    /// </summary>
    public TimeSpan AtLeast { get; init; } = TimeSpan.FromDays(1);

    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>The phones that remind each person of their events and to-dos (docs/calendar.md, Reminders).</summary>
public sealed class ReminderDevices(ControlDatabase database) : PhoneDevices(database, "reminder_devices");

/// <summary>
/// Has people's phones look again at what they're to remind them of (docs/calendar.md, Reminders). Nothing shows on the
/// phone, and the relay and Apple learn only that some phone was to look.
/// </summary>
public sealed class ReminderPush(ReminderDevices devices, HttpClient http, Uri relay, ReminderOptions options, ILogger<ReminderPush> logger)
    : PhonePush(devices, http, relay, "reminders", "what's coming", options.PushGap, options.Clock, logger)
{
    /// <summary>Told whose phone wasn't reached, as nothing else would have it look again.</summary>
    internal event Action<string>? Unreached;

    protected override void Missed(string userId) => Unreached?.Invoke(userId);
}
