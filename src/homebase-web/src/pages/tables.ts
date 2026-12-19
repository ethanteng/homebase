import type { Node as PageNode } from "prosemirror-model";
import type { Transaction } from "prosemirror-state";
import { TableMap } from "prosemirror-tables";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";

// How the page editor draws a table: as wide as what's in it needs, scrolling sideways where there isn't the room, with
// the edges of its columns to drag. A table nobody has dragged is laid out by what's in it; once somebody has, every
// column is as wide as it was made, whatever the window.

/** As narrow and as wide as a column can be made, in pixels, and what one is that nobody has said, among some they have. */
const NARROWEST = 40;
export const WIDEST = 2000;
const UNSAID = 120;
/** How much of either side of a column's edge is on it, for the pointer. The table's own end has nothing after it. */
const BEFORE = 5;
const AFTER = 4;

/** How wide each of a table's columns has been made, or null for one that's laid out by what's in it. */
export function columnWidths(table: PageNode): number[] | null {
  const map = TableMap.get(table);
  const widths = Array.from({ length: map.width }, (_, column) => {
    const at = map.map[column];
    const said = at ? (table.nodeAt(at)?.attrs.colwidth as number[] | null) : null;
    return said?.[column - map.colCount(at)] || null;
  });
  return widths.some((width) => width !== null) ? widths.map((width) => width ?? UNSAID) : null;
}

/** Makes the columns of the table at `at` these widths, or has it laid out by what's in it again. */
export function setColumnWidths(tr: Transaction, at: number, table: PageNode, widths: number[] | null): Transaction {
  const map = TableMap.get(table);
  for (const cell of new Set(map.map)) {
    const { colspan } = table.nodeAt(cell)!.attrs as { colspan: number };
    const column = map.colCount(cell);
    tr.setNodeAttribute(at + 1 + cell, "colwidth", widths && widths.slice(column, column + colspan));
  }
  return tr;
}

/** A table, in a box to scroll it in, with the edge of the column that's pointed at. */
export class TableView implements NodeView {
  dom: HTMLElement;
  contentDOM: HTMLElement;
  private table = document.createElement("table");
  private columns = document.createElement("colgroup");
  private edge = document.createElement("div");
  private column = -1;
  private drawn = "";
  /** Lets go of an edge that's being dragged. */
  private drop: ((keep: boolean) => void) | null = null;

  constructor(
    private node: PageNode,
    private view: EditorView,
    private getPos: () => number | undefined,
    private canSize: () => boolean,
  ) {
    this.dom = document.createElement("div");
    this.dom.className = "page-table";
    this.contentDOM = document.createElement("tbody");
    this.table.append(this.columns, this.contentDOM);
    this.edge.className = "page-column-edge";
    this.edge.contentEditable = "false";
    this.edge.hidden = true;
    this.dom.append(this.table, this.edge);
    this.dom.addEventListener("pointermove", this.look);
    this.dom.addEventListener("pointerleave", () => {
      if (!this.drop) this.point(-1);
    });
    this.edge.addEventListener("pointerdown", this.grab);
    // Keeps the cursor where it is in the page.
    this.edge.addEventListener("mousedown", (event) => event.preventDefault());
    this.edge.addEventListener("dblclick", () => {
      this.point(-1);
      this.keep(null);
    });
    this.draw(columnWidths(node));
  }

  private draw(widths: number[] | null) {
    const now = widths?.join() ?? "";
    if (now === this.drawn) return;
    this.drawn = now;
    this.table.classList.toggle("sized", widths !== null);
    this.table.style.width = widths ? `${widths.reduce((total, width) => total + width, 0)}px` : "";
    this.columns.replaceChildren(
      ...(widths ?? []).map((width) => {
        const column = document.createElement("col");
        column.style.width = `${width}px`;
        return column;
      }),
    );
  }

  /** Where each column ends, across the window, by a cell that ends there. */
  private ends(): number[] {
    const { map, width, height } = TableMap.get(this.node);
    const start = this.getPos();
    if (start === undefined) return [];
    return Array.from({ length: width }, (_, column) => {
      let row = 0;
      if (column < width - 1) while (row < height - 1 && map[row * width + column] === map[row * width + column + 1]) row++;
      const cell = this.view.nodeDOM(start + 1 + map[row * width + column]);
      return cell instanceof HTMLElement ? cell.getBoundingClientRect().right : NaN;
    });
  }

  /** How wide each column is on the screen. */
  private measured(): number[] {
    const { left } = this.table.getBoundingClientRect();
    return this.ends().map((end, column, ends) => Math.max(1, Math.round(end - (column === 0 ? left : ends[column - 1]))));
  }

  private look = (event: PointerEvent) => {
    if (this.drop || event.buttons !== 0 || event.pointerType === "touch") return;
    if (!this.view.editable || !this.canSize()) return this.point(-1);
    const ends = this.ends();
    const last = ends.length - 1;
    this.point(
      ends.findIndex((end, column) => {
        const past = event.clientX - end;
        return column === last ? past >= -BEFORE - AFTER && past <= 0 : past >= -BEFORE && past <= AFTER;
      }),
      ends,
    );
  };

  /** Shows the edge of a column, or none. */
  private point(column: number, at?: number[]) {
    this.column = column;
    this.edge.hidden = column < 0;
    if (column < 0) return;
    const ends = at ?? this.ends();
    this.edge.classList.toggle("last", column === ends.length - 1);
    this.edge.style.left = `${ends[column] - this.dom.getBoundingClientRect().left + this.dom.scrollLeft}px`;
  }

  private grab = (event: PointerEvent) => {
    const { column } = this;
    if (event.button !== 0 || column < 0 || !this.view.editable || !this.canSize()) return;
    event.preventDefault();
    this.drop?.(false);
    // Every column stays as wide as it is now, but for the one that's dragged.
    const before = columnWidths(this.node) ?? this.measured();
    const from = event.clientX;
    let widths: number[] | null = null;
    const move = (moved: PointerEvent) => {
      const by = moved.clientX - from;
      if (widths === null && by === 0) return;
      widths = before.map((width, index) => Math.min(WIDEST, index === column ? Math.round(Math.max(NARROWEST, width + by)) : width));
      this.draw(widths);
      this.point(column);
    };
    const up = (released: PointerEvent) => {
      this.drop?.(true);
      // Still on the edge, for a second press of it.
      this.look(released);
    };
    const cancel = () => this.drop?.(false);
    const escape = (pressed: KeyboardEvent) => {
      if (pressed.key !== "Escape") return;
      pressed.preventDefault();
      pressed.stopPropagation();
      cancel();
    };
    window.addEventListener("pointermove", move);
    window.addEventListener("pointerup", up);
    window.addEventListener("pointercancel", cancel);
    window.addEventListener("keydown", escape, true);
    // So the pointer looks as it does on the edge for as long as it's held.
    this.edge.setPointerCapture?.(event.pointerId);
    this.drop = (keep) => {
      this.drop = null;
      window.removeEventListener("pointermove", move);
      window.removeEventListener("pointerup", up);
      window.removeEventListener("pointercancel", cancel);
      window.removeEventListener("keydown", escape, true);
      if (keep && widths) this.keep(widths);
      // As the page has it, whether or not it took that.
      this.draw(columnWidths(this.node));
      this.point(-1);
    };
  };

  private keep(widths: number[] | null) {
    const at = this.getPos();
    if (at === undefined || !this.view.editable || !this.canSize() || (widths === null && columnWidths(this.node) === null)) return;
    this.view.dispatch(setColumnWidths(this.view.state.tr, at, this.node, widths));
  }

  update(node: PageNode): boolean {
    if (node.type !== this.node.type) return false;
    // A drag previews widths taken from the old table. Discard it if a new table arrives, even
    // when it has the same number of columns, so a release cannot undo somebody else’s changes.
    const changed = !node.eq(this.node);
    this.node = node;
    if (this.drop && changed) this.drop(false);
    if (!this.drop) this.draw(columnWidths(node));
    return true;
  }
  stopEvent(event: Event): boolean {
    return event.target === this.edge;
  }
  ignoreMutation(mutation: ViewMutationRecord): boolean {
    return mutation.type !== "selection" && !this.contentDOM.contains(mutation.target);
  }
  destroy(): void {
    this.drop?.(false);
  }
}

/** As long as a word can be, in letters, before it's broken to fit: an address, usually. */
const LONGEST_WORD = 24;

/**
 * What a cell needs at the least, where nobody has said how wide its column is, so that a column of sentences isn't a word
 * wide and a page long beside the others: how many letters across, which is all of a few words, and more for a paragraph
 * than a phrase; and whether it has a word too long to be let be.
 */
export function roomFor(cell: PageNode): { letters: number; breaks: boolean } {
  let longest = 0;
  let word = 0;
  cell.descendants((node) => {
    if (!node.isTextblock) return true;
    longest = Math.max(longest, node.content.size);
    for (const one of node.textContent.split(/\s+/)) word = Math.max(word, one.length);
    return false;
  });
  const breaks = word > LONGEST_WORD;
  return { letters: Math.min(longest, breaks ? LONGEST_WORD : Math.max(12, Math.min(18, Math.round(longest / 6)))), breaks };
}

/** A cell, with room for what's in it to be read, however many columns there are. */
export class CellView implements NodeView {
  dom: HTMLTableCellElement;
  contentDOM: HTMLElement;
  constructor(private node: PageNode) {
    this.dom = document.createElement(node.type.name === "table_header" ? "th" : "td");
    this.contentDOM = this.dom;
    this.draw();
  }
  private draw() {
    const { colspan, rowspan, colwidth } = this.node.attrs as { colspan: number; rowspan: number; colwidth: number[] | null };
    if (this.dom.colSpan !== colspan) this.dom.colSpan = colspan;
    if (this.dom.rowSpan !== rowspan) this.dom.rowSpan = rowspan;
    const { letters, breaks } = colwidth || colspan > 1 ? { letters: 0, breaks: false } : roomFor(this.node);
    // A letter is narrower than the zero that ch goes by, most of the time. And what's around them: the cell's padding and its border.
    this.dom.style.minWidth = letters > 0 ? `calc(${letters} * 0.85ch + 22px)` : "";
    this.dom.style.overflowWrap = breaks ? "anywhere" : "";
  }
  update(node: PageNode): boolean {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.draw();
    return true;
  }
  ignoreMutation(mutation: ViewMutationRecord): boolean {
    // How it's drawn is this view's own doing.
    return mutation.type === "attributes" && mutation.target === this.dom;
  }
}
