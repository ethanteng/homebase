import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import type { DragEvent, ReactNode } from "react";
import {
  ArrowDown,
  ArrowDownToLine,
  ArrowUp,
  ChevronRight,
  CircleCheck,
  CircleMinus,
  Copy,
  Eye,
  File,
  FileArchive,
  FileText,
  Folder,
  FolderInput,
  FolderOpen,
  FolderPlus,
  HardDrive,
  Image,
  Link2,
  Lock,
  Music,
  Pencil,
  Plus,
  RefreshCw,
  Search,
  Star,
  Trash2,
  TriangleAlert,
  Upload,
  Users,
  UsersRound,
  Video,
  X,
} from "lucide-react";
import { api, downloadUrl, fileUrl, formatSize, nameTogether } from "./api";
import type {
  DirectoryListing,
  EditAction,
  EditedEntry,
  FileMove,
  LibraryEntry,
  SearchResults,
  ShareList,
} from "./api";
import EditDialog, { describe, summarize } from "./FileEdits";
import type { Edit } from "./FileEdits";
import { useFolderSizes } from "./folderSizes";
import { starsHeard, useStars } from "./stars";
import { Viewer } from "./Preview";
import { ownComments, personComments } from "./comments";
import { isShared } from "./notesApi";
import { called as calledAll, movingTo, onComputers, useMoves } from "./moves";
import { crumbsOf, filePages, isOnDrive, leaveSharedFile, mayMove, mayTake, readable, rootOf, sawSharedFile } from "./sharedFiles";
import ShareWith from "./ShareWith";
import type { Shareable } from "./ShareWith";
import { pickedFromDrop } from "./Uploads";
import type { Picked } from "./Uploads";
import { NewMark, Whose } from "./Whose";

interface Props {
  rootPath: string;
  path: string;
  /** The favorites from every folder, in place of what's in one. Nothing can be added to them, only starred. */
  favorites?: boolean;
  /** Everything people here share with whoever's signed in, in place of what's in a folder. */
  sharedWithMe?: boolean;
  /** Opens that, from a folder somebody shares. */
  onShowShared?: () => void;
  /** After something newly shared has been looked at, or taken off the list. */
  onSeen?: () => void;
  revision: number;
  navigate: (path: string) => void;
  onAdd?: () => void;
  /** After files were copied, moved or deleted, so everything showing them reads them again. */
  onChanged: () => void;
  /** What the added drive's folder is called, if there is one and it's known yet. */
  drive?: string | null;
  /** Whatever is on its way in, shown above the files it is on its way to. */
  status?: ReactNode;
  /**
   * Files and folders dropped onto the list, sent into the folder it shows — or into a folder in
   * it, when they were dropped on that folder's row. They go after whatever is already on its way.
   * Throws with the reason when there's nothing in them to send. Without it, none are taken.
   */
  onDropFiles?: (folder: string, picked: Picked[]) => Promise<void>;
  isAdmin?: boolean;
  /** Opens the list of every shared link. */
  onShowLinks?: () => void;
  onOpenSettings?: () => void;
  /** Back to signing in, when a page finds the session has ended. */
  onSignedOut?: () => void;
  /** A file in the folder shown to open in the viewer as soon as it's listed, from Shared links' comments. */
  opening?: string | null;
  /** Once that file is open, or isn't there to open. */
  onOpened?: () => void;
  /** Whether that file is only shown in the list, with its details, as somebody coming from Notes asks. */
  onlyShow?: boolean;
}
type Sort = "name" | "owner" | "modified" | "size";
const SORTS: Record<Sort, string> = { name: "Name", owner: "Shared by", modified: "Date modified", size: "Size" };
/** A folder something held over the list would go into: a folder's row, or one in the path above. */
interface Target {
  path: string;
  name: string;
}
const nameOf = (folder: string) => crumbsOf(folder).at(-1)?.name ?? rootOf(folder);
const folderOf = (path: string) => path.split("/").slice(0, -1).join("/");
/**
 * Text as search compares it, as near as a browser comes to the host: case, accents, full-width
 * forms and hiragana against katakana set aside.
 */
const loose = (text: string) =>
  text
    .normalize("NFKD")
    .replace(/\p{M}/gu, "")
    .replace(/[\u3041-\u3096]/g, (kana) => String.fromCharCode(kana.charCodeAt(0) + 0x60))
    .toLocaleLowerCase();
/** The words typed, each of which a name has to hold somewhere for search to find it. */
const wordsOf = (query: string) => loose(query).split(/\s+/).filter(Boolean);
const dateFormat = new Intl.DateTimeFormat(undefined, {
  year: "numeric",
  month: "short",
  day: "numeric",
});
function FileIcon({ entry }: { entry: LibraryEntry }) {
  if (entry.driveConnected != null) return <HardDrive size={21} strokeWidth={1.6} />;
  if (entry.isDirectory)
    return (
      <Folder
        size={21}
        strokeWidth={1.6}
        fill="currentColor"
        fillOpacity={0.14}
      />
    );
  if (entry.preview === "image") return <Image size={21} strokeWidth={1.6} />;
  if (entry.preview === "video") return <Video size={21} strokeWidth={1.6} />;
  if (entry.preview === "audio") return <Music size={21} strokeWidth={1.6} />;
  if (/\.(zip|tar|gz|7z)$/i.test(entry.name))
    return <FileArchive size={21} strokeWidth={1.6} />;
  if (/\.(txt|md|pdf|docx?|csv|json|html)$/i.test(entry.name))
    return <FileText size={21} strokeWidth={1.6} />;
  return <File size={21} strokeWidth={1.6} />;
}

export default function FileBrowser({
  rootPath,
  path,
  favorites = false,
  sharedWithMe = false,
  onShowShared,
  onSeen,
  revision,
  navigate,
  onAdd,
  onChanged,
  drive: knownDrive = null,
  status,
  onDropFiles,
  isAdmin = false,
  onShowLinks,
  onOpenSettings,
  onSignedOut,
  opening = null,
  onOpened,
  onlyShow = false,
}: Props) {
  const [listing, setListing] = useState<(DirectoryListing & { starVersion: number }) | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [refresh, setRefresh] = useState(0);
  const [query, setQuery] = useState("");
  // What searching this folder and every folder under it last found, which stays on screen while
  // the next search, for more or less of the name, is on its way.
  const [found, setFound] = useState<{ term: string; results: SearchResults; starVersion: number } | null>(null);
  const [searching, setSearching] = useState(false);
  const [searchError, setSearchError] = useState("");
  const [sort, setSort] = useState<Sort>("name");
  const [descending, setDescending] = useState(false);
  const [selected, setSelected] = useState<LibraryEntry | null>(null);
  // The file open in the viewer, over the list, by path.
  const [viewing, setViewing] = useState<string | null>(null);
  // Ticked for copying, moving or deleting, by path. Separate from the one file whose details
  // are open, which is only ever one.
  const [checked, setChecked] = useState<ReadonlySet<string>>(new Set());
  const [edit, setEdit] = useState<Edit | null>(null);
  const [notice, setNotice] = useState("");
  // Why files dropped here weren't taken, such as there being no room for them, or why rows
  // dragged onto a folder couldn't go there.
  const [problem, setProblem] = useState("");
  // What's going to the other drive, which carries on whatever page is open. Once it's there, the list isn't as it was.
  const { moves, follow, stop } = useMoves((arrived) => {
    setChecked(new Set());
    if (arrived.length > 0) setNotice(arrived.map((move) => `Moved ${calledAll(move.paths)} to ${move.to}.`).join(" "));
    onChanged();
  });
  const failed = moves.find((move) => move.error);
  const moveOf = (entry: LibraryEntry) => moves.find((move) => !move.error && move.paths.includes(entry.path));
  const { star, starred, version: starVersion, outstanding } = useStars(setProblem);
  // Files held over the list. Counted rather than tracked by where they went: entering a row is
  // also leaving the list, and not every browser says where a drag went when it left.
  const [dropping, setDropping] = useState(false);
  const depth = useRef(0);
  // The folder they're held over, which is where they'd go instead of the folder on screen.
  const [dropInto, setDropInto] = useState<Target | null>(null);
  // Rows picked up to put in another folder, and whether they'd be copied there rather than moved.
  const [dragged, setDragged] = useState<LibraryEntry[] | null>(null);
  const [copying, setCopying] = useState(false);
  // What dropping them set going, while it's under way.
  const [moving, setMoving] = useState("");
  // What's being shared, while the dialog for it is open.
  const [sharing, setSharing] = useState<Shareable | null>(null);
  // Everything this account shares by link, by path, so a shared row can say so.
  const [shared, setShared] = useState<ReadonlySet<string>>(new Set());
  // The same of what people here have. A row says who; this is for what's in a folder that's being deleted.
  const [withPeople, setWithPeople] = useState<readonly string[]>([]);
  const [linksChanged, setLinksChanged] = useState(0);
  // The details stay in sight as the list scrolls, and scroll on their own when they're taller
  // than the window. Each file starts from the top of its details, its name and picture, rather
  // than wherever the last one's were left, which could be its buttons alone. A narrow window
  // holds them as a sheet over the foot of the list, and that sheet can't rise above the list, so
  // the picked row is brought up into the room above it. A wide window pins them under the header
  // only once the page has reached them; until then a tall panel runs past the window and its own
  // scroll can't bring the last actions back up, so the page moves until the panel fits.
  const details = useRef<HTMLElement>(null);
  const selectedPath = selected?.path;
  useLayoutEffect(() => {
    const panel = details.current;
    if (!panel) return;
    panel.scrollTop = 0;
    if (!selectedPath) return;
    const style = getComputedStyle(panel);
    if (style.position !== "sticky") return;
    if (style.bottom.endsWith("px")) {
      const row = [
        ...(panel.parentElement?.querySelectorAll<HTMLElement>("tr[data-path]") ?? []),
      ].find((candidate) => candidate.dataset.path === selectedPath);
      if (!row) return;
      const sheetTop =
        window.innerHeight - Number.parseFloat(style.bottom) - panel.getBoundingClientRect().height;
      const headerBottom =
        document.querySelector(".app-header")?.getBoundingClientRect().bottom ?? 0;
      const bandTop = headerBottom + 8;
      const bandBottom = sheetTop - 8;
      const rowRect = row.getBoundingClientRect();
      let delta = 0;
      if (rowRect.bottom > bandBottom) delta = rowRect.bottom - bandBottom;
      if (rowRect.top - delta < bandTop) delta = rowRect.top - bandTop;
      if (Math.abs(delta) > 1) window.scrollBy(0, delta);
      return;
    }
    const topInset = Number.parseFloat(style.top);
    if (!Number.isFinite(topInset)) return;
    const rect = panel.getBoundingClientRect();
    const delta = Math.min(rect.bottom - window.innerHeight, Math.max(0, rect.top - topInset));
    if (delta > 1) window.scrollBy(0, delta);
  }, [selectedPath]);

  useEffect(() => {
    // Nothing of somebody else's is shared by a link of one's own.
    if (sharedWithMe) return;
    const controller = new AbortController();
    api<ShareList>("/shares", { signal: controller.signal })
      .then((list) => {
        if (controller.signal.aborted) return;
        setShared(new Set(list.links.flatMap((link) => [...link.items, ...(link.linked ?? [])].map((item) => item.path))));
        setWithPeople(list.withPeople ?? []);
      })
      .catch(() => {
        // Only a marker beside a name; the files themselves are what matter.
      });
    return () => controller.abort();
  }, [rootPath, revision, refresh, linksChanged, sharedWithMe]);
  /** Whether this, or something inside it, is shared by link or with people here. */
  const sharesAny = (entries: LibraryEntry[]) =>
    entries.some((entry) =>
      [...shared, ...withPeople].some((path) => path === entry.path || path.startsWith(`${entry.path}/`)),
    );

  const seen = useRef(onSeen);
  seen.current = onSeen;
  // Something newly shared has been looked at. If it can't be said, it's said the next time it's looked at.
  const saw = useCallback((which: string) => {
    void sawSharedFile(which).then(() => seen.current?.(), () => {});
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError("");
    setListing(null);
    setSelected(null);
    setViewing(null);
    setChecked(new Set());
    // A star just given on the page before this one is on its way, and belongs among the favorites.
    const pending = outstanding();
    const heard = pending ? starsHeard(pending) : Promise.resolve();
    heard
      .then(async () => {
        if (controller.signal.aborted) return;
        const listedAt = starVersion();
        const stillSending = outstanding();
        const result = favorites || sharedWithMe
          ? await api<Pick<DirectoryListing, "entries" | "drive">>(favorites ? "/files/favorites?people=true" : "/files/shared", { signal: controller.signal })
          : await api<DirectoryListing>(`/files?${new URLSearchParams({ path })}`, { signal: controller.signal });
        if (controller.signal.aborted) return;
        const listed: DirectoryListing = { path, skippedCount: 0, indexedAt: "", ...result };
        setListing({ ...listed, starVersion: listedAt });
        if (listed.isNew) saw(path);
        // If the wait was cut short, a favorite may not have been listed at all. Read again once
        // those writes settle, even if they were made on the other page.
        if (favorites && stillSending) {
          void stillSending.then(() => {
            if (!controller.signal.aborted) setRefresh((value) => value + 1);
          });
        }
      })
      .catch((error: unknown) => {
        if (!controller.signal.aborted)
          setError(
            error instanceof Error
              ? error.message
              : favorites
                ? "Couldn’t read your favorites."
                : sharedWithMe
                  ? "Couldn’t read what’s shared with you."
                  : "Couldn’t read this folder.",
          );
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });
    return () => controller.abort();
  }, [rootPath, path, favorites, sharedWithMe, refresh, revision, starVersion, outstanding, saw]);
  // Something was shared, or stopped being: each row says who has it now, and the list is otherwise as it was, with what's
  // ticked in it.
  useEffect(() => {
    if (linksChanged === 0 || sharedWithMe) return;
    const controller = new AbortController();
    api<Pick<DirectoryListing, "entries">>(favorites ? "/files/favorites?people=true" : `/files?${new URLSearchParams({ path })}`, { signal: controller.signal })
      .then(({ entries: now }) => {
        if (controller.signal.aborted) return;
        const people = new Map(now.map((entry) => [entry.path, entry.people]));
        const said = (entry: LibraryEntry) => (people.has(entry.path) ? { ...entry, people: people.get(entry.path) } : entry);
        setListing((before) => before && { ...before, entries: before.entries.map(said) });
        setSelected((before) => before && said(before));
      })
      // Said the next time the folder's opened.
      .catch(() => {});
    return () => controller.abort();
    // Only for a change made here: what's open is read whole when that's something else.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [linksChanged]);
  // A file asked for from elsewhere, opened once its folder is listed.
  useEffect(() => {
    if (!opening || !listing) return;
    const entry = listing.entries.find((item) => item.path === opening && !item.isDirectory);
    if (entry) {
      setSelected(entry);
      if (!onlyShow) setViewing(entry.path);
    }
    onOpened?.();
  }, [opening, listing, onOpened, onlyShow]);
  useEffect(() => {
    setQuery("");
    setNotice("");
    setProblem("");
  }, [path, rootPath]);

  const term = query.trim();
  // Whatever is still being typed isn't a search yet: it waits for a pause, and a key pressed
  // while one is on its way calls it off.
  useEffect(() => {
    setSearchError("");
    if (!term) {
      setFound(null);
      setSearching(false);
      return;
    }
    setSearching(true);
    const controller = new AbortController();
    const timer = window.setTimeout(() => {
      const listedAt = starVersion();
      api<SearchResults>(`/files/search?${new URLSearchParams({ path, q: term })}`, {
        signal: controller.signal,
      })
        .then((result) => {
          if (!controller.signal.aborted) setFound({ term, results: result, starVersion: listedAt });
        })
        .catch((error: unknown) => {
          if (!controller.signal.aborted)
            setSearchError(
              error instanceof Error ? error.message : "Couldn’t search this folder.",
            );
        })
        .finally(() => {
          if (!controller.signal.aborted) setSearching(false);
        });
    }, 250);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [term, path, rootPath, refresh, revision, starVersion]);

  // By the name of its folder, which is at the top of My files.
  const drive = knownDrive ?? listing?.drive ?? listing?.entries.find((entry) => entry.driveConnected != null)?.name ?? null;
  const folderSizes = useFolderSizes(
    (listing?.entries ?? [])
      // Nothing can be said of what's on a drive that isn't there.
      .filter((entry) => entry.isDirectory && entry.driveConnected !== false)
      .map((entry) => entry.path),
    (folder) => `/files/size?${new URLSearchParams({ path: folder })}`,
  );
  // Folders search found further down are measured too, apart from the ones on screen, so that
  // searching and clearing the search again doesn't start those over.
  const foundSizes = useFolderSizes(
    (term ? (found?.results.entries ?? []) : [])
      .filter((entry) => entry.isDirectory)
      .map((entry) => entry.path),
    (folder) => `/files/size?${new URLSearchParams({ path: folder })}`,
  );
  const measured = (entry: LibraryEntry) =>
    entry.path in folderSizes ? folderSizes[entry.path] : foundSizes[entry.path];
  // A folder's size is whatever has been measured of it so far, which is nothing to start with.
  const sizeOf = (entry: LibraryEntry) =>
    entry.isDirectory ? (measured(entry)?.bytes ?? null) : entry.size;

  function changeSort(value: Sort) {
    if (sort === value) setDescending((current) => !current);
    else {
      setSort(value);
      setDescending(false);
    }
  }
  // What the host found for exactly what's typed is shown whole: it compares more loosely than a
  // browser can. Anything else — what an earlier search found, or until the first one answers, what's
  // in this folder — keeps only what holds every word typed, so a name narrows as soon as it's typed.
  const settled = term && found?.term === term ? found.results.entries : null;
  const words = wordsOf(term);
  const entriesStarVersion = term && found ? found.starVersion : listing?.starVersion ?? 0;
  const entries = (settled ?? ((term ? found?.results : null) ?? listing)?.entries ?? [])
    .filter((entry) => {
      if (settled) return true;
      const name = loose(entry.name);
      return words.every((word) => name.includes(word));
    })
    .sort((a, b) => {
      if (a.isDirectory !== b.isDirectory) return a.isDirectory ? -1 : 1;
      const order =
        sort === "modified"
          ? new Date(a.modifiedAt).getTime() - new Date(b.modifiedAt).getTime()
          : sort === "size"
            ? (sizeOf(a) ?? 0) - (sizeOf(b) ?? 0)
            : sort === "owner" && a.owner?.name !== b.owner?.name
            ? (a.owner?.name ?? "").localeCompare(b.owner?.name ?? "", undefined, { sensitivity: "base" })
            : a.name.localeCompare(b.name, undefined, {
                numeric: true,
                sensitivity: "base",
              });
      return descending ? -order : order;
    });
  const folderCount =
    listing?.entries.filter((entry) => entry.isDirectory).length ?? 0;
  // Everything under this folder, not only what sits in it: a folder counts once its size has
  // been measured, so the totals run upwards as sizes arrive, and say so until they're done.
  const total = { files: 0, bytes: 0, measuring: 0, unmeasured: 0 };
  for (const entry of listing?.entries ?? []) {
    if (entry.driveConnected === false) continue;
    const size = entry.isDirectory
      ? folderSizes[entry.path]
      : { bytes: entry.size ?? 0, files: 1 };
    if (size === undefined) total.measuring++;
    else if (size === null) total.unmeasured++;
    else {
      total.files += size.files;
      total.bytes += size.bytes;
    }
  }
  const counting = total.measuring > 0 && total.files === 0;
  // Every folder failed and nothing sits loose beside them: a 0 would read as an empty folder,
  // when it's only that nothing could be counted.
  const uncounted = !counting && total.unmeasured > 0 && total.files === 0;
  const soFar = total.measuring > 0 ? " so far" : "";
  const SortArrow = descending ? ArrowDown : ArrowUp;
  // Only what is on screen is acted on: a tick a search has hidden isn't something anybody can
  // see they are about to delete.
  const chosen = entries.filter((entry) => checked.has(entry.path));
  // The viewer steps through the files as they're listed, search and order included. The details
  // stay open for a file a search has since hidden, and Preview still opens that one file.
  const listedFiles = entries.filter((entry) => !entry.isDirectory);
  const files =
    viewing !== null &&
    selected?.path === viewing &&
    !selected.isDirectory &&
    !listedFiles.some((entry) => entry.path === viewing)
      ? [selected]
      : listedFiles;
  const viewIndex = viewing === null ? -1 : files.findIndex((entry) => entry.path === viewing);
  /** Shows one file in the viewer, and keeps its details open beside the list once it's closed. */
  function view(index: number | null) {
    const entry = index === null ? null : files[index];
    setViewing(entry?.path ?? null);
    if (entry) setSelected(entry);
  }
  // What's being looked at in the viewer, or could be from the details, and whether it can be had.
  const looking = viewIndex < 0 ? selected : files[viewIndex];
  const taking = !looking || mayTake(looking);
  // Pages, which go back to signing in when the session has ended.
  const pages = useMemo(() => ({ ...filePages(taking), signedOut: onSignedOut }), [taking, onSignedOut]);
  const comments = !looking?.owner ? ownComments : looking.access === "view" ? undefined : personComments;
  // Whether files can be added to the folder that's open, and whether anything listed can be ticked to do something to it.
  const adding = !favorites && !sharedWithMe && mayTake(listing ?? {});
  const tickable = (entry: LibraryEntry) => entry.driveConnected !== false && (sharedWithMe || mayTake(entry));
  const movable = (entry: LibraryEntry) => mayMove(entry) && !moveOf(entry);
  const ticking = entries.some(tickable);
  const allChosen = chosen.length > 0 && chosen.length === entries.filter(tickable).length;
  /** Where something search found is, from the folder searched; nothing when it's right here. A favorite's always said. */
  function foundIn(entry: LibraryEntry) {
    const folder = folderOf(entry.path);
    // Whose it is says where somebody else's is, if it's what they shared.
    if (favorites) return crumbsOf(folder).map((crumb) => crumb.name).join(" › ") || (entry.owner ? "" : nameOf(""));
    if (!term || folder === path) return "";
    return (path ? folder.slice(path.length + 1) : folder).split("/").join(" › ");
  }

  function changeStar(which: string, on: boolean) {
    setProblem("");
    void star(which, on);
  }
  /** Shows a file's details, which is looking at it when it's newly shared. */
  function look(entry: LibraryEntry) {
    setSelected(entry);
    if (!entry.isNew) return;
    saw(entry.path);
    setListing((before) => before && { ...before, entries: before.entries.map((one) => (one.path === entry.path ? { ...one, isNew: false } : one)) });
  }
  /** Takes what somebody shares off the list. They still have it. */
  async function leave(which: LibraryEntry[]) {
    setProblem("");
    setNotice("");
    try {
      for (const entry of which) await leaveSharedFile(entry.path);
      setNotice(`Removed ${describe(which)} from Shared with me.`);
      setChecked(new Set());
    } catch (failure) {
      setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t make that change.");
    } finally {
      setRefresh((value) => value + 1);
      seen.current?.();
    }
  }
  function toggle(entry: LibraryEntry) {
    setNotice("");
    setChecked((current) => {
      const next = new Set(current);
      if (!next.delete(entry.path)) next.add(entry.path);
      return next;
    });
  }
  function toggleAll() {
    setNotice("");
    setChecked(
      allChosen ? new Set() : new Set(entries.filter(tickable).map((entry) => entry.path)),
    );
  }
  function start(action: EditAction, targets: LibraryEntry[]) {
    setNotice("");
    setEdit({ action, entries: targets });
  }
  /** A new folder, starting from a name nothing here has. */
  function newFolder() {
    const taken = new Set(listing?.entries.map((entry) => entry.name.toLocaleLowerCase()));
    let name = "New folder";
    for (let number = 2; taken.has(name.toLocaleLowerCase()); number++) name = `New folder ${number}`;
    setNotice("");
    setEdit({ action: "folder", entries: [], name });
  }

  // Rows picked up here are moving within My files; anything else held over the list is this
  // list's to take only if it carries files from outside the page.
  const holding = (event: DragEvent) =>
    dragged ? "rows" : onDropFiles && adding && event.dataTransfer.types.includes("Files") ? "files" : null;
  /** The folder whose row or path the pointer is on, if it's on one; anywhere else in the list is the folder on screen. */
  const folderUnder = (event: DragEvent): Target | null => {
    const folder = (event.target as Element).closest?.("[data-folder]")?.getAttribute("data-folder");
    return folder == null ? null : { path: folder, name: nameOf(folder) };
  };
  // As in Finder, holding Option copies rather than moves; Ctrl does it on Windows.
  const copies = (event: DragEvent) => event.altKey || event.ctrlKey;
  /**
   * Where rows held here would go. Not the folder on screen, and not one of the rows themselves.
   * Search lists a folder and what is inside it together, so a move also refuses a folder inside
   * one being carried, and a folder everything is already in — dropping there would say it moved.
   */
  const rowsInto = (event: DragEvent) => {
    const under = folderUnder(event);
    if (!under || under.path === path || !dragged?.length) return null;
    // What isn't theirs to take away is only copied, and nothing goes into a folder they can't change.
    if (!copies(event) && !dragged.every(movable)) return null;
    const into = entries.find((entry) => entry.path === under.path);
    if (into && (!mayTake(into) || into.driveConnected === false)) return null;
    if (dragged.some((entry) => entry.path === under.path)) return null;
    if (copies(event)) return under;
    if (
      dragged.some(
        (entry) => entry.isDirectory && under.path.startsWith(`${entry.path}/`),
      )
    )
      return null;
    const parents = dragged.map((entry) => folderOf(entry.path));
    if (parents.every((parent) => parent === under.path)) return null;
    return under;
  };

  function pickUp(event: DragEvent, entry: LibraryEntry) {
    // A ticked row brings everything else ticked with it; any other comes alone.
    const rows = (checked.has(entry.path) ? chosen : [entry]).filter(mayTake);
    event.dataTransfer.effectAllowed = "copyMove";
    // Not every browser starts a drag that carries nothing, though only this page reads it.
    event.dataTransfer.setData(
      "application/x-uncloud-paths",
      JSON.stringify(rows.map((row) => row.path)),
    );
    // What's being carried, by the pointer: a row's own picture would show only one of several.
    const label = document.createElement("div");
    label.className = "drag-label";
    label.textContent = describe(rows);
    label.style.left = `${event.clientX - 12}px`;
    label.style.top = `${event.clientY - 12}px`;
    document.body.append(label);
    event.dataTransfer.setDragImage?.(label, 12, 12);
    window.setTimeout(() => label.remove());
    // Any notice above the list stays until they're dropped: taking it away now would move every
    // row up under the pointer, and they'd land in a folder nobody aimed for.
    setDragged(rows);
  }
  function letGo() {
    depth.current = 0;
    setDropping(false);
    setDropInto(null);
    setDragged(null);
    setCopying(false);
  }
  async function put(rows: LibraryEntry[], into: Target, copy: boolean) {
    const action = copy ? "copy" : "move";
    if (!copy && isOnDrive(into.path, drive)) {
      const leaving = await onComputers(rows, drive);
      if (leaving.length > 0) {
        setNotice("");
        setProblem("");
        setEdit({ action, entries: rows, leaving: { entries: leaving, to: into.path } });
        return;
      }
    }
    setChecked(new Set());
    setNotice("");
    setProblem("");
    setMoving(`${copy ? "Copying" : "Moving"} ${describe(rows)} to ${into.name}…`);
    try {
      const result = await api<{ items?: EditedEntry[]; moving?: FileMove }>(`/files/${action}`, {
        method: "POST",
        body: JSON.stringify({ paths: rows.map((row) => row.path), destination: into.path, ...(!copy && drive && { background: true }) }),
      });
      if (result.moving) {
        follow(result.moving);
        return;
      }
      setNotice(summarize({ action, entries: rows }, into.path, result.items ?? []));
      onChanged();
    } catch (failure) {
      setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t make that change.");
    } finally {
      setMoving("");
    }
  }

  function drop(event: DragEvent) {
    const kind = holding(event);
    if (kind === "rows") {
      event.preventDefault();
      const into = rowsInto(event);
      const rows = dragged!;
      letGo();
      if (into) void put(rows, into, copies(event));
      return;
    }
    if (kind !== "files" || !onDropFiles) return;
    event.preventDefault();
    letGo();
    setNotice("");
    setProblem("");
    const into = folderUnder(event)?.path ?? path;
    // Taken during the drop itself: a browser only lets a dropped folder be read while it happens.
    const picking = pickedFromDrop(event.dataTransfer);
    void picking
      .then((picked) => onDropFiles(into, picked))
      .catch((failure: unknown) =>
        setProblem(failure instanceof Error ? failure.message : "Those files couldn’t be added."),
      );
  }
  const here = dropInto?.name ?? nameOf(path);
  const banner = dragged
    ? dropInto
      ? `${copying ? "Copy" : "Move"} ${describe(dragged)} to ${dropInto.name}`
      : `Drop on a folder to ${copying ? "copy" : "move"} ${dragged.length === 1 ? "it" : "them"} there`
    : `Drop to add to ${here}`;

  return (
    <>
      <div className="page-heading">
        <div className="page-title">
          <h1>{favorites ? "Favorites" : sharedWithMe ? "Shared with me" : nameOf(path)}</h1>
          {path && listing && (
            <StarButton name={nameOf(path)} on={starred({ path, favorite: listing.favorite }, listing.starVersion)} size={22} onStar={(on) => changeStar(path, on)} />
          )}
          {listing?.owner && (
            <>
              <Whose owner={listing.owner} />
              {listing.access === "view" && (
                <span className="private-chip">
                  <Eye size={15} />
                  View only
                </span>
              )}
            </>
          )}
          {!path && !favorites && !sharedWithMe && (
            <span className="private-chip">
              <Lock size={15} />
              Private
            </span>
          )}
          {listing?.drive && listing.drive === path && <span className="private-chip">Not synced to computers</span>}
        </div>
        {adding && (
          <div className="heading-actions">
            <button
              className="button secondary refresh-button"
              onClick={() => setRefresh((value) => value + 1)}
              disabled={loading}
              aria-label="Refresh"
              title="Refresh"
            >
              <RefreshCw size={16} className={loading ? "spin" : ""} />
            </button>
            <button
              className="button secondary new-folder-button"
              onClick={newFolder}
              disabled={loading || !!error}
              aria-label="New folder"
              title="New folder"
            >
              <FolderPlus size={16} />
              <span>New folder</span>
            </button>
            {/* Into the folder that's open: from this device, a cloud service, or an export. */}
            <button className="button primary add-files-button" onClick={onAdd} aria-label="Add files" title="Add files">
              <Plus size={16} />
              <span>Add files</span>
            </button>
          </div>
        )}
      </div>
      {status}
      {!favorites && !sharedWithMe && (
        <div className="library-summary">
          <span>
            <FolderOpen size={18} />
            {loading
              ? "Reading your folder…"
              : `${folderCount} ${folderCount === 1 ? "folder" : "folders"}`}
          </span>
          <span>
            {loading || uncounted
              ? "—"
              : counting
                ? "Counting files…"
                : `${total.files.toLocaleString()} ${total.files === 1 ? "file" : "files"}${soFar}`}
          </span>
          <span>
            {loading || uncounted
              ? "—"
              : counting
                ? "Measuring…"
                : `${formatSize(total.bytes)} in files${soFar}`}
          </span>
          {!loading && total.unmeasured > 0 && (
            <span className="summary-unmeasured">
              {`${total.unmeasured} ${total.unmeasured === 1 ? "folder" : "folders"} couldn’t be measured`}
            </span>
          )}
        </div>
      )}
      <div className="browser-layout">
        <section
          className={`file-panel${dropping ? " dropping" : ""}${favorites ? " favorites" : ""}${sharedWithMe ? " shared-files" : ""}`}
          aria-label={favorites ? "Favorites" : sharedWithMe ? "Shared with me" : "File browser"}
          aria-busy={loading || searching}
          onDragEnter={(event) => {
            const kind = holding(event);
            if (!kind) return;
            event.preventDefault();
            depth.current++;
            if (kind === "files") setDropping(true);
          }}
          onDragOver={(event) => {
            const kind = holding(event);
            if (!kind) return;
            let under: Target | null;
            if (kind === "rows") {
              under = rowsInto(event);
              setCopying(copies(event));
              // Anywhere but a folder they can go into, letting go does nothing, and the pointer says so.
              if (!under) {
                setDropInto(null);
                return;
              }
              event.preventDefault();
              event.dataTransfer.dropEffect = copies(event) ? "copy" : "move";
            } else {
              event.preventDefault();
              event.dataTransfer.dropEffect = "copy";
              under = folderUnder(event);
            }
            setDropInto((current) => (current?.path === under?.path ? current : under));
          }}
          onDragLeave={(event) => {
            if (!holding(event)) return;
            depth.current = Math.max(0, depth.current - 1);
            if (depth.current > 0) return;
            setDropping(false);
            setDropInto(null);
          }}
          onDrop={drop}
        >
          {/* The rows stay in sight, so the one being dropped on can be seen to light up. */}
          {(dropping || dragged) && (
            <div className="drop-banner" aria-hidden="true">
              {dragged ? (
                copying ? <Copy size={16} /> : <FolderInput size={16} />
              ) : (
                <Upload size={16} />
              )}
              <span>{banner}</span>
            </div>
          )}
          {!favorites && !sharedWithMe && (
            <div className="file-toolbar">
              {/* Each folder above this one is somewhere to drop things too. */}
              <nav aria-label="Folder path" className="breadcrumbs">
                <button
                  data-folder={path && !isShared(path) ? "" : undefined}
                  className={path && dropInto?.path === "" ? "drop-target" : undefined}
                  onClick={() => (isShared(path) ? onShowShared?.() : navigate(""))}
                >
                  {rootOf(path)}
                </button>
                {crumbsOf(path)
                  .map(({ name: part, path: folder }, index, parts) => {
                    const current = index === parts.length - 1;
                    return (
                      <span key={index}>
                        <ChevronRight size={14} />
                        <button
                          aria-current={current ? "location" : undefined}
                          data-folder={current ? undefined : folder}
                          className={!current && dropInto?.path === folder ? "drop-target" : undefined}
                          onClick={() => navigate(folder)}
                        >
                          {part}
                        </button>
                      </span>
                    );
                  })}
              </nav>
              <div className="search-input">
                {searching ? <RefreshCw size={16} className="spin" /> : <Search size={16} />}
                <input
                  type="search"
                  aria-label="Search this folder and the folders in it"
                  placeholder={`Search ${nameOf(path)}…`}
                  value={query}
                  onChange={(event) => setQuery(event.target.value)}
                />
              </div>
            </div>
          )}
          {chosen.length > 0 && !moving ? (
            <div
              className="selection-bar"
              role="toolbar"
              aria-label="Selected items"
            >
              <span>{chosen.length} selected</span>
              <div className="selection-actions">
                {chosen.some(moveOf) && (
                  <button
                    className="row-action"
                    onClick={() => {
                      const ids = new Set(chosen.map((entry) => moveOf(entry)?.id).filter((id) => id !== undefined));
                      setChecked(new Set());
                      void Promise.all([...ids].map(stop)).catch((failure: unknown) =>
                        setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t make that change."),
                      );
                    }}
                  >
                    <X size={15} />
                    Stop moving
                  </button>
                )}
                {chosen.every(mayTake) && (
                  <button
                    className="row-action"
                    onClick={() => start("copy", chosen)}
                  >
                    <Copy size={15} />
                    Copy to…
                  </button>
                )}
                {chosen.every(movable) && (
                  <button
                    className="row-action"
                    onClick={() => start("move", chosen)}
                  >
                    <FolderInput size={15} />
                    Move to…
                  </button>
                )}
                {chosen.every((entry) => !entry.owner) && (
                  <button
                    className="row-action"
                    onClick={() => {
                      setNotice("");
                      setSharing({ kind: "files", entries: chosen });
                    }}
                  >
                    <UsersRound size={15} />
                    Share…
                  </button>
                )}
                {/* One name at a time: there is no one new name for several things. */}
                {chosen.length === 1 && chosen.every(movable) && (
                  <button
                    className="row-action"
                    onClick={() => start("rename", chosen)}
                  >
                    <Pencil size={15} />
                    Rename…
                  </button>
                )}
                {chosen.every(movable) && (
                  <button
                    className="row-action danger"
                    onClick={() => start("delete", chosen)}
                  >
                    <Trash2 size={15} />
                    Delete
                  </button>
                )}
                {chosen.every((entry) => entry.leaves) && (
                  <button className="row-action danger" onClick={() => void leave(chosen)}>
                    <CircleMinus size={15} />
                    Remove from Shared with me
                  </button>
                )}
                <button
                  className="icon-button"
                  aria-label="Clear selection"
                  onClick={() => setChecked(new Set())}
                >
                  <X size={16} />
                </button>
              </div>
            </div>
          ) : moving ? (
            <div className="edit-notice" role="status">
              <RefreshCw size={16} className="spin" />
              <span>{moving}</span>
            </div>
          ) : problem || failed ? (
            <div className="edit-notice failed" role="alert">
              <TriangleAlert size={16} />
              <span>{problem || `Couldn’t move ${calledAll(failed!.paths)} to ${failed!.to}. ${failed!.error}`}</span>
              <button
                className="icon-button"
                aria-label="Dismiss"
                onClick={() => {
                  if (problem) setProblem("");
                  else void stop(failed!.id).catch(() => {});
                }}
              >
                <X size={16} />
              </button>
            </div>
          ) : (
            notice && (
              <div className="edit-notice" role="status">
                <CircleCheck size={16} />
                <span>{notice}</span>
                <button
                  className="icon-button"
                  aria-label="Dismiss"
                  onClick={() => setNotice("")}
                >
                  <X size={16} />
                </button>
              </div>
            )
          )}
          {error ? (
            <div className="empty-state" role="alert">
              {favorites ? <Star size={36} /> : sharedWithMe ? <Users size={36} /> : <FolderOpen size={36} />}
              <h2>{favorites ? "Couldn’t open your favorites" : sharedWithMe ? "Couldn’t open Shared with me" : "Couldn’t open this folder"}</h2>
              <p>{error}</p>
              <div className="empty-actions">
                <button
                  className="button secondary"
                  onClick={() => setRefresh((value) => value + 1)}
                >
                  Try again
                </button>
                {path && (
                  <button
                    className="button secondary"
                    onClick={() => (isShared(path) ? onShowShared?.() : navigate(""))}
                  >
                    Back to {rootOf(path)}
                  </button>
                )}
              </div>
            </div>
          ) : loading ? (
            <div className="file-loading" role="status">
              <RefreshCw className="spin" size={23} />
              <span>Opening your files…</span>
            </div>
          ) : term && searchError && entries.length === 0 ? (
            <div className="empty-state" role="alert">
              <Search size={36} />
              <h2>Couldn’t search {nameOf(path)}</h2>
              <p>{searchError}</p>
              <div className="empty-actions">
                <button
                  className="button secondary"
                  onClick={() => setRefresh((value) => value + 1)}
                >
                  Try again
                </button>
                <button className="button secondary" onClick={() => setQuery("")}>
                  Clear search
                </button>
              </div>
            </div>
          ) : term && searching && entries.length === 0 ? (
            <div className="file-loading" role="status">
              <RefreshCw className="spin" size={23} />
              <span>Searching {nameOf(path)}…</span>
            </div>
          ) : entries.length === 0 && favorites ? (
            <div className="empty-state">
              <Star size={38} />
              <h2>No favorites yet</h2>
            </div>
          ) : entries.length === 0 && sharedWithMe ? (
            <div className="empty-state">
              <Users size={38} />
              <h2>Nothing’s shared with you yet</h2>
            </div>
          ) : entries.length === 0 ? (
            <div className="empty-state">
              <FolderOpen size={38} />
              <h2>
                {term
                  ? "Nothing found"
                  : path
                    ? "This folder is empty"
                    : "Nothing here yet"}
              </h2>
              {(term || !path) && (
                <p>
                  {term
                    ? `Nothing in ${nameOf(path)} or its subfolders matches that. Try fewer letters or another word.`
                    : "Add files from this device, Dropbox or a drive. Only you can see them."}
                </p>
              )}
              {term ? (
                <button
                  className="button secondary"
                  onClick={() => setQuery("")}
                >
                  Clear search
                </button>
              ) : (
                !path && (
                  <button className="button primary" onClick={onAdd}>
                    <Plus size={16} />
                    Add files
                  </button>
                )
              )}
            </div>
          ) : (
            <div className="table-scroll">
              <table>
                <thead>
                  <tr>
                    {(sharedWithMe ? (["name", "owner", "modified", "size"] as const) : (["name", "modified", "size"] as const)).map((value) => {
                      const sortButton = (
                        <button onClick={() => changeSort(value)}>
                          {SORTS[value]}
                          {sort === value && <SortArrow size={13} />}
                        </button>
                      );
                      return (
                        <th
                          key={value}
                          scope="col"
                          aria-sort={
                            sort === value
                              ? descending
                                ? "descending"
                                : "ascending"
                              : "none"
                          }
                        >
                          {value === "name" ? (
                            <div className="name-head">
                              {ticking && (
                                <input
                                  type="checkbox"
                                  className="check-box"
                                  aria-label="Select everything shown"
                                  checked={allChosen}
                                  ref={(box) => {
                                    if (box)
                                      box.indeterminate =
                                        chosen.length > 0 && !allChosen;
                                  }}
                                  onChange={toggleAll}
                                />
                              )}
                              {sortButton}
                            </div>
                          ) : (
                            sortButton
                          )}
                        </th>
                      );
                    })}
                    <th scope="col">
                      <span className="sr-only">Actions</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {entries.map((entry) => {
                    // The same name can turn up in more than one folder. The label is what a screen
                    // reader hears, and it replaces the location written under the name.
                    const where = foundIn(entry);
                    const called = where ? `${entry.name}, in ${where}` : entry.name;
                    // Beside one's own, whose it is. On Shared with me that has a column, and is under the name only where
                    // there's no room for one; in a folder somebody shares it's said over them all.
                    const whose = favorites || sharedWithMe ? entry.owner : null;
                    const away = entry.driveConnected === false;
                    const onItsWay = moveOf(entry);
                    return (
                    <tr
                      key={entry.path}
                      data-path={entry.path}
                      data-folder={entry.isDirectory && !away ? entry.path : undefined}
                      // Picked up to put in a folder here or above, as a Move to… or Copy to… would.
                      draggable={!moving && !sharedWithMe && mayTake(entry) && entry.driveConnected == null && !onItsWay}
                      onDragStart={(event) => pickUp(event, entry)}
                      onDragEnd={letGo}
                      className={
                        dropInto?.path === entry.path
                          ? "drop-target"
                          : selected?.path === entry.path ||
                              checked.has(entry.path)
                            ? "selected"
                            : away
                              ? "away"
                              : ""
                      }
                    >
                      <td>
                        <div className="name-cell">
                          {ticking && (
                            <label className="check">
                              <input
                                type="checkbox"
                                className="check-box"
                                aria-label={`Select ${called}`}
                                checked={checked.has(entry.path)}
                                disabled={!tickable(entry)}
                                onChange={() => toggle(entry)}
                              />
                            </label>
                          )}
                          <button
                            className="file-name"
                            disabled={away}
                            aria-label={
                              entry.isDirectory
                                ? away
                                  ? `${called}, drive not connected`
                                  : `Open ${called}${onItsWay ? `, ${movingTo(onItsWay)}` : ""}`
                                : `Details for ${called}`
                            }
                            onClick={() =>
                              entry.isDirectory
                                ? navigate(entry.path)
                                : look(entry)
                            }
                          >
                            <span
                              className={`file-icon ${entry.isDirectory ? "directory" : ""}`}
                            >
                              <FileIcon entry={entry} />
                            </span>
                            {entry.isNew && <NewMark />}
                            {away ? (
                              <span className="found-name">
                                <span>{entry.name}</span>
                                <span className="row-status warn">
                                  <TriangleAlert size={13} /> Drive not connected
                                </span>
                              </span>
                            ) : onItsWay ? (
                              <span className="found-name">
                                <span>{entry.name}</span>
                                <span className="row-status">{movingTo(onItsWay)}</span>
                              </span>
                            ) : where || whose ? (
                              <span className="found-name">
                                <span>{entry.name}</span>
                                <span className="found-where">
                                  {whose && <Whose owner={whose} />}
                                  {where && (
                                    <span className="found-in">
                                      <bdi>{where}</bdi>
                                    </span>
                                  )}
                                </span>
                              </span>
                            ) : (
                              <span>{entry.name}</span>
                            )}
                            {entry.people && entry.people.length > 0 && (
                              <UsersRound
                                size={15}
                                className="shared-mark"
                                aria-label={`Shared with ${nameTogether(entry.people)}`}
                              >
                                <title>{`Shared with ${nameTogether(entry.people)}`}</title>
                              </UsersRound>
                            )}
                            {shared.has(entry.path) && (
                              <Link2
                                size={15}
                                className="shared-mark"
                                aria-label="Shared by link"
                              >
                                <title>Shared by link</title>
                              </Link2>
                            )}
                          </button>
                          {!away && <StarButton name={called} on={starred(entry, entriesStarVersion)} onStar={(on) => changeStar(entry.path, on)} />}
                        </div>
                      </td>
                      {sharedWithMe && <td className="owner-cell">{entry.owner && <Whose owner={entry.owner} />}</td>}
                      <td className="date-cell">
                        {!away && dateFormat.format(new Date(entry.modifiedAt))}
                      </td>
                      <td className="size-cell">
                        {away ? null : entry.isDirectory && measured(entry) === undefined ? (
                          <span className="measuring" title="Measuring…">
                            …
                          </span>
                        ) : (
                          formatSize(sizeOf(entry))
                        )}
                      </td>
                      <td className="action-cell">
                        {away ? null : entry.isDirectory ? (
                          <button
                            className="icon-button"
                            aria-label={`Browse ${called}`}
                            onClick={() => navigate(entry.path)}
                          >
                            <ChevronRight size={17} />
                          </button>
                        ) : (
                          mayTake(entry) && (
                            <a
                              className="icon-button"
                              href={downloadUrl(entry.path)}
                              download
                              aria-label={`Download ${called}`}
                            >
                              <ArrowDownToLine size={17} />
                            </a>
                          )
                        )}
                      </td>
                    </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
          <div className="file-footer">
            <span>
              {loading
                ? "Reading folder"
                : error
                  ? "Folder unavailable"
                  : term
                    ? searching
                      ? "Searching…"
                      : searchError ||
                        `${entries.length} ${entries.length === 1 ? "match" : "matches"}`
                    : `${entries.length} ${entries.length === 1 ? "item" : "items"}`}
            </span>
            <span>
              {term
                ? !searching && found?.term === term && found.results?.complete === false
                  ? `Showing the first ${found.results.entries.length}. Type more of the name to narrow it down.`
                  : ""
                : listing?.skippedCount
                  ? `${listing.skippedCount} item${listing.skippedCount === 1 ? "" : "s"} can’t be shown here`
                  : ""}
            </span>
          </div>
        </section>
        {selected && (
          <aside className="details-panel" aria-label="File details" ref={details}>
            <div className="details-header">
              <span>FILE DETAILS</span>
              <button
                className="icon-button"
                aria-label="Close file details"
                onClick={() => setSelected(null)}
              >
                <X size={17} />
              </button>
            </div>
            <DetailsPicture
              key={selected.path}
              entry={selected}
              onOpen={() => setViewing(selected.path)}
            />
            <h2>{selected.name}</h2>
            <dl>
              <dt>Size</dt>
              <dd>{formatSize(selected.size)}</dd>
              <dt>Modified</dt>
              <dd>{new Date(selected.modifiedAt).toLocaleString()}</dd>
              {selected.owner && (
                <>
                  <dt>Shared by</dt>
                  <dd>{selected.owner.name}</dd>
                </>
              )}
              <dt>Location</dt>
              <dd className="detail-path">{readable(selected.path)}</dd>
            </dl>
            <div className="details-buttons">
              {selected.preview && (
                <button
                  className="button secondary"
                  onClick={() => setViewing(selected.path)}
                >
                  <Eye size={16} />
                  {selected.preview === "page" ? "Open" : "Preview"}
                </button>
              )}
              {mayTake(selected) && (
                <a
                  className="button primary"
                  href={downloadUrl(selected.path)}
                  download
                >
                  <ArrowDownToLine size={16} />
                  Download file
                </a>
              )}
            </div>
            <div className="details-actions">
              {!selected.owner && (
                <button
                  className="row-action"
                  onClick={() => setSharing({ kind: "files", entries: [selected] })}
                >
                  <UsersRound size={15} />
                  {shared.has(selected.path) || selected.people?.length ? "Shared…" : "Share…"}
                </button>
              )}
              {mayTake(selected) && (
                <button
                  className="row-action"
                  onClick={() => start("copy", [selected])}
                >
                  <Copy size={15} />
                  Copy to…
                </button>
              )}
              {movable(selected) && (
                <>
                  <button
                    className="row-action"
                    onClick={() => start("move", [selected])}
                  >
                    <FolderInput size={15} />
                    Move to…
                  </button>
                  <button
                    className="row-action"
                    onClick={() => start("rename", [selected])}
                  >
                    <Pencil size={15} />
                    Rename…
                  </button>
                  <button
                    className="row-action danger"
                    onClick={() => start("delete", [selected])}
                  >
                    <Trash2 size={15} />
                    Delete
                  </button>
                </>
              )}
              {selected.leaves && (
                <button className="row-action danger" onClick={() => void leave([selected])}>
                  <CircleMinus size={15} />
                  Remove from Shared with me
                </button>
              )}
            </div>
          </aside>
        )}
      </div>
      <Viewer
        files={files}
        index={viewIndex < 0 ? null : viewIndex}
        onIndex={view}
        src={(entry) => fileUrl(entry.path)}
        download={taking ? (entry) => downloadUrl(entry.path) : null}
        pages={pages}
        comments={comments}
      />
      {sharing && (
        <ShareWith
          what={sharing}
          isAdmin={isAdmin}
          onClose={() => setSharing(null)}
          onChanged={() => setLinksChanged((value) => value + 1)}
          onShowLinks={() => {
            setSharing(null);
            onShowLinks?.();
          }}
          onOpenSettings={
            onOpenSettings &&
            (() => {
              setSharing(null);
              onOpenSettings();
            })
          }
        />
      )}
      <EditDialog
        edit={edit}
        from={path}
        drive={drive}
        sizeOf={sizeOf}
        onMoving={(move) => {
          setEdit(null);
          setChecked(new Set());
          setNotice("");
          follow(move);
        }}
        shared={edit?.action === "delete" && sharesAny(edit.entries)}
        onClose={() => setEdit(null)}
        onDone={(summary) => {
          setEdit(null);
          setChecked(new Set());
          setNotice(summary);
          onChanged();
        }}
      />
    </>
  );
}

/** Makes a file or folder a favorite, or lets it go: gold once it is one. On a row, it waits for the pointer until then. */
function StarButton({
  name,
  on,
  size = 18,
  onStar,
}: {
  name: string;
  on: boolean;
  size?: number;
  onStar: (on: boolean) => void;
}) {
  return (
    <button
      className="icon-button star-button"
      aria-label={`Favorite ${name}`}
      title="Favorite"
      aria-pressed={on}
      onClick={() => onStar(!on)}
    >
      <Star size={size} fill={on ? "currentColor" : "none"} />
    </button>
  );
}

/**
 * The file itself at the top of its details, when it's a picture or a video this browser can draw;
 * otherwise an icon for its kind. Either way, what can be shown opens in the viewer from here.
 */
function DetailsPicture({ entry, onOpen }: { entry: LibraryEntry; onOpen: () => void }) {
  const [broken, setBroken] = useState(false);
  const icon = (
    <div className="details-icon">
      <FileIcon entry={entry} />
    </div>
  );
  if (broken || (entry.preview !== "image" && entry.preview !== "video")) return icon;
  const src = fileUrl(entry.path);
  return (
    <button className="details-preview" aria-label={`Preview ${entry.name}`} onClick={onOpen}>
      {entry.preview === "image" ? (
        <img src={src} alt="" onError={() => setBroken(true)} />
      ) : (
        // Its first frame, as a still: Safari draws nothing until it's told where to start.
        <video src={`${src}#t=0.1`} preload="metadata" muted playsInline onError={() => setBroken(true)} />
      )}
    </button>
  );
}
