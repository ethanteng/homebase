import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, render, screen } from "@testing-library/react";
import { HostPasswords } from "./HostPasswords";
import type { VaultAccount, VaultState } from "./api";

/**
 * The password vault in Settings: the switch, where people reach it, and the accounts in it.
 * What the server answers is stood in for; what's sent, and what's shown for each answer, is not.
 */

let vault: VaultState;
let sent: { method: string; path: string; body?: unknown }[] = [];

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const off: VaultState = {
  carried: true,
  on: false,
  running: false,
  detail: null,
  address: null,
  outside: "on",
  accounts: null,
  accountsDetail: null,
};

beforeEach(() => {
  vault = { ...off };
  sent = [];
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^.*\/api/, "");
    const method = init?.method ?? "GET";
    if (method !== "GET") sent.push({ method, path, body: init?.body ? JSON.parse(String(init.body)) : undefined });
    if (path.includes("/refused")) return Promise.resolve(json({ detail: "That account is Bo’s, so it’s turned on from People." }, 409));
    // Taking an invitation back turns its account off; turning it on again is its own request.
    const turn = (enabled: boolean, id: string) =>
      (vault = { ...vault, accounts: (vault.accounts ?? []).map((account) => (account.id === id ? { ...account, enabled } : account)) });
    const id = decodeURIComponent(path.split("/").at(/\/(en|dis)able$/.test(path) ? -2 : -1)!);
    if (method === "POST" && path.endsWith("/disable")) turn(false, id);
    if (method === "DELETE" && path.startsWith("/host/vault/invitations/")) turn(false, id);
    if (method === "POST" && path.endsWith("/enable")) turn(true, id);
    if (method === "DELETE" && path.startsWith("/host/vault/accounts/"))
      vault = { ...vault, accounts: (vault.accounts ?? []).filter((account) => account.id !== id) };
    return Promise.resolve(json(vault));
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function account(fields: Partial<VaultAccount> & { id: string; email: string }): VaultAccount {
  return { registered: true, enabled: true, lastActive: null, person: null, formerly: false, ...fields };
}

async function show() {
  await act(async () => {
    render(<HostPasswords />);
  });
}

async function click(element: HTMLElement) {
  await act(async () => {
    element.click();
  });
}

describe("the password vault in Settings", () => {
  it("shows nothing at all on a build without the vault", async () => {
    vault = { ...off, carried: false };
    await show();
    expect(screen.queryByText("Passwords")).not.toBeInTheDocument();
  });

  it("turns the vault on", async () => {
    await show();
    const toggle = screen.getByRole("switch", { name: "Passwords" });
    expect(toggle).toHaveAttribute("aria-checked", "false");
    expect(screen.getByText(/keeps everything in it/)).toBeInTheDocument();

    vault = { ...vault, on: true, running: false, detail: "Uncloud is still starting the vault." };
    await click(toggle);

    expect(sent).toEqual([{ method: "PUT", path: "/host/vault", body: { enabled: true } }]);
    expect(screen.getByRole("switch", { name: "Passwords" })).toHaveAttribute("aria-checked", "true");
    expect(screen.getByText("Uncloud is still starting the vault.")).toBeInTheDocument();
  });

  it("doesn't put back how things stood before a change, from a refresh that answers after it", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      await show();
      const answer = globalThis.fetch;
      let release: (() => void) | undefined;
      const before = { ...vault };
      vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) =>
        (init?.method ?? "GET") === "GET"
          ? new Promise<Response>((resolve) => {
              release = () => resolve(json(before));
            })
          : answer(input, init),
      );
      // A refresh goes out, and is still out when the switch is turned on.
      await act(async () => {
        await vi.advanceTimersByTimeAsync(5000);
      });
      expect(release).toBeDefined();
      vault = { ...vault, on: true, running: true, accounts: [] };
      await click(screen.getByRole("switch", { name: "Passwords" }));
      expect(screen.getByRole("switch", { name: "Passwords" })).toHaveAttribute("aria-checked", "true");

      await act(async () => {
        release!();
      });
      expect(screen.getByRole("switch", { name: "Passwords" })).toHaveAttribute("aria-checked", "true");
    } finally {
      vi.useRealTimers();
    }
  });

  it("says Bitwarden's apps need Access from anywhere while it's off", async () => {
    vault = { ...off, on: true, running: true, outside: "off", accounts: [] };
    const access = vi.fn();
    await act(async () => {
      render(<HostPasswords onOpenAccess={access} />);
    });
    expect(screen.getByText("Bitwarden’s apps can’t reach Passwords")).toBeInTheDocument();
    expect(screen.getByText("They need Access from anywhere, which is off.")).toBeInTheDocument();
    await click(screen.getByRole("button", { name: "Turn on Access from anywhere" }));
    expect(access).toHaveBeenCalled();
  });

  it("says whether the passwords are in the offsite backup, and where to set it up if not", async () => {
    vault = { ...off, on: true, running: true, accounts: [] };
    const backup = vi.fn();
    const shown = render(<HostPasswords backedUp={false} onOpenBackup={backup} />);
    await act(async () => {});
    expect(screen.getByText("There’s only one copy of these passwords")).toBeInTheDocument();
    await click(screen.getByRole("button", { name: "Set up Backup" }));
    expect(backup).toHaveBeenCalled();
    shown.unmount();

    await act(async () => {
      render(<HostPasswords backedUp />);
    });
    expect(screen.getByText("Included in the nightly offsite backup")).toBeInTheDocument();
    expect(screen.queryByText("There’s only one copy of these passwords")).not.toBeInTheDocument();
  });

  it("says new passwords stay on this Mac while backups are paused", async () => {
    vault = { ...off, on: true, running: true, accounts: [] };
    const backup = vi.fn();
    await act(async () => {
      render(<HostPasswords backedUp backupPaused onOpenBackup={backup} />);
    });
    expect(screen.getByText("New passwords aren’t being backed up")).toBeInTheDocument();
    expect(screen.queryByText("Included in the nightly offsite backup")).not.toBeInTheDocument();
    expect(screen.queryByText("There’s only one copy of these passwords")).not.toBeInTheDocument();
    await click(screen.getByRole("button", { name: "Open Backup" }));
    expect(backup).toHaveBeenCalled();
  });

  it("gives the address to type into Bitwarden's apps", async () => {
    vault = { ...off, on: true, running: true, address: "https://home.tail9f3a.ts.net:8443", accounts: [] };
    await show();
    expect(screen.getByText("https://home.tail9f3a.ts.net:8443")).toBeInTheDocument();
    expect(screen.getByText(/paste this as the server URL/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Copy" })).toBeInTheDocument();
  });

  it("says whose each account is, and leaves a person's own to People", async () => {
    vault = {
      ...off,
      on: true,
      running: true,
      accounts: [
        account({ id: "bo", email: "bo@example.com", registered: true, lastActive: "2026-12-01 10:00:00", person: "Bo" }),
        account({ id: "cy", email: "cy@example.com", registered: false, person: "Cy" }),
      ],
    };
    const people = vi.fn();
    await act(async () => {
      render(<HostPasswords onOpenPeople={people} />);
    });
    expect(screen.getByText("2 people")).toBeInTheDocument();
    // Theirs are looked after under People: not listed here, and nothing here invites anybody.
    expect(screen.queryByText("bo@example.com")).not.toBeInTheDocument();
    expect(screen.queryByText("Vaults without an owner")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Cancel invitation" })).not.toBeInTheDocument();
    expect(screen.queryByLabelText("Email address to invite")).not.toBeInTheDocument();
    await click(screen.getByRole("button", { name: "Open People" }));
    expect(people).toHaveBeenCalled();
  });

  it("takes back an invitation that's nobody's, and invites it again", async () => {
    vault = {
      ...off,
      on: true,
      running: true,
      accounts: [account({ id: "new", email: "cy@example.com", registered: false })],
    };
    await show();
    expect(screen.getByText("No owner · Invited · not signed up yet")).toBeInTheDocument();

    // Taken back, it's turned off rather than removed, and can be invited again.
    await click(screen.getByRole("button", { name: "Cancel invitation" }));
    expect(sent.at(-1)).toEqual({ method: "DELETE", path: "/host/vault/invitations/new", body: undefined });
    expect(screen.getByText("No owner · Invitation canceled")).toBeInTheDocument();
    expect(screen.getByText("Invitation canceled. cy@example.com can’t use the vault now.")).toBeInTheDocument();

    await click(screen.getByRole("button", { name: "Invite again" }));
    expect(sent.at(-1)).toEqual({ method: "POST", path: "/host/vault/accounts/new/enable", body: undefined });
    expect(screen.getByText("No owner · Invited · not signed up yet")).toBeInTheDocument();
  });

  it("offers to turn on an account made just as its invitation was taken back", async () => {
    vault = {
      ...off,
      on: true,
      running: true,
      accounts: [account({ id: "racing", email: "dee@example.com", registered: true, enabled: false })],
    };
    await show();
    expect(screen.getByText("No owner · Turned off")).toBeInTheDocument();

    await click(screen.getByRole("button", { name: "Turn on" }));
    expect(sent).toEqual([{ method: "POST", path: "/host/vault/accounts/racing/enable", body: undefined }]);
    expect(screen.getByText("Turned on. dee@example.com can sign in again.")).toBeInTheDocument();
  });

  it("turns off an account that's nobody's, and can turn it on again", async () => {
    vault = {
      ...off,
      on: true,
      running: true,
      accounts: [account({ id: "stray", email: "stray@example.com", registered: true, lastActive: "2026-12-01 09:00:00" })],
    };
    await show();
    await click(screen.getByRole("button", { name: "Turn off" }));
    expect(sent).toEqual([{ method: "POST", path: "/host/vault/accounts/stray/disable", body: undefined }]);
    expect(screen.getByText("No owner · Turned off")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Turn on" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Delete vault…" })).toBeInTheDocument();
  });

  it("deletes the vault of somebody deleted here only when asked twice", async () => {
    vault = {
      ...off,
      on: true,
      running: true,
      accounts: [account({ id: "gone", email: "eve@example.com", registered: true, enabled: false, formerly: true })],
    };
    await show();
    expect(screen.getByText("Owner removed · Turned off")).toBeInTheDocument();

    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(true).mockReturnValueOnce(false);
    await click(screen.getByRole("button", { name: "Delete vault…" }));
    expect(asked).toHaveBeenCalledTimes(2);
    expect(sent).toEqual([]);

    asked.mockReturnValue(true);
    await click(screen.getByRole("button", { name: "Delete vault…" }));
    expect(sent).toEqual([{ method: "DELETE", path: "/host/vault/accounts/gone", body: undefined }]);
    expect(screen.queryByText("eve@example.com")).not.toBeInTheDocument();
    expect(screen.getByText("Deleted. eve@example.com’s vault is gone.")).toBeInTheDocument();
  });

  it("says why a change didn't go", async () => {
    vault = {
      ...off,
      on: true,
      running: true,
      accounts: [account({ id: "refused", email: "bo@example.com", registered: true, enabled: false })],
    };
    await show();
    await click(screen.getByRole("button", { name: "Turn on" }));
    expect(screen.getByRole("alert")).toHaveTextContent("turned on from People");
  });
});
