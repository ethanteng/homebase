import { Fragment, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import type { FormEvent, ReactNode } from "react";
import { Archive, ArchiveRestore, Ban, Hash, Link2, LoaderCircle, Lock, LogOut, MailQuestion, MessagesSquare, Orbit, Plus, Search, SlidersHorizontal, SquarePen, Tag, Trash2, UserPlus, Video, X } from "lucide-react";
import { api, ProblemError, SignedOutError } from "./api";
import { channelNames, conversationTitle, needsAttention, peopleIn, plainTag, sharesTag, spaceChannels, tagGroups } from "./chatApi";
import type { ChatChanges, ChatConversation, ChatOverview, ChatPerson, ChatSpace } from "./chatApi";
import ChatConversationView, { Avatar } from "./ChatConversation";
import { blockable, PersonActionsContext } from "./ChatDirect";
import type { PersonActions } from "./ChatDirect";
import InviteGuests from "./ChatInvite";
import ChatRequests from "./ChatRequests";
import ChatSpaceSettings from "./ChatSpaceSettings";
import ChatThreadView from "./ChatThread";
import ChatThreadsView from "./ChatThreads";
import Notice from "./Notice";
import Sheet from "./Sheet";

const pause = (ms: number, signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    const timer = window.setTimeout(resolve, ms);
    signal.addEventListener("abort", () => {
      window.clearTimeout(timer);
      resolve();
    });
  });

/** Whether the window is narrow enough to show the list or the conversation, not both (styles.css). */
function useNarrow() {
  const query = "(max-width: 820px)";
  const [narrow, setNarrow] = useState(() => typeof window.matchMedia === "function" && window.matchMedia(query).matches);
  useEffect(() => {
    if (typeof window.matchMedia !== "function") return;
    const list = window.matchMedia(query);
    const changed = () => setNarrow(list.matches);
    changed();
    list.addEventListener("change", changed);
    return () => list.removeEventListener("change", changed);
  }, []);
  return narrow;
}

/** Where everything in no space is, and where direct messages are, beside each space by its id: a tab each. */
const HOME = "";
const DIRECT = "direct";

/** The conversation this browser was last left on, opened again next time. */
const LAST_OPEN = "uncloud.chat.open";

type Dialog = "channel" | "direct" | "browse" | "details";

/** The tab a conversation is in. */
const placeOf = (overview: ChatOverview, conversation: ChatConversation) =>
  conversation.kind === "direct" ? DIRECT : (overview.spaces?.find((one) => one.id === conversation.space)?.id ?? HOME);

/** A space being made, from a tag if it has one, or changed. */
type Shaping = { space: ChatSpace | null; tag: string | null };

interface Props {
  onSignedOut: () => void;
  /** What needs the person's attention, for Chat in the sidebar: new direct messages and mentions. */
  onAttention: (count: number) => void;
  /**
   * Somebody asked in by link, on their own page (docs/chat.md, What a guest can reach): their channels
   * and the open ones that share a tag or a space with them, and direct messages with the people there, so nothing here
   * offers to make or find anything beyond those.
   */
  guest?: boolean;
  /** A conversation to open, from Home, until it has been. */
  opening?: string | null;
  onOpened?: () => void;
}

/**
 * The household's chat (docs/chat.md, The web app): a tab each for its channels, direct messages and spaces, what's in it on the left, the
 * one open on the right, as Mail has its list beside what's open. One request waits for changes at
 * a time, and what it says changed is read again.
 */
export default function Chat({ onSignedOut, onAttention, guest = false, opening = null, onOpened }: Props) {
  const [overview, setOverview] = useState<ChatOverview | null>(null);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [openId, setOpenId] = useState<string | null>(() => {
    try {
      return window.localStorage.getItem(LAST_OPEN);
    } catch {
      return null;
    }
  });
  // On a narrow window, the list or the conversation: this says which.
  const [reading, setReading] = useState(false);
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const narrow = useNarrow();
  const [revisions, setRevisions] = useState<Record<string, number>>({});
  const [everything, setEverything] = useState(0);
  // Threads (docs/chat.md, Threads): the list of the ones the person follows, in place of a conversation,
  // and the one open beside the conversation, by the message it replies to.
  // Or the people waiting to be let into the space that's open (docs/chat.md, Spaces).
  const [pane, setPane] = useState<"threads" | "requests" | null>(null);
  const threadsShown = pane === "threads";
  // The tab looked at: a space by its id, HOME or DIRECT. Undefined, it's wherever the conversation open is.
  const [chosenPlace, setChosenPlace] = useState<string | undefined>(undefined);
  // Whether everybody's requests are shown under Requests, when there's more than one.
  const [asking, setAsking] = useState(false);
  const [shaping, setShaping] = useState<Shaping | null>(null);
  // The conversation each tab was last left on.
  const leftOn = useRef(new Map<string, string>());
  const [thread, setThread] = useState<number | null>(null);
  const [threadsRevision, setThreadsRevision] = useState(0);
  const dismissNotice = useCallback(() => setNotice(""), []);

  const failed = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    },
    [onSignedOut],
  );

  // Readings of the list can overlap: one for what changed, and one after something done here. An answer that
  // comes after a later reading's is out of date, and would say a channel just made has gone.
  const asked = useRef(0);
  const answered = useRef(0);
  const load = useCallback(async (signal?: AbortSignal) => {
    const request = ++asked.current;
    const next = await api<ChatOverview>("/chat", { signal });
    if (!signal?.aborted && request > answered.current) {
      answered.current = request;
      setOverview(next);
      setError("");
    }
    return next;
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    load(controller.signal).catch((failure: unknown) => {
      if (!controller.signal.aborted) failed(failure);
    });
    return () => controller.abort();
  }, [load, failed]);

  const attention = useRef(onAttention);
  attention.current = onAttention;
  useEffect(() => {
    if (overview) attention.current(needsAttention(overview));
  }, [overview]);

  // One request waiting at a time, answered when anything this person can see changes.
  const listening = overview !== null;
  const first = useRef<number | null>(null);
  if (overview && first.current === null) first.current = overview.cursor;
  useEffect(() => {
    if (!listening) return;
    const controller = new AbortController();
    const { signal } = controller;
    let since = first.current!;
    void (async () => {
      while (!signal.aborted) {
        const asked = Date.now();
        try {
          const changes = await api<ChatChanges>(`/chat/changes?since=${since}&wait=25`, { signal });
          if (changes.conversations.length > 0 || changes.list || changes.threads || changes.many || changes.reset) {
            await load(signal);
            if (changes.many || changes.reset) setEverything((value) => value + 1);
            else if (changes.conversations.length > 0)
              setRevisions((current) => {
                const next = { ...current };
                for (const id of changes.conversations) next[id] = (next[id] ?? 0) + 1;
                return next;
              });
            if (changes.threads || changes.many || changes.reset) setThreadsRevision((value) => value + 1);
          } else if (Date.now() - asked < 1000) await pause(1000, signal);
          // The cursor the changes came with, not the list's: anything after it is asked about next.
          since = changes.cursor;
        } catch (failure) {
          if (signal.aborted) return;
          if (failure instanceof SignedOutError) return onSignedOut();
          await pause(5000, signal);
        }
      }
    })();
    return () => controller.abort();
  }, [listening, load, onSignedOut]);

  const people = useMemo(() => new Map((overview?.people ?? []).map((person) => [person.id, person])), [overview]);

  const { open, place } = useMemo(() => {
    const none: { open: ChatConversation | null; place: string } = { open: null, place: HOME };
    if (!overview) return none;
    const all = [...overview.conversations, ...overview.channels];
    const last = all.find((conversation) => conversation.id === openId);
    const home = overview.conversations.filter((conversation) => placeOf(overview, conversation) === HOME);
    const firstOf = (within: string) => {
      if (within === HOME) return home.find((conversation) => conversation.everyone) ?? home[0] ?? null;
      // Not somebody's request, which is opened to answer it.
      if (within === DIRECT)
        return overview.conversations.find((one) => one.kind === "direct" && !one.closed && one.state !== "request") ?? null;
      const there = spaceChannels(overview, (overview.spaces ?? []).find((one) => one.id === within)!);
      return there.find((channel) => channel.joined) ?? there[0] ?? null;
    };
    const there =
      chosenPlace === DIRECT ||
      (chosenPlace === HOME && home.length > 0) ||
      (overview.spaces ?? []).some((one) => one.id === chosenPlace);
    if (chosenPlace !== undefined && there)
      return { open: last && placeOf(overview, last) === chosenPlace ? last : firstOf(chosenPlace), place: chosenPlace };
    const channels = overview.conversations.filter((conversation) => conversation.kind === "channel");
    const start = last ?? home.find((conversation) => conversation.everyone) ?? home[0] ?? channels[0] ?? overview.conversations[0] ?? null;
    return { open: start, place: start ? placeOf(overview, start) : HOME };
  }, [overview, openId, chosenPlace]);
  const space = overview?.spaces?.find((one) => one.id === place) ?? null;
  const displayedId = useRef(open?.id);
  displayedId.current = open?.id;
  // A pending Message action can only open its DM while the person is still on the same view.
  const messageIntent = useRef(0);
  useLayoutEffect(() => {
    messageIntent.current++;
  }, [open?.id, place, pane, thread, reading, dialog, shaping]);

  useEffect(() => {
    if (!open) return;
    leftOn.current.set(place, open.id);
    try {
      window.localStorage.setItem(LAST_OPEN, open.id);
    } catch {
      // A browser that keeps nothing opens #general next time instead.
    }
  }, [open, place]);

  // Remember the automatically opened conversation too. If the one open has gone, close its thread and
  // details. On a narrow window it's back to the list.
  useEffect(() => {
    if (!overview || (open?.id ?? null) === openId) return;
    setOpenId(open?.id ?? null);
    if (openId === null) return;
    setThread(null);
    setReading(false);
    setDialog((current) => (current === "details" ? null : current));
  }, [overview, open, openId]);

  function show(id: string, withThread: number | null = null) {
    if (id !== open?.id || withThread !== null) setThread(withThread);
    setOpenId(id);
    setChosenPlace(undefined);
    setPane(null);
    setReading(true);
  }

  /** To a tab, where it was last left. On a narrow window, its list. */
  function visit(to: string) {
    setChosenPlace(to);
    setOpenId((current) => leftOn.current.get(to) ?? current);
    setThread(null);
    setPane(null);
    setReading(false);
  }

  useEffect(() => {
    if (opening === null) return;
    setThread(null);
    setOpenId(opening);
    setChosenPlace(undefined);
    setPane(null);
    setReading(true);
    onOpened?.();
  }, [opening, onOpened]);

  const read = useCallback((id: string, to: number) => {
    setOverview((current) =>
      current && {
        ...current,
        conversations: current.conversations.map((conversation) =>
          conversation.id === id && to >= conversation.readTo
            ? { ...conversation, readTo: to, unread: 0, mentions: 0, lastMessage: Math.max(conversation.lastMessage, to) }
            : conversation,
        ),
      },
    );
  }, []);

  async function join(conversation: ChatConversation) {
    try {
      await api(`/chat/conversations/${conversation.id}/join`, { method: "POST" });
      await load();
      show(conversation.id);
      setNotice(`You joined #${conversation.name}.`);
    } catch (failure) {
      failed(failure);
    }
  }

  /** Opens the direct messages with somebody, making them the first time. */
  async function message(person: ChatPerson) {
    const intent = ++messageIntent.current;
    try {
      const started = await api<ChatConversation>("/chat/conversations", {
        method: "POST",
        body: JSON.stringify({ kind: "direct", people: [person.id] }),
      });
      await load();
      if (messageIntent.current === intent) show(started.id);
    } catch (failure) {
      if (messageIntent.current === intent || failure instanceof SignedOutError) failed(failure);
    }
  }

  async function block(person: ChatPerson, on: boolean) {
    try {
      await api(`/chat/people/${person.id}/block`, { method: "PUT", body: JSON.stringify({ on }) });
      await load();
      // With their messages open, what's at the foot of them says so.
      if (open?.kind !== "direct") setNotice(on ? `You blocked ${person.name}.` : `You unblocked ${person.name}.`);
    } catch (failure) {
      failed(failure);
    }
  }

  async function answer(conversation: ChatConversation, accept: boolean) {
    try {
      await api(`/chat/conversations/${conversation.id}/answer`, { method: "POST", body: JSON.stringify({ accept }) });
      await load();
      if (!accept && displayedId.current === conversation.id) leave(DIRECT);
    } catch (failure) {
      failed(failure);
    }
  }

  /** Nothing open any more, in the tab it was in. On a narrow window, its list. */
  function leave(at: string | undefined) {
    if (at !== undefined) leftOn.current.delete(at);
    setChosenPlace(at);
    setOpenId(null);
    setThread(null);
    setReading(false);
  }

  const actions = useRef<Pick<PersonActions, "message" | "block">>({ message, block });
  actions.current = { message, block };
  const personActions = useMemo(
    (): PersonActions | null =>
      overview && {
        me: overview.me,
        canMessage: new Set(overview.canMessage ?? []),
        blocked: new Set(overview.blocked ?? []),
        message: (person) => void actions.current.message(person),
        block: (person, on) => void actions.current.block(person, on),
      },
    [overview],
  );

  const spaces = overview?.spaces ?? [];
  const inNone = (conversation: ChatConversation) => overview !== null && placeOf(overview, conversation) === HOME;
  // A guest who's only here for one space has nothing else to go to, and it's called what it is.
  const only = guest && spaces.length === 1 && !overview?.conversations.some(inNone) ? spaces[0] : null;
  const messaging =
    !guest || (overview?.canMessage ?? []).length > 0 || (overview?.conversations ?? []).some((one) => one.kind === "direct" && !one.closed);
  const tabbed = messaging || (spaces.length > 0 && !only);
  const title = only?.name ?? "Chat";

  const heading = (actions?: ReactNode) => (
    // On a narrow window, a conversation open has the window to itself: what makes new ones is in the list.
    <div className={`page-heading chat-heading${reading ? " reading" : ""}`}>
      <h1>{title}</h1>
      {actions && <div className="heading-actions">{actions}</div>}
    </div>
  );

  if (overview === null)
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

  const me = overview.me;
  const channels = overview.conversations
    .filter((conversation) => conversation.kind === "channel" && inNone(conversation))
    .sort((a, b) => (a.everyone === b.everyone ? (a.name ?? "").localeCompare(b.name ?? "") : a.everyone ? -1 : 1));
  // Channels with tags are under each of them, with the open ones there that they aren't in; the rest are together.
  const untagged = channels.filter((channel) => channel.tags.length === 0);
  const groups = tagGroups(overview);
  const found = overview.channels.filter(inNone);
  const within = space ? spaceChannels(overview, space) : [];
  const administrator = overview.admin === true && !guest;
  const splitThreads = overview.directThreads !== undefined;
  const directThreads = overview.directThreads ?? 0;
  const homeThreads = overview.threads - directThreads - spaces.reduce((total, one) => total + one.threads, 0);
  // An older host groups DMs with channels outside of spaces.
  const threadScope = tabbed ? (space?.id ?? (splitThreads ? (place === DIRECT ? DIRECT : "home") : HOME)) : undefined;
  const threadsNew = !tabbed ? overview.threads : space ? space.threads : place === DIRECT && splitThreads ? directThreads : homeThreads;
  const newIn = (here: (conversation: ChatConversation) => boolean) =>
    needsAttention({ ...overview, conversations: overview.conversations.filter(here), threads: 0, spaces: [] });
  const tab = (to: string, name: string, count: number) => {
    const active = place === to;
    return (
      <button
        key={to}
        type="button"
        className={`chat-tab${active ? " active" : ""}`}
        aria-current={active ? "true" : undefined}
        onClick={() => visit(to)}
      >
        <span>{name}</span>
        {count > 0 && (
          <span className="chat-count" aria-label={`${count.toLocaleString()} new`}>
            {count > 99 ? "99+" : count}
          </span>
        )}
      </button>
    );
  };
  const shown = overview.conversations.filter((conversation) => conversation.kind === "direct" && (!conversation.closed || conversation.id === open?.id));
  const directs = shown.filter((conversation) => conversation.state !== "request");
  const requests = shown.filter((conversation) => conversation.state === "request");
  // Who can be added: accounts with Chat. A guest is in their channels by invitation only.
  const others = overview.people.filter((person) => person.active && !person.guest && person.id !== me.id);
  // Who can be written to: every account, and the guests they share a channel or a space with.
  const writable = (overview.canMessage ?? others.map((person) => person.id))
    .flatMap((id) => people.get(id) ?? [])
    .sort((a, b) => a.name.localeCompare(b.name));

  const row = (conversation: ChatConversation) => {
    const title = conversationTitle(conversation, me.id, people);
    const count = conversation.kind === "direct" ? conversation.unread : conversation.mentions;
    const active = pane === null && conversation.id === open?.id;
    const withWhom = conversation.people.filter((id) => id !== me.id);
    return (
      <button
        key={conversation.id}
        type="button"
        className={`mail-box chat-row${active ? " active" : ""}${conversation.unread > 0 ? " unread" : ""}${conversation.joined ? "" : " looking"}`}
        title={conversation.joined ? undefined : "Not joined"}
        aria-current={active ? "page" : undefined}
        onClick={() => show(conversation.id)}
      >
        {conversation.kind === "channel" ? (
          conversation.private ? (
            <Lock size={16} aria-label="Private" />
          ) : (
            <Hash size={17} aria-hidden="true" />
          )
        ) : (
          <Avatar person={withWhom.length === 1 ? people.get(withWhom[0]) : undefined} small />
        )}
        <span className="mail-box-name">{title}</span>
        {conversation.archived && <Archive size={14} aria-label="Archived" />}
        {(conversation.call ?? 0) > 0 && <Video size={17} className="chat-on-call" aria-label="On a call" />}
        {count > 0 && (
          <span className="chat-count" aria-label={`${count.toLocaleString()} new`}>
            {count > 99 ? "99+" : count}
          </span>
        )}
      </button>
    );
  };

  return (
    <PersonActionsContext value={personActions}>
      {heading(
        messaging ? (
          <>
            {!guest && (
              <button className="button secondary" onClick={() => setDialog("channel")}>
                <Plus size={16} />
                <span>New channel</span>
              </button>
            )}
            <button className="button primary" onClick={() => setDialog("direct")} disabled={writable.length === 0}>
              <SquarePen size={16} />
              <span>New message</span>
            </button>
          </>
        ) : undefined,
      )}
      {notice && <Notice text={notice} onDismiss={dismissNotice} />}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      {tabbed && (
        <nav className={`chat-tabs${reading ? " reading" : ""}`} aria-label="Spaces">
          {(!guest || overview.conversations.some(inNone)) && tab(HOME, "Home", newIn(inNone) + homeThreads)}
          {only && tab(only.id, "Channels", newIn((conversation) => conversation.space === only.id) + only.threads)}
          {messaging && tab(DIRECT, "Messages", newIn((conversation) => conversation.kind === "direct") + directThreads)}
          {!only && spaces.map((one) =>
            tab(one.id, one.name, newIn((conversation) => conversation.space === one.id) + one.threads + one.requests),
          )}
          {administrator && (
            <>
              <button
                type="button"
                className="icon-button"
                aria-label="Make a space"
                title="Make a space"
                onClick={() => setShaping({ space: null, tag: null })}
              >
                <Plus size={18} />
              </button>
              {space && (
                <button
                  type="button"
                  className="icon-button chat-tabs-settings"
                  aria-label={`${space.name} settings`}
                  title={`${space.name} settings`}
                  onClick={() => setShaping({ space, tag: null })}
                >
                  <SlidersHorizontal size={18} />
                </button>
              )}
            </>
          )}
        </nav>
      )}
      <div className={`chat-layout${reading ? " reading" : ""}${thread !== null && pane === null && open ? " threaded" : ""}`}>
        <nav className="chat-list" aria-label="Conversations">
          {place === DIRECT && requests.length > 0 && (
            <>
              <button
                type="button"
                className={`mail-box chat-row unread${requests.length === 1 && pane === null && requests[0].id === open?.id ? " active" : ""}`}
                aria-expanded={requests.length > 1 ? asking : undefined}
                // Just one is opened at once. More are listed under it, to choose from.
                onClick={() => (requests.length === 1 ? show(requests[0].id) : setAsking(!asking))}
              >
                <MailQuestion size={16} aria-hidden="true" />
                <span className="mail-box-name">Requests</span>
                <span className="chat-count" aria-label={`${requests.length.toLocaleString()} waiting`}>
                  {requests.length > 99 ? "99+" : requests.length}
                </span>
              </button>
              {requests.length > 1 && asking && <div className="chat-requests-from">{requests.map(row)}</div>}
            </>
          )}
          {space && administrator && (space.joining === "ask" || space.requests > 0) && (
            <button
              type="button"
              className={`mail-box chat-row${pane === "requests" ? " active" : ""}${space.requests > 0 ? " unread" : ""}`}
              aria-current={pane === "requests" ? "page" : undefined}
              onClick={() => {
                setPane("requests");
                setReading(true);
              }}
            >
              <UserPlus size={16} aria-hidden="true" />
              <span className="mail-box-name">Requests</span>
              {space.requests > 0 && (
                <span className="chat-count" aria-label={`${space.requests.toLocaleString()} waiting`}>
                  {space.requests > 99 ? "99+" : space.requests}
                </span>
              )}
            </button>
          )}
          <button
            type="button"
            className={`mail-box chat-row chat-threads-row${threadsShown ? " active" : ""}${threadsNew > 0 ? " unread" : ""}`}
            aria-current={threadsShown ? "page" : undefined}
            onClick={() => {
              setPane("threads");
              setReading(true);
            }}
          >
            <MessagesSquare size={16} aria-hidden="true" />
            <span className="mail-box-name">Threads</span>
            {threadsNew > 0 && (
              <span className="chat-count" aria-label={`${threadsNew.toLocaleString()} with new replies`}>
                {threadsNew > 99 ? "99+" : threadsNew}
              </span>
            )}
          </button>
          {place === DIRECT ? (
            <>
              {directs.map(row)}
              {directs.length === 0 && requests.length === 0 && (
                <p className="muted chat-list-note">
                  {writable.length > 0 ? "Write to anybody here with New message." : "Nobody else here has Chat yet."}
                </p>
              )}
            </>
          ) : space ? (
            <>
              <h2 className="chat-list-head">Channels</h2>
              {within.map(row)}
            </>
          ) : (
          <>
          {(untagged.length > 0 || !guest) && <h2 className="chat-list-head">Channels</h2>}
          {untagged.map(row)}
          {!guest && (
            <button type="button" className="mail-box chat-row chat-more" onClick={() => setDialog("browse")}>
              <Search size={16} aria-hidden="true" />
              <span className="mail-box-name">
                Find channels{found.length > 0 ? ` (${found.length.toLocaleString()})` : ""}
              </span>
            </button>
          )}
          {groups.map((group) => (
            <Fragment key={group.tag}>
              <div className="chat-list-group">
                <h2 className="chat-list-head">{group.tag}</h2>
                {administrator && (
                  <button
                    type="button"
                    className="icon-button"
                    aria-label={`Make a space from ${group.tag}`}
                    title="Make a space"
                    onClick={() => setShaping({ space: null, tag: group.tag })}
                  >
                    <Orbit size={15} />
                  </button>
                )}
              </div>
              {group.channels.map(row)}
            </Fragment>
          ))}
          </>
          )}
        </nav>
        {pane === "requests" && space ? (
          <ChatRequests
            key={space.id}
            space={space}
            revision={overview.cursor}
            onAnswered={() => load().catch(failed)}
            onBack={() => setReading(false)}
            onSignedOut={onSignedOut}
          />
        ) : threadsShown ? (
          <ChatThreadsView
            key={place}
            space={threadScope}
            me={me}
            people={people}
            conversations={[...overview.conversations, ...overview.channels]}
            revision={threadsRevision + everything}
            onOpen={(conversation, message) => show(conversation, message)}
            onBack={() => setReading(false)}
            onSignedOut={onSignedOut}
          />
        ) : open ? (
          <ChatConversationView
            key={open.id}
            conversation={open}
            me={me}
            people={people}
            // A thread changing changes what its message says of it: how many replies, and how many are new.
            revision={(revisions[open.id] ?? 0) + everything + threadsRevision}
            onScreen={(!narrow || reading) && !(narrow && thread !== null)}
            onRead={read}
            onJoin={() => void join(open)}
            onAnswer={(accept) => answer(open, accept)}
            onDetails={() => setDialog("details")}
            onBack={() => setReading(false)}
            onNotice={setNotice}
            onSignedOut={onSignedOut}
            gifs={overview.gifs}
            calls={overview.calls === true}
            openThread={thread}
            onThread={setThread}
          />
        ) : (
          <section className="chat-conversation chat-welcome">
            <MessagesSquare size={32} aria-hidden="true" />
            <p>Choose a conversation.</p>
          </section>
        )}
        {open && thread !== null && pane === null && (
          <ChatThreadView
            key={`${open.id}/${thread}`}
            conversation={open}
            parent={thread}
            me={me}
            people={people}
            revision={(revisions[open.id] ?? 0) + everything + threadsRevision}
            gifs={overview.gifs}
            onClose={() => setThread(null)}
            onNotice={setNotice}
            onSignedOut={onSignedOut}
          />
        )}
      </div>
      {dialog === "channel" && (
        <NewChannel
          others={others}
          space={space}
          onClose={() => setDialog(null)}
          onMade={async (made) => {
            setDialog(null);
            await load().catch(failed);
            show(made.id);
          }}
          onSignedOut={onSignedOut}
        />
      )}
      {dialog === "direct" && (
        <NewDirect
          people={writable}
          guest={guest}
          onClose={() => setDialog(null)}
          onStarted={async (started) => {
            setDialog(null);
            await load().catch(failed);
            show(started.id);
          }}
          onSignedOut={onSignedOut}
        />
      )}
      {dialog === "browse" && (
        <FindChannels
          channels={found}
          onClose={() => setDialog(null)}
          onLook={(id) => {
            setDialog(null);
            show(id);
          }}
          onJoin={(channel) => {
            setDialog(null);
            void join(channel);
          }}
        />
      )}
      {shaping && (
        <ChatSpaceSettings
          space={shaping.space}
          tag={shaping.tag}
          channels={[...overview.conversations, ...overview.channels]}
          onChanged={() => load().catch(failed)}
          onMade={(made) => visit(made.id)}
          onEnded={async (name) => {
            setShaping(null);
            setChosenPlace(undefined);
            setPane(null);
            await load().catch(failed);
            setNotice(`${name} is no longer a space. Its channels are still here.`);
          }}
          onClose={() => setShaping(null)}
          onSignedOut={onSignedOut}
        />
      )}
      {dialog === "details" && open && (
        <Details
          key={open.id}
          conversation={open}
          me={me}
          people={people}
          others={others}
          guest={guest}
          lastChannel={guest && overview.conversations.filter((one) => one.kind === "channel").length === 1}
          blocked={(overview.blocked ?? []).some((id) => open.kind === "direct" && open.people.includes(id))}
          onBlock={block}
          channels={[...overview.conversations, ...overview.channels]
            .filter((channel) => channel.kind === "channel" && channel.id !== open.id)
            .sort((a, b) => (a.name ?? "").localeCompare(b.name ?? ""))}
          onClose={() => setDialog(null)}
          onChanged={async (said) => {
            await load().catch(failed);
            if (said) setNotice(said);
          }}
          onLeft={async (said) => {
            // The request may have finished after they moved to a different conversation.
            if (displayedId.current === open.id) {
              setDialog((current) => (current === "details" ? null : current));
              leave(open.kind === "direct" ? DIRECT : undefined);
            }
            await load().catch(failed);
            setNotice(said);
          }}
          onSignedOut={onSignedOut}
        />
      )}
    </PersonActionsContext>
  );
}

/** Everybody with Chat, ticked to choose. */
function Choose({
  people,
  chosen,
  onChange,
}: {
  people: ChatPerson[];
  chosen: ReadonlySet<string>;
  onChange: (chosen: Set<string>) => void;
}) {
  return (
    <ul className="chat-choose" aria-label="People">
      {people.map((person) => {
        const ticked = chosen.has(person.id);
        return (
          <li key={person.id}>
            <label>
              <input
                type="checkbox"
                checked={ticked}
                onChange={() => {
                  const next = new Set(chosen);
                  if (ticked) next.delete(person.id);
                  else next.add(person.id);
                  onChange(next);
                }}
              />
              <Avatar person={person} small />
              <span>{person.name}</span>
            </label>
          </li>
        );
      })}
    </ul>
  );
}

function NewChannel({
  others,
  space,
  onClose,
  onMade,
  onSignedOut,
}: {
  others: ChatPerson[];
  /** The space it's made in, whose channels are open to everybody there. */
  space: ChatSpace | null;
  onClose: () => void;
  onMade: (made: ChatConversation) => void;
  onSignedOut: () => void;
}) {
  const [name, setName] = useState("");
  const [topic, setTopic] = useState("");
  const [closed, setClosed] = useState(false);
  const [chosen, setChosen] = useState<Set<string>>(new Set());
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setProblem("");
    try {
      const made = await api<ChatConversation>("/chat/conversations", {
        method: "POST",
        body: JSON.stringify({ name, topic, private: closed && !space, people: [...chosen], space: space?.id }),
      });
      onMade(made);
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t make that channel.");
      setBusy(false);
    }
  }

  return (
    <Sheet title={space ? `New channel in ${space.name}` : "New channel"} onClose={onClose}>
      <form className="edit-body" onSubmit={submit}>
        <label className="rename-label" htmlFor="chat-channel-name">
          Name
        </label>
        <input
          id="chat-channel-name"
          className="path-input"
          value={name}
          onChange={(event) => setName(event.target.value)}
          placeholder="trip-to-lisbon"
          maxLength={80}
          autoComplete="off"
          autoFocus
        />
        <label className="rename-label" htmlFor="chat-channel-topic">
          What it’s for (optional)
        </label>
        <input
          id="chat-channel-topic"
          className="path-input"
          value={topic}
          onChange={(event) => setTopic(event.target.value)}
          maxLength={250}
          autoComplete="off"
        />
        {!space && (
          <label className="chat-check">
            <input type="checkbox" checked={closed} onChange={(event) => setClosed(event.target.checked)} />
            <span>
              <strong>Private</strong>
              <span className="muted">
                {" "}
                Only the people in it can see it. Otherwise anybody here with Chat can find it and join.
              </span>
            </span>
          </label>
        )}
        {others.length > 0 && (
          <>
            <span className="rename-label">Add people now (optional)</span>
            <Choose people={others} chosen={chosen} onChange={setChosen} />
          </>
        )}
        {problem && (
          <p className="error-message" role="alert">
            {problem}
          </p>
        )}
        <div className="edit-actions">
          <button type="button" className="button secondary" onClick={onClose} disabled={busy}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={busy || name.trim() === ""}>
            Make channel
          </button>
        </div>
      </form>
    </Sheet>
  );
}

/**
 * Who to write to: one person, or, among accounts, several for a group. With a guest in it it's only ever between two, so
 * choosing one is instead of whoever was chosen.
 */
function NewDirect({
  people,
  guest,
  onClose,
  onStarted,
  onSignedOut,
}: {
  people: ChatPerson[];
  guest: boolean;
  onClose: () => void;
  onStarted: (started: ChatConversation) => void;
  onSignedOut: () => void;
}) {
  const [chosen, setChosen] = useState<ReadonlySet<string>>(new Set());
  const [search, setSearch] = useState("");
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  const alone = (person: ChatPerson) => guest || person.guest;
  const found = people.filter((person) => person.name.toLocaleLowerCase().includes(search.trim().toLocaleLowerCase()));

  function choose(person: ChatPerson) {
    if (alone(person)) return setChosen(new Set([person.id]));
    const next = new Set(people.filter((other) => chosen.has(other.id) && !alone(other)).map((other) => other.id));
    if (!next.delete(person.id)) next.add(person.id);
    setChosen(next);
  }

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy || chosen.size === 0) return;
    setBusy(true);
    setProblem("");
    try {
      const started = await api<ChatConversation>("/chat/conversations", {
        method: "POST",
        body: JSON.stringify({ kind: "direct", people: [...chosen] }),
      });
      onStarted(started);
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t start that.");
      setBusy(false);
    }
  }

  return (
    <Sheet title="New message" onClose={onClose}>
      <form className="edit-body" onSubmit={submit}>
        <div className="chat-picker-search">
          <Search size={16} aria-hidden="true" />
          <input
            type="search"
            aria-label="Find somebody"
            placeholder="Find somebody"
            value={search}
            autoComplete="off"
            autoFocus
            onChange={(event) => setSearch(event.target.value)}
          />
        </div>
        <ul className="chat-choose" aria-label="People">
          {found.map((person) => (
            <li key={person.id}>
              <label>
                <input
                  type={alone(person) ? "radio" : "checkbox"}
                  name={alone(person) ? "chat-direct-with" : undefined}
                  checked={chosen.has(person.id)}
                  disabled={!alone(person) && !chosen.has(person.id) && chosen.size >= 8}
                  onChange={() => choose(person)}
                />
                <Avatar person={person} small />
                <span>
                  {person.name}
                  {person.guest && <span className="chat-guest">Guest</span>}
                </span>
              </label>
            </li>
          ))}
        </ul>
        {problem && (
          <p className="error-message" role="alert">
            {problem}
          </p>
        )}
        <div className="edit-actions">
          <button type="button" className="button secondary" onClick={onClose} disabled={busy}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={busy || chosen.size === 0}>
            Start
          </button>
        </div>
      </form>
    </Sheet>
  );
}

function FindChannels({
  channels,
  onClose,
  onLook,
  onJoin,
}: {
  channels: ChatConversation[];
  onClose: () => void;
  onLook: (id: string) => void;
  onJoin: (channel: ChatConversation) => void;
}) {
  return (
    <Sheet title="Find channels" onClose={onClose}>
      <div className="edit-body">
        {channels.length === 0 ? (
          <p className="field-help">You’re in every open channel here. To join a private one, someone in it has to add you.</p>
        ) : (
          <ul className="chat-find">
            {channels.map((channel) => (
              <li key={channel.id}>
                <span className="chat-find-name">
                  <strong>
                    <Hash size={15} aria-hidden="true" />
                    {channel.name}
                  </strong>
                  <span className="muted">
                    {channel.topic ? `${channel.topic} · ` : ""}
                    {channel.people.length.toLocaleString()} {channel.people.length === 1 ? "person" : "people"}
                  </span>
                </span>
                <button type="button" className="button secondary" onClick={() => onLook(channel.id)}>
                  View
                </button>
                <button type="button" className="button primary" onClick={() => onJoin(channel)}>
                  Join
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>
    </Sheet>
  );
}

/**
 * What a conversation is and who's in it: a channel's name, topic and tags, which anybody in it can
 * change; adding people; leaving; archiving, for whoever made it or an administrator; and deleting,
 * for an administrator.
 */
function Details({
  conversation,
  me,
  people,
  others,
  guest,
  lastChannel,
  blocked,
  onBlock,
  channels,
  onClose,
  onChanged,
  onLeft,
  onSignedOut,
}: {
  conversation: ChatConversation;
  me: ChatPerson;
  people: ReadonlyMap<string, ChatPerson>;
  others: ChatPerson[];
  /** A guest sees who's in it and can leave; changing it, and asking anybody else in, is for accounts. */
  guest: boolean;
  /** A guest's only channel: leaving it is leaving altogether. */
  lastChannel: boolean;
  /** Direct messages with somebody they've blocked. */
  blocked: boolean;
  onBlock: (person: ChatPerson, on: boolean) => Promise<void>;
  /** Every other channel they can see, for the tags they have and who a shared one lets in. */
  channels: ChatConversation[];
  onClose: () => void;
  onChanged: (said?: string) => Promise<void>;
  onLeft: (said: string) => Promise<void>;
  onSignedOut: () => void;
}) {
  const channel = conversation.kind === "channel";
  const [nameDraft, setName] = useState<string | null>(null);
  const [topicDraft, setTopic] = useState<string | null>(null);
  const [tagDraft, setTagDraft] = useState<{ original: string[]; tags: string[] } | null>(null);
  const name = nameDraft ?? conversation.name ?? "";
  const topic = topicDraft ?? conversation.topic ?? "";
  const tags = tagDraft?.tags ?? conversation.tags;
  const originalTags = tagDraft?.original ?? conversation.tags;
  const setTags = (next: string[]) => setTagDraft({ original: originalTags, tags: next });
  // A tag being typed, which Save keeps as if Enter had been pressed.
  const [typing, setTyping] = useState<string | null>(null);
  const [adding, setAdding] = useState<Set<string> | null>(null);
  const [inviting, setInviting] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  const title = conversationTitle(conversation, me.id, people);
  const writable = conversation.joined && !conversation.archived;
  const changeable = writable && !guest;
  const inIt = conversation.everyone
    ? peopleIn(conversation, people)
    : conversation.people.map(
        (id) => people.get(id) ?? { id, name: "Somebody who’s gone", guest: false, active: false },
      );
  // Whoever direct messages with a guest are with, to block.
  const stranger = channel || !conversation.state ? undefined : inIt.find((person) => blockable(me, person));
  const typed = plainTag(typing ?? "");
  const wanted = typed === "" || sharesTag([typed], tags) ? tags : [...tags, typed];
  const addsTags = wanted.some((tag) => !sharesTag([tag], originalTags));
  const retagged = wanted.length !== originalTags.length || addsTags;
  // Channels they aren't shown can't be named, so the host is asked whether the new tags let in guests of any. Save
  // waits for the answer, and without one it's said that there may be.
  const asking = conversation.private ? "" : JSON.stringify(wanted.filter((tag) => !sharesTag([tag], originalTags)));
  const [unseen, setUnseen] = useState({ asked: "", there: false });
  const checking = addsTags && asking !== "" && unseen.asked !== asking;
  useEffect(() => {
    const added: string[] = asking === "" ? [] : JSON.parse(asking);
    if (added.length === 0) return setUnseen({ asked: "", there: false });
    const controller = new AbortController();
    const timer = setTimeout(() => {
      const query = new URLSearchParams(added.map((tag) => ["tag", tag]));
      api<{ unseen: boolean }>(`/chat/conversations/${conversation.id}/unseen?${query}`, { signal: controller.signal })
        .then((answer) => answer.unseen, () => true)
        .then((there) => {
          if (!controller.signal.aborted) setUnseen({ asked: asking, there });
        });
    }, 250);
    return () => {
      clearTimeout(timer);
      controller.abort();
    };
  }, [asking, conversation.id]);
  // Whom the tags chosen here would newly let in, and to what (docs/chat.md, Tags). An archived channel is open to
  // nobody new, but its guests are still in it.
  const joining = channels.filter((other) => sharesTag(other.tags, wanted) && !sharesTag(other.tags, conversation.tags));
  const opened = joining.filter((other) => !other.private && !other.archived);
  const hasGuests = inIt.some((person) => person.guest);
  const known = [...new Set(channels.flatMap((other) => other.tags))].filter((tag) => !sharesTag([tag], tags));
  // What anybody asked in here will see beside it, and whether a guest who leaves can come back by themself. A channel in
  // a space has the rest of it beside it, and no tags.
  const near = (other: ChatConversation) =>
    conversation.space ? other.space === conversation.space : !other.space && sharesTag(other.tags, conversation.tags);
  const beside = channels.filter((other) => !other.private && !other.archived && near(other));
  const returnable =
    !conversation.private &&
    !conversation.archived &&
    channels.some((other) => other.joined && near(other));
  const addable = others.filter((person) => !conversation.people.includes(person.id));

  async function act(work: () => Promise<void>) {
    setBusy(true);
    setProblem("");
    try {
      await work();
    } catch (failure) {
      if (failure instanceof SignedOutError) return onSignedOut();
      setProblem(failure instanceof ProblemError || failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    } finally {
      setBusy(false);
    }
  }

  const change = (fields: Record<string, unknown>, said?: string) =>
    act(async () => {
      await api(`/chat/conversations/${conversation.id}`, { method: "PATCH", body: JSON.stringify(fields) });
      await onChanged(said);
    });

  return (
    <Sheet title={channel ? `#${title}` : title} onClose={onClose}>
      <div className="edit-body">
        {channel && changeable && (
          <form
            className="chat-details-form"
            onSubmit={(event) => {
              event.preventDefault();
              if (busy || checking) return;
              const fields: Record<string, unknown> = {};
              if (name.trim() !== (conversation.name ?? "")) fields.name = name;
              if (topic.trim() !== (conversation.topic ?? "")) fields.topic = topic;
              if (retagged) {
                fields.tags = wanted;
                fields.expectedTags = originalTags;
              }
              if (Object.keys(fields).length === 0) return;
              void act(async () => {
                await api<ChatConversation>(`/chat/conversations/${conversation.id}`, {
                  method: "PATCH",
                  body: JSON.stringify(fields),
                });
                await onChanged("Saved.");
                setName(null);
                setTopic(null);
                setTagDraft(null);
                setTyping(null);
              });
            }}
          >
            <label className="rename-label" htmlFor="chat-details-name">
              Name
            </label>
            <input
              id="chat-details-name"
              className="path-input"
              value={name}
              disabled={busy}
              maxLength={80}
              onChange={(event) => setName(event.target.value)}
              autoComplete="off"
            />
            <label className="rename-label" htmlFor="chat-details-topic">
              What it’s for
            </label>
            <input
              id="chat-details-topic"
              className="path-input"
              value={topic}
              disabled={busy}
              maxLength={250}
              onChange={(event) => setTopic(event.target.value)}
              autoComplete="off"
            />
            {!conversation.everyone && !conversation.space && (
              <>
                <span className="rename-label" id="chat-details-tags">
                  Tags
                </span>
                <div className="chat-tags" role="group" aria-labelledby="chat-details-tags">
                  {tags.map((tag) => (
                    <span key={tag} className="chat-tag">
                      <Tag size={14} aria-hidden="true" />
                      <span>{tag}</span>
                      <button
                        type="button"
                        aria-label={`Remove ${tag}`}
                        disabled={busy}
                        onClick={() => setTags(tags.filter((other) => other !== tag))}
                      >
                        <X size={14} />
                      </button>
                    </span>
                  ))}
                  {typing === null ? (
                    <button type="button" className="button secondary chat-tag-add" disabled={busy} onClick={() => setTyping("")}>
                      <Plus size={15} />
                      Add a tag
                    </button>
                  ) : (
                    <>
                      <input
                        className="path-input"
                        aria-label="New tag"
                        list="chat-details-known"
                        value={typing}
                        disabled={busy}
                        maxLength={40}
                        autoFocus
                        autoComplete="off"
                        onChange={(event) => {
                          if (tagDraft === null && plainTag(event.target.value) !== "") setTags(tags);
                          setTyping(event.target.value);
                        }}
                        onKeyDown={(event) => {
                          if (event.key !== "Enter" || event.nativeEvent.isComposing || typed === "") return;
                          event.preventDefault();
                          setTags(wanted);
                          setTyping(null);
                        }}
                      />
                      <datalist id="chat-details-known">
                        {known.map((tag) => (
                          <option key={tag} value={tag} />
                        ))}
                      </datalist>
                    </>
                  )}
                </div>
                {retagged && !conversation.private && joining.length > 0 && (
                  <p className="muted chat-tags-note">
                    Guests in {channelNames(joining)} will be able to read and join #{title}.
                  </p>
                )}
                {addsTags && !checking && unseen.there && (
                  <p className="muted chat-tags-note">
                    Guests in archived or private channels you aren’t in may be able to read and join #{title}.
                  </p>
                )}
                {retagged && hasGuests && opened.length > 0 && (
                  <p className="muted chat-tags-note">
                    Guests in #{title} will be able to read and join {channelNames(opened)}.
                  </p>
                )}
              </>
            )}
            <div className="edit-actions">
              <button
                type="submit"
                className="button secondary"
                disabled={
                  busy ||
                  checking ||
                  (name.trim() === (conversation.name ?? "") && topic.trim() === (conversation.topic ?? "") && !retagged)
                }
              >
                Save
              </button>
            </div>
          </form>
        )}
        <h3 className="chat-details-head">
          {conversation.everyone ? "Everybody with Chat" : `${inIt.length.toLocaleString()} ${inIt.length === 1 ? "person" : "people"}`}
        </h3>
        <ul className="chat-people">
          {inIt.map((person) => (
            <li key={person.id}>
              <Avatar person={person} small />
              <span>
                {person.name}
                {person.id === me.id && <span className="muted"> (you)</span>}
                {person.guest && <span className="chat-guest">Guest</span>}
                {!person.active && !person.guest && <span className="muted"> · no longer here</span>}
              </span>
            </li>
          ))}
        </ul>
        {channel && changeable && !conversation.everyone && addable.length > 0 && (
          adding === null ? (
            <button type="button" className="button secondary chat-details-add" onClick={() => setAdding(new Set())}>
              <UserPlus size={16} />
              Add people
            </button>
          ) : (
            <div className="chat-details-adding">
              <Choose people={addable} chosen={adding} onChange={setAdding} />
              <div className="edit-actions">
                <button type="button" className="button secondary" onClick={() => setAdding(null)} disabled={busy}>
                  Cancel
                </button>
                <button
                  type="button"
                  className="button primary"
                  disabled={busy || adding.size === 0}
                  onClick={() =>
                    void act(async () => {
                      await api(`/chat/conversations/${conversation.id}/people`, {
                        method: "POST",
                        body: JSON.stringify({ people: [...adding] }),
                      });
                      setAdding(null);
                      await onChanged(`Added ${adding.size === 1 ? "them" : `${adding.size.toLocaleString()} people`}.`);
                    })
                  }
                >
                  Add
                </button>
              </div>
            </div>
          )
        )}
        {channel && changeable && !conversation.everyone && (
          inviting ? (
            <>
              <h3 className="chat-details-head">Invite guests</h3>
              <InviteGuests channel={{ id: conversation.id, title }} beside={beside} onSignedOut={onSignedOut} />
            </>
          ) : (
            <button type="button" className="button secondary chat-details-add" onClick={() => setInviting(true)}>
              <Link2 size={16} />
              Invite a guest…
            </button>
          )
        )}
        {problem && (
          <p className="error-message" role="alert">
            {problem}
          </p>
        )}
        <div className="edit-actions chat-details-actions">
          {conversation.canArchive && (
            <button
              type="button"
              className="button secondary"
              disabled={busy}
              onClick={() =>
                void change(
                  { archived: !conversation.archived },
                  conversation.archived ? `#${title} is back.` : `#${title} is archived. It’s read-only until it’s brought back.`,
                )
              }
            >
              {conversation.archived ? <ArchiveRestore size={16} /> : <Archive size={16} />}
              {conversation.archived ? "Bring back" : "Archive"}
            </button>
          )}
          {channel && conversation.joined && !conversation.everyone && (
            <button
              type="button"
              className="button secondary"
              disabled={busy}
              onClick={() => {
                const asked = guest
                  ? lastChannel
                    ? `Leave #${title}? It’s your only channel here, so you’ll be signed out for good and your personal link will stop working.`
                    : returnable
                      ? null
                      : `Leave #${title}? You’d need a new invitation to come back to it.`
                  : conversation.private
                    ? `Leave #${title}? It’s private, so someone in it would have to add you back.`
                    : null;
                if (asked && !window.confirm(asked)) return;
                void act(async () => {
                  await api(`/chat/conversations/${conversation.id}/leave`, { method: "POST" });
                  await onLeft(`You left #${title}.`);
                });
              }}
            >
              <LogOut size={16} />
              Leave
            </button>
          )}
          {stranger && (
            <button
              type="button"
              className="button secondary"
              disabled={busy}
              onClick={() =>
                void act(async () => {
                  await onBlock(stranger, !blocked);
                  onClose();
                })
              }
            >
              <Ban size={16} />
              {blocked ? "Unblock" : "Block"}
            </button>
          )}
          {!channel && (
            <button
              type="button"
              className="button secondary"
              disabled={busy}
              onClick={() =>
                void act(async () => {
                  await api(`/chat/conversations/${conversation.id}/close`, { method: "POST" });
                  await onLeft("Closed. It’ll come back when someone writes in it.");
                })
              }
            >
              <X size={16} />
              Close
            </button>
          )}
          {conversation.canDelete && (
            <button
              type="button"
              className="button danger-outline"
              disabled={busy}
              onClick={() => {
                if (
                  !window.confirm(`Delete #${title} for everyone, with all its messages and files? This can’t be undone.`) ||
                  !window.confirm(`Are you sure? Nobody will be able to get back what was in #${title}.`)
                )
                  return;
                void act(async () => {
                  await api(`/chat/conversations/${conversation.id}`, { method: "DELETE" });
                  await onLeft(`#${title} is deleted.`);
                });
              }}
            >
              <Trash2 size={16} />
              Delete
            </button>
          )}
        </div>
      </div>
    </Sheet>
  );
}
