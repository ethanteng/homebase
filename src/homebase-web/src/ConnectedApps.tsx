import { useCallback, useEffect, useState } from "react";
import { ArrowLeft, Check, ChevronRight, Copy, ExternalLink, MailOpen, Plus, Search, Shield } from "lucide-react";
import { api, SignedOutError } from "./api";
import { activityWords, appTone, dayOf, onDay, usedWords } from "./appsApi";
import type { AppAccount, AppActivity, ConnectedApp, ConnectedAppDetail, ConnectedApps as Apps } from "./appsApi";
import { ACCOUNT_COLORS } from "./mailApi";
import { StatusLine, Switch } from "./Settings";
import Sheet from "./Sheet";

/** How much of an app's activity is shown before the rest is asked for. */
const FIRST = 20;

export function AppMark({ name, host, large = false }: { name: string; host: string; large?: boolean }) {
  return (
    <span className={`app-mark ${appTone(host)}${large ? " large" : ""}`} aria-hidden="true">
      {name.slice(0, 1).toUpperCase()}
    </span>
  );
}

export function AccountName({ account }: { account: AppAccount }) {
  return (
    <span className="app-account">
      <strong>{account.address}</strong>
      <span className="app-small">{account.service}</span>
    </span>
  );
}

export function AccountDot({ account }: { account: AppAccount }) {
  return <span className={`account-mark m${Math.max(0, ACCOUNT_COLORS.indexOf(account.color))}`} aria-hidden="true" />;
}

/** The apps somebody has connected, in My account: each opens on what it can read and what it has read. */
export function AppList({ apps, onOpen, onConnect }: { apps: ConnectedApp[]; onOpen: (id: string) => void; onConnect: () => void }) {
  return (
    <section className="account-section" aria-labelledby="connected-apps-title">
      <div className="account-section-head">
        <h2 id="connected-apps-title">Connected apps</h2>
        <button type="button" className="button secondary" onClick={onConnect}>
          <Plus size={17} aria-hidden="true" />
          Connect an app
        </button>
      </div>
      {apps.length > 0 ? (
        <ul className="settings-card app-list">
          {apps.map((app) => (
            <li key={app.id}>
              <button type="button" className="app-row" onClick={() => onOpen(app.id)}>
                <AppMark name={app.name} host={app.host} />
                <span className="app-account">
                  <strong>{app.name}</strong>
                  <span className="app-small">
                    {app.accounts === 0
                      ? "Can’t read anything"
                      : `Reads ${app.accounts} mail ${app.accounts === 1 ? "account" : "accounts"}`}
                  </span>
                </span>
                <span className="app-small">{usedWords(app.usedAt)}</span>
                <ChevronRight size={18} aria-hidden="true" />
              </button>
            </li>
          ))}
        </ul>
      ) : (
        <p className="muted">Let Claude, or another AI, search and read your mail.</p>
      )}
    </section>
  );
}

const APPS = {
  claude: {
    label: "Claude",
    steps: [
      <>
        In Claude, open <strong>Customize</strong>, then <strong>Connectors</strong>.
      </>,
      <>
        Choose <strong>Add</strong>, then <strong>Add custom connector</strong>.
      </>,
      <>Paste the address, and follow Claude back here.</>,
    ],
    link: { text: "Open Claude’s connectors", to: "https://claude.ai/customize/connectors" },
  },
  chatgpt: {
    label: "ChatGPT",
    steps: [
      <>
        In ChatGPT, open <strong>Plugins</strong>.
      </>,
      <>
        Choose <strong>+</strong>, then <strong>Add custom MCP server</strong>.
      </>,
      <>Paste the address, and follow ChatGPT back here.</>,
    ],
    link: { text: "Open ChatGPT’s plugins", to: "https://chatgpt.com/plugins" },
  },
  other: { label: "Another app", steps: [], link: null },
} as const;

/** How to connect an app: the address to give it, and where in it to put that. */
export function ConnectApp({
  address,
  reachable,
  onOpenAccess,
  onClose,
}: {
  address: string;
  reachable: boolean;
  /** For an administrator: Settings, where Access from anywhere is turned on. */
  onOpenAccess?: () => void;
  onClose: () => void;
}) {
  const [which, setWhich] = useState<keyof typeof APPS>("claude");
  const [copied, setCopied] = useState(false);
  const app = APPS[which];

  async function copy() {
    try {
      await navigator.clipboard.writeText(address);
      setCopied(true);
    } catch {
      // No clipboard here, as over plain HTTP: it's selected instead, to copy by hand.
      (document.getElementById("app-address") as HTMLInputElement | null)?.select();
    }
  }
  useEffect(() => {
    if (!copied) return;
    const timer = window.setTimeout(() => setCopied(false), 2500);
    return () => window.clearTimeout(timer);
  }, [copied]);

  return (
    <Sheet title="Connect an app" onClose={onClose}>
      <div className="connect-app">
        <div className="app-tabs" role="radiogroup" aria-label="Which app">
          {(Object.keys(APPS) as (keyof typeof APPS)[]).map((id) => (
            <label key={id} className={id === which ? "chosen" : undefined}>
              <input type="radio" name="which-app" checked={id === which} onChange={() => setWhich(id)} />
              {APPS[id].label}
            </label>
          ))}
        </div>
        {!reachable && which !== "other" && (
          <StatusLine
            tone="warn"
            action={
              onOpenAccess && (
                <button type="button" className="button secondary" onClick={onOpenAccess}>
                  Turn it on
                </button>
              )
            }
          >
            {app.label} needs Access from anywhere, which is off.{!onOpenAccess && " An admin can turn it on."}
          </StatusLine>
        )}
        <div className="field">
          <label htmlFor="app-address">Your Uncloud’s address for apps</label>
          <div className="field-row">
            <input id="app-address" className="path-input" value={address} readOnly onFocus={(event) => event.target.select()} />
            <button type="button" className="button primary" onClick={() => void copy()}>
              {copied ? <Check size={16} aria-hidden="true" /> : <Copy size={16} aria-hidden="true" />}
              <span aria-live="polite">{copied ? "Copied" : "Copy"}</span>
            </button>
          </div>
        </div>
        {which === "other" ? (
          <p>
            Give the address to any app that connects to MCP servers and can sign in. It sends you back here to choose what it
            can read.
          </p>
        ) : (
          <>
            <ol className="app-steps">
              {app.steps.map((step, index) => (
                <li key={index}>
                  <span>{step}</span>
                </li>
              ))}
            </ol>
            {which === "chatgpt" && <p className="field-help">Needs ChatGPT Business, Enterprise or Edu.</p>}
            {app.link && (
              <a className="button secondary" href={app.link.to} target="_blank" rel="noopener noreferrer">
                {app.link.text}
                <ExternalLink size={16} aria-hidden="true" />
              </a>
            )}
          </>
        )}
      </div>
    </Sheet>
  );
}

const ICONS = { search: Search, read: MailOpen, held: Shield };

const at = (time: string) => new Date(time).toLocaleTimeString(undefined, { hour: "numeric", minute: "2-digit" });

/** What an app has looked for and read, the latest first, under the day it did. */
function Activity({ activity }: { activity: AppActivity[] }) {
  const [all, setAll] = useState(false);
  const shown = all ? activity : activity.slice(0, FIRST);
  if (activity.length === 0) return <p className="muted">Nothing yet.</p>;
  return (
    <div className="settings-card app-activity">
      {shown.map((did, index) => {
        const day = dayOf(did.at);
        const Icon = ICONS[did.kind] ?? Search;
        return (
          <div key={index} className="app-did">
            {(index === 0 || dayOf(shown[index - 1].at) !== day) && <h4>{day}</h4>}
            <div className="app-did-row">
              <span className="status-icon" aria-hidden="true">
                <Icon size={17} />
              </span>
              <span className="app-account">
                <span>{activityWords(did)}</span>
                {did.detail && <span className="app-small">{did.detail}</span>}
              </span>
              <time className="app-small" dateTime={did.at}>
                {at(did.at)}
              </time>
            </div>
          </div>
        );
      })}
      {!all && activity.length > FIRST && (
        <button type="button" className="link-button app-more" onClick={() => setAll(true)}>
          Show all {activity.length}
        </button>
      )}
    </div>
  );
}

/** One connected app: which mail accounts it can read, what it has read, and taking it off. */
export function AppDetail({ id, onBack, onSignedOut }: { id: string; onBack: () => void; onSignedOut: () => void }) {
  const [app, setApp] = useState<ConnectedAppDetail | null>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");

  const failed = useCallback(
    (failure: unknown) => {
      if (failure instanceof SignedOutError) onSignedOut();
      else setProblem(failure instanceof Error ? failure.message : "Uncloud didn’t respond. Try again.");
    },
    [onSignedOut],
  );

  useEffect(() => {
    const controller = new AbortController();
    api<ConnectedAppDetail>(`/apps/${id}`, { signal: controller.signal })
      .then(setApp)
      .catch((failure: unknown) => {
        if (!controller.signal.aborted) failed(failure);
      });
    return () => controller.abort();
  }, [id, failed]);

  async function allow(account: AppAccount, on: boolean) {
    if (!app) return;
    setBusy(true);
    setProblem("");
    try {
      const accounts = app.accounts.filter((one) => (one.id === account.id ? on : one.on)).map((one) => one.id);
      setApp(await api<ConnectedAppDetail>(`/apps/${id}`, { method: "PATCH", body: JSON.stringify({ accounts }) }));
    } catch (failure) {
      failed(failure);
    } finally {
      setBusy(false);
    }
  }

  async function disconnect() {
    if (!app || !window.confirm(`Disconnect ${app.name}? It won’t be able to read your mail any more.`)) return;
    setBusy(true);
    setProblem("");
    try {
      await api(`/apps/${id}`, { method: "DELETE" });
      onBack();
    } catch (failure) {
      failed(failure);
      setBusy(false);
    }
  }

  return (
    <div className="account-page">
      <button type="button" className="link-button app-back" onClick={onBack}>
        <ArrowLeft size={17} aria-hidden="true" />
        My account
      </button>
      {problem && (
        <p className="error-message" role="alert">
          {problem}
        </p>
      )}
      {app && (
        <>
          <header className="app-head">
            <AppMark name={app.name} host={app.host} large />
            <div className="app-head-name">
              <h1>{app.name}</h1>
              <span className="muted">
                {app.name === app.host ? "" : `${app.host} · `}Connected {onDay(app.connectedAt)}
              </span>
            </div>
            <button type="button" className="button danger-outline" disabled={busy} onClick={() => void disconnect()}>
              Disconnect
            </button>
          </header>
          <section className="account-section" aria-labelledby="app-reads">
            <h2 id="app-reads">Can read</h2>
            {app.accounts.length > 0 ? (
              <ul className="settings-card app-list">
                {app.accounts.map((account) => (
                  <li key={account.id} className="app-row">
                    <AccountDot account={account} />
                    <span id={`reads-${account.id}`} className="app-account">
                      <strong>{account.address}</strong>
                      <span className="app-small">{account.service}</span>
                    </span>
                    <Switch
                      on={account.on}
                      onChange={(on) => void allow(account, on)}
                      labelledBy={`reads-${account.id}`}
                      disabled={busy}
                    />
                  </li>
                ))}
              </ul>
            ) : (
              <p className="muted">You have no mail accounts in Uncloud.</p>
            )}
          </section>
          <section className="account-section" aria-labelledby="app-activity">
            <h2 id="app-activity">Activity</h2>
            <Activity activity={app.activity} />
          </section>
        </>
      )}
    </div>
  );
}

/** Reads the apps somebody has, and again when asked. Null until the host answers, and on one too old to have them. */
export function useApps(round: number, onSignedOut: () => void) {
  const [apps, setApps] = useState<Apps | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    api<Apps>("/apps", { signal: controller.signal })
      .then(setApps)
      .catch((failure: unknown) => {
        if (!controller.signal.aborted && failure instanceof SignedOutError) onSignedOut();
      });
    return () => controller.abort();
  }, [round, onSignedOut]);
  return apps;
}
