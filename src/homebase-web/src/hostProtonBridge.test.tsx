import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Mock } from "vitest";
import { act, fireEvent, render, screen } from "@testing-library/react";
import HostProtonBridge from "./HostProtonBridge";
import type { BridgeLook, BridgeState } from "./HostProtonBridge";

/**
 * Proton Mail Bridge in Settings, for whoever looks after Uncloud: found on its ports, its
 * certificate shown and trusted, and afterwards whether it's still answering as it was. What the
 * host finds on the Mac is stood in for; what the section makes of it is not.
 */

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const PRINT = "3FA29C410B7ED51866C29A04E17F53BB208D4AC6913E75F00C62B81D9E47A37D";
const OTHER = "AA".repeat(32);

const found = (port: number, certificate = PRINT) => ({ port, security: "starttls" as const, certificate, problem: null });
const nothing = (port: number) => ({ port, security: null, certificate: null, problem: `Nothing is answering on port ${port}.` });

function answering(imapPort = 1143, smtpPort = 1025, certificate = PRINT): BridgeLook {
  return { answered: true, imap: found(imapPort, certificate), smtp: found(smtpPort, certificate), certificates: [certificate], trusted: false };
}

function state(trusted: boolean, look: BridgeLook | null = null, ports = [1143, 1025]): BridgeState {
  return {
    trusted,
    imap: { host: "127.0.0.1", port: ports[0], security: "starttls" },
    smtp: { host: "127.0.0.1", port: ports[1], security: "starttls" },
    certificates: trusted ? [PRINT] : [],
    trustedAt: trusted ? "2026-12-05T10:00:00Z" : null,
    accounts: trusted ? 2 : 0,
    look,
  };
}

let bridge: BridgeState;
let looks: BridgeLook[];
let sent: { method: string; path: string; body?: unknown }[];
let scrolled: Mock<(options?: boolean | ScrollIntoViewOptions) => void>;

beforeEach(() => {
  // jsdom lays nothing out, so it has no way to bring something into view.
  scrolled = vi.fn<(options?: boolean | ScrollIntoViewOptions) => void>();
  Element.prototype.scrollIntoView = scrolled;
  bridge = state(false);
  looks = [];
  sent = [];
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^.*\/api/, "");
    const method = init?.method ?? "GET";
    const body = init?.body ? JSON.parse(String(init.body)) : undefined;
    if (method !== "GET") sent.push({ method, path, body });
    if (path === "/host/mail/bridge/look") return Promise.resolve(json(looks.shift()));
    if (path === "/host/mail/bridge" && method === "PUT") {
      bridge = { ...state(true, { ...answering(body.imapPort, body.smtpPort), trusted: true }, [body.imapPort, body.smtpPort]) };
      return Promise.resolve(json(bridge));
    }
    if (path === "/host/mail/bridge" && method === "DELETE") {
      bridge = { ...state(false), imap: bridge.imap, smtp: bridge.smtp };
      return Promise.resolve(json(bridge));
    }
    if (path === "/host/mail/bridge") return Promise.resolve(json(bridge));
    return Promise.resolve(json({ detail: "Not here." }, 404));
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function show(expanded = false) {
  await act(async () => {
    render(<HostProtonBridge expanded={expanded} />);
  });
}

async function press(name: string) {
  await act(async () => {
    fireEvent.click(screen.getByRole("button", { name }));
  });
}

describe("Proton Mail Bridge in Settings", () => {
  it("is set up by looking for Bridge, showing its certificate and trusting it", async () => {
    await show();
    expect(screen.getByText("Proton Mail")).toBeTruthy();
    expect(screen.getByText("Not set up")).toBeTruthy();

    await press("Set up");
    expect(screen.getByText(/On this Mac, install/)).toBeTruthy();
    expect(screen.getByRole("link", { name: "Proton Mail Bridge" })).toHaveAttribute("href", "https://proton.me/mail/bridge");
    expect(screen.getByText(/Turn on/).textContent).toContain("automatic login");

    looks = [answering()];
    await press("Connect to Bridge");
    expect(sent.at(-1)).toEqual({ method: "POST", path: "/host/mail/bridge/look", body: { imapPort: 1143, smtpPort: 1025 } });
    expect(screen.getByText("Found Bridge: incoming mail on port 1143, outgoing on 1025.")).toBeTruthy();
    expect(screen.getByText(PRINT.match(/.{2}/g)!.join(" "))).toBeTruthy();

    await press("Use this Bridge");
    expect(sent.at(-1)).toEqual({
      method: "PUT",
      path: "/host/mail/bridge",
      body: { imapPort: 1143, smtpPort: 1025, certificates: [PRINT] },
    });
    expect(screen.getByText("Connected to Proton Mail Bridge")).toBeTruthy();
    expect(screen.getByRole("status").textContent).toBe(
      "All 2 Proton accounts reach Bridge on ports 1143 and 1025 now.",
    );
    expect(screen.getByText(/2 Proton accounts go through it. People choose Proton Mail/)).toBeTruthy();
  });

  it("says when nothing answers, and looks again on the ports Bridge was set to", async () => {
    // Opened from Mail: open already, and brought into view.
    await show(true);
    expect(scrolled).toHaveBeenCalledWith({ block: "start" });
    looks = [{ answered: false, imap: nothing(1143), smtp: nothing(1025), certificates: [], trusted: false }];
    await press("Connect to Bridge");
    expect(screen.getByText(/Nothing responded on ports 1143 and 1025. Make sure Bridge is open/)).toBeTruthy();

    fireEvent.change(screen.getByLabelText("IMAP port"), { target: { value: "2143" } });
    fireEvent.change(screen.getByLabelText("SMTP port"), { target: { value: "2025" } });
    looks = [answering(2143, 2025)];
    await press("Look again");
    expect(sent.at(-1)?.body).toEqual({ imapPort: 2143, smtpPort: 2025 });
    expect(screen.getByText("Found Bridge: incoming mail on port 2143, outgoing on 2025.")).toBeTruthy();
  });

  it("says when Bridge isn't answering once it's set up", async () => {
    bridge = state(true, { answered: false, imap: nothing(1143), smtp: nothing(1025), certificates: [], trusted: false });
    await show();
    expect(screen.getByText("Proton mail isn’t syncing")).toBeTruthy();
    expect(screen.getByText(/Bridge isn’t running on this Mac, so Proton mail can’t arrive or be sent/)).toBeTruthy();
  });

  it("offers to trust a new certificate when Bridge has made one", async () => {
    bridge = state(true, answering(1143, 1025, OTHER));
    await show();
    expect(screen.getByText(/security certificate changed, so Uncloud paused Proton mail/)).toBeTruthy();
    expect(screen.getByText(OTHER.match(/.{2}/g)!.join(" "))).toBeTruthy();

    await press("I reinstalled it, reconnect");
    expect(sent.at(-1)).toEqual({
      method: "PUT",
      path: "/host/mail/bridge",
      body: { imapPort: 1143, smtpPort: 1025, certificates: [OTHER] },
    });
  });

  it("stops using Bridge only when that's confirmed", async () => {
    bridge = state(true, { ...answering(), trusted: true });
    await show();
    await press("Advanced");
    expect(screen.getByLabelText("IMAP port")).toHaveValue("1143");

    vi.spyOn(window, "confirm").mockReturnValueOnce(false);
    await press("Disconnect Bridge…");
    expect(sent).toEqual([]);

    vi.spyOn(window, "confirm").mockReturnValueOnce(true);
    await press("Disconnect Bridge…");
    expect(sent).toEqual([{ method: "DELETE", path: "/host/mail/bridge", body: undefined }]);
    expect(screen.getByText("Not set up")).toBeTruthy();
  });

  it("isn't there when the host can't say", async () => {
    vi.stubGlobal("fetch", () => Promise.resolve(json({ detail: "No." }, 500)));
    const { container } = render(<HostProtonBridge />);
    await act(async () => {});
    expect(container.innerHTML).toBe("");
  });
});
