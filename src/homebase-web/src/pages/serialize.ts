import type { Mark, Node as PageNode } from "prosemirror-model";
import { taskAttributes } from "./schema";
import { WIDEST } from "./tables";

// A page as it's sent to be saved: XHTML, the only markup the server reads back, written here from
// the page itself rather than from what's on the screen, so a picture keeps the address the page
// gave it and not where the app showed it from. The server checks all of it again, against the same
// short list of elements (Homebase.Core/Pages/PageMarkup).

function escape(text: string): string {
  return text
    // Characters XML can't hold at all, which a page pasted from elsewhere can bring.
    .replace(/[\u0000-\u0008\u000B\u000C\u000E-\u001F￾￿]/g, "")
    .replace(/[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]/g, "")
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}

function attributes(values: Record<string, string | null>): string {
  return Object.entries(values)
    .filter((entry): entry is [string, string] => entry[1] !== null)
    .map(([name, value]) => ` ${name}="${escape(value)}"`)
    .join("");
}

const MARK_ORDER = ["link", "strong", "em", "underline", "strike", "code"];
const MARK_TAGS: Record<string, string> = { strong: "strong", em: "em", underline: "u", strike: "s", code: "code" };

function open(mark: Mark): string {
  if (mark.type.name === "link") return `<a${attributes({ href: mark.attrs.href as string })}>`;
  return `<${MARK_TAGS[mark.type.name]}>`;
}

function close(mark: Mark): string {
  return mark.type.name === "link" ? "</a>" : `</${MARK_TAGS[mark.type.name]}>`;
}

/** A span: 1 is left unsaid, and anything that isn't a sensible whole number too. */
function span(value: unknown): string | null {
  return typeof value === "number" && Number.isInteger(value) && value > 1 && value <= 1000 ? String(value) : null;
}

/** How wide the columns a cell is over have been made, or null where nobody has said. */
function columns(cell: PageNode): string | null {
  const widths = cell.attrs.colwidth as number[] | null;
  return widths?.every((width) => Number.isInteger(width) && width > 0 && width <= WIDEST) ? widths.join(",") : null;
}

function inline(node: PageNode): string {
  if (node.type.name === "image")
    return `<img${attributes({ src: node.attrs.src as string, alt: (node.attrs.alt as string) || null })}/>`;
  if (node.type.name === "hard_break") return "<br/>";
  const file = node.type.name === "file";
  const marks = node.marks
    // It's a link already, to where it is.
    .filter((mark) => !file || mark.type.name !== "link")
    .sort((a, b) => MARK_ORDER.indexOf(a.type.name) - MARK_ORDER.indexOf(b.type.name));
  const words = file ? `<a${attributes({ href: node.attrs.href as string })}>${escape(node.attrs.name as string)}</a>` : escape(node.text ?? "");
  return marks.map(open).join("") + words + [...marks].reverse().map(close).join("");
}

function children(node: PageNode): string {
  let out = "";
  node.forEach((child) => {
    out += child.isInline ? inline(child) : block(child);
  });
  return out;
}

/** A table's rows. How wide its columns are is said once, by the first of them, and read back into them all. */
function rows(table: PageNode): string {
  let out = "";
  table.forEach((row, _offset, index) => {
    out += "<tr>";
    row.forEach((cell) => {
      const tag = cell.type.name === "table_header" ? "th" : "td";
      const { colspan, rowspan } = cell.attrs;
      const said = { colspan: span(colspan), rowspan: span(rowspan), "data-colwidth": index === 0 ? columns(cell) : null };
      out += `<${tag}${attributes(said)}>${children(cell)}</${tag}>`;
    });
    out += "</tr>";
  });
  return out;
}

function block(node: PageNode): string {
  switch (node.type.name) {
    case "paragraph":
      return `<p>${children(node)}</p>`;
    case "heading":
      return `<h${node.attrs.level as number}>${children(node)}</h${node.attrs.level as number}>`;
    case "blockquote":
      return `<blockquote>${children(node)}</blockquote>`;
    case "code_block":
      return `<pre><code>${escape(node.textContent)}</code></pre>`;
    case "horizontal_rule":
      return "<hr/>";
    case "bullet_list":
      return `<ul>${children(node)}</ul>`;
    case "ordered_list": {
      const start = node.attrs.start as number;
      return `<ol${attributes({ start: start === 1 ? null : String(start) })}>${children(node)}</ol>`;
    }
    case "list_item":
      return `<li${attributes(taskAttributes(node))}>${children(node)}</li>`;
    case "table":
      return `<table><tbody>${rows(node)}</tbody></table>`;
    default:
      return children(node);
  }
}

/** The page's content as the server takes it to save. */
export function toXhtml(doc: PageNode): string {
  return children(doc);
}
