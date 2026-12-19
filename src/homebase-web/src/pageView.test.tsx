import { afterEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { SignedOutError, StalePageError } from "./api";
import type { PageData } from "./api";
import type { SavedPage } from "./api";
import { Viewer } from "./Preview";
import SharedPage from "./SharedPage";
import { abandonAll } from "./pages/sitting";
import type { PageHost } from "./pages/PageView";

/**
 * Opening a page in the viewer, and changing it there. What matters is that a page reads as a page,
 * its pictures come from beside it and links to other pages open in turn; that one made here is
 * changed as it's typed in, and one from Evernote or Notion only once somebody says so; that nothing
 * typed is lost by stepping to another file, by closing, or when the page changed elsewhere meanwhile;
 * and that a shared page can be changed only through a link that lets people. How a page is saved is
 * tested on its own (sitting.test.tsx).
 */

const entry = (path: string, preview: string | null) => ({
  name: path.split("/").at(-1)!,
  path,
  isDirectory: false,
  size: 2048,
  modifiedAt: "2026-01-01T00:00:00Z",
  preview: preview as "page" | "text" | null,
});

const NOTE =
  '<html><head><meta name="generator" content="Uncloud, from an Evernote export"></head><body><article class="page">' +
  '<h1>Soup</h1><div><input type="checkbox" disabled> Buy leeks</div>' +
  '<div><a href="Bread.html">Bread</a> <img src="Soup%20files/leeks.png" alt="Leeks"></div></article></body></html>';
/** The same kind of thing, once it's been saved here. */
const LIST =
  '<html><head><meta name="generator" content="Uncloud"></head><body>\n<article class="page">\n<h1>Soup</h1><ul>' +
  '<li class="task" data-day="2020-01-06"><input type="checkbox" disabled> <p>Buy leeks</p></li>' +
  '<li class="task" data-day="2020-01-06" data-done="2020-01-05T09:00:00Z"><input type="checkbox" disabled checked> <p>Buy bread</p></li>' +
  "</ul>\n</article>\n</body></html>";
const BREAD = '<html><body><h1>Bread</h1><p>Flour</p></body></html>';

function pages(overrides: Partial<PageHost> = {}): PageHost & { load: ReturnType<typeof vi.fn> } {
  return {
    id: "test",
    load: vi.fn(
      async (path: string): Promise<PageData> => ({
        html: path.endsWith("Bread.html") ? BREAD : NOTE,
        kind: "evernote",
        editable: true,
        etag: '"one"',
      }),
    ),
    picture: (_page, _src, resolved) => `/api/files/file?${new URLSearchParams({ path: resolved })}`,
    file: () => null,
    save: vi.fn(async () => ({ etag: '"two"', merged: false })),
    saveCopy: vi.fn(async () => "Recipes/Soup copy.html"),
    ...overrides,
  } as PageHost & { load: ReturnType<typeof vi.fn> };
}

function open(host: PageHost, onIndex = vi.fn()) {
  render(
    <Viewer
      files={[entry("Recipes/Soup.html", "page"), entry("Recipes/notes.txt", "text")]}
      index={0}
      onIndex={onIndex}
      src={(file) => `/api/files/file?path=${file.path}`}
      download={(file) => `/api/files/download?path=${file.path}`}
      pages={host}
    />,
  );
  return onIndex;
}

async function click(element: HTMLElement) {
  await act(async () => {
    element.click();
  });
}

/** A page made here, which is always being changed. */
const made = (overrides: Partial<PageHost> = {}) =>
  pages({ load: vi.fn(async () => ({ html: LIST, kind: "uncloud" as const, editable: true, etag: '"one"' })), ...overrides });

afterEach(() => {
  abandonAll();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

describe("a page in the viewer", () => {
  it("reads as a page, with its pictures from beside it, and opens the pages it links to", async () => {
    const host = pages();
    open(host);
    const viewer = screen.getByRole("dialog");
    expect(await within(viewer).findByRole("heading", { name: "Soup" })).toBeInTheDocument();
    expect(within(viewer).getByRole("img", { name: "Leeks" })).toHaveAttribute(
      "src",
      "/api/files/file?path=Recipes%2FSoup+files%2Fleeks.png",
    );
    expect(within(viewer).getByRole("checkbox", { name: "Done" })).toBeDisabled();
    expect(viewer.querySelector('[aria-label="Page"]')).toHaveAttribute("contenteditable", "false");

    await click(within(viewer).getByRole("link", { name: "Bread" }));
    expect(host.load).toHaveBeenLastCalledWith("Recipes/Bread.html");
    expect(await within(viewer).findByRole("heading", { name: "Bread" })).toBeInTheDocument();
    await click(within(viewer).getByRole("button", { name: "Back" }));
    expect(await within(viewer).findByRole("heading", { name: "Soup" })).toBeInTheDocument();
  });

  it("is changed only once somebody says so when it's from Evernote, and says what that loses", async () => {
    const host = pages();
    open(host);
    const viewer = screen.getByRole("dialog");
    await click(await within(viewer).findByRole("button", { name: "Edit" }));
    expect(within(viewer).getByText(/Your first change switches this page to Uncloud’s simpler layout/)).toBeInTheDocument();
    expect(host.save).not.toHaveBeenCalled();

    await click(within(viewer).getByRole("checkbox", { name: "Done" }));
    await vi.waitFor(() => expect(host.save).toHaveBeenCalledTimes(1), { timeout: 3000 });
    expect(host.save).toHaveBeenCalledWith(
      "Recipes/Soup.html",
      expect.stringMatching(
        /^<h1>Soup<\/h1><ul><li data-checked="true" data-done="[-\dT:]+Z"><p>Buy leeks<\/p><\/li><\/ul><p><a href="Bread.html">Bread<\/a> <img src="Soup%20files\/leeks.png" alt="Leeks"\/><\/p>$/,
      ),
      '"one"',
      expect.objectContaining({ number: 1 }),
    );
    // A page like any other made here, from then on.
    await vi.waitFor(() => expect(within(viewer).queryByText(/simpler layout/)).toBeNull());
    expect(within(viewer).queryByRole("button", { name: "Edit" })).toBeNull();
  });

  it("is always being changed when it was made here, with no Edit, Save or Cancel", async () => {
    open(made());
    const viewer = screen.getByRole("dialog");
    await within(viewer).findByRole("toolbar", { name: "Formatting" });
    expect(viewer.querySelector('[aria-label="Page"]')).toHaveAttribute("contenteditable", "true");
    for (const name of ["Edit", "Save", "Cancel"]) expect(within(viewer).queryByRole("button", { name })).toBeNull();
  });

  it.each([false, true])("leaves what's been changed about a line elsewhere while its days were open (day picked: %s)", async (picked) => {
    const at = (time: string) => LIST.replace('data-day="2020-01-06">', `data-day="2020-01-06" data-time="${time}">`);
    const load = vi.fn(async () => ({ html: at("09:00"), kind: "uncloud" as const, editable: true, etag: '"one"' }));
    const host = made({ days: () => true, load });
    open(host);
    const viewer = screen.getByRole("dialog");
    await click(await within(viewer).findByRole("button", { name: "Change the day, Jan 6, 2020, 9 AM: Buy leeks" }));
    load.mockResolvedValue({ html: at("10:00"), kind: "uncloud", editable: true, etag: '"two"' });
    fireEvent.focus(window);
    await within(viewer).findByRole("button", { name: "Change the day, Jan 6, 2020, 10 AM: Buy leeks" }, { timeout: 3000 });

    if (picked) await click(within(viewer).getByRole("button", { name: "Tomorrow" }));
    fireEvent.pointerDown(document.body);
    expect(within(viewer).queryByRole("dialog", { name: "Day" })).toBeNull();
    const now = picked ? "Change the day, Tomorrow, 10 AM: Buy leeks" : "Change the day, Jan 6, 2020, 10 AM: Buy leeks";
    expect(within(viewer).getByRole("button", { name: now })).toBeInTheDocument();
  });

  it("leaves a line as it was when a time that's half typed is thought better of", async () => {
    open(made({ days: () => true }));
    const viewer = screen.getByRole("dialog");
    const leeks = await within(viewer).findByRole("button", { name: "Change the day, Jan 6, 2020: Buy leeks" });
    act(() => leeks.focus());
    await click(leeks);
    const time = within(viewer).getByRole("textbox", { name: "Time" });
    act(() => time.focus());
    fireEvent.change(time, { target: { value: "3p" } });
    fireEvent.keyDown(time, { key: "Escape" });
    expect(within(viewer).queryByRole("dialog", { name: "Day" })).toBeNull();
    // Nor is it kept for the next to be opened.
    await click(within(viewer).getByRole("button", { name: "Change the day, Jan 6, 2020: Buy leeks" }));
    expect(within(viewer).getByRole("dialog", { name: "Day" })).toBeInTheDocument();
    expect(within(viewer).getByRole("textbox", { name: "Time" })).toHaveValue("");
  });

  it("shows each line's day, late ones as late until they're done, and changes it", async () => {
    const host = made({ days: () => true });
    open(host);
    const viewer = screen.getByRole("dialog");
    const late = await within(viewer).findByRole("button", { name: "Change the day, Jan 6, 2020: Buy leeks" });
    expect(late).toHaveClass("overdue");
    expect(within(viewer).getByRole("button", { name: "Change the day, Jan 6, 2020: Buy bread" })).not.toHaveClass("overdue");

    await click(late);
    const days = within(viewer).getByRole("dialog", { name: "Day" });
    await click(within(days).getByRole("button", { name: "Tomorrow" }));
    fireEvent.change(within(days).getByRole("combobox", { name: "Repeat" }), { target: { value: "day" } });
    fireEvent.change(within(days).getByRole("textbox", { name: "Time" }), { target: { value: "3p" } });
    // Its own button shuts it, with everything that's been chosen, and a time that's still being typed: pressing it
    // leaves the cursor where it was.
    await click(late);
    expect(within(viewer).queryByRole("dialog", { name: "Day" })).toBeNull();
    const now = within(viewer).getByRole("button", { name: "Change the day, Tomorrow, 3 PM, every day: Buy leeks" });
    expect(now).not.toHaveClass("overdue");
    expect(now).toHaveTextContent("Tomorrow, 3 PM");

    await click(now);
    await click(within(viewer).getByRole("button", { name: "No day" }));
    expect(within(viewer).getByRole("button", { name: "Add a day: Buy leeks" })).toBeInTheDocument();
    await vi.waitFor(
      () =>
        expect(host.save).toHaveBeenLastCalledWith(
          "Recipes/Soup.html",
          '<h1>Soup</h1><ul><li data-checked="false"><p>Buy leeks</p></li>' +
            '<li data-checked="true" data-day="2020-01-06" data-done="2020-01-05T09:00:00Z"><p>Buy bread</p></li></ul>',
          '"one"',
          expect.anything(),
        ),
      { timeout: 3000 },
    );
  });

  it("shows days it can't change in a page that's only read", async () => {
    open(pages({ load: vi.fn(async () => ({ html: LIST, kind: "uncloud" as const, editable: false, etag: '"one"' })), days: () => true }));
    const viewer = screen.getByRole("dialog");
    await within(viewer).findByRole("heading", { name: "Soup" });
    expect(within(viewer).getAllByText("Jan 6, 2020")).toHaveLength(2);
    expect(within(viewer).queryByRole("button", { name: /the day/ })).toBeNull();
    expect(within(viewer).queryByRole("button", { name: /Add a day/ })).toBeNull();
  });

  it("can go on being changed while it's saving, and that's saved next", async () => {
    let finish: (saved: SavedPage) => void = () => {};
    const host = made({ save: vi.fn(() => new Promise<SavedPage>((resolve) => (finish = resolve))) });
    open(host);
    const viewer = screen.getByRole("dialog");
    const [leeks, bread] = await within(viewer).findAllByRole("checkbox", { name: "Done" });
    await click(leeks);
    await vi.waitFor(() => expect(host.save).toHaveBeenCalledTimes(1), { timeout: 3000 });
    await click(bread);
    expect(bread).not.toBeChecked();
    await act(async () => finish({ etag: '"two"', merged: false }));
    await vi.waitFor(() => expect(host.save).toHaveBeenCalledTimes(2), { timeout: 3000 });
    expect(host.save).toHaveBeenLastCalledWith(
      "Recipes/Soup.html",
      expect.stringContaining('<li data-checked="false" data-day="2020-01-06"><p>Buy bread</p></li>'),
      '"two"',
      expect.objectContaining({ number: 2 }),
    );
    await act(async () => finish({ etag: '"three"', merged: false }));
  });

  const stale = () => vi.fn(async () => Promise.reject(new StalePageError("This page changed since you opened it.")));
  /** Ticks something in a page that's since been changed elsewhere, and waits to be told. */
  async function conflicted(host: PageHost & { load: ReturnType<typeof vi.fn> }) {
    const onIndex = open(host);
    const viewer = screen.getByRole("dialog");
    const [box] = await within(viewer).findAllByRole("checkbox", { name: "Done" });
    host.load.mockResolvedValue({ html: LIST.replace("Buy leeks", "Buy onions"), kind: "uncloud", editable: true, etag: '"theirs"' });
    await click(box);
    return { viewer, onIndex, warning: await within(viewer).findByRole("alert") };
  }

  it("keeps what was changed when the page changed elsewhere meanwhile", async () => {
    const host = made({ save: stale() });
    const { viewer, warning } = await conflicted(host);
    expect(warning).toHaveTextContent("This page changed on another computer or in another window");
    expect(within(viewer).getAllByRole("checkbox", { name: "Done" })[0]).toBeChecked();
    await click(within(warning).getByRole("button", { name: "Save mine as a copy" }));
    expect(host.saveCopy).toHaveBeenCalledWith("Recipes/Soup.html", expect.stringContaining("<p>Buy leeks</p>"), expect.any(String));
    expect(await within(viewer).findByText(/saved as “Soup copy.html”, beside this one/)).toBeInTheDocument();
    expect(within(viewer).getByText("Buy onions")).toBeInTheDocument();
  });

  it("says a copy the link doesn't hold is kept for whoever shared the page", async () => {
    const host = made({ save: stale(), saveCopy: vi.fn(async () => ({ name: "Soup copy.html", inLink: false })), shared: () => true });
    const { viewer, warning } = await conflicted(host);
    await click(within(warning).getByRole("button", { name: "Save mine as a copy" }));
    expect(await within(viewer).findByText(/saved as “Soup copy.html”, for whoever shared it/)).toBeInTheDocument();
  });

  it("can't be changed while a copy is saving, so nothing changed meanwhile is lost", async () => {
    let finish: (path: string) => void = () => {};
    const host = made({ save: stale(), saveCopy: vi.fn(() => new Promise<string>((resolve) => (finish = resolve))) });
    const { viewer, warning } = await conflicted(host);
    await click(within(warning).getByRole("button", { name: "Save mine as a copy" }));
    for (const tool of ["Bold", "Heading", "Undo"]) expect(within(viewer).getByRole("button", { name: tool })).toBeDisabled();
    // A key the page would take for Undo does nothing to it either.
    fireEvent.keyDown(viewer.querySelector('[aria-label="Page"]')!, { key: "z", metaKey: true, ctrlKey: true });
    expect(within(viewer).getAllByRole("checkbox", { name: "Done" })[0]).toBeChecked();
    await act(async () => finish("Recipes/Soup copy.html"));
    expect(await within(viewer).findByText(/saved as “Soup copy.html”/)).toBeInTheDocument();
  });

  it("is left without asking while it can be saved, and asks when it can't", async () => {
    const host = made();
    const onIndex = open(host);
    const viewer = screen.getByRole("dialog");
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    await click((await within(viewer).findAllByRole("checkbox", { name: "Done" }))[0]);
    await click(within(viewer).getByRole("button", { name: "Next" }));
    expect(confirm).not.toHaveBeenCalled();
    expect(onIndex).toHaveBeenCalledWith(1);
  });

  it("asks before closing or stepping away from changes that can't be saved as things are", async () => {
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    const { viewer, onIndex } = await conflicted(made({ save: stale() }));
    await click(within(viewer).getByRole("button", { name: "Close" }));
    await click(within(viewer).getByRole("button", { name: "Next" }));
    const escape = new Event("cancel", { cancelable: true });
    viewer.dispatchEvent(escape);
    expect(escape.defaultPrevented).toBe(true);
    expect(onIndex).not.toHaveBeenCalled();
    expect(confirm).toHaveBeenCalledTimes(3);

    confirm.mockReturnValue(true);
    await click(within(viewer).getByRole("button", { name: "Close" }));
    expect(onIndex).toHaveBeenCalledWith(null);
  });

  it("names and downloads the page on the screen once a link has led to another", async () => {
    open(pages());
    const viewer = screen.getByRole("dialog");
    await click(await within(viewer).findByRole("link", { name: "Bread" }));
    await within(viewer).findByRole("heading", { name: "Bread" });
    expect(within(viewer).getByText("Bread.html", { selector: "strong" })).toBeInTheDocument();
    expect(within(viewer).getByRole("link", { name: "Download Bread.html" })).toHaveAttribute(
      "href",
      "/api/files/download?path=Recipes/Bread.html",
    );
    await click(within(viewer).getByRole("button", { name: "Back" }));
    await within(viewer).findByRole("heading", { name: "Soup" });
    expect(within(viewer).getByRole("link", { name: "Download Soup.html" })).toBeInTheDocument();
  });

  it("keeps the changes on the screen when the session has ended, and offers to sign in again", async () => {
    const signedOut = vi.fn();
    open(made({ save: vi.fn(async () => Promise.reject(new SignedOutError("Sign in."))), signedOut }));
    const viewer = screen.getByRole("dialog");
    await click((await within(viewer).findAllByRole("checkbox", { name: "Done" }))[0]);

    const warning = await within(viewer).findByRole("alert");
    expect(warning).toHaveTextContent("You’ve been signed out, so your latest changes aren’t saved.");
    expect(within(viewer).getAllByRole("checkbox", { name: "Done" })[0]).toBeChecked();
    expect(signedOut).not.toHaveBeenCalled();
    await click(within(warning).getByRole("button", { name: "Sign in again" }));
    expect(signedOut).toHaveBeenCalled();
  });

  it("goes back to signing in when a page can't be opened because the session has ended", async () => {
    const signedOut = vi.fn();
    open(pages({ load: vi.fn(async () => Promise.reject(new SignedOutError("Sign in."))), signedOut }));
    await vi.waitFor(() => expect(signedOut).toHaveBeenCalled());
  });

  it("isn't changeable when it's somebody else's kind of page", async () => {
    open(pages({ load: vi.fn(async () => ({ html: BREAD, kind: "other" as const, editable: false, etag: '"x"' })) }));
    const viewer = screen.getByRole("dialog");
    expect(await within(viewer).findByRole("heading", { name: "Bread" })).toBeInTheDocument();
    expect(within(viewer).queryByRole("button", { name: "Edit" })).toBeNull();
  });
});

describe("a shared page", () => {
  it("can only be looked at, with its pictures by the address the page gives them", async () => {
    vi.stubGlobal("fetch", (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/page?"))
        return Promise.resolve(
          new Response(JSON.stringify({ html: NOTE, kind: "evernote", editable: false }), {
            headers: { "Content-Type": "application/json", ETag: '"one"' },
          }),
        );
      return Promise.resolve(
        new Response(
          JSON.stringify({ sharedBy: "Ethan", access: "view", items: [entry("Soup.html", "page")] }),
          { headers: { "Content-Type": "application/json" } },
        ),
      );
    });
    render(<SharedPage token="abc" />);
    expect(await screen.findByRole("heading", { name: "Soup" })).toBeInTheDocument();
    expect(screen.getByRole("img", { name: "Leeks" })).toHaveAttribute(
      "src",
      "/api/shared/abc/page-file?page=Soup.html&src=Soup%2520files%2Fleeks.png",
    );
    expect(screen.queryByRole("button", { name: "Edit" })).toBeNull();
  });

  it("keeps pending edits to a removed shared page without writing to the surviving page", async () => {
    const original = entry("Groceries.html", "page");
    const other = entry("Copy.html", "page");
    let items = [original, other];
    const saved: string[] = [];
    let refuseSave = () => {};
    const gone = new Promise<Response>((resolve) => {
      refuseSave = () => resolve(Response.json({ detail: "That isn’t in what was shared." }, { status: 404 }));
    });
    vi.stubGlobal("fetch", async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = new URL(String(input), "http://localhost");
      const path = url.searchParams.get("path") ?? "";
      if (init?.method === "PUT") {
        saved.push(path);
        if (path === original.path) return gone;
        return Response.json({ etag: '"updated"', merged: false }, { headers: { ETag: '"updated"' } });
      }
      if (url.pathname.endsWith("/page"))
        return Response.json({ html: LIST, kind: "uncloud", editable: true }, { headers: { ETag: '"same-content"' } });
      if (url.pathname.endsWith("/comments")) return Response.json({ comments: [] });
      if (url.pathname.endsWith("/files")) return Response.json({ entries: items });
      return Response.json({ sharedBy: "Ethan", access: "edit", items });
    });
    render(<SharedPage token="abc" />);
    await click(await screen.findByRole("button", { name: "View Groceries.html" }));
    const viewer = screen.getByRole("dialog");
    await click((await within(viewer).findAllByRole("checkbox", { name: "Done" }))[0]);
    await vi.waitFor(() => expect(saved).toEqual([original.path]), { timeout: 3000 });
    await click(within(viewer).getByRole("button", { name: "Close" }));
    items = [other];
    await act(async () => refuseSave());

    const download = await screen.findByRole("button", { name: "Download draft" });
    const blobs: Blob[] = [];
    vi.stubGlobal("URL", class extends URL {
      static createObjectURL(blob: Blob) {
        blobs.push(blob);
        return "blob:draft";
      }
      static revokeObjectURL() {}
    });
    vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(() => {});
    await click(download);
    expect(await blobs[0].text()).toMatch(/data-checked="true"[^>]*><p>Buy leeks/);
    expect(await blobs[0].text()).toContain("default-src 'none'");
    expect(saved).toEqual([original.path]);
    // It's the only copy there is, so letting go of it is asked about.
    const asking = vi.spyOn(window, "confirm").mockReturnValue(false);
    await click(screen.getByRole("button", { name: "Discard draft" }));
    expect(screen.getByRole("button", { name: "Download draft" })).toBeInTheDocument();
    asking.mockReturnValue(true);
    await click(screen.getByRole("button", { name: "Discard draft" }));
    expect(screen.queryByRole("button", { name: "Download draft" })).toBeNull();
  });

  it("is changed as it's typed through an Editor link, with sittings, and no way to add pictures", async () => {
    const sent: { content: string; sitting: string; number: number }[] = [];
    const answer = (body: unknown, etag?: string) =>
      new Response(JSON.stringify(body), { headers: { "Content-Type": "application/json", ...(etag && { ETag: etag }) } });
    vi.stubGlobal("fetch", async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === "PUT") {
        expect(new Headers(init.headers).get("If-Match")).toBe('"one-edit"');
        sent.push(JSON.parse(String(init.body)));
        return answer({ etag: '"two-edit"', merged: false }, '"two-edit"');
      }
      if (url.includes("/page?")) return answer({ html: LIST, kind: "uncloud", editable: true }, '"one-edit"');
      if (url.includes("/comments")) return answer({ comments: [] });
      return answer({ sharedBy: "Ethan", access: "edit", items: [entry("Groceries.html", "page")] });
    });
    render(<SharedPage token="abc" />);
    const [box] = await screen.findAllByRole("checkbox", { name: "Done" });
    expect(screen.queryByRole("button", { name: "Edit" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Picture" })).toBeNull();
    expect(screen.getByRole("button", { name: /the day.*Buy leeks/ })).toBeInTheDocument();
    await click(box);
    await vi.waitFor(() => expect(sent).toHaveLength(1), { timeout: 3000 });
    expect(sent[0]).toMatchObject({ number: 1, sitting: expect.stringMatching(/^[0-9a-f]{32}$/) });
    expect(sent[0].content).toMatch(/data-checked="true" data-day="2020-01-06" data-done="[^"]+"><p>Buy leeks/);
  });
});
