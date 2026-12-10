import { useEffect, useRef, useState } from "react";
import type { FormEvent } from "react";
import { Check, LoaderCircle } from "lucide-react";
import { api } from "./api";
import MailEditor, { SignaturePreview } from "./MailEditor";
import type { MailEditorHandle } from "./MailEditor";
import { StatusLine } from "./Settings";
import {
  ACCOUNT_COLORS,
  aliasState,
  colorName,
  copyState,
  isProtonAddress,
  onlyInUncloudWords,
  removalChoiceWords,
  removalQuestion,
  removalWords,
  serviceName,
  uploadPicture,
} from "./mailApi";
import type {
  AccountColor,
  MailAccount,
  MailAlias,
  MailSignature,
  MailProvider,
  MailRemoval,
  MailRemovalCount,
  MailRemovalUnit,
} from "./mailApi";

/**
 * Connecting a mail account (docs/mail.md, Connecting accounts): the address and its password, and
 * the service when Uncloud can't tell it from the address. Uncloud signs in to both servers before
 * keeping anything, and says in words what went wrong when it can't.
 */
export function ConnectForm({
  onConnected,
  idPrefix = "connect",
  onSetUpBridge,
}: {
  onConnected: (account: MailAccount) => void;
  /** Keeps the form's ids apart when it's on the page and in the sheet at once. */
  idPrefix?: string;
  /** For an administrator: opens Settings where Proton Mail Bridge is set up. */
  onSetUpBridge?: () => void;
}) {
  const [providers, setProviders] = useState<MailProvider[]>([]);
  const [address, setAddress] = useState("");
  const [password, setPassword] = useState("");
  // Empty: worked out from the address.
  const [provider, setProvider] = useState("");
  const [imapHost, setImapHost] = useState("");
  const [imapPort, setImapPort] = useState("993");
  const [imapSecurity, setImapSecurity] = useState("tls");
  const [smtpHost, setSmtpHost] = useState("");
  const [smtpPort, setSmtpPort] = useState("465");
  const [smtpSecurity, setSmtpSecurity] = useState("tls");
  const [username, setUsername] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    api<MailProvider[]>("/mail/providers", { signal: controller.signal })
      .then(setProviders)
      .catch(() => {
        // Without the list, the address alone still connects the services Uncloud knows.
      });
    return () => controller.abort();
  }, []);

  const custom = provider === "custom";
  const chosen = providers.find((each) => each.id === provider);
  // Proton Mail goes through Bridge, whose own password is wanted: chosen, or plainly the address's.
  const proton = provider === "proton" || (provider === "" && isProtonAddress(address));
  const noBridge = proton && providers.find((each) => each.id === "proton")?.ready === false;
  const id = (name: string) => `${idPrefix}-${name}`;

  async function connect(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError("");
    try {
      const server = (host: string, port: string, security: string) => ({
        host: host.trim(),
        port: Number(port),
        security,
      });
      const answer = await api<{ account: MailAccount }>("/mail/accounts", {
        method: "POST",
        body: JSON.stringify({
          address: address.trim(),
          password,
          provider: provider || undefined,
          imap: custom ? server(imapHost, imapPort, imapSecurity) : undefined,
          smtp: custom ? server(smtpHost, smtpPort, smtpSecurity) : undefined,
          username: custom && username.trim() ? username.trim() : undefined,
        }),
      });
      setAddress("");
      setPassword("");
      onConnected(answer.account);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t connect that account.");
    } finally {
      setBusy(false);
    }
  }

  const serverFields = (
    which: "imap" | "smtp",
    host: string,
    setHost: (value: string) => void,
    port: string,
    setPort: (value: string) => void,
    security: string,
    setSecurity: (value: string) => void,
  ) => (
    <fieldset className="mail-server">
      <legend>{which === "imap" ? "Incoming (IMAP)" : "Outgoing (SMTP)"}</legend>
      <div className="mail-server-row">
        <div className="field">
          <label htmlFor={id(`${which}-host`)}>Server</label>
          <input
            id={id(`${which}-host`)}
            className="path-input"
            value={host}
            onChange={(event) => setHost(event.target.value)}
            autoCapitalize="none"
            spellCheck={false}
            required
          />
        </div>
        <div className="field mail-port">
          <label htmlFor={id(`${which}-port`)}>Port</label>
          <input
            id={id(`${which}-port`)}
            className="path-input"
            inputMode="numeric"
            value={port}
            onChange={(event) => setPort(event.target.value.replace(/\D/g, ""))}
            required
          />
        </div>
        <div className="field">
          <label htmlFor={id(`${which}-security`)}>Security</label>
          <select
            id={id(`${which}-security`)}
            className="path-input"
            value={security}
            onChange={(event) => setSecurity(event.target.value)}
          >
            <option value="tls">TLS</option>
            <option value="starttls">STARTTLS</option>
          </select>
        </div>
      </div>
    </fieldset>
  );

  return (
    <form className="mail-connect" onSubmit={connect}>
      <div className="field">
        <label htmlFor={id("address")}>Email address</label>
        <input
          id={id("address")}
          className="path-input"
          type="email"
          value={address}
          onChange={(event) => setAddress(event.target.value)}
          autoCapitalize="none"
          spellCheck={false}
          autoComplete="off"
          required
        />
      </div>
      <div className="field">
        <label htmlFor={id("provider")}>Service</label>
        <select
          id={id("provider")}
          className="path-input"
          value={provider}
          onChange={(event) => setProvider(event.target.value)}
        >
          <option value="">Work it out from the address</option>
          {providers.map((each) => (
            <option key={each.id} value={each.id}>
              {each.name}
            </option>
          ))}
        </select>
      </div>
      {noBridge ? (
        <StatusLine
          tone="info"
          action={
            onSetUpBridge && (
              <button type="button" className="button secondary" onClick={onSetUpBridge}>
                Set up Proton Mail Bridge
              </button>
            )
          }
        >
          Proton Mail works through Proton Mail Bridge on the Mac Uncloud runs on, and it isn’t set up
          there yet. An admin can set it up in Settings.
        </StatusLine>
      ) : (
        <div className="field">
          <label htmlFor={id("password")}>{proton ? "Bridge password" : "Password"}</label>
          <input
            id={id("password")}
            className="path-input"
            type="password"
            value={password}
            onChange={(event) => setPassword(event.target.value)}
            autoComplete="off"
            required
            aria-describedby={id("password-help")}
          />
          <p id={id("password-help")} className="field-help">
            {proton
              ? "The password Proton Mail Bridge shows for this account, not your Proton password. Ask whoever set Bridge up."
              : chosen && !custom
                ? chosen.hint
                : "Most services want an app password here, made in their settings, rather than the password you sign in with."}
          </p>
        </div>
      )}
      {custom && (
        <>
          {serverFields("imap", imapHost, setImapHost, imapPort, setImapPort, imapSecurity, setImapSecurity)}
          {serverFields("smtp", smtpHost, setSmtpHost, smtpPort, setSmtpPort, smtpSecurity, setSmtpSecurity)}
          <div className="field">
            <label htmlFor={id("username")}>Username</label>
            <input
              id={id("username")}
              className="path-input"
              value={username}
              onChange={(event) => setUsername(event.target.value)}
              autoCapitalize="none"
              spellCheck={false}
              autoComplete="off"
              aria-describedby={id("username-help")}
            />
            <p id={id("username-help")} className="field-help">
              Leave it empty if it’s the email address.
            </p>
          </div>
        </>
      )}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <div className="mail-connect-actions">
        <button className="button primary" disabled={busy || noBridge}>
          {busy && <LoaderCircle className="spin" size={16} />}
          {busy ? "Signing in…" : "Connect"}
        </button>
      </div>
      <p className="field-help">
        Uncloud signs in to check, then copies this account’s mail here, newest first. Your mail stays
        with your provider too.
      </p>
    </form>
  );
}

/** Where an address's signature is kept, the address encoded as the path has it. */
function signaturePath(account: MailAccount, address: string) {
  return `/mail/accounts/${account.id}/signatures/${encodeURIComponent(address)}`;
}

/**
 * Writing a signature: bold, italics, links and pictures, and whether replies and forwards get it. For an alias,
 * whether it uses its account's instead.
 */
function SignatureForm({
  label,
  signature,
  sameAs,
  onSave,
  onCancel,
}: {
  label: string;
  /** What it starts from. */
  signature: MailSignature | null;
  /** For an alias: the account's address, and whether it uses that account's signature now. */
  sameAs?: { address: string; same: boolean };
  /** Kept: as HTML with whether replies get it, or null to use the account's. */
  onSave: (written: { html: string; replies: boolean } | null) => Promise<void>;
  onCancel: () => void;
}) {
  const editor = useRef<MailEditorHandle>(null);
  const [same, setSame] = useState(sameAs?.same ?? false);
  const [replies, setReplies] = useState(signature?.replies ?? true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  async function save(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError("");
    try {
      await onSave(same ? null : { html: editor.current?.value().html ?? "", replies });
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t save that signature.");
      setBusy(false);
    }
  }

  return (
    <form className="mail-signature-form" onSubmit={(event) => void save(event)} aria-label={label}>
      {sameAs && (
        <div className="mail-signature-choice" role="radiogroup" aria-label="Signature">
          <label>
            <input type="radio" checked={same} onChange={() => setSame(true)} />
            Same as {sameAs.address}
          </label>
          <label>
            <input type="radio" checked={!same} onChange={() => setSame(false)} />
            Its own
          </label>
        </div>
      )}
      {!same && (
        <>
          <div className="mail-signature-editor">
            <MailEditor
              ref={editor}
              initial={[{ kind: "paragraph", text: "" }]}
              initialHtml={signature?.html || undefined}
              label={label}
              pictures={{ upload: async (file) => (await uploadPicture(file)).url, onProblem: setError }}
            />
          </div>
          <label className="mail-signature-replies">
            <input type="checkbox" checked={replies} onChange={(event) => setReplies(event.target.checked)} />
            Replies and forwards
          </label>
        </>
      )}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <div className="mail-connect-actions">
        <button type="button" className="button" onClick={onCancel}>
          Cancel
        </button>
        <button className="button primary" disabled={busy}>
          {busy && <LoaderCircle className="spin" size={16} />}
          Save
        </button>
      </div>
    </form>
  );
}

/** An account's own signature (docs/mail.md, Signatures): shown as it's sent, changed, or taken away. */
function SignatureSetting({ account, onAccount }: { account: MailAccount; onAccount: (account: MailAccount) => void }) {
  const signature = account.signature ?? null;
  const [editing, setEditing] = useState(false);
  const [error, setError] = useState("");

  async function save(written: { html: string; replies: boolean } | null) {
    const saved = await api<MailAccount>(signaturePath(account, account.address), {
      method: "PUT",
      body: JSON.stringify(written ?? { html: "" }),
    });
    setEditing(false);
    onAccount(saved);
  }

  async function remove() {
    setError("");
    try {
      onAccount(await api<MailAccount>(signaturePath(account, account.address), { method: "DELETE" }));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t remove that signature.");
    }
  }

  return (
    <div className="mail-signature-setting">
      <strong>Signature</strong>
      {editing ? (
        <SignatureForm
          label={`Signature for ${account.address}`}
          signature={signature}
          onSave={save}
          onCancel={() => setEditing(false)}
        />
      ) : (
        <>
          {signature ? (
            <SignaturePreview html={signature.html} className="mail-signature-preview" />
          ) : (
            <span className="muted">None</span>
          )}
          {signature && !signature.replies && <span className="muted">Not on replies or forwards</span>}
          <div className="row-actions">
            <button
              type="button"
              className="row-action"
              onClick={() => setEditing(true)}
              aria-label={`${signature ? "Change" : "Add"} the signature for ${account.address}`}
            >
              {signature ? "Change…" : "Add…"}
            </button>
            {signature && (
              <button
                type="button"
                className="row-action danger"
                onClick={() => void remove()}
                aria-label={`Remove the signature for ${account.address}`}
              >
                Remove
              </button>
            )}
          </div>
        </>
      )}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
    </div>
  );
}

/**
 * The other addresses an account sends as (docs/mail.md, Sending as an alias): each with what
 * checking it found, checked again or removed; and a form to add one, which Uncloud checks at once
 * by sending the account a message from it, deleted once it's seen who it arrived from.
 */
function Aliases({
  account,
  onChanged,
  onAccount,
}: {
  account: MailAccount;
  onChanged: (notice: string) => void;
  onAccount: (account: MailAccount) => void;
}) {
  const [adding, setAdding] = useState(false);
  // The alias whose signature is being written.
  const [signing, setSigning] = useState<string | null>(null);
  const [address, setAddress] = useState("");
  const [name, setName] = useState("");
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState("");
  const id = (field: string) => `alias-${account.id}-${field}`;
  const path = (alias: MailAlias) => `/mail/accounts/${account.id}/aliases/${encodeURIComponent(alias.address)}`;

  async function run(key: string, work: () => Promise<string>) {
    setBusy(key);
    setError("");
    try {
      onChanged(await work());
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "That didn’t work. Try again.");
    } finally {
      setBusy(null);
    }
  }

  function add(event: FormEvent) {
    event.preventDefault();
    void run("add", async () => {
      const added = await api<MailAlias>(`/mail/accounts/${account.id}/aliases`, {
        method: "POST",
        body: JSON.stringify({ address: address.trim(), name: name.trim() || undefined }),
      });
      setAdding(false);
      setAddress("");
      setName("");
      return `Checking that Uncloud can send as ${added.address}. It’ll send a test message from it to ${account.address}, then delete it.`;
    });
  }

  return (
    <div className="mail-aliases">
      {account.aliases.length > 0 && (
        <ul aria-label={`Addresses ${account.address} also sends as`}>
          {account.aliases.map((alias) => (
            <li key={alias.address}>
              <div className="mail-alias-text">
                <span>{alias.name ? `${alias.name} <${alias.address}>` : alias.address}</span>
                <span className={alias.state === "refused" || alias.state === "rewritten" ? "mail-copy-problem" : "muted"}>
                  {alias.state === "checking" && <LoaderCircle className="spin" size={14} aria-hidden="true" />}
                  {aliasState(alias, account)}
                </span>
                {alias.detail && <span className="muted">{alias.detail}</span>}
                {alias.signature && (
                  <span className="muted">{alias.signature.html === "" ? "No signature" : "Its own signature"}</span>
                )}
              </div>
              {signing === alias.address && (
                <SignatureForm
                  label={`Signature for ${alias.address}`}
                  signature={alias.signature ?? account.signature ?? null}
                  sameAs={{ address: account.address, same: !alias.signature }}
                  onCancel={() => setSigning(null)}
                  onSave={async (written) => {
                    const saved = await api<MailAccount>(signaturePath(account, alias.address), {
                      method: written ? "PUT" : "DELETE",
                      ...(written ? { body: JSON.stringify(written) } : {}),
                    });
                    setSigning(null);
                    onAccount(saved);
                  }}
                />
              )}
              <div className="row-actions">
                <button
                  type="button"
                  className="row-action"
                  disabled={signing !== null}
                  aria-label={`Signature for ${alias.address}`}
                  onClick={() => setSigning(alias.address)}
                >
                  Signature…
                </button>
                <button
                  type="button"
                  className="row-action"
                  disabled={busy !== null || alias.state === "checking"}
                  aria-label={`Check ${alias.address} again`}
                  onClick={() =>
                    void run(alias.address, async () => {
                      await api(`${path(alias)}/check`, { method: "POST" });
                      return `Checking ${alias.address} again.`;
                    })
                  }
                >
                  Check again
                </button>
                <button
                  type="button"
                  className="row-action danger"
                  disabled={busy !== null}
                  aria-label={`Stop sending as ${alias.address}`}
                  onClick={() =>
                    void run(alias.address, async () => {
                      await api(path(alias), { method: "DELETE" });
                      return `${account.address} no longer sends as ${alias.address} here.`;
                    })
                  }
                >
                  Remove
                </button>
              </div>
            </li>
          ))}
        </ul>
      )}
      {adding ? (
        <form className="mail-alias-form" onSubmit={add} aria-label={`Another address for ${account.address} to send as`}>
          <div className="field">
            <label htmlFor={id("address")}>Address to send as</label>
            <input
              id={id("address")}
              className="path-input"
              type="email"
              value={address}
              onChange={(event) => setAddress(event.target.value)}
              autoCapitalize="none"
              spellCheck={false}
              autoComplete="off"
              required
              aria-describedby={id("address-help")}
            />
            <p id={id("address-help")} className="field-help">
              An address {account.providerName} lets this account send from. Uncloud checks it by sending a test
              message from it to {account.address}, then deletes the message.
            </p>
          </div>
          <div className="field">
            <label htmlFor={id("name")}>Name to send it under</label>
            <input
              id={id("name")}
              className="path-input"
              value={name}
              onChange={(event) => setName(event.target.value)}
              maxLength={100}
              autoComplete="off"
              aria-describedby={id("name-help")}
            />
            <p id={id("name-help")} className="field-help">
              Leave it empty to use your own.
            </p>
          </div>
          <div className="mail-connect-actions">
            <button type="button" className="button" onClick={() => setAdding(false)}>
              Cancel
            </button>
            <button className="button primary" disabled={busy !== null}>
              {busy === "add" && <LoaderCircle className="spin" size={16} />}
              Add
            </button>
          </div>
        </form>
      ) : (
        <button type="button" className="row-action mail-alias-add" onClick={() => setAdding(true)}>
          Send as another address…
        </button>
      )}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
    </div>
  );
}

/** The choices offered for removing mail from the provider, and "After…" for a time of your own. */
type RemovalChoice = "never" | "now" | "7" | "30" | "custom";

const REMOVAL_UNITS: MailRemovalUnit[] = ["hours", "days", "weeks", "months", "years"];

function removalChoice(removal: MailRemoval): RemovalChoice {
  if (removal.unit === "never") return "never";
  if (removal.amount === 0) return "now";
  if (removal.unit === "days" && (removal.amount === 7 || removal.amount === 30)) return removal.amount === 7 ? "7" : "30";
  return "custom";
}

/**
 * Whether the account's mail leaves the provider's server once Uncloud has a safe copy
 * (docs/mail.md, Removing mail from the provider): never, right away, after 7 or 30 days, or after
 * as many hours, days, weeks, months or years as somebody says. How many messages that takes off is
 * said before anything is saved, and only a yes saves it. Not offered while backups are off.
 */
function RemovalSetting({
  account,
  backups,
  onChanged,
}: {
  account: MailAccount;
  /** Whether the host's backups are on, or null until it's known. */
  backups: boolean | null;
  onChanged: (notice: string) => void;
}) {
  const removal: MailRemoval = account.removal ?? { unit: "never", amount: 0, since: null };
  const service = serviceName(account);
  const [editing, setEditing] = useState(false);
  const [choice, setChoice] = useState<RemovalChoice>("never");
  const [amount, setAmount] = useState("3");
  const [unit, setUnit] = useState<MailRemovalUnit>("months");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const id = (name: string) => `removal-${account.id}-${name}`;

  function start() {
    setChoice(removalChoice(removal));
    if (removal.unit !== "never" && removal.amount > 0) {
      setAmount(String(removal.amount));
      setUnit(removal.unit);
    }
    setError("");
    setEditing(true);
  }

  function chosen(): { unit: MailRemoval["unit"]; amount: number } | null {
    switch (choice) {
      case "never":
        return { unit: "never", amount: 0 };
      case "now":
        return { unit: "hours", amount: 0 };
      case "7":
      case "30":
        return { unit: "days", amount: Number(choice) };
      case "custom": {
        const number = Number(amount);
        return Number.isInteger(number) && number >= 1 && number <= 1000 ? { unit, amount: number } : null;
      }
    }
  }

  async function save(event: FormEvent) {
    event.preventDefault();
    const setting = chosen();
    if (!setting) {
      setError("Enter a whole number from 1 to 1,000.");
      return;
    }
    setBusy(true);
    setError("");
    try {
      if (setting.unit !== "never") {
        const count = await api<MailRemovalCount>(
          `/mail/accounts/${account.id}/removal?unit=${setting.unit}&amount=${setting.amount}`,
        );
        if (!count.backups) {
          setError(BACKUPS_FIRST);
          return;
        }
        if (!window.confirm(removalQuestion(count, service))) return;
      }
      const saved = await api<MailAccount>(`/mail/accounts/${account.id}`, {
        method: "PATCH",
        body: JSON.stringify({ removal: setting }),
      });
      setEditing(false);
      onChanged(
        setting.unit === "never"
          ? `Uncloud won’t remove any more of ${account.address}’s mail from ${service}. Mail it already removed stays here.`
          : `${account.address}: ${removalWords(saved.removal, service)}`,
      );
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t change that setting.");
    } finally {
      setBusy(false);
    }
  }

  const off = backups === false;
  const picked = chosen();
  const unchanged = picked !== null && picked.unit === removal.unit && picked.amount === removal.amount;
  const only = onlyInUncloudWords(account.copy.onlyInUncloud);
  return (
    <div className="mail-removal">
      {!editing && (
        <div className="mail-removal-summary">
          <span>Remove from {service} after it’s copied</span>
          <span className="muted">{removalChoiceWords(removal)}</span>
          {only && <span className="muted">{only}</span>}
        </div>
      )}
      {off && <span className="muted">{removal.unit === "never" ? BACKUPS_FIRST : backupsOff(service)}</span>}
      {editing ? (
        <form className="mail-alias-form" onSubmit={save} aria-label={`When ${account.address}’s mail leaves ${service}`}>
          <div className="field">
            <label htmlFor={id("choice")}>Remove from {service} after it’s copied</label>
            <select
              id={id("choice")}
              className="path-input"
              value={choice}
              onChange={(event) => setChoice(event.target.value as RemovalChoice)}
              aria-describedby={id("help")}
            >
              <option value="never">Never</option>
              <option value="now" disabled={off}>
                Right away
              </option>
              <option value="7" disabled={off}>
                After 7 days
              </option>
              <option value="30" disabled={off}>
                After 30 days
              </option>
              <option value="custom" disabled={off}>
                After…
              </option>
            </select>
            {choice === "custom" && (
              <div className="mail-removal-custom">
                <input
                  className="path-input"
                  type="number"
                  min={1}
                  max={1000}
                  step={1}
                  inputMode="numeric"
                  value={amount}
                  onChange={(event) => setAmount(event.target.value)}
                  aria-label="How many"
                  required
                />
                <select
                  className="path-input"
                  value={unit}
                  onChange={(event) => setUnit(event.target.value as MailRemovalUnit)}
                  aria-label="Hours, days, weeks, months or years"
                >
                  {REMOVAL_UNITS.map((each) => (
                    <option key={each} value={each}>
                      {each}
                    </option>
                  ))}
                </select>
                <span className="muted">after it arrives</span>
              </div>
            )}
            <p id={id("help")} className="field-help">
              Mail is only removed from {service} once it’s copied here and backed up. Drafts are never removed,
              and you can still read, search and reply to everything here.
            </p>
          </div>
          <div className="mail-connect-actions">
            <button type="button" className="button" onClick={() => setEditing(false)}>
              Cancel
            </button>
            <button className="button primary" disabled={busy || unchanged}>
              {busy && <LoaderCircle className="spin" size={16} />}
              Save
            </button>
          </div>
        </form>
      ) : (
        (!off || removal.unit !== "never") && (
          <button
            type="button"
            className="row-action mail-alias-add"
            onClick={start}
            aria-label={`Change when ${account.address}’s mail leaves ${service}`}
          >
            Change…
          </button>
        )
      )}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
    </div>
  );
}

const BACKUPS_FIRST =
  "Uncloud’s backups need to be on first, so there’s always a second copy of mail removed from your provider. An admin can turn them on in Settings, under Backup.";

/** With the setting on and backups off since, only Never can be chosen, which this says why. */
function backupsOff(service: string) {
  return `Uncloud’s backups are off, so no more mail will be removed from ${service} until they’re back on. An admin can turn them on in Settings, under Backup.`;
}

/**
 * The person's mail accounts, in a sheet beside the page: how far each copy has got, the other
 * addresses each sends as, when its mail leaves the provider, connecting another, and
 * disconnecting one, with or without its copy.
 */
/**
 * What an account is marked with wherever Mail shows it (docs/mail.md, Account colors): one of a few,
 * always in sight with its name, chosen with a click and kept on the host for every browser.
 */
function ColorSetting({
  account,
  mark,
  onChosen,
}: {
  account: MailAccount;
  /** Its mark as it's drawn now, for a host from before colors that doesn't say. */
  mark: number;
  onChosen: (account: MailAccount) => void;
}) {
  const shown: AccountColor = account.color ?? ACCOUNT_COLORS[mark % ACCOUNT_COLORS.length];
  const [error, setError] = useState("");
  // The account as the host last had it, for when the newest choice isn't kept; whether a choice is
  // on its way to the host; and the newest one picked while it was, to send once it's answered.
  const kept = useRef(account);
  const saving = useRef(false);
  const waiting = useRef<AccountColor | null>(null);
  useEffect(() => {
    // Read again from the host meanwhile; but not the choice shown while one is on its way.
    if (!saving.current) kept.current = account;
  }, [account]);

  async function choose(color: AccountColor) {
    if (color === shown) return;
    setError("");
    // Shown at once.
    onChosen({ ...account, color });
    waiting.current = color;
    // One at a time, so the host ends with the newest: picked while another is saving, it's sent
    // once that one is answered, and anything picked before it in the meantime never is.
    if (saving.current) return;
    saving.current = true;
    let failed: unknown = null;
    while (waiting.current !== null) {
      const asked = waiting.current;
      waiting.current = null;
      try {
        kept.current = await api<MailAccount>(`/mail/accounts/${account.id}`, {
          method: "PATCH",
          body: JSON.stringify({ color: asked }),
        });
        failed = null;
      } catch (failure) {
        failed = failure;
      }
    }
    saving.current = false;
    // As the host has it now: the newest choice, or, if it wouldn't keep that, the last it did.
    onChosen(kept.current);
    if (failed) setError(failed instanceof Error ? failed.message : "Couldn’t change its color.");
  }

  return (
    <fieldset className="mail-color">
      <legend>Color</legend>
      <div className="mail-color-swatches">
        {ACCOUNT_COLORS.map((color, index) => (
          <label key={color} className="mail-color-swatch" title={colorName(color)}>
            <input
              type="radio"
              name={`color-${account.id}`}
              value={color}
              checked={color === shown}
              onChange={() => void choose(color)}
              aria-label={colorName(color)}
            />
            <span className={`account-mark m${index}`} aria-hidden="true">
              {color === shown && <Check size={14} strokeWidth={3} />}
            </span>
          </label>
        ))}
      </div>
      <span className="muted">{colorName(shown)}</span>
      {error && (
        <p className="error-message mail-color-error" role="alert">
          {error}
        </p>
      )}
    </fieldset>
  );
}

/**
 * Mail › Accounts (docs/mail.md, The web app): each account with how far its copy has got, its color,
 * the addresses it sends as and when its mail leaves the provider; disconnecting one; and connecting
 * another.
 */
export function MailAccountsPage({
  accounts,
  marks,
  onChanged,
  onAliasesChanged,
  onAccount,
  onSetUpBridge,
}: {
  accounts: MailAccount[];
  marks: Map<string, number>;
  onChanged: (notice: string) => void;
  /** An alias added, checked again or removed, or a setting changed: only the accounts need reading again. */
  onAliasesChanged: (notice: string) => void;
  /** One account as it is now, after its color was changed. */
  onAccount: (account: MailAccount) => void;
  /** For an administrator: opens Settings where Proton Mail Bridge is set up. */
  onSetUpBridge?: () => void;
}) {
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState("");
  const [backups, setBackups] = useState<boolean | null>(null);

  // Whether removing mail from a provider can be offered: it needs backups on.
  useEffect(() => {
    const controller = new AbortController();
    api<{ configured: boolean }>("/backups/available", { signal: controller.signal })
      .then((available) => setBackups(available.configured))
      .catch(() => {
        // Not known: offered all the same, and saving says if backups are off.
      });
    return () => controller.abort();
  }, []);

  async function disconnect(account: MailAccount) {
    if (
      !window.confirm(
        `Disconnect ${account.address}? Uncloud stops copying it and forgets its password. Your mail stays with ${account.providerName}.`,
      )
    )
      return;
    // Deleting the copy is asked on its own, and only a yes deletes it: anything else keeps it.
    // Mail Uncloud removed from the provider may be only here, which is said plainly. The count takes in
    // what Uncloud has started removing as well, which the provider may not have let go of yet.
    const only = account.copy.onlyInUncloud ?? 0;
    const service = serviceName(account);
    const them = only === 1 ? "it" : "them";
    const keep = !window.confirm(
      only > 0
        ? `Also delete ${account.address}’s mail from this Uncloud? Uncloud has removed (or is removing) ${only.toLocaleString()} ${
            only === 1 ? "message" : "messages"
          } from ${service}, so ${only === 1 ? "it" : "they"} may only be here. OK deletes ${them} for good, and only an earlier backup will still have ${them}. Cancel keeps the mail here to read.`
        : `Also delete ${account.address}’s mail from this Uncloud? OK deletes it for good. Cancel keeps it here to read.`,
    );
    setBusy(account.id);
    setError("");
    try {
      await api(`/mail/accounts/${account.id}?keep=${keep}`, { method: "DELETE" });
      onChanged(
        keep
          ? `${account.address} is disconnected. Its mail is still here.`
          : `${account.address} is disconnected, and its mail was deleted from here.`,
      );
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t disconnect that account.");
    } finally {
      setBusy(null);
    }
  }

  return (
    <div className="mail-accounts-page">
      {accounts.length > 0 && (
        <ul className="mail-accounts">
          {accounts.map((account) => (
            <li key={account.id}>
              <span className={`account-mark m${marks.get(account.id) ?? 0}`} aria-hidden="true" />
              <div className="mail-account-text">
                <strong>{account.address}</strong>
                <span className="muted">{account.providerName}</span>
                <span className={account.copy.state === "failed" ? "mail-copy-problem" : "muted"}>
                  {copyState(account.copy)}
                </span>
                <ColorSetting account={account} mark={marks.get(account.id) ?? 0} onChosen={onAccount} />
                <SignatureSetting account={account} onAccount={onAccount} />
                <Aliases account={account} onChanged={onAliasesChanged} onAccount={onAccount} />
                <RemovalSetting account={account} backups={backups} onChanged={onAliasesChanged} />
              </div>
              <button
                type="button"
                className="row-action danger"
                disabled={busy === account.id}
                onClick={() => void disconnect(account)}
                aria-label={`Disconnect ${account.address}`}
              >
                Disconnect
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
      <section id="mail-connect" className="mail-connect" aria-labelledby="mail-connect-title">
        <h2 id="mail-connect-title" className="mail-sheet-heading">
          Connect an account
        </h2>
        <ConnectForm
          idPrefix="accounts-connect"
          onSetUpBridge={onSetUpBridge}
          onConnected={(account) =>
            onChanged(`${account.address} is connected. Uncloud is copying its mail now, newest first.`)
          }
        />
      </section>
    </div>
  );
}
