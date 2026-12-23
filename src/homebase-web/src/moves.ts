import { useCallback, useEffect, useRef, useState } from "react";
import { api } from "./api";
import type { FileMove, LibraryEntry, SyncStatus } from "./api";
import { isOnDrive } from "./sharedFiles";

/**
 * Moves from one drive to the other (docs/technical.md, An added drive). The host carries on with one whether or not anybody's
 * looking, so this only asks how far each has got.
 */

const EVERY = 2000;

/**
 * What's on its way to the other drive, asked about for as long as there is something.
 *
 * @param onEnded Called when any that was moving no longer is, with those that got there. One that was stopped, that failed or
 *   that Uncloud was restarted in the middle of may have moved some of what it had to, so the list isn't as it was either way.
 */
export function useMoves(onEnded: (arrived: FileMove[]) => void) {
  const [moves, setMoves] = useState<FileMove[]>([]);
  const [asked, setAsked] = useState(0);
  const known = useRef<FileMove[]>([]);
  const ended = useRef(onEnded);
  ended.current = onEnded;

  const heard = useCallback((now: FileMove[]) => {
    const going = now.filter((move) => !move.finished);
    const over = known.current.filter((move) => !move.error && !going.some((one) => one.id === move.id && !one.error));
    known.current = going;
    setMoves(going);
    if (over.length > 0) ended.current(now.filter((move) => move.finished && over.some((one) => one.id === move.id)));
  }, []);

  const running = moves.some((move) => !move.error);
  useEffect(() => {
    const controller = new AbortController();
    const ask = () =>
      api<{ moves?: FileMove[] }>("/files/moves", { signal: controller.signal })
        .then((answer) => !controller.signal.aborted && heard(answer.moves ?? []))
        // Asked again in a moment, while something's moving. A host from before there could be another drive has none.
        .catch(() => {});
    void ask();
    if (!running) return () => controller.abort();
    const timer = window.setInterval(() => void ask(), EVERY);
    return () => {
      controller.abort();
      window.clearInterval(timer);
    };
  }, [running, asked, heard]);

  /** One that was just begun, to follow from here. */
  const follow = useCallback((move: FileMove) => {
    known.current = [...known.current.filter((one) => one.id !== move.id), move];
    setMoves(known.current);
    setAsked((value) => value + 1);
  }, []);
  /** Stops one, which leaves it where it was, or lets go of one that failed. */
  const stop = useCallback(
    async (id: string) => {
      const answer = await api<{ moves?: FileMove[] }>(`/files/moves/${id}`, { method: "DELETE" });
      heard(answer.moves ?? []);
    },
    [heard],
  );
  return { moves, follow, stop };
}

/** How far a move has got, as it's said under a name. */
export const movingTo = (move: FileMove) =>
  // Never 100% while something is left, however little.
  `Moving to ${move.to}${move.total > 0 ? `, ${Math.min(99, Math.floor((move.done / move.total) * 100))}%` : "…"}`;

/** What something's called, by where it is. */
export const called = (paths: string[]) => (paths.length === 1 ? `“${paths[0].split("/").at(-1)}”` : `${paths.length} items`);

/**
 * Which of these are on somebody's computers, and are removed from them by moving to the added drive, which none of them has. If that
 * can't be told, all of them might be.
 */
export async function onComputers(entries: LibraryEntry[], drive: string | null): Promise<LibraryEntry[]> {
  const leaving = entries.filter((entry) => !entry.owner && !isOnDrive(entry.path, drive));
  if (leaving.length === 0) return [];
  try {
    const { available, devices, folders } = await api<SyncStatus>("/sync");
    // What syncs them isn't running, or is only just starting, and says nothing yet of which computers have what.
    if (!available) return devices.length > 0 ? leaving : [];
    const synced = folders.filter((folder) => folder.deviceIds.length > 0 || (folder.state === null && devices.length > 0)).map((folder) => folder.path);
    const within = (path: string, folder: string) => folder === "" || path === folder || path.startsWith(`${folder}/`);
    return leaving.filter((entry) => synced.some((folder) => within(entry.path, folder) || within(folder, entry.path)));
  } catch {
    return leaving;
  }
}
