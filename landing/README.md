# Uncloud marketing site

Uncloud Home is a personal cloud for households: **Bring your digital life home.** The public site positions the product as one native app on a Mac the household already owns, with files and photos, imported notes, password vaults, email, calendars and chats, plus optional encrypted offsite backup. The $99 one-time license and existing purchase flow are unchanged. Backup prices appear only on `/backup-pricing`.

The homepage (`index.html`) ports the [blue-and-white Lovable design](https://lovable.dev/projects/f03750dc-07bc-4ef0-b87f-4ee4bf01732a) from revision `239f80696f3bbadfd50ea4ceb24676006e91d210`. The hero shows everything Uncloud keeps in a strip that acts like the Mac’s Dock: `.hero-dock` links each icon to its section, and `homepage-story.js` grows the icons near the pointer and hops the chosen one. Three stories lead with storage bills, password vault breaches, and email privacy. The page pairs the original lifestyle photography with existing product captures, then gives the price in a slim strip and shows what else it covers: calendars, booking links, notes, chat and video calls. The strip and that section’s headline are written to be read together. Each main story is a split panel from the design’s later revision: the worry on navy, what changes with Uncloud on ice blue, and an arrow between them. The wording is ours, except the design’s “The problem · elsewhere” and “The solution · with Uncloud” labels. At the foot of a navy panel, `.moving-from` shows the services that story replaces. It says “Cancel and bring your … over from” only where Uncloud imports from them: email leaves out “cancel”, since the provider still handles new mail, and booking links, chat and video calls say “switch”, since nothing is imported. The logos are credited in `icons/README.md`. `homepage-story.css` contains the homepage styles, and `homepage-story.js` adds scroll reveals and grays out each worry as its answer comes into view, and sweeps a yellow highlight across the price on the hero’s badge. The comparison directory lives at `/compare`.

## Pages and generation

- `acquisition-pages.mjs` generates the ten service comparison pages and the Nextcloud, Umbrel and BeeStation comparisons. Each hero names the competitor’s specific trade-off and contrasts it with Uncloud’s advantage. The purchase CTA sits directly beneath the introductory headline and description; three matched, competitor-first contrast cards then explain the differences, with official sources in the expandable details. Product tables put Uncloud first with a highlighted column; subscription pages show proportional five-year cost bars and net savings, while home-server comparisons focus on architecture and integration. Run `node landing/acquisition-pages.mjs` after changing it.
- `feature-pages.mjs` generates nine dedicated feature pages, a comparison hub, personal-cloud overview, personal-cloud software and Mac guides, and founder page. Run `node landing/feature-pages.mjs` after changing it.
- `backup-pricing.html` is the backup price list, written by hand in the homepage’s look: it loads `homepage-story.css`, then its own `backup-pricing.css`. The prices are recorded in [pricing.md](pricing.md#uncloud-backup), and `backup-pricing.test.cjs` checks that they add up. Nothing links to it yet. “Add backup” opens a pop-up to choose the size and how to pay (`backup-pricing.js`, which reads the prices from the table); see [Backup checkout](#backup-checkout).
- Update the sitemap (`public/sitemap.xml`) and check Vite’s landing inputs when adding routes. New generated pages are tested against their source.
- Keep the existing buy IDs and `data-buy` hook; existing tracking and checkout are unchanged.
- Market Uncloud Backup with IDrive e2 as the recommended optional offsite recovery solution. Its prices belong on `/backup-pricing` alone; other pages can link there without repeating them. The shared backup-marketing.mjs supplies the recovery callout, backup diagram and recovery steps; distinguish restoring backed-up data from guarantees or instant failover. Describe currently supported workflows; do not use marketing space for roadmaps or missing-feature checklists. Preserve technical limitations and setup requirements in the help guide. Do not imply unsupported functionality. For email storage cleanup, require successful offsite backup.
- The competitive pages use official product pages as sources. Nextcloud’s AIO and hosting, Umbrel’s existing-hardware option and native photo tools, and BeeStation’s photo/backup strengths are acknowledged.


## Preview and build

From the repository root:

```sh
npm --prefix src/homebase-web run dev:landing
# Open http://127.0.0.1:5174

npm --prefix src/homebase-web run build:landing
# Static output: artifacts/landing/
```

This uses the app’s existing Vite installation and builds the marketing pages and their assets independently. Host this directory on a static host; never expose the local file server to publish this page.

## Deploy to Vercel

The repository-root `vercel.json` installs the frontend dependencies, builds the landing page, and publishes only `artifacts/landing`.

In the Vercel project's Build and Deployment settings, keep **Root Directory** at the repository root (leave it empty). Use Node.js 22.12 or newer. The checked-in configuration supplies these settings:

| Setting | Value |
| --- | --- |
| Framework Preset | Other (`framework: null`) |
| Install Command | `npm --prefix src/homebase-web ci` |
| Build Command | `npm --prefix src/homebase-web run build:landing` |
| Output Directory | `artifacts/landing` |

A pull request that changes only the site gets the **Website** check (`.github/workflows/website.yml`): the site's tests (`landing/*.test.cjs`) and the build above, in a minute or two, rather than the app's CI, which tests the server and builds whichever of the Mac and iPhone apps changed, for about a quarter of an hour. Changing the site and anything else runs both.

Commit and push the configuration to trigger a new Git deployment. Redeploying an older commit will not include it. If the homepage returns 404 after a successful deployment, verify the root directory and that the deployment output contains `index.html` at its top level. The source page lives in `landing/`; it is not an index page at the repository root. The ordinary frontend `build` script builds the local file-browser app, so use `build:landing` for this website.

## Teaser video

Acquisition pages show the teaser in a card beside their switching steps. The card’s “Watch in a new tab” link opens `/video`. When half of the card enters the viewport, `main.js` changes the iframe to `/video/embed?autoplay=1`. Visitors using reduced motion or data saving, or browsing without JavaScript, can press Play. The configurable player uses a YouTube privacy-enhanced embed or a self-hosted MP4.

### Changing the video without a deploy

The pages don't name a video. The player loads `/video/embed` and “Watch in a new tab” opens `/video`; `vercel.json` rewrites both, and `/video/captions`, to [`api/video.js`](../api/video.js). The video is the **`video`** item in the Vercel Global Config (formerly Edge Config) connected to the project. Edit it in the dashboard and visitors get the new video within a minute or two — the CDN holds each answer for 60 seconds. The item is one of:

| Value | What visitors get |
| --- | --- |
| `"oELh5dwlmHs"`, or any YouTube link (watch, youtu.be, embed, shorts, live) | YouTube's player; the link opens YouTube |
| `"https://…/teaser.mp4"` | Our own player page, a plain `<video>`; the link opens the file |
| `{ "mp4": "https://…", "poster": "https://…", "captions": "https://…" }` | The same, with a poster frame and WebVTT captions (both optional) |

If Global Config isn't connected, the item is missing, or the value is none of those, the function falls back to `DEFAULT_VIDEO` in `api/video.js` (currently `oELh5dwlmHs`), so a typo can't leave the player empty. A poster or captions address that isn't https is left out and the video still plays. The card's heading and caption stay in the HTML. If the new video needs different words, that is still a deploy.

One-time setup: in the `homebase` project, open **Storage**, choose **Create Database** (the docs call it **Create Storage**), pick **Global Config**, and create a store. Creating it from the project connects it and adds the `GLOBAL_CONFIG` variable. Under **Items**, add `"video": "<ID or link>"` and save, then redeploy once so the functions see the variable. After that, only the item changes. A store connected before the rename, as `EDGE_CONFIG`, works too. `/video` is also a stable link to share: it always goes to whichever video is current.

`dev:landing` and `preview:landing` answer `/video` with the same function, without Global Config, so they always play the default.

### Self-hosting the video

Video files live in a **public** Vercel Blob store (Storage → Create Database → Blob; public or private is fixed when the store is created), never in this repository, where every swap would be a deploy. Upload the MP4, and optionally a poster image and a `.vtt` captions file, in the store's file browser, then put their URLs in the `video` item.

- **Give each version a new filename** (`teaser-2026-10.mp4`). Browsers and Vercel's CDN keep a public blob for up to a month, so a file replaced under the same name keeps playing the old version for returning visitors.
- **Encode for the web:** H.264 video and AAC audio in an MP4, with the index at the front so playback starts before the download finishes. For example, `ffmpeg -i teaser.mov -c:v libx264 -crf 23 -preset slow -vf "scale=-2:1080" -c:a aac -b:a 128k -movflags +faststart teaser-2026-10.mp4`. One file serves every connection, so keep it lean. A still from the video makes a good poster: `ffmpeg -ss 2 -i teaser-2026-10.mp4 -frames:v 1 -q:v 3 teaser-2026-10.jpg`.
- **The file downloads when the player scrolls into view and starts**, so Blob Data Transfer is roughly file size × visitors who reach the video, not only those who would have pressed Play. Keep the file lean. The poster shows while it loads, and where the player waits for Play, nothing downloads until then.
- **Captions are relayed** through `/video/captions`, so the player loads them from this site and they never depend on the file host's CORS headers. A file that doesn't start with `WEBVTT` isn't served.
- The player page has no script and a Content Security Policy that lets it load only https media and images and be framed only by this site.

## Checkout

The homepage hero (`buy-hero`), price strip (`buy-middle`) and pricing (`buy-pricing`) buttons link to `/buy` and retain their IDs and `data-buy` hooks. The header’s “Get Uncloud” jumps to the offer at `#early-access`. Feature and acquisition pages have one purchase action near the top, except `/backup`, which leads to recovery instructions. FAQ, switching and hardware pages use the shared header link to the homepage offer.

How a purchase goes:

1. **`/buy`** is rewritten by `vercel.json` to [`api/checkout.js`](../api/checkout.js), which creates a Stripe Checkout Session for `STRIPE_PRICE_ID` and redirects (303) to Stripe's hosted page. Stripe collects the email address and payment. Promotion codes are allowed. The session is marked `metadata.product = uncloud-home`. If checkout can't start (settings missing, Stripe down), the buyer gets a short page saying nothing was charged and to email hello@uncloud.life. `/buy` is a plain link, so it can be pasted into an email or a post; `robots.txt` keeps crawlers off it. Link previews, browser prefetches, crawlers and scripts (judged by `Sec-Purpose`, `Purpose`, `X-Purpose` and the user agent) get a “Continue to checkout” page instead of a session; its button POSTs to `/buy`, which always starts checkout, so a person misread as a program loses one click. The `utm_*` fields and a `ref` code on `/buy`, which `main.js` adds from the address the visitor arrived at, are copied onto the session's and PaymentIntent's metadata.
2. **After paying**, Stripe returns the buyer to **`/thanks`** (`thanks.html`, noindex, not in the sitemap), which tells them to check their email. Cancelling returns them to `/#pricing`.
3. **Stripe calls [`api/stripe-webhook.js`](../api/stripe-webhook.js)** with `checkout.session.completed` (or `checkout.session.async_payment_succeeded` for a payment method that settles later). It checks Stripe's signature, ignores anything not marked `uncloud-home` or not paid yet, and emails the buyer the two Mac downloads (Apple silicon and Intel), the way to tell which Mac they have, a link to `/help#set-up`, their install code, and the iPhone app's App Store link and QR code, through Mailtrap. If the email can't be sent it answers 500, and Stripe retries for up to three days. Each send is logged with the Checkout Session id, which finds the buyer in the Stripe dashboard. Once the email has gone, a live buyer is added to the [Uncloud customers](https://dashboard.mailerlite.com/groups/208307388297512071) group in MailerLite ([`lib/customer-list.js`](../lib/customer-list.js)), with the name Stripe has, usually the one on their card, and their install code in `UNC_ACTIVATION_CODE`. `UNC_ACTIVATION_CODE_REDEEMED` is 0 until the Mac app accepts that code, then 1. Joining the group is what starts the onboarding emails there, when that automation is on. Somebody who has unsubscribed joins the group but stays unsubscribed. If MailerLite can't be reached the webhook tries once more, logs the session id and carries on; add the buyer by hand, or resend the event from Stripe, which emails them their code again too.
4. **The Mac app asks for the install code** when it sets up a new Uncloud computer (“Store everyone’s files here” on a Mac with no Uncloud on it yet), and checks it with [`api/install-code.js`](../api/install-code.js) at `POST /api/install-code`. Macs that only sync with the Uncloud computer never ask, nor does a host that was already set up, nor a build run from source.

### Install codes

A code is 16 characters, `K7QM-3XPD-9TWA-HF2R`: a 40-bit id and a 40-bit tag that only `INSTALL_CODE_SECRET` can make for it, so checking one needs nothing but the secret, and a code works for every install its buyer makes, as the download links do. A purchase's id comes from its Checkout Session, so the same session always gets the same code: Stripe delivering an event twice sends the same code, and **resending the `checkout.session.completed` event from the Stripe dashboard (Workbench → Events) re-emails a buyer their code**. That's also how to send codes to anybody who bought before codes existed. A session in Stripe's test mode gets a code with a test-mode tag, which `/api/install-code` never accepts, so a test purchase on a Preview can't make a working code whatever secret it has.

Every code is listed on the operator page at [backup.uncloud.life/admin](https://backup.uncloud.life/admin) ([`services/backup`](../services/backup/README.md)), with who it's for and whether it has been redeemed. This project has no database, so it reports to the backup service's: the webhook reports each live purchase's code, buyer's email and Checkout Session once the email has gone, and `/api/install-code` reports each code it accepts. Both wait at most three seconds and carry on whatever the answer, so the backup service being down never holds up an email or an install; a purchase it missed is listed, as "not recorded", when its code is first used. For a buyer's code the backup service answers with their email, which `/api/install-code` uses to mark the code redeemed in MailerLite, and never passes on. That is tried each time the code is accepted, so one MailerLite missed is marked the next time, or when the purchase's event is resent from Stripe. To make a code by hand, for a reviewer, a friend, or a buyer whose email went astray, use the same page.

To stop a code working, for a refund say, revoke it on the operator page: `/api/install-code` asks the backup service about each code that checks out, and turns down one it says is revoked. Restoring it there makes it work again. A Mac already set up with the code carries on either way, since the code is only asked for at setup. When the backup service can't be reached, a revoked code is accepted: a buyer setting up is never stopped by it being down. Rotating `INSTALL_CODE_SECRET` stops every code at once.

What it doesn't do: there's no limit on how many Macs one code sets up. It keeps the official app from being set up by anyone who only has the download; anyone who can build the source, or patch the app, isn't stopped by it.

The download links in the email are the same `mac-latest` release files the help page links to; `help.test.cjs` fails if the two disagree.

### Settings (Vercel → homebase → Settings → Environment Variables)

| Variable | Used by | Value |
| --- | --- | --- |
| `STRIPE_SECRET_KEY` | checkout | A secret key (`sk_live_…`), or a restricted key with **Checkout Sessions: Write**. Use `sk_test_…` on Preview. |
| `STRIPE_PRICE_ID` | checkout | The `price_…` of a one-time Price for Uncloud Home. Keep its amount the same as the price on the pages ($99). |
| `STRIPE_WEBHOOK_SECRET` | webhook | The endpoint's signing secret (`whsec_…`), from step 2 below. |
| `GA4_PURCHASE_API_SECRET` | checkout, webhook | Production-only sensitive variable. A Measurement Protocol API secret for the Uncloud website stream. See [purchase measurement](measurement.md#stripe-purchases). |
| `MAILTRAP_TOKEN` | webhook | Already set for the partner form. `uncloud.life` must be a verified sending domain. |
| `MAILERLITE_API_KEY` | webhook, install code, email signup | A MailerLite API token (Integrations → API), marked **Sensitive**, for **Production** only. Until it's set, buyers get their email but aren't added to the customers group, which is logged. |
| `ANTHROPIC_API_KEY` | help chat | A Claude API key of its own, from a [Claude Console](https://platform.claude.com) workspace with a monthly spending limit, marked **Sensitive**, for **Production** only. Until it’s set, the help pages’ chat says it didn’t work and gives the email address. |
| `ORDER_EMAIL_FROM` | webhook | Optional. The sender, default `hello@uncloud.life`. Replies go to hello@uncloud.life. |
| `MAILTRAP_INBOX_ID` | webhook | Optional. Captures the email in Mailtrap's sandbox instead of sending it, for trying a Preview with test keys. |
| `MAC_DOWNLOAD_ARM64_URL`, `MAC_DOWNLOAD_X64_URL` | webhook | Optional. Where the email's download links go, if the DMGs move off GitHub. Anything but an https address is ignored. |
| `INSTALL_CODE_SECRET` | webhook, install code | What makes and checks install codes. A long random value, such as from `openssl rand -base64 32`, marked **Sensitive**, for **Production**. Keep a copy in your password manager: the uncloud-backup project needs the same value, and Vercel won't show a Sensitive value again. Give Preview a different value of its own. Changing it stops every code made with the old one from working. Until it's set the webhook answers 500, so Stripe holds purchase emails until it is, and the app can't set up a new host. |
| `INSTALL_CODE_LEDGER_URL` | webhook, install code | Optional. Where codes are reported, default `https://backup.uncloud.life`. Anything but an https address is ignored. A Preview, with a secret of its own, is turned away there, which is logged and changes nothing else. |

### One-time Stripe setup

1. **Product and price.** In Stripe, create a product **Uncloud Home** with a one-time price of $99, and copy the price's id into `STRIPE_PRICE_ID`.
2. **Webhook.** Under Developers → Webhooks, add an endpoint at `https://www.uncloud.life/api/stripe-webhook` listening to `checkout.session.completed` and `checkout.session.async_payment_succeeded`. Copy its signing secret into `STRIPE_WEBHOOK_SECRET`. Test mode has its own endpoint and secret.
3. **Promotion codes.** People who paid the $5 reservation on Buy Me a Coffee were promised early access at $79 with the $5 going toward it, so they pay $74: make a $25-off coupon, then give each reserver their own promotion code limited to one redemption, and email it to them; Checkout shows a field to enter it. Don't rely on Stripe's “first-time order only” restriction: Checkout here doesn't create Customer records (`customer_creation` is left at `if_required`), and Stripe treats such codes as invalid on those sessions.
4. **Redeploy** so the functions see the new variables, then buy once in test mode on a Preview (card `4242 4242 4242 4242`) with `MAILTRAP_INBOX_ID` set, and check the email in the Mailtrap sandbox. If Preview deployments are behind Vercel Authentication, Stripe can't reach them: add the project's Protection Bypass for Automation secret to the test-mode endpoint's URL as `?x-vercel-protection-bypass=…`. `stripe trigger checkout.session.completed` doesn't carry the `uncloud-home` mark, so the webhook acknowledges it without emailing anyone.

Until `STRIPE_SECRET_KEY` and `STRIPE_PRICE_ID` are set, `/buy` shows the “Checkout isn’t available” page, so set them before this reaches production. `dev:landing` and `preview:landing` don't run these functions, so `/buy` is a 404 there; try checkout on a Vercel Preview. `api/checkout.test.js`, `api/stripe-webhook.test.js` and `api/install-code.test.js` cover the functions, including Stripe's signature scheme; `services/backup/test/install-codes.test.mjs` checks codes made on the operator page are ones `/api/install-code` accepts.

### Backup checkout

Uncloud Backup is sold by its own service, not by the functions here ([`services/backup`](../services/backup/README.md)), and `/buy` is unaffected.

1. **`/backup-pricing`**: the pop-up’s form is posted to `/backup-checkout`, which `vercel.json` rewrites to the service. It answers with Stripe’s page, or a short page saying nothing was charged.
2. **`/backup-ready`** (`backup-ready.html`, noindex, not in the sitemap, no measurement): where Stripe returns the buyer. It asks `/backup-code`, also rewritten to the service, for the code to enter in Settings → Backup, which is emailed too. The address holds the Checkout Session, which is enough to see the code, so the page sends no referrer.

People who buy in Settings → Backup never see either page’s code: their Uncloud turns backup on by itself. The keys, the webhook and Stripe’s settings are the service’s. `dev:landing` runs neither address, so there the button leads to a 404; `backup-pricing.test.cjs` covers the pages.

### Before checkout

Until November 25, 2026 the price shown was $79 for early access, $99 regular; it is now $99 for everyone.

From October 12 to November 25, 2026, the button was “Reserve your spot – $5”, linking to a reservation on Buy Me a Coffee (`https://buymeacoffee.com/ethanteng/e/586408`); those reservations are still recorded there. Before October 12 it was an email form, a [LaunchList](https://getlaunchlist.com/) widget (waitlist key `IH5CSi`) that promised $79 with no credit card. Those signups are still in LaunchList; the site no longer loads the widget.

## Email signup

The homepage asks for an email address twice, for six free months of offsite backup with a purchase: a card in the corner as soon as somebody scrolls past the hero, and a postcard after Ethan’s story. `homepage-signup.js` makes them act as one. The card goes away when the postcard comes into view, and stays away for 30 days once closed, or for good once somebody signs up in either.

Both post to `/api/signup` ([`api/signup.js`](../api/signup.js)), which adds the address to the [Uncloud signups](https://dashboard.mailerlite.com/groups/208354463147099170) group in MailerLite, with the same `MAILERLITE_API_KEY` as buyers. Their `UNC_SIGNUP_PROMO` field there says what they were offered, now “6-months free 1TB backup” (`SIGNUP_PROMO` in [`lib/customer-list.js`](../lib/customer-list.js)): change it together with the offer on the page. Signing up again under a later offer replaces the earlier one. Joining the group starts the “Uncloud nurture” emails there, when that automation is on. The endpoint refuses posts from other sites’ pages, drops anything that fills in a hidden field, and never logs an address. Previews have no key, so signing up there says it didn’t go through.

**The six months are given by hand.** Nothing here does it: a buyer who is owed them is in both the “Uncloud signups” and “Uncloud customers” groups, and `UNC_SIGNUP_PROMO` says what they were promised.

## Refine the message

Homepage copy and metadata are in `index.html`, and its layout is in `homepage-story.css`. Supporting pages use the existing shared styles. GA4 measurement runs through GTM. See [purchase and site measurement](measurement.md).

Canonical, Open Graph, structured-data, and sitemap URLs use `https://www.uncloud.life/`, matching the production host that the bare domain redirects to. Keep these URLs and the robots.txt sitemap reference aligned. These metadata tags do not configure DNS, hosting, or deployment.

The purchase buttons open Stripe Checkout in the same tab. Keep the $99 homepage offer, the Stripe price, the thank-you page and the purchase email consistent. Supporting pages and cancelled checkouts can jump back to the homepage offer via `#early-access` or `#pricing`.

For the first few conversations, share the page and ask:

1. What do you think Uncloud does?
2. Which files would you want to move out of a paid storage service?
3. What would stop you from trying it?

Keep the story succinct: what the household stops paying, where its files and passwords are kept, and a practical way to switch. Lead with the price and the Mac requirement.

### Writing the copy

Every page says plainly what Uncloud does, what it needs and what it costs, in short sentences a visitor could repeat to someone else:

- Headings say what the section is about (“Set up in about 5 minutes”, “Where your vault is kept”, “How to move from Dropbox”), not a slogan.
- No paired taglines (“Keep your files. Lose the bill.”), rhetorical questions (“Sound familiar?”), metaphors (“bring your files home”, “move in”) or jargon (“migration”, “server project”, “funnel”).
- State facts the reader can check: the price, the Mac requirement (macOS 12 or later), which services it imports from and how, and what the backup add-on keeps.
- Say what a thing doesn’t do where someone would assume it does (Uncloud can change notes but not make new ones; Outlook.com accounts can’t be connected yet).
- Name Bitwarden only as “Bitwarden’s free apps”, which people use with Uncloud, and say on the same page that Uncloud isn’t affiliated with Bitwarden. Uncloud runs Vaultwarden, an independent server; never “Bitwarden built in” or Bitwarden’s logo. `homepage.test.cjs` checks the disclaimer.
- State a password company’s breach as that company described it, with its date and a source, and say what it says wasn’t taken. In 2026 neither 1Password nor LastPass lost vaults by their accounts; only LastPass in 2022 did. Don’t call Uncloud “unhackable” or say it can’t be reached from the internet: Passwords needs Access from anywhere.
- Keep “self-hosted” out of headlines; most buyers don’t know the term.
- Say “emails” and “chats”, plural, when listing what Uncloud keeps (the app’s own Mail and Chat stay singular where the help names them on screen).
- Say “your phone”, not “the iPhone”, and keep general claims general: “your email provider”, not Gmail, for clearing space. Name Gmail, iCloud and the rest only as accounts Uncloud connects to. The homepage says “your phone” for photo backup too; only iPhones and iPads have it, so pages that go into detail name them. Say it replaces keeping photos in iCloud, never iCloud itself: it doesn’t back up the device, or bring over edits and albums.
- Skip examples narrower than the point (“family and friends can be invited from a link”, not a grandparent or a sitter).

## Search and sharing assets

The title, description, Open Graph/Twitter metadata, and JSON-LD live directly in `index.html`, alongside the crawlable copy. JSON-LD connects the organization, website, homepage, and software application, and describes the early-access positioning. It includes the announced one-time prices in the application description. It omits a structured Offer, ratings, and download links.

The landing Vite config explicitly uses `landing/public/` as its public directory. Vite copies these files unchanged into the root of `artifacts/landing/`, which is the output directory published by `vercel.json`:

| Source | Published URL |
| --- | --- |
| `public/robots.txt` | `https://www.uncloud.life/robots.txt` |
| `public/sitemap.xml` | `https://www.uncloud.life/sitemap.xml` |
| `public/social-card.png` | `https://www.uncloud.life/social-card.png` |
| `public/app-store-qr.png` | `https://www.uncloud.life/app-store-qr.png` |

The sitemap lists every public page. Add URLs when additional public pages actually exist. The social card is a 1200 × 630 PNG, with editable artwork in `social-card.svg`; regenerate the PNG after changing that artwork. Headless Chrome renders it exactly, from `landing/`. Do it on a Mac, where the SVG’s font is the site’s:

```sh
"/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" --headless=new --hide-scrollbars --force-device-scale-factor=1 --window-size=1200,630 --user-data-dir="$(mktemp -d)" --screenshot="$PWD/public/social-card.png" "file://$PWD/social-card.svg"
```

Its image alt text, in every page’s `og:image:alt` and `twitter:image:alt` (and in `acquisition-pages.mjs`), says what the card says; change them together. Both social metadata and JSON-LD use the absolute PNG URL so sharing crawlers can fetch it without JavaScript.

`app-store-qr.png` is a QR code of `APP_STORE_URL` in `api/stripe-webhook.js`. Purchase emails already sent load it from that URL, so keep the file name; if the link changes, replace the picture too and scan it to check.

After `build:landing`, check that `index.html` and all four public files exist in `artifacts/landing/`. Run `npm --prefix src/homebase-web run preview:landing` and verify `/`, `/robots.txt`, `/sitemap.xml`, `/social-card.png`, and `/app-store-qr.png` from the preview server. Verify those URLs on the deployment as well; a successful app build alone does not verify the separate landing build.

## Acquisition pages

These evergreen search landing pages share one template and end on the same buy button as the homepage:

| URL | Page |
| --- | --- |
| `/dropbox-alternative` | Dropbox alternative |
| `/google-drive-alternative` | Google Drive alternative |
| `/icloud-alternative` | iCloud alternative |
| `/onedrive-alternative` | OneDrive alternative |
| `/evernote-alternative` | Evernote alternative |
| `/notion-alternative` | Notion alternative |
| `/1password-alternative` | 1Password alternative |
| `/lastpass-alternative` | LastPass alternative |
| `/slack-alternative` | Slack alternative |
| `/zoom-alternative` | Zoom alternative |
| `/uncloud-vs-nextcloud` | Uncloud vs. Nextcloud |

Each has the homepage's layout: a hero comparing Uncloud Home with that service, with the buy button beside “$99 once, no monthly bill”, three short points, and a “What Uncloud does” card of three reasons and the computers it runs on; a price (or side-by-side) comparison; three switching steps beside the teaser video; the pricing card; an FAQ; and the close. Its header's first link, “How to switch”, goes to the switching steps. The switching steps link to the matching section of [`/switch`](#switching-page), or, on the password manager pages, to importing passwords in `/help`. The two password manager pages add a second table under the cost, **Where your vault is kept**, with the vendor’s most relevant breach as it described it and its source, and close on “Pay $99 once for your passwords and files.” instead of the storage pages’ “Pay $99 once. No monthly storage bill.”. The Evernote and Notion pages, “for the notes (or pages) you already have”, add a second table too, **What you can do with your notes** (or **pages**), which says what Uncloud doesn’t do yet as plainly as what it does: no new notes or pages, no pictures added, no tasks or reminders, no editing together at the same time. Their steps link to importing from Evernote or Notion in `/help`, and they close on “Pay $99 once for your notes (or pages), files and passwords.”. The Slack and Zoom pages are for moving a household’s chats and calls. Nothing is imported from either, and both pages say so; their tables name what Uncloud’s chat and calls don’t have, such as message search and recording. The homepage links to the comparison hub, whose directory links to the individual comparisons.

The copy and per-page SEO (title of 60 characters or fewer, description of 155 or fewer, canonical URL, Open Graph, and WebPage, BreadcrumbList, FAQPage and SoftwareApplication JSON-LD) live in [`acquisition-pages.mjs`](acquisition-pages.mjs). The `<slug>.html` files are generated from it and committed so they build and preview like `index.html`; edit the copy there, then regenerate:

```sh
node landing/acquisition-pages.mjs
```

`acquisition-pages.test.cjs` fails if a generated page is stale, a title or description is too long, a price row doesn't add up from the monthly price, or a page is missing from the sitemap or the footer links, or a buy button is missing or goes anywhere but `/buy`. Page-only styles are in `acquisition.css`. The landing Vite config builds the homepage plus every slug listed in `acquisition-pages.mjs`, and `vercel.json` sets `cleanUrls` so `/dropbox-alternative.html` is served at `/dropbox-alternative`. Price sources are recorded in [pricing.md](pricing.md#acquisition-page-comparisons). Every page carries the buy button three times; `main.js` counts a click on any of them as one `cta_click` per page view.

## Partner pitch page

`/partners` is a founder-written pitch to storage companies (OWC first) for a bundle, co-marketing, or customer-education partnership. Its page styles are in `partners.css` and its form script is in `partners.js`. The homepage links to it as “Partners” in the footer.

- **Personalised links.** `/partners?partner=OWC` names the company in the proposal line (“Add an OWC drive…”) and pre-fills the form's Company field.
- **Interest form.** It posts JSON to `/api/partner-interest` ([`api/partner-interest.js`](../api/partner-interest.js)), which emails each submission through Mailtrap with Reply-To set to the sender. It reads the same Vercel variables the retired early-access function used: `MAILTRAP_TOKEN`, `MAILTRAP_FROM` (a sender on a Mailtrap-verified domain; defaults to `partners@uncloud.life`), and `PARTNER_NOTIFY_TO`, falling back to `SIGNUP_NOTIFY_TO`. Set `MAILTRAP_INBOX_ID` to capture mail in Mailtrap's sandbox instead of delivering it. A successful send pushes `partner_interest` to the dataLayer; it is not `generate_lead`, so partner leads stay out of the early-access conversion.

`/partners-one-pager` is the printable US Letter version (marked `noindex`). Open it and use **Print or save as PDF**; it fits on one page.

## Switching page

`/switch` (`switch.html`, styles in `switch.css`) explains, at a high level, how files come over from each service and how the backup add-on works. It's for people deciding whether to buy, not a how-to: the steps themselves stay in `/help`, which it links once. It has a section for each of Dropbox, Google Drive and Google Photos, iCloud Drive and iCloud Photos, Evernote, and Notion (what the service's files become in Uncloud and how they're copied), one each for Slack and Zoom (what you get instead, since nothing is copied), a short one for OneDrive and other services, the IDrive backup add-on (when it runs, what it keeps, how to restore, the recovery kit), questions, and the buy button.

For search it's the hub for “switch from / move from” searches and for “Evernote alternative” and “Notion alternative”, which have no page of their own; its title has no room for Notion, so the description names it. It doesn't use “Dropbox alternative” and the like in its title, which would compete with the comparison pages; instead each section links to its comparison page, and each comparison page links back to its section. Every full footer links to it as “Switching to Uncloud”, and the homepage links to it beside the setup requirements.

The page is plain HTML. Its FAQPage structured data repeats the questions word for word; `switch.test.cjs` fails if they differ, if the title (60) or description (155) is too long, if a service section loses its comparison link or an in-page link has no target, if a full footer lacks the link, or if the page drops out of the build or the sitemap.

## FAQ page

`/faq` answers the questions visitors ask most, gathered from real conversations. Every page with the full header and footer links to it as “FAQ” in both; the partner pitch, with its own minimal header and footer, doesn't. On phones it drops from the header, with “How it works” and “Pricing”, and stays in the footer. It shares the comparison pages' question list (the `.faq-list` styles in `styles.css`); its own styles are in `faq.css`.

The questions and answers live in [`faq-questions.mjs`](faq-questions.mjs), which writes both the list and the page's FAQPage structured data, so the two can't disagree. Edit them there, then regenerate:

```sh
node landing/faq-questions.mjs
```

The page's title and description stay in `faq.html` and name the structured data too. `faq.test.cjs` fails if `faq.html` is stale, if the title or description is too long, or if a full header or footer lacks the link.

## Help page

`/help` is the user-facing guide. It lists the subjects in groups, and each has a page at `/help/<subject>`: setting up, adding people, bringing files in, chats, settings, backup and the rest. Every full footer links to it as "Help", and the FAQ's opening line points to it.

What each page says is in `help-topics/<subject>.html`, as plain HTML under the page's title. The list of subjects, their titles and everything around them are in [`help-pages.mjs`](help-pages.mjs). After changing either:

```sh
node landing/help-pages.mjs
```

- **To link to another part of the guide** from `help-topics`, write `href="#name"`, with the name of the page or of the heading, whichever page it's on. The generator finds it, and stops if it isn't there.
- **Names stay.** The guide was one page until January 2027, and emails, the Mac app and bookmarks link to `/help#name`. A script on `/help` sends those on to the right page, so a heading that's renamed or moved keeps its `id`. New links go straight to `/help/<subject>#name`.
- **A new subject** also goes in `public/sitemap.xml`.

### The chat on the help pages

Every help page has an “Ask a question” button, which opens a panel ([`help-chat.js`](help-chat.js), styles at the end of `help.css`). [`api/help-chat.js`](../api/help-chat.js) answers, by giving Claude Sonnet 5.6 the whole guide and the FAQ with each question. It answers from those alone. When they don't have the answer, the panel shows “Email us this question”, which starts an email with what was asked.

- **What it knows is `help-guide.json`**, which `node landing/help-pages.mjs` writes from `help-topics/` and `faq-questions.mjs`. Run that after changing either. `help.test.cjs` fails when it's stale. To fix a wrong answer, fix the guide.
- **It costs** about 7.5 cents for a question that comes alone, and under a cent for one within five minutes of another, because the guide is cached for that long. Three things limit it: 20 questions in ten minutes from one address on one server, in the function; the firewall rule below; and the spending limit on the key's workspace.
- **The firewall rule** is in Vercel → homebase → Firewall: for the path `/api/help-chat`, rate limit by IP address, 20 requests in 10 minutes, then deny.
- **Nothing that's asked is kept or logged.** The privacy policy says so, and that Anthropic gets it: keep the two in step.
- `dev:landing` and `preview:landing` don't run the function, so the panel says it didn't work there.

The screenshots are WebP files in `help/`, taken from a throwaway Uncloud with a made-up household (Sam, Jordan and Riley Taylor) at 1280 × 800 and twice the pixels, then cropped. Retake one when the screen it shows changes, keep the same file name, and update the image's `width` and `height` (half its pixel size) where it's shown. `help.test.cjs` fails if a page is stale, a screenshot is missing, a link into the guide or one of its old names leads nowhere, a page drops out of the build or the sitemap, or a footer lacks the link.

When the app changes what someone sees or does, update the subject's page and the repository README together.

## Storage page

`/hardware` recommends OWC drives, by size and type; Uncloud is an OWC affiliate (through Impact), and the page says so under the table. Every footer links to it as “Buy more storage.” Its own styles are in `hardware.css`, and `hardware.js` adds filters by type (which hides the other columns) and minimum size (which hides smaller rows). The filters ship hidden, so without JavaScript the page is the whole table.

The table is generated. The drives, their sizes and OWC pages, and the Impact tracking link live in [`hardware-drives.mjs`](hardware-drives.mjs); edit them there, then regenerate:

```sh
node landing/hardware-drives.mjs
```

| Type | Drive | Sizes |
| --- | --- | --- |
| Portable SSD | Envoy Pro Elektron | 1, 2, 4 TB |
| Desktop drive | Mercury Elite Pro | 2–24 TB |
| Two-drive desktop | Mercury Elite Pro Dual | 8–48 TB (half that when mirrored) |

Each size links to its own OWC product page. Every link goes through Uncloud's Impact tracking link (`IMPACT`) with the OWC page as `u` and `<drive>-<size>tb` as `subId1`, so Impact reports sales by drive and size; if `IMPACT` is emptied, links go straight to OWC with UTM tags instead. `hardware.test.cjs` fails if `hardware.html` is stale, if a link leaves OWC or lacks its drive-and-size tag, if a row's filter data disagrees with its cells, or if the affiliate disclosure is missing. Click measurement is in [measurement.md](measurement.md#storage-page-clicks).

## Privacy Policy and Terms of Service

`/privacy` and `/terms` are the site's and the app's legal pages, from Ethan Teng Consulting LLC dba Baud Studios (baudstudios.com), with `ethan@baudstudios.com` as the company contact and `hello@uncloud.life` for help with Uncloud. Footers carry `© 2026 Baud Studios`. They are plain HTML (`privacy.html`, `terms.html`) with the storage page's header and footer; their own styles are in `legal.css`. Every footer ends with a line holding the copyright and links to both, and `legal.test.cjs` fails if a page's footer lacks them or if either page drops out of the build or the sitemap.

The Privacy Policy describes what the site and the apps actually collect. Update it, and its effective date, when that changes: a new analytics, advertising, signup or embed service on the site; anything the apps send off the user's computers (telemetry, update checks, crash reports, a license or payment server); or a new service users can connect.

## Mobile browser QA

The Website workflow runs `landing/mobile-qa.cjs` on the production Vite build using Chromium at 320, 375, 390, 430 and 768 CSS pixels. It checks page-level overflow, navigation panels and purchase link geometry, and exercises the hero’s icon links and requirements disclosure, verifies its images load, and checks the scrollable comparison matrix. The workflow publishes a `mobile-website-qa` artifact with the layout report and representative 390px screenshots; external requests and checkout are blocked. To run locally, build the landing site, make Playwright and Chrome available, and run `node landing/mobile-qa.cjs`.

The shared header uses `navigation.js` for a compact mobile menu at widths up to 950px, with Buy now visible. The menu expands into a scrollable panel with 44px tap targets, and falls back to visible links when JavaScript is disabled. The partner one-pager has separate screen-only responsive styles so its Letter print layout is unchanged.

### First-visit presentation

The homepage pairs the three primary frustrations with real product screenshots, then presents the $99 household offer and an expandable requirements list. Detailed comparisons, migration instructions, FAQs and the backup recovery guide live on their own pages.

Common questions use the same content width and left edge as the rest of the page. Browser QA checks FAQ alignment and the comparison hero purchase position at phone and desktop widths.

Email and password marketing discusses data ownership and reduced third-party exposure, not blanket guarantees. Keep the successful IDrive backup prerequisite for provider mail removal on `/email`; the homepage leaves it out. Cite dated vendor disclosures and distinguish LastPass’s 2022 vault-backup theft from the 2026 LastPass supplier and 1Password backend incidents (neither 2026 disclosure reported compromised vault contents). Gmail AI processing is not the same as foundation-model training.

The Email and Passwords landing pages lead with the privacy benefit in their heroes, supported by a compact diagram showing provider-hosted data versus data kept on your Mac. Product screenshots and detailed evidence remain in expandable feature descriptions. Keep hero claims specific to reducing exposure to provider AI and centralized vault breaches, not guarantees of immunity.


The homepage shows Bitwarden’s official desktop vault example with a caption. Keep sample screenshots and lifestyle photographs free of personal data.

The Calendar page leads with booking links. The homepage’s booking vignette uses the same phone capture as the Calendar page. Update both places when changing the image.

### Homepage media sources

- The three lifestyle photographs in `screens/home-album/` are the original Lovable-generated images from the design revision above.
- `screens/home-album/*-window.webp` are the matching `screens/*-desktop.webp` captures with their 47px margin trimmed off, so no box shows on the homepage’s colored panels. Trim them again when retaking a capture.
- `screens/calls-desktop.webp` and `calls-mobile.webp` are a real three-person call on a throwaway Uncloud, with crops of the lifestyle photographs as the cameras, set in the same frames as the calendar’s.
- `screens/photo-backup-ios.webp` shows the Photos tab in Uncloud Mobile. It was captured in an iPhone simulator with a sample camera roll using the homepage lifestyle photos.
- Sample photos in the Uncloud captures: [Alexey Avilov](https://www.pexels.com/photo/lakeside-wooden-house-with-view-of-mountains-9956964/) and [Osman Özavcı](https://www.pexels.com/photo/scenic-mountain-cabin-in-a-pine-forest-landscape-33955830/) via Pexels. Credits retained here rather than in the visible homepage footer.
- Calendar and booking captures (`calendar-desktop.webp`, `calendar-mobile.webp`, `booking-phone.webp`): the web app itself, with the made-up Taylor household’s calendars.
- `screens/home-album/call-window.webp`: a real call on a throwaway Uncloud, in the same window frame. The people are crops of the lifestyle photographs above, played as each browser’s camera.
- Bitwarden desktop and mobile screenshots: official [Bitwarden brand repository](https://github.com/bitwarden/brand/tree/main/screenshots), `mac app-vault.png` and `mobile-ios-myvault.png`. These are the vendor's example images, not Uncloud account screenshots. Bitwarden is a registered trademark of Bitwarden Inc.; Uncloud is not affiliated with Bitwarden.
