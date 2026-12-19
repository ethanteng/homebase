import { useCallback, useEffect, useRef, useState } from "react";
import { SignedOutError } from "./api";
import { listNew } from "./notesApi";

/** How often it's asked whether anything else has been shared. */
const AGAIN = 60_000;
const NOTHING = { notes: 0, lists: 0, files: 0 };

/**
 * How much other people have shared that's yet to be looked at, for Notes and To-dos in the sidebar. Asked once a minute
 * while the page is in sight, and whenever something's been looked at.
 */
export function useNewShared(who: string | null, onSignedOut: () => void) {
  const [count, setCount] = useState(NOTHING);
  const [asked, setAsked] = useState(0);
  const signedOut = useRef(onSignedOut);
  signedOut.current = onSignedOut;

  useEffect(() => setCount(NOTHING), [who]);
  useEffect(() => {
    if (!who) return;
    const controller = new AbortController();
    const read = () => {
      if (document.hidden) return;
      listNew(controller.signal)
        .then((now) => !controller.signal.aborted && setCount({ notes: now.notes ?? 0, lists: now.lists ?? 0, files: now.files ?? 0 }))
        .catch((failure: unknown) => {
          if (failure instanceof SignedOutError && !controller.signal.aborted) signedOut.current();
        });
    };
    read();
    const timer = window.setInterval(read, AGAIN);
    document.addEventListener("visibilitychange", read);
    return () => {
      controller.abort();
      window.clearInterval(timer);
      document.removeEventListener("visibilitychange", read);
    };
  }, [who, asked]);

  return [count, useCallback(() => setAsked((value) => value + 1), [])] as const;
}
