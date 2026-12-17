import { useSyncExternalStore } from "react";
import { pageDrafts } from "./drafts";
import type { Sitting } from "./sitting";

const nameOf = (sitting: Sitting) => sitting.path?.split("/").at(-1) ?? "Page";

function download(sitting: Sitting) {
  const draft = sitting.draftContent();
  if (draft === null) return;
  // Opened from a disk, it's only to be read: nothing in it runs or is fetched. Ticks are in the page's own
  // terms, which nothing but Uncloud draws.
  const html = [
    '<!doctype html><meta charset="utf-8">',
    '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; style-src \'unsafe-inline\'; base-uri \'none\'">',
    "<style>li[data-checked]{list-style:'☐ '}li[data-checked=true]{list-style:'☑ '}</style>",
    draft,
  ].join("\n");
  const link = document.createElement("a");
  link.href = URL.createObjectURL(new Blob([html], { type: "text/html;charset=utf-8" }));
  link.download = `${nameOf(sitting).replace(/\.x?html?$/i, "")} draft.html`;
  link.click();
  window.setTimeout(() => URL.revokeObjectURL(link.href), 1000);
}

export function DownloadPageDraft({ sitting, disabled }: { sitting: Sitting; disabled?: boolean }) {
  return (
    <button type="button" className="button primary" onClick={() => download(sitting)} disabled={disabled}>
      Download draft
    </button>
  );
}

/**
 * What was typed in a page that's gone since, once its editor has been left: there's nowhere to save it, and
 * the page isn't in any list to be opened from. It's above every page of the app, so nothing here may load the
 * editor (`drafts.ts`).
 */
export default function PageDrafts({ host, account }: { host: string; account: string | null }) {
  const drafts = useSyncExternalStore(pageDrafts.subscribe, pageDrafts.snapshot);
  return drafts
    .filter((one) => one.host.id === host && one.account === account)
    .map((one) => (
      <div key={one.path} className="page-notice page-warning" role="alert">
        <p>Your changes to “{nameOf(one)}” couldn’t be saved.</p>
        <div className="page-notice-actions">
          <DownloadPageDraft sitting={one} />
          <button
            type="button"
            className="button secondary"
            onClick={() => {
              if (window.confirm(`Discard your changes to “${nameOf(one)}”?`)) one.abandon();
            }}
          >
            Discard draft
          </button>
        </div>
      </div>
    ));
}
