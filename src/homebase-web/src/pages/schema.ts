import { Schema } from "prosemirror-model";
import type { DOMOutputSpec, Mark, Node as PageNode } from "prosemirror-model";
import { tableNodes } from "prosemirror-tables";
import { allowedLink, allowedPicture } from "./urls";

// What a page can hold, and so all that's ever shown of one: everything else in its markup is left
// out as it's read. Nothing here writes a class, an id, a name or a style onto the page — a class
// from a page could look like one of the app's own buttons, an id could stand in for one of its
// elements, and the app's policy refuses inline styles. Links and pictures keep the address the
// page gave them, checked first, so a saved page says what it said before; where the app shows a
// picture from, or sends a click, is worked out apart from this (PageView).

const headingLevel = (level: number) => ({ tag: `h${level}`, attrs: { level: Math.min(level, 3) } });

export const pageSchema = new Schema({
  nodes: {
    doc: { content: "block+" },
    paragraph: {
      group: "block",
      content: "inline*",
      parseDOM: [{ tag: "p" }],
      toDOM: (): DOMOutputSpec => ["p", 0],
    },
    heading: {
      group: "block",
      content: "inline*",
      attrs: { level: { default: 1, validate: "number" } },
      defining: true,
      parseDOM: [1, 2, 3, 4, 5, 6].map(headingLevel),
      toDOM: (node): DOMOutputSpec => [`h${node.attrs.level as number}`, 0],
    },
    blockquote: {
      group: "block",
      content: "block+",
      defining: true,
      parseDOM: [{ tag: "blockquote" }],
      toDOM: (): DOMOutputSpec => ["blockquote", 0],
    },
    code_block: {
      group: "block",
      content: "text*",
      marks: "",
      code: true,
      defining: true,
      parseDOM: [{ tag: "pre", preserveWhitespace: "full" }],
      toDOM: (): DOMOutputSpec => ["pre", ["code", 0]],
    },
    horizontal_rule: {
      group: "block",
      parseDOM: [{ tag: "hr" }],
      toDOM: (): DOMOutputSpec => ["hr"],
    },
    bullet_list: {
      group: "block",
      content: "list_item+",
      parseDOM: [{ tag: "ul" }],
      toDOM: (): DOMOutputSpec => ["ul", 0],
    },
    ordered_list: {
      group: "block",
      content: "list_item+",
      attrs: { start: { default: 1, validate: "number" } },
      parseDOM: [
        {
          tag: "ol",
          getAttrs: (dom) => {
            const start = Number.parseInt(dom.getAttribute("start") ?? "1", 10);
            return { start: Number.isFinite(start) && start >= 1 && start <= 1_000_000 ? start : 1 };
          },
        },
      ],
      toDOM: (node): DOMOutputSpec =>
        node.attrs.start === 1 ? ["ol", 0] : ["ol", { start: String(node.attrs.start) }, 0],
    },
    // A checklist item is a list item with a box: checked true or false. Null is an ordinary item.
    list_item: {
      content: "paragraph block*",
      attrs: { checked: { default: null } },
      defining: true,
      parseDOM: [
        {
          tag: "li",
          getAttrs: (dom) => {
            const checked = dom.getAttribute("data-checked");
            return { checked: checked === "true" ? true : checked === "false" ? false : null };
          },
        },
      ],
      toDOM: (node): DOMOutputSpec =>
        node.attrs.checked === null ? ["li", 0] : ["li", { "data-checked": String(node.attrs.checked) }, 0],
    },
    ...tableNodes({ tableGroup: "block", cellContent: "block+", cellAttributes: {} }),
    image: {
      inline: true,
      group: "inline",
      draggable: false,
      attrs: { src: { validate: "string" }, alt: { default: "", validate: "string" } },
      parseDOM: [
        {
          tag: "img[src]",
          getAttrs: (dom) => {
            const src = allowedPicture(dom.getAttribute("src"));
            return src === null ? false : { src, alt: dom.getAttribute("alt") ?? "" };
          },
        },
      ],
      // Shown by the page's own view of a picture. Written out — when text is copied — without its
      // address, so nothing is fetched from it.
      toDOM: (node): DOMOutputSpec => ["img", { alt: node.attrs.alt as string }],
    },
    hard_break: {
      inline: true,
      group: "inline",
      selectable: false,
      parseDOM: [{ tag: "br" }],
      toDOM: (): DOMOutputSpec => ["br"],
    },
    text: { group: "inline" },
  },
  marks: {
    link: {
      attrs: { href: { validate: "string" } },
      inclusive: false,
      parseDOM: [
        {
          tag: "a[href]",
          getAttrs: (dom) => {
            const href = allowedLink(dom.getAttribute("href"));
            return href === null ? false : { href };
          },
        },
      ],
      // Where it leads is kept apart from href, which only a link to the web has: a path is followed by the page itself.
      toDOM: (mark: Mark): DOMOutputSpec => {
        const href = mark.attrs.href as string;
        return /^(https?|mailto|tel):/i.test(href)
          ? ["a", { href, "data-href": href, target: "_blank", rel: "noopener noreferrer" }, 0]
          : ["a", { "data-href": href, role: "link", tabindex: "0" }, 0];
      },
    },
    strong: {
      parseDOM: [{ tag: "strong" }, { tag: "b" }],
      toDOM: (): DOMOutputSpec => ["strong", 0],
    },
    em: {
      parseDOM: [{ tag: "em" }, { tag: "i" }],
      toDOM: (): DOMOutputSpec => ["em", 0],
    },
    underline: {
      parseDOM: [{ tag: "u" }, { tag: "ins" }],
      toDOM: (): DOMOutputSpec => ["u", 0],
    },
    strike: {
      parseDOM: [{ tag: "s" }, { tag: "strike" }, { tag: "del" }],
      toDOM: (): DOMOutputSpec => ["s", 0],
    },
    code: {
      parseDOM: [{ tag: "code" }, { tag: "tt" }, { tag: "kbd" }],
      toDOM: (): DOMOutputSpec => ["code", 0],
    },
  },
});

export type { PageNode };
