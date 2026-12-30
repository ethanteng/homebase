import { useContext, useEffect, useId, useMemo, useRef, useState } from "react";
import type { FormEvent, ReactNode } from "react";
import { CallsContext } from "./callApi";
import { ChevronDown, Plus, X } from "lucide-react";
import { api, SignedOutError } from "./api";
import { lengthWords, zones } from "./bookingApi";
import type { BookingQuestion, MeetingSettings, MeetingSpan, MeetingType } from "./bookingApi";
import { accountTitle, isOwn } from "./calendarApi";
import type { CalendarGroup } from "./calendarApi";
import { addDays, dateOf, today, zoneHere } from "./calendarTime";
import CalendarSheet from "./CalendarSheet";

const WEEK = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];
/** A Sunday, to name the days of the week from. */
const SUNDAY = "2026-12-13";

const MOST_QUESTIONS = 5;
const MOST_INVITEES = 10;

/** What's asked before one is deleted, from its form or its menu. */
export const deleteQuestion = (name: string) => `Delete ${name}? Its link stops working. Meetings already booked stay.`;

const within = (minutes: number): string => {
  if (minutes === 0) return "None";
  if (minutes % 1440 === 0) return minutes === 1440 ? "1 day" : `${minutes / 1440} days`;
  return lengthWords(minutes);
};

/** A choice among the usual few, with what's there now among them if it isn't one. */
function Choose<T extends number | null>({
  label,
  value,
  usual,
  words,
  onChange,
}: {
  label: string;
  value: T;
  usual: readonly T[];
  words: (value: T) => string;
  onChange: (value: T) => void;
}) {
  const id = useId();
  const all = usual.includes(value) ? usual : [...usual, value].sort((one, other) => (one ?? -1) - (other ?? -1));
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <select id={id} className="path-input" value={String(value)} onChange={(event) => onChange(all[event.target.selectedIndex])}>
        {all.map((each) => (
          <option key={String(each)} value={String(each)}>
            {words(each)}
          </option>
        ))}
      </select>
    </div>
  );
}

/** From one time to another. Midnight at the end of a day is 24:00 to the host, and 00:00 to a clock. */
function Span({ label, span, onChange }: { label: string; span: MeetingSpan; onChange: (span: MeetingSpan) => void }) {
  return (
    <span className="booking-span">
      <input type="time" className="path-input" required value={span.from} aria-label={`${label}, from`} onChange={(event) => onChange({ ...span, from: event.target.value })} />
      <span aria-hidden="true">–</span>
      <input
        type="time"
        className="path-input"
        required
        value={span.to === "24:00" ? "00:00" : span.to}
        aria-label={`${label}, to`}
        onChange={(event) => onChange({ ...span, to: event.target.value === "00:00" ? "24:00" : event.target.value })}
      />
    </span>
  );
}

function Remove({ label, onClick }: { label: string; onClick: () => void }) {
  return (
    <button type="button" className="icon-button" aria-label={label} onClick={onClick}>
      <X size={18} />
    </button>
  );
}

/** The next hours to offer when a day gets some more: after its last, or the working day. */
function another(spans: readonly MeetingSpan[]): MeetingSpan {
  const last = spans[spans.length - 1];
  const hour = last ? Number(last.to.slice(0, 2)) + 1 : 9;
  const two = (value: number) => String(value).padStart(2, "0");
  return last ? (hour >= 23 ? { from: "09:00", to: "10:00" } : { from: `${two(hour)}:00`, to: `${two(Math.min(hour + 1, 23))}:00` }) : { from: "09:00", to: "17:00" };
}

/**
 * Something to be booked for (docs/calendar.md, Meeting types), made or changed in one form: what it is, where, which
 * calendar it goes into and when; and, folded away, everything that's usually left as it starts.
 */
export default function MeetingTypeForm({
  type,
  at,
  groups,
  first,
  onClose,
  onDone,
  onSignedOut,
}: {
  /** Null for a new one. */
  type: MeetingType | null;
  /** What its link starts with, up to its own part. */
  at: string;
  groups: readonly CalendarGroup[];
  /** The day weeks start on, 0 for Sunday. */
  first: number;
  onClose: () => void;
  onDone: (result: { saved: MeetingType } | { removed: MeetingType }) => void;
  onSignedOut: (failure: SignedOutError) => void;
}) {
  const id = useId();
  const calls = useContext(CallsContext) !== null;
  const into = useMemo(
    () => groups.flatMap((group) => group.calendars.filter((calendar) => calendar.writable).map((calendar) => ({ calendar, group }))),
    [groups],
  );
  // Bookers of Uncloud's own calendar are emailed from the person's Mail, when they have it.
  const [emailing, setEmailing] = useState<boolean | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    api<unknown>("/calendar/senders", { signal: controller.signal })
      .then((senders) => setEmailing(Array.isArray(senders) && senders.length > 0))
      .catch(() => {
        // Said as it would be without Mail.
      });
    return () => controller.abort();
  }, []);
  const uninvited = (calendar: number) => emailing !== true && into.some((each) => each.calendar.id === calendar && isOwn(each.group));
  const google = (calendar: number) => into.find((each) => each.calendar.id === calendar)?.group.provider === "google";
  const [settings, setSettings] = useState<MeetingSettings>(() => {
    if (type) return type;
    // As the host would start one: in the main calendar of the person's own, Google's first for its Meet, and Uncloud's
    // only when there's no other, since nobody who books is emailed from that.
    const usual = [...into].sort(
      (one, other) =>
        Number(other.calendar.owned) - Number(one.calendar.owned) ||
        Number(other.group.provider === "google") - Number(one.group.provider === "google") ||
        Number(isOwn(one.group)) - Number(isOwn(other.group)) ||
        Number(other.calendar.main) - Number(one.calendar.main),
    )[0];
    return {
      name: "",
      about: "",
      minutes: 30,
      where: usual?.group.provider === "google" ? "meet" : "address",
      address: "",
      zone: zoneHere(),
      hours: WEEK.slice(1, 6).map((day) => ({ day, from: "09:00", to: "17:00" })),
      days: [],
      busy: null,
      block: false,
      calendar: usual?.calendar.id ?? 0,
      before: 0,
      after: 0,
      notice: 240,
      ahead: 60,
      most: null,
      every: null,
      invitees: 1,
      questions: [],
      listed: true,
      on: true,
    };
  });
  const [path, setPath] = useState(type?.path ?? "");
  const named = useRef<HTMLInputElement>(null);
  // A new one starts with its name, once the panel is open.
  useEffect(() => {
    if (!type) named.current?.focus();
  }, [type]);
  const [more, setMore] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const set = (change: Partial<MeetingSettings>) => setSettings((current) => ({ ...current, ...change }));
  // Without one, the day's hours as they were when it was last ticked.
  const [were, setWere] = useState<Record<string, MeetingSpan[]>>({});

  const weekday = (day: string) => new Intl.DateTimeFormat(undefined, { weekday: "short" }).format(dateOf(addDays(SUNDAY, WEEK.indexOf(day))));
  const spansOf = (day: string): MeetingSpan[] => settings.hours.filter((span) => span.day === day).map(({ from, to }) => ({ from, to }));
  const setSpans = (day: string, spans: readonly MeetingSpan[]) =>
    set({ hours: [...settings.hours.filter((span) => span.day !== day), ...spans.map((span) => ({ day, ...span }))] });
  const setDay = (index: number, change: Partial<MeetingSettings["days"][number]>) =>
    set({ days: settings.days.map((each, place) => (place === index ? { ...each, ...change } : each)) });
  const setQuestion = (index: number, change: Partial<BookingQuestion>) =>
    set({ questions: settings.questions.map((each, place) => (place === index ? { ...each, ...change } : each)) });

  async function act(work: () => Promise<{ saved: MeetingType } | { removed: MeetingType }>) {
    setBusy(true);
    setError("");
    try {
      onDone(await work());
    } catch (failure) {
      if (failure instanceof SignedOutError) onSignedOut(failure);
      else setError(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
      setBusy(false);
    }
  }

  function save(event: FormEvent) {
    event.preventDefault();
    const wanted = path.trim().toLowerCase();
    // Only what's asked here: the rest of it, its link and what's wrong with it, is the host's to say.
    const { name, about, minutes, where, address, zone, hours, days, busy: counted, block, calendar, before, after, notice, ahead, most, every, invitees, questions, listed, on } = settings;
    const body = JSON.stringify({
      name, about, minutes, where, address, zone, hours, days, busy: counted, block, calendar, before, after, notice, ahead, most, every, invitees, questions, listed, on,
      ...(wanted ? { path: wanted } : {}),
    });
    void act(async () => {
      const saved = type
        ? await api<MeetingType>(`/calendar/meeting-types/${type.id}`, { method: "PATCH", body })
        : await api<MeetingType>("/calendar/meeting-types", { method: "POST", body });
      return { saved };
    });
  }

  function remove() {
    if (!type || !window.confirm(deleteQuestion(type.name))) return;
    void act(async () => {
      await api(`/calendar/meeting-types/${type.id}`, { method: "DELETE" });
      return { removed: type };
    });
  }

  const field = (key: string, label: string, control: ReactNode, help?: ReactNode) => (
    <div className="field">
      <label htmlFor={`${id}-${key}`}>{label}</label>
      {control}
      {help && <p className="field-help">{help}</p>}
    </div>
  );
  const calendars = groups.flatMap((group) => group.calendars);
  // Google and iCloud can have the same address, and then it takes the provider to tell them apart.
  const titles = groups.map((group) => accountTitle(group, group.calendars));
  const titleOf = (group: CalendarGroup) => {
    const title = accountTitle(group, group.calendars);
    return titles.filter((each) => each === title).length > 1 ? `${title} · ${group.providerName}` : title;
  };
  const order = [...WEEK.slice(first), ...WEEK.slice(0, first)];
  const none = (value: number) => within(value);
  return (
    <CalendarSheet title={type ? type.name : "New booking link"} className="booking-edit" onClose={onClose}>
      <form className="calendar-form" onSubmit={save}>
        {field(
          "name",
          "Name",
          <input ref={named} id={`${id}-name`} className="path-input" value={settings.name} maxLength={100} required autoComplete="off" onChange={(event) => set({ name: event.target.value })} />,
        )}
        <div className="booking-pair">
          <Choose label="Duration" value={settings.minutes} usual={[10, 15, 20, 30, 45, 60, 90, 120]} words={lengthWords} onChange={(minutes) => set({ minutes })} />
          <Choose
            label="Maximum invitees"
            value={settings.invitees}
            usual={Array.from({ length: MOST_INVITEES }, (_, index) => index + 1)}
            words={String}
            onChange={(invitees) => set({ invitees })}
          />
        </div>
        {field(
          "where",
          "Location",
          <select id={`${id}-where`} className="path-input" value={settings.where} onChange={(event) => set({ where: event.target.value as MeetingSettings["where"] })}>
            {(google(settings.calendar) || settings.where === "meet") && <option value="meet">Google Meet</option>}
            {(calls || settings.where === "call") && <option value="call">Uncloud call</option>}
            <option value="address">Address or link</option>
            <option value="phone">Phone (I call them)</option>
          </select>,
        )}
        {settings.where === "address" &&
          field(
            "address",
            "Address or link",
            <input
              id={`${id}-address`}
              className="path-input"
              value={settings.address}
              maxLength={500}
              required
              placeholder="A place, or a call’s link"
              autoComplete="off"
              onChange={(event) => set({ address: event.target.value })}
            />,
          )}
        {field(
          "calendar",
          "Add to calendar",
          <select
            id={`${id}-calendar`}
            className="path-input"
            value={into.some((each) => each.calendar.id === settings.calendar) ? settings.calendar : ""}
            required
            onChange={(event) => {
              const calendar = Number(event.target.value);
              // A Meet is only Google's to make.
              set({ calendar, ...(settings.where === "meet" && !google(calendar) ? { where: "address" as const } : {}) });
            }}
          >
            {!into.some((each) => each.calendar.id === settings.calendar) && <option value="">Choose a calendar</option>}
            {into.map(({ calendar, group }) => (
              <option key={calendar.id} value={calendar.id}>
                {calendar.name === accountTitle(group, group.calendars) ? titleOf(group) : `${calendar.name} · ${titleOf(group)}`}
              </option>
            ))}
          </select>,
          uninvited(settings.calendar) && "Bookers get a calendar file, not an emailed invitation.",
        )}
        <fieldset className="booking-hours">
          <legend>Availability</legend>
          {order.map((day) => {
            const spans = spansOf(day);
            return (
              <div key={day} className="booking-hours-day">
                <label>
                  <input
                    type="checkbox"
                    checked={spans.length > 0}
                    onChange={(event) => {
                      if (!event.target.checked) setWere((current) => ({ ...current, [day]: spans }));
                      setSpans(day, event.target.checked ? (were[day] ?? [another([])]) : []);
                    }}
                  />
                  {weekday(day)}
                </label>
                <div>
                  {spans.length === 0 && <span className="muted booking-hours-none">Unavailable</span>}
                  {spans.map((span, index) => (
                    <div key={index} className="booking-hours-span">
                      <Span label={weekday(day)} span={span} onChange={(next) => setSpans(day, spans.map((each, place) => (place === index ? next : each)))} />
                      {index === 0 ? (
                        <button type="button" className="icon-button" aria-label={`More hours on ${weekday(day)}`} onClick={() => setSpans(day, [...spans, another(spans)])}>
                          <Plus size={18} />
                        </button>
                      ) : (
                        <Remove label={`Remove these hours on ${weekday(day)}`} onClick={() => setSpans(day, spans.filter((_, place) => place !== index))} />
                      )}
                    </div>
                  ))}
                </div>
              </div>
            );
          })}
          {settings.days.map((day, index) => (
            <div key={index} className="booking-day">
              <input type="date" className="path-input" required value={day.date} aria-label="Date" onChange={(event) => setDay(index, { date: event.target.value })} />
              <select
                className="path-input"
                aria-label="Hours that day"
                value={day.hours.length > 0 ? "some" : "off"}
                onChange={(event) => setDay(index, { hours: event.target.value === "some" ? [another([])] : [] })}
              >
                <option value="off">Day off</option>
                <option value="some">Other hours</option>
              </select>
              <Remove label="Remove this day" onClick={() => set({ days: settings.days.filter((_, place) => place !== index) })} />
              {day.hours.map((span, place) => (
                <Span key={place} label="That day" span={span} onChange={(next) => setDay(index, { hours: day.hours.map((each, which) => (which === place ? next : each)) })} />
              ))}
            </div>
          ))}
          <button type="button" className="link-button" onClick={() => set({ days: [...settings.days, { date: addDays(today(), 1), hours: [] }] })}>
            <Plus size={16} aria-hidden="true" />
            Add date-specific hours
          </button>
        </fieldset>
        <button type="button" className="booking-more" aria-expanded={more} onClick={() => setMore((open) => !open)}>
          More options
          <ChevronDown size={18} aria-hidden="true" />
        </button>
        {more && (
          <>
            {field(
              "about",
              "Description",
              <textarea id={`${id}-about`} className="path-input" rows={3} value={settings.about} maxLength={2000} onChange={(event) => set({ about: event.target.value })} />,
            )}
            {field(
              "zone",
              "Time zone",
              <select id={`${id}-zone`} className="path-input" value={settings.zone} onChange={(event) => set({ zone: event.target.value })}>
                {zones(settings.zone, zoneHere()).map((each) => (
                  <option key={each} value={each}>
                    {each.replace(/_/g, " ")}
                  </option>
                ))}
              </select>,
            )}
            <div className="booking-pair">
              <Choose label="Buffer before" value={settings.before} usual={[0, 5, 10, 15, 30, 45, 60]} words={none} onChange={(before) => set({ before })} />
              <Choose label="Buffer after" value={settings.after} usual={[0, 5, 10, 15, 30, 45, 60]} words={none} onChange={(after) => set({ after })} />
            </div>
            <div className="booking-pair">
              <Choose label="Minimum notice" value={settings.notice} usual={[0, 60, 120, 240, 480, 1440, 2880, 10080]} words={within} onChange={(notice) => set({ notice })} />
              <Choose label="Date range" value={settings.ahead} usual={[7, 14, 30, 60, 90, 180, 365]} words={(days) => `${days} days ahead`} onChange={(ahead) => set({ ahead })} />
            </div>
            <div className="booking-pair">
              <Choose<number | null>
                label="Meeting limit"
                value={settings.most}
                usual={[null, 1, 2, 3, 4, 5, 6, 8, 10]}
                words={(most) => (most === null ? "No limit" : `${most} per day`)}
                onChange={(most) => set({ most })}
              />
              <Choose<number | null>
                label="Start time increments"
                value={settings.every}
                usual={[null, 15, 30, 60]}
                words={(every) => (every === null ? "Same as duration" : lengthWords(every))}
                onChange={(every) => set({ every })}
              />
            </div>
            <fieldset className="booking-questions">
              <legend>Invitee questions</legend>
              {settings.questions.map((question, index) => (
                <div key={question.id || index} className="booking-question">
                  <input
                    className="path-input"
                    value={question.label}
                    maxLength={200}
                    required
                    aria-label={`Question ${index + 1}`}
                    onChange={(event) => setQuestion(index, { label: event.target.value })}
                  />
                  <Remove label={`Remove question ${index + 1}`} onClick={() => set({ questions: settings.questions.filter((_, place) => place !== index) })} />
                  <label>
                    <input type="checkbox" checked={question.required} onChange={(event) => setQuestion(index, { required: event.target.checked })} />
                    Required
                  </label>
                  <label>
                    <input type="checkbox" checked={question.long} onChange={(event) => setQuestion(index, { long: event.target.checked })} />
                    Multiple lines
                  </label>
                </div>
              ))}
              {settings.questions.length < MOST_QUESTIONS && (
                <button
                  type="button"
                  className="link-button"
                  onClick={() =>
                    set({
                      questions: [
                        ...settings.questions,
                        { id: `q${1 + Math.max(0, ...settings.questions.map((each) => Number(/^q(\d+)$/.exec(each.id)?.[1] ?? 0)))}`, label: "", long: false, required: false },
                      ],
                    })
                  }
                >
                  <Plus size={16} aria-hidden="true" />
                  Add a question
                </button>
              )}
            </fieldset>
            <fieldset className="booking-counted">
              <legend>Calendars to check for conflicts</legend>
              {groups.map((group) => (
                // Every account can have a Work of its own, so each is under whose it is.
                <div key={group.id} role="group" aria-label={titleOf(group)}>
                  {/* One that's its calendar's own name says whose it is already. */}
                  {groups.length > 1 && titleOf(group) !== group.calendars[0]?.name && <p className="field-help">{titleOf(group)}</p>}
                  {group.calendars.map((calendar) => (
                    <label key={calendar.id}>
                      <input
                        type="checkbox"
                        checked={settings.busy ? settings.busy.includes(calendar.id) : calendar.busy}
                        onChange={(event) => {
                          const now = settings.busy ?? calendars.filter((each) => each.busy).map((each) => each.id);
                          const next = event.target.checked ? [...now, calendar.id] : now.filter((each) => each !== calendar.id);
                          // The same ones as are marked busy is those, whichever they come to be.
                          const usual = calendars.every((each) => each.busy === next.includes(each.id));
                          set({ busy: usual ? null : next });
                        }}
                      />
                      <span>{calendar.name}</span>
                    </label>
                  ))}
                </div>
              ))}
              <label className="booking-block">
                <input type="checkbox" checked={settings.block} onChange={(event) => set({ block: event.target.checked })} />
                <span>Block out the time on these calendars when meetings are booked</span>
              </label>
            </fieldset>
            <div className="field">
              <label htmlFor={`${id}-path`}>Link</label>
              <input
                id={`${id}-path`}
                className="path-input"
                value={path}
                maxLength={60}
                placeholder={type ? undefined : "From its name"}
                required={type !== null}
                autoCapitalize="none"
                autoCorrect="off"
                spellCheck={false}
                autoComplete="off"
                aria-describedby={`${id}-path-whole`}
                onChange={(event) => setPath(event.target.value)}
              />
              <p id={`${id}-path-whole`} className="field-help">
                {at.replace(/^https?:\/\//, "")}
                {path.trim().toLowerCase()}
              </p>
            </div>
            <div className="field">
              <label className="booking-listed">
                <input
                  type="checkbox"
                  checked={settings.listed}
                  aria-describedby={`${id}-listed`}
                  onChange={(event) => set({ listed: event.target.checked })}
                />
                Show on my booking page
              </label>
              <p id={`${id}-listed`} className="field-help">
                {settings.listed ? `Listed at ${at.replace(/^https?:\/\//, "").replace(/\/$/, "")}.` : "Only people with its link can book it."}
              </p>
            </div>
            {type && (
              <button type="button" className="link-button danger" disabled={busy} onClick={remove}>
                Delete this link
              </button>
            )}
          </>
        )}
        {error && (
          <p className="error-message" role="alert">
            {error}
          </p>
        )}
        <div className="side-sheet-actions">
          <button className="button primary" disabled={busy}>
            {busy ? "Saving…" : "Save"}
          </button>
          <button type="button" className="button secondary" disabled={busy} onClick={onClose}>
            Cancel
          </button>
        </div>
      </form>
    </CalendarSheet>
  );
}
