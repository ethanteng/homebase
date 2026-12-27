import { Fragment, useEffect, useId, useLayoutEffect, useRef, useState, useSyncExternalStore } from "react";
import type { KeyboardEvent as KeyPress } from "react";
import { createPortal } from "react-dom";
import { Check, Clock, Copy, Ellipsis, Maximize2, SendHorizontal, Square, Unplug, X } from "lucide-react";
import { SignedOutError } from "./api";
import { dayOf, timeWords } from "./calendarTime";
import { ClawText, clawWords } from "./ClawText";
import { dayName } from "./days";
import { CANT } from "./homeRead";
import type { WidgetProps } from "./HomeWidgets";
import Menu, { MenuItem } from "./Menu";
import { answering, asked, clawConversation, doingWords, newClawCode } from "./openClawApi";
import type { ClawConversation, ClawMessage, ClawState } from "./openClawApi";
import Sheet from "./Sheet";

export const Mark = () => <span className="claw-mark" aria-hidden="true">O</span>;

const dayAt = (moment: string) => dayOf(new Date(moment));

const away = ({ link }: ClawState) => {
  if (!link || link.here) return null;
  const day = dayName(dayAt(link.seenAt));
  const when = day === "Today" ? timeWords(new Date(link.seenAt)) : day;
  return <span className="claw-away">Not connected<span> since {when}</span></span>;
};

/** Somebody's own OpenClaw on their Home (docs/openclaw.md): the conversation, or the last of it where there's less room. */
export function OpenClawWidget({ size, facts }: WidgetProps) {
  const conversation = clawConversation(facts.userId);
  conversation.onSignedOut = facts.onSignedOut;
  const state = useSyncExternalStore(conversation.subscribe, conversation.get);
  const [connecting, setConnecting] = useState(false);
  const id = useId();
  const opened = useRef<HTMLButtonElement>(null);
  const { link, read, failed, beside } = state;
  // Connected while its commands were being shown, which is what they were for.
  useEffect(() => {
    if (link) setConnecting(false);
  }, [link]);
  useEffect(() => () => {
    if (conversation.get().beside === id) conversation.openBeside(null);
  }, [conversation, id]);

  return (
    <div className={`home-card home-claw ${size}`}>
      <div className="claw-head">
        <h2><Mark />OpenClaw</h2>
        {away(state)}
        {link && (
          <button
            ref={opened} type="button" className="icon-button" aria-label="Open OpenClaw at the side" title="Open at the side"
            aria-expanded={beside === id} onClick={() => conversation.openBeside(beside === id ? null : id)}
          >
            <Maximize2 size={18} aria-hidden="true" />
          </button>
        )}
      </div>
      {!read ? (
        <p className="claw-none">{failed && CANT}</p>
      ) : !link ? (
        <div className="linc-connect"><button type="button" onClick={() => setConnecting(true)}>Connect</button></div>
      ) : size === "large" ? (
        <>
          <Conversation conversation={conversation} state={state} />
          <Composer conversation={conversation} state={state} />
        </>
      ) : (
        <>
          <Latest state={state} onOpen={() => conversation.openBeside(id)} />
          <Composer conversation={conversation} state={state} />
        </>
      )}
      {connecting && !link && <Connect onClose={() => setConnecting(false)} onSignedOut={facts.onSignedOut} />}
      {beside === id && link && createPortal(
        <Side
          conversation={conversation} state={state}
          onClose={() => {
            conversation.openBeside(null);
            opened.current?.focus();
          }}
        />,
        document.body,
      )}
    </div>
  );
}

/** The last thing there is to know, in the two lines a short card has. */
function Latest({ state, onOpen }: { state: ClawState; onOpen: () => void }) {
  const { messages } = state;
  if (asked(state))
    return (
      <div className="claw-latest asking">
        <p>OpenClaw wants to run a command.</p>
        <button type="button" onClick={onOpen}>Look at it</button>
      </div>
    );
  if (!state.link?.here && messages.some(queued))
    return (
      <div className="claw-latest asking">
        <p>Messages queued</p>
        <button type="button" onClick={onOpen}>View queue</button>
      </div>
    );
  const last = messages.filter((each) => each.kind !== "ask" && (each.kind === "mine" || each.text)).at(-1);
  const now = answering(state);
  if (now && last?.state !== "writing") {
    const doing = messages.filter((each) => each.state === "writing").at(-1)?.doing;
    return <p className="claw-latest quiet" role="status">{now.state === "stopping" ? "Stopping…" : doingWords(doing)}</p>;
  }
  if (!last) return <p className="claw-latest" />;
  if (last.kind === "mine") return <p className="claw-latest quiet">{noteFor(last, state) ?? clawWords(last.text)}</p>;
  return <p className="claw-latest">{clawWords(last.text)}</p>;
}

const waits = (each: ClawMessage) => each.kind === "ask" && each.state === "waiting";
const queued = (each: ClawMessage) => each.kind === "mine" && each.state === "waiting";

/** What there is to say about something they sent, or null while there's nothing. */
function noteFor({ state }: ClawMessage, { link }: ClawState): string | null {
  switch (state) {
    case "waiting": return link?.here ? null : "Sends when it’s back";
    case "stopping": return "Stopping…";
    case "stopped": return "Stopped";
    case "failed": return "OpenClaw couldn’t answer";
    // It may have done some of what it was asked, so it's never sent again by itself.
    case "interrupted": return "Cut off before it finished";
    case "unsent": return "Not sent";
    default: return null;
  }
}

const sizeOf = (element: HTMLElement) => `${element.clientWidth} ${element.clientHeight}`;

function Conversation({ conversation, state, days = false }: { conversation: ClawConversation; state: ClawState; days?: boolean }) {
  const { messages, link, more } = state;
  const list = useRef<HTMLDivElement>(null);
  const atEnd = useRef(true);
  /** The size it had when it was last put at the end. */
  const size = useRef("");
  const before = useRef<{ first: string | undefined; height: number }>({ first: undefined, height: 0 });
  // It stays at the end as more is said, unless they've gone up to read, and where they were when there's more above.
  useLayoutEffect(() => {
    const element = list.current;
    if (!element) return;
    const first = messages[0]?.id;
    if (atEnd.current) element.scrollTop = element.scrollHeight;
    else if (before.current.first !== first) element.scrollTop += element.scrollHeight - before.current.height;
    before.current = { first, height: element.scrollHeight };
  }, [messages, link]);
  useEffect(() => {
    const element = list.current;
    if (!element || typeof ResizeObserver === "undefined") return;
    // As the window changes, or the field below grows with what's typed.
    const watching = new ResizeObserver(() => {
      size.current = sizeOf(element);
      if (atEnd.current) element.scrollTop = element.scrollHeight;
    });
    watching.observe(element);
    return () => watching.disconnect();
  }, []);

  // A whole answer is said once to a screen reader, not a word at a time.
  const [said, setSaid] = useState("");
  const heard = useRef<number | null>(null);
  useEffect(() => {
    const latest = messages.filter((each) => each.kind === "ask" || (each.kind === "reply" && each.state === "done")).at(-1);
    if (heard.current !== null && latest && latest.number > heard.current)
      setSaid(latest.kind === "ask" ? `OpenClaw wants to run ${latest.text}` : clawWords(latest.text));
    heard.current = Math.max(heard.current ?? 0, latest?.number ?? 0);
  }, [messages]);

  const now = answering(state);
  const writing = messages.filter((each) => each.state === "writing").at(-1);
  const actionable = (each: ClawMessage) => waits(each) || (!link?.here && queued(each));
  let day = "";
  return (
    <div
      className="claw-said" ref={list} role="group" aria-label="Conversation" tabIndex={0}
      onScroll={({ currentTarget: at }) => {
        // One that's changing size moves without anybody having scrolled it.
        if (size.current && size.current !== sizeOf(at)) return;
        atEnd.current = at.scrollHeight - at.scrollTop - at.clientHeight < 24;
      }}
    >
      <p className="sr-only" role="status">{said}</p>
      <div className="claw-space" />
      {days && more && <button type="button" className="claw-earlier" onClick={() => void conversation.earlier()}>Earlier messages</button>}
      {[...messages.filter((each) => !actionable(each)), ...messages.filter(actionable)].map((each) => {
        const its = dayAt(each.at);
        const starts = days && its !== day;
        day = its;
        return (
          <Fragment key={each.id}>
            {starts && <div className="claw-day"><span>{dayName(its)}</span></div>}
            <Message message={each} conversation={conversation} state={state} />
          </Fragment>
        );
      })}
      {now && now.state !== "stopping" && !writing?.text && !asked(state) && <p className="claw-note">{doingWords(writing?.doing)}</p>}
    </div>
  );
}

function Message({ message, conversation, state }: { message: ClawMessage; conversation: ClawConversation; state: ClawState }) {
  if (message.kind === "mine") {
    const note = noteFor(message, state);
    // The one it's about to answer is only waiting for a moment, and Stop takes that one back.
    const cancels = queued(message) && answering(state)?.id !== message.id;
    return (
      <div className="claw-mine">
        <p><span className="sr-only">You: </span>{message.text}</p>
        {(note || cancels) && (
          <span className="claw-note">
            {note && <>{queued(message) && <Clock size={14} aria-hidden="true" />}{note}</>}
            {cancels && (
              <button type="button" className="link-button" onClick={() => void conversation.stop(message.id)}>Cancel message</button>
            )}
          </span>
        )}
      </div>
    );
  }
  if (message.kind === "reply") return message.text ? <div className="claw-reply"><ClawText text={message.text} /></div> : null;
  return <Ask message={message} name={state.link?.name ?? "that computer"} onDecide={(allow) => conversation.decide(message.id, allow)} />;
}

const approvalStatus: Partial<Record<ClawMessage["state"], string>> = {
  allowing: "Confirming approval…",
  denying: "Confirming denial…",
  allowed: "Allowed",
  denied: "Not allowed",
  expired: "Not run",
  unconfirmed: "Outcome unconfirmed",
};

/** A command it won't run until they say, all of it, as it would be run. */
function Ask({ message, name, onDecide }: { message: ClawMessage; name: string; onDecide: (allow: boolean) => Promise<boolean> }) {
  const [busy, setBusy] = useState(false);
  const decide = async (allow: boolean) => {
    setBusy(true);
    await onDecide(allow);
    setBusy(false);
  };
  const asks = waits(message);
  const title = asks ? `Run this on ${name}?` : approvalStatus[message.state] ?? "Outcome unconfirmed";
  return (
    <div className={`claw-ask${asks ? "" : " answered"}`} role="group" aria-label={title}>
      <strong>{title}</strong>
      <pre><code>{message.text}</code></pre>
      {asks && message.folder && <span className="claw-note">in {message.folder}</span>}
      {asks && (
        <div>
          <button type="button" className="button primary" disabled={busy} onClick={() => void decide(true)}>Allow once</button>
          <button type="button" className="button secondary" disabled={busy} onClick={() => void decide(false)}>Don’t allow</button>
        </div>
      )}
    </div>
  );
}

function Composer({ conversation, state }: { conversation: ClawConversation; state: ClawState }) {
  const field = useRef<HTMLTextAreaElement>(null);
  const { draft, sending, problem } = state;
  const now = answering(state);
  useLayoutEffect(() => {
    const element = field.current;
    if (!element) return;
    // As tall as what's in it, up to what the styles allow.
    element.style.height = "auto";
    element.style.height = `${element.scrollHeight}px`;
  }, [draft]);
  const press = (event: KeyPress) => {
    // Enter also finishes a word being put together in some languages, which isn't sending it.
    if (event.key !== "Enter" || event.shiftKey || event.nativeEvent.isComposing) return;
    event.preventDefault();
    void conversation.send();
  };
  // What it's waiting for then is an answer.
  const stop = now && !draft.trim() && !asked(state);
  return (
    <form
      className="claw-compose"
      onSubmit={(event) => {
        event.preventDefault();
        void conversation.send();
      }}
    >
      {problem && <p className="claw-problem" role="alert">{problem}</p>}
      <div className="claw-field">
        <textarea
          ref={field} rows={1} value={draft} maxLength={20_000} aria-label="Message OpenClaw" placeholder="Message OpenClaw"
          onChange={(event) => conversation.type(event.target.value)} onKeyDown={press}
        />
        {stop ? (
          <button key="stop" type="button" className="icon-button" aria-label="Stop" title="Stop" disabled={now.state === "stopping"} onClick={() => void conversation.stop(now.id)}>
            <Square size={14} strokeWidth={2.5} aria-hidden="true" />
          </button>
        ) : (
          <button key="send" type="submit" className="icon-button" aria-label="Send" title="Send" disabled={sending || !draft.trim()}>
            <SendHorizontal size={18} aria-hidden="true" />
          </button>
        )}
      </div>
    </form>
  );
}

/** All of the conversation, at the side of the page, which can still be used. */
function Side({ conversation, state, onClose }: { conversation: ClawConversation; state: ClawState; onClose: () => void }) {
  const element = useRef<HTMLElement>(null);
  const titled = useId();
  const [leaving, setLeaving] = useState(false);
  useEffect(() => element.current?.querySelector("textarea")?.focus(), []);
  const disconnect = async () => {
    if (await conversation.disconnect()) onClose();
    else setLeaving(false);
  };
  return (
    <section
      ref={element} className="claw-side" role="dialog" aria-labelledby={titled}
      onKeyDown={(event) => { if (event.key === "Escape" && !event.nativeEvent.isComposing) onClose(); }}
    >
      <div className="claw-side-head">
        <Mark />
        <h2 id={titled}>OpenClaw</h2>
        {away(state)}
        <Menu label="More" trigger={<Ellipsis size={20} aria-hidden="true" />}>
          <MenuItem icon={<Unplug size={18} aria-hidden="true" />} onClick={() => setLeaving(true)}>Disconnect</MenuItem>
        </Menu>
        <button type="button" className="icon-button" aria-label="Close" onClick={onClose}><X size={20} aria-hidden="true" /></button>
      </div>
      <Conversation conversation={conversation} state={state} days />
      {leaving ? (
        <div className="claw-leave" role="group" aria-label="Disconnect OpenClaw">
          <p>Disconnect {state.link?.name ?? "OpenClaw"}?</p>
          <button type="button" className="button secondary" onClick={() => setLeaving(false)}>Cancel</button>
          <button type="button" className="button primary" autoFocus onClick={() => void disconnect()}>Disconnect</button>
        </div>
      ) : <Composer conversation={conversation} state={state} />}
    </section>
  );
}

/** What to run on the computer OpenClaw is on, with a code that's good for one connection. */
function Connect({ onClose, onSignedOut }: { onClose: () => void; onSignedOut: () => void }) {
  const [made, setMade] = useState<{ code: string; expires: string; address: string } | null>(null);
  const [tries, setTries] = useState(0);
  const [problem, setProblem] = useState("");
  const [over, setOver] = useState(false);
  const [copied, setCopied] = useState(false);
  const shown = useRef<HTMLPreElement>(null);
  const latest = useRef(onSignedOut);
  latest.current = onSignedOut;
  useEffect(() => {
    let gone = false;
    let timer = 0;
    setMade(null);
    setOver(false);
    setProblem("");
    newClawCode().then(
      (code) => {
        if (gone) return;
        setMade(code);
        // By how long it lasts, as this computer's clock may not agree with the host's.
        timer = window.setTimeout(() => setOver(true), 10 * 60_000);
      },
      (failure: unknown) => {
        if (gone) return;
        if (failure instanceof SignedOutError) latest.current();
        else setProblem(failure instanceof Error ? failure.message : "Uncloud didn’t answer.");
      },
    );
    return () => {
      gone = true;
      window.clearTimeout(timer);
    };
  }, [tries]);
  useEffect(() => {
    if (!copied) return;
    const timer = window.setTimeout(() => setCopied(false), 2500);
    return () => window.clearTimeout(timer);
  }, [copied]);

  const shellQuote = (value: string) => "'" + value.replaceAll("'", "'\\''") + "'";
  const commands = made && [
    `curl -fsS --proto '=https' -o uncloud.tgz ${shellQuote(made.address + "/openclaw/uncloud.tgz")} &&`,
    "openclaw plugins install --force ./uncloud.tgz &&",
    `openclaw channels add --channel uncloud \\\n  --url ${shellQuote(made.address)} --code ${shellQuote(made.code)}`,
  ].join("\n");
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(`${commands}\n`);
      setCopied(true);
    } catch {
      // No clipboard here, as over plain HTTP: it's selected instead, to copy by hand.
      if (shown.current) window.getSelection()?.selectAllChildren(shown.current);
    }
  };
  return (
    <Sheet title="Connect OpenClaw" onClose={onClose}>
      <div className="claw-connect">
        <p>Run this on the computer OpenClaw is on.</p>
        <pre ref={shown} className={over ? "over" : undefined}><code>{commands ?? "\n\n\n"}</code></pre>
        <div>
          <span role="status">
            {problem || (over ? "The code has run out." : made && <><Clock size={18} aria-hidden="true" />Waiting for OpenClaw. The code works for 10 minutes.</>)}
          </span>
          {over || problem ? (
            <button type="button" className="button primary" onClick={() => setTries(tries + 1)}>{over ? "Get a new code" : "Try again"}</button>
          ) : (
            <button type="button" className="button primary" disabled={!made} onClick={() => void copy()}>
              {copied ? <Check size={18} aria-hidden="true" /> : <Copy size={18} aria-hidden="true" />}
              {copied ? "Copied" : "Copy"}
            </button>
          )}
        </div>
      </div>
    </Sheet>
  );
}
