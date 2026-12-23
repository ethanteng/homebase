import { useCallback, useEffect, useRef, useState } from "react";
import type { FormEvent } from "react";
import { Check, ChevronRight, Copy, KeyRound, LoaderCircle, Lock, LockOpen, RefreshCw, Trash2, UserPlus, X } from "lucide-react";
import { api, formatSize } from "./api";
import type { ManagedUser, PasswordsPage, User } from "./api";
import Notice from "./Notice";
import { WORDS } from "./words";

interface Props {
  me: User;
}

// A whole number from 0 up to (not including) `limit`, from the browser's own random numbers.
// Draws that would favour the low numbers are thrown away and drawn again, so every one is as
// likely as the next.
function randomBelow(limit: number) {
  const ceiling = Math.floor(0x1_0000_0000 / limit) * limit;
  const draw = new Uint32Array(1);
  do crypto.getRandomValues(draw);
  while (draw[0] >= ceiling);
  return draw[0] % limit;
}

/** Four everyday words and a number, like "maple-river-candle-harbor-427": about 50 bits. */
export function suggestPassword() {
  const words = Array.from({ length: 4 }, () => WORDS[randomBelow(WORDS.length)]);
  return `${words.join("-")}-${100 + randomBelow(900)}`;
}

/**
 * Who has an account on this host, in a short list: their name, how much they keep, their role, and
 * whether Passwords and Mail are on. Choosing somebody opens their details beside it, where all of
 * that is changed, and they're given a new password, blocked from signing in, or deleted. Only an
 * admin ever sees this.
 */
export default function UsersPanel({ me }: Props) {
  const [users, setUsers] = useState<ManagedUser[] | null>(null);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const dismissNotice = useCallback(() => setNotice(""), []);
  const [busy, setBusy] = useState<string | null>(null);
  // Whose details are open beside the list, if anybody's.
  const [openId, setOpenId] = useState<string | null>(null);
  const details = useRef<HTMLDialogElement>(null);
  const [adding, setAdding] = useState(false);
  const [username, setUsername] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [password, setPassword] = useState("");
  const [isAdmin, setIsAdmin] = useState(false);
  const [copied, setCopied] = useState(false);
  // The username follows the name until somebody types one of their own.
  const [usernameTyped, setUsernameTyped] = useState(false);
  const sheet = useRef<HTMLDialogElement>(null);
  // Whether the password vault is on, so People has a Passwords column (docs/vault.md).
  const [vaultOn, setVaultOn] = useState(false);

  // The side panel is a dialog, so focus stays in it and Escape closes it.
  useEffect(() => {
    if (adding && !sheet.current?.open) sheet.current?.showModal();
    if (!adding && sheet.current?.open) sheet.current.close();
  }, [adding]);

  // Somebody's details, as the list has them now: gone once they're deleted, which closes them.
  const open = users?.find((user) => user.id === openId) ?? null;
  const showing = open !== null;
  useEffect(() => {
    if (showing && !details.current?.open) details.current?.showModal();
    if (!showing && details.current?.open) details.current.close();
  }, [showing]);

  function choose(user: ManagedUser) {
    setError("");
    setOpenId(user.id);
  }

  function startAdding() {
    setUsername("");
    setDisplayName("");
    setPassword(suggestPassword());
    setIsAdmin(false);
    setUsernameTyped(false);
    setError("");
    setNotice("");
    setAdding(true);
  }

  async function copyPassword() {
    try {
      await navigator.clipboard.writeText(password);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      // Clipboard access can be refused; the password is on screen to read out either way.
    }
  }

  async function load() {
    try {
      setUsers(await api<ManagedUser[]>("/users"));
      setError("");
    } catch (failure) {
      setError(
        failure instanceof Error
          ? failure.message
          : "Couldn’t load people.",
      );
    }
  }

  useEffect(() => {
    void load();
    const controller = new AbortController();
    api<PasswordsPage>("/vault", { signal: controller.signal })
      .then((page) => setVaultOn(page.on))
      .catch(() => {
        // An older host, or one that couldn't answer: People without Passwords.
      });
    return () => controller.abort();
  }, []);

  /** Runs one change against one account, then reloads so the list can't drift. */
  async function change(id: string, action: () => Promise<unknown>) {
    setBusy(id);
    setError("");
    setNotice("");
    try {
      await action();
      await load();
    } catch (failure) {
      setError(
        failure instanceof Error ? failure.message : "That change didn’t work.",
      );
    } finally {
      setBusy(null);
    }
  }

  async function add(event: FormEvent) {
    event.preventDefault();
    setBusy("new");
    setError("");
    setNotice("");
    try {
      await api<User>("/users", {
        method: "POST",
        body: JSON.stringify({
          username,
          displayName: displayName || username,
          password,
          isAdmin,
        }),
      });
      setUsername("");
      setDisplayName("");
      setPassword("");
      setIsAdmin(false);
      setAdding(false);
      setNotice(`${displayName || username} can sign in now as ${username}.`);
      await load();
    } catch (failure) {
      setError(
        failure instanceof Error
          ? failure.message
          : "Couldn’t add that person.",
      );
    } finally {
      setBusy(null);
    }
  }

  async function remove(user: ManagedUser) {
    if (
      !window.confirm(
        `Delete ${user.displayName}’s account? Their files stay on the drive.${user.calendar?.links ? " Their booking links stop working for good." : ""}`,
      )
    )
      return;
    // Their password vault is asked about on its own: it goes only if somebody says so.
    const vault =
      user.vault !== null &&
      window.confirm(
        `Delete ${user.displayName}’s password vault too, and every password in it? OK deletes it for good. Cancel keeps it, turned off, in Settings.`,
      );
    await change(user.id, async () => {
      const result = await api<{ filesRemainAt: string | null; alsoAt?: string | null }>(
        `/users/${user.id}${vault ? "?vault=delete" : ""}`,
        { method: "DELETE" },
      );
      setNotice(
        result.filesRemainAt
          ? `Account deleted. Their files are still at ${result.filesRemainAt}${result.alsoAt ? ` and ${result.alsoAt}` : ""}.`
          : "Account deleted. Their files weren’t touched.",
      );
    });
  }

  async function turnOnPasswords(user: ManagedUser) {
    const email = window.prompt(
      `The email address ${user.displayName} will use to sign in to Bitwarden. Uncloud never sends anything to it.`,
    );
    if (!email?.trim()) return;
    await change(user.id, async () => {
      await api(`/users/${user.id}/vault`, {
        method: "PUT",
        body: JSON.stringify({ on: true, email: email.trim() }),
      });
      setNotice(`${user.displayName} can create their vault now, using ${email.trim().toLowerCase()}. Their Passwords page explains how.`);
    });
  }

  async function passwordsAgain(user: ManagedUser) {
    await change(user.id, async () => {
      await api(`/users/${user.id}/vault`, { method: "PUT", body: JSON.stringify({ on: true }) });
      setNotice(`Passwords is on again for ${user.displayName}, with their vault as it was.`);
    });
  }

  async function turnOffPasswords(user: ManagedUser) {
    if (
      !window.confirm(
        `Turn Passwords off for ${user.displayName}? They’ll be signed out of Bitwarden everywhere. Their vault is kept in case you turn it back on.`,
      )
    )
      return;
    await change(user.id, async () => {
      await api(`/users/${user.id}/vault`, { method: "PUT", body: JSON.stringify({ on: false }) });
      setNotice(`Passwords is off for ${user.displayName}. Their vault is kept.`);
    });
  }

  async function deleteVault(user: ManagedUser) {
    if (
      !window.confirm(
        `Delete ${user.displayName}’s password vault, and every password in it? This can’t be undone.`,
      ) ||
      !window.confirm(
        `Are you sure? Nobody will be able to get back what was in ${user.displayName}’s vault. What they shared into the household’s organization stays there.`,
      )
    )
      return;
    await change(user.id, async () => {
      await api(`/users/${user.id}/vault`, { method: "DELETE" });
      setNotice(`${user.displayName}’s vault is deleted.`);
    });
  }

  async function turnOnMail(user: ManagedUser) {
    await change(user.id, async () => {
      await api(`/users/${user.id}/mail`, { method: "PUT", body: JSON.stringify({ on: true }) });
      // A person who can't sign in isn't copied until they can: the engine only runs accounts of
      // people whose Uncloud account is turned on.
      setNotice(
        user.disabledAt
          ? user.mail.accounts > 0
            ? `Mail is on for ${user.displayName}. Copying starts when they can sign in.`
            : `Mail is on for ${user.displayName}.`
          : user.mail.accounts > 0
            ? `Mail is on again for ${user.displayName}. Their accounts are copying again.`
            : `Mail is on for ${user.displayName}.`,
      );
    });
  }

  async function turnOffMail(user: ManagedUser) {
    if (
      user.mail.accounts > 0 &&
      !window.confirm(
        `Turn Mail off for ${user.displayName}? Their accounts will stop copying and sending. Their accounts and mail are kept in case you turn it back on.`,
      )
    )
      return;
    await change(user.id, async () => {
      await api(`/users/${user.id}/mail`, { method: "PUT", body: JSON.stringify({ on: false }) });
      setNotice(
        user.mail.accounts > 0
          ? `Mail is off for ${user.displayName}. Their accounts and mail are kept.`
          : `Mail is off for ${user.displayName}.`,
      );
    });
  }

  async function turnCalendar(user: ManagedUser, on: boolean) {
    const kept = (user.calendar?.accounts ?? 0) > 0;
    const links = user.calendar?.links;
    if (!on && (kept || links)) {
      const warning = kept
        ? `Their calendars will stop updating${links ? ", and their booking links will stop working" : ""}. Their accounts are kept in case you turn it back on.`
        : "Their booking links will stop working.";
      if (!window.confirm(`Turn Calendar off for ${user.displayName}? ${warning}`)) return;
    }
    await change(user.id, async () => {
      await api(`/users/${user.id}/calendar`, { method: "PUT", body: JSON.stringify({ on }) });
      setNotice(
        on
          ? `Calendar is on for ${user.displayName}.`
          : `Calendar is off for ${user.displayName}.${kept ? " Their accounts are kept." : ""}`,
      );
    });
  }

  // Chat is on for everybody until it's turned off (docs/chat.md). Off, they can't open it; their
  // conversations and messages are kept for when it's on again.
  async function turnChat(user: ManagedUser, on: boolean) {
    await change(user.id, async () => {
      await api(`/users/${user.id}/chat`, { method: "PUT", body: JSON.stringify({ on }) });
      setNotice(
        on
          ? `Chat is on again for ${user.displayName}.`
          : `Chat is off for ${user.displayName}. Their messages and channels are kept in case you turn it back on.`,
      );
    });
  }

  async function resetPassword(user: ManagedUser) {
    const next = window.prompt(
      `New password for ${user.displayName}. They’ll be signed out everywhere.`,
    );
    if (!next) return;
    await change(user.id, async () => {
      await api(`/users/${user.id}`, {
        method: "PATCH",
        body: JSON.stringify({ password: next }),
      });
      setNotice(`${user.displayName} has a new password.`);
    });
  }

  return (
    <>
      <div className="page-heading">
        <h1>People</h1>
        <div className="heading-actions">
          <button
            className="button secondary refresh-button"
            onClick={() => void load()}
            aria-label="Refresh"
            title="Refresh"
          >
            <RefreshCw size={16} />
          </button>
          <button className="button primary" onClick={startAdding}>
            <UserPlus size={17} />
            Add person
          </button>
        </div>
      </div>
      {notice && !open && <Notice text={notice} onDismiss={dismissNotice} />}
      {error && !adding && !open && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <section className="file-panel" aria-label="People">
        {users === null ? (
          <div className="file-loading" role="status">
            <LoaderCircle className="spin" size={22} />
            Loading…
          </div>
        ) : (
          <div className="table-scroll">
            <table className="people-table">
              <thead>
                <tr>
                  <th>Name</th>
                  <th className="size-cell">Storage</th>
                  <th className="role-cell">Role</th>
                  {vaultOn && <th>Passwords</th>}
                  <th>Mail</th>
                  {users.some((user) => user.calendar) && <th>Calendar</th>}
                  <th>
                    <span className="sr-only">Details</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {users.map((user) => (
                  <tr
                    key={user.id}
                    className={`${user.disabledAt ? "turned-off" : ""}${user.id === openId ? " chosen" : ""}`.trim() || undefined}
                    onClick={() => choose(user)}
                  >
                    <td>
                      <button type="button" className="person-cell person-open" onClick={() => choose(user)}>
                        <span className="person-avatar" aria-hidden="true">
                          {(user.displayName || user.username).slice(0, 1).toUpperCase()}
                        </span>
                        <span>
                          <strong>
                            {user.displayName}
                            {user.id === me.id && <span className="you"> (you)</span>}
                          </strong>{" "}
                          <span className="muted">
                            @{user.username}
                            {user.disabledAt && " · can’t sign in"}
                          </span>
                        </span>
                      </button>
                    </td>
                    <td className="size-cell">
                      {user.usedBytes === null ? "—" : formatSize(user.usedBytes)}
                    </td>
                    <td className="role-cell">{user.isAdmin ? "Admin" : "Member"}</td>
                    {vaultOn && (
                      <td>
                        <State {...passwordsState(user)} />
                      </td>
                    )}
                    <td>
                      <State {...accountsState(user.mail)} />
                    </td>
                    {user.calendar && (
                      <td>
                        <State {...accountsState(user.calendar)} />
                      </td>
                    )}
                    <td className="person-chevron">
                      <ChevronRight size={18} aria-hidden="true" />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
      <dialog
        ref={details}
        className="side-sheet person-sheet"
        aria-labelledby="person-title"
        onClose={() => setOpenId(null)}
      >
        {open && (
          <div className="side-sheet-body">
            <div className="dialog-header">
              <div className="person-cell">
                <span className="person-avatar" aria-hidden="true">
                  {(open.displayName || open.username).slice(0, 1).toUpperCase()}
                </span>
                <span>
                  <h2 id="person-title">
                    {open.displayName}
                    {open.id === me.id && <span className="you"> (you)</span>}
                  </h2>
                  <span className="muted">
                    @{open.username}
                    {open.usedBytes !== null && ` · ${formatSize(open.usedBytes)}`}
                  </span>
                </span>
              </div>
              <button type="button" className="icon-button" aria-label="Close" onClick={() => setOpenId(null)}>
                <X size={20} />
              </button>
            </div>
            {open.disabledAt && (
              <p className="person-blocked">
                <Lock size={16} aria-hidden="true" />
                {open.displayName} can’t sign in. Their files and settings are kept.
              </p>
            )}
            <div className="person-setting">
              <span className="person-setting-text">
                <strong>Role</strong>
                <span className="muted">
                  {open.isAdmin ? "Can also add people and change settings" : "Sees only their own files"}
                </span>
              </span>
              <select
                className="role-select"
                aria-label={`Role for ${open.displayName}`}
                value={open.isAdmin ? "admin" : "member"}
                disabled={busy === open.id}
                onChange={(event) =>
                  void change(open.id, () =>
                    api(`/users/${open.id}`, {
                      method: "PATCH",
                      body: JSON.stringify({ isAdmin: event.target.value === "admin" }),
                    }),
                  )
                }
              >
                <option value="member">Member</option>
                <option value="admin">Admin</option>
              </select>
            </div>
            {vaultOn && (
              <PersonPasswords
                user={open}
                busy={busy === open.id}
                onTurnOn={() => void turnOnPasswords(open)}
                onAgain={() => void passwordsAgain(open)}
                onTurnOff={() => void turnOffPasswords(open)}
                onDelete={() => void deleteVault(open)}
              />
            )}
            <PersonAccounts
              name="Mail"
              user={open}
              setting={open.mail}
              busy={busy === open.id}
              onTurnOn={() => void turnOnMail(open)}
              onTurnOff={() => void turnOffMail(open)}
            />
            {open.calendar && (
              <PersonAccounts
                name="Calendar"
                user={open}
                setting={open.calendar}
                busy={busy === open.id}
                onTurnOn={() => void turnCalendar(open, true)}
                onTurnOff={() => void turnCalendar(open, false)}
              />
            )}
            {open.chat && (
              <div className="person-setting">
                <span className="person-setting-text">
                  <strong>Chat</strong>
                  <span className="muted">{open.chat.on ? (open.disabledAt ? "Can’t sign in" : "On") : "Off"}</span>
                </span>
                <Switch
                  on={open.chat.on}
                  label={`Chat for ${open.displayName}`}
                  busy={busy === open.id}
                  onChange={() => void turnChat(open, !open.chat!.on)}
                />
              </div>
            )}
            <div className="person-setting">
              <span className="person-setting-text">
                <strong>Signing in</strong>
                <span className="muted">
                  {open.disabledAt ? "Blocked. They’re signed out everywhere." : "With their username and password"}
                </span>
              </span>
              <span className="person-buttons">
                <button
                  type="button"
                  className="button secondary"
                  disabled={busy === open.id}
                  onClick={() => void resetPassword(open)}
                >
                  <KeyRound size={16} />
                  New password
                </button>
                <button
                  type="button"
                  className="button secondary"
                  disabled={busy === open.id}
                  onClick={() =>
                    void change(open.id, () =>
                      api(`/users/${open.id}`, {
                        method: "PATCH",
                        body: JSON.stringify({ disabled: open.disabledAt === null }),
                      }),
                    )
                  }
                >
                  {open.disabledAt ? <LockOpen size={16} /> : <Lock size={16} />}
                  {open.disabledAt ? "Allow sign-in" : "Block sign-in"}
                </button>
              </span>
            </div>
            {error && (
              <p className="error-message" role="alert">
                {error}
              </p>
            )}
            <div className="side-sheet-actions person-delete">
              <button
                type="button"
                className="button secondary danger"
                disabled={busy === open.id}
                onClick={() => void remove(open)}
                aria-label={`Delete ${open.displayName}`}
              >
                <Trash2 size={16} />
                Delete account
              </button>
            </div>
            <p className="field-help">Deleting an account never deletes their files.</p>
          </div>
        )}
        {notice && open && <Notice text={notice} onDismiss={dismissNotice} />}
      </dialog>

      <dialog
        ref={sheet}
        className="side-sheet"
        aria-labelledby="add-person-title"
        onClose={() => setAdding(false)}
      >
        <form className="side-sheet-body" onSubmit={add}>
          <div className="dialog-header">
            <h2 id="add-person-title">Add person</h2>
            <button
              type="button"
              className="icon-button"
              aria-label="Close"
              onClick={() => setAdding(false)}
            >
              <X size={20} />
            </button>
          </div>
          <div className="field">
            <label htmlFor="new-display-name">Name</label>
            <input
              id="new-display-name"
              className="path-input"
              value={displayName}
              onChange={(event) => {
                setDisplayName(event.target.value);
                if (!usernameTyped)
                  setUsername(event.target.value.trim().toLowerCase().replace(/[^a-z0-9]+/g, ""));
              }}
              autoComplete="off"
            />
          </div>
          <div className="field">
            <label htmlFor="new-username">Username</label>
            <input
              id="new-username"
              className="path-input"
              value={username}
              onChange={(event) => {
                setUsername(event.target.value);
                setUsernameTyped(true);
              }}
              autoCapitalize="none"
              spellCheck={false}
              autoComplete="off"
              required
              aria-describedby="new-username-help"
            />
            <p id="new-username-help" className="field-help">
              Used to sign in
            </p>
          </div>
          <div className="field">
            <label htmlFor="new-password">Password</label>
            <div className="field-row">
              <input
                id="new-password"
                className="path-input mono"
                value={password}
                onChange={(event) => setPassword(event.target.value)}
                autoComplete="off"
                spellCheck={false}
                required
                aria-describedby="new-password-help"
              />
              <button
                type="button"
                className="button secondary square"
                aria-label="Suggest another password"
                title="Suggest another"
                onClick={() => setPassword(suggestPassword())}
              >
                <RefreshCw size={18} />
              </button>
              <button
                type="button"
                className="button secondary square"
                aria-label="Copy password"
                title="Copy"
                onClick={() => void copyPassword()}
              >
                {copied ? <Check size={18} /> : <Copy size={18} />}
              </button>
            </div>
            <p id="new-password-help" className="field-help">
              At least 10 characters. Share it in person; they can change it later.
            </p>
          </div>
          <fieldset className="role-choices">
            <legend>Role</legend>
            <label className={`role-choice${!isAdmin ? " chosen" : ""}`}>
              <input type="radio" name="new-role" checked={!isAdmin} onChange={() => setIsAdmin(false)} />
              <span>
                <strong>Member</strong>
                <span className="muted">Sees only their own files</span>
              </span>
            </label>
            <label className={`role-choice${isAdmin ? " chosen" : ""}`}>
              <input type="radio" name="new-role" checked={isAdmin} onChange={() => setIsAdmin(true)} />
              <span>
                <strong>Admin</strong>
                <span className="muted">Can also add people and change settings</span>
              </span>
            </label>
          </fieldset>
          {error && (
            <p className="error-message" role="alert">
              {error}
            </p>
          )}
          <div className="side-sheet-actions">
            <button type="button" className="button secondary" onClick={() => setAdding(false)}>
              Cancel
            </button>
            <button className="button primary" disabled={busy === "new" || !username.trim() || !password}>
              {busy === "new" ? <LoaderCircle size={16} className="spin" /> : <UserPlus size={16} />}
              {displayName.trim() ? `Add ${displayName.trim()}` : "Add person"}
            </button>
          </div>
        </form>
      </dialog>
    </>
  );
}

/** "1 account", "2 accounts". */
function accounts(count: number) {
  return `${count} account${count === 1 ? "" : "s"}`;
}

/** How something stands for somebody, in the list: on with a tick, or in a word, or a dash for never. */
function State({ on, words }: { on: boolean; words: string | null }) {
  // Never turned on is said apart from turned off: a dash to see, words to hear.
  if (words === null)
    return (
      <span className="muted">
        <span aria-hidden="true">—</span>
        <span className="sr-only">Not set up</span>
      </span>
    );
  return (
    <span className={`person-state${on ? " on" : ""}`}>
      {on && <Check size={15} aria-hidden="true" />}
      {words}
    </span>
  );
}

function passwordsState(user: ManagedUser) {
  const vault = user.vault;
  if (!vault) return { on: false, words: null };
  if (vault.off) return { on: false, words: "Off" };
  return { on: true, words: vault.registered === false ? "Invited" : "On" };
}

/** Mail's or Calendar's: "Off" is only worth saying of somebody who had it. */
function accountsState(setting: { on: boolean; accounts: number }) {
  if (setting.on) return { on: true, words: "On" };
  return { on: false, words: setting.accounts > 0 ? "Off" : null };
}

/** An on and off switch for one thing somebody has, named for it. */
function Switch({ on, label, busy, onChange }: { on: boolean; label: string; busy: boolean; onChange: () => void }) {
  return (
    <button
      type="button"
      role="switch"
      className="switch"
      aria-checked={on}
      aria-label={label}
      disabled={busy}
      onClick={onChange}
    />
  );
}

/**
 * One person's Mail or Calendar: whether it's on, how many accounts they've connected, and the switch.
 * Turning it off stops their accounts copying, and keeps them and what's copied.
 */
function PersonAccounts({
  name,
  user,
  setting,
  busy,
  onTurnOn,
  onTurnOff,
}: {
  name: string;
  user: ManagedUser;
  setting: { on: boolean; accounts: number };
  busy: boolean;
  onTurnOn: () => void;
  onTurnOff: () => void;
}) {
  const { on, accounts: count } = setting;
  const stands = on
    ? user.disabledAt
      ? count > 0
        ? `Can’t sign in · ${accounts(count)}`
        : "Can’t sign in"
      : count > 0
        ? `On · ${accounts(count)}`
        : "On"
    : count > 0
      ? `Off · ${accounts(count)} kept`
      : "Off";
  return (
    <div className="person-setting">
      <span className="person-setting-text">
        <strong>{name}</strong>
        <span className="muted">{stands}</span>
      </span>
      <Switch on={on} label={`${name} for ${user.displayName}`} busy={busy} onChange={on ? onTurnOff : onTurnOn} />
    </div>
  );
}

/**
 * One person's Passwords: their vault's address and how it stands, and the switch. Turning it off keeps
 * their vault; deleting it is only offered once it's off.
 */
function PersonPasswords({
  user,
  busy,
  onTurnOn,
  onAgain,
  onTurnOff,
  onDelete,
}: {
  user: ManagedUser;
  busy: boolean;
  onTurnOn: () => void;
  onAgain: () => void;
  onTurnOff: () => void;
  onDelete: () => void;
}) {
  const vault = user.vault;
  const on = vault !== null && !vault.off;
  const stands = !vault
    ? "Off"
    : vault.off
      ? "Off · vault kept"
      : user.disabledAt
        ? "Can’t sign in"
        : vault.registered === false
          ? "Invited"
          : "On";
  return (
    <div className="person-setting">
      <span className="person-setting-text">
        <strong>Passwords</strong>
        {vault && <span className="muted person-address">{vault.email}</span>}
        <span className="muted">{stands}</span>
        {vault?.off && (
          <button
            type="button"
            className="row-action danger person-inline-action"
            disabled={busy}
            onClick={onDelete}
            aria-label={`Delete ${user.displayName}’s vault`}
          >
            Delete vault
          </button>
        )}
      </span>
      <Switch
        on={on}
        label={`Passwords for ${user.displayName}`}
        busy={busy}
        onChange={on ? onTurnOff : vault ? onAgain : onTurnOn}
      />
    </div>
  );
}
