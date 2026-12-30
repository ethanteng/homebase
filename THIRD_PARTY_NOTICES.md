# Third-party notices — Uncloud

Uncloud's original code is proprietary (see LICENSE). Third-party components retain
their original copyrights and licenses. This notice grants no rights in trademarks.

## Bundled Syncthing

The packaging script downloads unmodified Syncthing **v2.2.0**, licensed under
**MPL-2.0**, as a separate executable. Source code for that exact version is
available under MPL-2.0 at https://github.com/syncthing/syncthing/tree/v2.2.0
and https://github.com/syncthing/syncthing/archive/refs/tags/v2.2.0.tar.gz.
Recipients may obtain and modify that source under the MPL. The upstream license
is reproduced in THIRD_PARTY_LICENSES.txt, and fetch-syncthing.sh also retains
syncthing-LICENSE.txt alongside the binary. Any future modifications to covered
files must be made available under MPL-2.0. Verify corresponding source availability
for each release. The binary also links Go's standard library and runtime and 62
third-party Go modules (one replaced by a fork, whose licence is the one taken),
among them Apache-2.0 modules whose NOTICE files must accompany it.
THIRD_PARTY_SYNCTHING.txt lists every one and reproduces its license, notice and
patents files, as described for restic below.

The Linux command (scripts/package-linux.sh) carries the same Syncthing for linux, the .NET
packages its libraries use and the self-contained .NET runtime, and none of the other programs
below. Its licenses folder has this file, THIRD_PARTY_LICENSES.txt, THIRD_PARTY_SYNCTHING.txt
and the NuGet inventory.

## Bundled restic

The packaging script downloads unmodified restic **0.20.0**, Copyright (c) 2014,
Alexander Neumann, licensed under **BSD-2-Clause**, as a separate executable. Source
for that exact version is at https://github.com/restic/restic/tree/v0.20.0. The
upstream license is reproduced in THIRD_PARTY_LICENSES.txt, and fetch-restic.sh also
retains restic-LICENSE.txt alongside the binary. The binary also links Go's standard
library and runtime and 87 third-party Go modules under their own licenses, among
them Apache-2.0 modules such as minio-go whose NOTICE files must accompany it.
THIRD_PARTY_RESTIC.txt lists every module linked into the bundled binaries, as Go
records them in each binary's build info (the same for darwin and linux on arm64
and amd64), and reproduces every license, notice and patents file from each
module's exact-version source, plus Go's own. scripts/go-notices.sh generates it,
and the same files for Syncthing and the tunnel. publish-macos.sh refuses to put
a binary in the app that links anything its file doesn't cover, and CI checks the
same on what it fetches and builds.

## Bundled Vaultwarden and web vault

The Mac app carries unmodified Vaultwarden **1.38.0**, licensed under **AGPL-3.0-only**,
as a separate executable that Uncloud runs and talks to over HTTP.
scripts/build-vaultwarden.sh builds it from the exact source at
https://github.com/dani-garcia/vaultwarden/tree/d9c15a57f626348db121e48341e2a4c6b56b5547
(the 1.38.0 tag), and that script is how to rebuild what shipped. Its license is
reproduced in THIRD_PARTY_VAULTWARDEN.txt and kept beside the binary as
vaultwarden-LICENSE.txt.

Beside it is the web vault **v2026.11.5** it serves: Bitwarden's web client, licensed
under **GPL-3.0**, unmodified as Vaultwarden's maintainers build it, as the open-source
edition without any code under the Bitwarden License. Its source is
https://github.com/bitwarden/clients/tree/web-v2026.11.5, with the changes in
https://github.com/dani-garcia/bw_web_builds/tree/v2026.11.5. Both licenses, and the
notices its bundled JavaScript carries, are in THIRD_PARTY_VAULTWARDEN.txt.

Vaultwarden links Rust 1.100.1's standard library and 417 third-party crates, among them
AWS-LC (Apache-2.0 or ISC, with parts under MIT and BSD licenses), compiled in by
aws-lc-sys, and SQLite, public domain, compiled in by libsqlite3-sys.
THIRD_PARTY_VAULTWARDEN.txt lists every crate linked into the builds for Apple silicon
and Intel, as each build records them from Vaultwarden's lockfile, and reproduces every
license, notice, copyright and patents file each publishes, nested ones included, plus
Rust's own and SQLite's public-domain dedication. SQLCipher's license is left out:
libsqlite3-sys carries its source only for a feature Vaultwarden doesn't use, so none of
it is compiled in. A text that's the same word for word is given once, under every crate
that carries it. The twelve crates that publish no license file are named with the
license they declare and their authors, and those licenses' standard texts are given
from SPDX's license list. scripts/cargo-notices.sh generates it, and publish-macos.sh
refuses to put a Vaultwarden in the app that links anything it doesn't cover. Whether
carrying AGPL and GPL programs in this app meets every obligation is for legal review
before Uncloud's password vault is offered.

## Tunnel and Go dependencies

The tunnel uses **tailscale.com v1.106.7**, Copyright (c) 2020 Tailscale Inc & AUTHORS,
under BSD-3-Clause. Its license and upstream dependency manifest are included in
THIRD_PARTY_LICENSES.txt. The manifest describes upstream CLI/daemon builds; it is
not an exact list of packages linked into Uncloud's custom tsnet tunnel. go.mod
and go.sum pin the module graph. THIRD_PARTY_TUNNEL.txt is that exact list: the 37
modules linked into the tunnel's builds for darwin and linux on arm64 and amd64
(not every build links every one), with every license, notice and patents file
from each, including nested ones, and Go's own, generated by scripts/go-notices.sh.
A module's root license does not establish the license of all of its subpackages,
which is why nested files are kept; native code linked on a platform still needs
reviewing for each release.

## .NET and desktop dependencies

The restored package inventory is THIRD_PARTY_NUGET_INVENTORY.json (47 distinct
packages across the four application projects). Microsoft.Data.Sqlite, Avalonia,
QRCoder, BouncyCastle.Cryptography (managed code only, for Ed25519), MailKit and MimeKit.Core
(the server's mail, © .NET Foundation and Contributors, license expression only),
HtmlSanitizer (© Michael Ganss) with AngleSharp and AngleSharp.Css (© AngleSharp), which clean
mail's HTML, license expressions only, and Ical.Net (the server's calendars, © ical-org, license
expression only) are MIT; SQLitePCLRaw is Apache-2.0, and so are ModelContextProtocol, its Core and
its AspNetCore (connected apps, © Model Context Protocol a Series of LF Projects, LLC, license
expression only) and NodaTime (time zones, by Jon Skeet and the Noda Time authors, license expression
only). Their license text is the Apache License reproduced in THIRD_PARTY_LICENSES.txt. NodaTime
carries the public-domain tz database and Unicode CLDR's names for Windows time zones. Markdig (the
Markdown connected apps write, © Alexandre Mutel) is BSD-2-Clause, license expression only; its license,
from the exact version's source, is reproduced in THIRD_PARTY_LICENSES.txt. SkiaSharp and
HarfBuzzSharp include native third-party code. Upstream license/notice files present in the exact cached NuGet
archives are reproduced in THIRD_PARTY_LICENSES.txt. Some archives supply only a
license expression; retain their copyright statements and obtain the full
applicable upstream notices before distribution. The self-contained .NET runtime,
Skia, HarfBuzz, platform native libraries and their embedded dependencies require
a release-specific notice review, beyond package-level metadata.

## Web interface and landing assets

THIRD_PARTY_INVENTORY.json records 184 npm lockfile package entries, including
optional platforms and development dependencies. THIRD_PARTY_LICENSES.txt preserves
available exact-version license and notice texts. MIT/ISC/BSD attribution and
Apache license/NOTICE requirements continue to apply to distributed code.
The interface's typeface, **Atkinson Hyperlegible Next** (via @fontsource/atkinson-hyperlegible-next
5.3.0), is bundled with the interface under the **SIL Open Font License 1.1**; its license is
reproduced in THIRD_PARTY_LICENSES.txt. Its Latin files are a Modified Version, with the zero
mirrored so its slash runs the usual way, distributed under the same license
(src/homebase-web/src/fonts).
Calls use **livekit-client 2.26.3**, © LiveKit, Inc., with @livekit/protocol and @livekit/mutex, under the
**Apache License 2.0**, unmodified. **@bufbuild/protobuf 1.10.1**, © Buf Technologies, Inc., which it needs, is
Apache-2.0 AND BSD-3-Clause and its package carries no license file: the Apache License is reproduced in
THIRD_PARTY_LICENSES.txt, and so is the BSD-3-Clause text at the top of its source, © 2008 Google Inc.
**lightningcss 1.33.0** and its optional binaries use MPL-2.0, but are development
build tools in this lockfile; review if the tools themselves are distributed.

Platform SVGs: **Font Awesome Free 6.7.2**, Fonticons, Inc., **CC BY 4.0**.
Source: https://github.com/FortAwesome/Font-Awesome/tree/6.7.2/svgs/brands
License: https://creativecommons.org/licenses/by/4.0/
The original SVG attribution comments are retained. Preserve attribution and
identify changes when adapting these icons.

Comparison SVGs: **Simple Icons 13.12.0**, and OneDrive from **11.15.0**, **CC0 1.0**.
Sources: https://github.com/simple-icons/simple-icons/tree/13.12.0 and
https://github.com/simple-icons/simple-icons/tree/11.15.0
License: https://creativecommons.org/publicdomain/zero/1.0/
Colors are supplied by the stylesheet. These brand icons do not imply endorsement;
trademark rights remain separate. See landing/icons/README.md.

Chat's emoji: **Unicode emoji-test.txt 16.0**, © 2024 Unicode®, Inc., a Unicode Data File, used
under the Unicode License (https://www.unicode.org/license.txt; the agreement is reproduced in
THIRD_PARTY_LICENSES.txt under Unicode). scripts/emoji-data.py makes src/homebase-web/src/emoji.json
from it, keeping each emoji, its name and group, and its skin-tone forms, with Unicode's notice.
scripts/emoji-names.py makes emojiNames.json from that, for the web app and the iPhone app
(src/Uncloud.iOS/UncloudKit), with more names of Uncloud's own and the same notice.
Source: https://unicode.org/Public/emoji/16.0/emoji-test.txt

The weather's places: **GeoNames** (https://www.geonames.org/), **CC BY 4.0**, from cities15000.zip and
admin1CodesASCII.txt of 2026-12-22. scripts/places.mjs makes src/Homebase.Core/Home/places.tsv.gz from
them, keeping each place's name, region, country, position and time zone, and leaving out parts of cities
and places nobody lives in. The app credits GeoNames where a place is chosen.
Source: https://download.geonames.org/export/dump/
License: https://creativecommons.org/licenses/by/4.0/

The weather itself isn't distributed: each host fetches it from **MET Norway** (https://api.met.no/), under
**CC BY 4.0** and its terms of service, and shows it with credit.

## The iPhone app's calls

The iPhone app carries **LiveKit's client SDK for Swift 2.21.0**, © LiveKit, Inc., under the **Apache License 2.0**, unmodified,
with the two frameworks it brings ready built: LiveKitWebRTC 150.7871.10 (**WebRTC**, BSD-3-Clause, and what's compiled into it)
and RustLiveKitFFI 0.13.4 (LiveKit's own Rust crates, Apache-2.0, and 126 others, among them uniffi, **MPL-2.0**).
scripts/livekit-notices.py lists every part and reproduces its license and notice in
src/Uncloud.iOS/Uncloud/call-licenses.txt, which the app shows under **Settings**, **Licenses**.

## Distribution and audit limits

package-macos-app.sh copies LICENSE and all root THIRD_PARTY_* files into the app's
Contents/Resources/Licenses before signing. Keep them with redistributed bundles.
This collection is an inventory and notice baseline, not a complete compliance
certification. Missing separate notice files are visible in the inventories;
check upstream README/file headers where a tarball has no standalone license.
Regenerate/review notices whenever dependencies change. No blanket GPL/AGPL grant
is being applied to Uncloud. Exact Go/native/runtime release coverage is pending.
