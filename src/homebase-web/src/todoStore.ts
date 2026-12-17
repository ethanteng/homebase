import { ProblemError, SignedOutError } from "./api";
import { dateOf, today } from "./calendarTime";
import { addTodo, changeTodo, deleteTodo, listTodos } from "./todosApi";
import type { Todo, TodoChange, TodoList } from "./todosApi";
import { newId } from "./ids";
import { inTime } from "./patience";
import { keepWork } from "./unsaved";

/**
 * What's to be done, as somebody sees and changes it (docs/notes.md, From the To-dos page): shown at once,
 * and sent to the host one change at a time, in the order they were made. It's apart from the page that
 * draws it, so a tick just before going somewhere else still gets there, and so nothing somebody typed goes
 * with a page that's closed: a to-do that couldn't be added, or new words for one, wait here to be tried again.
 */

/** A to-do on the page. */
export interface Row extends Todo {
  /** The same for as long as it's on the page, whatever becomes of its id. */
  key: string;
  /** Being added, as which one, or why it couldn't be; and whether it's for another list than it was first sent to. */
  adding?: { id: string; failed: string | null; elsewhere?: boolean };
  /** Words typed for it that couldn't be saved, for typing again from. */
  unsaved?: string;
  /** The host no longer returns the row that these unsaved words were for. */
  detached?: boolean;
}

const CANT_REACH = "Uncloud can’t be reached.";
const why = (failure: unknown) => (failure instanceof ProblemError ? failure.message : CANT_REACH);

export class TodoStore {
  /** Null until they've been read. */
  rows: Row[] | null = null;
  lists: TodoList[] = [];
  reading = 0;
  /** Why something couldn't be done, or they couldn't be read. */
  error = "";
  private unread = false;
  /** What's been typed to add and not been added yet, by the list it's for, for coming back to from another page. */
  readonly drafts = new Map<string, string>();
  version = 0;
  onSignedOut: (() => void) | null = null;

  private listeners = new Set<() => void>();
  private tail: Promise<void> = Promise.resolve();
  /** How many changes are waiting or on their way. */
  private waiting = 0;
  /** Goes up with every change, so that a list asked for before one isn't shown after it. */
  private changes = 0;
  private loads = 0;
  /** How many changes couldn't be made. */
  private failures = 0;
  private keys = 0;

  constructor(readonly account: string | null) {}

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  private emit() {
    this.version++;
    for (const listener of [...this.listeners]) listener();
  }

  say(error: string) {
    this.error = error;
    this.emit();
  }

  /** Whether closing the window now would lose something. */
  get unsaved(): boolean {
    return this.waiting > 0 || (this.rows ?? []).some((row) => row.adding || row.unsaved !== undefined);
  }

  /** Reads them again, unless something's still being changed: they're read once it has been. */
  async load(): Promise<void> {
    if (this.waiting > 0 || this.account !== account) return;
    const asked = ++this.loads;
    const { changes } = this;
    try {
      const page = await listTodos(dateOf(today()));
      if (asked !== this.loads || changes !== this.changes || this.account !== account) return;
      const before = this.rows ?? [];
      const keys = new Map(before.filter((row) => !row.adding && !row.detached).map((row) => [row.id, row]));
      const returned = new Set(page.todos.map((todo) => todo.id));
      this.rows = [
        ...page.todos.map((todo): Row => {
          const same = keys.get(todo.id);
          return { ...todo, key: same?.key ?? this.key(), ...(same?.unsaved !== undefined && { unsaved: same.unsaved }) };
        }),
        ...before.flatMap((row) => {
          if (row.adding || row.detached) return [row];
          return row.unsaved !== undefined && !returned.has(row.id) ? [{ ...row, detached: true }] : [];
        }),
      ];
      this.lists = page.lists;
      this.reading = page.reading;
      if (this.unread) this.error = "";
      this.unread = false;
    } catch (failure) {
      if (asked !== this.loads) return;
      if (failure instanceof SignedOutError) return this.out();
      // What's shown stays, while the host is out of reach for a moment.
      if (this.rows === null) {
        this.error = why(failure);
        this.unread = true;
      }
    }
    this.emit();
  }

  private key = () => `row ${++this.keys}`;
  private row = (key: string) => this.rows?.find((row) => row.key === key);

  private set(key: string, now: Partial<Row> | null) {
    this.changes++;
    this.rows = (this.rows ?? []).flatMap((row) => (row.key !== key ? [row] : now === null ? [] : [{ ...row, ...now }]));
    this.emit();
  }

  /** What's done by one person is never sent as another, however long it waited. */
  private mine() {
    if (this.account !== account) throw new SignedOutError("Sign in again.");
  }

  /** Does one thing after everything before it, and reads them all again once there's nothing left to do. */
  private queue(work: () => Promise<void>): Promise<void> {
    this.waiting++;
    this.changes++;
    const done = this.tail.then(work).finally(() => {
      this.waiting--;
      if (this.waiting === 0) void this.load();
    });
    this.tail = done.catch(() => undefined);
    return done;
  }

  /** Changes one, on the page at once, and back again if the host can't. */
  change(key: string, change: TodoChange): void {
    const before = this.row(key);
    if (!before || before.adding || before.detached) return;
    const list = change.list === undefined ? undefined : this.lists.find((one) => one.path === change.list);
    this.error = "";
    this.set(key, {
      ...(change.done !== undefined && { done: change.done, doneAt: change.done ? new Date().toISOString() : null }),
      ...(change.day !== undefined && { day: change.day }),
      ...(change.text !== undefined && { text: change.text, unsaved: undefined }),
      ...(list && { list: list.name, path: list.path }),
    });
    void this.queue(async () => {
      const row = this.row(key);
      if (!row) return;
      try {
        this.mine();
        // By the id it has by now, which an earlier change may have given it.
        const now = await changeTodo(row.id, change);
        // Taken out of its list here meanwhile, which goes by its id too.
        const gone = this.gone.get(key);
        if (gone) this.gone.set(key, { ...gone, id: now.id });
        // Out of its list or with no day, a line of a note isn't a to-do any more.
        this.set(key, now.note !== null && now.day === null ? null : { ...this.later(key, now) });
      } catch (failure) {
        this.refused(failure);
        const back: Partial<Row> = {};
        for (const name of Object.keys(change) as (keyof TodoChange)[])
          if (name === "list") Object.assign(back, { list: before.list, path: before.path });
          else if (name === "done") Object.assign(back, { done: before.done, doneAt: before.doneAt });
          else Object.assign(back, { [name]: before[name] });
        this.set(key, { ...back, ...(change.text !== undefined && { unsaved: change.text }) });
      }
    });
  }

  /** What the host says of one, but for what's been changed again here and not sent yet. */
  private later(key: string, now: Todo): Partial<Row> {
    if (this.waiting <= 1) return now;
    const { id, path, list, note } = now;
    return this.row(key) ? { id, path, list, note } : now;
  }

  private refused(failure: unknown) {
    this.failures++;
    if (failure instanceof SignedOutError) this.out();
    else this.error = why(failure);
  }

  /** Back to signing in, unless somebody else has signed in since and it isn't their session that ended. */
  private out() {
    if (this.account === account) this.onSignedOut?.();
  }

  /** Adds one at the end of a list, on the page at once. */
  add(text: string, day: string | null, list: TodoList | null): void {
    const words = text.replace(/\s+/g, " ").trim();
    if (!words) return;
    const row: Row = {
      id: "",
      key: this.key(),
      text: words,
      done: false,
      doneAt: null,
      day,
      path: list?.path ?? "",
      list: list?.name ?? "To-dos",
      note: null,
      adding: { id: newId(), failed: null },
    };
    this.error = "";
    this.changes++;
    this.rows = [...(this.rows ?? []), row];
    this.emit();
    this.send(row.key);
  }

  /** It's the same one each time it's sent, so one that got there without anybody hearing isn't added again. */
  private send(key: string) {
    void this.queue(async () => {
      const row = this.row(key);
      if (!row?.adding) return;
      try {
        this.mine();
        const made = await addTodo(row.text, row.day, row.path || null, row.adding.id);
        if (row.adding.elsewhere && made.path !== row.path) {
          // It had got to the list it was first for, which has gone since and taken it along. This is another.
          this.set(key, { adding: { id: newId(), failed: null } });
          return this.send(key);
        }
        // It can be on the page already, read since it was added.
        const there = this.rows?.some((one) => one.key !== key && one.id === made.id);
        this.set(key, there ? null : { ...made, adding: undefined });
      } catch (failure) {
        if (failure instanceof SignedOutError) this.out();
        this.set(key, { adding: { ...row.adding, failed: why(failure) } });
      }
    });
  }

  /** Adds one again that couldn't be, optionally to a different list if its original list is gone. */
  retry(key: string, list?: TodoList): void {
    const row = this.row(key);
    const adding = row?.adding;
    if (!adding?.failed) return;
    // The same request may already have succeeded even if its old list has since gone.
    const elsewhere = adding.elsewhere || (list !== undefined && list.path !== row?.path);
    this.set(key, { adding: { ...adding, failed: null, elsewhere }, ...(list && { path: list.path, list: list.name }) });
    this.send(key);
  }

  /** Lets go of one that couldn't be added, or of words that couldn't be saved. */
  forget(key: string): void {
    const row = this.row(key);
    if (row?.adding || row?.detached) this.set(key, null);
    else if (row) this.set(key, { unsaved: undefined });
  }

  /** Takes one out of its list. */
  remove(key: string): void {
    const before = this.rows ?? [];
    const row = this.row(key);
    if (!row || row.adding || row.detached) return;
    this.error = "";
    const at = before.indexOf(row);
    // Out of sight, but still here for anything already on its way to find its id by.
    this.gone.set(key, row);
    this.set(key, null);
    void this.queue(async () => {
      try {
        this.mine();
        await deleteTodo(this.gone.get(key)?.id ?? row.id);
      } catch (failure) {
        // One that's gone already is what was asked for.
        if (failure instanceof ProblemError && failure.status === 404) return;
        this.refused(failure);
        this.changes++;
        const rows = this.rows ?? [];
        this.rows = [...rows.slice(0, at), row, ...rows.slice(at)];
        this.emit();
      } finally {
        this.gone.delete(key);
      }
    });
  }

  private gone = new Map<string, Row>();

  /** Does something to the lists themselves, after everything that's waiting, and says whether it was done. */
  async arrange(work: () => Promise<unknown>): Promise<void> {
    await this.queue(async () => {
      try {
        this.mine();
        await work();
      } catch (failure) {
        // Counted before the next thing is begun, so that whoever is waiting for it all hears of it.
        this.failures++;
        throw failure;
      }
    });
  }

  /** Puts back one that's been ticked off and may not be on the page, and says whether it was. */
  async untick(todo: Todo): Promise<boolean> {
    this.error = "";
    this.emit();
    let back = true;
    await this.queue(async () => {
      try {
        this.mine();
        await changeTodo(todo.id, { done: false });
      } catch (failure) {
        back = false;
        this.refused(failure);
        this.emit();
      }
    });
    return back;
  }

  /** Waits for everything to have been sent, and says whether it all got there. */
  async settle(): Promise<boolean> {
    const { failures } = this;
    while (this.waiting > 0) await this.tail;
    return !this.unsaved && this.failures === failures;
  }
}

/** Whether everything got there, in the time there is. */
async function settled(of: TodoStore, most: number): Promise<boolean> {
  let all = false;
  const settling = of.settle().then((done) => {
    all = done;
  });
  return (await inTime(settling, most)) && all;
}

let account: string | null = null;
let store = new TodoStore(null);

/** The to-dos of whoever's signed in. */
export function todoStore(user: string): TodoStore {
  account = user;
  if (store.account !== user) store = new TodoStore(user);
  return store;
}

keepWork({
  signedInAs: (id) => {
    account = id;
  },
  settleAll: async (most) => store.account !== account || settled(store, most),
  abandonAll: () => {
    store = new TodoStore(null);
  },
});

if (typeof window !== "undefined")
  window.addEventListener("beforeunload", (event) => {
    if (store.unsaved) event.preventDefault();
  });
