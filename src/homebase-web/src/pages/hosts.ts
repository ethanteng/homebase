import {
  downloadUrl,
  fileUrl,
  loadPage,
  pageUrl,
  savePage,
  savePageCopy,
  sharedPageFileUrl,
  sharedPageUrl,
} from "../api";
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
 * A shared link's pages, only ever looked at. What a page shows or links to is asked for by the
 * address the page has for it, so a page shared on its own can still show its own pictures.
 */
export function sharedPages(token: string, canDownload: boolean): PageHost {
  return {
    load: (path) => loadPage(sharedPageUrl(token, path)),
    picture: (page, src) => sharedPageFileUrl(token, page, src),
    file: (page, href, resolved) =>
      shown(resolved) ? sharedPageFileUrl(token, page, href) : canDownload ? sharedPageFileUrl(token, page, href, true) : null,
  };
}
