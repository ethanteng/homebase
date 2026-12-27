# OpenClaw on Home

Somebody who runs [OpenClaw](https://openclaw.ai), an AI assistant that works on a computer of their own, can talk to it from
Uncloud's [Home](home.md). OpenClaw can be on any computer that can reach their Uncloud. That computer needs no public
address, no open port and no Tailscale: **it calls Uncloud, and Uncloud never calls it**.

The host keeps the conversation and passes it on ([`OpenClaw.cs`](../src/Homebase.Core/Home/OpenClaw.cs),
[`OpenClawEndpoints.cs`](../src/Homebase.Server/OpenClawEndpoints.cs)). OpenClaw's side is a plug-in, in
[`src/openclaw-plugin`](../src/openclaw-plugin), which adds Uncloud as one of its channels. The web app's side is
`HomeOpenClaw.tsx`, `ClawText.tsx` and `openClawApi.ts`, in `src/homebase-web/src`.

- [Connecting](#connecting)
- [Talking to it](#talking-to-it)
- [What it can do](#what-it-can-do)
- [Commands it asks about](#commands-it-asks-about)
- [Who can reach what](#who-can-reach-what)
- [When something's off](#when-somethings-off)
- [The API](#the-api)
- [Trying it out](#trying-it-out)
- [Still open](#still-open)

## Connecting

Open Uncloud over HTTPS, add the widget under **OpenClaw** to Home, and click **Connect**. A LAN-only setup needs a trusted
HTTPS proxy. Run the displayed commands on the computer OpenClaw is on:

```bash
curl -fsS --proto '=https' -o uncloud.tgz 'https://home.example/openclaw/uncloud.tgz' &&
openclaw plugins install --force ./uncloud.tgz &&
openclaw channels add --channel uncloud \
  --url 'https://home.example' --code 'K7PM-4XQD'
```

- The card changes to the conversation once it's connected. OpenClaw restarts its gateway by itself for a new plug-in, once
  it has finished anything it is doing, and that takes about 15 seconds. If its reloading is switched off, run `openclaw gateway restart`.
- The code works once, for ten minutes. OpenClaw makes its own key and trades the code for having that key accepted.
- **OpenClaw says the plug-in has a "suspicious code pattern"** as it's installed. It says so of any file that both reads
  a file and sends something, and this one does: it reads its own key and calls Uncloud with it. The code is short,
  isn't minified, and is there to read in `~/.openclaw/extensions/uncloud`.
- Each person connects one OpenClaw. Connecting another takes the first one's place.
- The setup uses the host's reachable HTTPS address when available. Otherwise it uses the browser's HTTPS address.

It was made for OpenClaw 2026.4.10. The plug-in comes from the host itself, so the two always match. After an update of
Uncloud that changes the plug-in, run the first two commands again: that is what `--force` is for.

**Disconnect** is under **⋯** at the side. It forgets the key, and the plug-in stops asking, and stops whatever it was in the middle of. The conversation stays, for if it's
connected again. To take the plug-in off that computer too, run `openclaw plugins uninstall uncloud`.

## Talking to it

| Size | Has |
| --- | --- |
| Large | The conversation, and a field to write in |
| Medium | The last thing said, and the field |

The arrows open all of it at the side, with the days and earlier messages.

- An answer appears as it's written. **Stop** takes Send's place until it's done.
- Messages are answered one at a time, in the order they were sent.
- A message sent while OpenClaw is away waits for up to an hour. Use **Cancel message** in the conversation to
  retract it while it waits. After an hour it says **Not sent**.
- **A message is handed over once and never again.** OpenClaw can change things, so if it's cut off in the middle, by either
  computer restarting, the message says so and it's up to its person whether to ask again.
- What OpenClaw sends by itself, such as a reminder, is in the conversation too. Nothing is sent to a phone about it.
- It's the same conversation in OpenClaw as any other direct one, so with OpenClaw's usual settings it goes on from what was
  said in its other channels.
- The newest 2,000 messages are kept. They're in the host's backups, but the key isn't: after a rebuild from a backup,
  OpenClaw has to be connected again.
- What it writes is shown as text. HTML in it isn't used, and a picture is a link, so that nothing is fetched just by being shown.

## What it can do

**Whatever OpenClaw can do on that computer, anybody signed in as you can ask it to do.** Before, that took being at that
computer or in one of its other channels. Uncloud adds no limits of its own to what it's asked: those are OpenClaw's.

Nobody else in the household can see the conversation or write in it, an administrator included.

## Commands it asks about

OpenClaw can be set to ask before it runs a command:

```bash
openclaw config set tools.exec.ask always
```

The card then shows the whole command with **Allow once** and **Don't allow**, and nothing is run until one is clicked. One
that isn't answered in time isn't run. If OpenClaw doesn't confirm a submitted decision, the card shows **Outcome unconfirmed**
until it receives the result.

**This doesn't cover a model that's a program with tools of its own.** With `claude-cli`, which is Claude Code, OpenClaw starts it
with `--permission-mode bypassPermissions`, and it runs commands itself without OpenClaw's `exec` ever being used. Setting
`tools.exec.ask` changes nothing there. What can be done instead:

- give `agents.defaults.cliBackends.claude-cli.args` a stricter `--permission-mode`. What isn't allowed is then refused rather
  than asked about, in all of OpenClaw's channels;
- use a model that OpenClaw calls itself, whose commands do go through `exec`.

OpenClaw only shows questions through a channel once its own device may handle approvals. If a question arrives as text that says to type
`/approve`, run `openclaw devices list` there and approve what's waiting. Typing it as a message works too.

## Who can reach what

- The key is 32 random bytes, made on OpenClaw's computer and kept there in `~/.openclaw/uncloud/link.json`, which only its user
  can read. The host keeps only a hash of it.
- It opens `/openclaw` and nothing else: no files, no mail, nothing of anybody else's.
- Whoever has it could read messages that are sent to OpenClaw from then on, and answer as OpenClaw. They couldn't read what was said before.
- The plug-in sends its key only to the HTTPS origin it was connected with and follows no redirects.
- Ten wrong codes in a minute from one address have to wait. A key can ask 600 times a minute.
- An account that's switched off is cut off at once, a request that's already waiting included.

## When something's off

| It says | Which means |
| --- | --- |
| Not connected since … | OpenClaw hasn't been in touch for 20 seconds. Look at `openclaw channels status` and `openclaw logs` there. |
| OpenClaw couldn't answer | Its model or a tool failed. Its log has why. |
| Cut off before it finished | OpenClaw or the host restarted in the middle. |
| Not sent | It waited an hour. |

The plug-in keeps trying while the host can't be reached, a little less often each time, up to every 30 seconds. One that's been disconnected
looks every ten minutes whether it's let in again.

## The API

For the person, signed in, as with the rest of `/api`:

| | |
| --- | --- |
| `GET /api/home/openclaw?since=&wait=` | `{ cursor, reset, link, messages, pending }`. With a reset, `messages` contains the latest 40 and `pending` can include older messages that can be stopped and older approvals awaiting a decision. Otherwise `messages` contains changes since the cursor and `wait` can hold the request for up to 30 seconds. `link` is `{ name, here, seenAt }` or `null`. |
| `GET /api/home/openclaw/before?number=` | The 40 messages before that one. |
| `POST /api/home/openclaw` | `{ id, text }`. The page makes up `id`, 32 hexadecimal digits, and sends the same one if it has to ask again. |
| `POST /api/home/openclaw/{id}/stop` | Stops the answer to that message, or takes it back if it's still waiting. |
| `POST /api/home/openclaw/{id}/decide` | `{ allow }`, for a command. |
| `POST /api/home/openclaw/code` | `{ code, expires, address }`. The last code stops working. |
| `DELETE /api/home/openclaw` | Disconnects. |

A message is `{ number, id, kind, text, at, state, folder, doing }`:

| Kind | Its states |
| --- | --- |
| `mine` | `waiting`, `working`, `stopping`, `done`, `stopped`, `failed`, `interrupted`, `unsent` |
| `reply` | `writing`, `done`, `cut` |
| `ask` | `waiting`, `allowing`, `denying`, `allowed`, `denied`, `expired`, `unconfirmed` |

For OpenClaw, with its key as `Authorization: Bearer`. The first two need none:

| | |
| --- | --- |
| `GET /openclaw/uncloud.tgz` | The plug-in |
| `POST /openclaw/connect` | `{ code, key, name, version }` |
| `GET /openclaw/next?run=&seen=&wait=` | Everything there is to do: `{ seen, messages, stops, decisions }`. It's all of it each time and not what's new, so an answer that went missing loses nothing. A new `run` says OpenClaw has restarted. |
| `POST /openclaw/take` | `{ run, id }`. Gives a message's text, once. |
| `POST /openclaw/say` | `{ run, id, to, text, doing, done }`, all of a reply so far. Without `to` it's something OpenClaw says by itself. |
| `POST /openclaw/finish` | `{ run, id, how }`: `done`, `stopped` or `failed` |
| `POST /openclaw/ask`, `/settle` | A command to ask about, and what came of it |

A refusal from Uncloud has `uncloud: true` in it. The plug-in gives up only for those, and never for an error page from a tunnel or a
proxy in between.

## Trying it out

`tests/Homebase.Tests/OpenClawTests.cs` has the host's side, `src/homebase-web/src/openclaw.test.tsx` the widget's, and the
plug-in's own tests run with:

```bash
node --test src/openclaw-plugin/test/*.mjs
```

They don't start OpenClaw. To try all of it, run OpenClaw with `HOME` set to an empty folder and connect that to a host on the same
computer.

## Still open

- **Files and pictures**, either way. One that OpenClaw sends is only mentioned.
- **The iPhone app** has no Home, and so none of this.
- **Several OpenClaws**, or several of its agents, for one person.
