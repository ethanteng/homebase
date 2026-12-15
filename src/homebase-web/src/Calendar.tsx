import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { CalendarDays, ChevronDown, ChevronLeft, ChevronRight, LoaderCircle, Plus } from "lucide-react";
import { api, ProblemError, SignedOutError } from "./api";
import { CalendarAccountsPage, ConnectCalendar } from "./CalendarAccounts";
import type { Connecting } from "./CalendarAccounts";
import CalendarEventSheet from "./CalendarEvent";
import { MonthGrid, ScheduleList, TimeGrid } from "./CalendarGrid";
import { accountTitle, calendarMark, scheduleBetween } from "./calendarApi";
import type { CalendarAccount, CalendarChanges, CalendarEvent, CalendarGroup, CalendarView, WeekStart } from "./calendarApi";
import { addDays, addMonths, dayWords, daysFrom, firstWeekday, monthPage, monthWords, place, today, weekOf, zoneHere } from "./calendarTime";
import Notice from "./Notice";

const pause = (ms: number) => new Promise((resolve) => window.setTimeout(resolve, ms));

/** How long after the schedule couldn't be read it's tried again. */
const TRY_AGAIN = 3000;

const VIEWS = { day: "Day", week: "Week", month: "Month", list: "List" } as const;
type ViewName = keyof typeof VIEWS;

const VIEW = "uncloud.calendar.view";

/** How this browser last looked at the schedule; the list first on a phone, where a week has no room. */
function savedView(): ViewName {
  try {
    const saved = window.localStorage.getItem(VIEW);
    if (saved && saved in VIEWS) return saved as ViewName;
  } catch {
    // Storage off: as if for the first time.
  }
  return window.matchMedia?.("(max-width: 820px)").matches ? "list" : "week";
}

const WEEK = "uncloud.calendar.week";

/** The day weeks started on when this browser last heard, to draw by until the host says. */
function savedWeekStart(): WeekStart {
  try {
    const saved = window.localStorage.getItem(WEEK);
    return saved === "sunday" || saved === "monday" ? saved : null;
  } catch {
    return null;
  }
}

function rememberWeekStart(day: WeekStart) {
  try {
    if (day) window.localStorage.setItem(WEEK, day);
    else window.localStorage.removeItem(WEEK);
  } catch {
    // Not remembered, so the next visit waits for the host to say.
  }
}

/** How many days the list shows, and how many more each time it's asked. */
const LIST_DAYS = 30;
/** The furthest ahead it goes: the most the host reads at once. */
const LIST_MOST = 390;

/** The days a view shows, from the first to the day after the last. */
function rangeOf(view: ViewName, day: string, listed: number, first: number) {
  if (view === "day") return { from: day, days: 1 };
  if (view === "week") return { from: weekOf(day, first), days: 7 };
  if (view === "list") return { from: day, days: listed };
  const { from, weeks } = monthPage(day, first);
  return { from, days: weeks * 7 };
}

/** What came back with a browser from Google, on the host's own computer. */
export type GoogleOutcome = "connected" | "denied" | "expired" | "failed";

const OUTCOMES: Record<GoogleOutcome, string> = {
  connected: "Google is connected.",
  denied: "Google says you didn’t allow it, so nothing was connected.",
  expired: "That sign-in took too long. Connect Google again.",
  failed: "Google didn’t finish signing in. Try again.",
};

/** A calendar's settings the person has just changed, shown before the host has kept them. */
type Choice = Partial<Pick<CalendarView, "shown" | "busy" | "color">>;

interface Read {
  events: CalendarEvent[];
  truncated: boolean;
}

/** How many ranges looked at are remembered, to show at once on the way back to one while it's read again. */
const REMEMBERED = 12;

/**
 * Calendar (docs/calendar.md, The web app): every shown calendar together, by day, week, month or as a
 * list, with the calendars behind a button; and an event opened to all it is. View only. Everything is
 * read from the copy on this Uncloud, which /changes keeps the page in step with. Its accounts are a page
 * of their own, under Calendar in the sidebar, drawn by the same Calendar so the schedule is as it was.
 */
export default function Calendar({
  page = "calendar",
  outcome = null,
  onOutcome,
  onSignedOut,
}: {
  page?: "calendar" | "accounts";
  /** How a sign-in through Google went, for a browser that's just back from it. */
  outcome?: GoogleOutcome | null;
  /** It's been said. */
  onOutcome?: () => void;
  onSignedOut: () => void;
}) {
  const [accounts, setAccounts] = useState<CalendarAccount[] | null>(null);
  const [groups, setGroups] = useState<CalendarGroup[] | null>(null);
  const [choices, setChoices] = useState<ReadonlyMap<number, Choice>>(new Map());
  const [view, setView] = useState<ViewName>(savedView);
  const [day, setDay] = useState(today);
  const [listed, setListed] = useState(LIST_DAYS);
  const [weekStart, setWeekStart] = useState<WeekStart>(savedWeekStart);
  const first = weekStart === null ? firstWeekday() : weekStart === "sunday" ? 0 : 1;
  const [reads, setReads] = useState<ReadonlyMap<string, Read>>(new Map());
  const [cursor, setCursor] = useState<number | null>(null);
  const [opened, setOpened] = useState<CalendarEvent | null>(null);
  // Goes up when the open event's calendar changes, to read it again.
  const [revision, setRevision] = useState(0);
  const [connecting, setConnecting] = useState<Connecting | null>(null);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const dismissNotice = useCallback(() => setNotice(""), []);

  const fail = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Couldn’t load your calendars.");
    },
    [onSignedOut],
  );

  useEffect(() => {
    if (!outcome) return;
    if (outcome === "connected") setNotice(OUTCOMES.connected);
    else setError(OUTCOMES[outcome]);
    onOutcome?.();
  }, [outcome, onOutcome]);

  // Accounts and their calendars, read together. One read earlier can answer after a later one, which stands.
  const epoch = useRef(0);
  const load = useCallback(async () => {
    const mine = ++epoch.current;
    const [list, calendars] = await Promise.all([
      api<CalendarAccount[]>("/calendar/accounts"),
      api<CalendarGroup[]>("/calendar/calendars"),
    ]);
    if (mine !== epoch.current) return;
    setAccounts(list);
    setGroups(calendars);
  }, []);

  // The host's answer is only taken before anything's been chosen here, which is newer. Choices go one at a time.
  const weekChosen = useRef(false);
  const weekKept = useRef<Promise<WeekStart>>(Promise.resolve(null));
  useEffect(() => {
    const reading = api<{ weekStart?: WeekStart }>("/calendar/settings").then((answer) => answer.weekStart ?? null);
    weekKept.current = reading.catch(() => savedWeekStart());
    reading
      .then((day) => {
        if (weekChosen.current) return;
        setWeekStart(day);
        rememberWeekStart(day);
      })
      .catch(() => {
        // As this browser last knew it, or as its language has it.
      });
  }, []);
  function startWeeksOn(day: Exclude<WeekStart, null>) {
    weekChosen.current = true;
    setError("");
    setWeekStart(day);
    const kept = weekKept.current.then(async (before) => {
      try {
        await api("/calendar/settings", { method: "PUT", body: JSON.stringify({ weekStart: day }) });
        rememberWeekStart(day);
        return day;
      } catch (failure) {
        // As the host has it, unless another has been chosen since, which is on its way.
        if (weekKept.current === kept) setWeekStart(before);
        fail(failure);
        return before;
      }
    });
    weekKept.current = kept;
  }

  // How a copy is getting on changes without anything in it changing, and quickly while it's first made.
  const filling = accounts?.some((account) => account.copy.state === "starting" || account.copy.state === "copying") ?? false;
  useEffect(() => {
    void load().catch(fail);
  }, [load, fail]);
  useEffect(() => {
    const timer = window.setInterval(() => void load().catch(() => {}), filling ? 3000 : 30000);
    return () => window.clearInterval(timer);
  }, [load, filling]);

  const zone = zoneHere();
  const range = useMemo(() => rangeOf(view, day, listed, first), [view, day, listed, first]);
  const to = addDays(range.from, range.days);
  const key = `${range.from}/${to}/${zone}`;
  const days = useMemo(() => daysFrom(range.from, range.days), [range]);

  // What's shown now, for an answer that comes after somebody has moved on, or a refresh that has to read it.
  const where = useRef({ from: range.from, to, zone, key });
  where.current = { from: range.from, to, zone, key };
  const readEpoch = useRef(0);
  const readRange = useCallback(async (signal?: AbortSignal) => {
    const asked = where.current;
    const mine = ++readEpoch.current;
    const schedule = await scheduleBetween(asked.from, asked.to, asked.zone, signal);
    if (signal?.aborted || mine !== readEpoch.current || asked.key !== where.current.key) return;
    // Start polling from the first schedule that is still in view.
    setCursor((current) => current ?? schedule.cursor);
    setReads((current) => {
      const next = new Map(current);
      next.delete(asked.key);
      next.set(asked.key, { events: schedule.events, truncated: schedule.truncated });
      for (const old of next.keys()) {
        if (next.size <= REMEMBERED) break;
        next.delete(old);
      }
      return next;
    });
  }, []);

  const here = useRef(false);
  useEffect(() => {
    here.current = true;
    return () => {
      here.current = false;
    };
  }, []);

  /**
   * What's shown, read again until it comes: a change is only told of once, so one read that didn't get through would
   * leave the schedule as it was for good. Somebody moving on, or anything else that reads it after this, takes over.
   */
  const refresh = useCallback(
    async (signal?: AbortSignal) => {
      let said = false;
      while (true) {
        const reading = readRange(signal);
        const mine = readEpoch.current;
        const overtaken = () => !here.current || signal?.aborted === true || mine !== readEpoch.current;
        try {
          await reading;
          if (said) setError("");
          return;
        } catch (failure) {
          if (overtaken()) return;
          // Refused, asking again would be too: only the host being out of reach passes by itself.
          const refused = failure instanceof SignedOutError || (failure instanceof ProblemError && failure.status < 500);
          if (refused || !said) fail(failure);
          if (refused) return;
          said = true;
        }
        await pause(TRY_AGAIN);
        if (overtaken()) return;
      }
    },
    [readRange, fail],
  );

  useEffect(() => {
    const controller = new AbortController();
    void refresh(controller.signal);
    return () => controller.abort();
  }, [key, refresh]);

  const onChanges = useRef<(changes: CalendarChanges) => Promise<void>>(async () => {});
  onChanges.current = (changes) => {
    void load().catch(() => {});
    if (opened && (changes.reset || changes.calendars.includes(opened.calendar))) setRevision((value) => value + 1);
    return refresh();
  };

  // One request waiting at a time, answered when anything in the copy changes.
  const listening = cursor !== null;
  useEffect(() => {
    if (!listening) return;
    const controller = new AbortController();
    let since = cursor!;
    void (async () => {
      while (!controller.signal.aborted) {
        const asked = Date.now();
        try {
          const changes = await api<CalendarChanges>(`/calendar/changes?since=${since}&wait=25`, { signal: controller.signal });
          since = changes.cursor;
          if (changes.calendars.length > 0 || changes.reset) {
            await onChanges.current(changes);
            // While a copy is filling, something changes all the time: what's shown is read every couple of seconds at most.
            await pause(2000);
          } else if (Date.now() - asked < 1000) await pause(1000);
        } catch (failure) {
          if (controller.signal.aborted) return;
          if (failure instanceof SignedOutError) {
            onSignedOut();
            return;
          }
          await pause(5000);
        }
      }
    })();
    return () => controller.abort();
    // Started once, from the first cursor: it keeps its own after that.
  }, [listening]);

  /**
   * A calendar's color, or whether it's shown or counts as busy: drawn at once, and sent one at a time for
   * each calendar, so the host ends with the newest. What's chosen while one is on its way goes after it.
   */
  const saving = useRef(new Map<number, Choice>());
  const choose = useCallback(
    async (calendar: number, choice: Choice) => {
      setError("");
      setChoices((current) => new Map(current).set(calendar, { ...current.get(calendar), ...choice }));
      const waiting = saving.current.get(calendar);
      if (waiting) {
        Object.assign(waiting, choice);
        return;
      }
      const queue: Choice = { ...choice };
      saving.current.set(calendar, queue);
      const failed = new Map<keyof Choice, unknown>();
      let shown = false;
      while (Object.keys(queue).length > 0) {
        const sent = { ...queue };
        const fields = Object.keys(sent) as (keyof Choice)[];
        for (const field of fields) delete queue[field];
        try {
          const kept = await api<CalendarView>(`/calendar/calendars/${calendar}`, { method: "PATCH", body: JSON.stringify(sent) });
          if (sent.shown !== undefined) shown = true;
          // A list read before this was kept would put it back as it was.
          epoch.current += 1;
          setGroups(
            (current) =>
              current &&
              current.map((group) => ({
                ...group,
                calendars: group.calendars.map((each) => (each.id === calendar ? kept : each)),
              })),
          );
          for (const field of fields) failed.delete(field);
        } catch (failure) {
          for (const field of fields) failed.set(field, failure);
        }
      }
      saving.current.delete(calendar);
      if (shown) await refresh();
      // As the host has it now, unless something else has been chosen since.
      if (!saving.current.has(calendar))
        setChoices((current) => {
          const next = new Map(current);
          next.delete(calendar);
          return next;
        });
      if (failed.size > 0) fail(failed.values().next().value);
    },
    [fail, refresh],
  );

  const shownGroups = useMemo(
    () =>
      (groups ?? []).map((group) => ({
        ...group,
        calendars: group.calendars.map((calendar) => ({ ...calendar, ...choices.get(calendar.id) })),
      })),
    [groups, choices],
  );
  const calendars = useMemo(
    () => new Map(shownGroups.flatMap((group) => group.calendars.map((calendar) => [calendar.id, calendar] as const))),
    [shownGroups],
  );
  const colors = useMemo(() => new Map([...calendars].map(([id, calendar]) => [id, calendar.color])), [calendars]);

  const read = reads.get(key);
  const placed = useMemo(
    // One just hidden goes at once, and one whose account has gone goes with it.
    () => (read?.events ?? []).filter((event) => calendars.get(event.calendar)?.shown === true).map(place),
    [read, calendars],
  );

  function look(next: ViewName, at = day) {
    setView(next);
    setDay(at);
    setListed(LIST_DAYS);
    try {
      window.localStorage.setItem(VIEW, next);
    } catch {
      // Not remembered, but still changed for as long as the page is open.
    }
  }

  function step(by: 1 | -1) {
    setListed(LIST_DAYS);
    setDay(view === "day" ? addDays(day, by) : view === "week" ? addDays(day, by * 7) : addMonths(day, by));
  }

  const connected = useCallback(
    (form: Connecting, account: CalendarAccount) => {
      setConnecting((current) => (current === form ? null : current));
      setError("");
      setNotice(`${account.kind === "feed" ? (account.name ?? account.providerName) : account.address} is connected.`);
      void load().catch(fail);
      void refresh();
    },
    [load, refresh, fail],
  );

  const none = accounts !== null && accounts.length === 0;
  const signin = accounts?.filter((account) => account.copy.state === "signin") ?? [];
  const problem = error && (
    <p className="error-message" role="alert">
      {error}
    </p>
  );
  const sheets = (
    <>
      {connecting && (
        <ConnectCalendar
          key={connecting.again?.id ?? "new"}
          connecting={connecting}
          accounts={accounts ?? []}
          onConnected={(account) => connected(connecting, account)}
          onClose={() => setConnecting(null)}
          onSignedOut={onSignedOut}
        />
      )}
      {opened && (
        <CalendarEventSheet
          event={opened}
          calendar={calendars.get(opened.calendar)}
          account={accounts?.find((account) => account.id === calendars.get(opened.calendar)?.account)}
          revision={revision}
          onClose={() => setOpened(null)}
          onSignedOut={onSignedOut}
        />
      )}
      {notice && <Notice text={notice} onDismiss={dismissNotice} />}
    </>
  );

  if (page === "accounts")
    return (
      <>
        <CalendarAccountsPage
          accounts={accounts}
          groups={shownGroups}
          problem={problem}
          onChoose={(calendar, choice) => void choose(calendar, choice)}
          onConnect={setConnecting}
          first={first}
          onWeekStart={startWeeksOn}
          onDisconnected={(said) => {
            setNotice(said);
            void load().catch(fail);
            void refresh();
          }}
          onError={fail}
        />
        {sheets}
      </>
    );

  if (accounts === null || groups === null)
    return problem || (
      <div className="file-loading" role="status">
        <LoaderCircle className="spin" size={24} />
        Opening Calendar…
      </div>
    );

  if (none)
    return (
      <>
        <div className="page-heading">
          <h1>Calendar</h1>
        </div>
        {problem}
        <div className="empty-state">
          <CalendarDays size={35} aria-hidden="true" />
          <button type="button" className="button primary" onClick={() => setConnecting({})}>
            <Plus size={18} aria-hidden="true" />
            Connect a calendar
          </button>
        </div>
        {sheets}
      </>
    );

  const last = addDays(to, -1);
  const heading = view === "day" ? dayWords(day) : view === "month" ? monthWords(day) : monthWords(range.from, view === "week" ? last : range.from);
  const isToday = view === "month" ? addMonths(day, 0) === addMonths(today(), 0) : view === "week" ? weekOf(today(), first) === range.from : day === today();
  const steps = view === "day" ? "day" : view === "week" ? "week" : "month";
  const drawn = { placed, colors, onOpen: setOpened, onDay: (at: string) => look("day", at) };
  return (
    <>
      <div className="page-heading calendar-heading">
        <div className="calendar-where">
          <h1 aria-live="polite">{heading}</h1>
          <div className="calendar-steps">
            <button type="button" className="icon-button" aria-label={`The ${steps} before`} onClick={() => step(-1)}>
              <ChevronLeft size={20} />
            </button>
            <button type="button" className="icon-button" aria-label={`The ${steps} after`} onClick={() => step(1)}>
              <ChevronRight size={20} />
            </button>
            <button
              type="button"
              className="button secondary"
              disabled={isToday}
              onClick={() => {
                setDay(today());
                setListed(LIST_DAYS);
              }}
            >
              Today
            </button>
            {!read && <LoaderCircle className="spin muted" size={18} role="status" aria-label="Loading" />}
          </div>
        </div>
        <div className="heading-actions calendar-actions">
          <CalendarPicker groups={shownGroups} onChoose={(calendar, choice) => void choose(calendar, choice)} />
          <div className="calendar-views" role="group" aria-label="View">
            {(Object.keys(VIEWS) as ViewName[]).map((each) => (
              <button key={each} type="button" aria-pressed={each === view} onClick={() => look(each)}>
                {VIEWS[each]}
              </button>
            ))}
          </div>
        </div>
      </div>
      {problem}
      {signin.map((account) => (
        <div key={account.id} className="calendar-again" role="status">
          <span>{accountTitle(account, groups.find((group) => group.id === account.id)?.calendars)} has to be connected again.</span>
          <button type="button" className="button secondary" onClick={() => setConnecting({ again: account })}>
            Connect again
          </button>
        </div>
      ))}
      {read?.truncated && <p className="calendar-short">Some events that repeat very often aren’t all shown.</p>}
      {view === "month" ? (
        <MonthGrid {...drawn} month={day} from={range.from} weeks={range.days / 7} />
      ) : view === "list" ? (
        <>
          <ScheduleList {...drawn} days={days} />
          {read && placed.length === 0 && <p className="empty-state muted">Nothing on.</p>}
          {read && listed < LIST_MOST && (
            <button type="button" className="button secondary calendar-later" onClick={() => setListed((count) => Math.min(LIST_MOST, count + LIST_DAYS))}>
              Show later
            </button>
          )}
        </>
      ) : (
        <TimeGrid {...drawn} days={days} />
      )}
      {sheets}
    </>
  );
}

/** Every calendar, by account, with a tick each to show it, behind a button that shows the colors of those shown. */
function CalendarPicker({
  groups,
  onChoose,
}: {
  groups: readonly CalendarGroup[];
  onChoose: (calendar: number, choice: Choice) => void;
}) {
  const [open, setOpen] = useState(false);
  const wrap = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    if (!open) return;
    const away = (event: Event) => {
      if (!wrap.current?.contains(event.target as Node)) setOpen(false);
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key !== "Escape") return;
      setOpen(false);
      button.current?.focus();
    };
    document.addEventListener("pointerdown", away);
    document.addEventListener("keydown", escape);
    return () => {
      document.removeEventListener("pointerdown", away);
      document.removeEventListener("keydown", escape);
    };
  }, [open]);
  // By account; calendars kept by a link, each an account of its own, under where they're from.
  const sections = new Map<string, CalendarView[]>();
  for (const group of groups) {
    if (group.calendars.length === 0) continue;
    const title = group.address.includes("@") ? group.address : group.provider === "proton" ? "Proton" : "Links";
    sections.set(title, [...(sections.get(title) ?? []), ...group.calendars]);
  }
  const marks = [...new Set(groups.flatMap((group) => group.calendars.filter((each) => each.shown).map((each) => calendarMark(each.color))))];
  return (
    <div className="calendar-picker" ref={wrap}>
      <button ref={button} type="button" className="button secondary" aria-expanded={open} onClick={() => setOpen((was) => !was)}>
        <span className="calendar-marks" aria-hidden="true">
          {marks.slice(0, 5).map((mark) => (
            <span key={mark} className={`account-mark m${mark}`} />
          ))}
        </span>
        Calendars
        <ChevronDown size={16} aria-hidden="true" />
      </button>
      {open && (
        <div className="calendar-picker-list" role="group" aria-label="Calendars">
          {[...sections].map(([title, calendars]) => (
            <fieldset key={title}>
              <legend>{title}</legend>
              {calendars.map((calendar) => (
                <label key={calendar.id} className={`c${calendarMark(calendar.color)}`}>
                  <input type="checkbox" checked={calendar.shown} onChange={(event) => onChoose(calendar.id, { shown: event.target.checked })} />
                  <span>{calendar.name}</span>
                </label>
              ))}
            </fieldset>
          ))}
        </div>
      )}
    </div>
  );
}
