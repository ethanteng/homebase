import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import Chat from "./Chat";
import type { ChatConversation, ChatDirectState, ChatMessage, ChatOverview, ChatPerson } from "./chatApi";

/**
 * Direct messages in the web app, and with guests in them (docs/chat.md, Direct messages with guests): the Messages tab,
 * the card a name opens, requests, and blocking. What the server answers is stood in for; what the pages do with it is not.
 */

const ME = "a".repeat(32);
const ALEX = "b".repeat(32);
const WALT = "c".repeat(32);
const JUNE = "d".repeat(32);
const GENERAL = "1".repeat(32);
const TRIP = "2".repeat(32);
const WITH_ALEX = "3".repeat(32);
const WITH_WALT = "4".repeat(32);
const WITH_JUNE = "5".repeat(32);
const SPACE = "6".repeat(32);

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const person = (id: string, name: string, guest = false): ChatPerson => ({ id, name, guest, active: true });

const conversation = (id: string, fields: Partial<ChatConversation> = {}): ChatConversation => ({
  id,
  kind: "channel",
  name: "trip",
  topic: null,
  private: false,
  everyone: false,
  archived: false,
  joined: true,
  people: [ME, ALEX, WALT, JUNE],
  readTo: 9,
  unread: 0,
  mentions: 0,
  lastMessage: 1,
  lastMessageAt: null,
  closed: false,
  canArchive: false,
  canDelete: false,
  tags: [],
  ...fields,
});

const direct = (id: string, other: string, state: ChatDirectState | null, fields: Partial<ChatConversation> = {}) =>
  conversation(id, { kind: "direct", name: null, people: [ME, other], state, ...fields });

const message = (id: number, where: string, author: string, body: string): ChatMessage => ({
  id,
  conversation: where,
  author,
  body,
  createdAt: "2027-01-01T10:00:00Z",
  editedAt: null,
  deleted: false,
  attachments: [],
  thread: null,
  shown: false,
  replies: null,
  reactions: [],
  gif: null,
  answers: null,
});

let overview: ChatOverview;
let messages: Record<string, ChatMessage[]>;
let sent: { method: string; path: string; body?: unknown }[];
let asked: string[];
let onSend: (path: string, body: unknown) => Response | Promise<Response> | undefined;

beforeEach(() => {
  window.localStorage.clear();
  sent = [];
  asked = [];
  onSend = () => undefined;
  overview = {
    cursor: 1,
    me: person(ME, "Sam"),
    people: [person(ME, "Sam"), person(ALEX, "Alex"), person(WALT, "Walt", true), person(JUNE, "June", true)],
    conversations: [conversation(GENERAL, { name: "general", everyone: true }), conversation(TRIP), direct(WITH_ALEX, ALEX, null, { unread: 2 })],
    channels: [],
    threads: 0,
    gifs: null,
    calls: true,
    canMessage: [ALEX, WALT, JUNE],
    blocked: [],
    directThreads: 0,
  };
  messages = {
    [TRIP]: [message(1, TRIP, WALT, "Hello all"), message(2, TRIP, ME, "Welcome"), message(3, TRIP, ALEX, "Hi Walt")],
    [WITH_WALT]: [message(4, WITH_WALT, WALT, "Saw your lemon tree question.")],
  };
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^.*\/api/, "");
    const method = init?.method ?? "GET";
    const body = typeof init?.body === "string" ? JSON.parse(init.body) : undefined;
    if (method === "GET") asked.push(path);
    else sent.push({ method, path, body });
    if (path.startsWith("/chat/changes")) return new Promise<Response>(() => {});
    if (path === "/chat") return Promise.resolve(json(overview));
    if (path.startsWith("/chat/threads")) return Promise.resolve(json({ threads: [], people: {}, more: false }));
    const of = /^\/chat\/conversations\/(\w+)\/messages/.exec(path);
    if (of && method === "GET") return Promise.resolve(json({ messages: messages[of[1]] ?? [], people: {}, more: false, readTo: 9 }));
    return Promise.resolve((method === "GET" ? undefined : onSend(path, body)) ?? json({}));
  });
});

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

const chat = async (guest = false) => {
  await act(async () => {
    render(<Chat guest={guest} opening={null} onSignedOut={vi.fn()} onAttention={vi.fn()} />);
  });
};
const asGuest = () => {
  overview = {
    ...overview,
    me: person(ME, "Sam", true),
    conversations: [conversation(TRIP, { private: true })],
    canMessage: [ALEX, WALT, JUNE],
  };
};
const tabs = () => within(screen.getByRole("navigation", { name: "Spaces" }));
const tabNames = () => tabs().getAllByRole("button").map((tab) => tab.textContent);
const list = () => within(screen.getByRole("navigation", { name: "Conversations" }));
const openMessages = () => fireEvent.click(tabs().getByRole("button", { name: /^Messages/ }));

describe("The Messages tab", () => {
  it("has the direct messages, which aren't under the channels any more", async () => {
    await chat();
    expect(tabNames()).toEqual(["Home", "Messages2"]);
    expect(list().queryByRole("button", { name: /Alex/ })).toBeNull();

    openMessages();
    expect(list().getByRole("button", { name: /Alex/ })).toHaveAttribute("aria-current", "page");
    expect(list().queryByRole("button", { name: /trip/ })).toBeNull();
    fireEvent.click(list().getByRole("button", { name: /Threads/ }));
    await waitFor(() => expect(asked).toContain("/chat/threads?space=direct"));
    // Threads in the channels are the other tab's.
    fireEvent.click(tabs().getByRole("button", { name: "Home" }));
    fireEvent.click(list().getByRole("button", { name: /Threads/ }));
    await waitFor(() => expect(asked).toContain("/chat/threads?space=home"));
  });

  it("uses the existing thread list when the host cannot split direct threads", async () => {
    delete overview.directThreads;
    await chat();
    openMessages();
    fireEvent.click(list().getByRole("button", { name: /Threads/ }));
    await waitFor(() => expect(asked).toContain("/chat/threads?space="));
  });

  it("counts new replies in direct messages apart from the channels'", async () => {
    overview = { ...overview, threads: 3, directThreads: 1 };
    await chat();
    expect(tabNames()).toEqual(["Home2", "Messages3"]);
  });

  it("is a guest's too, beside their channels, and not there with nobody to write to", async () => {
    asGuest();
    await chat(true);
    expect(tabNames()).toEqual(["Home", "Messages"]);
    expect(screen.getByRole("button", { name: "New message" })).toBeEnabled();
    expect(screen.queryByRole("button", { name: "New channel" })).toBeNull();
  });

  it("leaves a guest with nobody to write to as they were", async () => {
    asGuest();
    overview.canMessage = [];
    await chat(true);
    expect(screen.queryByRole("navigation", { name: "Spaces" })).toBeNull();
    expect(screen.queryByRole("button", { name: "New message" })).toBeNull();
  });

  it("keeps a space's name for a guest who's only there for it, whoever they write to", async () => {
    asGuest();
    overview.conversations = [conversation(TRIP, { space: SPACE }), direct(WITH_WALT, WALT, "open")];
    overview.spaces = [
      { id: SPACE, name: "Garden club", slug: "garden-club", about: null, joining: "open", question: null, start: TRIP, requests: 0, threads: 0 },
    ];
    await chat(true);
    expect(screen.getByRole("heading", { level: 1, name: "Garden club" })).toBeInTheDocument();
    expect(tabNames()).toEqual(["Channels", "Messages"]);
    openMessages();
    expect(list().getByRole("button", { name: /Walt/ })).toBeInTheDocument();
  });
});

describe("Writing to somebody new", () => {
  it("opens a card at a name in a channel, to message them or block them", async () => {
    window.localStorage.setItem("uncloud.chat.open", TRIP);
    onSend = (path) => {
      if (path !== "/chat/conversations") return;
      overview = { ...overview, conversations: [...overview.conversations, direct(WITH_WALT, WALT, "new")] };
      return json(direct(WITH_WALT, WALT, "new"));
    };
    await chat();
    const log = within(screen.getByRole("log"));
    // Nothing to do about oneself.
    expect(log.queryByRole("button", { name: "Sam" })).toBeNull();
    // An account can be written to, not blocked.
    fireEvent.click(log.getByRole("button", { name: "Alex" }));
    let card = within(screen.getByRole("dialog", { name: "Alex" }));
    expect(card.queryByRole("button", { name: "Block" })).toBeNull();
    fireEvent.click(log.getByRole("button", { name: "Alex" }));

    fireEvent.click(log.getByRole("button", { name: "Walt" }));
    card = within(screen.getByRole("dialog", { name: "Walt" }));
    expect(card.getByText("Guest")).toBeInTheDocument();
    expect(card.getByRole("button", { name: "Block" })).toBeInTheDocument();
    fireEvent.click(card.getByRole("button", { name: "Message" }));
    expect(await screen.findByLabelText("Message Walt")).toBeInTheDocument();
    expect(sent[0]).toEqual({ method: "POST", path: "/chat/conversations", body: { kind: "direct", people: [WALT] } });
    expect(tabs().getByRole("button", { name: /^Messages/ })).toHaveAttribute("aria-current", "true");
    expect(screen.queryByRole("link", { name: "Start a call" })).toBeNull();
  });

  it("keeps the current conversation when an earlier Message action finishes", async () => {
    window.localStorage.setItem("uncloud.chat.open", TRIP);
    const started = direct(WITH_WALT, WALT, "new");
    let finish!: (response: Response) => void;
    onSend = (path) => path === "/chat/conversations" ? new Promise((resolve) => { finish = resolve; }) : undefined;
    await chat();

    fireEvent.click(within(screen.getByRole("log")).getByRole("button", { name: "Walt" }));
    fireEvent.click(within(screen.getByRole("dialog", { name: "Walt" })).getByRole("button", { name: "Message" }));
    fireEvent.click(list().getByRole("button", { name: /general/ }));
    fireEvent.change(await screen.findByLabelText("Message #general"), { target: { value: "A draft" } });

    await act(async () => {
      overview = { ...overview, conversations: [...overview.conversations, started] };
      finish(json(started));
    });

    expect(list().getByRole("button", { name: /general/ })).toHaveAttribute("aria-current", "page");
    expect(screen.getByLabelText("Message #general")).toHaveValue("A draft");
  });

  it("finds somebody by name, one guest or several accounts", async () => {
    overview.people.push(person("e".repeat(32), "Alma"));
    overview.canMessage!.push("e".repeat(32));
    await chat();
    fireEvent.click(screen.getByRole("button", { name: "New message" }));
    const sheet = within(await screen.findByRole("dialog", { name: "New message" }));
    fireEvent.click(sheet.getByRole("checkbox", { name: /Alex/ }));
    fireEvent.click(sheet.getByRole("checkbox", { name: /Alma/ }));
    expect(sheet.getByRole("checkbox", { name: /Alex/ })).toBeChecked();
    fireEvent.click(sheet.getByRole("radio", { name: /Walt/ }));
    expect(sheet.getByRole("checkbox", { name: /Alex/ })).not.toBeChecked();

    fireEvent.change(sheet.getByLabelText("Find somebody"), { target: { value: "ju" } });
    expect(sheet.queryByRole("radio", { name: /Walt/ })).toBeNull();
    fireEvent.click(sheet.getByRole("radio", { name: /June/ }));
    fireEvent.click(sheet.getByRole("button", { name: "Start" }));
    await waitFor(() => expect(sent[0]?.body).toEqual({ kind: "direct", people: [JUNE] }));
  });

  it("has a guest choose just one person, whoever they are", async () => {
    asGuest();
    await chat(true);
    fireEvent.click(screen.getByRole("button", { name: "New message" }));
    const sheet = within(await screen.findByRole("dialog", { name: "New message" }));
    expect(sheet.queryAllByRole("checkbox")).toEqual([]);
    expect(sheet.getAllByRole("radio")).toHaveLength(3);
  });

  it("says a request is waiting, and lets nothing more be sent", async () => {
    overview.conversations.push(direct(WITH_JUNE, JUNE, "waiting"));
    messages[WITH_JUNE] = [message(5, WITH_JUNE, ME, "Hi June")];
    window.localStorage.setItem("uncloud.chat.open", WITH_JUNE);
    await chat();
    expect(screen.getByText("You can write more once June accepts.")).toBeInTheDocument();
    expect(screen.queryByLabelText("Message June")).toBeNull();
    expect(screen.getByRole("button", { name: "Edit message" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "React" })).toBeNull();
  });
});

describe("Requests", () => {
  const request = (id: string, from: string) => direct(id, from, "request", { unread: 1 });

  it("waits at the top of Messages until it's accepted", async () => {
    overview.conversations.push(request(WITH_WALT, WALT));
    onSend = (path) => {
      if (!path.endsWith("/answer")) return;
      overview = { ...overview, conversations: [...overview.conversations.slice(0, -1), direct(WITH_WALT, WALT, "open")] };
      return json({});
    };
    await chat();
    openMessages();
    // Not opened by itself, or among the messages.
    expect(list().queryByRole("button", { name: /Walt/ })).toBeNull();
    fireEvent.click(list().getByRole("button", { name: /^Requests/ }));
    expect(await screen.findByText("Saw your lemon tree question.")).toBeInTheDocument();
    expect(screen.getByText("Walt wants to message you")).toBeInTheDocument();
    expect(screen.queryByLabelText("Message Walt")).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: "Accept" }));
    expect(await screen.findByLabelText("Message Walt")).toBeInTheDocument();
    expect(sent.find((one) => one.path.endsWith("/answer"))).toMatchObject({ path: `/chat/conversations/${WITH_WALT}/answer`, body: { accept: true } });
    expect(list().queryByRole("button", { name: /^Requests/ })).toBeNull();
    expect(list().getByRole("button", { name: /Walt/ })).toBeInTheDocument();
  });

  it("lists several to choose from, and goes back to Messages when one's deleted", async () => {
    overview.conversations.push(request(WITH_WALT, WALT), request(WITH_JUNE, JUNE));
    onSend = (path) => {
      if (!path.endsWith("/answer")) return;
      overview = {
        ...overview,
        conversations: overview.conversations.map((one) => (one.id === WITH_WALT ? { ...one, closed: true, unread: 0 } : one)),
      };
      return json({});
    };
    await chat();
    openMessages();
    fireEvent.click(list().getByRole("button", { name: /^Requests/ }));
    expect(list().getByRole("button", { name: /June/ })).toBeInTheDocument();
    fireEvent.click(list().getByRole("button", { name: /Walt/ }));
    fireEvent.click(await screen.findByRole("button", { name: "Delete" }));
    await waitFor(() => expect(screen.queryByText("Walt wants to message you")).toBeNull());
    expect(tabs().getByRole("button", { name: /^Messages/ })).toHaveAttribute("aria-current", "true");
    expect(list().queryByRole("button", { name: /Walt/ })).toBeNull();
  });
});

describe("Blocking", () => {
  it("blocks from a request and takes it back where it says so", async () => {
    overview.conversations.push(direct(WITH_WALT, WALT, "request"));
    window.localStorage.setItem("uncloud.chat.open", WITH_WALT);
    onSend = (path, body) => {
      if (!path.endsWith("/block")) return;
      const { on } = body as { on: boolean };
      overview = {
        ...overview,
        blocked: on ? [WALT] : [],
        conversations: overview.conversations.map((one) =>
          one.id === WITH_WALT ? { ...one, state: on ? "blocked" : "open", closed: on } : one,
        ),
      };
      return json({});
    };
    await chat();
    fireEvent.click(screen.getByRole("button", { name: "Block" }));
    expect(await screen.findByText("You blocked Walt.")).toBeInTheDocument();
    expect(sent.at(-1)).toEqual({ method: "PUT", path: `/chat/people/${WALT}/block`, body: { on: true } });
    fireEvent.click(screen.getByRole("button", { name: "Unblock" }));
    expect(await screen.findByLabelText("Message Walt")).toBeInTheDocument();
    expect(sent.at(-1)?.body).toEqual({ on: false });

    // From their details too.
    fireEvent.click(screen.getByRole("button", { name: "Details" }));
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Block" }));
    expect(await screen.findByText("You blocked Walt.")).toBeInTheDocument();
  });

  it("offers to unblock on the card of somebody blocked, and not to write to them", async () => {
    overview.blocked = [WALT];
    overview.canMessage = [ALEX, JUNE];
    window.localStorage.setItem("uncloud.chat.open", TRIP);
    await chat();
    fireEvent.click(within(screen.getByRole("log")).getByRole("button", { name: "Walt" }));
    const card = within(screen.getByRole("dialog", { name: "Walt" }));
    expect(card.queryByRole("button", { name: "Message" })).toBeNull();
    fireEvent.click(card.getByRole("button", { name: "Unblock" }));
    expect(await screen.findByText("You unblocked Walt.")).toBeInTheDocument();
  });

  it("doesn't say why when it's over, and one's own messages can still be deleted", async () => {
    overview.conversations.push(direct(WITH_JUNE, JUNE, "ended"));
    messages[WITH_JUNE] = [message(5, WITH_JUNE, ME, "Hi June")];
    window.localStorage.setItem("uncloud.chat.open", WITH_JUNE);
    await chat();
    expect(screen.getByText("You can’t message June any more.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Edit message" })).toBeNull();
    expect(screen.getByRole("button", { name: "Delete message" })).toBeInTheDocument();
  });
});
