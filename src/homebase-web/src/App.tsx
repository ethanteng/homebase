import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { AddressNotice } from "./AddressNotice";
import type { ReactNode } from "react";
import {
  AtSign,
  CalendarCog,
  CalendarDays,
  CalendarPlus,
  Files,
  HardDrive,
  History,
  House,
  KeyRound,
  Laptop,
  Link2,
  ListTodo,
  LoaderCircle,
  LogOut,
  Mail as MailIcon,
  MessagesSquare,
  Moon,
  NotebookPen,
  PanelLeftClose,
  PanelLeftOpen,
  Settings2,
  Star,
  Sun,
  Trash2,
  TriangleAlert,
  UserRound,
  Users,
  UsersRound,
  X,
  Video,
} from "lucide-react";
import { api, EVERNOTE, EVERNOTE_FOLDER, EXPORT_PLACES, SignedOutError } from "./api";
import { bringNotesWhenFree, importEverything, type FollowUp } from "./evernoteFollowUp";
import type { ImportJob, LibraryState, PasswordsPage, Session, StorageReport, User } from "./api";
import AddFiles from "./AddFiles";
import ImportStatus, { useImportJob } from "./ImportStatus";
import UploadStatus, { UnfinishedStatus, useUpload } from "./Uploads";
import { StorageCard, StoragePill } from "./StorageMeter";
import FileBrowser from "./FileBrowser";
import { StarsContext, useStarState } from "./stars";
import Bin from "./Bin";
import SharedLinks from "./SharedLinks";
import Backups from "./Backups";
import SyncPanel from "./SyncPanel";
import HostSetup from "./HostSetup";
import SettingsView from "./SettingsView";
import type { SettingsSection } from "./SettingsView";
import SignIn from "./SignIn";
import PairApproval from "./PairApproval";
import UsersPanel from "./UsersPanel";
import Passwords from "./Passwords";
import MyAccount from "./MyAccount";
import { forgetOutgoing } from "./mailOutbox";
import { useMailUnread } from "./mailUnread";
import { useChatAttention } from "./chatAttention";
import { useNewShared } from "./newShared";
import { useUnseenComments } from "./comments";
import { useCalendarSettings } from "./calendarSettings";
import type { GoogleOutcome } from "./Calendar";
import type { CalendarEvent } from "./calendarApi";
import Reminders from "./Reminders";
import { isShared } from "./notesApi";
import { CallsContext } from "./callApi";
import Later, { later, PlaceContext, takePlace } from "./Later";
import { useTheme } from "./theme";
import { useLooked } from "./looked";
import PageDrafts from "./pages/PageDrafts";
import { unsavedWork } from "./unsaved";
import { versionLabel } from "./version";

// Mail and what it draws its list with are loaded when it's opened: most people never do.
const Mail = later(() => import("./Mail"));
// So is Chat (docs/chat.md), which everybody has but not everybody opens on every visit.
const Chat = later(() => import("./Chat"));
const CallsView = later(() => import("./CallsView"));
// And Calendar (docs/calendar.md), for whoever has it turned on.
const Calendar = later(() => import("./Calendar"));
// And Notes (docs/notes.md), with the page editor.
const Notes = later(() => import("./Notes"));
// And To-dos, which is under it.
const Todos = later(() => import("./Todos"));
const Home = later(() => import("./Home"));

type View =
  | "home"
  | "files"
  | "favorites"
  | "sharedFiles"
  | "notes"
  | "todos"
  | "shares"
  | "bin"
  | "backups"
  | "sync"
  | "passwords"
  | "mail"
  | "mailAccounts"
  | "calendar"
  | "calendarBooking"
  | "calendarAccounts"
  | "chat"
  | "calls"
  | "users"
  | "settings"
  | "account";

/** Pages that belong to another, under it in the sidebar: the favorites among files, what's shared with them and what's done to them, what's to be done in notes, Mail's accounts, and Calendar's booking links and accounts. */
const UNDER: Partial<Record<View, View>> = {
  favorites: "files",
  sharedFiles: "files",
  shares: "files",
  sync: "files",
  backups: "files",
  todos: "notes",
  mailAccounts: "mail",
  calendarBooking: "calendar",
  calendarAccounts: "calendar",
};
type Dialog = "add" | null;

function readPath() {
  try {
    return decodeURIComponent(window.location.hash.slice(1));
  } catch {
    return "";
  }
}

const SIDEBAR = "uncloud.sidebar";

/**
 * Whether the sidebar is down to its icons, as this browser was last left, giving the page the room;
 * and a way to change it. Its names are back on a hover, and to whoever can't see it.
 */
function useCompactSidebar() {
  const [compact, setCompact] = useState(() => {
    try {
      return window.localStorage.getItem(SIDEBAR) === "icons";
    } catch {
      return false;
    }
  });
  const toggle = useCallback(() => {
    setCompact((current) => {
      const next = !current;
      try {
        window.localStorage.setItem(SIDEBAR, next ? "icons" : "names");
      } catch {
        // Not remembered, but still changed for as long as the page is open.
      }
      return next;
    });
  }, []);
  return { compact, toggle };
}

/** The logo with the version under it, and the theme switch: on every screen, signed in or not. */
function Header({ lead, onHome, children }: { lead?: ReactNode; onHome?: () => void; children?: ReactNode }) {
  const { theme, toggle } = useTheme();
  const label = theme === "dark" ? "Switch to light theme" : "Switch to dark theme";
  return (
    <header className="app-header">
      {lead}
      <a
        href="#"
        className="brand"
        aria-label="Uncloud home"
        onClick={(event) => {
          // In a tab of its own it's a link like any other.
          if (!onHome || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
          event.preventDefault();
          onHome();
        }}
      >
        <img className="brand-mark" src="/uncloud.png" width="36" height="36" alt="" />
        <span className="brand-text">
          <span className="brand-name">uncloud</span>
          {versionLabel && <span className="brand-version">{versionLabel}</span>}
        </span>
      </a>
      <div className="header-actions">
        {children}
        <button className="round-button" onClick={toggle} aria-label={label} title={label}>
          {theme === "dark" ? <Sun size={20} /> : <Moon size={20} />}
        </button>
      </div>
    </header>
  );
}

/** Whoever is signed in, behind their initial: their account, and the way out. */
function AccountMenu({
  me,
  onAccount,
  onSignOut,
}: {
  me: User;
  onAccount: () => void;
  onSignOut: () => void;
}) {
  const [open, setOpen] = useState(false);
  const wrap = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open) return;
    const away = (event: Event) => {
      if (!wrap.current?.contains(event.target as Node)) setOpen(false);
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key === "Escape") setOpen(false);
    };
    document.addEventListener("pointerdown", away);
    document.addEventListener("keydown", escape);
    return () => {
      document.removeEventListener("pointerdown", away);
      document.removeEventListener("keydown", escape);
    };
  }, [open]);
  const name = me.displayName || me.username;
  return (
    <div className="account-menu-wrap" ref={wrap}>
      <button
        className="avatar-button"
        aria-label={`Account: ${name}`}
        aria-expanded={open}
        aria-haspopup="menu"
        onClick={() => setOpen((value) => !value)}
      >
        {name.slice(0, 1).toUpperCase()}
      </button>
      {open && (
        <div className="account-menu" role="menu">
          <div className="account-menu-who">
            <strong>{name}</strong>
            <span>@{me.username}</span>
          </div>
          <button
            role="menuitem"
            onClick={() => {
              setOpen(false);
              onAccount();
            }}
          >
            <UserRound size={18} />
            My account
          </button>
          <button
            role="menuitem"
            onClick={() => {
              setOpen(false);
              onSignOut();
            }}
          >
            <LogOut size={18} />
            Sign out
          </button>
        </div>
      )}
    </div>
  );
}

function AccountStars({ children }: { children: ReactNode }) {
  const [problem, setProblem] = useState("");
  const stars = useStarState(setProblem);
  return (
    <StarsContext.Provider value={stars}>
      {problem && (
        <div className="edit-notice failed" role="alert">
          <TriangleAlert size={16} />
          <span>{problem}</span>
          <button className="icon-button" aria-label="Dismiss" onClick={() => setProblem("")}>
            <X size={16} />
          </button>
        </div>
      )}
      {children}
    </StarsContext.Provider>
  );
}

/** Where a file opens: in its folder, or in Shared with me when that's what is shared. */
function whereIs(file: string): { folder: string; view: "files" | "sharedFiles" } {
  if (isShared(file) && file.split("/").length <= 3) return { folder: "", view: "sharedFiles" };
  return { folder: file.slice(0, Math.max(0, file.lastIndexOf("/"))), view: "files" };
}

export default function App() {
  const [session, setSession] = useState<Session | null>(null);
  const [signOutCount, setSignOutCount] = useState(0);
  // Undefined until the host has said; null when it has no folder yet.
  const [library, setLibrary] = useState<LibraryState | null | undefined>(undefined);
  // Whether this Uncloud has backups to look in, so My files offers them only where it does.
  const [backupsAvailable, setBackupsAvailable] = useState(false);
  const [storage, setStorage] = useState<StorageReport | null>(null);
  const [error, setError] = useState("");
  // A link to a note, as a connected app gives one (docs/connected-apps.md). Which note it is comes after the hash, which no
  // browser sends to the host, nor keeps in what it says of where somebody came from. Taken off the address, like the others.
  const [askedForNote] = useState(() => {
    if (!new URLSearchParams(window.location.search).has("note")) return null;
    const note = readPath();
    window.history.replaceState(null, "", window.location.pathname);
    return note || null;
  });
  // A link to a file, likewise, as one in somebody's note leads to what they share. It opens where it is: in its folder, or
  // in Shared with me when that's what is shared.
  const [askedForFile] = useState(() => {
    if (!new URLSearchParams(window.location.search).has("file")) return null;
    const file = readPath();
    const { folder } = whereIs(file);
    window.history.replaceState(null, "", window.location.pathname + (folder && `#${encodeURIComponent(folder)}`));
    return file ? { path: file, view: whereIs(file).view } : null;
  });
  const [path, setPath] = useState(readPath);
  const [revision, setRevision] = useState(0);
  // Coming back from signing in to Dropbox means picking up where they were: adding files, at the
  // account they just signed in to, and told how it went. Read once and taken off the address, so
  // that reloading the page later isn't treated as arriving from Dropbox all over again.
  const [arriving, setArriving] = useState(() => {
    const outcome = new URLSearchParams(window.location.search).get("dropbox");
    if (outcome)
      window.history.replaceState(null, "", window.location.pathname + window.location.hash);
    return outcome;
  });
  const [dialog, setDialog] = useState<Dialog>(() => (arriving ? "add" : null));
  // Where to add files from, when that's been said already.
  const [addFrom, setAddFrom] = useState<"evernote" | "notion" | null>(null);
  // Sent from the Uncloud menu on the host Mac, which opens Settings rather than leaving somebody
  // to find it — after signing in, if they have to. Taken off the address, like the others, so a
  // reload doesn't reopen it.
  const [askedForSettings, setAskedForSettings] = useState(() => {
    const params = new URLSearchParams(window.location.search);
    if (!params.has("settings")) return false;
    params.delete("settings");
    const rest = params.toString();
    window.history.replaceState(
      null,
      "",
      window.location.pathname + (rest ? `?${rest}` : "") + window.location.hash,
    );
    return true;
  });
  // Arriving from the QR code the Uncloud app shows on a computer it's setting up: that computer
  // has asked to be added, and this person approves it on Computers — after signing in, if they
  // have to. Taken off the address too, so a reload later doesn't ask all over again.
  const [approving, setApproving] = useState(() => {
    const params = new URLSearchParams(window.location.search);
    const id = params.get("pair");
    if (id) {
      params.delete("pair");
      const rest = params.toString();
      window.history.replaceState(
        null,
        "",
        window.location.pathname + (rest ? `?${rest}` : "") + window.location.hash,
      );
    }
    return id;
  });
  // Mail's way to Proton Mail Bridge's setup, for an administrator: Settings, opened there.
  const [bridgeFocus, setBridgeFocus] = useState(false);
  // Which part of Settings is open. The sidebar opens its overview; a page that needs something
  // turned on opens the section it's in.
  const [settingsSection, setSettingsSection] = useState<SettingsSection>("overview");
  // Joining a channel by invitation lands somebody with an account in Chat, opened on it. Taken off
  // the address like the others.
  const [askedForChat] = useState(() => {
    const params = new URLSearchParams(window.location.search);
    if (!params.has("chat")) return false;
    params.delete("chat");
    const rest = params.toString();
    window.history.replaceState(
      null,
      "",
      window.location.pathname + (rest ? `?${rest}` : "") + window.location.hash,
    );
    return true;
  });
  // Back from signing in to Google for a calendar, on the host's own computer: how it went, said on
  // Calendar's accounts. Taken off the address like the others, so a reload doesn't say it again.
  const [googled, setGoogled] = useState<GoogleOutcome | null>(() => {
    const params = new URLSearchParams(window.location.search);
    const said = params.get("calendar");
    if (said === null) return null;
    const newAccount = said === "connected" ? params.get("calendarAccount") : null;
    params.delete("calendar");
    params.delete("calendarAccount");
    const rest = params.toString();
    window.history.replaceState(
      null,
      "",
      window.location.pathname + (rest ? `?${rest}` : "") + window.location.hash,
    );
    const result = said === "connected" || said === "denied" || said === "expired" ? said : "failed";
    return { result, newAccount };
  });
  const googleSaid = useCallback(() => setGoogled(null), []);
  const [view, setView] = useState<View>(() =>
    googled ? "calendarAccounts" : approving ? "sync" : askedForSettings ? "settings" : askedForChat ? "chat" : askedForNote ? "notes" : (askedForFile?.view ?? (arriving || path ? "files" : "home")),
  );
  // Held in state rather than a ref alone: the dialog is only rendered once there is a session to
  // show, so an "open" decided before that — arriving back from Dropbox, say — would otherwise be
  // made against an element that does not exist yet, and nothing would reopen it when it appeared.
  const [dialogElement, setDialogElement] = useState<HTMLDialogElement | null>(null);
  const sidebar = useCompactSidebar();

  const me = session?.user ?? null;
  // Passwords is in the sidebar for whoever has a vault, turned off or not (the page says how to
  // get it back), and for an administrator while the vault is on, to set it up. Read again on each
  // page, so it appears once somebody's given Passwords.
  const [passwords, setPasswords] = useState(false);
  const signedIn = me?.id;
  // Whose the pages open here are: what one person typed is never sent as anybody else.
  useLayoutEffect(() => unsavedWork.signedInAs(signedIn ?? null), [signedIn]);
  const isAdmin = me?.isAdmin;
  useEffect(() => {
    if (!signedIn) return;
    const controller = new AbortController();
    api<PasswordsPage>("/vault", { signal: controller.signal })
      .then((page) =>
        setPasswords(page.on && (isAdmin === true || page.account !== null)),
      )
      .catch(() => {
        // An older host, or one that couldn't answer: no Passwords, and nothing else changes.
      });
    return () => controller.abort();
  }, [signedIn, isAdmin, view]);
  // Mail is in the sidebar for whoever has it turned on, which an administrator does under People
  // (docs/mail.md). Read again on each page, so it appears once somebody's given it.
  const [mailOn, setMailOn] = useState(false);
  // Calendar is the same (docs/calendar.md).
  const [calendarOn, setCalendarOn] = useState(false);
  // Chat is in it for everybody, unless an administrator has turned it off for them (docs/chat.md).
  const [chatOn, setChatOn] = useState(false);
  // Calls are for everybody, once an administrator has turned them on for the whole house (docs/calls.md).
  const [callsOn, setCallsOn] = useState(false);
  const [callsAt, setCallsAt] = useState<string | null>(null);
  // Who it's been asked for: Home waits to know what to offer them.
  const [askedOf, setAskedOf] = useState<string | null>(null);
  useEffect(() => {
    if (!signedIn) return;
    const controller = new AbortController();
    api<Session>("/session", { signal: controller.signal })
      .then((answer) => {
        setMailOn(answer.mail === true);
        setCalendarOn(answer.calendar === true);
        setChatOn(answer.chat === true);
        setCallsOn(answer.calls === true);
        setCallsAt(answer.calls === true ? (answer.callsAt ?? window.location.origin) : null);
      })
      .catch(() => {
        // An older host, or one that couldn't answer: no Mail, and nothing else changes.
      })
      .finally(() => {
        if (!controller.signal.aborted) setAskedOf(signedIn);
      });
    return () => controller.abort();
  }, [signedIn, view]);
  const onImported = useCallback(() => setRevision((value) => value + 1), []);
  const filesChanged = onImported;
  const imports = useImportJob(me != null && library?.rootPath != null, onImported);
  const uploads = useUpload(me != null, onImported);
  // Why what was uploaded to be read from — Evernote's export files, or the zips iCloud and Google
  // export — didn't start coming in once it had, when it didn't.
  const [bringProblem, setBringProblem] = useState<string | null>(null);
  const startImport = imports.start;
  // One import at a time. Files that land while one is going are remembered, not failed: the one
  // going may have looked before they were in the folder. Kept for each place on its own.
  const followUps = useRef(new Map<string, { current: FollowUp }>());

  /**
   * Brings in everything that has been added to one of the places that are read from files in My
   * files: Evernote's export files become notebooks of notes, and an export's zips become photos and
   * documents. Asked for as soon as the files have finished arriving, so choosing them is the only
   * step there is; anything already brought in is passed over, so it's never more than what's new.
   * One asked for while an import is already going waits, and runs when it finishes. An import
   * brings so many files at most, and a photo library can have more, so for those it carries on
   * until everything is in or somebody stops it.
   */
  const bringHome = useCallback(
    async (source: string, name: string, what: string, carryOn: boolean) => {
      let gate = followUps.current.get(source);
      if (!gate) followUps.current.set(source, (gate = { current: { going: false, again: false } }));
      const pause = (ms: number) => new Promise((resolve) => window.setTimeout(resolve, ms));
      const latestJob = async () => (await api<{ job: ImportJob | null }>("/imports/job")).job;
      const problem = (message: string) =>
        `Your ${name} files uploaded, but ${what} ${message} To try again, open Add files, then ${name}.`;
      try {
        const message = await bringNotesWhenFree(
          gate,
          async () => {
            setBringProblem(null);
            await importEverything(
              async () => {
                const { job } = await api<{ job: ImportJob }>("/imports", {
                  method: "POST",
                  body: JSON.stringify({ source, remotePaths: ["/"], label: name }),
                });
                startImport(job);
                return job;
              },
              async (job) => {
                for (;;) {
                  await pause(700);
                  const latest = await latestJob();
                  if (latest?.id !== job.id || !latest.running) return latest;
                }
              },
              carryOn,
            );
          },
          async () => {
            for (;;) {
              if (!(await latestJob())?.running) return;
              await pause(700);
            }
          },
        );
        if (message) setBringProblem(problem(message));
      } catch (failure: unknown) {
        if (failure instanceof SignedOutError) return;
        setBringProblem(problem(failure instanceof Error ? failure.message : "Uncloud didn’t respond."));
      }
    },
    [startImport],
  );
  const bringEvernoteHome = useCallback(
    () => bringHome(EVERNOTE, "Evernote", "the notes weren’t added.", false),
    [bringHome],
  );
  /** What's in an export's zips, brought in once they've arrived. */
  const bringExportHome = useCallback(
    (id: string) => bringHome(id, EXPORT_PLACES[id]?.name ?? id, "nothing was added from them.", true),
    [bringHome],
  );

  // An event somebody has just been reminded of, on its way to being opened; and how often theirs may have changed, to ask again.
  const [reminded, setReminded] = useState<CalendarEvent | null>(null);

  // A session that ends while the app is open returns everyone to the sign-in screen rather
  // than to a page of errors nobody can act on.
  const signedOut = useCallback((keepAsking = false) => {
    setSession((current) =>
      current ? { ...current, user: null, guests: undefined } : { setupNeeded: false, hostConfigured: false, user: null },
    );
    setSignOutCount((count) => count + 1);
    setLibrary(undefined);
    setStorage(null);
    setReminded(null);
    setOpening(null);
    setOpeningNote(null);
    setOpeningMail(null);
    setOpeningChat(null);
    setAskedOf(null);
    forgetOutgoing();
    // A computer asking to be added was asking whoever opened its code. Left unanswered, it isn't
    // put to whoever signs in next on this browser, who would be adding somebody else's computer
    // to their own account — unless whoever opened it signed out from the question itself, having
    // found this browser signed in to an account that isn't theirs, to answer it as themselves.
    if (!keepAsking) setApproving(null);
  }, []);

  const calendarOpen = (view === "calendar" || view === "calendarBooking" || view === "calendarAccounts") && library?.rootPath != null;
  const calendarSettings = useCalendarSettings(signedIn, calendarOpen, signedOut);
  const remindedOpened = useCallback(() => setReminded(null), []);
  const [quickEventOpen, setQuickEventOpen] = useState(false);
  const [eventsChanged, setEventsChanged] = useState(0);
  const onEvents = useCallback(() => setEventsChanged((value) => value + 1), []);

  // Each time something's new in either, Home's widgets read it again.
  const [mailChanged, setMailChanged] = useState(0);
  const mailRead = useCallback(() => setMailChanged((value) => value + 1), []);
  const [chatChanged, setChatChanged] = useState(0);
  const chatRead = useCallback(() => setChatChanged((value) => value + 1), []);
  // Unread in the inboxes, beside Mail in the sidebar. Mail says it itself while it's open.
  const mailOpen = (view === "mail" || view === "mailAccounts") && library?.rootPath != null;
  const [mailUnread, setMailUnread] = useMailUnread(signedIn ?? null, mailOn && !mailOpen, signedOut, mailRead);
  // New direct messages and mentions, beside Chat. Chat says it itself while it's open.
  const chatOpen = view === "chat" && library?.rootPath != null;
  const [chatAttention, setChatAttention] = useChatAttention(
    signedIn ?? null,
    chatOn && !chatOpen && library?.rootPath != null,
    signedOut,
    chatRead,
  );
  // Looked at here is looked at on their phone, whose icon has a number of what hasn't been.
  useLooked(signedIn ?? null, view === "mail" && mailOpen ? "mail" : chatOpen ? "chat" : calendarOpen && view !== "calendarAccounts" ? "calendar" : null);
  // Comments people left on your files since you last looked, beside Shared links, which lists them.
  const [commentsUnseen, setCommentsUnseen] = useUnseenComments(
    library?.rootPath != null ? (signedIn ?? null) : null,
    signedOut,
  );
  // Files, notes and lists people here have shared that are yet to be looked at, beside each in the sidebar.
  const [newShared, sawShared] = useNewShared(library?.rootPath != null ? (signedIn ?? null) : null, signedOut);
  // A file to open in My files once its folder is listed, from a comment on it.
  const [opening, setOpening] = useState<string | null>(askedForFile?.path ?? null);
  const opened = useCallback(() => setOpening(null), []);
  // Or only to show there, from Notes and To-dos.
  const [onlyShow, setOnlyShow] = useState(false);
  // A note to open in Notes, from a to-do that's in it.
  const [openingNote, setOpeningNote] = useState<string | null>(askedForNote);
  const openedNote = useCallback(() => setOpeningNote(null), []);
  // A conversation to open in Mail or Chat, from Home.
  const [openingMail, setOpeningMail] = useState<number | null>(null);
  const openedMail = useCallback(() => setOpeningMail(null), []);
  const [openingChat, setOpeningChat] = useState<string | null>(null);
  const openedChat = useCallback(() => setOpeningChat(null), []);
  // Where they were going when the page had to start again as a newer version of itself.
  const [returning, setReturning] = useState(takePlace);
  useLayoutEffect(() => {
    if (!signedIn || !returning) return;
    setReturning(null);
    if (returning.user !== signedIn) return;
    setView(returning.view as View);
    setOpeningNote(returning.note ?? null);
    if (returning.view === "calendar") setReminded(returning.reminder ?? null);
    if (!returning.file) return;
    // Found by searching, it can be in another folder than the one that was open.
    navigate(returning.file.slice(0, Math.max(0, returning.file.lastIndexOf("/"))));
    setOpening(returning.file);
  }, [signedIn, returning]);

  useEffect(() => {
    const controller = new AbortController();
    api<Session>("/session", { signal: controller.signal })
      .then((answer) => {
        if (controller.signal.aborted) return;
        if (signOutCount === 0) setSession(answer);
        // The host's guest setting may have changed while the account was signed in.
        else setSession((current) => (current && !current.user ? { ...current, guests: answer.guests } : current));
      })
      .catch((failure: unknown) => {
        if (!controller.signal.aborted && signOutCount === 0)
          setError(failure instanceof Error ? failure.message : "Couldn’t reach Uncloud.");
      });
    return () => controller.abort();
  }, [signOutCount]);

  useEffect(() => {
    if (!me) return;
    const controller = new AbortController();
    api<LibraryState>("/library", { signal: controller.signal })
      .then(setLibrary)
      .catch((failure: unknown) => {
        if (controller.signal.aborted) return;
        if (failure instanceof SignedOutError) signedOut();
        // A host with no folder yet is not an error for a member; the screen below says so.
        else setLibrary(null);
      });
    return () => controller.abort();
  }, [me, revision, signedOut]);

  useEffect(() => {
    if (!me) return;
    const controller = new AbortController();
    api<{ configured: boolean }>("/backups/available", { signal: controller.signal })
      .then((answer) => setBackupsAvailable(answer.configured))
      .catch(() => {
        // A host from before backups, or one that can't say: nothing to offer.
      });
    return () => controller.abort();
  }, [me, revision]);

  // How much room is left is on screen all the time, so it is kept current: every minute, and
  // every few seconds while files are arriving — imported or sent — and the number is visibly moving.
  const filling = imports.running || uploads.running;
  useEffect(() => {
    if (!library?.rootPath) return;
    const controller = new AbortController();
    const read = () =>
      api<StorageReport>("/storage", { signal: controller.signal })
        .then(setStorage)
        .catch(() => {
          // A drive that won't say how full it is shouldn't take the app down with it.
        });
    void read();
    const timer = window.setInterval(() => void read(), filling ? 5000 : 60000);
    return () => {
      controller.abort();
      window.clearInterval(timer);
    };
  }, [library?.rootPath, revision, filling]);

  // A file dropped where nothing takes it would be opened by the browser in place of Uncloud, and
  // an upload under way would go with it. Only somewhere that takes files says it does.
  useEffect(() => {
    const refuse = (event: DragEvent) => {
      if (event.defaultPrevented || !event.dataTransfer?.types.includes("Files")) return;
      event.preventDefault();
      if (event.type === "dragover") event.dataTransfer.dropEffect = "none";
    };
    window.addEventListener("dragover", refuse);
    window.addEventListener("drop", refuse);
    return () => {
      window.removeEventListener("dragover", refuse);
      window.removeEventListener("drop", refuse);
    };
  }, []);

  useEffect(() => {
    const onHash = () => {
      const next = readPath();
      setPath(next);
      // Back from Home to a folder, which is in My files.
      if (next) setView((current) => (current === "home" ? "files" : current));
    };
    window.addEventListener("hashchange", onHash);
    return () => window.removeEventListener("hashchange", onHash);
  }, []);

  useEffect(() => {
    // Going from one dialog straight to another keeps the same one open; opening it twice throws.
    if (dialog) {
      if (!dialogElement?.open) dialogElement?.showModal();
    } else dialogElement?.close();
  }, [dialog, dialogElement]);

  // Settings and People are for whoever looks after this Uncloud. Anybody else sent to them gets
  // Home instead of an empty page.
  useEffect(() => {
    if ((view === "settings" || view === "users") && me && !me.isAdmin) setView("home");
  }, [view, me]);

  // Spent once somebody is signed in, whether they arrived signed in or signed in to get there, so
  // signing out and back in later lands on Home as usual.
  useEffect(() => {
    if (me) setAskedForSettings(false);
  }, [me]);

  function closeDialog() {
    setDialog(null);
    setAddFrom(null);
    // Spent on the dialog it opened. Kept any longer, opening Add files again later would land on
    // Dropbox and repeat how that sign-in went, as though another had just finished.
    setArriving(null);
  }

  /** A folder in My files, from a page other than My files too. */
  function browse(folder: string) {
    setView("files");
    navigate(folder);
  }

  /** A file shown where it is in My files, with its details. */
  function showFile(file: string) {
    browse(file.slice(0, file.lastIndexOf("/")));
    setOnlyShow(true);
    setOpening(file);
  }

  function navigate(nextPath: string) {
    window.location.hash = encodeURIComponent(nextPath);
    setPath(nextPath);
    window.scrollTo({ top: 0 });
  }

  function show(next: View) {
    setView(next);
    setBridgeFocus(false);
    if (next === "settings") setSettingsSection("overview");
    // Home's address is the plain one, so loading it again is Home again rather than the last folder open.
    if (next === "files" || next === "home") navigate("");
    else window.scrollTo({ top: 0 });
  }

  /** Settings, opened on one section of it. */
  function openSettings(section: SettingsSection) {
    show("settings");
    setSettingsSection(section);
  }

  function onSignedIn(user: User) {
    setSession({ setupNeeded: false, hostConfigured: true, user });
    setError("");
    // The Mac menu opens /?settings before this browser is signed in. Keep that request, the way a
    // computer asking to be added is kept, instead of leaving an admin on Home. A link to a file or a note is kept too.
    const file = opening === null ? null : whereIs(opening);
    setView(
      googled ? "calendarAccounts" : approving ? "sync" : askedForSettings && user.isAdmin ? "settings"
        : (file?.view ?? (openingNote ? "notes" : arriving ? "files" : "home")),
    );
    navigate(file?.folder ?? "");
  }

  async function signOut(keepAsking = false) {
    // What's just been typed in a note is saved first, or somebody says to leave it.
    if (!(await unsavedWork.finish())) {
      if (!window.confirm("Your latest changes aren’t saved. Sign out and lose them?")) return;
      unsavedWork.abandon();
    }
    calendarSettings.cancel();
    try {
      await api("/session", { method: "DELETE" });
    } catch {
      // Whether or not the host heard, this browser is done with the session.
    }
    signedOut(keepAsking);
  }

  if (error)
    return (
      <div className="app-shell">
        <Header />
        <main>
          <div className="main-content">
            <div className="empty-state connection-error" role="alert">
              <HardDrive size={35} />
              <h1>Can’t reach Uncloud</h1>
              <p>{error}</p>
              <p className="muted">Check that the Uncloud computer is on.</p>
              <button className="button primary" onClick={() => window.location.reload()}>
                Try again
              </button>
            </div>
          </div>
        </main>
      </div>
    );

  if (!session)
    return (
      <div className="app-shell">
        <Header />
        <main>
          <div className="main-content">
            <div className="file-loading" role="status">
              <LoaderCircle className="spin" size={24} />
              Opening Uncloud…
            </div>
          </div>
        </main>
      </div>
    );

  if (!me)
    return (
      <div className="app-shell">
        <Header />
        <main>
          <div className="main-content">
            <SignIn
              session={session}
              onSignedIn={onSignedIn}
              // Arrived from a computer's "Sign in to connect", or its QR code: said, so a sign-in
              // page on its own isn't a surprise.
              purpose={
                approving
                  ? {
                      title: "Sign in to add a computer",
                      lead: "A computer is asking to sync with your files. Sign in, then choose whether to add it.",
                    }
                  : undefined
              }
            />
          </div>
        </main>
      </div>
    );

  if (library === undefined)
    return (
      <div className="app-shell">
        <Header />
        <main>
          <div className="main-content">
            <div className="file-loading" role="status">
              <LoaderCircle className="spin" size={24} />
              Opening Uncloud…
            </div>
          </div>
        </main>
      </div>
    );

  const hasFolder = library?.rootPath != null;

  // Setting up: one thing to do, so nothing else on screen.
  if (!hasFolder && me.isAdmin && view !== "account")
    return (
      <div className="app-shell">
        <Header>
          <AccountMenu me={me} onAccount={() => show("account")} onSignOut={() => void signOut()} />
        </Header>
        <main>
          <div className="main-content">
            <HostSetup onSaved={() => setRevision((value) => value + 1)} />
          </div>
        </main>
      </div>
    );

  // A computer asking to be added: that question alone. After setup, for an admin who hasn't
  // chosen where files go yet, since approving needs that; and kept through a visit to My
  // account, so the question is still there afterwards until it's answered.
  if (approving && view !== "account")
    return (
      <div className="app-shell">
        <Header>
          <AccountMenu me={me} onAccount={() => show("account")} onSignOut={() => void signOut()} />
        </Header>
        <main>
          <div className="main-content">
            <PairApproval
              id={approving}
              me={me}
              onDone={() => {
                setApproving(null);
                setView("sync");
              }}
              // "Not you?": the wrong account is signed in, so the question waits for the right one.
              onSignOut={() => void signOut(true)}
            />
          </div>
        </main>
      </div>
    );

  const navItem = (
    target: View,
    icon: ReactNode,
    label: string,
    {
      disabled = false,
      unread = null,
      kind = "unread",
    }: {
      disabled?: boolean;
      unread?: number | null;
      /** What the count is of, as a screen reader and the compact sidebar's tooltip say it. */
      kind?: string;
    } = {},
  ) => {
    const counted = unread !== null && unread > 0;
    const said = counted ? `${unread.toLocaleString()} ${kind}` : "";
    // Under another in the sidebar, its name alone beside the sidebar's full width; and the one it's
    // under keeps its color while one of its own is open.
    const under = UNDER[target] !== undefined;
    // A folder somebody shares is in what's shared, wherever it was opened from.
    const here = view === "files" && isShared(path) ? "sharedFiles" : view;
    return (
      <button
        className={`nav-item${under ? " sub" : ""}${here === target ? " active" : UNDER[here] === target ? " within" : ""}`}
        aria-current={here === target ? "page" : undefined}
        onClick={() => show(target)}
        disabled={disabled}
        title={sidebar.compact ? (counted ? `${label} · ${said}` : label) : undefined}
      >
        {icon}
        {label}
        {counted && (
          <>
            {/* Down to an icon, a badge on it; with its name, after the name. Kept short either way. */}
            <span className="nav-count" aria-hidden="true">
              {unread > 99 ? "99+" : unread}
            </span>
            <span className="sr-only">, {said}</span>
          </>
        )}
      </button>
    );
  };

  // What's on its way in, or how it went: over My files, and over Notes, which some of it becomes.
  const arrivals = (
    <>
      {/* Uploads a page went away from before they were in, for the same files added again to pick up. */}
      {uploads.unfinished.map((upload) => (
        <UnfinishedStatus
          key={upload.id}
          upload={upload}
          onPlace={async () => {
            await uploads.place(upload);
            // Put in place after an import had the folder: the notes still need bringing in.
            if (upload.destination === EVERNOTE_FOLDER) void bringEvernoteHome();
            const exported = Object.keys(EXPORT_PLACES).find(
              (id) => EXPORT_PLACES[id].folder === upload.destination,
            );
            if (exported) void bringExportHome(exported);
          }}
          onThrowAway={() => uploads.throwAway(upload.id)}
        />
      ))}
      {/* Each upload from this device, in the order they go: on its way, waiting its turn, or how it went. */}
      {uploads.uploads.map((upload) => (
        <UploadStatus
          key={upload.key}
          upload={upload}
          onStop={() => uploads.stop(upload.key)}
          onDismiss={() => uploads.dismiss(upload.key)}
          onOpen={browse}
          onDecide={(merge) => uploads.decide(upload.key, merge)}
        />
      ))}
      {bringProblem && (
        <section className="import-progress import-outcome failed" role="alert">
          <div className="import-progress-head">
            <strong>
              <TriangleAlert size={16} />
              {bringProblem}
            </strong>
            <button
              className="icon-button"
              onClick={() => setBringProblem(null)}
              aria-label="Dismiss"
              title="Dismiss"
            >
              <X size={16} />
            </button>
          </div>
        </section>
      )}
      {imports.job && (
        <ImportStatus
          job={imports.job}
          onStop={() => void imports.stop()}
          onDismiss={imports.dismiss}
          onOpen={browse}
        />
      )}
    </>
  );

  const sidebarLabel = sidebar.compact ? "Expand the sidebar" : "Collapse the sidebar";

  return (
    <div className="app-shell">
      <Header
        onHome={() => show("home")}
        lead={
          <button
            className="sidebar-toggle"
            onClick={sidebar.toggle}
            aria-label={sidebarLabel}
            title={sidebarLabel}
            aria-expanded={!sidebar.compact}
            aria-controls="sidebar"
          >
            {sidebar.compact ? <PanelLeftOpen size={20} /> : <PanelLeftClose size={20} />}
          </button>
        }
      >
        <AccountMenu me={me} onAccount={() => show("account")} onSignOut={() => void signOut()} />
      </Header>
      <div className="app-body">
        <aside className={`sidebar${sidebar.compact ? " compact" : ""}`} id="sidebar">
          <nav className="sidebar-section" aria-label="Main">
            {navItem("home", <House size={20} />, "Home")}
            {navItem("files", <Files size={20} />, "My files")}
            {/* The favorites among them and what's done to files, under them: each one opens a folder in My files. */}
            {navItem("favorites", <Star size={18} />, "Favorites", { disabled: !hasFolder })}
            {navItem("sharedFiles", <UsersRound size={18} />, "Shared with me", { disabled: !hasFolder, unread: newShared.files, kind: "newly shared" })}
            {navItem("shares", <Link2 size={18} />, "Shared links", {
              disabled: !hasFolder,
              unread: view === "shares" ? null : commentsUnseen,
              kind: "new comments",
            })}
            {navItem("sync", <Laptop size={18} />, "Computers", { disabled: !hasFolder })}
            {backupsAvailable && navItem("backups", <History size={18} />, "Backups", { disabled: !hasFolder })}
            {navItem("notes", <NotebookPen size={20} />, "Notes", { disabled: !hasFolder, unread: newShared.notes, kind: "newly shared" })}
            {navItem("todos", <ListTodo size={18} />, "To-dos", { disabled: !hasFolder, unread: newShared.lists, kind: "newly shared" })}
            {(mailOn || view === "mail" || view === "mailAccounts") && (
              <>
                {navItem("mail", <MailIcon size={20} />, "Mail", { disabled: !hasFolder, unread: mailUnread })}
                {navItem("mailAccounts", <AtSign size={18} />, "Accounts", { disabled: !hasFolder })}
              </>
            )}
            {(calendarOn || view === "calendar" || view === "calendarBooking" || view === "calendarAccounts") && (
              <>
                {navItem("calendar", <CalendarDays size={20} />, "Calendar", { disabled: !hasFolder })}
                {navItem("calendarBooking", <CalendarPlus size={18} />, "Booking links", { disabled: !hasFolder })}
                {navItem("calendarAccounts", <CalendarCog size={18} />, "Accounts", { disabled: !hasFolder })}
              </>
            )}
            {(chatOn || view === "chat") &&
              navItem("chat", <MessagesSquare size={20} />, "Chat", { disabled: !hasFolder, unread: chatAttention })}
            {(callsOn || view === "calls") && navItem("calls", <Video size={20} />, "Calls")}
            {(passwords || view === "passwords") && navItem("passwords", <KeyRound size={20} />, "Passwords")}
          </nav>
          {me.isAdmin && (
            <nav className="sidebar-section" aria-label="Manage">
              <span className="nav-label">Manage</span>
              {navItem("users", <Users size={20} />, "People")}
              {navItem("settings", <Settings2 size={20} />, "Settings")}
            </nav>
          )}
          {/* Trash keeps its place at the foot, above how much room is left, wherever the rest ends. */}
          <div className="sidebar-end">
            <div className="sidebar-section sidebar-trash">
              {navItem("bin", <Trash2 size={20} />, "Trash", { disabled: !hasFolder })}
            </div>
            {hasFolder && (
              <div className="sidebar-pill">
                <StoragePill storage={storage} />
              </div>
            )}
          <div className="sidebar-bottom">
            {hasFolder ? (
              <StorageCard storage={storage} isAdmin={me.isAdmin} />
            ) : (
              <div className="drive-card">
                <div className="drive-icon">
                  <HardDrive size={20} />
                  <span className="status-dot" />
                </div>
                <strong>Almost ready</strong>
                <p>
                  {me.isAdmin
                    ? "Choose where files are stored."
                    : "Waiting for an admin to finish setup."}
                </p>
              </div>
            )}
          </div>
          </div>
        </aside>
        <main>
          <PlaceContext value={{ user: me.id, view, note: openingNote, reminder: view === "calendar" ? reminded : null }}>
          <CallsContext value={callsAt}>
          <div className={`main-content${view === "mail" || view === "calendar" ? " mail-content" : view === "chat" || view === "notes" ? " mail-content chat-content" : ""}`}>
            <AccountStars key={me.id}>
            <PageDrafts host="own" account={me.id} />
            {me.isAdmin && (
              <AddressNotice inAccessSettings={view === "settings" && settingsSection === "access"} onSignedOut={signedOut} />
            )}
            {view === "account" ? (
              <MyAccount
                key={me.id}
                me={me}
                onOpenAccess={me.isAdmin ? () => openSettings("access") : undefined}
                onSignedOut={signedOut}
              />
            ) : view === "settings" && me.isAdmin ? (
              <>
                <div className="page-heading">
                  <h1>Settings</h1>
                </div>
                <SettingsView
                  section={settingsSection}
                  onSection={(section) => {
                    setSettingsSection(section);
                    setBridgeFocus(false);
                  }}
                  hasFolder={hasFolder}
                  rootPath={library?.rootPath ?? null}
                  onChanged={() => setRevision((value) => value + 1)}
                  onOpenPeople={() => show("users")}
                  onOpenBackups={backupsAvailable && hasFolder ? () => show("backups") : undefined}
                  onCalls={setCallsOn}
                  onSignedOut={signedOut}
                  bridgeFocus={bridgeFocus}
                />
              </>
            ) : hasFolder && view === "home" ? (
              <Later
                key="home"
                fallback={
                  <div className="file-loading" role="status">
                    <LoaderCircle className="spin" size={24} />
                    Opening Home…
                  </div>
                }
              >
                {askedOf === me.id ? (
                  <Home
                    userId={me.id}
                    mail={mailOn}
                    calendar={calendarOn}
                    chat={chatOn}
                    mailUnread={mailUnread}
                    mailChanged={mailChanged}
                    chatChanged={chatChanged}
                    onSignedOut={signedOut}
                    onOpenTodos={() => show("todos")}
                    onOpenCalendar={(event) => {
                      setReminded(event);
                      show("calendar");
                    }}
                    onOpenMail={(conversation) => {
                      setOpeningMail(conversation);
                      show("mail");
                    }}
                    onOpenChat={(conversation) => {
                      setOpeningChat(conversation);
                      show("chat");
                    }}
                  />
                ) : (
                  <div className="file-loading" role="status">
                    <LoaderCircle className="spin" size={24} />
                    Opening Home…
                  </div>
                )}
              </Later>
            ) : hasFolder && (view === "mail" || view === "mailAccounts") ? (
              // One Mail for both its pages, so going to Accounts and back keeps the mailbox as it was.
              <Later
                key="mail"
                fallback={
                  <div className="file-loading" role="status">
                    <LoaderCircle className="spin" size={24} />
                    Opening Mail…
                  </div>
                }
              >
                <Mail
                  page={view === "mailAccounts" ? "accounts" : "mail"}
                  onSignedOut={signedOut}
                  onUnread={setMailUnread}
                  opening={openingMail}
                  onOpened={openedMail}
                  onSetUpBridge={
                    me.isAdmin
                      ? () => {
                          openSettings("mail");
                          setBridgeFocus(true);
                        }
                      : undefined
                  }
                />
              </Later>
            ) : calendarOpen ? (
              // One Calendar for all its pages, so going to Accounts and back keeps the week it was on.
              <Later
                key="calendar"
                fallback={
                  <div className="file-loading" role="status">
                    <LoaderCircle className="spin" size={24} />
                    Opening Calendar…
                  </div>
                }
              >
                <Calendar
                  page={view === "calendarAccounts" ? "accounts" : view === "calendarBooking" ? "booking" : "calendar"}
                  outcome={googled}
                  onOutcome={googleSaid}
                  onSignedOut={signedOut}
                  weekStart={calendarSettings.weekStart}
                  weekStartError={calendarSettings.error}
                  onWeekStart={(weekStart) => calendarSettings.choose({ weekStart })}
                  reminders={calendarSettings.reminders}
                  onReminders={(reminders) => calendarSettings.choose({ reminders })}
                  opening={reminded}
                  onOpened={remindedOpened}
                  onQuickEventOpen={setQuickEventOpen}
                  onEvents={onEvents}
                  onConnectMail={mailOn ? () => show("mailAccounts") : undefined}
                />
              </Later>
            ) : hasFolder && view === "chat" ? (
              <Later
                key="chat"
                fallback={
                  <div className="file-loading" role="status">
                    <LoaderCircle className="spin" size={24} />
                    Opening Chat…
                  </div>
                }
              >
                <Chat onSignedOut={signedOut} onAttention={setChatAttention} opening={openingChat} onOpened={openedChat} />
              </Later>
            ) : view === "calls" ? (
              <Later
                key="calls"
                fallback={
                  <div className="file-loading" role="status">
                    <LoaderCircle className="spin" size={24} />
                    Opening Calls…
                  </div>
                }
              >
                <CallsView onSignedOut={signedOut} onOpenAccess={me.isAdmin ? () => openSettings("access") : undefined} />
              </Later>
            ) : hasFolder && view === "notes" ? (
              <Later
                key="notes"
                fallback={
                  <div className="file-loading" role="status">
                    <LoaderCircle className="spin" size={24} />
                    Opening Notes…
                  </div>
                }
              >
                <Notes
                  userId={me.id}
                  onSignedOut={signedOut}
                  onAdd={(from) => {
                    setAddFrom(from);
                    setDialog("add");
                  }}
                  opening={openingNote}
                  onOpened={openedNote}
                  onShowFile={showFile}
                  isAdmin={me.isAdmin}
                  onShowLinks={() => show("shares")}
                  onOpenSettings={me.isAdmin ? () => openSettings("access") : undefined}
                  onChanged={filesChanged}
                  newShared={newShared.notes}
                  onSawShared={sawShared}
                  revision={revision}
                  status={arrivals}
                />
              </Later>
            ) : hasFolder && view === "todos" ? (
              <Later
                key="todos"
                fallback={
                  <div className="file-loading" role="status">
                    <LoaderCircle className="spin" size={24} />
                    Opening To-dos…
                  </div>
                }
              >
                <Todos
                  userId={me.id}
                  onSignedOut={signedOut}
                  onOpenNote={(note) => {
                    setOpeningNote(note);
                    show("notes");
                  }}
                  onShowFile={showFile}
                  isAdmin={me.isAdmin}
                  onShowLinks={() => show("shares")}
                  onOpenSettings={me.isAdmin ? () => openSettings("access") : undefined}
                  onSawShared={sawShared}
                />
              </Later>
            ) : view === "passwords" ? (
              <Passwords me={me} onOpenPeople={me.isAdmin ? () => show("users") : undefined} />
            ) : view === "users" && me.isAdmin ? (
              <UsersPanel me={me} />
            ) : hasFolder && view === "sync" ? (
              <SyncPanel
                me={me}
                onSignOut={() => void signOut()}
                onOpenSettings={me.isAdmin ? () => openSettings("access") : undefined}
              />
            ) : hasFolder && view === "backups" ? (
              <Backups
                // What comes back takes room the storage meter should show.
                onChanged={() => setRevision((value) => value + 1)}
                open={(folder) => {
                  setView("files");
                  navigate(folder);
                }}
              />
            ) : hasFolder && view === "shares" ? (
              <SharedLinks
                isAdmin={me.isAdmin}
                open={(folder) => {
                  setView("files");
                  navigate(folder);
                }}
                openFile={(file) => {
                  setView("files");
                  setOnlyShow(false);
                  navigate(file.includes("/") ? file.slice(0, file.lastIndexOf("/")) : "");
                  setOpening(file);
                }}
                onSeen={setCommentsUnseen}
                onOpenSettings={me.isAdmin ? () => openSettings("access") : undefined}
              />
            ) : hasFolder && view === "bin" ? (
              <Bin
                // Letting go of something frees room the storage meter should show.
                onChanged={() => setRevision((value) => value + 1)}
                open={(folder) => {
                  setView("files");
                  navigate(folder);
                }}
              />
            ) : hasFolder && (view === "favorites" || view === "sharedFiles") ? (
              <FileBrowser
                key={view}
                favorites={view === "favorites"}
                sharedWithMe={view === "sharedFiles"}
                opening={view === "sharedFiles" ? opening : null}
                onOpened={opened}
                onSeen={sawShared}
                rootPath={library!.rootPath!}
                drive={storage?.drive?.name}
                path=""
                revision={revision}
                navigate={browse}
                isAdmin={me.isAdmin}
                onShowLinks={() => show("shares")}
                onOpenSettings={me.isAdmin ? () => openSettings("access") : undefined}
                onSignedOut={signedOut}
                onChanged={() => setRevision((value) => value + 1)}
              />
            ) : hasFolder ? (
              <FileBrowser
                key="files"
                onShowShared={() => show("sharedFiles")}
                onSeen={sawShared}
                rootPath={library!.rootPath!}
                drive={storage?.drive?.name}
                path={path}
                revision={revision}
                navigate={navigate}
                onAdd={() => setDialog("add")}
                // Dropped onto the list: into the folder it shows, or the folder dropped on.
                onDropFiles={(folder, picked) => uploads.start(folder, picked)}
                isAdmin={me.isAdmin}
                onShowLinks={() => show("shares")}
                onOpenSettings={me.isAdmin ? () => openSettings("access") : undefined}
                onSignedOut={signedOut}
                opening={opening}
                onOpened={opened}
                onlyShow={onlyShow}
                // The storage meter, too: copying fills the drive and deleting frees it.
                onChanged={() => setRevision((value) => value + 1)}
                status={arrivals}
              />
            ) : (
              <div className="empty-state" role="status">
                <HardDrive size={35} />
                <h1>Almost ready</h1>
                <p>An admin still needs to choose where files are stored.</p>
                <p className="muted">Your files will be here once they do.</p>
              </div>
            )}
            </AccountStars>
          </div>
          </CallsContext>
          </PlaceContext>
        </main>
      </div>
      {hasFolder && (
        <Reminders
          key={me.id}
          who={me.id}
          calendar={calendarOn}
          revision={eventsChanged}
          quickEventOpen={quickEventOpen}
          onOpen={(reminder) => {
            if (reminder.todo) return show("todos");
            setReminded(reminder.event);
            show("calendar");
          }}
          onSignedOut={signedOut}
        />
      )}
      <dialog
        ref={setDialogElement}
        className="settings-dialog add-dialog"
        onCancel={closeDialog}
        onClose={closeDialog}
        aria-labelledby="dialog-title"
      >
        <div className="dialog-header">
          <h2 id="dialog-title">Add files</h2>
          <button className="icon-button" aria-label="Close" onClick={closeDialog}>
            <X size={20} />
          </button>
        </div>
        {dialog === "add" && hasFolder && (
          <AddFiles
            importing={imports.running}
            uploading={uploads.running}
            // Files from this device go into whichever folder is open behind the dialog.
            folder={path}
            deviceOnly={view === "files" && isShared(path)}
            storage={storage}
            arrivedFromDropbox={arriving}
            from={addFrom}
            onStarted={(job) => {
              imports.start(job);
              closeDialog();
            }}
            onUpload={async (picked) => {
              await uploads.start(path, picked);
              closeDialog();
            }}
            // Into the folder Evernote's export files are kept in, wherever My files is open, and
            // their notes brought in as soon as they've arrived.
            onUploadEvernote={async (picked) => {
              const { path: folder } = await api<{ path: string }>("/imports/evernote/folder", { method: "POST" });
              await uploads.start(folder, picked, () => void bringEvernoteHome());
              closeDialog();
            }}
            // Into the folder that export's zips are kept in, and what's in them brought in once
            // every one of them has arrived, since a photo and its date can be in different zips.
            onUploadExport={async (id, picked) => {
              const { path: folder } = await api<{ path: string }>(
                `/imports/exports/${encodeURIComponent(id)}/folder`,
                { method: "POST" },
              );
              await uploads.start(folder, picked, () => void bringExportHome(id));
              closeDialog();
            }}
          />
        )}
      </dialog>
    </div>
  );
}
