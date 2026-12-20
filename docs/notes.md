# Uncloud's notes and to-dos

Everybody writes notes, keeps them in notebooks, and sees the notes they brought from Evernote and Notion
beside them, in the browser and in the iPhone app. Everybody also keeps to-do lists, such as groceries or
jobs around the house, and sees on one page what's to be done on which day, whether it's in a list or in a
checklist in the middle of a note.

A note is a web page in the person's own folder, and so is a list. A notebook is a folder. There is no notes
database: notes sync to computers, go in the backup, come back from Trash and are shared by link because
they're files, and they open in any browser without Uncloud.

This document is the design, and all three of its parts are built: the engine, in `src/Homebase.Core/Notes`, with
[`/api/notes`](#the-api); the web app's Notes and To-dos, in `src/homebase-web/src` (`Notes.tsx`,
`Todos.tsx` and the editor in `pages`); and the iPhone app's Notes tab, in `src/Uncloud.iOS`.
[Still open](#still-open) lists what's left to settle, and [Phases](#phases) the
order it's built in. What pages already do, such as how they're shown and what a save keeps, is in
[technical.md](technical.md#notes-and-pages); this builds on it.

- [Decisions](#decisions)
- [The shape of it](#the-shape-of-it)
- [Notes](#notes): [notebooks](#notebooks), [making one](#making-a-note), [its name](#a-notes-name), [notes
  from Evernote and Notion](#notes-from-evernote-and-notion) and [moving and deleting](#moving-and-deleting)
- [Saving as it's typed](#saving-as-its-typed): [Trash](#what-goes-to-trash),
  [a save whose answer was lost](#a-save-whose-answer-was-lost),
  [a note that changed meanwhile](#a-note-that-changed-meanwhile) and
  [in the web app](#in-the-web-app)
- [Favorites](#favorites)
- [Pictures](#pictures)
- [Files](#files)
- [To-dos](#to-dos): [lists](#lists), [days](#days), [repeats](#repeats), [reminders](#reminders),
  [done](#done), [in order](#in-order), [from the To-dos page](#from-the-to-dos-page) and [while the note is open elsewhere](#while-the-note-is-open-elsewhere)
- [The index](#the-index)
- [Sharing](#sharing), [with people here](#sharing-with-people) too, and [everybody's own](#everybodys-own)
- [The API](#the-api), [the web app](#the-web-app) and [the iPhone app](#the-iphone-app)
- [What changes elsewhere](#what-changes-elsewhere), [Still open](#still-open) and [Phases](#phases)

## Decisions

| | Decided |
| --- | --- |
| What a note is | A page (an HTML file) in a **Notes** folder in My files. A notebook is a folder in it. Decided December 2026. |
| Saving | As it's typed, with no Save button. Decided December 2026. |
| Pictures | Notes can hold them, kept in a folder beside the note, as Evernote's imports keep theirs. Decided December 2026. |
| Evernote's and Notion's notes | Listed with the rest, their notebooks in the same menu. They keep an **Edit** button, because the first save changes their layout. Decided December 2026. |
| The Notes page | Layout 1B: a list beside the open note, with notebooks in a menu on the list's heading. Decided December 2026. |
| The To-dos page | Layout 2A: one page. To-dos with a day are by day, overdue ones under **Today** and marked with the day they were for; the lists are beside them, each with everything in it, a day or none. It's under Notes in the sidebar. Decided December 2026. |
| Checklists in notes | 3B: a line in a note's checklist is in To-dos only once it's given a day. Decided December 2026. |
| On the iPhone | 4C: the tabs are Files, Notes, Mail, Calendar and Chat, with Settings behind a gear on Files. The Notes tab switches between Notes and To-Dos at the top. Decided December 2026. |
| What a to-do has | Its words; a day, with a time and a repeat if it's given them; and a list, or none. No assigning to people. Decided December 2026. |
| Reminders | A to-do with a time reminds its person of it then, with nothing to set; one with only a day doesn't ([Reminders](#reminders)). Decided December 2026, in place of having none. |
| Favorite notes | 1B of the second drawings: **Favorites** in the notebook menu, with a star on the open note. Decided December 2026. |
| To-dos in no list | 2A: first among the lists, as **No list**. A new to-do is in none unless somebody chooses one. Decided December 2026. |
| Choosing a time and a repeat | 3A: in the same panel as the day. Decided December 2026. |
| The order of to-dos | 4A: whatever order somebody drags them into, those with a time too. Decided December 2026. |
| Many lists | 5A: each is a line that opens where it is. They can be dragged into order, and archived. Decided December 2026. |
| What's completed | Hidden, with a **Completed** button that shows it where it was. Decided December 2026. |
| Shared with me | 1A of the third drawings: **Shared with me** in the notebook menu, with how many are new on it and on **Notes** in the sidebar. What's shared is in **All notes** too, among the person's own, and can be a favorite. Decided December 2026. |
| Sharing with people here | 2A: everybody here is listed in **Share**, each with what they can do, and the link is one more line under them. Whole notebooks and to-do lists are shared the same way. Decided December 2026. |
| Renaming a notebook | With **Rename…** beside **Share…**, under **⋯** by the notebook's name. Decided December 2026. |
| Attached files | 1B and 1C of the fourth drawings, both: each is shown in the note's words, and all of them are listed at its foot. Any kind but a web page, up to 100 MB. Decided December 2026. |
| Attaching one | 2B: one button for pictures and files, which offers **From this computer** and **From My files**. Decided December 2026. |
| What a to-do list is | A page too, in a **To-dos** folder in My files, so a list is shared, synced and backed up as a note is. |
| Where the work is done | On the host: finding notes, reading them, searching them, gathering to-dos and changing one line of a page. Both apps draw their screens from one API. |
| Who has it | Everybody. There's nothing to connect and nobody else's server involved, so there's no switch under **People**. |
| Libraries | None new but [`marked`](https://github.com/markedjs/marked), which reads Markdown that's pasted, and on the host [Markdig](https://github.com/xoofx/markdig), which reads Markdown a [connected app](connected-apps.md#notes) writes. |

The layouts, named as they were drawn, were chosen from drawn options on 2026-12-16, the second drawings' that
night and the third and fourth drawings' on 2026-12-18.

## The shape of it

```text
My files (users/<id>/)
  Notes/                                 notes with no notebook
    Boiler service.html
    Travel/                              a notebook
      Lisbon in March.html               a note
      Lisbon in March files/tram.jpg     its pictures, and what's attached to it
  To-dos/
    Groceries.html                       a list
  Evernote/Recipes/Pad thai.html         a notebook from Evernote
  Notion/Home/Trip.html                  and one from Notion
  .homebase/index.db                     what's in them all, made again from them whenever it's missing
         │
         ▼
  the notes engine (Homebase.Core/Notes)  ──▶  /api/notes  ──▶  the web app, the iPhone app
```

- **The files are what's kept.** The index only says what's in them, so that a list of thousands opens without
  reading thousands of files. Nothing is in it that isn't in a file.
- **A page is opened and saved where it is today**, through `/api/files/page`, or through a shared link's
  own routes. `/api/notes` adds what a page alone can't do: list, search, make, name, move, add a picture or a file,
  and gather and change to-dos.

## Notes

Every page in `Notes`, `Evernote` and `Notion` at the top of My files is a note, however deep it is. Pages
elsewhere are files like any other, and one becomes a note by being moved into one of the three. A page
Uncloud didn't write, such as one saved from the web, is listed too, to read: what can be changed is decided
as it is now, by where a page came from (`PageSource`).

A note is listed with its title, its first words, its notebook and its date:

- **Its title** is its first heading. A note with none goes by its first line, and one with nothing in it is
  **Untitled note**.
- **Its first words** are the text after the title, the first 200 characters or so. The lines Uncloud wrote
  at the top of an Evernote note, about its notebook, dates and tags, are left out.
- **Its date** is when it was last changed, which every page Uncloud wrote says in its head (`updated`, or
  `created`). The file's own date won't do: an Evernote note's is the day it was imported. A page that says
  nothing, as Notion's do, goes by its file's date.

Newest first, 200 at a time, for all notes or for one notebook. Searching looks through titles and everything
notes say, each word as typed or as the start of a longer one, as Mail's search does.

### Notebooks

A notebook is a folder directly in `Notes`, `Evernote` or `Notion`:

- with a note somewhere in it. Notes deeper down belong to the notebook at the top, so Notion's pages inside
  pages are in one notebook rather than a hundred;
- or, in `Notes`, with nothing in it yet, which is what **New notebook** makes.

A folder holding only files, such as a note's pictures, isn't one. Notes directly in `Notes`, in no
notebook, are under **All notes**. Those directly in `Evernote` or `Notion` are under a notebook of that
name. A web page that was attached to an Evernote note is the note's, and isn't one itself, wherever the note
is moved to ([Moving and deleting](#moving-and-deleting)).

**Renaming** a notebook renames its folder, with everything in it: links, comments and whoever it's shared with
follow. The name is the whole point, so one that's taken is refused, as is one where a note's pictures would go.
A page from Notion keeps what's under it in a folder of its own name, which is a notebook too. Renaming that
renames the page along with it, as one thing, or the page would lose what it shows from there and links to.
`Evernote` and `Notion` themselves keep their names, since that's where more from them is added. The apps save and
let go of whatever's open in the notebook first, as they do to move a note, and open it again where it is then.
Only its owner can rename a notebook, or delete one, which is deleting a folder in My files.

New notes can go into any notebook, Evernote's and Notion's too: an import never overwrites what's there.

### Making a note

Uncloud can save over a page today but not make one. `POST /api/notes` writes a new page into a notebook,
with the same head, style and policy a saved page has, and never over anything. The `Notes` folder is made
with the first one.

The apps call it when somebody types the first character, not when they press **New note**, so pressing it and
changing one's mind leaves nothing behind.

### A note's name

A note's file is named for its title, made safe for every computer it may sync to and at most 180 bytes
long, as Evernote's are. A name already taken gets a number (`Lisbon 2.html`).
Two kinds of name count as taken that aren't quite: one that differs only in capitals, since it would be the
same file on a Mac it syncs to, and one whose pictures' folder would be somebody else's. With a notebook
called `Tax files`, a note titled "Tax" is `Tax 2.html`.

The title is typed after the note is made, and changed later. Renaming the file with every letter would have
every computer it syncs to renaming it too, and shared links and open tabs chasing it. So saving never
renames. The apps ask for it (`POST /api/notes/name`) when somebody leaves a note they've changed, and then
the host:

1. reads the title from the page as it is now;
2. renames the page and its pictures' folder together, writes the pictures' new addresses into the page, and
   has shared links and comments follow. If any step fails, the ones before it are undone.

Only names Uncloud chose are changed. A page it names says so in its head (`filename`, the name it was
given). Once somebody renames the file in My files the two differ, and the name is theirs from then on.
Notes from Evernote and Notion don't have it, so they keep the names they arrived with.

Not when they leave one they only looked at: it may be open somewhere else, with a new title being typed, and
would be renamed under that editor.

If the app is closed before it asks, the file keeps its old name until the next time the note is changed and
left. The list shows the title, not the file's name, so this only shows in My files.

### Notes from Evernote and Notion

They're listed as they are, from the folders their imports land in. Nothing is moved or converted.

They open to read, with **Edit**, which says what won't be kept. The first change after that makes them pages
in Uncloud's own layout. From then on they're notes like any other, and typing in them saves. Until
then, their checklists can't hold days, so nothing in them is in To-dos.

### Moving and deleting

- **Moving a note** to another notebook takes its pictures' folder with it. A name taken there becomes the
  next free one, for both.
- **Deleting** puts the note and its pictures in Trash, where they can be put back for 30 days.
- **What was attached in Evernote** is in the same folder, and can be anything, web pages included. It goes
  along too, however often the note is moved and once it's been changed here. A folder with web pages in it
  could also be a notebook somebody called `Tax files`, beside a note called `Tax`. It's the note's only if
  the note links into it, nothing in it is a note Uncloud brought in or saved, and the note wasn't made here,
  since no web page can be added to one. Otherwise it stays where it is, its pages are listed, and adding a
  picture to the note is refused until one of the two is renamed.
- A page from Notion keeps its pictures in a folder that holds the pages inside it too. Moving the page
  takes that folder along, pages and all. Deleting it leaves the folder when there are pages in it: somebody
  deleting one note hasn't asked to delete others.
- Shared links and comments follow a move and go with a delete, as for any file.

## Saving as it's typed

The editor sends the whole note a moment after somebody stops typing, and at least every few seconds while
they don't. It sends one save at a time and starts the next from the version the last one answered with. Two
rules of today's saves have to fit with that: every save puts the version before it in Trash, at most once
every ten minutes, and a save from a version that's since changed is refused.

What makes them fit is the **sitting**: one editor, open on one note, from opening it to leaving it. The
editor makes up an id for it and sends it with each save, and numbers its saves. The host remembers, for
each page saved lately, the versions it wrote and who for. That's kept in memory only. When it's lost, as
when Uncloud restarts, a save is treated as the first of a new sitting, and nothing worse.

### What goes to Trash

Ten minutes apart, an afternoon's writing would be two dozen copies of one note in Trash. Instead:

- The version from before a sitting goes to Trash with the sitting's first save: what the note said before
  somebody started on it, whether that came from them, from a laptop or from an import.
- During a sitting, the version being replaced is one the same typing made moments ago. One an hour is kept.
- Never more than one in ten minutes, as now.

A save without a sitting, such as from the page editor as it is today, keeps the rule it has.

### A save whose answer was lost

A phone sends a save, the host writes it, and the connection goes before the answer arrives. The editor
still has the old version's tag, so its next save would be refused for a change it made itself. With the
sitting, the host can see that the only versions since are that sitting's own, and takes it.

A late save is refused, though. If the editor gave up on a save and sent another, and the first then
arrives, its number is lower than one already written, so it doesn't undo what came after it. The very same
save sent again, as a phone can do by itself, is taken.

Making a note has the same problem, and the same answer: an editor that asks again for its sitting's note,
because it never heard that it was made, gets that one and not a second. What it sends is saved as any save
from the version the note was made as: one that arrives after a later try is refused (409), and a line
ticked in the meantime stays ticked.

### A note that changed meanwhile

Anything else is as it is today. A note changed by a laptop, by somebody else, or by the same person on
their phone isn't written over: the save is refused (412, `StalePageError`), and the editor offers to keep
what was typed as a copy beside it. With autosave, the editor meets this seconds after it happened rather
than an hour later, so less is at stake.

To meet it less often, an editor looks again at the note when its window comes back to the front, and every
so often while it's open. `GET /api/files/page` takes `If-None-Match` and answers 304 when nothing has
changed. If it has changed and nothing is waiting to be saved, the editor shows the new version.

The exception is a to-do ticked elsewhere, which [isn't a conflict](#while-the-note-is-open-elsewhere).

Nor is a page that's a different version and says the same. A save that's refused has the editor read the page
again, and if it says what the editor started from, or something the editor sent, nobody else has changed it:
Uncloud restarted, say, and forgot whose the last save was. The editor goes on from that version without asking.

### In the web app

`pages/sitting.ts` is the sitting, apart from anything that draws it, since what's typed has to be saved whether
or not anybody is still looking.

- It saves 0.8 seconds after the last key, and every 4 while somebody goes on typing. A save that fails is tried
  again after 2 seconds, then less and less often, up to every 30, and as soon as the browser says there's a
  connection. After the second try the note says it isn't saved, and why.
- The version it goes on from changes only with an answer. When a save's answer is lost, or says `merged` and the
  page can't be read again, the next save is from the version before, with the next number, and the host sorts out
  the rest as above.
- What was changed elsewhere is brought into the page line by line (`pages/merge.ts`), so the cursor stays where it
  is and what was typed while it was being read stays too.
- **Going to another note, or another page**, saves what isn't and goes on trying. Coming back before it's saved
  finds it as it was typed.
- **Closing the tab** with something unsaved asks first, and sends it. Short notes are sent so that they arrive
  even if the tab is gone.
- **Signing out** saves everything first, and asks if it can't. When a session ends by itself, what was typed stays
  in the window, in memory only, and is saved once the same person signs in there again. Nobody else who does sees
  it. Another tab can sign somebody else in under this one, since they share a cookie, so each request says who
  it's for (`X-Homebase-User`), and the host answers `401` if that isn't who's signed in. An answer that comes
  after somebody else has signed in isn't acted on until whoever it's for is back.
- **Left without choosing**, a note that changed elsewhere is kept as a copy beside it, and one that was deleted or
  renamed as a new note. It goes on trying until it is.
- **A page that isn't a note**, in My files or through a link, has nowhere to be kept once it's gone. What was typed
  stays in the window, and the top of every page offers **Download draft** and **Discard draft**. Through a link
  that's so when the page is renamed too: which page it is now isn't guessed, since a link can share several and the
  one that's left may be another.

## Pictures

A note's pictures are in a folder beside it named for it, `Lisbon in March files/`, which is where Evernote's
imports put theirs and what a shared page is already allowed to show from (`PageSource.Companions`).

`POST /api/notes/pictures` takes one picture as the request's body, up to 50 MB:

- **JPEG, PNG, GIF, WebP, AVIF and HEIC.** What it is is read from the file itself, not from its name or
  what the browser says. Anything else is refused, SVG included, which can carry scripts.
- It arrives as an upload does, out of sight in `.homebase/uploads`, with the same limit on how many arrive
  at once and the same checks on the drive's room as it fills. It's moved beside the note only once it's
  whole, and the answer comes after that.
- The app shows it where it's going while it arrives, beside the page rather than in it, so a save meanwhile never
  names a picture that isn't there. One that can't be added says why there, with **Try again**.
- The answer is the address to put in the page, such as `Lisbon%20in%20March%20files/tram.jpg`. The picture
  is in the note once the editor saves it.
- The app gives each picture an id, the same each time it's sent (`uploadId`), so one whose answer was lost isn't added
  twice. The host remembers them as it does sittings, in memory, so one sent again after a restart can be. The spare
  is only a file beside the note.
- A picture from an iPhone (HEIC) is kept as it is and shown as a JPEG where the browser can't draw it, as
  in My files.

Taking a picture out of a note leaves its file, so undoing brings it back ([Still open](#still-open)).

## Files

A file attached to a note is kept in the same folder as its pictures, and in the page it's an ordinary link:

```html
<p>Print <a href="Lisbon%20in%20March%20files/Boarding%20passes.pdf">Boarding passes.pdf</a> twice.</p>
```

So it's there wherever the page is opened, goes where the note goes, and needs nothing kept anywhere else. What
was attached to a note in Evernote is written the same way, and is shown the same way.

`POST /api/notes/files` takes one, as `/pictures` takes a picture, up to 100 MB as Chat does:

- **Any kind but a web page**, under the name it came with. A web page beside a note could be a note in a
  notebook called `Tax files` ([Moving and deleting](#moving-and-deleting)), and a note is never to go missing
  for having been taken for an attachment. Saying to compress it first is the way round.
- **From My files** (`from`, on either route) it's copied, always out of the files of whoever's asking, so the note has
  its own whatever becomes of the other. Into somebody else's note, it's a copy in theirs.
- How large each is comes with the page, as `files`, for those that are there (`AttachedTo`).
- Who can download one is as it was: whoever's it is, and an Editor. A Viewer opens the kinds that are shown.

In the editor it's one thing in the words (`file` in `schema.ts`), known by where it leads: straight into a folder
beside the page whose name ends in ` files` (`attachedName`). While it uploads it's shown where it's going, ahead of
anything typed on from there, with **Cancel**. One added in the title goes under it. Copied into another note, it's
only its name, since its address means nothing there.

## Favorites

A favorite says so in its head, as it says when it was made and changed:

```html
<meta name="favorite" content="yes">
```

So it goes with the note wherever the note goes, syncs and is backed up with it, and needs nothing kept anywhere
else. It's apart from a favorite in My files, which the host keeps for files of any kind
([technical.md](technical.md#whats-built)). Making a note one isn't a change to it. It keeps the date it's listed by, and its file's, which is what a
page from Notion goes by; and an editor it's open in goes on saving from the version it has, since nothing it
holds is different. A copy kept beside a note isn't one because the note is.

A page that isn't Uncloud's, Evernote's or Notion's is listed but never written in, so it can't be one.

## To-dos

A to-do is a checklist line in a page. In the file, with its day:

```html
<li class="task" data-day="2026-12-18"><input type="checkbox" disabled> <p>Book flights</p></li>
```

and once it's done:

```html
<li class="task" data-day="2026-12-18" data-done="2026-12-16T17:42:05Z"><input type="checkbox" disabled checked> <p>Book flights</p></li>
```

It's the line a checklist has today, with two more attributes. They're attributes, not words, so the day
can't be typed over or left behind by a bad edit, and a reader that doesn't know of them shows the line as
before. The page's own stylesheet shows the day at the end of the line, in any browser.

A line with a day can say four more things:

```html
<li class="task" data-day="2026-12-16" data-time="19:00" data-repeat="FREQ=WEEKLY;BYDAY=WE" data-order="2026-12-16/2048">
```

- `data-time` is when on that day, which is shown, and when its person is [reminded of it](#reminders).
- `data-repeat` is [how it comes back](#repeats).
- `data-turn` is the day its repeat has it on, when [only this one](#moving-only-one) has been moved to another.
- `data-order` is [where somebody put it](#in-order) among the rest for a day.

The editor sends the same on its `<li>`, beside `data-checked`. The host checks them as it checks everything
(`PageMarkup`): each has to be what it should be, such as a real date, or the save is refused. Where they mean
nothing they're left out: `data-done` on a line that isn't ticked, the four on one with no day, `data-turn` on one that doesn't repeat, and any of them
on a line that isn't a checklist's.

### Lists

A list is a page in `To-dos`, holding a checklist. Its name is its file's name, so renaming a list is
renaming the file and the two can't disagree. `To-dos` is a folder of its own, beside `Notes` rather than in
it, so a list is never mistaken for a note or a notebook.

Where a page is says what its lines are. In `To-dos` every line is a to-do, with a day or without. In a note
only a line with a day is (3B). A list moved into `Notes` becomes a note, and its undated lines leave
To-dos.

A to-do added without saying which list goes into one called `To-dos`, made if it isn't there. To whoever added it,
it's in no list: the API says that one is (`noList`), and the apps call it **No list**. It can't be archived, and no
other list can be given its name.

Lists are in the order somebody has dragged them into, with new ones last, or by name before anybody has. A list
says where it is in its head, as a number (`<meta name="place" content="3">`), so it keeps its place under
another name.

**Archiving** a list says so in its head too (`<meta name="archived" content="yes">`). Nothing in it is in To-dos
then, with a day or without, nor among what's completed, and nothing can be added or moved to it. Otherwise it's
the page it was, where it was: links to it still work, and it's still in My files. Put back, everything in it is
as it was.

### Days

A day is a date with no time and no time zone: the 18th is the 18th wherever its owner is. The host only
stores and sorts them. What's today, tomorrow or overdue is worked out by the app, which knows where the
person is.

A time is a time of day on that day, and no more than that: 15:00 is three in the afternoon wherever its owner is.

### Repeats

How a to-do comes back is written as calendars write it (RFC 5545), in the few forms `RepeatRule` knows, and always
one way, so that two that say the same are the same:

| | |
| --- | --- |
| `FREQ=DAILY;INTERVAL=3` | Every three days. |
| `FREQ=WEEKLY;INTERVAL=2;BYDAY=WE,FR` | Every other week on those days, with weeks counted from a Monday. |
| `FREQ=MONTHLY;BYMONTHDAY=31` | Every month on that date, or on its last day in a month without it, and on the 31st again after. |
| `FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=16` | Every year. |
| `…;UNTIL=20270316` | Any of them, with a last day. |

There's one of it at a time. **Ticked, it comes back**: the line is done, as any is, and no longer says it repeats;
and another is put after it for the next day, saying everything it did. The next day is the first after the one it
was for that hasn't come yet, so one that was missed for a week is there once and not seven times. Put back, the one
that was ticked is one more to do this once, and the next is still there.

What day it is, only the app knows. It says so (`today`) with a tick, and with every save of a page, since a line
can be ticked in the editor too. There, the editor only ticks it, and the host brings it back as it saves the page
(`TaskLines.Settle`). The answer says the page isn't quite what was sent (`merged`), so the editor reads it again, as
it does when a line is ticked elsewhere, and the next one is there under the one that was ticked. An app that
doesn't say what day it is gets the next day after the one the line was for.

**Skipping** one gives it its next day, which a to-do says (`next`).

#### Moving only one

Rent is due on the 23rd of every month, and this month it's to be paid on the 21st:

```html
<li class="task" data-day="2026-12-21" data-repeat="FREQ=MONTHLY;BYMONTHDAY=23" data-turn="2026-12-23">
```

It's for the 21st, and it's still December's: `data-turn` is the day its repeat has it on. What comes next is counted from
that and not from the day it was moved to, so whenever it's ticked, January's is on the 23rd. Counted from the 21st, one
ticked that day would be back two days later. The next one has no turn of its own to say, being on its own day.

In the panel for choosing when, another day for one that repeats is for **Just this one**, until somebody presses **All of
them**. Then its repeat follows the day, as a new to-do's does (every month on the 21st), and it has no turn to say. It isn't
asked about one on several days of the week, such as every weekday, or on the 31st in a shorter month: another day for one of
those says nothing of the rest, so it's only that one that moves. Changing how it repeats changes it from its turn on.

Dragging one to another day moves only that one. So does anything that gives it another day and says nothing more, such as an
older app, where its repeat stays on the same days; unless the day is a later one that its repeat has it on anyway, as when it's
skipped. The time is the line's, so the next has it too.

An editor says it can keep turns with `supportsTaskTurns`. From one that doesn't, the host puts back those of the lines
that are for the day they were (`TaskLines.KeepTurns`).

### Reminders

A to-do with a time reminds its person of it at that time, as an event of Uncloud's own does
([calendar.md](calendar.md#reminders)) and in the same places: a card over whatever page of the web app is open, the
browser's own notification when Uncloud is behind something else, and a notification on the iPhone. There's nothing
to set, and everybody has them, with Calendar or without.

- **It's of the time on the clock** where the person is: 15:00 is three in the afternoon wherever they've gone.
- **It's there from then until it's done, it's been seen, or its day is over.** Seen in one place, it's gone from the
  rest. What's left over is under **Today** the next day, as it was, and isn't told of again.
- **Given another time, it's told of again then.** One that repeats comes back with its time, and so with its reminder.
- **None for what had gone by** when it was given its time: whoever did that knows of it. The page doesn't say when that
  was, so the index keeps the date its page had when the to-do was first read with that time. Reworded, it's another
  to-do to the index, so one whose time has gone by isn't told of again for that.
- **What's in an archived list** tells nobody.
- **What's in a list that's shared** reminds only whoever's list it is, whoever put it there.

The host works out when each is due (`TodoReminders.cs`). What's been seen is in the account's index
(`todo_reminders`), beside the to-dos rather than in their pages, so seeing one is no change to a page that may be open
or on its way to another computer. A to-do whose list is renamed, or that's moved to another, has
another id, and takes over what was kept of the one that said the same and has gone, so one that's been seen still has
been. Two that say the same at once are each seen for themselves. An index that's made again forgets it all, and then a
page changed since the time went by has nothing more to say.

### Done

Ticking a to-do in To-dos writes when it was done (`data-done`). Ticking one in the editor does too. The page shows
what's still to do, and whatever somebody has ticked since they opened it, so a mistake can be undone where it was
made. **Completed** shows the rest where it was: in its list, and, for what had a day, after the days too, by the day
it was done, the last first. One ticked with no time, such as in a page written before this, is at the end.

Nothing clears ticked lines away. They stay in the list's page, as they do in a note. So does each time one that
repeats was done.

### In order

A list has its to-dos in the order they are on its page, and putting one somewhere else there moves its line, with any
lines under it. One with a day keeps it, and is where it was among that day's.

A day's can be in any number of pages, so each says where it is among them: `data-order="2026-12-16/2048"`, the day it
was put in order for, and a number that's more than the one before it. Moving one writes only that line where there's
room between its neighbors, which there is many times over, and otherwise numbers all of that day's. It's for that
day alone:

- **What nobody has put anywhere** is at the end, or, with a time, ahead of the first with a later one.
- **What's left over** is under **Today** ahead of the rest, the longest left first, in the order it last had, until
  somebody puts it somewhere among them. It's still for the day it was for.
- **Given another day** some other way than by dragging it there, it's new there.

The host puts them in order (`TodoOrder`), knowing what day it is from `today`, and the apps show them as they come.

### From the To-dos page

| | In a list | In a note |
| --- | --- | --- |
| Tick, untick | Yes | Yes |
| Give it a day, a time or a repeat, change them | Yes | Yes |
| Move [only one](#moving-only-one) of those that repeat | Yes | Yes |
| Put it in order for its day, or on another | Yes | Yes |
| Take its day away | Goes to the list's card | Leaves To-dos, and stays in the note |
| Change its words, move it to another list, delete it | Yes | No: it opens the note |

Lines under a to-do stay where they are when it's moved or deleted.

Each changes that one line of the file and nothing else, byte for byte. If the file changed under it, such
as by a laptop sending a newer one, the host reads it again and makes the change there.

These aren't kept in Trash, being one line and easily put back, except deleting a to-do or changing its
words, which keeps the page from before by the ten-minute rule. They don't change the note's date either:
ticking **Renew passport** doesn't bring "Lisbon in March" to the top of the notes.

**Which line.** A to-do's id is made from its page and its words. So it survives lines being added and moved
around it, being ticked and being given another day, and isn't written into the page, where copying a line
would copy it. Changing its words changes its id, so a tick for a line that has since been reworded is *not
found*, and the app reads the list again, rather than ticking something else.

Where several lines of a page say the same, such as two that say "Buy milk", the id is also which of how
many it is, and its day. When one of them is deleted or moves to another day, the ids of all of them change:
a tick for one that's gone finds nothing, and never the one that's left.

### While the note is open elsewhere

"Lisbon in March" is open on a laptop, half a sentence typed, and **Renew passport** is ticked on a phone.
The tick changes the file, so by today's rule the laptop's next save would be refused, for something nobody
would call a conflict.

The host remembers the changes it made to single lines, beside the versions in [a
sitting](#saving-as-its-typed). When a save arrives from a version and everything since is either such a
change or the same sitting's own saves, the host makes those changes to what arrived and saves that. The
answer says it did (`merged`), and the editor reads the note again before its next save, to show the tick
and to have it in what it sends.

- The line is found by its words, as an id finds it, and by its day where several say the same. If it was
  being reworded at that moment, a tick or a day still reaches it, by its place, but only where every other
  line says what it did. Otherwise it could be another line that took its place.
- If the line is gone from what was typed, the typing wins. So it does when a line was deleted, reworded or moved in
  To-dos while somebody was typing in it.
- A to-do added to a list from To-dos while the list is open somewhere is merged the same way, at the end.
- Anything else since, and the save is refused as before.

It's only for saves that name a sitting. An editor that doesn't know to read `merged` would go on from a
page without the tick, and take it off again with its next save.

## The index

Opening Notes can't mean reading every note: several thousand from Evernote are hundreds of megabytes. And
nobody tells Uncloud when a file changes, since files also arrive from Syncthing, from a restore, from an
import and from My files. So the index is checked against the folder each time it's used:

1. The four folders are walked, looking at each file's size and time and opening none. Hidden names and
   links are left out, as in browsing, and a folder that goes missing partway is passed over.
2. A page that's new, or whose size or time isn't what it was when it was last read, is read. One that's
   gone is dropped.
3. The answer comes from the index.

Any difference counts, not only a later time, so an older version put back from a backup is read again. A page
changed less than a second before it was read is read once more, since a drive may not tell two changes that
close apart.

The first time, everything is new. The host reads for about a second and a half, answers with what it has,
and reads on in the background. Notes it hasn't reached are in the list by their file's name and date, and
the answer says how many are left (`reading`), for the app to ask again.

Measured in December 2026 on a Mac, with 5,000 made-up Evernote notes (176 MB): the first answer came in 1.6
seconds and everything had been read in 9 or 10. From then on a list, a search, the to-dos or a tick each
took about 25 milliseconds. The index was 107 MB, which counts towards the person's storage, as the rest of
`index.db` does.

It's in `.homebase/index.db`, the account's rebuildable cache, which is left out of backups and of synced
folders:

```sql
note_pages(id, path, area, notebook, size, changed,    -- the file, as it was when last seen
           conflict, read_by, read_at,                 -- read_by: the version of the reader that read it,
           title, words, dated, kind,                  -- 0 for not yet; a newer Uncloud reads again
           attached,                                   -- a web page attached to a note, so no note itself
           favorite, archived, place)                  -- what its head says of it
note_todos(page, line, id, words, done, done_at, day,  -- every checklist line of a list, and those of a
           time, repeat, turn, placed)                 -- note that have a day
note_search(title, words)                              -- what to find a note by, with no copy of its words
```

Throwing it away costs the time to read everything again, and loses nothing. One made by an older Uncloud is given
the columns it hasn't got, and everything is read again.

A page that can't be opened just then, such as on a drive that's slow to wake, keeps what was known of it
and is tried again after half a minute. A page over 8 MB, which can't be opened here, is listed by its
file's name. A copy Syncthing made of a file changed in two places (`Soup.sync-conflict-….html`) is listed,
marked as one, so nobody's words are out of sight. Its dated lines aren't gathered, or each would be in
To-dos twice.

## Sharing

A note, a notebook or a list is shared [with people here](#sharing-with-people), each with what they can do, and
by link with anybody. By link it's shared as any file or folder is, and the link's level says what the people with
it can do.

- **Editor** types in a note or a list through the link, and it saves as it's typed, as its owner's does,
  with [sittings](#saving-as-its-typed) and merged ticks. So Groceries can be shared with somebody who has
  no account, who ticks things off in the shop while its owner sees them go in To-dos.
- **Viewer** and **Commenter** see it, with its days and pictures, and change nothing.
- **Making notes, adding pictures, naming, moving and deleting** are the owner's, and aren't there through a
  link. Editors "edit pages only", as decided for links.
- The lists and notes the API gives say whether a link reaches them (`shared`), for the mark on Groceries'
  card.

### Sharing with people

Somebody shares a note, a notebook or a to-do list with another person here, who then has it among their own. It
stays where it is, in its owner's files, and is read and changed there: there's one of it, and what it takes is its
owner's room.

| | Viewer | Commenter | Editor |
| --- | --- | --- | --- |
| A note | reads it | and comments on it, under their own name | and types in it, adds pictures, and downloads it |
| A notebook | reads what's in it, now and later | and comments on any of it | and changes any of it, and makes notes in it |
| A to-do list | sees what's in it, in their To-dos | | and ticks, adds, changes, moves and deletes |

- **Moving, deleting and renaming** what's shared, and sharing it on, stay its owner's. A note's file is still named
  for its title when an Editor leaves it, as when its owner does.
- **A note reached both ways**, by itself and with its notebook, is listed once, and whoever has it can do the more
  of the two.
- **With a note comes what's its own**: its pictures and what's attached to it, for an Editor of the note to download.
  Anything else in a notebook that's shared is had as the notebook is, so an Editor of one note in a notebook that's
  only to look at downloads nothing else from there.
- **Which folder is a note's own** is never taken from what somebody else may have typed. Its `… files` folder is, with no
  web pages in it. One that's only its own because the note links into it, as Notion's pages have theirs, has to be known
  for that (`note_folders`) from when its owner first shared the note, or else the page has to be as it was brought in,
  which its head says. Otherwise an Editor could have any folder of its owner's by linking to it and calling the note what
  it's called. Nor does such a folder go along to a new name that an Editor gives the note. Giving somebody more or less of
  a note settles nothing again; stopping sharing it with everybody and sharing it anew does, by what it links to then.
- **What a note links to** isn't shared by that. It's offered to be, and its links lead to what whoever's reading has of it
  ([below](#what-a-note-links-to)).
- **A favorite**, a list that's put away and where a list is among the others are whoever's they are and nobody
  else's. Of one's own they're said in the page. Of somebody else's they can't be, so they're kept with the accounts
  (`note_marks`).
- **Shared from My files**, any of these is in their **Shared with me** there too, and an Editor of a notebook can do in it what
  one of any folder can ([technical.md](technical.md#whats-built)).
- **What's new** is marked until it's looked at: a note once it's opened, a notebook once it's listed or any note in it is
  opened, with every note in it marked until then, so that what the number is of can be found among them all; and a list
  once it's open. Being given more or less of something doesn't make it new again.
- **Remove from Shared with me** stops it being shared with whoever says so. Its owner still has it, and can share
  it with them again.
- **A line with a day in somebody else's note** isn't in To-dos: only lists that are shared are.
- **To-dos in no list** can't be shared, being in none.
- **It goes with what it's of** when that's moved or renamed in Uncloud, and ends when it's deleted. Putting that
  back from Trash doesn't share it again. Moved out of Notes, it isn't there for anybody until it's back.
- **Somebody whose account is turned off** shares nothing, and isn't there to share with, until it's on again.
  Deleting them ends what they shared and what was shared with them.

**An address says nothing of where it is.** Somebody else's is known by `.shared/` and the share's id, which no
path in anybody's files can start with, since hidden names are refused:

```text
.shared/6b40865a….html                a note or a list shared by itself, whatever its owner comes to call it
.shared/6b40865a…                     a notebook
.shared/6b40865a…/Boiler.html         a note in it, by where it is in it
6b40865a….<id>                        a to-do in a shared list
```

`PersonNotes` (`src/Homebase.Core/Notes`) is the one place that turns an address into a page, for the person asking
and only for what they were given of it; everything past that is the owner's own `NotesService` and `LibraryService`,
as when they do it themselves. Notes and to-dos from several people are put in one order there, a page at a time, and
someone's that can't be read just then, such as on a drive that's been unplugged, are left out rather than taking
everybody else's with them. Where a note says pictures and files are, an app is given only those that are the note's
own or in the shared notebook (`ReachedPage.Holds`). Whoever asks says which list a to-do is in, and its owner's id for
it would find it in any of theirs, so it's looked up and has to be in that one. Nor does asking again for something given
once, such as a copy or a new note whose answer was lost, give it back when it's not shared any more. A to-do moved from one person's list to another's is put there as
though it had been typed there.

Who shares what with whom is in `homebase.db`, with the accounts:

```sql
note_shares(id, owner_id, person_id, path, kind,    -- note, notebook or list
            access, created_at, seen_at)            -- view, comment or edit
note_marks(person_id, owner_id, path, favorite, archived, place)
```

### What a note links to

A link in a note says where something is in the files of whoever wrote it: a path beside the note, as pages from Notion have,
or the address it opens at here, `https://<this Uncloud>/?note#<path>`, which is what connected apps give
([connected-apps.md](connected-apps.md)). In anybody else's files that's nothing, or something else. The user found so in
December 2026: a note written by an app linked to pages from Notion, the folder those were in was shared with the same
person, and none of the links opened for them.

- **A link leads to what its reader has.** The app asks `GET /api/files/link?page=&href=&notes=`, with the page as they know it
  and the link as it's written, and is told `{ place, path }`: a `note` to open in Notes, a `page`, a `file` or a `folder` among
  their files, each by the address they have for it; `beside` for what comes along with the note; or `web` when it's nobody's
  here. What isn't shared with them is `404`, and so is what isn't there, with whom to ask. `PageLinks` is the one place that
  reads what a link leads to, and `PersonFiles.Lead` says what somebody has it as.
- **A link gives nobody anything.** Whoever can change a note can type any link in it, so if linking to something shared it, an
  Editor could have any of its owner's files by guessing what one is called.
- **Sharing a note offers what it links to.** `GET /api/files/linked?path=` lists that, among its owner's own, and who has each.
  It returns up to 500 shareable targets in `linked`, with `truncated: true` when more were found. Each target has `withLink: true`
  when the note's public link can already open it as a companion. The sharing sheet says when the list is partial.
  **Share…** says what of it somebody with the note can't open, and one press shares that with them, to do as much with as they
  can with the note. From then on each is shared as anything is, and stopping sharing the note doesn't stop it. Only what the
  note itself links to is offered, and not what that goes on to link to. All of Notes, or of what came from Evernote or Notion,
  isn't, however it's linked to.
- **A link to a note can lead to those too**, from the note and nowhere else: the link still opens on the note, and what it
  shares doesn't list them (`share_links.linked`, [technical.md](technical.md#whats-built)). They're at the link's own level. A
  visitor's app asks `GET /api/shared/{token}/link?page=&href=`.
- Addresses with another host's name are the web's, and open as they're written. With a host from before link resolution, the
  app follows them as written too. When a host refuses a link or can't be reached, its reader is told; but a path to another page
  is followed even then, since the iPhone can show one that's been read before.

## Everybody's own

- Each person's notes are in their own folder, and every route works from the session's account, as My files
  does. What's somebody else's is reached only [as it was shared](#sharing-with-people).
- Pictures and notes count towards the person's storage, being files.
- Backups take them, and restore them, one at a time or all together. Computers sync them if the folder
  they're in is synced.
- Turning somebody off or deleting them does to their notes what it does to their files.

## The API

Under `/api/notes`, with the same rules as the rest: `X-Homebase-Request` on every change, problems in words
in `detail`, and nothing that isn't the caller's own or shared with them. Paths are in the caller's folder, as
`/api/files` has them, or [addresses](#sharing-with-people) of what's shared with them, which every route takes that
does something they may do to it. Any request to the API can say whose it is meant to be in `X-Homebase-User`, by their account's id, and is
answered `401` when somebody else is signed in.

| | |
| --- | --- |
| `GET /?notebook=&favorites=&q=&before=&limit=` | Notes, newest first, at most 500 (200 unless it says): `path`, `title`, `words`, `notebook`, `changed`, `kind` (`uncloud`, `evernote`, `notion` or `other`), `editable`, `shared`, `favorite`, and `conflict` for Syncthing's copies. With `favorites=true`, only those. With `people=true`, other people's too, with `owner`, `access`, `isNew`, and `leaves` for one that's shared by itself; and with `shared=true`, only theirs. An app that doesn't ask for them, as those from before couldn't, isn't given any, since it would take them for the person's own. `withPeople` says whether one of the person's own is shared with anybody here. `notebook` is a path from `/notebooks`, and `q` is searched for. `next` goes in `before` for the next page. `reading` is how many are still to be read. |
| `POST /` | `{ notebook, content, sitting, number }`: a new note, with what's typed so far. Answers with `path`, `etag` and `merged`. |
| `DELETE /?path=` | To Trash, with its pictures. |
| `POST /name?path=` | Names the file for its title ([A note's name](#a-notes-name)), answering with where it is now, changed or not, and its `etag`. |
| `POST /move?path=` | `{ notebook }`: to another notebook, or to none. |
| `POST /favorite?path=` | `{ favorite }`: whether it's [a favorite](#favorites). |
| `POST /files?path=&name=&uploadId=` | Any other file, the same way: answers with its address for the page and its size. `from=`, here and for a picture, copies one out of the person's own My files in place of a body. |
| `POST /pictures?path=&name=&uploadId=` | A picture, as the request body, kept beside the note. With an `uploadId`, a GUID, sending it again answers with the one that's there. Answers with its `src` for the page, and its `path`. |
| `GET`, `POST /notebooks` | Every notebook: `path`, `name`, `from` (`notes`, `evernote` or `notion`) and how many `notes`, with how many there are in all; and making one, `{ name }`. With `sharedNotebooks`, other people's; `anyShared`, whether anything in Notes is; and `others`, whether there's anybody here to share with. |
| `PATCH /notebooks?path=` | `{ name }`: [another name](#notebooks). Answers with the notebook as it is now. |
| `GET`, `PUT /people?path=` | Everybody else here, each with the `access` they have to a note, a notebook or a list, and to the `notebook` it's in; and giving one of them some, `{ person, access }`, or none with no `access`. |
| `GET /shared/new` | How many `notes` (and notebooks) and `lists` have been shared and not looked at, and how many `files` ([technical.md](technical.md#whats-built)). |
| `POST /shared/seen?path=`, `DELETE /shared?path=` | It's been looked at; and off the person's list. |
| `GET`, `PUT /shared/page?path=`, `POST /shared/page/copy?path=` | Somebody else's note, opened, saved and kept as a copy as one's own is at `/api/files/page`, with whether it's the person's `favorite`. |
| `GET /shared/page-file?page=&src=`, `GET /shared/download?path=` | A picture or a file it names, and the note itself. Only an Editor downloads: of the note, what's the note's own, and of its notebook, anything in it. |
| `GET`, `POST /shared/comments?path=`, and `/{id}/resolve` and `DELETE /{id}` | [Comments](technical.md#whats-built) on it, for a Commenter or an Editor. |
| `GET /todos?since=&today=` | Every to-do still to do, and those ticked since that moment, by day and [in order](#in-order), with the undated last; and the `lists` and those `archived`, each with `path`, `name`, `shared`, how many are `open`, and whether it's `noList`. With `people=true`, lists that are shared too, as with notes. A to-do has `id`, `text`, `done`, `doneAt`, `day`, `time`, `repeat`, the `next` day it would come back on, the `turn` it's for if it was moved by itself, the `path` of its page, which `line` of it that is, and `list` or `note` with that page's name. |
| `GET /todos/done?before=&limit=&list=&dated=` | What's been done, the last first, at most 500: all of it, what was in one list, or with `dated=true` what had a day. |
| `GET /reminders?zone=&days=` | What to [remind](#reminders) the person of, as for events: `{ now, reminders }`, each with its `todo`, when that is (`at`) and the list or note it's in (`where`, null for no list). Those whose time has come today, and those within the hour, or `days` ahead, up to 8, for the iPhone to have iOS say them. |
| `POST /reminders/seen` | `{ id, day, time }`: one has been seen, so nothing shows it again. |
| `POST /todos` | `{ text, day, time, repeat, list, adding }`: at the end of a list, or in none. `adding` is an id for this one to-do, the same each time it's sent: asked for again by somebody who never heard, it's answered with the one that was added. Remembered as sittings are. |
| `PATCH /todos/{id}` | `{ done, day, time, repeat, turn, text, list, today }`. What's said is changed, null included for a day, a time, a repeat and a turn, and the rest stays. A `turn` of null moves all of them; a `day` with none said moves [only this one](#moving-only-one). An empty `list` is none. Answers with it as it is now, whose id may be new. |
| `POST /todos/{id}/place` | `{ day, list, after, before, today }`: among the rest for a day, or, with no `day`, of a list, where it keeps the day it has. `after` and `before` are the id of one it goes beside. Answers as a change does. |
| `DELETE /todos/{id}` | Out of its list, leaving any lines under it there. Answers with `deleted` and `updatedIds`, a map from the previous IDs of surviving duplicates to their new IDs. `updatedIds` is null if the mapping is unavailable. |
| `POST /lists`, `PATCH`, `DELETE /lists?path=` | `{ name }`: making a list and renaming one; and deleting one, to Trash. |
| `GET /lists?path=` | What's still to do in one, archived or not. |
| `POST /lists/archive?path=`, `POST /lists/place?path=` | `{ archived }`: out of sight, or back. `{ after }`: after that list, or first. |

And on the routes pages already have, `/api/files/page` and `/api/shared/{token}/page`:

| | |
| --- | --- |
| `GET` with `If-None-Match` | 304 when the page is the version named. |
| `PUT` with `{ content, sitting, number, today }` | A save [as it's typed](#saving-as-its-typed). Answers with `etag`, and `merged` when changes to single lines were made to it, or one that repeats came back. Without a sitting, as it is today. |
| `POST …/copy` with `{ content, sitting }` | What was typed, kept as a page beside one that changed. The same sitting asking again to keep the same thing beside the same page, through the same link if it's through one, is told where it is, rather than given another. |

## The web app

**Notes** and **To-dos** are in the sidebar between the files and Mail, for everybody.

- **Notes** (1B): the list on the left, with its heading a menu: **All notes**, **Favorites**, the person's
  notebooks, then Evernote's and Notion's under their names, and **New notebook**. Where there's anybody else here,
  **Shared with me** is after **Favorites**, with how many are new, and other people's notebooks are after the
  person's own, each with whose it is. **⋯** beside the heading has **Share…** and **Rename…** for the notebook that's
  listed, or **Remove from Shared with me** for somebody else's. A favorite has a star in the list,
  and one beside **Share** over the open note makes it one. **Search notes** and **New note** are
  beside it. Each note shows its title, when, and its first words. The note is on the right.
- **The note**: the page editor, always editing for a note made here, with no Edit, Save or Cancel. Its bar
  gains a button for pictures, **Share**, and **More**: **Share…**, **Move to…**, **Download**, **Show in My
  files** and **Delete**. Each of those first saves the note, names its file and lets go of it, and the note is
  opened again wherever it is then. A link in it opens from a button beside it, or with ⌘ or Ctrl.
- **Somebody else's note** has their name in the list and over it, with **View only** for a Viewer. A Commenter reads
  it with the comments beside it, and an Editor has the same editor, comments too. **⋯** has **Download**, for an
  Editor, and **Remove from Shared with me**. When it stops being shared while it's being typed in, what was typed can
  be kept as a note of the person's own.
- **Share** (`ShareWith.tsx`, 2A) is the same for a note, a notebook and a list: a line for each person, which changes
  what they can do as it's chosen, and one for anybody with the link. My files keeps its own, which is for links only.
- **Everywhere a page opens**, it's the same editor: over My files and through a link too, a page saved here is
  always being edited and saves as it's typed. My files leaves the file's name alone. People with a link can comment
  on words in a page while they edit it.
- **A day on a checklist line**: a small calendar button on the line offers Today, Tomorrow, the end of the
  week and a month to pick from, with a time and a repeat under it, and what's chosen is shown as a chip after its
  words, in red once it's gone by. It stays open while things are chosen, and a press anywhere else is the end of it.
  The time is typed, however somebody writes one (`readTime` in `days.ts`): `10:15`, `1015`, `3:10p`, `15:10` or
  `noon`, with what it's read as beside it. On a clock with two halves, 1 to 6 alone are in the afternoon. One that
  can't be read is outlined in red and leaves the time there was, and Escape shuts it all without what's half typed.
  A schedule of somebody's own is every so many days, weeks on chosen days, months or years, with a last day if they
  like. With a day, or once a time is typed, it offers **No day** too. From Thursday the end of the week is as good as here, so it offers Monday instead.
- **Pictures and files**: pasted, dropped anywhere on the note, or chosen with the paperclip, from the computer or My
  files (`PickFiles.tsx`), and shown while they upload. Pressing a file opens it, in the words or at the foot of the
  note, where each can be downloaded too (`AttachedFiles.tsx`). What's dropped that's a picture is shown as one.
- **Markdown** that's pasted or dropped is shown as what it means (`pages/markdown.ts`): headings, lists, checklists,
  tables, quotes, code, bold and links. Only text that's plainly Markdown is read as it, so words with a star in them,
  and scripts with their hashes, go in as they are; and so does anything pasted without formatting (⇧⌘V) or into a
  block of code. An app that sends it in its own font as well, as code editors do, makes no difference. Links go to the
  web, email or a phone, since a path in it leads from somewhere else; a picture is a link to it, as none is fetched
  from the web; and markup written in it is shown as it's written.
- **Tables** (`pages/tables.ts`) are laid out by what's in them, each column with room for a few words at least, and
  scroll sideways where there isn't the room. They have the width of the whole note, where its words stay a width that's
  easy to read. Dragging the edge of a column makes it wider or narrower and leaves the others as they are, and pressing
  an edge twice has the table laid out by what's in it again. How wide each column was made is in the page, in the cells
  of the table's first row (`data-colwidth`), so it's the same everywhere the note is opened. On the iPhone they're shown
  as they were made, with nothing to drag.
- **The list** is put away by the button at the start of the note's bar, for the note to have its room, and stays away
  in that browser until it's pressed again. The line being read stays where it is. The list is back while something's
  being searched for.
- **Before there are any**: **New note**, **Add from Evernote** and **Add from Notion**.
- **To-dos** (2A): a line to add one, with when it's for and its list, above the days; and the lists beside them in
  one box, each a line with how many are in it that opens to them and a line to add to it (5A). What there is to say
  about one is on a line under it, the same in both: its time, how often it repeats, and the list or note it's from;
  or, in its list, its day. One with a day is under its day and in its list, and is the same one in both. The lists go
  under the days where there isn't room for them side by side, which goes by the page and not the window. With three lists or fewer they
  start open, and which are is remembered in the browser. What's typed at the foot of a list is added when it's left,
  as Enter does, since it would look like one that's in the list; Escape is the way to think better of it. The line at
  the top has an **Add** button while there's something in it. A to-do from a note shows the note's name, which
  opens it, and one in no list shows nothing. **Completed** and **New list** are at the top. A list's own menu has
  **Share…**, **Rename…**, **Show in My files**, **Archive** and **Delete**, and **Archived** is under the lists. A
  to-do in a list is reworded by clicking it. Its menu skips one that repeats, moves and deletes it, and gives it a
  day where there's no pointer to hover with. The buttons for those show on the to-do that's pointed at, and in a list
  they're over the end of the line under it, so they take no room from its words.
- **A list that's shared** is among the person's own with its owner's initial beside its name. A to-do by its day says
  whose list it's in. Only to look at, its boxes can't be ticked, and nothing in it has a handle or a menu. Its own menu
  has **Archive** and **Remove from my to-dos**. Dragged among the rest for a day, one goes around those that can't be
  moved.
- **Dragging** (`useDrag.ts`): a to-do by the handle beside it, under its day to anywhere among the days, or in its list
  to anywhere in the lists, and a list among the lists. The arrow keys on the handle do the same, and Escape lets go. Where there's no pointer,
  **Move up** and **Move down** are in the menu.
- **Changing to-dos** shows at once, and is sent one thing at a time in the order it was done, by the id each has
  by then (`todoStore.ts`), whatever page is open by the time it's sent. Renaming a list gives its to-dos other ids,
  and so does deleting one of several that say the same, so they're given theirs before the next thing is sent. Moving
  one of several can too, and then the others wait to be read again. What can't be done goes back to how it was and says
  why. New words that couldn't be saved are back in the field, and a to-do that couldn't be added stays with **Try
  again**, which adds it once even if it got there unheard. When the list it was for has gone, it's under **Unsaved
  to-dos**, with **Choose list…** to put it in another. New words for a to-do that was changed or deleted somewhere else
  are there too, to copy.
- **On a narrow window**, the list or the note, with a way back, as Chat has.

A page with saved table column widths likewise needs an editor that keeps them (`supportsColumnWidths` on a save).
The host refuses a full-page save from older editors when the page has those widths. An editor only offers resizing
once the host says it keeps them (on opening or saving the page), so an older host still accepts ordinary tables.

The editor keeps all that a line says of itself (`taskAttributes` in `schema.ts`). Any other that's made has to as
well, and says so with each save (`supportsTaskPlans`). One that doesn't, such as a page left open since before there were
times, can't save a page whose lines have a time, a repeat or an order, as that would drop them. The iPhone app's is this one.

## The iPhone app

- **Tabs**: Files, Notes, Mail, Calendar and Chat. Settings is behind a gear on Files (4C).
- **Notes** switches between **Notes** and **To-Dos** at the top. The notebook is chosen from the title, as
  on the web, which is also where **Favorites** and **Shared with Me** are and where a new one is made. A note is made
  a favorite by swiping it, or with the star over it when it's open. With a notebook listed, **•••** has **Share…** and
  **Rename…**, or **Remove from Shared with Me** for somebody else's. How much has been shared and not looked at is on the
  tab, and in [the number on the app's icon](ios.md#the-number-on-the-icon).
- **Sharing** is a sheet with everybody here, each with a menu, and the link under them, for a note, a notebook and a
  list alike. Comments are only on the web, so a Commenter reads a note in the app.
- **A note** has **Share** and, under **More**, **Move to…** and **Delete**. Over the keyboard are how the text
  looks, a checklist, a list, a picture from the camera or from Photos, **Undo** and a button to be done. When a
  checklist line is for is picked from the calendar button on it, in the app's own sheet. Ticking a line doesn't
  bring up the keyboard.
- **To-Dos** has the days, then the lists with **No List** first, then **Archived**. Holding a to-do moves it among
  those for its day, or of its list, and holding a list moves it among the lists; there's no menu on either, since that
  would be held for too. Another day is chosen with **Day**, swiped to. One that repeats is skipped by swiping it the
  other way. A list is archived by swiping it, and put back from **Archived**. **Show Completed** is under **•••**.
- **A new to-do** opens as a sheet: its words, Today, Tomorrow, Friday, No Day or a month, a time, a repeat and its
  list, which is none to begin with. Tapping one from a list opens the same sheet, to change any of it or delete it.
  Tapping one from a note opens the note. A list is a screen of its own, with a line to go on adding to it: what's
  typed there is added when the line or the screen is left, as on the web.
- **Reminders** are said by iOS, the app open or not, made on the phone as those of events are
  ([calendar.md](calendar.md#the-iphone-app)): the to-do's words, and its list. Tapping one opens To-Dos. iOS asks
  whether the app may the first time there's a to-do with a time still to come.
- **With a host that's older than all this,** which the app can tell by its not saying what's archived, the app offers
  only what that one keeps.
- **A page in My files** still opens in Quick Look.

**The editor is the web app's**, carried in the app and shown in a web view with the app's own bars around it, so
that one piece of code decides how a note is read, written and saved. `npm run build:phone` makes it from
`src/homebase-web/src/phone`, as a page, a script, styles and the licences of what's in them, into
`src/Uncloud.iOS/Uncloud/Editor`, which isn't in the repository. There's one web view for as long as somebody's
signed in (`NoteEditor.swift`): a note that's been left goes on being saved in it whatever else is on the screen.

- **It never has the session.** Its page is at an address of the app's own, `uncloud-note://app`, and it can load
  nothing else. What it asks of the host is asked by the app (`NoteParts`), as the app's session, and only for
  pages, pictures and notes (`noteMayAsk`). Links are opened by the app: another note in the same tab, a file in
  Quick Look, and anything on the web in Safari.
- **Pictures and files** are sent by the app, from the file. The editor has only a small picture to show meanwhile. The
  paperclip offers the camera, photos and **Choose Files**, which is the iPhone's own. What's attached opens in Quick
  Look, and in somebody else's note is asked for by the note's address for it (`sharedNoteFileRequest`).

**Nothing typed is lost to iOS,** which closes an app in the background whenever it likes. What's typed and isn't
saved is handed to the app as it's typed (`keeping.ts`), and kept on the phone until it is (`NoteDrafts.swift`),
with its sitting, the number of its last save and the page it started from. The next time the app is open it's
gone on from as the same sitting, so a save whose answer never came isn't taken for somebody else's, and a line
ticked elsewhere meanwhile goes in as [it would have](#while-the-note-is-open-elsewhere). If the note was
rewritten elsewhere, what was typed is kept as a copy beside it. A session that ends by itself leaves what was
typed for when they're back. Signing out tries to save it first, and asks before losing it.

**Away from the host** the app shows what it had: the notes listed, those opened before with their pictures, and
the to-dos. A note can be written in, or started, and is saved once the host is back. Ticking or adding a to-do
needs the host, and says so. What's still to do is [still open](#still-open).

## What changes elsewhere

- **[technical.md](technical.md#notes-and-pages)**: pages can be made, hold pictures and carry days;
  sittings and merged saves.
- **`PageMarkup` and `PageDocument`**: what a checklist line says of itself, and `filename`, `favorite`, `archived` and
  `place` in the head.
- **The page routes**, a person's own and a shared link's: `If-None-Match`, `sitting` and `number`.
- **The bin**: nothing. A version from a sitting is kept as any version of a page is.
- **[Connected apps](connected-apps.md#notes)**: an AI somebody lets can search, read and change their notes. A note it
  changed says so until that's put away.
- **Backups and synced folders**: nothing. Notes are files, and the index is in `.homebase`, which both
  leave out.

## Still open

1. **Pictures and files through an Editor link.** Somebody typing in a shared note can't add one, since links edit
   pages only. Allowing it would let anybody with the link put files in its owner's folder.
2. **Pictures and files no note has any more.** They stay in the note's folder. They could go to Trash when the note
   is next left, once nothing in it or in its kept versions mentions them.
3. **Earlier versions.** They're in Trash, under the note's name, among everything else deleted. A note's
   own **Earlier versions** would be easier to find, and would let Trash leave them out.
4. **A switch under People**, if an administrator should be able to turn Notes off for somebody, as Chat can
   be.
5. **Text and Markdown files** in `Notes`, which aren't listed. Notion's Markdown export is such files.
6. **Clearing away what's done.** A to-do done every day leaves a ticked line in its page every day.
7. **Hearing of changes at once.** An open note or To-dos page looks again when it comes to the front and
   every so often, not the moment something changes, as Mail, Chat and Calendar do with `/changes`.
8. **More of it offline** on the iPhone. A note is written in and saved later, but a to-do can't be ticked or
   added away from the host, and a note that was never opened there can't be read. A picture on its way when iOS
   closes the app isn't kept with what was typed, so one taken with the camera can be lost.
9. **Deleting a note puts two things in Trash**, the note and its pictures' folder, which are put back
   separately.
10. **The lines at the top of an Evernote note**, about its notebook, dates and tags, become ordinary text
    with its first save. They could be left out then, since the page's head keeps the dates and tags.
11. **A page renamed from somewhere else while it's open** says it's been deleted, moved or renamed, rather than
    going where it went. Renaming a notebook on the phone does that to one of its notes left open on a laptop.
    Somebody it's shared with isn't troubled by it, since their address for it stays the same.
12. **Comments in the iPhone app**, on one's own notes and on what's shared.
13. **Attaching out of My files on the iPhone**, which has only what its own Files app reaches.
14. **Telling somebody** that something's been shared with them, beyond the count they see when they next look.
15. **Later**: giving a to-do to somebody, and choosing how long before its time to be reminded of one.

## Phases

1. **The engine and API**: built, December 2026 (`src/Homebase.Core/Notes`, `LibraryService.Notes.cs`,
   `NotesEndpoints.cs`), with the two attributes, sittings, merged saves and 304s on the page routes. Tested
   in `Homebase.Tests`, including that the index is right after files change, move and vanish from outside
   and after it's thrown away; that a tick and a half-typed note are both kept, whichever is saved first;
   that a late save never undoes a newer one; that a failed rename leaves everything as it was; and that
   nobody reaches anybody else's notes.
2. **The web app**: Notes in the sidebar, the editor with autosave, pictures and days, and the same editor
   through Editor links, and To-dos under it: built, December 2026. Tested in `sitting.test.tsx`,
   `notes.test.tsx` and `pageView.test.tsx`, against a host that keeps versions, sittings and numbers as the
   real one does, and `todos.test.tsx`.
3. **The iPhone app**: the Notes tab, with To-Dos, and the web app's editor in it, and Settings behind a gear:
   built, December 2026. Tested in `phone.test.tsx`, for what's kept on the phone and gone on from, and
   `NotesTests.swift`. Tried in the simulator, and not yet on a phone.
4. **Favorites, times, repeats, order and archiving**: built, December 2026. Tested in `TodoPlansTests`, on the host
   and in the iPhone app's package, and in `todos.test.tsx`, `repeats.test.ts`, `sitting.test.tsx` and
   `phone.test.tsx`. The iPhone app's part was tried in the simulator, and not yet on a phone.
5. **Moving only one of those that repeat**: built, December 2026. Tested in `TodoPlansTests`, on the host and in the iPhone
   app's package, and in `todos.test.tsx`, `repeats.test.ts`, `sitting.test.tsx` and `phone.test.tsx`.
6. **Sharing with people here, and renaming notebooks**: built, December 2026. Tested in `NoteSharesTests`, with three
   people, and `NotesTests` on the host, in the iPhone app's package, and in `notes.test.tsx`, `todos.test.tsx` and
   `pageView.test.tsx`. Tried as two people in a browser and the simulator, and not yet on a phone.
7. **Later**: what's [still open](#still-open).
