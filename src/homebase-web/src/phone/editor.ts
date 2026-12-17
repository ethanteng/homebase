import { lift, setBlockType, toggleMark, wrapIn } from "prosemirror-commands";
import { redo, redoDepth, undo, undoDepth } from "prosemirror-history";
import type { Node as PageNode } from "prosemirror-model";
import { liftListItem, sinkListItem, wrapInList } from "prosemirror-schema-list";
import type { Command, EditorState } from "prosemirror-state";
import { chosenOver } from "../days";
import type { When } from "../days";
import { noteWords } from "../noteWords";
import { bullets, checklist, itemAround, within } from "../pages/commands";
import { pageSchema } from "../pages/schema";
import type { Sitting } from "../pages/sitting";
import { allowedLink } from "../pages/urls";
import { whenOf } from "../pages/views";

// What the iPhone app's own buttons do in a note, and what it's told about one to draw them by.

const { nodes, marks } = pageSchema;

const level = (state: EditorState): number => {
  const { parent } = state.selection.$from;
  return parent.type === nodes.heading ? (parent.attrs.level as number) : 0;
};
const inList = (state: EditorState, type: typeof nodes.bullet_list) => {
  const { $from } = state.selection;
  for (let depth = $from.depth; depth > 0; depth--) if ($from.node(depth).type === nodes.list_item) return $from.node(depth - 1).type === type;
  return false;
};
const marked = (type: typeof marks.strong) => (state: EditorState) => {
  const { from, $from, to, empty } = state.selection;
  return empty ? !!type.isInSet(state.storedMarks ?? $from.marks()) : state.doc.rangeHasMark(from, to, type);
};
const heading = (to: number): Tool => ({ run: setBlockType(nodes.heading, { level: to }), on: (state) => level(state) === to });

interface Tool {
  run: Command;
  /** Whether it already is so where the cursor is. */
  on?: (state: EditorState) => boolean;
  /** Whether there's anything for it to do. */
  can?: (state: EditorState) => boolean;
}

/** Each of the app's buttons, by the name it calls it. */
export const TOOLS: Record<string, Tool> = {
  title: heading(1),
  heading: heading(2),
  subheading: heading(3),
  body: { run: setBlockType(nodes.paragraph), on: (state) => state.selection.$from.parent.type === nodes.paragraph },
  bold: { run: toggleMark(marks.strong), on: marked(marks.strong) },
  italic: { run: toggleMark(marks.em), on: marked(marks.em) },
  underline: { run: toggleMark(marks.underline), on: marked(marks.underline) },
  checklist: { run: checklist, on: (state) => (itemAround(state)?.attrs.checked ?? null) !== null },
  bullets: { run: bullets, on: (state) => inList(state, nodes.bullet_list) && itemAround(state)?.attrs.checked === null },
  numbers: {
    run: (state, dispatch) => (inList(state, nodes.ordered_list) ? liftListItem(nodes.list_item) : wrapInList(nodes.ordered_list))(state, dispatch),
    on: (state) => inList(state, nodes.ordered_list),
  },
  indent: { run: sinkListItem(nodes.list_item), can: (state) => sinkListItem(nodes.list_item)(state) },
  outdent: { run: liftListItem(nodes.list_item), can: (state) => itemAround(state) !== null },
  quote: {
    run: (state, dispatch) => (within(state, nodes.blockquote) ? lift : wrapIn(nodes.blockquote))(state, dispatch),
    on: (state) => within(state, nodes.blockquote),
  },
  undo: { run: undo, can: (state) => undoDepth(state) > 0 },
  redo: { run: redo, can: (state) => redoDepth(state) > 0 },
};

interface Linked {
  from: number;
  to: number;
  href: string;
}

/** The link in what's picked, or the whole of the one the cursor is in or beside, as it's put on a phone. */
function linkHere(state: EditorState): Linked | null {
  const { from, to, empty, $from } = state.selection;
  const of = (node: PageNode | null | undefined) => (node ? marks.link.isInSet(node.marks) : undefined);
  if (!empty) {
    let href: string | null = null;
    state.doc.nodesBetween(from, to, (node) => {
      href ??= (of(node)?.attrs.href as string | undefined) ?? null;
    });
    return href === null ? null : { from, to, href };
  }
  const mark = of($from.nodeBefore) ?? of($from.nodeAfter);
  if (!mark) return null;
  // Part of one can be bold, say, which makes it more than one piece of text.
  const { parent } = $from;
  const pieces: { start: number; end: number; its: boolean }[] = [];
  parent.forEach((node, offset) => pieces.push({ start: offset, end: offset + node.nodeSize, its: mark.isInSet(node.marks) }));
  const at = pieces.findIndex((piece) => piece.its && piece.start <= $from.parentOffset && piece.end >= $from.parentOffset);
  let first = at;
  let last = at;
  while (pieces[first - 1]?.its) first--;
  while (pieces[last + 1]?.its) last++;
  return { from: $from.start() + pieces[first].start, to: $from.start() + pieces[last].end, href: mark.attrs.href as string };
}

/** Links what's picked to an address, changes the link the cursor is in, or puts the address in as one. Null takes a link off. */
export function linkTo(address: string | null): Command {
  return (state, dispatch) => {
    const { empty } = state.selection;
    const here = linkHere(state);
    const { from, to } = (empty && here) || state.selection;
    if (address === null) {
      dispatch?.(state.tr.removeMark(from, to, marks.link));
      return true;
    }
    const typed = address.trim();
    // As somebody types one on a phone, without saying how it's reached.
    const href = allowedLink(/^(https?:|mailto:|tel:)/i.test(typed) ? typed : typed.includes("@") ? `mailto:${typed}` : `https://${typed}`);
    if (!typed || href === null) return false;
    const mark = marks.link.create({ href });
    dispatch?.(empty && !here ? state.tr.insert(from, pageSchema.text(typed, [mark])) : state.tr.addMark(from, to, mark));
    return true;
  };
}

/** Says when a checklist line is for, as somebody has chosen from what they were shown. */
export const setWhen = (at: number, shown: When, chosen: When): Command => (state, dispatch) => {
  const line: PageNode | null = state.doc.nodeAt(at);
  if (line?.type !== nodes.list_item || line.attrs.checked === null) return false;
  const when = chosenOver(whenOf(line), shown, chosen);
  // Where it was among one day's says nothing of where it is among another's.
  const order = line.attrs.day === when.day ? (line.attrs.order as string | null) : null;
  dispatch?.(state.tr.setNodeMarkup(at, undefined, { ...line.attrs, ...when, order }));
  return true;
};

/** An open note as the app draws its bars by it. */
export function reported(sitting: Sitting) {
  const { state, trouble } = sitting;
  const on: string[] = [];
  const can: string[] = [];
  if (state && sitting.editing)
    for (const [name, tool] of Object.entries(TOOLS)) {
      if (tool.on?.(state)) on.push(name);
      if (tool.can?.(state)) can.push(name);
    }
  return {
    path: sitting.path,
    ready: state !== null,
    failure: sitting.failure,
    page: sitting.kind,
    favorite: sitting.favorite,
    editable: sitting.editable,
    editing: sitting.editing,
    locked: sitting.locked,
    late: sitting.late,
    trouble: trouble?.kind ?? null,
    pictures: sitting.holdsPictures,
    on,
    can,
    link: (state && sitting.editing && linkHere(state)?.href) || null,
    ...(state ? noteWords(state.doc) : { title: "", words: "" }),
  };
}
