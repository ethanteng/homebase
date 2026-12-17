import { newId } from "../ids";
import { noteWords } from "../noteWords";
import { resumeDraft, watchSittings } from "../pages/sitting";
import type { Draft, PageHost, Sitting } from "../pages/sitting";

/**
 * Hands the app what's typed and not yet saved, for it to keep on the phone (docs/notes.md, The iPhone app). iOS
 * closes an app that's in the background whenever it likes, and what's only in this window goes with it. What's
 * kept is gone on from the next time the app is open, as the same sitting, so that a save the host has already
 * is never taken for somebody else's.
 */

/** How long after the last key what's typed is handed over, and how long somebody can go on typing before it is. */
const PAUSE = 250;
const MOST = 1000;

export type Told =
  /** What's typed in a page and isn't saved, for the app to keep as it is, or that it's saved now. */
  | { kind: "draft"; key: string; draft: string | null }
  /** A note was saved, as the list shows it. */
  | { kind: "saved"; key: string; path: string; title: string; words: string }
  /** A note that was left has been saved and named, and this is where it is. */
  | { kind: "closed"; key: string; path: string }
  /** How many pages have something in them that isn't saved. */
  | { kind: "unsaved"; count: number };

interface Entry {
  key: string;
  timer: number;
  since: number;
  saving: boolean;
  handed: boolean;
  savedAt: number | null;
  /** How long handing it over took, which a long note's isn't to be done too often. */
  took: number;
}

const entries = new Map<Sitting, Entry>();
let count = 0;

export function keepDrafts(tell: (told: Told) => void) {
  const hand = (one: Sitting, entry: Entry) => {
    window.clearTimeout(entry.timer);
    entry.timer = 0;
    entry.since = 0;
    const started = performance.now();
    const draft = one.draft();
    if (draft || entry.handed) tell({ kind: "draft", key: entry.key, draft: draft && JSON.stringify(draft) });
    entry.handed = draft !== null;
    entry.took = performance.now() - started;
  };
  watchSittings((one) => {
    let entry = entries.get(one);
    if (!entry) entries.set(one, (entry = { key: newId(), timer: 0, since: 0, saving: false, handed: false, savedAt: null, took: 0 }));
    const starting = one.saving && !entry.saving;
    entry.saving = one.saving;
    if (one.savedAt !== null && one.savedAt !== entry.savedAt && one.path !== null && one.state) {
      entry.savedAt = one.savedAt;
      tell({ kind: "saved", key: entry.key, path: one.path, ...noteWords(one.state.doc) });
    }
    // As it's sent, and not a moment later: what's kept has to know of every save that may have arrived.
    if (starting || one.closed) hand(one, entry);
    else {
      const now = Date.now();
      entry.since ||= now;
      window.clearTimeout(entry.timer);
      const held = entry;
      entry.timer = window.setTimeout(() => hand(one, held), Math.max(0, Math.min(Math.max(PAUSE, entry.took * 20), entry.since + MOST - now)));
    }
    if (one.closed) {
      entries.delete(one);
      if (one.savedAt !== null && one.path !== null) tell({ kind: "closed", key: entry.key, path: one.path });
    }
    const unsaved = [...entries.keys()].filter((each) => each.unsaved).length;
    if (unsaved !== count) {
      count = unsaved;
      tell({ kind: "unsaved", count });
    }
  });
  return () => {
    for (const [one, entry] of entries) {
      if (entry.timer) hand(one, entry);
    }
  };
}

/** What the app knows an open page by, whether it has a path yet or not. */
export const keyOf = (sitting: Sitting) => entries.get(sitting)?.key ?? null;
export const withKey = (key: string) => [...entries].find(([, entry]) => entry.key === key)?.[0] ?? null;

/** Goes on from what was kept, each as the one it was. */
export function resumeDrafts(host: PageHost, drafts: { key: string; draft: string }[]) {
  for (const { key, draft } of drafts) {
    const one = resumeDraft(host, JSON.parse(draft) as Draft);
    entries.set(one, { key, timer: 0, since: 0, saving: one.saving, handed: true, savedAt: null, took: 0 });
  }
}
