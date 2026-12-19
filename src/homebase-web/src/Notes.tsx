import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import type { ReactNode } from "react";
import { flushSync } from "react-dom";
import {
  ArrowLeft,
  ChevronDown,
  Download,
  CircleMinus,
  Ellipsis,
  Files,
  FolderInput,
  Link2,
  LoaderCircle,
  Notebook as NotebookIcon,
  NotebookPen,
  PanelLeftClose,
  PanelLeftOpen,
  Pencil,
  Plus,
  Search,
  SquarePen,
  Star,
  Trash2,
  UsersRound,
  X,
} from "lucide-react";
import { downloadUrl, ProblemError, SignedOutError } from "./api";
import type { AppOnNote } from "./appsApi";
import { ByApp, changeOnNote, seenChange, undoChange } from "./ByApp";
import { ownComments } from "./comments";
import type { CommentHost } from "./comments";
import { Commented } from "./CommentsPanel";
import { AppMark } from "./ConnectedApps";
import Menu, { MenuItem } from "./Menu";
import { changedWords, noteWords, UNTITLED } from "./noteWords";
import NameIt from "./NameIt";
import Notice from "./Notice";
import {
  deleteNote, favoriteNote, isShared, leaveShared, listNotebooks, listNotes, makeNotebook, moveNote, renameNotebook, sawShared,
  sharedNoteComments, sharedNoteDownloadUrl,
} from "./notesApi";
import type { Note, Notebook, NotebookList, Owner } from "./notesApi";
import { ownNotes } from "./pages/hosts";
import { PageEditor, useSitting } from "./pages/PageEditor";
import { newNote, openPage, openSittings, watchMoves, watchSittings } from "./pages/sitting";
import type { Sitting } from "./pages/sitting";
import ShareWith from "./ShareWith";
import type { Shareable } from "./ShareWith";
import Sheet from "./Sheet";
import { NewMark, Whose } from "./Whose";

/** How often the list is read again, and how soon while the host is still reading notes into it. */
const AGAIN = 30_000;
const SOON = 1500;
/** As many notes as the host lists at once, and as it does unless it's asked for more. */
const MOST = 500;
const PAGE = 200;

/** Where somebody was in Notes, for coming back to it from another page. Only for as long as the window's open. */
const place: { user: string | null; notebook: string | null; favorites: boolean; shared: boolean; path: string | null } = {
  user: null, notebook: null, favorites: false, shared: false, path: null,
};
watchMoves((from, to) => {
  if (place.path === from) place.path = to;
});

/** Whether the list is put away, for the note to have its room, as this browser was last left. */
const LIST = "uncloud.notes.list";
const awayBefore = () => {
  try {
    return window.localStorage.getItem(LIST) === "away";
  } catch {
    return false;
  }
};

/** A character in the line at the top of the note, which stays on that line even as its paragraph reflows. */
function readingLine(area: HTMLElement): Range | null {
  const frame = area.getBoundingClientRect();
  const range = document.createRange();
  for (const block of area.querySelectorAll(".page-content :is(p, h1, h2, h3, pre)")) {
    const box = block.getBoundingClientRect();
    if (box.top > frame.top || box.bottom <= frame.top || box.right <= frame.left || box.left >= frame.right) continue;
    const words = document.createTreeWalker(block, NodeFilter.SHOW_TEXT);
    for (let text = words.nextNode() as Text | null; text; text = words.nextNode() as Text | null) {
      const at = (offset: number) => {
        range.setStart(text, offset);
        range.setEnd(text, offset + 1);
        return range.getBoundingClientRect();
      };
      // Find the first character whose line reaches the viewport, without measuring every letter.
      let first = 0;
      let last = text.length;
      while (first < last) {
        const middle = Math.floor((first + last) / 2);
        if (at(middle).bottom <= frame.top) first = middle + 1;
        else last = middle;
      }
      if (first < text.length && at(first).height > 0) return range;
    }
  }
  return null;
}

/** Does what gives the open note another width, with the line at the top of it left where it is for whoever's reading. */
function inPlace(change: () => void) {
  const area = document.querySelector<HTMLElement>(".notes-open .page-scroll");
  if (!area || area.scrollTop === 0) {
    flushSync(change);
    return;
  }
  const top = area.getBoundingClientRect().top;
  // Fall back to the nearest block when there is a picture, empty line or other non-text content at the top.
  let line: { element: Element | Range; from: number } | null = null;
  const text = readingLine(area);
  if (text) line = { element: text, from: text.getBoundingClientRect().top - top };
  else {
    for (const element of area.querySelectorAll(".page-content > :not(.page-table), .page-content li, .page-content tr")) {
      const from = element.getBoundingClientRect().top - top;
      if (!line || Math.abs(from) < Math.abs(line.from)) line = { element, from };
    }
  }
  flushSync(change);
  if (line) area.scrollTop += line.element.getBoundingClientRect().top - area.getBoundingClientRect().top - line.from;
}

/** Whether there's room for a note beside the list. Without it, one opens in its place. */
const wide = () => window.matchMedia?.("(min-width: 821px)").matches ?? true;

const FROM = { notes: "Notebooks", evernote: "Evernote", notion: "Notion" } as const;
/** Notebooks under where they're from, in the order the host has them. */
function grouped(notebooks: Notebook[]) {
  return (["notes", "evernote", "notion"] as const)
    .map((from) => ({ from, name: FROM[from], notebooks: notebooks.filter((one) => one.from === from) }))
    .filter((group) => group.notebooks.length > 0);
}

/** Beside a note nobody can comment on there, which is as one with no comments. */
const noComments: CommentHost = { ...ownComments, list: () => Promise.resolve({ comments: [] }) };

const nameOf = (path: string) => path.slice(path.lastIndexOf("/") + 1);
/**
 * The notebook a note is in, by where it is: the folder at the top it's under, or null for one in none. One that's shared
 * by itself is in none that can be told from its address.
 */
function bookOf(path: string): string | null {
  if (isShared(path) && path.split("/").length < 3) return null;
  const folders = path.split("/").slice(0, -1);
  return folders.length > 1 ? folders.slice(0, 2).join("/") : /^notes$/i.test(folders[0] ?? "") ? null : (folders[0] ?? null);
}
/** The last changed first, as the host lists them. */
const inOrder = (notes: Note[]) => [...notes].sort((a, b) => Date.parse(b.changed) - Date.parse(a.changed));

const CANT = "Your latest changes to this note aren’t saved yet. Try again in a moment.";

/**
 * Notes (docs/notes.md, The web app): the list of them on the left, with its heading a menu of notebooks,
 * and the one open on the right, which saves itself as it's typed. On a narrow window, one or the other.
 */
export default function Notes({
  userId,
  onSignedOut,
  opening = null,
  onOpened,
  onAdd,
  onShowFile,
  isAdmin,
  onShowLinks,
  onOpenSettings,
  onChanged,
  newShared,
  onSawShared,
  revision,
  status,
}: {
  userId: string;
  onSignedOut: () => void;
  /** A note to open, from a to-do that's in it. */
  opening?: string | null;
  onOpened?: () => void;
  /** Adds notes from Evernote or Notion. */
  onAdd: (from: "evernote" | "notion") => void;
  /** Shows a note's file in My files. */
  onShowFile: (path: string) => void;
  isAdmin: boolean;
  onShowLinks: () => void;
  onOpenSettings?: () => void;
  /** After something that changes how much room is left. */
  onChanged: () => void;
  /** How many notes and notebooks have been shared since they last looked, and what to do once they've looked at one. */
  newShared: number;
  onSawShared: () => void;
  /** Goes up when files have arrived from somewhere else, such as an import. */
  revision: number;
  /** What's on its way in, said above the list. */
  status?: ReactNode;
}) {
  if (place.user !== userId) Object.assign(place, { user: userId, notebook: null, favorites: false, shared: false, path: null });
  const host = useMemo(() => ({ ...ownNotes, signedOut: onSignedOut }), [onSignedOut]);
  const [notebooks, setNotebooks] = useState<NotebookList | null>(null);
  const [notebook, setNotebook] = useState<string | null>(place.notebook);
  const [favorites, setFavorites] = useState(place.favorites);
  const [onlyShared, setOnlyShared] = useState(place.shared);
  const [notes, setNotes] = useState<Note[] | null>(null);
  const [cursor, setCursor] = useState<{ list: string; next: string | null } | null>(null);
  const [unread, setUnread] = useState(0);
  const [loadingMore, setLoadingMore] = useState(false);
  const [query, setQuery] = useState("");
  const [term, setTerm] = useState("");
  const which = JSON.stringify([notebook, favorites, onlyShared, term]);
  const next = cursor?.list === which && query.trim() === term ? cursor.next : null;
  const paging = useRef<AbortController | null>(null);
  const [refresh, setRefresh] = useState(0);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [open, setOpen] = useState<Sitting | null>(null);
  // On a narrow window, the note open rather than the list.
  const [reading, setReading] = useState(false);
  const [away, setAway] = useState(awayBefore);
  const [dialog, setDialog] = useState<"notebook" | "rename" | "move" | "delete" | null>(null);
  const [sharing, setSharing] = useState<Shareable | null>(null);
  const [busy, setBusy] = useState(false);
  // A list asked for before something was changed here doesn't have it, so it isn't shown.
  const changes = useRef(0);
  const renaming = useRef(false);
  const shownBooks = useRef(notebooks);
  shownBooks.current = notebooks;
  const opened = useRef(open);
  opened.current = open;
  const shown = useRef({ notes, cursor });
  shown.current = { notes, cursor };
  useSitting(open);
  const dismiss = useCallback(() => setNotice(""), []);

  const failed = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    },
    [onSignedOut],
  );
  const again = useCallback(() => setRefresh((value) => value + 1), []);

  // ───────────────────────────── The list ─────────────────────────────

  useEffect(() => {
    const timer = window.setTimeout(() => setTerm(query.trim()), query.trim() ? 250 : 0);
    return () => window.clearTimeout(timer);
  }, [query]);

  // Another notebook or another search is another list. The same one read again takes the place of itself.
  const listed = useRef("");
  const stopMore = useCallback(() => {
    if (!paging.current) return;
    paging.current.abort();
    paging.current = null;
    setLoadingMore(false);
  }, []);
  useEffect(() => {
    setLoadingMore(false);
    return () => {
      paging.current?.abort();
      paging.current = null;
    };
  }, [which]);
  useEffect(() => {
    const controller = new AbortController();
    const asked = changes.current;
    const same = listed.current === which;
    const limit = same ? Math.min(MOST, Math.max(PAGE, shown.current.notes?.length ?? 0)) : PAGE;
    let soon = 0;
    Promise.all([
      listNotes({ notebook, favorites, shared: onlyShared, q: term, limit }, controller.signal),
      listNotebooks(controller.signal),
    ])
      .then(([page, books]) => {
        if (controller.signal.aborted) return;
        if (asked !== changes.current) return again();
        stopMore();
        listed.current = which;
        const last = page.notes.at(-1);
        const here = new Set(page.notes.map((note) => note.path));
        // Further down than was asked for again: still there, as far as anybody knows.
        const below =
          same && page.next !== null && last
            ? (shown.current.notes ?? []).filter((note) => !here.has(note.path) && Date.parse(note.changed) < Date.parse(last.changed))
            : [];
        setNotes([...page.notes, ...below]);
        setCursor({ list: which, next: below.length > 0 ? shown.current.cursor?.next ?? null : page.next });
        setUnread(page.reading);
        setNotebooks(books);
        setError("");
        if (page.reading > 0) soon = window.setTimeout(again, SOON);
      })
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        // A notebook that's been renamed or deleted since, unless it's here that it's being renamed.
        if (notebook !== null && failure instanceof ProblemError && failure.status === 404) {
          if (renaming.current || asked !== changes.current) again();
          else setNotebook(null);
        }
        // What's listed stays while the host is out of reach for a moment.
        else if (!same || failure instanceof SignedOutError) {
          setNotes(null);
          failed(failure);
        }
      });
    return () => {
      controller.abort();
      window.clearTimeout(soon);
    };
  }, [which, notebook, favorites, onlyShared, term, refresh, revision, again, failed, stopMore]);

  useEffect(() => {
    const look = () => {
      if (!document.hidden) again();
    };
    const timer = window.setInterval(look, AGAIN);
    window.addEventListener("focus", look);
    return () => {
      window.clearInterval(timer);
      window.removeEventListener("focus", look);
    };
  }, [again]);

  async function more() {
    if (next === null || paging.current) return;
    const request = new AbortController();
    const asked = changes.current;
    paging.current = request;
    setLoadingMore(true);
    try {
      const page = await listNotes({ notebook, favorites, shared: onlyShared, q: term, before: next }, request.signal);
      if (request.signal.aborted || asked !== changes.current || shown.current.cursor !== cursor) return;
      setNotes((before) => {
        const here = new Set((before ?? []).map((note) => note.path));
        return [...(before ?? []), ...page.notes.filter((note) => !here.has(note.path))];
      });
      setCursor({ list: which, next: page.next });
    } catch (failure) {
      if (!request.signal.aborted && asked === changes.current) failed(failure);
    } finally {
      if (paging.current === request) {
        paging.current = null;
        setLoadingMore(false);
      }
    }
  }

  // The rest of a long list comes by itself as its end is scrolled to, whether it's the list or the page that scrolls.
  const [foot, setFoot] = useState<HTMLButtonElement | null>(null);
  const getMore = useRef(more);
  getMore.current = more;
  useEffect(() => {
    if (!foot || typeof IntersectionObserver === "undefined") return;
    const seen = new IntersectionObserver((entries) => entries.some((entry) => entry.isIntersecting) && void getMore.current(), {
      root: foot.parentElement && getComputedStyle(foot.parentElement).overflowY !== "visible" ? foot.parentElement : null,
      rootMargin: "0px 0px 600px 0px",
    });
    seen.observe(foot);
    return () => seen.disconnect();
  }, [foot, notes]);

  // ───────────────────────────── What's open ─────────────────────────────

  useEffect(() => {
    Object.assign(place, { notebook, favorites, shared: onlyShared });
  }, [notebook, favorites, onlyShared]);

  useEffect(() => {
    if (!open) return;
    const leave = open.attach();
    void open.open();
    return leave;
  }, [open]);

  const show = useCallback(
    (path: string) => {
      setError("");
      setReading(true);
      setOpen((before) => (before?.path === path && !before.closed ? before : openPage(host, path)));
    },
    [host],
  );

  // Back to where somebody was: a note that isn't saved yet before any other, then the one they'd left open.
  const started = useRef(false);
  useEffect(() => {
    if (started.current) return;
    started.current = true;
    if (opening) return;
    const unsaved = openSittings(host.id).find((one) => one.unsaved && (one.path === null || host.notes!.has(one.path)));
    if (unsaved) {
      unsaved.host = host;
      setOpen(unsaved);
      setReading(true);
    } else if (place.path && wide()) setOpen(openPage(host, place.path));
  }, [host, opening]);
  useEffect(() => {
    if (!opening) return;
    setQuery("");
    setNotebook(null);
    setFavorites(false);
    setOnlyShared(false);
    show(opening);
    onOpened?.();
  }, [opening, onOpened, show]);

  const openAt = open?.path ?? null;
  useEffect(() => {
    if (openAt !== null) place.path = openAt;
  }, [openAt]);

  // Where there's room beside the list, the first note in it is open until another is, and one that isn't in
  // a notebook gives way to the first that is when the notebook is picked.
  const choosing = useRef(true);
  useEffect(() => {
    if (!choosing.current || notes === null || listed.current !== which || !wide()) return;
    choosing.current = false;
    if (open && (open.path === null || notes.some((note) => note.path === open.path))) return;
    if (open && notebook === null && !favorites && !onlyShared) return;
    // Unless something else has been opened since this was drawn, such as a new note started the moment the list came.
    setOpen((now) => (now !== open ? now : notes[0] ? openPage(host, notes[0].path) : null));
  }, [notes, which, open, notebook, favorites, onlyShared, host]);

  const pickNotebook = (path: string | null, only: "favorites" | "shared" | null = null) => {
    setQuery("");
    setTerm("");
    choosing.current = true;
    setNotebook(path);
    setFavorites(only === "favorites");
    setOnlyShared(only === "shared");
    setReading(false);
  };

  // Whose each note is stays known for as long as the window's open, for one that's open and isn't in what's listed now.
  const known = useRef(new Map<string, Note>());
  for (const note of notes ?? []) known.current.set(note.path, note);

  // What's been shared isn't new once it's been looked at: a note that's open, or a notebook that's listed or that any note
  // in it has been opened from. One that's shared by itself as well is new until it's open.
  const seeing = useRef(new Set<string>());
  useEffect(() => {
    const opened = notes?.find((note) => note.path === openAt && note.isNew);
    const sees = [opened, notebooks?.sharedNotebooks.find((book) => book.path === notebook && book.isNew)]
      .flatMap((one) => (one && !seeing.current.has(one.path) ? [one.path] : []));
    if (sees.length === 0) return;
    for (const path of sees) seeing.current.add(path);
    const seen = new Set([...sees, ...(opened?.notebook ? [opened.notebook] : [])]);
    const unmark = <T extends { path: string; isNew: boolean; notebook?: string | null; leaves?: boolean }>(all: T[]) =>
      all.map((one) => (seen.has(one.path) || (one.notebook && !one.leaves && seen.has(one.notebook)) ? { ...one, isNew: false } : one));
    setNotes((before) => before && unmark(before));
    setNotebooks((before) => before && { ...before, sharedNotebooks: unmark(before.sharedNotebooks) });
    void Promise.allSettled(sees.map(sawShared)).then((results) => {
      // The same note can be new again when its notebook is shared later.
      sees.forEach((path) => seeing.current.delete(path));
      // Only the host knows which other notes in the notebook are still new by themselves.
      if (results.some((result) => result.status === "fulfilled")) again();
      onSawShared();
    });
  }, [notes, notebooks, openAt, notebook, onSawShared, again]);

  const start = () => {
    setQuery("");
    setError("");
    setReading(true);
    // Not in a notebook that's somebody else's and only to look at.
    const book = notebooks?.sharedNotebooks.find((one) => one.path === notebook);
    setOpen(newNote(host, book && book.access !== "edit" ? null : notebook));
  };

  // What's typed is in the list as it's typed, and at the top of it once it's saved.
  const [, redraw] = useState(0);
  const seen = useRef(new WeakMap<Sitting, number>());
  const copied = useRef(new WeakMap<Sitting, number>());
  useEffect(() => {
    const saved = seen.current;
    const stop = watchSittings((one) => {
      // Nor somebody else's, whose last save can be answered after they've signed out.
      if (one.host.id !== host.id || one.account !== userId) return;
      const { path, savedAt, state } = one;
      if (path !== null && state && savedAt !== null && saved.get(one) !== savedAt) {
        const isNew = !saved.has(one) && !(shown.current.notes ?? []).some((note) => note.path === path);
        saved.set(one, savedAt);
        changes.current++;
        const folder = bookOf(path);
        const now = {
          ...noteWords(state.doc),
          path,
          changed: new Date(savedAt).toISOString(),
          kind: "uncloud" as const,
          editable: true,
          // It isn't as an app left it any more.
          by: null,
        };
        setNotes((before) => {
          if (!before) return before;
          if (before.some((note) => note.path === path))
            return inOrder(before.map((note) => (note.path === path ? { ...note, ...now } : note)));
          // Not where somebody is looking: it's there when they look for it.
          if (term || onlyShared || (favorites && !one.favorite) || (notebook !== null && folder !== notebook)) return before;
          const book = isShared(path) ? shownBooks.current?.sharedNotebooks.find((each) => each.path === folder) : undefined;
          return inOrder([
            ...before,
            {
              ...now, notebook: folder, shared: false, withPeople: false, conflict: false, favorite: one.favorite,
              owner: book?.owner ?? null, access: book?.access ?? null, isNew: false, leaves: false,
            },
          ]);
        });
        if (isNew) {
          again();
          onChanged();
        }
      }
      // One that changed elsewhere, with what was typed here kept as another beside it.
      if (one.copies !== (copied.current.get(one) ?? 0)) {
        copied.current.set(one, one.copies);
        changes.current++;
        again();
      }
      redraw((value) => value + 1);
    });
    const unmove = watchMoves((from, to) => {
      changes.current++;
      setNotes((before) => before && before.map((note) => (note.path === from ? { ...note, path: to } : note)));
    });
    return () => {
      stop();
      unmove();
    };
  }, [host, userId, term, notebook, favorites, onlyShared, again, onChanged]);

  const live = openSittings(host.id);
  const rows = (notes ?? []).map((note) => {
    const typing = live.find((one) => one.path === note.path && one.editing && one.state && one.savedAt !== null);
    return typing ? { ...note, ...noteWords(typing.state!.doc) } : note;
  });
  // New notes that the host hasn't made yet, or couldn't: there's something in them all the same.
  const unmade = live.filter((one) => one.path === null && one.unsaved);

  // ───────────────────────────── What's done to one ─────────────────────────────

  /**
   * Saves the open note and lets go of it, so its file is where and what it will be, then does something
   * with that, and opens the note again wherever it is now.
   */
  async function act(work: (path: string, sitting: Sitting) => Promise<string | null>) {
    const sitting = open;
    if (!sitting || busy || sitting.account !== userId || !sitting.isCurrentAccount) return;
    setBusy(true);
    setError("");
    let path: string | null = null;
    try {
      path = await sitting.end();
      if (!sitting.isCurrentAccount) return;
      if (path === null) return setError(CANT);
      const now = await work(path, sitting);
      if (now === null) return;
      path = now;
    } catch (failure) {
      if (sitting.isCurrentAccount) failed(failure);
    } finally {
      setBusy(false);
    }
    if (path === null || !sitting.isCurrentAccount) return;
    const reopened = openPage(host, path);
    await reopened.open();
    if (sitting.isCurrentAccount && opened.current === sitting) setOpen(reopened);
    // Another note was opened meanwhile.
    else reopened.unseen();
  }

  const title = open?.state ? noteWords(open.state.doc).title : UNTITLED;
  const share = () =>
    act(async (path) => {
      setSharing({ name: title, path, kind: "note", peopleSupported: notebooks?.supportsPeople === true });
      return path;
    });
  /** Makes the open note a favorite, or not one any more. It's only said of it, so it goes on being typed in meanwhile. */
  async function star() {
    const sitting = open;
    if (!sitting || sitting.path === null || sitting.account !== userId) return;
    const { path } = sitting;
    const now = !sitting.favorite;
    const mark = (favorite: boolean) => {
      changes.current++;
      sitting.mark(favorite);
      // One let go of among the favorites stays there until they're looked at again, for changing one's mind.
      setNotes((before) => before && before.map((note) => (note.path === sitting.path ? { ...note, favorite } : note)));
    };
    setError("");
    mark(now);
    try {
      await favoriteNote(path, now, userId);
    } catch (failure) {
      if (!sitting.isCurrentAccount) return;
      mark(!now);
      failed(failure);
    }
  }
  const download = () =>
    act(async (path) => {
      const link = document.createElement("a");
      link.href = isShared(path) ? sharedNoteDownloadUrl(path) : downloadUrl(path);
      link.download = isShared(path) ? "" : nameOf(path);
      link.click();
      return path;
    });
  const showFile = () =>
    act(async (path) => {
      onShowFile(path);
      return null;
    });
  const move = (to: string | null) => {
    setDialog(null);
    void act(async (path, sitting) => {
      const placed = await moveNote(path, to, userId);
      if (!sitting.isCurrentAccount) return null;
      changes.current++;
      setNotes(
        (before) =>
          before &&
          before.flatMap((note) =>
            note.path !== path ? [note] : notebook !== null && to !== notebook ? [] : [{ ...note, path: placed.path, notebook: to }],
          ),
      );
      setNotice(`Moved to ${to === null ? "All notes" : nameOf(to)}.`);
      again();
      return placed.path;
    });
  };
  async function remove(work = deleteNote, said = "Moved to Trash.") {
    const sitting = open;
    setDialog(null);
    if (!sitting || busy || sitting.account !== userId || !sitting.isCurrentAccount) return;
    setBusy(true);
    setError("");
    // Where it is in the list now, before it's named for its title, so the one after it can be opened.
    const was = sitting.path;
    const at = rows.findIndex((note) => note.path === was);
    // What's just been typed goes to Trash with the rest of it, if it can be saved.
    let path: string | null = null;
    try {
      path = (await sitting.end()) ?? sitting.path;
      if (!sitting.isCurrentAccount) return;
      const left = rows.filter((note) => note.path !== path && note.path !== was);
      if (path !== null)
        await work(path, userId).catch((failure: unknown) => {
          // It's gone already.
          if (!(failure instanceof ProblemError && failure.status === 404)) throw failure;
        });
      if (!sitting.isCurrentAccount) return;
      sitting.abandon();
      changes.current++;
      setNotes((before) => before && before.filter((note) => note.path !== path && note.path !== was));
      place.path = null;
      const after = left[Math.min(Math.max(at, 0), left.length - 1)];
      setOpen(after && wide() ? openPage(host, after.path) : null);
      setReading(false);
      setNotice(said);
      again();
      onChanged();
    } catch (failure) {
      if (!sitting.isCurrentAccount) return;
      failed(failure);
      if (path !== null) setOpen(openPage(host, path));
    } finally {
      setBusy(false);
    }
  }

  /**
   * Gives a notebook another name. Whatever's open in it, or was left in it and is still being saved, is saved and let go
   * of first, since its file is about to be somewhere else; what's on the screen is opened again there.
   */
  async function rename(book: Notebook, name: string) {
    const sitting = opened.current;
    const inside = (path: string | null | undefined): path is string => path?.startsWith(`${book.path}/`) === true;
    let showing: string | null = null;
    let to = book.path;
    setBusy(true);
    setError("");
    renaming.current = true;
    try {
      for (const one of openSittings(host.id)) {
        // A new one that's still to be made goes in the notebook by the name it has by then.
        if (!inside(one.path) && !(one.path === null && one.notebook === book.path && one.unsaved)) continue;
        const path = await one.end();
        if (!one.isCurrentAccount) return;
        if (path === null) throw new Error("Your latest changes to a note in it aren’t saved yet. Try again in a moment.");
        if (one === sitting) showing = path;
      }
      const now = await renameNotebook(book.path, name, userId);
      to = now.path;
      const moved = (path: string) => (inside(path) ? to + path.slice(book.path.length) : path);
      for (const one of openSittings(host.id)) if (one.path === null && one.notebook === book.path) one.notebook = to;
      changes.current++;
      if (place.path) place.path = moved(place.path);
      setNotebooks((before) => before && { ...before, notebooks: before.notebooks.map((one) => (one.path === book.path ? now : one)) });
      setNotes((before) => before && before.map((note) => (inside(note.path) ? { ...note, path: moved(note.path), notebook: to } : note)));
      setNotebook((before) => (before === book.path ? to : before));
      again();
    } catch (failure) {
      if (failure instanceof SignedOutError) onSignedOut();
      throw failure;
    } finally {
      renaming.current = false;
      setBusy(false);
      if (showing !== null && sitting?.isCurrentAccount && opened.current === sitting)
        setOpen(openPage(host, inside(showing) ? to + showing.slice(book.path.length) : showing));
    }
  }

  /** Has a notebook that's somebody else's off the list, with everything in it. */
  async function leaveNotebook(path: string, name: string) {
    setError("");
    try {
      await leaveShared(path, userId);
      changes.current++;
      setNotice(`${name} removed.`);
      // With one of its notes open, that goes too.
      if (open?.path?.startsWith(`${path}/`)) setOpen(null);
      pickNotebook(null);
      again();
      onSawShared();
    } catch (failure) {
      failed(failure);
    }
  }

  // ───────────────────────────── Drawing it ─────────────────────────────

  const books = notebooks?.notebooks ?? [];
  const theirBooks = notebooks?.sharedNotebooks ?? [];
  const current = books.find((one) => one.path === notebook);
  const theirs = theirBooks.find((one) => one.path === notebook);
  const heading = favorites ? "Favorites" : onlyShared ? "Shared with me" : notebook === null ? "All notes" : (current?.name ?? theirs?.name ?? nameOf(notebook));
  const nothing =
    notebooks !== null && notes !== null && notebooks.notes === 0 && books.length === 0 && !notebooks.anyShared && unmade.length === 0 && !open && !term;
  const about = rows.find((note) => note.path === openAt) ?? (openAt === null ? undefined : known.current.get(openAt));
  const openIn = openAt === null ? null : bookOf(openAt);
  const openBook = books.find((one) => one.path === openIn);
  const made = openAt !== null;
  const foreign = openAt !== null && isShared(openAt);
  const owner = foreign ? (about?.owner ?? null) : null;
  // For their owner, comments are shown once there are any, or somebody can leave one.
  // What an app did to the open note last, said over it until it's put away or typed in. The list says there is something.
  const [byApp, setByApp] = useState<{ path: string; change: AppOnNote } | null>(null);
  const [seeingApp, setSeeingApp] = useState(false);
  const by = openAt !== null && !foreign && about?.by ? `${about.by.name} ${about.changed}` : null;
  useEffect(() => setSeeingApp(false), [openAt]);
  useEffect(() => {
    if (openAt === null || by === null) {
      // One that's just been undone can still be done again.
      setByApp((now) => (now?.change.undone && now.path === openAt ? now : null));
      return;
    }
    const controller = new AbortController();
    void open?.look();
    changeOnNote(openAt, controller.signal)
      .then((change) => setByApp(change && { path: openAt, change }))
      // It's only not said: the note is what it is all the same.
      .catch(() => undefined);
    return () => controller.abort();
    // The sitting is looked at again when there's something new to say, and not whenever it's another one for the same note.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [openAt, by]);
  const undoApp = (redoing: boolean) => {
    if (!byApp) return;
    const { change } = byApp;
    setSeeingApp(false);
    if (change.kind === "made" && !redoing) {
      setByApp(null);
      return void remove(() => undoChange(change.id).then(() => undefined));
    }
    void act(async () => {
      const { path, change: now } = await undoChange(change.id, redoing);
      changes.current++;
      setByApp({ path, change: now });
      setNotes((before) => before && before.map((note) => (note.path === byApp.path ? { ...note, path, by: null } : note)));
      again();
      return path;
    });
  };
  const dismissApp = () => {
    if (!byApp) return;
    const { path, change } = byApp;
    setByApp(null);
    setSeeingApp(false);
    setNotes((before) => before && before.map((note) => (note.path === path ? { ...note, by: null } : note)));
    if (!change.undone) seenChange(path).catch(() => undefined);
  };

  const comments = openAt === null || open?.failure != null ? noComments : !foreign ? ownComments : (about?.access ?? "view") === "view" ? noComments : sharedNoteComments;
  const downloads = !foreign || open?.editable === true;

  // With nothing open, or while something's being searched for, the list is what there is to look at.
  const alone = away && open !== null && !query;
  const putAway = () => {
    const next = !alone;
    inPlace(() => {
      setAway(next);
      if (next) setQuery("");
    });
    try {
      window.localStorage.setItem(LIST, next ? "away" : "beside");
    } catch {
      // Not remembered, but still so for as long as the page is open.
    }
  };
  const listLabel = alone ? "Show the list" : "Hide the list";
  const listButton = (
    <button
      type="button"
      className="icon-button notes-put-away"
      aria-label={listLabel}
      title={listLabel}
      aria-expanded={!alone}
      aria-controls="notes-list"
      onClick={putAway}
    >
      {alone ? <PanelLeftOpen size={18} /> : <PanelLeftClose size={18} />}
    </button>
  );

  const newButton = (
    <button type="button" className="button primary" onClick={start}>
      <SquarePen size={16} />
      New note
    </button>
  );

  return (
    <>
      <div className={`page-heading notes-heading${reading && open ? " reading" : ""}`}>
        <h1>Notes</h1>
        {!nothing && (
          <div className="heading-actions">
            <div className="mail-search notes-search" role="search">
              <Search size={18} aria-hidden="true" />
              <input
                type="search"
                aria-label="Search notes"
                placeholder="Search notes"
                value={query}
                onChange={(event) => {
                  setQuery(event.target.value);
                  setReading(false);
                }}
              />
              {query && (
                <button type="button" className="icon-button" aria-label="Clear the search" title="Clear the search" onClick={() => setQuery("")}>
                  <X size={16} />
                </button>
              )}
            </div>
            {newButton}
          </div>
        )}
      </div>
      {status}
      {notice && <Notice text={notice} onDismiss={dismiss} />}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      {nothing ? (
        <div className="empty-state notes-empty">
          <NotebookPen size={36} />
          <h2>No notes yet</h2>
          {newButton}
          <div className="empty-actions">
            <button type="button" className="button secondary" onClick={() => onAdd("evernote")}>
              Add from Evernote
            </button>
            <button type="button" className="button secondary" onClick={() => onAdd("notion")}>
              Add from Notion
            </button>
          </div>
        </div>
      ) : (
        <div className={`notes-layout${reading && open ? " reading" : ""}${alone ? " alone" : ""}`}>
          <section className="notes-list" id="notes-list" aria-label={heading}>
            <Menu
              className="notes-books"
              buttonClass="notes-book"
              trigger={
                <>
                  <span>{heading}</span>
                  <ChevronDown size={18} aria-hidden="true" />
                </>
              }
            >
              <MenuItem icon={<Files size={18} />} checked={notebook === null && !favorites && !onlyShared} onClick={() => pickNotebook(null)}>
                All notes
              </MenuItem>
              <MenuItem icon={<Star size={18} />} checked={favorites} onClick={() => pickNotebook(null, "favorites")}>
                Favorites
              </MenuItem>
              {(notebooks?.others || notebooks?.anyShared) && (
                <MenuItem
                  icon={<UsersRound size={18} />}
                  checked={onlyShared}
                  onClick={() => pickNotebook(null, "shared")}
                  after={newShared > 0 && <span className="menu-count" aria-label={`${newShared} new`}>{newShared}</span>}
                >
                  Shared with me
                </MenuItem>
              )}
              {grouped(books).map((group) => (
                <div key={group.from} role="group" aria-label={group.name}>
                  <span className="menu-label" aria-hidden="true">
                    {group.name}
                  </span>
                  {group.notebooks.map((one) => (
                    <MenuItem
                      key={one.path}
                      icon={<NotebookIcon size={18} />}
                      checked={one.path === notebook}
                      onClick={() => pickNotebook(one.path)}
                    >
                      {one.name}
                    </MenuItem>
                  ))}
                </div>
              ))}
              {theirBooks.length > 0 && (
                <div role="group" aria-label="Shared notebooks">
                  <span className="menu-label" aria-hidden="true">
                    Shared notebooks
                  </span>
                  {theirBooks.map((one) => (
                    <MenuItem
                      key={one.path}
                      icon={<NotebookIcon size={18} />}
                      checked={one.path === notebook}
                      onClick={() => pickNotebook(one.path)}
                      after={
                        <span className="menu-whose">
                          {one.isNew && <NewMark />}
                          {one.owner.name}
                        </span>
                      }
                    >
                      {one.name}
                    </MenuItem>
                  ))}
                </div>
              )}
              <hr />
              <MenuItem icon={<Plus size={18} />} look="accent" onClick={() => setDialog("notebook")}>
                New notebook
              </MenuItem>
            </Menu>
            {current && (notebooks?.supportsPeople || current.path.includes("/")) && (
              <Menu label={`More for ${current.name}`} trigger={<Ellipsis size={18} />} className="menu-right notes-book-tool">
                <MenuItem icon={<Link2 size={18} />} onClick={() => setSharing({ name: current.name, path: current.path, kind: "notebook", peopleSupported: notebooks?.supportsPeople === true })}>
                  Share…
                </MenuItem>
                {/* Evernote's and Notion's own folders are where more notes from them are added. */}
                {notebooks?.supportsPeople && current.path.includes("/") && (
                  <MenuItem icon={<Pencil size={18} />} onClick={() => setDialog("rename")}>
                    Rename…
                  </MenuItem>
                )}
              </Menu>
            )}
            {theirs && (
              <Menu label={`More for ${theirs.name}`} trigger={<Ellipsis size={18} />} className="menu-right notes-book-tool">
                <MenuItem icon={<CircleMinus size={18} />} look="danger" onClick={() => void leaveNotebook(theirs.path, theirs.name)}>
                  Remove from Shared with me
                </MenuItem>
              </Menu>
            )}
            <div className="notes-rows">
              {unread > 0 && (
                <p className="notes-reading" role="status">
                  <LoaderCircle className="spin" size={14} />
                  Reading {unread.toLocaleString()} more…
                </p>
              )}
              {!term &&
                unmade.map((one, index) => {
                  const said = one.state ? noteWords(one.state.doc) : { title: UNTITLED, words: "" };
                  return (
                    <Row
                      key={`new ${index}`}
                      title={said.title}
                      words={said.words}
                      when=""
                      active={one === open}
                      onOpen={() => {
                        setOpen(one);
                        setReading(true);
                      }}
                    />
                  );
                })}
              {rows.map((note) => (
                <Row
                  key={note.path}
                  title={note.title}
                  words={note.words}
                  when={changedWords(note.changed)}
                  conflict={note.conflict}
                  favorite={note.favorite}
                  owner={note.owner}
                  isNew={note.isNew}
                  by={note.by}
                  active={note.path === openAt}
                  onOpen={() => show(note.path)}
                />
              ))}
              {notes === null && !error && (
                <div className="file-loading" role="status">
                  <LoaderCircle className="spin" size={20} />
                  Opening…
                </div>
              )}
              {notes !== null && rows.length === 0 && unmade.length === 0 && unread === 0 && (
                <p className="notes-none">{term ? "Nothing found" : favorites ? "No favorites yet" : onlyShared ? "Nothing shared with you yet" : "No notes yet"}</p>
              )}
              {next !== null && notes !== null && (
                <button type="button" className="notes-more" ref={setFoot} onClick={() => void more()} disabled={loadingMore}>
                  {loadingMore ? "Opening…" : "More notes"}
                </button>
              )}
            </div>
          </section>
          <section className="notes-open" aria-label="Note">
            {open && open.failure !== null ? (
              <div className="page-view">
                <div className="page-bar">
                  <Back onBack={() => setReading(false)} />
                  {listButton}
                </div>
                <div className="preview-unshowable">
                  <p>{open.failure}</p>
                  <div className="empty-actions">
                    <button type="button" className="button secondary" onClick={() => void open.open()}>
                      Try again
                    </button>
                    {openAt !== null && !foreign && (
                      <a className="button secondary" href={downloadUrl(openAt)} download>
                        Download
                      </a>
                    )}
                  </div>
                </div>
              </div>
            ) : (
              open && (
                <Commented key={keyOf(open)} host={comments} path={openAt ?? ""} page>
                  {(annotations) => (
                    <PageEditor
                      sitting={open}
                      annotations={annotations}
                      focus={open.path === null}
                      onOpen={show}
                      changed={seeingApp && byApp?.path === openAt ? byApp?.change.diff : null}
                      notice={
                        byApp !== null &&
                        byApp.path === openAt && (
                          <ByApp change={byApp.change} seeing={seeingApp} busy={busy} onSee={setSeeingApp} onUndo={undoApp} onDismiss={dismissApp} />
                        )
                      }
                      lead={
                        <>
                          <Back onBack={() => setReading(false)} />
                          {listButton}
                          {!open.editing && openBook && (
                            <span className="page-bar-name notes-where">
                              <NotebookIcon size={17} aria-hidden="true" />
                              {openBook.name}
                            </span>
                          )}
                          {!open.editing && owner && <Whose owner={owner} className="notes-where" />}
                        </>
                      }
                      actions={
                        made && (
                          <>
                            {foreign && about?.access === "view" && <span className="notes-only">View only</span>}
                            {open.editing && owner && <Whose owner={owner} />}
                            {(open.editable || foreign) && (
                              <button
                                type="button"
                                className="icon-button"
                                aria-label="Favorite"
                                title="Favorite"
                                aria-pressed={open.favorite}
                                disabled={busy}
                                onClick={() => void star()}
                              >
                                <Star size={18} className={open.favorite ? "mail-star" : undefined} fill={open.favorite ? "currentColor" : "none"} />
                              </button>
                            )}
                            {!foreign && (
                              <button
                                type="button"
                                className="icon-button"
                                aria-label="Share"
                                title="Share"
                                disabled={busy}
                                onClick={() => void share()}
                              >
                                <Link2 size={18} />
                              </button>
                            )}
                            {foreign && (downloads || about?.leaves) && (
                              <Menu label="More" trigger={<Ellipsis size={18} />} className="menu-right" disabled={busy}>
                                {downloads && (
                                  <MenuItem icon={<Download size={18} />} onClick={() => void download()}>
                                    Download
                                  </MenuItem>
                                )}
                                {downloads && about?.leaves && <hr />}
                                {about?.leaves && (
                                  <MenuItem icon={<CircleMinus size={18} />} look="danger" onClick={() => void remove(leaveShared, "Removed.").then(onSawShared)}>
                                    Remove from Shared with me
                                  </MenuItem>
                                )}
                              </Menu>
                            )}
                            {!foreign && (
                              <Menu label="More" trigger={<Ellipsis size={18} />} className="menu-right" disabled={busy}>
                                <MenuItem icon={<Link2 size={18} />} onClick={() => void share()}>
                                  Share…
                                </MenuItem>
                                <MenuItem icon={<FolderInput size={18} />} onClick={() => setDialog("move")}>
                                  Move to…
                                </MenuItem>
                                <MenuItem icon={<Download size={18} />} onClick={() => void download()}>
                                  Download
                                </MenuItem>
                                <MenuItem icon={<Files size={18} />} onClick={() => void showFile()}>
                                  Show in My files
                                </MenuItem>
                                <hr />
                                <MenuItem icon={<Trash2 size={18} />} look="danger" onClick={() => setDialog("delete")}>
                                  Delete
                                </MenuItem>
                              </Menu>
                            )}
                          </>
                        )
                      }
                    />
                  )}
                </Commented>
              )
            )}
          </section>
        </div>
      )}
      {dialog === "notebook" && (
        <NameIt
          title="New notebook"
          does="Create"
          onClose={() => setDialog(null)}
          onName={async (name) => {
            const made = await makeNotebook(name).catch((failure: unknown) => {
              if (failure instanceof SignedOutError) onSignedOut();
              throw failure;
            });
            changes.current++;
            setNotebooks((before) => before && { ...before, notebooks: [...before.notebooks, made] });
            pickNotebook(made.path);
          }}
        />
      )}
      {dialog === "rename" && current && (
        <NameIt title={`Rename “${current.name}”`} name={current.name} does="Rename" onClose={() => setDialog(null)} onName={(name) => rename(current, name)} />
      )}
      {dialog === "move" && (
        <Sheet title={`Move “${title}”`} onClose={() => setDialog(null)}>
          <ul className="folder-list notes-move" aria-label="Notebooks">
            {[{ path: null, name: "No notebook" }, ...books].map((one) => {
              const here = one.path === openIn;
              return (
                <li key={one.path ?? ""}>
                  <button type="button" className="folder-choice" disabled={here} aria-current={here || undefined} onClick={() => move(one.path)}>
                    <NotebookIcon size={18} />
                    <span>{one.name}</span>
                  </button>
                </li>
              );
            })}
          </ul>
        </Sheet>
      )}
      {dialog === "delete" && (
        <Sheet title={`Delete “${title}”?`} onClose={() => setDialog(null)}>
          <div className="edit-body">
            <p>It moves to Trash, where you can restore it for 30 days.{(about?.shared || about?.withPeople) && " It stops being shared, and restoring it doesn’t share it again."}</p>
          </div>
          <div className="edit-actions">
            <button type="button" className="button secondary" onClick={() => setDialog(null)}>
              Cancel
            </button>
            <button type="button" className="button danger" onClick={() => void remove()}>
              Delete
            </button>
          </div>
        </Sheet>
      )}
      {sharing && (
        <ShareWith
          what={sharing}
          isAdmin={isAdmin}
          onClose={() => setSharing(null)}
          onChanged={again}
          onShowLinks={onShowLinks}
          onOpenSettings={onOpenSettings}
        />
      )}
    </>
  );
}

// Each open note is drawn by an editor of its own, whatever happens to its path meanwhile.
const keys = new WeakMap<Sitting, number>();
let lastKey = 0;
function keyOf(sitting: Sitting) {
  let key = keys.get(sitting);
  if (!key) keys.set(sitting, (key = ++lastKey));
  return key;
}

function Back({ onBack }: { onBack: () => void }) {
  return (
    <button type="button" className="icon-button chat-back" aria-label="Back to the list" title="Back to the list" onClick={onBack}>
      <ArrowLeft size={20} />
    </button>
  );
}

function Row({
  title,
  words,
  when,
  conflict = false,
  favorite = false,
  owner = null,
  isNew = false,
  by = null,
  active,
  onOpen,
}: {
  title: string;
  words: string;
  when: string;
  conflict?: boolean;
  favorite?: boolean;
  /** Whose it is, when it's somebody else's. */
  owner?: Owner | null;
  isNew?: boolean;
  /** The app that changed it last, until that's been put away. */
  by?: Note["by"];
  active: boolean;
  onOpen: () => void;
}) {
  return (
    <button type="button" className={`notes-row${active ? " active" : ""}`} aria-current={active || undefined} onClick={onOpen}>
      <span className="notes-row-head">
        {isNew && <NewMark />}
        <strong>{title}</strong>
        {favorite && <Star size={13} className="mail-star" fill="currentColor" role="img" aria-label="Favorite" />}
        {by && (
          <span role="img" aria-label={`Changed by ${by.name}`} title={`Changed by ${by.name}`}>
            <AppMark name={by.name} host={by.host} />
          </span>
        )}
        <span>{when}</span>
      </span>
      {owner && <Whose owner={owner} />}
      {conflict && <span className="notes-conflict">Changed in two places</span>}
      {words && <span className="notes-row-words">{words}</span>}
    </button>
  );
}
