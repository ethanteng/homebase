import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { useState } from "react";
import SettingsView, { attentionOf } from "./SettingsView";
import type { Summary, SettingsSection } from "./SettingsView";
import type { BackupAccount, BackupStatus, HostPower, VaultState } from "./api";

/**
 * Settings as a whole: its menu of sections, and the overview that says how this Uncloud stands
 * and what needs seeing to. What the host answers is stood in for; what's made of it is not.
 */

const GB = 1024 ** 3;

const account: BackupAccount = {
  joined: true,
  service: null,
  household: null,
  host: null,
  hostName: null,
  joinedAt: null,
  storage: "ready",
  step: null,
  bucket: null,
  recoveryKitMadeAt: null,
  paused: false,
};

const backedUp: BackupStatus = {
  configured: true,
  running: false,
  lastStarted: null,
  lastFinished: "2026-12-07T02:20:00Z",
  lastOutcome: "Succeeded",
  message: null,
  lastSucceeded: "2026-12-07T02:20:00Z",
  snapshot: null,
  filesNew: null,
  filesChanged: null,
  bytesAdded: null,
  totalFiles: null,
  totalBytes: null,
  lastPruned: null,
};

const vaultOn: VaultState = {
  carried: true,
  on: true,
  running: true,
  detail: null,
  address: null,
  outside: "on",
  accounts: [
    { id: "bo", email: "bo@example.com", registered: true, enabled: true, lastActive: null, person: "Bo", formerly: false },
    { id: "cy", email: "cy@example.com", registered: true, enabled: true, lastActive: null, person: "Cy", formerly: false },
  ],
  accountsDetail: null,
};

const power: HostPower = {
  checked: true,
  findings: [
    { code: "sleeps", title: "Goes to sleep after 10 minutes", message: "Turn on Keep This Mac Awake in the Uncloud menu.", inMenu: true },
    {
      code: "filevault",
      title: "After a restart, somebody must sign in",
      message: "Uncloud starts once someone signs in to the Mac.",
      inMenu: false,
    },
  ],
};

let answers: Record<string, unknown>;

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

beforeEach(() => {
  answers = {
    "/host/storage": {
      allotment: null,
      driveFreeBytes: 400 * GB,
      driveTotalBytes: 1000 * GB,
      uncloudBytes: 100 * GB,
      freeBytes: 400 * GB,
      totalBytes: 1000 * GB,
      capped: false,
    },
    "/host/backup/account": account,
    "/host/backup": backedUp,
    "/remote-access": {
      provider: "tailscale",
      hostname: "home.tail9f3a.ts.net",
      url: "https://home.tail9f3a.ts.net",
      status: "on",
      detail: null,
      signInUrl: null,
      publicUrl: "https://home.tail9f3a.ts.net",
      canChange: true,
    },
    "/host/vault": vaultOn,
    "/host/chat/guests": { on: true, guests: [], invitations: [] },
    "/host/chat/gifs": { available: true, on: true, rating: "pg" },
    "/host/power": power,
  };
  vi.stubGlobal("fetch", (input: RequestInfo | URL) => {
    const path = String(input).replace(/^.*\/api/, "");
    return Promise.resolve(path in answers ? json(answers[path]) : json({ detail: "Not here." }, 404));
  });
  vi.spyOn(window, "scrollTo").mockImplementation(() => {});
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

/** Settings with its section kept the way App keeps it. */
function Harness({ start = "overview", hasFolder = true }: { start?: SettingsSection; hasFolder?: boolean }) {
  const [section, setSection] = useState<SettingsSection>(start);
  return (
    <SettingsView
      section={section}
      onSection={setSection}
      hasFolder={hasFolder}
      rootPath={hasFolder ? "/Volumes/Family Drive/Uncloud" : null}
      onChanged={() => {}}
      onOpenPeople={() => {}}
      onSignedOut={() => {}}
    />
  );
}

async function show(props: { start?: SettingsSection; hasFolder?: boolean } = {}) {
  await act(async () => {
    render(<Harness {...props} />);
  });
}

const empty: Summary = {
  storage: null,
  backupAccount: null,
  backup: null,
  remote: null,
  vault: null,
  guests: null,
  gifs: null,
  bridge: null,
  dropbox: null,
  power: null,
};

describe("what needs attention", () => {
  it("names what's wrong and where to see to it, leaving FileVault to be known about", () => {
    const items = attentionOf({ ...empty, backupAccount: account, backup: backedUp, power });
    expect(items.map((item) => [item.title, item.section])).toEqual([
      ["No recovery kit for your backup", "backup"],
      ["This Mac: Goes to sleep after 10 minutes", undefined],
    ]);
  });

  it("says Passwords needs Access from anywhere, and a backup, when it has neither", () => {
    const items = attentionOf({
      ...empty,
      vault: { ...vaultOn, outside: "off" },
      backup: { ...backedUp, configured: false },
    });
    expect(items.map((item) => item.key)).toEqual(["vault-outside", "vault-backup"]);
  });

  it("says when the last backup missed files, though it still counts as backed up", () => {
    const message = "Backed up, but 2 files couldn't be read and aren't in it. Uncloud's log says which.";
    const items = attentionOf({
      ...empty,
      backupAccount: { ...account, recoveryKitMadeAt: "2026-12-01T10:00:00Z" },
      backup: { ...backedUp, lastOutcome: "Partial", message },
    });
    expect(items.map((item) => [item.title, item.detail, item.section])).toEqual([
      ["The last backup missed some files", message, "backup"],
    ]);
  });

  it("says nothing when all is well", () => {
    expect(
      attentionOf({
        ...empty,
        backupAccount: { ...account, recoveryKitMadeAt: "2026-12-01T10:00:00Z" },
        backup: backedUp,
        vault: vaultOn,
        power: { checked: true, findings: [] },
      }),
    ).toEqual([]);
  });
});

describe("Settings", () => {
  it("opens on an overview of what needs attention and how each section stands", async () => {
    await show();
    expect(screen.getByRole("heading", { name: "Overview", level: 2 })).toBeInTheDocument();

    const attention = screen.getByRole("region", { name: "2 things need attention" });
    expect(within(attention).getByText("No recovery kit for your backup")).toBeInTheDocument();
    expect(within(attention).getByText("This Mac: Goes to sleep after 10 minutes")).toBeInTheDocument();

    const glance = screen.getByRole("region", { name: "At a glance" });
    expect(within(glance).getByText("100 GB used · 400 GB free · No limit")).toBeInTheDocument();
    expect(within(glance).getByText("home.tail9f3a.ts.net")).toBeInTheDocument();
    expect(within(glance).getByText("2 people use it")).toBeInTheDocument();
    expect(within(glance).getByText("No recovery kit")).toBeInTheDocument();
    expect(within(glance).getByText(/^Goes to sleep after 10 minutes$/)).toBeInTheDocument();
  });

  it("goes to a section from its menu item, from its line, and from what needs attention", async () => {
    await show();
    const menu = screen.getByRole("navigation", { name: "Settings sections" });
    // Backup has something to see to, so its menu item says so.
    expect(within(menu).getByRole("button", { name: "Backup, needs attention" })).toBeInTheDocument();

    await act(async () => {
      fireEvent.click(within(menu).getByRole("button", { name: "Storage" }));
    });
    expect(screen.getByRole("heading", { name: "Storage", level: 2 })).toBeInTheDocument();
    expect(within(menu).getByRole("button", { name: "Storage" })).toHaveAttribute("aria-current", "page");

    await act(async () => {
      fireEvent.click(within(menu).getByRole("button", { name: "Overview" }));
    });
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Make recovery kit" }));
    });
    expect(screen.getByRole("heading", { name: "Backup", level: 2 })).toBeInTheDocument();

    await act(async () => {
      fireEvent.click(within(menu).getByRole("button", { name: "Overview" }));
    });
    await act(async () => {
      const glance = screen.getByRole("region", { name: "At a glance" });
      fireEvent.click(within(glance).getByRole("button", { name: /^Access from anywhere/ }));
    });
    expect(screen.getByRole("heading", { name: "Access from anywhere", level: 2 })).toBeInTheDocument();
  });

  it("leaves out Passwords on a build without it, and Chat until there's a folder for everyone's files", async () => {
    answers["/host/vault"] = { ...vaultOn, carried: false };
    await show({ hasFolder: false });
    const menu = screen.getByRole("navigation", { name: "Settings sections" });
    expect(within(menu).queryByRole("button", { name: "Passwords" })).toBeNull();
    expect(within(menu).queryByRole("button", { name: "Chat" })).toBeNull();
    expect(within(menu).getByRole("button", { name: "Mail" })).toBeInTheDocument();
  });

  it("keeps reading while the overview stays open, sooner while a backup is going", async () => {
    vi.useFakeTimers();
    try {
      answers["/host/backup"] = { ...backedUp, running: true };
      await show();
      const glance = screen.getByRole("region", { name: "At a glance" });
      expect(within(glance).getByText("Backing up now")).toBeInTheDocument();

      answers["/host/backup"] = { ...backedUp, lastOutcome: "Partial", message: "Backed up, but 1 file couldn't be read." };
      await act(async () => {
        await vi.advanceTimersByTimeAsync(5000);
      });
      expect(within(glance).queryByText("Backing up now")).toBeNull();
      expect(within(glance).getByText("Missed some files")).toBeInTheDocument();
      expect(screen.getByText("The last backup missed some files")).toBeInTheDocument();

      answers["/host/power"] = { checked: true, findings: [] };
      await act(async () => {
        await vi.advanceTimersByTimeAsync(5000);
      });
      // Nothing under way now, so it waits longer before looking again.
      expect(screen.getByText("This Mac: Goes to sleep after 10 minutes")).toBeInTheDocument();
      await act(async () => {
        await vi.advanceTimersByTimeAsync(10000);
      });
      expect(screen.queryByText("This Mac: Goes to sleep after 10 minutes")).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it("has no line for this Mac on a host that isn't one", async () => {
    answers["/host/power"] = { checked: false, findings: [] };
    await show();
    expect(screen.queryByText("This Mac")).toBeNull();
  });
});
