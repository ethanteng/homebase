import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";
import type { FormEvent, ReactNode } from "react";
import {
  Archive,
  ArrowLeft,
  ChevronDown,
  FileText,
  Folder,
  Inbox,
  LoaderCircle,
  Mail as MailIcon,
  Mails,
  RefreshCw,
  Search,
  SquarePen,
  Send,
  ShieldAlert,
  Star,
  Tag,
  Trash2,
  X,
} from "lucide-react";
import { api, ProblemError, SignedOutError } from "./api";
import { accountMarks, comesBefore, conversations, conversationsAmong, isAllMail, ownAddresses, shortDate } from "./mailApi";
import type {
  MailDraftSummary,
  MailKeptDraft,
  MailAccount,
  MailAccountMailboxes,
  MailChanges,
  MailConversation,
  MailConversationSummary,
  MailMailbox,
  MailMailboxes,
} from "./mailApi";
import { ConnectForm, DeleteKeptMail, MailAccountsPage } from "./MailAccounts";
import MailConversationView from "./MailConversation";
import MailCompose from "./MailCompose";
import type { ComposeStart, MailOutgoing } from "./MailCompose";
import MailRows from "./MailRows";
import type { ListPlace, MailRowsHandle, RowPick } from "./MailRows";
import MailTools, { MailManyTools } from "./MailTools";
import { latestSend, onOutgoing, outgoingNow, sendInBackground, takeFinished } from "./mailOutbox";
import type { MailSendOutcome } from "./mailOutbox";
import { inboxUnread } from "./mailUnread";
import Notice from "./Notice";
import type { MailAction } from "./MailTools";

const pause = (ms: number) => new Promise((resolve) => window.setTimeout(resolve, ms));

/** What's said once something is done to a conversation. */
const DONE: Record<MailAction["action"], (change: MailAction) => string> = {
  archive: () => "Archived.",
  delete: () => "Moved to Trash. It’s kept there for 30 days.",
  restore: () => "Put back in the inbox.",
  forget: () => "Deleted forever.",
  spam: () => "Moved to Junk.",
  notspam: () => "Moved to the inbox.",
  read: () => "Marked read.",
  unread: () => "Marked unread.",
  flag: () => "Starred.",
  unflag: () => "Star removed.",
  move: (change) => `Moved to ${change.folder}.`,
  label: (change) => `Labelled ${change.label}.`,
  unlabel: (change) => `${change.label} removed.`,
};

const counted = (count: number) => `${count.toLocaleString()} conversation${count === 1 ? "" : "s"}`;

/** What's said once something is done to conversations chosen together. */
const DONE_MANY: Record<MailAction["action"], (count: number, change: MailAction) => string> = {
  archive: (count) => `Archived ${counted(count)}.`,
  delete: (count) => `Moved ${counted(count)} to Trash. ${count === 1 ? "It’s" : "They’re"} kept there for 30 days.`,
  restore: (count) => `Put ${counted(count)} back in the inbox.`,
  forget: (count) => `Deleted ${counted(count)} forever.`,
  spam: (count) => `Moved ${counted(count)} to Junk.`,
  notspam: (count) => `Moved ${counted(count)} to the inbox.`,
  read: (count) => `Marked ${counted(count)} read.`,
  unread: (count) => `Marked ${counted(count)} unread.`,
  flag: (count) => `Starred ${counted(count)}.`,
  unflag: (count) => `Removed the star from ${counted(count)}.`,
  move: (count, change) => `Moved ${counted(count)} to ${change.folder}.`,
  label: (count, change) => `Labelled ${counted(count)} ${change.label}.`,
  unlabel: (count, change) => `Took ${change.label} off ${counted(count)}.`,
};

/** What takes a conversation out of the mailbox it's in. */
const LEAVES: ReadonlySet<MailAction["action"]> = new Set(["archive", "delete", "restore", "forget", "spam", "notspam", "move"]);

/** Whether an action takes conversations out of the list they're in. Archived or moved, they're still in All Mail. */
function leavesList(action: MailAction["action"], mailbox: string) {
  return LEAVES.has(action) && !(isAllMail(mailbox) && (action === "archive" || action === "move"));
}

const NONE: ReadonlySet<number> = new Set();

/** How many of those chosen are named beside what can be done to them, before the rest are counted. */
const SHOWN_CHOSEN = 6;

/** The key that adds a row to those chosen, or takes it away: ⌘ on a Mac, Ctrl elsewhere. */
const TOGGLE_KEY = /Mac|iPhone|iPad/.test(navigator.userAgent) ? "⌘" : "Ctrl";

const ICONS: Record<string, ReactNode> = {
  inbox: <Inbox size={18} />,
  starred: <Star size={18} />,
  sent: <Send size={18} />,
  drafts: <FileText size={18} />,
  junk: <ShieldAlert size={18} />,
  trash: <Trash2 size={18} />,
  all: <Mails size={18} />,
  archive: <Archive size={18} />,
};

function mailboxIcon(box: MailMailbox) {
  if (box.role && ICONS[box.role]) return ICONS[box.role];
  return box.id.includes(":label:") ? <Tag size={18} /> : <Folder size={18} />;
}

interface List {
  items: MailConversationSummary[];
  next: string | null;
}

const FOLDED = "uncloud.mail.folded";

/** The accounts whose folders this browser was last left with folded away. */
function savedFolded(): Set<string> {
  try {
    const saved: unknown = JSON.parse(window.localStorage.getItem(FOLDED) ?? "[]");
    return new Set(Array.isArray(saved) ? saved.filter((id): id is string => typeof id === "string") : []);
  } catch {
    // Storage off, or something else written there: every account open.
    return new Set();
  }
}

/**
 * Mail (docs/mail.md, The web app): every account's mail in one inbox, or one account's at a time,
 * its folders and labels beside the list, and the conversation open beside that. Everything is read
 * from the copy on this Uncloud, which /changes keeps the page in step with as it fills and changes.
 * Its accounts are a page of their own, under Mail in the sidebar, drawn by the same Mail so the
 * mailbox is as it was on the way back.
 */
export default function Mail({
  page = "mail",
  onSignedOut,
  onUnread,
  onSetUpBridge,
  opening = null,
  onOpened,
}: {
  page?: "mail" | "accounts";
  onSignedOut: () => void;
  /** How many conversations in the inboxes have something unread, each time it's read, for the sidebar. */
  onUnread?: (count: number) => void;
  /** For an administrator: opens Settings where Proton Mail Bridge is set up. */
  onSetUpBridge?: () => void;
  /** A conversation in the inbox to open, from Home, until it has been. */
  opening?: number | null;
  onOpened?: () => void;
}) {
  const [accounts, setAccounts] = useState<MailAccount[] | null>(null);
  const [boxes, setBoxes] = useState<MailMailboxes | null>(null);
  useEffect(() => {
    if (boxes) onUnread?.(inboxUnread(boxes));
  }, [boxes, onUnread]);
  const [mailbox, setMailbox] = useState("inbox");
  // What's being searched for, once asked; and what's typed in the box meanwhile.
  const [query, setQuery] = useState("");
  const [typed, setTyped] = useState("");
  const [list, setList] = useState<List | null>(null);
  // The list as it is now, for a refresh that has to ask about what's already shown.
  const listRef = useRef<List | null>(null);
  listRef.current = list;
  // A refresh asked for earlier can answer after a later one. The later one stands.
  const refreshEpoch = useRef(0);
  const [loadingMore, setLoadingMore] = useState(false);
  // A page that didn't come is asked for again only when somebody says to, not over and over.
  const [moreFailed, setMoreFailed] = useState(false);
  const loading = useRef(false);
  const [openId, setOpenId] = useState<number | null>(null);
  // Conversations chosen together with Shift or ⌘, to do something to all at once. While there are,
  // none is open.
  const [selected, setSelected] = useState<ReadonlySet<number>>(NONE);
  // Where a range chosen with Shift runs from, and what was chosen before it, which it adds to.
  const anchor = useRef<{ id: number | null; before: ReadonlySet<number> }>({ id: null, before: NONE });
  const [conversation, setConversation] = useState<MailConversation | null>(null);
  const conversationRef = useRef(conversation);
  conversationRef.current = conversation;
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  // A send that couldn't go, said until it's dismissed or another send is started: a later success must not cover it.
  const failedSend = useRef(false);
  const dismissNotice = useCallback(() => {
    failedSend.current = false;
    setNotice("");
  }, []);
  // Accounts whose folders and labels are folded away under their address.
  const [folded, setFolded] = useState<Set<string>>(savedFolded);
  // What's being written, if anything; and as it is now, for a send that answers later.
  const [compose, setCompose] = useState<ComposeStart | null>(null);
  const composing = useRef(compose);
  composing.current = compose;
  // Each sheet handed over to be sent is done with: one opened after it, even at once, is another.
  const [sheets, setSheets] = useState(0);
  const [cursor, setCursor] = useState<number | null>(null);

  // What the list shows now, for answers that arrive after somebody has moved on.
  const where = useRef({ mailbox, query });
  where.current = { mailbox, query };

  const fail = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Couldn’t load your mail.");
    },
    [onSignedOut],
  );

  // A list read earlier can answer after a color was chosen, or after a later read. The later one stands.
  const accountsEpoch = useRef(0);
  const loadAccounts = useCallback(async () => {
    const epoch = ++accountsEpoch.current;
    const next = await api<MailAccount[]>("/mail/accounts");
    if (epoch !== accountsEpoch.current) return;
    setAccounts(next);
  }, []);

  // Messages being written, kept on the host: shown at the top of Drafts, but for those being sent, here or as the host
  // says, unless they come back.
  const [keptDrafts, setKeptDrafts] = useState<MailDraftSummary[]>([]);
  const outgoing = useSyncExternalStore(onOutgoing, outgoingNow);
  const drafts = useMemo(
    () => keptDrafts.filter((draft) => !draft.sending && !outgoing.includes(draft.id)),
    [keptDrafts, outgoing],
  );
  const loadDrafts = useCallback(async () => {
    setKeptDrafts(await api<MailDraftSummary[]>("/mail/drafts"));
  }, []);
  // Drafts the host is sending for something else, or for this page before it was reloaded: read again until they've
  // gone, or come back because they couldn't.
  useEffect(() => {
    if (!keptDrafts.some((draft) => draft.sending)) return;
    const timer = window.setTimeout(() => void loadDrafts().catch(() => {}), 3000);
    return () => window.clearTimeout(timer);
  }, [keptDrafts, loadDrafts]);

  const boxesEpoch = useRef(0);
  const loadBoxes = useCallback(async () => {
    const epoch = ++boxesEpoch.current;
    const answer = await api<MailMailboxes>("/mail/mailboxes");
    if (epoch !== boxesEpoch.current) return;
    setBoxes(answer);
    // Changes are asked for from the first answer on; each answer to /changes moves it on.
    setCursor((current) => current ?? answer.cursor);
  }, []);

  useEffect(() => {
    void Promise.all([loadAccounts(), loadBoxes()]).catch(fail);
    void loadDrafts().catch(() => {});
    // How a copy is getting on shows in the accounts, which change without anything in the copy changing.
    const timer = window.setInterval(() => void loadAccounts().catch(() => {}), 30000);
    return () => window.clearInterval(timer);
  }, [loadAccounts, loadBoxes, loadDrafts, fail]);

  const waitingForKeptCounts = boxes?.accounts.some((account) => !account.connected && account.messages === null) ?? false;
  useEffect(() => {
    if (!waitingForKeptCounts) return;
    const timer = window.setInterval(() => void loadBoxes().catch(() => {}), 30000);
    return () => window.clearInterval(timer);
  }, [waitingForKeptCounts, loadBoxes]);

  // The first page of the mailbox, or of what matches the search, with nothing in it chosen yet.
  useEffect(() => {
    const controller = new AbortController();
    setList(null);
    setMoreFailed(false);
    setSelected(NONE);
    anchor.current = { id: null, before: NONE };
    conversations(mailbox, query, null, controller.signal)
      .then((page) => {
        if (controller.signal.aborted) return;
        // A refresh that arrived while this was waiting is newer: don't put this page back over it.
        setList((current) => current ?? { items: page.conversations, next: page.next });
      })
      .catch((failure: unknown) => {
        if (!controller.signal.aborted) fail(failure);
      });
    return () => controller.abort();
  }, [mailbox, query, fail]);

  /**
   * The first page read again, in place of what the list starts with. Pages read further down stay
   * as they were, after it: reading everything again would jump somebody back to the top every time
   * a message arrived.
   */
  const refreshList = useCallback(
    async (everything: boolean, changed: readonly number[] = []) => {
      const epoch = ++refreshEpoch.current;
      const asked = where.current;
      // What changed is asked about on its own, so what's shown further down is caught up too: gone
      // from the mailbox, read, labelled, or come into it within what's loaded.
      const [page, among] = await Promise.all([
        conversations(asked.mailbox, asked.query, null),
        everything || changed.length === 0 ? [] : conversationsAmong(asked.mailbox, asked.query, [...changed]),
      ]);
      if (epoch !== refreshEpoch.current) return;
      if (where.current.mailbox !== asked.mailbox || where.current.query !== asked.query) return;
      // Read again from the start, the list is only its first page now: somebody further down it
      // would be left looking at nothing, so they go back to the top.
      if (everything && (listRef.current?.items.length ?? 0) > page.conversations.length) window.scrollTo({ top: 0 });
      setList((current) => {
        const last = page.conversations.at(-1);
        if (!current || everything || !last || page.next === null)
          return { items: page.conversations, next: page.next };
        const first = new Set(page.conversations.map((item) => item.id));
        const asked = new Set(changed);
        const shownLast = current.items.at(-1);
        // One that came into the mailbox further down than what's loaded comes with its page.
        const within = (item: MailConversationSummary) =>
          current.next === null || !shownLast || !comesBefore(shownLast, item);
        const rest = [
          ...current.items.filter((item) => !asked.has(item.id)),
          ...among.filter(within),
        ]
          // In the host's own order, newest first and then by id, so a tie that runs across pages stays.
          .filter((item) => !first.has(item.id) && comesBefore(last, item))
          .sort((one, other) => (comesBefore(one, other) ? -1 : 1));
        return { items: [...page.conversations, ...rest], next: rest.length > 0 ? current.next : page.next };
      });
    },
    [],
  );

  /**
   * What's shown, read again from the top and for as far as it went. More changed than were named, so
   * there isn't a list of them to ask about: reading the first page alone would drop the rest.
   */
  const reloadShown = useCallback(async () => {
    const epoch = ++refreshEpoch.current;
    const asked = where.current;
    const wanted = listRef.current?.items.length ?? 0;
    const items: MailConversationSummary[] = [];
    let before: string | null = null;
    let next: string | null = null;
    do {
      const page = await conversations(asked.mailbox, asked.query, before);
      if (epoch !== refreshEpoch.current) return;
      if (where.current.mailbox !== asked.mailbox || where.current.query !== asked.query) return;
      const seen = new Set(items.map((item) => item.id));
      const added = page.conversations.filter((item) => !seen.has(item.id));
      // Nothing new, so this page doesn't move the list on. Asking again wouldn't either.
      if (added.length === 0) {
        next = null;
        break;
      }
      items.push(...added);
      next = page.next;
      before = page.next;
    } while (before && items.length < wanted);
    if (epoch !== refreshEpoch.current) return;
    if (where.current.mailbox !== asked.mailbox || where.current.query !== asked.query) return;
    setMoreFailed(false);
    setList({ items, next });
  }, []);

  const showMore = useCallback(async () => {
    if (!list?.next || loading.current) return;
    const asked = where.current;
    const before = list.next;
    loading.current = true;
    setLoadingMore(true);
    setMoreFailed(false);
    try {
      const page = await conversations(asked.mailbox, asked.query, before);
      if (where.current.mailbox !== asked.mailbox || where.current.query !== asked.query) return;
      setList((current) => {
        // The list was read again from somewhere else: this page isn't the one after it any more.
        if (!current || current.next !== before) return current;
        const shown = new Set(current.items.map((item) => item.id));
        return {
          items: [...current.items, ...page.conversations.filter((item) => !shown.has(item.id))],
          next: page.next,
        };
      });
    } catch (failure) {
      setMoreFailed(true);
      fail(failure);
    } finally {
      loading.current = false;
      setLoadingMore(false);
    }
  }, [list, fail]);

  const connected = useMemo(
    () => new Set(boxes?.accounts.filter((account) => account.connected).map((account) => account.id) ?? []),
    [boxes],
  );
  const connectedRef = useRef(connected);
  connectedRef.current = connected;

  // Those chosen that are still in the list, in its order: any that have left it aren't chosen any more.
  const chosen = list?.items.filter((item) => selected.has(item.id)) ?? [];
  const choosing = chosen.length > 0;

  // A conversation just asked to be marked unread. A read that opening it started must not land after that.
  const leaveUnread = useRef<number | null>(null);
  // Reads still on their way, so marking unread can stop them and go after them.
  const readFlights = useRef<{ id: number; controller: AbortController; done: Promise<void>; finish: () => void }[]>([]);

  /** Opening a conversation reads it, here and at the provider, as any mail app does. */
  const markRead = useCallback(async (view: MailConversation) => {
    // A copy kept after its account was disconnected has nobody to tell.
    if (!connectedRef.current.has(view.account)) return;
    if (!view.messages.some((message) => message.unread && !message.deletedAt)) return;
    if (leaveUnread.current === view.id) return;
    const controller = new AbortController();
    let finish = () => {};
    const done = new Promise<void>((resolve) => {
      finish = resolve;
    });
    const flight = { id: view.id, controller, done, finish };
    readFlights.current.push(flight);
    try {
      await api("/mail/messages/actions", {
        method: "POST",
        body: JSON.stringify({ action: "read", conversations: [view.id] }),
        signal: controller.signal,
      });
      // Mark unread won, or this was stopped: don't paint the row read.
      if (controller.signal.aborted || leaveUnread.current === view.id) return;
      setList((current) =>
        current && {
          ...current,
          items: current.items.map((item) => (item.id === view.id ? { ...item, unread: false } : item)),
        },
      );
    } catch (failure) {
      // Reading it is what was asked; a mark that didn't stick is shown as unread still, and that's all.
      if (controller.signal.aborted) return;
      if (failure instanceof SignedOutError) onSignedOut();
    } finally {
      readFlights.current = readFlights.current.filter((item) => item !== flight);
      finish();
    }
  }, [onSignedOut]);

  // Which conversation is open now, for answers about one that's been moved on from; and which
  // reading of it is the latest, for one that answers after a later one has.
  const openRef = useRef(openId);
  openRef.current = openId;
  const reads = useRef(0);

  const readConversation = useCallback(
    async (id: number, signal?: AbortSignal) => {
      const read = ++reads.current;
      const latest = () => openRef.current === id && reads.current === read;
      try {
        const view = await api<MailConversation>(`/mail/conversations/${id}`, { signal });
        if (!latest()) return;
        setConversation(view);
        void markRead(view);
      } catch (failure) {
        if (signal?.aborted || !latest()) return;
        // Deleted forever, or never there: nothing to show.
        if (failure instanceof ProblemError && failure.status === 404) {
          setOpenId(null);
          setConversation(null);
        } else fail(failure);
      }
    },
    [markRead, fail],
  );

  const [acting, setActing] = useState(false);
  // Set for the whole request, so a second click in the same moment doesn't send it twice.
  const actingRef = useRef(false);

  /**
   * Does something to the open conversation: at once here, and at the provider at its copy's next
   * look. What takes it out of what's shown goes from the list, and closes it; marking it unread
   * closes it too, since reading it again would mark it read. A result only closes the conversation
   * it was asked for, so opening another while it is on its way keeps that one.
   */
  async function act(change: MailAction) {
    const id = openId;
    if (id === null || actingRef.current) return;
    if (
      change.action === "forget" &&
      !window.confirm("Delete this conversation forever? It’s deleted here and from your provider’s Trash. This can’t be undone.")
    )
      return;
    actingRef.current = true;
    setActing(true);
    setError("");
    setNotice("");
    // Closed before it's asked for, and sent only once any read already on its way has answered: the
    // host has done a read by the time it answers, so it can't land afterwards and undo this. Stopping
    // the read here instead would stop only the browser's half of it, not the host's.
    if (change.action === "unread") {
      leaveUnread.current = id;
      const mine = readFlights.current.filter((flight) => flight.id === id);
      setOpenId(null);
      await Promise.allSettled(mine.map((flight) => flight.done));
    }
    try {
      await api("/mail/messages/actions", {
        method: "POST",
        body: JSON.stringify({ action: change.action, conversations: [id], folder: change.folder, label: change.label }),
      });
      const leaves = leavesList(change.action, mailbox);
      setList((current) => {
        if (!current) return current;
        if (leaves) return { ...current, items: current.items.filter((item) => item.id !== id) };
        return {
          ...current,
          items: current.items.map((item) =>
            item.id !== id
              ? item
              : change.action === "unread"
                ? { ...item, unread: true }
                : change.action === "flag" || change.action === "unflag"
                  ? { ...item, flagged: change.action === "flag" }
                  : item,
          ),
        };
      });
      // Still the open one: close it, or read it again. Moved on from: leave whatever is open now.
      if (openRef.current === id) {
        if (leaves) setOpenId(null);
        else if (change.action !== "unread") void readConversation(id);
      }
      setNotice(DONE[change.action](change));
    } catch (failure) {
      // Refused, so it was never marked unread: open it again. A dropped connection stays closed,
      // since the host may have done it and another read would undo that.
      if (change.action === "unread" && failure instanceof ProblemError && openRef.current === null) {
        leaveUnread.current = null;
        setOpenId(id);
      }
      fail(failure);
    } finally {
      actingRef.current = false;
      setActing(false);
    }
  }

  /**
   * Does something to the conversations chosen together, all at once: here at once, and at the
   * provider at each copy's next look. Every message is checked before any is changed, so it's done to
   * all of them or to none. What takes them out of what's shown takes them out of the list, and lets
   * go of them; anything else leaves them chosen, to do something else to.
   */
  async function actOnChosen(change: MailAction) {
    const ids = chosen.map((item) => item.id);
    if (ids.length === 0 || actingRef.current) return;
    if (
      change.action === "forget" &&
      !window.confirm(
        `Delete ${counted(ids.length)} forever? They’re deleted here and from your provider’s Trash. This can’t be undone.`,
      )
    )
      return;
    actingRef.current = true;
    setActing(true);
    setError("");
    setNotice("");
    // A read that opening one of them started is answered first: it can't land afterwards and undo this.
    if (change.action === "unread") {
      const asked = new Set(ids);
      await Promise.allSettled(readFlights.current.filter((flight) => asked.has(flight.id)).map((flight) => flight.done));
    }
    try {
      await api("/mail/messages/actions", {
        method: "POST",
        body: JSON.stringify({ action: change.action, conversations: ids, folder: change.folder, label: change.label }),
      });
      // A label taken off them takes them out of that label's mailbox, too.
      const leaves =
        leavesList(change.action, mailbox) ||
        (change.action === "unlabel" && !query && mailbox.endsWith(`:label:${change.label}`));
      const done = new Set(ids);
      setList((current) => {
        if (!current) return current;
        if (leaves) return { ...current, items: current.items.filter((item) => !done.has(item.id)) };
        return {
          ...current,
          items: current.items.map((item) =>
            !done.has(item.id)
              ? item
              : change.action === "read" || change.action === "unread"
                ? { ...item, unread: change.action === "unread" }
                : change.action === "flag" || change.action === "unflag"
                  ? { ...item, flagged: change.action === "flag" }
                  : item,
          ),
        };
      });
      if (leaves) clearSelection();
      setNotice(DONE_MANY[change.action](ids.length, change));
    } catch (failure) {
      fail(failure);
    } finally {
      actingRef.current = false;
      setActing(false);
    }
  }

  useEffect(() => {
    setConversation(null);
    if (openId === null) return;
    const controller = new AbortController();
    void readConversation(openId, controller.signal);
    return () => controller.abort();
  }, [openId, readConversation]);

  // What to do with changes, as things stand when they arrive.
  const onChanges = useRef<(changes: MailChanges) => void>(() => {});
  onChanges.current = (changes) => {
    void loadBoxes().catch(() => {});
    void loadAccounts().catch(() => {});
    // A rebuilt index numbers conversations afresh, so what's loaded means nothing and the first page
    // replaces it. More changed than are named: read again what's shown, as far as it went.
    if (changes.reset) {
      void refreshList(true).catch(() => {});
      // What was chosen was chosen by numbers that now name other conversations, if any.
      setSelected(NONE);
      anchor.current = { id: null, before: NONE };
      // A message being answered or passed on is named by its number, which a rebuilt index changes.
      // Counted, so a sheet that found its message again after one rebuild forgets it after the next.
      setCompose((current) =>
        current && current.kind !== "new" ? { ...current, lost: true, rebuilt: (current.rebuilt ?? 0) + 1 } : current,
      );
    }
    else if (changes.many) void reloadShown().catch(() => {});
    else void refreshList(false, changes.conversations).catch(() => {});
    if (openId !== null && (changes.reset || changes.many || changes.conversations.includes(openId)))
      void readConversation(openId);
  };

  // One request waiting at a time, answered when anything in the copy changes.
  const listening = cursor !== null;
  useEffect(() => {
    if (!listening) return;
    const controller = new AbortController();
    let since = cursor!;
    void (async () => {
      while (!controller.signal.aborted) {
        const asked = Date.now();
        try {
          const changes = await api<MailChanges>(`/mail/changes?since=${since}&wait=25`, {
            signal: controller.signal,
          });
          since = changes.cursor;
          if (changes.conversations.length > 0 || changes.many || changes.reset) {
            onChanges.current(changes);
            // While a copy is filling, something changes all the time: what's shown is read again
            // every couple of seconds at most, not for every message.
            await pause(2000);
          } else if (Date.now() - asked < 1000) await pause(1000);
        } catch (failure) {
          if (controller.signal.aborted) return;
          if (failure instanceof SignedOutError) {
            onSignedOut();
            return;
          }
          await pause(5000);
        }
      }
    })();
    return () => controller.abort();
    // Started once, from the first cursor: it keeps its own after that.
  }, [listening]);

  // The same mark for an account wherever it's shown: connected accounts in the order they were
  // connected, then copies kept after their accounts were disconnected.
  const marks = useMemo(
    () => accountMarks(accounts ?? [], (boxes?.accounts ?? []).map((account) => account.id)),
    [accounts, boxes],
  );

  // A return to the list that hasn't scrolled yet, so a newer move can cancel it.
  const scrollJob = useRef(0);

  function choose(id: string) {
    scrollJob.current += 1;
    setMailbox(id);
    setQuery("");
    setTyped("");
    setOpenId(null);
    window.scrollTo({ top: 0 });
  }

  function fold(id: string) {
    setFolded((current) => {
      const next = new Set(current);
      if (!next.delete(id)) next.add(id);
      try {
        window.localStorage.setItem(FOLDED, JSON.stringify([...next]));
      } catch {
        // Not remembered, but still folded for as long as the page is open.
      }
      return next;
    });
  }

  function search(event: FormEvent) {
    event.preventDefault();
    scrollJob.current += 1;
    setQuery(typed.trim());
    setOpenId(null);
    window.scrollTo({ top: 0 });
  }

  // On a phone the conversation takes the list's place, so it opens at the top, and going back
  // returns to where the list was.
  const listScroll = useRef(0);
  const oneColumn = () => window.matchMedia?.("(max-width: 820px)").matches === true;

  // The list, and the row somebody was at when a conversation took its place on a phone.
  const rowsRef = useRef<MailRowsHandle>(null);
  const listPlace = useRef<ListPlace | null>(null);

  function openConversation(id: number) {
    // Reading it again is allowed to mark it read; that was the point of closing it the first time.
    leaveUnread.current = null;
    if (oneColumn()) {
      // Taken while the list is still showing: the row at the top, wherever it is when they come back.
      listPlace.current = rowsRef.current?.place() ?? null;
      listScroll.current = window.scrollY;
      scrollJob.current += 1;
      window.scrollTo({ top: 0 });
    }
    setOpenId(id);
  }

  useEffect(() => {
    if (opening === null) return;
    choose("inbox");
    openConversation(opening);
    onOpened?.();
    // Only when there's one to open: what opens it is new each time the page is drawn.
  }, [opening]);

  function clearSelection() {
    setSelected(NONE);
    anchor.current = { id: null, before: NONE };
  }

  /**
   * A row clicked: opened, or, with Shift or ⌘, chosen with others to do something to them all. Shift
   * chooses every row from the last one clicked to this one, besides any chosen before; ⌘ adds one or
   * takes it away. The conversation open when choosing starts counts as chosen, as in any mail app.
   */
  function pick(id: number, how: RowPick) {
    if (how === "open") {
      clearSelection();
      anchor.current = { id, before: NONE };
      openConversation(id);
      return;
    }
    const items = list?.items ?? [];
    let next: Set<number>;
    if (how === "toggle") {
      next = new Set(choosing ? chosen.map((item) => item.id) : openId !== null ? [openId] : []);
      if (!next.delete(id)) next.add(id);
      anchor.current = { id, before: next };
    } else {
      const from = items.findIndex((item) => item.id === (anchor.current.id ?? openId));
      const to = items.findIndex((item) => item.id === id);
      next = new Set(anchor.current.before);
      if (from < 0 || to < 0) {
        next.add(id);
        anchor.current = { id, before: anchor.current.before };
      } else for (const item of items.slice(Math.min(from, to), Math.max(from, to) + 1)) next.add(item.id);
    }
    setSelected(next);
    // While some are chosen, none is open: reading one would mark it read under whatever's done to them all.
    setOpenId(null);
  }

  function back() {
    setOpenId(null);
    if (!oneColumn()) return;
    const place = listPlace.current;
    const job = ++scrollJob.current;
    // Back to the row they were at, however much mail came in above it meanwhile; or else to where
    // the window was. Once the list is showing again, and the page tall enough to get there.
    const go = (tries: number) => {
      window.requestAnimationFrame(() => {
        if (scrollJob.current !== job) return;
        const top = (place && rowsRef.current?.topFor(place)) ?? listScroll.current;
        const room = document.documentElement.scrollHeight - window.innerHeight;
        if (room < top && tries > 0) go(tries - 1);
        else window.scrollTo({ top });
      });
    };
    go(4);
  }

  /** A kept draft, opened again where it was written; what it answers is found again by the host if need be. */
  async function openDraft(id: string) {
    try {
      const draft = await api<MailKeptDraft>(`/mail/drafts/${id}`);
      setCompose({ kind: "draft", draft });
    } catch (failure) {
      if (failure instanceof ProblemError && failure.status === 404) void loadDrafts().catch(() => {});
      fail(failure);
    }
  }

  /**
   * Sends a message in the background, its sheet gone, so a big one doesn't hold the person up while the host passes it
   * on. It's out of Drafts while it goes, and goes on if somebody moves to Files or Chat meanwhile (mailOutbox).
   */
  function send(message: MailOutgoing) {
    setCompose(null);
    composing.current = null;
    setSheets((count) => count + 1);
    // Said at once, over whatever was said before.
    failedSend.current = false;
    setNotice("");
    sendInBackground(message);
  }

  /**
   * How a send ended, said by whichever Mail screen is open then, or the next one opened. One that can't go opens again
   * as it was kept, saying why, unless something else is being written by then: that waits, and it waits in Drafts.
   */
  const settled = useRef<(outcome: MailSendOutcome) => Promise<void>>(async () => {});
  settled.current = async (outcome) => {
    if ("recipients" in outcome) {
      const { recipients } = outcome;
      // It's gone from the host, so it doesn't flash back into Drafts before the list is read again.
      setKeptDrafts((current) => current.filter((draft) => draft.id !== outcome.draft));
      // An earlier send answering after a later one, or after one that couldn't go, doesn't speak over it.
      if (outcome.order === latestSend() && !failedSend.current)
        setNotice(
          recipients === null
            ? "Sent."
            : recipients.length === 1
              ? `Sent to ${recipients[0]}.`
              : `Sent to ${recipients.length} people.`,
        );
      void loadDrafts().catch(() => {});
      return;
    }
    void loadDrafts().catch(() => {});
    if (outcome.failure instanceof SignedOutError) {
      onSignedOut();
      return;
    }
    const said = outcome.failure instanceof Error ? outcome.failure.message : "Couldn’t send that message.";
    const sentence = /[.!?]$/.test(said) ? said : `${said}.`;
    // Whatever's been started meanwhile stays open.
    if (outcome.kept && !composing.current) setCompose({ kind: "draft", draft: outcome.kept, error: said });
    else {
      failedSend.current = true;
      // Gone already: thrown away meanwhile, or sent by another tab after this one was refused.
      setNotice(
        outcome.gone ? `Not sent: ${sentence} It isn’t in Drafts. Check Sent before writing it again.` : `Not sent: ${sentence} It’s in Drafts.`,
      );
    }
  };
  useEffect(() => {
    const settle = () => {
      for (const outcome of takeFinished()) void settled.current(outcome);
    };
    settle();
    return onOutgoing(settle);
  }, []);

  // What's just been done, said at the foot of the window; or, while something's still being sent and nothing has
  // failed, that it is.
  const notices = () =>
    outgoing.length > 0 && !failedSend.current ? (
      <div className="notice notice-busy" role="status">
        <LoaderCircle className="spin" size={16} aria-hidden="true" />
        <span>Sending…</span>
      </div>
    ) : notice ? (
      <Notice text={notice} onDismiss={dismissNotice} />
    ) : null;

  function refresh() {
    setError("");
    // What's shown, read again for as far as it went, so somebody further down stays where they are.
    void Promise.all([loadAccounts(), loadBoxes(), reloadShown(), loadDrafts()]).catch(fail);
    if (openId !== null) void readConversation(openId);
  }

  function changedAccounts(message: string) {
    setNotice(message);
    setError("");
    void Promise.all([loadAccounts(), loadBoxes(), refreshList(true)]).catch(fail);
  }

  /** A kept copy is gone: what was shown of it goes with it. */
  function deletedKept(gone: MailAccountMailboxes) {
    if (where.current.mailbox.startsWith(`${gone.id}:`)) {
      choose("inbox");
      clearSelection();
    } else {
      const opened = conversationRef.current;
      if (opened?.account === gone.id) setOpenId((current) => (current === opened.id ? null : current));
      setList((current) => current && { ...current, items: current.items.filter((item) => item.account !== gone.id) });
    }
    setBoxes((current) => current && { ...current, accounts: current.accounts.filter((account) => account.id !== gone.id) });
    changedAccounts(`The mail kept from ${gone.address ?? "that disconnected account"} was deleted.`);
  }

  function changedAliases(message: string) {
    setNotice(message);
    setError("");
    void loadAccounts().catch(fail);
  }

  /**
   * One account's color, as just chosen. A list already on its way was read before it, so that list
   * can't put the old color back.
   */
  function keepColor(changed: MailAccount) {
    accountsEpoch.current += 1;
    setAccounts(
      (current) =>
        current?.map((each) =>
          each.id === changed.id ? { ...each, color: changed.color ?? each.color } : each,
        ) ?? current,
    );
  }

  /**
   * One account's signatures, its own and its aliases', as the host has them after one was saved or removed. As
   * with a color, a list already on its way was read before it.
   */
  function keepSignatures(changed: MailAccount) {
    accountsEpoch.current += 1;
    setAccounts(
      (current) =>
        current?.map((each) =>
          each.id === changed.id ? { ...each, signature: changed.signature, aliases: changed.aliases } : each,
        ) ?? current,
    );
  }

  // While an address an account sends as is being checked, which takes a minute or two at most,
  // the accounts are asked again every few seconds to show what it found.
  const checking = accounts?.some((each) => each.aliases.some((alias) => alias.state === "checking")) ?? false;
  useEffect(() => {
    if (!checking) return;
    const timer = window.setInterval(() => void loadAccounts().catch(() => {}), 3000);
    return () => window.clearInterval(timer);
  }, [checking, loadAccounts]);

  // Esc lets go of what's chosen, unless it's closing something over the page.
  useEffect(() => {
    if (!choosing) return;
    const escape = (event: KeyboardEvent) => {
      // A dialog or the account menu takes Escape for itself. The menu is still in the page when
      // this runs, because it closes from its own listener and the page hasn't drawn that yet.
      if (event.key === "Escape" && !event.defaultPrevented && !document.querySelector("dialog[open], [role=menu]"))
        clearSelection();
    };
    window.addEventListener("keydown", escape);
    return () => window.removeEventListener("keydown", escape);
  }, [choosing]);

  const heading = (actions?: ReactNode) => (
    <div className="page-heading">
      <h1>{page === "accounts" ? "Mail accounts" : "Mail"}</h1>
      {actions && <div className="heading-actions">{actions}</div>}
    </div>
  );

  if (accounts === null || boxes === null)
    return (
      <>
        {heading()}
        {error ? (
          <p className="error-message" role="alert">
            {error}
          </p>
        ) : (
          <div className="file-loading" role="status">
            <LoaderCircle className="spin" size={22} />
            Loading…
          </div>
        )}
      </>
    );

  if (page === "accounts")
    return (
      <>
        {heading()}
        {notices()}
        {error && (
          <p className="error-message" role="alert">
            {error}
          </p>
        )}
        <MailAccountsPage
          accounts={accounts}
          kept={boxes.accounts.filter((account) => !account.connected)}
          marks={marks}
          onChanged={changedAccounts}
          onAliasesChanged={changedAliases}
          onColor={keepColor}
          onSignatures={keepSignatures}
          onDeletedKept={deletedKept}
          onSetUpBridge={onSetUpBridge}
        />
      </>
    );

  // Nothing connected, and nothing kept from before: connecting is the one thing to do.
  if (accounts.length === 0 && boxes.accounts.length === 0)
    return (
      <>
        {heading()}
        {notices()}
        <section className="mail-welcome">
          <MailIcon size={32} aria-hidden="true" />
          <h2>Bring your mail home</h2>
          <p>
            Connect the mail you already have, from Gmail, iCloud, Yahoo, Fastmail, Zoho or anywhere with
            IMAP. Uncloud keeps a copy here, where you can read and search it.
          </p>
          <ConnectForm
            onConnected={(account) => changedAccounts(`${account.address} is connected. Uncloud is copying its mail now, newest first.`)}
            onSetUpBridge={onSetUpBridge}
          />
        </section>
      </>
    );

  // Drafts is there for drafts kept here, though no account has a Drafts folder.
  const togetherBoxes: MailMailbox[] =
    drafts.length > 0 && !boxes.together.some((box) => box.role === "drafts")
      ? [...boxes.together, { id: "drafts", name: "Drafts", role: "drafts", unread: null }]
      : boxes.together;
  const together = new Set(togetherBoxes.map((box) => box.role));
  const single = boxes.accounts.length === 1;
  const all = [...togetherBoxes, ...boxes.accounts.flatMap((account) => account.mailboxes)];
  const current = all.find((box) => box.id === mailbox);
  // Drafts kept here that belong in what's shown: all of them in every account's Drafts together, an
  // account's own in its Drafts.
  const keptHere =
    !query && current?.role === "drafts"
      ? drafts.filter((draft) => current.id === "drafts" || draft.account === current.id.split(":")[0])
      : [];
  const copying = accounts.some((account) => ["starting", "reading", "downloading"].includes(account.copy.state));
  const showMarks = marks.size > 1;

  // A search is of everything, so no mailbox is the one shown; but searched from All Mail, it's of that.
  const shownIn = (box: MailMailbox) => box.id === mailbox && (!query || isAllMail(mailbox));
  const mailboxButton = (box: MailMailbox) => (
    <button
      key={box.id}
      type="button"
      className={`mail-box${shownIn(box) ? " active" : ""}`}
      aria-current={shownIn(box) ? "page" : undefined}
      onClick={() => choose(box.id)}
    >
      {mailboxIcon(box)}
      <span className="mail-box-name">{box.name}</span>
      {box.id === "drafts" && drafts.length > 0 ? (
        <span className="mail-box-count" aria-label={`${drafts.length} saved here`}>
          {drafts.length.toLocaleString()}
        </span>
      ) : box.unread ? (
        <span className="mail-box-count">{box.unread.toLocaleString()}</span>
      ) : null}
    </button>
  );

  return (
    <>
      {heading(
        <>
          <form className="mail-search" role="search" onSubmit={search}>
            <Search size={17} aria-hidden="true" />
            <input
              type="search"
              aria-label={isAllMail(mailbox) ? "Search All Mail" : "Search mail"}
              placeholder={isAllMail(mailbox) ? "Search All Mail" : "Search mail"}
              value={typed}
              onChange={(event) => setTyped(event.target.value)}
            />
            {query && (
              <button
                type="button"
                className="icon-button"
                aria-label="Clear search"
                onClick={() => {
                  setQuery("");
                  setTyped("");
                }}
              >
                <X size={16} />
              </button>
            )}
          </form>
          <button
            className="button secondary refresh-button"
            onClick={refresh}
            aria-label="Refresh"
            title="Refresh"
          >
            <RefreshCw size={16} />
          </button>
          {accounts.length > 0 && (
            <button className="button primary" onClick={() => setCompose({ kind: "new" })}>
              <SquarePen size={16} />
              <span>Write</span>
            </button>
          )}
        </>,
      )}
      {notices()}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <div className={`mail-layout${openId !== null ? " reading" : ""}${choosing ? " choosing" : ""}`}>
        <nav className="mail-boxes" aria-label="Mailboxes">
          {togetherBoxes.map(mailboxButton)}
          {boxes.accounts.map((account, index) => {
            const own = single
              ? account.mailboxes.filter((box) => !together.has(box.role))
              : account.mailboxes;
            const open = !folded.has(account.id);
            // Folded away, an account still says what's new in its inbox, unless that's the inbox above.
            const unread = open || single ? null : account.mailboxes.find((box) => box.role === "inbox")?.unread;
            return (
              <section key={account.id} className="mail-boxes-account">
                <h2>
                  <button
                    type="button"
                    className="mail-boxes-fold"
                    aria-expanded={open}
                    aria-controls={`mail-boxes-${index}`}
                    title={open ? "Hide its folders" : "Show its folders"}
                    onClick={() => fold(account.id)}
                  >
                    <ChevronDown size={15} className="mail-boxes-chevron" aria-hidden="true" />
                    <span className={`account-mark m${marks.get(account.id) ?? 0}`} aria-hidden="true" />
                    <span className="mail-boxes-address">{account.address ?? "Disconnected account"}</span>
                    {unread ? (
                      <span className="mail-box-count" aria-label={`${unread.toLocaleString()} unread`}>
                        {unread.toLocaleString()}
                      </span>
                    ) : null}
                  </button>
                </h2>
                <div className="mail-boxes-own" id={`mail-boxes-${index}`} hidden={!open}>
                  {!account.connected && (
                    <p className="muted mail-boxes-kept">
                      Disconnected. Its mail is still saved here.{" "}
                      <DeleteKeptMail
                        kept={account}
                        accounts={accounts}
                        className="link-button"
                        onDeleted={deletedKept}
                        onError={setError}
                      >
                        Delete…
                      </DeleteKeptMail>
                    </p>
                  )}
                  {own.map(mailboxButton)}
                </div>
              </section>
            );
          })}
        </nav>
        <select
          className="path-input mail-box-picker"
          aria-label="Mailbox"
          value={query ? "" : mailbox}
          onChange={(event) => choose(event.target.value)}
        >
          {query && <option value="">Search results</option>}
          {togetherBoxes.map((box) => (
            <option key={box.id} value={box.id}>
              {box.name}
            </option>
          ))}
          {boxes.accounts.map((account) => (
            <optgroup key={account.id} label={account.address ?? "Disconnected account"}>
              {account.mailboxes.map((box) => (
                <option key={box.id} value={box.id}>
                  {box.name}
                </option>
              ))}
            </optgroup>
          ))}
        </select>
        <section className="mail-list" aria-label="Conversations" aria-busy={list === null}>
          <div className="mail-list-head">
            <h2>
              {query
                ? `Results for “${query}”${isAllMail(mailbox) ? " in All Mail" : ""}`
                : (current?.name ?? "Mail")}
            </h2>
          </div>
          {keptHere.length > 0 && (
            <ul className="mail-kept" aria-label="Drafts saved here">
              {keptHere.map((draft) => (
                <li key={draft.id}>
                  <button type="button" className="mail-row" onClick={() => void openDraft(draft.id)}>
                    <span className="mail-row-top">
                      <span className="mail-row-from">
                        {draft.to.length > 0 ? `To ${draft.to.join(", ")}` : "Nobody yet"}
                      </span>
                      <time dateTime={draft.saved}>{shortDate(draft.saved)}</time>
                    </span>
                    <span className="mail-row-subject">
                      <span className="mail-chip">Draft</span>
                      <span>{draft.subject || "(no subject)"}</span>
                    </span>
                    {draft.snippet && <span className="mail-row-snippet">{draft.snippet}</span>}
                  </button>
                </li>
              ))}
            </ul>
          )}
          {list === null ? (
            <div className="file-loading" role="status">
              <LoaderCircle className="spin" size={22} />
              Loading…
            </div>
          ) : list.items.length === 0 && keptHere.length > 0 ? null : list.items.length === 0 ? (
            <p className="mail-empty muted">
              {query
                ? `No conversations match “${query}”.`
                : copying
                  ? "Uncloud is copying your mail. The newest arrives first."
                  : "Nothing here."}
            </p>
          ) : (
            <MailRows
              ref={rowsRef}
              items={list.items}
              more={list.next !== null && !loadingMore && !moreFailed}
              complete={list.next === null}
              onMore={showMore}
              openId={openId}
              onOpen={pick}
              selected={selected}
              marks={showMarks ? marks : null}
            />
          )}
          {loadingMore && (
            <div className="mail-more" role="status">
              <LoaderCircle className="spin" size={16} />
              Loading more…
            </div>
          )}
          {list?.next && moreFailed && (
            <div className="mail-more">
              <button className="button secondary" onClick={() => void showMore()}>
                Try again
              </button>
            </div>
          )}
        </section>
        <section className="mail-reader" aria-label="Conversation">
          {/* On a phone the conversation takes the list's place: the way back is there whatever becomes of it. */}
          {openId !== null && (
            <button type="button" className="button secondary mail-back" onClick={back}>
              <ArrowLeft size={16} />
              Back
            </button>
          )}
          {choosing ? (
            <div className="mail-chosen">
              <MailManyTools
                chosen={chosen}
                accounts={boxes.accounts}
                mailbox={query ? null : mailbox}
                role={query ? null : (current?.role ?? null)}
                busy={acting}
                onAct={(change) => void actOnChosen(change)}
              />
              <h2 aria-live="polite">{counted(chosen.length)} selected</h2>
              <p className="muted mail-hint">
                Shift-click to select a range, or {TOGGLE_KEY}-click to add or remove one. Press Esc to clear the
                selection.
              </p>
              <ul className="mail-chosen-list" aria-label="Selected">
                {chosen.slice(0, SHOWN_CHOSEN).map((item) => (
                  <li key={item.id}>
                    <span className="mail-chosen-from">{item.from.join(", ") || "Unknown sender"}</span>
                    <span>{item.subject || "(no subject)"}</span>
                  </li>
                ))}
              </ul>
              {chosen.length > SHOWN_CHOSEN && (
                <p className="muted mail-hint">and {counted(chosen.length - SHOWN_CHOSEN)} more</p>
              )}
              <button type="button" className="button secondary" onClick={clearSelection}>
                <X size={16} />
                Clear selection
              </button>
            </div>
          ) : openId === null ? (
            <>
              <p className="mail-empty muted">Choose a conversation to read it.</p>
              <p className="mail-hint muted mail-empty-hint">
                Shift-click or {TOGGLE_KEY}-click to select several and act on them together.
              </p>
            </>
          ) : conversation === null || conversation.id !== openId ? (
            <div className="file-loading" role="status">
              <LoaderCircle className="spin" size={22} />
              Loading…
            </div>
          ) : (
            <>
              <MailTools
                conversation={conversation}
                account={boxes.accounts.find((account) => account.id === conversation.account)}
                mailbox={query ? null : mailbox}
                role={query ? null : (current?.role ?? null)}
                busy={acting}
                onAct={(change) => void act(change)}
              />
              <MailConversationView
                key={conversation.id}
                conversation={conversation}
                ours={ownAddresses(accounts)}
                onWrite={
                  accounts.length > 0
                    ? (answer, message) => setCompose({ kind: answer, message, subject: conversation.subject })
                    : undefined
                }
              />
            </>
          )}
        </section>
      </div>
      {compose && (
        <MailCompose
          key={sheets}
          start={compose}
          accounts={accounts}
          // A new message goes from the account being looked at, when it's one account's mailbox.
          preferred={accounts.find((account) => mailbox.startsWith(`${account.id}:`))?.id ?? null}
          onClose={(said) => {
            setCompose(null);
            if (said) setNotice(said);
            void loadDrafts().catch(() => {});
          }}
          onSend={send}
          onKept={() => void loadDrafts().catch(() => {})}
          onSignedOut={onSignedOut}
        />
      )}
    </>
  );
}
