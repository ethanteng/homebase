# Mail spike

Before Uncloud builds mail, this finds out whether it can do what the design needs with accounts people
already have: read them over IMAP, hear about new mail as it arrives, send as each account through that
provider's own server, and run Proton Mail Bridge on a host the way Uncloud runs its other helpers.

Nothing here is part of Uncloud. It uses [MailKit](https://github.com/jstedfast/MailKit) 5 (MIT), the
library Uncloud would use, so what works here works there. What the runs find goes into the design,
[`docs/mail.md`](../../docs/mail.md).

## Running it

It needs the .NET SDK, which `scripts/dotnet.sh` finds the same way it does for Uncloud:

```sh
./scripts/dotnet.sh run --project tools/mail-spike -- check --provider gmail --user you@gmail.com
```

It asks for the password, doesn't show it as you type, and doesn't keep it. Use an app password
(below), and revoke it when you're done.

| Command | What it does |
| --- | --- |
| `check` | Signs in, says which IMAP features the server has, lists the folders and how many messages each holds, reads the details of the newest 10, opens the newest whole, and signs in to the sending server without sending. For Gmail it estimates how long a first full copy would take, given Gmail's limit of 2,500 MB a day over IMAP. |
| `watch` | Waits on the inbox (`--folder`) for 10 minutes (`--minutes`) and says when each new message arrives, how long after it was sent, and whether the server said so (IDLE) or it was only found by asking, which it does every 2 minutes and at the end. It also gives the folder's count at the start and the end. Connects again if the server drops it, and counts how often that happens. |
| `send` | Asks first, then sends one short message, to yourself unless `--to` says otherwise. To yourself, it times the message arriving. Either way it looks in Sent for the copy the provider keeps, if it keeps one. |
| `sync` | Downloads the newest 100 messages (`--count`) from the inbox (`--folder`) exactly as stored, times it, and checks every one parses. The copies go in a private temporary folder and are deleted afterwards, unless `--keep`. |

`--folder all` means whichever folder is marked as holding all mail, such as Gmail's All Mail, which
is where Uncloud would read Gmail from.

`check`, `watch` and `sync` open folders read-only and fetch with `BODY.PEEK`, so nothing is marked as
read, moved or deleted. Output leaves out senders, subjects and folder names (other than one you
name with `--folder`), so it's safe to paste somewhere; `--show` puts them in. `--log <folder>` writes the IMAP and SMTP conversations with
passwords taken out, but with whatever mail was fetched still in them.

## Signing in, provider by provider

| `--provider` | Password to use | Notes |
| --- | --- | --- |
| `gmail` | An app password, from myaccount.google.com/apppasswords. Needs 2-Step Verification. | Spaces in it don't matter. |
| `icloud` | An app-specific password, from account.apple.com, Sign-In and Security. | |
| `yahoo` | An app password, from Account Security. | |
| `fastmail` | An app password, from Settings, Privacy & Security. | |
| `zoho` | Your Zoho password, or an application-specific password if you use two-factor authentication. | For an `@zoho.com` address. Turn on IMAP first, in Zoho Mail's Settings under Mail Accounts. Zoho's free plan reportedly has no IMAP. |
| `zoho-domain` | The same. | For an address on your own domain hosted by Zoho (`imappro.zoho.com`). In another region, set `MAIL_IMAP` and `MAIL_SMTP` to that region's hosts, such as `imappro.zoho.eu:993`. |
| `outlook` | None works: Outlook.com now takes only Microsoft's own sign-in. | A refusal is the expected result. This spike doesn't do that sign-in yet. |
| `proton` | The password Proton Mail Bridge shows for the account, not your Proton password. | Bridge has to be running on the same Mac. See below. |
| `custom` | Whatever the server wants. | Set `MAIL_IMAP=host:port` and `MAIL_SMTP=host:port`, plus `MAIL_IMAP_TLS` and `MAIL_SMTP_TLS` (`ssl` or `starttls`) if they're not 993 and 587. |

`MAIL_PASSWORD` skips the question, for repeated runs. `MAIL_IMAP` and `MAIL_SMTP` also override any
provider's servers.

## Proton

Proton's servers speak only Proton's own API. Proton Mail Bridge, which needs a paid Proton plan, runs
on a Mac and turns that into IMAP and SMTP on `127.0.0.1`, using a certificate it made itself. There
are two separate questions here.

**Does MailKit get on with Bridge?** With Bridge open on your own Mac and signed in, run the commands
with `--provider proton`. The first run stops at the certificate and prints its SHA-256. Run again
with `MAIL_CERT_SHA256=<that>` to accept it; this is only ever allowed for `127.0.0.1`. If Bridge
shows other ports than 1143 and 1025, set `MAIL_IMAP=127.0.0.1:<port>` and `MAIL_SMTP=127.0.0.1:<port>`.

**Can Bridge run on the host the way Uncloud would run it?** Uncloud runs as its own hidden account,
`_uncloud`, started by launchd, with nobody signed in. Bridge keeps its sign-in and the key to its copy
of your mail in a vault, encrypted with a key it keeps in the macOS Keychain. `_uncloud` has no
Keychain. Bridge's source says it then carries on with an unencrypted vault, instead of refusing to
start. [`bridge-host-check.sh`](bridge-host-check.sh) finds out what really happens. On the host,
with Bridge installed in `/Applications`, copy the script over and run:

```sh
sudo bash bridge-host-check.sh login    # in Bridge: login, then info (note its password and IMAP port), then exit
sudo bash bridge-host-check.sh serve    # starts Bridge from launchd as _uncloud, and says which ports it took
bash bridge-host-check.sh imap 1143     # signs in to it over IMAP; use the port serve printed
sudo bash bridge-host-check.sh clean    # stops it and deletes everything it made
```

`login` and `serve` end by saying whether the vault came out encrypted, and what Bridge's logs say
about the keychain. All of it lives in `/Library/Application Support/Uncloud/MailSpike` and one launchd
job, `life.uncloud.mailspike.bridge`, and `clean` takes both away. While Bridge runs, it keeps a
decrypted copy of your Proton mail in that folder, readable only by `_uncloud` and root.

## What to bring back

Paste the output of each of these. Without `--show` it names nobody but you.

1. `check` for each account: Gmail, Proton through Bridge, and any others.
2. `send` to yourself, for each: how long it took to arrive, and whether the provider kept a copy in Sent.
3. `watch --minutes 30` on Gmail (with `--folder all` too) and on Bridge, sending a message or two
   from another account in that time and letting it run its course: whether new mail shows up at
   once, whether the server said so or it had to be asked, and whether the connection drops.
4. `sync --count 200` on Gmail: how fast, and whether everything parses.
5. From the host: what `serve` and `report` printed, and whether `imap` signed in.

## How far it was tested

Every command was run against a fake IMAP and SMTP server on loopback that behaves like Bridge
(STARTTLS, its own certificate, IDLE, SPECIAL-USE, and a copy kept in Sent). That covered refusing and
then pinning the certificate, a wrong password, a server that isn't there, new mail arriving during
IDLE, sending and finding the copy in Sent, downloading and parsing, and the Gmail-only lines. It has
not yet been run against a real provider, and `bridge-host-check.sh` has only had its syntax checked
and its `imap` step's curl command tried on that fake server.
