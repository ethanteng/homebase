# Uncloud for iPhone

The design for an iPhone and iPad app that signs in to an Uncloud host and shows the person their
files, and how to build it. The first version is for viewing only; uploading and syncing come after,
and the end of this document says what they will need so that nothing built now is in their way.

**Milestone 1 is built**, in [`src/Uncloud.iOS`](../src/Uncloud.iOS): typing the address, signing
in, browsing, opening files in Quick Look, sharing them, and signing out, on iPhone and iPad. The
rest of [milestone 2](#milestones) isn't yet: resuming a dropped download, asking before a large
one, the cache's size limit and its line in Settings, how much room is left, and finding
the host over Bonjour. This document describes all of it; where something is still to come, the
milestones say so.

**Mail** is a tab beside **Files** for whoever has mail turned on: reading, acting, writing, mail
kept on the phone and new-mail notifications are built. What it does, and why, is in
[`mail.md`](mail.md#the-iphone-app). **Notes**, with to-dos, is a tab for everybody, described in
[`notes.md`](notes.md#the-iphone-app). **Calendar** and **Chat** are tabs too, described in
[`calendar.md`](calendar.md#the-iphone-app) and [`chat.md`](chat.md), and **Calls** are beside Chat, described in
[`calls.md`](calls.md#the-iphone-app). **Photos and videos** are
[backed up](#backing-up-photos) from the phone, and shown by day beside Files.

- [Why an app](#why-an-app)
- [What the first version does](#what-the-first-version-does)
- [How the phone reaches the host](#how-the-phone-reaches-the-host)
- [Connecting](#connecting) and [signing in](#signing-in)
- [Settings](#settings): who's signed in, mail and calendar accounts, notifications; and [the number on the
  icon](#the-number-on-the-icon)
- [Browsing](#browsing) and [opening a file](#opening-a-file)
- [The code](#the-code)
- [Testing and shipping](#testing-and-shipping), [what the App Store is told](#what-the-app-store-is-told), and [building
  it](#building-it)
- [Server changes worth making](#server-changes-worth-making)
- [After viewing: uploading and syncing](#after-viewing-uploading-and-syncing)
- [Backing up photos](#backing-up-photos), so Uncloud can take iCloud Photos' place
- [Decisions](#decisions) and [milestones](#milestones)

## Why an app

Uncloud already works on a phone. Anybody can open the host's address in Safari, sign in, browse
and download. So the first version has to be clear about what it adds over that, because for
viewing alone it is not a lot:

- **Files open in place.** The web app downloads everything, deliberately (see
  [Opening a file](#opening-a-file)). The app shows photos, video, PDFs and documents right there,
  with Quick Look.
- **A file opened once opens again at once.** The app keeps what it has downloaded, so looking at
  the same thing twice doesn't cross the tunnel twice.
- **Files go where iOS keeps things.** Save to Photos, save to Files, AirDrop and *Open in…*, from
  the share sheet.

That is a modest gain on its own. The real reason for an app is what comes next: sending the camera
roll home in the background, and Uncloud showing up in the Files app. Neither can be done from a web
page. So the first version is built as the foundation for those (the API client, the sign-in, the
transfers) and kept small everywhere else.

It is a native app, not a web view around the existing pages. A web view gets none of the three
things above, and couldn't grow into the background uploads and Files app that come next.

## What the first version does

**Does:** connect to one host, sign in, browse **My files**, sort and filter the folder being
looked at, open any file in Quick Look, share or save it, show how much room is left, sign out.

**Doesn't:** upload; copy, move, rename or delete; the bin; **Add files**, Dropbox or imports;
**People** and **Settings**; offline browsing; more than one host or account at a time; thumbnails;
streaming video. An administrator still uses the web for everything administrative, and the app
links there.

## How the phone reaches the host

The host listens on `127.0.0.1` only. Nothing on the home network can reach it directly, the phone
included. The one way in is the address **Access from anywhere** gives it, such as
`https://uncloud.tail1234.ts.net`, and the phone uses that address **at home as well as away**:

```text
  iPhone ──https──▶ Tailscale Funnel ──▶ uncloud-tunnel ──▶ Uncloud on 127.0.0.1:5210
                    (public internet)     (on the host; TLS ends here)
```

What follows from that:

- **Remote access has to be on.** Without it there is nothing for the phone to connect to, and the
  app says so in those words rather than as a generic connection failure.
- **The certificate is a real one** (Tailscale gets it from Let's Encrypt), so App Transport
  Security accepts it and the app needs no exceptions. A host somebody has put on their own network
  with a self-signed certificate (`Homebase__Certificate__Path`) won't work in the first version.
  Plain HTTP is allowed to loopback alone, for a simulator talking to a server run from source on
  the same Mac.
- **Funnel is bandwidth-limited** ([technical.md](technical.md#which-tunnel-and-what-it-costs-you)).
  Browsing and everyday files are fine; a 4 GB video is not. This is why the app asks before large
  downloads, keeps what it has downloaded, and why thumbnails are the first server change after the
  first version.
- **Tailscale on the phone makes it fast, for free.** `ListenFunnel` in `tsnet` serves the tailnet
  as well as the internet unless it is told `FunnelOnly`, and `uncloud-tunnel` doesn't tell it that.
  A phone running the Tailscale app on the same tailnet resolves the same name to the host's tailnet
  address and connects directly, with no Funnel in between. The app needs no changes for it. It is
  worth a line in the README for households willing to join everyone to the tailnet. Check it on a
  real phone before promising it.

## Connecting

The first screen asks for the address. Most people will paste it, since whoever looks after Uncloud
sends it to everyone ([README step 6](../README.md#6-let-everyone-in)).

1. **Read the address** the way the Mac app does (`PairingLink.ParseAddress`): add `https://` if it
   is missing, and keep only the scheme, host and port.
2. **Check it is an Uncloud.** `GET /api/health` should answer `{ "status": "ok" }`. Anything else is
   *"That address doesn't look like an Uncloud. Check it with whoever looks after yours."*
3. **Check it is ready.** `GET /api/session`. If `setupNeeded` is true, nobody has made the first
   account yet, and the tunnel refuses that anyway, so say it has to be set up on the host first.
4. Go on to sign in, showing the host's address so the person knows where they are signing in.

**Finding it on the home network.** A Mac host already announces itself over Bonjour as
`_uncloud._tcp` (`Bonjour.cs`), with its address in the TXT record as `url=…`, but only once it has
an address somewhere else can reach. A Linux host announces nothing, and its address is typed. A **Find it on this Wi-Fi** button browses for that with
`NWBrowser` and fills in the address. A host found *without* a `url` is a host whose remote access is
off, and the app can say exactly that: *"Found Ethan's Mac mini, but your phone can't reach it yet.
Ask whoever looks after it to turn on Access from anywhere."*

Browsing for Bonjour services makes iOS ask for permission to use the local network. That prompt
comes when the button is tapped, never at launch, so it arrives with a reason in front of it. The
app declares `NSBonjourServices = [_uncloud._tcp]` and an `NSLocalNetworkUsageDescription`.

## Signing in

Username and password, sent as `POST /api/session` with `{ username, password }`. The person sees
whatever the host says if it refuses, so a wrong password and too many attempts read exactly as they
do in the browser.

**No server changes are needed.** The rules every `/api` request passes through (`Program.cs`) were
written for browsers, and a native client passes them for the right reasons:

| Rule | Why the app passes |
| --- | --- |
| The `Host` must be one this Uncloud answers to | It is the tunnel's name. |
| An `Origin`, if sent, must be this host | `URLSession` sends none. |
| `Sec-Fetch-Site: cross-site` is refused | `URLSession` sends none. |
| Anything but `GET` must carry `X-Homebase-Request: 1` | The app puts it on every request. |
| A live `uncloud_session` cookie | The app sends the token it was given. |

The backend tests already talk to the server exactly this way (`TestHost.Anonymous()`): no `Origin`,
the header on every request, a cookie handed back.

**The token.** Sign-in answers with `Set-Cookie: uncloud_session=…`. The app reads that one value,
keeps it in the Keychain (`kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly`: never synced to
another device, and readable by a background transfer once the phone has been unlocked once), and
sends it as a `Cookie` header itself. `URLSession`'s own cookie storage is turned off, so there is
exactly one copy and it is in the Keychain.

**Staying signed in.** A session lasts 30 days from when it was last used, and the server moves that
forward itself while keeping the same token (`SessionStore.Resolve`). The app ignores the
`Set-Cookie` that comes with a renewal, since the value doesn't change. Somebody who doesn't open the
app for a month signs in again with their username filled in. Any `401` from any request means the
session has gone, and the app returns to sign-in, with the same message the server sent.

**Not a bearer token.** A `POST /api/tokens` and an `Authorization` header would be tidier to read,
but it would be a second way to authenticate in the one piece of middleware every request passes
through, and it buys nothing the cookie doesn't: the cookie *is* an opaque bearer token, stored only
as its SHA-256 on the host. If a later client can't set a cookie header, add it then.

**A lost phone.** Changing the password, in the web app or the phone's **Profile**, signs out every
other session (`/api/account/password`), which is the remedy today. Naming each session's device
and revoking one from **My account** is already Phase 2 of [multi-user.md](multi-user.md#phases),
and a phone app makes it more worth doing.

Administrators sign in like anybody else. The app shows no administration, and has an **Open Uncloud
in Safari** link for it (and, until uploads ship, for **Add files**).

## Settings

Files, Notes, Mail, Calendar and Chat are tabs, the last three only for whoever has each. Calls are behind a
switch at the top of Chat, or a tab for whoever has them without Chat. **Settings** is a sheet, opened by a gear on Files. On iPad the tabs can become a sidebar.

- **Who's signed in** is a card at the top, which opens **Profile**: name, username, the Uncloud
  it's signed in to, **Admin** for an administrator, **Change Password** and **Sign Out**, which
  asks first and says what it deletes from the phone.
- **Change Password** sends `POST /api/account/password` with the current password and a new one.
  The host signs out every other session and keeps this one. A wrong current password is refused
  with a `401`, as a wrong one at sign-in is, so the app asks `/api/session` before taking it for
  the session ending.
- **Photos**, on a host that takes them: backing them up on or off, the date it starts from, whether it may use cellular
  data, and when it last had everything ([Backing up photos](#backing-up-photos)).
- **Mail Accounts**, for whoever has mail: each account by its address alone, opening to how far
  its copy has got, its signatures and when its mail leaves the provider
  ([mail.md](mail.md#the-iphone-app)).
- **Calendar Accounts**, for whoever has a calendar: each by its address alone, opening to how its copy is
  getting on and its calendars, and **Add Account** ([calendar.md](calendar.md#the-iphone-app)).
- **Notifications:** a switch for Mail, one for Chat, one for bookings, one for calls, and one for reminders, which everybody
  has, since everybody has to-dos. If they're off for Uncloud in iOS Settings, a button that opens it takes their place.
- **Open Uncloud in Safari**, for what the app doesn't do, **Licenses**, for what the note editor and calls are made
  of, and the app's version.

These used to be an **Account** sheet behind a person button on Files, and the mail accounts a
sheet behind the same button on Mail. One button meant two things, Chat had neither, and the
notification switches sat in the profile. Then Settings was a tab, until Notes needed the room: an iPhone shows
five, and puts any more under **More**.

## The number on the icon

The app's icon has a number on it: unread mail in the inboxes, messages and bookings that have come since the person last
looked at Mail, Chat and Calendar, and notes, notebooks, lists, files and folders newly shared with them. Looking at Mail, Chat or Calendar
takes its share away, read or not, so mail left unread for years is never in it. The user chose this over everything unread,
and over clearing it all whenever the app is opened, in December 2026.

- **It's of what the phone is told of.** With Mail's notifications off there's no mail in the number, and a message is in it
  only if the phone would be told of it ([chat.md](chat.md#notifications)). Mail is in it on the same terms as
  [a notification](mail.md#notifications), by when it came to the host rather than its provider.
- **What's newly shared goes as each is opened**, as [its mark in Notes](notes.md#sharing-with-people) does, rather than all at
  once. Nothing is sent when something's shared, so with the app closed it's in the number from the next notification of
  something else. It's in the number of every phone that's told of anything, reminders included, and of none that isn't. What
  can't be looked for just now, in a folder or on a drive that's out of reach, stays in it. A notebook shared from somebody's
  files is new in both Files and Notes, and once in the number.
- **Looking anywhere counts**, in the app or on the web. Each says so as Mail, Chat or Calendar comes on screen and as it's
  left, for what came meanwhile (`POST /api/badge/looked`, with `section`). The host keeps when, in `looked`.
- **The host counts** (`Badge.cs`), and `GET /api/badge` answers for the phone whose session asks.
- **With the app open** it asks (`PhoneBadge`). **With it closed**, its extension does (`UncloudNotifications`): iOS hands that
  each notification before showing it, and it asks the host, with the app's sign-in from the Keychain. So the number never
  goes through uncloud.life or Apple. It waits six seconds at most, and shows the notification without a new number if the host
  can't be reached.
- **Files that are shared are in it only for an app that shows them** (`GET /api/badge?files=true`), or an older one would have
  a number that nothing in it could take away.
- **The Files, Notes, Mail, Calendar and Chat tabs each show their share of it**, from the same answer, so what's on the icon can be
  found. Chat's shows what's unread instead on a phone that isn't told of messages, as none are in the icon's number there.
- **It goes down by itself only with the app open**, where it's asked for again each minute, or with the next notification: mail
  read on a computer is still in it until then.
- **Calls aren't in it.** Somebody waiting at a room is there now or gone.
- **Reminders aren't in it.** iOS shows them without running anything that could count them.

Somebody who allowed notifications before there was a number isn't asked again: iOS adds it when the app asks for it.

## Browsing

| Endpoint | Answers | Used for |
| --- | --- | --- |
| `GET /api/files?path=` | `{ path, entries: [{ name, path, isDirectory, size, modifiedAt }], skippedCount, indexedAt }` | A folder |
| `GET /api/files/favorites` | `{ entries }` | The favorites, from every folder |
| `GET /api/files/shared` | `{ entries }` | What other people here share |
| `POST /api/files/favorite?path=` | `{ favorite }` | Making something one, or no longer one |
| `GET /api/storage` | `{ freeBytes, totalBytes, usedBytes, capped }` | Room left, in Settings |
| `GET /api/session` | `{ setupNeeded, hostConfigured, user }` | Who is signed in, at launch |

- **One screen, pushed per folder,** in a `NavigationStack` whose path is the list of folder paths.
  Back, swipe back and long-press on the back button (to jump several levels) come with it.
- **Each folder's last listing is kept in memory** and shown at once on the way back, then
  refreshed. Pull to refresh asks again. Over Funnel a listing takes a moment, and showing nothing
  while it does makes the app feel broken.
- **Sort and filter on the phone.** The server sends folders first, then names in order. Name, date
  and size sorting, and a search field that filters the folder being looked at, are done locally.
  There is no search across folders: the server has none.
- **`skippedCount`** becomes a footer, *"2 items here can't be shown,"* the same reason the web
  gives: links and things Uncloud can't read are left out.
- **No folder sizes in the list.** The web measures every folder in view
  (`GET /api/files/size?path=`), and each one walks that folder on the host. A phone scrolling a
  long folder would fire dozens of those across the tunnel for a number nobody asked for. A folder's
  size is shown when its details are opened.
- **Favorites are a row over the files at the top,** which opens them like a folder, each with the folder it's in.
  Swiping a row to the right, or holding it, makes it one or stops it being one, as in Notes; a star beside its name says
  it is. It shows at once and is put back, with an alert, if the host can't be told. `FileStars` in UncloudKit keeps what's
  been said here right until a list that knows of it arrives. A host from before favorites says nothing of them in its
  listings, and the app then shows none of this.
- **Shared with Me is a row under that**, with how many are new, and is there even for somebody with no files of their own. Each
  thing in it says whose it is, and a folder says so over what's in it. Holding one, or swiping it to the left, takes it off
  the list. Holding one of the person's own has **Share…**, with everybody here and the link, as in Notes. Of a note, or a page in My
  files, it offers what that links to as well ([notes.md](notes.md#what-a-note-links-to)); a link in a note opens what the
  person has of it, in Notes or in Files. A web page somebody shares among files opens over the note, only to read. A host from before
  files could be shared with people has no `isNew` in its listings, and the app then shows none of this.
- **What's only to look at** is fetched as the host shows it (`/api/files/file`) and opens in Quick Look under a bar of the
  app's own (`LookOnlyView`), since Quick Look's has a button that would save it. What the host can't show can't be opened.
- **Icons come from the file's type** (`UTType(filenameExtension:)`) until there are thumbnails.

## Opening a file

`GET /api/files/download?path=` always answers `application/octet-stream` with the file's name in
`Content-Disposition`, and honours `Range`. Sending everything as a download is on purpose: an HTML
or SVG file opened in the browser must never run as Uncloud. The app doesn't change that, and
doesn't need to.

1. **Tapping a file downloads it** into the app's cache under its own name, then opens it in
   `QLPreviewController`. Quick Look tells the type from the extension, which is why the name
   matters, and covers photos (HEIC included), video, audio, PDF, text, Office and iWork documents.
   Anything it can't show offers the share sheet instead, so another app can open it.
2. **Progress shows over the list, with Cancel.** A dropped connection resumes with `Range` rather
   than starting again.
3. **Large files ask first.** Over 100 MB, or over 20 MB when the phone is on cellular or Low Data
   Mode (`NWPath.isExpensive` and `isConstrained`), the app says how big it is and asks before
   starting.
4. **Downloaded files are kept.** The cache is keyed by host, account and path, and remembers each
   file's size and modification time: if the listing still shows the same, it opens without
   downloading again. It lives in `Library/Caches`, so iOS can reclaim it, is capped at 1 GB with
   the least recently opened going first, is shown in Settings (*"Downloaded files: 340 MB
   — Clear"*), and is deleted on sign-out. Files in it are protected with
   `completeUnlessOpen`: unreadable while the phone is locked, but still writable by a download that
   is finishing.
5. **Sharing comes with Quick Look,** which has a share button: Save Image or Save Video, Save to
   Files, AirDrop, Open in… Saving to Photos needs `NSPhotoLibraryAddUsageDescription` in
   `Info.plist`, or the share sheet crashes the app the first time somebody taps it.

**Why not stream video.** `AVPlayer` needs to know a file's type, the endpoint says
`application/octet-stream`, and the URL has no extension. Getting around that means feeding the
player through `AVAssetResourceLoaderDelegate`, which is real work, and Funnel's bandwidth would make
streaming stutter anyway. Downloading and then playing is fine for the clips people keep on their
phones. A typed endpoint for media is listed [below](#server-changes-worth-making).

## The code

```text
src/Uncloud.iOS/
  Uncloud.xcodeproj
  Uncloud/            the app: SwiftUI screens, Quick Look, the share sheet
    SettingsView.swift       Settings, Profile, changing the password, and licenses
    NotesModel.swift         the Notes tab's state: the list, notebooks, what's done to a note
    NotesScreen.swift        the tab, its list of notes, moving one and sharing one
    NoteScreen.swift         an open note, the bar over its keyboard, and the camera
    NoteEditor.swift         the web app's editor in a web view, and all it may ask of the host
    TodosModel.swift         to-dos: by day and by list, and changing them in order
    TodosScreen.swift        To-Dos, a list, what's archived and completed, and the sheet for a to-do
    TodoWhenViews.swift      choosing when one is for: a day, a time, and how it comes back
    Editor/                  the note editor, made by `npm run build:phone` and not in the repository
    MailModel.swift          the Mail tab's state: lists, conversations, actions, staying current
    MailView.swift           the tab and the mailboxes
    MailSignatureView.swift  a mail account from Settings: its signatures, and when its mail leaves the provider
    ConversationListView.swift   a mailbox or a search, and swiping
    ConversationView.swift   a conversation and what can be done to it
    MessagePage.swift        a message's page, in a web view locked to the app's own scheme
    Compose.swift            a message being written: who it goes to and from, drafts, sending
    ComposeView.swift        the sheet it's written in
    PhoneNotifications.swift notifications of new mail, messages, bookings and somebody at a room: asking, the push address, what a tap opens
    PhoneReminders.swift     reminders of the person's own events and to-dos, made on the phone from what the host says is coming
    PhoneBadge.swift         the number on the icon and the tabs while the app is open, and saying what's been looked at
    CalendarModel.swift      the Calendar tab's state: what's on, calendars and accounts, booking links, staying current
    CalendarScreen.swift     the tab, and the schedule by day, week, list and month
    CalendarEventSheet.swift an event opened: answering it, changing or deleting one of Uncloud's own, and cancelling a booking
    CalendarEventForm.swift  an event of Uncloud's own being made or changed, with its guests, reminders and how it repeats
    CalendarKeepingViews.swift  what becomes of an account's events, and Uncloud's own calendar in Settings
    BookingLinksScreen.swift booking links to share and turn on and off, and what's been booked
    CalendarAccountViews.swift  which calendars are shown, an account from Settings, and adding one
    CalendarWords.swift      days and times in words
    ChatModel.swift          the Chat tab's state: the list, conversations opened, writing, staying current
    ChatView.swift           the tab, its list of conversations, and starting or finding them
    ChatConversationScreen.swift  a conversation, writing in it, and its details
    CallsModel.swift         what's on, today's and rooms, and the call the person's on
    CallsList.swift          that list, and a room's settings
    CallModel.swift          one call: its door, being on it with LiveKit's library, and leaving
    CallWindow.swift         where a call is shown, over the app or as a small picture
    CallScreen.swift         the call's own screens
    call-licenses.txt        the licenses of LiveKit's library, made by `scripts/livekit-notices.py`
  UncloudNotifications/   the extension that puts the number on the icon as a notification comes
  UncloudKit/         a Swift package: everything that talks to the host, and none of UIKit
    Sources/UncloudKit/
      UncloudClient.swift    one method per endpoint, async
      FileStars.swift        which files are favorites, as the lists say and as has been said here since
      Mail.swift             the mail endpoints and their types
      MailWriting.swift      drafts, sending, people to offer, and the web's rules for replies
      MailCache.swift        mail kept on the phone, to read without the host
      MailDevice.swift       this iPhone registered with the host to be told of new mail
      Reminders.swift        to-dos' reminders, this iPhone registered to be woken for them, and the number on the icon
      Calendars.swift        the calendar endpoints and their types (docs/calendar.md)
      CalendarTime.swift     days, and where events fall in them, by the web app's rules
      CalendarMonths.swift   the schedule as it's been read, and which month to believe when two differ
      Chat.swift             the chat endpoints and their types (docs/chat.md)
      Calls.swift            the calls endpoints and their types, and what links lead to calls (docs/calls.md)
      ChatMarkup.swift       a message's formatting and mentions, by the web app's rules
      Notes.swift            the notes and to-dos endpoints and their types, and what the editor may ask (docs/notes.md)
      NoteDays.swift         a to-do's day and time in words, by the web app's rules
      Repeat.swift           how a to-do comes back, in words and as a page says it, by the web app's rules
      NoteDrafts.swift       what's typed in notes and isn't saved, kept on this phone until it is
      UncloudError.swift     every refusal, worded for the person holding the device
      Models.swift           User, SessionState, DirectoryListing, LibraryEntry
      Timestamp.swift        the host's dates
      TokenStore.swift       the token in the Keychain, one per host
      Transfers.swift        downloads now, uploads later, behind one interface
      FileCache.swift        what's downloaded
      HostAddress.swift      reading a typed address
    Tests/UncloudKitTests/
  Uncloud-Info.plist  the keys Xcode doesn't write itself, and the background looks that keep reminders current
  Uncloud.entitlements  push notifications (aps-environment)
  UncloudNotifications-Info.plist, UncloudNotifications.entitlements  the extension's: what it is, and the app's part of the Keychain
```

`Uncloud/PrivacyInfo.xcprivacy` declares the two APIs on Apple's required-reason list the app uses:
`UserDefaults`, for its own settings, and the dates and sizes of its own files. App Store Connect refuses an
upload that uses one of those without declaring it, so anything that starts reading disk space or the time
since the device started adds it there too. The extension has one of its own, for the code it shares with the app, and so has each of LiveKit's frameworks.

The project uses Xcode 16's synchronised folders, so a file added under `Uncloud/` is in the app
without touching `project.pbxproj`.

Named after `Uncloud.Desktop`, beside it in `src/`. `UncloudKit` is kept free of UIKit so that the
share extension and the Files app extension that come later can use it as it is, and so its tests
run with `swift test`.

- **SwiftUI, iOS 18 and later, Swift 6 with strict concurrency.** `@Observable` for the app's state,
  which is a small machine: *no host* → *host, signed out* → *signed in*.
- **One Swift package from outside, LiveKit's,** for calls ([calls.md](calls.md#the-iphone-app)), and only in the app:
  `UncloudKit` has none. Everything else needed is in the SDK, and this repository keeps an inventory and the license of
  everything it ships. `Package.resolved` in the project holds its version. The note editor is the web app's, so what that's
  made of is in the app too. The licenses of both are under **Licenses** in Settings.
- **The Keychain item takes an access group** from the start, so the extensions can share the
  session later without moving it.
- **Words match the web's.** The server's messages are written for people, so the app shows them as
  they are, and its own say things the same way (*"Uncloud can't…"*, no error codes).

Five things to get right, each with a test:

1. **`+` in a path.** ASP.NET reads `+` in a query string as a space. `URLComponents` leaves `+`
   alone, so `C++ notes.txt` would be asked for as `C   notes.txt` and not found. Encode it as `%2B`.
   The web uses `URLSearchParams`, which does this already.
2. **Dates.** `DateTimeOffset` is written with up to seven digits after the seconds, and an offset.
   `JSONDecoder`'s `.iso8601` has historically refused fractions of a second, so don't rely on it.
   Decode with a strategy that accepts any number of digits or none, tested against a real response.
3. **Errors.** A refusal is a problem response whose `detail` is the sentence to show, as the web
   does (`api.ts`). The host check's `403` has no body, so there has to be a fallback. A `401` from
   anywhere means signed out.
4. **Older and newer hosts.** Each host updates when its owner says so. Unknown fields are ignored,
   anything added later is optional, and a missing endpoint is a `404` with
   *"This endpoint doesn't exist."*, which the app can turn into *"This Uncloud needs updating to do
   that."*
5. **`X-Homebase-Request: 1` on every request,** so no future `POST` forgets it.

## Testing and shipping

- **Unit tests** in `UncloudKit`, against canned responses through a `URLProtocol` stub: sign-in
  reads the token, the five things above, downloads, and the cache. They run with `swift test`,
  which `./scripts/check.sh` does whenever there is a Swift 6 on the `PATH`, Linux included. On
  Linux, Foundation traps finishing a download task that a stub fed, so the three tests that finish
  one are skipped there and run on Apple's platforms, where the app does.
- **The server pins what the app relies on.** `NativeClientTests` signs in, browses, downloads and
  signs out the way the app does, with no `Origin` and the cookie sent by hand, and checks the `+`
  and the dates. A hardening change that would shut the app out fails there.
- **A contract test against the real server** (milestone 2). On the macOS CI runner, start the
  server from source on loopback, make the first account with `/api/setup`, and run `UncloudKit`'s
  integration tests against it, so a change to the API that would break the app fails the pull
  request that makes it, not somebody's phone afterwards.
- **CI's iOS job** runs `UncloudKit`'s tests on an iPhone and an iPad simulator, whichever this
  Xcode has the newest iOS for, and builds the app for the simulator and for a device, unsigned.
- **TestFlight only.** It needs the same Apple Developer membership that signs the Mac app; the
  bundle id is `life.uncloud.ios`, beside the host's `life.uncloud.host`. TestFlight has two kinds of
  tester, and the difference is who has to be reachable:
  - **Internal testers**, up to 100, are people added to the team in App Store Connect. Their builds
    need no review at all. This is the one to use for the household. Each person is added to App
    Store Connect with the narrowest role it has, limited to this app so they see nothing else the
    team publishes, and installs the TestFlight app.
  - **External testers**, by invitation or a public link, see a build only after Beta App Review,
    once for each new version. That review asks for an account to sign in with, so a demo Uncloud
    has to be up, with something in it, while each version is reviewed. Only needed once the app
    goes past the household.
- **A build stops opening 90 days after it was uploaded.** CI's TestFlight job uploads one from
  every push to `main` that changes the app ([how it tells](technical.md#check)), and from the first push
  after the last one is 60 days old, so nobody's app expires while `main` is moving. Running CI by hand
  uploads one whatever changed. It is off until it has been set up ([below](#turning-on-testflight)).
- **iPhone and iPad, one app.** The same screens on both for now; a two-column layout on iPad can
  come later. A share sheet the app opens itself, rather than Quick Look's, is a SwiftUI `ShareLink`:
  on iPad a share sheet must be anchored to what was tapped, and one shown without an anchor crashes.

### What the App Store is told

Somebody who publishes the app answers these, in [App Store Connect](https://appstoreconnect.apple.com/apps). Nothing in this
repository can.

**Encryption.** Calls are encrypted by LiveKit's library, with its own copy of standard algorithms rather than the system's.
In App Store Connect that's **Standard encryption algorithms instead of, or in addition to, using or accessing the encryption
within Apple's operating system**, answered on December 29, 2026, with **No** to being available in France.

- Apple [lists what each answer
  needs](https://developer.apple.com/help/app-store-connect/reference/export-compliance-documentation-for-encryption). For
  this one it's a French encryption declaration if the app is sold in France, and nothing otherwise. So France has to stay off
  under **Pricing and Availability**.
- `Uncloud-Info.plist` says the same, with `ITSAppUsesNonExemptEncryption` set to no: Apple's [no](https://developer.apple.com/documentation/bundleresources/information-property-list/itsappusesnonexemptencryption)
  takes in encryption that needs no document. Without the key App Store Connect asks for each build, and TestFlight says
  **Missing Compliance** and holds the build until it's answered.
- To sell it in France, get the declaration first and give it to Apple. Then set the key to yes, with the code Apple gives as
  `ITSEncryptionExportComplianceCode`.
- Apple says an app with encryption that needs no document [may have to report it to the US government each
  year](https://developer.apple.com/documentation/security/complying-with-encryption-export-regulations). Whether this one
  does isn't settled.

**Privacy.** The listing says **Data Not Collected**, and `PrivacyInfo.xcprivacy` declares nothing collected. Two things in the
app go somewhere other than the person's own Uncloud, so settle that answer before the first version with calls:

- **Calls, to LiveKit.** It passes on pictures and sound it can't open, and keeps none. It does keep a record of each call:
  when each person joined and left, their country, their kind of device and system, and how good the connection was, under
  names made up for that call. Its docs say [events are kept for 60
  days](https://docs.livekit.io/reference/api/projects/sessions/), and give no end for the rest.
- **GIFs, to GIPHY.** What's searched for goes there straight from the phone (`Giphy.swift`), where a household has GIFs on.
- Apple [counts data as collected](https://developer.apple.com/app-store/app-privacy-details/) when it's sent off the device
  and kept for longer than answering the request takes, by the app's maker or by a company whose code is in it. By that,
  LiveKit's record looks like something to declare, whatever LiveKit's own privacy files say.
- The listing, `PrivacyInfo.xcprivacy` and the [privacy policy](https://www.uncloud.life/privacy) have to say the same.

**What it asks for.** The camera, for calls and photos in notes, and the microphone, for calls. Each is asked for as it's first
needed.

## Building it

First make the note editor, with Node 22.12 or later, and again whenever `src/homebase-web` changes:

```bash
npm --prefix src/homebase-web ci && npm --prefix src/homebase-web run build:phone
```

`./scripts/check.sh` makes it too. Without it the app builds, and a debug build stops and says so when a note
is opened.

Open `src/Uncloud.iOS/Uncloud.xcodeproj` in Xcode 16 or later, choose your team under **Signing &
Capabilities**, and run. To try it in the simulator against a host on the same Mac, start one with
`./scripts/run.sh`, make its first account at `http://127.0.0.1:5210` in a browser, then type
`http://127.0.0.1:5210` into the app. On a real iPhone or iPad, use the host's Access from anywhere
address.

`swift test --package-path src/Uncloud.iOS/UncloudKit` runs the library's tests without Xcode.

### Turning on TestFlight

Once, in this order:

1. At [developer.apple.com](https://developer.apple.com/account/resources/identifiers/list), register
   the App ID `life.uncloud.ios` under the team that signs the Mac app.
2. In [App Store Connect](https://appstoreconnect.apple.com/apps), add a new iOS app with that bundle
   ID. Its name has to be unique on the App Store even though it will never be listed there, so it
   may need to be something like *Uncloud Home*; TestFlight shows that name, and the home screen
   shows *Uncloud* either way.
3. Under **Users and Access → Integrations → App Store Connect API**, make a team key with the
   **Admin** role, which automatic signing needs to make the distribution certificate and profile
   by itself. The key the Mac app notarizes with will do if it already has that role. No device has
   to be registered: CI builds the archive unsigned and signs it for the App Store as it exports it,
   because signing while archiving is development signing, which Apple only provisions for a team
   with a device.
4. In this repository's **Settings → Secrets and variables → Actions**, add the secrets
   `APP_STORE_CONNECT_KEY` (the whole `.p8` file), `APP_STORE_CONNECT_KEY_ID` and
   `APP_STORE_CONNECT_ISSUER_ID`, and the variables `APPLE_TEAM_ID` and `IOS_TESTFLIGHT` set to
   `true`.
5. Run **CI** by hand from the Actions tab to upload the first build, then add the household as
   internal testers in App Store Connect under **TestFlight**. After that every push to `main`
   that changes the app uploads a build, numbered by the run.
   Each build carries `MARKETING_VERSION` from the Xcode project as its version, the app and its extension alike. Once App Review
   approves a version, App Store Connect takes no more builds of it ("the train version is closed"),
   so raise `MARKETING_VERSION` then, and give the store's next version the same number; until it's
   raised, every upload from `main` fails. 0.1, 0.2 and 0.3 have been approved, so the app is at 0.4.
6. For new-mail notifications, once Push Notifications is ticked on `life.uncloud.ios` and the relay
   has its key ([`mail-push.md`](mail-push.md)), add the variable `IOS_PUSH` set to `true`. The archive
   is unsigned, so without it the build carries no `aps-environment`: the app works, but iOS never
   gives it a push address. With it, the app is signed ad hoc with `Uncloud.entitlements` before it's
   exported, and nothing is uploaded unless the App Store signature says `production`. Run CI by hand
   on a branch first, as for any change to signing.

   LiveKit's frameworks are signed too, and nothing is uploaded unless both are from the same team as the app, or it would
   close as it opens. The app's extension is signed the same way, with the app's part of the Keychain, and nothing is uploaded without it.
   Its App ID, `life.uncloud.ios.notifications`, is made by automatic signing the first time, with the same key. If
   that's refused, register it by hand where `life.uncloud.ios` is. It needs nothing ticked.

## Server changes worth making

None of these is needed for the first version.

| Change | What it's for | When |
| --- | --- | --- |
| A `version` in `/api/health` | Saying *"This Uncloud needs updating"* instead of failing vaguely against an old host | With the first version, if it's cheap |
| `GET /api/files/thumbnail?path=&size=` | Photo grids. Without it a folder of photos is a list of names, and downloading each full image over Funnel isn't an option | Straight after the first version |
| An "Add a phone" QR code in **My account** | The phone scans it instead of anybody typing an address. A one-time sign-in code in it, like `PairingCodes`, would save typing the password too | After the first version |
| Naming sessions by device, and revoking one | A lost phone, without changing the password | Phase 2 of multi-user.md |
| A typed endpoint for media | Streaming video with `AVPlayer`. Only for an allowlist of media types, and never anything a browser could run | Later |
| A photo in one request | Sent by iOS while the app isn't running ([below](#sending-them-while-the-app-is-closed)) | Milestone 5 |

Thumbnails are the one with a real choice in it. .NET has no image decoding of its own. On a Mac
host, `sips` and Quick Look make thumbnails of everything the Mac can open, HEIC included, but
nothing on Linux. SkiaSharp works everywhere and is MIT-licensed, but is a native library to ship and
is weak on HEIC. ImageSharp is pure .NET but under a split licence that needs a commercial one past a
revenue threshold. Generated thumbnails should be cached under the account's `.homebase/`, where
nothing is browsed, copied or synced.

## After viewing: uploading and syncing

**Uploading** fits what's there. `/api/uploads` is begin, then a `PUT` per file, then finish, and it
is already open to every account: it checks there is room before anything is sent, nothing appears
until the end, and sending a file again under the same name replaces the earlier attempt. Before
beginning, `/api/uploads/compare` says which files are already in the destination with the same
size and modified time, and finishing with `merge` adds to folders already there rather than beside
them. From the
phone that means a Photos picker, a document picker, and a share extension. Uploads carry on in the
background only through a background `URLSession`, which uploads from a file, so photos are written
out to files first. All of that goes behind `Transfers`.

**Backing up photos** is its own thing, and has [its own section](#backing-up-photos).

**Syncing** doesn't mean Syncthing on a phone. There is no official Syncthing for iOS, and iOS
wouldn't let it run in the background if there were. On an iPhone, "my Uncloud files, kept in step"
means Uncloud appearing in the **Files** app, which is a File Provider extension. That needs one
thing the server doesn't have: a way to ask what changed since last time. Today there are only whole
listings of one folder at a time. That change feed is the main server work for that phase.

What the first version does so this isn't in the way: `UncloudKit` has no UIKit and can run in an
extension; the session is in a Keychain item that can be shared; downloads go through `Transfers`,
which uploads will use too.

## Backing up photos

**Built** (December 2026). The Files tab has a switch at the top, **Files** and **Photos**. Photos is the person's camera roll
on their Uncloud, by day, and where backing this phone's photos and videos up to it is turned on. Drawn and chosen before it
was built: a grid under each day (1A), behind a switch as in Notes (2B), and a start date the person picks.

Photos are sent **while the app is open**, and for the half minute or so iOS allows after it's left. [Sending them while it's
closed](#sending-them-while-the-app-is-closed) is still to come, and changes nothing here but when.

### Which photos

- **Everything on this iPhone, or starting from a date**, which is today unless it's changed. Turning it on writes down the
  photos from before that day as left out, and everything else is sent. So one that arrives later is sent whenever it was
  taken: an old one that somebody AirDrops is new here. The date can be changed later in Settings. An earlier one brings in
  the photos since; a later one takes nothing back. One that was on the phone already and only comes into sight later, as when
  the app is let see all the photos and not only some, isn't new. From iOS 26 on, iOS says when each was added.
- **The original of each**, as it was taken: for a Live Photo its moment beside it (`IMG_1234.HEIC`, `IMG_1234.MOV`), and for a
  raw photo its JPEG and its raw file. What's been done to one since in Photos isn't sent. The original is what can't be
  made again.
- **All of a burst**, not only the one that Photos shows for it. Not what's in a shared album, which isn't only theirs, and
  not what's in the Hidden album, which iOS keeps from apps.
- **It's a backup, not a sync.** One deleted on the phone stays in Uncloud, and one deleted in Uncloud isn't sent again.

### Where they go

**Into `Camera roll/<year>/` in My files**, called what the phone calls them, last changed when they were taken. The year is in
UTC, and one with no date goes in `Undated`: the same rules as photos from an iCloud or Google export (`ExportPhotos.Year`), so
the two can be put together by moving year folders. They're ordinary files. Nothing else says what's there, so one that's
moved, renamed or put back from a backup is what it is wherever that leaves it.

- **Nothing is written over.** A name that's taken, because the camera's numbering has gone round, becomes `IMG_1234 2.HEIC`, and
  a Live Photo's two files always get the same.
- **Nothing is kept twice.** The host verifies the SHA-256 content of each matching file before saying it is already there, and
  remembers what it found for as long as the file is as it is, where it is (`.homebase/thumbnails/by-path`). Whatever else has the
  photo's name, such as a JPEG somebody made of it, it's still there.
  An answer that was lost, or a reinstall of the app, can be handled by checking the originals before sending their contents.

### Sending them

`/api/photos` ([PhotoEndpoints.cs](../src/Homebase.Server/PhotoEndpoints.cs),
[LibraryService.CameraRoll.cs](../src/Homebase.Core/LibraryService.CameraRoll.cs)), for up to 100 photos at a time:

| Request | What it does |
| --- | --- |
| `POST /api/photos/begin` | Says of each photo whether it's here already, and how much of each of its files has arrived. Refuses them all, before anything's sent, when the drive has no room. |
| `PUT /api/photos/{id}?name=&taken=&offset=&size=` | One file, as the body, from an offset on. The app sends 8 MB at a time, so a connection that drops costs what was on its way. |
| `POST /api/photos/finish` | Puts those that have all arrived in the camera roll, and says where. One that hasn't is said to be nowhere, and is sent again. A small JPEG comes with each, and how long a video is. |
| `GET /api/photos` | The camera roll, the last taken first, gzipped, with an `ETag`. It never opens the photos: with hundreds of gigabytes of them, that would be minutes. |
| `GET /api/photos/thumbnail?path=` | The small JPEG of one. |

- **They're gathered as uploads are**, out of sight in `.homebase/uploads`, under the same checks on room and the same day's grace,
  but marked as a phone's (`.photo`): a page doesn't offer to finish them, nor take one over.
- **A host put back from a backup** may be from before some photos were sent. `GET /api/photos` says which copy of the person's
  files it is (`library`), kept where no backup has it. Backup replies identify the generation too. When it changes, the phone
  checks previously backed-up photos again, even if the start date has since changed. A ledger from before content verification
  was introduced is also checked again.
- **The phone counts a photo as backed up only once the host says it's in the camera roll.**
- **The thumbnail comes from the phone**, since only a Mac host can make one of a HEIC and none can of a video. One for a picture that
  got there some other way is made on the host where it can be. They're in `.homebase/thumbnails`, named by the photo's content hash, size and
  when it was taken, so they stay with one that's moved, and go a month after it does. They're in backups, since a video's can't be
  made again.
- **`photos: true` in `GET /api/session`** is how the app knows a host takes them. Without it there's no switch.

### On the phone

- **`PhotoLedger`** (UncloudKit) keeps what's been sent, what was left out, and whether backup is on, by PhotoKit's identifiers, one
  account apart from another. It's in Application Support and kept out of the phone's own backup: on another phone the photos
  have other identifiers, and it would say of all of them that they're new. There, backup is off until it's turned on, and says so.
- **`PhotosModel`** does the sending: the last taken first, ten at a time and three at once, a video by itself. It waits for Wi-Fi
  unless **Use Cellular Data** is on, and when Wi-Fi goes it stops what's on its way, an original coming from iCloud included. When the host can't be reached it says so after a few tries and goes on trying. One the host refuses, such as a video there's no room for, is set aside while the
  rest go, and said.
- **The phone doesn't lock by itself** while the photos screen shows them being sent, since iOS would stop them.
- **Full access** to the photo library is asked for as backup is turned on. With only some allowed, those are backed up and the screen
  says it can see only some.
- What can't be got off the phone, such as an original iCloud won't give up, is counted (*3 couldn't be backed up*) and never passed
  over in silence.

### Leaving iCloud Photos

What somebody does on their side:

1. **Bring the library home**, one of two ways. Add an iCloud export
   ([README](../README.md#photos-and-files-from-icloud-and-google)), then start from the date of the export. Or set
   iCloud Photos to **Download and Keep Originals**, wait until the phone has all of them, and
   choose *Everything on this iPhone*. With Advanced Data Protection on, Apple's export leaves photos out, so it's
   the second way.
2. **Wait until the app says everything is backed up.** Running both for a while is fine.
3. **Turn off iCloud Photos** (Settings → their name → iCloud → Photos).
4. **Turn Photo Library off in the phone's iCloud Backup.** Otherwise the phone's backup starts
   holding the library instead.
5. **Know what stops.** Photos on a Mac or iPad no longer gets new photos, edits and albums stay on
   the phone, and an iCloud Shared Photo Library needs iCloud Photos.
6. **Turn on [Uncloud Backup](backup.md).** Without it, the host is the only copy apart from the
   phone.

### Sending them while the app is closed

Still to come. **iOS 26.1 added a way for exactly this.** The app hands Photos a `URLRequest` for each thing to send, with
[`PHAssetResourceUploadJobChangeRequest`](https://developer.apple.com/documentation/photokit/uploading-asset-resources-in-the-background),
and the system sends it when it judges the network, power and how the phone is being used are right. From time to time it wakes
the app's background upload extension (`com.apple.photos.background-upload`), which makes new jobs and acknowledges the ones that
have finished. On iOS 26.1 it's `PHBackgroundResourceUploadExtension`; iOS 27 replaces it with
`PHBackgroundResourceUploadJobExtension`. It doesn't run in the Simulator.

What it needs beyond what's built:

- **An endpoint that takes a photo in one request.** Nothing of the app's runs between a job and the next, and the extension sees the
  answer's headers and not its body. Dropped uploads start again unless the host follows
  [Resumable Uploads for HTTP](https://datatracker.ietf.org/doc/draft-ietf-httpbis-resumable-upload/), whose `104` has to get through
  `uncloud-tunnel` as well.
- **The ledger and the session shared** between the app and the extension: an App Group, and the Keychain group that's
  [already there](#the-code).

What others have found, in their own notes (read December 2026, and not tried here):

- **`BackgroundUploadURLBase`**, the one address the extension's `Info.plist` must have, needn't be the host's.
  [Umbrel](https://github.com/getumbrel/umbrel/blob/HEAD/clients/apple/ios/project.yml) tested another on an iPhone with iOS 26.6.1, and
  [Nextcloud](https://github.com/nextcloud/ios/pull/4279) ships one. Apple doesn't say so.
- It has to be inside `EXAppExtensionAttributes` as well as at the top, [says another](https://github.com/gvitolocs/SecretaryIOS/blob/HEAD/docs/media-library.md),
  who also found that jobs can get stuck until the extension is turned off and on.
- **With iCloud Photos on it may never run.** [A developer found so](https://developer.apple.com/forums/thread/822256) on iOS 26.4, and Apple
  called it a bug. Whether it's fixed isn't said.

So first a throwaway extension on a real phone with iCloud Photos on, against a real host: whether it runs at all, whether a job gets to a
household's address, and whether `allowsExpensiveNetworkAccess` is honoured.

## Decisions

1. **iOS 18 and later.** It covers almost every phone in use and everything this needs.
2. **TestFlight only,** with the household as internal testers. Not the App Store, so there is no
   demo host to keep up for App Review; one is needed only if the app goes to external testers.
3. **Thumbnails after the first version,** as the next thing after it: photos are most of what a
   family will look at on a phone, and that is where the first version will feel thinnest.
4. **iPhone and iPad.** One app, the same screens on both to start with.
5. **Photos are backed up while the app is open first,** on any phone it runs on, and through Photos'
   background upload later, on iOS 26.1 and up. Decided December 2026, as the simpler of the two.
6. **Originals, into `Camera roll`, and never deleted there** when they're deleted from the phone.

## Milestones

1. **Viewing** (built). Typed address, sign-in, browsing, Quick Look, sharing, sign-out, on iPhone
   and iPad. `UncloudKit` tests, and the server's `NativeClientTests`. On TestFlight for the
   household, uploaded by CI from `main`, once it is [turned on](#turning-on-testflight).
2. **Finish.** Finding the host over Bonjour, room left, the cache's size limit and its line in
   Settings, asking before large downloads and resuming dropped ones, the contract test in
   CI, `version` in `/api/health`.
3. **Thumbnails.** The server endpoint, and a grid for folders that are mostly photos.
4. **Uploading.** From Photos, from Files, and from the share sheet in other apps.
5. **Backing up photos.** Built: [while the app is open](#backing-up-photos), with the screen of them by
   day. Still to come: [while it's closed](#sending-them-while-the-app-is-closed), and the steps for
   [leaving iCloud Photos](#leaving-icloud-photos) in the README.
6. **The Files app.** The File Provider extension, with the change feed it needs.

Mail has its own phases, in [`mail.md`](mail.md#phases): reading and acting, writing, mail kept on
the phone, and notifications, all built.
