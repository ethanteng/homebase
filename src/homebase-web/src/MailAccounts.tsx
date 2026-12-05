import { useEffect, useRef, useState } from "react";
import type { FormEvent } from "react";
import { LoaderCircle, X } from "lucide-react";
import { api } from "./api";
import { copyState } from "./mailApi";
import type { MailAccount, MailProvider } from "./mailApi";

/**
 * Connecting a mail account (docs/mail.md, Connecting accounts): the address and its password, and
 * the service when Uncloud can't tell it from the address. Uncloud signs in to both servers before
 * keeping anything, and says in words what went wrong when it can't.
 */
export function ConnectForm({
  onConnected,
  idPrefix = "connect",
}: {
  onConnected: (account: MailAccount) => void;
  /** Keeps the form's ids apart when it's on the page and in the sheet at once. */
  idPrefix?: string;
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
      <div className="field">
        <label htmlFor={id("password")}>Password</label>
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
          {chosen && !custom
            ? chosen.hint
            : "Most services want an app password here, made in their settings, rather than the password you sign in with."}
        </p>
      </div>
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
        <button className="button primary" disabled={busy}>
          {busy && <LoaderCircle className="spin" size={16} />}
          {busy ? "Signing in…" : "Connect"}
        </button>
      </div>
      <p className="field-help">
        Uncloud signs in to check, then keeps a copy of this account’s mail here, newest first. It stays
        with your provider too.
      </p>
    </form>
  );
}

/**
 * The person's mail accounts, in a sheet beside the page: how far each copy has got, connecting
 * another, and disconnecting one, with or without its copy.
 */
export function MailAccountsSheet({
  open,
  accounts,
  marks,
  onClose,
  onChanged,
}: {
  open: boolean;
  accounts: MailAccount[];
  marks: Map<string, number>;
  onClose: () => void;
  onChanged: (notice: string) => void;
}) {
  const sheet = useRef<HTMLDialogElement>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState("");

  useEffect(() => {
    if (open && !sheet.current?.open) sheet.current?.showModal();
    if (!open && sheet.current?.open) sheet.current.close();
  }, [open]);

  async function disconnect(account: MailAccount) {
    if (
      !window.confirm(
        `Disconnect ${account.address}? Uncloud stops copying it and forgets its password. Your mail stays with ${account.providerName}.`,
      )
    )
      return;
    // Deleting the copy is asked on its own, and only a yes deletes it: anything else keeps it.
    const keep = !window.confirm(
      `Delete the copy of ${account.address}’s mail on this Uncloud too? OK deletes it from here for good. Cancel keeps it to read.`,
    );
    setBusy(account.id);
    setError("");
    try {
      await api(`/mail/accounts/${account.id}?keep=${keep}`, { method: "DELETE" });
      onChanged(
        keep
          ? `${account.address} is disconnected. Its copy is kept here.`
          : `${account.address} is disconnected, and its copy deleted from here.`,
      );
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t disconnect that account.");
    } finally {
      setBusy(null);
    }
  }

  return (
    <dialog ref={sheet} className="side-sheet" aria-labelledby="mail-accounts-title" onClose={onClose}>
      <div className="side-sheet-body">
        <div className="dialog-header">
          <h2 id="mail-accounts-title">Mail accounts</h2>
          <button type="button" className="icon-button" aria-label="Close" onClick={onClose}>
            <X size={20} />
          </button>
        </div>
        {accounts.length > 0 && (
          <ul className="mail-accounts">
            {accounts.map((account) => (
              <li key={account.id}>
                <span className={`account-mark m${marks.get(account.id) ?? 0}`} aria-hidden="true" />
                <span className="mail-account-text">
                  <strong>{account.address}</strong>
                  <span className="muted">{account.providerName}</span>
                  <span className={account.copy.state === "failed" ? "mail-copy-problem" : "muted"}>
                    {copyState(account.copy)}
                  </span>
                </span>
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
        <h3 className="mail-sheet-heading">Connect an account</h3>
        <ConnectForm
          idPrefix="sheet-connect"
          onConnected={(account) =>
            onChanged(`${account.address} is connected. Uncloud is copying its mail now, newest first.`)
          }
        />
      </div>
    </dialog>
  );
}
