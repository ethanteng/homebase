import { useCallback, useEffect, useMemo, useState } from "react";
import { ArrowLeft, LoaderCircle, MessagesSquare } from "lucide-react";
import { api, SignedOutError } from "./api";
import { conversationTitle, dayLabel, isSameDay, timeLabel } from "./chatApi";
import type { ChatConversation, ChatMessage, ChatPerson, ChatThreads } from "./chatApi";
import { Avatar } from "./ChatConversation";
import { ChatText } from "./chatText";

interface Props {
  me: ChatPerson;
  people: ReadonlyMap<string, ChatPerson>;
  conversations: ChatConversation[];
  /** Moves on whenever /changes says a thread the person follows changed. */
  revision: number;
  /** Only those in this space, or in direct messages with "direct"; "" for channels in none (docs/chat.md, Spaces). Left out, all of them. */
  space?: string;
  onOpen: (conversation: string, message: number) => void;
  onBack: () => void;
  onSignedOut: () => void;
}

/**
 * The threads the person follows, the one with the newest reply first (docs/chat.md, Following a
 * thread): where each is, its message and its newest reply, in bold while there are replies they
 * haven't seen. Opening one shows it beside its conversation.
 */
export default function ChatThreadsView({ me, people, conversations, revision, space, onOpen, onBack, onSignedOut }: Props) {
  const [threads, setThreads] = useState<ChatThreads["threads"] | null>(null);
  const [named, setNamed] = useState<Record<string, ChatPerson>>({});
  const [more, setMore] = useState(false);
  const [error, setError] = useState("");
  const [loadingMore, setLoadingMore] = useState(false);

  const failed = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
    },
    [onSignedOut],
  );

  const within = space === undefined ? "" : `space=${encodeURIComponent(space)}`;
  useEffect(() => {
    const controller = new AbortController();
    api<ChatThreads>(`/chat/threads${within && `?${within}`}`, { signal: controller.signal })
      .then((page) => {
        setThreads(page.threads);
        setNamed((current) => ({ ...current, ...page.people }));
        setMore(page.more);
        setError("");
      })
      .catch((failure: unknown) => {
        if (!controller.signal.aborted) failed(failure);
      });
    return () => controller.abort();
  }, [revision, within, failed]);

  async function showMore() {
    if (!threads || threads.length === 0) return;
    setLoadingMore(true);
    try {
      const page = await api<ChatThreads>(`/chat/threads?before=${threads.at(-1)!.latest.id}${within && `&${within}`}`);
      setThreads((current) => [...(current ?? []), ...page.threads]);
      setNamed((current) => ({ ...current, ...page.people }));
      setMore(page.more);
    } catch (failure) {
      failed(failure);
    } finally {
      setLoadingMore(false);
    }
  }

  const everybody = useMemo(() => {
    const all: Record<string, ChatPerson> = { ...named };
    for (const [key, person] of people) all[key] = person;
    return all;
  }, [named, people]);
  const byId = useMemo(() => new Map(conversations.map((conversation) => [conversation.id, conversation])), [conversations]);

  const said = (message: ChatMessage) =>
    message.deleted ? (
      <span className="muted">Message deleted</span>
    ) : message.gif ? (
      "GIF"
    ) : message.body ? (
      <ChatText body={message.body} people={everybody} me={me.id} />
    ) : (
      `${message.attachments.length.toLocaleString()} ${message.attachments.length === 1 ? "file" : "files"}`
    );

  return (
    <section className="chat-conversation chat-threads" aria-label="Threads">
      <header className="chat-head">
        <button type="button" className="icon-button chat-back" aria-label="All conversations" onClick={onBack}>
          <ArrowLeft size={20} />
        </button>
        <div className="chat-head-title">
          <h2>
            <span>Threads</span>
          </h2>
          <p className="muted chat-topic">Threads you started, replied in or were mentioned in</p>
        </div>
      </header>
      <div className="chat-messages chat-threads-list">
        {threads === null ? (
          !error && (
            <div className="file-loading" role="status">
              <LoaderCircle className="spin" size={22} />
              Loading…
            </div>
          )
        ) : threads.length === 0 ? (
          <div className="chat-empty">
            <MessagesSquare size={28} aria-hidden="true" />
            <p>Threads you start, reply in or are mentioned in show here, with their newest replies.</p>
          </div>
        ) : (
          <ul>
            {threads.map(({ message, latest }) => {
              const conversation = byId.get(message.conversation);
              const where = conversation
                ? `${conversation.kind === "channel" ? "#" : ""}${conversationTitle(conversation, me.id, people)}`
                : "A conversation";
              const unread = message.replies?.unread ?? 0;
              const when = isSameDay(latest.createdAt, new Date().toISOString()) ? timeLabel(latest.createdAt) : dayLabel(latest.createdAt);
              return (
                <li key={message.id}>
                  <button
                    type="button"
                    className={`chat-thread-row${unread > 0 ? " unread" : ""}`}
                    onClick={() => onOpen(message.conversation, message.id)}
                  >
                    <span className="chat-thread-where">
                      <strong>{where}</strong>
                      {unread > 0 && <span className="chat-count">{unread > 99 ? "99+" : unread}</span>}
                      <span className="muted">{when}</span>
                    </span>
                    <span className="chat-thread-said">
                      <Avatar person={everybody[message.author]} small />
                      <span>
                        <strong>{everybody[message.author]?.name ?? "Somebody"}</strong> {said(message)}
                      </span>
                    </span>
                    <span className="chat-thread-said latest">
                      <Avatar person={everybody[latest.author]} small />
                      <span>
                        <strong>{everybody[latest.author]?.name ?? "Somebody"}</strong> {said(latest)}
                      </span>
                    </span>
                    <span className="muted chat-thread-count-line">
                      {(message.replies?.count ?? 0).toLocaleString()} {(message.replies?.count ?? 0) === 1 ? "reply" : "replies"}
                    </span>
                  </button>
                </li>
              );
            })}
          </ul>
        )}
        {more && (
          <button type="button" className="button secondary chat-earlier" onClick={() => void showMore()} disabled={loadingMore}>
            {loadingMore ? <LoaderCircle className="spin" size={16} /> : null}
            Show more threads
          </button>
        )}
      </div>
      {error && (
        <p className="error-message chat-error" role="alert">
          {error}
        </p>
      )}
    </section>
  );
}
