import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import { accountTitle, CALENDAR_COLORS, calendarMark, copyWords, scheduleBetween } from "./calendarApi";
import type { CalendarAccount, CalendarEvent, CalendarEventWhole, CalendarGroup, CalendarProvider, CalendarView } from "./calendarApi";
import { addDays, daySlots, daysFrom, elsewhereWords, firstWeekday, monthPage, place, rowBars, weekOf, whenWords } from "./calendarTime";

/**
 * Calendar in the web app (docs/calendar.md, The web app): in the sidebar for whoever has it, every shown
 * calendar together by day, week, month and list, an event opened to all it is, its accounts and their
 * calendars, connecting each kind, and coming back from Google. What the server answers is stood in for;
 * what the page does with the answer is not.
 */

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

function account(id: string, address: string, fields: Partial<CalendarAccount> = {}): CalendarAccount {
  return {
    id,
    address,
    name: null,
    provider: "icloud",
    providerName: "iCloud Calendar",
    kind: "caldav",
    addedAt: "2026-12-01T00:00:00Z",
    copy: { state: "current", events: 3, problem: null, checkedAt: null },
    ...fields,
  };
}

function calendar(id: number, of: string, name: string, color: string, fields: Partial<CalendarView> = {}): CalendarView {
  return {
    id, account: of, name, shown: true, busy: true, color, owned: true, writable: true, main: false, checkedAt: null, problem: null, ...fields,
  };
}

function event(id: string, title: string, start: string, end: string, fields: Partial<CalendarEvent> = {}): CalendarEvent {
  return {
    id, calendar: 1, title, allDay: !start.includes("T"), start, end, timeZone: start.includes("T") ? "America/Los_Angeles" : null,
    location: null, busy: true, tentative: false, answer: null, repeating: false, booking: false, video: null, ...fields,
  };
}

const PROVIDERS: CalendarProvider[] = [
  { id: "google", name: "Google Calendar", kind: "google", server: null, hint: "Sign in with Google.", ready: true, apps: ["desktop", "ios"] },
  { id: "icloud", name: "iCloud Calendar", kind: "caldav", server: "caldav.icloud.com", hint: "Make one at account.apple.com, under Sign-In and Security.", ready: true, apps: null },
  { id: "fastmail", name: "Fastmail", kind: "caldav", server: "caldav.fastmail.com", hint: "Fastmail needs an app password.", ready: true, apps: null },
  { id: "zoho", name: "Zoho Calendar", kind: "caldav", server: "calendar.zoho.com", hint: "Zoho needs a password.", ready: true, apps: null },
  { id: "proton", name: "Proton Calendar", kind: "feed", server: null, hint: "Choose Share with anyone.", ready: true, apps: null },
  { id: "feed", name: "Calendar link", kind: "feed", server: null, hint: "Paste the calendar’s iCal address.", ready: true, apps: null },
  { id: "custom", name: "Other", kind: "caldav", server: null, hint: "Check the address.", ready: true, apps: null },
];

interface Sent {
  method: string;
  path: string;
  body?: unknown;
}

/** What the host has, for each test to change before or while it runs. */
let on = true;
let accounts: CalendarAccount[];
let groups: CalendarGroup[];
let events: CalendarEvent[];
let whole: CalendarEventWhole | null;
let providers: CalendarProvider[];
let weekStart: string | null;
let signedIn: string | null;
let sent: Sent[];
/** Answers for particular requests, before the usual ones. */
let instead: (method: string, path: string, body: unknown) => Response | Promise<Response> | null;
let changed: ((answer: Response) => void) | null;

async function serve(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const path = String(input).replace(/^\/api/, "");
  const method = init?.method ?? "GET";
  const body: unknown = typeof init?.body === "string" ? JSON.parse(init.body) : undefined;
  if (path.startsWith("/calendar") && !path.startsWith("/calendar/changes")) sent.push({ method, path, body });
  const other = instead(method, path, body);
  if (other) return other;
  if (path === "/session") {
    if (method === "DELETE") {
      signedIn = null;
      return json({ signedOut: true });
    }
    if (method === "POST") signedIn = (body as { username: string }).username;
    return json({
      setupNeeded: false, hostConfigured: true, calendar: on, chat: false, mail: false,
      user: signedIn && {
        id: signedIn, username: signedIn, displayName: signedIn, isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null,
      },
    });
  }
  if (path.startsWith("/library")) return json({ rootPath: "/Users/ada/Uncloud", name: "Uncloud", hostRoot: null, canPickFolder: false });
  if (path.startsWith("/storage")) return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100, usersBytes: 0 });
  if (path.startsWith("/imports/job")) return json({ job: null });
  // Nothing on Home, so all that's asked for is what Calendar asks for.
  if (path === "/home") return json({ widgets: [] });
  if (path === "/uploads") return json([]);
  if (path.startsWith("/files")) return json({ path: "", entries: [], parent: null });
  if (path === "/calendar/providers") return json(providers);
  if (path === "/calendar/accounts" && method === "GET") return json(accounts);
  if (path === "/calendar/calendars") return json(groups);
  if (path === "/calendar/settings") {
    if (method === "PUT") weekStart = (body as { weekStart: string }).weekStart;
    return json({ weekStart });
  }
  if (path.startsWith("/calendar/events?"))
    return json({ cursor: 7, events: events.filter((each) => groups.some((group) => group.calendars.some((one) => one.id === each.calendar && one.shown))), truncated: false });
  if (path.startsWith("/calendar/events/")) return whole ? json(whole) : json({ detail: "That event isn’t here any more." }, 404);
  if (path.startsWith("/calendar/changes"))
    return new Promise<Response>((resolve, reject) => {
      changed = resolve;
      init?.signal?.addEventListener("abort", () => reject(new DOMException("Aborted", "AbortError")));
    });
  const patched = /^\/calendar\/calendars\/(\d+)$/.exec(path);
  if (patched && method === "PATCH") {
    const id = Number(patched[1]);
    groups = groups.map((group) => ({
      ...group,
      calendars: group.calendars.map((each) => (each.id === id ? { ...each, ...(body as Partial<CalendarView>) } : each)),
    }));
    return json(groups.flatMap((group) => group.calendars).find((each) => each.id === id));
  }
  return json({});
}

/** Arrives at Uncloud as a browser does, and waits until it's drawn. */
async function arrive(search = "") {
  window.history.replaceState(null, "", `/${search}`);
  render(<App />);
  await screen.findByRole("navigation", { name: "Main" });
}

const main = () => within(screen.getByRole("main"));

async function openCalendar() {
  await arrive();
  fireEvent.click(await screen.findByRole("button", { name: "Calendar" }));
  await main().findByRole("group", { name: "View" });
}

async function openAccounts() {
  await arrive();
  fireEvent.click(await screen.findByRole("button", { name: "Accounts" }));
  await main().findByRole("heading", { name: "Accounts" });
}

const sheet = () => within(screen.getByRole("dialog"));
const asked = (method: string, start: string) => sent.filter((each) => each.method === method && each.path.startsWith(start));

beforeEach(() => {
  vi.stubEnv("TZ", "America/Los_Angeles");
  vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-14T18:12:00Z") });
  window.localStorage.clear();
  on = true;
  accounts = [account("a1", "ada@icloud.com"), account("a2", "ada@gmail.com", { provider: "google", providerName: "Google Calendar", kind: "google" })];
  groups = [
    { id: "a1", address: "ada@icloud.com", name: null, provider: "icloud", providerName: "iCloud Calendar", calendars: [calendar(1, "a1", "Family", "green"), calendar(2, "a1", "Home", "orange")] },
    { id: "a2", address: "ada@gmail.com", name: null, provider: "google", providerName: "Google Calendar", calendars: [calendar(3, "a2", "Work", "blue"), calendar(4, "a2", "Holidays", "slate", { shown: false, busy: false })] },
  ];
  events = [
    event("10", "Swimming", "2026-12-15T01:30:00Z", "2026-12-15T02:30:00Z"),
    event("11", "Roof quote", "2026-12-14T19:00:00Z", "2026-12-14T20:00:00Z", { calendar: 2 }),
    event("12", "Planning", "2026-12-15T22:00:00Z", "2026-12-15T23:30:00Z", { calendar: 3, timeZone: "America/New_York", location: "210 Water St, Room 4", video: "https://meet.google.com/abc" }),
    event("13", "Nana here", "2026-12-18", "2026-12-21", { calendar: 2 }),
    event("14", "New Year’s Day", "2027-01-01", "2027-01-02", { calendar: 4 }),
  ];
  whole = {
    ...events[2],
    notes: { html: 'Bring the <a href="https://example.com/draft" target="_blank" rel="noopener noreferrer">draft</a>.', text: "Bring the draft." },
    guests: [
      { name: null, email: "ada@gmail.com", answer: "accepted", organizer: false, self: true, optional: false },
      { name: "Bo Chen", email: "bo@example.com", answer: "none", organizer: true, self: false, optional: false },
      { name: "Cy", email: "cy@example.com", answer: "declined", organizer: false, self: false, optional: false },
    ],
    link: "https://www.google.com/calendar/event?eid=abc",
  };
  providers = PROVIDERS;
  weekStart = null;
  signedIn = "ada";
  sent = [];
  instead = () => null;
  changed = null;
  vi.stubGlobal("fetch", serve);
  vi.stubGlobal("scrollTo", () => {});
  vi.stubGlobal("confirm", () => true);
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
});

describe("in the sidebar", () => {
  it("is there only for somebody who has it", async () => {
    on = false;
    await arrive();
    await act(async () => {});
    expect(screen.queryByRole("button", { name: "Calendar" })).toBeNull();
    expect(sent).toEqual([]);
  });

  it("offers to connect one when there are none", async () => {
    accounts = [];
    groups = [];
    await arrive();
    fireEvent.click(await screen.findByRole("button", { name: "Calendar" }));
    fireEvent.click(await screen.findByRole("button", { name: "Connect a calendar" }));
    expect(await sheet().findByRole("button", { name: "iCloud" })).toBeInTheDocument();
  });
});

describe("the schedule", () => {
  it("shows the week in the person's own time zone, every shown calendar together", async () => {
    await openCalendar();
    expect(main().getByRole("heading", { name: "December 2026" })).toBeInTheDocument();
    const monday = main().getByRole("group", { name: "Monday, December 14" });
    expect(await within(monday).findByRole("button", { name: /^Swimming, Monday, December 14 5:30/ })).toHaveClass("c2");
    expect(within(monday).getByRole("button", { name: /^Roof quote/ })).toHaveClass("c1");
    // Whole days run along the top, on past the end of the week.
    expect(main().getByRole("button", { name: /^Nana here/ })).toHaveClass("after");
    // A calendar that isn't shown isn't there.
    expect(main().queryByRole("button", { name: /New Year/ })).toBeNull();
    expect(asked("GET", "/calendar/events?")[0].path).toBe("/calendar/events?from=2026-12-13&to=2026-12-20&zone=America%2FLos_Angeles");
  });

  it("moves about, changes view, and opens a day from the month", async () => {
    await openCalendar();
    fireEvent.click(main().getByRole("button", { name: "The week after" }));
    await waitFor(() => expect(asked("GET", "/calendar/events?").at(-1)!.path).toContain("from=2026-12-20&to=2026-12-27"));
    fireEvent.click(main().getByRole("button", { name: "Today" }));
    fireEvent.click(main().getByRole("button", { name: "Month" }));
    await waitFor(() => expect(asked("GET", "/calendar/events?").at(-1)!.path).toContain("from=2026-11-29&to=2027-01-03"));
    fireEvent.click(await main().findByRole("button", { name: "Tuesday, December 15" }));
    expect(main().getByRole("heading", { name: "Tue, December 15" })).toBeInTheDocument();
    expect(await main().findByRole("button", { name: /^Planning/ })).toBeInTheDocument();

    fireEvent.click(main().getByRole("button", { name: "Today" }));
    fireEvent.click(main().getByRole("button", { name: "List" }));
    const monday = await main().findByRole("region", { name: "Monday, December 14" });
    expect(within(monday).getAllByRole("button").map((button) => button.textContent)).toEqual([
      expect.stringMatching(/11:00.*12:00.*Roof quote/),
      expect.stringMatching(/5:30.*6:30.*Swimming/),
    ]);
    fireEvent.click(main().getByRole("button", { name: "Show later" }));
    await waitFor(() => expect(asked("GET", "/calendar/events?").at(-1)!.path).toContain("from=2026-12-14&to=2027-02-12"));
    // This browser comes back to it as it was left.
    expect(window.localStorage.getItem("uncloud.calendar.view")).toBe("list");
  });

  it("opens an event to all it is", async () => {
    await openCalendar();
    fireEvent.click(await main().findByRole("button", { name: /^Planning/ }));
    const open = sheet();
    expect(open.getByRole("heading", { name: "Planning" })).toBeInTheDocument();
    expect(open.getByText("Work")).toBeInTheDocument();
    expect(open.getByText("Tuesday, December 15")).toBeInTheDocument();
    expect(open.getByText(/in New York$/)).toHaveTextContent(/5:00.*6:30.*PM in New York/);
    expect(open.getByRole("link", { name: "Join Google Meet" })).toHaveAttribute("href", "https://meet.google.com/abc");
    expect(open.getByRole("link", { name: "210 Water St, Room 4" })).toHaveAttribute("href", expect.stringContaining("maps"));
    const guests = within(await open.findByRole("list", { name: "Guests" })).getAllByRole("listitem");
    expect(guests.map((guest) => guest.textContent)).toEqual(["ada@gmail.com (you)Going", "Bo Chen · organizerNo answer", "CyNot going"]);
    expect(open.getByRole("link", { name: "draft" })).toHaveAttribute("target", "_blank");
    expect(open.getByRole("link", { name: "Open in Google Calendar" })).toHaveAttribute("href", "https://www.google.com/calendar/event?eid=abc");
    fireEvent.click(open.getByRole("button", { name: "Close" }));
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("never opens an address that isn't one for the web", async () => {
    events[2] = { ...events[2], video: "javascript:alert(1)", location: "Kitchen" };
    whole = { ...whole!, video: "javascript:alert(1)", location: "Kitchen", link: "file:///etc/passwd", notes: null };
    await openCalendar();
    fireEvent.click(await main().findByRole("button", { name: /^Planning/ }));
    await sheet().findByRole("list", { name: "Guests" });
    expect(sheet().queryByRole("link")).toBeNull();
    expect(sheet().getByText("Kitchen")).toBeInTheDocument();
  });

  it("hides a calendar at once, and reads again to show one", async () => {
    await openCalendar();
    fireEvent.click(main().getByRole("button", { name: "Calendars" }));
    const list = within(main().getByRole("group", { name: "Calendars" }));
    expect(list.getByRole("group", { name: "ada@gmail.com" })).toBeInTheDocument();
    await main().findByRole("button", { name: /^Roof quote/ });
    fireEvent.click(list.getByRole("checkbox", { name: "Home" }));
    expect(main().queryByRole("button", { name: /^Roof quote/ })).toBeNull();
    await waitFor(() => expect(asked("PATCH", "/calendar/calendars/2")).toEqual([{ method: "PATCH", path: "/calendar/calendars/2", body: { shown: false } }]));

    events.push(event("15", "Hanukkah", "2026-12-14", "2026-12-15", { calendar: 4 }));
    fireEvent.click(list.getByRole("checkbox", { name: "Holidays" }));
    expect(await main().findByRole("button", { name: /^Hanukkah/ })).toBeInTheDocument();
  });

  it("puts a calendar back as it was when the host won't keep a choice", async () => {
    instead = (method) => (method === "PATCH" ? json({ detail: "There’s no such calendar." }, 404) : null);
    await openCalendar();
    fireEvent.click(main().getByRole("button", { name: "Calendars" }));
    fireEvent.click(main().getByRole("checkbox", { name: "Home" }));
    expect(await main().findByRole("alert")).toHaveTextContent("There’s no such calendar.");
    expect(main().getByRole("checkbox", { name: "Home" })).toBeChecked();
    expect(main().getByRole("button", { name: /^Roof quote/ })).toBeInTheDocument();
  });

  it("stays current with what changes", async () => {
    await openCalendar();
    await waitFor(() => expect(changed).not.toBeNull());
    events.push(event("16", "Dentist", "2026-12-16T18:00:00Z", "2026-12-16T19:00:00Z"));
    await act(async () => changed!(json({ cursor: 8, calendars: [1], reset: false })));
    expect(await main().findByRole("button", { name: /^Dentist/ })).toBeInTheDocument();
  });

  it("starts polling from the first schedule response still in view", async () => {
    const reads: Array<(answer: Response) => void> = [];
    let since: string | null = null;
    instead = (_, path) => {
      if (path.startsWith("/calendar/events?") && reads.length < 2) return new Promise((resolve) => reads.push(resolve));
      if (path.startsWith("/calendar/changes?")) since = new URLSearchParams(path.split("?")[1]).get("since");
      return null;
    };
    await openCalendar();
    fireEvent.click(main().getByRole("button", { name: "List" }));
    await waitFor(() => expect(reads).toHaveLength(2));

    await act(async () => reads[0](json({ cursor: 11, events: [], truncated: false })));
    await act(async () => reads[1](json({ cursor: 10, events: [], truncated: false })));
    expect(since).toBe("10");

    events.push(event("16", "Dentist", "2026-12-16T18:00:00Z", "2026-12-16T19:00:00Z"));
    await act(async () => changed!(json({ cursor: 11, calendars: [1], reset: false })));
    expect(await main().findByRole("button", { name: /Dentist$/ })).toBeInTheDocument();
  });

  it("reads what changed again until it gets through, as a change is only told of once", async () => {
    await openCalendar();
    await waitFor(() => expect(changed).not.toBeNull());
    const since = () => asked("GET", "/calendar/events?").length;
    const before = since();
    instead = (_, path) => (path.startsWith("/calendar/events?") ? json({ detail: "The host is restarting." }, 503) : null);
    events.push(event("16", "Dentist", "2026-12-16T18:00:00Z", "2026-12-16T19:00:00Z"));
    await act(async () => changed!(json({ cursor: 8, calendars: [1], reset: false })));
    expect(await main().findByRole("alert")).toHaveTextContent("The host is restarting.");
    expect(since()).toBe(before + 1);
    // What was there stays meanwhile.
    expect(main().getByRole("button", { name: /^Planning/ })).toBeInTheDocument();

    instead = () => null;
    expect(await main().findByRole("button", { name: /^Dentist/ }, { timeout: 4500 })).toBeInTheDocument();
    expect(main().queryByRole("alert")).toBeNull();
  });

  it("doesn't go on asking once it's refused", async () => {
    instead = (_, path) => (path.startsWith("/calendar/events?") ? json({ detail: "Calendar isn’t turned on for you." }, 403) : null);
    await openCalendar();
    expect(await main().findByRole("alert")).toHaveTextContent("Calendar isn’t turned on for you.");
    await act(() => new Promise((resolve) => setTimeout(resolve, 3300)));
    expect(asked("GET", "/calendar/events?")).toHaveLength(1);
  });

  it("asks for a range that was cut short in parts, and says so when that isn't enough", async () => {
    const spans: string[] = [];
    vi.stubGlobal("fetch", async (input: RequestInfo | URL) => {
      const query = new URLSearchParams(String(input).split("?")[1]);
      const [from, to] = [query.get("from")!, query.get("to")!];
      spans.push(`${from} ${to}`);
      const cut = from <= "2026-12-14" && to > "2026-12-14";
      return json({ cursor: spans.length, truncated: cut, events: cut ? [] : [event(from, from, from, addDays(from, 1))] });
    });
    const week = await scheduleBetween("2026-12-13", "2026-12-20", "UTC");
    expect(spans).toEqual([
      "2026-12-13 2026-12-20", "2026-12-13 2026-12-17", "2026-12-13 2026-12-15", "2026-12-13 2026-12-14", "2026-12-14 2026-12-15",
      "2026-12-15 2026-12-17", "2026-12-17 2026-12-20",
    ]);
    // As old as the first answer, so nothing that changed while the rest was read is missed.
    expect(week).toMatchObject({ cursor: 1, truncated: true });
    expect(week.events.map((each) => each.id)).toEqual(["2026-12-13", "2026-12-15", "2026-12-17"]);

    vi.stubGlobal("fetch", serve);
    instead = (_, path) => (path.startsWith("/calendar/events?") ? json({ cursor: 1, truncated: true, events: [] }) : null);
    await openCalendar();
    expect(await main().findByText("Some events that repeat very often aren’t all shown.")).toBeInTheDocument();
  });
});

describe("its accounts", () => {
  it("say how each copy is getting on, and what's wrong with a calendar", async () => {
    accounts[0].copy = { state: "copying", events: 1240, problem: null, checkedAt: null };
    groups[0].calendars[1] = { ...groups[0].calendars[1], problem: "iCloud wouldn’t let Uncloud read this calendar." };
    await openAccounts();
    expect(within(await main().findByRole("region", { name: "ada@icloud.com" })).getByText("iCloud Calendar · Copying, 1,240 events so far")).toBeInTheDocument();
    expect(await main().findByText("iCloud wouldn’t let Uncloud read this calendar.")).toBeInTheDocument();
    expect(main().getByText("Google Calendar · Up to date")).toBeInTheDocument();
  });

  it("change a calendar's color, and whether it counts as busy", async () => {
    await openAccounts();
    const busy = await main().findByRole("switch", { name: "Holidays counts as busy" });
    expect(busy).toHaveAttribute("aria-checked", "false");
    fireEvent.click(busy);
    expect(busy).toHaveAttribute("aria-checked", "true");
    fireEvent.click(main().getByRole("button", { name: "Color of Work: Blue" }));
    fireEvent.click(main().getByRole("radio", { name: "Teal" }));
    expect(main().getByRole("button", { name: "Color of Work: Teal" })).toBeInTheDocument();
    await waitFor(() =>
      expect(asked("PATCH", "/calendar/calendars").map(({ path, body }) => [path, body])).toEqual([
        ["/calendar/calendars/4", { busy: true }],
        ["/calendar/calendars/3", { color: "teal" }],
      ]),
    );
  });

  it("offer every color there is, each named", async () => {
    await openAccounts();
    fireEvent.click(await main().findByRole("button", { name: /^Color of Work/ }));
    const choices = within(main().getByRole("radiogroup", { name: "Color of Work" })).getAllByRole("radio");
    expect(new Set(choices.map((choice) => choice.getAttribute("aria-label")))).toEqual(
      new Set(CALENDAR_COLORS.map((color) => color[0].toUpperCase() + color.slice(1))),
    );
    expect(choices).toHaveLength(16);
    fireEvent.click(main().getByRole("radio", { name: "Magenta" }));
    await waitFor(() => expect(asked("PATCH", "/calendar/calendars/3")[0]?.body).toEqual({ color: "magenta" }));
    expect(main().getByRole("button", { name: "Color of Work: Magenta" })).toBeInTheDocument();
    // A color only a newer host knows is still one to see it by.
    expect(calendarMark("chartreuse")).toBe(CALENDAR_COLORS.indexOf("slate"));
  });

  it("send only the newest of several choices made while one is being kept", async () => {
    let answer: () => void = () => {};
    let held = true;
    instead = (method, _, body) => {
      if (method !== "PATCH" || !held) return null;
      held = false;
      return new Promise((resolve) => {
        answer = () => resolve(json({ ...groups[1].calendars[0], ...(body as Partial<CalendarView>) }));
      });
    };
    await openAccounts();
    fireEvent.click(await main().findByRole("button", { name: /^Color of Work/ }));
    for (const color of ["Orange", "Pink", "Teal"]) fireEvent.click(main().getByRole("radio", { name: color }));
    await act(async () => answer());
    await waitFor(() => expect(asked("PATCH", "/calendar").map((each) => each.body)).toEqual([{ color: "orange" }, { color: "teal" }]));
    expect(await main().findByRole("button", { name: "Color of Work: Teal" })).toBeInTheDocument();
  });

  it("reports a refused visibility change even when the queued Busy change succeeds", async () => {
    let refuse: (answer: Response) => void = () => {};
    instead = (method, _, body) =>
      method === "PATCH" && (body as Partial<CalendarView>).shown === false
        ? new Promise((resolve) => {
            refuse = resolve;
          })
        : null;
    await openAccounts();
    const shown = await main().findByRole("switch", { name: "Show Family" });
    const busy = main().getByRole("switch", { name: "Family counts as busy" });
    fireEvent.click(shown);
    fireEvent.click(busy);
    expect(asked("PATCH", "/calendar/calendars/1").map(({ body }) => body)).toEqual([{ shown: false }]);

    await act(async () => refuse(json({ detail: "Couldn’t save visibility." }, 503)));
    expect(await main().findByRole("alert")).toHaveTextContent("Couldn’t save visibility.");
    expect(asked("PATCH", "/calendar/calendars/1").map(({ body }) => body)).toEqual([{ shown: false }, { busy: false }]);
    expect(shown).toBeChecked();
    expect(busy).not.toBeChecked();
  });

  it("clears a refused choice when a newer choice for the same setting succeeds", async () => {
    let refuse: (answer: Response) => void = () => {};
    instead = (method, _, body) =>
      method === "PATCH" && (body as Partial<CalendarView>).busy === false
        ? new Promise((resolve) => {
            refuse = resolve;
          })
        : null;
    await openAccounts();
    const busy = await main().findByRole("switch", { name: "Family counts as busy" });
    fireEvent.click(busy);
    fireEvent.click(busy);

    await act(async () => refuse(json({ detail: "Couldn’t save Busy." }, 503)));
    expect(asked("PATCH", "/calendar/calendars/1").map(({ body }) => body)).toEqual([{ busy: false }, { busy: true }]);
    expect(busy).toBeChecked();
    expect(main().queryByRole("alert")).toBeNull();
  });

  it("disconnect one, once somebody's sure", async () => {
    await openAccounts();
    const disconnect = await main().findByRole("button", { name: "Disconnect ada@icloud.com" });
    fireEvent.click(disconnect);
    const ask = () => within(screen.getByRole("dialog", { name: "Disconnect ada@icloud.com?" }));
    expect(ask().getByText("Its calendars go from Uncloud. Nothing is deleted from iCloud Calendar.")).toBeInTheDocument();
    fireEvent.click(ask().getByRole("button", { name: "Cancel" }));
    expect(asked("DELETE", "/calendar")).toEqual([]);

    accounts = accounts.slice(1);
    groups = groups.slice(1);
    fireEvent.click(disconnect);
    fireEvent.click(ask().getByRole("button", { name: "Disconnect" }));
    await waitFor(() => expect(main().queryByRole("region", { name: "ada@icloud.com" })).toBeNull());
    expect(asked("DELETE", "/calendar").map((each) => each.path)).toEqual(["/calendar/accounts/a1"]);
  });

  it("offer to connect one again that its provider stopped letting in, here and on the schedule", async () => {
    accounts[0].copy = { state: "signin", events: 3, problem: "iCloud Calendar didn’t accept that address and password.", checkedAt: null };
    await openCalendar();
    expect(main().getByText("ada@icloud.com has to be connected again.")).toBeInTheDocument();
    expect(main().getByRole("button", { name: "Connect again" })).toBeInTheDocument();
    // Why is said with the account.
    fireEvent.click(screen.getByRole("button", { name: "Accounts" }));
    expect(await main().findByText("iCloud Calendar didn’t accept that address and password.")).toBeInTheDocument();
    fireEvent.click(await main().findByRole("button", { name: "Connect again" }));
    expect(await sheet().findByLabelText("Email address")).toHaveValue("ada@icloud.com");
    expect(sheet().queryByRole("button", { name: "Back" })).toBeNull();
    fireEvent.change(sheet().getByLabelText("App password"), { target: { value: "new" } });
    instead = (method, path) => (method === "POST" && path === "/calendar/accounts" ? json(accounts[0]) : null);
    fireEvent.click(sheet().getByRole("button", { name: "Connect" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(asked("POST", "/calendar/accounts")[0].body).toEqual({ provider: "icloud", address: "ada@icloud.com", password: "new" });
  });
});

describe("the day weeks start on", () => {
  const week = () => asked("GET", "/calendar/events?").at(-1)!.path;
  const settings = "/calendar/settings";
  const writes = () => asked("PUT", settings).map(({ body }) => body);
  const button = async (day: string) =>
    within(await main().findByRole("group", { name: "Week starts on" })).getByRole("button", { name: day });

  async function holdFirstSave() {
    let finish!: (answer: Response) => void;
    const pending = new Promise<Response>((resolve) => { finish = resolve; });
    instead = (method, path) => method === "PUT" && path === settings && writes().length === 1 ? pending : null;
    await openAccounts();
    fireEvent.click(await button("Monday"));
    await waitFor(() => expect(writes()).toEqual([{ weekStart: "monday" }]));
    return finish;
  }

  it("is the browser's language's until somebody chooses, and then theirs", async () => {
    await openCalendar();
    // The week is asked for once its days are drawn.
    await waitFor(() => expect(week()).toContain("from=2026-12-13&to=2026-12-20"));
    fireEvent.click(screen.getByRole("button", { name: "Accounts" }));
    const choice = within(await main().findByRole("group", { name: "Week starts on" }));
    expect(choice.getByRole("button", { name: "Sunday" })).toHaveAttribute("aria-pressed", "true");
    fireEvent.click(choice.getByRole("button", { name: "Monday" }));
    expect(choice.getByRole("button", { name: "Monday" })).toHaveAttribute("aria-pressed", "true");
    await waitFor(() => expect(asked("PUT", "/calendar/settings").map((each) => each.body)).toEqual([{ weekStart: "monday" }]));

    fireEvent.click(screen.getByRole("button", { name: "Calendar" }));
    await waitFor(() => expect(week()).toContain("from=2026-12-14&to=2026-12-21"));
    const days = (await main().findAllByRole("button", { name: /^\w+day, December \d+$/ })).map((day) => day.getAttribute("aria-label"));
    expect([days[0], days[6]]).toEqual(["Monday, December 14", "Sunday, December 20"]);
    fireEvent.click(main().getByRole("button", { name: "Month" }));
    await waitFor(() => expect(week()).toContain("from=2026-11-30&to=2027-01-04"));
  });

  it("comes from the host on another browser, which then starts from it", async () => {
    weekStart = "monday";
    await openCalendar();
    await waitFor(() => expect(week()).toContain("from=2026-12-14&to=2026-12-21"));
    expect(window.localStorage.getItem("uncloud.calendar.week")).toBeNull();
  });

  it("isn't drawn one way and then the other while the host is still to say", async () => {
    weekStart = "monday";
    let say!: () => void;
    const said = new Promise<void>((resolve) => { say = resolve; });
    instead = (method, path) => method === "GET" && path === settings ? said.then(() => json({ weekStart })) : null;
    await arrive();
    fireEvent.click(await screen.findByRole("button", { name: "Calendar" }));
    await waitFor(() => expect(asked("GET", "/calendar/calendars")).toHaveLength(1));
    await act(async () => {});
    expect(main().queryByRole("group", { name: "View" })).toBeNull();
    expect(asked("GET", "/calendar/events?")).toEqual([]);

    await act(async () => say());
    await main().findByRole("group", { name: "View" });
    expect(asked("GET", "/calendar/events?").map(({ path }) => path)).toEqual([expect.stringContaining("from=2026-12-14&to=2026-12-21")]);
  });

  it("is asked for again when the host couldn't be reached, and put right by itself", async () => {
    weekStart = "monday";
    instead = (method, path) => (method === "GET" && path === settings ? json({}, 503) : null);
    await openCalendar();
    expect(await main().findByRole("alert")).toHaveTextContent("Couldn’t confirm when weeks start");
    await waitFor(() => expect(week()).toContain("from=2026-12-13&to=2026-12-20"));

    instead = () => null;
    await waitFor(() => expect(week()).toContain("from=2026-12-14&to=2026-12-21"), { timeout: 10_000 });
    expect(main().queryByRole("alert")).toBeNull();
  });

  it("goes back to what it was when the host won't keep it, and says why", async () => {
    instead = (method, path) => (method === "PUT" && path === "/calendar/settings" ? json({ detail: "Couldn’t save that." }, 503) : null);
    await openAccounts();
    const choice = within(await main().findByRole("group", { name: "Week starts on" }));
    fireEvent.click(choice.getByRole("button", { name: "Monday" }));
    expect(await main().findByRole("alert")).toHaveTextContent("Couldn’t save that.");
    expect(choice.getByRole("button", { name: "Sunday" })).toHaveAttribute("aria-pressed", "true");
  });

  it("keeps newer choices in order when Calendar is reopened during a save", async () => {
    const finish = await holdFirstSave();
    fireEvent.click(screen.getByRole("button", { name: "My files" }));
    fireEvent.click(await screen.findByRole("button", { name: "Accounts" }));
    fireEvent.click(await button("Sunday"));
    await act(async () => {});
    expect(writes()).toEqual([{ weekStart: "monday" }]);

    weekStart = "monday";
    await act(async () => finish(json({ weekStart })));
    expect(writes()).toEqual([{ weekStart: "monday" }, { weekStart: "sunday" }]);
    expect(weekStart).toBe("sunday");
    expect(await button("Sunday")).toHaveAttribute("aria-pressed", "true");
  });

  it("discards unsent choices and ignores the old shared cache when another user signs in", async () => {
    window.localStorage.setItem("uncloud.calendar.week", "monday");
    const finish = await holdFirstSave();
    fireEvent.click(await button("Sunday"));
    fireEvent.click(screen.getByRole("button", { name: /^Account:/ }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Sign out" }));
    fireEvent.change(await screen.findByLabelText("Username"), { target: { value: "bea" } });
    fireEvent.change(screen.getByLabelText("Password"), { target: { value: "correct horse battery" } });
    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));
    instead = (method, path) => method === "GET" && path === settings ? json({}, 503) : null;
    fireEvent.click(await screen.findByRole("button", { name: "Accounts" }));
    expect(await main().findByRole("alert")).toHaveTextContent("Couldn’t confirm when weeks start");

    await act(async () => finish(json({ weekStart: "monday" })));
    expect(writes()).toEqual([{ weekStart: "monday" }]);
    expect(await button("Sunday")).toHaveAttribute("aria-pressed", "true");
  });

  it("keeps a choice that the host saved before its response was lost", async () => {
    await openAccounts();
    instead = (method, path) => {
      if (method !== "PUT" || path !== settings) return null;
      weekStart = "monday";
      return Promise.reject(new TypeError("Connection lost"));
    };
    fireEvent.click(await button("Monday"));
    await waitFor(() => expect(asked("GET", settings)).toHaveLength(2));
    expect(await button("Monday")).toHaveAttribute("aria-pressed", "true");
    expect(main().queryByRole("alert")).toBeNull();
  });

  it("labels the browser default when the host can't confirm a failed save", async () => {
    weekStart = "monday";
    await openAccounts();
    expect(await button("Monday")).toHaveAttribute("aria-pressed", "true");
    instead = (_method, path) => path === settings ? json({}, 503) : null;
    fireEvent.click(await button("Sunday"));
    expect(await main().findByRole("alert")).toHaveTextContent("Calendar is using your browser’s default");
    expect(await button("Sunday")).toHaveAttribute("aria-pressed", "true");
  });

  it("keeps a newer choice on screen while a failed save is being checked", async () => {
    await openAccounts();
    let finish!: (answer: Response) => void;
    const pending = new Promise<Response>((resolve) => { finish = resolve; });
    instead = (method, path) => {
      if (path !== settings) return null;
      if (method === "GET") return pending;
      return writes().length === 1 ? json({}, 503) : null;
    };
    fireEvent.click(await button("Monday"));
    await waitFor(() => expect(asked("GET", settings)).toHaveLength(2));
    fireEvent.click(await button("Sunday"));
    await act(async () => finish(json({ weekStart: "monday" })));
    expect(await button("Sunday")).toHaveAttribute("aria-pressed", "true");
    expect(writes()).toEqual([{ weekStart: "monday" }, { weekStart: "sunday" }]);
    expect(main().queryByRole("alert")).toBeNull();
  });
});

describe("connecting again", () => {
  it("keeps the server and username an account at a service Uncloud knows was first connected with", async () => {
    accounts = [
      account("a1", "ada@example.com", {
        provider: "fastmail", providerName: "Fastmail", server: "https://caldav.fastmail.com/dav/", username: "ada-login",
        copy: { state: "signin", events: 3, problem: "Fastmail didn’t accept that.", checkedAt: null },
      }),
    ];
    await openAccounts();
    fireEvent.click(await main().findByRole("button", { name: "Connect again" }));
    expect(await sheet().findByLabelText(/^Username/)).toHaveValue("ada-login");
    fireEvent.change(sheet().getByLabelText("App password"), { target: { value: "new" } });
    instead = (method) => (method === "POST" ? json(accounts[0]) : null);
    fireEvent.click(sheet().getByRole("button", { name: "Connect" }));
    await waitFor(() =>
      expect(asked("POST", "/calendar/accounts")[0]?.body).toEqual({
        provider: "fastmail", address: "ada@example.com", password: "new", server: "https://caldav.fastmail.com/dav/", username: "ada-login",
      }),
    );
  });
});

describe("connecting", () => {
  async function choose(service: string) {
    await openAccounts();
    fireEvent.click(main().getByRole("button", { name: "Connect" }));
    fireEvent.click(await sheet().findByRole("button", { name: service }));
  }
  const type = (label: string | RegExp, value: string) => fireEvent.change(sheet().getByLabelText(label), { target: { value } });

  it("an address starts from Mail's at the same service, and a refusal can be put right", async () => {
    accounts = [];
    instead = (method, path) => {
      if (path === "/mail/accounts") return json([{ provider: "gmail", address: "ada@gmail.com" }, { provider: "icloud", address: "ada@icloud.com" }]);
      return method === "POST" ? json({ detail: "iCloud didn’t accept that. Make one at account.apple.com, under Sign-In and Security." }, 400) : null;
    };
    await choose("iCloud");
    await waitFor(() => expect(sheet().getByLabelText("Email address")).toHaveValue("ada@icloud.com"));
    expect(sheet().getByRole("link", { name: "account.apple.com" })).toHaveAttribute("href", "https://account.apple.com/");
    type("App password", "wrong");
    fireEvent.click(sheet().getByRole("button", { name: "Connect" }));
    expect(await sheet().findByRole("alert")).toHaveTextContent("iCloud didn’t accept that.");
    // What it wants is in what it said, so it isn't said twice.
    expect(sheet().queryByRole("link", { name: "account.apple.com" })).toBeNull();

    instead = (method) => (method === "POST" ? json(account("a9", "ada@icloud.com")) : null);
    type("App password", "right");
    fireEvent.click(sheet().getByRole("button", { name: "Connect" }));
    expect(await screen.findByText("ada@icloud.com is connected.")).toBeInTheDocument();
  });

  it("another server is typed in, and Zoho's only when it's another", async () => {
    instead = (method) => (method === "POST" ? json(account("a9", "ada@example.com")) : null);
    await choose("Another server");
    type("Email address", "ada@example.com");
    type("Password", "secret");
    type("Server", "dav.example.com");
    type(/^Username/, "ada");
    fireEvent.click(sheet().getByRole("button", { name: "Connect" }));
    await waitFor(() =>
      expect(asked("POST", "/calendar/accounts")[0].body).toEqual({
        provider: "custom", address: "ada@example.com", password: "secret", server: "dav.example.com", username: "ada",
      }),
    );

    fireEvent.click(main().getByRole("button", { name: "Connect" }));
    fireEvent.click(await sheet().findByRole("button", { name: "Zoho" }));
    type("Email address", "ada@zoho.com");
    type("App password", "secret");
    expect(sheet().getByLabelText("Server")).toHaveValue("calendar.zoho.com");
    fireEvent.click(sheet().getByRole("button", { name: "Connect" }));
    await waitFor(() => expect(asked("POST", "/calendar/accounts")[1]?.body).toEqual({ provider: "zoho", address: "ada@zoho.com", password: "secret" }));
  });

  it("a Proton calendar by its link", async () => {
    instead = (method) =>
      method === "POST" ? json(account("a9", "calendar.proton.me", { provider: "proton", providerName: "Proton Calendar", kind: "feed" })) : null;
    await choose("Proton");
    type("Link", " https://calendar.proton.me/x ");
    fireEvent.click(sheet().getByRole("button", { name: "Connect" }));
    expect(await screen.findByText("Proton Calendar is connected.")).toBeInTheDocument();
    expect(asked("POST", "/calendar/accounts")[0].body).toEqual({ provider: "proton", link: "https://calendar.proton.me/x" });
  });

  it("keeps a new connection form open when a dismissed connection finishes", async () => {
    let finish: (answer: Response) => void = () => {};
    instead = (method, path) =>
      method === "POST" && path === "/calendar/accounts"
        ? new Promise((resolve) => {
            finish = resolve;
          })
        : null;
    await choose("iCloud");
    type("Email address", "new@icloud.com");
    type("App password", "first password");
    fireEvent.click(sheet().getByRole("button", { name: "Connect" }));
    fireEvent.click(sheet().getByRole("button", { name: "Close" }));

    fireEvent.click(main().getByRole("button", { name: "Connect" }));
    fireEvent.click(await sheet().findByRole("button", { name: "iCloud" }));
    type("Email address", "another@icloud.com");
    type("App password", "second password");

    const connected = account("a9", "new@icloud.com");
    accounts.push(connected);
    await act(async () => finish(json(connected)));
    expect(await main().findByRole("region", { name: "new@icloud.com" })).toBeInTheDocument();
    expect(sheet().getByLabelText("Email address")).toHaveValue("another@icloud.com");
    expect(sheet().getByLabelText("App password")).toHaveValue("second password");
  });

  it("doesn't offer Google where this copy of Uncloud can't sign in to it", async () => {
    providers = PROVIDERS.map((each) => (each.id === "google" ? { ...each, ready: false, apps: [] } : each));
    await openAccounts();
    fireEvent.click(main().getByRole("button", { name: "Connect" }));
    await sheet().findByRole("button", { name: "iCloud" });
    expect(sheet().queryByRole("button", { name: "Google" })).toBeNull();
  });

  describe("Google", () => {
    const tab = () => ({ closed: false, opener: {} as unknown, close: vi.fn(), location: { replace: vi.fn() } });
    let tabs: ReturnType<typeof tab>[];
    let finished: CalendarAccount | null;
    const google = () => account("a9", "ada@studio.com", { provider: "google", providerName: "Google Calendar", kind: "google" });

    beforeEach(() => {
      tabs = [];
      finished = null;
      vi.stubGlobal("open", vi.fn(() => (tabs.push(tab()), tabs.at(-1))));
      instead = (method, path) => {
        if (method === "POST" && path === "/calendar/accounts/google")
          return json({ url: `https://accounts.google.com/?state=s${tabs.length}`, state: `s${tabs.length}`, redirect: "http://127.0.0.1:5210/x" });
        if (path.startsWith("/calendar/accounts/google/s")) return json({ account: finished });
        return null;
      };
    });

    it("opens in a tab of its own, and is finished by pasting its address", async () => {
      await choose("Google");
      await waitFor(() => expect(tabs[0].location.replace).toHaveBeenCalledWith("https://accounts.google.com/?state=s1"));
      // Claimed while the click was in hand, and cut off from this page before it went anywhere.
      expect(tabs[0].opener).toBeNull();
      const usual = instead;
      instead = (method, path, body) =>
        path === "/calendar/accounts/google/finish"
          ? (body as { address: string }).address.includes("code=")
            ? json(google())
            : json({ detail: "That isn’t the address Google sent you back to." }, 400)
          : usual(method, path, body);
      fireEvent.change(await sheet().findByLabelText("Address"), { target: { value: "http://127.0.0.1" } });
      fireEvent.click(sheet().getByRole("button", { name: "Connect" }));
      expect(await sheet().findByRole("alert")).toHaveTextContent("That isn’t the address");
      fireEvent.change(sheet().getByLabelText("Address"), { target: { value: " http://127.0.0.1:5210/x?code=c&state=s1 " } });
      fireEvent.click(sheet().getByRole("button", { name: "Connect" }));
      expect(await screen.findByText("ada@studio.com is connected.")).toBeInTheDocument();
      expect(asked("POST", "/calendar/accounts/google/finish").at(-1)!.body).toEqual({ address: "http://127.0.0.1:5210/x?code=c&state=s1", state: "s1" });
    });

    it("finishes by itself once it's finished somewhere else", async () => {
      await choose("Google");
      await sheet().findByLabelText("Address");
      finished = google();
      expect(await screen.findByText("ada@studio.com is connected.", {}, { timeout: 4000 })).toBeInTheDocument();
      expect(screen.queryByRole("dialog")).toBeNull();
      expect(asked("POST", "/calendar/accounts/google/finish")).toEqual([]);
    });

    it("offers a direct link to the same Google sign-in when the browser blocks the popup", async () => {
      vi.stubGlobal("open", vi.fn(() => null));
      await choose("Google");
      const link = await sheet().findByRole("link", { name: "Open Google sign-in" });
      expect(link).toHaveAttribute("href", "https://accounts.google.com/?state=s0");
      expect(link).toHaveAttribute("target", "_blank");
      expect(link).toHaveAttribute("rel", "noopener noreferrer");
      expect(asked("POST", "/calendar/accounts/google")).toHaveLength(1);

      finished = google();
      expect(await screen.findByText("ada@studio.com is connected.", {}, { timeout: 4000 })).toBeInTheDocument();
      expect(asked("GET", "/calendar/accounts/google/").at(-1)?.path).toBe("/calendar/accounts/google/s0");
    });

    it("can be opened again, and the sign-in waited on is the new one", async () => {
      await choose("Google");
      fireEvent.click(await sheet().findByRole("button", { name: "Start a new sign-in" }));
      await waitFor(() => expect(tabs[1]?.location.replace).toHaveBeenCalledWith("https://accounts.google.com/?state=s2"));
      await waitFor(() => expect(asked("GET", "/calendar/accounts/google/").at(-1)?.path).toBe("/calendar/accounts/google/s2"), { timeout: 4000 });
    });

    it("closes the tab it opened when the host can't start one", async () => {
      instead = (method) => (method === "POST" ? json({ detail: "This copy of Uncloud was built without its Google app." }, 409) : null);
      await choose("Google");
      expect(await sheet().findByRole("alert")).toHaveTextContent("built without its Google app");
      expect(tabs[0].close).toHaveBeenCalled();
    });
  });
});

describe("back from Google on the host's own computer", () => {
  it.each([
    ["connected", "status", "Google is connected."],
    ["denied", "alert", "Google says you didn’t allow it, so nothing was connected."],
    ["expired", "alert", "That sign-in took too long. Connect Google again."],
    ["failed", "alert", "Google didn’t finish signing in. Try again."],
    ["nonsense", "alert", "Google didn’t finish signing in. Try again."],
  ])("says it was %s, on Calendar's accounts, once", async (outcome, role, words) => {
    await arrive(`?calendar=${outcome}`);
    expect(await main().findByRole("heading", { name: "Accounts" })).toBeInTheDocument();
    await waitFor(() => expect(screen.getAllByRole(role).map((each) => each.textContent)).toContain(words));
    // Off the address, so a reload isn't coming back from Google all over again.
    expect(window.location.search).toBe("");
  });

  it("waits for somebody who has to sign in first", async () => {
    let signedIn = false;
    instead = (method, path) => {
      if (path !== "/session") return null;
      if (method === "POST") signedIn = true;
      const user = { id: "u1", username: "ada", displayName: "Ada", isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null };
      return json(method === "POST" ? { user } : { setupNeeded: false, hostConfigured: true, calendar: signedIn, user: signedIn ? user : null });
    };
    window.history.replaceState(null, "", "/?calendar=connected");
    render(<App />);
    fireEvent.change(await screen.findByLabelText("Username"), { target: { value: "ada" } });
    fireEvent.change(screen.getByLabelText("Password"), { target: { value: "secret" } });
    fireEvent.click(screen.getByRole("button", { name: /sign in/i }));
    expect(await screen.findByText("Google is connected.")).toBeInTheDocument();
  });
});

describe("where events fall", () => {
  const at = (start: string, end: string, fields: Partial<CalendarEvent> = {}) => place(event(`${start}${end}`, "x", start, end, fields));

  it("is by the calendar here, with midnight the end of the day before", () => {
    expect(at("2026-12-15T06:00:00Z", "2026-12-15T08:00:00Z")).toMatchObject({ whole: false, first: "2026-12-14", last: "2026-12-14", starts: 22 * 60, ends: 24 * 60 });
    expect(at("2026-12-18", "2026-12-21")).toMatchObject({ whole: true, first: "2026-12-18", last: "2026-12-20" });
    // As long as a day, it runs along the top like one.
    expect(at("2026-12-14T18:00:00Z", "2026-12-16T18:00:00Z")).toMatchObject({ whole: true, first: "2026-12-14", last: "2026-12-16" });
  });

  it("puts those that overlap side by side, and the next ones back at full width", () => {
    const placed = [
      at("2026-12-14T17:00:00Z", "2026-12-14T19:00:00Z"),
      at("2026-12-14T18:00:00Z", "2026-12-14T19:00:00Z"),
      at("2026-12-14T19:00:00Z", "2026-12-14T20:00:00Z"),
      // Past midnight, it's on both days.
      at("2026-12-15T05:00:00Z", "2026-12-15T10:00:00Z"),
    ];
    expect(daySlots(placed, "2026-12-14").map(({ from, to, column, columns }) => [from / 60, to / 60, column, columns])).toEqual([
      [9, 11, 0, 2], [10, 11, 1, 2], [11, 12, 0, 1], [21, 24, 0, 1],
    ]);
    expect(daySlots(placed, "2026-12-15").map(({ from, to }) => [from / 60, to / 60])).toEqual([[0, 2]]);
  });

  it("still draws an event that ends, by the wall, before it starts, as the clocks go back", () => {
    const [slot] = daySlots([at("2026-11-01T08:45:00Z", "2026-11-01T09:15:00Z")], "2026-11-01");
    expect(slot).toMatchObject({ from: 105, to: 135 });
  });

  it("gives each bar along the days a line with room for all of it", () => {
    const bars = rowBars([at("2026-12-18", "2026-12-25"), at("2026-12-13", "2026-12-15"), at("2026-12-14", "2026-12-19")], daysFrom("2026-12-13", 7));
    expect(bars.map(({ column, span, line, before, after }) => [column, span, line, before, after])).toEqual([
      [0, 2, 0, false, false], [1, 5, 1, false, false], [5, 2, 0, false, true],
    ]);
  });

  it("starts weeks where the browser's language does", () => {
    expect([firstWeekday("en-US"), firstWeekday("de-DE")]).toEqual([0, 1]);
    expect(weekOf("2026-12-14", 1)).toBe("2026-12-14");
    expect(monthPage("2026-12-14", 0)).toEqual({ from: "2026-11-29", weeks: 5 });
  });

  it("says when, and when that is where it's held only if the clocks differ", () => {
    const meeting = event("1", "x", "2026-12-15T06:30:00Z", "2026-12-15T08:30:00Z", { timeZone: "Europe/London" });
    expect(whenWords(meeting)).toEqual([expect.stringMatching(/^Monday, December 14, 10:30/), expect.stringMatching(/^Tuesday, December 15, 12:30/)]);
    // Another day there is said too.
    expect(elsewhereWords(meeting)).toMatch(/Tue.*6:30.*8:30.*AM in London$/);
    // The same clocks by another name. Not just any place along the coast: Vancouver stopped changing its clocks in 2026.
    expect(elsewhereWords({ ...meeting, timeZone: "US/Pacific" })).toBeNull();
    // Past midnight there, each end says its day.
    expect(elsewhereWords({ ...meeting, start: "2026-12-15T23:30:00Z", end: "2026-12-16T00:30:00Z" })).toMatch(/^Tue.*11:30.*PM – Wed.*12:30.*AM in London$/);
    expect(elsewhereWords({ ...meeting, timeZone: "Not/Anywhere" })).toBeNull();
    expect(whenWords(event("2", "x", "2026-12-18", "2026-12-21"))).toEqual(["Friday, December 18 – Sunday, December 20"]);
  });
});

describe("what accounts are called", () => {
  it("is their address, or a link's own name", () => {
    expect(accountTitle(account("a", "ada@icloud.com"))).toBe("ada@icloud.com");
    const proton = account("a", "calendar.proton.me", { kind: "feed" });
    expect(accountTitle(proton, [calendar(1, "a", "Climbing", "teal")])).toBe("Climbing");
    expect(accountTitle({ ...proton, name: "Club" })).toBe("Club");
    expect(copyWords({ state: "copying", events: 0, problem: null, checkedAt: null })).toBe("Copying…");
  });
});
