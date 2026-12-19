import { ownApi, putPage, requireColumnWidths, sendFile, sendPage } from "./api";
import type { PageKind, PageSave, SavedPage, ShareAccess } from "./api";
import type { CommentHost, CommentList, FileComment } from "./comments";
import type { MyFile } from "./pages/pictures";

/**
 * Notes and to-dos as the host keeps them (docs/notes.md, The API). Paths are in My files, or, of what somebody else
 * here shares, an address that says nothing of where it is in theirs.
 */

/** Whether something is somebody else's, by its path. No path in My files starts this way. */
export const isShared = (path: string) => path.startsWith(".shared/");

/** Whose something shared is. */
export interface Owner {
  id: string;
  name: string;
}

/** What's said of anything that can be somebody else's. */
export interface Theirs {
  /** Whose it is, or null for one's own. */
  owner: Owner | null;
  /** What whoever's signed in can do with it, or null for one's own, which is everything. */
  access: ShareAccess | null;
  /** Whether it's been shared since they last looked. */
  isNew: boolean;
}

/** A note as the list shows it. */
export interface Note extends Theirs {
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
  /** Whether it's shared with anybody here, by itself or with its notebook. */
  withPeople: boolean;
  /** Whether it can be had off the list by itself, being somebody else's. One in a shared notebook goes with that. */
  leaves: boolean;
  /** Whether it's the copy Syncthing keeps of a note changed in two places. */
  conflict: boolean;
  favorite: boolean;
  /** The connected app that changed it last, until that's been put away or somebody has gone on typing. */
  by?: { name: string; host: string } | null;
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
  shared: boolean;
  withPeople: boolean;
}

/** A notebook of somebody else's. */
export interface SharedNotebook extends Theirs {
  path: string;
  name: string;
  owner: Owner;
  access: ShareAccess;
}

export interface NotebookList {
  notebooks: Notebook[];
  /** How many notes there are, in notebooks or not. */
  notes: number;
  reading: number;
  sharedNotebooks: SharedNotebook[];
  /** Whether the host supports sharing with people here. */
  supportsPeople: boolean;
  /** Whether anybody shares a note or a notebook with whoever's signed in. */
  anyShared: boolean;
  /** Whether there's anybody else here. */
  others: boolean;
}

/** Where a page is now, and which version of it. */
export interface PlacedNote {
  path: string;
  etag: string;
}

const at = (path: string) => new URLSearchParams({ path }).toString();

export function listNotes(
  asked: { notebook?: string | null; favorites?: boolean; shared?: boolean; q?: string; before?: string | null; limit?: number },
  signal?: AbortSignal,
): Promise<NotesPage> {
  // With other people's among them, for knowing what they are.
  const query = new URLSearchParams({ people: "true" });
  if (asked.notebook) query.set("notebook", asked.notebook);
  if (asked.favorites) query.set("favorites", "true");
  if (asked.shared) query.set("shared", "true");
  if (asked.q) query.set("q", asked.q);
  if (asked.before) query.set("before", asked.before);
  if (asked.limit) query.set("limit", String(asked.limit));
  return ownApi<NotesPage>(`/notes?${query}`, { signal });
}

export async function listNotebooks(signal?: AbortSignal): Promise<NotebookList> {
  // Earlier hosts only returned the person's own notebooks.
  const books = await ownApi<Omit<NotebookList, "supportsPeople" | "sharedNotebooks" | "anyShared" | "others">
    & Partial<Pick<NotebookList, "sharedNotebooks" | "anyShared" | "others">>>("/notes/notebooks", { signal });
  return {
    ...books,
    sharedNotebooks: books.sharedNotebooks ?? [],
    anyShared: books.anyShared ?? false,
    others: books.others ?? false,
    supportsPeople: Array.isArray(books.sharedNotebooks),
  };
}

export const makeNotebook = (name: string) =>
  ownApi<Notebook>("/notes/notebooks", { method: "POST", body: JSON.stringify({ name }) });

/** Gives a notebook another name. Everything in it, and whoever has it, goes with it. Says how it is now. */
export const renameNotebook = (path: string, name: string, account: string) =>
  ownApi<Notebook>(`/notes/notebooks?${at(path)}`, {
    method: "PATCH", body: JSON.stringify({ name }), headers: { "X-Homebase-User": account },
  });

/** A new note, with what's typed so far. Asked again by the same sitting, it's the same note. */
export async function makeNote(notebook: string | null, content: string, save: PageSave): Promise<SavedPage & { path: string }> {
  const response = await sendPage("/api/notes", "POST", { notebook, content }, save);
  const made = (await response.json()) as SavedPage & { path: string };
  return { path: made.path, etag: made.etag, merged: made.merged === true, supportsColumnWidths: made.supportsColumnWidths === true };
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

/** Attaches a file to a note. Says what the note is to call it by, and how large it is. */
export async function addFile(path: string, file: File, uploadId: string, signal?: AbortSignal): Promise<{ src: string; size: number }> {
  const response = await sendFile(`/api/notes/files?${new URLSearchParams({ path, name: file.name, uploadId })}`, file, signal);
  return (await response.json()) as { src: string; size: number };
}

/** Copies one that's in My files already into a note, as a picture or as a file. */
export const copyMine = (path: string, from: MyFile, what: "picture" | "file", uploadId: string, signal?: AbortSignal) =>
  ownApi<{ src: string; size?: number }>(`/notes/${what}s?${new URLSearchParams({ path, from: from.path, uploadId })}`, { method: "POST", signal });

// ───────────────────────────── Somebody else's ─────────────────────────────

const shared = (what: string, query: Record<string, string>) => `/api/notes/shared/${what}?${new URLSearchParams(query)}`;

/** A note of somebody else's, opened and saved as one's own is. */
export const sharedNoteUrl = (path: string) => shared("page", { path });

/** A picture or a file it names, by the address the note gives it. */
export const sharedNoteFileUrl = (page: string, src: string, download = false) =>
  shared("page-file", { page, src, ...(download && { download: "true" }) });

export const sharedNoteDownloadUrl = (path: string) => shared("download", { path });

export const saveSharedNote = (path: string, content: string, etag: string, save: PageSave) =>
  putPage(sharedNoteUrl(path), content, etag, save);

/** Kept beside it, where whoever's it is has it too. Says where that is, or only its name when it's not shared any more. */
export async function saveSharedNoteCopy(path: string, content: string, sitting: string): Promise<string | { name: string; inLink: boolean }> {
  const saved = await ownApi<{ path: string | null; name: string; supportsColumnWidths?: boolean }>(`/notes/shared/page/copy?${at(path)}`, {
    method: "POST", body: JSON.stringify({ content, sitting }),
  });
  requireColumnWidths(content, saved.supportsColumnWidths);
  return saved.path ?? { name: saved.name, inLink: false };
}

/** It's been looked at, so it's not new any more. */
export const sawShared = (path: string) => ownApi(`/notes/shared/seen?${at(path)}`, { method: "POST" });

/** Off the list of whoever's signed in. Whoever's it is still has it. */
export async function leaveShared(path: string, account: string): Promise<void> {
  await ownApi(`/notes/shared?${at(path)}`, { method: "DELETE", headers: { "X-Homebase-User": account } });
}

/** How much is shared that's yet to be looked at, in Notes, in To-dos and among files. */
export const listNew = (signal?: AbortSignal) => ownApi<{ notes: number; lists: number; files?: number }>("/notes/shared/new", { signal });

/** Somebody else here, and what they can do with something that's being shared. */
export interface PersonShare {
  id: string;
  name: string;
  access: ShareAccess | null;
  /** What they can do with it because its notebook is shared with them. */
  notebook: ShareAccess | null;
}

export const listPeople = (path: string, signal?: AbortSignal) =>
  ownApi<{ people: PersonShare[] }>(`/notes/people?${at(path)}`, { signal }).then((answer) => answer.people);

/** Lets somebody do this with it from now on, or nothing. Says what everybody can now. */
export const shareWith = (path: string, person: string, access: ShareAccess | null) =>
  ownApi<{ people: PersonShare[] }>(`/notes/people?${at(path)}`, { method: "PUT", body: JSON.stringify({ person, access }) }).then(
    (answer) => answer.people,
  );

/** Comments on a note of somebody else's, signed with the name of whoever's account this is. */
export const sharedNoteComments: CommentHost = {
  signer: "person",
  list: (path, signal) => ownApi<CommentList>(`/notes/shared/comments?${at(path)}`, { signal }),
  add: (path, body, _author, about) =>
    ownApi<FileComment>(`/notes/shared/comments?${at(path)}`, {
      method: "POST",
      body: JSON.stringify({ body, ...about.passage, replyTo: about.replyTo ?? null }),
    }),
  resolve: (path, id, resolved) =>
    ownApi<FileComment>(`/notes/shared/comments/${encodeURIComponent(id)}/resolve?${at(path)}`, {
      method: "POST",
      body: JSON.stringify({ resolved }),
    }),
  remove: async (path, id) => {
    await ownApi(`/notes/shared/comments/${encodeURIComponent(id)}?${at(path)}`, { method: "DELETE" });
  },
};
