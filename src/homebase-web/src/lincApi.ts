import { ownApi } from "./api";

/** One of the Ask Lincs somebody has connected, by what they call it. */
export interface LincConnection {
  id: string;
  name: string;
}

/** Somebody's money as Ask Linc last had it (docs/home.md, Ask Linc). Anything null isn't known, which isn't zero. */
export interface LincSummary {
  currency: string;
  netWorth: number | null;
  /** The kinds of balance net worth is missing. */
  leavesOut: ("cash" | "investments" | "debt")[];
  cash: number | null;
  investments: number | null;
  /** What's owed, above zero. */
  debt: number | null;
  homeValue: number | null;
  /** When the oldest of it is from, where that's long enough ago to say. */
  old: string | null;
  /** Whether something couldn't be read, so that accounts may be missing. */
  missing: boolean;
  /** Whether a bank has to be connected again in Ask Linc. */
  reconnect: boolean;
  change: { amount: number; days: number } | null;
  points: { day: string; netWorth: number }[];
  accounts: LincAccount[];
  /** Total accounts in the provider response, including those omitted from the displayed list. */
  accountCount?: number;
}

export interface LincAccount {
  id: string;
  name: string | null;
  institution: string | null;
  group: string;
  balance: number | null;
  currency: string | null;
  old: string | null;
}

export interface LincTransactions {
  old: string | null;
  missing: boolean;
  transactions: LincTransaction[];
}

export interface LincTransaction {
  id: string;
  day: string;
  name: string | null;
  /** Above zero for what came in, below for what went out. */
  amount: number | null;
  currency: string | null;
  category: string | null;
}

/** Why there's nothing to show, or "ready" with what there is. */
export interface LincAnswer<T> {
  state: "unset" | "refused" | "unverified" | "empty" | "ready";
  said: T | null;
  /** The last successful read, when the most recent refresh failed. */
  cachedAt?: string | null;
  /** The name that goes with this answer, when there is more than one connection. */
  called?: string | null;
}

// Asked for as whoever's page it is, for the host to refuse if somebody else is signed in by then.
export const readLinc = (id: string, signal: AbortSignal) => ownApi<LincAnswer<LincSummary>>(`/home/linc/${id}`, { signal });
export const readLincTransactions = (id: string, signal: AbortSignal) =>
  ownApi<LincAnswer<LincTransactions>>(`/home/linc/${id}/transactions`, { signal });

interface Connections {
  connections: LincConnection[];
}

export const addLinc = (key: string, name: string, connectionId: string) =>
  ownApi<Connections & { added: string }>("/home/linc", { method: "POST", body: JSON.stringify({ key, name, connectionId }) });
/** Another name for one, another key, or both. Whichever's empty stays as it was. */
export const changeLinc = (id: string, key: string, name: string) =>
  ownApi<Connections>(`/home/linc/${id}`, { method: "PUT", body: JSON.stringify({ key, name }) });
export const disconnectLinc = (id: string) => ownApi<Connections>(`/home/linc/${id}`, { method: "DELETE" });

/** An amount in its own currency, or as a plain number where that isn't known. */
export function money(amount: number, currency: string | null, { cents = false, signed = false, covered = false } = {}): string {
  const digits = cents ? 2 : 0;
  const value = covered ? 0 : Math.abs(amount);
  const options = { minimumFractionDigits: digits, maximumFractionDigits: digits };
  let said: string;
  try {
    said = value.toLocaleString(undefined, currency ? { ...options, style: "currency", currency } : options);
  } catch {
    // Something that isn't a currency.
    said = `${value.toLocaleString(undefined, options)} ${currency}`;
  }
  // As many dots whatever it is, or they'd say how much.
  if (covered) return said.replace(/\p{Nd}(.*\p{Nd})?/u, "••••••");
  // What rounds to nothing isn't above or below it.
  return Math.round(value * 10 ** digits) === 0 ? said : amount < 0 ? `−${said}` : signed ? `+${said}` : said;
}

const key = (userId: string) => `uncloud.linc.covered.${userId}`;
const listeners = new Set<() => void>();
/** Where this browser can't keep it, for as long as the page is open. */
const kept = new Map<string, boolean>();

/** Whether amounts are covered in this browser, in every one of the widgets. */
export function isCovered(userId: string): boolean {
  try {
    const said = window.localStorage.getItem(key(userId));
    if (said !== null) return said === "yes";
  } catch {
    // As it was last left.
  }
  return kept.get(userId) ?? false;
}

export function cover(userId: string, covered: boolean) {
  kept.set(userId, covered);
  try {
    window.localStorage.setItem(key(userId), covered ? "yes" : "no");
  } catch {
    // Kept for as long as the page is open.
  }
  for (const listener of listeners) listener();
}

export function subscribeCovered(listener: () => void) {
  listeners.add(listener);
  window.addEventListener("storage", listener);
  return () => {
    listeners.delete(listener);
    window.removeEventListener("storage", listener);
  };
}
