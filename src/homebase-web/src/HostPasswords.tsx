import { useEffect, useRef, useState } from "react";
import { Check, Copy, LoaderCircle } from "lucide-react";
import { api } from "./api";
import type { VaultAccount, VaultState } from "./api";
import { SettingRow, SettingsGroup, StatusLine, Switch } from "./Settings";

/**
 * The password vault (docs/vault.md), for whoever looks after Uncloud: on or off, where people
 * reach it with Bitwarden's apps, and the accounts in it and whose each is. A build without the
 * vault shows nothing. People gives each person Passwords; what's left to do here is for accounts
 * that are nobody's: invitations made here before People could, and the vaults of people deleted.
 */
export function HostPasswords({
  onOpenPeople,
  onOpenAccess,
  onOpenBackup,
  backedUp = null,
  backupPaused = false,
}: {
  onOpenPeople?: () => void;
  /** Opens Access from anywhere, which Bitwarden's apps need. */
  onOpenAccess?: () => void;
  /** Opens Backup, which keeps a second copy of everyone's passwords. */
  onOpenBackup?: () => void;
  /** Whether Offsite backup is on, or null where that isn't known or is still getting ready. */
  backedUp?: boolean | null;
  /** Backup is on but paused, so it is not copying new passwords. */
  backupPaused?: boolean;
} = {}) {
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
  // A person's own vault is looked after under People. What's left here is the ones nobody owns.
  const people = vault.accounts?.filter((account) => account.person !== null).length ?? 0;
  const unowned = vault.accounts?.filter((account) => account.person === null) ?? [];

  return (
    <>
      <SettingsGroup>
        <SettingRow
          label={<span id="vault-label">Passwords</span>}
          value={
            <>
              {!vault.on ? "Off" : starting ? "Starting…" : <span className="ok">On</span>}
              <small className="setting-sub">
                {vault.on
                  ? "Turning it off keeps every password. Nobody can open them until it’s on again."
                  : "Turning it on starts the password vault on this Mac. Turning it off later keeps everything in it."}
              </small>
            </>
          }
          action={
            <Switch
              on={vault.on}
              onChange={(enabled) => void change("/host/vault", { method: "PUT", body: JSON.stringify({ enabled }) })}
              labelledBy="vault-label"
              disabled={busy}
            />
          }
        >
          {error && (
            <p className="error-message" role="alert">
              {error}
            </p>
          )}
          {starting && (
            <p className="field-help">
              <LoaderCircle size={15} className="spin" /> {vault.detail ?? "Starting the vault."}
            </p>
          )}
        </SettingRow>
        {vault.on && vault.outside === "off" && (
          <StatusLine
            tone="warn"
            action={
              onOpenAccess && (
                <button type="button" className="button secondary" onClick={onOpenAccess}>
                  Turn on Access from anywhere
                </button>
              )
            }
          >
            Bitwarden’s apps can’t reach Passwords
            <small>They need Access from anywhere, which is off.</small>
          </StatusLine>
        )}
        {vault.on && vault.outside === "unsupported" && (
          <StatusLine tone="warn">
            Bitwarden’s apps can’t reach Passwords
            <small>
              They need Uncloud’s built-in Access from anywhere, and this Uncloud was set up to use a different one.
              For now, Passwords only works on this Mac.
            </small>
          </StatusLine>
        )}
        {vault.on && vault.address && (
          <SettingRow
            label="Server address"
            value={
              <>
                <span className="setting-path">{vault.address}</span>
                <small className="setting-sub">
                  In Bitwarden, choose <strong>Self-hosted</strong> and paste this as the server URL.
                </small>
              </>
            }
            action={
              <button type="button" className="button secondary" onClick={() => void copy(vault.address!)}>
                {copied ? <Check size={15} /> : <Copy size={15} />}
                {copied ? "Copied" : "Copy"}
              </button>
            }
          />
        )}
        {vault.running && (
          <SettingRow
            label="Who can use it"
            value={
              <>
                <span className="setting-strong">
                  {people === 1 ? "1 person" : `${people} people`}
                </span>
                <small className="setting-sub">
                  Turn Passwords on for someone in People, with the email address they’ll use in Bitwarden.
                  Uncloud doesn’t send email to it.
                </small>
              </>
            }
            action={
              onOpenPeople && (
                <button type="button" className="button secondary" onClick={onOpenPeople}>
                  Open People
                </button>
              )
            }
          >
            {vault.accountsDetail && (
              <p className="error-message" role="alert">
                {vault.accountsDetail}
              </p>
            )}
          </SettingRow>
        )}
        {vault.on && backedUp === true && !backupPaused && (
          <StatusLine tone="ok">Included in the nightly offsite backup</StatusLine>
        )}
        {vault.on && backupPaused && (
          <StatusLine
            tone="warn"
            action={
              onOpenBackup && (
                <button type="button" className="button secondary" onClick={onOpenBackup}>
                  Open Backup
                </button>
              )
            }
          >
            New passwords aren’t being backed up
            <small>Backups are paused, so they stay only on this Mac until you resume.</small>
          </StatusLine>
        )}
        {vault.on && backedUp === false && !backupPaused && (
          <StatusLine
            tone="warn"
            action={
              onOpenBackup && (
                <button type="button" className="button secondary" onClick={onOpenBackup}>
                  Set up Backup
                </button>
              )
            }
          >
            There’s only one copy of these passwords
            <small>Turn on Backup so they survive losing this Mac.</small>
          </StatusLine>
        )}
      </SettingsGroup>
      {vault.running && unowned.length > 0 && (
        <SettingsGroup
          title="Vaults without an owner"
          note="Left by people who were removed, or invited here before People could give out Passwords."
        >
          <ul className="status-list vault-accounts">
            {unowned.map((account) => (
              <Account
                key={account.id}
                account={account}
                busy={busy}
                onWithdraw={() =>
                  void change(
                    `/host/vault/invitations/${encodeURIComponent(account.id)}`,
                    { method: "DELETE" },
                    `Invitation canceled. ${account.email} can’t use the vault now.`,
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
        </SettingsGroup>
      )}
      {notice && (
        <p className="library-note" role="status">
          {notice}
        </p>
      )}
    </>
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
      : "Invitation canceled"
    : !account.registered
      ? "Invited · not signed up yet"
      : account.lastActive
        ? `Last used ${account.lastActive}`
        : "Signed up";
  const whose = owned ? account.person : account.formerly ? "Owner removed" : "No owner";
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
            Delete vault…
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
          {account.registered ? "Turn off" : "Cancel invitation"}
        </button>
      )}
    </li>
  );
}
