import { useEffect, useState } from "react";
import type { SyntheticEvent } from "react";
import { ChevronRight, Folder, RefreshCw, X } from "lucide-react";
import { api } from "./api";
import type {
  DirectoryListing,
  EditAction,
  EditedEntry,
  LibraryEntry,
} from "./api";

export interface Edit {
  action: EditAction;
  entries: LibraryEntry[];
  /** The name a new folder starts with, ready to type over. */
  name?: string;
}

interface Props {
  /** What is being done, and to what. Null while nothing is. */
  edit: Edit | null;
  /** The folder on screen, which is where choosing somewhere for the entries starts. */
  from: string;
  onClose: () => void;
  /** Called once the change is made, with a sentence saying what happened. */
  onDone: (summary: string) => void;
  /** Whether any of it, or anything inside it, is on a shared link. Deleting takes it off that link. */
  shared?: boolean;
}

const nameOf = (path: string) => path.split("/").at(-1) || "My files";

export function describe(entries: LibraryEntry[]) {
  return entries.length === 1
    ? `“${entries[0].name}”`
    : `${entries.length} items`;
}

/**
 * What happened, in a sentence. Nothing is ever overwritten, so an item arriving where its name
 * is taken gets a new one — and somebody looking for it under the old name needs to be told.
 */
export function summarize(edit: Edit, destination: string, items: EditedEntry[]) {
  if (edit.action === "delete")
    return `Moved ${describe(edit.entries)} to Trash.`;
  const done = `${edit.action === "copy" ? "Copied" : "Moved"} ${describe(edit.entries)} to ${nameOf(destination)}.`;
  const renamed = items.filter((item) => nameOf(item.from) !== nameOf(item.to));
  if (renamed.length === 0) return done;
  if (renamed.length === 1)
    return `${done} It’s called “${nameOf(renamed[0].to)}” there, because “${nameOf(renamed[0].from)}” was taken.`;
  return `${done} ${renamed.length} of them have new names there, because theirs were taken.`;
}

/**
 * Copying or moving files somewhere else in My files, renaming one, deleting them, or making a new
 * folder: one dialog for each.
 */
export default function EditDialog({ edit, from, onClose, onDone, shared = false }: Props) {
  const [element, setElement] = useState<HTMLDialogElement | null>(null);
  const [folder, setFolder] = useState(from);
  const [folders, setFolders] = useState<LibraryEntry[] | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [name, setName] = useState("");
  const [named, setNamed] = useState<Edit | null>(null);
  const [nameField, setNameField] = useState<HTMLInputElement | null>(null);
  const choosing = edit?.action === "copy" || edit?.action === "move";
  // Renaming and making a folder are both a name typed into one field.
  const naming = edit?.action === "rename" || edit?.action === "folder";

  // A rename starts from the name it has, and a new folder from one that's free. Set while
  // rendering rather than in an effect, so the field never shows the last one first and loses the
  // selection made below.
  if (edit !== named) {
    setNamed(edit);
    setName(edit?.name ?? edit?.entries[0]?.name ?? "");
  }

  // Every edit starts afresh, looking at the folder its files are in.
  useEffect(() => {
    if (!edit) return;
    setFolder(from);
    setError("");
  }, [edit, from]);

  useEffect(() => {
    if (edit) {
      if (!element?.open) element?.showModal();
    } else element?.close();
  }, [edit, element]);

  // As Finder does it: the name is ready to type over, leaving a file's extension alone.
  useEffect(() => {
    if (!edit || !naming || !nameField) return;
    const entry = edit.entries.at(0);
    const start = nameField.value;
    const dot = !entry || entry.isDirectory ? -1 : start.lastIndexOf(".");
    nameField.focus();
    nameField.setSelectionRange(0, dot > 0 ? dot : start.length);
  }, [edit, naming, nameField]);

  useEffect(() => {
    if (!choosing) return;
    const controller = new AbortController();
    setFolders(null);
    setError("");
    api<DirectoryListing>(`/files?${new URLSearchParams({ path: folder })}`, {
      signal: controller.signal,
    })
      .then((listing) => {
        if (!controller.signal.aborted)
          setFolders(listing.entries.filter((entry) => entry.isDirectory));
      })
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        setFolders([]);
        setError(
          failure instanceof Error
            ? failure.message
            : "Couldn’t open this folder.",
        );
      });
    return () => controller.abort();
  }, [choosing, folder]);

  // Walking away halfway through a change would leave nobody told how it ended.
  function cancel(event: SyntheticEvent) {
    if (busy) event.preventDefault();
  }

  async function submit() {
    if (!edit) return;
    setBusy(true);
    setError("");
    try {
      if (edit.action === "rename") {
        const renamed = await api<EditedEntry>("/files/rename", {
          method: "POST",
          body: JSON.stringify({ path: edit.entries[0].path, name }),
        });
        onDone(`Renamed “${edit.entries[0].name}” to “${nameOf(renamed.to)}”.`);
        return;
      }
      if (edit.action === "folder") {
        const made = await api<{ path: string }>("/files/folder", {
          method: "POST",
          body: JSON.stringify({ path: from, name }),
        });
        onDone(`Made a new folder, “${nameOf(made.path)}”.`);
        return;
      }
      const paths = edit.entries.map((entry) => entry.path);
      const result = await api<{ items?: EditedEntry[] }>(
        `/files/${edit.action}`,
        {
          method: "POST",
          body: JSON.stringify(
            edit.action === "delete" ? { paths } : { paths, destination: folder },
          ),
        },
      );
      onDone(summarize(edit, folder, result.items ?? []));
    } catch (failure) {
      setError(
        failure instanceof Error
          ? failure.message
          : "Uncloud couldn’t make that change.",
      );
    } finally {
      setBusy(false);
    }
  }

  // A folder can't be moved into itself, so the ones on the move can't be opened as somewhere to go.
  const moving = new Set(
    edit?.action === "move"
      ? edit.entries.filter((entry) => entry.isDirectory).map((entry) => entry.path)
      : [],
  );
  // Nothing to do where they all are already. Search finds things in folders under this one, and
  // those can come up to it.
  const alreadyThere =
    edit?.action === "move" &&
    edit.entries.every((entry) => entry.path.split("/").slice(0, -1).join("/") === folder);
  const one = edit?.entries.length === 1;
  const unnamed =
    naming &&
    (name.trim() === "" || (edit?.action === "rename" && name.trim() === edit.entries[0].name));
  const folderCount = edit?.entries.filter((entry) => entry.isDirectory).length ?? 0;

  return (
    <dialog
      ref={setElement}
      className="settings-dialog edit-dialog"
      onCancel={cancel}
      onClose={onClose}
      aria-labelledby="edit-title"
    >
      {edit && (
        <>
          <div className="dialog-header">
            <div>
              <h2 id="edit-title">
                {edit.action === "delete"
                  ? `Delete ${describe(edit.entries)}?`
                  : edit.action === "rename"
                    ? `Rename ${describe(edit.entries)}`
                    : edit.action === "folder"
                      ? `New folder in ${nameOf(from)}`
                      : `${edit.action === "copy" ? "Copy" : "Move"} ${describe(edit.entries)}`}
              </h2>
            </div>
            <button
              className="icon-button"
              aria-label="Close"
              onClick={onClose}
              disabled={busy}
            >
              <X size={20} />
            </button>
          </div>
          {edit.action === "delete" ? (
            <div className="edit-body">
              <p>
                {one
                  ? edit.entries[0].isDirectory
                    ? `“${edit.entries[0].name}” and everything in it will move to Trash.`
                    : `“${edit.entries[0].name}” will move to Trash.`
                  : folderCount > 0
                    ? `These ${edit.entries.length} items, including everything in the folders, will move to Trash.`
                    : `These ${edit.entries.length} files will move to Trash.`}{" "}
                You can restore {one ? "it" : "them"} for 30 days.
              </p>
              <p className="field-help">
                Also removed from your synced computers. Restoring puts {one ? "it" : "them"} back
                there too.
              </p>
              {shared && (
                <p className="field-help">
                  {one && !edit.entries[0].isDirectory
                    ? "It’s shared by link. Deleting it removes it from the link, which keeps working if it still shares anything else."
                    : "Deleted items are removed from their links, which keep working if they still share anything else."}{" "}
                  Restoring won’t share anything again.
                </p>
              )}
            </div>
          ) : naming ? (
            <div className="edit-body">
              <label className="rename-label" htmlFor="rename-name">
                {edit.action === "rename" ? "New name" : "Name"}
              </label>
              <input
                id="rename-name"
                ref={setNameField}
                className="path-input"
                value={name}
                onChange={(event) => setName(event.target.value)}
                onKeyDown={(event) => {
                  if (event.key === "Enter" && !unnamed && !busy) {
                    event.preventDefault();
                    void submit();
                  }
                }}
                disabled={busy}
                autoComplete="off"
                spellCheck={false}
              />
            </div>
          ) : (
            <div className="edit-body">
              <p className="field-help">
                {edit.action === "copy"
                  ? "Choose the folder to put the copies in."
                  : `Choose the folder to move ${one ? "it" : "them"} to.`}
              </p>
              <nav aria-label="Destination folder" className="breadcrumbs">
                <button
                  aria-current={folder === "" ? "location" : undefined}
                  onClick={() => setFolder("")}
                >
                  My files
                </button>
                {folder
                  .split("/")
                  .filter(Boolean)
                  .map((part, index, parts) => (
                    <span key={index}>
                      <ChevronRight size={14} />
                      <button
                        aria-current={
                          index === parts.length - 1 ? "location" : undefined
                        }
                        onClick={() =>
                          setFolder(parts.slice(0, index + 1).join("/"))
                        }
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
                  <li className="folder-list-note">No folders in here.</li>
                ) : (
                  folders.map((entry) => (
                    <li key={entry.path}>
                      <button
                        className="folder-choice"
                        disabled={moving.has(entry.path) || busy}
                        title={
                          moving.has(entry.path)
                            ? "A folder can’t be moved into itself."
                            : undefined
                        }
                        onClick={() => setFolder(entry.path)}
                      >
                        <Folder
                          size={18}
                          strokeWidth={1.6}
                          fill="currentColor"
                          fillOpacity={0.14}
                        />
                        <span>{entry.name}</span>
                        <ChevronRight size={15} />
                      </button>
                    </li>
                  ))
                )}
              </ul>
              {alreadyThere && (
                <p className="field-help">
                  {one ? "It’s" : "They’re"} already in this folder. Choose
                  another one.
                </p>
              )}
            </div>
          )}
          {error && (
            <p className="error-message" role="alert">
              {error}
            </p>
          )}
          <div className="edit-actions">
            <button
              className="button secondary"
              onClick={onClose}
              disabled={busy}
            >
              Cancel
            </button>
            <button
              className={`button ${edit.action === "delete" ? "danger" : "primary"}`}
              onClick={() => void submit()}
              disabled={
                busy || alreadyThere || unnamed || (choosing && folders === null)
              }
            >
              {busy && <RefreshCw className="spin" size={15} />}
              {edit.action === "delete"
                ? busy
                  ? "Deleting…"
                  : "Delete"
                : edit.action === "rename"
                  ? busy
                    ? "Renaming…"
                    : "Rename"
                  : edit.action === "folder"
                    ? busy
                      ? "Making…"
                      : "Make folder"
                    : edit.action === "copy"
                      ? busy
                        ? "Copying…"
                        : "Copy here"
                      : busy
                        ? "Moving…"
                        : "Move here"}
            </button>
          </div>
        </>
      )}
    </dialog>
  );
}
