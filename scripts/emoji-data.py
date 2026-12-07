#!/usr/bin/env python3
"""The emoji Chat's reaction picker offers (docs/chat.md, Reactions), from Unicode's own list.

Reads Unicode's emoji-test.txt, from https://unicode.org/Public/emoji/<version>/emoji-test.txt, and
writes src/homebase-web/src/emoji.json: Unicode's groups in its order, each emoji fully qualified with
its name, and for one that takes a skin tone, the five toned forms. Skin-toned forms aren't listed on
their own, and neither are the components (the swatches and hair styles), which aren't emoji to react
with. Run it again with a newer file when Unicode adds emoji:

    python3 -I scripts/emoji-data.py path/to/emoji-test.txt
"""

import json
import os
import sys

TONES = ["light skin tone", "medium-light skin tone", "medium skin tone", "medium-dark skin tone", "dark skin tone"]
TONE_POINTS = {0x1F3FB, 0x1F3FC, 0x1F3FD, 0x1F3FE, 0x1F3FF}

# Unicode's group names, as Uncloud writes headings: sentence case, and "and" rather than "&".
GROUPS = {
    "Smileys & Emotion": "Smileys and emotion",
    "People & Body": "People and body",
    "Animals & Nature": "Animals and nature",
    "Food & Drink": "Food and drink",
    "Travel & Places": "Travel and places",
    "Activities": "Activities",
    "Objects": "Objects",
    "Symbols": "Symbols",
    "Flags": "Flags",
}


def main(source: str, target: str) -> None:
    groups: list[dict] = []
    version = None
    notice = None
    by_name: dict[str, list] = {}
    with open(source, encoding="utf-8") as lines:
        for line in lines:
            line = line.rstrip("\n")
            if line.startswith("# Version:"):
                version = line.split(":", 1)[1].strip()
            if line.startswith("# ©") and notice is None:
                # Unicode's data files carry their copyright with them, and so does what's made from one.
                notice = line[2:].strip() + " Unicode Data Files, under the Unicode License: https://www.unicode.org/license.txt"
            if line.startswith("# group:"):
                name = line.split(":", 1)[1].strip()
                groups.append({"name": GROUPS.get(name), "emoji": []})
                continue
            if not line or line.startswith("#") or not groups or groups[-1]["name"] is None:
                continue
            points, rest = line.split(";", 1)
            status, comment = rest.split("#", 1)
            if status.strip() != "fully-qualified":
                continue
            emoji = "".join(chr(int(point, 16)) for point in points.split())
            # "# 😀 E1.0 grinning face": the emoji, the version it came in, and its name.
            name = comment.strip().split(" ", 2)[2]
            toned = [tone for tone in TONES if name.endswith(": " + tone)]
            if any(ord(character) in TONE_POINTS for character in emoji):
                # A toned form: kept with its base when it's one tone all over, and otherwise left out.
                if toned:
                    base = by_name.get(name[: -len(": " + toned[0])])
                    if base is not None:
                        while len(base) < 3:
                            base.append([None] * len(TONES))
                        base[2][TONES.index(toned[0])] = emoji
                continue
            entry = [emoji, name]
            by_name[name] = entry
            groups[-1]["emoji"].append(entry)
    for group in groups:
        for entry in group["emoji"]:
            if len(entry) == 3 and None in entry[2]:
                del entry[2]
    kept = [group for group in groups if group["name"] is not None]
    with open(target, "w", encoding="utf-8") as out:
        json.dump({"unicode": version, "notice": notice, "groups": kept}, out, ensure_ascii=False, separators=(",", ":"))
        out.write("\n")
    count = sum(len(group["emoji"]) for group in kept)
    toned = sum(1 for group in kept for entry in group["emoji"] if len(entry) == 3)
    print(f"{count} emoji, {toned} with skin tones, from Unicode {version}, in {target}")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    here = os.path.dirname(os.path.abspath(__file__))
    main(sys.argv[1], os.path.join(here, "..", "src", "homebase-web", "src", "emoji.json"))
