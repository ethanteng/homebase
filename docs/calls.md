# Uncloud's calls

Video calls for the people on this host and whoever they ask in by link: from an invitation, a room that's always
there, a chat channel, or right away.

The host, the web app, Calendar and Chat are built, and a first real call has been made on them.
[The iPhone app](#the-iphone-app) is built too, and hasn't been on a real phone yet. The screens were drawn first, for
[the web](https://claude.ai/artifact/VshVCskAiXtvmGSW8q2HTP) and for [the
iPhone](https://claude.ai/artifact/CQMr6wT65vnMq9nBqQ2HoF).

## Decisions

| | Decided |
| --- | --- |
| How pictures travel | Through a video server, LiveKit's cloud, not from each person to every other. Direct calls suit about four people. December 2026. |
| Where calls live | A **Calls** page in the sidebar: what's happening now, today's, and rooms (1A). December 2026. |
| On a call | Everybody the same size (2A). A shared screen is large, with people beside it. December 2026. |
| Calendar | **Uncloud call** is a choice under **Location** (4B), so an event has a call or a place, not both. December 2026. |
| Chat | A button in the channel, **Join call** with how many are on it (5A). December 2026. |
| On the iPhone | A switch at the top of the Chat tab, **Chat** and **Calls** (1A). On a call, whoever's talking fills the screen, with the others small and round buttons without words (2B). December 2026. |
| Who pays | Left for later. LiveKit's free plan stops at its allowance and never bills. December 2026. |
| Who has it | Off until an administrator turns it on in **Settings**, for the whole host: calls go through a company outside the house, and guests need **Access from anywhere**. |
| Guests on their own | They can't be. A guest waits until somebody from the household is on, and the call ends five minutes after the last of them leaves. Otherwise a link is a free call service for whoever has it. |
| Who asks to be let in | Guests at a room. Whoever opens an event's link walks in, since it's long, random and was sent to them. People with an account walk in. |
| How many | 10 on a call, and 2 calls at once for each household. |

## The shape of it

```text
browser ──▶ this host: may I join? ──▶ uncloud.life/api/calls: a pass, please
   │              │                          (holds LiveKit's key)
   │              └──▶ the pass, and the key that locks the call
   └──▶ LiveKit: locked pictures and sound, passed on to everybody else
```

- **The host decides** who may join, and makes a new key for each call. The key goes only to those let in, from the
  host, and is never in a link.
- **LiveKit passes on** pictures and sound it can't open. It learns made-up names for the call and each person, their
  network addresses, and when and how long they were on.
- **uncloud.life signs passes**, since LiveKit's own key can't be handed to every household. It never gets the call's
  key or anybody's name.

### The relay

`api/calls.js`, beside `api/mail-push.js`, gives a pass, takes somebody off a call, and ends one. Like that one, it
keeps nothing.

- Each host makes a long random secret once and sends it with each request. The relay works out the LiveKit room's name
  from that secret, the host's name for the call and a key of its own. So a host can reach only its own calls, and
  somebody on a call can't ask for passes to it.
- The start of that name is the same for all of a host's calls, so the relay counts them by asking LiveKit, and holds the
  limits without a database. It makes a call before it lets anybody into it, so one that's only been asked for counts
  too. The same start can say what each household used, whenever pricing comes.
- A made-up host gets the same limits as a real one. While LiveKit is on its free plan the worst that does is use up the
  month. **Before it's on a paid plan, hosts have to be known.**
- A host can use a LiveKit key of its own instead (`Homebase:Calls:LiveKit`), its own server included, and then never
  asks the relay.

### Rooms and links

- **Your room** is made for each person, at `/call/<name>`. Others can be added, such as Book club, and an event, a
  booking and a chat conversation each have their own.
- **A name can be guessed**, which is fine while guests ask to be let in. Turning that off gives the link a random
  ending. **Change the link** ends the old one at once, and the call that's on.
- **An event's call** opens for as long as the event is there, the same link for every time of one that repeats.
- **A chat conversation's call** is for whoever is in it, its guests included, and has no link of its own.
- **Kept** in the control database, so rooms are in the nightly backup, and gone with their person. Calls themselves are
  only in memory. Nothing said or shown is recorded.

### Who's on it

Each page tells the host every 15 seconds that it's still there, and is counted out after 45. The host asks nothing of
LiveKit, and LiveKit has no way to reach the host. That's what **Happening now** and **Join call · 2** go by. A restart
of the host stops nobody's call, and it knows them again within 15 seconds.

A page that says nothing isn't the same as somebody who has left, so the host goes on seeing to everybody it let in:

- **Taken out of a channel, or their account turned off**, they're taken off the call within moments, heard from or not.
- **When nobody has been heard from**, the call is set aside. It goes on if one of the household is back within five
  minutes, and is ended if not. A guest alone can't bring one back.
- **When its event is deleted, or its owner's account is turned off**, a call ends about a minute later.
- **What LiveKit couldn't be asked** is asked again every ten seconds, for an hour.

### The call's own page

`/call/…` opens in a tab of its own, so going from Calendar to Mail doesn't end a call. Only that page is allowed to
reach LiveKit, by its security policy, and only it loads LiveKit's library (about 170 KB). Knocking is limited as wrong
passwords are.

### The iPhone app

Calls are beside Chat, by a switch at the top of its tab. Whoever has calls and no Chat gets a **Calls** tab instead. The
list is the web's: **Happening now**, **Today** and **Rooms**, with **New Call** and rooms' settings. A channel has its
**Join · 2**, an event its **Join Call**, and a link to a call here opens in the app wherever one's touched.

- **A call goes on while the app is used for anything else.** It's in a window of its own over the app's
  (`CallWindow`), as large as the screen or a small picture in a corner, which can be dragged to another. Joining another
  call asks first. Signing out leaves it.
- **Its sound goes on** with another app in front or the phone locked, which is what the `audio` background mode is for.
  The camera stops then, as iOS has it.
- **Whoever spoke last fills the screen**, other than the person, until somebody else speaks. A shared screen takes their
  place, whole. Showing the iPhone's own screen isn't in it.
- **The microphone needs the phone's sound set up for talking before anybody's heard.** Left to itself, LiveKit's library
  sets it up for listening only when somebody's already talking, and then finds no microphone for the rest of the call. So
  `CallModel` holds it ready from just before connecting until just after leaving. That doesn't listen to anything.
- **Dropped for good**, it asks the host to be let back on, as the web does, for about twenty seconds.
- **It doesn't ring**, and isn't in the phone's own list of calls (CallKit): nobody's called, they're asked to join.

**"Somebody is at your room"** is a notification, for whoever's room it is, when a guest comes and nobody from the household
is on. It's sent as the others are ([mail-push.md](mail-push.md)), at most once a minute, not if they've gone or been let in
by then, and Apple keeps it five minutes for a phone that's off. The phone asks for it at `PUT /api/calls/device`, and
**Settings** has a switch. It names nobody, and isn't in the number on the icon.

LiveKit's library for Swift, 2.21, is the first package from outside in the app. It brings two frameworks, about 14 MB, and
their licenses, which `scripts/livekit-notices.py` collects for **Settings** and which it has to be run again for after an
upgrade. What it means for the App Store is in [ios.md](ios.md#what-the-app-store-is-told).

## Phases

Each is a pull request of its own.

1. **The relay and the engine**: `api/calls.js`; `Homebase.Core/Calls` with rooms, passes, knocking and who's on;
   `/api/calls`; the switch in **Settings**. Tested against LiveKit's server running on the same computer.
2. **Calls on the web**: the Calls page, rooms and their settings, the call, a guest's way in, and letting somebody in.
   On a phone, the same page in its browser. LiveKit's license goes in the notices.
3. **Calendar**: **Location** as a list (none, Uncloud call, a place or link), **Join call** on the event, the link in
   invitations and their calendar file, and Uncloud call for booking links, a call for each booking.
4. **Chat**: starting and joining a call from a channel or direct messages, a line saying who started it, and the mark in
   the list.

   *Tried here with real people, before the iPhone app.* **Phases 1 to 4 are built**, together.
5. **The iPhone app**, [above](#the-iphone-app). **Built.** A host can only send *Somebody is at your room* once the relay
   for notifications knows it, which it does as this is merged: until then a phone would show *New mail*.

Later, if wanted: ringing somebody, blurring what's behind you, showing your screen from an iPhone, writing on a call,
and recording.

## What only the publisher can do

- Make the LiveKit project, and in its settings clear **Automatically create rooms on participant join**. The relay makes
  each call itself, and that's what holds a household to two.
- Put `LIVEKIT_URL`, `LIVEKIT_API_KEY` and `LIVEKIT_API_SECRET`, and a random
  `CALLS_KEY` for the relay's own, in the Vercel project's settings.
- Merge, which is what puts the relay on uncloud.life.
- Try it with real people: phones on mobile data, an office network, six on a call.

## Trying it on one host

`tools/call-test/run.sh` runs an Uncloud of its own to try calls on, with a LiveKit key you type in, open to other people
through Uncloud's own tunnel, which you allow once in Tailscale. In that project, **Automatically create rooms on
participant join** can stay as it is.

A host given a LiveKit key of its own asks that server directly, never uncloud.life, so calls can be tried before the
relay has a key. `Homebase:Calls:LiveKit:Url`, `:Key` and `:Secret` are read as every other setting is, such as from
`Homebase__Calls__LiveKit__Url` in the environment. `Homebase:Calls:Relay` is where the relay is, for trying that too.

Checked in Chrome on one computer, with a LiveKit server on it and cameras made of drawings: three people and a guest
let in, a wrong key seeing nothing, LiveKit holding no names, muting, sharing a screen, being removed, coming back by
themself after LiveKit drops them, and a call going on while the host starts again.

And in an iPhone simulator, with the web on the same calls: each side seeing and hearing the other with the call locked,
joining while somebody's talking, unmuting later, letting in, turning away and taking off, a shared screen, going on with
another app in front, coming back after the video server is killed and started again, moving from one call to another, and a
notification opening the app at Calls. A simulator has no camera.

## Known gaps

- After the host starts again it no longer knows who was taken off a call, so they could join again with the link.
- A meeting type set to **Uncloud call** can still be booked while calls are off, with a problem shown to its owner.
- An event can't be given an Uncloud call on the iPhone. One that has a call keeps it when it's changed there.

## Not known yet

- How a call holds up with several people, on mobile data or an office network. One between two laptops through LiveKit's
  cloud worked on December 29, 2026.
- Safari and a real iPhone's browser with the call locked.
- The app on a real iPhone: its camera, headphones and AirPods, a phone call coming in during one, the screen locked for
  long, and moving between Wi-Fi and mobile data.
- What a call really uses. The free plan has 50 GB and 5,000 minutes a month, counted for each person: six people for an
  hour is 360 minutes, so at most about 13 such calls a month, for every household together. Data may run out sooner.
