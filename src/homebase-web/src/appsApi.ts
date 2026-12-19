import type { AccountColor } from "./mailApi";

/** What /api/apps answers with (docs/connected-apps.md): the apps somebody has let use something of theirs. */

/** What an app may do with notes, and what it may look for in files. */
export type AppNotes = "none" | "read" | "change";
export type AppFiles = "none" | "names" | "contents";

export interface ConnectedApps {
  /** Whether apps can be connected here at all, which is an administrator's to say. */
  on: boolean;
  /** Whether this person has Mail, for an app to read. */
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
  notes?: AppNotes;
  files?: AppFiles;
}

export interface AppAccount {
  id: string;
  address: string;
  service: string;
  color: AccountColor;
  on: boolean;
}

/** Some of a line's words: there before and after, put in, or taken out. */
export interface DiffWords {
  text: string;
  op?: "+" | "-";
}

export interface DiffLine {
  /** Which of the note's lines it is, or for one that's gone, the one it was ahead of (Homebase.Core/Notes/NoteDiff). */
  at: number;
  words: DiffWords[];
  gone?: boolean;
  /** Whether its box is ticked, for a line of a checklist. */
  box?: boolean;
  /** Whether it's only what the line is that's different, and not what it says: a heading now, or ticked. */
  marked?: boolean;
  /** Changes to link destinations, pictures and task schedules. */
  details?: DiffWords[];
}

export interface AppDiff {
  lines: DiffLine[];
  /** How many more lines are different. */
  more?: number;
}

/** Something an app did: searched, read something, had something held back from it, or changed something. */
export interface AppActivity {
  at: string;
  kind: "search" | "read" | "held" | "made" | "changed" | "deleted" | "moved" | "book-made" | "book-named" | "book-deleted";
  what: string;
  detail: string;
  area?: "mail" | "notes" | "files";
  /** For a change: what was different, and whether it's been undone. */
  change?: { id: string; undone: boolean; diff: AppDiff | null } | null;
}

export interface ConnectedAppDetail extends Omit<ConnectedApp, "accounts"> {
  accounts: AppAccount[];
  /** Folders in My files it's kept out of. */
  leftOut?: string[];
  activity: AppActivity[];
}

/** What an app did to a note last, for the line over it. */
export interface AppOnNote {
  id: string;
  name: string;
  host: string;
  at: string;
  kind: "made" | "changed";
  undone: boolean;
  diff: AppDiff | null;
}

/** An app asking to be let in; or, when it asked wrongly, where to send the browser for it to hear so. */
export type AppAsk =
  | { back: string }
  | {
      name: string;
      host: string;
      onThisComputer: boolean;
      mail: boolean;
      accounts: AppAccount[];
      /** What it was let use the last time, for one that's back. */
      notes?: AppNotes;
      files?: AppFiles;
      leftOut?: string[];
    };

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

/** What an app may use, in a few words: “2 mail accounts, notes and files”. */
export function usesWords({ accounts, notes, files }: ConnectedApp) {
  const uses = [
    accounts === 0 ? null : accounts === 1 ? "1 mail account" : `${accounts} mail accounts`,
    !notes || notes === "none" ? null : "notes",
    !files || files === "none" ? null : "files",
  ].filter((one): one is string => one !== null);
  if (uses.length === 0) return "Can’t use anything";
  const said = uses.length === 1 ? uses[0] : `${uses.slice(0, -1).join(", ")} and ${uses[uses.length - 1]}`;
  return said[0].toUpperCase() + said.slice(1);
}

export function activityWords({ kind, what, area, detail }: Pick<AppActivity, "kind" | "what" | "area" | "detail">) {
  switch (kind) {
    case "search":
      // With words it looked for, where; without, what it says is where.
      return what.startsWith("“") ? `Searched ${area ?? "mail"} for ${what}` : `Searched ${what}`;
    case "read":
      return `Read “${what}”`;
    case "held":
      return `Held back “${what}”`;
    case "made":
      return `Made “${what}”`;
    case "changed":
      return `Changed “${what}”`;
    case "deleted":
      return `Deleted “${what}”`;
    case "moved":
      return `Moved “${what}”`;
    case "book-made":
      return `Made the notebook “${what}”`;
    case "book-named":
      // What it was called is said with it, and not under it as where something is.
      return `Renamed the notebook “${detail}” to “${what}”`;
    case "book-deleted":
      return `Deleted the notebook “${what}”`;
  }
}
