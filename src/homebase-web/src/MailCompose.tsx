import { Fragment, useEffect, useRef, useState } from "react";
import type { FormEvent, KeyboardEvent, ReactNode } from "react";
import { LoaderCircle, Paperclip, Send, Trash2, X } from "lucide-react";
import { api, formatSize, ProblemError, SignedOutError } from "./api";
import {
  addresses,
  answerRecipients,
  longDate,
  ownAddresses,
  personName,
  prefixed,
  replyFrom,
  sendsFrom,
  signatureFor,
  uploadAttachment,
  written,
} from "./mailApi";
import type { MailAccount, MailDraft, MailDraftWrite, MailKeptDraft, MailMessage, MailUpload } from "./mailApi";
import MailAddressField from "./MailAddressField";
import MailEditor from "./MailEditor";
import type { Block, MailEditorHandle } from "./MailEditor";

/**
 * What's being written: a new message, an answer to one, one passed on, or a draft kept from before.
 * `lost` says the copy's index was rebuilt while it was open, which numbers messages afresh, so the
 * one it answers or passes on can't be named by its number any more. A draft that came back because
 * it couldn't be sent says why in `error`.
 */
export type ComposeStart =
  | { kind: "new" }
  | { kind: "reply" | "replyAll" | "forward"; message: MailMessage; subject: string | null; lost?: boolean; rebuilt?: number }
  | { kind: "draft"; draft: MailKeptDraft; lost?: boolean; rebuilt?: number; error?: string };

/** A message ready to go, and the draft it's kept as until it has. */
export type MailOutgoing = MailDraft & { draft: string };

/** As much of a message as a reply quotes: more than anybody reads below a reply, and said where it stops. */
const QUOTED_MOST = 20_000;

/** How long after the last change what's written is kept as a draft. */
const SAVE_AFTER = 1500;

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
 * Text read back as paragraphs, and the quotes it marks with `>` as quotes. A blank line starts a new
 * block, as the editor writes one between paragraphs: kept on the end of the paragraph before it, that
 * blank line would be written out again as a second one.
 */
function blocksOf(text: string): Block[] {
  const blocks: Block[] = [];
  let broken = false;
  for (const line of text.replace(/\r\n?/g, "\n").split("\n")) {
    if (line === "") {
      broken = true;
      continue;
    }
    const kind = line.startsWith(">") ? "quote" : "paragraph";
    const words = kind === "quote" ? line.replace(/^> ?/, "") : line;
    const last = blocks[blocks.length - 1];
    if (!broken && last?.kind === kind) last.text += `\n${words}`;
    else blocks.push({ kind, text: words });
    broken = false;
  }
  return blocks;
}

/**
 * How a message starts: empty, or with what it answers quoted below, or what it passes on. Quoted
 * as text in the editor, so it can be trimmed or taken out before it goes. The signature, if there's
 * one, goes between what's written and what's quoted.
 */
function startingWith(start: ComposeStart, signature: string | null): Block[] {
  // A draft kept with words but no HTML (saved by something other than this sheet) starts from its text.
  if (start.kind === "draft" && !start.draft.html && start.draft.text) return blocksOf(start.draft.text);
  if (start.kind === "draft") return [{ kind: "paragraph", text: "" }];
  const signed: Block[] = signature === null ? [] : [{ kind: "signature", html: signature }];
  if (start.kind === "new") return [{ kind: "paragraph", text: "" }, ...signed];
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
      ...signed,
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
    ...signed,
    ...(quoted.length > 0 ? [{ kind: "paragraph" as const, text: `On ${longDate(message.date)}, ${sender} wrote:` }] : []),
    ...quoted,
  ];
}

/**
 * Writing a message (docs/mail.md, Writing and sending): from which of the person's accounts, to
 * whom, what it says, and its attachments, uploaded as they're added. Kept on the host as a draft as
 * it's written, so closing keeps it. Sending keeps it once more and hands it to `onSend`, which sends
 * it in the background: the draft goes once it has, and stays in Drafts if it can't.
 */
export default function MailCompose({
  start,
  accounts,
  preferred,
  onClose,
  onSend,
  onKept,
  onSignedOut,
}: {
  start: ComposeStart;
  /** The person's connected accounts, which are what a message can go from. */
  accounts: MailAccount[];
  /** The account to write a new message from: the one being looked at, if it's one. */
  preferred: string | null;
  /** Closed, with what to say about it: kept in Drafts, or thrown away. */
  onClose: (notice?: string) => void;
  /** Ready to go, kept as a draft: this sheet is done with it. */
  onSend: (message: MailOutgoing) => void;
  /** A draft was kept or changed, for the list of drafts to show it. */
  onKept?: () => void;
  /** The session ended while this was open: back to signing in, as everywhere else. */
  onSignedOut: () => void;
}) {
  const sheet = useRef<HTMLDialogElement>(null);
  const editor = useRef<MailEditorHandle>(null);
  const picker = useRef<HTMLInputElement>(null);
  const kept = start.kind === "draft" ? start.draft : null;
  const answered = start.kind === "reply" || start.kind === "replyAll" || start.kind === "forward" ? start.message : null;
  // How it started, whether now or in the draft it was kept as.
  const kind = kept?.kind ?? (start.kind === "draft" ? "new" : start.kind);
  // The message it answers or passes on, by its number now, as the host found it again from the draft's
  // Message-ID when it was kept: what the sheet lost when the copy's index was rebuilt while it was open.
  const [found, setFoundState] = useState<number | null>(null);
  // The same, as it is now, for a send that waits for a save to finish before it decides.
  const foundNow = useRef<number | null>(null);
  function setFound(value: number | null) {
    foundNow.current = value;
    setFoundState(value);
  }
  // Each time the copy's index is rebuilt while this is open, a number found before means nothing.
  const rebuilt = start.kind === "new" ? 0 : (start.rebuilt ?? 0);
  useEffect(() => {
    if (rebuilt > 0) setFound(null);
  }, [rebuilt]);
  // What it answers or passes on, by its number in the copy, unless that can't be trusted any more.
  function answering(recovered: number | null) {
    const lost = recovered === null && start.kind !== "new" && (start.lost === true || kept?.lost === true);
    const inReplyTo =
      recovered !== null
        ? kind !== "forward"
          ? recovered
          : undefined
        : lost
          ? undefined
          : (kept?.inReplyTo ?? (answered && kind !== "forward" ? answered.id : undefined));
    const forward =
      recovered !== null
        ? kind === "forward"
          ? recovered
          : undefined
        : lost
          ? undefined
          : (kept?.forward ?? (answered && kind === "forward" ? answered.id : undefined));
    return { lost, inReplyTo, forward };
  }
  const { lost, inReplyTo, forward } = answering(found);
  // As things stand when a save answers, which is after the render that started it.
  const lostNow = useRef(lost);
  lostNow.current = lost;
  // The Message-ID, which still names that message after the copy's index numbers it afresh. The number above may not.
  const answers = kept?.answers ?? answered?.messageId ?? null;
  // The person's own addresses, their aliases among them, which a reply all leaves out.
  const ours = ownAddresses(accounts);

  // Which account it goes through, and the address it goes from: the account's own, or one of its
  // aliases that works. A reply goes from the alias its message was sent to; a draft from where it
  // was to go from, while that still works.
  const [sender, setSender] = useState(() => {
    const wanted = kept?.account ?? answered?.account ?? preferred;
    const chosen = accounts.find((each) => each.id === wanted) ?? accounts[0];
    if (!chosen) return { account: "", from: "" };
    const asked = kept ? kept.from : answered && kind !== "forward" ? replyFrom(answered, chosen) : null;
    const from = sendsFrom(chosen).find((address) => address.toLowerCase() === asked?.toLowerCase()) ?? chosen.address;
    return { account: chosen.id, from };
  });
  const { account, from } = sender;

  // The signature a message from an address starts with: always on a new message, and on a reply or forward
  // unless it's been turned off for those (docs/mail.md, Signatures).
  function wanted(accountId: string, address: string) {
    const signature = signatureFor(accounts.find((each) => each.id === accountId), address);
    return signature && (kind === "new" || signature.replies) ? signature : null;
  }
  // What it starts with, worked out once: a draft opened again has whatever signature it was kept with.
  const [initial] = useState(() => startingWith(start, start.kind === "draft" ? null : (wanted(account, from)?.html ?? null)));
  // The signature the message has as it was put there, as the editor holds it: the one it started with, or
  // the one this sheet put in last; null when it put none in, or took its own out.
  const placed = useRef<string | null>(null);
  // Taken out by the person, with the button or by deleting it: changing From doesn't put one back. A draft
  // opened again is the person's as it was kept, signature or none.
  const removed = useRef(start.kind === "draft");

  /** Goes from another address: its signature in place of the last one's, unless that was changed here. */
  function choose(accountId: string, address: string) {
    const after = wanted(accountId, address);
    const current = editor.current?.signature() ?? null;
    // What was put there is gone, so the person took it out.
    if (current === null && placed.current !== null) removed.current = true;
    if (current === null ? !removed.current : current === placed.current)
      placed.current = editor.current?.setSignature(after?.html ?? null) ?? null;
    setSender({ account: accountId, from: address });
  }

  /** The Signature button: takes it out, or puts this address's back. */
  function toggleSignature() {
    if (editor.current?.signature() != null) {
      removed.current = true;
      placed.current = null;
      editor.current.setSignature(null);
    } else {
      removed.current = false;
      placed.current =
        editor.current?.setSignature(signatureFor(accounts.find((each) => each.id === account), from)?.html ?? null) ?? null;
    }
    editor.current?.focus();
  }
  // Named only when it isn't the account's own.
  const fromAlias = accounts.some((each) => each.id === account && each.address.toLowerCase() !== from.toLowerCase())
    ? from
    : undefined;
  // Several accounts, or aliases, need saying which account each address goes through.
  const grouped = accounts.length > 1 && accounts.some((each) => sendsFrom(each).length > 1);
  const recipients = answered && kind !== "forward" ? answerRecipients(answered, ours, kind === "replyAll") : null;
  const [to, setTo] = useState(() => kept?.to.join(", ") ?? recipients?.to.map(written).join(", ") ?? "");
  const [cc, setCc] = useState(() => kept?.cc.join(", ") ?? recipients?.cc.map(written).join(", ") ?? "");
  const [bcc, setBcc] = useState(() => kept?.bcc.join(", ") ?? "");
  const [copies, setCopies] = useState(() => cc !== "" || bcc !== "");
  const [subject, setSubject] = useState(() =>
    kept
      ? kept.subject
      : answered
        ? prefixed(kind === "forward" ? "Fwd:" : "Re:", answered.subject ?? (start.kind === "new" || start.kind === "draft" ? null : start.subject))
        : "",
  );
  const counter = useRef(0);
  const [attached, setAttached] = useState<Attached[]>(
    () => kept?.attachments.map((upload) => ({ key: ++counter.current, name: upload.name, size: upload.size, upload })) ?? [],
  );
  const [busy, setBusy] = useState(false);
  const [sending, setSending] = useState(false);
  const [error, setError] = useState(start.kind === "draft" ? (start.error ?? "") : "");

  // How it started, so closing asks first only when something's been written since: a reply starts
  // with its recipients, subject and quote, which aren't anything of the person's own yet. Bold,
  // italics and links change the HTML without changing the words, and those are written too.
  const started = useRef<{ fields: string; sender: string; text: string; html: string } | null>(null);
  const fields = JSON.stringify([to, cc, bcc, subject]);

  // The draft it's kept as, once it is; what was kept last, so the same isn't kept twice; and the
  // saving going on, so a send or a close waits for it.
  const draftId = useRef<string | null>(kept?.id ?? null);
  const lastKept = useRef<string | null>(null);
  const saving = useRef<Promise<boolean>>(Promise.resolve(true));
  const timer = useRef<number | undefined>(undefined);
  // Sending or throwing it away: nothing more is kept after that.
  const finished = useRef(false);
  // Why it couldn't be kept last time, for a send that has to say.
  const keepFailure = useRef("");
  const [keptState, setKeptState] = useState<"" | "saving" | "saved" | "failed">(kept ? "saved" : "");

  function snapshot(): MailDraftWrite {
    const body = editor.current?.value() ?? { html: "", text: "", empty: true };
    return {
      kind,
      account,
      to: addresses(to),
      cc: addresses(cc),
      bcc: addresses(bcc),
      subject: subject.trim(),
      html: body.html,
      text: body.text,
      ...(inReplyTo !== undefined && inReplyTo !== null ? { inReplyTo } : {}),
      ...(forward !== undefined && forward !== null ? { forward } : {}),
      ...(answers ? { answers } : {}),
      attachments: attached.flatMap((each) => (each.upload ? [each.upload.id] : [])),
      ...(fromAlias ? { from: fromAlias } : {}),
    };
  }

  useEffect(() => {
    if (!sheet.current?.open) sheet.current?.showModal();
    const value = editor.current?.value();
    started.current = { fields, sender: `${account} ${from}`, text: value?.text ?? "", html: value?.html ?? "" };
    placed.current = editor.current?.signature() ?? null;
    if (kept) lastKept.current = JSON.stringify(snapshot());
    // A reply starts where it's written, above what it quotes.
    editor.current?.focus();
    return () => window.clearTimeout(timer.current);
    // Taken once, as it opens.
  }, []);

  function anythingWritten() {
    const value = editor.current?.value();
    return (
      fields !== started.current?.fields ||
      // A reply moved to another address is something of the person's own, as anything typed is.
      `${account} ${from}` !== started.current?.sender ||
      attached.length !== (kept?.attachments.length ?? 0) ||
      (value?.text ?? "") !== started.current?.text ||
      (value?.html ?? "") !== started.current?.html
    );
  }

  /**
   * Keeps what's written as a draft, after whatever saving is going on; true once it's kept, or there was nothing to
   * keep. `always` keeps it even with nothing of the person's own in it, as sending does.
   */
  function save(always = false): Promise<boolean> {
    window.clearTimeout(timer.current);
    const run = async () => {
      if (finished.current) return true;
      // Nothing of the person's own yet, and nothing kept before: no draft for it.
      if (!always && !draftId.current && !anythingWritten()) return true;
      const write = snapshot();
      const body = JSON.stringify(write);
      if (body === lastKept.current) return true;
      setKeptState("saving");
      try {
        const kept = draftId.current
          ? await api<MailKeptDraft>(`/mail/drafts/${draftId.current}`, { method: "PUT", body })
          : await api<MailKeptDraft>("/mail/drafts", { method: "POST", body });
        draftId.current = kept.id;
        lastKept.current = body;
        // Lost to the sheet, found by the host: it's named by its number again, and joins its conversation.
        // Lost again after that: the number from before can't be trusted, or the sheet would keep sending it.
        const again = kind === "forward" ? kept.forward : kind === "new" ? null : kept.inReplyTo;
        if (kept.lost) setFound(null);
        else if (lostNow.current && again !== null && again !== undefined) setFound(again);
        setKeptState("saved");
        onKept?.();
        return true;
      } catch (failure) {
        if (failure instanceof SignedOutError) onSignedOut();
        keepFailure.current = failure instanceof Error ? failure.message : "";
        setKeptState("failed");
        return false;
      }
    };
    saving.current = saving.current.then(run, run);
    return saving.current;
  }

  /** Something changed: kept a moment after the last change, not at every key. */
  function changed() {
    if (finished.current) return;
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => void save(), SAVE_AFTER);
  }

  // The fields and attachments changing; the editor says for itself.
  const firstRun = useRef(true);
  useEffect(() => {
    if (firstRun.current) {
      firstRun.current = false;
      return;
    }
    changed();
  }, [fields, account, from, attached]);

  async function close() {
    if (busy) return;
    // Close keeps the draft, so an upload still on its way has to finish: stopping it would keep the words
    // without the file. A file that failed isn't part of the draft either, until it's taken off or added again.
    if (attached.some((each) => !each.upload && !each.problem)) {
      setError("Wait for the attachments to finish uploading.");
      return;
    }
    if (attached.some((each) => each.problem)) {
      setError("Remove the attachments that didn’t upload, or add them again.");
      return;
    }
    if (!draftId.current && !anythingWritten()) {
      finished.current = true;
      onClose();
      return;
    }
    setBusy(true);
    const ok = await save();
    setBusy(false);
    if (!ok) {
      setError("Couldn’t save this draft. Try closing again, or click Discard to throw it away.");
      return;
    }
    finished.current = true;
    onClose("Saved to Drafts.");
  }

  async function discard() {
    if (busy) return;
    // A draft already kept is thrown away too, so that asks even when this opening hasn't changed it.
    if ((draftId.current || anythingWritten()) && !window.confirm("Discard this message? It won’t be saved as a draft.")) return;
    finished.current = true;
    window.clearTimeout(timer.current);
    for (const each of attached) each.stop?.abort();
    setBusy(true);
    await saving.current;
    try {
      if (draftId.current) await api(`/mail/drafts/${draftId.current}`, { method: "DELETE" });
    } catch (failure) {
      if (failure instanceof SignedOutError) {
        onSignedOut();
        return;
      }
      // Already gone is what was wanted.
      if (!(failure instanceof ProblemError && failure.status === 404)) {
        finished.current = false;
        setBusy(false);
        setError(failure instanceof Error ? failure.message : "Couldn’t delete that draft.");
        return;
      }
    }
    setBusy(false);
    onClose(draftId.current ? "Draft deleted." : undefined);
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
    // A save on its way may find the message this answers again: waited for before deciding it's lost.
    await saving.current;
    const { lost, inReplyTo, forward } = answering(foundNow.current);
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
      ...(forward !== undefined && forward !== null ? { forward } : {}),
      ...(inReplyTo !== undefined && inReplyTo !== null ? { inReplyTo } : {}),
      ...(fromAlias ? { from: fromAlias } : {}),
    };
    // The message it answers or passes on can't be named any more (see ComposeStart).
    if (kind === "forward" && lost) {
      setError(
        "Uncloud re-synced your mail while you were writing and can’t find the message you’re forwarding. Copy what you’ve written, close this, and forward the message again.",
      );
      return;
    }
    if (
      (kind === "reply" || kind === "replyAll") &&
      lost &&
      !window.confirm(
        "Uncloud re-synced your mail while you were writing, so this reply can’t be added to its conversation. Send it as a new message?",
      )
    )
      return;
    if (draft.to.length + draft.cc.length + draft.bcc.length === 0) {
      setError("Add someone to send it to.");
      return;
    }
    if (attached.some((each) => !each.upload && !each.problem)) {
      setError("Wait for the attachments to finish uploading.");
      return;
    }
    if (attached.some((each) => each.problem)) {
      setError("Remove the attachments that didn’t upload, or add them again.");
      return;
    }
    if (!draft.subject && !window.confirm("Send it without a subject?")) return;
    setBusy(true);
    setSending(true);
    // Kept as it goes, so a send that can't go comes back as it was, or waits in Drafts, whatever happens to this page
    // meanwhile; and so what goes is what the host has. Then nothing more is kept here.
    const ready = await save(true);
    if (!ready || !draftId.current) {
      setBusy(false);
      setSending(false);
      setError(keepFailure.current || "Couldn’t send that message.");
      return;
    }
    finished.current = true;
    window.clearTimeout(timer.current);
    onSend({ ...draft, draft: draftId.current });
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

  // What a forward passes on, as it was started, or as its draft was opened again: the host reads them then.
  const passing =
    kind !== "forward" ? [] : answered ? answered.attachments.map((each) => each.name) : (kept?.passing ?? []);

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
        void close();
      }}
    >
      <form className="side-sheet-body" onSubmit={(event) => void send(event)} onKeyDown={keys}>
        <div className="dialog-header">
          <h2 id="mail-compose-title">{TITLES[kind]}</h2>
          <button type="button" className="icon-button" aria-label="Close" onClick={() => void close()}>
            <X size={20} />
          </button>
        </div>
        <div className="mail-compose-field">
          <label htmlFor="mail-compose-from">From</label>
          <select
            id="mail-compose-from"
            className="path-input"
            value={`${account} ${from}`}
            onChange={(event) => {
              // An account's id, then the address: an address has no spaces in it.
              const [id, ...rest] = event.target.value.split(" ");
              choose(id, rest.join(" "));
            }}
          >
            {accounts.map((each) => {
              const options = sendsFrom(each).map((address) => (
                <option key={address} value={`${each.id} ${address}`}>
                  {address}
                </option>
              ));
              return grouped ? (
                <optgroup key={each.id} label={each.address}>
                  {options}
                </optgroup>
              ) : (
                <Fragment key={each.id}>{options}</Fragment>
              );
            })}
          </select>
        </div>
        <MailAddressField
          id="mail-compose-to"
          label="To"
          value={to}
          onChange={setTo}
          onSignedOut={onSignedOut}
          extra={
            !copies && (
              <button type="button" className="link-button" onClick={() => setCopies(true)}>
                Cc, Bcc
              </button>
            )
          }
        />
        {copies && <MailAddressField id="mail-compose-cc" label="Cc" value={cc} onChange={setCc} onSignedOut={onSignedOut} />}
        {copies && <MailAddressField id="mail-compose-bcc" label="Bcc" value={bcc} onChange={setBcc} onSignedOut={onSignedOut} />}
        {field("mail-compose-subject", "Subject", subject, setSubject)}
        {lost && (
          <p className="field-help" role="status">
            Uncloud re-synced your mail, so it can’t tell which message this replies to. What you’ve written is
            still here.
          </p>
        )}
        <MailEditor
          ref={editor}
          initial={initial}
          initialHtml={kept?.html ? kept.html : undefined}
          label="Message"
          onFiles={attach}
          onChange={changed}
          signature={{
            available: signatureFor(accounts.find((each) => each.id === account), from) !== null,
            onToggle: toggleSignature,
          }}
        />
        {passing.length > 0 && (
          <p className="field-help">
            Its attachments are included: {passing.map((name) => name ?? "an attachment").join(", ")}.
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
                  aria-label={`Remove ${each.name}`}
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
            {sending ? <LoaderCircle className="spin" size={16} /> : <Send size={16} />}
            {sending ? "Sending…" : "Send"}
          </button>
          <button type="button" className="button secondary" disabled={busy} onClick={() => picker.current?.click()}>
            <Paperclip size={16} />
            Attach
          </button>
          <button type="button" className="button secondary" disabled={busy} onClick={() => void discard()}>
            <Trash2 size={16} />
            Discard
          </button>
          <span className="mail-compose-kept muted" aria-live="polite">
            {keptState === "saving"
              ? "Saving…"
              : keptState === "saved"
                ? "Saved to Drafts"
                : keptState === "failed"
                  ? "Not saved yet"
                  : ""}
          </span>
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
