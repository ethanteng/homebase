import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { ClawText, clawWords } from "./ClawText";
import { OpenClawWidget } from "./HomeOpenClaw";
import type { HomeFacts } from "./HomeWidgets";
import { doingWords, forgetClaw } from "./openClawApi";
import type { ClawLink, ClawMessage } from "./openClawApi";

/** The widget for somebody's OpenClaw (docs/openclaw.md), as a person and the host meet it. */

let link: ClawLink | null;
let messages: ClawMessage[];
let earlier: ClawMessage[];
let pending: ClawMessage[];
let sent: { method: string; path: string; body: unknown }[];
let refuse: ((method: string, path: string) => Response | null) | null;
/** Answers whoever's waiting for news. */
let news: ((changed: ClawMessage[], reset?: boolean) => void)[];
let codes: number;

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const said = (number: number, kind: ClawMessage["kind"], text: string, more: Partial<ClawMessage> = {}): ClawMessage => ({
  number, id: `m${number}`, kind, text, at: "2026-12-25T17:00:00Z", state: "done", folder: null, doing: null, ...more,
});

async function serve(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const path = String(input).replace(/^\/api\/home\/openclaw/, "");
  const method = init?.method ?? "GET";
  const body: unknown = typeof init?.body === "string" ? JSON.parse(init.body) : undefined;
  sent.push({ method, path, body });
  const other = refuse?.(method, path);
  if (other) return other;
  if (path === "/code") return json({ code: `K7PM-4XQ${++codes}`, expires: "2026-12-25T18:10:00Z", address: "https://home.example" });
  if (path.startsWith("/before")) return json({ messages: earlier });
  if (method === "POST" && path === "") {
    const { id, text } = body as { id: string; text: string };
    const message = said(100, "mine", text, { id, state: "waiting" });
    messages = [...messages, message];
    return json(message);
  }
  if (method === "DELETE") link = null;
  if (method !== "GET") return json({});
  if (!path.includes("since=")) return json({ cursor: "b.1", reset: true, link, messages, pending });
  return new Promise((resolve, reject) => {
    init?.signal?.addEventListener("abort", () => reject(new DOMException("", "AbortError")));
    news.push((changed, reset = false) => resolve(json({ cursor: "b.2", reset, link, messages: changed, pending: reset ? pending : undefined })));
  });
}

const tell = async (changed: ClawMessage[], reset?: boolean) => {
  await waitFor(() => expect(news.length).toBeGreaterThan(0));
  await act(async () => news.splice(0).forEach((each) => each(changed, reset)));
};
const signedOut = vi.fn();
const facts = { userId: "u", onSignedOut: signedOut } as unknown as HomeFacts;
const show = (size: "medium" | "large" = "large") =>
  render(<OpenClawWidget size={size} place={null} linc={null} facts={facts} onChoosePlace={() => {}} onChooseLinc={() => {}} />);
const field = () => screen.getByRole<HTMLTextAreaElement>("textbox", { name: "Message OpenClaw" });
const type = (text: string) => fireEvent.change(field(), { target: { value: text } });
const posts = () => sent.filter((each) => each.method === "POST" && each.path === "").map((each) => each.body as { id: string; text: string });

beforeEach(() => {
  vi.stubEnv("TZ", "America/Los_Angeles");
  vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-25T18:00:00Z") });
  forgetClaw();
  link = { name: "workshop", here: true, seenAt: "2026-12-25T17:59:00Z" };
  messages = [];
  earlier = [];
  pending = [];
  sent = [];
  refuse = null;
  news = [];
  codes = 0;
  signedOut.mockClear();
  vi.stubGlobal("fetch", serve);
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
  vi.useRealTimers();
});

describe("the conversation", () => {
  it("has what was said, and grows as more is", async () => {
    messages = [said(1, "mine", "How much space is left?"), said(2, "reply", "**212 GB** free.")];
    show();
    expect(await screen.findByText("212 GB")).toBeInTheDocument();
    await tell([said(3, "mine", "Thanks", { state: "working" })]);
    expect(screen.getByText("Working…")).toBeInTheDocument();
    await tell([said(4, "reply", "", { state: "writing", doing: "exec" })]);
    expect(screen.getByText("Running a command…")).toBeInTheDocument();
    await tell([said(4, "reply", "You're wel", { state: "writing" })]);
    expect(screen.getByText("You're wel")).toBeInTheDocument();
    expect(screen.queryByText("Working…")).toBeNull();
    await tell([said(3, "mine", "Thanks"), said(4, "reply", "You're welcome.")]);
    expect(screen.queryByText("You're wel")).toBeNull();
    // Once it's whole it's also said to a screen reader.
    expect(screen.getAllByText("You're welcome.")).toHaveLength(2);
  });

  it("starts over when the host has", async () => {
    messages = [said(1, "mine", "Before")];
    show();
    await screen.findByText("Before");
    await tell([said(5, "mine", "After")], true);
    expect(screen.getByText("After")).toBeInTheDocument();
    expect(screen.queryByText("Before")).toBeNull();
  });

  it("sends what's typed with Enter, and once however often it's tried", async () => {
    show();
    await waitFor(field);
    refuse = (method, path) => (method === "POST" && path === "" ? json({ detail: "Uncloud is busy." }, 503) : null);
    type("  Restart BOINC ");
    fireEvent.keyDown(field(), { key: "Enter", shiftKey: true });
    fireEvent.keyDown(field(), { key: "Enter", isComposing: true });
    expect(posts()).toHaveLength(0);
    fireEvent.keyDown(field(), { key: "Enter" });
    expect(await screen.findByRole("alert")).toHaveTextContent("Uncloud is busy.");
    // What they typed is still there to send again.
    expect(field()).toHaveValue("  Restart BOINC ");
    refuse = null;
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(field()).toHaveValue(""));
    expect(screen.getByText("Restart BOINC")).toBeInTheDocument();
    expect(posts()).toHaveLength(2);
    expect(posts()[0]).toEqual(posts()[1]);
    expect(posts()[0].id).toMatch(/^[0-9a-f]{32}$/);
    // The same words again are another message.
    type("Restart BOINC");
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(posts()).toHaveLength(3));
    expect(posts()[2].id).not.toBe(posts()[0].id);
  });

  it("can be stopped while it's working, unless there's something typed to send", async () => {
    messages = [said(1, "mine", "Count to a million", { state: "working" })];
    show();
    const stop = await screen.findByRole("button", { name: "Stop" });
    type("Never mind");
    expect(screen.queryByRole("button", { name: "Stop" })).toBeNull();
    type("");
    expect(stop).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Stop" }));
    await waitFor(() => expect(sent.at(-1)).toMatchObject({ method: "POST", path: "/m1/stop" }));
    await tell([said(1, "mine", "Count to a million", { state: "stopped" })]);
    expect(screen.getByText("Stopped")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Send" })).toBeInTheDocument();
  });

  it("says when it isn't connected, and what's waiting for it", async () => {
    link = { name: "workshop", here: false, seenAt: "2026-12-25T16:14:00Z" };
    messages = [said(1, "mine", "Are you there?", { state: "waiting" }), said(2, "mine", "Hello?", { state: "unsent" })];
    show();
    expect((await screen.findByText("Not connected")).textContent).toMatch(/^Not connected since 8:14\sAM$/);
    expect(screen.getByText("Sends when it’s back")).toBeInTheDocument();
    expect(screen.getByText("Not sent")).toBeInTheDocument();
    expect(screen.queryByText("Working…")).toBeNull();
  });

  it("retracts a specific queued message while OpenClaw is offline", async () => {
    link = { name: "workshop", here: false, seenAt: "2026-12-25T16:14:00Z" };
    messages = [said(1, "mine", "First request", { state: "waiting" }), said(2, "mine", "Second request", { state: "waiting" })];
    show("medium");
    fireEvent.click(await screen.findByRole("button", { name: "View queue" }));
    const side = within(screen.getByRole("dialog", { name: "OpenClaw" }));
    fireEvent.change(side.getByRole("textbox"), { target: { value: "Keep this draft" } });
    fireEvent.click(side.getAllByRole("button", { name: "Cancel message" })[1]);
    await waitFor(() => expect(sent.at(-1)).toMatchObject({ method: "POST", path: "/m2/stop" }));
    await tell([said(2, "mine", "Second request", { state: "stopped" })]);
    expect(side.getByText("Stopped")).toBeInTheDocument();
    expect(side.getByRole("textbox")).toHaveValue("Keep this draft");
    expect(side.getAllByRole("button", { name: "Cancel message" })).toHaveLength(1);
  });

  it("offers to cancel what's behind another message, but not the one it's about to answer", async () => {
    show();
    await screen.findByRole("textbox", { name: "Message OpenClaw" });
    await tell([said(1, "mine", "First request", { state: "waiting" })]);
    expect(screen.getByText("First request")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Cancel message" })).toBeNull();
    expect(screen.getByRole("button", { name: "Stop" })).toBeInTheDocument();
    await tell([said(1, "mine", "First request", { state: "working" }), said(2, "mine", "Second request", { state: "waiting" })]);
    fireEvent.click(screen.getByRole("button", { name: "Cancel message" }));
    await waitFor(() => expect(sent.at(-1)).toMatchObject({ method: "POST", path: "/m2/stop" }));
  });

  it("distinguishes an unconfirmed outcome from an approval that the gateway confirmed", async () => {
    const approval = said(1, "ask", "ls", { state: "allowing" });
    messages = [approval];
    show();
    expect(await screen.findByRole("group", { name: "Confirming approval…" })).toBeInTheDocument();
    await tell([{ ...approval, state: "unconfirmed" }]);
    expect(screen.getByRole("group", { name: "Outcome unconfirmed" })).toBeInTheDocument();
    await tell([{ ...approval, state: "allowed" }]);
    expect(screen.getByRole("group", { name: "Allowed" })).toBeInTheDocument();
  });

  it("asks before a command is run, with all of the command", async () => {
    messages = [said(1, "mine", "Restart it", { state: "working" }), said(2, "ask", "sudo systemctl restart boinc", { state: "waiting", folder: "/home/me", id: "a:1" })];
    show();
    const ask = within(await screen.findByRole("group", { name: "Run this on workshop?" }));
    expect(ask.getByText("sudo systemctl restart boinc")).toBeInTheDocument();
    expect(ask.getByText("in /home/me")).toBeInTheDocument();
    fireEvent.click(ask.getByRole("button", { name: "Don’t allow" }));
    await waitFor(() => expect(sent.at(-1)).toMatchObject({ path: "/a%3A1/decide", body: { allow: false } }));
    await tell([said(2, "ask", "sudo systemctl restart boinc", { state: "denied", id: "a:1" })]);
    const answered = within(screen.getByRole("group", { name: "Not allowed" }));
    expect(answered.getByText("sudo systemctl restart boinc")).toBeInTheDocument();
    expect(answered.queryByRole("button")).toBeNull();
  });

  it("keeps a question that's waiting at the end, with nothing to stop until it's answered", async () => {
    messages = [said(1, "mine", "Tidy up", { state: "working" }), said(2, "ask", "rm old.log", { state: "waiting" }), said(3, "reply", "I need a hand with this.")];
    show();
    const ask = await screen.findByRole("group", { name: "Run this on workshop?" });
    expect(screen.getByText("I need a hand with this.").compareDocumentPosition(ask) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(screen.queryByText("Working…")).toBeNull();
    expect(screen.queryByRole("button", { name: "Stop" })).toBeNull();
  });

  it("is asked for once however many show it, and not while the page is hidden", async () => {
    show();
    show("medium");
    await waitFor(() => expect(news).toHaveLength(1));
    expect(sent).toHaveLength(2);
    const hidden = vi.spyOn(document, "hidden", "get").mockReturnValue(true);
    fireEvent(document, new Event("visibilitychange"));
    await act(async () => {});
    expect(sent).toHaveLength(2);
    hidden.mockRestore();
    fireEvent(document, new Event("visibilitychange"));
    await waitFor(() => expect(sent).toHaveLength(3));
    expect(sent[2].path).toContain("since=b.1");
  });

  it("says so when it can't be read, and signs out when they are", async () => {
    refuse = () => json({ detail: "No" }, 500);
    const first = show();
    expect(await screen.findByText("Couldn’t be read just now.")).toBeInTheDocument();
    first.unmount();
    refuse = () => json({ detail: "Sign in" }, 401);
    show();
    await waitFor(() => expect(signedOut).toHaveBeenCalled());
  });
});

describe("the shorter card", () => {
  it("has the last thing said, without its formatting", async () => {
    messages = [said(1, "reply", "Earlier"), said(2, "reply", "Yes:\n\n- `boinc` is **running**\n- 12 tasks")];
    show("medium");
    expect(await screen.findByText("Yes: boinc is running 12 tasks")).toBeInTheDocument();
    expect(screen.queryByText("Earlier")).toBeNull();
  });

  it("sends them to all of it when there's a command to look at", async () => {
    messages = [said(1, "ask", "rm -rf build", { state: "waiting" })];
    show("medium");
    fireEvent.click(await screen.findByRole("button", { name: "Look at it" }));
    expect(within(screen.getByRole("dialog", { name: "OpenClaw" })).getByText("rm -rf build")).toBeInTheDocument();
  });
});

describe("at the side", () => {
  it("keeps older approvals and Stop on reset and pages from the oldest regular history row", async () => {
    const working = said(1, "mine", "A long request", { state: "working" });
    const question = said(3, "ask", "ls", { state: "waiting" });
    const page = Array.from({ length: 40 }, (_, each) => said(each + 11, "reply", `Said ${each + 11}`));
    earlier = [working, said(2, "reply", "Between requests"), question];
    show("medium");
    await waitFor(field);

    pending = [working, question];
    await tell(page, true);
    fireEvent.click(screen.getByRole("button", { name: "Look at it" }));
    const side = within(screen.getByRole("dialog", { name: "OpenClaw" }));
    expect(side.getByRole("button", { name: "Allow once" })).toBeInTheDocument();

    await tell([{ ...question, state: "denied" }]);
    fireEvent.click(side.getByRole("button", { name: "Earlier messages" }));
    expect(await side.findByText("Between requests")).toBeInTheDocument();
    expect(sent.at(-1)?.path).toBe("/before?number=11");
    expect(side.getAllByText("A long request")).toHaveLength(1);
    expect(side.getByRole("group", { name: "Not allowed" })).toBeInTheDocument();
    fireEvent.click(side.getByRole("button", { name: "Stop" }));
    await waitFor(() => expect(sent.at(-1)).toMatchObject({ method: "POST", path: "/m1/stop" }));
  });

  it("has the days, and what was said before", async () => {
    messages = Array.from({ length: 40 }, (_, each) => said(each + 11, "mine", `Said ${each + 11}`, { at: each < 20 ? "2026-12-24T18:00:00Z" : "2026-12-25T17:00:00Z" }));
    earlier = [said(10, "mine", "Long ago", { at: "2026-12-01T18:00:00Z" })];
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Open OpenClaw at the side" }));
    const side = within(screen.getByRole("dialog", { name: "OpenClaw" }));
    expect(side.getByText("Yesterday")).toBeInTheDocument();
    expect(side.getByText("Today")).toBeInTheDocument();
    fireEvent.click(side.getByRole("button", { name: "Earlier messages" }));
    expect(await side.findByText("Long ago")).toBeInTheDocument();
    expect(sent.at(-1)?.path).toBe("/before?number=11");
    expect(side.queryByRole("button", { name: "Earlier messages" })).toBeNull();
  });

  it("disconnects once that's been confirmed", async () => {
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Open OpenClaw at the side" }));
    fireEvent.click(screen.getByRole("button", { name: "More" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Disconnect" }));
    expect(screen.getByText("Disconnect workshop?")).toBeInTheDocument();
    expect(sent.some((each) => each.method === "DELETE")).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: "Disconnect" }));
    expect(await screen.findByRole("button", { name: "Connect" })).toBeInTheDocument();
    expect(screen.queryByRole("dialog")).toBeNull();
  });
});

describe("connecting", () => {
  it("has what to run, and closes once it's connected", async () => {
    link = null;
    const written = vi.fn().mockResolvedValue(undefined);
    vi.stubGlobal("navigator", Object.assign(Object.create(navigator) as Navigator, {}));
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText: written } });
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Connect" }));
    const sheet = within(screen.getByRole("dialog", { name: "Connect OpenClaw" }));
    await waitFor(() => expect(sheet.getByRole("button", { name: "Copy" })).toBeEnabled());
    fireEvent.click(sheet.getByRole("button", { name: "Copy" }));
    expect(await sheet.findByRole("button", { name: "Copied" })).toBeInTheDocument();
    const commands = written.mock.calls[0][0] as string;
    expect(commands).toContain("curl -fsS --proto '=https' -o uncloud.tgz 'https://home.example/openclaw/uncloud.tgz' &&\n");
    expect(commands).toContain("openclaw plugins install --force ./uncloud.tgz &&\n");
    expect(commands).toContain("--url 'https://home.example' --code 'K7PM-4XQ1'\n");
    link = { name: "workshop", here: true, seenAt: "2026-12-25T18:00:00Z" };
    await tell([]);
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(field()).toBeInTheDocument();
  });

  it("does not show installation commands for an HTTP address from an older host", async () => {
    link = null;
    refuse = (_, path) => path === "/code" ? json({ code: "ABCD-EFGH", address: "http://home.local" }) : null;
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Connect" }));
    expect(await screen.findByText("Open your Uncloud over HTTPS to connect OpenClaw.")).toBeInTheDocument();
    expect(screen.queryByText(/ABCD-EFGH|plugins install/)).toBeNull();
  });

  it("offers another code when one can't be had", async () => {
    link = null;
    refuse = (_, path) => (path === "/code" ? json({ detail: "Turn on access from anywhere first." }, 409) : null);
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Connect" }));
    expect(await screen.findByText("Turn on access from anywhere first.")).toBeInTheDocument();
    refuse = null;
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByText(/K7PM-4XQ1/)).toBeInTheDocument();
  });
});

describe("what it writes", () => {
  it("is shown as it's meant, and never as HTML or a picture that's fetched", () => {
    const { container } = render(<ClawText text={[
      "# Tasks", "Uses `a < b` & <img src=x onerror=alert(1)> and ![chart](https://evil.example/x.png)",
      "1. one\n2. two", "- [x] done\n- [ ] not", "```sh\nls <dir>\n```", "| a | b |\n|---|---|\n| 1 | 2 |",
      "[good](https://good.example) [bad](javascript:alert(1))", "<script>alert(1)</script>",
    ].join("\n\n")} />);
    expect(container.querySelector("img, script")).toBeNull();
    expect(screen.getByText("a < b").tagName).toBe("CODE");
    expect(screen.getByText("ls <dir>").tagName).toBe("CODE");
    expect(screen.getByRole("table")).toBeInTheDocument();
    expect(container.querySelectorAll("ol li")).toHaveLength(2);
    expect(container.textContent).toContain("☑ done");
    expect(container.textContent).toContain("☐ not");
    expect(screen.getByRole("link", { name: "good" })).toHaveAttribute("href", "https://good.example");
    expect(screen.getByRole("link", { name: "chart" })).toHaveAttribute("href", "https://evil.example/x.png");
    expect(screen.queryByRole("link", { name: "bad" })).toBeNull();
    expect(container.textContent).toContain("<script>alert(1)</script>");
  });

  it("is said in a line, and so is what it's doing", () => {
    expect(clawWords("# Hi\n\nTom & **Ann**\n\n```\nls\n```")).toBe("Hi Tom & Ann ls");
    expect(doingWords("web_search")).toBe("Looking on the web…");
    expect(doingWords("mystery")).toBe("Working…");
    expect(doingWords(null)).toBe("Working…");
  });
});
