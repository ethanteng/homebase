#!/usr/bin/env bash
# Opens a built Uncloud.app the way a person would, and fails if it doesn't stay open. First as a
# Mac nobody has set up: the menu bar item, the setup window and a few status checks run, which is
# where a crash on opening shows up. Then as the host: the app starts the server it carries, which
# has to answer. Everything either writes goes in a throwaway home folder.
#
#   scripts/smoke-macos-app.sh artifacts/app-osx-arm64/Uncloud.app
set -euo pipefail
app="$(cd -- "${1:?Give the path to Uncloud.app.}" && pwd)"
home="$(mktemp -d)"
support="$home/Library/Application Support/Uncloud"
log="$support/uncloud.log"

stop() {
  # The app, and the server and Syncthing it started, all run from inside the bundle.
  pkill -f "$app/Contents/MacOS/" 2>/dev/null || true
  sleep 2
}
trap stop EXIT

fail() {
  echo "$1" >&2
  echo "--- what it printed" >&2
  cat "$home/output.txt" >&2 || true
  echo "--- uncloud.log" >&2
  cat "$log" >&2 2>/dev/null || true
  exit 1
}

open_app() {
  HOME="$home" "$app/Contents/MacOS/Uncloud" >>"$home/output.txt" 2>&1 &
  pid=$!
}

check_log() {
  if [[ -f "$log" ]] && grep -Eq '^[0-9-]+ [0-9:]+ (Critical|Error) ' "$log"; then fail "Uncloud logged an error $1."; fi
}

# Vaultwarden is carried but nothing starts it yet (docs/vault.md). It has to be there and run,
# and to report a version: a build that could not read its tag prints
# "Vaultwarden (Version info from Git not present)", which is not one.
# The web vault it serves is in Resources, where package-macos-app.sh puts it, and Vaultwarden is
# asked for it there: it reports the web vault's version from the folder it's given, as it will
# when phase 3 starts it.
web_vault="$app/Contents/Resources/web-vault"
[[ -f "$web_vault/index.html" ]] || fail "The app has no web vault in Contents/Resources."
vault_said="$(WEB_VAULT_FOLDER="$web_vault" "$app/Contents/MacOS/vaultwarden" --version 2>/dev/null)" || true
vault_version="$(sed -n 1p <<<"$vault_said")"
web_vault_version="$(sed -n 2p <<<"$vault_said")"
[[ "$vault_version" == Vaultwarden\ [0-9]* ]] || fail "The Vaultwarden in the app doesn't run, or has no version: ${vault_version:-it printed nothing}."
[[ "$web_vault_version" == Web-Vault\ [0-9]* ]] || fail "Vaultwarden can't read the web vault in Contents/Resources: ${web_vault_version:-it said nothing of one}."
echo "Carries $vault_version, and reads its $web_vault_version from Contents/Resources."

# What reads PDFs, scans and photos. It answers a line with a line, whatever it's asked, and ends when
# there's no more to read.
reader_said="$(echo '{"path":"/nowhere.pdf"}' | "$app/Contents/MacOS/uncloud-reader" 2>/dev/null)" || true
[[ "$reader_said" == *'"problem"'* ]] || fail "The uncloud-reader in the app doesn't run: ${reader_said:-it answered nothing}."
echo "Carries an uncloud-reader that answers."

open_app
sleep 20
kill -0 "$pid" 2>/dev/null || fail "Uncloud quit on opening."
check_log "on opening"
stop
echo "Opened on a Mac that isn't set up, and stayed open."

mkdir -p "$support"
echo '{ "mode": "Host" }' >"$support/desktop.json"
open_app
for _ in $(seq 1 60); do
  if curl -fsS http://127.0.0.1:5210/api/health >/dev/null 2>&1; then
    kill -0 "$pid" 2>/dev/null || fail "Uncloud quit after starting the server."
    check_log "as the host"
    echo "Opened as the host, and the server it carries answered."
    exit 0
  fi
  kill -0 "$pid" 2>/dev/null || fail "Uncloud quit on opening as the host."
  sleep 1
done
fail "The server Uncloud carries didn't answer within a minute."
