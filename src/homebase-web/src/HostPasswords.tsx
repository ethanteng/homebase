import { useEffect, useRef, useState } from "react";
import { Check, Copy, LoaderCircle } from "lucide-react";
import { api } from "./api";
import type { VaultAccount, VaultState } from "./api";
import { SettingRow, SettingsGroup, StatusLine } from "./Settings";

/**
 * The password vault (docs/vault.md), for whoever looks after Uncloud: on or off, where people
 * reach it with Bitwarden's apps, and the accounts in it and whose each is. A build without the
 * vault shows nothing. People gives each person Passwords; what's left to do here is for accounts
 * that are nobody's: invitations made here before People could, and the vaults of people deleted.
 */
export function HostPasswords({ onOpenPeople }: { onOpenPeople?: () => void } = {}) {
  const [vault, setVault] = useState<VaultState | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [copied, setCopied] = useState(false);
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

  function remove(account: VaultAccount) {
    if (
      !window.confirm(
        `Delete the vault of ${account.email}, and every password in it? This can’t be undone.`,
      ) ||
      !window.confirm(`Are you sure? Nobody will be able to get back what was in ${account.email}’s vault.`)
    )
      return;
    void change(
      `/host/vault/accounts/${encodeURIComponent(account.id)}`,
      { method: "DELETE" },
      `Deleted. ${account.email}’s vault is gone.`,
    );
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
            Turning it on starts the vault on this computer. Turning it off keeps everything in it.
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
            The vault only works with Uncloud’s built-in Access from anywhere, and this Uncloud was set up to
            use a different one. For now, the vault can only be reached on this computer.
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
            Passwords are the last thing you want only one copy of. Set up Offsite backup below, which
            includes the vault.
          </StatusLine>
        )}
      </SettingRow>
      {vault.running && (
        <SettingRow label="Accounts">
          {vault.accountsDetail && (
            <p className="error-message" role="alert">
              {vault.accountsDetail}
            </p>
          )}
          <p className="field-help">
            Give someone Passwords under{" "}
            {onOpenPeople ? (
              <button type="button" className="link-button" onClick={onOpenPeople}>
                People
              </button>
            ) : (
              "People"
            )}
            , with the email address they’ll use to sign in to Bitwarden. Uncloud never sends anything to it.
          </p>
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
                      `Invitation withdrawn. ${account.email} can’t use the vault now.`,
                    )
                  }
                  onEnable={() =>
                    void change(
                      `/host/vault/accounts/${encodeURIComponent(account.id)}/enable`,
                      { method: "POST" },
                      account.registered
                        ? `Turned on. ${account.email} can sign in again.`
                        : `Invited again. ${account.email} can create an account now.`,
                    )
                  }
                  onDelete={() => remove(account)}
                  onDisable={() =>
                    void change(
                      `/host/vault/accounts/${encodeURIComponent(account.id)}/disable`,
                      { method: "POST" },
                      `Turned off. ${account.email} is signed out of Bitwarden and can’t sign in.`,
                    )
                  }
                />
              ))}
            </ul>
          )}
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
 * One account, whose it is, and how it stands. A person's own is looked after under People, so
 * there's nothing to do about it here. One that's nobody's has what's left: taking an invitation
 * back, which turns its account off rather than removing it, so somebody who made theirs at that
 * moment loses nothing; turning a made one off; turning either on again; and, once off, deleting it.
 */
function Account({
  account,
  busy,
  onWithdraw,
  onEnable,
  onDelete,
  onDisable,
}: {
  account: VaultAccount;
  busy: boolean;
  onWithdraw: () => void;
  onEnable: () => void;
  onDelete: () => void;
  onDisable: () => void;
}) {
  const owned = account.person !== null;
  const stands = !account.enabled
    ? account.registered
      ? "Turned off"
      : "Invitation withdrawn"
    : !account.registered
      ? "Invited · hasn’t created an account yet"
      : account.lastActive
        ? `Last used ${account.lastActive}`
        : "Account created";
  const whose = owned
    ? account.person
    : account.formerly
      ? "Somebody who’s been deleted"
      : "Nobody here";
  return (
    <li>
      <span>{account.email}</span>{" "}
      <span className="setting-sub">
        {whose} · {stands}
      </span>
      {!owned && !account.enabled && (
        <>
          <button type="button" className="button secondary" onClick={onEnable} disabled={busy}>
            {account.registered ? "Turn on" : "Invite again"}
          </button>
          <button type="button" className="button secondary danger" onClick={onDelete} disabled={busy}>
            Delete
          </button>
        </>
      )}
      {!owned && account.enabled && (
        <button
          type="button"
          className="button secondary"
          onClick={account.registered ? onDisable : onWithdraw}
          disabled={busy}
        >
          {account.registered ? "Turn off" : "Take back"}
        </button>
      )}
    </li>
  );
}
