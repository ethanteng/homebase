import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { StrictMode } from "react";
import { TextSelection } from "prosemirror-state";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import { ProblemError, SignedOutError, StalePageError } from "./api";
import { FakeHost } from "./pages/fakeHost";
import { readPage } from "./pages/read";
import { ownNotes } from "./pages/hosts";
import { abandonAll, openPage, openSittings } from "./pages/sitting";
import { noteWords } from "./noteWords";
import { unsavedWork } from "./unsaved";

/**
 * The Notes page (docs/notes.md, The web app): the notes listed, by notebook or by a search, and the one
 * that's open, which is saved as it's typed. What the host answers is stood in for by one that keeps pages
 * as it does; what the app does with the answers is not.
 */

const ME = { id: "u1", username: "ada", displayName: "Ada", isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null };

const json = (body: unknown, status = 200, headers: Record<string, string> = {}) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json", ...headers } });

let server: FakeHost;
// Somebody else each time, since where somebody was in Notes is remembered for as long as the window's open.
let person = 0;
let asked: string[];
let signedIn: boolean;
let reading: number;
let favorites: Set<string>;
let refuse: boolean;
let books: { path: string; name: string; from: string; notes: number; withPeople?: boolean }[];
/** What's somebody else's, by its address: whose, and what can be done with it. */
let theirs: Map<string, { access: string; isNew?: boolean; leaves?: boolean; notebook?: string }>;
let theirBooks: { path: string; name: string; access: string; isNew: boolean }[];
let people: { id: string; name: string; access: string | null; notebook: string | null }[];
let links: { id: string; url: string; access: string; createdAt: string; items: object[] }[];
const PRIYA = { id: "u-priya", name: "Priya" };
/** What an app did to a note, and how the note was before, until that's been put away. */
let byApp: { path: string; kind: "made" | "changed"; before: string; undone: boolean } | null;

const evernote = (title: string, body: string) =>
  `<html><head><meta name="generator" content="Uncloud, from an Evernote export"></head><body><article class="page"><h1>${title}</h1>${body}</article></body></html>`;

/** Every note the host has, as it lists them: the last put there first. */
function listed(url: URL) {
  const notebook = url.searchParams.get("notebook");
  const words = url.searchParams.get("q")?.toLowerCase();
  const notes = [...server.pages]
    .map(([path, page], index) => ({
      path,
      ...noteWords(readPage(page.html).doc),
      notebook: path.split("/").length > 2 ? path.split("/").slice(0, 2).join("/") : null,
      changed: new Date(Date.UTC(2026, 10, 1 + index)).toISOString(),
      kind: page.kind,
      editable: true,
      shared: false,
      conflict: path.includes("sync-conflict"),
      favorite: favorites.has(path),
      owner: null as typeof PRIYA | null,
      access: null as string | null,
      isNew: false,
      leaves: false,
      by: byApp?.path === path && !byApp.undone ? { name: "Claude", host: "claude.ai" } : null,
      ...(theirs.has(path) && {
        owner: PRIYA, leaves: true, notebook: null, ...theirs.get(path),
        isNew: theirs.get(path)?.isNew === true || theirBooks.some((book) => book.path === theirs.get(path)?.notebook && book.isNew),
      }),
    }))
    .reverse()
    .filter((note) => note.owner || !url.searchParams.has("shared"))
    .filter((note) => !notebook || note.notebook === notebook)
    .filter((note) => note.favorite || !url.searchParams.has("favorites"))
    .filter((note) => !words || `${note.title} ${note.words}`.toLowerCase().includes(words));
  const from = Number(url.searchParams.get("before") ?? 0);
  const page = notes.slice(from, from + 3);
  return { notes: page, next: from + 3 < notes.length ? String(from + 3) : null, reading };
}

async function serve(input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const url = new URL(String(input), "http://localhost");
  const path = url.pathname.replace(/^\/api/, "");
  const method = init?.method ?? "GET";
  const at = url.searchParams.get("path") ?? "";
  const host = server.host();
  const body = () => JSON.parse(String(init!.body));
  asked.push(`${method} ${path}${url.search}`);
  if (path === "/session" && method === "DELETE") {
    signedIn = false;
    return json({});
  }
  if (path === "/session" && method === "POST") {
    signedIn = true;
    return json({ user: { ...ME, id: `u${person}` } });
  }
  if (path === "/session") return json({ setupNeeded: false, hostConfigured: true, user: signedIn ? { ...ME, id: `u${person}` } : null });
  if (!signedIn) return json({ detail: "Sign in." }, 401);
  if (path === "/library") return json({ rootPath: "/ada", name: "Uncloud", hostRoot: null, canPickFolder: false });
  if (path === "/storage") return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100 });
  if (path === "/imports/job") return json({ job: null });
  if (path === "/imports/sources") return json({ accounts: [], places: [], suggestions: [], canAddFolders: false, canPickFolder: false, evernote: { folder: "Evernote" }, exports: [{ id: "notion", folder: "Notion" }] });
  if (path === "/uploads") return json([]);
  if (path === "/shares" && method === "POST") {
    const [path] = body().paths;
    const link = { id: "l1", url: "https://ada.example.com/s/abc", access: body().access, createdAt: "", items: [{ path, name: path, isDirectory: false, here: true }] };
    links.push(link);
    return json(link);
  }
  if (path.startsWith("/shares/")) {
    if (method === "DELETE") links = [];
    else links[0].access = body().access;
    return json(links[0] ?? {});
  }
  if (path === "/shares") return json({ reachable: true, links });
  if (path === "/apps/changes/seen") {
    byApp = null;
    return json({ seen: true });
  }
  if (path.startsWith("/apps/changes")) {
    const diff = { lines: [{ at: 1, words: [{ text: "March " }, { text: "9", op: "-" }, { text: "11", op: "+" }, { text: " to 16." }] }] };
    const change = () => byApp && { id: "c1", name: "Claude", host: "claude.ai", at: new Date().toISOString(), kind: byApp.kind, undone: byApp.undone, diff: byApp.kind === "made" ? null : diff };
    if (method === "POST" && byApp) {
      const now = server.says(byApp.path);
      if (byApp.kind === "made") server.pages.delete(byApp.path);
      else server.put(byApp.path, byApp.before);
      byApp = { ...byApp, before: now, undone: path.endsWith("/undo") };
      return json({ path: byApp.path, change: change() });
    }
    return json({ change: byApp?.path === at && !byApp.undone ? change() : null });
  }
  if (path === "/notes/people") {
    if (method === "PUT") people = people.map((one) => (one.id === body().person ? { ...one, access: body().access } : one));
    return json({ people });
  }
  if (path === "/notes/shared/new") return json({ notes: [...[...theirs.values()].filter((note) => note.leaves !== false), ...theirBooks].filter((one) => one.isNew).length, lists: 0 });
  if (path === "/notes/shared/seen") {
    // A note in a notebook that's new has been looked at as that, and so has every other in it.
    const book = theirBooks.find((one) => one.path === at || one.path === theirs.get(at)?.notebook);
    for (const one of [theirs.get(at), book, ...[...theirs.values()].filter((note) => book && note.notebook === book.path && note.leaves === false)]) if (one) one.isNew = false;
    return json({ seen: true });
  }
  if (path === "/notes/shared") {
    server.pages.delete(at);
    theirs.delete(at);
    theirBooks = theirBooks.filter((book) => book.path !== at);
    return json({ removed: true });
  }
  if (path.endsWith("/comments")) return json({ comments: [], commenting: true });
  if (path === "/files") return json({ path: at, entries: [...server.pages.keys()].filter((one) => one.startsWith(`${at}/`)).map((one) => ({ name: one.split("/").at(-1), path: one, isDirectory: false, size: 10, modifiedAt: "2026-01-01T00:00:00Z", preview: "page" })), skippedCount: 0, indexedAt: "" });
  try {
    if (path === "/notes" && method === "GET") return json(listed(url));
    if (path === "/notes/notebooks" && method === "GET")
      return json({
        notebooks: books, notes: server.pages.size - theirs.size, reading, anyShared: theirs.size + theirBooks.length > 0, others: people.length > 0,
        sharedNotebooks: theirBooks.map((book) => ({ ...book, owner: PRIYA })),
      });
    if (path === "/notes/notebooks" && method === "PATCH") {
      const { name } = body();
      const book = books.find((one) => one.path === at);
      if (!book) return json({ detail: "That notebook is no longer here." }, 404);
      const to = `${at.split("/")[0]}/${name}`;
      if (books.some((one) => one.path === to)) return json({ detail: `There’s already something called “${name}” here. Choose another name.` }, 409);
      for (const [page, says] of [...server.pages]) {
        if (!page.startsWith(`${at}/`)) continue;
        server.pages.delete(page);
        server.pages.set(to + page.slice(at.length), says);
      }
      Object.assign(book, { path: to, name });
      return json(book);
    }
    if (path === "/notes/notebooks") {
      const made = { path: `Notes/${body().name}`, name: body().name, from: "notes", notes: 0 };
      books.push(made);
      return json(made);
    }
    if (path === "/notes" && method === "POST") return json(await host.notes!.make(body().notebook, body().content, body()));
    if (path === "/notes" && method === "DELETE") {
      server.pages.delete(at);
      return json({ deleted: true });
    }
    if (path === "/notes/favorite") {
      if (refuse) return json({ detail: "Uncloud couldn’t do that." }, 500);
      if (body().favorite) favorites.add(at);
      else favorites.delete(at);
      // Said in its head, which makes it another version of the same thing.
      const said = '<meta name="favorite" content="yes">';
      const { favorite } = body();
      server.line(at, (html) => html.replace(said, "").replace("</head>", `${favorite ? said : ""}</head>`));
      return json({ favorite: body().favorite });
    }
    if (path === "/notes/name") return json({ ...(await host.notes!.name!(at)), etag: "" });
    if (path === "/notes/move") {
      const to = `${body().notebook ?? "Notes"}/${at.split("/").at(-1)}`;
      server.pages.set(to, server.pages.get(at)!);
      server.pages.delete(at);
      return json({ path: to, etag: "" });
    }
    if (path === "/notes/shared/page" && method === "GET") {
      const page = await host.load(at, new Headers(init?.headers).get("If-None-Match") ?? undefined);
      if (!page) return new Response(null, { status: 304 });
      const { etag, ...rest } = page;
      return json({ ...rest, editable: theirs.get(at)!.access === "edit", favorite: favorites.has(at) }, 200, { ETag: etag });
    }
    if (path === "/notes/shared/page") return json(await host.save!(at, body().content, new Headers(init!.headers).get("If-Match")!, body()));
    if (path === "/files/page" && method === "GET") {
      const page = await host.load(at, new Headers(init?.headers).get("If-None-Match") ?? undefined);
      if (!page) return new Response(null, { status: 304 });
      const { etag, ...rest } = page;
      return json(rest, 200, { ETag: etag });
    }
    if (path === "/files/page") return json(await host.save!(at, body().content, new Headers(init!.headers).get("If-Match")!, body()));
  } catch (error) {
    if (error instanceof StalePageError) return json({ detail: error.message }, 412);
    if (error instanceof SignedOutError) return json({ detail: error.message }, 401);
    if (error instanceof ProblemError) return json({ detail: error.message }, error.status);
    throw error;
  }
  return json({ detail: "Not available here." }, 404);
}

async function openNotes(app = <App />) {
  render(app);
  fireEvent.click(await screen.findByRole("button", { name: "Notes" }));
  await screen.findByRole("heading", { name: "Notes", level: 1 });
}

const editor = () => screen.findByRole("textbox", { name: "Page" });
const rows = () => within(document.querySelector<HTMLElement>(".notes-rows")!).queryAllByRole("button").map((row) => row.querySelector("strong")?.textContent);

/** Types at the cursor, as the browser would have the editor do it. */
async function type(text: string) {
  const [open] = openSittings("own").filter((one) => one.attached);
  await act(async () => open.dispatch(open.state!.tr.insertText(text)));
}

/** The page itself, apart from the sidebar, which has Favorites of its own: those in My files. */
const onPage = () => within(screen.getByRole("main"));
async function choose(menu: string | RegExp, item: string) {
  fireEvent.click(await onPage().findByRole("button", { name: menu }));
  fireEvent.click(within(await screen.findByRole("menu")).getByText(item));
}

beforeEach(() => {
  server = new FakeHost();
  person++;
  asked = [];
  signedIn = true;
  reading = 0;
  favorites = new Set();
  refuse = false;
  books = [];
  theirs = new Map();
  theirBooks = [];
  people = [];
  links = [];
  byApp = null;
  vi.stubGlobal("fetch", vi.fn(serve));
});

afterEach(async () => {
  cleanup();
  await act(async () => abandonAll());
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.removeItem("uncloud.notes.list");
  window.location.hash = "";
});

function some() {
  books = [
    { path: "Notes/Travel", name: "Travel", from: "notes", notes: 1 },
    { path: "Evernote/Recipes", name: "Recipes", from: "evernote", notes: 1 },
  ];
  server.put("Evernote/Recipes/Pad thai.html", evernote("Pad thai", "<div>Soak the noodles</div>"), "evernote");
  server.put("Notes/Boiler service.html", "<h1>Boiler service</h1><p>The model number is inside the front cover.</p>");
  server.put("Notes/Travel/Lisbon in March.html", "<h1>Lisbon in March</h1><p>March 11 to 16.</p>");
}

describe("Notes", () => {
  it("is in the sidebar for everybody, between the files and the rest", async () => {
    render(<App />);
    const main = await screen.findByRole("navigation", { name: "Main" });
    const names = within(main).getAllByRole("button").map((button) => button.textContent);
    expect(names.slice(0, 7)).toEqual(["Home", "My files", "Favorites", "Shared with me", "Shared links", "Computers", "Notes"]);
  });

  it("offers a new note, or Evernote's and Notion's, before there are any", async () => {
    await openNotes();
    expect(await screen.findByRole("heading", { name: "No notes yet" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "New note" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Add from Notion" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Add from Evernote" }));
    const dialog = await screen.findByRole("dialog", { name: "Add files" });
    expect(await within(dialog).findAllByText(/Evernote/)).not.toHaveLength(0);
    expect(asked).toContainEqual(expect.stringContaining("GET /imports/sources/evernote/files"));
  });

  it("lists notes and manages share links on an older host without person sharing", async () => {
    some();
    vi.mocked(fetch).mockImplementation(async (input, init) => {
      const url = new URL(String(input), "http://localhost");
      if (url.pathname === "/api/notes/notebooks") return json({ notebooks: books, notes: server.pages.size, reading });
      if (url.pathname === "/api/notes/people") return json({ detail: "Not available here." }, 404);
      return serve(input, init);
    });
    await openNotes();
    await waitFor(() => expect(rows()).toHaveLength(3));
    fireEvent.click(await screen.findByRole("button", { name: /Boiler service/ }));
    fireEvent.click(await screen.findByRole("button", { name: "Share" }));
    const dialog = await screen.findByRole("dialog", { name: "Share “Boiler service”" });
    const link = await within(dialog).findByRole("combobox", { name: "What anyone with the link can do" });
    fireEvent.change(link, { target: { value: "view" } });
    expect(await within(dialog).findByLabelText("Link")).toHaveValue("https://ada.example.com/s/abc");
    fireEvent.change(link, { target: { value: "" } });
    await waitFor(() => expect(within(dialog).queryByLabelText("Link")).toBeNull());
    expect(vi.mocked(fetch).mock.calls.some(([input]) => String(input).includes("/api/notes/people"))).toBe(false);
  });

  it("lists them, the last changed first, with the first one open beside them", async () => {
    some();
    await openNotes();
    await waitFor(() => expect(rows()).toEqual(["Lisbon in March", "Boiler service", "Pad thai"]));
    expect(within(await editor()).getByRole("heading", { name: "Lisbon in March" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: /Boiler service/ }));
    await waitFor(async () => expect(within(await editor()).getByRole("heading", { name: "Boiler service" })).toBeInTheDocument());
    expect(screen.getByRole("button", { name: /Boiler service/ })).toHaveAttribute("aria-current", "true");
  });

  it("has favorites of their own in the menu, starred while they're open and being typed in", async () => {
    some();
    await openNotes();
    await editor();
    const star = await screen.findByRole("button", { name: "Favorite" });
    expect(star).toHaveAttribute("aria-pressed", "false");
    await type("Ana has the keys");
    fireEvent.click(star);
    expect(star).toHaveAttribute("aria-pressed", "true");
    await waitFor(() => expect(favorites.size).toBe(1));
    const [path] = favorites;
    // What was typed is saved as though nothing had happened, and it's still one.
    await waitFor(() => expect(server.says(path)).toContain("Ana has the keys"));
    expect(screen.queryByRole("alert")).toBeNull();
    expect(within(document.querySelector<HTMLElement>(".notes-rows")!).getAllByRole("img", { name: "Favorite" })).toHaveLength(1);

    await choose("All notes", "Favorites");
    await waitFor(() => expect(rows()).toEqual([expect.stringContaining("Lisbon in March")]));
    expect(await onPage().findByRole("button", { name: "Favorites" })).toBeInTheDocument();
    // Let go of, it stays there until they're looked at again.
    fireEvent.click(screen.getByRole("button", { name: "Favorite" }));
    await waitFor(() => expect(favorites.size).toBe(0));
    expect(rows()).toEqual([expect.stringContaining("Lisbon in March")]);
    await choose("Favorites", "All notes");
    await waitFor(() => expect(rows().length).toBeGreaterThan(1));
    await choose("All notes", "Favorites");
    expect(await screen.findByText("No favorites yet")).toBeInTheDocument();
  });

  it("isn't a favorite when that couldn't be said of it", async () => {
    some();
    await openNotes();
    await editor();
    refuse = true;
    fireEvent.click(await screen.findByRole("button", { name: "Favorite" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Uncloud couldn’t do that.");
    expect(screen.getByRole("button", { name: "Favorite" })).toHaveAttribute("aria-pressed", "false");
  });

  it("shows one notebook at a time from its menu, and makes another", async () => {
    some();
    await openNotes();
    await choose("All notes", "Recipes");
    await waitFor(() => expect(rows()).toEqual(["Pad thai"]));
    expect(await screen.findByRole("button", { name: "Edit" })).toBeInTheDocument();

    await choose("Recipes", "New notebook");
    const dialog = screen.getByRole("dialog", { name: "New notebook" });
    fireEvent.change(within(dialog).getByLabelText("Name"), { target: { value: "Garden" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Create" }));
    expect(await screen.findByRole("button", { name: "Garden" })).toBeInTheDocument();
    await waitFor(() => expect(rows()).toEqual([]));

    // A new note goes in the notebook that's open.
    fireEvent.click(screen.getByRole("button", { name: "New note" }));
    await editor();
    await type("Beans");
    await waitFor(() => expect([...server.pages.keys()]).toContain("Notes/Garden/Beans.html"));
  });

  it("renames a notebook, with what's being typed in it saved first and open again where it is now", async () => {
    some();
    books.push({ path: "Evernote", name: "Evernote", from: "evernote", notes: 0 });
    await openNotes();
    await choose("All notes", "Travel");
    await waitFor(() => expect(rows()).toEqual(["Lisbon in March"]));
    await editor();
    await type("Soon: ");
    await choose("More for Travel", "Rename…");
    const dialog = screen.getByRole("dialog", { name: "Rename “Travel”" });
    const name = within(dialog).getByLabelText("Name");
    expect(name).toHaveValue("Travel");
    const rename = within(dialog).getByRole("button", { name: "Rename" });

    // A name that can't be had is said where it was typed, and the note is still there to go on with.
    books.push({ path: "Notes/Garden", name: "Garden", from: "notes", notes: 0 });
    fireEvent.change(name, { target: { value: "Garden" } });
    fireEvent.click(rename);
    expect(await within(dialog).findByRole("alert")).toHaveTextContent("already something called “Garden”");
    await waitFor(() => expect(openSittings("own").find((one) => one.attached)?.state).toBeTruthy());
    expect(server.says("Notes/Travel/Soon: Lisbon in March.html")).toContain("<h1>Soon: Lisbon in March</h1>");

    fireEvent.change(name, { target: { value: "Trips" } });
    fireEvent.click(rename);
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(screen.getByRole("button", { name: "Trips" })).toBeInTheDocument();
    await waitFor(() => expect(openSittings("own").find((one) => one.attached)?.path).toBe("Notes/Trips/Soon: Lisbon in March.html"));
    await waitFor(() => expect(openSittings("own").find((one) => one.attached)?.state).toBeTruthy());
    await type("Very ");
    await waitFor(() => expect(server.says("Notes/Trips/Soon: Lisbon in March.html")).toContain("Very "));
    await waitFor(() => expect(rows()).toHaveLength(1));
    expect([...server.pages.keys()].filter((path) => path.startsWith("Notes/Travel"))).toEqual([]);

    // Where more from Evernote is added keeps its name.
    fireEvent.click(screen.getByRole("button", { name: "Trips" }));
    fireEvent.click(await screen.findByRole("menuitemradio", { name: "Evernote" }));
    fireEvent.click(await screen.findByRole("button", { name: "More for Evernote" }));
    expect(within(screen.getByRole("menu")).queryByText("Rename…")).toBeNull();
  });

  it("doesn't rename a notebook while something in it can't be saved", async () => {
    some();
    await openNotes();
    await choose("All notes", "Travel");
    await editor();
    const sitting = openSittings("own").find((one) => one.attached)!;
    const ending = vi.spyOn(sitting, "end").mockResolvedValue(null);
    await choose("More for Travel", "Rename…");
    const dialog = screen.getByRole("dialog", { name: "Rename “Travel”" });
    fireEvent.change(within(dialog).getByLabelText("Name"), { target: { value: "Trips" } });
    fireEvent.click(within(dialog).getByRole("button", { name: "Rename" }));
    expect(await within(dialog).findByRole("alert")).toHaveTextContent("aren’t saved yet");
    expect(asked.some((one) => one.startsWith("PATCH"))).toBe(false);
    expect(openSittings("own")).toContain(sitting);
    ending.mockRestore();
  });

  it("keeps a new note that's started the moment a notebook's list comes", async () => {
    some();
    books.push({ path: "Notes/Garden", name: "Garden", from: "notes", notes: 0 });
    await openNotes();
    await choose("All notes", "Recipes");
    await waitFor(() => expect(rows()).toEqual(["Pad thai"]));
    const list = document.querySelector(".notes-rows")!;
    // As soon as the list is drawn, which is before the page has got to choosing what's open beside it.
    const quick = new MutationObserver(() => {
      if (rows().length > 0) return;
      quick.disconnect();
      screen.getByRole("button", { name: "New note" }).click();
    });
    quick.observe(list, { childList: true, subtree: true });
    await choose("Recipes", "Garden");
    expect(await editor()).toBeInTheDocument();
    quick.disconnect();
  });

  it("searches as it's typed, and goes back to all of them", async () => {
    some();
    await openNotes();
    await waitFor(() => expect(rows()).toHaveLength(3));
    const search = screen.getByRole("searchbox", { name: "Search notes" });
    fireEvent.change(search, { target: { value: "noodles" } });
    await waitFor(() => expect(rows()).toEqual(["Pad thai"]));
    fireEvent.change(search, { target: { value: "nothing at all" } });
    expect(await screen.findByText("Nothing found")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Clear the search" }));
    await waitFor(() => expect(rows()).toHaveLength(3));
  });

  it("puts the list away for the note to have its room, and has it there for a search", async () => {
    some();
    const layout = () => document.querySelector(".notes-layout")!;
    await openNotes();
    await editor();
    fireEvent.click(screen.getByRole("button", { name: "Hide the list" }));
    expect(layout()).toHaveClass("alone");
    expect(screen.getByRole("button", { name: "Show the list" })).toHaveAttribute("aria-expanded", "false");
    const search = screen.getByRole("searchbox", { name: "Search notes" });
    fireEvent.change(search, { target: { value: "noodles" } });
    expect(layout()).not.toHaveClass("alone");
    await waitFor(() => expect(rows()).toEqual(["Pad thai"]));
    // Put away again, with what was being looked for.
    fireEvent.click(screen.getByRole("button", { name: "Hide the list" }));
    expect(layout()).toHaveClass("alone");
    expect(search).toHaveValue("");
    // As this browser was left.
    cleanup();
    await openNotes();
    fireEvent.click(await screen.findByRole("button", { name: "Show the list" }));
    expect(layout()).not.toHaveClass("alone");
    expect(window.localStorage.getItem("uncloud.notes.list")).toBe("beside");
  });

  it("leaves the line at the top of the note where it is when the list is put away and back", async () => {
    server.put("Notes/Long.html", "<h1>Long</h1><p>One</p><p>Two</p><p>Three</p>");
    // Each line is 100 down from the last beside the list, and 60 without it.
    const layout = HTMLElement.prototype.getBoundingClientRect;
    HTMLElement.prototype.getBoundingClientRect = function (this: HTMLElement) {
      const index = Array.from(document.querySelectorAll(".page-content > *")).indexOf(this);
      const each = document.querySelector(".notes-layout.alone") ? 60 : 100;
      return index < 0 ? new DOMRect() : new DOMRect(0, index * each - document.querySelector(".page-scroll")!.scrollTop, 500, each);
    };
    try {
      await openNotes();
      await editor();
      const area = document.querySelector(".page-scroll")!;
      area.scrollTop = 210;
      fireEvent.click(screen.getByRole("button", { name: "Hide the list" }));
      // “Two” is still 10 above the top.
      expect(area.scrollTop).toBe(130);
      fireEvent.click(screen.getByRole("button", { name: "Show the list" }));
      expect(area.scrollTop).toBe(210);
    } finally {
      HTMLElement.prototype.getBoundingClientRect = layout;
    }
  });

  it("keeps the text at the top within a paragraph that reflows", async () => {
    server.put("Notes/Long.html", `<h1>Long</h1><p>${"abcde fghi".repeat(30)}</p>`);
    const layout = HTMLElement.prototype.getBoundingClientRect;
    const rangeLayout = Range.prototype.getBoundingClientRect;
    const letters = () => document.querySelector(".notes-layout.alone") ? 20 : 10;
    const scroll = () => document.querySelector(".page-scroll")!.scrollTop;
    HTMLElement.prototype.getBoundingClientRect = function (this: HTMLElement) {
      if (this.matches(".page-content > h1")) return new DOMRect(0, -scroll(), 500, 40);
      if (this.matches(".page-content > p")) return new DOMRect(0, 40 - scroll(), 500, 300 / letters() * 20);
      return new DOMRect(0, 0, 500, 400);
    };
    Range.prototype.getBoundingClientRect = function (this: Range) {
      return new DOMRect(0, 40 + Math.floor(this.startOffset / letters()) * 20 - scroll(), 10, 20);
    };
    try {
      await openNotes();
      await editor();
      const area = document.querySelector(".page-scroll")!;
      area.scrollTop = 250;
      fireEvent.click(screen.getByRole("button", { name: "Hide the list" }));
      // The 101st character is still on a line 10 pixels above the top.
      expect(area.scrollTop).toBe(150);
      fireEvent.click(screen.getByRole("button", { name: "Show the list" }));
      expect(area.scrollTop).toBe(250);
    } finally {
      HTMLElement.prototype.getBoundingClientRect = layout;
      Range.prototype.getBoundingClientRect = rangeLayout;
    }
  });

  it("has the list there when there's no note to have its room", async () => {
    window.localStorage.setItem("uncloud.notes.list", "away");
    books = [{ path: "Notes/Travel", name: "Travel", from: "notes", notes: 0 }];
    await openNotes();
    expect(await screen.findByText("No notes yet")).toBeInTheDocument();
    expect(document.querySelector(".notes-layout")).not.toHaveClass("alone");
  });

  it("waits for the first page of a new search and ignores a pending page of the old list", async () => {
    for (let index = 1; index <= 5; index++) server.put(`Notes/Match ${index}.html`, `<h1>Match ${index}</h1>`);
    for (let index = 1; index <= 3; index++) server.put(`Notes/Other ${index}.html`, `<h1>Other ${index}</h1>`);
    let oldPage: (() => void) | undefined;
    let firstMatch: (() => void) | undefined;
    vi.mocked(fetch).mockImplementation(async (input, init) => {
      const url = new URL(String(input), "http://localhost");
      if (url.pathname === "/api/notes") {
        if (url.searchParams.has("before") && !url.searchParams.has("q"))
          await new Promise<void>((resolve) => (oldPage = resolve));
        if (url.searchParams.get("q") === "Match" && !url.searchParams.has("before"))
          await new Promise<void>((resolve) => (firstMatch = resolve));
      }
      return serve(input, init);
    });

    await openNotes();
    fireEvent.click(await screen.findByRole("button", { name: "More notes" }));
    await waitFor(() => expect(oldPage).toBeDefined());
    fireEvent.change(screen.getByRole("searchbox", { name: "Search notes" }), { target: { value: "Match" } });
    await waitFor(() => expect(firstMatch).toBeDefined());
    expect(document.querySelector(".notes-more")).toBeNull();
    await act(async () => firstMatch!());
    expect(rows().filter((row) => row !== undefined)).toEqual(["Match 5", "Match 4", "Match 3"]);

    await act(async () => oldPage!());
    expect(rows().filter((row) => row !== undefined)).toEqual(["Match 5", "Match 4", "Match 3"]);
    fireEvent.click(screen.getByRole("button", { name: "More notes" }));
    await waitFor(() => expect(rows()).toEqual(["Match 5", "Match 4", "Match 3", "Match 2", "Match 1"]));
  });

  it("asks again while the host is still reading notes, and gets more of a long list", async () => {
    for (let index = 1; index <= 5; index++) server.put(`Notes/Note ${index}.html`, `<h1>Note ${index}</h1>`);
    reading = 1200;
    await openNotes();
    expect(await screen.findByText("Reading 1,200 more…")).toBeInTheDocument();
    reading = 0;
    await waitFor(() => expect(screen.queryByText(/Reading/)).toBeNull());
    expect(rows().slice(0, 3)).toEqual(["Note 5", "Note 4", "Note 3"]);
    fireEvent.click(screen.getByRole("button", { name: "More notes" }));
    await waitFor(() => expect(rows()).toEqual(["Note 5", "Note 4", "Note 3", "Note 2", "Note 1"]));
  });
});

describe("a note", () => {
  it("is made as soon as something's typed, listed as it's typed, and named once it's left", async () => {
    some();
    await openNotes();
    await waitFor(() => expect(rows()).toHaveLength(3));
    fireEvent.click(screen.getByRole("button", { name: "New note" }));
    await waitFor(() => expect(openSittings("own").some((one) => one.path === null && one.attached)).toBe(true));
    expect(asked.some((one) => one.startsWith("POST /notes"))).toBe(false);

    await type("K");
    await waitFor(() => expect(asked).toContain("POST /notes"));
    await type("itchen");
    await waitFor(() => expect(rows()[0]).toBe("Kitchen"));
    expect(rows().filter((title) => title === "Kitchen")).toHaveLength(1);

    fireEvent.click(screen.getByRole("button", { name: /Boiler service/ }));
    await waitFor(() => expect([...server.pages.keys()]).toContain("Notes/Kitchen.html"));
    expect(server.says("Notes/Kitchen.html")).toBe("<h1>Kitchen</h1>");
    expect(asked).toContain("POST /notes/name?path=Notes%2FK.html");
    // Opened again where it is now.
    fireEvent.click(screen.getByRole("button", { name: /Kitchen/ }));
    await waitFor(async () => expect(within(await editor()).getByRole("heading", { name: "Kitchen" })).toBeInTheDocument());
  });

  it("is one note however many times the page is drawn", async () => {
    // As the app is run while it's worked on: every effect done, undone and done again.
    some();
    await openNotes(
      <StrictMode>
        <App />
      </StrictMode>,
    );
    await waitFor(() => expect(rows()).toHaveLength(3));
    fireEvent.click(screen.getByRole("button", { name: "New note" }));
    await waitFor(() => expect(openSittings("own").filter((one) => one.attached)).toHaveLength(1));
    await type("Kitchen");
    await waitFor(() => expect(asked.filter((one) => one === "POST /notes")).toHaveLength(1));
    fireEvent.click(screen.getByRole("button", { name: /Boiler service/ }));
    await waitFor(async () => expect(within(await editor()).getByRole("heading", { name: "Boiler service" })).toBeInTheDocument());
    await type("The ");
    await waitFor(() => expect(server.says("Notes/Boiler service.html")).toContain("<h1>The Boiler service</h1>"), { timeout: 3000 });
    expect([...server.pages.keys()].filter((path) => path.includes("Kitchen"))).toHaveLength(1);
  });

  it("keeps what was typed when somebody goes to another note before it's saved, and back", async () => {
    some();
    await openNotes();
    await editor();
    await type("Ana has the keys. ");
    // Nothing gets through for now.
    server.before = () => Promise.reject(new TypeError("Failed to fetch"));
    fireEvent.click(screen.getByRole("button", { name: /Boiler service/ }));
    await waitFor(() => expect(screen.queryByText(/Ana has the keys/, { selector: ".page-content *" })).toBeNull());
    fireEvent.click(screen.getByRole("button", { name: /Lisbon in March/ }));
    expect(await screen.findByText(/Ana has the keys/, { selector: ".page-content *" })).toBeInTheDocument();
    server.before = null;
    await waitFor(() => expect(server.says("Notes/Travel/Lisbon in March.html")).toContain("Ana has the keys"), { timeout: 8000 });
  });

  it("from Evernote opens to read, with its notebook and Edit", async () => {
    some();
    await openNotes();
    await waitFor(() => expect(rows()).toHaveLength(3));
    fireEvent.click(screen.getByRole("button", { name: /Pad thai/ }));
    fireEvent.click(await screen.findByRole("button", { name: "Edit" }));
    expect(screen.getByText(/Your first change switches this page to Uncloud’s simpler layout/)).toBeInTheDocument();
    expect(asked.some((one) => one.startsWith("PUT"))).toBe(false);
  });

  it("moves to another notebook, and is deleted to Trash, once everything in it is saved", async () => {
    some();
    await openNotes();
    await editor();
    await type("Soon: ");
    await choose("More", "Move to…");
    const moving = screen.getByRole("dialog", { name: /^Move “Soon: Lisbon in March”/ });
    expect(within(moving).getByRole("button", { name: "Travel" })).toBeDisabled();
    fireEvent.click(within(moving).getByRole("button", { name: "Recipes" }));
    await waitFor(() => expect([...server.pages.keys()]).toContain("Evernote/Recipes/Soon: Lisbon in March.html"));
    expect(server.says("Evernote/Recipes/Soon: Lisbon in March.html")).toContain("<h1>Soon: Lisbon in March</h1>");
    await waitFor(() => expect(openSittings("own").find((one) => one.attached)?.path).toBe("Evernote/Recipes/Soon: Lisbon in March.html"));
    expect(await screen.findByRole("status", { name: "" })).toBeInTheDocument();

    await waitFor(() => expect(screen.getByRole("button", { name: "More" })).toBeEnabled());
    await choose("More", "Delete");
    const deleting = screen.getByRole("dialog", { name: "Delete “Soon: Lisbon in March”?" });
    fireEvent.click(within(deleting).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(server.pages.size).toBe(2));
    await waitFor(() => expect(rows()).toEqual(["Boiler service", "Pad thai"]));
    expect(await screen.findByText("Moved to Trash.")).toBeInTheDocument();
  });

  it.each(["Move to…", "Delete"])("cancels %s if the account changed while the editor was closing", async (action) => {
    some();
    await openNotes();
    await editor();
    const sitting = openSittings("own").find((one) => one.attached)!;
    let finish!: (path: string | null) => void;
    const ending = vi.spyOn(sitting, "end").mockReturnValue(new Promise((resolve) => (finish = resolve)));

    await choose("More", action);
    const dialog = screen.getByRole("dialog", { name: action === "Delete" ? /^Delete/ : /^Move/ });
    fireEvent.click(within(dialog).getByRole("button", { name: action === "Delete" ? "Delete" : "Recipes" }));
    expect(ending).toHaveBeenCalledOnce();

    unsavedWork.signedInAs("replacement");
    await act(async () => finish(sitting.path));
    expect(asked.some((one) => /^(POST \/notes\/move|DELETE \/notes\?)/.test(one))).toBe(false);
    unsavedWork.signedInAs(`u${person}`);
  });

  it("gives way to the next one when it's deleted, even just made and not yet named", async () => {
    some();
    await openNotes();
    await waitFor(() => expect(rows()).toHaveLength(3));
    fireEvent.click(screen.getByRole("button", { name: "New note" }));
    await waitFor(() => expect(openSittings("own").some((one) => one.path === null && one.attached)).toBe(true));
    await type("K");
    await waitFor(() => expect([...server.pages.keys()]).toContain("Notes/K.html"));
    await type("itchen");
    await waitFor(() => expect(screen.getByRole("button", { name: "More" })).toBeEnabled());
    await choose("More", "Delete");
    fireEvent.click(within(screen.getByRole("dialog", { name: "Delete “Kitchen”?" })).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(rows()).toEqual(["Lisbon in March", "Boiler service", "Pad thai"]));
    expect(within(await editor()).getByRole("heading", { name: "Lisbon in March" })).toBeInTheDocument();
    expect([...server.pages.keys()]).not.toContain("Notes/Kitchen.html");
  });

  it("uses the same picture upload ID when its first response is lost", async () => {
    some();
    const ids: (string | null)[] = [];
    vi.mocked(fetch).mockImplementation(async (input, init) => {
      const url = new URL(String(input), "http://localhost");
      if (url.pathname !== "/api/notes/pictures") return serve(input, init);
      ids.push(url.searchParams.get("uploadId"));
      if (ids.length === 1) throw new TypeError("Failed to fetch");
      return json({ src: "Lisbon%20in%20March%20files/tram.jpg" });
    });
    await openNotes();
    await editor();
    const sitting = openSittings("own").find((one) => one.attached)!;
    await act(async () => sitting.addPictures([new File(["…"], "tram.jpg", { type: "image/jpeg" })], sitting.state!.doc.content.size));
    fireEvent.click(await screen.findByRole("button", { name: "Try again" }));
    await waitFor(() => expect(sitting.pictures).toEqual([]));
    expect(ids[0]).toMatch(/^[0-9a-f]{32}$/);
    expect(ids).toEqual([ids[0], ids[0]]);
  });

  it("isn't moved or shared while what's typed can't be saved, and says so", async () => {
    some();
    await openNotes();
    await editor();
    server.before = () => Promise.reject(new TypeError("Failed to fetch"));
    await type("Soon: ");
    fireEvent.click(screen.getByRole("button", { name: "Share" }));
    expect(await screen.findByText(/Your latest changes to this note aren’t saved yet/)).toBeInTheDocument();
    expect(screen.queryByRole("dialog", { name: /Share/ })).toBeNull();
    expect((await editor()).getAttribute("contenteditable")).toBe("true");
  });

  it("is shown in My files under the name its title gave it", async () => {
    some();
    await openNotes();
    await editor();
    await type("Two weeks: ");
    await choose("More", "Show in My files");
    await waitFor(() => expect(asked).toContain("GET /files?path=Notes%2FTravel"));
    expect((await screen.findAllByText("Two weeks: Lisbon in March.html")).length).toBeGreaterThan(0);
    expect(document.querySelector(".viewer-dialog")).not.toHaveAttribute("open");
  });
});

describe("a note an app changed", () => {
  const LISBON = "Notes/Travel/Lisbon in March.html";
  beforeEach(() => {
    some();
    byApp = { path: LISBON, kind: "changed", before: "<h1>Lisbon in March</h1><p>March 9 to 16.</p>", undone: false };
  });

  it("says so in the list and over it, and shows what's different when that's asked for", async () => {
    await openNotes();
    expect(await screen.findByRole("img", { name: "Changed by Claude" })).toBeInTheDocument();
    await screen.findByText(/^Claude changed this at/);
    expect(document.querySelector(".by-app-new")).toBeNull();
    fireEvent.click(within(document.querySelector<HTMLElement>(".by-app")!).getByRole("button", { name: "See changes" }));
    const page = await editor();
    expect(page.querySelector(".by-app-gone")).toHaveTextContent("9");
    expect(page.querySelector(".by-app-new")).toHaveTextContent("11");
    fireEvent.click(screen.getByRole("button", { name: "Hide changes" }));
    expect(page.querySelector(".by-app-new")).toBeNull();

    // Another note hasn't anything to say.
    fireEvent.click(screen.getByRole("button", { name: /Boiler service/ }));
    await waitFor(() => expect(screen.queryByText(/^Claude changed this/)).toBeNull());
  });

  it("is put back as it was, and done again", async () => {
    await openNotes();
    await screen.findByText(/^Claude changed this at/);
    const line = () => document.querySelector<HTMLElement>(".by-app")!;
    // Having looked at what's different, and been in the note, which draws it again.
    fireEvent.click(within(line()).getByRole("button", { name: "See changes" }));
    await act(async () => {
      const [open] = openSittings("own").filter((one) => one.attached);
      for (const at of [3, 5]) open.dispatch(open.state!.tr.setSelection(TextSelection.create(open.state!.doc, at)));
    });
    expect((await editor()).querySelectorAll(".by-app-new")).toHaveLength(1);
    fireEvent.click(within(line()).getByRole("button", { name: "Undo" }));
    expect(await screen.findByText("Back as it was")).toBeInTheDocument();
    await waitFor(async () => expect(await editor()).toHaveTextContent("March 9 to 16."));
    expect(screen.queryByRole("img", { name: "Changed by Claude" })).toBeNull();
    await waitFor(() => expect(within(line()).getByRole("button", { name: "Redo" })).toBeEnabled());
    fireEvent.click(within(line()).getByRole("button", { name: "Redo" }));
    await waitFor(async () => expect(await editor()).toHaveTextContent("March 11 to 16."));
    expect(await screen.findByText(/^Claude changed this at/)).toBeInTheDocument();
  });

  it("is said no more once it's put away, or typed in", async () => {
    await openNotes();
    await screen.findByText(/^Claude changed this at/);
    fireEvent.click(within(document.querySelector<HTMLElement>(".by-app")!).getByRole("button", { name: "See changes" }));
    const page = await editor();
    await type("Hello ");
    expect(page.querySelector(".by-app-new")).toBeNull();
    await waitFor(() => expect(screen.queryByText(/^Claude changed this/)).toBeNull(), { timeout: 4000 });
    expect(screen.queryByRole("img", { name: "Changed by Claude" })).toBeNull();
    cleanup();

    byApp = { path: LISBON, kind: "changed", before: "<h1>x</h1>", undone: false };
    person++;
    await openNotes();
    await screen.findByText(/^Claude changed this at/);
    fireEvent.click(within(document.querySelector<HTMLElement>(".by-app")!).getByRole("button", { name: "Dismiss" }));
    await waitFor(() => expect(asked).toContainEqual(expect.stringContaining("POST /apps/changes/seen")));
    expect(document.querySelector(".by-app")).toBeNull();
    expect(screen.queryByRole("img", { name: "Changed by Claude" })).toBeNull();
  });

  it("goes to Trash when it was the app that made it", async () => {
    byApp = { path: LISBON, kind: "made", before: "", undone: false };
    await openNotes();
    await screen.findByText(/^Claude made this at/);
    expect(within(document.querySelector<HTMLElement>(".by-app")!).queryByRole("button", { name: "See changes" })).toBeNull();
    fireEvent.click(within(document.querySelector<HTMLElement>(".by-app")!).getByRole("button", { name: "Undo" }));
    expect(await screen.findByText("Moved to Trash.")).toBeInTheDocument();
    await waitFor(() => expect(rows()).not.toContain("Lisbon in March"));
  });

  it("opens from a link an app gave, with nothing of which note left in the address", async () => {
    window.history.replaceState(null, "", `/?note#${encodeURIComponent("Notes/Boiler service.html")}`);
    render(<App />);
    expect(await screen.findByRole("heading", { name: "Notes", level: 1 })).toBeInTheDocument();
    await waitFor(async () => expect(await editor()).toHaveTextContent("The model number"));
    expect(window.location.href).not.toContain("oiler");
  });
});

describe("signing out with something typed", () => {
  it("saves it and names it first", async () => {
    some();
    await openNotes();
    await editor();
    await type("Soon: ");
    fireEvent.click(screen.getByRole("button", { name: "Account: Ada" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Sign out" }));
    await waitFor(() => expect(asked).toContain("DELETE /session"));
    expect([...server.pages.keys()]).toContain("Notes/Travel/Soon: Lisbon in March.html");
    const order = asked.filter((one) => /^(PUT|POST|DELETE)/.test(one)).map((one) => one.split("?")[0]);
    expect(order).toEqual(["PUT /files/page", "POST /notes/name", "DELETE /session"]);
  });

  it("asks when it can't be saved, and stays if that's the answer", async () => {
    some();
    await openNotes();
    await editor();
    server.before = () => Promise.reject(new TypeError("Failed to fetch"));
    await type("Soon: ");
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    fireEvent.click(screen.getByRole("button", { name: "Account: Ada" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Sign out" }));
    await waitFor(() => expect(confirm).toHaveBeenCalled(), { timeout: 8000 });
    expect(asked).not.toContain("DELETE /session");
    expect(screen.getByText(/Soon: Lisbon/, { selector: ".page-content *" })).toBeInTheDocument();
  });

  it("never shows in anybody else's list, though its answer comes once they've opened it", async () => {
    some();
    unsavedWork.signedInAs("ada");
    const hers = openPage(ownNotes, "Notes/Travel/Lisbon in March.html");
    await hers.open();
    let arrive = () => {};
    server.after = (what) => (what.startsWith("save") ? new Promise((resolve) => (arrive = resolve)) : undefined);
    hers.dispatch(hers.state!.tr.insertText("Secret ", 1));
    await waitFor(() => expect(server.saves).toHaveLength(1), { timeout: 3000 });

    unsavedWork.signedInAs(`u${person}`);
    server.pages = new Map();
    server.put("Notes/Bo’s.html", "<h1>Bo’s</h1>");
    books = [];
    await openNotes();
    await waitFor(() => expect(rows()).toEqual(["Bo’s"]));
    // Not for a moment, either, before the list is next read.
    const seen = new Set<string | null | undefined>();
    const watching = new MutationObserver(() => rows().forEach((title) => seen.add(title)));
    watching.observe(document.body, { childList: true, subtree: true, characterData: true });
    await act(async () => arrive());
    await act(async () => void (await new Promise((resolve) => setTimeout(resolve, 50))));
    // Something else is drawn, so that it's known to have been watching.
    fireEvent.change(screen.getByRole("searchbox", { name: "Search notes" }), { target: { value: "x" } });
    await screen.findByRole("button", { name: "Clear the search" });
    watching.disconnect();
    expect([...seen]).toEqual(["Bo’s"]);
    unsavedWork.signedInAs("ada");
    unsavedWork.abandon();
  });

  it("is still there after signing in again, when the session ended by itself", async () => {
    some();
    await openNotes();
    await editor();
    signedIn = false;
    await type("Soon: ");
    const warning = await screen.findByText(/They’re kept in this window until you sign in again/, undefined, { timeout: 5000 });
    expect(warning).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Sign in again" }));
    fireEvent.change(await screen.findByLabelText("Username"), { target: { value: "ada" } });
    fireEvent.change(screen.getByLabelText("Password"), { target: { value: "anything" } });
    expect(openSittings("own")).toEqual([]);
    fireEvent.click(screen.getByRole("button", { name: "Sign in" }));
    // Saved by then, and left, so it's named for its title too.
    await waitFor(() => expect([...server.pages.keys()]).toContain("Notes/Travel/Soon: Lisbon in March.html"), { timeout: 5000 });
    expect(server.says("Notes/Travel/Soon: Lisbon in March.html")).toContain("<h1>Soon: Lisbon in March</h1>");
  });
});

describe("Notes shared with people here", () => {
  const MAINE = ".shared/maine.html";
  const PRINTER = ".shared/printer.html";
  beforeEach(() => {
    people = [{ ...PRIYA, access: null, notebook: null }, { id: "u-theo", name: "Theo", access: null, notebook: "view" }];
    server.put("Notes/Boiler.html", "<h1>Boiler</h1><p>In the cellar.</p>");
    server.put(PRINTER, "<h1>Printer</h1><p>Hold the button.</p>");
    server.put(MAINE, "<h1>Maine</h1><p>July 3 to 10.</p>");
    theirs.set(PRINTER, { access: "view", isNew: true });
    theirs.set(MAINE, { access: "edit" });
  });
  const row = (name: string) => within(document.querySelector<HTMLElement>(".notes-rows")!).getByRole("button", { name: new RegExp(name) });

  it("are among one's own, say whose they are, and are by themselves in the menu", async () => {
    await openNotes();
    await waitFor(() => expect(rows()).toEqual(["Maine", "Printer", "Boiler"]));
    expect(row("Printer")).toHaveTextContent("Priya");
    expect(within(row("Printer")).getByRole("img", { name: "New" })).toBeInTheDocument();
    expect(row("Boiler")).not.toHaveTextContent("Priya");
    expect(await screen.findByRole("button", { name: "Notes, 1 newly shared" })).toBeInTheDocument();

    fireEvent.click(await screen.findByRole("button", { name: "All notes" }));
    const item = within(await screen.findByRole("menu")).getByRole("menuitemradio", { name: /Shared with me/ });
    expect(within(item).getByLabelText("1 new")).toBeInTheDocument();
    fireEvent.click(item);
    await waitFor(() => expect(rows()).toEqual(["Maine", "Printer"]));

    // Looked at, it isn't new.
    fireEvent.click(row("Printer"));
    await waitFor(() => expect(within(row("Printer")).queryByRole("img", { name: "New" })).toBeNull());
    expect(await screen.findByRole("button", { name: "Notes" })).toBeInTheDocument();
    expect(asked).toContain(`POST /notes/shared/seen?path=${encodeURIComponent(PRINTER)}`);
  });

  it("are typed in by whoever can, and only looked at by whoever can't", async () => {
    await openNotes();
    await editor();
    const bar = () => document.querySelector<HTMLElement>(".page-bar")!;
    await waitFor(() => expect(bar()).toHaveTextContent("Priya"));
    expect(within(bar()).queryByRole("button", { name: "Share" })).toBeNull();
    await type("Bring the lantern");
    await waitFor(() => expect(server.says(MAINE)).toContain("Bring the lantern"));
    expect(asked.some((one) => one.startsWith("PUT /files/page"))).toBe(false);
    fireEvent.click(within(bar()).getByRole("button", { name: "More" }));
    expect(within(await screen.findByRole("menu")).getAllByRole("menuitem").map((one) => one.textContent)).toEqual(["Download", "Remove from Shared with me"]);

    fireEvent.click(row("Printer"));
    await waitFor(() => expect(bar()).toHaveTextContent("View only"));
    expect(screen.queryByRole("toolbar", { name: "Formatting" })).toBeNull();
    // A favorite all the same, which is nobody's business but theirs.
    fireEvent.click(within(bar()).getByRole("button", { name: "Favorite" }));
    await waitFor(() => expect(favorites.has(PRINTER)).toBe(true));
    fireEvent.click(within(bar()).getByRole("button", { name: "More" }));
    fireEvent.click(await screen.findByRole("menuitem", { name: "Remove from Shared with me" }));
    await waitFor(() => expect(rows()).toEqual([expect.stringContaining("Maine"), "Boiler"]));
    expect(await screen.findByText("Removed.")).toBeInTheDocument();
  });

  it("say they're new in a notebook that is, until one of them's been opened", async () => {
    const home = ".shared/home";
    theirBooks = [{ path: home, name: "Home", access: "edit", isNew: true }];
    theirs.set(PRINTER, { access: "view" });
    for (const name of ["Paint", "Gutters"]) {
      server.put(`${home}/${name}.html`, `<h1>${name}</h1>`);
      theirs.set(`${home}/${name}.html`, { access: "edit", notebook: home, leaves: false, isNew: true });
    }
    server.put("Notes/Zebra.html", "<h1>Zebra</h1>");
    await openNotes();
    const marks = () => within(document.querySelector<HTMLElement>(".notes-rows")!).queryAllByRole("img", { name: "New" });
    await waitFor(() => expect(rows().slice(0, 3)).toEqual(["Zebra", "Gutters", "Paint"]));
    expect(marks()).toHaveLength(2);
    expect(await screen.findByRole("button", { name: /^Notes, \d newly shared$/ })).toBeInTheDocument();
    fireEvent.click(row("Paint"));
    await waitFor(() => expect(marks()).toHaveLength(0));
    expect(await screen.findByRole("button", { name: "Notes" })).toBeInTheDocument();
    expect(theirBooks[0].isNew).toBe(false);
    expect(asked.filter((one) => one.startsWith("POST /notes/shared/seen")).length).toBe(1);
  });

  it("acknowledges a newly shared notebook through an individually shared note opened before", async () => {
    const home = ".shared/home";
    await openNotes();
    fireEvent.click(await screen.findByRole("button", { name: /Printer/ }));
    const acknowledged = `POST /notes/shared/seen?path=${encodeURIComponent(PRINTER)}`;
    await waitFor(() => expect(asked).toContain(acknowledged));
    expect(await screen.findByRole("button", { name: "Notes" })).toBeInTheDocument();
    fireEvent.click(row("Maine"));

    // The individual share remains seen, but the same note is now new as part of the notebook.
    theirBooks = [{ path: home, name: "Home", access: "view", isNew: true }];
    theirs.set(PRINTER, { access: "view", notebook: home });
    fireEvent.focus(window);
    await waitFor(() => expect(within(row("Printer")).getByRole("img", { name: "New" })).toBeInTheDocument());
    fireEvent.click(row("Printer"));
    await waitFor(() => expect(asked.filter((one) => one === acknowledged)).toHaveLength(2));
    expect(await screen.findByRole("button", { name: "Notes" })).toBeInTheDocument();
    expect(theirBooks[0].isNew).toBe(false);
  });

  it("clears inherited marks but keeps other individually new notes when a notebook is acknowledged", async () => {
    const home = ".shared/home";
    theirBooks = [{ path: home, name: "Home", access: "view", isNew: true }];
    theirs.set(MAINE, { access: "edit", notebook: home });
    theirs.set(PRINTER, { access: "view", notebook: home, isNew: true });
    server.put(`${home}/Paint.html`, "<h1>Paint</h1>");
    theirs.set(`${home}/Paint.html`, { access: "view", notebook: home, leaves: false });
    server.pages.delete("Notes/Boiler.html");
    await openNotes();
    await waitFor(() => expect(asked).toContain(`POST /notes/shared/seen?path=${encodeURIComponent(`${home}/Paint.html`)}`));
    await waitFor(() => expect(within(row("Maine")).queryByRole("img", { name: "New" })).toBeNull());
    expect(within(row("Printer")).getByRole("img", { name: "New" })).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Notes, 1 newly shared" })).toBeInTheDocument();
  });

  it("come by the notebook too, which is had off the list whole", async () => {
    const home = ".shared/home";
    theirBooks = [{ path: home, name: "Home", access: "edit", isNew: true }];
    server.put(`${home}/Paint.html`, "<h1>Paint</h1>");
    theirs.set(`${home}/Paint.html`, { access: "edit", notebook: home, leaves: false });
    await openNotes();
    await waitFor(() => expect(rows()).toContain("Paint"));
    fireEvent.click(await screen.findByRole("button", { name: "All notes" }));
    fireEvent.click(within(await screen.findByRole("group", { name: "Shared notebooks" })).getByRole("menuitemradio"));
    await waitFor(() => expect(rows()).toEqual(["Paint"]));
    await waitFor(() => expect(theirBooks[0].isNew).toBe(false));
    // A note of one's own in it is made there.
    fireEvent.click(screen.getByRole("button", { name: "New note" }));
    await editor();
    theirs.set(`${home}/Gutters.html`, { access: "edit", notebook: home, leaves: false });
    await type("Gutters");
    await waitFor(() => expect([...server.pages.keys()]).toContain(`${home}/Gutters.html`));

    fireEvent.click(screen.getByRole("button", { name: "More for Home" }));
    fireEvent.click(await screen.findByRole("menuitem", { name: "Remove from Shared with me" }));
    expect(await screen.findByText("Home removed.")).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "All notes" })).toBeInTheDocument();
  });

  it("are shared with each person as they're chosen, and with whoever has a link", async () => {
    books = [{ path: "Notes/Travel", name: "Travel", from: "notes", notes: 0 }];
    await openNotes();
    await waitFor(() => expect(rows()).toHaveLength(3));
    fireEvent.click(row("Boiler"));
    fireEvent.click(await screen.findByRole("button", { name: "Share" }));
    const dialog = await screen.findByRole("dialog", { name: "Share “Boiler”" });
    const priya = await within(dialog).findByRole("combobox", { name: "What Priya can do" });
    expect(within(priya).getAllByRole("option").map((one) => one.textContent)).toEqual(["Not shared", "Viewer", "Commenter", "Editor"]);
    expect(dialog).toHaveTextContent("Viewer of its notebook");
    fireEvent.change(priya, { target: { value: "edit" } });
    await waitFor(() => expect(priya).toHaveValue("edit"));
    expect(people[0].access).toBe("edit");
    fireEvent.change(priya, { target: { value: "" } });
    await waitFor(() => expect(people[0].access).toBeNull());

    const link = within(dialog).getByRole("combobox", { name: "What anyone with the link can do" });
    expect(link).toHaveValue("");
    fireEvent.change(link, { target: { value: "view" } });
    expect(await within(dialog).findByLabelText("Link")).toHaveValue("https://ada.example.com/s/abc");
    fireEvent.change(link, { target: { value: "" } });
    await waitFor(() => expect(within(dialog).queryByLabelText("Link")).toBeNull());
    fireEvent.click(within(dialog).getByRole("button", { name: "Done" }));
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());

    await choose("All notes", "Travel");
    await choose("More for Travel", "Share…");
    expect(await screen.findByRole("dialog", { name: "Share “Travel”" })).toBeInTheDocument();
    expect(asked).toContain("GET /notes/people?path=Notes%2FTravel");
  });
});

