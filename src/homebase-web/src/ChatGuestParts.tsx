import { useRef, useState } from "react";
import type { ReactNode } from "react";
import { Check, Copy, KeyRound, LoaderCircle, MessagesSquare, Share } from "lucide-react";
import { api } from "./api";
import Credit from "./Credit";
import PublicFrame from "./PublicFrame";

/*
 * What Chat's pages for people without an account share (docs/chat.md, Guests): their frame, and
 * keeping and coming back by a link or an email.
 */

/** The conversation Chat opens with, which an account joining by invitation should land on. */
export const LAST_OPEN = "uncloud.chat.open";
/** The channel a guest is on their way to, which their page opens itself, and not only its list, on a phone. */
export const ARRIVING = "uncloud.chat.arriving";

/** Leaving for another page, in place of this one in the history. Kept here so tests can see where it goes. */
export const navigation = { replace: (url: string) => window.location.replace(url) };

export function Frame({ actions, wide = false, children }: { actions?: ReactNode; wide?: boolean; children: ReactNode }) {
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

export function Card({ icon, title, children }: { icon: ReactNode; title: string; children: ReactNode }) {
  return (
    <div className="empty-state chat-guest-card">
      {icon}
      <h1>{title}</h1>
      {children}
    </div>
  );
}

export function Loading({ label }: { label: string }) {
  return (
    <div className="file-loading" role="status">
      <LoaderCircle className="spin" size={24} />
      {label}
    </div>
  );
}

/** To their chat, opened on a conversation: an account's in Uncloud, a guest's on their own page. */
export function arrive(conversation: string, guest: boolean) {
  try {
    window.localStorage.setItem(LAST_OPEN, conversation);
    if (guest) window.sessionStorage.setItem(ARRIVING, conversation);
  } catch {
    // A browser that keeps nothing opens on the list instead.
  }
  navigation.replace(guest ? "/c" : "/?chat");
}

/**
 * A new guest's own link to come back by (docs/chat.md, Coming back), shown once before their channel,
 * since it's easy to miss afterward. It stays under Your link.
 */
export function SaveLink({ link, reachable, open, onOpen }: { link: string; reachable: boolean; open: string; onOpen: () => void }) {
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
export function ComeBack({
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

/** Beside the email somebody new can give, on an invitation and a space's page alike. */
export const EMAIL_WHY = "Only to make coming back easier. We won’t email you.";

/** The way to coming back by email, from a page that asks somebody new to join. */
export function Before({ disabled = false, onUse }: { disabled?: boolean; onUse: () => void }) {
  return (
    <Other asked="Been here before?" label="Use your email" disabled={disabled} onUse={onUse} />
  );
}

export function Other({ asked, label, disabled, onUse }: { asked: string; label: ReactNode; disabled: boolean; onUse: () => void }) {
  return (
    <p className="muted chat-guest-aside">
      {asked}{" "}
      <button type="button" className="chat-guest-other" disabled={disabled} onClick={onUse}>
        {label}
      </button>
    </p>
  );
}
