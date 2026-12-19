import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { activityWords, dayOf, isConnectRoute, usedWords } from "./appsApi";
import type { AppAsk, ConnectedAppDetail, ConnectedApps } from "./appsApi";
import ConnectPage from "./ConnectPage";
import HostApps from "./HostApps";
import MyAccount from "./MyAccount";

/**
 * Connected apps on the web: the page that asks somebody whether an app can read their mail, the apps in My account with
 * what each can read and has read, and the administrator's switch. What the host answers is stood in for.
 */

const ADA = { id: "u1", username: "ada", displayName: "Ada", isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null };
const HOME = { id: "a1", address: "ada@gmail.com", service: "Gmail", color: "blue" as const, on: false };
const WORK = { id: "a2", address: "ada@work.example", service: "Zoho Mail", color: "orange" as const, on: false };
const BACK = "https://claude.ai/api/mcp/auth_callback?code=abc&state=s";
const QUERY = "?response_type=code&client_id=https%3A%2F%2Fclaude.ai%2Foauth%2Fmcp-oauth-client-metadata&state=s";

let signedIn: typeof ADA | null;
let ask: AppAsk | { detail: string };
let apps: ConnectedApps;
let detail: ConnectedAppDetail;
let host: { on: boolean; reachable: boolean; people: string[] };
let sent: { method: string; path: string; body: unknown }[];

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

function serve(method: string, path: string, body: Record<string, unknown> | undefined) {
  if (path === "/session") {
    if (method === "POST") {
      signedIn = ADA;
      return json({ user: ADA });
    }
    if (method === "DELETE") signedIn = null;
    return json({ setupNeeded: false, hostConfigured: true, user: signedIn });
  }
  if (path.startsWith("/apps/ask")) {
    if ("detail" in ask) return json(ask, 400);
    return method === "POST" ? json({ back: body?.allow ? BACK : "https://claude.ai/api/mcp/auth_callback?error=access_denied" }) : json(ask);
  }
  if (path === "/apps") return json(apps);
  if (path === "/apps/claude") {
    if (method === "PATCH") {
      const accounts = body?.accounts as string[];
      detail = { ...detail, accounts: detail.accounts.map((account) => ({ ...account, on: accounts.includes(account.id) })) };
    }
    if (method === "DELETE") apps = { ...apps, apps: [] };
    return json(detail);
  }
  if (path === "/host/apps") {
    if (method === "PUT") host = { ...host, on: body?.on === true };
    return json(host);
  }
  return json({ detail: "Not here." }, 404);
}

beforeEach(() => {
  signedIn = ADA;
  ask = { name: "Claude", host: "claude.ai", onThisComputer: false, mail: true, accounts: [HOME, WORK] };
  apps = {
    on: true,
    mail: true,
    address: "https://home.example.ts.net/mcp",
    reachable: true,
    apps: [{ id: "claude", name: "Claude", host: "claude.ai", connectedAt: "2026-12-12T10:00:00Z", usedAt: new Date().toISOString(), accounts: 1 }],
  };
  detail = {
    id: "claude",
    name: "Claude",
    host: "claude.ai",
    connectedAt: "2026-12-12T10:00:00Z",
    usedAt: null,
    accounts: [{ ...HOME, on: true }, WORK],
    activity: [
      { at: new Date().toISOString(), kind: "read", what: "Estimate for the roof", detail: "Harbor Roofing" },
      { at: new Date().toISOString(), kind: "search", what: "“roof”", detail: "4 conversations" },
      { at: "2026-01-09T10:00:00", kind: "held", what: "Your code", detail: "Looks like a sign-in code" },
    ],
  };
  host = { on: false, reachable: true, people: [] };
  sent = [];
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^.*\/api/, "");
    const method = init?.method ?? "GET";
    const body = init?.body ? JSON.parse(String(init.body)) : undefined;
    sent.push({ method, path, body });
    return Promise.resolve(serve(method, path, body));
  });
  // jsdom has the element and not how it opens.
  HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) {
    this.open = true;
  };
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.history.replaceState(null, "", "/");
});

describe("an app asking", () => {
  async function arrive() {
    window.history.replaceState(null, "", `/connect${QUERY}`);
    const left = vi.fn<(to: string) => void>();
    await act(async () => {
      render(<ConnectPage leave={left} />);
    });
    return left;
  }

  it("says who's asking, allows only what's chosen, and goes back with the answer", async () => {
    const left = await arrive();
    expect(await screen.findByRole("heading", { name: "Let Claude read your mail?" })).toBeVisible();
    expect(screen.getByText("claude.ai")).toBeVisible();
    expect(screen.getByText(/It can’t send, move or delete\./)).toBeVisible();
    // Nothing is chosen for them, and there's nothing to allow until something is.
    expect(screen.getByRole("button", { name: "Allow" })).toBeDisabled();

    fireEvent.click(screen.getByRole("checkbox", { name: /ada@work\.example/ }));
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Allow" }));
    });
    // Asked and answered with exactly what the app sent.
    expect(sent.filter(({ path }) => path.startsWith("/apps/ask"))).toEqual([
      { method: "GET", path: `/apps/ask${QUERY}`, body: undefined },
      { method: "POST", path: `/apps/ask${QUERY}`, body: { allow: true, accounts: ["a2"] } },
    ]);
    expect(left).toHaveBeenCalledExactlyOnceWith(BACK);
    expect(screen.getByRole("heading", { name: "Claude can read your mail" })).toBeVisible();
  });

  it("tells the app no, with no accounts", async () => {
    const left = await arrive();
    fireEvent.click(await screen.findByRole("checkbox", { name: /ada@gmail\.com/ }));
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Don’t allow" }));
    });
    expect(sent.at(-1)?.body).toEqual({ allow: false, accounts: [] });
    expect(left).toHaveBeenCalledWith("https://claude.ai/api/mcp/auth_callback?error=access_denied");
  });

  it("asks somebody to sign in first, and then asks them", async () => {
    signedIn = null;
    await arrive();
    expect(await screen.findByRole("heading", { name: "Sign in to connect an app" })).toBeVisible();
    expect(sent.some(({ path }) => path.startsWith("/apps/ask"))).toBe(false);
    fireEvent.change(screen.getByLabelText("Username"), { target: { value: "ada" } });
    fireEvent.change(screen.getByLabelText("Password"), { target: { value: "correct horse" } });
    fireEvent.submit(screen.getByLabelText("Password").closest("form")!);
    expect(await screen.findByRole("heading", { name: "Let Claude read your mail?" })).toBeVisible();
    // Not them: signed out, to sign in as themselves and be asked again.
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Sign out" }));
    });
    expect(await screen.findByRole("heading", { name: "Sign in to connect an app" })).toBeVisible();
  });

  it("warns that an app on this computer could be any there", async () => {
    ask = { name: "Claude Code", host: "claude.ai", onThisComputer: true, mail: true, accounts: [{ ...HOME, on: true }] };
    await arrive();
    expect(await screen.findByText("an app on this computer")).toBeVisible();
    expect(screen.getByText(/Only allow it if you’re connecting one now/)).toBeVisible();
    // What was chosen before, or the only account there is, is chosen already.
    expect(screen.getByRole("button", { name: "Allow" })).toBeEnabled();
  });

  it("says why one can't be connected, and sends one that asked wrongly back to hear so", async () => {
    ask = { detail: "elsewhere.example doesn’t say what this app is." };
    const left = await arrive();
    expect(await screen.findByRole("alert")).toHaveTextContent("elsewhere.example doesn’t say what this app is.");
    expect(left).not.toHaveBeenCalled();
  });

  it("goes straight back when the app is to hear what's wrong", async () => {
    ask = { back: "https://claude.ai/api/mcp/auth_callback?error=invalid_request" };
    const left = await arrive();
    await waitFor(() => expect(left).toHaveBeenCalledWith("https://claude.ai/api/mcp/auth_callback?error=invalid_request"));
  });

  it("has nothing to allow somebody without mail", async () => {
    ask = { name: "Claude", host: "claude.ai", onThisComputer: false, mail: true, accounts: [] };
    await arrive();
    expect(await screen.findByText(/You have no mail accounts in Uncloud yet/)).toBeVisible();
    expect(screen.queryByRole("button", { name: "Allow" })).toBeNull();
  });

  it("is at /connect alone", () => {
    expect(["/connect", "/connect/", "/connected", "/", "/connect/x"].map(isConnectRoute)).toEqual([true, true, false, false, false]);
  });
});

describe("My account", () => {
  const show = async (onOpenAccess?: () => void) => {
    await act(async () => {
      render(<MyAccount me={ADA} onOpenAccess={onOpenAccess} onSignedOut={() => {}} />);
    });
  };

  it("lists the apps, and opens one on what it can read and has read", async () => {
    await show();
    const row = screen.getByRole("button", { name: /Claude/ });
    expect(row).toHaveTextContent("Reads 1 mail account");
    expect(row).toHaveTextContent("Used today");
    await act(async () => {
      fireEvent.click(row);
    });
    expect(screen.getByRole("heading", { name: "Claude" })).toBeVisible();
    expect(screen.getByText("Read “Estimate for the roof”")).toBeVisible();
    expect(screen.getByText("Searched “roof”")).toBeVisible();
    expect(screen.getByText("Held back “Your code”")).toBeVisible();
    // Each day is said once.
    expect(screen.getAllByText("Today")).toHaveLength(1);

    const work = screen.getByRole("switch", { name: /ada@work\.example/ });
    expect(work).toHaveAttribute("aria-checked", "false");
    await act(async () => {
      fireEvent.click(work);
    });
    expect(sent.at(-1)).toEqual({ method: "PATCH", path: "/apps/claude", body: { accounts: ["a1", "a2"] } });
    expect(screen.getByRole("switch", { name: /ada@work\.example/ })).toHaveAttribute("aria-checked", "true");
  });

  it("disconnects one only once that's confirmed", async () => {
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    await show();
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: /Claude/ }));
    });
    fireEvent.click(screen.getByRole("button", { name: "Disconnect" }));
    expect(sent.some(({ method }) => method === "DELETE")).toBe(false);
    confirm.mockReturnValue(true);
    await act(async () => {
      fireEvent.click(screen.getByRole("button", { name: "Disconnect" }));
    });
    expect(sent.some(({ method, path }) => method === "DELETE" && path === "/apps/claude")).toBe(true);
    expect(await screen.findByRole("heading", { name: "My account" })).toBeVisible();
    expect(screen.queryByRole("button", { name: /Claude/ })).toBeNull();
  });

  it("shows how to connect one, and who can open it to the internet when it isn't", async () => {
    apps = { ...apps, reachable: false };
    const access = vi.fn();
    await show(access);
    fireEvent.click(screen.getByRole("button", { name: "Connect an app" }));
    const dialog = screen.getByRole("dialog");
    expect(within(dialog).getByLabelText("Your Uncloud’s address for apps")).toHaveValue("https://home.example.ts.net/mcp");
    expect(within(dialog).getByText(/Claude needs Access from anywhere, which is off/)).toBeVisible();
    fireEvent.click(within(dialog).getByRole("button", { name: "Turn it on" }));
    expect(access).toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole("radio", { name: "ChatGPT" }));
    expect(within(dialog).getByText(/Needs ChatGPT Business, Enterprise or Edu/)).toBeVisible();
    // An app at home can reach it as it is.
    fireEvent.click(within(dialog).getByRole("radio", { name: "Another app" }));
    expect(within(dialog).queryByText(/needs Access from anywhere/)).toBeNull();
  });

  it.each([
    ["apps are off here", { on: false }],
    ["they have no mail and nothing connected", { mail: false, apps: [] }],
  ])("is only the password when %s", async (_, change) => {
    apps = { ...apps, ...change };
    await show();
    expect(screen.getByRole("heading", { name: "Password" })).toBeVisible();
    expect(screen.queryByText("Connected apps")).toBeNull();
  });
});

describe("the administrator's switch", () => {
  it("is off until it's turned on, and says who uses it and no more", async () => {
    host = { on: false, reachable: false, people: ["Ada", "Bo"] };
    const access = vi.fn();
    await act(async () => {
      render(<HostApps onOpenAccess={access} onSignedOut={() => {}} />);
    });
    const turn = screen.getByRole("switch", { name: "Connecting apps" });
    expect(turn).toHaveAttribute("aria-checked", "false");
    expect(screen.getByText("No app can read anything here.")).toBeVisible();
    expect(screen.queryByText("Ada, Bo")).toBeNull();
    await act(async () => {
      fireEvent.click(turn);
    });
    expect(sent.at(-1)).toEqual({ method: "PUT", path: "/host/apps", body: { on: true } });
    expect(screen.getByText("Ada, Bo")).toBeVisible();
    fireEvent.click(screen.getByRole("button", { name: "Turn it on" }));
    expect(access).toHaveBeenCalled();
  });
});

describe("saying when", () => {
  const now = new Date(2026, 11, 18, 0, 30);
  it("goes by the calendar's days", () => {
    expect(dayOf(new Date(2026, 11, 18, 0, 5).toISOString(), now)).toBe("Today");
    expect(dayOf(new Date(2026, 11, 17, 23, 55).toISOString(), now)).toBe("Yesterday");
    expect(dayOf(new Date(2026, 11, 9, 12).toISOString(), now)).toBe("December 9");
    expect(dayOf(new Date(2025, 11, 9, 12).toISOString(), now)).toBe("December 9, 2025");
    expect(usedWords(null)).toBe("Not used yet");
  });
  it("quotes what was read, and not a search, which says its own", () => {
    expect(activityWords({ at: "", kind: "search", what: "all mail from Bo", detail: "" })).toBe("Searched all mail from Bo");
  });
});
