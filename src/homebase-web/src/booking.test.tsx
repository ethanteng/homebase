import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import BookPage from "./BookPage";
import { bookingRoute, dayIn, lengthWords, whenIn } from "./bookingApi";
import type { BookedMeeting, Booking, BookingName, BookingOffer, MeetingType } from "./bookingApi";
import type { CalendarEventWhole } from "./calendarApi";

/**
 * Booking links and answering invitations in the web app (docs/calendar.md): the pages people outside the house book
 * from, the person's own links and the form that makes them, and an answer given from an event. What the server
 * answers is stood in for; what the pages do with the answer is not.
 */

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

interface Sent {
  method: string;
  path: string;
  body: Record<string, unknown> | undefined;
}

let sent: Sent[];
let answer: (method: string, path: string, body: Record<string, unknown> | undefined) => Response | Promise<Response> | null;

const asked = (method: string, start: string) => sent.filter((each) => each.method === method && each.path.startsWith(start));

const offer: BookingOffer = {
  with: "Sam Rivera",
  person: "sam",
  path: "coffee",
  name: "Coffee",
  about: "On me.",
  minutes: 60,
  place: { kind: "meet", text: null },
  zone: "America/Los_Angeles",
  questions: [{ id: "q1", label: "Why?", long: true, required: false }],
  invitees: 1,
  next: "2026-12-16T18:00:00Z",
  until: "2027-02-13",
};

function meeting(fields: Partial<BookedMeeting> = {}): BookedMeeting {
  return {
    with: "Sam Rivera", type: "Coffee", about: "", start: "2026-12-16T18:00:00Z", end: "2026-12-16T19:00:00Z", zone: "America/Los_Angeles",
    place: { kind: "meet", text: "https://meet.google.com/abc-defg-hij" }, name: "Lee", email: "lee@example.com", others: [], state: "booked",
    cancelledBy: null, reason: null, movable: true, cancellable: true, manage: "token", ...fields,
  };
}

beforeEach(() => {
  vi.stubEnv("TZ", "America/Los_Angeles");
  vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-14T18:12:00Z") });
  window.localStorage.clear();
  sent = [];
  answer = () => null;
  vi.stubGlobal("fetch", async (input: RequestInfo | URL, init?: RequestInit) => {
    const path = String(input).replace(/^\/api/, "");
    const method = init?.method ?? "GET";
    const body = typeof init?.body === "string" ? (JSON.parse(init.body) as Record<string, unknown>) : undefined;
    sent.push({ method, path, body });
    return answer(method, path, body) ?? json({ detail: `Not stood in for: ${method} ${path}` }, 500);
  });
  HTMLDialogElement.prototype.showModal = function () {
    this.setAttribute("open", "");
  };
  window.scrollTo = () => {};
});

afterEach(() => {
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
  vi.useRealTimers();
  vi.restoreAllMocks();
});

describe("where a booking page is", () => {
  it("is a person's, one thing to book, or a booker's own", () => {
    expect(bookingRoute("/book/sam")).toEqual({ page: "person", name: "sam" });
    expect(bookingRoute("/book/Sam/30-Minutes/")).toEqual({ page: "type", name: "sam", type: "30-minutes" });
    expect(bookingRoute("/book/manage/AbC_d-9")).toEqual({ page: "manage", token: "AbC_d-9" });
    for (const other of ["/", "/book", "/book/", "/book/manage", "/book/a/b/c", "/books/sam", "/s/token"]) expect(bookingRoute(other)).toBeNull();
  });

  it("says days and times where the booker is", () => {
    expect(dayIn("2026-12-16T02:00:00Z", "America/Los_Angeles")).toBe("2026-12-15");
    expect(dayIn("2026-12-16T02:00:00Z", "Asia/Tokyo")).toBe("2026-12-16");
    expect(whenIn("2026-12-16T18:00:00Z", "2026-12-16T19:00:00Z", "Europe/London")[0]).toMatch(/Wednesday, December 16, 2026/);
    expect([5, 60, 90, 135].map(lengthWords)).toEqual(["5 min", "1 hr", "1 hr 30 min", "2 hr 15 min"]);
  });
});

describe("booking somebody", () => {
  function host(times = ["2026-12-16T18:00:00Z", "2026-12-16T19:00:00Z", "2026-12-18T01:00:00Z"], fields: Partial<BookingOffer> = {}) {
    answer = (method, path, body) => {
      if (method === "GET" && path === "/book/sam/coffee") return json({ ...offer, ...fields });
      if (path.startsWith("/book/sam/coffee/times?")) {
        const from = new URLSearchParams(path.split("?")[1]).get("from")!;
        return json({ times: times.filter((time) => time.startsWith(from.slice(0, 7))) });
      }
      if (method === "POST" && path === "/book/sam/coffee") return json(meeting({ others: body!.others as string[] }));
      return null;
    };
  }
  const open = async (path = "/book/sam/coffee") => {
    window.history.replaceState(null, "", path);
    render(<BookPage route={bookingRoute(path)!} />);
    await screen.findByRole("heading", { level: 1, name: "Coffee" });
  };
  const day = (name: RegExp) => screen.findByRole("button", { name });

  it("opens on the first day with a time, with only the days that have any to choose", async () => {
    host();
    await open();
    expect(await screen.findByRole("heading", { name: "Wednesday, December 16" })).toBeInTheDocument();
    expect(screen.getAllByRole("button", { name: /\d:\d\d\sAM/ }).map((each) => each.textContent)).toEqual([expect.stringMatching(/^10:00/), expect.stringMatching(/^11:00/)]);
    expect(await day(/December 15/)).toBeDisabled();
    expect(await day(/December 17/)).toBeEnabled();
    expect(document.title).toBe("Coffee with Sam Rivera");
    expect(asked("GET", "/book/sam/coffee/times")[0].path).toBe("/book/sam/coffee/times?from=2026-12-01&to=2027-01-01&zone=America%2FLos_Angeles");
    // Nothing before this month, and nothing after the last it can be booked in.
    expect(screen.getByRole("button", { name: "The month before" })).toBeDisabled();
    fireEvent.click(screen.getByRole("button", { name: "The month after" }));
    await screen.findByText("No times this month.");
    fireEvent.click(screen.getByRole("button", { name: "The month after" }));
    await waitFor(() => expect(screen.getByRole("button", { name: "The month after" })).toBeDisabled());
  });

  it("shows the same times in another time zone, on the days they fall there", async () => {
    host();
    await open();
    await screen.findByRole("heading", { name: "Wednesday, December 16" });
    fireEvent.change(screen.getByRole("combobox", { name: "Time zone" }), { target: { value: "Asia/Tokyo" } });
    expect(await screen.findByRole("heading", { name: "Thursday, December 17" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /^3:00/ })).toBeInTheDocument();
    expect(asked("GET", "/book/sam/coffee/times").at(-1)!.path).toContain("zone=Asia%2FTokyo");
  });

  it("books with a name and an address, and shows it at its own address", async () => {
    host();
    await open();
    fireEvent.click(await screen.findByRole("button", { name: /^11:00/ }));
    expect(screen.getByText(/11:00.*12:00/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Lee" } });
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: " lee@example.com " } });
    fireEvent.change(screen.getByLabelText(/Why\?/), { target: { value: "To talk" } });
    fireEvent.click(screen.getByRole("button", { name: "Book" }));
    expect(await screen.findByRole("heading", { name: "You’re booked" })).toBeInTheDocument();
    expect(asked("POST", "/book/")[0].body).toEqual({
      start: "2026-12-16T19:00:00Z", name: "Lee", email: "lee@example.com", others: [], phone: null, answers: { q1: "To talk" }, request: expect.stringMatching(/^[0-9a-f]{32}$/), instead: [],
    });
    expect(window.location.pathname).toBe("/book/manage/token");
    expect(screen.getByRole("link", { name: "Google Meet" })).toHaveAttribute("href", "https://meet.google.com/abc-defg-hij");
    expect(screen.getByRole("link", { name: "Add to calendar" })).toHaveAttribute("href", "/api/book/manage/token/calendar");
  });

  it("invites as many more as it may, one at a time, and says who's coming", async () => {
    host(undefined, { invitees: 4 });
    await open();
    fireEvent.click(await screen.findByRole("button", { name: /^11:00/ }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Lee" } });
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "lee@example.com" } });
    expect(screen.queryByText("Other invitees")).toBeNull();
    const add = () => fireEvent.click(screen.getByRole("button", { name: "Add another person" }));
    add();
    expect(screen.getByText("Other invitees")).toBeInTheDocument();
    expect(screen.getByLabelText("Email of invitee 2")).toHaveFocus();
    fireEvent.change(screen.getByLabelText("Email of invitee 2"), { target: { value: " dana@example.com " } });
    add();
    fireEvent.change(screen.getByLabelText("Email of invitee 3"), { target: { value: "mo@example.com" } });
    add();
    expect(screen.queryByRole("button", { name: "Add another person" })).toBeNull();
    // One taken out makes room again, and the rest stay who they were.
    fireEvent.click(screen.getByRole("button", { name: "Remove invitee 4" }));
    fireEvent.click(screen.getByRole("button", { name: "Remove invitee 2" }));
    expect(screen.getByLabelText("Email of invitee 2")).toHaveValue("mo@example.com");
    add();
    fireEvent.change(screen.getByLabelText("Email of invitee 3"), { target: { value: "kit@example.com" } });
    // Kept while another time is chosen; and one left blank is nobody.
    add();
    fireEvent.click(screen.getByRole("button", { name: "Back" }));
    fireEvent.click(await screen.findByRole("button", { name: /^10:00/ }));
    expect(screen.getByLabelText("Email of invitee 3")).toHaveValue("kit@example.com");
    expect(screen.getByLabelText("Name")).toHaveFocus();
    fireEvent.click(screen.getByRole("button", { name: "Book" }));
    await screen.findByRole("heading", { name: "You’re booked" });
    expect(asked("POST", "/book/")[0].body).toMatchObject({ others: ["mo@example.com", "kit@example.com"] });
    expect(screen.getByText("With mo@example.com and kit@example.com")).toBeInTheDocument();
  });

  it("asks for nobody else where only one may come", async () => {
    host();
    await open();
    fireEvent.click(await screen.findByRole("button", { name: /^11:00/ }));
    expect(screen.queryByRole("button", { name: "Add another person" })).toBeNull();
  });

  it("is the same booking when it's sent again, and another once something in it changes", async () => {
    host();
    const usual = answer;
    let failing = true;
    answer = (method, path, body) => (method === "POST" && failing ? json({ detail: "This couldn’t be booked just now." }, 400) : usual(method, path, body));
    await open();
    fireEvent.click(await screen.findByRole("button", { name: /^10:00/ }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Lee" } });
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "lee@example.com" } });
    const book = async () => {
      const before = asked("POST", "/book/").length;
      fireEvent.click(screen.getByRole("button", { name: "Book" }));
      await waitFor(() => expect(asked("POST", "/book/")).toHaveLength(before + 1));
      await waitFor(() => expect(screen.getByRole("button", { name: "Book" })).toBeEnabled());
    };
    await book();
    expect(screen.getByRole("alert")).toHaveTextContent("couldn’t be booked");
    await book();
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Lee Park" } });
    await book();
    failing = false;
    const [first, second, third] = asked("POST", "/book/").map((each) => each.body!);
    expect(second.request).toBe(first.request);
    expect(second.instead).toEqual([]);
    expect(third.request).not.toBe(first.request);
    expect(third.instead).toEqual([first.request]);
    // Going back for another time is in place of both: either can have been booked, whatever the page was told.
    fireEvent.click(screen.getByRole("button", { name: "Back" }));
    fireEvent.click(await screen.findByRole("button", { name: /^11:00/ }));
    fireEvent.click(screen.getByRole("button", { name: "Book" }));
    await screen.findByRole("heading", { name: "You’re booked" });
    expect(asked("POST", "/book/").at(-1)!.body).toMatchObject({ start: "2026-12-16T19:00:00Z", instead: [first.request, third.request] });
  });

  it("goes back to the times still free when somebody has taken that one, with what was typed kept", async () => {
    host();
    const usual = answer;
    answer = (method, path, body) => (method === "POST" ? json({ detail: "That time isn’t free any more. Choose another." }, 409) : usual(method, path, body));
    await open();
    fireEvent.click(await screen.findByRole("button", { name: /^10:00/ }));
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Lee" } });
    fireEvent.change(screen.getByLabelText("Email"), { target: { value: "lee@example.com" } });
    const before = asked("GET", "/book/sam/coffee/times").length;
    fireEvent.click(screen.getByRole("button", { name: "Book" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("isn’t free any more");
    await waitFor(() => expect(asked("GET", "/book/sam/coffee/times").length).toBeGreaterThan(before));
    fireEvent.click(await screen.findByRole("button", { name: /^11:00/ }));
    expect(screen.getByLabelText("Name")).toHaveValue("Lee");
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("puts an address from before right, and says when there's nothing there", async () => {
    host();
    const usual = answer;
    answer = (method, path, body) => (path === "/book/samuel/chat" ? json(offer) : usual(method, path, body));
    window.history.replaceState(null, "", "/book/Samuel/chat");
    const { unmount } = render(<BookPage route={bookingRoute("/book/Samuel/chat")!} />);
    await screen.findByRole("heading", { level: 1, name: "Coffee" });
    // Put right after the page is drawn, so it can be a moment behind the heading.
    await waitFor(() => expect(window.location.pathname).toBe("/book/sam/coffee"));
    unmount();
    answer = () => json({ detail: "There’s nothing to book here." }, 404);
    render(<BookPage route={{ page: "person", name: "nobody" }} />);
    expect(await screen.findByRole("heading", { name: "This link doesn’t work" })).toBeInTheDocument();
    // Whatever a booking page has on it, it says what it's made with.
    expect(screen.getByRole("link", { name: "Booked with Uncloud · uncloud.life" })).toHaveAttribute("href", "https://www.uncloud.life/");
    expect(screen.getByText("There’s nothing to book here.")).toBeInTheDocument();
  });

  it("lists what a person can be booked for", async () => {
    answer = () =>
      json({ with: "Sam Rivera", path: "sam", types: [{ path: "coffee", name: "Coffee", about: "On me.", minutes: 60, place: { kind: "place", text: "Blue Bottle" } }] });
    window.history.replaceState(null, "", "/book/sam");
    render(<BookPage route={{ page: "person", name: "sam" }} />);
    const choice = await screen.findByRole("link", { name: /Coffee/ });
    expect(choice).toHaveAttribute("href", "/book/sam/coffee");
    expect(choice).toHaveTextContent("1 hr · Blue Bottle");
  });

  it("lets a booker move it or cancel it by their own link", async () => {
    let now = meeting();
    answer = (method, path, body) => {
      if (path.startsWith("/book/manage/token/times")) return json({ times: ["2026-12-16T18:00:00Z", "2026-12-17T18:00:00Z"] });
      if (path === "/book/manage/token/move") return json((now = { ...now, start: String(body!.start), end: "2026-12-17T19:00:00Z" }));
      if (path === "/book/manage/token/cancel") return json((now = { ...now, state: "cancelled", cancelledBy: "booker", reason: String(body!.reason), movable: false }));
      return method === "GET" && path === "/book/manage/token" ? json(now) : null;
    };
    render(<BookPage route={{ page: "manage", token: "token" }} />);
    fireEvent.click(await screen.findByRole("button", { name: "Reschedule" }));
    const move = await screen.findByRole("button", { name: "Move" });
    expect(move).toBeDisabled();
    fireEvent.click(await screen.findByRole("button", { name: /December 17/ }));
    fireEvent.click(await screen.findByRole("button", { name: /^10:00/ }));
    fireEvent.click(screen.getByRole("button", { name: /Move to Thursday, December 17/ }));
    expect(await screen.findByText("Thursday, December 17, 2026")).toBeInTheDocument();

    fireEvent.click(await screen.findByRole("button", { name: "Cancel" }));
    fireEvent.change(screen.getByLabelText(/Reason/), { target: { value: "Unwell" } });
    fireEvent.click(screen.getByRole("button", { name: "Cancel this meeting" }));
    expect(await screen.findByRole("heading", { name: "Cancelled" })).toBeInTheDocument();
    expect(screen.getByText("Unwell")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Reschedule" })).toBeNull();
  });
});

describe("a booking that's no longer the booker's to change", () => {
  it("says who to ask, and offers nothing that wouldn't work", async () => {
    answer = () => json(meeting({ movable: false, cancellable: false }));
    render(<BookPage route={{ page: "manage", token: "token" }} />);
    expect(await screen.findByText("To change this, ask Sam Rivera.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Cancel" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Reschedule" })).toBeNull();
  });
});

describe("a booking nobody is emailed about", () => {
  it("says so, and puts adding it to a calendar first", async () => {
    let now = meeting({ invited: false });
    answer = () => json(now);
    const page = render(<BookPage route={{ page: "manage", token: "token" }} />);
    expect(await screen.findByText("There’s no confirmation email, so add it to your calendar.")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Add to calendar" })).toHaveClass("primary");
    page.unmount();

    now = meeting({ invited: true });
    render(<BookPage route={{ page: "manage", token: "token" }} />);
    expect(await screen.findByRole("link", { name: "Add to calendar" })).toHaveClass("secondary");
    expect(screen.queryByText(/no confirmation email/)).toBeNull();
  });
});

describe("the person's own", () => {
  let name: BookingName;
  let types: MeetingType[];
  let bookings: Booking[];
  let whole: CalendarEventWhole;
  let connected: boolean;
  let senders: { address: string; name: string | null }[];
  const type = (fields: Partial<MeetingType> = {}): MeetingType => ({
    id: "t1", path: "coffee", link: "https://home.example/book/sam/coffee", problem: null, name: "Coffee", about: "", minutes: 60, where: "meet", address: "",
    zone: "America/Los_Angeles", hours: [{ day: "monday", from: "09:00", to: "24:00" }], days: [], busy: null, block: false, calendar: 1, before: 0, after: 0, notice: 240,
    ahead: 60, most: null, every: null, invitees: 1, questions: [], listed: true, on: true, ...fields,
  });

  beforeEach(() => {
    name = { name: "sam", shown: "Sam Rivera", suggestion: null, at: "https://home.example/book/", reachable: true };
    types = [type()];
    bookings = [];
    connected = true;
    senders = [];
    whole = {
      id: "7-20261214T180000Z", calendar: 1, title: "Planning", allDay: false, start: "2026-12-14T18:00:00Z", end: "2026-12-14T19:00:00Z",
      timeZone: "America/Los_Angeles", location: null, busy: true, tentative: false, answer: "none", repeating: true, booking: false, video: null, notes: null,
      guests: [], link: null, canAnswer: true, booked: null,
    };
    const calendar = (id: number, title: string, fields = {}) => ({
      id, account: "a1", name: title, shown: true, busy: true, color: "blue", owned: true, writable: true, main: id === 1, checkedAt: null, problem: null, ...fields,
    });
    answer = (method, path, body) => {
      if (path === "/session")
        return json({
          setupNeeded: false, hostConfigured: true, calendar: true, chat: false, mail: false,
          user: { id: "u", username: "u", displayName: "Sam", isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null },
        });
      if (path.startsWith("/library")) return json({ rootPath: "/x", name: "x", hostRoot: null, canPickFolder: false });
      if (path.startsWith("/storage")) return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100, usersBytes: 0 });
      if (path.startsWith("/files")) return json({ path: "", entries: [], parent: null });
      if (path === "/uploads") return json([]);
      if (path === "/calendar/settings") return json({ weekStart: "sunday" });
      if (path === "/calendar/senders") return json(senders);
      if (path === "/calendar/accounts")
        return json([{ id: "a1", address: "sam@gmail.com", name: null, provider: "google", providerName: "Google Calendar", kind: "google", addedAt: "", copy: { state: "current", events: 1, problem: null, checkedAt: null } }]);
      if (path === "/calendar/calendars")
        return json([
          { id: "uncloud", address: "", name: null, provider: "uncloud", providerName: "Uncloud", calendars: [calendar(3, "Uncloud", { account: "uncloud", main: true })] },
          ...(connected ? [{ id: "a1", address: "sam@gmail.com", name: null, provider: "google", providerName: "Google Calendar", calendars: [calendar(1, "Work"), calendar(2, "Holidays", { writable: false, busy: false, owned: false })] }] : []),
        ]);
      if (path.startsWith("/calendar/events?")) return json({ cursor: 1, events: [whole], truncated: false });
      if (path.startsWith("/calendar/events/") && path.includes("/answer")) return json((whole = { ...whole, answer: body!.answer as "accepted" }));
      if (path.startsWith("/calendar/events/")) return json(whole);
      if (path.startsWith("/calendar/changes")) return json({ cursor: 1, calendars: [], reset: false });
      if (path === "/calendar/name") {
        if (method === "PUT") name = { ...name, name: String(body!.name), shown: String(body!.shown), suggestion: null };
        return json(name);
      }
      if (path === "/calendar/meeting-types") {
        if (method === "GET") return json(types);
        types = [...types, type({ ...(body as Partial<MeetingType>), id: "t2" })];
        return json(types.at(-1));
      }
      if (path.startsWith("/calendar/meeting-types/")) {
        types = method === "DELETE" ? [] : types.map((each) => ({ ...each, ...(body as Partial<MeetingType>) }));
        return json(types[0] ?? { deleted: true });
      }
      if (path.endsWith("/cancel")) return json((bookings = bookings.map((each) => ({ ...each, state: "cancelled" as const })))[0]);
      if (path === "/calendar/bookings") return json(bookings);
      return json({});
    };
  });

  async function arrive(page: string) {
    window.history.replaceState(null, "", "/");
    render(<App />);
    fireEvent.click(await screen.findByRole("button", { name: page }));
  }
  const sheet = () => within(screen.getByRole("dialog"));

  it("asks for a name before the first link, then makes it with what most people want", async () => {
    name = { ...name, name: null, shown: null, suggestion: "sam", reachable: false };
    types = [];
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "New link" }));
    expect(sheet().getByLabelText("Link")).toHaveValue("sam");
    expect(sheet().getByLabelText("Your name")).toHaveValue("");
    expect(sheet().getByLabelText("Your name")).toBeRequired();
    fireEvent.change(sheet().getByLabelText("Your name"), { target: { value: "Sam Rivera" } });
    expect(sheet().getByText("home.example/book/sam")).toBeInTheDocument();
    fireEvent.click(sheet().getByRole("button", { name: "Next" }));
    expect(await screen.findByRole("heading", { name: "New booking link" })).toBeInTheDocument();
    expect(asked("PUT", "/calendar/name")[0].body).toEqual({ name: "sam", shown: "Sam Rivera" });

    fireEvent.change(sheet().getByLabelText("Name"), { target: { value: "30-minute call" } });
    // Friday off, and Monday until midnight.
    fireEvent.click(sheet().getByRole("checkbox", { name: "Fri" }));
    fireEvent.change(sheet().getByLabelText("Mon, to"), { target: { value: "00:00" } });
    fireEvent.click(sheet().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(asked("POST", "/calendar/meeting-types")).toHaveLength(1));
    const made = asked("POST", "/calendar/meeting-types")[0].body!;
    expect(made).toMatchObject({ name: "30-minute call", minutes: 30, where: "meet", calendar: 1, zone: "America/Los_Angeles", busy: null, block: false, most: null, every: null, invitees: 1, notice: 240, ahead: 60, on: true });
    expect(made).not.toHaveProperty("path");
    expect(made.hours).toHaveLength(4);
    expect(made.hours).toContainEqual({ day: "monday", from: "09:00", to: "24:00" });
    expect(await screen.findByText(/Access from anywhere/)).toBeInTheDocument();
  });

  it("books into Uncloud's own calendar when it's chosen, or when there's no other, saying nobody is emailed", async () => {
    const help = "Bookers get a calendar file, not an emailed invitation.";
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "New link" }));
    expect(sheet().getByLabelText("Add to calendar")).toHaveValue("1");
    expect(sheet().queryByText(help)).toBeNull();
    fireEvent.change(sheet().getByLabelText("Add to calendar"), { target: { value: "3" } });
    expect(sheet().getByText(help)).toBeInTheDocument();
  });

  it("doesn't say so when the person's Mail emails them", async () => {
    senders = [{ address: "sam@riverastudio.com", name: null }];
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "New link" }));
    fireEvent.change(sheet().getByLabelText("Add to calendar"), { target: { value: "3" } });
    await waitFor(() => expect(sheet().queryByText("Bookers get a calendar file, not an emailed invitation.")).toBeNull());
  });

  it("starts a link in Uncloud's own calendar with nothing else connected", async () => {
    connected = false;
    types = [];
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "New link" }));
    expect(sheet().getByLabelText("Add to calendar")).toHaveValue("3");
    // There's no Meet to be had there.
    expect(sheet().getByLabelText("Location")).not.toHaveValue("meet");
    fireEvent.change(sheet().getByLabelText("Name"), { target: { value: "Coffee" } });
    fireEvent.change(sheet().getByLabelText("Address or link"), { target: { value: "14 Alder St" } });
    fireEvent.click(sheet().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(asked("POST", "/calendar/meeting-types")).toHaveLength(1));
    expect(asked("POST", "/calendar/meeting-types")[0].body).toMatchObject({ calendar: 3, where: "address", address: "14 Alder St" });
  });

  it("changes what bookers see them called, apart from their link", async () => {
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "Change your name and link" }));
    expect(sheet().getByLabelText("Link")).toHaveValue("sam");
    expect(sheet().getByLabelText("Your name")).toHaveValue("Sam Rivera");
    fireEvent.change(sheet().getByLabelText("Your name"), { target: { value: "Samantha Rivera " } });
    fireEvent.click(sheet().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(asked("PUT", "/calendar/name")[0].body).toEqual({ name: "sam", shown: "Samantha Rivera" });
  });

  it("keeps the name it shows when only the link changes, wherever that name came from", async () => {
    name = { ...name, shown: "Sam" };
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "Change your name and link" }));
    expect(sheet().getByLabelText("Your name")).toHaveValue("Sam");
    fireEvent.change(sheet().getByLabelText("Link"), { target: { value: "sam-rivera" } });
    fireEvent.click(sheet().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(asked("PUT", "/calendar/name")).toHaveLength(1));
    expect(asked("PUT", "/calendar/name")[0].body).toEqual({ name: "sam-rivera", shown: "Sam" });
  });

  it("lists links to copy and switch off, and what's coming up", async () => {
    const written = vi.fn(() => Promise.resolve());
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText: written } });
    types = [type({ problem: "Google didn’t make a Meet for the last booking." })];
    bookings = [
      { id: "b1", type: "Coffee", start: "2026-12-14T22:00:00Z", end: "2026-12-14T23:00:00Z", name: "Lee Park", email: "lee@example.com", others: ["dana@example.com", "mo@example.com"], phone: null, answers: [], state: "booked", cancelledBy: null, reason: null, event: "7", unblocked: ["Home"] },
      { id: "b2", type: "Coffee", start: "2026-12-16T19:00:00Z", end: "2026-12-16T20:00:00Z", name: "Jo", email: "jo@example.com", others: ["ana@example.com"], phone: null, answers: [], state: "cancelled", cancelledBy: "booker", reason: "Unwell", event: null, unblocked: [] },
    ];
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "Copy the link to Coffee" }));
    expect(written).toHaveBeenCalledWith("https://home.example/book/sam/coffee");
    expect(screen.getByText("Google didn’t make a Meet for the last booking.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Today, 2:00.*Lee Park and 2 others ?· Coffee/ })).toBeInTheDocument();
    expect(screen.getByText("Jo and 1 other")).toBeInTheDocument();
    expect(screen.getByText("Unwell")).toBeInTheDocument();
    expect(screen.getByText("Cancelled")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("switch", { name: "Coffee" }));
    await waitFor(() => expect(screen.getByRole("switch", { name: "Coffee" })).toHaveAttribute("aria-checked", "false"));
    expect(asked("PATCH", "/calendar/meeting-types/t1")[0].body).toEqual({ on: false });
    expect(screen.queryByRole("button", { name: "Copy the link to Coffee" })).toBeNull();

    // A booking opens as its event, and is cancelled from there.
    whole = { ...whole, id: "7", title: "Coffee – Lee Park", repeating: false, canAnswer: false, booking: true, end: "2026-12-14T23:00:00Z", booked: bookings[0] };
    vi.spyOn(window, "confirm").mockReturnValue(true);
    fireEvent.click(screen.getByRole("button", { name: /Lee Park/ }));
    expect(await sheet().findByText("Couldn’t block Home. Trying again.")).toBeInTheDocument();
    fireEvent.click(await sheet().findByRole("button", { name: "Cancel meeting" }));
    await waitFor(() => expect(asked("POST", "/calendar/bookings/b1/cancel")).toHaveLength(1));
    expect(await screen.findByText("Your meeting with Lee Park is cancelled.")).toBeInTheDocument();
  });

  it("waits for a booking link switch to save before accepting another toggle", async () => {
    const usual = answer;
    let release!: (response: Response) => void;
    const pending = new Promise<Response>((resolve) => { release = resolve; });
    answer = (method, path, body) => {
      const response = usual(method, path, body);
      return method === "PATCH" && path === "/calendar/meeting-types/t1" && body?.on === false ? pending : response;
    };

    await arrive("Booking links");
    const toggle = await screen.findByRole("switch", { name: "Coffee" });
    fireEvent.click(toggle);
    expect(toggle).toBeDisabled();
    fireEvent.click(toggle);
    expect(asked("PATCH", "/calendar/meeting-types/t1").map((request) => request.body)).toEqual([{ on: false }]);

    release(json(type({ on: false })));
    await waitFor(() => expect(toggle).toBeEnabled());
    fireEvent.click(toggle);
    await waitFor(() => expect(toggle).toHaveAttribute("aria-checked", "true"));
    expect(asked("PATCH", "/calendar/meeting-types/t1").map((request) => request.body)).toEqual([{ on: false }, { on: true }]);
  });

  it("duplicates a link from its menu, just after it and off, and opens the copy as it is now from what's said", async () => {
    types = [type(), type({ id: "t3", name: "Lunch", path: "lunch", link: "https://home.example/book/sam/lunch" })];
    const usual = answer;
    let release!: (response: Response) => void;
    const pending = new Promise<Response>((resolve) => { release = resolve; });
    let switching = true;
    answer = (method, path, body) => {
      if (method === "PATCH" && path === "/calendar/meeting-types/t2") {
        types = types.map((each) => (each.id === "t2" ? { ...each, ...(body as Partial<MeetingType>) } : each));
        if (switching) {
          switching = false;
          return pending;
        }
        return json(types.find((each) => each.id === "t2"));
      }
      if (method !== "POST" || path !== "/calendar/meeting-types/t1/duplicate") return usual(method, path, body);
      const copy = type({ id: "t2", name: "Coffee copy", path: "coffee-copy", link: "https://home.example/book/sam/coffee-copy", on: false });
      types = [types[0], copy, ...types.slice(1)];
      return json(copy);
    };

    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "More for Coffee" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Duplicate" }));
    expect(await screen.findByText("Coffee copy is made.")).toBeInTheDocument();
    expect(asked("POST", "/calendar/meeting-types/t1/duplicate")).toHaveLength(1);
    expect(screen.getAllByRole("switch").map((each) => each.getAttribute("aria-label"))).toEqual(["Coffee", "Coffee copy", "Lunch"]);
    expect(screen.getByRole("switch", { name: "Coffee copy" })).toHaveAttribute("aria-checked", "false");
    expect(screen.queryByRole("button", { name: "Copy the link to Coffee copy" })).toBeNull();

    // Even if clicked while the switch waits, Open uses the saved value, and saving it doesn't turn it off again.
    fireEvent.click(screen.getByRole("switch", { name: "Coffee copy" }));
    expect(screen.getByRole("switch", { name: "Coffee copy" })).toBeDisabled();
    fireEvent.click(screen.getByRole("button", { name: "Open" }));
    expect(screen.queryByRole("dialog")).toBeNull();
    await act(async () => release(json(types.find((each) => each.id === "t2"))));
    expect(await screen.findByRole("heading", { name: "Coffee copy" })).toBeInTheDocument();
    expect(sheet().getByLabelText("Name")).toHaveValue("Coffee copy");
    expect(screen.queryByText("Coffee copy is made.")).toBeNull();
    fireEvent.click(sheet().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(asked("PATCH", "/calendar/meeting-types/t2")).toHaveLength(2));
    expect(asked("PATCH", "/calendar/meeting-types/t2")[1].body).toMatchObject({ name: "Coffee copy", on: true });
  });

  it("keeps a committed copy and deletion visible if list refreshes fail", async () => {
    const copy = type({ id: "t2", name: "Coffee copy", path: "coffee-copy", on: false });
    const later = type({ id: "t3", name: "Coffee copy 2", path: "coffee-copy-2", on: false });
    types = [types[0], later];
    const usual = answer;
    let fail = false;
    answer = (method, path, body) => {
      if (method === "POST" && path === "/calendar/meeting-types/t1/duplicate") {
        fail = true;
        types = [...types, copy];
        return json({ ...copy, insertAfter: later.id });
      }
      if (method === "DELETE" && path === "/calendar/meeting-types/t1") return json({ deleted: true });
      if (fail && method === "GET" && path === "/calendar/meeting-types") return json({ detail: "List unavailable" }, 500);
      return usual(method, path, body);
    };
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "More for Coffee" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Duplicate" }));
    expect(await screen.findByText("Coffee copy is made.")).toBeInTheDocument();
    expect(await screen.findByText("List unavailable")).toBeInTheDocument();
    expect(screen.getAllByRole("switch").map((each) => each.getAttribute("aria-label"))).toEqual(["Coffee", "Coffee copy 2", "Coffee copy"]);
    fireEvent.click(screen.getByRole("button", { name: "Open" }));
    expect(await screen.findByRole("heading", { name: "Coffee copy" })).toBeInTheDocument();
    fireEvent.click(sheet().getByRole("button", { name: "Cancel" }));
    vi.spyOn(window, "confirm").mockReturnValue(true);
    fireEvent.click(screen.getByRole("button", { name: "More for Coffee" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Delete…" }));
    expect(await screen.findByText("Coffee is deleted.")).toBeInTheDocument();
    expect(screen.queryByRole("switch", { name: "Coffee" })).toBeNull();
    expect(screen.getByRole("switch", { name: "Coffee copy" })).toBeInTheDocument();
  });

  it.each([false, true])("keeps the copy and latest switch when an older list read finishes last (fails: %s)", async (fails) => {
    const lunch = type({ id: "t3", name: "Lunch", path: "lunch" });
    const copy = type({ id: "t2", name: "Coffee copy", path: "coffee-copy", on: false });
    types = [types[0], lunch];
    const usual = answer;
    let release!: (response: Response) => void;
    const pending = new Promise<Response>((resolve) => { release = resolve; });
    let delay = false;
    answer = (method, path, body) => {
      if (method === "POST" && path === "/calendar/meeting-types/t1/duplicate") {
        types = [types[0], copy, lunch];
        delay = true;
        return json({ ...copy, insertAfter: "t1" });
      }
      if (method === "GET" && path === "/calendar/meeting-types" && delay) {
        delay = false;
        return pending;
      }
      if (method === "PATCH" && path === "/calendar/meeting-types/t3") {
        const saved = { ...lunch, on: false };
        types = [types[0], copy, saved];
        return json(saved);
      }
      return usual(method, path, body);
    };
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "More for Coffee" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Duplicate" }));
    expect(await screen.findByText("Coffee copy is made.")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("switch", { name: "Lunch" }));
    await waitFor(() => expect(screen.getByRole("switch", { name: "Lunch" })).toHaveAttribute("aria-checked", "false"));
    await act(async () => release(fails ? json({ detail: "Outdated read failed" }, 500) : json([types[0], copy, lunch])));
    expect(screen.queryByText("Outdated read failed")).toBeNull();
    expect(screen.getByRole("switch", { name: "Lunch" })).toHaveAttribute("aria-checked", "false");
    fireEvent.click(screen.getByRole("button", { name: "Open" }));
    expect(await screen.findByRole("heading", { name: "Coffee copy" })).toBeInTheDocument();
  });

  it("dismisses a copy's Open action when leaving Booking links", async () => {
    const usual = answer;
    answer = (method, path, body) => {
      if (method === "POST" && path === "/calendar/meeting-types/t1/duplicate") {
        const copy = type({ id: "t2", name: "Coffee copy", path: "coffee-copy", on: false });
        types = [...types, copy];
        return json(copy);
      }
      return usual(method, path, body);
    };
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "More for Coffee" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Duplicate" }));
    expect(await screen.findByRole("button", { name: "Open" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Accounts" }));
    expect(screen.queryByRole("button", { name: "Open" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Booking links" }));
    expect(await screen.findByRole("switch", { name: "Coffee copy" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Open" })).toBeNull();
  });

  it("deletes a link from its menu only once that's said to be what's wanted", async () => {
    const asking = vi.spyOn(window, "confirm").mockReturnValueOnce(false).mockReturnValueOnce(true);
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: "More for Coffee" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Delete…" }));
    expect(asking).toHaveBeenCalledWith("Delete Coffee? Its link stops working. Meetings already booked stay.");
    expect(asked("DELETE", "/calendar/meeting-types/t1")).toHaveLength(0);

    fireEvent.click(screen.getByRole("button", { name: "More for Coffee" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Delete…" }));
    expect(await screen.findByText("Coffee is deleted.")).toBeInTheDocument();
    expect(asked("DELETE", "/calendar/meeting-types/t1")).toHaveLength(1);
    await waitFor(() => expect(screen.queryByRole("switch", { name: "Coffee" })).toBeNull());
  });

  it("changes one with everything it had, and keeps midnight midnight", async () => {
    types = [type({ minutes: 25, busy: [2], questions: [{ id: "why", label: "Why?", long: true, required: true }] })];
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: /^Coffee ?25 min/ }));
    // A length that isn't one of the usual is there all the same.
    expect(sheet().getByLabelText("Duration")).toHaveValue("25");
    expect(sheet().getByLabelText("Mon, to")).toHaveValue("00:00");
    fireEvent.click(sheet().getByRole("button", { name: "More options" }));
    expect(sheet().getByRole("checkbox", { name: "Work" })).not.toBeChecked();
    fireEvent.click(sheet().getByRole("checkbox", { name: "Work" }));
    fireEvent.click(sheet().getByRole("checkbox", { name: "Uncloud" }));
    fireEvent.click(sheet().getByRole("checkbox", { name: "Holidays" }));
    const block = sheet().getByRole("checkbox", { name: "Block out the time on these calendars when meetings are booked" });
    expect(block).not.toBeChecked();
    fireEvent.click(block);
    expect(within(sheet().getByLabelText("Maximum invitees")).getAllByRole("option").map((option) => option.textContent)).toEqual(["1", "2", "3", "4", "5", "6", "7", "8", "9", "10"]);
    fireEvent.change(sheet().getByLabelText("Maximum invitees"), { target: { value: "4" } });
    fireEvent.change(sheet().getByLabelText("Meeting limit"), { target: { value: "3" } });
    fireEvent.click(sheet().getByRole("button", { name: "Add a question" }));
    fireEvent.change(sheet().getByLabelText("Question 2"), { target: { value: "Who sent you?" } });
    fireEvent.change(sheet().getByLabelText("Link"), { target: { value: "Tea" } });
    fireEvent.click(sheet().getByRole("button", { name: "Add date-specific hours" }));
    fireEvent.click(sheet().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(asked("PATCH", "/calendar/meeting-types/t1")).toHaveLength(1));
    const body = asked("PATCH", "/calendar/meeting-types/t1")[0].body!;
    expect(body).toMatchObject({
      path: "tea", most: 3, minutes: 25, invitees: 4, block: true,
      // Work and Uncloud, which are what's marked busy: so it follows that.
      busy: null,
      hours: [{ day: "monday", from: "09:00", to: "24:00" }], days: [{ date: "2026-12-15", hours: [] }],
      questions: [{ id: "why", label: "Why?", long: true, required: true }, { id: "q1", label: "Who sent you?", long: false, required: false }],
    });
    expect(body).not.toHaveProperty("link");
    expect(body).not.toHaveProperty("problem");
  });

  it.each([
    { secondAddress: "sam@icloud.com", googleGroup: "sam@gmail.com", iCloudGroup: "sam@icloud.com" },
    { secondAddress: "sam@gmail.com", googleGroup: "sam@gmail.com · Google Calendar", iCloudGroup: "sam@gmail.com · iCloud Calendar" },
  ])("says whose each calendar is, and who can book one that isn't on the page, when the second account is $secondAddress", async ({ secondAddress, googleGroup, iCloudGroup }) => {
    const usual = answer;
    const work = (id: number, account: string, busy: boolean) =>
      ({ id, account, name: "Work", shown: true, busy, color: "blue", owned: true, writable: true, main: true, checkedAt: null, problem: null });
    answer = (method, path, body) =>
      path === "/calendar/calendars"
        ? json([
            { id: "a1", address: "sam@gmail.com", name: null, provider: "google", providerName: "Google Calendar", calendars: [work(1, "a1", true)] },
            { id: "a2", address: secondAddress, name: null, provider: "icloud", providerName: "iCloud Calendar", calendars: [work(2, "a2", false)] },
          ])
        : usual(method, path, body);
    await arrive("Booking links");
    fireEvent.click(await screen.findByRole("button", { name: /^Coffee ?1 hr/ }));
    fireEvent.click(sheet().getByRole("button", { name: "More options" }));
    expect(within(sheet().getByLabelText("Add to calendar")).getAllByRole("option").map((option) => option.textContent)).toEqual([
      `Work · ${googleGroup}`,
      `Work · ${iCloudGroup}`,
    ]);
    const counted = (account: string) => {
      const group = within(sheet().getByRole("group", { name: account }));
      expect(group.getByText(account)).toBeVisible();
      return group.getByRole("checkbox", { name: "Work" });
    };
    expect(counted(googleGroup)).toBeChecked();
    expect(counted(iCloudGroup)).not.toBeChecked();
    fireEvent.click(counted(iCloudGroup));

    const listed = sheet().getByRole("checkbox", { name: "Show on my booking page" });
    expect(listed).toHaveAccessibleDescription("Listed at home.example/book/sam.");
    fireEvent.click(listed);
    expect(listed).toHaveAccessibleDescription("Only people with its link can book it.");
    fireEvent.click(sheet().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(asked("PATCH", "/calendar/meeting-types/t1")).toHaveLength(1));
    expect(asked("PATCH", "/calendar/meeting-types/t1")[0].body).toMatchObject({ busy: [1, 2], listed: false });
  });

  it("answers an invitation, asking which when it repeats", async () => {
    await arrive("Calendar");
    fireEvent.click(await screen.findByRole("button", { name: /^Planning/ }));
    fireEvent.click(await sheet().findByRole("button", { name: "Accept" }));
    expect(asked("POST", "/calendar/events/")).toHaveLength(0);
    fireEvent.click(sheet().getByRole("button", { name: "All of them" }));
    await waitFor(() => expect(sheet().getByRole("button", { name: "Accept" })).toBeEnabled());
    expect(asked("POST", "/calendar/events/")[0]).toMatchObject({
      path: "/calendar/events/7-20261214T180000Z/answer?zone=America%2FLos_Angeles",
      body: { answer: "accepted", all: true, start: "2026-12-14T18:00:00Z", end: "2026-12-14T19:00:00Z" },
    });
    expect(sheet().getByRole("button", { name: "Accept" })).toHaveAttribute("aria-pressed", "true");
    expect(sheet().queryByRole("button", { name: "This one" })).toBeNull();
  });

  it("shows an invitation that has moved again rather than answering it", async () => {
    whole = { ...whole, repeating: false };
    const usual = answer;
    answer = (method, path, body) => {
      if (method !== "POST" || !path.includes("/answer")) return usual(method, path, body);
      whole = { ...whole, start: "2026-12-14T23:00:00Z", end: "2026-12-15T00:00:00Z" };
      return json({ detail: "This event has changed. Look at it again, then answer." }, 412);
    };
    await arrive("Calendar");
    fireEvent.click(await screen.findByRole("button", { name: /^Planning/ }));
    fireEvent.click(await sheet().findByRole("button", { name: "Decline" }));
    expect(await sheet().findByRole("alert")).toHaveTextContent("has changed");
    expect(await sheet().findByText(/3:00.*4:00/)).toBeInTheDocument();
    expect(sheet().getByRole("button", { name: "Decline" })).toHaveAttribute("aria-pressed", "false");
  });

  it("offers no answer to an event that isn't theirs to answer", async () => {
    whole = { ...whole, canAnswer: false };
    await arrive("Calendar");
    fireEvent.click(await screen.findByRole("button", { name: /^Planning/ }));
    await waitFor(() => expect(asked("GET", "/calendar/events/7")).not.toHaveLength(0));
    expect(sheet().queryByRole("button", { name: "Accept" })).toBeNull();
  });
});
