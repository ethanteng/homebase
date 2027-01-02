# Uncloud's chat

Everybody on the host talks in one place: in channels, and to each other directly, in the browser
and in the iPhone app. People who don't have an account here, such as grandparents, a babysitter or
a friend helping plan a trip, can be asked into a channel with a link, and join without making an
account.

It's Uncloud's own, kept on the host beside everybody's files, and in the nightly backup with them.
It isn't a chat server that other apps connect to, and it doesn't talk to other hosts.
[Why not a chat server](#why-not-a-chat-server) says why.

This document is the design. Phases 1 to 4 are built: the chat for accounts, in
`src/Homebase.Core/Chat`, with [`/api/chat`](#the-api), the Chat switch under **People**, `.chat/` in
the backup and in a host rebuilt from it, [the web app's screens](#the-web-app), and
[guests](#guests) asked in by link, and the iPhone app's Chat tab with its notifications. Phase 5,
[threads](#threads), [reactions](#reactions) and [GIFs](#gifs), is built in the engine and the API,
in the web app and in the iPhone app.
[Still open](#still-open) lists what's left to settle, and [Phases](#phases) the order it's built in.

- [Decisions](#decisions)
- [The shape of it](#the-shape-of-it)
- [Conversations](#conversations), [tags](#tags), [spaces](#spaces), [messages](#messages), [attachments](#attachments) and
  [where you were](#where-you-were)
- [Threads](#threads), [reactions](#reactions) and [GIFs](#gifs)
- [Staying current](#staying-current)
- [Guests](#guests): [invitations](#invitations), [joining](#joining),
  [signed in as a guest](#signed-in-as-a-guest), [coming back](#coming-back),
  [what a guest can reach](#what-a-guest-can-reach), [removing guests](#removing-guests) and
  [keeping it from being abused](#keeping-it-from-being-abused)
- [Who sees whom](#who-sees-whom)
- [Where it's kept](#where-its-kept)
- [The API](#the-api), [the web app](#the-web-app), [the iPhone app](#the-iphone-app) and
  [notifications](#notifications)
- [What changes elsewhere](#what-changes-elsewhere), [Still open](#still-open) and [Phases](#phases)

## Decisions

| | Decided |
| --- | --- |
| What it is | Channels and direct messages for the people on this host, and for guests they ask in by link. Uncloud's own, not a chat server. |
| Who's in it | Every account, unless an administrator turns it off for somebody under **People**. Unlike Mail, it's on by default: a chat is only worth having if everybody's in it. Decided December 2026. |
| Who can ask guests in | Anybody with Chat, to a channel they're in. An administrator can turn guests off for the whole host. Decided December 2026. |
| What a guest can reach | The channels they were asked into, the open ones that share a tag or a space with them, and the people in them, whom they can [write to](#direct-messages-with-guests). No list of everybody, and nothing else in Uncloud. Decided December 2026; direct messages added January 2027. |
| Tags | What groups channels. A guest sees the open channels that share a tag with one of theirs, and joins the ones they want; a channel can have several. Decided December 2026, over being put in all of them and over one tag to a channel. |
| Spaces | Open channels that stand on their own at an address of their own, as a Slack community does. People ask to join and an administrator lets them in, or anybody with the address joins, or only people with an invitation do. They come as guests, with no account, and nothing is emailed. Decided January 2027. |
| Threads | Replies kept with the message they answer and out of the conversation, as Slack's are, and a **Threads** list of the ones you're in, in bold when there's something new. Decided December 2026, after a first version without them. |
| Reactions | Any emoji, with six to hand: 👍 ❤️ 😂 😮 😢 🎉. Decided December 2026. |
| GIFs | Searched on GIPHY with Uncloud's own production keys, carried in Uncloud's builds, and shown in place. GIPHY doesn't allow copies, so a GIF is loaded from GIPHY by whoever reads it. An administrator can turn GIFs off. Decided December 2026. |
| Calls | A button in a conversation starts its call or joins the one that's on, for whoever is in it, guests included ([calls.md](calls.md)). Only while an administrator has calls on. On the iPhone, Calls are behind a switch at the top of Chat. Decided December 2026. |
| Screens | Uncloud's own, in the web app first and then the iPhone app, as with Mail. |
| Staying current | One request kept waiting, as Mail's `/changes` does. No WebSockets, so it works through every tunnel Uncloud can open. |
| Where it's kept | `.chat/` under the host's folder: one database, and the attachments beside it. Not in anybody's own folder, since a channel is everybody's. |
| Encryption | Not end to end. Like files, it's readable by whoever can read the host's disk. |
| Notifications | On the iPhone, for direct messages, mentions and replies in threads you follow, through the relay Mail uses, which says **New message** and nothing more. |
| Libraries | None new. The emoji to choose from are Unicode's own list, kept as data. |

### Why not a chat server

Matrix (Synapse, Dendrite, Conduit), Mattermost, Rocket.Chat and Zulip are the candidates. Each would
bring its own accounts, its own sign-in and its own idea of who's in the household, kept in step with
Uncloud's by hand. Most would bring their own runtime and database too (Python, Node, Go, Postgres,
MongoDB), and its own address, which means Funnel's last port. Their apps, such as Element or
Mattermost's, would be another app for everybody to install and sign in to, beside Uncloud's.
Synapse, Element and Mattermost's server are AGPL, which Uncloud can run beside itself but can't take
code from.

None of them lets somebody without an account into one channel from a link, which is the part that
was asked for. Matrix's guests have to be given an account on the server, and Matrix's encryption
asks everybody to keep keys, which is a lot to ask of a grandparent opening a link from a text.

Vaultwarden is carried because Bitwarden's apps are the point of it: browser extensions, autofill,
phones. Chat has nothing like that to gain. What's left once a server is chosen is the screens, and
those would be Uncloud's to build either way, to have chat in Uncloud's own app.

## The shape of it

```text
 browser, signed in ─────┐
 iPhone app, signed in ──┼──▶ /api/chat ──▶ the chat (Homebase.Core) ──▶ <host root>/.chat/chat.db
 browser, as a guest ────┘     │                                         <host root>/.chat/files/
   (from /c/<invitation>)      │
                               └──▶ /changes, kept waiting ──▶ answers when anything changes

 the chat ──▶ the relay at uncloud.life ──▶ Apple ──▶ "New message" on the phone

 browser, iPhone app ──▶ GIPHY: searching for GIFs, and the GIFs in messages (never through the host)
```

Messages are written once, by the host, and both apps draw them from the same API, as Mail does.
Who somebody is (an account, or a guest) comes from their session and nothing else, and every request
about a conversation checks that they're in it.

## Conversations

**Channels** have a name and are where most talking happens.

- **Open channels** are listed for everybody with Chat, who can look in and join.
- **Private channels** are seen only by the people in them. Anybody in one can add others with Chat.
- **#general** is the one channel every account with Chat is in. It's made the first time somebody
  opens Chat, and can be renamed. It can't be left, made private, or have guests, because it's the
  household's own.
- **Names** are unique on the host, ignoring case, and up to 80 characters. Anybody in a channel can
  change its name and its topic.
- **Archiving** a channel keeps everything and makes it read-only. Whoever made it, or an
  administrator, can archive it and bring it back.
- **Deleting** a channel takes its messages, threads and attachments with it, for everybody, and
  can't be undone. Only an administrator can, from the channel's details, and is asked twice.
  #general can't be deleted. Whoever has the channel open when it goes is shown their list, or
  another conversation, in its place. Its invitations stop working, and guests with no other channel
  are gone with it.
- **Leaving** an open channel takes it out of your list. Leaving a private one means somebody in it
  has to add you again.

**Direct messages** are between two people, or a small group of up to nine.

- Starting one with the same people as an existing one opens that one, as sharing the same files
  twice gives the same link.
- They have no name and can't be left. **Close** takes one out of your list until somebody writes in it
  again.
- A group is for accounts. With a guest it's always two people, and there's more to it, as below.

### Direct messages with guests

Accounts can all write to each other. Where one of the two is a guest, or both are, this applies (decided in January
2027, and all in `ChatService.Direct.cs`):

- **Who can write to whom**: two people in the same channel, or the same [space](#spaces). An archived channel doesn't
  count. A tag doesn't either: a guest sees who's in a channel it opens to them, and writes to them once they've joined.
- **The first message is a request.** It waits, alone, until the person it's to answers, and they can **Accept**,
  **Delete** or **Block**. Answering it accepts it. Until then whoever wrote can change or delete it, and not write
  another. Deleting a request tells nobody, and it stays deleted. Opening the conversation asks nothing: whoever writes
  first is the one asking, even when both have it open.
- **Blocking** works both ways and is offered wherever one of the two is a guest. Neither can write, and both still see
  each other in the channels they share. Whoever is blocked is told only that they can't write, as they would be for
  any other reason.
- **Once they share nothing**, or the space they share has it turned off, what was said stays and neither can write. It
  opens again if they come to share something.
- **A space can have it turned off**: **Members can message each other**, on to start with, in the space's settings. It's
  about that space's channels only. Two people who share another channel can still write.
- **Nothing leaves it**: who's asked, who's blocked and who can be written to are each told only to the person they're
  about, and somebody who can't be written to answers the same whether or not they exist.

### Tags

A tag groups channels: #lake-plans, #meals and #packing might all have **Lake house**. Everybody with an
account sees every open channel anyway, so what a tag changes is what guests see.

- **Set in a channel's details**, by anybody with an account who is in it, as its name is. Up to 10 to
  a channel, each up to 40 characters. Case doesn't matter, and one another channel has already is
  spelled as it is there. #general, which has no guests, can't have any.
- **A guest sees the open channels that share a tag with one they're in.** They can look in, reading
  all of it, and **join** to write. Joining makes them a guest there like any other.
- **Several tags spread.** A guest in Lake house who joins #packing, which is also Camping, then sees the
  Camping channels. That was weighed and chosen in December 2026.
- **A private channel is never opened by a tag**, or named to anybody not in it. Its own guests see the
  open channels that share its tags.
- **Before a tag is saved**, the details name the channels whose guests it lets in, and, when the channel
  has guests, the ones they'd be let into. A tag may also let in guests of channels the person isn't shown:
  private ones they aren't in, and archived ones. Those aren't named, but the details say there may be
  some, and only when there are. So somebody who tries a tag can learn that a private channel has it,
  which was weighed and accepted in December 2026. Save waits for the host to answer.
  **Invite a guest…** names what they'll see besides.
- **Taking a tag off, or archiving**, closes the channel to guests who were only looking in. Those who
  joined stay.
- **A guest taken out of a channel** isn't let back in by its tag. Asking them in again does. One who
  left by themself can come back. Removals made before tag sharing was added aren't recorded as
  blocks against tag-based access.
- **A guest looking in** is told only the tags they share, since another names a group they've no part in.

Built (`ChatService.Tags.cs`, where `OpenToGuest` is the one rule for all of it, `Chat.tsx`, and
`ChatTags.swift`).

### Spaces

A space is a set of open channels that stand on their own, such as a garden club's, with a page at an address of
their own where people outside the house can join. A tag says what belongs together; a space adds a door.

- **Made by an administrator**, from a tag or from any open channels. It has a name, an address, a line on
  what it's about, and a channel people start in. It can be changed later, and channels put in it or taken out.
- **Its address is `/c/<name>`**, as `/c/garden-club`: up to 40 letters, numbers and dashes, so it's never
  mistaken for an invitation, whose token is longer. It isn't a secret, and isn't indexed.
- **Who can join** is one of three, changed whenever:
  - **People you let in**, the default. They give a name, and an answer if the administrator asks a question, and wait.
  - **Anyone with the address**, who are in right away.
  - **Only people you invite**, with a channel's [invitation](#invitations). The address then answers as one that was never made.
- **Nobody is in a space as such.** Whoever is in one of its channels sees the others, and joins the ones they
  want, as with a tag.
- **A channel is in one space at most, and has no tags there.** Putting it in a space takes its tags off, since
  kept, they'd let everybody who joined the space into whatever else has them on the day it came out. So nothing leads
  out of a space, or into it but its address and its channels' invitations.
- **Never #general, a private channel or an archived one.** A channel made in a space can't be private. Anybody
  with an account who's in the space can make one there.
- **Before channels are put in**, the dialog says that everybody who joins can read what's in them already.
- **Somebody waiting** is a guest in no channel, who can reach nothing. Their page asks again every few
  seconds while it's looked at, and opens the space once they're let in, even if its address changes meanwhile. They have their link to come
  back by, since nothing is sent to them. Turned away, they're told so there, and a guest in nothing else is gone.
- **People in a space can write to each other**, unless an administrator turns that off for the space
  ([Direct messages with guests](#direct-messages-with-guests)).
- **Administrators see who's waiting** in Chat, counted on the space's tab and on Chat itself. Phones aren't told.
- **Somebody taken out** of one of its channels who joins again waits to be let in, even where anybody can join. That
  lasts as long as they're a guest here: taken out of the only channel they were in, they're [gone](#removing-guests),
  and somebody gone can join as anybody new does. Where that matters, let people in yourself.
- **An account** doesn't ask: a space's channels are open, and everybody with an account can join those. Its tab shows
  once they're in one.
- **Stopping being a space** keeps its channels with everybody in them, and turns its name into a tag on them.
  Not if another channel has that tag, since everybody who joined the space would be let into that one. Its
  address stops working, and anybody waiting is turned away.

Built for the host and the web app (`ChatService.Spaces.cs`, `ChatSpaceEndpoints.cs`, `ChatSpacePage.tsx`,
`ChatSpaceSettings.tsx`, `ChatRequests.tsx` and the tabs in `Chat.tsx`). In [the iPhone app](#the-iphone-app) a space's
channels are in the list with the rest, and administrators let people in; making and changing spaces is in the browser.

## Messages

- **Text, up to 8,000 characters**, with a little formatting: `**bold**`, `_italics_`, `` `code` ``,
  blocks of code between three backticks, and `>` quotes. Addresses are made into links. What
  somebody typed is kept as typed, and the apps draw the formatting themselves. It never becomes
  HTML, so a message can't run anything or load anything, other than a [GIF](#gifs) from GIPHY.
  Control characters are taken out, and so are the ones that force text the other way round, so a
  message can't be drawn as something it doesn't say; the marks that writing right to left can need
  stay.
- **Links aren't fetched.** There are no previews of the pages messages link to, so nothing anybody
  writes, a guest included, makes the host fetch anything.
- **Emoji by name.** `:wave:` turns into 👋 as its last colon is typed, and `:` with two letters
  offers up to six to choose from. Slack's names work, Unicode's own do too, and a flag goes by its
  country's code (`:flag-us:`). Nothing changes in code, or in `10:30`, `https://` or `:D`. What's kept
  and sent is the emoji itself, so the host knows nothing of the names. They're in `emojiNames.json`,
  the same file for the web and the iPhone, made by `scripts/emoji-names.py` from `emoji.json` and the
  familiar names in `scripts/emoji-names.txt`. Built (`chatEmoji.ts`, `ChatEmojiNames.swift`).
- **Mentions.** Typing `@` offers the people in the conversation. A mention is kept as `<@id>` and
  drawn with the person's name as it is now, so it survives the person being renamed. Mentioning
  everybody in a channel at once (`@channel`) is for later.
- **Editing** your own messages, any time. An edited message says so. Earlier wording isn't kept.
- **Deleting** your own messages. The text and its attachments are gone from the host at once, and
  the message's place says **Message deleted**. A backup taken before then still has it, as it would
  a deleted file.
- **Somebody else's messages** can't be changed or deleted by anybody in the first version, the
  administrator included. What a channel should be able to do about somebody posting what they
  shouldn't is in [Still open](#still-open).

## Attachments

- **Up to 10 to a message, each up to 100 MB.** Funnel is bandwidth-limited, and the limit is the
  same for everybody, so nobody's attachment works at home and fails from outside.
  `Homebase:Chat:MaxAttachmentBytes` changes it.
- **Uploads** come the way Mail's do: `POST /api/chat/uploads?name=`, with the file as the body,
  kept under `.chat/uploads/` until the message is sent. An upload that isn't sent within a day is
  cleared away.
- **Shown as shared links show files**, using the same kinds (`SharePreview`): pictures, video,
  audio, PDFs and text, with small previews of pictures made the same way. Anything else is a file to
  download. Each attachment is served with a policy that lets nothing in it run, as Mail's are, so a
  page somebody attaches can't act as whoever opens it.
- **Copies, both ways.** **From My files** copies a file into the message, and **Save to My files**
  copies an attachment into a folder of your own. The chat never reaches into anybody's folder, so
  moving, sharing or deleting the original changes nothing in the chat, and the reverse.
- **They count towards the volume everybody shares**, not towards anybody's own usage, as a channel's
  attachments aren't anybody's alone. **Settings** shows how much Chat holds.

## Threads

A reply in a thread answers one message without adding to the conversation, so a side conversation
doesn't carry everybody else's along with it.

- **Any message can be replied to**, in a channel or in direct messages, by anybody who can write
  there, guests included, and only a message in that same conversation. A reply to a reply goes in
  the same thread: threads don't nest, and the host keeps the thread's first message.
- **The message shows its thread**: how many replies there are, the pictures of the last few people
  who replied, and when the last reply came. Opening it shows the message and its replies beside the
  conversation, at the first reply you haven't seen, as a conversation does.
- **Also in the conversation.** A reply can be sent to the conversation too, with a tick, for
  something everybody should see. It shows there with the start of what it answers above it.
- **Replies are messages.** Text, attachments, mentions, GIFs, reactions, editing and deleting work
  as they do in the conversation, with the same limits.
- **Deleting a message that has replies** keeps its place, which says **Message deleted**, and the
  replies stay.
- **An archived conversation's threads** are read-only too.

### Following a thread

- **You follow a thread** you started, replied in or were mentioned in, and you can follow or stop
  following any thread from the thread itself, including one in a direct message. Replying, or being
  mentioned, again follows it again. In direct messages everybody in them starts out following every
  thread, since a thread there is as much theirs as the conversation is. **Leaving a channel stops
  following its threads.** How far you'd read is kept, so being mentioned after you rejoin follows it
  again from there, not from the first reply.
- **Threads, at the top of Chat**, lists the threads you follow, the newest reply first, at most 100
  at a time, each with its message and its newest reply. A thread with replies you haven't seen is in
  bold. How many such threads there are is counted with Chat's new direct messages and mentions. A
  reply that was also sent to the conversation is counted with the conversation and not again as a
  thread, and it doesn't leave the thread bold on its own.
- **How far you've read** in each thread you follow is kept on the host, as it is for a conversation,
  so reading a thread on the phone marks it read in the browser. A reply you just wrote is already
  read there, as a message you sent is.
- **Leaving a conversation**, or being taken out of it, drops its threads. They leave the list, and
  asking for one answers *not found*, as the conversation itself does.
- **Replies don't make a conversation new.** Only what's said in it does, a reply sent there too
  included. A reply that stays in the thread doesn't move how far anybody has read in the
  conversation, doesn't change what the conversation last said or where it sits in the list, doesn't
  bring closed direct messages back, and doesn't count as a mention on the conversation.

## Reactions

- **Any emoji**, on any message that's still there, by anybody who can write in the conversation,
  guests included. 👍 ❤️ 😂 😮 😢 🎉 are offered first, and the rest are found by name, from
  Unicode's own list of emoji with its names. Choosing one you've already reacted with takes it back.
- **Shown under the message**: each emoji, how many reacted with it, and yours marked. Pointing at
  one, or touching and holding it on the phone, says who.
- **Up to 20 different emoji** on one message, and a 21st is refused. Each person can react with as
  many of those as they like, one of each.
- **Nobody is told.** A reaction doesn't notify anybody's phone and doesn't make a conversation new.
  It shows for whoever is looking.
- **Deleting a message** takes its reactions with it. The reactions of somebody who has gone stay,
  under their name, as their messages do.
- **What the host takes**: one emoji, skin tone and all, made only of the characters Unicode uses for
  emoji, so a reaction can't be words.

## GIFs

- **GIF, beside the paperclip**, searches GIPHY, showing what's trending until something is typed,
  and sends the one chosen as a message of its own. **Powered by GIPHY** shows wherever it's
  searched, as GIPHY requires.
- **Shown in place**, playing, as soon as the message is on screen, with its title for whoever can't
  see it, and who put it on GIPHY when GIPHY says. The app asks GIPHY for the GIFs it's showing by
  their ids, all of a page's at once, and loads the picture from the address GIPHY gives then, which
  is only ever one of GIPHY's own (`i.giphy.com`, `media.giphy.com`, or `media0.giphy.com` through
  `media4.giphy.com`). A GIF GIPHY no longer has shows as its title, saying it's gone.
- **From GIPHY, not the host.** GIPHY's rules don't allow keeping a copy of a GIF, or searching or
  loading GIFs through a server. So searching goes straight from the browser or the phone to GIPHY,
  and a GIF in a message is loaded from GIPHY by everybody who reads it, guests included. GIPHY sees
  their address, and what they search for. Pages already send no referrer. The search may send the
  host's origin to `api.giphy.com` and nowhere else, so a key GIPHY limits to that origin still works,
  and a shared link's address is not handed on. **Settings** says so beside the switch.
- **Nothing else goes to GIPHY.** GIPHY suggests telling it each time a GIF is shown, chosen and
  sent, with an id for each person. Uncloud doesn't.
- **Uncloud's own keys**: a production key for the web and another for the iPhone, since GIPHY asks
  for one for each platform. They come from secrets in CI and are built into the Mac app's host,
  which gives each app only its own: the browser the web key, and the iPhone app, which says it's
  asking (`GET /?app=iphone`), the iPhone key. They aren't in the code. A key an app uses can be read
  out of it, as any app's can. A host built without them offers no GIFs. `Homebase:Chat:Giphy:WebKey` and
  `Homebase:Chat:Giphy:IosKey` set them, such as to try a beta key.
- **Rated PG to start with.** An administrator chooses G, PG, PG-13 or R, and GIPHY leaves out
  anything rated higher.
- **An administrator can turn GIFs off** under **Settings**, for everybody, guests included, and
  every app open is told at once. GIFs already sent then show as their title and a link to GIPHY's
  page for that id, not the picture's address, and load nothing.
- **What a message keeps**: the GIF's id at GIPHY, its size, to keep its place while it loads, its
  title, for when GIPHY no longer has it, and who put it on GIPHY. Not the address of its picture:
  GIPHY's rules don't allow keeping its media addresses, so a GIF GIPHY takes down stops being shown.
  The id is only letters and digits, and names nothing but a GIF at GIPHY, so a message can't be
  made to load anything else. The title and who put it on GIPHY are shown as text, as a message's
  words are.
- **In the list** a GIF's message says **GIF**, and it tells phones as any message does. A GIF sent
  as a reply tells as that reply does.
- **Not edited.** The host refuses an edit of one. A GIF can be deleted, and another sent.

## Where you were

- **Each person's place in each conversation** is kept on the host, so reading on the phone marks it
  read in the browser too. So is their place in each [thread they follow](#following-a-thread).
- **The list** shows conversations with anything new in bold. Direct messages and mentions show a
  count.
- **Opening a conversation** goes to the first message you haven't seen, with a line above it.

## Staying current

`GET /api/chat/changes?since=<cursor>&wait=25` works as Mail's does: it answers as soon as anything
changes for the person asking, or after the wait with nothing, and the apps ask again each time it's
answered. Every list it gives carries a `cursor`.

- **What's in an answer**: conversations with messages added, edited, deleted or reacted to, or
  replied to in a thread; conversations the person has been added to or taken out of; their place in
  a conversation moved on another device; and people renamed, turned off or removed. `threads` says
  a thread they follow changed, or their place in one moved. The app then reads those again, and the
  list, which is where the count of threads with something new lives.
- **Each change is numbered** in `chat.db`. More than 500 since the cursor answers `many`, and a
  cursor from another database, such as one put back from a backup, answers `reset`. Either way, the
  app reads what it shows again.
- **Asked again every few seconds** while it waits, whatever happens, as Mail's is, for a change that
  came some other way.
- **The numbers are the whole host's.** Somebody watching their cursor could tell that something
  happened somewhere else on the host, but not where or what. That isn't worth a separate count for
  each person.
- **Typing and who's here** are for later.

Over HTTP/1.1 a browser keeps six connections to one address. This request takes one, and Mail's
another while Mail is open, which leaves enough for everything else.

## Guests

A guest is somebody without an account who was asked into a channel by link. They join with a name,
and they're in.

### Invitations

- **Anybody in a channel can make one**, from the channel's **Invite a guest…**. Not for #general, and
  not for direct messages.
- **One link for as many people as it's sent to**, so it can go in a family group text. It lasts 7
  days, unless whoever makes it chooses a day, 30 days, or until it's turned off. It can be limited to
  a number of people.
- **Listed in the channel** for the people in it: who made each link, when it ends and how many have
  joined through it. Anybody in the channel can turn one off. That stops anybody else joining
  through it, and doesn't take out anybody who already has.
- **The address is the whole of the key**, as a shared link's is: 32 random bytes as base64url, at
  `/c/<token>`. The host keeps its hash to find it by, and a copy sealed with `host.key`, so anybody in
  the channel can copy it again.
- **It needs Access from anywhere**, since guests are outside the house by definition. The address it
  gives is the host's public one, as a shared link's is. When there isn't one, **Invite a guest…** says
  nobody outside can open the link until **Access from anywhere** is on, as **Share…** does.

### Joining

- **`/c/<token>` is a page of its own** that needs no session, like `/s/<token>`, and isn't indexed. It
  says which channel it is and who's asking, and asks for a name, and an email address if they like.
- **A link that's been turned off, has run out, is full, or was never made** all answer the same:
  this invitation isn't open any more, so ask whoever sent it for another. Guests being turned off on
  the host answers the same way.
- **A name is 1 to 60 characters**, without control characters. Everywhere it appears it has
  **Guest** beside it, so a guest calling themself "Mum" can't pass for the account called Mum.
- **Somebody signed in to Uncloud** who opens an invitation joins the channel as themself, not as a
  guest.
- **A guest already signed in on that browser** joins as the same guest. Somebody asked into two
  channels is one guest in both.

### Signed in as a guest

- **A cookie of its own**, `uncloud_guest`: 32 random bytes, of which the host keeps only the hash,
  as it does for an account's session. Thirty days, renewed as it's used. `HttpOnly`, `SameSite=Lax`,
  and `Secure` whenever it came over HTTPS.
- **Only Chat reads it.** The middleware never makes a signed-in account out of a guest's cookie.
  Its path is `/api/chat`, so the browser sends it with nothing else, and the middleware reads it
  only there and only when no account is signed in on that browser. Every other API answers a guest
  as it answers somebody not signed in at all. A guest can't reach anybody's files, mail or passwords
  through some other route, because there's no other route that knows who they are. Within Chat, a
  route a guest may use asks for `ChatAsker`, and every other one for `CurrentUser`, which a guest
  never is (`ChatGuestEndpoints.cs`).
- **The same rules as everything else**: a same-origin `Origin`, and `X-Homebase-Request: 1` on
  anything that changes something.

### Coming back

A guest has no password, and Uncloud sends no mail of its own. So each guest has **a link of their own to come
back by**, and can come back by **their email address** if they gave one, for their other devices, or
for when their browser forgets them.

- **Their link is shown right after they join**, before their channel, with **Share** and **Copy**,
  and is on their page afterward, under **Your link**. Opening it, at `/c/back/<token>`, signs that
  browser in as them. It lasts as long as they do.
- **Their email address is asked for with their name, and can be left out.** **Use your email**
  on an invitation, open or not, and `/c` on a browser that isn't signed in, ask for it and sign that
  browser in. Nothing is ever sent to it.
- **The sign-in page leads there too**, for a guest who only knows this Uncloud's address: **I'm a chat
  guest** goes to `/c`. On a browser a guest is still signed in on, their name and **Open Chat** are above
  signing in instead, and signing in stays, since somebody with an account may once have come as a guest.
  Neither shows while guests are off, on a new Uncloud, or to somebody signing in for one thing, such as adding a computer.
- **A link that was replaced** offers their email instead.
- **Nobody checks the address is theirs**, so whoever knows this Uncloud's address and a guest's email
  can come in as that guest: read their channels and their direct messages, and write as them. That was weighed and
  chosen in December 2026, over a password beside it, and over it working only from the channel's invitation, and again
  for direct messages in January 2027. Invitations said so beside the email until then; they and a space's page now say
  only that it's to make coming back easier, and the help page says the rest.
  Looking for addresses is slowed as wrong passwords are.
- **One guest to an address.** Somebody joining with one another guest gave is told so, not signed in
  as them. It can't be changed or added later. Only its hash is kept, so nobody can read it back.
- **Make a new link** replaces it and signs them out everywhere else, for when it's gone somewhere it
  shouldn't.
- **Kept as invitations are**: its hash to find it by, and a copy sealed with `host.key` to show them
  again.
- **Somebody who loses** their browser's cookie and their link, and gave no address, is asked in again,
  as a new guest. The old one can be removed.

### What a guest can reach

- **The channels they're in**: reading them, writing, attaching, editing and deleting their own
  messages, replying in threads, reacting, sending GIFs, and seeing who's there.
- **Open channels that share a [tag](#tags) with one of those**: reading them, seeing who's there, and
  joining.
- **[Direct messages](#direct-messages-with-guests)** with people who share a channel or a space with them.
- **Not** any other open channel, #general, anybody outside
  their channels, or Files, Mail, Passwords, Settings or anything else in Uncloud.
- **The names people show**, and never their usernames.
- **Every request about a conversation** checks that the guest is in it, or that a tag opens it to
  them, and any other answers *not found*, so its existence isn't confirmed.
- **Leaving** a channel is up to them. A guest in no channel any more is
  [removed](#removing-guests).

### Removing guests

- **Anybody in a channel can take a guest out of it.** An administrator can take a guest out of
  everything from **Settings**, under **Guests**, which lists every guest with their channels, who
  asked them in and when they were last there, and every invitation.
- **Turn off email sign-in** in the guest list signs that guest out everywhere and removes email as a
  sign-in option. The guest can still use their personal link and keeps their channels and messages.
- **A guest in no channel is gone**: their sessions and their link to come back stop working. Their
  messages stay, under their name, with **Guest** beside it.
- **Guests can be turned off for the host**, under **Settings**. That signs every guest out and turns
  every invitation off, and keeps their channels and messages. Turning guests on again lets the guests
  who were there come back with their own links or emails. Invitations stay off, since they may have travelled.
- **Deleting an account** turns off the invitations it made. The guests it asked in stay.

### Keeping it from being abused

The figures here are where to start, and kept in one place to change.

- **Looking for invitations**: an invitation page that doesn't exist counts as a failed sign-in does
  (`LoginThrottle`), per client address, so ten in fifteen minutes refuses more. Through the tunnel the
  client's own address is used, as it is for signing in.
- **Looking for a guest's email**: an address no guest gave, or joining with one that another did,
  counts the same way.
- **Joining**: at most 20 people through one link in an hour, and at most 20 new guests at a
  [space's](#spaces) address, asking or joining. At most 200 can be waiting for one space.
- **Writing**: a guest can send 30 messages a minute, replies included, react 60 times a minute, and
  attach up to 1 GB a day.
- **Writing to people**: a guest can start direct messages with 20 people an hour, each with one message until it's
  accepted, and anybody can block them.
- **Nothing fetched, nothing run**: no link previews, no pictures loaded from the internet other than
  GIFs from GIPHY's own addresses, and formatting that never becomes HTML, as above.

## Who sees whom

Today, [a member can't see that other accounts exist](multi-user.md#roles). Chat changes that for
everybody who has it.

- **People with Chat see each other's names**, the names their accounts show, to add to channels,
  start direct messages and mention. Usernames aren't shown, since a username is half of signing in.
- **Somebody turned off, or with Chat off**, isn't offered for any of that, and their old messages
  still show their name.
- **Guests see only the people in their own channels**, and in those a [tag](#tags) opens to them.
- **Administrators** see every channel's name, open and private, how many people and guests are in
  it, and how much its attachments take. They manage guests and invitations, and archive and delete
  channels. Uncloud doesn't show them private channels they aren't in, or anybody's direct messages.
- **GIPHY**, while GIFs are on, sees the address of whoever searches for a GIF or reads one, and
  what they search for ([GIFs](#gifs)).
- **Not end-to-end encrypted.** As with files and mail, whoever can read the host's disk, or use
  `sudo` on it, can read `chat.db`. Uncloud keeps people apart in Uncloud, not from the host's
  administrator.

**Chat off for somebody** works as Mail's switch does. Nothing under `/api/chat` answers them, and
it says why in words. Their channels and messages are kept. Turning it on again puts them back where
they were.

## Where it's kept

```text
<host root>/
  users/…            everybody's own folders, as now
  .chat/
    chat.db          conversations, who's in them, messages, places, and the numbered changes
    files/           attachments, one file each, named by id
    uploads/         attachments still on their way, cleared after a day
```

- **Not in anybody's folder**, because a channel is everybody's. That keeps it out of everybody's
  file listing and out of every synced folder too, since only folders under `users/` are synced.
- **Hidden, as `.chat`**, not `chat`. A library from before accounts can have files of its own at the
  top of the host's folder, which an administrator is offered to move into their own
  (`UserPaths.Unclaimed`). A folder called `chat` could be one of those, or be offered as one. Nobody's
  files can be called `.chat`, since Uncloud never makes or shows a name starting with a dot.
- **Not in the control database**, which is about who people are and what unlocks things, and should
  stay small. Messages grow. Guests, their sessions and invitations *are* about who, so those are kept
  in the control database (below).
- **In the nightly backup.** `chat.db` is where messages are kept, not an index made from something
  else, so it's copied with SQLite's online backup and staged with the host, as the control database
  is. `files/` is backed up as it is, and `uploads/` is left out.
- **Wherever `users/` goes, `.chat/` goes too**: when the Mac app moves a host into an account of its
  own (`--legacy-config`), when a host is rebuilt from its backup (`HostRebuild`), and in what the
  host is counted as holding (`StorageAllotment`). Each of those names `users/` alone today.

In the control database:

```sql
chat_guests(id, display_name, invited_by → users.id ON DELETE SET NULL, created_at, seen_at,
            back_hash, back_token,                     -- the link to come back by: its hash, and a sealed copy
            email_hash)                                -- the address to come back by, if they gave one: unique
chat_guest_sessions(token_hash, guest_id → chat_guests.id ON DELETE CASCADE,
                    created_at, expires_at, seen_at)
chat_invitations(id, token_hash, token, conversation_id, created_by → users.id ON DELETE CASCADE,
                 created_at, expires_at, max_people, joined, turned_off_at)
```

Whether GIFs are on, and the rating chosen, are two of the host's settings there, as whether guests
are on is.

In `chat.db`:

```sql
conversations(id, kind, name, topic, private, everyone, created_by, created_at, archived_at, space)
                                                       -- kind: channel or direct; everyone: #general
spaces(id, name, slug, about, joining, question, start, created_by, created_at, messages)
                                                       -- joining: ask, open or invited; start: a channel;
                                                       -- messages: whether its people can write to each other
requests(space, person, name, answer, asked_at)        -- who's waiting to be let in
people(conversation_id, person_id, guest, joined_at, read_to, closed, notify, pending)
                                                       -- pending: a request they haven't accepted
blocks(person, blocked, at)                            -- who has blocked whom, where one is a guest
messages(id, conversation_id, author_id, body, created_at, edited_at, deleted_at,
         thread, shown, gif)                           -- thread: the message the thread is on, even when
                                                       -- this one answered a reply; shown: also in the
                                                       -- conversation; gif: what a GIF keeps
attachments(id, message_id, name, content_type, size)
tags(conversation_id, tag, tag_key)                    -- tag_key: in lower case, to match by
removed(conversation_id, person_id)                    -- guests taken out, whom a tag doesn't let back in
followers(message_id, person_id, read_to, following)   -- who follows a thread, and how far they've read it
reactions(message_id, person_id, emoji, created_at)
changes(number, conversation_id, kind, ref)            -- what /changes reads
```

On a chat already kept, `thread`, `shown`, `gif` and `space`, and the `followers`, `reactions`, `tags`, `removed`, `spaces`,
`requests` and `blocks` tables, and `pending` on `people` and `messages` on `spaces`, are
added when it is opened, as `notify` was. `CREATE TABLE` alone does not add columns to `messages`.

`people` names accounts and guests whose rows are in the other database, so nothing cascades between
the two. Deleting an account or a guest is followed in code, which takes them out of their
conversations, and a check when the host starts tidies anything left over, such as from a restore of
one database and not the other.

## The API

Under `/api/chat`, with the same rules as the rest: `X-Homebase-Request` on every change, problems in
words in `detail`, *forbidden* in words to an account without Chat, and *not found* for any
conversation that isn't the caller's. **G** marks what guests can use, limited to their own channels.

| | |
| --- | --- |
| `GET /` | The caller's conversations with what's new in each and what each last said (`last`: who, the start of it on one line, and how many files), the open channels (for a guest, those that share a tag or a space with one of theirs), the `spaces` they're in (for an administrator, all of them, with how many are waiting), the people they can see, whom of those they can write to (`canMessage`) and have `blocked`, and a `cursor`. Direct messages with a guest have a `state`: `new`, `waiting`, `request`, `open`, `blocked` or `ended`. Opening it puts an account in #general, made then if nobody has opened Chat before. **G**. Built. |
| `POST /conversations` | A channel, `{ name, topic, private, people, space }`, or direct messages, `{ kind: "direct", people }`. **G** for direct messages, with one person. Built. |
| `GET /conversations/{id}`, `PATCH /conversations/{id}`, `DELETE /conversations/{id}` | One conversation as the caller sees it, with whether they can archive it (`canArchive`) and delete it (`canDelete`), and its `tags`; `{ name, topic, archived, tags, expectedTags }`, where `tags` takes the place of all it had, and is refused (412) when those weren't `expectedTags`; and deleting a channel, for an administrator who can see it. Built. |
| `GET /conversations/{id}/unseen?tag=…` | Whether tags not saved yet, `tag` once for each, would let in guests of channels the caller isn't shown: `{ unseen }`. For an account in the channel. Built. |
| `POST /conversations/{id}/join`, `POST /conversations/{id}/leave`, `POST /conversations/{id}/close` | Joining an open channel, leaving one, and closing direct messages. **G** can leave, close, and join what a tag opens to them. Built. |
| `POST /conversations/{id}/answer`, `PUT /people/{person}/block` | `{ accept }`: accepting or deleting somebody's request to write; and `{ on }`: blocking somebody, or not any more, where one of the two is a guest. **G**. Built. |
| `POST /conversations/{id}/people`, `DELETE /conversations/{id}/people/{person}` | Adding people with Chat to a channel, and taking somebody out of it: a guest, by anybody in it; an account, only by themself or an administrator. Built. |
| `GET /conversations/{id}/messages?before=&after=&limit=` | A page of messages, at most 100, with everybody who wrote, is mentioned in or reacted to them, and how far the caller has read. Replies aren't in it, other than those sent to the conversation too. **G**. Built. |
| `POST /conversations/{id}/messages` | `{ body, attachments }`; `{ thread, shown }` for a reply, `thread` being the message it answers; or `{ gif }`, the GIF chosen (`{ id, width, height, title, user }`, as GIPHY gave them), which may be a reply too and otherwise has no text and no attachments. A reply to a reply names that reply, and the host keeps the thread's first message. The message it answers is in this conversation, or the host refuses. **G**. Built. |
| `GET /messages/{id}/thread?before=&after=&limit=` | The message the thread is on and a page of its replies, at most 100, oldest first: the newest if neither is set, those before `before`, or after `after`, as a conversation's messages are. The id may be that message or one of its replies. With everybody who wrote, is mentioned in or reacted to them, how far the caller has read, and whether they follow it. **G**. Built. |
| `POST /messages/{id}/read`, `PUT /messages/{id}/follow` | `{ to }`: how far the caller has read in a thread; and `{ on }`: following it or not. The id is the message the thread is on, or one of its replies. **G**. Built. |
| `GET /threads?before=&limit=&space=` | The threads the caller follows, the newest reply first, at most 100. `before` is that newest reply's id, and `space` takes a space ID, `direct` for direct messages, `home` for channels outside of spaces, or an empty string for both. Each comes with its message and its newest reply. **G**. Built. |
| `PUT /messages/{id}/reactions` | `{ emoji, on }`: reacting to a message, or taking the reaction back. **G**. Built. |
| `PATCH /messages/{id}`, `DELETE /messages/{id}` | Editing and deleting one's own. **G**. Built. |
| `POST /conversations/{id}/read` | `{ to }`: how far the caller has read. **G**. Built. |
| `POST /uploads?name=` | A file to attach, as the request body. **G**. Built. |
| `POST /uploads/from-files` | `{ path }`: a copy of a file in the caller's own folder, to attach. Built. |
| `GET /attachments/{id}?download=` | An attachment, shown or, when asked, downloaded. **G**. Built. A small picture of it (`?preview=`) isn't yet. |
| `POST /attachments/{id}/save` | `{ folder }`: a copy into the caller's own folder. Built. |
| `GET /changes?since=&wait=` | What changed since the cursor ([Staying current](#staying-current)). **G**. Built. |
| `GET`, `POST /conversations/{id}/invitations`, `DELETE /invitations/{id}` | A channel's invitations that still work: listing them, making one (`{ lasts, maxPeople }`, `lasts` one of `day`, `week`, `month` or `forever`), and turning one off. Built. |
| `PUT /device`, `DELETE /device` | `{ token, sandbox }`: this phone, to be told of new messages, or no longer ([Notifications](#notifications)). Built. |
| `PUT /conversations/{id}/notify` | `{ notify }`: `all`, `mentions` or `none`, what the caller's phones are told of in a conversation they're in. Built. |

Each message says the message its thread is on (`thread`), the thread's first message even when this
one answered a reply, and whether it's in the conversation too (`shown`);
for a message with replies, how many, when the last came, who last replied, and, for the caller,
whether they follow it and how many they haven't seen (`replies`); its `reactions`, each emoji with
who reacted with it, in the order they were first chosen; and its `gif`. `GET /` says how many
threads the caller follows have unseen replies that stayed in the thread (`threads`), and, while
GIFs are on, the key and rating to search GIPHY with (`gifs`): the web key, or with `?app=iphone` the
iPhone key, each app getting only its own.

For guests, with no session needed to start:

| | |
| --- | --- |
| `GET /join/{token}` | What the invitation is to, who sent it, and who this browser is already. Built. |
| `POST /join/{token}` | `{ name, email? }`: joining, which signs this browser in as the guest. A new guest's answer has their link to come back by. Built. |
| `POST /back/{token}` | Coming back by link, which signs this browser in. Built. |
| `POST /back` | `{ email }`: coming back by the address they gave, which does the same. Built. |
| `GET /space/{name}` | The [space](#spaces) at an address, and how this browser stands with it: in it, waiting or neither. By its id too, for somebody in it or waiting. Built. |
| `POST /space/{name}` | `{ name, email?, answer? }`: asking to join, or joining, which signs this browser in as the guest. An email another guest here gave brings them back instead. Built. |
| `GET /me`, `POST /me/link`, `DELETE /me` | The guest's own: their link to come back by, a new one, and signing out. Built. |

For administrators, still under `/api/chat`:

| | |
| --- | --- |
| `GET /spaces` | What spaces' addresses start with, and whether anybody outside can open one. Built. |
| `POST /spaces`, `PATCH /spaces/{id}`, `DELETE /spaces/{id}` | `{ name, slug, about, joining, question, start, add, remove }`, `add` and `remove` being channels: making a space, changing what's given of it, and stopping it being one. Built. |
| `GET /spaces/{id}/requests`, `POST /spaces/{id}/requests/{person}` | Who's waiting, with what they answered, and `{ letIn }` for one of them. Built. |

And under `/api/host/chat`, which only an administrator reaches: the channels and how
much they hold, `DELETE /channels/{id}`, the guests and invitations, `DELETE /guests/{id}`,
`DELETE /guests/{id}/email-recovery`, and `PUT /guests` with `{ on }`. Under **People**, `PUT /api/users/{id}/chat` with `{ on }`, each person's
`chat` in `GET /api/users`, and `chat` in `GET /api/session` for the apps to show it only to whoever
has it, and `guests` there, whoever asks, for whether guests can come in. The guests and invitations are `GET /guests`, and an invitation turned off is
`DELETE /invitations/{id}`. Built. `GET /gifs` says whether this host can have GIFs, whether they're
on, and their rating, and `PUT /gifs` with `{ on, rating }` changes them. Built.

## The web app

- **Chat in the sidebar**, beside Mail, for whoever has it, with how many new direct messages and
  mentions there are, and threads with something new. Loaded only when it's opened, as Mail is.
- **On the left**, channels. **New channel** and **New message** are above,
  and **Find channels** lists the open ones to look in on or join. Channels with [tags](#tags) are under
  each of them, with the open ones there that the person hasn't joined in gray.
- **Messages**, a tab beside **Home**, has every direct message, whoever it's with (2B, chosen in January 2027). Requests
  are a row above them (3B), and one alone opens when it's clicked. Clicking somebody's name on a message offers
  **Message** and **Block** where one of the two is a guest (`ChatDirect.tsx`).
- **Spaces** have a tab each after those, with **Home** for every channel in none, each with how much is new in
  it (2B, chosen in January 2027). In a space's tab are its channels and threads and, for an administrator,
  **Requests**, a page of who's waiting (5A). A guest who's only there for one space sees its name
  in place of *Chat*, and the tabs **Channels** and **Messages**. An administrator makes a space with the **+** after the
  tabs, or beside a tag.
- **On the right**, the conversation: oldest at the top and newest at the bottom, each person's
  messages together, the day between days, and a line where you'd read to. The channel's name, topic
  and people above, and its details: name, topic and tags, who's in it, adding people, leaving, archiving,
  deleting, and closing direct messages, and **Invite a guest…** for a channel guests can be asked into.
- **Writing**: Return sends and Shift-Return starts a new line. Drop files on it, paste a picture, or
  use the paperclip to attach. `@` offers the people in the conversation, and the one chosen is sent as
  a mention. Your own messages can be edited and deleted from beside them.
- **Attachments**: pictures, video and sound shown in place, other files as a card, each with
  download and **Save to My files**.
- **On a narrow window**, the list or the conversation, with a way back to the list.
- **For guests**, `/c` is the same conversation without the rest of Uncloud: their channels, if
  they're in more than one, and their link to come back by. At the foot of it, and of the pages for
  joining and coming back, is a quiet credit, *Chat by Uncloud · uncloud.life*, as booking pages have.
- **Threads**: **Reply in thread** beside each message, and the replies under one, open the thread
  in a column on the right beside the conversation (layout A, chosen in December 2026 over the thread
  in place of the conversation or opened under the message), and on a narrow window in its place. A
  bell there follows it or stops. **Threads** is at the top of the list, with how many have
  something new. Built (`ChatThread.tsx`, `ChatThreads.tsx`).
- **Reactions**: a smiley beside each message offers the six and a picker for the rest, from
  Unicode's list (`emoji.json`, made by `scripts/emoji-data.py`, and loaded only when a picker opens),
  searched by name, with a skin tone kept for next time. An emoji from the computer's own picker can
  be typed into its search too. The reactions under a message add yours, or take it back, when
  clicked. Built (`ChatReactions.tsx`).
- **GIFs**: **GIF** beside the paperclip opens a picker to search GIPHY. Built (`ChatGifPicker.tsx`),
  and **Chat GIFs** in **Settings** (`HostChatGifs.tsx`).

## The iPhone app

- **A Chat tab** beside Files and Mail, for whoever has it, with how many new direct messages and
  mentions there are on it, and threads with something new. Built (`ChatView.swift`,
  `ChatConversationScreen.swift`, `ChatModel.swift`, and `Chat.swift` and `ChatMarkup.swift` in
  UncloudKit).
- **The list is the conversations, most recently used first**, each with what it last said
  ("Jo: tomatoes are in"), as Messages lists them: channels and direct messages together, a dot for new
  direct messages and an @ for a mention. The user chose this over the web's channels-then-direct-messages
  in December 2026, since on a phone what's new matters most. **+** makes a channel, starts direct
  messages, or finds open channels to look in on and join.
- **A conversation reads as it does on the web**: each person's messages together under their picture
  and name, the day between days, the line where you'd read to, **Guest** beside a guest, and the same
  formatting, with pictures shown in place. Touch and hold a message for what can be done with it
  (below).
- **Writing**: `@` offers the people in the conversation, `:` offers emoji, and **+** attaches photos, which are sent as
  JPEG without where they were taken, or files. Each is sent to the host as it's added.
- **Current while it's open** through the same `/changes`, and through [notifications](#notifications) when it
  isn't.
- **Guests use the browser.** The app signs in with an account.
- **[Tags](#tags)** are set in a channel's details. The list stays most recent first, not grouped by them.
- **[Direct messages with guests](#direct-messages-with-guests)** are in the list with the rest. A request has
  **Block**, **Delete** and **Accept** in place of writing, and where nothing can be written a line says why. Tapping
  somebody's picture on a message opens a menu with **Message** and **Block** (chosen in January 2027 over a card), and
  **New Message** offers the guests who can be written to. Built (`ChatGuestViews.swift`).
- **[Spaces](#spaces)**: the space's name is beside its channel's in the list, in **Find Channels** and at the top of the
  conversation (chosen in January 2027 over choosing a space above the list). While somebody is waiting to be let in, an
  administrator has **Requests** first in the list, which opens who they are and what they answered, with **Turn Away**
  and **Let In**. Spaces are made and changed in the browser. Built (`ChatGuestViews.swift`).
- **Touch and hold a message** (design A, chosen in December 2026 over the thread as a sheet over the
  conversation, and over swiping to reply with the phone's own menu): everything else dims, the
  message stays where it was, the six reactions are above it with **+** for any emoji from the emoji
  keyboard, and below it **Reply in Thread**, **Copy**, and for your own **Edit** and **Delete**, as
  Messages shows its own. Built (`ChatHold.swift`).
- **Threads**: **Reply in Thread**, or a tap on the replies under a message, opens the thread as a
  screen of its own, with the line above what's new, a bell to follow it or stop, and **Also send to**
  the conversation. **Threads** is at the top of the list, the ones followed with the newest reply
  first. Built (`ChatThreadScreen.swift`).
- **Reactions**: under each message, tapped to add yours or take it back. Built (`ChatHold.swift`).
- **GIFs**: **+** offers **GIF**, a sheet to search GIPHY straight from the phone with the iPhone's
  own key, and a GIF in a message is asked of GIPHY by its id and shown moving in place, or as a link
  to it with GIFs off. Built (`ChatGifViews.swift`, `Giphy.swift`).

## Notifications

- **On the iPhone, New message**, and nothing more, for a direct message or a mention. Each
  conversation can be set to everything, mentions only, or nothing, under **Notify Me** in its
  details (`PUT /conversations/{id}/notify`, and `notify` on each conversation). Direct messages start
  at everything, and channels at mentions only. What somebody writes themself never tells their own
  phone, and guests, who use the browser, have no phone to tell. An edit tells only whoever it newly
  mentions, unless they chose nothing there, so a fixed typo tells nobody again. A guest's request to write
  tells once, and not again for a request turned down. Built (`ChatService.Notify.cs`,
  `ChatPush.cs`, `PhoneNotifications.swift`).
- **Through the relay Mail uses.** `api/mail-push.js` learns a second message to show, chosen by
  `kind: "chat"`. Still nothing from the request ends up in what the phone shows, so the relay, Vercel
  and Apple learn that some phone had a message at some time, and nothing else
  ([`mail-push.md`](mail-push.md)).
- **One push address for both.** The phone's push address is the one Mail registers, registered for
  chat too (`PUT /api/chat/device`, kept in `chat_devices`, gone with the sign-in), so each can be
  turned off on its own: a switch for each under **Notifications** in Settings. The host tells each person's phones at
  most once every 30 seconds for chat, as for mail.
- **Replies in threads** tell whoever follows the thread, and whoever they mention, unless they chose
  nothing for the conversation. Whoever wrote the reply isn't told, as with any message. A reply sent
  to the conversation too tells as a message there does, as well. Reactions tell nobody. Built.
- **Tapping one opens Chat.** Opening the conversation itself would mean telling the relay which, so
  that waits for the notification extension Mail is waiting for too ([Still open](#still-open)).
- **Not shown while Chat is on screen**, where the message is already showing.
- **In the browser**, Chat in the sidebar says how many new direct messages and mentions there are,
  and threads with something new once those are built.
  The count in the tab's title, and notifications from the browser, are for later.

## What changes elsewhere

- **[multi-user.md](multi-user.md)**: members with Chat see each other's names (Roles), `.chat/` in the
  storage layout, and the guest tables in the control database.
- **The middleware**: the guest cookie, read only for `/api/chat`. `/api/chat/join`,
  `/api/chat/back` and `/api/chat/space` added to what needs no session, and `/c` given `noindex` as `/s` is,
  with those three.
- **Backups**: `.chat/`, with `chat.db` staged as the control database is, and `.chat/uploads` left out.
  Rebuilding a host from its backup puts `.chat/` back beside `users/`.
- **Moving and measuring the host**: the Mac app's move and `StorageAllotment` take in `.chat/`.
- **People**: a Chat switch for each person, on unless it's turned off.
- **Settings**: Guests, with the switch for the host, every guest, every invitation, and the
  channels.
- **Deleting an account**: taken out of their conversations, their invitations turned off, and their
  messages kept under their name.
- **The relay**: the second message, and `kind`.
- **The web app's security policy**: pictures from the GIF hosts named above, and requests to
  `api.giphy.com` for searching and for the GIFs shown, allowed beside the host's own in a copy of
  Uncloud built with GIPHY's keys, whether GIFs are on or not, since a page keeps the policy it was
  loaded with. Nothing else from outside. Playing a GIF as video would need those same hosts for media
  too.
- **CI**: the secrets `GIPHY_WEB_KEY` and `GIPHY_IOS_KEY`, built into the Mac app's host.
- **Settings**: under Chat, GIFs on or off, and their rating, with what GIPHY sees.

## Still open

1. **GIPHY's production keys**: applied for at developers.giphy.com, by Uncloud, for whatever GIPHY
   charges. Until then a beta key, which allows 100 searches an hour for every host using it
   together, is enough to build and try GIFs with, but not to ship them.
2. **GIPHY's own mark.** The pickers say **Powered by GIPHY** in words. GIPHY asks for its own
   attribution marks, which come from its developer site, before a production key is given.
3. **The App Store's privacy answers.** The iPhone app says it collects nothing. Searching GIPHY
   from the app sends what's searched to GIPHY, which may count as what Apple calls a third party
   collecting search history. To settle before the iPhone app's GIFs ship.
4. **Somebody posting what they shouldn't**: who can delete another person's message. Perhaps
   whoever made the channel and administrators, but then administrators can do something to a
   private channel they can't read.
5. **Search**, with SQLite's full-text search as Mail has it, guests searching only their own
   channels.
6. **Who it's from in notifications**, filled in on the phone by a notification extension that asks
   the host, so the relay and Apple still see nothing. Mail is waiting for the same thing.
7. **Letting each guest in by hand** from a channel's invitation, as a [space](#spaces) can from its address.
8. **Typing, and who's here.**
9. **Link previews**, fetched by the host as Mail's pictures are, if at all.
10. **Taking a channel away**: a channel's messages and attachments as files.

## Phases

1. **The engine and API, for accounts**: conversations, people, messages, attachments, places and
   `/changes`; the Chat switch under **People**; `.chat/` in the backup. Tested in `Homebase.Tests`,
   including that a private channel or direct message is *not found* for anybody not in it, that
   deleting an account leaves its messages and nothing else behind, and that a restore brings
   everything back.
2. **The web app, for accounts**: Chat in the sidebar, channels, direct messages, what's new,
   attachments and mentions. Built (`Chat.tsx`, `ChatConversation.tsx`, `chatApi.ts`, `chatText.tsx`,
   `chatAttention.ts`).
3. **Guests**: invitations, `/c`, guests signed in, links to come back by, **Guests** in **Settings**,
   and the limits. Tested to show that a guest's cookie reaches nothing outside `/api/chat` and nothing
   but its own channels, and stops working the moment the guest is removed or guests are turned off.
   Built (`ChatGuests.cs`, `ChatService.Guests.cs`, `ChatGuestEndpoints.cs`, `ChatGuestPage.tsx`,
   `ChatInvite.tsx`, `HostChatGuests.tsx`).
4. **The iPhone app**: the Chat tab, and notifications through the relay. Built.
5. **Threads, reactions and GIFs**, each built in the engine and the API first, then in the web app,
   then in the iPhone app. Tested in `Homebase.Tests`, including that a reply, a reaction or a thread
   is *not found* for anybody not in its conversation, that a guest reaches nothing of a thread
   outside their channels, that a GIF can only name a picture at one of GIPHY's hosts above, that a
   reply left in its thread does not mark the conversation read, move what it last said, bring closed
   direct messages back or count as a mention there, and that following, reading and notifications
   work as above. Built: the engine and the API (`ChatService.Threads.cs`, `ChatGifs.cs`,
   `ChatEmoji.cs`, and `ChatThreadTests`), the web app, and the iPhone app.
6. **Later**: what's [still open](#still-open).
