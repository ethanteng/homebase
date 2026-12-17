import { describe, expect, it } from "vitest";
import { EditorState, TextSelection } from "prosemirror-state";
import type { Transaction } from "prosemirror-state";
import { editing, toggleChecklist } from "./pages/commands";
import { readPage } from "./pages/PageView";
import { toXhtml } from "./pages/serialize";
import { allowedLink, allowedPicture, linkTarget, pictureSource, resolvePath } from "./pages/urls";

/**
 * Reading a page from Evernote or Notion into the page editor. A page is somebody else's markup, so
 * what matters is that nothing in it but what the editor knows comes through — no scripts, no
 * handlers, no styles, no classes, no addresses that lead anywhere but the web or beside the page —
 * and that what does come through reads as it did: Notion's one-item lists joined, its to-dos,
 * toggles and callouts made plain, and Evernote's lines and boxes kept.
 */

const read = (html: string) => toXhtml(readPage(html).doc);

/** A page as the host writes one that's been saved here. */
const saved = (body: string) =>
  `<!doctype html>\n<html>\n<head>\n<meta name="generator" content="Uncloud">\n</head>\n<body>\n<article class="page">\n${body}\n</article>\n</body>\n</html>\n`;

describe("a checklist line's day", () => {
  const line = (more: string, done = false, words = "Book flights") =>
    `<li class="task"${more}><input type="checkbox" disabled${done ? " checked" : ""}> <p>${words}</p></li>`;

  it("is kept through being read and saved again, with when it was ticked", () => {
    expect(
      read(
        saved(
          `<ul>${line(' data-day="2026-12-18"')}${line(' data-day="2026-12-18" data-done="2026-12-16T17:42:05Z"', true)}` +
            `${line(' data-done="2026-12-16T17:42:05Z"', true)}${line("")}</ul>`,
        ),
      ),
    ).toBe(
      '<ul><li data-checked="false" data-day="2026-12-18"><p>Book flights</p></li>' +
        '<li data-checked="true" data-day="2026-12-18" data-done="2026-12-16T17:42:05Z"><p>Book flights</p></li>' +
        '<li data-checked="true" data-done="2026-12-16T17:42:05Z"><p>Book flights</p></li>' +
        '<li data-checked="false"><p>Book flights</p></li></ul>',
    );
  });

  it("is left out where it means nothing, or isn't one", () => {
    expect(
      read(
        saved(
          `<ul><li data-day="2026-12-18" data-done="2026-12-16T17:42:05Z"><p>Not on a checklist</p></li></ul>` +
            `<ol>${line(' data-done="2026-12-16T17:42:05Z"')}${line(' data-day="2026-02-30"')}${line(' data-day="soon" data-done="yesterday"', true)}</ol>`,
        ),
      ),
    ).toBe(
      "<ul><li><p>Not on a checklist</p></li></ul>" +
        '<ol><li data-checked="false"><p>Book flights</p></li><li data-checked="false"><p>Book flights</p></li>' +
        '<li data-checked="true"><p>Book flights</p></li></ol>',
    );
  });

  const state = (words: string, offset: number) => {
    const { doc } = readPage(saved(`<ul>${line(' data-day="2026-12-18"', false, words)}</ul>`));
    const start = EditorState.create({ doc, plugins: editing });
    return start.apply(start.tr.setSelection(TextSelection.create(doc, 3 + offset)));
  };
  /** What the page says once Enter has been pressed. */
  const entered = (from: EditorState) => {
    let now = from;
    for (const plugin of from.plugins)
      if (plugin.props.handleKeyDown?.call(plugin, { state: now, dispatch: (tr: Transaction) => (now = now.apply(tr)) } as never, new KeyboardEvent("keydown", { key: "Enter" })))
        break;
    return now;
  };

  it("stays with its words when a line is started after them, among them or ahead of them", () => {
    const day = '<li data-checked="false" data-day="2026-12-18">';
    const none = '<li data-checked="false">';
    expect(toXhtml(entered(state("Book flights", 12)).doc)).toBe(`<ul>${day}<p>Book flights</p></li>${none}<p></p></li></ul>`);
    expect(toXhtml(entered(state("Book flights", 4)).doc)).toBe(`<ul>${day}<p>Book</p></li>${none}<p> flights</p></li></ul>`);
    expect(toXhtml(entered(state("Book flights", 0)).doc)).toBe(`<ul>${none}<p></p></li>${day}<p>Book flights</p></li></ul>`);
  });

  it("goes when the line comes off the checklist", () => {
    const start = state("Book flights", 4);
    let now = start;
    toggleChecklist(start, (tr) => (now = start.apply(tr)));
    expect(toXhtml(now.doc)).toBe("<ul><li><p>Book flights</p></li></ul>");
    toggleChecklist(now, (tr) => (now = now.apply(tr)));
    expect(toXhtml(now.doc)).toBe('<ul><li data-checked="false"><p>Book flights</p></li></ul>');
  });
});

describe("reading a page", () => {
  it("keeps an Evernote note's text, its to-dos and its pictures, and nothing that could run", () => {
    const note =
      '<!doctype html><html><head><meta name="generator" content="Uncloud, from an Evernote export">' +
      "<style>body{}</style><script>steal()</script></head><body><article class=\"page\"><header><h1>Soup</h1>" +
      '<p class="about">Recipes · Created 4 March 2021</p></header><main>' +
      '<div><input type="checkbox" disabled checked> Buy leeks</div>' +
      '<div><input type="checkbox" disabled> Buy bread</div>' +
      '<div onclick="steal()" style="color:red" class="button primary" id="root">Simmer for <b>an hour</b></div>' +
      '<div><a href="javascript:steal()">Click</a> <a href="https://example.com">Recipe</a></div>' +
      '<div><img src="Soup%20files/leeks.png" alt="Leeks" onerror="steal()"><img src="https://tracker.example/p.gif"></div>' +
      '<div class="codeblock"><div>let a = 1;</div><div>a &lt; 2</div></div>' +
      '<div><audio controls src="Soup%20files/a.m4a"></audio><a class="attachment" href="Soup%20files/a.m4a">a.m4a</a></div>' +
      "</main></article></body></html>";
    expect(read(note)).toBe(
      "<h1>Soup</h1><p>Recipes · Created 4 March 2021</p>" +
        '<ul><li data-checked="true"><p>Buy leeks</p></li><li data-checked="false"><p>Buy bread</p></li></ul>' +
        "<p>Simmer for <strong>an hour</strong></p>" +
        '<p>Click <a href="https://example.com">Recipe</a></p>' +
        '<p><img src="Soup%20files/leeks.png" alt="Leeks"/><img src="https://tracker.example/p.gif"/></p>' +
        "<pre><code>let a = 1;\na &lt; 2</code></pre>" +
        '<p><a href="Soup%20files/a.m4a">a.m4a</a></p>',
    );
    expect(readPage(note).simplified).toEqual(["embedded media", "colours"]);
  });

  it("makes Notion's way of writing a page into plain blocks, and says what goes", () => {
    const page =
      '<html><head><meta http-equiv="Content-Security-Policy" content="script-src \'none\'"><title>Trip</title>' +
      '<script src="https://cdnjs.cloudflare.com/prism.js"></script></head><body><article class="page sans"><header>' +
      '<img class="page-cover-image" src="https://images.unsplash.com/x.jpg"><h1 class="page-title">Trip</h1></header>' +
      '<div class="page-body">' +
      '<ol type="1" class="numbered-list" start="1"><li>Book</li></ol><ol type="1" class="numbered-list" start="2"><li>Pack</li></ol>' +
      '<ul class="to-do-list"><li><div class="checkbox checkbox-on"></div> <span class="to-do-children-checked">Passport</span></li></ul>' +
      '<ul class="to-do-list"><li><div class="checkbox checkbox-off"></div> <span class="to-do-children-unchecked">Tickets</span></li></ul>' +
      '<ul class="toggle"><li><details open=""><summary>Hotels</summary><p>The one by the sea</p></details></li></ul>' +
      '<figure class="callout"><div style="font-size:1.5em"><span class="icon">💡</span></div><div style="width:100%">Bring a charger</div></figure>' +
      '<div class="column-list"><div class="column"><p>Left</p></div><div class="column"><p>Right</p></div></div>' +
      '<figure><a href="https://example.com/guide" class="bookmark source"><div class="bookmark-info"><div class="bookmark-text">' +
      '<div class="bookmark-title">A guide</div></div></div></a></figure>' +
      '<figure class="link-to-page"><a href="Trip/Packing.html">Packing</a></figure>' +
      '<figure class="image"><a href="Trip/map.png"><img style="width:600px" src="Trip/map.png"></a><figcaption>The map</figcaption></figure>' +
      '<p><mark class="highlight-yellow">Remember</mark> <span class="katex"><span class="katex-mathml"><math><semantics>' +
      '<annotation encoding="application/x-tex">E=mc^2</annotation></semantics></math></span><span class="katex-html">E=mc2</span></span></p>' +
      '<table class="collection-content"><thead><tr><th>Day</th></tr></thead><tbody><tr><td>Monday</td></tr></tbody></table>' +
      "</div></article></body></html>";
    expect(read(page)).toBe(
      '<p><img src="https://images.unsplash.com/x.jpg"/></p><h1>Trip</h1>' +
        "<ol><li><p>Book</p></li><li><p>Pack</p></li></ol>" +
        '<ul><li data-checked="true"><p>Passport</p></li><li data-checked="false"><p>Tickets</p></li></ul>' +
        "<p>Hotels</p><p>The one by the sea</p>" +
        "<blockquote><p>💡 Bring a charger</p></blockquote>" +
        "<p>Left</p><p>Right</p>" +
        '<p><a href="https://example.com/guide">A guide</a></p>' +
        '<p><a href="Trip/Packing.html">Packing</a></p>' +
        '<p><img src="Trip/map.png"/></p><p>The map</p>' +
        "<p>Remember <code>E=mc^2</code></p>" +
        "<table><tbody><tr><th><p>Day</p></th></tr><tr><td><p>Monday</p></td></tr></tbody></table>",
    );
    expect(readPage(page).simplified.sort()).toEqual(["callouts", "colours", "columns", "equations", "toggles"]);
  });

  it("keeps a page whose stylesheet names tags, as Notion's newer exports' does", () => {
    // Notion's own words, in the stylesheet of every page it exports now. Read as markup, they'd
    // open a heading and a summary that never close, and the page would be left out inside them.
    const css =
      "/*\n * Toggle headings render as <h1/h2/h3 style=\"display:inline-block\"> inside\n * <summary>. Without this reset, " +
      "the heading's margin-top pushes it below the\n * ::marker (▼), so the triangle and the title appear on separate lines.\n */\n" +
      "summary h1 { margin-top: 0; }";
    const page =
      `<!DOCTYPE html>\n<html><head><meta charset="utf-8"><title>Business documents</title><style>${css}</style></head>` +
      '<body><article class="page sans"><header><h1 class="page-title" dir="auto">Business documents</h1></header>' +
      '<div class="page-body"><figure class="link-to-page"><a href="Business%20documents/LLC%20documents.html">LLC documents</a></figure>' +
      '<p dir="auto">Kept here.</p><style>p { color: red } /* <b>not this</b> */</style><p dir="auto">And here.</p></div>' +
      "</article></body></html>";
    expect(read(page)).toBe(
      '<h1>Business documents</h1><p><a href="Business%20documents/LLC%20documents.html">LLC documents</a></p>' +
        "<p>Kept here.</p><p>And here.</p>",
    );
  });

  it("keeps a page whose stylesheet says </noframes, and still ends a real noframes where it ends", () => {
    const page =
      "<html><head><style>/* </noframes><textarea> */ p { margin: 0 }</style></head><body>" +
      "<p>Kept.</p><noframes>No frames here.</noframes><p>Also kept.</p></body></html>";
    expect(read(page)).toBe("<p>Kept.</p><p>Also kept.</p>");
  });

  it("keeps pictures written into the page however large, and says when it can't keep one", () => {
    const large = `data:image/png;base64,${"A".repeat(3 * 1024 * 1024)}`;
    const page = readPage(
      `<html><body><p><img src="${large}" alt="Big"><img src="data:image/svg+xml;base64,PHN2Zz4=" alt="Drawing"></p></body></html>`,
    );
    expect(toXhtml(page.doc)).toBe(`<p><img src="${large}" alt="Big"/></p>`);
    expect(page.simplified).toEqual(["pictures"]);
  });

  it("reads back what it saves the way it was", () => {
    const saved =
      "<h1>Soup</h1><ul><li data-checked=\"true\"><p>Buy leeks</p></li></ul><ol start=\"3\"><li><p>Three</p></li></ol>" +
      '<p>A <a href="Other%20page.html">link</a> and <em>more</em><br/>line</p><blockquote><p>Quote</p></blockquote>' +
      "<pre><code>code</code></pre><hr/><table><tbody><tr><td colspan=\"2\"><p>Wide</p></td></tr></tbody></table>";
    // As the server writes it: each checklist item with a box ahead of its text.
    const written = saved.replace('<li data-checked="true">', '<li class="task"><input type="checkbox" disabled checked> ');
    expect(read(`<html><body><article class="page">${written}</article></body></html>`)).toBe(saved);
  });
});

describe("where a page's links and pictures lead", () => {
  it("keeps only the web, email, phones and paths beside the page", () => {
    expect(allowedLink("https://example.com/a")).toBe("https://example.com/a");
    expect(allowedLink("Soup files/a.pdf")).toBe("Soup files/a.pdf");
    expect(allowedLink(" mailto:me@example.com")).toBe("mailto:me@example.com");
    for (const bad of ["javascript:x", "java\nscript:x", " JaVaScRiPt:x", "data:text/html,x", "/api/files", "//evil.example", "a\\b", "vbscript:x"])
      expect(allowedLink(bad)).toBeNull();
    expect(allowedPicture("data:image/png;base64,iVBORw0=")).toBe("data:image/png;base64,iVBORw0=");
    for (const bad of ["data:image/svg+xml;base64,PHN2Zz4=", "javascript:x", "#top", "/etc/x.png"]) expect(allowedPicture(bad)).toBeNull();
  });

  it("resolves a path from the page's own place, and never out of the folder or to a hidden name", () => {
    expect(resolvePath("Notion/Home.html", "Home/Notes.html")).toBe("Notion/Home/Notes.html");
    expect(resolvePath("Evernote/Recipes/Soup.html", "Soup%20files/a%20b.png")).toBe("Evernote/Recipes/Soup files/a b.png");
    expect(resolvePath("Notion/Home/Notes.html", "../Trip.html#top")).toBe("Notion/Trip.html");
    for (const nowhere of ["../../x.png", "/etc/passwd", ".homebase/index.db", "x/%2e%2e%2f..%2f..%2fy", "a%2Fb", "%E0%A4%A"])
      expect(resolvePath("Notion/Home.html", nowhere)).toBeNull();
    expect(linkTarget("Notion/Home.html", "https://example.com")).toEqual({ kind: "web", href: "https://example.com" });
    expect(linkTarget("Notion/Home.html", "#section")).toEqual({ kind: "place" });
    expect(pictureSource("Notion/Home.html", "https://example.com/a.png")).toEqual({ kind: "web" });
  });
});
