import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { api } from "./api";
import App from "./App";
import type { CalendarEvent } from "./calendarApi";
import { Commented } from "./CommentsPanel";
import { rememberName } from "./comments";
import type { CommentHost } from "./comments";
import Later, { later, page, PlaceContext, takePlace } from "./Later";
import SharedPage from "./SharedPage";
import { keepHere } from "./unsaved";

/**
 * A tab left open since before an update. What it hasn't opened yet went with the old build, so it starts again as the new
 * one: once, where somebody was going, and only when nothing goes with it.
 */

// Calendar hasn't been opened before the build it belongs to went away.
vi.mock("./Calendar", () => {
  throw new TypeError("Failed to fetch dynamically imported module");
});

const OLD = "/assets/index-old.js";
const NEW = "/assets/index-new.js";
const PLACE = { user: "u1", view: "notes", note: "Notes/Trip.html" };

/** The build the host has, or null when it doesn't answer. */
let there: string | null;
/** How often it's been looked at which. */
let looked = 0;
let startAgain: ReturnType<typeof vi.spyOn>;
/** Something that's only in the page, as a half-typed message is. */
let typed = false;
keepHere(() => typed);

const html = (build: string) => `<!doctype html><html><head><script type="module" crossorigin src="${build}"></script></head><body><div id="root"></div></body></html>`;
const json = (body: unknown) => new Response(JSON.stringify(body), { headers: { "Content-Type": "application/json" } });
const USER = { id: "u1", username: "ada", displayName: "Ada", isAdmin: false, createdAt: "", disabledAt: null };

/** What else the host is asked, by the start of its path. */
let answers: Record<string, () => unknown>;

beforeEach(() => {
  there = NEW;
  looked = 0;
  typed = false;
  answers = {};
  window.sessionStorage.clear();
  window.history.replaceState(null, "", "/");
  const own = document.createElement("script");
  own.type = "module";
  own.setAttribute("src", OLD);
  own.dataset.own = "";
  document.head.append(own);
  startAgain = vi.spyOn(page, "startAgain").mockImplementation(() => {});
  // What a part that can't be had says on its way.
  vi.spyOn(console, "error").mockImplementation(() => {});
  vi.stubGlobal("fetch", async (input: RequestInfo | URL) => {
    const path = String(input);
    if (path === "/") {
      looked++;
      if (there === null) throw new TypeError("Failed to fetch");
      return new Response(html(there));
    }
    const asked = path.replace(/^.*\/api/, "");
    const known = Object.keys(answers).find((start) => asked.startsWith(start));
    if (known) return json(await answers[known]());
    if (asked.startsWith("/session")) return json({ setupNeeded: false, hostConfigured: true, user: USER });
    if (asked.startsWith("/library")) return json({ rootPath: "/ada", name: "Uncloud", hostRoot: null, canPickFolder: false });
    if (asked.startsWith("/storage")) return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100 });
    if (asked.startsWith("/notes/todos")) return json({ todos: [], lists: [], archived: [], reading: 0 });
    if (asked.startsWith("/imports/job")) return json({ job: null });
    if (asked === "/uploads") return json([]);
    if (asked.startsWith("/files")) return json({ path: "", entries: [], parent: null });
    return json({});
  });
});

afterEach(() => {
  document.querySelector("script[data-own]")?.remove();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

/** Opens a part that went with the old build. */
function open() {
  const Gone = later<() => null>(() => Promise.reject(new TypeError("Failed to fetch dynamically imported module")));
  return render(
    <PlaceContext value={PLACE}>
      <Later fallback={<p>Opening Notes…</p>}>
        <Gone />
      </Later>
    </PlaceContext>,
  );
}

/** Waits until it knows there's a newer build, and then longer than it takes to start again as that with nothing in the way. */
async function heldBack() {
  await waitFor(() => expect(looked).toBe(1));
  await act(() => new Promise((resolve) => setTimeout(resolve, 400)));
  expect(startAgain).not.toHaveBeenCalled();
}

const said = async () => (await screen.findByRole("alert")).querySelector("p")!.textContent;
const reload = () => fireEvent.click(screen.getByRole("button", { name: "Reload" }));

describe("a tab from before an update", () => {
  it("starts again as the new build, where somebody was going", async () => {
    open();
    expect(await screen.findByText("Opening Notes…")).toBeInTheDocument();
    await waitFor(() => expect(startAgain).toHaveBeenCalledTimes(1));
    expect(screen.queryByRole("alert")).toBeNull();
    expect(takePlace()).toEqual(PLACE);
    // Said once: loading the page again later is only that.
    expect(takePlace()).toBeNull();
  });

  it("remembers the event when Calendar can't be loaded from a reminder", async () => {
    const now = Date.now();
    const event: CalendarEvent = {
      id: "10", calendar: 1, title: "Dentist", allDay: false,
      start: new Date(now + 30 * 60_000).toISOString(), end: new Date(now + 60 * 60_000).toISOString(),
      timeZone: null, location: null, busy: true, tentative: false, answer: null, repeating: false, booking: false, video: null,
    };
    answers["/session"] = () => ({ setupNeeded: false, hostConfigured: true, user: USER, calendar: true });
    answers["/calendar/reminders?"] = () => ({ now: new Date().toISOString(), reminders: [{ event, minutes: 30, at: new Date(now - 1000).toISOString() }] });
    const seen = vi.fn(() => ({ seen: true }));
    answers["/calendar/reminders/seen"] = seen;
    render(<App />);
    const reminder = await screen.findByRole("region", { name: "Reminder: Dentist" });
    fireEvent.click(within(reminder).getByRole("button", { name: "Open" }));
    await waitFor(() => expect(startAgain).toHaveBeenCalledTimes(1));
    expect(seen).toHaveBeenCalledTimes(1);
    expect(takePlace()).toEqual({ user: USER.id, view: "calendar", note: null, reminder: event });
  });

  it("does once for a build, whatever is still in the way, and again for the next", async () => {
    open().unmount();
    const first = open();
    await waitFor(() => expect(startAgain).toHaveBeenCalledTimes(1));
    first.unmount();
    const second = open();
    expect(await said()).toBe("This couldn’t be opened.");
    expect(startAgain).toHaveBeenCalledTimes(1);
    second.unmount();
    there = "/assets/index-newer.js";
    open();
    await waitFor(() => expect(startAgain).toHaveBeenCalledTimes(2));
  });

  it("stays as it is when there's no newer build to have, until it's asked", async () => {
    there = OLD;
    open();
    expect(await said()).toBe("This couldn’t be opened.");
    expect(startAgain).not.toHaveBeenCalled();
    reload();
    await waitFor(() => expect(startAgain).toHaveBeenCalledTimes(1));
    expect(takePlace()).toEqual(PLACE);
  });

  it("never leaves for a page that isn't there", async () => {
    there = null;
    open();
    expect(await said()).toBe("Uncloud can’t be reached right now.");
    await act(async () => reload());
    expect(await said()).toBe("Uncloud can’t be reached right now.");
    expect(startAgain).not.toHaveBeenCalled();
    there = NEW;
    reload();
    await waitFor(() => expect(startAgain).toHaveBeenCalledTimes(1));
  });

  it("doesn't start again once somebody has gone somewhere else", async () => {
    let answer = () => {};
    const fetched = globalThis.fetch;
    vi.stubGlobal("fetch", async (input: string) => {
      await new Promise<void>((resolve) => (answer = resolve));
      return fetched(input);
    });
    const view = open();
    await screen.findByText("Opening Notes…");
    await act(async () => {});
    view.unmount();
    await act(async () => answer());
    await act(async () => {});
    expect(startAgain).not.toHaveBeenCalled();
    expect(takePlace()).toBeNull();
  });

  it("leaves anything else that goes wrong to whoever it's for", () => {
    const Broken = () => {
      throw new Error("Broken");
    };
    expect(() => render(<Later><Broken /></Later>)).toThrow("Broken");
  });
});

describe("what would go with the page", () => {
  const UNFINISHED = "Uncloud has been updated. Finish what you’ve been typing or sending, then reload.";

  it("keeps it from starting again by itself, and is asked about otherwise", async () => {
    typed = true;
    const view = open();
    expect(await said()).toBe(UNFINISHED);
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    await act(async () => reload());
    expect(confirm).toHaveBeenCalledTimes(1);
    expect(startAgain).not.toHaveBeenCalled();
    // Sent since, and come back to.
    view.unmount();
    typed = false;
    open();
    await waitFor(() => expect(startAgain).toHaveBeenCalledTimes(1));
  });

  it("is also whatever the browser would ask about, such as an upload", async () => {
    const stay = (event: Event) => event.preventDefault();
    window.addEventListener("beforeunload", stay);
    open();
    expect(await said()).toBe(UNFINISHED);
    window.removeEventListener("beforeunload", stay);
    expect(startAgain).not.toHaveBeenCalled();
  });

  it("is waited for when it's only on its way", async () => {
    let arrive = (_: object) => {};
    answers["/mail/drafts"] = () => new Promise<object>((resolve) => (arrive = resolve));
    const saving = api("/mail/drafts", { method: "POST", body: "{}" });
    open();
    await heldBack();
    arrive({});
    await act(async () => void (await saving));
    await waitFor(() => expect(startAgain).toHaveBeenCalledTimes(1));
  });

  it("is waited for until all of an answer has come, such as a recovery kit that's sent once", async () => {
    let rest = () => {};
    const fetched = globalThis.fetch;
    vi.stubGlobal("fetch", (input: string) =>
      input === "/api/host/backup/kit"
        ? Promise.resolve(
            new Response(
              new ReadableStream({
                start(body) {
                  const say = (text: string) => body.enqueue(new TextEncoder().encode(text));
                  say('{"kit":');
                  rest = () => {
                    say('"once"}');
                    body.close();
                  };
                },
              }),
            ),
          )
        : fetched(input),
    );
    let kit = "";
    const making = api<{ kit: string }>("/host/backup/kit", { method: "POST" }).then((made) => (kit = made.kit));
    startAgain.mockImplementation(() => expect(kit).toBe("once"));
    open();
    await heldBack();
    rest();
    await act(async () => void (await making));
    await waitFor(() => expect(startAgain).toHaveBeenCalledTimes(1));
  });

  it("is a comment that's being written beside the file, too", async () => {
    const host: CommentHost = { signer: "visitor", list: async () => ({ comments: [] }), add: vi.fn(), resolve: vi.fn(), remove: vi.fn() };
    const Gone = later<() => null>(() => Promise.reject(new TypeError("Failed to fetch dynamically imported module")));
    const beside = (opening: boolean) => (
      <Commented host={host} path="Trip.html" page={false}>
        {() => (opening ? <Later fallback={<p>Opening…</p>}><Gone /></Later> : null)}
      </Commented>
    );
    rememberName("Ada");
    const view = render(beside(false));
    fireEvent.change(await screen.findByRole("textbox", { name: "Comment on this file" }), { target: { value: "Which week?" } });
    view.rerender(beside(true));
    expect(await said()).toBe(UNFINISHED);
    expect(startAgain).not.toHaveBeenCalled();
    expect(screen.getByRole("textbox", { name: "Comment on this file" })).toHaveValue("Which week?");
  });
});

describe("once it has started again", () => {
  it("shows what somebody was going to, if it's still them", async () => {
    window.sessionStorage.setItem("uncloud.place", JSON.stringify({ user: "u1", view: "todos" }));
    const view = render(<App />);
    expect(await screen.findByRole("heading", { name: "To-dos", level: 1 })).toBeInTheDocument();
    view.unmount();
    window.sessionStorage.setItem("uncloud.place", JSON.stringify({ user: "somebody else", view: "todos" }));
    render(<App />);
    expect(await screen.findByRole("heading", { name: "My files", level: 1 })).toBeInTheDocument();
  });

  it("opens a file in the folder it's in, whichever was open when it was found", async () => {
    const file = { name: "plan.txt", path: "Trip/Spain/plan.txt", isDirectory: false, size: 4, modifiedAt: null, preview: null };
    answers["/files?path=Trip%2FSpain"] = () => ({ path: "Trip/Spain", entries: [file], parent: "Trip" });
    window.history.replaceState(null, "", "/#Trip");
    window.sessionStorage.setItem("uncloud.place", JSON.stringify({ user: "u1", view: "files", file: file.path }));
    render(<App />);
    await waitFor(() => expect(document.querySelector("dialog[open]")).toHaveTextContent("plan.txt"));
    expect(decodeURIComponent(window.location.hash)).toBe("#Trip/Spain");
  });

  it("opens the file somebody was opening through a link", async () => {
    const file = { name: "plan.txt", path: "Trip/plan.txt", isDirectory: false, size: 4, modifiedAt: null, preview: "none" };
    answers["/shared/abc/files"] = () => ({ path: "Trip", entries: [file], skippedCount: 0 });
    answers["/shared/abc"] = () => ({ sharedBy: "Ada", access: "view", items: [{ name: "Trip", path: "Trip", isDirectory: true, size: null }] });
    window.sessionStorage.setItem("uncloud.place", JSON.stringify({ user: null, view: "abc", file: "Trip/plan.txt" }));
    render(<SharedPage token="abc" />);
    await waitFor(() => expect(screen.getAllByText("plan.txt").length).toBeGreaterThan(1));
  });
});
