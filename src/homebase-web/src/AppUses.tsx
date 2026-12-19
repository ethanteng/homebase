import { useEffect, useState } from "react";
import type { ReactNode } from "react";
import { ChevronRight, Folder, Plus, RefreshCw, X } from "lucide-react";
import { api } from "./api";
import type { DirectoryListing, LibraryEntry } from "./api";
import type { AppFiles, AppNotes } from "./appsApi";
import Sheet from "./Sheet";

// What an app may use, chosen when it asks and changed later in My account (docs/connected-apps.md).

/** How far one thing goes, for something an app may use: each is a word or two, side by side. */
export function Levels<T extends string>({
  label,
  levels,
  level,
  onChange,
  disabled,
}: {
  label: string;
  levels: readonly (readonly [T, string])[];
  level: T;
  onChange: (level: T) => void;
  disabled?: boolean;
}) {
  return (
    <span className="app-tabs app-levels" role="radiogroup" aria-label={label}>
      {levels.map(([id, words]) => (
        <label key={id} className={id === level ? "chosen" : undefined}>
          <input type="radio" name={label} checked={id === level} disabled={disabled} onChange={() => onChange(id)} />
          {words}
        </label>
      ))}
    </span>
  );
}

export const NOTES: readonly (readonly [Exclude<AppNotes, "none">, string])[] = [
  ["read", "Read"],
  ["change", "Read and change"],
];
export const FILES: readonly (readonly [Exclude<AppFiles, "none">, string])[] = [
  ["names", "Names"],
  ["contents", "Names and contents"],
];

/** Where notes and lists are (docs/notes.md). What's in them is a matter of notes, so leaving one out here would keep an app out of nothing. */
const NOTES_FOLDERS = ["Notes", "Evernote", "Notion", "To-dos"];

const nameOf = (path: string) => path.slice(path.lastIndexOf("/") + 1);

/** The folders an app is kept out of, and another to keep it out of. */
export function LeftOut({
  folders,
  onChange,
  disabled,
}: {
  folders: readonly string[];
  onChange: (folder: string, leftOut: boolean) => void;
  disabled?: boolean;
}) {
  const [choosing, setChoosing] = useState(false);
  return (
    <div className="app-left-out">
      <span className="muted" id="app-left-out">
        Leave out
      </span>
      <ul aria-labelledby="app-left-out">
        {folders.map((folder) => (
          <li key={folder} title={folder}>
            <Folder size={16} aria-hidden="true" />
            <span>{nameOf(folder)}</span>
            <button type="button" aria-label={`Stop leaving out ${nameOf(folder)}`} onClick={() => onChange(folder, false)} disabled={disabled}>
              <X size={15} aria-hidden="true" />
            </button>
          </li>
        ))}
      </ul>
      <button type="button" className="link-button" onClick={() => setChoosing(true)} disabled={disabled} aria-label="Leave out a folder">
        <Plus size={16} aria-hidden="true" />
        Folder
      </button>
      {choosing && (
        <PickFolder
          title="Leave out a folder"
          action="Leave out"
          taken={folders}
          hidden={NOTES_FOLDERS}
          onPick={(folder) => {
            setChoosing(false);
            onChange(folder, true);
          }}
          onClose={() => setChoosing(false)}
        />
      )}
    </div>
  );
}

/** Choosing a folder in My files: the one that's open is the one that's chosen. */
export function PickFolder({
  title,
  action,
  taken,
  hidden,
  onPick,
  onClose,
}: {
  title: string;
  action: string;
  taken: readonly string[];
  /** Folders that aren't offered. */
  hidden: readonly string[];
  onPick: (folder: string) => void;
  onClose: () => void;
}) {
  const [folder, setFolder] = useState("");
  const [folders, setFolders] = useState<LibraryEntry[] | null>(null);
  const [error, setError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    setFolders(null);
    setError("");
    api<DirectoryListing>(`/files?${new URLSearchParams({ path: folder })}`, { signal: controller.signal })
      .then((listing) => setFolders(listing.entries.filter((entry) => entry.isDirectory && !hidden.includes(entry.path))))
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        setFolders([]);
        setError(failure instanceof Error ? failure.message : "Couldn’t open this folder.");
      });
    return () => controller.abort();
  }, [folder, hidden]);

  const parts = folder.split("/").filter(Boolean);
  const inside = taken.some((one) => folder === one || folder.startsWith(`${one}/`));
  return (
    <Sheet title={title} onClose={onClose}>
      <div className="edit-body">
        <nav aria-label="Folder" className="breadcrumbs">
          <button type="button" aria-current={folder === "" ? "location" : undefined} onClick={() => setFolder("")}>
            My files
          </button>
          {parts.map((part, index) => (
            <span key={index}>
              <ChevronRight size={14} />
              <button
                type="button"
                aria-current={index === parts.length - 1 ? "location" : undefined}
                onClick={() => setFolder(parts.slice(0, index + 1).join("/"))}
              >
                {part}
              </button>
            </span>
          ))}
        </nav>
        <ul className="folder-list" aria-label="Folders" aria-busy={folders === null}>
          {folders === null ? (
            <li className="folder-list-note">
              <RefreshCw className="spin" size={15} />
              Opening…
            </li>
          ) : folders.length === 0 ? (
            !error && <li className="folder-list-note">No folders in here.</li>
          ) : (
            folders.map((entry) => (
              <li key={entry.path}>
                <button type="button" className="folder-choice" onClick={() => setFolder(entry.path)}>
                  <Folder size={18} strokeWidth={1.6} fill="currentColor" fillOpacity={0.14} />
                  <span>{entry.name}</span>
                  <ChevronRight size={15} />
                </button>
              </li>
            ))
          )}
        </ul>
        {error && (
          <p className="error-message" role="alert">
            {error}
          </p>
        )}
      </div>
      <div className="edit-actions">
        <button type="button" className="button secondary" onClick={onClose}>
          Cancel
        </button>
        <button type="button" className="button primary" disabled={folder === "" || inside} onClick={() => onPick(folder)}>
          {folder === "" ? action : `${action} “${nameOf(folder)}”`}
        </button>
      </div>
    </Sheet>
  );
}

/** One thing an app may use, with what there is to choose about it beside it and under it. */
export function AppUse({ choose, levels, under }: { choose: ReactNode; levels?: ReactNode; under?: ReactNode }) {
  return (
    <div className="app-use">
      <div className="app-use-row">
        {choose}
        {levels}
      </div>
      {under}
    </div>
  );
}
