import { useEffect, useImperativeHandle, useLayoutEffect, useRef, useState } from "react";
import type { Ref } from "react";
import { Paperclip, Star } from "lucide-react";
import { useWindowVirtualizer } from "@tanstack/react-virtual";
import { shortDate } from "./mailApi";
import type { MailConversationSummary } from "./mailApi";

/** How near the end of what's loaded the next page is asked for, in rows. */
const AHEAD = 10;

/** The app's header, which stays over the top of the window. */
const HEADER = 68;

/** Where somebody is in the list: the row at the top of the window, and how far down the window it starts. */
export interface ListPlace {
  id: number;
  within: number;
}

/**
 * What a click on a row asks for: to open it, or, with Shift, to choose the rows from the last one
 * clicked to it, or, with ⌘ (Ctrl elsewhere), to add it to the rows chosen or take it away.
 */
export type RowPick = "open" | "range" | "toggle";

export interface MailRowsHandle {
  /** Where somebody is in the list now, or null when it isn't showing. */
  place: () => ListPlace | null;
  /** Where on the page the window would start to be back at that place, or null without the row. */
  topFor: (place: ListPlace) => number | null;
}

/**
 * A mailbox's conversations, drawn only where the window is (docs/mail.md, The web app): a mailbox
 * can hold tens of thousands, and only those in sight, and a few either side, are on the page. The
 * page scrolls as it does everywhere else in Uncloud; the rows know where they are within it. The
 * next page is asked for as the last ones loaded come near.
 */
export default function MailRows({
  items,
  more,
  complete,
  onMore,
  openId,
  onOpen,
  selected,
  marks,
  ref,
}: {
  items: MailConversationSummary[];
  /** Whether there's a page after these, and the next can be asked for now. */
  more: boolean;
  /** Whether these are all there are. */
  complete: boolean;
  onMore: () => void;
  openId: number | null;
  onOpen: (id: number, pick: RowPick) => void;
  /** The conversations chosen together, to do something to all at once. */
  selected: ReadonlySet<number>;
  /** Each account's colour, when there's more than one account to tell apart. */
  marks: Map<string, number> | null;
  ref?: Ref<MailRowsHandle>;
}) {
  const list = useRef<HTMLUListElement>(null);
  // Where the list starts on the page, which the rows' places are counted from.
  const [top, setTop] = useState(0);

  useLayoutEffect(() => {
    const measure = () => {
      const element = list.current;
      if (element) setTop(Math.round(element.getBoundingClientRect().top + window.scrollY));
    };
    measure();
    window.addEventListener("resize", measure);
    return () => window.removeEventListener("resize", measure);
  });

  const rows = useWindowVirtualizer({
    count: items.length,
    estimateSize: () => 96,
    overscan: 8,
    scrollMargin: top,
    getItemKey: (index) => items[index].id,
  });
  const shown = rows.getVirtualItems();
  const last = shown.at(-1)?.index ?? -1;

  // The row at the top of the window, and where it was in the window. Rows are placed by the page, not
  // the browser, so the browser can't keep somebody's place when mail comes in above it: when it
  // does, the window moves down with the row, so what's being read stays put. Rows above it that are
  // measured as they're drawn move the window themselves, so this goes by where the row is in the
  // window rather than by how far down the list it went.
  const anchor = useRef<{ id: number; within: number } | null>(null);
  // On a phone the list is out of sight while a conversation is open, but still laid out, so its rows
  // keep their sizes; the window is the conversation's then, and the list leaves it alone.
  const away = () => !!list.current && window.getComputedStyle(list.current).visibility === "hidden";
  const remember = () => {
    if (away()) {
      anchor.current = null;
      return;
    }
    const below = window.scrollY + HEADER;
    const row = rows.getVirtualItems().find((each) => each.end > below);
    anchor.current = row && items[row.index] ? { id: items[row.index].id, within: row.start - window.scrollY } : null;
  };
  const rememberRef = useRef(remember);
  rememberRef.current = remember;

  useEffect(() => {
    const scrolled = () => rememberRef.current();
    window.addEventListener("scroll", scrolled, { passive: true });
    return () => window.removeEventListener("scroll", scrolled);
  }, []);

  // Kept after every drawing, as rows are measured and the list's own place settles; compared with
  // only when the list itself has changed.
  const drawn = useRef(items);
  useLayoutEffect(() => {
    const before = anchor.current;
    if (drawn.current !== items && before && window.scrollY > top) {
      // The rows drawn are measured afresh, as the ones just drawn may only now have been measured.
      const index = items.findIndex((item) => item.id === before.id);
      const now =
        rows.getVirtualItems().find((each) => each.key === before.id)?.start ??
        (index >= 0 ? rows.measurementsCache[index]?.start : undefined);
      const by = now === undefined ? 0 : now - window.scrollY - before.within;
      if (by !== 0) window.scrollBy(0, by);
    }
    drawn.current = items;
    remember();
  });

  useImperativeHandle(ref, () => ({
    place: () => {
      if (away()) return null;
      const below = window.scrollY + HEADER;
      const row = rows.getVirtualItems().find((each) => each.end > below);
      return row && items[row.index] ? { id: items[row.index].id, within: row.start - window.scrollY } : null;
    },
    topFor: (place) => {
      const index = items.findIndex((item) => item.id === place.id);
      const start = index >= 0 ? rows.measurementsCache[index]?.start : undefined;
      return start === undefined ? null : Math.max(0, start - place.within);
    },
  }));

  useEffect(() => {
    if (more && last >= items.length - AHEAD) onMore();
  }, [more, last, items.length, onMore]);

  return (
    <ul ref={list} className="mail-rows" style={{ height: rows.getTotalSize() }}>
      {shown.map((row) => {
        const item = items[row.index];
        return (
          <li
            key={row.key}
            data-index={row.index}
            ref={rows.measureElement}
            className={row.index === items.length - 1 ? "last" : undefined}
            style={{ transform: `translateY(${row.start - rows.options.scrollMargin}px)` }}
            // How many there are in all isn't known while there's another page to come.
            aria-setsize={complete ? items.length : -1}
            aria-posinset={row.index + 1}
          >
            <button
              type="button"
              className={`mail-row${item.unread ? " unread" : ""}${item.id === openId ? " active" : ""}${selected.has(item.id) ? " selected" : ""}`}
              aria-current={item.id === openId ? "true" : undefined}
              // Shift and ⌘ choose rows rather than the text across them.
              onMouseDown={(event) => {
                if (event.shiftKey || event.metaKey || event.ctrlKey) event.preventDefault();
              }}
              onClick={(event) =>
                onOpen(item.id, event.shiftKey ? "range" : event.metaKey || event.ctrlKey ? "toggle" : "open")
              }
            >
              {selected.has(item.id) && <span className="sr-only">Selected: </span>}
              <span className="mail-row-top">
                {marks && <span className={`account-mark m${marks.get(item.account) ?? 0}`} aria-hidden="true" />}
                <span className="mail-row-from">{item.from.join(", ") || "Unknown sender"}</span>
                {/* How many messages, with the people who wrote them: a pill of its own, so it's
                    never read into the date after it. */}
                {item.messages > 1 && (
                  <span className="mail-row-count" title={`${item.messages.toLocaleString()} messages`}>
                    <span aria-hidden="true">{item.messages.toLocaleString()}</span>
                    <span className="sr-only">{`, ${item.messages.toLocaleString()} messages, `}</span>
                  </span>
                )}
                <time dateTime={item.latest}>{shortDate(item.latest)}</time>
              </span>
              <span className="mail-row-subject">
                {item.flagged && <Star size={14} className="mail-star" fill="currentColor" aria-label="Starred" />}
                {item.attachments && <Paperclip size={14} aria-label="Has attachments" />}
                <span>{item.subject || "(no subject)"}</span>
              </span>
              {item.snippet && <span className="mail-row-snippet">{item.snippet}</span>}
              {item.labels.length > 0 && (
                <span className="mail-row-labels">
                  {item.labels.map((label) => (
                    <span key={label} className="mail-chip">
                      {label}
                    </span>
                  ))}
                </span>
              )}
            </button>
          </li>
        );
      })}
    </ul>
  );
}
