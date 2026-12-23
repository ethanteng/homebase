import { useEffect, useState } from "react";
import type { SyntheticEvent } from "react";
import { ChevronRight, Folder, HardDrive, RefreshCw, Users, X } from "lucide-react";
import { api, formatSize } from "./api";
import type {
  DirectoryListing,
  EditAction,
  EditedEntry,
  FileMove,
  LibraryEntry,
} from "./api";
import { onComputers } from "./moves";
import { isShared } from "./notesApi";
import { crumbsOf, isOnDrive, mayTake } from "./sharedFiles";
import { Whose } from "./Whose";

export interface Edit {
  action: EditAction;
  entries: LibraryEntry[];
  /** The name a new folder starts with, ready to type over. */
  name?: string;
  /** What is removed from somebody's computers by moving to this folder on the added drive, which is all that's left to ask about. */
  leaving?: { entries: LibraryEntry[]; to: string };
}

interface Props {
  /** What is being done, and to what. Null while nothing is. */
  edit: Edit | null;
  /** The folder on screen, which is where choosing somewhere for the entries starts. */
  from: string;
  onClose: () => void;
  /** Called once the change is made, with a sentence saying what happened. */
  onDone: (summary: string) => void;
  /** What the added drive's folder is called, if there is one. */
  drive?: string | null;
  /** How much of it there is, for asking before it's moved off anybody's computers. */
  sizeOf?: (entry: LibraryEntry) => number | null;
  /** Called instead of onDone once a move to the other drive has begun, which takes as long as there's a lot of it. */
  onMoving?: (move: FileMove) => void;
  /** Whether any of it, or anything inside it, is shared by link or with people here. Deleting ends that. */
  shared?: boolean;
}

const nameOf = (path: string) => path.split("/").at(-1) || "My files";
/** Where the folders people here share are chosen from, among the folders in My files. Nothing goes into it itself. */
const SHARED = ".shared";

export function describe(entries: LibraryEntry[]) {
  return entries.length === 1
    ? `“${entries[0].name}”`
    : `${entries.length} items`;
}

/** Whose Trash it goes to: your own, or that of whoever shares it. */
function trashOf(entries: LibraryEntry[]) {
  const owner = entries[0]?.owner;
  if (entries.every((entry) => entry.owner?.id === owner?.id)) return owner ? `${owner.name}’s Trash` : "Trash";
  return "their owners’ Trash";
}

/**
 * What happened, in a sentence. Nothing is ever overwritten, so an item arriving where its name
 * is taken gets a new one — and somebody looking for it under the old name needs to be told.
 */
export function summarize(edit: Edit, destination: string, items: EditedEntry[]) {
  if (edit.action === "delete")
    return `Moved ${describe(edit.entries)} to ${trashOf(edit.entries)}.`;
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
export default function EditDialog({ edit, from, onClose, onDone, onMoving, drive: knownDrive = null, sizeOf, shared = false }: Props) {
  const [element, setElement] = useState<HTMLDialogElement | null>(null);
  const [folder, setFolder] = useState(from);
  const [folders, setFolders] = useState<LibraryEntry[] | null>(null);
  // Whose the folder that's open is, when it's somebody else's, and whether there's anybody's to choose one of.
  const [owner, setOwner] = useState<LibraryEntry["owner"]>(null);
  const [others, setOthers] = useState(false);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [name, setName] = useState("");
  const [named, setNamed] = useState<Edit | null>(null);
  // What would be removed from this person's computers, once they've been asked whether to.
  const [leaves, setLeaves] = useState<Edit["leaving"] | null>(null);
  // What the added drive's folder is called, which the page may not know yet and the folders to choose from say.
  const [listedDrive, setListedDrive] = useState<string | null>(null);
  const drive = knownDrive ?? listedDrive;
  const [nameField, setNameField] = useState<HTMLInputElement | null>(null);
  const choosing = (edit?.action === "copy" || edit?.action === "move") && !leaves;
  // Renaming and making a folder are both a name typed into one field.
  const naming = edit?.action === "rename" || edit?.action === "folder";

  // A rename starts from the name it has, and a new folder from one that's free. Set while
  // rendering rather than in an effect, so the field never shows the last one first and loses the
  // selection made below.
  if (edit !== named) {
    setNamed(edit);
    setName(edit?.name ?? edit?.entries[0]?.name ?? "");
    setLeaves(edit?.leaving ?? null);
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
    setOwner(null);
    setError("");
    // Only folders that something can be put in.
    const within = (entries: LibraryEntry[]) => entries.filter((entry) => entry.isDirectory && mayTake(entry) && entry.driveConnected !== false);
    const shared = () =>
      api<Pick<DirectoryListing, "entries">>("/files/shared", { signal: controller.signal }).then((listing) => within(listing.entries));
    if (folder === "")
      shared()
        .then((theirs) => !controller.signal.aborted && setOthers(theirs.length > 0))
        // One's own folders are still there to choose.
        .catch(() => {});
    (folder === SHARED
      ? shared()
      : api<DirectoryListing>(`/files?${new URLSearchParams({ path: folder })}`, { signal: controller.signal }).then((listing) => {
          if (controller.signal.aborted) return [];
          setOwner(listing.owner ?? null);
          if (listing.drive) setListedDrive(listing.drive);
          return within(listing.entries);
        })
    )
      .then((found) => {
        if (!controller.signal.aborted) setFolders(found);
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
      const destination = leaves?.to ?? folder;
      if (edit.action === "move" && !leaves && isOnDrive(destination, drive)) {
        const entries = await onComputers(edit.entries, drive);
        if (entries.length > 0) {
          setLeaves({ entries, to: destination });
          return;
        }
      }
      const result = await api<{ items?: EditedEntry[]; moving?: FileMove }>(
        `/files/${edit.action}`,
        {
          method: "POST",
          body: JSON.stringify(
            edit.action === "delete" ? { paths } : { paths, destination, ...(edit.action === "move" && drive && onMoving && { background: true }) },
          ),
        },
      );
      if (result.moving && onMoving) onMoving(result.moving);
      else onDone(summarize(edit, destination, result.items ?? []));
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
  const theirs = edit?.entries.some((entry) => entry.owner) ?? false;
  // What's on the added drive is on nobody's computers.
  const synced = edit?.entries.some((entry) => !isOnDrive(entry.path, drive)) ?? false;
  const sizes = leaves && edit ? edit.entries.map((entry) => sizeOf?.(entry) ?? null) : [];
  const size = sizes.length > 0 && sizes.every((one) => one !== null) ? sizes.reduce<number>((sum, one) => sum + one!, 0) : null;
  // From one person's files to another's, what's moved is copied, and whoever had it has the original in Trash.
  const leaving = edit?.action === "move" && folder !== SHARED ? edit.entries.filter((entry) => entry.owner?.id !== owner?.id) : [];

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
                {leaves
                  ? `Move to ${nameOf(leaves.to)}?`
                  : edit.action === "delete"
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
          {leaves ? (
            <div className="edit-body">
              <p>
                {leaves.entries.length === 1 ? describe(leaves.entries) : `These ${leaves.entries.length} items`} will be removed from your synced computers. You can still open{" "}
                {leaves.entries.length === 1 ? "it" : "them"} on the web and your iPhone.
              </p>
            </div>
          ) : edit.action === "delete" ? (
            <div className="edit-body">
              <p>
                {one
                  ? edit.entries[0].isDirectory
                    ? `“${edit.entries[0].name}” and everything in it will move to ${trashOf(edit.entries)}.`
                    : `“${edit.entries[0].name}” will move to ${trashOf(edit.entries)}.`
                  : folderCount > 0
                    ? `These ${edit.entries.length} items, including everything in the folders, will move to ${trashOf(edit.entries)}.`
                    : `These ${edit.entries.length} files will move to ${trashOf(edit.entries)}.`}{" "}
                {theirs ? `Only its owner can restore ${one ? "it" : "them"}.` : `You can restore ${one ? "it" : "them"} for 30 days.`}
              </p>
              {!theirs && synced && (
                <p className="field-help">
                  Also removed from your synced computers. Restoring puts {one ? "it" : "them"} back
                  there too.
                </p>
              )}
              {shared && (
                <p className="field-help">
                  Deleting {one && !edit.entries[0].isDirectory ? "it" : "what’s shared"} stops sharing it. Restoring won’t share it again.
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
                {(folder === SHARED || isShared(folder)) && (
                  <span>
                    <ChevronRight size={14} />
                    <button aria-current={folder === SHARED ? "location" : undefined} onClick={() => setFolder(SHARED)}>
                      Shared with me
                    </button>
                  </span>
                )}
                {folder !== SHARED &&
                  crumbsOf(folder).map((crumb) => (
                    <span key={crumb.path}>
                      <ChevronRight size={14} />
                      <button
                        aria-current={crumb.path === folder ? "location" : undefined}
                        onClick={() => setFolder(crumb.path)}
                      >
                        {crumb.name}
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
                ) : folders.length === 0 && !(others && folder === "") ? (
                  <li className="folder-list-note">No folders in here.</li>
                ) : (
                  <>
                    {others && folder === "" && (
                      <li>
                        <button className="folder-choice" disabled={busy} onClick={() => setFolder(SHARED)}>
                          <Users size={18} strokeWidth={1.6} />
                          <span>Shared with me</span>
                          <ChevronRight size={15} />
                        </button>
                      </li>
                    )}
                    {folders.map((entry) => (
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
                          {entry.driveConnected != null ? (
                            <HardDrive size={18} strokeWidth={1.6} />
                          ) : (
                            <Folder
                              size={18}
                              strokeWidth={1.6}
                              fill="currentColor"
                              fillOpacity={0.14}
                            />
                          )}
                          <span>{entry.name}</span>
                          {folder === SHARED && entry.owner && <Whose owner={entry.owner} />}
                          <ChevronRight size={15} />
                        </button>
                      </li>
                    ))}
                  </>
                )}
              </ul>
              {leaving.length > 0 && (
                <p className="field-help">
                  {leaving.length === 1 ? "The original goes" : "The originals go"} to {leaving.some((entry) => entry.owner) ? trashOf(leaving) : "your Trash"}.
                </p>
              )}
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
                busy || (alreadyThere && !leaves) || unnamed || (choosing && (folders === null || folder === SHARED))
              }
            >
              {busy && <RefreshCw className="spin" size={15} />}
              {leaves
                ? busy
                  ? "Moving…"
                  : size !== null
                    ? `Move ${formatSize(size)}`
                    : "Move"
                : edit.action === "delete"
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
