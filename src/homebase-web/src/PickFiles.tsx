import { useEffect, useState } from "react";
import { ChevronRight, FileText, Folder, RefreshCw } from "lucide-react";
import { api, formatSize } from "./api";
import type { DirectoryListing, LibraryEntry } from "./api";
import type { MyFile } from "./pages/pictures";
import { isPage } from "./pages/urls";
import Sheet from "./Sheet";

/** Choosing files out of My files, from one folder or several, to be copied somewhere. */
export default function PickFiles({ onPick, onClose }: { onPick: (files: MyFile[]) => void; onClose: () => void }) {
  const [folder, setFolder] = useState("");
  const [entries, setEntries] = useState<LibraryEntry[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [picked, setPicked] = useState<ReadonlyMap<string, MyFile>>(new Map());

  useEffect(() => {
    const controller = new AbortController();
    setEntries(null);
    setError(null);
    api<DirectoryListing>(`/files?${new URLSearchParams({ path: folder })}`, { signal: controller.signal })
      .then((listing) => setEntries(listing.entries))
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        setEntries([]);
        setError(failure instanceof Error ? failure.message : "Uncloud can’t be reached.");
      });
    return () => controller.abort();
  }, [folder]);

  const pick = ({ path, name, size }: LibraryEntry) =>
    setPicked((now) => {
      const next = new Map(now);
      if (!next.delete(path)) next.set(path, { path, name, size: size ?? 0 });
      return next;
    });
  const parts = folder.split("/").filter(Boolean);

  return (
    <Sheet title="Attach from My files" onClose={onClose}>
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
        <ul className="folder-list pick-files" aria-label="Files" aria-busy={entries === null}>
          {entries === null ? (
            <li className="folder-list-note">
              <RefreshCw className="spin" size={15} />
              Opening…
            </li>
          ) : entries.length === 0 ? (
            !error && <li className="folder-list-note">Nothing in here.</li>
          ) : (
            entries.map((entry) => (
              <li key={entry.path}>
                {entry.isDirectory ? (
                  <button type="button" className="folder-choice" onClick={() => setFolder(entry.path)}>
                    <Folder size={18} strokeWidth={1.6} fill="currentColor" fillOpacity={0.14} />
                    <span>{entry.name}</span>
                    <ChevronRight size={15} />
                  </button>
                ) : (
                  <label
                    className={`folder-choice${isPage(entry.name) ? " off" : ""}`}
                    title={isPage(entry.name) ? "Web pages can’t be attached to a note." : undefined}
                  >
                    <input type="checkbox" checked={picked.has(entry.path)} disabled={isPage(entry.name)} onChange={() => pick(entry)} />
                    <FileText size={18} strokeWidth={1.6} />
                    <span>{entry.name}</span>
                    <small>{formatSize(entry.size)}</small>
                  </label>
                )}
              </li>
            ))
          )}
        </ul>
      </div>
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <div className="edit-actions">
        <button type="button" className="button secondary" onClick={onClose}>
          Cancel
        </button>
        <button type="button" className="button primary" disabled={picked.size === 0} onClick={() => onPick([...picked.values()])}>
          {picked.size > 1 ? `Attach ${picked.size} files` : "Attach"}
        </button>
      </div>
    </Sheet>
  );
}
