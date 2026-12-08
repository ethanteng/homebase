import { useEffect, useRef, useState } from "react";
import type { FormEvent } from "react";
import { ExternalLink, LoaderCircle } from "lucide-react";
import { api } from "./api";
import { SettingRow, SettingsGroup, StatusLine } from "./Settings";

/** Where Bridge is reached, as Uncloud trusts it. */
interface BridgeServer {
  host: string;
  port: number;
  security: "tls" | "starttls";
}

/** What answered on one of Bridge's ports, without signing in. */
interface BridgeFound {
  port: number;
  security: "tls" | "starttls" | null;
  certificate: string | null;
  problem: string | null;
}

/** What looking for Bridge found. */
export interface BridgeLook {
  answered: boolean;
  imap: BridgeFound;
  smtp: BridgeFound;
  certificates: string[];
  /** What's there now is what Uncloud trusts: the same certificate, on the same ports. */
  trusted: boolean;
}

/** /api/host/mail/bridge: Proton Mail Bridge as this Uncloud uses it. */
export interface BridgeState {
  trusted: boolean;
  imap: BridgeServer;
  smtp: BridgeServer;
  certificates: string[];
  trustedAt: string | null;
  /** Everybody's Proton accounts, which all go through Bridge. */
  accounts: number;
  /** How Bridge answers now, when it's trusted. */
  look: BridgeLook | null;
}

/** A certificate's SHA-256 in pairs, as people compare them by eye. */
function pairs(fingerprint: string) {
  return fingerprint.match(/.{1,2}/g)?.join(" ") ?? fingerprint;
}

/** Why nothing was found, from what each port said. */
function notFound(look: BridgeLook) {
  const nothing = (found: BridgeFound) => found.problem?.startsWith("Nothing is answering") ?? false;
  if (nothing(look.imap) && nothing(look.smtp))
    return `Nothing responded on ports ${look.imap.port} and ${look.smtp.port}.`;
  return [look.imap.problem, look.smtp.problem].filter(Boolean).join(" ");
}

/**
 * Proton Mail (docs/mail.md, Proton), for whoever looks after Uncloud. Proton has no IMAP of its
 * own: Proton Mail Bridge, Proton's app, serves it on this Mac once it's installed and signed in to
 * each person's account there. This finds Bridge on its ports, shows the certificate it made for
 * itself, and trusts it; and afterwards says whether it's still answering as it was.
 */
export default function HostProtonBridge({ expanded = false }: { expanded?: boolean }) {
  const [bridge, setBridge] = useState<BridgeState | null>(null);
  const [open, setOpen] = useState(expanded);
  const [look, setLook] = useState<BridgeLook | null>(null);
  const [imapPort, setImapPort] = useState("");
  const [smtpPort, setSmtpPort] = useState("");
  const [busy, setBusy] = useState<"" | "look" | "trust" | "stop">("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const row = useRef<HTMLDivElement>(null);
  // A read that began before a change finished can answer with how things stood before it.
  const changes = useRef(0);

  // Opened from Mail: open, and brought into view once it's there to show.
  const loaded = bridge !== null;
  useEffect(() => {
    if (!expanded) return;
    setOpen(true);
    if (loaded) row.current?.scrollIntoView({ block: "start" });
  }, [expanded, loaded]);

  async function read(signal?: AbortSignal) {
    const began = changes.current;
    try {
      const state = await api<BridgeState>("/host/mail/bridge", { signal });
      if (changes.current !== began) return;
      setBridge(state);
      setImapPort((port) => port || String(state.imap.port));
      setSmtpPort((port) => port || String(state.smtp.port));
    } catch {
      // An older host, or one that couldn't answer. The rest of Settings is still worth showing.
    }
  }

  useEffect(() => {
    const controller = new AbortController();
    void read(controller.signal);
    // Bridge quitting, or a restart with nobody logged in, happens on its own; this shows it.
    const timer = window.setInterval(() => void read(controller.signal), 15000);
    return () => {
      controller.abort();
      window.clearInterval(timer);
    };
  }, []);

  async function lookForBridge(event?: FormEvent) {
    event?.preventDefault();
    setBusy("look");
    setError("");
    setNotice("");
    setLook(null);
    try {
      setLook(
        await api<BridgeLook>("/host/mail/bridge/look", {
          method: "POST",
          body: JSON.stringify({ imapPort: Number(imapPort), smtpPort: Number(smtpPort) }),
        }),
      );
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t look for Bridge just now.");
    } finally {
      setBusy("");
    }
  }

  async function change(init: RequestInit, kind: "trust" | "stop", done: (state: BridgeState) => string) {
    setBusy(kind);
    setError("");
    setNotice("");
    changes.current += 1;
    try {
      const state = await api<BridgeState>("/host/mail/bridge", init);
      setBridge(state);
      setImapPort(String(state.imap.port));
      setSmtpPort(String(state.smtp.port));
      setLook(null);
      setOpen(false);
      setNotice(done(state));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t change that just now.");
    } finally {
      changes.current += 1;
      setBusy("");
    }
  }

  function trust(found: BridgeLook) {
    void change(
      {
        method: "PUT",
        body: JSON.stringify({ imapPort: found.imap.port, smtpPort: found.smtp.port, certificates: found.certificates }),
      },
      "trust",
      // How it stands now is said under the row; only where the accounts already connected went needs saying.
      (state) =>
        state.accounts === 0
          ? ""
          : `${state.accounts === 1 ? "The Proton account reaches" : `All ${state.accounts} Proton accounts reach`} Bridge on ports ${state.imap.port} and ${state.smtp.port} now.`,
    );
  }

  function stop() {
    if (
      !window.confirm(
        "Disconnect Proton Mail Bridge? Proton accounts stop syncing until it’s set up again. Mail already copied stays.",
      )
    )
      return;
    void change({ method: "DELETE" }, "stop", () => "Disconnected. Proton accounts have stopped syncing.");
  }

  function toggle() {
    setError("");
    setNotice("");
    setLook(null);
    if (bridge) {
      setImapPort(String(bridge.imap.port));
      setSmtpPort(String(bridge.smtp.port));
    }
    setOpen((value) => !value);
  }

  if (!bridge) return null;
  const live = bridge.look;
  const certificateChanged = !!live?.answered && live.certificates.some((print) => !bridge.certificates.includes(print));

  const ports = (
    <div className="bridge-ports">
      <div className="field mail-port">
        <label htmlFor="bridge-imap-port">IMAP port</label>
        <input
          id="bridge-imap-port"
          className="path-input"
          inputMode="numeric"
          value={imapPort}
          onChange={(event) => setImapPort(event.target.value.replace(/\D/g, ""))}
          required
        />
      </div>
      <div className="field mail-port">
        <label htmlFor="bridge-smtp-port">SMTP port</label>
        <input
          id="bridge-smtp-port"
          className="path-input"
          inputMode="numeric"
          value={smtpPort}
          onChange={(event) => setSmtpPort(event.target.value.replace(/\D/g, ""))}
          required
        />
      </div>
    </div>
  );

  const lookButton = (label: string) => (
    <button className={`button ${bridge.trusted ? "secondary" : "primary"}`} disabled={busy !== ""}>
      {busy === "look" && <LoaderCircle className="spin" size={16} />}
      {busy === "look" ? "Looking for Bridge…" : label}
    </button>
  );

  /** What a look found: Bridge, with the certificate to trust, or why nothing. */
  const found = (shown: BridgeLook) =>
    shown.answered ? (
      shown.trusted ? (
        <StatusLine tone="ok">Bridge is running as before. Nothing changed.</StatusLine>
      ) : (
        <>
          <StatusLine tone="ok">
            Found Bridge: incoming mail on port {shown.imap.port}, outgoing on {shown.smtp.port}.
          </StatusLine>
          <p className="field-help">Uncloud will trust its security certificate (SHA-256) from now on:</p>
          {shown.certificates.map((print) => (
            <code key={print} className="bridge-certificate">
              {pairs(print)}
            </code>
          ))}
          <button type="button" className="button primary" disabled={busy !== ""} onClick={() => trust(shown)}>
            {busy === "trust" && <LoaderCircle className="spin" size={16} />}
            Use this Bridge
          </button>
        </>
      )
    ) : (
      <StatusLine tone="warn">
        {notFound(shown)} Make sure Bridge is open on this Mac. If you changed its ports in Bridge’s settings, enter them here.
      </StatusLine>
    );

  const syncing = bridge.trusted && (!live || live.trusted);

  return (
    <SettingsGroup>
      <div ref={row} id="proton-bridge">
        <SettingRow
          label="Proton Mail"
          value={
            bridge.trusted ? (
              <>
                <span className={syncing ? "ok" : undefined}>
                  {syncing ? "Connected to Proton Mail Bridge" : "Set up, but not syncing"}
                </span>
                <small className="setting-sub">
                  {bridge.accounts === 0
                    ? "No Proton accounts yet. People choose Proton Mail when they add an account in Mail."
                    : `${bridge.accounts === 1 ? "1 Proton account goes" : `${bridge.accounts} Proton accounts go`} through it. People choose Proton Mail when they add an account.`}
                </small>
              </>
            ) : (
              <>
                Not set up
                <small className="setting-sub">
                  Proton Mail can’t be read by other apps directly. Proton’s Bridge app, running on this Mac, opens it up
                  for Uncloud.
                </small>
              </>
            )
          }
          action={
            <button type="button" className="button secondary" onClick={toggle} aria-expanded={open}>
              {open ? "Close" : bridge.trusted ? "Advanced" : "Set up"}
            </button>
          }
        >
          {error && (
            <p className="error-message" role="alert">
              {error}
            </p>
          )}
          {notice && <p className="field-help" role="status">{notice}</p>}

          {bridge.trusted && !open && live && !live.trusted && (
            !live.answered ? (
              <StatusLine
                tone="warn"
                action={
                  <button type="button" className="button secondary" onClick={() => void read()}>
                    Check again
                  </button>
                }
              >
                Proton mail isn’t syncing
                <small>
                  Bridge isn’t running on this Mac, so Proton mail can’t arrive or be sent. Open Bridge on the Mac. If the
                  Mac restarted, log in to it first.
                </small>
              </StatusLine>
            ) : (
              <>
                <StatusLine
                  tone="warn"
                  action={
                    <button type="button" className="button secondary" disabled={busy !== ""} onClick={() => trust(live)}>
                      {busy === "trust" && <LoaderCircle className="spin" size={16} />}
                      {certificateChanged ? "I reinstalled it, reconnect" : "Reconnect"}
                    </button>
                  }
                >
                  {certificateChanged ? "Bridge looks different" : "Bridge’s settings changed"}
                  <small>
                    {certificateChanged
                      ? "Its security certificate changed, so Uncloud paused Proton mail to be safe. That’s expected if Bridge was reinstalled."
                      : "Bridge is running, but not the way it was set up, so Uncloud can’t connect to it."}
                  </small>
                </StatusLine>
                {certificateChanged &&
                  live.certificates.map((print) => (
                    <code key={print} className="bridge-certificate">
                      {pairs(print)}
                    </code>
                  ))}
              </>
            )
          )}

          {open && !bridge.trusted && (
            <form className="setting-form" onSubmit={(event) => void lookForBridge(event)}>
              <ol className="setup-steps">
                <li>
                  On this Mac, install{" "}
                  <a href="https://proton.me/mail/bridge" target="_blank" rel="noreferrer noopener">
                    Proton Mail Bridge
                    <ExternalLink size={13} />
                  </a>
                  , open it and sign in to each person’s Proton account. Bridge needs a paid Proton plan.
                </li>
                <li>
                  For each account, Bridge shows a <strong>Bridge password</strong>. Give it to that person: they use it
                  instead of their Proton password when they add the account in Mail.
                </li>
                <li>
                  Turn on <strong>automatic login</strong> for this Mac in System Settings › Users &amp; Groups, so Bridge
                  starts again after a restart.
                </li>
              </ol>
              {look && found(look)}
              {look && !look.answered && ports}
              {(!look || !look.answered) && lookButton(look ? "Look again" : "Connect to Bridge")}
            </form>
          )}

          {open && bridge.trusted && (
            <form className="setting-form" onSubmit={(event) => void lookForBridge(event)}>
              <p className="field-help">Change these only if you changed them in Bridge’s own settings.</p>
              {ports}
              {look && found(look)}
              <div className="setting-buttons">
                {lookButton("Reconnect")}
                <button type="button" className="button danger" disabled={busy !== ""} onClick={stop}>
                  {busy === "stop" && <LoaderCircle className="spin" size={16} />}
                  Disconnect Bridge…
                </button>
              </div>
            </form>
          )}
        </SettingRow>
      </div>
    </SettingsGroup>
  );
}
