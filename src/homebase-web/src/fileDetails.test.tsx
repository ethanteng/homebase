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

// jsdom's window is 1024px wide, and jsdom applies media queries, so the stylesheet lays the page out
// as it would a narrow window. Taking out the rules for windows up to 1150px wide, which jsdom can't
// be made wider than, leaves what a wider window gets.
function widen() {
  const rules = sheet.sheet!;
  for (let index = rules.cssRules.length - 1; index >= 0; index--) {
    const rule = rules.cssRules[index];
    const widest = rule instanceof CSSMediaRule && /^\(max-width: (\d+)px\)$/.exec(rule.media.mediaText);
    if (widest && Number(widest[1]) >= window.innerWidth) rules.deleteRule(index);
  }
}

// By its label, not its role: that would have jsdom work out, from the whole stylesheet, whether every
// button in the list can be seen, which takes longer than everything else here.
const detailsButton = (name: string) => screen.getByLabelText(`Details for ${name}`, { selector: "button" });

async function pick(name: string) {
  await act(async () => {
    detailsButton(name).click();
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

    // A narrow window, as jsdom's is, puts the details under the list, and holds them at the foot of
    // the window, over the rows there.
    const narrow = getComputedStyle(details);
    expect(narrow.position).toBe("sticky");
    expect(narrow.top).toBe("auto");
    expect(narrow.bottom).toBe("12px");
    expect(narrow.overflowY).toBe("auto");
    // Short enough that the header and one row still fit above the sheet, in the window that's left
    // once a phone's toolbars are in.
    expect(narrow.maxHeight).toBe(`${window.innerHeight - 160}px`);
    const sheetRule = [...sheet.sheet!.cssRules]
      .filter((rule): rule is CSSMediaRule => rule instanceof CSSMediaRule)
      .filter((rule) => rule.media.mediaText === "(max-width: 1150px)")
      .flatMap((rule) => [...rule.cssRules])
      .find((rule): rule is CSSStyleRule => (rule as CSSStyleRule).selectorText === ".details-panel");
    expect(sheetRule?.style.maxHeight).toBe("calc(100dvh - 160px)");

    // A wide window holds them under the header rather than leaving them at the top of the page, no
    // taller than the window, so the buttons at their foot can still be scrolled to.
    widen();
    const style = getComputedStyle(details);
    expect(style.position).toBe("sticky");
    expect(style.top).toBe("88px");
    expect(style.overflowY).toBe("auto");
    expect(style.maxHeight).toBe(`${window.innerHeight - 108}px`);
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

  it("brings the picked file up above the sheet a narrow window holds over the list", async () => {
    await open();
    const original = window.getComputedStyle.bind(window);
    const scrollBy = vi.spyOn(window, "scrollBy").mockImplementation(() => {});
    const computed = vi.spyOn(window, "getComputedStyle").mockImplementation((element) => {
      const style = original(element);
      if ((element as Element).getAttribute?.("aria-label") === "File details") {
        return new Proxy(style, {
          get(target, prop) {
            if (prop === "position") return "sticky";
            if (prop === "bottom") return "12px";
            const value = Reflect.get(target, prop, target);
            return typeof value === "function" ? value.bind(target) : value;
          },
        });
      }
      return style;
    });
    const previousHeight = window.innerHeight;
    Object.defineProperty(window, "innerHeight", { configurable: true, value: 812 });
    const box = (top: number, height: number) =>
      ({
        top,
        bottom: top + height,
        height,
        left: 0,
        right: 375,
        width: 375,
        x: 0,
        y: top,
        toJSON() {
          return {};
        },
      }) as DOMRect;

    try {
      // jsdom lays nothing out. The sheet is 544px at the foot of an 812px window, and the next
      // file's row is standing where that sheet would cover it.
      const details = await pick("Page 010.md");
      scrollBy.mockClear();
      details.getBoundingClientRect = () => box(291, 544);
      const row = detailsButton("Page 011.md").closest("tr")!;
      row.getBoundingClientRect = () => box(420, 58);

      await pick("Page 011.md");

      // The sheet's top sits at 812 - 12 - 544 = 256, and the row's foot comes up to just above it.
      expect(scrollBy).toHaveBeenCalledWith(0, 478 - (256 - 8));
      expect(within(details).getByRole("heading", { name: "Page 011.md" })).toBeInTheDocument();
    } finally {
      computed.mockRestore();
      scrollBy.mockRestore();
      Object.defineProperty(window, "innerHeight", { configurable: true, value: previousHeight });
    }
  });

  it("scrolls the page until a tall panel beside the list fits in the window", async () => {
    widen();
    await open();
    const scrollBy = vi.spyOn(window, "scrollBy").mockImplementation(() => {});
    const previousHeight = window.innerHeight;
    Object.defineProperty(window, "innerHeight", { configurable: true, value: 900 });
    const box = (top: number, height: number) =>
      ({
        top,
        bottom: top + height,
        height,
        left: 0,
        right: 230,
        width: 230,
        x: 0,
        y: top,
        toJSON() {
          return {};
        },
      }) as DOMRect;
    try {
      // As laid out at the top of the page: 792px of details starting 234px down a 900px window,
      // so the last actions are past the bottom and the panel's own scroll can't reach them.
      const details = await pick("Page 010.md");
      scrollBy.mockClear();
      details.getBoundingClientRect = () => box(234, 792);
      await pick("Page 011.md");
      expect(scrollBy).toHaveBeenCalledWith(0, 126);
    } finally {
      scrollBy.mockRestore();
      Object.defineProperty(window, "innerHeight", { configurable: true, value: previousHeight });
    }
  });
});
