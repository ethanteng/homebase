import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";

/**
 * Favorites in My files: starred on their rows and beside an open folder's name, and listed on a page of their
 * own from whichever folder each is in. The host is stood in for, and keeps what it's told.
 */

const ME = { id: "u1", username: "ada", displayName: "Ada", isAdmin: false, createdAt: "2026-01-01T00:00:00Z", disabledAt: null };

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

const PATHS = ["Studio/", "Studio/Lee/", "Studio/Lee/quote.pdf", "Taxes/", "Taxes/2026/", "passport.jpg"];
let favorites: Set<string>;
let asked: string[];
let refuse: boolean;
/** How many more stars the host takes before it refuses the rest, when it's to. */
let takes: number;
/** Holds back the host's answer to a star until it's let go. */
let hold: Promise<void> | null;

const entry = (path: string) => {
  const isDirectory = path.endsWith("/");
  const inside = path.replace(/\/$/, "");
  return {
    name: inside.split("/").at(-1)!,
    path: inside,
    isDirectory,
    size: isDirectory ? null : 100,
    modifiedAt: "2026-12-14T12:00:00Z",
    preview: null,
    favorite: favorites.has(inside),
  };
};

async function serve(address: string, init?: RequestInit) {
  const url = new URL(address, "http://host");
  const path = url.searchParams.get("path") ?? "";
  asked.push(`${init?.method ?? "GET"} ${url.pathname}${path && ` ${path}`}`);
  if (url.pathname === "/session") return json({ setupNeeded: false, hostConfigured: true, user: ME });
  if (url.pathname === "/library") return json({ rootPath: "/Users/ada/Uncloud", name: "Uncloud", hostRoot: null, canPickFolder: false });
  if (url.pathname === "/storage") return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100 });
  if (url.pathname === "/imports/job") return json({ job: null });
  if (url.pathname === "/uploads") return json([]);
  if (url.pathname === "/shares") return json({ reachable: true, links: [] });
  if (url.pathname === "/files/size") return json({ bytes: 2048, files: 3 });
  if (url.pathname === "/files/favorites")
    return json({ entries: PATHS.map(entry).filter((one) => one.favorite) });
  if (url.pathname === "/files/favorite") {
    expect(new Headers(init?.headers).get("X-Homebase-User")).toBe(ME.id);
    const { favorite } = JSON.parse(String(init?.body)) as { favorite: boolean };
    await hold;
    if (refuse && takes-- <= 0) return json({ detail: "“passport.jpg” is no longer here. Refresh and try again." }, 404);
    if (favorite) favorites.add(path);
    else favorites.delete(path);
    return json({ favorite });
  }
  if (url.pathname === "/files/search")
    return json({ path, entries: PATHS.map(entry).filter((one) => one.name.includes(url.searchParams.get("q") ?? "")), complete: true });
  if (url.pathname === "/files")
    return json({
      path,
      favorite: favorites.has(path),
      entries: PATHS.map(entry).filter((one) => one.path.split("/").slice(0, -1).join("/") === path),
      skippedCount: 0,
      indexedAt: "",
    });
  return json({ detail: "Not available here." }, 404);
}

beforeEach(() => {
  window.location.hash = "";
  window.localStorage.clear();
  favorites = new Set();
  asked = [];
  refuse = false;
  takes = 0;
  hold = null;
  vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => serve(String(input).replace(/^.*\/api/, ""), init));
});
afterEach(() => vi.unstubAllGlobals());

const star = (name: string) => screen.findByRole("button", { name: `Favorite ${name}` });
const goTo = (name: string) =>
  fireEvent.click(within(screen.getByRole("navigation", { name: "Main" })).getByRole("button", { name }));
/** The rows listed, each by the name and place it's under. */
const rows = () =>
  [...document.querySelectorAll("tbody .file-name")].map((row) =>
    [...row.querySelectorAll(".found-name > span, :scope > span:not(.file-icon):not(.found-name)")].map((part) => part.textContent).join(" | "),
  );

async function openFiles() {
  render(<App />);
  fireEvent.click(await screen.findByRole("button", { name: "My files" }));
  await star("passport.jpg");
}

describe("Favorites", () => {
  it("are starred on their rows, and listed from every folder on a page under My files", async () => {
    favorites = new Set(["Studio/Lee/quote.pdf", "Taxes/2026"]);
    await openFiles();
    expect(await star("passport.jpg")).toHaveAttribute("aria-pressed", "false");
    fireEvent.click(await star("passport.jpg"));
    expect(await star("passport.jpg")).toHaveAttribute("aria-pressed", "true");
    await waitFor(() => expect(favorites).toContain("passport.jpg"));

    goTo("Favorites");
    expect(await screen.findByRole("heading", { name: "Favorites", level: 1 })).toBeInTheDocument();
    await star("passport.jpg, in My files");
    expect(rows()).toEqual(["2026 | Taxes", "passport.jpg | My files", "quote.pdf | Studio › Lee"]);
    expect(screen.getByText("3 items")).toBeInTheDocument();
    // Nothing is added to them or searched in them: they're starred where they are.
    expect(screen.queryByRole("button", { name: "Add files" })).toBeNull();
    expect(screen.queryByRole("searchbox")).toBeNull();

    // A folder opens in My files, with its star beside its name.
    fireEvent.click(screen.getByRole("button", { name: "Open 2026, in Taxes" }));
    expect(await screen.findByRole("heading", { name: "2026", level: 1 })).toBeInTheDocument();
    expect(await star("2026")).toHaveAttribute("aria-pressed", "true");
    fireEvent.click(await star("2026"));
    await waitFor(() => expect(favorites).not.toContain("Taxes/2026"));
  });

  it("keep one that's let go of where it is until they're looked at again", async () => {
    favorites = new Set(["Studio", "passport.jpg"]);
    await openFiles();
    goTo("Favorites");
    fireEvent.click(await star("Studio, in My files"));
    await waitFor(() => expect(favorites.size).toBe(1));
    expect(await star("Studio, in My files")).toHaveAttribute("aria-pressed", "false");
    expect(rows()).toHaveLength(2);

    goTo("My files");
    expect(await star("Studio")).toHaveAttribute("aria-pressed", "false");
    goTo("Favorites");
    await star("passport.jpg, in My files");
    expect(rows()).toEqual(["passport.jpg | My files"]);
  });

  it("say so when there are none", async () => {
    await openFiles();
    goTo("Favorites");
    expect(await screen.findByRole("heading", { name: "No favorites yet" })).toBeInTheDocument();
  });

  it("wait for a star that's still on its way, so it isn't missing from them", async () => {
    let letGo = () => {};
    hold = new Promise((resolve) => (letGo = resolve));
    await openFiles();
    fireEvent.click(await star("passport.jpg"));
    goTo("Favorites");
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 20));
    });
    expect(asked).not.toContain("GET /files/favorites");
    letGo();
    await star("passport.jpg, in My files");
  });

  it("refreshes Favorites when a star finishes after the list has stopped waiting for it", async () => {
    let letGo = () => {};
    hold = new Promise((resolve) => (letGo = resolve));
    await openFiles();
    fireEvent.click(await star("passport.jpg"));
    goTo("Favorites");
    // The list can still be read after three seconds, even while the star is on its way.
    await screen.findByRole("heading", { name: "No favorites yet" }, { timeout: 5000 });
    letGo();
    await star("passport.jpg, in My files");
    expect(asked.filter((one) => one === "GET /files/favorites")).toHaveLength(2);
  }, 8000);

  it("reports a failed star on Favorites even after leaving My files", async () => {
    let letGo = () => {};
    hold = new Promise((resolve) => (letGo = resolve));
    refuse = true;
    await openFiles();
    fireEvent.click(await star("passport.jpg"));
    goTo("Favorites");
    await screen.findByRole("heading", { name: "Favorites", level: 1 });
    letGo();
    expect(await screen.findByRole("alert")).toHaveTextContent("“passport.jpg” is no longer here.");
    expect(await screen.findByRole("heading", { name: "No favorites yet" })).toBeInTheDocument();
  });

  it("keeps a search result starred when refresh returns its old status before the write finishes", async () => {
    let letGo = () => {};
    hold = new Promise((resolve) => (letGo = resolve));
    await openFiles();
    fireEvent.change(screen.getByRole("searchbox"), { target: { value: "quote" } });
    const quote = () => screen.findByRole("button", { name: /Favorite quote.pdf/ });
    fireEvent.click(await quote());
    expect(await quote()).toHaveAttribute("aria-pressed", "true");
    fireEvent.click(screen.getByRole("button", { name: "Refresh" }));
    await waitFor(() => expect(asked.filter((one) => one === "GET /files/search")).toHaveLength(2));
    letGo();
    await waitFor(() => expect(favorites).toContain("Studio/Lee/quote.pdf"));
    await waitFor(() => expect(asked.filter((one) => one === "GET /files")).toHaveLength(2));
    expect(await quote()).toHaveAttribute("aria-pressed", "true");
  });

  it("are left as the last thing said of them, however quickly it's said", async () => {
    let letGo = () => {};
    hold = new Promise((resolve) => (letGo = resolve));
    await openFiles();
    for (let press = 0; press < 3; press++) fireEvent.click(await star("passport.jpg"));
    fireEvent.click(await star("passport.jpg"));
    expect(await star("passport.jpg")).toHaveAttribute("aria-pressed", "false");
    letGo();
    await waitFor(() => expect(asked.filter((one) => one.startsWith("POST /files/favorite"))).toHaveLength(4));
    await waitFor(() => expect(favorites.size).toBe(0));
  });

  it("go back to what the host has when it hears none, or only some, of what was said", async () => {
    refuse = true;
    let letGo = () => {};
    hold = new Promise((resolve) => (letGo = resolve));
    await openFiles();
    // On and off again, and neither heard: it never was one.
    fireEvent.click(await star("passport.jpg"));
    fireEvent.click(await star("passport.jpg"));
    letGo();
    expect(await screen.findByRole("alert")).toBeInTheDocument();
    expect(await star("passport.jpg")).toHaveAttribute("aria-pressed", "false");

    // On, which is heard, then off, which isn't: it is one.
    takes = 1;
    hold = new Promise((resolve) => (letGo = resolve));
    fireEvent.click(await star("passport.jpg"));
    expect(screen.queryByRole("alert")).toBeNull();
    fireEvent.click(await star("passport.jpg"));
    letGo();
    expect(await screen.findByRole("alert")).toBeInTheDocument();
    expect(favorites).toContain("passport.jpg");
    expect(await star("passport.jpg")).toHaveAttribute("aria-pressed", "true");
  });

  it("aren't when the host couldn't be told, and say why", async () => {
    refuse = true;
    await openFiles();
    fireEvent.click(await star("passport.jpg"));
    expect(await screen.findByRole("alert")).toHaveTextContent("“passport.jpg” is no longer here.");
    expect(await star("passport.jpg")).toHaveAttribute("aria-pressed", "false");

    // Tried again once it can be, there's nothing left to say.
    refuse = false;
    fireEvent.click(await star("passport.jpg"));
    await waitFor(() => expect(favorites).toContain("passport.jpg"));
    expect(screen.queryByRole("alert")).toBeNull();
  });
});
