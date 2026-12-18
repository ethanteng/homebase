import { api } from "./api";
import type { Booking } from "./bookingApi";
import { ACCOUNT_COLORS } from "./mailApi";
import { addDays, daysBetween } from "./calendarTime";

/** What /api/calendar answers with (docs/calendar.md, The API). */

export type CalendarCopyState = "starting" | "copying" | "current" | "failed" | "signin" | "stopped";

export interface CalendarProvider {
  id: string;
  name: string;
  kind: "google" | "caldav" | "feed";
  server: string | null;
  hint: string;
  ready: boolean;
  /** For Google: the kinds of sign-in this copy of Uncloud can start. */
  apps: string[] | null;
}

/** How long after they end an account's past events are deleted from its provider. */
export interface CalendarDeleting {
  unit: "never" | "hours" | "days" | "weeks" | "months" | "years";
  /** None for as soon as they're over. */
  amount: number;
}

/** What becomes of a connected account's events. */
export interface CalendarKeeping {
  /** Whether they're added to Uncloud: they stay there once they've gone from where they are. */
  adding: boolean;
  deleting: CalendarDeleting;
  /** How many there are to add, and how many of this account's are only in Uncloud now. */
  events: number;
  kept: number;
  /** Whether any of its calendars can be changed from here. */
  canDelete: boolean;
  /** Whether the host's backups are on, which deleting ones that are kept needs. */
  backups: boolean;
}

export interface CalendarAccount {
  id: string;
  address: string;
  /** What the person called a calendar kept by a link. */
  name: string | null;
  provider: string;
  providerName: string;
  kind: CalendarProvider["kind"];
  /** Where its CalDAV is, and who it signs in as there, to connect it again. */
  server?: string | null;
  username?: string | null;
  addedAt: string;
  copy: {
    state: CalendarCopyState;
    events: number;
    problem: string | null;
    checkedAt: string | null;
  };
  /** What to call where its events are, beside them: Google. Nothing for a calendar's link. Missing from an older host, as what becomes of them is. */
  service?: string;
  keeping?: CalendarKeeping;
}

export interface CalendarView {
  id: number;
  account: string;
  name: string;
  shown: boolean;
  busy: boolean;
  color: string;
  owned: boolean;
  writable: boolean;
  main: boolean;
  checkedAt: string | null;
  problem: string | null;
}

/** An account's calendars, in the order its provider lists them. */
export interface CalendarGroup {
  id: string;
  address: string;
  name: string | null;
  provider: string;
  providerName: string;
  calendars: CalendarView[];
}

export type CalendarAnswer = "accepted" | "declined" | "tentative" | "none";

export interface CalendarEvent {
  id: string;
  calendar: number;
  title: string | null;
  allDay: boolean;
  /** A moment in UTC, or for a whole day, the day. */
  start: string;
  /** The moment it ends, or the day after its last. */
  end: string;
  timeZone: string | null;
  location: string | null;
  busy: boolean;
  tentative: boolean;
  /** What the person has answered, or null for an event nobody asked them to. */
  answer: CalendarAnswer | null;
  repeating: boolean;
  booking: boolean;
  video: string | null;
}

export interface CalendarGuest {
  name: string | null;
  email: string | null;
  answer: CalendarAnswer;
  organizer: boolean;
  self: boolean;
  optional: boolean;
  /** For somebody at home, who they are here. */
  user?: string | null;
  /** Why their invitation couldn't be emailed, in the person's own calendar. */
  unsent?: string | null;
}

/** Somebody invited to an event of the person's own, as it's sent: somebody at home by who they are here, or anybody by their address. */
export interface GuestChoice {
  email?: string | null;
  user?: string | null;
  name?: string | null;
}

/** Somebody offered while a name is typed: at home (with a user), or from the person's mail. */
export interface GuestOffer {
  name: string | null;
  email: string | null;
  user: string | null;
}

/** An address invitations can go from. */
export interface GuestSender {
  address: string;
  name: string | null;
}

export interface CalendarEventWhole extends CalendarEvent {
  notes: { html: string; text: string } | null;
  guests: CalendarGuest[];
  link: string | null;
  /** Whether the person was asked to it and can answer from here. Missing from an older host. */
  canAnswer?: boolean;
  /** Who booked it, when it was booked through one of the person's links. */
  booked?: Booking | null;
  /** How it repeats (repeats.ts), or null when it doesn't, or in a way there are no words for. */
  repeat?: string | null;
  /** Whether it's in the person's own Uncloud calendar, to change and delete here. */
  canEdit?: boolean;
  /** Which one it was when it was read, to send with a change to it. */
  version?: string | null;
  /** The calendar one that's only in Uncloud was in before, and its service; null for one made here. */
  from?: { calendar: string; provider: string } | null;
  /** How many minutes before it starts the person is reminded of one of their own (reminding.ts). Missing from an older host. */
  reminders?: number[];
}

export interface CalendarSchedule {
  cursor: number;
  events: CalendarEvent[];
  truncated: boolean;
}

export interface CalendarChanges {
  cursor: number;
  calendars: number[];
  reset: boolean;
}

export interface GoogleStart {
  url: string;
  state: string;
  redirect: string;
}

/**
 * The colors a calendar can have: Mail's eight, then eight more. Each one's mark is drawn as `account-mark m<its place
 * here>`, and its events as `c<its place here>`.
 */
export const CALENDAR_COLORS = [...ACCOUNT_COLORS, "red", "sky", "olive", "indigo", "magenta", "brown", "lavender", "plum"] as const;
export type CalendarColor = (typeof CALENDAR_COLORS)[number];

/** The same, as they're set out to choose from: round the colors, so ones alike are side by side to tell apart. */
export const COLORS_IN_ORDER: readonly CalendarColor[] = [
  "red", "orange", "amber", "brown",
  "olive", "green", "teal", "slate",
  "sky", "blue", "indigo", "lavender",
  "purple", "magenta", "pink", "plum",
];

/** Which mark a calendar has. A color from a newer host that isn't among them is drawn as slate. */
export function calendarMark(color: string) {
  const index = CALENDAR_COLORS.indexOf(color as CalendarColor);
  return index >= 0 ? index : CALENDAR_COLORS.indexOf("slate");
}

/**
 * What the person's own Uncloud calendar is kept by (docs/calendar.md, Uncloud's own calendar). Everybody has one, and it
 * isn't an account, so there's nothing to connect or disconnect.
 */
export const isOwn = (group: Pick<CalendarGroup, "provider">) => group.provider === "uncloud";

/** The day the person's weeks start on, or null until they've said. */
export type WeekStart = "sunday" | "monday" | null;

/** An account as the screens name it: its address, or for a calendar kept by a link, what it's called. */
export function accountTitle(account: Pick<CalendarAccount, "name" | "address">, calendars: readonly CalendarView[] = []) {
  return account.name ?? (account.address.includes("@") ? account.address : (calendars[0]?.name ?? account.address));
}

/** How an account's copy is getting on, in a few words. */
export function copyWords(copy: CalendarAccount["copy"]) {
  switch (copy.state) {
    case "starting":
      return "Starting…";
    case "copying":
      return copy.events > 0 ? `Copying, ${copy.events.toLocaleString()} ${copy.events === 1 ? "event" : "events"} so far` : "Copying…";
    case "current":
      return "Up to date";
    case "failed":
      return copy.problem ?? "Couldn’t be read. Uncloud will try again.";
    case "signin":
      return copy.problem ?? "Has to be connected again";
    case "stopped":
      return copy.problem ?? "Stopped";
  }
}

/** An address to open, if it's one for the web: events are written by anybody. */
export function webAddress(text: string | null | undefined): URL | null {
  if (!text) return null;
  try {
    const url = new URL(text);
    return url.protocol === "https:" || url.protocol === "http:" ? url : null;
  } catch {
    return null;
  }
}

/** The most requests one look at the schedule makes when the host can't expand all of it at once. */
const MOST_PARTS = 16;

/**
 * What's on from one day to another, the second not included. A range the host had to cut short, with
 * events that repeat very often, is asked for again in halves, down to single days; still cut short
 * after that, it says so.
 */
export async function scheduleBetween(from: string, to: string, zone: string, signal?: AbortSignal): Promise<CalendarSchedule> {
  let asked = 0;
  const read = async (start: string, end: string): Promise<CalendarSchedule> => {
    asked += 1;
    const query = new URLSearchParams({ from: start, to: end, zone });
    const whole = await api<CalendarSchedule>(`/calendar/events?${query}`, { signal });
    const days = daysBetween(start, end);
    if (!whole.truncated || days <= 1 || asked + 2 > MOST_PARTS) return whole;
    const middle = addDays(start, Math.ceil(days / 2));
    const earlier = await read(start, middle);
    const later = await read(middle, end);
    const seen = new Set<string>();
    return {
      // From before any of it was read, so nothing that changed meanwhile is missed.
      cursor: whole.cursor,
      events: [...earlier.events, ...later.events, ...whole.events].filter((event) => !seen.has(event.id) && seen.add(event.id)),
      truncated: earlier.truncated || later.truncated,
    };
  };
  return read(from, to);
}
