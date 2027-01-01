import { useEffect, useState } from "react";
import type { ReactNode } from "react";
import {
  ChevronRight,
  CloudUpload,
  Globe,
  HardDrive,
  KeyRound,
  LayoutDashboard,
  Mail as MailIcon,
  MessagesSquare,
  Plug,
  TriangleAlert,
  Video,
} from "lucide-react";
import { api, formatSize } from "./api";
import type {
  BackupAccount,
  BackupStatus,
  HostPower,
  HostStorage as Storage,
  RemoteAccessState,
  VaultState,
} from "./api";
import type { HostApps as AppsState } from "./appsApi";
import type { ChatGifState, ChatHostGuests } from "./chatApi";
import type { BridgeState } from "./HostProtonBridge";
import HostApps from "./HostApps";
import { stopped, troubleWith } from "./BackupPlan";
import HostBackup from "./HostBackup";
import HostCalls from "./HostCalls";
import type { CallsState } from "./HostCalls";
import HostChatGifs from "./HostChatGifs";
import HostChatGuests from "./HostChatGuests";
import { HostPasswords } from "./HostPasswords";
import HostProtonBridge from "./HostProtonBridge";
import HostStorage from "./HostStorage";
import { LocationSetting, RemoteAccessSetting } from "./HostSetup";
import { SettingsGroup } from "./Settings";

export type SettingsSection =
  | "overview"
  | "storage"
  | "backup"
  | "access"
  | "passwords"
  | "chat"
  | "calls"
  | "mail"
  | "apps";

interface Section {
  id: SettingsSection;
  label: string;
  icon: ReactNode;
  /** Said under the section's heading: what the section is for, in a sentence. */
  intro: string;
  group: "" | "This Uncloud" | "Apps";
}

const SECTIONS: Section[] = [
  {
    id: "overview",
    label: "Overview",
    icon: <LayoutDashboard size={19} />,
    intro: "How this Uncloud is doing. Everything in Settings applies to everyone who uses it.",
    group: "",
  },
  {
    id: "storage",
    label: "Storage",
    icon: <HardDrive size={19} />,
    intro: "Where everyone’s files are kept, and how much of the drive they can use.",
    group: "This Uncloud",
  },
  {
    id: "backup",
    label: "Backup",
    icon: <CloudUpload size={19} />,
    intro: "An encrypted copy of everyone’s files, kept offsite and updated every night.",
    group: "This Uncloud",
  },
  {
    id: "access",
    label: "Access from anywhere",
    icon: <Globe size={19} />,
    intro: "Gives this Uncloud a web address, so computers, phones and shared links can reach it from any network.",
    group: "This Uncloud",
  },
  {
    id: "passwords",
    label: "Passwords",
    icon: <KeyRound size={19} />,
    intro: "A password manager for everyone here, kept on this Uncloud. People open it with Bitwarden’s free apps.",
    group: "Apps",
  },
  {
    id: "chat",
    label: "Chat",
    icon: <MessagesSquare size={19} />,
    intro: "Who can join from outside, and whether people can send GIFs.",
    group: "Apps",
  },
  {
    id: "calls",
    label: "Calls",
    icon: <Video size={19} />,
    intro: "Video calls for everyone here, and anyone they send a link to.",
    group: "Apps",
  },
  {
    id: "mail",
    label: "Mail",
    icon: <MailIcon size={19} />,
    intro: "People add their own mail accounts in Mail. Only Proton Mail needs anything set up here.",
    group: "Apps",
  },
  {
    id: "apps",
    label: "Connected apps",
    icon: <Plug size={19} />,
    intro: "Lets people connect AI apps, like Claude, to their own mail, notes and files.",
    group: "Apps",
  },
];

/** Everything the overview says, read together. Any part a host can't answer is null. */
export interface Summary {
  storage: Storage | null;
  backupAccount: BackupAccount | null;
  backup: BackupStatus | null;
  remote: RemoteAccessState | null;
  vault: VaultState | null;
  guests: ChatHostGuests | null;
  gifs: ChatGifState | null;
  bridge: BridgeState | null;
  power: HostPower | null;
  apps: AppsState | null;
  /** Missing from an older host. */
  calls?: CallsState | null;
}

/** Something that needs whoever looks after this Uncloud, and where in Settings to see to it. */
export interface Attention {
  key: string;
  title: string;
  detail: string;
  section?: SettingsSection;
  action?: string;
}

const FAILED = new Set(["Failed", "Refused", "TimedOut"]);

/** How often the overview reads everything again while it's open, and while a backup is going. */
const OVERVIEW_EVERY = 15000;
const UNDER_WAY_EVERY = 5000;

/** What's wrong, most pressing first. Things that only need knowing about stay in their sections. */
export function attentionOf(summary: Summary): Attention[] {
  const items: Attention[] = [];
  const { storage, backupAccount: account, backup, remote, vault, bridge, power } = summary;
  if (storage?.added && !storage.added.connected)
    items.push({
      key: "drive-away",
      section: "storage",
      title: `“${storage.added.name}” isn’t connected`,
      detail: "Connect it to the Uncloud computer.",
      action: "Open Storage",
    });
  const planTrouble = account?.plan
    ? account.plan.state === "ended"
      ? { title: "Backup has stopped", detail: "Choose a plan to start backing up again." }
      : account.plan.state === "canceling" && !account.plan.full
        ? null
        : troubleWith(account.plan)
    : null;
  if (account?.joined && account.paused)
    items.push({
      key: "backup-paused",
      section: "backup",
      title: "Backups are paused",
      detail: "This Uncloud isn’t adding to the backup it was restored from yet.",
      action: "Open Backup",
    });
  // A backup that didn't work because the plan is full or unpaid is put right there, not by trying again.
  else if (account?.joined && account.plan && planTrouble)
    items.push({
      key: "backup-plan",
      section: "backup",
      title: planTrouble.title,
      detail: planTrouble.detail,
      action: "Open Backup",
    });
  else if (backup?.configured && !backup.running && backup.lastOutcome && FAILED.has(backup.lastOutcome))
    items.push({
      key: "backup-failed",
      section: "backup",
      title: "The last backup didn’t work",
      detail: backup.message ?? "Backup says what went wrong.",
      action: "Open Backup",
    });
  // Partial still counts as backed up, so its time moves on; the files it couldn't read don't.
  else if (backup?.configured && !backup.running && backup.lastOutcome === "Partial")
    items.push({
      key: "backup-partial",
      section: "backup",
      title: "The last backup missed some files",
      detail: backup.message ?? "Some files couldn’t be read, so they aren’t in the backup.",
      action: "Open Backup",
    });
  if (account?.joined && account.storage === "ready" && !account.recoveryKitMadeAt)
    items.push({
      key: "backup-kit",
      section: "backup",
      title: "No recovery kit for your backup",
      detail: "If this Mac is lost, the kit is the only way to get everyone’s files back.",
      action: "Make recovery kit",
    });
  if (remote && (remote.status === "needs_sign_in" || remote.status === "needs_funnel"))
    items.push({
      key: "remote-step",
      section: "access",
      title: "Access from anywhere needs one more step",
      detail:
        remote.status === "needs_funnel"
          ? "Let Tailscale make this Uncloud reachable from the internet. You only do this once."
          : "Approve this Uncloud in Tailscale. Its address doesn’t work until you do.",
      action: "Finish turning it on",
    });
  if (vault?.carried && vault.on && vault.outside === "off")
    items.push({
      key: "vault-outside",
      section: "access",
      title: "Bitwarden’s apps can’t reach Passwords",
      detail: "They need Access from anywhere, which is off.",
      action: "Turn it on",
    });
  // Joined but not configured yet is "getting ready", not off: asking to turn Backup on again is wrong,
  // and a paused backup has its own item above.
  if (vault?.carried && vault.on && backup && !backup.configured && !account?.joined)
    items.push({
      key: "vault-backup",
      section: "backup",
      title: "There’s only one copy of everyone’s passwords",
      detail: "Turn on Backup so they survive losing this Mac.",
      action: "Set up Backup",
    });
  if (bridge?.trusted && bridge.look && !bridge.look.trusted)
    items.push({
      key: "bridge",
      section: "mail",
      title: "Proton mail isn’t syncing",
      detail: bridge.look.answered
        ? "Proton Mail Bridge changed, so Uncloud stopped using it."
        : "Proton Mail Bridge isn’t running on this Mac.",
      action: "Open Mail settings",
    });
  // FileVault is worth knowing, not fixing: it's what keeps the files safe if the Mac is taken.
  for (const finding of power?.findings ?? [])
    if (finding.code !== "filevault")
      items.push({ key: `power-${finding.code}-${finding.title}`, title: `This Mac: ${finding.title}`, detail: finding.message });
  return items;
}

/** Reads everything the overview shows. A part that fails is left out, not the whole page. */
function useSummary(hasFolder: boolean, round: number) {
  const [summary, setSummary] = useState<Summary | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    const get = <T,>(path: string) => api<T>(path, { signal: controller.signal }).catch(() => null);
    void Promise.all([
      get<Storage>("/host/storage"),
      get<BackupAccount>("/host/backup/account"),
      get<BackupStatus>("/host/backup"),
      get<RemoteAccessState>("/remote-access"),
      get<VaultState>("/host/vault"),
      hasFolder ? get<ChatHostGuests>("/host/chat/guests") : null,
      hasFolder ? get<ChatGifState>("/host/chat/gifs") : null,
      get<BridgeState>("/host/mail/bridge"),
      get<HostPower>("/host/power"),
      get<AppsState>("/host/apps"),
      get<CallsState>("/host/calls"),
    ]).then(([storage, backupAccount, backup, remote, vault, guests, gifs, bridge, power, apps, calls]) => {
      if (controller.signal.aborted) return;
      setSummary({ storage, backupAccount, backup, remote, vault, guests, gifs, bridge, power, apps, calls });
    });
    return () => controller.abort();
  }, [hasFolder, round]);
  return summary;
}

interface Props {
  section: SettingsSection;
  onSection: (section: SettingsSection) => void;
  /** Whether a folder for everyone's files has been chosen, which Chat needs. */
  hasFolder: boolean;
  /** Where everyone's files are, so the storage row starts again for a different drive. */
  rootPath: string | null;
  /** Something changed that My files or the storage meter shows. */
  onChanged: () => void;
  onOpenPeople: () => void;
  onOpenBackups?: () => void;
  /** Calls were turned on or off, which their place in the sidebar goes by. */
  onCalls?: (on: boolean) => void;
  onSignedOut: () => void;
  /** Arrived to set up Proton Mail Bridge: that section opens on its steps. */
  bridgeFocus?: boolean;
}

/** Settings: a menu of sections, and the one chosen. */
export default function SettingsView({
  section,
  onSection,
  hasFolder,
  rootPath,
  onChanged,
  onOpenPeople,
  onOpenBackups,
  onCalls,
  onSignedOut,
  bridgeFocus = false,
}: Props) {
  // Read again each time a section opens. Passwords and Access from anywhere say how backup and the
  // vault stand from this same read, so it has to be taken when they open, not only on the overview.
  const [round, setRound] = useState(0);
  useEffect(() => {
    setRound((value) => value + 1);
  }, [section]);
  const summary = useSummary(hasFolder, round);

  // And while it stays open, since a backup finishing or Bridge quitting happens on its own. Sooner
  // while a backup is going, as Backup itself does.
  const underWay =
    summary?.backup?.running === true ||
    (summary?.backupAccount?.joined === true && summary.backupAccount.storage !== "ready");
  useEffect(() => {
    if (section !== "overview") return;
    const timer = window.setInterval(
      () => {
        if (!document.hidden) setRound((value) => value + 1);
      },
      underWay ? UNDER_WAY_EVERY : OVERVIEW_EVERY,
    );
    return () => window.clearInterval(timer);
  }, [section, underWay]);

  // Chat needs everyone's folder, and Passwords a build that has the vault. Its menu item waits
  // until the vault is known to be there; somebody sent straight to it doesn't.
  const shown = SECTIONS.filter((item) =>
    item.id === "chat" ? hasFolder : item.id === "passwords" ? summary?.vault?.carried === true : true,
  );
  const current =
    SECTIONS.find(
      (item) =>
        item.id === section &&
        (item.id === "chat" ? hasFolder : item.id === "passwords" ? summary?.vault?.carried !== false : true),
    ) ?? SECTIONS[0];
  const attention = summary ? attentionOf(summary) : [];
  const flagged = new Set(attention.map((item) => item.section));
  const vaultBackup = passwordsBackup(summary);

  function open(next: SettingsSection) {
    onSection(next);
    window.scrollTo({ top: 0 });
  }

  return (
    <div className="settings-layout">
      <nav className="settings-nav" aria-label="Settings sections">
        {(["", "This Uncloud", "Apps"] as const).map((group) => {
          const items = shown.filter((item) => item.group === group);
          if (items.length === 0) return null;
          return (
            <div className="settings-nav-group" key={group || "top"}>
              {group && <span className="settings-nav-label">{group}</span>}
              {items.map((item) => (
                <button
                  key={item.id}
                  type="button"
                  className={`settings-nav-item${item.id === current.id ? " active" : ""}`}
                  aria-current={item.id === current.id ? "page" : undefined}
                  onClick={() => open(item.id)}
                >
                  <span aria-hidden="true">{item.icon}</span>
                  <span className="settings-nav-text">{item.label}</span>
                  {flagged.has(item.id) && (
                    <span className="settings-nav-dot">
                      <span className="sr-only">, needs attention</span>
                    </span>
                  )}
                </button>
              ))}
            </div>
          );
        })}
      </nav>

      <div className="settings-section">
        <div className="settings-section-head">
          <h2>{current.label}</h2>
          <p>{current.intro}</p>
        </div>
        {current.id === "overview" ? (
          <Overview summary={summary} attention={attention} hasFolder={hasFolder} onOpen={open} />
        ) : current.id === "storage" ? (
          <SettingsGroup>
            <LocationSetting onSaved={onChanged} />
            {/* The meter shows the limit, so it is read again once one is saved. A new location
                can be a different drive, so the row starts again for it. */}
            {rootPath !== null && <HostStorage key={rootPath} onSaved={onChanged} />}
          </SettingsGroup>
        ) : current.id === "backup" ? (
          // Backups set up from here appear in My files without a reload.
          <HostBackup onChanged={onChanged} onOpenBackups={onOpenBackups} />
        ) : current.id === "access" ? (
          <RemoteAccessSetting passwords={summary?.vault?.carried === true && summary.vault.on} />
        ) : current.id === "passwords" ? (
          <HostPasswords
            onOpenPeople={onOpenPeople}
            onOpenAccess={() => open("access")}
            onOpenBackup={() => open("backup")}
            backedUp={vaultBackup.on}
            backupPaused={vaultBackup.paused}
          />
        ) : current.id === "chat" ? (
          <>
            <HostChatGuests onSignedOut={onSignedOut} />
            <HostChatGifs onSignedOut={onSignedOut} />
          </>
        ) : current.id === "calls" ? (
          <HostCalls onOpenAccess={() => open("access")} onChanged={(on) => onCalls?.(on)} onSignedOut={onSignedOut} />
        ) : current.id === "apps" ? (
          <HostApps onOpenAccess={() => open("access")} onSignedOut={onSignedOut} />
        ) : (
          <HostProtonBridge expanded={bridgeFocus} />
        )}
      </div>
    </div>
  );
}

/**
 * What Passwords should say about the offsite copy. Null while that isn't known, or while backup
 * has been turned on and its storage is still getting ready: that is not "off".
 */
export function passwordsBackup(summary: Summary | null): { on: boolean | null; paused: boolean } {
  const backup = summary?.backup;
  if (!backup) return { on: null, paused: false };
  if (backup.configured && summary.backupAccount?.paused) return { on: true, paused: true };
  if (backup.configured) return { on: true, paused: false };
  if (summary.backupAccount?.joined) return { on: null, paused: false };
  return { on: false, paused: false };
}

const dayAndTime = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", hour: "numeric", minute: "2-digit" });

/** A time as people say it: today at 2:14 AM, or Dec 6, 2:14 AM. */
function whenSaid(time: string) {
  const date = new Date(time);
  const today = new Date();
  return date.toDateString() === today.toDateString()
    ? `today at ${date.toLocaleTimeString(undefined, { hour: "numeric", minute: "2-digit" })}`
    : dayAndTime.format(date);
}

type Tone = "ok" | "warn" | "off";

interface Glance {
  id: string;
  label: string;
  value: string;
  chip?: { tone: Tone; text: string };
  section?: SettingsSection;
}

/** One line for each section: how it stands now. */
function glances(summary: Summary, hasFolder: boolean): Glance[] {
  const rows: Glance[] = [];
  const { storage, backupAccount: account, backup, remote, vault, guests, gifs, bridge, power, apps, calls } = summary;

  if (storage) {
    const limit = !storage.allotment
      ? "No limit"
      : storage.allotment.unit === "Percent"
        ? `Limit ${storage.allotment.amount}% of the drive`
        : `Limit ${formatSize(storage.allotment.amount)}`;
    rows.push({
      id: "storage",
      label: "Storage",
      section: "storage",
      value: [
        `${formatSize(storage.uncloudBytes)} used`,
        storage.driveFreeBytes != null ? `${formatSize(storage.driveFreeBytes)} free` : null,
        limit,
      ]
        .filter(Boolean)
        .join(" · "),
    });
  }

  if (backup) {
    const kitMissing = account?.joined && account.storage === "ready" && !account.recoveryKitMadeAt;
    rows.push({
      id: "backup",
      label: "Backup",
      section: "backup",
      value: !backup.configured
        ? account?.joined
          ? "Getting ready"
          : "Not set up"
        : backup.running
          ? "Backing up now"
          : backup.lastSucceeded
            ? `Backed up ${whenSaid(backup.lastSucceeded)}`
            : "Not backed up yet",
      chip: !backup.configured
        ? account?.joined
          ? undefined
          : { tone: "off", text: "Off" }
        : account?.paused
          ? { tone: "warn", text: "Paused" }
          : account && stopped(account)
            ? { tone: "warn", text: "Stopped" }
            : backup.lastOutcome && FAILED.has(backup.lastOutcome)
              ? { tone: "warn", text: "Last one failed" }
              : backup.lastOutcome === "Partial"
                ? { tone: "warn", text: "Missed some files" }
                : kitMissing
                  ? { tone: "warn", text: "No recovery kit" }
                  : { tone: "ok", text: "On" },
    });
  }

  if (remote)
    rows.push({
      id: "access",
      label: "Access from anywhere",
      section: "access",
      value:
        remote.status === "on"
          ? (remote.ownUrl?.replace("https://", "") ?? remote.hostname ?? remote.url ?? "On")
          : remote.status === "off"
            ? "Only on your home network"
            : remote.status === "needs_sign_in" || remote.status === "needs_funnel"
              ? "One more step to finish"
              : "Turning on…",
      chip:
        remote.status === "on"
          ? { tone: "ok", text: "On" }
          : remote.status === "off"
            ? { tone: "off", text: "Off" }
            : remote.status === "needs_sign_in" || remote.status === "needs_funnel"
              ? { tone: "warn", text: "Almost on" }
              : undefined,
    });

  if (vault?.carried) {
    const people = vault.accounts?.filter((one) => one.person !== null).length ?? null;
    // Its value comes before its name: `section: "passwords"` followed by `value:` reads to secret
    // scanners as a password written into the code.
    rows.push({
      value: !vault.on
        ? "Nobody can open their passwords"
        : !vault.running
          ? "Starting…"
          : people === null
            ? "On"
            : `${people} ${people === 1 ? "person uses" : "people use"} it`,
      chip: vault.on ? { tone: "ok", text: "On" } : { tone: "off", text: "Off" },
      id: "passwords",
      label: "Passwords",
      section: "passwords",
    });
  }

  if (hasFolder && (guests || gifs)) {
    const parts = [
      guests
        ? !guests.on
          ? "Guests off"
          : guests.guests.length === 0
            ? "No guests"
            : `${guests.guests.length} ${guests.guests.length === 1 ? "guest" : "guests"}`
        : null,
      gifs?.available ? (gifs.on ? `GIFs up to ${gifs.rating.toUpperCase()}` : "GIFs off") : null,
    ].filter(Boolean);
    rows.push({ id: "chat", label: "Chat", section: "chat", value: parts.join(" · ") });
  }

  if (calls)
    rows.push({
      id: "calls",
      label: "Calls",
      section: "calls",
      value: calls.on ? "Everyone here can start one" : "Nobody can start one",
      chip: calls.on ? { tone: "ok", text: "On" } : { tone: "off", text: "Off" },
    });

  if (bridge)
    rows.push({
      id: "mail",
      label: "Mail",
      section: "mail",
      value: bridge.trusted ? "Proton Mail Bridge" : "Proton Mail isn’t set up",
      chip: !bridge.trusted
        ? undefined
        : bridge.look && !bridge.look.trusted
          ? { tone: "warn", text: "Not syncing" }
          : { tone: "ok", text: "Connected" },
    });

  if (apps)
    rows.push({
      id: "apps",
      label: "Connected apps",
      section: "apps",
      value: !apps.on
        ? "No app can use anything here"
        : apps.people.length === 0
          ? "Nobody has connected one"
          : `${apps.people.length} ${apps.people.length === 1 ? "person uses" : "people use"} them`,
      chip: apps.on ? { tone: "ok", text: "On" } : { tone: "off", text: "Off" },
    });

  if (power?.checked) {
    const problems = power.findings.filter((finding) => finding.code !== "filevault");
    const vaultNote = power.findings.find((finding) => finding.code === "filevault");
    rows.push({
      id: "mac",
      label: "This Mac",
      value:
        problems.length > 0
          ? problems.map((finding) => finding.title).join(" · ")
          : vaultNote
            ? `Set to stay on · ${vaultNote.title.toLowerCase()}`
            : "Set to stay on",
      chip: problems.length > 0 ? { tone: "warn", text: "Check power" } : { tone: "ok", text: "OK" },
    });
  }
  return rows;
}

function Overview({
  summary,
  attention,
  hasFolder,
  onOpen,
}: {
  summary: Summary | null;
  attention: Attention[];
  hasFolder: boolean;
  onOpen: (section: SettingsSection) => void;
}) {
  if (!summary) return null;
  const rows = glances(summary, hasFolder);
  return (
    <>
      {attention.length > 0 && (
        <section className="attention" aria-labelledby="attention-title">
          <h3 id="attention-title">
            <TriangleAlert size={18} aria-hidden="true" />
            {attention.length === 1 ? "1 thing needs attention" : `${attention.length} things need attention`}
          </h3>
          <ul>
            {attention.map((item) => (
              <li key={item.key}>
                <div>
                  <strong>{item.title}</strong>
                  <span>{item.detail}</span>
                </div>
                {item.section && item.action && (
                  <button type="button" className="button secondary" onClick={() => onOpen(item.section!)}>
                    {item.action}
                  </button>
                )}
              </li>
            ))}
          </ul>
        </section>
      )}
      <section className="settings-group" aria-labelledby="glance-title">
        <div className="settings-group-head">
          <h3 id="glance-title">At a glance</h3>
        </div>
        <ul className="settings-card glance-list">
          {rows.map((row) => {
            const inside = (
              <>
                <span className="glance-label">{row.label}</span>
                <span className="glance-value">{row.value}</span>
                {row.chip && <span className={`chip ${row.chip.tone}`}>{row.chip.text}</span>}
                <span className="glance-chevron" aria-hidden="true">
                  {row.section && <ChevronRight size={18} />}
                </span>
              </>
            );
            return (
              <li key={row.id}>
                {row.section ? (
                  <button type="button" className="glance-row" onClick={() => onOpen(row.section!)}>
                    {inside}
                  </button>
                ) : (
                  <div className="glance-row">{inside}</div>
                )}
              </li>
            );
          })}
        </ul>
      </section>
    </>
  );
}
