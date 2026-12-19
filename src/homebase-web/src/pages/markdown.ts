import { Marked } from "marked";
import { cleanPage } from "./clean";

// Markdown that's pasted into a page, as what it means: headings, lists, checklists, tables and the rest. Only
// what says it's Markdown is read as it. Words with a star or a hash in them, and code, go in as they were copied,
// and so does anything pasted without its formatting (⇧⌘V).

/** Longer than this it goes in as it is, rather than have somebody wait while it's read. */
const LONGEST = 1_000_000;

const ITEM = /^[ \t]*(?:[-*+]|\d{1,9}[.)])[ \t]+\S/;
const TASK = /^[ \t]*(?:[-*+]|\d{1,9}[.)])[ \t]+\[[ xX]\][ \t]+\S/;
const HEADING = /^ {0,3}(#{1,6})[ \t]+\S/;
const QUOTE = /^ {0,3}>[ \t]+\S/;
/** The line under a table's headings. */
const COLUMNS = /^ {0,3}\|?[ \t]*:?-{2,}:?[ \t]*(?:\|[ \t]*:?-{2,}:?[ \t]*)*\|?[ \t]*$/;
/** Any line that starts something of its own, and so doesn't go on from the one before. */
const STARTS = /^[ \t]*(?:[-*+][ \t]|\d{1,9}[.)][ \t]|#{1,6}[ \t]|>|\||`{3}|~{3}|(?:[-*_][ \t]*){3,}$)/;
/** Bold, crossed out, and a link. A single star, underscore or backtick is in too much that isn't Markdown. */
const WORDS = [
  /(?:^|[\s([{"'“‘—–-])\*\*(?=[^\s*/])[^*\n]*[^\s*/]\*\*(?![\w*])/m,
  /(?:^|[\s([{"'“‘—–-])~~(?=[^\s~])[^~\n]*[^\s~]~~(?![\w~])/m,
  /\[[^[\]\n]+\]\((?:https?:\/\/|mailto:|tel:)[^\s)]+(?:[ \t]+"[^"\n]*")?\)/i,
];

/** The lines that aren't in a block of code, and whether there is one: opened and closed by a line of backticks or tildes. */
function unfenced(text: string): { lines: string[]; fenced: boolean } {
  const lines: string[] = [];
  let within: string[] = [];
  let fence = "";
  let fenced = false;
  for (const line of text.split("\n")) {
    const mark = /^ {0,3}(`{3,}|~{3,})(.*)$/.exec(line);
    if (fence) {
      within.push(line);
      if (!mark?.[1].startsWith(fence) || mark[2].trim()) continue;
      fence = "";
      within = [];
      fenced = true;
    } else if (mark) {
      fence = mark[1];
      within = [line];
    } else lines.push(line);
  }
  // One that's never closed isn't one.
  return { lines: lines.concat(within), fenced };
}

/** Whether it's a program rather than writing: those have hashes, stars and dashes at the start of lines too. */
function code(text: string, lines: string[]): boolean {
  if (/^\s*(?:#!|\/\*|\/\/|<[?!a-z]|diff --git|@@ )/i.test(text)) return true;
  const ended = lines.filter((line) => /[;{}]\s*$/.test(line)).length;
  return ended > 1 && ended * 5 >= lines.filter((line) => line.trim()).length;
}

/** Whether somebody looking at this would say it's Markdown. */
export function isMarkdown(pasted: string): boolean {
  if (pasted.length > LONGEST) return false;
  const text = pasted.replace(/\r\n?/g, "\n");
  const { lines, fenced } = unfenced(text);
  if (fenced) return true;
  if (code(text, lines)) return false;
  if (lines.some((line) => TASK.test(line) || QUOTE.test(line)) || lines.filter((line) => ITEM.test(line)).length > 1) return true;
  if (lines.some((line, at) => at > 0 && line.includes("|") && COLUMNS.test(line) && lines[at - 1].includes("|"))) return true;
  // A heading has room under it, or something else that's Markdown. A comment in a script has what it's about, or more of itself.
  const level = (at: number) => HEADING.exec(lines[at] ?? "")?.[1].length ?? 0;
  if (lines.some((_, at) => {
    const next = lines[at + 1]?.trim();
    return level(at) > 0 && level(at - 1) !== level(at) && level(at + 1) !== level(at) && (!next || STARTS.test(next));
  })) return true;
  return WORDS.some((sign) => sign.test(text));
}

/** Whether its lines end where they ran out of room, as in a file kept to a width, rather than where somebody ended them. */
function keptToWidth(text: string): boolean {
  const { lines } = unfenced(text);
  const goesOn = lines.filter((line, at) => line.trim() && !/^ {0,3}(?:#|\|)/.test(line) && lines[at + 1]?.trim() && !STARTS.test(lines[at + 1]));
  return goesOn.filter((line) => line.length >= 60).length * 2 > goesOn.length;
}

const escape = (text: string) => text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
const LEADS = /^(?:https?:\/\/|mailto:|tel:)/i;
const linked = (href: string, words: string) => (LEADS.test(href) ? `<a href="${escape(href)}">${words}</a>` : words);

const reader = new Marked({
  gfm: true,
  renderer: {
    // With no line of its own after the last, which would be an empty one to look at.
    code: ({ text }) => `<pre><code>${escape(text)}</code></pre>`,
    // A path leads from wherever this was written, which isn't here.
    link({ href, tokens }) {
      return linked(href, this.parser.parseInline(tokens));
    },
    // A picture on the web is never fetched (urls.ts), so it's a link to it.
    image({ href, text }) {
      return linked(href, escape(text || (LEADS.test(href) ? href : "")));
    },
    // Markup of its own is shown as it's written, and a comment, which never is, left out.
    html({ text, block }) {
      if (/^\s*<br\s*\/?>\s*$/i.test(text)) return "<br>";
      const said = escape(text.replace(/<!--[\s\S]*?(?:-->|$)/g, "").trim());
      return block ? said && `<p>${said.replace(/\n/g, "<br>")}</p>` : said;
    },
  },
});

/** What's kept about a file at the top of it, between two lines of dashes, which would otherwise be a line and a heading. */
const ABOUT = /^---[ \t]*\n([\w-]+:[\s\S]*?\n)---[ \t]*(?:\n|$)/;

/** Pasted Markdown as a page's markup, tidied as any page's is (clean.ts), or null when it isn't Markdown. */
export function fromMarkdown(pasted: string): string | null {
  if (!isMarkdown(pasted)) return null;
  const text = pasted.replace(/\r\n?/g, "\n").replace(ABOUT, "```\n$1```\n");
  const html = reader.parse(text, { async: false, breaks: !keptToWidth(text) });
  return cleanPage(new DOMParser().parseFromString(html, "text/html")).body.innerHTML;
}

/** Whether what was copied has any formatting. Without any, an app has only said which font its text was in. */
export const formatted = (body: HTMLElement) =>
  body.querySelector("[data-pm-slice], h1, h2, h3, h4, h5, h6, ul, ol, table, blockquote, pre, hr, a, img, b, strong, i, em, u, s, del, code") !== null;
