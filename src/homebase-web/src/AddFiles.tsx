import { useCallback, useEffect, useRef, useState } from "react";
import type { ChangeEvent, DragEvent, FormEvent, ReactNode } from "react";
import {
  ArrowLeft,
  ArrowUpRight,
  BookOpenText,
  ChevronRight,
  Cloud,
  CloudDownload,
  File,
  FileArchive,
  Folder,
  FolderOpen,
  HardDrive,
  Laptop,
  LoaderCircle,
  Lock,
  MonitorSmartphone,
  NotebookPen,
  Plus,
  RotateCcw,
  Upload,
  Usb,
  Users,
  X,
} from "lucide-react";
import { api, formatSize, nameTogether, DROPBOX, EVERNOTE, EXPORT_PLACES, GOOGLE, ICLOUD, NOTION } from "./api";
import type { FolderSize } from "./api";
import { useFolderSizes } from "./folderSizes";
import type { FolderSizes } from "./folderSizes";
import { isOnDrive } from "./sharedFiles";
import { spaceLevel } from "./StorageMeter";
import { pickedFrom, pickedFromDrop } from "./Uploads";
import type { Picked } from "./Uploads";
import type {
  ImportAccount,
  ImportJob,
  ImportPlace,
  ImportSources,
  PlaceKind,
  SourceEntry,
  StorageReport,
  SuggestedPlace,
} from "./api";

/**
 * Services that can't be signed in to but let people download everything as zip files, by the id
 * the server knows each by, with what to say under its name.
 */
const EXPORTS: Record<string, { detail: string }> = {
  [ICLOUD]: { detail: "Photos and iCloud Drive, downloaded from Apple" },
  [GOOGLE]: { detail: "Google Photos and Drive, downloaded from Google" },
  [NOTION]: { detail: "Pages you export from Notion" },
};

/** Somewhere the dialog can be looking. */
type Where =
  | { at: "start" }
  | { at: "computer" }
  | { at: "device" }
  | { at: "shared" }
  | { at: "account"; id: string }
  | { at: "place"; id: string }
  | { at: "evernote" }
  | { at: "export"; id: string };

/** One step into a folder, by the name a person knows it by and the path the source knows. */
interface Step {
  name: string;
  path: string;
}

interface Props {
  /** Whether an import is already going, since only one runs at a time. */
  importing: boolean;
  /** Whether files are already on their way from this device, which more from it will follow. */
  uploading: boolean;
  /** The folder that's open, which is where files from this device go. */
  folder: string;
  /** Whether that's somebody else's, where nothing can be brought in from anywhere else. */
  deviceOnly?: boolean;
  /** Room left on the drive, said up front so nobody picks something that can't fit. */
  storage: StorageReport | null;
  onStarted: (job: ImportJob) => void;
  /** Starts sending files from this device, and settles once Uncloud has agreed to take them. */
  onUpload: (picked: Picked[]) => Promise<void>;
  /**
   * Sends Evernote export files to where Evernote's notes are brought in from, and brings the notes
   * home once they're there. Settles once Uncloud has agreed to take them.
   */
  onUploadEvernote: (picked: Picked[]) => Promise<void>;
  /**
   * Sends the zips an export came in to that export's folder, and brings what's in them home once
   * they're all there. Settles once Uncloud has agreed to take them.
   */
  onUploadExport: (id: string, picked: Picked[]) => Promise<void>;
  /**
   * How a sign-in that has just come back from Dropbox went: "connected", "denied" or "failed",
   * and null when this wasn't opened by one. Landing on the list of places with no word either way
   * reads as nothing having happened, which is the one thing a finished sign-in must not look like.
   */
  arrivedFromDropbox: string | null;
  /** Where somebody asked to add from, rather than starting at the list of places. */
  from?: "evernote" | "notion" | null;
}

function PlaceIcon({ kind, size = 19 }: { kind: PlaceKind; size?: number }) {
  if (kind === "drive") return <Usb size={size} strokeWidth={1.6} />;
  if (kind === "cloud") return <Cloud size={size} strokeWidth={1.6} />;
  return <Folder size={size} strokeWidth={1.6} fill="currentColor" fillOpacity={0.14} />;
}

function describeSize(size: FolderSize): string {
  return `${formatSize(size.bytes)} · ${size.files.toLocaleString()} ${size.files === 1 ? "file" : "files"}`;
}

/** A folder's size and how many files it holds, once measured; until then, that it's being measured. */
function describeFolder(size: FolderSize | null | undefined): string {
  if (size === undefined) return "Folder · measuring…";
  if (size === null) return "Folder";
  return describeSize(size);
}

/** What a place says about something, with its size once that's known. */
function withSize(detail: string, size: FolderSize | null | undefined): string {
  return size ? `${detail} · ${formatSize(size.bytes)}` : detail;
}

/** What some of a folder's entries hold together, as far as it's known yet. */
interface Total extends FolderSize {
  /** Folders among them still being measured, whose share isn't counted yet. */
  measuring: number;
  /** Folders among them that couldn't be measured, and so never will be counted. */
  unmeasured: number;
}

/**
 * Adds up files and folders the way an import counts them, so the total is what adding them
 * would bring: hidden entries stay behind, so they aren't counted. A folder counts once its size
 * arrives, so the total runs upwards as they do.
 */
function addUp(entries: SourceEntry[], sizes: FolderSizes): Total {
  const total = { bytes: 0, files: 0, measuring: 0, unmeasured: 0 };
  for (const entry of entries) {
    if (entry.name.startsWith(".")) continue;
    const size = entry.isFolder ? sizes[entry.path] : { bytes: entry.size ?? 0, files: 1 };
    if (size === undefined) total.measuring++;
    else if (size === null) total.unmeasured++;
    else {
      total.bytes += size.bytes;
      total.files += size.files;
    }
  }
  return total;
}

function describeTotal(total: Total): string {
  if (total.measuring > 0 && total.files === 0) return "Measuring…";
  let text = describeSize(total);
  if (total.measuring > 0) text += " so far · measuring…";
  if (total.unmeasured > 0)
    text += ` · ${total.unmeasured} ${total.unmeasured === 1 ? "folder" : "folders"} couldn’t be measured`;
  return text;
}

/**
 * Whether the host's own folders are offered. Sitting at the host, the computer in front of somebody
 * is "This device" already, and a second card for the same machine reads as two different places.
 */
function hostOffered(sources: ImportSources): boolean {
  return sources.canAddFolders && !sources.atTheComputer;
}

/**
 * The one way files get into somebody's space. Every source — the computer Uncloud runs on, an
 * online account, a folder somebody shared — is browsed the same way and added the same way; the
 * only difference is that an online account has to be signed in to first.
 */
export default function AddFiles({
  importing,
  uploading,
  folder: openFolder,
  deviceOnly = false,
  storage,
  onStarted,
  onUpload,
  onUploadEvernote,
  onUploadExport,
  arrivedFromDropbox,
  from = null,
}: Props) {
  const [sources, setSources] = useState<ImportSources | null>(null);
  // Straight back to the account they signed in to, rather than the list of places they started
  // from: coming back to the beginning reads as having got nowhere.
  const [where, setWhere] = useState<Where>(() =>
    arrivedFromDropbox
      ? { at: "account", id: DROPBOX }
      : from === "evernote"
        ? { at: "evernote" }
        : from === "notion"
          ? { at: "export", id: NOTION }
          : { at: deviceOnly ? "device" : "start" },
  );
  const [trail, setTrail] = useState<Step[]>([]);
  const [entries, setEntries] = useState<SourceEntry[] | null>(null);
  // What's ticked in the folder on screen, by path. Choosing is one folder at a time: moving
  // anywhere else starts afresh, so nothing ticked is ever out of sight.
  const [ticked, setTicked] = useState<ReadonlySet<string>>(() => new Set());
  const [busy, setBusy] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [arrivalError] = useState(() =>
    arrivedFromDropbox === "denied"
      ? "Dropbox wasn’t connected, because the sign-in was cancelled. Press Connect to try again."
      : arrivedFromDropbox === "failed"
        ? "Dropbox couldn’t be connected. Press Connect to try again."
        : "",
  );
  // A sign-in Dropbox has nowhere to return: waiting for the code to be brought back by hand. The
  // address is kept so the card can always offer it — a tab that was blocked, or closed by mistake,
  // must not leave somebody holding a form with nothing to fill it from.
  const [pasting, setPasting] = useState<{ url: string; opened: boolean } | null>(null);
  const [code, setCode] = useState("");
  const [typing, setTyping] = useState(false);
  const [typedPath, setTypedPath] = useState("");

  const load = useCallback(async () => {
    try {
      const latest = await api<ImportSources>("/imports/sources");
      setSources(latest);
      return latest;
    } catch (problem: unknown) {
      setError(problem instanceof Error ? problem.message : "Couldn’t reach Uncloud.");
      return null;
    }
  }, []);

  useEffect(() => {
    // Coming back from signing in to Dropbox means Dropbox is what they were doing.
    const outcome = new URLSearchParams(window.location.search).get("dropbox");
    if (outcome) {
      setNotice(
        outcome === "connected"
          ? "Dropbox is connected. Choose what to add."
          : outcome === "denied"
            ? "Dropbox sign-in was cancelled."
            : "Dropbox sign-in didn’t finish. Try again.",
      );
      window.history.replaceState(null, "", window.location.pathname + window.location.hash);
    }
    // Otherwise it always opens on the list of places, never the one used last time: Add files is
    // a question of where the files are, and the answer differs from one time to the next.
    void load().then((latest) => {
      if (latest && outcome) setWhere({ at: "account", id: "dropbox" });
    });
  }, [load]);

  const place = sources?.places.find((candidate) => candidate.id === (where.at === "place" ? where.id : ""));
  const account = sources?.accounts.find((candidate) => candidate.id === (where.at === "account" ? where.id : ""));
  const exported = sources?.exports?.find((candidate) => candidate.id === (where.at === "export" ? where.id : ""));
  // Said only once the account agrees it is signed in. The callback's word and the account's own
  // state should never differ, and saying "signed in" above a button asking them to sign in would
  // be worse than saying nothing — the folders underneath are the real confirmation anyway.
  const arrivalNotice =
    arrivedFromDropbox === "connected" && account?.connected
      ? "Uncloud is signed in to Dropbox."
      : "";
  const shared = sources?.places.filter((candidate) => !candidate.mine) ?? [];
  const mine = sources?.places.filter((candidate) => candidate.mine) ?? [];
  // The id the server knows this source by, when it is somewhere with files to list.
  const sourceId =
    where.at === "place"
      ? where.id
      : where.at === "account" && account?.connected
        ? where.id
        : where.at === "evernote"
          ? EVERNOTE
          : where.at === "export" && exported
            ? where.id
            : null;
  // Read after an await, so a forget that returns once this place is no longer on screen can tell.
  const sourceNow = useRef(sourceId);
  sourceNow.current = sourceId;

  // Listing whatever folder is being looked at, whenever that changes — or when what the place holds
  // may have been laid out afresh, which `relist` asks for.
  const folder = trail.at(-1)?.path ?? "";
  const [listing, relist] = useState(0);
  useEffect(() => {
    setTicked(new Set());
    if (!sourceId) return;
    if (where.at === "place" && place && !place.available) return;
    const controller = new AbortController();
    setEntries(null);
    setError("");
    api<SourceEntry[]>(
      `/imports/sources/${encodeURIComponent(sourceId)}/files?${new URLSearchParams({ path: folder })}`,
      { signal: controller.signal },
    )
      .then((listed) => {
        if (!controller.signal.aborted) setEntries(listed);
      })
      .catch((problem: unknown) => {
        if (!controller.signal.aborted)
          setError(problem instanceof Error ? problem.message : "Couldn’t open this folder.");
      });
    return () => controller.abort();
  }, [sourceId, folder, where.at, place, listing]);

  // What came in from here and has been deleted or moved since. Uncloud still remembers bringing it,
  // so adding again leaves it out — which somebody who deleted it to start over needs to be told.
  const [gone, setGone] = useState<(FolderSize & { source: string }) | null>(null);
  useEffect(() => {
    setGone(null);
    if (!sourceId) return;
    if (where.at === "place" && place && !place.available) return;
    const controller = new AbortController();
    api<FolderSize>(`/imports/sources/${encodeURIComponent(sourceId)}/gone`, { signal: controller.signal })
      .then((size) => {
        if (!controller.signal.aborted) setGone({ ...size, source: sourceId });
      })
      // Only ever something extra to say: the place lists and adds the same without it.
      .catch(() => undefined);
    return () => controller.abort();
  }, [sourceId, where.at, place]);

  // Online, measuring a folder is a listing of everything under it, so fewer at once. The folder
  // being looked at goes first, since its total is what adding all of it would bring; inside a
  // folder that was on screen a moment ago, the place already knows it.
  const folderSizes = useFolderSizes(
    sourceId && entries?.length
      ? [folder, ...entries.filter((entry) => entry.isFolder).map((entry) => entry.path)]
      : [],
    (path) => `/imports/sources/${encodeURIComponent(sourceId ?? "")}/size?${new URLSearchParams({ path })}`,
    3,
  );

  function go(next: Where) {
    setWhere(next);
    setTrail([]);
    setEntries(null);
    setError("");
    setNotice("");
    setTyping(false);
  }

  async function run(label: string, action: () => Promise<void>) {
    setBusy(label);
    setError("");
    try {
      await action();
    } catch (problem: unknown) {
      setError(problem instanceof Error ? problem.message : "That didn’t work.");
    } finally {
      setBusy("");
    }
  }

  /** One file or folder, or several side by side in one folder, brought in as one import. */
  const add = (source: string, paths: string[], label: string) =>
    run(`add:${source}:${paths.join("\n")}`, async () => {
      const { job } = await api<{ job: ImportJob }>("/imports", {
        method: "POST",
        body: JSON.stringify({ source, remotePaths: paths, label }),
      });
      onStarted(job);
    });

  /**
   * Forgets what came in from a place and has been deleted or moved since, so adding from there
   * again brings it back in. Nothing in My files changes.
   */
  const forgetGone = (source: string, name: string) =>
    run("forget-gone", async () => {
      const forgotten = await api<FolderSize>(`/imports/sources/${encodeURIComponent(source)}/gone/forget`, {
        method: "POST",
      });
      // The record is already gone. If they opened another place while this was asked, that place
      // asks for itself: putting this answer on screen would clear its note or send it back to the top.
      if (sourceNow.current !== source) return;
      setGone({ bytes: 0, files: 0, source });
      // What's forgotten no longer decides where things land, so an export can be laid out afresh
      // and the folder on screen may not be in it any more. Back to the top, listed and measured
      // again, so Add never names a folder that's gone.
      if (forgotten.files > 0) {
        setTrail([]);
        setEntries(null);
        relist((count) => count + 1);
      }
      setNotice(
        forgotten.files === 0
          ? `Everything from ${name} is already where it was added, so there’s nothing to bring back.`
          : `Adding from ${name} again will bring ${forgotten.files === 1 ? "that file" : `those ${forgotten.files.toLocaleString()} files`} back in.`,
      );
    });

  /** A folder on this computer becomes this account's own the first time it is used. */
  async function own(path: string): Promise<ImportPlace> {
    const added = await api<ImportPlace>("/host/places", {
      method: "POST",
      body: JSON.stringify({ path }),
    });
    await load();
    return added;
  }

  const openSuggestion = (suggestion: SuggestedPlace) =>
    run(`open:${suggestion.path}`, async () => {
      const added = await own(suggestion.path);
      go({ at: "place", id: added.id });
    });

  const addSuggestion = (suggestion: SuggestedPlace) =>
    run(`add:${suggestion.path}`, async () => {
      const added = await own(suggestion.path);
      const { job } = await api<{ job: ImportJob }>("/imports", {
        method: "POST",
        body: JSON.stringify({ source: added.id, remotePaths: ["/"], label: added.name }),
      });
      onStarted(job);
    });

  const chooseAnother = () =>
    run("picker", async () => {
      const { path } = await api<{ path: string | null }>("/folder-picker", { method: "POST" });
      if (!path) return;
      const added = await own(path);
      go({ at: "place", id: added.id });
    });

  function addTyped(event: FormEvent) {
    event.preventDefault();
    const path = typedPath.trim();
    if (!path) return;
    void run("typed", async () => {
      const added = await own(path);
      setTypedPath("");
      go({ at: "place", id: added.id });
    });
  }

  /** Whatever was chosen or dropped on this device, sent once it's known what that is. */
  const upload = (picking: Promise<Picked[]>) =>
    run("upload", async () => {
      await onUpload(await picking);
    });

  /**
   * Evernote's export files, sent to where its notes are brought in from. Only the export files are
   * taken, and each by its own name: they're read from the top of that folder, so one chosen from
   * inside a folder mustn't arrive inside one.
   */
  const uploadEvernote = (picking: Promise<Picked[]>) =>
    run("upload", async () => {
      const exports: Picked[] = [];
      const named = new Map<string, File>();
      for (const { file } of await picking) {
        if (!file.name.toLowerCase().endsWith(".enex")) continue;
        // The same file chosen twice, with a folder it's in, say, goes once.
        const same = (other: File) =>
          other.name.toLowerCase() === file.name.toLowerCase() &&
          other.size === file.size &&
          other.lastModified === file.lastModified;
        if ([...named.values()].some(same)) continue;
        // Two different exports with one name each go, the second numbered, as notebooks of their own.
        const stem = file.name.slice(0, -".enex".length);
        let name = file.name;
        for (let number = 2; named.has(name.toLowerCase()); number++) name = `${stem} ${number}.enex`;
        named.set(name.toLowerCase(), file);
        exports.push({ file, path: name });
      }
      if (exports.length === 0)
        throw new Error("Those aren’t Evernote files. Choose the ones ending in .enex.");
      await onUploadEvernote(exports);
    });

  /**
   * The zips an export came in, sent to that export's folder. Only zips are taken, each by its own
   * name, since they're read from the top of that folder; the same zip chosen twice goes once.
   */
  const uploadExport = (id: string, picking: Promise<Picked[]>) =>
    run("upload", async () => {
      const zips: Picked[] = [];
      const named = new Map<string, File>();
      for (const { file } of await picking) {
        if (!file.name.toLowerCase().endsWith(".zip")) continue;
        const same = (other: File) =>
          other.name.toLowerCase() === file.name.toLowerCase() &&
          other.size === file.size &&
          other.lastModified === file.lastModified;
        if ([...named.values()].some(same)) continue;
        const stem = file.name.slice(0, -".zip".length);
        let name = file.name;
        for (let number = 2; named.has(name.toLowerCase()); number++) name = `${stem} ${number}.zip`;
        named.set(name.toLowerCase(), file);
        zips.push({ file, path: name });
      }
      if (zips.length === 0)
        throw new Error(`Choose the zip files you downloaded from ${EXPORT_PLACES[id]?.name ?? "there"}.`);
      await onUploadExport(id, zips);
    });

  const share = (target: ImportPlace, next: boolean) =>
    run("share", async () => {
      await api(`/host/places/${encodeURIComponent(target.id)}`, {
        method: "PATCH",
        body: JSON.stringify({ shared: next }),
      });
      setNotice(
        next
          ? `Everyone can now add files from ${target.name}.`
          : `${target.name} is private again. Only you can add files from it.`,
      );
      await load();
    });

  const forget = (target: ImportPlace) =>
    run("forget", async () => {
      await api(`/host/places/${encodeURIComponent(target.id)}`, { method: "DELETE" });
      await load();
      go({ at: "computer" });
      setNotice(`${target.name} was removed from this list. Nothing on this computer or in your files changed.`);
    });

  const connect = (target: ImportAccount) => {
    // Opened here rather than once the request comes back. A tab opened after an await has lost the
    // click that justified it, and a browser is right to stop it as an unasked-for popup — so the
    // tab is claimed while the click is still in hand and pointed at Dropbox a moment later.
    // Deliberately not `noopener`, which would hand back nothing to point: the blank tab is severed
    // from this one instead, before it is sent anywhere.
    const waiting = target.oneClickHere ? null : window.open("", "_blank");
    if (waiting) {
      try {
        waiting.opener = null;
      } catch {
        // Some browsers refuse this; the tab is going to Dropbox either way.
      }
    }
    return run("connect", async () => {
      const { authorizeUrl, paste } = await api<{ authorizeUrl: string; paste: boolean }>(
        `/providers/${encodeURIComponent(target.id)}/connect`,
        { method: "POST" },
      );
      if (!paste) {
        waiting?.close();
        window.location.href = authorizeUrl;
        return;
      }
      // Nowhere for Dropbox to hand the sign-in back to, so it goes to a tab of its own and the
      // person brings the code across. Leaving this page open is the point: it is where the code
      // is going, and navigating away would lose the half of the sign-in that stayed here.
      let opened = false;
      if (waiting && !waiting.closed) {
        waiting.location.replace(authorizeUrl);
        opened = true;
      }
      setCode("");
      setPasting({ url: authorizeUrl, opened });
    });
  };

  const finishPaste = (target: ImportAccount) =>
    run("paste", async () => {
      await api(`/providers/${encodeURIComponent(target.id)}/paste`, {
        method: "POST",
        body: JSON.stringify({ code }),
      });
      setPasting(null);
      setCode("");
      setNotice(`Uncloud is signed in to ${target.name}.`);
      await load();
    });

  const disconnect = (target: ImportAccount) =>
    run("disconnect", async () => {
      await api(`/providers/${encodeURIComponent(target.id)}/disconnect`, { method: "POST" });
      setNotice(`Signed out of ${target.name}. Files you already added stay.`);
      await load();
    });

  if (!sources)
    return error ? (
      <p className="error-message" role="alert">
        {error}
      </p>
    ) : (
      <div className="file-loading" role="status">
        <LoaderCircle className="spin" size={22} />
        One moment…
      </div>
    );

  const disabled = importing || busy !== "";
  const waitNote = importing && (
    <p className="library-note add-wait" role="status">
      Some files are still being added. You can add more once they’re in.
    </p>
  );
  // What comes from this device goes into the folder that's open, which can be on the added drive. The rest is on the main one.
  const there = where.at === "device" && isOnDrive(openFolder, storage?.drive?.name) ? storage!.drive! : storage;
  const level = spaceLevel(there);
  const room = there?.freeBytes != null && (
    <p className={`add-room level-${level}`}>
      <HardDrive size={14} />
      <span>
        <strong>{formatSize(there.freeBytes)} free</strong>
        {level === "critical" ? " · almost full" : level === "low" ? " · running low" : ""}
      </span>
    </p>
  );
  const messages = (
    <>
      {room}
      {(notice || arrivalNotice) && (
        <p className="library-note" role="status">
          {notice || arrivalNotice}
        </p>
      )}
      {(error || arrivalError) && (
        <p className="error-message" role="alert">
          {error || arrivalError}
        </p>
      )}
      {waitNote}
    </>
  );

  // The first question: where are the files?
  if (where.at === "start") {
    const connected = (candidate: ImportAccount) =>
      candidate.connected
        ? `Signed in as ${candidate.accountName ?? "you"}`
        : candidate.configured
          ? "Sign in to connect"
          : "Not available";
    return (
      <div className="add-files">
        <h3 className="add-question">Where are your files?</h3>
        {messages}
        <div className="source-grid">
          {hostOffered(sources) && (
            <SourceCard
              icon={<Laptop size={22} strokeWidth={1.5} />}
              name="Uncloud computer"
              detail="Folders and drives on the Uncloud computer"
              onClick={() => go({ at: "computer" })}
            />
          )}
          <SourceCard
            icon={<MonitorSmartphone size={22} strokeWidth={1.5} />}
            name="This device"
            detail={
              uploading
                ? "Still uploading; more will follow"
                : "Files and folders on this computer or phone"
            }
            onClick={() => go({ at: "device" })}
          />
          {sources.accounts.map((candidate) => (
            <SourceCard
              key={candidate.id}
              icon={<Cloud size={22} strokeWidth={1.5} />}
              name={candidate.name}
              detail={connected(candidate)}
              onClick={() => go({ at: "account", id: candidate.id })}
            />
          ))}
          {sources.exports
            ?.filter((candidate) => EXPORTS[candidate.id])
            .map((candidate) => (
              <SourceCard
                key={candidate.id}
                icon={
                  candidate.id === NOTION ? (
                    <BookOpenText size={22} strokeWidth={1.5} />
                  ) : (
                    <CloudDownload size={22} strokeWidth={1.5} />
                  )
                }
                name={EXPORT_PLACES[candidate.id]?.name ?? candidate.folder}
                detail={EXPORTS[candidate.id].detail}
                onClick={() => go({ at: "export", id: candidate.id })}
              />
            ))}
          {sources.evernote && (
            <SourceCard
              icon={<NotebookPen size={22} strokeWidth={1.5} />}
              name="Evernote"
              detail="Notebooks you export from Evernote"
              onClick={() => go({ at: "evernote" })}
            />
          )}
          {shared.length > 0 && (
            <SourceCard
              icon={<Users size={22} strokeWidth={1.5} />}
              name="Shared with you"
              detail={`${shared.length} folder${shared.length === 1 ? "" : "s"} from people here`}
              onClick={() => go({ at: "shared" })}
            />
          )}
        </div>
        <p className="field-help add-promise">
          <Lock size={13} /> Uncloud copies what you choose into your files, where only you can see
          it. The originals stay exactly where they are.
        </p>
      </div>
    );
  }

  // Where the dialog is, from the top, as something to click back along.
  const root =
    where.at === "computer" || (where.at === "place" && place?.mine)
      ? { name: "Uncloud computer", to: { at: "computer" } as Where }
      : where.at === "device"
        ? { name: "This device", to: where }
        : where.at === "evernote"
        ? { name: "Evernote", to: where }
        : where.at === "export"
        ? { name: EXPORT_PLACES[where.id]?.name ?? "Export", to: where }
        : where.at === "shared" || where.at === "place"
        ? { name: "Shared with you", to: { at: "shared" } as Where }
        : { name: account?.name ?? "Online", to: where };
  const crumbs: { name: string; onClick: (() => void) | null }[] = [
    { name: root.name, onClick: () => go(root.to) },
  ];
  if (where.at === "place" && place)
    crumbs.push({ name: place.name, onClick: () => setTrail([]) });
  trail.forEach((step, index) =>
    crumbs.push({ name: step.name, onClick: () => setTrail((current) => current.slice(0, index + 1)) }),
  );
  crumbs[crumbs.length - 1].onClick = null;

  const header = !deviceOnly && (
    <div className="add-nav">
      <button className="link-button add-back" onClick={() => go({ at: "start" })}>
        <ArrowLeft size={15} />
        All places
      </button>
      <nav aria-label="Where you are" className="breadcrumbs add-crumbs">
        {crumbs.map((crumb, index) => (
          <span key={index}>
            {index > 0 && <ChevronRight size={14} />}
            {crumb.onClick ? (
              <button onClick={crumb.onClick}>{crumb.name}</button>
            ) : (
              <button aria-current="location" disabled>
                {crumb.name}
              </button>
            )}
          </span>
        ))}
      </nav>
    </div>
  );

  // Uncloud computer, from the top: the folders on it, whether used before or not, all alike.
  if (where.at === "computer") {
    const rows = [
      ...mine.map((candidate) => ({ key: candidate.id, place: candidate, suggestion: null })),
      ...sources.suggestions.map((candidate) => ({ key: candidate.path, place: null, suggestion: candidate })),
    ];
    return (
      <div className="add-files">
        {header}
        {messages}
        <ul className="import-list browse-list">
          {rows.map(({ key, place: known, suggestion }) => {
            const name = known?.name ?? suggestion!.name;
            const kind = known?.kind ?? suggestion!.kind;
            const unavailable = known != null && !known.available;
            const open = () =>
              known ? go({ at: "place", id: known.id }) : void openSuggestion(suggestion!);
            return (
              <li key={key} className={unavailable ? "unavailable" : ""}>
                <button className="browse-name" onClick={open} disabled={unavailable || busy !== ""}>
                  <PlaceIcon kind={kind} />
                  <span>
                    <strong>{name}</strong>
                    <span className="muted">
                      {unavailable
                        ? sources.computerUnavailable
                          ? "Can’t be read right now"
                          : "Not plugged in right now"
                        : known?.shared
                          ? "Shared with everyone here"
                          : kind === "drive"
                            ? "Drive"
                            : kind === "cloud"
                              ? // Not to be mistaken for the online account of the same name.
                                `Synced by the ${name} app`
                              : "Folder"}
                    </span>
                  </span>
                </button>
                <AddButton
                  busy={busy === `add:${known?.id ?? ""}:/` || busy === `add:${suggestion?.path ?? ""}`}
                  disabled={disabled || unavailable}
                  onClick={() =>
                    known ? void add(known.id, ["/"], known.name) : void addSuggestion(suggestion!)
                  }
                />
              </li>
            );
          })}
        </ul>
        {sources.computerUnavailable ? (
          <p className="field-help" role="status">
            {sources.computerUnavailable}
          </p>
        ) : (
          rows.length === 0 && (
            <p className="field-help">Uncloud didn’t find any of the usual folders on this computer.</p>
          )
        )}
        <div className="add-another">
          {sources.canPickFolder && !typing ? (
            <button className="button secondary" onClick={() => void chooseAnother()} disabled={busy !== ""}>
              {busy === "picker" ? <LoaderCircle className="spin" size={16} /> : <FolderOpen size={16} />}
              {busy === "picker" ? "Look for the window on the Uncloud computer…" : "Choose another folder…"}
            </button>
          ) : typing ? (
            <form className="add-typed" onSubmit={addTyped}>
              <label htmlFor="typed-folder">Where is the folder?</label>
              <input
                id="typed-folder"
                className="path-input"
                value={typedPath}
                onChange={(event) => setTypedPath(event.target.value)}
                placeholder="/Users/you/Old photos"
                autoComplete="off"
                spellCheck={false}
                disabled={busy !== ""}
              />
              <button className="button secondary" disabled={busy !== "" || !typedPath.trim()}>
                Open it
              </button>
            </form>
          ) : (
            <button className="link-button" onClick={() => setTyping(true)}>
              Another folder…
            </button>
          )}
          {sources.canPickFolder && !typing && (
            <button className="link-button" onClick={() => setTyping(true)}>
              Not at that computer? Type where the folder is
            </button>
          )}
        </div>
        <p className="field-help add-promise">
          <Lock size={13} /> Only you can add from the folders here, unless you choose to share one.
        </p>
      </div>
    );
  }

  // The computer or phone this page is open on: whatever is chosen or dropped here is sent.
  if (where.at === "device") {
    const destination = openFolder ? openFolder.split("/").at(-1) : "My files";
    return (
      <div className="add-files">
        {header}
        {messages}
        {uploading && (
          <p className="library-note add-wait" role="status">
            Some files are still uploading. Anything you add now goes after them.
          </p>
        )}
        <DeviceDrop
          busy={busy === "upload"}
          disabled={busy !== ""}
          onPicked={(picking) => void upload(picking)}
        />
        <p className="field-help add-promise">
          <Lock size={14} /> They go into <strong>{destination}</strong>{deviceOnly ? "" : ", the folder open in My files"}.
          You’ll be asked before anything is replaced.
        </p>
      </div>
    );
  }

  // Folders other people chose to share with everyone here.
  if (where.at === "shared")
    return (
      <div className="add-files">
        {header}
        {messages}
        <ul className="import-list browse-list">
          {shared.map((candidate) => (
            <li key={candidate.id} className={candidate.available ? "" : "unavailable"}>
              <button
                className="browse-name"
                onClick={() => go({ at: "place", id: candidate.id })}
                disabled={!candidate.available}
              >
                <PlaceIcon kind={candidate.kind} />
                <span>
                  <strong>{candidate.name}</strong>
                  <span className="muted">
                    {candidate.available
                      ? `Shared by ${candidate.sharedBy ?? "someone here"}`
                      : sources?.computerUnavailable
                        ? "Can’t be read right now"
                        : "Not plugged in right now"}
                  </span>
                </span>
              </button>
              <AddButton
                busy={busy === `add:${candidate.id}:/`}
                disabled={disabled || !candidate.available}
                onClick={() => void add(candidate.id, ["/"], candidate.name)}
              />
            </li>
          ))}
        </ul>
        {shared.length === 0 && <p className="field-help">Nothing is shared with you right now.</p>}
      </div>
    );

  // An online account that isn't ready to browse yet.
  if (where.at === "account" && account && !account.connected)
    return (
      <div className="add-files">
        {header}
        {messages}
        {account.configured && pasting ? (
          // The sign-in is open in another tab and Dropbox is showing a code, because there was
          // nowhere for it to hand the sign-in back to. This is where the code comes.
          <div className="notice-card">
            <h2>Paste the code from {account.name}</h2>
            <p className="field-help">
              {pasting.opened
                ? `${account.name} is open in another tab. Sign in there, then paste the code it shows here.`
                : `Open ${account.name} below and sign in, then paste the code it shows here.`}
            </p>
            {/* Always offered, not only when the tab was stopped: a tab closed by mistake would
                otherwise leave somebody holding a form with nothing to fill it from. */}
            <a
              className="button secondary"
              href={pasting.url}
              target="_blank"
              rel="noreferrer noopener"
            >
              {pasting.opened ? `Reopen ${account.name}` : `Open ${account.name}`}
              <ArrowUpRight size={15} />
            </a>
            <label htmlFor="dropbox-paste-code">Code from {account.name}</label>
            <input
              id="dropbox-paste-code"
              className="path-input"
              value={code}
              onChange={(event) => setCode(event.target.value)}
              placeholder="paste the code here"
              autoComplete="off"
              spellCheck={false}
              disabled={busy !== ""}
            />
            <div className="card-actions">
              <button
                className="button primary"
                onClick={() => void finishPaste(account)}
                disabled={busy !== "" || code.trim() === ""}
              >
                {busy === "paste" ? "Finishing…" : `Finish connecting ${account.name}`}
              </button>
              <button
                className="link-button"
                onClick={() => {
                  setPasting(null);
                  setCode("");
                }}
                disabled={busy !== ""}
              >
                Cancel
              </button>
            </div>
          </div>
        ) : account.configured ? (
          <div className="notice-card">
            <h2>Connect your {account.name}</h2>
            <p className="field-help">
              You’ll sign in on {account.name}’s own page. Uncloud can only look at and copy your
              files — it can never change or delete anything in your {account.name}.
              {!account.oneClickHere &&
                ` Because you’re using Uncloud from a different computer than the one it runs on, ${account.name} will show you a code at the end — copy it back here and you’re done.`}
            </p>
            <button className="button primary" onClick={() => void connect(account)} disabled={busy !== ""}>
              {busy === "connect" ? `Opening ${account.name}…` : `Connect ${account.name}`}
              <ArrowUpRight size={15} />
            </button>
          </div>
        ) : (
          // Only a build made without Uncloud's own Dropbox app gets here.
          <div className="notice-card">
            <h2>{account.name} isn’t available</h2>
            <p className="field-help">This copy of Uncloud doesn’t include {account.name}.</p>
          </div>
        )}
      </div>
    );

  // Inside something with files in it: an online account, a folder on this computer, or the
  // export files somebody saved from Evernote.
  const evernote = where.at === "evernote";
  const exporting = where.at === "export" ? where.id : null;
  const source =
    where.at === "place"
      ? place
      : evernote
        ? { name: "Evernote", destination: sources.evernote?.folder ?? "Evernote" }
        : exporting && exported
          ? { name: EXPORT_PLACES[exporting]?.name ?? exported.folder, destination: exported.folder }
          : account;
  if (!source)
    return (
      <div className="add-files">
        {header}
        <div className="notice-card">
          <h2>That isn’t here any more</h2>
          <p className="field-help">Go back and choose somewhere else.</p>
        </div>
      </div>
    );
  const sourceName = source.name;
  const current = trail.at(-1);
  // Wherever somebody is, the folder they're looking at can be added whole, right up to everything
  // in an online account, rather than a row at a time.
  const whole = { path: current?.path ?? "/", name: current?.name ?? sourceName };
  const wholeSize = folderSizes[folder];
  const listed = entries ?? [];
  const chosen = listed.filter((entry) => ticked.has(entry.path));
  const allTicked = listed.length > 0 && chosen.length === listed.length;
  // The row above the list always says what its button would add. Ticking every row is the same
  // as the whole folder, so it reads and adds as that rather than as a long list of names.
  const some = chosen.length > 0 && !allTicked;
  const summary = some
    ? {
        title: nameTogether(chosen.map((entry) => entry.name)),
        detail: `${chosen.length} selected · ${describeTotal(addUp(chosen, folderSizes))}`,
        paths: chosen.map((entry) => entry.path),
        label: nameTogether(chosen.map((entry) => entry.name)),
      }
    : {
        title: `Everything in ${whole.name}`,
        // The folder's own measurement is exact and often already known; until it is, its rows
        // add up to the same thing as they fill in.
        detail: wholeSize ? describeSize(wholeSize) : describeTotal(addUp(listed, folderSizes)),
        paths: [whole.path],
        label: whole.name,
      };
  const tick = (path: string) =>
    setTicked((current) => {
      const next = new Set(current);
      if (!next.delete(path)) next.add(path);
      return next;
    });

  return (
    <div className="add-files">
      {header}
      {messages}
      {where.at === "place" && place && !place.available ? (
        <div className="notice-card">
          <h2>{place.name} isn’t here right now</h2>
          <p className="field-help">If it’s on a drive, plug the drive back in and try again.</p>
        </div>
      ) : (
        <>
          {evernote ? (
            !current && (
              <EvernoteSteps
                folder={source.destination}
                busy={busy === "upload"}
                disabled={disabled}
                onPicked={(picking) => void uploadEvernote(picking)}
              />
            )
          ) : exporting ? (
            !current && (
              <ExportSteps
                id={exporting}
                busy={busy === "upload"}
                disabled={disabled}
                onPicked={(picking) => void uploadExport(exporting, picking)}
              />
            )
          ) : (
            <p className="muted add-where">
              {where.at === "account" && account
                ? `Signed in to ${account.name} as ${account.accountName ?? "you"}`
                : place && !place.mine
                  ? `Shared by ${place.sharedBy ?? "someone here"}`
                  : place?.shared
                    ? "Everyone here can add from this folder"
                    : "Only you can add from this folder"}
            </p>
          )}
          {listed.length > 0 && (
            <div className={`add-whole${chosen.length > 0 ? " choosing" : ""}`} aria-live="polite">
              <label className="check">
                <input
                  type="checkbox"
                  className="check-box"
                  aria-label={`Select everything in ${whole.name}`}
                  checked={allTicked}
                  ref={(box) => {
                    if (box) box.indeterminate = some;
                  }}
                  onChange={() => setTicked(allTicked ? new Set() : new Set(listed.map((entry) => entry.path)))}
                />
              </label>
              {current ? (
                <FolderOpen size={19} strokeWidth={1.6} />
              ) : evernote ? (
                <NotebookPen size={19} strokeWidth={1.6} />
              ) : exporting ? (
                <FileArchive size={19} strokeWidth={1.6} />
              ) : place ? (
                <PlaceIcon kind={place.kind} />
              ) : (
                <Cloud size={19} strokeWidth={1.6} />
              )}
              <span>
                <strong>{summary.title}</strong>
                <span className="muted">{summary.detail}</span>
              </span>
              <div className="add-whole-actions">
                {chosen.length > 0 && (
                  <button className="icon-button" aria-label="Clear selection" onClick={() => setTicked(new Set())}>
                    <X size={16} />
                  </button>
                )}
                <button
                  className="button primary add-button"
                  onClick={() => void add(sourceId!, summary.paths, summary.label)}
                  disabled={disabled}
                >
                  {busy === `add:${sourceId}:${summary.paths.join("\n")}` ? (
                    <LoaderCircle className="spin" size={15} />
                  ) : (
                    <Plus size={15} />
                  )}
                  {some ? "Add selected" : "Add all"}
                </button>
              </div>
            </div>
          )}
          {entries === null && !error ? (
            <div className="file-loading" role="status">
              <LoaderCircle className="spin" size={22} />
              Opening {current?.name ?? sourceName}…
            </div>
          ) : entries?.length === 0 ? (
            <p className="field-help">
              {evernote && !current
                ? "No notebooks added yet."
                : exporting && !current
                  ? "No zip files added yet."
                  : "This folder is empty."}
            </p>
          ) : entries ? (
            <ul className="import-list browse-list">
              {entries.map((entry) => (
                <li key={entry.id} className={ticked.has(entry.path) ? "ticked" : ""}>
                  <label className="check">
                    <input
                      type="checkbox"
                      className="check-box"
                      aria-label={`Select ${entry.name}`}
                      checked={ticked.has(entry.path)}
                      onChange={() => tick(entry.path)}
                    />
                  </label>
                  <button
                    className="browse-name"
                    onClick={() =>
                      entry.isFolder && setTrail((steps) => [...steps, { name: entry.name, path: entry.path }])
                    }
                    disabled={!entry.isFolder}
                  >
                    {entry.isFolder ? (
                      <Folder size={19} strokeWidth={1.6} fill="currentColor" fillOpacity={0.14} />
                    ) : (
                      <File size={19} strokeWidth={1.6} />
                    )}
                    <span>
                      <strong>{entry.name}</strong>
                      <span className="muted">
                        {entry.detail
                          ? withSize(entry.detail, entry.isFolder ? folderSizes[entry.path] : undefined)
                          : entry.isFolder
                            ? describeFolder(folderSizes[entry.path])
                            : formatSize(entry.size)}
                      </span>
                    </span>
                    {entry.isFolder && <ChevronRight size={16} className="browse-chevron" />}
                  </button>
                  <AddButton
                    busy={busy === `add:${sourceId}:${entry.path}`}
                    disabled={disabled}
                    onClick={() => void add(sourceId!, [entry.path], entry.name)}
                  />
                </li>
              ))}
            </ul>
          ) : null}
          {evernote ? (
            <p className="field-help add-promise">
              <HardDrive size={13} /> Each notebook becomes a folder in <strong>{source.destination}</strong>,
              in My files, with a page for each note. The exported files are saved there too. Adding a
              notebook again brings in only new notes.
            </p>
          ) : exporting === NOTION ? (
            <p className="field-help add-promise">
              <HardDrive size={13} /> Everything goes into <strong>{source.destination}</strong> in My files, in
              the folders it had in Notion, with links between pages still working. Adding a newer export
              brings in only new pages. You can delete the zip files once it’s all in.
            </p>
          ) : exporting ? (
            <p className="field-help add-promise">
              <HardDrive size={13} /> Everything goes into <strong>{source.destination}</strong> in My files.
              Photos are sorted into a folder for each year and keep their original dates. You can delete the
              zip files once it’s all in.
            </p>
          ) : (
            <p className="field-help add-promise">
              <HardDrive size={13} /> Copies go into My files, in a folder called{" "}
              <strong>{source.destination}</strong>. Nothing in {sourceName} is moved or changed,
              and adding something again only brings in what’s new.
            </p>
          )}
          {sourceId && gone?.source === sourceId && gone.files > 0 && (
            <div className="add-gone">
              <p className="field-help">
                {gone.files === 1 ? "1 file" : `${gone.files.toLocaleString()} files`} ({formatSize(gone.bytes)})
                from {sourceName} {gone.files === 1 ? "has" : "have"} since been deleted or moved, so adding
                from {sourceName} again skips {gone.files === 1 ? "it" : "them"}.
              </p>
              <button
                className="link-button"
                onClick={() => void forgetGone(sourceId, sourceName)}
                disabled={disabled}
              >
                {busy === "forget-gone" ? <LoaderCircle className="spin" size={14} /> : <RotateCcw size={14} />}
                Include {gone.files === 1 ? "it" : "them"} next time
              </button>
            </div>
          )}
          {where.at === "account" && account && (
            <button className="link-button" onClick={() => void disconnect(account)} disabled={busy !== ""}>
              Sign Uncloud out of {account.name}
            </button>
          )}
          {place?.mine && (
            <div className="place-controls">
              <button className="link-button" onClick={() => void share(place, !place.shared)} disabled={busy !== ""}>
                {place.shared ? <Lock size={14} /> : <Users size={14} />}
                {place.shared ? "Make private again" : "Share this folder with everyone here"}
              </button>
              <button className="link-button" onClick={() => void forget(place)} disabled={busy !== ""}>
                Remove from this list
              </button>
            </div>
          )}
        </>
      )}
    </div>
  );
}

function SourceCard({
  icon,
  name,
  detail,
  onClick,
  soon = false,
}: {
  icon: ReactNode;
  name: string;
  detail: string;
  onClick?: () => void;
  soon?: boolean;
}) {
  return (
    <button className={`source-card${soon ? " soon" : ""}`} onClick={onClick} disabled={soon}>
      <span className="source-card-icon">{icon}</span>
      <strong>{name}</strong>
      <span className="muted">{detail}</span>
    </button>
  );
}

/**
 * Somewhere to drop files and folders from this device, or to choose them from. A phone has nothing
 * to drop and often no way to choose a folder, so the buttons are the way in that always works.
 */
function DeviceDrop({
  busy,
  disabled,
  onPicked,
  title = "Drop files or folders here",
  chooseLabel = "Choose files…",
  accept,
  folders = true,
}: {
  busy: boolean;
  disabled: boolean;
  onPicked: (picking: Promise<Picked[]>) => void;
  title?: string;
  chooseLabel?: string;
  /** Which kinds of file the chooser offers, as the file input's own list. */
  accept?: string;
  /** Whether a whole folder can be chosen as well as files. */
  folders?: boolean;
}) {
  const filesInput = useRef<HTMLInputElement>(null);
  const folderInput = useRef<HTMLInputElement>(null);
  const [over, setOver] = useState(false);
  const [canChooseFolder] = useState(() => folders && "webkitdirectory" in document.createElement("input"));

  const chosen = (event: ChangeEvent<HTMLInputElement>) => {
    const files = event.target.files;
    if (files?.length) onPicked(Promise.resolve(pickedFrom(files)));
    // Cleared, so choosing the same things again still counts as choosing.
    event.target.value = "";
  };
  // Always taken, even when nothing can be added right now: a drop the page doesn't take is one the
  // browser opens in place of Uncloud.
  const dragOver = (event: DragEvent<HTMLDivElement>) => {
    if (!event.dataTransfer.types.includes("Files")) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = disabled ? "none" : "copy";
    setOver(!disabled);
  };

  return (
    <div
      className={`drop-zone${over ? " over" : ""}`}
      onDragEnter={dragOver}
      onDragOver={dragOver}
      onDragLeave={(event) => {
        if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setOver(false);
      }}
      onDrop={(event) => {
        if (!event.dataTransfer.types.includes("Files")) return;
        event.preventDefault();
        setOver(false);
        if (!disabled) onPicked(pickedFromDrop(event.dataTransfer));
      }}
    >
      <span className="source-card-icon">
        {busy ? <LoaderCircle className="spin" size={22} /> : <Upload size={22} strokeWidth={1.5} />}
      </span>
      <strong>{busy ? "Getting ready…" : title}</strong>
      <div className="card-actions">
        <button
          className="button primary"
          onClick={() => filesInput.current?.click()}
          disabled={disabled}
        >
          <File size={16} />
          {chooseLabel}
        </button>
        {canChooseFolder && (
          <button
            className="button secondary"
            onClick={() => folderInput.current?.click()}
            disabled={disabled}
          >
            <Folder size={16} />
            Choose a folder…
          </button>
        )}
      </div>
      <input
        ref={filesInput}
        type="file"
        multiple
        hidden
        accept={accept}
        onChange={chosen}
        data-testid="choose-files"
      />
      <input
        ref={(input) => {
          folderInput.current = input;
          if (input) input.webkitdirectory = true;
        }}
        type="file"
        hidden
        onChange={chosen}
        data-testid="choose-folder"
      />
    </div>
  );
}

/**
 * How to get notes out of Evernote, which only its desktop app can do, and somewhere to put the
 * files it saves. Said in Evernote's own words for the menu, since that's what people will look for.
 */
function EvernoteSteps({
  folder,
  busy,
  disabled,
  onPicked,
}: {
  folder: string;
  busy: boolean;
  disabled: boolean;
  onPicked: (picking: Promise<Picked[]>) => void;
}) {
  return (
    <div className="evernote-steps">
      <ol className="export-steps">
        <li>Open the Evernote app on a Mac or PC. The website and phone app can’t export.</li>
        <li>
          Right-click a notebook, choose <strong>Export notebook…</strong>, then <strong>ENEX</strong>.
          Do this for each notebook.
        </li>
        <li>Add the exported files here. They’re saved in <strong>{folder}</strong>, in My files.</li>
      </ol>
      <DeviceDrop
        busy={busy}
        disabled={disabled}
        onPicked={onPicked}
        title="Drop the exported files here"
        accept=".enex"
        folders={false}
      />
    </div>
  );
}

/**
 * How to download everything from iCloud, Google or Notion, using each one's own words for its
 * buttons since that's what people will look for, and somewhere to put the zip files. They're large,
 * and downloading them on the Uncloud computer saves sending them over the internet again.
 */
function ExportSteps({
  id,
  busy,
  disabled,
  onPicked,
}: {
  id: string;
  busy: boolean;
  disabled: boolean;
  onPicked: (picking: Promise<Picked[]>) => void;
}) {
  return (
    <div className="evernote-steps">
      {id === NOTION ? (
        <ol className="export-steps">
          <li>
            Open Notion on a computer. Go to <strong>Settings</strong>, then <strong>General</strong>, and choose{" "}
            <strong>Export all workspace content</strong>. For one page and the pages inside it, choose{" "}
            <strong>•••</strong> at the top of the page, then <strong>Export</strong>.
          </li>
          <li>
            Choose <strong>HTML</strong>, keep <strong>Include subpages</strong> on, then choose{" "}
            <strong>Export</strong>.
          </li>
          <li>A whole workspace can take a while. Notion emails you a link when it’s ready.</li>
          <li>Add the zip file here, without opening it first.</li>
        </ol>
      ) : id === ICLOUD ? (
        <ol className="export-steps">
          <li>
            Go to{" "}
            <a href="https://privacy.apple.com" target="_blank" rel="noreferrer">
              privacy.apple.com
            </a>{" "}
            and sign in.
          </li>
          <li>
            Choose <strong>Request a copy of your data</strong>, check <strong>iCloud Photos</strong> and{" "}
            <strong>iCloud Drive files and documents</strong>, and choose the largest size.
          </li>
          <li>Apple emails you when it’s ready. This can take a few days.</li>
          <li>Download all the zip files, on the Uncloud computer if you can, and add them here.</li>
        </ol>
      ) : (
        <ol className="export-steps">
          <li>
            Go to{" "}
            <a href="https://takeout.google.com" target="_blank" rel="noreferrer">
              takeout.google.com
            </a>{" "}
            and sign in.
          </li>
          <li>
            Choose <strong>Deselect all</strong>, check <strong>Drive</strong> and <strong>Google Photos</strong>,
            then choose <strong>Next step</strong>.
          </li>
          <li>
            Choose <strong>50 GB</strong>, then <strong>Create export</strong>. Google emails you when it’s ready.
          </li>
          <li>Download all the zip files, on the Uncloud computer if you can, and add them here.</li>
        </ol>
      )}
      <DeviceDrop
        busy={busy}
        disabled={disabled}
        onPicked={onPicked}
        title="Drop the zip files here"
        accept=".zip"
        folders={false}
      />
    </div>
  );
}

function AddButton({ busy, disabled, onClick }: { busy: boolean; disabled: boolean; onClick: () => void }) {
  return (
    <button className="button secondary add-button" onClick={onClick} disabled={disabled}>
      {busy ? <LoaderCircle className="spin" size={15} /> : <Plus size={15} />}
      Add
    </button>
  );
}

