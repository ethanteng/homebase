/** What booking answers with (docs/calendar.md, The API): /api/book for bookers, and /api/calendar for whoever is booked. */

/** Where a meeting is: a Google Meet, a call of Uncloud's own, another call, a place, or a call to the booker. */
export interface BookingPlace {
  kind: "meet" | "video" | "place" | "phone" | "call";
  /** The place or the number; a call's address only once it's booked. */
  text: string | null;
}

export interface BookingPerson {
  with: string;
  /** Their part of the address as it is now, which the one opened may have been before. */
  path: string;
  types: { path: string; name: string; about: string; minutes: number; place: BookingPlace }[];
}

export interface BookingQuestion {
  id: string;
  label: string;
  long: boolean;
  required: boolean;
}

export interface BookingOffer {
  with: string;
  person: string;
  path: string;
  name: string;
  about: string;
  minutes: number;
  place: BookingPlace;
  zone: string;
  questions: BookingQuestion[];
  /** The most who can be invited, whoever books among them. */
  invitees: number;
  /** The first time there is, or null when there's none. */
  next: string | null;
  /** The last day it can be booked on. */
  until: string;
}

/** A booking, as its booker sees it. */
export interface BookedMeeting {
  with: string;
  type: string;
  about: string;
  start: string;
  end: string;
  place: BookingPlace;
  zone: string;
  name: string;
  email: string;
  /** Everybody else who's invited, by their addresses. */
  others: string[];
  state: "booked" | "cancelled" | "past";
  cancelledBy: "booker" | "person" | null;
  reason: string | null;
  movable: boolean;
  /** Whether it can be cancelled from here: not once the person has made it repeat, or its calendar has gone. */
  cancellable: boolean;
  manage: string | null;
  /** Whether its calendar has emailed them an invitation, which one booked into an Uncloud calendar hasn't. Missing from an older host, which has. */
  invited?: boolean;
}

/** A booking, as the person it's with sees it. */
export interface Booking {
  id: string;
  type: string;
  start: string;
  end: string;
  name: string;
  email: string;
  /** Everybody else the booker invited, by their addresses. */
  others: string[];
  phone: string | null;
  answers: { question: string; answer: string }[];
  state: "booked" | "cancelled";
  cancelledBy: "booker" | "person" | null;
  reason: string | null;
  /** What to open it in the schedule by, while it's there. */
  event: string | null;
  /** The calendars its time was to be blocked out on and hasn't been, having gone wrong. */
  unblocked: string[];
  /** Whether the booker is emailed about it, its being cancelled included. Missing from an older host, where they are. */
  invited?: boolean;
}

export interface MeetingSpan {
  from: string;
  to: string;
}

export interface MeetingSettings {
  name: string;
  about: string;
  minutes: number;
  where: "meet" | "address" | "phone" | "call";
  address: string;
  zone: string;
  hours: (MeetingSpan & { day: string })[];
  days: { date: string; hours: MeetingSpan[] }[];
  /** The calendars it can't be booked over, or null for those marked busy. */
  busy: number[] | null;
  /** Whether what's booked blocks out its time on those calendars too. */
  block: boolean;
  calendar: number;
  before: number;
  after: number;
  notice: number;
  ahead: number;
  most: number | null;
  every: number | null;
  /** The most people one booking can invite. */
  invitees: number;
  questions: BookingQuestion[];
  listed: boolean;
  on: boolean;
}

export interface MeetingType extends MeetingSettings {
  id: string;
  path: string;
  /** Its whole address, once the person has a name for theirs. */
  link: string | null;
  problem: string | null;
}

export interface BookingName {
  /** Their part of every link. */
  name: string | null;
  /** What bookers see them called, or null when there's nothing to call them yet. */
  shown: string | null;
  suggestion: string | null;
  /** What every link here starts with. */
  at: string;
  /** Whether anybody outside the house can open one. */
  reachable: boolean;
}

/** Where a booking page is: a person's, one thing to book, or a booker's own booking. */
export type BookingRoute = { page: "person"; name: string } | { page: "type"; name: string; type: string } | { page: "manage"; token: string };

export function bookingRoute(pathname: string): BookingRoute | null {
  const parts = /^\/book\/([^/]+)(?:\/([^/]+))?\/?$/.exec(pathname);
  if (!parts) return null;
  // Typed or read out, an address can come with capitals; a booker's own link is as it was made.
  if (parts[1] === "manage") return parts[2] ? { page: "manage", token: parts[2] } : null;
  const name = parts[1].toLowerCase();
  return parts[2] ? { page: "type", name, type: parts[2].toLowerCase() } : { page: "person", name };
}

/** "45 min", "1 hr", "1 hr 30 min". */
export function lengthWords(minutes: number) {
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  return [hours > 0 && `${hours} hr`, rest > 0 && `${rest} min`].filter(Boolean).join(" ") || "0 min";
}

export function placeWords(place: BookingPlace) {
  if (place.kind === "meet") return "Google Meet";
  if (place.kind === "video" || place.kind === "call") return "Video call";
  if (place.kind === "phone") return place.text ?? "Phone call";
  return place.text ?? "";
}

/** An id for one booking, the same each time it's sent, so it's booked once. A page opened over http has no randomUUID. */
export function newRequest() {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  return [...bytes].map((byte) => byte.toString(16).padStart(2, "0")).join("");
}

// Days and times wherever the booker says they are, which needn't be where their browser is.

const formats = new Map<string, Intl.DateTimeFormat>();
function format(zone: string, options: Intl.DateTimeFormatOptions, language?: string) {
  const key = `${language ?? ""} ${zone} ${JSON.stringify(options)}`;
  let made = formats.get(key);
  if (!made) formats.set(key, (made = new Intl.DateTimeFormat(language, { ...options, timeZone: zone })));
  return made;
}

/** The day a moment falls on there, as "2026-12-14". */
export function dayIn(moment: string, zone: string) {
  const parts = format(zone, { year: "numeric", month: "2-digit", day: "2-digit", calendar: "gregory", numberingSystem: "latn" }, "en-US").formatToParts(new Date(moment));
  const part = (type: string) => parts.find((each) => each.type === type)!.value;
  return `${part("year")}-${part("month")}-${part("day")}`;
}

export const timeIn = (moment: string, zone: string) => format(zone, { hour: "numeric", minute: "2-digit" }).format(new Date(moment));

/** "Monday, December 14, 2026", and "10:00 – 10:30 AM". */
export function whenIn(start: string, end: string, zone: string): [string, string] {
  const day = format(zone, { weekday: "long", month: "long", day: "numeric", year: "numeric" });
  const time = format(zone, { hour: "numeric", minute: "2-digit" });
  return [day.format(new Date(start)), time.formatRange(new Date(start), new Date(end))];
}

/** Every time zone this browser knows, with these among them whether or not it does. */
export function zones(...others: string[]) {
  const known = typeof Intl.supportedValuesOf === "function" ? Intl.supportedValuesOf("timeZone") : [];
  return [...new Set([...known, ...others])].sort();
}
