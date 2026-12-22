import { useEffect, useRef, useState } from "react";
import { SignedOutError } from "./api";

export const CANT = "Couldn’t be read just now.";

export const MINUTE = 60_000;

/**
 * Something read from the host: now, whenever `again` changes, when the page is looked at again, and every so often while
 * it's in sight. What was read stays during refresh, but a failed refresh makes it unavailable.
 */
export function useRead<T>(read: (signal: AbortSignal) => Promise<T>, again: unknown, every: number, onSignedOut: () => void) {
  const [answer, setAnswer] = useState<T | null>(null);
  const [failed, setFailed] = useState(false);
  const latest = useRef({ read, onSignedOut });
  latest.current = { read, onSignedOut };
  useEffect(() => {
    let asking: AbortController | null = null;
    const ask = async () => {
      if (document.hidden) return;
      asking?.abort();
      const { signal } = (asking = new AbortController());
      try {
        const next = await latest.current.read(signal);
        if (signal.aborted) return;
        setAnswer(next);
        setFailed(false);
      } catch (failure) {
        if (signal.aborted) return;
        if (failure instanceof SignedOutError) latest.current.onSignedOut();
        else {
          setAnswer(null);
          setFailed(true);
        }
      }
    };
    void ask();
    const timer = window.setInterval(() => void ask(), every);
    const back = () => void ask();
    document.addEventListener("visibilitychange", back);
    return () => {
      asking?.abort();
      window.clearInterval(timer);
      document.removeEventListener("visibilitychange", back);
    };
  }, [again, every]);
  return { answer, failed };
}
