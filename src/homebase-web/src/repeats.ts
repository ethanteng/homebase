import { dateOf } from "./calendarTime";

/**
 * How often a to-do comes back (docs/notes.md, Repeats), as a page says it: "FREQ=WEEKLY;BYDAY=WE". The host
 * works out when that is. Here it's only put in words, chosen and changed.
 */

export type Unit = "DAILY" | "WEEKLY" | "MONTHLY" | "YEARLY";

export interface Repeat {
  unit: Unit;
  /** Every so many of them. */
  every: number;
  /** For weeks, the days of them, with Sunday as 0. */
  days: number[];
  /** For months and years, the date, and for years its month from 1. */
  date: number;
  month: number;
  /** The last day it can be on, or null for no end. */
  until: string | null;
}

/** The ones chosen by name. Anything else is a schedule of somebody's own. */
export type Kind = "never" | "day" | "weekday" | "week" | "month" | "year" | "custom";

const NAMES = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];
/** Weeks are written from Monday, as the host writes them, so two that say the same are the same. */
const fromMonday = (days: number[]) => [...new Set(days)].sort((a, b) => ((a + 6) % 7) - ((b + 6) % 7));

export function readRepeat(text: string | null): Repeat | null {
  const said =
    /^FREQ=(DAILY|WEEKLY|MONTHLY|YEARLY)(?:;INTERVAL=(\d{1,2}))?(?:;BYDAY=([A-Z,]+))?(?:;BYMONTH=(\d{1,2}))?(?:;BYMONTHDAY=(\d{1,2}))?(?:;UNTIL=(\d{4})(\d\d)(\d\d))?$/.exec(
      text ?? "",
    );
  if (!said) return null;
  const [, unit, every, days, month, date, year, untilMonth, untilDate] = said;
  const on = days ? days.split(",").map((day) => NAMES.indexOf(day)) : [];
  if (on.includes(-1) || (unit === "WEEKLY") !== on.length > 0 || (unit === "MONTHLY" || unit === "YEARLY") !== !!date || (unit === "YEARLY") !== !!month)
    return null;
  return {
    unit: unit as Unit,
    every: Number(every ?? 1),
    days: on,
    month: Number(month ?? 0),
    date: Number(date ?? 0),
    until: year ? `${year}-${untilMonth}-${untilDate}` : null,
  };
}

export function writeRepeat({ unit, every, days, month, date, until }: Repeat): string {
  return [
    `FREQ=${unit}`,
    every > 1 && `INTERVAL=${every}`,
    unit === "WEEKLY" && `BYDAY=${fromMonday(days).map((day) => NAMES[day]).join(",")}`,
    unit === "YEARLY" && `BYMONTH=${month}`,
    (unit === "MONTHLY" || unit === "YEARLY") && `BYMONTHDAY=${date}`,
    until && `UNTIL=${until.replace(/-/g, "")}`,
  ]
    .filter(Boolean)
    .join(";");
}

/** One of these every so often, from a day that says which of them: its weekday, its date or both. */
export function repeatFrom(day: string, unit: Unit, every = 1, until: string | null = null): Repeat {
  const on = dateOf(day);
  return {
    unit,
    every,
    days: unit === "WEEKLY" ? [on.getDay()] : [],
    date: unit === "MONTHLY" || unit === "YEARLY" ? on.getDate() : 0,
    month: unit === "YEARLY" ? on.getMonth() + 1 : 0,
    until,
  };
}

const UNITS = { day: "DAILY", week: "WEEKLY", month: "MONTHLY", year: "YEARLY" } as const;

/** The one called that, for a to-do that's first for this day. */
export function repeatOf(kind: Exclude<Kind, "custom">, day: string): string | null {
  if (kind === "never") return null;
  if (kind === "weekday") return writeRepeat({ ...repeatFrom(day, "WEEKLY"), days: [1, 2, 3, 4, 5] });
  return writeRepeat(repeatFrom(day, UNITS[kind]));
}

export function kindOf(text: string | null, day: string): Kind {
  if (text === null) return "never";
  return (["day", "weekday", "week", "month", "year"] as const).find((kind) => repeatOf(kind, day) === text) ?? "custom";
}

/** Whether a repeat is on a day only because something of that day is: its one weekday, or its date. Then it can follow it. */
export function goesBy(text: string | null, day: string): boolean {
  const repeat = readRepeat(text);
  if (!repeat) return false;
  const was = repeatFrom(day, repeat.unit);
  return was.days.join() === repeat.days.join() && was.date === repeat.date && was.month === repeat.month;
}

/**
 * A repeat for a to-do that's been given another day. What went by the day it had goes by the new one: every
 * Wednesday, moved to a Friday, is every Friday. Days that were chosen apart from it stay.
 */
export function followDay(text: string | null, from: string | null, to: string): string | null {
  const repeat = readRepeat(text);
  return repeat && from !== null && goesBy(text, from) ? writeRepeat(repeatFrom(to, repeat.unit, repeat.every, repeat.until)) : text;
}

const names = (style: "long" | "short" | "narrow") => {
  const format = new Intl.DateTimeFormat(undefined, { weekday: style, timeZone: "UTC" });
  // The 4th of January 1970 was a Sunday.
  return (day: number) => format.format(Date.UTC(1970, 0, 4 + day));
};
export const weekdayName = names("long");
export const weekdayInitial = names("narrow");
const shortWeekday = names("short");
const monthDay = new Intl.DateTimeFormat(undefined, { month: "long", day: "numeric", timeZone: "UTC" });
const lastDay = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", year: "numeric", timeZone: "UTC" });

function nth(number: number) {
  const ending = number > 10 && number < 14 ? "th" : (["th", "st", "nd", "rd"][number % 10] ?? "th");
  return `${number}${ending}`;
}

/** "Every Wednesday", "Every 2 weeks on Wed, Fri", "Every month on the 18th until Mar 1, 2027". */
export function repeatWords(text: string | null): string {
  const repeat = readRepeat(text);
  if (!repeat) return "Never";
  const { unit, every, date, month, until } = repeat;
  const days = fromMonday(repeat.days);
  const many = (one: string) => (every === 1 ? `Every ${one}` : `Every ${every} ${one}s`);
  const said = {
    DAILY: () => many("day"),
    WEEKLY: () => {
      if (every === 1 && days.join() === "1,2,3,4,5") return "Every weekday";
      const on = days.length === 1 ? weekdayName(days[0]) : days.map(shortWeekday).join(", ");
      return every === 1 ? `Every ${on}` : `${many("week")} on ${on}`;
    },
    MONTHLY: () => `${many("month")} on the ${nth(date)}`,
    YEARLY: () => {
      // A leap year, which has every date there is.
      const on = monthDay.format(Date.UTC(2024, month - 1, date));
      return every === 1 ? `Every ${on}` : `${many("year")} on ${on}`;
    },
  }[unit]();
  return until ? `${said} until ${lastDay.format(Date.parse(`${until}T00:00:00Z`))}` : said;
}

/** How often alone, for beside the day it's next for: "Monthly", "Weekdays", "Every Mon, Wed", "Every 2 weeks". */
export function repeatShort(text: string): string {
  const repeat = readRepeat(text);
  if (!repeat) return "";
  const { unit, every } = repeat;
  if (every > 1) return `Every ${every} ${{ DAILY: "days", WEEKLY: "weeks", MONTHLY: "months", YEARLY: "years" }[unit]}`;
  const days = fromMonday(repeat.days);
  if (unit === "WEEKLY" && days.length > 1) return days.join() === "1,2,3,4,5" ? "Weekdays" : `Every ${days.map(shortWeekday).join(", ")}`;
  return { DAILY: "Daily", WEEKLY: "Weekly", MONTHLY: "Monthly", YEARLY: "Yearly" }[unit];
}
