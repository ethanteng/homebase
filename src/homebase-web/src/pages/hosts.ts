import {
  api,
  downloadUrl,
  fileUrl,
  loadPage,
  pageUrl,
  savePage,
  savePageCopy,
  saveSharedPage,
  saveSharedPageCopy,
  sharedPageFileUrl,
  sharedPageUrl,
} from "../api";
import type { ShareAccess, SharedLinkInfo } from "../api";
import { addPicture, makeNote, nameNote } from "../notesApi";
import type { PageHost } from "./sitting";
import { shown } from "./urls";

// The folders at the top of My files whose pages are notes, and the one whose pages are lists. A drive
// that ignores capitals can have them by another name, as the host knows too (docs/notes.md, Notes).
const NOTES = /^(notes|evernote|notion)\//i;
const LISTS = /^to-dos\//i;

/** Your own pages, in My files: opened, followed and saved. */
export const ownPages: PageHost = {
  id: "own",
  load: (path, known) => loadPage(pageUrl(path), known),
  picture: (_page, _src, resolved) => fileUrl(resolved),
  file: (_page, _href, resolved) => (shown(resolved) ? fileUrl(resolved) : downloadUrl(resolved)),
  save: savePage,
  saveCopy: savePageCopy,
  days: (path) => NOTES.test(path) || LISTS.test(path),
  notes: { has: (path) => NOTES.test(path), make: makeNote, addPicture },
};

/**
 * The same pages in Notes, where a note's file is named for its title once it's left. Open in My files,
 * where the file is what's being looked at, it keeps the name it's listed under.
 */
export const ownNotes: PageHost = { ...ownPages, notes: { ...ownPages.notes!, name: nameNote } };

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
    // A page shared on its own goes on being shared when its owner renames it, under its new name.
    moved: async (path) => {
      const { items } = await api<SharedLinkInfo>(`/shared/${encodeURIComponent(token)}`);
      return !path.includes("/") && items.length === 1 && items[0].preview === "page" ? items[0].path : null;
    },
    picture: (page, src) => sharedPageFileUrl(token, page, src),
    file: (page, href, resolved) =>
      shown(resolved) ? sharedPageFileUrl(token, page, href) : editor ? sharedPageFileUrl(token, page, href, true) : null,
    shared: true,
    days: () => true,
    ...(editor && {
      save: (path, content, etag, save) => saveSharedPage(token, path, content, etag, save),
      saveCopy: (path, content, sitting) => saveSharedPageCopy(token, path, content, sitting),
    }),
  };
}
