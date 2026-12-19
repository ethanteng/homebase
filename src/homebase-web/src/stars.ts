import { createContext, useCallback, useContext, useRef, useState } from "react";
import { api, whose } from "./api";

/** How long a list waits for stars on their way. A host that's slow to hear one can still be asked for a list. */
const PATIENCE = 3000;

export async function starsHeard(pending: Promise<unknown>) {
  let timer: ReturnType<typeof setTimeout> | undefined;
  try {
    await Promise.race([pending, new Promise((resolve) => { timer = setTimeout(resolve, PATIENCE); })]);
  } finally {
    clearTimeout(timer);
  }
}

interface SaidStar {
  favorite: boolean;
  version: number;
  pending: boolean;
}

/** Stars and their errors belong to the account, even while the files or favorites page is closed. */
export function useStarState(failed: (message: string) => void) {
  const [said, setSaid] = useState<ReadonlyMap<string, SaidStar>>(new Map());
  const sending = useRef(new Map<string, Promise<unknown>>());
  const count = useRef(0);
  const latest = useRef(new Map<string, number>());
  const kept = useRef(new Map<string, boolean>());

  const star = useCallback(
    async (path: string, favorite: boolean) => {
      failed("");
      const mine = ++count.current;
      latest.current.set(path, mine);
      if (!kept.current.has(path)) kept.current.set(path, !favorite);
      const show = (on: boolean, version: number, pending: boolean) =>
        setSaid((before) => new Map(before).set(path, { favorite: on, version, pending }));
      show(favorite, mine, true);

      // Whoever said it, even if somebody else has signed in here by the time it's sent.
      const headers = whose();
      const sent = (sending.current.get(path) ?? Promise.resolve()).then(() =>
        api(`/files/favorite?${new URLSearchParams({ path })}`, { method: "POST", headers, body: JSON.stringify({ favorite }) }),
      );
      const heard = sent
        .catch(() => {})
        .then(() => {
          if (sending.current.get(path) === heard) sending.current.delete(path);
        });
      sending.current.set(path, heard);
      try {
        await sent;
        kept.current.set(path, favorite);
        if (latest.current.get(path) === mine) show(favorite, ++count.current, false);
      } catch (failure) {
        if (latest.current.get(path) !== mine) return;
        show(kept.current.get(path) ?? !favorite, ++count.current, false);
        failed(failure instanceof Error ? failure.message : "Uncloud couldn’t make that change.");
      } finally {
        if (latest.current.get(path) === mine) kept.current.delete(path);
      }
    },
    [failed],
  );

  // Every directory and search result remembers when it was requested. A more recent star, or
  // one that was still being sent at the time, takes precedence over that particular result.
  const version = useCallback(() => count.current, []);
  const outstanding = useCallback(() => sending.current.size ? Promise.all(sending.current.values()) : null, []);
  const starred = (entry: { path: string; favorite?: boolean }, listedAt: number) => {
    const change = said.get(entry.path);
    return change && (change.pending || change.version > listedAt) ? change.favorite : entry.favorite === true;
  };
  return { star, starred, version, outstanding };
}

export const StarsContext = createContext<ReturnType<typeof useStarState> | null>(null);

export function useStars(failed: (message: string) => void) {
  const shared = useContext(StarsContext);
  const local = useStarState(failed);
  return shared ?? local;
}
