import { afterEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { SignedOutError, StalePageError } from "./api";
import type { PageData } from "./api";
import { Viewer } from "./Preview";
import SharedPage from "./SharedPage";
import type { PageHost } from "./pages/PageView";

/**
 * Opening a page from Evernote or Notion in the viewer, and editing it there. What matters is that
 * a page reads as a page, its pictures come from beside it and links to other pages open in turn;
 * that editing never loses anything — not by stepping to another file, not by closing, not when
 * the page changed elsewhere meanwhile; and that a shared page can only ever be looked at.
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
const BREAD = '<html><body><h1>Bread</h1><p>Flour</p></body></html>';

function pages(overrides: Partial<PageHost> = {}): PageHost & { load: ReturnType<typeof vi.fn> } {
  return {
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
    save: vi.fn(async () => '"two"'),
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

afterEach(() => {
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

  it("saves a change over the version it was opened as, and says what an imported page loses", async () => {
    const host = pages();
    const onIndex = open(host);
    const viewer = screen.getByRole("dialog");
    await click(await within(viewer).findByRole("button", { name: "Edit" }));
    expect(within(viewer).getByText(/Saving switches this page to Uncloud’s simpler layout/)).toBeInTheDocument();
    const save = within(viewer).getByRole("button", { name: "Save" });
    expect(save).toBeDisabled();

    await click(within(viewer).getByRole("checkbox", { name: "Done" }));
    expect(save).toBeEnabled();
    // While there are changes, the arrow keys don't step away from them.
    fireEvent.keyDown(window, { key: "ArrowRight" });
    expect(onIndex).not.toHaveBeenCalled();

    await click(save);
    expect(host.save).toHaveBeenCalledWith(
      "Recipes/Soup.html",
      '<h1>Soup</h1><ul><li data-checked="true"><p>Buy leeks</p></li></ul>' +
        '<p><a href="Bread.html">Bread</a> <img src="Soup%20files/leeks.png" alt="Leeks"/></p>',
      '"one"',
    );
    expect(await within(viewer).findByText("Saved.")).toBeInTheDocument();
    expect(within(viewer).getByRole("button", { name: "Edit" })).toBeInTheDocument();
  });

  it("can't be changed while it's saving, so nothing changed meanwhile is taken for saved", async () => {
    let finish: (etag: string) => void = () => {};
    const host = pages({ save: vi.fn(() => new Promise<string>((resolve) => (finish = resolve))) });
    open(host);
    const viewer = screen.getByRole("dialog");
    await click(await within(viewer).findByRole("button", { name: "Edit" }));
    const box = within(viewer).getByRole("checkbox", { name: "Done" });
    await click(box);
    await click(within(viewer).getByRole("button", { name: "Save" }));

    expect(viewer.querySelector('[aria-label="Page"]')).toHaveAttribute("contenteditable", "false");
    await click(box);
    expect(box).toBeChecked();
    for (const tool of ["Bold", "Checklist", "Undo"]) expect(within(viewer).getByRole("button", { name: tool })).toBeDisabled();
    await act(async () => finish('"two"'));
    expect(await within(viewer).findByText("Saved.")).toBeInTheDocument();
  });

  it("keeps what was typed when the page changed elsewhere meanwhile", async () => {
    const host = pages({ save: vi.fn(async () => Promise.reject(new StalePageError("This page changed since you opened it."))) });
    open(host);
    const viewer = screen.getByRole("dialog");
    await click(await within(viewer).findByRole("button", { name: "Edit" }));
    await click(within(viewer).getByRole("checkbox", { name: "Done" }));
    await click(within(viewer).getByRole("button", { name: "Save" }));

    const warning = await within(viewer).findByRole("alert");
    expect(warning).toHaveTextContent("This page changed since you opened it");
    await click(within(warning).getByRole("button", { name: "Save mine as a copy" }));
    expect(host.saveCopy).toHaveBeenCalledWith("Recipes/Soup.html", expect.stringContaining('data-checked="true"'));
    expect(await within(viewer).findByText(/saved as “Soup copy.html”, beside this page/)).toBeInTheDocument();
  });

  it("says a copy the link doesn't hold is kept for whoever shared the page", async () => {
    const host = pages({
      save: vi.fn(async () => Promise.reject(new StalePageError("This page changed since you opened it."))),
      saveCopy: vi.fn(async () => ({ name: "Soup copy.html", inLink: false })),
      shared: true,
    });
    open(host);
    const viewer = screen.getByRole("dialog");
    await click(await within(viewer).findByRole("button", { name: "Edit" }));
    await click(within(viewer).getByRole("checkbox", { name: "Done" }));
    await click(within(viewer).getByRole("button", { name: "Save" }));
    await click(within(await within(viewer).findByRole("alert")).getByRole("button", { name: "Save mine as a copy" }));
    expect(await within(viewer).findByText(/saved as “Soup copy.html”, for whoever shared this page/)).toBeInTheDocument();
  });

  it("can't be changed while a copy is saving, so nothing changed meanwhile is lost", async () => {
    let finish: (path: string) => void = () => {};
    const host = pages({
      save: vi.fn(async () => Promise.reject(new StalePageError("This page changed since you opened it."))),
      saveCopy: vi.fn(() => new Promise<string>((resolve) => (finish = resolve))),
    });
    open(host);
    const viewer = screen.getByRole("dialog");
    await click(await within(viewer).findByRole("button", { name: "Edit" }));
    await click(within(viewer).getByRole("checkbox", { name: "Done" }));
    await click(within(viewer).getByRole("button", { name: "Save" }));
    await click(within(await within(viewer).findByRole("alert")).getByRole("button", { name: "Save mine as a copy" }));

    for (const tool of ["Bold", "Heading", "Undo"]) expect(within(viewer).getByRole("button", { name: tool })).toBeDisabled();
    // A key the page would take for Undo does nothing to it either.
    fireEvent.keyDown(viewer.querySelector('[aria-label="Page"]')!, { key: "z", metaKey: true, ctrlKey: true });
    expect(within(viewer).getByRole("checkbox", { name: "Done" })).toBeChecked();
    await act(async () => finish("Recipes/Soup copy.html"));
    expect(await within(viewer).findByText(/saved as “Soup copy.html”/)).toBeInTheDocument();
  });

  it("asks before closing or stepping away from changes that aren't saved", async () => {
    const host = pages();
    const onIndex = open(host);
    const viewer = screen.getByRole("dialog");
    await click(await within(viewer).findByRole("button", { name: "Edit" }));
    await click(within(viewer).getByRole("checkbox", { name: "Done" }));

    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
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
    const host = pages({ save: vi.fn(async () => Promise.reject(new SignedOutError("Sign in."))), signedOut });
    open(host);
    const viewer = screen.getByRole("dialog");
    await click(await within(viewer).findByRole("button", { name: "Edit" }));
    await click(within(viewer).getByRole("checkbox", { name: "Done" }));
    await click(within(viewer).getByRole("button", { name: "Save" }));

    const warning = await within(viewer).findByRole("alert");
    expect(warning).toHaveTextContent("You’ve been signed out, so your changes aren’t saved.");
    expect(within(viewer).getByRole("checkbox", { name: "Done" })).toBeChecked();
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
          JSON.stringify({ sharedBy: "Ethan", canDownload: false, items: [entry("Soup.html", "page")] }),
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
});
