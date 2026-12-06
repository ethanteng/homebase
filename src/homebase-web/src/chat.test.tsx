import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import Chat from "./Chat";
import { ChatText, mentionsAsNames, namesAsMentions } from "./chatText";
import { needsAttention } from "./chatApi";
import type { ChatConversation, ChatMessage, ChatOverview, ChatPerson } from "./chatApi";

/**
 * Chat in the web app (docs/chat.md, The web app): the list beside the conversation, reading and
 * writing, mentions, attachments, and keeping up through /changes. What the server answers is stood
 * in for; what the page does with the answer is not.
 */

const ME = "a".repeat(32);
const ALEX = "b".repeat(32);
const JO = "c".repeat(32);

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const person = (id: string, name: string, fields: Partial<ChatPerson> = {}): ChatPerson => ({
  id,
  name,
  guest: false,
  active: true,
  ...fields,
});

function conversation(id: string, fields: Partial<ChatConversation> = {}): ChatConversation {
  return {
    id,
    kind: "channel",
    name: "general",
    topic: null,
    private: false,
    everyone: false,
    archived: false,
    joined: true,
    people: [ME, ALEX, JO],
    readTo: 0,
    unread: 0,
    mentions: 0,
    lastMessage: 0,
    lastMessageAt: null,
    closed: false,
    canArchive: false,
    ...fields,
  };
}

function message(id: number, author: string, body: string, fields: Partial<ChatMessage> = {}): ChatMessage {
  return {
    id,
    conversation: GENERAL,
    author,
    body,
    createdAt: `2026-12-06T10:0${id % 10}:00Z`,
    editedAt: null,
    deleted: false,
    attachments: [],
    ...fields,
  };
}

const GENERAL = "1".repeat(32);
const GARDEN = "2".repeat(32);
const DIRECT = "3".repeat(32);
const BOOKS = "4".repeat(32);

let overview: ChatOverview;
let pages: Record<string, ChatMessage[]>;
let sent: { method: string; path: string; body?: unknown }[];
let answerChanges: ((body: unknown) => void) | null;

beforeEach(() => {
  // What a test before left open, even from work that finished after it.
  window.localStorage.clear();
  overview = {
    cursor: 10,
    me: person(ME, "Sam"),
    people: [person(ME, "Sam"), person(ALEX, "Alex"), person(JO, "Jo Ann")],
    conversations: [
      conversation(GENERAL, { everyone: true, readTo: 2, unread: 1, lastMessage: 3 }),
      conversation(GARDEN, { name: "garden", private: true, mentions: 2, unread: 3 }),
      conversation(DIRECT, { kind: "direct", name: null, people: [ME, ALEX], unread: 4 }),
    ],
    channels: [conversation(BOOKS, { name: "books", joined: false, people: [JO], topic: "What we're reading" })],
  };
  pages = {
    [GENERAL]: [
      message(1, ALEX, "Dinner at seven"),
      message(2, ME, "I'll bring bread"),
      message(3, JO, "**Great** see https://example.com."),
    ],
  };
  sent = [];
  answerChanges = null;
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^.*\/api/, "");
    const method = init?.method ?? "GET";
    const body = typeof init?.body === "string" ? JSON.parse(init.body) : init?.body;
    if (method !== "GET") sent.push({ method, path, body });
    if (path.startsWith("/chat/changes"))
      return new Promise<Response>((resolve) => {
        answerChanges = (answer) => resolve(json(answer));
      });
    if (path === "/chat") return Promise.resolve(json(overview));
    const messages = /^\/chat\/conversations\/([0-9a-f]{32})\/messages/.exec(path);
    if (messages && method === "GET") {
      const list = pages[messages[1]] ?? [];
      return Promise.resolve(
        json({
          messages: list,
          people: Object.fromEntries(overview.people.map((one) => [one.id, one])),
          more: false,
          readTo: 0,
        }),
      );
    }
    if (messages && method === "POST") {
      const posted = body as { body: string; attachments: string[] };
      return Promise.resolve(json(message(9, ME, posted.body, { conversation: messages[1] })));
    }
    if (path.endsWith("/read")) return Promise.resolve(json({ read: true }));
    if (path.startsWith("/chat/uploads"))
      return Promise.resolve(json({ id: "f".repeat(32), name: "beach.png", size: 5, kind: "image" }));
    if (path === "/chat/conversations" && method === "POST")
      return Promise.resolve(json(conversation("5".repeat(32), { name: "trip" })));
    if (path.endsWith("/join")) return Promise.resolve(json(conversation(BOOKS, { name: "books" })));
    return Promise.resolve(json({ detail: "Not here." }, 404));
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
});

async function show(onAttention: (count: number) => void = () => {}) {
  await act(async () => {
    render(<Chat onSignedOut={() => {}} onAttention={onAttention} />);
  });
  return screen.findByRole("navigation", { name: "Conversations" });
}

describe("Chat", () => {
  it("lists channels and direct messages, and opens #general with what's new marked", async () => {
    const attention = vi.fn();
    const list = await show(attention);
    expect(within(list).getByRole("button", { name: /general/ })).toHaveAttribute("aria-current", "page");
    // Who it's with, for direct messages; a count for mentions and new direct messages.
    expect(within(list).getByRole("button", { name: /Alex/ })).toHaveTextContent("4");
    expect(within(list).getByRole("button", { name: /garden/ })).toHaveTextContent("2");
    expect(within(list).getByRole("button", { name: /Find channels \(1\)/ })).toBeInTheDocument();
    // New direct messages and mentions, for the sidebar.
    expect(attention).toHaveBeenLastCalledWith(6);

    const log = await screen.findByRole("log", { name: "Messages" });
    expect(within(log).getByText("Dinner at seven")).toBeInTheDocument();
    // The line goes above the first message the person hadn't seen.
    const line = within(log).getByText("New").closest(".chat-new-line")!;
    expect(line.nextElementSibling).toHaveTextContent("Great");
    // Read as far as the newest, once it's shown.
    await waitFor(() =>
      expect(sent).toContainEqual({ method: "POST", path: `/chat/conversations/${GENERAL}/read`, body: { to: 3 } }),
    );
  });

  it("sends with Return, keeps Shift-Return for a new line, and shows what was sent", async () => {
    await show();
    const box = await screen.findByRole("textbox", { name: "Message #general" });
    fireEvent.change(box, { target: { value: "On my way" } });
    fireEvent.keyDown(box, { key: "Enter", shiftKey: true });
    expect(sent.some((request) => request.path.endsWith("/messages"))).toBe(false);
    fireEvent.keyDown(box, { key: "Enter" });
    await waitFor(() =>
      expect(sent).toContainEqual({
        method: "POST",
        path: `/chat/conversations/${GENERAL}/messages`,
        body: { body: "On my way", attachments: [] },
      }),
    );
    expect(await screen.findByText("On my way")).toBeInTheDocument();
    expect(box).toHaveValue("");
  });

  it("suggests people as somebody types @ and sends the one chosen as a mention", async () => {
    await show();
    const box = (await screen.findByRole("textbox", { name: "Message #general" })) as HTMLTextAreaElement;
    // Jo Ann's second word matches too.
    fireEvent.change(box, { target: { value: "Thanks @an" } });
    const suggestions = await screen.findByRole("listbox", { name: "People to mention" });
    expect(within(suggestions).getByRole("option", { name: /Jo Ann/ })).toBeInTheDocument();
    fireEvent.keyDown(box, { key: "Enter" });
    expect(box).toHaveValue("Thanks @Jo Ann ");
    fireEvent.change(box, { target: { value: "Thanks @Jo Ann for the bread" } });
    fireEvent.keyDown(box, { key: "Enter" });
    await waitFor(() =>
      expect(sent).toContainEqual({
        method: "POST",
        path: `/chat/conversations/${GENERAL}/messages`,
        body: { body: `Thanks <@${JO}> for the bread`, attachments: [] },
      }),
    );
  });

  it("uploads a file as it's attached and sends it with the message", async () => {
    await show();
    const box = await screen.findByRole("textbox", { name: "Message #general" });
    const file = new File(["12345"], "beach.png", { type: "image/png" });
    fireEvent.paste(box, { clipboardData: { files: [file] } });
    expect(await screen.findByText("beach.png")).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole("button", { name: "Send" })).toBeEnabled());
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() =>
      expect(sent).toContainEqual({
        method: "POST",
        path: `/chat/conversations/${GENERAL}/messages`,
        body: { body: "", attachments: ["f".repeat(32)] },
      }),
    );
  });

  it("only offers to change what the person wrote", async () => {
    await show();
    const log = await screen.findByRole("log", { name: "Messages" });
    const mine = within(log).getByText("I'll bring bread").closest("article")!;
    const theirs = within(log).getByText("Dinner at seven").closest("article")!;
    expect(within(mine).getByRole("button", { name: "Edit message" })).toBeInTheDocument();
    expect(within(theirs).queryByRole("button", { name: "Edit message" })).not.toBeInTheDocument();
    expect(within(theirs).queryByRole("button", { name: "Delete message" })).not.toBeInTheDocument();
  });

  it("looks in on an open channel before joining it", async () => {
    window.localStorage.setItem("uncloud.chat.open", BOOKS);
    pages[BOOKS] = [message(4, JO, "Finished it!", { conversation: BOOKS })];
    await show();
    expect(await screen.findByText("Finished it!")).toBeInTheDocument();
    expect(screen.queryByRole("textbox", { name: /Message/ })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Join #books" }));
    await waitFor(() => expect(sent).toContainEqual({ method: "POST", path: `/chat/conversations/${BOOKS}/join`, body: undefined }));
  });

  it("reads again what /changes says changed", async () => {
    await show();
    await screen.findByText("Dinner at seven");
    await waitFor(() => expect(answerChanges).not.toBeNull());
    pages[GENERAL] = [...pages[GENERAL], message(4, ALEX, "Running late")];
    await act(async () => {
      answerChanges!({ cursor: 11, conversations: [GENERAL], list: false, many: false, reset: false });
    });
    expect(await screen.findByText("Running late")).toBeInTheDocument();
  });

  it("makes a channel, private if asked, with the people chosen", async () => {
    await show();
    fireEvent.click(screen.getByRole("button", { name: "New channel" }));
    const dialog = await screen.findByRole("dialog", { name: "New channel" });
    fireEvent.change(within(dialog).getByRole("textbox", { name: "Name" }), { target: { value: "trip" } });
    fireEvent.click(within(dialog).getByRole("checkbox", { name: /Private/ }));
    fireEvent.click(within(dialog).getByRole("checkbox", { name: /Alex/ }));
    fireEvent.click(within(dialog).getByRole("button", { name: "Make channel" }));
    await waitFor(() =>
      expect(sent).toContainEqual({
        method: "POST",
        path: "/chat/conversations",
        body: { name: "trip", topic: "", private: true, people: [ALEX] },
      }),
    );
  });
});

describe("What a message says", () => {
  const people = { [ALEX]: person(ALEX, "Alex"), [ME]: person(ME, "Sam") };

  it("draws its formatting as elements, never as HTML", () => {
    const { container } = render(
      <ChatText body={"**bold** _soft_ `x < y` <script>alert(1)</script>\n> quoted\n```\ncode()\n```"} people={people} me={ME} />,
    );
    expect(container.querySelector("strong")).toHaveTextContent("bold");
    expect(container.querySelector("em")).toHaveTextContent("soft");
    expect(container.querySelector("code")).toHaveTextContent("x < y");
    expect(container.querySelector("script")).toBeNull();
    expect(container).toHaveTextContent("<script>alert(1)</script>");
    expect(container.querySelector("blockquote")).toHaveTextContent("quoted");
    expect(container.querySelector("pre")).toHaveTextContent("code()");
  });

  it("links addresses without the stop after them, and names who's mentioned", () => {
    const { container } = render(<ChatText body={`See https://example.com/a. Thanks <@${ALEX}> and <@${ME}>`} people={people} me={ME} />);
    const link = container.querySelector("a")!;
    expect(link).toHaveAttribute("href", "https://example.com/a");
    expect(link).toHaveAttribute("rel", "noopener noreferrer");
    expect(container).toHaveTextContent("Thanks @Alex and @Sam");
    expect(container.querySelector(".chat-mention.own")).toHaveTextContent("@Sam");
  });

  it("turns mentions into names to edit and back again", () => {
    const { text, mentioned } = mentionsAsNames(`Hi <@${ALEX}>`, people);
    expect(text).toBe("Hi @Alex");
    // Only where the name ends: Alexandra isn't Alex.
    expect(namesAsMentions(`${text}, and @Alexandra`, mentioned)).toBe(`Hi <@${ALEX}>, and @Alexandra`);
    // A name nobody chose stays as typed.
    expect(namesAsMentions("Hi @Alex", new Map())).toBe("Hi @Alex");
  });

  it("counts new direct messages and mentions for the sidebar", () => {
    expect(needsAttention(overview)).toBe(6);
  });
});
