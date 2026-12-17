import type { Sitting } from "./sitting";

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
