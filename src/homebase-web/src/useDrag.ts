import { useCallback, useEffect, useRef, useState } from "react";
import type { KeyboardEvent, PointerEvent as ReactPointerEvent } from "react";

/** Where something being dragged would go: ahead of something or after it. */
export interface Over {
  key: string;
  after: boolean;
}

/** How near the top or the foot of the window starts it scrolling, and how far each time. */
const EDGE = 70;
const STEP = 12;

/**
 * Putting things in order by hand. Each has `data-drag` with its kind and its key, and a handle in it to drag
 * it by, or to move it with the arrow keys. It follows the pointer, and a line shows where it would go; let
 * go of anywhere else, or with Escape, it's where it was.
 *
 * @param kind What these are, so that nothing goes among things of another kind.
 * @param onDrop Puts one where it's been let go of.
 */
export function useDrag(kind: string, onDrop: (key: string, over: Over) => void) {
  const [held, setHeld] = useState<{ key: string; by: number } | null>(null);
  const [over, setOver] = useState<Over | null>(null);
  const drop = useRef(onDrop);
  drop.current = onDrop;
  const stop = useRef<(() => void) | null>(null);
  useEffect(() => () => stop.current?.(), []);

  const grab = useCallback(
    (key: string, event: ReactPointerEvent) => {
      if (event.button !== 0) return;
      event.preventDefault();
      stop.current?.();
      const start = event.clientY + window.scrollY;
      let at = { x: event.clientX, y: event.clientY };
      let where: Over | null = null;

      const look = () => {
        setHeld({ key, by: at.y + window.scrollY - start });
        const under = document.elementFromPoint(at.x, at.y)?.closest<HTMLElement>(`[data-drag^="${kind}:"]`);
        const other = under?.dataset.drag?.slice(kind.length + 1);
        if (under && other !== undefined && other !== key) {
          const { top, height } = under.getBoundingClientRect();
          where = { key: other, after: at.y > top + height / 2 };
        } else if (!under) where = null;
        setOver(where);
      };
      const move = (moved: PointerEvent) => {
        at = { x: moved.clientX, y: moved.clientY };
        look();
      };
      const end = (put: boolean) => {
        stop.current?.();
        if (put && where) drop.current(key, where);
      };
      const up = () => end(true);
      const cancel = () => end(false);
      const escape = (pressed: globalThis.KeyboardEvent) => {
        if (pressed.key !== "Escape") return;
        pressed.preventDefault();
        pressed.stopPropagation();
        end(false);
      };
      const scroll = window.setInterval(() => {
        const by = at.y < EDGE ? -STEP : at.y > window.innerHeight - EDGE ? STEP : 0;
        if (by === 0) return;
        window.scrollBy(0, by);
        look();
      }, 16);
      window.addEventListener("pointermove", move);
      window.addEventListener("pointerup", up);
      window.addEventListener("pointercancel", cancel);
      window.addEventListener("keydown", escape, true);
      stop.current = () => {
        stop.current = null;
        window.clearInterval(scroll);
        window.removeEventListener("pointermove", move);
        window.removeEventListener("pointerup", up);
        window.removeEventListener("pointercancel", cancel);
        window.removeEventListener("keydown", escape, true);
        setHeld(null);
        setOver(null);
      };
      setHeld({ key, by: 0 });
    },
    [kind],
  );

  return {
    /** What goes on the thing itself. */
    thing: (key: string) => ({
      "data-drag": `${kind}:${key}`,
      ...(held?.key === key && { style: { transform: `translateY(${held.by}px)` } }),
    }),
    held: (key: string) => held?.key === key,
    /** Which side of it the line goes on, if it's the one something would go beside. */
    mark: (key: string) => (over?.key === key && held ? (over.after ? "drop-after" : "drop-before") : ""),
    /**
     * What goes on its handle.
     *
     * @param beside The ones ahead of it and after it, for the arrow keys.
     */
    handle: (key: string, beside: { before?: string; after?: string }) => ({
      onPointerDown: (event: ReactPointerEvent) => grab(key, event),
      onKeyDown: (event: KeyboardEvent) => {
        const other = event.key === "ArrowUp" ? beside.before : event.key === "ArrowDown" ? beside.after : undefined;
        if (event.key !== "ArrowUp" && event.key !== "ArrowDown") return;
        event.preventDefault();
        if (other !== undefined) drop.current(key, { key: other, after: event.key === "ArrowDown" });
      },
    }),
  };
}
