import { ownApi } from "./api";
import { today } from "./calendarTime";
import type { When } from "./days";
import type { Theirs } from "./notesApi";
import { within } from "./patience";
import { todosChanged } from "./reminding";

/** To-dos and their lists, as the host gathers them (docs/notes.md, To-dos). */

/** A line of a list, or a line with a day in a note. Its time and its repeat are as a page says them (repeats.ts). */
export interface Todo extends When {
  /** Made from its page and its words, so it's another once those change. */
  id: string;
  text: string;
  done: boolean;
  doneAt: string | null;
  /** The day it would come back on, done now, or null when it wouldn't. */
  next: string | null;
  /** The page it's in. */
  path: string;
  /** The list it's in, by name, or null for one in a note. */
  list: string | null;
  /** The note it's in, by title, or null for one in a list. */
  note: string | null;
  /** Which checklist line of its page it is, which is the order a list has them in. */
  line: number;
}

export interface TodoList extends Theirs {
  path: string;
  name: string;
  /** Whether a link reaches it. */
  shared: boolean;
  /** Whether it's shared with anybody here. */
  withPeople: boolean;
  /** How many in it are still to do. */
  open: number;
  /** Whether it's where to-dos are kept that were put in no list. */
  noList: boolean;
}

export interface TodosPage {
  /** Each day's in order, with what's overdue under today, and those with no day as they are in their lists. */
  todos: Todo[];
  /** In order, with the one that's no list first. */
  lists: TodoList[];
  /** Those that have been put away. Nothing in them is among the to-dos. */
  archived: TodoList[];
  /** How many pages are still to be read. */
  reading: number;
}

export interface DonePage {
  todos: Todo[];
  next: string | null;
}

/** Whether whoever's signed in can change what's in a list: their own, or one they were given to. */
export const canChange = (list: TodoList) => !list.owner || list.access === "edit";

/** What to change about one. What isn't said stays as it is. */
export type TodoChange = Partial<When & { done: boolean; text: string; list: string }>;

/** Asked as whoever's signed in, and given up on in the end, so what waits behind it isn't kept waiting for good. */
const ask = <T>(path: string, init?: RequestInit) => within(0, (signal) => ownApi<T>(path, { ...init, signal }));

/** The same, for what can change what there is to be reminded of, which is looked at again once it's done. */
const change = async <T>(path: string, init: RequestInit) => {
  const answer = await ask<T>(path, init);
  todosChanged.dispatchEvent(new Event("change"));
  return answer;
};

const at = (path: string) => new URLSearchParams({ path }).toString();

/** Everything still to do, what's been ticked since a moment, and every list. */
export const listTodos = (since: Date) =>
  ask<TodosPage>(`/notes/todos?${new URLSearchParams({ since: since.toISOString(), today: today(), people: "true" })}`);

/** What's been done, the last first: what was in one list, or what had a day. */
export const listDone = (of: { list: string } | { dated: true }, before: string | null) =>
  ask<DonePage>(
    `/notes/todos/done?${new URLSearchParams({ people: "true", ...("list" in of ? { list: of.list } : { dated: "true" }), ...(before && { before }) })}`,
  );

/**
 * A new one at the end of a list, or in no list when none is said.
 *
 * @param adding An id for this one, the same each time it's sent, so that it's added once.
 */
export const addTodo = (text: string, when: Omit<When, "turn">, list: string | null, adding: string) =>
  change<Todo>("/notes/todos", { method: "POST", body: JSON.stringify({ text, ...when, list, adding }) });

/** Said with the day it is here, for one that repeats to come back after. */
export const changeTodo = (id: string, what: TodoChange) =>
  change<Todo>(`/notes/todos/${encodeURIComponent(id)}`, { method: "PATCH", body: JSON.stringify({ ...what, today: today() }) });

/** Among the rest for a day, or of a list, whatever its day: after one of them, or ahead of one, or alone. */
export const placeTodo = (id: string, place: { day: string | null; list: string | null; after?: string; before?: string }) =>
  ask<Todo>(`/notes/todos/${encodeURIComponent(id)}/place`, { method: "POST", body: JSON.stringify({ ...place, today: today() }) });

/** Says which ids others in the list that say the same have now, by those they had, or null when it can't be sure. */
export const deleteTodo = (id: string) =>
  change<{ updatedIds?: Record<string, string> | null }>(`/notes/todos/${encodeURIComponent(id)}`, { method: "DELETE" });

export const makeList = (name: string) => ask<TodoList>("/notes/lists", { method: "POST", body: JSON.stringify({ name }) });

export const renameList = (path: string, name: string) =>
  ask<{ path: string }>(`/notes/lists?${at(path)}`, { method: "PATCH", body: JSON.stringify({ name }) });

/** Out of sight with everything in it, or back. */
export const archiveList = (path: string, archived: boolean) =>
  change(`/notes/lists/archive?${at(path)}`, { method: "POST", body: JSON.stringify({ archived }) });

/** After another list, or first. */
export const placeList = (path: string, after: string | null) =>
  ask(`/notes/lists/place?${at(path)}`, { method: "POST", body: JSON.stringify({ after }) });

/** What's still to do in one list, put away or not. */
export const todosIn = (path: string) => ask<{ todos: Todo[] }>(`/notes/lists?${at(path)}`).then((list) => list.todos);

export const deleteList = (path: string) => change(`/notes/lists?${at(path)}`, { method: "DELETE" });
