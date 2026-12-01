import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen } from "@testing-library/react";
import { HostPasswords } from "./HostPasswords";
import type { VaultState } from "./api";

/**
 * The password vault in Settings: the switch, where people reach it, and who may make an account.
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
    if (method === "POST" && path === "/host/vault/invitations") {
      const email = (JSON.parse(String(init!.body)) as { email: string }).email;
      if (email === "taken@example.com") return Promise.resolve(json({ detail: "taken@example.com already has an account in the vault, or an invitation." }, 400));
      vault = {
        ...vault,
        accounts: [...(vault.accounts ?? []), { id: "new", email, registered: false, enabled: true, lastActive: null }],
      };
    }
    // Taking an invitation back turns its account off; turning it on again is its own request.
    const turn = (enabled: boolean, id: string) =>
      (vault = { ...vault, accounts: (vault.accounts ?? []).map((account) => (account.id === id ? { ...account, enabled } : account)) });
    if (method === "DELETE") turn(false, decodeURIComponent(path.split("/").pop()!));
    if (method === "POST" && path.endsWith("/enable")) turn(true, decodeURIComponent(path.split("/").at(-2)!));
    return Promise.resolve(json(vault));
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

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
    const toggle = screen.getByRole("switch", { name: "Password vault" });
    expect(toggle).toHaveAttribute("aria-checked", "false");
    expect(screen.getByText(/keeps everything in it/)).toBeInTheDocument();

    vault = { ...vault, on: true, running: false, detail: "Uncloud is still starting the vault." };
    await click(toggle);

    expect(sent).toEqual([{ method: "PUT", path: "/host/vault", body: { enabled: true } }]);
    expect(screen.getByRole("switch", { name: "Password vault" })).toHaveAttribute("aria-checked", "true");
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
      await click(screen.getByRole("switch", { name: "Password vault" }));
      expect(screen.getByRole("switch", { name: "Password vault" })).toHaveAttribute("aria-checked", "true");

      await act(async () => {
        release!();
      });
      expect(screen.getByRole("switch", { name: "Password vault" })).toHaveAttribute("aria-checked", "true");
    } finally {
      vi.useRealTimers();
    }
  });

  it("says Bitwarden's apps need Access from anywhere while it's off", async () => {
    vault = { ...off, on: true, running: true, outside: "off", accounts: [] };
    await show();
    expect(screen.getByText(/turn on Access from anywhere as well/)).toBeInTheDocument();
    expect(screen.getByText("On · this computer only")).toBeInTheDocument();
  });

  it("gives the address to type into Bitwarden's apps", async () => {
    vault = { ...off, on: true, running: true, address: "https://home.tail9f3a.ts.net:8443", accounts: [] };
    await show();
    expect(screen.getByRole("link", { name: "https://home.tail9f3a.ts.net:8443" })).toBeInTheDocument();
    expect(screen.getByText(/choose Self-hosted and enter this address/)).toBeInTheDocument();
  });

  it("invites an address, and takes back an invitation nobody used", async () => {
    vault = {
      ...off,
      on: true,
      running: true,
      accounts: [{ id: "made", email: "bo@example.com", registered: true, enabled: true, lastActive: "2026-12-01 10:00:00" }],
    };
    await show();
    // An account somebody made holds their passwords, and isn't taken away from here.
    expect(screen.queryByRole("button", { name: "Take back" })).not.toBeInTheDocument();
    expect(screen.getByText("Last used 2026-12-01 10:00:00")).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("Email address to invite"), { target: { value: " cy@example.com " } });
    await click(screen.getByRole("button", { name: "Invite" }));

    expect(sent).toEqual([{ method: "POST", path: "/host/vault/invitations", body: { email: "cy@example.com" } }]);
    expect(screen.getByText("Invited. cy@example.com can make an account now.")).toBeInTheDocument();
    expect(screen.getByText("Invited · hasn’t made the account yet")).toBeInTheDocument();
    expect(screen.getByLabelText("Email address to invite")).toHaveValue("");

    // Taken back, it's turned off rather than removed, and can be invited again.
    await click(screen.getByRole("button", { name: "Take back" }));
    expect(sent.at(-1)).toEqual({ method: "DELETE", path: "/host/vault/invitations/new", body: undefined });
    expect(screen.getByText("Taken back")).toBeInTheDocument();
    expect(screen.getByText("Taken back. cy@example.com can’t use the vault now.")).toBeInTheDocument();

    await click(screen.getByRole("button", { name: "Invite again" }));
    expect(sent.at(-1)).toEqual({ method: "POST", path: "/host/vault/accounts/new/enable", body: undefined });
    expect(screen.getByText("Invited · hasn’t made the account yet")).toBeInTheDocument();
  });

  it("offers to turn on an account made just as its invitation was taken back", async () => {
    vault = {
      ...off,
      on: true,
      running: true,
      accounts: [{ id: "racing", email: "dee@example.com", registered: true, enabled: false, lastActive: null }],
    };
    await show();
    expect(screen.getByText("Turned off")).toBeInTheDocument();

    await click(screen.getByRole("button", { name: "Turn on" }));
    expect(sent).toEqual([{ method: "POST", path: "/host/vault/accounts/racing/enable", body: undefined }]);
    expect(screen.getByText("Turned on. dee@example.com can sign in again.")).toBeInTheDocument();
  });

  it("says why an invitation didn't go, and keeps what was typed", async () => {
    vault = { ...off, on: true, running: true, accounts: [] };
    await show();
    fireEvent.change(screen.getByLabelText("Email address to invite"), { target: { value: "taken@example.com" } });
    await click(screen.getByRole("button", { name: "Invite" }));

    expect(screen.getByRole("alert")).toHaveTextContent("already has an account in the vault");
    expect(screen.getByLabelText("Email address to invite")).toHaveValue("taken@example.com");
  });
});
