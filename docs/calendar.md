# Uncloud's calendar

Everybody has a calendar of Uncloud's own, kept at home, to make and change events in. They can also connect
the calendars they already have, such as Google, iCloud, Fastmail, Zoho and Proton,
and see them all together in one schedule, in the browser and in the iPhone app. Everybody can also share
a link that lets people outside the house book a time with them. The link offers only the times they're
free across all those calendars, and a booking goes into the calendar they chose, whose provider sends
the invitation.

It is not a calendar server. Uncloud doesn't serve calendars for other apps to sync with, and it
doesn't send mail yet ([the next parts](#phases)). Its connections to Google and the others all go outward, and the booking page is
opened the way a shared link is, through **Access from anywhere**.

This document is the design. Built so far are the engine (phase 2 below), in `src/Homebase.Core/Calendar`:
connecting Google, CalDAV and calendars' links, each person's copy and keeping it current, and repeating
events, with [`/api/calendar`](#the-api) to read it all; the web app's screens (phase 3), in
`src/homebase-web`: the schedule, its accounts, connecting each kind, and the switch under **People**, with
the Uncloud app on a computer catching a sign-in to Google; and [booking links](#booking-links) (phase 4), with
the pages people book from, and [answering invitations](#answering-invitations); and what becomes of it all when
somebody is turned off or deleted ([Everybody's own](#everybodys-own), phase 5); and [the iPhone app](#the-iphone-app)
(phase 6); and [Uncloud's own calendar](#unclouds-own-calendar) on the web and [keeping events](#keeping-events) from connected calendars in it (the first two parts of phase 8). Reading has been tested
against stand-ins for Google and CalDAV, and with one person's real Google and iCloud accounts. Booking and
answering, which write to calendars, have been tried only with the stand-ins so far. Fastmail,
Zoho and Proton haven't been tried yet ([What's left to try](#whats-left-to-try)). The spike of signing in to Google from a computer that
isn't the host is done ([What the spike found](#what-the-spike-found)). Asking Google to review
Uncloud's app comes last.

- [Decisions](#decisions)
- [The shape of it](#the-shape-of-it)
- [Connecting calendars](#connecting-calendars): [signing in through Google](#signing-in-through-google)
  and [Proton](#proton)
- [Keeping a copy](#keeping-a-copy), [where it's kept](#where-its-kept) and
  [what's left to try](#whats-left-to-try)
- [Uncloud's own calendar](#unclouds-own-calendar), and [keeping events](#keeping-events) from the rest in it, with
  [deleting past ones](#deleting-past-events) from where they were
- [The schedule](#the-schedule) and [answering invitations](#answering-invitations)
- [Booking links](#booking-links): [meeting types](#meeting-types), [free times](#free-times),
  [the booking page](#the-booking-page), [booking](#booking),
  [cancelling and rescheduling](#cancelling-and-rescheduling), [confirmations](#confirmations),
  [blocking out the time](#blocking-out-the-time), [video links](#video-links) and [keeping it from being abused](#keeping-it-from-being-abused)
- [Everybody's own](#everybodys-own)
- [The API](#the-api), [the web app](#the-web-app) and [the iPhone app](#the-iphone-app)
- [Licences](#licences), [Still open](#still-open) and [Phases](#phases)

## Decisions

| | Decided |
| --- | --- |
| What it is | A calendar of Uncloud's own, and one schedule of it and the calendars people already have, with a copy of those kept at home, and booking links that book into any of them. Not a calendar server. |
| Uncloud's own calendar | One for each person, there without connecting anything ([Uncloud's own calendar](#unclouds-own-calendar)). A click on the schedule makes an event in a small card where it was clicked (1B), and **More options** opens the rest in the panel at the side. Decided December 2026. |
| Events from connected calendars | Connecting one asks, as a step after signing in with the real numbers on it (2A), whether to add its events to Uncloud's own (on to start with) and whether to delete past ones from the provider (off), and says what would be lost when the second is on without the first. One choice for each account, under **Accounts** (3A). Both go on being done. Never deleted: what the person invited others to, and what repeats and hasn't ended ([Keeping events](#keeping-events)). Decided December 2026. |
| Reminders | An event of Uncloud's own reminds its person of it, as many times as they say, with a usual one for new events. On a computer that's in the web app while it's open, and on the iPhone it's a notification ([Reminders](#reminders)). Decided December 2026. Built for both. |
| Guests | An event of Uncloud's own asks guests: people at home have it in their own calendar to answer there, and anybody else is emailed from the person's own Mail account, as bookers are when a meeting is booked into it (4B) ([Guests](#guests)). Decided December 2026. Built for the web. |
| Whose calendars | Each person's own. Every Uncloud account connects its own calendars, and nobody else can see them, as with Mail. |
| Which calendars, first | Google, signed in to through Google. iCloud, Fastmail and Zoho over CalDAV, with app passwords. Proton through its share link, read only. Outlook and Microsoft 365 later. Decided December 2026. |
| The schedule | Day, week, month and a list, every calendar together, each marked with its color. Events of Uncloud's own are made and changed here. Others are in their provider's own app, but for two things: an invitation is answered from here, and a booking cancelled. Decided December 2026. |
| Booking links | Meeting types, each with a length, weekly hours, buffers, minimum notice, how far ahead people can book, a limit per day and a few questions, and each with its own link. The booker gets a link to cancel or reschedule. |
| Their addresses | Readable: `/book/<name>/<meeting type>`, such as `/book/ethan/30-minutes`, with a name each person chooses, not random tokens ([The booking page](#the-booking-page)). Decided December 2026. |
| Proton | Part of the schedule and of busy times, and nothing more: nothing is ever written to it. Decided December 2026. |
| Who has it | Off until an administrator turns it on for a person, under **People**, as Mail is. Decided December 2026. |
| Confirmations | The provider's own invitation. A booking is written to the calendar the person chose, with the booker as a guest, and Google, iCloud or Fastmail emails the booker an ordinary invitation. One booked into Uncloud's own calendar is emailed from the person's Mail account, and without one has the booker's page and a calendar file. Decided December 2026. |
| Video links | An Uncloud call of its own ([calls.md](calls.md)), for an event or each booking. Google Meet, made for each booking, when it's booked into a Google calendar. Otherwise a fixed address the person types, such as their Zoom room. Decided December 2026. |
| Not in the first version | Bookings with several Uncloud people at once or in turn, reminder emails, and paid bookings. Decided December 2026. |
| Where the work is done | On the host: copying calendars, keeping them current, expanding repeating events, working out free times, and booking. Both apps draw their screens from one API. |
| Screens | Uncloud's own, in the web app first and then the iPhone app, as with Mail. |
| Libraries | Ical.Net for iCalendar and repeating events, NodaTime for time zones, both permissive ([Licences](#licences)). CalDAV and Google's API over plain HTTP. |

## The shape of it

```text
Google ── Google Calendar API ──┐
iCloud, Fastmail, Zoho ─ CalDAV ┼──▶  the calendar engine (Homebase.Core)  ──▶  each person's copy,
Proton ── its share link ───────┘            on the host                        meeting types, bookings
                                                  │                                      │
                                                  ▼                                      ▼
                                     /book/<name>, the booking pages,     /api/calendar, through the tunnel
                                     for people without an account          ├──▶ the web app (React)
                                                                            └──▶ the iPhone app (SwiftUI)
```

- **The engine** is part of the server, beside Mail's. For every connected account it keeps a copy of
  every calendar's events, keeps it current, and writes bookings back. Uncloud's own calendar is kept beside
  those copies, so everything that reads them reads it too.
- **Free times are worked out on the host**, from the copy, so the booking page never waits on Google
  or iCloud to show a month. A booking checks with the provider once more before it's kept.
- **The apps** ask the host for what's in a week and for the person's meeting types. Neither talks to
  Google or iCloud, and neither needs any calendar code.

## Connecting calendars

| Provider | How | Read | Booked into | Notes |
| --- | --- | --- | --- | --- |
| Google | Google's Calendar API, signed in to through Google with Uncloud's own app | Yes, only what changed each time (sync tokens) | Yes. Google sends the invitation. Meet links. | [Below](#signing-in-through-google). Needs Google's review of Uncloud's app. |
| iCloud | CalDAV, app-specific password | Yes | Yes, if iCloud emails guests outside iCloud ([Still open](#still-open)) | |
| Fastmail | CalDAV, app password | Yes | Yes, if Fastmail emails the guest | Fastmail's app passwords are limited to what they were made for, so one made for mail may not open calendars. |
| Zoho | CalDAV, application-specific password | Yes | Yes, if Zoho emails the guest | |
| Proton | Its share link, an iCalendar feed | Every so often | No | [Below](#proton). |
| Anything else with CalDAV | Typed in | Yes | If it emails the guest | |
| Outlook, Microsoft 365 | Microsoft Graph, signed in to through Microsoft | | | Later. |

Connecting a CalDAV account asks for the address and the password, guesses the server from the
address (with the same guesses Mail makes), finds the calendars from there (the account's principal,
then its calendar home, then each calendar in it), and keeps the account only once that has all
worked. A refusal is put into words: an app password wanted, a wrong password, a server that can't be
found. Somebody whose mail account at the same provider is already connected is offered its address
to start from, though not its password, since an app password may be limited to mail (for the web app
to do).

- **Finding the calendars** starts at the address typed, if it says where on the server; then
  `/.well-known/caldav`, where every CalDAV server is meant to answer; then the server's root.
  Calendars of tasks, and iCloud's subscriptions to calendars elsewhere, which have nothing in them to
  read, are left out.
- **Only over `https`**, with a certificate that's good, and never this computer itself, checked where
  a name leads as it's connected to, as Mail does. A server on the home network is fine when somebody
  names it, but one on the internet can't send Uncloud there.
- **A password goes only to the HTTPS host and port configured for the account.** iCloud accounts
  can also follow discovery to Apple's numbered CalDAV hosts, such as `p52-caldav.icloud.com`, on
  the default HTTPS port. A server that points anywhere else is refused, saying where. A server typed
  in that belongs to a service Uncloud knows is connected as that service.
- **A provider that stops taking what Uncloud has** isn't asked for ever, which can lock an account.
  Google ending a sign-in stops it at once; a CalDAV password stops after three refusals in a row,
  since iCloud now and then refuses a good one. The account says it has to be connected again, the
  host remembers that when it restarts, and connecting it again, the same way, keeps its copy and what
  was chosen for its calendars.

The password, Google's refresh token and Proton's link are each kept sealed with `host.key`, with the
person's id and the account's id as additional data, as Mail's passwords are.

Each calendar has three settings of its own:

- **Shown** in the schedule or not. A calendar unticked in Google Calendar starts out not shown.
- **Busy**: whether its events stop people booking those times. On for calendars the person owns, off
  for ones they only subscribe to, such as holidays or a colleague's shared calendar, which is what
  somebody would usually want. Either can be changed.
- **Color**, one of sixteen: the eight Mail uses, then eight more (`CalendarColors`). White words read on
  every one, in light and dark alike. A new calendar takes the first that none of the person's others has.

### Signing in through Google

Google's calendars can't be reached with an app password: CalDAV and the Calendar API both want a
sign-in through Google. So Uncloud has an app of its own with Google, as it has with Dropbox.

- **The review.** Calendar scopes are *sensitive* to Google, not *restricted* as Gmail's are. Google
  reviews the app (a homepage and privacy policy on uncloud.life, a video of it in use, and why each
  scope is needed), but there's no yearly security assessment, which is what kept Mail on app
  passwords ([mail.md](mail.md#still-open)). The scopes asked for are `calendar.readonly`, to list
  a person's calendars and read their events, and `calendar.events`, to add events. The spike signed
  in with those two, and Google's page had calendar access ticked already.
- **Before the review is through**, Google shows a warning that it hasn't verified the app, and lets
  at most 100 people sign in, counted across every Uncloud, since it's one app. That's enough to build
  it with, not to sell it with. An app still marked *testing* is worse: its sign-ins stop after 7 days.
- **The way back, on the host.** Uncloud's Google app is of the kind Google calls a desktop app,
  signed in to with PKCE, which Google lets return to `http://127.0.0.1` on any port. On the host's
  own computer, that's Uncloud itself, and the sign-in finishes on its own.
- **Finishing it is only for whoever started it**, in their own session, wherever the address came
  from. On the host, Google sends the browser to
  `http://127.0.0.1:5210/api/calendar/accounts/google/return`, which may have no session, since the
  person may have Uncloud open as `localhost` or by its name. So that address finishes nothing
  itself: it takes the browser back to where the sign-in was started, and it's finished there. If a
  state alone were enough, somebody could start a sign-in, send the link to somebody else, and have
  their calendars once they'd approved it. A sign-in lasts 15 minutes and is kept in memory alone.
- **Uncloud's client IDs** are built into the host from CI's secrets, as GIPHY's keys are
  ([Uncloud's Google apps](technical.md#unclouds-google-apps)). Without them, Google isn't offered,
  and its calendars can still be read by their secret addresses.
- **Disconnecting tells Google**, which takes Uncloud's access away, unless somebody else on the host
  has the same Google account connected: Google takes back every sign-in to an account at once.
- **When Google can't be told**, such as with the internet down, it's told again every half hour and when
  Uncloud starts, for a week. The token is kept for that in `google_leaving`, sealed with the Google
  address it's for, and forgotten once Google has been told, once somebody here connects that account
  again, or at the end of the week, when the log says so. No longer, because it would also end a sign-in
  the person has made since to an Uncloud of their own. It's in the nightly backup with the rest of the
  control database: a host put back within the week finishes it, and one put back later forgets it.

#### From another computer

This is the usual case: the host is a Mac mini in a cupboard, and people connect Google from their
own laptop or phone. It's the part the spike is for, since how it feels decides whether Google is
something people manage to connect.

What can't be done, and why:

- **Returning to the host's own address.** Google returns a desktop app's sign-in only to `127.0.0.1`
  or `localhost`. A web app's sign-in can return to an address on the internet, but only to addresses
  registered beforehand, and every host's is different. And a web app's code can only be exchanged
  with a client secret, which can't be kept secret in software everybody runs.
- **A relay at uncloud.life**, as Dropbox has. It would have to send the sign-in to an address taken
  from the request, which is the one thing [dropbox-relay.md](dropbox-relay.md) shows a relay must
  never do.
- **Google's copy-the-code page**, which it ended in 2022.

What might, each tried by the spike ([below](#what-the-spike-found)):

1. **Paste the address.** The browser is sent to `127.0.0.1` on whatever computer it's on, where
   nothing answers, and the address it shows holds the code. Uncloud asks for that address to be
   pasted back, as **Add files** asks for Dropbox's code. It's safe for the same reason: the code is
   worth nothing without the verifier, which never leaves the host. It works from any computer, but
   asks people to copy something from a page that looks broken. **Works**: easy on a Mac, and on an
   iPhone too, though slower.
2. **The Uncloud app catches it.** A computer that syncs with the host already runs the Uncloud app,
   which could listen on `127.0.0.1` for the moment of the sign-in, take the code and send it to the
   host it's paired with. Nothing to copy, and the sign-in ends on a page that says it worked. Only
   for computers with the app. **Works**, as quickly as on the host itself.
3. **The iPhone app signs in.** Google's iPhone kind of app returns to the app itself, which would
   hand the code to the host, to exchange with the verifier it made. Nothing to copy. Whether Google
   allows a code from that kind of app to be exchanged by a server is for the spike to find out.
   **Works**: the host finished it, and can stay signed in.
4. **Google's sign-in for devices**, where the host shows a short code and a person types it in at
   google.com/device. Nothing to copy, from any computer or phone, but Google lists the scopes it
   allows there and calendars aren't among them. **Not tried**: the three ways above cover every
   computer and phone, and Google's own list rules it out.

Whichever work, the web app offers the best one there is: the app's if it's running on that
computer, otherwise pasting, and on the iPhone its own.

In the web app, Google opens in a tab of its own, and the page that opened it stays where it was, with a
field to paste the address in and a link to the same sign-in for a browser that blocked the tab. It asks
the host every couple of seconds whether that sign-in has been finished, so one that's caught closes the
field by itself. Built.

#### What the spike found

December 2026, from one Google account with 3 calendars (its primary one, one made in Google
Calendar, and one of Google's own, such as holidays or birthdays) and 422 events, signed in to through
[`tools/calendar-spike`](../tools/calendar-spike) with a MacBook playing the host:

| Way | From | Connected | Seconds after Connect |
| --- | --- | --- | --- |
| On the host itself | A browser on the MacBook | Yes | 7 |
| The Uncloud app catches it | A browser on the MacBook, with the spike's `catch` playing the app | Yes, with nothing to copy | 6 |
| Paste the address | Firefox on the MacBook, with nothing catching the sign-in | Yes | 11 |
| Paste the address | Safari on an iPhone | Yes | 40 |
| The iPhone app signs in | Chrome on the MacBook, the address taken from its developer tools, as the iPhone app would take it itself | Yes | Not comparable |
| Sign-in for devices | | Not tried | |

- **Pasting works, and isn't hard.** The page that wouldn't open showed only `127.0.0.1`. Tapping the
  address bar showed the whole address, and copying it and pasting it back was easy, on the iPhone as
  on the Mac. One line on Uncloud's page was enough to say what to do.
- **But on a phone it's slow**: 40 seconds against 6 or 7 when the sign-in is caught. That's what the
  iPhone app signing in itself saves.
- **The iPhone app can sign in for the host.** A sign-in begun as Google's iOS kind of app, with the
  host's challenge, came back to that app's own address. The host exchanged it with its verifier and
  no client secret (an iOS app has none), and refreshed it afterwards with the same client ID. So the
  iPhone app opens Google's page, takes the address Google sends back to it, and hands it to the host:
  nothing to paste. Whether Google's rules are content with a host using a sign-in made as the iPhone
  app is for its review to confirm ([Still open](#still-open)).
- **The app catching it is as quick as the host's own**, and the person never sees a broken page.
- **Google's side was the same every time**: calendar access ticked already on its page, both scopes
  granted, and a refresh token that worked.
- **A refresh token works only with the app it was given to**, so each Google account keeps which of
  Uncloud's Google apps it was signed in through: the desktop one, or the iPhone one.
- **Not tried**: pasting in Safari and Chrome on a Mac, Edge on Windows, and Chrome on an iPhone, and
  Google's sign-in for devices.

So: on a computer, the app's way where the Uncloud app is running, and pasting elsewhere; on an
iPhone, the iPhone app's own sign-in; and in Safari on a phone without the app, pasting.

#### The Uncloud app catching it

Built: `SignInCatcher` in `src/Uncloud.Desktop.Core`, and `POST /api/sync/computers/sign-ins` on the host.

The page and the app don't look for each other, which a browser makes hard and a web page shouldn't be able to
do. Both already know the host, and it tells the app.

- **The app asks the host** whether somebody is signing in to Google, with one request kept waiting, 20
  seconds at a time. It signs the request with the computer's own Syncthing key, as it does to ask where its
  folders go, so the host knows which computer it is and whose. It's told only of sign-ins started by the
  account that computer was added to, and only where Google will send the browser: `http://127.0.0.1` and the
  host's port. Not the state, the code or who's asking.
- **The app listens there only while one is under way**, on `127.0.0.1` alone, and stops as soon as it's
  finished or has run out, 15 minutes at most. An address that isn't `127.0.0.1` and Uncloud's own return path
  is refused. If something else on the computer has the port, the app leaves it, and the address is pasted as
  anywhere else.
- **It finishes nothing itself.** It sends the browser on, with what Google gave it, to the return path at the
  one address this computer was added at. That address was chosen when it was added, and comes from neither the
  browser nor the host's answer, so a page that finds the app listening can't have it send anybody anywhere
  else. From there it's as on the host itself: the sign-in is finished only in the session of whoever started
  it, if need be by going on to the address they started it at.
- **Somebody else's browser on that computer**, or a link to Google somebody was sent, gets no further than it
  would without the app: the host finds the session isn't the one that started it, and connects nothing.
- **The page needs to know none of this.** It asks the host whether its sign-in has been finished, wherever
  that was, and has a field to paste the address in all the while.

### Proton

Proton Calendar has no API and no CalDAV. What it does have is a link for each calendar (**Share**,
then **Share with anyone**), which is an iCalendar feed of the whole calendar, or of busy times only.
Somebody pastes that link into Uncloud, and Uncloud reads it every so often.

- **It shows in the schedule and counts as busy** for bookings, like any other calendar.
- **That's all it does.** Nothing is ever written to it, bookings included. Somebody whose only
  calendars are Proton's sees them in the schedule, and takes bookings once they've connected another
  calendar to book into.
- **The link is a secret**: anybody with it can read the calendar. It's kept sealed like a password,
  and never shown again once pasted.

The same way of connecting takes any calendar's iCalendar address, such as Google's *secret address
in iCal format*, read only. That's how somebody can show a Google calendar, and count it as busy,
without signing in through an app Google hasn't reviewed yet.

## Keeping a copy

Every event of every connected calendar is copied to the host and kept current. The schedule and free
times are read from that copy, so both are quick and still work while a provider is slow, and the copy
is in the nightly backup with the rest of the person's things.

Built. How often is in `CalendarOptions`.

- **Google**: everything once, then only what changed, every 2 minutes. Google can call an address
  when something changes instead, but that needs Google to reach the host ([Still open](#still-open)).
  Everything once is quick: 422 events in about a second and a half, in one page per calendar.
- **A calendar Google won't say what changed in** is copied whole each time. Google's own calendars,
  such as holidays and birthdays, refused the sync token they'd just been given, every time the spike
  asked (410, *a full sync is required*), and Google's free/busy didn't answer for them either. They're
  small (317 events, one page), and don't count as busy unless somebody says so. Any calendar Google
  answers 410 for is copied whole again, as Google says to. One it answers so twice running is looked
  at every 15 minutes instead of every 2, its token tried first each time. Copied whole again, an event
  that's the same keeps its id, and isn't a change.
- **Calendars shared with the person as busy times only** have no events to read, so they're left out.
- **CalDAV**: what changed, where the server offers it (`sync-collection`), every 2 minutes; otherwise
  each calendar's tag, and the events whose tags changed. When nothing has, that's one request for the
  whole account.
- **Share links**: the whole feed, every 15 minutes, unless it hasn't changed. Google makes its feeds
  afresh each time, with a new time stamp on every event, so those stamps don't count as a change. An
  answer that isn't a calendar, such as a page saying the link has been turned off, is a problem to
  say, never a calendar with nothing in it.
- **Opening the schedule** asks for a fresh look straight away, unless there was one in the last 30
  seconds (2 minutes for a share link). These figures are where to start, and kept in one place to
  change.
- **When something goes wrong** it's tried again after 30 seconds, then twice as long each time, up to
  half an hour, or as long as the provider asks. One calendar that can't be read says why and leaves
  the account's others to be.
- **Repeating events** are kept as the provider has them, a rule and its exceptions, and expanded on
  the host for whatever range is asked for, each in its own time zone, so a weekly 9 o'clock stays at
  9 o'clock either side of a change of clocks. Ical.Net works out the rule on the event's own clock,
  and NodaTime places each time on the world's. A time a change of clocks skips is an hour on, and one
  it repeats is the first. A rule that gives a time every second or minute isn't followed, since
  nobody's calendar has one and working it out can keep the host busy for minutes.
- **Time zones are known by their many names**: IANA's, Windows's, which Outlook writes, and IANA's
  with something in front. One nobody else knows is taken as a place whose clocks do what the
  calendar says its do.
- **An event that can't be read** is kept as it came and costs only itself.
- **Only what the provider says is gone is gone.** An event a CalDAV server can't give just now is kept
  as it was and asked for again, a calendar that's suddenly empty is asked about twice, and an account
  that says it has no calendars isn't believed. A calendar the server can't describe just now stays as
  it was and says so, while the account's others go on being kept current. When iCloud moves an account to another of its servers,
  its calendars are the same ones, with what was chosen for them.
- **What's deleted at the provider** is gone from the copy at the next look, but for past events, which stay in Uncloud
  unless the person has said otherwise ([Keeping events](#keeping-events)). Nothing is ever deleted from a provider but a booking
  that's cancelled, what blocked out its time, and [past events](#deleting-past-events), for somebody who has asked for that.
- **Disconnecting an account** stops it and deletes its copy, but for its events when they're [kept](#keeping-events), and gives back the room that took: SQLite would
  otherwise keep it, with the events still in the file. Bookings already made stay in the
  calendar they went into.

## Where it's kept

```text
<host root>/users/<id>/
  .calendar/
    calendar.db       calendars, Uncloud's own among them, every event as the provider sent it, where each copy has got,
                      meeting types, bookings, and the numbered changes
```

- **In the person's own folder**, as Mail is, so it counts towards their storage, and it's hidden the
  same way: listings leave out names starting with a dot, `PathPolicy` refuses any path through one,
  and synced folders keep it out.
- **In the nightly backup**, copied with SQLite's online backup, as `chat.db` is, and put back in its
  owner's folder when a host is rebuilt. It's not an index that can be made again: the events of Uncloud's own
  calendar, what was chosen for each calendar, meeting types and bookings are kept nowhere else. One person's that can't
  be read leaves the backup made, and said to be partial. Built.
- **Events are kept as the provider sent them**, iCalendar text or Google's JSON, with what the
  schedule needs (when, which calendar, whether it's busy) beside them. A newer Uncloud that reads
  events better reads them again as it opens the copy, without asking the provider
  (`CalendarReading.Version`).
- **Nothing that unlocks an account is here.** Passwords and tokens stay sealed in the control
  database, in `calendar_accounts`.

In the control database, so that a booking page can find whose it is without opening everybody's
`calendar.db`, as `share_links` does for shared links:

```sql
calendar_accounts(id, user_id, provider, address, name, server, username, sealed_secret, google_app,
                  created_at, status)                -- google_app: desktop or ios, the app a Google
                                                     -- token was given to, which alone can refresh it
                                                     -- name: what a calendar kept by a link is called
                                                     -- status: ok, or sign_in once it has to be
                                                     -- connected again
booking_names(name, user_id, current, created_at)   -- name: lowercase; current: the one links are
                                                     -- made with, the others lead to it. Kept, with
                                                     -- nobody's id, once its owner has gone
booking_manage(token_hash, user_id, booking_id)      -- the booker's link to cancel or reschedule
google_leaving(id, sealed, created_at)               -- a Google sign-in still to be taken back, its
                                                     -- account having gone: sealed is whose it is at
                                                     -- Google, and the token. Forgotten within a week
```

In `calendar.db` are what becomes of each account's events, in `keeping`; which of the own calendar's were somewhere else, with what that sent,
in `kept`; those never to be deleted from their provider, in `spared`; the person's `meeting_types`, each with its settings as JSON (`MeetingSettings`); their
parts of the address, with the ones they had before, in `meeting_paths`; `bookings`, each as it was when it was
made; `blocks`, where else each one's time is blocked out; the reminders that have been seen, in `reminded`; and what's to be emailed to guests, in `letters`
([Guests](#guests)). All of it built.

### What's left to try

The engine's tests run against a small CalDAV server laid out as iCloud's is and a stand-in for
Google's API. Both answer as their documents and the spike say, which isn't the same as the real
ones.

Tried, December 2026, on a Mac mini host running a build of main, from the web app's own screens:

- **Google, with Uncloud's own clients**: works, finished by pasting the address. So Google takes the host's
  own address to come back to, on its own port and with a path, which the spike's sign-ins didn't have.
- **iCloud**: works, from an address and an app password.

Before Calendar is turned on for anybody who isn't helping to try it, each of these should be tried too:

- **Fastmail and Zoho over CalDAV**: that the calendars are found from an address and an app password.
  Zoho's CalDAV address, `calendar.zoho.com/caldav/`, is the least certain.
- **Deleting past events, with a real Google account and a real CalDAV one**, on an account that doesn't matter first: that they go and stay in
  Uncloud; that nobody is emailed; what whoever asked the person to one sees; that one changed a moment before isn't deleted; and
  that iCloud, Fastmail and Zoho take `Schedule-Reply`.
- **What's easy to miss**, with any of them: that a change made at the provider shows here within a few minutes,
  and repeating events with exceptions across a change of clocks.
- **Pasting Google's address in each browser**: Safari and Chrome on a Mac, and Edge on Windows. It has worked
  once, in a browser that wasn't noted.
- **Booking and answering, with a real Google account and a real CalDAV one**: that a booking is in the calendar
  with its Meet and Google's email reaches the booker, that moving and cancelling it do too, and that an answer
  given here shows at the provider and reaches whoever asked, for one event, one time of a repeating one, and all
  of it. iCloud, Fastmail and Zoho emailing a booker from outside their own service can wait
  ([Still open](#still-open)).
- **Blocking out the time, and more than one invitee, with real accounts**: that a block is there, private, and follows
  its meeting, in Google and in iCloud; what somebody an iCloud calendar is shared with sees of it; and that everybody
  invited gets the email.
- **A booking into Uncloud's own calendar**: that the booker's calendar file opens in Google Calendar, Apple's Calendar and
  Outlook, with the link in its notes.
- **Reminders from outside the page**: that the browser asks once, and shows them while Uncloud is behind something else, in Safari, Firefox and
  Edge. Chrome on a Mac does.
- **Waking the iPhone**, on a phone: that a meeting made on the web while the app is closed is reminded of on time, and how
  often Apple lets that through. The simulator can't be sent a notification that shows nothing.
- **The iPhone app**, on a phone: signing in to Google from it, with Uncloud's own client, and a **New booking** that
  comes through Apple and opens what's been booked. The relay at uncloud.life has to be the one that knows
  `kind: "booking"`, from the same version or later: an older one says *New mail*.
- **The Uncloud app catching it**, from a Mac that syncs with the host: that it finishes with nothing to paste,
  and that the tab ends in Uncloud. Both the host and the app on that Mac have to be 0.1217 or later.
- **Proton's share link**: what it holds, and how soon a change shows in it.

## Uncloud's own calendar

Everybody with Calendar on has one, called **Uncloud**, without connecting anything. Built for the web, as the user chose from
drawn options in December 2026 (`OwnCalendar`).

- **Made with a click** on an empty time in the day or the week, or on **New event**. The click puts the event there, an hour long,
  with a small card beside it for its title and times. **More options** opens everything else in the panel at the side, with what
  was typed: all day, how it repeats, where, notes, and whether it **counts as busy**.
- **Opened like any other**, with **Edit** and **Delete**. Changing or deleting one that repeats asks whether that's **This one**,
  **This one and later** or **All of them**.
- **It repeats** every day, weekday, week, month or year, the forms a to-do's does (`RepeatRule`), and can stop on a day.
  One on the 31st skips a month without it, as calendars everywhere do, where a to-do is on its last day instead.
  Changing one time of it leaves the rest. Changing it from one time on makes two events: what it was until then, and what it is
  since. Changing all of them leaves what was changed of a single one as it was, unless the days it's on change too.
- **Moving it is what the form says it is.** Where it repeats by the day it's on, it follows that day: every Monday's, moved to a Tuesday, is
  every Tuesday, and the 30th of every month, moved to the 31st, is the 31st of those that have one. Days chosen apart from it, such
  as every weekday, stay, and only the one that was moved goes. It's on as many days as it was, so its last day moves if it must.
- **On its own time zone's clock**, where it was made, so a weekly 9 o'clock stays at 9 when the clocks change. One that repeats stays on that
  clock when it's changed from another, and the form shows its times there, saying where. One that doesn't goes by the clock of whoever moved it.
- **Two tabs open on one event** don't write over each other: each change says which version it was made to, and one
  made to an older version is refused, saying to look again. One sent twice, its answer having been lost, is made once, by
  an id the page chose.
- **It's a calendar like the rest**: shown or not, busy or not, with a color, under **Accounts**, where it comes first and has nothing to
  disconnect. Its times count against [booking links](#booking-links), which can book into it, and
  [time can be blocked out on it](#blocking-out-the-time).
- **A meeting booked into it** can be cancelled from here, and moved or cancelled by its booker, as in any other. Its booker, and whoever
  they invited, are emailed from the person's Mail account that it's booked, moved or cancelled, as a provider would
  ([Guests](#guests)). It can't be changed here, since that's what its booker was given a time for.
- **Without Mail**, nobody is emailed from it. The booker's page says there's no confirmation email, and has **Add to calendar**
  as its main button: the file has their link in its notes, for cancelling or rescheduling. Choosing it for a meeting type says so, and it's
  what a new one starts with only when there's no other to book into.

It's in `calendar.db`, as a calendar whose account is `uncloud`, with its events written as iCalendar as a CalDAV
server's are. There's no row for that account in the control database, since it has no password and nothing to sign in to. It's made when the
database is opened, if it isn't there. **It's never thrown away as a copy would be.** Uncloud forgets the calendars of accounts that
are gone, which an older version put back on the host would take this to be, so the database itself refuses to let that one row go
(the trigger `keep_own`). That older version would find this calendar never copied, and so offer no times on booking links that check
it, which is most: none rather than times that may be taken, until the newer version is back.

### Reminders

Nothing else reminds anybody of an event that's only in Uncloud, so Uncloud does (`Reminding`, `CalendarReader.Reminders`). Built for the web, as
the user chose from drawn options in December 2026.

- **Each event has its own**, up to five, at most 4 weeks before it: when it starts, 5, 10 or 30 minutes, an hour, a day or a week before, or so
  many of any of those. For a repeating event they're changed as the rest of it is: for one time, that and later ones, or all.
- **A usual one for new events**, under **Accounts** with Uncloud's calendar: 10 minutes before until somebody says otherwise, and **None**
  for not at all. A meeting booked into the calendar has it too, being new.
- **An all-day event is reminded of in the morning**, at 9 on the day or so many days before, or at a time of somebody's own. Made all day, an
  event's reminders become as many days before, and the other way round.
- **Days before are the clock's.** A day before something at 9 is 9, though the clocks changed between.
- **In the web app**, a card comes up over whatever page is open, with **Open** and **Dismiss**, and stays until one of them is pressed
  or the event is over. Opening Uncloud later than that shows it then. Only the last of an event's is shown. One seen on one
  computer is gone from the rest, within a minute or when they're next looked at, and from the browser's other tabs at once. What's been
  seen is of an event at its time: a meeting moved by whoever booked it is told of again. An all-day
  one's are by the clock, so nine in the morning seen in New York has been seen in Los Angeles.
- **Over an open panel**, such as an event being written, it's on top of that, beside a panel at the side or over its top where there's no
  room, clear of its buttons, with only **Dismiss** until the panel is shut, so what's being typed there isn't lost. Clicking the browser's notification then only brings Uncloud to the front.
- **Only the person's.** The page says whose it's asking for, so a tab left open while somebody else signs in to the browser neither
  shows that person's nor says they've seen any, and signing out takes down what the browser was showing.
- **From outside the page too**, as the browser's own notification, when Uncloud is behind another window or tab, if the person has said it
  may. The browser asks them the first time they save an event with a reminder. With Uncloud open in several tabs, one that's in front
  is the one that says it, and the rest don't. It's between the page and their
  own computer: nothing is sent to Apple, Google or anybody else. A browser allows it only over HTTPS or on the host itself.
- **With no Uncloud open, nothing comes** on a computer. A browser may also put a tab that's been left for long to sleep. The iPhone app
  reminds on its own ([The iPhone app](#the-iphone-app)).
- **None for what had gone by** when the event was made, or when it was last moved or its reminders changed: whoever did that knows of it.
  A new name, place or note, or a change to another time of a repeating one, doesn't take away one that hasn't been seen. A meeting somebody
  books or moves is when they said, so that's told of however late.
- **Only Uncloud's own events.** Another calendar's own app reminds people of what's in it. Its reminders aren't brought along when its
  events are kept, since it may still be giving them.

Each is an alarm inside its event (`VALARM`), in minutes before it starts, less than none for an all-day event's own day. The host works out when
each is due, where the person is (`CalendarReader.Reminders`), and the page asks it every minute and whenever something changes. It's told of those coming
within the hour, so one comes on time, by the host's clock, even when the host can't be reached just then. What has been seen is in
`reminded`, in `calendar.db`: of each event, or each time of one that repeats, every reminder up to a moment. It goes with its event, or some time after that's over. An
older version put back on the host leaves reminders be, but for those of an event that's changed there, which it loses.

### Waking the iPhone

iOS says a reminder from what the app last heard is coming. A meeting made on the web, booked, moved or cancelled while
the app is closed would be missed, or said at the time it had. So the host has the phone look again (`ReminderWatch`):

- **What's coming is looked at** each time something could have changed it: an event, a booking, or any change to the
  person's notes and files, where their to-dos are ([notes.md](notes.md#reminders)). It's also looked at every 15 minutes,
  for a file that came from a synced computer.
- **The phone is woken only when it's different** in something still to come that a reminder says: an event or a to-do, its
  time, its name or its place. Apple lets through only a few of these an hour, so none is spent on notes, guests or colors.
  Somebody's phones are woken at most once a minute.
- **Once a day whatever happens,** if anything is coming: a phone has a week's reminders, and whoever never opens the app
  would run out of them.
- **Through the relay** Mail uses, with `kind: "reminders"`, which shows nothing on the phone and says nothing of what
  changed ([mail-push.md](mail-push.md)). One the relay or Apple couldn't take is sent again at the next look, unlike a
  notification, since nothing else would make up for it, and even if nothing is coming any more: the phone still has what was.
- **The host doesn't know where the phone is**, so it counts an all-day event's morning, or a to-do's time, as still to come
  until it has come everywhere.
- **Phones** register with `PUT /api/reminders/device` (`reminder_devices`), for everybody, with Calendar or without, and go
  with the sign-in or with **Reminders** turned off.

**It isn't certain.** iOS doesn't wake an app somebody has swiped away in the app switcher until they open it again, nor one
with **Background App Refresh** off, and it may hold these back on a low battery. Then a reminder made or moved since the app
was last open can come late, or as it was.

### Guests

An event of Uncloud's own can have guests (`OwnGuests`, `CalendarPost`). Built for the web, as the user chose from drawn options in December 2026.

- **Asked by name or by address**, in one field with each as a chip. Typing offers people at home whose Calendar is on, marked **At home**,
  and then people from the person's mail. A whole address can be typed or pasted, with or without a name before it. At most 100.
- **People at home** have it in their own calendar, at once, with **Accept**, **Maybe** and **Decline**, which answer all of it. It's
  theirs to be reminded of, by their own usual reminder, but not theirs to change, and who's invited is up to whoever invited them. It
  goes from their calendar when they're no longer invited or it's deleted, and when whoever invited them is gone, disabled or without
  Calendar, since there's nobody to answer then. It's back when they are.
- **Everybody else is emailed** from the person's own Mail account, as an invitation from a provider is: a calendar file in the
  message (`METHOD:REQUEST`) and attached, with the event's name, when it is on its own clock, where, the notes and who's invited, so
  any mail app shows Yes, No and Maybe. What they answer comes back to that account, and the event shows it. An answer is taken only
  from the address it was sent to, and only one newer than the last; not from mail in Junk or Trash, nor from mail that the server it
  came to says failed its checks of who sent it (DMARC, or SPF with no DKIM signature). Somebody else would also need the event's own
  name for it, which only its guests are sent. The last thing it says is *Sent with Uncloud · uncloud.life*, as does an
  email that it's changed or off. It's words only, since a picture would be one more thing attached.
- **From which address**, when the person has more than one account or alias that can send: **Send invitations from**. It's kept,
  and its replies are read wherever they come in. Once it's disconnected, what's sent goes from the first address there is.
- **Everybody's invited to all of it.** Who's invited to one that repeats is who's invited to every time of it, however many of them a
  change is to.
- **Without a Mail account**, only people at home can be invited. Typing an address says how to connect one.
- **Changing it asks whether to tell them**, when it's changed in a way they'd see: its name, when it is, how it repeats, where, or its notes.
  **Save and tell them** sends an updated invitation, **Save without telling them** sends nothing, and either way whoever's been added is
  invited and whoever's been taken off is told it's off for them. Reminders, and whether it counts as busy, are the person's own.
- **Deleting one still to come** tells them it's cancelled, and says so first. One that's been tells nobody. Of one that repeats, they're
  told of whatever of it was still to come, whichever time it's deleted from.
- **One that repeats, changed from one time on**, is two events. Told, its guests hear that the first has ended and what the rest is.
- **What didn't go** is said beside its guest, as **Not sent**, with why. A server that says try later is tried again, a while after and
  then longer, for about ten hours.
- **Only those Uncloud invited.** An event kept from another calendar keeps who was invited there, to see, but they were asked by that
  calendar, by another name for the event: nobody's emailed about it, and who's invited can't be changed here. What such an event
  says of itself in Uncloud's own words, as if it were an invitation from somebody at home, is left out as it's kept.
- **Bookers**: a meeting booked into the person's own calendar is emailed from their Mail account, whoever booked it and whoever they
  invited, as **Booked**, **Moved** and **Cancelled**, at the times they were offered. Its notes have their link, to change or cancel it.
  These end with *Booked with Uncloud · uncloud.life*, as the booking page does.

Guests are in the event's own iCalendar text, the person as `ORGANIZER` and each guest as an `ATTENDEE`, with who somebody at home is
(`X-UNCLOUD-USER`) and when their answer was given. Somebody at home without an address is written as one at `uncloud.invalid`, which is
read as none, since Ical.Net reads only addresses. What's to be emailed waits in `letters` in `calendar.db`, one for each event and guest,
the latest replacing what hadn't gone yet, and goes through the person's Mail account in the background, so a slow server holds nothing up.
An older version put back on the host sends nothing and hears nothing.

## Keeping events

A connected account's events can stay in Uncloud once they've gone from where they were, and past ones can be deleted there by
Uncloud itself. Both are choices for each account, asked once it's connected and changed under **Accounts**. Built for the web, as the user
chose from drawn options in December 2026 (`CalendarKeeping`, `PastEvents`).

**Add events to Uncloud** is on unless somebody turns it off, for accounts connected before there was a choice too. An event is in Uncloud
once, wherever else it is:

- **While its provider has it**, it's shown in that calendar, with that calendar's color, and follows it. The copy is what's kept: there isn't a second one.
- **Once it has gone from there**, it's in Uncloud's own calendar if it was over. It's the person's own from then on, to change or
  delete, and says where it was: *Was in Work, on Google*. One that was still to come goes as it did at the provider, since it isn't
  happening; so does one that repeats and hadn't ended. It's the same whoever deleted it, and when a whole calendar goes.
- **Disconnecting** keeps all of them, those still to come as well.
- **Connected again**, or put back at the provider, it's where it was, and Uncloud's own lets go of it, unless it has been changed
  here since: then it's the person's, and both are shown.
- **Only the person's own calendars' events**, so not holidays, or a colleague's calendar that's shared with them, nor a partner's they have
  every right to: Google gives several people the owner's role in a calendar, and says separately whose it is (`Whose`). Nor
  [time blocked out](#blocking-out-the-time) for a meeting, which the meeting itself says.
- **From a calendar that doesn't count as busy**, an event doesn't start to. One from a calendar that's hidden is shown, since Uncloud's own is.

What's kept of one is what Uncloud reads: when, how it repeats, with every time that was changed or called off, who was there and what each
answered, the place, the call and the notes as words. What its provider sent is kept beside it, whole (`kept`).

**Which is the same event** goes by the name every calendar that has it gives it (iCalendar's `UID`), what it's called and when it is, so one moved
to another calendar of the same account isn't taken to have gone. Some calendars' links give every event a new name each time they're
read; there it's only the other two. What another account has, or somebody else's calendar, makes no difference: an event is kept for the
account it was in, since the other's is its own to lose. The exception is disconnecting one of two accounts with the same events, as
somebody moving from one service to another does: what the other has, and adds, isn't added again.

### Deleting past events

**Delete past events from Google** (or iCloud, and so on) is off until somebody turns it on: **As soon as they're over**, **After 7
days**, **After 30 days**, **After a year**, or **After…** as many hours, days, weeks, months or years as they say. It counts from when an event
ended; one that repeats, from its last time; a whole day, from when that day is over everywhere.

- **Asked first**, with how many go now: *Delete 2,716 past events from Google?* And when they aren't being added to Uncloud, that
  they're lost: as it's chosen, as it's saved, and on **Accounts** for as long as it's so, with a way to have them added each time. The host
  doesn't take that setting without `lose` either.
- **Only from calendars the provider says are the person's**: the first calendar of their Google account, and others whose owner Google says they
  are; over CalDAV, those whose owner is who signed in. Where it doesn't say, nothing is deleted.
- **What stays at the provider**: meetings the person asked other people to, since deleting one takes it off their calendars too,
  however long ago it was; anything that repeats and hasn't ended, whose past can't be deleted alone, or repeats in a way Uncloud can't follow to its end; and anything whose guests
  the provider doesn't say enough about to tell. One somebody else asked the person to is theirs to delete. Nobody is emailed: Google
  is told not to, and a CalDAV server not to send their answer (`Schedule-Reply: F`). Google may still show whoever asked them that they
  declined.
- **Calendars the person shares** lose them for everybody they're shared with, which the question says.
- **Only once a backup has it**, for events that stay in Uncloud, as for [mail](mail.md#removing-mail-from-the-provider): one that started
  after the event was last seen to be here as it is, and after the setting was last changed, and that read everything. The apps don't offer it while
  backups are off, and nothing goes while they are.
- **Only as it was copied** (`If-Match`). One changed at the provider since stays until the next look has it, and a backup has that.
  Google keeps each changed time of a repeating event apart, with a tag of its own, so for one of those it's asked what has changed in the
  calendar as the last thing before the event is deleted. A time put off in the moment between the two would still go with it: Google has
  no way to ask for both at once.
- **Once.** It's written down before it's asked for, so one that's put back at the provider is never deleted again, even when the answer
  that it was deleted got lost. When the next look finds it still there as it was, it never went, and it's asked for again.
- **Never the same one twice.** One that's there again was put back by somebody, and is left alone from then on (`spared`). So is one its
  provider won't have deleted.
- **Between looks**, at most 250 at a time, oldest first, and it makes way for a booking that's waiting to know whether the person is free. Its
  going wrong is tried again later, and says nothing about the copy, which is as good as it was.
- **Not for a calendar kept by a link**, Proton's among them, which can't be written to.

A host put back from a backup made before some were deleted has them in the copy of their calendar. The next look finds them gone, and over, and so
they're kept, as any are.

## The schedule

Built in the web app, as the user chose from drawn options in December 2026.

- **Day, week, month and a list** of what's coming, every shown calendar together, at the page's whole
  width. The calendars are behind a button, listed by account, each with a tick to show or hide it. A
  browser comes back to the view it was left on; on a phone, the list comes first.
- **An event is a block of its calendar's color.** One the person hasn't answered, or only said maybe to, is
  in a dashed outline until it's settled, and one they declined is struck through.
- **An event opens, in a panel from the side, to what it is**: its title, when, in the person's time zone and its own if that's
  different, where, with links that open, who's coming and what each has answered, and its notes.
  Google's notes can be HTML, which is cleaned as Mail's is, keeping links. A video call's address is
  a button.
- **A booking** has the meeting type's name and the booker's as its title, and opens to the booker's answers in its
  notes, less the booker's own link, and a way to cancel it.
- **Events are changed where they are**: Uncloud's own here, and a Google event links to itself in Google Calendar, for changing it there.
- **With nothing connected**, it's the person's own calendar, and the button for choosing calendars is **Connect a calendar**.
- **In the person's time zone**, which is their browser's until profiles keep one.
- **Weeks start on Sunday or Monday**, whichever the person chooses under **Accounts**. It's kept on the host,
  so it's the same wherever they open Uncloud. Until they choose, it's the day weeks start on where the
  browser's language is from.
- **A range the host had to cut short**, with something in it that repeats very often, is asked for again in
  halves, down to single days. If that isn't enough, the schedule says some of them aren't shown.
- **Staying current** the way Mail and Chat do: one request kept waiting, answered when the copy
  changes.
- **As little text as possible** on the screens, as everywhere in Uncloud.

## Answering invitations

Built: **Accept**, **Maybe** and **Decline** on an event the person was asked to, under when it is
(`CalendarInvitations`). One that repeats asks whether that's for **This one** or **All of them**.

- **Where**: in a calendar of the person's own that Uncloud can write to, so Google and CalDAV. Not one kept by a
  link, not an event they organise, and not one in somebody else's calendar that's shared with them, where the
  answer is that somebody's to give.
- **Nothing but the answer changes.** With Google, the event's guests are sent back with the person's answer in
  them, and Google tells the organiser. Over CalDAV, the event's own file is written back with one word of one
  line different, and everything else in it as it came, for the server to tell the organiser (RFC 6638).
- **Only over the version that was read** (`If-Match`). Somebody changing it at that moment has it read again.
- **What has been stays as it was answered.** Answering all of a repeating event doesn't reach back to times of it that
  were answered on their own and are over.
- **What's answered is what the person saw.** An event that has moved since is shown to them again, with nothing
  sent.
- **One time of a repeating event** gets an answer of its own: Google has an id for each time, and over CalDAV that
  time is written beside the event, as it is but for the answer. Answering all of it answers the times that were
  changed and so are kept apart too, those still to come. If only some answers could be saved, the page
  asks the person to try again to finish.
- **The copy has it at once**, as the provider gives it back, without waiting for the next look.
- **An invitation from somebody at home**, in the person's own calendar, is answered for all of it, and whoever invited them sees the
  answer at once ([Guests](#guests)).

## Booking links

Built, as the user chose from drawn options in December 2026.

### Meeting types

Each person makes as many as they like, such as *30-minute call* or *Coffee*, under **Calendar**, then
**Booking links**:

- **Name**, a **duration**, and a **description**.
- **Location**: a Google Meet made for each booking (only when booking into a Google calendar), an
  address typed once (a Zoom room, a FaceTime link, a phone number, a place), or the booker's phone
  number, asked for on the form.
- **Availability**: for each day of the week, the times it can be booked, in a time zone of its own, which
  starts as the person's. And **date-specific hours**: a day off, or other hours on a given day.
- **Calendars to check for conflicts**, under the account each is in: those marked **Busy**, unless changed for this type.
  With **Block out the time on these calendars when meetings are booked**, off to start with, what's booked is on those too
  ([Blocking out the time](#blocking-out-the-time)).
- **Add to calendar**: the one bookings go into, which the person can write to. It starts as the main one, Google's if there is
  one, for its Meet, and Uncloud's own if there's no other.
- **Buffers** before and after, kept free of other things.
- **Minimum notice**, such as 4 hours, and a **date range**, such as 60 days ahead.
- **Meeting limit**: so many a day.
- **Maximum invitees**: how many people one booking can invite, whoever makes it among them: 1, unless it's said
  otherwise, up to 10. With more than one, the booking page has **Add another person** until there are that many.
- **Start time increments**: every 15 or 30 minutes, or the same as its duration.
- **Invitee questions**: name and email always, and up to five more, each short or long, needed or not.
- **Its part of the address**, made from its name (`30-minutes`), which can be changed. One that leads to another
  of the person's meeting types, now or before, isn't taken over.
- **Show on my booking page**: whether `/book/<name>` lists it. Left off, it's booked only by its own link.
- **On or off**, and its **link** to copy. Turning it off makes the link answer as one that never
  was.

Where Calendly has a word for one of these, the form uses it, since it's what people who've had booking links before
know them by.

Only a name is needed to make one. The rest starts as 30 minutes, nine to five on weekdays where the person is, 4
hours' notice and 60 days ahead, and what's seldom changed is folded away under **More options**.

### Free times

Worked out on the host, for the range the booking page asks for, from the copy:

1. Start with the meeting type's hours, day by day, in its own time zone, and take out what's sooner
   than the minimum notice or further than how far ahead.
2. Mark every start time in those hours.
3. Take out every start whose meeting, with its buffers, would touch something busy: an event in a
   calendar that counts, unless it's marked free, cancelled, or declined by the person; or any booking,
   whichever calendar it went into, one still being written included. Another booking's own buffers are
   kept clear of this meeting, though the two may share the time between them.
4. Take out the rest of any day that already has as many as the type allows.

There are none at all while any calendar that counts has never been copied, has to be connected again, or hasn't been
readable for 2 hours, nor while the one bookings go into has to be: the host can't say when somebody is free without
knowing, and nothing could be booked. **Booking links** says which it's waiting on. A calendar that only went wrong
just now makes no difference to what's offered, since it's checked again as a time is booked. A time the clocks skip isn't
offered, and one they repeat is offered once.

An event the person has only been asked to and hasn't answered counts as busy, which is the safer
mistake. All-day events count only when the provider marks them busy.

### The booking page

- **`/book/<name>/<meeting type>` is a page of its own** that needs no session, like `/s/<token>` and
  `/c/<token>`. It says who it's with (the name the person gave [with their link](#names-in-the-address)), what it is,
  how long it takes and where, and shows a month with the days that have times, then a day's times. It
  opens on the first day with any. Where is the place, or that it's a call: a call's own address, however
  it's typed, is only for whoever books.
- **`/book/<name>`** is the person's page: the meeting types they've put on it, to choose from.
- **Times are shown in the booker's time zone**, taken from their browser, with a way to choose
  another.
- **Choosing a time** asks for a name, an email address and the answers to the questions, then books.
- **The confirmation** says when, in their time zone, and where, offers the meeting as a calendar file,
  and gives a link to cancel or reschedule.
- **It needs Access from anywhere**, since bookers are outside the house. The link uses the host's
  public address, as shared links do, and **Booking links** says nobody outside can open it until
  Access from anywhere is on.
- **A link in a message says what it's for** before it's opened: *Coffee with Sam Rivera*, or *Book a time with Sam
  Rivera* for the person's page. What shows those previews reads the page without running it, so the host writes the title
  in as it sends the page (`BookingPreview`). A link that leads nowhere, and a booker's own link to their booking, are
  called what the rest of Uncloud is.
- **What the page gives away** is the times this meeting type could be booked, and nothing about what
  fills the rest: no titles, no calendars, no other meeting types.
- **At the foot of every one of these pages** is a quiet credit, *Booked with Uncloud · uncloud.life*, which opens
  there in a tab of its own. The page is sent with `no-referrer`, so nothing says whose page it was opened from.
- **A link turned off, one that never was, and one whose owner is turned off** all answer the same.
  Everything under `/book` is sent with `X-Robots-Tag: noindex` and `Referrer-Policy: no-referrer`.

### Names in the address

The addresses are meant to be read, typed and put in an email signature, so they're made of words
rather than random letters, unlike a shared link's.

- **Each person chooses their name**, under **Booking links**, the first time they make one. It's
  suggested from the name their account shows. Lowercase letters, digits and hyphens, 2 to 40 of
  them, starting with a letter, and one nobody else on the host has.
- **Never their username**, which is half of signing in: a name the same as their own username is
  refused, and says why.
- **What bookers see them called** is asked for beside it, since an address can't say "Ethan Teng". It starts as the name
  their account shows, and goes on following that until they say something else. An account that was never given a name
  shows its username, so then it starts empty, to be filled in. Whoever had a link before this was asked for is called by
  the name in it until they do. Changing the link saves the name as the form shows it, so it's never changed by that. It's on every
  booking page, bookings already made included, and in the calendar file.
- **A few names are kept back** (`BookingWords`), such as `manage`, which the booker's own links use.
- **Changing a name**, theirs or a meeting type's, keeps the old address working, leading to the new
  one. An old name is never given to anybody else, even after its owner is deleted, so a link sent out
  long ago never books a time with the wrong person.
- **What readable gives away.** An address can be guessed where a random one can't: whoever tries
  `/book/ethan` learns that somebody on this host takes bookings under that name, and sees the free
  times of the meeting types on their page. A meeting type left off the page is still found by whoever
  guesses its address too. Turning it off is what stops it. Guesses are slowed as failed sign-ins are
  ([below](#keeping-it-from-being-abused)).
- **A name already taken** says so, which tells a person on the host that somebody else has it. Chat
  already shows everybody's names to each other, so that's nothing new.

### Booking

1. **The page sends the time chosen**, the booker's answers, and an id of its own, so that a booking
   sent twice, by a double click or a retry, is kept once.
2. **The host takes a lock** for the person, so two bookers can't take the same time at once, and
   checks the time is still free in the copy.
3. **It looks at the calendars that count once more**, each as the copy does, for what changed since its last
   look, so a copy a minute old can't book over something just added. If any of them, or the one it goes
   into, can't be checked within 12 seconds, nothing is booked and the booker is asked to try again: a calendar
   nobody could look at may have something in it. One whose server can't give a single event was looked at all the
   same. An account that was going wrong is tried again for this, rather than at its next turn.
4. **It writes the event** into the chosen calendar: the meeting type's name and the booker's as the
   title, the answers and the booker's link to cancel or reschedule in its notes, the booker as a guest,
   the Meet or the address, and an id Uncloud chose, so it can find the event again.
5. **It answers the page** only once the provider has the event. A time somebody else took meanwhile is
   said in words, and the page shows the times still free. What goes wrong at the person's provider is
   theirs to know: the booker is told only that it can't be booked just now.

**When there's no knowing.** A provider can take the event and its answer never come. So the booking is kept, as being
written, before it's sent, and its time held. The page sending it again looks for the same event in the calendar
where it was originally written, even if the meeting type now uses another calendar. If the booker goes back and chooses
another time, the page says which it sent before (`instead`), and what may have been booked then is cancelled first, so
they never end up with two. If neither, the copy's next looks say whether it's there: if it is, it's a booking, whose
booker has the invitation; if it isn't, 5 minutes on, the time is let go. A provider that says no the first time it's asked leaves
nothing behind.

**The event is the booking.** The copy of its calendar says when it is now and whether it's still on, so what the person
does to it in their own calendar is what becomes of it (`BookingState`). For 5 minutes after Uncloud writes it, it's
taken to be as it was written, since a look that began before that can finish after it. It's known by the id Uncloud
gave it, so it's the same booking moved to another of the person's calendars, however long it's put off, or once an account has been disconnected
and connected again.

### Cancelling and rescheduling

- **The booker's link** (`/book/manage/<token>`, 32 random bytes in base64url, since it's the
  booker's alone and nothing to be guessed; the host finds it by its hash, and keeps a copy sealed with
  `host.key`, to answer a booking that's sent twice) shows the booking and
  offers to cancel it, with a reason if they like, or to choose another time from the same free times.
  Cancelling deletes the event at the provider, and moving it moves it, either way telling the guest,
  so the booker gets the provider's own email.
- **The person cancels or moves it in their own calendar**, as they would any meeting. Uncloud sees it
  at the next look, and the booker's link shows it as it is.
  **Calendar** can cancel one too, which does the same as the booker's link.
- **A booking the person has made repeat** is their whole series, so neither the booker's link nor **Calendar** moves or
  deletes it. The event itself is read before anything is done to it, whatever the copy says, and only that version
  of it is ever changed or deleted. The booker's page says who
  to ask instead, as it does while the calendar it's in isn't connected.
- **A cancelled or past booking's link** shows what happened, and offers nothing more. One whose meeting type has
  been turned off or deleted can still be cancelled, but not moved.
- **Who cancelled it** is kept before the provider is asked, so when its answer is lost and the event is found gone, it's
  still whoever did it.
- **Booking links** lists what's coming up, cancelled ones too, with the booker's reason if they gave one: Google
  doesn't email the organiser when a meeting of theirs is cancelled for them.

### Blocking out the time

A booking goes into one calendar. Where its meeting type says to, its time is blocked out on the others it can't be booked
over as well, so whoever looks at those sees the person is taken. The setting, its words and what a block says were chosen
from drawn options in December 2026. Built (`BookingBlocks`).

- **A block is an event of its own**: what the meeting is called, marked private, with nobody asked to it, no notes and no
  reminder. So the booker has one invitation, and colleagues who see only when the person is busy on Google see just that.
  Whoever an iCloud calendar is shared with may see the name.
- **On each calendar that can be written to**, but for the one the meeting is in. Proton, calendars kept by a link and ones only
  subscribed to are checked, and can't be blocked. A Google calendar that two of the person's accounts have is blocked once.
- **After the booking, not with it**: the booker is answered once the meeting is in its own calendar. A block that can't be made
  is tried again, half a minute later at first and half an hour apart at most, until the meeting has been, and the meeting
  says which calendars it isn't on yet.
- **It follows the meeting**: moved when that moves and gone when it's cancelled, by the booker, from here, or by the person in their
  own calendar, which can take some minutes to be noticed. Once the meeting has been, it stays.
- **What the person does to a block is left alone**: one they've deleted or made repeat is theirs.
- **The schedule shows the meeting once**, and leaves its blocks out, unless the calendar it's in isn't shown. They don't count
  against free times either, since the booking does.
- **As the meeting type was when it was booked**: turning it on or off is for what's booked from then on.

They're in `blocks`, in `calendar.db`, each with an id of its own that its event has, which is how one is told from anything
of the person's.

### Confirmations

The booker hears from the provider, not from Uncloud, and so does everybody else they invited. The invitation is the same
for all of them, so any of them can cancel or reschedule by the link in it:

- **Google** is told to tell guests when the event is added, moved or deleted, and emails the booker an
  ordinary invitation from the person's Google account, with Yes, No and Maybe.
- **CalDAV** servers that schedule for themselves send the same, when an event is written with the
  person as organiser and the booker as a guest. Whether iCloud, Fastmail and Zoho do for a guest
  outside their own service is the spike's first question.
- **A calendar whose provider doesn't send** can still be booked into: the booker has the confirmation page, at an
  address of its own, and the meeting as a calendar file from it.
- **Uncloud's own calendar** sends from the person's own address, through Mail ([Guests](#guests)). Without a Mail account it doesn't, and
  says so to the booker ([Uncloud's own calendar](#unclouds-own-calendar)).
- **The person** hears of a booking the way they hear of any new meeting in their calendar, and it's
  in the schedule and under **Booking links**. On the iPhone, a notification through the relay Mail uses, which
  says **New booking** and nothing more ([The iPhone app](#the-iphone-app)). Built.

### Video links

- **Uncloud call**: a call of the booking's own, whose link is in the invitation and on the confirmation page, and
  stops working when the booking is cancelled. An event of Uncloud's own has the same choice under **Location**. Only
  while an administrator has calls on ([calls.md](calls.md)).
- **Google Meet**: when the meeting type asks for one and the booking goes into a Google calendar,
  Google is asked to make a Meet with the event, and its address goes in the invitation and on the
  confirmation page. If Google won't make one (some Google Workspace accounts have Meet turned off),
  the booking still goes through without it, and **Booking links** says so.
- **Anything else** is an address the person types once, which every booking of that type gets.
- **Teams** comes with Outlook, later, and **Zoom** would need Zoom's own sign-in.

### Keeping it from being abused

A booking page is open to anybody with its link, and every booking makes the person's own calendar
email whatever address was typed. So, as places to start, kept in one place to change (`CalendarOptions`):

- **Looking for booking links**: a page that doesn't exist counts as a failed sign-in does
  (`LoginThrottle`), per client address, as Chat's invitations do. The same one counts once a minute, since it's
  looked up as the page is sent and again as it opens. An IPv6 address counts by its first half, here and
  in the limits below, since whoever has one has all of the second.
- **Free times**: at most 60 asks a minute from one client address.
- **Booking**: at most 5 bookings an hour from one client address, and 20 an hour through one link. Moving one counts
  as one, since it emails people as much, and so does one the provider wouldn't take. A booking counts once however many it
  invites, which is as many as the person has said, and only them until they've said more.
- **Each meeting type's own limit a day** applies to everybody together.
- **Nothing fetched, nothing run**: answers are text, never HTML, everywhere they're shown. A name can't be a web
  address, since it's in the title of the email.
- **The person can turn a link off**, which stops it at once and leaves bookings already made.

## Everybody's own

- **Each calendar account belongs to one Uncloud account.** Its password or token, its copy, its
  meeting types and its bookings are that person's alone. Asking for anybody else's answers *not
  found*, not *forbidden*, so its existence isn't confirmed.
- **Administrators don't see anybody's calendars.** They see how much room they take, as for files.
- **Turning somebody off** stops their copies and makes their booking links answer as links that
  never were, keeping everything; turning them on again starts it where it stopped. A booker's own link
  stops with the rest, so a meeting can't be cancelled or moved from it meanwhile, and one that was waiting
  its turn to be written isn't. What's already booked stays in the calendar it's in. Built.
- **Deleting somebody** turns their links off for good, their bookers' among them, and leaves their folder,
  as it does for files and mail. Google is told that Uncloud is done with their accounts, as
  [disconnecting them](#signing-in-through-google) does, unless somebody else here uses the same one, and
  told later when it can't be told then. Built.
- **People says so before it happens**: turning Calendar off for somebody with booking links, or deleting
  them, says that the links stop working.
- **Calendar is off until an administrator turns it on for a person**, under **People**, as Mail is,
  the administrator's own included, since it connects outside accounts and opens a page to the
  internet in that person's name. Turning it off works as Turning somebody off does above; while it's
  off, nothing under `/api/calendar` answers them, and says why in words. `calendar` in
  `GET /api/session` tells the apps whether to show it. Built: `PUT /api/users/{id}/calendar` with
  `{ on }`, and each person's `calendar` (`on`, how many `accounts`, and whether they have `links`) in
  `GET /api/users`.

## The API

Under `/api/calendar`, with the same rules as the rest: `X-Homebase-Request` on every change, problems
in words in `detail`, and nothing that isn't the caller's own.

| | |
| --- | --- |
| `GET /providers` | The services Uncloud knows how to reach: how (`kind`: `google`, `caldav` or `feed`), what each wants (`hint`), and for Google whether this copy of Uncloud can (`ready`) and as which `apps`. Built. |
| `GET`, `POST /accounts`, `DELETE /accounts/{id}` | The person's calendar accounts: connect (checked before keeping) with `{ address, password, provider, server, username }`, or `{ link, name }` for a calendar's link; list, with what it was connected with but for its password (`server`, `username`) and how far each copy has got (`copy.state`: `starting`, `copying`, `current`, `failed`, `signin` when it has to be connected again, `stopped`; and `copy.problem` in words); disconnect, which deletes the copy and nothing at the provider. Built. |
| `PATCH /accounts/{id}` | What becomes of its events: `{ adding, deleting: { unit, amount }, lose }`, `unit` being `never`, `hours`, `days`, `weeks`, `months` or `years`. 409 when past ones would be deleted and not kept, without `lose`; and when deleting is turned on or changed while backups are off. In `/accounts`, each has `keeping`: those, how many `events` there are to add, how many of its are only in Uncloud (`kept`), whether any can be deleted there (`canDelete`) and whether `backups` are on; and its `service`, what to call where they are. Built. |
| `GET /accounts/{id}/past?unit=&amount=` | How many `events` that would delete now. Built. |
| `POST /accounts/google`, `POST /accounts/google/finish` | Start signing in through Google, as `{ app }`, `desktop` or `ios`, answering where to send the browser (`url`), the `state`, and where Google sends it afterwards (`redirect`), for an app to listen there; finish it with the address the browser came back to, `{ address }`, pasted or caught, or only the code with `{ state }`. Built. |
| `GET /accounts/google/{state}` | Whether a sign-in the person started has been finished, here or somewhere else: `{ account }`, null until it has. 404 for one that has run out or isn't theirs. Built. |
| `GET /accounts/google/return` | Where Google sends a browser that's on the host's own computer. It ends at `/?calendar=connected`, or `denied`, `expired` or `failed`. A first connection includes `calendarAccount` so the web app opens the retention settings for that account. Built. |
| `GET /calendars`, `PATCH /calendars/{id}` | Every calendar, by account, Uncloud's own first (`uncloud`, which isn't among `/accounts`); `{ shown, busy, color }`. Each says whether it's the person's own (`owned`), can be written to (`writable`), and why it couldn't be read, if it couldn't (`problem`). Built. |
| `GET`, `PUT /settings` | How the person likes it: `{ weekStart, reminders }`. `weekStart` is `sunday` or `monday`, null until they've chosen, and `reminders` how many minutes before a new event they're reminded of it, `[10]` until they have and `[]` for not at all. What a change leaves out stays. With the `X-Homebase-Calendar-User` header, answered only if that's who is signed in (409 if not), so a tab left open can't read or change the next person's. Built. |
| `GET /events?from=&to=&zone=` | What's in that range, at most 400 days, in every shown calendar, repeats expanded, each with its calendar and whether it's a booking. `from` and `to` are days or moments with their offset, and `zone` is where the person is, by its IANA name, which says when their days start. Moments come back in UTC, whole days as days (`allDay`), their `end` the day after the last. `truncated` is true when recurrence expansion reaches a limit and the range may be incomplete. Request shorter ranges for the rest. Built. |
| `GET /events/{id}?zone=` | One event whole: its guests and what each answered, its `link` at its provider, a video call's address (`video`), and its notes, cleaned, as `html` and as `text`. One time of a repeating event has an id of its own, which it keeps if it's moved. `canAnswer` is whether it can be answered here, `canEdit` whether it can be changed and deleted here, `repeat` how one that can be comes back, `version` what to send with a change, `reminders` how many minutes before it starts the person is reminded of it, less than none for an all-day event's own day, `from` the `calendar` and `provider` it was in before it was only here, and `booked` who booked it. A guest at home has their `user`, and one whose invitation couldn't be emailed says why in `unsent`. Built. |
| `GET /guests?q=` | Who can be invited, as a name is typed: people at home whose Calendar is on (`user`), then people from the person's mail (`email`), each with their `name`. Built. |
| `GET /senders` | The addresses invitations can go from: those of the person's mail accounts and their aliases. Empty without Mail. Built. |
| `POST /events?zone=` | `{ id, title, allDay, start, end, zone, repeat, location, notes, busy, reminders, guests, from }`: a new event in Uncloud's own calendar. `start` and `end` are on the clock in `zone` (`2026-12-16T14:00`), or days, the end the day after the last. `repeat` is a rule as a to-do has (`FREQ=WEEKLY;BYDAY=WE`), of days on that clock. `id` is 32 hex digits of the page's own, the same each time it's sent. Answers with the event. `reminders` are minutes before it starts, the person's usual when left out. `guests` are `{ user }` for somebody at home or `{ email, name }`, and `from` the address to invite them from, the first of `/senders` when left out. Built. |
| `PATCH`, `DELETE /events/{id}?zone=` | Change one, with only what's changing: empty text is none, and an empty `repeat` is once. `allDay`, `start` and `end` go together. For one that repeats, `which` is `one`, `later` (it and every one after it) or `all`. One that repeats stays in its own time zone (`timeZone`), which `start` and `end` are taken to and `repeat` is about. `version` is the one it was read with: 412 when it has changed since. Deleting takes `which` and `version` in the address. `guests` are everybody invited, and `tell` whether those who were are told what's changed, true when left out. Built. |
| `GET /reminders?zone=` | What to remind the person of, of events of their own calendar: `{ now, reminders }`, each with its `event` as the schedule has it, how many `minutes` before it that is, and when (`at`). Those whose time has come, that they haven't seen and whose event isn't over, and those coming within the hour, to show on time by `now`, the host's clock. With `days`, up to 8, those coming that many days ahead, for the iPhone to have iOS say them. Built. |
| `POST /reminders/seen?zone=` | `{ event, at }`: one has been seen, and any before it of the same event, so nothing shows it again. Built. |
| `POST /events/{id}/answer?zone=` | `{ answer, all, start, end }`: `accepted`, `tentative` or `declined`, for that one time or `all` of a repeating event. `start` and `end` are when it was as the person saw it: 412 when it has moved since. Answers with the event as it is now. Built. |
| `GET /changes?since=&wait=` | The calendars changed since the cursor an earlier answer gave, to read again: one that can't be found has gone. Starting or ceasing to have a `problem` is a change; still having it isn't. Held up to 30 seconds, as Mail's is. `reset` means the cursor is from before the copy was put back from a backup: read everything again. Built. |
| `GET`, `PUT /name` | The person's name in booking addresses (`name`), with one to suggest until they've chosen, what bookers see them called (`shown`, which stays as it is when it isn't sent, and goes back to what it would be when it's blank), what every link starts with (`at`), and whether anybody outside can open one (`reachable`). `GET /name?try=` says why one can't be chosen (`problem`), or null. Built. |
| `GET`, `POST /meeting-types`, `PATCH`, `DELETE /meeting-types/{id}` | The person's meeting types: their settings (`MeetingSettings`, with `invitees` and `block` among them), `path`, `link`, and `problem`, what's to be put right before one can be booked as it's meant to be. What a change says is changed, null included, and the rest stays. Built. |
| `POST /meeting-types/{id}/duplicate` | Makes an off copy after the other copies in its family. Returns the new meeting type with `insertAfter`, the ID of the preceding type in the list. Built. |
| `GET /bookings?from=&to=`, `POST /bookings/{id}/cancel` | Bookings made through the person's links, from now on unless `from` says, cancelled ones too, each with whoever else was invited (`others`) and the calendars its time couldn't be blocked out on (`unblocked`); and cancelling one, with `{ reason }`. Built. |
| `PUT /device`, `DELETE /device` | `{ token, sandbox }`: the phone this session is signed in on, to tell of new bookings, and no longer, as Mail's. Built. |

And for the Uncloud app on somebody's computer, needing no session but signed with the computer's own key, as
[letting go of one](technical.md) is:

| | |
| --- | --- |
| `POST /api/sync/computers/sign-ins` | `{ certificate, nonce, signature, listening, wait }`: where Google will send the browser of a sign-in this computer's person has under way (`redirect`), or null, held until that isn't `listening` any more. Built. |

And for bookers, needing no session, under `/api/book`, all built:

| | |
| --- | --- |
| `GET /{name}` | The person's page: their name as shown, and the meeting types on it. |
| `GET /{name}/{type}` | Who, what, how long, where, the questions, how many can be invited (`invitees`), the meeting type's time zone, the first time there is (`next`) and the last day it can be booked (`until`). An old name or type answers with where it is now. |
| `GET /{name}/{type}/times?from=&to=&zone=` | The free start times in that range, at most 42 days at once, as instants. `from` and `to` are days in `zone`, or moments. The page shows them in whatever zone the booker chose. |
| `POST /{name}/{type}` | `{ start, name, email, others, phone, answers, request, instead }`: book. `others` are the addresses of whoever else is invited, `answers` are by each question's id, and `request` is an id of the page's own, the same each time it's sent; `instead` has the ids of what it sent before this and wasn't told had been booked. 409 for a time that isn't free. |
| `GET /manage/{token}`, `GET /manage/{token}/times`, `POST /manage/{token}/cancel`, `POST /manage/{token}/move` | The booker's own booking: see it, with whether they were emailed an invitation (`invited`), whether it can be moved (`movable`) or cancelled (`cancellable`) from here, the times it could be moved to, cancel it with `{ reason }`, or move it to `{ start }`. |
| `GET /manage/{token}/calendar` | It as a calendar file, by the id the invitation has, so the two are one event. |

## The web app

- **Calendar** in the sidebar, after Mail, for whoever has it on: the schedule, and making and changing events of
  [Uncloud's own calendar](#unclouds-own-calendar) on it (`CalendarEventForm`). Built.
- **[Reminders](#reminders)** over every page of the app, Calendar's or not (`Reminders.tsx`), with those of to-dos. Built.
- **Accounts**, under it as Mail's is: Uncloud's own calendar, then every account on one page, each with how its copy is getting on and
  its calendars, their colors, whether each is shown and whether it counts as busy. **Connect** starts with
  the service, then asks for what that one needs; an address starts from Mail's account at the same service,
  where there is one. One its provider stopped taking what Uncloud had for says so, here and on the schedule,
  with a way to connect it again. Under its calendars is what [becomes of its events](#keeping-events), which is also the step after connecting one
  (`CalendarKeeping`). The day weeks start on is chosen here too. Built.
- **Back from Google on the host's own computer**, at `/?calendar=…`, it opens on **Accounts** and says how it
  went, after signing in to Uncloud if that's needed. Built.
- **Booking links**, beside **Accounts**: the person's address, the meeting types, each with its link to copy, its
  switch and a **⋯** menu to **Duplicate** or **Delete** it, and what's coming up that's been booked. One is made and
  changed in a panel from the side, in one form. A duplicate (`POST /api/calendar/meeting-types/{id}/duplicate`) is
  everything its link is but its name, "Coffee copy" then "Coffee copy 2", and its address, made from that; it comes just
  after the one it's a copy of, turned off until it's been changed. The user chose this from drawn options in December
  2026, and kept it to the web. Built.
- **The booking page and the booker's own page** (`BookPage`) are pages of their own, as `SharedPage` and
  `ChatGuestPage` are, drawn without the rest of the app. Built.

## The iPhone app

Built, as the user chose from drawn options in December 2026. **Calendar** is a tab between Mail and Chat for whoever
has it on. [Uncloud's own calendar](#unclouds-own-calendar) is made and changed there as on the web, the fifth part of it.

- **A new event** is the **+** on the schedule, on the day looked at: its name and place, when, all day or not, how it repeats,
  who's invited, its reminders, whether it counts as busy, and notes, as the user chose from drawn ones. **Save and Invite** when
  somebody's invited. One of the person's own opens with **Edit** and **Delete Event**, which ask what the web app asks: of one that
  repeats, which times; of one with guests, whether to tell them what's changed, and that they're told it's off.
- **Guests** are chosen on a page of their own: typing offers people at home who have Calendar, **At home**, and people from the
  person's mail, **From your mail**, each ticked to invite; a whole address can be typed. **Send invitations from** is in the form when
  there's more than one address. Somebody whose invitation couldn't be emailed says **Not sent**, and why. An invitation from somebody at
  home is answered with **Accept**, **Maybe** or **Decline**, for all of it.
- **With nothing connected**, the schedule is there with Uncloud's own calendar, and **Add Account** is under **Calendars**.
- **Uncloud's own calendar** is first under **Calendar Accounts** in **Settings**: its color, whether it's shown and counts as busy, and
  the reminder new events start with.
- **What becomes of an account's events** is asked after connecting it, with the real numbers on it, as on the web: **Add events to
  Uncloud**, **Delete past events from** its service, and when, warning when they'd be lost. The account's page in **Settings** has the same
  two, each kept as it's made, and asks before deleting.
- **Reminders** are said by iOS on the phone, as the user chose: the event's name, when it is and where, on the lock screen
  (`PhoneReminders`). The app asks the host what's coming over the next week (`/reminders?days=7`) and has iOS say each at its time,
  the app open or not, the soonest 56 at most. Nothing about them goes through the relay: they're made on the phone, from the host.
  It asks again whenever it comes to the front, when something changes while it's open, when [the host has it
  woken](#waking-the-iphone) because something has changed, and when iOS lets it look in the background
  (`BGAppRefreshTask`), which iOS does as it sees fit. One opened, or cleared from Notification Center, has been seen everywhere; one seen elsewhere is taken back.
  Their times are handed to iOS as the phone's own calendar counts them, since that's how it reads them: in a Buddhist one, 2026
  went by long ago. Tapping one opens its event, once whatever form is open over Calendar is closed, so nothing unsaved is lost. They have a switch
  of their own, **Reminders**, under **Notifications**, and go with the sign-in or with Calendar turned off, including when the
  host first says so while the app looks in the background.

- **The schedule** opens on the day, hour by hour, with the week across the top, each day marked for what's on it.
  The list and the month are a tap away, and the phone remembers which was last used. A week side by side has no
  room on an iPhone; on an iPad it's what opens. Days, weeks and months are swiped through, and going from day to
  day keeps to the same time of day.
- **An event** opens over it: when, the person's answer where they were asked, its call, its place, on a map where
  it's an address, its guests and its notes as text, and the way to it at its provider. Somebody's booking shows who
  booked it and what they answered, and can be cancelled.
- **Booking links** are behind a button on the schedule, with the meeting types, **Your page**, and what's coming up.
  The **Your page** menu offers **Share…**, **Copy Link**, and **Open**. An enabled meeting type offers **Turn Off**
  and the same link actions when its link is available. A disabled meeting type is marked **Off**, and its menu
  offers only **Turn On**. A switch and a share button side by side competed for the same row, so the user chose the
  menu from drawn options in December 2026. Making and changing them is on the web first.
- **Which calendars are shown** is behind another, a tick each. Their accounts are in **Settings**, as Mail's are: each
  opens to how its copy is getting on and its calendars' colors, whether each is shown and whether it counts as busy,
  and disconnects. **Add Account** takes every service the web app does. With no account yet, the tab offers it itself.
- **Google signs in through the system's own window for it** (`ASWebAuthenticationSession`), as Uncloud's iPhone app
  with Google ([Signing in through Google](#signing-in-through-google)). It ends with an address only this app is
  given, which goes to the host to finish with: nothing is pasted, and the app never sees the person's password. A host
  built without that app doesn't offer Google here.
- **It's read a month at a time** as it's looked at, and kept in memory only, but for the week's reminders iOS keeps to say: nothing else of anybody's calendars is kept on
  the phone. While the tab is open it stays current by `/changes`. While the host can't be reached it says so, over
  what was already shown; opened then, it has nothing to show until the host is back.
- **New booking** is sent through the relay Mail and Chat use, which gets the phone's push address and
  `kind: "booking"`, with no booking details. The host groups bookings that arrive within its notification gap
  (30 seconds by default), and Apple can also combine pending booking notifications on the same phone. Tapping a
  notification opens the booking list, once whatever form is open over Calendar is closed. It has a switch of its own
  under **Notifications**, and goes with the sign-in (`calendar_devices`). If the provider's answer was lost, the host queues a notification when a retry finds the
  booking. Moves and cancellations do not trigger notifications.

## Licences

- **Ical.Net**, MIT: reading and writing iCalendar, and expanding repeating events.
- **NodaTime**, Apache 2.0: time zones, by their IANA names, the same on every host.
- **Google's API and CalDAV over `HttpClient`**: no Google client library, which would be large for
  the few calls needed.

Both are in `THIRD_PARTY_NUGET_INVENTORY.json` and the notices with the rest.

## Still open

1. **Google's review and the iPhone app's sign-in.** The host using a sign-in made as Uncloud's iPhone
   app works, but Google may expect each kind of app's sign-ins to be used by that app. Its review
   should be asked, with the iPhone app's own sign-in described as it works.
2. **Invitations over CalDAV.** Whether iCloud, Fastmail and Zoho email a guest outside their own
   service when Uncloud writes an event with them in it, and send the change and the cancellation too.
   Only trying will tell. Booking was built without waiting for it, as the user asked in December 2026: a booker
   always has the confirmation page and the calendar file.
3. **Confirmations through Mail** for a connected calendar whose provider doesn't send them. They're decided for
   Uncloud's own ([Phases](#phases)), and the same could be done for these.
4. **Hearing from Google at once**, rather than every 2 minutes, which needs an address Google can
   reach: the tunnel's, when Access from anywhere is on.
5. **Holding a time** while somebody fills in the form. Calendly doesn't, and a time taken meanwhile is
   already answered with the times still free.

## Phases

1. **Spike** (in [`tools/calendar-spike`](../tools/calendar-spike)): done, December 2026. Signing in
   to Google from a computer that isn't the host works three ways, and what Google gives was read
   ([What the spike found](#what-the-spike-found)). Sign-in for devices wasn't tried. What the spike
   left goes on below: CalDAV and Proton in the engine, the browsers not tried in the web app, and
   Google's review at the end.
2. **The engine**: built, December 2026. Connecting, the copy, keeping it current, repeating events,
   and `/api/calendar` to read it, with the switch under **People**. It works with real Google and iCloud
   accounts; the rest are still to try ([What's left to try](#whats-left-to-try)). Uncloud's Google app is registered at the start, of both
   kinds, desktop and iOS, since nothing signs in to Google without it, and published unreviewed
   rather than left in *testing*, so sign-ins don't stop after 7 days. Until it's reviewed, Google
   warns that it isn't verified and lets in 100 people in all. Tested against a small CalDAV server and a stand-in for
   Google's API inside the tests, and tried against real accounts as it's built, as Mail's was:
   iCloud, Fastmail and Zoho over CalDAV (finding the calendars, what changed, repeating events with
   exceptions across a change of clocks), and Proton's share link (what it holds, how soon it changes).
3. **The web app's schedule**, and connecting Google from it: built, December 2026, with the app's way where
   it's running, and pasting elsewhere. Tried with real Google and iCloud accounts. Still to be tried with the
   others, and in Safari and Chrome on a Mac and Edge on Windows, which the spike didn't
   ([What's left to try](#whats-left-to-try)).
4. **Booking**: built, December 2026, with answering invitations, which needs the same writing to providers: names in
   addresses, meeting types, free times, the booking pages, booking into the calendar, the booker's own page, and the
   limits. Tried with stand-ins for Google and CalDAV, and still to be with real accounts
   ([What's left to try](#whats-left-to-try)). Until Google's review is through, booking into Google works behind its
   warning, for the 100 people it allows.
5. **Everybody's own**: built, December 2026. Storage counted, and given back by a disconnected account, and what
   happens to a person's links, and to Uncloud's access to their Google accounts, when they're turned off or
   deleted.
6. **The iPhone app**: built, December 2026: the schedule, its own sign-in to Google, accounts, booking links to share,
   and notifications. Tried in the simulator against stand-ins for Google and iCloud. Still to be tried: signing in to
   Google for real from a phone, and a notification that comes through Apple
   ([What's left to try](#whats-left-to-try)).
7. **Google's review**, before Calendar goes to anybody beyond those 100: a homepage and a privacy
   policy that covers calendars on uncloud.life, a video of it in use, why each scope is needed, and
   the iPhone app's sign-in described as it works ([Still open](#still-open)). It takes weeks.
8. **Uncloud's own calendar**, in five parts, as the user chose from drawn options in December 2026:
   1. **The calendar**: making and changing events on the web, and booking into it. Built
      ([Uncloud's own calendar](#unclouds-own-calendar)).
   2. **Connecting**: keeping connected calendars' events in it, and deleting past ones from the provider. Built
      ([Keeping events](#keeping-events)). Deleting has been tried only with the stand-ins ([What's left to try](#whats-left-to-try)).
   3. **Reminders**, in the browser. Built ([Reminders](#reminders)). On the iPhone they came with the fifth part.
   4. **Guests**: inviting people to an event, at home or through the person's Mail account, and hearing what they answer; and emailing
      whoever books a meeting into it. Built ([Guests](#guests)).
   5. **The iPhone app**: all of it, with reminders as notifications there. Built ([The iPhone app](#the-iphone-app)).
9. **Later**: changing events of connected calendars, Outlook and Microsoft 365, bookings with several people,
   reminder emails, paid bookings, and hearing from Google at once.
