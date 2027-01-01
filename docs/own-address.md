# An address of their own

A household's Uncloud at an address on a domain they've bought, such as `cloud.smithfamily.com`, beside the
`uncloud.tail1234.ts.net` one its tunnel has.

**Built, and not on yet.** The host, the tunnel, the web app and the relay are written and tested, and the relay is
running. Nobody is offered it until the relay's DNS has a place for them ([Turning it on](#turning-it-on)).

## Decisions

| | Decided |
| --- | --- |
| How it looks | Set up on the page, in **Settings → Access from anywhere** (1A of [the drawings](https://claude.ai/artifact/RveE9ZxgxRaT3pyxx5GkuE)). January 2027. |
| Who pays | Left for later, with how it's offered. Nothing here knows about plans or prices. January 2027. |
| What the record is | One CNAME, whose value is different for each home. |
| A bare domain | Can't be used: `smithfamily.com` itself can't have a CNAME, so the address has a word in front. |
| The password vault | Stays at its `ts.net` address. The relay carries one port, and Bitwarden's apps would all have to be told. |

## The shape of it

```text
browser ── cloud.smithfamily.com ──▶ the relay ──▶ uncloud.tail1234.ts.net:10000 ──▶ the tunnel ──▶ Uncloud
           │                          reads the name,                                 │
           │                          and nothing else                                │
           └──────────── encrypted all the way, with a certificate kept at home ──────┘
```

Tailscale's Funnel only answers to `ts.net` names, so something has to answer to the household's. The relay does. It
reads the name at the front of each connection, which is the one part that isn't encrypted, and passes the connection on
as it came. It has nobody's certificate, so it can't read what it carries, and neither can whoever runs it.

What it does learn is which addresses there are, which home each belongs to, and where visitors connect from. It writes
none of that down, except a home it couldn't reach.

### The record says where

`cloud.smithfamily.com` has a CNAME to `uncloud.tail1234.go.uncloud.life`, which is `uncloud.tail1234.ts.net`'s own name
under the relay's. So the relay keeps no list: it reads the record when somebody asks for the name, and goes by it for
five minutes. There's nothing to register, and nobody can claim an address somebody else has, since only whoever runs the
domain's DNS can say where it leads.

Both the relay and the tunnel ask the domain's own name servers. A nearby resolver would remember for up to an hour that
the record wasn't there, and go on saying so to somebody who has just added it.

If this Uncloud's `ts.net` name changes, the value does too. The address then counts as stopped, and Settings shows the new
record.

### The relay says who

The tunnel's port for the relay is open to the internet, as everything on Funnel is. So each connection from the relay
starts with a short greeting: the home it's for, the address asked for, and where the visitor is. It's signed with a key
only the relay has, and the tunnel knows the public half. Anything else on that port is turned away.

Without it anybody could claim to be anybody, and the sign-in throttle counts by where somebody is. It's signed rather
than being a shared password because every home hears it: one home could repeat a password to another. A greeting names
its home, so it's no use anywhere else.

### The home does the rest

Uncloud tells the running tunnel which address to carry, a line at a time on its standard input (`domain …`, `check`),
and hears how it's going (`uncloud-tunnel: domain=on …`). The tunnel isn't opened again for it, since whoever is asking is
likely here through it.

| The tunnel says | What it means | Settings shows |
| --- | --- | --- |
| `missing` | No record | The record to add, or that the address stopped |
| `different` | A record that leads somewhere else | The same, asking for it to be replaced |
| `starting` | The record is right, and the certificate is on its way | **Turning on** |
| `on` | Opened through the relay and back | Both addresses |
| `unreachable` | The record is right, but it doesn't open | That it's being tried again |

The certificate is from Let's Encrypt, got and renewed by the tunnel and kept in `tunnel/own-address/` beside its
identity. It's asked for only once the record is right, and less and less often if it's refused, since Let's Encrypt
allows five refusals an hour.

New links use the address while it's `on`, and the `ts.net` one when it isn't. The `ts.net` one always works, so nothing
sent before stops.

To Uncloud, whoever arrives by the address is somebody from outside, from the moment it's chosen: the first account can't
be made there, and they're counted by their own address when they sign in wrongly.

## Turning it on

The first two steps were done on January 1, 2027. In this order:

1. **Start the relay** on a server with ports 80 and 443 free, and nothing else on it. The smallest there is will do. What
   it costs is its traffic, which is everything that goes to and from homes by their own addresses.

   ```bash
   cd tools/uncloud-tunnel && GOOS=linux GOARCH=amd64 CGO_ENABLED=0 go build -trimpath -ldflags '-s -w' -o uncloud-relay ./cmd/uncloud-relay
   ```

   Put it at `/usr/local/bin/uncloud-relay`, and
   [`uncloud-relay.service`](../tools/uncloud-tunnel/cmd/uncloud-relay/uncloud-relay.service) in `/etc/systemd/system/`.
   Then `systemctl enable --now uncloud-relay`.
2. **Put its public key in the tunnel**: `uncloud-relay -key /var/lib/uncloud-relay/key -public` says it, and it goes in
   `relayKeys` in `tools/uncloud-tunnel/own.go`. Keep a copy of the key file somewhere safe. Every home goes by it, so a
   lost one takes a release to replace, and nobody's own address opens until they have it.
3. **Release it.** Until step 4, nobody sees anything.
4. **Add the DNS records**, which decide who's offered it:
   - one home: an A record for `uncloud.tail1234.go`, its own `ts.net` name without the end, leading to the server
   - everybody: an A record for `*.go`

   An AAAA record beside each if the server has IPv6. Not a CNAME, or homes' records lead past the name that says whose
   they are. An A record for `go` itself lets something watch the relay, at `http://go.uncloud.life/`.

To take it from one home while everybody has it, give that home's name a record of its own that leads to `0.0.0.0`. Settings stops offering it there within
an hour, and an address it already has stops opening.

To try another relay first, start Uncloud with `Homebase__OwnAddress__Relay` and `Homebase__OwnAddress__RelayKey`.

### If the relay stops

Homes' own addresses stop, and nothing else does. Uncloud notices within about five minutes and makes links with the
`ts.net` address until it's back. Links already sent to the own address wait for the relay. One server is enough to
begin with; a second would need the same key, and both addresses in DNS.

## Limits

2,000 connections at once in all, 400 to one home, and 100 from one visitor. A browser uses one or two.

At home, the port the relay comes in by takes 400 as well. Connections that haven't yet shown they're from the relay are
counted apart, and the oldest gives way to a new one, so nobody keeps the relay out by opening many and saying nothing.

## What was tried

An earlier, simpler version ran over the internet on January 1, 2027: the smallest DigitalOcean server in New York, a Mac
97 ms away in California, and a real Let's Encrypt certificate. Signing in, a 3 MB upload and download, and a shared link
all worked. Opening a page took about 0.8 seconds, against 0.4 directly. Big files were no slower.

This version has the same shape, with the signed greeting, the record and the tunnel's own half new. Its tests run a home
and the relay against each other on one computer, and it has read real records from real name servers. It hasn't yet been
through a real server and a real tunnel.
