using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Homebase.Core.Notes;

/// <summary>
/// How often a to-do comes back (docs/notes.md, Repeats), or an event of somebody's own calendar (docs/calendar.md,
/// Uncloud's own calendar), written as calendars write it, in the few forms there are here:
/// every so many days; weeks, on some of their days; months, on a date; or years, on a date. It's always written one way,
/// so two that say the same are the same text.
/// </summary>
internal sealed partial class RepeatRule
{
    private static readonly string[] Names = ["MO", "TU", "WE", "TH", "FR", "SA", "SU"];

    private readonly string _unit;
    private readonly int _every;
    /// <summary>The days of the week, from Monday as 0, in order.</summary>
    private readonly int[] _days;
    private readonly int _month, _date;
    private readonly DateOnly? _until;

    private RepeatRule(string unit, int every, int[] days, int month, int date, DateOnly? until)
    {
        (_unit, _every, _days, _month, _date, _until) = (unit, every, days, month, date, until);
        var text = new StringBuilder("FREQ=").Append(unit);
        if (every > 1) text.Append(";INTERVAL=").Append(every.ToString(CultureInfo.InvariantCulture));
        if (days.Length > 0) text.Append(";BYDAY=").AppendJoin(',', days.Select(day => Names[day]));
        if (month > 0) text.Append(";BYMONTH=").Append(month.ToString(CultureInfo.InvariantCulture));
        if (date > 0) text.Append(";BYMONTHDAY=").Append(date.ToString(CultureInfo.InvariantCulture));
        if (until is { } last) text.Append(";UNTIL=").Append(last.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        Text = text.ToString();
    }

    /// <summary>The rule as a page and a request say it.</summary>
    public string Text { get; }

    /// <summary>The last day it can be on, or null for no end.</summary>
    public DateOnly? Until => _until;

    /// <summary>The rule whenever it ends: two with the same one are on the same days for as long as both go on.</summary>
    public string Pattern => EndingOn(null).Text;

    /// <summary>The same, with another last day, or none, whenever it ended before.</summary>
    public RepeatRule EndingOn(DateOnly? last) => new(_unit, _every, _days, _month, _date, last);

    /// <summary>Whether it's on a date of each month or year, rather than so many days or weeks apart.</summary>
    public bool Dated => _date > 0;

    /// <summary>Whether it's on that day only because something of that day is: its one weekday, or its date.</summary>
    public bool GoesBy(DateOnly day) => (_days.Length == 0 || (_days.Length == 1 && _days[0] == Weekday(day)))
        && (_date == 0 || _date == day.Day) && (_month == 0 || _month == day.Month);

    /// <summary>The same for something that's gone from one day to another, which it follows when it goes by that day, as the pages have it (repeats.ts).</summary>
    public RepeatRule Follow(DateOnly from, DateOnly to) => GoesBy(from)
        ? new(_unit, _every, _days.Length > 0 ? [Weekday(to)] : [], _month > 0 ? to.Month : 0, _date > 0 ? to.Day : 0, _until)
        : this;

    /// <summary>Whether another is on the same days of its weeks, months or years, however many of them apart and whenever it ends.</summary>
    public bool SameDays(RepeatRule other) =>
        _unit == other._unit && _month == other._month && _date == other._date && _days.SequenceEqual(other._days);

    /// <summary>
    /// Whether something that began on one day is on another, whenever it ends, as calendars have it: a month without its
    /// date is skipped.
    /// </summary>
    private bool Falls(DateOnly began, DateOnly day) => day >= began && _unit switch
    {
        "DAILY" => (day.DayNumber - began.DayNumber) % _every == 0,
        "WEEKLY" => _days.Contains(Weekday(day)) && (day.DayNumber - Weekday(day) - began.DayNumber + Weekday(began)) / 7 % _every == 0,
        "MONTHLY" => day.Day == _date && ((day.Year - began.Year) * 12 + day.Month - began.Month) % _every == 0,
        _ => day.Day == _date && day.Month == _month && (day.Year - began.Year) % _every == 0,
    };

    /// <summary>The first day it's on that's no sooner than one, having begun on another; null when there's none to speak of.</summary>
    public DateOnly? First(DateOnly began, DateOnly from) => Nearest(began, from, 1);

    /// <summary>The last day it's on that's no later than one, having begun on another; null when there's none.</summary>
    public DateOnly? Last(DateOnly began, DateOnly to) => Nearest(began, to, -1);

    private DateOnly? Nearest(DateOnly began, DateOnly from, int way)
    {
        // The furthest apart any two can be: the 29th of February, every 99 years.
        for (var day = from; Math.Abs(day.DayNumber - from.DayNumber) < 400 * 366 && (way > 0 || day >= began); day = day.AddDays(way))
        {
            if (Falls(began, day)) return day;
            if (day == (way > 0 ? DateOnly.MaxValue : DateOnly.MinValue)) break;
        }
        return null;
    }

    private static int Weekday(DateOnly day) => ((int)day.DayOfWeek + 6) % 7;

    /// <summary>A rule as a page or a request says it, or null when it isn't one of those there are here.</summary>
    public static RepeatRule? Of(string? text)
    {
        if (text is null || Said().Match(text) is not { Success: true } said) return null;
        string? Part(string name) => said.Groups[name] is { Success: true } group ? group.Value : null;
        int Number(string name) => Part(name) is { } number ? int.Parse(number, CultureInfo.InvariantCulture) : 0;

        var unit = said.Groups["unit"].Value;
        var every = Part("every") is null ? 1 : Number("every");
        var days = Part("days")?.Split(',').Select(day => Array.IndexOf(Names, day)).Distinct().Order().ToArray() ?? [];
        var (month, date) = (Number("month"), Number("date"));
        DateOnly? until = null;
        if (Part("until") is { } last)
        {
            if (!DateOnly.TryParseExact(last, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return null;
            until = day;
        }
        var whole = every > 0 && unit switch
        {
            "DAILY" => days.Length == 0 && month == 0 && date == 0,
            "WEEKLY" => days.Length > 0 && month == 0 && date == 0,
            "MONTHLY" => days.Length == 0 && month == 0 && date is >= 1 and <= 31,
            // The 29th of February is a date; the 30th isn't.
            _ => days.Length == 0 && month is >= 1 and <= 12 && date >= 1 && date <= DateTime.DaysInMonth(2024, month)
        };
        return whole ? new RepeatRule(unit, every, days, month, date, until) : null;
    }

    /// <summary>
    /// The day it comes back on once it's done: the first after the day it was for that hasn't come yet, so that however
    /// many were missed there's one. Null once it's ended.
    /// </summary>
    /// <param name="day">The day the one that's done was for.</param>
    /// <param name="today">The day it is where the person is, or null when nobody said: then it's the next after that day.</param>
    public DateOnly? Next(DateOnly day, DateOnly? today)
    {
        var after = today is { } now && now > day ? now : day;
        DateOnly? next;
        try
        {
            next = _unit switch
            {
                "DAILY" => day.AddDays(checked(((after.DayNumber - day.DayNumber) / _every + 1) * _every)),
                "WEEKLY" => Weekly(day, after),
                _ => Monthly(day, after)
            };
        }
        // Past the last day there is.
        catch (ArgumentOutOfRangeException) { return null; }
        return next > _until ? null : next;
    }

    /// <summary>In the weeks counted from the one the day is in, which start on Monday, as calendars have them.</summary>
    private DateOnly Weekly(DateOnly day, DateOnly after)
    {
        var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
        var weeks = (after.DayNumber - monday.DayNumber) / 7 / _every * _every;
        while (true)
        {
            foreach (var on in _days)
                if (monday.AddDays(weeks * 7 + on) is var found && found > after) return found;
            weeks += _every;
        }
    }

    /// <summary>On its date in each month or year counted from the day's, or on the last there is in a month without it.</summary>
    private DateOnly Monthly(DateOnly day, DateOnly after)
    {
        var step = _unit == "YEARLY" ? 12 * _every : _every;
        var first = new DateOnly(day.Year, _month > 0 ? _month : day.Month, 1);
        var months = Math.Max(0, ((after.Year - first.Year) * 12 + after.Month - first.Month) / step * step);
        while (true)
        {
            var month = first.AddMonths(months);
            var found = new DateOnly(month.Year, month.Month, Math.Min(_date, DateTime.DaysInMonth(month.Year, month.Month)));
            if (found > after) return found;
            months += step;
        }
    }

    [GeneratedRegex("^FREQ=(?<unit>DAILY|WEEKLY|MONTHLY|YEARLY)(;INTERVAL=(?<every>[0-9]{1,2}))?"
        + "(;BYDAY=(?<days>(MO|TU|WE|TH|FR|SA|SU)(,(MO|TU|WE|TH|FR|SA|SU)){0,6}))?(;BYMONTH=(?<month>[0-9]{1,2}))?"
        + "(;BYMONTHDAY=(?<date>[0-9]{1,2}))?(;UNTIL=(?<until>[0-9]{8}))?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Said();
}
