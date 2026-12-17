import { addDays, dateOf, daysBetween, firstWeekday, today, weekOf } from "./calendarTime";

/**
 * A to-do's day, in words (docs/notes.md, Days). A day is its name, "2026-12-18", with no time and no
 * time zone; what's today, tomorrow or overdue is worked out here, where the person is.
 */

const words = (options: Intl.DateTimeFormatOptions) => {
  const format = new Intl.DateTimeFormat(undefined, { ...options, timeZone: "UTC" });
  return (day: string) => format.format(Date.parse(`${day}T00:00:00Z`));
};
const weekday = words({ weekday: "long" });
const short = words({ month: "short", day: "numeric" });
const shortYear = words({ month: "short", day: "numeric", year: "numeric" });
const long = words({ weekday: "long", month: "long", day: "numeric" });
const longYear = words({ weekday: "long", month: "long", day: "numeric", year: "numeric" });

const sameYear = (a: string, b: string) => a.slice(0, 4) === b.slice(0, 4);
/** Later this week, where its weekday alone says which day it is. */
const thisWeek = (day: string, now: string) => weekOf(day, firstWeekday()) === weekOf(now, firstWeekday());

export const overdue = (day: string, now = today()) => day < now;

/** A day beside a to-do: "Today", "Friday", "Dec 21". One gone by in the last week is its weekday. */
export function dayName(day: string, now = today()): string {
  const away = daysBetween(now, day);
  if (away === 0) return "Today";
  if (away === 1) return "Tomorrow";
  if (away === -1) return "Yesterday";
  if ((away < 0 && away > -7) || (away > 0 && thisWeek(day, now))) return weekday(day);
  return (sameYear(day, now) ? short : shortYear)(day);
}

/** A day over the to-dos for it: "Today", "Friday", "Monday, December 21". */
export function dayHeading(day: string, now = today()): string {
  const away = daysBetween(now, day);
  if (away === 0) return "Today";
  if (away === 1) return "Tomorrow";
  if (away > 0 && thisWeek(day, now)) return weekday(day);
  return (sameYear(day, now) ? long : longYear)(day);
}

/**
 * The days offered first: today, tomorrow, and the end of the week, which is its Friday until that's
 * as good as here and then the start of the next one.
 */
export function quickDays(now = today()): { name: string; day: string }[] {
  const on = dateOf(now).getDay();
  const next = on >= 4 ? addDays(now, 8 - on) : addDays(now, 5 - on);
  return [
    { name: "Today", day: now },
    { name: "Tomorrow", day: addDays(now, 1) },
    { name: weekday(next), day: next },
  ];
}
