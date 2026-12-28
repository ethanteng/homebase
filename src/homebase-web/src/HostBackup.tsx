import { useCallback, useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";
import {
  ArchiveRestore,
  Check,
  CircleCheck,
  CloudUpload,
  Copy,
  Download,
  KeyRound,
  LoaderCircle,
  ShieldCheck,
  TriangleAlert,
} from "lucide-react";
import { api, formatSize, SignedOutError } from "./api";
import { ChoosePlan, claimTab, PlanRow, PlanTrouble, stopped, WaitingForPayment } from "./BackupPlan";
import type { Billed } from "./BackupPlan";
import { SettingRow, SettingsGroup, StatusLine } from "./Settings";
import type {
  BackupAccount,
  BackupCheck,
  BackupJoined,
  BackupKit,
  BackupPayment,
  BackupRebuild,
  BackupSnapshots,
  BackupStatus,
  HostStorage,
} from "./api";

/** How often it looks again while something is under way: storage being set up, or a backup running. */
const UNDER_WAY_EVERY = 5000;
/** How often it looks again while this Uncloud is being rebuilt, and how long it waits for one starting again. */
const REBUILD_EVERY = 2000;
const SLOW_RESTART = 90_000;

/** Starts the page again, at signing in once this Uncloud no longer knows the session. */
export const page = { startOver: () => window.location.reload() };

/** The parts of setting a household up, as the service names them, in words. */
const STEPS: Record<string, string> = {
  account: "making its account",
  storage: "giving it storage",
  bucket: "making somewhere to keep the backup",
  "host key": "making this Uncloud’s key",
};

const when = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" });

/**
 * A recovery kit being shown: always the backup's password, and the recovery token unless joining
 * couldn't get one yet.
 */
interface ShownKit {
  password: string;
  recovery: string | null;
  household: string | null;
  madeAt: string | null;
}

/**
 * The join under way, and the kit it brought until whoever joined says they've kept it. Kept here
 * rather than in the panel, which goes whenever Settings is closed: a kit is sent once, so a panel
 * closed mid-join, or before Done, would otherwise take it with it. Reopening Settings picks both
 * up again.
 */
const unsaved: { joining: Promise<BackupJoined> | null; kit: ShownKit | null; paying: Promise<BackupPayment> | null } = {
  joining: null,
  kit: null,
  // A look at how a payment stands, which may come back having joined.
  paying: null,
};

/** Only for the tests, which start each one afresh. */
export function forgetUnsaved() {
  unsaved.joining = null;
  unsaved.kit = null;
  unsaved.paying = null;
}

// Asks before the page is left or reloaded while a kit is still to be kept or on its way, whatever page is open by then.
window.addEventListener("beforeunload", (event) => {
  if (!unsaved.kit && !unsaved.joining) return;
  event.preventDefault();
  event.returnValue = "";
});

const kitOf = (kit: BackupKit): ShownKit => ({ ...kit });

/** The kit as a file to keep: what's in it, and what to do with it on the day it's needed. */
function kitText(kit: ShownKit) {
  return [
    "Uncloud Backup recovery kit",
    kit.madeAt ? `Made ${when.format(new Date(kit.madeAt))}${kit.household ? ` for household ${kit.household}` : ""}` : "",
    "",
    `Backup password: ${kit.password}`,
    kit.recovery ? `Recovery token:  ${kit.recovery}` : "Recovery token:  (not made yet: make a recovery kit in Settings)",
    "",
    "Keep this somewhere safe, away from the computer Uncloud runs on.",
    "If that computer is lost, set Uncloud up on another, then in Settings,",
    "under Backup, choose “Use your recovery kit” and type both in.",
    "Making a new kit replaces this one, and this one stops working.",
    "",
  ].join("\n");
}

/**
 * Uncloud Backup: an encrypted copy of everyone's files here, and of this Uncloud itself, kept
 * offsite. Whoever looks after Uncloud pays for a plan, or enters the code one came with, keeps the
 * password the backup is encrypted with, and from then on sees how the backups are going.
 */
interface Props {
  /** When this Uncloud comes to have backups, so My files can offer them. */
  onChanged?: () => void;
  /** Opens Backups, where files are restored from. */
  onOpenBackups?: () => void;
}

export default function HostBackup({ onChanged, onOpenBackups }: Props = {}) {
  const [account, setAccount] = useState<BackupAccount | null>(null);
  const [status, setStatus] = useState<BackupStatus | null>(null);
  const [check, setCheck] = useState<BackupCheck | null>(null);
  const [keptBackups, setKeptBackups] = useState<BackupSnapshots["snapshots"] | null>(null);
  const [invite, setInvite] = useState("");
  // The recovery kit, from the moment it's made until whoever made it says they've kept it.
  const [kit, setKit] = useState<ShownKit | null>(unsaved.kit);
  const [kept, setKept] = useState(false);
  const [copied, setCopied] = useState<{ what: "password" | "recovery"; how: "copied" | "select" } | null>(null);
  const [busy, setBusy] = useState(unsaved.joining !== null);
  const [error, setError] = useState("");
  // Entering a code from the website or an invite, instead of paying from here.
  const [coding, setCoding] = useState(false);
  // How much everyone keeps here, for which size of plan to suggest.
  const [used, setUsed] = useState<number | null>(null);
  // A bank payment that has been made and hasn't arrived.
  const [processing, setProcessing] = useState(false);
  // Taking a lost Uncloud's place with its kit, instead of starting a backup of its own.
  const [recovering, setRecovering] = useState(false);
  const [recovery, setRecovery] = useState("");
  const [kitPassword, setKitPassword] = useState("");
  // Rebuilding this Uncloud from the backup, and whether it has been gone a while starting again.
  const [rebuild, setRebuild] = useState<BackupRebuild | null>(null);
  const [slow, setSlow] = useState(false);
  // A look that started before Rebuild was clicked must not paint over the rebuild it started.
  const rebuildSeen = useRef(0);
  const passwordCode = useRef<HTMLElement>(null);
  const recoveryCode = useRef<HTMLElement>(null);

  const read = useCallback(async (signal?: AbortSignal) => {
    const [nextAccount, nextStatus] = await Promise.all([
      api<BackupAccount>("/host/backup/account", { signal }),
      api<BackupStatus>("/host/backup", { signal }),
    ]);
    setAccount(nextAccount);
    setStatus(nextStatus);
    // A host from before checks, or rebuilds, were made answers 404: the rest of the panel still stands.
    setCheck(await api<BackupCheck>("/host/backup/check", { signal }).catch(() => null));
    const seen = rebuildSeen.current;
    const nextRebuild = await api<BackupRebuild>("/host/backup/rebuild", { signal }).catch(() => null);
    if (seen === rebuildSeen.current) setRebuild(nextRebuild);
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    read(controller.signal).catch(() => {
      // The rest of the settings are still worth showing without this.
    });
    return () => controller.abort();
  }, [read]);

  // A join started before Settings was last closed: its answer is shown here once it comes.
  useEffect(() => {
    if (unsaved.joining) void finishJoining(unsaved.joining);
    if (unsaved.paying) void settlePayment(unsaved.paying);
    // Only on opening: a join started from here is finished by join() itself.
  }, []);

  // A payment made in another tab is noticed here, by asking until it's settled.
  const paying = account?.checkout != null;
  useEffect(() => {
    if (!paying) return;
    const look = () => {
      unsaved.paying ??= api<BackupPayment>("/host/backup/checkout/check", { method: "POST" });
      void settlePayment(unsaved.paying);
    };
    const timer = window.setInterval(look, UNDER_WAY_EVERY);
    window.addEventListener("focus", look);
    look();
    return () => {
      window.clearInterval(timer);
      window.removeEventListener("focus", look);
    };
  }, [paying]);

  // The plan is asked for on opening, and again on coming back from Stripe's page for it.
  const joined = account?.joined === true;
  useEffect(() => {
    if (!joined) return;
    const look = () => {
      api<BackupAccount>("/host/backup/plan", { method: "POST" })
        .then(setAccount)
        .catch(() => {
          // What was last heard of it stands.
        });
    };
    window.addEventListener("focus", look);
    look();
    return () => window.removeEventListener("focus", look);
  }, [joined]);

  const choosing = account !== null && !account.joined;
  useEffect(() => {
    if (!choosing) return;
    const controller = new AbortController();
    api<HostStorage>("/host/storage", { signal: controller.signal })
      .then((storage) => setUsed(storage.uncloudBytes + (storage.added?.usedBytes ?? 0)))
      .catch(() => {
        // A size can be chosen without being suggested.
      });
    return () => controller.abort();
  }, [choosing]);

  // Said once, when backups go from not set up to set up while this is open: not on every look,
  // and not again for each new callback a parent hands down.
  const changed = useRef(onChanged);
  changed.current = onChanged;
  const known = status ? status.configured : null;
  const wasConfigured = useRef<boolean | null>(null);
  useEffect(() => {
    if (known === null) return;
    if (wasConfigured.current === false && known) changed.current?.();
    wasConfigured.current = known;
  }, [known]);

  // Which backups are kept, read again whenever a new one has been made.
  const configured = status?.configured === true;
  const lastMade = status?.lastSucceeded ?? null;
  useEffect(() => {
    if (!configured) return;
    const controller = new AbortController();
    api<BackupSnapshots>("/host/backup/snapshots", { signal: controller.signal })
      .then((listed) => setKeptBackups(listed.snapshots))
      .catch(() => {
        // Worth showing, not worth anything else failing for.
      });
    return () => controller.abort();
  }, [configured, lastMade]);

  const underWay =
    (account?.joined === true && account.storage !== "ready") ||
    status?.running === true ||
    check?.running === true;
  useEffect(() => {
    if (!underWay) return;
    const timer = window.setInterval(() => void read().catch(() => {}), UNDER_WAY_EVERY);
    return () => window.clearInterval(timer);
  }, [underWay, read]);

  // Followed until Uncloud starts again as the host in the backup. Once it has said it's about to,
  // it goes quiet while it stops and starts; when it answers again it doesn't know this session,
  // which was the old host's, and the page starts again too, at signing in.
  const rebuilding = rebuild?.running === true;
  const stage = useRef<BackupRebuild["stage"]>(null);
  stage.current = rebuild?.stage ?? null;
  useEffect(() => {
    if (!rebuilding) return;
    let gone: number | null = null;
    const timer = window.setInterval(() => {
      api<BackupRebuild>("/host/backup/rebuild")
        .then((now) => {
          gone = null;
          setSlow(false);
          setRebuild(now);
          // Stopped short: the rest of the panel is as it was, and worth reading again.
          if (!now.running) void read().catch(() => {});
        })
        .catch((failure: unknown) => {
          if (failure instanceof SignedOutError) {
            page.startOver();
            return;
          }
          // Out of reach before then says nothing about the rebuild, which goes on regardless:
          // what it last said stands.
          if (stage.current !== "restarting") return;
          gone ??= Date.now();
          if (Date.now() - gone > SLOW_RESTART) setSlow(true);
        });
    }, REBUILD_EVERY);
    return () => window.clearInterval(timer);
  }, [rebuilding, read]);

  if (!account || !status) return null;

  function join() {
    unsaved.joining = api<BackupJoined>("/host/backup/account", {
      method: "POST",
      body: JSON.stringify({ invite: invite.trim() }),
    });
    void finishJoining(unsaved.joining);
  }

  async function finishJoining(joining: Promise<BackupJoined>) {
    setBusy(true);
    setError("");
    try {
      const joined = await joining;
      const shown = joined.kit ? kitOf(joined.kit) : { password: joined.password, recovery: null, household: null, madeAt: null };
      unsaved.kit = shown;
      setKit(shown);
      setKept(false);
      setAccount(joined.account);
      setStatus(await api<BackupStatus>("/host/backup"));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t join Uncloud Backup.");
    } finally {
      if (unsaved.joining === joining) unsaved.joining = null;
      setBusy(false);
    }
  }

  async function startPaying(tb: number, billed: Billed) {
    const tab = claimTab();
    setBusy(true);
    setError("");
    setProcessing(false);
    try {
      const started = await api<{ url: string; account: BackupAccount }>("/host/backup/checkout", {
        method: "POST",
        body: JSON.stringify({ tb, billed }),
      });
      setAccount(started.account);
      // Where the browser wouldn't open a tab, the button that does is what's shown next.
      if (tab) tab.location.href = started.url;
    } catch (failure) {
      tab?.close();
      setError(failure instanceof Error ? failure.message : "Couldn’t start a payment.");
    } finally {
      setBusy(false);
    }
  }

  async function settlePayment(looking: Promise<BackupPayment>) {
    try {
      const now = await looking;
      setProcessing(now.state === "processing");
      if (now.justJoined) {
        // Asked for only by the look that joined, so no other window's kit is replaced by this one's.
        unsaved.joining ??= api<{ kit: BackupKit; account: BackupAccount }>("/host/backup/kit", { method: "POST" }).then(
          (made) => ({ password: made.kit.password, kit: made.kit, account: made.account }),
        );
        setAccount(now.account);
        void finishJoining(unsaved.joining);
        return;
      }
      setAccount(now.account);
      if (now.state === "expired") setError("That payment wasn’t finished, so nothing was charged.");
      if (now.state === "failed") setError("That payment didn’t go through. You can try again.");
      if (now.state === "paid") setStatus(await api<BackupStatus>("/host/backup"));
    } catch (failure) {
      // Out of reach says nothing about the payment. If the host has given up on it, there's something to say.
      const left = await api<BackupAccount>("/host/backup/account").catch(() => null);
      if (left && !left.checkout) {
        setAccount(left);
        setError(failure instanceof Error ? failure.message : "Couldn’t check on the payment.");
      }
    } finally {
      if (unsaved.paying === looking) unsaved.paying = null;
    }
  }

  async function stopPaying() {
    setBusy(true);
    setError("");
    try {
      setAccount(await api<BackupAccount>("/host/backup/checkout", { method: "DELETE" }));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t cancel the payment.");
    } finally {
      setBusy(false);
    }
  }

  /** Stripe's page for the plan, or for only its card or its size. */
  async function openPlan(open?: "card" | "size") {
    const tab = claimTab();
    setBusy(true);
    setError("");
    try {
      const { url } = await api<{ url: string }>("/host/backup/plan/portal", { method: "POST", body: JSON.stringify({ open }) });
      if (tab) tab.location.href = url;
      else window.location.assign(url);
    } catch (failure) {
      tab?.close();
      setError(failure instanceof Error ? failure.message : "Couldn’t open your plan.");
    } finally {
      setBusy(false);
    }
  }

  function done() {
    unsaved.kit = null;
    setKit(null);
  }

  async function makeKit() {
    if (
      account?.recoveryKitMadeAt &&
      !window.confirm(
        `Make a new recovery kit? The one made ${when.format(new Date(account.recoveryKitMadeAt))} stops working.`,
      )
    )
      return;
    setBusy(true);
    setError("");
    try {
      const made = await api<{ kit: BackupKit; account: BackupAccount }>("/host/backup/kit", { method: "POST" });
      unsaved.kit = kitOf(made.kit);
      setKit(unsaved.kit);
      setKept(false);
      setAccount(made.account);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t make a recovery kit.");
    } finally {
      setBusy(false);
    }
  }

  async function recover() {
    setBusy(true);
    setError("");
    try {
      const recovered = await api<{ account: BackupAccount }>("/host/backup/recover", {
        method: "POST",
        body: JSON.stringify({ recovery: recovery.trim(), password: kitPassword.trim() }),
      });
      setAccount(recovered.account);
      setKitPassword("");
      setRecovery("");
      setStatus(await api<BackupStatus>("/host/backup"));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t open the household’s backup.");
    } finally {
      setBusy(false);
    }
  }

  async function rebuildNow() {
    const newest = keptBackups?.at(-1);
    if (!newest) return;
    if (
      !window.confirm(
        `Rebuild this Uncloud from the backup of ${when.format(new Date(newest.time))}?\n\n` +
          "Everyone’s accounts and files come back as they were then, in place of what’s here now. " +
          "The account you’re signed in with goes: sign in again with your account from before. " +
          "Computers that synced with the lost Uncloud need to be paired again.",
      )
    )
      return;
    setBusy(true);
    setError("");
    setSlow(false);
    const seen = ++rebuildSeen.current;
    try {
      const started = await api<BackupRebuild>("/host/backup/rebuild", {
        method: "POST",
        body: JSON.stringify({ snapshot: newest.id, confirm: true }),
      });
      if (seen === rebuildSeen.current) setRebuild(started);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t start rebuilding this Uncloud.");
    } finally {
      setBusy(false);
    }
  }

  async function resume() {
    setBusy(true);
    setError("");
    try {
      setAccount(await api<BackupAccount>("/host/backup/resume", { method: "POST" }));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t resume backing up.");
    } finally {
      setBusy(false);
    }
  }

  function download(shown: ShownKit) {
    const link = document.createElement("a");
    link.href = URL.createObjectURL(new Blob([kitText(shown)], { type: "text/plain" }));
    link.download = "Uncloud recovery kit.txt";
    link.click();
    URL.revokeObjectURL(link.href);
  }

  async function backUpNow() {
    setBusy(true);
    setError("");
    try {
      setStatus(await api<BackupStatus>("/host/backup", { method: "POST" }));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t start a backup.");
    } finally {
      setBusy(false);
    }
  }

  async function checkNow() {
    setBusy(true);
    setError("");
    try {
      setCheck(await api<BackupCheck>("/host/backup/check", { method: "POST" }));
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t start a check.");
    } finally {
      setBusy(false);
    }
  }

  // Said to be copied only once it is. Where the browser won't let a page copy (over plain HTTP
  // from another computer, say), what was asked for is selected instead, for copying by hand.
  async function copy(what: "password" | "recovery", text: string) {
    try {
      if (!navigator.clipboard) throw new Error("No clipboard here.");
      await navigator.clipboard.writeText(text);
      setCopied({ what, how: "copied" });
      window.setTimeout(() => setCopied(null), 2000);
    } catch {
      const element = (what === "password" ? passwordCode : recoveryCode).current;
      if (element) window.getSelection()?.selectAllChildren(element);
      setCopied({ what, how: "select" });
    }
  }

  if (kit) {
    const copyButton = (what: "password" | "recovery", text: string) => (
      <button type="button" className="button secondary" onClick={() => void copy(what, text)}>
        {copied?.what === what && copied.how === "copied" ? <Check size={16} /> : <Copy size={16} />}
        {copied?.what === what && copied.how === "copied" ? "Copied" : "Copy"}
      </button>
    );
    return (
      <SettingsGroup>
        <div className="settings-panel">
          <h3>Save your recovery kit</h3>
          <p className="field-help">
            The backup is encrypted on this Mac, so nobody else can read it. To restore it on a new Mac
            you need both of these. Keep them somewhere other than this Mac, like a printout or a
            password manager on your phone.
          </p>
          <span className="backup-kit-label">Backup password</span>
          <div className="pairing-code backup-password">
            <code ref={passwordCode} aria-label="Your backup’s password">
              {kit.password}
            </code>
            {copyButton("password", kit.password)}
          </div>
          {kit.recovery ? (
            <>
              <span className="backup-kit-label">Recovery token</span>
              <div className="pairing-code backup-password">
                <code ref={recoveryCode} aria-label="Your recovery token">
                  {kit.recovery}
                </code>
                {copyButton("recovery", kit.recovery)}
              </div>
            </>
          ) : (
            <p className="field-help">
              The recovery token couldn’t be made just now. Make a recovery kit here once backup
              storage is ready.
            </p>
          )}
          {copied?.how === "select" && (
            <p className="field-help" role="status">
              Copying was blocked, so it’s selected instead. Press ⌘C or Ctrl+C.
            </p>
          )}
          <button type="button" className="button secondary" onClick={() => download(kit)}>
            <Download size={16} />
            Download kit
          </button>
          <label className="backup-kept">
            <input type="checkbox" checked={kept} onChange={(event) => setKept(event.target.checked)} />
            I’ve saved it somewhere other than this Mac
          </label>
          <p className="field-help warning-text">This is the only time it’s shown.</p>
          <button type="button" className="button primary" disabled={!kept} onClick={done}>
            <Check size={16} />
            Done
          </button>
        </div>
      </SettingsGroup>
    );
  }

  const failure = error && (
    <p className="error-message" role="alert">
      {error}
    </p>
  );

  if (!account.joined && !status.configured && recovering) {
    return (
      <SettingsGroup>
        <div className="settings-panel">
          <h3>Restore from a recovery kit</h3>
          <p className="field-help">
            Replacing a lost Uncloud? Enter the recovery kit you saved for it. The lost one stops
            working.
          </p>
          <label htmlFor="backup-recovery">Recovery token</label>
          <input
            id="backup-recovery"
            className="path-input"
            value={recovery}
            onChange={(event) => setRecovery(event.target.value)}
            placeholder="K7QMX-3XPD9-TWAHF-2RBCD-EFGHJ-KLMNP"
            autoComplete="off"
            spellCheck={false}
            disabled={busy}
          />
          <label htmlFor="backup-kit-password">Backup password</label>
          <input
            id="backup-kit-password"
            className="path-input"
            value={kitPassword}
            onChange={(event) => setKitPassword(event.target.value)}
            autoComplete="off"
            spellCheck={false}
            disabled={busy}
          />
          {busy && (
            <p className="field-help" role="status">
              Opening the backup…
            </p>
          )}
          {failure}
          <div className="backup-actions">
            <button
              type="button"
              className="button primary"
              disabled={busy || !recovery.trim() || !kitPassword.trim()}
              onClick={() => void recover()}
            >
              {busy ? <LoaderCircle size={16} className="spin" /> : <KeyRound size={16} />}
              Open the backup
            </button>
            <button
              type="button"
              className="button secondary"
              disabled={busy}
              onClick={() => {
                setRecovering(false);
                setError("");
              }}
            >
              Back
            </button>
          </div>
        </div>
      </SettingsGroup>
    );
  }

  const waiting = account.checkout && (
    <WaitingForPayment
      checkout={account.checkout}
      processing={processing}
      busy={busy}
      onCancel={() => void stopPaying()}
    />
  );

  if (!account.joined && !status.configured && waiting)
    return (
      <>
        {failure}
        <SettingsGroup>{waiting}</SettingsGroup>
      </>
    );

  if (!account.joined && !status.configured && coding)
    return (
      <SettingsGroup>
        <div className="settings-panel">
          <h3>Enter your code</h3>
          <label htmlFor="backup-invite">Code</label>
          <input
            id="backup-invite"
            className="path-input"
            value={invite}
            onChange={(event) => setInvite(event.target.value)}
            placeholder="K7QM-3XPD-9TWA-HF2R"
            autoComplete="off"
            spellCheck={false}
            disabled={busy}
          />
          {busy && (
            <p className="field-help" role="status">
              Turning on…
            </p>
          )}
          {failure}
          <div className="backup-actions">
            <button type="button" className="button primary" disabled={busy || !invite.trim()} onClick={join}>
              {busy ? <LoaderCircle size={16} className="spin" /> : <Check size={16} />}
              Turn on backup
            </button>
            <button
              type="button"
              className="button secondary"
              disabled={busy}
              onClick={() => {
                setCoding(false);
                setError("");
              }}
            >
              Back
            </button>
          </div>
        </div>
      </SettingsGroup>
    );

  if (!account.joined && !status.configured)
    return (
      <>
        <ChoosePlan
          title="Add backup"
          used={used}
          busy={busy}
          failure={failure}
          onContinue={(tb, billed) => void startPaying(tb, billed)}
        />
        <p className="field-help plan-others">
          <span>
            Paid on our website?{" "}
            <button
              type="button"
              className="link-button"
              disabled={busy}
              onClick={() => {
                setCoding(true);
                setError("");
              }}
            >
              Enter your code
            </button>
          </span>
          <span>
            Lost your old Uncloud?{" "}
            <button
              type="button"
              className="link-button"
              disabled={busy}
              onClick={() => {
                setRecovering(true);
                setError("");
              }}
            >
              Use your recovery kit
            </button>
          </span>
        </p>
      </>
    );

  if (account.joined && account.storage !== "ready")
    return (
      <SettingsGroup>
        {account.storage === "failing" ? (
          <StatusLine tone="warn">
            Backup storage is having trouble getting ready
            {account.step && STEPS[account.step] ? ` (${STEPS[account.step]})` : ""}.
            <small>It keeps trying. There’s nothing you need to do.</small>
          </StatusLine>
        ) : (
          <div className="status-line" role="status">
            <span className="status-icon" aria-hidden="true">
              <LoaderCircle size={17} className="spin" />
            </span>
            <div className="status-text">
              Getting backup storage ready
              {account.step && STEPS[account.step] ? `: ${STEPS[account.step]}` : ""}.
              <small>Usually under a minute.</small>
            </div>
          </div>
        )}
      </SettingsGroup>
    );

  const restorable = (keptBackups?.length ?? 0) > 0;
  const plan = account.plan ?? null;
  // The same household again, with everything it has backed up.
  const renewing = plan?.state === "ended" && !waiting;
  return (
    <>
      {!renewing && failure}
      {renewing && (
        <SettingsGroup>
          <PlanTrouble plan={plan} busy={busy} onOpen={(part) => void openPlan(part)} />
        </SettingsGroup>
      )}
      {renewing && (
        <ChoosePlan
          title="Start backing up again"
          used={plan.usedBytes}
          busy={busy}
          failure={failure}
          onContinue={(tb, billed) => void startPaying(tb, billed)}
        />
      )}
      <SettingsGroup>
        {waiting}
        {plan && !waiting && !renewing && <PlanTrouble plan={plan} busy={busy} onOpen={(part) => void openPlan(part)} />}
        {rebuild && <Rebuilding rebuild={rebuild} slow={slow} />}
        {account.paused && !rebuilding && (
          <StatusLine
            tone="warn"
            action={
              <>
                {restorable && (
                  <button type="button" className="button primary" disabled={busy} onClick={() => void rebuildNow()}>
                    <ArchiveRestore size={16} />
                    Restore everything
                  </button>
                )}
                <button type="button" className="button secondary" disabled={busy} onClick={() => void resume()}>
                  <CloudUpload size={16} />
                  Resume backups
                </button>
              </>
            }
          >
            Backups are paused
            <small>
              This Uncloud is linked to the old one’s backup but isn’t adding to it yet. Bring
              everything back, or take what you need from Backups, then resume.
            </small>
          </StatusLine>
        )}
        {plan && plan.state !== "ended" && <PlanRow plan={plan} busy={busy} onOpen={() => void openPlan()} />}
        <SettingRow
          label="Last backup"
          value={<LastBackup status={status} stopped={stopped(account)} />}
          action={
            <button
              type="button"
              className="button secondary"
              disabled={busy || rebuilding || status.running || account.paused || stopped(account)}
              onClick={() => void backUpNow()}
            >
              {status.running ? <LoaderCircle size={16} className="spin" /> : <CloudUpload size={16} />}
              Back up now
            </button>
          }
        />
        {restorable && keptBackups && (
          <SettingRow
            label="History"
            value={
              <>
                <span className="setting-strong">
                  {keptBackups.length === 1
                    ? `1 backup kept, from ${day.format(new Date(keptBackups[0].time))}`
                    : `${keptBackups.length} backups kept, back to ${day.format(new Date(keptBackups[0].time))}`}
                </span>
                {onOpenBackups && (
                  <small className="setting-sub">
                    Restore files or folders from{" "}
                    <button type="button" className="link-button" onClick={onOpenBackups}>
                      Backups
                    </button>
                    .
                  </small>
                )}
              </>
            }
          />
        )}
        {check && (
          <SettingRow
            label="Last check"
            value={<LastCheck check={check} />}
            action={
              <button
                type="button"
                className="button secondary"
                disabled={busy || rebuilding || check.running || !status.lastSucceeded}
                onClick={() => void checkNow()}
              >
                {check.running ? <LoaderCircle size={16} className="spin" /> : <ShieldCheck size={16} />}
                Check now
              </button>
            }
          />
        )}
        {account.joined && (
          <SettingRow
            label="Recovery kit"
            value={
              account.recoveryKitMadeAt ? (
                <>
                  <span className="setting-strong">
                    <KeyRound size={15} aria-hidden="true" /> Made {when.format(new Date(account.recoveryKitMadeAt))}
                  </span>
                  <small className="setting-sub">Making a new one stops the old one working.</small>
                </>
              ) : (
                <>
                  <span className="setting-strong warn">
                    <TriangleAlert size={15} aria-hidden="true" /> Not made yet
                  </span>
                  <small className="setting-sub">
                    If this Mac is lost or stolen, you need the kit to get everything back on a new one.
                  </small>
                </>
              )
            }
            action={
              <button
                type="button"
                className={`button ${account.recoveryKitMadeAt ? "secondary" : "primary"}`}
                disabled={busy || rebuilding}
                onClick={() => void makeKit()}
              >
                <KeyRound size={16} />
                {account.recoveryKitMadeAt ? "Make a new kit" : "Make recovery kit"}
              </button>
            }
          />
        )}
      </SettingsGroup>
    </>
  );
}

const day = new Intl.DateTimeFormat(undefined, { dateStyle: "medium" });

/**
 * This Uncloud being rebuilt from the backup, how far it has got, or why it stopped short; and on an
 * Uncloud that was rebuilt, from which backup, and what that leaves to do.
 */
function Rebuilding({ rebuild, slow }: { rebuild: BackupRebuild; slow: boolean }) {
  const from = rebuild.snapshotTime ? ` from the backup of ${when.format(new Date(rebuild.snapshotTime))}` : " from the backup";
  if (rebuild.running) {
    const text =
      rebuild.stage === "restarting"
        ? slow
          ? "Everything is ready, but Uncloud didn’t restart. Quit Uncloud and open it again to finish."
          : "Everything is ready. Uncloud is restarting; then sign in with your old account."
        : rebuild.stage === "preparing"
          ? `Restoring everything${from}: getting the accounts ready.`
          : rebuild.bytes !== null
            ? `Restoring everything${from}: ${formatSize(rebuild.bytesRestored ?? 0)} of ${formatSize(rebuild.bytes)} done. This can take a while, so leave this Mac on.`
            : `Restoring everything${from}: reading the backup.`;
    return (
      <div className={`status-line${slow ? " warn" : ""}`} role="status">
        <span className="status-icon" aria-hidden="true">
          {slow ? <TriangleAlert size={17} /> : <LoaderCircle size={17} className="spin" />}
        </span>
        <div className="status-text">{text}</div>
      </div>
    );
  }
  if (rebuild.message)
    return (
      <div className="status-line warn" role="alert">
        <span className="status-icon" aria-hidden="true">
          <TriangleAlert size={17} />
        </span>
        <div className="status-text">Restoring everything didn’t finish. {rebuild.message}</div>
      </div>
    );
  if (rebuild.rebuiltAt && rebuild.rebuiltFrom)
    return (
      <StatusLine tone="info">
        Restored {when.format(new Date(rebuild.rebuiltAt))} from the backup of {when.format(new Date(rebuild.rebuiltFrom))}.
        <small>Computers that synced with the old Uncloud need to be connected again.</small>
      </StatusLine>
    );
  return null;
}

const count = (n: number | null, one: string, many: string) =>
  `${(n ?? 0).toLocaleString()} ${n === 1 ? one : many}`;

/** A line saying how something stands, with what it means underneath. */
function State({
  tone,
  children,
  detail,
}: {
  tone?: "ok" | "warn" | "busy";
  children: ReactNode;
  detail?: ReactNode;
}) {
  return (
    <>
      <span className={`setting-strong${tone === "warn" ? " warn" : ""}`}>
        {tone === "ok" && <CircleCheck size={15} className="backup-ok" aria-hidden="true" />}
        {tone === "warn" && <TriangleAlert size={15} aria-hidden="true" />}
        {tone === "busy" && <LoaderCircle size={15} className="spin" aria-hidden="true" />}
        {children}
      </span>
      {detail && <small className="setting-sub">{detail}</small>}
    </>
  );
}

/**
 * How the last check went: what was restored, from which backup, and whether it came back as it is
 * here. Files changed or gone since the backup aren't a fault, only nothing to compare with.
 */
function LastCheck({ check }: { check: BackupCheck }) {
  if (check.running)
    return (
      <span role="status">
        <State
          tone="busy"
          detail="Restoring the latest backup to a temporary folder and comparing it. Nothing here changes."
        >
          Checking now
        </State>
      </span>
    );
  if (!check.finished)
    return (
      <State detail="Restores part of the latest backup to a temporary folder and compares it with what’s here. Nothing here changes.">
        Not checked yet
      </State>
    );
  const finished = when.format(new Date(check.finished));
  if (check.passed === null) return <State detail={check.message}>{finished}</State>;
  const from = check.snapshotTime ? `From the backup of ${when.format(new Date(check.snapshotTime))}.` : null;
  if (check.passed) {
    // Everybody's files, which is fewer than the backup's own count: that has this Uncloud's
    // database and key in it too.
    const what = check.sampled
      ? `${(check.files ?? 0).toLocaleString()} of ${count(check.filesInBackup, "file", "files")}, chosen at random,`
      : check.files === 1
        ? "The 1 file"
        : `All ${(check.files ?? 0).toLocaleString()} files`;
    const since = [
      check.changedSince ? `${count(check.changedSince, "file", "files")} changed` : null,
      check.goneSince ? `${count(check.goneSince, "file", "files")} removed` : null,
    ].filter(Boolean);
    return (
      <State
        tone="ok"
        detail={[
          from,
          since.length ? `${since.join(" and ")} here since then, so not compared.` : null,
          check.hostKeyMatched ? "This Uncloud’s key matched too." : null,
        ]
          .filter(Boolean)
          .join(" ")}
      >
        {finished} · {what} restored and matched ({formatSize(check.bytes)})
      </State>
    );
  }
  const wrong = [
    check.mismatched ? `${count(check.mismatched, "file", "files")} came back different from what’s here` : null,
    check.missing ? `${count(check.missing, "file", "files")} didn’t come back at all` : null,
  ].filter(Boolean);
  return (
    <State
      tone="warn"
      detail={[from, wrong.length ? `${wrong.join(", and ")}. Uncloud’s log says which.` : null, check.message]
        .filter(Boolean)
        .join(" ")}
    >
      {finished} · problems found
    </State>
  );
}

/** How the last backup went, and the last one that worked if that wasn't it. */
function LastBackup({ status, stopped }: { status: BackupStatus; stopped: boolean }) {
  if (status.running)
    return (
      <span role="status">
        <State tone="busy" detail="The first one can take hours, and picks up where it left off if interrupted.">
          Backing up now
        </State>
      </span>
    );
  if (!status.lastOutcome)
    return <State detail={stopped ? null : "The first backup starts within a few minutes."}>Not backed up yet</State>;
  const finished = status.lastFinished ? when.format(new Date(status.lastFinished)) : "";
  const whole =
    status.totalFiles != null && status.totalBytes != null
      ? `${status.totalFiles.toLocaleString()} ${status.totalFiles === 1 ? "file" : "files"}, ${formatSize(status.totalBytes)}`
      : null;
  const added = status.bytesAdded != null ? `${formatSize(status.bytesAdded)} new` : null;
  const details = [whole, added].filter(Boolean).join(" · ");

  if (status.lastOutcome === "Succeeded")
    // Backed up, but older backups weren't tidied away: worth knowing, since what isn't given back
    // goes on taking room.
    return (
      <State tone={status.message ? "warn" : "ok"} detail={[details, status.message].filter(Boolean).join(". ")}>
        {finished}
      </State>
    );
  const lastGood =
    status.lastSucceeded && status.lastOutcome !== "Partial"
      ? `The last one that worked was ${when.format(new Date(status.lastSucceeded))}.`
      : null;
  return (
    <State tone="warn" detail={[status.message, lastGood].filter(Boolean).join(" ")}>
      {status.lastOutcome === "Partial" ? `${finished} · not everything was backed up` : `${finished} · didn’t work`}
    </State>
  );
}
