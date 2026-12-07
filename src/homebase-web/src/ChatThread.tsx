import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { ArrowLeft, Bell, BellOff, LoaderCircle, X } from "lucide-react";
import { api, SignedOutError } from "./api";
import { conversationTitle } from "./chatApi";
import type { ChatConversation, ChatGifSettings, ChatMessage, ChatPerson, ChatThread } from "./chatApi";
import { Composer, deletedAs, merge, Message, postMessage, reactTo } from "./ChatConversation";
import type { Outgoing } from "./ChatConversation";

/**
 * How many pages of a hundred replies a thread is read through when it's opened. Past that, the rest
 * come when asked for, and once shown are read again with the rest whenever the thread changes.
 */
const MOST_PAGES = 10;
const PAGE = 100;

interface Props {
  conversation: ChatConversation;
  /** The message the thread replies to. */
  parent: number;
  me: ChatPerson;
  people: ReadonlyMap<string, ChatPerson>;
  /** Moves on whenever /changes says the conversation, or a thread the person follows, changed. */
  revision: number;
  gifs: ChatGifSettings | null;
  onClose: () => void;
  onNotice: (text: string) => void;
  onSignedOut: () => void;
}

/**
 * A thread, beside the conversation it's in (docs/chat.md, Threads; the web app's layout A): the
 * message, its replies oldest first, and a place to reply, with a tick to send the reply to the
 * conversation too. Following it, or not, is here as well.
 */
export default function ChatThreadView({ conversation, parent, me, people, revision, gifs, onClose, onNotice, onSignedOut }: Props) {
  const [thread, setThread] = useState<ChatThread | null>(null);
  const [replies, setReplies] = useState<ChatMessage[]>([]);
  const [named, setNamed] = useState<Record<string, ChatPerson>>({});
  const [error, setError] = useState("");
  const [editing, setEditing] = useState<number | null>(null);
  const [alsoShown, setAlsoShown] = useState(false);
  const [visible, setVisible] = useState(!document.hidden);
  // Whether there are later replies than those shown, past what's read when it's opened.
  const [more, setMore] = useState(false);
  const [later, setLater] = useState(false);
  // Whether the newest reply is in view, which is when it counts as read.
  const [atNewest, setAtNewest] = useState(true);
  const scroller = useRef<HTMLDivElement>(null);
  const atBottom = useRef(true);
  // The newest reply shown: reading the thread again goes at least that far, so nothing shown drops away.
  const shownTo = useRef(0);
  // Where the person had read to when they opened it, for somebody following it: the line stays there
  // while they're here, and it opens there.
  const newFrom = useRef<number | null>(null);
  const placed = useRef(false);
  const composer = useRef<{ add: (files: File[]) => void } | null>(null);
  const readTo = useRef(0);

  const failed = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    },
    [onSignedOut],
  );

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

  // The thread, read again from the start whenever something in it may have changed, a hundred replies
  // at a time: as far as MOST_PAGES go, or as far as what's shown already, whichever is further.
  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    void (async () => {
      try {
        // From the start: without it, a thread answers its newest replies.
        let after = 0;
        let first: ChatThread | null = null;
        let further = false;
        const all: ChatMessage[] = [];
        const people: Record<string, ChatPerson> = {};
        for (let pages = 0; ; pages++) {
          const page: ChatThread = await api<ChatThread>(
            `/chat/messages/${parent}/thread?limit=${PAGE}&after=${after}`,
            { signal },
          );
          first ??= page;
          all.push(...page.replies);
          Object.assign(people, page.people);
          further = page.more && page.replies.length > 0;
          if (!further) break;
          after = page.replies.at(-1)!.id;
          if (pages + 1 >= MOST_PAGES && after >= shownTo.current) break;
        }
        if (signal.aborted || first === null) return;
        newFrom.current ??= first.following ? first.readTo : Number.POSITIVE_INFINITY;
        setThread(first);
        readTo.current = Math.max(readTo.current, first.readTo);
        shownTo.current = Math.max(shownTo.current, all.at(-1)?.id ?? 0);
        // Anything that landed while this was reading — a reply just sent, whose answer came first —
        // sits past the ids this read holds, and stays. What's inside those ids is what the host said.
        setReplies((current) => {
          const firstId = all[0]?.id ?? Number.POSITIVE_INFINITY;
          const lastId = all.at(-1)?.id ?? 0;
          return merge(
            current.filter((message) => message.id < firstId || message.id > lastId),
            all,
          );
        });
        setMore(further);
        setNamed((current) => ({ ...current, ...people }));
        setError("");
      } catch (failure) {
        if (!signal.aborted) failed(failure);
      }
    })();
    return () => controller.abort();
  }, [parent, revision, failed]);

  async function showLater() {
    const after = replies.at(-1)?.id;
    if (after === undefined) return;
    setLater(true);
    try {
      const page = await api<ChatThread>(`/chat/messages/${parent}/thread?limit=${PAGE}&after=${after}`);
      shownTo.current = Math.max(shownTo.current, page.replies.at(-1)?.id ?? 0);
      setReplies((current) => merge(current, page.replies));
      setNamed((current) => ({ ...current, ...page.people }));
      setMore(page.more);
    } catch (failure) {
      failed(failure);
    } finally {
      setLater(false);
    }
  }

  // Opened, it shows the first reply the person hadn't seen, or the newest; after that it stays at the
  // newest while they're there, and stays put while they read further up.
  useLayoutEffect(() => {
    const box = scroller.current;
    if (!box || thread === null) return;
    if (!placed.current) {
      placed.current = true;
      const line = box.querySelector<HTMLElement>(".chat-new-line");
      if (line && typeof line.scrollIntoView === "function") {
        line.scrollIntoView({ block: "center" });
        return;
      }
    }
    if (atBottom.current) box.scrollTop = box.scrollHeight;
  }, [replies, thread]);

  const measure = useCallback(() => {
    const box = scroller.current;
    if (!box) return;
    const at = box.scrollHeight - box.scrollTop - box.clientHeight < 80;
    atBottom.current = at;
    setAtNewest(at);
  }, []);

  // Measured again as replies come and go, not only as the person scrolls: a thread too short to scroll
  // has its newest reply in view.
  useLayoutEffect(() => measure(), [replies, thread, measure]);

  // Read as far as the newest reply once it's in view, for somebody who follows the thread: the page in
  // sight, the person not scrolled up through earlier replies, and no later replies still to be shown.
  const last = replies.at(-1)?.id ?? 0;
  const following = thread?.following ?? false;
  useEffect(() => {
    if (!following || !visible || !atNewest || more || last <= readTo.current) return;
    const marking = last;
    const previous = readTo.current;
    readTo.current = marking;
    api(`/chat/messages/${parent}/read`, { method: "POST", body: JSON.stringify({ to: marking }) }).catch(() => {
      // It didn't land. Put the place back so the next change tries again, unless a newer mark
      // has already moved it on.
      if (readTo.current === marking) readTo.current = previous;
    });
  }, [following, visible, atNewest, more, last, parent]);

  const channel = conversation.kind === "channel";
  const title = conversationTitle(conversation, me.id, people);
  // How many replies there are, as the host counts them (deleted ones aren't), or what's shown here if
  // that's more, as it is for a moment after one's sent; and while later replies are still to be
  // shown, how many of them are.
  const shownReplies = replies.filter((reply) => !reply.deleted).length;
  const allReplies = Math.max(thread?.message.replies?.count ?? 0, more ? 0 : shownReplies);
  const repliesSaid =
    allReplies === 0
      ? "No replies yet"
      : more
        ? `Showing ${shownReplies.toLocaleString()} of ${allReplies.toLocaleString()} replies`
        : `${allReplies.toLocaleString()} ${allReplies === 1 ? "reply" : "replies"}`;
  // The line goes above the first reply from somebody else the person hadn't seen when they opened it.
  const firstNew = replies.findIndex((reply) => reply.id > (newFrom.current ?? Number.POSITIVE_INFINITY) && reply.author !== me.id);
  const writable = conversation.joined && !conversation.archived;
  const candidates = useMemo(() => {
    const ids = conversation.everyone ? [...people.keys()] : conversation.people;
    return ids
      .map((person) => people.get(person))
      .filter((person): person is ChatPerson => person !== undefined && person.active && person.id !== me.id);
  }, [conversation.everyone, conversation.people, people, me.id]);

  function replaced(message: ChatMessage) {
    if (thread && message.id === thread.message.id) setThread({ ...thread, message });
    else setReplies((current) => merge(current, [message]));
  }

  async function send(outgoing: Outgoing): Promise<boolean> {
    setError("");
    try {
      const sent = await postMessage(conversation.id, { ...outgoing, thread: parent, shown: alsoShown });
      atBottom.current = true;
      readTo.current = Math.max(readTo.current, sent.id);
      shownTo.current = Math.max(shownTo.current, sent.id);
      setReplies((current) => merge(current, [sent]));
      // Replying follows the thread.
      setThread((current) => current && { ...current, following: true });
      setAlsoShown(false);
      return true;
    } catch (failure) {
      failed(failure);
      return false;
    }
  }

  async function react(message: ChatMessage, emoji: string, on: boolean) {
    try {
      replaced(await reactTo(message.id, emoji, on));
    } catch (failure) {
      failed(failure);
    }
  }

  async function edit(message: ChatMessage, body: string) {
    try {
      replaced(await api<ChatMessage>(`/chat/messages/${message.id}`, { method: "PATCH", body: JSON.stringify({ body }) }));
      setEditing(null);
    } catch (failure) {
      failed(failure);
    }
  }

  async function remove(message: ChatMessage) {
    if (!window.confirm("Delete this message and its attachments for everyone?")) return;
    try {
      await api(`/chat/messages/${message.id}`, { method: "DELETE" });
      replaced(deletedAs(message));
    } catch (failure) {
      failed(failure);
    }
  }

  async function follow(on: boolean) {
    try {
      await api(`/chat/messages/${parent}/follow`, { method: "PUT", body: JSON.stringify({ on }) });
      setThread((current) => current && { ...current, following: on });
      onNotice(on ? "You’ll hear about new replies here." : "You won’t hear about this thread unless someone mentions you.");
    } catch (failure) {
      failed(failure);
    }
  }

  async function save(attachment: { id: string; name: string }) {
    try {
      await api(`/chat/attachments/${attachment.id}/save`, { method: "POST", body: JSON.stringify({ folder: "" }) });
      onNotice(`Saved “${attachment.name}” in My files.`);
    } catch (failure) {
      failed(failure);
    }
  }

  const row = (message: ChatMessage, together: boolean) => (
    <Message
      key={message.id}
      message={message}
      author={everybody[message.author]}
      people={everybody}
      me={me.id}
      together={together}
      editing={editing === message.id}
      canChange={message.author === me.id && writable}
      onEdit={() => setEditing(message.id)}
      onCancel={() => setEditing(null)}
      onSave={(body) => void edit(message, body)}
      onDelete={() => void remove(message)}
      onSaveAttachment={me.guest ? undefined : (attachment) => void save(attachment)}
      onShown={() => {
        const box = scroller.current;
        if (box && atBottom.current) box.scrollTop = box.scrollHeight;
      }}
      candidates={candidates}
      canReact={writable}
      onReact={(emoji, on) => void react(message, emoji, on)}
      gifs={gifs}
    />
  );

  return (
    <section className="chat-thread" aria-label={`Thread in ${channel ? `#${title}` : title}`}>
      <header className="chat-head">
        <button type="button" className="icon-button chat-back" aria-label={`Back to ${channel ? `#${title}` : title}`} onClick={onClose}>
          <ArrowLeft size={20} />
        </button>
        <div className="chat-head-title">
          <h2>
            <span>Thread</span>
          </h2>
          <p className="muted chat-topic">{channel ? `#${title}` : title}</p>
        </div>
        <div className="chat-head-actions">
          {thread && conversation.joined && (
            <button
              type="button"
              className="icon-button"
              aria-pressed={following}
              aria-label={following ? "Stop following this thread" : "Follow this thread"}
              title={following ? "Following: you’ll hear about new replies" : "Follow: hear about new replies"}
              onClick={() => void follow(!following)}
            >
              {following ? <Bell size={18} /> : <BellOff size={18} />}
            </button>
          )}
          <button type="button" className="icon-button chat-thread-close" aria-label="Close the thread" title="Close" onClick={onClose}>
            <X size={19} />
          </button>
        </div>
      </header>
      <div className="chat-messages" ref={scroller} onScroll={measure} role="log" aria-label="Replies" aria-busy={thread === null}>
        {thread === null ? (
          !error && (
            <div className="file-loading" role="status">
              <LoaderCircle className="spin" size={22} />
              Loading…
            </div>
          )
        ) : (
          <>
            {row(thread.message, false)}
            <div className="chat-day chat-thread-count" role="separator">
              <span>{repliesSaid}</span>
            </div>
            {replies.map((reply, index) => {
              const before = replies[index - 1];
              const fresh = index === firstNew;
              const together =
                before !== undefined &&
                !fresh &&
                !before.deleted &&
                before.author === reply.author &&
                new Date(reply.createdAt).getTime() - new Date(before.createdAt).getTime() < 5 * 60 * 1000;
              return (
                <div key={reply.id}>
                  {fresh && (
                    <div className="chat-new-line" role="separator">
                      <span>New</span>
                    </div>
                  )}
                  {row(reply, together)}
                </div>
              );
            })}
            {more && (
              <button type="button" className="button secondary chat-earlier" onClick={() => void showLater()} disabled={later}>
                {later ? <LoaderCircle className="spin" size={16} /> : null}
                Show later replies
              </button>
            )}
          </>
        )}
      </div>
      {error && (
        <p className="error-message chat-error" role="alert">
          {error}
        </p>
      )}
      {writable && thread !== null && (
        <Composer
          key={parent}
          draftKey={`${conversation.id}/${parent}`}
          placeholder="Reply…"
          candidates={candidates}
          handle={composer}
          gifs={gifs}
          onSend={send}
          onSignedOut={onSignedOut}
          below={
            <label className="chat-also">
              <input type="checkbox" checked={alsoShown} onChange={(event) => setAlsoShown(event.target.checked)} />
              Also send to {channel ? `#${title}` : "the conversation"}
            </label>
          }
        />
      )}
    </section>
  );
}
