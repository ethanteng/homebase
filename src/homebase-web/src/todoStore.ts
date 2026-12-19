import { ProblemError, SignedOutError } from "./api";
import { dateOf, today } from "./calendarTime";
import type { When } from "./days";
import { addTodo, archiveList, changeTodo, deleteTodo, listTodos, placeList, placeTodo, renameList } from "./todosApi";
import type { Todo, TodoChange, TodoList, TodosPage } from "./todosApi";
import { newId } from "./ids";
import { inTime } from "./patience";
import { keepHere, keepWork } from "./unsaved";

/**
 * What's to be done, as somebody sees and changes it (docs/notes.md, From the To-dos page): shown at once,
 * and sent to the host one change at a time, in the order they were made. It's apart from the page that
 * draws it, so a tick just before going somewhere else still gets there, and so nothing somebody typed goes
 * with a page that's closed: a to-do that couldn't be added, or new words for one, wait here to be tried again.
 */

/** A to-do on the page. Its id is "" while it's not known which it has now. */
export interface Row extends Todo {
  /** The same for as long as it's on the page, whatever becomes of its id. */
  key: string;
  /** Being added, as which one, or why it couldn't be; and whether it's for another list than it was first sent to. */
  adding?: { id: string; failed: string | null; elsewhere?: boolean };
  /** Words typed for it that couldn't be saved, for typing again from. */
  unsaved?: string;
  /** The host no longer returns the row that these unsaved words were for. */
  detached?: boolean;
  /** Ticked just now, and still where it was, for changing one's mind. */
  justDone?: boolean;
}

/** The day one is shown under: its own, or today once that's gone by. */
export const under = (day: string, now = today()) => (day < now ? now : day);

/**
 * One among the rest of them, where the host puts one that nobody has put anywhere (docs/notes.md, In order): ahead of the
 * first for its day with a later time, and otherwise last.
 */
function slot(rows: Row[], row: Row): Row[] {
  const { day, time } = row;
  const later =
    day === null || time === null ? -1 : rows.findIndex((one) => one.day !== null && under(one.day) === under(day) && one.day >= today() && one.time !== null && one.time > time);
  return later < 0 ? [...rows, row] : [...rows.slice(0, later), row, ...rows.slice(later)];
}

const CANT_REACH = "Uncloud can’t be reached.";
/** Why something couldn't be done, as the person is told it. */
export const why = (failure: unknown) => (failure instanceof ProblemError ? failure.message : CANT_REACH);

/** Where to-dos in no list are, before there are any for the host to keep. */
export const NO_LIST: TodoList = {
  path: "", name: "To-dos", shared: false, withPeople: false, open: 0, noList: true, owner: null, access: null, isNew: false,
};

/** A list's to-dos, in the order its page has them, which a new name leaves as it was. */
const inList = (page: TodosPage, path: string) =>
  page.todos.filter((todo) => todo.path === path && todo.list !== null).sort((a, b) => a.line - b.line);

/**
 * The ids a list's to-dos have once it's been renamed, by those they had: an id is made from where its list is as well
 * as from its words, and nothing else about them is another. Null for one that can't be told for sure, as the list was
 * changed somewhere else in that moment.
 */
function idsAfter(were: Todo[], are: Todo[]): Map<string, string | null> {
  const says = (todo: Todo) => JSON.stringify([todo.text, todo.day, todo.done]);
  // Two can say the same, and then it's their order that tells them apart, which the host keeps.
  if (were.length === are.length && were.every((todo, at) => says(todo) === says(are[at])))
    return new Map(were.map((todo, at) => [todo.id, are[at].id]));
  const only = (todos: Todo[], text: string) => {
    const same = todos.filter((todo) => todo.text === text);
    return same.length === 1 ? same[0].id : null;
  };
  return new Map(were.map((todo) => [todo.id, only(were, todo.text) && only(are, todo.text)]));
}

export class TodoStore {
  /** Null until they've been read. */
  rows: Row[] | null = null;
  lists: TodoList[] = [];
  archived: TodoList[] = [];
  reading = 0;
  /** Why something couldn't be done, or they couldn't be read. */
  error = "";
  private unread = false;
  /** What's been typed to add and not been added yet, by the list it's for, for coming back to from another page. */
  readonly drafts = new Map<string, string>();
  version = 0;
  onSignedOut: (() => void) | null = null;

  /** How many times they've been read, for whatever reads something else along with them. */
  read = 0;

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
          return {
            ...todo,
            key: same?.key ?? this.key(),
            ...(same?.unsaved !== undefined && { unsaved: same.unsaved }),
            ...(todo.done && same?.justDone && { justDone: true }),
          };
        }),
        ...before.flatMap((row) => {
          if (row.adding || row.detached) return [row];
          return row.unsaved !== undefined && !returned.has(row.id) ? [{ ...row, detached: true }] : [];
        }),
      ];
      this.lists = page.lists;
      this.archived = page.archived;
      this.read++;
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

  /** Where lists that were renamed here have gone, by where they were, for whatever was asked of one meanwhile. */
  private moved = new Map<string, string>();

  /** Where a list is by now, if it's been renamed here since that was where it was. */
  private current(path: string): string {
    const there = (where: string) => [...this.lists, ...this.archived].some((list) => list.path === where);
    while (!there(path) && this.moved.has(path)) path = this.moved.get(path)!;
    return path;
  }

  /** What to ask the host for one by. An id it had before isn't one: it'd be taken for gone. */
  private idOf(row: Row): string {
    if (!row.id) throw new ProblemError("This to-do has changed. Try again in a moment.", 409);
    return row.id;
  }

  /** Gives to-dos the ids they have now, by those they had, or none where that isn't known until they're read again. */
  private renew(ids: Map<string, string | null>) {
    const renewed = (row: Row): Row => (ids.has(row.id) ? { ...row, id: ids.get(row.id) ?? "" } : row);
    this.changes++;
    this.rows = this.rows?.map(renewed) ?? null;
    for (const [key, row] of this.gone) this.gone.set(key, renewed(row));
  }

  /**
   * Others in a list that say the same as one that has moved, or isn't there or doesn't say it any more. They're told apart
   * by their order, so any of them can have another's id now, and has none here until they've been read again.
   */
  private unsure(path: string, text: string, but: string) {
    const same = [...(this.rows ?? []), ...this.gone.values()].filter((one) => one.id && one.key !== but && one.path === path && one.text === text);
    if (same.length) this.renew(new Map(same.map((one) => [one.id, null])));
  }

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
    const to = change.list === undefined ? undefined : this.current(change.list);
    const list = to === undefined ? undefined : (this.lists.find((one) => one.path === to) ?? NO_LIST);
    this.error = "";
    const { day, time, repeat, turn } = change;
    const newDay = day === undefined ? before.day : day;
    const newRepeat = repeat === undefined ? before.repeat : repeat;
    const newTurn = turn === undefined ? before.turn : turn;
    this.set(key, {
      ...(change.done !== undefined && { done: change.done, justDone: change.done, doneAt: change.done ? new Date().toISOString() : null }),
      ...(day !== undefined && { day }),
      ...(time !== undefined && { time }),
      ...(repeat !== undefined && { repeat }),
      turn: newDay === null || newRepeat === null || newTurn === newDay ? null : newTurn,
      // All of it goes with its day.
      ...(day === null && { time: null, repeat: null, turn: null }),
      ...(change.text !== undefined && { text: change.text, unsaved: undefined }),
      ...(list && { list: list.name, path: list.path }),
    });
    const now = this.row(key);
    if (now && (day !== undefined || time)) {
      this.rows = slot(this.rows!.filter((row) => row !== now), now);
      this.emit();
    }
    void this.queue(async () => {
      const row = this.row(key);
      if (!row) return;
      try {
        this.mine();
        // By the id it has by now, which an earlier change may have given it.
        const now = await changeTodo(this.idOf(row), change.list === undefined ? change : { ...change, list: this.current(change.list) });
        // Taken out of its list here meanwhile, which goes by its id too.
        const gone = this.gone.get(key);
        if (gone) this.gone.set(key, { ...gone, id: now.id });
        // Its line is somewhere else, or says something else, or has the next of it after it.
        if (change.list !== undefined || change.text !== undefined || (change.done && before.repeat !== null)) {
          this.unsure(this.current(before.path), before.text, key);
          this.unsure(now.path, now.text, key);
        }
        // Out of its list or with no day, a line of a note isn't a to-do any more.
        this.set(key, now.note !== null && now.day === null ? null : { ...this.later(key, now) });
      } catch (failure) {
        this.refused(failure);
        const back: Partial<Row> = {};
        const from = this.current(before.path);
        for (const name of Object.keys(change) as (keyof TodoChange)[])
          if (name === "list") Object.assign(back, { list: this.lists.find((one) => one.path === from)?.name ?? before.list, path: from });
          else if (name === "done") Object.assign(back, { done: before.done, doneAt: before.doneAt });
          else if (name === "day") Object.assign(back, { day: before.day, time: before.time, repeat: before.repeat, turn: before.turn });
          else if (name === "repeat") Object.assign(back, { repeat: before.repeat, turn: before.turn });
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

  /**
   * Puts one somewhere else among what it's shown with, on the page at once: another place for its day, or another day; or
   * another place in its list, or another list, with the day it has.
   *
   * @param group What it's now with, itself among them, in order.
   * @param to The day, or the list, that they're for.
   */
  place(key: string, group: string[], to: { day: string } | { list: TodoList }): void {
    const row = this.row(key);
    if (!row || row.adding || row.detached) return;
    this.error = "";
    this.changes++;
    const before = this.rows!;
    const day = "day" in to ? to.day : null;
    // Where it goes is said by what's beside it, which is as much as anybody can see.
    const at = group.indexOf(key);
    const ahead = group.slice(0, at).reverse();
    const behind = group.slice(at + 1);
    if ("day" in to) {
      const on = row.day !== null && under(row.day) === to.day ? row.day : to.day;
      // Only this one, of those that repeat.
      const turn = row.turn ?? row.day;
      const now = { ...row, day: on, turn: row.repeat === null || turn === on ? null : turn };
      const rest = before.filter((one) => one !== row);
      const last = rest.findIndex((one) => one.key === ahead[0]);
      const next = rest.findIndex((one) => one.key === behind[0]);
      const into = last >= 0 ? last + 1 : next >= 0 ? next : rest.length;
      this.rows = [...rest.slice(0, into), now, ...rest.slice(into)];
    } else {
      // Between the lines it's between, until it has one of its own.
      const last = this.row(ahead[0] ?? "")?.line ?? -1;
      const next = this.row(behind[0] ?? "")?.line ?? last + 2;
      const now = { ...row, line: (last + next) / 2, path: to.list.path, list: to.list.name };
      this.rows = before.map((one) => (one === row ? now : one));
    }
    this.emit();
    void this.queue(async () => {
      const one = this.row(key);
      if (!one) return;
      // By the ids they have by now. One that's done, or isn't there yet, isn't anything the host puts others beside.
      const id = (keys: string[]) =>
        keys.map((other) => this.row(other)).find((other) => other && other.id !== "" && !other.done && !other.adding && !other.detached)?.id;
      const after = id(ahead);
      const first = after === undefined ? id(behind) : undefined;
      try {
        this.mine();
        const placed = await placeTodo(this.idOf(one), { day, list: "list" in to ? this.current(to.list.path) : null, after, before: first });
        this.set(key, this.later(key, placed));
        // On a day, only what its line says of itself is another.
        if ("list" in to) for (const path of new Set([this.current(row.path), placed.path])) this.unsure(path, row.text, key);
      } catch (failure) {
        this.refused(failure);
        // Back where it was among whatever is here now.
        const order = new Map(before.map((other, index) => [other.key, index]));
        const from = this.current(row.path);
        this.set(key, { day: row.day, turn: row.turn, line: row.line, path: from, list: this.lists.find((list) => list.path === from)?.name ?? row.list });
        this.rows = [...(this.rows ?? [])].sort((a, b) => (order.get(a.key) ?? Infinity) - (order.get(b.key) ?? Infinity) || 0);
        this.emit();
      }
    });
  }

  /** Lets go of what's been ticked just now, as when somebody leaves the page: it's completed, like the rest of it. */
  tidy(): void {
    this.rows = this.rows && this.rows.map((row) => (row.justDone ? { ...row, justDone: false } : row));
    this.emit();
  }

  /** Puts a list away with everything in it, or has it back, on the page at once. */
  archive(list: TodoList, away: boolean): Promise<void> {
    const without = (lists: TodoList[]) => lists.filter((one) => one.path !== list.path);
    this.lists = away ? without(this.lists) : [...without(this.lists), list];
    this.archived = away ? [...without(this.archived), list] : without(this.archived);
    this.emit();
    return this.arrange(() => archiveList(this.current(list.path), away));
  }

  /** Puts a list after another, or first, on the page at once. */
  placeList(list: TodoList, after: TodoList | null): Promise<void> {
    const rest = this.lists.filter((one) => one.path !== list.path);
    const at = after ? rest.findIndex((one) => one.path === after.path) + 1 : rest.filter((one) => one.noList).length;
    this.lists = [...rest.slice(0, at), list, ...rest.slice(at)];
    this.emit();
    return this.arrange(() => placeList(this.current(list.path), after && this.current(after.path)));
  }

  /** Adds one at the end of a list, or in none, on the page at once. */
  add(text: string, when: When, list: TodoList | null): void {
    const words = text.replace(/\s+/g, " ").trim();
    if (!words) return;
    const row: Row = {
      id: "",
      key: this.key(),
      text: words,
      done: false,
      doneAt: null,
      ...when,
      next: null,
      // After everything that's there.
      line: Number.MAX_SAFE_INTEGER,
      path: list ? this.current(list.path) : NO_LIST.path,
      list: list?.name ?? NO_LIST.name,
      note: null,
      adding: { id: newId(), failed: null },
    };
    this.error = "";
    this.changes++;
    this.rows = slot(this.rows ?? [], row);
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
        const made = await addTodo(row.text, { day: row.day, time: row.time, repeat: row.repeat }, row.path || null, row.adding.id);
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
        const was = this.gone.get(key) ?? row;
        const { updatedIds } = await deleteTodo(this.idOf(was));
        if (updatedIds) this.renew(new Map(Object.entries(updatedIds)));
        else this.unsure(was.path, was.text, key);
      } catch (failure) {
        // One that's gone already is what was asked for.
        if (failure instanceof ProblemError && failure.status === 404) return;
        this.refused(failure);
        this.changes++;
        const rows = this.rows ?? [];
        this.rows = [...rows.slice(0, at), this.gone.get(key) ?? row, ...rows.slice(at)];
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

  /**
   * Renames a list, after everything that's waiting. Its to-dos are known by other ids from then on, which they're given
   * before anything that comes after it is done: what's asked of one meanwhile goes by the id it has by then.
   *
   * @returns Where it is now.
   */
  async rename(list: TodoList, name: string): Promise<string> {
    let path = list.path;
    await this.arrange(async () => {
      const from = this.current(list.path);
      const since = dateOf(today());
      const were = inList(await listTodos(since), from);
      this.mine();
      const { path: to } = await renameList(from, name);
      path = to;
      let are: Todo[] = [];
      try {
        this.mine();
        are = inList(await listTodos(since), to);
      } catch {
        // It's renamed all the same. Its to-dos have no id here until they've been read again.
      }
      this.renew(idsAfter(were, are));
      const follow = <T extends Todo>(todo: T): T => (todo.path === from ? { ...todo, path: to, list: name } : todo);
      this.rows = this.rows?.map(follow) ?? null;
      for (const [key, row] of this.gone) this.gone.set(key, follow(row));
      this.lists = this.lists.map((one) => (one.path === from ? { ...one, path: to, name } : one));
      if (to !== from) {
        this.moved.set(from, to);
        this.moved.delete(to);
        const typed = this.drafts.get(from);
        if (typed !== undefined) this.drafts.set(to, typed);
        this.drafts.delete(from);
      }
      this.emit();
    });
    return path;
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

keepHere(() => store.drafts.size > 0);

if (typeof window !== "undefined")
  window.addEventListener("beforeunload", (event) => {
    if (store.unsaved) event.preventDefault();
  });
