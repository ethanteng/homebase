import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";
import type { ReactNode } from "react";
import { Calendar, CalendarDays, CircleCheck, Ellipsis, Files, FolderInput, Link2, LoaderCircle, NotebookPen, Pencil, Plus, Trash2 } from "lucide-react";
import { SignedOutError } from "./api";
import type { LibraryEntry } from "./api";
import { dayOf, today } from "./calendarTime";
import DayPicker from "./DayPicker";
import { dayHeading, dayName, overdue } from "./days";
import Menu, { MenuItem } from "./Menu";
import Notice from "./Notice";
import ShareDialog from "./ShareDialog";
import Sheet from "./Sheet";
import { deleteList, listDone, makeList, renameList } from "./todosApi";
import type { Todo, TodoChange, TodoList } from "./todosApi";
import { todoStore } from "./todoStore";
import type { Row, TodoStore } from "./todoStore";
import { unsavedWork } from "./unsaved";

/** How often they're read again, and how soon while the host is still reading pages. */
const AGAIN = 20_000;
const SOON = 1500;

/** The list the last one was added to, which the next one probably goes in too. */
const LAST_LIST = "uncloud.todos.list";
const remembered = () => {
  try {
    return window.localStorage.getItem(LAST_LIST);
  } catch {
    return null;
  }
};

const entryOf = (list: TodoList): LibraryEntry => ({
  name: list.name,
  path: list.path,
  isDirectory: false,
  size: null,
  modifiedAt: new Date().toISOString(),
  preview: "page",
});

type Asking = { what: "new" } | { what: "rename" | "delete"; list: TodoList } | { what: "move"; row: Row };

/**
 * To-dos (docs/notes.md, The web app): everything for a day by day on the left, what's overdue under today,
 * whether it's in a list or in the middle of a note; and on the right a card for each list, with what's in it
 * that has no day. Done has what's been ticked off.
 */
export default function Todos({
  userId,
  onSignedOut,
  onOpenNote,
  onShowFile,
  isAdmin,
  onShowLinks,
  onOpenSettings,
}: {
  userId: string;
  onSignedOut: () => void;
  onOpenNote: (path: string) => void;
  onShowFile: (path: string) => void;
  isAdmin: boolean;
  onShowLinks: () => void;
  onOpenSettings?: () => void;
}) {
  const store = useMemo(() => todoStore(userId), [userId]);
  store.onSignedOut = onSignedOut;
  useSyncExternalStore(store.subscribe, () => store.version);
  const [done, setDone] = useState(false);
  const [asking, setAsking] = useState<Asking | null>(null);
  const [sharing, setSharing] = useState<LibraryEntry[] | null>(null);
  const [notice, setNotice] = useState("");
  const dismiss = useCallback(() => setNotice(""), []);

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
    };
  }, [store]);

  const { reading } = store;
  useEffect(() => {
    if (reading === 0) return;
    const timer = window.setTimeout(() => void store.load(), SOON);
    return () => window.clearTimeout(timer);
  }, [store, reading, store.version]);

  const now = today();
  const allRows = store.rows ?? [];
  const rows = allRows.filter((row) => !row.detached);
  // One being added to the default list can be shown before the list itself exists.
  const lists = store.lists.length === 0 && rows.some((row) => row.adding && row.path === "")
    ? [{ path: "", name: "To-dos", shared: false, open: 0 }]
    : store.lists;
  const listed = new Set(lists.map((list) => list.path));
  const drafts = allRows.filter((row) =>
    row.detached || (row.adding && row.day === null && !listed.has(row.path)),
  );
  const days = new Map<string, Row[]>();
  for (const row of rows) {
    if (row.day === null) continue;
    const under = overdue(row.day, now) ? now : row.day;
    days.set(under, [...(days.get(under) ?? []), row]);
  }
  const byDay = [...days].sort(([a], [b]) => (a < b ? -1 : 1));

  const arrange = async (work: () => Promise<unknown>, said?: string) => {
    try {
      await store.arrange(work);
      if (said) setNotice(said);
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      store.say(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    }
  };

  const item = (row: Row, where: "day" | "card") => (
    <TodoRow
      key={row.key}
      row={row}
      store={store}
      where={where}
      onOpenNote={onOpenNote}
      onMove={(row.adding ? !listed.has(row.path) && store.lists.length > 0 : store.lists.length > 1)
        ? () => setAsking({ what: "move", row })
        : undefined}
    />
  );

  return (
    <>
      <div className="page-heading todos-heading">
        <h1>To-dos</h1>
        <div className="heading-actions">
          <button type="button" className="button secondary" aria-pressed={done} onClick={() => setDone((value) => !value)}>
            <CircleCheck size={16} />
            Done
          </button>
          <button type="button" className="button primary" onClick={() => setAsking({ what: "new" })}>
            <Plus size={16} />
            New list
          </button>
        </div>
      </div>
      {notice && <Notice text={notice} onDismiss={dismiss} />}
      {store.error && (
        <p className="error-message" role="alert">
          {store.error}
        </p>
      )}
      {done ? (
        <Done store={store} onSignedOut={onSignedOut} onOpenNote={onOpenNote} />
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
                <h2>{dayHeading(day, now)}</h2>
                <ul>{those.map((row) => item(row, "day"))}</ul>
              </section>
            ))}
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
                      item(row, "card")
                    ),
                  )}
                </ul>
              </section>
            )}
            {lists.map((list) => (
              <section key={list.path} className="todos-card" aria-label={list.name}>
                <header>
                  <h2>{list.name}</h2>
                  {list.shared && <Link2 size={16} role="img" aria-label="Shared by link" />}
                  {list.path && (
                    <Menu label={`More for ${list.name}`} trigger={<Ellipsis size={18} />} className="menu-right">
                      <MenuItem icon={<Link2 size={18} />} onClick={() => setSharing([entryOf(list)])}>
                        Share…
                      </MenuItem>
                      <MenuItem icon={<Pencil size={18} />} onClick={() => setAsking({ what: "rename", list })}>
                        Rename…
                      </MenuItem>
                      <MenuItem icon={<Files size={18} />} onClick={() => onShowFile(list.path)}>
                        Show in My files
                      </MenuItem>
                      <hr />
                      <MenuItem icon={<Trash2 size={18} />} look="danger" onClick={() => setAsking({ what: "delete", list })}>
                        Delete
                      </MenuItem>
                    </Menu>
                  )}
                </header>
                <ul>{rows.filter((row) => row.day === null && row.path === list.path).map((row) => item(row, "card"))}</ul>
                {list.path && <AddTo list={list} store={store} />}
              </section>
            ))}
          </div>
        </div>
      )}
      {asking?.what === "new" && (
        <NameList
          title="New list"
          does="Create"
          onClose={() => setAsking(null)}
          onName={async (name) => {
            await store.arrange(() => makeList(name));
            setDone(false);
          }}
        />
      )}
      {asking?.what === "rename" && (
        <NameList
          title={`Rename “${asking.list.name}”`}
          does="Rename"
          name={asking.list.name}
          onClose={() => setAsking(null)}
          onName={(name) => store.arrange(() => renameList(asking.list.path, name))}
        />
      )}
      {asking?.what === "delete" && (
        <Sheet title={`Delete “${asking.list.name}”?`} onClose={() => setAsking(null)}>
          <div className="edit-body">
            <p>
              It moves to Trash with everything in it, where you can restore it for 30 days.
              {asking.list.shared && " Links to it stop working, and restoring it doesn’t bring them back."}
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
                void arrange(() => deleteList(asking.list.path), "Moved to Trash.");
              }}
            >
              Delete
            </button>
          </div>
        </Sheet>
      )}
      {asking?.what === "move" && (
        <Sheet title={asking.row.adding ? `Add “${asking.row.text}” to a list` : `Move “${asking.row.text}”`} onClose={() => setAsking(null)}>
          <ul className="folder-list notes-move" aria-label="Lists">
            {store.lists.map((list) => (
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
                  <span>{list.name}</span>
                </button>
              </li>
            ))}
          </ul>
        </Sheet>
      )}
      <ShareDialog
        entries={sharing}
        isAdmin={isAdmin}
        onClose={() => setSharing(null)}
        onChanged={() => void store.load()}
        onShowLinks={onShowLinks}
        onOpenSettings={onOpenSettings}
      />
    </>
  );
}

/** How tall the days to pick from can be. */
const TALLEST = 390;

/** A button that opens the days to pick from under it. Something else can open them too. */
function DayButton({
  day,
  onPick,
  className,
  label,
  children,
  open,
  setOpen,
}: {
  day: string | null;
  onPick: (day: string | null) => void;
  className: string;
  label: string;
  children: ReactNode;
  open: boolean;
  setOpen: (open: boolean) => void;
}) {
  const here = useRef<HTMLSpanElement>(null);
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
        // Shut by the press itself, as by one anywhere else, so it isn't opened again by the same one.
        onPointerDown={(event) => open && event.stopPropagation()}
        onClick={() => setOpen(!open)}
      >
        {children}
      </button>
      {open && (
        <DayPicker
          day={day}
          onPick={(picked) => {
            setOpen(false);
            onPick(picked);
          }}
          onClose={() => setOpen(false)}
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

/** The line at the top, to add one with a day and a list. */
function AddLine({ store }: { store: TodoStore }) {
  const [text, setText] = useDraft(store, "");
  const [day, setDay] = useState<string | null>(today);
  const [picking, setPicking] = useState(false);
  const [chosen, setChosen] = useState(remembered);
  const { lists } = store;
  const list = lists.find((one) => one.path === chosen) ?? lists.find((one) => one.name.toLowerCase() === "to-dos") ?? lists[0] ?? null;
  return (
    <form
      className="todos-add"
      onSubmit={(event) => {
        event.preventDefault();
        if (!text.trim()) return;
        // Left open overnight, yesterday's today is today.
        store.add(text, day !== null && overdue(day) ? today() : day, list);
        setText("");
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
      <DayButton
        day={day}
        onPick={setDay}
        className="day-chip todos-choice"
        label={`Day: ${day === null ? "No day" : dayName(day)}`}
        open={picking}
        setOpen={setPicking}
      >
        <CalendarDays aria-hidden="true" />
        {day === null ? "No day" : dayName(day)}
      </DayButton>
      {lists.length > 0 && (
        <select
          className="day-chip todos-choice"
          aria-label="List"
          value={list?.path ?? ""}
          onChange={(event) => {
            setChosen(event.target.value);
            try {
              window.localStorage.setItem(LAST_LIST, event.target.value);
            } catch {
              // Not remembered, but still chosen for as long as the page is open.
            }
          }}
        >
          {lists.map((one) => (
            <option key={one.path} value={one.path}>
              {one.name}
            </option>
          ))}
        </select>
      )}
    </form>
  );
}

/** The line at the foot of a list's card, to add one to it with no day. */
function AddTo({ list, store }: { list: TodoList; store: TodoStore }) {
  const [text, setText] = useDraft(store, list.path);
  return (
    <form
      className="todos-add-to"
      onSubmit={(event) => {
        event.preventDefault();
        if (!text.trim()) return;
        store.add(text, null, list);
        setText("");
      }}
    >
      <Plus size={16} aria-hidden="true" />
      <input
        aria-label={`Add to ${list.name}`}
        placeholder="Add"
        value={text}
        maxLength={1000}
        onChange={(event) => setText(event.target.value)}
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
  onOpenNote,
  onMove,
}: {
  row: Row;
  store: TodoStore;
  where: "day" | "card";
  onOpenNote: (path: string) => void;
  onMove?: () => void;
}) {
  const [editing, setEditing] = useState(false);
  const [picking, setPicking] = useState(false);
  const [text, setText] = useState(row.text);
  const field = useRef<HTMLInputElement>(null);
  const change = (what: TodoChange) => store.change(row.key, what);
  const late = row.day !== null && overdue(row.day) && !row.done;

  // Words that couldn't be saved are back to be typed on from.
  const { unsaved } = row;
  useEffect(() => {
    if (unsaved === undefined) return;
    setText(unsaved);
    setEditing(true);
  }, [unsaved]);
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
  return (
    <li className={`todos-row${row.done ? " done" : ""}`}>
      <input
        type="checkbox"
        aria-label={row.text}
        checked={row.done}
        disabled={!!row.adding}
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
      ) : inNote || row.adding ? (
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
      {late && (
        <span className="day-chip overdue">
          <Calendar aria-hidden="true" />
          {dayName(row.day!)}
        </span>
      )}
      <span className="todos-end">
        {!row.adding && (
          <span className="todos-tools">
            <DayButton
              day={row.day}
              onPick={(day) => change({ day })}
              className="icon-button"
              label={row.day === null ? "Add a day" : "Change the day"}
              open={picking}
              setOpen={setPicking}
            >
              <Calendar size={17} aria-hidden="true" />
            </DayButton>
            <Menu label="More" trigger={<Ellipsis size={17} />} className="menu-right">
              {/* For a finger, which has no line to point at to see the button for it. */}
              <MenuItem icon={<Calendar size={18} />} onClick={() => setPicking(true)}>
                {row.day === null ? "Add a day…" : "Change the day…"}
              </MenuItem>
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
        {where === "day" && <From todo={row} onOpenNote={onOpenNote} />}
      </span>
    </li>
  );
}

/** Where one is: the note it's in, which opens, or its list. */
function From({ todo, onOpenNote }: { todo: Todo; onOpenNote: (path: string) => void }) {
  return todo.note !== null ? (
    <button type="button" className="todos-note" onClick={() => onOpenNote(todo.path)}>
      <NotebookPen size={15} aria-hidden="true" />
      <span>{todo.note}</span>
    </button>
  ) : (
    <span className="todos-list">{todo.list}</span>
  );
}

/** What's been ticked off, the last first, by the day it was. */
function Done({
  store,
  onSignedOut,
  onOpenNote,
}: {
  store: TodoStore;
  onSignedOut: () => void;
  onOpenNote: (path: string) => void;
}) {
  const [todos, setTodos] = useState<Todo[] | null>(null);
  const [next, setNext] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  const failed = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    },
    [onSignedOut],
  );

  useEffect(() => {
    let here = true;
    // With what's just been ticked.
    store
      .settle()
      .then(() => listDone(null))
      .then((page) => {
        if (!here) return;
        setTodos(page.todos);
        setNext(page.next);
      })
      .catch((failure: unknown) => {
        if (here) failed(failure);
      });
    return () => {
      here = false;
    };
  }, [store, failed]);

  const more = async () => {
    setBusy(true);
    setProblem("");
    try {
      const page = await listDone(next);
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

  const days = new Map<string, Todo[]>();
  for (const todo of todos ?? []) {
    const day = todo.doneAt === null ? "" : dayOf(new Date(todo.doneAt));
    days.set(day, [...(days.get(day) ?? []), todo]);
  }
  return (
    <div className="todos-days todos-done">
      {problem && (
        <p className="error-message" role="alert">
          {problem}
        </p>
      )}
      {todos === null && !problem && (
        <div className="file-loading" role="status">
          <LoaderCircle className="spin" size={20} />
          Opening…
        </div>
      )}
      {todos?.length === 0 && <p className="notes-none">Nothing done yet</p>}
      {[...days].map(([day, those]) => {
        const heading = day === "" ? "Earlier" : dayName(day);
        return (
          <section key={day} aria-label={heading}>
            <h2>{heading}</h2>
            <ul>
              {those.map((todo, index) => (
                <li key={`${todo.id} ${index}`} className="todos-row done">
                  <input type="checkbox" aria-label={todo.text} checked onChange={() => void undo(todo)} />
                  <span className="todos-words">{todo.text}</span>
                  <span className="todos-end">
                    <From todo={todo} onOpenNote={onOpenNote} />
                  </span>
                </li>
              ))}
            </ul>
          </section>
        );
      })}
      {next !== null && (
        <button type="button" className="notes-more" onClick={() => void more()} disabled={busy}>
          {busy ? "Opening…" : "More"}
        </button>
      )}
    </div>
  );
}

/** A list's name, for a new one or in place of the one it has. */
function NameList({
  title,
  does,
  name = "",
  onClose,
  onName,
}: {
  title: string;
  does: string;
  name?: string;
  onClose: () => void;
  onName: (name: string) => Promise<void>;
}) {
  const [typed, setTyped] = useState(name);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  const field = useRef<HTMLInputElement>(null);
  useEffect(() => field.current?.select(), []);
  return (
    <Sheet title={title} onClose={onClose}>
      <form
        onSubmit={async (event) => {
          event.preventDefault();
          if (busy || !typed.trim()) return;
          if (typed.trim() === name) return onClose();
          setBusy(true);
          setProblem("");
          try {
            await onName(typed.trim());
            onClose();
          } catch (failure) {
            setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
            setBusy(false);
          }
        }}
      >
        <div className="edit-body">
          <label className="rename-label" htmlFor="list-name">
            Name
          </label>
          <input
            id="list-name"
            ref={field}
            className="path-input"
            value={typed}
            onChange={(event) => setTyped(event.target.value)}
            autoComplete="off"
          />
        </div>
        {problem && (
          <p className="error-message" role="alert">
            {problem}
          </p>
        )}
        <div className="edit-actions">
          <button type="button" className="button secondary" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={busy || !typed.trim()}>
            {does}
          </button>
        </div>
      </form>
    </Sheet>
  );
}
