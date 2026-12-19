import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import * as calendarTime from "./calendarTime";
import { dayHeading, dayName, quickDays } from "./days";
import { NO_LIST, todoStore } from "./todoStore";
import Todos from "./Todos";
import type { Todo, TodoList } from "./todosApi";
import { unsavedWork } from "./unsaved";

/**
 * The To-dos page (docs/notes.md, To-dos): everything for a day by day, with what's overdue under today; the
 * lists, each opening to what has no day; and each thing done to one shown at once and sent in turn. What
 * matters is that a tick or a word is never lost without being said, nor done to another to-do than the one
 * it was meant for.
 */

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const gone = () => json({ detail: "That to-do isn’t there any more. It may have been changed or deleted somewhere else." }, 404);

let todos: Omit<Todo, "id">[];
let lists: TodoList[];
let archived: TodoList[];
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
const shown = (todo: Omit<Todo, "id">): Todo => ({ ...todo, id: idOf(todo), line: todos.filter((one) => one.path === todo.path).indexOf(todo) });
const inList = (text: string, list: string, day: string | null = null, more: Partial<Todo> = {}): Omit<Todo, "id"> => ({
  text, done: false, doneAt: null, day, time: null, repeat: null, turn: null, next: null, path: `To-dos/${list}.html`, list, note: null, ...more,
} as Omit<Todo, "id">);
const inNote = (text: string, note: string, day: string): Omit<Todo, "id"> => ({
  text, done: false, doneAt: null, day, time: null, repeat: null, turn: null, next: null, line: 0, path: `Notes/${note}.html`, list: null, note,
});

async function serve(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const url = new URL(String(input), "http://localhost");
  const path = url.pathname.replace(/^\/api/, "");
  const method = init?.method ?? "GET";
  const body = init?.body ? JSON.parse(String(init.body)) : null;
  const what = `${method} ${decodeURIComponent(path)}`;
  if (path.startsWith("/notes")) asked.push(body ? `${what} ${JSON.stringify({ ...body, adding: undefined, today: undefined })}` : what);
  await before?.(what);
  const answer = respond(url, path, method, body);
  await after?.(what);
  return answer;
}

/** A list of whoever's signed in. */
const mine = (name: string, open = 0): TodoList => ({ ...NO_LIST, path: `To-dos/${name}.html`, name, open, noList: false });

function respond(url: URL, path: string, method: string, body: Record<string, never> | null): Response {
  const at = url.searchParams.get("path");
  if (path === "/notes/todos" && method === "GET") {
    const since = Date.parse(url.searchParams.get("since")!);
    const away = new Set(archived.map((list) => list.path));
    const there = todos.filter((todo) => (!todo.done || Date.parse(todo.doneAt!) >= since) && !away.has(todo.path));
    return json({ todos: there.map(shown), lists, archived, reading });
  }
  if (path === "/notes/todos/done") {
    const list = url.searchParams.get("list");
    const done = todos.filter((todo) => todo.done && (list === null ? todo.day !== null : todo.path === list));
    return json({ todos: done.map(shown).sort((a, b) => (a.doneAt! < b.doneAt! ? 1 : -1)), next: null });
  }
  if (path === "/notes/todos") {
    const { text, list, adding, ...when } = body as unknown as Todo & { adding: string };
    const there = added.get(adding);
    if (there) return json(there);
    if (!list && !lists.some((one) => one.name === "To-dos")) lists.unshift({ ...NO_LIST, path: "To-dos/To-dos.html" });
    const into = lists.find((one) => one.path === (list ?? "To-dos/To-dos.html"));
    if (!into) return json({ detail: "That list isn’t there any more." }, 404);
    const made = inList(text, into.name, when.day, { time: when.time, repeat: when.repeat });
    todos.push(made);
    added.set(adding, shown(made));
    return json(shown(made));
  }
  if (path === "/notes/lists" && method === "POST") {
    const made = mine(body!.name);
    lists.push(made);
    return json(made);
  }
  if (path === "/notes/lists" && method === "GET") return json({ todos: todos.filter((todo) => todo.path === at && !todo.done).map(shown) });
  if (path === "/notes/lists/archive") {
    const list = [...lists, ...archived].find((one) => one.path === at)!;
    lists = lists.filter((one) => one !== list);
    archived = archived.filter((one) => one !== list);
    (body!.archived ? archived : lists).push(list);
    return json({ archived: body!.archived });
  }
  if (path === "/notes/shared/seen") {
    lists = lists.map((list) => (list.path === at ? { ...list, isNew: false } : list));
    return json({ seen: true });
  }
  if (path === "/notes/shared") {
    lists = lists.filter((list) => list.path !== at);
    return json({ removed: true });
  }
  if (path === "/notes/lists/place") {
    const list = lists.find((one) => one.path === at)!;
    lists = lists.filter((one) => one !== list);
    lists.splice(body!.after ? lists.findIndex((one) => one.path === body!.after) + 1 : lists.filter((one) => one.noList).length, 0, list);
    return json({ placed: true });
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
  const placing = /^\/notes\/todos\/(.+)\/place$/.exec(path)?.[1];
  if (placing) {
    const todo = todos.find((one) => idOf(one) === decodeURIComponent(placing));
    const { day, list, after, before: ahead } = body as unknown as { day: string | null; list: string | null; after?: string; before?: string };
    const beside = todos.find((one) => idOf(one) === (after ?? ahead));
    if (!todo || ((after ?? ahead) && !beside)) return gone();
    if (day === null) Object.assign(todo, { path: list, list: lists.find((one) => one.path === list)!.name });
    else if (!(todo.day !== null && todo.day < "2026-12-16" && day === "2026-12-16")) todo.day = day;
    todos = todos.filter((one) => one !== todo);
    todos.splice(beside ? todos.indexOf(beside) + (after ? 1 : 0) : todos.length, 0, todo);
    return json(shown(todo));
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
    const { list, today: _, ...rest } = body as unknown as { list?: string; today: string } & Partial<Todo>;
    if (rest.done && todo.repeat) {
      // The next of it goes after it, as the host puts it.
      todos.splice(todos.indexOf(todo) + 1, 0, { ...todo, day: todo.next, turn: null });
      Object.assign(todo, { repeat: null, turn: null, next: null });
    }
    Object.assign(todo, rest, rest.day === null ? { time: null, repeat: null, turn: null } : {});
    if (todo.repeat === null || todo.turn === todo.day) todo.turn = null;
    if (rest.done !== undefined) todo.doneAt = rest.done ? new Date().toISOString() : null;
    if (list) Object.assign(todo, { path: list, list: lists.find((one) => one.path === list)!.name });
    return json(shown(todo));
  }
  if (path === "/session")
    return json({ setupNeeded: false, hostConfigured: true, user: { id: `u${person}`, username: "ada", displayName: "Ada", isAdmin: false, createdAt: "", disabledAt: null } });
  if (path === "/library") return json({ rootPath: "/ada", name: "Uncloud", hostRoot: null, canPickFolder: false });
  if (path === "/files/page") return json({ html: '<meta name="generator" content="Uncloud"><h1>Lisbon in March</h1>', kind: "uncloud", editable: true });
  if (path === "/notes") return json({ notes: [], next: null, reading: 0 });
  if (path === "/notes/notebooks") return json({ notebooks: [], notes: 1, reading: 0, sharedNotebooks: [], anyShared: false, others: false });
  return json({ detail: "Not available here." }, 404);
}

const onOpenNote = vi.fn();
const onSignedOut = vi.fn();
const onSawShared = vi.fn();
const open = () =>
  render(
    <Todos userId={`u${person}`} onSignedOut={onSignedOut} onOpenNote={onOpenNote} onShowFile={() => {}} isAdmin={false} onShowLinks={() => {}} onSawShared={onSawShared} />,
  );

const under = (heading: string) => screen.findByRole("region", { name: heading });
const words = (region: HTMLElement) => within(region).queryAllByRole("checkbox").map((box) => box.getAttribute("aria-label"));
/** Its box under its day, or in its list when it has none. One with both has another there. */
const box = async (text: string) => (await screen.findAllByRole("checkbox", { name: text }))[0];
const changes = () => asked.filter((one) => !one.startsWith("GET"));
const unreachable = () => Promise.reject(new TypeError("Failed to fetch"));

beforeEach(() => {
  // A Wednesday, where the browser's weeks start on a Sunday.
  vi.useFakeTimers({ now: new Date(2026, 11, 16, 12), shouldAdvanceTime: true });
  person++;
  asked = [];
  reading = 0;
  added = new Map();
  archived = [];
  before = after = null;
  lists = [
    { ...mine("Groceries", 2), shared: true },
    mine("House", 3),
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
    // What's completed isn't there, whenever that was.
    expect(words(await under("Groceries"))).toEqual(["Oat milk"]);
    // A list has everything in it, as its page has them, with its day.
    const house = await under("House");
    expect(words(house)).toEqual(["Call the plumber", "Pay the studio rent", "Order firewood", "Fix the gate latch"]);
    expect(within(house).getAllByRole("listitem").map((line) => line.querySelector(".todos-about")?.textContent ?? "")).toEqual(["Today", "Friday", "Dec 21", ""]);
    expect(within(house).getByLabelText("4 to do")).toBeInTheDocument();
    expect(within(await under("Groceries")).getByRole("img", { name: "Shared by link" })).toBeInTheDocument();
  });

  it("is one to-do wherever it's shown: ticked in its list, it's ticked under its day", async () => {
    open();
    fireEvent.click(within(await under("House")).getByRole("checkbox", { name: "Call the plumber" }));
    for (const one of screen.getAllByRole("checkbox", { name: "Call the plumber" })) expect(one).toBeChecked();
    expect(screen.getAllByRole("checkbox", { name: "Call the plumber" })).toHaveLength(2);
    await waitFor(() => expect(changes()).toHaveLength(1));
  });

  it("open the note they're in", async () => {
    open();
    fireEvent.click(within(await under("Tomorrow")).getByRole("button", { name: "Lisbon in March" }));
    expect(onOpenNote).toHaveBeenCalledWith("Notes/Lisbon in March.html");
  });

  it("are added with a day, a time, a repeat and a list, or to a list with none, one after another", async () => {
    open();
    const line = await screen.findByRole("textbox", { name: "Add a to-do" });
    await box("Oat milk");
    fireEvent.change(screen.getByRole("combobox", { name: "List" }), { target: { value: "To-dos/House.html" } });
    fireEvent.click(screen.getByRole("button", { name: "Day: Today" }));
    fireEvent.click(screen.getByRole("button", { name: "Tomorrow" }));
    const time = screen.getByRole("textbox", { name: "Time" });
    fireEvent.change(time, { target: { value: "3" } });
    // Said as it's typed, so that nothing beside it moves as it's pressed.
    expect(screen.getByRole("button", { name: "Day: Tomorrow, 3 PM" })).toBeInTheDocument();
    // Its Enter is for the time, and not for the line it's over.
    expect(fireEvent.keyDown(time, { key: "Enter" })).toBe(false);
    fireEvent.change(screen.getByRole("combobox", { name: "Repeat" }), { target: { value: "week" } });
    expect(screen.getByRole("button", { name: "Day: Tomorrow, 3 PM, every thursday" })).toHaveTextContent("Tomorrow, 3 PM");
    fireEvent.change(line, { target: { value: " Sand the  door " } });
    fireEvent.submit(line);
    expect(line).toHaveValue("");
    // The next is for the same day, and in no list unless it's said.
    expect(screen.getByRole("button", { name: "Day: Tomorrow" })).toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: "List" })).toHaveDisplayValue("No list");
    expect(words(await under("Tomorrow"))).toEqual(["Book flights", "Sand the door"]);

    const add = screen.getByRole("textbox", { name: "Add to Groceries" });
    for (const text of ["Rice", "Dish soap"]) {
      fireEvent.change(add, { target: { value: text } });
      fireEvent.submit(add);
    }
    await waitFor(() => expect(changes()).toHaveLength(3));
    expect(changes()).toEqual([
      'POST /notes/todos {"text":"Sand the door","day":"2026-12-17","time":"15:00","repeat":"FREQ=WEEKLY;BYDAY=TH","list":"To-dos/House.html"}',
      'POST /notes/todos {"text":"Rice","day":null,"time":null,"repeat":null,"list":"To-dos/Groceries.html"}',
      'POST /notes/todos {"text":"Dish soap","day":null,"time":null,"repeat":null,"list":"To-dos/Groceries.html"}',
    ]);
    await waitFor(async () => expect(words(await under("Groceries"))).toEqual(["Oat milk", "Rice", "Dish soap"]));
  });

  it("are added to a list as what's typed is left, so it never only looks as though it was", async () => {
    open();
    const line = await screen.findByRole("textbox", { name: "Add to Groceries" });
    await box("Oat milk");
    line.focus();
    fireEvent.change(line, { target: { value: "Pay the fee" } });
    // Somebody looking at another window is still typing.
    fireEvent.blur(line);
    expect(changes()).toEqual([]);
    act(() => line.blur());
    expect(line).toHaveValue("");
    expect(words(await under("Groceries"))).toEqual(["Oat milk", "Pay the fee"]);
    await waitFor(() => expect(changes()).toHaveLength(1));
    fireEvent.change(line, { target: { value: "Nothing" } });
    fireEvent.keyDown(line, { key: "Escape" });
    expect(line).toHaveValue("");
    fireEvent.blur(line);
    expect(changes()).toHaveLength(1);

    // The line at the top has choices beside what's typed, and a button while there's something to add.
    expect(screen.queryByRole("button", { name: "Add" })).toBeNull();
    fireEvent.change(screen.getByRole("textbox", { name: "Add a to-do" }), { target: { value: "Pay taxes" } });
    fireEvent.change(screen.getByRole("combobox", { name: "List" }), { target: { value: "To-dos/House.html" } });
    fireEvent.click(screen.getByRole("button", { name: "Add" }));
    expect(words(await under("Today"))).toContain("Pay taxes");
    expect(words(await under("House"))).toContain("Pay taxes");
  });

  it("go in no list unless one's chosen, before there's anywhere for those too", async () => {
    lists = [];
    todos = [];
    open();
    const line = await screen.findByRole("textbox", { name: "Add a to-do" });
    fireEvent.click(screen.getByRole("button", { name: "Day: Today" }));
    fireEvent.click(screen.getByRole("button", { name: "No day" }));
    fireEvent.change(line, { target: { value: "Buy stamps" } });
    fireEvent.submit(line);
    await waitFor(() => expect(changes()).toEqual(['POST /notes/todos {"text":"Buy stamps","day":null,"time":null,"repeat":null,"list":null}']));
    await waitFor(async () => expect(words(await under("No list"))).toEqual(["Buy stamps"]));
    const add = screen.getByRole("textbox", { name: "Add to No list" });
    fireEvent.change(add, { target: { value: "Find the key" } });
    fireEvent.submit(add);
    await waitFor(() => expect(changes()[1]).toContain('"list":"To-dos/To-dos.html"'));
    expect(words(await under("No list"))).toEqual(["Buy stamps", "Find the key"]);
    // It isn't a list to be renamed, shared, archived or deleted.
    expect(within(await under("No list")).queryByRole("button", { name: /More for/ })).toBeNull();
  });

  it("are given a day, or have it taken away, which for a note's line takes it off the page", async () => {
    open();
    const gate = (await box("Fix the gate latch")).closest("li")!;
    fireEvent.click(within(gate).getByRole("button", { name: "Add a day" }));
    fireEvent.click(within(gate).getByRole("button", { name: "Friday" }));
    fireEvent.change(within(gate).getByRole("textbox", { name: "Time" }), { target: { value: "930" } });
    // It's where it was until that's everything, and what's typed counts though nothing but the page was pressed.
    expect(changes()).toEqual([]);
    fireEvent.pointerDown(document.body);
    expect(words(await under("Friday"))).toEqual(["Pay the studio rent", "Fix the gate latch"]);
    expect(within(await under("Friday")).getByText("9:30 AM")).toBeInTheDocument();
    const flights = (await box("Book flights")).closest("li")!;
    fireEvent.click(within(flights).getByRole("button", { name: "Change the day" }));
    fireEvent.click(within(flights).getByRole("button", { name: "No day" }));
    await waitFor(() => expect(screen.queryByRole("checkbox", { name: "Book flights" })).toBeNull());
    expect(changes().map((one) => one.split(" {")[1])).toEqual(['"day":"2026-12-18","time":"09:30"}', '"day":null}']);
  });

  it("keep the date choices in place while a time is committed by moving focus", async () => {
    open();
    const row = (await box("Fix the gate latch")).closest("li")!;
    fireEvent.click(within(row).getByRole("button", { name: "Add a day" }));
    const picker = within(within(row).getByRole("dialog", { name: "Day" }));
    const time = picker.getByRole("textbox", { name: "Time" });
    expect(picker.queryByRole("button", { name: "No day" })).toBeNull();
    act(() => time.focus());
    fireEvent.change(time, { target: { value: "9" } });
    const noDay = picker.getByRole("button", { name: "No day" });
    // Nor does it come and go as a time is typed, between what's one so far and what isn't.
    for (const typed of ["9:", "9:3", "9:30", "", "930"]) {
      fireEvent.change(time, { target: { value: typed } });
      expect(picker.queryByRole("button", { name: "No day" })).toBe(noDay);
    }
    const tomorrow = picker.getByRole("button", { name: "Tomorrow" });
    fireEvent.pointerDown(tomorrow);
    act(() => tomorrow.focus());
    expect(picker.getByRole("button", { name: "No day" })).toBe(noDay);
    fireEvent.click(tomorrow);
    fireEvent.pointerDown(document.body);
    await waitFor(() => expect(changes().map((one) => one.split(" {")[1])).toEqual(['"day":"2026-12-17","time":"09:30"}']));
  });

  it("have any time that's typed, and say what it's read as", async () => {
    todos = [inList("Take the pie out", "House", "2026-12-16", { time: "14:00" })];
    open();
    const row = (await box("Take the pie out")).closest("li")!;
    const change = within(row).getByRole("button", { name: "Change the day" });
    const time = () => within(row).getByRole("textbox", { name: "Time" });
    const type = (typed: string) => fireEvent.change(time(), { target: { value: typed } });
    const reads = () => within(row).getByRole("status").textContent;
    fireEvent.click(change);
    expect(time()).toHaveValue("2 PM");
    type("3:4");
    expect(time()).not.toHaveAttribute("aria-invalid");
    type("3:47");
    expect(reads()).toBe("3:47 PM");
    type("3:87");
    expect(time()).toHaveAttribute("aria-invalid", "true");
    expect(reads()).toBe("");
    // Left like that, it's the time it was.
    act(() => time().focus());
    act(() => time().blur());
    expect(time()).toHaveValue("2 PM");
    act(() => time().focus());
    type("10:");
    expect(reads()).toBe("");
    fireEvent.keyDown(time(), { key: "Enter" });
    expect(time()).toHaveValue("2 PM");

    // Escape is the way to think better of it.
    type("4");
    fireEvent.keyDown(time(), { key: "Escape" });
    expect(within(row).queryByRole("dialog")).toBeNull();
    expect(changes()).toEqual([]);

    // Its own button shuts it, with what was typed.
    fireEvent.click(change);
    type("347p");
    fireEvent.click(change);
    expect(within(row).queryByRole("dialog")).toBeNull();
    await waitFor(() => expect(changes().map((one) => one.split(" {")[1])).toEqual(['"time":"15:47"}']));
    expect(within(await under("Today")).getByText("3:47 PM")).toBeInTheDocument();
  });

  it("show localized times beside a format that can be edited", async () => {
    const format = new Intl.DateTimeFormat("zh-TW", { hour: "numeric", minute: "2-digit" });
    const localTime = vi.spyOn(calendarTime, "timeWords").mockImplementation((date) => format.format(date));
    try {
      todos = [inList("Take the pie out", "House", "2026-12-16", { time: "15:40" })];
      open();
      const row = within((await box("Take the pie out")).closest("li")!);
      fireEvent.click(row.getByRole("button", { name: "Change the day" }));
      const time = row.getByRole("textbox", { name: "Time" }) as HTMLInputElement;
      expect(time).toHaveValue("3:40 PM");
      fireEvent.change(time, { target: { value: time.value.replace(":40", ":45") } });
      expect(row.getByRole("status")).toHaveTextContent("下午3:45");
      fireEvent.pointerDown(document.body);
      await waitFor(() => expect(changes().map((one) => one.split(" {")[1])).toEqual(['"time":"15:45"}']));
    } finally {
      localTime.mockRestore();
    }
  });

  it("are added without a time that was thought better of, though Escape puts the cursor back on its button", async () => {
    open();
    const day = await screen.findByRole("button", { name: "Day: Today" });
    act(() => day.focus());
    fireEvent.click(day);
    const time = screen.getByRole("textbox", { name: "Time" });
    act(() => time.focus());
    fireEvent.change(time, { target: { value: "3p" } });
    expect(day).toHaveAccessibleName("Day: Today, 3 PM");
    fireEvent.keyDown(time, { key: "Escape" });
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(day).toHaveFocus();
    expect(day).toHaveAccessibleName("Day: Today");
  });

  it("have their time taken away with the day left, by its button or by typing nothing", async () => {
    todos = [inList("Take the pie out", "House", "2026-12-16", { time: "14:00" }), inList("Call Sam", "House", "2026-12-16", { time: "15:00" })];
    open();
    const pie = (await box("Take the pie out")).closest("li")!;
    fireEvent.click(within(pie).getByRole("button", { name: "Change the day" }));
    fireEvent.click(within(pie).getByRole("button", { name: "No time" }));
    expect(within(pie).queryByRole("button", { name: "No time" })).toBeNull();
    fireEvent.pointerDown(document.body);
    const sam = (await box("Call Sam")).closest("li")!;
    fireEvent.click(within(sam).getByRole("button", { name: "Change the day" }));
    fireEvent.change(within(sam).getByRole("textbox", { name: "Time" }), { target: { value: "" } });
    fireEvent.pointerDown(document.body);
    await waitFor(() => expect(changes().map((one) => one.split(" {")[1])).toEqual(['"time":null}', '"time":null}']));
  });

  it("say how often they come back, and where they're from, under what's to be done", async () => {
    todos = [
      inList("Water the ferns", "House", "2026-12-16", { time: "09:00", repeat: "FREQ=WEEKLY;BYDAY=WE", next: "2026-12-23" }),
      inNote("Book flights", "Lisbon in March", "2026-12-16"),
      inList("Fix the gate latch", "House"),
    ];
    open();
    const [ferns, flights] = within(await under("Today")).getAllByRole("listitem");
    expect(ferns.querySelector(".todos-about")).toHaveTextContent(/^9 AM\s?Weekly\s?House$/);
    expect(within(ferns).getByText("9 AM")).toHaveClass("overdue");
    expect(within(ferns).getByRole("img", { name: "Every Wednesday" })).toBeInTheDocument();
    expect(flights.querySelector(".todos-about")).toHaveTextContent(/^Lisbon in March$/);
    const [inHouse, latch] = within(await under("House")).getAllByRole("listitem");
    expect(inHouse.querySelector(".todos-about")).toHaveTextContent(/^Today, 9 AM\s?Weekly$/);
    // With nothing to say there's no line for it.
    expect(latch.querySelector(".todos-about")).toBeNull();
  });

  it.each([false, true])("keeps a polled time when closing a picker that did not edit it (day edit: %s)", async (editDay) => {
    todos = [inList("Early", "House", "2026-12-16", { time: "09:00" })];
    open();
    const row = within((await within(await under("House")).findByRole("checkbox", { name: "Early" })).closest("li")!);
    fireEvent.click(row.getByRole("button", { name: "Change the day" }));
    todos[0].time = "10:00";
    const store = todoStore(`u${person}`);
    await act(() => store.load());
    expect(row.getByText("Today, 10 AM")).toBeInTheDocument();

    if (editDay) fireEvent.click(row.getByRole("button", { name: "Tomorrow" }));
    fireEvent.pointerDown(document.body);
    await act(async () => { await store.settle(); });

    expect(changes().map((one) => one.split(" {")[1])).toEqual(editDay ? ['"day":"2026-12-17"}'] : []);
    expect(todos[0].time).toBe("10:00");
  });

  it("say when their time has gone by, and that they come back", async () => {
    todos = [
      inList("Early", "House", "2026-12-16", { time: "09:00" }),
      inList("Late", "House", "2026-12-16", { time: "15:30", repeat: "FREQ=WEEKLY;INTERVAL=2;BYDAY=WE,FR", next: "2026-12-18" }),
      inList("Before", "House", "2026-12-14", { time: "15:00" }),
    ];
    open();
    const day = within(await under("Today"));
    expect(day.getByText("9 AM")).toHaveClass("overdue");
    expect(day.getByText("3:30 PM")).not.toHaveClass("overdue");
    expect(day.getByText("Monday, 3 PM")).toHaveClass("overdue");
    expect(day.getByRole("img", { name: "Every 2 weeks on Wed, Fri" })).toBeInTheDocument();
    const house = within(await under("House"));
    expect(house.getByText("Today, 9 AM")).toHaveClass("overdue");
    expect(house.getByText("Today, 3:30 PM")).not.toHaveClass("overdue");
  });

  it("come back on their next day once they're ticked, or can be skipped to it", async () => {
    const weekly = { time: "19:00", repeat: "FREQ=WEEKLY;BYDAY=WE", next: "2026-12-23" };
    todos = [inList("Bins", "House", "2026-12-16", weekly), inList("Plants", "House", "2026-12-16", weekly)];
    open();
    fireEvent.click(await box("Bins"));
    expect(words(await under("Wednesday, December 23"))).toEqual(["Bins"]);
    expect(within(await under("Today")).getByRole("checkbox", { name: "Bins" })).toBeChecked();
    const plants = (await box("Plants")).closest("li")!;
    fireEvent.click(within(plants).getByRole("button", { name: "More" }));
    fireEvent.click(within(plants).getByRole("menuitem", { name: "Skip to Dec 23" }));
    await waitFor(async () => expect(words(await under("Wednesday, December 23"))).toContain("Plants"));
    await waitFor(() => expect(changes().at(-1)).toContain('{"day":"2026-12-23","turn":null}'));
  });

  describe("that repeat", () => {
    const monthly = { repeat: "FREQ=MONTHLY;BYMONTHDAY=23", next: "2027-01-23" };
    const sent = () => changes().map((one) => JSON.parse(one.slice(one.indexOf(" {") + 1)) as object);
    const which = () => screen.queryByRole("group", { name: "Which to move" });
    const press = (name: string) => fireEvent.click(screen.getByRole("button", { name }));
    const repeats = () => (screen.getByRole("combobox", { name: "Repeat" }) as HTMLSelectElement).selectedOptions[0].textContent;
    const choose = async (text: string) => {
      const row = (await within(await under("House")).findByRole("checkbox", { name: text })).closest("li")!;
      fireEvent.click(within(row).getByRole("button", { name: "Change the day" }));
    };
    const shut = async () => {
      fireEvent.pointerDown(document.body);
      await act(async () => { await todoStore(`u${person}`).settle(); });
    };

    it("are moved one at a time, or all of them", async () => {
      todos = [inList("Rent", "House", "2026-12-23", monthly)];
      open();
      await choose("Rent");
      expect(which()).toBeNull();
      press("Monday, December 21");
      expect(within(which()!).getByRole("button", { pressed: true })).toHaveTextContent("Just this one");
      expect(repeats()).toBe("Every month on the 23rd");
      await shut();
      expect(sent()).toEqual([{ day: "2026-12-21", turn: "2026-12-23" }]);

      // It can still be all of them, or go back where it was.
      await choose("Rent");
      press("All of them");
      expect(repeats()).toBe("Every month on the 21st");
      press("Just this one");
      expect(repeats()).toBe("Every month on the 23rd");
      press("Wednesday, December 23");
      expect(which()).toBeNull();
      press("Tuesday, December 22");
      press("All of them");
      press("Monday, December 21");
      expect(within(which()!).getByRole("button", { pressed: true })).toHaveTextContent("All of them");
      await shut();
      expect(sent().at(-1)).toEqual({ repeat: "FREQ=MONTHLY;BYMONTHDAY=21", turn: null });
    });

    it("say it's all of them where how they repeat doesn't", async () => {
      todos = [inList("Plants", "House", "2026-12-18", { repeat: "FREQ=DAILY;INTERVAL=3", next: "2026-12-21" })];
      open();
      await choose("Plants");
      press("Saturday, December 19");
      press("All of them");
      await shut();
      expect(sent()).toEqual([{ day: "2026-12-19", turn: null }]);
    });

    it("are only moved by themselves when they're on several days of the week", async () => {
      todos = [inList("Post", "House", "2026-12-18", { repeat: "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR", next: "2026-12-21" })];
      open();
      await choose("Post");
      press("Saturday, December 19");
      expect(which()).toBeNull();
      await shut();
      expect(sent()).toEqual([{ day: "2026-12-19", turn: "2026-12-18" }]);
    });

    it("go on from the turn they're for when how they repeat is changed", async () => {
      todos = [inList("Rent", "House", "2026-12-21", { ...monthly, turn: "2026-12-23" })];
      open();
      await choose("Rent");
      fireEvent.change(screen.getByRole("combobox", { name: "Repeat" }), { target: { value: "year" } });
      expect(repeats()).toBe("Every December 23");
      await shut();
      expect(sent()).toEqual([{ repeat: "FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=23", turn: "2026-12-23" }]);
      await choose("Rent");
      fireEvent.change(screen.getByRole("combobox", { name: "Repeat" }), { target: { value: "never" } });
      expect(which()).toBeNull();
      await shut();
      expect(sent().at(-1)).toEqual({ repeat: null });
    });

    it("start a new repeat from the task's day while removing its old repeat is still pending", async () => {
      todos = [inList("Rent", "House", "2026-12-21", { ...monthly, turn: "2026-12-23" })];
      open();
      await choose("Rent");
      let arrive = () => {};
      before = (what) => (what.startsWith("PATCH") ? new Promise((resolve) => (arrive = resolve)) : undefined);
      fireEvent.change(screen.getByRole("combobox", { name: "Repeat" }), { target: { value: "never" } });
      fireEvent.pointerDown(document.body);
      await waitFor(() => expect(sent()).toEqual([{ repeat: null }]));
      await choose("Rent");
      fireEvent.change(screen.getByRole("combobox", { name: "Repeat" }), { target: { value: "month" } });
      expect(repeats()).toBe("Every month on the 21st");
      fireEvent.pointerDown(document.body);
      before = null;
      await act(async () => { arrive(); await todoStore(`u${person}`).settle(); });
      expect(sent().at(-1)).toEqual({ repeat: "FREQ=MONTHLY;BYMONTHDAY=21", turn: null });
    });

    it("restore the prior turn if removing the repeat fails", async () => {
      todos = [inList("Rent", "House", "2026-12-21", { ...monthly, turn: "2026-12-23" })];
      open();
      await choose("Rent");
      before = () => unreachable();
      fireEvent.change(screen.getByRole("combobox", { name: "Repeat" }), { target: { value: "never" } });
      await shut();
      await choose("Rent");
      expect(repeats()).toBe("Every month on the 23rd");
      expect(todoStore(`u${person}`).rows!.find((row) => row.text === "Rent")?.turn).toBe("2026-12-23");
    });

    it("have no others to leave alone before they're added", async () => {
      open();
      fireEvent.click(await screen.findByRole("button", { name: "Day: Today" }));
      fireEvent.change(screen.getByRole("combobox", { name: "Repeat" }), { target: { value: "month" } });
      fireEvent.pointerDown(document.body);
      fireEvent.click(await screen.findByRole("button", { name: /^Day: Today, every month/ }));
      press("Monday, December 21");
      expect(which()).toBeNull();
      expect(repeats()).toBe("Every month on the 21st");
    });
  });

  it("are reworded, moved and deleted in a list, and not in a note", async () => {
    open();
    const passport = (await box("Renew passport")).closest("li")!;
    expect(within(passport).queryByRole("button", { name: "Renew passport" })).toBeNull();
    fireEvent.click(within(passport).getByRole("button", { name: "More" }));
    expect(within(passport).getAllByRole("menuitem").map((item) => item.textContent)).toEqual(["Day, time, repeat…", "Open the note"]);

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
    fireEvent.click(within(screen.getByRole("dialog", { name: "Add “Rice”" })).getByRole("button", { name: "House" }));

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
    fireEvent.click(within(screen.getByRole("dialog", { name: "Add “Rice”" })).getByRole("button", { name: "House" }));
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
    await waitFor(async () => expect(words(await under("Shopping"))).toEqual(["Oat milk"]));

    fireEvent.click(screen.getByRole("button", { name: "More for Shopping" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Delete" }));
    dialog = screen.getByRole("dialog", { name: "Delete “Shopping”?" });
    expect(dialog).toHaveTextContent("It stops being shared");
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
    expect(words(await under("Home"))).toEqual(["Call the plumber", "Pay the studio rent", "Fix the gate latch", "Fix the shed door"]);
  });

  it("has what's added or moved to it meanwhile, and lets go of what's moved out", async () => {
    open();
    await box("Call the plumber");
    const house = store().lists.find((list) => list.name === "House")!;
    const arrive = await renamed();
    act(() => {
      store().add("Paint", { day: null, time: null, repeat: null, turn: null }, house);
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

  it("takes what's done to its to-dos meanwhile with it", async () => {
    todos.push(inList("Rice noodles", "Groceries"));
    open();
    await box("Oat milk");
    let arrive = () => {};
    before = (what) => (what === "PATCH /notes/lists" ? new Promise((resolve) => (arrive = resolve)) : undefined);
    rename("Groceries", "Shopping");
    await waitFor(() => expect(changes()).toHaveLength(1));
    // All by the name it had, which it hasn't by the time they're sent.
    fireEvent.click(await box("Oat milk"));
    const rice = (await box("Rice noodles")).closest("li")!;
    fireEvent.click(within(rice).getByRole("button", { name: "More" }));
    fireEvent.click(within(rice).getByRole("menuitem", { name: "Delete" }));
    const line = screen.getByRole("textbox", { name: "Add to Groceries" });
    fireEvent.change(line, { target: { value: "Rice" } });
    fireEvent.submit(line);
    before = null;
    await act(async () => arrive());
    await waitFor(() => expect(todoStore(`u${person}`).unsaved).toBe(false));
    expect(todos.find((todo) => todo.text === "Oat milk")).toMatchObject({ done: true, path: "To-dos/Shopping.html" });
    expect(todos.find((todo) => todo.text === "Rice")).toMatchObject({ path: "To-dos/Shopping.html" });
    expect(todos.map((todo) => todo.text)).not.toContain("Rice noodles");
    expect(screen.queryByRole("alert")).toBeNull();
    expect(words(await under("Shopping"))).toEqual(["Oat milk", "Rice"]);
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

  it("aren't taken for each other once one has been moved, until they've been read again", async () => {
    todos.push(inList("Oat milk", "Groceries", "2026-12-18"));
    open();
    await waitFor(async () => expect(words(await under("Groceries"))).toEqual(["Oat milk", "Oat milk"]));
    const store = todoStore(`u${person}`);
    const [first, second] = store.rows!.filter((row) => row.text === "Oat milk").sort((a, b) => a.line - b.line);
    const groceries = store.lists.find((list) => list.name === "Groceries")!;
    act(() => {
      store.place(first.key, [second.key, first.key], { list: groceries });
      store.change(second.key, { done: true });
    });
    await act(async () => void (await store.settle()));
    expect(todos.some((todo) => todo.text === "Oat milk" && todo.done)).toBe(false);
    expect(store.error).toBe("This to-do has changed. Try again in a moment.");
    await waitFor(() => expect(store.rows!.every((row) => row.id !== "")).toBe(true));
    act(() => store.change(store.rows!.find((row) => row.day === "2026-12-18" && row.text === "Oat milk")!.key, { done: true }));
    await act(async () => void (await store.settle()));
    expect(todos.filter((todo) => todo.text === "Oat milk" && todo.done).map((todo) => todo.day)).toEqual(["2026-12-18"]);
  });
});

/** As a pointer does it, with everything where it's said to be: nothing has a place of its own here. */
function drag(handle: HTMLElement, onto: HTMLElement, after: boolean) {
  onto.getBoundingClientRect = () => ({ top: 100, height: 40, bottom: 140, left: 0, right: 100, width: 100 }) as DOMRect;
  document.elementFromPoint = () => onto;
  fireEvent.pointerDown(handle, { button: 0, clientX: 5, clientY: 300 });
  fireEvent.pointerMove(window, { clientX: 50, clientY: after ? 135 : 105 });
  expect(onto).toHaveClass(after ? "drop-after" : "drop-before");
  fireEvent.pointerUp(window);
}

describe("their order", () => {
  const line = async (text: string) => (await box(text)).closest("li")!;
  const handle = (text: string) => screen.getAllByRole("button", { name: `Move ${text}` })[0];

  it("is what somebody drags them into, on a day, to another, and in and between lists", async () => {
    open();
    drag((await box("Call the plumber"), handle("Call the plumber")), await line("Renew passport"), false);
    expect(words(await under("Today"))).toEqual(["Call the plumber", "Renew passport"]);
    drag(handle("Order firewood"), await line("Book flights"), true);
    expect(words(await under("Tomorrow"))).toEqual(["Book flights", "Order firewood"]);
    drag(handle("Oat milk"), await line("Fix the gate latch"), true);
    expect(words(await under("House")).at(-1)).toBe("Oat milk");
    // In its list, one with a day is moved on the list's page, and is for the day it was.
    const house = within(await under("House"));
    drag(house.getByRole("button", { name: "Move Pay the studio rent" }), house.getByRole("checkbox", { name: "Oat milk" }).closest("li")!, true);
    expect(words(await under("House")).slice(-2)).toEqual(["Oat milk", "Pay the studio rent"]);
    expect(words(await under("Friday"))).toEqual(["Pay the studio rent"]);
    await waitFor(() => expect(changes()).toHaveLength(4));
    expect(changes()).toEqual([
      'POST /notes/todos/To-dos-House-html|Call-the-plumber/place {"day":"2026-12-16","list":null,"before":"Notes-Lisbon-in-March-html|Renew-passport"}',
      'POST /notes/todos/To-dos-House-html|Order-firewood/place {"day":"2026-12-17","list":null,"after":"Notes-Lisbon-in-March-html|Book-flights"}',
      'POST /notes/todos/To-dos-Groceries-html|Oat-milk/place {"day":null,"list":"To-dos/House.html","after":"To-dos-House-html|Fix-the-gate-latch"}',
      'POST /notes/todos/To-dos-House-html|Pay-the-studio-rent/place {"day":null,"list":"To-dos/House.html","after":"To-dos-House-html|Oat-milk"}',
    ]);
    expect(todos.find((todo) => todo.text === "Pay the studio rent")!.day).toBe("2026-12-18");
    // What's overdue is still for the day it was for.
    expect(todos.find((todo) => todo.text === "Renew passport")!.day).toBe("2026-12-14");
  });

  it("is changed with the arrow keys too, and is back as it was when it can't be, or with Escape", async () => {
    open();
    await box("Call the plumber");
    before = (what) => (what.startsWith("POST") ? unreachable() : undefined);
    fireEvent.keyDown(handle("Call the plumber"), { key: "ArrowUp" });
    expect(words(screen.getByRole("region", { name: "Today" }))).toEqual(["Call the plumber", "Renew passport"]);
    expect(await screen.findByRole("alert")).toHaveTextContent("Uncloud can’t be reached.");
    expect(words(await under("Today"))).toEqual(["Renew passport", "Call the plumber"]);
    before = null;
    const onto = await line("Renew passport");
    document.elementFromPoint = () => onto;
    fireEvent.pointerDown(handle("Call the plumber"), { button: 0, clientY: 300 });
    fireEvent.pointerMove(window, { clientY: 10 });
    fireEvent.keyDown(window, { key: "Escape" });
    fireEvent.pointerUp(window);
    expect(words(await under("Today"))).toEqual(["Renew passport", "Call the plumber"]);
    expect(changes()).toHaveLength(1);
  });

  it("has nothing dragged from a day into a list, nor the other way", async () => {
    open();
    const latch = await line("Fix the gate latch");
    document.elementFromPoint = () => latch;
    fireEvent.pointerDown(handle("Call the plumber"), { button: 0, clientY: 300 });
    fireEvent.pointerMove(window, { clientY: 10 });
    fireEvent.pointerUp(window);
    expect(changes()).toEqual([]);
  });

  it("is the lists' too, and a new one or one put back is last", async () => {
    open();
    await box("Oat milk");
    drag(handle("House"), await under("Groceries"), false);
    const names = () => screen.getAllByRole("button", { expanded: true }).map((button) => button.textContent);
    expect(names()).toEqual(["No list", "House", "Groceries"]);
    await waitFor(() => expect(changes()).toEqual(['POST /notes/lists/place {"after":null}']));
    expect(names()).toEqual(["No list", "House", "Groceries"]);
  });
});

describe("many lists", () => {
  const many = ["Groceries", "House", "Studio", "Garden", "Films"];
  beforeEach(() => {
    lists = many.map((name) => mine(name));
  });

  it("are each a line until they're opened, which is remembered", async () => {
    open();
    const groceries = await screen.findByRole("button", { name: "Groceries" });
    expect(groceries).toHaveAttribute("aria-expanded", "false");
    expect(screen.queryByRole("checkbox", { name: "Oat milk" })).toBeNull();
    expect(within(await under("Groceries")).getByLabelText("1 to do")).toBeInTheDocument();
    fireEvent.click(groceries);
    expect(await box("Oat milk")).toBeInTheDocument();
    cleanup();
    open();
    expect(await box("Oat milk")).toBeInTheDocument();
    expect(screen.queryByRole("checkbox", { name: "Fix the gate latch" })).toBeNull();
  });

  it("are archived with everything in them, which can be undone there or put back later", async () => {
    open();
    await box("Call the plumber");
    const archive = () => {
      fireEvent.click(screen.getByRole("button", { name: "More for House" }));
      fireEvent.click(screen.getByRole("menuitem", { name: "Archive" }));
    };
    archive();
    expect(screen.queryByRole("region", { name: "House" })).toBeNull();
    expect(screen.queryByRole("checkbox", { name: "Call the plumber" })).toBeNull();
    expect(within(screen.getByRole("combobox", { name: "List" })).queryByRole("option", { name: "House" })).toBeNull();
    const notice = (await screen.findByText("House archived.")).closest<HTMLElement>(".notice")!;
    fireEvent.click(within(notice).getByRole("button", { name: "Undo" }));
    expect(await box("Call the plumber")).toBeInTheDocument();

    archive();
    fireEvent.click(await screen.findByRole("button", { name: /^Archived/ }));
    const away = await under("Archived");
    fireEvent.click(within(away).getByRole("button", { name: /^House/ }));
    expect(await within(away).findByText("Fix the gate latch")).toBeInTheDocument();
    fireEvent.click(within(away).getByRole("button", { name: "Put House back" }));
    expect(await screen.findByText("Nothing archived")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Archived" }));
    expect(await box("Call the plumber")).toBeInTheDocument();
    await waitFor(() => expect(changes().map((one) => one.split(" {")[1])).toEqual(['"archived":true}', '"archived":false}', '"archived":true}', '"archived":false}']));
  });

  it("saves earlier queued edits before archiving their list", async () => {
    open();
    const passport = await box("Renew passport");
    let release = () => {};
    before = (what) => what.startsWith("PATCH") && what.includes("Renew-passport")
      ? new Promise<void>((resolve) => { release = resolve; })
      : undefined;
    fireEvent.click(passport);
    await waitFor(() => expect(changes()).toHaveLength(1));
    fireEvent.click(await box("Call the plumber"));
    fireEvent.click(screen.getByRole("button", { name: "More for House" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Archive" }));
    expect(screen.queryByRole("checkbox", { name: "Call the plumber" })).toBeNull();
    await act(async () => {
      release();
      await todoStore(`u${person}`).settle();
    });
    expect(changes().map((one) => one.split(" {")[1])).toEqual(['"done":true}', '"done":true}', '"archived":true}']);
    expect(todos.find((todo) => todo.text === "Call the plumber")?.done).toBe(true);
  });

  it("are back when they can't be archived", async () => {
    open();
    await box("Call the plumber");
    before = (what) => (what.startsWith("POST") ? unreachable() : undefined);
    fireEvent.click(screen.getByRole("button", { name: "More for House" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Archive" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Uncloud can’t be reached.");
    expect(await box("Call the plumber")).toBeInTheDocument();
    expect(screen.queryByText("House archived.")).toBeNull();
  });
});

describe("what's completed", () => {
  const show = () => fireEvent.click(screen.getByRole("button", { name: "Completed" }));

  it("is shown where it was when it's asked for, which is remembered, and can be put back", async () => {
    todos.push(inNote("Ask Ana", "Lisbon in March", "2026-12-15"));
    Object.assign(todos.at(-1)!, { done: true, doneAt: new Date(2026, 11, 15, 9).toISOString() });
    open();
    await box("Oat milk");
    expect(screen.queryByRole("checkbox", { name: "Limes" })).toBeNull();
    show();
    const groceries = await screen.findByRole("group", { name: "Completed in Groceries" });
    await waitFor(() => expect(words(groceries)).toEqual(["Limes", "Coffee"]));
    expect(words(await under("Completed yesterday"))).toEqual(["Ask Ana"]);
    cleanup();
    open();
    const there = await screen.findByRole("group", { name: "Completed in Groceries" });
    fireEvent.click(await within(there).findByRole("checkbox", { name: "Coffee" }));
    await waitFor(() => expect(todos.find((todo) => todo.text === "Coffee")!.done).toBe(false));
    await waitFor(() => expect(words(screen.getByRole("group", { name: "Completed in Groceries" }))).toEqual(["Limes"]));
    expect(await box("Coffee")).not.toBeChecked();
    show();
    expect(screen.queryByRole("checkbox", { name: "Limes" })).toBeNull();
  });

  it("stays where it was ticked until somebody leaves, and isn't there twice", async () => {
    open();
    show();
    const milk = await box("Oat milk");
    await waitFor(() => expect(screen.getByRole("checkbox", { name: "Limes" })).toBeInTheDocument());
    fireEvent.click(milk);
    await waitFor(() => expect(todos.find((todo) => todo.text === "Oat milk")!.done).toBe(true));
    await act(async () => void (await vi.advanceTimersByTimeAsync(21_000)));
    expect(screen.getAllByRole("checkbox", { name: "Oat milk" })).toHaveLength(1);
    expect(screen.getByRole("checkbox", { name: "Oat milk" }).closest("[role=group]")).toBeNull();
    show();
    expect(screen.queryByRole("checkbox", { name: "Oat milk" })).toBeNull();
  });
});

describe("one put back once it's completed", () => {
  const untick = async () => {
    open();
    await box("Oat milk");
    fireEvent.click(screen.getByRole("button", { name: "Completed" }));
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

  it("is completed again when it can't be, says so, and signing out meanwhile asks", async () => {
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
    expect(names.slice(5, 7)).toEqual(["Notes", "To-dos"]);
    fireEvent.click(within(main).getByRole("button", { name: "To-dos" }));
    fireEvent.click(within(await under("Tomorrow")).getByRole("button", { name: "Lisbon in March" }));
    expect(await screen.findByRole("heading", { name: "Notes", level: 1 })).toBeInTheDocument();
    expect(within(await screen.findByRole("textbox", { name: "Page" })).getByRole("heading", { name: "Lisbon in March" })).toBeInTheDocument();
  });
});

describe("somebody else's lists", () => {
  const PRIYA = { id: "u-priya", name: "Priya" };
  const theirs = (name: string, access: "view" | "edit", more: Partial<TodoList> = {}): TodoList => ({
    ...mine(name), path: `.shared/${name.toLowerCase()}.html`, owner: PRIYA, access, ...more,
  });
  const put = (list: TodoList, ...texts: string[]) => {
    lists.push(list);
    todos.push(...texts.map((text) => ({ ...inList(text, list.name), path: list.path })));
  };

  it("are among one's own, and are added to and ticked when that's allowed", async () => {
    put(theirs("Camping", "edit", { isNew: true }), "Tent pegs");
    open();
    const camping = await under("Camping");
    expect(within(camping).getByRole("img", { name: "Shared by Priya" })).toBeInTheDocument();
    // Open with so few of them, it's been looked at.
    await waitFor(() => expect(changes()).toEqual(["POST /notes/shared/seen"]));
    expect(onSawShared).toHaveBeenCalled();
    fireEvent.click(await within(camping).findByRole("checkbox", { name: "Tent pegs" }));
    await waitFor(() => expect(changes().at(-1)).toMatch(/^PATCH .*"done":true/));
    const line = within(camping).getByLabelText("Add to Camping");
    fireEvent.change(line, { target: { value: "Stove" } });
    fireEvent.submit(line);
    await waitFor(() => expect(changes().at(-1)).toContain('"list":".shared/camping.html"'));

    // What can be done with one is to put it away, or be rid of it: it's not theirs to rename or delete.
    fireEvent.click(within(camping).getByRole("button", { name: "More for Camping" }));
    expect(within(await screen.findByRole("menu")).getAllByRole("menuitem").map((item) => item.textContent)).toEqual(["Archive", "Remove from my to-dos"]);
    fireEvent.click(screen.getByRole("menuitem", { name: "Remove from my to-dos" }));
    await waitFor(() => expect(screen.queryByRole("region", { name: "Camping" })).toBeNull());
    expect(await screen.findByText("Camping removed.")).toBeInTheDocument();
  });

  it("are left as they are when they're only to look at", async () => {
    put(theirs("Chores", "view"), "Sweep");
    todos.push({ ...inList("Mop", "Chores", "2026-12-16"), path: ".shared/chores.html" });
    open();
    const chores = await under("Chores");
    for (const text of ["Sweep", "Mop"]) expect(await within(chores).findByRole("checkbox", { name: text })).toBeDisabled();
    expect(within(chores).queryByLabelText("Add to Chores")).toBeNull();
    expect(within(chores).queryByRole("button", { name: "Move Sweep" })).toBeNull();
    expect(within(chores).queryByRole("button", { name: "Sweep" })).toBeNull();
    const today = await under("Today");
    const mop = within(today).getByRole("checkbox", { name: "Mop" });
    expect(mop).toBeDisabled();
    expect(mop.closest("li")).toHaveTextContent("Chores · Priya");
    expect(within(mop.closest("li")!).queryByRole("button")).toBeNull();
    // Nor can anything be put in it.
    expect(within(screen.getByRole("combobox", { name: "List" })).getAllByRole("option").map((one) => one.textContent)).toEqual(["No list", "Groceries", "House"]);
  });

  it("are told from one's own of the same name", async () => {
    put(theirs("Groceries", "edit"), "Figs");
    open();
    await box("Figs");
    expect(within(screen.getByRole("combobox", { name: "List" })).getAllByRole("option").map((one) => one.textContent)).toEqual([
      "No list", "Groceries", "House", "Groceries (Priya)",
    ]);
  });
});
