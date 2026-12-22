import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import { crumbsOf, readable } from "./sharedFiles";
import type { LibraryEntry } from "./api";

/**
 * Files and folders people here share with each other: Shared with me under My files, what can be done in a folder that
 * somebody lets one change or only look at, and sharing one's own. The host is stood in for; what the page asks it, and
 * what it shows, is not.
 */

const ME = { id: "u1", username: "sam", displayName: "Sam", isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null };
const PRIYA = { id: "u2", name: "Priya" };
const THEO = { id: "u3", name: "Theo" };
const FAMILY = ".shared/aaa/Family photos";
const BAND = ".shared/bbb/Band";

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const entry = (path: string, more: Partial<LibraryEntry> = {}): LibraryEntry => {
  const isDirectory = !/\.\w+$/.test(path);
  return { name: path.split("/").at(-1)!, path, isDirectory, size: isDirectory ? null : 100, modifiedAt: "2026-12-14T12:00:00Z", preview: null, favorite: false, ...more };
};

let shared: LibraryEntry[];
let folders: Record<string, LibraryEntry[]>;
let about: Record<string, { owner: typeof PRIYA; access: "view" | "comment" | "edit"; isNew?: boolean }>;
let people: { id: string; name: string; access: string | null; mixed: boolean; folder: string | null }[];
let files: number;
let sent: { method: string; path: string; body: unknown }[];

async function serve(address: string, init?: RequestInit) {
  const url = new URL(address, "http://host");
  const path = url.searchParams.get("path") ?? "";
  const method = init?.method ?? "GET";
  const body = init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : null;
  if (method !== "GET") sent.push({ method, path: `${url.pathname}${path && ` ${path}`}`, body });
  switch (url.pathname) {
    case "/session": return json({ setupNeeded: false, hostConfigured: true, user: ME });
    case "/library": return json({ rootPath: "/Users/sam/Uncloud", name: "Uncloud", hostRoot: null, canPickFolder: false });
    case "/storage": return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100 });
    case "/imports/job": return json({ job: null });
    case "/imports/sources": return json({ canAddFolders: false, accounts: [{ id: "dropbox", name: "Dropbox", connected: false, configured: true }], places: [], suggestions: [] });
    case "/uploads": return json([]);
    case "/shares": return json({ reachable: true, links: [], withPeople: ["Papers", "Taxes/2026/Return.pdf"] });
    case "/notes/shared/new": return json({ notes: 0, lists: 0, files });
    case "/files/size": return json({ bytes: 2048, files: 3 });
    case "/files/shared":
      if (method === "DELETE") shared = shared.filter((one) => one.path !== path);
      return json(method === "DELETE" ? { removed: true } : { entries: shared });
    case "/files/shared/seen":
      files--;
      shared = shared.map((one) => (one.path === path ? { ...one, isNew: false } : one));
      return json({ seen: true });
    case "/files/favorites": return json({ entries: [entry("Taxes"), entry(`${FAMILY}/Maine`, { owner: PRIYA, access: "edit", favorite: true })] });
    case "/files/people": {
      const { person, access } = body as { person?: string; access?: string | null };
      if (method === "PUT") people = people.map((one) => (one.id === person ? { ...one, access: access ?? null, mixed: false } : one));
      return json({ people });
    }
    case "/files/move": case "/files/copy": return json({ items: (body!.paths as string[]).map((from) => ({ from, to: `${body!.destination as string}/${from.split("/").at(-1)!}` })) });
    case "/files/delete": return json({ deleted: 1 });
    case "/files/comments": return json({ comments: [], commenting: true });
    case "/files/file": return new Response("words");
    case "/files":
      return folders[path] ? json({ path, favorite: false, entries: folders[path], skippedCount: 0, indexedAt: "", ...about[path] }) : json({ detail: "This isn’t shared with you any more." }, 404);
    default: return json({ detail: "Not available here." }, 404);
  }
}

beforeEach(() => {
  window.location.hash = "";
  window.localStorage.clear();
  const hers = { owner: PRIYA, access: "edit" as const };
  const his = { owner: THEO, access: "view" as const };
  const itself = { leaves: true, stays: true };
  shared = [entry(FAMILY, { ...hers, ...itself, isNew: true }), entry(BAND, { ...his, ...itself }), entry(".shared/ccc/Card.txt", { ...his, ...itself, isNew: true, preview: "text" })];
  folders = {
    "": [entry("Papers", { people: ["Priya", "Theo"] }), entry("Taxes"), entry("Lease.txt")],
    Papers: [],
    [FAMILY]: [entry(`${FAMILY}/Maine`, hers), entry(`${FAMILY}/Porch.jpg`, { ...hers, preview: "image" })],
    [`${FAMILY}/Maine`]: [],
    [BAND]: [entry(`${BAND}/Takes`, his), entry(`${BAND}/Songs.txt`, { ...his, preview: "text" })],
  };
  about = { [FAMILY]: { ...hers, isNew: true }, [`${FAMILY}/Maine`]: hers, [BAND]: his };
  people = [{ ...PRIYA, access: "edit", mixed: false, folder: null }, { ...THEO, access: null, mixed: false, folder: "view" }];
  files = 2;
  sent = [];
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => serve(String(input).replace(/^.*\/api/, ""), init));
});
afterEach(() => vi.unstubAllGlobals());

const main = () => screen.getByRole("navigation", { name: "Main" });
const item = (name: RegExp | string) => within(main()).getByRole("button", { name });
const rows = () => [...document.querySelectorAll("tbody .file-name")].map((row) => row.textContent);
/** The names on Shared with me, without whose each is, which is also under them where there's no room for a column. */
const names = () => [...document.querySelectorAll("tbody .found-name > span:first-child")].map((name) => name.textContent);
const actions = () => within(screen.getByRole("toolbar", { name: "Selected items" })).getAllByRole("button").map((button) => button.textContent || button.getAttribute("aria-label"));
const tick = (name: string) => fireEvent.click(screen.getByRole("checkbox", { name: `Select ${name}` }));

async function open(name = "Shared with me") {
  render(<App />);
  fireEvent.click(await screen.findByRole("button", { name: "My files" }));
  await screen.findByRole("heading", { name: "My files", level: 1 });
  if (name !== "My files") fireEvent.click(item(new RegExp(`^${name}`)));
  await screen.findByRole("heading", { name, level: 1 });
  await waitFor(() => expect(rows().length).toBeGreaterThan(0));
}
async function openFamily() {
  await open();
  fireEvent.click(screen.getByRole("button", { name: "Open Family photos" }));
  await screen.findByRole("heading", { name: "Family photos", level: 1 });
  await screen.findByText("Porch.jpg");
}

describe("an address", () => {
  it("is read without what says whose share it is", () => {
    expect(crumbsOf(`${FAMILY}/Maine`)).toEqual([{ name: "Family photos", path: FAMILY }, { name: "Maine", path: `${FAMILY}/Maine` }]);
    expect(crumbsOf("House/Papers").map((crumb) => crumb.path)).toEqual(["House", "House/Papers"]);
    expect(readable(`${FAMILY}/Maine/Boat.jpg`)).toBe("Family photos/Maine/Boat.jpg");
  });
});

describe("Shared with me", () => {
  it("lists what people share with whose each is, and how many are new in the sidebar", async () => {
    await open();
    expect(item(/^Shared with me/)).toHaveAttribute("aria-current", "page");
    await waitFor(() => expect(item(/^Shared with me/)).toHaveTextContent("2, 2 newly shared"));
    expect(names()).toEqual(["Band", "Family photos", "Card.txt"]);
    expect([...document.querySelectorAll(".owner-cell")].map((cell) => cell.textContent)).toEqual(["TTheo", "PPriya", "TTheo"]);
    expect(screen.getAllByRole("img", { name: "New" })).toHaveLength(2);
    // By whose they are, and by name among each person's.
    fireEvent.click(screen.getByRole("button", { name: "Shared by" }));
    expect(names()).toEqual(["Family photos", "Band", "Card.txt"]);
    // Nothing's added to the list itself.
    expect(screen.queryByRole("button", { name: "Add files" })).toBeNull();
    // Only to look at, there's nothing to download it with.
    expect(screen.queryByRole("link", { name: /^Download/ })).toBeNull();
  });

  it("says so when there's nothing", async () => {
    shared = [];
    render(<App />);
    await screen.findByRole("navigation", { name: "Main" });
    fireEvent.click(item(/^Shared with me/));
    expect(await screen.findByRole("heading", { name: "Nothing’s shared with you yet" })).toBeInTheDocument();
  });

  it("has something looked at once it's open, whether it's a folder or a file", async () => {
    await openFamily();
    await waitFor(() => expect(sent).toEqual([{ method: "POST", path: `/files/shared/seen ${FAMILY}`, body: null }]));
    await waitFor(() => expect(item(/^Shared with me/)).toHaveTextContent("1, 1 newly shared"));
    fireEvent.click(within(screen.getByRole("navigation", { name: "Folder path" })).getByRole("button", { name: "Shared with me" }));
    await screen.findByRole("heading", { name: "Shared with me", level: 1 });
    fireEvent.click(await screen.findByRole("button", { name: "Details for Card.txt" }));
    await waitFor(() => expect(sent.at(-1)!.path).toBe("/files/shared/seen .shared/ccc/Card.txt"));
    await waitFor(() => expect(screen.queryByRole("img", { name: "New" })).toBeNull());
    const details = screen.getByRole("complementary", { name: "File details" });
    expect(details).toHaveTextContent("Shared byTheo");
    expect(details).toHaveTextContent("LocationCard.txt");
    expect(within(details).queryByRole("link", { name: /Download/ })).toBeNull();
    expect(within(details).getAllByRole("button").map((button) => button.textContent)).toEqual(["", "Preview", "Remove from Shared with me"]);
  });

  it("takes something off the list, and offers only what can be done with all that's ticked", async () => {
    await open();
    tick("Family photos");
    expect(actions()).toEqual(["Copy to…", "Remove from Shared with me", "Clear selection"]);
    tick("Band");
    expect(actions()).toEqual(["Remove from Shared with me", "Clear selection"]);
    tick("Family photos");
    fireEvent.click(screen.getByRole("button", { name: "Remove from Shared with me" }));
    await waitFor(() => expect(names()).toEqual(["Family photos", "Card.txt"]));
    expect(sent).toEqual([{ method: "DELETE", path: `/files/shared ${BAND}`, body: null }]);
    expect(screen.getByRole("status")).toHaveTextContent("Removed “Band” from Shared with me.");
  });
});

describe("a folder somebody shares", () => {
  it("is worked in as one's own is by an editor, in the same place in the sidebar", async () => {
    await openFamily();
    expect(item(/^Shared with me/)).toHaveAttribute("aria-current", "page");
    expect(item("My files")).toHaveClass("within");
    const heading = screen.getByRole("main").querySelector<HTMLElement>(".page-heading")!;
    expect(heading).toHaveTextContent("Priya");
    expect(heading).not.toHaveTextContent("View only");
    expect(within(heading).getByRole("button", { name: "New folder" })).toBeInTheDocument();
    tick("Porch.jpg");
    expect(actions()).toEqual(["Copy to…", "Move to…", "Rename…", "Delete", "Clear selection"]);

    // It's whoever's it is who can have it back.
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    const dialog = screen.getByRole("dialog");
    expect(dialog).toHaveTextContent("“Porch.jpg” will move to Priya’s Trash. Only its owner can restore it.");
    fireEvent.click(within(dialog).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(sent.at(-1)).toEqual({ method: "POST", path: "/files/delete", body: { paths: [`${FAMILY}/Porch.jpg`] } }));
    expect(await screen.findByText("Moved “Porch.jpg” to Priya’s Trash.")).toBeInTheDocument();
  });

  it("is added to from this device and nowhere else", async () => {
    await openFamily();
    fireEvent.click(screen.getByRole("button", { name: "Add files" }));
    const dialog = await screen.findByRole("dialog", { name: "Add files" });
    expect(await within(dialog).findByText("Family photos")).toBeInTheDocument();
    expect(dialog).not.toHaveTextContent("Dropbox");
    expect(within(dialog).queryByRole("button", { name: /All places/ })).toBeNull();
  });

  it("is only looked at by somebody who isn't an editor", async () => {
    await open();
    fireEvent.click(screen.getByRole("button", { name: "Open Band" }));
    await screen.findByText("Songs.txt");
    const heading = screen.getByRole("main").querySelector<HTMLElement>(".page-heading")!;
    expect(heading).toHaveTextContent("View only");
    expect(within(heading).queryByRole("button", { name: "Add files" })).toBeNull();
    expect(screen.queryByRole("checkbox")).toBeNull();
    expect(screen.queryByRole("link", { name: /^Download/ })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Details for Songs.txt" }));
    fireEvent.click(screen.getByRole("button", { name: "Preview" }));
    const viewer = await screen.findByRole("dialog", { name: "Songs.txt" });
    expect(await within(viewer).findByText("words")).toBeInTheDocument();
    expect(within(viewer).queryByRole("link", { name: /Download/ })).toBeNull();
    expect(within(viewer).queryByRole("complementary", { name: "Comments" })).toBeNull();
  });

  it("doesn't offer to take away what's shared to change in a folder that's only to look at", async () => {
    folders[BAND] = [entry(`${BAND}/Takes`, { owner: THEO, access: "edit", stays: true }), entry(`${BAND}/Songs.txt`, { owner: THEO, access: "edit", stays: true, preview: "text" })];
    await open();
    fireEvent.click(screen.getByRole("button", { name: "Open Band" }));
    await screen.findByText("Songs.txt");
    tick("Takes");
    expect(actions()).toContain("Copy to…");
    for (const taking of ["Move to…", "Rename…", "Delete"]) expect(actions()).not.toContain(taking);
    fireEvent.click(screen.getByRole("button", { name: "Details for Songs.txt" }));
    const details = await screen.findByRole("complementary", { name: /details/i });
    expect(within(details).getByRole("button", { name: "Copy to…" })).toBeInTheDocument();
    expect(within(details).queryByRole("button", { name: "Delete" })).not.toBeInTheDocument();
  });

  it("says when it isn't shared any more, with a way back to what is", async () => {
    await open();
    delete folders[BAND];
    fireEvent.click(screen.getByRole("button", { name: "Open Band" }));
    expect(await screen.findByText("This isn’t shared with you any more.")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Back to Shared with me" }));
    expect(await screen.findByRole("heading", { name: "Shared with me", level: 1 })).toBeInTheDocument();
  });

  it("is open again when the page is loaded at it", async () => {
    window.location.hash = encodeURIComponent(FAMILY);
    render(<App />);
    expect(await screen.findByRole("heading", { name: "Family photos", level: 1 })).toBeInTheDocument();
    expect(item(/^Shared with me/)).toHaveAttribute("aria-current", "page");
  });
});

describe("copying and moving", () => {
  it("reaches folders that can be added to, from one's own", async () => {
    await open("My files");
    tick("Lease.txt");
    fireEvent.click(screen.getByRole("button", { name: "Move to…" }));
    const dialog = screen.getByRole("dialog");
    fireEvent.click(await within(dialog).findByRole("button", { name: "Shared with me" }));
    // Only those, with whose each is; and not the list itself.
    const list = within(dialog).getByRole("list", { name: "Folders" });
    await waitFor(() => expect(within(list).getAllByRole("button").map((button) => button.textContent)).toEqual(["Family photosPPriya"]));
    expect(within(dialog).getByRole("button", { name: "Move here" })).toBeDisabled();
    fireEvent.click(within(list).getByRole("button"));
    expect(await within(dialog).findByText("The original goes to your Trash.")).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole("button", { name: "Move here" }));
    await waitFor(() => expect(sent.at(-1)).toEqual({ method: "POST", path: "/files/move", body: { paths: ["Lease.txt"], destination: FAMILY } }));
    expect(await screen.findByText("Moved “Lease.txt” to Family photos.")).toBeInTheDocument();
  });

  it("starts where something is, and says what becomes of it when it's taken out", async () => {
    await openFamily();
    tick("Porch.jpg");
    fireEvent.click(screen.getByRole("button", { name: "Move to…" }));
    const dialog = screen.getByRole("dialog");
    await within(dialog).findByRole("button", { name: "Maine" });
    const path = within(dialog).getByRole("navigation", { name: "Destination folder" });
    expect(within(path).getAllByRole("button").map((button) => button.textContent)).toEqual(["My files", "Shared with me", "Family photos"]);
    expect(dialog).not.toHaveTextContent("The original goes");
    fireEvent.click(within(path).getByRole("button", { name: "My files" }));
    expect(await within(dialog).findByText("The original goes to Priya’s Trash.")).toBeInTheDocument();
  });
});

describe("sharing one's own", () => {
  const level = (dialog: HTMLElement, name: string) => within(dialog).findByRole<HTMLSelectElement>("combobox", { name: `What ${name} can do` });

  it("says who has it on its row, and lists everybody with what they can do", async () => {
    await open("My files");
    expect(screen.getByLabelText("Shared with Priya and Theo")).toBeInTheDocument();
    tick("Papers");
    fireEvent.click(screen.getByRole("button", { name: "Share…" }));
    const dialog = screen.getByRole("dialog");
    expect(within(dialog).getByRole("heading")).toHaveTextContent("Share “Papers”");
    expect(await level(dialog, "Priya")).toHaveDisplayValue("Editor");
    const theo = await level(dialog, "Theo");
    expect(theo).toHaveDisplayValue("Not shared");
    expect(dialog).toHaveTextContent("Viewer of its folder");
    await act(async () => void fireEvent.change(theo, { target: { value: "comment" } }));
    await waitFor(() => expect(theo).toHaveDisplayValue("Commenter"));
    expect(sent.at(-1)).toEqual({ method: "PUT", path: "/files/people", body: { paths: ["Papers"], person: "u3", access: "comment" } });
    await act(async () => void fireEvent.change(theo, { target: { value: "" } }));
    expect(sent.at(-1)!.body).toEqual({ paths: ["Papers"], person: "u3", access: null });

    // Each row says who has it now, and what was ticked still is.
    folders[""] = folders[""].map((one) => (one.name === "Papers" ? { ...one, people: ["Priya"] } : one));
    await act(async () => void fireEvent.change(theo, { target: { value: "" } }));
    await act(async () => void fireEvent.change(await level(dialog, "Priya"), { target: { value: "view" } }));
    expect(await screen.findByLabelText("Shared with Priya")).toBeInTheDocument();
    expect(screen.getByRole("checkbox", { name: "Select Papers" })).toBeChecked();
  });

  it("says so before something that people have is deleted, or a folder with it in", async () => {
    await open("My files");
    tick("Lease.txt");
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    expect(screen.getByRole("dialog")).not.toHaveTextContent("stops sharing it");
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Cancel" }));
    tick("Lease.txt");
    tick("Taxes");
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    expect(screen.getByRole("dialog")).toHaveTextContent("Deleting what’s shared stops sharing it. Restoring won’t share it again.");
  });

  it("shares several at once, saying when somebody can do more with some than others", async () => {
    people[0] = { ...people[0], access: null, mixed: true };
    await open("My files");
    tick("Papers");
    tick("Taxes");
    fireEvent.click(screen.getByRole("button", { name: "Share…" }));
    const dialog = screen.getByRole("dialog");
    expect(within(dialog).getByRole("heading")).toHaveTextContent("Share 2 items");
    const priya = await level(dialog, "Priya");
    expect(priya).toHaveDisplayValue("Mixed");
    await act(async () => void fireEvent.change(priya, { target: { value: "view" } }));
    await waitFor(() => expect(priya).toHaveDisplayValue("Viewer"));
    expect(sent.at(-1)!.body).toEqual({ paths: ["Papers", "Taxes"], person: "u2", access: "view" });
    expect(within(priya).queryByRole("option", { name: "Mixed" })).toBeNull();
  });
});

describe("favorites", () => {
  it("have whose each is, and open where it's shared", async () => {
    await open("Favorites");
    expect(rows()).toEqual(["MainePPriyaFamily photos", "TaxesMy files"]);
    fireEvent.click(screen.getByRole("button", { name: /^Open Maine/ }));
    expect(await screen.findByRole("heading", { name: "Maine", level: 1 })).toBeInTheDocument();
    expect(item(/^Shared with me/)).toHaveAttribute("aria-current", "page");
  });
});
