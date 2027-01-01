import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen } from "@testing-library/react";
import { AddressNotice } from "./AddressNotice";

/**
 * Telling whoever looks after this Uncloud that its address has stopped, or is about to, because Tailscale wants the host
 * approved again. What the host answers is stood in for; what's made of it is not.
 */

const DAY = 24 * 60 * 60 * 1000;
const on = {
  provider: "builtin",
  hostname: "home.tail9f3a.ts.net",
  url: "https://home.tail9f3a.ts.net",
  status: "on",
  detail: null,
  signInUrl: null,
  publicUrl: "https://home.tail9f3a.ts.net",
  canChange: true,
};
const stopped = { ...on, hostname: null, url: null, status: "needs_sign_in", signInUrl: "https://login.tailscale.com/a/example" };

let answer: unknown;

function response(state: unknown) {
  return new Response(JSON.stringify(state), { headers: { "Content-Type": "application/json" } });
}

beforeEach(() => {
  vi.stubGlobal("fetch", () => Promise.resolve(response(answer)));
});
afterEach(() => vi.unstubAllGlobals());

async function show(state: unknown, inAccessSettings = false) {
  answer = state;
  await act(async () => {
    render(<AddressNotice inAccessSettings={inAccessSettings} onSignedOut={() => {}} />);
  });
}

describe("the notice about this Uncloud’s address", () => {
  it("links to the approval once the address has stopped", async () => {
    await show(stopped);
    expect(screen.getByRole("alert").textContent).toContain("Your Uncloud address needs approval.");
    expect(screen.getByRole("link", { name: "Approve in Tailscale" }).getAttribute("href")).toBe(stopped.signInUrl);
  });

  it("only hides the approval link on the Settings section that has its own link", async () => {
    answer = stopped;
    const onSignedOut = vi.fn();
    const notice = render(<AddressNotice inAccessSettings={false} onSignedOut={onSignedOut} />);
    expect(await screen.findByRole("link", { name: "Approve in Tailscale" })).toBeTruthy();
    notice.rerender(<AddressNotice inAccessSettings onSignedOut={onSignedOut} />);
    expect(screen.queryByRole("alert")).toBeNull();
    notice.rerender(<AddressNotice inAccessSettings={false} onSignedOut={onSignedOut} />);
    expect(screen.getByRole("link", { name: "Approve in Tailscale" })).toBeTruthy();
  });

  it("says the day it stops two weeks ahead, in Settings too", async () => {
    const until = new Date(Date.now() + 13 * DAY);
    await show({ ...on, approvedUntil: until.toISOString() }, true);
    expect(screen.getByRole("alert").textContent).toContain(
      `stops working on ${until.toLocaleDateString("en-US", { month: "long", day: "numeric" })}.`,
    );
    expect(screen.getByRole("link", { name: "Open Tailscale" }).getAttribute("href")).toBe(
      "https://login.tailscale.com/admin/machines",
    );
  });

  it.each([
    ["it’s months away", { ...on, approvedUntil: new Date(Date.now() + 170 * DAY).toISOString() }],
    ["the reported date has passed", { ...on, approvedUntil: new Date(Date.now() - DAY).toISOString() }],
    ["the reported date is invalid", { ...on, approvedUntil: "never" }],
    ["key expiry is off", { ...on, approvedUntil: null }],
    ["the host is too old to say", on],
    ["Access from anywhere is off", { ...on, status: "off", url: null, hostname: null }],
  ])("says nothing when %s", async (_, state) => {
    await show(state);
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("goes once it’s put right, on coming back to the page", async () => {
    await show(stopped);
    expect(screen.getByRole("alert")).toBeTruthy();
    answer = { ...on, approvedUntil: null };
    await act(async () => {
      fireEvent(document, new Event("visibilitychange"));
    });
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("ignores an older approval response that arrives after recovery", async () => {
    let finishOlderRead!: (value: Response) => void;
    const olderRead = new Promise<Response>((resolve) => { finishOlderRead = resolve; });
    const fetch = vi.fn()
      .mockReturnValueOnce(olderRead)
      .mockResolvedValueOnce(response(on));
    vi.stubGlobal("fetch", fetch);
    await show(stopped);

    await act(async () => {
      fireEvent(document, new Event("visibilitychange"));
    });
    expect(fetch.mock.calls[0][1].signal.aborted).toBe(true);
    await act(async () => finishOlderRead(response(stopped)));
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("clears an approval link when the latest status can’t be read", async () => {
    await show(stopped);
    expect(screen.getByRole("alert")).toBeTruthy();
    vi.stubGlobal("fetch", () => Promise.reject(new Error("No response")));
    await act(async () => {
      fireEvent(document, new Event("visibilitychange"));
    });
    expect(screen.queryByRole("alert")).toBeNull();
  });
});
