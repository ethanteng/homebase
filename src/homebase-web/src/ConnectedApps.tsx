import { useCallback, useEffect, useState } from "react";
import {
  ArrowLeft,
  Check,
  ChevronRight,
  Copy,
  ExternalLink,
  FileSearch,
  FileText,
  FolderInput,
  FolderPen,
  FolderPlus,
  MailOpen,
  NotebookText,
  Plus,
  Search,
  Shield,
  SquarePen,
  Trash2,
} from "lucide-react";
import { api, SignedOutError } from "./api";
import { activityWords, appTone, dayOf, onDay, usedWords, usesWords } from "./appsApi";
import type { AppAccount, AppActivity, ConnectedApp, ConnectedAppDetail, ConnectedApps as Apps } from "./appsApi";
import { AppUse, FILES, LeftOut, Levels, NOTES } from "./AppUses";
import ChangedLines from "./ChangedLines";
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

/** The apps somebody has connected, in My account: each opens on what it can use and what it has done. */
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
                  <span className="app-small">{usesWords(app)}</span>
                </span>
                <span className="app-small">{usedWords(app.usedAt)}</span>
                <ChevronRight size={18} aria-hidden="true" />
              </button>
            </li>
          ))}
        </ul>
      ) : (
        <p className="muted">Let Claude, or another AI, use your mail, notes or files.</p>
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
            can use.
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

const ICONS = {
  held: Shield,
  made: FileText,
  changed: SquarePen,
  deleted: Trash2,
  moved: FolderInput,
  "book-made": FolderPlus,
  "book-named": FolderPen,
  "book-deleted": Trash2,
};
const iconOf = ({ kind, area }: AppActivity) =>
  kind === "search" ? (area === "files" ? FileSearch : Search) : kind === "read" ? (area === "notes" ? NotebookText : MailOpen) : (ICONS[kind] ?? Search);

const at = (time: string) => new Date(time).toLocaleTimeString(undefined, { hour: "numeric", minute: "2-digit" });

/** What an app has looked for, read and changed, the latest first, under the day it did. */
function Activity({ activity, onUndo, busy }: { activity: AppActivity[]; onUndo: (change: string) => void; busy: boolean }) {
  const [all, setAll] = useState(false);
  const [which, setWhich] = useState<"all" | "changes">("all");
  const changes = activity.filter((did) => did.change);
  const among = which === "changes" && changes.length > 0 ? changes : activity;
  const shown = all ? among : among.slice(0, FIRST);
  return (
    <section className="account-section" aria-labelledby="app-activity">
      <div className="account-section-head">
        <h2 id="app-activity">Activity</h2>
        {changes.length > 0 && changes.length < activity.length && (
          <Levels
            label="Which activity"
            levels={[
              ["all", "Everything"],
              ["changes", "Changes"],
            ]}
            level={which}
            onChange={setWhich}
          />
        )}
      </div>
      {activity.length === 0 ? (
        <p className="muted">Nothing yet.</p>
      ) : (
        <div className="settings-card app-activity">
          {shown.map((did, index) => {
            const day = dayOf(did.at);
            return (
              <div key={did.change?.id ?? `${did.at}-${index}`} className="app-did">
                {(index === 0 || dayOf(shown[index - 1].at) !== day) && <h4>{day}</h4>}
                <Did did={did} onUndo={onUndo} busy={busy} />
              </div>
            );
          })}
          {!all && among.length > FIRST && (
            <button type="button" className="link-button app-more" onClick={() => setAll(true)}>
              Show all {among.length}
            </button>
          )}
        </div>
      )}
    </section>
  );
}

function Did({ did, onUndo, busy }: { did: AppActivity; onUndo: (change: string) => void; busy: boolean }) {
  const [open, setOpen] = useState(false);
  const Icon = iconOf(did);
  const { change } = did;
  const back = did.kind === "deleted" || did.kind === "book-deleted";
  const diff = change?.diff;
  const detail = did.kind === "book-named" ? "" : did.detail;
  return (
    <div className="app-did-row">
      <span className="status-icon" aria-hidden="true">
        <Icon size={17} />
      </span>
      <span className="app-account">
        <span>{activityWords(did)}</span>
        {(detail || diff) && (
          <span className="app-small">
            {detail}
            {detail && diff && " · "}
            {diff && (
              <button type="button" className="link-button" aria-expanded={open} onClick={() => setOpen((now) => !now)}>
                {open ? "Hide changes" : "See changes"}
              </button>
            )}
          </span>
        )}
      </span>
      {change &&
        (change.undone ? (
          <strong className="app-undone">{back ? "Put back" : "Undone"}</strong>
        ) : (
          <button type="button" className="button secondary" disabled={busy} onClick={() => onUndo(change.id)} aria-label={`${back ? "Put back" : "Undo"}: ${activityWords(did)}`}>
            {back ? "Put back" : "Undo"}
          </button>
        ))}
      <time className="app-small" dateTime={did.at}>
        {at(did.at)}
      </time>
      {open && diff && <ChangedLines diff={diff} />}
    </div>
  );
}

/** One connected app: what it can use, what it has done, and taking it off. */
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

  async function doing(work: () => Promise<void>) {
    setBusy(true);
    setProblem("");
    try {
      await work();
    } catch (failure) {
      failed(failure);
    } finally {
      setBusy(false);
    }
  }

  /** One thing at a time, as the host takes them. */
  const change = (what: Record<string, unknown>) =>
    void doing(async () => setApp(await api<ConnectedAppDetail>(`/apps/${id}`, { method: "PATCH", body: JSON.stringify(what) })));

  const undo = (which: string) =>
    void doing(async () => {
      await api(`/apps/changes/${which}/undo`, { method: "POST", body: "{}" });
      setApp(await api<ConnectedAppDetail>(`/apps/${id}`));
    });

  const disconnect = () => {
    if (!app || !window.confirm(`Disconnect ${app.name}? It won’t be able to use anything of yours here any more.`)) return;
    void doing(async () => {
      await api(`/apps/${id}`, { method: "DELETE" });
      onBack();
    });
  };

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
            <button type="button" className="button danger-outline" disabled={busy} onClick={disconnect}>
              Disconnect
            </button>
          </header>
          {app.accounts.length > 0 && (
            <section className="account-section" aria-labelledby="app-mail">
              <h2 id="app-mail">Mail</h2>
              <ul className="settings-card app-list">
                {app.accounts.map((account) => (
                  <li key={account.id} className="app-row">
                    <AccountDot account={account} />
                    <span id={`reads-${account.id}`} className="app-account">
                      <strong>{account.address}</strong>
                      <span className="app-small">{account.service}</span>
                    </span>
                    <Switch on={account.on} onChange={(on) => change({ account: account.id, on })} labelledBy={`reads-${account.id}`} disabled={busy} />
                  </li>
                ))}
              </ul>
            </section>
          )}
          {app.notes !== undefined && app.files !== undefined && (
            <section className="account-section" aria-labelledby="app-notes-files">
              <h2 id="app-notes-files">Notes and files</h2>
              <div className="settings-card app-list">
                <AppUse
                  choose={<strong id="app-notes">Notes</strong>}
                  levels={
                    <>
                      {app.notes !== "none" && (
                        <Levels label="What it can do with notes" levels={NOTES} level={app.notes} onChange={(notes) => change({ notes })} disabled={busy} />
                      )}
                      <Switch on={app.notes !== "none"} onChange={(on) => change({ notes: on ? "read" : "none" })} labelledBy="app-notes" disabled={busy} />
                    </>
                  }
                />
                <AppUse
                  choose={<strong id="app-files">Files</strong>}
                  levels={
                    <>
                      {app.files !== "none" && (
                        <Levels label="What it can search in files" levels={FILES} level={app.files} onChange={(files) => change({ files })} disabled={busy} />
                      )}
                      <Switch on={app.files !== "none"} onChange={(on) => change({ files: on ? "names" : "none" })} labelledBy="app-files" disabled={busy} />
                    </>
                  }
                  under={
                    app.files !== "none" && (
                      <LeftOut folders={app.leftOut ?? []} onChange={(folder, leftOut) => change({ folder, leftOut })} disabled={busy} />
                    )
                  }
                />
              </div>
            </section>
          )}
          <Activity activity={app.activity} onUndo={undo} busy={busy} />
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
