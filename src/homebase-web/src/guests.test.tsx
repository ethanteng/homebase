import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import type { CalendarEvent, CalendarEventWhole, CalendarGroup, CalendarGuest, GuestOffer, GuestSender } from "./calendarApi";

/**
 * Guests of events of the person's own calendar in the web app (docs/calendar.md, Guests): inviting people at home and
 * anybody by email, telling them what's changed, and answering an invitation from somebody at home.
 */

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const OWN: CalendarGroup = {
  id: "uncloud", address: "", name: null, provider: "uncloud", providerName: "Uncloud",
  calendars: [{ id: 1, account: "uncloud", name: "Uncloud", shown: true, busy: true, color: "blue", owned: true, writable: true, main: true, checkedAt: null, problem: null }],
};
const guest = (name: string | null, email: string | null, fields: Partial<CalendarGuest> = {}): CalendarGuest =>
  ({ name, email, answer: "none", organizer: false, self: false, optional: false, ...fields });
const dinner = (fields: Partial<CalendarEventWhole> = {}): CalendarEventWhole => ({
  id: "10", calendar: 1, title: "Dinner with the Parks", allDay: false, start: "2026-12-20T02:00:00Z", end: "2026-12-20T04:00:00Z", timeZone: "America/Los_Angeles",
  location: "22 Cedar Ln", busy: true, tentative: false, answer: null, repeating: false, booking: false, video: null, notes: null,
  guests: [guest("Sam Rivera", "sam@riverastudio.com", { organizer: true, self: true, answer: "accepted", user: "u" }), guest("Dana Park", "dana@parkfamily.net", { answer: "accepted" }),
    guest("Jamie Rivera", null, { user: "j" })],
  link: null, canAnswer: false, booked: null, repeat: null, canEdit: true, version: "v1", reminders: [60], ...fields,
});

interface Sent {
  method: string;
  path: string;
  body?: Record<string, unknown>;
}
let sent: Sent[];
let senders: GuestSender[];
let offers: GuestOffer[];
let events: CalendarEventWhole[];
let mail: boolean;

async function serve(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const path = String(input).replace(/^\/api/, "");
  const method = init?.method ?? "GET";
  const body = typeof init?.body === "string" ? (JSON.parse(init.body) as Record<string, unknown>) : undefined;
  if (method !== "GET" && path.startsWith("/calendar/")) {
    sent.push({ method, path, body });
    return json(events[0] ?? dinner());
  }
  if (path === "/session")
    return json({
      setupNeeded: false, hostConfigured: true, calendar: true, chat: false, mail,
      user: { id: "u", username: "sam", displayName: "Sam Rivera", isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null },
    });
  if (path.startsWith("/library")) return json({ rootPath: "/x", name: "x", hostRoot: null, canPickFolder: false });
  if (path.startsWith("/storage")) return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100, usersBytes: 0 });
  if (path.startsWith("/files")) return json({ path: "", entries: [], parent: null });
  // Mail is only gone to here, not looked at.
  if (path.startsWith("/mail/")) return new Promise<Response>(() => {});
  if (path === "/uploads" || path === "/calendar/providers" || path === "/calendar/accounts") return json([]);
  if (path === "/calendar/settings") return json({ weekStart: "sunday", reminders: [10] });
  if (path === "/calendar/calendars") return json([OWN]);
  if (path === "/calendar/senders") return json(senders);
  if (path.startsWith("/calendar/guests?")) return json(offers);
  if (path.startsWith("/calendar/reminders")) return json({ now: new Date().toISOString(), reminders: [] });
  if (path.startsWith("/calendar/events?")) return json({ cursor: 7, events: events satisfies CalendarEvent[], truncated: false });
  if (path.startsWith("/calendar/events/")) return json(events.find((each) => path.startsWith(`/calendar/events/${each.id}?`)));
  if (path.startsWith("/calendar/changes")) return new Promise<Response>(() => {});
  return json({});
}

const panel = () => within(screen.getAllByRole("dialog")[0]);
const type = (field: HTMLElement, value: string) => fireEvent.change(field, { target: { value } });

async function open() {
  window.history.replaceState(null, "", "/");
  render(<App />);
  fireEvent.click(await screen.findByRole("button", { name: "Calendar" }));
  await screen.findByRole("group", { name: "View" });
}

beforeEach(() => {
  vi.stubEnv("TZ", "America/Los_Angeles");
  vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-14T18:12:00Z") });
  vi.stubGlobal("fetch", vi.fn(serve));
  window.localStorage.clear();
  [sent, events, mail] = [[], [], true];
  senders = [{ address: "sam@riverastudio.com", name: null }, { address: "sam.rivera@icloud.com", name: null }];
  offers = [{ name: "Jamie Rivera", email: null, user: "j" }, { name: "Jordan Park", email: "jordan@parkfamily.net", user: null }];
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
  vi.useRealTimers();
  vi.restoreAllMocks();
});

describe("inviting", () => {
  it("offers people at home and from mail as a name is typed, and takes an address typed whole", async () => {
    await open();
    fireEvent.click(screen.getByRole("button", { name: "New event" }));
    type(await panel().findByLabelText("Title"), "Dinner with the Parks");
    const field = panel().getByRole("combobox", { name: "Guests" });
    type(field, "j");
    const people = await panel().findByRole("listbox", { name: "People" });
    expect(within(people).getAllByRole("option").map((option) => option.textContent)).toEqual(["JJamie RiveraAt home", "JJordan Parkjordan@parkfamily.net"]);
    fireEvent.mouseDown(within(people).getByRole("option", { name: /Jamie Rivera/ }));
    type(field, "Dana Park <dana@parkfamily.net>");
    fireEvent.keyDown(field, { key: "Enter" });
    expect(panel().getByRole("button", { name: "Remove Dana Park" })).toBeInTheDocument();
    // From where it's said, when there's more than one place.
    type(panel().getByLabelText("Send invitations from"), "sam.rivera@icloud.com");
    fireEvent.click(panel().getByRole("button", { name: "Save and invite" }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0].body).toMatchObject({ guests: [{ user: "j", name: "Jamie Rivera", email: null }, { email: "dana@parkfamily.net", name: "Dana Park" }], from: "sam.rivera@icloud.com" });
  });

  it("says where Mail is when an address is typed without it", async () => {
    senders = [];
    await open();
    fireEvent.click(screen.getByRole("button", { name: "New event" }));
    const field = await panel().findByRole("combobox", { name: "Guests" });
    expect(panel().queryByText(/To invite people by email/)).toBeNull();
    type(field, "dana@parkfamily.net");
    expect(panel().getByText(/To invite people by email/)).toBeInTheDocument();
    expect(panel().queryByLabelText("Send invitations from")).toBeNull();
    fireEvent.click(panel().getByRole("button", { name: "connect an email account" }));
    // Mail's accounts, where one is connected.
    await waitFor(() => expect(vi.mocked(fetch).mock.calls.some(([input]) => String(input).startsWith("/api/mail/accounts"))).toBe(true));
    expect(screen.queryByRole("dialog")).toBeNull();
  });
});

describe("changing one with guests", () => {
  async function edit() {
    events = [dinner()];
    await open();
    fireEvent.click(await screen.findByRole("button", { name: /Dinner with the Parks/ }));
    fireEvent.click(await panel().findByRole("button", { name: "Edit" }));
    await panel().findByLabelText("Title");
  }

  it("asks whether they're told what they'd see has changed, saying when it was and is", async () => {
    await edit();
    fireEvent.change(panel().getAllByLabelText("Starts at")[0], { target: { value: "19:00" } });
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    const ask = within(await screen.findByRole("dialog", { name: "Tell 2 guests it’s changed?" }));
    expect(ask.getByText("6:00 PM – 8:00 PM")).toContainHTML("del");
    fireEvent.click(ask.getByRole("button", { name: "Save without telling them" }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0].body).toMatchObject({ start: "2026-12-19T19:00", tell: false, which: "all" });
  });

  it("doesn't ask about what's only the person's, and invites whoever's added", async () => {
    await edit();
    type(panel().getByLabelText("Reminder"), "10");
    const field = panel().getByRole("combobox", { name: "Guests" });
    type(field, "jo@lindqvist.co");
    fireEvent.keyDown(field, { key: "Enter" });
    fireEvent.click(panel().getByRole("button", { name: "Remove Dana Park" }));
    fireEvent.click(panel().getByRole("button", { name: "Save and invite" }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0].body).toMatchObject({ reminders: [10], guests: [{ user: "j" }, { email: "jo@lindqvist.co" }], tell: true });
  });

  it("says its guests are told when one still to come is deleted, and what didn't go to whom", async () => {
    events = [dinner({ guests: [...dinner().guests, guest(null, "nobody@nowhere.test", { unsent: "The server wouldn’t send to nobody@nowhere.test." })] })];
    await open();
    fireEvent.click(await screen.findByRole("button", { name: /Dinner with the Parks/ }));
    const list = within(await panel().findByRole("list", { name: "Guests" }));
    expect(list.getByText("Not sent")).toHaveAttribute("title", "The server wouldn’t send to nobody@nowhere.test.");
    fireEvent.click(panel().getByRole("button", { name: "Delete" }));
    const ask = within(await screen.findByRole("dialog", { name: "Delete Dinner with the Parks?" }));
    expect(ask.getByText("Its 3 guests are told it’s cancelled.")).toBeInTheDocument();
    fireEvent.click(ask.getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(sent.map(({ method }) => method)).toEqual(["DELETE"]));
  });
});

describe("one that repeats", () => {
  it("says its guests are told of what's still to come of it, whichever times go", async () => {
    events = [dinner({ repeating: true, start: "2026-12-14T16:00:00Z", end: "2026-12-14T17:00:00Z", repeat: "FREQ=WEEKLY" })];
    await open();
    fireEvent.click(await screen.findByRole("button", { name: /Dinner with the Parks/ }));
    fireEvent.click(await panel().findByRole("button", { name: "Delete" }));
    expect(await panel().findByText("Its 2 guests are told of any still to come.")).toBeInTheDocument();
    expect(panel().getByRole("button", { name: "This one" })).toBeInTheDocument();
  });
});

describe("one kept from another calendar", () => {
  it("leaves who was invited from there as it is, and tells nobody", async () => {
    events = [dinner({ from: { calendar: "Work", provider: "Google" },
      guests: [guest("Sam Rivera", "sam@riverastudio.com", { organizer: true, self: true, answer: "accepted" }), guest("Lee", "lee@example.com", { answer: "accepted" })] })];
    await open();
    fireEvent.click(await screen.findByRole("button", { name: /Dinner with the Parks/ }));
    fireEvent.click(await panel().findByRole("button", { name: "Edit" }));
    await panel().findByLabelText("Title");
    expect(panel().queryByRole("combobox", { name: "Guests" })).toBeNull();
    fireEvent.change(panel().getAllByLabelText("Starts at")[0], { target: { value: "19:00" } });
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(screen.queryByRole("dialog", { name: /Tell/ })).toBeNull();
    expect(sent[0].body).not.toHaveProperty("guests");
  });
});

describe("an invitation from somebody at home", () => {
  it("is answered for all of it, and isn't theirs to change", async () => {
    events = [dinner({ canEdit: false, canAnswer: true, repeating: true, answer: "none",
      guests: [guest("Sam Rivera", null, { organizer: true, user: "s", answer: "accepted" }), guest("Jamie Rivera", null, { self: true, user: "u" })] })];
    await open();
    fireEvent.click(await screen.findByRole("button", { name: /Dinner with the Parks/ }));
    const answer = within(await panel().findByRole("group", { name: "Your answer" }));
    expect(panel().queryByRole("button", { name: "Edit" })).toBeNull();
    fireEvent.click(answer.getByRole("button", { name: "Accept" }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0].body).toMatchObject({ answer: "accepted", all: true });
    expect(panel().queryByRole("group", { name: "Which ones" })).toBeNull();
  });
});
