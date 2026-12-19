import type { Node as PageNode } from "prosemirror-model";
import type { Passage } from "../comments";

/** The longest passage a comment can be about, as the host counts it. */
export const MAX_QUOTE = 1000;
/** How much of what comes either side of a passage is kept with it: as much as the host keeps. */
const CONTEXT = 64;
/** A letter or digit in any language, or what joins one to the next in a word. */
const WORD = /[\p{L}\p{N}\p{M}'’_-]/u;

/**
 * A page's words as one string, a line between blocks, and where in the page each character is.
 * Comments find their passages in this, so what was picked and what's looked for are read alike.
 */
export interface PageText {
  text: string;
  /** The page position of each character; for a line between blocks, where the next block starts. */
  at: number[];
}

export function pageText(doc: PageNode): PageText {
  let text = "";
  const at: number[] = [];
  doc.descendants((node, pos) => {
    if (node.isText) {
      const words = node.text ?? "";
      for (let index = 0; index < words.length; index++) at.push(pos + index);
      text += words;
    } else if (node.type.name === "file") {
      // Its name is in the page's words, all of it in the one place.
      const name = node.attrs.name as string;
      for (let index = 0; index < name.length; index++) at.push(pos);
      text += name;
    } else if ((node.isBlock || node.type.name === "hard_break" || node.type.name === "image") && text.length > 0 && !text.endsWith("\n")) {
      text += "\n";
      at.push(pos);
    }
    return true;
  });
  return { text, at };
}

/** The words between two page positions, with a little either side, or null when there are none. */
export function passageBetween(page: PageText, from: number, to: number): Passage | null {
  let start = page.at.findIndex((position) => position >= from);
  if (start < 0) return null;
  let end = start;
  while (end < page.at.length && page.at[end] < to) end++;
  // Lines between blocks at either end aren't part of what anybody meant to pick.
  while (start < end && /\s/.test(page.text[start])) start++;
  while (end > start && /\s/.test(page.text[end - 1])) end--;
  if (end <= start) return null;
  // Nor half a word: a pick that starts or ends inside one takes all of it.
  while (start > 0 && WORD.test(page.text[start - 1]) && WORD.test(page.text[start])) start--;
  while (end < page.text.length && WORD.test(page.text[end - 1]) && WORD.test(page.text[end])) end++;
  return {
    quote: page.text.slice(start, end),
    prefix: page.text.slice(Math.max(0, start - CONTEXT), start),
    suffix: page.text.slice(end, end + CONTEXT),
  };
}

/** How many characters two strings share, from the end of one and the start of the other. */
function sharedEnd(a: string, b: string) {
  let count = 0;
  while (count < a.length && count < b.length && a[a.length - 1 - count] === b[b.length - 1 - count]) count++;
  return count;
}
function sharedStart(a: string, b: string) {
  let count = 0;
  while (count < a.length && count < b.length && a[count] === b[count]) count++;
  return count;
}

/**
 * Where a passage is in the page now, as page positions, or null when its words aren't there any
 * more. The same words in more than one place are told apart by what came before and after them.
 */
export function findPassage(page: PageText, passage: Passage): { from: number; to: number } | null {
  const { quote } = passage;
  if (!quote) return null;
  let best = -1;
  let bestScore = -1;
  for (let index = page.text.indexOf(quote); index >= 0; index = page.text.indexOf(quote, index + 1)) {
    const score =
      sharedEnd(page.text.slice(Math.max(0, index - CONTEXT), index), passage.prefix) +
      sharedStart(page.text.slice(index + quote.length, index + quote.length + CONTEXT), passage.suffix);
    if (score > bestScore) {
      best = index;
      bestScore = score;
    }
  }
  if (best < 0) return null;
  return { from: page.at[best], to: page.at[best + quote.length - 1] + 1 };
}
