#!/bin/bash
# Can Proton Mail Bridge run on an Uncloud host the way Uncloud runs its helpers: in Uncloud's own hidden
# account (_uncloud), started by launchd at boot, with nobody signed in at the Mac?
#
# Bridge keeps its vault (your Proton sign-in, and the key to its copy of your mail) encrypted with a key
# it puts in the macOS Keychain. _uncloud has no Keychain of its own and no login session. Bridge's source
# says that when it can't use a keychain it carries on with an unencrypted vault rather than refusing to
# start. This finds out which actually happens, and whether Bridge then serves IMAP.
#
# Everything it makes is in "/Library/Application Support/Uncloud/MailSpike" and one launchd job,
# life.uncloud.mailspike.bridge, and `clean` takes both away. It doesn't touch Uncloud itself.
#
#   sudo ./bridge-host-check.sh login    Bridge's own command line, as Uncloud's account. Type `login`
#                                        (your Proton address, password, and code if you use one), then
#                                        `info` (note Bridge's password and its IMAP port), then `exit`.
#   sudo ./bridge-host-check.sh serve    Starts Bridge in the background as Uncloud's account, from
#                                        launchd, with nobody's session behind it: the way Uncloud would.
#        ./bridge-host-check.sh imap [port]
#                                        Signs in to that Bridge over IMAP (with curl) and opens the
#                                        inbox. Asks for your Proton address, then Bridge's password.
#   sudo ./bridge-host-check.sh report   Says whether Bridge's vault is encrypted, and what its logs say
#                                        about the keychain. `login` and `serve` end with this too.
#   sudo ./bridge-host-check.sh stop     Stops the background Bridge.
#   sudo ./bridge-host-check.sh clean    Stops it and deletes everything this made, Bridge's copy of
#                                        your mail included.
#
# Needs Proton Mail Bridge in /Applications, which needs a paid Proton plan. Runs with macOS's own bash.
set -euo pipefail
PATH=/usr/bin:/bin:/usr/sbin:/sbin
export PATH

base="/Library/Application Support/Uncloud"
spike="$base/MailSpike"
bridge_data="$spike/Library/Application Support/protonmail/bridge-v3"
label=life.uncloud.mailspike.bridge
plist="/Library/LaunchDaemons/$label.plist"
app="/Applications/Proton Mail Bridge.app"

fail() {
  printf '❌ %s\n' "$*" >&2
  exit 1
}

say() { printf '%s\n' "$*"; }

need_root() {
  [ "$(id -u)" -eq 0 ] || fail "Run this with sudo: it acts as Uncloud's own account."
}

# The account Uncloud runs as, as Uncloud's own setup recorded it.
account() {
  local name=_uncloud
  [ -f "$base/account" ] && name="$(cat "$base/account")"
  dscl . -read "/Users/$name" UniqueID >/dev/null 2>&1 ||
    fail "There's no $name account here. Is Uncloud set up on this Mac in an account of its own?"
  printf '%s' "$name"
}

launcher() {
  local candidate
  for candidate in "$app/Contents/MacOS/Proton Mail Bridge" "$app/Contents/MacOS/bridge"; do
    [ -x "$candidate" ] && { printf '%s' "$candidate"; return; }
  done
  fail "Proton Mail Bridge isn't in /Applications. Install it from proton.me/mail/bridge first."
}

make_home() {
  local who="$1"
  [ -d "$base" ] || fail "$base isn't here. Is Uncloud set up on this Mac in an account of its own?"
  install -d -o "$who" -g "$who" -m 700 "$spike" "$spike/tmp"
}

bridge_pids() {
  pgrep -u "$1" -f "Proton Mail Bridge.app|protonmail/bridge-v3/updates" 2>/dev/null || true
}

cmd_login() {
  need_root
  local who exe
  who="$(account)"
  exe="$(launcher)"
  make_home "$who"
  say "Starting Bridge's command line as $who, with $spike as its home."
  say "Type: login   (Proton address, password, code)"
  say "then: info    (note Bridge's password and its IMAP port)"
  say "then: exit"
  say ""
  # sudo starts it in this Terminal's session, which isn't quite launchd's; serve is the faithful test.
  (cd "$spike" && sudo -u "$who" env -i HOME="$spike" TMPDIR="$spike/tmp/" PATH="$PATH" "$exe" --cli) || true
  say ""
  cmd_report
}

cmd_serve() {
  need_root
  local who exe pids waited
  who="$(account)"
  exe="$(launcher)"
  make_home "$who"
  [ -z "$(bridge_pids "$who")" ] || fail "Bridge is already running as $who. Run stop first."

  cat >"$plist.new" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>$label</string>
  <key>ProgramArguments</key><array><string>$exe</string><string>--noninteractive</string></array>
  <key>UserName</key><string>$who</string>
  <key>GroupName</key><string>$who</string>
  <key>WorkingDirectory</key><string>$spike</string>
  <key>EnvironmentVariables</key>
  <dict>
    <key>HOME</key><string>$spike</string>
    <key>TMPDIR</key><string>$spike/tmp/</string>
  </dict>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><false/>
  <key>StandardOutPath</key><string>$spike/launchd.log</string>
  <key>StandardErrorPath</key><string>$spike/launchd.log</string>
</dict>
</plist>
PLIST
  plutil -lint "$plist.new" >/dev/null || fail "The launchd job written for Bridge isn't valid."
  chown root:wheel "$plist.new"
  chmod 644 "$plist.new"
  mv "$plist.new" "$plist"
  launchctl bootout "system/$label" 2>/dev/null || true
  launchctl bootstrap system "$plist"
  say "Started Bridge from launchd as $who. Waiting for it to listen…"

  waited=0
  while [ "$waited" -lt 60 ]; do
    pids="$(bridge_pids "$who" | paste -sd, -)"
    if [ -n "$pids" ] && lsof -nP -a -p "$pids" -iTCP -sTCP:LISTEN >/dev/null 2>&1; then
      say "✅ Bridge is listening, after about $waited seconds:"
      lsof -nP -a -p "$pids" -iTCP -sTCP:LISTEN | awk 'NR > 1 { print "   " $1 " " $9 }'
      say "The lower port near 1143 is IMAP, the one near 1025 is SMTP. Next: ./bridge-host-check.sh imap <IMAP port>"
      say ""
      cmd_report
      return
    fi
    sleep 2
    waited=$((waited + 2))
  done
  say "❌ Bridge wasn't listening after a minute. What launchd caught:"
  tail -n 20 "$spike/launchd.log" 2>/dev/null | sed 's/^/   /' || true
  say ""
  cmd_report
}

cmd_imap() {
  local port="${1:-1143}" user
  printf 'Proton address: '
  read -r user
  say "curl asks for Bridge's password for it next (Bridge's, not your Proton password)."
  # --insecure because Bridge's certificate is its own; this only ever talks to this Mac.
  if curl --silent --show-error --ssl-reqd --insecure --max-time 60 --user "$user" \
       "imap://127.0.0.1:$port/" --request 'EXAMINE INBOX'; then
    say "✅ Signed in to Bridge over IMAP and opened the inbox (the EXISTS line is how many messages it holds)."
  else
    say "❌ Couldn't sign in to Bridge over IMAP on port $port."
  fi
}

cmd_report() {
  need_root
  local who logs
  who="$(account)"
  say "What Bridge made, as $who:"
  if [ -f "$bridge_data/insecure/vault.enc" ]; then
    say "   ⚠️ Its vault is NOT encrypted (bridge-v3/insecure): it couldn't use a keychain as $who."
    say "      Only $who (and root) can read it, which is how Uncloud protects everybody's files already."
  elif [ -f "$bridge_data/vault.enc" ]; then
    say "   🔐 Its vault is encrypted, with a key it put in a keychain."
  else
    say "   No vault yet: Bridge hasn't run as $who, or stopped before making one."
  fi

  say "   Keychains $who has:"
  (cd "$spike" 2>/dev/null && sudo -u "$who" env -i HOME="$spike" security list-keychains -d user 2>&1 | sed 's/^/      /') || true

  logs="$bridge_data/logs"
  if [ -d "$logs" ]; then
    say "   What its logs say about the keychain and the vault (newest last):"
    find "$logs" -type f -name '*.log' -print0 2>/dev/null | xargs -0 grep -h -i -E 'keychain|vault' 2>/dev/null |
      tail -n 15 | cut -c 1-220 | sed 's/^/      /' || true
  fi
  if pgrep -u "$who" -f "Proton Mail Bridge.app|protonmail/bridge-v3/updates" >/dev/null 2>&1; then
    say "   Bridge is running as $who now."
  fi
}

cmd_stop() {
  need_root
  launchctl bootout "system/$label" 2>/dev/null && say "Stopped the background Bridge." || say "No background Bridge was running."
  rm -f "$plist"
}

cmd_clean() {
  need_root
  local who
  who="$(account)"
  cmd_stop
  pkill -u "$who" -f "Proton Mail Bridge.app|protonmail/bridge-v3/updates" 2>/dev/null || true
  case "$spike" in
    "/Library/Application Support/Uncloud/MailSpike") rm -rf "$spike" ;;
    *) fail "Won't delete $spike: it isn't where this keeps its things." ;;
  esac
  say "Deleted $spike, Bridge's copy of your mail and its sign-in with it."
  say "Bridge signed in to Proton as a new session. Your Proton account's security settings list sessions,"
  say "if you want to end that one there too."
}

case "${1:-}" in
  login) cmd_login ;;
  serve) cmd_serve ;;
  imap) shift; cmd_imap "$@" ;;
  report) cmd_report ;;
  stop) cmd_stop ;;
  clean) cmd_clean ;;
  *) sed -n '2,/^set -euo/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'; exit 2 ;;
esac
