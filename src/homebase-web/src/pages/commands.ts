import { TextSelection } from "prosemirror-state";
import type { Command, EditorState, Plugin, Transaction } from "prosemirror-state";
import type { Node as PageNode, NodeType } from "prosemirror-model";
import { baseKeymap, chainCommands, toggleMark } from "prosemirror-commands";
import { gapCursor } from "prosemirror-gapcursor";
import { history, redo, undo } from "prosemirror-history";
import { keymap } from "prosemirror-keymap";
import { liftListItem, sinkListItem, splitListItem, wrapInList } from "prosemirror-schema-list";
import { goToNextCell, tableEditing } from "prosemirror-tables";
import { pageSchema } from "./schema";

// What the keys and buttons of the page editor do.

const { nodes, marks } = pageSchema;

/** Where the cursor is in a list item, and that item. */
export function itemAround(state: EditorState): PageNode | null {
  const { $from } = state.selection;
  for (let depth = $from.depth; depth > 0; depth--) if ($from.node(depth).type === nodes.list_item) return $from.node(depth);
  return null;
}

export function within(state: EditorState, type: NodeType): boolean {
  const { $from } = state.selection;
  for (let depth = $from.depth; depth >= 0; depth--) if ($from.node(depth).type === type) return true;
  return false;
}

/**
 * A new item after a checklist item is on the checklist too, not yet ticked and for no day. Where the
 * cursor was ahead of its words, the new one is the empty one above: the words keep their tick and day.
 */
const splitItem: Command = (state, dispatch) => {
  const item = itemAround(state);
  if (!item || item.attrs.checked === null) return splitListItem(nodes.list_item)(state, dispatch);
  const { $from, empty } = state.selection;
  const ahead = empty && $from.parentOffset === 0 && $from.parent.content.size > 0 && $from.index(-1) === 0;
  return splitListItem(nodes.list_item, ahead ? item.attrs : { checked: false })(
    state,
    dispatch &&
      ((tr) => {
        if (ahead) tr.setNodeMarkup($from.before(-1), undefined, { checked: false });
        dispatch(tr);
      }),
  );
};

/** Makes the items around the cursor checklist items, or ordinary ones again, which have no day. */
export const toggleChecklist: Command = (state, dispatch) => {
  const { from, to } = state.selection;
  const items: { at: number; node: PageNode }[] = [];
  state.doc.nodesBetween(from, to, (node, at) => {
    // Those whose own words are picked, and not one that only has them somewhere under it.
    if (node.type === nodes.list_item && from <= at + 1 + node.firstChild!.nodeSize && to >= at + 1) items.push({ at, node });
  });
  if (items.length === 0) return false;
  if (dispatch) {
    const checked = items.every((item) => item.node.attrs.checked === null) ? false : null;
    const tr = state.tr;
    for (const item of items) tr.setNodeMarkup(item.at, undefined, { checked });
    dispatch(tr);
  }
  return true;
};

/** Starts a checklist at the cursor, or takes the items there on and off it. */
export const checklist: Command = (state, dispatch) => {
  if (itemAround(state)) return toggleChecklist(state, dispatch);
  let tr: Transaction | null = null;
  wrapInList(nodes.bullet_list)(state, (made) => (tr = made));
  if (!tr) return false;
  // Both as one thing done, and one to undo.
  toggleChecklist(state.apply(tr), (then) => {
    for (const step of then.steps) tr!.step(step);
  });
  dispatch?.(tr);
  return true;
};

/** Starts a bulleted list at the cursor, makes a checklist there one, or takes the item out of its list. */
export const bullets: Command = (state, dispatch) => {
  const item = itemAround(state);
  if (!item) return wrapInList(nodes.bullet_list)(state, dispatch);
  return (item.attrs.checked === null ? liftListItem(nodes.list_item) : toggleChecklist)(state, dispatch);
};

/** Every key the editor has, and undoing. */
export const editing: Plugin[] = [
  history(),
  keymap({
    "Mod-z": undo,
    "Shift-Mod-z": redo,
    "Mod-y": redo,
    "Mod-b": toggleMark(marks.strong),
    "Mod-i": toggleMark(marks.em),
    "Mod-u": toggleMark(marks.underline),
    "Mod-`": toggleMark(marks.code),
    Enter: splitItem,
    "Shift-Enter": (state, dispatch) => {
      if (dispatch) dispatch(state.tr.replaceSelectionWith(nodes.hard_break.create()).scrollIntoView());
      return true;
    },
    Tab: chainCommands(goToNextCell(1), sinkListItem(nodes.list_item)),
    "Shift-Tab": chainCommands(goToNextCell(-1), liftListItem(nodes.list_item)),
  }),
  keymap(baseKeymap),
  tableEditing(),
  gapCursor(),
];

/** The cursor at the end of the page's first line: where a new note is started, and one somebody has just made goes on. */
export function atTitle(state: EditorState) {
  const end = state.doc.firstChild ? state.doc.firstChild.nodeSize - 1 : 0;
  return state.tr.setSelection(TextSelection.near(state.doc.resolve(end), -1));
}
