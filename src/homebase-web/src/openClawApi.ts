import { ownApi, SignedOutError } from "./api";
import { newId } from "./ids";

/** The computer somebody's OpenClaw is on, and whether it's in touch. */
export interface ClawLink {
  name: string;
  here: boolean;
  seenAt: string;
}

/** Something said, by them or by it, or a command it won't run until they say (docs/openclaw.md). */
export interface ClawMessage {
  number: number;
  id: string;
  kind: "mine" | "reply" | "ask";
  text: string;
  at: string;
  state:
    | "waiting" | "working" | "stopping" | "done" | "stopped" | "failed" | "interrupted" | "unsent"
    | "writing" | "cut"
    | "allowing" | "denying" | "allowed" | "denied" | "expired" | "unconfirmed";
  /** Where a command would run. */
  folder: string | null;
  /** What it's doing before it has said anything: the tool it's using, as OpenClaw calls it. */
  doing: string | null;
}

interface Changes {
  cursor: string;
  reset: boolean;
  link: ClawLink | null;
  messages: ClawMessage[];
  pending?: ClawMessage[] | null;
}

const PAGE = 40;
const WAIT = 25;

export async function newClawCode() {
  const code = await ownApi<{ code: string; expires: string; address: string }>("/home/openclaw/code", { method: "POST" });
  const address = new URL(code.address);
  if (address.protocol !== "https:" || address.username || address.password)
    throw new Error("Open your Uncloud over HTTPS to connect OpenClaw.");
  return { ...code, address: address.origin };
}

export interface ClawState {
  /** Null until it's been read. */
  link: ClawLink | null;
  read: boolean;
  /** Whether it couldn't be read the last time. What was read before is still shown. */
  failed: boolean;
  messages: ClawMessage[];
  /** Whether there may be more from before these. */
  more: boolean;
  /** What's been typed and not sent, the same in the card and at the side. */
  draft: string;
  sending: boolean;
  /** Why the last thing they did couldn't be done. */
  problem: string;
  /** Which of those that show it has all of it open at the side, as there's only room for one. */
  beside: string | null;
}

/**
 * One person's conversation with their OpenClaw, shared by everything on the page that shows it, so there's one request
 * waiting for news of it however many do. It waits only while something's showing it and the page is in sight.
 */
export class ClawConversation {
  state: ClawState = { link: null, read: false, failed: false, messages: [], more: false, draft: "", sending: false, problem: "", beside: null };
  private listeners = new Set<() => void>();
  private asking: AbortController | null = null;
  private cursor: string | null = null;
  /** The oldest row from a history page. Older actionable messages can be visible before it. */
  private historyStart: ClawMessage | undefined;
  /** Kept the same while the same words are tried again, so they're only said once. */
  private attempt: { text: string; id: string } | null = null;
  onSignedOut = () => {};

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    if (this.listeners.size === 1) {
      document.addEventListener("visibilitychange", this.look);
      this.look();
    }
    return () => {
      this.listeners.delete(listener);
      if (this.listeners.size > 0) return;
      document.removeEventListener("visibilitychange", this.look);
      this.asking?.abort();
      this.asking = null;
    };
  };
  get = () => this.state;

  private set(change: Partial<ClawState>) {
    this.state = { ...this.state, ...change };
    for (const listener of [...this.listeners]) listener();
  }

  private look = () => {
    if (document.hidden) {
      this.asking?.abort();
      this.asking = null;
    } else if (!this.asking) void this.listen((this.asking = new AbortController()).signal);
  };

  private async listen(signal: AbortSignal) {
    let failures = 0;
    while (!signal.aborted) {
      try {
        const since = this.cursor === null ? "" : `?${new URLSearchParams({ since: this.cursor, wait: String(WAIT) })}`;
        const changes = await ownApi<Changes>(`/home/openclaw${since}`, { signal });
        if (signal.aborted) return;
        failures = 0;
        this.cursor = changes.cursor;
        this.take(changes);
      } catch (failure) {
        if (signal.aborted) return;
        if (failure instanceof SignedOutError) return this.onSignedOut();
        this.set({ failed: true });
        await new Promise((resolve) => window.setTimeout(resolve, Math.min(30_000, 1000 * 2 ** failures++)));
      }
    }
  }

  private take({ link, reset, messages, pending }: Changes) {
    if (reset) {
      this.historyStart = messages[0];
      return this.set({ link, read: true, failed: false, messages: [...(pending ?? []), ...messages], more: messages.length >= PAGE });
    }
    const changed = new Map(messages.map((each) => [each.id, each]));
    const kept = this.state.messages.map((each) => {
      const next = changed.get(each.id);
      changed.delete(each.id);
      return next ?? each;
    });
    this.set({
      link, read: true, failed: false,
      messages: changed.size === 0 ? kept : [...kept, ...changed.values()].sort((one, other) => one.number - other.number),
    });
  }

  openBeside = (beside: string | null) => this.set({ beside });
  type = (draft: string) => this.set({ draft, problem: "" });

  private async attempted(what: () => Promise<unknown>) {
    this.set({ problem: "" });
    try {
      await what();
      return true;
    } catch (failure) {
      if (failure instanceof SignedOutError) this.onSignedOut();
      else this.set({ problem: failure instanceof Error ? failure.message : "Uncloud didn’t answer." });
      return false;
    }
  }

  send = async () => {
    const text = this.state.draft.trim();
    if (!text || this.state.sending) return;
    this.set({ sending: true });
    if (this.attempt?.text !== text) this.attempt = { text, id: newId() };
    const { id } = this.attempt;
    const sent = await this.attempted(async () => {
      const message = await ownApi<ClawMessage>("/home/openclaw", { method: "POST", body: JSON.stringify({ id, text }) });
      // Shown at once, unless news of it has come already, which is newer than this.
      if (!this.state.messages.some((each) => each.id === id))
        this.set({ messages: [...this.state.messages, message].sort((one, other) => one.number - other.number) });
    });
    if (sent) this.attempt = null;
    // What they've typed since stays.
    this.set({ sending: false, ...(sent && this.state.draft.trim() === text && { draft: "" }) });
  };

  stop = (id: string) => this.attempted(() => ownApi(`/home/openclaw/${id}/stop`, { method: "POST" }));
  decide = (id: string, allow: boolean) =>
    this.attempted(() => ownApi(`/home/openclaw/${encodeURIComponent(id)}/decide`, { method: "POST", body: JSON.stringify({ allow }) }));
  disconnect = () => this.attempted(async () => {
    await ownApi("/home/openclaw", { method: "DELETE" });
    this.set({ link: null });
  });
  earlier = () => this.attempted(async () => {
    const first = this.historyStart;
    if (!first) return;
    const { messages } = await ownApi<{ messages: ClawMessage[] }>(`/home/openclaw/before?number=${first.number}`);
    // Ignore responses that arrive after a reset or after another request advanced the history.
    if (this.historyStart !== first) return;
    this.historyStart = messages[0] ?? first;
    const visible = new Set(this.state.messages.map((message) => message.id));
    const added = messages.filter((message) => !visible.has(message.id));
    this.set({ messages: [...added, ...this.state.messages].sort((one, other) => one.number - other.number), more: messages.length >= PAGE });
  });
}

let current: { userId: string; conversation: ClawConversation } | null = null;

/** The conversation of whoever's page it is. Somebody else signing in starts with their own. */
export function clawConversation(userId: string): ClawConversation {
  if (current?.userId !== userId) current = { userId, conversation: new ClawConversation() };
  return current.conversation;
}

/** For tests, where each starts with nothing read. */
export const forgetClaw = () => (current = null);

/** The command it's waiting to be told about, if there is one. */
export const asked = ({ messages }: ClawState) => messages.find((each) => each.kind === "ask" && each.state === "waiting");

/** What's being answered now, for stopping it, and for saying that it is. */
export const answering = ({ messages, link }: ClawState) =>
  messages.find((each) => each.kind === "mine" && (each.state === "working" || each.state === "stopping"))
    ?? (link?.here ? messages.find((each) => each.kind === "mine" && each.state === "waiting") : undefined);

const DOING: readonly [RegExp, string][] = [
  [/^(exec|bash|process|shell)/i, "Running a command…"],
  [/^(read|glob|grep|ls|find)/i, "Looking through files…"],
  [/^(write|edit|apply_patch)/i, "Changing a file…"],
  [/^(web|browser|fetch)/i, "Looking on the web…"],
  [/^memory/i, "Remembering…"],
];
/** What it's doing, in words, from what OpenClaw calls the tool. */
export const doingWords = (doing: string | null | undefined) => (doing && DOING.find(([tool]) => tool.test(doing))?.[1]) || "Working…";
