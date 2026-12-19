import { useCallback, useEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { Bell } from "lucide-react";
import { ownApi, SignedOutError } from "./api";
import { dueAt, isOutOfSight, notify, ofTodo, todosChanged, whenWords, whereWords } from "./reminding";
import type { EventReminder, Reminded, Reminder } from "./reminding";
import { zoneHere } from "./calendarTime";

/** How often the host is asked, for what was made or seen somewhere else. What it says is coming is shown on time by itself. */
const ASK_EVERY = 60_000;
/** Neither request should still be waiting when the next periodic look begins. */
const ASK_TIMEOUT = 45_000;
/** How often what's shown is said again, while it says how long there is. */
const SAY_EVERY = 15_000;
/** How long a tab that's out of sight waits for one that isn't to say it has shown a reminder. */
const OTHERS_FIRST = 700;

const keyOf = ({ event, at }: Pick<Reminder, "event" | "at">) => `${event.id} ${at}`;
/**
 * One time of an event as it is now. What's been seen of it is of that: moved, by somebody who booked it say, it's to be
 * told of again, as the host has forgotten it was.
 */
const timeOf = (event: Pick<Reminded, "id" | "start">) => `${event.id} ${event.start}`;

/** What one tab tells the rest of this browser's: a reminder that somebody has in front of them, or has seen. */
interface Word {
  /** Who it's signed in as: another tab can still be somebody else's. */
  who: string;
  shown?: string;
  /** Every reminder up to a moment, of an event at a time (timeOf). */
  seen?: { time: string; at: number };
}

/**
 * The dialog on top, while there's one open: the rest of the page is behind it, and nothing there can be pressed or is
 * read out. One opening or shutting is watched for all the time, which is all a page does; one taken out of the page while
 * it's open, only while there's something to show.
 */
function useTopDialog(showing: boolean) {
  const [top, setTop] = useState<Element | null>(null);
  useEffect(() => {
    const look = () => setTop([...document.querySelectorAll("dialog[open]")].at(-1) ?? null);
    look();
    const changes = new MutationObserver(look);
    changes.observe(document.body, { subtree: true, childList: showing, attributeFilter: ["open"] });
    return () => changes.disconnect();
  }, [showing]);
  return top;
}

/** What's to be reminded of, as each place says it. */
interface Answer<One> {
  now: string;
  reminders?: One[];
}

/**
 * Reminders of events of the person's own calendar (docs/calendar.md, Reminders) and of their to-dos with a time
 * (docs/notes.md, Reminders), over whatever page is open, until each has been seen. One that comes while they're looking
 * at something else is told of by the browser too, if it may.
 */
export default function Reminders({
  who,
  calendar,
  revision,
  quickEventOpen,
  onOpen,
  onSignedOut,
}: {
  /** Whose they are. Somebody else's is another of these. */
  who: string;
  /** Whether they have Calendar. Everybody has to-dos. */
  calendar: boolean;
  /** Goes up when an event may have changed, to ask again now. */
  revision: number;
  quickEventOpen: boolean;
  onOpen: (reminder: Reminder) => void;
  onSignedOut: () => void;
}) {
  const [reminders, setReminders] = useState<readonly Reminder[]>([]);
  // What the time is at the host, which is what says when they're due, whatever this computer's clock does.
  const ahead = useRef(0);
  const [now, setNow] = useState(() => Date.now());
  /** Seen in this browser, by event and when it is (timeOf): every one up to a moment, whether or not the host has heard yet. */
  const seen = useRef(new Map<string, number>());
  const latest = useRef({ quickEventOpen, onOpen, onSignedOut });
  latest.current = { quickEventOpen, onOpen, onSignedOut };

  const isSeen = (reminder: Reminder) => Date.parse(reminder.at) <= (seen.current.get(timeOf(reminder.event)) ?? -Infinity);
  const take = useCallback((time: string, at: number) => {
    seen.current.set(time, Math.max(at, seen.current.get(time) ?? 0));
    setReminders((current) => current.filter((each) => !isSeen(each)));
  }, []);
  // Both say who's asking: events are numbered for each person, so one's could be taken for another's who has signed in since.
  const tell = useCallback(async ({ event, at, todo }: Reminder) => {
    try {
      if (todo) await ownApi("/notes/reminders/seen", { method: "POST", body: JSON.stringify({ id: todo.id, day: todo.day, time: todo.time }) });
      else await ownApi(`/calendar/reminders/seen?zone=${encodeURIComponent(zoneHere())}`, { method: "POST", body: JSON.stringify({ event: event.id, at }) });
    } catch (failure) {
      // Said again when the host next has it as one still to be seen.
      if (failure instanceof SignedOutError) latest.current.onSignedOut();
    }
  }, []);

  const asking = useRef<AbortController | null>(null);
  const ask = useCallback(async () => {
    asking.current?.abort();
    const controller = new AbortController();
    asking.current = controller;
    const timeout = window.setTimeout(() => controller.abort(), ASK_TIMEOUT);
    const zone = encodeURIComponent(zoneHere());
    const init = { signal: controller.signal };
    const current = () => asking.current === controller && !controller.signal.aborted;
    const failed = (failure: unknown) => {
      if (current() && failure instanceof SignedOutError) {
        controller.abort();
        latest.current.onSignedOut();
      }
    };
    const apply = (found: Reminder[], todo: boolean, said?: string) => {
      if (!current()) return;
      if (said) ahead.current = (Date.parse(said) || Date.now()) - Date.now();
      for (const reminder of found) if (isSeen(reminder)) void tell(reminder);
      // Each kind is updated as soon as it answers. A slow or unreachable endpoint doesn't hold up the other,
      // and what's already known of the missing kind still comes on time.
      setReminders((previous) =>
        [...previous.filter((each) => Boolean(each.todo) !== todo), ...found].filter((each) => !isSeen(each)),
      );
      setNow(Date.now() + ahead.current);
    };
    try {
      await Promise.all([
        calendar ? ownApi<Answer<EventReminder>>(`/calendar/reminders?zone=${zone}`, init)
          .then((answer) => apply(answer.reminders ?? [], false, answer.now), failed) : apply([], false),
        ownApi<Answer<Parameters<typeof ofTodo>[0]>>(`/notes/reminders?zone=${zone}`, init)
          .then((answer) => apply((answer.reminders ?? []).map(ofTodo), true, answer.now), failed),
      ]);
    } finally {
      window.clearTimeout(timeout);
    }
  }, [tell, calendar]);

  useEffect(() => {
    void ask();
  }, [ask, revision]);
  useEffect(() => {
    const timer = window.setInterval(() => void ask(), ASK_EVERY);
    // Back to a tab that was left, or a computer that slept: seen on another meanwhile, it's gone from here too.
    const back = () => {
      if (!document.hidden) void ask();
    };
    document.addEventListener("visibilitychange", back);
    // One that's just been ticked is nothing to be reminded of.
    const changed = () => void ask();
    todosChanged.addEventListener("change", changed);
    return () => {
      asking.current?.abort();
      asking.current = null;
      window.clearInterval(timer);
      document.removeEventListener("visibilitychange", back);
      todosChanged.removeEventListener("change", changed);
    };
  }, [ask]);

  const { due, next } = dueAt(reminders, now);
  const waiting = due.length > 0 ? SAY_EVERY : Infinity;
  const wait = Math.min(waiting, next === null ? Infinity : Math.max(0, next - now));
  useEffect(() => {
    if (wait === Infinity) return;
    const timer = window.setTimeout(() => setNow(Date.now() + ahead.current), wait);
    return () => window.clearTimeout(timer);
    // Each time it's looked at, as well as when that's sooner than it was.
  }, [now, wait]);

  // The rest of this browser's tabs: one that's in front says what it has shown, and any of them what's been seen in it.
  const tabs = useRef<BroadcastChannel | null>(null);
  const elsewhere = useRef(new Set<string>());
  const say = useCallback((word: Omit<Word, "who">) => tabs.current?.postMessage({ who, ...word } satisfies Word), [who]);
  useEffect(() => {
    if (typeof BroadcastChannel === "undefined") return;
    const channel = new BroadcastChannel("uncloud.reminders");
    channel.onmessage = ({ data }: MessageEvent<Word>) => {
      if (data?.who !== who) return;
      if (data.shown) elsewhere.current.add(data.shown);
      if (data.seen) take(data.seen.time, data.seen.at);
    };
    tabs.current = channel;
    return () => {
      tabs.current = null;
      channel.close();
    };
  }, [who, take]);

  const region = useRef<HTMLDivElement>(null);
  /** Where somebody was before they came to a card, to go back to once there are none. */
  const from = useRef<Element | null>(null);
  const hide = useCallback(
    (reminder: Reminder) => {
      const card = document.activeElement?.closest(".reminder");
      const beside = card?.nextElementSibling ?? card?.previousElementSibling;
      if (card) (beside?.querySelector<HTMLElement>("button:last-of-type") ?? (from.current?.isConnected ? (from.current as HTMLElement) : null))?.focus();
      take(timeOf(reminder.event), Date.parse(reminder.at));
      say({ seen: { time: timeOf(reminder.event), at: Date.parse(reminder.at) } });
      void tell(reminder);
    },
    [take, say, tell],
  );
  const open = useCallback(
    (reminder: Reminder) => {
      if (latest.current.quickEventOpen) return;
      hide(reminder);
      latest.current.onOpen(reminder);
    },
    [hide],
  );

  /** What the browser has been asked to say, or is about to be, of each that's due. */
  const told = useRef(new Map<string, { timer?: number; said?: Notification | null }>());
  const untell = useCallback((key: string) => {
    const one = told.current.get(key);
    window.clearTimeout(one?.timer);
    if (one?.said) {
      one.said.onclick = null;
      one.said.close();
    }
    told.current.set(key, {});
  }, []);
  const shown = due.map(keyOf).join("\n");
  useEffect(() => {
    for (const reminder of due) {
      const key = keyOf(reminder);
      if (told.current.has(key)) continue;
      const one: { timer?: number; said?: Notification | null } = {};
      told.current.set(key, one);
      if (!isOutOfSight()) say({ shown: key });
      else
        one.timer = window.setTimeout(() => {
          if (elsewhere.current.has(key)) return;
          const words = [whenWords(reminder, new Date(Date.now() + ahead.current)), whereWords(reminder.event)].filter(Boolean).join("\n");
          one.said = notify(reminder, reminder.event.title || "No title", words, () => open(reminder));
        }, OTHERS_FIRST);
    }
    // Seen, here or somewhere else, it's not left beside the page either.
    for (const key of told.current.keys()) if (!due.some((reminder) => keyOf(reminder) === key)) untell(key);
    // Which are shown is all that matters, rather than what's said of them as time goes on.
  }, [shown]);
  useEffect(
    () => () => {
      // Signed out, they're nobody's here, and nothing that's left up is to be pressed by whoever is next.
      for (const key of told.current.keys()) untell(key);
      told.current.clear();
    },
    [untell],
  );

  // There before there's anything in it, wherever it is, so what comes is read out.
  const top = useTopDialog(due.length > 0);
  const cards = (
    <div
      ref={region}
      className="reminders"
      aria-live="polite"
      aria-relevant="additions"
      onFocus={(event) => {
        if (!region.current?.contains(event.relatedTarget)) from.current = event.relatedTarget;
      }}
    >
      {due.map((reminder) => (
        <section key={keyOf(reminder)} className="reminder" aria-label={`Reminder: ${reminder.event.title || "No title"}`}>
          <span className="reminder-bell" aria-hidden="true">
            <Bell size={20} />
          </span>
          <div>
            <strong>{reminder.event.title || "No title"}</strong>
            <span>{whenWords(reminder, new Date(now))}</span>
            {reminder.event.location && <span className="muted">{whereWords(reminder.event)}</span>}
            <div className="reminder-actions">
              {/* Opening it would take away what's open now, and what's been typed there. It can be once that's done. */}
              {!top && !quickEventOpen && (
                <button type="button" className="button secondary" onClick={() => open(reminder)}>
                  Open
                </button>
              )}
              <button type="button" className="button secondary" onClick={() => hide(reminder)}>
                Dismiss
              </button>
            </div>
          </div>
        </section>
      ))}
    </div>
  );
  return top ? createPortal(cards, top) : cards;
}
