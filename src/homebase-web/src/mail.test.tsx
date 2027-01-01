import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, waitForElementToBeRemoved, within } from "@testing-library/react";
import App from "./App";
import Mail from "./Mail";
import { noticeFor } from "./Notice";
import MailTools, { MailManyTools } from "./MailTools";
import { EditorState, TextSelection } from "prosemirror-state";
import { breakInSignature, mailSchema, toggleQuote } from "./MailEditor";
import { accountMarks, removalQuestion } from "./mailApi";
import { forgetOutgoing } from "./mailOutbox";
import type {
  MailAccount,
  MailAlias,
  MailConversation,
  MailConversationSummary,
  MailDraftSummary,
  MailKeptDraft,
  MailMailboxes,
} from "./mailApi";

/**
 * Mail in the web app (docs/mail.md, The web app): connecting the first account, the mailboxes and
 * their conversations, reading one in a frame of its own with its pictures only when asked, search,
 * keeping up with the copy through /changes, and disconnecting. What the server answers is stood in
 * for; what the page does with the answer is not.
 */

/** What a request sent: its JSON, read back; or the file itself, for an upload. */
function readBody(body: BodyInit | null | undefined): unknown {
  if (body === undefined || body === null) return undefined;
  if (typeof body !== "string") return body;
  return JSON.parse(body);
}

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

function account(id: string, address: string, fields: Partial<MailAccount> = {}): MailAccount {
  return {
    id,
    address,
    provider: "gmail",
    providerName: "Gmail",
    imap: null,
    smtp: null,
    addedAt: "2026-12-01T00:00:00Z",
    copy: {
      state: "current",
      messages: 2,
      downloaded: 2,
      bytes: 100,
      inTrash: 0,
      problem: null,
      pausedUntil: null,
      checkedAt: null,
    },
    aliases: [],
    ...fields,
  };
}

function summary(id: number, subject: string, fields: Partial<MailConversationSummary> = {}): MailConversationSummary {
  return {
    id,
    account: "a1",
    subject,
    from: ["Bo"],
    snippet: `About ${subject}`,
    messages: 1,
    unread: false,
    flagged: false,
    attachments: false,
    latest: "2026-12-03T09:00:00+00:00",
    labels: [],
    ...fields,
  };
}

const BOXES: MailMailboxes = {
  cursor: 5,
  together: [
    { id: "inbox", name: "Inbox", role: "inbox", unread: 1 },
    { id: "sent", name: "Sent", role: "sent", unread: null },
  ],
  accounts: [
    {
      id: "a1",
      address: "ada@gmail.com",
      connected: true,
      gmail: true,
      mailboxes: [
        { id: "a1:inbox", name: "Inbox", role: "inbox", unread: 1 },
        { id: "a1:label:Travel", name: "Travel", role: null, unread: null },
      ],
    },
  ],
};

const CONVERSATION: MailConversation = {
  id: 1,
  account: "a1",
  subject: "Lunch",
  messages: [
    {
      id: 11,
      account: "a1",
      messageId: "<11@example.test>",
      from: [{ name: "Bo", address: "bo@example.test" }],
      to: [{ name: null, address: "ada@gmail.com" }],
      cc: [],
      replyTo: [],
      deliveredTo: [],
      subject: "Lunch",
      date: "2026-12-03T09:00:00+00:00",
      unread: true,
      flagged: false,
      answered: false,
      labels: [],
      folders: ["INBOX"],
      deletedAt: null,
      downloaded: true,
      text: "Shall we?",
      html: true,
      attachments: [{ part: 2, name: "menu.pdf", type: "application/pdf", size: 2048 }],
      pictures: 2,
    },
  ],
};

/** A draft kept on the host, as the host answers with it. */
const KEPT: MailKeptDraft = {
  id: "d1",
  kind: "reply",
  account: "a1",
  to: ["Bo <bo@example.test>"],
  cc: [],
  bcc: [],
  subject: "Re: Lunch",
  html: "<p>Friday works.</p><blockquote><p>Shall we?</p></blockquote>",
  text: "Friday works.\n\n> Shall we?",
  inReplyTo: 11,
  forward: null,
  answers: "11@example.test",
  attachments: [{ id: "up9", name: "map.png", type: "image/png", size: 2048 }],
  saved: "2026-12-04T10:00:00Z",
  lost: false,
};

let kept: MailDraftSummary[];
let accounts: MailAccount[];
let boxes: MailMailboxes;
let inbox: MailConversationSummary[];
let sent: { method: string; path: string; body?: unknown }[];
let asked: string[];
// The one /changes request waiting, answered when a test says so.
let answerChanges: ((body: unknown) => void) | null;
// Whether Proton Mail Bridge is set up on the host.
let protonReady: boolean;

beforeEach(() => {
  accounts = [account("a1", "ada@gmail.com")];
  boxes = structuredClone(BOXES);
  inbox = [summary(1, "Lunch", { unread: true }), summary(2, "Tickets")];
  sent = [];
  asked = [];
  answerChanges = null;
  protonReady = true;
  kept = [];
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^.*\/api/, "");
    const method = init?.method ?? "GET";
    asked.push(path);
    if (method !== "GET") sent.push({ method, path, body: readBody(init?.body) });
    if (path.startsWith("/mail/changes"))
      return new Promise<Response>((resolve) => {
        answerChanges = (body) => resolve(json(body));
      });
    if (path === "/mail/providers")
      return Promise.resolve(
        json([
          { id: "gmail", name: "Gmail", imap: null, smtp: null, hint: "Gmail wants an app password.", ready: true },
          { id: "proton", name: "Proton Mail", imap: null, smtp: null, hint: "Use Bridge's password.", ready: protonReady },
        ]),
      );
    if (path === "/mail/accounts" && method === "POST") {
      const added = account("a1", "ada@gmail.com");
      accounts = [added];
      return Promise.resolve(json({ account: added, gmail: true, folders: 3 }));
    }
    if (path === "/mail/accounts") return Promise.resolve(json(accounts));
    if (path.startsWith("/mail/accounts/") && method === "DELETE") {
      accounts = [];
      return Promise.resolve(json({ disconnected: true, copyDeleted: false }));
    }
    if (path === "/mail/mailboxes") return Promise.resolve(json(boxes));
    if (path.startsWith("/mail/conversations/1")) return Promise.resolve(json(CONVERSATION));
    if (path.startsWith("/mail/conversations"))
      return Promise.resolve(
        json({ cursor: 5, conversations: /mailbox=(inbox|all)(&|$)/.test(path) ? inbox : [], next: null }),
      );
    if (path.startsWith("/mail/search"))
      return Promise.resolve(json({ cursor: 5, conversations: [summary(2, "Tickets")], next: null }));
    if (path === "/mail/messages/actions") return Promise.resolve(json({ messages: 1 }));
    if (path === "/mail/drafts" && method === "GET") return Promise.resolve(json(kept));
    if (path === "/mail/drafts" && method === "POST") {
      const body = JSON.parse(String(init!.body)) as Partial<MailKeptDraft>;
      return Promise.resolve(json({ ...KEPT, ...body, id: "d1" }));
    }
    if (path.startsWith("/mail/drafts/") && method === "PUT") {
      const body = JSON.parse(String(init!.body)) as Partial<MailKeptDraft>;
      return Promise.resolve(json({ ...KEPT, ...body, id: path.slice("/mail/drafts/".length) }));
    }
    if (path.startsWith("/mail/drafts/") && method === "DELETE") return Promise.resolve(json({ deleted: true }));
    if (path === "/mail/drafts/d1") return Promise.resolve(json(KEPT));
    if (path === "/mail/send")
      return Promise.resolve(json({ account: "a1", messageId: "<sent@gmail.com>", recipients: ["bo@example.test"] }));
    if (path.startsWith("/mail/uploads"))
      return Promise.resolve(json({ id: "up1", name: "notes.txt", type: "text/plain", size: 5 }));
    return Promise.resolve(json({ detail: "Not here." }, 404));
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  // Sends outlive the Mail screen, for as long as the page is open: one test's aren't the next one's.
  forgetOutgoing();
});

async function show() {
  await act(async () => {
    render(<Mail onSignedOut={() => {}} />);
  });
  await screen.findByRole("navigation", { name: "Mailboxes" });
}

/** Mail › Accounts, as the sidebar opens it. */
async function showAccounts() {
  await act(async () => {
    render(<Mail page="accounts" onSignedOut={() => {}} />);
  });
  await screen.findByRole("heading", { name: "Mail accounts" });
}

describe("Mail", () => {
  it("starts by connecting an account, with the service's own words about its password", async () => {
    accounts = [];
    boxes = { cursor: 1, together: [], accounts: [] };
    await act(async () => {
      render(<Mail onSignedOut={() => {}} />);
    });
    expect(await screen.findByRole("heading", { name: "Bring your mail home" })).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("Service"), { target: { value: "gmail" } });
    expect(screen.getByText("Gmail wants an app password.")).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("Email address"), { target: { value: " ada@gmail.com " } });
    fireEvent.change(screen.getByLabelText("Password"), { target: { value: "abcd efgh ijkl mnop" } });
    boxes = structuredClone(BOXES);
    await act(async () => {
      fireEvent.submit(screen.getByLabelText("Password").closest("form")!);
    });

    expect(sent[0]).toEqual({
      method: "POST",
      path: "/mail/accounts",
      body: { address: "ada@gmail.com", password: "abcd efgh ijkl mnop", provider: "gmail" },
    });
    expect(await screen.findByRole("navigation", { name: "Mailboxes" })).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("ada@gmail.com is connected.");
  });

  it("asks for Bridge's own password for Proton Mail, worked out from the address or chosen", async () => {
    accounts = [];
    boxes = { cursor: 1, together: [], accounts: [] };
    await act(async () => {
      render(<Mail onSignedOut={() => {}} />);
    });
    await screen.findByRole("heading", { name: "Bring your mail home" });
    expect(screen.getByLabelText("Password")).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText("Email address"), { target: { value: "ada@pm.me" } });
    expect(screen.getByLabelText("Bridge password")).toHaveAccessibleDescription(
      "The password Proton Mail Bridge shows for this account, not your Proton password. Ask whoever set Bridge up.",
    );

    fireEvent.change(screen.getByLabelText("Email address"), { target: { value: "ada@example.test" } });
    expect(screen.getByLabelText("Password")).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("Service"), { target: { value: "proton" } });
    expect(screen.getByLabelText("Bridge password")).toBeInTheDocument();
  });

  it("says Proton Mail needs Bridge set up first, with the way to it for an administrator", async () => {
    protonReady = false;
    accounts = [];
    boxes = { cursor: 1, together: [], accounts: [] };
    const setUp = vi.fn();
    const { unmount } = render(<Mail onSignedOut={() => {}} onSetUpBridge={setUp} />);
    await screen.findByRole("heading", { name: "Bring your mail home" });

    fireEvent.change(screen.getByLabelText("Email address"), { target: { value: "ada@proton.me" } });
    await screen.findByText(/isn’t set up there yet/);
    expect(screen.queryByLabelText("Bridge password")).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Connect" })).toBeDisabled();
    fireEvent.click(screen.getByRole("button", { name: "Set up Proton Mail Bridge" }));
    expect(setUp).toHaveBeenCalledOnce();
    unmount();

    // Somebody else is told who sets it up, and has nothing to press.
    render(<Mail onSignedOut={() => {}} />);
    await screen.findByRole("heading", { name: "Bring your mail home" });
    fireEvent.change(screen.getByLabelText("Email address"), { target: { value: "ada@proton.me" } });
    await screen.findByText(/An admin can set it up in Settings/);
    expect(screen.queryByRole("button", { name: "Set up Proton Mail Bridge" })).not.toBeInTheDocument();
  });

  it("shows how many messages a conversation has with its people, apart from its date", async () => {
    inbox = [summary(1, "Lunch", { from: ["Bo", "Ada"], messages: 9 }), summary(2, "Tickets")];
    await show();
    const lunch = await screen.findByRole("button", { name: /Lunch/ });
    const count = lunch.querySelector(".mail-row-count");
    // After the names and before the date, in a pill of its own, and said as what it is.
    expect(count?.previousElementSibling).toHaveClass("mail-row-from");
    expect(count?.nextElementSibling?.tagName).toBe("TIME");
    expect(count).toHaveAttribute("title", "9 messages");
    expect(lunch).toHaveAccessibleName(expect.stringMatching(/^Bo, Ada, 9 messages,/));
    // One message is no count at all.
    expect(screen.getByRole("button", { name: /Tickets/ }).querySelector(".mail-row-count")).toBeNull();
  });

  it("lists a mailbox's conversations, and one account's folders and labels under every inbox", async () => {
    await show();
    const nav = screen.getByRole("navigation", { name: "Mailboxes" });
    expect(within(nav).getByRole("button", { name: /Inbox/ })).toHaveAttribute("aria-current", "page");
    // With one account, its inbox is the inbox above: only what's its own is under it.
    expect(within(nav).getAllByRole("button", { name: /Inbox/ })).toHaveLength(1);
    expect(within(nav).getByRole("button", { name: /Travel/ })).toBeInTheDocument();

    const list = screen.getByRole("region", { name: "Conversations" });
    expect(await within(list).findByText("Lunch")).toBeInTheDocument();
    expect(within(list).getByText("Tickets")).toBeInTheDocument();

    await act(async () => {
      within(nav).getByRole("button", { name: /Travel/ }).click();
    });
    expect(asked).toContain("/mail/conversations?mailbox=a1%3Alabel%3ATravel");
    expect(await within(list).findByText("Nothing here.")).toBeInTheDocument();
  });

  it("folds an account's folders away under its address, says what's new in its inbox, and remembers it", async () => {
    boxes.accounts.push({
      id: "a2",
      address: "bo@icloud.com",
      connected: true,
      gmail: false,
      mailboxes: [
        { id: "a2:inbox", name: "Inbox", role: "inbox", unread: 4 },
        { id: "a2:Receipts", name: "Receipts", role: null, unread: null },
      ],
    });
    await show();
    const nav = screen.getByRole("navigation", { name: "Mailboxes" });
    const fold = within(nav).getByRole("button", { name: /bo@icloud\.com/ });
    expect(fold).toHaveAttribute("aria-expanded", "true");
    expect(within(nav).getByRole("button", { name: /Receipts/ })).toBeInTheDocument();

    fireEvent.click(fold);
    expect(fold).toHaveAttribute("aria-expanded", "false");
    expect(within(nav).queryByRole("button", { name: /Receipts/ })).not.toBeInTheDocument();
    expect(within(fold).getByLabelText("4 unread")).toBeInTheDocument();
    // The other account's are where they were.
    expect(within(nav).getByRole("button", { name: /Travel/ })).toBeInTheDocument();

    // Folded still, the next time Mail is opened in this browser.
    cleanup();
    await show();
    const again = within(screen.getByRole("navigation", { name: "Mailboxes" }));
    expect(again.getByRole("button", { name: /bo@icloud\.com/ })).toHaveAttribute("aria-expanded", "false");
    expect(again.queryByRole("button", { name: /Receipts/ })).not.toBeInTheDocument();

    fireEvent.click(again.getByRole("button", { name: /bo@icloud\.com/ }));
    expect(again.getByRole("button", { name: /Receipts/ })).toBeInTheDocument();
    expect(again.getByRole("button", { name: /bo@icloud\.com/ })).not.toHaveTextContent("4");
  });

  it("reads a conversation in a frame of its own, marks it read, and shows pictures only when asked", async () => {
    await show();
    await act(async () => {
      (await screen.findByText("Lunch")).closest("button")!.click();
    });

    const reader = screen.getByRole("region", { name: "Conversation" });
    const frame = await within(reader).findByTitle("Message from Bo");
    expect(frame).toHaveAttribute("src", "/api/mail/messages/11/body");
    expect(frame).toHaveAttribute("sandbox", "allow-same-origin allow-popups allow-popups-to-escape-sandbox");
    expect(within(reader).getByRole("link", { name: /menu\.pdf/ })).toHaveAttribute(
      "href",
      "/api/mail/messages/11/attachments/2",
    );

    await waitFor(() =>
      expect(sent).toContainEqual({
        method: "POST",
        path: "/mail/messages/actions",
        body: { action: "read", conversations: [1] },
      }),
    );
    const list = screen.getByRole("region", { name: "Conversations" });
    await waitFor(() => expect(within(list).getByText("Lunch").closest("button")).not.toHaveClass("unread"));

    expect(within(reader).getByText(/2 pictures from the internet aren’t shown/)).toBeInTheDocument();
    await act(async () => {
      within(reader).getByRole("button", { name: "Show pictures" }).click();
    });
    expect(within(reader).getByTitle("Message from Bo")).toHaveAttribute(
      "src",
      "/api/mail/messages/11/body?pictures=true",
    );
  });

  it("searches every mailbox, and goes back to the mailbox when the search is cleared", async () => {
    await show();
    fireEvent.change(screen.getByRole("searchbox", { name: "Search mail" }), { target: { value: " tickets " } });
    await act(async () => {
      fireEvent.submit(screen.getByRole("search"));
    });
    expect(asked).toContain("/mail/search?q=tickets");
    expect(await screen.findByRole("heading", { name: "Results for “tickets”" })).toBeInTheDocument();

    await act(async () => {
      screen.getByRole("button", { name: "Clear search" }).click();
    });
    expect(await screen.findByRole("heading", { name: "Inbox" })).toBeInTheDocument();
  });

  it("keeps up with the copy as it changes", async () => {
    await show();
    await screen.findByText("Lunch");
    await waitFor(() => expect(answerChanges).not.toBeNull());
    expect(asked).toContain("/mail/changes?since=5&wait=25");

    inbox = [summary(3, "Just arrived", { unread: true, latest: "2026-12-04T09:00:00+00:00" }), ...inbox];
    await act(async () => {
      answerChanges!({ cursor: 9, conversations: [3], many: false, reset: false });
    });
    expect(await screen.findByText("Just arrived")).toBeInTheDocument();
  });

  it("keeps mail that arrived while the first page was still loading", async () => {
    const base = globalThis.fetch;
    let releaseFirst: (() => void) | null = null;
    let lists = 0;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/mail/conversations?")) {
        lists += 1;
        // The page asked for on opening, answered only once a later refresh has landed.
        if (lists === 1) {
          const stale = base(input, init);
          return new Promise<Response>((resolve) => {
            releaseFirst = () => resolve(stale);
          });
        }
      }
      return base(input, init);
    });
    await show();
    await waitFor(() => expect(releaseFirst).not.toBeNull());
    await waitFor(() => expect(answerChanges).not.toBeNull());
    inbox = [summary(3, "Just arrived", { unread: true, latest: "2026-12-04T09:00:00+00:00" }), ...inbox];
    await act(async () => {
      answerChanges!({ cursor: 9, conversations: [3], many: false, reset: false });
    });
    expect(await screen.findByText("Just arrived")).toBeInTheDocument();
    await act(async () => {
      releaseFirst!();
    });
    expect(screen.getByText("Just arrived")).toBeInTheDocument();
  });

  it("shows the conversation opened last, whatever answers late about the one before", async () => {
    const base = globalThis.fetch;
    let lateAnswer: (() => void) | null = null;
    let secondAnswer: (() => void) | null = null;
    let readsOfFirst = 0;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      // The first conversation answers at once when opened, and late when it's read again.
      if (path === "/mail/conversations/1" && ++readsOfFirst > 1)
        return new Promise<Response>((resolve) => {
          lateAnswer = () => resolve(json(CONVERSATION));
        });
      if (path === "/mail/conversations/2")
        return new Promise<Response>((resolve) => {
          secondAnswer = () => resolve(json({ ...CONVERSATION, id: 2, subject: "Tickets", messages: [] }));
        });
      return base(input, init);
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    await act(async () => {
      (await within(list).findByText("Lunch")).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    await within(reader).findByTitle("Message from Bo");
    await waitFor(() => expect(answerChanges).not.toBeNull());

    // The first is read again because it changed; meanwhile the second is opened.
    await act(async () => {
      answerChanges!({ cursor: 9, conversations: [1], many: false, reset: false });
    });
    await waitFor(() => expect(lateAnswer).not.toBeNull());
    await act(async () => {
      within(list).getByText("Tickets").closest("button")!.click();
    });
    // The first's late answer comes before the second's.
    await act(async () => {
      lateAnswer!();
    });
    await waitFor(() => expect(secondAnswer).not.toBeNull());
    await act(async () => {
      secondAnswer!();
    });
    expect(await within(reader).findByRole("heading", { name: "Tickets" })).toBeInTheDocument();
    expect(within(reader).queryByRole("heading", { name: "Lunch" })).not.toBeInTheDocument();
  });

  it("asks for the next page as the end comes near, and keeps it when the top is read again, ties included", async () => {
    const base = globalThis.fetch;
    const same = "2026-12-03T09:00:00+00:00";
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/mail/conversations?")) asked.push(path);
      // The host's order: newest first, then by id. The second page starts with the same time the first ends with.
      if (path === "/mail/conversations?mailbox=inbox")
        return Promise.resolve(
          json({ cursor: 5, conversations: [summary(5, "Five", { latest: same }), summary(4, "Four", { latest: same })], next: "p2" }),
        );
      if (path === "/mail/conversations?mailbox=inbox&before=p2")
        return Promise.resolve(json({ cursor: 5, conversations: [summary(3, "Three", { latest: same })], next: "p3" }));
      if (path === "/mail/conversations?mailbox=inbox&before=p3")
        return Promise.resolve(json({ cursor: 5, conversations: [], next: null }));
      return base(input, init);
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    // Nobody has to ask: the end of what's loaded is in sight.
    expect(await within(list).findByText("Three")).toBeInTheDocument();
    await waitFor(() => expect(asked).toContain("/mail/conversations?mailbox=inbox&before=p3"));

    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 9, conversations: [5], many: false, reset: false });
    });
    await waitFor(() => expect(asked.filter((path) => path === "/mail/conversations?mailbox=inbox")).toHaveLength(2));
    // The second page is still there after the first is read again, so it isn't asked for twice.
    expect(within(list).getByText("Three")).toBeInTheDocument();
    expect(asked.filter((path) => path.endsWith("before=p2"))).toHaveLength(1);
  });

  it("catches up on what changed further down than the first page", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/mail/conversations?")) asked.push(path);
      if (path === "/mail/conversations?mailbox=inbox")
        return Promise.resolve(
          json({ cursor: 5, conversations: [summary(5, "Five", { latest: "2026-12-05T09:00:00+00:00" })], next: "p2" }),
        );
      if (path === "/mail/conversations?mailbox=inbox&before=p2")
        return Promise.resolve(
          json({
            cursor: 5,
            conversations: [
              summary(3, "Three", { unread: true, latest: "2026-12-03T09:00:00+00:00" }),
              summary(2, "Two", { latest: "2026-12-02T09:00:00+00:00" }),
            ],
            next: null,
          }),
        );
      // Of what changed: Three is read now, Two was archived elsewhere, and Four came into the inbox.
      if (path.startsWith("/mail/conversations?mailbox=inbox&ids="))
        return Promise.resolve(
          json({
            cursor: 9,
            conversations: [
              summary(4, "Four", { latest: "2026-12-04T09:00:00+00:00" }),
              summary(3, "Three", { unread: false, latest: "2026-12-03T09:00:00+00:00" }),
            ],
            next: null,
          }),
        );
      return base(input, init);
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    expect(await within(list).findByText("Two")).toBeInTheDocument();
    expect(within(list).getByText("Three").closest("button")).toHaveClass("unread");

    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 9, conversations: [4, 3, 2], many: false, reset: false });
    });
    await waitFor(() => expect(within(list).queryByText("Two")).not.toBeInTheDocument());
    expect(asked).toContain("/mail/conversations?mailbox=inbox&ids=4%2C3%2C2");
    expect(within(list).getByText("Three").closest("button")).not.toHaveClass("unread");
    const order = within(list).getAllByRole("button").map((row) => row.querySelector(".mail-row-subject")?.textContent);
    expect(order).toEqual(["Five", "Four", "Three"]);
  });

  it("has a way back from a conversation that didn't open", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations/2")
        return Promise.resolve(json({ detail: "Uncloud couldn’t read that conversation just now." }, 500));
      return base(input, init);
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    await act(async () => {
      (await within(list).findByText("Tickets")).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    expect(await screen.findByRole("alert")).toHaveTextContent("Uncloud couldn’t read that conversation just now.");
    await act(async () => {
      within(reader).getByRole("button", { name: "Back" }).click();
    });
    expect(within(reader).getByText("Choose a conversation to read it.")).toBeInTheDocument();
  });

  it("keeps somebody's place in the list when Refresh reads it again, and goes to the top when it's started afresh", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations?mailbox=inbox")
        return Promise.resolve(json({ cursor: 5, conversations: [summary(5, "Five")], next: "p2" }));
      if (path === "/mail/conversations?mailbox=inbox&before=p2")
        return Promise.resolve(json({ cursor: 5, conversations: [summary(3, "Three")], next: null }));
      return base(input, init);
    });
    const scrolled = vi.spyOn(window, "scrollTo").mockImplementation(() => {});
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    expect(await within(list).findByText("Three")).toBeInTheDocument();
    scrolled.mockClear();

    await act(async () => {
      screen.getByRole("button", { name: "Refresh" }).click();
    });
    expect(within(list).getByText("Three")).toBeInTheDocument();
    expect(scrolled).not.toHaveBeenCalled();

    // The copy's record started again: what's shown means nothing now, and the list is its first page.
    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 1, conversations: [], many: false, reset: true });
    });
    await waitFor(() => expect(scrolled).toHaveBeenCalledWith({ top: 0 }));
  });

  it("keeps what's being read in place when mail comes in above it", async () => {
    inbox = Array.from({ length: 30 }, (_, at) =>
      summary(30 - at, `Number ${30 - at}`, { latest: new Date(Date.UTC(2026, 10, 30 - at)).toISOString() }),
    );
    // A window scrolled down the list, and rows a hundred pixels tall: what a browser would lay out.
    // The window moves when it's told to, by the list or by what places its rows.
    let y = 1500;
    const scrollY = Object.getOwnPropertyDescriptor(window, "scrollY");
    Object.defineProperty(window, "scrollY", { configurable: true, get: () => y });
    const rect = HTMLElement.prototype.getBoundingClientRect;
    HTMLElement.prototype.getBoundingClientRect = function (this: HTMLElement) {
      if (this.matches("ul.mail-rows")) return new DOMRect(0, 200 - window.scrollY, 400, 3000);
      return rect.call(this);
    };
    const height = Object.getOwnPropertyDescriptor(HTMLElement.prototype, "offsetHeight")!;
    Object.defineProperty(HTMLElement.prototype, "offsetHeight", {
      configurable: true,
      get(this: HTMLElement) {
        return this.matches("ul.mail-rows > li") ? 100 : 0;
      },
    });
    const moved = vi.spyOn(window, "scrollBy").mockImplementation(((_: number, by: number) => {
      y += by;
    }) as typeof window.scrollBy);
    vi.spyOn(window, "scrollTo").mockImplementation(((to: ScrollToOptions | number, top?: number) => {
      y = typeof to === "number" ? top! : (to.top ?? y);
    }) as typeof window.scrollTo);
    try {
      await show();
      const list = screen.getByRole("region", { name: "Conversations" });
      // Where a row is in the window: the list starts 200px down the page, and places each row in it.
      const inWindow = (subject: string) => {
        const row = within(list).getByText(subject).closest("li")!;
        return 200 - y + Number.parseFloat(/translateY\((-?[\d.]+)px\)/.exec(row.style.transform)![1]);
      };
      await within(list).findByText("Number 20");
      await waitFor(() => expect(answerChanges).not.toBeNull());
      const reading = inWindow("Number 15");
      moved.mockClear();
      inbox = [summary(31, "Just arrived", { latest: "2026-12-04T09:00:00.000Z" }), ...inbox];
      await act(async () => {
        answerChanges!({ cursor: 9, conversations: [31], many: false, reset: false });
      });
      // The new row is above what's being read, which stays where it was in the window.
      await waitFor(() => expect(moved).toHaveBeenCalled());
      expect(inWindow("Number 15")).toBe(reading);
    } finally {
      HTMLElement.prototype.getBoundingClientRect = rect;
      Object.defineProperty(HTMLElement.prototype, "offsetHeight", height);
      if (scrollY) Object.defineProperty(window, "scrollY", scrollY);
      else delete (window as { scrollY?: number }).scrollY;
    }
  });

  it("puts a phone back at the row it was at, though mail came in above it while reading", async () => {
    inbox = Array.from({ length: 30 }, (_, at) =>
      summary(30 - at, `Number ${30 - at}`, { latest: new Date(Date.UTC(2026, 10, 30 - at)).toISOString() }),
    );
    vi.stubGlobal(
      "matchMedia",
      (query: string) =>
        ({
          matches: query.includes("max-width: 820px"),
          media: query,
          onchange: null,
          addListener: () => {},
          removeListener: () => {},
          addEventListener: () => {},
          removeEventListener: () => {},
          dispatchEvent: () => false,
        }) as MediaQueryList,
    );
    let scrollY = 1500;
    const descriptor = Object.getOwnPropertyDescriptor(window, "scrollY");
    Object.defineProperty(window, "scrollY", { configurable: true, get: () => scrollY });
    const rect = HTMLElement.prototype.getBoundingClientRect;
    HTMLElement.prototype.getBoundingClientRect = function (this: HTMLElement) {
      if (this.matches("ul.mail-rows")) return new DOMRect(0, 200 - window.scrollY, 400, 3000);
      return rect.call(this);
    };
    const height = Object.getOwnPropertyDescriptor(HTMLElement.prototype, "offsetHeight")!;
    Object.defineProperty(HTMLElement.prototype, "offsetHeight", {
      configurable: true,
      get(this: HTMLElement) {
        return this.matches("ul.mail-rows > li") ? 100 : 0;
      },
    });
    const scrolledTo: number[] = [];
    vi.spyOn(window, "scrollTo").mockImplementation(((options?: ScrollToOptions) => {
      scrolledTo.push(options?.top ?? 0);
    }) as typeof window.scrollTo);
    vi.spyOn(window, "scrollBy").mockImplementation(() => {});
    vi.spyOn(window, "requestAnimationFrame").mockImplementation((callback) => {
      callback(0);
      return 0;
    });
    try {
      await show();
      const list = screen.getByRole("region", { name: "Conversations" });
      await within(list).findByText("Number 20");
      // The row at the top of the window, under the header: rows start at 200, each 100 tall.
      const top = within(list).getAllByRole("button").find((row) => row.textContent?.includes("Number 17"))!;
      await act(async () => {
        top.click();
      });
      // The conversation is read from the top of the page.
      scrollY = 0;
      await act(async () => {
        window.dispatchEvent(new Event("scroll"));
      });
      await waitFor(() => expect(answerChanges).not.toBeNull());
      inbox = [summary(31, "Just arrived", { latest: "2026-12-04T09:00:00.000Z" }), ...inbox];
      await act(async () => {
        answerChanges!({ cursor: 9, conversations: [31], many: false, reset: false });
      });
      await within(list).findByText("Just arrived");
      // A moment for it to be measured, as there would be before anybody tapped Back.
      await act(async () => {
        await new Promise((resolve) => setTimeout(resolve, 50));
      });
      scrolledTo.length = 0;
      await act(async () => {
        screen.getAllByRole("button", { name: "Back" })[0].click();
      });
      // A row further down than it was, by about the row that came in above it (part estimated, as
      // rows not drawn yet are); where the window was, 1500, would be a row short.
      expect(scrolledTo.at(-1)).toBeGreaterThanOrEqual(1590);
      expect(scrolledTo.at(-1)).toBeLessThanOrEqual(1610);
    } finally {
      HTMLElement.prototype.getBoundingClientRect = rect;
      Object.defineProperty(HTMLElement.prototype, "offsetHeight", height);
      if (descriptor) Object.defineProperty(window, "scrollY", descriptor);
      else delete (window as { scrollY?: number }).scrollY;
    }
  });

  it("asks again for a page that didn't come only when told to", async () => {
    const base = globalThis.fetch;
    let broken = true;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/mail/conversations?")) asked.push(path);
      if (path === "/mail/conversations?mailbox=inbox")
        return Promise.resolve(json({ cursor: 5, conversations: [summary(5, "Five")], next: "p2" }));
      if (path === "/mail/conversations?mailbox=inbox&before=p2")
        return Promise.resolve(
          broken
            ? json({ detail: "Uncloud couldn’t read your mail just now." }, 500)
            : json({ cursor: 5, conversations: [summary(4, "Four")], next: null }),
        );
      return base(input, init);
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    const again = await within(list).findByRole("button", { name: "Try again" });
    expect(screen.getByRole("alert")).toHaveTextContent("Uncloud couldn’t read your mail just now.");
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 50));
    });
    expect(asked.filter((path) => path.endsWith("before=p2"))).toHaveLength(1);

    broken = false;
    await act(async () => {
      again.click();
    });
    expect(await within(list).findByText("Four")).toBeInTheDocument();
  });

  it("shows one account at a time beside the list, and connecting another in its place", async () => {
    accounts = [account("a1", "ada@gmail.com"), account("a2", "ada@zoho.example", { providerName: "Zoho Mail" })];
    await showAccounts();
    const list = screen.getByRole("navigation", { name: "Mail accounts" });
    expect(screen.getByRole("heading", { level: 2, name: "ada@gmail.com" })).toBeInTheDocument();
    expect(within(list).getByRole("button", { name: /ada@gmail\.com/ })).toHaveAttribute("aria-current", "true");

    await act(async () => within(list).getByRole("button", { name: /ada@zoho\.example/ }).click());
    expect(screen.getByRole("heading", { level: 2, name: "ada@zoho.example" })).toBeInTheDocument();
    expect(screen.queryByRole("heading", { level: 2, name: "ada@gmail.com" })).not.toBeInTheDocument();
    for (const section of ["Addresses and signatures", "Color", "Removing mail"])
      expect(screen.getByRole("heading", { level: 3, name: section })).toBeInTheDocument();

    await act(async () => within(list).getByRole("button", { name: "Connect account" }).click());
    expect(screen.getByRole("heading", { level: 2, name: "Connect an account" })).toBeInTheDocument();
    expect(screen.getByLabelText("Email address")).toBeInTheDocument();
    expect(screen.queryByRole("heading", { level: 2, name: "ada@zoho.example" })).not.toBeInTheDocument();
  });

  it("disconnects an account and keeps its copy unless told to delete it", async () => {
    await showAccounts();
    // Yes to disconnecting; anything but yes to deleting the copy keeps it.
    vi.spyOn(window, "confirm").mockReturnValueOnce(true).mockReturnValueOnce(false);
    await act(async () => {
      screen.getByRole("button", { name: "Disconnect ada@gmail.com" }).click();
    });
    expect(sent).toContainEqual({ method: "DELETE", path: "/mail/accounts/a1?keep=true", body: undefined });
    expect(screen.getByRole("status")).toHaveTextContent("ada@gmail.com is disconnected. Its mail is still here.");
  });

  it("marks each account with the color chosen for it, and keeps that on the host", async () => {
    accounts = [{ ...account("a1", "ada@gmail.com"), color: "blue" }];
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path !== "/mail/accounts/a1" || init?.method !== "PATCH") return base(input, init);
      const body = readBody(init.body) as { color: MailAccount["color"] };
      sent.push({ method: "PATCH", path, body });
      accounts = [{ ...accounts[0], color: body.color }];
      return Promise.resolve(json(accounts[0]));
    });
    await showAccounts();
    const colors = screen.getByRole("group", { name: "Color" });
    expect(within(colors).getAllByRole("radio")).toHaveLength(8);
    expect(within(colors).getByRole("radio", { name: "Blue" })).toBeChecked();

    await act(async () => {
      fireEvent.click(within(colors).getByRole("radio", { name: "Teal" }));
    });
    expect(sent).toContainEqual({ method: "PATCH", path: "/mail/accounts/a1", body: { color: "teal" } });
    expect(within(colors).getByRole("radio", { name: "Teal" })).toBeChecked();
    expect(within(colors).getByText("Teal")).toBeInTheDocument();
    // The account's own mark, in the list and beside its address, is the one chosen.
    expect(document.querySelector(".mail-account-head > .account-mark")).toHaveClass("m5");
    expect(document.querySelector(".mail-accounts-nav-item > .account-mark")).toHaveClass("m5");
  });

  it("saves colors picked quickly one at a time, so the host ends with the newest", async () => {
    accounts = [{ ...account("a1", "ada@gmail.com"), color: "blue" }];
    const base = globalThis.fetch;
    const answers: ((response: Response) => void)[] = [];
    const asked: string[] = [];
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path !== "/mail/accounts/a1" || init?.method !== "PATCH") return base(input, init);
      const { color } = readBody(init.body) as { color: NonNullable<MailAccount["color"]> };
      asked.push(color);
      return new Promise<Response>((resolve) => {
        answers.push(resolve);
      }).then((response) => {
        if (response.ok) accounts = [{ ...accounts[0], color }];
        return response;
      });
    });
    await showAccounts();
    const colors = screen.getByRole("group", { name: "Color" });
    await act(async () => {
      fireEvent.click(within(colors).getByRole("radio", { name: "Teal" }));
    });
    // Two more while Teal is still on its way: neither is sent yet, and the newest is shown.
    await act(async () => {
      fireEvent.click(within(colors).getByRole("radio", { name: "Pink" }));
    });
    await act(async () => {
      fireEvent.click(within(colors).getByRole("radio", { name: "Amber" }));
    });
    expect(asked).toEqual(["teal"]);
    expect(within(colors).getByRole("radio", { name: "Amber" })).toBeChecked();

    // Teal refused, late: Amber is still what's shown, and it's sent next; Pink never is.
    await act(async () => {
      answers[0](json({ detail: "Not now." }, 409));
    });
    expect(asked).toEqual(["teal", "amber"]);
    expect(within(colors).getByRole("radio", { name: "Amber" })).toBeChecked();
    await act(async () => {
      answers[1](json({ ...accounts[0], color: "amber" }));
    });
    expect(within(colors).getByRole("radio", { name: "Amber" })).toBeChecked();
    expect(within(colors).queryByRole("alert")).toBeNull();
  });

  it("keeps a color just chosen when a list read earlier arrives afterwards", async () => {
    accounts = [{ ...account("a1", "ada@gmail.com"), color: "blue" }];
    await showAccounts();
    const base = globalThis.fetch;
    let releaseList: (response: Response) => void = () => {};
    const held = new Promise<Response>((resolve) => {
      releaseList = resolve;
    });
    let holding = false;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/accounts/a1" && init?.method === "PATCH") {
        const { color } = readBody(init.body) as { color: NonNullable<MailAccount["color"]> };
        return Promise.resolve(json({ ...accounts[0], color }));
      }
      if (holding && path === "/mail/accounts" && (init?.method ?? "GET") === "GET") return held;
      return base(input, init);
    });

    // Mail changed, so the accounts are read again, and that read is still out when the color is chosen.
    holding = true;
    await act(async () => {
      answerChanges!({ cursor: 6, conversations: [1], many: false, reset: false });
    });
    const colors = screen.getByRole("group", { name: "Color" });
    await act(async () => {
      fireEvent.click(within(colors).getByRole("radio", { name: "Teal" }));
    });
    expect(within(colors).getByRole("radio", { name: "Teal" })).toBeChecked();

    holding = false;
    await act(async () => {
      releaseList(json([{ ...accounts[0], color: "blue" }]));
    });
    expect(within(colors).getByRole("radio", { name: "Teal" })).toBeChecked();
  });

  it("puts an account's color back if the host won't keep it", async () => {
    accounts = [{ ...account("a1", "ada@gmail.com"), color: "green" }];
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path !== "/mail/accounts/a1" || init?.method !== "PATCH") return base(input, init);
      return Promise.resolve(json({ detail: "Choose one of these colors." }, 400));
    });
    await showAccounts();
    const colors = screen.getByRole("group", { name: "Color" });
    await act(async () => {
      fireEvent.click(within(colors).getByRole("radio", { name: "Pink" }));
    });
    expect(within(colors).getByRole("radio", { name: "Green" })).toBeChecked();
    expect(within(colors).getByRole("alert")).toHaveTextContent("Choose one of these colors.");
  });

  it("adds an address to send as, and shows it checked, checked again and removed", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      const method = init?.method ?? "GET";
      if (!path.startsWith("/mail/accounts/a1/aliases")) return base(input, init);
      sent.push({ method, path, body: readBody(init?.body) });
      if (method === "POST" && path.endsWith("/aliases")) {
        const added = { address: "desk@ada.example", name: "Ada's desk", state: "checking" as const, detail: null, checkedAt: null };
        accounts = [{ ...accounts[0], aliases: [added] }];
        return Promise.resolve(json(added));
      }
      if (method === "POST") {
        accounts = [{ ...accounts[0], aliases: [{ ...accounts[0].aliases[0], state: "checking" }] }];
        return Promise.resolve(json(accounts[0].aliases[0]));
      }
      accounts = [{ ...accounts[0], aliases: [] }];
      return Promise.resolve(json({ removed: true }));
    });
    const every = vi.spyOn(window, "setInterval");
    await showAccounts();
    await act(async () => {
      screen.getByRole("button", { name: "Add address" }).click();
    });
    fireEvent.change(screen.getByLabelText("Address to send as"), { target: { value: " desk@ada.example " } });
    fireEvent.change(screen.getByLabelText("Name to send it under"), { target: { value: "Ada's desk" } });
    await act(async () => {
      screen.getByRole("button", { name: "Add" }).click();
    });
    expect(sent).toContainEqual({
      method: "POST",
      path: "/mail/accounts/a1/aliases",
      body: { address: "desk@ada.example", name: "Ada's desk" },
    });
    expect(screen.getByRole("status")).toHaveTextContent(
      "Checking that Uncloud can send as desk@ada.example. It’ll send a test message from it to ada@gmail.com, then delete it.",
    );
    // Its row, opened, says how it stands.
    const aliases = await screen.findByRole("list", { name: "Addresses ada@gmail.com sends as" });
    expect(await within(aliases).findByText("Ada's desk <desk@ada.example>")).toBeInTheDocument();
    expect(within(aliases).getByText("Checking")).toHaveClass("mail-pill");
    expect(within(aliases).getByText("Checking…")).toBeInTheDocument();
    expect(within(aliases).getByRole("button", { name: "Check desk@ada.example again" })).toBeDisabled();

    // Asked again every few seconds while it's being checked, which is how what it found arrives.
    const poll = every.mock.calls.find(([, delay]) => delay === 3000);
    expect(poll).toBeDefined();
    accounts = [{ ...accounts[0], aliases: [{ ...accounts[0].aliases[0], state: "works", checkedAt: "2026-12-04T10:00:00Z" }] }];
    await act(async () => {
      (poll![0] as () => void)();
    });
    expect(await within(aliases).findByText("Sends as this")).toBeInTheDocument();

    await act(async () => {
      within(aliases).getByRole("button", { name: "Check desk@ada.example again" }).click();
    });
    expect(sent).toContainEqual({ method: "POST", path: "/mail/accounts/a1/aliases/desk%40ada.example/check", body: undefined });
    expect(await within(aliases).findByText("Checking…")).toBeInTheDocument();

    await act(async () => {
      within(aliases).getByRole("button", { name: "Stop sending as desk@ada.example" }).click();
    });
    expect(sent).toContainEqual({ method: "DELETE", path: "/mail/accounts/a1/aliases/desk%40ada.example", body: undefined });
    expect(screen.getByRole("status")).toHaveTextContent("ada@gmail.com no longer sends as desk@ada.example here.");
    await waitFor(() => expect(within(aliases).queryByText("Ada's desk <desk@ada.example>")).not.toBeInTheDocument());
  });

  it("says what a check found when an address doesn't work, and why one can't be added", async () => {
    accounts = [
      account("a1", "ada@gmail.com", {
        aliases: [
          {
            address: "desk@ada.example",
            name: null,
            state: "rewritten",
            detail: "Gmail sent it from ada@gmail.com instead. Add desk@ada.example in Gmail’s settings, under Accounts, “Send mail as”, then check again.",
            checkedAt: "2026-12-04T10:00:00Z",
          },
        ],
      }),
    ];
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/accounts/a1/aliases")
        return Promise.resolve(json({ detail: "ada@gmail.com is this account’s own address, which it sends as already." }, 400));
      return base(input, init);
    });
    await showAccounts();
    const aliases = screen.getByRole("list", { name: "Addresses ada@gmail.com sends as" });
    expect(within(aliases).getByText("Not working")).toHaveClass("problem");
    await act(async () => within(aliases).getByRole("button", { name: /^desk@ada\.example/ }).click());
    expect(within(aliases).getByText("Gmail sends as ada@gmail.com instead")).toHaveClass("mail-copy-problem");
    expect(within(aliases).getByText(/under Accounts, “Send mail as”/)).toBeInTheDocument();

    await act(async () => {
      screen.getByRole("button", { name: "Add address" }).click();
    });
    fireEvent.change(screen.getByLabelText("Address to send as"), { target: { value: "ada@gmail.com" } });
    await act(async () => {
      screen.getByRole("button", { name: "Add" }).click();
    });
    expect(await screen.findByText("ada@gmail.com is this account’s own address, which it sends as already.")).toBeInTheDocument();
    // The form stays, with what was typed, to put right.
    expect(screen.getByLabelText("Address to send as")).toHaveValue("ada@gmail.com");
  });

  it("deletes an account's copy only when told to", async () => {
    await showAccounts();
    vi.spyOn(window, "confirm").mockReturnValueOnce(true).mockReturnValueOnce(true);
    await act(async () => {
      screen.getByRole("button", { name: "Disconnect ada@gmail.com" }).click();
    });
    expect(sent).toContainEqual({ method: "DELETE", path: "/mail/accounts/a1?keep=false", body: undefined });
    expect(screen.getByRole("status")).toHaveTextContent("ada@gmail.com is disconnected, and its mail was deleted from here.");
  });

  it("keeps a newer refresh when an older one answers afterwards", async () => {
    const base = globalThis.fetch;
    let releaseOlder: (() => void) | null = null;
    let lists = 0;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations?mailbox=inbox") {
        lists += 1;
        // The refresh a change asked for, answered only after Refresh has replaced the list.
        if (lists === 2)
          return new Promise<Response>((resolve) => {
            releaseOlder = () =>
              resolve(
                json({
                  cursor: 8,
                  conversations: [summary(1, "Lunch", { unread: true }), summary(2, "Tickets")],
                  next: null,
                }),
              );
          });
        if (lists >= 3) return Promise.resolve(json({ cursor: 9, conversations: [summary(2, "Tickets")], next: null }));
      }
      return base(input, init);
    });
    await show();
    await screen.findByText("Lunch");
    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 8, conversations: [1], many: false, reset: false });
    });
    await waitFor(() => expect(releaseOlder).not.toBeNull());
    await act(async () => {
      screen.getByRole("button", { name: "Refresh" }).click();
    });
    await waitFor(() => expect(screen.queryByText("Lunch")).not.toBeInTheDocument());
    await act(async () => {
      releaseOlder!();
    });
    expect(screen.queryByText("Lunch")).not.toBeInTheDocument();
    expect(screen.getByText("Tickets")).toBeInTheDocument();
  });

  it("doesn't append a page that was asked for before the list was read again", async () => {
    const base = globalThis.fetch;
    let releasePage: (() => void) | null = null;
    let lists = 0;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/mail/conversations?")) asked.push(path);
      if (path === "/mail/conversations?mailbox=inbox&before=p2")
        return new Promise<Response>((resolve) => {
          releasePage = () => resolve(json({ cursor: 5, conversations: [summary(4, "Old")], next: null }));
        });
      if (path === "/mail/conversations?mailbox=inbox") {
        lists += 1;
        if (lists === 1)
          return Promise.resolve(json({ cursor: 5, conversations: [summary(5, "Five")], next: "p2" }));
        return Promise.resolve(json({ cursor: 9, conversations: [summary(9, "Six")], next: null }));
      }
      return base(input, init);
    });
    await show();
    await screen.findByText("Five");
    await waitFor(() => expect(releasePage).not.toBeNull());
    await act(async () => {
      screen.getByRole("button", { name: "Refresh" }).click();
    });
    expect(await screen.findByText("Six")).toBeInTheDocument();
    await act(async () => {
      releasePage!();
    });
    expect(screen.queryByText("Old")).not.toBeInTheDocument();
    expect(screen.queryByText("Five")).not.toBeInTheDocument();
  });

  it("reads again what's already shown when more changed than are named", async () => {
    const base = globalThis.fetch;
    let caughtUp = false;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations?mailbox=inbox")
        return Promise.resolve(
          json({ cursor: 5, conversations: [summary(5, "Five", { latest: "2026-12-05T09:00:00+00:00" })], next: "p2" }),
        );
      if (path === "/mail/conversations?mailbox=inbox&before=p2")
        return Promise.resolve(
          json({
            cursor: 5,
            conversations: caughtUp
              ? [summary(3, "Three", { unread: false, latest: "2026-12-03T09:00:00+00:00" })]
              : [
                  summary(3, "Three", { unread: true, latest: "2026-12-03T09:00:00+00:00" }),
                  summary(2, "Two", { latest: "2026-12-02T09:00:00+00:00" }),
                ],
            next: null,
          }),
        );
      return base(input, init);
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    expect(await within(list).findByText("Two")).toBeInTheDocument();
    expect(within(list).getByText("Three").closest("button")).toHaveClass("unread");

    await waitFor(() => expect(answerChanges).not.toBeNull());
    caughtUp = true;
    await act(async () => {
      answerChanges!({ cursor: 9, conversations: [], many: true, reset: false });
    });
    // As far as was shown, read again in order: Two has gone, and Three is caught up where it was.
    await waitFor(() => expect(within(list).queryByText("Two")).not.toBeInTheDocument());
    expect(within(list).getByText("Five")).toBeInTheDocument();
    expect(within(list).getByText("Three").closest("button")).not.toHaveClass("unread");
  });

  it("puts a phone back where the list was, once the page is tall enough", async () => {
    vi.stubGlobal(
      "matchMedia",
      (query: string) =>
        ({
          matches: query.includes("max-width: 820px"),
          media: query,
          onchange: null,
          addListener: () => {},
          removeListener: () => {},
          addEventListener: () => {},
          removeEventListener: () => {},
          dispatchEvent: () => false,
        }) as MediaQueryList,
    );
    const scrolled: number[] = [];
    vi.spyOn(window, "scrollTo").mockImplementation(((options?: ScrollToOptions) => {
      if (options && typeof options.top === "number") scrolled.push(options.top);
    }) as typeof window.scrollTo);
    const scrollY = Object.getOwnPropertyDescriptor(window, "scrollY");
    const scrollHeight = Object.getOwnPropertyDescriptor(document.documentElement, "scrollHeight");
    const innerHeight = Object.getOwnPropertyDescriptor(window, "innerHeight");
    Object.defineProperty(window, "scrollY", { configurable: true, get: () => 640 });
    Object.defineProperty(window, "innerHeight", { configurable: true, get: () => 800 });
    let height = 100;
    Object.defineProperty(document.documentElement, "scrollHeight", { configurable: true, get: () => height });
    const frames: FrameRequestCallback[] = [];
    try {
      await show();
      const list = screen.getByRole("region", { name: "Conversations" });
      await act(async () => {
        (await within(list).findByText("Lunch")).closest("button")!.click();
      });
      expect(scrolled).toContain(0);
      vi.stubGlobal("requestAnimationFrame", (callback: FrameRequestCallback) => {
        frames.push(callback);
        return frames.length;
      });
      scrolled.length = 0;
      const reader = screen.getByRole("region", { name: "Conversation" });
      await act(async () => {
        within(reader).getByRole("button", { name: "Back" }).click();
      });
      // Still too short to be where the list was: scrolling waits for the rows to be measured.
      expect(scrolled).not.toContain(640);
      await act(async () => {
        frames.shift()?.(0);
      });
      expect(scrolled).not.toContain(640);
      height = 4000;
      await act(async () => {
        frames.shift()?.(0);
      });
      expect(scrolled).toContain(640);
    } finally {
      if (scrollY) Object.defineProperty(window, "scrollY", scrollY);
      else delete (window as { scrollY?: number }).scrollY;
      if (scrollHeight) Object.defineProperty(document.documentElement, "scrollHeight", scrollHeight);
      if (innerHeight) Object.defineProperty(window, "innerHeight", innerHeight);
    }
  });

  it("shows the latest reading of a conversation, whatever order the readings answer in", async () => {
    const base = globalThis.fetch;
    let readsOfFirst = 0;
    let olderAnswer: (() => void) | null = null;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations/1") {
        readsOfFirst += 1;
        // Opening answers at once; the next reading answers late, after the one asked for after it.
        if (readsOfFirst === 2)
          return new Promise<Response>((resolve) => {
            olderAnswer = () => resolve(json(CONVERSATION));
          });
        if (readsOfFirst >= 3) return Promise.resolve(json({ ...CONVERSATION, subject: "Lunch, moved to Saturday" }));
      }
      return base(input, init);
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    await act(async () => {
      (await within(list).findByText("Lunch")).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    await within(reader).findByTitle("Message from Bo");
    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 9, conversations: [1], many: false, reset: false });
    });
    await waitFor(() => expect(olderAnswer).not.toBeNull());
    await act(async () => {
      screen.getByRole("button", { name: "Refresh" }).click();
    });
    expect(await within(reader).findByRole("heading", { name: "Lunch, moved to Saturday" })).toBeInTheDocument();
    await act(async () => {
      olderAnswer!();
    });
    expect(within(reader).getByRole("heading", { name: "Lunch, moved to Saturday" })).toBeInTheDocument();
  });
});

describe("Acting on a conversation", () => {
  async function open(subject = "Lunch") {
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    await act(async () => {
      (await within(list).findByText(subject)).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    await within(reader).findByRole("heading", { name: CONVERSATION.subject! });
    return { list, reader, tools: within(reader).getByRole("toolbar", { name: "Conversation" }) };
  }

  it("archives it: gone from the list, closed, and said so", async () => {
    const { list, reader, tools } = await open();
    await act(async () => {
      within(tools).getByRole("button", { name: "Archive" }).click();
    });
    expect(sent).toContainEqual({ method: "POST", path: "/mail/messages/actions", body: { action: "archive", conversations: [1] } });
    expect(within(list).queryByText("Lunch")).not.toBeInTheDocument();
    expect(within(reader).getByText("Choose a conversation to read it.")).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("Archived.");
  });

  it("says what was done for a few seconds, longer while it's pointed at, and goes on its own", async () => {
    const { tools } = await open();
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout"] });
    try {
      await act(async () => {
        within(tools).getByRole("button", { name: "Archive" }).click();
      });
      const notice = screen.getByRole("status");
      expect(notice).toHaveTextContent("Archived.");
      fireEvent.mouseEnter(notice);
      act(() => {
        vi.advanceTimersByTime(noticeFor("Archived.") * 2);
      });
      expect(screen.getByRole("status")).toHaveTextContent("Archived.");
      fireEvent.mouseLeave(notice);
      act(() => {
        vi.advanceTimersByTime(noticeFor("Archived."));
      });
      expect(screen.queryByRole("status")).not.toBeInTheDocument();
    } finally {
      vi.useRealTimers();
    }
  });

  it("lets what was done go sooner on ×", async () => {
    const { tools } = await open();
    await act(async () => {
      within(tools).getByRole("button", { name: "Archive" }).click();
    });
    fireEvent.click(within(screen.getByRole("status")).getByRole("button", { name: "Dismiss" }));
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
  });

  it("marks it unread and closes it, so reading it again doesn't undo that", async () => {
    const { list, reader, tools } = await open();
    await act(async () => {
      within(tools).getByRole("button", { name: "Mark unread" }).click();
    });
    expect(sent).toContainEqual({ method: "POST", path: "/mail/messages/actions", body: { action: "unread", conversations: [1] } });
    expect(within(list).getByText("Lunch").closest("button")).toHaveClass("unread");
    expect(within(reader).getByText("Choose a conversation to read it.")).toBeInTheDocument();
  });

  it("stars it, moves it to junk, and offers Archive only for what's in the inbox", async () => {
    const { tools } = await open();
    await act(async () => {
      within(tools).getByRole("button", { name: "Star" }).click();
    });
    expect(sent).toContainEqual({ method: "POST", path: "/mail/messages/actions", body: { action: "flag", conversations: [1] } });
    await act(async () => {
      within(tools).getByRole("button", { name: "Junk" }).click();
    });
    expect(sent).toContainEqual({ method: "POST", path: "/mail/messages/actions", body: { action: "spam", conversations: [1] } });
  });

  it("puts Gmail's labels on and takes them off", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations/1")
        return Promise.resolve(
          json({ ...CONVERSATION, messages: [{ ...CONVERSATION.messages[0], unread: false, labels: ["\\Inbox", "Work"] }] }),
        );
      return base(input, init);
    });
    const { tools } = await open();
    // Gmail's own labels aren't shown; the person's are, each with a way to take it off.
    expect(within(tools).queryByText("\\Inbox")).not.toBeInTheDocument();
    await act(async () => {
      within(tools).getByRole("button", { name: "Remove the label Work" }).click();
    });
    expect(sent).toContainEqual({
      method: "POST",
      path: "/mail/messages/actions",
      body: { action: "unlabel", conversations: [1], label: "Work" },
    });
    await act(async () => {
      fireEvent.change(within(tools).getByRole("combobox", { name: "Add a label" }), { target: { value: "Travel" } });
    });
    expect(sent).toContainEqual({
      method: "POST",
      path: "/mail/messages/actions",
      body: { action: "label", conversations: [1], label: "Travel" },
    });
    expect(within(tools).queryByRole("combobox", { name: "Move to folder" })).not.toBeInTheDocument();
  });

  it("moves it to a folder elsewhere than Gmail", async () => {
    boxes = structuredClone(BOXES);
    boxes.accounts[0].gmail = false;
    boxes.accounts[0].mailboxes = [
      { id: "a1:inbox", name: "Inbox", role: "inbox", unread: 1 },
      { id: "a1:folder:Receipts", name: "Receipts", role: null, unread: null },
    ];
    const { tools } = await open();
    expect(within(tools).queryByRole("combobox", { name: "Add a label" })).not.toBeInTheDocument();
    await act(async () => {
      fireEvent.change(within(tools).getByRole("combobox", { name: "Move to folder" }), { target: { value: "Receipts" } });
    });
    expect(sent).toContainEqual({
      method: "POST",
      path: "/mail/messages/actions",
      body: { action: "move", conversations: [1], folder: "Receipts" },
    });
    expect(screen.getByRole("status")).toHaveTextContent("Moved to Receipts.");
  });

  it("puts back or deletes forever what's in Trash, asking before deleting forever", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations/1")
        return Promise.resolve(
          json({ ...CONVERSATION, messages: [{ ...CONVERSATION.messages[0], unread: false, deletedAt: "2026-12-04T00:00:00Z" }] }),
        );
      return base(input, init);
    });
    const { tools } = await open();
    expect(within(tools).queryByRole("button", { name: "Delete" })).not.toBeInTheDocument();
    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(false);
    await act(async () => {
      within(tools).getByRole("button", { name: "Delete forever" }).click();
    });
    expect(asked).toHaveBeenCalledTimes(1);
    expect(sent.filter((request) => request.path === "/mail/messages/actions")).toEqual([]);
    await act(async () => {
      within(tools).getByRole("button", { name: "Put back" }).click();
    });
    expect(sent).toContainEqual({ method: "POST", path: "/mail/messages/actions", body: { action: "restore", conversations: [1] } });
  });

  it("offers Trash's own actions for a conversation opened from Trash, though some of it is elsewhere", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations?mailbox=trash")
        return Promise.resolve(json({ cursor: 5, conversations: [summary(1, "Lunch")], next: null }));
      if (path === "/mail/conversations/1")
        return Promise.resolve(
          json({
            ...CONVERSATION,
            messages: [
              { ...CONVERSATION.messages[0], id: 10, unread: false, deletedAt: "2026-12-04T00:00:00Z" },
              { ...CONVERSATION.messages[0], unread: false },
            ],
          }),
        );
      return base(input, init);
    });
    boxes = structuredClone(BOXES);
    boxes.together.push({ id: "trash", name: "Trash", role: "trash", unread: null });
    await show();
    await act(async () => {
      within(screen.getByRole("navigation", { name: "Mailboxes" })).getByRole("button", { name: /Trash/ }).click();
    });
    const list = screen.getByRole("region", { name: "Conversations" });
    await act(async () => {
      (await within(list).findByText("Lunch")).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    const tools = await within(reader).findByRole("toolbar", { name: "Conversation" });
    expect(within(tools).getByRole("button", { name: "Put back" })).toBeInTheDocument();
    expect(within(tools).getByRole("button", { name: "Delete forever" })).toBeInTheDocument();
    expect(within(tools).queryByRole("button", { name: "Delete" })).not.toBeInTheDocument();
  });

  it("doesn't read a conversation again, and mark it read, while marking it unread", async () => {
    const base = globalThis.fetch;
    let answerUnread: (() => void) | null = null;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/messages/actions" && String(init?.body).includes('"unread"')) {
        void base(input, init);
        return new Promise<Response>((resolve) => {
          answerUnread = () => resolve(json({ messages: 1 }));
        });
      }
      return base(input, init);
    });
    const { tools } = await open();
    await waitFor(() => expect(answerChanges).not.toBeNull());
    const reads = () => sent.filter((request) => (request.body as { action?: string } | undefined)?.action === "read").length;
    const before = reads();
    await act(async () => {
      within(tools).getByRole("button", { name: "Mark unread" }).click();
    });
    // The copy says it changed before the action has answered.
    await act(async () => {
      answerChanges!({ cursor: 9, conversations: [1], many: false, reset: false });
    });
    await act(async () => {
      answerUnread!();
    });
    expect(reads()).toBe(before);
    expect(screen.getByRole("status")).toHaveTextContent("Marked unread.");
  });

  it("offers nothing to change in a copy kept after its account was disconnected", async () => {
    boxes = structuredClone(BOXES);
    boxes.accounts[0].connected = false;
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    await act(async () => {
      (await within(list).findByText("Lunch")).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    expect(await within(reader).findByText(/This account is disconnected/)).toBeInTheDocument();
    expect(within(reader).queryByRole("toolbar")).not.toBeInTheDocument();
  });

  describe("a copy kept after its account was disconnected", () => {
    // The same address, connected again: its old copy is another account's.
    beforeEach(() => {
      boxes = structuredClone(BOXES);
      boxes.accounts.push({
        id: "k1",
        address: "ada@gmail.com",
        connected: false,
        gmail: true,
        mailboxes: [{ id: "k1:inbox", name: "Inbox", role: "inbox", unread: null }],
        messages: 1200,
        onlyInUncloud: 3,
      });
      const base = globalThis.fetch;
      vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
        const path = String(input).replace(/^.*\/api/, "");
        if (!path.startsWith("/mail/accounts/k1") || init?.method !== "DELETE") return base(input, init);
        sent.push({ method: "DELETE", path });
        boxes = { ...boxes, accounts: boxes.accounts.filter((each) => each.id !== "k1") };
        return Promise.resolve(json({ disconnected: false, copyDeleted: true }));
      });
    });

    it("is deleted from beside its mailboxes, which go back to the inbox", async () => {
      await show();
      const nav = screen.getByRole("navigation", { name: "Mailboxes" });
      await act(async () => within(nav).getAllByRole("button", { name: /^Inbox/ }).at(-1)!.click());
      expect(asked.some((path) => path.includes("mailbox=k1%3Ainbox") || path.includes("mailbox=k1:inbox"))).toBe(true);
      const confirm = vi.spyOn(window, "confirm").mockReturnValueOnce(false).mockReturnValueOnce(true);
      const remove = within(nav).getByRole("button", { name: "Delete mail kept from ada@gmail.com" });
      await act(async () => remove.click());
      expect(sent).toEqual([]);
      const question = confirm.mock.calls[0][0]!;
      expect(question).toContain("This deletes 1,200 messages from this Uncloud for good.");
      expect(question).toContain("Uncloud removed 3 of them from the mail provider");
      expect(question).toContain("The ada@gmail.com that’s connected now keeps its mail.");

      await act(async () => remove.click());
      expect(sent).toEqual([{ method: "DELETE", path: "/mail/accounts/k1?keep=false" }]);
      expect(screen.getByRole("status")).toHaveTextContent("The mail kept from ada@gmail.com was deleted.");
      expect(screen.queryByText(/Its mail is still saved here/)).not.toBeInTheDocument();
      expect(within(screen.getByRole("region", { name: "Conversations" })).getByText("Lunch")).toBeInTheDocument();
    });

    it("is listed with the accounts, where it can only be deleted", async () => {
      await showAccounts();
      const nav = screen.getByRole("navigation", { name: "Mail accounts" });
      await act(async () => within(nav).getByRole("button", { name: /Disconnected/ }).click());
      expect(screen.getByText("Disconnected · 1,200 messages saved here")).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: /^Disconnect / })).not.toBeInTheDocument();
      vi.spyOn(window, "confirm").mockReturnValueOnce(true);
      await act(async () => screen.getByRole("button", { name: "Delete mail kept from ada@gmail.com" }).click());
      expect(sent).toEqual([{ method: "DELETE", path: "/mail/accounts/k1?keep=false" }]);
      expect(within(nav).queryByText("Disconnected")).not.toBeInTheDocument();
      // The connected one is shown again.
      expect(screen.getByRole("button", { name: "Disconnect ada@gmail.com" })).toBeInTheDocument();
    });

    it("keeps the mailbox selected while deletion was pending", async () => {
      const base = globalThis.fetch;
      let finishDelete!: () => void;
      vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
        if (init?.method !== "DELETE") return base(input, init);
        return new Promise<Response>((resolve) => {
          finishDelete = () => resolve(base(input, init));
        });
      });
      await show();
      const nav = screen.getByRole("navigation", { name: "Mailboxes" });
      await act(async () => within(nav).getAllByRole("button", { name: /^Inbox/ }).at(-1)!.click());
      vi.spyOn(window, "confirm").mockReturnValueOnce(true);
      await act(async () => within(nav).getByRole("button", { name: "Delete mail kept from ada@gmail.com" }).click());
      const travel = within(nav).getByRole("button", { name: "Travel" });
      await act(async () => travel.click());
      await act(async () => finishDelete());

      expect(travel).toHaveAttribute("aria-current", "page");
      expect(within(nav).queryByText(/Its mail is still saved here/)).not.toBeInTheDocument();
    });

    it("ignores a mailbox response read before the copy was deleted", async () => {
      const base = globalThis.fetch;
      let finishOlder!: () => void;
      let hold = false;
      vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
        if (!hold || String(input) !== "/api/mail/mailboxes") return base(input, init);
        hold = false;
        const snapshot = json(boxes);
        return new Promise<Response>((resolve) => {
          finishOlder = () => resolve(snapshot);
        });
      });
      await show();
      const nav = screen.getByRole("navigation", { name: "Mailboxes" });
      await waitFor(() => expect(answerChanges).not.toBeNull());
      hold = true;
      await act(async () => answerChanges!({ cursor: 6, conversations: [1], many: false, reset: false }));
      vi.spyOn(window, "confirm").mockReturnValueOnce(true);
      await act(async () => within(nav).getByRole("button", { name: "Delete mail kept from ada@gmail.com" }).click());
      await act(async () => finishOlder());

      expect(within(nav).queryByText(/Its mail is still saved here/)).not.toBeInTheDocument();
    });

    it("warns when the host cannot supply the message counts", async () => {
      const copy = boxes.accounts.at(-1)!;
      copy.messages = null;
      copy.onlyInUncloud = null;
      await showAccounts();
      const nav = screen.getByRole("navigation", { name: "Mail accounts" });
      await act(async () => within(nav).getByRole("button", { name: /Disconnected/ }).click());
      expect(screen.queryByText(/0 messages saved here/)).not.toBeInTheDocument();
      const confirm = vi.spyOn(window, "confirm").mockReturnValueOnce(false);
      await act(async () => screen.getByRole("button", { name: "Delete mail kept from ada@gmail.com" }).click());
      expect(confirm).toHaveBeenCalledWith(expect.stringContaining("The message count is unavailable."));
      expect(confirm).toHaveBeenCalledWith(expect.stringContaining("Any mail that’s only in Uncloud"));
      expect(sent).toEqual([]);
    });

    it("keeps the disconnected mail visible when an older host cannot delete it", async () => {
      const copy = boxes.accounts.at(-1)!;
      delete copy.messages;
      delete copy.onlyInUncloud;
      await show();
      const nav = screen.getByRole("navigation", { name: "Mailboxes" });
      expect(within(nav).getByText(/Its mail is still saved here/)).toBeInTheDocument();
      expect(within(nav).queryByRole("button", { name: /^Delete mail kept/ })).not.toBeInTheDocument();
    });
  });

  it("says in words what the provider couldn't do", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/messages/actions")
        return Promise.resolve(json({ detail: "This account has no Archive folder to archive to." }, 400));
      return base(input, init);
    });
    const { list, tools } = await open();
    await act(async () => {
      within(tools).getByRole("button", { name: "Archive" }).click();
    });
    expect(screen.getByRole("alert")).toHaveTextContent("This account has no Archive folder to archive to.");
    expect(within(list).getByText("Lunch")).toBeInTheDocument();
  });

  it("marks unread only once the read that opening started has answered, so it can't undo that", async () => {
    const base = globalThis.fetch;
    let releaseRead: (() => void) | null = null;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      const body = init?.body ? String(init.body) : "";
      if (path === "/mail/messages/actions" && body.includes('"action":"read"')) {
        void base(input, init);
        return new Promise<Response>((resolve, reject) => {
          const onAbort = () => reject(new DOMException("The operation was aborted.", "AbortError"));
          if (init?.signal?.aborted) {
            onAbort();
            return;
          }
          init?.signal?.addEventListener("abort", onAbort, { once: true });
          releaseRead = () => {
            init?.signal?.removeEventListener("abort", onAbort);
            resolve(json({ messages: 1 }));
          };
        });
      }
      return base(input, init);
    });
    const { list, tools } = await open();
    await waitFor(() => expect(releaseRead).not.toBeNull());
    await act(async () => {
      within(tools).getByRole("button", { name: "Mark unread" }).click();
    });
    const actions = () =>
      sent
        .filter((request) => request.path === "/mail/messages/actions")
        .map((request) => (request.body as { action: string }).action);
    // Waiting for the read: the host may be doing it now, whatever the browser does about it.
    expect(actions()).toEqual(["read"]);
    await act(async () => {
      releaseRead!();
    });
    await waitFor(() => expect(actions()).toEqual(["read", "unread"]));
    // The read answering must not paint the row read again.
    expect(within(list).getByText("Lunch").closest("button")).toHaveClass("unread");
  });

  it("opens the conversation again when marking it unread is refused", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/messages/actions" && String(init?.body).includes('"unread"'))
        return Promise.resolve(json({ detail: "That isn’t yours." }, 400));
      return base(input, init);
    });
    const { reader, tools } = await open();
    await act(async () => {
      within(tools).getByRole("button", { name: "Mark unread" }).click();
    });
    expect(screen.getByRole("alert")).toHaveTextContent("That isn’t yours.");
    expect(await within(reader).findByRole("heading", { name: "Lunch" })).toBeInTheDocument();
  });

  it("asks once when Archive is clicked twice together", async () => {
    const { tools } = await open();
    const button = within(tools).getByRole("button", { name: "Archive" });
    await act(async () => {
      button.click();
      button.click();
    });
    expect(sent.filter((request) => (request.body as { action?: string } | undefined)?.action === "archive")).toHaveLength(1);
  });

  it("keeps a conversation opened while another is still being archived", async () => {
    const base = globalThis.fetch;
    let releaseArchive: (() => void) | null = null;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations/2")
        return Promise.resolve(
          json({
            ...CONVERSATION,
            id: 2,
            subject: "Tickets",
            messages: [{ ...CONVERSATION.messages[0], id: 22, subject: "Tickets", unread: false }],
          }),
        );
      if (path === "/mail/messages/actions" && String(init?.body).includes('"archive"')) {
        void base(input, init);
        return new Promise<Response>((resolve) => {
          releaseArchive = () => resolve(json({ messages: 1 }));
        });
      }
      return base(input, init);
    });
    const { list, tools } = await open();
    await act(async () => {
      within(tools).getByRole("button", { name: "Archive" }).click();
    });
    await act(async () => {
      within(list).getByText("Tickets").closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    expect(await within(reader).findByRole("heading", { name: "Tickets" })).toBeInTheDocument();
    await act(async () => {
      releaseArchive!();
    });
    expect(within(reader).getByRole("heading", { name: "Tickets" })).toBeInTheDocument();
    expect(within(list).queryByText("Lunch")).not.toBeInTheDocument();
  });
});

describe("Choosing several conversations", () => {
  const row = (list: HTMLElement, subject: string) => within(list).getByText(subject).closest("button")!;

  async function shown() {
    inbox = [
      summary(1, "Lunch", { unread: true }),
      summary(2, "Tickets"),
      summary(3, "Rent", { account: "a2", flagged: true }),
      summary(4, "Plans"),
    ];
    accounts = [account("a1", "ada@gmail.com"), account("a2", "ada@fastmail.com", { provider: "fastmail" })];
    boxes.accounts.push({
      id: "a2",
      address: "ada@fastmail.com",
      connected: true,
      gmail: false,
      mailboxes: [
        { id: "a2:inbox", name: "Inbox", role: "inbox", unread: null },
        { id: "a2:folder:Bills", name: "Bills", role: null, unread: null },
      ],
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    await within(list).findByText("Plans");
    return { list, reader: screen.getByRole("region", { name: "Conversation" }) };
  }

  it("chooses a run with Shift from the one open, and archives them all in one go", async () => {
    const { list, reader } = await shown();
    await act(async () => {
      row(list, "Lunch").click();
    });
    await within(reader).findByTitle("Message from Bo");
    await act(async () => {
      fireEvent.click(row(list, "Rent"), { shiftKey: true });
    });

    // Chosen, none is open: what's shown is what can be done to them all.
    expect(within(reader).getByRole("heading", { name: "3 conversations selected" })).toBeInTheDocument();
    expect(within(reader).queryByTitle(/Message from/)).not.toBeInTheDocument();
    for (const subject of ["Lunch", "Tickets", "Rent"]) expect(row(list, subject)).toHaveClass("selected");
    expect(row(list, "Plans")).not.toHaveClass("selected");
    const tools = within(reader).getByRole("toolbar", { name: "Selected conversations" });
    // Of two accounts, there's no one account's folders to move them to.
    expect(within(tools).queryByRole("combobox", { name: "Move to folder" })).not.toBeInTheDocument();
    // Rent is starred, the others aren't: Star stars them all.
    expect(within(tools).getByRole("button", { name: "Star" })).toHaveAttribute("aria-pressed", "false");

    await act(async () => {
      within(tools).getByRole("button", { name: "Archive" }).click();
    });
    expect(sent).toContainEqual({
      method: "POST",
      path: "/mail/messages/actions",
      body: { action: "archive", conversations: [1, 2, 3] },
    });
    expect(within(list).queryByText("Lunch")).not.toBeInTheDocument();
    expect(within(list).getByText("Plans")).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("Archived 3 conversations.");
    expect(within(reader).getByText("Choose a conversation to read it.")).toBeInTheDocument();
  });

  it("adds one and takes one away with ⌘, keeps them chosen when they stay, and lets go with Esc", async () => {
    const { list, reader } = await shown();
    await act(async () => {
      fireEvent.click(row(list, "Lunch"), { metaKey: true });
    });
    await act(async () => {
      fireEvent.click(row(list, "Tickets"), { ctrlKey: true });
    });
    await act(async () => {
      fireEvent.click(row(list, "Plans"), { metaKey: true });
    });
    await act(async () => {
      fireEvent.click(row(list, "Tickets"), { metaKey: true });
    });
    expect(within(reader).getByRole("heading", { name: "2 conversations selected" })).toBeInTheDocument();
    expect(row(list, "Tickets")).not.toHaveClass("selected");
    const tools = within(reader).getByRole("toolbar", { name: "Selected conversations" });

    // Lunch is unread and Plans isn't: either can be asked for.
    expect(within(tools).getByRole("button", { name: "Mark unread" })).toBeInTheDocument();
    await act(async () => {
      within(tools).getByRole("button", { name: "Mark read" }).click();
    });
    expect(sent).toContainEqual({
      method: "POST",
      path: "/mail/messages/actions",
      body: { action: "read", conversations: [1, 4] },
    });
    expect(row(list, "Lunch")).not.toHaveClass("unread");
    expect(screen.getByRole("status")).toHaveTextContent("Marked 2 conversations read.");
    expect(within(tools).queryByRole("button", { name: "Mark read" })).not.toBeInTheDocument();
    expect(row(list, "Plans")).toHaveClass("selected");

    act(() => {
      fireEvent.keyDown(window, { key: "Escape" });
    });
    expect(row(list, "Plans")).not.toHaveClass("selected");
    expect(within(reader).getByText("Choose a conversation to read it.")).toBeInTheDocument();
  });

  it("leaves a selection when Escape is closing the account menu", async () => {
    const { list, reader } = await shown();
    await act(async () => {
      fireEvent.click(row(list, "Lunch"), { metaKey: true });
    });
    expect(within(reader).getByRole("heading", { name: "1 conversation selected" })).toBeInTheDocument();
    const menu = document.createElement("div");
    menu.setAttribute("role", "menu");
    document.body.append(menu);
    act(() => {
      fireEvent.keyDown(window, { key: "Escape" });
    });
    expect(row(list, "Lunch")).toHaveClass("selected");
    menu.remove();
    act(() => {
      fireEvent.keyDown(window, { key: "Escape" });
    });
    expect(row(list, "Lunch")).not.toHaveClass("selected");
  });

  it("offers one account's folders when they're all its own, and opens one with a plain click", async () => {
    const { list, reader } = await shown();
    await act(async () => {
      fireEvent.click(row(list, "Rent"), { metaKey: true });
    });
    inbox = [...inbox, summary(5, "Water", { account: "a2" })];
    await act(async () => {
      screen.getByRole("button", { name: "Refresh" }).click();
    });
    await within(list).findByText("Water");
    await act(async () => {
      fireEvent.click(row(list, "Water"), { shiftKey: true });
    });
    // From Rent to Water is Rent, Plans and Water: Plans is the other account's.
    expect(within(reader).getByRole("heading", { name: "3 conversations selected" })).toBeInTheDocument();
    await act(async () => {
      fireEvent.click(row(list, "Plans"), { metaKey: true });
    });
    const tools = within(reader).getByRole("toolbar", { name: "Selected conversations" });
    await act(async () => {
      fireEvent.change(within(tools).getByRole("combobox", { name: "Move to folder" }), { target: { value: "Bills" } });
    });
    expect(sent).toContainEqual({
      method: "POST",
      path: "/mail/messages/actions",
      body: { action: "move", conversations: [3, 5], folder: "Bills" },
    });
    expect(screen.getByRole("status")).toHaveTextContent("Moved 2 conversations to Bills.");

    await act(async () => {
      row(list, "Lunch").click();
    });
    expect(await within(reader).findByTitle("Message from Bo")).toBeInTheDocument();
    expect(within(reader).queryByRole("toolbar", { name: "Selected conversations" })).not.toBeInTheDocument();
  });

  it("says when they hold more messages than can be changed at once", async () => {
    const { list, reader } = await shown();
    inbox = [summary(1, "Lunch", { messages: 600 }), summary(2, "Tickets", { messages: 500 }), ...inbox.slice(2)];
    await act(async () => {
      screen.getByRole("button", { name: "Refresh" }).click();
    });
    await act(async () => {
      fireEvent.click(row(list, "Lunch"), { metaKey: true });
    });
    expect(within(reader).queryByText(/more than the 1,000/)).not.toBeInTheDocument();
    await act(async () => {
      fireEvent.click(row(list, "Tickets"), { metaKey: true });
    });
    expect(within(reader).getByText(/These have 1,100 messages, more than the 1,000/)).toBeInTheDocument();
    // The host still decides: what can be done is offered as ever.
    expect(within(reader).getByRole("toolbar", { name: "Selected conversations" })).toBeInTheDocument();
  });

  it("doesn't offer to move them into the folder they're in", () => {
    const fastmail = {
      id: "a2",
      address: "ada@fastmail.com",
      connected: true,
      gmail: false,
      mailboxes: [
        { id: "a2:inbox", name: "Inbox", role: "inbox", unread: null },
        { id: "a2:folder:Bills", name: "Bills", role: null, unread: null },
        { id: "a2:folder:Receipts", name: "Receipts", role: null, unread: null },
      ],
    };
    const options = () =>
      within(screen.getByRole("combobox", { name: "Move to folder" }))
        .getAllByRole("option")
        .map((option) => option.textContent);
    render(
      <MailManyTools
        chosen={[summary(3, "Rent", { account: "a2" }), summary(5, "Water", { account: "a2" })]}
        accounts={[fastmail]}
        mailbox="a2:folder:Bills"
        role={null}
        busy={false}
        onAct={() => {}}
      />,
    );
    expect(options()).toEqual(["Move to…", "Receipts"]);
    cleanup();

    render(
      <MailTools
        conversation={{ ...CONVERSATION, account: "a2", messages: CONVERSATION.messages.map((message) => ({ ...message, account: "a2", folders: ["Bills"] })) }}
        account={fastmail}
        mailbox="a2:folder:Bills"
        role={null}
        busy={false}
        onAct={() => {}}
      />,
    );
    expect(options()).toEqual(["Move to…", "Receipts"]);
  });

  it("asks before deleting them forever from Trash", async () => {
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    boxes.together.push({ id: "trash", name: "Trash", role: "trash", unread: null });
    const { list, reader } = await shown();
    inbox = inbox.slice(0, 2);
    const nav = screen.getByRole("navigation", { name: "Mailboxes" });
    // Trash is read from the same list here.
    vi.stubGlobal("fetch", ((original) => (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/mail/conversations?mailbox=trash"))
        return Promise.resolve(json({ cursor: 5, conversations: inbox, next: null }));
      return original(input, init);
    })(globalThis.fetch));
    await act(async () => {
      within(nav).getByRole("button", { name: /Trash/ }).click();
    });
    await within(list).findByText("Tickets");
    await act(async () => {
      fireEvent.click(row(list, "Lunch"), { metaKey: true });
    });
    await act(async () => {
      fireEvent.click(row(list, "Tickets"), { shiftKey: true });
    });
    const tools = within(reader).getByRole("toolbar", { name: "Selected conversations" });
    expect(within(tools).getByRole("button", { name: "Put back" })).toBeInTheDocument();
    await act(async () => {
      within(tools).getByRole("button", { name: "Delete forever" }).click();
    });
    expect(confirm).toHaveBeenCalledWith(expect.stringContaining("Delete 2 conversations forever?"));
    expect(sent.some((each) => (each.body as { action?: string } | undefined)?.action === "forget")).toBe(false);
  });
});

describe("Writing", () => {
  const sends = () => sent.filter((request) => request.path === "/mail/send").map((request) => request.body as Record<string, unknown>);

  async function answer(button: "Reply" | "Reply all" | "Forward", message = CONVERSATION.messages[0]) {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations/1") return Promise.resolve(json({ ...CONVERSATION, messages: [message] }));
      return base(input, init);
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    await act(async () => {
      (await within(list).findByText("Lunch")).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    await act(async () => {
      (await within(reader).findByRole("button", { name: button })).click();
    });
    return screen.getByRole("dialog");
  }

  describe("addresses offered as they're typed", () => {
    let asked: string[];
    beforeEach(() => {
      asked = [];
      const base = globalThis.fetch;
      vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
        const path = String(input).replace(/^.*\/api/, "");
        if (path.startsWith("/mail/people?")) {
          const typed = new URLSearchParams(path.slice(path.indexOf("?"))).get("q") ?? "";
          asked.push(typed);
          const everybody = [
            { name: "Ada Lovelace", address: "ada@lovelace.test" },
            { name: null, address: "adam@smith.test" },
            { name: "Bo", address: "bo@example.test" },
            { name: "Doe, Jane", address: "jane@example.test" },
          ];
          // As the host matches: what's typed starts a word of the name or address.
          const starts = (person: { name: string | null; address: string }) =>
            `${person.name ?? ""} ${person.address}`
              .toLowerCase()
              .split(/[^a-z0-9]+/)
              .some((word) => word.startsWith(typed.toLowerCase().split(/[^a-z0-9]+/).filter(Boolean)[0] ?? ""));
          return Promise.resolve(json(everybody.filter(starts)));
        }
        return base(input, init);
      });
    });

    async function write() {
      await show();
      await act(async () => {
        screen.getByRole("button", { name: "Write" }).click();
      });
      return screen.getByRole("dialog", { name: "New message" });
    }

    it("offers people from one's own mail and takes one with the keyboard", async () => {
      const sheet = await write();
      const to = within(sheet).getByRole("combobox", { name: "To" });
      fireEvent.change(to, { target: { value: "ad", selectionStart: 2 } });
      const people = await within(sheet).findByRole("listbox");
      expect(asked).toEqual(["ad"]);
      expect(to).toHaveAttribute("aria-expanded", "true");
      const offered = within(people).getAllByRole("option");
      expect(offered.map((option) => option.textContent)).toEqual(["Ada Lovelaceada@lovelace.test", "adam@smith.test"]);
      expect(offered[0]).toHaveAttribute("aria-selected", "true");

      fireEvent.keyDown(to, { key: "ArrowDown" });
      expect(within(people).getAllByRole("option")[1]).toHaveAttribute("aria-selected", "true");
      // Shift+Tab goes back a field, as it does anywhere: it takes nobody.
      fireEvent.keyDown(to, { key: "Tab", shiftKey: true });
      expect(to).toHaveValue("ad");
      fireEvent.keyDown(to, { key: "Enter" });
      expect(to).toHaveValue("adam@smith.test, ");
      expect(within(sheet).queryByRole("listbox")).not.toBeInTheDocument();
      // Enter took somebody, and sent nothing.
      expect(sent.filter((request) => request.path === "/mail/send")).toEqual([]);

      // The next address, after the comma: only it is looked for, and somebody already there isn't offered again.
      fireEvent.change(to, { target: { value: "adam@smith.test, a", selectionStart: 18 } });
      await waitFor(() => expect(asked).toContain("a"));
      const next = await within(sheet).findByRole("listbox");
      expect(within(next).getAllByRole("option").map((option) => option.textContent)).toEqual(["Ada Lovelaceada@lovelace.test"]);
      fireEvent.mouseDown(within(next).getByRole("option"));
      expect(to).toHaveValue("adam@smith.test, Ada Lovelace <ada@lovelace.test>, ");
    });

    it("offers nobody for an address typed over, while it's asked about afresh", async () => {
      const sheet = await write();
      const to = within(sheet).getByRole("combobox", { name: "To" });
      fireEvent.change(to, { target: { value: "ad", selectionStart: 2 } });
      const people = await within(sheet).findByRole("listbox");
      expect(within(people).getAllByRole("option")).toHaveLength(2);

      // Typed on: at once, only those who still match, before the host is asked again.
      fireEvent.change(to, { target: { value: "adam", selectionStart: 4 } });
      expect(within(people).getAllByRole("option").map((option) => option.textContent)).toEqual(["adam@smith.test"]);

      // Typed over with something else: nobody, so Tab can't put Adam in place of it.
      fireEvent.change(to, { target: { value: "bo", selectionStart: 2 } });
      expect(within(sheet).queryByRole("listbox")).not.toBeInTheDocument();
      fireEvent.keyDown(to, { key: "Tab" });
      expect(to).toHaveValue("bo");
    });

    it("doesn't replace a different address when the caret has moved", async () => {
      const sheet = await write();
      const to = within(sheet).getByRole("combobox", { name: "To" }) as HTMLInputElement;
      const typed = "ada@lovelace.test, ad";
      fireEvent.change(to, { target: { value: typed, selectionStart: typed.length } });
      await within(sheet).findByRole("listbox");

      // The caret is back in the first address, which begins with the same letters. Enter must not
      // rewrite it as Ada, whom those letters were finding.
      to.setSelectionRange(0, 0);
      fireEvent.keyDown(to, { key: "Enter" });
      expect(to).toHaveValue(typed);

      const more = `${typed}a`;
      fireEvent.change(to, { target: { value: more, selectionStart: more.length } });
      await within(sheet).findByRole("listbox");
      to.setSelectionRange(0, 0);
      fireEvent.keyUp(to, { key: "ArrowLeft" });
      expect(within(sheet).queryByRole("listbox")).not.toBeInTheDocument();
      fireEvent.keyDown(to, { key: "Enter" });
      expect(to).toHaveValue(more);
    });

    it("takes a person whose name has a comma in it whole", async () => {
      const sheet = await write();
      const to = within(sheet).getByRole("combobox", { name: "To" });
      fireEvent.change(to, { target: { value: 'bo@example.test, "Doe, Ja', selectionStart: 25 } });
      const people = await within(sheet).findByRole("listbox");
      expect(asked).toContain('"Doe, Ja');
      fireEvent.mouseDown(within(people).getByRole("option", { name: /Doe, Jane/ }));
      expect(to).toHaveValue('bo@example.test, "Doe, Jane" <jane@example.test>, ');
    });

    it("puts the people away with Escape, and keeps the sheet open", async () => {
      const sheet = await write();
      const to = within(sheet).getByRole("combobox", { name: "To" });
      fireEvent.change(to, { target: { value: "bo", selectionStart: 2 } });
      await within(sheet).findByRole("listbox");
      fireEvent.keyDown(to, { key: "Escape" });
      expect(within(sheet).queryByRole("listbox")).not.toBeInTheDocument();
      expect(screen.getByRole("dialog", { name: "New message" })).toBeInTheDocument();
      expect(to).toHaveValue("bo");

      // Nobody who matches: nothing offered, and the address typed is left as it is.
      fireEvent.change(to, { target: { value: "zed@nowhere.test", selectionStart: 16 } });
      await waitFor(() => expect(asked).toContain("zed@nowhere.test"));
      expect(within(sheet).queryByRole("listbox")).not.toBeInTheDocument();
    });
  });

  it("writes a new message from the account, to whom it says", async () => {
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    const sheet = screen.getByRole("dialog", { name: "New message" });
    expect(within(sheet).getByLabelText("From")).toHaveValue("a1 ada@gmail.com");

    // Nobody to send it to: said, and nothing sent.
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(within(sheet).getByRole("alert")).toHaveTextContent("Add someone to send it to.");
    expect(sends()).toEqual([]);

    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "bo@example.test; Cy <cy@example.test>" } });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Plans" } });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(sends()).toEqual([
      expect.objectContaining({
        account: "a1",
        to: ["bo@example.test", "Cy <cy@example.test>"],
        cc: [],
        bcc: [],
        subject: "Plans",
        attachments: [],
      }),
    ]);
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("Sent to bo@example.test.");
  });

  it("keeps it as a draft and sends it in the background, out of Drafts while it goes", async () => {
    boxes.together.push({ id: "drafts", name: "Drafts", role: "drafts", unread: null });
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    const sheet = screen.getByRole("dialog", { name: "New message" });
    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "bo@example.test" } });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Video" } });
    // A big message the host takes a while to pass on; the drafts list has it, as the host does.
    let answer: (response: Response) => void = () => {};
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/send") {
        sent.push({ method: "POST", path, body: readBody(init?.body) });
        return new Promise<Response>((resolve) => (answer = resolve));
      }
      if (path === "/mail/drafts" && (init?.method ?? "GET") === "POST")
        kept = [{ id: "d1", kind: "new", account: "a1", to: ["bo@example.test"], subject: "Video", snippet: "", attachments: 0, saved: "2026-12-10T10:00:00Z" }];
      return base(input, init);
    });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });

    // Kept first, then sent naming that draft, with the sheet already gone.
    const paths = sent.map((request) => request.path);
    expect(paths.indexOf("/mail/drafts")).toBeGreaterThanOrEqual(0);
    expect(paths.indexOf("/mail/drafts")).toBeLessThan(paths.indexOf("/mail/send"));
    expect(sends()).toEqual([expect.objectContaining({ to: ["bo@example.test"], subject: "Video", draft: "d1" })]);
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("Sending…");
    const nav = screen.getByRole("navigation", { name: "Mailboxes" });
    await waitFor(() => expect(asked.filter((path) => path === "/mail/drafts").length).toBeGreaterThan(1));
    expect(within(nav).queryByLabelText("1 saved here")).not.toBeInTheDocument();

    kept = [];
    await act(async () => {
      answer(json({ account: "a1", messageId: "<sent@gmail.com>", recipients: ["bo@example.test"] }));
    });
    expect(await screen.findByRole("status")).toHaveTextContent("Sent to bo@example.test.");
  });

  it("keeps sending when somebody leaves Mail, and says how it went once they're back", async () => {
    boxes.together.push({ id: "drafts", name: "Drafts", role: "drafts", unread: null });
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    const sheet = screen.getByRole("dialog", { name: "New message" });
    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "bo@example.test" } });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Video" } });
    let answer: (response: Response) => void = () => {};
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/send") return new Promise<Response>((resolve) => (answer = resolve));
      if (path === "/mail/drafts" && (init?.method ?? "GET") === "POST")
        kept = [{ id: "d1", kind: "new", account: "a1", to: ["bo@example.test"], subject: "Video", snippet: "", attachments: 0, saved: "2026-12-10T10:00:00Z" }];
      return base(input, init);
    });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(screen.getByRole("status")).toHaveTextContent("Sending…");

    // Off to Files and back: a new Mail screen, which knows it's still on its way and doesn't offer it as a draft.
    cleanup();
    await show();
    expect(screen.getByRole("status")).toHaveTextContent("Sending…");
    const nav = screen.getByRole("navigation", { name: "Mailboxes" });
    await act(async () => {
      within(nav).getByRole("button", { name: /Drafts/ }).click();
    });
    expect(within(nav).queryByLabelText("1 saved here")).not.toBeInTheDocument();
    expect(screen.queryByRole("list", { name: "Drafts saved here" })).not.toBeInTheDocument();

    // Away again as it's sent: said once Mail is open again.
    cleanup();
    kept = [];
    await act(async () => {
      answer(json({ account: "a1", messageId: "<sent@gmail.com>", recipients: ["bo@example.test"] }));
    });
    await show();
    expect(await screen.findByRole("status")).toHaveTextContent("Sent to bo@example.test.");
  });

  it("opens a message that couldn't be sent again as it was kept, saying why", async () => {
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    const sheet = screen.getByRole("dialog", { name: "New message" });
    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "bo@example.test" } });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Video" } });
    let posted: Partial<MailKeptDraft> = {};
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/drafts" && init?.method === "POST") posted = JSON.parse(String(init.body)) as Partial<MailKeptDraft>;
      if (path === "/mail/drafts/d1" && (init?.method ?? "GET") === "GET")
        return Promise.resolve(json({ ...KEPT, ...posted, attachments: [], id: "d1" }));
      if (path === "/mail/send")
        return Promise.resolve(json({ detail: "Gmail wouldn’t send it: 552 Message size exceeds fixed limit" }, 400));
      return base(input, init);
    });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });

    const again = await screen.findByRole("dialog", { name: "New message" });
    expect(within(again).getByRole("alert")).toHaveTextContent("Gmail wouldn’t send it: 552 Message size exceeds fixed limit");
    expect(within(again).getByLabelText("Subject")).toHaveValue("Video");
  });

  it("keeps a failure on screen when an earlier send finishes afterwards", async () => {
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    let sheet = screen.getByRole("dialog", { name: "New message" });
    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "ada@example.test" } });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "First" } });
    let releaseFirst: (response: Response) => void = () => {};
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/send") {
        const body = readBody(init?.body) as { subject?: string };
        if (body.subject === "First") return new Promise<Response>((resolve) => (releaseFirst = resolve));
        return Promise.resolve(json({ detail: "Gmail wouldn’t send it" }, 400));
      }
      if (path === "/mail/drafts/d1" && (init?.method ?? "GET") === "GET")
        return Promise.resolve(json({ detail: "That draft isn’t here any more." }, 404));
      return base(input, init);
    });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(screen.getByRole("status")).toHaveTextContent("Sending…");

    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    sheet = screen.getByRole("dialog", { name: "New message" });
    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "bo@example.test" } });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Second" } });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(screen.getByRole("status")).toHaveTextContent("It isn’t in Drafts");

    await act(async () => {
      releaseFirst(json({ account: "a1", messageId: "<sent@gmail.com>", recipients: ["ada@example.test"] }));
    });
    expect(screen.getByRole("status")).toHaveTextContent("It isn’t in Drafts");
    expect(screen.getByRole("status")).not.toHaveTextContent("Sent to");
  });

  describe("when the answer is lost while the host is still sending", () => {
    beforeEach(() => {
      vi.useFakeTimers({ shouldAdvanceTime: true });
    });
    afterEach(() => {
      vi.useRealTimers();
    });

    async function write() {
      await show();
      await act(async () => {
        screen.getByRole("button", { name: "Write" }).click();
      });
      const sheet = screen.getByRole("dialog", { name: "New message" });
      fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "bo@example.test" } });
      fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Video" } });
      return sheet;
    }

    it("waits for it, still sending, then says it went", async () => {
      const sheet = await write();
      // The connection dropped; the host goes on, and ends the draft once it has sent it.
      let reads = 0;
      const base = globalThis.fetch;
      vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
        const path = String(input).replace(/^.*\/api/, "");
        if (path === "/mail/send") return Promise.reject(new TypeError("Failed to fetch"));
        if (path === "/mail/drafts/d1" && (init?.method ?? "GET") === "GET") {
          reads += 1;
          return Promise.resolve(reads === 1 ? json({ ...KEPT, sending: true }) : json({ detail: "That draft isn’t here any more." }, 404));
        }
        return base(input, init);
      });
      await act(async () => {
        fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
      });
      await waitFor(() => expect(reads).toBe(1));
      expect(screen.getByRole("status")).toHaveTextContent("Sending…");
      expect(screen.queryByRole("dialog")).not.toBeInTheDocument();

      await act(async () => {
        await vi.advanceTimersByTimeAsync(3000);
      });
      expect(await screen.findByRole("status")).toHaveTextContent("Sent.");
      expect(reads).toBe(2);
      expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    });

    it("opens it again with the host's reason when the host couldn't send it", async () => {
      const sheet = await write();
      const reason = "Gmail wouldn’t send it: 552 Message size exceeds fixed limit";
      let posted: Partial<MailKeptDraft> = {};
      let reads = 0;
      const base = globalThis.fetch;
      vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
        const path = String(input).replace(/^.*\/api/, "");
        if (path === "/mail/drafts" && init?.method === "POST") posted = JSON.parse(String(init.body)) as Partial<MailKeptDraft>;
        // A gateway gave up waiting: that says nothing of the send.
        if (path === "/mail/send") return Promise.resolve(json({ detail: "Bad gateway." }, 502));
        if (path === "/mail/drafts/d1" && (init?.method ?? "GET") === "GET") {
          reads += 1;
          const kept = { ...KEPT, ...posted, attachments: [], id: "d1" };
          return Promise.resolve(json(reads === 1 ? { ...kept, sending: true } : { ...kept, notSent: reason }));
        }
        return base(input, init);
      });
      await act(async () => {
        fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
      });
      await waitFor(() => expect(reads).toBe(1));
      expect(screen.getByRole("status")).toHaveTextContent("Sending…");

      await act(async () => {
        await vi.advanceTimersByTimeAsync(3000);
      });
      const again = await screen.findByRole("dialog", { name: "New message" });
      expect(within(again).getByRole("alert")).toHaveTextContent(reason);
      expect(within(again).getByLabelText("Subject")).toHaveValue("Video");
    });

    it("keeps a draft the host is sending out of Drafts after a reload, until it's gone", async () => {
      // Reloaded while it went: this page knows nothing of the send, but the host does.
      boxes.together.push({ id: "drafts", name: "Drafts", role: "drafts", unread: null });
      kept = [{ id: "d1", kind: "new", account: "a1", to: ["bo@example.test"], subject: "Video", snippet: "", attachments: 0, saved: "2026-12-10T10:00:00Z", sending: true }];
      await show();
      const nav = screen.getByRole("navigation", { name: "Mailboxes" });
      expect(within(nav).queryByLabelText("1 saved here")).not.toBeInTheDocument();

      // It couldn't go: back in Drafts once the list is read again.
      kept = [{ ...kept[0], sending: false }];
      await act(async () => {
        await vi.advanceTimersByTimeAsync(3000);
      });
      await waitFor(() => expect(within(nav).getByLabelText("1 saved here")).toBeInTheDocument());
    });
  });

  describe("as an alias", () => {
    const alias = (address: string, state: MailAlias["state"] = "works"): MailAlias => ({
      address,
      name: null,
      state,
      detail: null,
      checkedAt: "2026-12-04T10:00:00Z",
    });
    beforeEach(() => {
      accounts = [
        account("a1", "ada@gmail.com", {
          aliases: [alias("desk@ada.example"), alias("shop@ada.example"), alias("old@ada.example", "rewritten")],
        }),
      ];
    });
    const options = (sheet: HTMLElement) =>
      [...(within(sheet).getByLabelText("From") as HTMLSelectElement).options].map((option) => option.textContent);

    it("doesn't offer reply all when the only other recipient is the person's own alias", async () => {
      const base = globalThis.fetch;
      vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
        const path = String(input).replace(/^.*\/api/, "");
        if (path === "/mail/conversations/1")
          return Promise.resolve(
            json({
              ...CONVERSATION,
              messages: [
                {
                  ...CONVERSATION.messages[0],
                  to: [
                    { name: null, address: "ada@gmail.com" },
                    { name: "Shop", address: "SHOP@ada.example" },
                  ],
                  cc: [],
                },
              ],
            }),
          );
        return base(input, init);
      });
      await show();
      const list = screen.getByRole("region", { name: "Conversations" });
      await act(async () => {
        (await within(list).findByText("Lunch")).closest("button")!.click();
      });
      const reader = screen.getByRole("region", { name: "Conversation" });
      expect(await within(reader).findByRole("button", { name: "Reply" })).toBeInTheDocument();
      expect(within(reader).queryByRole("button", { name: "Reply all" })).not.toBeInTheDocument();
    });

    it("replies from the alias it was sent to, and leaves it out of a reply all", async () => {
      const sheet = await answer("Reply all", {
        ...CONVERSATION.messages[0],
        to: [
          { name: "Shop", address: "shop@ada.example" },
          { name: "Desk", address: "DESK@ada.example" },
        ],
        cc: [{ name: "Cy", address: "cy@example.test" }],
      });
      // Only addresses that work are offered; of those the message was sent to, the first in To.
      expect(options(sheet)).toEqual(["ada@gmail.com", "desk@ada.example", "shop@ada.example"]);
      expect(within(sheet).getByLabelText("From")).toHaveValue("a1 shop@ada.example");
      expect(within(sheet).getByLabelText("Cc")).toHaveValue("Cy <cy@example.test>");
      await act(async () => {
        fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
      });
      expect(sends()[0]).toEqual(expect.objectContaining({ account: "a1", from: "shop@ada.example", inReplyTo: 11 }));
    });

    it("replies from the alias it was delivered to when To and Cc don't say, and from the account otherwise", async () => {
      const sheet = await answer("Reply", {
        ...CONVERSATION.messages[0],
        to: [{ name: "Club", address: "club@lists.example" }],
        deliveredTo: ["desk@ada.example", "ada@gmail.com"],
      });
      expect(within(sheet).getByLabelText("From")).toHaveValue("a1 desk@ada.example");

      // Back to the account's own address: nothing named, as for any message from it.
      fireEvent.change(within(sheet).getByLabelText("From"), { target: { value: "a1 ada@gmail.com" } });
      await act(async () => {
        fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
      });
      expect(sends()[0]).not.toHaveProperty("from");
    });

    it("keeps a reply as a draft when only its From was changed", async () => {
      const sheet = await answer("Reply");
      fireEvent.change(within(sheet).getByLabelText("From"), { target: { value: "a1 desk@ada.example" } });
      await act(async () => {
        within(sheet).getByRole("button", { name: "Close" }).click();
      });
      const saved = sent.find((request) => request.path === "/mail/drafts" && request.method === "POST");
      expect(saved?.body).toEqual(expect.objectContaining({ from: "desk@ada.example", inReplyTo: 11 }));
      expect(screen.getByRole("status")).toHaveTextContent("Saved to Drafts.");
    });

    it("writes a new message from an alias, and keeps it as a draft from there", async () => {
      await show();
      await act(async () => {
        screen.getByRole("button", { name: "Write" }).click();
      });
      const sheet = screen.getByRole("dialog", { name: "New message" });
      expect(within(sheet).getByLabelText("From")).toHaveValue("a1 ada@gmail.com");
      fireEvent.change(within(sheet).getByLabelText("From"), { target: { value: "a1 desk@ada.example" } });
      fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "From the desk" } });
      await act(async () => {
        within(sheet).getByRole("button", { name: "Close" }).click();
      });
      const saved = sent.find((request) => request.path === "/mail/drafts" && request.method === "POST");
      expect(saved?.body).toEqual(expect.objectContaining({ account: "a1", from: "desk@ada.example", subject: "From the desk" }));
    });
  });

  it("replies to who wrote it, quoting it, and joins its conversation", async () => {
    const sheet = await answer("Reply");
    expect(within(sheet).getByRole("heading", { name: "Reply" })).toBeInTheDocument();
    expect(within(sheet).getByLabelText("To")).toHaveValue("Bo <bo@example.test>");
    expect(within(sheet).getByLabelText("Subject")).toHaveValue("Re: Lunch");
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    const reply = sends()[0];
    expect(reply).toEqual(expect.objectContaining({ inReplyTo: 11, to: ["Bo <bo@example.test>"], subject: "Re: Lunch" }));
    expect(reply.text).toMatch(/wrote:\n\n> Shall we\?$/);
    expect(reply.html).toContain("<blockquote><p>Shall we?</p></blockquote>");
    expect(reply.forward).toBeUndefined();
  });

  it("replies where the message asks replies to go", async () => {
    const sheet = await answer("Reply", { ...CONVERSATION.messages[0], replyTo: [{ name: "Lunch club", address: "club@example.test" }] });
    expect(within(sheet).getByLabelText("To")).toHaveValue("Lunch club <club@example.test>");
  });

  it("replies to all but the person themselves", async () => {
    const sheet = await answer("Reply all", {
      ...CONVERSATION.messages[0],
      to: [
        { name: null, address: "ADA@gmail.com" },
        { name: "Cy", address: "cy@example.test" },
      ],
      cc: [
        { name: "Di", address: "di@example.test" },
        { name: "Bo again", address: "bo@example.test" },
      ],
    });
    expect(within(sheet).getByLabelText("To")).toHaveValue("Bo <bo@example.test>");
    expect(within(sheet).getByLabelText("Cc")).toHaveValue("Cy <cy@example.test>, Di <di@example.test>");
  });

  it("passes a message on with its attachments, once it's said who to", async () => {
    const sheet = await answer("Forward");
    expect(within(sheet).getByLabelText("To")).toHaveValue("");
    expect(within(sheet).getByLabelText("Subject")).toHaveValue("Fwd: Lunch");
    expect(within(sheet).getByText(/Its attachments are included: menu\.pdf/)).toBeInTheDocument();
    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "cy@example.test" } });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    const forward = sends()[0];
    expect(forward).toEqual(expect.objectContaining({ forward: 11, to: ["cy@example.test"] }));
    expect(forward.text).toContain("---------- Forwarded message ----------");
    expect(forward.inReplyTo).toBeUndefined();
  });

  it("uploads attachments as they're added, and sends them by their ids", async () => {
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    const sheet = screen.getByRole("dialog", { name: "New message" });
    const file = new File(["hello"], "notes.txt", { type: "text/plain" });
    await act(async () => {
      fireEvent.change(within(sheet).getByLabelText("Files to attach"), { target: { files: [file] } });
    });
    const upload = sent.find((request) => request.path.startsWith("/mail/uploads"));
    expect(upload?.path).toBe("/mail/uploads?name=notes.txt");
    expect(upload?.body).toBe(file);
    await waitFor(() => expect(within(sheet).getByRole("button", { name: "Remove notes.txt" })).toBeInTheDocument());
    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "bo@example.test" } });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Notes" } });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(sends()[0]).toEqual(expect.objectContaining({ attachments: ["up1"] }));
  });

  it("keeps a name with a comma in it whole, as it replies and as it's typed", async () => {
    const sheet = await answer("Reply", { ...CONVERSATION.messages[0], from: [{ name: "Doe, Jane", address: "jane@example.test" }] });
    expect(within(sheet).getByLabelText("To")).toHaveValue('"Doe, Jane" <jane@example.test>');
    fireEvent.click(within(sheet).getByRole("button", { name: "Cc, Bcc" }));
    fireEvent.change(within(sheet).getByLabelText("Cc"), {
      target: { value: '"Roe; Rick" <rick@example.test>, Bo <bo@example.test>;; cy@example.test' },
    });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(sends()[0]).toEqual(
      expect.objectContaining({
        to: ['"Doe, Jane" <jane@example.test>'],
        cc: ['"Roe; Rick" <rick@example.test>', "Bo <bo@example.test>", "cy@example.test"],
      }),
    );
  });

  it("keeps a subject alone as a draft when closed, and nothing for a reply nothing's been written in", async () => {
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    const sheet = screen.getByRole("dialog", { name: "New message" });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Plans" } });
    await act(async () => {
      within(sheet).getByRole("button", { name: "Close" }).click();
    });
    const drafts = () => sent.filter((request) => request.path.startsWith("/mail/drafts"));
    expect(drafts()).toEqual([
      { method: "POST", path: "/mail/drafts", body: expect.objectContaining({ kind: "new", subject: "Plans" }) },
    ]);
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("Saved to Drafts.");

    const reply = await (async () => {
      const reader = screen.getByRole("region", { name: "Conversation" });
      const list = screen.getByRole("region", { name: "Conversations" });
      await act(async () => {
        (await within(list).findByText("Lunch")).closest("button")!.click();
      });
      await act(async () => {
        (await within(reader).findByRole("button", { name: "Reply" })).click();
      });
      return screen.getByRole("dialog", { name: "Reply" });
    })();
    await act(async () => {
      within(reply).getByRole("button", { name: "Close" }).click();
    });
    expect(drafts()).toHaveLength(1);
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });

  it("does not send when Enter is pressed in a field, and does on ⌘↩", async () => {
    const sheet = await answer("Reply");
    const to = within(sheet).getByLabelText("To");
    const enter = new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true });
    to.dispatchEvent(enter);
    expect(enter.defaultPrevented).toBe(true);
    expect(sends()).toEqual([]);
    expect(screen.getByRole("dialog", { name: "Reply" })).toBeInTheDocument();

    await act(async () => {
      fireEvent.keyDown(to, { key: "Enter", metaKey: true });
    });
    expect(sends()).toHaveLength(1);
  });

  it("doesn't offer a reply or a forward until the message is copied", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations/1")
        return Promise.resolve(
          json({
            ...CONVERSATION,
            messages: [
              {
                ...CONVERSATION.messages[0],
                downloaded: false,
                waiting: "Uncloud is downloading this message now. It shows here once it has.",
                text: null,
                replyTo: [],
                to: [
                  { name: null, address: "ada@gmail.com" },
                  { name: "Cy", address: "cy@example.test" },
                ],
              },
            ],
          }),
        );
      return base(input, init);
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    await act(async () => {
      (await within(list).findByText("Lunch")).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    // What the host says is happening to it, then why replying waits.
    expect(
      await within(reader).findByText(
        /^Uncloud is downloading this message now\. It shows here once it has\. You can reply or forward once it’s here,/,
      ),
    ).toBeInTheDocument();
    expect(within(reader).queryByRole("button", { name: "Reply" })).not.toBeInTheDocument();
    expect(within(reader).queryByRole("button", { name: "Reply all" })).not.toBeInTheDocument();
    expect(within(reader).queryByRole("button", { name: "Forward" })).not.toBeInTheDocument();
  });

  it("doesn't say a message thrown away before it was copied will still arrive", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations/1")
        return Promise.resolve(
          json({
            ...CONVERSATION,
            messages: [
              {
                ...CONVERSATION.messages[0],
                downloaded: false,
                deletedAt: "2026-12-04T00:00:00Z",
                waiting: "This message went into Trash before it was copied, so there’s no more of it to show.",
                text: null,
              },
            ],
          }),
        );
      return base(input, init);
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    await act(async () => {
      (await within(list).findByText("Lunch")).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    expect(
      await within(reader).findByText(
        "This message went into Trash before it was copied, so there’s no more of it to show.",
      ),
    ).toBeInTheDocument();
    expect(within(reader).queryByText(/You can reply or forward once/)).not.toBeInTheDocument();
  });

  it("signs out when sending is refused because the session has ended", async () => {
    const onSignedOut = vi.fn();
    await act(async () => {
      render(<Mail onSignedOut={onSignedOut} />);
    });
    await screen.findByRole("navigation", { name: "Mailboxes" });
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    const sheet = screen.getByRole("dialog", { name: "New message" });
    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "bo@example.test" } });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Plans" } });
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/send") return Promise.resolve(json({ detail: "Sign in again to continue." }, 401));
      return base(input, init);
    });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(onSignedOut).toHaveBeenCalledTimes(1);
  });

  it("replies to a message the person sent themselves by writing to whoever they sent it to", async () => {
    const own = {
      ...CONVERSATION.messages[0],
      from: [{ name: "Ada", address: "ada@gmail.com" }],
      to: [{ name: "Cy", address: "cy@example.test" }],
      cc: [{ name: "Di", address: "di@example.test" }],
    };
    let sheet = await answer("Reply", own);
    expect(within(sheet).getByLabelText("To")).toHaveValue("Cy <cy@example.test>");
    cleanup();
    sent = [];
    sheet = await answer("Reply all", own);
    expect(within(sheet).getByLabelText("To")).toHaveValue("Cy <cy@example.test>");
    expect(within(sheet).getByLabelText("Cc")).toHaveValue("Di <di@example.test>");
  });

  it("doesn't offer reply all when it would only reach the person themselves", async () => {
    const base = globalThis.fetch;
    const message = {
      ...CONVERSATION.messages[0],
      to: [{ name: null, address: "ada@gmail.com" }],
      cc: [{ name: null, address: "ADA@gmail.com" }],
    };
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations/1") return Promise.resolve(json({ ...CONVERSATION, messages: [message] }));
      return base(input, init);
    });
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    await act(async () => {
      (await within(list).findByText("Lunch")).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    expect(await within(reader).findByRole("button", { name: "Reply" })).toBeInTheDocument();
    expect(within(reader).queryByRole("button", { name: "Reply all" })).not.toBeInTheDocument();
  });

  it("quotes as much of a long message as anybody reads, and says where it stops", async () => {
    const sheet = await answer("Reply", { ...CONVERSATION.messages[0], text: "word ".repeat(10_000) });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    const reply = sends()[0];
    expect(reply.text).toContain("[The rest of this message isn’t quoted.]");
    expect((reply.text as string).length).toBeLessThan(25_000);
  });

  it("can't name what it answers once the copy's index is rebuilt, and says so", async () => {
    let sheet = await answer("Reply");
    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 1, conversations: [], many: false, reset: true });
    });
    expect(within(sheet).getByText(/re-synced your mail/)).toBeInTheDocument();
    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(true);
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(asked).toHaveBeenCalledTimes(1);
    expect(sends()[0].inReplyTo).toBeUndefined();
    expect(sends()[0].to).toEqual(["Bo <bo@example.test>"]);

    cleanup();
    sent = [];
    answerChanges = null;
    sheet = await answer("Forward");
    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "cy@example.test" } });
    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 1, conversations: [], many: false, reset: true });
    });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(within(sheet).getByRole("alert")).toHaveTextContent("can’t find the message you’re forwarding");
    expect(sends()).toEqual([]);
  });

  it("names what it answers again once keeping it finds the message by its Message-ID", async () => {
    const sheet = await answer("Reply");
    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 1, conversations: [], many: false, reset: true });
    });
    expect(within(sheet).getByText(/re-synced your mail/)).toBeInTheDocument();

    // Kept a moment after a change, without its number: the host finds the message by its Message-ID.
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Re: Lunch on Friday" } });
    await waitFor(() => expect(sent.some((request) => request.path === "/mail/drafts")).toBe(true), { timeout: 3000 });
    const saved = sent.find((request) => request.path === "/mail/drafts")!.body as Record<string, unknown>;
    expect(saved.inReplyTo).toBeUndefined();
    expect(saved.answers).toBe("<11@example.test>");
    await waitFor(() => expect(within(sheet).queryByText(/re-synced your mail/)).not.toBeInTheDocument());

    const asked = vi.spyOn(window, "confirm");
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(asked).not.toHaveBeenCalled();
    expect(sends()[0]).toEqual(expect.objectContaining({ inReplyTo: 11, draft: "d1" }));
  });

  it("waits for a save on its way before deciding what it answers is lost", async () => {
    const sheet = await answer("Reply");
    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 1, conversations: [], many: false, reset: true });
    });
    // The save that will find the message is still on its way when Send is pressed.
    let answerSave: (() => void) | null = null;
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/drafts" && init?.method === "POST") {
        sent.push({ method: "POST", path, body: readBody(init?.body) });
        return new Promise<Response>((resolve) => {
          answerSave = () => resolve(json({ ...KEPT, id: "d1", inReplyTo: 11, forward: null, lost: false }));
        });
      }
      return base(input, init);
    });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Re: Lunch on Friday" } });
    await waitFor(() => expect(answerSave).not.toBeNull(), { timeout: 3000 });
    const asked = vi.spyOn(window, "confirm");
    act(() => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    await act(async () => {
      answerSave!();
    });
    await waitFor(() => expect(sends()).toHaveLength(1));
    expect(asked).not.toHaveBeenCalled();
    expect(sends()[0]).toEqual(expect.objectContaining({ inReplyTo: 11, draft: "d1" }));
  });

  it("forgets the message it found again once the index is rebuilt again", async () => {
    const sheet = await answer("Reply");
    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 1, conversations: [], many: false, reset: true });
    });
    // Answered: the next change comes on the next request.
    answerChanges = null;
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Re: Lunch on Friday" } });
    await waitFor(() => expect(within(sheet).queryByText(/re-synced your mail/)).not.toBeInTheDocument(), {
      timeout: 3000,
    });

    // Rebuilt again: the number found before may be another message's now.
    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 1, conversations: [], many: false, reset: true });
    });
    expect(within(sheet).getByText(/re-synced your mail/)).toBeInTheDocument();
    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(true);
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(asked).toHaveBeenCalledTimes(1);
    expect(sends()[0].inReplyTo).toBeUndefined();
  });

  it("says the message is lost again once a later save can't find it", async () => {
    const sheet = await answer("Reply");
    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 1, conversations: [], many: false, reset: true });
    });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Re: Lunch on Friday" } });
    await waitFor(() => expect(sent.some((request) => request.path === "/mail/drafts")).toBe(true), { timeout: 3000 });
    await waitFor(() => expect(within(sheet).queryByText(/re-synced your mail/)).not.toBeInTheDocument());

    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      const method = init?.method ?? "GET";
      if (method !== "GET" && (path === "/mail/drafts" || path.startsWith("/mail/drafts/"))) {
        sent.push({ method, path, body: readBody(init?.body) });
        return Promise.resolve(json({ ...KEPT, id: "d1", inReplyTo: null, forward: null, lost: true }));
      }
      return base(input, init);
    });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Re: Lunch on Monday" } });
    await waitFor(() => expect(within(sheet).getByText(/re-synced your mail/)).toBeInTheDocument(), { timeout: 3000 });

    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(false);
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    expect(asked).toHaveBeenCalledTimes(1);
    expect(sends()).toEqual([]);
  });

  it("attaches files dropped on what's being written", async () => {
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    const sheet = screen.getByRole("dialog", { name: "New message" });
    const file = new File(["hello"], "notes.txt", { type: "text/plain" });
    const text = within(sheet).getByRole("textbox", { name: "Message" });
    document.elementFromPoint ??= () => null;
    await act(async () => {
      fireEvent.drop(text, { dataTransfer: { files: [file], types: ["Files"], getData: () => "" } });
    });
    expect(sent.find((request) => request.path.startsWith("/mail/uploads"))?.body).toBe(file);
  });

  it("asks before throwing away what's written, and throws the draft away too", async () => {
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    const sheet = screen.getByRole("dialog", { name: "New message" });
    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "bo@example.test" } });
    // Kept a moment after the last change.
    await waitFor(() => expect(sent.some((request) => request.path === "/mail/drafts")).toBe(true), { timeout: 3000 });
    expect(within(sheet).getByText("Saved to Drafts")).toBeInTheDocument();
    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(false);
    await act(async () => {
      within(sheet).getByRole("button", { name: "Discard" }).click();
    });
    expect(asked).toHaveBeenCalledTimes(1);
    expect(screen.getByRole("dialog", { name: "New message" })).toBeInTheDocument();
    asked.mockReturnValueOnce(true);
    await act(async () => {
      within(sheet).getByRole("button", { name: "Discard" }).click();
    });
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(sent).toContainEqual({ method: "DELETE", path: "/mail/drafts/d1", body: undefined });
  });

  it("names the message a reply answers, so a rebuilt index can find it again", async () => {
    const sheet = await answer("Reply");
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Re: Lunch tomorrow" } });
    await waitFor(() => expect(sent.some((request) => request.path === "/mail/drafts")).toBe(true), { timeout: 3000 });
    expect(sent.find((request) => request.path === "/mail/drafts")?.body).toEqual(
      expect.objectContaining({ kind: "reply", inReplyTo: 11, answers: "<11@example.test>" }),
    );
  });

  it("doesn’t close while an attachment is still uploading", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/mail/uploads")) return new Promise(() => {});
      return base(input, init);
    });
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    const sheet = screen.getByRole("dialog", { name: "New message" });
    const file = new File(["hello"], "notes.txt", { type: "text/plain" });
    await act(async () => {
      fireEvent.change(within(sheet).getByLabelText("Files to attach"), { target: { files: [file] } });
    });
    await act(async () => {
      within(sheet).getByRole("button", { name: "Close" }).click();
    });
    expect(screen.getByRole("dialog", { name: "New message" })).toBeInTheDocument();
    expect(within(sheet).getByRole("alert")).toHaveTextContent("Wait for the attachments to finish uploading.");
    expect(sent.filter((request) => request.path.startsWith("/mail/drafts"))).toEqual([]);
  });
});

describe("Drafts saved here", () => {
  beforeEach(() => {
    kept = [
      {
        id: "d1",
        kind: "reply",
        account: "a1",
        to: ["Bo <bo@example.test>"],
        subject: "Re: Lunch",
        snippet: "Friday works.",
        attachments: 1,
        saved: "2026-12-04T10:00:00Z",
      },
    ];
    boxes = structuredClone(BOXES);
    boxes.together.push({ id: "drafts", name: "Drafts", role: "drafts", unread: null });
  });

  it("are counted beside Drafts and shown at the top of it", async () => {
    await show();
    const nav = screen.getByRole("navigation", { name: "Mailboxes" });
    const box = await within(nav).findByRole("button", { name: /Drafts/ });
    await waitFor(() => expect(within(box).getByLabelText("1 saved here")).toBeInTheDocument());
    await act(async () => {
      box.click();
    });
    const shown = await screen.findByRole("list", { name: "Drafts saved here" });
    expect(within(shown).getByText("To Bo <bo@example.test>")).toBeInTheDocument();
    expect(within(shown).getByText("Re: Lunch")).toBeInTheDocument();
    expect(screen.queryByText("Nothing here.")).not.toBeInTheDocument();
  });

  it("open as they were, and go once they're sent", async () => {
    await show();
    await act(async () => {
      within(screen.getByRole("navigation", { name: "Mailboxes" })).getByRole("button", { name: /Drafts/ }).click();
    });
    await act(async () => {
      within(await screen.findByRole("list", { name: "Drafts saved here" })).getByRole("button").click();
    });
    const sheet = await screen.findByRole("dialog", { name: "Reply" });
    expect(within(sheet).getByLabelText("To")).toHaveValue("Bo <bo@example.test>");
    expect(within(sheet).getByLabelText("Subject")).toHaveValue("Re: Lunch");
    expect(within(sheet).getByRole("textbox", { name: "Message" })).toHaveTextContent("Friday works.");
    expect(within(sheet).getByRole("button", { name: "Remove map.png" })).toBeInTheDocument();
    expect(within(sheet).getByText("Saved to Drafts")).toBeInTheDocument();
    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(false);
    await act(async () => {
      within(sheet).getByRole("button", { name: "Discard" }).click();
    });
    expect(asked).toHaveBeenCalledTimes(1);
    expect(screen.getByRole("dialog", { name: "Reply" })).toBeInTheDocument();
    expect(sent.some((request) => request.method === "DELETE")).toBe(false);
    asked.mockRestore();

    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    const sending = sent.find((request) => request.path === "/mail/send")?.body as Record<string, unknown>;
    expect(sending).toEqual(
      expect.objectContaining({ draft: "d1", inReplyTo: 11, attachments: ["up9"], to: ["Bo <bo@example.test>"] }),
    );
    expect(sending.html).toContain("<p>Friday works.</p>");
    // Nothing kept after it went.
    expect(sent.filter((request) => request.path.startsWith("/mail/drafts/"))).toEqual([]);
  });

  it("open from the alias they were to go from, while it still works", async () => {
    accounts = [
      account("a1", "ada@gmail.com", {
        aliases: [
          { address: "desk@ada.example", name: null, state: "works", detail: null, checkedAt: null },
          { address: "old@ada.example", name: null, state: "rewritten", detail: null, checkedAt: null },
        ],
      }),
    ];
    let from = "desk@ada.example";
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/drafts/d1") return Promise.resolve(json({ ...KEPT, from }));
      return base(input, init);
    });
    const open = async () => {
      await act(async () => {
        within(screen.getByRole("navigation", { name: "Mailboxes" })).getByRole("button", { name: /Drafts/ }).click();
      });
      await act(async () => {
        within(await screen.findByRole("list", { name: "Drafts saved here" })).getByRole("button").click();
      });
      return screen.findByRole("dialog", { name: "Reply" });
    };
    await show();
    let sheet = await open();
    expect(within(sheet).getByLabelText("From")).toHaveValue("a1 desk@ada.example");
    await act(async () => {
      within(sheet).getByRole("button", { name: "Close" }).click();
    });

    // One that stopped working since isn't offered, so the draft goes from the account until another is chosen.
    from = "old@ada.example";
    sheet = await open();
    expect(within(sheet).getByLabelText("From")).toHaveValue("a1 ada@gmail.com");
  });

  it("say what a forward passes on, as it did when it was started", async () => {
    kept = [{ ...kept[0], kind: "forward", subject: "Fwd: Lunch" }];
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/drafts/d1")
        return Promise.resolve(
          json({ ...KEPT, kind: "forward", inReplyTo: null, forward: 11, subject: "Fwd: Lunch", passing: ["menu.pdf", null] }),
        );
      return base(input, init);
    });
    await show();
    await act(async () => {
      within(screen.getByRole("navigation", { name: "Mailboxes" })).getByRole("button", { name: /Drafts/ }).click();
    });
    await act(async () => {
      within(await screen.findByRole("list", { name: "Drafts saved here" })).getByRole("button").click();
    });
    const sheet = await screen.findByRole("dialog", { name: "Forward" });
    expect(within(sheet).getByText("Its attachments are included: menu.pdf, an attachment.")).toBeInTheDocument();
  });

  it("open from their text when they were kept without HTML", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/drafts/d1") return Promise.resolve(json({ ...KEPT, html: "", text: "Plain words.\n\n> Shall we?" }));
      return base(input, init);
    });
    await show();
    await act(async () => {
      within(screen.getByRole("navigation", { name: "Mailboxes" })).getByRole("button", { name: /Drafts/ }).click();
    });
    await act(async () => {
      within(await screen.findByRole("list", { name: "Drafts saved here" })).getByRole("button").click();
    });
    const sheet = await screen.findByRole("dialog", { name: "Reply" });
    const message = within(sheet).getByRole("textbox", { name: "Message" });
    expect(message).toHaveTextContent("Plain words.");
    expect(message.querySelector("blockquote")).toHaveTextContent("Shall we?");
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    const sending = sent.find((request) => request.path === "/mail/send")?.body as Record<string, unknown>;
    // The blank line stays the one between the paragraph and the quote, not a second one.
    expect(sending.text).toBe("Plain words.\n\n> Shall we?");
  });
});

describe("The editor's Quote", () => {
  it("quotes a list without taking its item out of it, and takes only the quote off again", () => {
    const { nodes } = mailSchema;
    const doc = nodes.doc.create(null, [
      nodes.bullet_list.create(null, [nodes.list_item.create(null, [nodes.paragraph.create(null, [mailSchema.text("one")])])]),
    ]);
    let state = EditorState.create({ doc, selection: TextSelection.create(doc, 4) });
    const apply = () => toggleQuote(state, (tr) => (state = state.apply(tr)));
    expect(apply()).toBe(true);
    expect(state.doc.toString()).toBe('doc(blockquote(bullet_list(list_item(paragraph("one")))))');
    expect(apply()).toBe(true);
    expect(state.doc.toString()).toBe('doc(bullet_list(list_item(paragraph("one"))))');

    const plain = nodes.doc.create(null, [nodes.paragraph.create(null, [mailSchema.text("two")])]);
    state = EditorState.create({ doc: plain, selection: TextSelection.create(plain, 2) });
    apply();
    expect(state.doc.toString()).toBe('doc(blockquote(paragraph("two")))');
    apply();
    expect(state.doc.toString()).toBe('doc(paragraph("two"))');
  });
});

describe("The editor's Enter in a signature", () => {
  const { nodes } = mailSchema;
  const doc = nodes.doc.create(null, [
    nodes.paragraph.create(null, mailSchema.text("Hello")),
    nodes.signature.create(null, [nodes.paragraph.create(null, mailSchema.text("Ada"))]),
  ]);
  const at = (pos: number) => EditorState.create({ doc, selection: TextSelection.create(doc, pos) });

  it("starts a line, not a paragraph, inside the signature", () => {
    // After "Ada": the paragraph 0–7, the signature from 7, its paragraph from 8, "Ada" 9–12.
    let state = at(12);
    expect(breakInSignature(state, (transaction) => (state = state.apply(transaction)))).toBe(true);
    const signature = state.doc.child(1);
    expect(signature.childCount).toBe(1);
    expect(signature.child(0).lastChild?.type).toBe(nodes.hard_break);
  });

  it("leaves Enter elsewhere to make a paragraph", () => {
    expect(breakInSignature(at(6), () => {})).toBe(false);
  });
});

describe("Mail in the sidebar", () => {
  it("is there for whoever has mail turned on", async () => {
    const user = {
      id: "u1",
      username: "ada",
      displayName: "Ada",
      isAdmin: false,
      createdAt: "2026-01-01T00:00:00Z",
      disabledAt: null,
    };
    let mail = false;
    vi.stubGlobal("fetch", (input: RequestInfo | URL) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/session"))
        return Promise.resolve(json({ setupNeeded: false, hostConfigured: true, user, mail }));
      if (path.startsWith("/library"))
        return Promise.resolve(json({ rootPath: "/Uncloud", name: "Uncloud", hostRoot: null, canPickFolder: false }));
      if (path.startsWith("/imports/job")) return Promise.resolve(json({ job: null }));
      if (path === "/uploads") return Promise.resolve(json([]));
      if (path.startsWith("/files")) return Promise.resolve(json({ path: "", entries: [], parent: null }));
      return Promise.resolve(json({ detail: "Not here." }, 404));
    });
    render(<App />);
    await waitForElementToBeRemoved(() => screen.queryByText(/Opening Uncloud/i), { timeout: 4000 });
    expect(screen.queryByRole("button", { name: "Mail" })).not.toBeInTheDocument();

    // Turned on under People meanwhile: it's there by the next page.
    mail = true;
    await act(async () => {
      screen.getByRole("button", { name: "Shared links" }).click();
    });
    expect(await screen.findByRole("button", { name: "Mail" })).toBeInTheDocument();
  });

  it("is there straight after signing in, though signing in doesn't say", async () => {
    const user = {
      id: "u1",
      username: "ada",
      displayName: "Ada",
      isAdmin: false,
      createdAt: "2026-01-01T00:00:00Z",
      disabledAt: null,
    };
    let signedIn = false;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/session" && init?.method === "POST") {
        signedIn = true;
        return Promise.resolve(json({ user }));
      }
      if (path.startsWith("/session"))
        return Promise.resolve(
          json({ setupNeeded: false, hostConfigured: true, user: signedIn ? user : null, mail: signedIn }),
        );
      if (path.startsWith("/library"))
        return Promise.resolve(json({ rootPath: "/Uncloud", name: "Uncloud", hostRoot: null, canPickFolder: false }));
      if (path.startsWith("/imports/job")) return Promise.resolve(json({ job: null }));
      if (path === "/uploads") return Promise.resolve(json([]));
      if (path.startsWith("/files")) return Promise.resolve(json({ path: "", entries: [], parent: null }));
      return Promise.resolve(json({ detail: "Not here." }, 404));
    });
    render(<App />);
    fireEvent.change(await screen.findByLabelText("Username"), { target: { value: "ada" } });
    fireEvent.change(screen.getByLabelText("Password"), { target: { value: "correct horse" } });
    await act(async () => {
      fireEvent.submit(screen.getByLabelText("Password").closest("form")!);
    });
    expect(await screen.findByRole("button", { name: "Mail" })).toBeInTheDocument();
  });

  it("counts what's unread in the inboxes, and keeps counting as the copy changes", async () => {
    const user = {
      id: "u1",
      username: "ada",
      displayName: "Ada",
      isAdmin: false,
      createdAt: "2026-01-01T00:00:00Z",
      disabledAt: null,
    };
    let unread = 0;
    let answer: ((body: unknown) => void) | null = null;
    vi.stubGlobal("fetch", (input: RequestInfo | URL) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/session"))
        return Promise.resolve(json({ setupNeeded: false, hostConfigured: true, user, mail: true }));
      if (path.startsWith("/library"))
        return Promise.resolve(json({ rootPath: "/Uncloud", name: "Uncloud", hostRoot: null, canPickFolder: false }));
      if (path.startsWith("/imports/job")) return Promise.resolve(json({ job: null }));
      if (path === "/uploads") return Promise.resolve(json([]));
      if (path.startsWith("/files")) return Promise.resolve(json({ path: "", entries: [], parent: null }));
      if (path === "/mail/mailboxes") {
        const counted = structuredClone(BOXES);
        counted.together[0].unread = unread;
        return Promise.resolve(json(counted));
      }
      if (path.startsWith("/mail/changes"))
        return new Promise<Response>((resolve) => {
          answer = (body) => resolve(json(body));
        });
      return Promise.resolve(json({ detail: "Not here." }, 404));
    });
    render(<App />);
    await waitForElementToBeRemoved(() => screen.queryByText(/Opening Uncloud/i), { timeout: 4000 });

    // Read, and nothing unread: no badge.
    await waitFor(() => expect(answer).not.toBeNull());
    const mail = screen.getByRole("button", { name: "Mail" });
    expect(mail.querySelector(".nav-count")).toBeNull();

    // Mail arrives: counted again, kept short on the badge and said in full.
    unread = 120;
    await act(async () => {
      answer!({ cursor: 9, conversations: [3], many: false, reset: false });
    });
    expect(await screen.findByRole("button", { name: "Mail, 120 unread" })).toBeInTheDocument();
    expect(mail.querySelector(".nav-count")).toHaveTextContent("99+");
  });

  it("asks again for a count it couldn't read, instead of leaving it behind", async () => {
    const user = {
      id: "u1",
      username: "ada",
      displayName: "Ada",
      isAdmin: false,
      createdAt: "2026-01-01T00:00:00Z",
      disabledAt: null,
    };
    let mailboxReads = 0;
    const changes: string[] = [];
    const pending: ((body: unknown) => void)[] = [];
    const realTimeout = window.setTimeout.bind(window);
    // The retry waits half a minute. This test doesn't: that wait is skipped, and every shorter one is left alone.
    vi.spyOn(window, "setTimeout").mockImplementation(((handler: TimerHandler, timeout?: number) => {
      const ms = typeof timeout === "number" ? timeout : 0;
      return realTimeout(handler, ms >= 30000 ? 0 : ms);
    }) as typeof window.setTimeout);
    vi.stubGlobal("fetch", (input: RequestInfo | URL) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/session"))
        return Promise.resolve(json({ setupNeeded: false, hostConfigured: true, user, mail: true }));
      if (path.startsWith("/library"))
        return Promise.resolve(json({ rootPath: "/Uncloud", name: "Uncloud", hostRoot: null, canPickFolder: false }));
      if (path.startsWith("/imports/job")) return Promise.resolve(json({ job: null }));
      if (path === "/uploads") return Promise.resolve(json([]));
      if (path.startsWith("/files")) return Promise.resolve(json({ path: "", entries: [], parent: null }));
      if (path === "/mail/mailboxes") {
        mailboxReads += 1;
        if (mailboxReads === 2) return Promise.resolve(json({ detail: "Busy." }, 500));
        const counted = structuredClone(BOXES);
        counted.cursor = mailboxReads === 1 ? 5 : 12;
        counted.together[0].unread = mailboxReads === 1 ? 1 : 4;
        return Promise.resolve(json(counted));
      }
      if (path.startsWith("/mail/changes")) {
        changes.push(path);
        return new Promise<Response>((resolve) => {
          pending.push((body) => resolve(json(body)));
        });
      }
      return Promise.resolve(json({ detail: "Not here." }, 404));
    });
    render(<App />);
    await waitForElementToBeRemoved(() => screen.queryByText(/Opening Uncloud/i), { timeout: 4000 });
    await waitFor(() => expect(changes).toEqual(["/mail/changes?since=5&wait=25"]));
    expect(screen.getByRole("button", { name: "Mail, 1 unread" })).toBeInTheDocument();

    // The copy changed, but counting it failed. The next wait is still from before that change.
    await act(async () => {
      pending[0]!({ cursor: 9, conversations: [3], many: false, reset: false });
    });
    await waitFor(() => expect(changes).toHaveLength(2));
    expect(changes[1]).toBe("/mail/changes?since=5&wait=25");
    expect(screen.getByRole("button", { name: "Mail, 1 unread" })).toBeInTheDocument();

    await act(async () => {
      pending[1]!({ cursor: 9, conversations: [3], many: false, reset: false });
    });
    expect(await screen.findByRole("button", { name: "Mail, 4 unread" })).toBeInTheDocument();
  });
});

describe("Mail's count for the sidebar", () => {
  it("is handed over each time the mailboxes are read", async () => {
    const counts: number[] = [];
    await act(async () => {
      render(<Mail onSignedOut={() => {}} onUnread={(count) => counts.push(count)} />);
    });
    await screen.findByRole("navigation", { name: "Mailboxes" });
    expect(counts.at(-1)).toBe(1);

    boxes.together[0].unread = 0;
    await waitFor(() => expect(answerChanges).not.toBeNull());
    await act(async () => {
      answerChanges!({ cursor: 9, conversations: [1], many: false, reset: false });
    });
    await waitFor(() => expect(counts.at(-1)).toBe(0));
  });
});

describe("Removing mail from the provider", () => {
  // Whether the host's backups are on, and what the last removal setting saved was.
  let backupsOn: boolean;
  let patched: unknown[];

  beforeEach(() => {
    backupsOn = true;
    patched = [];
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      const method = init?.method ?? "GET";
      if (path === "/backups/available") return Promise.resolve(json({ configured: backupsOn }));
      if (path.startsWith("/mail/accounts/a1/removal"))
        return Promise.resolve(json({ backups: backupsOn, messages: 41203, notCopied: 12 }));
      if (path === "/mail/accounts/a1" && method === "PATCH") {
        const { removal } = readBody(init?.body) as { removal: { unit: string; amount: number } };
        patched.push(removal);
        accounts = [{ ...accounts[0], removal: { ...removal, since: "2026-12-06T10:00:00Z" } as MailAccount["removal"] }];
        return Promise.resolve(json(accounts[0]));
      }
      return base(input, init);
    });
  });

  async function openAccounts() {
    await showAccounts();
  }

  it("says how many messages would go, and saves only once that's agreed to", async () => {
    await openAccounts();
    expect(await screen.findByText("Remove from Gmail after it’s copied")).toBeInTheDocument();
    expect(screen.getByText("Never")).toBeInTheDocument();
    await act(async () => {
      (await screen.findByRole("button", { name: "Change when ada@gmail.com’s mail leaves Gmail" })).click();
    });
    fireEvent.change(screen.getByLabelText("Remove from Gmail after it’s copied"), { target: { value: "custom" } });
    fireEvent.change(screen.getByLabelText("How many"), { target: { value: "3" } });
    fireEvent.change(screen.getByLabelText("Hours, days, weeks, months or years"), { target: { value: "weeks" } });

    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(false).mockReturnValueOnce(true);
    await act(async () => {
      screen.getByRole("button", { name: "Save" }).click();
    });
    expect(asked).toHaveBeenCalledWith(
      "This will remove 41,203 messages from Gmail after Uncloud’s next backup. Another 12 messages will follow once " +
        "they’re copied and backed up. They stay here, and in Uncloud’s backups. Go ahead?",
    );
    // Said no: nothing saved.
    expect(patched).toEqual([]);

    await act(async () => {
      screen.getByRole("button", { name: "Save" }).click();
    });
    expect(patched).toEqual([{ unit: "weeks", amount: 3 }]);
    expect(screen.getByRole("status")).toHaveTextContent(
      "ada@gmail.com: Mail is removed from Gmail 3 weeks after it arrives, once it’s copied and backed up.",
    );
  });

  it("turns it off without asking", async () => {
    accounts = [account("a1", "ada@gmail.com", { removal: { unit: "hours", amount: 0, since: "2026-12-01T00:00:00Z" } })];
    await openAccounts();
    expect(await screen.findByText("Right away")).toBeInTheDocument();
    const asked = vi.spyOn(window, "confirm");
    await act(async () => {
      screen.getByRole("button", { name: "Change when ada@gmail.com’s mail leaves Gmail" }).click();
    });
    expect(screen.getByLabelText("Remove from Gmail after it’s copied")).toHaveValue("now");
    fireEvent.change(screen.getByLabelText("Remove from Gmail after it’s copied"), { target: { value: "never" } });
    await act(async () => {
      screen.getByRole("button", { name: "Save" }).click();
    });
    expect(asked).not.toHaveBeenCalled();
    expect(patched).toEqual([{ unit: "never", amount: 0 }]);
    expect(screen.getByRole("status")).toHaveTextContent("Mail it already removed stays here.");
  });

  it("isn't offered while backups are off", async () => {
    backupsOn = false;
    await openAccounts();
    expect(await screen.findByText(/backups need to be on first/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Change when ada@gmail.com’s mail leaves Gmail" })).not.toBeInTheDocument();
  });

  it("offers only Never once backups are off with it on", async () => {
    backupsOn = false;
    accounts = [account("a1", "ada@gmail.com", { removal: { unit: "days", amount: 30, since: "2026-12-01T00:00:00Z" } })];
    await openAccounts();
    expect(
      await screen.findByText("Uncloud’s backups are off, so no more mail will be removed from Gmail until they’re back on.", { exact: false }),
    ).toBeInTheDocument();
    await act(async () => {
      screen.getByRole("button", { name: "Change when ada@gmail.com’s mail leaves Gmail" }).click();
    });
    const offered = Array.from(
      (screen.getByLabelText("Remove from Gmail after it’s copied") as HTMLSelectElement).options,
    ).filter((each) => !each.disabled);
    expect(offered.map((each) => each.value)).toEqual(["never"]);
  });

  it("warns that deleting the copy deletes what's only here for good", async () => {
    accounts = [
      account("a1", "ada@gmail.com", {
        copy: { ...account("a1", "ada@gmail.com").copy, onlyInUncloud: 41 },
      }),
    ];
    await openAccounts();
    expect(await screen.findByText("41 messages only in Uncloud")).toBeInTheDocument();
    const asked = vi.spyOn(window, "confirm").mockReturnValueOnce(true).mockReturnValueOnce(false);
    await act(async () => {
      screen.getByRole("button", { name: "Disconnect ada@gmail.com" }).click();
    });
    expect(asked.mock.calls[1][0]).toContain(
      "Uncloud has removed (or is removing) 41 messages from Gmail, so they may only be here. OK deletes them for good,",
    );
  });

  it("asks about one message, or none, in words that fit", () => {
    expect(removalQuestion({ backups: true, messages: 1, notCopied: 0 }, "Gmail")).toBe(
      "This will remove 1 message from Gmail after Uncloud’s next backup. It stays here, and in Uncloud’s backups. Go ahead?",
    );
    expect(removalQuestion({ backups: true, messages: 0, notCopied: 0 }, "the mail server")).toBe(
      "Nothing copied so far is old enough to remove from the mail server. Go ahead?",
    );
  });

  it("marks a message that's only in Uncloud", async () => {
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/conversations/1")
        return Promise.resolve(json({ ...CONVERSATION, messages: [{ ...CONVERSATION.messages[0], onlyInUncloud: true }] }));
      return base(input, init);
    });
    await show();
    await act(async () => {
      (await screen.findByText("Lunch")).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    expect(await within(reader).findByText("Only in Uncloud")).toBeInTheDocument();
  });
});

describe("All Mail", () => {
  beforeEach(() => {
    boxes.together.push({ id: "all", name: "All Mail", role: "all", unread: null });
  });

  async function allMail() {
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "All Mail" }).click();
    });
    expect(await screen.findByRole("heading", { name: "All Mail" })).toBeInTheDocument();
    return screen.getByRole("region", { name: "Conversations" });
  }

  it("is listed with the mailboxes, without a count, and read like any other", async () => {
    const list = await allMail();
    expect(asked).toContain("/mail/conversations?mailbox=all");
    expect(await within(list).findByText("Lunch")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "All Mail" })).not.toHaveTextContent(/\d/);
  });

  it("keeps what's archived from it, which is still in All Mail, and lets go of what's deleted", async () => {
    const list = await allMail();
    await act(async () => {
      (await within(list).findByText("Lunch")).closest("button")!.click();
    });
    const reader = screen.getByRole("region", { name: "Conversation" });
    await within(reader).findByRole("heading", { name: "Lunch" });
    await act(async () => {
      within(within(reader).getByRole("toolbar", { name: "Conversation" })).getByRole("button", { name: "Archive" }).click();
    });
    expect(sent).toContainEqual({ method: "POST", path: "/mail/messages/actions", body: { action: "archive", conversations: [1] } });
    expect(within(list).getByText("Lunch")).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("Archived.");

    await act(async () => {
      within(within(reader).getByRole("toolbar", { name: "Conversation" })).getByRole("button", { name: "Delete" }).click();
    });
    expect(within(list).queryByText("Lunch")).not.toBeInTheDocument();
  });

  it("searches what's in it from there, and everything from anywhere else", async () => {
    await allMail();
    fireEvent.change(screen.getByRole("searchbox", { name: "Search All Mail" }), { target: { value: "tickets" } });
    await act(async () => {
      fireEvent.submit(screen.getByRole("search"));
    });
    expect(asked).toContain("/mail/search?q=tickets&mailbox=all");
    expect(await screen.findByRole("heading", { name: "Results for “tickets” in All Mail" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "All Mail" })).toHaveAttribute("aria-current", "page");

    await act(async () => {
      screen.getByRole("button", { name: "Clear search" }).click();
    });
    await act(async () => {
      screen.getByRole("button", { name: /^Inbox/ }).click();
    });
    fireEvent.change(screen.getByRole("searchbox", { name: "Search mail" }), { target: { value: "tickets" } });
    await act(async () => {
      fireEvent.submit(screen.getByRole("search"));
    });
    expect(asked.filter((path) => path.startsWith("/mail/search"))).toEqual(["/mail/search?q=tickets&mailbox=all", "/mail/search?q=tickets"]);
  });
});

describe("Account marks", () => {
  it("are the colors chosen, and a copy kept after its account went takes one no account has", () => {
    const marks = accountMarks(
      [
        { ...account("a1", "ada@gmail.com"), color: "teal" },
        { ...account("a2", "ada@icloud.com"), color: "blue" },
      ],
      ["a1", "a2", "gone"],
    );
    expect([...marks]).toEqual([
      ["a1", 5],
      ["a2", 0],
      ["gone", 1],
    ]);
  });

  it("go by place with a host from before colors, as they did then", () => {
    const marks = accountMarks([account("a1", "ada@gmail.com"), account("a2", "ada@icloud.com")], ["a3"]);
    expect([...marks]).toEqual([
      ["a1", 0],
      ["a2", 1],
      ["a3", 2],
    ]);
  });
});

describe("Signatures", () => {
  const signature = (html: string, text: string, replies = true) => ({ html, text, replies, pictures: [] });
  const sends = () => sent.filter((request) => request.path === "/mail/send").map((request) => request.body as Record<string, unknown>);
  const works = (address: string, fields: Partial<MailAlias> = {}): MailAlias => ({
    address,
    name: null,
    state: "works",
    detail: null,
    checkedAt: "2026-12-04T10:00:00Z",
    ...fields,
  });

  async function write() {
    await show();
    await act(async () => {
      screen.getByRole("button", { name: "Write" }).click();
    });
    return screen.getByRole("dialog", { name: "New message" });
  }

  async function sendIt(sheet: HTMLElement) {
    fireEvent.change(within(sheet).getByLabelText("To"), { target: { value: "bo@example.test" } });
    fireEvent.change(within(sheet).getByLabelText("Subject"), { target: { value: "Plans" } });
    await act(async () => {
      fireEvent.submit(within(sheet).getByLabelText("Subject").closest("form")!);
    });
    return sends().at(-1)!;
  }

  it("starts a new message with its address's signature, marked in the text part with -- ", async () => {
    accounts = [account("a1", "ada@gmail.com", { signature: signature("<p><strong>Ada</strong><br>Engines</p>", "Ada\nEngines") })];
    const sheet = await write();
    const message = within(sheet).getByRole("textbox", { name: "Message" });
    expect(message.querySelector(".mail-signature")).toHaveTextContent("AdaEngines");
    expect(within(sheet).getByRole("button", { name: "Signature" })).toHaveAttribute("aria-pressed", "true");

    const body = await sendIt(sheet);
    expect(body.html).toContain('<div class="mail-signature"><p><strong>Ada</strong><br>Engines</p></div>');
    expect(body.text).toBe("\n\n-- \nAda\nEngines");
  });

  it("takes it out with the Signature button, and puts it back", async () => {
    accounts = [account("a1", "ada@gmail.com", { signature: signature("<p>Ada</p>", "Ada") })];
    const sheet = await write();
    const button = within(sheet).getByRole("button", { name: "Signature" });
    await act(async () => button.click());
    expect(button).toHaveAttribute("aria-pressed", "false");
    expect(within(sheet).getByRole("textbox", { name: "Message" }).querySelector(".mail-signature")).toBeNull();
    await act(async () => button.click());
    expect(within(sheet).getByRole("textbox", { name: "Message" }).querySelector(".mail-signature")).toHaveTextContent("Ada");
  });

  it("goes between a reply and what it quotes, unless it's not for replies", async () => {
    accounts = [account("a1", "ada@gmail.com", { signature: signature("<p>Ada</p>", "Ada") })];
    await show();
    const list = screen.getByRole("region", { name: "Conversations" });
    await act(async () => {
      (await within(list).findByText("Lunch")).closest("button")!.click();
    });
    await act(async () => {
      (await within(screen.getByRole("region", { name: "Conversation" })).findByRole("button", { name: "Reply" })).click();
    });
    const message = within(screen.getByRole("dialog")).getByRole("textbox", { name: "Message" });
    const blocks = [...message.children].map((block) => block.tagName.toLowerCase());
    expect(blocks.slice(0, 2)).toEqual(["p", "div"]);
    expect(blocks.at(-1)).toBe("blockquote");
    cleanup();

    accounts = [account("a1", "ada@gmail.com", { signature: signature("<p>Ada</p>", "Ada", false) })];
    await show();
    await act(async () => {
      (await within(screen.getByRole("region", { name: "Conversations" })).findByText("Lunch")).closest("button")!.click();
    });
    await act(async () => {
      (await within(screen.getByRole("region", { name: "Conversation" })).findByRole("button", { name: "Reply" })).click();
    });
    const sheet = screen.getByRole("dialog");
    expect(within(sheet).getByRole("textbox", { name: "Message" }).querySelector(".mail-signature")).toBeNull();
    expect(within(sheet).getByRole("button", { name: "Signature" })).toHaveAttribute("aria-pressed", "false");
  });

  it("swaps it for the next address's when From changes, and leaves one taken out", async () => {
    accounts = [
      account("a1", "ada@gmail.com", {
        signature: signature("<p>Ada Lovelace</p>", "Ada Lovelace"),
        aliases: [works("shop@ada.example", { signature: signature("<p>Family Shop</p>", "Family Shop") }), works("desk@ada.example")],
      }),
      account("a2", "ada@zoho.example"),
    ];
    const sheet = await write();
    const from = within(sheet).getByLabelText("From");
    const signed = () => within(sheet).getByRole("textbox", { name: "Message" }).querySelector(".mail-signature")?.textContent ?? null;
    expect(signed()).toBe("Ada Lovelace");
    // An alias with its own, then one using its account's, then an address with none at all.
    await act(async () => fireEvent.change(from, { target: { value: "a1 shop@ada.example" } }));
    expect(signed()).toBe("Family Shop");
    await act(async () => fireEvent.change(from, { target: { value: "a1 desk@ada.example" } }));
    expect(signed()).toBe("Ada Lovelace");
    await act(async () => fireEvent.change(from, { target: { value: "a2 ada@zoho.example" } }));
    expect(signed()).toBeNull();
    expect(within(sheet).getByRole("button", { name: "Signature" })).toBeDisabled();
    // Back to one with a signature, it's put back; taken out by hand, changing From leaves it out.
    await act(async () => fireEvent.change(from, { target: { value: "a1 ada@gmail.com" } }));
    expect(signed()).toBe("Ada Lovelace");
    await act(async () => within(sheet).getByRole("button", { name: "Signature" }).click());
    await act(async () => fireEvent.change(from, { target: { value: "a1 shop@ada.example" } }));
    expect(signed()).toBeNull();
  });

  it("leaves out a signature deleted from the message, when From changes", async () => {
    accounts = [
      account("a1", "ada@gmail.com", {
        signature: signature("<p>Ada Lovelace</p>", "Ada Lovelace"),
        aliases: [works("shop@ada.example", { signature: signature("<p>Family Shop</p>", "Family Shop") })],
      }),
    ];
    const sheet = await write();
    const message = within(sheet).getByRole("textbox", { name: "Message" });
    // Deleted in the message itself, not with the button: the editor reads what changed on the page.
    await act(async () => {
      message.querySelector(".mail-signature")!.remove();
      await new Promise((resolve) => setTimeout(resolve, 20));
    });
    await act(async () => fireEvent.change(within(sheet).getByLabelText("From"), { target: { value: "a1 shop@ada.example" } }));
    expect(message.querySelector(".mail-signature")).toBeNull();
  });

  it("doesn't put a signature into a draft opened again without one", async () => {
    accounts = [account("a1", "ada@gmail.com", { aliases: [works("shop@ada.example", { signature: signature("<p>Shop</p>", "Shop") })] })];
    kept = [{ id: "d1", kind: "reply", account: "a1", to: ["Bo <bo@example.test>"], subject: "Re: Lunch", snippet: "Friday works.", attachments: 1, saved: "2026-12-04T10:00:00Z" }];
    boxes = structuredClone(BOXES);
    boxes.together.push({ id: "drafts", name: "Drafts", role: "drafts", unread: null });
    await show();
    await act(async () => {
      within(screen.getByRole("navigation", { name: "Mailboxes" })).getByRole("button", { name: /Drafts/ }).click();
    });
    await act(async () => {
      within(await screen.findByRole("list", { name: "Drafts saved here" })).getByRole("button").click();
    });
    const sheet = await screen.findByRole("dialog", { name: "Reply" });
    await act(async () => fireEvent.change(within(sheet).getByLabelText("From"), { target: { value: "a1 shop@ada.example" } }));
    expect(within(sheet).getByRole("textbox", { name: "Message" }).querySelector(".mail-signature")).toBeNull();
    // Still there to add.
    await act(async () => within(sheet).getByRole("button", { name: "Signature" }).click());
    expect(within(sheet).getByRole("textbox", { name: "Message" }).querySelector(".mail-signature")).toHaveTextContent("Shop");
  });

  it("waits for a picture on its way before saving a signature", async () => {
    let arrive: (response: Response) => void = () => {};
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path === "/mail/pictures") return new Promise<Response>((resolve) => (arrive = resolve));
      if (path.startsWith("/mail/accounts/a1/signatures/")) {
        sent.push({ method: init?.method ?? "GET", path, body: readBody(init?.body) });
        return Promise.resolve(json(accounts[0]));
      }
      return base(input, init);
    });
    await showAccounts();
    const addresses = screen.getByRole("list", { name: "Addresses ada@gmail.com sends as" });
    await act(async () => within(addresses).getByRole("button", { name: /^ada@gmail\.com/ }).click());
    await act(async () => screen.getByRole("button", { name: "Add the signature for ada@gmail.com" }).click());
    const form = screen.getByRole("form", { name: "Signature for ada@gmail.com" });
    await act(async () => {
      fireEvent.change(within(form).getByLabelText("Picture to add"), {
        target: { files: [new File([new Uint8Array([0x89, 0x50, 0x4e, 0x47])], "logo.png", { type: "image/png" })] },
      });
    });
    const save = within(form).getByRole("button", { name: "Save" });
    expect(save).toBeDisabled();
    // Sent anyway, as Enter in a field would: it waits.
    await act(async () => {
      fireEvent.submit(form);
    });
    expect(sent.filter((request) => request.path.startsWith("/mail/accounts/a1/signatures/"))).toEqual([]);
    await act(async () => {
      arrive(json({ id: "a".repeat(32), url: `/api/mail/pictures/${"a".repeat(32)}` }));
    });
    await waitFor(() => expect(sent.filter((request) => request.path.startsWith("/mail/accounts/a1/signatures/"))).toHaveLength(1));
    const body = sent.find((request) => request.path.startsWith("/mail/accounts/a1/signatures/"))!.body as { html: string };
    expect(body.html).toContain(`<img src="/api/mail/pictures/${"a".repeat(32)}"`);
  });

  it("stops at five pictures, which is all a signature holds", async () => {
    const pictures = Array.from({ length: 5 }, (_, n) => ({ id: n.toString(16).padStart(32, "0"), width: 200, alt: "" }));
    accounts = [
      account("a1", "ada@gmail.com", {
        signature: {
          html: pictures.map((picture) => `<p><img src="/api/mail/pictures/${picture.id}" width="200" alt=""></p>`).join(""),
          text: "",
          replies: true,
          pictures,
        },
      }),
    ];
    await showAccounts();
    await act(async () => within(screen.getByRole("list", { name: "Addresses ada@gmail.com sends as" })).getByRole("button", { name: /^ada@gmail\.com/ }).click());
    await act(async () => screen.getByRole("button", { name: "Change the signature for ada@gmail.com" }).click());
    expect(screen.getByRole("button", { name: "Add a picture" })).toBeDisabled();
  });

  it("is shown, written and kept under Accounts, and an alias can use the account's", async () => {
    accounts = [
      account("a1", "ada@gmail.com", {
        signature: signature('<p>Ada<br><a href="https://engines.example">engines.example</a></p>', "Ada\nengines.example"),
        aliases: [works("shop@ada.example", { signature: signature("<p>Shop</p>", "Shop") })],
      }),
    ];
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/mail/accounts/a1/signatures/")) {
        sent.push({ method: init?.method ?? "GET", path, body: readBody(init?.body) });
        return Promise.resolve(json(accounts[0]));
      }
      return base(input, init);
    });
    await showAccounts();
    const addresses = screen.getByRole("list", { name: "Addresses ada@gmail.com sends as" });
    expect(within(addresses).getByText("Shop")).toHaveClass("mail-address-signature");
    await act(async () => within(addresses).getByRole("button", { name: /^ada@gmail\.com/ }).click());
    const preview = document.querySelector(".mail-signature-preview")!;
    expect(preview).toHaveTextContent("Adaengines.example");
    expect(within(preview as HTMLElement).getByRole("link", { name: "engines.example" })).toHaveAttribute(
      "href",
      "https://engines.example",
    );

    await act(async () => screen.getByRole("button", { name: "Change the signature for ada@gmail.com" }).click());
    const form = screen.getByRole("form", { name: "Signature for ada@gmail.com" });
    expect(within(form).getByRole("button", { name: "Add a picture" })).toBeInTheDocument();
    expect(within(form).queryByRole("button", { name: "Quote" })).not.toBeInTheDocument();
    await act(async () => within(form).getByLabelText("Replies and forwards").click());
    await act(async () => {
      fireEvent.submit(form);
    });
    const saved = sent.filter((request) => request.path.startsWith("/mail/accounts/a1/signatures/"));
    expect(saved.at(-1)).toEqual({
      method: "PUT",
      path: "/mail/accounts/a1/signatures/ada%40gmail.com",
      body: { html: '<p>Ada<br><a href="https://engines.example">engines.example</a></p>', replies: false },
    });

    await act(async () => within(addresses).getByRole("button", { name: /^shop@ada\.example/ }).click());
    await act(async () => screen.getByRole("button", { name: "Change the signature for shop@ada.example" }).click());
    const aliasForm = screen.getByRole("form", { name: "Signature for shop@ada.example" });
    await act(async () => within(aliasForm).getByLabelText("Same as ada@gmail.com").click());
    await act(async () => {
      fireEvent.submit(aliasForm);
    });
    expect(sent.at(-1)).toEqual({ method: "DELETE", path: "/mail/accounts/a1/signatures/shop%40ada.example", body: undefined });
  });

  it("shows a signature as soon as it's saved or removed, without reading the accounts again", async () => {
    accounts = [account("a1", "ada@gmail.com", { aliases: [works("shop@ada.example")] })];
    // The host's answer has the signatures; the list, if it were read again, still wouldn't.
    let after = accounts[0];
    const base = globalThis.fetch;
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).replace(/^.*\/api/, "");
      if (path.startsWith("/mail/accounts/a1/signatures/")) return Promise.resolve(json(after));
      return base(input, init);
    });
    await showAccounts();
    const addresses = screen.getByRole("list", { name: "Addresses ada@gmail.com sends as" });
    const words = (address: RegExp) =>
      within(addresses).getByRole("button", { name: address }).querySelector(".mail-address-signature");
    expect(words(/^ada@gmail\.com/)).toHaveTextContent("No signature");
    await act(async () => within(addresses).getByRole("button", { name: /^ada@gmail\.com/ }).click());
    await act(async () => screen.getByRole("button", { name: "Add the signature for ada@gmail.com" }).click());

    after = {
      ...accounts[0],
      signature: signature("<p>Ada Lovelace</p>", "Ada Lovelace"),
      aliases: [works("shop@ada.example", { signature: signature("<p>Family Shop</p>", "Family Shop") })],
    };
    await act(async () => {
      fireEvent.submit(screen.getByRole("form", { name: "Signature for ada@gmail.com" }));
    });
    expect(words(/^ada@gmail\.com/)).toHaveTextContent("Ada Lovelace");
    expect(document.querySelector(".mail-signature-preview")).toHaveTextContent("Ada Lovelace");
    expect(words(/^shop@ada\.example/)).toHaveTextContent("Family Shop");

    after = { ...accounts[0], aliases: after.aliases };
    await act(async () => screen.getByRole("button", { name: "Remove the signature for ada@gmail.com" }).click());
    expect(words(/^ada@gmail\.com/)).toHaveTextContent("No signature");
    expect(document.querySelector(".mail-signature-preview")).toBeNull();
  });
});
