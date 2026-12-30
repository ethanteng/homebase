import { useContext, useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import type { FormEvent, ReactNode } from "react";
import { X } from "lucide-react";
import { CallsContext } from "./callApi";
import { api, ProblemError, SignedOutError } from "./api";
import type { CalendarEventWhole, GuestSender } from "./calendarApi";
import { GuestsField, SenderField } from "./CalendarGuests";
import { Ask } from "./CalendarKeeping";
import { askToNotify, remindersFor } from "./reminding";
import { invitedHere, newGuests, seenChanges } from "./calendarDraft";
import { draftBody, draftChanges, draftOf, draftPlace, draftProblem, repeatsOtherwise, retryDraftChanges, startingAt, UNSAID } from "./calendarDraft";
import type { Draft, Which } from "./calendarDraft";
import { addDays, dayWords, timeWords, zoneHere } from "./calendarTime";
import CalendarSheet from "./CalendarSheet";
import { OwnSchedule } from "./DayPicker";
import { RemindersField } from "./ReminderFields";
import { kindOf, readRepeat, repeatFrom, repeatOf, repeatWords, writeRepeat } from "./repeats";
import type { Kind } from "./repeats";

/** The choices an event that repeats is changed or deleted by. */
export function WhichOnes({
  asks,
  busy,
  one = true,
  onChoose,
}: {
  asks: string;
  busy: boolean;
  /** Whether it can be only this one: not how it repeats, which is never one time's alone. */
  one?: boolean;
  onChoose: (which: Which) => void;
}) {
  const first = useRef<HTMLButtonElement>(null);
  const all = useRef<HTMLDivElement>(null);
  useEffect(() => {
    // Every choice, not only the first, which is all that having the focus would bring into view.
    first.current?.focus({ preventScroll: true });
    all.current?.scrollIntoView?.({ block: "nearest" });
  }, []);
  const choices: [Which, string][] = [["one", "This one"], ["later", "This one and later"], ["all", "All of them"]];
  return (
    <div role="group" aria-label={asks} className="calendar-which" ref={all}>
      <strong>{asks}</strong>
      {choices
        .filter(([which]) => one || which !== "one")
        .map(([which, words], index) => (
          <button key={which} ref={index === 0 ? first : undefined} type="button" className="button secondary" disabled={busy} onClick={() => onChoose(which)}>
            {words}
          </button>
        ))}
    </div>
  );
}

/** When it was and when it is now, said where that's what changed: "~~6:00 – 8:00 PM~~ 7:00 – 9:00 PM". */
function ChangedWhen({ now, was }: { now: Draft; was: Draft }) {
  const words = (draft: Draft) =>
    draft.allDay
      ? draft.day === draft.endDay ? dayWords(draft.day) : `${dayWords(draft.day)} – ${dayWords(draft.endDay)}`
      : `${draft.day === was.day && draft.day === now.day ? "" : `${dayWords(draft.day)}, `}${clock(draft.time)} – ${clock(draft.endTime)}`;
  const [before, after] = [words(was), words(now)];
  if (before === after) return null;
  return (
    <p className="calendar-changed-when">
      <del>{before}</del> {after}
    </p>
  );
}
const clock = (time: string) => timeWords(new Date(2026, 0, 1, Number(time.slice(0, 2)), Number(time.slice(3, 5))));

/** Where an event is, to be changed, with the zone to answer in. */
const at = (event = "") => `/calendar/events${event && `/${encodeURIComponent(event)}`}?zone=${encodeURIComponent(zoneHere())}`;

/** One new event across the quick and full forms. */
export interface EventCreation {
  id: string;
  submitted?: Draft;
  saving?: boolean;
}

/** Retries creation by id and applies only edits made since the first attempt. */
function useAdding(creation: EventCreation | undefined, onSaved: () => void, onSignedOut: () => void) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  async function add(draft: Draft) {
    if (!creation || creation.saving) return;
    const problem = draftProblem(draft);
    setError(problem ?? "");
    if (problem) return;
    askToNotify(draft.reminders);
    creation.saving = true;
    setBusy(true);
    const first = creation.submitted === undefined;
    const submitted = creation.submitted ?? draft;
    creation.submitted = submitted;
    try {
      let made: CalendarEventWhole;
      try {
        made = await api<CalendarEventWhole>(at(), { method: "POST", body: JSON.stringify(draftBody(creation.id, submitted)) });
      } catch (failure) {
        if (first && failure instanceof ProblemError && [400, 507].includes(failure.status)) delete creation.submitted;
        throw failure;
      }
      if (!first) {
        const since = retryDraftChanges(draft, submitted, draftOf(made));
        if (since === null || (Object.keys(since).length > 0 && !made.version))
          throw new Error("This event has changed. Look at it again, then make your change.");
        if (Object.keys(since).length > 0)
          await api(at(made.id), { method: "PATCH", body: JSON.stringify({ ...since, which: "all", version: made.version }) });
      }
      onSaved();
    } catch (failure) {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    } finally {
      creation.saving = false;
      setBusy(false);
    }
  }
  return { add, busy, error };
}

/**
 * A new event where somebody clicked in the schedule: what it's called and when, over the hours it'll be in, with the rest
 * of it a button away. It stays by its place, on whichever side of the day has room.
 */
export function QuickEvent({
  creation,
  draft,
  onChange,
  onOpenChange,
  onMore,
  onClose,
  onSaved,
  onSignedOut,
}: {
  creation: EventCreation;
  draft: Draft;
  onChange: (draft: Draft) => void;
  onOpenChange?: (open: boolean) => void;
  onMore: () => void;
  onClose: () => void;
  onSaved: () => void;
  onSignedOut: () => void;
}) {
  const { add, busy, error } = useAdding(creation, onSaved, onSignedOut);
  const box = useRef<HTMLFormElement>(null);
  const title = useRef<HTMLInputElement>(null);
  const latest = useRef({ draft, onClose });
  latest.current = { draft, onClose };
  useLayoutEffect(() => {
    onOpenChange?.(true);
    return () => onOpenChange?.(false);
  }, [onOpenChange]);
  // Where it was clicked again is somewhere else to put the same event. A time typed here moves it too, and is still being typed.
  useLayoutEffect(() => {
    if (box.current?.contains(document.activeElement)) return;
    title.current?.focus({ preventScroll: true });
    box.current?.scrollIntoView?.({ block: "nearest", inline: "nearest" });
  }, [draft.day, draft.time]);
  useEffect(() => {
    const away = (event: Event) => {
      const target = event.target as Element;
      if (box.current?.contains(target) || target.closest?.(".calendar-day")) return;
      // Nothing that's been typed goes for a click that missed.
      if (!latest.current.draft.title.trim()) latest.current.onClose();
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key === "Escape") latest.current.onClose();
    };
    document.addEventListener("pointerdown", away);
    document.addEventListener("keydown", escape);
    return () => {
      document.removeEventListener("pointerdown", away);
      document.removeEventListener("keydown", escape);
    };
  }, []);
  return (
    <form
      ref={box}
      className="calendar-quick"
      aria-label="New event"
      onSubmit={(event) => {
        event.preventDefault();
        void add(draft);
      }}
    >
      <div className="calendar-quick-title">
        <input ref={title} className="path-input" aria-label="Title" disabled={busy} placeholder="Title" maxLength={500} autoComplete="off" value={draft.title} onChange={(event) => onChange({ ...draft, title: event.target.value })} />
        <button type="button" className="icon-button" aria-label="Close" disabled={busy} onClick={onClose}>
          <X size={18} />
        </button>
      </div>
      <span>{dayWords(draft.day)}</span>
      <div className="calendar-quick-times">
        <input type="time" className="path-input" aria-label="Starts" disabled={busy} required value={draft.time} onChange={(event) => event.target.value && onChange(startingAt(draft, draft.day, event.target.value))} />
        <span>to</span>
        <input
          type="time"
          className="path-input"
          aria-label="Ends"
          disabled={busy}
          required
          value={draft.endTime}
          // Midnight is the end of the day it's on.
          onChange={(event) => event.target.value && onChange({ ...draft, endTime: event.target.value, endDay: event.target.value === "00:00" ? addDays(draft.day, 1) : draft.day })}
        />
      </div>
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <div className="calendar-form-actions">
        <button className="button primary" disabled={busy}>
          {busy ? "Saving…" : "Save"}
        </button>
        <button type="button" className="button secondary" disabled={busy} onClick={onMore}>
          More options
        </button>
      </div>
    </form>
  );
}

/** How it repeats: never, one of those with a name, or a schedule of somebody's own, which opens under it. */
function RepeatField({ id, draft, onChange }: { id: string; draft: Draft; onChange: (repeat: string | null) => void }) {
  const { repeat, day } = draft;
  const kind = repeat === UNSAID ? UNSAID : kindOf(repeat, day);
  const [unsaid] = useState(kind === UNSAID);
  // Chosen, it's one of somebody's own though what it starts from has a name.
  const [own, setOwn] = useState(kind === "custom");
  return (
    <>
      <div className="field">
        <label htmlFor={id}>Repeat</label>
        <select
          id={id}
          className="path-input"
          value={own ? "custom" : kind}
          onChange={(event) => {
            const next = event.target.value as Kind | typeof UNSAID;
            setOwn(next === "custom");
            if (next === UNSAID) onChange(UNSAID);
            else if (next !== "custom") onChange(repeatOf(next, day));
            else if (repeat === null || repeat === UNSAID) onChange(writeRepeat(repeatFrom(day, "WEEKLY")));
          }}
        >
          {unsaid && <option value={UNSAID}>As it does now</option>}
          <option value="never">Never</option>
          {(["day", "weekday", "week", "month", "year"] as const).map((each) => (
            <option key={each} value={each}>
              {repeatWords(repeatOf(each, day))}
            </option>
          ))}
          <option value="custom">Custom…</option>
        </select>
      </div>
      {own && (
        <div className="calendar-repeat-own" role="group" aria-label="Repeats">
          <OwnSchedule repeat={readRepeat(repeat) ?? repeatFrom(day, "WEEKLY")} day={day} onChange={(next) => onChange(writeRepeat(next))} />
        </div>
      )}
    </>
  );
}

/** Where it is: a call of Uncloud's own, while there are calls here, or whatever is typed. */
function LocationField({ id, draft, onChange, onCall }: { id: string; draft: Draft; onChange: (location: string) => void; onCall: (call: boolean) => void }) {
  const calls = useContext(CallsContext) !== null;
  const [had] = useState(draft.call);
  const typed = (
    <input
      id={calls || had ? undefined : id} aria-label={calls || had ? "Address or link" : undefined} className="path-input" maxLength={1000}
      placeholder="A place, or a call’s link" autoComplete="off" value={draft.location} onChange={(changed) => onChange(changed.target.value)}
    />
  );
  if (!calls && !had) return typed;
  return (
    <div className="calendar-location">
      <select id={id} className="path-input" value={draft.call ? "call" : "address"} onChange={(changed) => onCall(changed.target.value === "call")}>
        <option value="address">Address or link</option>
        <option value="call">Uncloud call</option>
      </select>
      {!draft.call && typed}
    </div>
  );
}

/**
 * Everything there is to an event of the person's own calendar (docs/calendar.md, Uncloud's own calendar), in the panel: a
 * new one, or one that's there, which if it repeats asks which of its times have changed once that's been said.
 */
export default function CalendarEventForm({
  event,
  creation,
  draft,
  onDraft,
  onClose,
  onSaved,
  onSignedOut,
  onConnectMail,
}: {
  /** Takes them to where a mail account is connected, to invite people by email. */
  onConnectMail?: () => void;
  /** The one being changed, as it was opened; null for a new one. */
  event: CalendarEventWhole | null;
  creation?: EventCreation;
  /** A new one as far as it's been said, which is drawn in the schedule too. One that's there starts from itself. */
  draft?: Draft;
  onDraft?: (draft: Draft) => void;
  onClose: () => void;
  onSaved: () => void;
  onSignedOut: () => void;
}) {
  const id = useId();
  const [was] = useState(() => (event ? draftOf(event) : draft!));
  const [edited, setEdited] = useState(was);
  const now = event ? edited : draft!;
  const set = (next: Draft) => {
    // Asked which, and then something else changed: it's asked again, as whether to tell its guests is.
    setAsking(false);
    setTelling(null);
    if (event) setEdited(next);
    else onDraft?.(next);
  };
  const adding = useAdding(creation, onSaved, onSignedOut);
  const [asking, setAsking] = useState(false);
  // Asked whether its guests are told, and what was said: null until that's asked or needn't be.
  const [telling, setTelling] = useState<"asking" | boolean | null>(null);
  const [changing, setChanging] = useState(false);
  // Where invitations can go from, for its guests: none without Mail. Null until it's known.
  const [senders, setSenders] = useState<GuestSender[] | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    api<GuestSender[]>("/calendar/senders", { signal: controller.signal }).then(setSenders).catch(() => setSenders([]));
    return () => controller.abort();
  }, []);
  const changingNow = useRef(false);
  const close = () => {
    if (!changingNow.current && !creation?.saving) onClose();
  };
  const [problem, setProblem] = useState("");
  const busy = adding.busy || changing;
  const error = problem || adding.error;
  const title = useRef<HTMLInputElement>(null);
  // Once the panel is open, which gives its focus to the first thing in it.
  useEffect(() => title.current?.focus(), []);

  async function change(which: Which, tell = telling !== false) {
    if (!event || changingNow.current) return;
    changingNow.current = true;
    setChanging(true);
    setProblem("");
    try {
      await api(at(event.id), {
        method: "PATCH",
        body: JSON.stringify({ ...draftChanges(now, was), ...(was.guests.length > 0 && { tell }), which, version: event.version }),
      });
      onSaved();
    } catch (failure) {
      if (failure instanceof SignedOutError) onSignedOut();
      else setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
      setAsking(false);
      setTelling(null);
    } finally {
      changingNow.current = false;
      setChanging(false);
    }
  }

  function save(submitted: FormEvent) {
    submitted.preventDefault();
    if (changingNow.current || creation?.saving) return;
    if (!event) {
      void adding.add(now);
      return;
    }
    const wrong = draftProblem(now);
    setProblem(wrong ?? "");
    if (wrong) return;
    if (draftChanges(now, was).reminders) askToNotify(now.reminders);
    if (Object.keys(draftChanges(now, was)).length === 0) onClose();
    // Guests who'll still be invited would see it's changed: whether they're told is asked first.
    else if (staying > 0 && seenChanges(now, was) && telling === null) setTelling("asking");
    else if (event.repeating) setAsking(true);
    else void change("all");
  }
  function tell(answer: boolean) {
    setTelling(answer);
    if (event?.repeating) setAsking(true);
    else void change("all", answer);
  }
  // Kept from another calendar, its guests are as they were invited from there.
  const ours = !event || invitedHere(event);
  /** Guests who were invited and still are, who'd be told it's changed. */
  const staying = !ours ? 0 : was.guests.filter((guest) => now.guests.some((each) => (each.user ?? each.email) === (guest.user ?? guest.email))).length;
  const inviting = newGuests(now, event ? was : null).length > 0;

  /** Back as it was, it has the reminders it had, rather than what's nearest to those it was given. */
  const turned = useRef<{ from: readonly number[]; to: readonly number[] } | null>(null);
  function turn(allDay: boolean) {
    if (!now.reminders) return set({ ...now, allDay });
    const reminders = turned.current?.to === now.reminders ? turned.current.from : remindersFor(allDay, now.reminders);
    turned.current = { from: now.reminders, to: reminders };
    set({ ...now, allDay, reminders });
  }

  const place = draftPlace(now, event);
  const field = (key: string, label: string, control: ReactNode) => (
    <div className="field">
      <label htmlFor={`${id}-${key}`}>{label}</label>
      {control}
    </div>
  );
  const moment = (key: "start" | "end", label: string, day: string, time: string, onDay: (day: string) => void, onTime: (time: string) => void) => (
    <div className="field">
      <label htmlFor={`${id}-${key}`}>{label}</label>
      <div className={now.allDay ? undefined : "calendar-moment"}>
        <input id={`${id}-${key}`} type="date" className="path-input" required value={day} min={key === "end" ? now.day : undefined} onChange={(changed) => changed.target.value && onDay(changed.target.value)} />
        {!now.allDay && <input type="time" className="path-input" required aria-label={`${label} at`} value={time} onChange={(changed) => changed.target.value && onTime(changed.target.value)} />}
      </div>
    </div>
  );
  return (
    <CalendarSheet title={event ? "Edit event" : "New event"} className="booking-edit" busy={busy} onClose={close}>
      <form onSubmit={save}>
        <fieldset className="calendar-form" disabled={busy}>
          {field("title", "Title", <input ref={title} id={`${id}-title`} className="path-input" maxLength={500} autoComplete="off" value={now.title} onChange={(changed) => set({ ...now, title: changed.target.value })} />)}
          <div className="calendar-when">
            {moment("start", "Starts", now.day, now.time, (day) => set(startingAt(now, day)), (time) => set(startingAt(now, now.day, time)))}
            {moment("end", "Ends", now.endDay, now.endTime, (endDay) => set({ ...now, endDay }), (endTime) => set({ ...now, endTime }))}
            {place && <p className="field-help">{place} time</p>}
            <label className="booking-listed">
              <input type="checkbox" checked={now.allDay} onChange={(changed) => turn(changed.target.checked)} />
              All day
            </label>
          </div>
          <RepeatField id={`${id}-repeat`} draft={now} onChange={(repeat) => set({ ...now, repeat })} />
          {ours && <GuestsField guests={now.guests} senders={senders} onChange={(guests) => set({ ...now, guests })} onConnectMail={onConnectMail} />}
          {ours && senders && senders.length > 1 && now.guests.some((guest) => !guest.user) && (
            <SenderField id={`${id}-from`} senders={senders} from={now.from} onChange={(from) => set({ ...now, from })} />
          )}
          {field(
            "location",
            "Location",
            <LocationField
              id={`${id}-location`} draft={now}
              onChange={(location) => set({ ...now, location, call: false })}
              // Back to a call, it's the one it had.
              onCall={(call) => set({ ...now, call, location: call === was.call ? was.location : "" })}
            />,
          )}
          <RemindersField key={String(now.allDay)} reminders={now.reminders} allDay={now.allDay} onChange={(reminders) => set({ ...now, reminders })} />
          {field("notes", "Notes", <textarea id={`${id}-notes`} className="path-input" rows={2} maxLength={20000} value={now.notes} onChange={(changed) => set({ ...now, notes: changed.target.value })} />)}
          <label className="booking-listed">
            <input type="checkbox" checked={now.busy} onChange={(changed) => set({ ...now, busy: changed.target.checked })} />
            Counts as busy
          </label>
          {error && (
            <p className="error-message" role="alert">
              {error}
            </p>
          )}
          {asking ? (
            <WhichOnes asks="Change which ones?" busy={busy} one={!repeatsOtherwise(now, was)} onChoose={(which) => void change(which)} />
          ) : (
            <div className="side-sheet-actions">
              <button className="button primary" disabled={busy}>
                {busy ? "Saving…" : inviting ? "Save and invite" : "Save"}
              </button>
              <button type="button" className="button secondary" disabled={busy} onClick={onClose}>
                Cancel
              </button>
            </div>
          )}
        </fieldset>
      </form>
      {telling === "asking" && (
        <Ask
          title={`Tell ${staying === 1 ? "your guest" : `${staying} guests`} it’s changed?`}
          lines={[]}
          onClose={() => setTelling(null)}
        >
          <ChangedWhen now={now} was={was} />
          <div className="calendar-ask-choices">
            <button type="button" className="button primary" onClick={() => tell(true)}>
              Save and tell them
            </button>
            <button type="button" className="button secondary" onClick={() => tell(false)}>
              Save without telling them
            </button>
            <button type="button" className="button secondary" onClick={() => setTelling(null)}>
              Cancel
            </button>
          </div>
        </Ask>
      )}
    </CalendarSheet>
  );
}
