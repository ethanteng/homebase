import { useEffect, useRef, useState } from "react";
import { Download, Forward, ImageOff, Paperclip, Reply, ReplyAll, Star } from "lucide-react";
import { formatSize } from "./api";
import { answerRecipients, attachmentUrl, bodyUrl, longDate, personName, shortDate } from "./mailApi";
import type { MailConversation, MailMessage, MailPerson } from "./mailApi";

/**
 * The most a message laid out wider than the column is shrunk to fit it: enough for one laid out
 * 600 pixels wide, as most newsletters and receipts are, to fit a phone. Any smaller and it's hard
 * to read, so past that it scrolls sideways instead.
 */
const SMALLEST = 0.5;

/**
 * A message as the host cleaned it, in a frame of its own (docs/mail.md, Reading a message safely).
 * The page it shows has its own policy: sandboxed, no scripts, pictures from the host only. It's
 * same-origin, so the app can read how big it is and size the frame to it, which is all the app
 * does with it. A message laid out for a page wider than the column, as a newsletter or a receipt
 * often is, is given that width and shrunk to fit, as a phone's mail app does, rather than squeezed.
 */
function MessageFrame({ src, title }: { src: string; title: string }) {
  const ruler = useRef<HTMLDivElement>(null);
  const holder = useRef<HTMLDivElement>(null);
  const frame = useRef<HTMLIFrameElement>(null);

  useEffect(() => {
    const element = frame.current;
    const box = holder.current;
    const across = ruler.current;
    if (!element || !box || !across) return;
    let watching: ResizeObserver | null = null;
    // Sizes are set here, all at once, rather than drawn: the message is never shown at a width it
    // was only measured at, so measuring it again finds the same, and it settles.
    const fit = () => {
      const page = element.contentDocument;
      if (!page?.body) return;
      element.style.width = "";
      element.style.transform = "";
      const room = box.clientWidth;
      if (room === 0) return;
      // What it takes, laid out at the width there is: more only if it's laid out wider, and no more
      // than shrinking it as far as SMALLEST fits. What's wider still scrolls sideways in the frame.
      const width = Math.min(Math.max(room, page.documentElement.scrollWidth), room / SMALLEST);
      if (width > room) element.style.width = `${width}px`;
      const scale = room / width;
      // That scroll bar, where it takes room of its own, goes under the message rather than over it.
      const bar = Math.max(0, (element.contentWindow?.innerHeight ?? 0) - page.documentElement.clientHeight);
      const height = Math.max(48, Math.ceil(page.body.scrollHeight) + bar);
      element.style.height = `${height}px`;
      if (scale < 1) element.style.transform = `scale(${scale})`;
      box.style.height = `${Math.ceil(height * scale)}px`;
    };
    const loaded = () => {
      fit();
      watching?.disconnect();
      // Pictures arriving change how big it is; the column narrowing or widening, how much room
      // there is. That's read from a line across the column, which nothing here makes taller.
      const body = element.contentDocument?.body;
      if (body && typeof ResizeObserver !== "undefined") {
        watching = new ResizeObserver(fit);
        watching.observe(body);
        watching.observe(across);
      }
    };
    element.addEventListener("load", loaded);
    return () => {
      element.removeEventListener("load", loaded);
      watching?.disconnect();
    };
  }, [src]);

  return (
    <>
      <div className="mail-frame-ruler" ref={ruler} aria-hidden="true" />
      <div className="mail-frame-box" ref={holder}>
        <iframe
          ref={frame}
          className="mail-frame"
          src={src}
          title={title}
          sandbox="allow-same-origin allow-popups allow-popups-to-escape-sandbox"
          referrerPolicy="no-referrer"
        />
      </div>
    </>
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
            <Star size={13} className="mail-star" fill="currentColor" aria-hidden="true" /> Starred
          </span>
        )}
        {message.deletedAt && <span className="mail-chip">In Trash</span>}
        {message.onlyInUncloud && (
          <span
            className="mail-chip"
            title="Uncloud removed it from your mail service after copying and backing it up. It’s only here now, so changes you make won’t reach your mail service."
          >
            Only in Uncloud
          </span>
        )}
      </div>
      {!message.downloaded ? (
        <p className="mail-note">
          {message.waiting ?? "This message hasn’t been copied yet."}
          {message.deletedAt
            ? null
            : " You can reply or forward once it’s here, so your reply goes to the right address."}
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
                Showing them can tell the sender that you opened this message, and reveal this Uncloud’s internet address.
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
