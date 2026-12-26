#!/bin/sh
# Installs Uncloud on a Linux computer, or updates it:
#
#   curl -fsSL https://www.uncloud.life/linux.sh | sh
#   curl -fsSL https://www.uncloud.life/linux.sh | sh -s -- --uninstall
#
# Everything goes in the home folder of whoever runs it, so it never needs sudo:
#
#   ~/.local/lib/uncloud                     the program, with the Syncthing it carries
#   ~/.local/bin/uncloud                     a link to it, for the PATH
#   ~/.config/systemd/user/uncloud.service   what keeps it running
#
# It touches nothing it didn't put there itself. A download that isn't what the release says is refused,
# one that can't run here never replaces a copy that does, and installing, updating or uninstalling that fails
# part way puts everything back. ~/Uncloud and what this computer is connected to are never touched.
set -eu

release="${UNCLOUD_RELEASE_URL:-https://github.com/ethanteng/homebase/releases/download/linux-latest}"

say() { printf '%s\n' "$*"; }
fail() { printf '%s\n' "$*" >&2; exit 1; }

here() {
  lib="$HOME/.local/lib/uncloud"
  link="$HOME/.local/bin/uncloud"
  config="${XDG_CONFIG_HOME:-$HOME/.config}"
  unit="$config/systemd/user/uncloud.service"
  mark="# Put here by Uncloud's installer"
  # How systemctl finds this person's own systemd. Some ways of signing in leave it out.
  if [ -z "${XDG_RUNTIME_DIR:-}" ] && [ -d "/run/user/$(id -u)" ]; then
    XDG_RUNTIME_DIR="/run/user/$(id -u)"
    export XDG_RUNTIME_DIR
  fi
}

exists() { [ -e "$1" ] || [ -L "$1" ]; }

# Every folder below $1 on the way to $2, and $2, is a real one, so nothing is put, or taken away, somewhere else.
no_links() {
  at="$1"
  rest="${2#"$1"/}"
  while [ -n "$rest" ]; do
    at="$at/${rest%%/*}"
    case "$rest" in */*) rest="${rest#*/}" ;; *) rest="" ;; esac
    [ ! -L "$at" ] || fail "$at is a link to somewhere else, which Uncloud doesn't follow."
  done
}

# Each of the three places is empty, or has what this put there.
check_places() {
  # Below the home folder, whose own place is the system's business: some have /home itself as a link.
  no_links "$HOME" "$HOME/.local/lib"
  no_links "$HOME" "$HOME/.local/bin"
  case "$config" in
    "$HOME"/*) no_links "$HOME" "$config/systemd/user" ;;
    /*) no_links "" "$config/systemd/user" ;;
    *) fail "XDG_CONFIG_HOME has to be a whole path, starting with /." ;;
  esac
  if exists "$lib" && { [ -L "$lib" ] || [ -L "$lib/uncloud" ] || [ ! -f "$lib/uncloud" ] ||
    [ -L "$lib/uncloud.service" ] || [ ! -f "$lib/uncloud.service" ] ||
    ! head -n 1 "$lib/uncloud.service" | grep -q "^$mark"; }; then
    fail "$lib is there already, and isn't Uncloud's. Move it, then try again."
  fi
  if exists "$link" && [ "$(readlink "$link" || true)" != "$lib/uncloud" ]; then
    fail "$link is there already, and isn't Uncloud's. Move it, then try again."
  fi
  if exists "$unit" && { [ -L "$unit" ] || ! head -n 1 "$unit" | grep -q "^$mark"; }; then
    fail "$unit is there already, and isn't Uncloud's. Move it, then try again."
  fi
}

systemd() { command -v systemctl >/dev/null 2>&1 && systemctl --user show-environment >/dev/null 2>&1; }

# Makes a folder and those above it, remembering which weren't there.
make_folder() {
  if [ -d "$1" ]; then return 0; fi
  make_folder "$(dirname -- "$1")"
  mkdir -- "$1"
  made="$1
$made"
}

# Keep downloads and backups beside the installed program, so placement is a rename.
begin() {
  changing=no placed=no changed_link=no changed_unit=no replaced_unit=no made="" work="" unit_work=""
  trap finish EXIT
  trap 'exit 1' INT TERM HUP
  make_folder "$HOME/.local/lib"
  work="$(mktemp -d "$HOME/.local/lib/.uncloud-XXXXXX")"
}

# Take the rollback snapshot after downloads, just before changing the installation.
remember() {
  had_lib=yes had_link=yes had_unit=yes was_running=no was_enabled=no was_stopping=no
  exists "$lib" || had_lib=no
  exists "$link" || had_link=no
  exists "$unit" || had_unit=no
  if systemd; then
    case "$(systemctl --user show --property=ActiveState --value uncloud.service)" in
      active | activating | reloading | refreshing) was_running=yes ;;
      deactivating) was_stopping=yes ;;
    esac
    if systemctl --user is-enabled --quiet uncloud.service 2>/dev/null; then was_enabled=yes; fi
  fi
}

# Puts everything back as it was. False if some of it couldn't be.
put_back() {
  back=yes
  if systemd; then systemctl --user stop uncloud.service >/dev/null 2>&1; fi
  # A new copy is only ever at $lib once the old one, if there was one, is at $work/old.
  if [ "$placed" = yes ]; then rm -rf -- "$lib" || back=no; fi
  if [ -d "$work/old" ]; then move_into_empty "$work/old" "$lib" || back=no; fi
  if [ "$changed_link" = yes ]; then
    if [ "$had_link" = no ]; then
      rm -f -- "$link" || back=no
    else
      ln -sT -- "$lib/uncloud" "$link" || back=no
    fi
  fi
  if [ "$changed_unit" = yes ]; then
    if [ "$had_unit" = no ]; then
      rm -f -- "$unit" || back=no
    elif [ "$replaced_unit" = yes ]; then
      mv -fT -- "$unit_work/old" "$unit" || back=no
    else
      move_into_empty "$unit_work/old" "$unit" || back=no
    fi
  fi
  if systemd; then
    systemctl --user daemon-reload || back=no
    if [ "$was_enabled" = yes ]; then systemctl --user enable --quiet uncloud.service || back=no; fi
    if [ "$was_running" = yes ]; then systemctl --user start uncloud.service || back=no; fi
  fi
  [ "$back" = yes ]
}

# Runs however this ends.
finish() {
  status=$?
  trap - EXIT
  # One thing that can't be put back is no reason to leave the rest.
  set +e
  if [ "$changing" = yes ]; then
    if put_back; then
      say "Everything is as it was before." >&2
    else
      say "Some of it couldn't be put back. Backups are in $work." >&2
      if [ -n "$unit_work" ]; then say "The service backup is in $unit_work." >&2; fi
      exit 1
    fi
  fi
  if [ -n "$unit_work" ]; then rm -rf -- "$unit_work"; fi
  if [ -n "$work" ]; then rm -rf -- "$work"; fi
  if [ "$status" != 0 ]; then
    printf '%s\n' "$made" | while IFS= read -r folder; do
      if [ -n "$folder" ]; then rmdir -- "$folder" 2>/dev/null; fi
    done
  fi
  exit "$status"
}

# GNU mv -n may succeed without moving anything.
move_into_empty() {
  mv -nT -- "$1" "$2" && ! exists "$1"
}

uninstall() {
  exists "$lib" || fail "Uncloud isn't installed here."
  connected=0
  "$lib/uncloud" status >/dev/null 2>&1 || connected=$?
  # 3 is what it answers when it isn't connected to anything.
  [ "$connected" = 3 ] || fail "This computer is still connected. Run this first: uncloud disconnect"
  begin
  check_places
  remember
  if [ "$had_unit" = yes ]; then unit_work="$(mktemp -d "$(dirname -- "$unit")/.uncloud-XXXXXX")"; fi
  changing=yes
  if systemd && [ "$had_unit" = yes ]; then systemctl --user disable --now --quiet uncloud.service; fi
  if [ "$had_unit" = yes ]; then
    mv -T -- "$unit" "$unit_work/old"
    changed_unit=yes
  fi
  if [ "$had_link" = yes ]; then
    rm -- "$link"
    changed_link=yes
  fi
  mv -T -- "$lib" "$work/old"
  if systemd; then systemctl --user daemon-reload; fi
  changing=no
  say "Uncloud is gone from this computer. Everything in ~/Uncloud is still there."
}

install() {
  [ "$(uname -s)" = Linux ] || fail "This is Uncloud for Linux. For a Mac, get the app from your Uncloud."
  # With sudo it would all go in root's home, and sync there.
  if [ "$(id -u)" = 0 ] && [ -n "${SUDO_USER:-}" ]; then fail "Run this without sudo, as whoever's files it will sync."; fi
  case "$(uname -m)" in
    x86_64 | amd64) runtime=linux-x64 ;;
    aarch64 | arm64) runtime=linux-arm64 ;;
    *) fail "Uncloud runs on 64-bit Intel, AMD and ARM computers, and this one is $(uname -m)." ;;
  esac
  # A 64-bit kernel under a 32-bit system, as some Raspberry Pis have, can't run it either.
  [ "$(getconf LONG_BIT 2>/dev/null || echo 64)" = 64 ] || fail "Uncloud needs a 64-bit system, and this one is 32-bit."
  if ldd --version 2>&1 | grep -qi musl; then fail "Uncloud doesn't run on Alpine, or anything else built on musl."; fi
  for needed in curl tar gzip sha256sum; do
    command -v "$needed" >/dev/null 2>&1 || fail "This needs $needed. Install it, then try again."
  done
  check_places

  begin

  curl -fsSL --retry 3 -o "$work/version.json" "$release/version.json" ||
    fail "Couldn't reach the Uncloud download. Try again in a few minutes."
  field() { sed -n "s/.*\"$1\": *\"\([0-9A-Za-z.]*\)\".*/\1/p" "$work/version.json"; }
  version="$(field version)"
  expected="$(field "$runtime")"
  if [ -z "$version" ] || [ "${#expected}" != 64 ]; then
    fail "The Uncloud download isn't what this expected. Try again in a few minutes."
  fi
  check_places
  if [ -x "$lib/uncloud" ] && [ -L "$link" ] && [ -f "$unit" ] &&
    [ "$("$lib/uncloud" version 2>/dev/null | cut -d' ' -f2)" = "$version" ]; then
    say "Uncloud $version is already here, and it's the latest."
    exit 0
  fi

  say "Downloading Uncloud $version…"
  curl -fsSL --retry 3 -o "$work/uncloud.tar.gz" "$release/Uncloud-$runtime-$version.tar.gz" ||
    fail "Couldn't download Uncloud. Try again in a few minutes."
  actual="$(sha256sum "$work/uncloud.tar.gz" | cut -d' ' -f1)"
  [ "$actual" = "$expected" ] || fail "The download was damaged on its way here, so it wasn't installed. Try again."
  mkdir "$work/new"
  tar -xzf "$work/uncloud.tar.gz" -C "$work/new" --no-same-owner
  "$work/new/uncloud/uncloud" self-test >/dev/null || fail "Uncloud can't run on this computer, so it wasn't installed."

  check_places
  remember
  make_folder "$(dirname -- "$link")"
  make_folder "$(dirname -- "$unit")"
  unit_work="$(mktemp -d "$(dirname -- "$unit")/.uncloud-XXXXXX")"
  cp -- "$work/new/uncloud/uncloud.service" "$unit_work/new"
  if [ "$had_unit" = yes ]; then ln -- "$unit" "$unit_work/old"; fi

  check_places
  changing=yes
  if [ "$was_running" = yes ] || [ "$was_stopping" = yes ]; then systemctl --user stop uncloud.service; fi
  check_places
  if [ "$had_lib" = yes ]; then mv -T -- "$lib" "$work/old"; fi
  move_into_empty "$work/new/uncloud" "$lib" || fail "$lib could not be put in place."
  placed=yes
  if [ "$had_link" = no ]; then
    ln -sT -- "$lib/uncloud" "$link"
    changed_link=yes
  fi
  if [ "$had_unit" = yes ]; then
    mv -fT -- "$unit_work/new" "$unit"
    replaced_unit=yes
  else
    move_into_empty "$unit_work/new" "$unit" || fail "$unit could not be put in place."
  fi
  changed_unit=yes
  if systemd; then
    systemctl --user daemon-reload
    if [ "$was_running" = yes ]; then
      systemctl --user start uncloud.service
      # With a notify service, start waits for Syncthing to answer.
      systemctl --user is-active --quiet uncloud.service || fail "Uncloud $version didn't stay running."
    fi
  fi
  changing=no

  # What to type: its name alone only where the shell will find it.
  command=uncloud
  case ":$PATH:" in *":$HOME/.local/bin:"*) ;; *) command="$link" ;; esac
  say "Uncloud $version is installed."
  if [ -d "$work/old" ]; then
    if [ "$was_running" = yes ]; then say "It's syncing again."; fi
  else
    say ""
    say "To connect this computer, use the address you open Uncloud at:"
    say ""
    say "  $command connect https://uncloud.example.ts.net"
  fi
}

# Run only from the last line, so a download of this that's cut short does nothing.
main() {
  here
  case "${1:-}" in
    '' | --uninstall) ;;
    *) fail "Run this with nothing after it to install Uncloud, or with --uninstall." ;;
  esac
  command -v flock >/dev/null 2>&1 || fail "This needs flock. Install it, then try again."
  # Lock the home directory without leaving another file or unlinking a lock that others may hold.
  exec 9< "$HOME"
  flock -n 9 || fail "Another Uncloud installation or removal is in progress. Try again once it finishes."
  case "${1:-}" in
    '') install ;;
    --uninstall) check_places; uninstall ;;
  esac
}
main "$@"
