#!/usr/bin/env bash
# Runs an Uncloud of its own to try calls on, with a LiveKit key you type in (docs/calls.md, Trying it on one host):
#
#   tools/call-test/run.sh          opened to the internet with Uncloud's own tunnel, for other people and phones
#   tools/call-test/run.sh --here   for this computer only
#
# It has its own accounts and files, in .local/call-test, and never touches another Uncloud. The key is only kept in
# memory, so it's asked for each time. Ctrl-C stops it and closes the way in.
set -euo pipefail
cd -- "$(dirname -- "$0")/../.."

port=5295
data="$PWD/.local/call-test"
mkdir -p "$data/files"

if lsof -nP -iTCP:"$port" -sTCP:LISTEN >/dev/null 2>&1; then
  echo "It's already running, at http://localhost:$port. Stop that one first, with Ctrl-C in its terminal." >&2
  exit 1
fi
# The way in of one that didn't stop properly is still in the way of this one's.
pkill -f "uncloud-tunnel -target http://127\.0\.0\.1:$port " && sleep 1 || true

echo "From cloud.livekit.io, Settings, API keys:"
while true; do
  read -r -p "  URL (wss://…): " url
  url="$(printf '%s' "$url" | tr -d "[:space:]\"'")"
  url="${url/#https:/wss:}"
  [[ "$url" == *://* ]] || url="wss://$url"
  [[ "$url" =~ ^wss://[A-Za-z0-9.-]+\.[A-Za-z0-9.-]+/?$ || "$url" =~ ^ws://(localhost|127\.0\.0\.1)(:[0-9]+)?/?$ ]] && break
  echo "  That isn't the project's address. It looks like wss://something.livekit.cloud"
done
Homebase__Calls__LiveKit__Url="$url"
Homebase__Calls__LiveKit__Key="" Homebase__Calls__LiveKit__Secret=""
while [[ -z "$Homebase__Calls__LiveKit__Key" ]]; do read -r -p "  API key: " Homebase__Calls__LiveKit__Key; done
while [[ -z "$Homebase__Calls__LiveKit__Secret" ]]; do
  read -r -s -p "  API secret (not shown): " Homebase__Calls__LiveKit__Secret
  echo
done
export Homebase__Calls__LiveKit__Url Homebase__Calls__LiveKit__Key Homebase__Calls__LiveKit__Secret

export Homebase__Port="$port" Homebase__Syncthing__Port="$((port + 1000))" Homebase__Announce=false
export Homebase__ConfigDirectory="$data/config" Homebase__LogFile="$data/server.log"

if [[ "${1:-}" == --here ]]; then
  export Homebase__RemoteAccess__Provider=none
else
  # Under a name of its own rather than this computer's, whose certificates run out: Let's Encrypt gives a name five a week.
  # This one's is kept in .local/call-test, so deleting that folder uses up another.
  GOTOOLCHAIN="go$(awk '/^go /{print $2}' tools/uncloud-tunnel/go.mod)" ./scripts/build-tunnel.sh
  export Homebase__RemoteAccess__Provider=builtin Homebase__RemoteAccess__Hostname=uncloud-call-test
  # What it's waiting for and where it is go to the log, so they're said here too.
  touch "$data/server.log"
  said="$(wc -l < "$data/server.log")"
  (
    while kill -0 $$ 2>/dev/null; do
      now="$(wc -l < "$data/server.log")"
      if (( now > said )); then
        sed -n "$((said + 1)),${now}p" "$data/server.log" | sed -nE \
          -e 's|.*Open (https://[^ ]+) to allow it.*|>>> Allow it here, once: \1|p' \
          -e 's|.*Uncloud .*is reachable .*at (https://[^ ]+).*|>>> Open it at \1 and share call links from there.|p'
        said="$now"
      fi
      sleep 1
    done
  ) &
fi
echo "Your files folder for this one: $data/files"
echo "Once it's built, open http://localhost:$port on this computer to make the first account."
exec ./scripts/run.sh
