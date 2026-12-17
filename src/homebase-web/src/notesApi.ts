import { ownApi, sendFile, sendPage } from "./api";
import type { PageKind, PageSave, SavedPage } from "./api";

/** Notes and to-dos as the host keeps them (docs/notes.md, The API). Paths are in My files. */

/** A note as the list shows it. */
export interface Note {
  path: string;
  title: string;
  /** How it goes on after its title. */
  words: string;
  /** Its notebook's folder, or null for one in none. */
  notebook: string | null;
  changed: string;
  kind: PageKind;
  editable: boolean;
  /** Whether a link reaches it. */
  shared: boolean;
  /** Whether it's the copy Syncthing keeps of a note changed in two places. */
  conflict: boolean;
  favorite: boolean;
}

export interface NotesPage {
  notes: Note[];
  /** Where the next page starts, or null when this is the last. */
  next: string | null;
  /** How many are still to be read, and listed by their files' names until they are. */
  reading: number;
}

export interface Notebook {
  path: string;
  name: string;
  from: "notes" | "evernote" | "notion";
  notes: number;
}

export interface NotebookList {
  notebooks: Notebook[];
  /** How many notes there are, in notebooks or not. */
  notes: number;
  reading: number;
}

/** Where a page is now, and which version of it. */
export interface PlacedNote {
  path: string;
  etag: string;
}

const at = (path: string) => new URLSearchParams({ path }).toString();

export function listNotes(
  asked: { notebook?: string | null; favorites?: boolean; q?: string; before?: string | null; limit?: number },
  signal?: AbortSignal,
): Promise<NotesPage> {
  const query = new URLSearchParams();
  if (asked.notebook) query.set("notebook", asked.notebook);
  if (asked.favorites) query.set("favorites", "true");
  if (asked.q) query.set("q", asked.q);
  if (asked.before) query.set("before", asked.before);
  if (asked.limit) query.set("limit", String(asked.limit));
  const said = query.toString();
  return ownApi<NotesPage>(`/notes${said && `?${said}`}`, { signal });
}

export const listNotebooks = (signal?: AbortSignal) => ownApi<NotebookList>("/notes/notebooks", { signal });

export const makeNotebook = (name: string) =>
  ownApi<Notebook>("/notes/notebooks", { method: "POST", body: JSON.stringify({ name }) });

/** A new note, with what's typed so far. Asked again by the same sitting, it's the same note. */
export async function makeNote(notebook: string | null, content: string, save: PageSave): Promise<SavedPage & { path: string }> {
  const response = await sendPage("/api/notes", "POST", { notebook, content }, save);
  const made = (await response.json()) as SavedPage & { path: string };
  return { path: made.path, etag: made.etag, merged: made.merged === true };
}

/** The note's file named for its title, which can move it and its pictures. Says where it is now, moved or not. */
export const nameNote = (path: string) => ownApi<PlacedNote>(`/notes/name?${at(path)}`, { method: "POST" });

export const moveNote = (path: string, notebook: string | null, account: string) =>
  ownApi<PlacedNote>(`/notes/move?${at(path)}`, {
    method: "POST", body: JSON.stringify({ notebook }), headers: { "X-Homebase-User": account },
  });

/** Makes a note a favorite, or stops it being one. The note itself is as it was. */
export async function favoriteNote(path: string, favorite: boolean, account: string): Promise<void> {
  await ownApi(`/notes/favorite?${at(path)}`, { method: "POST", body: JSON.stringify({ favorite }), headers: { "X-Homebase-User": account } });
}

/** To Trash, with its pictures. */
export async function deleteNote(path: string, account: string): Promise<void> {
  await ownApi(`/notes?${at(path)}`, { method: "DELETE", headers: { "X-Homebase-User": account } });
}

/** Keeps a picture beside a note, and says what the note is to call it by. */
export async function addPicture(path: string, picture: File, uploadId: string, signal?: AbortSignal): Promise<string> {
  const response = await sendFile(`/api/notes/pictures?${new URLSearchParams({ path, name: picture.name, uploadId })}`, picture, signal);
  return ((await response.json()) as { src: string }).src;
}
