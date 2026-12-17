import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import type { CalendarAccount, CalendarEventWhole, CalendarGroup, CalendarKeeping, CalendarView } from "./calendarApi";

/**
 * What becomes of a connected account's events, in the web app (docs/calendar.md, Keeping events): the step after
 * connecting it, the same choices on the Accounts page, what's asked before anything is deleted, and an event that's only
 * in Uncloud now. The host is stood in for.
 */

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const keeping = (fields: Partial<CalendarKeeping> = {}): CalendarKeeping => ({
  adding: true, deleting: { unit: "never", amount: 0 }, events: 4212, kept: 0, canDelete: true, backups: true, ...fields,
});
const ACCOUNT: CalendarAccount = {
  id: "g1", address: "sam@riverastudio.com", name: null, provider: "google", providerName: "Google Calendar", kind: "google", addedAt: "2026-12-01T00:00:00Z",
  service: "Google", copy: { state: "current", events: 4300, problem: null, checkedAt: null }, keeping: keeping(),
};
const view = (id: number, account: string, name: string): CalendarView => ({
  id, account, name, shown: true, busy: true, color: "blue", owned: true, writable: true, main: true, checkedAt: null, problem: null,
});
const group = (account: CalendarAccount): CalendarGroup => ({ ...account, calendars: [view(2, account.id, "Work")] });
const OWN: CalendarGroup = { id: "uncloud", address: "", name: null, provider: "uncloud", providerName: "Uncloud", calendars: [view(1, "uncloud", "Uncloud")] };

interface Sent {
  method: string;
  path: string;
  body?: Record<string, unknown>;
}
let accounts: CalendarAccount[];
let events: CalendarEventWhole[];
let sent: Sent[];
let refusal: string | null;
/** How many past events there'd be to delete, by the setting asked about. */
let past: Record<string, number>;

async function serve(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const path = String(input).replace(/^\/api/, "");
  const method = init?.method ?? "GET";
  const body = typeof init?.body === "string" ? (JSON.parse(init.body) as Record<string, unknown>) : undefined;
  if (method !== "GET" && path.startsWith("/calendar/")) {
    sent.push({ method, path, body });
    if (refusal) return json({ detail: refusal }, 409);
    if (method === "POST" && path === "/calendar/accounts") return json(accounts[0]);
    if (method === "PATCH" && path.startsWith("/calendar/accounts/")) {
      accounts = accounts.map((each) => {
        if (!path.endsWith(each.id)) return each;
        const { lose: _, ...change } = body!;
        return { ...each, keeping: { ...each.keeping!, ...change } };
      });
      return json(accounts.find((each) => path.endsWith(each.id)));
    }
    if (method === "DELETE") accounts = [];
    return json(events[0] ?? {});
  }
  if (path === "/session")
    return json({
      setupNeeded: false, hostConfigured: true, calendar: true, chat: false, mail: false,
      user: { id: "u", username: "u", displayName: "Sam", isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null },
    });
  if (path.startsWith("/library")) return json({ rootPath: "/x", name: "x", hostRoot: null, canPickFolder: false });
  if (path.startsWith("/storage")) return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100, usersBytes: 0 });
  if (path.startsWith("/files")) return json({ path: "", entries: [], parent: null });
  if (path === "/uploads") return json([]);
  if (path === "/calendar/providers") return json([{ id: "icloud", name: "iCloud Calendar", kind: "caldav", server: "caldav.icloud.com", hint: "An app password.", ready: true, apps: null }]);
  if (path === "/calendar/settings") return json({ weekStart: "sunday" });
  if (path === "/calendar/accounts") return json(accounts);
  if (path === "/calendar/calendars") return json([OWN, ...accounts.map(group)]);
  const asked = /^\/calendar\/accounts\/\w+\/past\?unit=(\w+)&amount=(\d+)$/.exec(path);
  if (asked) return json({ events: past[`${asked[2]} ${asked[1]}`] ?? 0 });
  if (path.startsWith("/calendar/events?")) return json({ cursor: 7, events, truncated: false });
  if (path.startsWith("/calendar/events/")) return json(events[0]);
  if (path.startsWith("/calendar/changes")) return new Promise<Response>(() => {});
  return json({});
}

const main = () => within(screen.getByRole("main"));
const asked = () => within(screen.getAllByRole("dialog").at(-1)!);
const patches = () => sent.filter((each) => each.method === "PATCH").map((each) => each.body);

async function open(page: string, search = "") {
  window.history.replaceState(null, "", `/${search}`);
  render(<App />);
  if (!search) fireEvent.click(await screen.findByRole("button", { name: page }));
}

beforeEach(() => {
  vi.stubEnv("TZ", "America/Los_Angeles");
  vi.useFakeTimers({ toFake: ["Date"], now: new Date("2026-12-17T18:00:00Z") });
  vi.stubGlobal("fetch", vi.fn(serve));
  window.localStorage.clear();
  accounts = [ACCOUNT];
  events = [];
  sent = [];
  refusal = null;
  past = { "30 days": 2716, "0 hours": 2800, "1 years": 1, "3 months": 1200 };
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
  vi.useRealTimers();
  vi.restoreAllMocks();
});

describe("the step after connecting", () => {
  const step = () => within(screen.getByRole("dialog", { name: "iCloud" }));
  const ICLOUD: CalendarAccount = { ...ACCOUNT, id: "i1", address: "sam@icloud.com", provider: "icloud", providerName: "iCloud Calendar", kind: "caldav", service: "iCloud" };

  async function connect(fields: Partial<CalendarAccount> = {}) {
    accounts = [];
    await open("Accounts");
    fireEvent.click(await main().findByRole("button", { name: "Connect" }));
    fireEvent.click(await asked().findByRole("button", { name: "iCloud" }));
    fireEvent.change(asked().getByLabelText("Email address"), { target: { value: "sam@icloud.com" } });
    fireEvent.change(asked().getByLabelText("App password"), { target: { value: "abcd" } });
    accounts = [{ ...ICLOUD, ...fields }];
    fireEvent.click(asked().getByRole("button", { name: "Connect" }));
    expect(await screen.findByText("sam@icloud.com is connected")).toBeInTheDocument();
  }

  it("starts as adding its events and deleting none, with nothing to save", async () => {
    await connect();
    expect(step().getByText("4,212 events")).toBeInTheDocument();
    expect(step().getByRole("switch", { name: "Add events to Uncloud" })).toBeChecked();
    expect(step().getByRole("switch", { name: "Delete past events from iCloud" })).not.toBeChecked();
    fireEvent.click(step().getByRole("button", { name: "Done" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(patches()).toEqual([]);
  });

  it("says how many it would delete, and deletes none until that's been answered", async () => {
    await connect();
    fireEvent.click(step().getByRole("switch", { name: "Delete past events from iCloud" }));
    expect(await step().findByText("2,716 events so far")).toBeInTheDocument();
    fireEvent.change(step().getByLabelText("When past events are deleted"), { target: { value: "now" } });
    expect(await step().findByText("2,800 events so far")).toBeInTheDocument();
    fireEvent.change(step().getByLabelText("When past events are deleted"), { target: { value: "30" } });
    await step().findByText("2,716 events so far");
    fireEvent.click(step().getByRole("button", { name: "Done" }));
    const ask = within(screen.getByRole("dialog", { name: "Delete 2,716 past events from iCloud?" }));
    expect(ask.getByText("They’re deleted after Uncloud’s next backup, and stay in Uncloud. Others follow, 30 days after they end.")).toBeInTheDocument();
    expect(ask.getByText(/Meetings you invited people to, .* stay in iCloud\. If you share these calendars/)).toBeInTheDocument();
    fireEvent.click(ask.getByRole("button", { name: "Cancel" }));
    expect(patches()).toEqual([]);
    fireEvent.click(step().getByRole("button", { name: "Done" }));
    fireEvent.click(asked().getByRole("button", { name: "Delete from iCloud" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(patches()).toEqual([{ adding: true, deleting: { unit: "days", amount: 30 } }]);
  });

  it("warns twice before events are lost, with a way out of it each time", async () => {
    await connect();
    fireEvent.click(step().getByRole("switch", { name: "Delete past events from iCloud" }));
    fireEvent.click(step().getByRole("switch", { name: "Add events to Uncloud" }));
    expect(step().getByRole("alert")).toHaveTextContent("You’ll lose these events.");
    fireEvent.click(step().getByRole("button", { name: "Add them to Uncloud" }));
    expect(step().queryByRole("alert")).toBeNull();
    fireEvent.click(step().getByRole("switch", { name: "Add events to Uncloud" }));
    await step().findByText("2,716 events so far");

    fireEvent.click(step().getByRole("button", { name: "Done" }));
    const ask = within(screen.getByRole("dialog", { name: "Lose 2,716 events for good?" }));
    expect(ask.getAllByRole("button").map((each) => each.textContent)).toEqual(["Add to Uncloud, then delete", "Delete for good", "Cancel"]);
    refusal = "Not now.";
    fireEvent.click(ask.getByRole("button", { name: "Delete for good" }));
    expect(await step().findByText("Not now.")).toBeInTheDocument();
    refusal = null;
    fireEvent.click(step().getByRole("button", { name: "Done" }));
    fireEvent.click(asked().getByRole("button", { name: "Add to Uncloud, then delete" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(patches()).toEqual([
      { adding: false, deleting: { unit: "days", amount: 30 }, lose: true },
      { adding: true, deleting: { unit: "days", amount: 30 } },
    ]);
  });

  it("counts once it's all been copied, and can be answered before that", async () => {
    await connect({ copy: { state: "copying", events: 0, problem: null, checkedAt: null }, keeping: keeping({ events: 0, canDelete: false }) });
    expect(step().getByText("Copying…")).toBeInTheDocument();
    expect(step().queryByRole("switch", { name: /Delete past events/ })).toBeNull();
    accounts = [ICLOUD];
    expect(await step().findByText("4,212 events", {}, { timeout: 4000 })).toBeInTheDocument();
    expect(step().getByRole("switch", { name: "Delete past events from iCloud" })).toBeEnabled();
  });

  it("offers deleting only where it can be done, with backups on", async () => {
    await connect({ keeping: keeping({ backups: false }) });
    expect(step().getByRole("switch", { name: "Delete past events from iCloud" })).toBeDisabled();
    expect(step().getByText(/backups have to be on first/)).toBeInTheDocument();
  });

  it("opens the wizard for the account returned by Google when another account was added more recently", async () => {
    accounts = [ACCOUNT, { ...ACCOUNT, id: "g2", address: "other@example.com", addedAt: "2026-12-17T17:59:00Z" }];
    await open("", "?calendar=connected&calendarAccount=g1");
    expect(await screen.findByText("sam@riverastudio.com is connected")).toBeInTheDocument();
    expect(window.location.search).toBe("");
    const wizard = within(screen.getByRole("dialog", { name: "Google" }));
    fireEvent.click(wizard.getByRole("switch", { name: "Add events to Uncloud" }));
    fireEvent.click(wizard.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(sent.filter(({ method }) => method === "PATCH").map(({ path }) => path)).toEqual(["/calendar/accounts/g1"]));
  });

  it("reports a reconnect or a legacy callback without opening a wizard for a recently added account", async () => {
    accounts = [ACCOUNT, { ...ACCOUNT, id: "g2", address: "other@example.com", addedAt: "2026-12-17T17:59:00Z" }];
    await open("", "?calendar=connected");
    expect(await screen.findByText("Google is connected.")).toBeInTheDocument();
    await main().findByRole("region", { name: "other@example.com" });
    expect(screen.queryByRole("dialog")).toBeNull();
  });
});

describe("the same on the Accounts page", () => {
  const account = () => within(main().getByRole("region", { name: "sam@riverastudio.com" }));
  const when = () => account().getByLabelText("Delete past events from Google");
  async function arrive(fields: Partial<CalendarKeeping> = {}) {
    accounts = [{ ...ACCOUNT, keeping: keeping(fields) }];
    await open("Accounts");
    await main().findByRole("region", { name: "sam@riverastudio.com" });
  }

  it("adds, or doesn't, as soon as it's said", async () => {
    await arrive();
    expect(when()).toHaveValue("never");
    fireEvent.click(account().getByRole("switch", { name: "Add events to Uncloud" }));
    await waitFor(() => expect(account().getByRole("switch", { name: "Add events to Uncloud" })).not.toBeChecked());
    expect(patches()).toEqual([{ adding: false }]);
  });

  it("asks before it deletes, and is as it was when the answer is no", async () => {
    await arrive();
    fireEvent.change(when(), { target: { value: "30" } });
    fireEvent.click(within(await screen.findByRole("dialog", { name: "Delete 2,716 past events from Google?" })).getByRole("button", { name: "Cancel" }));
    expect(when()).toHaveValue("never");
    expect(patches()).toEqual([]);

    fireEvent.change(when(), { target: { value: "year" } });
    const one = within(await screen.findByRole("dialog", { name: "Delete 1 past event from Google?" }));
    expect(one.getByText(/^It’s deleted after Uncloud’s next backup, and stays in Uncloud\. Others follow, 1 year after they end\./)).toBeInTheDocument();
    fireEvent.click(one.getByRole("button", { name: "Delete from Google" }));
    await waitFor(() => expect(when()).toHaveValue("year"));
    fireEvent.change(when(), { target: { value: "never" } });
    await waitFor(() => expect(when()).toHaveValue("never"));
    expect(patches()).toEqual([{ deleting: { unit: "years", amount: 1 } }, { deleting: { unit: "never", amount: 0 } }]);
  });

  it("takes a time of somebody's own", async () => {
    await arrive();
    fireEvent.change(when(), { target: { value: "own" } });
    fireEvent.change(account().getByLabelText("How many"), { target: { value: "3" } });
    fireEvent.click(account().getByRole("button", { name: "Set" }));
    fireEvent.click(within(await screen.findByRole("dialog", { name: "Delete 1,200 past events from Google?" })).getByRole("button", { name: "Delete from Google" }));
    await waitFor(() => expect(when()).toHaveDisplayValue("After 3 months"));
    expect(patches()).toEqual([{ deleting: { unit: "months", amount: 3 } }]);
  });

  it("asks before events that are being deleted stop being kept, and says so for as long as they're lost", async () => {
    await arrive({ deleting: { unit: "days", amount: 30 }, kept: 2716 });
    expect(account().getByText("2,716 events only in Uncloud")).toBeInTheDocument();
    past["30 days"] = 12;
    fireEvent.click(account().getByRole("switch", { name: "Add events to Uncloud" }));
    fireEvent.click(within(await screen.findByRole("dialog", { name: "Lose 12 events for good?" })).getByRole("button", { name: "Delete for good" }));
    expect(await account().findByRole("alert")).toHaveTextContent("Past events deleted from Google are lost.");
    fireEvent.click(account().getByRole("button", { name: "Add them to Uncloud" }));
    await waitFor(() => expect(account().queryByRole("alert")).toBeNull());
    expect(patches()).toEqual([{ adding: false, deleting: { unit: "days", amount: 30 }, lose: true }, { adding: true }]);
  });

  it("can only be turned off while backups are off, and says what isn't happening", async () => {
    await arrive({ backups: false });
    expect(when()).toBeDisabled();
    cleanup();
    await arrive({ backups: false, deleting: { unit: "days", amount: 30 } });
    expect(account().getByText("Nothing more is deleted while Uncloud’s backups are off.")).toBeInTheDocument();
    fireEvent.change(when(), { target: { value: "never" } });
    await waitFor(() => expect(patches()).toEqual([{ deleting: { unit: "never", amount: 0 } }]));
  });

  it("has nothing about deleting for a calendar that can't be changed from here", async () => {
    await arrive({ canDelete: false, kept: 1 });
    expect(account().queryByText(/Delete past events/)).toBeNull();
    expect(account().getByText("1 event only in Uncloud")).toBeInTheDocument();
  });

  it("says what stays when it's disconnected", async () => {
    await arrive({ deleting: { unit: "days", amount: 30 }, events: 1496, kept: 2716 });
    fireEvent.click(account().getByRole("button", { name: "Disconnect sam@riverastudio.com" }));
    expect(asked().getByText("Its 4,212 events stay in Uncloud. Nothing more is deleted from Google.")).toBeInTheDocument();
    fireEvent.click(asked().getByRole("button", { name: "Disconnect" }));
    await waitFor(() => expect(main().queryByRole("region", { name: "sam@riverastudio.com" })).toBeNull());
  });
});

describe("an event that's only in Uncloud now", () => {
  it("says where it was, and goes on repeating as it did when there are no words for that", async () => {
    events = [{
      id: "9", calendar: 1, title: "Board", allDay: false, start: "2026-12-16T18:00:00Z", end: "2026-12-16T19:00:00Z", timeZone: "America/Los_Angeles", location: null, busy: true,
      tentative: false, answer: null, repeating: true, booking: false, video: null, notes: null, guests: [], link: null, canAnswer: false, booked: null, repeat: null, canEdit: true, version: "v1",
      from: { calendar: "Work", provider: "Google" },
    }];
    await open("Calendar");
    fireEvent.click(await main().findByRole("button", { name: /^Board/ }));
    expect(await asked().findByText("Was in Work, on Google")).toBeInTheDocument();
    fireEvent.click(asked().getByRole("button", { name: "Edit" }));
    expect(asked().getByLabelText("Repeat")).toHaveDisplayValue("As it does now");
    fireEvent.change(asked().getByLabelText("Title"), { target: { value: "Board meeting" } });
    fireEvent.change(asked().getByLabelText("Starts"), { target: { value: "2026-12-17" } });
    fireEvent.click(asked().getByRole("button", { name: "Save" }));
    await act(async () => fireEvent.click(asked().getByRole("button", { name: "All of them" })));
    expect(patches()).toEqual([expect.not.objectContaining({ repeat: expect.anything() as unknown })]);
  });
});
