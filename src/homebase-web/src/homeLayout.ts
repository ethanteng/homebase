import type { PlacedWidget, WidgetSize } from "./homeApi";

/** Home's grid (docs/home.md, The grid): squares four across, or two where there isn't room for four. */
export const ROW = 172;
export const GAP = 16;
/** The narrowest the grid is with four across. */
export const WIDE = 640;

/** How many squares across and down each size is. */
export const SPAN: Record<WidgetSize, readonly [number, number]> = { small: [1, 1], medium: [2, 1], large: [2, 2] };

export interface Spot {
  row: number;
  column: number;
  across: number;
  down: number;
}

/** Where each widget goes: in order, each in the first gap it fits, so nothing's left open that something could fill. */
export function place(widgets: readonly Pick<PlacedWidget, "id" | "size">[], columns: number): { spots: Map<string, Spot>; rows: number } {
  const taken = new Set<number>();
  const spots = new Map<string, Spot>();
  let rows = 0;
  for (const { id, size } of widgets) {
    const [across, down] = SPAN[size];
    for (let at = 0; ; at++) {
      const row = Math.floor(at / columns);
      const column = at % columns;
      if (column + across > columns) continue;
      const squares = Array.from({ length: across * down }, (_, index) => (row + Math.floor(index / across)) * columns + column + (index % across));
      if (squares.some((square) => taken.has(square))) continue;
      for (const square of squares) taken.add(square);
      spots.set(id, { row, column, across, down });
      rows = Math.max(rows, row + down);
      break;
    }
  }
  return { spots, rows };
}

/** A spot in pixels, in a grid so wide. */
export function pixels(spot: Spot, columns: number, width: number) {
  const unit = (width + GAP) / columns;
  return {
    left: spot.column * unit,
    top: spot.row * (ROW + GAP),
    width: spot.across * unit - GAP,
    height: spot.down * (ROW + GAP) - GAP,
  };
}

/** The same as styles, which follow the grid as it gets wider or narrower. */
export function styles(spot: Spot, columns: number) {
  const { top, height } = pixels(spot, columns, 0);
  const unit = `(100% + ${GAP}px) / ${columns}`;
  return { left: `calc(${unit} * ${spot.column})`, top, width: `calc(${unit} * ${spot.across} - ${GAP}px)`, height };
}

/** One of them put where another is. */
export function moveTo(widgets: readonly PlacedWidget[], id: string, to: number): PlacedWidget[] {
  const moved = widgets.find((each) => each.id === id);
  if (!moved) return [...widgets];
  const rest = widgets.filter((each) => each !== moved);
  rest.splice(Math.max(0, Math.min(rest.length, to)), 0, moved);
  return rest;
}

/** What's on Home until somebody changes it: everything they have, fitted together without a gap where it can be. */
export function usual(has: (kind: string) => boolean): PlacedWidget[] {
  const everything: Pick<PlacedWidget, "kind" | "size">[] = [
    { kind: "date", size: "small" },
    { kind: "clock", size: "small" },
    { kind: "todos", size: "large" },
    { kind: "weather", size: "medium" },
    { kind: "events", size: "medium" },
    { kind: "mail", size: "large" },
    { kind: "chat", size: has("weather") && has("events") ? "medium" : "large" },
  ];
  return everything.filter((each) => has(each.kind)).map((each) => ({ ...each, id: each.kind, place: null, linc: null }));
}
