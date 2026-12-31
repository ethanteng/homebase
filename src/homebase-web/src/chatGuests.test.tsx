import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import Chat from "./Chat";
import ChatGuestPage, { navigation } from "./ChatGuestPage";
import { guestRoute } from "./chatGuestRoute";
import HostChatGuests from "./HostChatGuests";
import SignIn from "./SignIn";
import { plainTag } from "./chatApi";
import type { ChatConversation, ChatOverview, ChatPerson } from "./chatApi";

/**
 * Guests in the web app (docs/chat.md, Guests): the page an invitation opens, a guest's own page with
 * their link to come back by, asking guests in from a channel, and Settings' list of them. What the
 * server answers is stood in for; what the pages do with it is not.
 */

const ME = "a".repeat(32);
const ALEX = "b".repeat(32);
const GUEST = "c".repeat(32);
const TRIP = "1".repeat(32);
const GENERAL = "2".repeat(32);
const TOKEN = "T".repeat(43);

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
    name: "trip",
    topic: null,
    private: true,
    everyone: false,
    archived: false,
    joined: true,
    people: [ME, ALEX, GUEST],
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

type Answer = (path: string, method: string, body: unknown) => Response | Promise<Response> | undefined;
let answer: Answer;
let sent: { method: string; path: string; body?: unknown }[];

beforeEach(() => {
  window.localStorage.clear();
  window.sessionStorage.clear();
  sent = [];
  answer = () => undefined;
  navigation.replace = vi.fn();
  vi.spyOn(window, "confirm").mockReturnValue(true);
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^.*\/api/, "");
    const method = init?.method ?? "GET";
    const body = typeof init?.body === "string" ? JSON.parse(init.body) : init?.body;
    if (method !== "GET") sent.push({ method, path, body });
    if (path.startsWith("/chat/changes")) return answer(path, method, body) ?? new Promise<Response>(() => {});
    if (/\/messages/.test(path) && method === "GET")
      return Promise.resolve(json({ messages: [], people: {}, more: false, readTo: 0 }));
    return Promise.resolve(answer(path, method, body) ?? json({ detail: "Not here." }, 404));
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe("Joining by invitation", () => {
  it("reads which page an address is", () => {
    expect(guestRoute(`/c/${TOKEN}`)).toEqual({ page: "join", token: TOKEN });
    expect(guestRoute(`/c/back/${TOKEN}`)).toEqual({ page: "back", token: TOKEN });
    expect(guestRoute("/c")).toEqual({ page: "home" });
    expect(guestRoute("/s/abc")).toBeNull();
    expect(guestRoute("/")).toBeNull();
  });

  it("asks somebody new what to call them, and takes them to their channel as a guest", async () => {
    answer = (path, method) => {
      if (path === `/chat/join/${TOKEN}` && method === "GET")
        return json({
          channel: { id: TRIP, name: "trip", topic: "Spain in June", people: 3 },
          from: "Sam",
          account: null,
          guest: null,
          joined: false,
        });
      if (path === `/chat/join/${TOKEN}`) return json({ conversation: TRIP, guest: true });
    };
    render(<ChatGuestPage route={{ page: "join", token: TOKEN }} />);
    expect(await screen.findByRole("heading", { name: "Join #trip" })).toBeInTheDocument();
    expect(screen.getByText(/Sam invited you to chat\./)).toBeInTheDocument();
    expect(screen.getByText("Spain in June")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Chat by Uncloud · uncloud.life" })).toHaveAttribute("href", "https://www.uncloud.life/");
    const join = screen.getByRole("button", { name: "Join #trip" });
    expect(join).toBeDisabled();
    fireEvent.change(screen.getByLabelText("What should people call you?"), { target: { value: "Granny" } });
    fireEvent.click(join);
    await waitFor(() => expect(navigation.replace).toHaveBeenCalledWith("/c"));
    expect(sent).toContainEqual({ method: "POST", path: `/chat/join/${TOKEN}`, body: { name: "Granny", email: null } });
  });

  const invitation = { channel: { id: TRIP, name: "trip", topic: null, people: 2 }, from: "Sam", account: null, guest: null, joined: false };

  it("takes an email to come back by, and shows a new guest their own link before their channel", async () => {
    const link = `https://home.example/c/back/${"L".repeat(43)}`;
    const copy = vi.fn(() => Promise.resolve());
    let finishJoin!: (response: Response) => void;
    const pendingJoin = new Promise<Response>((resolve) => { finishJoin = resolve; });
    vi.stubGlobal("navigator", { ...window.navigator, clipboard: { writeText: copy } });
    answer = (path, method) => {
      if (path === `/chat/join/${TOKEN}`)
        return method === "GET" ? json(invitation) : pendingJoin;
    };
    render(<ChatGuestPage route={{ page: "join", token: TOKEN }} />);
    fireEvent.change(await screen.findByLabelText("What should people call you?"), { target: { value: "Robin" } });
    const email = screen.getByLabelText("Email (optional)");
    expect(email).toHaveAccessibleDescription(/Anyone who knows this email address can sign in as you/);
    fireEvent.change(email, { target: { value: "robin@example.com" } });
    const submit = screen.getByRole("button", { name: "Join #trip" });
    fireEvent.click(submit);
    expect(screen.getByRole("button", { name: "I’ve been here before" })).toBeDisabled();
    fireEvent.submit(submit.closest("form")!);
    expect(sent).toHaveLength(1);
    finishJoin(json({ conversation: TRIP, guest: true, link, reachable: true }));
    expect(await screen.findByRole("heading", { name: "Save your link" })).toBeInTheDocument();
    expect(sent).toContainEqual({ method: "POST", path: `/chat/join/${TOKEN}`, body: { name: "Robin", email: "robin@example.com" } });
    expect(screen.getByText("Use it to come back to this conversation from any device. Keep it to yourself.")).toBeInTheDocument();
    expect(screen.getByLabelText("Your personal link")).toHaveValue(link);
    // Nothing to share with here, so it isn't offered.
    expect(screen.queryByRole("button", { name: "Share" })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Copy" }));
    expect(await screen.findByRole("button", { name: "Copied" })).toBeInTheDocument();
    expect(copy).toHaveBeenCalledWith(link);
    expect(navigation.replace).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Open #trip" }));
    expect(navigation.replace).toHaveBeenCalledWith("/c");
    expect(window.localStorage.getItem("uncloud.chat.open")).toBe(TRIP);
  });

  it("brings somebody who's been here before back by their email, and says when nobody uses it", async () => {
    answer = (path, method, body) => {
      if (path === `/chat/join/${TOKEN}`) return json(method === "GET" ? invitation : { conversation: TRIP, guest: true });
      if (path === "/chat/back")
        return (body as { email: string }).email === "robin@example.com"
          ? json({ name: "Robin", account: null })
          : json({ detail: "Nobody here uses that email." }, 404);
    };
    render(<ChatGuestPage route={{ page: "join", token: TOKEN }} />);
    fireEvent.click(await screen.findByRole("button", { name: "I’ve been here before" }));
    const email = screen.getByLabelText("Your email");
    fireEvent.change(email, { target: { value: "robyn@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Open #trip" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Nobody here uses that email.");
    expect(navigation.replace).not.toHaveBeenCalled();
    fireEvent.change(email, { target: { value: "robin@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Open #trip" }));
    await waitFor(() => expect(navigation.replace).toHaveBeenCalledWith("/c"));
    expect(window.localStorage.getItem("uncloud.chat.open")).toBe(TRIP);
  });

  it.each([429, 500])("retries a failed channel join (%i) using the session already issued", async (status) => {
    let finishSignIn!: (response: Response) => void;
    const pendingSignIn = new Promise<Response>((resolve) => { finishSignIn = resolve; });
    let attempts = 0;
    answer = (path, method) => {
      if (path === "/chat/back") return pendingSignIn;
      if (path === `/chat/join/${TOKEN}`) {
        if (method === "GET") return json(invitation);
        if (attempts++ === 0) return json({ detail: "Please try again in a moment." }, status);
        return json({ conversation: TRIP, guest: true });
      }
    };
    render(<ChatGuestPage route={{ page: "join", token: TOKEN }} />);
    fireEvent.click(await screen.findByRole("button", { name: "I’ve been here before" }));
    fireEvent.change(screen.getByLabelText("Your email"), { target: { value: "robin@example.com" } });
    const submit = screen.getByRole("button", { name: "Open #trip" });
    fireEvent.click(submit);
    expect(screen.getByRole("button", { name: "Join as someone new" })).toBeDisabled();
    fireEvent.submit(submit.closest("form")!);
    expect(sent).toHaveLength(1);
    finishSignIn(json({ name: "Robin", account: null }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Please try again in a moment.");
    expect(navigation.replace).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    await waitFor(() => expect(navigation.replace).toHaveBeenCalledWith("/c"));
    expect(sent.map(({ path }) => path)).toEqual(["/chat/back", `/chat/join/${TOKEN}`, `/chat/join/${TOKEN}`]);
    expect(window.localStorage.getItem("uncloud.chat.open")).toBe(TRIP);
  });

  it("goes back to joining as someone new", async () => {
    answer = (path) => (path === `/chat/join/${TOKEN}` ? json(invitation) : undefined);
    render(<ChatGuestPage route={{ page: "join", token: TOKEN }} />);
    fireEvent.click(await screen.findByRole("button", { name: "I’ve been here before" }));
    fireEvent.click(screen.getByRole("button", { name: "Join as someone new" }));
    expect(screen.getByLabelText("What should people call you?")).toBeInTheDocument();
  });

  it("lets a guest whose invitation has closed come back by email all the same", async () => {
    answer = (path) => {
      if (path === `/chat/join/${TOKEN}`) return json({ detail: "This invitation isn’t open any more." }, 404);
      if (path === "/chat/back") return json({ name: "Robin", account: null });
    };
    render(<ChatGuestPage route={{ page: "join", token: TOKEN }} />);
    fireEvent.click(await screen.findByRole("button", { name: "I’ve been here before" }));
    fireEvent.change(screen.getByLabelText("Your email"), { target: { value: "robin@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Open Chat" }));
    await waitFor(() => expect(navigation.replace).toHaveBeenCalledWith("/c"));
  });

  it("asks for an email at /c on a browser that isn't signed in", async () => {
    answer = (path) => {
      if (path === "/chat/me") return json({ detail: "Sign in to Uncloud to continue." }, 401);
      if (path === "/chat/back") return json({ name: "Robin", account: null });
    };
    render(<ChatGuestPage route={{ page: "home" }} />);
    fireEvent.change(await screen.findByLabelText("Your email"), { target: { value: "robin@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Open Chat" }));
    await waitFor(() => expect(navigation.replace).toHaveBeenCalledWith("/c"));
    expect(sent).toContainEqual({ method: "POST", path: "/chat/back", body: { email: "robin@example.com" } });
  });

  it("joins somebody signed in to Uncloud as themself, and opens the channel in Chat", async () => {
    answer = (path, method) => {
      if (path === `/chat/join/${TOKEN}` && method === "GET")
        return json({ channel: { id: TRIP, name: "trip", topic: null, people: 2 }, from: "Sam", account: "Alex", guest: null, joined: false });
      if (path === `/chat/join/${TOKEN}`) return json({ conversation: TRIP, guest: false });
    };
    render(<ChatGuestPage route={{ page: "join", token: TOKEN }} />);
    fireEvent.click(await screen.findByRole("button", { name: "Join as Alex" }));
    await waitFor(() => expect(navigation.replace).toHaveBeenCalledWith("/?chat"));
    expect(window.localStorage.getItem("uncloud.chat.open")).toBe(TRIP);
    expect(screen.queryByLabelText("What should people call you?")).not.toBeInTheDocument();
  });

  it("says plainly when an invitation doesn't work any more", async () => {
    answer = () => json({ detail: "This invitation isn’t open any more. Ask whoever sent it for another." }, 404);
    render(<ChatGuestPage route={{ page: "join", token: TOKEN }} />);
    expect(await screen.findByRole("heading", { name: "This invitation doesn’t work" })).toBeInTheDocument();
    expect(screen.getByText(/Ask whoever sent it for another/)).toBeInTheDocument();
  });

  it("sends somebody signed in to Uncloud to their own Chat, not the guest's", async () => {
    answer = (path) => (path === `/chat/back/${TOKEN}` ? json({ name: null, account: "Alex" }) : undefined);
    render(<ChatGuestPage route={{ page: "back", token: TOKEN }} />);
    await waitFor(() => expect(navigation.replace).toHaveBeenCalledWith("/?chat"));
  });

  it("signs a guest back in by their own link, and takes it off the address", async () => {
    answer = (path) => (path === `/chat/back/${TOKEN}` ? json({ name: "Granny", account: null }) : undefined);
    render(<ChatGuestPage route={{ page: "back", token: TOKEN }} />);
    await waitFor(() => expect(navigation.replace).toHaveBeenCalledWith("/c"));
    expect(sent.filter((one) => one.path === `/chat/back/${TOKEN}`)).toHaveLength(1);
  });

  it("offers a guest whose link was replaced their email instead", async () => {
    answer = (path) => {
      if (path === `/chat/back/${TOKEN}`) return json({
        detail: "Ask whoever invited you for a new invitation.",
        type: "urn:uncloud:chat:unknown-personal-link",
      }, 404);
      if (path === "/chat/back") return json({ name: "Robin", account: null });
    };
    render(<ChatGuestPage route={{ page: "back", token: TOKEN }} />);
    expect(await screen.findByRole("heading", { name: "This link doesn’t work" })).toBeInTheDocument();
    expect(screen.getByText("Ask whoever invited you for a new invitation.")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Use your email instead" }));
    fireEvent.change(screen.getByLabelText("Your email"), { target: { value: "robin@example.com" } });
    fireEvent.click(screen.getByRole("button", { name: "Open Chat" }));
    await waitFor(() => expect(navigation.replace).toHaveBeenCalledWith("/c"));
    expect(sent).toContainEqual({ method: "POST", path: "/chat/back", body: { email: "robin@example.com" } });
  });

  it.each([
    [404, "Chat guests are turned off on this Uncloud."],
    [404, "Not found."],
    [500, "Try again in a moment."],
  ])("only offers email for an unknown personal link (%s: %s)", async (status, detail) => {
    answer = () => json({ detail }, status);
    render(<ChatGuestPage route={{ page: "back", token: TOKEN }} />);
    expect(await screen.findByText(detail)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Use your email instead" })).not.toBeInTheDocument();
  });
});

describe("The sign-in page, for a guest who only knows Uncloud's address", () => {
  const session = { setupNeeded: false, hostConfigured: true, user: null, guests: true };
  let asked: string[];
  const chatMe = (response: () => Response) => {
    asked = [];
    answer = (path) => {
      asked.push(path);
      return path === "/chat/me" ? response() : undefined;
    };
  };

  it("has a way to chat for somebody this browser doesn't know", async () => {
    chatMe(() => json({ detail: "Sign in to Uncloud to continue." }, 401));
    render(<SignIn session={session} onSignedIn={() => {}} />);
    expect(await screen.findByRole("link", { name: "I’m a chat guest" })).toHaveAttribute("href", "/c");
    expect(screen.queryByRole("region", { name: "Your chat" })).not.toBeInTheDocument();
  });

  it("offers a guest still signed in here their chat, with signing in still there", async () => {
    chatMe(() => json({ kind: "guest", id: GUEST, name: "Robin", link: null, reachable: true }));
    render(<SignIn session={session} onSignedIn={() => {}} />);
    const chat = await screen.findByRole("region", { name: "Your chat" });
    expect(within(chat).getByText("Robin")).toBeInTheDocument();
    expect(within(chat).getByRole("link", { name: "Open Chat" })).toHaveAttribute("href", "/c");
    expect(screen.queryByRole("link", { name: "I’m a chat guest" })).not.toBeInTheDocument();
    expect(screen.getByLabelText("Username")).toBeInTheDocument();
  });

  it.each([
    ["guests are turned off", { session: { ...session, guests: false } }],
    ["nobody has set Uncloud up", { session: { ...session, setupNeeded: true } }],
    ["somebody came to sign in for one thing", { session, purpose: { title: "Sign in to add a computer", lead: "" } }],
  ])("says nothing of guests while %s", async (_, props) => {
    chatMe(() => json({ kind: "guest", id: GUEST, name: "Robin", link: null, reachable: true }));
    await act(async () => {
      render(<SignIn {...props} onSignedIn={() => {}} />);
    });
    expect(asked).toEqual([]);
    expect(screen.queryByRole("link")).not.toBeInTheDocument();
  });
});

describe("A guest's own page", () => {
  const guestOverview = (): ChatOverview => ({
    cursor: 1,
    me: person(GUEST, "Granny", { guest: true }),
    conversations: [conversation(TRIP)],
    channels: [],
    people: [person(ME, "Sam"), person(ALEX, "Alex"), person(GUEST, "Granny", { guest: true })],
    threads: 0,
    gifs: null,
  });

  it("shows their channels and nothing else, with their link to come back by", async () => {
    let link = `https://home.example/c/back/${"L".repeat(43)}`;
    answer = (path, method) => {
      if (path === "/chat/me") return json({ kind: "guest", id: GUEST, name: "Granny", link, reachable: true });
      if (path === "/chat") return json(guestOverview());
      if (path === "/chat/me/link" && method === "POST") {
        link = `https://home.example/c/back/${"N".repeat(43)}`;
        return json({ link, reachable: true });
      }
    };
    await act(async () => {
      render(<ChatGuestPage route={{ page: "home" }} />);
    });
    const list = await screen.findByRole("navigation", { name: "Conversations" });
    expect(within(list).getByRole("button", { name: /trip/ })).toBeInTheDocument();
    expect(within(list).queryByText("Find channels")).not.toBeInTheDocument();
    expect(within(list).queryByText("Direct messages")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "New channel" })).not.toBeInTheDocument();
    // What it's made with, opened beside the chat rather than in place of it.
    expect(screen.getByRole("link", { name: "Chat by Uncloud · uncloud.life" })).toHaveAttribute("target", "_blank");
    expect(screen.queryByRole("button", { name: "New message" })).not.toBeInTheDocument();

    // Their details: who's there and leaving, never renaming or asking anybody else in.
    fireEvent.click(screen.getByRole("button", { name: "Details" }));
    const details = await screen.findByRole("dialog");
    expect(within(details).getByText("Granny")).toBeInTheDocument();
    expect(within(details).queryByLabelText("Name")).not.toBeInTheDocument();
    expect(within(details).queryByRole("button", { name: "Invite a guest…" })).not.toBeInTheDocument();
    expect(within(details).getByRole("button", { name: "Leave" })).toBeInTheDocument();
    fireEvent.click(within(details).getByRole("button", { name: "Close" }));

    fireEvent.click(screen.getByRole("button", { name: "Your link" }));
    const yours = await screen.findByRole("dialog", { name: "Your link" });
    expect(within(yours).getByLabelText("Your personal link")).toHaveValue(`https://home.example/c/back/${"L".repeat(43)}`);
    fireEvent.click(within(yours).getByRole("button", { name: "Make a new link" }));
    await waitFor(() =>
      expect(within(yours).getByLabelText("Your personal link")).toHaveValue(`https://home.example/c/back/${"N".repeat(43)}`),
    );
    expect(within(yours).getByText(/The old one doesn’t work any more/)).toBeInTheDocument();
  });

  it("opens the channel a guest just arrived for, not only the list, and once", async () => {
    window.sessionStorage.setItem("uncloud.chat.arriving", TRIP);
    answer = (path) => {
      if (path === "/chat/me") return json({ id: GUEST, name: "Robin", guest: true, link: null, reachable: true });
      if (path === "/chat") return json(guestOverview());
    };
    const { container } = render(<ChatGuestPage route={{ page: "home" }} />);
    await waitFor(() => expect(container.querySelector(".chat-layout")).toHaveClass("reading"));
    expect(window.sessionStorage.getItem("uncloud.chat.arriving")).toBeNull();
  });

  it("says how to come back to somebody not signed in", async () => {
    answer = () => json({ detail: "Sign in to Uncloud to continue." }, 401);
    render(<ChatGuestPage route={{ page: "home" }} />);
    expect(await screen.findByRole("heading", { name: "Welcome back" })).toBeInTheDocument();
    expect(screen.getByText("Or open your invitation or personal link.")).toBeInTheDocument();
  });
});

describe("Channels that share a tag", () => {
  const LAKE = "3".repeat(32);
  const PACKING = "4".repeat(32);

  it("shows a guest the open channels beside theirs, to look in on and join, and leaves without a warning", async () => {
    let overview: ChatOverview = {
      cursor: 1,
      me: person(GUEST, "Granny", { guest: true }),
      conversations: [
        conversation(TRIP),
        conversation(LAKE, { name: "lake-plans", private: false, tags: ["Lake house"] }),
      ],
      channels: [conversation(PACKING, { name: "packing", private: false, joined: false, people: [ME], tags: ["Lake house"] })],
      people: [person(ME, "Sam"), person(ALEX, "Alex"), person(GUEST, "Granny", { guest: true })],
      threads: 0,
      gifs: null,
    };
    answer = (path, method) => {
      if (path === "/chat") return json(overview);
      if (path === `/chat/conversations/${PACKING}/join` && method === "POST") {
        const joined = { ...overview.channels[0], joined: true };
        overview = { ...overview, conversations: [...overview.conversations, joined], channels: [] };
        return json(joined);
      }
    };
    await act(async () => {
      render(<Chat guest onSignedOut={() => {}} onAttention={() => {}} />);
    });
    const list = await screen.findByRole("navigation", { name: "Conversations" });
    expect(within(list).getAllByRole("heading").map((head) => head.textContent)).toEqual(["Channels", "Lake house"]);
    const names = () => within(list).getAllByRole("button").map((one) => one.textContent);
    expect(names()).toEqual(["Threads", "trip", "lake-plans", "packing"]);
    expect(within(list).getByTitle("Not joined")).toHaveTextContent("packing");

    fireEvent.click(within(list).getByRole("button", { name: "packing" }));
    expect(await screen.findByText("You’re viewing #packing.")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Join #packing" }));
    expect(await screen.findByText("You joined #packing.")).toBeInTheDocument();
    expect(within(list).queryByTitle("Not joined")).not.toBeInTheDocument();

    // It's theirs to come back to by its tag, so nothing says they'd need asking in again. The other isn't.
    const leave = async () => {
      fireEvent.click(screen.getByRole("button", { name: "Details" }));
      const details = await screen.findByRole("dialog");
      expect(within(details).queryByRole("button", { name: "Add a tag" })).not.toBeInTheDocument();
      fireEvent.click(within(details).getByRole("button", { name: "Leave" }));
      fireEvent.click(within(details).getByRole("button", { name: "Close" }));
    };
    await leave();
    expect(window.confirm).not.toHaveBeenCalled();
    fireEvent.click(within(list).getByRole("button", { name: /trip/ }));
    await leave();
    expect(window.confirm).toHaveBeenCalledWith("Leave #trip? You’d need a new invitation to come back to it.");
  });

  it("reads a tag being typed as the host will keep it", () => {
    // The same list as the host's tests and the iPhone's.
    for (const typed of ["#Lake house", "## Lake house", "Lake  house", "Lake\u00a0house", " \u3000Lake \u00a0 house ", "\u200eLake\u202e house", "La\tke house"])
      expect(plainTag(typed)).toBe("Lake house");
    expect(plainTag(" # ")).toBe("");
  });

  it("saves a topic without restoring tags removed while Details is open", async () => {
    let packing = conversation(PACKING, { name: "packing", private: false, tags: ["Camping"] });
    let deliverChange!: (response: Response) => void;
    const changed = new Promise<Response>((resolve) => { deliverChange = resolve; });
    answer = (path, method, body) => {
      if (path === "/chat")
        return json({
          cursor: packing.tags.length ? 1 : 2,
          me: person(ME, "Sam"),
          conversations: [packing],
          channels: [],
          people: [person(ME, "Sam")],
          threads: 0,
          gifs: null,
        } satisfies ChatOverview);
      if (path.startsWith("/chat/changes?since=1&")) return changed;
      if (path === `/chat/conversations/${PACKING}` && method === "PATCH") {
        packing = { ...packing, ...(body as Partial<ChatConversation>) };
        return json(packing);
      }
    };
    window.localStorage.setItem("uncloud.chat.open", PACKING);
    render(<Chat onSignedOut={() => {}} onAttention={() => {}} />);
    fireEvent.click(await screen.findByRole("button", { name: "Details" }));
    const details = within(await screen.findByRole("dialog"));
    expect(details.getByRole("button", { name: "Remove Camping" })).toBeInTheDocument();
    fireEvent.change(details.getByLabelText("What it’s for"), { target: { value: "Tent list" } });

    packing = { ...packing, tags: [] };
    deliverChange(json({ cursor: 2, conversations: [PACKING], list: true }));
    await waitFor(() => expect(details.queryByRole("button", { name: "Remove Camping" })).not.toBeInTheDocument());

    fireEvent.click(details.getByRole("button", { name: "Save" }));
    expect(sent).toContainEqual({ method: "PATCH", path: `/chat/conversations/${PACKING}`, body: { topic: "Tent list" } });
  });

  it("adds tags in a channel's details, saying whose guests they let in, and what an invitation shows", async () => {
    const packing = conversation(PACKING, { name: "packing", private: false });
    let saved = packing;
    answer = (path, method, body) => {
      if (path === "/chat")
        return json({
          cursor: 1,
          me: person(ME, "Sam"),
          conversations: [
            conversation(GENERAL, { name: "general", everyone: true, private: false }),
            saved,
            conversation(LAKE, { name: "lake-plans", tags: ["Lake house"] }),
          ],
          channels: [
            conversation(TRIP, { private: false, joined: false, tags: ["Lake house"] }),
            conversation("5".repeat(32), { name: "trails", private: false, joined: false, tags: ["Camping"] }),
          ],
          people: [person(ME, "Sam"), person(ALEX, "Alex"), person(GUEST, "Granny", { guest: true })],
          threads: 0,
          gifs: null,
        } satisfies ChatOverview);
      if (path === `/chat/conversations/${PACKING}` && method === "PATCH") {
        // The host spells a tag as other channels have it.
        saved = { ...packing, tags: (body as { tags: string[] }).tags.map((tag) => (tag === "lake house" ? "Lake house" : tag)) };
        return json(saved);
      }
      if (path === `/chat/conversations/${PACKING}/invitations`) return json({ on: true, reachable: true, invitations: [] });
      // One with Party is private, and they aren't in it.
      if (path.startsWith(`/chat/conversations/${PACKING}/unseen?`)) return json({ unseen: path.includes("tag=Party") });
    };
    window.localStorage.setItem("uncloud.chat.open", PACKING);
    await act(async () => {
      render(<Chat onSignedOut={() => {}} onAttention={() => {}} />);
    });
    const list = await screen.findByRole("navigation", { name: "Conversations" });
    fireEvent.click(screen.getByRole("button", { name: "Details" }));
    const details = await screen.findByRole("dialog");
    const save = within(details).getByRole("button", { name: "Save" });
    const unseen = "Guests in archived or private channels you aren’t in may be able to read and join #packing.";
    const typeTag = (tag: string) => {
      fireEvent.click(within(details).getByRole("button", { name: "Add a tag" }));
      fireEvent.change(within(details).getByLabelText("New tag"), { target: { value: tag } });
    };
    typeTag("Boats");
    fireEvent.keyDown(within(details).getByLabelText("New tag"), { key: "Enter" });
    expect(within(details).getByRole("button", { name: "Remove Boats" })).toBeInTheDocument();
    expect(within(details).queryByText(/will be able to read/)).not.toBeInTheDocument();
    // Save waits to hear about channels that can't be named, and nothing's said when there are none.
    expect(save).toBeDisabled();
    await waitFor(() => expect(save).toBeEnabled());
    expect(within(details).queryByText(unseen)).not.toBeInTheDocument();
    typeTag("Party");
    expect(await within(details).findByText(unseen)).toBeInTheDocument();
    expect(save).toBeEnabled();
    fireEvent.change(within(details).getByLabelText("New tag"), { target: { value: "#lake  house" } });
    expect(within(details).queryByText(unseen)).not.toBeInTheDocument();
    // A private channel's guests are let in; nobody is let into it.
    expect(within(details).getByText("Guests in #lake-plans and #trip will be able to read and join #packing.")).toBeInTheDocument();
    expect(within(details).getByText("Guests in #packing will be able to read and join #trip.")).toBeInTheDocument();
    // Saved without Enter.
    await waitFor(() => expect(save).toBeEnabled());
    expect(within(details).queryByText(unseen)).not.toBeInTheDocument();
    fireEvent.click(save);
    expect(await within(details).findByRole("button", { name: "Remove Lake house" })).toBeInTheDocument();
    expect(sent).toContainEqual({
      method: "PATCH", path: `/chat/conversations/${PACKING}`, body: { tags: ["Boats", "lake house"], expectedTags: [] },
    });
    expect(within(details).queryByText(/will be able to read/)).not.toBeInTheDocument();
    expect(within(details).getByRole("button", { name: "Save" })).toBeDisabled();

    fireEvent.click(within(details).getByRole("button", { name: "Invite a guest…" }));
    expect(await within(details).findByText(/They’ll also see #trip\./)).toBeInTheDocument();
    // Under each of its tags, with the open ones beside it; a group they're in none of is left to Find channels.
    expect(within(list).getAllByRole("heading").map((head) => head.textContent)).toEqual([
      "Channels",
      "Boats",
      "Lake house",
      "Direct messages",
    ]);
    expect(within(list).getAllByRole("button", { name: "packing" })).toHaveLength(2);
  });

  it("says there may be channels that aren't shown when the host can't answer, and lets it be saved", async () => {
    answer = (path) =>
      path === "/chat"
        ? json({
            cursor: 1,
            me: person(ME, "Sam"),
            conversations: [conversation(PACKING, { name: "packing", private: false })],
            channels: [],
            people: [person(ME, "Sam")],
            threads: 0,
            gifs: null,
          } satisfies ChatOverview)
        : undefined;
    window.localStorage.setItem("uncloud.chat.open", PACKING);
    render(<Chat onSignedOut={() => {}} onAttention={() => {}} />);
    fireEvent.click(await screen.findByRole("button", { name: "Details" }));
    const details = within(await screen.findByRole("dialog"));
    fireEvent.click(details.getByRole("button", { name: "Add a tag" }));
    fireEvent.change(details.getByLabelText("New tag"), { target: { value: "Boats" } });
    expect(await details.findByText(/archived or private channels you aren’t in may/)).toBeInTheDocument();
    expect(details.getByRole("button", { name: "Save" })).toBeEnabled();
  });
});

describe("Asking guests in", () => {
  it("makes a link from a channel's details, lists those that work, and turns one off", async () => {
    let invitations: unknown[] = [];
    answer = (path, method) => {
      if (path === "/chat")
        return json({
          cursor: 1,
          me: person(ME, "Sam"),
          conversations: [conversation(GENERAL, { name: "general", everyone: true, private: false }), conversation(TRIP)],
          channels: [],
          people: [person(ME, "Sam"), person(ALEX, "Alex"), person(GUEST, "Granny", { guest: true })],
          threads: 0,
          gifs: null,
        } satisfies ChatOverview);
      if (path === `/chat/conversations/${TRIP}/invitations` && method === "GET")
        return json({ on: true, reachable: false, invitations });
      if (path === `/chat/conversations/${TRIP}/invitations` && method === "POST") {
        invitations = [
          {
            id: "i".repeat(32),
            url: `https://home.example/c/${TOKEN}`,
            createdBy: "Sam",
            mine: true,
            createdAt: "2026-12-06T10:00:00Z",
            expiresAt: "2026-12-13T10:00:00Z",
            maxPeople: 5,
            joined: 0,
          },
        ];
        return json({ invitation: invitations[0], reachable: false });
      }
      if (path === `/chat/invitations/${"i".repeat(32)}`) {
        invitations = [];
        return json({ turnedOff: true });
      }
    };
    window.localStorage.setItem("uncloud.chat.open", TRIP);
    await act(async () => {
      render(<Chat onSignedOut={() => {}} onAttention={() => {}} />);
    });
    await screen.findByRole("navigation", { name: "Conversations" });
    fireEvent.click(screen.getByRole("button", { name: "Details" }));
    const details = await screen.findByRole("dialog");
    // A guest in it is shown as one, and isn't offered to add anywhere.
    expect(within(details).getByText("Guest")).toBeInTheDocument();
    fireEvent.click(within(details).getByRole("button", { name: "Invite a guest…" }));
    expect(await within(details).findByText(/until Access from anywhere is on/)).toBeInTheDocument();
    fireEvent.change(within(details).getByLabelText("Can be used by"), { target: { value: "5" } });
    fireEvent.click(within(details).getByRole("button", { name: "Make a link" }));
    expect(await within(details).findByLabelText("Invitation to #trip")).toHaveValue(`https://home.example/c/${TOKEN}`);
    expect(sent).toContainEqual({ method: "POST", path: `/chat/conversations/${TRIP}/invitations`, body: { lasts: "week", maxPeople: 5 } });
    expect(within(details).getByText(/You made it · works until .* · 0 of 5 people joined/)).toBeInTheDocument();

    fireEvent.click(within(details).getByRole("button", { name: "Turn off" }));
    await waitFor(() => expect(within(details).queryByLabelText("Invitation to #trip")).not.toBeInTheDocument());
    expect(sent).toContainEqual({ method: "DELETE", path: `/chat/invitations/${"i".repeat(32)}`, body: undefined });
  });

  it("offers no invitations in #general, which is everybody's with an account", async () => {
    answer = (path) =>
      path === "/chat"
        ? json({
            cursor: 1,
            me: person(ME, "Sam"),
            conversations: [conversation(GENERAL, { name: "general", everyone: true, private: false })],
            channels: [],
            people: [person(ME, "Sam")],
            threads: 0,
            gifs: null,
          } satisfies ChatOverview)
        : undefined;
    await act(async () => {
      render(<Chat onSignedOut={() => {}} onAttention={() => {}} />);
    });
    await screen.findByRole("navigation", { name: "Conversations" });
    fireEvent.click(screen.getByRole("button", { name: "Details" }));
    const details = await screen.findByRole("dialog");
    expect(within(details).queryByRole("button", { name: "Invite a guest…" })).not.toBeInTheDocument();
  });
});

describe("Guests in Settings", () => {
  it("lists guests and invitations, and can turn off email sign-in, remove a guest, or turn guests off", async () => {
    let on = true;
    let hasEmailRecovery = true;
    answer = (path, method) => {
      if (path === "/host/chat/guests" && method === "GET")
        return json({
          on,
          guests: [
            {
              id: GUEST,
              name: "Granny",
              invitedBy: "Sam",
              createdAt: "2026-12-01T10:00:00Z",
              seenAt: "2026-12-05T10:00:00Z",
              hasEmailRecovery,
              channels: [{ id: TRIP, name: "trip" }],
            },
          ],
          invitations: [
            { id: "i".repeat(32), channel: "trip", createdBy: "Sam", createdAt: "2026-12-06T10:00:00Z", expiresAt: null, maxPeople: null, joined: 2 },
          ],
        });
      if (path === "/host/chat/guests" && method === "PUT") {
        on = false;
        return json({ on });
      }
      if (path === `/host/chat/guests/${GUEST}/email-recovery` && method === "DELETE") {
        hasEmailRecovery = false;
        return json({ revoked: true });
      }
      if (path === `/host/chat/guests/${GUEST}` || path === `/host/chat/invitations/${"i".repeat(32)}`) return json({});
    };
    render(<HostChatGuests onSignedOut={() => {}} />);
    expect(await screen.findByText("Granny")).toBeInTheDocument();
    expect(screen.getByText(/#trip · invited by Sam · last here/)).toBeInTheDocument();
    expect(screen.getByText(/Made by Sam · works until it’s turned off · 2 joined/)).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Turn off email sign-in for Granny" }));
    await waitFor(() => expect(screen.queryByRole("button", { name: "Turn off email sign-in for Granny" })).not.toBeInTheDocument());
    expect(sent).toContainEqual({ method: "DELETE", path: `/host/chat/guests/${GUEST}/email-recovery`, body: undefined });
    fireEvent.click(screen.getByRole("button", { name: "Remove Granny" }));
    await waitFor(() => expect(sent).toContainEqual({ method: "DELETE", path: `/host/chat/guests/${GUEST}`, body: undefined }));
    expect(screen.getByText("1 guest")).toBeInTheDocument();
    expect(screen.getByText("1 invite link still open")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Turn off the invite link to #trip" }));
    await waitFor(() =>
      expect(sent).toContainEqual({ method: "DELETE", path: `/host/chat/invitations/${"i".repeat(32)}`, body: undefined }),
    );
    const allow = screen.getByRole("switch", { name: "Allow guests" });
    expect(allow).toHaveAttribute("aria-checked", "true");
    fireEvent.click(allow);
    await waitFor(() => expect(sent).toContainEqual({ method: "PUT", path: "/host/chat/guests", body: { on: false } }));
    await waitFor(() => expect(screen.getByRole("switch", { name: "Allow guests" })).toHaveAttribute("aria-checked", "false"));
    expect(screen.getByText("Nobody can be invited, and guests can’t sign in.")).toBeInTheDocument();
  });
});
