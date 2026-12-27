#!/usr/bin/env bash
# Installs the Linux command as somebody would and syncs with a real host, on two Linux computers made with Docker:
#
#   scripts/smoke-linux.sh [linux-x64|linux-arm64]
#
# Needs what scripts/package-linux.sh made for that kind of processor, which has to be this computer's. One
# container is the Uncloud host, the other a server with no screen, systemd and all. Both go at the end. The
# host is built from source here, since it's the pair of them that has to work.
set -euo pipefail
cd -- "$(dirname -- "$0")/.."
case "$(uname -m)" in x86_64) mine=linux-x64 ;; *) mine=linux-arm64 ;; esac
runtime="${1:-$mine}"
case "$runtime" in linux-x64) arch=amd64 ;; linux-arm64) arch=arm64 ;; *) echo "Choose linux-x64 or linux-arm64." >&2; exit 1 ;; esac

name="uncloud-smoke-$$"
work="$(mktemp -d "$PWD/artifacts/smoke.XXXXXX")"
step() { printf '\n== %s\n' "$*"; }
fail() {
  echo "FAILED: $*" >&2
  docker exec "$name-server" sh -c 'cat /tmp/connect.log; tail -n 40 /home/ada/.local/share/Uncloud/uncloud.log' >&2 || true
  docker logs --tail 30 "$name-host" >&2 || true
  exit 1
}
finish() {
  status=$?
  docker rm -f "$name-host" "$name-server" >/dev/null 2>&1 || true
  docker network rm "$name" >/dev/null 2>&1 || true
  rm -rf -- "$work"
  exit "$status"
}
trap finish EXIT

step "Building the two computers"
image() { docker build -q -t uncloud-smoke tests/linux-smoke >/dev/null; }
host() {
  ./scripts/dotnet.sh publish src/Homebase.Server -c Release -r "$runtime" --self-contained true -o artifacts/smoke-server >"$work/host.log" 2>&1 ||
    { cat "$work/host.log" >&2; return 1; }
  GOOS=linux GOARCH="$arch" ./scripts/fetch-syncthing.sh artifacts/smoke-server >/dev/null
}
image & image=$!
host & host=$!
wait "$image"
wait "$host"

# The release as CI publishes it, a newer one with the same program in it, one that was damaged, and one whose
# program stays up without becoming ready.
version="$(sed 's/.*"version": "\([^"]*\)".*/\1/' "artifacts/Uncloud-$runtime.json")"
release() { # folder version archive sum
  mkdir -p "$work/releases/$1"
  cp "$3" "$work/releases/$1/Uncloud-$runtime-$2.tar.gz"
  printf '{"version": "%s", "build": "test", "%s": "%s"}\n' "$2" "$runtime" "$4" >"$work/releases/$1/version.json"
}
sum() { if command -v sha256sum >/dev/null; then sha256sum "$1"; else shasum -a 256 "$1"; fi | cut -d' ' -f1; }
archive="artifacts/Uncloud-$runtime-$version.tar.gz"
release good "$version" "$archive" "$(sum "$archive")"
release newer 0.99997 "$archive" "$(sum "$archive")"
release damaged 0.99999 "$archive" "$(printf '%064d' 0)"
mkdir -p "$work/broken/uncloud"
# shellcheck disable=SC2016 # Its own first argument, not this script's.
printf '#!/bin/sh\n[ "$1" = self-test ] && exit 0\nexec sleep 30\n' >"$work/broken/uncloud/uncloud"
chmod +x "$work/broken/uncloud/uncloud"
sed 's/^TimeoutStartSec=.*/TimeoutStartSec=2/' scripts/linux/uncloud.service >"$work/broken/uncloud/uncloud.service"
COPYFILE_DISABLE=1 tar --no-xattrs -czf "$work/broken.tar.gz" -C "$work/broken" uncloud
release broken 0.99998 "$work/broken.tar.gz" "$(sum "$work/broken.tar.gz")"

docker network create "$name" >/dev/null
docker run -d --name "$name-host" --network "$name" --hostname uncloud-host --network-alias uncloud-host \
  -v "$PWD/artifacts/smoke-server:/app:ro" \
  -e Homebase__Bind=0.0.0.0 -e Homebase__AllowedHosts=uncloud-host \
  -e Homebase__PublicUrl=http://uncloud-host:5210 -e Homebase__ConfigDirectory=/config \
  uncloud-smoke sh -c 'mkdir -p /config /files && exec /app/Homebase.Server' >/dev/null
docker run -d --name "$name-server" --network "$name" --hostname garage --privileged --cgroupns=private \
  --tmpfs /run --tmpfs /run/lock -v "$PWD/scripts/linux/install.sh:/install.sh:ro" -v "$work/releases:/releases:ro" \
  uncloud-smoke >/dev/null

# On the host, signed in as Ada.
api() {
  local method="$1" path="$2"
  shift 2
  docker exec "$name-host" curl -fsS -b /tmp/jar -c /tmp/jar -X "$method" -H 'X-Homebase-Request: 1' \
    -H 'Content-Type: application/json' "$@" "http://127.0.0.1:5210$path"
}
# On the server, as Ada, the way ssh signs somebody in.
ada() { docker exec -u ada -w /home/ada -e HOME=/home/ada -e USER=ada "$name-server" bash -lc "$1"; }
until_true() { # seconds what command…
  local seconds="$1" what="$2"
  shift 2
  for _ in $(seq 1 $((seconds * 2))); do if "$@" >/dev/null 2>&1; then return 0; fi; sleep 0.5; done
  fail "$what"
}
get() { ada "UNCLOUD_RELEASE_URL=file:///releases/$1 sh /install.sh ${2:-}"; }
# Read whole and then looked at, here and below: something that stops reading early, as head and grep -q do, ends
# docker exec with an error of its own.
says() {
  local said
  said="$(ada 'uncloud status' 2>/dev/null || true)"
  [[ "${said%%$'\n'*}" == "$1" ]]
}
has() { [[ "$1" == *"$2"* ]]; }

until_true 60 "The host didn't start." docker exec "$name-host" curl -fsS http://127.0.0.1:5210/api/health
until_true 60 "systemd didn't start." docker exec "$name-server" systemctl is-active user.slice
signed_in() { docker exec "$name-server" systemctl start "user@$(docker exec "$name-server" id -u ada).service"; }
signed_in
api POST /api/setup -d '{"username": "ada", "displayName": "Ada", "password": "correct horse battery"}' >/dev/null
api PUT /api/host -d '{"path": "/files"}' >/dev/null
root="$(api GET /api/library | jq -r .rootPath)"
docker exec "$name-host" sh -c "mkdir -p '$root/Letters' '$root/letters' && echo from-host >'$root/Letters/one.txt' && echo lower >'$root/letters/two.txt'"

step "Installing"
if ada 'command -v uncloud' >/dev/null; then fail "It was there before it was installed."; fi
if get damaged; then fail "A damaged download was installed."; fi
ada '! test -e ~/.local/bin/uncloud && { ! test -d ~/.local/lib || ! ls -A ~/.local/lib | grep .; }' ||
  fail "A refused download left something behind."
ada 'mkdir -p ~/.local/bin && echo mine >~/.local/bin/uncloud'
if get good; then fail "It replaced somebody's own ~/.local/bin/uncloud."; fi
ada 'grep -qx mine ~/.local/bin/uncloud && rm ~/.local/bin/uncloud' || fail "It touched somebody's own ~/.local/bin/uncloud."
# Somewhere else by way of a link isn't its to write in, and neither it nor what refusing it made is left.
ada 'mkdir -p ~/elsewhere ~/.config && ln -s ~/elsewhere ~/.config/systemd'
if get good; then fail "It installed through a link."; fi
if ada 'XDG_CONFIG_HOME=~/.config/systemd/deeper sh /install.sh'; then fail "It installed through a link further up."; fi
# shellcheck disable=SC2016 # For the shell over there.
ada 'test -z "$(ls -A ~/elsewhere)" && test ! -e ~/.local/lib/uncloud && rm ~/.config/systemd && rmdir ~/elsewhere' ||
  fail "It wrote through a link."
busy="$(ada 'flock ~ sh /install.sh --uninstall' 2>&1 || true)"
has "$busy" "installation or removal is in progress" || fail "A concurrent uninstall was not locked out."
# A second process creates its own directory after the install has inspected the destinations.
# shellcheck disable=SC2016 # The script runs in the container.
ada 'mkdir ~/installer-test && cat >~/installer-test/curl <<"END"
#!/bin/sh
for url do :; done
case "$url" in
  *.tar.gz) mkdir "$HOME/.local/lib/uncloud" && echo mine >"$HOME/.local/lib/uncloud/note" ;;
esac
exec /usr/bin/curl "$@"
END
chmod +x ~/installer-test/curl'
# shellcheck disable=SC2016 # For the shell over there.
if ada 'PATH="$HOME/installer-test:$PATH" UNCLOUD_RELEASE_URL=file:///releases/good sh /install.sh'; then
  fail "It replaced another program created during the download."
fi
ada 'grep -qx mine ~/.local/lib/uncloud/note && rm ~/.local/lib/uncloud/note && rmdir ~/.local/lib/uncloud' ||
  fail "It touched a directory created during the download."
get good
has "$(ada 'uncloud version')" "$version" || fail "The version installed isn't $version."
has "$(get good)" "already here" || fail "Installing the same version again did it all again."
code=0; ada 'uncloud status' || code=$?
[[ "$code" == 3 ]] || fail "Before connecting, status ended with $code."

step "Connecting"
docker exec -d -u ada -w /home/ada -e HOME=/home/ada "$name-server" bash -lc 'uncloud connect http://uncloud-host:5210 >/tmp/connect.log 2>&1; echo "ended $?" >>/tmp/connect.log'
until_true 30 "It never said where to approve it." ada 'grep -q "pair=" /tmp/connect.log'
id="$(ada 'cat /tmp/connect.log' | sed -n 's/.*[?&]pair=\([A-Za-z0-9_-]*\).*/\1/p')"
[[ "$(api GET "/api/sync/pairing-requests/$id" | jq -r .name)" == garage ]] || fail "The host doesn't know it by its name."
api POST "/api/sync/pairing-requests/$id/approve" >/dev/null
until_true 30 "It didn't finish connecting." ada 'grep -q "^ended 0" /tmp/connect.log'
if ada 'grep " INF " /tmp/connect.log'; then fail "Syncthing's own log came out with what it says."; fi
ada 'cat /tmp/connect.log'
has "$(ada 'loginctl show-user ada --property=Linger')" Linger=yes || ada 'grep -q enable-linger /tmp/connect.log' ||
  fail "It won't outlast signing out, and didn't say so."

step "Syncing"
until_true 60 "The host's files didn't arrive." ada 'grep -qx from-host ~/Uncloud/Letters/one.txt'
until_true 30 "A folder whose name differs only in capitals didn't arrive." ada 'grep -qx lower ~/Uncloud/letters/two.txt'
ada 'echo from-server >~/Uncloud/Letters/back.txt'
until_true 60 "A file made here didn't reach the host." docker exec "$name-host" grep -qx from-server "$root/Letters/back.txt"
until_true 30 "It never said Up to date." says "Up to date"
ada 'uncloud status'
[[ "$(ada 'stat -c %a ~/.local/share/Uncloud')" == 700 ]] || fail "Others on this computer can read its key."

step "Pausing"
ada 'uncloud pause'
until_true 10 "It doesn't say it's paused." says Paused
docker exec "$name-host" sh -c "echo later >'$root/Letters/later.txt'"
sleep 5
if ada 'test -e ~/Uncloud/Letters/later.txt'; then fail "It synced while paused."; fi
ada 'uncloud resume'
until_true 60 "It didn't sync again after resuming." ada 'test -e ~/Uncloud/Letters/later.txt'

step "Updating"
ada 'chmod a-w ~/.config/systemd/user'
if get newer; then fail "It updated without being able to stage the new service."; fi
ada 'chmod u+w ~/.config/systemd/user'
until_true 10 "An update that could not stage the service interrupted sync." says "Up to date"
ada 'chmod a-w ~/.config/systemd/user/uncloud.service'
has "$(get newer)" "syncing again" || fail "An update didn't start it again."
until_true 30 "After an update it isn't syncing." says "Up to date"
ada 'chmod 444 ~/.config/systemd/user/uncloud.service'
if get broken; then fail "An update that never becomes ready was kept."; fi
[[ "$(ada 'stat -c %a ~/.config/systemd/user/uncloud.service')" == 444 ]] || fail "Rollback changed the old unit’s permissions."
has "$(ada 'uncloud version')" "$version" || fail "A failed update didn't put the old version back."
until_true 30 "After a failed update it isn't syncing again." says "Up to date"
ada '! ls -A ~/.local/lib | grep -v "^uncloud$"' || fail "A failed update left something behind."
if ada 'sh /install.sh --uninstall'; then fail "It uninstalled while still connected."; fi

step "Restarting"
docker restart "$name-server" >/dev/null
until_true 60 "The server didn't come back." docker exec "$name-server" systemctl is-active user.slice
has "$(ada 'loginctl show-user ada --property=Linger' 2>/dev/null || true)" Linger=yes ||
  until_true 60 "systemd didn't come back." signed_in
until_true 60 "It didn't start with the computer." says "Up to date"

step "Disconnecting"
ada 'uncloud disconnect'
ada 'test -e ~/Uncloud/Letters/one.txt' || fail "Disconnecting took the files."
[[ "$(api GET /api/sync | jq '.devices | length')" == 0 ]] || fail "The host still has the computer after it disconnected."
# shellcheck disable=SC2016 # For the shell over there.
state="$(ada 'XDG_RUNTIME_DIR=/run/user/$(id -u) systemctl --user is-active uncloud.service' || true)"
if [[ "$state" != inactive ]]; then
  docker exec "$name-server" journalctl -n 40 --no-pager _UID="$(docker exec "$name-server" id -u ada)" >&2 || true
  fail "After disconnecting, the service is $state."
fi
if ada 'pgrep -u ada syncthing'; then fail "Syncthing is still running after disconnecting."; fi
step "Connecting again, with a code"
code="$(api POST /api/sync/pairing-codes | jq -r .code)"
ada "uncloud connect http://uncloud-host:5210 --code $code --name shed" || fail "It wouldn't connect again."
until_true 30 "Connected again, it isn't syncing." says "Up to date"

step "Disconnecting while the service is activating"
# shellcheck disable=SC2016 # For the shell over there.
ada 'export XDG_RUNTIME_DIR=/run/user/$(id -u)
     mkdir -p ~/.config/systemd/user/uncloud.service.d &&
     printf "[Service]\nExecStartPre=/bin/sleep 15\n" >~/.config/systemd/user/uncloud.service.d/start.conf &&
     systemctl --user daemon-reload && systemctl --user restart --no-block uncloud.service'
# shellcheck disable=SC2016 # For the shell over there.
until_true 10 "Uncloud was never activating." ada 'XDG_RUNTIME_DIR=/run/user/$(id -u) systemctl --user show -p ActiveState --value uncloud.service | grep -qx activating'
ada 'uncloud disconnect'
# Stopping during ExecStartPre can leave systemd's state as failed. There must be no job queued.
# shellcheck disable=SC2016 # For the shell over there.
stopped="$(ada 'XDG_RUNTIME_DIR=/run/user/$(id -u) systemctl --user show -p ActiveState -p UnitFileState -p Job uncloud.service')"
if ! grep -Eq '^ActiveState=(inactive|failed)$' <<<"$stopped" || ! grep -qx 'UnitFileState=disabled' <<<"$stopped" ||
  ! grep -qx 'Job=' <<<"$stopped"; then
  fail "Disconnecting left the service starting: $stopped"
fi
# shellcheck disable=SC2016 # For the shell over there.
ada 'rm ~/.config/systemd/user/uncloud.service.d/start.conf &&
     rmdir ~/.config/systemd/user/uncloud.service.d &&
     XDG_RUNTIME_DIR=/run/user/$(id -u) systemctl --user daemon-reload'

step "Syncing folders of its own"
# The whole account syncs from before, and a folder can't sync inside that.
api DELETE "/api/sync/folders/$(api GET /api/sync | jq -r '.folders[0].id')" >/dev/null
ada 'mkdir -p ~/work/projects ~/notes ~/blocked && chmod u-w ~/blocked &&
     echo from-server >~/work/projects/plan.txt && echo note >~/notes/a.txt && ln -s work/projects ~/projects'
code="$(api POST /api/sync/pairing-codes | jq -r .code)"
result=0
said="$(ada "uncloud connect http://uncloud-host:5210 --code $code --folder ~/blocked --folder ~/projects" 2>&1)" || result=$?
echo "$said"
[[ "$result" == 1 ]] || fail "It didn't report a failed offer."
has "$said" "Couldn’t offer /home/ada/blocked" || fail "It didn't name the failed offer."
has "$said" "projects  (/home/ada/work/projects)" || fail "It didn't offer the next folder or say where to start it."
[[ "$(api GET /api/sync | jq '.folders | length')" == 0 ]] || fail "Connecting with a folder started syncing something else."
ada 'uncloud sync ~/notes'
if ada 'uncloud sync ~/work'; then fail "It took a folder around one it has."; fi
if ada 'uncloud sync ~'; then fail "It took the folder with its own key in it."; fi
# At the same moment, one inside the other: only one of them can be taken.
# shellcheck disable=SC2016 # For the shell over there.
ada 'mkdir -p ~/both/inner; uncloud sync ~/both & a=$!; uncloud sync ~/both/inner & b=$!; ok=0; wait $a && ok=$((ok+1)); wait $b && ok=$((ok+1))
     for folder in ~/both ~/both/inner; do uncloud unsync $folder; done >~/stopped; rm -r ~/both; test $ok = 1' || fail "It took two folders at once, one inside the other."
if has "$(ada 'cat ~/stopped')" "in Uncloud."; then fail "It said files nobody started syncing are in Uncloud."; fi
offers() { [[ "$(api GET /api/sync | jq -r '[.offers[].label] | sort | join(" ")')" == "$1" ]]; }
until_true 30 "The host was never offered them." offers "notes projects"
until_true 10 "It doesn't say it's waiting." says "Waiting for a folder to be started in Uncloud"
has "$(ada 'uncloud status')" "/home/ada/notes — click Start syncing" || fail "It doesn't say what's waiting."
# For longer than it takes to notice a folder was stopped, across a restart of the service.
# shellcheck disable=SC2016 # For the shell over there.
ada 'XDG_RUNTIME_DIR=/run/user/$(id -u) systemctl --user restart uncloud.service'
sleep 65
until_true 10 "It gave up waiting for them to be started." offers "notes projects"
start() { api POST /api/sync/folders/accept -d "$(api GET /api/sync | jq -c --arg label "$1" '.offers[] | select(.label == $label) | {folderId, path: .label}')" >/dev/null; }
start projects
until_true 60 "Its folder didn't reach the host." docker exec "$name-host" grep -qx from-server "$root/projects/plan.txt"
docker exec "$name-host" sh -c "echo from-host >'$root/projects/reply.txt'"
until_true 60 "The host's change didn't reach its folder." ada 'grep -qx from-host ~/work/projects/reply.txt'
until_true 30 "With one folder still waiting, it doesn't say so." says "Waiting for a folder to be started in Uncloud"
start notes
until_true 60 "Its other folder didn't reach the host." docker exec "$name-host" grep -qx note "$root/notes/a.txt"
ada 'rm ~/work/projects/plan.txt'
until_true 60 "A file deleted here is still on the host." docker exec "$name-host" test ! -e "$root/projects/plan.txt"
until_true 30 "With its own folders it never said Up to date." says "Up to date"
ada 'uncloud status'
has "$(ada 'uncloud unsync ~/notes')" "still here, and in Uncloud." || fail "It didn't say its files are in both places."
ada 'echo later >~/notes/later.txt'
# Time for a look or two, and for the host to offer it back.
sleep 15
if docker exec "$name-host" test -e "$root/notes/later.txt"; then fail "It still syncs a folder that was stopped."; fi
ada 'test -e ~/notes/a.txt && ! test -e ~/Uncloud/notes' || fail "Stopping a folder lost it, or brought it back somewhere else."
until_true 10 "Stopping one folder stopped the other." says "Up to date"
ada 'uncloud disconnect && test -e ~/work/projects/reply.txt' || fail "Disconnecting took the files in its own folder."

step "Uninstalling"
# Part way through, it finds a folder it can't change.
ada 'chmod a-w ~/.local/bin'
if ada 'sh /install.sh --uninstall'; then fail "It says it uninstalled when it couldn't."; fi
ada 'chmod u+w ~/.local/bin && uncloud version && test -f ~/.config/systemd/user/uncloud.service' ||
  fail "Uninstalling that failed didn't put everything back."
ada 'sh /install.sh --uninstall'
ada '! test -e ~/.local/lib/uncloud && ! test -L ~/.local/bin/uncloud && ! test -e ~/.config/systemd/user/uncloud.service && test -e ~/Uncloud/Letters/one.txt' ||
  fail "Uninstalling left the program, or took the files."

step "All of it works"
