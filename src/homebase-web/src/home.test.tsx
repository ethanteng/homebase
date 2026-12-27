import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import type { Place, PlacedWidget } from "./homeApi";
import { moveTo, place, usual } from "./homeLayout";
import { money } from "./lincApi";
import { inFahrenheit, timeIn, weatherLook } from "./HomeWidgets";
import { unsavedWork } from "./unsaved";

/**
 * Home (docs/home.md), as a person and the host meet it: what's on it to begin with and what each widget says, choosing
 * and moving them, and what's kept of that.
 */

type Said = { kind: string; size: string; place?: Place | null; linc?: string | null };
type Kept = { widgets: Said[] | null; weather: { available: boolean; fahrenheit: boolean | null }; linc: { connections: { id: string; name: string }[] } };
let home: Kept;
let on: { mail: boolean; calendar: boolean; chat: boolean };
let sent: { method: string; path: string; body: unknown; as: string | null }[];
let refuse: ((method: string, path: string) => Response | Promise<Response> | null) | null;
/** What an Ask Linc has, once they've connected it, and what's in any that has something else. */
let linc: { state: string; said: object | null; cachedAt?: string } | null;
let others: Record<string, object>;
let todos: object[];
let events: object[];
let mail: object[];
let conversations: object[];

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const ME = { id: "u", username: "ada", displayName: "Ada", isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null };
const MAINE = { id: 7, name: "Portland", region: "Maine", country: "US", zone: "America/New_York" };
const TOKYO = { id: 8, name: "Tokyo", region: null, country: "JP", zone: "Asia/Tokyo" };
const FORECAST = {
  temperature: 20, symbol: "partlycloudy_day", high: 25, low: 10,
  hours: [15, 16, 17, 18, 19, 20].map((hour) => ({ hour, temperature: hour, symbol: "rain" })),
  days: ["2026-12-15", "2026-12-16", "2026-12-17", "2026-12-18", "2026-12-19"].map((day) => ({ day, high: 5, low: -5, symbol: "snow" })),
};

const account = (id: string, group: string, balance: number | null, more: object = {}) => ({
  id, name: id, institution: null, group, balance, currency: "USD", old: null, ...more,
});
const WORTH = {
  currency: "USD", netWorth: 412860, leavesOut: [], cash: 38420, investments: 391650, debt: 17210, homeValue: null, old: null,
  missing: false, reconnect: false, change: { amount: 6240, days: 30 },
  points: [{ day: "2026-11-14", netWorth: 406620 }, { day: "2026-12-01", netWorth: 409000 }, { day: "2026-12-14", netWorth: 412860 }],
  accounts: [
    account("Car loan", "debt", 14900), account("Checking", "cash", 8420), account("Brokerage", "investments", 148900),
    account("401(k)", "investments", 146400), account("Roth IRA", "investments", 96350), account("Savings", "cash", 30000, { old: "2026-12-10T20:00:00Z" }),
    account("Old card", "debt", null),
  ],
};
const PERSONAL = { id: "p1", name: "Personal" };
const BUSINESS = { id: "b2", name: "Business" };
const BOUGHT = [
  { id: "a", day: "2026-12-13", name: "Green Hill Market", amount: -84.12, currency: "USD", category: "Groceries" },
  { id: "b", day: "2026-12-11", name: "Paycheck", amount: 3120, currency: "USD", category: "Income" },
  { id: "c", day: "2026-12-10", name: null, amount: null, currency: "USD", category: null },
];

const todo = (id: string, text: string, day: string, more: object = {}) => ({
  id, text, day, time: null, done: false, repeat: null, path: "Notes/Lists/To-dos.html", list: "To-dos", note: false, ...more,
});
const event = (id: string, title: string, start: string, end: string, more: object = {}) => ({
  id, calendar: 1, title, allDay: !start.includes("T"), start, end, location: null, description: null, answer: null,
  attendees: [], canEdit: true, repeats: false, ...more,
});
const message = (id: number, from: string, subject: string) => ({
  id, subject, from: [from], latest: "2026-12-14T17:00:00Z", messages: 1, unread: 1, starred: false, attachments: false, accounts: ["m1"], snippet: "",
});

/** What was sent, as the host keeps it. */
const arranged = (body: unknown) => (body as { widgets: { kind: string; size: string; place: number | null }[] }).widgets
  .map(({ place, ...each }) => ({ ...each, place: [MAINE, TOKYO].find(({ id }) => id === place) ?? null }));

async function serve(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const path = String(input).replace(/^\/api/, "");
  const method = init?.method ?? "GET";
  const body: unknown = typeof init?.body === "string" ? JSON.parse(init.body) : undefined;
  sent.push({ method, path, body, as: new Headers(init?.headers).get("X-Homebase-User") });
  const other = refuse?.(method, path);
  if (other) return other;
  if (path === "/session") return json({ setupNeeded: false, hostConfigured: true, ...on, user: ME });
  if (path.startsWith("/library")) return json({ rootPath: "/Users/ada/Uncloud", name: "Uncloud", hostRoot: null, canPickFolder: false });
  if (path.startsWith("/storage")) return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100, usersBytes: 0 });
  if (path.startsWith("/imports/job")) return json({ job: null });
  if (path === "/uploads") return json([]);
  if (path === "/home") {
    if (method === "PUT") home.widgets = arranged(body);
    return json(home);
  }
  if (path.startsWith("/home/linc")) {
    const id = path.split("/")[3];
    const { key, name } = (body ?? {}) as { key?: string; name?: string };
    const { connections } = home.linc;
    if (key && !key.startsWith("linc_good")) return json({ detail: "Ask Linc didn’t accept that key." }, 400);
    if (method === "POST") {
      const added = `n${connections.length + 1}`;
      home.linc.connections = [...connections, { id: added, name: name || "Ask Linc" }];
      return json({ added, connections: home.linc.connections });
    }
    if (method === "PUT") home.linc.connections = connections.map((each) => (each.id === id && name ? { id, name } : each));
    if (method === "DELETE") home.linc.connections = connections.filter((each) => each.id !== id);
    if (method !== "GET") return json(home.linc);
    const connection = connections.find((each) => each.id === id);
    const called = connections.length > 1 ? connection?.name ?? null : null;
    if (!connection) return json({ state: "unset", said: null, called });
    if (others[id]) return json({ state: "ready", said: others[id], called });
    return json({ called, ...(path.endsWith("/transactions") ? { state: "ready", said: { old: null, missing: false, transactions: BOUGHT } } : (linc ?? { state: "ready", said: WORTH })) });
  }
  if (path.startsWith("/home/weather")) {
    if (method !== "PUT") return json({ ...FORECAST, temperature: path.endsWith("=8") ? 5 : 20 });
    home.weather.fahrenheit = (body as { fahrenheit: boolean }).fahrenheit;
    return json(home);
  }
  if (path.startsWith("/home/places")) return json({ places: path.includes("Port") ? [MAINE] : path.includes("Tok") ? [TOKYO] : [] });
  if (path.startsWith("/notes/todos")) {
    if (method === "PATCH") {
      todos = todos.map((each) => ({ ...each, done: (each as { id: string }).id === (body as { id: string }).id ? true : (each as { done: boolean }).done }));
    }
    return json({ todos, lists: [{ path: "Notes/Lists/To-dos.html", name: "To-dos", open: todos.length, done: 0 }], reading: false });
  }
  if (path.startsWith("/calendar/changes") || path.startsWith("/mail/changes") || path.startsWith("/chat/changes"))
    return new Promise((_, reject) => init?.signal?.addEventListener("abort", () => reject(new DOMException("", "AbortError"))));
  if (path.startsWith("/files")) return json({ path: "", entries: [], parent: null, skippedCount: 0 });
  if (path === "/calendar/accounts") return json([]);
  if (["/mail/accounts", "/mail/drafts", "/mail/providers"].includes(path)) return json([]);
  if (path === "/calendar/calendars")
    return json([{ id: "a", address: "ada@icloud.com", name: null, provider: "icloud", providerName: "iCloud Calendar", calendars: [
      { id: 1, account: "a", name: "Family", color: "green", shown: true, canEdit: true },
      { id: 2, account: "a", name: "Work", color: "orange", shown: false, canEdit: true },
    ] }]);
  if (path.startsWith("/calendar/events?")) return json({ cursor: 1, truncated: false, events });
  if (path.startsWith("/calendar/events/")) {
    const id = decodeURIComponent(path.split("?")[0].split("/").at(-1)!);
    const found = events.find((each) => (each as { id: string }).id === id);
    return found ? json({ ...found, notes: null, guests: [], link: null }) : json({ detail: "Event not found." }, 404);
  }
  if (path.startsWith("/mail/mailboxes")) return json({ cursor: 1, together: [{ id: "inbox", role: "inbox", unread: mail.length }], accounts: [] });
  if (path.startsWith("/mail/conversations?")) return json({ cursor: 1, conversations: mail, next: null });
  if (path === "/chat")
    return json({
      me: { id: "u", name: "Ada", guest: false }, conversations, cursor: 1,
      people: [{ id: "u", name: "Ada", guest: false }, { id: "n", name: "Nora", guest: false }],
    });
  if (path.startsWith("/chat/conversations/"))
    return json({ messages: [{ id: 5, author: "n", body: "**Dinner** at six?", attachments: [], gif: null, deleted: false, createdAt: "2026-12-14T17:00:00Z", reactions: [] }] });
  return json({});
}

const widgets = () => within(screen.getByRole("list", { name: "Widgets on Home" }));
const card = (name: RegExp | string) => within(widgets().getByRole("heading", { name }).closest(".home-card") as HTMLElement);
/** What's on Home in the order it's kept in, which is where it's drawn. */
const kept = () => home.widgets?.map(({ kind, size, place, linc }) => [kind, size, place?.name, linc].filter(Boolean).join(" "));

async function open() {
  window.history.replaceState(null, "", "/");
  render(<App />);
  await screen.findByRole("list", { name: "Widgets on Home" });
}
async function edit() {
  await open();
  fireEvent.click(screen.getByRole("button", { name: "Edit" }));
}
const side = () => within(screen.getByRole("complementary", { name: "Widgets to add" }));
/** Opens or closes a group at the side, where the first is open to begin with. */
const group = (name: string) => fireEvent.click(side().getByRole("button", { name }));

beforeEach(() => {
  vi.stubEnv("TZ", "America/Los_Angeles");
  vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-14T18:12:00Z") });
  window.localStorage.clear();
  home = { widgets: null, weather: { available: true, fahrenheit: null }, linc: { connections: [] } };
  linc = null;
  others = {};
  on = { mail: true, calendar: true, chat: true };
  sent = [];
  refuse = null;
  todos = [];
  events = [];
  mail = [];
  conversations = [];
  vi.stubGlobal("fetch", serve);
});
afterEach(() => {
  unsavedWork.abandon();
  unsavedWork.signedInAs(null);
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
  vi.useRealTimers();
});

describe("the grid", () => {
  const all = usual(() => true);

  it("puts each in the first gap it fits, with none left open to begin with", () => {
    for (const has of [() => true, (kind: string) => kind !== "weather", (kind: string) => !["mail", "chat", "events", "weather"].includes(kind)]) {
      const placed = usual(has);
      const { spots } = place(placed, 4);
      const taken = [...spots.values()].flatMap(({ row, column, across, down }) =>
        Array.from({ length: across * down }, (_, index) => (row + Math.floor(index / across)) * 4 + column + (index % across)));
      expect(new Set(taken).size).toBe(taken.length);
    }
    expect(Object.fromEntries(place(all, 4).spots)).toMatchObject({
      date: { row: 0, column: 0 }, clock: { row: 0, column: 1 }, todos: { row: 0, column: 2 }, weather: { row: 1, column: 0 },
    });
    // A small one later on goes back to a gap a wide one left.
    const { spots, rows } = place([{ id: "a", size: "small" }, { id: "b", size: "large" }, { id: "c", size: "small" }], 2);
    expect(spots.get("b")).toMatchObject({ row: 1, column: 0 });
    expect(spots.get("c")).toMatchObject({ row: 0, column: 1 });
    expect(rows).toBe(3);
  });

  it("moves one among the rest", () => {
    const kinds = (list: PlacedWidget[]) => list.map((each) => each.kind).slice(0, 4);
    expect(kinds(moveTo(all, "date", 2))).toEqual(["clock", "todos", "date", "weather"]);
    expect(kinds(moveTo(all, "todos", 0))).toEqual(["todos", "date", "clock", "weather"]);
    expect(moveTo(all, "chat", 99).at(-1)!.kind).toBe("chat");
  });
});

describe("Home", () => {
  it("is what opens first, with a widget for each thing somebody has", async () => {
    await open();
    expect(screen.getByRole("button", { name: "Home" })).toHaveAttribute("aria-current", "page");
    expect(widgets().getAllByRole("heading").map((each) => each.textContent)).toEqual(["To-dos today", "Events today", "New mail", "New messages"]);
    expect(widgets().getByText("Monday")).toBeInTheDocument();
    expect(widgets().getByRole("img", { name: "10:12 AM" })).toBeInTheDocument();
    expect(widgets().getByRole("button", { name: "Choose a place" })).toBeInTheDocument();
    expect(await widgets().findByText("Nothing due today")).toBeInTheDocument();
    expect(await widgets().findByText("Nothing on today")).toBeInTheDocument();
    expect(await widgets().findByText("No new mail")).toBeInTheDocument();
    expect(await widgets().findByText("No new messages")).toBeInTheDocument();
    // Looking at it isn't changing it.
    expect(sent.filter((each) => each.path.startsWith("/home") && each.method !== "GET")).toEqual([]);
  });

  it("leaves out what somebody doesn't have, and asks for none of it", async () => {
    on = { mail: false, calendar: false, chat: false };
    home.weather.available = false;
    await edit();
    expect(widgets().getAllByRole("heading", { hidden: true }).map((each) => each.textContent)).toEqual(["To-dos today"]);
    for (const name of ["Uncloud", "Ask Linc", "OpenClaw"]) group(name);
    const offered = (name: string) => within(side().getByRole("list", { name })).getAllByRole("button").map((each) => each.getAttribute("aria-label"));
    expect(offered("Time and weather")).toEqual(["Add Date", "Add Clock", "Add Digital clock"]);
    expect(offered("Uncloud")).toEqual(["Add To-dos today"]);
    expect(offered("Ask Linc")).toEqual(["Add Overview", "Add Net worth", "Add Accounts", "Add Transactions"]);
    expect(offered("OpenClaw")).toEqual(["Add Chat"]);
    expect(sent.filter((each) => /^\/(mail|calendar|chat)\/?/.test(each.path))).toEqual([]);
  });

  it("goes to a folder that was asked for instead, and comes back from the name at the top", async () => {
    window.history.replaceState(null, "", "/#Trip");
    render(<App />);
    const main = within(await screen.findByRole("navigation", { name: "Main" }));
    await waitFor(() => expect(main.getByRole("button", { name: "My files" })).toHaveAttribute("aria-current", "page"));
    fireEvent.click(screen.getByRole("link", { name: "Uncloud home" }));
    expect(await screen.findByRole("heading", { name: "Home", level: 1 })).toBeInTheDocument();
    expect(window.location.hash).toBe("");

    // Back is to the folder.
    act(() => {
      window.history.replaceState(null, "", "/#Trip");
      window.dispatchEvent(new HashChangeEvent("hashchange"));
    });
    await waitFor(() => expect(main.getByRole("button", { name: "My files" })).toHaveAttribute("aria-current", "page"));
  });

  it("can be tried again when it couldn't be read", async () => {
    window.history.replaceState(null, "", "/");
    refuse = (_, path) => (path === "/home" ? json({ detail: "The host is restarting." }, 503) : null);
    render(<App />);
    expect(await screen.findByRole("alert")).toHaveTextContent("The host is restarting.");
    refuse = null;
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("list", { name: "Widgets on Home" })).toBeInTheDocument();
  });
});

describe("its widgets", () => {
  it("have what's to be done today and what's late, ticked there and then", async () => {
    todos = [
      todo("1", "Call the plumber", "2026-12-14", { time: "15:00" }), todo("2", "Water the plants", "2026-12-13"),
      todo("3", "Pack", "2026-12-15"), todo("4", "Old", "2026-12-14", { done: true }),
    ];
    await open();
    const row = (await widgets().findByRole("checkbox", { name: "Water the plants" })).closest("li")!;
    expect(row).toHaveTextContent("Yesterday");
    expect(card("To-dos today").getAllByRole("checkbox")).toHaveLength(2);
    expect(card("To-dos today").getByText("3 PM")).toBeInTheDocument();
    fireEvent.click(widgets().getByRole("checkbox", { name: "Water the plants" }));
    expect(widgets().getByRole("checkbox", { name: "Water the plants" })).toBeChecked();
    await waitFor(() => expect(sent.some((each) => each.method === "PATCH" && each.path.startsWith("/notes/todos"))).toBe(true));
  });

  it("say how many to-dos there wasn't room for", async () => {
    todos = Array.from({ length: 8 }, (_, index) => todo(String(index), `Thing ${index}`, "2026-12-14"));
    await open();
    expect(await card(/^To-dos today/).findAllByRole("checkbox")).toHaveLength(6);
    expect(card(/^To-dos today/).getByText("2 more")).toBeInTheDocument();
  });

  it("have what's on today from the calendars that are shown, but not what's over or was declined", async () => {
    events = [
      event("1", "Standup", "2026-12-14T17:00:00Z", "2026-12-14T17:30:00Z"),
      event("2", "Dentist", "2026-12-14T18:00:00Z", "2026-12-14T19:00:00Z"),
      event("3", "Swimming", "2026-12-15T01:30:00Z", "2026-12-15T02:30:00Z"),
      event("4", "Nana here", "2026-12-14", "2026-12-16"),
      event("5", "Party", "2026-12-15T04:00:00Z", "2026-12-15T06:00:00Z", { answer: "declined" }),
      event("6", "Review", "2026-12-14T20:00:00Z", "2026-12-14T21:00:00Z", { calendar: 2 }),
    ];
    await open();
    await widgets().findByRole("button", { name: /Dentist/ });
    const rows = card("Events today").getAllByRole("listitem").map((each) => each.textContent);
    expect(rows).toEqual(["Nana hereAll day", "DentistNow", "Swimming5:30 PM"]);
    fireEvent.click(widgets().getByRole("button", { name: /Swimming/ }));
    expect(await screen.findByRole("dialog")).toHaveTextContent("Swimming");
    expect(screen.getByRole("button", { name: "Calendar" })).toHaveAttribute("aria-current", "page");
  });

  it("say when the day's events are over", async () => {
    events = [event("1", "Standup", "2026-12-14T17:00:00Z", "2026-12-14T17:30:00Z")];
    await open();
    expect(await widgets().findByText("Nothing more today")).toBeInTheDocument();
  });

  it("have the newest unread mail, which opens in Mail", async () => {
    mail = [message(31, "Priya", "Saturday"), message(32, "Lee", "Invoice")];
    await open();
    expect(await widgets().findByRole("button", { name: /Priya.*Saturday/ })).toBeInTheDocument();
    expect(sent.some((each) => each.path === "/mail/conversations?mailbox=inbox&unread=true&limit=4")).toBe(true);
    await waitFor(() => expect(card(/^New mail/).getByText("2")).toBeInTheDocument());
    fireEvent.click(widgets().getByRole("button", { name: /Priya.*Saturday/ }));
    await waitFor(() => expect(sent.some((each) => each.path.startsWith("/mail/conversations/31"))).toBe(true));
    expect(screen.getByRole("button", { name: /^Mail/ })).toHaveAttribute("aria-current", "page");
  });

  it("have who's said something new, and what", async () => {
    const people = { archived: false, closed: false, lastMessageAt: "2026-12-14T17:00:00Z", lastReadMessageId: 0, mentions: 0, topic: null, private: false };
    conversations = [
      { id: "c1", kind: "direct", name: null, people: ["u", "n"], unread: 2, ...people },
      { id: "c2", kind: "channel", name: "house", people: ["u", "n"], unread: 1, ...people, lastMessageAt: "2026-12-14T16:00:00Z" },
      { id: "c3", kind: "channel", name: "quiet", people: ["u", "n"], unread: 0, ...people },
    ];
    await open();
    await waitFor(() => expect(card(/^New messages/).getAllByRole("listitem")).toHaveLength(2));
    const [direct, channel] = card(/^New messages/).getAllByRole("listitem");
    expect(direct).toHaveTextContent(/Nora.*Dinner at six\?$/);
    expect(direct).not.toHaveTextContent("Nora: Dinner");
    expect(channel).toHaveTextContent("Nora: Dinner at six?");
    expect(card(/^New messages/).getByText("3")).toBeInTheDocument();
  });

  it("keep one that couldn't be read from taking the rest with it", async () => {
    refuse = (_, path) => (path.startsWith("/calendar/events?") ? json({ detail: "No." }, 503) : null);
    await open();
    expect(await card("Events today").findByText("Couldn’t be read just now.")).toBeInTheDocument();
    expect(await widgets().findByText("Nothing due today")).toBeInTheDocument();
  });
});

describe("the weather", () => {
  it("is for a place that's typed in, in what's usual there or as chosen", async () => {
    await open();
    fireEvent.click(widgets().getByRole("button", { name: "Choose a place" }));
    const sheet = within(screen.getByRole("dialog"));
    expect(sheet.getByLabelText("City or town")).toHaveFocus();
    fireEvent.change(sheet.getByLabelText("City or town"), { target: { value: "Nowhere" } });
    expect(await sheet.findByText("Nothing called “Nowhere”")).toBeInTheDocument();
    fireEvent.change(sheet.getByLabelText("City or town"), { target: { value: "Port" } });
    fireEvent.click(await sheet.findByRole("button", { name: /Portland.*Maine, United States/ }));
    expect(await widgets().findByText("68°")).toBeInTheDocument();
    expect(widgets().getByText("High 77° · Low 50°")).toBeInTheDocument();
    expect(widgets().getByText("Partly cloudy")).toBeInTheDocument();
    expect(widgets().getAllByRole("img", { name: "Rain" })).toHaveLength(4);
    expect(widgets().getByRole("link", { name: "MET Norway" })).toBeInTheDocument();
    expect(sent.find((each) => each.method === "PUT")).toMatchObject({ path: "/home" });
    await waitFor(() => expect(kept()).toContain("weather medium Portland"));

    fireEvent.click(screen.getByRole("button", { name: "Edit" }));
    fireEvent.click(widgets().getByRole("button", { name: "Choose a place for Weather, Portland" }));
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "°C" }));
    expect(await widgets().findByText("20°")).toBeInTheDocument();
  });

  it("is for as many places as somebody likes, each with its own forecast", async () => {
    home.widgets = [{ kind: "weather", size: "small", place: MAINE }];
    await edit();
    fireEvent.click(screen.getByRole("button", { name: "Add Weather" }));
    expect(screen.getByRole("button", { name: "Move Weather" })).toHaveFocus();
    // Until it's for somewhere, a click anywhere on it says where.
    fireEvent.click(screen.getByRole("button", { name: "Move Weather" }));
    const sheet = within(screen.getByRole("dialog", { name: "Weather" }));
    fireEvent.change(sheet.getByLabelText("City or town"), { target: { value: "Tok" } });
    fireEvent.click(await sheet.findByRole("button", { name: /Tokyo.*Japan/ }));
    await waitFor(() => expect(kept()).toEqual(["weather small Portland", "weather medium Tokyo"]));
    expect(await card("TokyoMET Norway").findByText("41°")).toBeInTheDocument();
    expect(await card("PortlandMET Norway").findByText("68°")).toBeInTheDocument();
    expect(sent.filter((each) => each.path.startsWith("/home/weather")).map((each) => each.path)).toEqual(["/home/weather?place=7", "/home/weather?place=8"]);

    // What it's read in is the same in both.
    fireEvent.click(screen.getByRole("button", { name: "Choose a place for Weather, Tokyo" }));
    expect(within(screen.getByRole("dialog")).getByLabelText("City or town")).toHaveAttribute("placeholder", "Tokyo");
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "°C" }));
    expect(await widgets().findByText("5°")).toBeInTheDocument();
    expect(widgets().getByText("20°")).toBeInTheDocument();
  });

  it("stops showing an earlier forecast and empty widgets after a failed refresh", async () => {
    home.widgets = [...usual((kind) => kind !== "weather"), { kind: "weather", size: "medium", place: MAINE }];
    await open();
    expect(await widgets().findByText("68°")).toBeInTheDocument();
    expect(await widgets().findByText("No new mail")).toBeInTheDocument();
    expect(await widgets().findByText("No new messages")).toBeInTheDocument();
    expect(await widgets().findByText("Nothing on today")).toBeInTheDocument();
    refuse = (_, path) => path.startsWith("/home/weather") || path === "/chat" || path.startsWith("/mail/conversations?") || path.startsWith("/calendar/events?")
      ? json({ detail: "Unavailable" }, 503) : null;
    fireEvent(document, new Event("visibilitychange"));
    await waitFor(() => expect(widgets().getAllByText("Couldn’t be read just now.")).toHaveLength(4));
    expect(widgets().queryByText("68°")).toBeNull();
    expect(widgets().queryByText("No new mail")).toBeNull();
    expect(widgets().queryByText("No new messages")).toBeNull();
    expect(widgets().queryByText("Nothing on today")).toBeNull();

    refuse = null;
    fireEvent(document, new Event("visibilitychange"));
    expect(await widgets().findByText("68°")).toBeInTheDocument();
    expect(await widgets().findByText("No new mail")).toBeInTheDocument();
    expect(await widgets().findByText("No new messages")).toBeInTheDocument();
    expect(await widgets().findByText("Nothing on today")).toBeInTheDocument();
  });

  it("waits for what it's read in to be kept before that's changed again", async () => {
    home.widgets = [{ kind: "weather", size: "medium", place: MAINE }];
    await edit();
    const choosing = () => {
      fireEvent.click(widgets().getByRole("button", { name: "Choose a place for Weather, Portland" }));
      return within(screen.getByRole("dialog"));
    };
    const sheet = choosing();
    let answer!: () => void;
    refuse = (method, path) => method === "PUT" && path === "/home/weather"
      ? new Promise((resolve) => (answer = () => { home.weather.fahrenheit = false; resolve(json(home)); })) : null;
    fireEvent.click(sheet.getByRole("button", { name: "°C" }));
    await waitFor(() => expect(answer).toBeDefined());
    expect(sheet.getByRole("button", { name: "°F" })).toBeDisabled();
    fireEvent.click(sheet.getByRole("button", { name: "Close" }));
    const reopened = choosing();
    expect(reopened.getByRole("button", { name: "°F" })).toBeDisabled();
    await act(async () => answer());
    await waitFor(() => expect(reopened.getByRole("button", { name: "°F" })).toBeEnabled());
    expect(await widgets().findByText("20°")).toBeInTheDocument();
  });

  it("is said in words, by day and by night", () => {
    const words = (symbol: string | null) => weatherLook(symbol).words;
    expect(words("clearsky_day")).toBe("Sunny");
    expect(words("clearsky_night")).toBe("Clear");
    expect(words("lightrainshowers_day")).toBe("Light rain showers");
    expect(words("heavysnow")).toBe("Heavy snow");
    expect(words("lightssleetshowersandthunder_day")).toBe("Thunderstorms");
    expect(words("sleet")).toBe("Sleet");
    expect(words("something new")).toBe("");
    expect(words(null)).toBe("");
  });

  it("is in Fahrenheit where that's usual, until somebody says", () => {
    expect(inFahrenheit(null, "en-US")).toBe(true);
    expect(inFahrenheit(null, "en-GB")).toBe(false);
    expect(inFahrenheit(null, "en")).toBe(true);
    expect(inFahrenheit(false, "en-US")).toBe(false);
  });
});

describe("Ask Linc", () => {
  const on = (kind: string, size = "large", linc = "p1") => ({ kind, size, linc });

  it("isn't there until it's added, and has nothing to show until it's connected", async () => {
    await edit();
    expect(widgets().queryByText("Ask Linc")).toBeNull();
    group("Ask Linc");
    fireEvent.click(screen.getByRole("button", { name: "Add Overview" }));
    await waitFor(() => expect(kept()?.at(-1)).toBe("linc large"));
    // While editing, a click anywhere on it asks for the key.
    fireEvent.click(screen.getByRole("button", { name: "Move Ask Linc" }));
    const sheet = within(screen.getByRole("dialog", { name: "Connect Ask Linc" }));
    expect(sheet.getByLabelText("API key")).toHaveFocus();
    expect(sheet.getByLabelText("API key")).toHaveAttribute("type", "password");
    expect(sheet.getByRole("link", { name: "Get one from Ask Linc" })).toHaveAttribute("href", "https://asklinc.com/profile");
    expect(sheet.queryByRole("button", { name: "Disconnect" })).toBeNull();

    // One that's refused is still there to put right.
    fireEvent.change(sheet.getByLabelText("API key"), { target: { value: "linc_bad" } });
    fireEvent.click(sheet.getByRole("button", { name: "Connect" }));
    expect(await sheet.findByText("Ask Linc didn’t accept that key.")).toBeInTheDocument();
    expect(sheet.getByLabelText("API key")).toHaveValue("linc_bad");
    fireEvent.change(sheet.getByLabelText("API key"), { target: { value: " linc_good " } });
    fireEvent.click(sheet.getByRole("button", { name: "Connect" }));
    expect(await widgets().findByText("$412,860")).toBeInTheDocument();
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(sent.filter((each) => each.path === "/home/linc" && each.method === "POST").at(-1)).toMatchObject({ body: { key: "linc_good", name: "" }, as: "u" });
    await waitFor(() => expect(kept()?.at(-1)).toBe("linc large n1"));

    fireEvent.click(screen.getByRole("button", { name: "Ask Linc account for Ask Linc" }));
    const only = within(screen.getByRole("dialog", { name: "Ask Linc" }));
    fireEvent.click(only.getByRole("button", { name: "Change Ask Linc" }));
    fireEvent.click(only.getByRole("button", { name: "Disconnect" }));
    expect(await widgets().findByRole("button", { name: "Connect", hidden: true })).toBeInTheDocument();
    expect(widgets().queryByText("$412,860")).toBeNull();
  });

  it("says whose each is, and connects all of them from the side", async () => {
    home.widgets = [on("linc", "large", ""), on("linc-accounts", "medium", "")].map((each) => ({ ...each, linc: null }));
    await edit();
    expect(widgets().getByRole("heading", { name: "Ask Linc", hidden: true })).toBeInTheDocument();
    expect(widgets().getByRole("heading", { name: "Accounts Ask Linc", hidden: true })).toBeInTheDocument();
    group("Ask Linc");
    fireEvent.click(side().getByRole("button", { name: "Connect Ask Linc" }));
    const sheet = within(screen.getByRole("dialog", { name: "Connect Ask Linc" }));
    fireEvent.change(sheet.getByLabelText("API key"), { target: { value: "linc_good" } });
    fireEvent.click(sheet.getByRole("button", { name: "Connect" }));
    await waitFor(() => expect(kept()).toEqual(["linc large n1", "linc-accounts medium n1"]));
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(side().queryByRole("button", { name: "Connect Ask Linc" })).toBeNull();
    expect(side().getByRole("button", { name: "Ask Linc" })).toHaveFocus();
  });

  it("changes nothing on Home by connecting from the side when there's none of them there", async () => {
    await edit();
    group("Ask Linc");
    fireEvent.click(side().getByRole("button", { name: "Connect Ask Linc" }));
    const sheet = within(screen.getByRole("dialog"));
    fireEvent.change(sheet.getByLabelText("API key"), { target: { value: "linc_good" } });
    fireEvent.click(sheet.getByRole("button", { name: "Connect" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(sent.filter((each) => each.path === "/home" && each.method === "PUT")).toEqual([]);
    // And one that's added has it.
    fireEvent.click(side().getByRole("button", { name: "Add Net worth" }));
    await waitFor(() => expect(kept()?.at(-1)).toBe("linc-net-worth medium n1"));
  });

  it("keeps the key it's trying in front of them until Ask Linc has answered", async () => {
    home.widgets = [on("linc-net-worth", "small")];
    await open();
    fireEvent.click(await widgets().findByRole("button", { name: "Connect" }));
    const dialog = screen.getByRole<HTMLDialogElement>("dialog", { name: "Connect Ask Linc" });
    const sheet = within(dialog);
    let answer = (_: Response) => {};
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) =>
      String(input) === "/api/home/linc" && init?.method === "POST" ? new Promise<Response>((resolve) => { answer = resolve; }) : serve(input, init));
    fireEvent.change(sheet.getByLabelText("API key"), { target: { value: "linc_once" } });
    fireEvent.click(sheet.getByRole("button", { name: "Connect" }));

    expect(sheet.getByRole("button", { name: "Connecting…" })).toBeDisabled();
    expect(sheet.getByRole("button", { name: "Cancel" })).toBeDisabled();
    expect(sheet.getByRole("button", { name: "Close" })).toBeDisabled();
    expect(sheet.getByLabelText("API key")).toHaveAttribute("readonly");
    // Escape asks, and in Chrome a second one doesn't.
    expect(fireEvent(dialog, new Event("cancel", { cancelable: true }))).toBe(false);
    dialog.close();
    fireEvent(dialog, new Event("close"));
    expect(screen.getByRole("dialog", { name: "Connect Ask Linc" })).toBe(dialog);
    expect(dialog.open).toBe(true);

    await act(async () => answer(json({ detail: "Ask Linc can’t be reached right now." }, 409)));
    expect(await sheet.findByText("Ask Linc can’t be reached right now.")).toBeInTheDocument();
    expect(sheet.getByLabelText("API key")).toHaveValue("linc_once");
    fireEvent.click(sheet.getByRole("button", { name: "Cancel" }));
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("reuses the creation id when the connection response goes missing", async () => {
    home.widgets = [on("linc-net-worth", "small")];
    await open();
    fireEvent.click(await widgets().findByRole("button", { name: "Connect" }));
    const sheet = within(screen.getByRole("dialog"));
    let requestId: string | undefined;
    vi.stubGlobal("fetch", async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === "/api/home/linc" && init?.method === "POST") {
        const { connectionId } = JSON.parse(init.body as string);
        if (!requestId) {
          requestId = connectionId;
          await serve(input, init);
          throw new Error("Response lost");
        }
        expect(connectionId).toBe(requestId);
        return json({ added: home.linc.connections[0].id, connections: home.linc.connections });
      }
      return serve(input, init);
    });
    fireEvent.change(sheet.getByLabelText("API key"), { target: { value: "linc_good" } });
    fireEvent.click(sheet.getByRole("button", { name: "Connect" }));
    expect(await sheet.findByText("Response lost")).toBeInTheDocument();
    expect(requestId).toMatch(/^[a-f0-9]{32}$/);
    fireEvent.click(sheet.getByRole("button", { name: "Connect" }));
    await waitFor(() => expect(kept()).toEqual(["linc-net-worth small n1"]));
    expect(home.linc.connections).toHaveLength(1);
  });

  it("can be for one of several, each with its own name and key", async () => {
    home.linc.connections = [PERSONAL];
    home.widgets = [on("linc-net-worth", "medium")];
    others.n2 = { ...WORTH, netWorth: 90210 };
    await edit();
    // Another one's for the first until it's said which, and there's nothing to tell apart yet.
    group("Ask Linc");
    fireEvent.click(screen.getByRole("button", { name: "Add Net worth" }));
    await waitFor(() => expect(widgets().getAllByText("$412,860")).toHaveLength(2));
    expect(widgets().queryByText("Personal")).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: "Ask Linc account for Net worth 2" }));
    const sheet = within(screen.getByRole("dialog"));
    expect(sheet.getByRole("button", { name: "Personal" })).toHaveAttribute("aria-pressed", "true");
    fireEvent.click(sheet.getByRole("button", { name: "Connect another" }));
    expect(sheet.getByLabelText("Name")).toHaveFocus();
    fireEvent.change(sheet.getByLabelText("Name"), { target: { value: "Business " } });
    fireEvent.change(sheet.getByLabelText("API key"), { target: { value: "linc_good2" } });
    fireEvent.click(sheet.getByRole("button", { name: "Connect" }));
    expect(await widgets().findByText("$90,210")).toBeInTheDocument();
    expect(widgets().getByText("$412,860")).toBeInTheDocument();
    expect(widgets().getByRole("heading", { name: "Net worth Ask Linc · Personal", hidden: true })).toBeInTheDocument();
    expect(widgets().getByRole("heading", { name: "Net worth Ask Linc · Business", hidden: true })).toBeInTheDocument();
    await waitFor(() => expect(kept()).toEqual(["linc-net-worth medium p1", "linc-net-worth medium n2"]));

    // And back to the first.
    fireEvent.click(screen.getByRole("button", { name: "Ask Linc account for Net worth, Business" }));
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Personal" }));
    expect(screen.queryByRole("dialog")).toBeNull();
    await waitFor(() => expect(kept()).toEqual(["linc-net-worth medium p1", "linc-net-worth medium p1"]));
    await waitFor(() => expect(widgets().getAllByText("$412,860")).toHaveLength(2));
  });

  it("leaves the others as they were when one's disconnected or renamed", async () => {
    home.linc.connections = [PERSONAL, BUSINESS];
    home.widgets = [on("linc-net-worth", "medium"), on("linc-accounts", "large", "b2"), on("linc-net-worth", "small", "b2")];
    await edit();
    await waitFor(() => expect(widgets().getAllByText("$412,860")).toHaveLength(2));
    fireEvent.click(screen.getByRole("button", { name: "Ask Linc account for Accounts, Business" }));
    const sheet = within(screen.getByRole("dialog"));
    fireEvent.click(sheet.getByRole("button", { name: "Change Business" }));
    expect(sheet.getByRole("button", { name: "Save" })).toBeDisabled();
    fireEvent.change(sheet.getByLabelText("Name"), { target: { value: "Shop" } });
    fireEvent.click(sheet.getByRole("button", { name: "Save" }));
    expect(await widgets().findAllByText("Shop")).toHaveLength(2);
    expect(sent.filter((each) => each.method === "PUT" && each.path === "/home/linc/b2").at(-1)).toMatchObject({ body: { key: "", name: "Shop" } });

    fireEvent.click(await sheet.findByRole("button", { name: "Change Shop" }));
    fireEvent.click(sheet.getByRole("button", { name: "Disconnect" }));
    // Not the other's money in its place.
    await waitFor(() => expect(widgets().getAllByRole("button", { name: "Connect", hidden: true })).toHaveLength(2));
    expect(widgets().getAllByText("$412,860")).toHaveLength(1);
    // Connecting another is enough for both of those with nothing to show.
    fireEvent.click(sheet.getByRole("button", { name: "Connect another" }));
    fireEvent.change(sheet.getByLabelText("API key"), { target: { value: "linc_good" } });
    fireEvent.click(sheet.getByRole("button", { name: "Connect" }));
    await waitFor(() => expect(kept()).toEqual(["linc-net-worth medium p1", "linc-accounts large n2", "linc-net-worth small n2"]));
  });

  it("labels refreshed money with its own account even while the chooser is refreshing", async () => {
    home.linc.connections = [PERSONAL, BUSINESS];
    home.widgets = [on("linc-net-worth", "medium")];
    await open();
    await widgets().findByRole("heading", { name: "Net worth Ask Linc · Personal" });
    expect(await card("Net worth Ask Linc · Personal").findByText("$412,860")).toBeInTheDocument();
    // Another tab changed both the name and the key. Let its financial data arrive before the list of accounts.
    home.linc.connections = [{ ...PERSONAL, name: "Savings" }, BUSINESS];
    others.p1 = { ...WORTH, netWorth: 90210 };
    let reply: ((response: Response) => void) | undefined;
    refuse = (method, path) => method === "GET" && path === "/home"
      ? new Promise<Response>((resolve) => { reply = resolve; }) : null;
    fireEvent(document, new Event("visibilitychange"));
    expect(await widgets().findByRole("heading", { name: "Net worth Ask Linc · Savings" })).toBeInTheDocument();
    expect(card("Net worth Ask Linc · Savings").getByText("$90,210")).toBeInTheDocument();
    expect(widgets().queryByRole("heading", { name: "Net worth Ask Linc · Personal" })).toBeNull();
    await act(async () => reply!(json(home)));
    fireEvent.click(screen.getByRole("button", { name: "Edit" }));
    fireEvent.click(screen.getByRole("button", { name: "Ask Linc account for Net worth, Savings" }));
    expect(within(screen.getByRole("dialog")).getByRole("button", { name: "Savings" })).toBeInTheDocument();
  });

  it("does not revert a newer name when replacing only a key", async () => {
    home.linc.connections = [PERSONAL, BUSINESS];
    home.widgets = [on("linc-net-worth", "medium")];
    await edit();
    fireEvent.click(screen.getByRole("button", { name: "Ask Linc account for Net worth, Personal" }));
    const sheet = within(screen.getByRole("dialog"));
    fireEvent.click(sheet.getByRole("button", { name: "Change Personal" }));
    // Another tab renamed this connection after the edit form was opened.
    home.linc.connections = [{ ...PERSONAL, name: "Savings" }, BUSINESS];
    fireEvent.change(sheet.getByLabelText("New API key"), { target: { value: "linc_good" } });
    fireEvent.click(sheet.getByRole("button", { name: "Save" }));
    await sheet.findByRole("button", { name: "Change Savings" });
    expect(sent.find((each) => each.method === "PUT" && each.path === "/home/linc/p1")).toMatchObject({ body: { key: "linc_good", name: "" } });
    expect(home.linc.connections[0].name).toBe("Savings");
  });

  it("has net worth, how far it's come and what it's made of", async () => {
    home.linc.connections = [PERSONAL];
    home.widgets = [on("linc"), on("linc-net-worth", "small")];
    await open();
    expect(await widgets().findAllByText("Up $6,240 in 30 days")).toHaveLength(2);
    expect(widgets().getAllByRole("img", { name: "Net worth over 30 days" })).toHaveLength(1);
    const rows = widgets().getAllByRole("term").map((term) => `${term.textContent} ${term.nextElementSibling?.textContent}`);
    expect(rows).toEqual(["Cash $38,420", "Investments $391,650", "Debt $17,210"]);
  });

  it("lists accounts, the most first, and what's come in and gone out", async () => {
    home.linc.connections = [PERSONAL];
    home.widgets = [on("linc-accounts"), on("linc-transactions")];
    await open();
    const accounts = card("Accounts Ask Linc");
    expect(await accounts.findByText("2 more")).toBeInTheDocument();
    expect(accounts.getAllByRole("listitem").map((row) => row.textContent)).toEqual([
      "BrokerageInvestments$148,900", "401(k)Investments$146,400", "Roth IRAInvestments$96,350", "SavingsCash · As of Dec 10$30,000", "Car loanDebt$14,900",
    ]);
    const transactions = card("Transactions Ask Linc");
    await transactions.findByText("Paycheck");
    expect(transactions.getAllByRole("listitem").map((row) => row.textContent)).toEqual([
      "Green Hill MarketYesterday · Groceries−$84.12", "PaycheckDec 11 · Income+$3,120.00", "TransactionDec 10—",
    ]);
  });

  it("counts accounts omitted by the server's list limit", async () => {
    home.linc.connections = [PERSONAL];
    home.widgets = [on("linc-accounts")];
    linc = { state: "ready", said: { ...WORTH, accountCount: 201 } };
    await open();
    expect(await card("Accounts Ask Linc").findByText("196 more")).toBeInTheDocument();
  });

  it("labels cached financial data in all widgets when refreshing failed", async () => {
    home.linc.connections = [PERSONAL];
    home.widgets = [on("linc-net-worth", "medium"), on("linc-accounts"), on("linc-transactions")];
    const cachedAt = "2026-12-14T17:00:00Z";
    linc = { state: "ready", said: WORTH, cachedAt };
    refuse = (_, path) => path === "/home/linc/p1/transactions"
      ? json({ state: "ready", cachedAt, said: { old: null, missing: false, transactions: BOUGHT } }) : null;
    await open();
    expect(await widgets().findAllByText(/^Not refreshed since \d/)).toHaveLength(3);
    expect(widgets().queryByText("Up $6,240 in 30 days")).toBeNull();
  });

  it("gives a line about a list the room of one of its rows", async () => {
    home.linc.connections = [PERSONAL];
    home.widgets = [on("linc-accounts", "medium"), on("linc-transactions", "medium")];
    linc = { state: "ready", said: { ...WORTH, old: "2026-12-09T20:00:00Z" } };
    let said: object = { state: "ready", said: { old: "2026-12-09T20:00:00Z", missing: false, transactions: BOUGHT } };
    refuse = (_, path) => path === "/home/linc/p1/transactions" ? json(said) : null;
    await open();
    // Only old, which fits beside the heading, or on the row it's about.
    expect(await card("Transactions Ask Linc").findByText("As of Dec 9")).toHaveClass("home-more");
    expect(card("Transactions Ask Linc").getAllByRole("listitem")).toHaveLength(2);
    expect(card("Accounts Ask Linc").getAllByRole("listitem")).toHaveLength(2);
    expect(card("Accounts Ask Linc").queryByText("As of Dec 9")).toBeNull();
    cleanup();

    const cachedAt = "2026-12-14T17:00:00Z";
    linc = { ...linc, state: "ready", cachedAt };
    said = { ...said, cachedAt };
    await open();
    expect(await card("Transactions Ask Linc").findByText("Not refreshed since 9:00 AM · As of Dec 9")).toHaveClass("linc-list-status");
    expect(card("Transactions Ask Linc").getAllByRole("listitem")).toHaveLength(1);
    expect(card("Accounts Ask Linc").getAllByRole("listitem")).toHaveLength(1);
    expect(card("Accounts Ask Linc").getByText("6 more")).toBeInTheDocument();
  });

  it("reports missing balances and transactions without claiming the lists are empty", async () => {
    home.linc.connections = [PERSONAL];
    home.widgets = [on("linc-net-worth", "medium"), on("linc-accounts"), on("linc-transactions")];
    linc = { state: "ready", said: { ...WORTH, netWorth: null, accounts: [], missing: true } };
    refuse = (_, path) => path === "/home/linc/p1/transactions"
      ? json({ state: "ready", said: { old: null, missing: true, transactions: [] } }) : null;
    await open();
    expect(await card("Accounts Ask Linc").findByText("Couldn’t be read just now.")).toBeInTheDocument();
    expect(await card("Transactions Ask Linc").findByText("Couldn’t be read just now.")).toBeInTheDocument();
    expect(await card("Net worth Ask Linc").findByText("May be missing accounts")).toBeInTheDocument();
    expect(widgets().queryByText("No accounts in Ask Linc yet")).toBeNull();
    expect(widgets().queryByText("No transactions in Ask Linc yet")).toBeNull();
  });

  it("covers every amount at once, and keeps them covered", async () => {
    home.linc.connections = [PERSONAL];
    home.widgets = [on("linc"), on("linc-accounts"), on("linc-transactions")];
    await open();
    await widgets().findByText("Paycheck");
    expect(await widgets().findByText("$412,860")).toBeInTheDocument();
    fireEvent.click(widgets().getAllByRole("button", { name: "Hide amounts" })[0]);
    const grid = screen.getByRole("list", { name: "Widgets on Home" });
    expect(within(grid).getAllByText("$••••••").length).toBeGreaterThan(10);
    expect(grid.textContent).not.toMatch(/\$\d|[−+]\$|Up/);
    expect(window.localStorage.getItem("uncloud.linc.covered.u")).toBe("yes");
    fireEvent.click(widgets().getAllByRole("button", { name: "Hide amounts", pressed: true })[1]);
    expect(widgets().getByText("$412,860")).toBeInTheDocument();
  });

  it.each([
    [{ leavesOut: ["debt"], debt: null }, "Leaves out debt"],
    [{ leavesOut: ["cash", "debt"] }, "Leaves out cash and debt"],
    [{ old: "2026-12-09T20:00:00Z", reconnect: true }, "As of Dec 9 · Reconnect a bank"],
    [{ missing: true, old: "2025-12-09T20:00:00Z" }, "May be missing accounts · As of Dec 9, 2025"],
    [{ change: { amount: -1200.4, days: 1 } }, "Down $1,200 since yesterday"],
    [{ change: { amount: 0.2, days: 12 } }, "No change in 12 days"],
  ])("says what net worth has to be read with: %o", async (more, words) => {
    home.linc.connections = [PERSONAL];
    linc = { state: "ready", said: { ...WORTH, ...more } };
    home.widgets = [on("linc-net-worth", "medium")];
    await open();
    expect(await widgets().findByText(words)).toBeInTheDocument();
  });

  it("says why there's nothing to show", async () => {
    home.linc.connections = [PERSONAL];
    linc = { state: "empty", said: null };
    home.widgets = [on("linc-net-worth", "medium")];
    await open();
    expect(await widgets().findByText("No accounts in Ask Linc yet")).toBeInTheDocument();
    linc = { state: "refused", said: null };
    fireEvent(document, new Event("visibilitychange"));
    expect(await widgets().findByText("Ask Linc didn’t accept the key.")).toBeInTheDocument();
    // Straight to the one it's for.
    fireEvent.click(widgets().getByRole("button", { name: "Connect again" }));
    const sheet = within(screen.getByRole("dialog", { name: "Personal" }));
    expect(sheet.getByLabelText("New API key")).toHaveFocus();
    fireEvent.click(sheet.getByRole("button", { name: "Cancel" }));
    expect(screen.queryByRole("dialog")).toBeNull();
    refuse = (_, path) => path === "/home/linc/p1" ? json({ detail: "Ask Linc can’t be reached right now." }, 409) : null;
    fireEvent(document, new Event("visibilitychange"));
    expect(await widgets().findByText("Couldn’t be read just now.")).toBeInTheDocument();
  });

  it("says amounts in their own currency, or without one that isn't known", () => {
    expect(money(1234.5, "EUR", { cents: true })).toBe("€1,234.50");
    expect(money(-20, "USD", { cents: true, signed: true })).toBe("−$20.00");
    expect(money(-0.2, "USD")).toBe("$0");
    expect(money(30000, null)).toBe("30,000");
    expect(money(5, "nonsense")).toBe("5 nonsense");
    expect(money(123456, null, { covered: true })).toBe("••••••");
  });
});

describe("the clocks", () => {
  it("can each be for a city, with its name and the day there when it's another", async () => {
    vi.setSystemTime(new Date("2026-12-14T18:12:00Z"));
    home.widgets = [{ kind: "clock", size: "small" }, { kind: "clock", size: "small", place: TOKYO }, { kind: "digital", size: "small", place: MAINE }];
    await edit();
    const shown = (name: string) => screen.getByRole("button", { name }).closest("li")!;
    const face = (name: string) => within(shown(name)).getByRole("img", { hidden: true }).getAttribute("aria-label");
    expect(face("Move Clock")).toBe("10:12 AM");
    expect(face("Move Clock, Tokyo")).toBe("3:12 AM");
    expect(shown("Move Clock, Tokyo")).toHaveTextContent("TokyoTomorrow");
    expect(shown("Move Digital clock, Portland")).toHaveTextContent("1:12 PMPortland");
    expect(shown("Move Digital clock, Portland")).not.toHaveTextContent("Tomorrow");

    fireEvent.click(screen.getByRole("button", { name: "Choose a place for Clock" }));
    const sheet = within(screen.getByRole("dialog", { name: "Clock" }));
    expect(sheet.queryByRole("group", { name: "Temperature" })).toBeNull();
    expect(sheet.queryByRole("button", { name: "Use my own time" })).toBeNull();
    fireEvent.change(sheet.getByLabelText("City or town"), { target: { value: "Port" } });
    fireEvent.click(await sheet.findByRole("button", { name: /Portland/ }));
    await waitFor(() => expect(kept()![0]).toBe("clock small Portland"));

    fireEvent.click(screen.getByRole("button", { name: "Choose a place for Clock, Tokyo" }));
    fireEvent.click(screen.getByRole("button", { name: "Use my own time" }));
    await waitFor(() => expect(kept()).toEqual(["clock small Portland", "clock small", "digital small Portland"]));
    // Being for a place doesn't ask for its weather.
    expect(sent.some((each) => each.path.startsWith("/home/weather"))).toBe(false);
  });

  it("keep each zone's own time, and say when it isn't known", () => {
    const at = (zone: string, now: string) => {
      const there = timeIn(zone, new Date(now));
      return there && [there.time.getHours(), there.time.getMinutes(), there.day];
    };
    expect(at("Asia/Kolkata", "2026-12-14T18:12:00Z")).toEqual([23, 42, null]);
    expect(at("Europe/London", "2026-12-15T07:30:00Z")).toEqual([7, 30, "Tomorrow"]);
    expect(at("Pacific/Honolulu", "2026-12-15T09:30:00Z")).toEqual([23, 30, "Yesterday"]);
    expect(at("Asia/Tokyo", "2026-12-14T15:00:00Z")).toEqual([0, 0, "Tomorrow"]);
    // The hour that isn't there when the clocks go forward here is there elsewhere.
    expect(at("America/New_York", "2026-03-08T07:30:00Z")).toEqual([3, 30, "Tomorrow"]);
    expect(at("Europe/London", "2026-03-08T02:30:00Z")).toEqual([2, 30, "Tomorrow"]);
    expect(at("Nowhere/Yet", "2026-12-14T18:12:00Z")).toBeNull();
  });
});

describe("editing", () => {
  it("adds, sizes and takes off, and keeps each as it's done", async () => {
    home.widgets = [{ kind: "date", size: "small" }, { kind: "todos", size: "medium" }];
    await edit();
    group("Uncloud");
    fireEvent.click(screen.getByRole("button", { name: "Add New mail" }));
    await waitFor(() => expect(kept()).toEqual(["date small", "todos medium", "mail medium"]));
    expect(screen.getByRole("button", { name: "Move New mail" })).toHaveFocus();
    // There can be another.
    expect(screen.getByRole("button", { name: "Add New mail" })).toBeInTheDocument();

    fireEvent.click(within(screen.getByRole("group", { name: "Size of New mail" })).getByRole("button", { name: "Large" }));
    await waitFor(() => expect(kept()!.at(-1)).toBe("mail large"));
    // It comes in no other size.
    expect(screen.queryByRole("group", { name: "Size of Date" })).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: "Remove Date" }));
    await waitFor(() => expect(kept()).toEqual(["todos medium", "mail large"]));
    expect(screen.getByRole("button", { name: "Add Date" })).toHaveFocus();

    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    expect(screen.queryByRole("button", { name: "Remove New mail" })).toBeNull();
    expect(screen.queryByRole("complementary", { name: "Widgets to add" })).toBeNull();
  });

  it("opens and closes each group at the side by itself, and the one a widget goes back to", async () => {
    home.widgets = [{ kind: "date", size: "small" }, { kind: "mail", size: "medium" }];
    await edit();
    expect(side().getByRole("button", { name: "Time and weather" })).toHaveAttribute("aria-expanded", "true");
    expect(side().getByRole("button", { name: "Uncloud" })).toHaveAttribute("aria-expanded", "false");
    group("OpenClaw");
    expect(side().getByRole("button", { name: "Add Chat" })).toBeInTheDocument();
    expect(side().getByRole("button", { name: "Add Date" })).toBeInTheDocument();
    group("Time and weather");
    expect(side().queryByRole("button", { name: "Add Date" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Remove New mail" }));
    expect(side().getByRole("button", { name: "Add New mail" })).toHaveFocus();
  });

  it("has as many of one as somebody likes, each moved, sized and taken off by itself", async () => {
    home.widgets = [{ kind: "todos", size: "medium" }];
    await edit();
    group("Uncloud");
    fireEvent.click(screen.getByRole("button", { name: "Add To-dos today" }));
    fireEvent.click(screen.getByRole("button", { name: "Add Date" }));
    await waitFor(() => expect(kept()).toEqual(["todos medium", "todos medium", "date small"]));
    fireEvent.click(within(screen.getByRole("group", { name: "Size of To-dos today 2" })).getByRole("button", { name: "Large" }));
    await waitFor(() => expect(kept()).toEqual(["todos medium", "todos large", "date small"]));
    fireEvent.keyDown(screen.getByRole("button", { name: "Move To-dos today 2" }), { key: "ArrowRight" });
    await waitFor(() => expect(kept()).toEqual(["todos medium", "date small", "todos large"]));
    expect(screen.getByText("To-dos today 2, 3 of 3")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Remove To-dos today" }));
    await waitFor(() => expect(kept()).toEqual(["date small", "todos large"]));
  });

  it("stops at as many as the host keeps, until one's taken off", async () => {
    home.widgets = Array.from({ length: 60 }, () => ({ kind: "date", size: "small" }));
    await edit();
    expect(screen.getByText("Home is full")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Add Date" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Remove Date 7" }));
    expect(screen.queryByText("Home is full")).toBeNull();
    expect(screen.getByRole("button", { name: "Add Date" })).toHaveFocus();
    await waitFor(() => expect(kept()).toHaveLength(59));
  });

  it("can take everything off", async () => {
    home.widgets = [{ kind: "date", size: "small" }];
    await edit();
    fireEvent.click(screen.getByRole("button", { name: "Remove Date" }));
    await waitFor(() => expect(home.widgets).toEqual([]));
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    expect(screen.getByText("Nothing here yet")).toBeInTheDocument();
  });

  it("moves with the keyboard, and says where to", async () => {
    home.widgets = [{ kind: "date", size: "small" }, { kind: "clock", size: "small" }, { kind: "todos", size: "medium" }];
    await edit();
    fireEvent.keyDown(screen.getByRole("button", { name: "Move Date" }), { key: "ArrowRight" });
    await waitFor(() => expect(kept()).toEqual(["clock small", "date small", "todos medium"]));
    expect(screen.getByText("Date, 2 of 3")).toBeInTheDocument();
    fireEvent.keyDown(screen.getByRole("button", { name: "Move Clock" }), { key: "ArrowLeft" });
    expect(kept()).toEqual(["clock small", "date small", "todos medium"]);
  });

  it("keeps widgets somebody can't use just now where they'll find them again", async () => {
    on = { ...on, mail: false };
    home.widgets = [{ kind: "mail", size: "large" }, { kind: "date", size: "small" }, { kind: "from-later", size: "small" }];
    await edit();
    fireEvent.click(screen.getByRole("button", { name: "Add Clock" }));
    await waitFor(() => expect(kept()).toEqual(["date small", "clock small", "mail large", "from-later small"]));
  });

  it("says so when it couldn't be kept, and tries again", async () => {
    home.widgets = [{ kind: "date", size: "small" }];
    await edit();
    refuse = (method, path) => (method === "PUT" && path === "/home" ? json({ detail: "No." }, 503) : null);
    fireEvent.click(screen.getByRole("button", { name: "Add Clock" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Your changes to Home couldn’t be saved.");
    expect(await unsavedWork.finish()).toBe(false);
    expect(unsavedWork.onlyHere()).toBe(true);

    // It stays unsaved, with the proposed arrangement, even while another page is open.
    fireEvent.click(screen.getByRole("button", { name: "My files" }));
    await waitFor(() => expect(screen.queryByRole("list", { name: "Widgets on Home" })).toBeNull());
    fireEvent.click(screen.getByRole("button", { name: "Home" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Your changes to Home couldn’t be saved.");
    fireEvent.click(screen.getByRole("button", { name: "Edit" }));
    expect(screen.getByRole("button", { name: "Move Clock" })).toBeInTheDocument();
    refuse = null;
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    await waitFor(() => expect(kept()).toEqual(["date small", "clock small"]));
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("keeps a pending arrangement when Home is reopened before the save finishes", async () => {
    home.widgets = [{ kind: "date", size: "small" }];
    await edit();
    let answer: (() => void) | undefined;
    refuse = (method, path) => {
      if (method !== "PUT" || path !== "/home" || answer) return null;
      const widgets = arranged(sent.at(-1)!.body);
      return new Promise((resolve) => (answer = () => { home.widgets = widgets; resolve(json(home)); }));
    };
    fireEvent.click(screen.getByRole("button", { name: "Add Clock" }));
    await waitFor(() => expect(answer).toBeDefined());
    expect(kept()).toEqual(["date small"]);
    fireEvent.click(screen.getByRole("button", { name: "My files" }));
    await waitFor(() => expect(screen.queryByRole("list", { name: "Widgets on Home" })).toBeNull());
    fireEvent.click(screen.getByRole("button", { name: "Home" }));
    fireEvent.click(await screen.findByRole("button", { name: "Edit" }));
    expect(screen.getByRole("button", { name: "Move Clock" })).toBeInTheDocument();
    group("Uncloud");
    fireEvent.click(screen.getByRole("button", { name: "Add New mail" }));
    await act(async () => answer!());
    await waitFor(() => expect(kept()).toEqual(["date small", "clock small", "mail medium"]));
    expect(await unsavedWork.finish()).toBe(true);
  });

  it("retains the newest queued change if the save ahead of it fails", async () => {
    home.widgets = [{ kind: "date", size: "small" }];
    await edit();
    let fail!: () => void;
    refuse = (method, path) => method === "PUT" && path === "/home"
      ? new Promise((resolve) => (fail = () => resolve(json({ detail: "Unavailable" }, 503)))) : null;
    fireEvent.click(screen.getByRole("button", { name: "Add Clock" }));
    group("Uncloud");
    fireEvent.click(screen.getByRole("button", { name: "Add New mail" }));
    await waitFor(() => expect(fail).toBeDefined());
    await act(async () => fail());
    expect(await screen.findByRole("alert")).toHaveTextContent("Your changes to Home couldn’t be saved.");
    expect(await unsavedWork.finish()).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: "My files" }));
    await waitFor(() => expect(screen.queryByRole("list", { name: "Widgets on Home" })).toBeNull());
    fireEvent.click(screen.getByRole("button", { name: "Home" }));
    fireEvent.click(await screen.findByRole("button", { name: "Edit" }));
    expect(screen.getByRole("button", { name: "Move Clock" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Move New mail" })).toBeInTheDocument();
    refuse = null;
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    await waitFor(() => expect(kept()).toEqual(["date small", "clock small", "mail medium"]));
    expect(await unsavedWork.finish()).toBe(true);
  });

  it("sends changes one at a time, ending on the last", async () => {
    home.widgets = [{ kind: "date", size: "small" }, { kind: "clock", size: "small" }, { kind: "todos", size: "medium" }];
    await edit();
    let answer!: () => void;
    let waiting = 0;
    refuse = (method, path) => {
      if (method !== "PUT" || path !== "/home" || waiting++ > 0) return null;
      return new Promise((resolve) => (answer = () => resolve(json(home))));
    };
    const move = (key: string) => fireEvent.keyDown(screen.getByRole("button", { name: "Move Date" }), { key });
    move("ArrowRight");
    move("ArrowRight");
    move("ArrowLeft");
    await waitFor(() => expect(waiting).toBe(1));
    await act(async () => answer());
    await waitFor(() => expect(waiting).toBe(2));
    expect(kept()).toEqual(["clock small", "date small", "todos medium"]);
  });

  it("never sends one person's changes as the next", async () => {
    await edit();
    let answer!: () => void;
    refuse = (method, path) => {
      if (path === "/session" && method === "DELETE") return json({});
      if (path === "/session" && method === "POST") return json({ user: { ...ME, id: "v", username: "nora", displayName: "Nora" } });
      return method === "PUT" && path === "/home" && !answer ? new Promise((resolve) => (answer = () => resolve(json(home)))) : null;
    };
    const move = (key: string) => fireEvent.keyDown(screen.getByRole("button", { name: "Move Date" }), { key });
    const changes = () => sent.filter((each) => each.method === "PUT" && each.path === "/home");
    move("ArrowRight");
    move("ArrowRight");
    await waitFor(() => expect(answer).toBeDefined());
    expect(changes()[0].as).toBe("u");

    // Signing out waits for them, and says so when they can't be kept in time.
    const sure = vi.spyOn(window, "confirm").mockReturnValue(true);
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout"] });
    try {
      fireEvent.click(screen.getByRole("button", { name: /^Account:/ }));
      fireEvent.click(screen.getByRole("menuitem", { name: "Sign out" }));
      await act(async () => void (await vi.advanceTimersByTimeAsync(5000)));
    } finally {
      vi.useRealTimers();
    }
    expect(sure).toHaveBeenCalledOnce();
    fireEvent.change(await screen.findByLabelText("Username"), { target: { value: "nora" } });
    fireEvent.change(screen.getByLabelText("Password"), { target: { value: "correct horse battery" } });
    fireEvent.click(screen.getByRole("button", { name: /Sign in/ }));
    await screen.findByRole("list", { name: "Widgets on Home" });

    await act(async () => answer());
    expect(changes()).toHaveLength(1);
    // Hers are kept as usual.
    fireEvent.click(screen.getByRole("button", { name: "Edit" }));
    move("ArrowRight");
    await waitFor(() => expect(changes()).toHaveLength(2));
    expect(changes()[1].as).toBe("v");
  });

  it("has them kept before somebody signs out", async () => {
    await edit();
    let answer!: () => void;
    refuse = (method, path) => {
      if (path === "/session" && method === "DELETE") return json({});
      return method === "PUT" && path === "/home" && !answer ? new Promise((resolve) => (answer = () => resolve(json(home)))) : null;
    };
    const move = (key: string) => fireEvent.keyDown(screen.getByRole("button", { name: "Move Date" }), { key });
    move("ArrowRight");
    move("ArrowRight");
    await waitFor(() => expect(answer).toBeDefined());
    fireEvent.click(screen.getByRole("button", { name: /^Account:/ }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Sign out" }));
    await act(async () => answer());
    await screen.findByLabelText("Username");
    // Moved twice, so the second got there too.
    expect(kept()?.indexOf("date small")).toBe(2);
  });
});

describe("dragging", () => {
  // The grid is 784 across, so squares are 184 with 16 between, and the side is beside it.
  beforeEach(() => {
    vi.spyOn(HTMLElement.prototype, "clientWidth", "get").mockReturnValue(784);
    vi.spyOn(HTMLElement.prototype, "getBoundingClientRect").mockImplementation(function (this: HTMLElement) {
      const [left, width] = this.classList.contains("home-side") ? [820, 290] : [0, 784];
      return { left, top: 0, right: left + width, bottom: 700, width, height: 700, x: left, y: 0, toJSON: () => ({}) };
    });
    home.widgets = [{ kind: "date", size: "small" }, { kind: "clock", size: "small" }, { kind: "todos", size: "medium" }];
  });
  afterEach(() => void vi.restoreAllMocks());

  const at = (x: number, y: number, more: object = {}) => ({ pointerId: 1, pointerType: "mouse", button: 0, clientX: x, clientY: y, ...more });
  const drag = (name: string, ...points: [number, number][]) => {
    const [[x, y], ...rest] = points;
    fireEvent.pointerDown(screen.getByRole("button", { name }), at(x, y));
    for (const [toX, toY] of rest) fireEvent.pointerMove(window, at(toX, toY));
  };
  const drop = () => fireEvent.pointerUp(window, at(0, 0));

  it("puts one where it's let go of, with the rest making way", async () => {
    await edit();
    drag("Move Date", [90, 80], [100, 90], [290, 80]);
    const held = screen.getByRole("button", { name: "Move Date" }).closest("li")!;
    expect(held).toHaveClass("held");
    expect(held).toHaveStyle({ left: "200px", top: "0px" });
    expect(kept()).toEqual(["date small", "clock small", "todos medium"]);
    drop();
    await waitFor(() => expect(kept()).toEqual(["clock small", "date small", "todos medium"]));
    expect(held).not.toHaveClass("held");
  });

  it("doesn't have the rest change places back and forth under it", async () => {
    await edit();
    // Over the to-dos, which makes them the ones on the left, with nothing but it moving a little after that.
    drag("Move Date", [90, 80], [410, 80]);
    const places = () => ["Clock", "To-dos today"].map((name) => screen.getByRole("button", { name: `Move ${name}` }).closest("li")!.style.left);
    const made = places();
    for (const x of [412, 409, 414]) {
      fireEvent.pointerMove(window, at(x, 82));
      expect(places()).toEqual(made);
    }
    drop();
    await waitFor(() => expect(kept()).toEqual(["clock small", "todos medium", "date small"]));
  });

  it("puts everything back at Escape", async () => {
    await edit();
    drag("Move Date", [90, 80], [600, 80]);
    fireEvent.keyDown(window, { key: "Escape" });
    drop();
    expect(screen.getByRole("button", { name: "Move Date" }).closest("li")).not.toHaveClass("held");
    expect(sent.filter((each) => each.method === "PUT")).toEqual([]);
    expect(kept()).toEqual(["date small", "clock small", "todos medium"]);
  });

  it("brings one in from the side, where it's let go of", async () => {
    await edit();
    group("Uncloud");
    drag("Add New mail", [900, 100], [880, 100], [90, 80]);
    drop();
    fireEvent.click(document.body);
    await waitFor(() => expect(kept()).toEqual(["mail medium", "date small", "clock small", "todos medium"]));
  });

  it("brings in another of one that's there already", async () => {
    await edit();
    drag("Add Clock", [900, 100], [880, 100], [90, 80]);
    expect(screen.getByRole("button", { name: "Move Clock 2" }).closest("li")).toHaveClass("held");
    drop();
    await waitFor(() => expect(kept()).toEqual(["clock small", "date small", "clock small", "todos medium"]));
  });

  it("takes one off that's let go of over the side", async () => {
    await edit();
    drag("Move Clock", [290, 80], [600, 80], [900, 80]);
    expect(screen.getByRole("complementary", { name: "Widgets to add" })).toHaveClass("over");
    drop();
    await waitFor(() => expect(kept()).toEqual(["date small", "todos medium"]));
    expect(screen.getByRole("button", { name: "Add Clock" })).toBeInTheDocument();
  });

  it("isn't what a finger does to scroll, until it has rested on one", async () => {
    await edit();
    const touch = { pointerType: "touch" };
    fireEvent.pointerDown(screen.getByRole("button", { name: "Move Date" }), at(90, 80, touch));
    fireEvent.pointerMove(window, at(290, 80, touch));
    fireEvent.pointerUp(window, at(290, 80, touch));
    expect(sent.filter((each) => each.method === "PUT")).toEqual([]);

    fireEvent.pointerDown(screen.getByRole("button", { name: "Move Date" }), at(90, 80, touch));
    await act(() => new Promise((resolve) => setTimeout(resolve, 260)));
    fireEvent.pointerMove(window, at(290, 80, touch));
    fireEvent.pointerUp(window, at(290, 80, touch));
    await waitFor(() => expect(kept()).toEqual(["clock small", "date small", "todos medium"]));
  });
});
