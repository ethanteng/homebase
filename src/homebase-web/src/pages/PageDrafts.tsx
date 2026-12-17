import { useSyncExternalStore } from "react";
import { pageDrafts } from "./drafts";
import type { Sitting } from "./sitting";

function download(sitting: Sitting) {
  const draft = sitting.draftContent();
  if (draft === null) return;
  const name = sitting.path?.split("/").at(-1)?.replace(/\.x?html?$/i, "") || "Page";
  const content = '<!doctype html><meta charset="utf-8">' + draft;
  const link = document.createElement("a");
  link.href = URL.createObjectURL(new Blob([content], { type: "text/html;charset=utf-8" }));
  link.download = `${name} draft.html`;
  link.click();
  window.setTimeout(() => URL.revokeObjectURL(link.href), 1000);
}

export function DownloadPageDraft({ sitting }: { sitting: Sitting }) {
  return (
    <button type="button" className="button primary" onClick={() => download(sitting)}>
      Download draft
    </button>
  );
}

/** Drafts left behind when their original page could no longer be saved. */
export default function PageDrafts({ host, account }: { host: string; account: string | null }) {
  const drafts = useSyncExternalStore(pageDrafts.subscribe, pageDrafts.snapshot);
  return drafts.filter((one) => one.host.id === host && one.account === account).map((one) => (
    <div key={one.path} className="page-notice page-warning" role="alert">
      <p>Your changes to “{one.path}” could not be saved.</p>
      <div className="page-notice-actions">
        <DownloadPageDraft sitting={one} />
        <button type="button" className="button secondary" onClick={() => one.abandon()}>Discard draft</button>
      </div>
    </div>
  ));
}
