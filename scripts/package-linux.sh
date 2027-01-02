#!/usr/bin/env bash
# Builds the uncloud command for a Linux computer with no screen, with the Syncthing it runs beside it:
#
#   scripts/package-linux.sh [linux-x64|linux-arm64]
#
# Makes artifacts/Uncloud-<runtime>-<version>.tar.gz, which scripts/linux/install.sh downloads and puts in
# place, and artifacts/Uncloud-<runtime>.json saying which version it is and its SHA-256. Either can be
# built on Linux or a Mac: nothing in it is compiled for the computer it's built on.
set -euo pipefail
cd -- "$(dirname -- "$0")/.."
runtime="${1:-linux-x64}"
case "$runtime" in
  linux-x64) arch=amd64 ;;
  linux-arm64) arch=arm64 ;;
  *) echo "Choose linux-x64 or linux-arm64." >&2; exit 1 ;;
esac

# The same number as the Mac app built from the same commit.
UNCLOUD_VERSION="1.$(git rev-list --count HEAD)"
UNCLOUD_BUILD="$(git rev-parse --short HEAD)"
export UNCLOUD_VERSION UNCLOUD_BUILD

built="artifacts/$runtime"
rm -rf -- "$built" artifacts/"Uncloud-$runtime"-*.tar.gz "artifacts/Uncloud-$runtime.json"
folder="$built/uncloud"
mkdir -p "$folder"
# One file, but for SQLite's own library: hundreds of .dll files would only be more to go missing.
./scripts/dotnet.sh publish src/Uncloud.Cli -c Release -r "$runtime" --self-contained true \
  -p:PublishSingleFile=true -p:DebugType=none -p:GenerateDocumentationFile=false -o "$folder"
GOOS=linux GOARCH="$arch" ./scripts/fetch-syncthing.sh "$folder"
./scripts/go-notices.sh --check syncthing "$folder/syncthing"
cp scripts/linux/uncloud.service "$folder/"
# What came with what's in it. The tunnel, restic and Vaultwarden aren't, so neither are theirs.
mkdir "$folder/licenses"
cp LICENSE THIRD_PARTY_LICENSES.txt THIRD_PARTY_NOTICES.md THIRD_PARTY_NUGET_INVENTORY.json THIRD_PARTY_SYNCTHING.txt "$folder/licenses/"

archive="artifacts/Uncloud-$runtime-$UNCLOUD_VERSION.tar.gz"
# Without a Mac's extended attributes, which Linux would unpack as files of their own.
COPYFILE_DISABLE=1 tar --no-xattrs -czf "$archive" -C "$built" uncloud
if command -v sha256sum >/dev/null 2>&1; then
  sum="$(sha256sum "$archive" | cut -d' ' -f1)"
else
  sum="$(shasum -a 256 "$archive" | cut -d' ' -f1)"
fi
printf '{"version": "%s", "build": "%s", "sha256": "%s"}\n' "$UNCLOUD_VERSION" "$UNCLOUD_BUILD" "$sum" >"artifacts/Uncloud-$runtime.json"
echo "Built $archive ($(du -h "$archive" | cut -f1))"
