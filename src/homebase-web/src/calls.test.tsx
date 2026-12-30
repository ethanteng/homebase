import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { callPath, callRoute, CallsContext, sinceWords } from "./callApi";
import type { CallsPage, CallView } from "./callApi";
import CalendarEventForm from "./CalendarEventForm";
import { draftAt, draftBody, draftChanges, retryDraftChanges } from "./calendarDraft";
import CallPage, { across } from "./CallPage";
import CallsView from "./CallsView";
import HostCalls from "./HostCalls";

const LINK = "/call/AAAAAAAAAAAAAAAAAAAAAA";

/** What a connection to the video server would be, since there's none here. */
const video = vi.hoisted(() => ({ made: [] as { dropped: () => void; close: () => void; set: (state: object) => void; keys: string[]; pressed: string[]; sent: object[] }[], fails: 0, devices: async (): Promise<object[]> => [] }));
vi.mock("./callRoom", () => ({
  canEncrypt: () => true,
  canCapture: () => true,
  canShare: () => true,
  openDevices: () => video.devices(),
  CallRoomConnection: class {
    state = { people: [] as object[], connected: false, silent: false };
    listeners = new Set<() => void>();
    keys: string[] = [];
    pressed: string[] = [];
    closed = false;
    constructor(readonly dropped: () => void) {
      video.made.push(this as never);
    }
    async connect(_url: string, _pass: string, key: string) {
      if (video.fails-- > 0) throw new Error("no");
      this.keys.push(key);
      this.set({ connected: true, people: [{ id: "me", me: true, speaking: false, muted: false, camera: null, screen: null }] });
    }
    set(state: object) {
      this.state = { ...this.state, ...state };
      for (const listener of this.listeners) listener();
    }
    sent: object[] = [];
    send = async (tracks: object[], want: object) => void this.sent.push(...tracks, want);
    setMic = async (on: boolean) => void this.pressed.push(`mic ${on}`);
    setCamera = async (on: boolean) => void this.pressed.push(`camera ${on}`);
    setScreen = async (on: boolean) => void this.pressed.push(`screen ${on}`);
    playSound = async () => {};
    close = () => void (this.closed = true);
    subscribe = (listener: () => void) => {
      this.listeners.add(listener);
      return () => void this.listeners.delete(listener);
    };
    current = () => this.state;
  },
}));

type Answer = unknown | ((body: never) => unknown);
const asked: { method: string; path: string; body: unknown }[] = [];
let answers: Record<string, Answer> = {};
const forever = () => new Promise(() => {});

beforeEach(() => {
  video.made.length = 0;
  video.fails = 0;
  video.devices = async () => [];
  asked.length = 0;
  answers = {};
  vi.stubGlobal("ResizeObserver", class { observe() {} disconnect() {} });
  vi.stubGlobal("fetch", vi.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? "GET";
    const path = url.replace(/^\/api/, "").replace(/\?.*/, "");
    const body = init?.body ? JSON.parse(String(init.body)) : undefined;
    asked.push({ method, path, body });
    const answer = answers[`${method} ${path}`];
    const said = typeof answer === "function" ? await (answer as (body: unknown) => unknown)(body) : answer;
    if (said instanceof Response) return said;
    return new Response(JSON.stringify(said ?? {}), { status: answer === undefined ? 404 : 200, headers: { "Content-Type": "application/json" } });
  }));
  HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) { this.open = true; };
});
afterEach(() => vi.unstubAllGlobals());

const refused = (status: number, detail: string) => new Response(JSON.stringify({ detail }), { status });
const sent = (method: string, path: string) => asked.filter((each) => each.method === method && each.path === path).map((each) => each.body);

describe("a call's address", () => {
  it("is a link's or a conversation's, and nothing else is one", () => {
    expect(callRoute("/call/maya")).toEqual({ path: "maya" });
    expect(callRoute("/call/chat/0123456789abcdef0123456789abcdef/")).toEqual({ chat: "0123456789abcdef0123456789abcdef" });
    for (const other of ["/", "/call", "/call/", "/calls", "/call/a/b", "/call/chat/short"]) expect(callRoute(other)).toBeNull();
  });
  it("is opened here when it's this Uncloud's, and where it is when it's another's", () => {
    expect(callPath(`https://home.example${LINK}`, "https://home.example")).toBe(LINK);
    expect(callPath(`${window.location.origin}${LINK}`, null)).toBe(LINK);
    expect(callPath(`https://friends.example${LINK}`, "https://home.example")).toBeNull();
    expect(callPath("https://meet.google.com/abc", "https://meet.google.com")).toBeNull();
  });
  it("says how long it's been", () => {
    const now = Date.parse("2026-12-29T12:00:00Z");
    expect(sinceWords("2026-12-29T11:59:40Z", now)).toBe("just started");
    expect(sinceWords("2026-12-29T11:54:00Z", now)).toBe("6 min");
    expect(sinceWords("2026-12-29T10:55:00Z", now)).toBe("1 hr 5 min");
  });
});

it("gives everybody the most room there is", () => {
  expect([1, 2, 3, 4, 5, 9].map((count) => across(count, 1248, 640))).toEqual([1, 2, 2, 2, 3, 3]);
  expect([1, 2, 3, 4, 6].map((count) => across(count, 374, 640))).toEqual([1, 1, 1, 2, 2]);
});

describe("an event with a call", () => {
  const draft = { ...draftAt("2026-12-30", 600), title: "Sunday call" };
  it("asks the host for one, once, and keeps the one it has", () => {
    expect(draftBody("a", { ...draft, call: true })).toMatchObject({ call: true });
    expect(draftBody("a", { ...draft, call: true })).not.toHaveProperty("location");
    expect(draftBody("a", { ...draft, location: "Kitchen" })).toMatchObject({ location: "Kitchen" });
    const has = { ...draft, call: true, location: `https://home.example${LINK}` };
    expect(draftChanges({ ...has, title: "Later" }, has)).toEqual({ title: "Later" });
    expect(draftChanges({ ...draft, call: true }, { ...draft, location: "Kitchen" })).toEqual({ call: true });
    expect(draftChanges({ ...has, call: false, location: "" }, has)).toEqual({ location: "" });
    // Sent again after an answer that never came, it's the one it was given.
    const asking = { ...draft, call: true };
    expect(retryDraftChanges(asking, asking, has)).toEqual({});
    expect(retryDraftChanges({ ...asking, call: false, location: "Kitchen" }, asking, has)).toEqual({ location: "Kitchen" });
    expect(retryDraftChanges({ ...asking, call: false }, asking, has)).toEqual({ location: "" });
  });
  it("is a choice under Location while there are calls here, and isn't there otherwise", () => {
    const onDraft = vi.fn();
    const form = (at: string | null) => (
      <CallsContext value={at}>
        <CalendarEventForm event={null} creation={{ id: "a" }} draft={draft} onDraft={onDraft} onClose={() => {}} onSaved={() => {}} onSignedOut={() => {}} />
      </CallsContext>
    );
    const { rerender, unmount } = render(form("https://home.example"));
    fireEvent.change(screen.getByLabelText("Location"), { target: { value: "call" } });
    expect(onDraft).toHaveBeenLastCalledWith(expect.objectContaining({ call: true, location: "" }));
    rerender(form(null));
    unmount();
    render(form(null));
    expect(screen.getByLabelText("Location").tagName).toBe("INPUT");
  });
});

describe("Calls", () => {
  const page: CallsPage = {
    at: "https://home.example", reachable: true,
    now: [{ title: "#family", path: "/call/chat/0123456789abcdef0123456789abcdef", startedAt: new Date(Date.now() - 6 * 60_000).toISOString(), people: ["Sam", "Nana"] }],
    today: [{ id: "1", title: "Piano lesson", allDay: false, start: "2026-12-29T17:30:00Z", end: "2026-12-29T18:00:00Z", path: LINK, with: ["Leo"], on: 0 }],
    rooms: [
      { id: "own", name: null, own: true, ask: true, path: "/call/maya", link: "https://home.example/call/maya", on: 0, waiting: [] },
      { id: "book", name: "Book club", own: false, ask: true, path: "/call/book-club", link: "https://home.example/call/book-club", on: 0, waiting: ["Leo"] },
    ],
  };
  it("lists what's on, today's and rooms, each opening in a tab of its own", async () => {
    answers["GET /calls"] = page;
    render(<CallsView onSignedOut={() => {}} />);
    expect(await screen.findByText("Sam and Nana · 6 min")).toBeTruthy();
    expect(screen.getByRole("link", { name: "Join #family" })).toMatchObject({ target: "_blank" });
    expect(screen.getByText(/with Leo/)).toBeTruthy();
    expect(screen.getByRole("link", { name: "Open your room" }).getAttribute("href")).toBe("/call/maya");
    expect(screen.getByText("Leo is waiting")).toBeTruthy();
  });
  it("changes a room, and only offers to delete one that was added", async () => {
    answers["GET /calls"] = page;
    answers["PATCH /calls/rooms/book"] = { ...page.rooms[1], name: "Reading" };
    render(<CallsView onSignedOut={() => {}} />);
    fireEvent.click(await screen.findByRole("button", { name: "Book club settings" }));
    const sheet = within(document.querySelector("dialog")!);
    fireEvent.change(sheet.getByLabelText("Name"), { target: { value: "Reading" } });
    fireEvent.click(sheet.getByRole("switch", { hidden: true }));
    expect(sheet.getByText("Delete room")).toBeTruthy();
    fireEvent.click(sheet.getByText("Save"));
    await waitFor(() => expect(sent("PATCH", "/calls/rooms/book")).toEqual([{ name: "Reading", ask: false }]));
    await waitFor(() => expect(document.querySelector("dialog")).toBeNull());
    fireEvent.click(screen.getByRole("button", { name: "Your room settings" }));
    expect(within(document.querySelector("dialog")!).queryByText("Delete room")).toBeNull();
  });
  it("is turned on by an administrator", async () => {
    answers["GET /host/calls"] = { on: false, reachable: false };
    answers["PUT /host/calls"] = { on: true, reachable: false };
    const changed = vi.fn();
    render(<HostCalls onOpenAccess={() => {}} onChanged={changed} onSignedOut={() => {}} />);
    fireEvent.click(await screen.findByRole("switch"));
    await waitFor(() => expect(changed).toHaveBeenCalledWith(true));
    expect(screen.getByText(/Nobody outside your home can join/)).toBeTruthy();
  });
});

describe("a call's page", () => {
  const inside = { state: "in", ticket: "t", id: "me", url: "wss://x", pass: "p", key: "secret" };
  const on = (more: Partial<CallView> = {}): CallView => ({ state: "on", version: 1, people: [{ id: "me", name: "Maya", guest: false }], knocking: [], endsAt: null, ...more });
  /** One view, and then nothing until the test says. */
  const beats = (...views: (CallView | Response)[]) => {
    answers["POST /call/beat"] = () => views.shift() ?? forever();
  };

  it("has a guest say who they are and wait to be let in", async () => {
    answers["GET /call/at/maya"] = { title: "Maya’s room", name: null, guest: true, ask: true, link: "https://home.example/call/maya" };
    answers["POST /call/at/maya/join"] = { state: "early", ticket: "w1" };
    let letIn: (answer: unknown) => void = () => {};
    const waits = [{ state: "asking", ticket: "w2" }, new Promise((done) => (letIn = done))];
    answers["POST /call/at/maya/wait"] = () => waits.shift() ?? forever();
    beats(on());
    render(<CallPage route={{ path: "maya" }} />);
    fireEvent.change(await screen.findByLabelText("Your name"), { target: { value: "Leo" } });
    fireEvent.click(screen.getByText("Ask to join"));
    expect(await screen.findByText("Waiting to be let in")).toBeTruthy();
    await waitFor(() => expect(sent("POST", "/call/at/maya/wait")).toEqual([{ ticket: "w1" }, { ticket: "w2" }]));
    expect(sent("POST", "/call/at/maya/join")).toEqual([{ name: "Leo" }]);
    await act(async () => letIn(inside));
    expect(await screen.findByText("Leave")).toBeTruthy();
    await waitFor(() => expect(video.made.at(-1)?.keys).toEqual(["secret"]));
  });

  it("says why somebody who's been let in has to go on waiting", async () => {
    answers["GET /call/at/maya"] = { title: "Maya’s room", name: null, guest: true, ask: true, link: null };
    answers["POST /call/at/maya/join"] = { state: "asking", ticket: "w1" };
    answers["POST /call/at/maya/wait"] = () => refused(409, "This call is full. It takes 10 people.");
    render(<CallPage route={{ path: "maya" }} />);
    fireEvent.change(await screen.findByLabelText("Your name"), { target: { value: "Leo" } });
    fireEvent.click(screen.getByText("Ask to join"));
    expect(await screen.findByText("This call is full. It takes 10 people.")).toBeTruthy();
    expect(screen.getByText("Cancel")).toBeTruthy();
  });

  it("asks who's in, and lets whoever knocks in or turns them away", async () => {
    answers["GET /call/at/maya"] = { title: "Maya’s room", name: "Maya", guest: false, ask: false, link: "https://home.example/call/maya" };
    answers["POST /call/at/maya/join"] = inside;
    answers["POST /call/answer"] = {};
    answers["POST /call/leave"] = {};
    beats(on({ knocking: [{ id: "k", name: "Leo" }] }));
    render(<CallPage route={{ path: "maya" }} />);
    fireEvent.click(await screen.findByText("Join"));
    expect(await screen.findByText("Leo")).toBeTruthy();
    fireEvent.click(screen.getByText("Let in"));
    await waitFor(() => expect(sent("POST", "/call/answer")).toEqual([{ ticket: "t", id: "k", letIn: true }]));
    await waitFor(() => expect(screen.getByText("You")).toBeTruthy());
    fireEvent.click(screen.getByText("Mute"));
    expect(video.made.at(-1)!.pressed).toEqual(["mic false"]);
    fireEvent.click(screen.getByText("Leave"));
    expect(await screen.findByText("You left the call.")).toBeTruthy();
    expect(sent("POST", "/call/leave")).toEqual([{ ticket: "t" }]);
  });

  it("comes back in when the video server drops them, but not once they've been taken off", async () => {
    answers["GET /call/at/maya"] = { title: "Maya’s room", name: "Maya", guest: false, ask: false, link: null };
    answers["POST /call/at/maya/join"] = inside;
    answers["POST /call/again"] = { ...inside, pass: "p2" };
    let taken: (view: CallView) => void = () => {};
    const views: unknown[] = [on(), new Promise((done) => (taken = done))];
    answers["POST /call/beat"] = () => views.shift() ?? forever();
    render(<CallPage route={{ path: "maya" }} />);
    fireEvent.click(await screen.findByText("Join"));
    await waitFor(() => expect(video.made.at(-1)?.keys).toEqual(["secret"]));
    const before = video.made.length;
    act(() => video.made.at(-1)!.dropped());
    expect(await screen.findByText("Reconnecting…")).toBeTruthy();
    // Muted meanwhile is muted when they're back.
    fireEvent.click(screen.getByText("Mute"));
    expect(screen.getByText("Unmute")).toBeTruthy();
    expect(screen.getByText("Reconnecting…")).toBeTruthy();
    await waitFor(() => expect(video.made.length).toBe(before + 1), { timeout: 3000 });
    await waitFor(() => expect(video.made.at(-1)!.sent).toEqual([{ mic: false, camera: true }]));
    expect(video.made.at(-2)!.pressed).toEqual([]);
    expect(video.made.at(-1)!.pressed).not.toContain("mic true");
    await waitFor(() => expect(screen.queryByText("Reconnecting…")).toBeNull());
    await act(async () => taken({ ...on(), state: "removed" }));
    expect(await screen.findByText("You were taken off the call.")).toBeTruthy();
    expect(screen.queryByText("Join again")).toBeNull();
  });

  it("sends a camera the browser only allows once they're in, and closes one it allows after they've left", async () => {
    answers["GET /call/at/maya"] = { title: "Maya’s room", name: "Maya", guest: false, ask: false, link: null };
    answers["POST /call/at/maya/join"] = inside;
    answers["POST /call/leave"] = {};
    beats(on());
    let allow: (tracks: object[]) => void = () => {};
    video.devices = () => new Promise((done) => (allow = done));
    render(<CallPage route={{ path: "maya" }} />);
    fireEvent.click(await screen.findByText("Join"));
    await waitFor(() => expect(video.made.at(-1)?.keys).toEqual(["secret"]));
    expect(video.made.at(-1)!.sent).toEqual([]);
    const track = { kind: "video", stop: vi.fn(), attach: vi.fn(), detach: vi.fn() };
    await act(async () => allow([track]));
    await waitFor(() => expect(video.made.at(-1)!.sent[0]).toBe(track));
    expect(track.stop).not.toHaveBeenCalled();

    // Back at the door, in again, and away before answering this time.
    fireEvent.click(screen.getByText("Leave"));
    fireEvent.click(await screen.findByText("Join again"));
    fireEvent.click(await screen.findByText("Join"));
    fireEvent.click(await screen.findByText("Leave"));
    const late = { ...track, stop: vi.fn() };
    await act(async () => allow([late]));
    expect(late.stop).toHaveBeenCalled();
  });

  it("says why a link leads nowhere", async () => {
    answers["GET /call/at/old"] = () => refused(404, "This link doesn’t lead to a call any more.");
    render(<CallPage route={{ path: "old" }} />);
    expect(await screen.findByText("This link doesn’t lead to a call any more.")).toBeTruthy();
  });
});
