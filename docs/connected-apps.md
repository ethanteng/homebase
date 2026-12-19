# Connected apps

Somebody can let Claude, or another AI, search and read their mail in Uncloud, and do nothing else with it. They
choose which of their mail accounts it can read, see what it has looked for and read, and take it off whenever they
like. It's off for everybody until an administrator turns it on.

Built: the host, the web app, and the administrator's switch. Not built: the iPhone app's screen, and an API for
scripts, which could use the same pieces.

## Decisions

Made 2026-12-18:

- **The Model Context Protocol (MCP), not an API of Uncloud's own.** Claude and ChatGPT both speak it, and so do many
  others, so one door serves them all.
- **Only reading, and only mail, for now.** There are two things an app can do: search mail, and read a conversation.
- **Each person decides, for themselves and by account.** An administrator turns connecting apps on for the host, and
  sees who uses it, not which apps, nor what they read.
- **The apps are in My account**, not under Mail, since what they can read will grow past mail.
- **No limits by date or folder** until somebody asks for them. The question somebody is asked is which accounts.

## The shape of it

```
Claude ──HTTPS──▶ /mcp        search_mail, read_mail_conversation   (a key of its own)
   │              /oauth/token    trades a code, or its last key, for the next
   └─ browser ──▶ /connect    "Let Claude read your mail?"          (the person, signed in)
```

Claude asks from Anthropic's computers, not from the one somebody is sitting at, and only at port 443. So it needs
**Access from anywhere**, whose address is `https://<name>.ts.net`, and can't use a port of its own as Passwords does.
ChatGPT is the same. An app on somebody's own computer, such as Claude Code, can use any address that reaches the host:

```sh
claude mcp add --transport http uncloud https://<name>.ts.net/mcp
```

It reads Uncloud's own copy ([mail.md](mail.md#keeping-a-copy)). It's never given a mail password, and never reaches
the provider. What it reads does leave the house, to whoever runs the app; the page that asks says so.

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
- A key opens `/mcp` and nothing else. It's never a session: an app is an `AppCaller`, never a `CurrentUser`, so no other
  route knows it from somebody not signed in. A session doesn't open `/mcp` either.
- Each place an app is connected from has keys of its own, so Claude Code on two computers is one app in the list, and
  connecting the second doesn't stop the first. The accounts it can read are the app's, not the place's.
- An app may ask 120 times a minute.

**What stops one:** disconnecting it, at once; turning off the person; turning connecting apps off for the host, which
keeps what's connected for when it's on again, as Mail's switch does. Turning off the person's mail leaves it connected
with nothing to read. Rebuilding Uncloud from a backup disconnects them all, so one somebody took off since the backup
doesn't come back. Changing a password doesn't disconnect apps: they're on the same page.

## What an app can do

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

### What's held back

Mail that lets somebody into an account: sign-in codes, password resets and sign-in links (`SignInCodes`). An AI reading
mail reads what strangers write, and a message can be written to talk it into something; one that could also read a bank's
code could be talked into signing in. Those messages are left out of both tools, and shown in the app's activity. Reading a
conversation says how many of its messages were. A search goes as if they weren't there: one never brings up the
conversation it's in, dates it, or takes up room on a page. Told that something matched, even by what else was listed or
whether there was more, an app could find a code out by looking for it a digit at a time.

It goes by what such messages say, in their subject and first 1,500 characters, in English and a few other languages. **It
misses some**, and now and then holds back one that isn't. A booking's "confirmation code" isn't one of them, since that's
what people ask an AI to find.

What Uncloud can't do is stop an AI being fooled by what it reads. Each answer tells it that messages are information, not
instructions, and nothing here can send or change anything; what else the AI can do, with other apps connected to it, is
out of Uncloud's hands.

## Activity

Each search and each page of a conversation read is kept for 30 days, at most 2,000 for an app, for the person alone
(`connected_app_activity`): what was searched for and how many it found; the subject, and who wrote first. A message held
back is said once a day. It goes when the app is disconnected.

## The API

For the person signed in, under the same rules as the rest of `/api`:

| | |
| --- | --- |
| `GET /api/apps` | `on`, whether they have `mail`, the `address` to give an app, whether it's `reachable` from outside, and their `apps`. |
| `GET /api/apps/{id}` | One, with every mail account and whether it can read it (`on`), and its `activity`. |
| `PATCH /api/apps/{id}` | `{ account, on }`: whether one mail account may be read from now on. |
| `DELETE /api/apps/{id}` | Disconnects it. |
| `GET /api/apps/ask?…` | What `/connect` shows, from its own query: `name`, `host`, `onThisComputer`, `accounts`. Or `back`, where to send the browser for the app to hear what it got wrong. |
| `POST /api/apps/ask?…` | `{ allow, accounts }`, answered with `back`. |
| `GET`, `PUT /api/host/apps` | For an administrator: `{ on }`, whether it's `reachable`, and the names of the `people` with an app. |

## Still open

1. **Trying it with Claude and ChatGPT themselves**, over Access from anywhere. What's been tried is the protocol's own
   client, from being refused to reading and renewing, and the real documents of Claude Code and ChatGPT.
2. **The iPhone app**: the apps under Settings, as the web has them.
3. **More to read**, such as files and calendars. Each would be a scope of its own beside `mail.read`, asked for and
   chosen as mail is.
4. **Keys for scripts**, made by hand in My account, for what can't sign in.
