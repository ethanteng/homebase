import { useEffect, useRef, useState } from "react";
import type { FormEvent, KeyboardEvent, ReactNode } from "react";
import { LoaderCircle, Paperclip, Send, X } from "lucide-react";
import { api, formatSize, SignedOutError } from "./api";
import { addresses, answerRecipients, longDate, personName, prefixed, uploadAttachment, written } from "./mailApi";
import type { MailAccount, MailDraft, MailMessage, MailUpload } from "./mailApi";
import MailEditor from "./MailEditor";
import type { Block, MailEditorHandle } from "./MailEditor";

/**
 * What's being written: a new message, or an answer to one, or one passed on. `lost` says the copy's
 * index was rebuilt while it was open, which numbers messages afresh, so the one it answers or
 * passes on can't be named by its number any more.
 */
export type ComposeStart =
  | { kind: "new" }
  | { kind: "reply" | "replyAll" | "forward"; message: MailMessage; subject: string | null; lost?: boolean };

/** As much of a message as a reply quotes: more than anybody reads below a reply, and said where it stops. */
const QUOTED_MOST = 20_000;

interface Attached {
  key: number;
  name: string;
  size: number;
  upload?: MailUpload;
  problem?: string;
  stop?: AbortController;
}

const TITLES = { new: "New message", reply: "Reply", replyAll: "Reply all", forward: "Forward" } as const;

/**
 * How a message starts: empty, or with what it answers quoted below, or what it passes on. Quoted
 * as text in the editor, so it can be trimmed or taken out before it goes.
 */
function startingWith(start: ComposeStart): Block[] {
  if (start.kind === "new") return [{ kind: "paragraph", text: "" }];
  const { message } = start;
  const sender = message.from[0] ? personName(message.from[0]) : "Somebody";
  const text =
    message.text && message.text.length > QUOTED_MOST
      ? `${message.text.slice(0, QUOTED_MOST).replace(/[\uD800-\uDBFF]$/, "")}\n\n[The rest of this message isn’t quoted.]`
      : message.text;
  const quoted: Block[] = text ? [{ kind: "quote", text }] : [];
  if (start.kind === "forward")
    return [
      { kind: "paragraph", text: "" },
      {
        kind: "paragraph",
        text: [
          "---------- Forwarded message ----------",
          `From: ${message.from.map(written).join(", ")}`,
          `Date: ${longDate(message.date)}`,
          `Subject: ${message.subject ?? ""}`,
          `To: ${message.to.map(written).join(", ")}`,
        ].join("\n"),
      },
      ...quoted,
    ];
  return [
    { kind: "paragraph", text: "" },
    ...(quoted.length > 0 ? [{ kind: "paragraph" as const, text: `On ${longDate(message.date)}, ${sender} wrote:` }] : []),
    ...quoted,
  ];
}

/**
 * Writing a message (docs/mail.md, Writing and sending): from which of the person's accounts, to
 * whom, what it says, and its attachments, uploaded as they're added. Sent through the account's own
 * server; a reply joins its conversation, and a message passed on carries what it had attached.
 */
export default function MailCompose({
  start,
  accounts,
  preferred,
  onClose,
  onSent,
  onSignedOut,
}: {
  start: ComposeStart;
  /** The person's connected accounts, which are what a message can go from. */
  accounts: MailAccount[];
  /** The account to write a new message from: the one being looked at, if it's one. */
  preferred: string | null;
  onClose: () => void;
  onSent: (notice: string) => void;
  /** The session ended while this was open: back to signing in, as everywhere else. */
  onSignedOut: () => void;
}) {
  const sheet = useRef<HTMLDialogElement>(null);
  const editor = useRef<MailEditorHandle>(null);
  const picker = useRef<HTMLInputElement>(null);
  const answered = start.kind === "new" ? null : start.message;
  const ours = new Set(accounts.map((account) => account.address.toLowerCase()));

  const [account, setAccount] = useState(() => {
    const wanted = answered?.account ?? preferred;
    return accounts.find((each) => each.id === wanted)?.id ?? accounts[0]?.id ?? "";
  });
  const recipients =
    answered && start.kind !== "forward" ? answerRecipients(answered, ours, start.kind === "replyAll") : null;
  const [to, setTo] = useState(() => recipients?.to.map(written).join(", ") ?? "");
  const [cc, setCc] = useState(() => recipients?.cc.map(written).join(", ") ?? "");
  const [bcc, setBcc] = useState("");
  const [copies, setCopies] = useState(() => cc !== "");
  const [subject, setSubject] = useState(() =>
    start.kind === "new" ? "" : prefixed(start.kind === "forward" ? "Fwd:" : "Re:", start.message.subject ?? start.subject),
  );
  const [attached, setAttached] = useState<Attached[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const counter = useRef(0);

  // How it started, so closing asks first only when something's been written since: a reply starts
  // with its recipients, subject and quote, which aren't anything of the person's own yet. Bold,
  // italics and links change the HTML without changing the words, and those are written too.
  const started = useRef<{ fields: string; text: string; html: string } | null>(null);
  const fields = JSON.stringify([to, cc, bcc, subject]);

  useEffect(() => {
    if (!sheet.current?.open) sheet.current?.showModal();
    const value = editor.current?.value();
    started.current = { fields, text: value?.text ?? "", html: value?.html ?? "" };
    // A reply starts where it's written, above what it quotes.
    editor.current?.focus();
    // Taken once, as it opens.
  }, []);

  function anythingWritten() {
    const value = editor.current?.value();
    return (
      fields !== started.current?.fields ||
      attached.length > 0 ||
      (value?.text ?? "") !== started.current?.text ||
      (value?.html ?? "") !== started.current?.html
    );
  }

  function close() {
    if (busy) return;
    if (anythingWritten() && !window.confirm("Throw this message away? What’s written isn’t kept.")) return;
    for (const each of attached) each.stop?.abort();
    onClose();
  }

  function attach(files: FileList | null) {
    for (const file of Array.from(files ?? [])) {
      const key = ++counter.current;
      const stop = new AbortController();
      setAttached((current) => [...current, { key, name: file.name, size: file.size, stop }]);
      uploadAttachment(file, stop.signal)
        .then((upload) =>
          setAttached((current) => current.map((each) => (each.key === key ? { ...each, upload, stop: undefined } : each))),
        )
        .catch((failure: unknown) => {
          if (stop.signal.aborted) return;
          if (failure instanceof SignedOutError) {
            onSignedOut();
            return;
          }
          const problem = failure instanceof Error ? failure.message : `Couldn’t attach ${file.name}.`;
          setAttached((current) => current.map((each) => (each.key === key ? { ...each, problem, stop: undefined } : each)));
        });
    }
    if (picker.current) picker.current.value = "";
  }

  async function send(event?: FormEvent) {
    event?.preventDefault();
    if (busy) return;
    setError("");
    const body = editor.current?.value() ?? { html: "", text: "", empty: true };
    const draft: MailDraft = {
      account,
      to: addresses(to),
      cc: addresses(cc),
      bcc: addresses(bcc),
      subject: subject.trim(),
      text: body.text,
      html: body.html,
      attachments: attached.flatMap((each) => (each.upload ? [each.upload.id] : [])),
      ...(start.kind === "forward" && !start.lost ? { forward: start.message.id } : {}),
      ...((start.kind === "reply" || start.kind === "replyAll") && !start.lost ? { inReplyTo: start.message.id } : {}),
    };
    // The message it answers or passes on can't be named any more (see ComposeStart).
    if (start.kind === "forward" && start.lost) {
      setError(
        "Uncloud read your mail again from the start while this was open, and can’t find the message being passed on by it now. Copy what you’ve written, close this, and forward the message again.",
      );
      return;
    }
    if (
      (start.kind === "reply" || start.kind === "replyAll") &&
      start.lost &&
      !window.confirm(
        "Uncloud read your mail again from the start while this was open, so this can’t be joined to the conversation it answers. Send it anyway, as a message of its own?",
      )
    )
      return;
    if (draft.to.length + draft.cc.length + draft.bcc.length === 0) {
      setError("Say who it’s to.");
      return;
    }
    if (attached.some((each) => !each.upload && !each.problem)) {
      setError("Wait for the attachments to finish uploading.");
      return;
    }
    if (attached.some((each) => each.problem)) {
      setError("Take off the attachments that didn’t upload, or add them again.");
      return;
    }
    if (!draft.subject && !window.confirm("Send it without a subject?")) return;
    setBusy(true);
    try {
      const sent = await api<{ recipients: string[] }>("/mail/send", { method: "POST", body: JSON.stringify(draft) });
      onSent(
        sent.recipients.length === 1 ? `Sent to ${sent.recipients[0]}.` : `Sent to ${sent.recipients.length} people.`,
      );
    } catch (failure) {
      if (failure instanceof SignedOutError) {
        onSignedOut();
        return;
      }
      setError(failure instanceof Error ? failure.message : "Couldn’t send that message.");
    } finally {
      setBusy(false);
    }
  }

  function keys(event: KeyboardEvent) {
    if (event.key !== "Enter" || event.nativeEvent.isComposing) return;
    // ⌘↩ or Ctrl+↩ sends, from anywhere in the message.
    if (event.metaKey || event.ctrlKey) {
      event.preventDefault();
      void send();
      return;
    }
    // Enter in To, Cc, Bcc or the subject would send the form. A reply already has those filled in,
    // so that one key would send it. A new line belongs to the message; sending is the button, or ⌘↩.
    const target = event.target;
    if (target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement || target instanceof HTMLSelectElement)
      event.preventDefault();
  }

  const field = (id: string, label: string, value: string, set: (value: string) => void, extra?: ReactNode) => (
    <div className="mail-compose-field">
      <label htmlFor={id}>{label}</label>
      <input
        id={id}
        className="path-input"
        value={value}
        onChange={(event) => set(event.target.value)}
        autoCapitalize="none"
        spellCheck={false}
        autoComplete="off"
      />
      {extra}
    </div>
  );

  return (
    <dialog
      ref={sheet}
      className="side-sheet mail-compose"
      aria-labelledby="mail-compose-title"
      onCancel={(event) => {
        event.preventDefault();
        close();
      }}
    >
      <form className="side-sheet-body" onSubmit={(event) => void send(event)} onKeyDown={keys}>
        <div className="dialog-header">
          <h2 id="mail-compose-title">{TITLES[start.kind]}</h2>
          <button type="button" className="icon-button" aria-label="Close" onClick={close}>
            <X size={20} />
          </button>
        </div>
        <div className="mail-compose-field">
          <label htmlFor="mail-compose-from">From</label>
          <select
            id="mail-compose-from"
            className="path-input"
            value={account}
            onChange={(event) => setAccount(event.target.value)}
          >
            {accounts.map((each) => (
              <option key={each.id} value={each.id}>
                {each.address}
              </option>
            ))}
          </select>
        </div>
        {field(
          "mail-compose-to",
          "To",
          to,
          setTo,
          !copies && (
            <button type="button" className="link-button" onClick={() => setCopies(true)}>
              Cc, Bcc
            </button>
          ),
        )}
        {copies && field("mail-compose-cc", "Cc", cc, setCc)}
        {copies && field("mail-compose-bcc", "Bcc", bcc, setBcc)}
        {field("mail-compose-subject", "Subject", subject, setSubject)}
        {start.kind !== "new" && start.lost && (
          <p className="field-help" role="status">
            Uncloud read your mail again from the start while this was open. What you’ve written is still here.
          </p>
        )}
        <MailEditor ref={editor} initial={startingWith(start)} label="Message" onFiles={attach} />
        {start.kind === "forward" && start.message.attachments.length > 0 && (
          <p className="field-help">
            Its attachments go with it: {start.message.attachments.map((each) => each.name ?? "an attachment").join(", ")}.
          </p>
        )}
        {attached.length > 0 && (
          <ul className="mail-compose-attached" aria-label="Attachments">
            {attached.map((each) => (
              <li key={each.key} className={each.problem ? "failed" : undefined}>
                {each.upload ? <Paperclip size={15} aria-hidden="true" /> : !each.problem && <LoaderCircle className="spin" size={15} />}
                <span className="mail-attachment-name">{each.name}</span>
                <span className="muted">{each.problem ?? formatSize(each.size)}</span>
                <button
                  type="button"
                  className="icon-button"
                  aria-label={`Take off ${each.name}`}
                  onClick={() => {
                    each.stop?.abort();
                    setAttached((current) => current.filter((other) => other.key !== each.key));
                  }}
                >
                  <X size={15} />
                </button>
              </li>
            ))}
          </ul>
        )}
        {error && (
          <p className="error-message" role="alert">
            {error}
          </p>
        )}
        <div className="side-sheet-actions mail-compose-actions">
          <button type="submit" className="button primary" disabled={busy || accounts.length === 0}>
            {busy ? <LoaderCircle className="spin" size={16} /> : <Send size={16} />}
            {busy ? "Sending…" : "Send"}
          </button>
          <button type="button" className="button secondary" disabled={busy} onClick={() => picker.current?.click()}>
            <Paperclip size={16} />
            Attach
          </button>
          <input
            ref={picker}
            type="file"
            multiple
            hidden
            aria-label="Files to attach"
            onChange={(event) => attach(event.target.files)}
          />
        </div>
      </form>
    </dialog>
  );
}
