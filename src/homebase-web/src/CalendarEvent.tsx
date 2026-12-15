import { useEffect, useState } from "react";
import { ExternalLink, MapPin, Repeat, Video } from "lucide-react";
import { api, SignedOutError } from "./api";
import CalendarSheet from "./CalendarSheet";
import { calendarMark, webAddress } from "./calendarApi";
import type { CalendarAccount, CalendarEvent, CalendarEventWhole, CalendarGuest, CalendarView } from "./calendarApi";
import { elsewhereWords, whenWords, zoneHere } from "./calendarTime";

const ANSWERS: Record<CalendarGuest["answer"], string> = {
  accepted: "Going",
  tentative: "Maybe",
  declined: "Not going",
  none: "No answer",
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

/**
 * An event opened to all it is (docs/calendar.md, The schedule): when, here and in its own time zone,
 * where, its call, who's coming and what each answered, its notes, which the host has cleaned, and its
 * way to where it's changed. What the schedule knew is shown at once, and the rest as it comes.
 */
export default function CalendarEventSheet({
  event,
  calendar,
  account,
  revision,
  onClose,
  onSignedOut,
}: {
  event: CalendarEvent;
  calendar: CalendarView | undefined;
  account: CalendarAccount | undefined;
  /** Goes up when its calendar changes, to read it again. */
  revision: number;
  onClose: () => void;
  onSignedOut: () => void;
}) {
  const [whole, setWhole] = useState<CalendarEventWhole | null>(null);
  const [error, setError] = useState("");
  const [everybody, setEverybody] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    api<CalendarEventWhole>(`/calendar/events/${encodeURIComponent(event.id)}?zone=${encodeURIComponent(zoneHere())}`, {
      signal: controller.signal,
    })
      .then((answer) => {
        setWhole(answer);
        setError("");
      })
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof SignedOutError) onSignedOut();
        else setError(failure instanceof Error ? failure.message : "Couldn’t open that event.");
      });
    return () => controller.abort();
  }, [event.id, revision, onSignedOut]);

  const shown = whole ?? event;
  const elsewhere = elsewhereWords(shown);
  const video = webAddress(shown.video);
  const link = webAddress(whole?.link);
  const guests = whole?.guests ?? [];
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
          Repeats
        </p>
      )}
      {video && (
        <a className="button primary" href={video.href} target="_blank" rel="noopener noreferrer">
          <Video size={18} aria-hidden="true" />
          {joinWords(video)}
        </a>
      )}
      {shown.location && <Place location={shown.location} video={video} />}
      {guests.length > 0 && (
        <ul className="calendar-guests" aria-label="Guests">
          {(everybody ? guests : guests.slice(0, GUESTS)).map((guest, index) => (
            <li key={`${guest.email ?? guest.name ?? ""}-${index}`}>
              <span title={guest.name && guest.email ? guest.email : undefined}>
                {guest.name ?? guest.email ?? "Somebody"}
                {guest.self ? <span className="muted"> (you)</span> : guest.organizer && <span className="muted"> · organizer</span>}
              </span>
              <span className={guest.answer === "accepted" ? "calendar-going" : "muted"}>{ANSWERS[guest.answer]}</span>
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
      {link && (
        <a className="calendar-event-open" href={link.href} target="_blank" rel="noopener noreferrer">
          {account?.kind === "google" ? "Open in Google Calendar" : `Open ${link.hostname.replace(/^www\./, "")}`}
          <ExternalLink size={16} aria-hidden="true" />
        </a>
      )}
    </CalendarSheet>
  );
}
