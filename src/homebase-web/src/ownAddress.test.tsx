import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen } from "@testing-library/react";
import { RemoteAccessSetting } from "./HostSetup";
import type { OwnAddressState } from "./api";
import { goTo } from "./goTo";

vi.mock("./goTo", () => ({ goTo: vi.fn() }));

/** An address of the household's own, in Settings → Access from anywhere (docs/own-address.md). */

const HOME = "https://home.tail9f3a.ts.net";
const NAME = "cloud.smithfamily.com";

const none: OwnAddressState = { offered: true, name: null, status: null, opened: false, domain: null, record: null };
const waiting: OwnAddressState = {
  offered: true,
  name: NAME,
  status: "missing",
  opened: false,
  domain: "smithfamily.com",
  record: { type: "CNAME", name: "cloud", value: "home.tail9f3a.go.uncloud.life" },
};

let own: OwnAddressState | null;
let refusal: string | null;
let status: string;
let asked: string[];
let lost: boolean;
let ownRead: Promise<Response> | undefined;

const json = (body: unknown, code = 200) =>
  new Response(JSON.stringify(body), { status: code, headers: { "Content-Type": "application/json" } });

beforeEach(() => {
  vi.useFakeTimers();
  own = none;
  refusal = null;
  status = "on";
  asked = [];
  lost = false;
  vi.mocked(goTo).mockClear();
  ownRead = undefined;
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^.*\/api/, "");
    const method = init?.method ?? "GET";
    if (path === "/remote-access")
      return Promise.resolve(
        json({ provider: "builtin", hostname: "home.tail9f3a.ts.net", url: HOME, status, detail: null, signInUrl: null, publicUrl: HOME, canChange: true }),
      );
    if (method !== "GET") asked.push(`${method} ${path} ${typeof init?.body === "string" ? init.body : ""}`.trim());
    if (method === "GET" && path === "/own-address" && ownRead) return ownRead;
    if (!own) return Promise.resolve(json({ detail: "Not here." }, 404));
    if (method === "PUT") {
      if (refusal) return Promise.resolve(json({ detail: refusal }, 400));
      own = { ...waiting, status: "checking" };
    }
    if (method === "DELETE") {
      if (refusal) return Promise.resolve(json({ detail: refusal }, 409));
      own = none;
      if (lost) return Promise.reject(new TypeError("Failed to fetch"));
    }
    return Promise.resolve(json(own));
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const pass = (ms = 0) => act(async () => void (await vi.advanceTimersByTimeAsync(ms)));
async function show() {
  render(<RemoteAccessSetting />);
  await pass();
  await pass();
}
const press = async (name: string) => {
  fireEvent.click(screen.getByRole("button", { name }));
  await pass();
};

describe("an address of their own", () => {
  it("is chosen, and then shows the record to add", async () => {
    await show();
    const input = screen.getByLabelText("Your own address");
    expect(screen.getByRole("button", { name: "Continue" })).toBeDisabled();
    fireEvent.change(input, { target: { value: NAME } });
    await press("Continue");
    expect(asked).toEqual([`PUT /own-address {"name":"${NAME}"}`]);
    expect(screen.getByText("CNAME")).toBeInTheDocument();
    expect(screen.getByText("cloud")).toBeInTheDocument();
    expect(screen.getByText("home.tail9f3a.go.uncloud.life")).toBeInTheDocument();
    expect(screen.getByText("smithfamily.com")).toBeInTheDocument();
    expect(screen.getByText(/Waiting for the record/)).toBeInTheDocument();
    // The address there is goes on being the one to use.
    expect(screen.getByRole("link", { name: HOME })).toBeInTheDocument();
  });

  it("says why one can’t be used, and keeps what was typed", async () => {
    refusal = "Put a word in front, such as cloud.smithfamily.com.";
    await show();
    fireEvent.change(screen.getByLabelText("Your own address"), { target: { value: "smithfamily.com" } });
    await press("Continue");
    expect(screen.getByRole("alert")).toHaveTextContent(refusal);
    expect(screen.getByLabelText("Your own address")).toHaveValue("smithfamily.com");
  });

  it("keeps a saved address when an earlier poll finishes late", async () => {
    await show();
    let respond!: (value: Response) => void;
    ownRead = new Promise<Response>((resolve) => { respond = resolve; });
    await pass(4000);

    fireEvent.change(screen.getByLabelText("Your own address"), { target: { value: NAME } });
    await press("Continue");
    await act(async () => respond(json(none)));

    expect(screen.getByText("CNAME")).toBeInTheDocument();
    expect(screen.queryByLabelText("Your own address")).not.toBeInTheDocument();
  });

  it("looks again when asked, and goes back to choosing", async () => {
    own = waiting;
    await show();
    await press("Check now");
    await pass(2500);
    expect(asked).toEqual(["POST /own-address/check"]);
    expect(screen.getByText(/Not there yet/)).toBeInTheDocument();
    await press("Back");
    expect(asked.at(-1)).toBe("DELETE /own-address");
    expect(screen.getByLabelText("Your own address")).toHaveValue(NAME);
  });

  it("says another record is in the way", async () => {
    own = { ...waiting, status: "different" };
    await show();
    expect(screen.getByText(/another record with this name/)).toBeInTheDocument();
  });

  it("turns on by itself, and the other address stays beside it", async () => {
    own = { ...waiting, status: "starting" };
    await show();
    expect(screen.getByText(`Turning on ${NAME}`)).toBeInTheDocument();
    own = { ...waiting, status: "on", opened: true };
    await pass(4000);
    expect(screen.getByRole("link", { name: `https://${NAME}` })).toBeInTheDocument();
    expect(screen.getByText("Old address")).toBeInTheDocument();
    expect(screen.getByText(HOME)).toBeInTheDocument();
  });

  it("is only removed once somebody is sure", async () => {
    own = { ...waiting, status: "on", opened: true };
    const sure = vi.spyOn(window, "confirm").mockReturnValue(false);
    await show();
    await press("Remove");
    expect(asked).toEqual([]);
    sure.mockReturnValue(true);
    await press("Remove");
    expect(asked).toEqual(["DELETE /own-address"]);
    expect(screen.getByLabelText("Your own address")).toBeInTheDocument();
    expect(screen.queryByText("Old address")).not.toBeInTheDocument();
  });

  it.each([
    ["once it’s done", false],
    ["when its answer went with the address", true],
  ])("goes to the other address %s, for somebody here by this one", async (_, gone) => {
    lost = gone;
    own = { ...waiting, name: window.location.hostname, status: "on", opened: true };
    vi.spyOn(window, "confirm").mockReturnValue(true);
    await show();
    await press("Remove");
    expect(goTo).toHaveBeenCalledExactlyOnceWith(`${HOME}/?settings`);
  });

  it("stays, and says why, when it couldn’t be removed", async () => {
    refusal = "Not just now.";
    own = { ...waiting, name: window.location.hostname, status: "on", opened: true };
    vi.spyOn(window, "confirm").mockReturnValue(true);
    await show();
    await press("Remove");
    expect(goTo).not.toHaveBeenCalled();
    expect(screen.getByText(refusal)).toBeInTheDocument();
  });

  it("says when one that worked has stopped, and shows its record", async () => {
    own = { ...waiting, opened: true };
    await show();
    expect(screen.getByText(`${NAME} stopped working`)).toBeInTheDocument();
    expect(screen.queryByText("CNAME")).not.toBeInTheDocument();
    await press("Show the record");
    expect(screen.getByText("CNAME")).toBeInTheDocument();
  });

  it("isn’t its record’s fault when it only can’t be reached", async () => {
    own = { ...waiting, status: "unreachable", opened: true };
    await show();
    expect(screen.getByText(`${NAME} isn’t opening right now`)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Show the record" })).not.toBeInTheDocument();
  });

  it.each([
    ["where it isn’t offered", () => void (own = { ...none, offered: false })],
    ["on an older host", () => void (own = null)],
    ["while Access from anywhere is off", () => void (status = "off")],
  ])("isn’t there %s", async (_, so) => {
    so();
    await show();
    expect(screen.getByText("Access from anywhere")).toBeInTheDocument();
    expect(screen.queryByLabelText("Your own address")).not.toBeInTheDocument();
  });
});
