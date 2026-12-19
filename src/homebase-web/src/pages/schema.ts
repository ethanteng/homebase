import { DOMParser as PageParser, Schema } from "prosemirror-model";
import type { DOMOutputSpec, Mark, Node as PageNode } from "prosemirror-model";
import { tableNodes } from "prosemirror-tables";
import { readRepeat, writeRepeat } from "../repeats";
import { attachedName } from "./files";
import { WIDEST } from "./tables";
import { allowedLink, allowedPicture } from "./urls";

// What a page can hold, and so all that's ever shown of one: everything else in its markup is left
// out as it's read. Nothing here writes a class, an id, a name or a style onto the page — a class
// from a page could look like one of the app's own buttons, an id could stand in for one of its
// elements, and the app's policy refuses inline styles. Links and pictures keep the address the
// page gave them, checked first, so a saved page says what it said before; where the app shows a
// picture from, or sends a click, is worked out apart from this (PageView).

/** A day as a checklist line keeps it, "2026-12-18", or null for anything that isn't one. */
export function allowedDay(value: string | null): string | null {
  const parts = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value ?? "");
  if (!parts) return null;
  const [year, month, date] = parts.slice(1).map(Number);
  const day = new Date(Date.UTC(year, month - 1, date));
  // The 31st of a month without one would be another day; the host takes no such thing, nor the year 0.
  return year > 0 && day.getUTCMonth() === month - 1 && day.getUTCDate() === date ? value : null;
}

/** A time of day as a checklist line keeps it, "15:00", or null for anything that isn't one. */
export const allowedTime = (value: string | null): string | null => (/^([01]\d|2[0-3]):[0-5]\d$/.test(value ?? "") ? value : null);

/** How a line comes back, in the one way it's written (repeats.ts), or null for anything that isn't that. */
export function allowedRepeat(value: string | null): string | null {
  const repeat = readRepeat(value);
  return repeat && writeRepeat(repeat) === value ? value : null;
}

/** Where a line was put among the rest for its day, which only the host reads, or null for anything that isn't that. */
export const allowedOrder = (value: string | null): string | null => {
  const [day, at] = (value ?? "").split("/");
  return allowedDay(day) !== null && /^-?\d{1,15}$/.test(at ?? "") ? value : null;
};

/** When a checklist line was ticked, a moment in UTC, or null for anything that isn't one. */
export function allowedMoment(value: string | null): string | null {
  return /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?Z$/.test(value ?? "") && !Number.isNaN(Date.parse(value!)) ? value : null;
}

/** What a checklist line says of itself besides its words. All but the first are null where they aren't said. */
export interface TaskAttrs {
  checked: boolean | null;
  day: string | null;
  /** These four go with a day, and mean nothing without one. */
  time: string | null;
  repeat: string | null;
  /** The day its repeat has it on, when only this one has been moved to another. */
  turn: string | null;
  order: string | null;
  done: string | null;
}

/** What a list item says of itself, as the editor sends it and as it's copied: its box, when it's for and when it was ticked. */
export function taskAttributes(item: PageNode): Record<string, string> {
  const { checked, day, time, repeat, turn, order, done } = item.attrs as TaskAttrs;
  if (checked === null) return {};
  return {
    "data-checked": String(checked),
    ...(day !== null && {
      "data-day": day,
      ...(time && { "data-time": time }),
      ...(repeat && { "data-repeat": repeat, ...(turn && { "data-turn": turn }) }),
      ...(order && { "data-order": order }),
    }),
    ...(checked && done !== null && { "data-done": done }),
  };
}

/** This moment, as a checklist line says it was ticked: to the second, as the host writes it. */
export const momentNow = () => new Date().toISOString().replace(/\.\d+Z$/, "Z");

const headingLevel = (level: number) => ({ tag: `h${level}`, attrs: { level: Math.min(level, 3) } });

const tables = tableNodes({ tableGroup: "block", cellContent: "block+", cellAttributes: {} });
// The table parser accepts any decimal width. Apply the host's limits before these can become
// part of the document, whether it came from the host or the clipboard.
for (const cell of [tables.table_cell, tables.table_header]) {
  cell.parseDOM = cell.parseDOM!.map((rule) => ({
    ...rule,
    getAttrs: (dom) => {
      const attrs = rule.getAttrs!(dom);
      const widths = attrs ? (attrs.colwidth as number[] | null) : null;
      return widths?.some((width) => !Number.isInteger(width) || width < 1 || width > WIDEST)
        ? { ...attrs, colwidth: null }
        : attrs;
    },
  }));
}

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
    // A checklist item is a list item with a box: checked true or false. Null is an ordinary item. One on a
    // checklist can have a day, with a time, a repeat and a place among that day's, and one that's ticked says
    // when it was (docs/notes.md, To-dos). None of it means anything on any other line, so none is read from one
    // or written to one.
    list_item: {
      content: "paragraph block*",
      attrs: {
        checked: { default: null },
        day: { default: null },
        time: { default: null },
        repeat: { default: null },
        turn: { default: null },
        order: { default: null },
        done: { default: null },
      },
      defining: true,
      parseDOM: [
        {
          tag: "li",
          getAttrs: (dom) => {
            const said = dom.getAttribute("data-checked");
            const checked = said === "true" ? true : said === "false" ? false : null;
            const day = checked === null ? null : allowedDay(dom.getAttribute("data-day"));
            const withDay = (read: (value: string | null) => string | null, name: string) => (day === null ? null : read(dom.getAttribute(name)));
            return {
              checked,
              day,
              time: withDay(allowedTime, "data-time"),
              repeat: withDay(allowedRepeat, "data-repeat"),
              turn: withDay(allowedDay, "data-turn"),
              order: withDay(allowedOrder, "data-order"),
              done: checked ? allowedMoment(dom.getAttribute("data-done")) : null,
            };
          },
        },
      ],
      toDOM: (node): DOMOutputSpec => ["li", taskAttributes(node), 0],
    },
    ...tables,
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
      // Shown by the page's own view of a picture. Written out without its address, so nothing is fetched from it.
      toDOM: (node): DOMOutputSpec => ["img", { alt: node.attrs.alt as string }],
    },
    // A file attached to the page: one thing in the words, which are its name. A link around a picture is still that.
    file: {
      inline: true,
      group: "inline",
      atom: true,
      draggable: false,
      attrs: { href: { validate: "string" }, name: { validate: "string" } },
      leafText: (node) => node.attrs.name as string,
      // Drawn by the page's own view of one, as a picture is.
      toDOM: (node): DOMOutputSpec => ["a", { "data-href": node.attrs.href as string }, node.attrs.name as string],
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

/** A file link becomes an attachment only when it leads into this page's companion folder. */
export function pageParser(attachmentFolder: () => string | null): PageParser {
  return new PageParser(pageSchema, [
    {
      tag: "a[href]",
      node: "file",
      getAttrs: (dom) => {
        const href = dom.getAttribute("href");
        const its = attachedName(href, attachmentFolder());
        if (its === null || dom.querySelector("img")) return false;
        return { href: allowedLink(href), name: (dom.textContent ?? "").replace(/\s+/g, " ").trim() || its };
      },
    },
    ...PageParser.fromSchema(pageSchema).rules,
  ]);
}
