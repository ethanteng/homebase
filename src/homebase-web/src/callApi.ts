import { createContext } from "react";
import { api } from "./api";

/** What calls answer with (docs/calls.md): /api/calls for the household, and /api/call for a call's own page. */

export interface CallNow {
  title: string;
  path: string;
  startedAt: string;
  people: string[];
}

export interface CallToday {
  id: string;
  title: string | null;
  allDay: boolean;
  start: string;
  end: string;
  path: string;
  /** Who else is invited. */
  with: string[];
  /** How many are on it now. */
  on: number;
}

export interface CallRoom {
  id: string;
  /** Null for the person's own until they give it a name. */
  name: string | null;
  own: boolean;
  /** Whether guests ask to be let in. */
  ask: boolean;
  path: string;
  link: string;
  on: number;
  /** Who's asking to be let in, by name. */
  waiting: string[];
}

export interface CallsPage {
  /** What every link here starts with. */
  at: string;
  /** Whether anybody outside the house can open one. */
  reachable: boolean;
  now: CallNow[];
  today: CallToday[];
  rooms: CallRoom[];
}

/** Where a call is, from its page's address: a conversation's, or whatever link leads to it. */
export type CallRoute = { chat: string } | { path: string };

export function callRoute(pathname: string): CallRoute | null {
  const chat = /^\/call\/chat\/([0-9a-f]{32})\/?$/.exec(pathname);
  if (chat) return { chat: chat[1] };
  const path = /^\/call\/([A-Za-z0-9_-]{1,60})\/?$/.exec(pathname);
  return path ? { path: path[1] } : null;
}

export const chatCallPath = (conversation: string) => `/call/chat/${conversation}`;

/** What links to calls here start with, while an administrator has them on; null while they're off. */
export const CallsContext = createContext<string | null>(null);

/**
 * Where on this page's own address a link to a call here leads, so whoever is signed in is themself on it, wherever links
 * are opened from outside. Null for any other link, another Uncloud's among them.
 */
export function callPath(link: string | null | undefined, at: string | null): string | null {
  const found = /^(https?:\/\/[^/\s]+)(\/call\/[A-Za-z0-9_-]{22})\/?$/.exec(link?.trim() ?? "");
  return found && (found[1] === at || found[1] === window.location.origin) ? found[2] : null;
}

/** Whether that's all some words are: the link to a call, of this Uncloud or another. */
export const isCallLink = (text: string | null | undefined) => /^https?:\/\/[^/\s]+\/call\/[A-Za-z0-9_-]{22}\/?$/.test(text?.trim() ?? "");

export interface CallAbout {
  title: string;
  /** What they'll be called, or null for somebody who has to say. */
  name: string | null;
  guest: boolean;
  /** Whether they'll have to be let in. */
  ask: boolean;
  link: string | null;
}

export type CallAnswer =
  | { state: "in"; ticket: string; id: string; url: string; pass: string; key: string }
  | { state: "asking" | "early"; ticket: string }
  | { state: "away" };

export interface CallPerson {
  id: string;
  name: string;
  guest: boolean;
}

export interface CallView {
  state: "on" | "over" | "removed" | "left";
  version: number;
  people: CallPerson[];
  /** Who's asking to be let in, for the household. */
  knocking: { id: string; name: string }[];
  /** When it ends, once only guests are on it. */
  endsAt: string | null;
}

const at = (route: CallRoute) => ("chat" in route ? `/chat/conversations/${route.chat}/call` : `/call/at/${route.path}`);
const send = <T>(path: string, body: object, signal?: AbortSignal) => api<T>(path, { method: "POST", body: JSON.stringify(body), signal });

export const aboutCall = (route: CallRoute, signal?: AbortSignal) => api<CallAbout>(at(route), { signal });
export const joinCall = (route: CallRoute, name: string | null) => send<CallAnswer>(`${at(route)}/join`, { name });
export const waitForCall = (route: CallRoute, ticket: string, signal: AbortSignal) => send<CallAnswer>(`${at(route)}/wait`, { ticket }, signal);
export const beat = (ticket: string, version: number, signal: AbortSignal) => send<CallView>("/call/beat", { ticket, version }, signal);
export const joinAgain = (ticket: string) => send<CallAnswer & { state: "in" }>("/call/again", { ticket });
export const answerKnock = (ticket: string, id: string, letIn: boolean) => send("/call/answer", { ticket, id, letIn });
export const removeFromCall = (ticket: string, id: string) => send("/call/remove", { ticket, id });

/** Said on the way out, which can be as the page closes. */
export function leaveCall(ticket: string, waiting = false) {
  void fetch(`/api/call/${waiting ? "give-up" : "leave"}`, {
    method: "POST",
    keepalive: true,
    credentials: "same-origin",
    headers: { "Content-Type": "application/json", "X-Homebase-Request": "1" },
    body: JSON.stringify({ ticket }),
  }).catch(() => {});
}

/** How long a call has been going: "6 min", "1 hr 5 min". */
export function sinceWords(startedAt: string, now = Date.now()) {
  const minutes = Math.max(0, Math.floor((now - new Date(startedAt).getTime()) / 60_000));
  if (minutes < 1) return "just started";
  if (minutes < 60) return `${minutes} min`;
  return `${Math.floor(minutes / 60)} hr${minutes % 60 ? ` ${minutes % 60} min` : ""}`;
}
