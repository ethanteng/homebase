import { askAs, isSending } from "./api";

/**
 * What's open with something in it that may not be saved yet, for the app to ask about before anybody signs
 * out. Each page that can have some says so once it's loaded, since most people never open most of them.
 */
export interface Work {
  /** Who's signed in now, or nobody: what one person did is never sent as another. */
  signedInAs: (id: string | null) => void;
  /** Saves whatever isn't, and says whether it could in the time there is. */
  settleAll: (most: number) => Promise<boolean>;
  /** Finishes with it all, once it's saved. */
  closeAll?: (most: number) => Promise<void>;
  /** Lets go of it, saved or not. */
  abandonAll: () => void;
}

const kept: Work[] = [];
const here: (() => boolean)[] = [];
let account: string | null = null;

/** Called once by whatever has some. */
export function keepWork(work: Work) {
  kept.push(work);
  work.signedInAs(account);
}

/**
 * Called once by whatever keeps something in this page alone that nobody would think of as saved, such as a message that's
 * half typed, to say whether it has some.
 */
export function keepHere(any: () => boolean) {
  here.push(any);
}

/** How long what's on its way to the host has to get there, and how often that's looked at. */
const ARRIVES_IN = 5000;
const LOOK_EVERY = 50;

export const unsavedWork = {
  signedInAs(id: string | null) {
    account = id;
    askAs(id);
    for (const work of kept) work.signedInAs(id);
  },
  async settle(most: number): Promise<boolean> {
    return (await Promise.all(kept.map((work) => work.settleAll(most)))).every(Boolean);
  },
  /** Saves everything and finishes with it, before signing out. If it can't all be saved, nothing is finished with. */
  async finish(): Promise<boolean> {
    if (!(await unsavedWork.settle(5000))) return false;
    await Promise.all(kept.map((work) => work.closeAll?.(3000)));
    return true;
  },
  /** Whether there's something in this page alone, or on its way to or from the host, which goes with it. */
  onlyHere: () => isSending() || here.some((any) => any()),
  /**
   * Whether the page could start again with nobody asked: everything saved, nothing on its way, nothing that's only here,
   * and nothing the browser would stop somebody leaving for.
   */
  async nothingToLose(): Promise<boolean> {
    if (!(await unsavedWork.settle(ARRIVES_IN))) return false;
    // At least once, so that whoever asked for what has just come has it.
    for (let waited = 0; waited === 0 || isSending(); waited += LOOK_EVERY) {
      if (waited >= ARRIVES_IN) return false;
      await new Promise((resolve) => setTimeout(resolve, LOOK_EVERY));
    }
    const leaving = new Event("beforeunload", { cancelable: true });
    window.dispatchEvent(leaving);
    return !leaving.defaultPrevented && !unsavedWork.onlyHere();
  },
  abandon() {
    for (const work of kept) work.abandonAll();
  },
};
