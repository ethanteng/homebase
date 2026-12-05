import {
  Archive,
  ArchiveRestore,
  Mail,
  MailOpen,
  ShieldAlert,
  ShieldCheck,
  Star,
  StarOff,
  Tag,
  Trash2,
  X,
} from "lucide-react";
import type { MailAccountMailboxes, MailConversation, MailConversationSummary } from "./mailApi";

/** Something done to a whole conversation (docs/mail.md, What people do in Uncloud). */
export interface MailAction {
  action:
    | "archive"
    | "delete"
    | "restore"
    | "forget"
    | "spam"
    | "notspam"
    | "read"
    | "unread"
    | "flag"
    | "unflag"
    | "move"
    | "label"
    | "unlabel";
  folder?: string;
  label?: string;
}

/** The most messages the host changes in one request (MailEngine.MostActedOn); it refuses more, whole. */
export const MOST_ACTED_ON = 1000;

/** What follows a mailbox id's kind: a folder's name or a label's, as the provider has it. */
function named(id: string, kind: "folder" | "label") {
  const marker = `:${kind}:`;
  const at = id.indexOf(marker);
  return at < 0 ? null : id.slice(at + marker.length);
}

/** An account's folders to move something to: every one but the folder it's being looked at in. */
function movableFolders(account: MailAccountMailboxes, mailbox: string | null) {
  return account.mailboxes
    .filter((box) => box.id !== mailbox)
    .map((box) => named(box.id, "folder"))
    .filter((name): name is string => name !== null);
}

/**
 * What can be done to the open conversation: archive, delete, spam, unread, star, and its folder or
 * Gmail's labels; or, in Uncloud's Trash, put it back or delete it forever. Done here at once and at
 * the provider at the copy's next look.
 */
export default function MailTools({
  conversation,
  account,
  mailbox = null,
  role,
  busy,
  onAct,
}: {
  conversation: MailConversation;
  /** The conversation's account, as the mailboxes have it: whether it's connected, Gmail, and its folders. */
  account: MailAccountMailboxes | undefined;
  /** The mailbox it's open from, or null in search results: not offered as somewhere to move it. */
  mailbox?: string | null;
  /** What the mailbox it's open from is for (inbox, junk, trash…), or null for a folder, label or search. */
  role: string | null;
  busy: boolean;
  onAct: (action: MailAction) => void;
}) {
  const messages = conversation.messages;
  // Open from Trash, what can be done is to what's in it: put back or deleted forever, even where the
  // conversation has messages outside it too. Elsewhere, Trash is all there is only when all of it is there.
  const inTrash =
    role === "trash"
      ? messages.some((message) => message.deletedAt !== null)
      : messages.length > 0 && messages.every((message) => message.deletedAt !== null);
  const outside = messages.filter((message) => message.deletedAt === null);

  // A copy kept after its account was disconnected: nobody to tell, so only its Trash can be emptied.
  if (!account?.connected)
    return inTrash ? (
      <div className="mail-tools" role="toolbar" aria-label="Conversation">
        <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "forget" })}>
          <X size={16} />
          Delete forever
        </button>
      </div>
    ) : (
      <p className="mail-tools-note muted">This account is disconnected. Its copy can be read here, but not changed.</p>
    );

  if (inTrash)
    return (
      <div className="mail-tools" role="toolbar" aria-label="Conversation">
        <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "restore" })}>
          <ArchiveRestore size={16} />
          Put back
        </button>
        <button type="button" className="button secondary danger" disabled={busy} onClick={() => onAct({ action: "forget" })}>
          <X size={16} />
          Delete forever
        </button>
      </div>
    );

  // Starring sets the \Flagged mark: Gmail shows it as a star, most other mail apps as a flag.
  const starred = outside.some((message) => message.flagged);
  const labels = [...new Set(outside.flatMap((message) => message.labels))]
    .filter((label) => !label.startsWith("\\"))
    .sort();
  const folders = account.gmail ? [] : movableFolders(account, mailbox);
  const offered = account.gmail
    ? account.mailboxes
        .map((box) => named(box.id, "label"))
        .filter((name): name is string => name !== null && !labels.includes(name))
    : [];
  // Archiving takes it out of the inbox, so it's offered for what's in it: on Gmail, what has its
  // inbox label; elsewhere, what's in its inbox folder.
  const archivable = outside.some(
    (message) =>
      message.labels.includes("\\Inbox") || message.folders.some((folder) => folder.toUpperCase() === "INBOX"),
  );

  return (
    <div className="mail-tools" role="toolbar" aria-label="Conversation">
      {archivable && (
        <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "archive" })}>
          <Archive size={16} />
          Archive
        </button>
      )}
      <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "delete" })}>
        <Trash2 size={16} />
        Delete
      </button>
      {role === "junk" ? (
        <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "notspam" })}>
          <ShieldCheck size={16} />
          Not junk
        </button>
      ) : (
        <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "spam" })}>
          <ShieldAlert size={16} />
          Junk
        </button>
      )}
      <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "unread" })}>
        <Mail size={16} />
        Mark unread
      </button>
      <button
        type="button"
        className="button secondary"
        disabled={busy}
        aria-pressed={starred}
        onClick={() => onAct({ action: starred ? "unflag" : "flag" })}
      >
        {starred ? <StarOff size={16} /> : <Star size={16} />}
        {starred ? "Unstar" : "Star"}
      </button>
      {folders.length > 0 && (
        <select
          className="path-input mail-tools-select"
          aria-label="Move to folder"
          value=""
          disabled={busy}
          onChange={(event) => event.target.value && onAct({ action: "move", folder: event.target.value })}
        >
          <option value="">Move to…</option>
          {folders.map((folder) => (
            <option key={folder} value={folder}>
              {folder}
            </option>
          ))}
        </select>
      )}
      {offered.length > 0 && (
        <select
          className="path-input mail-tools-select"
          aria-label="Add a label"
          value=""
          disabled={busy}
          onChange={(event) => event.target.value && onAct({ action: "label", label: event.target.value })}
        >
          <option value="">Label…</option>
          {offered.map((label) => (
            <option key={label} value={label}>
              {label}
            </option>
          ))}
        </select>
      )}
      {labels.length > 0 && (
        <span className="mail-tools-labels">
          {labels.map((label) => (
            <span key={label} className="mail-chip">
              <Tag size={12} aria-hidden="true" />
              {label}
              <button
                type="button"
                className="mail-chip-remove"
                aria-label={`Remove the label ${label}`}
                disabled={busy}
                onClick={() => onAct({ action: "unlabel", label })}
              >
                <X size={12} />
              </button>
            </span>
          ))}
        </span>
      )}
    </div>
  );
}

/**
 * What can be done to conversations chosen together, all at once: as much as can be done to one, where
 * it can be done to every one of them. What's said of a mailbox (Archive in the inbox, Not junk in
 * Junk, Put back in Trash) goes by the mailbox they're chosen in; a folder or label to move them to or
 * put on them, by their one account, when they're all of one.
 */
export function MailManyTools({
  chosen,
  accounts,
  mailbox,
  role,
  busy,
  onAct,
}: {
  chosen: MailConversationSummary[];
  /** Every account's mailboxes: whether it's connected, Gmail, and its folders or labels. */
  accounts: MailAccountMailboxes[];
  /** The mailbox they're chosen in, or null in search results. */
  mailbox: string | null;
  /** What that mailbox is for (inbox, junk, trash…), or null for a folder, label or search. */
  role: string | null;
  busy: boolean;
  onAct: (action: MailAction) => void;
}) {
  const ids = new Set(chosen.map((item) => item.account));
  const theirs = accounts.filter((account) => ids.has(account.id));
  // Of a copy kept after its account was disconnected, only what's in Trash can be emptied; a request
  // with any of it in is refused whole, so nothing else is offered.
  const kept = theirs.length < ids.size || theirs.some((account) => !account.connected);

  if (role === "trash")
    return (
      <div className="mail-tools" role="toolbar" aria-label="Selected conversations">
        {!kept && (
          <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "restore" })}>
            <ArchiveRestore size={16} />
            Put back
          </button>
        )}
        <button type="button" className="button secondary danger" disabled={busy} onClick={() => onAct({ action: "forget" })}>
          <X size={16} />
          Delete forever
        </button>
      </div>
    );

  if (kept)
    return (
      <p className="mail-tools-note muted">
        Some of these are from an account that’s disconnected. Its copy can be read here, but not changed, so
        choose only conversations from connected accounts to change them together.
      </p>
    );

  const starred = chosen.every((item) => item.flagged);
  const only = theirs.length === 1 ? theirs[0] : null;
  const folders = only && !only.gmail ? movableFolders(only, mailbox) : [];
  // The host counts messages, not conversations, and refuses a request with too many of them whole.
  const messages = chosen.reduce((sum, item) => sum + item.messages, 0);
  const labels =
    only?.gmail
      ? only.mailboxes.map((box) => named(box.id, "label")).filter((name): name is string => name !== null)
      : [];
  // Looking at one of the account's labels, it can be taken off them all.
  const shown = only?.gmail && mailbox?.startsWith(`${only.id}:`) ? named(mailbox, "label") : null;

  return (
    <>
      {messages > MOST_ACTED_ON && (
        <p className="mail-tools-note muted">
          These hold {messages.toLocaleString()} messages, more than the {MOST_ACTED_ON.toLocaleString()} that can be
          changed at once. Choose fewer to change them together.
        </p>
      )}
      <div className="mail-tools" role="toolbar" aria-label="Selected conversations">
        {role === "inbox" && (
          <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "archive" })}>
            <Archive size={16} />
            Archive
          </button>
        )}
        <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "delete" })}>
          <Trash2 size={16} />
          Delete
        </button>
        {role === "junk" ? (
          <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "notspam" })}>
            <ShieldCheck size={16} />
            Not junk
          </button>
        ) : (
          <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "spam" })}>
            <ShieldAlert size={16} />
            Junk
          </button>
        )}
        {chosen.some((item) => item.unread) && (
          <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "read" })}>
            <MailOpen size={16} />
            Mark read
          </button>
        )}
        {chosen.some((item) => !item.unread) && (
          <button type="button" className="button secondary" disabled={busy} onClick={() => onAct({ action: "unread" })}>
            <Mail size={16} />
            Mark unread
          </button>
        )}
        <button
          type="button"
          className="button secondary"
          disabled={busy}
          aria-pressed={starred}
          onClick={() => onAct({ action: starred ? "unflag" : "flag" })}
        >
          {starred ? <StarOff size={16} /> : <Star size={16} />}
          {starred ? "Unstar" : "Star"}
        </button>
        {folders.length > 0 && (
          <select
            className="path-input mail-tools-select"
            aria-label="Move to folder"
            value=""
            disabled={busy}
            onChange={(event) => event.target.value && onAct({ action: "move", folder: event.target.value })}
          >
            <option value="">Move to…</option>
            {folders.map((folder) => (
              <option key={folder} value={folder}>
                {folder}
              </option>
            ))}
          </select>
        )}
        {labels.length > 0 && (
          <select
            className="path-input mail-tools-select"
            aria-label="Add a label"
            value=""
            disabled={busy}
            onChange={(event) => event.target.value && onAct({ action: "label", label: event.target.value })}
          >
            <option value="">Label…</option>
            {labels.map((label) => (
              <option key={label} value={label}>
                {label}
              </option>
            ))}
          </select>
        )}
        {shown && (
          <button
            type="button"
            className="button secondary"
            disabled={busy}
            onClick={() => onAct({ action: "unlabel", label: shown })}
          >
            <X size={16} />
            Remove {shown}
          </button>
        )}
      </div>
    </>
  );
}
