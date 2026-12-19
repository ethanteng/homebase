import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { FakeHost } from "./pages/fakeHost";
import { isMarkdown } from "./pages/markdown";
import { PageEditor } from "./pages/PageEditor";
import { toXhtml } from "./pages/serialize";
import { abandonAll, openPage } from "./pages/sitting";
import type { Sitting } from "./pages/sitting";
import { TextSelection } from "prosemirror-state";

/** Markdown pasted into a note (docs/notes.md, The web app): shown as what it means, and only where it is Markdown. */

let server: FakeHost;
let leave: () => void = () => undefined;

beforeEach(() => {
  server = new FakeHost();
  // Where the cursor is on the screen, which jsdom has no idea of.
  Range.prototype.getClientRects = () => [] as unknown as DOMRectList;
  Range.prototype.getBoundingClientRect = () => new DOMRect();
});

afterEach(() => {
  leave();
  abandonAll();
});

/** A note saying this, open with the cursor at the end of it. */
async function open(content: string): Promise<{ sitting: Sitting; page: HTMLElement }> {
  leave();
  cleanup();
  abandonAll();
  server.put("Notes/Trip.html", content);
  const sitting = openPage(server.host(), "Notes/Trip.html");
  leave = sitting.attach();
  await act(() => sitting.open());
  render(<PageEditor sitting={sitting} onOpen={() => undefined} />);
  act(() => sitting.dispatch(sitting.state!.tr.setSelection(TextSelection.atEnd(sitting.state!.doc))));
  return { sitting, page: screen.getByRole("textbox", { name: "Page" }) };
}

function paste(page: HTMLElement, text: string, html = "", plainly = false) {
  if (plainly) fireEvent.keyDown(page, { key: "V", keyCode: 86, shiftKey: true, metaKey: true });
  fireEvent.paste(page, { clipboardData: { files: [], getData: (kind: string) => (kind === "text/html" ? html : kind === "text/plain" ? text : "") } });
}

/** What a note has in it once this is pasted into its empty last line. */
async function pasted(text: string, html = "", plainly = false): Promise<string> {
  const { sitting, page } = await open("<h1>Trip</h1><p></p>");
  paste(page, text, html, plainly);
  return toXhtml(sitting.state!.doc).replace("<h1>Trip</h1>", "");
}

describe("Markdown pasted into a note", () => {
  it("is headings, words and lists", async () => {
    expect(await pasted("## Getting there\n\nTake the **28** tram, *not* the ~~bus~~.\n\n- Tickets\n- Maps\n  - Offline ones\n\n3. Three\n4. Four")).toBe(
      "<h2>Getting there</h2><p>Take the <strong>28</strong> tram, <em>not</em> the <s>bus</s>.</p>" +
        "<ul><li><p>Tickets</p></li><li><p>Maps</p><ul><li><p>Offline ones</p></li></ul></li></ul>" +
        '<ol start="3"><li><p>Three</p></li><li><p>Four</p></li></ol>',
    );
  });

  it("is a checklist where it has boxes", async () => {
    expect(await pasted("- [ ] Renew passport\n- [x] Book flights")).toBe(
      '<ul><li data-checked="false"><p>Renew passport</p></li><li data-checked="true"><p>Book flights</p></li></ul>',
    );
  });

  it("is tables, quotes, code and lines across", async () => {
    expect(await pasted("| Day | Where |\n|---|:--:|\n| Mon | Lisbon |\n\n> Bring cash\n\n```sh\n# not a heading\nls  -l\n```\n\n---\n\nThe end")).toBe(
      "<table><tbody><tr><th><p>Day</p></th><th><p>Where</p></th></tr><tr><td><p>Mon</p></td><td><p>Lisbon</p></td></tr></tbody></table>" +
        "<blockquote><p>Bring cash</p></blockquote><pre><code># not a heading\nls  -l</code></pre><hr/><p>The end</p>",
    );
  });

  it("goes into the line it's pasted in when it's only words", async () => {
    const { sitting, page } = await open("<h1>Trip</h1><p>Take </p>");
    paste(page, "the **28** tram");
    expect(toXhtml(sitting.state!.doc)).toBe("<h1>Trip</h1><p>Take the <strong>28</strong> tram</p>");
  });

  it("names a new note by its title", async () => {
    const { sitting, page } = await open("<h1></h1>");
    paste(page, "# Lisbon\n\n- Tickets\n- Maps");
    expect(toXhtml(sitting.state!.doc)).toBe("<h1>Lisbon</h1><ul><li><p>Tickets</p></li><li><p>Maps</p></li></ul>");
  });

  it("links to the web, and to nowhere else", async () => {
    expect(await pasted("See [the map](https://example.com/a?b=1&c=2), [the plan](plan.md) and [this](javascript:alert(1)) — **now**")).toBe(
      '<p>See <a href="https://example.com/a?b=1&amp;c=2">the map</a>, the plan and this — <strong>now</strong></p>',
    );
  });

  it("links to pictures rather than fetching them", async () => {
    const { sitting, page } = await open("<h1>Trip</h1><p></p>");
    paste(page, "## Map\n\n![Old town](https://example.com/map.png)");
    expect(toXhtml(sitting.state!.doc)).toContain('<p><a href="https://example.com/map.png">Old town</a></p>');
    expect(page.querySelector("img[src]")).toBeNull();
  });

  it("shows markup in it as it's written, and runs none of it", async () => {
    expect(await pasted('## Hi\n\n<img src=x onerror="alert(1)">\n\nOne<br>two <b>three</b><!-- four -->')).toBe(
      "<h2>Hi</h2><p>&lt;img src=x onerror=&quot;alert(1)&quot;&gt;</p><p>One<br/>two &lt;b&gt;three&lt;/b&gt;</p>",
    );
  });

  it("keeps the lines somebody ended, and joins those a file was kept to a width by", async () => {
    expect(await pasted("**Hotel**\n12 Rua Augusta\nLisbon")).toBe("<p><strong>Hotel</strong><br/>12 Rua Augusta<br/>Lisbon</p>");
    const { sitting, page } = await open("<h1>Trip</h1><p></p>");
    paste(page, "## Trams\n\nThe 28 goes past the cathedral and up through the old town, so it’s\nthe one everybody takes, and the one that’s always full by nine in\nthe morning.");
    expect(toXhtml(sitting.state!.doc)).toContain("old town, so it’s the one everybody takes, and the one that’s always full by nine in the morning.</p>");
  });

  it("keeps what's said about a file at the top of it together", async () => {
    expect(await pasted("---\ntitle: Lisbon\ntags: [trip]\n---\n\n## Trams")).toBe("<pre><code>title: Lisbon\ntags: [trip]</code></pre><h2>Trams</h2>");
  });

  it("is read from an app that sends it in its own font too, as code editors do", async () => {
    const html = '<meta charset="utf-8"><div style="font-family: Menlo"><div><span style="color: #800000">## Trams</span></div><br><div>- One</div><div>- Two</div></div>';
    expect(await pasted("## Trams\n\n- One\n- Two", html)).toBe("<h2>Trams</h2><ul><li><p>One</p></li><li><p>Two</p></li></ul>");
  });

  it("leaves what's been formatted already as it is", async () => {
    expect(await pasted("- **One**\n- Two", "<p><b>One</b> and **two**</p>")).toBe("<p><strong>One</strong> and **two**</p>");
  });

  it("is left as it's written when it's pasted without formatting, or into code", async () => {
    expect(await pasted("## Trams\n\n- One", "", true)).toBe("<p>## Trams</p><p>- One</p>");
    const { sitting, page } = await open("<h1>Trip</h1><pre><code>a</code></pre>");
    paste(page, "\n## Trams\n\n- One\n- Two");
    expect(toXhtml(sitting.state!.doc)).toBe("<h1>Trip</h1><pre><code>a\n## Trams\n\n- One\n- Two</code></pre>");
  });

  it("is one thing to undo", async () => {
    const { sitting, page } = await open("<h1>Trip</h1><p></p>");
    paste(page, "## Trams\n\n- One\n- Two");
    fireEvent.click(screen.getByRole("button", { name: "Undo" }));
    expect(toXhtml(sitting.state!.doc)).toBe("<h1>Trip</h1><p></p>");
  });
});

describe("what's taken for Markdown", () => {
  it.each([
    "# Title\n\nWords",
    "# Title\n## Part\n- One",
    "* One\n* Two",
    "1) One\n2) Two",
    "- [ ] One",
    "> Said",
    "Some **bold** words",
    "[here](https://example.com)",
    "a | b\n--|--\n1 | 2",
    "```\nls\n```",
    "## Windows\r\n\r\nlines",
  ])("%j", (text) => expect(isMarkdown(text)).toBe(true));

  it.each([
    "Just words",
    "Two lines\nof words",
    "- just one thing",
    "2026. A good year",
    "5 * 3 * 2 and 2**3**4",
    "#hashtag #another",
    "snake_case_name and __init__",
    "src/**/*.ts and lib/**/x/**",
    "#!/bin/sh\n# Says hello\n\necho hello",
    "# Copyright\n# Somebody\n\nimport os",
    "# What it's for\nPORT=80",
    "/**\n * One\n * Two\n */",
    "const a = { b: 1 };\nif (a) {\n  - 1;\n  - 2;\n}",
    "SELECT * FROM `trips` WHERE `id` = 1",
    "items[0](https)",
    "",
  ])("not %j", (text) => expect(isMarkdown(text)).toBe(false));
});
