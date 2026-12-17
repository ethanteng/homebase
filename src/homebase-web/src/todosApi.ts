import { ownApi } from "./api";
import { within } from "./patience";

/** To-dos and their lists, as the host gathers them (docs/notes.md, To-dos). */

/** A line of a list, or a line with a day in a note. */
export interface Todo {
  /** Made from its page and its words, so it's another once those change. */
  id: string;
  text: string;
  done: boolean;
  doneAt: string | null;
  /** The day it's for, as "2026-12-18", or null for one in a list with none. */
  day: string | null;
  /** The page it's in. */
  path: string;
  /** The list it's in, by name, or null for one in a note. */
  list: string | null;
  /** The note it's in, by title, or null for one in a list. */
  note: string | null;
}

export interface TodoList {
  path: string;
  name: string;
  /** Whether a link reaches it. */
  shared: boolean;
  /** How many in it are still to do. */
  open: number;
}

export interface TodosPage {
  todos: Todo[];
  lists: TodoList[];
  /** How many pages are still to be read. */
  reading: number;
}

export interface DonePage {
  todos: Todo[];
  next: string | null;
}

/** What to change about one. What isn't said stays as it is. */
export type TodoChange = Partial<{ done: boolean; day: string | null; text: string; list: string }>;

/** Asked as whoever's signed in, and given up on in the end, so what waits behind it isn't kept waiting for good. */
const ask = <T>(path: string, init?: RequestInit) => within(0, (signal) => ownApi<T>(path, { ...init, signal }));

const at = (path: string) => new URLSearchParams({ path }).toString();

/** Everything still to do, what's been ticked since a moment, and every list. */
export const listTodos = (since: Date) => ask<TodosPage>(`/notes/todos?${new URLSearchParams({ since: since.toISOString() })}`);

/** What's been done, the last first. */
export const listDone = (before: string | null) =>
  ask<DonePage>(`/notes/todos/done${before ? `?${new URLSearchParams({ before })}` : ""}`);

/**
 * A new one at the end of a list, or of the first list, made if there isn't one, when none is said.
 *
 * @param adding An id for this one, the same each time it's sent, so that it's added once.
 */
export const addTodo = (text: string, day: string | null, list: string | null, adding: string) =>
  ask<Todo>("/notes/todos", { method: "POST", body: JSON.stringify({ text, day, list, adding }) });

export const changeTodo = (id: string, change: TodoChange) =>
  ask<Todo>(`/notes/todos/${encodeURIComponent(id)}`, { method: "PATCH", body: JSON.stringify(change) });

/** Says which ids others in the list that say the same have now, by those they had, or null when it can't be sure. */
export const deleteTodo = (id: string) =>
  ask<{ updatedIds?: Record<string, string> | null }>(`/notes/todos/${encodeURIComponent(id)}`, { method: "DELETE" });

export const makeList = (name: string) => ask<TodoList>("/notes/lists", { method: "POST", body: JSON.stringify({ name }) });

export const renameList = (path: string, name: string) =>
  ask<{ path: string }>(`/notes/lists?${at(path)}`, { method: "PATCH", body: JSON.stringify({ name }) });

export const deleteList = (path: string) => ask(`/notes/lists?${at(path)}`, { method: "DELETE" });
