import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import App from "./App";
import { askAs } from "./api";
import type { ShareAccess, ShareLink } from "./api";
import SharedPage from "./SharedPage";
import ShareWith from "./ShareWith";
import type { Shareable } from "./ShareWith";
import { ownNotes } from "./pages/hosts";
import { abandonAll } from "./pages/sitting";
import { PageView } from "./pages/PageView";
import { looksLikeOurs } from "./pages/urls";
import { filePages } from "./sharedFiles";

/**
 * What a shared note links to (docs/notes.md, What a note links to): a link leads whoever's reading to what they have of
 * it, by what the host says; and sharing a note offers to share what it links to, with people here and by link.
 */

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
const click = (element: HTMLElement) => act(async () => element.click());

const HERE = "https://uncloud.test/?note#";
const SO_FAR = "Notion/Uncloud/Marketing So Far.html";
const TRACKER = "Notion/Uncloud/Tracker.html";

let opened: string[];
beforeEach(() => {
  opened = [];
  askAs("me");
  vi.stubGlobal("open", (url: string) => void opened.push(url));
  vi.spyOn(window, "open").mockImplementation((url) => (opened.push(String(url)), null));
});
afterEach(() => {
  abandonAll();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.history.replaceState(null, "", "/");
});

describe("a link in a shared note", () => {
  const page = (body: string) => `<html><head><meta name="generator" content="Uncloud"></head><body>\n<article class="page">\n${body}\n</article>\n</body></html>`;
  const link = (href: string, words: string) => `<p><a href="${href}">${words}</a></p>`;
  let asked: URL[];
  let leads: Record<string, { place: string; path: string } | Response | Error | Promise<Response>>;

  /** The host, with one page that links everywhere, and what it says each link leads to. */
  function host(links: string) {
    asked = [];
    vi.stubGlobal("fetch", async (input: RequestInfo | URL) => {
      const url = new URL(String(input), "http://localhost");
      if (url.pathname.endsWith("/link")) {
        asked.push(url);
        const lead = await leads[url.searchParams.get("href")!];
        if (lead instanceof Error) throw lead;
        return lead instanceof Response ? lead : lead ? json(lead) : json({ detail: "What this links to isn’t shared with you. Ask Sam to share it." }, 404);
      }
      if (url.pathname === "/api/shared/T") return json({ sharedBy: "Sam", access: "view", items: [{ name: "Plan.html", path: "Plan.html", isDirectory: false, size: 1, modifiedAt: "2026-12-19T00:00:00Z", preview: "page" }] });
      const path = url.searchParams.get("path") ?? "";
      return new Response(JSON.stringify({ html: page(/Plan|\.shared\/a\.html/.test(path) ? `<h1>Plan</h1>${links}` : `<h1>It’s ${path}</h1>`), kind: "uncloud", editable: false }), {
        status: 200, headers: { "Content-Type": "application/json", ETag: '"1"' },
      });
    });
  }

  it("opens what its reader has of that, where they have it", async () => {
    const at = { page: `${HERE}${encodeURIComponent(SO_FAR)}`, pdf: "https://uncloud.test/api/files/file?path=a.pdf", folder: "https://uncloud.test/#House" };
    leads = {
      [at.page]: { place: "note", path: ".shared/b/Marketing So Far.html" }, "../House/Saved.html": { place: "page", path: ".shared/c/Saved.html" },
      [at.pdf]: { place: "file", path: ".shared/d/a.pdf" }, [at.folder]: { place: "folder", path: ".shared/e/House" },
      "https://example.com/#pricing": { place: "web", path: "" },
    };
    host(link(at.page, "So far") + link("../House/Saved.html", "Saved") + link(at.pdf, "Quote") + link(at.folder, "House")
      + link("https://example.com/#pricing", "Prices") + link("https://example.com/news", "News") + link(`${HERE}Notes%2FDiary.html`, "Diary"));
    render(<PageView path=".shared/a.html" host={ownNotes} download={null} />);

    await click(await screen.findByRole("link", { name: "Quote" }));
    await click(screen.getByRole("link", { name: "House" }));
    await click(screen.getByRole("link", { name: "Saved" }));
    await click(screen.getByRole("link", { name: "Prices" }));
    expect(opened).toEqual(["/?file#.shared%2Fd%2Fa.pdf", "/#.shared%2Fe%2FHouse", "/?file#.shared%2Fc%2FSaved.html", "https://example.com/#pricing"]);
    expect(asked.map((url) => [url.pathname, url.searchParams.get("page"), url.searchParams.get("notes")])).toContainEqual(["/api/files/link", ".shared/a.html", "true"]);
    // What's plainly the web's isn't asked about.
    const before = asked.length;
    await click(screen.getByRole("link", { name: "News" }));
    expect([opened.at(-1), asked.length]).toEqual(["https://example.com/news", before]);

    // What they don't have, they're told to ask for.
    await click(screen.getByRole("link", { name: "Diary" }));
    expect(await screen.findByText("What this links to isn’t shared with you. Ask Sam to share it.")).toBeInTheDocument();
    expect(opened).toHaveLength(5);

    // Another note opens here, in place of this one, with the way back.
    await click(screen.getByRole("link", { name: "So far" }));
    expect(await screen.findByRole("heading", { name: "It’s .shared/b/Marketing So Far.html" })).toBeInTheDocument();
    await click(screen.getByRole("button", { name: "Back" }));
    expect(await screen.findByRole("link", { name: "So far" })).toBeInTheDocument();
  });

  it("opens among files, when it's there that the page is", async () => {
    leads = { [`${HERE}a`]: { place: "page", path: ".shared/b/Uncloud/So far.html" }, [`${HERE}b`]: { place: "note", path: ".shared/c.html" } };
    host(link(`${HERE}a`, "So far") + link(`${HERE}b`, "Only in Notes"));
    render(<PageView path=".shared/a/Plan.html" host={filePages(false)} download={null} />);
    await click(await screen.findByRole("link", { name: "Only in Notes" }));
    expect([opened, asked[0].searchParams.get("notes")]).toEqual([["/?note#.shared%2Fc.html"], "false"]);
    await click(screen.getByRole("link", { name: "So far" }));
    expect(await screen.findByRole("heading", { name: "It’s .shared/b/Uncloud/So far.html" })).toBeInTheDocument();
  });

  it("is followed as it's written when the host doesn't know of this, or it's a path in one's own", async () => {
    // A host from before it could answers every address it doesn't know with the app itself.
    leads = { [`${HERE}a`]: new Response("<!doctype html>", { status: 200 }) };
    host(link(`${HERE}a`, "So far") + link("Boiler.html", "Boiler"));
    render(<PageView path="Notes/Plan.html" host={ownNotes} download={null} />);
    await click(await screen.findByRole("link", { name: "So far" }));
    await waitFor(() => expect(opened).toEqual([`${HERE}a`]));
    await click(screen.getByRole("link", { name: "Boiler" }));
    expect(await screen.findByRole("heading", { name: "It’s Notes/Boiler.html" })).toBeInTheDocument();
    expect(asked).toHaveLength(1);
  });

  it("opens what goes with a note that's shared by link, and says so when it doesn't", async () => {
    leads = { [`${HERE}a`]: { place: "page", path: "Plan (2).html" }, [`${HERE}pdf`]: { place: "file", path: "a.pdf (2)" }, [`${HERE}zip`]: { place: "file", path: "a.zip" } };
    host(link(`${HERE}a`, "So far") + link(`${HERE}pdf`, "Quote") + link(`${HERE}zip`, "Archive") + link(`${HERE}b`, "Diary"));
    render(<SharedPage token="T" />);
    await click(await screen.findByRole("link", { name: "Quote" }));
    expect(screen.getByRole("link", { name: "Shared from Uncloud · uncloud.life" })).toHaveAttribute("href", "https://www.uncloud.life/");
    expect(opened).toEqual(["/api/shared/T/file?path=a.pdf+%282%29"]);
    await click(screen.getByRole("link", { name: "Archive" }));
    expect(await screen.findByText("This can’t be shown here, and only editors can download it.")).toBeInTheDocument();
    await click(screen.getByRole("link", { name: "Diary" }));
    expect(await screen.findByText(/isn’t shared with you/)).toBeInTheDocument();
    expect(asked.map((url) => `${url.pathname} ${url.searchParams.get("page")}`)).toContain("/api/shared/T/link Plan.html");
    await click(screen.getByRole("link", { name: "So far" }));
    expect(await screen.findByRole("button", { name: "Back" })).toBeInTheDocument();
  });

  it("asks the host about relative links above a shared note’s shortened address", async () => {
    leads = { "../House/Quote.pdf": { place: "file", path: "Quote.pdf" }, "../../Other/Note.html": { place: "page", path: "Note.html" } };
    host(link("../House/Quote.pdf", "Quote") + link("../../Other/Note.html", "Other") + link("#section", "Section"));
    render(<SharedPage token="T" />);
    await click(await screen.findByRole("link", { name: "Quote" }));
    expect(opened).toEqual(["/api/shared/T/file?path=Quote.pdf"]);
    await click(screen.getByRole("link", { name: "Section" }));
    expect(asked).toHaveLength(1);
    await click(screen.getByRole("link", { name: "Other" }));
    expect(asked.map((url) => url.searchParams.get("href"))).toEqual(["../House/Quote.pdf", "../../Other/Note.html"]);
    expect(await screen.findByRole("button", { name: "Back" })).toBeInTheDocument();
  });

  it("falls back for the older host’s missing-endpoint problem, but not for denied requests", async () => {
    const old = json({ detail: "This endpoint doesn’t exist." }, 404);
    leads = {
      [`${HERE}a`]: old,
      "Other.html": json({ detail: "This endpoint doesn’t exist." }, 404),
      [`${HERE}b`]: json({ detail: "What this links to isn’t shared with you." }, 404),
    };
    host(link(`${HERE}a`, "Older") + link("Other.html", "Relative") + link(`${HERE}b`, "Denied"));
    render(<PageView path=".shared/a.html" host={ownNotes} download={null} />);
    await click(await screen.findByRole("link", { name: "Older" }));
    expect(opened).toEqual([`${HERE}a`]);
    await click(screen.getByRole("link", { name: "Denied" }));
    expect(await screen.findByText("What this links to isn’t shared with you.")).toBeInTheDocument();
    expect(opened).toHaveLength(1);
    await click(screen.getByRole("link", { name: "Relative" }));
    expect(await screen.findByRole("heading", { name: "It’s .shared/Other.html" })).toBeInTheDocument();
  });

  it("still opens another page of a shared notebook while the host can't be reached, as the iPhone has those it's read", async () => {
    leads = { [`${HERE}c`]: new TypeError("Load failed"), "Boiler.html": new TypeError("Load failed"), "a.pdf": new TypeError("Load failed") };
    host(link(`${HERE}c`, "Elsewhere") + link("a.pdf", "Quote") + link("Boiler.html", "Boiler"));
    const pages = fetch;
    vi.stubGlobal("fetch", async (input: RequestInfo | URL) => {
      if (String(input).includes("/shared/page?")) throw new TypeError("Load failed");
      return pages(input);
    });
    const kept = vi.fn(async (path: string) => ({ html: page(path.endsWith("Boiler.html") ? "<h1>As it was read</h1>" : `<h1>Plan</h1>${link(`${HERE}c`, "Elsewhere")}${link("a.pdf", "Quote")}${link("Boiler.html", "Boiler")}`), kind: "uncloud" as const, editable: false, etag: '"1"' }));
    render(<PageView path=".shared/a/Plan.html" host={{ ...ownNotes, kept }} download={null} />);
    for (const name of ["Elsewhere", "Quote"]) {
      await click(await screen.findByRole("link", { name }));
      expect(await screen.findByText("Uncloud can’t be reached.")).toBeInTheDocument();
    }
    expect(opened).toEqual([]);
    await click(screen.getByRole("link", { name: "Boiler" }));
    expect(await screen.findByRole("heading", { name: "As it was read" })).toBeInTheDocument();
    expect(kept).toHaveBeenLastCalledWith(".shared/a/Boiler.html");
  });

  it("ignores link responses superseded by another click or by leaving the page", async () => {
    let slow!: (response: Response) => void;
    let afterLeaving!: (response: Response) => void;
    leads = {
      [`${HERE}a`]: new Promise<Response>((resolve) => { slow = resolve; }),
      [`${HERE}b`]: { place: "page", path: "Second.html" },
      [`${HERE}c`]: new Promise<Response>((resolve) => { afterLeaving = resolve; }),
    };
    host(link(`${HERE}a`, "First") + link(`${HERE}b`, "Second") + link(`${HERE}c`, "External"));
    const { unmount } = render(<SharedPage token="T" />);
    await click(await screen.findByRole("link", { name: "First" }));
    await click(screen.getByRole("link", { name: "Second" }));
    expect(await screen.findByRole("heading", { name: "It’s Second.html" })).toBeInTheDocument();
    await act(async () => slow(json({ place: "page", path: "First.html" })));
    expect(screen.getByRole("heading", { name: "It’s Second.html" })).toBeInTheDocument();
    await click(screen.getByRole("button", { name: "Back" }));
    await click(await screen.findByRole("link", { name: "External" }));
    unmount();
    await act(async () => afterLeaving(json({ place: "web", path: "" })));
    expect(opened).toEqual([]);
  });

  it("opens a folder that goes with a note that's shared by link, and the note without one", async () => {
    leads = { "https://uncloud.test/#House": { place: "folder", path: "House" } };
    host(link("https://uncloud.test/#House", "House"));
    const { unmount } = render(<SharedPage token="T" />);
    await click(await screen.findByRole("link", { name: "House" }));
    expect(opened).toEqual(["/s/T#House"]);
    unmount();

    const pages = fetch;
    const listed: string[] = [];
    vi.stubGlobal("fetch", async (input: RequestInfo | URL) => {
      const url = new URL(String(input), "http://localhost");
      if (url.pathname !== "/api/shared/T/files") return url.pathname.endsWith("/size") ? json({ bytes: 1, files: 1 }) : pages(input);
      const path = url.searchParams.get("path")!;
      listed.push(path);
      const inside = path === "House" ? { name: "Roof", isDirectory: true } : { name: "Quote.pdf", isDirectory: false };
      return json({ path, entries: [{ ...inside, path: `${path}/${inside.name}`, size: null, modifiedAt: "2026-12-19T00:00:00Z", preview: null }], skippedCount: 0 });
    });
    window.location.hash = "House";
    render(<SharedPage token="T" />);
    expect(await screen.findByRole("heading", { level: 1, name: "House" })).toBeInTheDocument();
    await click(await screen.findByRole("button", { name: "Open Roof" }));
    expect(await screen.findByText("Quote.pdf")).toBeInTheDocument();
    expect(listed).toEqual(["House", "House/Roof"]);
    // Up again only as far as that folder.
    await click(within(screen.getByRole("navigation", { name: "Folder path" })).getByRole("button", { name: "House" }));
    expect(listed.at(-1)).toBe("House");
    await act(async () => {
      window.location.hash = "";
      window.dispatchEvent(new HashChangeEvent("hashchange"));
    });
    expect(await screen.findByRole("heading", { name: "Plan" })).toBeInTheDocument();
  });

  it("is only asked about when it reads like one of ours", () => {
    for (const ours of [`${HERE}Notes%2Fa.html`, "http://localhost:5210/#House", "https://uncloud.test/?file#a.pdf", "https://uncloud.test/api/files/download?path=a.zip"])
      expect(looksLikeOurs(ours)).toBe(true);
    for (const not of ["https://example.com/", "https://example.com/page#part", "https://example.com/?q=1#a", "https://uncloud.test/s/abc", "mailto:a@example.com", "Notes/a.html"])
      expect(looksLikeOurs(not)).toBe(false);
  });
});

describe("sharing a note that links to others", () => {
  const plan: Shareable = { kind: "note", path: "Notes/Plan.html", name: "Plan", peopleSupported: true };
  let access: Record<string, ShareAccess | null>;
  let has: Record<string, string[]>;
  let links: ShareLink[];
  let sent: { method: string; path: string; body: unknown }[];
  let refuses: string | null;
  let truncated: boolean;
  let withLink: string[];

  const item = (path: string) => ({ path, name: path.split("/").at(-1)!, isDirectory: false, here: true });
  const linked = () => [{ path: SO_FAR, name: "Marketing So Far" }, { path: TRACKER, name: "Tracker" }].map((one) => ({ ...one, isDirectory: false, people: has[one.path], withLink: withLink.includes(one.path) }));

  beforeEach(() => {
    access = { p: "comment", t: null, a: "view" };
    has = { [SO_FAR]: ["a"], [TRACKER]: ["a"] };
    links = [];
    sent = [];
    refuses = null;
    truncated = false;
    withLink = [];
    const everybody = () => ({ people: [["p", "Priya"], ["t", "Theo"], ["a", "Ana"]].map(([id, name]) => ({ id, name, access: access[id], notebook: null, folder: null, mixed: false })) });
    vi.stubGlobal("fetch", async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = new URL(String(input), "http://localhost");
      const path = url.pathname.replace("/api", "");
      const method = init?.method ?? "GET";
      const body = init?.body ? (JSON.parse(String(init.body)) as Record<string, never>) : null;
      if (method === "PUT" || method === "PATCH") sent.push({ method, path, body });
      if (path === "/files/linked") return json({ linked: linked(), truncated });
      if (path === "/shares") return json({ reachable: true, links });
      if (method === "PATCH") {
        links = links.map((one) => ({ ...one, linked: (body!.linked as string[]).map(item) }));
        return json(links[0]);
      }
      if (method === "PUT" && path === "/files/people") {
        if (refuses === body!.person) return json({ detail: "That person isn’t here any more." }, 404);
        for (const one of body!.paths as string[]) has[one] = [...has[one], body!.person];
      }
      if (method === "PUT" && path === "/notes/people") access[body!.person] = body!.access;
      return json(everybody());
    });
  });

  const show = (what: Shareable = plan) => act(async () => void render(<ShareWith what={what} isAdmin onClose={() => {}} onChanged={() => {}} onShowLinks={() => {}} />));

  it("reports a partial linked list and offers an unapproved companion only to people", async () => {
    truncated = true;
    withLink = [SO_FAR];
    links = [{ id: "1", url: "https://uncloud.test/s/T", access: "view", createdAt: "2026-12-19T00:00:00Z", items: [item("Notes/Plan.html")], linked: [] }];
    await show();
    expect(await screen.findByText(/Only the first 500 linked items are shown/)).toBeInTheDocument();
    expect(screen.getByText("Links to “Marketing So Far” and “Tracker”, which Priya can’t open.")).toBeInTheDocument();
    expect(screen.getByText("This link doesn’t open “Tracker”, which the note links to.")).toBeInTheDocument();
  });

  it("offers to share those with whoever has it and can't open them, to do as much with", async () => {
    await show();
    // Ana has them already, and Theo hasn't the note.
    const offer = screen.getByText("Links to “Marketing So Far” and “Tracker”, which Priya can’t open.");
    await act(async () => void fireEvent.change(screen.getByRole("combobox", { name: "What Theo can do" }), { target: { value: "edit" } }));
    expect(offer).toHaveTextContent("which Priya and Theo can’t open.");
    sent = [];
    await click(screen.getByRole("button", { name: "Share them too" }));
    expect(sent).toEqual([
      { method: "PUT", path: "/files/people", body: { paths: [SO_FAR, TRACKER], person: "p", access: "comment", fromNotes: true } },
      { method: "PUT", path: "/files/people", body: { paths: [SO_FAR, TRACKER], person: "t", access: "edit", fromNotes: true } },
    ]);
    expect(screen.queryByText(/can’t open/)).not.toBeInTheDocument();
  });

  it("asks only for what's missing, and goes on offering what couldn't be shared", async () => {
    has[SO_FAR] = ["a", "p"];
    refuses = "p";
    await show();
    expect(screen.getByText("Links to “Tracker”, which Priya can’t open.")).toBeInTheDocument();
    await click(screen.getByRole("button", { name: "Share it too" }));
    expect(screen.getByRole("alert")).toHaveTextContent("That person isn’t here any more.");
    refuses = null;
    await click(screen.getByRole("button", { name: "Share it too" }));
    expect(sent.at(-1)!.body).toMatchObject({ paths: [TRACKER], person: "p" });
    expect(screen.queryByRole("button", { name: "Share it too" })).not.toBeInTheDocument();
  });

  it("has a link to it open them too, and stops that", async () => {
    access.p = null;
    links = [{ id: "1", url: "https://uncloud.test/s/T", access: "view", createdAt: "2026-12-19T00:00:00Z", items: [item("Notes/Plan.html")], linked: [] }];
    await show();
    expect(screen.queryByText(/which Priya/)).not.toBeInTheDocument();
    expect(screen.getByText("This link doesn’t open “Marketing So Far” and “Tracker”, which the note links to.")).toBeInTheDocument();
    await click(screen.getByRole("button", { name: "Include them" }));
    expect(sent).toEqual([{ method: "PATCH", path: "/shares/1", body: { linked: [SO_FAR, TRACKER] } }]);
    expect(screen.getByText("This link also opens “Marketing So Far” and “Tracker”.")).toBeInTheDocument();
    expect(screen.queryByText(/doesn’t open/)).not.toBeInTheDocument();
    await click(screen.getByRole("button", { name: "Stop" }));
    expect(sent.at(-1)!.body).toEqual({ linked: [] });
    expect(screen.getByRole("button", { name: "Include them" })).toBeInTheDocument();
  });

  it("offers it of a page in My files, and of nothing that isn't one page", async () => {
    const page = (path: string) => ({ path, name: path.split("/").at(-1)! });
    await show({ kind: "files", entries: [page("Notes/Plan.html")] });
    await click(screen.getByRole("button", { name: "Share them too" }));
    expect(sent.at(-1)!.body).toEqual({ paths: [SO_FAR, TRACKER], person: "p", access: "comment" });
    document.body.innerHTML = "";
    has = { [SO_FAR]: [], [TRACKER]: [] };
    for (const entries of [[page("Notes")], [page("Notes/Plan.html"), page("Notes/Tea.html")], [page("a.pdf")]]) {
      await show({ kind: "files", entries });
      expect(screen.queryByText(/Links to/)).not.toBeInTheDocument();
    }
  });
});

describe("the address of a file", () => {
  const entry = (path: string) => ({ name: path.split("/").at(-1)!, path, isDirectory: false, size: 4, modifiedAt: "2026-12-19T00:00:00Z", preview: "image", owner: { id: "s", name: "Sam" }, access: "view", isNew: false, leaves: path.split("/").length === 3 });

  for (const [what, path, lists] of [["one that's shared by itself", ".shared/d/Boat.jpg", "/files/shared"], ["one in a folder that's shared", ".shared/d/Maine/Boat.jpg", "/files?path=.shared%2Fd%2FMaine"]])
    it(`opens ${what} where it is`, async () => {
      const asked: string[] = [];
      vi.stubGlobal("fetch", async (input: RequestInfo | URL) => {
        const url = String(input).replace(/^.*\/api/, "");
        asked.push(url);
        if (url.startsWith("/session")) return json({ user: { id: "me", username: "ana", displayName: "Ana", isAdmin: false }, needsSetup: false, vault: false });
        if (url.startsWith("/library")) return json({ rootPath: "/Users/ana/Uncloud", defaultPath: null, needsHostRoot: false });
        if (url.startsWith("/uploads")) return json([]);
        if (url === lists) return json({ path: "", entries: [entry(path)], skippedCount: 0, owner: { id: "s", name: "Sam" }, access: "view" });
        return json({ path: "", entries: [], skippedCount: 0, links: [], notes: 0, lists: 0, files: 0, people: [], comments: [], unseen: 0 });
      });
      window.history.replaceState(null, "", `/?file#${encodeURIComponent(path)}`);
      await act(async () => void render(<App />));
      await waitFor(() => expect(asked).toContain(lists));
      const viewer = await screen.findByRole("dialog", { name: "Boat.jpg" });
      expect(within(viewer).getByRole("img", { name: "Boat.jpg" })).toBeInTheDocument();
      // Off the address, so that reloading later doesn't open it again.
      expect(window.location.search).toBe("");
    });

  for (const [what, address, lists, title] of [
    ["a file in a folder", "/?file#Trips%2FMaine%2FBoat.jpg", "/files?path=Trips%2FMaine", "Boat.jpg"],
    ["one that's shared by itself", "/?file#.shared%2Fd%2FBoat.jpg", "/files/shared", "Boat.jpg"],
    ["a note", "/?note#Notes%2FPacking.html", null, null],
  ] as [string, string, string | null, string | null][])
    it(`still leads to ${what} once they've signed in`, async () => {
      const asked: string[] = [];
      const me = { id: "me", username: "ana", displayName: "Ana", isAdmin: false };
      vi.stubGlobal("fetch", async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input).replace(/^.*\/api/, "");
        asked.push(url);
        if (url === "/session") return json(init?.method === "POST" ? { user: me } : { user: null, setupNeeded: false, hostConfigured: true });
        if (url.startsWith("/library")) return json({ rootPath: "/Users/ana/Uncloud", defaultPath: null, needsHostRoot: false });
        if (url.startsWith("/uploads")) return json([]);
        const path = decodeURIComponent(address.split("#")[1]);
        if (url === lists) return json({ path: "", entries: [entry(path)], skippedCount: 0, owner: { id: "s", name: "Sam" }, access: "view" });
        return json({ path: "", entries: [], skippedCount: 0, links: [], notes: [], notebooks: [], lists: 0, files: 0, people: [], comments: [], unseen: 0 });
      });
      window.history.replaceState(null, "", address);
      render(<App />);
      fireEvent.change(await screen.findByLabelText("Username"), { target: { value: "ana" } });
      fireEvent.change(screen.getByLabelText("Password"), { target: { value: "correct horse battery" } });
      fireEvent.click(screen.getByRole("button", { name: /Sign in/ }));
      if (title) expect(await screen.findByRole("dialog", { name: title })).toBeInTheDocument();
      else await waitFor(() => expect(within(screen.getByRole("navigation")).getByRole("button", { name: "Notes" })).toHaveAttribute("aria-current", "page"));
    });
});
