import { useCallback, useContext, useEffect, useState } from "react";
import { callPath, CallsContext } from "./callApi";
import { Bell, ExternalLink, History, MapPin, Pencil, Repeat, TriangleAlert, Video } from "lucide-react";
import { api, ProblemError, SignedOutError } from "./api";
import { Ask } from "./CalendarKeeping";
import { invitedHere } from "./calendarDraft";
import CalendarSheet from "./CalendarSheet";
import { calendarMark, webAddress } from "./calendarApi";
import type { Which } from "./calendarDraft";
import { WhichOnes } from "./CalendarEventForm";
import { reminderWords } from "./reminding";
import type { CalendarAccount, CalendarAnswer, CalendarEvent, CalendarEventWhole, CalendarGuest, CalendarView } from "./calendarApi";
import { elsewhereWords, whenWords, zoneHere } from "./calendarTime";
import { repeatWords } from "./repeats";

const ANSWERS: Record<CalendarGuest["answer"], string> = {
  accepted: "Going",
  tentative: "Maybe",
  declined: "Not going",
  none: "No answer",
};

/** That deleting it tells its guests: "Its 3 guests are told it’s cancelled." Of one that repeats, what's still to come is. */
const told = (count: number, repeating = false) => {
  const who = count === 1 ? "Its guest is" : `Its ${count} guests are`;
  return repeating ? `${who} told of any still to come.` : `${who} told it’s cancelled.`;
};

/** How many guests are listed before the rest are asked for. */
const GUESTS = 12;

/** "Join Google Meet", by where the call is. */
function joinWords(video: URL) {
  const at = (site: string) => video.hostname === site || video.hostname.endsWith(`.${site}`);
  if (at("meet.google.com")) return "Join Google Meet";
  if (at("zoom.us") || at("zoom.com")) return "Join Zoom";
  if (at("teams.microsoft.com") || at("teams.live.com")) return "Join Teams";
  if (at("webex.com")) return "Join Webex";
  return "Join call";
}

/** Where it is: an address on the web opens, and a place opens on a map. */
function Place({ location, video }: { location: string; video: URL | null }) {
  const address = /https?:\/\/[^\s<>"]+/.exec(location)?.[0].replace(/[.,;)]+$/, "");
  const url = webAddress(address);
  // The call's own address is the button already.
  if (url && video && url.href === video.href && location.trim() === address) return null;
  // Somewhere with a number or a comma in it is an address to find; "Kitchen" isn't.
  const map = !url && /[\d,]/.test(location) ? `https://www.google.com/maps/search/?api=1&query=${encodeURIComponent(location)}` : null;
  const href = url?.href ?? map;
  return (
    <p className="calendar-event-line">
      <MapPin size={17} aria-hidden="true" />
      {href ? (
        <a href={href} target="_blank" rel="noopener noreferrer">
          {location}
        </a>
      ) : (
        <span>{location}</span>
      )}
    </p>
  );
}

const ANSWER_WITH = [
  ["accepted", "Accept"],
  ["tentative", "Maybe"],
  ["declined", "Decline"],
] as const;

/**
 * The person's answer to an event they were asked to, which its provider tells whoever asked them. One that repeats
 * asks whether it's for this one or all of them.
 */
function Answer({
  event,
  whole = false,
  onAnswered,
  onChanged,
  onError,
}: {
  event: CalendarEventWhole;
  /** Whether it's to all of it, as an invitation from somebody at home is, rather than asked of one that repeats. */
  whole?: boolean;
  onAnswered: (event: CalendarEventWhole) => void;
  /** It's not as it was when it was opened: read it again. */
  onChanged: () => void;
  onError: (failure: unknown) => void;
}) {
  const [sending, setSending] = useState<CalendarAnswer | null>(null);
  const [asking, setAsking] = useState<CalendarAnswer | null>(null);

  async function send(answer: CalendarAnswer, all: boolean) {
    setSending(answer);
    setAsking(null);
    try {
      onAnswered(
        await api<CalendarEventWhole>(`/calendar/events/${encodeURIComponent(event.id)}/answer?zone=${encodeURIComponent(zoneHere())}`, {
          method: "POST",
          // What they're answering is what they see: one that has moved since is shown to them again instead.
          body: JSON.stringify({ answer, all, start: event.start, end: event.end }),
        }),
      );
    } catch (failure) {
      if (failure instanceof ProblemError && failure.status === 412) onChanged();
      onError(failure);
    } finally {
      setSending(null);
    }
  }

  const shown = sending ?? asking ?? event.answer;
  return (
    <div className="calendar-answer">
      <div role="group" aria-label="Your answer">
        {ANSWER_WITH.map(([answer, words]) => (
          <button
            key={answer}
            type="button"
            className="button secondary"
            aria-pressed={shown === answer}
            disabled={sending !== null}
            onClick={() => (event.repeating && !whole ? setAsking(answer) : event.answer !== answer && void send(answer, whole))}
          >
            {words}
          </button>
        ))}
      </div>
      {asking && (
        <div role="group" aria-label="Which ones" className="calendar-answer-which">
          <button type="button" className="button secondary" autoFocus onClick={() => void send(asking, false)}>
            This one
          </button>
          <button type="button" className="button secondary" onClick={() => void send(asking, true)}>
            All of them
          </button>
        </div>
      )}
    </div>
  );
}

/**
 * An event opened to all it is (docs/calendar.md, The schedule): when, here and in its own time zone,
 * where, its call, who's coming and what each answered, its notes, which the host has cleaned, and its
 * way to where it's changed. One they were asked to is answered here, one booked through a link of theirs
 * cancelled, and one of their own Uncloud calendar changed or deleted. What the schedule knew is shown at once,
 * and the rest as it comes.
 */
export default function CalendarEventSheet({
  event,
  calendars,
  accounts,
  revision,
  onChanged,
  onEdit,
  onClose,
  onSignedOut,
}: {
  event: CalendarEvent;
  calendars: ReadonlyMap<number, CalendarView>;
  accounts: readonly CalendarAccount[];
  /** Goes up when its calendar changes, to read it again. */
  revision: number;
  /** It's been answered, or cancelled: the schedule has it differently now. */
  onChanged: (said: string) => void;
  /** It's to be changed, as it was just read. */
  onEdit: (event: CalendarEventWhole) => void;
  onClose: () => void;
  onSignedOut: () => void;
}) {
  const [whole, setWhole] = useState<CalendarEventWhole | null>(null);
  const [error, setError] = useState("");
  const [everybody, setEverybody] = useState(false);
  const [busy, setBusy] = useState(false);
  // Deleted, one that repeats asks which of them.
  const [deleting, setDeleting] = useState(false);
  const [askingDelete, setAskingDelete] = useState(false);
  // Goes up to read it again when it's found to have changed.
  const [again, setAgain] = useState(0);
  const fail = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    },
    [onSignedOut],
  );

  useEffect(() => {
    const controller = new AbortController();
    api<CalendarEventWhole>(`/calendar/events/${encodeURIComponent(event.id)}?zone=${encodeURIComponent(zoneHere())}`, {
      signal: controller.signal,
    })
      .then((answer) => {
        setWhole(answer);
        if (again === 0) setError("");
      })
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof SignedOutError) onSignedOut();
        else setError(failure instanceof Error ? failure.message : "Couldn’t open that event.");
      });
    return () => controller.abort();
  }, [event.id, revision, again, onSignedOut]);

  async function cancel() {
    const booked = whole?.booked;
    // Their calendar's provider tells them, where there is one.
    const told = booked?.invited === false ? ` Uncloud doesn’t email them, so let them know at ${booked.email}.` : "";
    if (!booked || !window.confirm(`Cancel this meeting with ${booked.name}?${told}`)) return;
    setBusy(true);
    setError("");
    try {
      await api(`/calendar/bookings/${booked.id}/cancel`, { method: "POST", body: "{}" });
      onChanged(`Your meeting with ${booked.name} is cancelled.`);
      onClose();
    } catch (failure) {
      fail(failure);
      setBusy(false);
    }
  }

  async function remove(which: Which) {
    if (!whole) return;
    setBusy(true);
    setError("");
    try {
      const query = new URLSearchParams({ which, zone: zoneHere(), ...(whole.version && { version: whole.version }) });
      await api(`/calendar/events/${encodeURIComponent(whole.id)}?${query}`, { method: "DELETE" });
      onChanged(`${whole.title || "That event"} is deleted.`);
      onClose();
    } catch (failure) {
      // Changed meanwhile, it's shown as it is now, to be looked at again.
      if (failure instanceof ProblemError && failure.status === 412) setAgain((value) => value + 1);
      setDeleting(false);
      fail(failure);
      setBusy(false);
    }
  }

  const callsAt = useContext(CallsContext);
  const shown = whole ?? event;
  const calendar = calendars.get(shown.calendar);
  const account = accounts.find((each) => each.id === calendar?.account);
  const elsewhere = elsewhereWords(shown);
  const video = webAddress(shown.video);
  const link = webAddress(whole?.link);
  const guests = whole?.guests ?? [];
  // Deleting one still to come tells its guests it's off; one that's been, nobody.
  const guestsTold =
    whole?.canEdit && invitedHere(whole) && (whole.repeating || new Date(whole.end) > new Date()) ? guests.filter((guest) => !guest.organizer).length : 0;
  return (
    <CalendarSheet
      className="calendar-event-sheet"
      title={shown.title || "No title"}
      label={
        calendar && (
          <span className="calendar-event-calendar">
            <span className={`account-mark m${calendarMark(calendar.color)}`} aria-hidden="true" />
            {calendar.name}
          </span>
        )
      }
      onClose={onClose}
    >
      <div className="calendar-event-when">
        {whenWords(shown).map((line) => (
          <span key={line}>{line}</span>
        ))}
        {elsewhere && <span className="muted">{elsewhere}</span>}
      </div>
      {shown.repeating && (
        <p className="calendar-event-line muted">
          <Repeat size={17} aria-hidden="true" />
          {whole?.repeat ? repeatWords(whole.repeat) : "Repeats"}
        </p>
      )}
      {whole?.from && (
        <p className="calendar-event-line muted">
          <History size={17} aria-hidden="true" />
          Was in {whole.from.calendar}
          {whole.from.provider && `, on ${whole.from.provider}`}
        </p>
      )}
      {whole?.canAnswer && (
        <Answer
          event={whole}
          whole={calendar?.account === "uncloud"}
          onAnswered={(answered) => {
            setError("");
            setWhole(answered);
            onChanged("");
          }}
          onChanged={() => setAgain((value) => value + 1)}
          onError={fail}
        />
      )}
      {video && (
        <a className={`button ${whole?.canAnswer ? "secondary" : "primary"}`} href={callPath(video.href, callsAt) ?? video.href} target="_blank" rel="noopener noreferrer">
          <Video size={18} aria-hidden="true" />
          {joinWords(video)}
        </a>
      )}
      {shown.location && <Place location={shown.location} video={video} />}
      {whole?.reminders && whole.reminders.length > 0 && (
        <div className="calendar-event-line muted">
          <Bell size={17} aria-hidden="true" />
          <ul className="calendar-reminders" aria-label="Reminders">
            {whole.reminders.map((minutes) => (
              <li key={minutes}>{reminderWords(minutes, whole.allDay)}</li>
            ))}
          </ul>
        </div>
      )}
      {whole?.booked && whole.booked.unblocked.length > 0 && new Date(whole.end) > new Date() && (
        <p className="calendar-event-line calendar-unblocked">
          <TriangleAlert size={17} aria-hidden="true" />
          <span>Couldn’t block {new Intl.ListFormat("en").format(whole.booked.unblocked)}. Trying again.</span>
        </p>
      )}
      {guests.length > 0 && (
        <ul className="calendar-guests" aria-label="Guests">
          {(everybody ? guests : guests.slice(0, GUESTS)).map((guest, index) => (
            <li key={`${guest.email ?? guest.name ?? ""}-${index}`}>
              <span title={guest.name && guest.email ? guest.email : undefined}>
                {guest.name ?? guest.email ?? "Somebody"}
                {guest.self ? <span className="muted"> (you)</span> : guest.organizer && <span className="muted"> · organizer</span>}
              </span>
              {guest.unsent ? (
                <span className="calendar-unsent" title={guest.unsent}>
                  Not sent
                </span>
              ) : (
                <span className={guest.answer === "accepted" ? "calendar-going" : "muted"}>{ANSWERS[guest.answer]}</span>
              )}
            </li>
          ))}
          {!everybody && guests.length > GUESTS && (
            <li>
              <button type="button" className="link-button" onClick={() => setEverybody(true)}>
                Show all {guests.length.toLocaleString()}
              </button>
            </li>
          )}
        </ul>
      )}
      {whole?.notes && <div className="calendar-notes" dangerouslySetInnerHTML={{ __html: whole.notes.html }} />}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      {/* Made to repeat, it's more than was booked, and is changed where it is. */}
      {whole?.booked?.state === "booked" && !whole.repeating && new Date(whole.end) > new Date() && (
        <button type="button" className="button secondary" disabled={busy} onClick={() => void cancel()}>
          {busy ? "Cancelling…" : "Cancel meeting"}
        </button>
      )}
      {whole?.canEdit &&
        (deleting ? (
          <>
            {guestsTold > 0 && <p className="muted">{told(guestsTold, true)}</p>}
            <WhichOnes asks="Delete which ones?" busy={busy} onChoose={(which) => void remove(which)} />
          </>
        ) : (
          <div className="side-sheet-actions even">
            <button type="button" className="button secondary" disabled={busy} onClick={() => onEdit(whole)}>
              <Pencil size={17} aria-hidden="true" />
              Edit
            </button>
            <button
              type="button"
              className="button danger-outline"
              disabled={busy}
              onClick={() => {
                if (whole.repeating) setDeleting(true);
                else if (guestsTold > 0) setAskingDelete(true);
                else if (window.confirm(`Delete ${whole.title || "this event"}?`)) void remove("all");
              }}
            >
              {busy ? "Deleting…" : "Delete"}
            </button>
          </div>
        ))}
      {askingDelete && whole && (
        <Ask title={`Delete ${whole.title || "this event"}?`} lines={[told(guestsTold)]} onClose={() => setAskingDelete(false)}>
          <div className="calendar-ask-actions">
            <button type="button" className="button secondary" onClick={() => setAskingDelete(false)}>
              Cancel
            </button>
            <button
              type="button"
              className="button danger"
              onClick={() => {
                setAskingDelete(false);
                void remove("all");
              }}
            >
              Delete
            </button>
          </div>
        </Ask>
      )}
      {link && (
        <a className="calendar-event-open" href={link.href} target="_blank" rel="noopener noreferrer">
          {account?.kind === "google" ? "Open in Google Calendar" : `Open ${link.hostname.replace(/^www\./, "")}`}
          <ExternalLink size={16} aria-hidden="true" />
        </a>
      )}
    </CalendarSheet>
  );
}
