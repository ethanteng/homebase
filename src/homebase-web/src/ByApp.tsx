import { Check, X } from "lucide-react";
import { api } from "./api";
import type { AppOnNote } from "./appsApi";
import { onDay } from "./appsApi";
import { AppMark } from "./ConnectedApps";

// What a connected app did to a note, said on the note (docs/connected-apps.md, Undoing).

const at = (path: string) => new URLSearchParams({ path }).toString();

/** What an app did to this note last, or null when there's nothing to say about that. */
export const changeOnNote = (path: string, signal?: AbortSignal) =>
  api<{ change: AppOnNote | null }>(`/apps/changes?${at(path)}`, { signal }).then(({ change }) => change);
export const seenChange = (path: string) => api(`/apps/changes/seen?${at(path)}`, { method: "POST", body: "{}" });
/** Undoes it, or does it again, and says where the note is then. */
export const undoChange = (id: string, again = false) =>
  api<{ path: string; change: AppOnNote }>(`/apps/changes/${id}/${again ? "redo" : "undo"}`, { method: "POST", body: "{}" });

const when = (time: string) => {
  const day = onDay(time);
  const clock = new Date(time).toLocaleTimeString(undefined, { hour: "numeric", minute: "2-digit" });
  return day === "today" ? `at ${clock}` : day === "yesterday" ? `yesterday at ${clock}` : `on ${day}`;
};

/** The line over a note an app made or changed: what it did, seeing that, and undoing it. */
export function ByApp({
  change,
  seeing,
  busy,
  onSee,
  onUndo,
  onDismiss,
}: {
  change: AppOnNote;
  seeing: boolean;
  busy: boolean;
  onSee: (seeing: boolean) => void;
  /** Or done again, once it's been undone. */
  onUndo: (again: boolean) => void;
  onDismiss: () => void;
}) {
  return (
    <div className="by-app" role="status">
      {change.undone ? <Check size={20} className="by-app-done" aria-hidden="true" /> : <AppMark name={change.name} host={change.host} />}
      <span>{change.undone ? "Back as it was" : `${change.name} ${change.kind === "made" ? "made" : "changed"} this ${when(change.at)}`}</span>
      <span className="by-app-actions">
        {change.diff && change.diff.lines.length > 0 && !change.undone && (
          <button type="button" className="button secondary" aria-pressed={seeing} onClick={() => onSee(!seeing)}>
            {seeing ? "Hide changes" : "See changes"}
          </button>
        )}
        <button type="button" className="button secondary" disabled={busy} onClick={() => onUndo(change.undone)}>
          {change.undone ? "Redo" : "Undo"}
        </button>
        <button type="button" className="icon-button" aria-label="Dismiss" title="Dismiss" onClick={onDismiss}>
          <X size={17} />
        </button>
      </span>
    </div>
  );
}
