#!/usr/bin/env bash
# Builds Vaultwarden, the Bitwarden-compatible server behind Uncloud's password manager, and puts
# it beside the application with the web vault it serves. Vaultwarden publishes Docker images and
# no Mac binaries, so unlike Syncthing and restic it's built here, from source.
#
# Pinned: the release, the commit its tag pointed at when it was pinned, and the web vault — the
# version Vaultwarden's own images carry (docker/DockerSettings.yaml at that tag) and its archive's
# SHA-256, taken after checking the archive's .asc against the Vaultwarden Security key
# (13BB 3A34 C9E3 8025 8CE4  3D59 5CB1 50B3 1F64 26BC, security@vaultwarden.org on
# keys.openpgp.org) and the release's own sha256sums.txt. A tag that has moved or an archive that
# doesn't match is refused, so what ships is what was checked, and moving to a new version is a
# reviewed change to this file.
#
#   scripts/build-vaultwarden.sh [output directory]
#
# Into the output directory go vaultwarden, its licence as vaultwarden-LICENSE.txt, the web vault
# as web-vault/, and vaultwarden.crates: the Rust release and every crate linked into this build,
# each with where its source was. A Rust binary doesn't record what it links, as a Go binary does,
# so this is read from the pinned lockfile as Cargo resolved it for this target and these features,
# and scripts/cargo-notices.sh checks and writes THIRD_PARTY_VAULTWARDEN.txt from it.
#
# GOOS and GOARCH choose the platform, as for the other helpers; they default to this machine's.
# It needs rustup (brew install rustup), which fetches the Rust release Vaultwarden pins. The
# source and the build are kept in artifacts/vaultwarden, or UNCLOUD_VAULTWARDEN_WORK, since a
# build from nothing takes a while: every dependency, linked whole (lto = "fat").
set -euo pipefail
cd -- "$(dirname -- "$0")/.."

vaultwarden_version="1.38.0"
vaultwarden_commit="d9c15a57f626348db121e48341e2a4c6b56b5547"
web_vault_version="v2026.11.5"
web_vault_sha256="fe02e89015cc97632db06f9f785c189dc421f021f4cbfc9749ef0162ca52c99d"
# SQLite compiled in, so the binary needs nothing from Homebrew or anywhere else that a Mac doesn't
# already have. Its cryptography, AWS-LC, is always compiled in: aws-lc-sys carries the source.
features="sqlite"
# The oldest macOS the app opens on: LSMinimumSystemVersion in package-macos-app.sh.
export MACOSX_DEPLOYMENT_TARGET=12.0

uncloud_out="${1:-src/Homebase.Server/bin/Debug/net10.0}"
work="${UNCLOUD_VAULTWARDEN_WORK:-artifacts/vaultwarden}"

goos="${GOOS:-$(uname -s | tr '[:upper:]' '[:lower:]')}"
goarch="${GOARCH:-$(uname -m)}"
case "$goos" in
  darwin) os=apple-darwin ;;
  *) echo "Uncloud only builds Vaultwarden for macOS so far, not $goos." >&2; exit 1 ;;
esac
case "$goarch" in
  arm64|aarch64) target="aarch64-$os" ;;
  amd64|x86_64) target="x86_64-$os" ;;
  *) echo "Uncloud doesn't build Vaultwarden for $goarch." >&2; exit 1 ;;
esac

mkdir -p -- "$uncloud_out" "$work"
uncloud_out="$(cd -- "$uncloud_out" && pwd)"
work="$(cd -- "$work" && pwd)"
stamp="$uncloud_out/vaultwarden.version"
if [[ -x "$uncloud_out/vaultwarden" && -f "$uncloud_out/web-vault/index.html" && -f "$stamp" \
  && -f "$uncloud_out/vaultwarden.crates" && -f "$uncloud_out/vaultwarden-LICENSE.txt" \
  && "$(cat "$stamp")" == "$vaultwarden_version $web_vault_version $target" ]]; then
  echo "Vaultwarden $vaultwarden_version with web vault $web_vault_version ($target) is already in $uncloud_out"
  exit 0
fi

# Homebrew links rustup itself but keeps its cargo out of the PATH, because it would clash with
# Homebrew's own rust; so it's cargo that's looked for, and rustup beside it.
if ! command -v cargo >/dev/null 2>&1 || ! command -v rustup >/dev/null 2>&1; then
  for candidate in /opt/homebrew/opt/rustup/bin /usr/local/opt/rustup/bin "$HOME/.cargo/bin"; do
    if [[ -x "$candidate/cargo" && -x "$candidate/rustup" ]]; then PATH="$candidate:$PATH"; break; fi
  done
fi
if ! command -v cargo >/dev/null 2>&1 || ! command -v rustup >/dev/null 2>&1; then
  echo "Building Vaultwarden needs rustup: brew install rustup, or https://rustup.rs." >&2
  exit 1
fi

source="$work/src"
if [[ ! -d "$source/.git" ]] || [[ "$(git -C "$source" rev-parse HEAD)" != "$vaultwarden_commit" ]]; then
  rm -rf -- "$source"
  echo "Fetching Vaultwarden $vaultwarden_version"
  git -c advice.detachedHead=false clone --quiet --depth 1 --branch "$vaultwarden_version" \
    https://github.com/dani-garcia/vaultwarden.git "$source"
fi
actual="$(git -C "$source" rev-parse HEAD)"
if [[ "$actual" != "$vaultwarden_commit" ]]; then
  echo "Vaultwarden's $vaultwarden_version tag is $actual now, not $vaultwarden_commit as pinned. Refusing it." >&2
  exit 1
fi

# The Rust release Vaultwarden tests with, from its rust-toolchain.toml, with this target's library.
channel="$(sed -n 's/^channel[[:space:]]*=[[:space:]]*"\(.*\)"/\1/p' "$source/rust-toolchain.toml")"
rustup toolchain install "$channel" --profile minimal --target "$target" --no-self-update >/dev/null

echo "Building Vaultwarden $vaultwarden_version for $target with Rust $channel"
# What `vaultwarden --version` prints. build.rs reads this, and otherwise asks git: a clone that
# has no tag compiles in "(Version info from Git not present)" instead of the release that was pinned.
export VW_VERSION="$vaultwarden_version"
( cd -- "$source" && CARGO_TARGET_DIR="$work/target" \
  cargo "+$channel" build --locked --release --features "$features" --target "$target" )
built="$work/target/$target/release/vaultwarden"

# Anything it links beyond what macOS itself provides would be missing on somebody else's Mac.
outside="$(otool -L "$built" | tail -n +2 | awk '{print $1}' | grep -v -e '^/usr/lib/' -e '^/System/Library/' || true)"
if [[ -n "$outside" ]]; then
  echo "Vaultwarden links libraries a Mac doesn't have:" >&2
  echo "$outside" >&2
  exit 1
fi

# What's linked in: from Vaultwarden, every crate reached through ordinary dependencies, for this
# target and these features, as the lockfile has them. A procedural macro runs in the compiler and
# leaves nothing in the binary, so neither it nor what only it depends on is counted; nor is
# anything only a test uses, nor a build script's tools. The exception is a build script's *-src
# crate, which by Rust's convention carries C source the build compiles and links in, as openssl-src
# did for OpenSSL until 1.38.0. The workspace's own crates are Vaultwarden.
crates="$work/crates-$target"
( cd -- "$source" && cargo "+$channel" metadata --format-version 1 --locked --features "$features" \
  --filter-platform "$target" ) | python3 -I -c '
import json, os, sys
channel = sys.argv[1]
meta = json.load(sys.stdin)
packages = {p["id"]: p for p in meta["packages"]}
nodes = {n["id"]: n for n in meta["resolve"]["nodes"]}
macro = lambda p: any("proc-macro" in t["kind"] for t in p["targets"])
seen, todo = set(), [meta["resolve"]["root"]]
while todo:
    at = todo.pop()
    if at in seen or macro(packages[at]):
        continue
    seen.add(at)
    for d in nodes[at]["deps"]:
        kinds = {k["kind"] for k in d["dep_kinds"]}
        if None in kinds:
            todo.append(d["pkg"])
        elif "build" in kinds and packages[d["pkg"]]["name"].endswith("-src"):
            seen.add(d["pkg"])
print("rust %s" % channel)
for at in sorted(seen, key=lambda i: (packages[i]["name"], packages[i]["version"])):
    p = packages[at]
    if p["source"] is not None:
        print("crate %s %s\t%s" % (p["name"], p["version"], os.path.dirname(p["manifest_path"])))
' "$channel" > "$crates"

archive_name="bw_web_$web_vault_version.tar.gz"
archive="$work/$archive_name"
if [[ ! -f "$archive" ]] || [[ "$(shasum -a 256 "$archive" | awk '{print $1}')" != "$web_vault_sha256" ]]; then
  echo "Fetching the web vault $web_vault_version"
  curl -fsSL --retry 3 -o "$archive.part" \
    "https://github.com/dani-garcia/bw_web_builds/releases/download/$web_vault_version/$archive_name"
  mv -- "$archive.part" "$archive"
fi
actual="$(shasum -a 256 "$archive" | awk '{print $1}')"
if [[ "$actual" != "$web_vault_sha256" ]]; then
  rm -f -- "$archive"
  echo "The web vault archive's SHA-256 is $actual, not $web_vault_sha256 as pinned. Refusing it." >&2
  exit 1
fi

rm -rf -- "$uncloud_out/web-vault" "$uncloud_out/vaultwarden" "$uncloud_out/vaultwarden.crates" \
  "$uncloud_out/vaultwarden-LICENSE.txt"
tar -xzf "$archive" -C "$uncloud_out"
if [[ ! -f "$uncloud_out/web-vault/index.html" ]]; then
  echo "The web vault archive didn't hold web-vault/index.html." >&2
  exit 1
fi
# Source maps are half of it (81 of 161 MB) and only ever read by a browser's developer tools,
# which carry on without them.
find "$uncloud_out/web-vault" -name '*.map' -type f -delete
cp -- "$built" "$uncloud_out/vaultwarden"
install -m 0644 "$source/LICENSE.txt" "$uncloud_out/vaultwarden-LICENSE.txt"
cp -- "$crates" "$uncloud_out/vaultwarden.crates"
echo "$vaultwarden_version $web_vault_version $target" > "$stamp"
echo "Built Vaultwarden $vaultwarden_version ($target) into $uncloud_out"
