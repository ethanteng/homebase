import type { Sitting } from "./sitting";

/**
 * The pages left with something typed that can't be saved. Apart from `sitting.ts`, which has the editor with
 * it, so that the app can show them without loading that for everybody.
 */
let drafts: Sitting[] = [];
const listeners = new Set<() => void>();

export const pageDrafts = {
  subscribe(listener: () => void) {
    listeners.add(listener);
    return () => { listeners.delete(listener); };
  },
  snapshot: () => drafts,
  update(sitting: Sitting) {
    const present = drafts.includes(sitting);
    if (present === sitting.needsRecovery) return;
    drafts = present ? drafts.filter((one) => one !== sitting) : [...drafts, sitting];
    for (const listener of listeners) listener();
  },
};
