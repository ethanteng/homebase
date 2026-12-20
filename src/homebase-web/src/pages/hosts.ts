import {
  api,
  downloadUrl,
  fileUrl,
  loadPage,
  ownApi,
  pageUrl,
  savePage,
  savePageCopy,
  saveSharedPage,
  saveSharedPageCopy,
  sharedPageFileUrl,
  sharedPageUrl,
  sharedUrl,
} from "../api";
import type { ShareAccess } from "../api";
import { addFile, addPicture, copyMine, isShared, makeNote, nameNote, saveSharedNote, saveSharedNoteCopy, sharedNoteFileUrl, sharedNoteUrl } from "../notesApi";
import type { Lead, PageHost } from "./sitting";
import { looksLikeOurs, shown } from "./urls";
import type { LinkTarget } from "./urls";

// The folders at the top of My files whose pages are notes, and the one whose pages are lists. A drive
// that ignores capitals can have them by another name, as the host knows too (docs/notes.md, Notes).
const NOTES = /^(notes|evernote|notion)\//i;
const LISTS = /^to-dos\//i;

/** Where the host says a link leads. */
interface Led {
  place: "note" | "page" | "file" | "folder" | "beside" | "web";
  path: string;
}

/**
 * Whether the host has to say where a link leads. In one's own page a path leads where it says, and only an address that
 * opens something here is worth asking about, for it to open in place of the page rather than in another window.
 */
const asks = (theirs: boolean, target: LinkTarget) => (target.kind === "web" ? looksLikeOurs(target.href) : theirs && target.kind === "path");

/** Asks that of a page in Notes, or among files, where what it leads to opens too if it's there. */
export const leadIn = (notes: boolean): NonNullable<PageHost["lead"]> => (page, href, target) =>
  !asks(isShared(page), target) ? null
    : ownApi<Led>(`/files/link?${new URLSearchParams({ page, href, notes: String(notes) })}`).then(({ place, path }): Lead => {
        const at = encodeURIComponent(path);
        if (place === "web") return { place, path, url: href };
        if (place === "beside") return { place, path, url: "" };
        if (place === (notes ? "note" : "page")) return { place: "here", path, url: "" };
        return place === "folder" ? { place, path, url: `/#${at}` } : { place: "file", path, url: `/?${place === "note" ? "note" : "file"}#${at}` };
      });

/** Your own pages, in My files: opened, followed and saved. */
export const ownPages: PageHost = {
  id: "own",
  load: (path, known) => loadPage(pageUrl(path), known),
  picture: (_page, _src, resolved) => fileUrl(resolved),
  file: (_page, _href, resolved) => (shown(resolved) ? fileUrl(resolved) : downloadUrl(resolved)),
  download: (_page, _href, resolved) => downloadUrl(resolved),
  lead: leadIn(false),
  save: savePage,
  saveCopy: savePageCopy,
  days: (path) => NOTES.test(path) || LISTS.test(path),
  notes: { has: (path) => NOTES.test(path), make: makeNote, addPicture, addFile, copyMine },
};

/** Other people's notes that whoever's signed in can change, as they were when last opened: the rest download nothing. */
const changeable = new Set<string>();

/**
 * The same pages in Notes, where a note's file is named for its title once it's left. Open in My files,
 * where the file is what's being looked at, it keeps the name it's listed under. Notes has what other people
 * share too, which is asked for by the address it's known by here.
 */
export const ownNotes: PageHost = {
  ...ownPages,
  load: async (path, known) => {
    if (!isShared(path)) return ownPages.load(path, known);
    const page = await loadPage(sharedNoteUrl(path), known);
    if (page?.editable) changeable.add(path);
    else if (page) changeable.delete(path);
    return page;
  },
  picture: (page, src, resolved) => (isShared(page) ? sharedNoteFileUrl(page, src) : ownPages.picture(page, src, resolved)),
  file: (page, href, resolved) =>
    !isShared(page) ? ownPages.file(page, href, resolved)
      : shown(resolved) ? sharedNoteFileUrl(page, href)
      : changeable.has(page) ? sharedNoteFileUrl(page, href, true) : null,
  download: (page, href, resolved) =>
    !isShared(page) ? downloadUrl(resolved) : changeable.has(page) ? sharedNoteFileUrl(page, href, true) : null,
  lead: leadIn(true),
  save: (path, ...rest) => (isShared(path) ? saveSharedNote : savePage)(path, ...rest),
  saveCopy: (path, ...rest) => (isShared(path) ? saveSharedNoteCopy : savePageCopy)(path, ...rest),
  shared: isShared,
  // Given a day, a line of somebody else's note is in their To-dos.
  days: (path) => isShared(path) || ownPages.days!(path),
  notes: { ...ownPages.notes!, has: (path) => isShared(path) || NOTES.test(path), name: nameNote },
};

/**
 * A shared link's pages: looked at, and saved too when the link lets people edit. What a page shows
 * or links to is asked for by the address the page has for it, so a page shared on its own can still
 * show its own pictures. Only an editor's link downloads what a page links to.
 */
export function sharedPages(token: string, access: ShareAccess): PageHost {
  const editor = access === "edit";
  return {
    id: `shared ${token}`,
    load: (path, known) => loadPage(sharedPageUrl(token, path), known),
    picture: (page, src) => sharedPageFileUrl(token, page, src),
    file: (page, href, resolved) =>
      shown(resolved) ? sharedPageFileUrl(token, page, href) : editor ? sharedPageFileUrl(token, page, href, true) : null,
    download: (page, href) => (editor ? sharedPageFileUrl(token, page, href, true) : null),
    lead: (page, href, target) =>
      !asks(true, target) ? null
        : api<Led>(`/shared/${encodeURIComponent(token)}/link?${new URLSearchParams({ page, href })}`).then(({ place, path }): Lead => {
            if (place === "web") return { place, path, url: href };
            if (place === "beside") return { place, path, url: "" };
            if (place === "folder") return { place, path, url: `/s/${encodeURIComponent(token)}#${encodeURIComponent(path)}` };
            if (place !== "file") return { place: "here", path, url: "" };
            // Numbered after its ending, where the link has two of that name.
            const shows = shown(path.replace(/ \(\d+\)$/, ""));
            return { place, path, url: shows || editor ? sharedUrl(token, shows ? "file" : "download", path) : "" };
          }),
    shared: () => true,
    days: () => true,
    ...(editor && {
      save: (path, content, etag, save) => saveSharedPage(token, path, content, etag, save),
      saveCopy: (path, content, sitting) => saveSharedPageCopy(token, path, content, sitting),
    }),
  };
}
