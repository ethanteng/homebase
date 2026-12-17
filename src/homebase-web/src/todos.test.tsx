import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import { dayHeading, dayName, quickDays } from "./days";
import { todoStore } from "./todoStore";
import Todos from "./Todos";
import type { Todo, TodoList } from "./todosApi";
import { unsavedWork } from "./unsaved";

/**
 * The To-dos page (docs/notes.md, To-dos): everything for a day by day, with what's overdue under today; a
 * card for each list with what has no day; and each thing done to one shown at once and sent in turn. What
 * matters is that a tick or a word is never lost without being said, nor done to another to-do than the one
 * it was meant for.
 */

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const gone = () => json({ detail: "That to-do isn’t there any more. It may have been changed or deleted somewhere else." }, 404);

let todos: Omit<Todo, "id">[];
let lists: TodoList[];
let asked: string[];
let reading: number;
/** What's been added, by what it was asked for as. */
let added: Map<string, Todo>;
let person = 0;
/** Makes the next requests wait or fail: before the host hears of them, or after it's done them. */
let before: ((what: string) => Promise<void> | void) | null;
let after: ((what: string) => Promise<void> | void) | null;

/** As the host makes one: from the page and the words, so it's another once those change. */
const idOf = (todo: Omit<Todo, "id">) => {
  const nth = todos.filter((one) => one.path === todo.path && one.text === todo.text).indexOf(todo);
  return `${todo.path}|${todo.text}${nth > 0 ? `|${nth}` : ""}`.replace(/[^\w|]/g, "-");
};
const shown = (todo: Omit<Todo, "id">): Todo => ({ ...todo, id: idOf(todo) });
const inList = (text: string, list: string, day: string | null = null, more: Partial<Todo> = {}): Omit<Todo, "id"> => ({
  text, done: false, doneAt: null, day, path: `To-dos/${list}.html`, list, note: null, ...more,
});
const inNote = (text: string, note: string, day: string): Omit<Todo, "id"> => ({
  text, done: false, doneAt: null, day, path: `Notes/${note}.html`, list: null, note,
});

async function serve(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const url = new URL(String(input), "http://localhost");
  const path = url.pathname.replace(/^\/api/, "");
  const method = init?.method ?? "GET";
  const body = init?.body ? JSON.parse(String(init.body)) : null;
  const what = `${method} ${decodeURIComponent(path)}`;
  if (path.startsWith("/notes")) asked.push(body ? `${what} ${JSON.stringify({ ...body, adding: undefined })}` : what);
  await before?.(what);
  const answer = respond(url, path, method, body);
  await after?.(what);
  return answer;
}

function respond(url: URL, path: string, method: string, body: Record<string, never> | null): Response {
  const at = url.searchParams.get("path");
  if (path === "/notes/todos" && method === "GET") {
    const since = Date.parse(url.searchParams.get("since")!);
    const there = todos.filter((todo) => !todo.done || Date.parse(todo.doneAt!) >= since);
    return json({ todos: there.map(shown), lists, reading });
  }
  if (path === "/notes/todos/done")
    return json({ todos: todos.filter((todo) => todo.done).map(shown).sort((a, b) => (a.doneAt! < b.doneAt! ? 1 : -1)), next: null });
  if (path === "/notes/todos") {
    const { text, day, list, adding } = body as unknown as { text: string; day: string | null; list: string | null; adding: string };
    const there = added.get(adding);
    if (there) return json(there);
    if (!list && !lists.some((one) => one.name === "To-dos")) lists.push({ path: "To-dos/To-dos.html", name: "To-dos", shared: false, open: 0 });
    const into = lists.find((one) => one.path === (list ?? "To-dos/To-dos.html"));
    if (!into) return json({ detail: "That list isn’t there any more." }, 404);
    const made = inList(text, into.name, day);
    todos.push(made);
    added.set(adding, shown(made));
    return json(shown(made));
  }
  if (path === "/notes/lists" && method === "POST") {
    const made = { path: `To-dos/${body!.name}.html`, name: body!.name, shared: false, open: 0 };
    lists.push(made);
    return json(made);
  }
  if (path === "/notes/lists") {
    const list = lists.find((one) => one.path === at)!;
    if (method === "DELETE") {
      lists = lists.filter((one) => one !== list);
      todos = todos.filter((todo) => todo.path !== at);
      return json({ deleted: true });
    }
    const to = `To-dos/${body!.name}.html`;
    for (const todo of todos) if (todo.path === at) Object.assign(todo, { path: to, list: body!.name });
    Object.assign(list, { path: to, name: body!.name });
    return json({ path: to, etag: "" });
  }
  const id = /^\/notes\/todos\/(.+)$/.exec(path)?.[1];
  if (id) {
    const todo = todos.find((one) => idOf(one) === decodeURIComponent(id));
    if (!todo) return gone();
    if (method === "DELETE") {
      const twins = todos.filter((one) => one !== todo && one.path === todo.path && one.text === todo.text);
      const were = twins.map(idOf);
      todos = todos.filter((one) => one !== todo);
      return json({ deleted: true, updatedIds: Object.fromEntries(twins.map((one, at) => [were[at], idOf(one)]).filter(([from, to]) => from !== to)) });
    }
    const { list, ...rest } = body as unknown as { list?: string; done?: boolean };
    Object.assign(todo, rest, rest.done === undefined ? {} : { doneAt: rest.done ? new Date().toISOString() : null });
    if (list) Object.assign(todo, { path: list, list: lists.find((one) => one.path === list)!.name });
    return json(shown(todo));
  }
  if (path === "/session")
    return json({ setupNeeded: false, hostConfigured: true, user: { id: `u${person}`, username: "ada", displayName: "Ada", isAdmin: false, createdAt: "", disabledAt: null } });
  if (path === "/library") return json({ rootPath: "/ada", name: "Uncloud", hostRoot: null, canPickFolder: false });
  if (path === "/files/page") return json({ html: '<meta name="generator" content="Uncloud"><h1>Lisbon in March</h1>', kind: "uncloud", editable: true });
  if (path === "/notes") return json({ notes: [], next: null, reading: 0 });
  if (path === "/notes/notebooks") return json({ notebooks: [], notes: 1, reading: 0 });
  return json({ detail: "Not available here." }, 404);
}

const onOpenNote = vi.fn();
const onSignedOut = vi.fn();
const open = () =>
  render(
    <Todos userId={`u${person}`} onSignedOut={onSignedOut} onOpenNote={onOpenNote} onShowFile={() => {}} isAdmin={false} onShowLinks={() => {}} />,
  );

const under = (heading: string) => screen.findByRole("region", { name: heading });
const words = (region: HTMLElement) => within(region).queryAllByRole("checkbox").map((box) => box.getAttribute("aria-label"));
const box = (text: string) => screen.findByRole("checkbox", { name: text });
const changes = () => asked.filter((one) => !one.startsWith("GET"));
const unreachable = () => Promise.reject(new TypeError("Failed to fetch"));

beforeEach(() => {
  // A Wednesday, where the browser's weeks start on a Sunday.
  vi.useFakeTimers({ now: new Date(2026, 11, 16, 12), shouldAdvanceTime: true });
  person++;
  asked = [];
  reading = 0;
  added = new Map();
  before = after = null;
  lists = [
    { path: "To-dos/Groceries.html", name: "Groceries", shared: true, open: 2 },
    { path: "To-dos/House.html", name: "House", shared: false, open: 3 },
  ];
  todos = [
    inNote("Renew passport", "Lisbon in March", "2026-12-14"),
    inList("Call the plumber", "House", "2026-12-16"),
    inNote("Book flights", "Lisbon in March", "2026-12-17"),
    inList("Pay the studio rent", "House", "2026-12-18"),
    inList("Order firewood", "House", "2026-12-21"),
    inList("Oat milk", "Groceries"),
    inList("Limes", "Groceries", null, { done: true, doneAt: new Date(2026, 11, 16, 9).toISOString() }),
    inList("Coffee", "Groceries", null, { done: true, doneAt: new Date(2026, 11, 15, 9).toISOString() }),
    inList("Fix the gate latch", "House"),
  ];
  vi.stubGlobal("fetch", vi.fn(serve));
  window.localStorage.clear();
});

afterEach(async () => {
  cleanup();
  before = after = null;
  unsavedWork.abandon();
  unsavedWork.signedInAs(null);
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.clearAllMocks();
  window.location.hash = "";
});

describe("a day in words", () => {
  it("is as short as it can be said, beside a to-do and over the ones for it", () => {
    const now = "2026-12-16";
    expect(["2026-12-14", "2026-12-15", "2026-12-16", "2026-12-17", "2026-12-18", "2026-12-21", "2026-12-01", "2027-01-04"].map((day) => dayName(day, now))).toEqual([
      "Monday", "Yesterday", "Today", "Tomorrow", "Friday", "Dec 21", "Dec 1", "Jan 4, 2027",
    ]);
    expect(["2026-12-16", "2026-12-17", "2026-12-18", "2026-12-21", "2027-01-04"].map((day) => dayHeading(day, now))).toEqual([
      "Today", "Tomorrow", "Friday", "Monday, December 21", "Monday, January 4, 2027",
    ]);
  });

  it("offers the end of the week, or the start of the next when that's as good as here", () => {
    const third = (now: string) => quickDays(now)[2];
    expect(third("2026-12-16")).toEqual({ name: "Friday", day: "2026-12-18" });
    expect(third("2026-12-17")).toEqual({ name: "Monday", day: "2026-12-21" });
    expect(third("2026-12-19")).toEqual({ name: "Monday", day: "2026-12-21" });
    expect(third("2026-12-20")).toEqual({ name: "Friday", day: "2026-12-25" });
  });
});

describe("To-dos", () => {
  it("are by day, overdue ones under today and marked, and by list when they have no day", async () => {
    open();
    expect(words(await under("Today"))).toEqual(["Renew passport", "Call the plumber"]);
    expect(within(await under("Today")).getByText("Monday")).toHaveClass("overdue");
    expect(words(await under("Tomorrow"))).toEqual(["Book flights"]);
    expect(words(await under("Friday"))).toEqual(["Pay the studio rent"]);
    expect(words(await under("Monday, December 21"))).toEqual(["Order firewood"]);
    // Ticked today, it's still there to be put back. Ticked before, it isn't.
    expect(words(await under("Groceries"))).toEqual(["Oat milk", "Limes"]);
    expect(await box("Limes")).toBeChecked();
    expect(words(await under("House"))).toEqual(["Fix the gate latch"]);
    expect(within(await under("Groceries")).getByRole("img", { name: "Shared by link" })).toBeInTheDocument();
  });

  it("open the note they're in", async () => {
    open();
    fireEvent.click(within(await under("Tomorrow")).getByRole("button", { name: "Lisbon in March" }));
    expect(onOpenNote).toHaveBeenCalledWith("Notes/Lisbon in March.html");
  });

  it("are added with a day and a list, or to a list with none, one after another", async () => {
    open();
    const line = await screen.findByRole("textbox", { name: "Add a to-do" });
    await box("Oat milk");
    fireEvent.change(screen.getByRole("combobox", { name: "List" }), { target: { value: "To-dos/House.html" } });
    fireEvent.click(screen.getByRole("button", { name: "Day: Today" }));
    fireEvent.click(screen.getByRole("button", { name: "Tomorrow" }));
    fireEvent.change(line, { target: { value: " Sand the  door " } });
    fireEvent.submit(line);
    expect(line).toHaveValue("");
    expect(words(await under("Tomorrow"))).toEqual(["Book flights", "Sand the door"]);

    const add = screen.getByRole("textbox", { name: "Add to Groceries" });
    for (const text of ["Rice", "Dish soap"]) {
      fireEvent.change(add, { target: { value: text } });
      fireEvent.submit(add);
    }
    await waitFor(() => expect(changes()).toHaveLength(3));
    expect(changes()).toEqual([
      'POST /notes/todos {"text":"Sand the door","day":"2026-12-17","list":"To-dos/House.html"}',
      'POST /notes/todos {"text":"Rice","day":null,"list":"To-dos/Groceries.html"}',
      'POST /notes/todos {"text":"Dish soap","day":null,"list":"To-dos/Groceries.html"}',
    ]);
    await waitFor(async () => expect(words(await under("Groceries"))).toEqual(["Oat milk", "Limes", "Rice", "Dish soap"]));
  });

  it("go in a first list when there isn't one", async () => {
    lists = [];
    todos = [];
    open();
    const line = await screen.findByRole("textbox", { name: "Add a to-do" });
    fireEvent.click(screen.getByRole("button", { name: "Day: Today" }));
    fireEvent.click(screen.getByRole("button", { name: "No day" }));
    fireEvent.change(line, { target: { value: "Buy stamps" } });
    fireEvent.submit(line);
    await waitFor(() => expect(changes()).toEqual(['POST /notes/todos {"text":"Buy stamps","day":null,"list":null}']));
    expect(words(await under("To-dos"))).toEqual(["Buy stamps"]);
    expect(await screen.findByRole("textbox", { name: "Add to To-dos" })).toBeInTheDocument();
  });

  it("are given a day, or have it taken away, which for a note's line takes it off the page", async () => {
    open();
    const gate = (await box("Fix the gate latch")).closest("li")!;
    fireEvent.click(within(gate).getByRole("button", { name: "Add a day" }));
    fireEvent.click(within(gate).getByRole("button", { name: "Friday" }));
    expect(words(await under("Friday"))).toEqual(["Pay the studio rent", "Fix the gate latch"]);
    const flights = (await box("Book flights")).closest("li")!;
    fireEvent.click(within(flights).getByRole("button", { name: "Change the day" }));
    fireEvent.click(within(flights).getByRole("button", { name: "No day" }));
    await waitFor(() => expect(screen.queryByRole("checkbox", { name: "Book flights" })).toBeNull());
    expect(changes().map((one) => one.split(" {")[1])).toEqual(['"day":"2026-12-18"}', '"day":null}']);
  });

  it("are reworded, moved and deleted in a list, and not in a note", async () => {
    open();
    const passport = (await box("Renew passport")).closest("li")!;
    expect(within(passport).queryByRole("button", { name: "Renew passport" })).toBeNull();
    fireEvent.click(within(passport).getByRole("button", { name: "More" }));
    expect(within(passport).getAllByRole("menuitem").map((item) => item.textContent)).toEqual(["Change the day…", "Open the note"]);

    fireEvent.click(screen.getByRole("button", { name: "Oat milk" }));
    const field = screen.getByRole("textbox", { name: "What’s to be done" });
    fireEvent.change(field, { target: { value: "Oat milk, two" } });
    fireEvent.keyDown(field, { key: "Enter" });
    // Moved at once, by the id it has once it's been reworded.
    const milk = (await box("Oat milk, two")).closest("li")!;
    fireEvent.click(within(milk).getByRole("button", { name: "More" }));
    fireEvent.click(within(milk).getByRole("menuitem", { name: "Move to…" }));
    fireEvent.click(within(screen.getByRole("dialog", { name: "Move “Oat milk, two”" })).getByRole("button", { name: "House" }));
    await waitFor(async () => expect(words(await under("House"))).toContain("Oat milk, two"));
    const latch = (await box("Fix the gate latch")).closest("li")!;
    fireEvent.click(within(latch).getByRole("button", { name: "More" }));
    fireEvent.click(within(latch).getByRole("menuitem", { name: "Delete" }));
    expect(screen.queryByRole("checkbox", { name: "Fix the gate latch" })).toBeNull();
    await waitFor(() => expect(todos.map((todo) => todo.text)).not.toContain("Fix the gate latch"));
    expect(changes()).toEqual([
      'PATCH /notes/todos/To-dos-Groceries-html|Oat-milk {"text":"Oat milk, two"}',
      'PATCH /notes/todos/To-dos-Groceries-html|Oat-milk--two {"list":"To-dos/House.html"}',
      "DELETE /notes/todos/To-dos-House-html|Fix-the-gate-latch",
    ]);
  });

  it("asks again while the host is still reading", async () => {
    reading = 12;
    open();
    expect(await screen.findByText("Reading 12 more…")).toBeInTheDocument();
    reading = 0;
    await waitFor(() => expect(screen.queryByText(/Reading/)).toBeNull());
  });
});

describe("something done to one", () => {
  it("shows at once, and is sent after everything before it", async () => {
    open();
    let arrive = () => {};
    before = (what) => (what.startsWith("PATCH") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    const milk = await box("Oat milk");
    fireEvent.click(milk);
    fireEvent.click(await box("Call the plumber"));
    fireEvent.click(milk);
    expect(milk).not.toBeChecked();
    await waitFor(() => expect(changes()).toHaveLength(1));
    before = null;
    await act(async () => arrive());
    await waitFor(() => expect(changes()).toHaveLength(3));
    expect(changes().map((one) => one.split("|")[1])).toEqual(['Oat-milk {"done":true}', 'Call-the-plumber {"done":true}', 'Oat-milk {"done":false}']);
    await waitFor(() => expect(todos.find((todo) => todo.text === "Oat milk")!.done).toBe(false));
    expect(milk).not.toBeChecked();
    expect(await box("Call the plumber")).toBeChecked();
  });

  it("isn't undone by a list asked for before it", async () => {
    open();
    const milk = await box("Oat milk");
    let arrive = () => {};
    after = (what) => (what === "GET /notes/todos" ? new Promise((resolve) => (arrive = resolve)) : undefined);
    act(() => void window.dispatchEvent(new Event("focus")));
    after = null;
    fireEvent.click(milk);
    await waitFor(() => expect(changes()).toHaveLength(1));
    await act(async () => arrive());
    expect(milk).toBeChecked();
  });

  it("goes back to how it was, and says so, when the host can't", async () => {
    open();
    const milk = await box("Oat milk");
    before = (what) => (what.startsWith("GET") ? undefined : unreachable());
    fireEvent.click(milk);
    expect(milk).toBeChecked();
    expect(await screen.findByRole("alert")).toHaveTextContent("Uncloud can’t be reached.");
    expect(milk).not.toBeChecked();
    // Reading them again, which worked, doesn't take that away.
    await act(async () => void (await vi.advanceTimersByTimeAsync(21_000)));
    expect(screen.getByRole("alert")).toBeInTheDocument();
  });

  it("reads them again when one isn't there any more, and ticks nothing else", async () => {
    open();
    const milk = await box("Oat milk");
    todos.find((todo) => todo.text === "Oat milk")!.text = "Soy milk";
    fireEvent.click(milk);
    expect(await screen.findByRole("alert")).toHaveTextContent("That to-do isn’t there any more.");
    expect(await box("Soy milk")).not.toBeChecked();
    expect(screen.queryByRole("checkbox", { name: "Oat milk" })).toBeNull();
  });

  it("keeps new words that couldn't be saved, to go on from", async () => {
    open();
    fireEvent.click(await screen.findByRole("button", { name: "Oat milk" }));
    before = (what) => (what.startsWith("GET") ? undefined : unreachable());
    fireEvent.change(screen.getByRole("textbox", { name: "What’s to be done" }), { target: { value: "Oat milk, two" } });
    fireEvent.blur(screen.getByRole("textbox", { name: "What’s to be done" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Uncloud can’t be reached.");
    const field = await screen.findByRole("textbox", { name: "What’s to be done" });
    expect(field).toHaveValue("Oat milk, two");
    before = null;
    fireEvent.keyDown(field, { key: "Enter" });
    await waitFor(() => expect(todos.map((todo) => todo.text)).toContain("Oat milk, two"));
  });

  it("keeps unsent words when the original to-do is reworded in another window", async () => {
    open();
    fireEvent.click(await screen.findByRole("button", { name: "Oat milk" }));
    todos.find((todo) => todo.text === "Oat milk")!.text = "Soy milk";
    const field = screen.getByRole("textbox", { name: "What’s to be done" });
    fireEvent.change(field, { target: { value: "Oat milk, two" } });
    fireEvent.blur(field);

    const draft = await under("Unsaved to-dos");
    expect(within(draft).getByRole("textbox", { name: "Unsaved wording" })).toHaveValue("Oat milk, two");
    expect(await box("Soy milk")).toBeInTheDocument();
    expect(screen.queryByRole("checkbox", { name: "Oat milk" })).toBeNull();
    expect(todoStore(`u${person}`).unsaved).toBe(true);

    // Even a new row with the old words is a separate row from the draft.
    todos.push(inList("Oat milk", "Groceries"));
    await act(() => todoStore(`u${person}`).load());
    expect(await box("Oat milk")).toBeInTheDocument();
    fireEvent.click(within(draft).getByRole("button", { name: "Discard wording" }));
    expect(screen.queryByRole("region", { name: "Unsaved to-dos" })).toBeNull();
    expect(changes()).toHaveLength(1);
    expect(todoStore(`u${person}`).unsaved).toBe(false);
  });
});

describe("one that couldn't be added", () => {
  const add = async (text: string) => {
    const line = await screen.findByRole("textbox", { name: "Add to Groceries" });
    fireEvent.change(line, { target: { value: text } });
    fireEvent.submit(line);
  };

  it("stays to be tried again, even from another page, and closing the window asks first", async () => {
    open();
    await box("Oat milk");
    before = (what) => (what.startsWith("GET") ? undefined : unreachable());
    await add("Rice");
    expect(await screen.findByText("Not added. Uncloud can’t be reached.")).toBeInTheDocument();
    const closing = new Event("beforeunload", { cancelable: true });
    window.dispatchEvent(closing);
    expect(closing.defaultPrevented).toBe(true);

    cleanup();
    open();
    before = null;
    fireEvent.click(await screen.findByRole("button", { name: "Try again" }));
    await waitFor(() => expect(todos.filter((todo) => todo.text === "Rice")).toHaveLength(1));
    await waitFor(() => expect(screen.queryByText(/Not added/)).toBeNull());
    expect(todoStore(`u${person}`).unsaved).toBe(false);
  });

  it("can send a failed undated addition to a different list after its list disappears", async () => {
    open();
    await under("Groceries");
    lists = lists.filter((list) => list.name !== "Groceries");
    await add("Rice");

    const drafts = await under("Unsaved to-dos");
    expect(within(drafts).getByText("Rice")).toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "Groceries" })).toBeNull();
    expect(within(drafts).getByRole("button", { name: "Try again" })).toBeInTheDocument();
    expect(within(drafts).getByRole("button", { name: "Remove" })).toBeInTheDocument();
    fireEvent.click(within(drafts).getByRole("button", { name: "Choose list…" }));
    fireEvent.click(within(screen.getByRole("dialog", { name: "Add “Rice” to a list" })).getByRole("button", { name: "House" }));

    await waitFor(() => expect(todoStore(`u${person}`).unsaved).toBe(false));
    expect(within(await under("House")).getByRole("checkbox", { name: "Rice" })).toBeInTheDocument();
    const requests = vi.mocked(fetch).mock.calls
      .filter(([, init]) => init?.method === "POST")
      .map(([, init]) => JSON.parse(String(init?.body)));
    expect(requests.map((request) => request.list)).toEqual(["To-dos/Groceries.html", "To-dos/House.html"]);
    expect(requests[0].adding).toBeTruthy();
    expect(requests[1].adding).toBe(requests[0].adding);
  });

  it.each([
    ["at once", false],
    ["tried again after that couldn't be reached either", true],
  ])("is in the list that's chosen, even if it had got to one that's gone since with it in: %s", async (_, failing) => {
    open();
    await under("Groceries");
    after = (what) => {
      if (!what.startsWith("POST")) return;
      // It's added, nobody hears, and then the list is deleted somewhere else.
      lists = lists.filter((list) => list.name !== "Groceries");
      todos = todos.filter((todo) => todo.path !== "To-dos/Groceries.html");
      return unreachable();
    };
    await add("Rice");
    const drafts = await under("Unsaved to-dos");
    after = null;
    if (failing) before = (what) => (what.startsWith("POST") ? unreachable() : undefined);
    fireEvent.click(within(drafts).getByRole("button", { name: "Choose list…" }));
    fireEvent.click(within(screen.getByRole("dialog", { name: "Add “Rice” to a list" })).getByRole("button", { name: "House" }));
    if (failing) {
      const again = await screen.findByRole("button", { name: "Try again" });
      before = null;
      fireEvent.click(again);
    }
    await waitFor(() => expect(todoStore(`u${person}`).unsaved).toBe(false));
    expect(todos.filter((todo) => todo.text === "Rice").map((todo) => todo.list)).toEqual(["House"]);
    expect(await within(await under("House")).findByRole("checkbox", { name: "Rice" })).toBeInTheDocument();
  });

  it("isn't added twice when it was only the answer that was lost", async () => {
    open();
    await box("Oat milk");
    after = (what) => (what.startsWith("POST") ? unreachable() : undefined);
    // The list can't be read either, so nobody here knows.
    await add("Rice");
    fireEvent.click(await screen.findByRole("button", { name: "Try again" }));
    after = null;
    await waitFor(() => expect(screen.queryByText(/Not added/)).toBeNull());
    expect(todos.filter((todo) => todo.text === "Rice")).toHaveLength(1);
  });

  it("is never added as somebody else", async () => {
    open();
    await box("Oat milk");
    let arrive = () => {};
    before = (what) => (what.startsWith("PATCH") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    fireEvent.click(await box("Oat milk"));
    await add("Rice");
    await waitFor(() => expect(changes()).toHaveLength(1));
    unsavedWork.signedInAs("somebody else");
    await act(async () => arrive());
    await act(async () => void (await vi.advanceTimersByTimeAsync(100)));
    expect(changes()).toHaveLength(1);
    // Nor is it that somebody else whose session has ended.
    expect(onSignedOut).not.toHaveBeenCalled();
  });

  it("is added as many times as it was asked for, when some got there and some didn't", async () => {
    open();
    await box("Oat milk");
    let first = true;
    const lose = (what: string) => {
      if (!what.startsWith("POST")) return;
      if (first) first = false;
      else return unreachable();
    };
    // The first is added and nobody hears. The second never gets there.
    before = lose;
    after = (what) => (what.startsWith("POST") ? unreachable() : undefined);
    await add("Rice");
    await add("Rice");
    await waitFor(() => expect(screen.getAllByRole("button", { name: "Try again" })).toHaveLength(2));
    before = after = null;
    fireEvent.click(screen.getAllByRole("button", { name: "Try again" })[0]);
    await waitFor(() => expect(screen.getAllByRole("button", { name: "Try again" })).toHaveLength(1));
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    await waitFor(() => expect(screen.queryByRole("button", { name: "Try again" })).toBeNull());
    expect(todos.filter((todo) => todo.text === "Rice")).toHaveLength(2);
  });

  it("is another than one saying the same that's been added since", async () => {
    open();
    await box("Oat milk");
    before = (what) => (what.startsWith("POST") ? unreachable() : undefined);
    await add("Rice");
    const again = await screen.findByRole("button", { name: "Try again" });
    before = null;
    await add("Rice");
    await waitFor(() => expect(todos.filter((todo) => todo.text === "Rice")).toHaveLength(1));
    fireEvent.click(again);
    await waitFor(() => expect(screen.queryByText(/Not added/)).toBeNull());
    await waitFor(() => expect(todos.filter((todo) => todo.text === "Rice")).toHaveLength(2));
  });

  it("isn't taken for one that says the same for being put back or reworded", async () => {
    open();
    await box("Oat milk");
    before = (what) => (what.startsWith("POST") ? unreachable() : undefined);
    await add("Coffee");
    await screen.findByRole("button", { name: "Try again" });
    before = null;
    // Another Coffee, which was never this one, is in the list by the time it's tried again.
    Object.assign(todos.find((todo) => todo.text === "Coffee")!, { done: false, doneAt: null });
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    await waitFor(() => expect(screen.queryByText(/Not added/)).toBeNull());
    await waitFor(() => expect(todos.filter((todo) => todo.text === "Coffee")).toHaveLength(2));
  });

  it("is still being typed after looking at another page", async () => {
    open();
    fireEvent.change(await screen.findByRole("textbox", { name: "Add a to-do" }), { target: { value: "Buy sta" } });
    cleanup();
    open();
    expect(await screen.findByRole("textbox", { name: "Add a to-do" })).toHaveValue("Buy sta");
  });
});

describe("lists", () => {
  it("are made, renamed and deleted", async () => {
    open();
    fireEvent.click(await screen.findByRole("button", { name: "New list" }));
    let dialog = screen.getByRole("dialog", { name: "New list" });
    fireEvent.change(within(dialog).getByLabelText("Name"), { target: { value: "Studio" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Create" }));
    expect(await under("Studio")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "More for Groceries" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Rename…" }));
    dialog = screen.getByRole("dialog", { name: "Rename “Groceries”" });
    fireEvent.change(within(dialog).getByLabelText("Name"), { target: { value: "Shopping" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Rename" }));
    expect(words(await under("Shopping"))).toEqual(["Oat milk", "Limes"]);

    fireEvent.click(screen.getByRole("button", { name: "More for Shopping" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Delete" }));
    dialog = screen.getByRole("dialog", { name: "Delete “Shopping”?" });
    expect(dialog).toHaveTextContent("Links to it stop working");
    fireEvent.click(within(dialog).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(screen.queryByRole("region", { name: "Shopping" })).toBeNull());
    expect(await screen.findByText("Moved to Trash.")).toBeInTheDocument();
  });
});

describe("a list being renamed", () => {
  const store = () => todoStore(`u${person}`);
  const row = (text: string) => store().rows!.find((one) => one.text === text)!;
  const inHome = () => todos.filter((todo) => todo.path === "To-dos/Home.html").map((todo) => `${todo.text}${todo.done ? " ✓" : ""}`);
  const rename = (from: string, to: string) => {
    fireEvent.click(screen.getByRole("button", { name: `More for ${from}` }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Rename…" }));
    const dialog = screen.getByRole("dialog", { name: `Rename “${from}”` });
    fireEvent.change(within(dialog).getByLabelText("Name"), { target: { value: to } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Rename" }));
  };
  /** Renamed on the host, with the to-dos not read again yet. */
  const renamed = async () => {
    const waiting: (() => void)[] = [];
    before = (what) => (what === "GET /notes/todos" && changes().length > 0 ? new Promise((resolve) => waiting.push(resolve)) : undefined);
    rename("House", "Home");
    await waitFor(() => expect(waiting.length).toBeGreaterThan(0));
    expect(inHome()).not.toHaveLength(0);
    return async () => {
      before = null;
      await act(async () => {
        for (const go of waiting) go();
        await store().settle();
      });
    };
  };

  it("has what's done to its to-dos meanwhile done to them, each the one it was meant for", async () => {
    todos.push(inList("Fix the gate latch", "House"));
    open();
    await box("Call the plumber");
    const arrive = await renamed();
    const twin = store().rows!.filter((one) => one.text === "Fix the gate latch")[1];
    act(() => {
      store().change(row("Call the plumber").key, { done: true });
      store().remove(row("Order firewood").key);
      store().change(twin.key, { text: "Fix the shed door" });
    });
    await arrive();
    await waitFor(() => expect(inHome()).toEqual(["Call the plumber ✓", "Pay the studio rent", "Fix the gate latch", "Fix the shed door"]));
    expect(store().error).toBe("");
    expect(row("Fix the shed door").key).toBe(twin.key);
    expect(words(await under("Home"))).toEqual(["Fix the gate latch", "Fix the shed door"]);
  });

  it("has what's added or moved to it meanwhile, and lets go of what's moved out", async () => {
    open();
    await box("Call the plumber");
    const house = store().lists.find((list) => list.name === "House")!;
    const arrive = await renamed();
    act(() => {
      store().add("Paint", null, house);
      store().change(row("Oat milk").key, { list: house.path });
      store().change(row("Fix the gate latch").key, { list: "To-dos/Groceries.html" });
    });
    await arrive();
    await waitFor(() => expect(inHome()).toEqual(expect.arrayContaining(["Paint", "Oat milk"])));
    expect(inHome()).not.toContain("Fix the gate latch");
    expect(store().error).toBe("");
    expect(store().rows!.some((one) => one.adding)).toBe(false);
  });

  it("keeps what's half typed to add to it", async () => {
    open();
    const field = within(await under("House")).getByRole("textbox", { name: /Add/ });
    fireEvent.change(field, { target: { value: "Buy sta" } });
    rename("House", "Home");
    await waitFor(async () => expect(within(await under("Home")).getByRole("textbox", { name: /Add/ })).toHaveValue("Buy sta"));
  });

  it("says so rather than take one for gone, when they couldn't be read again", async () => {
    open();
    await box("Call the plumber");
    let failing = true;
    before = (what) => (what === "GET /notes/todos" && changes().length > 0 && failing ? unreachable() : undefined);
    rename("House", "Home");
    await waitFor(() => expect(inHome()).toHaveLength(4));
    await act(async () => void (await store().settle()));
    act(() => store().remove(row("Fix the gate latch").key));
    await act(async () => void (await store().settle()));
    expect(inHome()).toContain("Fix the gate latch");
    expect(row("Fix the gate latch")).toBeDefined();
    expect(store().error).not.toBe("");
    failing = false;
    await act(async () => void (await store().load()));
    act(() => store().remove(row("Fix the gate latch").key));
    await waitFor(() => expect(inHome()).not.toContain("Fix the gate latch"));
  });
});

describe("two that say the same", () => {
  it("are both deleted, one straight after the other", async () => {
    todos.push(inList("Oat milk", "Groceries"));
    open();
    await waitFor(() => expect(screen.queryAllByRole("checkbox", { name: "Oat milk" })).toHaveLength(2));
    const store = todoStore(`u${person}`);
    const twins = store.rows!.filter((row) => row.text === "Oat milk");
    act(() => twins.forEach((row) => store.remove(row.key)));
    await act(async () => void (await store.settle()));
    expect(todos.some((todo) => todo.text === "Oat milk")).toBe(false);
  });
});

describe("Done", () => {
  it("has what's been ticked off, the last first, to put back", async () => {
    open();
    await box("Oat milk");
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    expect(words(await under("Today"))).toEqual(["Limes"]);
    expect(words(await under("Yesterday"))).toEqual(["Coffee"]);
    fireEvent.click(await box("Coffee"));
    await waitFor(() => expect(screen.queryByRole("checkbox", { name: "Coffee" })).toBeNull());
    expect(todos.find((todo) => todo.text === "Coffee")!.done).toBe(false);
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(async () => expect(words(await under("Groceries"))).toEqual(["Oat milk", "Limes", "Coffee"]));
  });
});

describe("one put back from Done", () => {
  const untick = async () => {
    open();
    await box("Oat milk");
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    fireEvent.click(await box("Coffee"));
  };

  it("is waited for by closing the window and by signing out", async () => {
    let arrive = () => {};
    before = (what) => (what.startsWith("PATCH") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    await untick();
    await waitFor(() => expect(changes()).toHaveLength(1));
    const closing = new Event("beforeunload", { cancelable: true });
    window.dispatchEvent(closing);
    expect(closing.defaultPrevented).toBe(true);
    let finished: boolean | null = null;
    void unsavedWork.finish().then((done) => (finished = done));
    await act(async () => void (await vi.advanceTimersByTimeAsync(100)));
    expect(finished).toBeNull();
    await act(async () => arrive());
    await waitFor(() => expect(finished).toBe(true));
    expect(todos.find((todo) => todo.text === "Coffee")!.done).toBe(false);
  });

  it("is back in Done when it can't be, says so, and signing out meanwhile asks", async () => {
    let fail = (_: unknown) => {};
    before = (what) => (what.startsWith("PATCH") ? new Promise((_, reject) => (fail = reject)) : undefined);
    await untick();
    await waitFor(() => expect(changes()).toHaveLength(1));
    expect(screen.queryByRole("checkbox", { name: "Coffee" })).toBeNull();
    const finishing = unsavedWork.finish();
    await act(async () => fail(new TypeError("Failed to fetch")));
    expect(await finishing).toBe(false);
    expect(await screen.findByRole("alert")).toHaveTextContent("Uncloud can’t be reached.");
    expect(await box("Coffee")).toBeChecked();
  });
});

describe("in the app", () => {
  it("is under Notes, and a to-do from a note opens that note there", async () => {
    render(<App />);
    const main = await screen.findByRole("navigation", { name: "Main" });
    const names = within(main).getAllByRole("button").map((button) => button.textContent);
    expect(names.slice(3, 5)).toEqual(["Notes", "To-dos"]);
    fireEvent.click(within(main).getByRole("button", { name: "To-dos" }));
    fireEvent.click(within(await under("Tomorrow")).getByRole("button", { name: "Lisbon in March" }));
    expect(await screen.findByRole("heading", { name: "Notes", level: 1 })).toBeInTheDocument();
    expect(within(await screen.findByRole("textbox", { name: "Page" })).getByRole("heading", { name: "Lisbon in March" })).toBeInTheDocument();
  });
});
