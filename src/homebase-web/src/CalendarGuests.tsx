import { useEffect, useId, useRef, useState } from "react";
import { X } from "lucide-react";
import { api } from "./api";
import type { GuestChoice, GuestOffer, GuestSender } from "./calendarApi";

/** Who a guest is, to tell two apart: somebody at home by who they are here, anybody else by their address. */
export const guestKey = (guest: GuestChoice) => (guest.user ? `user:${guest.user}` : `email:${(guest.email ?? "").trim().toLowerCase()}`);

/** What's typed is somebody's address, with or without their name before it: "Dana Park <dana@parkfamily.net>". */
function typedAddress(text: string): GuestChoice | null {
  const named = /^\s*"?([^"<]*?)"?\s*<\s*([^<>\s]+@[^<>\s]+\.[^<>\s]+)\s*>\s*$/.exec(text);
  if (named) return { email: named[2], name: named[1].trim() || null };
  const plain = text.trim().replace(/[,;]+$/, "");
  return /^[^\s@<>,;]+@[^\s@<>,;]+\.[^\s@<>,;]+$/.test(plain) ? { email: plain } : null;
}

const initial = (name: string) => [...name.trim()][0]?.toUpperCase() ?? "?";

/**
 * Who's invited to an event of the person's own calendar (docs/calendar.md, Guests): people at home, who have it in
 * their own calendar, and anybody by their address, who's emailed it from the person's Mail. Names are offered as
 * they're typed, from both.
 */
export function GuestsField({
  guests,
  senders,
  onChange,
  onConnectMail,
}: {
  guests: readonly GuestChoice[];
  /** Where invitations can go from; none without Mail, when only people at home can be invited. Null until it's known. */
  senders: readonly GuestSender[] | null;
  onChange: (guests: GuestChoice[]) => void;
  /** Takes them to where a mail account is connected. */
  onConnectMail?: () => void;
}) {
  const id = useId();
  const input = useRef<HTMLInputElement>(null);
  const [typed, setTyped] = useState("");
  const [offers, setOffers] = useState<{ query: string; people: GuestOffer[] } | null>(null);
  const [active, setActive] = useState(0);
  const query = typed.trim();
  const listed = offers?.query === query ? offers.people.filter((offer) => !guests.some((guest) => guestKey(guest) === guestKey(offer))) : [];

  // A moment after typing pauses, as Mail's addresses are.
  useEffect(() => {
    if (!query || typedAddress(query)) return;
    const controller = new AbortController();
    const timer = window.setTimeout(() => {
      api<GuestOffer[]>(`/calendar/guests?q=${encodeURIComponent(query)}`, { signal: controller.signal })
        .then((answer) => {
          if (controller.signal.aborted) return;
          setOffers({ query, people: answer });
          setActive(0);
        })
        .catch(() => {
          // Nobody offered: an address can still be typed whole.
        });
    }, 150);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [query]);

  const add = (guest: GuestChoice) => {
    if (!guests.some((each) => guestKey(each) === guestKey(guest))) onChange([...guests, guest]);
    setTyped("");
    setOffers(null);
    input.current?.focus();
  };
  const take = () => {
    if (listed[active]) add(listed[active]);
    else if (typedAddress(typed)) add(typedAddress(typed)!);
    else return false;
    return true;
  };
  // Without Mail, an address can be put in, but isn't sent anything: that's said, with where Mail is.
  const byEmail = guests.some((guest) => !guest.user) || typed.includes("@");
  const noMail = senders !== null && senders.length === 0 && byEmail;
  const open = listed.length > 0;
  return (
    <div className="field calendar-guests-field">
      <label htmlFor={id}>Guests</label>
      <div className="calendar-guest-box" onClick={() => input.current?.focus()}>
        {guests.map((guest) => {
          const name = guest.name ?? guest.email ?? "Somebody";
          return (
            <span key={guestKey(guest)} className={`calendar-chip${guest.user ? " home" : ""}`} title={guest.email && guest.name ? guest.email : undefined}>
              {guest.user && (
                <span className="calendar-initial" aria-hidden="true">
                  {initial(name)}
                </span>
              )}
              {name}
              <button type="button" aria-label={`Remove ${name}`} onClick={() => onChange(guests.filter((each) => guestKey(each) !== guestKey(guest)))}>
                <X size={14} />
              </button>
            </span>
          );
        })}
        <input
          ref={input}
          id={id}
          type="text"
          role="combobox"
          aria-expanded={open}
          aria-controls={`${id}-people`}
          aria-activedescendant={open ? `${id}-${active}` : undefined}
          autoComplete="off"
          placeholder={guests.length === 0 ? "Names or email addresses" : undefined}
          value={typed}
          onChange={(event) => {
            // Pasted with commas, each is its own.
            const parts = event.target.value.split(/[,;\n]/);
            if (parts.at(-1)!.trim() !== query) setOffers(null);
            if (parts.length > 1) {
              const found = parts.slice(0, -1).map(typedAddress).filter((each): each is GuestChoice => each !== null);
              if (found.length > 0) onChange([...guests, ...found.filter((each) => !guests.some((guest) => guestKey(guest) === guestKey(each)))]);
              setTyped(parts.at(-1)!);
            } else setTyped(event.target.value);
          }}
          onKeyDown={(event) => {
            if (event.key === "ArrowDown" && open) {
              event.preventDefault();
              setActive((active + 1) % listed.length);
            } else if (event.key === "ArrowUp" && open) {
              event.preventDefault();
              setActive((active - 1 + listed.length) % listed.length);
            } else if (event.key === "Enter" || (event.key === "Tab" && typed.trim())) {
              if (take()) event.preventDefault();
            } else if (event.key === "Escape" && open) {
              event.preventDefault();
              event.stopPropagation();
              setOffers(null);
            } else if (event.key === "Backspace" && typed === "" && guests.length > 0) onChange(guests.slice(0, -1));
          }}
          onBlur={() => {
            // An address typed whole and left is meant.
            if (typedAddress(typed)) add(typedAddress(typed)!);
          }}
        />
      </div>
      {open && (
        <ul id={`${id}-people`} role="listbox" aria-label="People" className="calendar-people">
          {listed.map((offer, index) => {
            const name = offer.name ?? offer.email ?? "";
            return (
              <li
                key={guestKey(offer)}
                id={`${id}-${index}`}
                role="option"
                aria-selected={index === active}
                // Before the field loses the focus.
                onMouseDown={(event) => {
                  event.preventDefault();
                  add(offer);
                }}
              >
                <span className={`calendar-initial${offer.user ? " home" : ""}`} aria-hidden="true">
                  {initial(name)}
                </span>
                <span>
                  {name}
                  <span className="muted">{offer.user ? "At home" : offer.name ? offer.email : ""}</span>
                </span>
              </li>
            );
          })}
        </ul>
      )}
      {noMail && (
        <p className="calendar-no-mail">
          To invite people by email,{" "}
          {onConnectMail ? (
            <button type="button" className="link-button" onClick={onConnectMail}>
              connect an email account
            </button>
          ) : (
            "connect an email account"
          )}
          .
        </p>
      )}
    </div>
  );
}

/** Where an event's invitations are sent from, when there's more than one place they can be. */
export function SenderField({ id, senders, from, onChange }: { id: string; senders: readonly GuestSender[]; from: string | null; onChange: (from: string) => void }) {
  return (
    <div className="field">
      <label htmlFor={id}>Send invitations from</label>
      {/* One that's gone isn't sent from: the host goes on from the first there is. */}
      <select id={id} className="path-input" value={senders.some((sender) => sender.address === from) ? from! : (senders[0]?.address ?? "")} onChange={(event) => onChange(event.target.value)}>
        {senders.map((sender) => (
          <option key={sender.address} value={sender.address}>
            {sender.address}
          </option>
        ))}
      </select>
    </div>
  );
}
