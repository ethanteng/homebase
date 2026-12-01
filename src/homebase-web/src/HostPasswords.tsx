import { useEffect, useRef, useState } from "react";
import type { FormEvent } from "react";
import { Check, Copy, LoaderCircle, UserPlus } from "lucide-react";
import { api } from "./api";
import type { VaultAccount, VaultState } from "./api";
import { SettingRow, SettingsGroup, StatusLine } from "./Settings";

/**
 * The password vault (docs/vault.md), for whoever looks after Uncloud: on or off, where people
 * reach it with Bitwarden's apps, and who may make an account in it. A build without the vault
 * shows nothing. Until People invites everybody (the design's next phase), addresses are invited
 * from here.
 */
export function HostPasswords() {
  const [vault, setVault] = useState<VaultState | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [copied, setCopied] = useState(false);
  const [email, setEmail] = useState("");
  const [notice, setNotice] = useState("");
  // Counts changes as they start and as they finish. A refresh that began before one finished
  // can answer after it with how things stood before, so it's dropped rather than shown over it.
  const changes = useRef(0);

  useEffect(() => {
    const controller = new AbortController();
    const read = () => {
      const began = changes.current;
      return api<VaultState>("/host/vault", { signal: controller.signal })
        .then((state) => {
          if (changes.current === began) setVault(state);
        })
        .catch(() => {
          // An older host, or one that couldn't answer. The rest of Settings is still worth showing.
        });
    };
    void read();
    // The vault starting, the tunnel opening to carry it, and invitations being taken up all
    // happen on their own; this is how they show without a reload.
    const timer = window.setInterval(() => void read(), 5000);
    return () => {
      controller.abort();
      window.clearInterval(timer);
    };
  }, []);

  async function change(path: string, init: RequestInit, done = "") {
    setBusy(true);
    setError("");
    setNotice("");
    changes.current += 1;
    try {
      setVault(await api<VaultState>(path, init));
      setNotice(done);
      return true;
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t change that just now.");
      return false;
    } finally {
      changes.current += 1;
      setBusy(false);
    }
  }

  async function invite(event: FormEvent) {
    event.preventDefault();
    const address = email.trim();
    if (!address) return;
    const invited = await change(
      "/host/vault/invitations",
      { method: "POST", body: JSON.stringify({ email: address }) },
      `Invited. ${address} can make an account now.`,
    );
    if (invited) setEmail("");
  }

  async function copy(address: string) {
    try {
      await navigator.clipboard.writeText(address);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      // Clipboard access can be refused; the address is on screen to be read either way.
    }
  }

  if (!vault || !vault.carried) return null;
  const starting = vault.on && !vault.running;

  return (
    <SettingsGroup
      title="Passwords"
      note="A password manager for the household, kept on this Uncloud. Everyone uses Bitwarden’s free apps."
    >
      <SettingRow
        label={<span id="vault-label">Password vault</span>}
        value={
          !vault.on ? (
            "Off"
          ) : starting ? (
            "Starting…"
          ) : vault.address ? (
            <a className="setting-link" href={vault.address} target="_blank" rel="noreferrer">
              {vault.address}
            </a>
          ) : (
            "On · this computer only"
          )
        }
        action={
          <button
            type="button"
            role="switch"
            className="switch"
            aria-checked={vault.on}
            aria-labelledby="vault-label"
            onClick={() => void change("/host/vault", { method: "PUT", body: JSON.stringify({ enabled: !vault.on }) })}
            disabled={busy}
          />
        }
      >
        {error && (
          <p className="error-message" role="alert">
            {error}
          </p>
        )}
        {!vault.on && (
          <p className="field-help">
            Turning it on starts the vault on this computer. Turning it off again keeps everything in it.
          </p>
        )}
        {starting && (
          <p className="field-help">
            <LoaderCircle size={15} className="spin" /> {vault.detail ?? "Starting the vault."}
          </p>
        )}
        {vault.on && vault.outside === "off" && (
          <StatusLine tone="warn">
            Bitwarden’s apps reach the vault over the internet, so turn on Access from anywhere as well.
          </StatusLine>
        )}
        {vault.on && vault.outside === "unsupported" && (
          <StatusLine tone="warn">
            Only Uncloud’s own way of reaching it from anywhere carries the vault, and this Uncloud was set
            up to use another. The vault can only be reached on this computer.
          </StatusLine>
        )}
        {vault.on && vault.address && (
          <div className="setting-buttons">
            <button type="button" className="button secondary" onClick={() => void copy(vault.address!)}>
              {copied ? <Check size={15} /> : <Copy size={15} />}
              {copied ? "Copied" : "Copy address"}
            </button>
            <span className="field-help">
              In Bitwarden’s app, choose Self-hosted and enter this address.
            </span>
          </div>
        )}
        {vault.on && (
          <StatusLine tone="info">
            Passwords are the last thing to keep only one copy of. Set up Offsite backup below, which
            includes the vault.
          </StatusLine>
        )}
      </SettingRow>
      {vault.running && (
        <SettingRow label="Who can make an account">
          {vault.accountsDetail && (
            <p className="error-message" role="alert">
              {vault.accountsDetail}
            </p>
          )}
          {vault.accounts && vault.accounts.length > 0 && (
            <ul className="status-list vault-accounts">
              {vault.accounts.map((account) => (
                <Account
                  key={account.id}
                  account={account}
                  busy={busy}
                  onWithdraw={() =>
                    void change(
                      `/host/vault/invitations/${encodeURIComponent(account.id)}`,
                      { method: "DELETE" },
                      `Taken back. ${account.email} can’t use the vault now.`,
                    )
                  }
                  onEnable={() =>
                    void change(
                      `/host/vault/accounts/${encodeURIComponent(account.id)}/enable`,
                      { method: "POST" },
                      account.registered
                        ? `Turned on. ${account.email} can sign in again.`
                        : `Invited again. ${account.email} can make an account now.`,
                    )
                  }
                />
              ))}
            </ul>
          )}
          <form className="setting-buttons" onSubmit={(event) => void invite(event)}>
            <label htmlFor="vault-invite" className="sr-only">
              Email address to invite
            </label>
            <input
              id="vault-invite"
              className="path-input"
              type="email"
              autoComplete="off"
              spellCheck={false}
              placeholder="name@example.com"
              value={email}
              onChange={(event) => setEmail(event.target.value)}
            />
            <button type="submit" className="button primary" disabled={busy || !email.trim()}>
              {busy ? <LoaderCircle size={15} className="spin" /> : <UserPlus size={15} />}
              Invite
            </button>
          </form>
          <p className="field-help">
            They make their account in Bitwarden’s app, or at the address above, with the address you
            invite and a master password of their own that nobody else ever sees. Nothing is emailed to it.
          </p>
          {notice && (
            <p className="library-note" role="status">
              {notice}
            </p>
          )}
        </SettingRow>
      )}
    </SettingsGroup>
  );
}

/**
 * One address, how it stands, and the one thing to do about it. Taking an invitation back turns
 * its account off rather than removing it, so somebody who made theirs at that moment loses nothing:
 * theirs shows as turned off, to turn on again.
 */
function Account({
  account,
  busy,
  onWithdraw,
  onEnable,
}: {
  account: VaultAccount;
  busy: boolean;
  onWithdraw: () => void;
  onEnable: () => void;
}) {
  const action = !account.enabled
    ? { label: account.registered ? "Turn on" : "Invite again", onClick: onEnable }
    : !account.registered
      ? { label: "Take back", onClick: onWithdraw }
      : null;
  return (
    <li>
      <span>{account.email}</span>{" "}
      <span className="setting-sub">
        {!account.enabled
          ? account.registered
            ? "Turned off"
            : "Taken back"
          : !account.registered
            ? "Invited · hasn’t made the account yet"
            : account.lastActive
              ? `Last used ${account.lastActive}`
              : "Made"}
      </span>
      {action && (
        <button type="button" className="button secondary" onClick={action.onClick} disabled={busy}>
          {action.label}
        </button>
      )}
    </li>
  );
}
