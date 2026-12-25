#!/bin/bash
# Runs Uncloud on a Mac host in a macOS account of its own, so that nobody signed in at the Mac —
# its owner included — can look through everybody's files in Finder or Terminal. Only an
# administrator who uses sudo and their password can.
#
# The Uncloud app runs this as root, through macOS's own password prompt. It ships inside the app,
# in Contents/Resources, and is safe to run again: every step checks what is already there.
#
#   uncloud-host.sh install --app /Applications/Uncloud.app --owner <user>
#                           [--root <folder>] [--legacy-config <folder>] [--awake on|off]
#       Makes the hidden _uncloud account, the folders it keeps everything in, and the background
#       service that runs Uncloud from startup. --root is where everyone's files go (a folder on
#       this Mac by default). --legacy-config is the settings folder of an Uncloud that ran as
#       <user> until now: it is moved in, with its files, and nothing is lost. --awake does what
#       keep-awake or let-sleep does as well; without it, whichever this Mac does now carries on.
#   uncloud-host.sh keep-awake
#       Keeps this Mac from going to sleep while Uncloud is set up on it, and has it start up again
#       by itself after a power cut, where it can.
#   uncloud-host.sh let-sleep
#       Lets it sleep as it was set to again, and puts back what it did after a power cut.
#   uncloud-host.sh prepare --folder <folder>
#       Opens a folder or drive to Uncloud's account, so it can be chosen in Settings. Prints the
#       folder to choose, which is <folder>/Uncloud unless <folder> is empty or already Uncloud's.
#   uncloud-host.sh add-drive --folder <drive> [--restart]
#       Opens a drive to Uncloud's account and has Uncloud, which must be running, use it beside where
#       everyone's files are: everybody gets a folder for it in My files. If Uncloud can't, the drive
#       is left as it was. Ends with 77 when macOS reports "Operation not permitted" to the service.
#       --restart starts Uncloud again first, so it has what it has just been allowed.
#   uncloud-host.sh uninstall
#       Stops the service and takes it out, and lets the Mac sleep again. Everybody's files and the
#       accounts stay where they are, still locked to Uncloud's account; installing again picks
#       them up.
# macOS keeps drives that can be unplugged from any program nobody has allowed to use them, root's
# included, and what the app runs through macOS's password prompt can't be allowed: for a drive,
# prepare and add-drive are run in Terminal, which can.
# What it says reaches people in the Uncloud app, written the way Uncloud writes everywhere else:
# “quoted” names and apostrophes are typography here, not shell quoting.
# shellcheck disable=SC1111
set -euo pipefail
PATH=/usr/bin:/bin:/usr/sbin:/sbin
export PATH
umask 022

label=life.uncloud.host
# The account Uncloud runs as: _uncloud, unless that name was already somebody else's when Uncloud
# was set up, in which case the first of _uncloud_1, _uncloud_2… that wasn't. Settled by
# choose_account, and kept in $base/account so every later step uses the same one.
account=""
name="Uncloud Service"
base="/Library/Application Support/Uncloud"
host="$base/Host"
files="$base/Files"
bridge="$base/Bridge"
payload="$base/Server"
logs=/Library/Logs/Uncloud
record="$base/account"
plist="/Library/LaunchDaemons/$label.plist"
rotation=/etc/newsyslog.d/life.uncloud.host.conf
port=5210
awake_label=life.uncloud.awake
awake_plist="/Library/LaunchDaemons/$awake_label.plist"
# The one that was keeping this Mac awake, while a new one takes over.
awake_before="$base/awake-before.plist"
# Whether this Mac started up by itself after a power cut before Uncloud asked it to, for putting
# back when it stops asking.
restart_was="$base/autorestart-before"

fail() {
  printf '%s\n' "$*" >&2
  exit 1
}

[[ "$(id -u)" -eq 0 ]] || fail "This needs an administrator: run it with sudo."

verb="${1:-}"
if (($#)); then shift; fi
app="" owner="" root="" legacy="" folder="" awake="" restart=false had_service=false
while (($#)); do
  case "$1" in
    --app) app="${2:?}"; shift 2 ;;
    --owner) owner="${2:?}"; shift 2 ;;
    --root) root="${2:?}"; shift 2 ;;
    --legacy-config) legacy="${2:?}"; shift 2 ;;
    --folder) folder="${2:?}"; shift 2 ;;
    --awake) awake="${2:?}"; shift 2 ;;
    --restart) restart=true; shift ;;
    *) fail "Unknown option: $1" ;;
  esac
done
[[ -z "$awake" || "$awake" == on || "$awake" == off ]] || fail "--awake is on or off, not “$awake”."

# One value from the property list on standard input, or nothing at all. Only an answer plutil
# says it found is taken: on older macOS — Monterey, at least — it writes its complaint about a
# value that isn't there where the value would have gone, and that complaint would otherwise be
# read as the value. That is how a missing password setting once looked like one that was set.
extract() {
  local value
  value="$(plutil -extract "$1" raw -o - - 2>/dev/null)" || return 0
  printf '%s' "$value"
}

# --- The account -------------------------------------------------------------------------------

# Whether a user or group already has this number.
taken() {
  dscl . -list /Users UniqueID | awk -v id="$1" '$2 == id { found = 1 } END { exit !found }' ||
    dscl . -list /Groups PrimaryGroupID | awk -v id="$1" '$2 == id { found = 1 } END { exit !found }'
}

# A role account: named with an underscore, numbered 450–499, which macOS keeps off the login
# window and out of System Settings, with no password and no shell, so nobody can sign in as it.
ensure_account() {
  local id="" gid candidate made=false
  if dscl . -read "/Users/$account" UniqueID >/dev/null 2>&1; then
    id="$(dscl . -read "/Users/$account" UniqueID | awk '{ print $2 }')"
  else
    for candidate in $(seq 499 -1 450); do
      if ! taken "$candidate"; then
        id="$candidate"
        break
      fi
    done
    [[ -n "$id" ]] || fail "This Mac has no room left for another service account (450–499 are all taken)."
  fi
  if ! dscl . -read "/Groups/$account" PrimaryGroupID >/dev/null 2>&1; then
    dscl . -create "/Groups/$account"
    dscl . -create "/Groups/$account" PrimaryGroupID "$id"
    dscl . -create "/Groups/$account" RealName "$name"
    dscl . -create "/Groups/$account" Password '*'
  fi
  gid="$(attribute "/Groups/$account" PrimaryGroupID)"
  if ! dscl . -read "/Users/$account" UniqueID >/dev/null 2>&1; then
    dscl . -create "/Users/$account"
    dscl . -create "/Users/$account" UniqueID "$id"
    dscl . -create "/Users/$account" PrimaryGroupID "$gid"
    dscl . -create "/Users/$account" UserShell /usr/bin/false
    dscl . -create "/Users/$account" NFSHomeDirectory "$host"
    dscl . -create "/Users/$account" RealName "$name"
    dscl . -create "/Users/$account" Password '*'
    dscl . -create "/Users/$account" IsHidden 1
    made=true
    # Remembered at once: whatever happens next, the next attempt uses this account rather than
    # making another beside it.
    remember_account
  fi
  if ! looks_like_ours "$account"; then
    if $made; then
      fail "Uncloud made its own account, $account, but couldn’t confirm afterwards that it’s as it should be, so it stopped there. Nothing else was changed."
    fi
    verify_account
  fi
  remember_account
  # Its full name is one nobody signing in would type. macOS accepts a full name wherever it asks for
  # a user name, and its password prompt fills in the person's own: a Mac whose administrator is
  # called "Uncloud" would otherwise have two accounts answering to it, and one with no password.
  dscl . -create "/Users/$account" RealName "$name"
  dscl . -create "/Groups/$account" RealName "$name"
}

# Which name was chosen, kept where only an administrator can change it, for every later step.
remember_account() {
  [[ ! -L "$record" ]] || fail "$record is a link, which Uncloud won't follow. Remove it and try again."
  printf '%s\n' "$account" >"$record"
  chown root:wheel "$record"
  chmod 644 "$record"
}

# Whether this name is free for Uncloud's account, or already the account Uncloud made.
free_or_ours() {
  ! dscl . -read "/Users/$1" >/dev/null 2>&1 && ! dscl . -read "/Groups/$1" >/dev/null 2>&1 && return 0
  looks_like_ours "$1"
}

# Which account Uncloud runs as: the one recorded when it was set up, or else the first name that
# is free or already Uncloud's. Another account that merely has the name — somebody made an
# _uncloud for something else — is left alone, and the next name tried.
choose_account() {
  local candidate
  if [[ -f "$record" && ! -L "$record" ]]; then
    account="$(head -n 1 "$record")"
    [[ "$account" =~ ^_uncloud(_[0-9]+)?$ ]] || fail "$record doesn’t name an account Uncloud would have made."
    return 0
  fi
  for candidate in _uncloud _uncloud_{1..9}; do
    if free_or_ours "$candidate"; then
      account="$candidate"
      return 0
    fi
  done
  fail "This Mac already has accounts called _uncloud to _uncloud_9 that Uncloud didn’t set up, so there’s no name left for its own."
}

# One attribute of a user or group, read as a property list, so a value with spaces in it — a
# home folder in Application Support — comes back whole.
attribute() {
  dscl -plist . -read "$1" "$2" 2>/dev/null | extract "dsAttrTypeStandard:$2.0" || true
}

# Everybody's files are about to belong to this account, so it has to be the one Uncloud made, or
# would have: a role account nobody can sign in to, with no password, no shell, nobody else in its
# group, and Uncloud's folder for a home. One that is anything else — made by somebody, for
# something else — is refused rather than trusted.
verify_account() {
  looks_like_ours "$account" ||
    fail "This Mac already has an account called $account that Uncloud didn’t set up, so Uncloud won’t give it everyone’s files. An administrator can remove it in System Settings → Users & Groups, or with: sudo dscl . -delete /Users/$account"
}

looks_like_ours() {
  local id gid group shell home
  id="$(attribute "/Users/$1" UniqueID)"
  gid="$(attribute "/Users/$1" PrimaryGroupID)"
  group="$(attribute "/Groups/$1" PrimaryGroupID)"
  shell="$(attribute "/Users/$1" UserShell)"
  home="$(attribute "/Users/$1" NFSHomeDirectory)"
  [[ "$id" =~ ^[0-9]+$ ]] && ((id >= 450 && id <= 499)) &&
    [[ -n "$gid" && "$gid" == "$group" && "$shell" == /usr/bin/false && "$home" == "$host" ]] &&
    [[ -z "$(attribute "/Users/$1" AuthenticationAuthority)" ]] &&
    [[ "$(attribute "/Users/$1" Password)" == "*" ]] &&
    [[ -z "$(attribute "/Groups/$1" GroupMembership)" ]]
}

# --- Folders -------------------------------------------------------------------------------------

# One of Uncloud's own folders, made if it isn't there, and given to whoever it belongs to. Never
# through a link: one planted here would hand the next step somebody else's folder.
own_dir() {
  local path="$1" owner_group="$2" mode="$3"
  [[ ! -L "$path" ]] || fail "$path is a link, which Uncloud won't follow. Remove it and try again."
  mkdir -p "$path"
  chown "$owner_group" "$path"
  chmod "$mode" "$path"
  chmod -N "$path"
}

# Everything under a folder belonging to Uncloud's account alone. The owner and mode aren't enough
# for the folder itself: an access list survives both and can still let anybody in, and one
# inherited from the folder above is how a folder made inside a shared one arrives with it. What is
# inside keeps its own modes and lists, which open nothing to anybody who can't enter the folder.
take() {
  find "$1" -xdev -exec chown -h "$account:$account" {} +
  chmod -N "$1"
  chmod -h 700 "$1"
}

is_empty() {
  local entries
  entries="$(ls -A "$1")"
  [[ -z "$(grep -v '^\.DS_Store$' <<<"$entries" || true)" ]]
}

# A folder Uncloud has kept everybody's files in, and nothing else: a "users" folder, spelled
# exactly so, holding nothing but accounts' folders, which are named by 32-character ids. Hidden
# entries count too — a folder holding anything of anybody else's isn't Uncloud's to take whole.
is_uncloud_folder() {
  local entries
  entries="$(ls -A "$1")"
  grep -qx users <<<"$entries" || return 1
  ! grep -qvxE 'users|\.homebase|\.chat|\.DS_Store' <<<"$entries" || return 1
  [[ -d "$1/users" && ! -L "$1/users" ]] || return 1
  entries="$(ls -A "$1/users")"
  [[ -z "$entries" ]] || ! grep -qvE '^[0-9a-f]{32}$' <<<"$entries"
}

# The top of a drive, as opposed to a folder on it.
is_mount_point() {
  [[ "$(stat -f %d "$1")" != "$(stat -f %d "$1/..")" ]]
}

# Whether Uncloud's account can pass through this folder to what's inside it.
reachable() {
  sudo -u "$account" /bin/test -x "$1"
}

# Folders that are never Uncloud's to take, by where they are: the system's, and anything in
# somebody's home folder, which nobody else may pass through — Uncloud's account included — and
# where a folder only Uncloud could open would be a puzzle to whoever lives there. Judged before
# anything is made, so nothing is left behind by a refusal.
refuse_path() {
  local path="$1" parts part
  [[ "$path" == /* ]] || fail "Uncloud needs the folder’s full path, starting with /."
  case "$path" in
    "$base" | "$base"/*) return 0 ;;
  esac
  IFS=/ read -r -a parts <<<"${path#/}"
  for part in "${parts[@]}"; do
    if [[ -z "$part" || "$part" == . || "$part" == .. ]]; then fail "Choose “$path” by its own path, without . or .. in it."; fi
  done
  if ((${#parts[@]} < 2)); then fail "“$path” is one of this Mac’s own folders. Choose a folder inside it instead."; fi
  case "/${parts[0]}" in
    /System | /Library | /Applications | /private | /usr | /bin | /sbin | /etc | /var | /tmp | /cores | /opt | /dev)
      fail "“$path” is one of this Mac’s own folders. Choose one of yours, or a drive." ;;
    /Users)
      if [[ "${parts[1]}" != Shared || ${#parts[@]} -lt 3 ]]; then
        fail "“$path” is in a home folder, which only its owner can open. Choose a drive, or a folder in /Users/Shared."
      fi ;;
  esac
}

# The folder a path really is, with every link along the way followed.
physical() { (cd -P -- "$1" 2>/dev/null && pwd -P); }

# Refuses a path that runs through a link anywhere along it, not only at its end. Every check here
# is about where a folder is, and a link lets a harmless-looking name stand for /etc.
refuse_links() {
  local path="$1" real
  while [[ "$path" == */ && "$path" != / ]]; do path="${path%/}"; done
  real="$(physical "$path")" || fail "“$1” isn’t a folder on this Mac."
  [[ "$real" == "$path" ]] ||
    fail "“$1” is reached through a linked folder, and is really “$real”. Choose the folder by its real path."
}

# The same, for a folder that is there: reached through no link, and not the whole of a drive.
refuse_unsafe() {
  [[ -d "$1" && ! -L "$1" ]] || fail "“$1” isn’t a folder on this Mac."
  refuse_links "$1"
  refuse_path "$1"
  if is_mount_point "$1"; then fail "“$1” is a whole drive. Choose a folder on it instead."; fi
}

value() { diskutil info -plist "$1" | extract "$2" || true; }

# A drive formatted so that a folder on it can belong to one account alone, with macOS honouring
# that. External drives usually arrive with "Ignore ownership on this volume" ticked, which would
# leave everything on them open to anyone signed in.
private_volume() {
  local device type name mount
  device="$(stat -f %Sd "$1")"
  type="$(value "$device" FilesystemType)"
  name="$(value "$device" FilesystemName)"
  mount="$(value "$device" MountPoint)"
  case "$type" in
    apfs | hfs) ;;
    *) fail "“${mount:-$1}” is formatted as ${name:-${type:-something macOS can’t describe}}, which can’t keep files private to one account. Choose a drive formatted as APFS or Mac OS Extended, or reformat this one in Disk Utility." ;;
  esac
  if [[ "$(value "$device" GlobalPermissionsEnabled)" != true ]]; then
    diskutil enableOwnership "$mount" >/dev/null ||
      fail "macOS wouldn’t stop ignoring ownership on “$mount”, so files there can’t be kept private."
  fi
}

# Everything protect checks, without changing anything: run first wherever something else is about
# to move, so a folder that won't do is refused while everything is still where it was.
check_protectable() {
  refuse_unsafe "$1"
  private_volume "$1"
  reachable "$(dirname "$1")" ||
    fail "Uncloud’s account can’t reach “$1”, because a folder it’s in is private. Choose a folder outside anybody’s home folder, or on a drive."
}

# Gives a folder, and everything in it on the same drive, to Uncloud's account alone.
protect() {
  check_protectable "$1"
  take "$1"
}

# Where in the chosen folder everyone's files go: the folder itself when it is empty or already
# Uncloud's, and a new folder called Uncloud inside it otherwise, so nothing already there changes
# hands. Every refusal comes before the new folder is made, which is left to the caller: this runs
# in a subshell, where nothing it remembered would reach the undo.
target_in() {
  local chosen="$1" target
  while [[ "$chosen" == */ && "$chosen" != / ]]; do chosen="${chosen%/}"; done
  [[ "$chosen" == /* ]] || fail "Uncloud needs the folder’s full path, starting with /."
  [[ -d "$chosen" && ! -L "$chosen" ]] || fail "“$chosen” isn’t a folder on this Mac."
  # The top of the startup disk is the one place a folder can't be made in: it is the system's.
  if [[ "$chosen" == / ]]; then fail "“/” is this Mac’s own disk. Choose a drive, or a folder in /Users/Shared."; fi
  refuse_links "$chosen"
  # One that can't be looked in would otherwise pass for empty.
  if ! ls -A "$chosen" >/dev/null 2>&1; then
    if [[ "$verb" == install ]]; then
      fail "macOS didn’t let Uncloud open “$chosen”. Set Uncloud up on this Mac first, then choose Add a Drive… from its menu."
    fi
    fail "macOS didn’t let Terminal open “$chosen”. Turn on Full Disk Access for Terminal, under Privacy & Security, then try again."
  fi
  private_volume "$chosen"
  if is_uncloud_folder "$chosen" || { is_empty "$chosen" && ! is_mount_point "$chosen"; }; then
    target="$chosen"
    check_protectable "$target"
  else
    target="$chosen/Uncloud"
    refuse_path "$target"
    reachable "$chosen" ||
      fail "Uncloud’s account can’t reach “$chosen”, because it’s private. Choose a folder outside anybody’s home folder, or on a drive."
    if [[ -e "$target" || -L "$target" ]]; then
      { [[ -d "$target" && ! -L "$target" ]] && { is_uncloud_folder "$target" || is_empty "$target"; }; } ||
        fail "There’s already something called Uncloud in “$chosen”. Choose another folder."
    fi
  fi
  printf '%s\n' "$target"
}

# --- Moving in an Uncloud that ran as a person ---------------------------------------------------

setting() { sqlite3 "$1/homebase.db" "SELECT value FROM host_settings WHERE key = 'root_path'" 2>/dev/null || true; }

set_root() {
  sqlite3 "$host/homebase.db" \
    "INSERT OR REPLACE INTO host_settings(key, value) VALUES ('root_path', '${1//\'/\'\'}')"
}

# Uncloud's own entries at the top of a host folder. Anything else there is somebody's, and stays.
only_uncloud() {
  local entries
  entries="$(ls -A "$1")"
  [[ -z "$entries" ]] || ! grep -qvxE 'users|\.homebase|\.chat|\.DS_Store' <<<"$entries"
}

# What this run has changed so far, so that if it stops part way — Uncloud doesn't start, a disk
# fills, anything — it can all be put back, and whatever ran before carries on exactly as it was.
# Kept as lists of fields apart by a character no path is made of.
sep=$'\x1f'
changing=false
migrated_from=""
made_host=false
moved=()
given=()
modes=()
owners=()
lists=()
root_was=""
made_root=""
made_target=""
empty_target=""

# Gives a folder to Uncloud's account, remembering how it was, if it was somebody else's: who owned
# whatever in it isn't the person's, the folder's own mode, and its access list. One already
# Uncloud's — an earlier library being chosen again — is not handed to anybody if this fails.
give() {
  local folder="$1" group entry line
  if [[ "$(stat -f %Su "$folder")" != "$account" ]]; then
    group="$(id -gn "$owner")"
    given+=("$folder")
    modes+=("$(stat -f %Lp "$folder")$sep$folder")
    while IFS= read -r -d '' entry; do
      owners+=("$(stat -f %u:%g "$entry")$sep$entry")
    done < <(find "$folder" -xdev \( ! -user "$owner" -o ! -group "$group" \) -print0)
    while IFS= read -r line; do
      if [[ "$line" =~ ^\ *([0-9]+):\ (.*)$ ]]; then
        # Put back as it was, though as the folder's own: chmod can't mark an entry inherited.
        lists+=("${BASH_REMATCH[1]}$sep${BASH_REMATCH[2]/ inherited / }$sep$folder")
      fi
    done < <(ls -led "$folder")
  fi
  take "$folder"
}

move() {
  mv "$1" "$2"
  moved+=("$1$sep$2")
}

undo() {
  local group i entry
  group="$(id -gn "$owner")"
  stop_service
  # Everything handed over goes back as it was: to the person, then whatever in it was somebody
  # else's to them, then each folder's mode and access list.
  if ((${#given[@]})); then
    for i in "${given[@]}"; do find "$i" -xdev -exec chown -h "$owner:$group" {} +; done
  fi
  if ((${#owners[@]})); then
    for entry in "${owners[@]}"; do chown -h "${entry%%"$sep"*}" "${entry#*"$sep"}" || true; done
  fi
  if ((${#modes[@]})); then
    for entry in "${modes[@]}"; do chmod -h "${entry%%"$sep"*}" "${entry#*"$sep"}" || true; done
  fi
  if ((${#lists[@]})); then
    for entry in "${lists[@]}"; do
      local index="${entry%%"$sep"*}" rest="${entry#*"$sep"}"
      chmod +a# "$index" "${rest%%"$sep"*}" "${rest#*"$sep"}" || true
    done
  fi
  if [[ -n "$root_was" ]]; then set_root "$root_was"; fi
  for ((i = ${#moved[@]} - 1; i >= 0; i--)); do
    entry="${moved[i]}"
    mv "${entry#*"$sep"}" "${entry%%"$sep"*}"
  done
  # A folder made to hold what moved, empty again now.
  if [[ -n "$made_root" ]]; then rmdir "$made_root" 2>/dev/null || true; fi
  # A new host's folder: what the server began in it goes, and so does the folder if this made it.
  for i in "$made_target" "$empty_target"; do
    if [[ -n "$i" ]]; then rm -rf -- "$i/users" "$i/.homebase" "$i/.chat"; fi
  done
  if [[ -n "$made_target" ]]; then rmdir "$made_target" 2>/dev/null || true; fi
  if [[ -n "$migrated_from" ]]; then
    find "$host" -xdev -exec chown -h "$owner:$group" {} +
    mv "$host" "$migrated_from"
  elif $made_host; then
    # Made by this run for a server that never got going, so a later setup isn't taken for one
    # turned off with everything kept.
    rm -rf "$host"
  fi
  rm -rf "$payload.new"
  if $had_service; then
    # The service that was running, running again from the copy it ran before.
    restore_payload
    if bootstrap_service 2>/dev/null; then
      echo "Uncloud carries on as it was before." >&2
    else
      echo "Uncloud is back as it was before, but macOS wouldn’t start it again. Restarting this Mac starts it." >&2
    fi
  else
    rm -f "$plist" "$rotation"
    if [[ -n "$migrated_from" ]]; then
      echo "Everything was put back as it was, and Uncloud runs as $owner again." >&2
    else
      echo "Nothing was left changed." >&2
    fi
  fi
}

migrate() {
  local from="$1" home old settings new_root="" whole=false entry
  [[ -d "$from" && ! -L "$from" ]] || return 0
  [[ -f "$from/homebase.db" ]] || return 0
  # Already moved in once: whatever is in Host now is the real one.
  if [[ -f "$host/homebase.db" ]]; then return 0; fi
  [[ "$(stat -f %Su "$from")" == "$owner" ]] || fail "“$from” doesn’t belong to $owner, so it isn’t moved."

  old="$(setting "$from")"
  # A library from before accounts kept its folder in settings.json instead.
  if [[ -z "$old" && -f "$from/settings.json" ]]; then
    old="$(extract RootPath <"$from/settings.json")"
  fi

  # Everything that could refuse is asked first, while nothing has moved.
  if [[ -n "$old" ]]; then
    [[ -d "$old" && ! -L "$old" ]] ||
      fail "Everyone’s files are in “$old”, which isn’t there right now. If it’s on a drive, plug it in, then try again."
    refuse_links "$old"
    # Settings and files are moved apart, so one can't be inside the other.
    settings="$(physical "$from")"
    if [[ "$old" == "$settings" || "$old" == "$settings"/* || "$settings" == "$old"/* ]]; then
      fail "Everyone’s files and Uncloud’s settings are in the same folder, “$old”. In Uncloud’s Settings, choose a different folder for everyone’s files, then try again."
    fi
    home="$(attribute "/Users/$owner" NFSHomeDirectory)"
    case "$old" in
      "$home"/*)
        # Nobody else may pass through a home folder, Uncloud's account included, so everyone's
        # files move out of it: a rename on the same disk, which copies nothing.
        new_root="$files"
        if [[ -e "$files" || -L "$files" ]]; then
          { [[ -d "$files" && ! -L "$files" ]] && is_empty "$files"; } ||
            fail "$files already has something in it, so Uncloud’s files can’t be moved there."
        fi
        ;;
      *)
        check_protectable "$old"
        new_root="$old"
        ;;
    esac
    if only_uncloud "$old"; then
      whole=true
    else
      # Other things share the folder, and they stay where they are, still their owner's. Only
      # Uncloud's own move, into a folder of its own.
      if [[ "$new_root" == "$old" ]]; then
        new_root="$old/Uncloud"
        [[ ! -e "$new_root" && ! -L "$new_root" ]] ||
          fail "“$old” already has something called Uncloud in it, so Uncloud’s files can’t be moved there. Rename it, then try again."
      fi
    fi
  fi

  rmdir "$host" 2>/dev/null || true
  [[ ! -e "$host" ]] || fail "$host already has something in it, so Uncloud’s settings weren’t moved there."
  mv "$from" "$host"
  migrated_from="$from"

  [[ -n "$old" ]] || return 0
  if [[ "$new_root" == "$old" ]]; then
    give "$old"
  elif $whole; then
    rmdir "$files" 2>/dev/null || true
    move "$old" "$files"
    give "$files"
    root_was="$old"
    set_root "$files"
  else
    mkdir -p "$new_root"
    made_root="$new_root"
    for entry in users .homebase .chat; do
      if [[ -e "$old/$entry" ]]; then move "$old/$entry" "$new_root/$entry"; fi
    done
    give "$new_root"
    root_was="$old"
    set_root "$new_root"
  fi
}

# Anything that stops installing part way puts it all back.
finished=false
drive_changing=false
restarting=false
on_exit() {
  local status=$?
  if ((status != 0)) && $changing && ! $finished; then undo || true; fi
  if ((status != 0)) && $drive_changing; then undo_drive || true; fi
  if ((status != 0)) && $restarting; then recover_service; fi
}
trap on_exit EXIT
# Stopped by somebody, or by the window it's in being closed, is part way too. Left to itself bash
# goes with nothing to say that it was.
stoppable() {
  trap 'exit 129' HUP
  trap 'exit 130' INT
  trap 'exit 143' TERM
}
stoppable

# --- The service ---------------------------------------------------------------------------------

# The Uncloud the service runs: a copy of the app's, which only an administrator can change. Run
# straight from the app, anybody who can change the app — its owner can, without a password — could
# have the service run something else as Uncloud's account, which can read everybody's files. An
# update to the app reaches the service when this runs again.
install_payload() {
  local version
  [[ ! -L "$payload" && ! -L "$payload.new" && ! -L "$payload.old" ]] ||
    fail "$payload is a link, which Uncloud won't follow. Remove it and try again."
  rm -rf "$payload.new"
  # Without the app's access lists too, any of which could let somebody change the copy.
  ditto --noqtn --noacl "$app/Contents/MacOS" "$payload.new"
  # The password vault's web pages, which the app keeps in Resources rather than among its code
  # (package-macos-app.sh). The server looks for them beside itself.
  if [[ -d "$app/Contents/Resources/web-vault" && ! -L "$app/Contents/Resources/web-vault" ]]; then
    ditto --noqtn --noacl "$app/Contents/Resources/web-vault" "$payload.new/web-vault"
  fi
  version="$(extract CFBundleVersion <"$app/Contents/Info.plist")"
  printf '%s\n' "${version:-unknown}" >"$payload.new/.uncloud-version"
  chown -R root:wheel "$payload.new"
  chmod -R go-w "$payload.new"
  rm -rf "$payload.old"
  if [[ -e "$payload" ]]; then mv "$payload" "$payload.old"; fi
  mv "$payload.new" "$payload"
}

# The copy that ran before, back in its place.
restore_payload() {
  if [[ -d "$payload.old" ]]; then
    rm -rf "$payload"
    mv "$payload.old" "$payload"
  fi
}

xml() {
  local text="$1"
  text="${text//&/&amp;}"
  text="${text//</&lt;}"
  text="${text//>/&gt;}"
  printf '%s' "$text"
}

write_service() {
  local start_root="$1"
  cat >"$plist.new" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>$label</string>
  <key>AssociatedBundleIdentifiers</key><array><string>life.uncloud.app</string></array>
  <key>ProgramArguments</key><array><string>$(xml "$payload/Homebase.Server")</string></array>
  <key>WorkingDirectory</key><string>$(xml "$payload")</string>
  <key>UserName</key><string>$account</string>
  <key>GroupName</key><string>$account</string>
  <key>Umask</key><integer>63</integer>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><true/>
  <key>ThrottleInterval</key><integer>10</integer>
  <key>StandardOutPath</key><string>/dev/null</string>
  <key>StandardErrorPath</key><string>$logs/server-errors.log</string>
  <key>EnvironmentVariables</key>
  <dict>
    <key>HOME</key><string>$(xml "$host")</string>
    <key>Homebase__ConfigDirectory</key><string>$(xml "$host")</string>
    <key>Homebase__Root</key><string>$(xml "$start_root")</string>
    <key>Homebase__OwnAccount</key><string>true</string>
    <key>Homebase__HostFolders__Socket</key><string>$(xml "$bridge/host-folders.sock")</string>
    <key>Homebase__LogFile</key><string>$logs/server.log</string>
  </dict>
</dict>
</plist>
PLIST
  plutil -lint "$plist.new" >/dev/null || fail "Uncloud wrote a service description macOS can’t read."
  chown root:wheel "$plist.new"
  chmod 644 "$plist.new"
  mv "$plist.new" "$plist"

  # What crashes leave behind before the log file is open. Kept small and taken away in time.
  printf '%s\n' "$logs/server-errors.log $account:$account 600 3 1024 * N" >"$rotation"
  chmod 644 "$rotation"
}

service_loaded() { launchctl print "system/$label" >/dev/null 2>&1; }

# Takes it out, and waits until launchd has let it go as well as its port: bootout returns before
# either. The server stops answering first, then takes its time over Syncthing, the vault and mail,
# and until it has gone, the same service started again fails — "Bootstrap failed: 5". launchd
# kills a server still there after about 20 seconds, so 30 is enough.
stop_service() {
  launchctl bootout "system/$label" 2>/dev/null || true
  for _ in $(seq 1 60); do
    if ! service_loaded && ! curl -fsS -m 1 "http://127.0.0.1:$port/api/health" >/dev/null 2>&1; then
      return 0
    fi
    sleep 0.5
  done
}

# A few tries, in case launchd is still letting go of the one before; only the last one's complaint
# is said.
bootstrap_service() {
  local said="" try
  launchctl enable "system/$label"
  for try in 1 2 3; do
    if ((try > 1)); then sleep 2; fi
    if said="$(launchctl bootstrap system "$plist" 2>&1)"; then return 0; fi
  done
  if [[ -n "$said" ]]; then printf '%s\n' "$said" >&2; fi
  return 1
}

wait_for_service() {
  for _ in $(seq 1 120); do
    if curl -fsS -m 2 "http://127.0.0.1:$port/api/health" >/dev/null 2>&1; then return 0; fi
    sleep 1
  done
  return 1
}

start_service() {
  if bootstrap_service && wait_for_service; then return 0; fi
  # Failing here undoes the rest: a service set up just now is taken away again rather than left
  # failing in the background, and one that was already there goes back to what it ran before.
  fail "Uncloud didn’t start. What went wrong is in $logs, which only an administrator can open: sudo tail \"$logs/server.log\"."
}

# A drive retry doesn't change the installed service. If its first start failed, bring the same
# service back before returning the error to the app.
recover_service() {
  if ! service_loaded || ! curl -fsS -m 2 "http://127.0.0.1:$port/api/health" >/dev/null 2>&1; then
    stop_service
    if ! bootstrap_service || ! wait_for_service; then
      echo "Uncloud still isn’t running. Restart this Mac to try to bring it back." >&2
      return
    fi
  fi
  echo "Uncloud is running again. Try adding the drive again." >&2
}

# --- Staying awake ---------------------------------------------------------------------------------

# A Mac asleep hands nobody their files, and out of the box a Mac sleeps after a few minutes with
# nobody at it. Its own settings are left as its owner chose them, rather than changed for good:
# instead a second service holds it awake the way an app playing a film does, for as long as it
# runs — macOS's own caffeinate, as Uncloud's account. -i keeps it from sleeping with nobody at it;
# -s, while it is plugged in, from sleeping at all. Taking the service away lets it sleep as it was
# set to. Kept apart from Uncloud's own service, so that Uncloud starting again after a crash, which
# takes it a moment, isn't a moment for the Mac to fall asleep in.
write_awake() {
  cat >"$awake_plist.new" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>$awake_label</string>
  <key>AssociatedBundleIdentifiers</key><array><string>life.uncloud.app</string></array>
  <key>ProgramArguments</key><array><string>/usr/bin/caffeinate</string><string>-i</string><string>-s</string></array>
  <key>UserName</key><string>$account</string>
  <key>GroupName</key><string>$account</string>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><true/>
  <key>ThrottleInterval</key><integer>10</integer>
  <key>StandardOutPath</key><string>/dev/null</string>
  <key>StandardErrorPath</key><string>/dev/null</string>
</dict>
</plist>
PLIST
  plutil -lint "$awake_plist.new" >/dev/null || fail "Uncloud wrote a service description macOS can’t read."
  chown root:wheel "$awake_plist.new"
  chmod 644 "$awake_plist.new"
}

awake_loaded() { launchctl print "system/$awake_label" >/dev/null 2>&1; }

# Takes it out, and waits until launchd has: bootout returns before then, and the same service
# started again in the meantime fails.
awake_out() {
  launchctl bootout "system/$awake_label" 2>/dev/null || true
  for _ in $(seq 1 20); do
    awake_loaded || return 0
    sleep 0.5
  done
}

awake_in() {
  launchctl enable "system/$awake_label"
  for _ in 1 2 3; do
    if launchctl bootstrap system "$awake_plist" 2>/dev/null; then return 0; fi
    sleep 1
  done
  return 1
}

# Whether this Mac can start up by itself when the power comes back. A laptop can't — it has a
# battery instead — and doesn't list it.
can_restart() {
  pmset -g cap 2>/dev/null | awk '$1 == "autorestart" { found = 1 } END { exit !found }'
}

restart_setting() {
  pmset -g 2>/dev/null | awk '$1 == "autorestart" { print $2; exit }'
}

keep_awake() {
  local was
  write_awake
  if [[ -f "$awake_plist" ]] && cmp -s "$awake_plist.new" "$awake_plist" && awake_loaded; then
    # Already holding it awake, exactly as it would be: an update has nothing to change, and
    # nothing is stopped.
    rm -f "$awake_plist.new"
  else
    awake_out
    rm -f "$awake_before"
    if [[ -f "$awake_plist" ]]; then mv "$awake_plist" "$awake_before"; fi
    mv "$awake_plist.new" "$awake_plist"
    if ! awake_in; then
      # The one that was holding it awake goes back, rather than leaving it free to sleep.
      awake_out
      rm -f "$awake_plist"
      if [[ -f "$awake_before" ]]; then
        mv "$awake_before" "$awake_plist"
        if awake_in; then
          fail "macOS wouldn’t start Uncloud’s new way of keeping this Mac awake, so the one before carries on."
        fi
        rm -f "$awake_plist"
      fi
      fail "macOS wouldn’t start what keeps this Mac awake, so it may still go to sleep."
    fi
    rm -f "$awake_before"
  fi
  if can_restart; then
    # What it did before is kept once, the first time, so asking again doesn't lose it.
    [[ ! -L "$restart_was" ]] || fail "$restart_was is a link, which Uncloud won't follow. Remove it and try again."
    if [[ ! -f "$restart_was" ]]; then
      was="$(restart_setting)"
      printf '%s\n' "${was:-0}" >"$restart_was"
      chown root:wheel "$restart_was"
      chmod 644 "$restart_was"
    fi
    pmset -a autorestart 1
  fi
}

let_sleep() {
  local was
  awake_out
  rm -f "$awake_plist" "$awake_before"
  if [[ -f "$restart_was" && ! -L "$restart_was" ]]; then
    was="$(head -n 1 "$restart_was")"
    if [[ "$was" =~ ^[01]$ ]] && can_restart; then pmset -a autorestart "$was"; fi
    rm -f "$restart_was"
  fi
}

# Uncloud's account has to be there, and be Uncloud's, before anything runs as it.
set_up_already() {
  choose_account
  { dscl . -read "/Users/$account" UniqueID >/dev/null 2>&1 && looks_like_ours "$account"; } ||
    fail "Set Uncloud up on this Mac first."
}

install() {
  local server start_root
  [[ -n "$app" && -n "$owner" ]] || fail "Say which app and whose Mac: --app and --owner."
  server="$app/Contents/MacOS/Homebase.Server"
  [[ -x "$server" && ! -L "$server" ]] || fail "“$app” isn’t a copy of Uncloud this can run."
  dscl . -read "/Users/$owner" UniqueID >/dev/null 2>&1 || fail "There’s no account called $owner on this Mac."
  if curl -fsS -m 2 "http://127.0.0.1:$port/api/health" >/dev/null 2>&1 && [[ ! -f "$plist" ]]; then
    fail "Something is already answering where Uncloud runs. Quit it, then try again."
  fi

  if [[ -f "$plist" ]]; then had_service=true; fi
  choose_account
  own_dir "$base" root:wheel 755
  ensure_account
  # From here on, anything that fails is undone.
  changing=true
  stop_service
  install_payload
  if [[ ! -e "$host" ]]; then made_host=true; fi
  own_dir "$host" "$account:$account" 700
  if [[ -n "$legacy" ]]; then migrate "$legacy"; fi
  take "$host"
  own_dir "$files" "$account:$account" 700
  # The app, as the person signed in here, answers on a socket in this folder. They make it;
  # Uncloud's account, through the folder's group, can open it; nobody else can reach it.
  own_dir "$bridge" "$owner:$account" 750
  own_dir "$logs" "$account:$account" 700

  start_root="$files"
  if [[ -n "$root" ]]; then
    # A host turned off kept its folder, and picks it up again; a new one would never be used.
    if [[ -f "$host/homebase.db" ]] && ! $made_host; then
      fail "Uncloud already keeps everyone’s files on this Mac, from before it was turned off. Turn it on without choosing a folder; to move them, use Use Another Folder… afterwards."
    fi
    start_root="$(target_in "$root")"
    if [[ ! -e "$start_root" ]]; then
      mkdir "$start_root"
      made_target="$start_root"
    elif is_empty "$start_root"; then
      empty_target="$start_root"
    fi
    check_protectable "$start_root"
    give "$start_root"
  fi

  write_service "$start_root"
  start_service
  rm -rf "$payload.old"
  finished=true

  # Uncloud is running whatever happens here, so nothing is undone over it: a Mac left sleeping, or
  # left awake, is said, and the menu offers the change again. Run as a script of its own, which
  # stops at the first thing that fails — a step in an || list would carry on past it. One already
  # kept awake is set up again, so an update brings what keeps it awake up to date.
  if [[ "$awake" == off ]]; then
    /bin/bash "$0" let-sleep || echo "Uncloud is running, but this Mac may still be kept awake." >&2
  elif [[ "$awake" == on || -f "$awake_plist" ]]; then
    /bin/bash "$0" keep-awake || echo "Uncloud is running, but this Mac may still go to sleep." >&2
  fi
}

prepare() {
  local target
  [[ -n "$folder" ]] || fail "Say which folder: --folder."
  set_up_already
  target="$(target_in "$folder")"
  if [[ ! -e "$target" ]]; then mkdir "$target"; fi
  protect "$target"
  printf '%s\n' "$target"
}

# What the drive was like before this opened it to Uncloud, for putting back if Uncloud can't use it.
drive_target=""
drive_made=false
drive_owner=""
drive_mode=""
drive_lists=()
drive_volume=""

# As Uncloud's account, which its folder belongs to: root following a link left in there would write
# wherever that led.
as_account() { sudo -u "$account" "$@"; }

# Something from Uncloud's settings, while it runs. Not with -readonly: Uncloud closes its settings after
# each use, which takes away the files beside them that reading needs, and -readonly can't make those
# again. As Uncloud's account, whatever is made is Uncloud's own.
ask_settings() { as_account /usr/bin/sqlite3 -cmd '.timeout 5000' "$host/homebase.db" "$1"; }

undo_drive() {
  local entry private=false
  as_account /bin/rm -f "$host/add-drive.new" "$host/add-drive" "$host/add-drive.answer" || true
  if [[ -n "$drive_target" && -d "$drive_target" && ! -L "$drive_target" ]]; then
    if $drive_made; then
      rmdir "$drive_target" 2>/dev/null || { private=true; echo "Uncloud left its folder, “$drive_target”, on the drive." >&2; }
    # With anything of Uncloud's in it, it's Uncloud's after all, and stays private.
    elif ! is_empty "$drive_target"; then
      private=true
    elif [[ -n "$drive_owner" ]]; then
      chown -h "$drive_owner" "$drive_target" || true
      chmod -h "$drive_mode" "$drive_target" || true
      if ((${#drive_lists[@]})); then
        for entry in "${drive_lists[@]}"; do chmod +a# "${entry%%"$sep"*}" "${entry#*"$sep"}" "$drive_target" || true; done
      fi
    fi
  fi
  # Whose anything is only counts on a drive while it's told to, so that stays with what has to be private.
  if [[ -n "$drive_volume" ]] && ! $private; then diskutil disableOwnership "$drive_volume" >/dev/null 2>&1 || true; fi
}

# The disk something is on: volumes that share their room are on the same one, whatever else tells them apart.
disk_of() { stat -f %Sd "$1" | sed -E 's/^(disk[0-9]+).*/\1/'; }

add_drive() {
  local chosen device volume added root_now id answer said line waited unanswered
  [[ -n "$folder" ]] || fail "Say which drive: --folder."
  set_up_already
  [[ "$folder" != *$'\n'* ]] || fail "Uncloud can’t use a drive with a line break in its name. Rename it in Finder first."
  curl -fsS -m 5 "http://127.0.0.1:$port/api/health" >/dev/null 2>&1 || fail "Uncloud isn’t running. Start it, then try again."
  chosen="$folder"
  while [[ "$chosen" == */ && "$chosen" != / ]]; do chosen="${chosen%/}"; done
  [[ -d "$chosen" && ! -L "$chosen" ]] || fail "“$chosen” isn’t connected to this Mac."
  added="$(ask_settings "SELECT value FROM host_settings WHERE key = 'added_drive'")" ||
    fail "Uncloud’s settings couldn’t be read, so nothing was changed. Try again in a minute."
  [[ -z "$added" ]] || fail "This Uncloud already has another drive."
  root_now="$(ask_settings "SELECT value FROM host_settings WHERE key = 'root_path'")" ||
    fail "Uncloud’s settings couldn’t be read, so nothing was changed. Try again in a minute."
  [[ -n "$root_now" && -d "$root_now" ]] || fail "The drive everyone’s files are on isn’t connected. Connect it, then try again."
  if [[ "$(disk_of "$root_now")" == "$(disk_of "$chosen")" ]]; then
    fail "Everyone’s files are on that drive already. Choose a different one."
  fi
  # Another volume on the disk macOS is on, such as Recovery, has no room of its own.
  if [[ "$(disk_of /)" == "$(disk_of "$chosen")" ]]; then
    fail "That’s part of this Mac’s own drive. Choose a different one."
  fi

  # What somebody has just allowed Uncloud to use, it's only sure to have once it starts again.
  if $restart; then
    [[ -f "$plist" ]] || fail "Set Uncloud up on this Mac first."
    # Stopped in between, by its window being closed say, this would leave everybody without Uncloud.
    trap '' HUP INT TERM
    restarting=true
    stop_service
    start_service
    restarting=false
    stoppable
  fi

  # From here on, anything that fails is undone.
  drive_changing=true
  device="$(stat -f %Sd "$chosen")"
  volume="$(value "$device" VolumeName)"
  if [[ "$(value "$device" GlobalPermissionsEnabled)" == false ]]; then drive_volume="$(value "$device" MountPoint)"; fi
  # In a subshell, which this doesn't stop with unless told to.
  line="$(target_in "$chosen")" || exit 1
  if [[ -e "$line" ]]; then
    is_empty "$line" || fail "There are already files from an Uncloud in “$line”. Rename that folder, then try again."
    drive_owner="$(stat -f %u:%g "$line")"
    drive_mode="$(stat -f %Mp%Lp "$line")"
    while IFS= read -r said; do
      if [[ "$said" =~ ^\ *([0-9]+):\ (.*)$ ]]; then drive_lists+=("${BASH_REMATCH[1]}$sep${BASH_REMATCH[2]/ inherited / }"); fi
    done < <(ls -led "$line")
    drive_target="$line"
  else
    mkdir "$line"
    drive_made=true
    drive_target="$line"
  fi
  # The target is empty apart from a possible Finder .DS_Store. Leave existing
  # entries' ownership and permissions alone; the private directory protects them.
  check_protectable "$drive_target"
  chown -h "$account:$account" "$drive_target"
  chmod -N "$drive_target"
  chmod -h 700 "$drive_target"

  id="$(uuidgen)"
  as_account /bin/rm -f "$host/add-drive.answer"
  printf '%s\n%s\n%s\n' "$id" "$drive_target" "${volume:-$(basename "$chosen")}" | as_account /usr/bin/tee "$host/add-drive.new" >/dev/null
  # From when it's asked for until it's known how that went, this isn't stopped: Uncloud may be giving
  # the drive to everybody.
  trap '' HUP INT TERM
  as_account /bin/mv "$host/add-drive.new" "$host/add-drive"
  unanswered=0
  for ((waited = 0; ; waited++)); do
    answer="$(as_account /bin/cat "$host/add-drive.answer" 2>/dev/null || true)"
    if [[ "$(sed -n 1p <<<"$answer")" == "$id" ]]; then break; fi
    # Taken back only while Uncloud hasn't begun. Once it has, how that goes is waited for: undoing
    # this under it would take the drive away from everybody it has just been given to.
    if ((waited >= 60)) && as_account /bin/mv "$host/add-drive" "$host/add-drive.new" 2>/dev/null; then
      fail "Uncloud didn’t answer, so the drive wasn’t added. Try again in a minute."
    fi
    # Done with and nothing said, such as with no room left to say it in. What Uncloud has as its drive says.
    if as_account /bin/test -e "$host/add-drive" || as_account /bin/test -e "$host/add-drive.working"; then unanswered=0
    elif ((++unanswered >= 5)); then
      said="$(ask_settings "SELECT json_extract(value, '$.Folder') FROM host_settings WHERE key = 'added_drive'" 2>/dev/null || true)"
      if [[ "$said" == "$drive_target" ]]; then answer="$id"$'\n'added; else answer="$id"$'\n'refused; fi
      break
    fi
    sleep 1
  done
  if [[ "$(sed -n 2p <<<"$answer")" != added ]]; then
    said="$(sed -n 3p <<<"$answer")"
    said="${said:-Uncloud couldn’t use that drive.}"
    if [[ "$(sed -n 2p <<<"$answer")" == blocked ]]; then
      printf '%s\n' "$said" >&2
      exit 77
    fi
    fail "$said"
  fi
  drive_changing=false
  as_account /bin/rm -f "$host/add-drive.answer" || true
}

uninstall() {
  stop_service
  rm -f "$plist" "$rotation"
  let_sleep
}

case "$verb" in
  install) install ;;
  prepare) prepare ;;
  add-drive) add_drive ;;
  keep-awake) set_up_already; keep_awake ;;
  let-sleep) let_sleep ;;
  uninstall) uninstall ;;
  *) fail "Say what to do: install, prepare, add-drive, keep-awake, let-sleep or uninstall." ;;
esac
