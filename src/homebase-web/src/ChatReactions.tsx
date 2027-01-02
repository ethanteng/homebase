import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import type { ReactNode, RefObject } from "react";
import { createPortal } from "react-dom";
import { LoaderCircle, Search, SmilePlus } from "lucide-react";
import { nameTogether } from "./api";
import { QUICK_REACTIONS } from "./chatApi";
import type { ChatPerson, ChatReaction } from "./chatApi";

/** Unicode's emoji, as scripts/emoji-data.py keeps them: each with its name, and its five skin tones if it has them. */
interface EmojiData {
  unicode: string;
  groups: { name: string; emoji: ([string, string] | [string, string, string[]])[] }[];
}

let loading: Promise<EmojiData> | null = null;

/** The list is loaded the first time a picker opens, not with Chat. */
function loadEmoji(): Promise<EmojiData> {
  loading ??= import("./emoji.json").then(
    (module) => module.default as unknown as EmojiData,
    (failure: unknown) => {
      // The next picker asks again.
      loading = null;
      throw failure;
    },
  );
  return loading;
}

const RECENT = "uncloud.chat.recent";
const TONE = "uncloud.chat.tone";
const MOST_RECENT = 16;

function stored<T>(key: string, fallback: T): T {
  try {
    const value = window.localStorage.getItem(key);
    return value === null ? fallback : (JSON.parse(value) as T);
  } catch {
    return fallback;
  }
}

function keep(key: string, value: unknown) {
  try {
    window.localStorage.setItem(key, JSON.stringify(value));
  } catch {
    // A browser that keeps nothing starts without recent emoji or a tone each time.
  }
}

/** The skin tone last chosen in a picker, 1 to 5, or 0 for none. */
export const chosenTone = () => stored<number>(TONE, 0);

/**
 * The reactions under a message (docs/chat.md, Reactions): each emoji, how many chose it, and the
 * person's own marked. Clicking one adds theirs or takes it back; pointing at one says who.
 */
export function Reactions({
  reactions,
  me,
  people,
  canReact,
  onToggle,
}: {
  reactions: ChatReaction[];
  me: string;
  people: Record<string, ChatPerson>;
  canReact: boolean;
  onToggle: (emoji: string, on: boolean) => void;
}) {
  const adding = useRef<HTMLButtonElement>(null);
  const [picking, setPicking] = useState(false);
  if (reactions.length === 0) return null;
  return (
    <div className="chat-reactions">
      {reactions.map((reaction) => {
        const mine = reaction.people.includes(me);
        const names = nameTogether(
          reaction.people.map((id) => (id === me ? "You" : (people[id]?.name ?? "Somebody"))),
        );
        return (
          <button
            key={reaction.emoji}
            type="button"
            className={`chat-reaction${mine ? " mine" : ""}`}
            aria-pressed={mine}
            aria-label={`${reaction.emoji} ${reaction.people.length.toLocaleString()}: ${names}`}
            title={`${names} reacted with ${reaction.emoji}`}
            disabled={!canReact}
            onClick={() => onToggle(reaction.emoji, !mine)}
          >
            <span className="chat-reaction-emoji">{reaction.emoji}</span>
            <span>{reaction.people.length.toLocaleString()}</span>
          </button>
        );
      })}
      {canReact && (
        <button
          ref={adding}
          type="button"
          className="chat-reaction chat-reaction-add"
          aria-label="Add a reaction"
          title="Add a reaction"
          onClick={() => setPicking(true)}
        >
          <SmilePlus size={15} />
        </button>
      )}
      {picking && (
        <EmojiPicker
          anchor={adding}
          onClose={() => setPicking(false)}
          onChoose={(emoji) => {
            setPicking(false);
            const mine = reactions.find((reaction) => reaction.emoji === emoji)?.people.includes(me) ?? false;
            onToggle(emoji, !mine);
          }}
        />
      )}
    </div>
  );
}

/**
 * Something that floats beside what opened it, above everything else and kept inside the window, and
 * goes away on Escape or a click anywhere else.
 */
export function Popover({
  anchor,
  label,
  className,
  start = false,
  onClose,
  children,
}: {
  anchor: RefObject<HTMLElement | null>;
  label: string;
  className?: string;
  /** Lined up with the start of what opened it, rather than its end. */
  start?: boolean;
  onClose: () => void;
  children: ReactNode;
}) {
  const box = useRef<HTMLDivElement>(null);
  const [place, setPlace] = useState<{ top: number; left: number } | null>(null);

  useLayoutEffect(() => {
    const at = anchor.current?.getBoundingClientRect();
    const element = box.current;
    if (!at || !element) return;
    const { width, height } = element.getBoundingClientRect();
    const margin = 8;
    // Above what opened it when there's room, as the composer's pickers want; below it otherwise.
    const above = at.top - height - margin;
    const top = above >= margin ? above : Math.min(at.bottom + margin, window.innerHeight - height - margin);
    const left = Math.min(Math.max(margin, start ? at.left : at.right - width), window.innerWidth - width - margin);
    setPlace({ top: Math.max(margin, top), left });
  }, [anchor, start]);

  useEffect(() => {
    const away = (event: MouseEvent) => {
      const target = event.target as Node;
      if (!box.current?.contains(target) && !anchor.current?.contains(target)) onClose();
    };
    const key = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        event.stopPropagation();
        onClose();
      }
    };
    document.addEventListener("mousedown", away);
    document.addEventListener("keydown", key, true);
    return () => {
      document.removeEventListener("mousedown", away);
      document.removeEventListener("keydown", key, true);
    };
  }, [anchor, onClose]);

  return createPortal(
    <div
      ref={box}
      className={`chat-popover${className ? ` ${className}` : ""}`}
      role="dialog"
      aria-label={label}
      // Unseen, not hidden, until it's placed: a hidden field can't take the focus it opens with.
      style={place ? { top: place.top, left: place.left } : { top: 0, left: 0, opacity: 0 }}
    >
      {children}
    </div>,
    document.body,
  );
}

/**
 * Choosing an emoji: the six first, then those used lately, then Unicode's whole list in its own
 * groups, found by name. A skin tone, once chosen, is kept for next time. An emoji typed or pasted
 * into the search, from the computer's own emoji picker, can be chosen too.
 */
export function EmojiPicker({
  anchor,
  onChoose,
  onClose,
}: {
  anchor: RefObject<HTMLElement | null>;
  onChoose: (emoji: string) => void;
  onClose: () => void;
}) {
  const [data, setData] = useState<EmojiData | null>(null);
  const [failed, setFailed] = useState(false);
  const [query, setQuery] = useState("");
  const [tone, setTone] = useState(chosenTone);
  const recent = useMemo(() => stored<string[]>(RECENT, []), []);

  useEffect(() => {
    let current = true;
    loadEmoji()
      .then((loaded) => current && setData(loaded))
      .catch(() => current && setFailed(true));
    return () => {
      current = false;
    };
  }, []);

  function choose(emoji: string) {
    keep(RECENT, [emoji, ...recent.filter((other) => other !== emoji)].slice(0, MOST_RECENT));
    onChoose(emoji);
  }

  const toned = (entry: [string, string] | [string, string, string[]]) =>
    tone > 0 && entry.length === 3 ? entry[2][tone - 1] : entry[0];

  const found = useMemo(() => {
    const words = query.toLocaleLowerCase().split(/\s+/).filter(Boolean);
    if (!data || words.length === 0) return null;
    return data.groups
      .flatMap((group) => group.emoji)
      .filter((entry) => {
        const name = entry[1].toLocaleLowerCase().split(/[\s:,]+/);
        return words.every((word) => name.some((part) => part.startsWith(word)));
      })
      .slice(0, 120);
  }, [data, query]);
  // An emoji on its own in the search, as the computer's emoji picker puts one there.
  const typed = query.trim() !== "" && /^\p{Extended_Pictographic}|^\p{Regional_Indicator}|^[0-9#*]️?⃣$/u.test(query.trim())
    && [...new Intl.Segmenter().segment(query.trim())].length === 1
    ? query.trim()
    : null;

  const cell = (emoji: string, name: string) => (
    <button key={emoji} type="button" className="chat-emoji" title={name} aria-label={name} onClick={() => choose(emoji)}>
      {emoji}
    </button>
  );

  return (
    <Popover anchor={anchor} label="Choose an emoji" className="chat-emoji-picker" onClose={onClose}>
      <div className="chat-emoji-quick">{QUICK_REACTIONS.map((emoji) => cell(emoji, emoji))}</div>
      <div className="chat-picker-search">
        <Search size={15} aria-hidden="true" />
        <input
          type="search"
          value={query}
          placeholder="Find an emoji"
          aria-label="Find an emoji"
          autoFocus
          onChange={(event) => setQuery(event.target.value)}
          onKeyDown={(event) => {
            if (event.key !== "Enter") return;
            event.preventDefault();
            if (typed) choose(typed);
            else if (found && found.length > 0) choose(toned(found[0]));
          }}
        />
      </div>
      <div className="chat-emoji-tones" role="radiogroup" aria-label="Skin tone">
        {["✋", "✋🏻", "✋🏼", "✋🏽", "✋🏾", "✋🏿"].map((hand, index) => (
          <button
            key={hand}
            type="button"
            role="radio"
            aria-checked={tone === index}
            aria-label={index === 0 ? "No skin tone" : `Skin tone ${index}`}
            className={`chat-emoji-tone${tone === index ? " chosen" : ""}`}
            onClick={() => {
              setTone(index);
              keep(TONE, index);
            }}
          >
            {hand}
          </button>
        ))}
      </div>
      <div className="chat-emoji-scroll">
        {failed ? (
          <p className="muted chat-picker-note">Uncloud couldn’t load the emoji. Try again.</p>
        ) : data === null ? (
          <div className="chat-picker-note" role="status">
            <LoaderCircle className="spin" size={18} />
          </div>
        ) : found !== null ? (
          <>
            {typed && <div className="chat-emoji-grid">{cell(typed, typed)}</div>}
            {found.length === 0 && !typed ? (
              <p className="muted chat-picker-note">No emoji is called that.</p>
            ) : (
              <div className="chat-emoji-grid">{found.map((entry) => cell(toned(entry), entry[1]))}</div>
            )}
          </>
        ) : (
          <>
            {recent.length > 0 && (
              <section>
                <h3 className="chat-emoji-group">Recently used</h3>
                <div className="chat-emoji-grid">{recent.map((emoji) => cell(emoji, emoji))}</div>
              </section>
            )}
            {data.groups.map((group) => (
              <section key={group.name}>
                <h3 className="chat-emoji-group">{group.name}</h3>
                <div className="chat-emoji-grid">{group.emoji.map((entry) => cell(toned(entry), entry[1]))}</div>
              </section>
            ))}
          </>
        )}
      </div>
    </Popover>
  );
}
