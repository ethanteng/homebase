import { useEffect, useId, useRef, useState } from "react";
import type { KeyboardEvent, ReactNode } from "react";
import { api, SignedOutError } from "./api";
import { addresses, separators, written } from "./mailApi";
import type { MailPerson } from "./mailApi";

/** How long typing has to pause before people are asked for. */
const ASK_AFTER = 150;

/** Where the caret is. A collapsed selection's start is the caret; a range uses its start too. */
function caretAt(field: HTMLInputElement) {
  return field.selectionStart ?? field.value.length;
}

/**
 * Where the address being typed starts and ends: between the separators either side of the caret,
 * found as the addresses are read, so a comma in a quoted name ("Doe, Jane") is part of the name.
 */
function typing(value: string, caret: number) {
  const at = separators(value);
  const start = (at.filter((index) => index < caret).pop() ?? -1) + 1;
  const end = at.find((index) => index >= caret) ?? value.length;
  return { start, end, text: value.slice(start, end).trim() };
}

/** Lower case, without accents, in words: as the host compares them. */
function words(text: string) {
  return text
    .normalize("NFD")
    .replace(/\p{M}/gu, "")
    .toLowerCase()
    .split(/[^\p{L}\p{N}]+/u)
    .filter((word) => word.length > 0);
}

/** Whether every word typed starts a word of the person's name or address. */
function matches(person: MailPerson, typed: string) {
  const theirs = words(`${person.name ?? ""} ${person.address}`);
  return words(typed).every((word) => theirs.some((each) => each.startsWith(word)));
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
  // What's being typed, and where that address starts, as last asked about: answers that arrive for
  // something else are left. The place distinguishes the address under the caret from another one
  // that merely begins with the same letters.
  const [asked, setAsked] = useState("");
  const [askedAt, setAskedAt] = useState(0);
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
    setAskedAt(0);
  }

  /**
   * Asks who matches what's being typed where the caret is, a moment after typing pauses. Meanwhile
   * only those offered already who still match stay offered, so Enter or Tab can't take somebody
   * for an address that's been typed over: going on typing narrows the list, and anything else empties it.
   * Moving the caret into another address is that too, and starts again for the one it's in now.
   */
  function ask(next: string, caret: number) {
    const { start, text } = typing(next, caret);
    if (!text) {
      close();
      return;
    }
    // Already showing this address: a click or an arrow that stays inside it changes nothing.
    if (text === asked && start === askedAt) return;
    window.clearTimeout(asking.current.timer);
    asking.current.controller?.abort();
    // Narrowing only counts while the caret stays in the same address. Another address that happens
    // to begin with the same letters is a different one, and the old people must not stay offered for it.
    const extending = asked.length > 0 && start === askedAt && text.toLowerCase().startsWith(asked.toLowerCase());
    const still = extending ? people.filter((person) => matches(person, text)) : [];
    setPeople(still);
    setActive(0);
    setAsked(still.length > 0 ? text : "");
    setAskedAt(start);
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
          setAskedAt(start);
        })
        .catch((failure) => {
          if (failure instanceof SignedOutError) onSignedOut();
          // A failure leaves whoever still matched. The address can be typed out in full, as it always could be.
        });
    }, ASK_AFTER);
  }

  /**
   * Puts somebody in place of what's being typed, and a comma after them for the next.
   * Nothing, when the caret has since moved into a different address: the list was for the one
   * it was in, and taking somebody then would replace the other.
   */
  function take(person: MailPerson) {
    const field = input.current;
    const caret = field ? caretAt(field) : value.length;
    const { start, end, text } = typing(value, caret);
    if (text !== asked || start !== askedAt) {
      close();
      return;
    }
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
    } else if ((event.key === "Enter" && !event.metaKey && !event.ctrlKey) || (event.key === "Tab" && !event.shiftKey)) {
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
            ask(event.target.value, caretAt(event.target));
          }}
          onKeyDown={keys}
          onKeyUp={(event) => {
            // Arrows move the caret without changing what's typed. The list follows it.
            if (event.key === "ArrowLeft" || event.key === "ArrowRight" || event.key === "Home" || event.key === "End")
              ask(event.currentTarget.value, caretAt(event.currentTarget));
          }}
          onClick={(event) => ask(event.currentTarget.value, caretAt(event.currentTarget))}
          onSelect={(event) => ask(event.currentTarget.value, caretAt(event.currentTarget))}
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
