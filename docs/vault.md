# Uncloud's password vault

A password manager for the household, kept on the host. Everybody uses Bitwarden's own free apps
and browser extensions, pointed at their Uncloud instead of at Bitwarden's servers. Underneath is
[Vaultwarden](https://github.com/dani-garcia/vaultwarden), an independent server that speaks
Bitwarden's protocol, carried with the app and run by the host like Syncthing. It's what lets a
household leave LastPass, 1Password or the browser's own password list without moving its passwords
onto somebody else's computer.

This document is the design; the phases at the end say how much is built. The Mac app carries
Vaultwarden and its web vault, signed and with their notices. An administrator turns the vault on
in **Settings** and gives each person Passwords under **People**, and everybody it's on for has a
**Passwords** page that says how to start. What it
says about building, signing and serving Vaultwarden comes from a spike (December 2026):
`scripts/build-vaultwarden.sh`, which builds and checks Vaultwarden for both kinds of Mac, and the
tunnel's `-vault` listener, which was run for real over Funnel in front of it. The figures quoted
are from those runs. What is still open is listed at the end.

## Decisions

| | Decided |
| --- | --- |
| Server | Vaultwarden, unmodified, built from source by Uncloud and carried in the app. |
| Apps | Bitwarden's own, unchanged. Uncloud ships no password app of its own. |
| Where it's reached | Port 8443 of the tunnel's address: the same name as Uncloud, but an origin of its own. Only through the bundled tunnel, at first. |
| Accounts | One per person who wants one, made by invitation from **People**. Each signs in with an email address and a master password that Uncloud never sees. |
| Forgotten master passwords | Emergency access with takeover: each person names somebody they trust, who can set a new master password for them after a wait the person chose. Not account recovery, which Vaultwarden offers only with mail ([below](#the-household-organization)). |
| Vaultwarden's admin page | Uncloud's alone. Its token is random, kept sealed with `host.key`, and the tunnel refuses `/admin` from outside. |
| Mail | None. Vaultwarden runs without SMTP; nothing is ever emailed. |
| Signing up | Off. An invitation from Uncloud is the only way in. |
| Backup | The vault's data goes into every nightly backup, and comes back with the host. |
| Off by default | An administrator turns it on in **Settings**. |

## The shape of it

```text
Bitwarden apps, extensions ──https──▶ Funnel :8443 ──┐
                                                     ├──▶ uncloud-tunnel ──▶ 127.0.0.1:<vault port>   Vaultwarden
browsers on Uncloud        ──https──▶ Funnel :443  ──┘                  └──▶ 127.0.0.1:5210           Uncloud
                                                                                       │
                                       Uncloud ──(admin API, loopback only)────────────┘ invites, turns off, deletes
```

One host, two programs, one tunnel:

- **Vaultwarden** holds the vaults. Every item in them is encrypted on people's own devices, with a
  key made from their master password, before it reaches the host. The host keeps what it's given and
  can't read it.
- **Uncloud** starts and stops Vaultwarden, tells it who may have an account, and puts it in the
  backup. It never holds anybody's master password or vault key, and can't sign anybody in.
- **The tunnel** carries both from the internet, on two ports of one name.

## What Uncloud runs

Vaultwarden is a helper like Syncthing: one process, run by the server under the same account
(`_uncloud` on a host the app set up), on a loopback port of its own, started with the host and
stopped with it. If it stops by itself it's started again after five seconds, waiting longer each
time it stops again soon after, up to five minutes, as `SyncthingProcess` does. **Settings** says
when it's down.

Its data is `vault/` in the preference directory, beside `homebase.db` and `syncthing/`, `0700`
like the rest. The program is `Contents/MacOS/vaultwarden`; the web vault it serves is
`Contents/Resources/web-vault` (see [Building and shipping it](#building-and-shipping-it)).

Everything is set in its environment. Uncloud never writes the `config.json` that Vaultwarden's
admin page saves, which would override all of this; if one appears, Uncloud refuses to start the
vault and says why.

| Setting | Value | Why |
| --- | --- | --- |
| `ROCKET_ADDRESS`, `ROCKET_PORT` | `127.0.0.1`, a free port | Nothing but the tunnel and Uncloud reaches it. |
| `DATA_FOLDER` | `<preferences>/vault` | |
| `WEB_VAULT_FOLDER` | the app's `web-vault` | |
| `DOMAIN` | `https://<name>:8443` | The address the tunnel announces (`vault=`). Vaultwarden builds links from it. A host whose name changes restarts the vault. Until the tunnel says, `http://localhost:<port>`: the web vault refuses a server it reaches over plain HTTP ("Insecure URL not allowed"), and since 2026.10.1 at least that includes localhost, so nobody can use it until the tunnel does. |
| `IP_HEADER` | `X-Forwarded-For` | Where the tunnel puts the client's address, which Vaultwarden throttles sign-ins by (10 tries, then one a minute, by default). Nothing sets the default, `X-Real-IP`, so Vaultwarden would fall back to the connection's address, which is the tunnel's, and count everybody as one. |
| `SIGNUPS_ALLOWED` | `false` | Nobody makes an account Uncloud didn't invite. |
| `INVITATIONS_ALLOWED` | `false` | Vaultwarden's own invitations are off too. Uncloud invites people first; an organization can still add people who already have an account. It also shuts a side door: naming an emergency contact who has no account would otherwise invite them, mail or no mail. |
| `ADMIN_TOKEN` | an Argon2 hash of a random token | Uncloud keeps the token sealed with `host.key`, as it does connector tokens, and uses it over loopback. |
| `ORG_CREATION_USERS` | the addresses of administrators here who have Passwords, or `none` | So the household's organization is made by somebody who looks after it, not one per person. Vaultwarden reads it only as it starts, so it's started again when the list changes: somebody becoming an administrator, or an administrator getting Passwords, which is rare. It compares each address as given with the account's in lower case, so they're given in lower case. |
| `PASSWORD_HINTS_ALLOWED` | `false` | Without mail, a hint is either never seen or shown to anybody who types the address. |
| `SIGNUPS_VERIFY` | `false` | There's no mail to verify an address with. |
| `EMERGENCY_ACCESS_ALLOWED` | `true` | A second way back into a vault (below). |
| `ENV_FILE` | `/dev/null` | Vaultwarden would also read a `.env` in its working directory, its own folder. One named here has to exist or it won't start, so it's a file that's always empty. |

Nothing else Uncloud was started with reaches it: every `Homebase__…` variable, the backup's
credentials among them, is taken out of Vaultwarden's environment.

The spike's run used these. The Apple silicon build used about 20 MB of memory with nobody signed in.

## Reaching it

### Port 8443 of the same name

The tunnel already holds a name, a certificate and Funnel's permission for this host. With `-vault`
it opens a second Funnel listener on port 8443 of that name: one of the three ports Funnel opens
(443, 8443 and 10000), and one that people's networks generally let through. Nothing new is asked of
anybody, and nothing changes for Uncloud on 443. It announces `vault=https://<name>:8443`, a line
Uncloud's current patterns ignore, and a test holds that they always will. A vault that can't be
opened is noted and left closed; it never takes Uncloud's own address down with it. Like 443, it
carries only requests that ask for the tunnel's own name, and answers 421 to anything else
([ethanteng/homebase#162](https://github.com/ethanteng/homebase/pull/162)).

The spike ran this for real. From the internet, with a Let's Encrypt certificate for the name:
`/alive` answered in about a third of a second, and the web vault and API both worked.
Bitwarden's apps keep a WebSocket open at `/notifications/hub` to hear about changes made on another
device, and one opened through Funnel came back `101 Switching Protocols`.

### Why not under Uncloud's own address

Putting the vault at `https://<name>/vault` would need no second port, but:

- Uncloud's API refuses requests without its own header, from any origin but its own, with a
  content security policy written for its own pages. Bitwarden's apps would meet all three.
- Pages on one origin can read each other's storage. A fault in either would reach the other: an
  unlocked vault, or an Uncloud session.

A port of its own is an origin of its own. The two are still the same *site*, since ports don't
count for that, so Uncloud's session cookie rides along on requests a page on 8443 makes to 443. It's
`HttpOnly`, though. Uncloud refuses anything that changes state unless its `Origin` is Uncloud's own,
host and port, and it carries Uncloud's own header. Nothing Uncloud answers can be read across origins.

### The client's address

Funnel brings each connection in through one of Tailscale's relays. Before
[ethanteng/homebase#162](https://github.com/ethanteng/homebase/pull/162), the tunnel passed the
relay's address on as the client's, so everybody arriving through one relay shared one sign-in
throttle: Uncloud's and, here, the vault's. The spike found this: failed sign-ins over Funnel were
logged from `fd7a:115c:a1e0::/48`, Tailscale's own range. Built with the fix, the same sign-ins were
logged from the caller's own network. The vault depends on it.

### The admin page

Vaultwarden serves its admin page at `/admin`, behind the token. The tunnel will refuse `/admin` on
port 8443, so the page and its API are only reachable from the host itself, which is where Uncloud
calls them from. (Not in the spike yet.)

### Only through the tunnel, at first

Bitwarden's apps and its web vault need HTTPS: the web vault does its encryption with the browser's
WebCrypto, which browsers only allow on a secure page. At home, with no tunnel, that's only true at
the host itself (`http://127.0.0.1` counts as secure). So the vault needs **Access from anywhere**
on, and **Settings** says so when it isn't. Funnel's bandwidth limit doesn't matter here: a vault is
kilobytes, and only attachments are large.

A host behind somebody's own reverse proxy and certificate
([Reaching the host](technical.md#reaching-the-host)) could carry the vault the same way on a second
name or port. That's later. So are the `tailscale`
and `cloudflare` providers: `tailscale funnel` can serve 8443 too, but a Cloudflare tunnel would need
a second hostname.

## People and accounts

### Why there are two sign-ins

A Bitwarden account is an email address and a master password. The master password never leaves
the person's device. Their device stretches it into the key that opens the vault, and sends the server
only a hash derived from it to sign in with. That's the point of it, and it means:

- Uncloud can't sign anybody in to their vault, or make their account for them. Making one needs
  the master password, on their device.
- A forgotten master password can't be reset the way Uncloud resets a password under **People**.
  Without the recovery below, the vault is gone.

Vaultwarden does single sign-on (OIDC), and Uncloud could be the provider. But Vaultwarden
still needs the master password to open the vault, so it would save typing an email address and no
more. Not now.

### Invitations

Uncloud has usernames and no email addresses. The address someone uses for their vault is just the
name they sign in with; nothing is ever sent to it, so any address they recognise will do.

1. An administrator turns on **Passwords** for a person under **People** and enters that person's
   email address. (Or the person asks for it themselves, from **Passwords**, and an administrator
   approves it.)
2. Uncloud calls `POST /admin/invite` with the address. With no mail set up, Vaultwarden notes the
   invitation instead of sending it.
3. The person creates their account with that address in the web vault, choosing their master
   password there. With sign-ups off, the web vault's sign-in page doesn't offer to make one, but
   its own page (`/#/signup`) still does, so **Passwords** links straight to it. Vaultwarden's
   source is explicit that an invitation from its admin is let in "regardless of other signup
   restrictions", so `SIGNUPS_ALLOWED=false` doesn't stop them.

Uncloud keeps which address is whose in `homebase.db` (`vault_accounts`: Vaultwarden's id, which it
gives the account as it's invited; the Uncloud account; the address; and when Passwords was turned
off for them, if it was), and reads `GET /admin/users` to show who has finished. An address already
in the vault becomes the person's, unless it's somebody else's here: an invitation from **Settings**
before **People** could make one, or the vault of somebody deleted, who may have been them.

Asking for Passwords from the **Passwords** page, for an administrator to approve, isn't built:
somebody without it is told who to ask.

### Turning people off

Whatever happens to a person in Uncloud happens to their vault:

| In Uncloud | In the vault |
| --- | --- |
| Signed out for good, or turned off | `POST /admin/users/<id>/disable`: signed out everywhere, and can't sign in. Vaultwarden's disable resets the account's security stamp and forgets its devices, so a separate `/deauth` isn't needed. |
| Turned back on | `/enable`. |
| Deleted | Asked separately: their vault is deleted with them (`/delete`) only if the administrator says so. Otherwise it's turned off and kept as nobody's (`user_id` goes null), for an administrator to delete or turn on again from **Settings**. Items they shared with the household stay in the organization. |
| **Passwords** turned off for them | `/disable`. Deleting their vault is a separate button, offered once it's off, which asks twice. |

Vaultwarden won't delete the only confirmed owner of an organization, so Uncloud refuses that first,
before taking anybody's computers off Syncthing, and says to make somebody else an owner.

Each of these is written down in `vault_accounts` first, then made so in the vault: at once if it's
running, as soon as it next answers if not, and every ten minutes besides, in case it was changed on
Vaultwarden's own admin page (`VaultPeople`). An account gone from the vault is followed to another
at the same address that nobody else has, or forgotten. Accounts that are nobody's here are left as
they are.

### The household organization

Shared logins (the Wi-Fi, the streaming services, a LastPass shared folder) belong in a
Bitwarden **organization**: one for the household, with a collection for each set of shared things.
Its keys are made on a device, like everything else, so Uncloud can't create it. **Passwords** walks
an administrator through it in the web vault instead, and `ORG_CREATION_USERS` keeps making one to
administrators. With no mail, somebody added to it who already has an account is accepted at once;
an administrator then **confirms** them, which is the step that hands them the organization's key,
and **Passwords** says who's waiting for that. It reads that from `GET /admin/users`: each account's
`organizationsNew` lists the organizations it has accepted, with `status` 1 until it's confirmed
and 2 after.

That administrator then turns on **Master password requirements**, so nobody picks one an attacker
could guess offline from a stolen backup.

**Account recovery isn't available.** The design first had the organization's account recovery
policy as the answer to "I forgot my master password": each member enrolls, giving the
organization a copy of their vault key, and an owner can set a new master password for them.
Vaultwarden offers it only with mail on (still so in 1.38.0). Without, it tells the web vault the organization
can't use it (`useResetPassword` is false), treats the automatic enrollment policy as off, and
refuses a reset outright ("Password reset is not supported on an email-disabled instance").

**Emergency access** is the way back in instead, and works without mail: one person names another
who has an account, with **Takeover** access and a wait of their choosing. If they forget their
master password, the other asks for access; once the wait is over, Vaultwarden grants it on its
own, and they can set a new master password for them. The person can refuse while it waits from any
device still signed in. A takeover takes them out of every organization they don't own, so they're
added to the household's again and confirmed. **Passwords** asks everybody to set it up, with a link
to the web vault's page for it. Uncloud can't see who has: Vaultwarden's admin API doesn't say.

Mail could still come later: Uncloud could be Vaultwarden's mail server on loopback, keeping what
it's sent for each person to read on their **Passwords** page. That would bring account recovery,
and with it changes to how invitations work, since with mail on they're links sent by mail.

## Keeping it safe

### What's in `vault/`

| | Back up? |
| --- | --- |
| `db.sqlite3` (with `-wal` and `-shm`) | Yes. Everybody's encrypted items, accounts, organizations. |
| `rsa_key.pem` | Yes. It signs sessions. Losing it only signs everybody out, but it's tiny. |
| `attachments/` | Yes. Encrypted files attached to items. |
| `sends/` | Yes. Encrypted things shared by link, which expire. |
| `icon_cache/`, `tmp/` | No. Rebuilt as needed. |

The database is copied with SQLite's online backup, as `homebase.db` already is, into the staging
area under `backup/host`, beside `homebase.db` and `host.key`. `HostRebuild` puts `vault/` back with
them, before the vault is started.

A backup of the vault is safe to keep offsite. It holds every item encrypted with keys that only
people's master passwords open. What it does give away: everybody's email addresses, how many items
each has and how big they are, who's in the organization, and the master password hashes. Those are
stretched on the device and again on the server, but are still something to guess against. Hence
the master password requirements.

### No backup, one copy

A household moving its passwords here is moving the thing it can least afford to lose onto one
drive. Turning **Passwords** on with no backup set up says so plainly, and **Passwords** keeps saying
it. While Uncloud Backup is a trial, it also points people at Bitwarden's own **Export vault**, in
its encrypted JSON format, kept somewhere else.

### When the host is down

Bitwarden's apps keep an encrypted copy of the vault, and unlock and fill passwords from it without
the server. While the host is asleep, unplugged or waiting for somebody to unlock FileVault after a
restart:

- Everything already in the vault can be read and filled on devices that have used it.
- Nothing new can be saved, nothing syncs, and nobody can sign in on a new device.

That's the same as Uncloud's files, and the same answers apply
([What isn't ready yet](../README.md#what-isnt-ready-yet)).

## Building and shipping it

### Building

Vaultwarden publishes Docker images, and nothing for Macs. So `scripts/build-vaultwarden.sh` builds it
from source with `cargo`, as `build-tunnel.sh` builds the tunnel with Go. It follows
`fetch-syncthing.sh` in everything else:

- **Pinned.** The release (1.38.0), and the commit its tag pointed at (`d9c15a57`). A tag that has
  moved is refused. The Rust release is the one Vaultwarden pins in its `rust-toolchain.toml`
  (1.100.1), fetched by `rustup`. The web vault is the version Vaultwarden's own images carry
  (`docker/DockerSettings.yaml`: v2026.11.5), with its archive's SHA-256. That was taken after
  checking the archive's signature against the Vaultwarden Security key
  (`13BB 3A34 C9E3 8025 8CE4 3D59 5CB1 50B3 1F64 26BC`, security@vaultwarden.org on
  keys.openpgp.org) and the release's own `sha256sums.txt`.
- **Self-contained.** Feature `sqlite`: SQLite compiled in. So is its cryptography, AWS-LC, which took
  OpenSSL's place in 1.38.0. The script refuses a binary that links anything outside `/usr/lib` and
  `/System/Library`. Built for macOS 12, the app's `LSMinimumSystemVersion`.
- **Smaller.** The web vault's source maps are deleted: 91 of its 193 MB, read only by a browser's
  developer tools.

On an M4 Pro, from nothing, both at once: about **6 minutes**, the Intel one cross-compiled, both
with link-time optimisation on everything. CI's Macs will be slower, and building on every push would
be wasted, so CI keeps what it built for each target (`actions/cache`), keyed on
`build-vaultwarden.sh` itself, and only builds again when that changes.

### Packaging

| | Apple silicon | Intel |
| --- | --- | --- |
| `vaultwarden` | 39.7 MB | 43.6 MB |
| `web-vault/` | 103 MB, 273 files | the same |
| The disk image, compressed (measured with 1.37.5) | 99 MB, against 72 MB without it | 109 MB, against 79 MB |

`package-macos-app.sh` signs every file in `Contents/MacOS` one at a time, since codesign counts them
all as code. The web vault goes in `Contents/Resources`, which the bundle's signature seals as a
whole, so its 273 files aren't 273 signatures.

The spike signed both binaries with the Developer ID, the hardened runtime and a secure timestamp,
and **no entitlements at all**. Both passed `codesign --verify --strict`, and both ran: the Intel
one under Rosetta. **Notarization isn't proven yet**: only CI has the notary key. The first CI run
on the branch settles it, started by hand, as changes to signing are tried.

### Notices

Vaultwarden links 417 crates, each with a licence to carry. The Go helpers' notices are kept by
`scripts/go-notices.sh`, from the modules Go records inside each binary, and the build fails when
what's linked and what's listed disagree. A Rust binary records nothing of the kind, so
`build-vaultwarden.sh` writes it down beside each build instead, in `vaultwarden.crates`: Vaultwarden's
lockfile as Cargo resolves it for that target and those features, leaving out procedural macros and
build tools, but keeping a build script's `*-src` crate, which is how a crate can compile C source in.
`scripts/cargo-notices.sh` writes `THIRD_PARTY_VAULTWARDEN.txt` from that, for both targets:

- Vaultwarden's own licence, and the web vault's two, with the notices its bundled JavaScript
  carries (`*.LICENSE.txt`).
- Rust's licence, from the release that built it.
- Every licence, notice, copyright and patents file each crate publishes, nested ones included,
  such as AWS-LC's inside `aws-lc-sys`. A text that's the same word for word is given once,
  under every crate that carries it, which keeps the file to 1.1 MB. Not SQLCipher's, whose
  source `libsqlite3-sys` carries only for a feature Vaultwarden doesn't use; and SQLite, which is
  in the public domain with no licence file, is given in its own words.
- The twelve crates that publish no file, with the licence they declare and their authors, and
  that licence's standard text from SPDX's licence list (pinned in the script).

`publish-macos.sh` runs `cargo-notices.sh --check` on what it puts in the app, as it does
`go-notices.sh` for the rest.

### Updates

Vaultwarden releases most months, and Bitwarden's apps now and then want a newer server than the one
running. The weekly **Upgrades waiting** issue says when there's a newer one, and whether its notes
mention security ([technical.md](technical.md#keeping-up-with-upgrades)). Moving the pin is a reviewed change to `build-vaultwarden.sh`: the release, its commit, and
the web vault's version and SHA-256 from that release's `DockerSettings.yaml`. Vaultwarden's
security advisories ship within days, through the Mac app's update notice like anything else.

After moving it, open a vault made with the version before, make a new account, and share a login
between the two. Then follow the links **Passwords** makes into the web vault, whose pages do move.
The tests stand in for Vaultwarden, so they notice none of this.

Vaultwarden migrates its database forwards when it starts, and never back. An older one starts on a
newer database without a word (1.37.5 does on 1.38.0's), so an Uncloud put back to an earlier version
would run one on data it doesn't know. Refusing to is still to build.

1.38.0 makes new accounts with Bitwarden's V2 encryption. Those can't be opened in Bitwarden's apps
older than 2026.10.1 (2026.10.2 on the desktop). Accounts made before stay as they are, and the two
kinds share an organization. Bitwarden's apps from 2026.12.0 on need 1.38.0.

### Linux hosts

The script builds for macOS only. A Linux host builds Vaultwarden the same way, for its own
target, later.

## Licences and names

Vaultwarden is **AGPL-3.0**. The web vault is **GPL-3.0**: Bitwarden's own client code, built by
Vaultwarden's maintainers without the parts under Bitwarden's commercial licence. They're the first
strong copyleft in an Uncloud that's otherwise proprietary (Syncthing is MPL-2.0, restic BSD, the
tunnel BSD).

They stay separate programs, unmodified, which Uncloud runs and talks to over HTTP. That's
aggregation, not a combined work. What Uncloud owes is their licences, in `THIRD_PARTY_*`, and their
source: a link to the exact tags, and to `build-vaultwarden.sh`, which rebuilds what shipped. The
AGPL's extra duty, to offer source to everybody using it over a network, applies to versions
somebody has modified, and Uncloud doesn't modify them. **This wants a lawyer's read before it's
sold.**

"Bitwarden" is Bitwarden, Inc.'s name. The feature is **Passwords**. Uncloud says it "works with
the Bitwarden apps", which is true and is all it says. Vaultwarden is nothing to do with Bitwarden,
Inc., and help with Uncloud's vault comes from Uncloud, not from them.

## What people see

- **Settings** (administrators): **Passwords**, off. On, it warns while **Access from anywhere** is
  off, reminds about the backup, shows the vault's address and whether it's running, and lists
  every account in it and whose it is. Accounts that are nobody's here can be taken back or turned
  off, turned on again, or, once off, deleted.
- **People**: a **Passwords** column while the vault is on, saying whether each person's is on, or
  invited and not made yet. Choosing somebody opens their details, with their vault address and a
  **Passwords** switch: turning it on asks for the address; off keeps their vault; **Delete vault**
  is offered once it's off, and asks twice. Deleting a person asks separately whether their vault
  goes too.
- **Passwords**, in the sidebar, for everybody it's on for, and for administrators while the vault
  is on:
  - the server address, to type into Bitwarden's apps as a **self-hosted** server
  - the email address they were given, and how to make the account with it
  - links to the apps and extensions
  - setting up emergency access, for a forgotten master password
  - bringing passwords in from LastPass and elsewhere
  - and, for an administrator, setting up the household organization, and who's waiting to be
    confirmed into it
- **Help**: a section in the README and in [`landing/help-topics/passwords.html`](../landing/help-topics/passwords.html), and the
  Bitwarden apps' own help for the rest.

## Moving from LastPass

Uncloud builds nothing for this: Bitwarden's importer does it, under **Import data** in the web
vault or the desktop app. It reads LastPass directly, or from LastPass's CSV export, and the same
for 1Password, Chrome and the rest. What it leaves behind:

- Attachments, which LastPass doesn't export.
- Shared folders, which arrive as ordinary folders. Move what should be shared into the household
  organization's collections.

A CSV export is every password in plain text, so **Passwords** says to delete it once it's in. The
household's LastPass account is worth keeping until everybody has checked their vault, and no longer.

## Still open

- **Push to phones.** Bitwarden's phone apps hear about changes through Bitwarden's push relay,
  which a server joins with an installation id and key requested at bitwarden.com/host. Without
  it, phones catch up when opened or pulled down; desktops and extensions use the WebSocket, which
  works. Each household asking Bitwarden for its own is a step nobody will take; Uncloud asking on
  their behalf needs Bitwarden's terms read. Off until then.
- **Website icons.** By default the host fetches each saved site's icon from the site itself, so
  every site in anybody's vault sees a request from the house (`ICON_SERVICE=internal`). The
  alternatives are no icons (`DISABLE_ICON_DOWNLOAD`), or asking a service, which would then know
  the whole list. Leaning towards fetching them directly: each site learns only that somebody at
  this address has an account with it, which it mostly knows already.
- **Mail.** Account recovery needs it ([The household organization](#the-household-organization)).
- **A person with no email address.** Bitwarden wants something shaped like one. An address made up
  by Uncloud (`<username>@<host name>`) would work, but invites confusion with a real one.
- **CI.** How long a cold build of Vaultwarden takes on GitHub's Macs. CI installs `rustup` with
  Homebrew if the image doesn't carry it.
- **Price.** Included, or part of an add-on.
- **The lawyer.** Above.

## Phases

1. **The relay fix.** Uncloud's and the vault's throttles both need the client's real address,
   and only the tunnel's own name may be asked for through it
   ([ethanteng/homebase#162](https://github.com/ethanteng/homebase/pull/162), merged December 2026).
2. **Carried, not run.** `build-vaultwarden.sh` in `publish-macos.sh`; the CI cache; the notices;
   the web vault in `Resources`; a notarized app with the vault inside. Nothing starts it. Built,
   and both apps packaged and checked on a Mac, signed ad hoc. That a notarized app passes is shown
   only by CI's first signed run.
3. **Running, for administrators.** Supervision; `vault/` and its settings; `-vault` passed to the
   tunnel and `vault=` read back; `/admin` refused outside; backup and rebuild; **Settings**. Enough
   for one household to move its own passwords, ours first. Built, with addresses invited from
   **Settings** until **People** does it. Turning the vault on or off opens the tunnel again, a few
   seconds without the way in from outside. Run end to end on a Mac (December 2026): the real
   Vaultwarden, started by Uncloud, took the Argon2 hash of its token; inviting, refusing the same
   address twice and taking an invitation back worked through **Settings**; and over a real Funnel
   the vault answered on 8443 with its public address, `/admin` was refused however it was written,
   and a request through the tunnel for `127.0.0.1` was refused.
4. **For everybody.** Invitations and turning people off under **People**; the **Passwords** page;
   the organization walk-through; help. Built. Building it found that Vaultwarden offers account
   recovery only with mail, so a forgotten master password is answered with emergency access
   instead. Asking for Passwords from the **Passwords** page isn't built.
5. **Later.** Push to phones, the vault without the tunnel, other tunnel providers, Linux hosts.
