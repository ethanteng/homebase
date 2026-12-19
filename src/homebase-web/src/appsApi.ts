import type { AccountColor } from "./mailApi";

/** What /api/apps answers with (docs/connected-apps.md): the apps somebody has let read their mail. */

export interface ConnectedApps {
  /** Whether apps can be connected here at all, which is an administrator's to say. */
  on: boolean;
  /** Whether this person has Mail, which is all an app can read. */
  mail: boolean;
  /** What's given to an app to connect it. */
  address: string;
  /** Whether that's open to the internet, where Claude and ChatGPT ask from. */
  reachable: boolean;
  apps: ConnectedApp[];
}

export interface ConnectedApp {
  id: string;
  name: string;
  /** The site it's from. */
  host: string;
  connectedAt: string;
  usedAt: string | null;
  /** How many mail accounts it can read. */
  accounts: number;
}

export interface AppAccount {
  id: string;
  address: string;
  service: string;
  color: AccountColor;
  on: boolean;
}

/** Something an app did: searched, read a conversation, or had a message held back from it. */
export interface AppActivity {
  at: string;
  kind: "search" | "read" | "held";
  what: string;
  detail: string;
}

export interface ConnectedAppDetail extends Omit<ConnectedApp, "accounts"> {
  accounts: AppAccount[];
  activity: AppActivity[];
}

/** An app asking to be let in; or, when it asked wrongly, where to send the browser for it to hear so. */
export type AppAsk =
  | { back: string }
  | { name: string; host: string; onThisComputer: boolean; mail: boolean; accounts: AppAccount[] };

export interface HostApps {
  on: boolean;
  reachable: boolean;
  /** Who has connected an app. Not which, nor what it reads. */
  people: string[];
}

/** Where an app sends somebody to ask them: the page is this question alone. */
export const isConnectRoute = (path: string) => /^\/connect\/?$/.test(path);

/** An app's mark: its first letter, on a color of its own for the ones people know. */
export const appTone = (host: string) =>
  host === "claude.ai" || host === "claude.com" ? "warm" : host === "chatgpt.com" ? "green" : "blue";

const startOfDay = (date: Date) => new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime();

/** A day as it's said beside what happened on it: Today, Yesterday, December 9, or December 9, 2025. */
export function dayOf(time: string, now = new Date()) {
  const date = new Date(time);
  const days = Math.round((startOfDay(now) - startOfDay(date)) / 86_400_000);
  if (days === 0) return "Today";
  if (days === 1) return "Yesterday";
  return date.toLocaleDateString(undefined, {
    month: "long",
    day: "numeric",
    year: date.getFullYear() === now.getFullYear() ? undefined : "numeric",
  });
}

/** The same in the middle of a sentence. */
export function onDay(time: string) {
  const day = dayOf(time);
  return day === "Today" || day === "Yesterday" ? day.toLowerCase() : day;
}

export const usedWords = (usedAt: string | null) => (usedAt ? `Used ${onDay(usedAt)}` : "Not used yet");

export function activityWords({ kind, what }: AppActivity) {
  return kind === "search" ? `Searched ${what}` : kind === "read" ? `Read “${what}”` : `Held back “${what}”`;
}
