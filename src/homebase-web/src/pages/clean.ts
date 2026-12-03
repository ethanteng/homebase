import { allowedPicture } from "./urls";

// A page's markup, read into something the page schema can take. The page has already been parsed by
// the browser into a document of its own that runs nothing and loads nothing; this tidies Evernote's
// and Notion's ways of writing a page into plain blocks — Notion's one-item lists joined, its to-dos,
// toggles, callouts and columns made into what the schema has — and says what a saved copy would
// leave out, so somebody can be told before they edit.

/** What an edited page won't keep, in the words a person would use. */
export type Simplified = "colours" | "columns" | "toggles" | "callouts" | "embedded media" | "equations" | "pictures";

const LEFT_OUT = [
  "script", "style", "noframes", "link", "meta", "title", "base", "noscript", "template", "iframe", "frame", "frameset",
  "object", "embed", "applet", "param", "form", "button", "select", "option", "optgroup", "textarea", "svg",
  "math", "canvas", "audio", "video", "source", "track", "dialog", "map", "head",
];
const MEDIA = new Set(["iframe", "object", "embed", "audio", "video"]);

const BLOCKS = new Set([
  "p", "div", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "table", "thead", "tbody", "tfoot", "tr",
  "td", "th", "pre", "blockquote", "hr", "figure", "figcaption", "section", "article", "header", "main",
  "footer", "aside", "nav", "details", "summary", "dl", "dt", "dd", "address", "center",
]);

/** Puts an element's children where it was, and takes it away. */
function unwrap(element: Element): void {
  element.replaceWith(...Array.from(element.childNodes));
}

/** A new element of another name in its place, holding what it held. */
function rename(element: Element, name: string): Element {
  const replacement = element.ownerDocument.createElement(name);
  replacement.append(...Array.from(element.childNodes));
  element.replaceWith(replacement);
  return replacement;
}

function all(root: ParentNode, selector: string): Element[] {
  return Array.from(root.querySelectorAll(selector));
}

/** Whether anything but space comes before this node inside the element. */
function first(node: Node, within: Element): boolean {
  for (let at: Node | null = node; at && at !== within; at = at.parentNode) {
    for (let before = at.previousSibling; before; before = before.previousSibling)
      if (before.nodeType !== Node.COMMENT_NODE && (before.textContent ?? "").trim().length > 0) return false;
  }
  return true;
}

/**
 * A page's markup with its styles renamed, so the browser parsing it apart from the app doesn't try
 * them against the app's policy, which refuses them, and fill the console saying so. Nothing is lost
 * by it: no style is ever kept.
 *
 * A stylesheet becomes a noframes element, which the browser reads just as it reads a stylesheet,
 * in the head or the body: as text, up to its own end tag. Renamed to anything else, what's in it
 * would be read as markup, and a stylesheet that names a tag in a comment — Notion's mentions
 * `<summary>` — would take the whole page into it, to be left out with it. A stylesheet that says
 * `</noframes` itself would end there under its new name, so that's broken up first, in each
 * stylesheet only: a real noframes element elsewhere still ends where it should.
 */
export function unstyled(html: string): string {
  return html
    .replace(STYLESHEET, (sheet) => sheet.replace(/<\/noframes/gi, "<\\/noframes"))
    .replace(/<(\/?)style\b/gi, "<$1noframes")
    .replace(/(<[^>]*?\s)style(\s*=)/gi, "$1data-style$2");
}

/** A stylesheet's start tag and what's in it, to where the browser ends it: its end tag, or the end of the page. */
const STYLESHEET = /<style(?=[\s/>])[\s\S]*?(?=<\/style[\s/>]|$)/gi;

/**
 * Tidies the body of a page in place, returning it and what a saved copy would leave out. The
 * document must be one the browser parsed apart from the app, such as DOMParser makes.
 */
export function cleanPage(document: Document): { body: HTMLElement; simplified: Simplified[] } {
  const body = document.body;
  const simplified = new Set<Simplified>();

  // Equations: Notion writes each one twice, as MathML and as HTML, with its TeX beside them.
  for (const equation of all(body, ".katex")) {
    const tex = equation.querySelector('annotation[encoding="application/x-tex"]')?.textContent ?? equation.textContent ?? "";
    const code = document.createElement("code");
    code.textContent = tex.trim();
    equation.replaceWith(code);
    simplified.add("equations");
  }

  for (const element of all(body, LEFT_OUT.join(","))) {
    if (MEDIA.has(element.localName)) simplified.add("embedded media");
    element.remove();
  }

  // Pictures the page can't keep: a drawing written into it, say, or one from nowhere a page can reach.
  if (all(body, "img").some((image) => allowedPicture(image.getAttribute("src")) === null)) simplified.add("pictures");

  // Colours: Notion's are classes, Evernote's are styles. Either way they go.
  if (body.querySelector('mark, [class*="highlight-"], [class*="block-color-"], [data-style*="color"], [data-style*="background"]'))
    simplified.add("colours");
  for (const mark of all(body, "mark")) unwrap(mark);

  // Notion's to-dos: a box drawn with a div ahead of the text.
  for (const item of all(body, "ul.to-do-list > li")) {
    const box = item.querySelector(".checkbox");
    item.setAttribute("data-checked", box?.classList.contains("checkbox-on") ? "true" : "false");
    box?.remove();
  }

  // A real box ahead of a line: Evernote's to-dos, and those Uncloud's editor saves.
  for (const box of all(body, 'input[type="checkbox"]')) {
    const checked = box.hasAttribute("checked") ? "true" : "false";
    const item = box.closest("li");
    if (item && first(box, item)) {
      item.setAttribute("data-checked", checked);
      box.remove();
      continue;
    }
    const line = box.parentElement?.closest("div, p");
    if (line && first(box, line) && !line.closest("li, td, th")) {
      box.remove();
      const task = rename(line, "li");
      task.setAttribute("data-checked", checked);
      task.setAttribute("data-loose", "");
      continue;
    }
    box.replaceWith(document.createTextNode(checked === "true" ? "[x] " : "[ ] "));
  }
  for (const box of all(body, "input")) box.remove();
  // Lines made into checklist items are put in lists, each run of them together.
  for (const task of all(body, "li[data-loose]")) {
    task.removeAttribute("data-loose");
    const previous = task.previousElementSibling;
    if (previous?.localName === "ul" && previous.hasAttribute("data-made")) previous.append(task);
    else {
      const list = document.createElement("ul");
      list.setAttribute("data-made", "");
      task.replaceWith(list);
      list.append(task);
    }
  }

  // Toggles open, with what they were called above what was in them. Notion puts each in a list
  // of its own, which would otherwise be joined to the list beside it.
  for (const list of all(body, "ul.toggle")) {
    for (const item of all(list, ":scope > li")) unwrap(item);
    unwrap(list);
  }
  for (const toggle of all(body, "details")) {
    for (const summary of all(toggle, ":scope > summary")) rename(summary, "p");
    unwrap(toggle);
    simplified.add("toggles");
  }
  for (const summary of all(body, "summary")) rename(summary, "p");

  // Callouts become quotes, with their icon at the start of their text.
  for (const callout of all(body, "figure.callout")) {
    const icon = callout.querySelector(".icon")?.textContent?.trim();
    callout.querySelector(".icon")?.closest("figure.callout > *")?.remove();
    const quote = rename(callout, "blockquote");
    if (icon) (quote.firstElementChild ?? quote).prepend(document.createTextNode(`${icon} `));
    simplified.add("callouts");
  }

  // Columns, one after another.
  for (const columns of all(body, ".column-list")) {
    for (const column of all(columns, ":scope > .column")) unwrap(column);
    unwrap(columns);
    simplified.add("columns");
  }

  // Bookmarks and links to other pages: the link alone.
  for (const figure of all(body, "figure")) {
    const bookmark = figure.querySelector("a.bookmark");
    if (bookmark) {
      const link = document.createElement("a");
      const href = bookmark.getAttribute("href");
      if (href !== null) link.setAttribute("href", href);
      link.textContent = bookmark.querySelector(".bookmark-title")?.textContent?.trim() || href || "Link";
      const line = document.createElement("p");
      line.append(link);
      figure.replaceWith(line);
    }
  }
  for (const link of all(body, "figure.link-to-page a, figure.image > a")) {
    // A picture Notion wraps in a link to itself: the picture.
    if (link.querySelector("img")) unwrap(link);
  }
  for (const caption of all(body, "figcaption")) rename(caption, "p");
  // A figure is a block of its own, which the divs below make a paragraph, or give way to what's in it.
  for (const figure of all(body, "figure")) rename(figure, "div");

  // Evernote's code blocks: a div of lines.
  for (const code of all(body, "div.codeblock")) {
    const lines = Array.from(code.children).every((child) => child.localName === "div")
      ? Array.from(code.children).map((line) => line.textContent ?? "").join("\n")
      : (code.textContent ?? "");
    const pre = document.createElement("pre");
    pre.textContent = lines;
    code.replaceWith(pre);
  }

  for (const term of all(body, "dt, dd")) rename(term, "p");
  for (const element of all(body, "section, article, header, main, footer, aside, nav, dl, center, address")) unwrap(element);

  // Divs, the deepest first: one holding only text and the like is a paragraph, and one holding
  // blocks gives way to them. Evernote writes each line of a note as a div.
  for (const div of all(body, "div").reverse()) {
    if (Array.from(div.children).some((child) => BLOCKS.has(child.localName))) unwrap(div);
    else if ((div.textContent ?? "").trim().length > 0 || div.querySelector("img, br")) rename(div, "p");
    else div.remove();
  }

  // Notion writes a list of one item for every item, so numbering would start at 1 each time.
  for (const list of all(body, "ul, ol")) {
    if (!list.isConnected) continue;
    let next = list.nextSibling;
    while (next) {
      if (next.nodeType === Node.TEXT_NODE && (next.textContent ?? "").trim().length === 0) {
        const gap = next;
        next = next.nextSibling;
        gap.remove();
        continue;
      }
      if (!(next instanceof Element) || next.localName !== list.localName) break;
      const joined = next;
      next = next.nextSibling;
      list.append(...Array.from(joined.childNodes));
      joined.remove();
    }
  }

  return { body, simplified: Array.from(simplified) };
}
