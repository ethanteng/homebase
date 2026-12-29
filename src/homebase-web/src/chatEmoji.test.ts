import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { askingForEmoji, closedEmoji, emojiNamed, findEmoji } from "./chatEmoji";
import type { NamedEmoji } from "./chatEmoji";
import emoji from "./emoji.json";
import names from "./emojiNames.json";

const all = names.emoji as unknown as NamedEmoji[];

describe("emoji typed by name", () => {
  it("knows them by Slack's names, Unicode's, and flags by country", () => {
    for (const [name, wanted] of [
      ["wave", "👋"],
      ["+1", "👍"],
      ["-1", "👎"],
      ["thumbsup", "👍"],
      ["Tada", "🎉"],
      ["waving_hand", "👋"],
      ["stuck-out-tongue", "😛"],
      ["100", "💯"],
      ["flag-us", "🇺🇸"],
      ["pinata", "🪅"],
      ["heart", "❤️"],
    ])
      expect(emojiNamed(all, name), name).toBe(wanted);
    expect(emojiNamed(all, "notanemoji")).toBeNull();
  });

  it("offers the closest first, in the skin tone last chosen", () => {
    expect(findEmoji(all, "wa")[0]).toEqual({ emoji: "👋", name: "wave" });
    expect(findEmoji(all, "wave", 3)[0].emoji).toBe("👋🏽");
    expect(findEmoji(all, "heart", 3)[0].emoji).toBe("❤️");
    expect(findEmoji(all, "popper").map((one) => one.emoji)).toEqual(["🎉"]);
    expect(findEmoji(all, "s")).toHaveLength(6);
  });

  it("asks only where a colon starts a name", () => {
    expect(askingForEmoji("Hi Matthew :wa")).toEqual({ query: "wa", start: 11 });
    expect(askingForEmoji("👋:ta")).toEqual({ query: "ta", start: 2 });
    for (const text of ["10:30", "https://example.com", "note:this", ":D", ":p", "a : b", "std::vector", "`:wa", "```\n:wa", "::wa"])
      expect(askingForEmoji(text), text).toBeNull();
    expect(askingForEmoji("`code` :wa")).not.toBeNull();
    expect(closedEmoji("so :wave:")).toEqual({ name: "wave", start: 3 });
    for (const text of ["at 10:30:", "`:wave:", "a:b:"]) expect(closedEmoji(text), text).toBeNull();
  });

  it("has every emoji the picker does, each name for one of them, and the iPhone's the same", () => {
    expect(all.map(([one]) => one)).toEqual(emoji.groups.flatMap((group) => group.emoji.map(([one]) => one)));
    const every = all.flatMap(([, called]) => called.split(" "));
    expect(new Set(every).size).toBe(every.length);
    const phone = readFileSync("../Uncloud.iOS/UncloudKit/Sources/UncloudKit/Resources/emojiNames.json", "utf8");
    expect(JSON.parse(phone)).toEqual(names);
  });
});
