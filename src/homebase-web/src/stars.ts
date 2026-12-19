import { useCallback, useRef, useState } from "react";
import { api, whose } from "./api";

// What's still being said of each file, one after another, so the last thing said of it is what the
// host keeps however quickly the one before it was changed.
const sending = new Map<string, Promise<unknown>>();

/** How long a list waits for stars on their way. A host that's slow to hear one can still be asked for a list. */
const PATIENCE = 3000;

/** Once the host has heard every star said so far, for a list about to ask it what's starred. */
export const starsHeard = (): Promise<unknown> =>
  sending.size === 0
    ? Promise.resolve()
    : Promise.race([Promise.all(sending.values()), new Promise((resolve) => setTimeout(resolve, PATIENCE))]);

/** Makes a file or folder in My files a favorite, or stops it being one. The file itself is as it was. */
function favoriteFile(path: string, favorite: boolean): Promise<unknown> {
  // Whoever said it, even if somebody else has signed in here by the time it's sent.
  const headers = whose();
  const sent = (sending.get(path) ?? Promise.resolve()).then(() =>
    api(`/files/favorite?${new URLSearchParams({ path })}`, { method: "POST", headers, body: JSON.stringify({ favorite }) }),
  );
  const heard = sent
    .catch(() => {})
    .then(() => {
      if (sending.get(path) === heard) sending.delete(path);
    });
  sending.set(path, heard);
  return sent;
}

/**
 * What's been starred here since the files on screen were listed: shown at once, and taken back if the
 * host couldn't be told. Until something is, the list is right about it.
 */
export function useStars(failed: (message: string) => void) {
  const [said, setSaid] = useState<ReadonlyMap<string, boolean>>(new Map());
  // How many have been said, by which a list can tell whether it was asked for before the latest.
  const count = useRef(0);
  const latest = useRef(new Map<string, number>());
  // What the host has for each one it's still being told of, to go back to if the last thing said doesn't reach it.
  const kept = useRef(new Map<string, boolean>());

  const star = useCallback(
    async (path: string, favorite: boolean) => {
      const mine = ++count.current;
      latest.current.set(path, mine);
      // It's only ever pressed to change it, so with nothing on its way the host has the other.
      if (!kept.current.has(path)) kept.current.set(path, !favorite);
      const show = (on: boolean) => setSaid((before) => new Map(before).set(path, on));
      show(favorite);
      try {
        await favoriteFile(path, favorite);
        kept.current.set(path, favorite);
      } catch (failure) {
        // Said again since, that's what shows, and how it goes is for that one to say.
        if (latest.current.get(path) !== mine) return;
        show(kept.current.get(path) ?? !favorite);
        failed(failure instanceof Error ? failure.message : "Uncloud couldn’t make that change.");
      } finally {
        if (latest.current.get(path) === mine) kept.current.delete(path);
      }
    },
    [failed],
  );
  /** Before asking for a list. What it answers is called once it's here: the list knows all the host had heard by then. */
  const listing = useCallback(() => {
    const before = count.current;
    const unheard = new Set(sending.keys());
    return () => {
      if (count.current === before) setSaid((now) => new Map([...now].filter(([path]) => unheard.has(path))));
    };
  }, []);
  const starred = (entry: { path: string; favorite?: boolean }) => said.get(entry.path) ?? entry.favorite === true;
  return { star, starred, listing };
}
