import type { CalendarEventWhole, GuestChoice } from "./calendarApi";
import { guestKey } from "./CalendarGuests";
import { inOrder, sameReminders } from "./reminding";
import { isCallLink } from "./callApi";
import { addDays, dayOf, daysBetween, elsewhereWords, zoneHere, zoneWords } from "./calendarTime";
import { followDay } from "./repeats";

/**
 * An event of the person's own Uncloud calendar while it's being made or changed (docs/calendar.md, Uncloud's own
 * calendar), by the clock in its zone: days as "2026-12-16" and times as "14:00".
 */
export interface Draft {
  title: string;
  allDay: boolean;
  day: string;
  time: string;
  /** Its last day, which for one that isn't all day is the day it ends on. */
  endDay: string;
  endTime: string;
  /** Whose clock that's by: the one here, but for an event that repeats and was made elsewhere, whose days are the ones there. */
  zone: string;
  /** How it repeats (repeats.ts), or null when it doesn't. */
  repeat: string | null;
  location: string;
  /** Whether it has a call of Uncloud's own: the one its location is a link to, or, with none, a new one the host makes. */
  call: boolean;
  notes: string;
  busy: boolean;
  /** How many minutes before it starts to be reminded of it (reminding.ts): none for not at all, and null for as new events usually are, which the host knows. */
  reminders: readonly number[] | null;
  /** Who's invited, but for the person (CalendarGuests.tsx). */
  guests: readonly GuestChoice[];
  /** Where their invitations go from, or null for where they went from before, or the first there is. */
  from: string | null;
}

/** How an event from another calendar repeats, when there are no words for it here: it's left as it is, or said afresh. */
export const UNSAID = "UNSAID";

/** Which of a repeating event's times something is done to: one, that and every later one, or all of them. */
export type Which = "one" | "later" | "all";

const DAY = 24 * 60;
const minutesOf = (time: string) => Number(time.slice(0, 2)) * 60 + Number(time.slice(3, 5));
const timeAt = (minutes: number) => `${String(Math.floor(minutes / 60)).padStart(2, "0")}:${String(minutes % 60).padStart(2, "0")}`;

/** A day and a time so many minutes on from midnight at the start of another day. */
function from(day: string, minutes: number) {
  const days = Math.floor(minutes / DAY);
  return { day: addDays(day, days), time: timeAt(minutes - days * DAY) };
}

/** A new event, an hour long, so many minutes into a day, with the reminders new ones usually have. */
export function draftAt(day: string, minutes: number, reminders: Draft["reminders"] = []): Draft {
  const end = from(day, minutes + 60);
  return { title: "", allDay: false, day, time: timeAt(minutes), endDay: end.day, endTime: end.time, zone: zoneHere(), repeat: null, location: "", call: false, notes: "", busy: true, reminders, guests: [], from: null };
}

/** A new event on the day being looked at: at the next hour if that's today, or else in the morning. */
export function draftOn(day: string, now = new Date(), reminders: Draft["reminders"] = []): Draft {
  if (day !== dayOf(now)) return draftAt(day, 9 * 60, reminders);
  return draftAt(day, Math.min(now.getHours() + 1, 23) * 60, reminders);
}

const clockHere = (moment: string) => {
  const date = new Date(moment);
  return { day: dayOf(date), time: timeAt(date.getHours() * 60 + date.getMinutes()) };
};

/** What the clock in a zone says at a moment, or null for a zone this browser doesn't know. */
function clockIn(zone: string) {
  if (zone === zoneHere()) return null;
  try {
    const format = new Intl.DateTimeFormat("en-US", {
      timeZone: zone, calendar: "gregory", numberingSystem: "latn", hourCycle: "h23",
      year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit",
    });
    return (moment: string) => {
      const parts = Object.fromEntries(format.formatToParts(new Date(moment)).map(({ type, value }) => [type, value]));
      return { day: `${parts.year}-${parts.month}-${parts.day}`, time: `${parts.hour}:${parts.minute}` };
    };
  } catch {
    return null;
  }
}

/** Whose clock it's by, to say beside its times, when that isn't the one here: "Los Angeles". */
export function draftPlace(draft: Draft, event: CalendarEventWhole | null): string | null {
  return !draft.allDay && draft.zone !== zoneHere() && event && elsewhereWords(event) ? zoneWords(draft.zone) : null;
}

/** An event that's there, to change. */
export function draftOf(event: CalendarEventWhole): Draft {
  const words = {
    title: event.title ?? "",
    repeat: event.repeat ?? (event.repeating ? UNSAID : null),
    location: event.location ?? "",
    call: isCallLink(event.location),
    notes: event.notes?.text ?? "",
    busy: event.busy,
    reminders: event.reminders ?? [],
    guests: event.guests.filter((guest) => !guest.organizer && !guest.self).map((guest) => ({ email: guest.email, user: guest.user ?? null, name: guest.name })),
    from: event.guests.find((guest) => guest.organizer)?.email ?? null,
  };
  if (event.allDay) {
    const morning = draftAt(event.start, 9 * 60);
    return { ...morning, ...words, allDay: true, endDay: addDays(event.end, -1), endTime: morning.endTime };
  }
  const there = event.repeating && event.timeZone ? clockIn(event.timeZone) : null;
  const [start, end] = [event.start, event.end].map(there ?? clockHere);
  return { ...words, allDay: false, day: start.day, time: start.time, endDay: end.day, endTime: end.time, zone: there ? event.timeZone! : zoneHere() };
}

/** It, starting at another time: it's as long as it was, and goes by its new day where it went by the old one. */
export function startingAt(draft: Draft, day: string, time = draft.time): Draft {
  const length = daysBetween(draft.day, draft.endDay) * DAY + minutesOf(draft.endTime) - minutesOf(draft.time);
  const end = from(day, minutesOf(time) + length);
  return {
    ...draft,
    day,
    time,
    endDay: draft.allDay ? addDays(day, daysBetween(draft.day, draft.endDay)) : end.day,
    endTime: end.time,
    repeat: followDay(draft.repeat, draft.day, day),
  };
}

/** Why it can't be kept as it is, or null when it can. */
export function draftProblem(draft: Draft): string | null {
  const ends = draft.allDay ? draft.endDay >= draft.day : draft.endDay > draft.day || (draft.endDay === draft.day && draft.endTime > draft.time);
  return ends ? null : "It has to end after it starts.";
}

/** When it is, as the host takes it. */
const when = (draft: Draft) =>
  draft.allDay
    ? { allDay: true, start: draft.day, end: addDays(draft.endDay, 1) }
    : { allDay: false, start: `${draft.day}T${draft.time}`, end: `${draft.endDay}T${draft.endTime}`, zone: draft.zone };

/** Whether the host is to make it a call, whose link is then its location. */
const newCall = (draft: Draft) => draft.call && !draft.location;

/** All of a new one. */
export const draftBody = (id: string, draft: Draft) => ({
  id,
  title: draft.title,
  ...(newCall(draft) ? { call: true } : { location: draft.location }),
  notes: draft.notes,
  busy: draft.busy,
  repeat: draft.repeat ?? "",
  ...(draft.reminders && { reminders: inOrder(draft.reminders) }),
  ...(draft.guests.length > 0 && { guests: draft.guests, ...(draft.from && { from: draft.from }) }),
  ...when(draft),
});

/**
 * Whether its guests are Uncloud's to tell, having been invited from here: not those of one kept from another calendar,
 * who were asked from there.
 */
export const invitedHere = (event: CalendarEventWhole) =>
  !event.guests.some((guest) => !guest.self) || event.guests.some((guest) => guest.organizer && guest.self && guest.user);

/** Whether two lists have the same people in them. */
export const sameGuests = (one: readonly GuestChoice[], other: readonly GuestChoice[]) =>
  one.map(guestKey).sort().join() === other.map(guestKey).sort().join();

/** Those invited now who weren't, who are sent an invitation. */
export const newGuests = (draft: Draft, was: Draft | null) => draft.guests.filter((guest) => !was?.guests.some((each) => guestKey(each) === guestKey(guest)));

/** What guests would see that's changed: when it is and how it repeats, what it's called, where, and its notes. */
export function seenChanges(draft: Draft, was: Draft) {
  const changes = draftChanges(draft, was);
  return ["title", "location", "call", "notes", "start", "repeat"].some((key) => key in changes);
}

/** Whether somebody has changed how it repeats, rather than only the day it goes by. */
export const repeatsOtherwise = (draft: Draft, was: Draft) => draft.repeat !== followDay(was.repeat, was.day, draft.day);

/**
 * Only what's been changed of one that's there. When it is stays in its own time zone unless that's what changed, so a
 * repeating event made in another one isn't moved to this one's clock by being given a new name.
 */
export function draftChanges(draft: Draft, was: Draft) {
  const changed = (key: keyof Draft) => draft[key] !== was[key];
  const often = repeatsOtherwise(draft, was);
  // How it repeats is by the days its times are on, so one that's starting to goes with them.
  const moved = changed("allDay") || changed("day") || changed("endDay") || (!draft.allDay && (changed("time") || changed("endTime") || (often && was.repeat === null)));
  return {
    ...(changed("title") && { title: draft.title }),
    ...(newCall(draft) ? !newCall(was) && { call: true } : (changed("location") || newCall(was)) && { location: draft.location }),
    ...(changed("notes") && { notes: draft.notes }),
    ...(changed("busy") && { busy: draft.busy }),
    // All day, or no longer, the same minutes mean something else.
    ...(draft.reminders && (changed("allDay") || !sameReminders(draft.reminders, was.reminders)) && { reminders: inOrder(draft.reminders) }),
    ...(!sameGuests(draft.guests, was.guests) && { guests: draft.guests }),
    ...(draft.from !== was.from && draft.from && { from: draft.from }),
    ...(often && { repeat: draft.repeat ?? "" }),
    ...(moved && when(draft)),
  };
}

/** Changes made after a create was sent. Null means the same part changed on the server. */
export function retryDraftChanges(draft: Draft, submitted: Draft, current: Draft) {
  const changes: Partial<ReturnType<typeof draftBody> & { call: boolean; location: string }> = draftChanges(draft, submitted);
  // The call it was given is the one that was asked for, whatever its link turned out to be.
  if (newCall(submitted) && current.call) current = { ...current, location: "" };
  if ("call" in changes && current.location !== submitted.location) return null;
  const line = (value: string) => value.replace(/\p{Cc}/gu, " ").split(" ").filter(Boolean).join(" ");
  const notes = (value: string) => value.replace(/\r\n?/g, "\n").replace(/\p{Cc}/gu, (char) => char === "\n" || char === "\t" ? char : "").trim();
  for (const key of ["title", "location", "notes", "busy", "reminders", "guests"] as const) {
    if (!(key in changes)) continue;
    // Changing their mind about the call takes it off, even for nowhere at all.
    if (key === "location" && newCall(submitted) && !draft.call && current.call) continue;
    const value = (of: Draft) => key === "busy" ? of.busy : key === "reminders" ? `${of.allDay} ${inOrder(of.reminders ?? []).join()}`
      : key === "guests" ? of.guests.map(guestKey).sort().join() : (key === "notes" ? notes : line)(of[key]);
    if (value(current) === value(draft)) delete changes[key];
    // Sent as new events usually are, whatever it has is the host's doing and nobody's change.
    else if (key === "reminders" && submitted.reminders === null) continue;
    else if (value(current) !== value(submitted)) return null;
  }
  if ("start" in changes || "repeat" in changes) {
    // A rule and its dates are changed together so a retry can't apply a rule to somebody else's new start date.
    const schedule = (of: Draft) => JSON.stringify([of.repeat, when(of)]);
    if (schedule(current) === schedule(draft)) {
      delete changes.repeat;
      delete changes.allDay;
      delete changes.start;
      delete changes.end;
      delete changes.zone;
    } else if (schedule(current) !== schedule(submitted)) return null;
  }
  return changes;
}

/** How many minutes into its day one starts, and ends, for drawing it: cut off at midnight when it goes on past it. */
export function draftSlot(draft: Draft) {
  const starts = minutesOf(draft.time);
  return { starts, ends: draft.endDay > draft.day ? DAY : Math.max(minutesOf(draft.endTime), starts + 30) };
}
