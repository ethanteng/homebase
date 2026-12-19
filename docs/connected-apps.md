# Connected apps

Somebody can let Claude, or another AI, use some of what's theirs in Uncloud: search and read their mail, search, read
and change their notes, and search their files. They choose which of those it can use and how much of each, see what it
has looked for, read and changed, undo what it changed, and take it off whenever they like. It's off for everybody until
an administrator turns it on.

Built: the host, the web app, and the administrator's switch. Not built: the iPhone app's screen, what an app changed
shown on a note there, and an API for scripts, which could use the same pieces.

## Decisions

Made 2026-12-18:

- **The Model Context Protocol (MCP), not an API of Uncloud's own.** Claude and ChatGPT both speak it, and so do many
  others, so one door serves them all.
- **Mail can only be read.** There are two things an app can do with it: search it, and read a conversation.
- **Each person decides, for themselves and by account.** An administrator turns connecting apps on for the host, and
  sees who uses it, not which apps, nor what they read.
- **The apps are in My account**, not under Mail, since what they can read will grow past mail.
- **No limits by date or folder** for mail until somebody asks for them. The question somebody is asked is which accounts.

Made 2026-12-19, from drawn options:

- **Notes are one choice for all of them** (1A): an app may read them, or read and change them. There's no choosing
  notebook by notebook.
- **What an app changed is said on the note itself** (2B), and not only in the app's activity: who changed it and when,
  with **See changes**, **Undo**, and a cross to put the line away.
- **Files are by name, or by name and what's in them** (3B), with folders that can be left out. An app can find files, and
  can't open, change or add one.
- **An app connected before this gets none of it** until its person turns it on.
- **Uncloud doesn't ask before each change.** Claude has its own setting for that, and each change here can be undone.

## The shape of it

```
Claude ──HTTPS──▶ /mcp        search_mail, read_note, search_files, … (a key of its own)
   │              /oauth/token    trades a code, or its last key, for the next
   └─ browser ──▶ /connect    "What can Claude use?"                  (the person, signed in)
```

Claude asks from Anthropic's computers, not from the one somebody is sitting at, and only at port 443. So it needs
**Access from anywhere**, whose address is `https://<name>.ts.net`, and can't use a port of its own as Passwords does.
ChatGPT is the same. An app on somebody's own computer, such as Claude Code, can use any address that reaches the host:

```sh
claude mcp add --transport http uncloud https://<name>.ts.net/mcp
```

It reads Uncloud's own copy of mail ([mail.md](mail.md#keeping-a-copy)). It's never given a mail password, and never
reaches the provider. What it reads does leave the house, to whoever runs the app; the page that asks says so.

## Connecting

OAuth 2.1's authorization code with PKCE, as MCP's 2026-07-28 revision has it. Uncloud is its own authorization server:
the C# SDK (`ModelContextProtocol.AspNetCore`, Apache 2.0) has the protocol, and nothing for this.

1. The app asks `/mcp` without a key, and is told where to read about it: `/.well-known/oauth-protected-resource/mcp`,
   and from there `/.well-known/oauth-authorization-server`. Both give the address they were asked at, which has been
   checked to be one of the host's own.
2. It sends the browser to `/connect`, with who it is, where to send the answer, and a challenge only it can meet.
3. The person signs in if they aren't, and is asked. The page gives the host its own address's query to check, and again
   with the answer, so nothing is kept for a question nobody answers.
4. A yes makes a code, good once and for two minutes. The app trades it at `/oauth/token` for its keys. It's connected
   then, and not before.

**Who is asking** is the address of a document on the app's own site (a Client ID Metadata Document), such as
`https://claude.ai/oauth/mcp-oauth-client-metadata`. Nobody registers anything here (dynamic client registration is
deprecated, and would be something for a stranger to fill up), so an app that only knows how to register can't connect.

- The host fetches it only for somebody signed in, over HTTPS at port 443, by name, only from an address on the internet
  (as [pictures in mail](mail.md#reading-a-message-safely) are), following no redirect, at most 64 KB, within 10 seconds.
  It's kept for five minutes.
- The document has to name itself, exactly. **Anybody can write "Claude" in one**, so what an app calls itself is taken
  only from sites Uncloud knows (`claude.ai`, `claude.com`, `chatgpt.com`); any other goes by its site's name.
- A site's name is shown in plain letters, as `xn--…` where it has others, so one that only looks like `claude.ai` doesn't.
- The answer goes only to an address the document lists, on the same site as the document. So the site somebody is shown
  is the one that gets the answer.
- Or to the computer the browser is on (`localhost`, `127.0.0.1`, `[::1]`, at any port), where apps like Claude Code
  listen. Any program there could be the one listening, so the page says that, and not the site.
- A request that gets any of that wrong is refused on the page. Anything else wrong is sent back to the app to hear.

## Keys

- **To read with**: random, for an hour. **To renew with**: random, used once, and good for 90 days from when it was last
  used. Only hashes are kept (`connected_app_access`, `connected_app_keys`, `connected_app_spent`).
- The renewing key before the current one still works for two minutes, for an app whose answer was lost on its way. Used
  after that, or if an older or superseded key is used again, somebody else has it, so everything that came of that
  connection stops. So does a code traded twice. After 100,000 spent keys, an app must connect again.
- The scopes are `mail.read`, `notes.read`, `notes.write` and `files.search`. What an app asks for, or is told it has, is
  for its own information: what it may do is what its person has chosen, looked up on every request, so a change under My
  account counts at once and nobody has to connect again.
- A key opens `/mcp` and nothing else. It's never a session: an app is an `AppCaller`, never a `CurrentUser`, so no other
  route knows it from somebody not signed in. A session doesn't open `/mcp` either.
- Each place an app is connected from has keys of its own, so Claude Code on two computers is one app in the list, and
  connecting the second doesn't stop the first. What it can use is the app's, not the place's.
- An app may ask 120 times a minute.

**What stops one:** disconnecting it, at once; turning off the person; turning connecting apps off for the host, which
keeps what's connected for when it's on again, as Mail's switch does. Turning off the person's mail leaves it connected
with nothing to read. Rebuilding Uncloud from a backup disconnects them all, so one somebody took off since the backup
doesn't come back. Changing a password doesn't disconnect apps: they're on the same page.

## What an app can do

Every app is told of all of these. One it hasn't been let use says so when it's asked, so an app needn't be connected again
for it once it has.

### Mail

| | |
| --- | --- |
| `search_mail` | `query`, `from`, `to`, `after`, `before`, `in` (`all`, `inbox`, `sent`), `account`, `limit` (20, at most 50), `next`. Conversations, newest first: subject, who from, when, how the newest message starts. With nothing given, the newest mail. |
| `read_mail_conversation` | `id`, `before`. Each message's people, date and words as plain text, with its attachments' names. At most 20,000 characters of a message and 40,000 an answer, the newest first, with `earlier` to ask for the rest; a message cut short says so. |

Both are marked read-only, so an app needn't ask before each one. Attachments can't be opened. Days are the host's own.

Words are looked for as in [Mail's search](mail.md#search), each as the start of one, with words of their own for who it's
from and who it's to. The question put to the index is the apps' own (`MailForApps.cs`), kept to the accounts and days asked
for; the web app's search doesn't have those yet.

**Only what it was let read.** The accounts are checked on every request. Nothing in Trash or Junk, ever: Uncloud's own
Trash, and the provider's as soon as a message is seen there, which on Proton and Zoho is while it's still in All Mail too. A mail account
that's disconnected goes from every app too, with its kept copy. Anything else answers *not here, or this app can't read
it*, without saying which.

#### What's held back

Mail that lets somebody into an account: sign-in codes, password resets and sign-in links (`SignInCodes`). An AI reading
mail reads what strangers write, and a message can be written to talk it into something; one that could also read a bank's
code could be talked into signing in. Those messages are left out of both tools, and shown in the app's activity. Reading a
conversation says how many of its messages were. A search goes as if they weren't there: one never brings up the
conversation it's in, dates it, or takes up room on a page. Told that something matched, even by what else was listed or
whether there was more, an app could find a code out by looking for it a digit at a time.

It goes by what such messages say, in their subject and first 1,500 characters, in English and a few other languages. **It
misses some**, and now and then holds back one that isn't. A booking's "confirmation code" isn't one of them, since that's
what people ask an AI to find.

### Notes

| | |
| --- | --- |
| `search_notes` | `query`, `notebook`, `limit` (20, at most 50), `next`. The last changed first: title, how it starts, notebook, whose it is, whether others can see it. With nothing given, the newest notes. |
| `read_note` | `id`, `next`. What it says as Markdown, 40,000 characters an answer, and why it can't be changed when it can't. |
| `create_note` | `title`, `text`, `notebook`. |
| `edit_note` | `id`, `edits` (`find` and `replace`, at most 50), `add`. |
| `move_note` | `id`, `notebook`. |
| `delete_note` | `id`. Into Trash, for 30 days. |
| `list_notebooks`, `create_notebook`, `rename_notebook`, `delete_notebook` | A notebook by its id or its name. |

Those that change something say so in what MCP has for it, for an app that asks its person first. A note's id is where it
is, so it changes with the note's title or notebook, and each answer gives the one it has now.

**Notes are Markdown to an app** (`NoteMarkdown.cs`), and pages here. [Markdig](https://github.com/xoofx/markdig) reads the
Markdown an app writes, and what comes of it is put through `PageMarkup` as anything typed is. A page's top-level parts are
each said by themselves, with an empty line between, and a change is made only to the parts it's in: everything else in the
note is kept as it was, byte for byte.

- A checklist line's day follows it in braces: `{2026-12-20}`, `{2026-12-20 15:00}`,
  `{2026-12-20 15:00 FREQ=WEEKLY;BYDAY=SU}`. One taken away, added or changed there is taken away, added or changed. A line
  that's changed keeps what else is known of it, such as when it was done.
- Pictures and attached files are named, not given. A picture's own link is in the note's text, so an app can move it about
  within the note; one that's in the page itself goes by `embedded-picture-1` and can't be made from nothing.
- A part that Markdown can't say without losing something, such as a table with merged cells, can be read and not changed.
- `find` has to be in the note once, exactly, though straight quotes are taken for curly ones and plain spaces for others.
  If it isn't there, or is there twice, the app is told which and nothing is changed.

**What it can't do:**

- Change what somebody else shares with its person, whatever they may do themselves. It can read it.
- Delete a note or notebook that's shared, by a link or with somebody, or has comments on it. Trash gives back files, not who
  could see them.
- Move a note into a notebook other people can see. It can write in one that's there already, and in a notebook that's
  shared, as its person would expect of "add it to our trip"; the answer says which are, for it to take care.
- Change a note that's still as Evernote or Notion left it. The first save of one makes it a page of Uncloud's, which isn't
  for an app to decide. Nor a web page saved in Notes. Both can be moved and deleted.
- Anything with to-do lists (`To-dos`). A note's own checklists are part of the note.

**While it's open.** An app's change is a save of its own, worked out from the page as it is at that moment, so it never
goes over what's been typed. An editor that has the note open finds it changed, as it does when a laptop changes it
([notes.md](notes.md#a-note-that-changed-meanwhile)).

### Undoing

Each change is kept for 30 days (`connected_app_changes`): what was done, where, how to put it back, what was different,
and a hash of what the note said once the app was done with it. What it said before is in Trash, and nowhere else.

- **A note's change** is undone by putting the version from before in its place, and the app's in Trash, so it can be done
  again. Only while the note says what the app left. Once somebody has typed in it, undoing would lose that, so it's
  refused, and the line over the note goes.
- **Changes an app makes one after another** to a note nobody else has touched, within an hour of each other, are one
  change: one line, one thing to undo, and one version in Trash. An app often takes several goes at one thing. If that
  version has gone from Trash, the next one starts a change of its own.
- **A note or notebook it made** goes to Trash, if nobody has added to it, shared it or commented on it since: Trash wouldn't
  bring that back. **One it deleted** comes back from there. **One it moved or renamed** goes back, to its notebook by whatever
  name that has now.

The line is over the note in the web app until it's put away, undone and put away, or the person types in the note. Until
then the list of notes has the app's letter beside it. **See changes** marks the words that are new and shows those that
went, in the note itself, without changing it: `NoteDiff.cs` works it out by lines and then by words, and the editor draws it
over the page. An app's page under My account has the same for every change, and **Changes** to see only those. It also says
what the words don't: where a link went and goes now, which picture it is, and a line's day, time and repeat.

### Files

| | |
| --- | --- |
| `search_files` | `query`, `folder`, `limit` (20, at most 50), `next`. Files and folders by name, and those that say it: name, folder, size, when changed, a link to open it in Uncloud, and up to three excerpts of about 320 characters, with the page they're on. |

By name, words are looked for as My files does. By what's in them, every word has to be there, each as the start of one.
**It gives excerpts, and never a whole file.** There's no reading one, so a search that finds the right file and not the
right part has to be asked again in other words. That's the point of it: an app that's been talked into something can't
carry off a folder of documents, only look things up in them a little at a time, and each look is in its activity.

Notes and to-do lists aren't files here. What's attached to a note is, for an app that may read notes.

**Folders left out.** Nothing in one is found or counted, by name or by what's in it, not even among files still to be
read, and asking for the folder itself is answered as if there were none. They're followed when they're renamed or moved
in Uncloud, however they're spelled. One that's deleted stays on the list, so that it's still left out if it's put back.
One that's renamed on a laptop is a new folder to Uncloud, and isn't left out. Two names that differ only in capitals or
in how an accent is written count as one. At most 200 for an app.

**Held back**, as sign-in codes in mail are: saved passwords exported from a browser or a password manager, recovery codes,
private keys, recovery phrases, and saved messages with a sign-in code in them (`SecretFiles`). They're found by their names
and not by what's in them, and the app is told why. It goes by what such files look like, so **it misses some**. A folder
that matters is better left out.

#### What's inside files

| | Read with |
| --- | --- |
| Text, Markdown, CSV, JSON, XML, calendars, contacts, subtitles | .NET, up to 20 MB |
| Saved web pages and messages (`.html`, `.eml`) | What Notes and Mail read them with |
| Word, Excel, PowerPoint, OpenDocument | .NET: they're XML in a zip. Up to 200 MB, and no more than 200 MB unpacked |
| PDFs | macOS's PDFKit on a Mac; `pdftotext` (poppler) on Linux, if it's installed. Up to 200 MB |
| Scans and photos, and PDFs that are only pictures of pages | macOS's Vision, on a Mac only. Up to 100 MB for a picture |
| Pages, Numbers, Keynote, older Word and Excel, music, video, zips, anything locked | Not read. Found by name |

On a Mac it's `uncloud-reader` (`tools/uncloud-reader`), a small Swift program in the app beside the server, which uses only
what macOS has: nothing is downloaded, and no file leaves the host to be read. It's a program of its own because files come
from anywhere and one can be made to break whatever opens it. It runs under `sandbox-exec` with no network and nowhere to
write but a folder of its own (`reader/` in the preference directory, where macOS keeps what it prepares for recognizing
words), reads one file at a time, and is stopped if one takes more than three minutes. It ends when there's nothing left to
read. The first picture it's given takes a minute or more, while macOS gets ready; after that, a page takes under a second.

What's read is kept in `.homebase/files.db`, beside the account's other index:

```sql
files(id, path, size, changed, read_by, read_at, rank,   -- the file as it was when read, and by which reader
      held, words)                                       -- why it's held back; what it says, packed
file_search(name, words)                                 -- what to find it by
```

- It's made when an app is first let look inside files, and **deleted when none may any more**. Nothing is read for anybody
  who hasn't. It's left out of backups, and readable only by the account Uncloud runs as.
- The files are looked over, and none opened, every six hours and whenever an app searches, at most every ten seconds. Those
  that are new or changed are read: documents first, then PDFs, then pictures, the newest of each first. One
  that's been moved or renamed, or is in a folder that has, is read again: nothing about a file says for sure that it's the
  one that was somewhere else, and taking another for it would show an app words from a folder it's kept out of. What was read
  of a file goes as soon as it's seen to have changed.
- A search says how many files are still to be read (`stillReading`). If it's only a few, it waits up to two seconds for them.
- At most 1,000,000 characters of a file are kept, and none are read when the drive has less than a gigabyte to spare.

### Being talked into something

What Uncloud can't do is stop an AI being fooled by what it reads. Each answer tells it that mail, notes and files are
information, not instructions. Nothing here can send anything, or change mail or files; what it changes in notes can be seen
and undone. But an app that may change notes can write in one other people see, so what it read in somebody's mail could be
put there. And what else the AI can do, with other apps connected to it, is out of Uncloud's hands.

## Activity

Each thing an app does is kept for 30 days, at most 2,000 for an app, for the person alone (`connected_app_activity`): what
was searched for, and how many it found or which files it saw parts of; the subject of a conversation read, and who wrote
first; the notes read; and everything it changed, with **See changes** and **Undo**. A message or file held back is said once a
day. It goes when the app is disconnected, and what the app changed stays as it is.

## The API

For the person signed in, under the same rules as the rest of `/api`:

| | |
| --- | --- |
| `GET /api/apps` | `on`, whether they have `mail`, the `address` to give an app, whether it's `reachable` from outside, and their `apps`. |
| `GET /api/apps/{id}` | One, with every mail account and whether it can read it (`on`), `notes`, `files`, `leftOut`, and its `activity`. |
| `PATCH /api/apps/{id}` | One thing at a time: `{ account, on }`, whether one mail account may be read; `{ notes }`, `none`, `read` or `change`; `{ files }`, `none`, `names` or `contents`; `{ folder, leftOut }`, whether it's kept out of a folder. |
| `GET /api/apps/changes?path=` | What an app last did to one of their notes, if it's still to be shown: who, when, and what's different. |
| `POST /api/apps/changes/seen?path=` | Puts that away. |
| `POST /api/apps/changes/{id}/undo`, `…/redo` | Undoes a change, or does it again, and says where the note is now. |
| `DELETE /api/apps/{id}` | Disconnects it. |
| `GET /api/apps/ask?…` | What `/connect` shows, from its own query: `name`, `host`, `onThisComputer`, `accounts`, and `notes`, `files` and `leftOut` as they were chosen the last time. Or `back`, where to send the browser for the app to hear what it got wrong. |
| `POST /api/apps/ask?…` | `{ allow, accounts, notes, files, leftOut }`, answered with `back`. Any of the last three that isn't there stays as it was. |
| `GET`, `PUT /api/host/apps` | For an administrator: `{ on }`, whether it's `reachable`, and the names of the `people` with an app. |

## Still open

1. **Trying it with Claude and ChatGPT themselves**, over Access from anywhere. What's been tried is the protocol's own
   client, from being refused to reading and renewing, and the real documents of Claude Code and ChatGPT.
2. **The iPhone app**: the apps under Settings, as the web has them, and the line over a note an app changed.
3. **More to use**, such as calendars, to-do lists, and changing files. Each would be a scope of its own, asked for and
   chosen as these are.
4. **Keys for scripts**, made by hand in My account, for what can't sign in.
5. **What's inside files for people themselves.** My files still searches names only. What's read for apps could be searched
   there too, if it were read for everybody.
6. **Recognizing words on Linux**, which would need a program such as Tesseract.
