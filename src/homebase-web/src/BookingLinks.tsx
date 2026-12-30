import { useCallback, useEffect, useId, useRef, useState } from "react";
import type { FormEvent, ReactNode } from "react";
import { CalendarPlus, Check, Copy, CopyPlus, Ellipsis, LoaderCircle, Plus, Trash2, TriangleAlert } from "lucide-react";
import { api } from "./api";
import { lengthWords } from "./bookingApi";
import type { Booking, BookingName, MeetingType } from "./bookingApi";
import type { CalendarAccount, CalendarGroup } from "./calendarApi";
import { dateOf, dayOf, timeWords, today } from "./calendarTime";
import CalendarSheet from "./CalendarSheet";
import Menu, { MenuItem } from "./Menu";
import MeetingTypeForm, { deleteQuestion } from "./MeetingTypeForm";
import Notice from "./Notice";

function CopyButton({ text, label, words = "Copy link", className }: { text: string; label: string; words?: string; className: string }) {
  const [copied, setCopied] = useState(false);
  useEffect(() => {
    if (!copied) return;
    const timer = window.setTimeout(() => setCopied(false), 2500);
    return () => window.clearTimeout(timer);
  }, [copied]);
  return (
    <button
      type="button"
      className={className}
      aria-label={`${copied ? "Copied" : "Copy"} ${label}`}
      onClick={() => {
        void navigator.clipboard?.writeText(text).then(
          () => setCopied(true),
          () => setCopied(false),
        );
      }}
    >
      {copied ? <Check size={16} aria-hidden="true" /> : <Copy size={16} aria-hidden="true" />}
      {copied ? "Copied" : words}
    </button>
  );
}

const whereWords = (type: MeetingType) =>
  type.where === "meet" ? "Google Meet" : type.where === "phone" ? "Phone call" : type.where === "call" ? "Uncloud call" : /^https?:\/\//.test(type.address) ? "Video call" : type.address;

/** "Today, 2:00 PM", or "Wed, Dec 16, 11:00 AM". */
function bookingWords(start: string) {
  const at = new Date(start);
  const day = dayOf(at);
  const words =
    day === today()
      ? "Today"
      : new Intl.DateTimeFormat(undefined, {
          weekday: "short", month: "short", day: "numeric", ...(day.slice(0, 4) === today().slice(0, 4) ? {} : { year: "numeric" }),
        }).format(dateOf(day));
  return `${words}, ${timeWords(at)}`;
}

/**
 * Calendar › Booking links (docs/calendar.md, The web app): the person's name in their links, each thing they can be
 * booked for with its link to copy, its switch and a menu to duplicate or delete it, and what's coming up that's been
 * booked.
 */
export default function BookingLinksPage({
  accounts,
  groups,
  problem,
  first,
  revision,
  onOpen,
  onError,
}: {
  accounts: CalendarAccount[] | null;
  groups: readonly CalendarGroup[];
  problem: ReactNode;
  /** The day weeks start on, 0 for Sunday. */
  first: number;
  /** Goes up when anything in the calendars changes, to read what's booked again. */
  revision: number;
  /** Opens a booking's event, as the schedule does. */
  onOpen: (booking: Booking) => void;
  onError: (failure: unknown) => void;
}) {
  const [name, setName] = useState<BookingName | null>(null);
  const [types, setTypes] = useState<MeetingType[] | null>(null);
  const [bookings, setBookings] = useState<Booking[] | null>(null);
  const [turning, setTurning] = useState<ReadonlySet<string>>(new Set());
  const [editing, setEditing] = useState<MeetingType | "new" | null>(null);
  const [naming, setNaming] = useState<"first" | "change" | null>(null);
  // A copy just made, shown for a moment where it's come in the list.
  const [fresh, setFresh] = useState<string | null>(null);
  const [notice, setNotice] = useState<{ text: string; copy?: string } | null>(null);
  const [openingCopy, setOpeningCopy] = useState<string | null>(null);
  const dismissNotice = useCallback(() => setNotice(null), []);

  useEffect(() => {
    // A copy may be turning on or off when Open is clicked. Wait for its latest saved settings.
    if (!openingCopy || turning.has(openingCopy)) return;
    setEditing(types?.find((each) => each.id === openingCopy) ?? null);
    setOpeningCopy(null);
  }, [openingCopy, turning, types]);

  const failed = useRef(onError);
  failed.current = onError;
  // One read earlier can answer after something has been changed since.
  const epoch = useRef(0);
  const listEpoch = useRef(0);
  const loadTypes = useCallback(async () => {
    const mine = ++listEpoch.current;
    try {
      const list = await api<MeetingType[]>("/calendar/meeting-types");
      if (mine === listEpoch.current) setTypes(list);
    } catch (failure) {
      if (mine === listEpoch.current) throw failure;
    }
  }, []);
  const load = useCallback(async () => {
    const mine = ++epoch.current;
    const [named, booked] = await Promise.all([
      api<BookingName>("/calendar/name"),
      api<Booking[]>("/calendar/bookings"),
      loadTypes(),
    ]);
    if (mine !== epoch.current) return;
    setName(named);
    setBookings(booked);
  }, [loadTypes]);
  useEffect(() => {
    void load().catch((failure: unknown) => failed.current(failure));
  }, [load, revision]);

  /** Does something to one of them, which waits until it's done before anything else can be done to it. */
  async function busyWith(type: MeetingType, work: () => Promise<void>) {
    if (turning.has(type.id)) return;
    setTurning((current) => new Set(current).add(type.id));
    try {
      await work();
    } catch (failure) {
      onError(failure);
    } finally {
      setTurning((current) => {
        const rest = new Set(current);
        rest.delete(type.id);
        return rest;
      });
    }
  }

  const turn = (type: MeetingType) =>
    busyWith(type, async () => {
      const saved = await api<MeetingType>(`/calendar/meeting-types/${type.id}`, { method: "PATCH", body: JSON.stringify({ on: !type.on }) });
      setTypes((current) => current && current.map((each) => (each.id === saved.id ? saved : each)));
      void loadTypes().catch(failed.current);
    });

  // The copy comes just after it, turned off, to be changed before it's turned on.
  const duplicate = (type: MeetingType) =>
    busyWith(type, async () => {
      const copy = await api<MeetingType & { insertAfter?: string }>(`/calendar/meeting-types/${type.id}/duplicate`, { method: "POST" });
      // The server has made it even if reading the list again fails or another row changes meanwhile.
      setTypes((current) => {
        if (!current || current.some((each) => each.id === copy.id)) return current;
        const after = current.findIndex((each) => each.id === (copy.insertAfter ?? type.id));
        const at = after === -1 ? current.length : after + 1;
        return [...current.slice(0, at), copy, ...current.slice(at)];
      });
      setFresh(copy.id);
      setNotice({ text: `${copy.name} is made.`, copy: copy.id });
      void loadTypes().catch(failed.current);
    });

  const remove = (type: MeetingType) => {
    if (!window.confirm(deleteQuestion(type.name))) return;
    void busyWith(type, async () => {
      await api(`/calendar/meeting-types/${type.id}`, { method: "DELETE" });
      setTypes((current) => current && current.filter((each) => each.id !== type.id));
      setNotice({ text: `${type.name} is deleted.` });
      void loadTypes().catch(failed.current);
    });
  };

  const start = () => (name?.name ? setEditing("new") : setNaming("first"));
  const empty = types !== null && types.length === 0 && (bookings ?? []).length === 0;
  const address = name?.name ? name.at + name.name : null;
  const noticeCopy = notice?.copy;
  return (
    <div className="booking-links">
      <div className="page-heading">
        <h1>Booking links</h1>
        {types !== null && name !== null && accounts !== null && !empty && (
          <button type="button" className="button primary" onClick={start}>
            <Plus size={18} aria-hidden="true" />
            New link
          </button>
        )}
      </div>
      {problem}
      {(types === null || name === null || accounts === null) && !problem && (
        <div className="file-loading" role="status">
          <LoaderCircle className="spin" size={24} />
          Loading…
        </div>
      )}
      {types !== null && name !== null && accounts !== null && (
        <>
          {empty ? (
            <div className="empty-state">
              <CalendarPlus size={35} aria-hidden="true" />
              <button type="button" className="button primary" onClick={start}>
                <Plus size={18} aria-hidden="true" />
                New link
              </button>
            </div>
          ) : (
            <>
              {address && (
                <p className="booking-address">
                  <span>
                    {name.at.replace(/^https?:\/\//, "")}
                    <strong>{name.name}</strong>
                  </span>
                  <CopyButton text={address} label="the link to your page" words="Copy" className="link-button" />
                  <button type="button" className="link-button" aria-label="Change your name and link" onClick={() => setNaming("change")}>
                    Change
                  </button>
                </p>
              )}
              {!name.reachable && types.length > 0 && (
                <p className="share-reach">
                  <TriangleAlert size={18} aria-hidden="true" />
                  <span>Nobody outside your home can open these until Access from anywhere is on.</span>
                </p>
              )}
              {types.length > 0 && (
                <ul className="booking-types booking-type-rows">
                  {types.map((type) => (
                    <li key={type.id} className={fresh === type.id ? "booking-new" : undefined} onAnimationEnd={() => setFresh(null)}>
                      <button type="button" className={`booking-type${type.on ? "" : " off"}`} disabled={turning.has(type.id)} onClick={() => setEditing(type)}>
                        <strong>{type.name}</strong>
                        <span>
                          {lengthWords(type.minutes)} · {whereWords(type)}
                        </span>
                        {type.problem && <span className="calendar-problem">{type.problem}</span>}
                      </button>
                      {type.on && type.link && <CopyButton text={type.link} label={`the link to ${type.name}`} className="button secondary" />}
                      <button type="button" role="switch" className="switch" aria-checked={type.on} aria-label={type.name} disabled={turning.has(type.id)} onClick={() => void turn(type)} />
                      <Menu label={`More for ${type.name}`} trigger={<Ellipsis size={18} />} className="menu-right" disabled={turning.has(type.id)}>
                        <MenuItem icon={<CopyPlus size={18} />} onClick={() => void duplicate(type)}>
                          Duplicate
                        </MenuItem>
                        <hr />
                        <MenuItem icon={<Trash2 size={18} />} look="danger" onClick={() => remove(type)}>
                          Delete…
                        </MenuItem>
                      </Menu>
                    </li>
                  ))}
                </ul>
              )}
              {bookings !== null && bookings.length > 0 && (
                <section aria-labelledby="booking-coming">
                  <h2 id="booking-coming">Coming up</h2>
                  <ul className="booking-types booking-coming">
                    {bookings.map((booking) => {
                      const off = booking.state === "cancelled";
                      const line = (
                        <>
                          <span className="booking-coming-when">{bookingWords(booking.start)}</span>
                          <span className="booking-coming-who">
                            <strong>
                              {booking.name}
                              {booking.others.length > 0 && ` and ${booking.others.length === 1 ? "1 other" : `${booking.others.length} others`}`}
                            </strong>
                            <span> · {booking.type}</span>
                            {booking.reason && <em>{booking.reason}</em>}
                          </span>
                          {off && <span className="booking-cancelled">Cancelled</span>}
                        </>
                      );
                      return (
                        <li key={booking.id} className={off ? "off" : undefined}>
                          {booking.event && !off ? (
                            <button type="button" className="booking-coming-line" onClick={() => onOpen(booking)}>
                              {line}
                            </button>
                          ) : (
                            <div className="booking-coming-line">{line}</div>
                          )}
                        </li>
                      );
                    })}
                  </ul>
                </section>
              )}
            </>
          )}
        </>
      )}
      {naming && name && (
        <NameForm
          name={name}
          onClose={() => setNaming(null)}
          onNamed={(next) => {
            epoch.current += 1;
            setName(next);
            setNaming(null);
            if (naming === "first") setEditing("new");
            void load().catch((failure: unknown) => failed.current(failure));
          }}
        />
      )}
      {editing && name && (
        <MeetingTypeForm
          key={editing === "new" ? "new" : editing.id}
          type={editing === "new" ? null : editing}
          at={`${name.at}${name.name ?? ""}/`}
          groups={groups}
          first={first}
          onClose={() => setEditing(null)}
          onDone={(result) => {
            setEditing(null);
            if ("saved" in result) {
              const { saved } = result;
              setTypes((current) => current && (current.some((each) => each.id === saved.id)
                ? current.map((each) => each.id === saved.id ? saved : each)
                : [...current, saved]));
            } else {
              const { removed } = result;
              setTypes((current) => current && current.filter((each) => each.id !== removed.id));
              setNotice({ text: `${removed.name} is deleted.` });
            }
            void loadTypes().catch(failed.current);
          }}
          onSignedOut={(failure) => onError(failure)}
        />
      )}
      {notice && (
        <Notice
          text={notice.text}
          onDismiss={dismissNotice}
          action={noticeCopy ? { label: "Open", run: () => setOpeningCopy(noticeCopy) } : undefined}
        />
      )}
    </div>
  );
}

/** What bookers see the person called, and their part of their links: asked for once, before the first, and changed whenever they like. */
function NameForm({ name, onClose, onNamed }: { name: BookingName; onClose: () => void; onNamed: (name: BookingName) => void }) {
  const id = useId();
  const [shown, setShown] = useState(name.shown ?? "");
  const [value, setValue] = useState(name.name ?? name.suggestion ?? "");
  const input = useRef<HTMLInputElement>(null);
  // Once the panel is open: a panel that opens gives its focus to the first thing in it, which closes it.
  useEffect(() => input.current?.select(), []);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  async function save(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError("");
    try {
      // The name goes as it's shown here, changed or not: one that came from the old link would turn into the new one's.
      const body = JSON.stringify({ name: value.trim().toLowerCase(), shown: shown.trim() });
      onNamed(await api<BookingName>("/calendar/name", { method: "PUT", body }));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
      setBusy(false);
    }
  }
  return (
    <CalendarSheet title="Your booking page" onClose={onClose}>
      <form className="calendar-form" onSubmit={(event) => void save(event)}>
        <div className="field">
          <label htmlFor={`${id}-shown`}>Your name</label>
          <input
            ref={input}
            id={`${id}-shown`}
            className="path-input"
            value={shown}
            maxLength={100}
            autoComplete="name"
            required
            onChange={(event) => setShown(event.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor={id}>Link</label>
          <input
            id={id}
            className="path-input"
            value={value}
            maxLength={40}
            autoCapitalize="none"
            autoCorrect="off"
            spellCheck={false}
            autoComplete="off"
            required
            aria-describedby={`${id}-whole`}
            onChange={(event) => setValue(event.target.value)}
          />
          <p id={`${id}-whole`} className="field-help">
            {name.at.replace(/^https?:\/\//, "")}
            {value.trim().toLowerCase()}
          </p>
          {name.name && <p className="field-help">Links you’ve already sent keep working.</p>}
        </div>
        {error && (
          <p className="error-message" role="alert">
            {error}
          </p>
        )}
        <div className="calendar-form-actions">
          <button className="button primary" disabled={busy}>
            {name.name ? "Save" : "Next"}
          </button>
          <button type="button" className="button secondary" disabled={busy} onClick={onClose}>
            Cancel
          </button>
        </div>
      </form>
    </CalendarSheet>
  );
}

