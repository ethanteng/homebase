#!/usr/bin/env bash
# Writes THIRD_PARTY_VAULTWARDEN.txt: the licences and notices of Vaultwarden, of the web vault it
# serves, and of everything compiled into the Vaultwarden Uncloud carries, so they travel with every
# copy. package-macos-app.sh puts every THIRD_PARTY_* file in the app.
#
# Vaultwarden is one binary with a few hundred Rust crates linked in, many under licences (Apache-2.0
# among them) that ask for their licence and NOTICE to go with it. A Rust binary doesn't record what
# it links, so which crates are in it is what build-vaultwarden.sh writes beside each build in
# vaultwarden.crates: Vaultwarden's pinned lockfile as Cargo resolves it for that target and those
# features, without procedural macros or anything only a build script uses. Each crate's files come
# from the source Cargo built it from: every licence, notice, copyright and patents file in it,
# nested ones included, since a crate can carry code under a licence of its own (openssl-src carries
# OpenSSL). A crate that publishes none is named with the licence it declares and its authors, and
# that licence's standard text is given from SPDX's licence list. Rust's own licence comes from the
# Rust release that built it. Texts that are the same word for word are given once, under every
# crate that carries them. Two exceptions are named in the script: source a crate carries only for
# a feature Vaultwarden doesn't use is left out (SQLCipher, in libsqlite3-sys), and public-domain
# code with no licence file is given in its own words (SQLite's blessing, from its source).
#
#   scripts/cargo-notices.sh vaultwarden                regenerate it. Builds Vaultwarden for both
#                                                       kinds of Mac with build-vaultwarden.sh, which
#                                                       is quick once they're built, and needs the
#                                                       network.
#   scripts/cargo-notices.sh --check vaultwarden FILE   check the build whose vaultwarden.crates is
#                                                       FILE links nothing the notices leave out,
#                                                       and that those notices are for the
#                                                       Vaultwarden and web vault named in
#                                                       vaultwarden.version beside FILE
#
# Run it after moving any pin in build-vaultwarden.sh. publish-macos.sh runs --check on what it puts
# in the app, so a Vaultwarden that has moved on without new notices stops a pull request and a
# release. A new web vault is not a new crate, so the version is checked too.
set -euo pipefail
cd -- "$(dirname -- "$0")/.."

# SPDX's licence list, for the standard text of a licence a crate declares without a file.
spdx_version="v3.29.0"

if [[ "${1:-}" == "--check" ]]; then shift; checking=1; else checking=0; fi
name="${1:?Which notices? There are only vaultwarden.}"
if [[ "$name" != vaultwarden ]]; then
  echo "There are notices for vaultwarden, not $name." >&2
  exit 1
fi
notices=THIRD_PARTY_VAULTWARDEN.txt

# The list at the top of the notices, before the first licence, so no licence text can be taken
# for it; and the list a build wrote, without where each crate's source was.
recorded_in() { awk '/^====/ { exit } /^(rust|crate) /' "$1" | sort; }
linked_in() { cut -f1 "$1" | sort; }

if ((checking)); then
  crates="${2:?Which build? Give the path of its vaultwarden.crates.}"
  # A missing list must not count as covered. comm against an empty side reports nothing missing,
  # and a failure inside the process substitution would not stop the script.
  if [[ ! -s "$crates" ]]; then
    echo "No crate list at $crates, so $notices can't be checked against this build." >&2
    exit 1
  fi
  if [[ ! -s "$notices" ]]; then
    echo "No notices at $notices. Run scripts/cargo-notices.sh vaultwarden to write them." >&2
    exit 1
  fi
  version_file="$(dirname -- "$crates")/vaultwarden.version"
  if [[ ! -s "$version_file" ]]; then
    echo "No version beside $crates, so $notices can't be checked against this build." >&2
    exit 1
  fi
  missing="$(comm -23 <(linked_in "$crates") <(recorded_in "$notices"))"
  if [[ -n "$missing" ]]; then
    echo "$crates links what $notices doesn't cover. Run scripts/cargo-notices.sh vaultwarden to regenerate it:" >&2
    echo "$missing" >&2
    exit 1
  fi
  # The web vault and Vaultwarden itself are not crates. Their versions are the first two lines.
  read -r want_vault want_web _ < "$version_file"
  got_vault="$(sed -n '1s/^Third-party licences and notices for Vaultwarden \(.*\) and its web vault$/\1/p' "$notices")"
  got_web="$(sed -n '2s/^\(.*\), as carried by Uncloud$/\1/p' "$notices")"
  if [[ -z "$want_vault" || -z "$want_web" || "$got_vault" != "$want_vault" || "$got_web" != "$want_web" ]]; then
    echo "$notices is for Vaultwarden ${got_vault:-?} and web vault ${got_web:-?}, not ${want_vault:-?} and ${want_web:-?}." >&2
    echo "Run scripts/cargo-notices.sh vaultwarden to regenerate it." >&2
    exit 1
  fi
  echo "$notices covers Vaultwarden $want_vault, web vault $want_web, and everything $crates links"
  exit 0
fi

work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
for arch in arm64 amd64; do
  GOOS=darwin GOARCH="$arch" ./scripts/build-vaultwarden.sh "$work/$arch" >/dev/null
done
if [[ "$(grep -h '^rust ' "$work"/*/vaultwarden.crates | sort -u | wc -l)" -ne 1 ]]; then
  echo "Vaultwarden's builds weren't all made with the same Rust." >&2
  exit 1
fi
rust_release="$(grep -h -m1 '^rust ' "$work/arm64/vaultwarden.crates" | cut -d' ' -f2)"
read -r vaultwarden_version web_vault_version _ < "$work/arm64/vaultwarden.version"
vaultwarden_commit="$(sed -n 's/^vaultwarden_commit="\(.*\)"/\1/p' scripts/build-vaultwarden.sh)"
features="$(sed -n 's/^features="\(.*\)"/\1/p' scripts/build-vaultwarden.sh)"
sort -u "$work"/*/vaultwarden.crates | grep '^crate ' > "$work/crates"

fetch() { curl -fsSL --retry 3 -o "$1" "$2"; }
fetch "$work/rust-LICENSE-APACHE" "https://raw.githubusercontent.com/rust-lang/rust/$rust_release/LICENSE-APACHE"
fetch "$work/rust-LICENSE-MIT" "https://raw.githubusercontent.com/rust-lang/rust/$rust_release/LICENSE-MIT"
fetch "$work/rust-COPYRIGHT" "https://raw.githubusercontent.com/rust-lang/rust/$rust_release/COPYRIGHT"
fetch "$work/web-LICENSE.txt" "https://raw.githubusercontent.com/dani-garcia/bw_web_builds/$web_vault_version/LICENSE.txt"
fetch "$work/clients-LICENSE.txt" "https://raw.githubusercontent.com/bitwarden/clients/web-$web_vault_version/LICENSE.txt"

cat > "$work/notices.py" <<'PY'
import hashlib, os, re, sys

mode, work = sys.argv[1], sys.argv[2]
NAMED = re.compile(r"(?i)^(licen[cs]e|copying|notice|patents|copyright|unlicense)([._-][^/]*)?$")
CODE = re.compile(r"(?i)\.(rs|c|h|cc|cpp|s|py|sh|pl|pm|json|ya?ml|toml|html?|in|tmpl|go)$")
SKIP = {"tests", "test", "testdata", "benches", "examples", "fuzz", ".github", "target"}
# Source a crate carries only for a feature Vaultwarden doesn't turn on, so none of it is compiled
# in and its licence would only mislead: libsqlite3-sys compiles sqlite3/ for "bundled", which
# Vaultwarden's sqlite feature asks for, and sqlcipher/ only for "bundled-sqlcipher".
UNUSED = {"libsqlite3-sys": ("sqlcipher/",)}
# Public-domain code compiled in with no licence file: its own words in place of one, from the
# first line to the last given here, taken from its source.
DEDICATED = {"libsqlite3-sys": ("SQLite", "sqlite3/sqlite3.c",
                                "The author disclaims copyright", "never taking more than you give.")}

def crates():
    for line in open(os.path.join(work, "crates")):
        head, where = line.rstrip("\n").split("\t")
        _, name, version = head.split(" ")
        yield name, version, where

def files_in(name, root):
    found = []
    for at, dirs, names in os.walk(root):
        dirs[:] = sorted(d for d in dirs if d.lower() not in SKIP)
        for n in sorted(names):
            rel = os.path.relpath(os.path.join(at, n), root)
            if NAMED.match(n) and not CODE.search(n) and not rel.startswith(UNUSED.get(name, ())):
                found.append(rel)
    return found

def dedication(name, root):
    what, rel, first, last = DEDICATED[name]
    lines, taking = [], False
    for line in open(os.path.join(root, rel), encoding="utf-8", errors="replace"):
        line = re.sub(r"^\s*\*\*\s?", "", line.rstrip())
        taking = taking or first in line
        if taking:
            lines.append(line)
            if last in line:
                return what, rel, "\n".join(lines)
    sys.exit(f"{name} no longer says, in {rel}, what {what} is dedicated under; look at it by hand.")

def declared(root):
    text = open(os.path.join(root, "Cargo.toml"), encoding="utf-8").read()
    package = text.split("[package]", 1)[1].split("\n[", 1)[0]
    licence = re.search(r'^license\s*=\s*"([^"]*)"', package, re.M)
    authors = re.search(r'^authors\s*=\s*\[(.*?)\]', package, re.M | re.S)
    return (licence.group(1) if licence else None,
            re.findall(r'"([^"]*)"', authors.group(1)) if authors else [])

def ids(expression):
    return [t for t in re.split(r"[\s()/]+", expression) if t and t not in ("OR", "AND", "WITH")]

if mode == "needs":
    needed = set()
    for name, version, where in crates():
        if not files_in(name, where):
            licence, _ = declared(where)
            if not licence:
                sys.exit(f"{name} {version} has no licence file and declares no licence; look at it by hand.")
            needed.update(ids(licence))
    print("\n".join(sorted(needed)))
    sys.exit()

rule = "=" * 80
texts, order, bare, dedicated = {}, [], [], []
for name, version, where in crates():
    found = files_in(name, where)
    if not found:
        bare.append((name, version) + declared(where))
    if name in DEDICATED:
        dedicated.append((name, version) + dedication(name, where))
    for rel in found:
        body = open(os.path.join(where, rel), "rb").read().decode("utf-8", "replace").strip("\n")
        key = hashlib.sha256(body.encode()).hexdigest()
        if key not in texts:
            texts[key] = (body, [])
            order.append(key)
        texts[key][1].append(f"{name} {version}: {rel}")

out = sys.stdout
if bare:
    print(rule, file=out)
    print("Crates that publish no licence file, with the licence they declare and their authors", file=out)
    print("(each licence's standard text is at the end)", file=out)
    print(file=out)
    for name, version, licence, authors in bare:
        print(f"{name} {version}: {licence}" + (f"; {', '.join(authors)}" if authors else ""), file=out)
    print(file=out)
for key in order:
    body, carriers = texts[key]
    print(rule, file=out)
    for c in carriers:
        print(c, file=out)
    print(file=out)
    print(body, file=out)
    print(file=out)
for name, version, what, rel, words in dedicated:
    print(rule, file=out)
    print(f"{name} {version}: {what}, in the public domain, from {rel}", file=out)
    print(file=out)
    print(words, file=out)
    print(file=out)
for spdx in sorted({i for b in bare for i in ids(b[2])}):
    print(rule, file=out)
    print(f"{spdx}: its standard text, from SPDX's licence list", file=out)
    print(file=out)
    print(open(os.path.join(work, f"spdx-{spdx}.txt"), encoding="utf-8").read().strip("\n"), file=out)
    print(file=out)
PY

while read -r spdx; do
  [[ -n "$spdx" ]] && fetch "$work/spdx-$spdx.txt" "https://raw.githubusercontent.com/spdx/license-list-data/$spdx_version/text/$spdx.txt"
done < <(python3 -I "$work/notices.py" needs "$work")

rule() { printf '%s\n' "================================================================================"; }
{
  echo "Third-party licences and notices for Vaultwarden $vaultwarden_version and its web vault"
  echo "$web_vault_version, as carried by Uncloud"
  echo
  echo "Vaultwarden is AGPL-3.0-only, carried unmodified as a program of its own. Its source is"
  echo "https://github.com/dani-garcia/vaultwarden/tree/$vaultwarden_commit (the $vaultwarden_version tag),"
  echo "which scripts/build-vaultwarden.sh builds with the features $features. Its licence is"
  echo "below, and beside the binary as vaultwarden-LICENSE.txt."
  echo
  echo "The web vault is Bitwarden's web client, GPL-3.0, carried unmodified as Vaultwarden's"
  echo "maintainers build it: the open-source edition (dist:oss:selfhost), without the code under"
  echo "the Bitwarden License. Its source is https://github.com/bitwarden/clients/tree/web-$web_vault_version"
  echo "with the changes in https://github.com/dani-garcia/bw_web_builds/tree/$web_vault_version. Both"
  echo "licences are below, with the notices its bundled JavaScript carries."
  echo
  echo "Compiled into Vaultwarden are Rust $rust_release's standard library and the crates below, as"
  echo "Cargo resolves Vaultwarden's lockfile for macOS on Apple silicon and on Intel. Not every"
  echo "build links every crate; this lists them all. Each one's licence, notice, copyright and"
  echo "patents files follow, from the source it was built from. A text that's the same word for"
  echo "word in several crates is given once, under all of them."
  echo
  echo "Generated by scripts/cargo-notices.sh. Don't edit it by hand."
  echo
  echo "rust $rust_release"
  cut -f1 "$work/crates"
  echo
  rule
  echo "Vaultwarden $vaultwarden_version: LICENSE.txt"
  echo
  cat "$work/arm64/vaultwarden-LICENSE.txt"
  echo
  rule
  echo "The web vault $web_vault_version: bw_web_builds LICENSE.txt"
  echo
  cat "$work/web-LICENSE.txt"
  echo
  rule
  echo "The web vault $web_vault_version: bitwarden/clients LICENSE.txt"
  echo
  cat "$work/clients-LICENSE.txt"
  echo
  while IFS= read -r -d '' bundled; do
    rule
    echo "The web vault $web_vault_version: ${bundled#"$work/arm64/"}"
    echo
    cat "$bundled"
    echo
  done < <(find "$work/arm64/web-vault" -name '*.LICENSE.txt' -type f -print0 | sort -z)
  for file in LICENSE-APACHE LICENSE-MIT COPYRIGHT; do
    rule
    echo "Rust $rust_release (standard library): $file"
    echo
    cat "$work/rust-$file"
    echo
  done
  python3 -I "$work/notices.py" write "$work"
} > "$work/notices"

mv -f -- "$work/notices" "$notices"
echo "Wrote $notices: Rust $rust_release and $(grep -c '^crate ' "$notices") crates"
