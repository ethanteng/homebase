import {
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
import type { ShareAccess } from "../api";
import type { PageHost } from "./PageView";
import { shown } from "./urls";

/** Your own pages, in My files: opened, followed and saved. */
export const ownPages: PageHost = {
  load: (path) => loadPage(pageUrl(path)),
  picture: (_page, _src, resolved) => fileUrl(resolved),
  file: (_page, _href, resolved) => (shown(resolved) ? fileUrl(resolved) : downloadUrl(resolved)),
  save: savePage,
  saveCopy: savePageCopy,
};

/**
 * A shared link's pages: looked at, and saved too when the link lets people edit. What a page shows
 * or links to is asked for by the address the page has for it, so a page shared on its own can still
 * show its own pictures. Only an editor's link downloads what a page links to.
 */
export function sharedPages(token: string, access: ShareAccess): PageHost {
  const editor = access === "edit";
  return {
    load: (path) => loadPage(sharedPageUrl(token, path)),
    picture: (page, src) => sharedPageFileUrl(token, page, src),
    file: (page, href, resolved) =>
      shown(resolved) ? sharedPageFileUrl(token, page, href) : editor ? sharedPageFileUrl(token, page, href, true) : null,
    shared: true,
    ...(editor && {
      save: (path: string, content: string, etag: string) => saveSharedPage(token, path, content, etag),
      saveCopy: (path: string, content: string) => saveSharedPageCopy(token, path, content),
    }),
  };
}
