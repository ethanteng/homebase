import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import { GuestsField } from "./CalendarGuests";
import type { CalendarAccount, CalendarEvent, CalendarEventWhole, CalendarGroup, CalendarView } from "./calendarApi";
import { draftAt, draftBody, draftChanges, draftOf, draftOn, draftProblem, draftSlot, repeatsOtherwise, startingAt } from "./calendarDraft";

/**
 * The person's own Uncloud calendar in the web app (docs/calendar.md, Uncloud's own calendar): making an event where
 * somebody clicked or with all there is to one, changing and deleting it, and where the calendar itself is among the rest.
 */

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const view = (id: number, account: string, name: string, color: string, fields: Partial<CalendarView> = {}): CalendarView => ({
  id, account, name, shown: true, busy: true, color, owned: true, writable: true, main: true, checkedAt: null, problem: null, ...fields,
});
const OWN: CalendarGroup = { id: "uncloud", address: "", name: null, provider: "uncloud", providerName: "Uncloud", calendars: [view(1, "uncloud", "Uncloud", "blue")] };
const ICLOUD: CalendarGroup = { id: "a1", address: "ada@icloud.com", name: null, provider: "icloud", providerName: "iCloud Calendar", calendars: [view(2, "a1", "Family", "green")] };
const ACCOUNT: CalendarAccount = {
  id: "a1", address: "ada@icloud.com", name: null, provider: "icloud", providerName: "iCloud Calendar", kind: "caldav", addedAt: "2026-12-01T00:00:00Z",
  copy: { state: "current", events: 3, problem: null, checkedAt: null },
};
const event = (fields: Partial<CalendarEventWhole> = {}): CalendarEventWhole => ({
  id: "10", calendar: 1, title: "Dentist", allDay: false, start: "2026-12-15T16:30:00Z", end: "2026-12-15T17:30:00Z", timeZone: "America/Los_Angeles",
  location: "300 Grove St", busy: true, tentative: false, answer: null, repeating: false, booking: false, video: null,
  notes: { html: "Bring the form.", text: "Bring the form." }, guests: [], link: null, canAnswer: false, booked: null, repeat: null, canEdit: true, version: "v1", ...fields,
});

interface Sent {
  method: string;
  path: string;
  body?: Record<string, unknown>;
}
let accounts: CalendarAccount[];
let groups: CalendarGroup[];
let events: CalendarEventWhole[];
let sent: Sent[];
let refusal: { detail: string; status: number } | null;
/** What new events were first sent as, which is what they stay when they're sent again; and whether the answer gets lost. */
let made: Map<unknown, CalendarEventWhole>;
let lost: boolean;

const keep = (body: Record<string, unknown>) => {
  const moment = (time: unknown) => new Date(`${String(time)}:00`).toISOString();
  return event({
    id: "20", title: (body.title as string) || null, location: null, notes: null, start: moment(body.start), end: moment(body.end), repeat: (body.repeat as string) || null, version: "v1",
  });
};

async function serve(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const path = String(input).replace(/^\/api/, "");
  const method = init?.method ?? "GET";
  const body = typeof init?.body === "string" ? (JSON.parse(init.body) as Record<string, unknown>) : undefined;
  if (method !== "GET" && path.startsWith("/calendar/")) {
    sent.push({ method, path, body });
    if (refusal) return json({ detail: refusal.detail }, refusal.status);
    if (path.startsWith("/calendar/calendars/")) {
      groups = groups.map((group) => ({ ...group, calendars: group.calendars.map((each) => (path.endsWith(`/${each.id}`) ? { ...each, ...body } : each)) }));
      return json(groups.flatMap((group) => group.calendars).find((each) => path.endsWith(`/${each.id}`)));
    }
    if (method === "POST" && path.startsWith("/calendar/events?")) {
      if (!made.has(body!.id)) made.set(body!.id, keep(body!));
      if (lost) throw new TypeError("Load failed");
      return json(made.get(body!.id));
    }
    return json(event());
  }
  if (path === "/session")
    return json({
      setupNeeded: false, hostConfigured: true, calendar: true, chat: false, mail: false,
      user: { id: "u", username: "u", displayName: "Ada", isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null },
    });
  if (path.startsWith("/library")) return json({ rootPath: "/x", name: "x", hostRoot: null, canPickFolder: false });
  if (path.startsWith("/storage")) return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100, usersBytes: 0 });
  if (path.startsWith("/files")) return json({ path: "", entries: [], parent: null });
  if (path === "/uploads" || path === "/calendar/providers") return json([]);
  if (path === "/calendar/settings") return json({ weekStart: "sunday" });
  if (path === "/calendar/accounts") return json(accounts);
  if (path === "/calendar/calendars") return json(groups);
  if (path.startsWith("/calendar/events?")) return json({ cursor: 7, events: events satisfies CalendarEvent[], truncated: false });
  if (path.startsWith("/calendar/events/")) return json(events.find((each) => path.startsWith(`/calendar/events/${each.id}?`)));
  if (path.startsWith("/calendar/changes")) return new Promise<Response>(() => {});
  return json({});
}

const main = () => within(screen.getByRole("main"));
const panel = () => within(screen.getByRole("dialog"));
const quick = () => within(screen.getByRole("form", { name: "New event" }));
const type = (field: HTMLElement, value: string) => fireEvent.change(field, { target: { value } });

async function open(page = "Calendar") {
  window.history.replaceState(null, "", "/");
  render(<App />);
  fireEvent.click(await screen.findByRole("button", { name: page }));
  if (page === "Calendar") await main().findByRole("group", { name: "View" });
}

/** Clicks so many hours into a day, where nothing is on. The test browser lays nothing out, so a day starts at the top. */
function clickAt(day: string, hour: number) {
  fireEvent.click(main().getByRole("group", { name: day }), { clientY: hour * 48 + 3 });
}

beforeEach(() => {
  vi.stubEnv("TZ", "America/Los_Angeles");
  vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-14T18:12:00Z") });
  vi.stubGlobal("fetch", vi.fn(serve));
  window.localStorage.clear();
  accounts = [ACCOUNT];
  groups = [OWN, ICLOUD];
  events = [];
  sent = [];
  refusal = null;
  made = new Map();
  lost = false;
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
  vi.useRealTimers();
  vi.restoreAllMocks();
});

it("never adds a guest offered for the previous query", async () => {
  vi.stubGlobal("fetch", vi.fn(async (path: string) => {
    if (path.endsWith("?q=da")) return json([{ email: "dana@example.test", name: "Dana" }]);
    return json([{ email: "eli@example.test", name: "Eli" }]);
  }));
  const change = vi.fn();
  render(<GuestsField guests={[]} senders={null} onChange={change} />);
  const input = screen.getByRole("combobox", { name: "Guests" });
  type(input, "da");
  await screen.findByRole("option", { name: /Dana/ });

  type(input, "el");
  expect(screen.queryByRole("option", { name: /Dana/ })).toBeNull();
  fireEvent.keyDown(input, { key: "Enter" });
  fireEvent.keyDown(input, { key: "Tab" });
  expect(change).not.toHaveBeenCalled();

  await screen.findByRole("option", { name: /Eli/ });
  fireEvent.keyDown(input, { key: "Enter" });
  expect(change).toHaveBeenCalledWith([{ email: "eli@example.test", name: "Eli" }]);
});

describe("a new event", () => {
  it("is made where somebody clicked, an hour long, from its title alone", async () => {
    await open();
    clickAt("Wednesday, December 16", 14.4);
    expect(quick().getByText("Wednesday, December 16")).toBeInTheDocument();
    expect(quick().getByLabelText("Starts")).toHaveValue("14:00");
    expect(quick().getByLabelText("Ends")).toHaveValue("15:00");
    type(quick().getByLabelText("Title"), "Pick up the tree");
    // Moved on, it's as long as it was.
    type(quick().getByLabelText("Starts"), "15:30");
    expect(quick().getByLabelText("Ends")).toHaveValue("16:30");
    fireEvent.click(quick().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(screen.queryByRole("form", { name: "New event" })).toBeNull());
    expect(sent).toEqual([
      {
        method: "POST", path: "/calendar/events?zone=America%2FLos_Angeles",
        body: {
          id: expect.stringMatching(/^[0-9a-f]{32}$/) as string, title: "Pick up the tree", location: "", notes: "", busy: true, repeat: "", allDay: false,
          start: "2026-12-16T15:30", end: "2026-12-16T16:30", zone: "America/Los_Angeles",
        },
      },
    ]);
  });

  it("is the same one when it's sent again after something went wrong", async () => {
    await open();
    clickAt("Wednesday, December 16", 9);
    refusal = { detail: "There isn’t room on your Uncloud’s drive for this.", status: 507 };
    fireEvent.click(quick().getByRole("button", { name: "Save" }));
    expect(await quick().findByRole("alert")).toHaveTextContent("isn’t room");
    refusal = null;
    fireEvent.click(quick().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(screen.queryByRole("form", { name: "New event" })).toBeNull());
    expect(sent).toHaveLength(2);
    expect(sent[0].body!.id).toBe(sent[1].body!.id);
  });

  it("has what's been changed since when its answer was lost, rather than two or the first of them", async () => {
    await open();
    clickAt("Wednesday, December 16", 9);
    type(quick().getByLabelText("Title"), "Recitle");
    lost = true;
    fireEvent.click(quick().getByRole("button", { name: "Save" }));
    await quick().findByRole("alert");
    lost = false;
    type(quick().getByLabelText("Title"), "Recital");
    fireEvent.click(quick().getByRole("button", { name: "More options" }));
    type(panel().getByLabelText("Starts at"), "10:00");
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(sent.map(({ method, path }) => `${method} ${path.split("?")[0]}`)).toEqual(["POST /calendar/events", "POST /calendar/events", "PATCH /calendar/events/20"]);
    expect(sent[1].body!.id).toBe(sent[0].body!.id);
    expect(sent[2].body).toEqual({ title: "Recital", allDay: false, start: "2026-12-16T10:00", end: "2026-12-16T11:00", zone: "America/Los_Angeles", which: "all", version: "v1" });
  });

  it.each([
    { revised: false, explanation: "keeps another tab’s edit when the draft stayed the same" },
    { revised: true, explanation: "reports another tab’s edit when the same field was changed" },
  ])("$explanation after a lost create response", async ({ revised }) => {
    await open();
    clickAt("Wednesday, December 16", 9);
    type(quick().getByLabelText("Title"), "Recital");
    lost = true;
    fireEvent.click(quick().getByRole("button", { name: "Save" }));
    await quick().findByRole("alert");

    lost = false;
    const id = sent[0].body!.id;
    made.set(id, { ...made.get(id)!, title: "Concert", version: "v2" });
    if (revised) type(quick().getByLabelText("Title"), "Rehearsal");
    fireEvent.click(quick().getByRole("button", { name: "Save" }));

    if (revised) {
      expect(await quick().findByRole("alert")).toHaveTextContent("This event has changed");
      expect(quick().getByLabelText("Title")).toHaveValue("Rehearsal");
    } else {
      await waitFor(() => expect(screen.queryByRole("form", { name: "New event" })).toBeNull());
    }
    expect(sent.map(({ method }) => method)).toEqual(["POST", "POST"]);
    expect(sent[1].body).toEqual(sent[0].body);
  });

  it.each([false, true])("blocks changes and dismissal during a slow save (full form: %s)", async (full) => {
    let release!: () => void;
    const response = new Promise<void>((resolve) => { release = resolve; });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (init?.method === "POST" && String(input).startsWith("/api/calendar/events?")) await response;
      return serve(input, init);
    }));

    await open();
    clickAt("Wednesday, December 16", 9);
    if (full) fireEvent.click(quick().getByRole("button", { name: "More options" }));
    const child = full ? panel : quick;
    type(child().getByLabelText("Title"), "Recital");
    fireEvent.click(child().getByRole("button", { name: "Save" }));

    expect(child().getByLabelText("Title")).toBeDisabled();
    expect(child().getByRole("button", { name: "Close" })).toBeDisabled();
    if (full) {
      expect(fireEvent(screen.getByRole("dialog"), new Event("cancel", { cancelable: true }))).toBe(false);
    } else {
      fireEvent.keyDown(document, { key: "Escape" });
      clickAt("Thursday, December 17", 10);
      expect(quick().getByText("Wednesday, December 16")).toBeInTheDocument();
      fireEvent.click(main().getByRole("button", { name: "New event" }));
      expect(screen.queryByRole("dialog")).toBeNull();
    }
    expect(child().getByLabelText("Title")).toHaveValue("Recital");
    release();
    await waitFor(() => expect(screen.queryByRole(full ? "dialog" : "form")).toBeNull());
    expect(sent[0].body).toMatchObject({ title: "Recital", start: "2026-12-16T09:00" });
  });

  it("leaves somebody typing a time where they are, and is ready for its title wherever it's put", async () => {
    await open();
    clickAt("Wednesday, December 16", 9);
    expect(quick().getByLabelText("Title")).toHaveFocus();
    act(() => quick().getByLabelText("Starts").focus());
    type(quick().getByLabelText("Starts"), "03:00");
    expect(quick().getByLabelText("Starts")).toHaveFocus();
    act(() => (document.activeElement as HTMLElement).blur());
    clickAt("Thursday, December 17", 11);
    expect(quick().getByLabelText("Title")).toHaveFocus();
  });

  it("goes where somebody clicks next, keeps what's been typed, and goes for a click elsewhere only while nothing has", async () => {
    await open();
    clickAt("Wednesday, December 16", 9);
    fireEvent.pointerDown(main().getByRole("heading", { level: 1 }));
    expect(screen.queryByRole("form", { name: "New event" })).toBeNull();

    clickAt("Wednesday, December 16", 9);
    type(quick().getByLabelText("Title"), "Haircut");
    fireEvent.pointerDown(main().getByRole("heading", { level: 1 }));
    clickAt("Friday, December 18", 11.6);
    expect(quick().getByText("Friday, December 18")).toBeInTheDocument();
    expect(quick().getByLabelText("Title")).toHaveValue("Haircut");
    expect(quick().getByLabelText("Starts")).toHaveValue("11:30");
    fireEvent.keyDown(document, { key: "Escape" });
    expect(screen.queryByRole("form", { name: "New event" })).toBeNull();
    expect(sent).toEqual([]);
  });

  it("has the rest of it behind More options, with what's been said so far", async () => {
    await open();
    clickAt("Wednesday, December 16", 14);
    type(quick().getByLabelText("Title"), "Choir");
    fireEvent.click(quick().getByRole("button", { name: "More options" }));
    expect(screen.queryByRole("form", { name: "New event" })).toBeNull();
    expect(panel().getByLabelText("Title")).toHaveValue("Choir");
    const repeat = panel().getByLabelText("Repeat");
    expect(within(repeat).getAllByRole("option").map((each) => each.textContent)).toEqual([
      "Never", "Every day", "Every weekday", "Every Wednesday", "Every month on the 16th", "Every December 16", "Custom…",
    ]);
    type(repeat, "week");
    // Goes by its day: put on another, it's every one of those.
    type(panel().getByLabelText("Starts"), "2026-12-17");
    expect(within(repeat).getByRole("option", { name: "Every Thursday" })).toBeInTheDocument();
    type(panel().getByLabelText("Location"), "St. Mark’s");
    fireEvent.click(panel().getByLabelText("Counts as busy"));
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(sent[0].body).toMatchObject({ title: "Choir", location: "St. Mark’s", busy: false, repeat: "FREQ=WEEKLY;BYDAY=TH", start: "2026-12-17T14:00", end: "2026-12-17T15:00" });
  });

  it("starts from the button at the next hour, all day if it's said to be, with a schedule of somebody's own", async () => {
    await open();
    fireEvent.click(main().getByRole("button", { name: "New event" }));
    expect(panel().getByLabelText("Starts")).toHaveValue("2026-12-14");
    expect(panel().getByLabelText("Starts at")).toHaveValue("11:00");
    fireEvent.click(panel().getByLabelText("All day"));
    expect(panel().queryByLabelText("Starts at")).toBeNull();
    type(panel().getByLabelText("Ends"), "2026-12-15");
    type(panel().getByLabelText("Repeat"), "custom");
    type(panel().getByLabelText("How many"), "2");
    fireEvent.click(panel().getByRole("button", { name: "Friday" }));
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0].body).toMatchObject({ allDay: true, start: "2026-12-14", end: "2026-12-16", repeat: "FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,FR" });
    expect(sent[0].body).not.toHaveProperty("zone");
  });

  it("says it's in a calendar that's hidden, rather than seeming to have gone", async () => {
    groups = [{ ...OWN, calendars: [{ ...OWN.calendars[0], shown: false }] }, ICLOUD];
    await open();
    clickAt("Wednesday, December 16", 9);
    fireEvent.click(quick().getByRole("button", { name: "Save" }));
    expect(await screen.findByText("It’s in Uncloud, which isn’t shown in the schedule.")).toBeInTheDocument();
  });

  it("isn't kept when it ends before it starts", async () => {
    await open();
    clickAt("Wednesday, December 16", 9);
    type(quick().getByLabelText("Ends"), "08:00");
    fireEvent.click(quick().getByRole("button", { name: "Save" }));
    expect(quick().getByRole("alert")).toHaveTextContent("has to end after it starts");
    expect(sent).toEqual([]);
  });
});

describe("an event that's there", () => {
  it("is changed, and only what's different is sent", async () => {
    events = [event()];
    await open();
    fireEvent.click(await main().findByRole("button", { name: /^Dentist/ }));
    fireEvent.click(await panel().findByRole("button", { name: "Edit" }));
    expect(panel().getByLabelText("Starts at")).toHaveValue("08:30");
    expect(panel().getByLabelText("Notes")).toHaveValue("Bring the form.");
    type(panel().getByLabelText("Title"), "Dentist, Dr. Wu");
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(sent).toEqual([
      { method: "PATCH", path: "/calendar/events/10?zone=America%2FLos_Angeles", body: { title: "Dentist, Dr. Wu", which: "all", version: "v1" } },
    ]);
  });

  it("that repeats asks which have changed, but never this one alone for how it repeats", async () => {
    events = [event({ id: "10-20261215T163000Z", repeating: true, repeat: "FREQ=WEEKLY;BYDAY=TU" })];
    await open();
    fireEvent.click(await main().findByRole("button", { name: /^Dentist/ }));
    expect(await panel().findByText("Every Tuesday")).toBeInTheDocument();
    fireEvent.click(panel().getByRole("button", { name: "Edit" }));
    type(panel().getByLabelText("Starts"), "2026-12-16");
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    const which = () => within(panel().getByRole("group", { name: "Change which ones?" }));
    expect(which().getAllByRole("button").map((each) => each.textContent)).toEqual(["This one", "This one and later", "All of them"]);
    // Something else is changed before that's answered.
    type(panel().getByLabelText("Repeat"), "never");
    expect(panel().queryByRole("group", { name: "Change which ones?" })).toBeNull();
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    expect(which().getAllByRole("button").map((each) => each.textContent)).toEqual(["This one and later", "All of them"]);
    type(panel().getByLabelText("Repeat"), "week");
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    fireEvent.click(which().getByRole("button", { name: "This one" }));
    await waitFor(() => expect(sent).toHaveLength(1));
    // The host puts its days where it's gone; how it repeats hasn't been changed.
    expect(sent[0].body).toEqual({ allDay: false, start: "2026-12-16T08:30", end: "2026-12-16T09:30", zone: "America/Los_Angeles", which: "one", version: "v1" });
  });

  it("that repeats is changed by its own clock, which is said when it isn't the one here", async () => {
    // Tuesday at eleven in Tokyo, which is Monday at six here.
    events = [event({ title: "Standup", start: "2026-12-15T02:00:00Z", end: "2026-12-15T02:30:00Z", timeZone: "Asia/Tokyo", repeating: true, repeat: "FREQ=WEEKLY;BYDAY=TU" })];
    await open();
    fireEvent.click(await main().findByRole("button", { name: /Standup/ }));
    fireEvent.click(await panel().findByRole("button", { name: "Edit" }));
    expect(panel().getByText("Tokyo time")).toBeInTheDocument();
    expect(panel().getByLabelText("Starts")).toHaveValue("2026-12-15");
    expect(panel().getByLabelText("Starts at")).toHaveValue("11:00");
    expect(panel().getByLabelText("Repeat")).toHaveDisplayValue("Every Tuesday");
    type(panel().getByLabelText("Starts at"), "12:00");
    fireEvent.click(panel().getByRole("button", { name: "Save" }));
    fireEvent.click(panel().getByRole("button", { name: "All of them" }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0].body).toEqual({ allDay: false, start: "2026-12-15T12:00", end: "2026-12-15T12:30", zone: "Asia/Tokyo", which: "all", version: "v1" });
  });

  it("is deleted once somebody's sure, or has said which", async () => {
    events = [event(), event({ id: "11-20261216T170000Z", title: "Piano", repeating: true, repeat: "FREQ=WEEKLY;BYDAY=WE", start: "2026-12-16T17:00:00Z", end: "2026-12-16T18:00:00Z" })];
    const sure = vi.spyOn(window, "confirm").mockReturnValue(false);
    await open();
    fireEvent.click(await main().findByRole("button", { name: /^Dentist/ }));
    fireEvent.click(await panel().findByRole("button", { name: "Delete" }));
    expect(sure).toHaveBeenCalledWith("Delete Dentist?");
    expect(sent).toEqual([]);
    sure.mockReturnValue(true);
    fireEvent.click(panel().getByRole("button", { name: "Delete" }));
    expect(await screen.findByText("Dentist is deleted.")).toBeInTheDocument();

    fireEvent.click(main().getByRole("button", { name: /^Piano/ }));
    fireEvent.click(await panel().findByRole("button", { name: "Delete" }));
    fireEvent.click(within(panel().getByRole("group", { name: "Delete which ones?" })).getByRole("button", { name: "This one and later" }));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent.map((each) => each.path)).toEqual([
      "/calendar/events/10?which=all&zone=America%2FLos_Angeles&version=v1",
      "/calendar/events/11-20261216T170000Z?which=later&zone=America%2FLos_Angeles&version=v1",
    ]);
  });

  it("is only changed here when it's the person's own", async () => {
    events = [event({ calendar: 2, canEdit: false, version: null })];
    await open();
    fireEvent.click(await main().findByRole("button", { name: /^Dentist/ }));
    expect(await panel().findByText("Bring the form.")).toBeInTheDocument();
    expect(panel().queryByRole("button", { name: "Edit" })).toBeNull();
    expect(panel().queryByRole("button", { name: "Delete" })).toBeNull();
  });

  it("booked into it says, before it's cancelled, that whoever booked it isn't told", async () => {
    events = [event({
      canEdit: false, booking: true,
      booked: {
        id: "b1", type: "Coffee", start: "2026-12-15T16:30:00Z", end: "2026-12-15T17:30:00Z", name: "Lee Park", email: "lee@example.com", others: [], phone: null,
        answers: [], state: "booked", cancelledBy: null, reason: null, event: "10", unblocked: [], invited: false,
      },
    })];
    const sure = vi.spyOn(window, "confirm").mockReturnValue(false);
    await open();
    fireEvent.click(await main().findByRole("button", { name: /^Dentist/ }));
    fireEvent.click(await panel().findByRole("button", { name: "Cancel meeting" }));
    expect(sure.mock.calls[0][0]).toContain("let them know at lee@example.com");
  });
});

describe("the calendar itself", () => {
  it("is there with nothing connected, with a way to connect others", async () => {
    accounts = [];
    groups = [OWN];
    await open();
    expect(main().getByRole("button", { name: "Connect a calendar" })).toBeInTheDocument();
    expect(main().queryByRole("button", { name: "Calendars" })).toBeNull();
    expect(main().getByRole("button", { name: "New event" })).toBeInTheDocument();
  });

  it("is first among the calendars, under nobody's address", async () => {
    await open();
    fireEvent.click(main().getByRole("button", { name: "Calendars" }));
    const list = within(main().getByRole("group", { name: "Calendars" }));
    expect(list.getAllByRole("checkbox").map((each) => each.closest("label")!.textContent)).toEqual(["Uncloud", "Family"]);
    expect(list.queryByText("Links")).toBeNull();
  });

  it("is on the accounts page to color, show and count as busy, with nothing to disconnect", async () => {
    await open("Accounts");
    const own = within(await main().findByRole("region", { name: "Uncloud" }));
    expect(own.queryByRole("button", { name: /Disconnect/ })).toBeNull();
    fireEvent.click(own.getByRole("switch", { name: "Uncloud counts as busy" }));
    await waitFor(() => expect(sent).toEqual([{ method: "PATCH", path: "/calendar/calendars/1", body: { busy: false } }]));
    expect(within(main().getByRole("region", { name: "ada@icloud.com" })).getByRole("button", { name: /Disconnect/ })).toBeInTheDocument();
    await act(async () => {});
  });
});

describe("an event as it's being made", () => {
  const tree = { ...draftAt("2026-12-16", 14 * 60), title: "Pick up the tree" };

  it("goes on past midnight, and stays as long as it was wherever it goes", () => {
    const late = draftAt("2026-12-16", 23 * 60 + 30);
    expect(late).toMatchObject({ day: "2026-12-16", time: "23:30", endDay: "2026-12-17", endTime: "00:30" });
    expect(draftSlot(late)).toEqual({ starts: 1410, ends: 1440 });
    expect(startingAt(late, "2026-12-31", "22:00")).toMatchObject({ endDay: "2026-12-31", endTime: "23:00" });
    expect(startingAt({ ...tree, allDay: true, endDay: "2026-12-18" }, "2026-12-20")).toMatchObject({ endDay: "2026-12-22" });
    expect(draftOn("2026-12-14", new Date(2026, 11, 14, 23, 20))).toMatchObject({ day: "2026-12-14", time: "23:00", endDay: "2026-12-15", endTime: "00:00" });
    expect(draftOn("2026-12-20")).toMatchObject({ day: "2026-12-20", time: "09:00" });
  });

  it("has to end after it starts, all day or not", () => {
    expect(draftProblem(tree)).toBeNull();
    expect(draftProblem({ ...tree, endTime: "14:00" })).not.toBeNull();
    expect(draftProblem({ ...tree, allDay: true })).toBeNull();
    expect(draftProblem({ ...tree, allDay: true, endDay: "2026-12-15" })).not.toBeNull();
  });

  it("is read from an event by the clock here, and says only what's changed of when it is", () => {
    const away = draftOf(event({ allDay: true, start: "2026-12-24", end: "2026-12-27", title: null, notes: null, location: null }));
    expect(away).toMatchObject({ title: "", day: "2026-12-24", endDay: "2026-12-26", notes: "", location: "" });
    expect(draftBody("i", away)).toMatchObject({ start: "2026-12-24", end: "2026-12-27" });
    // Held in New York, and given a new name here, it's still by New York's clock.
    const was = draftOf(event({ timeZone: "America/New_York" }));
    expect(draftChanges({ ...was, title: "Doctor" }, was)).toEqual({ title: "Doctor" });
    expect(draftChanges(startingAt(was, was.day, "09:00"), was)).toEqual({ allDay: false, start: "2026-12-15T09:00", end: "2026-12-15T10:00", zone: "America/Los_Angeles" });
    expect(draftChanges({ ...was, location: "", busy: false }, was)).toEqual({ location: "", busy: false });
    // Said to repeat, it goes by the days it's on here, so when it is goes with that.
    expect(draftChanges({ ...was, repeat: "FREQ=WEEKLY;BYDAY=TU" }, was)).toEqual({ repeat: "FREQ=WEEKLY;BYDAY=TU", allDay: false, start: "2026-12-15T08:30", end: "2026-12-15T09:30", zone: "America/Los_Angeles" });
  });

  it("knows a change of day from a change of how it repeats", () => {
    const was = draftOf(event({ repeating: true, repeat: "FREQ=WEEKLY;BYDAY=TU" }));
    const moved = startingAt(was, "2026-12-17");
    expect(moved.repeat).toBe("FREQ=WEEKLY;BYDAY=TH");
    expect(repeatsOtherwise(moved, was)).toBe(false);
    expect(draftChanges(moved, was)).not.toHaveProperty("repeat");
    expect(draftChanges({ ...moved, repeat: null }, was)).toMatchObject({ repeat: "" });
  });
});
