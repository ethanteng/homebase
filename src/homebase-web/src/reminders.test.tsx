import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import type { CalendarEvent, CalendarEventWhole, CalendarGroup } from "./calendarApi";
import { comingWords, dueAt, ofTodo, reminderWords, remindersFor, todosChanged, whereWords } from "./reminding";
import type { Reminder } from "./reminding";
import type { Todo } from "./todosApi";

/**
 * Being reminded of events of the person's own calendar in the web app (docs/calendar.md, Reminders), and of to-dos
 * (docs/notes.md, Reminders): what's said when one comes, over whatever page is open and from outside it, and choosing how
 * long before.
 */

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const OWN: CalendarGroup = {
  id: "uncloud", address: "", name: null, provider: "uncloud", providerName: "Uncloud",
  calendars: [{ id: 1, account: "uncloud", name: "Uncloud", shown: true, busy: true, color: "blue", owned: true, writable: true, main: true, checkedAt: null, problem: null }],
};
const dentist = (fields: Partial<CalendarEvent> = {}): CalendarEvent => ({
  id: "10", calendar: 1, title: "Dentist", allDay: false, start: "2026-12-15T16:30:00Z", end: "2026-12-15T17:30:00Z", timeZone: "America/Los_Angeles",
  location: "300 Grove St", busy: true, tentative: false, answer: null, repeating: false, booking: false, video: null, ...fields,
});
const whole = (fields: Partial<CalendarEventWhole> = {}): CalendarEventWhole => ({
  ...dentist(), notes: null, guests: [], link: null, canAnswer: false, booked: null, repeat: null, canEdit: true, version: "v1", reminders: [30, 1440], ...fields,
});
const reminder = (at: string, fields: Partial<CalendarEvent> = {}, minutes = 30): Reminder => ({ event: dentist(fields), minutes, at });

interface Sent {
  method: string;
  path: string;
  body?: Record<string, unknown>;
}
/** Who each request about reminders was said to be for. */
let meant: (string | null)[];
/** Who the browser is signed in as, when another tab has changed it. */
let cookie: string;
let sent: Sent[];
let reminders: Reminder[];
/** The host's clock, when it isn't this browser's. */
let hostNow: string | null;
let opened: CalendarEventWhole;
let settings: Record<string, unknown>;
let away: boolean;
/** How many of the next things sent are lost on the way. */
let losing: number;

async function serve(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const path = String(input).replace(/^\/api/, "");
  const method = init?.method ?? "GET";
  const body = typeof init?.body === "string" ? (JSON.parse(init.body) as Record<string, unknown>) : undefined;
  if (path.startsWith("/calendar/reminders")) {
    const who = new Headers(init?.headers).get("X-Homebase-User");
    meant.push(who);
    if (who !== null && who !== cookie) return json({ detail: "Somebody else has signed in." }, 401);
  }
  if (method !== "GET" && path.startsWith("/calendar/")) {
    sent.push({ method, path, body });
    if (away || losing-- > 0) throw new TypeError("Load failed");
    if (path === "/calendar/settings") return json((settings = { ...settings, ...body }));
    if (path.startsWith("/calendar/reminders/seen")) {
      reminders = reminders.filter((each) => each.event.id !== body!.event || each.at > String(body!.at));
      return json({ seen: true });
    }
    return json(opened);
  }
  if (path === "/session")
    return json({
      setupNeeded: false, hostConfigured: true, calendar: true, chat: false, mail: false,
      user: { id: "u", username: "u", displayName: "Ada", isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null },
    });
  if (path.startsWith("/library")) return json({ rootPath: "/x", name: "x", hostRoot: null, canPickFolder: false });
  if (path.startsWith("/storage")) return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100, usersBytes: 0 });
  if (path.startsWith("/files")) return json({ path: "", entries: [], parent: null });
  if (path === "/uploads" || path === "/calendar/providers" || path === "/calendar/accounts") return json([]);
  if (path === "/calendar/settings") return away ? json({}, 503) : json(settings);
  if (path === "/calendar/calendars") return json([OWN]);
  if (path.startsWith("/calendar/reminders?")) return away ? Promise.reject(new TypeError("Load failed")) : json({ now: hostNow ?? new Date().toISOString(), reminders });
  if (path.startsWith("/calendar/events?")) return json({ cursor: 7, events: [opened], truncated: false });
  if (path.startsWith("/calendar/events/")) return json(opened);
  if (path.startsWith("/calendar/changes")) return new Promise<Response>(() => {});
  return json({});
}

const card = (title = "Dentist") => screen.findByRole("region", { name: `Reminder: ${title}` });
const noCard = () => expect(screen.queryByRole("region", { name: /^Reminder: / })).toBeNull();
const asked = (path: string) => sent.filter((each) => each.path.startsWith(path)).map((each) => each.body);
const panel = () => within(screen.getByRole("dialog"));
const type = (field: HTMLElement, value: string) => fireEvent.change(field, { target: { value } });
const back = () => act(async () => void document.dispatchEvent(new Event("visibilitychange")));

async function open(page?: string) {
  window.history.replaceState(null, "", "/");
  render(<App />);
  const button = await screen.findByRole("button", { name: page ?? "Calendar" });
  if (page) fireEvent.click(button);
}

/** A browser's own notifications, as a page makes them. */
class FakeNotification {
  static permission = "granted";
  static requestPermission = vi.fn(async () => "granted");
  static all: FakeNotification[] = [];
  onclick: (() => void) | null = null;
  closed = false;
  constructor(readonly title: string, readonly options: { body: string; tag: string }) {
    FakeNotification.all.push(this);
  }
  close() {
    this.closed = true;
  }
}

beforeEach(() => {
  vi.stubEnv("TZ", "America/Los_Angeles");
  vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-15T16:00:05Z") });
  vi.stubGlobal("fetch", vi.fn(serve));
  window.localStorage.clear();
  window.sessionStorage.clear();
  [sent, reminders, hostNow, away, losing, meant, cookie] = [[], [], null, false, 0, [], "u"];
  opened = whole();
  settings = { weekStart: "sunday", reminders: [10] };
  FakeNotification.all = [];
  FakeNotification.permission = "granted";
  FakeNotification.requestPermission.mockClear();
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
  vi.useRealTimers();
  vi.restoreAllMocks();
});

describe("a reminder that has come", () => {
  it("is shown over any page, until it's dismissed", async () => {
    reminders = [reminder("2026-12-14T16:30:00Z", {}, 1440), reminder("2026-12-15T16:00:00Z")];
    await open();
    const shown = within(await card());
    expect(shown.getByText("8:30 AM, in 30 minutes")).toBeInTheDocument();
    expect(shown.getByText("300 Grove St")).toBeInTheDocument();
    expect(screen.getAllByRole("button", { name: "My files" })[0]).toHaveAttribute("aria-current", "page");
    fireEvent.click(shown.getByRole("button", { name: "Dismiss" }));
    // The one before it goes with it.
    noCard();
    await waitFor(() => expect(asked("/calendar/reminders/seen")).toEqual([{ event: "10", at: "2026-12-15T16:00:00Z" }]));
  });

  it("opens its event, whatever page that's from", async () => {
    reminders = [reminder("2026-12-15T16:00:00Z")];
    await open();
    fireEvent.click(within(await card()).getByRole("button", { name: "Open" }));
    expect(await screen.findByRole("heading", { name: "Dentist" })).toBeInTheDocument();
    expect(await screen.findByText("30 minutes before")).toBeInTheDocument();
    expect(screen.getByText("1 day before")).toBeInTheDocument();
    noCard();
    expect(asked("/calendar/reminders/seen")).toHaveLength(1);
    // Shut, it isn't opened again.
    fireEvent.click(panel().getByRole("button", { name: "Close" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("opens an already seen reminder after the page starts again", async () => {
    window.sessionStorage.setItem("uncloud.place", JSON.stringify({ user: "u", view: "calendar", reminder: dentist() }));
    await open();
    expect(await screen.findByRole("heading", { name: "Dentist" })).toBeInTheDocument();
    expect(await screen.findByText("30 minutes before")).toBeInTheDocument();
    expect(asked("/calendar/reminders/seen")).toHaveLength(0);
    expect(window.sessionStorage.getItem("uncloud.place")).toBeNull();
  });

  it("doesn't reopen another person's reminder after the page starts again", async () => {
    window.sessionStorage.setItem("uncloud.place", JSON.stringify({ user: "other", view: "calendar", reminder: dentist() }));
    await open();
    expect(screen.getAllByRole("button", { name: "My files" })[0]).toHaveAttribute("aria-current", "page");
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(window.sessionStorage.getItem("uncloud.place")).toBeNull();
  });

  it("comes on time by the host's clock, with the host out of reach by then", async () => {
    // This computer is an hour slow, and it's two minutes off.
    hostNow = "2026-12-15T16:00:05Z";
    vi.setSystemTime(new Date("2026-12-15T15:00:05Z"));
    reminders = [reminder("2026-12-15T16:00:05.200Z")];
    await open();
    await waitFor(() => expect(vi.mocked(fetch).mock.calls.some(([input]) => String(input).startsWith("/api/calendar/reminders?"))).toBe(true));
    noCard();
    away = true;
    vi.setSystemTime(new Date("2026-12-15T15:00:06Z"));
    expect(within(await card()).getByText("8:30 AM, in 30 minutes")).toBeInTheDocument();
  });

  it("doesn't come back because the host didn't hear it was seen, which it's told again", async () => {
    reminders = [reminder("2026-12-15T16:00:00Z")];
    await open();
    const shown = within(await card());
    away = true;
    fireEvent.click(shown.getByRole("button", { name: "Dismiss" }));
    await waitFor(() => expect(asked("/calendar/reminders/seen")).toHaveLength(1));
    away = false;
    await back();
    await waitFor(() => expect(asked("/calendar/reminders/seen")).toHaveLength(2));
    noCard();
    expect(reminders).toEqual([]);
    // A later one of the same event does.
    reminders = [reminder("2026-12-15T16:00:04Z", {}, 29)];
    await back();
    expect(await card()).toBeInTheDocument();
  });

  it("comes again when the meeting it was of has been moved sooner by whoever booked it", async () => {
    const booked = { booking: true, title: "Coffee – Lee Park", start: "2026-12-15T18:00:00Z", end: "2026-12-15T19:00:00Z" };
    reminders = [reminder("2026-12-15T16:00:00Z", booked, 120)];
    await open();
    away = true;
    fireEvent.click(within(await card("Coffee – Lee Park")).getByRole("button", { name: "Dismiss" }));
    await waitFor(() => expect(asked("/calendar/reminders/seen")).toHaveLength(1));
    away = false;
    // An hour sooner: the host has forgotten that the other was seen, as it's of another time.
    reminders = [reminder("2026-12-15T15:00:00Z", { ...booked, start: "2026-12-15T17:00:00Z", end: "2026-12-15T18:00:00Z" }, 120)];
    await back();
    expect(within(await card("Coffee – Lee Park")).getByText("9:00 AM, in 1 hour")).toBeInTheDocument();
    expect(asked("/calendar/reminders/seen")).toHaveLength(1);
  });

  it("goes when it's been seen somewhere else", async () => {
    reminders = [reminder("2026-12-15T16:00:00Z"), reminder("2026-12-15T16:00:00Z", { id: "11", title: "Plumber" })];
    await open();
    await card("Plumber");
    reminders = [reminders[1]];
    await back();
    await waitFor(() => expect(screen.queryByRole("region", { name: "Reminder: Dentist" })).toBeNull());
    expect(await card("Plumber")).toBeInTheDocument();
  });

  it("is told of from outside the page while nobody's looking at it", async () => {
    vi.stubGlobal("Notification", FakeNotification);
    vi.spyOn(document, "hasFocus").mockReturnValue(false);
    vi.spyOn(window, "focus").mockImplementation(() => {});
    reminders = [reminder("2026-12-15T16:00:00Z"), reminder("2026-12-15T16:00:00Z", { id: "11", title: null, location: null })];
    await open();
    await card();
    await waitFor(() => expect(FakeNotification.all).toHaveLength(2));
    expect(FakeNotification.all.map(({ title, options }) => [title, options.body])).toEqual([["Dentist", "8:30 AM, in 30 minutes\n300 Grove St"], ["No title", "8:30 AM, in 30 minutes"]]);
    // Once each, however often it's asked about.
    await back();
    await act(() => new Promise((resolve) => setTimeout(resolve, 800)));
    expect(FakeNotification.all).toHaveLength(2);
    fireEvent.click(within(await card("No title")).getByRole("button", { name: "Dismiss" }));
    expect(FakeNotification.all.map((each) => each.closed)).toEqual([false, true]);
    act(() => FakeNotification.all[0].onclick!());
    expect(window.focus).toHaveBeenCalled();
    expect(await screen.findByRole("heading", { name: "Dentist" })).toBeInTheDocument();
  });

  it("is only in the page for somebody looking at it, or whose browser won't", async () => {
    vi.stubGlobal("Notification", FakeNotification);
    const focused = vi.spyOn(document, "hasFocus").mockReturnValue(true);
    reminders = [reminder("2026-12-15T16:00:00Z")];
    await open();
    await card();
    focused.mockReturnValue(false);
    FakeNotification.permission = "denied";
    reminders = [...reminders, reminder("2026-12-15T16:00:00Z", { id: "11", title: "Plumber" })];
    await back();
    await card("Plumber");
    await act(() => new Promise((resolve) => setTimeout(resolve, 800)));
    expect(FakeNotification.all).toEqual([]);
  });

  it("is nobody else's: a tab whose browser has somebody new signed in says and shows nothing of theirs", async () => {
    reminders = [reminder("2026-12-15T16:00:00Z")];
    await open();
    fireEvent.click(within(await card()).getByRole("button", { name: "Dismiss" }));
    await waitFor(() => expect(asked("/calendar/reminders/seen")).toHaveLength(1));
    // Another tab signs somebody else in. Their first event has the same number.
    cookie = "b";
    reminders = [reminder("2026-12-15T16:00:00Z", { title: "Theirs" })];
    await back();
    expect(await screen.findByLabelText("Username")).toBeInTheDocument();
    noCard();
    expect(asked("/calendar/reminders/seen")).toHaveLength(1);
    expect(new Set(meant)).toEqual(new Set(["u"]));
  });

  it("leaves nothing up beside the page once somebody has signed out", async () => {
    vi.stubGlobal("Notification", FakeNotification);
    vi.spyOn(document, "hasFocus").mockReturnValue(false);
    reminders = [reminder("2026-12-15T16:00:00Z")];
    await open();
    await card();
    await waitFor(() => expect(FakeNotification.all).toHaveLength(1));
    cookie = "b";
    await back();
    await screen.findByLabelText("Username");
    await waitFor(() => expect(FakeNotification.all.map(({ closed, onclick }) => [closed, onclick])).toEqual([[true, null]]));
  });

  it("is on top of a dialog, and waits for what's being typed there", async () => {
    vi.stubGlobal("Notification", FakeNotification);
    vi.spyOn(window, "focus").mockImplementation(() => {});
    const focused = vi.spyOn(document, "hasFocus").mockReturnValue(true);
    await open("Calendar");
    fireEvent.click(await screen.findByRole("button", { name: "New event" }));
    type(await panel().findByLabelText("Title"), "Half typed");
    focused.mockReturnValue(false);
    reminders = [reminder("2026-12-15T16:00:00Z")];
    await back();
    await waitFor(() => expect(panel().getByRole("region", { name: "Reminder: Dentist" })).toBeInTheDocument());
    const shown = within(panel().getByRole("region", { name: "Reminder: Dentist" }));
    expect(shown.queryByRole("button", { name: "Open" })).toBeNull();
    await waitFor(() => expect(FakeNotification.all).toHaveLength(1));
    act(() => FakeNotification.all[0].onclick!());
    expect(window.focus).toHaveBeenCalled();
    expect(panel().getByLabelText("Title")).toHaveValue("Half typed");
    expect(sent).toEqual([]);
    // Shut, it's beside the page again, and can be opened.
    fireEvent.click(panel().getByRole("button", { name: "Cancel" }));
    expect(await within(await card()).findByRole("button", { name: "Open" })).toBeInTheDocument();
  });

  it("keeps a quick-event draft when a reminder arrives or its notification is clicked", async () => {
    vi.stubGlobal("Notification", FakeNotification);
    vi.spyOn(window, "focus").mockImplementation(() => {});
    const focused = vi.spyOn(document, "hasFocus").mockReturnValue(true);
    await open("Calendar");
    const day = await screen.findByRole("group", { name: "Wednesday, December 16" });
    fireEvent.click(day, { clientY: 14 * 48 + 3 });
    const draft = within(screen.getByRole("form", { name: "New event" }));
    type(draft.getByLabelText("Title"), "Half typed");
    type(draft.getByLabelText("Starts"), "15:30");

    focused.mockReturnValue(false);
    reminders = [reminder("2026-12-15T16:00:00Z")];
    await back();
    expect(within(await card()).queryByRole("button", { name: "Open" })).toBeNull();
    await waitFor(() => expect(FakeNotification.all).toHaveLength(1));
    act(() => FakeNotification.all[0].onclick!());
    expect(window.focus).toHaveBeenCalled();
    expect(draft.getByLabelText("Title")).toHaveValue("Half typed");
    expect(draft.getByLabelText("Starts")).toHaveValue("15:30");
    expect(asked("/calendar/reminders/seen")).toHaveLength(0);

    fireEvent.click(draft.getByRole("button", { name: "Close" }));
    fireEvent.click(await within(await card()).findByRole("button", { name: "Open" }));
    expect(await screen.findByRole("heading", { name: "Dentist" })).toBeInTheDocument();
  });

  it("comes after a sleep though the host is out of reach", async () => {
    reminders = [reminder("2026-12-15T16:55:00Z", { start: "2026-12-15T17:00:00Z", end: "2026-12-15T18:00:00Z" })];
    await open();
    await waitFor(() => expect(meant.length).toBeGreaterThan(0));
    noCard();
    away = true;
    vi.setSystemTime(new Date("2026-12-15T16:56:00Z"));
    await back();
    expect(within(await card()).getByText("9:00 AM, in 4 minutes")).toBeInTheDocument();
  });

  it("is told of by one tab, and gone from all of them once it's seen in any", async () => {
    vi.stubGlobal("Notification", FakeNotification);
    vi.spyOn(document, "hasFocus").mockReturnValue(false);
    const other = new BroadcastChannel("uncloud.reminders");
    const heard: unknown[] = [];
    other.onmessage = ({ data }) => heard.push(data);
    try {
      reminders = [reminder("2026-12-15T16:00:00Z"), reminder("2026-12-15T16:00:00Z", { id: "11", title: "Plumber" })];
      await open();
      await card();
      // One in front has the first. Somebody else's tab says nothing to this one.
      other.postMessage({ who: "u", shown: "10 2026-12-15T16:00:00Z" });
      other.postMessage({ who: "b", shown: "11 2026-12-15T16:00:00Z" });
      other.postMessage({ who: "b", seen: { time: "10 2026-12-15T16:30:00Z", at: Date.parse("2026-12-15T16:00:00Z") } });
      await waitFor(() => expect(FakeNotification.all.map(({ title }) => title)).toEqual(["Plumber"]));
      await card();
      other.postMessage({ who: "u", seen: { time: "11 2026-12-15T16:30:00Z", at: Date.parse("2026-12-15T16:00:00Z") } });
      await waitFor(() => expect(screen.queryByRole("region", { name: "Reminder: Plumber" })).toBeNull());
      // Taken down once the card has gone, which can be a moment after.
      await waitFor(() => expect(FakeNotification.all[0].closed).toBe(true));
      // The tab it was seen in tells the host.
      expect(sent).toEqual([]);
      fireEvent.click(within(await card()).getByRole("button", { name: "Dismiss" }));
      await waitFor(() => expect(heard).toEqual([{ who: "u", seen: { time: "10 2026-12-15T16:30:00Z", at: Date.parse("2026-12-15T16:00:00Z") } }]));
    } finally {
      other.close();
    }
  });

  it("gives the keyboard back to the next one, and then to where it was", async () => {
    reminders = [reminder("2026-12-15T16:00:00Z"), reminder("2026-12-15T16:00:00Z", { id: "11", title: "Plumber" })];
    await open();
    await card("Plumber");
    const files = screen.getAllByRole("button", { name: "My files" })[0];
    files.focus();
    const dismiss = (title: string) => within(screen.getByRole("region", { name: `Reminder: ${title}` })).getByRole("button", { name: "Dismiss" });
    dismiss("Dentist").focus();
    fireEvent.click(dismiss("Dentist"));
    expect(dismiss("Plumber")).toHaveFocus();
    fireEvent.click(dismiss("Plumber"));
    expect(files).toHaveFocus();
  });
});

describe("choosing how long before", () => {
  const choose = (name: string, value: string) => type(panel().getByLabelText(name), value);
  async function make() {
    await open("Calendar");
    fireEvent.click(await screen.findByRole("button", { name: "New event" }));
    await screen.findByRole("dialog");
  }
  const save = async () => {
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  };

  it("starts as new events usually do, and can be several, none, or one of somebody's own", async () => {
    settings = { weekStart: "sunday", reminders: [30] };
    await make();
    expect(panel().getByLabelText("Reminder")).toHaveDisplayValue("30 minutes before");
    fireEvent.click(panel().getByRole("button", { name: "Add another" }));
    expect(panel().getByLabelText("Reminder 2")).toHaveDisplayValue("1 day before");
    fireEvent.click(panel().getByRole("button", { name: "Add another" }));
    choose("Reminder 3", "own");
    type(panel().getByLabelText("How many for reminder 3"), "3");
    type(panel().getByLabelText("Minutes, hours, days or weeks for reminder 3"), "hours");
    // What was said in one stays with it when another is taken out.
    fireEvent.click(panel().getByRole("button", { name: "Remove reminder 1" }));
    expect(panel().getByLabelText("Reminder 2")).toHaveDisplayValue("Custom…");
    expect(panel().getByLabelText("How many for reminder 2")).toHaveValue(3);
    await save();
    expect(asked("/calendar/events?")[0]).toMatchObject({ reminders: [180, 1440] });
  });

  it("can be none", async () => {
    await make();
    choose("Reminder", "none");
    expect(panel().queryByRole("button", { name: "Add another" })).toBeNull();
    await save();
    expect(asked("/calendar/events?")[0]).toMatchObject({ reminders: [] });
  });

  it("is in the morning for an all-day event, and as it was when it's no longer one", async () => {
    await make();
    choose("Reminder", "60");
    fireEvent.click(panel().getByRole("button", { name: "Add another" }));
    const days = panel().getByLabelText("All day");
    fireEvent.click(days);
    expect(panel().getByLabelText("Reminder 1")).toHaveDisplayValue("On the day, 9:00 AM");
    expect(panel().getByLabelText("Reminder 2")).toHaveDisplayValue("1 day before, 9:00 AM");
    fireEvent.click(days);
    expect(panel().getByLabelText("Reminder 1")).toHaveDisplayValue("1 hour before");
    fireEvent.click(days);
    choose("Reminder 1", "own");
    type(panel().getByLabelText("How many for reminder 1"), "3");
    type(panel().getByLabelText("At for reminder 1"), "18:30");
    await save();
    expect(asked("/calendar/events?")[0]).toMatchObject({ allDay: true, reminders: [900, 3 * 1440 - (18 * 60 + 30)] });
  });

  it("is all that's sent when it's all that's changed", async () => {
    await open("Calendar");
    fireEvent.click(await screen.findByRole("button", { name: /Dentist/ }));
    fireEvent.click(await panel().findByRole("button", { name: "Edit" }));
    expect(panel().getByLabelText("Reminder 1")).toHaveDisplayValue("30 minutes before");
    choose("Reminder 2", "none");
    await save();
    expect(sent).toEqual([{ method: "PATCH", path: "/calendar/events/10?zone=America%2FLos_Angeles", body: { reminders: [30], which: "all", version: "v1" } }]);
  });

  it("has the browser ask whether Uncloud may, once there's something to say, and only on a computer", async () => {
    vi.stubGlobal("Notification", FakeNotification);
    vi.stubGlobal("isSecureContext", true);
    let computer = false;
    vi.stubGlobal("matchMedia", (query: string) => ({ matches: query === "(hover: hover)" && computer, addEventListener() {}, removeEventListener() {} }));
    FakeNotification.permission = "default";
    await make();
    await save();
    expect(FakeNotification.requestPermission).not.toHaveBeenCalled();
    computer = true;
    for (const [value, times] of [["none", 0], ["5", 1]] as const) {
      fireEvent.click(screen.getByRole("button", { name: "New event" }));
      await screen.findByRole("dialog");
      choose("Reminder", value);
      await save();
      expect(FakeNotification.requestPermission).toHaveBeenCalledTimes(times);
    }
  });

  it("is chosen for new events under Accounts, beside the day weeks start on", async () => {
    await open("Accounts");
    const usual = await screen.findByLabelText("Remind me about new events");
    expect(usual).toHaveDisplayValue("10 minutes before");
    type(usual, "none");
    type(usual, "1440");
    await waitFor(() => expect(asked("/calendar/settings")).toEqual([{ reminders: [] }, { reminders: [1440] }]));
    expect(usual).toHaveDisplayValue("1 day before");
    // One that isn't kept is put back, and said.
    away = true;
    type(usual, "0");
    expect(await screen.findByRole("alert")).toHaveTextContent("Couldn’t save that. Choose it again.");
    expect(usual).toHaveDisplayValue("1 day before");
    // And the next event has it.
    away = false;
    fireEvent.click(screen.getByRole("button", { name: "Calendar" }));
    fireEvent.click(await screen.findByRole("button", { name: "New event" }));
    expect(panel().getByLabelText("Reminder")).toHaveDisplayValue("1 day before");
  });
});

describe("what's chosen at once", () => {
  it("is all kept, though the first of it is lost on the way", async () => {
    await open("Accounts");
    const usual = await screen.findByLabelText("Remind me about new events");
    losing = 1;
    type(usual, "60");
    fireEvent.click(screen.getByRole("button", { name: "Monday" }));
    await waitFor(() => expect(asked("/calendar/settings")).toEqual([{ reminders: [60] }, { reminders: [60], weekStart: "monday" }]));
    expect(settings).toEqual({ reminders: [60], weekStart: "monday" });
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it.each([200, 503])("keeps a failed choice when another arrives during a recovery read (%i)", async (status) => {
    await open("Accounts");
    const usual = await screen.findByLabelText("Remind me about new events");
    let answer!: (response: Response) => void;
    const reading = new Promise<Response>((resolve) => { answer = resolve; });
    const fetch = vi.mocked(globalThis.fetch);
    fetch.mockImplementation((input, init) =>
      String(input) === "/api/calendar/settings" && (init?.method ?? "GET") === "GET" ? reading : serve(input, init));
    const before = fetch.mock.calls.length;
    losing = 1;
    type(usual, "60");
    await waitFor(() => expect(fetch.mock.calls.slice(before).some(([input, init]) =>
      String(input) === "/api/calendar/settings" && (init?.method ?? "GET") === "GET")).toBe(true));

    fireEvent.click(screen.getByRole("button", { name: "Monday" }));
    await act(async () => answer(json(settings, status)));
    await waitFor(() => expect(settings).toEqual({ reminders: [60], weekStart: "monday" }));
    expect(asked("/calendar/settings")).toEqual([{ reminders: [60] }, { reminders: [60], weekStart: "monday" }]);
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("is put back, and said, when the host can't be reached to keep it, and nothing else with it", async () => {
    settings = { weekStart: "monday", reminders: [10] };
    await open("Accounts");
    const usual = await screen.findByLabelText("Remind me about new events");
    away = true;
    type(usual, "own");
    type(screen.getByLabelText("How many"), "45");
    expect(await screen.findByRole("alert")).toHaveTextContent("Couldn’t save that. Choose it again.");
    expect(screen.getByLabelText("How many")).toHaveValue(10);
    expect(screen.getByRole("button", { name: "Monday" })).toHaveAttribute("aria-pressed", "true");
    // Back in reach, it's still not what was chosen, so that's still said.
    away = false;
    const before = vi.mocked(fetch).mock.calls.length;
    await waitFor(() => expect(vi.mocked(fetch).mock.calls.slice(before).some(([input]) => String(input) === "/api/calendar/settings")).toBe(true), { timeout: 10_000 });
    await act(async () => {});
    expect(screen.getByRole("alert")).toHaveTextContent("Couldn’t save that. Choose it again.");
    type(screen.getByLabelText("How many"), "45");
    await waitFor(() => expect(settings.reminders).toEqual([45]));
    expect(screen.queryByRole("alert")).toBeNull();
  }, 15_000);

  it("is left to the host when there's no knowing what's usual", async () => {
    settings = { weekStart: "sunday" };
    await open("Accounts");
    await screen.findByRole("region", { name: "Uncloud" });
    expect(screen.queryByLabelText("Remind me about new events")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Calendar" }));
    fireEvent.click(await screen.findByRole("button", { name: "New event" }));
    expect(panel().getByLabelText("Reminder")).toHaveDisplayValue("As usual");
    fireEvent.click(panel().getByLabelText("All day"));
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(asked("/calendar/events?")).toHaveLength(1));
    expect(asked("/calendar/events?")[0]).not.toHaveProperty("reminders");
  });
});

describe("the words", () => {
  beforeEach(() => void vi.stubEnv("TZ", "America/Los_Angeles"));

  it("say how long before", () => {
    expect([0, 1, 5, 60, 90, 120, 1440, 2880, 10080, 20160].map((minutes) => reminderWords(minutes, false))).toEqual([
      "When it starts", "1 minute before", "5 minutes before", "1 hour before", "90 minutes before", "2 hours before", "1 day before", "2 days before", "1 week before", "2 weeks before",
    ]);
    expect([-540, 0, 900, 360, 9540].map((minutes) => reminderWords(minutes, true))).toEqual([
      "On the day, 9:00 AM", "On the day, 12:00 AM", "1 day before, 9:00 AM", "1 day before, 6:00 PM", "1 week before, 9:00 AM",
    ]);
  });

  it("say when it is", () => {
    const now = new Date("2026-12-15T16:00:00Z");
    const at = (start: string, fields: Partial<CalendarEvent> = {}) => comingWords(dentist({ start, ...fields }), now);
    expect(at("2026-12-15T16:30:00Z")).toBe("8:30 AM, in 30 minutes");
    expect(at("2026-12-15T16:01:00Z")).toBe("8:01 AM, in 1 minute");
    expect(at("2026-12-15T16:00:10Z")).toBe("8:00 AM, now");
    expect(at("2026-12-15T15:15:00Z")).toBe("7:15 AM, started 45 minutes ago");
    expect(at("2026-12-15T19:05:00Z")).toBe("11:05 AM, in 3 hours 5 minutes");
    expect(at("2026-12-16T16:30:00Z")).toBe("Tomorrow, 8:30 AM");
    expect(at("2026-12-22T16:00:00Z")).toBe("Tuesday, December 22, 8:00 AM");
    expect(comingWords(dentist({ start: "2026-12-16T08:10:00Z" }), new Date("2026-12-16T07:55:00Z"))).toBe("Tomorrow, 12:10 AM, in 15 minutes");
    expect(["2026-12-14", "2026-12-15", "2026-12-16", "2026-12-18"].map((start) => at(start, { allDay: true, end: "2026-12-19" }))).toEqual(["Today", "Today", "Tomorrow", "Friday, December 18"]);
    expect(["300 Grove St", "https://meet.google.com/abc-defg-hij?authuser=ada%40example.com", null].map((location) => whereWords(dentist({ location })))).toEqual(["300 Grove St", "meet.google.com", null]);
  });

  it("are of what's due, the last of each event's that isn't over", () => {
    const now = Date.parse("2026-12-15T17:00:00Z");
    const all = [
      reminder("2026-12-14T16:30:00Z"), reminder("2026-12-15T16:00:00Z"), reminder("2026-12-15T17:20:00Z"),
      reminder("2026-12-15T16:40:00Z", { id: "over", end: "2026-12-15T17:00:00Z" }),
      reminder("2026-12-15T16:50:00Z", { id: "day", allDay: true, start: "2026-12-15", end: "2026-12-16" }),
    ];
    const { due, next } = dueAt(all, now);
    expect(due.map(({ event, at }) => [event.id, at])).toEqual([["day", "2026-12-15T16:50:00Z"], ["10", "2026-12-15T16:00:00Z"]]);
    expect(next).toBe(Date.parse("2026-12-15T17:20:00Z"));
  });

  it("are of as many days before when an event becomes all day, and the other way", () => {
    expect(remindersFor(true, [0, 30, 1440, 3000])).toEqual([-540, 900, 2340]);
    expect(remindersFor(false, [-540, 900, 360])).toEqual([10, 1440]);
  });
});

describe("a to-do's reminder", () => {
  const todo = (fields: Partial<Todo> = {}): Todo => ({
    id: "a1", text: "Call the plumber", done: false, doneAt: null, day: "2026-12-15", time: "08:00", repeat: null, turn: null, next: null,
    path: "To-dos/House.html", list: "House", note: null, line: 0, ...fields,
  });
  const at8 = "2026-12-15T16:00:00Z";
  let todos: { todo: Todo; at: string; where: string | null }[];
  let seen: unknown[];
  let calendar: boolean;

  beforeEach(() => {
    [todos, seen, calendar] = [[{ todo: todo(), at: at8, where: "House" }], [], true];
    vi.stubGlobal(
      "fetch",
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const path = String(input).replace(/^\/api/, "");
        if (path.startsWith("/notes/reminders/seen")) {
          seen.push(JSON.parse(String(init!.body)));
          todos = [];
          return json({ seen: true });
        }
        if (path.startsWith("/notes/reminders?")) return away ? Promise.reject(new TypeError("Load failed")) : json({ now: new Date().toISOString(), reminders: todos });
        if (path.startsWith("/notes/todos")) return json({ todos: [], lists: [], archived: [], reading: 0 });
        if (path === "/session") {
          const session = await (await serve(input, init)).json();
          return json({ ...session, calendar });
        }
        return serve(input, init);
      }),
    );
  });
  const start = async () => {
    window.history.replaceState(null, "", "/");
    render(<App />);
    await screen.findByRole("button", { name: "To-dos" });
  };

  it("comes at its time over any page, for somebody without Calendar too, and is gone once it's dismissed", async () => {
    calendar = false;
    await start();
    const shown = within(await card("Call the plumber"));
    expect(shown.getByText("8 AM")).toBeInTheDocument();
    expect(shown.getByText("House")).toBeInTheDocument();
    fireEvent.click(shown.getByRole("button", { name: "Dismiss" }));
    noCard();
    await waitFor(() => expect(seen).toEqual([{ id: "a1", day: "2026-12-15", time: "08:00" }]));
    // Nothing is asked of a calendar they haven't got.
    expect(meant).toEqual([]);
  });

  it("opens To-dos", async () => {
    await start();
    fireEvent.click(within(await card("Call the plumber")).getByRole("button", { name: "Open" }));
    expect(await screen.findByRole("heading", { name: "To-dos" })).toBeInTheDocument();
    expect(seen).toHaveLength(1);
  });

  it("is beside an event's, and stays when only one of the two can be asked for", async () => {
    reminders = [reminder("2026-12-15T16:00:00Z")];
    await start();
    await card("Call the plumber");
    await card();
    away = true;
    await back();
    await card("Call the plumber");
    await card();
    away = false;
    reminders = [];
    await back();
    await waitFor(() => expect(screen.queryByRole("region", { name: "Reminder: Dentist" })).toBeNull());
    await card("Call the plumber");
  });

  it.each(["notes", "calendar"])("shows the other kind while the %s endpoint is stuck", async (stuck) => {
    reminders = [reminder("2026-12-15T16:00:00Z")];
    const previous = vi.mocked(fetch).getMockImplementation()!;
    vi.mocked(fetch).mockImplementation((input, init) => {
      if (String(input).startsWith(`/api/${stuck}/reminders?`)) return new Promise<Response>(() => {});
      return previous(input, init);
    });
    await start();
    await card(stuck === "notes" ? "Dentist" : "Call the plumber");
    expect(screen.queryByRole("region", { name: `Reminder: ${stuck === "notes" ? "Call the plumber" : "Dentist"}` })).toBeNull();
  });

  it("goes as soon as it's done", async () => {
    await start();
    await card("Call the plumber");
    todos = [];
    await act(async () => void todosChanged.dispatchEvent(new Event("change")));
    await waitFor(noCard);
  });

  it("is told of from outside the page, with its time and its list", async () => {
    vi.stubGlobal("Notification", FakeNotification);
    vi.spyOn(document, "hasFocus").mockReturnValue(false);
    await start();
    await waitFor(() => expect(FakeNotification.all).toHaveLength(1), { timeout: 3000 });
    expect(FakeNotification.all[0]).toMatchObject({ title: "Call the plumber", options: { body: "8 AM\nHouse" } });
  });

  it("is over with its day", () => {
    const late = ofTodo({ todo: todo(), at: at8, where: null });
    expect(dueAt([late], Date.parse("2026-12-16T07:59:00Z")).due).toEqual([late]);
    expect(dueAt([late], Date.parse("2026-12-16T08:00:00Z")).due).toEqual([]);
  });
});

describe("looking at Calendar, Mail or Chat", () => {
  it("is said as it's opened and as it's left, for the number on the person's phone", async () => {
    const looked: unknown[] = [];
    const whose: (string | null)[] = [];
    vi.stubGlobal(
      "fetch",
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        if (String(input) === "/api/badge/looked") {
          looked.push(JSON.parse(String(init!.body)));
          whose.push(new Headers(init!.headers).get("X-Homebase-User"));
        }
        return serve(input, init);
      }),
    );
    await open("Calendar");
    await waitFor(() => expect(looked).toEqual([{ section: "calendar" }]));
    fireEvent.click(screen.getByRole("button", { name: "To-dos" }));
    await waitFor(() => expect(looked).toEqual([{ section: "calendar" }, { section: "calendar" }]));
    // Another tab can have signed somebody else in by the time it's left, whose number it isn't.
    cleanup();
    expect(whose).toEqual(["u", "u"]);
  });
});
