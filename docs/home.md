# Uncloud's Home

The web app opens on Home: a page of widgets, such as the date, the weather, today's to-dos and events, new
mail and new messages. Each person chooses which are on theirs, how big each is and where it goes, as they
would on a phone. A widget says what's new or on today, and opens the page it's from.

The host keeps what's on each person's Home, and asks for the weather and what's in Ask Linc
([`HomePages.cs`](../src/Homebase.Core/Home/HomePages.cs),
[`AskLinc.cs`](../src/Homebase.Core/Home/AskLinc.cs),
[`HomeEndpoints.cs`](../src/Homebase.Server/HomeEndpoints.cs)). The rest is the web app's: `Home.tsx`,
`HomeWidgets.tsx`, `HomeSide.tsx`, `HomeLinc.tsx`, `homeLayout.ts` and `useGridDrag.ts`, in `src/homebase-web/src`.

- [Decisions](#decisions)
- [Widgets](#widgets)
- [The grid](#the-grid)
- [Editing](#editing)
- [Weather](#weather)
- [Ask Linc](#ask-linc)
- [The API](#the-api)
- [Still open](#still-open)

## Decisions

| | Decided |
| --- | --- |
| **Where it is** | First in the sidebar, and what opens on signing in. A link to a folder, a file or a note still opens that. |
| **Whose it is** | Each person arranges their own. Nobody else sees or sets it. |
| **How they're put out** | A grid of squares, with small, medium and large widgets. |
| **Changing it** | **Edit**, then drag widgets about, in from the side or off to it. **Done** puts the page back to use. |
| **How many** | As many of each as somebody likes, such as the weather in two cities or net worth from two Ask Linc accounts. |
| **Which there are** | Uncloud's own, for now. |

## Widgets

| Kind | On the page | Sizes | For |
| --- | --- | --- | --- |
| `date` | Date | S | everybody |
| `clock` | Clock | S | everybody |
| `digital` | Digital clock | S | everybody |
| `weather` | Weather | S, M, L | everybody, where the host has [its places](#weather) |
| `todos` | To-dos today | M, L | everybody |
| `events` | Events today | M, L | people with Calendar on |
| `mail` | New mail | M, L | people with Mail on |
| `chat` | New messages | M, L | people with Chat on |
| `linc` | Ask Linc | L | everybody, with [their own keys](#ask-linc) |
| `linc-net-worth` | Net worth | S, M | the same |
| `linc-accounts` | Accounts | M, L | the same |
| `linc-transactions` | Transactions | M, L | the same |
| `openclaw` | OpenClaw | M, L | everybody, with [their own OpenClaw](openclaw.md) |

- **Clock** and **Digital clock** have the time where the browser is, or in a city that's chosen for them. Then
  they say which, and **Tomorrow** or **Yesterday** when it's another day there. The host gives the city's time
  zone and the browser works out the time, so one that doesn't know the zone says so rather than show a wrong time.
- **To-dos today** has what To-dos has under Today, late ones first, and can tick them. It shares To-dos'
  own store, so a tick made on one is there on the other.
- **Events today** has what's left of today in the calendars that are shown: whole days, then the rest by
  time, with **Now** for one that's on. What's over and what was declined are left out.
- **New mail** has the newest unread conversations in the inboxes, and the sidebar's number.
- **New messages** has the conversations with something unread, newest first, each with the last thing said.
- **Ask Linc** has net worth, how far it's come in 30 days, and the cash, investments, home and debt it's made of.
  **Net worth** is the first two of those, **Accounts** is what's in each account, the most first, and
  **Transactions** is what's come in and gone out, the newest first.
- **OpenClaw** is a conversation with somebody's own OpenClaw, which runs on another computer. It has
  [a page of its own](openclaw.md).

A widget reads what it shows from the same API as the page it's from. It reads again when that page's own
number changes, when the window's looked at again, and every so often. One that can't be read says so in its
own card, and the others carry on.

Until somebody changes theirs, Home has one of everything they have, put out so there are no gaps. Ask Linc's
and OpenClaw aren't among them, as they show nothing until they're connected. What they
keep is only ever a list of kinds and sizes, in order, with a place or an Ask Linc account for those that are for one. There can be
several of a kind, 60 widgets in all. A kind the web app doesn't know, or that's for
something switched off for them, isn't shown, but stays in their list for when it can be.

Under its name, each of Ask Linc's says **Ask Linc**, and which account it's for where there are several. Where there
isn't room for both, it's the account.

A new kind is an entry in `WIDGETS` in `HomeWidgets.tsx`: its name, its group at the side, its sizes, what somebody has to have for
it, whether it can be for a city or needs Ask Linc, and what draws it. The host takes any well-made name, so it doesn't need changing.

## The grid

The grid is four squares across, or two when it's narrower than 640 pixels. A small widget is one square, a
medium one is two side by side, and a large one is two by two. Each goes in the first gap it fits, in order, so
the same list makes sense at either width and nothing has to be kept about where things are.

What's in a card fits itself to the card's width rather than the window's.

## Editing

- A mouse picks a widget up as soon as it moves. A finger has to rest on one first, so that the page can still
  be scrolled.
- The others make way as one is held over them, always from how they were when it was picked up. They wait
  until it reaches another square before moving again, or they'd change places back and forth under it.
- Let go over the side, a widget comes off Home. Escape puts everything back.
- With the keyboard, the arrow keys move the widget that's focused and Delete takes it off. Where it went is
  said to a screen reader. A widget at the side is added at the end by a click or Enter.
- The side has every kind, whether or not it's on Home already, in groups by where they're from: **Time and
  weather**, **Uncloud**, **Ask Linc** and **OpenClaw**. Each opens and closes by itself, the first is open to
  begin with, and taking a widget off with its button opens the one it goes back to. A group's own widget has another
  name there: Ask Linc's is **Overview** and OpenClaw's is **Chat**.
- Until an Ask Linc is connected, its widgets are only their names there, over one button that connects it for all
  of them.
- Several of a kind are told apart to a screen
  reader by their city or their Ask Linc account, or by a number.
- A widget that can be for a city has a button for choosing one. A weather widget that isn't for one yet asks
  as soon as it's clicked.
- Every change is kept as it's made. They're sent one at a time, with only the latest of those that come
  meanwhile, so the last one is always what's kept. Each is sent as whoever made it. Signing out waits for them,
  and drops any that can't be sent, so they're never the next person's.

## Weather

Each weather widget is for its own place. Somebody types a city or town and picks it from a list, which is how a
clock's is chosen too. The host has the list, so nothing that's typed leaves
it, and no browser says where it is.

The host asks [MET Norway](https://api.met.no/) for the forecast, which covers the whole world. The weather
service sees the host's address and the place, to about a kilometer, but nothing about who's asking. As
[its terms](https://docs.api.met.no/doc/TermsOfService) ask, the host:

- says it's Uncloud in each request, with the website's address;
- keeps each forecast until the time MET Norway gives, and a little longer so that not every host asks at
  once, and then asks only whether it has changed;
- waits ten minutes after a failure, showing the last forecast for up to twelve hours;
- credits MET Norway on the card.

Only a Home that's showing the weather asks for it, and everybody with the same place shares one forecast.

The list of places is made from [GeoNames](https://www.geonames.org/export/)' cities of over 15,000 people, by
`scripts/places.mjs`, and is built into the host. A smaller town isn't in it, so its people choose the nearest
that is. Places are found by the name GeoNames has for them, with or without its accents, so it's Köln or Koln
and not Cologne.

What's in the repository was made from GeoNames' files of December 22, 2026. To make it again, download
`cities15000.zip` (unzipped) and `admin1CodesASCII.txt` from
[GeoNames](https://download.geonames.org/export/dump/), then:

```bash
node scripts/places.mjs cities15000.txt admin1CodesASCII.txt
```

**A host built without the list doesn't offer the weather widget**, and never contacts MET Norway.

Both are free to use with credit, under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

Temperatures are kept in Celsius and shown in Fahrenheit where the browser's region uses it, until somebody
chooses. That's one choice for all of somebody's weather widgets.

A place that's on somebody's Home is kept there whole, so it stays if a later list leaves it out.

## Ask Linc

[Ask Linc](https://asklinc.com) keeps track of somebody's money. Each person connects their own accounts to their own
Home: they make an API key in Ask Linc, under **Profile > Account Settings > API Keys**, click **Connect** on
one of the widgets and paste it.

Somebody can connect up to 20, such as one for themselves and one for a business, and each widget is for one of them.
While editing, the key button on a widget chooses which, connects another, and changes one's name or key or disconnects it.

- A widget that's added is for the first account until another's chosen for it.
- Once there are two, each widget says which it's for under its name. Before that there's nothing to tell apart.
- An account that's just been connected is for the widget it was connected from, and for any others that have none.
- When one's disconnected, its widgets ask to be connected. They never change to another account by themselves.
- The same key can't be connected twice. Two keys to the same Ask Linc account can, as Ask Linc doesn't say whose a key is.

There could only be one at first. That one has the id `first`, and widgets put out then, which don't say what they're for,
are for it for as long as it's connected.

A key can only read, but anybody who has it can read all of that account's finances, so:

- The host keeps it sealed under the host key, as it does the tokens for Dropbox, bound to the person it's for. It's never
  sent back to a browser, and nobody else in the household, an administrator included, sees what's read with it.
- Only the host uses it, and only with Ask Linc's address. It follows no redirects.
- Something that isn't an Ask Linc key, such as a password that a browser filled in, is refused before anything's sent.
- A new key is tried before it's kept. One that's refused leaves the last as it was.
- Disconnecting forgets the key here. It still works until it's revoked in Ask Linc.

What Ask Linc says is kept in the host's memory for five minutes, and shared by a person's widgets for the same account. If it can't be reached,
what it last said stands for up to an hour, with the failed refresh and last successful read shown. Nobody's Ask Linc is asked unless one of their widgets is being looked at,
and asking doesn't make it look at the banks again.

What's shown is only what Ask Linc knows:

- An amount it doesn't know is a dash, never zero. Net worth says what it leaves out.
- It says when the balances are from if they're old, if accounts may be missing, and if a bank has to be reconnected.
- The line and the change over 30 days only compare days that count the same things: not a day recorded while a
  bank couldn't be read, nor one from before a kind of balance or a home was known. **An account that's connected or
  removed still moves the total**, and Ask Linc's history doesn't say when that was.
- Amounts are in the currency Ask Linc gives for each, and have no sign where it gives none.

The eye covers every amount in all of a person's Ask Linc widgets. That's kept in the browser, as it's about who can see
that screen. The amounts are still sent to the browser.

`Homebase:AskLinc:Address` sends the host to another Ask Linc, for trying things out. It has to be `https`, or on the same
computer.

## The API

| | |
| --- | --- |
| `GET /api/home` | `{ widgets, weather, linc }`. `widgets` is `[{ kind, size, place, linc }]`, or `null` until they've changed it. `weather` is `{ available, fahrenheit }`. `linc` is `{ connections: [{ id, name }] }`, the first connected first. |
| `PUT /api/home` | `{ widgets }`, all of them in order, 60 at most, each with the `id` of its place and of its Ask Linc account, if it has one. `supportsLincAccounts` says that the page knows about those accounts. Without it, a Home that has any is left as it is (`409`), so that a page from before there could be several can't lose them. |
| `GET /api/home/places?q=` | Places whose names start with what's typed, biggest first. "Portland, Me" narrows it. |
| `PUT /api/home/weather` | `{ fahrenheit }`, or `null` for what's usual where they are. |
| `GET /api/home/weather?place=` | The forecast for the place with that `id`: now, today's high and low, the next hours and the next days. |
| `POST /api/home/linc` | `{ key, name, connectionId }`, kept once Ask Linc has taken the key. Gives the new one's `id` as `added`, and all of the `connections`. The page makes up `connectionId`, 32 hexadecimal digits, and sends the same one if it has to ask again, so that an answer that went missing doesn't leave an account it can't find. |
| `PUT /api/home/linc/{id}` | `{ key, name }`. Whichever's empty stays as it was. |
| `DELETE /api/home/linc/{id}` | Forgets the key. |
| `GET /api/home/linc/{id}` | `{ state, said, cachedAt, called }`. `called` is the account's name when there are several, from the same moment as the key that was used. `state` is `ready`, `empty`, `unset`, `refused` or `unverified`. `said`, when it's `ready`, has net worth, what it's made of, the last 30 days, up to 200 accounts (largest first), and their total count. `cachedAt` gives the last successful read after a failed refresh. |
| `GET /api/home/linc/{id}/transactions` | The same, with the ten newest transactions. |

New mail uses `GET /api/mail/conversations?mailbox=inbox&unread=true`, which was added for it.

## Still open

- **A marketplace.** Widgets by other people would need a way to run code that isn't Uncloud's without
  giving it the page, and a say in what each may read. Nothing here does that yet.
- **The iPhone app** has no Home.
