import { Fragment, Slice } from "prosemirror-model";
import type { Node as PageNode } from "prosemirror-model";
import type { EditorState, Transaction } from "prosemirror-state";
import { Mapping } from "prosemirror-transform";
import { pageSchema } from "./schema";

// What changed in a page elsewhere, made to the page somebody has open (docs/notes.md, While the note is
// open elsewhere): a line ticked on a phone, say, while they're in the middle of a sentence on another.
// It's worked out as small a change as it can be, so the cursor stays where it is and nothing typed since
// is touched. Where both changed the same words, what's typed here stays.

/** One thing that's different, by its place in the page it was before. */
interface Change {
  from: number;
  to: number;
  /** Where it starts and ends for anything typed there to count as typed in it: all of a line's words, for a few of them. */
  within: [number, number];
  /** What goes in place of that, or null where only a node's own attributes changed. */
  content: Fragment | null;
  before: PageNode | null;
  after: PageNode | null;
}

/** More pairs than this aren't compared one with another: the part they're in is replaced whole. */
const MOST_COMPARED = 250_000;

/** What two nodes have to share to be the same one, changed: their kind, and for a line what it says. */
function likeness(node: PageNode): string {
  const words = node.type === pageSchema.nodes.list_item ? (node.firstChild?.textContent ?? "") : node.isTextblock ? node.textContent : "";
  return `${node.type.name}\n${words}`;
}

/** Which of some nodes are which of some others, in order: the longest run of them that's the same in both. */
function pairs(a: PageNode[], b: PageNode[]): [number, number][] {
  if (a.length * b.length > MOST_COMPARED) return [];
  const as = a.map(likeness);
  const bs = b.map(likeness);
  const longest = Array.from({ length: a.length + 1 }, () => new Uint32Array(b.length + 1));
  for (let i = a.length - 1; i >= 0; i--)
    for (let j = b.length - 1; j >= 0; j--)
      longest[i][j] = as[i] === bs[j] ? longest[i + 1][j + 1] + 1 : Math.max(longest[i + 1][j], longest[i][j + 1]);
  const found: [number, number][] = [];
  for (let i = 0, j = 0; i < a.length && j < b.length; )
    if (as[i] === bs[j]) found.push([i++, j++]);
    else if (longest[i + 1][j] >= longest[i][j + 1]) i++;
    else j++;
  return found;
}

/** Whether two values of an attribute are the same: some are lists, as how wide a cell's columns are is. */
const same = (a: unknown, b: unknown) => a === b || JSON.stringify(a) === JSON.stringify(b);

const childrenOf = (node: PageNode) => Array.from({ length: node.childCount }, (_, index) => node.child(index));

/** Everything that's different between a node and what it became, in order, from where the node's content starts. */
function compare(a: PageNode, b: PageNode, at: number, found: Change[]): void {
  if (a.content.eq(b.content)) return;
  if (a.inlineContent) {
    const start = a.content.findDiffStart(b.content);
    const end = a.content.findDiffEnd(b.content);
    if (start === null || !end) return;
    // Where what's different repeats what's beside it, the two ends can pass each other.
    const overlap = Math.max(0, start - Math.min(end.a, end.b));
    found.push({
      from: at + start,
      to: at + end.a + overlap,
      within: [at, at + a.content.size],
      content: b.content.cut(start, end.b + overlap),
      before: null,
      after: null,
    });
    return;
  }

  const before = childrenOf(a);
  const after = childrenOf(b);
  let start = 0;
  while (start < before.length && start < after.length && before[start].eq(after[start])) at += before[start++].nodeSize;
  let left = before.length;
  let right = after.length;
  while (left > start && right > start && before[left - 1].eq(after[right - 1])) {
    left--;
    right--;
  }
  const olds = before.slice(start, left);
  const news = after.slice(start, right);

  const replace = (size: number, content: Fragment) =>
    found.push({ from: at, to: at + size, within: [at, at + size], content, before: null, after: null });
  const pair = (old: PageNode, now: PageNode) => {
    if (old.type !== now.type) {
      replace(old.nodeSize, Fragment.from(now));
      return;
    }
    if (!old.sameMarkup(now))
      found.push({ from: at, to: at + old.nodeSize, within: [at, at + old.nodeSize], content: null, before: old, after: now });
    if (!old.isLeaf) compare(old, now, at + 1, found);
  };
  const run = (some: PageNode[], others: PageNode[]) => {
    if (some.length === others.length)
      some.forEach((old, index) => {
        pair(old, others[index]);
        at += old.nodeSize;
      });
    else {
      const size = some.reduce((total, old) => total + old.nodeSize, 0);
      replace(size, Fragment.fromArray(others));
      at += size;
    }
  };
  let i = 0;
  let j = 0;
  for (const [old, now] of pairs(olds, news)) {
    run(olds.slice(i, old), news.slice(j, now));
    pair(olds[old], news[now]);
    at += olds[old].nodeSize;
    i = old + 1;
    j = now + 1;
  }
  run(olds.slice(i), news.slice(j));
}

/**
 * The page open here with what's changed elsewhere brought into it.
 *
 * @param before The page both started from.
 * @param after What it became elsewhere.
 * @param since What's been done here since `before`, or null when nothing has.
 */
export function bring(state: EditorState, before: PageNode, after: PageNode, since: Mapping | null): Transaction {
  const changes: Change[] = [];
  compare(before, after, 0, changes);
  const here = since ?? new Mapping();
  const { tr, doc } = state;
  // Lines added elsewhere with nowhere left to go, which are put at the end rather than lost.
  const homeless: PageNode[] = [];

  // From the last of them to the first, so each is still where it was found.
  for (const change of changes.reverse()) {
    if (change.content === null) {
      const at = here.mapResult(change.from, 1);
      const now = at.deletedAfter ? null : tr.doc.nodeAt(at.pos);
      if (!now || !change.before || !change.after || now.type !== change.before.type) continue;
      const attrs: Record<string, unknown> = { ...now.attrs };
      // Whatever was changed here too is left as it is here.
      for (const name of Object.keys(attrs))
        if (!same(change.before.attrs[name], change.after.attrs[name]) && same(now.attrs[name], change.before.attrs[name]))
          attrs[name] = change.after.attrs[name];
      if (now.type === pageSchema.nodes.list_item && attrs.checked !== true) attrs.done = null;
      tr.setNodeMarkup(at.pos, undefined, attrs, now.marks);
      continue;
    }
    // Typed in here meanwhile: what's here stays.
    const [start, end] = change.within;
    if (start < end) {
      // At either end of a line's words is in them. At either end of a line is beside it.
      const out = before.resolve(start).parent.inlineContent ? -1 : 1;
      const now = [here.map(start, out), here.map(end, -out)];
      if (now[0] > now[1] || !doc.slice(now[0], now[1]).eq(before.slice(start, end))) continue;
    }
    if (change.from === change.to) {
      const at = here.mapResult(change.from, 1);
      const where = tr.doc.resolve(at.pos);
      if (!at.deletedAcross && where.parent.canReplace(where.index(), where.index(), change.content)) tr.insert(at.pos, change.content);
      else if (!where.parent.inlineContent || !change.content.firstChild?.isInline) homeless.unshift(...change.content.content);
      continue;
    }
    const from = here.map(change.from, 1);
    const to = here.map(change.to, -1);
    tr.replace(from, to, change.content.size > 0 ? new Slice(change.content, 0, 0) : Slice.empty);
  }

  const lines = homeless.filter((node) => node.type === pageSchema.nodes.list_item);
  const rest = homeless.filter((node) => node.isBlock && pageSchema.nodes.doc.contentMatch.matchType(node.type));
  if (lines.length > 0) rest.push(pageSchema.nodes.bullet_list.create(null, lines));
  if (rest.length > 0) tr.insert(tr.doc.content.size, rest);
  return tr;
}
