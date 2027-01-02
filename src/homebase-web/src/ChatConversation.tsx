import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import type { ClipboardEvent, DragEvent, KeyboardEvent, ReactNode, RefObject, SyntheticEvent } from "react";
import {
  ArrowLeft,
  Archive,
  Download,
  ExternalLink,
  FileText,
  FolderDown,
  Hash,
  LoaderCircle,
  Lock,
  MessageSquareReply,
  Paperclip,
  Pencil,
  SendHorizontal,
  Settings2,
  SmilePlus,
  Trash2,
  Users,
  Video,
  X,
} from "lucide-react";
import { chatCallPath } from "./callApi";
import { api, formatSize, SignedOutError } from "./api";
import {
  attachmentUrl,
  canReach,
  canWrite,
  conversationTitle,
  dayLabel,
  initialOf,
  isSameDay,
  peopleIn,
  personHue,
  timeLabel,
  uploadAttachment,
} from "./chatApi";
import type {
  ChatAttachment,
  ChatConversation,
  ChatGif,
  ChatGifSettings,
  ChatMessage,
  ChatMessages,
  ChatPerson,
  ChatUpload,
} from "./chatApi";
import { ChatText, keepChosen, mentionsAsNames, namesAsMentions } from "./chatText";
import type { Chosen } from "./chatText";
import { askingForEmoji, closedEmoji, emojiNamed, findEmoji, loadEmojiNames } from "./chatEmoji";
import type { FoundEmoji, NamedEmoji } from "./chatEmoji";
import { DirectBar, PersonName } from "./ChatDirect";
import GifPicker from "./ChatGifPicker";
import { chosenTone, EmojiPicker, Reactions } from "./ChatReactions";
import { lookUp } from "./giphy";
import { keepHere } from "./unsaved";
import type { Looked } from "./giphy";

/** Messages by the same person this close together are drawn as one, with their name once. */
const TOGETHER_MS = 5 * 60 * 1000;

/** How many pages of a hundred a conversation is read again through to catch up, before it's opened afresh. */
const MOST_PAGES = 10;

/** What's being written in each conversation, and who in it was chosen to mention, kept while somebody looks at another. */
const drafts = new Map<string, { text: string; chosen: Chosen[] }>();
keepHere(() => drafts.size > 0);

export function Avatar({ person, small = false }: { person: ChatPerson | undefined; small?: boolean }) {
  const name = person?.name ?? "?";
  return (
    <span className={`chat-avatar h${personHue(person?.id ?? name)}${small ? " small" : ""}`} aria-hidden="true">
      {initialOf(name)}
    </span>
  );
}

export function merge(current: ChatMessage[], incoming: ChatMessage[]): ChatMessage[] {
  const byId = new Map(current.map((message) => [message.id, message]));
  for (const message of incoming) byId.set(message.id, message);
  return [...byId.values()].sort((a, b) => a.id - b.id);
}

/** One that only says a call started, which is a line of its own, until somebody answers or reacts to it from an app where it isn't. */
const isCallLine = (message: ChatMessage) => message.call === true && !message.deleted && !message.replies && (message.reactions ?? []).length === 0;

interface Props {
  conversation: ChatConversation;
  me: ChatPerson;
  people: ReadonlyMap<string, ChatPerson>;
  /** Moves on whenever /changes says this conversation's messages changed. */
  revision: number;
  /** Whether it's on screen at all: on a narrow window, the list can be showing instead. */
  onScreen: boolean;
  onRead: (id: string, to: number) => void;
  onJoin: () => void;
  /** Accepts somebody's first message, or turns it down. */
  onAnswer: (accept: boolean) => Promise<void>;
  onDetails: () => void;
  onBack: () => void;
  onNotice: (text: string) => void;
  onSignedOut: () => void;
  /** What to search GIPHY with, or null while GIFs are off here. */
  gifs: ChatGifSettings | null;
  /** Whether there are calls here. */
  calls: boolean;
  /** The message whose thread is open beside the conversation, if one is. */
  openThread: number | null;
  onThread: (message: number) => void;
}

/** What to send: words and files, or a GIF on its own, and, for a reply, its thread. */
export interface Outgoing {
  body?: string;
  attachments?: string[];
  gif?: ChatGif;
  thread?: number;
  shown?: boolean;
}

/** Sends a message, and answers it as the host kept it. */
export function postMessage(conversation: string, outgoing: Outgoing): Promise<ChatMessage> {
  return api<ChatMessage>(`/chat/conversations/${conversation}/messages`, {
    method: "POST",
    body: JSON.stringify({ body: outgoing.body ?? "", attachments: outgoing.attachments ?? [], ...outgoing }),
  });
}

/** Reacts to a message, or takes the reaction back, and answers the message as it is now. */
export function reactTo(message: number, emoji: string, on: boolean): Promise<ChatMessage> {
  return api<ChatMessage>(`/chat/messages/${message}/reactions`, { method: "PUT", body: JSON.stringify({ emoji, on }) });
}

/** A message deleted, as it shows until it's read again. */
export const deletedAs = (message: ChatMessage): ChatMessage => ({
  ...message,
  body: "",
  deleted: true,
  attachments: [],
  reactions: [],
  gif: null,
});

/**
 * One conversation (docs/chat.md, The web app): oldest at the top and newest at the bottom, each
 * person's messages together, the day between days, and a line where the person had read to.
 */
export default function ChatConversationView({
  conversation,
  me,
  people,
  revision,
  onScreen,
  onRead,
  onJoin,
  onAnswer,
  onDetails,
  onBack,
  onNotice,
  onSignedOut,
  gifs,
  calls,
  openThread,
  onThread,
}: Props) {
  const id = conversation.id;
  const [messages, setMessages] = useState<ChatMessage[] | null>(null);
  const [named, setNamed] = useState<Record<string, ChatPerson>>({});
  const [more, setMore] = useState(false);
  // The first page has landed. A change that arrived before then is read once it has, rather than dropped.
  const [loaded, setLoaded] = useState(false);
  const [earlier, setEarlier] = useState(false);
  const [error, setError] = useState("");
  const [editing, setEditing] = useState<number | null>(null);
  const [visible, setVisible] = useState(!document.hidden);
  // Whether the newest message is in view, which is when it counts as read.
  const [atNewest, setAtNewest] = useState(true);
  // Where the person had read to when they opened it: the line stays there while they're here.
  const newFrom = useRef(conversation.readTo);
  const scroller = useRef<HTMLDivElement>(null);
  const atBottom = useRef(true);
  const firstShown = useRef(false);
  const keepPlace = useRef<number | null>(null);
  const composer = useRef<{ add: (files: File[]) => void } | null>(null);
  const shown = useRef<ChatMessage[] | null>(null);
  shown.current = messages;

  const failed = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    },
    [onSignedOut],
  );

  // Everybody who wrote or is mentioned, as the host says, with names from the list where it has them.
  const everybody = useMemo(() => {
    const all: Record<string, ChatPerson> = { ...named };
    for (const [key, person] of people) all[key] = person;
    return all;
  }, [named, people]);

  useEffect(() => {
    const seen = () => setVisible(!document.hidden);
    document.addEventListener("visibilitychange", seen);
    return () => document.removeEventListener("visibilitychange", seen);
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    api<ChatMessages>(`/chat/conversations/${id}/messages?limit=50`, { signal })
      .then((page) => {
        if (signal.aborted) return;
        // The page was asked for before it arrived. Anything that showed up meanwhile — a message just
        // sent, whose answer came first — stays. The page covers the ids it holds; what's outside those stays.
        setMessages((current) => {
          if (current == null) return page.messages;
          const first = page.messages[0]?.id ?? Number.POSITIVE_INFINITY;
          const last = page.messages.at(-1)?.id ?? 0;
          return merge(
            current.filter((message) => message.id < first || message.id > last),
            page.messages,
          );
        });
        setNamed((current) => ({ ...current, ...page.people }));
        setMore(page.more);
        setLoaded(true);
      })
      .catch((failure: unknown) => {
        if (!signal.aborted) failed(failure);
      });
    return () => controller.abort();
  }, [id, failed]);

  // Told something changed: everything shown is read again, from the oldest on, a hundred at a time until
  // it's caught up. That brings what's new however much there is, and what was edited or deleted anywhere
  // among what's shown. Further behind than that (away a long while, or a long way back through the
  // history), the newest are read afresh, as if it were opened again. A change that arrived before the
  // first page did waits for it, and is read then: otherwise it would be the one change nobody reads.
  useEffect(() => {
    if (revision === 0 || !loaded || shown.current === null) return;
    const controller = new AbortController();
    const { signal } = controller;
    const from = shown.current[0]?.id ?? 1;
    void (async () => {
      try {
        let after = from - 1;
        const read: ChatMessage[] = [];
        const people: Record<string, ChatPerson> = {};
        for (let pages = 0; pages < MOST_PAGES; pages++) {
          const page = await api<ChatMessages>(`/chat/conversations/${id}/messages?after=${after}&limit=100`, { signal });
          read.push(...page.messages);
          Object.assign(people, page.people);
          if (!page.more || page.messages.length === 0) {
            const last = read.at(-1)?.id ?? after;
            // Anything shown that wasn't in what was read again, earlier ones looked back for or one just
            // sent, stays.
            setMessages((current) =>
              merge(
                (current ?? []).filter((message) => message.id < from || message.id > last),
                read,
              ),
            );
            setNamed((current) => ({ ...current, ...people }));
            return;
          }
          after = page.messages.at(-1)!.id;
        }
        const latest = await api<ChatMessages>(`/chat/conversations/${id}/messages?limit=50`, { signal });
        atBottom.current = true;
        setMessages(latest.messages);
        setNamed((current) => ({ ...current, ...latest.people }));
        setMore(latest.more);
      } catch (failure) {
        if (!signal.aborted) failed(failure);
      }
    })();
    return () => controller.abort();
  }, [revision, id, failed, loaded]);

  /** Whether the newest message is in view, kept for when it's read and for staying there as more come. */
  const measure = useCallback(() => {
    const box = scroller.current;
    if (!box) return;
    const at = box.scrollHeight - box.scrollTop - box.clientHeight < 80;
    atBottom.current = at;
    setAtNewest(at);
  }, []);

  // Opened, it shows where they'd read to, or the newest; after that it stays at the newest while
  // they're there, and stays put while they read further up.
  // Not until it's on screen: hidden, as it is behind the list on a narrow window, it has no size to go by.
  useLayoutEffect(() => {
    const box = scroller.current;
    if (!box || messages === null) return;
    if (keepPlace.current !== null) {
      box.scrollTop += box.scrollHeight - keepPlace.current;
      keepPlace.current = null;
    } else if (!firstShown.current) {
      if (!onScreen) return;
      firstShown.current = true;
      const line = box.querySelector<HTMLElement>(".chat-new-line");
      if (line && typeof line.scrollIntoView === "function") line.scrollIntoView({ block: "center" });
      else box.scrollTop = box.scrollHeight;
    } else if (atBottom.current) box.scrollTop = box.scrollHeight;
    measure();
  }, [messages, onScreen, measure]);

  // A picture or video that arrives after the jump to the newest pushes it up: while the person is at
  // the newest, they stay there.
  const settle = useCallback(() => {
    const box = scroller.current;
    if (box && atBottom.current) box.scrollTop = box.scrollHeight;
    measure();
  }, [measure]);

  // Read as far as the newest message once it's in view: the conversation on screen, the page in sight,
  // and the person not scrolled up through what came before. Scrolling down to it reads it then.
  const last = messages?.at(-1)?.id ?? 0;
  useEffect(() => {
    if (!conversation.joined || !visible || !onScreen || !atNewest || last <= conversation.readTo) return;
    api(`/chat/conversations/${id}/read`, { method: "POST", body: JSON.stringify({ to: last }) })
      .then(() => onRead(id, last))
      .catch(() => {
        // Read again next time something changes; nothing is lost meanwhile.
      });
  }, [id, last, conversation.joined, conversation.readTo, visible, onScreen, atNewest, onRead]);

  async function showEarlier() {
    if (!messages || messages.length === 0) return;
    setEarlier(true);
    try {
      const page = await api<ChatMessages>(`/chat/conversations/${id}/messages?before=${messages[0].id}&limit=50`);
      keepPlace.current = scroller.current?.scrollHeight ?? null;
      setMessages((current) => merge(current ?? [], page.messages));
      setNamed((current) => ({ ...current, ...page.people }));
      setMore(page.more);
    } catch (failure) {
      failed(failure);
    } finally {
      setEarlier(false);
    }
  }

  async function send(outgoing: Outgoing): Promise<boolean> {
    setError("");
    try {
      const sent = await postMessage(id, outgoing);
      atBottom.current = true;
      setMessages((current) => merge(current ?? [], [sent]));
      onRead(id, sent.id);
      return true;
    } catch (failure) {
      failed(failure);
      return false;
    }
  }

  async function react(message: ChatMessage, emoji: string, on: boolean) {
    try {
      const reacted = await reactTo(message.id, emoji, on);
      setMessages((current) => merge(current ?? [], [reacted]));
    } catch (failure) {
      failed(failure);
    }
  }

  async function edit(message: ChatMessage, body: string) {
    try {
      const edited = await api<ChatMessage>(`/chat/messages/${message.id}`, { method: "PATCH", body: JSON.stringify({ body }) });
      setMessages((current) => merge(current ?? [], [edited]));
      setEditing(null);
    } catch (failure) {
      failed(failure);
    }
  }

  async function remove(message: ChatMessage) {
    if (!window.confirm("Delete this message and its attachments for everyone?")) return;
    try {
      await api(`/chat/messages/${message.id}`, { method: "DELETE" });
      setMessages((current) => (current ?? []).map((shown) => (shown.id === message.id ? deletedAs(shown) : shown)));
    } catch (failure) {
      failed(failure);
    }
  }

  async function save(attachment: ChatAttachment) {
    try {
      await api(`/chat/attachments/${attachment.id}/save`, { method: "POST", body: JSON.stringify({ folder: "" }) });
      onNotice(`Saved “${attachment.name}” in My files.`);
    } catch (failure) {
      failed(failure);
    }
  }

  const channel = conversation.kind === "channel";
  const title = conversationTitle(conversation, me.id, people);
  const writable = canWrite(conversation);
  const reachable = canReach(conversation);
  const withWhom = channel ? [] : conversation.people.filter((person) => person !== me.id);
  const other = withWhom.length === 1 ? people.get(withWhom[0]) : undefined;
  const onCall = conversation.call ?? 0;
  // Who can be mentioned: everybody in it.
  const candidates = useMemo(
    () => peopleIn(conversation, people).filter((person) => person.active && person.id !== me.id),
    [conversation, people, me.id],
  );
  const inIt = conversation.everyone ? peopleIn(conversation, people).length : conversation.people.length;
  // The line goes above the first message from somebody else the person hadn't seen when they came.
  const firstNew = messages?.findIndex((message) => message.id > newFrom.current && message.author !== me.id) ?? -1;

  function drop(event: DragEvent) {
    if (!writable || event.dataTransfer.files.length === 0) return;
    event.preventDefault();
    composer.current?.add([...event.dataTransfer.files]);
  }

  return (
    <section
      className="chat-conversation"
      aria-label={channel ? `#${title}` : title}
      onDragOver={(event) => {
        if (writable && event.dataTransfer.types.includes("Files")) event.preventDefault();
      }}
      onDrop={drop}
    >
      <header className="chat-head">
        <button type="button" className="icon-button chat-back" aria-label="All conversations" onClick={onBack}>
          <ArrowLeft size={20} />
        </button>
        <div className="chat-head-title">
          <h2>
            {channel &&
              (conversation.private ? <Lock size={17} aria-label="Private" /> : <Hash size={18} aria-hidden="true" />)}
            {other && <Avatar person={other} small />}
            <span>{title}</span>
            {other?.guest && <small className="chat-guest">Guest</small>}
          </h2>
          {conversation.topic && <p className="muted chat-topic">{conversation.topic}</p>}
        </div>
        <div className="chat-head-actions">
          {calls && reachable && (
            // In a tab of its own, so the conversation stays open beside the call.
            <a
              className={`button ${onCall > 0 ? "primary" : "secondary"} chat-call`} href={chatCallPath(id)} target="_blank" rel="noopener"
              aria-label={onCall > 0 ? `Join call, ${onCall.toLocaleString()} on it` : "Start a call"} title={onCall > 0 ? "Join call" : "Start a call"}
            >
              <Video size={18} />
              {onCall > 0 && <span>Join call · {onCall.toLocaleString()}</span>}
            </a>
          )}
          <button
            type="button"
            className="button secondary chat-people-button"
            onClick={onDetails}
            aria-label={`${inIt.toLocaleString()} ${inIt === 1 ? "person" : "people"} here`}
            title="Who’s here"
          >
            <Users size={16} />
            {inIt.toLocaleString()}
          </button>
          <button type="button" className="icon-button" aria-label="Details" title="Details" onClick={onDetails}>
            <Settings2 size={19} />
          </button>
        </div>
      </header>
      <div
        className="chat-messages"
        ref={scroller}
        onScroll={measure}
        role="log"
        aria-label="Messages"
        aria-busy={messages === null}
      >
        {more && (
          <button type="button" className="button secondary chat-earlier" onClick={() => void showEarlier()} disabled={earlier}>
            {earlier ? <LoaderCircle className="spin" size={16} /> : null}
            Show earlier messages
          </button>
        )}
        {messages === null ? (
          !error && (
            <div className="file-loading" role="status">
              <LoaderCircle className="spin" size={22} />
              Loading…
            </div>
          )
        ) : messages.length === 0 ? (
          <div className="chat-empty">
            <p>
              {channel
                ? conversation.everyone
                  ? "Everybody with Chat is here. Say hello."
                  : `This is the start of #${title}.`
                : `This is the start of your messages with ${title}.`}
            </p>
          </div>
        ) : (
          messages.map((message, index) => {
            const before = messages[index - 1];
            const newDay = !before || !isSameDay(before.createdAt, message.createdAt);
            const fresh = index === firstNew;
            const together =
              before !== undefined &&
              !newDay &&
              !fresh &&
              !before.deleted &&
              !before.call &&
              !message.shown &&
              before.author === message.author &&
              new Date(message.createdAt).getTime() - new Date(before.createdAt).getTime() < TOGETHER_MS;
            return (
              <div key={message.id}>
                {newDay && (
                  <div className="chat-day" role="separator">
                    <span>{dayLabel(message.createdAt)}</span>
                  </div>
                )}
                {fresh && (
                  <div className="chat-new-line" role="separator">
                    <span>New</span>
                  </div>
                )}
                {isCallLine(message) ? (
                  <p className="chat-call-line">
                    <Video size={18} aria-hidden="true" />
                    <span>
                      {everybody[message.author]?.name ?? "Somebody"} started a call ·{" "}
                      <time dateTime={message.createdAt} title={new Date(message.createdAt).toLocaleString()}>{timeLabel(message.createdAt)}</time>
                    </span>
                  </p>
                ) : (
                <Message
                  message={message}
                  author={everybody[message.author]}
                  people={everybody}
                  me={me.id}
                  together={together}
                  editing={editing === message.id}
                  canChange={message.author === me.id && conversation.joined && !conversation.archived}
                  canEdit={reachable || conversation.state === "waiting"}
                  onEdit={() => setEditing(message.id)}
                  onCancel={() => setEditing(null)}
                  onSave={(body) => void edit(message, body)}
                  onDelete={() => void remove(message)}
                  onSaveAttachment={me.guest ? undefined : (attachment) => void save(attachment)}
                  onShown={settle}
                  candidates={candidates}
                  canReact={reachable}
                  onReact={(emoji, on) => void react(message, emoji, on)}
                  gifs={gifs}
                  threadOpen={openThread === message.id}
                  onThread={() => onThread(message.thread ?? message.id)}
                />
                )}
              </div>
            );
          })
        )}
      </div>
      {error && (
        <p className="error-message chat-error" role="alert">
          {error}
        </p>
      )}
      {conversation.archived ? (
        <p className="chat-bar">
          <Archive size={17} aria-hidden="true" />
          This channel is archived, so it’s read-only.
        </p>
      ) : !conversation.joined ? (
        <div className="chat-bar">
          <span>You’re viewing #{title}.</span>
          <button type="button" className="button primary" onClick={onJoin}>
            Join #{title}
          </button>
        </div>
      ) : !writable ? (
        <DirectBar conversation={conversation} other={other} onAnswer={onAnswer} />
      ) : (
        <Composer
          key={id}
          draftKey={id}
          placeholder={channel ? `Message #${title}` : `Message ${title}`}
          candidates={candidates}
          handle={composer}
          gifs={gifs}
          onSend={send}
          onSignedOut={onSignedOut}
        />
      )}
    </section>
  );
}

/**
 * One message, in a conversation or a thread: who and when, unless it's with the one before; what it
 * says, attached or the GIF it is; its reactions; and, in the conversation, its thread. Pointing at it
 * shows what can be done with it.
 */
export function Message({
  message,
  author,
  people,
  me,
  together,
  editing,
  canChange,
  canEdit = true,
  onEdit,
  onCancel,
  onSave,
  onDelete,
  onSaveAttachment,
  onShown,
  candidates,
  canReact,
  onReact,
  gifs,
  threadOpen = false,
  onThread,
}: {
  message: ChatMessage;
  author: ChatPerson | undefined;
  people: Record<string, ChatPerson>;
  me: string;
  together: boolean;
  editing: boolean;
  canChange: boolean;
  /** Whether what it says can be changed, and not only deleted. */
  canEdit?: boolean;
  onEdit: () => void;
  onCancel: () => void;
  onSave: (body: string) => void;
  onDelete: () => void;
  /** Absent for a guest, who has no files of their own. */
  onSaveAttachment?: (attachment: ChatAttachment) => void;
  onShown: () => void;
  candidates: ChatPerson[];
  canReact: boolean;
  onReact: (emoji: string, on: boolean) => void;
  /** What to ask GIPHY with while GIFs are on here; off, a GIF already sent shows as its title and loads nothing. */
  gifs: ChatGifSettings | null;
  /** Whether this message's thread is the one open beside the conversation. */
  threadOpen?: boolean;
  /** Absent in a thread, where replies don't have threads of their own. */
  onThread?: () => void;
}) {
  const time = timeLabel(message.createdAt);
  const when = new Date(message.createdAt).toLocaleString();
  const picking = useRef<HTMLButtonElement>(null);
  const [reacting, setReacting] = useState(false);
  const replies = onThread ? message.replies : null;
  return (
    <article
      className={`chat-message${together ? " together" : ""}${message.author === me ? " mine" : ""}${threadOpen ? " threaded" : ""}${reacting ? " picking" : ""}`}
    >
      {together ? (
        <time className="chat-gutter-time" dateTime={message.createdAt} title={when}>
          {time}
        </time>
      ) : (
        <Avatar person={author} />
      )}
      <div className="chat-message-main">
        {!together && (
          <div className="chat-message-meta">
            <PersonName person={author} />
            {author?.guest && <span className="chat-guest">Guest</span>}
            {author && !author.active && !author.guest && <span className="muted chat-gone">no longer here</span>}
            <time className="muted" dateTime={message.createdAt} title={when}>
              {time}
            </time>
          </div>
        )}
        {message.shown && message.answers && onThread && (
          <button type="button" className="chat-answers" onClick={onThread}>
            <MessageSquareReply size={14} aria-hidden="true" />
            <span className="muted">Replied to a thread:</span>
            <span className="chat-answers-text">
              {message.answers.text ? (
                <ChatText body={message.answers.text} people={people} me={me} />
              ) : message.answers.attachments > 0 ? (
                "a file"
              ) : (
                "a deleted message"
              )}
            </span>
          </button>
        )}
        {message.deleted ? (
          <p className="muted chat-deleted">Message deleted</p>
        ) : editing ? (
          <EditBox message={message} people={people} candidates={candidates} onCancel={onCancel} onSave={onSave} />
        ) : (
          <>
            {message.body && (
              <div className="chat-body">
                <ChatText body={message.body} people={people} me={me} />
                {message.editedAt && <span className="muted chat-edited"> (edited)</span>}
              </div>
            )}
            {message.gif && <Gif gif={message.gif} settings={gifs} onShown={onShown} />}
            {message.attachments.length > 0 && (
              <div className="chat-attachments">
                {message.attachments.map((attachment) => (
                  <Attachment
                    key={attachment.id}
                    attachment={attachment}
                    onSave={onSaveAttachment && (() => onSaveAttachment(attachment))}
                    onShown={onShown}
                  />
                ))}
              </div>
            )}
            <Reactions reactions={message.reactions ?? []} me={me} people={people} canReact={canReact} onToggle={onReact} />
          </>
        )}
        {replies && (
          <button type="button" className={`chat-replies${replies.unread > 0 ? " unread" : ""}`} onClick={onThread}>
            <span className="chat-replies-people" aria-hidden="true">
              {replies.people.map((person) => (
                <Avatar key={person} person={people[person]} small />
              ))}
            </span>
            <strong>
              {replies.count.toLocaleString()} {replies.count === 1 ? "reply" : "replies"}
            </strong>
            {replies.unread > 0 && <span className="chat-replies-new">{replies.unread.toLocaleString()} new</span>}
            {replies.lastAt && (
              <span className="muted chat-replies-when">
                Last reply {isSameDay(replies.lastAt, new Date().toISOString()) ? timeLabel(replies.lastAt) : dayLabel(replies.lastAt)}
              </span>
            )}
          </button>
        )}
      </div>
      {!message.deleted && !editing && (canReact || onThread || canChange) && (
        <div className="chat-message-tools">
          {canReact && (
            <button
              ref={picking}
              type="button"
              className="icon-button"
              aria-label="React"
              title="React"
              onClick={() => setReacting(true)}
            >
              <SmilePlus size={16} />
            </button>
          )}
          {onThread && (canReact || replies) && (
            <button type="button" className="icon-button" aria-label="Reply in thread" title="Reply in thread" onClick={onThread}>
              <MessageSquareReply size={16} />
            </button>
          )}
          {canChange && canEdit && !message.gif && (
            <button type="button" className="icon-button" aria-label="Edit message" title="Edit" onClick={onEdit}>
              <Pencil size={16} />
            </button>
          )}
          {canChange && (
            <button type="button" className="icon-button" aria-label="Delete message" title="Delete" onClick={onDelete}>
              <Trash2 size={16} />
            </button>
          )}
        </div>
      )}
      {reacting && (
        <EmojiPicker
          anchor={picking}
          onClose={() => setReacting(false)}
          onChoose={(emoji) => {
            setReacting(false);
            const mine = (message.reactions ?? []).find((reaction) => reaction.emoji === emoji)?.people.includes(me) ?? false;
            onReact(emoji, !mine);
          }}
        />
      )}
    </article>
  );
}

/**
 * A GIF from GIPHY (docs/chat.md, GIFs), asked of GIPHY by its id and loaded from the address GIPHY
 * gives then, as GIPHY requires. Until then its place is kept at its size. With GIFs turned off here,
 * it's only its title and a link to it at GIPHY, and nothing is loaded from GIPHY; one GIPHY no longer
 * has says so.
 */
function Gif({ gif, settings, onShown }: { gif: ChatGif; settings: ChatGifSettings | null; onShown: () => void }) {
  const [looked, setLooked] = useState<{ id: string; looked: Looked } | null>(null);
  const key = settings?.key ?? null;
  useEffect(() => {
    if (key === null) return;
    let current = true;
    void lookUp(gif.id, key).then((found) => current && setLooked({ id: gif.id, looked: found }));
    return () => {
      current = false;
    };
  }, [gif.id, key]);
  const title = gif.title ?? "GIF";
  const now = looked?.id === gif.id ? looked.looked : null;
  const link = (said: string) => (
    <p className="chat-gif-off">
      <a href={`https://giphy.com/gifs/${encodeURIComponent(gif.id)}`} target="_blank" rel="noopener noreferrer">
        {said}
      </a>
    </p>
  );
  if (key === null || (now !== null && "failed" in now)) return link(`GIF: ${title}`);
  if (now !== null && "gone" in now) return <p className="muted chat-gif-off">{title}: no longer on GIPHY</p>;
  // As tall as GIPHY made it, up to a size that suits a conversation, and as wide as that makes it.
  const height = Math.min(gif.height, 200);
  const width = Math.round((gif.width * height) / gif.height);
  return (
    <figure className="chat-gif">
      {now !== null && "picture" in now ? (
        <img src={now.picture.url} alt={title} width={width} height={height} referrerPolicy="no-referrer" onLoad={onShown} />
      ) : (
        <div className="chat-gif-waiting" style={{ width, height }} role="img" aria-label={title} />
      )}
      <figcaption className="muted">
        GIPHY{gif.user ? ` · ${gif.user}` : ""}
      </figcaption>
    </figure>
  );
}

function Attachment({
  attachment,
  onSave,
  onShown,
}: {
  attachment: ChatAttachment;
  /** Absent for a guest, who has no files of their own to save it to. */
  onSave?: () => void;
  onShown: () => void;
}) {
  const shown = attachmentUrl(attachment.id);
  if (attachment.kind === "image")
    return (
      <figure className="chat-picture">
        <a href={shown} target="_blank" rel="noopener noreferrer" aria-label={`Open ${attachment.name}`}>
          <img src={shown} alt={attachment.name} loading="lazy" onLoad={onShown} />
        </a>
        <figcaption>
          <span className="muted">{attachment.name}</span>
          <a className="icon-button" href={attachmentUrl(attachment.id, true)} aria-label={`Download ${attachment.name}`} title="Download">
            <Download size={15} />
          </a>
          {onSave && (
            <button type="button" className="icon-button" aria-label={`Save ${attachment.name} to My files`} title="Save to My files" onClick={onSave}>
              <FolderDown size={15} />
            </button>
          )}
        </figcaption>
      </figure>
    );
  if (attachment.kind === "video" || attachment.kind === "audio") {
    const Player = attachment.kind;
    return (
      <figure className={`chat-player ${attachment.kind}`}>
        <Player controls preload="metadata" src={shown} aria-label={attachment.name} onLoadedMetadata={onShown} />
        <figcaption>
          <span className="muted">{attachment.name}</span>
          <a className="icon-button" href={attachmentUrl(attachment.id, true)} aria-label={`Download ${attachment.name}`} title="Download">
            <Download size={15} />
          </a>
          {onSave && (
            <button type="button" className="icon-button" aria-label={`Save ${attachment.name} to My files`} title="Save to My files" onClick={onSave}>
              <FolderDown size={15} />
            </button>
          )}
        </figcaption>
      </figure>
    );
  }
  return (
    <div className="chat-file">
      <FileText size={22} aria-hidden="true" />
      <span className="chat-file-name">
        <strong>{attachment.name}</strong>
        <span className="muted">{formatSize(attachment.size)}</span>
      </span>
      {attachment.kind && (
        <a className="icon-button" href={shown} target="_blank" rel="noopener noreferrer" aria-label={`Open ${attachment.name}`} title="Open">
          <ExternalLink size={16} />
        </a>
      )}
      <a className="icon-button" href={attachmentUrl(attachment.id, true)} aria-label={`Download ${attachment.name}`} title="Download">
        <Download size={16} />
      </a>
      {onSave && (
        <button type="button" className="icon-button" aria-label={`Save ${attachment.name} to My files`} title="Save to My files" onClick={onSave}>
          <FolderDown size={16} />
        </button>
      )}
    </div>
  );
}

function EditBox({
  message,
  people,
  candidates,
  onCancel,
  onSave,
}: {
  message: ChatMessage;
  people: Record<string, ChatPerson>;
  candidates: ChatPerson[];
  onCancel: () => void;
  onSave: (body: string) => void;
}) {
  const start = useMemo(() => mentionsAsNames(message.body, people), [message.body, people]);
  const [text, setText] = useState(start.text);
  const chosen = useRef(start.chosen);
  const field = useRef<HTMLTextAreaElement>(null);
  const picker = useSuggestions(field, text, setText, candidates, chosen);
  useEffect(() => {
    const element = field.current;
    if (!element) return;
    element.focus();
    element.setSelectionRange(element.value.length, element.value.length);
  }, []);
  return (
    <div className="chat-edit">
      <div className="chat-field">
        {picker.list}
        <textarea
          ref={field}
          className="chat-textarea"
          aria-label="Edit message"
          value={text}
          rows={Math.min(8, text.split("\n").length)}
          onFocus={picker.ready}
          onSelect={picker.selectionChanged}
          onChange={(event) => picker.changed(event.target.value)}
          onKeyDown={(event) => {
            if (picker.key(event)) return;
            if (event.key === "Escape") onCancel();
            else if (event.key === "Enter" && !event.shiftKey && !event.nativeEvent.isComposing) {
              event.preventDefault();
              onSave(namesAsMentions(text, chosen.current).trim());
            }
          }}
        />
      </div>
      <div className="chat-edit-actions">
        <button type="button" className="button secondary" onClick={onCancel}>
          Cancel
        </button>
        <button type="button" className="button primary" onClick={() => onSave(namesAsMentions(text, chosen.current).trim())}>
          Save
        </button>
      </div>
    </div>
  );
}

interface Waiting {
  key: number;
  name: string;
  upload: ChatUpload | null;
  problem: string | null;
  controller: AbortController;
}

let nextKey = 1;

export function Composer({
  draftKey,
  placeholder,
  candidates,
  handle,
  gifs,
  below,
  onSend,
  onSignedOut,
}: {
  draftKey: string;
  placeholder: string;
  candidates: ChatPerson[];
  handle: RefObject<{ add: (files: File[]) => void } | null>;
  /** What to search GIPHY with, or null while GIFs are off. */
  gifs: ChatGifSettings | null;
  /** Anything to show under where it's written, such as sending a reply to the conversation too. */
  below?: ReactNode;
  onSend: (outgoing: Outgoing) => Promise<boolean>;
  onSignedOut: () => void;
}) {
  const [text, setText] = useState(() => drafts.get(draftKey)?.text ?? "");
  const [waiting, setWaiting] = useState<Waiting[]>([]);
  const [sending, setSending] = useState(false);
  const chosen = useRef(drafts.get(draftKey)?.chosen ?? []);
  const field = useRef<HTMLTextAreaElement>(null);
  const chooser = useRef<HTMLInputElement>(null);
  const gifButton = useRef<HTMLButtonElement>(null);
  const [choosingGif, setChoosingGif] = useState(false);
  const typed = useRef(text);
  typed.current = text;
  const picker = useSuggestions(field, text, setText, candidates, chosen);

  useEffect(() => {
    if (text) drafts.set(draftKey, { text, chosen: chosen.current });
    else drafts.delete(draftKey);
  }, [draftKey, text]);

  const add = useCallback(
    (files: File[]) => {
      for (const file of files) {
        const entry: Waiting = {
          key: nextKey++,
          name: file.name || "Picture.png",
          upload: null,
          problem: null,
          controller: new AbortController(),
        };
        setWaiting((current) => [...current, entry]);
        uploadAttachment(file, entry.name, entry.controller.signal)
          .then((upload) =>
            setWaiting((current) => current.map((item) => (item.key === entry.key ? { ...item, upload } : item))),
          )
          .catch((failure: unknown) => {
            if (entry.controller.signal.aborted) return;
            if (failure instanceof SignedOutError) return onSignedOut();
            const problem = failure instanceof Error ? failure.message : `Couldn’t attach “${entry.name}”.`;
            setWaiting((current) => current.map((item) => (item.key === entry.key ? { ...item, problem } : item)));
          });
      }
    },
    [onSignedOut],
  );

  useEffect(() => {
    handle.current = { add };
    return () => {
      handle.current = null;
    };
  }, [handle, add]);

  const uploading = waiting.some((item) => item.upload === null && item.problem === null);
  const ready = waiting.filter((item) => item.upload !== null);
  const empty = text.trim() === "" && ready.length === 0;

  async function send() {
    if (sending || uploading || empty) return;
    setSending(true);
    const sentText = text;
    const sentFiles = new Set(ready.map((item) => item.key));
    const sent = await onSend({
      body: namesAsMentions(sentText, chosen.current).trim(),
      attachments: ready.map((item) => item.upload!.id),
    });
    setSending(false);
    if (!sent) return;
    // Only what was sent goes: anything typed or attached while it was on its way stays, to send next.
    const now = typed.current;
    const left = now === sentText ? "" : now.startsWith(sentText) ? now.slice(sentText.length).trimStart() : now;
    // Who was chosen in what's left keeps their place in it; those in what was sent are done with.
    const gone = now.length - left.length;
    chosen.current = chosen.current.flatMap((one) => (one.at >= gone ? [{ ...one, at: one.at - gone }] : []));
    setText(left);
    setWaiting((current) => current.filter((item) => !sentFiles.has(item.key)));
    field.current?.focus();
  }

  function paste(event: ClipboardEvent) {
    const files = [...event.clipboardData.files];
    if (files.length === 0) return;
    event.preventDefault();
    add(files);
  }

  return (
    <div className="chat-compose">
      {waiting.length > 0 && (
        <ul className="chat-waiting" aria-label="Attached">
          {waiting.map((item) => (
            <li key={item.key} className={item.problem ? "problem" : undefined}>
              {item.upload === null && item.problem === null ? (
                <LoaderCircle className="spin" size={15} aria-label="Uploading" />
              ) : (
                <FileText size={15} aria-hidden="true" />
              )}
              <span className="chat-waiting-name">{item.name}</span>
              {item.problem && <span className="chat-waiting-problem">{item.problem}</span>}
              <button
                type="button"
                className="icon-button"
                aria-label={`Take ${item.name} off`}
                onClick={() => {
                  item.controller.abort();
                  setWaiting((current) => current.filter((other) => other.key !== item.key));
                }}
              >
                <X size={14} />
              </button>
            </li>
          ))}
        </ul>
      )}
      <div className="chat-field">
        {picker.list}
        <button
          type="button"
          className="icon-button chat-attach"
          aria-label="Attach files"
          title="Attach files"
          onClick={() => chooser.current?.click()}
        >
          <Paperclip size={19} />
        </button>
        <input
          ref={chooser}
          type="file"
          multiple
          hidden
          aria-hidden="true"
          tabIndex={-1}
          onChange={(event) => {
            add([...(event.target.files ?? [])]);
            event.target.value = "";
          }}
        />
        {gifs && (
          <button
            ref={gifButton}
            type="button"
            className="icon-button chat-gif-button"
            aria-label="Send a GIF"
            title="Send a GIF"
            onClick={() => setChoosingGif((open) => !open)}
          >
            GIF
          </button>
        )}
        <textarea
          ref={field}
          className="chat-textarea"
          aria-label={placeholder}
          placeholder={placeholder}
          value={text}
          rows={Math.min(8, Math.max(1, text.split("\n").length))}
          onFocus={picker.ready}
          onSelect={picker.selectionChanged}
          onChange={(event) => picker.changed(event.target.value)}
          onPaste={paste}
          onKeyDown={(event) => {
            if (picker.key(event)) return;
            if (event.key === "Enter" && !event.shiftKey && !event.nativeEvent.isComposing) {
              event.preventDefault();
              void send();
            }
          }}
        />
        <button
          type="button"
          className="icon-button chat-send"
          aria-label="Send"
          title={uploading ? "Waiting for attachments to finish" : "Send"}
          disabled={sending || uploading || empty}
          onClick={() => void send()}
        >
          <SendHorizontal size={19} />
        </button>
      </div>
      {below}
      {choosingGif && gifs && (
        <GifPicker
          anchor={gifButton}
          settings={gifs}
          onClose={() => setChoosingGif(false)}
          onChoose={(gif) => {
            setChoosingGif(false);
            void onSend({ gif }).then(() => field.current?.focus());
          }}
        />
      )}
    </div>
  );
}

/**
 * Suggestions as somebody types. For @ and the start of a name, the people in the conversation whose
 * names start that way, or have a word that does: choosing one puts @Name in what's written, and
 * remembers who it is and where, so just that @Name is sent as a mention of them. Whatever's typed
 * after keeps those places up to date. For : and the start of an emoji's name, the emoji called that,
 * and a name typed out with a colon at each end becomes its emoji without choosing.
 */
function useSuggestions(
  field: RefObject<HTMLTextAreaElement | null>,
  text: string,
  setText: (text: string) => void,
  candidates: ChatPerson[],
  chosen: RefObject<Chosen[]>,
) {
  const [asked, setAsked] = useState<{ for: "people" | "emoji"; query: string; start: number; end: number } | null>(null);
  const [highlighted, setHighlighted] = useState(0);
  const [emoji, setEmoji] = useState<NamedEmoji[] | null>(null);
  const caretTo = useRef<number | null>(null);

  const matches = useMemo((): (ChatPerson | FoundEmoji)[] => {
    if (asked === null) return [];
    if (asked.for === "emoji") return emoji ? findEmoji(emoji, asked.query, chosenTone()) : [];
    const query = asked.query.toLocaleLowerCase();
    return candidates
      .filter((person) => {
        const name = person.name.toLocaleLowerCase();
        return name.startsWith(query) || name.split(/\s+/).some((word) => word.startsWith(query));
      })
      .slice(0, 6);
  }, [asked, candidates, emoji]);

  /** Emoji's names are on their way from when somebody goes to write, to be there by the time one's typed. */
  function ready() {
    // Without them, a name stays as it was typed.
    if (emoji === null) loadEmojiNames().then(setEmoji, () => {});
  }

  function changed(value: string) {
    const now = keepChosen(chosen.current, text, value);
    const caret = field.current?.selectionStart ?? value.length;
    const before = value.slice(0, caret);
    const closed = emoji && value.length > text.length ? closedEmoji(before) : null;
    const named = closed && emojiNamed(emoji!, closed.name, chosenTone());
    if (closed && named) return put(value, now, closed.start, caret, named);
    chosen.current = now;
    setText(value);
    const person = /(?:^|\s)@([^\s@]{0,30})$/.exec(before);
    const asking = person ? null : askingForEmoji(before);
    if (person) setAsked({ for: "people", query: person[1], start: caret - person[1].length - 1, end: caret });
    else if (asking) setAsked({ for: "emoji", ...asking, end: caret });
    else return setAsked(null);
    setHighlighted(0);
  }

  /** Puts something in place of what was typed to ask for it, in `value`, with the caret after it. */
  function put(value: string, people: Chosen[], start: number, end: number, inserted: string, person?: ChatPerson) {
    const moved = inserted.length - (end - start);
    chosen.current = [
      ...people.flatMap((one) =>
        one.at + 1 + one.name.length <= start ? [one] : one.at >= end ? [{ ...one, at: one.at + moved }] : [],
      ),
      ...(person ? [{ at: start, name: person.name, id: person.id }] : []),
    ];
    setText(value.slice(0, start) + inserted + value.slice(end));
    setAsked(null);
    caretTo.current = start + inserted.length;
  }

  // The caret goes on after what was put in as soon as it's drawn, before anything else can be typed.
  useLayoutEffect(() => {
    const at = caretTo.current;
    if (at === null) return;
    caretTo.current = null;
    field.current?.focus();
    field.current?.setSelectionRange(at, at);
  }, [field, text]);

  function selectionChanged(event: SyntheticEvent<HTMLTextAreaElement>) {
    const { selectionStart, selectionEnd } = event.currentTarget;
    setAsked((current) => (current?.end === selectionStart && selectionStart === selectionEnd ? current : null));
  }

  function isCurrent(end: number) {
    const input = field.current;
    return input?.value === text && input.selectionStart === end && input.selectionEnd === end;
  }

  function choose(match: ChatPerson | FoundEmoji) {
    if (asked === null || !isCurrent(asked.end)) return setAsked(null);
    if ("emoji" in match) put(text, chosen.current, asked.start, asked.end, `${match.emoji} `);
    else put(text, chosen.current, asked.start, asked.end, `@${match.name} `, match);
  }

  /** Arrow keys, Return and Tab choose among suggestions while they're showing; Escape puts them away. */
  function key(event: KeyboardEvent<HTMLTextAreaElement>): boolean {
    if (asked === null || matches.length === 0) return false;
    if (!isCurrent(asked.end)) {
      setAsked(null);
      return false;
    }
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      setHighlighted((at) => (at + (event.key === "ArrowDown" ? 1 : matches.length - 1)) % matches.length);
      return true;
    }
    if (event.key === "Enter" || event.key === "Tab") {
      event.preventDefault();
      choose(matches[Math.min(highlighted, matches.length - 1)]);
      return true;
    }
    if (event.key === "Escape") {
      event.preventDefault();
      setAsked(null);
      return true;
    }
    return false;
  }

  const list =
    asked !== null && matches.length > 0 ? (
      <ul className="chat-mentions" role="listbox" aria-label={asked.for === "people" ? "People to mention" : "Emoji"}>
        {matches.map((match, index) => (
          <li
            key={"emoji" in match ? match.emoji : match.id}
            role="option"
            aria-selected={index === highlighted}
            className={index === highlighted ? "chosen" : undefined}
            onMouseDown={(event) => {
              event.preventDefault();
              choose(match);
            }}
          >
            {"emoji" in match ? (
              <>
                <span className="chat-suggested-emoji">{match.emoji}</span>:{match.name}:
              </>
            ) : (
              <>
                <Avatar person={match} small />
                {match.name}
              </>
            )}
          </li>
        ))}
      </ul>
    ) : null;

  return { list, ready, changed, selectionChanged, key };
}
