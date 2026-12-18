namespace Homebase.Core.Calendar;

/// <summary>What somebody asked to an event has answered.</summary>
public static class CalendarAnswers
{
    public const string Accepted = "accepted";
    public const string Declined = "declined";
    public const string Tentative = "tentative";
    public const string None = "none";

    public static string Of(string? said) => said?.Trim().ToUpperInvariant() switch
    {
        "ACCEPTED" => Accepted,
        "DECLINED" => Declined,
        "TENTATIVE" => Tentative,
        _ => None,
    };
}

/// <summary>Somebody asked to an event, or who asked them.</summary>
/// <param name="Self">Whether it's the person whose calendar this is.</param>
public sealed record CalendarGuest(string? Name, string? Email, string Answer, bool Organizer, bool Self, bool Optional)
{
    /// <summary>For somebody at home, invited in Uncloud rather than by email, who they are here.</summary>
    public string? User { get; init; }
    /// <summary>When their answer was had, in seconds since 1970, for one older than it that comes later.</summary>
    public long Answered { get; init; }
    /// <summary>Why their invitation couldn't be emailed, in the person's own calendar, while it can't.</summary>
    public string? Unsent { get; init; }

    /// <summary>Whether two are the same person: by who they are here, or by their address.</summary>
    public bool Is(CalendarGuest other) => User is not null || other.User is not null
        ? User == other.User
        : Email is not null && Email.Equals(other.Email, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// An event as Uncloud reads it from what its provider sent: what the schedule needs, the same whichever provider it
/// came from. It's kept beside what was sent, and made again from that by an Uncloud that reads events better.
/// </summary>
internal sealed record ReadEvent
{
    public string? Title { get; init; }
    public required EventTime Start { get; init; }
    public required EventTime End { get; init; }
    public bool Cancelled { get; init; }
    public bool Tentative { get; init; }
    /// <summary>Whether its provider counts it as taking up the time. Not whether it's declined, or its calendar counts.</summary>
    public bool Busy { get; init; }
    /// <summary>What the person has answered, or null for an event nobody asked them to.</summary>
    public string? Answer { get; init; }
    public string? Location { get; init; }
    /// <summary>Its notes as they came, which at Google can be HTML.</summary>
    public string? Notes { get; init; }
    /// <summary>Where it is at its provider, or the address it names.</summary>
    public string? Link { get; init; }
    public string? Video { get; init; }
    public IReadOnlyList<CalendarGuest> Guests { get; init; } = [];
    /// <summary>The rules it repeats by (RRULE's values), if it does.</summary>
    public IReadOnlyList<string> Rules { get; init; } = [];
    /// <summary>Other times it's at besides.</summary>
    public IReadOnlyList<EventTime> Also { get; init; } = [];
    /// <summary>Times its rules give that it isn't at.</summary>
    public IReadOnlyList<EventTime> Except { get; init; } = [];
    /// <summary>For one time of a repeating event that was changed, when that time was before.</summary>
    public EventTime? Original { get; init; }

    /// <summary>Whether it repeats in a way that couldn't be read, so that all that's known of when it is is its first time.</summary>
    public bool Unclear { get; init; }

    /// <summary>How many minutes before it starts its person is reminded of it (<see cref="Reminding"/>), in their own calendar. What's elsewhere is its provider's to remind of.</summary>
    public IReadOnlyList<int> Reminders { get; init; } = [];
    /// <summary>How many times its guests have been told it changed, which tells their calendars which is newer.</summary>
    public int Sequence { get; init; }
    /// <summary>For an invitation from somebody else at home, kept in the person's own calendar, who that is.</summary>
    public string? Inviter { get; init; }

    /// <summary>
    /// When one that has any was last said to be when it is, or to remind as it does, in seconds since 1970. A reminder whose
    /// time had gone by then has nothing to tell them.
    /// </summary>
    public long Saved { get; init; }

    public bool Repeats => Rules.Count > 0 || Also.Count > 0;
}

/// <summary>What one row of the copy holds: an event, and for a repeating one, the times of it that were changed.</summary>
/// <param name="Main">Null for changed times of an event the person was never asked to as a whole.</param>
internal sealed record ReadSeries(ReadEvent? Main, IReadOnlyList<ReadEvent> Changed)
{
    public IEnumerable<ReadEvent> All => Main is null ? Changed : Changed.Prepend(Main);
}

/// <summary>One event at one time: a repeating event is as many of these as the times it's at.</summary>
/// <param name="Original">For one time of a repeating event, when its rules put it, which is how that time is named.</param>
internal sealed record Happening(ReadEvent Event, EventTime Start, EventTime End, NodaTime.Instant From, NodaTime.Instant To, EventTime? Original);
