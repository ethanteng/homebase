import { addDays, dateOf, daysBetween, firstWeekday, hourWords, timeWords, today, weekOf } from "./calendarTime";

/** When a to-do is for, all of it null for one that's for no day. */
export interface When {
  day: string | null;
  /** The time on that day, as "15:00", or null for any. */
  time: string | null;
  /** How it comes back (repeats.ts), or null when it doesn't. */
  repeat: string | null;
  /** The day its repeat has it on, when only this one has been moved to another; null when that's the day it's for. */
  turn: string | null;
}

/**
 * When something is for once somebody has chosen: only what they've chosen that's different from what they were shown, over
 * what it is by now. The rest of it can have been changed somewhere else while they were choosing.
 */
export function chosenOver(now: When, shown: When, chosen: When): When {
  const day = chosen.day === shown.day ? now.day : chosen.day;
  // With no day there's nothing for a time to be on, or to come back after.
  if (day === null) return { day, time: null, repeat: null, turn: null };
  const repeat = chosen.repeat === shown.repeat ? now.repeat : chosen.repeat;
  // Whose turn it is goes with the day and the repeat it was chosen with.
  const { turn } = chosen.day === shown.day && chosen.repeat === shown.repeat && chosen.turn === shown.turn ? now : chosen;
  return {
    day,
    time: chosen.time === shown.time ? now.time : chosen.time,
    repeat,
    turn: repeat === null || turn === day ? null : turn,
  };
}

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

const twelve = () => new Intl.DateTimeFormat(undefined, { hour: "numeric" }).resolvedOptions().hour12;

/** A time of day as the clock here says it: "3 PM", "3:30 PM", "15:00". */
export function timeName(time: string): string {
  const [hour, minute] = time.split(":").map(Number);
  const at = new Date(2026, 0, 1, hour, minute);
  return minute === 0 && twelve() ? hourWords(at) : timeWords(at);
}

/** The time field uses the local hour cycle and the syntax readTime accepts. */
export function timeInputName(time: string): string {
  if (!twelve()) return time;
  const [hours, minutes] = time.split(":");
  const hour = Number(hours);
  const minute = minutes === "00" ? "" : `:${minutes}`;
  return `${hour % 12 || 12}${minute} ${hour < 12 ? "AM" : "PM"}`;
}

/**
 * A time as somebody types it, as "15:40", or null for what isn't one: "3:40 pm", "340p", "15:40", "1540", "noon".
 * With nothing to say which half of the day, 1 to 6 are in the afternoon, where the clock here has two halves.
 */
export function readTime(typed: string): string | null {
  const said = typed.toLowerCase().replace(/\s/g, "");
  if (said === "noon") return "12:00";
  if (said === "midnight") return "00:00";
  const found = /^(\d{1,2})(?:[:.h]?(\d{2}))?(?:([ap])\.?m?\.?)?$/.exec(said);
  if (!found) return null;
  const [, hours, minutes = "00", half] = found;
  let hour = Number(hours);
  if (hour > 23 || Number(minutes) > 59 || (half && (hour < 1 || hour > 12))) return null;
  if (half) hour = (hour % 12) + (half === "p" ? 12 : 0);
  else if (hour >= 1 && hour <= 6 && hours.length === 1 && twelve()) hour += 12;
  return `${String(hour).padStart(2, "0")}:${minutes}`;
}

/** Whether what's typed so far could yet be a time, with the rest of it: "10:", "10:1", "no". */
export const startsTime = (typed: string) => {
  const said = typed.toLowerCase().replace(/\s/g, "");
  return /^([01]?\d|2[0-3])[:.h][0-5]?$/.test(said) || "noon".startsWith(said) || "midnight".startsWith(said);
};

/** A day and a time beside each other: "Friday, 3 PM". */
export const whenName = (day: string, time: string | null, now = today()) =>
  time === null ? dayName(day, now) : `${dayName(day, now)}, ${timeName(time)}`;

/** Whether the time it was for has gone by, today or before. */
export function past(when: When, now = new Date()): boolean {
  if (when.day === null) return false;
  const here = today();
  if (when.day !== here) return overdue(when.day, here);
  return when.time !== null && when.time < `${String(now.getHours()).padStart(2, "0")}:${String(now.getMinutes()).padStart(2, "0")}`;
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
