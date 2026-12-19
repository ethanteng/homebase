#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")/.."
homebase_runtime="${1:-osx-arm64}"
case "$homebase_runtime" in
  osx-arm64|osx-x64) ;;
  *) echo "Choose osx-arm64 or osx-x64." >&2; exit 1 ;;
esac
if [[ ! -d src/homebase-web/node_modules ]]; then
  npm --prefix src/homebase-web ci
fi
npm --prefix src/homebase-web run build
./scripts/dotnet.sh publish src/Homebase.Server -c Release -r "$homebase_runtime" --self-contained true -o "artifacts/$homebase_runtime"
# The tunnel travels with the application: reaching this host from outside the house should not
# start with installing somebody else's daemon.
case "$homebase_runtime" in
  osx-arm64) homebase_arch=arm64 ;;
  osx-x64) homebase_arch=amd64 ;;   # .NET calls it x64; Go calls it amd64.
esac
GOOS=darwin GOARCH="$homebase_arch" ./scripts/build-tunnel.sh "artifacts/$homebase_runtime"
# So does Syncthing: keeping people's computers in step shouldn't start with a brew install either.
GOOS=darwin GOARCH="$homebase_arch" ./scripts/fetch-syncthing.sh "artifacts/$homebase_runtime"
# And restic, for the backups that are on their way, which shouldn't start with an install either.
GOOS=darwin GOARCH="$homebase_arch" ./scripts/fetch-restic.sh "artifacts/$homebase_runtime"
# And Vaultwarden, for the password vault that's on its way (docs/vault.md), with the web vault it
# serves. Nothing starts it yet. There's no Mac release of it to fetch, so it's built from source,
# which takes minutes: into a folder of its own, which CI keeps between runs, since it only changes
# when build-vaultwarden.sh does.
vault="artifacts/vault-$homebase_runtime"
GOOS=darwin GOARCH="$homebase_arch" ./scripts/build-vaultwarden.sh "$vault"
rm -rf -- "artifacts/$homebase_runtime/web-vault"
cp -- "$vault/vaultwarden" "$vault/vaultwarden-LICENSE.txt" "artifacts/$homebase_runtime/"
cp -R -- "$vault/web-vault" "artifacts/$homebase_runtime/"
# And what reads PDFs, scans and photos, for apps that may search what's in files (docs/connected-apps.md).
# It's ours, with nothing in it but what macOS has, and only a Mac can build it. Without it those are
# found by their names.
if [[ "$(uname -s)" == Darwin ]]; then
  case "$homebase_runtime" in
    osx-arm64) ./scripts/build-reader.sh "artifacts/$homebase_runtime" arm64 ;;
    osx-x64) ./scripts/build-reader.sh "artifacts/$homebase_runtime" x86_64 ;;
  esac
else
  echo "Not a Mac, so this has no uncloud-reader: PDFs, scans and photos will be found only by their names." >&2
fi
# Each carries the licences and notices of what's compiled into it in a THIRD_PARTY_* file that
# the app ships, and none goes in that links anything its file doesn't cover.
./scripts/go-notices.sh --check tunnel "artifacts/$homebase_runtime/uncloud-tunnel"
./scripts/go-notices.sh --check syncthing "artifacts/$homebase_runtime/syncthing"
./scripts/go-notices.sh --check restic "artifacts/$homebase_runtime/restic"
./scripts/cargo-notices.sh --check vaultwarden "$vault/vaultwarden.crates"
