import { api, ownApi, requireColumnWidths } from "./api";
import type { LibraryEntry, ShareAccess } from "./api";
import { isShared } from "./notesApi";
import { ownPages } from "./pages/hosts";
import type { PageHost } from "./pages/sitting";
import { shown } from "./pages/urls";

/**
 * Files and folders people here share with each other (docs/technical.md, Sharing with people here). Somebody else's is
 * known by an address: `.shared/`, the share, what the thing that's shared is called, and where in it. Every request that
 * takes a path takes one.
 */

/** The folders that lead to a path, the nearest last, each with its own. An address starts with what's shared. */
export function crumbsOf(path: string): { name: string; path: string }[] {
  const parts = path.split("/").filter(Boolean);
  const hidden = isShared(path) ? 2 : 0;
  return parts.slice(hidden).map((name, index) => ({ name, path: parts.slice(0, hidden + index + 1).join("/") }));
}

/** Where something is, as it's read: nothing of an address but the names in it. */
export const readable = (path: string) => crumbsOf(path).map((crumb) => crumb.name).join("/");

/** What's above everything: one's own files, or what's shared with one. */
export const rootOf = (path: string) => (isShared(path) ? "Shared with me" : "My files");

/** Whether something is the added drive's folder, or in it. */
export const isOnDrive = (path: string, drive: string | null | undefined) => !!drive && (path === drive || path.startsWith(`${drive}/`));

/** Whether something can be copied and downloaded: one's own, or what somebody lets one change. */
export const mayTake = (entry: Pick<LibraryEntry, "owner" | "access">) => !entry.owner || entry.access === "edit";

/**
 * Whether it can be moved, renamed and deleted too, which only whoever's it is can do with the very thing that's shared, and
 * with one that's in a folder of theirs that's only to look at. The added drive's own folder stays where it is.
 */
export const mayMove = (entry: Pick<LibraryEntry, "owner" | "access" | "stays" | "driveConnected">) =>
  mayTake(entry) && !entry.stays && entry.driveConnected == null;

const at = (path: string) => new URLSearchParams({ path }).toString();

/** It's been looked at, so it's not new any more. */
export const sawSharedFile = (path: string) => ownApi(`/files/shared/seen?${at(path)}`, { method: "POST" });

/** Off the list of whoever's signed in. Whoever's it is still has it. */
export const leaveSharedFile = (path: string) => ownApi(`/files/shared?${at(path)}`, { method: "DELETE" });

/** Somebody else here, and what they can do with some files that are being shared. */
interface FilePerson {
  id: string;
  name: string;
  access: ShareAccess | null;
  /** Whether it isn't the same for all of them. */
  mixed: boolean;
  /** What they can do with it because a folder it's in is shared with them. */
  folder: ShareAccess | null;
}

export const listFilePeople = (paths: string[], signal?: AbortSignal) =>
  ownApi<{ people: FilePerson[] }>("/files/people", { method: "POST", body: JSON.stringify({ paths }), signal }).then((answer) => answer.people);

/**
 * Lets somebody do this with them from now on, or nothing. Says what everybody can now.
 *
 * @param fromNotes Whether that's from Notes, where a note that's shared is only in Notes.
 */
export const shareFilesWith = (paths: string[], person: string, access: ShareAccess | null, fromNotes = false) =>
  ownApi<{ people: FilePerson[] }>("/files/people", { method: "PUT", body: JSON.stringify({ paths, person, access, ...(fromNotes && { fromNotes }) }) }).then((answer) => answer.people);

/** Something of one's own that a page links to, and who here has it already. */
export interface LinkedThing {
  path: string;
  name: string;
  isDirectory: boolean;
  people: string[];
  /** The page's link can open it without an additional grant. */
  withLink?: boolean;
}

export interface LinkedListing {
  linked: LinkedThing[];
  truncated?: boolean;
}

export const listLinked = (path: string, signal?: AbortSignal) =>
  ownApi<LinkedListing>(`/files/linked?${at(path)}`, { signal });

const pageFile = (page: string, src: string, download = false) =>
  `/api/files/page-file?${new URLSearchParams({ page, src, ...(download && { download: "true" }) })}`;

/**
 * Pages in My files and in what's shared with whoever's signed in. What one of somebody else's shows or links to is asked
 * for as the page names it, so that one shared by itself can still show its own pictures.
 *
 * @param take Whether what's being looked at can be downloaded.
 */
export const filePages = (take: boolean): PageHost => ({
  ...ownPages,
  picture: (page, src, resolved) => (isShared(page) ? pageFile(page, src) : ownPages.picture(page, src, resolved)),
  file: (page, href, resolved) =>
    !isShared(page) ? ownPages.file(page, href, resolved) : shown(resolved) ? pageFile(page, href) : take ? pageFile(page, href, true) : null,
  download: (page, href, resolved) =>
    !isShared(page) ? ownPages.download!(page, href, resolved) : take ? pageFile(page, href, true) : null,
  saveCopy: async (path, content, sitting) => {
    if (!isShared(path)) return ownPages.saveCopy!(path, content, sitting);
    const kept = await api<{ path: string | null; name: string; supportsColumnWidths?: boolean }>(`/files/page/copy?${at(path)}`, {
      method: "POST", body: JSON.stringify({ content, sitting }),
    });
    requireColumnWidths(content, kept.supportsColumnWidths);
    return kept.path ?? { name: kept.name, inLink: false };
  },
  shared: isShared,
});
