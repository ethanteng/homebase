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
# one that can't run here never replaces a copy that does, and an update that fails part way puts the
# old one back. ~/Uncloud and what this computer is connected to are never touched.
set -eu

release="${UNCLOUD_RELEASE_URL:-https://github.com/ethanteng/homebase/releases/download/linux-latest}"

say() { printf '%s\n' "$*"; }
fail() { printf '%s\n' "$*" >&2; exit 1; }

here() {
  lib="$HOME/.local/lib/uncloud"
  link="$HOME/.local/bin/uncloud"
  unit="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user/uncloud.service"
  mark="# Put here by Uncloud's installer"
  # How systemctl finds this person's own systemd. Some ways of signing in leave it out.
  if [ -z "${XDG_RUNTIME_DIR:-}" ] && [ -d "/run/user/$(id -u)" ]; then
    XDG_RUNTIME_DIR="/run/user/$(id -u)"
    export XDG_RUNTIME_DIR
  fi
}

exists() { [ -e "$1" ] || [ -L "$1" ]; }

# Each of the three places is empty, or has what this put there.
check_places() {
  if exists "$lib" && { [ -L "$lib" ] || [ ! -f "$lib/uncloud" ] || [ ! -f "$lib/uncloud.service" ]; }; then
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

uninstall() {
  exists "$lib" || fail "Uncloud isn't installed here."
  connected=0
  "$lib/uncloud" status >/dev/null 2>&1 || connected=$?
  # 3 is what it answers when it isn't connected to anything.
  [ "$connected" = 3 ] || fail "This computer is still connected. Run this first: uncloud disconnect"
  if systemd; then systemctl --user disable --now uncloud.service >/dev/null 2>&1 || true; fi
  rm -f -- "$unit" "$link"
  rm -rf -- "$lib"
  if systemd; then systemctl --user daemon-reload || true; fi
  say "Uncloud is gone from this computer. Everything in ~/Uncloud is still there."
}

# Puts everything back as it was, unless it all went in. Runs however this ends.
finish() {
  status=$?
  trap - EXIT
  if [ "$changing" = yes ]; then
    if systemd; then systemctl --user stop uncloud.service >/dev/null 2>&1 || true; fi
    # The new copy is only ever at $lib once the old one, if there was one, is at $work/old.
    if [ "$placed" = yes ]; then rm -rf -- "$lib"; fi
    if [ -d "$work/old" ]; then mv -- "$work/old" "$lib"; fi
    if [ "$had_link" = no ]; then rm -f -- "$link"; fi
    if [ -f "$work/unit" ]; then cp -- "$work/unit" "$unit"; elif [ "$had_unit" = no ]; then rm -f -- "$unit"; fi
    if systemd; then
      systemctl --user daemon-reload || true
      if [ "$was_running" = yes ]; then systemctl --user start uncloud.service || true; fi
    fi
    say "Everything is as it was before." >&2
  fi
  rm -rf -- "$work"
  exit "$status"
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

  changing=no placed=no was_running=no
  mkdir -p -- "$HOME/.local/lib" "$HOME/.local/bin"
  # Beside where it's going, so that putting it there is only a rename.
  work="$(mktemp -d "$HOME/.local/lib/.uncloud-XXXXXX")"
  trap finish EXIT
  trap 'exit 1' INT TERM HUP

  curl -fsSL --retry 3 -o "$work/version.json" "$release/version.json" ||
    fail "Couldn't reach the Uncloud download. Try again in a few minutes."
  field() { sed -n "s/.*\"$1\": *\"\([0-9A-Za-z.]*\)\".*/\1/p" "$work/version.json"; }
  version="$(field version)"
  expected="$(field "$runtime")"
  if [ -z "$version" ] || [ "${#expected}" != 64 ]; then
    fail "The Uncloud download isn't what this expected. Try again in a few minutes."
  fi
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

  had_link=yes had_unit=yes
  exists "$link" || had_link=no
  exists "$unit" || had_unit=no
  if [ "$had_unit" = yes ]; then cp -- "$unit" "$work/unit"; fi
  if systemd && systemctl --user is-active --quiet uncloud.service; then was_running=yes; fi
  changing=yes
  if [ "$was_running" = yes ]; then systemctl --user stop uncloud.service; fi
  if [ -d "$lib" ]; then mv -- "$lib" "$work/old"; fi
  placed=yes
  mv -- "$work/new/uncloud" "$lib"
  if [ "$had_link" = no ]; then ln -s -- "$lib/uncloud" "$link"; fi
  mkdir -p -- "$(dirname -- "$unit")"
  cp -- "$lib/uncloud.service" "$unit"
  if systemd; then
    systemctl --user daemon-reload
    if [ "$was_running" = yes ]; then
      systemctl --user start uncloud.service
      # Started isn't the same as staying up.
      sleep 3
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
    '') install ;;
    --uninstall) check_places; uninstall ;;
    *) fail "Run this with nothing after it to install Uncloud, or with --uninstall." ;;
  esac
}
main "$@"
