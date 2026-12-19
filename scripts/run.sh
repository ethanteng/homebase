#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")/.."
if [[ ! -d src/homebase-web/node_modules ]]; then
  npm --prefix src/homebase-web ci
fi
npm --prefix src/homebase-web run build
# Syncthing comes with Uncloud rather than from the host's package manager. Without it everything
# but syncing people's computers still works, so a failed download (offline, say) is only a warning.
./scripts/fetch-syncthing.sh || echo "Continuing without a bundled Syncthing; My computers will say what's missing." >&2
# So does restic, for the backups that are on their way. Nothing runs it yet, so missing it costs
# nothing today.
./scripts/fetch-restic.sh || echo "Continuing without a bundled restic, which nothing uses yet." >&2
# On a Mac, what reads PDFs, scans and photos for apps that may search what's in files, which needs Xcode's
# command line tools to build.
if [[ "$(uname -s)" == Darwin && ! src/Homebase.Server/bin/Debug/net10.0/uncloud-reader -nt tools/uncloud-reader/main.swift ]]; then
  ./scripts/build-reader.sh || echo "Continuing without uncloud-reader; PDFs, scans and photos are found only by their names." >&2
fi
exec ./scripts/dotnet.sh run --project src/Homebase.Server --no-launch-profile
