import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { ChevronDown, ChevronLeft, ChevronRight, LoaderCircle, Plus } from "lucide-react";
import { api, ProblemError, SignedOutError } from "./api";
import BookingLinksPage from "./BookingLinks";
import type { Booking } from "./bookingApi";
import { CalendarAccountsPage, ConnectCalendar, SERVICES } from "./CalendarAccounts";
import type { Connecting } from "./CalendarAccounts";
import CalendarEventSheet from "./CalendarEvent";
import CalendarEventForm, { QuickEvent } from "./CalendarEventForm";
import type { EventCreation } from "./CalendarEventForm";
import { MonthGrid, ScheduleList, TimeGrid } from "./CalendarGrid";
import { KeepStep } from "./CalendarKeeping";
import { accountTitle, calendarMark, isOwn, scheduleBetween } from "./calendarApi";
import type { CalendarAccount, CalendarChanges, CalendarEvent, CalendarEventWhole, CalendarGroup, CalendarView, WeekStart } from "./calendarApi";
import { draftAt, draftOn, draftSlot } from "./calendarDraft";
import type { Draft } from "./calendarDraft";
import { addDays, addMonths, daysFrom, dayTitle, firstWeekday, monthPage, monthWords, place, today, weekOf, zoneHere } from "./calendarTime";
import { newId } from "./ids";
import Notice from "./Notice";
import type { NoticeAction } from "./Notice";

const pause = (ms: number) => new Promise((resolve) => window.setTimeout(resolve, ms));

/** How long after the schedule couldn't be read it's tried again. */
const TRY_AGAIN = 3000;

const VIEWS = { day: "Day", week: "Week", month: "Month", list: "List" } as const;
type ViewName = keyof typeof VIEWS;

const VIEW = "uncloud.calendar.view";

/** Whether this is a phone, or as narrow as one. */
const isNarrow = () => window.matchMedia?.("(max-width: 820px)").matches === true;

/** How this browser last looked at the schedule; the list first on a phone, where a week has no room. */
function savedView(): ViewName {
  try {
    const saved = window.localStorage.getItem(VIEW);
    if (saved && saved in VIEWS) return saved as ViewName;
  } catch {
    // Storage off: as if for the first time.
  }
  return isNarrow() ? "list" : "week";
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
type GoogleResult = "connected" | "denied" | "expired" | "failed";
export type GoogleOutcome = { result: GoogleResult; newAccount: string | null };

const OUTCOMES: Record<GoogleResult, string> = {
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
 * list, with the calendars behind a button; and an event opened to all it is. Events of the person's own Uncloud
 * calendar are made and changed here. The rest are changed at their providers; what's done to those here is answering
 * one the person was asked to, and cancelling a booking. Everything is
 * read from the copy on this Uncloud, which /changes keeps the page in step with. Booking links and accounts
 * are pages of their own, under Calendar in the sidebar, drawn by the same Calendar so the schedule is as it was.
 */
export default function Calendar({
  page = "calendar",
  outcome = null,
  onOutcome,
  onSignedOut,
  weekStart,
  weekStartError,
  onWeekStart,
  reminders,
  onReminders,
  opening = null,
  onOpened,
  onQuickEventOpen,
  onEvents,
  onConnectMail,
}: {
  /** Takes them to where a mail account is connected. */
  onConnectMail?: () => void;
  page?: "calendar" | "accounts" | "booking";
  /** How a sign-in through Google went, for a browser that's just back from it. */
  outcome?: GoogleOutcome | null;
  /** It's been said. */
  onOutcome?: () => void;
  onSignedOut: () => void;
  /** Undefined until the host has said, or while it can't. */
  weekStart: WeekStart | undefined;
  weekStartError: string;
  onWeekStart: (day: Exclude<WeekStart, null>) => void;
  /** How long before a new event the person is reminded of it, unless they say otherwise for it. Undefined until the host has said, or while it can't. */
  reminders?: readonly number[];
  onReminders: (reminders: number[]) => void;
  /** An event they were reminded of, to open. */
  opening?: CalendarEvent | null;
  /** It has been. */
  onOpened?: () => void;
  /** Whether a quick-event draft is open in the grid. */
  onQuickEventOpen?: (open: boolean) => void;
  /** Events may have changed, and what there is to remind somebody of with them. */
  onEvents?: () => void;
}) {
  const [accounts, setAccounts] = useState<CalendarAccount[] | null>(null);
  const [groups, setGroups] = useState<CalendarGroup[] | null>(null);
  const [choices, setChoices] = useState<ReadonlyMap<number, Choice>>(new Map());
  const [view, setView] = useState<ViewName>(savedView);
  const [day, setDay] = useState(today);
  const [listed, setListed] = useState(LIST_DAYS);
  const first = weekStart === "sunday" ? 0 : weekStart === "monday" ? 1 : firstWeekday();
  // A week isn't drawn one way and then the other: nothing is until the host has said, or couldn't.
  const ready = weekStart !== undefined || weekStartError !== "";
  const [reads, setReads] = useState<ReadonlyMap<string, Read>>(new Map());
  const [cursor, setCursor] = useState<number | null>(null);
  // One opened from Booking links doesn't say which calendar it's in until it's been read: that's 0.
  const [opened, setOpened] = useState<CalendarEvent | null>(null);
  // Goes up when the open event's calendar changes, to read it again.
  const [revision, setRevision] = useState(0);
  // And whenever anything does, for what's been booked.
  const [changed, setChanged] = useState(0);
  const [connecting, setConnecting] = useState<Connecting | null>(null);
  // One just connected, whose person is being asked what's to become of its events, as it was then.
  const [keeping, setKeeping] = useState<CalendarAccount | null>(null);
  // Google has just sent this browser back, having connected one the page hasn't heard of yet.
  const [arrived, setArrived] = useState<string | null>(null);
  // A new event while it's being made: beside where it was clicked, or with all there is to one, in the panel.
  const [making, setMaking] = useState<{ creation: EventCreation; draft: Draft; whole: boolean } | null>(null);
  const [editing, setEditing] = useState<CalendarEventWhole | null>(null);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState<{ text: string; action?: NoticeAction } | null>(null);
  const say = useCallback((text: string, action?: NoticeAction) => setNotice({ text, action }), []);
  const dismissNotice = useCallback(() => setNotice(null), []);

  const fail = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Couldn’t load your calendars.");
    },
    [onSignedOut],
  );

  useEffect(() => {
    if (!outcome) return;
    if (outcome.result === "connected") {
      say(OUTCOMES.connected);
      setArrived(outcome.newAccount);
    } else setError(OUTCOMES[outcome.result]);
    onOutcome?.();
  }, [outcome, onOutcome, say]);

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

  // How a copy is getting on changes without anything in it changing, and quickly while it's first made.
  const filling = accounts?.some((account) => account.copy.state === "starting" || account.copy.state === "copying") ?? false;
  useEffect(() => {
    void load().catch(fail);
  }, [load, fail]);
  useEffect(() => {
    const timer = window.setInterval(() => void load().catch(() => {}), filling ? (keeping ? 1000 : 3000) : 30000);
    return () => window.clearInterval(timer);
  }, [load, filling, keeping]);
  useEffect(() => {
    if (!arrived || !accounts) return;
    setArrived(null);
    const account = accounts.find((account) => account.id === arrived && account.kind === "google");
    if (account?.keeping) setKeeping(account);
  }, [arrived, accounts]);
  const asked = keeping && (accounts?.find((account) => account.id === keeping.id) ?? keeping);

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
    if (!ready) return;
    const controller = new AbortController();
    void refresh(controller.signal);
    return () => controller.abort();
  }, [key, ready, refresh]);

  const onChanges = useRef<(changes: CalendarChanges) => Promise<void>>(async () => {});
  onChanges.current = (changes) => {
    void load().catch(() => {});
    setChanged((value) => value + 1);
    if (opened && (changes.reset || opened.calendar === 0 || changes.calendars.includes(opened.calendar))) setRevision((value) => value + 1);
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
  const own = shownGroups.find(isOwn)?.calendars[0];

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
      // One connected again is as it was. The step says that the rest are connected.
      if (form.again || !account.keeping) say(`${account.kind === "feed" ? (account.name ?? account.providerName) : account.address} is connected.`);
      else setKeeping(account);
      void load().catch(fail);
      void refresh();
    },
    [load, refresh, fail, say],
  );

  /** Opens a booking's event from its list, with what the list knows of it until the rest comes. */
  const openBooking = useCallback((booking: Booking) => {
    if (!booking.event) return;
    setOpened({
      id: booking.event, calendar: 0, title: `${booking.type} – ${booking.name}`, allDay: false, start: booking.start, end: booking.end, timeZone: null,
      location: null, busy: true, tentative: false, answer: null, repeating: false, booking: true, video: null,
    });
  }, []);

  useEffect(() => {
    if (changed > 0) onEvents?.();
  }, [changed, onEvents]);
  useEffect(() => {
    if (!opening) return;
    setMaking((current) => (current?.creation.saving ? current : null));
    setEditing(null);
    setOpened(opening);
    // Its day is behind it, whatever was being looked at.
    setDay(place(opening).first);
    setListed(LIST_DAYS);
    onOpened?.();
  }, [opening, onOpened]);

  /** An event of the person's own is made or changed. One made in a calendar that's hidden would seem to have come to nothing. */
  const kept = () => {
    if (own && !own.shown) say(`It’s in ${own.name}, which isn’t shown in the schedule.`);
    setChanged((value) => value + 1);
    void refresh();
  };

  const closeMaking = () => setMaking((current) => current?.creation.saving ? current : null);
  const updateDraft = (draft: Draft) => setMaking((current) =>
    current && current.creation === making?.creation && !current.creation.saving ? { ...current, draft } : current);
  const made = () => {
    setMaking((current) => current?.creation === making?.creation ? null : current);
    kept();
  };
  const edited = () => {
    setEditing((current) => current === editing ? null : current);
    kept();
  };

  const signin = accounts?.filter((account) => account.copy.state === "signin") ?? [];
  const problem = (error || weekStartError) && (
    <p className="error-message" role="alert">
      {error || weekStartError}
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
      {asked?.keeping && (
        <KeepStep
          key={asked.id}
          account={{ ...asked, keeping: asked.keeping }}
          title={accountTitle(asked, groups?.find((group) => group.id === asked.id)?.calendars ?? [])}
          heading={SERVICES[asked.provider] ?? asked.providerName}
          onDone={() => {
            setKeeping(null);
            void load().catch(fail);
            void refresh();
          }}
          onSignedOut={onSignedOut}
        />
      )}
      {opened && (
        <CalendarEventSheet
          event={opened}
          calendars={calendars}
          accounts={accounts ?? []}
          revision={revision}
          onChanged={(said) => {
            if (said) say(said);
            setChanged((value) => value + 1);
            void refresh();
          }}
          onEdit={(event) => {
            setOpened(null);
            setEditing(event);
          }}
          onClose={() => setOpened(null)}
          onSignedOut={onSignedOut}
        />
      )}
      {making?.whole && (
        <CalendarEventForm
          event={null}
          key={making.creation.id}
          creation={making.creation}
          draft={making.draft}
          onDraft={updateDraft}
          onClose={closeMaking}
          onSaved={made}
          onSignedOut={onSignedOut}
          onConnectMail={onConnectMail}
        />
      )}
      {editing && (
        <CalendarEventForm key={editing.id} event={editing} onClose={() => setEditing(null)} onSaved={edited} onSignedOut={onSignedOut} onConnectMail={onConnectMail} />
      )}
      {notice && <Notice text={notice.text} action={notice.action} onDismiss={dismissNotice} />}
    </>
  );

  if (page === "accounts")
    return (
      <>
        <CalendarAccountsPage
          accounts={ready ? accounts : null}
          groups={shownGroups}
          problem={problem}
          onChoose={(calendar, choice) => void choose(calendar, choice)}
          onConnect={setConnecting}
          first={first}
          onWeekStart={onWeekStart}
          reminders={reminders}
          onReminders={onReminders}
          onKept={(account) => {
            epoch.current += 1;
            setAccounts((current) => current && current.map((each) => (each.id === account.id ? account : each)));
          }}
          onDisconnected={(said) => {
            say(said);
            void load().catch(fail);
            void refresh();
          }}
          onError={fail}
        />
        {sheets}
      </>
    );

  if (page === "booking")
    return (
      <>
        <BookingLinksPage
          accounts={ready ? accounts : null}
          groups={shownGroups}
          problem={problem}
          first={first}
          revision={changed}
          onOpen={openBooking}
          onNotice={say}
          onError={fail}
        />
        {sheets}
      </>
    );

  if (accounts === null || groups === null || !ready)
    return problem || (
      <div className="file-loading" role="status">
        <LoaderCircle className="spin" size={24} />
        Opening Calendar…
      </div>
    );

  const last = addDays(to, -1);
  const heading = view === "day" ? dayTitle(day) : view === "month" ? monthWords(day) : monthWords(range.from, view === "week" ? last : range.from);
  const isToday = view === "month" ? addMonths(day, 0) === addMonths(today(), 0) : view === "week" ? weekOf(today(), first) === range.from : day === today();
  const steps = view === "day" ? "day" : view === "week" ? "week" : "month";
  const open = (event: CalendarEvent) => {
    if (making?.creation.saving) return;
    closeMaking();
    setOpened(event);
  };
  const drawn = { placed, colors, onOpen: open, onDay: (at: string) => look("day", at) };
  // Clicked somewhere else, it's the same event there.
  const makeAt = (at: string, minutes: number) => setMaking((current) => {
    if (current?.creation.saving) return current;
    const next = draftAt(at, minutes, reminders ?? null);
    const { day: on, time, endDay, endTime } = next;
    return { creation: current?.creation ?? { id: newId() }, draft: current ? { ...current.draft, day: on, time, endDay, endTime } : next, whole: false };
  });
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
          {accounts.length > 0 ? (
            <CalendarPicker groups={shownGroups} onChoose={(calendar, choice) => void choose(calendar, choice)} />
          ) : (
            <button type="button" className="button secondary calendar-connect-first" aria-label="Connect a calendar" onClick={() => setConnecting({})}>
              Connect<span> a calendar</span>
            </button>
          )}
          <div className="calendar-views" role="group" aria-label="View">
            {(Object.keys(VIEWS) as ViewName[]).map((each) => (
              <button key={each} type="button" aria-pressed={each === view} onClick={() => look(each)}>
                {VIEWS[each]}
              </button>
            ))}
          </div>
          {own && (
            <button
              type="button"
              className="button primary calendar-new"
              aria-label="New event"
              onClick={() => setMaking((current) => current?.creation.saving ? current : { creation: { id: newId() }, draft: draftOn(days.includes(today()) ? today() : day, new Date(), reminders ?? null), whole: true })}
            >
              <Plus size={18} aria-hidden="true" />
              <span>New event</span>
            </button>
          )}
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
        <TimeGrid
          {...drawn}
          days={days}
          // On a phone a tap is more often somebody moving about, and there's a button.
          onNew={own && !isNarrow() ? makeAt : undefined}
          making={
            own && making && !making.draft.allDay
              ? {
                  day: making.draft.day,
                  ...draftSlot(making.draft),
                  title: making.draft.title,
                  color: own.color,
                  card: !making.whole && (
                    <QuickEvent
                      key={making.creation.id}
                      creation={making.creation}
                      draft={making.draft}
                      onChange={updateDraft}
                      onOpenChange={onQuickEventOpen}
                      onMore={() => setMaking((current) => current && !current.creation.saving ? { ...current, whole: true } : current)}
                      onClose={closeMaking}
                      onSaved={made}
                      onSignedOut={onSignedOut}
                    />
                  ),
                }
              : null
          }
        />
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
  // By account; calendars kept by a link, each an account of its own, under where they're from. The person's own is first,
  // and says what it is itself.
  const sections = new Map<string, CalendarView[]>();
  for (const group of groups) {
    if (group.calendars.length === 0) continue;
    const title = isOwn(group) ? "" : group.address.includes("@") ? group.address : group.provider === "proton" ? "Proton" : "Links";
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
              {title && <legend>{title}</legend>}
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
