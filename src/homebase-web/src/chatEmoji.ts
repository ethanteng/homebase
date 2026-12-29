/** Emoji typed by name in what somebody's writing, as :wave: for 👋 (docs/chat.md, Messages). */

import { isCodeFence } from "./chatText";

/** An emoji by its names, the best known first and Unicode's own last, with its five skin tones if it has them. */
export type NamedEmoji = [emoji: string, names: string, tones?: string[]];

/** An emoji to offer, with the name of it that matched. */
export interface FoundEmoji {
  emoji: string;
  name: string;
}

let loading: Promise<NamedEmoji[]> | null = null;

/** The names scripts/emoji-names.py keeps, loaded when somebody first goes to write rather than with Chat. */
export function loadEmojiNames(): Promise<NamedEmoji[]> {
  loading ??= import("./emojiNames.json").then(
    (module) => module.default.emoji as unknown as NamedEmoji[],
    (failure: unknown) => {
      // The next time somebody writes asks again.
      loading = null;
      throw failure;
    },
  );
  return loading;
}

/** How many are offered at once. */
const MOST = 6;

// Not after a word, a number or another colon, so 10:30 and "note:" ask for nothing; straight after another
// emoji is fine.
const BEFORE = String.raw`(?<![\p{L}\p{N}:)\]/\\"'])`;
const NAME = String.raw`[\p{L}\p{N}_+-]`;
// Two characters before anything's offered, so :D and :p stay as they are.
const ASKING = new RegExp(`${BEFORE}:(${NAME}{2,40})$`, "u");
const CLOSED = new RegExp(`${BEFORE}:(${NAME}{1,60}):$`, "u");
const URL_PREFIX = /https?:\/\/(?:[^\s<>()]|\([^\s<>()]*\))*$/i;

/** Preserve literal colons in code and links. A fence line itself can contain code. */
function inCodeOrLink(before: string): boolean {
  const lines = before.split("\n");
  const line = lines.pop()!;
  if (isCodeFence(line) || lines.filter(isCodeFence).length % 2 === 1) return true;
  return (line.replaceAll("```", "").split("`").length - 1) % 2 === 1 || URL_PREFIX.test(line);
}

/** The start of an emoji's name, when that's what's just before the caret, and where its colon is. */
export function askingForEmoji(before: string): { query: string; start: number } | null {
  const typed = ASKING.exec(before);
  return typed && !inCodeOrLink(before.slice(0, typed.index)) ? { query: typed[1], start: typed.index } : null;
}

/** An emoji's name with a colon at each end, just before the caret. */
export function closedEmoji(before: string): { name: string; start: number } | null {
  const typed = CLOSED.exec(before);
  return typed && !inCodeOrLink(before.slice(0, typed.index)) ? { name: typed[1], start: typed.index } : null;
}

/** Slack's names have hyphens where others have underscores, and either will do. */
const plain = (name: string) => name.toLowerCase().replace(/(?<=.)-/g, "_");

const withTone = ([emoji, , tones]: NamedEmoji, tone: number) => (tone > 0 && tones ? (tones[tone - 1] ?? emoji) : emoji);

/** The emoji that goes by just this name, or null. */
export function emojiNamed(all: readonly NamedEmoji[], name: string, tone = 0): string | null {
  const wanted = plain(name);
  const found = all.find(([, names]) => names.split(" ").includes(wanted));
  return found ? withTone(found, tone) : null;
}

/**
 * The emoji to offer for the start of a name: the one that's called just that, then those whose name starts that way,
 * the shortest first, then those with a later word that does.
 */
export function findEmoji(all: readonly NamedEmoji[], query: string, tone = 0): FoundEmoji[] {
  const wanted = plain(query);
  const found: (FoundEmoji & { rank: number })[] = [];
  for (const entry of all) {
    const names = entry[1].split(" ");
    const name = names.find((one) => one === wanted) ?? names.find((one) => one.startsWith(wanted));
    if (name) found.push({ emoji: withTone(entry, tone), name, rank: name.length });
    else {
      const later = names.find((one) => one.includes(`_${wanted}`));
      if (later) found.push({ emoji: withTone(entry, tone), name: later, rank: 100 + later.length });
    }
  }
  // Sorting keeps those of the same rank in Unicode's order.
  return found.sort((a, b) => a.rank - b.rank).slice(0, MOST).map(({ emoji, name }) => ({ emoji, name }));
}
