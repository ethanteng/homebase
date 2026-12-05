import { useEffect, useRef, useState } from "react";
import { Download, Flag, Forward, ImageOff, Paperclip, Reply, ReplyAll } from "lucide-react";
import { formatSize } from "./api";
import { answerRecipients, attachmentUrl, bodyUrl, longDate, personName, shortDate } from "./mailApi";
import type { MailConversation, MailMessage, MailPerson } from "./mailApi";

/**
 * A message as the host cleaned it, in a frame of its own (docs/mail.md, Reading a message safely).
 * The page it shows has its own policy: sandboxed, no scripts, pictures from the host only. It's
 * same-origin, so the app can read how tall it is and size the frame to it, which is all the app
 * does with it.
 */
function MessageFrame({ src, title }: { src: string; title: string }) {
  const frame = useRef<HTMLIFrameElement>(null);
  const [height, setHeight] = useState(160);

  useEffect(() => {
    const element = frame.current;
    if (!element) return;
    let watching: ResizeObserver | null = null;
    const fit = () => {
      const body = element.contentDocument?.body;
      if (body) setHeight(Math.max(48, Math.ceil(body.scrollHeight)));
    };
    const loaded = () => {
      fit();
      watching?.disconnect();
      // Pictures arriving, and the frame's own width changing, change how tall it is.
      const body = element.contentDocument?.body;
      if (body && typeof ResizeObserver !== "undefined") {
        watching = new ResizeObserver(fit);
        watching.observe(body);
      }
    };
    element.addEventListener("load", loaded);
    return () => {
      element.removeEventListener("load", loaded);
      watching?.disconnect();
    };
  }, [src]);

  return (
    <iframe
      ref={frame}
      className="mail-frame"
      src={src}
      title={title}
      sandbox="allow-same-origin allow-popups allow-popups-to-escape-sandbox"
      referrerPolicy="no-referrer"
      style={{ height }}
    />
  );
}

function people(list: MailPerson[]) {
  return list.map(personName).join(", ");
}

/** One message: who and when, then what it says, its pictures if asked for, and its attachments. */
/** What can be written from a message. */
export type Answer = "reply" | "replyAll" | "forward";

function Message({
  message,
  expanded,
  onToggle,
  onWrite,
  ours,
}: {
  message: MailMessage;
  expanded: boolean;
  onToggle: () => void;
  onWrite?: (answer: Answer, message: MailMessage) => void;
  ours: ReadonlySet<string>;
}) {
  const [pictures, setPictures] = useState(false);
  const from = message.from[0];
  const sender = from ? personName(from) : "Unknown sender";

  if (!expanded)
    return (
      <li className={`mail-message collapsed${message.unread ? " unread" : ""}`}>
        <button type="button" className="mail-message-fold" onClick={onToggle} aria-expanded={false}>
          <span className="mail-message-who">{sender}</span>
          <span className="mail-message-glimpse">{message.text?.slice(0, 160) ?? ""}</span>
          <time dateTime={message.date}>{shortDate(message.date)}</time>
        </button>
      </li>
    );

  return (
    <li className={`mail-message${message.deletedAt ? " in-trash" : ""}`}>
      <button type="button" className="mail-message-head" onClick={onToggle} aria-expanded={true}>
        <span className="mail-message-who">
          <strong>{sender}</strong>
          {from && from.name && <span className="muted"> &lt;{from.address}&gt;</span>}
        </span>
        <time dateTime={message.date}>{longDate(message.date)}</time>
      </button>
      <div className="mail-message-to muted">
        {message.to.length > 0 && <span>To {people(message.to)}</span>}
        {message.cc.length > 0 && <span>Cc {people(message.cc)}</span>}
        {message.flagged && (
          <span className="mail-chip">
            <Flag size={13} /> Flagged
          </span>
        )}
        {message.deletedAt && <span className="mail-chip">In Trash</span>}
      </div>
      {!message.downloaded ? (
        <p className="mail-note">
          This message isn’t copied yet. Uncloud copies the newest first, so it will be here soon. Reply and
          forward wait until then, so it goes to whoever it asks replies to go to.
        </p>
      ) : (
        <>
          {message.pictures > 0 && !pictures && (
            <div className="mail-pictures">
              <ImageOff size={17} aria-hidden="true" />
              <span>
                {message.pictures === 1
                  ? "A picture from the internet isn’t shown."
                  : `${message.pictures} pictures from the internet aren’t shown.`}{" "}
                Showing them tells the sender this message was opened, from this Uncloud’s address.
              </span>
              <button type="button" className="button secondary" onClick={() => setPictures(true)}>
                Show pictures
              </button>
            </div>
          )}
          <MessageFrame src={bodyUrl(message.id, pictures)} title={`Message from ${sender}`} />
        </>
      )}
      {message.attachments.length > 0 && (
        <ul className="mail-attachments" aria-label="Attachments">
          {message.attachments.map((attachment) => (
            <li key={attachment.part}>
              <a href={attachmentUrl(message.id, attachment.part)} download={attachment.name ?? true}>
                <Paperclip size={15} aria-hidden="true" />
                <span className="mail-attachment-name">{attachment.name ?? "Attachment"}</span>
                {attachment.size !== null && <span className="muted">{formatSize(attachment.size)}</span>}
                <Download size={15} aria-hidden="true" />
              </a>
            </li>
          ))}
        </ul>
      )}
      {onWrite && message.downloaded && (
        <div className="mail-answer">
          <button type="button" className="button secondary" onClick={() => onWrite("reply", message)}>
            <Reply size={16} />
            Reply
          </button>
          {/* Offered when it would reach somebody a reply doesn't, other than the person themselves. */}
          {(() => {
            const all = answerRecipients(message, ours, true);
            return all.to.length + all.cc.length > answerRecipients(message, ours, false).to.length;
          })() && (
            <button type="button" className="button secondary" onClick={() => onWrite("replyAll", message)}>
              <ReplyAll size={16} />
              Reply all
            </button>
          )}
          <button type="button" className="button secondary" onClick={() => onWrite("forward", message)}>
            <Forward size={16} />
            Forward
          </button>
        </div>
      )}
    </li>
  );
}

/**
 * A conversation, its messages oldest first. The newest is open, and so is any that hadn't been
 * read; the rest fold to a line each, to open when wanted.
 */
export default function MailConversationView({
  conversation,
  onWrite,
  ours = NOBODY,
}: {
  conversation: MailConversation;
  /** Writing a reply to a message, or passing it on; left out where nothing can be sent from. */
  onWrite?: (answer: Answer, message: MailMessage) => void;
  /** The person's own addresses, lower-cased, which a reply never goes to. */
  ours?: ReadonlySet<string>;
}) {
  const [open, setOpen] = useState<Set<number>>(() => opened(conversation));

  // Another conversation, or new messages in this one, open as they would have to start with.
  useEffect(() => {
    setOpen((current) => {
      const next = new Set(current);
      for (const id of opened(conversation)) next.add(id);
      return next;
    });
  }, [conversation]);

  return (
    <article className="mail-conversation" aria-label={conversation.subject ?? "Conversation"}>
      <h2>{conversation.subject || "(no subject)"}</h2>
      <ol className="mail-messages">
        {conversation.messages.map((message) => (
          <Message
            key={message.id}
            message={message}
            expanded={open.has(message.id)}
            onWrite={onWrite}
            ours={ours}
            onToggle={() =>
              setOpen((current) => {
                const next = new Set(current);
                if (!next.delete(message.id)) next.add(message.id);
                return next;
              })
            }
          />
        ))}
      </ol>
    </article>
  );
}

const NOBODY: ReadonlySet<string> = new Set();

/** The messages to show open: the newest, and any not read yet. */
function opened(conversation: MailConversation) {
  const ids = new Set(conversation.messages.filter((message) => message.unread).map((message) => message.id));
  const newest = conversation.messages.at(-1);
  if (newest) ids.add(newest.id);
  return ids;
}
