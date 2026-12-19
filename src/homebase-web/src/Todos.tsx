import { Children, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";
import type { ReactNode } from "react";
import {
  Archive, ArchiveRestore, ArrowDown, ArrowLeft, ArrowUp, Calendar, CalendarDays, ChevronDown, ChevronRight, CircleCheck, CircleMinus,
  Ellipsis, Files, FolderInput, GripVertical, Link2, LoaderCircle, NotebookPen, Pencil, Plus, Repeat, SkipForward, Trash2, UsersRound,
} from "lucide-react";
import { SignedOutError } from "./api";
import { dayOf, today } from "./calendarTime";
import DayPicker from "./DayPicker";
import { dayHeading, dayName, overdue, past, timeName, whenName } from "./days";
import type { When } from "./days";
import Menu, { MenuItem } from "./Menu";
import NameIt from "./NameIt";
import Notice from "./Notice";
import { leaveShared, sawShared } from "./notesApi";
import ShareWith from "./ShareWith";
import type { Shareable } from "./ShareWith";
import Sheet from "./Sheet";
import { repeatShort, repeatWords } from "./repeats";
import { canChange, deleteList, listDone, makeList, todosIn } from "./todosApi";
import type { Todo, TodoChange, TodoList } from "./todosApi";
import { NO_LIST, todoStore, under, why } from "./todoStore";
import type { Row, TodoStore } from "./todoStore";
import { unsavedWork } from "./unsaved";
import { useDrag } from "./useDrag";
import { Face, NewMark } from "./Whose";

/** How often they're read again, and how soon while the host is still reading pages. */
const AGAIN = 20_000;
const SOON = 1500;

/** Whether what's completed is shown. */
const COMPLETED = "uncloud.todos.completed";
const shownBefore = () => {
  try {
    return window.localStorage.getItem(COMPLETED) === "yes";
  } catch {
    return false;
  }
};

/** Which lists somebody has opened or shut, by their pages. */
const OPEN_LISTS = "uncloud.todos.open";
/** With no more than this many, they're open until they're shut; with more, shut until they're opened, but for what's in none. */
const FEW = 3;
function remembered(): Record<string, boolean> {
  try {
    const kept: unknown = JSON.parse(window.localStorage.getItem(OPEN_LISTS) ?? "{}");
    return kept !== null && typeof kept === "object" ? (kept as Record<string, boolean>) : {};
  } catch {
    return {};
  }
}

const NONE: When = { day: null, time: null, repeat: null, turn: null };
/** What's said of one that's in no list, where lists are named. */
const NO_LIST_NAME = "No list";
const nameOf = (list: TodoList) => (list.noList ? NO_LIST_NAME : list.name);
/** The same where there's only text to tell one person's from another's of the same name. */
const choiceOf = (list: TodoList) => (list.owner ? `${list.name} (${list.owner.name})` : nameOf(list));

type Asking = { what: "new" } | { what: "rename" | "delete"; list: TodoList } | { what: "move"; row: Row };

/**
 * To-dos (docs/notes.md, The web app): everything for a day by day on the left, what's overdue under today,
 * whether it's in a list or in the middle of a note; and on the right the lists, each a line that opens to
 * everything in it, with its day if it has one. They're all in whatever order somebody drags them into. What's been completed is
 * out of sight unless it's asked for, and then it's where it was: in its list, or after the days. Archived has
 * the lists that have been put away.
 */
export default function Todos({
  userId,
  onSignedOut,
  onOpenNote,
  onShowFile,
  isAdmin,
  onShowLinks,
  onOpenSettings,
  onSawShared,
}: {
  userId: string;
  onSignedOut: () => void;
  onOpenNote: (path: string) => void;
  onShowFile: (path: string) => void;
  isAdmin: boolean;
  onShowLinks: () => void;
  onOpenSettings?: () => void;
  /** After looking at a list that's newly shared with them. */
  onSawShared: () => void;
}) {
  const store = useMemo(() => todoStore(userId), [userId]);
  store.onSignedOut = onSignedOut;
  useSyncExternalStore(store.subscribe, () => store.version);
  const [away, setAway] = useState(false);
  const [completed, setCompleted] = useState(shownBefore);
  const [opened, setOpened] = useState(remembered);
  const [asking, setAsking] = useState<Asking | null>(null);
  const [sharing, setSharing] = useState<Shareable | null>(null);
  const [notice, setNotice] = useState<{ text: string; undo?: () => void } | null>(null);
  const dismiss = useCallback(() => setNotice(null), []);

  useEffect(() => {
    let here = true;
    // Days given to lines of a note a moment ago are there once the note's saved.
    void unsavedWork.settle(3000).then(() => {
      if (here) void store.load();
    });
    const look = () => {
      if (!document.hidden) void store.load();
    };
    const timer = window.setInterval(look, AGAIN);
    window.addEventListener("focus", look);
    return () => {
      here = false;
      window.clearInterval(timer);
      window.removeEventListener("focus", look);
      store.tidy();
    };
  }, [store]);

  const { reading } = store;
  useEffect(() => {
    if (reading === 0) return;
    const timer = window.setTimeout(() => void store.load(), SOON);
    return () => window.clearTimeout(timer);
  }, [store, reading, store.version]);

  const now = today();
  const archivedPaths = new Set(store.archived.map((list) => list.path));
  // Keep archived rows available to edits queued before the archive. Drafts still need to be shown.
  const allRows = (store.rows ?? []).filter((row) =>
    !archivedPaths.has(row.path) || row.adding || row.unsaved !== undefined,
  );
  const rows = allRows.filter((row) => !row.detached && (!row.done || row.justDone));
  // Where what's in no list goes is always there to add to, before there's anything in it and a page for it.
  const lists = store.lists.some((list) => list.noList) ? store.lists : [NO_LIST, ...store.lists];
  const listed = new Set(lists.map((list) => list.path));
  const drafts = allRows.filter((row) =>
    row.detached || (row.adding && row.day === null && !listed.has(row.path)),
  );
  const days = new Map<string, Row[]>();
  for (const row of rows) {
    if (row.day === null) continue;
    const day = under(row.day, now);
    days.set(day, [...(days.get(day) ?? []), row]);
  }
  const byDay = [...days].sort(([a], [b]) => (a < b ? -1 : 1));

  /** Does something to the lists, and says what was done only once it has been. */
  const arrange = async (work: () => Promise<void>, said?: string, undo?: () => void) => {
    try {
      await work();
      if (said) setNotice({ text: said, undo });
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      store.say(why(failure));
    }
  };

  /** Everything in a list, as its page has them. One that couldn't be added is tried again in one place, which is its day. */
  const inCard = (list: TodoList) =>
    rows.filter((row) => row.path === list.path && !(row.adding?.failed && row.day !== null)).sort((a, b) => a.line - b.line);
  /** Nothing that needs somebody to do something about it is out of sight. */
  const waiting = (list: TodoList) => inCard(list).some((row) => row.adding?.failed || (row.unsaved !== undefined && row.day === null));
  const isOpen = (list: TodoList) => waiting(list) || (opened[list.path] ?? (list.noList || store.lists.length <= FEW));
  const keep = (change: Record<string, boolean>) => {
    const next = { ...opened, ...change };
    setOpened(next);
    try {
      window.localStorage.setItem(OPEN_LISTS, JSON.stringify(next));
    } catch {
      // Not remembered, but still open or shut for as long as the page is.
    }
  };
  // One that's newly shared has been looked at once it's been open. It's marked until they're read again, so as to be seen.
  const seeing = useRef(new Set<string>());
  const unseen = lists.filter((list) => list.isNew && isOpen(list) && !seeing.current.has(list.path)).map((list) => list.path).join("\n");
  useEffect(() => {
    if (!unseen) return;
    const sees = unseen.split("\n");
    for (const path of sees) seeing.current.add(path);
    Promise.all(sees.map(sawShared))
      .catch(() => sees.forEach((path) => seeing.current.delete(path)))
      .finally(onSawShared);
  }, [unseen, onSawShared]);

  const putBack = (list: TodoList) => arrange(() => store.archive(list, false));
  const archive = (list: TodoList) => arrange(() => store.archive(list, true), `${list.name} archived.`, () => void putBack(list));

  /** Whether one can be changed: not in a list of somebody else's that's only to look at. */
  const fixed = new Set(lists.filter((list) => !canChange(list)).map((list) => list.path));
  const leave = (list: TodoList) => arrange(() => store.arrange(() => leaveShared(list.path, userId)), `${list.name} removed.`);

  // What's dragged goes among what it's let go of beside: those for a day, or those in a list.
  const put = (group: Row[], key: string, other: string, after: boolean, to: { day: string } | { list: TodoList }) => {
    const keys = group.map((row) => row.key).filter((one) => one !== key);
    keys.splice(keys.indexOf(other) + (after ? 1 : 0), 0, key);
    store.place(key, keys, to);
  };
  const putOnDay = (key: string, other: string, after: boolean) => {
    const found = byDay.find(([, those]) => those.some((row) => row.key === other));
    if (found) put(found[1], key, other, after, { day: found[0] });
  };
  const putInList = (key: string, other: string, after: boolean) => {
    const list = lists.find((one) => inCard(one).some((row) => row.key === other));
    if (list && canChange(list)) put(inCard(list), key, other, after, { list });
  };
  const byHand = useDrag("day", (key, over) => putOnDay(key, over.key, over.after));
  const inLists = useDrag("card", (key, over) => putInList(key, over.key, over.after));
  const ofLists = useDrag("list", (path, over) => {
    const others = store.lists.filter((list) => !list.noList && list.path !== path);
    const at = others.findIndex((list) => list.path === over.key) + (over.after ? 1 : 0);
    const list = store.lists.find((one) => one.path === path);
    if (list) void arrange(() => store.placeList(list, others[at - 1] ?? null));
  });

  const item = (row: Row, where: "day" | "card", group: Row[]) => {
    const at = group.indexOf(row);
    return (
      <TodoRow
        key={row.key}
        row={row}
        store={store}
        where={where}
        drag={where === "day" ? byHand : inLists}
        beside={{ before: group[at - 1]?.key, after: group[at + 1]?.key }}
        onNudge={(other, after) => (where === "day" ? putOnDay : putInList)(row.key, other, after)}
        onOpenNote={onOpenNote}
        fixed={fixed.has(row.path)}
        onMove={(row.adding ? !listed.has(row.path) : lists.length > 1) ? () => setAsking({ what: "move", row }) : undefined}
      />
    );
  };

  return (
    <>
      <div className="page-heading todos-heading">
        <h1>To-dos</h1>
        <div className="heading-actions">
          {!away && (
            <button
              type="button"
              className="button secondary"
              aria-pressed={completed}
              onClick={() => {
                store.tidy();
                setCompleted(!completed);
                try {
                  window.localStorage.setItem(COMPLETED, completed ? "no" : "yes");
                } catch {
                  // Not remembered, but still shown for as long as the page is open.
                }
              }}
            >
              <CircleCheck size={16} />
              Completed
            </button>
          )}
          <button type="button" className="button primary" onClick={() => setAsking({ what: "new" })}>
            <Plus size={16} />
            New list
          </button>
        </div>
      </div>
      {notice && <Notice text={notice.text} onDismiss={dismiss} onUndo={notice.undo} />}
      {store.error && (
        <p className="error-message" role="alert">
          {store.error}
        </p>
      )}
      {away ? (
        <Archived
          store={store}
          onSignedOut={onSignedOut}
          onBack={() => setAway(false)}
          onPutBack={(list) => void putBack(list)}
          onDelete={(list) => (list.owner ? void leave(list) : setAsking({ what: "delete", list }))}
        />
      ) : (
        <div className="todos-layout">
          <div className="todos-days">
            <AddLine store={store} />
            {store.rows === null && !store.error && (
              <div className="file-loading" role="status">
                <LoaderCircle className="spin" size={20} />
                Opening…
              </div>
            )}
            {reading > 0 && (
              <p className="notes-reading" role="status">
                <LoaderCircle className="spin" size={14} />
                Reading {reading.toLocaleString()} more…
              </p>
            )}
            {byDay.map(([day, those]) => (
              <section key={day} aria-label={dayHeading(day, now)}>
                <h2 className={day === now ? "now" : undefined}>{dayHeading(day, now)}</h2>
                <ul>{those.map((row) => item(row, "day", those))}</ul>
              </section>
            ))}
            {completed && <Completed store={store} onSignedOut={onSignedOut} onOpenNote={onOpenNote} />}
          </div>
          <div className="todos-lists">
            {drafts.length > 0 && (
              <section className="todos-card" aria-label="Unsaved to-dos">
                <header><h2>Unsaved to-dos</h2></header>
                <ul>
                  {drafts.map((row) =>
                    row.detached ? (
                      <li key={row.key} className="todos-row todos-failed">
                        <input className="todos-edit" aria-label="Unsaved wording" value={row.unsaved} readOnly />
                        <span>The original to-do changed or disappeared.</span>
                        <button type="button" className="button secondary" onClick={() => store.forget(row.key)}>
                          Discard wording
                        </button>
                      </li>
                    ) : (
                      item(row, "card", [])
                    ),
                  )}
                </ul>
              </section>
            )}
            <div className="todos-folds">
              {lists.map((list) => {
                const open = isOpen(list);
                const those = inCard(list);
                const left = those.filter((row) => !row.done).length;
                const named = lists.filter((one) => !one.noList);
                const at = named.indexOf(list);
                const beside = { before: named[at - 1]?.path, after: named[at + 1]?.path };
                return (
                  <section
                    key={list.path}
                    aria-label={nameOf(list)}
                    className={`todos-fold ${list.noList ? "" : ofLists.mark(list.path)}${ofLists.held(list.path) ? " held" : ""}`.trim()}
                    {...(!list.noList && ofLists.thing(list.path))}
                  >
                    <header>
                      {!list.noList && (
                        <button type="button" className="drag-handle" aria-label={`Move ${list.name}`} title="Drag to move" {...ofLists.handle(list.path, beside)}>
                          <GripVertical size={16} />
                        </button>
                      )}
                      <button type="button" className="todos-fold-name" aria-expanded={open} onClick={() => keep({ [list.path]: !open })}>
                        {open ? <ChevronDown size={17} aria-hidden="true" /> : <ChevronRight size={17} aria-hidden="true" />}
                        {list.isNew && <NewMark />}
                        <span>{nameOf(list)}</span>
                        <SharedHow list={list} />
                      </button>
                      {list.owner && (
                        <Menu label={`More for ${list.name}`} trigger={<Ellipsis size={18} />} className="menu-right todos-tools">
                          <MenuItem icon={<Archive size={18} />} onClick={() => void archive(list)}>
                            Archive
                          </MenuItem>
                          <hr />
                          <MenuItem icon={<CircleMinus size={18} />} look="danger" onClick={() => void leave(list)}>
                            Remove from my to-dos
                          </MenuItem>
                        </Menu>
                      )}
                      {!list.noList && !list.owner && (
                        <Menu label={`More for ${list.name}`} trigger={<Ellipsis size={18} />} className="menu-right todos-tools">
                          <MenuItem icon={<Link2 size={18} />} onClick={() => setSharing({ path: list.path, name: list.name, kind: "list", peopleSupported: typeof list.withPeople === "boolean" })}>
                            Share…
                          </MenuItem>
                          <MenuItem icon={<Pencil size={18} />} onClick={() => setAsking({ what: "rename", list })}>
                            Rename…
                          </MenuItem>
                          <MenuItem icon={<Files size={18} />} onClick={() => onShowFile(list.path)}>
                            Show in My files
                          </MenuItem>
                          <MenuItem icon={<Archive size={18} />} onClick={() => void archive(list)}>
                            Archive
                          </MenuItem>
                          <hr />
                          <MenuItem icon={<Trash2 size={18} />} look="danger" onClick={() => setAsking({ what: "delete", list })}>
                            Delete
                          </MenuItem>
                        </Menu>
                      )}
                      <span className="todos-count" aria-label={`${left} to do`}>
                        {left || ""}
                      </span>
                    </header>
                    {open && (
                      <>
                        <ul>{those.map((row) => item(row, "card", those))}</ul>
                        {canChange(list) && <AddTo list={list} store={store} />}
                        {completed && list.path !== "" && <Completed key={list.path} list={list} store={store} onSignedOut={onSignedOut} onOpenNote={onOpenNote} />}
                      </>
                    )}
                  </section>
                );
              })}
            </div>
            {store.archived.length > 0 && (
              <button type="button" className="todos-archived" onClick={() => setAway(true)}>
                <Archive size={17} aria-hidden="true" />
                Archived
                <span>{store.archived.length}</span>
              </button>
            )}
          </div>
        </div>
      )}
      {asking?.what === "new" && (
        <NameIt
          title="New list"
          does="Create"
          onClose={() => setAsking(null)}
          onName={async (name) => {
            let made: TodoList | undefined;
            await store.arrange(async () => {
              made = await makeList(name);
            });
            // Open, for putting something in it.
            if (made) keep({ [made.path]: true });
            setAway(false);
          }}
        />
      )}
      {asking?.what === "rename" && (
        <NameIt
          title={`Rename “${asking.list.name}”`}
          does="Rename"
          name={asking.list.name}
          onClose={() => setAsking(null)}
          onName={async (name) => {
            const open = isOpen(asking.list);
            keep({ [await store.rename(asking.list, name)]: open });
          }}
        />
      )}
      {asking?.what === "delete" && (
        <Sheet title={`Delete “${asking.list.name}”?`} onClose={() => setAsking(null)}>
          <div className="edit-body">
            <p>
              It moves to Trash with everything in it, where you can restore it for 30 days.
              {(asking.list.shared || asking.list.withPeople) && " It stops being shared, and restoring it doesn’t share it again."}
            </p>
          </div>
          <div className="edit-actions">
            <button type="button" className="button secondary" onClick={() => setAsking(null)}>
              Cancel
            </button>
            <button
              type="button"
              className="button danger"
              onClick={() => {
                setAsking(null);
                void arrange(() => store.arrange(() => deleteList(asking.list.path)), "Moved to Trash.");
              }}
            >
              Delete
            </button>
          </div>
        </Sheet>
      )}
      {asking?.what === "move" && (
        <Sheet title={asking.row.adding ? `Add “${asking.row.text}”` : `Move “${asking.row.text}”`} onClose={() => setAsking(null)}>
          <ul className="folder-list notes-move" aria-label="Lists">
            {lists.filter(canChange).map((list) => (
              <li key={list.path}>
                <button
                  type="button"
                  className="folder-choice"
                  disabled={list.path === asking.row.path}
                  aria-current={list.path === asking.row.path || undefined}
                  onClick={() => {
                    setAsking(null);
                    if (asking.row.adding) store.retry(asking.row.key, list);
                    else store.change(asking.row.key, { list: list.path });
                  }}
                >
                  <span>{choiceOf(list)}</span>
                </button>
              </li>
            ))}
          </ul>
        </Sheet>
      )}
      {sharing && (
        <ShareWith
          what={sharing}
          isAdmin={isAdmin}
          onClose={() => setSharing(null)}
          onChanged={() => void store.load()}
          onShowLinks={onShowLinks}
          onOpenSettings={onOpenSettings}
        />
      )}
    </>
  );
}

/** Whose a list is, when it's somebody else's, or who else has it, when it's one's own. */
function SharedHow({ list }: { list: TodoList }) {
  return (
    <>
      {list.owner && (
        <span className="todos-whose" role="img" aria-label={`Shared by ${list.owner.name}`} title={`Shared by ${list.owner.name}`}>
          <Face person={list.owner} small />
        </span>
      )}
      {list.withPeople && <UsersRound size={16} role="img" aria-label="Shared with people here" />}
      {list.shared && <Link2 size={16} role="img" aria-label="Shared by link" />}
    </>
  );
}

/** Where there's no pointer to drag a handle with, moving one is in its menu instead. */
const byFinger = () => window.matchMedia?.("(hover: none)").matches ?? false;

/** How tall the panel for choosing when can be. */
const TALLEST = 550;

/** A button that opens the panel for choosing when under it. Something else can open it too. */
function WhenButton({
  when,
  adding,
  onChange,
  onClose,
  className,
  label,
  children,
  open,
  setOpen,
}: {
  when: When;
  /** Whether it's for one that isn't there yet. */
  adding?: boolean;
  onChange?: (when: When) => void;
  /** Told what it's come to once that's everything. */
  onClose?: (when: When, initial: When) => void;
  className: string;
  label: string;
  children: ReactNode;
  open: boolean;
  setOpen: (open: boolean) => void;
}) {
  const here = useRef<HTMLSpanElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  // What's been chosen since it was opened, for when it's shut by its own button.
  const latest = useRef(when);
  const initial = useRef(when);
  useLayoutEffect(() => {
    if (open) initial.current = latest.current = when;
    // Only as it opens: after that it's what's been chosen.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open]);
  const shut = (chosen: When) => {
    setOpen(false);
    onChange?.(chosen);
    onClose?.(chosen, initial.current);
  };
  // Over the button rather than under it, near the foot of the window.
  const [over, setOver] = useState(false);
  useLayoutEffect(() => {
    if (!open || !here.current) return;
    const { top, bottom } = here.current.getBoundingClientRect();
    setOver(window.innerHeight - bottom < TALLEST && top > TALLEST + 70);
  }, [open]);
  return (
    <span className={`day-button${over ? " over" : ""}`} ref={here}>
      <button
        type="button"
        className={className}
        aria-label={label}
        title={label}
        aria-expanded={open}
        ref={button}
        onClick={() => (open ? shut(latest.current) : setOpen(true))}
      >
        {children}
      </button>
      {open && (
        <DayPicker
          when={when}
          adding={adding}
          onChange={(chosen) => {
            latest.current = chosen;
            onChange?.(chosen);
          }}
          onClose={shut}
          opener={button.current}
        />
      )}
    </span>
  );
}

/** What's typed to add, kept for coming back to until it's added. */
function useDraft(store: TodoStore, list: string) {
  const [text, show] = useState(() => store.drafts.get(list) ?? "");
  const setText = (typed: string) => {
    if (typed) store.drafts.set(list, typed);
    else store.drafts.delete(list);
    show(typed);
  };
  return [text, setText] as const;
}

/** The line at the top, to add one with when it's for, and a list if it's to be in one. */
function AddLine({ store }: { store: TodoStore }) {
  const [text, setText] = useDraft(store, "");
  const [when, setWhen] = useState<When>(() => ({ ...NONE, day: today() }));
  const [picking, setPicking] = useState(false);
  const [chosen, setChosen] = useState("");
  const lists = store.lists.filter((one) => !one.noList && canChange(one));
  const list = lists.find((one) => one.path === chosen) ?? null;
  const { day, time, repeat } = when;
  const said = day === null ? "No day" : whenName(day, time);
  return (
    <form
      className="todos-add"
      onSubmit={(event) => {
        event.preventDefault();
        if (!text.trim()) return;
        // Left open overnight, yesterday's today is today.
        store.add(text, { ...when, day: day !== null && overdue(day) ? today() : day }, list);
        setText("");
        // The next is likely for the same day, and not at the same time, as often, or in the same list.
        setWhen({ ...NONE, day });
        setChosen("");
        setPicking(false);
      }}
    >
      <Plus size={18} aria-hidden="true" />
      <input
        aria-label="Add a to-do"
        placeholder="Add a to-do"
        value={text}
        maxLength={1000}
        onChange={(event) => setText(event.target.value)}
        autoComplete="off"
        enterKeyHint="done"
      />
      <span className="todos-choices">
        <WhenButton
          when={when}
          adding
          onChange={setWhen}
          className="day-chip todos-choice"
          label={`Day: ${said}${repeat ? `, ${repeatWords(repeat).toLowerCase()}` : ""}`}
          open={picking}
          setOpen={setPicking}
        >
          <CalendarDays aria-hidden="true" />
          {said}
          {repeat && <Repeat aria-hidden="true" />}
        </WhenButton>
        {lists.length > 0 && (
          // As wide as the list that's chosen, where a menu by itself is as wide as the longest of them.
          <span className={`day-chip todos-choice${list ? "" : " unset"}`}>
            <span>{list?.name ?? NO_LIST_NAME}</span>
            <ChevronDown aria-hidden="true" />
            <select aria-label="List" value={list?.path ?? ""} onChange={(event) => setChosen(event.target.value)}>
              <option value="">{NO_LIST_NAME}</option>
              {lists.map((one) => (
                <option key={one.path} value={one.path}>
                  {choiceOf(one)}
                </option>
              ))}
            </select>
          </span>
        )}
        {text.trim() && (
          <button type="submit" className="button primary">
            Add
          </button>
        )}
      </span>
    </form>
  );
}

/**
 * The line at the foot of a list, to add one to it with no day. Leaving it adds what's been typed, as Enter does:
 * left there, it would look like one that's in the list and isn't. Escape is the way to think better of it.
 */
function AddTo({ list, store }: { list: TodoList; store: TodoStore }) {
  const [text, setText] = useDraft(store, list.path || NO_LIST_NAME);
  const add = () => {
    if (!text.trim()) return;
    store.add(text, NONE, list);
    setText("");
  };
  return (
    <form
      className="todos-add-to"
      onSubmit={(event) => {
        event.preventDefault();
        add();
      }}
    >
      <Plus size={16} aria-hidden="true" />
      <input
        aria-label={`Add to ${nameOf(list)}`}
        placeholder="Add"
        value={text}
        maxLength={1000}
        onChange={(event) => setText(event.target.value)}
        // Only left for another window, it's still where somebody is typing.
        onBlur={(event) => document.activeElement !== event.target && add()}
        onKeyDown={(event) => event.key === "Escape" && setText("")}
        autoComplete="off"
        enterKeyHint="done"
      />
    </form>
  );
}

function TodoRow({
  row,
  store,
  where,
  drag,
  beside,
  onNudge,
  onOpenNote,
  fixed,
  onMove,
}: {
  row: Row;
  store: TodoStore;
  where: "day" | "card";
  drag: ReturnType<typeof useDrag>;
  beside: { before?: string; after?: string };
  /** Puts it on the other side of the one beside it. */
  onNudge: (other: string, after: boolean) => void;
  onOpenNote: (path: string) => void;
  /** Whether it's only to look at. */
  fixed: boolean;
  onMove?: () => void;
}) {
  const [editing, setEditing] = useState(false);
  const [picking, setPicking] = useState(false);
  const [text, setText] = useState(row.text);
  const field = useRef<HTMLInputElement>(null);
  const change = (what: TodoChange) => store.change(row.key, what);
  const late = row.day !== null && overdue(row.day) && !row.done;
  // Its own line has gone by the time it's shut, if it's for another day.
  const given = ({ day, time, repeat, turn }: When, initial: When) => {
    const moved = day !== initial.day || repeat !== initial.repeat || turn !== initial.turn;
    const what: TodoChange = {
      ...(day !== initial.day && { day }),
      ...(day !== null && time !== initial.time && { time }),
      ...(day !== null && repeat !== initial.repeat && { repeat }),
      // Said whenever it could be another, since a day by itself moves only this one.
      ...(day !== null && repeat !== null && moved && { turn }),
    };
    if (Object.keys(what).length > 0) change(what);
  };

  // Words that couldn't be saved are back to be typed on from, in one place: its day, for one that's in a list too.
  const { unsaved } = row;
  const first = where === "day" || row.day === null;
  useEffect(() => {
    if (unsaved === undefined || !first) return;
    setText(unsaved);
    setEditing(true);
  }, [unsaved, first]);
  useEffect(() => {
    if (editing) field.current?.focus();
  }, [editing]);

  const finish = (save: boolean) => {
    if (!editing) return;
    setEditing(false);
    const said = text.replace(/\s+/g, " ").trim();
    if (save && said && said !== row.text) change({ text: said });
    else if (unsaved !== undefined) store.forget(row.key);
  };

  if (row.adding?.failed)
    return (
      <li className="todos-row todos-failed">
        <span className="todos-words">{row.text}</span>
        <span role="alert">Not added. {row.adding.failed}</span>
        <button type="button" className="button secondary" onClick={() => store.retry(row.key)}>
          Try again
        </button>
        {onMove && (
          <button type="button" className="button secondary" onClick={onMove}>
            Choose list…
          </button>
        )}
        <button type="button" className="button secondary" onClick={() => store.forget(row.key)}>
          Remove
        </button>
      </li>
    );

  const inNote = row.note !== null;
  // Its day, where it isn't under it, and its time.
  const when = row.day !== null && (late || where === "card") ? whenName(row.day, row.time) : row.time !== null ? timeName(row.time) : "";
  return (
    <li
      className={`todos-row ${drag.mark(row.key)}${row.done ? " done" : ""}${drag.held(row.key) ? " held" : ""}`.replace(/ +/g, " ")}
      // Others can go beside one that's only to look at, on its day.
      {...(!row.adding && !row.done && !(fixed && where === "card") && drag.thing(row.key))}
    >
      {!row.adding && !row.done && !fixed && (
        <button type="button" className="drag-handle" aria-label={`Move ${row.text}`} title="Drag to move" {...drag.handle(row.key, beside)}>
          <GripVertical size={16} />
        </button>
      )}
      <input
        type="checkbox"
        aria-label={row.text}
        checked={row.done}
        disabled={!!row.adding || fixed}
        onChange={(event) => change({ done: event.target.checked })}
      />
      {editing ? (
        <input
          ref={field}
          className="todos-edit"
          aria-label="What’s to be done"
          value={text}
          maxLength={1000}
          onChange={(event) => setText(event.target.value)}
          onBlur={() => finish(true)}
          onKeyDown={(event) => {
            if (event.key === "Enter") finish(true);
            if (event.key === "Escape") finish(false);
          }}
        />
      ) : inNote || row.adding || fixed ? (
        <span className="todos-words">{row.text}</span>
      ) : (
        <button
          type="button"
          className="todos-words"
          title="Change what it says"
          onClick={() => {
            setText(row.text);
            setEditing(true);
          }}
        >
          {row.text}
        </button>
      )}
      <About>
        {when !== "" && <span className={`todos-when${past(row) && !row.done ? " overdue" : ""}`}>{when}</span>}
        {row.repeat !== null && (
          <span className="todos-repeat" role="img" aria-label={repeatWords(row.repeat)} title={repeatWords(row.repeat)}>
            <Repeat size={14} aria-hidden="true" />
            {repeatShort(row.repeat)}
          </span>
        )}
        {where === "day" && from(row, store.lists, onOpenNote)}
      </About>
      {!row.adding && !fixed && (
        <span className="todos-tools">
          <WhenButton
            when={{ day: row.day, time: row.time, repeat: row.repeat, turn: row.turn }}
            onClose={given}
            className="icon-button"
            label={row.day === null ? "Add a day" : "Change the day"}
            open={picking}
            setOpen={setPicking}
          >
            <Calendar size={17} aria-hidden="true" />
          </WhenButton>
          <Menu label="More" trigger={<Ellipsis size={17} />} className="menu-right">
            {/* For a finger, which has no line to point at to see the button for it, nor the handle. */}
            <MenuItem icon={<Calendar size={18} />} onClick={() => setPicking(true)}>
              Day, time, repeat…
            </MenuItem>
            {row.next !== null && !row.done && (
              <MenuItem icon={<SkipForward size={18} />} onClick={() => change({ day: row.next, turn: null })}>
                Skip to {dayName(row.next)}
              </MenuItem>
            )}
            {byFinger() && !row.done && beside.before !== undefined && (
              <MenuItem icon={<ArrowUp size={18} />} onClick={() => onNudge(beside.before!, false)}>
                Move up
              </MenuItem>
            )}
            {byFinger() && !row.done && beside.after !== undefined && (
              <MenuItem icon={<ArrowDown size={18} />} onClick={() => onNudge(beside.after!, true)}>
                Move down
              </MenuItem>
            )}
            {inNote ? (
              <MenuItem icon={<NotebookPen size={18} />} onClick={() => onOpenNote(row.path)}>
                Open the note
              </MenuItem>
            ) : (
              <>
                {onMove && (
                  <MenuItem icon={<FolderInput size={18} />} onClick={onMove}>
                    Move to…
                  </MenuItem>
                )}
                <MenuItem icon={<Trash2 size={18} />} look="danger" onClick={() => store.remove(row.key)}>
                  Delete
                </MenuItem>
              </>
            )}
          </Menu>
        </span>
      )}
    </li>
  );
}

/** The line under what's to be done: when, how often, and where it's from. There's none with nothing to say. */
function About({ children }: { children: ReactNode }) {
  return Children.toArray(children).length > 0 ? <span className="todos-about">{children}</span> : null;
}

/** Where one is: the note it's in, which opens, or its list. One in no list says nothing. */
function from(todo: Todo, lists: TodoList[], onOpenNote: (path: string) => void): ReactNode {
  if (todo.note === null && (todo.path === NO_LIST.path || lists.some((list) => list.noList && list.path === todo.path))) return null;
  return todo.note !== null ? (
    <button type="button" className="todos-note" onClick={() => onOpenNote(todo.path)}>
      <NotebookPen size={15} aria-hidden="true" />
      <span>{todo.note}</span>
    </button>
  ) : (
    <span className="todos-list">
      {todo.list}
      <OwnerOf list={lists.find((list) => list.path === todo.path)} />
    </span>
  );
}

/** Whose list one is in, after its name, when that's somebody else's. */
const OwnerOf = ({ list }: { list?: TodoList }) => (list?.owner ? ` · ${list.owner.name}` : null);

/** What's been completed, the last first: in a list, what was in it; and after the days, what had one, by the day it was done. */
function Completed({
  list,
  store,
  onSignedOut,
  onOpenNote,
}: {
  list?: TodoList;
  store: TodoStore;
  onSignedOut: () => void;
  onOpenNote: (path: string) => void;
}) {
  const [todos, setTodos] = useState<Todo[] | null>(null);
  const [next, setNext] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  const path = list?.path;
  const ask = useCallback((before: string | null) => listDone(path === undefined ? { dated: true } : { list: path }, before), [path]);

  const failed = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    },
    [onSignedOut],
  );

  // Read again whenever the rest is, so what's been ticked on a phone is here too.
  const { read } = store;
  const more = useRef(false);
  useEffect(() => {
    // Further down than the first of them, it would be pulled out from under whoever is looking.
    if (more.current) return;
    let here = true;
    // With what's just been ticked.
    store
      .settle()
      .then(() => ask(null))
      .then((page) => {
        if (!here) return;
        setTodos(page.todos);
        setNext(page.next);
        setProblem("");
      })
      .catch((failure: unknown) => {
        if (here) failed(failure);
      });
    return () => {
      here = false;
    };
  }, [store, failed, ask, read]);

  const showMore = async () => {
    more.current = true;
    setBusy(true);
    setProblem("");
    try {
      const page = await ask(next);
      setTodos((before) => {
        const here = new Set((before ?? []).map((todo) => todo.id));
        return [...(before ?? []), ...page.todos.filter((todo) => !here.has(todo.id))];
      });
      setNext(page.next);
    } catch (failure) {
      failed(failure);
    } finally {
      setBusy(false);
    }
  };

  const undo = async (todo: Todo) => {
    setProblem("");
    setTodos((before) => before && before.filter((one) => one !== todo));
    // Sent as everything else is, so leaving waits for it. The page says why if it can't be.
    if (!(await store.untick(todo)))
      setTodos((before) => before && [...before, todo].sort((a, b) => Date.parse(b.doneAt ?? "0") - Date.parse(a.doneAt ?? "0")));
  };

  // What's been ticked just now is still where it was, and isn't here too.
  const still = new Set((store.rows ?? []).filter((row) => row.done && row.justDone).map((row) => row.id));
  const those = (todos ?? []).filter((todo) => !still.has(todo.id));
  const days = new Map<string, Todo[]>();
  for (const todo of those) {
    const day = todo.doneAt === null ? "" : dayOf(new Date(todo.doneAt));
    days.set(day, [...(days.get(day) ?? []), todo]);
  }
  const line = (todo: Todo, index: number) => (
    <li key={`${todo.id} ${index}`} className="todos-row done">
      <input
        type="checkbox"
        aria-label={todo.text}
        checked
        disabled={store.lists.some((one) => one.path === todo.path && !canChange(one))}
        onChange={() => void undo(todo)}
      />
      <span className="todos-words">{todo.text}</span>
      {!list && <About>{from(todo, store.lists, onOpenNote)}</About>}
    </li>
  );
  return (
    <div className="todos-completed" role="group" aria-label={list ? `Completed in ${nameOf(list)}` : "Completed"}>
      {problem && (
        <p className="error-message" role="alert">
          {problem}
        </p>
      )}
      {list ? (
        <ul>{those.map(line)}</ul>
      ) : (
        [...days].map(([day, done]) => {
          const heading = day === "" ? "Completed earlier" : `Completed ${dayName(day) === "Today" || dayName(day) === "Yesterday" ? dayName(day).toLowerCase() : dayName(day)}`;
          return (
            <section key={day} aria-label={heading}>
              <h2>{heading}</h2>
              <ul>{done.map(line)}</ul>
            </section>
          );
        })
      )}
      {next !== null && (
        <button type="button" className="notes-more" onClick={() => void showMore()} disabled={busy}>
          {busy ? "Opening…" : "More"}
        </button>
      )}
    </div>
  );
}

/** The lists that have been put away: what's in each, to look at, and the way back. */
function Archived({
  store,
  onSignedOut,
  onBack,
  onPutBack,
  onDelete,
}: {
  store: TodoStore;
  onSignedOut: () => void;
  onBack: () => void;
  onPutBack: (list: TodoList) => void;
  onDelete: (list: TodoList) => void;
}) {
  const [open, setOpen] = useState<string | null>(null);
  const [inside, setInside] = useState<{ path: string; todos: Todo[] } | null>(null);
  const [problem, setProblem] = useState("");
  useEffect(() => {
    if (open === null) return;
    let here = true;
    setProblem("");
    todosIn(open)
      .then((todos) => here && setInside({ path: open, todos }))
      .catch((failure: unknown) => {
        if (!here) return;
        if (failure instanceof SignedOutError) onSignedOut();
        else setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
      });
    return () => {
      here = false;
    };
  }, [open, onSignedOut]);
  return (
    <section className="todos-days todos-away" aria-label="Archived">
      <h2>
        <button type="button" onClick={onBack} title="Back to To-dos">
          <ArrowLeft size={20} aria-hidden="true" />
          Archived
        </button>
      </h2>
      {problem && (
        <p className="error-message" role="alert">
          {problem}
        </p>
      )}
      {store.archived.length === 0 && <p className="notes-none">Nothing archived</p>}
      <ul>
        {store.archived.map((list) => (
          <li key={list.path}>
            <div>
              <button type="button" className="todos-fold-name" aria-expanded={open === list.path} onClick={() => setOpen(open === list.path ? null : list.path)}>
                {open === list.path ? <ChevronDown size={17} aria-hidden="true" /> : <ChevronRight size={17} aria-hidden="true" />}
                <span>{list.name}</span>
                <SharedHow list={list} />
                <span className="todos-count" aria-label={`${list.open} to do`}>
                  {list.open || ""}
                </span>
              </button>
              <button type="button" className="button secondary" aria-label={`Put ${list.name} back`} onClick={() => onPutBack(list)}>
                <ArchiveRestore size={16} />
                Put back
              </button>
              <button
                type="button"
                className="icon-button"
                aria-label={`${list.owner ? "Remove" : "Delete"} ${list.name}`}
                title={list.owner ? "Remove" : "Delete"}
                onClick={() => onDelete(list)}
              >
                {list.owner ? <CircleMinus size={17} /> : <Trash2 size={17} />}
              </button>
            </div>
            {open === list.path && inside?.path === list.path && (
              <ul>
                {inside.todos.map((todo, index) => (
                  <li key={`${todo.id} ${index}`}>{todo.text}</li>
                ))}
              </ul>
            )}
          </li>
        ))}
      </ul>
    </section>
  );
}
