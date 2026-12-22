import { useCallback, useEffect, useRef, useState } from "react";
import type { PointerEvent as Press, RefObject } from "react";
import type { PlacedWidget } from "./homeApi";
import { GAP, moveTo, pixels, place, ROW } from "./homeLayout";

/** How far a press goes before it's a drag, and how long a finger rests before it is one rather than the page scrolling. */
const FAR = 5;
const REST = 220;
/** How near the window's top or bottom starts the page scrolling, and how fast it goes. */
const EDGE = 70;
const SPEED = 12;
/** How long the one let go of takes to settle where it goes, as in styles.css. */
const SETTLE = 240;

interface Hold {
  kind: string;
  pointer: number;
  /** Where on it it's held. */
  dx: number;
  dy: number;
  from: [number, number];
  at: [number, number];
  /** Whether it can be dragged yet: at once by a mouse, and once a finger has rested on it. */
  ready: boolean;
  resting: number;
  moved: boolean;
  /** What was on Home before, and with it added when it's come from the side. */
  before: PlacedWidget[];
  first: PlacedWidget[];
  over: string | null;
  /** The square it was over when the rest last made way. */
  square: string | null;
  out: boolean;
  frame: number;
}

export interface Held {
  kind: string;
  left: number;
  top: number;
  /** Over the side, where letting go takes it off Home. */
  out: boolean;
}

/**
 * Dragging widgets about Home, and between it and the side (docs/home.md, Editing). The rest make way as one's held over
 * them, always from how they were when it was picked up, so those only passed over go back to where they were. Escape puts
 * everything back.
 */
export function useGridDrag({
  items,
  columns,
  grid,
  side,
  setItems,
  onDrop,
}: {
  items: readonly PlacedWidget[];
  columns: number;
  grid: RefObject<HTMLElement | null>;
  side: RefObject<HTMLElement | null>;
  setItems: (items: PlacedWidget[]) => void;
  /** After one has been put somewhere, or taken off. */
  onDrop: (items: PlacedWidget[]) => void;
}) {
  const [held, setHeld] = useState<Held | null>(null);
  // The page keeps them in the order they were in until it's over: moving what a finger is on would let go of it.
  const [frozen, setFrozen] = useState<readonly string[] | null>(null);
  const hold = useRef<Hold | null>(null);
  const thawing = useRef(0);
  const dragged = useRef(false);
  const latest = useRef({ items, columns, setItems, onDrop });
  latest.current = { items, columns, setItems, onDrop };

  const follow = useCallback(() => {
    const h = hold.current;
    if (!h?.moved || !grid.current) return;
    const { columns, setItems } = latest.current;
    const box = grid.current.getBoundingClientRect();
    const [clientX, clientY] = h.at;
    const x = clientX - box.left;
    const y = clientY - box.top;
    const beside = side.current?.getBoundingClientRect();
    h.out = !!beside && clientX >= beside.left && clientX <= beside.right && clientY >= beside.top && clientY <= beside.bottom;
    if (!h.out) {
      const now = latest.current.items;
      const { spots, rows } = place(now, columns);
      const under = now.find(({ kind }) => {
        const { left, top, width, height } = pixels(spots.get(kind)!, columns, box.width);
        return x >= left && x <= left + width && y >= top && y <= top + height;
      })?.kind;
      // Under all of them is last.
      const below = y > pixels({ row: rows, column: 0, across: 1, down: 1 }, columns, box.width).top;
      const over = below ? "" : under;
      // Making way can put another under it. Until it's moved on to another square that's not a wish to go there, or the
      // rest would change places back and forth at the least movement.
      const square = `${Math.floor((x * columns) / (box.width + GAP))} ${Math.floor(y / (ROW + GAP))}`;
      if (square === h.square && !below) h.over = null;
      else if (over === h.kind) h.over = null;
      else if (over !== undefined && over !== h.over) {
        h.over = over;
        h.square = square;
        const next = moveTo(h.first, h.kind, over === "" ? h.first.length : h.first.findIndex((each) => each.kind === over));
        latest.current.items = next;
        setItems(next);
      }
    }
    setHeld({ kind: h.kind, left: x - h.dx, top: y - h.dy, out: h.out });
  }, [grid, side]);

  const finish = useCallback((put: boolean) => {
    const h = hold.current;
    if (!h) return;
    hold.current = null;
    window.clearTimeout(h.resting);
    window.cancelAnimationFrame(h.frame);
    if (!h.moved) return;
    dragged.current = true;
    window.setTimeout(() => (dragged.current = false), 0);
    const { items, setItems, onDrop } = latest.current;
    const next = !put ? h.before : h.out ? items.filter((each) => each.kind !== h.kind) : [...items];
    latest.current.items = next;
    setHeld(null);
    setItems(next);
    if (put) onDrop(next);
    thawing.current = window.setTimeout(() => setFrozen(null), SETTLE);
  }, []);

  useEffect(() => {
    const move = (event: PointerEvent) => {
      const h = hold.current;
      if (!h || event.pointerId !== h.pointer) return;
      h.at = [event.clientX, event.clientY];
      const far = Math.hypot(h.at[0] - h.from[0], h.at[1] - h.from[1]);
      if (!h.ready) {
        // A finger that moves off before it has rested is scrolling.
        if (far > FAR * 2) finish(false);
        return;
      }
      if (!h.moved) {
        if (far < FAR) return;
        h.moved = true;
        window.clearTimeout(thawing.current);
        setFrozen(h.first.map((each) => each.kind));
        if (h.first.length !== h.before.length) {
          latest.current.items = h.first;
          latest.current.setItems(h.first);
        }
        const scroll = () => {
          if (hold.current !== h) return;
          const step = h.at[1] < EDGE ? -SPEED : h.at[1] > window.innerHeight - EDGE ? SPEED : 0;
          if (step !== 0) {
            const before = window.scrollY;
            window.scrollBy(0, step);
            if (window.scrollY !== before) follow();
          }
          h.frame = window.requestAnimationFrame(scroll);
        };
        h.frame = window.requestAnimationFrame(scroll);
      }
      follow();
    };
    const up = (event: PointerEvent) => {
      if (event.pointerId === hold.current?.pointer) finish(true);
    };
    const cancel = (event: PointerEvent) => {
      if (event.pointerId === hold.current?.pointer) finish(false);
    };
    const key = (event: KeyboardEvent) => {
      if (event.key !== "Escape" || !hold.current) return;
      event.preventDefault();
      finish(false);
    };
    // Once it's being dragged, a finger doesn't scroll the page as well.
    const touch = (event: TouchEvent) => {
      if (hold.current?.ready && event.cancelable) event.preventDefault();
    };
    window.addEventListener("pointermove", move);
    window.addEventListener("pointerup", up);
    window.addEventListener("pointercancel", cancel);
    window.addEventListener("keydown", key);
    window.addEventListener("touchmove", touch, { passive: false });
    return () => {
      window.removeEventListener("pointermove", move);
      window.removeEventListener("pointerup", up);
      window.removeEventListener("pointercancel", cancel);
      window.removeEventListener("keydown", key);
      window.removeEventListener("touchmove", touch);
      finish(false);
      window.clearTimeout(thawing.current);
    };
  }, [finish, follow]);

  /** Picks one up: one on Home, or from the side, as it would be added. */
  const grab = (event: Press, widget: PlacedWidget, fresh = false) => {
    if (event.button !== 0 || hold.current || !grid.current) return;
    const box = grid.current.getBoundingClientRect();
    const { items, columns } = latest.current;
    const spot = place(items, columns).spots.get(widget.kind);
    const from = spot && pixels(spot, columns, box.width);
    const quick = event.pointerType !== "touch";
    const h: Hold = {
      kind: widget.kind,
      pointer: event.pointerId,
      dx: from ? event.clientX - box.left - from.left : 60,
      dy: from ? event.clientY - box.top - from.top : 40,
      from: [event.clientX, event.clientY],
      at: [event.clientX, event.clientY],
      ready: quick,
      resting: quick ? 0 : window.setTimeout(() => (h.ready = true), REST),
      moved: false,
      before: [...items],
      first: fresh ? [...items, widget] : [...items],
      over: null,
      square: null,
      out: fresh,
      frame: 0,
    };
    hold.current = h;
  };

  /** Whether a click is only the end of a drag. */
  const wasDragged = () => dragged.current;

  return { held, frozen, grab, wasDragged };
}
