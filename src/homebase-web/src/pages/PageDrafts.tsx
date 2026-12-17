import { useEffect, useReducer } from "react";
import { toXhtml } from "./serialize";
import { openSittings, watchSittings } from "./sitting";
import type { Sitting } from "./sitting";

export function downloadDraft(sitting: Sitting) {
  if (!sitting.isCurrentAccount || !sitting.state) return;
  const name = sitting.path?.split("/").at(-1)?.replace(/\.html?$/i, "") ?? "Page";
  const html = [
    '<!doctype html><meta charset="utf-8">',
    '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; base-uri \'none\'">',
    toXhtml(sitting.state.doc),
  ].join("\n");
  const url = URL.createObjectURL(new Blob([html], { type: "text/html;charset=utf-8" }));
  const link = document.createElement("a");
  link.href = url;
  link.download = `${name}.draft.html`;
  link.click();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}

/** Offers recovery even after the original page no longer appears in the file list. */
export function PageDrafts({ host }: { host: string }) {
  const [, changed] = useReducer((version: number) => version + 1, 0);
  useEffect(() => watchSittings((sitting) => {
    if (sitting.host.id === host && sitting.isCurrentAccount) changed();
  }), [host]);
  const drafts = openSittings(host).filter((sitting) => !sitting.attached && sitting.needsDraftRecovery);
  return drafts.map((sitting) => {
    const name = sitting.path?.split("/").at(-1) ?? "Page";
    return (
      <div className="page-notice page-warning" role="status" key={sitting.path ?? name}>
        <p>Your changes to “{name}” couldn’t be saved. The draft is still in this window.</p>
        <div className="page-notice-actions">
          <button className="button primary" onClick={() => downloadDraft(sitting)}>Download draft</button>
          <button className="button secondary" onClick={() => {
            if (window.confirm(`Discard the unsaved draft of “${name}”?`)) sitting.abandon();
          }}>Discard draft</button>
        </div>
      </div>
    );
  });
}
