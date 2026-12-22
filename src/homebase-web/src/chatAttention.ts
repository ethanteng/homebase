import { useEffect, useRef, useState } from "react";
import { api, SignedOutError } from "./api";
import { needsAttention } from "./chatApi";
import type { ChatChanges, ChatOverview } from "./chatApi";

function pause(ms: number, signal: AbortSignal) {
  return new Promise<void>((resolve) => {
    const done = () => {
      window.clearTimeout(timer);
      signal.removeEventListener("abort", done);
      resolve();
    };
    const timer = window.setTimeout(done, ms);
    signal.addEventListener("abort", done);
    if (signal.aborted) done();
  });
}

/**
 * New direct messages and mentions, for Chat in the sidebar (docs/chat.md, Notifications). Read once,
 * then again when anything the person can see changes, from the same waiting request Chat stays
 * current with, and at most every five seconds.
 *
 * Not asked for while Chat is open (`listen` false): Chat counts the same thing from what it shows,
 * and hands it over with the setter this gives back, so the two never disagree.
 *
 * @param onRead Each time it has been read, for whatever else shows what's new (Home).
 */
export function useChatAttention(who: string | null, listen: boolean, onSignedOut: () => void, onRead?: () => void) {
  const [count, setCount] = useState<number | null>(null);
  const signedOut = useRef(onSignedOut);
  signedOut.current = onSignedOut;
  const heard = useRef(onRead);
  heard.current = onRead;

  // Somebody else's count is never shown, even for the moment before theirs arrives.
  useEffect(() => setCount(null), [who]);

  useEffect(() => {
    if (!who || !listen) return;
    const controller = new AbortController();
    const { signal } = controller;
    const read = async () => {
      const overview = await api<ChatOverview>("/chat", { signal });
      if (!signal.aborted) {
        setCount(needsAttention(overview));
        heard.current?.();
      }
      return overview.cursor;
    };
    void (async () => {
      let since: number | null = null;
      while (!signal.aborted) {
        try {
          if (since === null) {
            since = await read();
            continue;
          }
          const asked = Date.now();
          const changes: ChatChanges = await api<ChatChanges>(`/chat/changes?since=${since}&wait=25`, { signal });
          if (changes.conversations.length > 0 || changes.list || changes.many || changes.reset) {
            await read();
            since = changes.cursor;
            await pause(5000, signal);
          } else {
            since = changes.cursor;
            if (Date.now() - asked < 1000) await pause(1000, signal);
          }
        } catch (failure) {
          if (signal.aborted) return;
          if (failure instanceof SignedOutError) return signedOut.current();
          // Chat off for them, or the host couldn't answer: no count, and it's asked again later.
          await pause(30000, signal);
        }
      }
    })();
    return () => controller.abort();
  }, [who, listen]);

  return [count, setCount] as const;
}
