using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Homebase.Core.Calendar;

/// <summary>Times one day of the week can be booked: <c>monday</c>, from <c>09:00</c> to <c>17:00</c> or <c>24:00</c>.</summary>
public sealed record MeetingHours(string Day, string From, string To);

/// <summary>Times on a day, on the clock.</summary>
public sealed record MeetingSpan(string From, string To);

/// <summary>A day that's different, such as 2026-12-25: its own hours, or none for a day off.</summary>
public sealed record MeetingDay(string Date, IReadOnlyList<MeetingSpan> Hours);

/// <summary>Something the booker is asked besides their name and address.</summary>
public sealed record MeetingQuestion(string Id, string Label, bool Long, bool Required);

/// <summary>Where a meeting is.</summary>
public static class MeetingPlaces
{
    /// <summary>A Google Meet made for each booking.</summary>
    public const string Meet = "meet";
    /// <summary>A call of Uncloud's own made for each booking (docs/calls.md).</summary>
    public const string Call = "call";
    /// <summary>An address typed once: a call's, or somewhere to be.</summary>
    public const string Address = "address";
    /// <summary>The booker's own phone number, which they're asked for.</summary>
    public const string Phone = "phone";
}

/// <summary>
/// What somebody can be booked for, and when (docs/calendar.md, Meeting types). It's kept as JSON, as the apps send it,
/// so one from an Uncloud that had fewer settings has the rest as they start.
/// </summary>
public sealed record MeetingSettings
{
    /// <summary>The most a name can be, in characters.</summary>
    public const int MostName = 100;
    public const int MostQuestions = 5;
    public const int MostInvitees = 10;
    /// <summary>The furthest ahead one can be booked, in days.</summary>
    public const int Furthest = 365;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    private static readonly string[] Week = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    public string Name { get; init; } = "";
    /// <summary>A few lines saying what it's for.</summary>
    public string About { get; init; } = "";
    /// <summary>How long it is.</summary>
    public int Minutes { get; init; } = 30;
    /// <summary>One of <see cref="MeetingPlaces"/>.</summary>
    public string Where { get; init; } = MeetingPlaces.Address;
    public string Address { get; init; } = "";
    /// <summary>The time zone its hours are in.</summary>
    public string Zone { get; init; } = CalendarZones.Utc;
    public IReadOnlyList<MeetingHours> Hours { get; init; } = [.. Week[..5].Select(day => new MeetingHours(day, "09:00", "17:00"))];
    /// <summary>Days that are different.</summary>
    public IReadOnlyList<MeetingDay> Days { get; init; } = [];
    /// <summary>The calendars whose events it can't be booked over, or null for those marked busy.</summary>
    public IReadOnlyList<long>? Busy { get; init; }
    /// <summary>The calendar bookings go into.</summary>
    public long Calendar { get; init; }
    /// <summary>Whether the time of what's booked is blocked out on the calendars it can't be booked over too, where they can be written to.</summary>
    public bool Block { get; init; }
    /// <summary>Minutes before and after it kept free of other things.</summary>
    public int Before { get; init; }
    public int After { get; init; }
    /// <summary>How many minutes' notice it needs.</summary>
    public int Notice { get; init; } = 4 * 60;
    /// <summary>How many days ahead it can be booked.</summary>
    public int Ahead { get; init; } = 60;
    /// <summary>The most a day, or null for as many as fit.</summary>
    public int? Most { get; init; }
    /// <summary>How many minutes apart its start times are, or null for as long as it lasts.</summary>
    public int? Every { get; init; }
    /// <summary>The most people one booking can invite, whoever makes it among them.</summary>
    public int Invitees { get; init; } = 1;
    public IReadOnlyList<MeetingQuestion> Questions { get; init; } = [];
    /// <summary>Whether it's on the person's own page, or booked only by its own address.</summary>
    public bool Listed { get; init; } = true;
    public bool On { get; init; } = true;

    internal static MeetingSettings Read(string json) => JsonSerializer.Deserialize<MeetingSettings>(json, Json)!;

    internal string Write() => JsonSerializer.Serialize(this, Json);

    /// <summary>
    /// These with some changed: what's said takes the place of what was there, null included, and what isn't said stays.
    /// </summary>
    internal MeetingSettings With(JsonObject changes)
    {
        var merged = JsonSerializer.SerializeToNode(this, Json)!.AsObject();
        foreach (var (name, value) in changes)
            if (merged.ContainsKey(name)) merged[name] = value?.DeepClone();
        try { return merged.Deserialize<MeetingSettings>(Json)!.Checked(); }
        catch (JsonException error) { throw new LibraryException($"Uncloud couldn’t read what {error.Path?.TrimStart('$', '.')} should be.", "invalid"); }
    }

    /// <summary>These, tidied, or why they can't be kept, in words. The calendars they name are for the caller to check.</summary>
    private MeetingSettings Checked()
    {
        static LibraryException Invalid(string why) => new(why, "invalid");
        static string One(string? text) => string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var name = One(Name);
        if (name.Length is 0 or > MostName) throw Invalid($"Give it a name of at most {MostName} characters.");
        if (About is null || About.Length > 2000) throw Invalid("Use at most 2,000 characters to say what it’s for.");
        if (Minutes is < 5 or > 720) throw Invalid("Make it between 5 minutes and 12 hours long.");
        if (Where is not (MeetingPlaces.Meet or MeetingPlaces.Call or MeetingPlaces.Address or MeetingPlaces.Phone)) throw Invalid("Choose where it is.");
        var address = One(Address);
        if (address.Length > 500) throw Invalid("Use at most 500 characters for where it is.");
        // Typed without its https://, a call's address is one all the same, and is kept from everybody but whoever books.
        if (BookingWords.IsBareLink(address)) address = "https://" + address;
        if (Where == MeetingPlaces.Address && address.Length == 0) throw Invalid("Say where it is: a place, or a call’s address.");
        if (CalendarZones.Find(CalendarZones.Named(Zone)) is not { } zone) throw Invalid($"Uncloud doesn’t know a time zone called {Zone}.");
        if (Before is < 0 or > 720 || After is < 0 or > 720) throw Invalid("Keep at most 12 hours free before and after.");
        if (Notice is < 0 or > 60 * 24 * 90) throw Invalid("Ask for at most 90 days’ notice.");
        if (Ahead is < 1 or > Furthest) throw Invalid($"Let people book between 1 and {Furthest} days ahead.");
        if (Most is < 1 or > 100) throw Invalid("Allow between 1 and 100 a day, or as many as fit.");
        if (Every is < 5 or > 720) throw Invalid("Start it every 5 minutes to every 12 hours.");
        if (Invitees is < 1 or > MostInvitees) throw Invalid($"Let a booking invite between 1 and {MostInvitees} people.");
        if (Hours is null || Hours.Count > 70 || Hours.Any(span => span is null || !Week.Contains(span.Day) || !IsSpan(span.From, span.To)))
            throw Invalid("Each day’s hours have to end after they start.");
        if (Days is null || Days.Count > 400 || Days.Any(day => day?.Hours is null || day.Hours.Count > 10 || Date(day.Date) is null
                                                                   || day.Hours.Any(span => span is null || !IsSpan(span.From, span.To))))
            throw Invalid("Date-specific hours need a date, and have to end after they start.");
        if (Questions is null || Questions.Count > MostQuestions) throw Invalid($"Ask at most {MostQuestions} questions.");
        var questions = Questions.Select((question, at) => question is null || One(question.Label) is not { Length: > 0 and <= 200 } label
            ? throw Invalid("Give each question some words, at most 200 characters.")
            : question with { Id = question.Id is { Length: > 0 and <= 40 } id ? id : $"q{at + 1}-{Guid.NewGuid():N}"[..12], Label = label }).ToList();
        if (questions.DistinctBy(question => question.Id).Count() < questions.Count) throw Invalid("Two questions have the same id.");
        return this with
        {
            Name = name,
            About = About.Replace("\r\n", "\n").Trim(),
            Address = address,
            Zone = zone.Id,
            Hours = [.. Hours.OrderBy(span => Array.IndexOf(Week, span.Day)).ThenBy(span => span.From, StringComparer.Ordinal)],
            // The last said of a day is what it is.
            Days = [.. Days.Reverse().DistinctBy(day => day.Date).OrderBy(day => day.Date, StringComparer.Ordinal)],
            Busy = Busy is null ? null : [.. Busy.Distinct().Order()],
            Questions = questions,
        };
    }

    private static bool IsSpan(string? from, string? to) => Clock(from) is { } start && Clock(to) is { } end && end > start;

    /// <summary>Minutes from midnight for a time such as 09:30, with 24:00 the midnight after.</summary>
    internal static int? Clock(string? text)
    {
        if (text == "24:00") return 24 * 60;
        return TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time.Hour * 60 + time.Minute : null;
    }

    internal static DateOnly? Date(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    /// <summary>The times a day can be booked, in minutes from its midnight: its own if it's a different one, or else its day of the week's.</summary>
    internal IReadOnlyList<(int From, int To)> HoursOn(DateOnly day)
    {
        var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var spans = Days.FirstOrDefault(other => other.Date == date) is { } different
            ? different.Hours.Select(span => (span.From, span.To))
            : Hours.Where(span => span.Day == Week[((int)day.DayOfWeek + 6) % 7]).Select(span => (span.From, span.To));
        return [.. spans.Select(span => (From: Clock(span.From)!.Value, To: Clock(span.To)!.Value)).OrderBy(span => span.From)];
    }
}

/// <summary>The parts of booking addresses people choose: their own name, and each meeting type's (docs/calendar.md, Names in the address).</summary>
internal static partial class BookingWords
{
    /// <summary>Names that lead, or could come to lead, somewhere of their own.</summary>
    private static readonly string[] Kept = ["manage", "api", "admin", "new", "book", "booking", "bookings", "calendar", "uncloud", "help", "settings", "me"];

    public static bool IsName(string? name) => name is { Length: >= 2 and <= 40 } && Word().IsMatch(name) && char.IsAsciiLetter(name[0]);

    public static bool IsKept(string name) => Kept.Contains(name);

    public static bool IsPath(string? path) => path is { Length: >= 1 and <= 60 } && Word().IsMatch(path);

    /// <summary>Somebody's words as part of an address: "30-minute call" is 30-minute-call, and "Zoë" zoe.</summary>
    public static string From(string words, int most)
    {
        var plain = new System.Text.StringBuilder();
        foreach (var letter in words.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(letter)) plain.Append(letter);
            else if (CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark && letter is not ('\'' or '’')
                     && plain.Length > 0 && plain[^1] != '-') plain.Append('-');
        }
        var path = plain.ToString();
        return (path.Length > most ? path[..most] : path).Trim('-');
    }

    public static string CopyStem(string name) => Copied().Match(name) is { Success: true } copied ? copied.Groups[1].Value : name;

    /// <summary>
    /// What a copy of something called this is called: "Coffee copy", then "Coffee copy 2" and on while those are taken,
    /// whether it's Coffee or a copy of it that's copied. Never more than a name can be.
    /// </summary>
    public static string Copy(string name, IReadOnlyCollection<string> taken, string? stem = null)
    {
        var plain = stem ?? CopyStem(name);
        for (var number = 1; ; number++)
        {
            var end = number == 1 ? " copy" : $" copy {number}";
            var start = plain.Length + end.Length <= MeetingSettings.MostName ? plain : plain[..(MeetingSettings.MostName - end.Length)];
            // Not half of a letter that takes two.
            if (start.Length > 0 && char.IsHighSurrogate(start[^1])) start = start[..^1];
            var copy = start.TrimEnd() + end;
            if (!taken.Contains(copy, StringComparer.OrdinalIgnoreCase)) return copy;
        }
    }

    /// <summary>Whether this is nothing but a link, without what it starts with: zoom.us/j/123.</summary>
    public static bool IsBareLink(string address) => BareLink().IsMatch(address);

    /// <summary>Whether there's a link anywhere in this, which could be one only whoever books is to have.</summary>
    public static bool HasLink(string address) => Link().IsMatch(address);

    [GeneratedRegex(@"^([a-z0-9-]+\.)+[a-z]{2,}(:\d+)?/\S+$", RegexOptions.IgnoreCase)]
    private static partial Regex BareLink();

    [GeneratedRegex(@"://|\b([a-z0-9-]+\.)+[a-z]{2,}(:\d+)?/\S", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex Word();

    [GeneratedRegex(@"^(.+) copy( \d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Copied();
}
