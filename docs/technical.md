# Uncloud technical reference

Everything about how Uncloud works, how to run it from source, and how to configure it. For what
Uncloud is and how to set it up and use it, start with the [README](../README.md).
[`multi-user.md`](multi-user.md) is the design for accounts and isolation.
[`ios.md`](ios.md) is the design for the iPhone and iPad app, and how to build it.
[`vault.md`](vault.md) is the design for the password vault.

- [What's built](#whats-built)
- [Running from source](#running-from-source)
- [Where the host keeps things](#where-the-host-keeps-things)
- [Reaching the host](#reaching-the-host): home network, reverse proxy, tunnels
- [Bringing files in](#bringing-files-in), [Your own computers](#your-own-computers), [Keeping a copy](#keeping-a-copy)
- [Development](#development)

## What's built

**Accounts and isolation**

- Username-and-password accounts with sessions. The first account is the administrator; an
  administrator can add people, give them a new password, make them administrators too, sign them
  out for good, or delete them, and the last administrator can't be removed.
- One host folder holds a folder per account under `users/<opaque id>/`. Which folder a request
  may touch comes from the signed-in session, never from the request, and every path goes through
  one policy that refuses traversal, hidden entries and symbolic links.
- Sign-in guesses are throttled; changing a password signs you out everywhere else. The API checks
  host and origin, requires a custom header on anything that changes state, and refuses everything
  but sign-in without a session.
- Accounts, sessions, host settings and sealed connector tokens live in a control database in the
  preference directory, outside the storage folder.

**Browsing**

- Nested folders, breadcrumbs, browser back/forward, filtering and sorting within a folder, file
  details and downloads. Files are always read live from disk; a per-account SQLite cache in
  `.homebase/index.db` holds metadata and is rebuildable.
- Files are shown in the page without being downloaded: a photo in its details, and anything
  previewable in a viewer that steps through the folder. `GET /api/files` gives each entry a
  `preview` kind, and `GET /api/files/file?path=` sends the file inline under the same short list of
  kinds and the same policy as a shared link's (**Sharing by link**, below), after the same path checks
  as a download.
- Web pages, Evernote's notes and Notion's pages above all, open as pages in the viewer, and can be
  changed there when Uncloud brought them in. They're never sent to the browser as pages: see
  [Notes and pages](#notes-and-pages).
- HEIC and HEIF photos, which only Safari draws, are sent as a JPEG of at most 2560px that the host
  makes with `/usr/bin/sips` the first time each is looked at, here and through shared links
  (`PhotoPreviews`). JPEGs are kept in `.homebase/previews`, named by the photo's path, size and
  time so a changed photo is made again; the least recently looked at go past 512 MB an account.
  They're left out of backups and of the account's usage, though the host's allotment counts them.
  Two are made at a time across the host, the same photo asked for twice at once is made once, and
  one that can't be made within a minute is sent as itself and not tried again for an hour unless
  it changes. A host without `sips` (Linux) sends HEIC as it is.
- Photos and videos backed up from the iPhone app are ordinary files in `Camera roll/<year>/`, put there by `/api/photos`
  ([ios.md](ios.md#backing-up-photos)). Small JPEGs of them are in `.homebase/thumbnails`, which backups and the account's usage
  do count.
- The sidebar shows how much you are using and how much is free on the drive, or in the share of it
  an administrator has allotted Uncloud.
- Every folder shows its size, in My files and when browsing a place to add files from, without
  being asked for. The listing arrives first and each folder's size fills in as it's measured, a
  few at a time (`GET /api/files/size?path=` and `GET /api/imports/sources/{id}/size?path=`, both
  returning `{ bytes, files }`). My files counts what browsing shows, leaving out hidden entries and
  links, walked afresh each time. A place counts what an import would bring: a folder on the host
  is walked, and a Dropbox folder is measured from one recursive `list_folder`, paged, rather than
  a request per folder. Sizes from a place are kept for five minutes per account, so stepping back
  out of a folder doesn't ask Dropbox again, and forgotten whenever Dropbox is connected or
  disconnected, since the next account may hold different folders under the same names.
  **Add files** measures the folder being looked at too, first, and shows it above the list with
  **Add all**; ticking rows turns that into a running total of what's ticked (adding up the rows'
  sizes as they arrive, hidden entries left out) with **Add selected**. Ticking everything reads,
  and adds, as the whole folder.
- Copying, moving and deleting files and folders (`POST /api/files/copy`, `/move`, `/delete`),
  through the same path policy as browsing. Nothing is overwritten: an item whose name is taken
  arrives as `name copy` or `name 2`. A copy checks the drive has room, is built under `.homebase/`
  and moved into place whole, and leaves hidden entries and links behind. A folder that syncs with
  a computer, or holds one that does, can't be moved, renamed or deleted, since Syncthing would
  stop that folder with its marker gone. Nor can the folder an import is still writing into, until
  it finishes. In the browser, rows can be dragged onto a folder in the list, or onto a folder
  above in the path, to move them there; holding Option (Ctrl on Windows) copies instead, and a
  ticked row brings the rest of what's ticked. A drop onto the folder they're already in, or onto
  a folder that is one of them, does nothing.
- Renaming one file or folder where it is (`POST /api/files/rename` with `{ path, name }`). A name
  already in use there is refused rather than changed, since the name is the point; a change of
  capitals alone is allowed. Names can't be empty, start with a dot (they would be hidden), contain
  `/`, `\`, `:` or control characters, or run past 255 bytes.
- Making an empty folder (`POST /api/files/folder` with `{ path, name }`), in the folder `path`
  names, or at the top of My files when `path` is empty. The name is checked the same way as a
  rename, and one already in use there — by a file or a folder — is refused rather than changed.
  It is refused inside a folder an import is still writing to.
- Making files and folders favorites (`POST /api/files/favorite?path=` with `{ favorite }`), each person's own.
  `GET /api/files/favorites` answers `{ entries }`, all of them from whichever folder each is in, and every entry of
  a folder or a search says whether it's one (`favorite`), as a folder says of itself. They're kept in `file_favorites`
  in `homebase.db`, by where each is in its owner's folder, so a file isn't changed by being one. Each is
  kept as the drive spells it, and compared as the drive compares names: whatever their capitals on most
  Macs, and told apart by them on Linux. A favorite goes with its file, or with a folder it's in, when
  that's moved or renamed here, as a shared link does; deleted, it stops being one, and isn't one again when
  it's put back from Trash. One that goes by a route Uncloud doesn't see, such as from a synced computer, is
  left out of the list but kept, and is a favorite again if something comes back to that place. So a file
  renamed on a synced computer stops being one. A note's favorite in Notes is apart from these: it's in the
  note's own page ([notes.md](notes.md#favorites)).
- Sending files and folders from the browser, from whichever computer or phone somebody is using,
  into the folder they have open (`POST /api/uploads` with `{ destination, bytes, merge, files }`, answered
  with `{ id, arrived, partly }`, then `PUT /api/uploads/{id}?path=&modified=` once per file with the file as the body, then
  `POST /api/uploads/{id}/finish` with `{ destination, merge }`; `DELETE /api/uploads/{id}` throws one
  away; `GET /api/uploads` lists the ones never finished). Before that begins, `POST /api/uploads/compare` with `{ destination, files: [{ path, bytes, modified }] }`
  says which of those files are already there: `same` (equal size, and modified times within 2 seconds,
  since a Windows-formatted drive keeps time only that finely; a file described without a time is
  never `same`), `changed`, or `newer` (changed in
  Uncloud more recently than the copy about to be sent), plus which top-level `folders` already exist.
  A path Uncloud won't keep, or that goes through a link, is left off those lists. The page asks
  before sending anything when some of it is already there: adding the differences sends only the
  new and changed files and finishes with `merge: true`, which adds to folders already there and
  puts a replaced file in the bin once what replaces it is in the folder beside it; a file changed in Uncloud more recently than what arrived — asked
  again under the edit lock, because the comparison is from before the upload — is kept, and the
  arrival goes beside it. `merge` defaults to false, which is the previous behaviour. Keeping both
  sends everything and finishes with `merge: false`. Files that weren't sent are never deleted. The account's folder comes from the session like every other edit; the id is a random one
  only ever matched under that account's `.homebase/uploads/`, and the path inside it goes through
  the same path policy as browsing, so hidden names and anything reaching outside it are refused.
  Files are gathered there out of sight and moved into place together at the end, so a stopped
  upload adds nothing and leaves nothing; one nobody finishes is cleared away after a day. Until
  then it can be picked up: each upload keeps where it's going and `merge` in a hidden
  `.upload.json` beside what's arrived, and `GET /api/uploads` lists the account's unfinished ones
  that have anything in them — `{ id, destination, merge, names, files, bytes, lastArrived, keptUntil,
  arriving, partly, partlyBytes }`, `partly` counting files sent in pieces of which only the start
  arrived (named in `names` like the rest; their bytes are in `partlyBytes`, not `bytes`, and the page
  offers "Add what arrived" only when something arrived whole), `destination` being null for one begun before uploads kept it, and `arriving` true while a
  file of it is arriving now and for a minute after one arrived, so neither the pause before the next
  file nor the half a minute a page waits between tries of a file Uncloud didn't answer is read as the
  upload having stopped. A page that's offline, or on a computer asleep, can't say it's still there,
  so after that minute its upload is listed like any other. Beginning with `files` (`{ path, bytes, modified }`, as for a comparison)
  picks up the latest unfinished upload whose every arrived file is among them, the same size and
  modified within 2 seconds, wherever it was going, unless a file of it is being received at that
  moment. The minute after a file, which still shows as `arriving`, doesn't make adding the same
  files wait. `arrived`
  names those files, which needn't be sent again, the room check counts only the rest, and the upload
  then goes where, and finishes how, this beginning says. Without `files`, or with nothing that
  matches, a new upload begins and `arrived` is empty. Starting
  checks the drive has room for all of it, and each file checks again and counts its bytes as they
  arrive, so one sent without a length still stops short of the room held back; every megabyte it
  asks the drive again, so files arriving side by side can't eat into that room between them
  either. A name longer than the drive takes (255 bytes) is refused for that file alone,
  and so is one that differs from another file in the same folder only in capitals, on a drive that
  ignores them (a Mac's, usually), rather than being written over it. A retry of the same name
  replaces what arrived before, which goes first, so its room is given back. Each attempt at a file
  is written to a hidden file of its own and moved into place once whole, so a retry and an attempt
  still lingering on a dropped connection never write over each other, and finishing an upload never
  picks up a file half-written. At most eight files arrive at once per account, and an upload still
  arriving is marked as such every megabyte, so one file that takes more than a day isn't cleared away.
  A file nothing more of arrives for 45 seconds is given up on with a 408, which frees its turn, since
  a connection can go without either end hearing of it. Once files start
  moving into place, all of them are moved, even if the browser has gone. Without `merge`, nothing
  is overwritten: a name already taken arrives as `name 2`, a folder included. With `merge`, a
  folder joins the one already there and a file takes the place of the file there; a folder
  arriving where a file is, or anything arriving where a link is, still becomes `name 2`. Each
  file keeps its modification time. The request size limit is lifted for these requests alone.
  Files and folders can be chosen in **Add files** or dropped onto it, or dropped straight onto
  the list in My files, where a folder's row — or a folder above, in the path — takes them into
  that folder; a drop anywhere else is refused rather than letting the browser open the file in
  place of Uncloud. The
  page sends three files at a time with progress, retries one whose connection drops — or that
  Uncloud answers with a 408, or that nothing of has moved for a minute, which the page aborts — skips
  one Uncloud refuses by name, and gives up on the whole upload when the drive runs out of room or the
  session ends. "Nothing has moved for a minute" is measured by the clock, which carries on while the
  computer sleeps, rather than by a timer, which doesn't: so a laptop whose lid was closed partway
  sends what was on its way again within a second of waking, rather than waiting on connections that
  went to sleep with it. A file of 32 MB or less retried starts again from its beginning. A bigger
  one — an Evernote export, a long video — goes in 32 MB pieces (`PUT /api/uploads/{id}?path=&modified=&offset=&size=`,
  `size` being the whole file's), written one after another to a hidden `.parts/<sha256 of path, size
  and modified>.piece` and moved into place once the last byte is in. A piece is written from its
  `offset`, cutting anything an earlier try at it left past there. If the file has less than that, the
  answer is a 409 and the page asks how much arrived and carries on, as it does when a piece goes
  unanswered. One still lingering on a dropped connection gives way at once to a newer try at the same
  file rather than holding it for 45 seconds, and a try that has already given way stops before it cuts
  the file back. After a piece goes unanswered the page
  asks `GET /api/uploads/{id}/piece?path=&size=&modified=` how much has arrived (all of it only once
  the file is in its place in the upload; a piece file that has every byte but was never moved there —
  the request stopped, or Uncloud restarted, in between — is said to be one byte short, so the page
  sends that byte again and it's moved into place) and carries on from there, so a dropped connection
  costs only what was on its way. When the connection is given up on, what arrived of a file sent in
  pieces is kept like a whole file, and whatever an earlier page left is never thrown away. Beginning the same files again also answers `partly: [{ path, bytes }]`
  for files of which only the start arrived, so a page closed partway carries on too; a file changed
  since has a different piece name and starts again, and its first piece clears away what arrived of
  the old one. Each piece file has its path written beside it, in `<same name>.path`, since its own
  name says nothing about which file it is. Finishing an upload puts in place what arrived whole and
  leaves the start of any file sent in pieces where it is, with the upload, so "Add what arrived"
  never throws that away: adding the file again carries on from it, and the upload is listed as
  unfinished, or cleared away after a day, until then. While the browser says it's
  offline, a file waits for the `online` event and isn't counted as Uncloud failing to answer; while
  it's online, tries come 1, 2, 4, 8 and 16 seconds apart and then every 30, and the progress says
  which it's waiting for. Only once those waits add up to 10 minutes is the connection given up on,
  so a page left open carries on by itself, however long the computer slept. Then it keeps what
  arrived rather than throwing it away, and an upload picked up from an earlier try is kept whatever ends it — a
  refusal while sending, or while putting them in place — except **Stop**, since what that try left
  was never this one's to throw away. A page that opens lists the unfinished uploads not its own: while one is
  still arriving it asks again every 15 seconds for two minutes, long enough for its own last
  files from before a refresh to be noticed gone — including one Uncloud gives up on after 45 seconds,
  and the minute after that it still counts as arriving — and each stopped one is offered to be put in place
  as it is (where it was going, finished with its `merge`) or thrown away. That offer says when the last
  file arrived, and that a page still open on a computer asleep carries on by itself, since nothing
  can tell the two apart from here. A page that wakes to find its upload gone — put in place or
  thrown away elsewhere meanwhile, or cleared away after a day — says so rather than that it's kept. Adding the same files
  again picks it up, sending only the rest. If Uncloud doesn't
  answer the request to put them in place, the page says they may already be there and reads My files
  again, rather than inviting them to be added twice. More can be chosen or dropped while one is on
  its way: each waits in line on the page and goes once those ahead of it are in, one at a time, so
  it's compared with what's there by then and no two compete for the room left. One waiting for an
  answer about what's already there doesn't hold up the ones behind it, and is asked about again
  when its turn comes, so it doesn't send what they brought in meanwhile. One still waiting — or
  still being looked at — can be taken away before anything of it is sent.
- Deleting moves things into a per-account bin at `.homebase/bin/`: a folder per deletion, named
  by a random id, holding the item under its own name, beside an `<id>.json` record of where it
  came from, when, and how big it was. Being under `.homebase` keeps it out of browsing, copies and
  sync, and on the same drive, so deleting and putting back are renames. `GET /api/bin` lists it;
  `POST /api/bin/restore` puts things back by id, recreating missing parent folders and never
  overwriting; `/api/bin/delete` and `/api/bin/empty` delete for good. Anything older than 30 days
  goes the next time the account's bin is opened or added to, or Uncloud starts. The bin counts
  toward the account's usage until it lets go.

**Sharing with people here**

- Anybody can share files and folders of their own with the other accounts on the host, at the same three levels as a
  link has. What's shared stays in its owner's folder, and is read and changed there: there's one of it, in its owner's
  room, backups and synced computers, and in nobody else's. The user chose from drawings in December 2026: it has a page of
  its own under **My files**, and isn't among one's own files, where two folders could have one name; and an Editor can do
  everything in a folder, but nothing to the folder itself.

  | | Viewer | Commenter | Editor |
  | --- | --- | --- | --- |
  | A file | looks at it, if Uncloud can show it | and comments, under their own name | and downloads and copies it, and changes a page |
  | A folder | the same of all that's in it, now and later | the same | and adds, renames, moves and deletes in it |

- **An address says nothing of where it is.** Somebody else's is `.shared/<share>/<name>[/<where in it>]`, which no path
  in anybody's files can start with, since hidden names are refused. The name is there for whoever reads it and decides
  nothing, so an address goes on working once its owner has renamed the folder. Every route under `/api/files` takes one
  where it takes a path, and gives one back; so do `/api/uploads`' destinations. `PersonFiles`
  (`src/Homebase.Core/Sharing`) is the one place that turns one into a person's folder and a path in it, for whoever's
  asking and only as far as they were given it. From there the owner's own `LibraryService` does the work, under the same
  path policy, so nothing above what's shared, hidden, or behind a link can be named.
- **What somebody can do** with a thing is the most that any share of it, or of a folder it's in, lets them. Refusals are
  `403`, and a share that has ended, or was never theirs, is `404` whichever it was.
- **The thing that's shared** is its owner's to move, rename and delete, and to share. What's in a folder is an Editor's
  too, except a folder that the owner's computers sync, or one with such a folder in it. It's the folder something is in that
  has to be theirs to change, whichever address it's reached by: a folder shared to change, in one that's only to look at,
  stays where it is (`stays`, in a listing).
- **A file a page names** is downloaded by whoever can change that file, or can change the page when it's in one of the
  companion folders approved when its owner first shares it. Those grants are kept with the share, including for later
  recipients, and can't be enlarged by editing the page. An owner can share another folder separately to give access to it.
- **Between two people's files**, copying and moving both make a copy where it goes. A move then deletes the original,
  into the Trash of whoever had it, so nobody loses anything by somebody else moving it. Within one person's files a
  move is a rename, and links, comments, shares and favorites follow, as when its owner does it.
- **Uploads** are gathered in the sender's own `.homebase/uploads/`, so carrying on with one or throwing it away is theirs
  alone, and are put in the owner's folder as they finish. Whether they still may is asked again then. Both people's
  turns at editing are taken for that, neither held while waiting for the other, or two people adding to each other's
  folders at once could wait for ever.
- `GET /api/files/shared` answers `{ entries }`, each thing shared with whoever's asking by itself, with its `owner`,
  `access`, whether it's `isNew`, and `leaves` (that it's the very thing that's shared). `POST /api/files/shared/seen?path=`
  says it's been looked at, and `DELETE /api/files/shared?path=` takes it off their list and ends the share.
  `GET /api/notes/shared/new` counts the new ones as `files`, beside notes and lists, so that an app asks once for all of them.
  `POST /api/files/people` with `{ paths }` answers everybody else here with what they can do with those (`mixed` when it
  isn't the same for all of them, and `folder` for what they can because of a folder it's in), and `PUT` with
  `{ paths, person, access }` changes it for one, or stops with no `access`. With `fromNotes`, a note among them is shared as
  it is from Notes.
- **A link in somebody else's page** leads to what its reader has of that, and what a page links to is offered to be shared
  with it, as in Notes ([notes.md](notes.md#what-a-note-links-to)). `/?file#<path>` opens the web app on a file, as `/?note#`
  does on a note.
- **Notes are in both.** A note, a notebook or a to-do list is shared as that wherever it's shared from, and is in Notes or
  To-dos for whoever has it ([notes.md](notes.md#sharing-with-people)). Shared from My files, it's in **Shared with me** there
  too, as the folder or the file it is (`note_shares.in_files`): a notebook holds files that Notes doesn't show, and somebody who
  shared a folder says it's in their files. At first it was only in Notes, until the user shared a folder from Notion in December
  2026 and it wasn't to be found. It's one share in both places: changed, stopped, looked at or taken off the list in one, it
  is in the other. Shared from Notes it's only there, and an Editor of a notebook doesn't get to move and delete what's in it as
  one of a folder does. All of **Notes**, or of what came from Evernote or Notion, is a folder like any other.
- Shares are in `file_shares` in `homebase.db`, by owner, person and path. They follow a move or a rename, end when what
  they're of is deleted, and aren't brought back by restoring it. Turning an account off ends nothing but hides what it
  shares, and deleting one deletes its shares. A favorite of somebody else's file is kept by where its owner has it
  (`file_share_favorites`), since it's nobody's but whoever made it one. `GET /api/files/favorites` has those only for
  an app that says it knows what they are (`people=true`).

**Sharing by link**

- Anybody can share files and folders of their own by link, for people without an account, at one of
  three levels, each with everything the one before has: `view` (**Viewer**: look, nothing to
  download), `comment` (**Commenter**: also read and leave comments, below) and `edit` (**Editor**:
  also change the pages their owner could change, and download, a folder as a zip). Only an Editor
  link downloads. `POST /api/shares` with `{ paths, access }` makes one for one or more things in the
  account's folder (checked as a copy's would be: there, inside it, not the whole of it, and something
  inside another of them left out). `access` left out is `view`, so a request never gets more than it
  named; anything but the three words is `400`. The same set again is the same link, set to the level
  asked for now. `GET /api/shares` answers `{ reachable, links, withPeople }`, the last being where everything is
  that's shared with people here instead (below), and each link
  `{ id, url, access, createdAt, items: [{ path, name, isDirectory, here }], linked }`;
  `PATCH /api/shares/{id}` with `{ access }` changes one, and `DELETE /api/shares/{id}` turns it off.
  Only the account that made a link can see or change it; any other gets `404`.
- A link's address is `<address>/s/<token>`, the token 32 random bytes in base64url. `<address>` is
  where other computers reach this Uncloud — `Homebase__PublicUrl`, or the tunnel's — and only
  failing both the address the page was opened at, in which case `reachable` is false and **Share…**
  says nobody else can open links until **Access from anywhere** is on. Links live in `share_links`
  in `homebase.db`, found by the token's SHA-256 as sessions are. The token itself is kept too,
  sealed with AES-256-GCM under `host.key` against its owner and its own id, only so that its owner
  can copy it again; a database moved without its key still works, and its links can't be shown
  again. The level is the `access` column; `can_download` is kept beside it, true only for `edit`,
  for a host taken back to a version from before levels. Links from then were looked at, or looked at
  and downloaded: on upgrade every one becomes `view` and loses downloading, since downloading is an
  editor's now and nobody chose to let those people edit. Deleting an account deletes its links, and
  a disabled account's links answer as though they weren't there until it's enabled again.
- A link to a note or another page can lead on to what that links to of its owner's, when they choose so in **Share…**:
  `PATCH /api/shares/{id}` with `{ linked }`, all the paths there are to be, or none (`share_links.linked`). They're at the
  same level, aren't listed among what's shared, and go with a move and end with a delete as the rest does; a link whose own
  things are all gone is turned off whatever else it led to. `/api/shared/{token}/link?page=&href=` says which of them a link
  in a page is to ([notes.md](notes.md#what-a-note-links-to)).
- Opening a link needs no session: `/s/<token>` is the app's page, which reads `/api/shared/{token}`
  (`{ sharedBy, access, items }`), `/files?path=` and `/size?path=` to look around,
  `/file?path=` to show a file, and, only on an Editor link, `/download?path=` and `/zip?path=`
  (a folder, or with no path everything, written as one zip as it's read; ZipArchive's few remaining
  synchronous writes are held and sent ahead of the next asynchronous one). Paths are inside what was
  shared: their first part is the name of something the link shares, or that it also leads to (numbered when two would
  share a name), the rest goes down from there through the same path policy as browsing, so nothing beside or
  above it, hidden, or behind a link can be named. A link turned off, one that never was, and one
  whose owner is turned off all answer the same `404`. Everything under `/s` and `/api/shared` is
  sent with `X-Robots-Tag: noindex`, and like every page with `Referrer-Policy: no-referrer`, so an
  address isn't passed on to anywhere a shared page links to. At the foot of the page is a quiet credit,
  *Shared from Uncloud · uncloud.life*, as booking pages and guests' chat have. What a link's level doesn't allow is
  refused there with `403`, whatever the page shows: downloads on a Viewer or Commenter link
  (`/download`, `/zip`, and `/page-file?download=true`), comments on a Viewer link, and saving pages on
  anything but an Editor link. Changes through a link need the same `X-Homebase-Request: 1` header and
  same-origin request as every other change, so another site can't make them in a visitor's browser.
- An Editor link changes pages as their owner does, under the same rules ([Notes and pages](#notes-and-pages)):
  `GET /api/shared/{token}/page` says `editable` only when the link is an Editor's and the page is one
  Uncloud brought in or saved; `PUT /api/shared/{token}/page?path=` with `If-Match` saves over the
  version it was opened as (`412` if it changed), with the version before in its owner's bin, and
  `POST /api/shared/{token}/page/copy?path=` saves what was typed as a copy beside it. It answers
  `{ path, name }`: the copy's path in the link when the page is in a shared folder, or `path: null`
  for a page shared on its own, whose copy is in its owner's folder and not in the link. What's saved
  is what the editor makes and nothing else, and takes its owner's room. A link never adds, renames,
  moves or deletes files.
- What's shown in the page, here and in My files, is a short list of kinds that can't run anything on Uncloud's address
  (`SharePreview`): pictures, video, audio, PDFs, and text (`.txt`, `.md`, `.csv`, `.json` and the
  like, sent as `text/plain` and put on the page as text). Each is sent `inline` with
  `nosniff` and a Content-Security-Policy that loads nothing and, except for PDFs, whose viewers won't
  open under one, `sandbox`. Anything else — HTML and SVG above all — is refused with `415` and only
  ever downloaded, as everywhere else in Uncloud, so a page somebody shares can't run as a visitor who
  is signed in to this Uncloud in the same browser. A shared web page is shown only as the app reads it,
  never sent as a page ([Notes and pages](#notes-and-pages)). A Viewer or Commenter link has no download buttons, keeps the
  browser's own save menu off pictures and players, and asks Chrome's PDF viewer to leave its toolbar
  out; anything shown can still be kept, which **Share…** says.
- A link follows what it shares when it's moved or renamed in Uncloud (`/api/files/move` and
  `/rename`), and lets go of anything deleted there, at whatever depth; a link left with nothing is
  turned off. Restoring from the bin doesn't share anything again. A copy is never shared. Uncloud
  doesn't see what a synced computer does, so something renamed or deleted there leaves its link
  pointing at the old path, which shares whatever is next put there under that name; the owner's list
  says when something a link shares is no longer there.

**Sharing with people here**

- Notes, notebooks and to-do lists can be shared with other people's accounts, each as a Viewer, a Commenter or an
  Editor, and are among their own from then on: [notes.md](notes.md#sharing-with-people). What's shared stays in its
  owner's files, is kept track of in `note_shares` in `homebase.db`, and follows a move or rename and ends with a
  delete as a link does. Nothing else in My files can be shared between accounts yet, except by link.

**Comments**

- Comments belong to a file, not to a link: `share_comments` in `homebase.db`, keyed by the owner and
  the file's path in their folder, with which link each came through kept but never shown or used to
  decide who reads it. Everybody who can comment on the file through any link reads all of them, and
  so does its owner; a Viewer link reads none. A comment can answer one that starts a conversation
  (one level, `replyTo`), and a conversation can be resolved and reopened. On a page a comment can be
  about a passage: the words picked (`quote`, up to 1,000 characters) and up to 64 characters either
  side (`prefix`, `suffix`), from the page's text with a line between blocks. The app finds them again
  in the page as it is now, picking among repeats by what's either side, and highlights them; a
  passage no longer there is said to be gone, and its comment stays. Other files take comments on the
  whole file.
- Through a link: `GET /api/shared/{token}/comments?path=` lists a file's comments, `POST` adds one
  with `{ author, body, quote?, prefix?, suffix?, replyTo? }`, `POST …/comments/{id}/resolve?path=`
  with `{ resolved, name }` resolves or reopens, and `DELETE …/comments/{id}?path=` deletes. All of
  them need a Commenter or Editor link, and a file the link reaches. Somebody with a link signs with a
  name they give once, which the browser keeps in `localStorage`; it's trimmed, up to 60 characters,
  with control and direction-changing characters taken out, and shown as theirs, marked as through
  the link, never as checked. Their browser also keeps 32 random bytes it sends as
  `X-Uncloud-Commenter`; a comment keeps the key's SHA-256, which is how that browser, and only that
  one, can delete it again. A comment through a link without a well-formed key is refused (`400`),
  since nobody but the owner could ever delete it. A browser that won't keep anything uses one key for
  as long as the page is open. A comment shows readers `{ id, replyTo, author, byOwner, mine, body, quote,
  prefix, suffix, resolvedAt, resolvedBy, createdAt }`, and `byPerson` for one by somebody with an account here: nothing of where the file is in its owner's
  folder, which link it came by, or which browser.
- In My files, `GET /api/files/comments?path=` answers `{ comments, commenting }`, `commenting` saying
  whether any link lets people comment on the file now, or it's shared here with anybody who can, and `POST`, `…/{id}/resolve` and `DELETE` do
  the same for the owner, who signs as themselves and can delete anybody's. `GET /api/comments/recent`
  answers the latest 30 by anybody else, or every new one up to 200, `{ unseen, seenAt, comments }`,
  for **Shared links**. When that page has shown them it sends `POST /api/comments/seen` with
  `{ through }`, the newest it showed: that one and everything before it are seen, never going back
  to an older one, and one that arrived meanwhile is still new. It answers how many are, and
  `/api/comments/unseen` counts the same for the number beside **Shared links** in the sidebar.
  Nothing is sent anywhere else yet.
- Somebody a note is shared with here comments at `/api/notes/shared/comments`, under their account's name, and can
  delete their own wherever they're signed in: the comment keeps who they are in place of a browser's key, as
  `person:` and their id, which no key's SHA-256 looks like.
- A comment is up to 5,000 characters and a file holds up to 500, replies included, so a link can't
  fill the database. Comments follow their file when it's moved or renamed in Uncloud and are deleted
  with it, as links are, and don't come back when it's restored from the bin. Deleting a comment
  deletes its replies.

**Bringing files in** — several sources, one import engine

- **A folder on the host's computer**: a Dropbox, Google Drive, OneDrive or iCloud Drive folder a
  desktop app already syncs, an old drive, `Documents`. An administrator chooses which folders are
  offered; nobody signs in to anything.
- **A Dropbox account online**, read-only, over OAuth with PKCE. Each account connects its own
  Dropbox, through Uncloud's own Dropbox app, with nothing to set up.
- **Export files somebody downloads**, for services that can't be signed in to: the zips iCloud
  (privacy.apple.com) and Google Takeout make of everything an account holds, Evernote's notebook
  exports, and Notion's page and workspace exports. They're uploaded into the person's own folder
  and read from there.
- Imports run as background jobs with progress and **Stop**, check the drive has room before
  starting, never overwrite anything, bring only what's new on a repeat, and log provenance.

**Your own computers**

- Each person can keep a folder on their laptop or desktop in two-way sync with their Uncloud folder
  through [Syncthing](https://syncthing.net), which the host runs and supervises. Computers,
  folders and offers are owned per account. Deleted or replaced files are kept on the host for 30
  days. Syncing works from anywhere, not only at home.
- The Uncloud app for Mac pairs a computer with nothing to install, copy or type: it finds the host
  on the home network over Bonjour and shows a QR code, which its owner scans and approves on their
  phone. One-time pairing codes do the same without a phone ([The Uncloud app](#the-uncloud-app)).
- The `uncloud` command does the same on a Linux computer, with a screen or without one
  ([The Linux command](#the-linux-command)).

**Connected apps**

- Somebody can let Claude, or another AI, search and read the mail accounts they choose, read or change their notes, and
  search their files by name or by what's in them, over the Model Context Protocol, with a key that opens nothing else
  ([connected-apps.md](connected-apps.md)). What it changes in notes is shown on them and can be undone. Off until an
  administrator turns it on.
- Somebody who runs OpenClaw on another computer can chat with it from Home. It calls the host, with a key that opens only
  that conversation ([openclaw.md](openclaw.md)).

**Reaching the host**

- Loopback-only by default. It can be opened to the home network (host allowlist required, HTTPS
  with your own certificate or behind a reverse proxy), or to the internet through a tunnel: the
  bundled one, built on Tailscale's `tsnet`, needs only a free Tailscale account and one click;
  an existing `tailscale` or `cloudflared` install also works.

**Also in this repository**

- A landing page for [www.uncloud.life](https://www.uncloud.life/) that sells Uncloud through Stripe
  Checkout and emails buyers the Mac download ([`landing/`](../landing/README.md#checkout)).
- Integration tests over real temporary files and SQLite, and front-end tests that render the app
  in jsdom, run by `./scripts/check.sh` in CI on macOS and Linux.

**Not built yet**

- Sharing files and folders other than notes, notebooks and to-do lists between accounts, per-account storage quotas, search across folders, and a
  restore button for synced files.
- Direct connectors for Google Drive or iCloud. Their export zips are brought in instead (see
  [iCloud's and Google's export zips](#iclouds-and-googles-export-zips)), or their synced folders. Evernote
  can't be signed in to; its export files are brought in instead (see [Evernote's export files](#evernotes-export-files)).
  Nor is Notion; its export zips are brought in instead (see [Notion's export zips](#notions-export-zips)).
- A packaged, signed app, a background service that starts with the computer, and a desktop client.
  The folder chooser is macOS-only; elsewhere you type a path.
- Any backup. See [Keeping a copy](#keeping-a-copy).


## Running from source

The host needs to stay on and awake while people use it. Anything that runs .NET works; macOS is
the most exercised, and Linux runs in CI.

### Requirements

| | Needed for | macOS | Debian/Ubuntu |
| --- | --- | --- | --- |
| [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | Always | `brew install --cask dotnet-sdk` | [Microsoft's packages](https://learn.microsoft.com/dotnet/core/install/linux) |
| [Node.js](https://nodejs.org/) 22.12+ | Always, to build the interface | `brew install node` | [NodeSource](https://github.com/nodesource/distributions) or `nvm` |
| [Go](https://go.dev/dl/) | The bundled tunnel, when running from source | `brew install go` | [go.dev/dl](https://go.dev/dl/) |
| Xcode's command line tools, or poppler | [Connected apps](connected-apps.md#whats-inside-files) finding PDFs by what's in them; on a Mac, scans and photos too | `xcode-select --install` | `sudo apt install poppler-utils` |

`scripts/dotnet.sh` finds an SDK matching the major version in `global.json` on `PATH`, in
`~/.dotnet`, or in `~/.cache/homebase/dotnet`, and skips an older `dotnet` rather than using it.
Only the first dependency restore needs the internet; Uncloud itself works offline.

You don't need to install or start Syncthing. `./scripts/run.sh` and `./scripts/publish-macos.sh`
put a copy beside Uncloud — a pinned release whose checksum is checked, see
[Your own computers](#your-own-computers) — and Uncloud runs it with its own configuration under
the preference directory and stops it on the way out. If that download fails, everything except
**Computers** still works. `scripts/fetch-restic.sh`, which the same scripts call, puts
[restic](https://restic.net) there too, pinned and checksum-checked the same way and with its
BSD-2-Clause licence. It's carried for the backup feature that's on its way; nothing runs it yet.
Syncthing, restic and the tunnel are Go programs with other people's modules compiled in, and the
licences and notices of everything in each are in `THIRD_PARTY_SYNCTHING.txt`,
`THIRD_PARTY_RESTIC.txt` and `THIRD_PARTY_TUNNEL.txt`, which the app carries.
`scripts/go-notices.sh` writes them from the modules recorded in the binaries themselves; after
moving a version, run it again, as the publishing and checking scripts insist.

`scripts/build-reader.sh` builds `uncloud-reader`, which reads PDFs, scans and photos with what macOS has. The same two
scripts call it on a Mac. Without it, those files are found by their names.

The Mac app also carries [Vaultwarden](https://github.com/dani-garcia/vaultwarden) and the web
vault it serves, for the password vault ([`vault.md`](vault.md)), which an administrator turns on
under **Settings → Passwords**. Uncloud then runs it, on `127.0.0.1:8396` (`Homebase__Vault__Port`)
with its data in `vault/` in the preference directory, starts it again if it stops, and has its own
tunnel carry it on port 8443 of the host's address, without Vaultwarden's admin page. It finds the
program beside itself and the web vault there or in the app's Resources; `Homebase__Vault__Path`
and `Homebase__Vault__WebVault` point elsewhere, and `Homebase__Vault__Enabled=false` keeps it off
whatever Settings says. `GET`/`PUT /api/host/vault` read and turn it on or off, and list every
account in it with whose it is (`person`, and `formerly` for one whose person was deleted here).

Which account is whose is `vault_accounts` in `homebase.db`, and People gives it out:
`PUT /api/users/{id}/vault` (`{ on, email }`) turns Passwords on for somebody, inviting the address
or taking one already in the vault that nobody else has, or on again with their vault as it was, and
`{ on: false }` turns it off, which disables their account and keeps it; `DELETE /api/users/{id}/vault`
deletes a vault that's off. `GET /api/users` has each person's `vault`. Blocking somebody's sign-in
turns their account off too, and `DELETE /api/users/{id}?vault=delete` deletes their vault with them;
without it, the vault is kept off as nobody's. `VaultPeople` makes the vault match each change at
once if it's running, when it next answers if not, and every ten minutes. For accounts that are
nobody's, Settings keeps `DELETE /api/host/vault/invitations/{id}` (taking an invitation back, which
turns its account off rather than removing it, since Vaultwarden can't remove an account only while
it's still unmade), `POST /api/host/vault/accounts/{id}/enable` and `/disable`, and, for one that's
off, `DELETE /api/host/vault/accounts/{id}`. A person's own is refused there, as People's. `GET /api/vault`
is the **Passwords** page, for anybody signed in: the vault's address, their account, who to ask,
and for an administrator the organizations in the vault, who in them is waiting to be confirmed,
and everybody with Passwords. Vaultwarden is told `ORG_CREATION_USERS`, the addresses of
administrators with Passwords, and started again when that changes. There's no Mac release to fetch, so `scripts/build-vaultwarden.sh` builds it from source,
pinned to a commit, which needs rustup (`brew install rustup`) and takes several minutes the first
time; `publish-macos.sh` calls it and only the Mac app needs it, so a server run from source goes
without. Its licences and notices are in `THIRD_PARTY_VAULTWARDEN.txt`, which
`scripts/cargo-notices.sh` writes from the crates each build records in `vaultwarden.crates`.

### Start it

```sh
git clone https://github.com/ethanteng/homebase.git uncloud
cd uncloud
./scripts/run.sh
```

The run script installs the interface's dependencies when needed, builds it, and starts the server.
Leave the terminal open; Ctrl+C stops Uncloud. There is no background service yet, so if the host
restarts, run it again.

On a Mac you can instead build a self-contained executable, which needs neither the SDK nor Node
on the host; see [Desktop packaging](#desktop-packaging).

For remote access through the bundled tunnel, build the tunnel first (it needs Go). Turning it on
is done from **Settings** afterwards, not here:

```sh
./scripts/build-tunnel.sh
./scripts/run.sh
```

## Where the host keeps things

| What | Where |
| --- | --- |
| Everyone's files | The host folder you chose: `users/<id>/…` |
| Each account's metadata cache | `users/<id>/.homebase/index.db` (rebuildable) |
| What's in each account's files, while a [connected app](connected-apps.md#whats-inside-files) may search it | `users/<id>/.homebase/files.db` (rebuildable) |
| Each account's bin, 30 days of what they deleted | `users/<id>/.homebase/bin/` (not rebuildable) |
| Accounts, sessions, settings, sealed tokens, `host.key` | Mac app host: `/Library/Application Support/Uncloud/Host/` · from source on macOS: `~/Library/Application Support/Homebase/` · Linux: `~/.local/share/Homebase/` |
| Syncthing's configuration and the tunnel's identity | `syncthing/` and `tunnel/` in that same preference directory |
| The password vault, while it's on or since | `vault/` in that same preference directory |
| Everyone's files, unless a drive was chosen | Mac app host: `/Library/Application Support/Uncloud/Files/` |
| The server's log | Mac app host: `/Library/Logs/Uncloud/` · from source: the terminal it runs in |

Run one Uncloud per preference directory. Between accounts, isolation is enforced by Uncloud: one
process serves everybody and can read every account's folder. Whether the operating system keeps
*people signed in at the host* out of those folders depends on which account that process runs as;
see [Keeping the host private](#keeping-the-host-private).

### An added drive

A second drive gives everybody one more folder in My files, named after it, and leaves everything else where it is. At
the Mac, **Add a Drive…** in the menu bar runs `uncloud-host.sh add-drive --folder <drive>`, which makes an `Uncloud`
folder on it that's only the host's, then leaves a request (`add-drive`) in the preference directory. The server takes
it up, and says how it went in `add-drive.answer`; if it's refused, or never taken up, the script puts everything back.
The drive has to be on another disk than everyone's files and than macOS, and there can be one.

macOS keeps drives that can be unplugged from any program nobody has allowed to use them, whatever its account and the
folder's permissions, and only asks about apps somebody has open. Two programs meet that here:

- **The script.** Run through macOS's password prompt it counts as `authtrampoline`, a program of macOS's own, so allowing
  Uncloud.app changes nothing. For anything under `/Volumes`, **Add a Drive…** and **Use Another Folder…** run it in Terminal
  instead, which looks at the drive first so that macOS asks about Terminal.
- **The service.** When macOS reports “Operation not permitted”, the server answers `blocked` and the script puts
  everything back and ends with 77. The app asks the user to check that the folder is unlocked and the drive is writable.
  It also shows how to allow `Homebase.Server` under **Full Disk Access** if it's off. **Try Again** adds `--restart`
  so the service picks up a newly granted permission.

| What | Where |
| --- | --- |
| What's on it for each account | `<drive>/Uncloud/users/<id>/…`, with a `.homebase/bin/` of its own |
| What says it's that drive | `<drive>/Uncloud/.homebase/drive-<drive id>` |
| How it's reached | `users/<id>/<drive name>`, a link to the account's folder on it |
| Which drive, and what each account's folder is called | `added_drive` in `host_settings`, and `drive_folders`, in the control database |

- **The link is the only one that's followed.** Paths still refuse links at every step; this one is let through because
  the control database says it's there and where it leads. The folder itself can't be renamed, moved or deleted.
- **Without its marker the drive isn't there**, whatever is at its place, and nothing is read from or made there. My
  files shows the folder with "Drive not connected". It's back as soon as the drive is, without a restart.
- **It isn't synced.** The folder is in each account's `.stignore` before the link is made, so computers never hear of
  it. Moving something in removes it from them; the web asks first.
- **Moving between the drives copies.** The copy is made out of sight on the other drive, then what changed meanwhile
  is copied again, it's written out to the disk, put in place, and only then does the original go. If the original
  changed at the very last, it stays in Trash. The web sends `background: true` with `POST /api/files/move` and follows it
  at `GET /api/files/moves`, which says for a few minutes that it's `finished`; `DELETE /api/files/moves/{id}` stops it. A move that's cut off, by Uncloud stopping or the
  drive going, has changed nothing.
- **Each drive has its own Trash and its own free space.** The storage limit is about the main drive.
- **Mail, chat, calendars, notes made in Notes, the camera roll and what's imported** stay on the main drive.
- **Backups take it too**, see [the host's part](backup.md#the-host). For your own copy, include it beside the host's
  folder: most tools copy the link and not what it leads to.

There's no way yet to take a drive out again, or put another in its place.

### Keeping the host private

A host set up with the Mac app runs Uncloud as `_uncloud`, a hidden role account (an ID in
450–499, no password, no shell, kept off the login window, full name "Uncloud Service") that
nobody signs in to. If an account called `_uncloud` already exists that Uncloud didn't make, it's
left alone and Uncloud takes the first free name of `_uncloud_1` to `_uncloud_9`. The name it
chose is kept in `/Library/Application Support/Uncloud/account`, so every later step uses the same
one. Everything above
belongs to it and is `0700`, so the person signed in at the Mac — whoever set it up included —
gets "Permission denied" in Finder and Terminal. An administrator of the Mac can still get in on
purpose, with their password (`sudo`): the operating system can't keep an administrator out of
their own computer.

The app sets this up once, through macOS's password prompt, with
`Contents/Resources/uncloud-host.sh` (in the repository as
[`scripts/macos-host/uncloud-host.sh`](../scripts/macos-host/uncloud-host.sh)), run as root:

- **`install`** makes the account and the folders, and copies the app's `Contents/MacOS` to
  `/Library/Application Support/Uncloud/Server`, owned by root and writable by nobody else, with
  the app's version beside it. Run from the app itself, anybody who can change the app (its owner
  can, without a password) could have the service run something else as `_uncloud`. It then writes
  `/Library/LaunchDaemons/life.uncloud.host.plist`. That service runs `Server/Homebase.Server` as
  `_uncloud` with umask `077`, from startup, and restarts it if it stops. Its environment sets
  `Homebase__ConfigDirectory`, `Homebase__Root` (the folder to start with, adopted only while none
  is chosen), `Homebase__OwnAccount`, `Homebase__HostFolders__Socket` and `Homebase__LogFile`. An
  updated app finds its version differs from the copy's and offers **Update Uncloud…**, which runs
  `install` again. A copy that won't start is put back to the one before. Given `--legacy-config`, it moves in a
  host that ran as the person signed in. Its preference directory moves into `Host/`. If its files
  are in that person's home folder, which `_uncloud` can't pass through, they move to `Files/` (a
  rename on the same disk) and `root_path` is updated. Synced folders follow on the next start.
  Only `users/` and `.homebase` move when anything else shares the old folder, so nothing of
  anybody else's changes hands. Every check runs before anything moves, and if the service then
  doesn't start, it is all put back: settings, files, ownership and the folder setting.
- **`prepare --folder <folder>`** opens a drive or folder to `_uncloud` for **Settings** to use. It
  uses the folder itself if it is empty or already Uncloud's, and otherwise makes `Uncloud` inside it,
  so nothing already there changes hands. It refuses a path reached through a link anywhere along
  it, the system's folders, anything in a home folder (only `/Users/Shared` is offered), the top of
  a drive, and drives formatted without permissions
  (exFAT, FAT, NTFS). On APFS or Mac OS Extended drives it turns off *Ignore ownership on this
  volume* (`diskutil enableOwnership`), which external drives usually arrive with, and which would
  otherwise leave everything on them open. A drive used from another Mac may then show that Mac's
  files on it as belonging to someone else.
- **`keep-awake`** keeps the Mac from going to sleep, which would take everybody's files away until
  somebody woke it. It doesn't change the Mac's own sleep settings. Instead it adds a second
  service, `/Library/LaunchDaemons/life.uncloud.awake.plist`, which runs `/usr/bin/caffeinate -i -s`
  as `_uncloud`. That holds the same power assertion an app playing a film does: `-i` against idle
  sleep, and `-s` against sleep at all while the Mac is plugged in. It is kept apart from Uncloud's
  own service, so the Mac isn't given a moment to fall asleep while Uncloud restarts after a crash.
  The screen still sleeps as usual, and a laptop still sleeps when its lid is closed. On a Mac that
  lists `autorestart` in `pmset -g cap` (desktops, not laptops), it also sets `pmset -a autorestart 1`,
  so the Mac starts up again by itself after a power cut. The setting it replaced is kept in
  `/Library/Application Support/Uncloud/autorestart-before`. The app offers this, ticked, when it
  sets a host up, on its next update for a host set up before, and from **Keep This Mac Awake** in
  the menu. `install --awake on` (or `off`) does it as part of installing. Without `--awake`, a
  host already kept awake has its service rewritten, and one that isn't is left alone.
- **`let-sleep`** removes that service and puts `autorestart` back as it was.
- **`uninstall`** stops and removes the service, lets the Mac sleep again as `let-sleep` does, and
  leaves everything else as it is, still locked. Running `install` again picks it all up. To remove
  Uncloud from the Mac completely, after `uninstall`:

  ```sh
  account="$(cat "/Library/Application Support/Uncloud/account")"
  sudo dscl . -delete "/Users/$account" && sudo dscl . -delete "/Groups/$account"
  sudo rm -rf "/Library/Application Support/Uncloud" /Library/Logs/Uncloud
  ```

  The last line deletes everybody's files and accounts unless they were on a drive; copy them out
  first (as root) if they're wanted.

`_uncloud` can't read anybody's folders, so **Uncloud computer** under **Add files** reaches them
through the menu-bar app, running as the person signed in: it answers on
`/Library/Application Support/Uncloud/Bridge/host-folders.sock`, in a folder owned by that person
with group `_uncloud` and mode `0750`, so only the two can open it. The server asks it for
suggestions, to resolve and check paths, to list folders and to read files. The app refuses
Uncloud's own folders, and every refusal about which folders may be places still happens in the
server. While the app isn't open, places are shown as unavailable and **Add files** says why.

The server has no screen there, so it offers no folder chooser, and a folder `_uncloud` can't reach
is refused with a pointer to **Use Another Folder…** in the menu. Its log is `server.log`, which it
trims itself, and `server-errors.log` for anything printed before that is open (rotated by
`newsyslog`). Both are readable by root only, because a log can name somebody's files.

A host run from source, or on Linux, runs as whoever starts it, and they can read everything. On
Linux, give it an account of its own with systemd:

```ini
# /etc/systemd/system/uncloud.service, after:
#   useradd --system --create-home --home-dir /var/lib/uncloud uncloud
#   install -d -o uncloud -g uncloud -m 700 /var/lib/uncloud/files
[Service]
User=uncloud
Group=uncloud
UMask=0077
Environment=Homebase__ConfigDirectory=/var/lib/uncloud/config
Environment=Homebase__Root=/var/lib/uncloud/files
ExecStart=/opt/uncloud/Homebase.Server
WorkingDirectory=/opt/uncloud
Restart=always

[Install]
WantedBy=multi-user.target
```

`/opt/uncloud` is a `dotnet publish` of `src/Homebase.Server` (as `scripts/publish-macos.sh` does
for macOS, with `-r linux-x64`). **Uncloud computer** then only offers folders the `uncloud` user can
read.

### When it stops, or gets stuck

Whatever runs Uncloud starts it again when it exits: launchd on a Mac host, the Uncloud app on a
host that still runs it as the person signed in, systemd with `Restart=always`. None of them can
tell when it is still running but has stopped answering, so Uncloud watches for that itself. Every
30 seconds, from a thread of its own rather than the thread pool, it asks `/api/health` over the
socket it listens on, the way a browser would, giving it 10 seconds. Any reply counts. After three
unanswered in a row it logs why, stops its own Syncthing and tunnel so they don't hold their ports
against the Uncloud that comes next, and ends at once with `Environment.FailFast`, which whatever
runs it takes for a crash. Run from a terminal with `scripts/run.sh`, nothing starts it again, so
run it again. `Homebase__Watchdog__Enabled=false` turns this off, and `Homebase__Watchdog__Interval`
(`00:00:30` by default) sets how often it asks; it waits a third of that for each answer. It never
stops a process with a debugger attached.

### What can still keep it down

On a Mac, `Homebase.Core/HostPower.cs` reads what could stop the host staying on, with commands any
account can run, so Uncloud's own account can ask as well as the app: `pmset -g` (how soon it
sleeps, `SleepDisabled`, `autorestart`), `pmset -g batt` (a battery, and running on it), `pmset -g
cap` (whether it can start up after a power failure), `pmset -g sched` (repeating sleeps,
shutdowns and restarts) and `fdesetup status`. From those it says, worst first:

- it goes to sleep after so many minutes, unless the keep-awake service is there or sleep is
  disabled altogether;
- it's running on its battery;
- it's a laptop, so closing its lid puts it to sleep;
- it's set to sleep, shut down or restart on a schedule;
- it stays off after a power cut, where it could start up by itself;
- FileVault is on, so after a restart nothing on the data volume, Uncloud's service included, runs
  until somebody unlocks it by signing in. That is said, not fixed: FileVault is what keeps
  everybody's files safe if the Mac is stolen.

`GET /api/host/power`, for administrators, answers `{ checked, findings, state }`, where each
finding has a `code`, a short `title`, a `message` and whether **Keep This Mac Awake** puts it right
(`inMenu`). It reads the Mac afresh each time, and answers `checked: false` anywhere else. Settings
shows the messages under **Keeping this host on**, and the menu on the host shows the titles of
all but FileVault's, read again at most once a minute or straight away after it changes something.
FileVault is on for most Macs and nothing to put right, so it is said in Settings only, rather than
as a line in the menu that never goes away.


## Reaching the host

How Uncloud can be reached beyond the host itself. The [README](../README.md#6-let-everyone-in) walks through the recommended option.

### Reaching it from other computers

By default Uncloud binds `127.0.0.1`, regardless of `ASPNETCORE_URLS`. `Homebase__Bind` moves it; binding anywhere else **requires** `Homebase__AllowedHosts`, and the process refuses to start without it, because the host-header allowlist is what stops a name in somebody's DNS from turning a browser on the network into a way in.

```sh
Homebase__Bind=0.0.0.0 \
Homebase__AllowedHosts=uncloud.local,192.168.1.10 \
Homebase__Certificate__Path=/path/to/uncloud.pfx \
Homebase__PublicUrl=https://uncloud.local:5210 \
./scripts/run.sh
```

Without a certificate, passwords and files cross the network in the clear; Uncloud says so at startup rather than leaving you to notice. `Homebase__Certificate__Path` (with `Homebase__Certificate__Password`) serves HTTPS directly. `Homebase__PublicUrl` sets the address Dropbox returns to, which must match the redirect URI registered with your Dropbox app.

Behind a reverse proxy that terminates TLS, name it in `Homebase__TrustedProxies` (a comma-separated list of the addresses it connects from):

```sh
Homebase__Bind=127.0.0.1 \
Homebase__AllowedHosts=uncloud.local \
Homebase__TrustedProxies=127.0.0.1 \
Homebase__PublicUrl=https://uncloud.local \
./scripts/run.sh
```

Uncloud otherwise sees plain HTTP on a loopback address while the browser sent an `https://` origin, and refuses every sign-in as cross-site. Only the addresses listed here are believed, and only about the scheme and host — trusting those headers from anyone would let any client claim HTTPS or any hostname it liked. A forwarded host must still be one of `Homebase__AllowedHosts`.

A proxy named here is not believed about *who its client is*, because a client that could name itself could invent a new name per attempt and never meet the sign-in throttle. The cost is that everyone arriving through the proxy shares one throttle bucket, so put the rate limiting in the proxy if that matters. A tunnel Uncloud opened itself is the exception, below: it is not somebody else's proxy, so what it says about the client is Uncloud's own to trust.

### Reaching it from anywhere

Everything above puts Uncloud on the network the host sits on. To let everyone with an account
sign in from outside the house, Uncloud can open a **tunnel**: an outbound connection to a service
that already owns a name and a certificate. Nothing is forwarded at the router, no port is opened
to the internet, and no certificate has to be obtained here or renewed.

It is turned on in **Settings**, under *Reaching this host from anywhere*, and turned off
in the same place. Nothing is restarted either way: the tunnel opens or closes where it stands,
and everyone on the network carries on throughout. The choice is kept in `host_settings` beside
the storage root, so a host that was reachable comes back reachable.

Uncloud ships its own tunnel — a Tailscale node built from
[`tsnet`](https://tailscale.com/kb/1244/tsnet), the library rather than the daemon — so there is
nothing to install, no command line to meet, and no configuration file to find. The host stays
bound to `127.0.0.1`; the tunnel is the only way in from outside.

The first time it is turned on, the same panel shows one button: *Allow this host*. It goes to
Tailscale, where a free account says this machine is yours. Tailscale then wants a second yes,
about the tailnet rather than this host — Funnel allowed for it (Access controls → `nodeAttrs` →
`funnel`) and HTTPS certificates turned on (DNS) — and the panel asks for that the same way, as
*Open it to the internet*. The link behind it is the one Tailscale hands back for turning both on
at once, so neither is something anybody has to go and find. The public address appears by itself
once it is through. The node's identity is kept in `tunnel/` beside the accounts, so neither is
asked again while Tailscale accepts it.

Tailscale stops accepting it when the node's key expires, 180 days after it was approved unless the
tailnet says otherwise, or when somebody removes the machine. Nothing reaches the address from then
on, and the tunnel's listener never says so, so the tunnel asks its own status every ten seconds and
stops when Tailscale wants a sign-in, even while waiting for Funnel approval. Uncloud then opens it
again, which asks for approval as it did the first time, and **Settings** shows *Approve in Tailscale*.
For an expired key, the address is the
same afterwards. Meanwhile **Settings** has to be opened on the host, since the address doesn't work.
**Disable key expiry**, in the machine's menu in Tailscale, keeps a key from expiring. Uncloud can't
set that itself: only the tailnet's own administrator can, in the console or with an API credential
made there, and no consent screen of Tailscale's gives one to an app. A tagged machine's key doesn't
expire, but the tag has to be written into the tailnet's policy file first, which is more to ask of
somebody than the menu.

So it's said instead. The tunnel reports when the key expires (`uncloud-tunnel: expires=…`, or
`never`), `GET /api/remote-access` passes it on as `approvedUntil`, and administrators get a notice
over every page of the web app from two weeks before, while it can still be read from anywhere. Once the address has
stopped, the notice links to the approval.

On a host the app set up in an account of its own, the menu's **Access From Anywhere…** opens this
panel (`/?settings`), because that account's settings are its alone. On a host still running as the
person signed in, the menu's **Access From Anywhere** tick is the same switch, writing the same
setting; it restarts the server rather than opening the tunnel in place, because from outside there
is no signed-in way to ask it to do that. Neither one overrules the other.

The tunnel says why in words meant for a person, on a line Uncloud reads (`uncloud-tunnel:
trouble=…`) as well as to the log, so a failure it cannot get past — a tailnet whose owner isn't
the one sitting at the panel, say — is quoted in **Settings** rather than reported as a tunnel
that is generically trying again.

Anyone with an account signs in at that address exactly as they would at home, with the same
username and password; remote access is another door, not another set of keys.

### An address of the household's own

Beside the `ts.net` address, a household can have one on a domain it has bought, such as
`cloud.smithfamily.com`, through a relay of Uncloud's that passes connections on without being able to
read them. Settings asks for the address and shows one DNS record to add. It's only offered where the
relay's DNS has a place for that Uncloud, which today is nowhere. [own-address.md](own-address.md) has
how it works, and how to run the relay.

### Bringing your own tunnel

If you already run Tailscale or Cloudflare on this host, Uncloud will drive those instead of its
own — `tailscale` and `cloudflared` are expected to be installed and signed in already.

```sh
Homebase__RemoteAccess__Provider=tailscale ./scripts/run.sh
```

Uncloud runs [`tailscale funnel`](https://tailscale.com/kb/1223/funnel), reads the address out of
what it prints, and answers to it.

[Cloudflare Tunnel](https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/)
works the same way. Without a Cloudflare account it hands out a throwaway `trycloudflare.com`
address that changes every time the tunnel opens:

```sh
Homebase__RemoteAccess__Provider=cloudflare ./scripts/run.sh
```

A tunnel you have named and pointed at your own domain keeps its address, and Uncloud has to be
told it, because a named tunnel announces nothing on startup:

```sh
Homebase__RemoteAccess__Provider=cloudflare \
Homebase__RemoteAccess__Tunnel=household \
Homebase__RemoteAccess__Hostname=files.example.com \
./scripts/run.sh
```

| Setting | What it does |
| --- | --- |
| `Homebase__RemoteAccess__Provider` | `none`, `builtin`, `tailscale`, or `cloudflare`. Setting this at all decides the matter before launch, so **Settings** then reports remote access rather than changing it. Leave it unset to decide it there. |
| `Homebase__RemoteAccess__Hostname` | The address to answer to. Required for a named Cloudflare tunnel; the name to ask the tailnet for under `builtin`; otherwise read from what the tunnel announces. |
| `Homebase__RemoteAccess__Tunnel` | The name of a Cloudflare tunnel to run, instead of a throwaway one. |
| `Homebase__RemoteAccess__Command` | Where the tunnel program lives, if it isn't on the `PATH`. |
| `Homebase__RemoteAccess__Arguments` | The whole command line, replacing what Uncloud would have run. `{port}` is substituted. |
| `Homebase__OwnAddress__Relay`, `Homebase__OwnAddress__RelayKey` | Another relay than Uncloud's for [an address of the household's own](own-address.md), and the public key it signs with. |
| `Homebase__RemoteAccess__TimeoutSeconds` | How long to wait for an address before giving up. 180 by default, because the bundled tunnel waits for its first certificate before announcing one. |

Under `builtin` there is nothing to install: `./scripts/build-tunnel.sh` builds the tunnel (it needs
[Go](https://go.dev/dl/)) and `./scripts/publish-macos.sh` puts it beside the published application.
Under `tailscale` or `cloudflare`, install and sign in to that program yourself. Either way Uncloud
runs it, and stops it on the way out, so a funnel never outlives the host it was opened for.

Four things follow from turning this on, and are worth knowing before you do:

- **The first account is still made at the host.** Until one exists there is nobody on this
  Uncloud to refuse anybody, so whoever asks first becomes its administrator. Setting up is
  therefore refused through the tunnel, and has to be done at the computer or from its own
  network. Everything else is reachable through the tunnel as usual.
- **The address is settled before the first request is served, and startup fails if it can't be.**
  Remote access was asked for, and a host that came up without it would be quietly unreachable for
  everyone not on the network. A tunnel that drops *later* is only an outage of reaching the host
  from outside: Uncloud opens another in the background while everyone at home carries on.
- **Loopback becomes a trusted proxy.** The tunnel client runs on this machine and reaches Uncloud
  over `127.0.0.1`, and it is where TLS ends, so the `https://` origin the browser sent has to be
  believed for sign-in to work at all. Unlike a reverse proxy you configured yourself, a tunnel
  Uncloud opened is also believed about the client's address, without which the sign-in throttle
  would count everybody arriving through it into one bucket and ten wrong guesses from anywhere
  would lock out the whole household. Anything else with a shell on the host could claim the same
  — which it could already, since it can read every account's files directly.
- **`Homebase__PublicUrl` follows the tunnel unless you set it.** That address must be registered
  as the redirect URI of your Dropbox app. A throwaway `trycloudflare.com` name changes on every
  restart, so Dropbox can't be connected through one; use Tailscale or a named tunnel for that.

Uncloud is not a sandbox and this does not change that — see the note above. Opening it to the
internet means the passwords on this host are the whole defence, so pick good ones.

### Which tunnel, and what it costs you

|  | `builtin` / `tailscale` | `cloudflare` |
| --- | --- | --- |
| Who can read your files in transit | Nobody. TLS ends on this machine; Tailscale's relays carry bytes they can't decrypt. | Cloudflare. TLS ends at their edge, so your files pass through their servers in the clear. |
| Account needed | A free Tailscale account, once. | None for a throwaway tunnel; one for a named tunnel. |
| Address | Stable, and yours. | Changes every restart unless the tunnel is named. |
| Bulk transfer | [Funnel is meant for low-traffic services](https://tailscale.com/kb/1223/funnel) and is bandwidth-limited. Browsing and small files are fine; pulling a 4 GB video over it will not be. | Better suited to it. |

Neither is a good way to move a whole library across the internet. Both are a good way to reach
one from a phone. If large transfers from outside matter to you, put Uncloud behind your own
reverse proxy on your own name, as above, and keep the tunnel for convenience.


### Upgrading a single-user library

The folder a previous version used becomes the host folder, and nothing in it is moved. Files sitting at its top level are listed under **Settings**, and **Move them into my folder** renames each one into the administrator's folder — nothing is copied, and anything whose name is already taken is reported rather than overwritten.

## Bringing files in

Uncloud copies files and folders onto storage you own. An import happens **once**: after a file is
here, this copy is the one that counts, and Uncloud never goes back for it. Nothing already on disk
is ever overwritten.

Everything comes in through one place: **Add files** on **My files**. It asks where the files are —
the device the browser is on, this computer, an online account such as Dropbox, or a folder somebody
shared. Files from the browser's own device are sent by the page rather than imported (see
[What's built](#whats-built)); every other source is browsed and added the same way, because underneath it is the same import: the same walk, the same
room check, the same never-overwrite rule, the same log. iCloud, Google and Evernote are among
them, read from the export files each saves; a Google Drive sign-in would be an online account
like Dropbox if it comes.

What anybody adds is **theirs alone**. Sharing is a separate, deliberate step, not the default.

### A folder on this computer

The easy one, and the one to reach for first: nothing to sign up for, nothing to configure, and it
works for every service at once. If a desktop app already syncs a folder onto this machine —
Dropbox, Google Drive, OneDrive, iCloud Drive — add from that folder. An old external drive or a
`Documents` folder works exactly the same way.

**Uncloud computer** lists the folders Uncloud finds (`Desktop`, `Documents`, `Downloads`, `Pictures`,
`~/Dropbox`, `~/Google Drive`, `~/Library/CloudStorage/*`, and drives under `/Volumes`, leaving out
an app's installer left open — a drive holding nothing but an `.app` and a shortcut to
Applications) alongside any already used, all alike: open one and browse it, or add the whole
thing. **Choose another folder…** opens the folder chooser on the host, with a path box behind it
for anyone not sitting at the host. Files from a folder called *Documents* land in a `Documents/`
folder at the top of My files; a second folder with the same name is numbered rather than refused.

A browser on the host itself isn't offered **Uncloud computer** at all: the files in front of it are
already **This device**, and two cards for one machine read as two different places. "On the host"
is the test Dropbox's one-click sign-in uses (`atTheComputer` on `/api/imports/sources`): a
loopback connection that didn't arrive under the tunnel's name or through a proxy somebody else
configured. With remote access on, the tunnel names loopback as a proxy for itself, so somebody
else's proxy is recognised by the forwarding headers it adds. When that can't be told, both cards
stay, so nobody far away loses the host's folders on a guess.

Only someone who looks after the host (an administrator) is offered this computer at all, because
Uncloud runs as one operating-system user and can read whatever that user can — the administrator's
own files included. Letting a member name a folder would be a way around the isolation between
accounts rather than a feature. A folder an administrator adds is **theirs alone**: nobody else, other
administrators included, sees it or can read from it, and asking for it by id answers *not found*
rather than confirming it exists. Its owner can **Share this folder with everyone here**, after which
every account sees it under **Shared with you** by name and by who shared it — never by where it sits
on the disk — and can add from it into their own space. **Make private again** takes it back and stops
anyone else's import already running from it; **Remove from this list** stops every import from it.

Being able to read and share this computer's folders comes with looking after it and goes with it: an
administrator who is demoted, disabled or deleted stops being able to read their folders, and so does
everyone they shared one with, including any import already under way.

For the same reason as above, a folder can never be, contain, or sit inside the host's storage folder
or Uncloud's preference directory, and that is re-checked every time a folder is used rather than
only when it is added — moving the host's folder afterwards doesn't open a way in. Suggestions that
would break the rule, such as a drive that holds the host's folder, are left out. Paths inside a
folder go through the same policy the library uses: no traversal, no hidden entries, and symbolic
links are left out of listings rather than followed.

Taking a folder off the list, or unsharing it, touches nothing already brought home: those are
ordinary files in somebody's folder now.

A host from before folders had owners gives each existing one to its longest-standing administrator
and leaves it shared, since adding one then came with the warning that everyone could read it.

### A Dropbox account online

For Dropbox files that aren't synced to this computer. Each account connects its own Dropbox, and
the connection it authorises is the signing-in person's alone. Uncloud asks only for read-only
permissions, so it cannot change anything in anybody's Dropbox.

Connecting goes through Uncloud's own Dropbox *app*, which needs nobody to set anything up. On the
computer Uncloud runs on, a sign-in finishes by itself; from anywhere else Dropbox shows a code at
the end, which the person pastes into **Add files**. See [the Dropbox relay](dropbox-relay.md).

An app key is not a secret — Uncloud signs in with PKCE precisely because a program on somebody's
own computer cannot keep one, and there is no Dropbox app secret anywhere in Uncloud.

Earlier versions let an administrator set a Dropbox app key for everybody, let each person set their
own, and read one from `Homebase__Dropbox__AppKey`. Those are put away the first time a newer
Uncloud starts: the keys are deleted, and any connection made through one is signed out, because its
refresh token was issued to that app and Uncloud's own cannot refresh it. Connecting again goes
through Uncloud's own app. `Homebase__Dropbox__AppKey` is ignored from then on.

### Evernote's export files

Evernote isn't issuing developer keys to new apps (requests have been "on hold" through 2026), so
there is no sign-in to offer, and borrowing another app's key or a browser session cookie isn't
something Uncloud will do. What Evernote's
desktop app does still do is save any notebook, or up to 100 chosen notes, as an export file (`.enex`):
one XML document with every note's text in Evernote's markup (ENML) and every attachment in base64.
`EvernoteSource` is an `IImportSource` over those files, so turning them into notes is an ordinary
import, with the same room check, log and never-overwrite rule as everything else.

**Where things go.** The export files are added to `Evernote/` at the top of the account's folder,
from the browser like any upload (`POST /api/imports/evernote/folder` makes the folder first). The
source lists one notebook per `.enex` file directly in that folder, named after the file, and its
imports land in `Evernote/` too, so each notebook's folder sits beside the export file it came from:

```
Evernote/Recipes.enex                   the export file, kept as the complete copy
Evernote/Recipes/Pad thai.html          one page per note
Evernote/Recipes/Pad thai files/…       that note's attachments, when it has any
```

Once an upload from the Evernote panel has finished, the page asks for the whole source (`/`), so
choosing the files is the only step; notes already brought in are passed over by the log, as for
any source. Adding a newer export brings notes that are new; a note changed since keeps its first
version, because an import happens once.

**Reading a large file.** An export can be gigabytes, and the engine opens each note and attachment
separately, so reading the whole file per open would be quadratic. `EvernoteExport.FindNotes` goes
through the file once for the byte range of each `<note>…</note>`. Those markers can't appear
anywhere else, because ENML escapes `<` in text, attachments are base64, and every other field is
escaped text. Each note is then parsed on its own from a window onto the file (`FileWindow`), and an
attachment is decoded as it is copied (`Base64Element`) rather than held in memory. What a file holds,
including every page's rendered size so the room check is exact, is worked out once and kept per
file, by path, size and modification time. A file replaced by a newer export is read afresh.

**Names.** Exports carry no note id, so a note's key is when it was made plus a hash of its title,
and that key is the path the import log records it under; its name is only where it lands. A note
that has arrived (its page or any attachment is in the log) keeps the name it arrived with. Any
other note is named for its title, never takes a name the log already has, and, when another note
in the export shares its title, adds the day it was made, then a number. A newer export with notes
added or reordered therefore brings each new note under a name of its own and nothing twice, and a
note's name doesn't depend on whether another has arrived yet, so names hold still during an import.
A note renamed in Evernote has a new key, so it arrives again under its new name. Notes made the
same second with the same title (a batch brought into Evernote from elsewhere) are told apart by a
hash of their contents rather than their place in the file.
Titles are made safe for macOS, Windows and Linux (no separators or `*?"<>|:`, no leading dot) and
cut to 180 UTF-8 bytes, leaving room for a date, a number and an ending within a disk's 255.
Attachments keep their own names where the export has one, cut the same way with their ending kept,
gain an ending from their MIME type where they have none, and are numbered when two collide. A
request's path is only ever looked up among the paths the source handed out, never joined onto a
folder on disk.

**Pages.** `EvernotePage` writes each note as a standalone HTML page that needs neither Evernote nor
Uncloud: title, notebook, dates, tags and source URL at the top, then the note, then its Evernote
tasks and any attachments the text never placed. Pictures are shown where the note had them, audio
and video get players, other files are linked. ENML is an HTML subset, so conversion is a filter,
not a translation. An export file may come from anybody, though, so it is an allowlist: only ENML's
elements and their presentational attributes are written, `href` only for `http`, `https`,
`mailto` and `tel` (after removing whitespace and control characters, which browsers ignore in a
scheme), `src` only for web and `data:image` pictures, and `style` only when it can't fetch or
escape (`url(`, `expression(`, `@import`, backslashes). Scripts, frames, forms, embeds and every
event handler are dropped. The page also carries a Content-Security-Policy that refuses scripts,
objects, frames and forms. The server sends files as downloads, never inline, so a page is never
rendered on Uncloud's own origin.

Neither the export nor a note's markup is read with a DTD. Evernote's files name its DTD by URL,
and resolving it, or any entity a crafted file declares, would let a file somebody was sent reach
out from the host. HTML's named entities, which ENML gets from that DTD, are rewritten as numeric
references before parsing. Encrypted text (`en-crypt`) is left encrypted and said to be. A note whose
markup isn't well formed keeps its words as plain text. A note the file stops partway through, from
an export still being written when it was copied, is still listed and says so. Both are counted in
the notebook's summary, beside the note count people check against Evernote before cancelling.

### iCloud's and Google's export zips

Neither iCloud nor Google Drive and Photos can be signed in to from a server: Apple has no public
API for iCloud Drive or Photos, Google Photos stopped letting apps read a whole library in March
2025, and Drive's read-everything scope needs Google's paid yearly security review. Both will put
everything an account holds into zips to download, though — Apple at privacy.apple.com in parts of
up to 25 GB, Google Takeout in parts of up to 50 GB — and `ExportSource` is an `IImportSource` over
those zips, with an `IExportLayout` for each: `AppleExport` and `GoogleTakeout`.

**Where things go.** As with Evernote, the zips are uploaded into a folder at the top of the
account's folder, `iCloud/` or `Google/` (`POST /api/imports/exports/{icloud|google}/folder` makes it
first), and what's in them lands beside them. Once an upload from either panel has finished, the page
imports the whole source (`/`), and again while each import ends at the engine's 20,000-file cap
with more left, so a large photo library arrives without anybody adding it again.

```
iCloud/iCloud Photos Part 1 of 3.zip    the zips, kept until somebody deletes them
iCloud/Photos/2019/IMG_0001.HEIC        each photo once, in the year it was taken, with that date
iCloud/Albums/Birthdays.html            each album, as a page of links to its photos
iCloud/Recently Deleted/…               what was in the bin, kept apart
iCloud/iCloud Drive/…                   iCloud Drive's own folders
Google/Drive/…                          Drive's own folders (Docs as .docx and so on)
Google/Trash/…                          Google Photos' bin
```

**Reading zips in place.** Unpacking a 50 GB zip first would need its room twice. `ZipIndex` reads a
zip's central directory (zip64 included) and then each file's bytes straight from where they lie,
through a `FileWindow` and, for deflated entries, a `DeflateStream`. Nothing in a zip is believed:
every offset and length is held to the file; a file's contents stop at the size the directory gave,
which is what the room check counted, so a zip can't fill a disk; and each file's CRC-32 is checked as
it's read, so a part damaged or cut short in the download fails that file (skipped, with why) rather
than arriving as a broken photo. Paths are split on either slash, `.` parts dropped, and anything with
`..`, a NUL, or a symlink's mode is left out, and the zip is listed saying how many. Names not marked UTF-8 are read as UTF-8 if
they are valid, else as code page 437; Info-ZIP's Unicode path field wins when its checksum matches.
Each zip's directory is read once and kept until the zip's size or date changes. Encrypted entries and
methods other than stored and deflate are refused per file.

**Dates.** The dates on files in both exports are when the export was made, which is no use, so each
layout gets a photo's date from the export's own details and `IImportSource.KeepsDates` has the engine
set it on the file before moving it into place. Apple writes it in `Photo Details*.csv` beside the
photos (`originalCreationDate`, like `Thursday August 29,2013 7:08 AM GMT`, UTC to the minute), one
row per photo by name. Each part's spreadsheets describe that part only, and the same name is often a
different photo in another part, so a row is matched only within its own part (and its own
`Photos/` or `Recently Deleted/` folder). iCloud Drive's dates come from `Drive/Drive Details.csv`
(`Modified On`, `MM-DD-YYYY HH:MM:SS`, which reads as Pacific time), used only where a file's name and
size are one row's alone, since the spreadsheet names files without their folders. Google keeps a
photo's details in a JSON file beside it: `photoTakenTime.timestamp`, else `creationTime`, in Unix
seconds as a string. Its name is the photo's plus `.json` (before late 2024) or
`.supplemental-metadata.json`, cut to 51 characters in all. A `(1)` that was already part of the
photo's name stays in the details file's name; a `(1)` Takeout added to tell two photos apart moves
to after the ending. `-edited` copies (and the same in other languages) and live photos' videos
share the original's. `GoogleTakeout.Match` tries the name as written first, then the moved `(1)`,
then the longest cut-short name that starts what the full one would be, then — only when the name
has no `(1)` — the one file whose `title` is the photo's name. A photo
with no date at all goes in the year folder Google filed it under, or `Undated`, and carries no date
rather than the export's: so does any of Apple's files that nothing else dates. A file that arrived
before the part with its date (a Takeout part can hold a photo's details and not the photo) is given
that date on a later import, if it is still what Uncloud wrote: only the date, never where it is,
since its name and place are what album pages and the log find it by.

**Each photo once.** A photo's key is its size and CRC-32, which is the same in every copy of it and
every export it's in, so a photo in a year folder and three albums arrives once, and a newer export
brings only photos that are new. Other files are keyed by their path in the export with the part
taken off. Like Evernote's notes, a file that has arrived keeps the name it arrived with, and a new one
never takes a name the log already has, so a part added later can't land on top of one already in and
names hold still during an import; two photos that would share a name in one year are numbered. A
copy only ever in the bin (Google's `trashed`, or Apple's `Recently Deleted/`) goes in a folder of its
own instead of among the years.

**Albums** become pages rather than second copies of their photos (`AlbumPage`): links and pictures
pointing up into `Photos/`, no scripts, the same Content-Security-Policy as Evernote's pages. Apple's
are `Albums/<title>.csv`, a column of photo names (headed `Images`, `imgName` or `imageName`), usually
in a different part from the photos; a name stands for every photo of that name, since nothing else
says which, and spreadsheets for albums of the same name are put together. Takeout's are folders with a small JSON of their own that has a `title` and no photo
dates (`metadata.json`, `Metadaten.json`, and so on), holding copies of the photos, or in some 2026
exports only their details files, which are then matched to photos by title and date taken.
A page is the one file the engine may bring again: it's marked `Refreshable`, so when a part added
later puts more photos in its album, its new version replaces the one Uncloud wrote — only while that
file is still exactly what Uncloud wrote, by the hash in the log, so a page somebody edited or deleted
is left alone. A page only ever gains photos: what an arrived page already shows is read back from its
links and kept, so adding a part after the earlier zips were deleted doesn't shrink it. A page too large
to read back (over 16 MB) is left as it is rather than made again from less.

**Recognising them.** Takeout zips have everything under `Takeout/`, then a folder per product; Google
Photos is found by its name in the languages it's been seen in, or by being media with JSON beside
it, and every other product (Drive above all) keeps its folders under its own name. Takeout numbers
its parts `-001` and so on without a total, so only a gap can be called missing, and since which product
a missing part held can't be told, the part is listed by its own name. Apple's zips have one
folder at the top, named after the part ("iCloud Photos Part 2 of 5", translated, such as
"iCloud-bilder Del 2 av 5"), so what a part holds is told from what's in it: `Photos/Photo Details*`,
`Albums/`, `Memories/` or `Recently Deleted/` for photos, `Drive/Drive Details.csv` for iCloud Drive;
anything else Apple sent keeps its own folder. Missing parts are said beside the count. A zip that
isn't either, or is the other one's, is listed with why and brings nothing. With Advanced Data
Protection on, Apple sends the spreadsheets without the photos, and the Photos folder says so.

Not yet: shared albums, which Apple sends as zips inside its parts, arrive as those zips; Memories
aren't brought; nor are `.tgz` Takeouts, or a file Takeout put outside any zip for being too big.

### Notion's export zips

Notion can be signed in to, but only by an app that keeps a secret for the code exchange
(`/v1/oauth/token` takes the client secret). Dropbox's relay is
safe because PKCE leaves the code useless to it; a Notion relay would have to hold Uncloud's secret
and make the exchange itself, and so see every household's token. And signed in, the API reaches
only the pages ticked on its consent screen, as blocks to render, three requests a second. Notion's
own Export is better on every count: any page with **Include subpages**, or a whole workspace from
Settings, as HTML or Markdown & CSV. `NotionExport` is an `IExportLayout`, so these go through
`ExportSource` like iCloud's and Google's zips, into `Notion/`.

**A zip inside a zip.** A workspace comes as `<uuid>_Export-<uuid>.zip` holding one deflated
`Export-<uuid>-Part-1.zip`, whose files are all under `Export-<uuid>/`. A deflated zip can't be read
in place, so a layout that says `OpensZipsInside` has every zip at the very top of one of its zips
unpacked, once, into `.homebase/exports/<provider>/`, checked against its CRC on the way, after the
same room check as every other write, so an administrator's allotment holds it. Since late 2026 the
download can also be one zip with `Export-<uuid>/` straight inside it, which is read in place. If there isn't
room, the zip says so and it's tried again next time. Backups leave the unpacked copy out: the zip
it came from is already kept, and the copy is made again from that. So does the usage a person sees
beside My files, which the zip they can see already accounts for; the host's allotment, walked from
above every account, still counts it. The unpacked copy is named
for the zip it came from as that zip is now (a hash of its path, size and date, then of the part's
name), so a replaced zip is unpacked afresh and a copy whose zip has gone is deleted whenever the
export is read and when the account's workspace is made, at the first request after a start. A
single folder every file in a zip is inside, and that isn't a page's, is left out of where things
land: `Export-<uuid>/`, or the one a zip gets when somebody opens Notion's and compresses it again.
`index.html` at the top, Notion's own list of pages with unencoded links, isn't brought, nor is
anything a Mac adds to a zip (`__MACOSX/`, `.DS_Store`). A zip is taken as Notion's when it has a
titled page or table in it, or when everything in it is inside `Export-<uuid>/`: a part of a
workspace can hold only some pages' files or tables, with the pages themselves in another part.

**Names.** Pages and databases are `Title <32 hex>.html` or `.md`, databases' tables `.csv` and
`_all.csv`; until late 2025 the folder beside a page that holds what's inside it was `Title <32
hex>/`, and since then it's `Title/`. Ids are taken off, and a page and its folder are named as one:
siblings that would share a name, in the order of what Notion called them, become "Notes",
"Notes 2" and so on, each folder with its page. A folder without an id goes with the page of the
same title beside it, the first of several. Since late 2026 each teamspace's pages are in a folder
named by an id alone inside the teamspace's, `Home/<32 hex>/`. That folder is passed through: what's
in it lands, and is named together with, what's in the folder above. A folder named by an id alone
beside the page of that id is that page's, unless something already arrived inside it. An id folder
that something already arrived inside is kept — a teamspace's, so a newer export joins the pages
brought before the folder was left out, and a page's, so the files already in it keep the key they
arrived with and aren't brought again. `IExportLayout.Read` is told what has arrived, by key, for
this; layouts that don't need it ignore it. Folders that land in one place — from two zips, or two
told apart only by their ids, or passed through — are named together, a level at a time. Titles keep
120 bytes, so
what's added still fits. An attachment's name with `%XX` in it is decoded once, since Notion spells
out Cyrillic and the like that way and never otherwise writes a `%` in one. A `%` that isn't a real
encoding, in a name or in a link, is left as written, so it can't stop the import.

**Attachments kept apart.** Until late 2026 a page's pictures and files were in its folder. Since
then a workspace's are each alone in `attachments/<uuid>/` at the top, and pages link to them there,
with `data-notion-file-alias` saying what the file was called in Notion (`Brian Mahony.pdf` for
`Brian_Mahony.pdf`). So the pages are read while the export is, once each time its zips change, and
each attachment goes back beside the first page, in the order of where pages are in the export,
that links to it: into that page's folder, named as Notion called it, with the ending the file
really has. One that no page links to goes into `Attachments/`. Its key stays
`/attachments/<uuid>/<name>`, so a newer export doesn't bring it twice.

**Keys.** A page is `<id><_all?><ending>`; a file in a page's folder is `<that page's id>/<path
beneath it>`; anything else is `/<path>`. So a newer export, with pages moved or renamed since, brings
only what's new, and a page in two exports arrives once. Like Evernote's notes, a page that has
arrived isn't brought again when it has changed.

**Links.** Pages come out of the zip through `ExportFile.Rewrite`: read whole (up to 64 MB; larger
ones are copied as they are), made over with where every other file landed, by key, from the same
tree that named them. In HTML, every double-quoted `href`, `src`, `data-notion-file` and
`data-notion-image` in a tag; in Markdown, every
`](address)` and `](<address>)`, round brackets paired, and the tags Markdown pages carry for
callouts — but not inside a fenced code block (three or more backticks or tildes, closed by a line of
at least as many) or a code span, which keep a link-shaped example exactly as it was written. An HTML
page's code is escaped, so nothing in it looks like a tag. A relative address is decoded once (attachments' are written twice-encoded), resolved
against the page's folder in the export, turned into a key and pointed at where that landed; if
nothing is there, it's tried again as written, since a link to an attachment kept apart isn't
encoded twice and its name can have `%28` in it as written. An
address on `notion.so`, `notion.site` or `notion.com` ending in a page's id goes to that page if it
came home; a link to a database's table that isn't in the zip, which Notion often leaves out, goes to
the database's page, and a link to a database's page that isn't there goes to its table, the one
with every row last. `#fragments` are kept; anything else is left as it was. Links are written
percent-encoded a part at a time. CSV cells are left as they are, ids and all. HTML pages get the
same Content-Security-Policy and referrer `<meta>` as Evernote's, first in `<head>`; the Prism
scripts Notion puts before code blocks don't run, and its Prism and KaTeX stylesheets still come
from cdnjs when a page is opened, as in Notion's own export. A rewritten page's size is counted as
the zip says plus what the header and numbered names could add, which is what the room check uses.

Zips dropped under the wrong service say where they go: Google's and Apple's layouts recognise a
Notion page or a workspace's `Export-…-Part-N.zip`, and Notion's recognises theirs.

Not yet: page dates (the zip's are the export's, so pages carry the day they arrived), and full titles
where Notion cut a name short, which are in each page's `<title>`.

### Either way

Files land at the top of My files, in a folder named after where they came from (`Dropbox/`,
`Documents/`), as ordinary files the normal browser shows. They share the top level with anything
else there, such as a folder synced from a laptop: a folder of the same name is added to, never
overwritten, and a file already in the way is reported as skipped. Importing a folder again
brings only what is new; anything already imported, hidden, or blocked by an existing file is listed
as skipped rather than silently passed over, and one unreadable file doesn't abandon the rest. A
folder Dropbox refuses to list is retried before Uncloud gives up on it, and giving up is reported
when the import finishes and written to the log rather than left to be noticed.

What has arrived stays in the log whatever happens to it afterwards, so a file deleted, moved or
renamed since it came in is left out of the next import like any other: right for something
deleted on purpose, baffling for somebody who deleted an import to start again. `GET
/api/imports/sources/{id}/gone` says how much of what came in from a place isn't where it landed
any more (`files`, `bytes`), and Add files says so under the list; `POST
/api/imports/sources/{id}/gone/forget` takes those out of the log, so the next import brings them as
the place has them now, wherever they'd land now. What is still where it landed stays in the log,
edited or not, so nothing is brought twice; nothing in the library is touched; and it's refused
while an import is running, since that writes the log as it goes. Uncloud can't tell moved from
deleted, so something moved comes in again beside where it went. A place that works names out from
the log (an export's layout, Evernote's notes) works them out again afterwards (`IImportSource.Forgot`).

`POST /api/imports` takes `remotePaths`, several files and folders side by side (or `remotePath`,
one), and brings them as one import: one walk, one room check for all of them together, one result.
Among several, one that has gone since it was listed (or is refused by name) is skipped rather than
failing the rest; anything wider, like an expired Dropbox connection, fails the import as it would
for one. The top of a Dropbox account can be added whole — Dropbox won't describe its own root, so
Uncloud doesn't ask. Files already here are counted (`alreadyHere` in the result) rather than carried
through the import, and don't count towards the 20,000 files one import collects at most, so adding
the same thing again after reaching the limit carries on from where the last one stopped. An import
that stops at the limit says so (`more` on the job and its result): its progress counts "of the
first 20,000" rather than passing the limit off as the size of the folder, and when it finishes it
asks for the same thing to be added again for the rest.

An import runs on its own rather than inside the request that started it, so **My files** shows how
far it has got — how many of how many files, and how much has arrived — and **Stop** ends it.
Whatever already arrived stays; only the rest is dropped. Leaving the page or reloading doesn't
cancel anything: the import carries on and My files picks it back up, then says what arrived with a
**Show them** link to the folder it landed in.

The space left on the host's drive is on every page: large in the sidebar, with a bar of what is
yours, what everything else takes and what is free, and as a pill in the top bar that stays on a
phone. The button beside the logo folds the sidebar down to its icons, which this browser remembers,
and the pill's icon and bar sit at its foot then, its words on a hover. It turns amber under 10% (or 5 GB) free and red under 3% (or 1 GB), and refreshes every minute,
every few seconds while files are arriving. **Add files** repeats it. Every import measures what it
would bring before downloading anything, and refuses outright when the files wouldn't fit — running
the drive out of room halfway through a folder is worse than not starting. Some room is always left
over, so the local index still has somewhere to write.

An administrator can hold Uncloud to part of the drive under **Settings → Storage limit**: a
set number of bytes, or a percentage of the room Uncloud could have, which is the
drive's free space plus what Uncloud already holds under `users/`. Counting Uncloud's own files in
keeps a share the same size as they grow, and shrinks it only when something else on the computer
takes space. It is stored as `storage_allotment` in `homebase.db` and set through the
administrator-only `GET`/`PUT /api/host/storage` (`{ "bytes": n }`, `{ "percent": p }`, or `{}` for
the whole drive). Every check that writes — copies, uploads as they arrive, import estimates and
starts — and the space everybody is shown then see the allotment's remaining room as though it were
the drive, so they stop at it in the same way and the same words; `/api/storage` adds `capped` when
it's the allotment, not the drive, that is running out. An allotment below what Uncloud already holds
deletes nothing and leaves no room until it's back under. What Uncloud holds is measured by walking
`users/` once, then again in the background every five minutes while anything is asking, and afresh
after files left at the top of the host's folder are moved into an account, since a rename doesn't
change the drive's free space; in between,
whatever the drive gains or loses is put down to Uncloud, which keeps an upload's room current a
megabyte at a time without walking anything.

Syncthing writes what computers send without asking Uncloud, so it is held to the allotment its own
way: the `minDiskFree` of every folder Uncloud keeps for an account (anything else in Syncthing's
configuration is left alone) is set to the free space the drive has to keep for Uncloud to stay
within its share — what Uncloud could have, less the allotment, and never under the 1% Syncthing
keeps by itself. Syncthing then refuses to bring in any file that would take the drive below it,
and tries again later. Uncloud's own writes don't move that figure (each byte written is a byte
less free), so it only changes when the allotment does or something else on the computer takes or
frees space. It is set when a folder is added, when Syncthing starts, when an allotment is saved,
after files are moved in from the top of the host's folder, and checked every ten minutes after
(walking `users/` first if the last walk is stale, so a check acts on what it finds),
changing a folder only when it is out by more than 256 MB, because a configuration change restarts
the folder. Without an allotment, folders are put back to Syncthing's 1%. Files held back show in
**Computers** as waiting for room, counted from Syncthing's `insufficient space in folder` errors.

Dropbox sign-in uses the authorization-code flow with PKCE, so there is no client secret — an app
key is not one, which is why it is safe to set from a settings screen. The refresh token is sealed
with AES-256-GCM under the host key and stored against the account that connected it, never in the
library folder where it would travel alongside imported files; the account and provider are
authenticated alongside it, so a sealed token moved between accounts fails its tag check rather than
handing over somebody else's Dropbox. Because Dropbox returns the browser by a cross-site redirect
that may not carry a session, the PKCE state names the account instead — and the address the person
was on, so a sign-in started at `127.0.0.1` comes back there instead of landing on `localhost` and
reading as a sign-out. Only an address this host already answers to is accepted as a return address.

Each file is written beside its destination and moved into place, so an interrupted transfer can't
leave a half-written file, and the move never overwrites — a file that appears mid-transfer wins. The
revision (or, from a folder, the size and modification time) and a SHA-256 of each import are
recorded in `.homebase` as provenance: what came from where, and when. A folder on this computer is
copied, never moved: the originals stay exactly where they were.

## Notes and pages

Evernote's notes and Notion's pages arrive as web pages ([Evernote's export files](#evernotes-export-files),
[Notion's export zips](#notions-export-zips)), which open in any browser. They also open in Uncloud,
as pages, and can be changed there. Nothing about this asks anything of an import: it works on the
files as they are in each person's folder, including everything brought in before it existed.

**Never a page on Uncloud's address.** HTML is still never sent to a browser as a document:
`/api/files/file` and `/api/shared/<token>/file` refuse it with `415`, as before. A page's listing
says `preview: "page"`, and `GET /api/files/page?path=` (and `/api/shared/<token>/page?path=`) sends
its markup as a string in JSON, with its version as an `ETag`: the SHA-256 of its bytes. A page over
8 MB, or not UTF-8, isn't opened (`413`, `415`); it's downloaded as before. The app parses the
markup with the browser's `DOMParser`, into a document of its own that runs nothing and loads
nothing (with its `style`s renamed first, so the app's policy isn't asked about them and the console
stays quiet), and shows only what its editor's schema has: paragraphs, three levels of heading,
quotes, lists and checklists, code, rules, tables, pictures and line breaks; bold, italic,
underline, strike, code and links (`homebase-web/src/pages`). No class, id, name or style comes
through. A link keeps its address only if it's to the web, email, a phone or a path beside the page,
checked after spaces and control characters are taken out, as a browser would; a picture only if
it's beside the page, on the web, or a PNG, JPEG, GIF or WebP written into it. Pictures on the web
are never fetched — the page shows a placeholder — so no website learns when a page is read. A path
is resolved from the page's own place, each part decoded once, and one that climbs out of the folder
or names something hidden leads nowhere. A link to another page opens it in turn; to any other file,
opens it the way the viewer would, or downloads it.

Before that, Evernote's and Notion's own ways of writing a page are made plain (`clean.ts`):
Notion's one-item lists joined (it writes one per item, so numbering would start again each time),
its to-dos made checklist items, toggles opened, callouts made quotes with their icon, columns put one
after another, bookmarks and links to pages made links, and equations shown as their TeX; Evernote's
lines (a `div` each) made paragraphs, its to-dos (a box ahead of a line) checklist items, its code
blocks code, and its players dropped beside the link that's kept. What goes — colours, columns,
toggles, callouts, embedded media, equations — is counted, and **Edit** says so before anything is
changed. Only a page from Evernote or Notion has an **Edit**: one saved here opens to be changed, and is
saved as it's typed in ([notes.md](notes.md#saving-as-its-typed)).

**Which pages can be changed.** Where a page came from is read from its head, and decides only
whether it may be changed, never what's shown (`PageSource`): a note Uncloud wrote from Evernote
(`generator` "Uncloud, from an Evernote export", there since the first), a page from Notion's HTML
export (Uncloud's policy, which every page carries as it arrives, and no generator), and a page the
editor saved (`generator` "Uncloud"). An album page an export wrote ("Uncloud, from an export of …")
is rewritten by the next export, so it isn't, and nor is any other web page in somebody's folder:
those open to read. A page's owner can change it, in My files, and so can whoever has an Editor link
to it ([Sharing by link](#whats-built)), under the same rules; no other link can.

**Saving.** `PUT /api/files/page?path=` with `If-Match` sends the editor's content as XHTML. The
server reads it with an `XmlReader` that knows no DTD, against the same short list of elements the
schema writes, checks every link and picture again the same way, and refuses anything else rather
than dropping it, since the editor never makes it (`PageMarkup`). It then writes a page of its own:
the same head and stylesheet as Evernote's notes, so it still opens in any browser, with the policy
that nothing in it may run, `generator` "Uncloud", the old page's `created` and `keywords`, `updated`
now, and a title from its first heading; a checklist item is written the way Evernote's are, a box
ahead of its text (`PageDocument`). Under the library's edits lock (`SavePageAsync`) it checks again
that the page can be changed and that no import is writing there, that there's room, and that the
page is still the version the editor opened, by its hash, once before it's written and once more just
before it's put in place. A page that changed meanwhile — a laptop sent a newer one, say — is left as
it is and the editor told (`412`); it offers to save what was typed as a new page beside it instead
(`POST /api/files/page/copy`, “Name copy.html”, never overwriting). The new page is written out of
sight in `.homebase`, given the old one's permissions, and moved over it in one step, so the path is
never empty: Syncthing sees it change, share links still lead to it, and the import log still has it,
which is why a newer export never brings the original back over it (imports skip what's already been
brought in). A copy of the old one goes to the bin first, unless a version of that path went there in
the last ten minutes, so saving now and then while working doesn't fill it.

**Shared.** A page shared on its own keeps its pictures in a folder beside it that the link doesn't
share, so `GET /api/shared/<token>/page-file?page=&src=` serves what the page names, by the address
the page gives it, when that's inside the page's own folder (“Title files” for Evernote, “Title” for
Notion) or inside what the link shares, and nothing else; it's shown under the same rules as
`/file`, and downloaded only when the link allows downloads.

**Notes and to-dos** ([notes.md](notes.md)) are pages too, and add to all this, with Notes and To-dos in the web
app: new pages, pictures added to one, checklist lines with a day (`data-day`), a time, a repeat and a place
among the rest for it (`data-time`, `data-repeat`, `data-order`) and when they were done (`data-done`), pages that
say in their head that they're a favorite or archived, and saving as it's typed. A save that names its `sitting` puts one version an hour in the bin
rather than one every ten minutes, isn't refused for that same editor's own saves, and has any line ticked
elsewhere meanwhile ticked in it too. `GET` on either page route answers `304` to an `If-None-Match` that
names the version there now; through a link, both that and a save's answer say in the tag whether the link lets
people edit, since that can change without the page changing.

**Not yet:** attachments other than pictures, tables of one's own, and editing together at once. Notion's Markdown export opens as plain text.

## Your own computers

Each person can keep their files in a folder on their own laptop or desktop as well. Add, change or
delete a file there and the same happens on the host, and the other way round; a computer that was
offline catches up when it reconnects. Open **Computers** in the sidebar.

The sync protocol is [Syncthing](https://syncthing.net)'s, not Uncloud's: device identity,
discovery, NAT traversal, encryption and conflict handling are all its work. The host runs one
Syncthing, supervised by Uncloud with its own home directory under the preference directory and its
own loopback-only API port, started and stopped with the app. If it stops by itself, **My
computers** says so and Uncloud starts it again after five seconds, waiting longer each time it
stops again soon after starting, up to five minutes; the Uncloud app does the same for a computer's
own Syncthing. Nothing needs installing on the
host: `scripts/fetch-syncthing.sh`, which the run and publish scripts call, downloads a pinned
Syncthing release (macOS and Linux, Apple Silicon/arm64 and Intel/amd64), refuses it unless its
SHA-256 matches the one pinned in the script — taken from the release's checksum file after checking
Syncthing's release signature — and puts it beside the application with its MPL-2.0 licence. That
copy is used ahead of anything on the `PATH` and never upgrades itself; a new version is a change
to the script. `Homebase__Syncthing__Path` still points at a different binary if you'd rather.
With [the Uncloud app](#the-uncloud-app), people's own computers need nothing installed either;
without it, each person installs Syncthing and pairs by device ID:

1. On your computer, add the host's ID (shown in **Computers**) as a remote device.
2. In **Computers**, paste your computer's ID and **Add computer**.
3. Either **Sync folder** in Uncloud — a folder such as `Documents`, or leave it empty for all of
   your files — and accept the offer in Syncthing on your computer; or share a folder from your
   computer, and **Start syncing** when it appears under **Shared from a computer**. An offer of a
   folder whose ID this host made (`uncloud-…`) is never listed there: it's a folder that was
   stopped here, which a computer goes on offering back because stopping leaves its copy alone.

Instead of copying device IDs, a computer can pair itself with a code. **Get a pairing code**,
under **Other ways to connect** in **Computers**, shows a ten-character code that works once, for
ten minutes. **Open in the Uncloud app**, shown there to a desktop browser that isn't on the host,
gets one and hands it to the app as an `uncloud://pair?address=…&code=…` link, so nobody types it. A client on the
computer sends it to `POST /api/sync/pair` as `{ "code", "deviceId", "name" }`, without a session
and with the `X-Homebase-Request: 1` header, and gets back `{ "hostDeviceId", "accountName", "folders" }`. With `"syncEverything": true`, which
the Uncloud app sends, the computer is also brought in on every folder the account already syncs,
or the whole account folder if nothing syncs yet, and `folders` lists them for it to set up.
That computer is now paired with the account that asked for the code. Codes are stored only as
hashes, a new one replaces the last, wrong guesses are throttled per address, and a mistake that
isn't the code's — a malformed device ID, a computer another account already has — doesn't use it
up.

The Uncloud app pairs the other way round: the computer asks first, and the person it belongs to
approves. `POST /api/sync/pair/requests` with `{ "deviceId", "name", "syncEverything" }`, without a
session, answers `{ "id", "secret", "expiresAt" }`. The app's **Sign in to connect** opens
`<address>/?pair=<id>` in that computer's own browser, and **Scan with a phone that's signed in
instead** shows the same address as a QR code. Opened, that address is a page of its own: signed
out, the sign-in says a computer is asking; signed in, it asks **Add this computer?**
(`GET /api/sync/pairing-requests/{id}`, which answers `{ "name", "expiresAt", "state" }`).
Approving it (`POST /api/sync/pairing-requests/{id}/approve`) pairs the computer with whoever
approved, as redeeming a code would; **Don't add** (`POST /api/sync/pairing-requests/{id}/decline`)
says no, for good. Meanwhile the app asks `POST /api/sync/pair/requests/{id}/answer` with
`{ "secret" }` every couple of seconds; that answers `{ "approved": false }` until somebody has
answered, then `{ "approved": true, "result" }` — the same result a code gets — or
`{ "approved": false, "declined": true }`, once, after which the request is gone for the computer.
Until it runs out, the person who answered sees `state` as `added` or `declined` if they open the
link again, rather than an error; anybody else is told it's gone. The id is on the computer's screen for anyone to read, and only ever leads to a page that
needs a session; the secret never leaves the computer. So a photo of the QR code can neither
approve the request into somebody else's account nor collect what was approved. Requests last ten
minutes and are kept in memory: a computer asking again replaces what it asked before, no more
than 32 wait at once and 8 from any one address, and a host that restarts forgets them, so the app
asks again and shows a new code. The page asks people to approve only a computer they're setting up
themselves, because a link somebody else sends would add *their* computer to your account.

A computer belongs to one account until that account lets it go, so the app lets it go itself when
it disconnects, with no session. `POST /api/sync/computers/release-challenge` with `{ "deviceId" }`
answers `{ "nonce", "expiresAt" }`. The app signs
`uncloud-release-v1\n<host's device ID>\n<its device ID>\n<nonce>` with its own Syncthing key and sends
`POST /api/sync/computers/release` with `{ "certificate", "nonce", "signature" }`: the certificate is
Syncthing's `cert.pem`, and the signature is base64. The host works the device ID out from the
certificate as Syncthing does (the SHA-256 of its DER, in base32 with Luhn check characters), checks
that it's the computer the challenge was for, and checks the signature with the certificate's key:
Ed25519 for a key Syncthing 2 made, ECDSA or RSA up to 4096 bits for an earlier one. Then it does
what **Remove** in **Computers** would. The key never leaves the computer, and the host already
trusts whoever holds it with everything the account syncs, so nothing new is handed out or kept,
and computers paired before this are covered too. A challenge lasts two minutes and is good for one
try. Challenges are handed out for any well-formed device ID, at most 32 waiting at once and 8 from
any one address, and refusals are throttled per address like pairing codes. A spent or made-up
challenge, a certificate that isn't that computer's, the wrong key and a computer the host doesn't
have all get the same `404`.

The app signs the same way, with a challenge of its own each time, to ask where its folders go
(`/api/sync/computers/folders`, signing `uncloud-folders-v1`) and whether its person is signing in to
Google for a calendar (`/api/sync/computers/sign-ins`, signing `uncloud-sign-ins-v1`), which has it
listen on `127.0.0.1` for the browser coming back ([calendar.md](calendar.md#the-uncloud-app-catching-it)).

On a Mac, the host announces itself on the local network over Bonjour, as `_uncloud._tcp` under the
computer's own name, with a TXT record carrying `url=` and the address other computers reach it at:
`Homebase__PublicUrl` if that was set, or the tunnel's. It is asked again every ten seconds, since a
tunnel allowed after startup brings an address the host didn't have before, and it carries no
`url` at all while there's nowhere another computer can reach it; the app then says to turn on
**Access From Anywhere**, and keeps looking until it's on. **Computers** shows the same address,
from `GET /api/sync/reach` (`{ "address" }`, null while there's none), before anybody starts. The address is all that's announced, and it is no key to anything —
everybody still signs in. `Homebase__Announce=false` stops it. A host on Linux doesn't announce
itself, so its computers type the address.

Syncthing has one configuration for the whole host and no idea of accounts, so Uncloud records
which account every computer and every folder belongs to and answers everything from that record.
Each person sees and manages only their own computers, folders and offers; a computer can be paired
with one account only; a folder can only be made inside your own space and only sent to your own
computers; and a pairing request is refused without saying which other account has that computer.
Disabling an account pauses its computers, and deleting one removes them — refused while Syncthing
can't be reached, so nothing carries on writing into the folder of an account that no longer
exists. Folders synced by the older administrator-only version are given to the account whose
folder they are in the next time Uncloud starts.

Uncloud's index is kept out: before Syncthing first sees a folder, Uncloud writes a `.stignore`
there that excludes `.homebase`, `.mail` (the mail copy and its live index), `.calendar` (the calendars' copy) and `.DS_Store`, adding
to any rules already in it. One synced
folder can't sit inside or around another. Moving the host's folder moves where every synced folder
points; if the new one doesn't hold the files, Syncthing stops that folder with an error rather than
treating the empty folder as everything having been deleted.

Folders are two-way (`sendreceive`). If a file changes on both sides while they're apart, Syncthing
keeps both and renames the loser with `.sync-conflict-` beside the winner, so you may have a
duplicate to tidy up. **A deletion on your laptop deletes the file here.** Every synced folder on the
host keeps what it deletes or replaces for 30 days under a hidden `.stversions` folder
(Syncthing's staggered versioning), which is how a mistake on a laptop is undone — there is no
restore button yet, so that means copying it back out of `.stversions`.

Syncthing connects through its global discovery and relays by default, so your computers keep
syncing when they're away from home, whether or not the host has a tunnel open for the web
interface. A pairing code can be redeemed, and a pairing request made, through that tunnel too;
guesses and requests are counted per client, the same as sign-in.

`Homebase__Syncthing__Path` runs a different Syncthing than the bundled one,
`Homebase__Syncthing__GuiPort` moves its local API off 8390, and
`Homebase__Syncthing__Enabled=false` switches the whole thing off.

## Keeping a copy

Syncing isn't a backup of the host, and nothing else copies your files anywhere. One host, one
drive: if that drive dies, everything that exists only there is gone. Set up a backup before you
put anything you care about here.

Anything that copies a directory works, because the library is ordinary files in ordinary folders —
nothing has to understand Uncloud to back it up. On macOS, include the host folder in Time Machine.
Otherwise [restic](https://restic.net) or [rclone](https://rclone.org) to a second drive or an
offsite target does the job:

```sh
restic -r /Volumes/Backup/uncloud backup ~/Uncloud
```

Prefer something that keeps **versions** rather than a live mirror. A mirror propagates a deletion
as faithfully as it propagates a new file, so it protects you against a failed drive and not at all
against the far more common way people lose things, which is deleting them and noticing later.

`.homebase/index.db` is a live SQLite database and a rebuildable cache, not a backup — it is fine
if it comes along, and fine if it doesn't. The control database that holds accounts and connector
tokens lives in the preference directory, so back that up separately if you want the accounts
themselves to survive, not just the files.

### Uncloud's own backups, in progress

Uncloud Backup ([the design](backup.md)) is being built. Its engine runs now, though nothing in
Uncloud sets it up yet and there's nothing for it in Settings. Until the backup service hands
out where backups go, a developer can point it at a restic repository in configuration, a folder
or S3-compatible storage:

```sh
Homebase__Backup__Repository=/Volumes/Backup/uncloud-restic \
Homebase__Backup__Password='a long passphrase' \
./scripts/run.sh
```

For S3-compatible storage, the repository is `s3:https://<endpoint>/<bucket>/<prefix>`, with
`Homebase__Backup__AccessKeyId`, `Homebase__Backup__SecretAccessKey` and, if the store wants one,
`Homebase__Backup__Region`. It then backs up every night at 2 (`Homebase__Backup__Hour` changes
that; `Homebase__Backup__Nightly=false` stops it), and soon after starting if a night was missed.
An administrator sees how the last one went at `GET /api/host/backup` and starts one with
`POST /api/host/backup`.

Each backup takes everybody's folders under `users/`, without `.homebase/index.db`, uploads still
arriving, the JPEGs made to show HEIC photos (`.homebase/previews`), or a zip unpacked from inside an
export (`.homebase/exports`), plus a copy of the control database made by SQLite and `host.key`, staged under the
preference directory's `backup/host`, with the password vault's database (copied by SQLite too), its
key and its attachments in `backup/host/vault` for a host that has one. A rebuild puts `vault/` back
with the accounts, and sets aside the one that was there. Older backups are thinned to seven daily, four weekly and
twelve monthly, and space is given back weekly. Every restic command has a time limit, and a
storage that answers 403 is reported as refusing, without guessing whether it's full.

The web interface is reachable from outside the house only through a tunnel, described above.
Syncing with your own computers works from anywhere either way.

## Development

For live interface updates, use two terminals:

```sh
./scripts/dotnet.sh run --project src/Homebase.Server
# In another terminal:
npm --prefix src/homebase-web ci
npm --prefix src/homebase-web run dev
```

Open **http://127.0.0.1:5173**. Vite proxies `/api` to the backend; neither server listens on the network.

Mail, Chat, Calendar, Notes, To-dos, the page viewer, and the pages for chat guests and bookers are files of their own,
loaded when they're opened (`later` and `<Later>`, in `Later.tsx`). They're named for their build, and an update takes the
last build's away, so a tab open since before it can't have one it hasn't opened yet. It then looks at which build the host
has, and, if that's another, starts again as it, where somebody was going. It does that once for each build, and only if
nothing goes with the page: notes and to-dos are saved first, and requests on their way are waited for, until the whole
answer has come. If there's an upload, a message or a comment half typed, mail still being sent or a recovery kit nobody has said they've kept, it says so and leaves
it to them. Anything that's kept in the page alone has to say that it is, with `keepHere` (`unsaved.ts`) or, where closing
the tab should ask too, with `beforeunload`.

### Architecture

```text
src/Homebase.Core/       Filesystem boundaries, SQLite cache, the import engine
  Accounts/             Accounts, sessions, sealed connector tokens, per-user workspaces
  Providers/            Import sources (Dropbox, folders on the host), import jobs and log
  Pages/, Notes/        Web pages read, saved and changed a line at a time; notes and to-dos among them
  Apps/, Files/         What connected apps may do, and the words in files for those that may search them
  Sync/                 Syncthing client, per-account ownership, pairing, Bonjour
  Importing/            Contract for future importer adapters
src/Homebase.Server/     ASP.NET Core API, host binding, tunnel and Syncthing supervision, macOS picker
src/homebase-web/        React + TypeScript + Vite
tools/uncloud-tunnel/    The bundled tunnel: a Tailscale node built from tsnet (Go), and Uncloud's relay (relay/, cmd/uncloud-relay/)
tools/uncloud-reader/    Reads PDFs, scans and photos on a Mac host (Swift)
tests/Homebase.Tests/    Integration tests against real temporary files and SQLite
src/homebase-web/src/*.test.tsx   Front-end tests: the app rendered in jsdom, host answers stood in
landing/, api/           The uncloud.life landing page, and the Dropbox sign-in and new-mail relays it hosts
```

[`docs/multi-user.md`](multi-user.md) is the design for accounts and isolation.

The filesystem is the source of truth. Browsing scans one directory and atomically replaces that directory’s cached entries. There is no recursive scan, file watcher, content index, or global search yet. Metadata for unvisited or removed nested folders may be stale until visited; the UI always reads disk. Filtering covers the current folder only. Keep v0 to reasonably sized individual directories; pagination is a later step.

Accounts, sessions, host settings and sealed provider tokens live in `homebase.db` in the preference directory ([where](#where-the-host-keeps-things)), beside a 32-byte `host.key`, outside the storage root and so outside the boundary they define. Each account's file metadata lives in its own `.homebase`. Stop Uncloud and remove a `.homebase` to reset that rebuildable cache; browse the folder again to recreate it. This cache is not a backup.

`Homebase__Syncthing__*` configures the Syncthing process described under [Your own computers](#your-own-computers). `Homebase__ConfigDirectory` overrides the preference directory for isolated testing. `Homebase__Port` overrides port 5210 (also update Vite's proxy for development). Run a single Uncloud process per preference directory. Uncloud is not a sandbox: one process runs as one operating-system user and can read every account's folder, so isolation is enforced in Uncloud, not by the kernel, and anyone with a shell on the host can read everything.

### Future importers

`IImportSource` is what the import engine sees: metadata, a listing, and a stream. A Dropbox account,
a folder on this computer and Evernote's export files all implement it, so nothing in the engine,
the panel, or the log knows which is which. A new service is that interface plus whatever it takes to authenticate, and it
chooses the folder at the top of My files its imports land in. An implementation is responsible for refusing
any path that reaches outside the place it stands for. `IHomebaseImporter` remains an unimplemented
contract for adapters that want to write into the library directly; Evernote didn't need it, since a
note and its attachments are just files a source can list.

### The Uncloud app

One Mac app, `Uncloud.app`, for both ends. It lives in the menu bar and, on first launch, asks what
this Mac is:

- **The host.** The app carries the Uncloud server, its Syncthing and its tunnel, and restic for
  the backups that are on their way. It asks where everyone's files go and sets the server up to
  run in an account of its own, from startup (see
  [Keeping the host private](#keeping-the-host-private)), then opens the browser for the first
  account. After that it serves the Mac's folders to the server, and its menu opens Uncloud,
  **Access From Anywhere…** (Settings), **Use Another Folder…**, **Update Uncloud…** when the app has
  been updated since Uncloud's own copy, and **Turn Off Uncloud on This Mac…**. Quitting the menu leaves Uncloud
  running. A host set up before this runs the server as the app's child process, as it did,
  and is asked once — then offered in the menu — to **Keep Everyone's Files Private**, which moves
  everything across. So does a build run from source, which doesn't carry the script.
- **Somebody's computer.** The app runs its own Syncthing (API on `127.0.0.1:8391`, state in
  `~/Library/Application Support/Uncloud`) and pairs it. It looks for the host over Bonjour
  (macOS asks once whether Uncloud may look around the local network), asks to be added, and
  shows the QR code until somebody approves it; away from home it asks for the address first, and a
  code from **Computers** still works. Either way it pairs with `syncEverything`, which adds
  every folder the account already syncs to this computer, or syncs the whole account folder if
  nothing syncs yet, and returns the folder ids, so the app sets them up under `~/Uncloud` directly
  and nothing waits to be accepted.
  The host is the only device this Syncthing knows, and folders it shares later are accepted into
  `~/Uncloud` automatically; nothing from any other device ever is. **Disconnect** stops syncing
  and leaves `~/Uncloud` as it is. Once this computer has forgotten the host, the app asks the host
  to let it go from the account it was added to (see [Your own computers](#your-own-computers)),
  giving up after ten seconds. If that doesn't work, the app says which account to sign in as and
  remove it from.

The link **open in the Uncloud app** is `uncloud://pair?address=…&code=…`, with the address being
the one the page was opened at: if a browser on that computer can reach Uncloud there, so can the
app. Opened on the host itself at `127.0.0.1`, the page says that address won't work elsewhere.

Build it with:

```sh
./scripts/package-macos-app.sh            # Apple Silicon
./scripts/package-macos-app.sh osx-x64    # Intel
```

On a Mac this produces `artifacts/Uncloud-osx-arm64.dmg`: the app beside a shortcut to
Applications, compressed with LZMA (`ULMO`): 99 MB for Apple silicon and 109 MB for Intel, of which
Vaultwarden and its web vault are about 27 and 30 MB. The
script mounts it and checks the app's signature as it is inside, since the managed `.dll` files
carry theirs in extended attributes that a careless copy drops. Signed ad hoc, as it is by default, it runs on
the Mac that built it and has to be allowed in System Settings on any other. For distribution, set
`UNCLOUD_SIGN_IDENTITY` to a "Developer ID Application" identity, and either `UNCLOUD_NOTARY_PROFILE` to a
`notarytool` keychain profile or `UNCLOUD_NOTARY_KEY`, `UNCLOUD_NOTARY_KEY_ID` and `UNCLOUD_NOTARY_ISSUER` to
an App Store Connect API key, to notarize and staple the disk image too. Notarized, the script also asks
Gatekeeper (`spctl`) whether it would open the app, and fails if not. CI builds the app for Apple silicon and
Intel on every run that changes something in it ([Check](#check)) and keeps both as the run's **Artifacts**; see [Signing the app](#signing-the-app) for
which of those are signed. Every such push to `main` that passes also
updates the `mac-latest` release with them (never deleting it, and without being cancelled part way), so
`https://github.com/ethanteng/homebase/releases/download/mac-latest/Uncloud-osx-arm64.dmg` (and
`…-osx-x64.dmg`) always serve the latest build; the README links there. A push that changed only the website runs no CI,
so publishes nothing (see [Check](#check)). Sometimes GitHub can't find a
macOS machine for a job and cancels it after twenty minutes or so without running it ("The job was not
acquired by Runner of type hosted even after multiple attempts"), and then nothing publishes.
`.github/workflows/rerun-unplaced.yml` re-runs such jobs, at most twice, with
`scripts/rerun-unplaced-jobs.sh`. It only does so when every job that failed is one GitHub never started,
and while no newer push to main has a CI run of its own (one that changed only the website has none). Those
re-runs can use paid Macs instead ([When GitHub has no Macs](#when-github-has-no-macs)). Publishing never moves `mac-latest` back to an older
commit than the one it's on. Beside them is
`version.json` (`{"version": "1.N", "build": "<sha>"}`, written by the packaging script), uploaded
after the disk images so it never names a version that isn't there yet. The app fetches it at most
every six hours, or a quarter of an hour after a failed try (`UpdateCheck`), and when the version is
higher than its own it says so once in a window with a **Download** button for this Mac's disk image,
and in the menu from then on, with a dot on the menu bar icon. Versions that come out before one is installed only change which one the menu,
and that window if it's still open, offers; the next window is for the first version after an update. Which
version it last offered is kept in `desktop.json`. A build that
wasn't packaged has no version, and never checks. The zips the app was first
published as are removed from the release. Before the disk image is kept,
`scripts/smoke-macos-app.sh` opens the built app on the runner, once as a Mac nobody has set up and
once as the host, and fails the build if it doesn't stay open, logs an error, or its server doesn't
answer. Then `scripts/smoke-macos-host.sh` sets the runner up as a host for real, with CI's
passwordless `sudo` standing in for the password prompt. It starts from a host that ran as the
signed-in user with its files in their home folder and moves it across. It brings files in from the
user's Documents through the app, opens a disk image to Uncloud as a drive (and refuses an exFAT
one), and turns the service off and on again. All along it checks that the signed-in user can't list
or find any of it.

The app and the server it carries sit side by side in `Contents/MacOS` and share one copy of .NET
(around 190 MB unpacked instead of 275 with a copy each). The desktop project
references the ASP.NET Core framework for that reason alone, so both publish identical framework
files; the packaging script stops if any file the two share differs. Trimming would shrink each
further, but trimmed copies differ, so they couldn't share. The app logs to
`~/Library/Application Support/Uncloud/uncloud.log`, including anything that stops it.

### The Linux command

`src/Uncloud.Cli` is the Mac app's computer half as a command, over the same `Uncloud.Desktop.Core`: it pairs, keeps
`~/Uncloud` in step and follows what the host offers, with the Syncthing it carries. It isn't a host.

- `uncloud run` is the service. It holds `app.lock` in `~/.local/share/Uncloud`, runs Syncthing, and every five
  seconds does what the Mac app's menu does. `connect` and `disconnect` hold the same lock, with the service
  stopped. `status`, `sync`, `unsync`, `pause` and `resume` ask the running Syncthing over loopback, with the key in its
  `config.xml`.
- `uncloud sync FOLDER` adds a folder to that Syncthing where it is, links followed, and shares it with the host, which
  lists it under **Shared from a computer** until somebody clicks **Start syncing**. Its ID starts with `from-` and the
  start of this computer's device ID. By that the computer knows not to drop it for not being shared back yet, and
  not to take it again when the host offers it back after `uncloud unsync`. A folder can't be one that's in
  `~/Uncloud`, has Uncloud's own files in it, or is in or around another that syncs. `connect --folder` pairs without
  `syncEverything` and does the same.
- `scripts/linux/install.sh`, which `https://www.uncloud.life/linux.sh` leads to (`vercel.json`), puts it in
  `~/.local/lib/uncloud`, with a link in `~/.local/bin` and a systemd service of the person's own. It needs no `sudo`.
  It checks the archive's SHA-256 and that the program runs there before replacing anything, and puts the old
  version back if the new one doesn't stay up. `--uninstall` takes it away. Either puts everything back if it fails part way,
  and neither follows a link on the way to those folders. `connect` turns on lingering, so the service
  starts with the computer, or says which command does where that takes an administrator.
- Without systemd, `uncloud run` syncs until it's stopped, for whatever starts things there.
- Updates are only told of, in `uncloud status` and the log. Running the installer again is what updates it.
- `scripts/package-linux.sh linux-x64` (or `linux-arm64`) builds it, on Linux or a Mac. It's built against glibc, so
  not for Alpine. `scripts/smoke-linux.sh` then installs that build in a container and syncs it with a host in another,
  through pausing, updating, restarting and disconnecting. It needs Docker.
- CI does both for each processor when a change reaches the command, on Linux machines, and on `main` publishes the
  `linux-latest` release by the same rules as `mac-latest`. Its `version.json` also has each archive's SHA-256.

### Signing the app

CI signs the app with the project's Developer ID and has Apple notarize it on every push to
`main` that changes the app, and on any run started by hand from the **Actions** tab, which is how to try a change to
signing on a branch before it reaches `main`. Pull request builds stay signed ad hoc: they never
publish, and notarizing each push would only slow them down. A run that should sign and can't find
the secrets fails, rather than publishing an app macOS stops.

It needs five repository secrets, under **Settings → Secrets and variables → Actions**:

| Secret | What it is |
| --- | --- |
| `MACOS_CERTIFICATE_P12` | The Developer ID Application certificate and its private key, exported from Keychain Access as a `.p12`, base64-encoded: `base64 -i DeveloperID.p12 \| pbcopy`. |
| `MACOS_CERTIFICATE_PASSWORD` | The password the `.p12` was exported with. |
| `APPLE_NOTARY_KEY` | The whole text of the App Store Connect API key's `AuthKey_….p8` file. |
| `APPLE_NOTARY_KEY_ID` | That key's ID. |
| `APPLE_NOTARY_ISSUER_ID` | The issuer ID shown above the list of team keys. |

To make them, as the Apple Developer account holder:

1. **The certificate.** On a Mac, open Keychain Access and choose **Keychain Access → Certificate
   Assistant → Request a Certificate From a Certificate Authority**. Enter your e-mail, choose
   **Saved to disk**, and save the `.certSigningRequest`. At
   [developer.apple.com → Certificates](https://developer.apple.com/account/resources/certificates/list),
   click **+**, choose **Developer ID Application** and the **G2 Sub-CA**, and upload the request.
   Download the certificate and double-click it to add it to Keychain Access. (Xcode's **Settings →
   Accounts → Manage Certificates → + → Developer ID Application** does the same in one step.)
2. **The `.p12`.** In Keychain Access, under **My Certificates**, right-click **Developer ID
   Application: …** (it has a key under it) and choose **Export**. Save it as a `.p12` with a
   strong password. Keep a copy somewhere safe: Apple can't give the private key back, and anybody
   with it can sign apps as you.
3. **The API key.** In [App Store Connect](https://appstoreconnect.apple.com/access/integrations/api),
   open **Users and Access → Integrations → App Store Connect API** (click **Request Access** the
   first time), then **Team Keys → +**. Name it for notarizing and give it the **Developer** role.
   Download the `.p8` (Apple lets you download it once) and note its key ID and the issuer ID.

Notarizing fails until the account holder has accepted any new agreement waiting at
developer.apple.com, which Apple adds from time to time.

### GIPHY's keys

Chat's GIFs ([chat.md](chat.md#gifs)) are searched with Uncloud's own GIPHY keys, which CI builds
into the host the Mac app carries (`Homebase.Server.csproj` reads them from the environment, as
assembly metadata), so they're never in the code. Two repository secrets, beside the signing ones:

| Secret | What it is |
| --- | --- |
| `GIPHY_WEB_KEY` | The key for the web app, from an app of the **API** kind at [developers.giphy.com](https://developers.giphy.com/dashboard/). |
| `GIPHY_IOS_KEY` | The key for the iPhone app, from another app there, since GIPHY asks for one for each platform. |

Each starts as a beta key, limited to 100 searches an hour for every host using it, which is
enough to build and try GIFs with. Before GIFs ship, each has to be upgraded to a production key
from the same dashboard, which GIPHY charges for. A build without them offers no GIFs.
`Homebase:Chat:Giphy:WebKey` and `Homebase:Chat:Giphy:IosKey` set them for one host instead, such
as to try a beta key while developing.

### Calls

The relay calls go through ([calls.md](calls.md#the-relay)), `api/calls.js`, reads four values from the Vercel project's
settings: `LIVEKIT_URL`, `LIVEKIT_API_KEY` and `LIVEKIT_API_SECRET`, from a LiveKit project, and `CALLS_KEY`, a long
random value of its own, such as from `openssl rand -hex 32`. In the LiveKit project's settings, **Automatically create
rooms on participant join** has to be off, or a household can get past two calls at once. Changing `CALLS_KEY` parts calls that are on from their
hosts, and nothing else. Without them the relay answers that calls aren't set up.

### Uncloud's Google apps

Calendars at Google ([calendar.md](calendar.md#signing-in-through-google)) are signed in to through
Uncloud's own apps with Google, of two kinds, desktop and iOS. Their IDs are built into the host the
same way as GIPHY's keys, from three repository secrets:

| Secret | What it is |
| --- | --- |
| `GOOGLE_DESKTOP_ID` | The client ID of the **Desktop app** client, under **Clients** in the project's [Google Auth Platform](https://console.cloud.google.com/auth/clients). |
| `GOOGLE_DESKTOP_SECRET` | That client's secret. Google asks for it and says it isn't one, since it's in every copy of the app. |
| `GOOGLE_IOS_ID` | The client ID of the **iOS** client, made with the iPhone app's bundle ID. It has no secret. |

The project needs the **Google Calendar API** enabled, the scopes `calendar.readonly` and
`calendar.events` under **Data access**, and its **Audience** published rather than left in
*Testing*, whose sign-ins stop after 7 days. A refresh token works only with the client it was given
to, so changing a client's ID makes everybody signed in through it connect again.

A build without them connects everything but Google, which is still read by a calendar's secret iCal
address. `Homebase:Calendar:Google:DesktopId`, `Homebase:Calendar:Google:DesktopSecret` and
`Homebase:Calendar:Google:IosId` set them for one host instead, such as to try a client of your own
while developing.

### Desktop packaging

To build only the server as a self-contained macOS executable, without the app:

```sh
./scripts/publish-macos.sh            # Apple Silicon
./scripts/publish-macos.sh osx-x64    # Intel
./artifacts/osx-arm64/Homebase.Server
```

Open http://127.0.0.1:5210. The bundled tunnel is built beside it, so turning on remote access in **Settings** needs nothing else. For the menu-bar app, see [The Uncloud app](#the-uncloud-app). No billing, AI, or photo management is included, and there are no per-account storage quotas: everyone draws on the same drive, or the same share of it, so one account can fill it for everyone.

### Check

```sh
./scripts/check.sh
```

Builds/type-checks the frontend, runs its tests, and runs backend integration tests for accounts (first-run setup, sign-in refusals that say nothing about who exists, throttled guessing, password changes that sign out everywhere else, disabling and deleting accounts, and keeping the last administrator), isolation (separate folders, every path by which one account might name another's files, administrator-only endpoints, nothing readable without signing in, per-account provider connections and import queues, sealed tokens refused under another account, and shared free space with private usage), the storage allotment (a share that stays the same size as Uncloud fills it, a set amount the drive can't give changing nothing, one below what Uncloud holds leaving no room and deleting nothing, writes between walks coming out of the room at once, a stale walk retaken in the background, only an administrator setting it, every account held to it, and Syncthing told how much of the drive to leave free — on new folders, at startup and when the allotment changes, back to its own 1% without one, and not again for a few megabytes' drift), the upgrade path from a single-user library, host binding rules, remote access over a tunnel (the announced address becoming the one this host answers to and where Dropbox returns the browser, a configured public URL not being overruled, an address only administrators are shown, refusing to let the first account be claimed over the internet, counting a stranger's guessing against the stranger rather than the whole household, refusing to take a client's word for its own address through a proxy that isn't a tunnel, following a tunnel that reconnects under a new name without opening the door to one it never carried, and refusing to start when the tunnel program isn't there), persistence, indexing, file integrity/downloads, sharing by link (a view-only link showing a folder to anyone with nothing to download, pictures and text shown under a policy that runs nothing and a page refused, nothing beside or above what's shared reachable by any path, files and folders as zips that leave hidden entries and links out, only the owner seeing, changing or turning off a link, the same things shared twice being one link, a link following a move or rename and letting go of what's deleted, and links stopping while their owner is turned off and going with them), link levels and comments (a Viewer link refused every download, comment and save through the API, a Commenter link reading and leaving comments and changing and downloading nothing, an Editor link saving the pages its owner could, only over the version it opened and only what the editor makes, and downloading, a copy beside a page shared on its own staying out of the link, comments shared by every link to a file and read by its owner, deleted only by the browser that wrote them or the owner, following a rename or move and going with a delete, new ones counted for the owner until seen, changes without the request header refused, and links from before levels becoming view-only), notes and to-dos (the list following files changed, moved and deleted from outside, the index made again when it's thrown away, a first look at many notes answering before they're all read, notebooks told from folders of pictures, a note named for its title with its pictures and links following and everything put back if that fails partway, names somebody chose left alone, moving and deleting a note taking what's its own and no other note, what was attached to an Evernote note staying with it however often it's moved while a folder with a note in it is never taken for that, one version a sitting kept in the bin, a save whose answer was lost taken and a late one refused, a version from anywhere else never written over, a tick changing one line to the byte, a tick and a note half typed elsewhere both kept and never done to another line that took its place, one that repeats coming back once on its next day however it's ticked and however often that's sent, the order somebody puts a day's in kept across the pages they're in, a favorite and an archived list said in the page and no change to it, a page that can't be opened for a moment keeping what was known of it, only real pictures added and nothing left behind by one that isn't, and nobody reaching anybody else's), sharing those with other people here (what's shared among the person's own a page at a time with none left out or twice, each able to do what they were given and no more, nothing saying where it is in its owner's files, a notebook shared with what's in it and nothing beside it, a list ticked by either and only looked at by whoever can't, favorites, lists put away and their order each person's own, a share following a move or rename and ending with a delete, and nothing shared by or with somebody turned off or gone), a notebook renamed with everything in it and with the page from Notion it belongs to, folder sizes (counting only what browsing or an import would see, however deep, measured from one recursive Dropbox listing, and remembered for a while), favorites (each person's own, listed from every folder, following a move or rename of them or of a folder they're in, never passing to something else given a deleted one's name, left out while there's nothing where they were, and a drive that isn't connected said to be rather than shown as having none), copying, moving, renaming and deleting (never overwriting, keeping both under a new name, a rename refused rather than given a name already in use, names that would hide or break a file refused, copies built out of sight and left without hidden entries or links, a folder refused as its own destination, the same path refusals as browsing, synced folders and the folders holding them left alone, and the folder an import is writing into left alone until it finishes), the bin (deleting into it, putting back where things were with missing folders made again and nothing overwritten, deleting for good one at a time or all at once, letting go after 30 days, and ids that are only ever matched), host folder switching, unavailable folders, symlinks, traversal, request boundaries, imports (single files, whole folders, skipping what's already here, forgetting only what was deleted or moved after it came in — never while an import is running — so it comes in again as the place has it now, refusing to overwrite anything it didn't write, carrying on past a file that fails or times out while still stopping when cancelled, retrying a listing Dropbox rate-limits, refusing a folder that wouldn't fit on the drive, and running an import as a job that reports its progress, refuses a second one and stops when asked), places on the host's computer (bringing a folder home, the refusals that keep a place from reaching the host's folder or the preference directory — including after the host's folder moves — only an administrator adding one, paths that try to walk out of one, links left unfollowed, and two places kept from sharing a folder in the library), in-app Dropbox setup (setting the host's app key and an account's own, an account's key winning over the host's and falling back to it when cleared, the environment variable behind both, signing out only the connections a changed key would have broken, the redirect address to register, and a sign-in returning to the address it started from), Uncloud's own Dropbox app (connecting with nothing set up, a key somebody here chose winning over it, the exchange presenting the app and address the sign-in began with rather than whatever is in force when it returns, the three ways the one-click hop cannot arrive — another computer, a proxy Uncloud cannot see past, a host on its own https — each falling back to a sign-in Dropbox shows a code for, and that code being good once, refused when nothing is waiting for it, and retypeable when mistyped), and syncing with your own computers (device-ID checks, one account per computer, each account seeing and using only its own computers, folders and offers, folders confined to the account's space and never nested, Uncloud's index ignored before Syncthing first scans, offered names held to the same rules, pausing a disabled account's computers and removing a deleted one's, adopting folders from the administrator-only version, following a moved host folder, pairing codes that are single-use, expiring, throttled and bound to the account that asked, pairing requests that only a signed-in person can approve, only the asking computer can collect, and that run out, replace each other and are bounded per address and per host, and a computer letting itself go only with its own Syncthing key, of each kind Syncthing makes, its device ID worked out as Syncthing does, each challenge good for one try, and a wrong key, a spent challenge and a computer the host doesn't have refused alike), pages (where a page came from deciding only whether it can be changed, notes and pages brought in before pages could be edited opening and saving as they are, a save replacing the page in place with the version before in the bin once per ten minutes, a page changed since it was opened left as it is and what was typed saved as a copy, only what the editor makes ever saved and nothing in it able to run, links reaching only what's beside a page, pages too long or not in UTF-8 only downloaded, an edited page left alone by a newer export, a page reaching the app only as text and never as a page, and a shared page showing its own pictures and nothing else the link doesn't share), and finding a host on the network over Bonjour. Tests use disposable fixtures and isolated settings, never your real library or accounts.

The front-end tests also cover reading pages from Evernote and Notion into the editor — nothing that could run, no styles, classes or addresses it shouldn't have, and Notion's way of writing a page made plain — and the page in the viewer: following links between pages, saving over the version opened, keeping what was typed when the page changed elsewhere, asking before closing or stepping away from changes, and a shared page looked at unless its link lets people edit. They cover comments too: finding the words a comment is about again after the page around them changes, asking somebody with a link for their name once, the owner seeing comments only once somebody can comment, and Shared links listing what's new and opening the file it's about.

The front-end tests cover the return path: what the app does when a browser comes back from Dropbox carrying how the sign-in went. Every bug found there has been in React's lifecycle rather than in a function worth calling directly — an effect that did not run again when the element it wanted appeared, a browser call whose answer was discarded, a value that outlived the dialog it belonged to — so they render the app and arrive at it the way a browser does, standing in for what the host answers and nothing else.

GitHub Actions runs this same script on every pull request and push to `main`, on both macOS and Linux. A change to nothing but the website (`landing/`, `vercel.json` and `src/homebase-web/vite.landing.config.ts`) runs `.github/workflows/website.yml` instead: the site's tests and the build Vercel runs, on Linux, in a minute or two. None of those files is in the app: CI would only build and test the same app again and, on `main`, notarize and publish it under a higher version number that tells every Mac there's an update. A change to those and anything else runs both.

CI always runs the script, but builds only the apps a change reaches, which `scripts/changed-apps.mjs` works out. Everything counts towards the Mac app except what's known not to be in it, such as `docs/`, `tests/`, `services/` and `src/Uncloud.iOS/`. The Linux command is `src/Uncloud.Cli/`, `src/Uncloud.Desktop.Core/`, its own scripts, and `src/Homebase.Core/` without the folders of the host's features. The iPhone app is `src/Uncloud.iOS/` and the note editor it carries: the files that editor imports from the web app, and the rules in `styles.css` that can apply to it. A change to `ci.yml` builds them all. A pull request is compared with what it merges into. A push to `main` is compared with the commit each app was last shipped from (`version.json` in `mac-latest` and `linux-latest`, and the last run whose TestFlight job succeeded), so what a failed or cancelled run left behind goes out with the next push. To build and sign them all whatever changed, run **CI** by hand from the **Actions** tab; that sends the iPhone app to TestFlight but doesn't publish the Mac app or the Linux command.

The tests cover filesystem, indexing, and request-boundary behavior; the native macOS folder chooser isn't automatable and still needs a manual pass, as does completing a real Dropbox sign-in.

### When GitHub has no Macs

GitHub's Macs are free for a public repository, but sometimes it has none to give. With the `MAC_FALLBACK` repository variable set, a re-run on `main` sends its Mac jobs to [Namespace](https://namespace.so) instead, which charges by the minute. On `main` the first attempt asks GitHub, and only the jobs being re-run use the paid Macs. Any re-run on `main` counts, including one started by hand after a job failed. Pull requests use GitHub unless they have the `namespace` label and the variable is set.

To set it up:

1. Under **Settings → Actions → General**, select **Require approval for all external contributors** and save before installing the Namespace app. Review fork workflow changes before approving a run, since a pull request from a fork can change the workflow to ask for a Namespace Mac itself.
2. Make a Namespace account and install its GitHub app on this repository only.
3. Under **Settings → Secrets and variables → Actions → Variables**, set `MAC_FALLBACK` to a [Namespace machine label](https://namespace.so/docs/reference/github-actions/runner-configuration), such as `nscloud-macos-tahoe-arm64-6x14`: the same macOS as `macos-latest`, with six cores.
4. Try it: put the `namespace` label on a pull request that builds both apps, then close and reopen it. Its Mac jobs run at Namespace, without any signing keys. Take the label off afterwards.

Namespace's Macs come with several versions of Xcode and start with an older one than GitHub's, so each Mac job there picks the newest release of the same major version.

To turn off the fallback and labelled pull request runs at Namespace, delete the variable. To stop all paid runner use, also remove the Namespace GitHub app's access to this repository, since workflows can ask for its runners directly. Cancel any Namespace jobs already queued or running by hand. Re-runs on `main` sign and notarize the Mac app and send the iPhone app to TestFlight, so the keys for those are used on Namespace's machines.

### Keeping up with upgrades

Nobody has to remember to look. Two things watch what Uncloud is built on:

- **Dependabot** (`.github/dependabot.yml`), for what GitHub can read: the npm packages in `src/homebase-web` and `services/backup`, the NuGet packages of the projects in `Homebase.slnx`, the tunnel's Go modules, and the Actions the workflows use. On Mondays it opens one pull request for each of those with its minor and patch releases together, and one for each new major version, once a release is a week old. Security updates come as soon as an advisory is published.
- **Upgrades** (`.github/workflows/upgrades.yml`), on Mondays or by hand from **Actions**. It runs `scripts/upgrades.mjs`, which reads the versions pinned in scripts, which Dependabot can't see, each from the file that holds it: Vaultwarden and its web vault (`scripts/build-vaultwarden.sh`), Syncthing (`scripts/fetch-syncthing.sh`), restic (`scripts/fetch-restic.sh`) and the Go release the tunnel is built with (`tools/uncloud-tunnel/go.mod`). It compares each with the newest stable release; for the web vault, that's the one the newest Vaultwarden carries. Then it checks what ships for known vulnerabilities: govulncheck on the tunnel, run with that Go release; `npm audit --omit=dev` on the web app and the backup service; and `dotnet list package --vulnerable --include-transitive` on the C# projects.

Upgrades keeps one issue, **Upgrades waiting**. It lists what's behind, how long that release has been out, which releases since the pin mention security, and what each check found, each with a link. The issue is opened when there's something to do, gets a comment when something new comes up, and is closed when nothing is left. A pin, a release or a check that can't be read is listed in the issue and fails the run, which GitHub emails about, so silence never passes for up to date. None of it runs on pull requests, so a new advisory doesn't stop unrelated work. NuGet's own warnings about vulnerable packages stay warnings for the same reason, though `TreatWarningsAsErrors` is on (`Directory.Build.props`). The same report, without the issue, from here (it needs Go, npm and the .NET SDK; a `GITHUB_TOKEN` lets it ask GitHub more often):

```sh
node scripts/upgrades.mjs
```

**How soon.** Security fixes within days: an advisory that affects what ships, or a release whose notes mention security. Read those notes, since not every mention is a fix that matters here. Everything else goes in a monthly round, early in the month: merge Dependabot's pull requests together and move the pins the issue lists. Do them together because every merge to `main` that reaches the app publishes it, and every Mac is then told there's an update. Read the notes of a major version, or of a pin that moves a long way, from end to end. Vaultwarden 1.38.0 dropped a build option, changed 13 tables' migrations and changed how new accounts are encrypted, and Uncloud's tests, which stand in for Vaultwarden, passed regardless.

**Dependabot's pull requests** pass CI on their own, except one that changes the tunnel's `go.mod`. That one fails until its notices are rewritten:

```sh
gh pr checkout <number>
./scripts/go-notices.sh tunnel
git commit -am "Tunnel: notices for the new modules"
git push
```

Dependabot stops rebasing a pull request once somebody else has pushed to it. None of its pull requests touch `THIRD_PARTY_INVENTORY.json`, `THIRD_PARTY_NUGET_INVENTORY.json` or `THIRD_PARTY_LICENSES.txt`, which are kept by hand and which CI doesn't check. Bring them up to date with what the round merged, licences included, since a package can change its licence between versions.

**Moving a pin in a script:**

1. Read every release's notes from the pinned version to the new one, for migrations, removed options and changed defaults.
2. Take the new checksums from the release's own list, after checking that list's signature against the key the script names: Syncthing's `sha256sum.txt.asc`, and restic's `SHA256SUMS.asc` (restic's `LICENSE` from the same tag is pinned too). For Vaultwarden, pin the tag's commit and the web vault that tag's `docker/DockerSettings.yaml` names, with the web vault archive's SHA-256 taken after checking its `.asc`. The vault's own steps are in [`vault.md`](vault.md#updates). Go's release is the `go` line in `tools/uncloud-tunnel/go.mod`, and Go checks its own download.
3. Rewrite the notices. That's `scripts/go-notices.sh syncthing`, `restic` or `tunnel`, and `tunnel` again after a new Go, whose licence and version its notices carry. For Vaultwarden it's `scripts/cargo-notices.sh vaultwarden`. CI fails until they match.
4. Try it on real data before it ships, since CI's tests stand in for most of these. For Vaultwarden, use a copy of a real `vault/`: it migrates its database forwards and never back. For Syncthing, a real pair of computers. For restic, a backup and a restore of a real repository. For the tunnel, remote access from outside the house.

## Landing page

The standalone **Uncloud** messaging page for **uncloud.life** is in [`landing/`](../landing/README.md). Preview it with `npm --prefix src/homebase-web run dev:landing` at **http://127.0.0.1:5174**. Build it with `npm --prefix src/homebase-web run build:landing`; the static output goes to `artifacts/landing/` and contains no file-browser API. The application and its storage paths still use the internal name Homebase.

