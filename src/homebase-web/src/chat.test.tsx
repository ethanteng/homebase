import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import Chat from "./Chat";
import { ChatText, keepChosen, mentionsAsNames, namesAsMentions } from "./chatText";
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
    canDelete: false,
    tags: [],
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
    thread: null,
    shown: false,
    replies: null,
    reactions: [],
    gif: null,
    answers: null,
    ...fields,
  } as ChatMessage;
}

const GENERAL = "1".repeat(32);
const GARDEN = "2".repeat(32);
const DIRECT = "3".repeat(32);
const BOOKS = "4".repeat(32);

let overview: ChatOverview;
let pages: Record<string, ChatMessage[]>;
// Each thread's replies, by the message they reply to.
let threads: Record<number, ChatMessage[]>;
// The GIFs GIPHY has, as its API answers them.
let giphy: { id: string; images: { fixed_height: { webp: string; width: string; height: string } } }[];
let sent: { method: string; path: string; body?: unknown }[];
let answerChanges: ((body: unknown) => void) | null;
// Set, a message sent waits for the test to let it through.
let holdSending: boolean;
let letSendingThrough: (() => void) | null;
// Set, the first page of a conversation waits, so a test can send or hear a change before it lands.
let holdMessages: boolean;
let letMessagesThrough: (() => void) | null;
// A deletion whose acknowledgement is delayed while the person moves elsewhere.
let holdDeletion: boolean;
let letDeletionThrough: (() => void) | null;
// Set, the next reading of the list waits, and answers with the list as it was when it was asked for.
let holdOverview: boolean;
let letOverviewThrough: (() => void) | null;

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
    threads: 0,
    gifs: null,
  };
  pages = {
    [GENERAL]: [
      message(1, ALEX, "Dinner at seven"),
      message(2, ME, "I'll bring bread"),
      message(3, JO, "**Great** see https://example.com."),
    ],
  };
  threads = {};
  giphy = [];
  sent = [];
  answerChanges = null;
  holdSending = false;
  letSendingThrough = null;
  holdMessages = false;
  letMessagesThrough = null;
  holdDeletion = false;
  letDeletionThrough = null;
  holdOverview = false;
  letOverviewThrough = null;
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    // GIPHY, asked for GIFs by id: those it still has.
    if (String(input).startsWith("https://api.giphy.com/v1/gifs?")) {
      const ids = new URL(String(input)).searchParams.get("ids")!.split(",");
      return Promise.resolve(json({ data: giphy.filter((gif) => ids.includes(gif.id)) }));
    }
    const path = String(input).replace(/^.*\/api/, "");
    const method = init?.method ?? "GET";
    const body = typeof init?.body === "string" ? JSON.parse(init.body) : init?.body;
    if (method !== "GET") sent.push({ method, path, body });
    if (path.startsWith("/chat/changes"))
      return new Promise<Response>((resolve) => {
        answerChanges = (answer) => resolve(json(answer));
      });
    if (path === "/chat") {
      const answer = json(overview);
      if (!holdOverview) return Promise.resolve(answer);
      holdOverview = false;
      return new Promise<Response>((resolve) => {
        letOverviewThrough = () => resolve(answer);
      });
    }
    const messages = /^\/chat\/conversations\/([0-9a-f]{32})\/messages/.exec(path);
    if (messages && method === "GET") {
      // As the host pages them: after a message, the next ones; otherwise the newest, or those before one.
      const all = pages[messages[1]] ?? [];
      const query = new URLSearchParams(path.split("?")[1] ?? "");
      const limit = Number(query.get("limit") ?? 50);
      const after = query.get("after");
      const before = query.get("before");
      const rest =
        after !== null
          ? all.filter((one) => one.id > Number(after))
          : all.filter((one) => before === null || one.id < Number(before));
      const page = json({
        messages: after !== null ? rest.slice(0, limit) : rest.slice(-limit),
        people: Object.fromEntries(overview.people.map((one) => [one.id, one])),
        more: rest.length > limit,
        readTo: 0,
      });
      // The first page, as it was when it was asked for: a later message isn't in it.
      if (holdMessages && after === null && before === null)
        return new Promise<Response>((resolve) => {
          letMessagesThrough = () => resolve(page);
        });
      return Promise.resolve(page);
    }
    if (messages && method === "POST") {
      const posted = body as { body: string; attachments: string[]; thread?: number; shown?: boolean };
      const answer = () =>
        json(message(900, ME, posted.body, { conversation: messages[1], thread: posted.thread ?? null, shown: posted.shown ?? false }));
      if (holdSending)
        return new Promise<Response>((resolve) => {
          letSendingThrough = () => resolve(answer());
        });
      return Promise.resolve(answer());
    }
    const reacting = /^\/chat\/messages\/(\d+)\/reactions$/.exec(path);
    if (reacting && method === "PUT") {
      const { emoji, on } = body as { emoji: string; on: boolean };
      const all = Object.values(pages).flat();
      const reacted = all.find((one) => one.id === Number(reacting[1]))!;
      const others = reacted.reactions.filter((reaction) => reaction.emoji !== emoji);
      const people = (reacted.reactions.find((reaction) => reaction.emoji === emoji)?.people ?? []).filter((id) => id !== ME);
      const now = on ? [...people, ME] : people;
      reacted.reactions = now.length > 0 ? [...others, { emoji, people: now }] : others;
      return Promise.resolve(json(reacted));
    }
    const threading = /^\/chat\/messages\/(\d+)\/thread/.exec(path);
    if (threading) {
      const parent = Object.values(pages).flat().find((one) => one.id === Number(threading[1]))!;
      return Promise.resolve(
        json({
          message: parent,
          replies: threads[parent.id] ?? [],
          people: Object.fromEntries(overview.people.map((one) => [one.id, one])),
          more: false,
          readTo: 0,
          following: true,
        }),
      );
    }
    if (path === "/chat/threads")
      return Promise.resolve(
        json({
          threads: Object.entries(threads).map(([parent, replies]) => ({
            message: Object.values(pages).flat().find((one) => one.id === Number(parent))!,
            latest: replies.at(-1)!,
          })),
          people: Object.fromEntries(overview.people.map((one) => [one.id, one])),
          more: false,
        }),
      );
    if (path.endsWith("/read")) return Promise.resolve(json({ read: true }));
    if (path.startsWith("/chat/uploads"))
      return Promise.resolve(json({ id: "f".repeat(32), name: "beach.png", size: 5, kind: "image" }));
    if (path === "/chat/conversations" && method === "POST")
      return Promise.resolve(json(conversation("5".repeat(32), { name: "trip" })));
    if (/^\/chat\/conversations\/[0-9a-f]{32}$/.test(path) && method === "DELETE") {
      if (holdDeletion)
        return new Promise<Response>((resolve) => {
          letDeletionThrough = () => resolve(json({ deleted: true }));
        });
      return Promise.resolve(json({ deleted: true }));
    }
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
    // Typing the name again, without choosing it, writes it as it is.
    fireEvent.change(box, { target: { value: "Thanks @Jo Ann for the bread, @Jo Ann" } });
    fireEvent.keyDown(box, { key: "Enter" });
    await waitFor(() =>
      expect(sent).toContainEqual({
        method: "POST",
        path: `/chat/conversations/${GENERAL}/messages`,
        body: { body: `Thanks <@${JO}> for the bread, @Jo Ann`, attachments: [] },
      }),
    );
  });

  it("offers emoji as somebody types : and a name, and turns a whole :name: into its emoji", async () => {
    await show();
    const box = (await screen.findByRole("textbox", { name: "Message #general" })) as HTMLTextAreaElement;
    fireEvent.focus(box);
    fireEvent.change(box, { target: { value: "Hi Matthew :wav" } });
    const suggestions = await screen.findByRole("listbox", { name: "Emoji" });
    expect(within(suggestions).getAllByRole("option")[0]).toHaveTextContent("👋:wave:");
    // Return chooses rather than sends.
    fireEvent.keyDown(box, { key: "Enter" });
    expect(box).toHaveValue("Hi Matthew 👋 ");
    expect(screen.queryByRole("listbox")).not.toBeInTheDocument();
    fireEvent.change(box, { target: { value: "Hi Matthew 👋 :tada:" } });
    expect(box).toHaveValue("Hi Matthew 👋 🎉");
    // Taking a letter off, or a name nothing has, changes nothing.
    fireEvent.change(box, { target: { value: "Hi Matthew 👋 :notanemoji:" } });
    expect(box).toHaveValue("Hi Matthew 👋 :notanemoji:");
  });

  it.each(["keyboard", "mouse"])("keeps the draft when an emoji suggestion becomes stale before %s selection", async (input) => {
    await show();
    const box = await screen.findByRole<HTMLTextAreaElement>("textbox", { name: "Message #general" });
    fireEvent.focus(box);
    const draft = "Hi :wa more text";
    fireEvent.change(box, { target: { value: draft, selectionStart: 6, selectionEnd: 6 } });
    const suggestions = await screen.findByRole("listbox", { name: "Emoji" });

    if (input === "keyboard") {
      box.setSelectionRange(draft.length, draft.length);
      fireEvent.keyDown(box, { key: "Tab" });
    } else {
      box.setSelectionRange(0, 0);
      fireEvent.mouseDown(within(suggestions).getAllByRole("option")[0]);
    }

    expect(box).toHaveValue(draft);
    expect(screen.queryByRole("listbox", { name: "Emoji" })).not.toBeInTheDocument();
    fireEvent.change(box, { target: { value: "" } });
  });

  it("keeps a mention where it is when an emoji before it is typed out", async () => {
    await show();
    const box = (await screen.findByRole("textbox", { name: "Message #general" })) as HTMLTextAreaElement;
    fireEvent.focus(box);
    fireEvent.change(box, { target: { value: "@an" } });
    fireEvent.keyDown(box, { key: "Enter" });
    fireEvent.change(box, { target: { value: ":wa@Jo Ann ", selectionStart: 3 } });
    box.setSelectionRange(3, 3);
    await screen.findByRole("listbox", { name: "Emoji" });
    fireEvent.change(box, { target: { value: ":wave:@Jo Ann ", selectionStart: 6 } });
    expect(box).toHaveValue("👋@Jo Ann ");
    // The caret's straight after the emoji already, for whatever's typed next.
    expect(box.selectionStart).toBe(2);
    fireEvent.keyDown(box, { key: "Enter" });
    await waitFor(() =>
      expect(sent).toContainEqual({
        method: "POST",
        path: `/chat/conversations/${GENERAL}/messages`,
        body: { body: `👋<@${JO}>`, attachments: [] },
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

describe("Keeping up", () => {
  const notes = (from: number, to: number) =>
    Array.from({ length: to - from + 1 }, (_, at) => message(from + at, ALEX, `Note ${from + at}`));

  async function changed() {
    await waitFor(() => expect(answerChanges).not.toBeNull());
    const answer = answerChanges!;
    answerChanges = null;
    await act(async () => answer({ cursor: 11, conversations: [GENERAL], list: false, many: false, reset: false }));
  }

  it("doesn't count what's new as read while the list is showing instead, on a narrow window", async () => {
    vi.stubGlobal("matchMedia", () => ({ matches: true, addEventListener() {}, removeEventListener() {} }));
    const list = await show();
    await screen.findByText("Dinner at seven");
    await act(async () => {});
    expect(sent.some((request) => request.path.endsWith("/read"))).toBe(false);
    fireEvent.click(within(list).getByRole("button", { name: /general/ }));
    await waitFor(() =>
      expect(sent).toContainEqual({ method: "POST", path: `/chat/conversations/${GENERAL}/read`, body: { to: 3 } }),
    );
  });

  it("catches up on everything that came while it was away, however much", async () => {
    await show();
    await screen.findByText("Dinner at seven");
    pages[GENERAL] = [...pages[GENERAL], ...notes(4, 153)];
    await changed();
    // The middle as well as the newest, not only the newest hundred.
    expect(await screen.findByText("Note 153")).toBeInTheDocument();
    expect(screen.getByText("Note 40")).toBeInTheDocument();
    expect(screen.getByText("Dinner at seven")).toBeInTheDocument();
  });

  it("shows an edit to a message far back in what's been looked through", async () => {
    pages[GENERAL] = notes(1, 160);
    await show();
    await screen.findByText("Note 160");
    for (const shown of ["Note 61", "Note 11"]) {
      // By its words: by its role, every button of every message is looked at first.
      fireEvent.click(screen.getByText("Show earlier messages", { selector: "button" }));
      await screen.findByText(shown);
    }
    pages[GENERAL] = pages[GENERAL].map((one) => (one.id === 20 ? { ...one, body: "Changed twenty", editedAt: one.createdAt } : one));
    await changed();
    expect(await screen.findByText("Changed twenty")).toBeInTheDocument();
    expect(screen.queryByText("Note 20")).not.toBeInTheDocument();
  });

  it("keeps a message sent while the first page is still on its way", async () => {
    holdMessages = true;
    await show();
    const box = await screen.findByRole("textbox", { name: "Message #general" });
    fireEvent.change(box, { target: { value: "On my way" } });
    fireEvent.keyDown(box, { key: "Enter" });
    expect(await screen.findByText("On my way")).toBeInTheDocument();
    await act(async () => letMessagesThrough!());
    expect(await screen.findByText("Dinner at seven")).toBeInTheDocument();
    expect(screen.getByText("On my way")).toBeInTheDocument();
  });

  it("reads a message that arrived while the first page was still on its way", async () => {
    holdMessages = true;
    await show();
    await waitFor(() => expect(answerChanges).not.toBeNull());
    pages[GENERAL] = [...pages[GENERAL], message(4, ALEX, "Running late")];
    const answer = answerChanges!;
    answerChanges = null;
    await act(async () => answer({ cursor: 11, conversations: [GENERAL], list: false, many: false, reset: false }));
    await act(async () => letMessagesThrough!());
    expect(await screen.findByText("Running late")).toBeInTheDocument();
    expect(screen.getByText("Dinner at seven")).toBeInTheDocument();
  });

  it("keeps what's typed while a message is on its way", async () => {
    holdSending = true;
    await show();
    const box = await screen.findByRole("textbox", { name: "Message #general" });
    fireEvent.change(box, { target: { value: "First" } });
    fireEvent.keyDown(box, { key: "Enter" });
    await waitFor(() => expect(letSendingThrough).not.toBeNull());
    fireEvent.change(box, { target: { value: "First\nSecond" } });
    await act(async () => letSendingThrough!());
    await waitFor(() => expect(box).toHaveValue("Second"));
  });
});

describe("Threads, reactions and GIFs", () => {
  it("reacts with an emoji, and takes it back by choosing it again", async () => {
    pages[GENERAL][0].reactions = [{ emoji: "👍", people: [ALEX] }];
    await show();
    const log = await screen.findByRole("log", { name: "Messages" });
    const chip = await within(log).findByRole("button", { name: /^👍 1: Alex/ });
    expect(chip).toHaveAttribute("aria-pressed", "false");
    fireEvent.click(chip);
    const mine = await within(log).findByRole("button", { name: /^👍 2: Alex and You/ });
    expect(mine).toHaveAttribute("aria-pressed", "true");
    expect(sent.at(-1)).toEqual({ method: "PUT", path: "/chat/messages/1/reactions", body: { emoji: "👍", on: true } });
    fireEvent.click(mine);
    await within(log).findByRole("button", { name: /^👍 1: Alex/ });
    expect(sent.at(-1)!.body).toEqual({ emoji: "👍", on: false });
  });

  it("opens a thread beside the conversation, and replies in it, to the conversation too when ticked", async () => {
    pages[GENERAL][0].replies = { count: 1, lastAt: "2026-12-06T10:05:00Z", people: [JO], following: true, unread: 1 };
    threads[1] = [message(4, JO, "Can I bring dessert?", { thread: 1 })];
    await show();
    const log = await screen.findByRole("log", { name: "Messages" });
    fireEvent.click(await within(log).findByRole("button", { name: /1 reply\s*1 new/ }));
    const thread = await screen.findByRole("region", { name: "Thread in #general" });
    expect(await within(thread).findByText("Can I bring dessert?")).toBeInTheDocument();
    expect(within(thread).getByText("Dinner at seven")).toBeInTheDocument();

    const box = within(thread).getByRole("textbox", { name: "Reply…" });
    fireEvent.change(box, { target: { value: "Yes please" } });
    fireEvent.click(within(thread).getByRole("checkbox", { name: "Also send to #general" }));
    fireEvent.keyDown(box, { key: "Enter" });
    await within(thread).findByText("Yes please");
    expect(sent.find((one) => one.method === "POST" && one.path === `/chat/conversations/${GENERAL}/messages`)?.body).toMatchObject({
      body: "Yes please",
      thread: 1,
      shown: true,
    });
    // Read as far as the newest reply, for somebody who follows it.
    await waitFor(() => expect(sent.some((one) => one.path === "/chat/messages/1/read")).toBe(true));
  });

  it("deletes a channel for an administrator, asking twice, and shows another in its place", async () => {
    overview.conversations[1] = conversation(GARDEN, { name: "garden", canArchive: true, canDelete: true });
    const list = await show();
    // Only where the host says so: not #general.
    fireEvent.click(await screen.findByRole("button", { name: "Details" }));
    expect(within(await screen.findByRole("dialog")).queryByRole("button", { name: "Delete" })).not.toBeInTheDocument();
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Close" }));

    fireEvent.click(within(list).getByRole("button", { name: /garden/ }));
    fireEvent.click(await screen.findByRole("button", { name: "Details" }));
    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(true).mockReturnValueOnce(false);
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Delete" }));
    expect(asked).toHaveBeenCalledTimes(2);
    expect(sent.filter((one) => one.method === "DELETE")).toEqual([]);

    asked.mockReturnValue(true);
    overview = { ...overview, conversations: overview.conversations.filter((one) => one.id !== GARDEN) };
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Delete" }));
    expect(await screen.findByText("#garden is deleted.")).toBeInTheDocument();
    expect(sent.filter((one) => one.method === "DELETE").map((one) => one.path)).toEqual([`/chat/conversations/${GARDEN}`]);
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(within(list).queryByRole("button", { name: /garden/ })).not.toBeInTheDocument();
    expect(within(list).getByRole("button", { name: /general/ })).toHaveAttribute("aria-current", "page");
  });

  it("keeps another channel and its overlays open when a deletion finishes in the background", async () => {
    overview.conversations[1] = conversation(GARDEN, { name: "garden", canDelete: true });
    overview.conversations.push(conversation(BOOKS, { name: "books" }));
    overview.channels = [];
    pages[BOOKS] = [message(31, ALEX, "Finished it?", { conversation: BOOKS, replies: { count: 1, lastAt: null, people: [JO], following: true, unread: 0 } })];
    threads[31] = [message(32, JO, "Nearly", { conversation: BOOKS, thread: 31 })];
    vi.spyOn(window, "confirm").mockReturnValue(true);
    holdDeletion = true;
    const list = await show();
    fireEvent.click(within(list).getByRole("button", { name: /garden/ }));
    fireEvent.click(screen.getByRole("button", { name: "Details" }));
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(letDeletionThrough).not.toBeNull());

    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Close" }));
    fireEvent.click(within(list).getByRole("button", { name: /books/ }));
    fireEvent.click(await screen.findByRole("button", { name: /1 reply/ }));
    expect(await screen.findByText("Nearly")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Details" }));
    expect(screen.getByRole("dialog", { name: "#books" })).toBeInTheDocument();

    overview = { ...overview, conversations: overview.conversations.filter((one) => one.id !== GARDEN) };
    await act(async () => letDeletionThrough!());
    expect(await screen.findByText("#garden is deleted.")).toBeInTheDocument();
    expect(within(list).queryByRole("button", { name: /garden/ })).not.toBeInTheDocument();
    expect(within(list).getByRole("button", { name: /books/ })).toHaveAttribute("aria-current", "page");
    expect(screen.getByRole("dialog", { name: "#books" })).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Thread in #books" })).toBeInTheDocument();
  });

  it("stays in a channel just made when an earlier reading of the list comes late", async () => {
    const list = await show();
    await waitFor(() => expect(answerChanges).not.toBeNull());
    // Somebody writes, so the list is read again, and that answer is slow.
    holdOverview = true;
    await act(async () => answerChanges!({ cursor: 11, conversations: [GENERAL], list: false, many: false, reset: false }));
    await waitFor(() => expect(letOverviewThrough).not.toBeNull());

    const trip = "5".repeat(32);
    overview = { ...overview, conversations: [...overview.conversations, conversation(trip, { name: "trip" })] };
    fireEvent.click(screen.getByRole("button", { name: "New channel" }));
    const dialog = await screen.findByRole("dialog", { name: "New channel" });
    fireEvent.change(within(dialog).getByRole("textbox", { name: "Name" }), { target: { value: "trip" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Make channel" }));
    await waitFor(() => expect(within(list).getByRole("button", { name: /trip/ })).toHaveAttribute("aria-current", "page"));

    await act(async () => letOverviewThrough!());
    expect(within(list).getByRole("button", { name: /trip/ })).toHaveAttribute("aria-current", "page");
  });

  it("closes a channel somebody else deleted, with its thread and its details", async () => {
    pages[GARDEN] = [message(21, ALEX, "Tomatoes?", { conversation: GARDEN, replies: { count: 1, lastAt: null, people: [JO], following: true, unread: 0 } })];
    threads = { 21: [message(22, JO, "Yes please", { conversation: GARDEN, thread: 21 })] };
    const list = await show();
    fireEvent.click(within(list).getByRole("button", { name: /garden/ }));
    fireEvent.click(await screen.findByRole("button", { name: /1 reply/ }));
    expect(await screen.findByText("Yes please")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Details" }));
    expect(await screen.findByRole("dialog")).toBeInTheDocument();

    overview = { ...overview, conversations: overview.conversations.filter((one) => one.id !== GARDEN) };
    await act(async () => answerChanges!({ cursor: 11, conversations: [], list: true, many: false, reset: false, threads: false }));
    expect(await screen.findByText("Dinner at seven")).toBeInTheDocument();
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(screen.queryByRole("region", { name: /^Thread in/ })).not.toBeInTheDocument();
    // On a narrow window, which shows one or the other, that's the list and not another conversation.
    expect(list.closest(".chat-layout")).not.toHaveClass("reading");
  });

  it("closes a guest's automatically opened channel and its overlays when it is deleted", async () => {
    overview.me = person(ME, "Sam", { guest: true });
    overview.conversations = [conversation(GARDEN, { name: "garden" }), conversation(BOOKS, { name: "books" })];
    overview.channels = [];
    pages[GARDEN] = [message(21, ALEX, "Tomatoes?", { conversation: GARDEN, replies: { count: 1, lastAt: null, people: [JO], following: true, unread: 0 } })];
    threads = { 21: [message(22, JO, "Yes please", { conversation: GARDEN, thread: 21 })] };
    await act(async () => {
      render(<Chat guest onSignedOut={() => {}} onAttention={() => {}} />);
    });
    const list = await screen.findByRole("navigation", { name: "Conversations" });
    expect(within(list).getByRole("button", { name: /garden/ })).toHaveAttribute("aria-current", "page");
    // No channel was explicitly selected in this browser.
    fireEvent.click(await screen.findByRole("button", { name: /1 reply/ }));
    expect(await screen.findByText("Yes please")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Details" }));
    expect(await screen.findByRole("dialog")).toBeInTheDocument();

    overview = { ...overview, conversations: overview.conversations.filter((one) => one.id !== GARDEN) };
    await act(async () => answerChanges!({ cursor: 11, conversations: [], list: true, many: false, reset: false }));
    expect(within(list).getByRole("button", { name: /books/ })).toHaveAttribute("aria-current", "page");
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(screen.queryByRole("region", { name: /^Thread in/ })).not.toBeInTheDocument();
  });

  it("lists the threads the person follows, and counts the ones with something new for the sidebar", async () => {
    overview.threads = 2;
    pages[GENERAL][0].replies = { count: 1, lastAt: "2026-12-06T10:05:00Z", people: [JO], following: true, unread: 1 };
    threads[1] = [message(4, JO, "Can I bring dessert?", { thread: 1 })];
    const attention = vi.fn();
    const list = await show(attention);
    expect(attention).toHaveBeenLastCalledWith(8);
    const entry = within(list).getByRole("button", { name: /Threads/ });
    expect(entry).toHaveTextContent("2");
    fireEvent.click(entry);
    const view = await screen.findByRole("region", { name: "Threads" });
    fireEvent.click(await within(view).findByRole("button", { name: /#general/ }));
    expect(await screen.findByRole("region", { name: "Thread in #general" })).toBeInTheDocument();
  });

  it("shows a GIF from GIPHY, asked for by id, while GIFs are on, and only a link to it while they're off", async () => {
    const gif = { id: "abc123", width: 300, height: 200, title: "Dancing cat", user: "giphy" };
    const address = "https://media2.giphy.com/media/abc123/200.webp?cid=1";
    giphy = [{ id: "abc123", images: { fixed_height: { webp: address, width: "300", height: "200" } } }];
    pages[GENERAL].push(message(4, ALEX, "", { gif }));
    // One GIPHY has taken down since.
    pages[GENERAL].push(message(5, JO, "", { gif: { ...gif, id: "gone456", title: "Old meme" } }));
    overview.gifs = { key: "key", rating: "pg" };
    const { unmount } = await act(async () => render(<Chat onSignedOut={() => {}} onAttention={() => {}} />));
    const picture = await waitFor(() => {
      const shown = screen.getAllByRole("img", { name: "Dancing cat" }).find((element) => element.tagName === "IMG");
      expect(shown).toBeDefined();
      return shown!;
    });
    expect(picture).toHaveAttribute("src", address);
    expect(await screen.findByText("Old meme: no longer on GIPHY")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Send a GIF" })).toBeInTheDocument();
    unmount();

    overview.gifs = null;
    giphy = [];
    await show();
    const link = await screen.findByRole("link", { name: "GIF: Dancing cat" });
    expect(link).toHaveAttribute("href", "https://giphy.com/gifs/abc123");
    expect(screen.queryByRole("img", { name: "Dancing cat" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Send a GIF" })).toBeNull();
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

  it("links an address with brackets of its own, but not the ones around it", () => {
    const { container } = render(
      <ChatText
        body={"(See https://en.wikipedia.org/wiki/Mercury_(planet).) Or https://example.com/a_(b)c?d=(e), too"}
        people={people}
        me={ME}
      />,
    );
    expect([...container.querySelectorAll("a")].map((link) => link.getAttribute("href"))).toEqual([
      "https://en.wikipedia.org/wiki/Mercury_(planet)",
      "https://example.com/a_(b)c?d=(e)",
    ]);
  });

  it("turns mentions into names to edit and back again", () => {
    const { text, chosen } = mentionsAsNames(`Hi <@${ALEX}>`, people);
    expect(text).toBe("Hi @Alex");
    expect(namesAsMentions(text, chosen)).toBe(`Hi <@${ALEX}>`);
    // Typed on after the name, it's another name: Alexandra isn't Alex.
    expect(namesAsMentions(`${text}andra`, keepChosen(chosen, text, `${text}andra`))).toBe("Hi @Alexandra");
    // A name nobody chose stays as typed.
    expect(namesAsMentions("Hi @Alex", [])).toBe("Hi @Alex");
  });

  it("sends just the mention that was chosen, as whoever it was", () => {
    const other = "e".repeat(32);
    // Two people called Alex, each chosen once, and the name typed a third time without choosing.
    const chosen = [
      { at: 0, name: "Alex", id: ALEX },
      { at: 10, name: "Alex", id: other },
    ];
    const typed = "@Alex and @Alex, not @Alex";
    expect(namesAsMentions(typed, chosen)).toBe(`<@${ALEX}> and <@${other}>, not @Alex`);
    // Writing before them moves them along; writing into one makes it text again.
    const longer = `Hi ${typed}`;
    expect(namesAsMentions(longer, keepChosen(chosen, typed, longer))).toBe(`Hi <@${ALEX}> and <@${other}>, not @Alex`);
    const into = "@Alex and @Al, not @Alex";
    expect(namesAsMentions(into, keepChosen(chosen, typed, into))).toBe(`<@${ALEX}> and @Al, not @Alex`);
  });

  it("counts new direct messages and mentions for the sidebar", () => {
    expect(needsAttention(overview)).toBe(6);
    // Closed until somebody writes: nothing to open, so nothing to count.
    const closed = conversation("6".repeat(32), { kind: "direct", name: null, people: [ME, ALEX], closed: true, unread: 9 });
    expect(needsAttention({ ...overview, conversations: [...overview.conversations, closed] })).toBe(6);
  });
});
