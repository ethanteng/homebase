import { useCallback, useEffect, useId, useMemo, useRef, useState } from "react";
import type { FormEvent, ReactNode } from "react";
import { CalendarPlus, Check, ChevronLeft, ChevronRight, Clock, Globe, Link2Off, LoaderCircle, MapPin, Phone, Plus, Users, Video, X } from "lucide-react";
import { api, ProblemError } from "./api";
import { dayIn, lengthWords, newRequest, placeWords, timeIn, whenIn, zones } from "./bookingApi";
import type { BookedMeeting, BookingOffer, BookingPerson, BookingPlace, BookingRoute } from "./bookingApi";
import { webAddress } from "./calendarApi";
import { addDays, addMonths, dateOf, dayWords, daysFrom, firstWeekday, monthPage, monthWords, weekdayWords, zoneHere } from "./calendarTime";
import PublicFrame from "./PublicFrame";

const problem = (failure: unknown) => (failure instanceof Error ? failure.message : "Uncloud didn’t respond. Try again.");

/** Where somebody who wonders what they've just booked with finds out. */
const UNCLOUD = "https://www.uncloud.life/";

/** The quiet credit at the foot of every booking page. It opens beside the page, so nothing half filled in is lost. */
function Credit() {
  return (
    <footer className="booking-credit">
      <a href={UNCLOUD} target="_blank" rel="noopener noreferrer">
        <img src="/uncloud.png" width="18" height="18" alt="" />
        <span>
          Booked with <strong>Uncloud</strong> · uncloud.life
        </span>
      </a>
    </footer>
  );
}

/**
 * Booking somebody (docs/calendar.md, The booking page), for whoever has the link, at /book: a person's page, one
 * thing to book, and a booker's own booking, to move or cancel. The rest of Uncloud isn't here, and nothing on these
 * pages leads to it.
 */
export default function BookPage({ route }: { route: BookingRoute }) {
  // What was just booked is shown at its own address, so a reload still has it.
  const [at, setAt] = useState<{ route: BookingRoute; booked?: BookedMeeting; zone?: string }>({ route });
  const booked = useCallback((meeting: BookedMeeting, zone: string) => {
    if (meeting.manage) window.history.pushState(null, "", `/book/manage/${meeting.manage}`);
    setAt({ route: { page: "manage", token: meeting.manage ?? "" }, booked: meeting, zone });
    window.scrollTo?.({ top: 0 });
  }, []);
  useEffect(() => {
    // Back from there is the page again as it was opened, not one that thinks it's still booking.
    const back = () => window.location.reload();
    window.addEventListener("popstate", back);
    return () => window.removeEventListener("popstate", back);
  }, []);
  return (
    <PublicFrame className="booking-shell" footer={<Credit />}>
      {at.route.page === "person" ? (
        <Person name={at.route.name} />
      ) : at.route.page === "type" ? (
        <Offer name={at.route.name} type={at.route.type} onBooked={booked} />
      ) : (
        <Manage token={at.route.token} just={at.booked ?? null} zone={at.zone} />
      )}
    </PublicFrame>
  );
}

function Loading() {
  return (
    <div className="file-loading" role="status">
      <LoaderCircle className="spin" size={24} />
      Opening…
    </div>
  );
}

function NotThere({ said }: { said: string }) {
  return (
    <div className="empty-state booking-gone">
      <Link2Off size={36} aria-hidden="true" />
      <h1>This link doesn’t work</h1>
      <p>{said}</p>
    </div>
  );
}

/** Asks for something once, as the page opens. */
function useOpened<T>(path: string) {
  const [got, setGot] = useState<T | null>(null);
  const [failure, setFailure] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    api<T>(path, { signal: controller.signal })
      .then(setGot)
      .catch((error: unknown) => {
        if (!controller.signal.aborted) setFailure(problem(error));
      });
    return () => controller.abort();
  }, [path]);
  return { got, setGot, failure };
}

/**
 * An address that was theirs before, or was typed in capitals, is put right in the address bar, so it's the one that's
 * kept. Only while it's still the one open: somebody can have gone on from it by the time it's known.
 */
function keepAddress(from: string, to: string) {
  const here = window.location.pathname.replace(/\/$/, "");
  if (here !== to && here.toLowerCase() === from) window.history.replaceState(null, "", to);
}

function Person({ name }: { name: string }) {
  const { got: person, failure } = useOpened<BookingPerson>(`/book/${encodeURIComponent(name)}`);
  useEffect(() => {
    if (!person) return;
    document.title = `Book a time with ${person.with}`;
    keepAddress(`/book/${name}`, `/book/${person.path}`);
  }, [person, name]);
  if (failure) return <NotThere said={failure} />;
  if (!person) return <Loading />;
  return (
    <div className="booking-person">
      <h1>{person.with}</h1>
      <ul>
        {person.types.map((type) => (
          <li key={type.path}>
            <a className="booking-choice" href={`/book/${person.path}/${type.path}`}>
              <span>
                <strong>{type.name}</strong>
                <span className="muted">
                  {lengthWords(type.minutes)}
                  {placeWords(type.place) && ` · ${placeWords(type.place)}`}
                </span>
                {type.about && <span className="booking-about">{type.about}</span>}
              </span>
              <ChevronRight size={20} aria-hidden="true" />
            </a>
          </li>
        ))}
      </ul>
    </div>
  );
}

/** Where it is: a call opens, once there's an address to open. */
function Where({ place }: { place: BookingPlace }) {
  const words = placeWords(place);
  if (!words) return null;
  const call = place.kind === "meet" || place.kind === "video" ? webAddress(place.text) : null;
  return (
    <p className="calendar-event-line">
      {place.kind === "phone" ? <Phone size={17} aria-hidden="true" /> : place.kind === "place" ? <MapPin size={17} aria-hidden="true" /> : <Video size={17} aria-hidden="true" />}
      {call ? (
        <a href={call.href} target="_blank" rel="noopener noreferrer">
          {place.kind === "meet" ? words : call.href.replace(/^https?:\/\//, "")}
        </a>
      ) : (
        <span>{words}</span>
      )}
    </p>
  );
}

function ZoneChoice({ zone, others = [], onZone }: { zone: string; others?: string[]; onZone: (zone: string) => void }) {
  const known = useMemo(() => zones(zone, ...others), [zone, others]);
  return (
    <label className="booking-zone">
      <Globe size={17} aria-hidden="true" />
      <select aria-label="Time zone" value={zone} onChange={(event) => onZone(event.target.value)}>
        {known.map((each) => (
          <option key={each} value={each}>
            {each.replace(/_/g, " ")}
          </option>
        ))}
      </select>
    </label>
  );
}

/**
 * A month with the days that have times, and the times of the day chosen. The month is asked for as it's looked at, in
 * whatever time zone the booker says they're in, which can put a time on another day.
 */
function Times({
  path,
  next,
  until,
  zone,
  zones: others,
  revision,
  chosen,
  onZone,
  onChoose,
}: {
  /** Where to ask for times: /book/… less the range. */
  path: string;
  /** The first time there is, whose day it opens on. */
  next: string | null;
  /** The last day worth turning to, where that's known. */
  until?: string;
  zone: string;
  zones: string[];
  /** Goes up when the times have to be asked for again. */
  revision: number;
  chosen: string | null;
  onZone: (zone: string) => void;
  onChoose: (start: string) => void;
}) {
  const now = dayIn(new Date().toISOString(), zone);
  const [day, setDay] = useState(() => (next ? dayIn(next, zone) : now));
  const month = addMonths(day, 0);
  const [read, setRead] = useState<{ key: string; times: string[] } | null>(null);
  const [failure, setFailure] = useState("");
  const key = `${path} ${month} ${zone} ${revision}`;
  useEffect(() => {
    const controller = new AbortController();
    setFailure("");
    api<{ times: string[] }>(`/book/${path}/times?${new URLSearchParams({ from: month, to: addMonths(month, 1), zone })}`, { signal: controller.signal })
      .then((answer) => setRead({ key, times: answer.times }))
      .catch((error: unknown) => {
        if (!controller.signal.aborted) setFailure(problem(error));
      });
    return () => controller.abort();
  }, [key, path, month, zone]);
  const times = read?.key === key ? read.times : null;

  // The zone changing can move the time it opened on to another day, or another month.
  const opened = useRef(zone);
  useEffect(() => {
    if (opened.current === zone) return;
    opened.current = zone;
    const kept = chosen ?? next;
    if (kept) setDay(dayIn(kept, zone));
  }, [zone, chosen, next]);

  const free = useMemo(() => new Set((times ?? []).map((time) => dayIn(time, zone))), [times, zone]);
  // Turned to a month, the first of its days with any.
  const shown = times && !free.has(day) ? ([...free].sort()[0] ?? null) : day;
  const onDay = (times ?? []).filter((time) => dayIn(time, zone) === shown);
  const first = firstWeekday();
  const { from, weeks } = monthPage(month, first);
  const last = until ? addDays(until, 1) : null;
  return (
    <div className="booking-times">
      <div className="booking-month">
        <div className="booking-month-head">
          <h2 aria-live="polite">{monthWords(month)}</h2>
          <button type="button" className="icon-button" aria-label="The month before" disabled={month <= addMonths(now, 0)} onClick={() => setDay(addMonths(month, -1))}>
            <ChevronLeft size={20} />
          </button>
          <button
            type="button"
            className="icon-button"
            aria-label="The month after"
            disabled={last !== null && addMonths(month, 1) > last}
            onClick={() => setDay(addMonths(month, 1))}
          >
            <ChevronRight size={20} />
          </button>
        </div>
        <div className={`booking-days${times ? "" : " loading"}`} role="group" aria-label={monthWords(month)}>
          {daysFrom(from, 7).map((each) => (
            <span key={each} aria-hidden="true">
              {weekdayWords(dateOf(each))}
            </span>
          ))}
          {daysFrom(from, weeks * 7).map((each) =>
            addMonths(each, 0) !== month ? (
              <span key={each} />
            ) : (
              <button
                key={each}
                type="button"
                className={each === now ? "today" : undefined}
                disabled={!free.has(each)}
                aria-pressed={each === shown && free.has(each)}
                aria-label={dayWords(each)}
                onClick={() => setDay(each)}
              >
                {dateOf(each).getDate()}
              </button>
            ),
          )}
        </div>
        <ZoneChoice zone={zone} others={others} onZone={onZone} />
      </div>
      <div className="booking-slots">
        {failure ? (
          <p className="error-message" role="alert">
            {failure}
          </p>
        ) : !times ? (
          <LoaderCircle className="spin muted" size={22} role="status" aria-label="Loading times" />
        ) : shown === null || onDay.length === 0 ? (
          <p className="muted">No times this month.</p>
        ) : (
          <>
            <h3>{dayWords(shown)}</h3>
            <ul>
              {onDay.map((time) => (
                <li key={time}>
                  <button type="button" className="button secondary" aria-pressed={time === chosen} onClick={() => onChoose(time)}>
                    {timeIn(time, zone)}
                  </button>
                </li>
              ))}
            </ul>
          </>
        )}
      </div>
    </div>
  );
}

function When({ start, end, zone }: { start: string; end: string; zone: string }) {
  const [day, times] = whenIn(start, end, zone);
  return (
    <p className="booking-when">
      <strong>{day}</strong>
      <strong>{times}</strong>
      <span className="muted">{zone.replace(/_/g, " ")}</span>
    </p>
  );
}

const endOf = (start: string, minutes: number) => new Date(new Date(start).getTime() + minutes * 60000).toISOString();

function Offer({ name, type, onBooked }: { name: string; type: string; onBooked: (meeting: BookedMeeting, zone: string) => void }) {
  const path = `${encodeURIComponent(name)}/${encodeURIComponent(type)}`;
  const { got: offer, failure } = useOpened<BookingOffer>(`/book/${path}`);
  const [zone, setZone] = useState(zoneHere);
  const [start, setStart] = useState<string | null>(null);
  const [revision, setRevision] = useState(0);
  const [taken, setTaken] = useState("");
  // Kept while another time is chosen, so it needn't be typed again.
  const [filled, setFilled] = useState<Record<string, string>>({});
  const [others, setOthers] = useState<string[]>([]);
  // What's been sent from here, each with its id, for as long as the page is open: one that went wrong can have been booked
  // all the same, so what's sent in its place says so.
  const sent = useRef<{ what: string; id: string }[]>([]);
  useEffect(() => {
    if (!offer) return;
    document.title = `${offer.name} with ${offer.with}`;
    keepAddress(`/book/${name}/${type}`, `/book/${offer.person}/${offer.path}`);
  }, [offer, name, type]);
  if (failure) return <NotThere said={failure} />;
  if (!offer) return <Loading />;
  return (
    <div className="booking-card">
      <div className="booking-what">
        <p className="muted">{offer.with}</p>
        <h1>{offer.name}</h1>
        <p className="calendar-event-line">
          <Clock size={17} aria-hidden="true" />
          {lengthWords(offer.minutes)}
        </p>
        <Where place={offer.place} />
        {offer.about && <p className="booking-about">{offer.about}</p>}
        {start && <When start={start} end={endOf(start, offer.minutes)} zone={zone} />}
      </div>
      {start ? (
        <BookingForm
          offer={offer}
          path={path}
          start={start}
          sent={sent.current}
          filled={filled}
          onFill={setFilled}
          others={others}
          onOthers={setOthers}
          onBack={() => setStart(null)}
          onBooked={(meeting) => onBooked(meeting, zone)}
          onTaken={(said) => {
            setTaken(said);
            setStart(null);
            setRevision((value) => value + 1);
          }}
        />
      ) : (
        <div className="booking-choose">
          {taken && (
            <p className="error-message" role="alert">
              {taken}
            </p>
          )}
          {offer.next === null && revision === 0 ? (
            <p className="muted booking-none">No times are free just now.</p>
          ) : (
            <Times
              path={path}
              next={offer.next}
              until={offer.until}
              zone={zone}
              zones={[offer.zone, zoneHere()]}
              revision={revision}
              chosen={null}
              onZone={setZone}
              onChoose={(time) => {
                setTaken("");
                setStart(time);
                window.scrollTo?.({ top: 0 });
              }}
            />
          )}
        </div>
      )}
    </div>
  );
}

function BookingForm({
  offer,
  path,
  start,
  sent,
  filled,
  onFill,
  others,
  onOthers,
  onBack,
  onBooked,
  onTaken,
}: {
  offer: BookingOffer;
  path: string;
  start: string;
  /** What's been sent already, the last of it last. Added to here. */
  sent: { what: string; id: string }[];
  filled: Record<string, string>;
  onFill: (filled: Record<string, string>) => void;
  /** The addresses of whoever else is invited, a blank one among them while it's being typed. */
  others: readonly string[];
  onOthers: (others: string[]) => void;
  onBack: () => void;
  onBooked: (meeting: BookedMeeting) => void;
  onTaken: (said: string) => void;
}) {
  const id = useId();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  // Somebody just added is who's typed next; coming back to the form starts at its top.
  const [added, setAdded] = useState(false);

  async function book(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    setError("");
    const answers = Object.fromEntries(offer.questions.map((question) => [question.id, filled[`q:${question.id}`] ?? ""]));
    const booking = { start, name: filled.name ?? "", email: (filled.email ?? "").trim(), others: others.map((email) => email.trim()).filter(Boolean), phone: offer.place.kind === "phone" ? (filled.phone ?? "") : null, answers };
    const what = JSON.stringify(booking);
    // The same id each time the same thing is sent, so it's booked once; and anything else is in place of what went before.
    if (sent.at(-1)?.what !== what) sent.push({ what, id: newRequest() });
    const request = sent.at(-1)!.id;
    const instead = sent.map((each) => each.id).filter((id) => id !== request).slice(-10);
    try {
      onBooked(await api<BookedMeeting>(`/book/${path}`, { method: "POST", body: JSON.stringify({ ...booking, request, instead }) }));
    } catch (failure) {
      if (failure instanceof ProblemError && failure.status === 409) onTaken(failure.message);
      else {
        setError(problem(failure));
        setBusy(false);
      }
    }
  }

  const field = (key: string, label: string, { type = "text", autoComplete, required = true, long = false, focus = false }: { type?: string; autoComplete?: string; required?: boolean; long?: boolean; focus?: boolean } = {}) => {
    const shared = {
      id: `${id}-${key}`,
      className: "path-input",
      value: filled[key] ?? "",
      required,
      autoFocus: focus,
    };
    return (
      <div className="field" key={key}>
        <label htmlFor={shared.id}>
          {label}
          {!required && <span className="muted"> (optional)</span>}
        </label>
        {long ? (
          <textarea {...shared} rows={3} maxLength={2000} onChange={(event) => onFill({ ...filled, [key]: event.target.value })} />
        ) : (
          <input {...shared} type={type} autoComplete={autoComplete} maxLength={300} onChange={(event) => onFill({ ...filled, [key]: event.target.value })} />
        )}
      </div>
    );
  };
  return (
    <form className="booking-form" onSubmit={(event) => void book(event)}>
      {field("name", "Name", { autoComplete: "name", focus: true })}
      {field("email", "Email", { type: "email", autoComplete: "email" })}
      {offer.invitees > 1 && (
        <div className="booking-others" role="group" aria-label="Other invitees">
          {others.length > 0 && <p aria-hidden="true">Other invitees</p>}
          {others.map((email, index) => (
            <div key={index}>
              <input
                type="email"
                className="path-input"
                value={email}
                maxLength={300}
                autoComplete="off"
                aria-label={`Email of invitee ${index + 2}`}
                placeholder="Email"
                autoFocus={added && index === others.length - 1}
                onChange={(event) => onOthers(others.map((each, place) => (place === index ? event.target.value : each)))}
              />
              <button type="button" className="icon-button" aria-label={`Remove invitee ${index + 2}`} onClick={() => onOthers(others.filter((_, place) => place !== index))}>
                <X size={18} />
              </button>
            </div>
          ))}
          {others.length + 1 < offer.invitees && (
            <button
              type="button"
              className="link-button"
              onClick={() => {
                setAdded(true);
                onOthers([...others, ""]);
              }}
            >
              <Plus size={16} aria-hidden="true" />
              Add another person
            </button>
          )}
        </div>
      )}
      {offer.place.kind === "phone" && field("phone", "Phone number", { type: "tel", autoComplete: "tel" })}
      {offer.questions.map((question) => field(`q:${question.id}`, question.label, { required: question.required, long: question.long }))}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <div className="calendar-form-actions">
        <button className="button primary" disabled={busy}>
          {busy && <LoaderCircle className="spin" size={16} />}
          {busy ? "Booking…" : "Book"}
        </button>
        <button type="button" className="button secondary" disabled={busy} onClick={onBack}>
          Back
        </button>
      </div>
    </form>
  );
}

const HEADINGS: Record<BookedMeeting["state"], string> = { booked: "You’re booked", cancelled: "Cancelled", past: "This has been" };

/** A booker's own booking: when and where it is, and moving or cancelling it. Just booked, it's in the time zone they chose. */
function Manage({ token, just, zone: chosen }: { token: string; just: BookedMeeting | null; zone?: string }) {
  const [zone, setZone] = useState(() => chosen ?? zoneHere());
  const [meeting, setMeeting] = useState<BookedMeeting | null>(just);
  const [failure, setFailure] = useState("");
  const [doing, setDoing] = useState<"move" | "cancel" | null>(null);
  const path = `/book/manage/${encodeURIComponent(token)}`;
  useEffect(() => {
    if (just) return;
    const controller = new AbortController();
    api<BookedMeeting>(path, { signal: controller.signal })
      .then(setMeeting)
      .catch((error: unknown) => {
        if (!controller.signal.aborted) setFailure(problem(error));
      });
    return () => controller.abort();
  }, [path, just]);
  useEffect(() => {
    if (meeting) document.title = `${meeting.type} with ${meeting.with}`;
  }, [meeting]);
  if (failure) return <NotThere said={failure} />;
  if (!meeting) return <Loading />;
  const done = (next: BookedMeeting) => {
    setMeeting(next);
    setDoing(null);
  };
  const on = meeting.state === "booked";
  let actions: ReactNode = null;
  if (doing === "cancel") actions = <CancelForm path={path} onDone={done} onBack={() => setDoing(null)} />;
  else if (on && doing === null)
    actions = (
      <div className="calendar-form-actions">
        {meeting.movable && (
          <button type="button" className="button secondary" onClick={() => setDoing("move")}>
            Reschedule
          </button>
        )}
        {meeting.cancellable && (
          <button type="button" className="button secondary" onClick={() => setDoing("cancel")}>
            Cancel
          </button>
        )}
        <a className={`button ${meeting.invited === false ? "primary" : "secondary"}`} href={`/api${path}/calendar`} download="meeting.ics">
          <CalendarPlus size={18} aria-hidden="true" />
          Add to calendar
        </a>
      </div>
    );
  return (
    <div className={`booking-card${doing === "move" ? "" : " booking-done"}`}>
      <div className="booking-what">
        <h1 className={on ? "booking-on" : undefined}>
          {on && <Check size={26} strokeWidth={3} aria-hidden="true" />}
          {HEADINGS[meeting.state]}
        </h1>
        <p>
          {meeting.type} with {meeting.with}
        </p>
        <div className={meeting.state === "cancelled" ? "booking-off" : undefined}>
          <When start={meeting.start} end={meeting.end} zone={zone} />
        </div>
        {meeting.state !== "cancelled" && <Where place={meeting.place} />}
        {meeting.state !== "cancelled" && meeting.others.length > 0 && (
          <p className="calendar-event-line">
            <Users size={17} aria-hidden="true" />
            <span>With {new Intl.ListFormat("en").format(meeting.others)}</span>
          </p>
        )}
        {meeting.state === "cancelled" && meeting.cancelledBy === "person" && <p className="muted">{meeting.with} cancelled this.</p>}
        {meeting.reason && <p className="booking-about">{meeting.reason}</p>}
        {on && !meeting.cancellable && <p className="muted">To change this, ask {meeting.with}.</p>}
        {/* Nobody is going to email them, and this page is the only place their link is. */}
        {on && doing === null && meeting.invited === false && <p className="muted">There’s no confirmation email, so add it to your calendar.</p>}
        {actions}
      </div>
      {doing === "move" && <Move path={path} meeting={meeting} zone={zone} onZone={setZone} onDone={done} onBack={() => setDoing(null)} />}
    </div>
  );
}

function CancelForm({ path, onDone, onBack }: { path: string; onDone: (meeting: BookedMeeting) => void; onBack: () => void }) {
  const id = useId();
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  async function cancel(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError("");
    try {
      onDone(await api<BookedMeeting>(`${path}/cancel`, { method: "POST", body: JSON.stringify({ reason }) }));
    } catch (failure) {
      setError(problem(failure));
      setBusy(false);
    }
  }
  return (
    <form className="booking-form" onSubmit={(event) => void cancel(event)}>
      <div className="field">
        <label htmlFor={id}>
          Reason<span className="muted"> (optional)</span>
        </label>
        <textarea id={id} className="path-input" rows={2} maxLength={500} value={reason} autoFocus onChange={(event) => setReason(event.target.value)} />
      </div>
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <div className="calendar-form-actions">
        <button className="button danger" disabled={busy}>
          {busy ? "Cancelling…" : "Cancel this meeting"}
        </button>
        <button type="button" className="button secondary" disabled={busy} onClick={onBack}>
          Keep it
        </button>
      </div>
    </form>
  );
}

function Move({
  path,
  meeting,
  zone,
  onZone,
  onDone,
  onBack,
}: {
  path: string;
  meeting: BookedMeeting;
  zone: string;
  onZone: (zone: string) => void;
  onDone: (meeting: BookedMeeting) => void;
  onBack: () => void;
}) {
  const [start, setStart] = useState<string | null>(null);
  const [revision, setRevision] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  async function move() {
    setBusy(true);
    setError("");
    try {
      onDone(await api<BookedMeeting>(`${path}/move`, { method: "POST", body: JSON.stringify({ start }) }));
    } catch (failure) {
      setError(problem(failure));
      setBusy(false);
      if (failure instanceof ProblemError && failure.status === 409) {
        setStart(null);
        setRevision((value) => value + 1);
      }
    }
  }
  return (
    <div className="booking-choose">
      <Times
        path={path.replace(/^\/book\//, "")}
        next={meeting.start}
        zone={zone}
        zones={[meeting.zone, zoneHere()]}
        revision={revision}
        chosen={start}
        onZone={onZone}
        onChoose={setStart}
      />
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <div className="calendar-form-actions">
        <button type="button" className="button primary" disabled={busy || !start || start === meeting.start} onClick={() => void move()}>
          {busy ? "Moving…" : start && start !== meeting.start ? `Move to ${dayWords(dayIn(start, zone))}, ${timeIn(start, zone)}` : "Move"}
        </button>
        <button type="button" className="button secondary" disabled={busy} onClick={onBack}>
          Back
        </button>
      </div>
    </div>
  );
}
