import { readFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, render, screen, within } from "@testing-library/react";
import FileBrowser from "./FileBrowser";

// Read from disk: Vitest hands a stylesheet import over empty, even asked for its text.
const styles = readFileSync(join(__dirname, "styles.css"), "utf8");

/**
 * A file's details beside a folder that runs far longer than the window, such as a Notion export of
 * a hundred-odd pages. Picked near the bottom of the list, its details have to be where the list
 * is, not up at the top of the page where the list began.
 */

const PAGES = Array.from({ length: 120 }, (_, index) => {
  const name = `Page ${String(index + 1).padStart(3, "0")}.md`;
  return {
    name,
    path: `Notion/${name}`,
    isDirectory: false,
    size: 2048,
    modifiedAt: "2026-01-01T00:00:00Z",
    preview: "text",
  };
});

const json = (body: unknown) =>
  new Response(JSON.stringify(body), { headers: { "Content-Type": "application/json" } });

let sheet: HTMLStyleElement;
beforeEach(() => {
  vi.stubGlobal("fetch", (input: RequestInfo | URL) => {
    const path = String(input).replace(/^.*\/api/, "");
    if (path.startsWith("/shares")) return Promise.resolve(json({ reachable: false, links: [] }));
    return Promise.resolve(json({ path: "Notion", entries: PAGES, skippedCount: 0, indexedAt: "" }));
  });
  // The app's own stylesheet, so what the panel is told to do can be read back from it.
  sheet = document.createElement("style");
  sheet.textContent = styles;
  document.head.append(sheet);
});

afterEach(() => {
  vi.unstubAllGlobals();
  sheet.remove();
});

async function open() {
  render(
    <FileBrowser
      rootPath="/Users/ethan/Uncloud"
      path="Notion"
      revision={0}
      navigate={() => {}}
      onAdd={() => {}}
      onChanged={() => {}}
      onDropFiles={async () => {}}
    />,
  );
  await screen.findByText("Page 001.md");
}

async function pick(name: string) {
  await act(async () => {
    screen.getByRole("button", { name: `Details for ${name}` }).click();
  });
  return screen.getByRole("complementary", { name: "File details" });
}

describe("a file's details beside a long list", () => {
  it("stay in sight as the list scrolls, and scroll on their own when taller than the window", async () => {
    await open();
    const details = await pick("Page 110.md");

    expect(within(details).getByRole("heading", { name: "Page 110.md" })).toBeInTheDocument();
    for (const action of ["Preview", "Share…", "Copy to…", "Move to…", "Rename…", "Delete"])
      expect(within(details).getByRole("button", { name: action })).toBeInTheDocument();
    expect(within(details).getByRole("link", { name: "Download file" })).toBeInTheDocument();

    // Held in the window under the header rather than left at the top of the page, and no taller
    // than the window, so the buttons at its foot can still be scrolled to.
    const style = getComputedStyle(details);
    expect(style.position).toBe("sticky");
    expect(style.top).toBe("88px");
    expect(style.overflowY).toBe("auto");
    expect(style.maxHeight).toMatch(/^calc\(100d?vh - 108px\)$/);

    // A narrower window puts the details under the list, and holds them at the foot of the window
    // instead, over the rows there. jsdom applies no media queries, so this reads the rule itself.
    const narrow = [...sheet.sheet!.cssRules]
      .filter((rule): rule is CSSMediaRule => rule instanceof CSSMediaRule)
      .filter((rule) => rule.media.mediaText === "(max-width: 1150px)")
      .flatMap((rule) => [...rule.cssRules])
      .find((rule): rule is CSSStyleRule => (rule as CSSStyleRule).selectorText === ".details-panel");
    expect(narrow?.style.top).toBe("auto");
    expect(narrow?.style.bottom).toBe("12px");
  });

  it("start each file's details from the top, rather than where the last one's were left", async () => {
    await open();
    const details = await pick("Page 090.md");
    // jsdom has no layout, so nothing scrolls; this stands in for having scrolled to the buttons.
    let scrolled = 0;
    Object.defineProperty(details, "scrollTop", {
      configurable: true,
      get: () => scrolled,
      set: (value: number) => {
        scrolled = value;
      },
    });
    details.scrollTop = 320;

    expect(await pick("Page 091.md")).toBe(details);
    expect(within(details).getByRole("heading", { name: "Page 091.md" })).toBeInTheDocument();
    expect(scrolled).toBe(0);
  });
});
