# Uncloud

[![CI](https://github.com/ethanteng/homebase/actions/workflows/ci.yml/badge.svg)](https://github.com/ethanteng/homebase/actions/workflows/ci.yml)

**Turn a computer you already own into your household's private cloud.**

Uncloud keeps your family's files on a computer at home instead of on somebody else's servers.
Everyone gets their own private space, signs in from any browser, and can keep a folder on their
laptop in sync with it. There's no monthly storage bill, and nobody else holds your files.

**[Download Uncloud for Mac](https://github.com/ethanteng/homebase/releases/download/mac-latest/Uncloud-osx-arm64.dmg)** (Apple silicon) ·
[Intel Macs](https://github.com/ethanteng/homebase/releases/download/mac-latest/Uncloud-osx-x64.dmg) · [How to open it](#get-the-app)

> Uncloud is early. It works, but read [What isn't ready yet](#what-isnt-ready-yet) before you move
> anything important onto it.

**The [help guide at uncloud.life/help](https://www.uncloud.life/help)** has all of this with
screenshots, for the people who use Uncloud. Its source is [`landing/help-topics/`](landing/help-topics/):
when something here changes, change it there too.

- [How it works](#how-it-works)
- [Get the app](#get-the-app)
- [Set up Uncloud](#set-up-uncloud) — for the person who looks after it
- [Use Uncloud](#use-uncloud) — for everyone in the household
- [Keeping your files safe](#keeping-your-files-safe)
- [Questions and problems](#questions-and-problems)

## How it works

One computer at home is the **host**: a Mac or a Linux machine you already have, like an old
laptop or a desktop that's always on. Everyone's files live on its drive, or on an external drive
plugged into it.

- **Everyone has their own space.** Each person has their own username and password, and sees only
  their own files. Nobody else in the household can open them.
- **Bring your files home.** Click **Add files** and send files and folders from the computer or
  phone you're using, or copy them out of Dropbox, or out of a folder or drive on the host (such as
  the folder your Google Drive, OneDrive or iCloud app keeps), or from a download of your iCloud or
  Google account, into your space. What you add is yours alone; sharing is something you choose
  to do.
- **Keep your laptop in step.** Choose a folder on your laptop and it stays in sync with Uncloud.
  Add, change or delete a file on one and the same happens on the other, even when you're away
  from home.
- **Reach it from anywhere.** Turn on remote access and everyone can sign in from their phone or
  any browser, at home or out, with a secure `https://` address.

### What you can do today

- Start from **Home**, with the widgets you choose: the date, today's to-dos and events, new mail and more.
  See [Home](#home).
- Browse your folders, see how big each one is, look at file details, and download files, from any
  browser. Photos, videos, music, PDFs and text files open right on the page, without downloading
  them first.
- Make folders, and copy, move, rename and delete files and folders in the browser, or drag them
  onto a folder to move them, and get deleted ones back from the **Trash** for 30 days.
- Add files and folders from the computer or phone you're using, by choosing them in **Add files** or
  dropping them onto **My files**. Add a folder again and only what's new or changed in it is sent.
- Add files from Dropbox, or from folders and drives on the host, all from the same **Add files**
  button: everything at once, a whole folder, or any mix of files and folders you select, with how big
  it all is shown before you start.
- Add your photos and files from iCloud and Google, from a download of your account. Photos are
  sorted into a folder for each year.
- Add notebooks exported from Evernote. Each note becomes a page you can open in a web browser.
- Add pages exported from Notion, a whole workspace at once, with their folders and links.
- Write notes, with headings, lists, checklists, pictures and attached files, keep them in notebooks, and search them all.
  They save as you type. Notes from Evernote and pages from Notion are beside them, to read and change. See
  [Notes](#notes).
- Keep to-do lists, and see on one page what's to be done on which day, whether it's in a list or in a
  checklist in the middle of a note. See [To-dos](#to-dos).
- Share files, folders, notes and to-do lists with the other people on your Uncloud, to look at, comment on or
  change. See [Share files with people here](#share-files-with-people-here).
- Share files and folders with anyone by link, as a Viewer, a Commenter or an Editor, and turn a link
  off whenever you like. Nobody needs an account to open one.
- See how much room is left on the host at a glance, on every page.
- Sync folders on your own computers with your space.
- Get back a file deleted on a synced laptop for 30 days afterward.
- Add and manage everyone in the household from one screen.
- Read and answer all your email accounts in one place, with a copy of your mail kept at home.
- See all your calendars in one schedule, add events, and let people book time with you from a link.
- Chat in channels and direct messages, with threads, reactions and GIFs, and invite guests by link.
- Use it all from [Uncloud Mobile](https://apps.apple.com/us/app/uncloud-mobile/id6822618981) on an iPhone or iPad,
  which can also back up the phone's photos and videos.
- Let Claude, ChatGPT or another AI app look things up in your mail, notes and files, if you choose to.
- Add an external drive for more space.
- Keep the household's passwords on the host, in Bitwarden's free apps, and bring them over from
  the password manager or browser you use now. See [Keep your passwords](#keep-your-passwords).
- Back everyone's files up offsite every night, encrypted, and restore from any night's backup
  (optional, and [paid for by the TB](landing/pricing.md#uncloud-backup)).

### What isn't ready yet

- **The computer app is for Mac**, with an `uncloud` command for Linux computers. There's none for Windows yet.
- **The host has to stay on and awake.** On a Mac, Uncloud keeps it from going to sleep while
  it's the host (**Keep This Mac Awake**, under the Uncloud icon in the menu bar), and has a desktop Mac
  start up again by itself after a power cut. A laptop still sleeps when its lid is closed. Uncloud
  starts again by itself after a restart, but with FileVault on, as it usually is, only once
  somebody has signed in at the Mac. **Settings** says what could stop the host staying on.
- **There are no storage limits per person**, and a folder somebody shares with you doesn't sync with your
  computers: only your own files do.
- **Uncloud on its own keeps one copy of everything.** Offsite backup is optional and paid for separately. [Set up a backup](#keeping-your-files-safe).
- **No Google Drive, iCloud, Evernote or Notion sign-in.** For Google Drive and iCloud, download your
  account and add it (see [Photos and files from iCloud and Google](#photos-and-files-from-icloud-and-google)),
  or use the folder their app keeps on the host. For Evernote, export your notebooks: see
  [Notes from Evernote](#notes-from-evernote). For Notion, export your pages: see
  [Pages from Notion](#pages-from-notion).
- **Notes are simple.** There are no tables or databases of your own, and no editing a note together at once.
- Syncing a Windows computer needs a free app called Syncthing, set up by hand.
- Windows can't be the host yet, though Windows computers can use Uncloud in a browser.

## Get the app

There's one Uncloud app for Mac. The same app runs Uncloud on the host, and keeps everyone's own
Macs in sync with it.

1. Download the app for your Mac. To check which you have, open  → **About This Mac**: it says
   **Chip: Apple M…** or **Processor: Intel**.
   - **[Apple silicon (M1 and later)](https://github.com/ethanteng/homebase/releases/download/mac-latest/Uncloud-osx-arm64.dmg)**
   - **[Intel](https://github.com/ethanteng/homebase/releases/download/mac-latest/Uncloud-osx-x64.dmg)**
2. Open the download, and drag **Uncloud** onto the **Applications** folder beside it. Then eject
   the **Uncloud** disk in Finder's sidebar.
3. Open it. The first time, macOS asks whether you're sure, because it came from the internet:
   click **Open**. Uncloud is signed and checked by Apple, so that's all it asks.

   After that it opens normally. Uncloud lives in the menu bar at the top of the screen, as a
   cloud icon, not in the Dock.

The app is about 100 MB to download because everything it needs is inside it: there is nothing
else to install. These links always give you the latest build, and the app says when there's a
newer one: a window offers the download once, and after that its icon has a dot, and
the menu says **Uncloud 1.… Is Available…**, until you install it. Choose **Quit Uncloud** from its menu there (**Quit Uncloud Menu** on
the host, which leaves Uncloud running for everyone), then drag the new one onto Applications,
replacing the old one. If it ever won't open, what went wrong is in
`~/Library/Application Support/Uncloud/uncloud.log`. On the host, Uncloud's own log is in
`/Library/Logs/Uncloud`, which only an administrator can open, because it can name people's files:
`sudo tail /Library/Logs/Uncloud/server.log`.

## Set up Uncloud

This part is for whoever looks after Uncloud. With the Mac app, setup takes five minutes or less.
Manual setup on Linux or from Terminal takes longer.

On a Mac, [get the app](#get-the-app), drag it into **Applications**, open it, and choose **Store
everyone's files here**. Enter the install code from your purchase email (a new host needs one;
Macs that only sync don't), then click **Set Up**. Choose where everyone's files are kept: on this Mac, or on a drive.
macOS asks for an administrator's password, once. That's what keeps everyone's files private on
the host: Uncloud runs in an account of its own, which nobody signs in to, and everyone's files
belong to that account (see [Who can see what](#keeping-your-files-safe)). It also means Uncloud
starts with the Mac, before anyone signs in, though with FileVault on somebody has to unlock the
Mac first after it restarts. Leave **Keep this Mac awake** checked: a Mac that's asleep can't hand
anybody their files. Your browser then opens: carry on from
[step 3](#3-make-your-account). Step 4 is already done.

To run Uncloud from Terminal instead, or on Linux, follow steps 1 and 2. You'll need to be
comfortable pasting commands into Terminal. For Linux, see the
[technical reference](docs/technical.md#running-from-source).

### 1. Install the tools Uncloud is built with

Install [Homebrew](https://brew.sh) if you don't have it, then open **Terminal** and run:

```sh
brew install --cask dotnet-sdk
brew install node go git
```

### 2. Download and start Uncloud from Terminal

```sh
git clone https://github.com/ethanteng/homebase.git ~/uncloud-app
cd ~/uncloud-app
./scripts/build-tunnel.sh
./scripts/run.sh
```

The first start takes a few minutes. It's ready when the messages stop scrolling. **Leave this
Terminal window open.** Closing it, or pressing Ctrl+C, stops Uncloud. To start it again later:

```sh
cd ~/uncloud-app
./scripts/run.sh
```

`./scripts/build-tunnel.sh` only has to be run once. It builds the tunnel that lets people reach
Uncloud from other devices, which you turn on in step 6 — there is nothing to type at Terminal
for that.

### 3. Make your account

On the host, open **http://127.0.0.1:5210** in a browser.

Uncloud asks you to **Create your account**. Choose a username and a password of at least 10
characters. This first account is the admin: it can add people and change settings. This step only works on
the host itself, so nobody on the internet can claim your Uncloud before you do.

### 4. Choose where everyone's files will live

Choose a folder, either a new empty one or one on an external drive, and click **Continue**.
Everyone's files will go inside it, each person in their own space, and everyone shares that
drive's free space. Pick a drive with plenty of room.

If the drive is this computer's own and you don't want Uncloud filling it, open **Settings**, click
**Change** next to **Storage limit**, and give it a set amount (say, 500 GB) or a share of the
drive (say, 50%). A share counts what Uncloud already holds as well as what's free, so it
doesn't shrink as everyone's files grow. Once it's used up, nobody can add more until you give
Uncloud more room or files are deleted; nothing is ever deleted to fit. Files a laptop syncs stop
at it too: they wait on the laptop, and **Computers** says how many are waiting for room.

With the Mac app, you chose this when you set the host up. To keep everyone's files somewhere else
later, click the Uncloud icon in the menu bar and choose **Use Another Folder…**. Pick a drive, or a folder
outside your home folder. Uncloud opens it to its own account, which asks for an administrator's
password, and tells you what to enter under **Settings**. A drive has to be formatted as APFS or
Mac OS Extended: a drive formatted for Windows can't keep files private to one account.

To keep everything where it is and only add room, connect a drive to the host and choose **Add a Drive…** from the
Uncloud icon in the menu bar. Everyone gets a folder for it in **My files**, named after the drive. What's in it isn't synced
to computers: open it on the web or an iPhone. Keep the drive connected, since nothing on it can be opened without it.
You can add one drive.

Uncloud opens Terminal for your password. If Uncloud can't write to the folder, check that it's unlocked and the drive is
writable. If `Homebase.Server` is off under **Full Disk Access**, turn it on and choose **Try Again**.

From Terminal, if your Mac says Terminal can't read the folder, allow it under **System Settings →
Privacy & Security → Files and Folders**.

Uncloud never moves or changes files that are already there.

### 5. Add everyone else

Open **People** and click **Add person**. Enter their name; the username fills itself in, and
Uncloud suggests a first password you can read out. Uncloud can't send e-mail, so tell them the
password yourself and ask them to change it.

Choose **Admin** only for another adult who should be able to add people and change settings.

### 6. Let everyone in

Open **Settings** and turn on **Access from anywhere**, then click **Approve in Tailscale**. You'll be taken to Tailscale, a free service Uncloud uses for
its secure connection. Sign in or make an account.

(With the app, **Access From Anywhere…** under the Uncloud icon in the menu bar opens this panel.)

Tailscale then asks one more thing, also once: that you let this tailnet be reached from the
public internet. Uncloud puts that in front of you too — the same row shows **Open in Tailscale**.
Click it, say yes at Tailscale, and come back.

After a minute Uncloud shows your address, something like `https://uncloud.tail1234.ts.net`. Send
that to everyone. It works at home and away, on any device.

Then, in Tailscale, open [Machines](https://login.tailscale.com/admin/machines), click the **…** menu
beside your Uncloud and choose **Disable key expiry**. With Tailscale’s default settings, the key
expires after 180 days and the address stops working until you approve it again. Uncloud reminds
administrators two weeks before the key expires.

To close it again later, turn **Access from anywhere** off in the same place. The address stops
working at once, without stopping Uncloud on the host.

This connection is fine for browsing and downloading everyday files. It's slow for very large
ones, like hours of video.

### 7. Dropbox (optional)

Nothing to do. Uncloud comes with its own Dropbox app, so anybody with an account here can connect
their own Dropbox from **Add files** by pressing **Connect** — no developer console and no app key.
It shares nobody's files: each person signs in to their own Dropbox.

From the computer Uncloud runs on that's one click. From anywhere else — another computer, through a
proxy you set up, or on an `https://` address with your own certificate — Uncloud can't be handed
the sign-in directly, so Dropbox shows a code at the end and you copy it across. Uncloud says so
before you start, and mistyping the code costs nothing.

### 8. Set up a backup

Do this before anyone relies on Uncloud. See [Keeping your files safe](#keeping-your-files-safe).

## Use Uncloud

### Sign in

The person who looks after your Uncloud gives you its address, your username and a first password.
Open the address in any browser and sign in. Then go to **My account → Change my password**.

Forgot your password? Ask them. They can give you a new one under **People**.

### Home

Uncloud opens on **Home**, which has widgets for the date, the time, the weather, today's to-dos and events, new
mail and new messages. Click anything in one to open it. Mail, events and messages are there if you have Mail, Calendar and
Chat.

To change what's there, click **Edit**. Drag widgets where you want them, or in from **Widgets**. **S**, **M** and
**L** change how big one is, and the minus sign takes it off. Click **Done** when you've finished. Your Home is
yours alone.

For the weather, click **Choose a place** and type your city, or the nearest one. The forecast comes from
[MET Norway](https://www.met.no/en).

You can add a widget more than once, such as the weather or a clock for two cities. While editing, the pin on each
one sets its city.

If you use [Ask Linc](https://asklinc.com) for your finances, you can add your net worth, accounts and transactions. In
Ask Linc, make an API key under **Profile > Account Settings > API Keys**. Then add one of the widgets, click **Connect** and
paste the key. If you have more than one Ask Linc account, the key button on each widget, while editing, connects another
or chooses which one it shows. Only you see what's in them, and the eye hides the amounts.

If you run [OpenClaw](https://openclaw.ai) on a computer of your own, you can chat with it from Home. Add the **OpenClaw**
widget, click **Connect**, and run the commands it shows on that computer. It calls your Uncloud, so nothing on it has to be
opened to the internet. Anybody signed in as you can then ask it for anything it can do there ([more](docs/openclaw.md)).

The iPhone app doesn't have Home yet.

### Your files

**My files** is your space. Only you can see it. Click into folders, use the browser's back
button, filter and sort, and click a file to see its details or download it. A photo shows in its
details; click it, or **Preview**, to open photos, videos, music, PDFs and text files on the page, and
use the arrow keys to go through the rest of the folder. iPhone photos (HEIC) show in any browser when
the host is a Mac, which makes a JPEG of each the first time it's looked at; on a Linux host they show
only in Safari.

Point at a file or folder and click its star to make it a **favorite**. **Favorites**, under **My
files** in the sidebar, has them all together, whichever folder each is in. In the iPhone app, swipe
one to the right to star it, and open **Favorites** from the top of **My files**. A favorite goes with
its file when you move or rename it in Uncloud.

The sidebar and the top of every page show how much room is left on the host, and how much of it is
yours. They turn amber, then red, when it runs low.

**New folder** makes an empty folder in the one you have open. Check the box beside files and
folders to **Copy to…**, **Move to…** or **Delete** them, or check one to **Rename…** it. A file's
details have the same buttons. Or drag them: drop files and folders onto a folder in the list, or
onto one of the folders above in the path at the top, to move them there. Hold **Option** (**Ctrl**
on Windows) as you drop to copy them instead. Dragging one you've selected brings everything else
selected along. Nothing is ever overwritten: if the folder you choose already has something with the
same name, the new arrival gets a new one, like `notes 2.txt`, and Uncloud tells you. Renaming to a
name that's already taken, or making a folder with one, is refused instead.
A folder that syncs with one of your computers can't be moved, renamed or deleted until you stop
syncing it.

Deleted files and folders go to the **Trash**, where they wait for 30 days before they're gone for
good. **Restore** returns one to where it was, even if the folder it was in has gone since. Until
then it still takes up room, so **Delete forever** or **Empty Trash** when you need the space back.
A file you delete that syncs with your laptop is deleted there too, and comes back there when you
put it back.

### Notes

**Notes** has everything you've written, with the one that's open beside the list. Click **New note** and
start typing: the first line is its title, and it saves as you type, so there's no Save button. The
buttons above it make text bold or italic, a heading, a list, a checklist, a link, a quote or code. The
paperclip adds pictures and files from your computer or My files, and you can paste or drop them in too.

- **Notebooks** are in the menu over the list, with **New notebook** at the end. A new note goes in the one
  that's open. To rename or share the one that's open, use **⋯** beside its name. To move a note, choose
  **Move to…** under **⋯** above the note.
- **Attached files** show in the note where you add them, and together at its foot. Click one to open it. A file
  can be up to 100 MB, and a web page has to be compressed first.
- **Tables** that are wider than the note scroll sideways. Drag the edge of a column to change its width, or
  double-click it to go back to automatic widths. To give the note more room, hide the list with the button at
  the left of the bar above the note.
- **Favorites**: click the star above a note. They're together under **Favorites** in the same menu.
- **Search notes** looks through everything they say.
- **Give a checklist line a day** with the calendar button at its end, and a time or a repeat if you like, and
  it's in [To-dos](#to-dos) too.
- **⋯** also has **Share…**, **Download**, **Show in My files** and **Delete**, which moves the note, its
  pictures and its files to the Trash for 30 days.

Notes are files in a **Notes** folder in **My files**, a web page each, so they sync to your computers, go in
the backup and open in any browser.

Notes from Evernote and pages from Notion are in the same list, with their notebooks in the same menu,
including ones added before Uncloud could do this. They open to read. Click **Edit** to change one.

In the iPhone app, notes and to-dos are both in the **Notes** tab. Swipe a note right to make it a favorite. What you type in a note while Uncloud can't be
reached is kept on the phone, and saved once it can be.

Good to know:

- The first time you change a note from Evernote or Notion, it's kept in Uncloud's simpler layout from then
  on. Colors, columns, callout boxes and Notion's toggles don't carry over: their text does, as ordinary text
  or a quote. **Edit** says what yours will lose before you change anything.
- The note as it was before you started on it goes to the **Trash**, so you can get it back for 30 days.
  Putting one back puts it beside the note, as `Name 2.html`.
- If a note changed somewhere else while you were typing in it, such as on a laptop it syncs with, Uncloud
  doesn't save over it. It offers to save yours as a copy beside it instead.
- If Uncloud can't be reached, the note says it isn't saved and goes on trying. Keep the page open until it
  stops saying so.
- Pictures from other websites aren't shown in Uncloud, so websites can't tell when a note is opened. They're
  kept in it, and show when you download it and open it in a browser.
- A link to another page opens that page. A link to a website opens in a new tab.
- Pages open from **My files** too, the same way. Other web pages in your folder open to read but not to change.

### Share notes and lists with people here

To share a note, a notebook or a to-do list with somebody else on your Uncloud, choose **Share…**. Everybody is
listed, and for each you choose:

- **Viewer**: they can read it.
- **Commenter**: they can also comment on it, or on words they pick in it. A to-do list has no comments, so it has
  only Viewer and Editor.
- **Editor**: they can also change it, and download it. In a notebook they can change every note and add new ones. In
  a list they can check things off, and add, change and delete them.

Under them is **Anyone with the link**, for people with no account. See
[Share files by link](#share-files-by-link).

What's shared with you is in **All notes** among your own, with the name of whoever shared it, and by itself under
**Shared with me** in the notebook menu. Lists are among yours in **To-dos**. A number beside **Notes** or
**To-dos** says how many you haven't looked at. You can make a shared note a favorite, archive a shared list, or put
your lists in any order, and nobody else's change.

Good to know:

- There's one copy, in its owner's space. Only they can move, delete or share it, and rename a notebook or a list.
- When a note links to your other notes or files, **Share…** says which of them the other person can’t open, and
  **Share them too** shares those as well. Links in a shared note open whatever of yours they have.
- **Remove from Shared with me**, or **Remove from my to-dos**, takes something off your list. Its owner still has it.
- Deleting something stops sharing it, and getting it back from the **Trash** doesn't share it again.
- A dated line in somebody else's note isn't in your To-dos. Share a list for that.
- Comments are on the web for now, not in the iPhone app.

### To-dos

**To-dos**, under **Notes**, has everything there is to do, by day: what's in your lists, and any checklist
line in a note that you've given a day. Anything overdue is under **Today**, marked with the day it was for.
Your lists are beside them: click one to see everything in it, with its day if it has one.

- Type in **Add a to-do** and press Enter, or click **Add**. It's for today and in no list, unless you choose
  another day or a list. Or open a list and type at the foot of it to add one with no day.
- **Times and repeats** are under the day: click it, then choose a **Time**, or how often to **Repeat** it, such
  as every Wednesday or every 2 weeks on Tuesday and Friday. One that repeats comes back on its next day when you
  check it off. However many you missed, there's one. **Skip to…** under **⋯** leaves one out.
- **One with a time reminds you** then: in your browser while Uncloud is open, and on your iPhone.
- **To move one that repeats**, give it another day. That's for **Just this one**, and the next is still when it
  would have been. Choose **All of them** under the month to move the rest too. Dragging one moves only that one.
- **Put them in order** by dragging the handle that appears when you point at one, up and down, to another day or
  to another list. On a phone, use **Move up** and **Move down** under **⋯**.
- Check one off when it's done. It stays where it is until you leave the page, in case that was a mistake. To see
  everything you've completed, where it was, click **Completed**. Uncheck one there to have it back.
- Click a to-do in a list to change what it says. Point at it for its day, and **⋯** to move or delete it. On a
  phone, they're all under **⋯**.
- A to-do from a note has the note's name beside it. Click that to open the note, where you can change what it
  says. Taking its day away takes it off this page, and leaves it in the note.
- **New list** makes another list. Point at it for **⋯**, which shares, renames or deletes it, and for a handle to
  drag it into the order you like. Share Groceries with somebody as an **Editor**, and either of you can check things
  off at the store.
- **Archive** a list, also under **⋯**, to put it out of sight with everything in it. It's under **Archived**,
  below the lists, until you put it back.

In the iPhone app, tap one to change it, or hold it and drag to move it up or down. Swipe left for its day or to
delete it, and right to skip one that repeats. Swipe a list left to archive it. **Show Completed** is under **•••**.

A list is a file in a **To-dos** folder in **My files**, as a note is. To-dos in no list are in one there too,
called **To-dos**. You can't give a to-do to somebody yet.

### Share files with people here

To share files or folders with somebody else on your Uncloud, select them in **My files** (or open a file's
details) and choose **Share…**. Everybody is listed, and for each you choose:

- **Viewer**: they can look, and download nothing. What Uncloud can't show, such as a zip, they can't open.
- **Commenter**: they can also comment on files.
- **Editor**: they can also download, and change notes and pages. In a folder they can do all that you can: add
  files and folders, and rename, move and delete what's there.

What's shared with you is under **Shared with me**, below **My files**, with whose each thing is and a number for
how many you haven't looked at. Click a star to have one in your **Favorites**. In the iPhone app, **Shared with Me**
is above your files, and holding a file or folder of your own has **Share…**.

Good to know:

- There's one copy, in its owner's space, and what an Editor adds is the owner's and takes up their room.
- The shared folder itself is its owner's to rename, move or delete.
- What an Editor deletes goes to the owner's **Trash**, for them to restore.
- **Copy to…** and **Move to…** go between your files and a folder you can edit. Whatever you move, whoever had it
  keeps the original in their **Trash**.
- Select something and choose **Remove from Shared with me** to take it off your list. Its owner still has it.
- A share goes with a file that's moved or renamed in Uncloud, and ends when it's deleted.
- Notes, notebooks and to-do lists you share from **My files** are in **Shared with me** and in **Notes** or **To-dos** too.
  Shared from **Notes** or **To-dos**, they're only there.

### Share files by link

To let somebody without an account see files of yours, such as holiday photos for a grandparent, select them in **My
files** (or open a file's details) and choose **Share…**. Beside **Anyone with the link**, choose what people with it
can do, as in Google Docs:

- **Viewer**: look at them in their browser. Photos, videos, music, PDFs, text files and notes and
  pages from Evernote and Notion open on the page; other kinds of file are listed but can't be opened.
  There are no download buttons, but anything somebody can see they can still keep a copy of, with a
  screenshot say, so only share what you're happy for them to have.
- **Commenter**: look, and read and leave comments, on any file they can open. On a note or page
  they can pick some words and comment on just those.
- **Editor**: comment, change notes and pages, and download them, a folder as a zip. An editor can
  change the same notes and pages you can: the ones Uncloud brought in from Evernote or Notion, and
  pages saved in Uncloud. Each time, the page as it was goes to your **Trash**. If you changed it
  meanwhile, their version is kept as a copy beside it instead of saving over yours. An editor can't
  add, rename or delete files.

Click **Copy link**, and send it however you like. Whoever has it can open it
without an account. A link to a folder shows everything in it, including what you add later. Things
selected together share one link. When a note links to your other notes or files, **Include them** has the link
open those too, from the note.

**Shared links**, in the sidebar, lists every link you've made. From there, or from **Share…** again,
you can copy a link, change what it allows, or turn it off, after which it stops working
right away. Something you've shared has a small link beside its name in **My files**.

**Comments.** The first time somebody with a link comments, they're asked for their name, and their
browser remembers it. Nobody checks it, so each comment says it came through a link. Comments belong
to the file, so everybody who can comment on it sees all of them, whichever link they came by. You see
them beside the file when you open it in **My files**, and you can reply under your own name.
Anybody who can comment can reply and mark a comment **Resolved**. Only you can delete any comment;
others can delete their own, from the browser they wrote it in. Shared links shows the latest
comments at the top, and the number of new ones appears beside **Shared links** in the sidebar until
you look. Comments go with a file when you move or rename it in Uncloud, and are deleted with it.

Links made before Uncloud had these levels are Viewer links now, including ones that let people
download: only Editors can download. To let somebody download again, make their link an Editor link.

A link goes with what it shares when you move or rename it in Uncloud. Deleting something stops
sharing it, and getting it back from the **Trash** doesn't share it again. Uncloud doesn't see what
you do on a synced computer, though: rename or delete something there and its link stays on the old
name, sharing whatever you put there under that name next. The same goes for its comments. A link
stops working while its owner's account is turned off.

People away from the host can only open links once [Access from anywhere](#6-let-everyone-in) is on.
Until then **Share…** says so. Anybody who gets hold of a link can open it, so send it only to the
people it's for, and stop sharing it when they've finished.

### Add files

On **My files**, click **Add files** and choose where they are:

- **This device**, for everyone: the computer or phone you're using right now. Click **Choose
  files…** or **Choose a folder…**, or drop files and folders onto the box. They go into the folder
  you have open in **My files**. You can also skip **Add files** and drop them straight onto the
  list in **My files**, or onto a folder in the list to put them in that folder. Keep the page open until **My files** says they're in: unlike the
  other ways in, the page is what's sending them. **Stop** ends it early, and then nothing from it
  is added. You can keep adding while some are still on their way: each waits its turn above your
  files and goes once the ones before it are in, and **Remove** takes one away before it starts.
  A file that stops moving for a minute is sent again.

  You don't have to stay with it. If your laptop goes to sleep partway, when you close the lid, say,
  the upload pauses and carries on by itself when you open it again, as long as the page is still
  open. So does one that loses its connection, once it's back. A file that was partway when it paused
  starts again from its beginning.

  If the page is closed or refreshed partway, or the connection drops for good, what arrived is kept
  for a day, and **My files** says so the next time you open it. Add the same files again and only
  the rest is sent. **Add what arrived** puts what's there in place as it is, without the rest, and
  **Discard** deletes it. Another device can't tell a closed page from one on a laptop that's
  asleep, so it says when the last file arrived: if the laptop that was sending them is only asleep,
  leave it, and it carries on when you open it.

  If some of it is already there — a folder you added before, say, with new things in it since —
  Uncloud says so before sending anything: how many files are new, how many have changed, and how
  many are the same. **Add** sends only the new and changed ones into the folder that's there. A
  changed file takes the place of the old copy, which goes to the **Trash**, and a file changed in
  Uncloud more recently than the copy you're adding is left alone. Nothing already there is deleted
  because it's missing from what you add. **Keep both** adds all of it again beside what's there
  instead, as "name 2". Files count as the same when their size and the time they were last
  changed match.
- **Uncloud computer** (for whoever looks after Uncloud): the folders and drives on the host, such as
  Documents, Pictures, an old backup drive, or the folder your Dropbox or Google Drive app keeps.
  Open one to look inside, or add the whole thing. **Choose another folder…** finds anything else.
  It's only offered when you're using Uncloud from another device: on the host itself, its files
  are already **This device**.
- **Dropbox.** Click **Connect Dropbox** and sign in — there is nothing to set up first. Uncloud can
  only read your Dropbox, never change it.

  If you're using Uncloud from a different computer than the one it runs on, there's one extra step
  and Uncloud says so before you start: Dropbox shows you a code at the end instead of sending you
  back, and you copy it into the box Uncloud is waiting with. Mistyping it costs nothing — paste it
  again.
- **Shared with you**, if someone has shared a folder with everyone.
- **iCloud** and **Google**, for photos and files you download from Apple or Google. See
  [Photos and files from iCloud and Google](#photos-and-files-from-icloud-and-google).
- **Evernote**, for notebooks you've exported from Evernote. See
  [Notes from Evernote](#notes-from-evernote).
- **Notion**, for pages you've exported from Notion. See [Pages from Notion](#pages-from-notion).

**Sign Uncloud out of Dropbox** at the bottom of the Dropbox list ends the connection whenever you
like. Files you already added stay where they are; only Uncloud's way back into Dropbox goes.

Signing in to Google Drive is still to come. Until then, download your Google account and add it
(see below), or use the folder the Google Drive app keeps on the host: it works under **This device**
when you're at the host, or **Uncloud computer** from anywhere else.

Click **Add** next to a file or folder to bring just that. To bring more at once, the row above the
list shows how big everything in the folder you're looking at is — all of Dropbox, at its top — and
**Add all** brings the lot. Or select any of the files and folders and **Add selected** brings just
those, together; the same row keeps a running total of what you've selected. Uncloud checks it fits
first, and the space left is shown at the top of every page. You can close the page while it runs;
**My files** shows how far it has got, and **Stop** ends it early and keeps whatever has already
arrived.

Files are copied, never moved: the originals stay where they were. Adding the same folder again
only brings what's new, and Uncloud never overwrites a file you already have. That leaves out
anything you deleted, moved or renamed after it came in, too: Uncloud still remembers bringing it.
If you deleted it to start again, open the same place in **Add files**. It says how many files that
came in from there have been deleted or moved since. Click **Include them next time**, and the next
time you add from there they come in again, as they are there now. Added files appear
at the top of **My files**, in a folder named after where they came from, such as **Dropbox** or
**Documents** — except files from **This device**, which go wherever you had open.

#### Photos and files from iCloud and Google

Uncloud can't sign in to iCloud or Google, but both let you download a copy of everything as zip
files, and Uncloud can add those.

**From iCloud:**

1. Go to [privacy.apple.com](https://privacy.apple.com) and sign in.
2. Choose **Request a copy of your data**, check **iCloud Photos** and **iCloud Drive files and
   documents**, and choose the largest size.
3. Apple emails you when it's ready. This can take a few days.
4. Download all the zip files. In Uncloud, click **Add files**, then **iCloud**, and add them all at
   once.

**From Google:**

1. Go to [takeout.google.com](https://takeout.google.com) and sign in.
2. Choose **Deselect all**, check **Drive** and **Google Photos**, then choose **Next step**.
3. Choose **50 GB**, then **Create export**. Google emails you when it's ready.
4. Download all the zip files. In Uncloud, click **Add files**, then **Google**, and add them all at
   once.

Everything goes into a folder called **iCloud** or **Google** in **My files**:

- **Photos** has a folder for each year. Each photo is there once, with the date it was taken.
- **Albums** has a page for each album that shows its photos. Open it in a web browser on a computer
  that syncs with Uncloud.
- **iCloud Drive** or **Drive** has your files and folders. Google Docs, Sheets and Slides come as
  Word, Excel and PowerPoint files.
- **Recently Deleted** or **Trash** has photos that were in the trash.

Good to know:

- Download the zip files on the Uncloud computer if you can. They're big, and this saves sending them
  over the internet again.
- You need about twice the space, because the zip files are kept. Delete them once everything is in.
- Add all the parts at once. A photo's date or album is sometimes in a different part. If you add a
  part later, only what's new is added.
- **Add files** shows how many photos and files the zips hold, and if a part is missing. Check the
  numbers before you delete anything from iCloud or Google.
- If Advanced Data Protection is on, Apple leaves your photos out. Use the Photos app on a Mac
  instead: select your photos, choose **File** → **Export** → **Export Unmodified Originals**, and
  add that folder.
- Shared albums from iCloud arrive as zip files in **Shared Albums**. Memories aren't added.
- In Takeout, keep the file type as **.zip**. A very large file can come on its own instead of in a
  zip; add it from **This device**.

#### Notes from Evernote

Uncloud can't sign in to Evernote, but it can add notebooks you export from the Evernote app.

1. Open the Evernote app on a Mac or PC. The website and phone app can't export.
2. Right-click a notebook, choose **Export notebook…**, then choose **ENEX**. Do this for each
   notebook.
3. In Uncloud, click **Add files**, then **Evernote**, and choose the files you exported.

When they've uploaded, Uncloud adds the notes to a folder called **Evernote** in **My files**:

- Each notebook becomes a folder, with a page for each note. The pages open in Uncloud, where you
  can change them (see [Notes](#notes)), and in any web browser.
- A note's attachments go in a folder next to its page.
- The exported files are kept too, in case you want to import them into another notes app.

**Add files** → **Evernote** shows how many notes each notebook has. Compare these with Evernote
before you cancel it.

Good to know:

- Export when you've stopped using Evernote. Adding a notebook again later brings only new notes,
  not changes to notes already added.
- Encrypted text stays encrypted. You need your Evernote passphrase to read it.
- If a note couldn't be fully read, its page says so.
- A page shows its pictures when you open it on a computer that syncs with Uncloud. A page you
  download on its own from the browser doesn't include them.

#### Pages from Notion

Uncloud can't sign in to Notion, but it can add pages you export from Notion, up to a whole
workspace.

1. Open Notion on a computer. Go to **Settings**, then **General**, and choose **Export all workspace
   content**. For one page and the pages inside it, choose **•••** at the top of the page, then
   **Export**.
2. Choose **HTML**, keep **Include subpages** on, then choose **Export**.
3. A whole workspace can take a while. Notion emails you a link when it's ready.
4. In Uncloud, click **Add files**, then **Notion**, and add the zip file. Don't open it first.

Everything goes into a folder called **Notion** in **My files**:

- Each page is a file you can open in Uncloud, where you can change it (see
  [Notes](#notes)), or in any web browser, in the folders it had in Notion. A
  page's pictures and attachments, and the pages inside it, go in a folder next to it with the same
  name.
- Names read the way they did in Notion, without the string of letters and numbers Notion adds to
  each one. Pages with the same name side by side are numbered, each with its own folder.
- Links between pages still work, and so do links to a page on Notion's website when that page was
  in the export.
- A database becomes a page with its table, or with **Markdown & CSV** a spreadsheet you can open in
  Numbers or Excel, and a folder with a page for each row.

Good to know:

- **Add files** → **Notion** shows how many pages are in each folder. Compare these with Notion before
  you cancel it.
- If **Export all workspace content** isn't there, export your pages one at a time instead. Most
  people can export any page they can open.
- If your Mac opened the zip file for you, add the zip file that was inside it. If there wasn't one,
  right-click the folder it made, choose **Compress**, and add that.
- Export when you've stopped using Notion. Adding a newer export later brings only new pages, not
  changes to pages already added, even ones you've moved or renamed in Notion since. To start again
  from a newer export, delete the pages that came in, click **Include them next time** in **Add
  files** → **Notion**, then add the newer export: everything comes in as it is now.
- **Markdown & CSV** works too, and suits moving to another notes app. HTML looks more like Notion,
  keeps comments, and is the one Uncloud opens as pages and lets you change; Markdown pages open as
  plain text.
- The zip file is kept, and a whole workspace's is unpacked once more out of sight, so you need room
  for the pages and for the zip two or three times over. Delete the zip once everything is in, and
  the unpacked copy goes with it.

**What you add is yours alone.** A folder on this computer that you add can only be added from by
you. To let everyone in the house add from it too — a folder of family photos, say — open it in
**Add files** and click **Share this folder with everyone here**. **Make private again** undoes it.
Sharing lets others copy from that folder into their own space; it never shows them your files in
Uncloud.

### Keep a folder on your laptop in sync

**On a Mac, with the Uncloud app:**

1. [Get the app](#get-the-app) on your laptop, open it, and choose **Connect to your Uncloud**.
2. The app finds your Uncloud by itself. Click **Sign in to connect**: your browser opens, you
   sign in to Uncloud, and click **Add this computer**.

That's all. Your Uncloud files appear in a folder called **Uncloud** in your home folder, and stay
in step both ways. The Uncloud icon in the menu bar shows whether you're up to date, and pauses or
disconnects the laptop.

If your phone is already signed in to Uncloud, you can click **Scan with a phone that's signed in
instead** and approve there. The host needs [Access from anywhere](#6-let-everyone-in) turned on,
even for a laptop at home, because that's how other computers reach it; **Computers** says whether
it is, and the app waits until it is. Away from home, or when the app can't find your Uncloud,
enter the address you open Uncloud at. To pair with a code instead, open **Computers** in Uncloud,
then **Other ways to connect** and **Get a pairing code**, and in the app choose **Other ways to
connect**, then **Type a pairing code**.

**On Linux**, with a screen or without one, in a terminal signed in as whoever's files it will sync:

1. Install the `uncloud` command. The same line updates it:

   ```bash
   curl -fsSL https://www.uncloud.life/linux.sh | sh
   ```

2. Connect it, with the address you open Uncloud at:

   ```bash
   uncloud connect https://uncloud.example.ts.net
   ```

3. Open the link it shows on your phone or another computer, or scan the code, and approve it.

What Uncloud syncs, as chosen under **Computers**, appears in `~/Uncloud`: a folder there called
`Desktop`, say, or all of your files. Anything you put in `~/Uncloud` beside those folders doesn't sync.

To sync a folder that's already on that computer, from where it is:

```bash
uncloud sync ~/Documents
```

Then open **Computers** in Uncloud and click **Start syncing** beside it. It goes to **My files**, and to no other
computer you've already added. `uncloud unsync ~/Documents` stops it, and leaves the files on both sides. To sync only folders
like that, and be sent nothing Uncloud syncs already, connect with
`uncloud connect https://uncloud.example.ts.net --folder ~/Documents`.

`uncloud status` says how syncing is going and when there's an update, and `uncloud help` lists the rest. More in the
[technical reference](docs/technical.md#the-linux-command).

**On Windows, or without the app:**

1. Download and install [Syncthing](https://syncthing.net/downloads/) on your laptop, and open it.
2. In Uncloud, open **Computers**, then **Other ways to connect**, and copy this Uncloud's ID under
   **Windows, with Syncthing**.
3. In Syncthing, click **Add Remote Device** and paste it.
4. In Syncthing, click **Actions → Show ID** and copy your laptop's ID.
5. Back in Uncloud, paste it and click **Add computer**.
6. In Uncloud, click **Choose what to sync**, pick a folder (or all of your files) and click
   **Start syncing**. Accept the folder when Syncthing on your laptop offers it.

Or go the other way: share a folder from Syncthing on your laptop. It appears in Uncloud under
**Shared from a computer**; choose where to keep it and click **Start syncing**.

From then on, changes on either side reach the other, whether you're at home or away.

**Deleting a file on your laptop deletes it in Uncloud too.** If that was a mistake, Uncloud keeps
deleted and replaced files for 30 days. Ask the person who looks after Uncloud to get it back;
there's no restore button yet. If a file changes on both sides at once, you'll get both versions,
one with `sync-conflict` in its name.

**Stop syncing** stops the folder syncing, and leaves the files where they are on both sides.

### Keep your passwords

Uncloud can keep the household's passwords too, in a password vault on the host. Everyone uses
Bitwarden's free apps and browser extensions, pointed at your Uncloud instead of at Bitwarden.
Everything in a vault is encrypted on people's own devices with their master password, so nobody
else can read it, administrators and Uncloud included. (Underneath is
[Vaultwarden](https://github.com/dani-garcia/vaultwarden), which Uncloud carries and runs; how it
fits together is in [docs/vault.md](docs/vault.md).)

**Turn it on** (an administrator):

1. Turn on **Access from anywhere**. Bitwarden's apps reach the vault over the internet.
2. In **Settings → Passwords**, turn on **Password vault**. Its address appears after a few seconds.
3. In **People**, click each person who wants a vault, yourself included, turn on **Passwords**
   beside their name, and enter the email address they'll sign in to Bitwarden with. Nothing is ever sent
   to it, so any address they recognize will do.

**Make your vault:** click **Passwords** in the sidebar. It shows the server address and the email
address you were given. Click **Make your account**, and in the web vault that opens, enter that
address and choose a master password nobody else knows. Nobody can reset it, Uncloud included.
Then in Bitwarden's app ([bitwarden.com/download](https://bitwarden.com/download/)), choose
**Self-hosted**, enter the server address, and sign in.

**If you forget your master password**, only emergency access gets you back in, so set it up first:
in the web vault, **Settings → Emergency access**, add somebody you trust who has Passwords too,
with **Takeover** access and a wait. If you forget it, they ask for access, and once the wait is
over they can set a new master password for you.

**Import your passwords:** export them from the password manager or browser you use now, then in
the web vault, **Tools → Import data**, choose where they came from, and bring the file in. Bitwarden
reads the exports of most password managers and browsers. Attachments usually stay behind, and
shared folders arrive as ordinary folders. An export file holds every password in plain text: delete
it once the import is done.

**Shared logins**, like the Wi-Fi, go in a Bitwarden organization, which only administrators can
make. An administrator's **Passwords** page walks through it, and says who's waiting to be
confirmed into it.

**Turning Passwords off** for somebody under **People** signs them out of Bitwarden everywhere and
keeps their vault; blocking their sign-in to Uncloud does the same. **Delete vault** appears once
it's off, and asks twice. Deleting a person asks separately whether their vault goes too.

The apps keep a copy of the vault, so passwords still fill in while the host is asleep; new ones
are saved once it's back. The offsite backup includes the vault.

## Keeping your files safe

**Uncloud on its own is not a backup.** It keeps one copy of everything, on one drive. If that drive fails
or the computer is stolen, the files are gone. Syncing a laptop doesn't protect you either,
because a deletion syncs just like a new file does.

Before you rely on Uncloud:

- **On a Mac, turn on Time Machine** with a second drive, and make sure it includes the folder you
  chose in step 4.
- Or use a backup tool or service that keeps **older versions** of files, not just a mirror, so
  you can get back something that was deleted weeks ago.
- To keep the accounts as well as the files, also back up
  `/Library/Application Support/Uncloud` (Time Machine does), or
  `~/Library/Application Support/Homebase` if you run Uncloud from Terminal.

**Offsite backup.** Uncloud Backup is optional: an encrypted copy of everyone's
files, kept offsite and updated every night, for a monthly or yearly price. In
**Settings → Backup**, choose how much storage you need and click **Continue to payment**, or
**Enter your code** if you paid on the website. Uncloud then shows a **recovery
kit**, a backup password and a recovery token, only once: click **Download kit** and keep it
away from the host, because it's the only way to get everything back if the host is lost. Once
backups run, everyone has **Backups** in the sidebar, where they pick a date and **Restore** their own
files; newer files aren't overwritten. To rebuild a lost host, set up a new one and choose **Use your
recovery kit** under **Backup** in Settings. The [design](docs/backup.md) says how it works and what's
still to come.

**Who can see what:**

- In Uncloud, each person's files are visible only to them, and to whoever they share something with:
  [files](#share-files-with-people-here) or [notes and lists](#share-notes-and-lists-with-people-here) with people
  here, or files by link. That includes the people who look
  after Uncloud: they manage accounts, but can't browse anyone else's files. They can give someone
  a new password, but that signs the person out, so they'd notice.
- Files you [share by link](#share-files-by-link) can be opened by anyone who has the link, without
  an account, and an Editor link lets them change your notes and pages. **Shared links** lists them,
  and **Stop sharing** ends one at once.
- On a Mac host set up with the app, nobody signed in to the Mac can look through anybody's files,
  you included. Uncloud runs in an account of its own, and everyone's files, the accounts and
  Uncloud's settings belong to that account. Finder and Terminal say you don't have permission.
  Uncloud itself runs from a copy only an administrator can change. The one way in is as an
  administrator of the Mac, deliberately, with an administrator's password (with `sudo`, say). So
  keep the Mac's administrator passwords to the people who look after it, as you would for any
  computer.
- If you run Uncloud from Terminal, or on Linux, it runs as you, and whoever signs in to the host
  as you can open every folder. The [technical reference](docs/technical.md#keeping-the-host-private)
  says how to give it an account of its own.
- With remote access on, passwords are what keep strangers out, so everyone should use a good one.
  Uncloud slows down anybody who keeps guessing.
- Files travel encrypted between your devices and the host, and aren't stored with any cloud
  company.

## Questions and problems

**I can't reach Uncloud.** Check that the host is on and awake. With the app, click the Uncloud icon in
the host's menu bar: it says whether Uncloud is running, and warns if the host could go to sleep
or stay off. Uncloud starts again by itself if it stops or gets stuck, and when the Mac restarts —
but if FileVault is on, only once somebody has signed in at the Mac after the restart, so a power
cut while everyone's away keeps it down until somebody does. From anywhere, **Settings → Overview**
lists what could stop it. From Terminal, check the window from step 2 is still open,
and start it again if the computer restarted.

**Uncloud opens on the host, but its address doesn't work.** On the host, open **Settings → Access from
anywhere**. If it shows **Approve in Tailscale**, click it and sign in. If the key expired, this
restores the same address.
[Turn off key expiry](#6-let-everyone-in) to keep it from happening again.

**macOS didn't ask for my password.** On some Macs, macOS won't show its password prompt to an app
in the menu bar, and answers as though it had been canceled. Uncloud then offers **Finish in
Terminal**: a Terminal window opens and asks for the same password there, and the Uncloud window
carries on by itself once it's done. What macOS answered is in the app's log,
`~/Library/Application Support/Uncloud/uncloud.log`.

**The host's menu says to update Uncloud.** After you update the app on the host, Uncloud itself
follows once an administrator's password is given: it runs from a copy only an administrator can
change, so nobody can swap in something that reads everyone's files. Choose **Update Uncloud…**.

**Adding files from the host's folders says the Uncloud app isn't open.** Uncloud's own account
can't read your folders, which is what keeps it private, so the app reads them for it. Open
Uncloud on the host, and leave **Open at Login** checked.

**Uncloud on the host still runs as me.** A host set up before Uncloud had an account of its own
asks once whether to move. To move later, click the Uncloud icon in the menu bar and choose **Keep Everyone's Files
Private…**. Accounts, files and synced computers carry on as they are. If everyone's files were in
your home folder, they move to `/Library/Application Support/Uncloud/Files`, which only Uncloud can
open.

**My laptop isn't syncing.** Click the Uncloud icon in the laptop's menu bar. It says whether it's up to
date, syncing, paused, or can't reach Uncloud. If it can't, check that the host is on, and that
the laptop can open Uncloud's address in a browser.

**macOS says Uncloud can't be opened.** Older downloads weren't signed by Apple. Download it again
from [Get the app](#get-the-app) and drag it onto Applications, replacing the old one.

**Dropbox showed me a code instead of sending me back.** That's expected when you aren't using
Uncloud on the computer it runs on — also when Uncloud is behind a proxy you set up, or answers on
an `https://` address with your own certificate. Uncloud can't be handed the sign-in directly in any
of those, so it asks Dropbox for a code instead. Copy it into the box Uncloud is showing and you're
connected; if you mistype it, paste it again.

**The external drive was unplugged.** Plug it back in and refresh. If it comes back under a new
name, choose the folder again under **Settings**.

**Computers says syncing is off.** The app has Syncthing built in. Run from Terminal,
Uncloud downloads its own copy when it starts; if the host was offline then, restart Uncloud once
it's back online.

**I want to change how Uncloud runs, or help build it.** See the
[technical reference](docs/technical.md). It covers configuration, running on a home network
without Tailscale, other remote-access options, how the privacy between accounts works, and
development.

---

The landing page for [uncloud.life](https://www.uncloud.life/) lives in [`landing/`](landing/README.md).
Inside the code, Uncloud is still called Homebase.

## License

This project is proprietary software. All rights reserved. See [LICENSE](LICENSE) for repository terms and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for third-party licenses. Product use is governed by the applicable product agreement.
