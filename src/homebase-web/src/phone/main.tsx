import { StrictMode, useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import { flushSync } from "react-dom";
import type { EditorView } from "prosemirror-view";
import "prosemirror-view/style/prosemirror.css";
import "prosemirror-tables/style/tables.css";
import "prosemirror-gapcursor/style/gapcursor.css";
import "../styles.css";
import "./phone.css";
import { loadPage, ownApi } from "../api";
import { isShared } from "../notesApi";
import { ownNotes } from "../pages/hosts";
import { PageEditor, useSitting } from "../pages/PageEditor";
import { newNote, openPage, watchMoves } from "../pages/sitting";
import type { PageHost, Sitting } from "../pages/sitting";
import { isPage } from "../pages/urls";
import type { Picking } from "../pages/views";
import { filePages } from "../sharedFiles";
import { unsavedWork } from "../unsaved";
import { linkTo, reported, setWhen, TOOLS } from "./editor";
import { keepDrafts, keyOf, resumeDrafts, withKey } from "./keeping";

/**
 * The page editor as the iPhone app carries it (docs/notes.md, The iPhone app): one note at a time, with the app's
 * own bars and day picker around it. The app answers everything this asks for, as its own session, and is told what
 * it needs to draw by. How a note is read, saved and kept from being lost is the web app's, all of it.
 */

interface App {
  postMessage: (said: string) => void;
}
declare global {
  interface Window {
    webkit?: { messageHandlers?: { note?: App } };
    phone: typeof phone;
  }
}

const tell = (said: object) => window.webkit?.messageHandlers?.note?.postMessage(JSON.stringify(said));

// ───────────────────────────── The host ─────────────────────────────

/** Pictures and files the app holds, which it sends itself: this has only their names, and something to show meanwhile. */
const held = new WeakMap<File, { token: Promise<string>; preview: string | null }>();

/** Gives the app something that was pasted here, since a web view doesn't hand over a file it sends. */
async function give(picture: File): Promise<string> {
  const address = await new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result as string);
    reader.onerror = () => reject(reader.error ?? new Error());
    reader.readAsDataURL(picture);
  });
  const response = await fetch(`/picked?${new URLSearchParams({ name: picture.name })}`, { method: "POST", body: address.slice(address.indexOf(",") + 1) });
  return ((await response.json()) as { token: string }).token;
}

/** Releases even a file that was being staged when it was discarded. Native release is idempotent. */
function discard(file: File) {
  const entry = held.get(file);
  if (!entry) return;
  held.delete(file);
  void entry.token.then((token) => tell({ kind: "releasePicked", token }), () => {});
}

/** Has the app send one to the host, to be kept beside a note. */
async function send(as: "pictures" | "files", path: string, file: File, id: string, signal: AbortSignal) {
  let entry = held.get(file);
  if (!entry) {
    entry = { token: give(file), preview: null };
    held.set(file, entry);
  }
  let token: string;
  try {
    token = await entry.token;
  } catch (error) {
    if (held.get(file) === entry) held.delete(file);
    throw error;
  }
  signal.throwIfAborted();
  const query = new URLSearchParams({ path, name: file.name, uploadId: id });
  const result = await ownApi<{ src: string; size: number }>(`/notes/${as}?${query}`, { method: "POST", signal, headers: { "X-Picked": token } });
  discard(file);
  return result;
}

const host: PageHost = {
  ...ownNotes,
  kept: (path) => loadPage(`/kept?${new URLSearchParams({ path })}`),
  signedOut: () => tell({ kind: "signedOut" }),
  notes: {
    ...ownNotes.notes!,
    addPicture: async (path, picture, id, signal) => (await send("pictures", path, picture, id, signal)).src,
    addFile: (path, file, id, signal) => send("files", path, file, id, signal),
    discard,
    preview: async (picture) => held.get(picture)?.preview ?? null,
  },
};

/**
 * Pages somebody shares among files, not in Notes, which a link in a note can lead to. They're only to read here, as
 * files are in the app. One can have the address that another has in Notes, so these are told apart from those.
 */
const amongFiles: PageHost = {
  ...filePages(true),
  id: "files",
  kept: host.kept,
  signedOut: host.signedOut,
  save: undefined,
  saveCopy: undefined,
  notes: undefined,
};

// ───────────────────────────── What's on the screen ─────────────────────────────

interface Shown {
  sitting: Sitting;
  fresh: boolean;
  /** Which of the app's screens it's on, so that what's said of it is never taken to be of the one after. */
  screen: string;
}

let show: (shown: Shown | null) => void = () => undefined;
let shown: Shown | null = null;
let editor: EditorView | null = null;
let picking: Picking | null = null;
let last = "";

function Note({ sitting, fresh, screen }: Shown) {
  useSitting(sitting);
  useEffect(() => sitting.attach(), [sitting]);
  // The app draws its bars by this, so it's told only when something in it is different.
  useEffect(() => {
    const said = { kind: "state", screen, key: keyOf(sitting), ...reported(sitting) };
    const text = JSON.stringify(said);
    if (text === last) return;
    last = text;
    tell(said);
  });
  if (sitting.failure !== null) return null;
  const files = sitting.host.id === amongFiles.id;
  return (
    <PageEditor
      sitting={sitting}
      focus={fresh}
      onOpen={() => undefined}
      around={{
        onEditor: (now) => (editor = now),
        onPickDay: (line) => {
          picking = line;
          tell({ kind: "pickDay", ...line.when });
        },
        onFollow: (target, href) => {
          const page = sitting.path ?? "";
          // What's beside somebody else's note isn't in My files, so the app is told what to ask for, if anything.
          const theirs = target.kind === "path" && isShared(page) && !isPage(target.path);
          tell({
            kind: "follow",
            target: target.kind === "path" && !theirs ? { ...target, kind: files ? "page" : "path" } : target,
            ...(theirs && { theirs, from: sitting.host.file(page, href, target.path) }),
          });
        },
        onLead: ({ place, path, url }) => {
          const among = place === "page" || (place === "here" && files);
          // One's own opens as a note does, wherever it is.
          const kind = place === "file" || place === "folder" ? place : among && isShared(path) ? "page" : "path";
          tell({ kind: "follow", target: place === "web" ? { kind: "web", href: url } : { kind, path } });
        },
      }}
    />
  );
}

function Phone() {
  const [now, setNow] = useState<Shown | null>(null);
  useEffect(() => {
    show = setNow;
    tell({ kind: "ready" });
  }, []);
  return now && <Note key={now.sitting.path ?? "new"} {...now} />;
}

const put = (next: Shown | null) => {
  last = "";
  picking = null;
  shown = next;
  flushSync(() => show(next));
};

// ───────────────────────────── What the app asks for ─────────────────────────────

const phone = {
  /** Who's signed in, before anything else; and what they'd typed that wasn't saved when the app was last open. */
  signedIn(account: string, drafts: { key: string; draft: string }[]) {
    unsavedWork.signedInAs(account);
    resumeDrafts(host, drafts);
    return true;
  },
  /** @param files Whether it's a page that's shared among files, and not in Notes. */
  open(path: string, screen: string, files = false) {
    const sitting = openPage(files ? amongFiles : host, path);
    put({ sitting, fresh: false, screen });
    void sitting.open();
  },
  /** Shows a page by its key: one that's been gone back to while it's still open here. Says whether it is. */
  show(key: string, screen: string): boolean {
    const sitting = withKey(key);
    if (sitting) put({ sitting, fresh: false, screen });
    return sitting !== null;
  },
  create: (notebook: string | null, screen: string) => put({ sitting: newNote(host, notebook), fresh: true, screen }),
  /** The note is left. It goes on being saved, and is named for its title once it has been. */
  leave: () => put(null),
  again: () => void shown?.sitting.open(),
  edit: () => shown?.sitting.edit(),
  run(name: string) {
    const tool = TOOLS[name];
    if (!editor || !tool) return;
    tool.run(editor.state, editor.dispatch, editor);
    editor.focus();
  },
  link(address: string | null): boolean {
    const done = !!editor && linkTo(address)(editor.state, editor.dispatch);
    editor?.focus();
    return done;
  },
  when(day: string | null, time: string | null, repeat: string | null, turn: string | null) {
    const line = picking;
    const at = line?.at();
    picking = null;
    if (editor && line && at !== undefined) setWhen(at, line.when, { day, time, repeat, turn })(editor.state, editor.dispatch);
  },
  /** Whether a note that's open is a favorite, which the app has told the host. */
  favorite: (path: string, favorite: boolean) => {
    if (shown?.sitting.path === path) shown.sitting.mark(favorite);
  },
  /**
   * Adds pictures and files the app holds to the note on a screen, where the cursor is. Says whether it did: it can't while the
   * note is still being read, or once another screen's is shown.
   */
  add(screen: string, added: { token: string; name: string; type: string; size: number; preview: string | null }[]) {
    if (!editor || shown?.screen !== screen) return false;
    const { editing, locked, holdsPictures } = shown.sitting;
    if (!editing || locked || !holdsPictures) return false;
    const files = added.map(({ token, name, type, size, preview }) => {
      const file = new File([], name, { type });
      // How long it may take to send goes by how large it is.
      Object.defineProperty(file, "size", { value: size });
      held.set(file, { token: Promise.resolve(token), preview });
      return file;
    });
    shown.sitting.add(files, editor.state.selection.to);
    return true;
  },
  /** Saves the note, names it and lets go of it, for moving it or sharing it. Where it is then, or null when it can't be saved. */
  end: (key?: string) => (key === undefined ? shown?.sitting : withKey(key))?.end() ?? null,
  /** Lets go of a note that's been deleted. */
  abandon(key: string) {
    const sitting = withKey(key);
    if (!sitting) return;
    sitting.abandon();
    if (shown?.sitting === sitting) put(null);
  },
  flushDrafts() {
    flushDrafts();
    tell({ kind: "flushed" });
  },
  /** Saves everything that isn't, and says whether it could in this long. */
  settle: (most: number) => unsavedWork.settle(most),
  /** Saves everything, names it and lets go of it, with no note open, for renaming a notebook they're in. Says whether it could. */
  finish: () => unsavedWork.finish(),
};
window.phone = phone;
// A box in a note isn't somewhere to type, but WebKit takes pressing one for pressing the page around it, which would
// bring up the keyboard. It's still ticked: that's the click that comes after.
document.addEventListener(
  "mousedown",
  (event) => {
    if (event.target instanceof HTMLInputElement && event.target.type === "checkbox") event.preventDefault();
  },
  true,
);

const flushDrafts = keepDrafts(tell);
watchMoves((from, to) => tell({ kind: "moved", from, to }));
window.addEventListener("error", (event) => tell({ kind: "broken", said: String(event.message) }));

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <Phone />
  </StrictMode>,
);
