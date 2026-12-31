import { useCallback, useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";
import { Check, Copy, KeyRound, Link2Off, LoaderCircle, LogOut, MessagesSquare, RefreshCw, Share, X } from "lucide-react";
import { api, ProblemError, SignedOutError } from "./api";
import type { ChatJoined, ChatJoinInfo, ChatMe } from "./chatApi";
import Chat from "./Chat";
import { CopyLink } from "./ChatInvite";
import Credit from "./Credit";
import { StatusLine } from "./Settings";
import PublicFrame from "./PublicFrame";
import type { GuestRoute } from "./chatGuestRoute";

/** The conversation Chat opens with, which an account joining by invitation should land on. */
const LAST_OPEN = "uncloud.chat.open";
/** The channel a guest is on their way to, which their page opens itself, and not only its list, on a phone. */
const ARRIVING = "uncloud.chat.arriving";

/** Leaving for another page, in place of this one in the history. Kept here so tests can see where it goes. */
export const navigation = { replace: (url: string) => window.location.replace(url) };

function Frame({ actions, wide = false, children }: { actions?: ReactNode; wide?: boolean; children: ReactNode }) {
  return (
    <PublicFrame
      actions={actions}
      className={wide ? "chat-guest-shell chat-guest-shell-wide" : "chat-guest-shell"}
      content={wide ? "main-content mail-content chat-content" : undefined}
      footer={<Credit>Chat by</Credit>}
    >
      {children}
    </PublicFrame>
  );
}

function Card({ icon, title, children }: { icon: ReactNode; title: string; children: ReactNode }) {
  return (
    <div className="empty-state chat-guest-card">
      {icon}
      <h1>{title}</h1>
      {children}
    </div>
  );
}

function Loading({ label }: { label: string }) {
  return (
    <div className="file-loading" role="status">
      <LoaderCircle className="spin" size={24} />
      {label}
    </div>
  );
}

/**
 * Chat for somebody without an account (docs/chat.md, Guests), at /c: the page an invitation opens,
 * where they say what to call them and join, and are shown a link of their own to keep; coming back
 * by that link, or by the email they gave; and their channels. The rest of Uncloud isn't here, and nothing on these pages leads to it.
 */
export default function ChatGuestPage({ route }: { route: GuestRoute }) {
  if (route.page === "join") return <Join token={route.token} />;
  if (route.page === "back") return <Back token={route.token} />;
  return <Home />;
}

function Join({ token }: { token: string }) {
  const [info, setInfo] = useState<ChatJoinInfo | null>(null);
  const [failure, setFailure] = useState("");
  const [name, setName] = useState("");
  const [email, setEmail] = useState("");
  const [before, setBefore] = useState(false);
  const [joined, setJoined] = useState<ChatJoined | null>(null);
  const joining = useRef(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  useEffect(() => {
    document.title = "Join a chat · Uncloud";
    const controller = new AbortController();
    api<ChatJoinInfo>(`/chat/join/${encodeURIComponent(token)}`, { signal: controller.signal })
      .then(setInfo)
      .catch((error: unknown) => {
        if (!controller.signal.aborted) setFailure(error instanceof Error ? error.message : "Uncloud didn’t respond.");
      });
    return () => controller.abort();
  }, [token]);

  // An account goes to Chat in Uncloud, opened on the channel; a guest to their own Chat here.
  const arrive = useCallback((conversation: string, guest: boolean) => {
    try {
      window.localStorage.setItem(LAST_OPEN, conversation);
      if (guest) window.sessionStorage.setItem(ARRIVING, conversation);
    } catch {
      // A browser that keeps nothing opens on the list instead.
    }
    navigation.replace(guest ? "/c" : "/?chat");
  }, []);

  async function join() {
    if (joining.current) return;
    joining.current = true;
    setBusy(true);
    setProblem("");
    try {
      const answer = await api<ChatJoined>(`/chat/join/${encodeURIComponent(token)}`, {
        method: "POST",
        body: JSON.stringify(info?.account || info?.guest ? {} : { name, email: email.trim() || null }),
      });
      if (answer.link) setJoined(answer);
      else arrive(answer.conversation, answer.guest);
    } catch (error) {
      setProblem(error instanceof Error ? error.message : "Uncloud couldn’t do that.");
      joining.current = false;
      setBusy(false);
    }
  }

  /** Back as who they were. Asked into this channel since, they join it too; its invitation closed, they have their others. */
  async function cameBack(account: boolean) {
    try {
      const answer = await api<ChatJoined>(`/chat/join/${encodeURIComponent(token)}`, { method: "POST", body: "{}" });
      arrive(answer.conversation, answer.guest);
    } catch (error) {
      if (!(error instanceof ProblemError) || error.status !== 404) throw error;
      navigation.replace(account ? "/?chat" : "/c");
    }
  }

  if (before)
    return (
      <Frame>
        <ComeBack
          open={info?.channel.name ? `Open #${info.channel.name}` : "Open Chat"}
          onBack={cameBack}
          other={info ? { label: "Join as someone new", act: () => setBefore(false) } : undefined}
        />
      </Frame>
    );
  if (failure)
    return (
      <Frame>
        <Card icon={<Link2Off size={36} />} title="This invitation doesn’t work">
          <p>{failure}</p>
          <button type="button" className="chat-guest-other" onClick={() => setBefore(true)}>
            I’ve been here before
          </button>
        </Card>
      </Frame>
    );
  if (!info)
    return (
      <Frame>
        <Loading label="Opening…" />
      </Frame>
    );

  const channel = `#${info.channel.name ?? "a channel"}`;
  if (joined?.link)
    return (
      <Frame>
        <SaveLink
          link={joined.link}
          reachable={joined.reachable ?? true}
          open={`Open ${channel}`}
          onOpen={() => arrive(joined.conversation, joined.guest)}
        />
      </Frame>
    );
  return (
    <Frame>
      <Card icon={<MessagesSquare size={36} />} title={info.joined ? `You’re in ${channel}` : `Join ${channel}`}>
        {!info.joined && <p>{info.from ? `${info.from} invited you to chat.` : "You’ve been invited to chat."}</p>}
        {info.channel.topic && <p className="muted">{info.channel.topic}</p>}
        {info.joined ? (
          <button type="button" className="button primary" onClick={() => arrive(info.channel.id, !info.account)}>
            Open {channel}
          </button>
        ) : info.account ? (
          <>
            <p className="muted">You’re signed in to Uncloud as {info.account}, so you’ll join as yourself.</p>
            <button type="button" className="button primary" disabled={busy} onClick={() => void join()}>
              Join as {info.account}
            </button>
          </>
        ) : info.guest ? (
          <>
            <p className="muted">You’ll join as {info.guest}, the name you gave before.</p>
            <button type="button" className="button primary" disabled={busy} onClick={() => void join()}>
              Join
            </button>
          </>
        ) : (
          <form
            className="chat-guest-form"
            onSubmit={(event) => {
              event.preventDefault();
              void join();
            }}
          >
            <label className="rename-label" htmlFor="chat-guest-name">
              What should people call you?
            </label>
            <input
              id="chat-guest-name"
              className="path-input"
              value={name}
              maxLength={60}
              autoComplete="name"
              autoFocus
              disabled={busy}
              onChange={(event) => setName(event.target.value)}
            />
            <label className="rename-label" htmlFor="chat-guest-email">
              Email <span className="chat-guest-optional">(optional)</span>
            </label>
            <input
              id="chat-guest-email"
              className="path-input"
              type="email"
              value={email}
              maxLength={254}
              autoComplete="email"
              aria-describedby="chat-guest-email-why"
              disabled={busy}
              onChange={(event) => setEmail(event.target.value)}
            />
            <p id="chat-guest-email-why" className="muted">
              Use it to come back on any device. Anyone who knows this email address can sign in as you.
              Uncloud won’t email you. Only a host administrator can turn off email sign-in later.
            </p>
            <button type="submit" className="button primary" disabled={busy || name.trim() === ""}>
              Join {channel}
            </button>
            <button type="button" className="chat-guest-other" disabled={busy} onClick={() => setBefore(true)}>
              I’ve been here before
            </button>
          </form>
        )}
        {problem && (
          <p className="error-message" role="alert">
            {problem}
          </p>
        )}
      </Card>
    </Frame>
  );
}

/**
 * A new guest's own link to come back by (docs/chat.md, Coming back), shown once before their channel,
 * since it's easy to miss afterward. It stays under Your link.
 */
function SaveLink({ link, reachable, open, onOpen }: { link: string; reachable: boolean; open: string; onOpen: () => void }) {
  const [copied, setCopied] = useState(false);
  return (
    <Card icon={<KeyRound size={36} />} title="Save your link">
      <p>Use it to come back to this conversation from any device. Keep it to yourself.</p>
      <div className="chat-guest-form">
        <input
          className="path-input chat-guest-link"
          readOnly
          value={link}
          aria-label="Your personal link"
          onFocus={(event) => event.target.select()}
          onClick={(event) => event.currentTarget.select()}
        />
        <div className="chat-guest-keep">
          {typeof navigator.share === "function" && (
            <button
              type="button"
              className="button secondary"
              // Closing the share sheet without choosing anything isn't a problem to report.
              onClick={() => void navigator.share({ url: link }).catch(() => {})}
            >
              <Share size={16} />
              Share
            </button>
          )}
          <button
            type="button"
            className="button secondary"
            onClick={() =>
              void navigator.clipboard?.writeText(link).then(
                () => setCopied(true),
                () => setCopied(false),
              )
            }
          >
            {copied ? <Check size={16} /> : <Copy size={16} />}
            {copied ? "Copied" : "Copy"}
          </button>
        </div>
        {!reachable && <p className="muted">For now, this link works only on the same network as this Uncloud.</p>}
        <button type="button" className="button primary" onClick={onOpen}>
          {open}
        </button>
      </div>
    </Card>
  );
}

/** Coming back by the email a guest gave when they joined (docs/chat.md, Coming back), which is all it takes. */
function ComeBack({
  open,
  onBack,
  other,
  children,
}: {
  open: string;
  onBack: (account: boolean) => Promise<void> | void;
  other?: { label: string; act: () => void };
  children?: ReactNode;
}) {
  const [email, setEmail] = useState("");
  const [signedIn, setSignedIn] = useState<{ account: boolean } | null>(null);
  const returning = useRef(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  async function comeBack() {
    if (returning.current) return;
    returning.current = true;
    setBusy(true);
    setProblem("");
    try {
      let identity = signedIn;
      if (identity === null) {
        const back = await api<{ account: string | null }>("/chat/back", { method: "POST", body: JSON.stringify({ email }) });
        identity = { account: back.account !== null };
        setSignedIn(identity);
      }
      // Retry opening the channel with the session already issued if that step fails.
      await onBack(identity.account);
    } catch (error) {
      setProblem(error instanceof Error ? error.message : "Uncloud couldn’t do that.");
      returning.current = false;
      setBusy(false);
    }
  }

  return (
    <Card icon={<MessagesSquare size={36} />} title="Welcome back">
      <form
        className="chat-guest-form"
        onSubmit={(event) => {
          event.preventDefault();
          void comeBack();
        }}
      >
        {signedIn === null && (
          <>
            <label className="rename-label" htmlFor="chat-back-email">
              Your email
            </label>
            <input
              id="chat-back-email"
              className="path-input"
              type="email"
              value={email}
              maxLength={254}
              autoComplete="email"
              autoFocus
              disabled={busy}
              aria-invalid={problem !== ""}
              aria-describedby={problem ? "chat-back-problem" : undefined}
              onChange={(event) => setEmail(event.target.value)}
            />
          </>
        )}
        {problem && (
          <p id="chat-back-problem" className="chat-guest-problem" role="alert">
            {problem}
          </p>
        )}
        <button type="submit" className="button primary" disabled={busy || (signedIn === null && email.trim() === "")}>
          {signedIn && problem ? "Try again" : open}
        </button>
        {other && signedIn === null && (
          <button type="button" className="chat-guest-other" disabled={busy} onClick={other.act}>
            {other.label}
          </button>
        )}
      </form>
      {children}
    </Card>
  );
}

function Back({ token }: { token: string }) {
  const [failure, setFailure] = useState<{ words: string; gone: boolean } | null>(null);
  const [byEmail, setByEmail] = useState(false);
  // Once, though React may run this twice while developing: each run would sign in again.
  const asked = useRef(false);

  useEffect(() => {
    document.title = "Chat · Uncloud";
    if (asked.current) return;
    asked.current = true;
    api<{ name: string | null; account: string | null }>(`/chat/back/${encodeURIComponent(token)}`, { method: "POST" })
      // The link is the whole of the key, so it doesn't stay in the address bar or the history. Somebody signed in to
      // Uncloud on this browser has their chat there, and isn't made the guest.
      .then((back) => navigation.replace(back.account ? "/?chat" : "/c"))
      .catch((error: unknown) =>
        setFailure({
          words: error instanceof Error ? error.message : "Uncloud didn’t respond.",
          gone: error instanceof ProblemError && error.status === 404 && error.type === "urn:uncloud:chat:unknown-personal-link",
        }),
      );
  }, [token]);

  return (
    <Frame>
      {byEmail ? (
        <ComeBack open="Open Chat" onBack={(account) => navigation.replace(account ? "/?chat" : "/c")} />
      ) : failure ? (
        <Card icon={<Link2Off size={36} />} title="This link doesn’t work">
          <p>{failure.words}</p>
          {/* Replaced, most likely: the email they gave still works. No help when Uncloud isn't answering. */}
          {failure.gone && (
            <button type="button" className="chat-guest-other" onClick={() => setByEmail(true)}>
              Use your email instead
            </button>
          )}
        </Card>
      ) : (
        <Loading label="Signing you in…" />
      )}
    </Frame>
  );
}

function Home() {
  const [me, setMe] = useState<ChatMe | null>(null);
  const [out, setOut] = useState(false);
  const [failure, setFailure] = useState("");
  const [showingLink, setShowingLink] = useState(false);
  const [opening, setOpening] = useState(() => {
    try {
      return window.sessionStorage.getItem(ARRIVING);
    } catch {
      return null;
    }
  });
  const opened = useCallback(() => {
    setOpening(null);
    try {
      window.sessionStorage.removeItem(ARRIVING);
    } catch {
      // Nothing was kept, then.
    }
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    api<ChatMe>("/chat/me", { signal: controller.signal })
      .then(setMe)
      .catch((error: unknown) => {
        if (controller.signal.aborted) return;
        if (error instanceof SignedOutError) setOut(true);
        else setFailure(error instanceof Error ? error.message : "Uncloud didn’t respond.");
      });
    return () => controller.abort();
  }, []);

  const signedOut = useCallback(() => {
    setMe(null);
    setOut(true);
  }, []);
  const attention = useCallback((count: number) => {
    document.title = count > 0 ? `(${count.toLocaleString()}) Chat · Uncloud` : "Chat · Uncloud";
  }, []);

  if (out)
    return (
      <Frame>
        {/* The whole page again, so the chat behind it starts as whoever came back. */}
        <ComeBack open="Open Chat" onBack={(account) => navigation.replace(account ? "/?chat" : "/c")}>
          <p className="muted">Or open your invitation or personal link.</p>
        </ComeBack>
      </Frame>
    );
  if (failure)
    return (
      <Frame>
        <Card icon={<Link2Off size={36} />} title="Chat isn’t responding">
          <p>{failure}</p>
        </Card>
      </Frame>
    );
  if (!me)
    return (
      <Frame>
        <Loading label="Opening…" />
      </Frame>
    );
  if (me.kind === "account")
    return (
      <Frame>
        <Card icon={<MessagesSquare size={36} />} title="You’re signed in to Uncloud">
          <p>You’re signed in as {me.name}, so your chat is in Uncloud.</p>
          <a className="button primary" href="/?chat">
            Open Chat
          </a>
        </Card>
      </Frame>
    );

  return (
    <Frame
      wide
      actions={
        <button type="button" className="button secondary" aria-label="Your link" onClick={() => setShowingLink(true)}>
          <KeyRound size={16} />
          <span>Your link</span>
        </button>
      }
    >
      <Chat guest onSignedOut={signedOut} onAttention={attention} opening={opening} onOpened={opened} />
      {showingLink && <YourLink me={me} onChange={setMe} onClose={() => setShowingLink(false)} onSignedOut={signedOut} />}
    </Frame>
  );
}

/**
 * A guest's own link to come back by (docs/chat.md, Coming back): to copy for another device, to
 * replace when it's gone somewhere it shouldn't, and signing out of this browser.
 */
function YourLink({
  me,
  onChange,
  onClose,
  onSignedOut,
}: {
  me: Extract<ChatMe, { kind: "guest" }>;
  onChange: (me: ChatMe) => void;
  onClose: () => void;
  onSignedOut: () => void;
}) {
  const element = useRef<HTMLDialogElement>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  const [said, setSaid] = useState("");
  useEffect(() => {
    const dialog = element.current;
    if (dialog && !dialog.open) dialog.showModal();
  }, []);

  async function act(work: () => Promise<void>) {
    setBusy(true);
    setProblem("");
    try {
      await work();
    } catch (error) {
      if (error instanceof SignedOutError) return onSignedOut();
      setProblem(error instanceof ProblemError || error instanceof Error ? error.message : "Uncloud couldn’t do that.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <dialog ref={element} className="settings-dialog chat-dialog" aria-labelledby="chat-your-link" onClose={onClose}>
      <div className="dialog-header">
        <h2 id="chat-your-link">Your link</h2>
        <button type="button" className="icon-button" aria-label="Close" onClick={onClose}>
          <X size={20} />
        </button>
      </div>
      <div className="edit-body">
        <p>
          You’re here as <strong>{me.name}</strong>, a guest. Open this link to come back on another device, or if this
          browser forgets you. Keep it to yourself: whoever has it can sign in as you.
        </p>
        {me.link ? (
          <CopyLink url={me.link} label="Your personal link" />
        ) : (
          <p className="muted">This link can’t be shown again. If you didn’t save it, make a new one.</p>
        )}
        {!me.reachable && <StatusLine tone="info">For now, this link works only on the same network as this Uncloud.</StatusLine>}
        {said && <StatusLine tone="ok">{said}</StatusLine>}
        {problem && (
          <p className="error-message" role="alert">
            {problem}
          </p>
        )}
        <div className="edit-actions chat-details-actions">
          <button
            type="button"
            className="button secondary"
            disabled={busy}
            onClick={() => {
              if (!window.confirm("Make a new link? The one you have stops working, and you’re signed out everywhere but here."))
                return;
              void act(async () => {
                const fresh = await api<{ link: string; reachable: boolean }>("/chat/me/link", { method: "POST" });
                onChange({ ...me, link: fresh.link, reachable: fresh.reachable });
                setSaid("Here’s your new link. The old one doesn’t work any more.");
              });
            }}
          >
            <RefreshCw size={16} />
            Make a new link
          </button>
          <button
            type="button"
            className="button secondary"
            disabled={busy}
            onClick={() => {
              if (!window.confirm("Sign out of this browser? You can use your personal link to come back.")) return;
              void act(async () => {
                await api("/chat/me", { method: "DELETE" });
                onSignedOut();
              });
            }}
          >
            <LogOut size={16} />
            Sign out
          </button>
        </div>
      </div>
    </dialog>
  );
}
