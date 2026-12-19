import type { Node as PageNode } from "prosemirror-model";
import { dayOf, timeWords, today } from "./calendarTime";
import { dayName } from "./days";

// How a note is listed while it's open, before the host has read what's just been typed: its first
// heading, or its first line, and how it goes on (Homebase.Core/Notes/NoteReading, which this follows).

export const UNTITLED = "Untitled note";
const LONGEST_LINE = 100;
const SHOWN = 200;

const oneLine = (text: string) => text.replace(/\s+/g, " ").trim();

function cut(text: string, most: number): string {
  if (text.length <= most) return text;
  const space = text.lastIndexOf(" ", most);
  return text.slice(0, space < (most * 3) / 4 ? most : space).trimEnd();
}

export function noteWords(doc: PageNode): { title: string; words: string } {
  let title: string | null = null;
  const lines: string[] = [];
  let length = 0;
  doc.descendants((node) => {
    if (!node.isTextblock) return title === null || length <= SHOWN;
    const said = oneLine(node.textBetween(0, node.content.size, " ", (leaf) => (leaf.type.name === "file" ? (leaf.attrs.name as string) : " ")));
    if (!said) return false;
    if (title === null && node.type.name === "heading") title = said;
    else if (length <= SHOWN) {
      lines.push(said);
      length += said.length + 1;
    }
    return false;
  });
  if (title === null && lines.length > 0) {
    title = cut(lines[0], LONGEST_LINE);
    const rest = lines[0].slice(title.length).trim();
    if (rest) lines[0] = rest;
    else lines.shift();
  }
  return { title: title ?? UNTITLED, words: cut(lines.join(" "), SHOWN) };
}

/** When a note was changed, as short as it can be said: the time today, then the day. */
export function changedWords(changed: string): string {
  const date = new Date(changed);
  const day = dayOf(date);
  return day === today() ? timeWords(date) : dayName(day);
}
