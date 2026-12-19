import type { Node as PageNode } from "prosemirror-model";
import { Decoration } from "prosemirror-view";
import type { AppDiff, DiffLine } from "../appsApi";

// What an app changed in a note, marked in the note itself: what it put in, where it is, and what it took out, where that
// was. The host says which lines (Homebase.Core/Notes/NoteDiff), counted as they are here; a line that doesn't say what the
// host thought it did is left alone, since the note has been changed since.

const PICTURE = "\ufffc";

/** A line's words, a character at a time, and where in the page each is. */
function characters(line: PageNode, start: number): { text: string; from: number[]; to: number[] } {
  let text = "";
  const from: number[] = [];
  const to: number[] = [];
  const add = (words: string, at: number, size: number | null) => {
    for (let index = 0; index < words.length; index++) {
      from.push(size === null ? at + index : at);
      to.push(size === null ? at + index + 1 : at + size);
    }
    text += words;
  };
  line.forEach((node, offset) => {
    const at = start + offset;
    if (node.isText) add(node.text ?? "", at, null);
    else if (node.type.name === "file") add(node.attrs.name as string, at, node.nodeSize);
    else add(node.type.name === "image" ? PICTURE : "\n", at, node.nodeSize);
  });
  return { text, from, to };
}

const blank = (character: string | undefined) => character !== undefined && /\s/.test(character);

const gone = (words: string, whole: boolean) => () => {
  const said = document.createElement("del");
  said.className = "by-app-gone";
  said.textContent = words.replaceAll(PICTURE, "");
  if (!whole) return said;
  const line = document.createElement("p");
  line.className = "by-app-line";
  line.append(said);
  return line;
};

function inLine(line: DiffLine, node: PageNode, pos: number): Decoration[] {
  const start = pos + 1;
  if (line.marked) return node.content.size > 0 ? [Decoration.inline(start, start + node.content.size, { class: "by-app-new" })] : [];
  const { text, from, to } = characters(node, start);
  const marks: Decoration[] = [];
  let at = 0;
  for (const { text: words, op } of line.words) {
    if (op === "-") {
      if (words.trim()) marks.push(Decoration.widget(at < from.length ? from[at] : start + node.content.size, gone(words, false), { side: -1, ignoreSelection: true }));
      continue;
    }
    let first = -1;
    let last = -1;
    for (const character of words) {
      // The page as it's shown has fewer spaces in it than the page as it's written.
      if (blank(character)) {
        if (blank(text[at])) {
          if (first < 0) first = at;
          last = at++;
        }
        continue;
      }
      while (blank(text[at])) at++;
      if (text[at] !== character) return [];
      if (first < 0) first = at;
      last = at++;
    }
    if (op === "+" && first >= 0) marks.push(Decoration.inline(from[first], to[last], { class: "by-app-new" }));
  }
  return marks;
}

export function changedMarks(doc: PageNode, diff: AppDiff): Decoration[] {
  const lines: { node: PageNode; pos: number }[] = [];
  doc.descendants((node, pos) => {
    if (node.isTextblock) lines.push({ node, pos });
    return !node.isTextblock;
  });
  return diff.lines.flatMap((line, index) => {
    const here = lines[line.at];
    if (!line.gone) return here ? inLine(line, here.node, here.pos) : [];
    const words = line.words.map(({ text }) => text).join("");
    return [Decoration.widget(here ? here.pos : doc.content.size, gone(words, true), { side: -1, ignoreSelection: true, key: `gone ${index} ${words}` })];
  });
}
