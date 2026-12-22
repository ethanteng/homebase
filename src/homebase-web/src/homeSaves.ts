import { SignedOutError } from "./api";
import { arrangeHome } from "./homeApi";
import type { PlacedWidget } from "./homeApi";
import { keepHere, keepWork } from "./unsaved";

interface Draft {
  widgets: PlacedWidget[];
  failed: boolean;
  onSignedOut: () => void;
}

/** One person's changes to their Home on their way to the host. */
interface Line {
  who: string | null;
  /** The latest arrangement, until the host confirms that it has it. */
  draft: Draft | null;
  sending: Promise<boolean> | null;
}

let line: Line = { who: null, draft: null, sending: null };
const listeners = new Set<() => void>();

export function subscribeHome(listener: () => void) {
  listeners.add(listener);
  return () => void listeners.delete(listener);
}

export const homeDraft = (who: string) => (line.who === who ? line.draft : null);

function tell() {
  for (const listener of listeners) listener();
}

async function send(mine: Line, who: string): Promise<boolean> {
  try {
    while (mine === line && mine.draft) {
      const draft = mine.draft;
      try {
        await arrangeHome(draft.widgets, who);
      } catch (failure) {
        if (mine === line && mine.draft) {
          // Even if a newer arrangement came meanwhile, keep it for another try.
          const latest = mine.draft;
          mine.draft = { ...latest, failed: true };
          tell();
          if (failure instanceof SignedOutError) latest.onSignedOut();
        }
        return false;
      }
      if (mine.draft === draft) {
        mine.draft = null;
        if (mine === line) tell();
      }
    }
    return true;
  } finally {
    mine.sending = null;
  }
}

/**
 * Keeps how somebody's Home is arranged: one at a time, and only the last of those that come meanwhile. It's always sent as
 * them, and what hasn't been sent goes when they do, so it's never the next person's (docs/home.md, Editing).
 */
export function saveHome(who: string, widgets: PlacedWidget[], onSignedOut: () => void) {
  if (who !== line.who) return;
  line.draft = { widgets, failed: false, onSignedOut };
  line.sending ??= send(line, who);
  tell();
}

/** Whether everything there was to keep has been kept, in the time there is. */
export async function homeSaved(most: number): Promise<boolean> {
  if (!line.sending) return !line.draft;
  let timer = 0;
  const late = new Promise<boolean>((resolve) => (timer = window.setTimeout(() => resolve(false), most)));
  try {
    return await Promise.race([line.sending, late]);
  } finally {
    window.clearTimeout(timer);
  }
}

keepHere(() => line.draft !== null);
keepWork({
  signedInAs(id) {
    if (id === line.who) return;
    line.draft = null;
    line = { who: id, draft: null, sending: null };
    tell();
  },
  settleAll: homeSaved,
  abandonAll() {
    line.draft = null;
    tell();
  },
});
