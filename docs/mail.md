# Uncloud's mail

Everybody in the household connects the mail accounts they already have, such as Gmail, Proton,
iCloud and Zoho, and reads them in one place, in the browser and in the iPhone app, and sends as any
of them. Uncloud keeps a copy of all of it on the host, searchable, in the nightly backup, and still
there if an account goes away.

It is not a mail server. Uncloud doesn't receive mail for a domain of its own, so it needs no port
25, no relay on the internet and no domain. Its connections to Gmail and the others all go outward,
and work through the tunnel the host already has. [Why not a mail server](#why-not-a-mail-server)
says why.

This document is the design. The engine (phase 2 below) is built: connecting an account, its first
copy, keeping it current, following deletions into Uncloud's Trash, reading it all back as mailboxes,
conversations, search and changes, showing a message safely, what people do to their mail written
back to the provider, and sending, in `src/Homebase.Core/Mail`, with [`/api/mail`](#the-api) to try
them from. No screens use it yet. The spike in
[`tools/mail-spike`](../tools/mail-spike) has been run against Gmail, Zoho and Proton (through Bridge on a
Mac), and Bridge has been run on a host the way Uncloud would run it. [Still open](#still-open) lists
what other checks have to settle.

- [Decisions](#decisions)
- [The shape of it](#the-shape-of-it)
- [What the spike found](#what-the-spike-found)
- [Connecting accounts](#connecting-accounts), and [Proton](#proton)
- [Keeping a copy](#keeping-a-copy), [deleted mail](#deleted-mail),
  [removing mail from the provider](#removing-mail-from-the-provider), [where it's kept](#where-its-kept),
  [conversations](#conversations) and [All Mail](#all-mail)
- [Reading a message safely](#reading-a-message-safely), [writing and sending](#writing-and-sending),
  [sending as an alias](#sending-as-an-alias) and [search](#search)
- [Everybody's own](#everybodys-own)
- [The API](#the-api), [the web app](#the-web-app), [the iPhone app](#the-iphone-app) and
  [notifications](#notifications)
- [Licences](#licences), [Still open](#still-open) and [Phases](#phases)

## Decisions

| | Decided |
| --- | --- |
| What it is | A client for accounts people already have, which keeps a copy at home. Not a mail server. |
| Whose accounts | Each person's own. Every Uncloud account connects its own mail accounts, and nobody else can see them or their mail. |
| Screens | Uncloud's own, in the web app and the iPhone app. No bundled webmail ([why](#why-not-a-bundled-webmail)). |
| Where the work is done | On the host: copying mail, keeping it current, threading, search, cleaning HTML, building and sending messages. Both apps draw screens from one API, so mail is written once and drawn twice. |
| Libraries | MailKit and MimeKit for mail, HtmlSanitizer for HTML, SQLite's full-text search. All MIT or public domain. |
| Signing in | An app password to start with, for every provider that has them. Sign-in through Google and Microsoft later ([Still open](#still-open)). |
| Proton | Proton Mail Bridge, Proton's own app, one for the household: installed and signed in to on the host by whoever looks after it, and trusted from **Settings**. Uncloud running Bridge itself is for later ([Proton](#proton)). |
| Sending | Through each account's own server, as that account, never as anybody else. |
| Pictures in mail | Not loaded until somebody asks, and then fetched by the host, not the phone or browser. |
| Deleted mail | Follows the provider. What's deleted there, or moved to its Trash, goes into Uncloud's own Trash for 30 days and is then gone, as files are. Mail Uncloud took off the provider itself is the exception: it's kept. Decided December 2026. |
| Removing mail from the provider | Off until somebody turns it on, for each account: never, right away, after 7 or 30 days, or after as many hours, days, weeks, months or years as they say. Only once the message is copied and a backup that started afterwards has read every file; not offered while backups are off. How many messages it takes off is said first, and nothing is saved without a yes. Every folder but Drafts. What leaves stays in Uncloud, and what's done to it is done there alone ([Removing mail from the provider](#removing-mail-from-the-provider)). Decided December 2026. |
| All Mail | Uncloud's own, the same for every provider, as Gmail's is: everything in the copy but Uncloud's Trash and Junk, for each account and for all of them together, whether or not the provider has a folder of all mail ([All Mail](#all-mail)). Decided December 2026. |
| Off by default | An administrator turns mail on for each person under **People**, as with Passwords. |

### Why not a mail server

Receiving mail for a domain needs port 25 open to the internet at an address the domain's MX record
names. Funnel opens only 443, 8443 and 10000, and opening 25 at the router is what Uncloud is
designed not to ask. Sending from a home connection doesn't arrive: providers block port 25 going
out, home addresses are on blocklists, and nobody can set reverse DNS for them. Doing it properly
needs a relay on the internet, and somebody running it, which is a service, not a feature. And it
isn't what people asked for, which is their existing addresses, in one place.

### Why not a bundled webmail

Roundcube, SnappyMail, Cypht and Bulwark are the candidates. Each is GPL or AGPL, which Uncloud,
being proprietary, can run beside itself unmodified but can't take code from. Each is a client for a
mail server, so using one would mean running a mail server for it to read and keeping that in step
with every provider, which is more to build, not less. Each would bring its own runtime (PHP or
Node), its own sign-in and its own idea of the household, and would need Funnel's last port. And
none would be in the iPhone app. The hard part, copying several providers' mail and keeping it
current, is Uncloud's to build either way; the screens on top are the smaller part.

## The shape of it

```text
Gmail, iCloud, Zoho …  ──IMAP, SMTP──┐
                                     ├──▶  the mail engine (Homebase.Core)  ──▶  each person's copy and index
Proton ── Proton Mail Bridge ────────┘          on the host                              │
          (Proton's app, on the host)                                                    ▼
                                                                         /api/mail, through the tunnel
                                                                            ├──▶ the web app (React)
                                                                            └──▶ the iPhone app (SwiftUI)
```

- **The engine** is part of the server, beside the importers. For every connected account it keeps
  a connection open, copies new mail as it arrives, writes back what people do (read, archive,
  delete), and sends.
- **Each person's copy** is the messages exactly as they came, as files, with an index beside them
  for lists, conversations and search.
- **The apps** ask the host for lists, conversations and messages, and tell it what to do. Neither
  talks to Gmail or Proton itself, and neither needs any mail code.

## What the spike found

From a household's real accounts, December 2026: a Gmail account with 93,900 messages, a Zoho
account on its own domain with 124, and a Proton account with 3,203, through Bridge on a Mac.

| | Gmail | Zoho, own domain | Proton, through Bridge |
| --- | --- | --- | --- |
| Signing in | An app password works for reading and sending. Signing in took between 1 and 9 seconds, so connections are kept open, not made per request. | The account's password works for both. Signing in took a fifth of a second. | Bridge's own password for the account works for both, in a hundredth of a second (it's on the same Mac). A wrong password is answered *no such user*, which Uncloud has to put into words. |
| Certificates | Sound, but macOS can't say whether they've been revoked: they name a CRL and no OCSP responder, and .NET on macOS calls that unknown. Uncloud has to accept a chain whose only fault is that, as browsers do, or Gmail is refused. | Check out in full. So do iCloud's. | Bridge's own, made for `127.0.0.1` and good for twenty years. Pinned by its SHA-256 after checking it was Bridge listening. |
| New mail | IDLE pushed every arrival, in the inbox, All Mail and Spam, without having to be asked. Mail from another provider arrived 20 to 66 seconds after it was sent; mail to itself in under a second. Three 10-minute watches lost no connections. | IDLE pushed every arrival. Mail from another provider arrived 18 and 45 seconds after it was sent; mail to itself in 5. A 10-minute watch lost no connection. | IDLE pushed the arrival, 40 seconds after it was sent from another provider; mail to itself took 16. Proton tells Bridge, and Bridge tells the engine. A 10-minute watch lost no connection. A second test message went unreported at the time though Bridge had it: most likely it came in the same batch as a removal, which a count can't see. The spike now follows UIDs, as Uncloud will. |
| Keeping current | CONDSTORE (only what changed is fetched again), UIDPLUS, MOVE, SPECIAL-USE, COMPRESS, and Gmail's own message, conversation and label IDs. No QRESYNC, so learning what was deleted means comparing lists of IDs now and then. | CONDSTORE, UIDPLUS, MOVE. No QRESYNC either. HIGHESTMODSEQ is around 10¹⁸, so it's kept as a full 64-bit number. | IDLE, UIDPLUS, MOVE. No CONDSTORE and no QRESYNC, so flags are read again for every message now and then. That's cheap on loopback. |
| Folders | 78, most of them labels. Labels are folders in IMAP, so one message appears in several. All Mail holds every message once, except Spam and Trash, which are folders of their own. | 15, each with messages of its own; no All Mail. Sent, Drafts, Junk and Trash are marked in the folder list though SPECIAL-USE isn't advertised. Zoho's tags don't come through IMAP. | 10, marked as Zoho's are. Like Gmail's: All Mail holds every message, and the others (Inbox, Archive, labels) hold the same messages again, with no Gmail IDs to say so. Its All Mail includes Sent, Drafts and Trash: 3,191 in Archive, 3 in the inbox, 6 in Sent, 2 in Drafts and 1 in Trash make its 3,203. |
| Size | About 86 KB a message (200 of the newest), so roughly 7.9 GB in all. | Small: 124 messages. The newest five averaged 1 MB, attachments mostly. | 3,203 messages. Bridge keeps its own decrypted copy too, and was still making it during the first check: All Mail went from 960 to 3,203 between runs, so a new Bridge account isn't complete at once. |
| A first copy | Gmail allows 2,500 MB a day over IMAP, for each account, so about 3 to 4 days. Fetching one message per request managed 2.4 a second, so the allowance, not the speed, is what limits it. | Minutes. | Bridge's own first copy from Proton took about 25 minutes for 3,203 messages on a Mac mini, about 2 a second. Uncloud's copy from Bridge, on the same machine, is quick after that. |
| Reading | MimeKit read 200 of 200 real messages. The newest was HTML asking for 3 pictures from the internet. | The newest was HTML with no plain text beside it, asking for a picture from the internet. Search has to take its text from the HTML. | HTML with no plain text again. |
| Sending | Accepted through `smtp.gmail.com:465` in about a second, up to 34 MB a message. Gmail filed its own copy in Sent, so Uncloud mustn't add another. | Accepted through `smtppro.zoho.com:465` in under a second, up to 51 MB. No 8BITMIME or SMTPUTF8, so a message has to go out in 7-bit (MailKit's `SmtpClient` prepares each message to an encoding limit before sending; a test with accented text and an attachment is to confirm it picks 7-bit here), and an address with letters outside ASCII before the @ can't be sent through Zoho. Zoho filed its own copy in Sent too. | Accepted in 4 seconds: Bridge encrypts the message and hands it to Proton before it answers. 8BITMIME, CHUNKING and PIPELINING, but no SMTPUTF8, and no size given. Bridge filed its own copy in Sent too. |

**Bridge on a host**, run by `bridge-host-check.sh` on a Mac mini set up with Uncloud in its own
account, December 2026:

- **Started by launchd as `_uncloud`, with nobody signed in, it works.** It was listening on 1143 and
  1025 within 4 seconds, and IMAP with the account's Bridge password opened the inbox while Bridge
  was still making its first copy.
- **Its vault is unencrypted.** It found no keychain item, couldn't make one (`Keychain Error. (-61)`,
  no keychain it may write to), said *the vault will not be encrypted*, and carried on, as its source
  says. Only `_uncloud` and root can read it.
- **Signing in from a Terminal is the wrong way.** Bridge's command line, started with `sudo` from
  somebody's desktop session, made macOS ask that person to *Reset to Defaults* a keychain that can't
  be found. Cancelling is right; resetting could have touched their own. Run from launchd there's no
  session and no question. Uncloud has to sign people in through the Bridge launchd started.
- **The sign-in carried over** from the command line to the Bridge launchd started, through the same
  vault.
- **Each Bridge numbers its own messages**: this one's UIDVALIDITY differed from the Mac's. A Bridge
  set up again is a new mailbox to the engine.
- **It reports errors to Proton** (*Captured message … reportID*): the vault-key error, which it will
  meet every time it starts. **It updates itself** (`autoUpdate="true"`). And it listens on a third loopback port of its
  own besides IMAP and SMTP.

## Connecting accounts

| Provider | Servers | Signing in | Notes |
| --- | --- | --- | --- |
| Gmail | `imap.gmail.com:993`, `smtp.gmail.com:465` | App password (needs 2-Step Verification) | Google can lock IMAP for a while if the daily allowance is exceeded. |
| iCloud | `imap.mail.me.com:993`, `smtp.mail.me.com:587` | App-specific password | |
| Zoho, `@zoho.com` | `imap.zoho.com:993`, `smtp.zoho.com:465` | Password, or application-specific with two-factor | IMAP has to be turned on in Zoho Mail's settings. The free plan reportedly has none. |
| Zoho, own domain | `imappro.zoho.com:993`, `smtppro.zoho.com:465` | The same | Other regions are on other domains (`zoho.eu`, `zoho.in`…). |
| Yahoo, Fastmail | Their own | App password | |
| Outlook.com | `outlook.office365.com:993`, `smtp-mail.outlook.com:587` | Sign-in through Microsoft only | Later: passwords, app passwords included, are refused. |
| Proton | Bridge on the host, on the ports an administrator trusted | Bridge's own password for the account | Paid plans only. [Below](#proton). |
| Anything else | Typed in | Password | |

Connecting asks for the address and the password, guesses the servers from the address (and from the
domain's MX records, which say Zoho or Google for an address on somebody's own domain), signs in to
both servers before keeping anything, and says in words what went wrong if it can't: an app password
wanted, IMAP turned off, a free plan without IMAP.

The password is kept sealed with `host.key`, as Dropbox's refresh tokens are, with the person's id
and the account's id as additional data, so it can't be read as anybody else's.

What's built: Uncloud knows Gmail's, iCloud's, Yahoo's, Fastmail's and Zoho's servers, and Proton's,
which are Bridge's, and guesses them from the address's domain; anything else is typed in (MX records
aren't read yet). It signs in to IMAP,
lists the folders and opens the inbox, then signs in to SMTP, and keeps the account only if all of that
worked. A refusal is put into words: an app password wanted, IMAP turned off, a plan without IMAP, a
wrong password (with the server's own words when they say more), a server that can't be found or
reached, or a certificate that can't be trusted. Nothing on this computer is used as a mail server
except Proton Mail Bridge, on its own ports, once an administrator has trusted its certificate in
Settings ([Proton](#proton)), or a server whose certificate's SHA-256 the host's configuration pins in
`Homebase:Mail:Certificates`. The password isn't sent to a server whose certificate was refused.

## Proton

Proton's servers speak only Proton's own API. Proton Mail Bridge, Proton's open-source program, turns
that into IMAP and SMTP on `127.0.0.1`, with a certificate it makes itself. It needs a paid Proton
plan.

**What's built: Bridge installed by whoever looks after the host.** Uncloud doesn't run Bridge
itself yet. Whoever looks after the host installs Proton's own app there, signs in to each person's
Proton account in it, and trusts it from Settings. Uncloud then reaches it like any other mail server.

- **Setting it up** is under **Proton Mail** in **Settings**, for an administrator. It lists what to
  do on the Mac: install and open Bridge, sign in to each person's account in it, and turn on
  automatic login. Then **Look for Bridge** connects to Bridge's ports, 1143 and 1025 unless its
  settings changed them, and reads the certificate it offers. Nothing is signed in to, and no
  password is sent. TLS from the start is tried first, then STARTTLS, which is Bridge's default: a
  server that greets in plain text turns the first down at once, where trying them the other way
  round would wait out one that says nothing until TLS starts.
- **Trusting it** keeps the ports, how each starts TLS, and the certificate's SHA-256 in the host's
  own settings (`mail_bridge` in `host_settings`). Bridge is looked for again as it's trusted, and
  only the certificate the administrator was shown is taken. From then on that certificate is
  accepted on this computer, on Bridge's ports only. Every other port here is still refused, before
  anything is said to it.
- **Connecting** with **Proton Mail** chosen, or with an address at `proton.me`, `protonmail.com`,
  `protonmail.ch` or `pm.me`, uses Bridge wherever it is now. The form asks for the **Bridge
  password**, which Bridge shows for each account, not the Proton password. Until Bridge is trusted,
  the form says it isn't set up, and gives an administrator a way to Settings.
- **Afterwards**, Settings says whether Bridge is still answering as it was trusted. It can be not
  answering (Bridge quit, or the Mac restarted with nobody logged in), or answering with another
  certificate (Bridge reinstalled or reset), which can then be trusted in its place. Changing the
  ports there moves every Proton account to them and starts their copies again. **Stop using
  Bridge** stops trusting it: Proton accounts stop copying and sending and say why. What's copied
  stays, and they carry on once Bridge is trusted again.
- **What goes wrong is said as Bridge, not as `127.0.0.1`:** Bridge not answering, a password Bridge
  didn't make (Bridge answers *no such user*), or a new certificate.
- **The catch:** Bridge's app only runs while somebody is logged in to the Mac. After a restart,
  Proton mail waits until somebody is. Automatic login avoids the wait, but macOS doesn't allow it
  with FileVault on. Running Bridge as the host would remove the catch.

**Later: Bridge run by the host**, as the spike tried ([above](#what-the-spike-found)):

- **One Bridge for the household**, run by the host like Vaultwarden: the same account (`_uncloud`),
  started with the host, started again if it stops, `--noninteractive`, with its own folder beside
  `vault/`. It only listens on loopback, and only the engine talks to it.
- **Each person's Proton account is signed in to it separately.** Bridge holds several, each with
  its own Bridge password, which Uncloud keeps sealed for that person alone. Who may use which is
  Uncloud's to enforce, as it is for everyone's files.
- **Signing in** needs the person's Proton password and second factor, once. Bridge's own app does
  this over a gRPC interface that Bridge offers its front end: on a Mac, Bridge's engine runs as
  `bridge --grpc` under the app; Uncloud would do the same, with the Bridge launchd started, from a
  page in the person's own browser, and never keep the Proton password. Signing in through Bridge's
  command line works but isn't for this: started from somebody's desktop it brings up a keychain
  question meant for them ([above](#what-the-spike-found)). Signing in over gRPC is to be proved.
- **Its certificate** would be trusted as the installed app's is, by its SHA-256, and only on
  loopback.
- **Its vault.** Bridge keeps its sign-ins, and the key to its own copy of the mail, in a vault
  encrypted with a key from the macOS Keychain. `_uncloud` has no Keychain, so Bridge keeps the vault
  unencrypted rather than not starting, as the host run showed. That leaves it protected as
  everybody's files are, by belonging to `_uncloud`. A keychain of `_uncloud`'s own, unlocked by
  Uncloud with a password sealed by `host.key`, would encrypt it, if that's thought worth the
  machinery.
- **Updates and error reports.** Bridge updates itself and reports errors to Proton unless told not
  to. Whether Uncloud lets it, or carries Bridge and updates it as it does Vaultwarden, is
  [still open](#still-open).
- **Bridge keeps a copy of its own**, decrypted, so a Proton mailbox takes room on the host twice.

## Keeping a copy

**What's copied.** For Gmail, All Mail and Spam, each message once, with its labels read from
Gmail's own label data, not by copying 78 folders of duplicates. For Proton, All Mail likewise,
with the other folders' membership matched by Message-ID, since Bridge has no IDs that span folders. Trash is followed but not copied
([Deleted mail](#deleted-mail)). Folders are read in the order the server lists them, except that Junk comes after the rest and
Trash last: a message that comes to Junk part way through a look is then known to be junk before it's downloaded from All Mail. For everybody else, every folder, each holding its own messages, with
Sent, Drafts, Junk, Trash and Archive known from the marks in the folder list (SPECIAL-USE, which
Zoho gives without advertising it), or else from their names.

**In what order.** First every message's details (who, when, subject, flags, size), which are small,
so lists and searching by sender work within minutes. Then the messages themselves, newest first, so
this week's mail is readable at once and the past fills in behind it. Several messages to a request,
not one: the spike's one at a time was limited by waiting for each reply.

**Within Gmail's allowance.** The engine counts what it downloads from each Gmail account and keeps
to about 1.5 GB a day, so the person's phone and other mail apps, which share the same 2,500 MB, are
never cut off. 256 MB of that is kept back for new mail: copying the past stops short of it, so a first
copy can't spend the whole day and leave mail that arrives that evening waiting until the next. A message
somebody opens before it's copied is downloaded then, ahead of everything else, and may go 256 MB past the
1.5 GB, still well short of Gmail's limit. If Gmail says the allowance is used up anyway, the engine stops
for that account until the next day and says so.
A big mailbox can start from a Google Takeout download instead, matched to the copy by Message-ID, as a
later choice.

What's built of this: the engine runs inside the server, one copy per connected account of everybody
whose Uncloud account is turned on and who has mail turned on, each with one connection that does its work in turn. A folder's
first read asks for every UID and then their details, newest first, 500 to a request, and picks up
where it left off; after that, `UID FETCH n:*` asks only for what's above the last UID it knows,
remembering that `n:*` always answers with the newest message. Bodies come 25 to a request (or 16 MB,
whichever is less), newest first across every folder, so this week's mail is readable before the past.
Every 2 minutes, or when told to look, a pass goes back to reading details before downloading more.
A Gmail account counts what it downloads each day and stops at 1.5 GB until the next day (UTC). Mail
that arrived more than a day ago stops 256 MB short of that, which is kept for new mail, so while older
mail waits for tomorrow, new mail is still downloaded as it comes. If Gmail answers that the allowance
is used up, it stops for 24 hours. Either way, new mail's details are still read, and the account says
why and until when. Opening a conversation asks its account's copy for any of its messages not yet
downloaded: they go before everything else, a batch at a time, the earliest opened first (within a
batch, newest first, as the rest), and past the 1.5 GB by up to 256 MB more that day, but not once Gmail
has refused, nor past the room on the drive. One that no longer fits on its own goes back with the rest,
so it doesn't stand in front of mail that does, and whoever has it open is told why. Each message still
to download says what's happening to it (`waiting`): on its way, or why not just now, so the person can
read it at the provider meanwhile. When that changes without the message changing (Gmail refuses, one is
too big for what's left or for the drive, the account can't be reached), its conversation is marked
changed all the same, so an app showing it reads it again. Copying also stops short of filling the drive,
at the room the host's allotment leaves, as uploads and imports do, and carries on by itself when
there's room again. An account stopped for either reason is `paused`, not `current`. However a server stalls, a
look through an account ends within 30 minutes and is tried again, and reaching a server, with its
greeting and TLS handshake, has a minute. A message whose
size the server doesn't give is taken as the most a request holds, so it can't slip past the allowance. Gmail is recognised by its extensions, not
by its address. Messages are matched across folders by Gmail's own id, or elsewhere by Message-ID,
so a message in two folders is copied once. Disconnecting stops the copy and keeps it unless asked
to delete it (`DELETE /api/mail/accounts/{id}?keep=false`); turning a person off stops their copies,
and turning them on starts them again.

**Staying current.** A connection waits on each followed folder with IDLE (for Gmail, All Mail and
Spam: two of the fifteen Gmail allows at once), and asks outright every couple of minutes too, so a
push that comes late or not at all is caught anyway. Flags that changed come from CONDSTORE. What
was deleted comes from comparing UIDs now and then, since Gmail has no QRESYNC. Every message is
tracked by its UID within its folder, never by counting: a count that went up by one and down by one
looks like no change. If a folder's UIDVALIDITY changes, it is read again from scratch.

What's built of this: a connection of its own waits with IDLE (MailKit's idle session, which starts
IDLE again every 9 minutes) on each folder new mail arrives in, which is Gmail's All Mail and Spam,
and elsewhere the inbox and Junk; every other folder changes by what people do, and is caught by
asking. A watcher reads nothing: it tells the account's one working connection to look, so
everything an account writes is written in one place, in order. When a watcher connects it says to
look at once, for whatever came while it wasn't watching. Each look asks `UID FETCH n:*` for new UIDs,
asks CONDSTORE for flags (and Gmail's labels) changed since the last HIGHESTMODSEQ, or without
CONDSTORE (or in a folder without mod-sequences) reads every message's flags every 30 minutes, on a
clock of its own, and compares the folder's UIDs
with the copy's whenever the server holds a different number of messages than the copy knows of, and
every 30 minutes anyway. That's how an expunge and an arrival told together are both seen: the
arrival brings the count to one more than the server has. A folder with a new UIDVALIDITY is read
again from the start, its messages matched again by Gmail's id or Message-ID, so nothing is
downloaded twice and only what isn't found again counts as deleted; a message with no Message-ID on a
server other than Gmail is the exception, and is downloaded again.

**What people do in Uncloud** (read, flag, archive, delete, move, mark as spam) is done in the copy at
once, so the apps show it done, and at the provider at the copy's next look. While the provider can't
be reached it waits in a queue, in order; if the provider refuses, the copy goes back to how the
provider has it.

What's built of this: `POST /api/mail/messages/actions` takes an action, messages and whole
conversations (of a conversation, what's in Uncloud's Trash for `restore` and `forget`, and what isn't
for everything else), and a folder or label. Every message is checked first; then it's done in the copy
at once, all of it together (deleting forever goes a message at a time, file before row, since a file
can't be put back), so `/changes` tells both apps, and kept in the index with where each message was,
for the account's copy to do at the provider at the start of its next look, which it's asked to make
now. Each is done where the message is by then: on Gmail, found by Gmail's own id, in All Mail, Spam or
Trash; elsewhere, where the action before it left it (the UIDs the server gives for a move, or else found
there by Message-ID), or where the copy has read it to be since. That place is kept with whatever is still
waiting, so a look that stops between two actions, or one the provider refuses, doesn't lose the message.
Until then, what the copy reads from the provider doesn't undo it: a message with something waiting keeps
its flags, labels and deletion as they were left.

| Action | Gmail | Everybody else |
| --- | --- | --- |
| `read`, `unread`, `flag`, `unflag` | `\Seen` or `\Flagged`, wherever the message is, Trash included | The same, in every folder it's in |
| `archive` | `\Inbox` label taken off | Moved from the inbox to the Archive folder; refused in words where there's none |
| `delete` | Moved to Trash, out of All Mail | Moved to Trash from every folder but a folder of all mail |
| `restore` | Found in Trash by Gmail's id, moved to the inbox | Moved from Trash to the inbox |
| `forget` | Found in Trash by Gmail's id, and expunged; the copy's file and row go at once | Expunged from Trash; likewise |
| `spam`, `notspam` | Moved to Spam, or from it to the inbox | Moved to Junk, or from it to the inbox |
| `move` | Refused: Gmail's folders are labels | Moved to the folder |
| `label`, `unlabel` | The label put on or taken off | Refused: only Gmail has labels |

Of a conversation, `read`, `unread`, `flag` and `unflag` take only what isn't in Uncloud's Trash, as
everything but `restore` and `forget` does; to mark a message in Trash, name it among `messages`.
`notspam` takes only what's in Junk: a conversation is often half there, a spam filter's guess about
one of its messages, and is refused in words only when none of it is.
Where the provider is searched for a message by its Message-ID (a server that doesn't say where it
moved one, or Trash for `forget`), only an exact match counts: IMAP's search finds any header that
contains it.

A refusal from the provider (or a folder it hasn't got) gives the action up, and the copy goes back to
how the provider has it: the folders the message was in are read through again, and its flags read
again where it is. A connection that fails leaves the action, and everything after it, waiting for the
next look. A copy kept after its account was disconnected can only have its Trash emptied, which is
only in the copy.

**When the host is asleep or down**, the providers keep the mail, and the engine catches up when it's
back.

**Removing mail from the provider** once the copy is safe, to free the room there, is a setting of each
account's: [Removing mail from the provider](#removing-mail-from-the-provider).

## Deleted mail

Uncloud's copy follows the provider. Something deleted there goes into Uncloud's own Trash, where it
can be seen and put back for 30 days, and is then deleted from the host, as files are.

- **What counts as deleted:** a message gone from every folder the engine follows, or moved to the
  provider's Trash. On Gmail that means leaving All Mail, which Trash isn't part of. On Proton, whose
  All Mail includes Trash, it means joining Trash. A message Uncloud took off the provider itself
  ([below](#removing-mail-from-the-provider)) is the exception: nowhere on the server is what it's
  meant to be, and it's kept.
- **Put back at the provider within the 30 days**, it comes back in Uncloud, where it was.
- **Deleted in Uncloud**, it goes to the provider's Trash first, then into Uncloud's. *Delete forever*
  in Uncloud's Trash empties it from the provider's Trash too.
- **The 30 days start when it was deleted**, wherever that was. A provider that empties its own Trash
  sooner, or later, doesn't change them. Spam a provider clears by itself goes without passing
  through Trash.
- **After the 30 days** its `.eml` file and its place in the index are deleted, and the room is free
  again. Nightly backups made while it was there still hold it, for as long as the backup keeps them.
- **Disconnecting an account isn't deleting**: it asks whether to keep the copy
  ([Everybody's own](#everybodys-own)).

What's built: after every look through an account, a message with no place left in a followed folder
other than Trash goes into Uncloud's Trash, from then; one that's back in a folder comes back out,
as it was, without being downloaded again; one last seen in Junk and now nowhere at all (cleared by
the provider) goes at the next look, a couple of minutes later, rather than after 30 days (not at
once, because folders are read one after another, and a message moved out of Junk mid-look is nowhere
until its new folder is read again); and one that has been in Uncloud's Trash for 30 days goes for good, its
`.eml` file and its place in the index both. On providers other than Gmail, Trash is read only to see
which known messages are in it: a message that was only ever in Trash isn't copied, and a message in
Trash is deleted even where a folder of all mail still holds it, as Proton's does. What Trash holds that
isn't known yet is read once more at the next look, so one that came to Trash and All Mail together after
All Mail was read is in Trash before it can be taken for live mail. Gmail's Trash isn't
read, but when spam leaves Gmail's Spam it's asked for there by Gmail's own id: found, somebody
deleted it, and it keeps its 30 days; not found, Gmail cleared it. Deleting in
Uncloud moves it to the provider's Trash and Uncloud's at once, and *Delete forever* expunges it from the
provider's Trash and deletes its file and its place in the index ([What people do in
Uncloud](#keeping-a-copy)). Put back from Gmail's Trash after Gmail has emptied it, it can't be: the
action is refused and the message stays in Uncloud's Trash.

## Removing mail from the provider

Each account can have its mail taken off the provider's server once Uncloud has a safe copy of it, to
free the room there: Gmail's 15 GB, say, or a paid plan's limit. Every account starts with it off.
Decided December 2026.

- **The setting**, on each account: **Remove from Gmail after it's copied** (or Zoho Mail, and so on):
  **Never**, **Right away**, **After 7 days**, **After 30 days**, or **After…** as many hours, days,
  weeks, months or years as somebody says, up to 1,000. Age counts from when the message arrived. It
  can be changed at any time, for an account already connected as for a new one.
- **Only once it's safe.** A message leaves only when both hold: its file is whole in Uncloud, and a
  nightly backup that started after that has read every file. A backup that couldn't read some files
  doesn't count, and nor does one made to storage that backups no longer go to, which may be gone.
  Nothing leaves either until a backup that started after the setting was last changed. While backups
  are off it isn't offered, and the apps say they have to be on first: a message only in Uncloud, and
  in no backup, would have one copy. Already on when backups were turned off, nothing more leaves until
  they're back on, which the apps say, and Never is the only other choice they offer.
- **Asked first.** Before the setting is saved, the apps say how many messages it would take off
  ("This will remove 41,203 messages from Gmail after Uncloud's next backup"), and how many more will
  follow once they're copied. Nothing is saved without a yes. Turned on for an old Gmail, the old mail
  leaves as it's copied, which Gmail's daily allowance spreads over days.
- **Every folder but Drafts:** the inbox, Sent, Archive, other folders, and Gmail's All Mail and Spam.
  Drafts stay, so the provider's own apps keep working on them. Mail in Uncloud's Trash is left alone.
- **How it leaves:** moved to the provider's Trash, then deleted for good from there, as *Delete
  forever* does, so the room is free at once rather than when the provider empties its Trash. Up to
  500 messages a look, oldest first.
- **It stays in Uncloud,** in the mailboxes it was in when it left, marked *Only in Uncloud*, to read,
  search and answer. Being nowhere on the server no longer means it was deleted: it isn't followed
  into Trash, whatever the server says afterwards, a folder numbered afresh (a new UIDVALIDITY)
  included.
- **What's done to it is done in Uncloud alone:** read, unread, star, archive, move, junk and labels
  change the copy, and nothing is asked of the provider. Deleted, it goes into Uncloud's Trash for 30
  days like anything else, and put back, it's back where it was; *Delete forever* deletes it from the
  host. Anything somebody did that was still waiting for the provider when it left is dropped: it was
  done in the copy already, and there's nothing left there to do it to.
- **Turned off,** nothing more leaves. What left stays in Uncloud alone. Putting it back on the
  provider's server (with IMAP APPEND) could come later. A message Uncloud had started on that the
  provider hadn't let go of (it refused the move, say) follows the server again, as it is there, when
  the setting is turned off or made longer: what was done to it in Uncloud meanwhile isn't sent to the
  provider, and its mailboxes are the server's again.
- **Disconnecting** an account with mail only in Uncloud says how many messages that is before the copy
  can be deleted: deleting it deletes them for good. A message is counted, and marked *Only in
  Uncloud*, from when Uncloud starts taking it off, so one the provider hasn't let go of yet is counted
  too, and the warning says so: it errs toward warning rather than missing one.
- **Sending** doesn't change. A reply to a conversation that's only in Uncloud joins it here, though
  Gmail, having nothing left of it, starts one of its own ([Conversations](#conversations)).

What's built: the setting is kept with the account (`remove_unit`, `remove_amount`, and
`remove_since`, when it was last changed). `PATCH /api/mail/accounts/{id}` changes it, and is refused
while backups are off (unless to never); `GET /api/mail/accounts/{id}/removal?unit=&amount=` says how
many messages a setting would take off now (`messages`) and later (`notCopied`), and whether backups
are on. The host's backups keep when the last backup that read every file started (`LastComplete`),
and a fingerprint of where it went. Each look through an account, once its folders are read and its
deleted mail settled, while the setting is on:

1. Every whole message not yet named is named in `removal.jsonl` beside the account's messages, with
   the mailboxes it's in, its labels and its flags, and the file is written to the drive before the
   index records when (`listed_at`).
2. Messages that may go are marked (`removed`): whole, named before the last backup that read every
   file started, arrived long enough ago, on the server, not in Drafts or Uncloud's Trash, and with
   nothing waiting for the provider. The mailboxes each is in are kept with it (`kept`), and it's named
   in the list again with them.
3. Each one's file is checked once more: one missing from the drive is copied again, and nothing is
   taken off meanwhile.
4. They're moved to the provider's Trash (on Gmail, out of All Mail and Spam; elsewhere out of every
   folder but one of all mail) and expunged there, by the UIDs the server gave for the move, or else
   found there by Gmail's id, or by Message-ID when it's the only message there with it. Without a
   Trash, they're expunged where they are. A folder of all mail that still has one at the next look
   (Proton's keeps everything) is emptied of it then.
5. A look that stops partway leaves them marked, and a later one takes off what's still there, but
   only while it would still take them off now: the setting on and long enough, and a backup since
   they were listed in the storage backups go to now. Turned off, or made longer, meanwhile, those
   still in a folder at the provider follow it again.

A message that arrives with the Message-ID of one that left, or of one being taken off (a list sending
it back, say), is copied as a message of its own, not taken for that one, and never taken off in its
place. A folder numbered afresh while a message is being taken off shows it under a new UID, so it's
copied again as another: a second copy, never a lost one. If
a look stops between moving a message to the provider's Trash and deleting it there, or the server
didn't say where it went and it can't be told apart, it waits in the provider's Trash for the provider
to empty (Gmail does after 30 days), and is kept in Uncloud.

**Why the list:** the index isn't in the backup, and can be thrown away. An index rebuilt from the
files would see a message on no server, take it for deleted, and throw it away 30 days later. The list
is beside the messages and in the backup with them, and since a message is named in it before the
backup that lets it go, any backup holding a message that left holds its line too. A message put back
from its file that the list names is kept, with the mailboxes, labels and flags the list gave, until
the account's next look: found in a folder on the server, it follows the server again, and waits for a
backup to leave like anything else; found nowhere, or only in the provider's Trash, Uncloud took it off. A
copy of a disconnected account put back this way still shows the folders and mailboxes its mail was
kept in, though the server isn't there to list them. Flags changed after it left come back as
they were when it left.

## Where it's kept

Each person's mail is in their own folder on the host, beside `.homebase`:

```text
<host root>/users/<id>/
  .homebase/                   the files cache, as now
  .mail/
    <account id>/
      messages/                every message exactly as it came, one .eml file each
      removal.jsonl            what Uncloud may take off the provider's server, and where each was
    pictures/                  the pictures in signatures, kept while a signature or a draft has them
    index.db                   lists, conversations, flags, labels, search and changes; rebuilt from messages/
```

- **The messages are the source of truth**, kept exactly as downloaded, so nothing a parser misread
  is lost, and they can be exported or read by any mail program. The index can be thrown away and
  rebuilt from them, like `.homebase/index.db`.
- **The file browser doesn't show `.mail`**, as it doesn't show `.homebase`: listings leave out
  names that start with a dot, and `PathPolicy` refuses any path through one. A synced folder
  keeps it out too, the same way it keeps `.homebase` out: the index is a live database, and a
  deletion on a computer would delete the copy here.
- **It counts towards the person's storage**, and is in the nightly backup with the rest of their
  folder. `index.db` is left out, as `.homebase/index.db` is, because it can be rebuilt.
- **Nothing that unlocks an account is here**: passwords stay sealed in the control database.
- **A message is named by the copy**, never by a server: `g<Gmail's id in hex>.eml` for Gmail, and
  elsewhere a short hash of the folder's name with its UIDVALIDITY and the UID it was first seen at.
  It's written as `.part` and moved into place once whole, and the backup leaves `.part` files out.
  An index that's thrown away, or left out of the backup a host was put back from, is rebuilt from the
  files first: every kept message is read back, searchable again, Gmail's by the id in its name. A
  connected account's copy then finds where each is on the server, without downloading any twice, and
  flags and labels come back from there; a copy kept after its account was disconnected gets its
  messages and search back, but not the flags and labels only the server knew.
- **An index made by an earlier version is brought up to date in place**, not thrown away, which
  would mean reading every kept message again and losing flags and labels until the server was read.
  The index says which layout it's in (`PRAGMA user_version`, now 5: 5 keeps what a Gmail
  message answers, so a reply joins a conversation Uncloud took off Gmail).

## Conversations

Messages are put into conversations as they're recorded, in the index:

- **On Gmail, Gmail's own**: every message with the same `X-GM-THRID`, as in Gmail itself.
- **Elsewhere, by what each message answers**: its `In-Reply-To` when its details are read, and its
  `References` once it's downloaded, which links a reply to the start of a conversation even when the
  messages between never reached this account. Whichever arrives first, a message and the ones it
  answers or that answer it end up together; where that joins two conversations they become one.
- **What Uncloud took off Gmail** ([Removing mail from the provider](#removing-mail-from-the-provider))
  is by what each message answers too. Gmail has nothing left to put a reply with, so a reply to a
  conversation that's only in Uncloud, sent from Uncloud or arriving later, comes with a conversation
  of Gmail's own; it joins the one it answers here as well, and what answers it in Gmail follows. In
  Gmail it stays apart. Where Gmail still has both messages, its own conversations stand, split as
  Gmail split them. A message put back from its file has lost Gmail's conversation for good when
  Uncloud took it off, and goes by what it answers and what answers it, but only once the next look
  finds it's off Gmail: the list names messages that may still be there, and joining one of those to
  a reply Gmail put apart couldn't be undone.
- **Not by subject.** Two messages called *Plans* with nothing else in common may be about different
  plans.
- **Within one account.** The same conversation copied to two of a person's accounts is two, each
  answered from its own address.
- **A conversation's number is one of its messages'**, the oldest's when two are joined. A
  conversation that's joined into another is gone, which `/changes` says.

An index of layout 1 gets its conversations from `In-Reply-To` alone; `References` join in as messages
are downloaded again, which isn't often, so an old conversation with a missing message between may
stay in two until then. Layouts 2 to 4 kept nothing of what Gmail's messages answer: brought up to 5,
a reply already apart from what Uncloud took off Gmail joins it by its `In-Reply-To`.

## Reading a message safely

A message is somebody else's HTML, written to be shown, and to find out when and where it was.

- **The host cleans it** with HtmlSanitizer: no scripts, forms, frames, objects, event handlers or
  styles from elsewhere. Pictures sent in the message (`cid:`) are served from the copy. Pictures
  from the internet are replaced with an address on the host that loads nothing until the person
  asks, and then the host fetches them, so a tracking pixel learns the host's address at most, never
  the phone's or where it is. Plain-text messages are shown as text.
- **The web app** shows it in a frame from its own endpoint, sent with a `Content-Security-Policy`
  of its own: `sandbox`, no scripts, inline styles allowed (newsletters are laid out with them),
  pictures from the host only, and `frame-ancestors 'self'`. The app's own policy, which forbids
  inline styles and being framed, stays as it is for everything else. Imported pages are cleaned
  into the editor's schema instead (`pages/clean.ts`), which would wreck a newsletter's layout.
- **The iPhone app** shows it in a `WKWebView` with JavaScript off and a content rule list that
  blocks every load except the app's own `uncloud-mail:` scheme and pictures written into the
  message (`data:image`), which the cleaned page keeps. The page comes through that scheme, which
  asks the host for it with the session, and for nothing but that message's page, its parts and its
  pictures; the host's policy comes with it.
- **Links** say where they go before they're followed. **Attachments** are downloaded through the
  host, and open as files do: Quick Look on the iPhone.

What's built: `/messages/{id}/body` is the page to show a message in. HtmlSanitizer (with AngleSharp)
keeps what lays a message out, its own style sheets and inline styles included, and drops scripts,
event handlers, forms and their fields, frames, objects, audio and video, `<base>`, `<meta>`, `ping`
and anything given as a place on the host itself (a relative address, in an attribute or a style),
which would otherwise have the app ask the host for it with the person's session. Links open on their
own, `noopener noreferrer`. A picture sent with the message (`cid:`) points at
`/messages/{id}/attachments/{part}`; one written into it (`data:image/…`) stays. Pictures from the
internet are left out and counted (`pictures` on each message of a conversation); with `?pictures=true`
they point at `/messages/{id}/pictures/{n}`, which the host fetches then, by its number among the
message's own pictures, so nothing a request names is fetched; at most 50 to a message, so a message
that's little but a list of addresses can't keep the host fetching. Pictures by `srcset` or a table's
`background` aren't kept at all. Plain text is shown as text, its web addresses as links.

The page's own policy, in place of the app's: `sandbox` without scripts (and same-origin, so its
pictures come with the person's session, safe only because nothing in it can run), `default-src
'none'`, pictures from the host or written in, inline styles, no forms, framed by the app alone.
Attachments and pictures are served as downloads, with a sandbox of their own too, so one opened on
its own (an HTML attachment, an SVG) is never a page on Uncloud's address, as elsewhere in Uncloud;
an `img` shows a picture all the same.

The host fetches a picture only from the internet: every address a name leads to is checked as it's
connected to, redirects included, so neither a name pointed at the home network nor a redirect there
reaches it. This computer, private ranges, the tailnet's (100.64.0.0/10 and unique local IPv6),
link-local (cloud metadata), multicast and the ranges kept for documentation and testing are refused;
an IPv4 address inside NAT64's or 6to4's IPv6 prefix is judged as itself, so an IPv6-only host still
reaches sites that have only IPv4.
No proxy, no cookies, no referrer, a browser's generic name, up to 3 redirects, 20 seconds, 10 MB, and
only what says it's a picture.

## Writing and sending

- **The apps send the host what was written**: which account, to whom, the subject, the text, which
  message it answers, and attachments uploaded first. The host builds the message with MimeKit: text
  and HTML, attachments, `In-Reply-To` and `References`, a Message-ID in the account's own domain.
- **It goes out through the account's own server**, so it passes the same checks as mail sent from
  the provider's own app. An account sends only as its own address, or an alias the provider has
  verified.
- **A copy in Sent** only where the provider doesn't keep one itself. Gmail, Zoho and Proton all do; the engine finds
  out for each account the first time it sends, by looking in Sent for what it sent.
- **Replies come from the account the message came to**, unless the person picks another.
- **Writing** uses ProseMirror in the web app, which it already uses for pages, with a small schema:
  paragraphs, bold, italics, links, lists, quotes. The iPhone app writes plain text, quotes marked
  with `>` as the web marks them in text, so a draft goes back and forth between the two. A draft
  from the web keeps its formatting on the phone until its words are changed there.
- **Drafts** are kept on the host. Keeping them in the provider's Drafts too comes later.

What's built of drafts: each is a file of its own beside the copy, `.mail/drafts/<id>.json`, written
beside itself and moved into place, so it's never half written. They aren't in the index, which is
rebuilt from messages and left out of backups, so a draft outlives both. A draft keeps who it's from
and to, the subject, what it says as HTML and as text, its attachments (the uploads it names, which
are kept as long as it is, when uploads nobody kept go after a day), and what it answers or passes
on, by its number in the copy, by its Message-ID, and by the file it's kept in when it has no
Message-ID. Opened again after the index has numbered everything afresh, it's found again by those,
or said to be lost. A send that names the draft follows that message, rather than a number the index
has since given to another. At most 500 drafts, of 4 MB
each. `POST /send` with `draft` deletes it once the message is sent. While it's being sent,
`GET /drafts` and `GET /drafts/{id}` say `sending`; one that couldn't go says why in `notSent` for an
hour. Neither is kept in its file.

What's built: attachments are uploaded first (`POST /api/mail/uploads?name=`, the file as the
body), kept beside the copy until they're sent or a day has gone by, and named by the id that gives
back. `POST /api/mail/send` takes the account, `to`, `cc` and `bcc`, the subject, the text and HTML, the
message it answers (`inReplyTo`) or passes on (`forward`), and the uploads. The host builds it with
MimeKit, as described above. The From is the account's own address, with the person's name from
Uncloud. A reply's References are its message's, then its Message-ID, and with nobody named it goes to
whoever its message asked replies to go to, or else who it's from. A reply's subject is `Re:` and a
forward's `Fwd:` unless one is given, and a forward carries what its message had attached; a message
answers one or passes one on, not both. Bcc goes in the envelope, not the headers, so the copy a
provider files in Sent itself (Gmail's, say) doesn't show who was Bcc'd, though one the copy files does. Up to 100 people, and 25 MB, attachments and all. It's sent through the account's own SMTP
server there and then, with the sign-in check's certificate rules, and a refusal (a recipient the
server won't take, a message too big) is said in words. A message goes from the account's own
address, or from one of its aliases that works, when `from` names it
([Sending as an alias](#sending-as-an-alias)).

Sending a big message takes as long as the host's connection takes to upload it, plus whatever the
server does before it answers (scanning it, or Bridge passing it on to Proton), so nobody waits for it:

- **The apps send in the background.** Send keeps the draft once more, closes the sheet and says
  *Sending…* at the foot of the window (over the Mail tab on the iPhone), then who it went to. The
  draft is out of Drafts while it goes. One that can't go opens again as it was kept, saying why, or,
  if something else is being written by then, waits in Drafts and says so (on the iPhone, over that
  sheet, which covers the tab). In the web app, sends are kept apart from the Mail screen for as long
  as the page is open, so going to Files or Chat and back doesn't lose one: what's on its way stays
  out of Drafts, and how it went is said once Mail is open again. Signing out forgets them.
- **The iPhone waits 20 minutes** for the host's answer to a send, not the half minute anything else
  gets, and put away, asks iOS for the time it gives to hear it.
- **An answer lost all the same** (an iPhone put away longer, a dropped connection, a gateway that gave
  up) says nothing of the send. Either app reads the draft back and waits, still *Sending…*, while the
  host is sending it, reading it every few seconds: gone, it went; still there, it opens again with why
  the host couldn't send it. A draft the host is sending is out of Drafts in either app, even one
  reloaded or opened again meanwhile, until it's gone or back.
- **Once the host has a send, it finishes it**, whoever asked: a page closed or an app put away
  doesn't stop it halfway and leave a message that may have gone beside a draft that says it hasn't.
  Only the host stopping does. Asking again for that same draft, with the same words, is the send
  already going or already gone, and doesn't deliver it a second time. Different words are another
  message.
- **Signed in, the server gets 10 minutes** for each part of a message and for its answer once it has
  all of it, as RFC 5321 (4.5.3.2) asks, rather than the minute anything else gets. Given up on sooner,
  a message the server went on to send would be said not to have gone, and sent again.

A copy in Sent is the account's copy's to file, as what people do is
([What people do in Uncloud](#keeping-a-copy)). Gmail always keeps its own, so nothing is filed.
Elsewhere, the first time an account sends, the copy waits 30 seconds and looks in Sent for the
Message-ID: found, the provider keeps its own and is left to from then on; not found, the copy files
it, read, and files every later one without looking; which it is is kept once a filing has worked, so
one the provider refused is looked at again next time. Either way it's found in Sent by the copy's next
look. Once the server has taken the message, the request says it was sent, whatever happens to the
filing after: asked again, it would go twice.

## Sending as an alias

Plenty of people have more than one address that lands in one mailbox: a family or business domain
pointed at their Gmail, an iCloud alias, a Fastmail alias, an old address kept forwarding. Writing
back from the address a message was sent to is what they expect.

**What the providers do** with a From that isn't the account's own address, sent through their SMTP
server with the account's password (from their help pages where there are any, and otherwise from
what people report, which is said):

| | |
| --- | --- |
| Gmail | Sends it as the address only if it's one of the account's **Send mail as** addresses, added and verified in Gmail's settings. Anything else goes out **from the Gmail address instead, silently**: the server accepts it and rewrites the From. |
| Fastmail | Sends as any of the account's aliases and verified identities. Anything else is **refused** ("not authorised to send from this header address"). |
| Zoho | Sends as the account's aliases; anything else is **refused** ("relaying disallowed"), by what users report. |
| iCloud | Its own apps send as its aliases (and custom-domain addresses). Through SMTP, reports are mixed; nothing official. To try. |
| Yahoo | By what users report, **refuses** aliases through SMTP; only its own apps send as them. |
| Proton (Bridge) | Sends as the account's addresses, its aliases among them, since Bridge holds them all. To try. |

**None of them says, over IMAP or SMTP, which addresses an account may send as.** Gmail's API and
Fastmail's JMAP do, but Uncloud signs in with an app password, over IMAP and SMTP. So Uncloud can't
look the list up: the person says which addresses, and Uncloud has to find out whether each works.
Refused is easy, since sending says so in words. Gmail's silent rewrite is the hard case: somebody
who believed they'd written as `ada@family.example` would have written as `ada@gmail.com`, and
nobody would have said.

**The design:**

- **An account's aliases** are added under **Accounts**, on the account: the address, and the name to
  send as with it if it isn't the person's own (*Family Shop*). The address is one mailbox, not the
  account's own, and the same address in different capitals is the same alias. Kept in the control
  database beside the account (`mail_aliases`: the account, the address, the name, how it stands, when
  it was checked, what the server said), and removed with the account.
- **Each is checked as it's added** (as decided below), and **Check again** is there for one that
  didn't work: after it's been added in the provider's settings, say. How each stands is shown: *works*,
  *refused* with the server's words, *sent as your own address instead* (Gmail's rewrite, with where to
  add it in Gmail's settings), or *not checked yet*. Each check sends the person one message, so an
  alias has one check running at most (Check again while one runs does nothing more), and an account
  has at most 20 aliases.
- **Writing:** **From** lists each account's address and its aliases that work. A reply stays on the
  account the message came to, and goes from the address that message was sent to, when that's one of
  that account's aliases that works (in To or Cc, or `Delivered-To` where there's no other sign);
  otherwise from the account's own address. Where more than one of them is on the message, To comes
  before Cc and Cc before `Delivered-To`, and the first in its field is taken. A draft keeps the
  address it's from.
- **Sending:** `POST /send` takes `from`, the address to send as. The host sends as it only if it's
  the account's own address or one of its aliases that *works*, and refuses in words otherwise, so an
  app can't send as an address that hasn't been added and found to work. One that is *not checked yet*,
  *refused*, or *sent as your own address instead* doesn't go: sending it would find Gmail's rewrite
  only once the message had gone from the wrong address, which is the way that wasn't chosen. The
  envelope sender stays the account's own address, as the providers expect; the From, and the Sent copy
  Uncloud files where it files one, are the alias.
- **An alias that stops working is noticed.** One that *works* can stop: its *Send mail as* removed
  in Gmail's settings, say, after which Gmail rewrites again without a word. So a message sent as an
  alias is looked at where the provider keeps what it sent, once the copy has it: on Gmail, in All
  Mail labelled Sent. A From address there that isn't the alias (matched without regard to capitals,
  as the check matches it) marks the alias *sent as your own address instead*, and the next message
  doesn't go from it until it's checked again. A provider that refuses rather than rewrites says so
  as the message is sent: that refusal marks the alias *refused*, with the server's words, so From
  stops offering it.
- **Not covered:** sending an alias through *another* server (Gmail's *send through another SMTP
  server*, Fastmail's *external SMTP*), which would mean keeping a second password per alias;
  catch-all domains, where every address works and nothing needs adding; and `+` addresses, which
  the providers treat as the account's own and nobody needs to reply from.

**API:** `GET /accounts` gives each account's `aliases`; `POST /accounts/{id}/aliases` adds one
(`{ address, name }`) and answers at once, and the check runs afterwards;
`POST /accounts/{id}/aliases/{address}/check` checks it again, likewise;
`DELETE /accounts/{id}/aliases/{address}` takes it away; `POST /send` and the drafts take `from`.
The address in the path is percent-encoded, and it's matched without regard to capitals. Another
person's account is not found. Adding and checking answer before the check has finished: two minutes
is too long to hold the request, and the account shows how the alias stands the next time it's read.

**Decided** (5 Dec 2026):

1. **An alias is checked with a message to itself.** Adding an alias sends a short message from it
   to the account's own address, through the account's server. The host chooses that recipient. This
   isn't `POST /send`, so an app can't use it to write to anybody else, or to send as an alias that
   isn't known to work. The copy finds the message the provider delivered, by its Message-ID, in
   the inbox, in Spam or Junk, or in Gmail's All Mail (which holds what was sent), and reads its From.
   That's the provider's copy, not one Uncloud appended to Sent. The same address means it works;
   another means the provider rewrote it; a refusal is said as it came. *Works* means the provider
   sends from that address, which is all this can tell: whether other services take mail from it
   (its domain's SPF and DMARC) only they can say, though a check that lands in Spam or Junk says so.
   Then the message is deleted forever, at the provider and in the copy: from the inbox, from Sent,
   and from Spam or Junk, and not kept in Trash for 30 days, so nothing is left to find. The check isn't the message that decides
   whether the provider keeps its own Sent copy ([Writing and sending](#writing-and-sending)): deleting
   it must not make that look miss, and Uncloud doesn't file a Sent copy of the check. This catches
   Gmail's rewrite before anything real goes out, at the cost of one message the person may glimpse
   for a moment. Delivery is usually quick; after two minutes it's *not checked yet*, with Check
   again. (Not chosen: finding out from the first real message, which would find Gmail's rewrite only
   once that message had gone from the wrong address.)
2. **Addresses are offered, but later.** The copy knows addresses a message was delivered to this
   mailbox for, other than the account's own: `Delivered-To` where the provider adds it, and an
   address in To or Cc only when the account's own address isn't already one of them. Everybody else
   the message was sent to is not an alias. Accounts will offer the ones that come up often: *Mail
   arrives here for ada@family.example. Send as it too?* It comes after adding, checking and using
   aliases.
3. **Replies go from the address a message was sent to by themselves**, when that's one of the
   account's aliases that works, with From showing it before it goes, where it can be changed.

**Built:** the aliases kept and checked, with Accounts showing them; then From and replies. Still to
come: addresses offered.

How sending as one goes, as built:

- **`POST /send` takes `from`.** The account's own address, or nothing, is the account's own; an
  alias of it that *works* goes under the alias's name, or the person's. Anything else is refused in
  words: an address the account doesn't send as (*Add it under Accounts first*), or an alias that's
  being checked, refused, rewritten or not seen to work yet, each said as it stands. Nothing is sent.
- **The From is the alias; the envelope's sender is the account's own address**, and the copy filed
  in Sent, where Uncloud files one, is the message as sent.
- **A draft keeps `from`**, and opens from it again while it still works; otherwise from the
  account's own address, until another is chosen.
- **The app's From** lists each account's own address and its aliases that work, grouped by account
  when there's more than one account to choose from. A reply, or reply all, starts from the alias the
  message was sent to: To before Cc before `Delivered-To` (now given with each message, as
  `deliveredTo`), the first in each. A reply all leaves the person's own addresses out, their aliases
  included. A forward starts from the account's own address.
- **A refusal while sending as an alias** (the server refusing who it's from, or the message, rather
  than somebody it's to) can mean the provider won't send as it any more, or only that it won't take
  that message: what it says, its size. So the alias is checked again, with a message of its own, and
  From stops offering it until that check finds it works; a check refused too marks it *refused*, in
  the server's words. A server that only asks to try later (a 4xx answer) changes nothing, and says
  so.
- **An alias that stops working is noticed.** A message sent as an alias is named in the index
  (`sent_as`), and once the copy has the provider's own copy of it, its From is read: another address
  marks the alias *sent as your own address instead*, with the words to put it right, unless it's been
  checked again meanwhile. On Gmail that's the All Mail copy labelled Sent, from the address Gmail
  really sent it from. One the copy hasn't seen in a week is let go of.

How the check goes, as built:

- **The message** is from the alias, under its name (or the person's own), to the account's own
  address, with `Auto-Submitted: auto-generated` so nobody's away message answers it. It goes the
  way every message does now: through the account's own server, with the account's own address as
  the envelope's sender, whatever the From says.
- **The copy never keeps it.** Its Message-ID is named to the index before it's sent (a `discarded`
  table), and a message with that Message-ID isn't recorded, wherever the copy reads it. A name is
  forgotten after 30 days.
- **It's looked for** every 5 seconds for up to two minutes, by its Message-ID: in the inbox and
  Junk, or on Gmail in All Mail and Spam. The From it arrived with is the verdict: the alias is
  *works* (said, too, if it arrived in Junk); another address is *rewritten*, with Gmail's settings
  named on Gmail; nothing by the end is *not checked yet*, in words. A refusal at sending is
  *refused*, in the server's words.
- **Then it's deleted for good:** on Gmail, moved to Trash and deleted there, as Gmail has it done;
  elsewhere, deleted (`\Deleted` and `UID EXPUNGE`) where it arrived and in Sent, where some
  providers keep a copy of what's sent. If that fails, the verdict stands and the host logs it.
- **One check of an alias runs at a time**, in the background; the app asks for the accounts every
  few seconds while one runs. A check the host stopped partway shows as *not checked yet*. An account
  has at most 20 aliases.

## Signatures

Each address a message can go from has a signature of its own: the account's own address, and each of
its aliases, which uses the account's until it's given one (or none). Decided by the user, 10 Dec 2026,
from the designs:

- **What one holds:** lines of words, bold, italics, links, and pictures (a logo, a headshot) at
  Small, Medium or Large, 100, 200 or 300 pixels wide, each with a description for people who can't
  see it. No lists or quotes. Most mail apps space paragraphs apart, so Enter in a signature starts a
  line, not a paragraph.
- **Where it goes:** below what's written, above what's answered or passed on. New messages always
  get it; replies and forwards too unless that's turned off for it.
- **Writing a message:** the web app's editor holds it as a block of its own under a dashed line
  (the editor's, never sent), which can be changed in that message or taken out with **Signature**
  in the toolbar, which puts it back too. Choosing another From swaps it for that address's, unless
  it was changed in that message; taken out, it stays out. On the iPhone, which writes plain text,
  it's a block below what's written, shown as it's set, pictures and all, and taken out with
  **Remove**, but not changed there; what's quoted has a place of its own below it.
- **As it's sent:** the HTML part has it as it was set, in `<div class="mail-signature">`, which is
  how a draft opened again finds it. The text part starts it with a `-- ` line, which mail apps know a
  signature by, and leaves its pictures out. A message from the iPhone with a signature goes as HTML
  too: its words as typed, the signature, and what's quoted; without one, it's text as before.
- **Pictures go inside each message**, never as a link to the host: a link would load from the
  host each time the message is opened, telling it who opened it and when, and wouldn't show while
  the host is away. Each picture is kept beside the copy (`pictures/`), named in the signature by its
  place on the host (`/api/mail/pictures/<id>`), which only its owner can load; as it's sent, each
  one goes in the message once, beside the HTML, by a Content-ID. A picture is a PNG, JPEG or GIF of
  at most 512 KB; the apps make one wider than 600 pixels smaller before it's kept. One neither a
  signature nor a draft names is let go of a day after it was kept.
- **Kept** in the control database beside the account (`mail_signatures`: the account, the address,
  the HTML, the text, whether replies get it), and gone with the account, or with the alias.
  Whatever an app gives is cleaned down to what a signature can hold before it's kept: other
  elements give up their words, scripts and styles go entirely, links go only to the web or to an
  address, and pictures only from the person's own. At most five pictures, and 20,000 characters.
- **Changed on the iPhone,** a signature is its words and its pictures below them. Words left as
  they were keep their bold and links from the web, and pictures still in the same order keep their
  places, only resized; words changed are plain lines.

**API:** `GET /accounts` gives each account's `signature` and each alias's (`html`, `text`,
`replies`, `pictures` with each one's `id`, `width` and `alt`): null for none, or for an alias that
uses its account's, and empty for an alias that has none although its account does.
`PUT /accounts/{id}/signatures/{address}` keeps one, as `{ html, replies }` from the web app or
`{ text, pictures, replies }` from the iPhone; empty, the account's own address has none.
`DELETE /accounts/{id}/signatures/{address}` takes it away, and an alias uses its account's again.
`POST /pictures` keeps a picture, given as the request body, and answers with its `id` and `url`;
`GET /pictures/{id}` shows it to its owner.

## Addresses to write to

As an address is typed in To, Cc or Bcc, the people in the person's own mail whose name or address
starts with it are offered (`GET /people?q=`), as mail apps do. Nothing new is kept for it: the copy's
index already keeps every message's senders and recipients for search, so the host reads the newest
2,000 messages with somebody whose name or address has a word starting with each word typed, and
ranks the people in them who match:

- **Whoever the person has written to** comes first, then whoever has written to them, then whoever
  was only copied in alongside; within each, by how many messages, and then by how recently.
- **Never the person's own addresses**, their aliases included, nor those of copies kept after an
  account was disconnected. Nothing deleted counts, and nothing in Junk, whose senders nobody means to
  write to.
- **Each person once**, by address, under the newest name they were given; at most 8.
- **Matching is by the start of words**, without regard to accents or capitals: *ada lo* finds Ada
  Lovelace, and *smith.t* finds adam@smith.test.

In the sheet, the field is a combobox: the people show under it a moment after typing pauses, for
the address being typed where the cursor is (after the last comma); ↑ and ↓ move through them, Enter
or Tab, or a click, puts that person in its place with a comma after, and Escape puts the list away
without closing the sheet. Somebody already in the field isn't offered again.

## All Mail

Every account has an **All Mail**, and so do all of them together, after Drafts and before Junk, as
on Gmail. It's Uncloud's own, worked out from the copy, the same whoever the provider is:

- **Everything in the copy but Uncloud's Trash and Junk** (Gmail's Spam): the inbox, archived mail,
  Sent, Drafts, every folder and label, and what's only in Uncloud. Mail in Junk that's only in
  Uncloud is left out as well.
- **Each message once.** A message in several folders, matched by Gmail's id or by its Message-ID, is
  one message in the copy, so it's there once, in its conversation.
- **Not the provider's folder.** Gmail's, Proton's and Zoho's All Mail each mean something a little
  different: Proton's and Zoho's hold their Trash too. Uncloud's leaves Trash out for all of them:
  what's only in the provider's Trash is in Uncloud's Trash once the copy has read it. iCloud,
  Fastmail, Yahoo and other servers with no such folder have All Mail all the same. The provider's
  folder is still what the copy reads on Gmail and Proton ([Keeping a copy](#keeping-a-copy)); it just
  isn't listed.
- **Nothing counted.** What's unread is the inbox's to say, as on Gmail, so neither the list of
  mailboxes nor the badges and notifications change.
- **What's done there is done as anywhere.** Archived, a message leaves the inbox and stays in All
  Mail; moved to a folder, likewise. Deleted, it goes to Trash, and marked as junk, out to Junk: out of
  All Mail at once, as out of the inbox, and in Junk when the provider has moved it there.
- **Searching from All Mail** looks through what's in it, for that account or all of them together.
  Searching from anywhere else still looks through everything but Trash.
- **Its ids** are `all` for every account together and `<account id>:all` for one, which named the
  provider's folder before and now name Uncloud's.

It's read without gathering up every message to find each conversation's newest: messages are read
newest first along an index on when they arrived (`ix_messages_received`, and
`ix_messages_account_received` for one account), keeping each one that's the newest of its
conversation in All Mail, until the page is full. On a copy of 150,000 messages a page took 12 to
30 ms, the first or one halfway down, where grouping them all to find each conversation's newest took
over 100 ms, and longer the larger the copy (`MailAllMailTests`). A search in All Mail starts from what the search found, as any search does.

## Account colors

Each account is marked with a color wherever Mail shows which account something is in: beside it
on Accounts, its address over its folders, and each conversation in a list of more than one
account's mail. It's one of eight (blue, orange, green, purple, pink, teal, amber, slate), fixed so
each reads in light and dark alike, and kept with the account on the host (`color` in
`mail_accounts`, `MailColors`) so every browser shows the same. A new account takes the first none
of the person's other accounts has, round again once all eight are taken; **Color** on Accounts
changes it, every choice in sight with the one it has named. Two accounts may share one if that's
what somebody chooses.

Accounts from before colors could be chosen keep the ones they were shown with: the web app gave
out the first six in the order accounts were connected, round again after six, and the host fills
them in that way once. A copy kept after its account was disconnected has no account row to keep a
color on, so it's drawn with the first color no connected account has.

## Search

SQLite's full-text search (FTS5, which the SQLite Uncloud ships includes) over sender, recipients,
subject, the text of each message (HTML reduced to text) and attachment names, in each person's own
index, across all their accounts at once. Searching inside attachments comes later.

What's built: every word typed has to be found, each as the start of a word (`invoi` finds
*invoice*), and nothing typed is read as FTS5's own syntax. It finds conversations, newest first,
across everything but Trash, or within one mailbox. The apps search everything but Trash from any
mailbox except All Mail, where they search what's in it.

Claude, or another AI, can search and read it too, where somebody lets it: [connected apps](connected-apps.md).

## Everybody's own

- **Each mail account belongs to one Uncloud account.** Its password, its copy and its index are
  that person's alone. Asking for anybody else's answers *not found*, not *forbidden*, so its
  existence isn't confirmed.
- **Administrators don't read anybody's mail.** They see how much room it takes, as they do for
  files.
- **Mail is off until an administrator turns it on for a person**, under **People**, as Passwords
  is, the administrator's own included. Turning it off stops that person's accounts from copying and
  sending, and keeps the accounts and what's copied; turning it on again starts them where they left
  off. While it's off, nothing under `/api/mail` answers them, and says why in words. Turning the
  person off and on again, or Uncloud starting again, leaves it as it was. A host that had mail
  before the switch keeps it on for whoever had already connected an account. Built: `PUT
  /api/users/{id}/mail` with `{ on }`, each person's `mail` (`on`, and how many `accounts`) in
  `GET /api/users`, and `mail` in `GET /api/session` for the apps to show it only to whoever has it.
- **Disconnecting an account** stops it and asks whether to keep the copy, saying how many messages
  are only in Uncloud, which deleting it deletes for good. A copy that was kept can be deleted any time
  after. The same address connected again is another account, with a copy of its own, so deleting the old
  one leaves it alone. **Deleting a person**
  leaves their folder, mail included, as it leaves their files, and the administrator is told where.
- **Two people's Gmail accounts** each have their own daily allowance and copy at the same time. The
  host's own connection is shared, and the engine gives each account a turn.

## The API

One API for both apps, under `/api/mail`, with the same rules as the rest: `X-Homebase-Request` on
every request, problems in words in `detail`, and nothing that isn't the caller's own. All of it
answers *forbidden*, in words, to somebody mail isn't turned on for. Everything is
read from the caller's own copy, so asking for anybody else's conversation answers *not found*, and
a copy kept after its account was disconnected is read like any other.

| | |
| --- | --- |
| `GET /providers` | The services Uncloud knows the servers of. Built. |
| `GET`, `POST`, `DELETE /accounts` | The person's mail accounts: connect (checked before keeping), list with how far each copy has got, disconnect. Each says when its mail leaves the provider (`removal`: `unit`, `amount`, `since`), how a sentence names the provider (`serviceName`), and how many messages are only in Uncloud (`copy.onlyInUncloud`). `DELETE /accounts/{id}?keep=false` deletes its copy too, or one kept from before. Built. |
| `PATCH /accounts/{id}` | `{ removal: { unit, amount } }`: when its mail leaves the provider's server once copied and backed up ([Removing mail from the provider](#removing-mail-from-the-provider)). `unit` is `never`, or `hours`, `days`, `weeks`, `months` or `years`, as many as `amount` (0 is right away, at most 1,000). Refused while backups are off, unless to never. `{ color }`: what the apps mark it with ([Account colors](#account-colors)). Built. |
| `GET /accounts/{id}/removal?unit=&amount=` | What that setting would take off, asked before it's saved: `messages` copied, which go after the next backup, `notCopied`, which follow, and whether `backups` are on. Without `unit`, the account's setting as it is. Built. |
| `GET /mailboxes` | Every inbox together, with Starred, Sent, Drafts, All Mail, Junk and Trash likewise, then each account's own: its inbox, Starred, Sent, Drafts and Archive where it has them, All Mail always ([All Mail](#all-mail)), Spam or Junk where it has them, Trash, and its folders, or on Gmail its labels. With how many conversations in each have something unread, where that's worth showing (not All Mail). A copy kept after its account was disconnected (`connected` false) says how many whole `messages` it has, including Trash, and how many are `onlyInUncloud`. Both counts are null if the index rebuild is still running or couldn't finish. Built. |
| `GET /conversations?mailbox=&before=&limit=&q=` | A page of a mailbox's conversations, newest first by their newest message there, at most 100. `before` is the `next` of the page before. With `ids=` (at most 100, a comma between), those conversations alone, if they're still in the mailbox, as they are now: how a list catches up on what changed further down than the page it reads again. Built. |
| `GET /conversations/{id}` | Its messages, oldest first, those in Uncloud's Trash included and marked: who, when, who replies go to, who the provider delivered it to (`deliveredTo`), flags, labels, folders, its text, whether it was HTML, its attachments, and whether it's only in Uncloud (`onlyInUncloud`). Reading it asks for any message not downloaded yet to be downloaded first, and each of those says in `waiting` what's happening to it. Built. |
| `GET /search?q=&mailbox=` | The same, of the conversations with a message that matches, `ids=` included. Built. |
| `GET /changes?since=&wait=` | The conversations changed since the cursor an earlier answer gave, to read again: one that can't be found has gone. `wait` (up to 30 seconds) holds the answer until something changes. Built. |
| `GET /messages/{id}/body?pictures=` | The page to show a message in, cleaned, with its own policy, for the web app's frame. Built. |
| `GET /messages/{id}/attachments/{part}` | One of its parts by its number among them all: an attachment (`/conversations/{id}` gives each one's), or a picture it was sent with. Built. |
| `GET /messages/{id}/pictures/{n}` | One of the pictures from the internet the message asks for, fetched by the host now. Built. |
| `POST /messages/actions` | `{ action, messages, conversations, folder, label }`: read, unread, flag, unflag, archive, delete, restore, forget (delete forever), spam, notspam, move, label, unlabel, for up to 1,000 messages at once. Built. |
| `POST /uploads?name=` | A file to attach, as the request body. Built. |
| `POST /send` | `{ account, from, to, cc, bcc, subject, text, html, inReplyTo, forward, attachments, draft }`: a new message, a reply or a forward, from the account's own address or `from`, one of its aliases that works; the draft it was written in goes once it's sent. Built. |
| `POST /accounts/{id}/aliases`, `POST /accounts/{id}/aliases/{address}/check`, `DELETE /accounts/{id}/aliases/{address}` | Another address an account may send as (`{ address, name }`), checked as it's added and again when asked; and taken away. `GET /accounts` gives each account's `aliases`, with how each stands. Built. |
| `GET /drafts`, `GET /drafts/{id}` | Drafts kept on the host, the one saved last first; one draft whole, with what it answers found again if the index has been rebuilt, and for a forward the names of what it passes on (`passing`). Built. |
| `GET /people?q=` | People from the person's own mail whose name or address starts with each word typed, best first, for To, Cc and Bcc ([Addresses to write to](#addresses-to-write-to)). Built. |
| `POST /drafts`, `PUT /drafts/{id}`, `DELETE /drafts/{id}` | Keeping a message being written, changing it, and throwing it away. Built. |
| `PUT /accounts/{id}/signatures/{address}`, `DELETE /accounts/{id}/signatures/{address}` | An address's signature ([Signatures](#signatures)): `{ html, replies }`, or `{ text, pictures, replies }` from the iPhone; and taken away. `GET /accounts` gives each account's `signature` and each alias's. Built. |
| `POST /pictures`, `GET /pictures/{id}` | A picture for a signature, as the request body: a PNG, JPEG or GIF of up to 512 KB. Built. |
| `PUT /device`, `DELETE /device` | `{ token, sandbox }`: the phone this session is signed in on, to tell of new mail ([Notifications](#notifications)), and no longer. Built. |

**Mailboxes are named by Uncloud**, and the apps give back what they were given: `inbox` (and
`starred`, `sent`, `drafts`, `all`, `junk`, `trash`) for every account together; `<account id>:inbox`
and the like for one account, with `archive` too; `<account id>:folder:<name>` and
`<account id>:label:<name>` for a folder or a Gmail label. `all` and `<account id>:all` are
Uncloud's All Mail, not the provider's folder of that name. On Gmail the inbox, Sent and Drafts are
labels on its All Mail; elsewhere they're folders.

**Staying current**: every answer that lists something carries a `cursor`. Asking
`/changes?since=<cursor>&wait=25` answers as soon as anything changes, with the conversations to read
again and a new cursor, or after 25 seconds with none, so the web app can keep one request waiting.
Each change to a conversation is numbered in the index (a message added, removed, moved, marked,
downloaded or deleted, marked as junk or moved and waiting for the provider, which can change what's
in All Mail, or two conversations joined), and only real ones: reading a message's flags
again as they were isn't a change. Too many at once (more than 500) answer `many`, and a cursor from
before the index was rebuilt answers `reset`: either way, read what's shown again.

## The web app

A **Mail** item in the sidebar, beside My files and Passwords, shown to whoever has mail turned on.
One inbox for every account, or one account at a
time; a list on the left and the conversation on the right, the way Files shows a file beside the
list. Each account's folders and labels below. A long list is drawn as it scrolls (TanStack Virtual,
MIT): 94,000 messages can't all be on the page. Search at the top. A colour or mark for each account,
so it's clear where a message came and which address a reply will go from.

What's built (`Mail.tsx`, `MailRows.tsx`, `MailAccounts.tsx`, `MailConversation.tsx`, `mailApi.ts`, loaded
only when Mail is opened):

- **Mail in the sidebar** for whoever has it turned on (`mail` in `/api/session`, read again on each
  page, so it appears once an administrator turns it on under People). Beside it, how many
  conversations in every inbox together have something unread, the count beside Inbox in Mail: a
  badge on the icon when the sidebar is down to icons, 99+ past 99, and the whole number for a
  screen reader and on a hover (`mailUnread.ts`). It's read from `/mailboxes` and again when
  `/changes` says the copy changed: at most every 15 seconds while it keeps changing, and not while
  the page is out of sight. While Mail is open, Mail hands over the count it reads itself.
- **Connecting the first account** is the whole page until there is one: the address, the
  password, and the service, worked out from the address unless one is chosen (or typed in, for
  anything else). The chosen service's own words say which password it wants. **Accounts**, under
  Mail in the sidebar, is a page of its own: the accounts in a list, with **Connect account** below
  them, and beside it the one chosen (the first, to start with), so one account's settings are never
  mixed up with another's. The account chosen has its address, how far its copy has got and
  **Disconnect** at the top, then a section for each kind of setting, each under its own heading:
  **Addresses and signatures** ([Sending as an alias](#sending-as-an-alias), [Signatures](#signatures)),
  **Color** ([Account colors](#account-colors)) and **Removing mail** (**Change…**, which says how
  many messages a choice takes off before saving it). Disconnecting keeps its copy or not: deleting a
  copy with mail only in Uncloud says how many messages it deletes for good. On a phone's width the
  list goes above the account. Copies kept after their accounts were disconnected are listed last, each
  with **Delete…** alone, which says how many messages that is. A message only in Uncloud is marked so in the conversation.
- **Mailboxes** beside the list: every inbox together, Starred, Sent, Drafts, All Mail, Junk and
  Trash, then each account's own; with one account, only what's its own is under it. A copy kept after its
  account was disconnected is there too, with **Delete…**. Clicking an account's address folds its folders and labels
  away under it, which this browser remembers; folded, it still shows how many conversations in its
  inbox are unread. A narrower window has them in a menu above the list.
- **The list**, newest first: who, how many messages (a pill after the names, so it's never read
  into the date), the subject, a few words, the date, unread, starred and
  attachments, Gmail's labels, and the account's colour when there's more than one account. It's
  drawn as it scrolls (TanStack Virtual, `useWindowVirtualizer`): only the rows in sight and a few
  either side are on the page, however many there are, and the next 50 are asked for as the last
  ten loaded come near. A page that doesn't come is asked for again only on **Try again**. The page
  scrolls as it does elsewhere in Uncloud; the mailboxes and the open conversation stay in sight
  beside it.
- **A conversation** beside the list, its messages oldest first; the newest and any unread open,
  the rest folded to a line. Each is shown in a frame of its own from `/messages/{id}/body`
  (sandboxed again by the frame itself, sized to what it shows), with its attachments to download.
  One laid out wider than the column, as most newsletters and receipts are at 600 pixels, is given
  that width and shrunk to fit, as far as half its size, and past that scrolls sideways in its frame;
  it's fitted again as the column changes. The page a message is shown in breaks a word too long
  for its line, but only where it would run off the side (`overflow-wrap: break-word`): breaking
  anywhere let a table squeeze a column to a letter a line, which stacked a receipt's amount one
  figure under another.
  Pictures from the internet are shown only after **Show pictures**, which says that the sender
  learns the message was opened, from this Uncloud's address. Opening a conversation marks it
  read, here and at the provider; a kept copy has nobody to tell.
- **Choosing several** in the list: Shift-click chooses every conversation from the last one clicked
  (the one open counts), and ⌘-click (Ctrl elsewhere) adds one or takes it away; Esc lets go. While
  some are chosen none is open, and the conversation's place shows how many, the first few by name,
  and what can be done to them all, sent as one request with every conversation in it, so it's done
  to all of them or to none: Archive in an inbox, Delete, Junk or Not junk, Mark read or unread,
  Star or Unstar, and, when they're all one account's, a folder to move them to or a Gmail label to
  put on, or the label being looked at to take off. In Trash, Put back and Delete forever, which asks
  first. What takes them out of the mailbox lets go of them; anything else leaves them chosen.
- **Search** across every mailbox, at the top; from All Mail, across what's in it.
- **Staying current**: one `/changes?wait=25` request waits at a time; when it answers, the
  mailboxes, the accounts, the top of the list and the open conversation are read again, at most
  every two seconds while a copy is filling. The conversations that changed are asked about by id
  too, so what's loaded further down is caught up: gone from the mailbox, read or labelled, or
  come into it within what's loaded. When more changed than are named, what's shown is read again
  from the top, for as far as it was, as **Refresh** does. Mail arriving above what's being read
  moves the window down with it, so what's being read stays put (the rows are placed by the page, so
  the browser can't). When the list is started afresh (the copy's index was rebuilt, or an account
  connected or disconnected), it goes back to the top.
- **One column at a time on a phone**: the list, or the conversation with a way back to the row
  that was at the top of the window, however much mail came in above it meanwhile. The list is out of
  sight while the conversation is open, but still laid out, so its rows keep their sizes.
- **Acting on a conversation** (`MailTools.tsx`, phase 4), from a row of buttons above it:
  **Archive** (offered for what's in the inbox: Gmail's inbox label, or the inbox folder),
  **Delete**, **Junk** (or **Not junk** in Junk), **Mark unread**, **Star** or **Unstar**, **Move
  to…** one of the account's folders (not Gmail), and on Gmail **Label…**, with each of its own
  labels shown and taken off with ×. In Trash: **Put back** and **Delete forever**, which asks
  first. **Star** is the `flag` action: it sets IMAP's `\Flagged`, which Gmail shows as a star and
  iCloud, Outlook and Apple Mail as a flag, and which the Starred mailbox lists; Uncloud calls it a
  star everywhere, to match. Each is done at once and said at the foot of the window for a few
  seconds (longer while it's pointed at, or gone sooner with ×), over the page rather than pushing
  it down; what went wrong stays in the page instead. What takes the conversation out of what's shown
  takes it out of the list and closes it, as marking it unread does, since reading it again would
  mark it read. What the provider can't do (no Archive folder, say) is said in words, and nothing
  shown changes. A copy kept after its account was disconnected says it can be read but not
  changed, and offers only emptying its Trash.

- **Writing** (`MailCompose.tsx`, `MailEditor.tsx`, phase 4): **Write** at the top, and **Reply**,
  **Reply all** and **Forward** under each message once it's copied (until then who it asks replies
  to go to isn't known). They open a sheet with **From** (the person's
  connected accounts; a reply or forward goes from the account its message came to, and a new
  message from the account being looked at), **To**, **Cc** and **Bcc** (addresses with a comma or
  a semicolon between), the subject, what it says, and attachments. A reply goes to whoever its
  message asks replies to go to (`replyTo` on each message of a conversation), or else who it's
  from; reply all adds everybody else it went to. Never to the person's own addresses: a reply to
  what they sent themselves goes on to whoever they sent it to, and reply all is offered only when it
  would reach somebody a reply doesn't. The subject
  gets `Re:` or `Fwd:` unless it has one. What's answered is quoted below the cursor, and what's
  passed on below a "Forwarded message" line, both in the editor, so they can be trimmed (a quote
  stops at 20,000 characters, and says so); a message passed on says which of its attachments go
  with it. Files dropped on what's being written are attached. If the copy's index is rebuilt while
  a reply or forward is open, its message can't be named by its number any more: a reply asks
  before going as a message of its own, and a forward says to start it again. The editor is ProseMirror with a small schema
  of its own (paragraphs, bold, italics, links, lists and quotes; anything else pasted is left
  out), and what's written is sent as HTML and as text, with quotes marked `>`. Attachments upload
  as they're added (`POST /uploads`), and can be taken off. **Send** (or ⌘↩) asks first for a
  message with no subject, and says in words what's missing or what the server refused; sent, the
  sheet closes and says who it went to. Closing it keeps what's written, as a draft. To, Cc and
  Bcc offer people from the person's own mail as an address is typed
  ([Addresses to write to](#addresses-to-write-to)).

- **Drafts** (phase 4): what's written is kept on the host a moment after each change, as a draft
  (`POST /drafts`, then `PUT /drafts/{id}`), so **Close** keeps it ("Saved to Drafts") and
  **Discard** throws it away, asking first when something's written. Drafts kept here are counted
  beside **Drafts** and listed at the top of it (an account's own in its Drafts), and open again in
  the sheet as they were, attachments included, and a forward says again which attachments of the
  message it passes on go with it. **Send** ends the draft: the host deletes it once the message is
  sent. A reply nothing's been written in isn't kept; one moved to another From is.

- **Sending as another address** (phase 4): under **Accounts**, **Addresses and signatures** has a
  row for each address the account sends as: its own first, marked *Main*, then each alias with a
  short mark of how it stands (*Works*, *Checking*, *Not checked*, *Refused*, *Not working*) and its
  signature in a few words. Opening an alias's row says what checking it found (*Sends as this*,
  *won't send as this*, *sends as your own address instead*, *Couldn't tell yet*, or *Checking…*) with
  the server's words, and has **Check again** and **Remove address**. **Add address** adds one, with
  the name to send it under. **From**, when writing, offers each account's address and its aliases that work, and a
  reply starts from the alias its message was sent to.

- **Signatures** ([Signatures](#signatures)): under **Accounts**, an address's row, opened, shows its
  signature as it's sent, with **Change signature…** (or **Add signature…**), and for the account's
  own address **Remove signature**; an alias's can be the same as its account's or one of its own. Writing one has bold, italics, links and **Add a picture**; a picture
  chosen in it has Small, Medium and Large, **Description** and **Remove picture**, and **Replies and
  forwards** says whether those get it. When writing a message, the signature is below what's
  written, and **Signature** in the editor's toolbar takes it out or puts it back.

Not yet: drafts kept in the provider's Drafts too, and addresses mail arrives for offered as aliases.

## The iPhone app

A **Mail** tab in the same app, in SwiftUI, through `UncloudKit` like everything else, with no
third-party packages ([`ios.md`](ios.md)):

- `UncloudClient` gains a method for each mail endpoint, and `Models.swift` the types.
- Lists and the conversations last opened are kept on the phone, as downloaded files are, so they
  open at once and can be read without a connection.
- Messages are shown as [above](#reading-a-message-safely), attachments in Quick Look, and replies
  written in plain text to start with.
- **Notifications of new mail need Apple's push service**, and a host can't hold the app's push key.
  They come through a small relay at uncloud.life like the Dropbox one, sending nothing but *new
  mail* to the phone ([Notifications](#notifications)).

What's built is reading, acting, writing, and mail kept on the phone. The **Mail** tab is beside **Files** when mail is on for the
person under **People**; the app asks again each time it comes to the front, so turning it off
there takes the tab away. It has:

- **Mailboxes:** every inbox together, with Starred, Sent, Drafts, All Mail, Junk and Trash, then each
  account's own folders (and labels, for Gmail), with what's unread. A disconnected account's copy
  is still there to read. Connecting, disconnecting and aliases stay in the web app for now. Each
  account is listed by its address alone under **Mail Accounts** in Settings
  ([ios.md](ios.md#settings)), and opens to how far its copy has got, how many messages are only in
  Uncloud, and when its mail leaves the provider
  ([Removing mail from the provider](#removing-mail-from-the-provider)), asked as the web app asks it.
- **A mailbox's conversations,** newest first, more loading as the end comes near, and pulling down
  to ask again. A search goes through all the person's mail, as the web's does; from All Mail,
  through what's in it.
- **Swiping:** right to mark read or unread; left to archive (delete where there's no archive), or
  **More** for star, move, junk and delete. In Trash, **Put Back**, and **Delete Forever** after
  asking.
- **A conversation:** earlier messages folded to a line, the newest and anything unread open, each
  shown as [above](#reading-a-message-safely) and sized to its page, pictures from the internet on
  request, and attachments downloaded and opened in Quick Look. One laid out wider than the phone,
  as most newsletters and receipts are, is fitted as in the web app: given its own width (the page's
  viewport, set from a script world of the app's own) and shrunk to fit, as far as half its size,
  and past that scrolls sideways. It's fitted again when the phone turns. Laid out at the phone's
  width instead, it ran off the side, out of reach, since the view is as tall as the page and
  doesn't scroll. It can't be zoomed: a view as tall as its page can't be zoomed out past its
  height, nor moved about zoomed in (`MessageFit.swift`). Opening it marks it read. Along the
  bottom are the web toolbar's actions, by the same rules (`MailTools.tsx`).
- **Staying current** through `/changes`, asked while the tab is on screen and the app in front:
  lists and an open conversation are read again when something in them changed, as far down as
  they were shown. Something the host refuses is undone for that conversation alone, so whatever
  else was read meanwhile stays.
- **Writing**, by the web's rules (`MailCompose.tsx`, `mailApi.ts`): a new message, or **Reply**,
  **Reply All** (when it reaches somebody a reply doesn't) and **Forward**, from the bottom bar for
  the newest message or from any open one. Who a reply goes to, the alias it goes from, `Re:` and
  `Fwd:`, and the quote below where it's written, are worked out as the web does. From lists each
  account's address and its aliases that work. People from the person's own mail are offered as an
  address is typed (`/people`). What a forward passes on is listed, and the host attaches it.
- **Signatures** ([Signatures](#signatures)): each account under Mail Accounts in Settings opens to
  its signatures, an address at a time, and to when its mail leaves the provider. A signature here is its
  words, its pictures from Photos at Small, Medium or Large, and whether replies and forwards get it;
  an alias's can be the same as its account's. A message started here has its signature as a block
  below what's written, which **Remove** takes out, with what's quoted below that.
- **Drafts** are kept on the host a moment after each change, as the web keeps them, so either can
  carry on with one. Cancel asks to save or delete it; Drafts lists them at the top, with how many
  there are. Send closes the sheet and sends in the background, as the web does
  ([Writing and sending](#writing-and-sending)). A reply whose message the copy renumbered while it was open (an index rebuilt) is found
  again by its Message-ID, or asks to go as a message of its own; a forward says to start again.

- **Kept on the phone:** the mailboxes, each mailbox's list as it was last shown (up to 200
  conversations), the conversations opened, and the pages of the messages read, with the pictures
  in them. They show at once when the tab opens, then the host is asked. When it can't be reached
  they can still be read: a line along the bottom says so, and nothing can be changed, written or
  sent until it answers again, which the app notices by itself. A conversation opened meanwhile is
  marked read then, if it's still open. Nothing is copied ahead, only what was looked at, and at
  most 200 MB, the longest unused let go first. A message's page is kept with the conversation it
  was read in, and goes when that's deleted for good. It's kept in Caches, one account's apart from
  another's, and deleted on signing out.

New mail is told of by a [notification](#notifications). Attaching files from the phone, and changes
made without a connection waiting to be sent, come later. The code is in
[`ios.md`](ios.md#the-code).

## Notifications

The iPhone app says **New mail** when mail comes, and nothing more: not who it's from, not the
subject. The host notices the mail, and a relay at uncloud.life asks Apple to tell the phone.

- **New mail** is mail that comes into an inbox once the account's copy is made, unread, from
  somebody other than the person themself, and received in the last day. On Gmail that's All Mail
  with the inbox label. These don't count:
  - Spam
  - mail a rule files somewhere else
  - mail read already on another device
  - old mail moved into the inbox
  - what the first copy finds there already
- **Mail coming together is one notification.** Each phone is told at most once every 30 seconds.
  What comes meanwhile is told of together once that's gone by. Apple collapses those the phone
  hasn't looked at into one.
- **The relay** (`api/mail-push.js`) holds the app's push key, which no host can be given. It's sent a
  phone's push address and nothing else, and every notification is the same, so nothing about
  anybody's mail leaves the host. [`mail-push.md`](mail-push.md) has why that's safe, and how to set it
  up.
- **Phones** are registered by the app with `PUT /api/mail/device`, one for each sign-in, and kept in
  the control database (`mail_devices`). Each goes with its sign-in: signing out, a changed password,
  or the session running out stops notifications on that phone without it having to say. Turning
  them off in the app removes it (`DELETE /api/mail/device`). A phone Apple says is gone is forgotten.
- **A notification that doesn't get through isn't sent again.** The next mail sends another, and the
  app catches up when it's opened.

**In the app:**
- iOS asks whether Uncloud may send notifications the first time Mail opens. Nothing is asked before
  then.
- When the answer is yes, the push address Apple gives the app is registered with the host. The
  app registers it again each time it comes to the front, as Apple can change the address. A build
  run from Xcode, whatever its configuration, says it's reached through Apple's sandbox, as its
  signing profile does.
- Tapping a notification opens Mail on the Inbox, every account's together. While Mail is on screen
  a notification doesn't show, since the list shows the mail itself.
- The **Mail** switch under Notifications in Settings turns them off, and tells the host to stop at once, or,
  if it can't be reached, each time the app comes to the front until it has heard. It turns them
  back on too. If they're off for Uncloud in Settings, a button there opens Settings, and the host
  stops telling the phone until they're allowed again.

Built, all three parts: the relay, the host, and the app. For TestFlight builds to carry the push
entitlement, CI needs `IOS_PUSH` ([`ios.md`](ios.md#turning-on-testflight)).

## Licences

| | Licence | Used |
| --- | --- | --- |
| MailKit, MimeKit | MIT | In the server |
| HtmlSanitizer, and AngleSharp under it | MIT | In the server |
| SQLite, with FTS5 | Public domain | Already shipped |
| ProseMirror | MIT | Already in the web app |
| TanStack Virtual (`@tanstack/react-virtual` 3.14.32, `@tanstack/virtual-core` 3.19.17) | MIT | In the web app |
| Proton Mail Bridge | GPL-3.0 | Not carried: whoever looks after the host installs Proton's own app, and Uncloud only connects to it. If Uncloud runs Bridge itself later, it would be carried unmodified, as Vaultwarden is, with its source named and its licence in `THIRD_PARTY_*`, and want the same lawyer's read. |

Everything new goes into `THIRD_PARTY_NUGET_INVENTORY.json`, `THIRD_PARTY_INVENTORY.json` and the
notices.

## Still open

1. **Proton, run by the host** rather than installed by whoever looks after it, which would end the
   wait for somebody to log in after a restart: whether Uncloud can sign people in to the Bridge
   launchd started over its gRPC interface; whether to let Bridge update itself and report errors to
   Proton, or to carry it and update it as Vaultwarden is; and whether its unencrypted vault is
   enough, or worth a keychain of `_uncloud`'s own.
2. **Zoho's free plan**, which users report has no IMAP. A paid account on its own domain works
   ([above](#what-the-spike-found)).
3. **Signing in through Google.** Reading Gmail is a restricted scope: a single Uncloud app would
   need Google's verification and a yearly security assessment. Each household could instead register
   its own, as it can its own Dropbox key, or stay with app passwords, which Google keeps narrowing.
4. **Outlook.com**, which refuses passwords: a Microsoft app registration and sign-in through
   Microsoft.
5. **Push to the iPhone**, through a relay: built ([Notifications](#notifications)). Whether to show
   who it's from and the subject, filled in on the phone by a notification extension that asks the
   host, so the relay and Apple still see nothing, is for later.
6. **Addresses to write to** are offered as people type, from the copy's own senders and recipients:
   built ([above](#addresses-to-write-to)). Not yet: contacts from anywhere else, such as the
   phone's or the provider's address book.
7. **A first copy of a very large mailbox**: whether to suggest a Takeout download up front.
8. **Sending as an alias:** whether iCloud and Proton (through Bridge) send as an alias over SMTP, which only
   trying will tell ([above](#sending-as-an-alias)).

## Phases

1. **Spike** (in [`tools/mail-spike`](../tools/mail-spike)): done for Gmail, Zoho, and Proton through
   Bridge on a Mac, and for Bridge as `_uncloud` on a host. iCloud to go.
2. **The engine**, for one person and accounts with app passwords: connecting, the first copy in
   order and within allowances, staying current, the index and search, actions written back. Tested
   against a small IMAP and SMTP server inside the tests (`tests/Homebase.Tests/Mail`). Built:
   connecting, the first copy, staying current, deleted mail, the index, conversations, and reading
   through the API (mailboxes, conversations, search, changes), messages shown safely (cleaned
   HTML, attachments, pictures on request), actions written back, and sending. Drafts kept on the
   host are built with the web app's writing (phase 4), and so is sending as an alias: aliases kept
   and checked, and sent from. Phase 5's switch under
   **People** is built too, so the apps' Mail is shown only to whoever has it.
3. **The web app, reading:** one inbox, conversations, pictures on request, search. Built.
4. **The web app, writing:** replies, new messages, forwarding, attachments, and the actions. Built,
   with drafts kept on the host and sending as an alias. Offering the addresses mail arrives for as
   aliases is next.
5. **Everybody's own:** mail per person, turned on under **People** (built), storage counted (mail
   is in each person's folder, so it counts already).
6. **The iPhone app:** the same, then notifications through the relay. Reading, acting, writing and
   mail kept on the phone are built, and so are notifications.
7. **Proton**, through Bridge on the host. Built with Proton's own app, installed by whoever looks
   after the host and trusted in Settings. Bridge run by the host itself is for later.
8. **Later:** Google and Microsoft sign-in, Takeout to start a copy, drafts at the provider,
   searching attachments, and putting mail Uncloud took off a provider back there (IMAP APPEND).
