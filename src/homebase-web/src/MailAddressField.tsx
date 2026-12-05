import { useEffect, useId, useRef, useState } from "react";
import type { KeyboardEvent, ReactNode } from "react";
import { api, SignedOutError } from "./api";
import { addresses, written } from "./mailApi";
import type { MailPerson } from "./mailApi";

/** How long typing has to pause before people are asked for. */
const ASK_AFTER = 150;

/** Where the address being typed starts and ends: between the separators either side of the caret. */
function typing(value: string, caret: number) {
  const before = value.slice(0, caret);
  const start = Math.max(before.lastIndexOf(","), before.lastIndexOf(";")) + 1;
  const rest = value.slice(caret);
  const after = rest.search(/[,;]/);
  const end = after < 0 ? value.length : caret + after;
  return { start, end, text: value.slice(start, end).trim() };
}

/**
 * To, Cc or Bcc (docs/mail.md, Addresses to write to): addresses with commas between, and, as one
 * is typed, the people from the person's own mail whose name or address starts with it, those
 * they've written to first. ↑ and ↓ move through them, Enter or Tab takes one, Escape puts them away,
 * and so does going on typing something nobody matches.
 */
export default function MailAddressField({
  id,
  label,
  value,
  onChange,
  onSignedOut,
  extra,
}: {
  id: string;
  label: string;
  value: string;
  onChange: (value: string) => void;
  onSignedOut: () => void;
  extra?: ReactNode;
}) {
  const input = useRef<HTMLInputElement>(null);
  const listId = useId();
  const [people, setPeople] = useState<MailPerson[]>([]);
  const [active, setActive] = useState(0);
  // What's being typed, as last asked about: answers that arrive for something else are left.
  const [asked, setAsked] = useState("");
  const asking = useRef<{ timer?: number; controller?: AbortController }>({});
  const open = people.length > 0;

  useEffect(
    () => () => {
      window.clearTimeout(asking.current.timer);
      asking.current.controller?.abort();
    },
    [],
  );

  function close() {
    window.clearTimeout(asking.current.timer);
    asking.current.controller?.abort();
    setPeople([]);
    setAsked("");
  }

  /** Asks who matches what's being typed where the caret is, a moment after typing pauses. */
  function ask(next: string, caret: number) {
    window.clearTimeout(asking.current.timer);
    asking.current.controller?.abort();
    const { text } = typing(next, caret);
    if (!text) {
      close();
      return;
    }
    asking.current.timer = window.setTimeout(() => {
      const controller = new AbortController();
      asking.current.controller = controller;
      api<MailPerson[]>(`/mail/people?q=${encodeURIComponent(text)}`, { signal: controller.signal })
        .then((found) => {
          if (controller.signal.aborted) return;
          // Nobody already in the field is offered again.
          const there = new Set(addresses(next).map((each) => (each.match(/<([^>]+)>/)?.[1] ?? each).trim().toLowerCase()));
          const offered = found.filter((person) => !there.has(person.address.toLowerCase()));
          setPeople(offered);
          setActive(0);
          setAsked(text);
        })
        .catch((failure) => {
          if (failure instanceof SignedOutError) onSignedOut();
          // Otherwise nothing's offered, and the address is typed out in full, as it always could be.
        });
    }, ASK_AFTER);
  }

  /** Puts somebody in place of what's being typed, and a comma after them for the next. */
  function take(person: MailPerson) {
    const field = input.current;
    const caret = field?.selectionStart ?? value.length;
    const { start, end } = typing(value, caret);
    const before = value.slice(0, start).replace(/\s*$/, "");
    const after = value.slice(end).replace(/^[,;]?\s*/, "");
    const lead = before ? `${before} ` : "";
    const chosen = `${lead}${written(person)}, `;
    const next = `${chosen}${after}`;
    onChange(next);
    close();
    window.requestAnimationFrame(() => field?.setSelectionRange(chosen.length, chosen.length));
  }

  function keys(event: KeyboardEvent<HTMLInputElement>) {
    if (!open || event.nativeEvent.isComposing) return;
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      const step = event.key === "ArrowDown" ? 1 : -1;
      setActive((current) => (current + step + people.length) % people.length);
    } else if ((event.key === "Enter" && !event.metaKey && !event.ctrlKey) || event.key === "Tab") {
      event.preventDefault();
      take(people[active]);
    } else if (event.key === "Escape") {
      // Puts the list away, and leaves the sheet open.
      event.preventDefault();
      event.stopPropagation();
      close();
    }
  }

  return (
    <div className="mail-compose-field">
      <label htmlFor={id}>{label}</label>
      <div className="mail-address">
        <input
          id={id}
          ref={input}
          className="path-input"
          value={value}
          onChange={(event) => {
            onChange(event.target.value);
            ask(event.target.value, event.target.selectionStart ?? event.target.value.length);
          }}
          onKeyDown={keys}
          onBlur={close}
          autoCapitalize="none"
          spellCheck={false}
          autoComplete="off"
          role="combobox"
          aria-autocomplete="list"
          aria-expanded={open}
          aria-controls={listId}
          aria-activedescendant={open ? `${listId}-${active}` : undefined}
        />
        <ul id={listId} role="listbox" aria-label={`People to write to, for ${asked || label}`} hidden={!open} className="mail-address-people">
          {people.map((person, index) => (
            <li
              key={person.address}
              id={`${listId}-${index}`}
              role="option"
              aria-selected={index === active}
              // Taken before the field loses its focus, which would put the list away first.
              onMouseDown={(event) => {
                event.preventDefault();
                take(person);
              }}
              onMouseEnter={() => setActive(index)}
            >
              {person.name ? (
                <>
                  <span className="mail-address-name">{person.name}</span>
                  <span className="mail-address-address">{person.address}</span>
                </>
              ) : (
                <span className="mail-address-name">{person.address}</span>
              )}
            </li>
          ))}
        </ul>
      </div>
      {extra}
    </div>
  );
}
