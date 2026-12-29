#!/usr/bin/env python3
"""What each emoji is called when it's typed in Chat, as :wave: is (docs/chat.md, Messages).

Reads the emoji of src/homebase-web/src/emoji.json (scripts/emoji-data.py makes it) and the names people
know them by in scripts/emoji-names.txt, and writes emojiNames.json, the same file for the web app and
for the iPhone app's library: each emoji, its names with the best known first and Unicode's own last, and
for one that takes a skin tone, the five toned forms. A name is only ever one emoji's: one in
emoji-names.txt goes before Unicode's. Run it after changing either:

    python3 -I scripts/emoji-names.py
"""

import json
import os
import re
import sys
import unicodedata

HERE = os.path.dirname(os.path.abspath(__file__))
SOURCE = os.path.join(HERE, "..", "src", "homebase-web", "src", "emoji.json")
NAMES = os.path.join(HERE, "emoji-names.txt")
TARGETS = [
    os.path.join(HERE, "..", "src", "homebase-web", "src", "emojiNames.json"),
    os.path.join(HERE, "..", "src", "Uncloud.iOS", "UncloudKit", "Sources", "UncloudKit", "Resources", "emojiNames.json"),
]
REGIONAL_A = 0x1F1E6


def slug(name: str) -> str:
    """Unicode's name as it's typed: "piñata" is pinata, and "woman’s hat" is womans_hat."""
    plain = "".join(c for c in unicodedata.normalize("NFD", name) if not unicodedata.combining(c))
    return re.sub(r"[^a-z0-9]+", "_", re.sub(r"['’]", "", plain.lower())).strip("_")


def main() -> None:
    with open(SOURCE, encoding="utf-8") as file:
        data = json.load(file)
    entries = [entry for group in data["groups"] for entry in group["emoji"]]
    known = {entry[0] for entry in entries}

    familiar: dict[str, list[str]] = {}
    owner: dict[str, str] = {}
    with open(NAMES, encoding="utf-8") as lines:
        for number, line in enumerate(lines, 1):
            # "#️⃣ hash" is an emoji's line, and "# Flags" isn't.
            if not line.strip() or line.startswith("# "):
                continue
            emoji, *names = line.split()
            if emoji not in known or emoji in familiar or not names:
                sys.exit(f"emoji-names.txt:{number}: {emoji} isn't in emoji.json, is here twice, or has no names")
            for name in names:
                if not re.fullmatch(r"[+-]1|[a-z0-9]+(_[a-z0-9]+)*", name):
                    sys.exit(f"emoji-names.txt:{number}: {name} isn't small letters, digits and _")
                if name in owner:
                    sys.exit(f"emoji-names.txt:{number}: {name} is {owner[name]} already")
                owner[name] = emoji
            familiar[emoji] = names

    out = []
    for emoji, name, *tones in entries:
        names = list(familiar.get(emoji, []))
        points = [ord(c) - REGIONAL_A for c in emoji]
        own = [slug(name)]
        if len(points) == 2 and all(0 <= point < 26 for point in points):
            own.insert(0, "flag_" + "".join(chr(ord("a") + point) for point in points))
        for one in own:
            if one not in owner:
                owner[one] = emoji
                names.append(one)
        if not names:
            sys.exit(f"{emoji} {name} has no name of its own; give it one in emoji-names.txt")
        out.append([emoji, " ".join(names), *tones])

    for target in TARGETS:
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with open(target, "w", encoding="utf-8") as file:
            json.dump({"notice": data["notice"], "emoji": out}, file, ensure_ascii=False, separators=(",", ":"))
            file.write("\n")
    print(f"{len(out)} emoji by {len(owner)} names")


if __name__ == "__main__":
    main()
