import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup, fireEvent, render, screen, waitForElementToBeRemoved, within } from "@testing-library/react";
import App from "./App";

/**
 * The sidebar folded down to its icons, so the page open has the window to itself, and this
 * browser remembering it. Its sections keep their names for whoever can't see the icons.
 *
 * What the server answers is stood in for; what the app does with the answer is not.
 */

const ME = {
  id: "u1",
  username: "ada",
  displayName: "Ada",
  isAdmin: false,
  createdAt: "2026-01-01T00:00:00Z",
  disabledAt: null,
};

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

let mail = false;

function serve(path: string) {
  if (path.startsWith("/session")) return json({ setupNeeded: false, hostConfigured: true, user: ME, mail });
  if (path.startsWith("/library"))
    return json({ rootPath: "/Users/ada/Uncloud", name: "Uncloud", hostRoot: null, canPickFolder: false });
  if (path.startsWith("/storage")) return json({ totalBytes: 1000, freeBytes: 900, usedBytes: 100 });
  if (path.startsWith("/imports/job")) return json({ job: null });
  if (path === "/uploads") return json([]);
  if (path.startsWith("/files")) return json({ path: "", entries: [], parent: null });
  return json({ detail: "Not available here." }, 404);
}

async function open() {
  render(<App />);
  await waitForElementToBeRemoved(() => screen.queryByText(/Opening Uncloud/i), { timeout: 4000 });
  await act(async () => {
    await Promise.resolve();
  });
}

beforeEach(() => {
  window.localStorage.clear();
  vi.stubGlobal("fetch", (input: RequestInfo | URL) =>
    Promise.resolve(serve(String(input).replace(/^.*\/api/, ""))),
  );
});

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
  mail = false;
});

describe("The sidebar", () => {
  it("folds down to its icons and back, and is left as it was the next time", async () => {
    await open();
    const sidebar = screen.getByRole("complementary");
    const collapse = screen.getByRole("button", { name: "Collapse the sidebar" });
    expect(collapse).toHaveAttribute("aria-expanded", "true");
    expect(collapse).toHaveAttribute("aria-controls", sidebar.id);
    expect(sidebar).not.toHaveClass("compact");
    expect(within(sidebar).getByRole("button", { name: "My files" })).not.toHaveAttribute("title");

    fireEvent.click(collapse);
    expect(sidebar).toHaveClass("compact");
    expect(screen.getByRole("button", { name: "Expand the sidebar" })).toHaveAttribute("aria-expanded", "false");
    // Named still, and on a hover.
    expect(within(sidebar).getByRole("button", { name: "My files" })).toHaveAttribute("title", "My files");

    cleanup();
    await open();
    expect(screen.getByRole("complementary")).toHaveClass("compact");

    fireEvent.click(screen.getByRole("button", { name: "Expand the sidebar" }));
    expect(screen.getByRole("complementary")).not.toHaveClass("compact");

    cleanup();
    await open();
    expect(screen.getByRole("complementary")).not.toHaveClass("compact");
  });

  it("puts what's done to files under My files, and keeps Trash at its foot", async () => {
    await open();
    const sidebar = screen.getByRole("complementary");
    const items = within(sidebar).getAllByRole("button");
    const files = within(sidebar).getByRole("button", { name: "My files" });
    expect(items[0]).toBe(within(sidebar).getByRole("button", { name: "Home" }));
    const computers = within(sidebar).getByRole("button", { name: "Computers" });
    expect(items[1]).toBe(files);
    expect(items.slice(2, 6).map((item) => item.textContent)).toEqual(["Favorites", "Shared with me", "Shared links", "Computers"]);
    expect(within(sidebar).getByRole("button", { name: "Shared links" })).toHaveClass("sub");
    expect(computers).toHaveClass("sub");
    expect(files).not.toHaveClass("sub");
    expect(items.at(-1)).toBe(within(sidebar).getByRole("button", { name: "Trash" }));
    expect(items.at(-1)?.closest(".sidebar-end")).not.toBeNull();

    // Open, Computers is the page; My files, which it's under, says so too.
    fireEvent.click(computers);
    expect(computers).toHaveAttribute("aria-current", "page");
    expect(files).toHaveClass("within");
    expect(files).not.toHaveAttribute("aria-current");
  });

  it("has Add files with My files, not over every page", async () => {
    await open();
    fireEvent.click(screen.getByRole("button", { name: "My files" }));
    await screen.findByRole("heading", { name: "My files", level: 1 });
    expect(within(screen.getByRole("banner")).queryByRole("button", { name: "Add files" })).toBeNull();
    expect(
      within(screen.getByRole("main").querySelector(".page-heading") as HTMLElement).getByRole("button", {
        name: "Add files",
      }),
    ).toBeInTheDocument();
  });

  it("has Accounts under Mail, for whoever has mail", async () => {
    mail = true;
    await open();
    const sidebar = screen.getByRole("complementary");
    const names = within(sidebar)
      .getAllByRole("button")
      .map((item) => item.textContent);
    expect(names.indexOf("Accounts")).toBe(names.indexOf("Mail") + 1);
    expect(within(sidebar).getByRole("button", { name: "Accounts" })).toHaveClass("sub");
  });
});
