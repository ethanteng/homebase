import { askAs } from "./api";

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
let account: string | null = null;

/** Called once by whatever has some. */
export function keepWork(work: Work) {
  kept.push(work);
  work.signedInAs(account);
}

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
  abandon() {
    for (const work of kept) work.abandonAll();
  },
};
