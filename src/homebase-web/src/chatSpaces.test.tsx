import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import Chat from "./Chat";
import ChatGuestPage, { navigation } from "./ChatGuestPage";
import { guestRoute } from "./chatGuestRoute";
import { needsAttention, peopleIn, spaceSlug } from "./chatApi";
import type { ChatConversation, ChatOverview, ChatPerson, ChatSpace, ChatSpaceDoor } from "./chatApi";

/**
 * Spaces in the web app (docs/chat.md, Spaces): a tab each in Chat, making one, letting people in, and the page at its
 * address. What the server answers is stood in for; what the pages do with it is not.
 */

const ME = "a".repeat(32);
const JUNE = "b".repeat(32);
const GENERAL = "1".repeat(32);
const WELCOME = "2".repeat(32);
const SEEDS = "3".repeat(32);
const HOUSE = "4".repeat(32);
const SPACE = "5".repeat(32);

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const person = (id: string, name: string, guest = false): ChatPerson => ({ id, name, guest, active: true });

function channel(id: string, name: string, fields: Partial<ChatConversation> = {}): ChatConversation {
  return {
    id,
    kind: "channel",
    name,
    topic: null,
    private: false,
    everyone: false,
    archived: false,
    joined: true,
    people: [ME],
    readTo: 0,
    unread: 0,
    mentions: 0,
    lastMessage: 0,
    lastMessageAt: null,
    closed: false,
    canArchive: false,
    canDelete: false,
    tags: [],
    ...fields,
  };
}

const garden = (fields: Partial<ChatSpace> = {}): ChatSpace => ({
  id: SPACE,
  name: "Garden club",
  slug: "garden-club",
  about: "Seeds and plants.",
  joining: "ask",
  question: "What do you grow?",
  start: WELCOME,
  requests: 0,
  threads: 0,
  ...fields,
});

let overview: ChatOverview;
let door: ChatSpaceDoor;
let answer: (path: string, method: string, body: unknown) => Response | undefined;
let sent: { method: string; path: string; body?: unknown }[];

beforeEach(() => {
  window.localStorage.clear();
  window.sessionStorage.clear();
  sent = [];
  answer = () => undefined;
  navigation.replace = vi.fn();
  vi.spyOn(window, "confirm").mockReturnValue(true);
  overview = {
    cursor: 1,
    me: person(ME, "Sam"),
    people: [person(ME, "Sam"), person(JUNE, "June", true)],
    conversations: [
      channel(GENERAL, "general", { everyone: true }),
      channel(HOUSE, "house"),
      channel(SEEDS, "seeds", { space: SPACE, mentions: 2 }),
      channel(WELCOME, "welcome", { space: SPACE, people: [ME, JUNE] }),
    ],
    channels: [],
    threads: 0,
    gifs: { on: false, key: null },
    spaces: [garden({ requests: 1 })],
    admin: true,
  } as unknown as ChatOverview;
  door = {
    space: {
      id: SPACE,
      name: "Garden club",
      slug: "garden-club",
      about: "Seeds and plants.",
      joining: "ask",
      question: "What do you grow?",
      people: 12,
      channels: ["welcome", "seeds"],
    },
    account: null,
    guest: null,
    standing: null,
    start: null,
    link: null,
    reachable: true,
  };
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^.*\/api/, "");
    const method = init?.method ?? "GET";
    const body = typeof init?.body === "string" ? JSON.parse(init.body) : undefined;
    if (method !== "GET") sent.push({ method, path, body });
    const given = answer(path, method, body);
    if (given) return Promise.resolve(given);
    if (path.startsWith("/chat/changes")) return new Promise<Response>(() => {});
    if (/\/messages/.test(path)) return Promise.resolve(json({ messages: [], people: {}, more: false, readTo: 0 }));
    if (path === "/chat" || path === "/chat/") return Promise.resolve(json(overview));
    if (path === "/chat/spaces" && method === "GET")
      return Promise.resolve(json({ at: "https://home.example/c/", on: true, reachable: true }));
    // By its id, a space answers only somebody in it or waiting.
    if (method === "GET" && (path === "/chat/space/garden-club" || (path === `/chat/space/${SPACE}` && door.standing !== null)))
      return Promise.resolve(json(door));
    return Promise.resolve(json({ detail: "Not here." }, 404));
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

const chat = (guest = false) =>
  render(<Chat guest={guest} opening={null} onSignedOut={vi.fn()} onAttention={vi.fn()} />);
const list = () => within(screen.getByRole("navigation", { name: "Conversations" }));
const tabs = () => within(screen.getByRole("navigation", { name: "Spaces" }));

describe("Spaces in Chat", () => {
  it("gives a space a tab, with its channels there and nowhere else, the one people start in first", async () => {
    chat();
    expect(await screen.findByRole("button", { name: "Home" })).toHaveAttribute("aria-current", "true");
    expect(list().getByRole("button", { name: /general/ })).toBeInTheDocument();
    expect(list().queryByRole("button", { name: /welcome/ })).toBeNull();

    // Two mentions and somebody waiting.
    fireEvent.click(tabs().getByRole("button", { name: /^Garden club\s*3 new$/ }));
    const names = list()
      .getAllByRole("button")
      .map((button) => button.textContent ?? "");
    expect(names.findIndex((name) => name.includes("welcome"))).toBeLessThan(names.findIndex((name) => name.includes("seeds")));
    expect(names.some((name) => name.includes("general"))).toBe(false);
    expect(await screen.findByRole("heading", { name: /welcome/ })).toBeInTheDocument();

    fireEvent.click(tabs().getByRole("button", { name: "Home" }));
    expect(await screen.findByRole("heading", { name: /general/ })).toBeInTheDocument();
  });

  it("goes back to the channel a space was left on", async () => {
    chat();
    fireEvent.click(await screen.findByRole("button", { name: /^Garden club/ }));
    fireEvent.click(list().getByRole("button", { name: /seeds/ }));
    await screen.findByRole("heading", { name: /seeds/ });
    fireEvent.click(tabs().getByRole("button", { name: "Home" }));
    await screen.findByRole("heading", { name: /general/ });
    fireEvent.click(tabs().getByRole("button", { name: /^Garden club/ }));
    expect(await screen.findByRole("heading", { name: /seeds/ })).toBeInTheDocument();
  });

  it("lists who's waiting with what they said, and lets them in or turns them away", async () => {
    let waiting = [
      { id: JUNE, name: "June", answer: "Herbs on a balcony.", askedAt: "2027-01-01T10:00:00Z" },
      { id: "9".repeat(32), name: "Pat", answer: null, askedAt: "2027-01-01T10:01:00Z" },
    ];
    answer = (path, method) => {
      if (path === `/chat/spaces/${SPACE}/requests`) return json({ requests: waiting });
      if (method === "POST" && path.startsWith(`/chat/spaces/${SPACE}/requests/`)) {
        waiting = waiting.filter((request) => !path.endsWith(request.id));
        return json({});
      }
      return undefined;
    };
    chat();
    fireEvent.click(await screen.findByRole("button", { name: /^Garden club/ }));
    fireEvent.click(list().getByRole("button", { name: /Requests/ }));
    expect(await screen.findByText("Herbs on a balcony.")).toBeInTheDocument();
    expect(screen.getByText("What do you grow?")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Let June in" }));
    await waitFor(() => expect(screen.queryByText("June")).toBeNull());
    fireEvent.click(await screen.findByRole("button", { name: "Turn Pat away" }));
    expect(await screen.findByText("Nobody’s waiting.")).toBeInTheDocument();
    expect(sent.filter((one) => one.path.includes("/requests/")).map((one) => one.body)).toEqual([{ letIn: true }, { letIn: false }]);
  });

  it("makes a space from a tag, and then shows the address to send", async () => {
    overview.spaces = [];
    overview.conversations = [
      channel(GENERAL, "general", { everyone: true }),
      channel(HOUSE, "house"),
      channel(SEEDS, "seeds", { tags: ["Garden club"] }),
      channel(WELCOME, "welcome", { tags: ["garden club"] }),
      channel("6".repeat(32), "plans", { tags: ["Garden club"], private: true }),
    ];
    answer = (path, method) => {
      if (path !== "/chat/spaces" || method !== "POST") return undefined;
      overview = { ...overview, spaces: [garden()] };
      return json(garden());
    };
    chat();
    fireEvent.click(await screen.findByRole("button", { name: "Make a space from Garden club" }));
    const dialog = within(await screen.findByRole("dialog"));
    expect(dialog.getByLabelText("Name")).toHaveValue("Garden club");
    expect(dialog.getByLabelText("Address")).toHaveValue("garden-club");
    expect(dialog.getByRole("checkbox", { name: "seeds" })).toBeChecked();
    expect(dialog.getByRole("checkbox", { name: "house" })).not.toBeChecked();
    // Neither what's everybody's nor what's private can be in one.
    expect(dialog.queryByRole("checkbox", { name: "general" })).toBeNull();
    expect(dialog.queryByRole("checkbox", { name: "plans" })).toBeNull();
    fireEvent.click(dialog.getByRole("button", { name: "Start new people in #welcome" }));
    fireEvent.click(dialog.getByRole("button", { name: "Make the space" }));

    expect(await screen.findByDisplayValue("https://home.example/c/garden-club")).toBeInTheDocument();
    expect(sent[0]).toMatchObject({
      method: "POST",
      path: "/chat/spaces",
      body: { name: "Garden club", slug: "garden-club", joining: "ask", start: WELCOME, remove: [] },
    });
    expect((sent[0].body as { add: string[] }).add.sort()).toEqual([WELCOME, SEEDS].sort());
  });

  it("changes who can join and which channels are in it, and can stop it being a space", async () => {
    answer = (path, method) => {
      if (path !== `/chat/spaces/${SPACE}`) return undefined;
      if (method === "DELETE") overview = { ...overview, spaces: [] };
      return json(garden());
    };
    chat();
    fireEvent.click(await screen.findByRole("button", { name: /^Garden club/ }));
    fireEvent.click(tabs().getByRole("button", { name: "Garden club settings" }));
    let dialog = within(await screen.findByRole("dialog"));
    fireEvent.click(dialog.getByRole("radio", { name: "Anyone with the address" }));
    const writing = dialog.getByRole("switch", { name: "Members can message each other" });
    expect(writing).toBeChecked();
    fireEvent.click(writing);
    fireEvent.click(dialog.getByRole("checkbox", { name: "seeds" }));
    fireEvent.click(dialog.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(sent[0]).toMatchObject({ method: "PATCH", body: { joining: "open", messages: false, add: [], remove: [SEEDS] } });

    fireEvent.click(tabs().getByRole("button", { name: "Garden club settings" }));
    dialog = within(await screen.findByRole("dialog"));
    fireEvent.click(dialog.getByRole("button", { name: "Stop being a space" }));
    await waitFor(() => expect(tabs().queryByRole("button", { name: /^Garden club/ })).toBeNull());
    expect(window.confirm).toHaveBeenCalled();
    expect(sent.at(-1)).toMatchObject({ method: "DELETE", path: `/chat/spaces/${SPACE}` });
  });

  it("does not send the old joining policy when an admin edits only the description", async () => {
    overview.spaces = [garden({ joining: "open" })];
    answer = (path, method) => path === `/chat/spaces/${SPACE}` && method === "PATCH" ? json(garden({ joining: "invited" })) : undefined;
    chat();
    fireEvent.click(await screen.findByRole("button", { name: /^Garden club/ }));
    fireEvent.click(tabs().getByRole("button", { name: "Garden club settings" }));
    const dialog = within(await screen.findByRole("dialog"));
    overview.spaces = [garden({ joining: "invited" })];

    fireEvent.change(dialog.getByLabelText("What it’s about"), { target: { value: "Seed swaps" } });
    fireEvent.click(dialog.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(sent[0].body).toEqual({ about: "Seed swaps", add: [], remove: [] });
  });

  it("makes a channel in the space that's open, which can't be private", async () => {
    answer = (path, method) =>
      path === "/chat/conversations" && method === "POST" ? json(channel("7".repeat(32), "tools", { space: SPACE })) : undefined;
    chat();
    fireEvent.click(await screen.findByRole("button", { name: /^Garden club/ }));
    fireEvent.click(screen.getByRole("button", { name: "New channel" }));
    const dialog = within(await screen.findByRole("dialog", { name: "New channel in Garden club" }));
    expect(dialog.queryByText("Private")).toBeNull();
    fireEvent.change(dialog.getByLabelText(/Name/), { target: { value: "tools" } });
    fireEvent.click(dialog.getByRole("button", { name: /Make/ }));
    await waitFor(() => expect(sent[0]).toMatchObject({ path: "/chat/conversations", body: { space: SPACE, private: false } }));
  });

  it("offers somebody who isn't an administrator none of it", async () => {
    overview.admin = false;
    overview.spaces = [garden({ question: null })];
    chat();
    fireEvent.click(await screen.findByRole("button", { name: /^Garden club/ }));
    expect(list().queryByRole("button", { name: /Requests/ })).toBeNull();
    expect(screen.queryByRole("button", { name: "Make a space" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Garden club settings" })).toBeNull();
  });

  it("calls Chat by the space's name for a guest who's only there for it, with no tabs", async () => {
    overview = {
      ...overview,
      me: person(JUNE, "June", true),
      admin: false,
      spaces: [garden({ question: null })],
      conversations: [channel(WELCOME, "welcome", { space: SPACE })],
      channels: [channel(SEEDS, "seeds", { space: SPACE, joined: false })],
    };
    chat(true);
    expect(await screen.findByRole("heading", { level: 1, name: "Garden club" })).toBeInTheDocument();
    expect(screen.queryByRole("navigation", { name: "Spaces" })).toBeNull();
    expect(list().getByRole("button", { name: /seeds/ })).toBeInTheDocument();
  });

  it("counts who's waiting for the sidebar, and no guests in #general", () => {
    overview.conversations = [overview.conversations[0]];
    expect(needsAttention(overview)).toBe(1);
    const known = new Map(overview.people.map((one) => [one.id, one]));
    expect(peopleIn(overview.conversations[0], known).map((one) => one.name)).toEqual(["Sam"]);
  });

  it("makes an address out of a name", () => {
    expect(spaceSlug("Garden club")).toBe("garden-club");
    expect(spaceSlug("  Café & Books! ")).toBe("cafe-books");
  });
});

describe("A space's own page", () => {
  const page = async () => {
    const view = render(<ChatGuestPage route={guestRoute("/c/garden-club")!} />);
    await screen.findByRole("heading", { name: /Garden club|Waiting/ });
    return view;
  };

  it("reads a space's address apart from an invitation's", () => {
    expect(guestRoute("/c/garden-club")).toEqual({ page: "space", slug: "garden-club" });
    expect(guestRoute(`/c/${"T".repeat(43)}`)).toMatchObject({ page: "join" });
  });

  it("says what it is, and asks to join with an answer and an email if they like", async () => {
    answer = (path, method) => {
      if (path !== "/chat/space/garden-club" || method !== "POST") return undefined;
      door = { ...door, guest: "June", standing: "waiting", link: "https://home.example/c/back/x" };
      return json({ standing: "waiting", start: null, link: door.link, isNew: true, reachable: true });
    };
    await page();
    expect(screen.getByText("12 people")).toBeInTheDocument();
    expect(within(screen.getByRole("list", { name: "Channels" })).getByText("seeds")).toBeInTheDocument();
    expect(screen.getByText("Only to make coming back easier. We won’t email you.")).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("What should people call you?"), { target: { value: "June" } });
    fireEvent.change(screen.getByLabelText("What do you grow?"), { target: { value: "Herbs" } });
    fireEvent.change(screen.getByLabelText(/Email/), { target: { value: "june@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Ask to join" }));

    expect(await screen.findByRole("heading", { name: "Waiting to be let in" })).toBeInTheDocument();
    expect(screen.getByDisplayValue("https://home.example/c/back/x")).toBeInTheDocument();
    expect(sent[0].body).toEqual({ name: "June", email: "june@example.com", answer: "Herbs" });
  });

  it("keeps the waiting acknowledgment and link when the next status check fails", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const link = "https://home.example/c/back/x";
    let submitted = false;
    let checked = 0;
    answer = (path, method) => {
      if (path !== "/chat/space/garden-club" && path !== `/chat/space/${SPACE}`) return undefined;
      if (method === "POST") {
        submitted = true;
        return json({ standing: "waiting", start: null, link, isNew: true, reachable: true });
      }
      if (!submitted) return undefined;
      checked++;
      return json({ detail: "Uncloud didn’t respond." }, 503);
    };
    await page();
    fireEvent.change(screen.getByLabelText("What should people call you?"), { target: { value: "June" } });
    fireEvent.click(screen.getByRole("button", { name: "Ask to join" }));

    expect(await screen.findByRole("heading", { name: "Waiting to be let in" })).toBeInTheDocument();
    await act(() => vi.advanceTimersByTimeAsync(6000));
    expect(checked).toBe(1);
    expect(screen.getByDisplayValue(link)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Ask to join" })).toBeNull();
  });

  it("opens by itself once they're let in, and says so when they aren't", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    door = { ...door, guest: "June", standing: "waiting" };
    const first = await page();
    door = { ...door, standing: "in", start: WELCOME };
    await act(() => vi.advanceTimersByTimeAsync(6000));
    expect(await screen.findByRole("heading", { name: "You’re in, June" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Open Garden club" }));
    expect(navigation.replace).toHaveBeenCalledWith("/c");
    first.unmount();

    door = { ...door, standing: "waiting", start: null };
    await page();
    door = { ...door, guest: null, standing: null };
    await act(() => vi.advanceTimersByTimeAsync(6000));
    expect(await screen.findByText("Your request wasn’t accepted.")).toBeInTheDocument();
  });

  it("keeps waiting when the address changes, even if another space has the old one by now", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    window.history.replaceState(null, "", "/c/garden-club");
    door = { ...door, guest: "June", standing: "waiting" };
    await page();
    const moved = { ...door, space: { ...door.space, slug: "allotment" } };
    let gone = false;
    answer = (path) => {
      if (path === `/chat/space/${SPACE}`) return gone ? json({ detail: "Nothing to join here." }, 404) : json(moved);
      if (path === "/chat/space/allotment") return json({ ...moved, guest: null, standing: null });
      if (path === "/chat/space/garden-club") return json({ ...door, standing: null, space: { ...door.space, id: "8".repeat(32) } });
      return undefined;
    };
    await act(() => vi.advanceTimersByTimeAsync(6000));
    expect(screen.getByRole("heading", { name: "Waiting to be let in" })).toBeInTheDocument();
    expect(window.location.pathname).toBe("/c/allotment");

    gone = true;
    await act(() => vi.advanceTimersByTimeAsync(6000));
    expect(await screen.findByText("Your request wasn’t accepted.")).toBeInTheDocument();
    window.history.replaceState(null, "", "/");
  });

  it("brings back somebody who's been here before with only their email, and goes back to joining", async () => {
    answer = (path, method) => {
      if (path !== "/chat/back" || method !== "POST") return undefined;
      door = { ...door, guest: "June", standing: "in", start: WELCOME };
      return json({});
    };
    await page();
    fireEvent.click(screen.getByRole("button", { name: "Use your email" }));
    expect(screen.queryByLabelText("What should people call you?")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Ask to join" }));
    expect(screen.getByLabelText("What should people call you?")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Use your email" }));
    fireEvent.change(screen.getByLabelText("Your email"), { target: { value: "june@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Open Garden club" }));
    await waitFor(() => expect(navigation.replace).toHaveBeenCalledWith("/c"));
    expect(sent).toEqual([{ method: "POST", path: "/chat/back", body: { email: "june@example.com" } }]);
  });

  it("joins an open space right away, showing somebody new their link first", async () => {
    door = { ...door, space: { ...door.space, joining: "open", question: null } };
    answer = (path, method) =>
      path === "/chat/space/garden-club" && method === "POST"
        ? json({ standing: "in", start: WELCOME, link: "https://home.example/c/back/x", isNew: true, reachable: true })
        : undefined;
    await page();
    fireEvent.change(screen.getByLabelText("What should people call you?"), { target: { value: "June" } });
    fireEvent.click(screen.getByRole("button", { name: "Join" }));
    expect(await screen.findByDisplayValue("https://home.example/c/back/x")).toBeInTheDocument();
    expect(navigation.replace).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Open Garden club" }));
    expect(navigation.replace).toHaveBeenCalledWith("/c");
  });
});
