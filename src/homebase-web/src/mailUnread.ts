import { useEffect, useRef, useState } from "react";
import { api, SignedOutError } from "./api";
import type { MailChanges, MailMailboxes } from "./mailApi";

/** Conversations in every inbox together with something unread: the count Mail shows beside Inbox. */
export function inboxUnread(boxes: MailMailboxes): number {
  return boxes.together.find((box) => box.role === "inbox")?.unread ?? 0;
}

/**
 * Waits, or stops waiting as soon as what it's for is stopped. One already stopped doesn't wait at
 * all: its signal won't say so again. The listener is taken off when the wait ends, so a page left
 * open doesn't keep one for every wait.
 */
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

/** Waits until the page is in sight again, if it isn't. One already stopped doesn't wait at all. */
function inSight(signal: AbortSignal) {
  if (!document.hidden || signal.aborted) return Promise.resolve();
  return new Promise<void>((resolve) => {
    const done = () => {
      document.removeEventListener("visibilitychange", seen);
      signal.removeEventListener("abort", done);
      resolve();
    };
    const seen = () => {
      if (!document.hidden) done();
    };
    document.addEventListener("visibilitychange", seen);
    signal.addEventListener("abort", done);
  });
}

/**
 * How many conversations in the inboxes have something unread, for Mail in the sidebar. Read once,
 * then again when the copy changes, from the same waiting request Mail stays current with. Reading
 * it means counting every mailbox, so while the copy keeps changing (as it does all the time while
 * it fills) it's read at most every 15 seconds, and not at all while the page is out of sight.
 *
 * Not asked for while Mail is open (`listen` false): Mail reads the same count whenever it reads its
 * mailboxes, and hands it over with the setter this gives back, so the two never disagree.
 *
 * @param onRead Each time it has been read, for whatever else shows what's new (Home).
 */
export function useMailUnread(who: string | null, listen: boolean, onSignedOut: () => void, onRead?: () => void) {
  const [unread, setUnread] = useState<number | null>(null);
  const signedOut = useRef(onSignedOut);
  signedOut.current = onSignedOut;
  const heard = useRef(onRead);
  heard.current = onRead;

  // Somebody else's count is never shown, even for the moment before theirs arrives.
  useEffect(() => setUnread(null), [who]);

  useEffect(() => {
    if (!who || !listen) return;
    const controller = new AbortController();
    const { signal } = controller;
    const read = async () => {
      const boxes = await api<MailMailboxes>("/mail/mailboxes", { signal });
      if (!signal.aborted) {
        setUnread(inboxUnread(boxes));
        heard.current?.();
      }
      return boxes.cursor;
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
          const changes: MailChanges = await api<MailChanges>(`/mail/changes?since=${since}&wait=25`, { signal });
          if (changes.conversations.length > 0 || changes.many || changes.reset) {
            await inSight(signal);
            if (signal.aborted) return;
            // The count is what was asked for. Until that read lands, the cursor stays behind these
            // changes, so a read that fails is asked again instead of being dropped until something
            // else in the copy changes.
            since = await read();
            await pause(15000, signal);
          } else {
            since = changes.cursor;
            if (Date.now() - asked < 1000) await pause(1000, signal);
          }
        } catch (failure) {
          if (signal.aborted) return;
          if (failure instanceof SignedOutError) return signedOut.current();
          // Couldn't ask, or couldn't be answered: the count stays as it was, and it's asked again later.
          await pause(30000, signal);
        }
      }
    })();
    return () => controller.abort();
  }, [who, listen]);

  return [unread, setUnread] as const;
}
