import type { CalendarEvent } from "./calendarApi";

/**
 * Days and times as the schedule draws them (docs/calendar.md, The schedule). A day is its own name,
 * "2026-12-14", in the browser's time zone, which is the person's; a moment is only ever turned into one
 * here. Days are counted by the calendar rather than by 24 hours, so a change of clocks moves nothing.
 */

const two = (value: number) => String(value).padStart(2, "0");

/** The person's time zone, by its IANA name, as the host takes it. Asked each time: a laptop travels. */
export const zoneHere = () => Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC";

export const dayOf = (date: Date) => `${String(date.getFullYear()).padStart(4, "0")}-${two(date.getMonth() + 1)}-${two(date.getDate())}`;

/** The start of a day here. */
export function dateOf(day: string) {
  const [year, month, date] = day.split("-").map(Number);
  return new Date(year, month - 1, date);
}

export const today = () => dayOf(new Date());

export function addDays(day: string, count: number) {
  const date = dateOf(day);
  date.setDate(date.getDate() + count);
  return dayOf(date);
}

/** The first of the month so many months on. */
export function addMonths(day: string, count: number) {
  const date = dateOf(day);
  return dayOf(new Date(date.getFullYear(), date.getMonth() + count, 1));
}

/** How many days from one day to another. */
export function daysBetween(from: string, to: string) {
  const utc = (day: string) => {
    const [year, month, date] = day.split("-").map(Number);
    return Date.UTC(year, month - 1, date);
  };
  return Math.round((utc(to) - utc(from)) / 86400000);
}

/** So many days from one, in order. */
export const daysFrom = (day: string, count: number) => Array.from({ length: count }, (_, index) => addDays(day, index));

/** Where weeks start on a Sunday, for a browser that can't say: the Americas' larger countries, Japan and a few more. */
const SUNDAY = new Set(["US", "CA", "MX", "BR", "CO", "PE", "VE", "JP", "KR", "TW", "HK", "IN", "IL", "ZA", "PH", "TH", "ID"]);

/** The day weeks start on where the browser's language is from: 0 for Sunday. For somebody who hasn't chosen. */
export function firstWeekday(language = navigator.language) {
  try {
    const locale = new Intl.Locale(language) as Intl.Locale & {
      getWeekInfo?: () => { firstDay: number };
      weekInfo?: { firstDay: number };
    };
    const first = (locale.getWeekInfo?.() ?? locale.weekInfo)?.firstDay;
    if (first) return first % 7;
    return SUNDAY.has(locale.maximize().region ?? "") ? 0 : 1;
  } catch {
    return 1;
  }
}

/** The first day of the week a day is in. */
export function weekOf(day: string, first: number) {
  return addDays(day, -((dateOf(day).getDay() - first + 7) % 7));
}

/** The days a month's page shows: whole weeks, from the one its first is in to the one its last is in. */
export function monthPage(day: string, first: number) {
  const from = weekOf(addMonths(day, 0), first);
  const last = addDays(addMonths(day, 1), -1);
  return { from, weeks: daysBetween(from, weekOf(last, first)) / 7 + 1 };
}

/**
 * Words for a date as the clock on the wall here has it. A formatter keeps the zone it was made in, which a laptop that
 * travels leaves behind while the page is open, so each is given what the clock says, as if here were UTC.
 */
const clock = (options: Intl.DateTimeFormatOptions) => {
  const format = new Intl.DateTimeFormat(undefined, { ...options, timeZone: "UTC" });
  return (date: Date) =>
    format.format(Date.UTC(date.getFullYear(), date.getMonth(), date.getDate(), date.getHours(), date.getMinutes()));
};
export const timeWords = clock({ hour: "numeric", minute: "2-digit" });
export const hourWords = clock({ hour: "numeric" });
export const weekdayWords = clock({ weekday: "short" });
export const dateWords = clock({ weekday: "long", month: "long", day: "numeric" });
const dateYearWords = clock({ weekday: "long", month: "long", day: "numeric", year: "numeric" });

/** A day in words, with its year when that isn't this one. */
export const dayWords = (day: string) =>
  (day.slice(0, 4) === today().slice(0, 4) ? dateWords : dateYearWords)(dateOf(day));

const titleWords = clock({ weekday: "short", month: "long", day: "numeric" });
const titleYearWords = clock({ weekday: "short", month: "long", day: "numeric", year: "numeric" });
/** "Wed, December 16": a day over its schedule, short enough for everything there is to do to it to go beside it. */
export const dayTitle = (day: string) => (day.slice(0, 4) === today().slice(0, 4) ? titleWords : titleYearWords)(dateOf(day));

/** "December 2026", or "November – December 2026" for days in two months. */
export function monthWords(from: string, to = from) {
  return new Intl.DateTimeFormat(undefined, { month: "long", year: "numeric" }).formatRange(dateOf(from), dateOf(to));
}

/** An event where it falls here: the days it touches, and within them its times, in minutes from midnight. */
export interface Placed {
  event: CalendarEvent;
  /** Drawn along the top as whole days: one that is, or a timed one as long as a day. */
  whole: boolean;
  first: string;
  last: string;
  /** When it starts on its first day, and ends on its last, by the clock on the wall. */
  starts: number;
  ends: number;
}

const DAY = 24 * 60;
const minutesOf = (date: Date) => date.getHours() * 60 + date.getMinutes();

export function place(event: CalendarEvent): Placed {
  if (event.allDay) {
    const last = addDays(event.end, -1);
    return { event, whole: true, first: event.start, last: last < event.start ? event.start : last, starts: 0, ends: DAY };
  }
  const start = new Date(event.start);
  const end = new Date(event.end);
  const whole = end.getTime() - start.getTime() >= DAY * 60000;
  const first = dayOf(start);
  let last = dayOf(end);
  let ends = minutesOf(end);
  // Over at midnight is over the day before, not a moment into the next.
  if (ends === 0 && last > first) {
    last = addDays(last, -1);
    ends = DAY;
  }
  return { event, whole, first, last, starts: minutesOf(start), ends };
}

/** The shortest an event is drawn, in minutes, so there's room for its name. */
const SHORTEST = 30;

/** A timed event's part of one day, and which of how many columns it's in beside those it overlaps. */
export interface Slot {
  placed: Placed;
  from: number;
  to: number;
  column: number;
  columns: number;
}

/** A day's timed events, those that overlap side by side. */
export function daySlots(placed: readonly Placed[], day: string): Slot[] {
  const slots = placed
    .filter((each) => !each.whole && each.first <= day && day <= each.last)
    .map((each): Slot => {
      const from = Math.min(each.first === day ? each.starts : 0, DAY - SHORTEST);
      // When the clocks go back an event can end, by the wall, before it starts.
      const to = Math.min(DAY, Math.max(each.last === day ? each.ends : DAY, from + SHORTEST));
      return { placed: each, from, to, column: 0, columns: 1 };
    })
    .sort((one, other) => one.from - other.from || other.to - one.to);
  let group: Slot[] = [];
  let until = -1;
  const settle = () => {
    const columns = Math.max(0, ...group.map((slot) => slot.column)) + 1;
    for (const slot of group) slot.columns = columns;
    group = [];
  };
  for (const slot of slots) {
    if (slot.from >= until) settle();
    const taken = new Set(group.filter((other) => other.to > slot.from).map((other) => other.column));
    while (taken.has(slot.column)) slot.column += 1;
    group.push(slot);
    until = Math.max(until, slot.to);
  }
  settle();
  return slots;
}

/** An event's part of a row of days, and which line of the row it's on. */
export interface Bar {
  placed: Placed;
  column: number;
  span: number;
  line: number;
  /** Goes on before or after the days shown. */
  before: boolean;
  after: boolean;
}

/** Events along a row of days, each on the first line with room for all of it, longer ones first. */
export function rowBars(placed: readonly Placed[], days: readonly string[]): Bar[] {
  const first = days[0];
  const last = days[days.length - 1];
  const lines: boolean[][] = [];
  return placed
    .filter((each) => each.first <= last && each.last >= first)
    .sort(
      (one, other) =>
        Number(other.whole) - Number(one.whole) ||
        (one.first < other.first ? -1 : one.first > other.first ? 1 : 0) ||
        (one.last > other.last ? -1 : one.last < other.last ? 1 : 0) ||
        one.starts - other.starts,
    )
    .map((each) => {
      const column = Math.max(0, daysBetween(first, each.first));
      const span = Math.min(days.length - 1, daysBetween(first, each.last)) - column + 1;
      const wanted = Array.from({ length: span }, (_, index) => column + index);
      let line = 0;
      while (lines[line] && wanted.some((index) => lines[line][index])) line += 1;
      lines[line] ??= [];
      for (const index of wanted) lines[line][index] = true;
      return { placed: each, column, span, line, before: each.first < first, after: each.last > last };
    });
}

/** What's on one day, whole days first, then by when it starts. */
export function onDay(placed: readonly Placed[], day: string) {
  return placed
    .filter((each) => each.first <= day && day <= each.last)
    .sort((one, other) => {
      const starts = (each: Placed) => (each.whole ? -1 : each.first < day ? 0 : each.starts);
      return starts(one) - starts(other);
    });
}

/** "2:00 – 3:30 PM", as the language writes a range. */
function rangeWords(start: Date, end: Date, options: Intl.DateTimeFormatOptions) {
  const format = new Intl.DateTimeFormat(undefined, options);
  return start.getTime() === end.getTime() ? format.format(start) : format.formatRange(start, end);
}

/** "2:00 – 3:30 PM": from one time to another on the same day. */
export const timesWords = (start: Date, end: Date) => rangeWords(start, end, { hour: "numeric", minute: "2-digit" });

/** When an event is, a line or two: its day or days, and its times. */
export function whenWords(event: CalendarEvent): string[] {
  const placed = place(event);
  if (event.allDay)
    return placed.first === placed.last ? [dayWords(placed.first)] : [`${dayWords(placed.first)} – ${dayWords(placed.last)}`];
  const start = new Date(event.start);
  const end = new Date(event.end);
  if (placed.first === dayOf(end) || (placed.first === placed.last && placed.ends === DAY))
    return [dayWords(placed.first), timesWords(start, end)];
  const moment = (date: Date) => `${dayWords(dayOf(date))}, ${timeWords(date)}`;
  return [`${moment(start)} –`, moment(end)];
}

/** A time zone by its city: "Los Angeles", from "America/Los_Angeles". */
export const zoneWords = (zone: string) => zone.split("/").pop()!.replace(/_/g, " ");

/** "5:00 – 6:30 PM in New York": when an event is in its own time zone, if the clocks there say something else. */
export function elsewhereWords(event: CalendarEvent): string | null {
  if (event.allDay || !event.timeZone) return null;
  const start = new Date(event.start);
  const end = new Date(event.end);
  const options: Intl.DateTimeFormatOptions = { hour: "numeric", minute: "2-digit" };
  const days: Intl.DateTimeFormatOptions = { year: "numeric", month: "numeric", day: "numeric" };
  try {
    const there = { timeZone: event.timeZone };
    const same = (which: Intl.DateTimeFormatOptions) =>
      rangeWords(start, end, { ...which, ...there }) === rangeWords(start, end, which);
    if (same({ ...days, ...options })) return null;
    const place = zoneWords(event.timeZone);
    const on = new Intl.DateTimeFormat(undefined, { ...days, ...there });
    const moment = new Intl.DateTimeFormat(undefined, { weekday: "short", ...options, ...there });
    // Past midnight there, each end says its day; and another day there than here is said too.
    if (on.format(start) !== on.format(end)) return `${moment.format(start)} – ${moment.format(end)} in ${place}`;
    const shown = same(days) ? options : { weekday: "short" as const, ...options };
    return `${rangeWords(start, end, { ...shown, ...there })} in ${place}`;
  } catch {
    // A zone this browser doesn't know: its time here is said, which is the one that matters.
    return null;
  }
}
