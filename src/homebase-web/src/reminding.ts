import { webAddress } from "./calendarApi";
import type { CalendarEvent } from "./calendarApi";
import { addDays, dateOf, dayOf, dayWords, timeWords } from "./calendarTime";
import { timeName } from "./days";
import type { Todo } from "./todosApi";

/**
 * Being reminded of events of the person's own calendar (docs/calendar.md, Reminders), and of their to-dos with a time
 * (docs/notes.md, Reminders). How long before an event is in minutes before it starts. An all-day event starts as its day
 * does and is reminded of in the morning, so on the day itself that's less than none. A to-do's is at its time.
 */

const DAY = 24 * 60;
const WEEK = 7 * DAY;
const MORNING = 9 * 60;

/** The most one event can have, and the longest before it one can be, as the host has them. */
export const MOST_REMINDERS = 5;
export const LONGEST = 4 * WEEK;

/** What a new event has when the host hasn't said what this person's usually do. */
export const USUAL: readonly number[] = [10];

/** The ones offered by name, for an event at a time and for one that's all day. */
export const namedReminders = (allDay: boolean) =>
  allDay ? [-MORNING, DAY - MORNING, 2 * DAY - MORNING, WEEK - MORNING] : [0, 5, 10, 30, 60, DAY, WEEK];

export type ReminderUnit = "minutes" | "hours" | "days" | "weeks";
const LASTS: Record<ReminderUnit, number> = { minutes: 1, hours: 60, days: DAY, weeks: WEEK };

/** So many minutes, in the largest unit that says them whole. */
export function inUnits(minutes: number): { amount: number; unit: ReminderUnit } {
  const unit = (["weeks", "days", "hours"] as const).find((each) => minutes >= LASTS[each] && minutes % LASTS[each] === 0) ?? "minutes";
  return { amount: minutes / LASTS[unit], unit };
}
export const inMinutes = (amount: number, unit: ReminderUnit) => amount * LASTS[unit];

/** For an all-day event: how many days before, and how many minutes into that day. */
export function inDays(minutes: number) {
  const days = Math.max(0, Math.ceil(minutes / DAY));
  return { days, time: days * DAY - minutes };
}
export const onDayBefore = (days: number, time: number) => days * DAY - time;

const many = (amount: number, unit: ReminderUnit) => `${amount} ${amount === 1 ? unit.slice(0, -1) : unit}`;

/** "30 minutes before", or for an all-day event "1 day before, 9:00 AM". */
export function reminderWords(minutes: number, allDay: boolean): string {
  if (allDay) {
    const { days, time } = inDays(minutes);
    const { amount, unit } = inUnits(days * DAY);
    const at = timeWords(new Date(2026, 0, 1, 0, time));
    return days === 0 ? `On the day, ${at}` : `${many(amount, unit)} before, ${at}`;
  }
  const { amount, unit } = inUnits(minutes);
  return minutes === 0 ? "When it starts" : `${many(amount, unit)} before`;
}

/** Each once, the last to come first, as the host keeps them. */
export const inOrder = (reminders: readonly number[]) => [...new Set(reminders)].sort((one, other) => one - other);
export const sameReminders = (one: readonly number[] | null, other: readonly number[] | null) =>
  one === null || other === null ? one === other : inOrder(one).join() === inOrder(other).join();

/** The same for an event that's now all day, or no longer is: as many days before, in the morning, and back again. */
export const remindersFor = (allDay: boolean, reminders: readonly number[]) =>
  inOrder(reminders.map((minutes) => (allDay ? Math.floor(minutes / DAY) * DAY - MORNING : minutes > 0 ? Math.ceil(minutes / DAY) * DAY : USUAL[0])));

/** As much of what a reminder is of as it says. */
export type Reminded = Pick<CalendarEvent, "id" | "title" | "allDay" | "start" | "end" | "location">;

/** One of an event, whose time has come or soon will. */
export interface EventReminder {
  event: CalendarEvent;
  minutes: number;
  /** When it's for, in UTC. */
  at: string;
  todo?: undefined;
}
/** And of a to-do, which is as something that starts at its time and is over with its day. */
export interface TodoReminder {
  event: Reminded;
  at: string;
  todo: Todo;
}
export type Reminder = EventReminder | TodoReminder;

/** One of a to-do, as the host says it: with the list or the note it's in, if it's in one. */
export const ofTodo = ({ todo, at, where }: { todo: Todo; at: string; where: string | null }): TodoReminder => ({
  todo,
  at,
  event: {
    id: `todo ${todo.id}`,
    title: todo.text,
    allDay: false,
    start: at,
    end: dateOf(addDays(todo.day ?? dayOf(new Date(at)), 1)).toISOString(),
    location: where,
  },
});

/** Told when a to-do has been added, changed or done, since what there is to be reminded of may have changed with it. */
export const todosChanged = new EventTarget();

/** When an event is over: an all-day one at midnight here. */
export const overAt = (event: Reminded) => (event.allDay ? dateOf(event.end) : new Date(event.end)).getTime();

/**
 * What to show at a moment: of each event that isn't over, the last of its reminders to have come, the soonest event
 * first; and when there's next something else to show.
 */
export function dueAt(reminders: readonly Reminder[], now: number) {
  const due = new Map<string, Reminder>();
  let next: number | null = null;
  for (const reminder of reminders) {
    const at = Date.parse(reminder.at);
    if (at > now) next = Math.min(next ?? at, at);
    else if (overAt(reminder.event) > now && !(Date.parse(due.get(reminder.event.id)?.at ?? "") > at)) due.set(reminder.event.id, reminder);
  }
  const starts = ({ event }: Reminder) => (event.allDay ? dateOf(event.start) : new Date(event.start)).getTime();
  return { due: [...due.values()].sort((one, other) => starts(one) - starts(other)), next };
}

function lengthWords(minutes: number) {
  const [hours, rest] = [Math.floor(minutes / 60), minutes % 60];
  return [hours > 0 && many(hours, "hours"), rest > 0 && many(rest, "minutes")].filter(Boolean).join(" ");
}

/** When the event is, to somebody being reminded of it: "8:30 AM, in 30 minutes", or "Tomorrow". */
export function comingWords(event: Reminded, now: Date): string {
  const day = dayOf(now);
  const named = (on: string) => (on === day ? "Today" : on === addDays(day, 1) ? "Tomorrow" : dayWords(on));
  if (event.allDay) return event.start < day ? "Today" : named(event.start);
  const start = new Date(event.start);
  const on = dayOf(start);
  const minutes = Math.round((start.getTime() - now.getTime()) / 60_000);
  const when = on === day ? timeWords(start) : `${named(on)}, ${timeWords(start)}`;
  if (on !== day && Math.abs(minutes) >= 120) return when;
  return `${when}, ${minutes === 0 ? "now" : minutes > 0 ? `in ${lengthWords(minutes)}` : `started ${lengthWords(-minutes)} ago`}`;
}

/** When it is, as its card says: a to-do's is only its time, which is when it's told of. */
export const whenWords = ({ event, todo }: Reminder, now: Date) => (todo?.time ? timeName(todo.time) : comingWords(event, now));

/** Where it is, in as many words as there's room for: a call's address is only the site it's on. */
export const whereWords = ({ location }: Reminded) => webAddress(location)?.host ?? location;

/** Whether somebody at this computer would miss a card in this page: it's behind another window or tab. */
export const isOutOfSight = () => document.hidden || !document.hasFocus();

/**
 * Asks whether Uncloud may tell them from outside its page, the first time they save something to be reminded of, and
 * only on a computer: a phone's browser won't from a page. It has to be as they press the button, or a browser won't ask.
 */
export function askToNotify(reminders: readonly unknown[] | null) {
  if (!reminders?.length || typeof Notification === "undefined" || Notification.permission !== "default") return;
  if (!window.isSecureContext || window.matchMedia?.("(hover: hover)").matches !== true) return;
  // An old Safari takes a function instead, and answers nothing.
  void Promise.resolve(Notification.requestPermission()).catch(() => {});
}

/** Tells them from outside the page when they wouldn't see it in it, if they've said it may. Nothing but their own computer is told. */
export function notify(reminder: Reminder, title: string, words: string, onOpen: () => void): Notification | null {
  if (typeof Notification === "undefined" || Notification.permission !== "granted" || !isOutOfSight()) return null;
  try {
    // The same from every tab that has Uncloud open, so it's there once.
    const said = new Notification(title, { body: words, tag: `uncloud-${reminder.event.id}-${reminder.at}` });
    said.onclick = () => {
      window.focus();
      // Something's open there, and may have been typed in: the card is on top of it, to open once that's done.
      if (!document.querySelector("dialog[open]")) onOpen();
    };
    return said;
  } catch {
    // A browser that only lets a service worker do this: the card is in the page all the same.
    return null;
  }
}
