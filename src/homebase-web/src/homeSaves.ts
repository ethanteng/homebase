import { arrangeHome } from "./homeApi";
import type { PlacedWidget } from "./homeApi";
import { keepWork } from "./unsaved";

/** One person's changes to their Home on their way to the host. */
interface Line {
  who: string | null;
  /** The latest that hasn't been sent, and who to tell how it went. */
  waiting: { widgets: PlacedWidget[]; told: (failure: unknown) => void } | null;
  sending: Promise<boolean> | null;
}

let line: Line = { who: null, waiting: null, sending: null };

async function send(mine: Line, who: string): Promise<boolean> {
  try {
    while (mine.waiting) {
      const { widgets, told } = mine.waiting;
      mine.waiting = null;
      try {
        await arrangeHome(widgets, who);
      } catch (failure) {
        mine.waiting = null;
        if (mine === line) told(failure);
        return false;
      }
      if (mine === line && !mine.waiting) told(null);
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
export function saveHome(who: string, widgets: PlacedWidget[], told: (failure: unknown) => void) {
  if (who !== line.who) return;
  line.waiting = { widgets, told };
  line.sending ??= send(line, who);
}

/** Whether everything there was to keep has been kept, in the time there is. */
export async function homeSaved(most: number): Promise<boolean> {
  if (!line.sending) return true;
  let timer = 0;
  const late = new Promise<boolean>((resolve) => (timer = window.setTimeout(() => resolve(false), most)));
  try {
    return await Promise.race([line.sending, late]);
  } finally {
    window.clearTimeout(timer);
  }
}

keepWork({
  signedInAs(id) {
    if (id === line.who) return;
    line.waiting = null;
    line = { who: id, waiting: null, sending: null };
  },
  settleAll: homeSaved,
  abandonAll() {
    line.waiting = null;
  },
});
