#!/usr/bin/env bash
# Builds uncloud-reader, which reads the words in PDFs, scans and photos on a Mac host, with what macOS
# already has (tools/uncloud-reader). It goes beside the published application, which is where the server
# looks for it. A Linux host has no use for it: there, PDFs are read with pdftotext where that's installed.
#
#   scripts/build-reader.sh [folder] [arm64|x86_64]
set -euo pipefail
cd -- "$(dirname -- "$0")/.."
uncloud_out="${1:-src/Homebase.Server/bin/Debug/net10.0}"
uncloud_arch="${2:-$(uname -m)}"
if [[ "$(uname -s)" != Darwin ]]; then
  echo "uncloud-reader is only for a Mac, and needs one to build." >&2
  exit 1
fi
mkdir -p -- "$uncloud_out"
xcrun swiftc -O -swift-version 5 -target "$uncloud_arch-apple-macos12.0" tools/uncloud-reader/main.swift -o "$uncloud_out/uncloud-reader"
echo "Built $uncloud_out/uncloud-reader"
