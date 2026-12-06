import { useCallback, useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";
import { KeyRound, Link2Off, LoaderCircle, LogOut, MessagesSquare, Moon, RefreshCw, Sun, X } from "lucide-react";
import { api, ProblemError, SignedOutError } from "./api";
import type { ChatJoinInfo, ChatMe } from "./chatApi";
import Chat from "./Chat";
import { CopyLink } from "./ChatInvite";
import { StatusLine } from "./Settings";
import { useTheme } from "./theme";
import type { GuestRoute } from "./chatGuestRoute";

/** The conversation Chat opens with, which an account joining by invitation should land on. */
const LAST_OPEN = "uncloud.chat.open";

/** Leaving for another page, in place of this one in the history. Kept here so tests can see where it goes. */
export const navigation = { replace: (url: string) => window.location.replace(url) };


/** The logo, the theme switch, and whatever the page offers. Nothing leads into the rest of Uncloud. */
function Frame({ actions, wide = false, children }: { actions?: ReactNode; wide?: boolean; children: ReactNode }) {
  const { theme, toggle } = useTheme();
  const label = theme === "dark" ? "Switch to light theme" : "Switch to dark theme";
  return (
    <div className="app-shell shared-shell chat-guest-shell">
      <header className="app-header">
        <span className="brand">
          <img className="brand-mark" src="/uncloud.png" width="36" height="36" alt="" />
          <span className="brand-text">
            <span className="brand-name">uncloud</span>
          </span>
        </span>
        <div className="header-actions">
          {actions}
          <button className="round-button" onClick={toggle} aria-label={label} title={label}>
            {theme === "dark" ? <Sun size={20} /> : <Moon size={20} />}
          </button>
        </div>
      </header>
      <main>
        <div className={wide ? "main-content mail-content chat-content" : "main-content"}>{children}</div>
      </main>
    </div>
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
 * where they say what to call them and join; coming back by their own link; and their channels, with
 * that link to keep. The rest of Uncloud isn't here, and nothing on these pages leads to it.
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
    } catch {
      // A browser that keeps nothing opens on the list instead.
    }
    navigation.replace(guest ? "/c" : "/?chat");
  }, []);

  async function join() {
    setBusy(true);
    setProblem("");
    try {
      const joined = await api<{ conversation: string; guest: boolean }>(`/chat/join/${encodeURIComponent(token)}`, {
        method: "POST",
        body: JSON.stringify(info?.account || info?.guest ? {} : { name }),
      });
      arrive(joined.conversation, joined.guest);
    } catch (error) {
      setProblem(error instanceof Error ? error.message : "Uncloud couldn’t do that.");
      setBusy(false);
    }
  }

  if (failure)
    return (
      <Frame>
        <Card icon={<Link2Off size={36} />} title="This invitation doesn’t work">
          <p>{failure}</p>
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
  return (
    <Frame>
      <Card icon={<MessagesSquare size={36} />} title={info.joined ? `You’re in ${channel}` : `Join ${channel}`}>
        {!info.joined && (
          <p>
            {info.from ? `${info.from} invited you to chat in ${channel}.` : `You’ve been invited to chat in ${channel}.`}
            {info.channel.people > 0 &&
              ` ${info.channel.people.toLocaleString()} ${info.channel.people === 1 ? "person is" : "people are"} in it.`}
          </p>
        )}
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
              onChange={(event) => setName(event.target.value)}
            />
            <p className="muted">
              Everyone in {channel} will see it, marked as a guest. You don’t need an account, and you’ll get your own
              link to come back with.
            </p>
            <button type="submit" className="button primary" disabled={busy || name.trim() === ""}>
              Join {channel}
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

function Back({ token }: { token: string }) {
  const [failure, setFailure] = useState("");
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
      .catch((error: unknown) => setFailure(error instanceof Error ? error.message : "Uncloud didn’t respond."));
  }, [token]);

  return (
    <Frame>
      {failure ? (
        <Card icon={<Link2Off size={36} />} title="This link doesn’t work">
          <p>{failure}</p>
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
        <Card icon={<KeyRound size={36} />} title="You’re not signed in here">
          <p>Open the personal link you were given, or ask whoever invited you for a new invitation.</p>
        </Card>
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
        <button type="button" className="button secondary" onClick={() => setShowingLink(true)}>
          <KeyRound size={16} />
          <span>Your link</span>
        </button>
      }
    >
      <Chat guest onSignedOut={signedOut} onAttention={attention} />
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
