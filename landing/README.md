# Uncloud marketing site

Uncloud Home is a personal cloud for households: **Bring your digital life home.** The public site positions the product as one native app on a Mac the household already owns, with files and photos, imported notes, password vaults, email, calendars and chats, plus optional encrypted offsite backup. The $99 one-time license and existing purchase flow are unchanged. No backup price is advertised.

The homepage (`index.html`) follows the approved real-product design: the supplied Mac mini image, six relatable customer frustrations with a brief founder story underneath, six sets of actual Uncloud desktop/mobile captures with sample content plus official Bitwarden app examples, a section on booking links, low-pressure switching steps, optional IDrive backup, pricing, and the default-expanded savings picker. The full comparison matrix stays on `/compare`, accessible through the shared navigation. `homepage-real.css` contains the homepage-specific approved layout; other pages retain their existing styles and content. The reviewed WebP screenshots and cropped Mac image live in `landing/screens`; keep source credits in this README and avoid exposing personal data. The existing `main.js`, `navigation.js`, `savings.js`, metadata, tracking and checkout remain in use.

## Pages and generation

- `acquisition-pages.mjs` generates the eight service comparison pages and the Nextcloud, Umbrel and BeeStation comparisons. Each hero names the competitor’s specific trade-off and contrasts it with Uncloud’s advantage. The purchase CTA sits directly beneath the introductory headline and description; three matched, competitor-first contrast cards then explain the differences, with official sources in the expandable details. Product tables put Uncloud first with a highlighted column; subscription pages show proportional five-year cost bars and net savings, while home-server comparisons focus on architecture and integration. Run `node landing/acquisition-pages.mjs` after changing it.
- `feature-pages.mjs` generates eight dedicated feature pages, a comparison hub, personal-cloud overview, personal-cloud software and Mac guides, and founder page. Run `node landing/feature-pages.mjs` after changing it.
- Update the sitemap (`public/sitemap.xml`) and check Vite’s landing inputs when adding routes. New generated pages are tested against their source.
- Keep the existing buy IDs and `data-buy` hook; existing tracking and checkout are unchanged.
- Market Uncloud Backup with IDrive e2 as the recommended optional offsite recovery solution without mentioning its price. The shared backup-marketing.mjs supplies the recovery callout, backup diagram and recovery steps; distinguish restoring backed-up data from guarantees or instant failover. Describe currently supported workflows; do not use marketing space for roadmaps or missing-feature checklists. Preserve technical limitations and setup requirements in the help guide. Do not imply unsupported functionality. For email storage cleanup, require successful offsite backup.
- The competitive pages use official product pages as sources. Nextcloud’s AIO and hosting, Umbrel’s existing-hardware option and native photo tools, and BeeStation’s photo/backup strengths are acknowledged.


## Preview and build

From the repository root:

```sh
npm --prefix src/homebase-web run dev:landing
# Open http://127.0.0.1:5174

npm --prefix src/homebase-web run build:landing
# Static output: artifacts/landing/
```

This uses the app’s existing Vite installation, but builds independently. The static output contains only the landing page and its assets. Host this directory on a static host; never expose the local file server to publish this page.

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

## Homepage teaser

The homepage shows the video in a card beside the setup steps, captioned “What Uncloud does”; the setup section holds it. The card’s “Watch in a new tab” link opens `/video` in a new tab. The supplied MP4 is not checked into the repository; the card uses the existing configurable video routes. The acquisition pages put the same card beside their switching steps. The player starts by itself, muted, the first time half of it is on screen: `main.js` swaps the iframe to `/video/embed?autoplay=1` then, so nobody scrolls down to find it already partway through. Browsers only allow muted autoplay, so visitors unmute with the player's own control. Visitors who ask for reduced motion or to save data, and anyone without JavaScript, get the player waiting for Play. The video link opens the same video on its own. The video is either a YouTube privacy-enhanced embed or a self-hosted MP4 (see below). The base player styles live in `styles.css`, with the homepage presentation in `homepage.css`; the homepage has no video modal, focus capture, or scroll lock.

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

The homepage has two purchase buttons (hero and pricing). The hero has one primary action, Buy now. The tour subtitle updates when a feature tab is selected. Feature and acquisition pages have one purchase action near the top, except `/backup`, which leads to its recovery instructions. FAQ, migration and hardware pages rely on the shared header. Direct purchase buttons still link to `/buy` and retain `data-buy`; the header Buy now links to the homepage offer at `/#early-access`. Do not add sales banners below FAQs.

How a purchase goes:

1. **`/buy`** is rewritten by `vercel.json` to [`api/checkout.js`](../api/checkout.js), which creates a Stripe Checkout Session for `STRIPE_PRICE_ID` and redirects (303) to Stripe's hosted page. Stripe collects the email address and payment. Promotion codes are allowed. The session is marked `metadata.product = uncloud-home`. If checkout can't start (settings missing, Stripe down), the buyer gets a short page saying nothing was charged and to email hello@uncloud.life. `/buy` is a plain link, so it can be pasted into an email or a post; `robots.txt` keeps crawlers off it. Link previews, browser prefetches, crawlers and scripts (judged by `Sec-Purpose`, `Purpose`, `X-Purpose` and the user agent) get a “Continue to checkout” page instead of a session; its button POSTs to `/buy`, which always starts checkout, so a person misread as a program loses one click. The `utm_*` fields and a `ref` code on `/buy`, which `main.js` adds from the address the visitor arrived at, are copied onto the session's and PaymentIntent's metadata.
2. **After paying**, Stripe returns the buyer to **`/thanks`** (`thanks.html`, noindex, not in the sitemap), which tells them to check their email. Cancelling returns them to `/#pricing`.
3. **Stripe calls [`api/stripe-webhook.js`](../api/stripe-webhook.js)** with `checkout.session.completed` (or `checkout.session.async_payment_succeeded` for a payment method that settles later). It checks Stripe's signature, ignores anything not marked `uncloud-home` or not paid yet, and emails the buyer the two Mac downloads (Apple silicon and Intel), the way to tell which Mac they have, a link to `/help#set-up`, their install code, and the iPhone app's App Store link and QR code, through Mailtrap. If the email can't be sent it answers 500, and Stripe retries for up to three days. Each send is logged with the Checkout Session id, which finds the buyer in the Stripe dashboard.
4. **The Mac app asks for the install code** when it sets up a new Uncloud computer (“Store everyone’s files here” on a Mac with no Uncloud on it yet), and checks it with [`api/install-code.js`](../api/install-code.js) at `POST /api/install-code`. Macs that only sync with the Uncloud computer never ask, nor does a host that was already set up, nor a build run from source.

### Install codes

A code is 16 characters, `K7QM-3XPD-9TWA-HF2R`: a 40-bit id and a 40-bit tag that only `INSTALL_CODE_SECRET` can make for it, so checking one needs nothing but the secret, and a code works for every install its buyer makes, as the download links do. A purchase's id comes from its Checkout Session, so the same session always gets the same code: Stripe delivering an event twice sends the same code, and **resending the `checkout.session.completed` event from the Stripe dashboard (Workbench → Events) re-emails a buyer their code**. That's also how to send codes to anybody who bought before codes existed. A session in Stripe's test mode gets a code with a test-mode tag, which `/api/install-code` never accepts, so a test purchase on a Preview can't make a working code whatever secret it has.

Every code is listed on the operator page at [backup.uncloud.life/admin](https://backup.uncloud.life/admin) ([`services/backup`](../services/backup/README.md)), with who it's for and whether it has been redeemed. This project has no database, so it reports to the backup service's: the webhook reports each live purchase's code, buyer's email and Checkout Session once the email has gone, and `/api/install-code` reports each code it accepts. Both wait at most three seconds and carry on whatever the answer, so the backup service being down never holds up an email or an install; a purchase it missed is listed, as "not recorded", when its code is first used. To make a code by hand, for a reviewer, a friend, or a buyer whose email went astray, use the same page.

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

### Before checkout

Until November 25, 2026 the price shown was $79 for early access, $99 regular; it is now $99 for everyone.

From October 12 to November 25, 2026, the button was “Reserve your spot – $5”, linking to a reservation on Buy Me a Coffee (`https://buymeacoffee.com/ethanteng/e/586408`); those reservations are still recorded there. Before October 12 it was an email form, a [LaunchList](https://getlaunchlist.com/) widget (waitlist key `IH5CSi`) that promised $79 with no credit card. Those signups are still in LaunchList; the site no longer loads the widget.

## Refine the message

Visitor-facing homepage copy and metadata are in `index.html`; its layout is styled in `homepage.css`. `styles.css` and `hero-visual.css` remain shared with other landing pages. The hero’s picture, the subscription picker and the cards use HTML and CSS with the services’ marks from Simple Icons (see [icons/README.md](icons/README.md)), drawn in one slate color as CSS masks. GA4 measurement is delivered through GTM; see [measurement.md](measurement.md). Purchases go through Stripe Checkout; see above.

Canonical, Open Graph, structured-data, and sitemap URLs use `https://www.uncloud.life/`, matching the production host that the bare domain redirects to. Keep these URLs and the robots.txt sitemap reference aligned. These metadata tags do not configure DNS, hosting, or deployment.

The button goes to Stripe Checkout in the same tab. Keep the $99 next to the hero's button and the lines around each button as described above, and keep the Stripe price, the thanks page and the purchase email consistent with them. The header’s “Buy now” reaches the closing section at `#early-access`. Every full header has the same links, “How it works”, “Pricing” and “FAQ”, then the button; on phones it is just the wordmark and the button. Pricing links jump to the single offer.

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
- Say “your phone”, not “the iPhone”, and keep general claims general: “your email provider”, not Gmail, for clearing space. Name Gmail, iCloud and the rest only as accounts Uncloud connects to.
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

Seven evergreen search landing pages share one template and end on the same buy button as the homepage:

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
| `/uncloud-vs-nextcloud` | Uncloud vs. Nextcloud |

Each has the homepage's layout: a hero comparing Uncloud Home with that service, with the buy button beside “$99 once, no monthly bill”, three short points, and a “What Uncloud does” card of three reasons and the computers it runs on; a price (or side-by-side) comparison; three switching steps beside the teaser video; the pricing card; an FAQ; and the close. Its header's first link, “How to switch”, goes to the switching steps. The switching steps link to the matching section of [`/switch`](#switching-page), or, on the password manager pages, to importing passwords in `/help`. The two password manager pages add a second table under the cost, **Where your vault is kept**, with the vendor’s most relevant breach as it described it and its source, and close on “Pay $99 once for your passwords and files.” instead of the storage pages’ “Pay $99 once. No monthly storage bill.”. The Evernote and Notion pages, “for the notes (or pages) you already have”, add a second table too, **What you can do with your notes** (or **pages**), which says what Uncloud doesn’t do yet as plainly as what it does: no new notes or pages, no pictures added, no tasks or reminders, no editing together at the same time. Their steps link to importing from Evernote or Notion in `/help`, and they close on “Pay $99 once for your notes (or pages), files and passwords.”. The footer on every page, including the homepage, links all nine, after “Switching to Uncloud”.

The copy and per-page SEO (title of 60 characters or fewer, description of 155 or fewer, canonical URL, Open Graph, and WebPage, BreadcrumbList, FAQPage and SoftwareApplication JSON-LD) live in [`acquisition-pages.mjs`](acquisition-pages.mjs). The `<slug>.html` files are generated from it and committed so they build and preview like `index.html`; edit the copy there, then regenerate:

```sh
node landing/acquisition-pages.mjs
```

`acquisition-pages.test.cjs` fails if a generated page is stale, a title or description is too long, a price row doesn't add up from the monthly price, or a page is missing from the sitemap or the footer links, or a buy button is missing or goes anywhere but `/buy`. Page-only styles are in `acquisition.css`. The landing Vite config builds the homepage plus every slug listed in `acquisition-pages.mjs`, and `vercel.json` sets `cleanUrls` so `/dropbox-alternative.html` is served at `/dropbox-alternative`. Price sources are recorded in [pricing.md](pricing.md#acquisition-page-comparisons). Every page carries the buy button three times; `main.js` counts a click on any of them as one `cta_click` per page view.

## Partner pitch page

`/partners` is a founder-written pitch to storage companies (OWC first) for a bundle, co-marketing, or customer-education partnership. It shares `styles.css` with the homepage; its own styles are in `partners.css` and its form script in `partners.js`. It is in the sitemap, and every page's footer links to it as “For Partners”; it is not in the site header.

- **Personalised links.** `/partners?partner=OWC` names the company in the proposal line (“Add an OWC drive…”) and pre-fills the form's Company field.
- **Interest form.** It posts JSON to `/api/partner-interest` ([`api/partner-interest.js`](../api/partner-interest.js)), which emails each submission through Mailtrap with Reply-To set to the sender. It reads the same Vercel variables the retired early-access function used: `MAILTRAP_TOKEN`, `MAILTRAP_FROM` (a sender on a Mailtrap-verified domain; defaults to `partners@uncloud.life`), and `PARTNER_NOTIFY_TO`, falling back to `SIGNUP_NOTIFY_TO`. Set `MAILTRAP_INBOX_ID` to capture mail in Mailtrap's sandbox instead of delivering it. A successful send pushes `partner_interest` to the dataLayer; it is not `generate_lead`, so partner leads stay out of the early-access conversion.

`/partners-one-pager` is the printable US Letter version (marked `noindex`). Open it and use **Print or save as PDF**; it fits on one page.

## Switching page

`/switch` (`switch.html`, styles in `switch.css`) explains, at a high level, how files come over from each service and how the backup add-on works. It's for people deciding whether to buy, not a how-to: the steps themselves stay in `/help`, which it links once. It has a section for each of Dropbox, Google Drive and Google Photos, iCloud Drive and iCloud Photos, Evernote, and Notion (what the service's files become in Uncloud and how they're copied), a short one for OneDrive and other services, the IDrive backup add-on (when it runs, what it keeps, how to restore, the recovery kit), questions, and the buy button.

For search it's the hub for “switch from / move from” searches and for “Evernote alternative” and “Notion alternative”, which have no page of their own; its title has no room for Notion, so the description names it. It doesn't use “Dropbox alternative” and the like in its title, which would compete with the comparison pages; instead each section links to its comparison page, and each comparison page links back to its section. Every full footer links to it as “Switching to Uncloud”, and the homepage's Files and backup cards link to it.

The page is plain HTML. Its FAQPage structured data repeats the questions word for word; `switch.test.cjs` fails if they differ, if the title (60) or description (155) is too long, if a service section loses its comparison link or an in-page link has no target, if a full footer lacks the link, or if the page drops out of the build or the sitemap.

## FAQ page

`/faq` answers the questions visitors ask most, gathered from real conversations. Every page with the full header and footer links to it as “FAQ” in both; the partner pitch, with its own minimal header and footer, doesn't. On phones it drops from the header, with “How it works” and “Pricing”, and stays in the footer. It shares the comparison pages' question list (the `.faq-list` styles in `styles.css`); its own styles are in `faq.css`.

The questions and answers live in [`faq-questions.mjs`](faq-questions.mjs), which writes both the list and the page's FAQPage structured data, so the two can't disagree. Edit them there, then regenerate:

```sh
node landing/faq-questions.mjs
```

The page's title and description stay in `faq.html` and name the structured data too. `faq.test.cjs` fails if `faq.html` is stale, if the title or description is too long, or if a full header or footer lacks the link.

## Help page

`/help` is the user-facing guide: setting up the Uncloud computer, adding people, bringing files in, syncing computers, sharing by link, settings, backup and troubleshooting. Every full footer links to it as "Help", and the FAQ's opening line points to it. It's plain HTML in `help.html`, with its own styles in `help.css`: a contents list beside the page on wide screens, and under the title on narrow ones.

The screenshots are WebP files in `help/`, taken from a throwaway Uncloud with a made-up household (Sam, Jordan and Riley Taylor) at 1280 × 800 and twice the pixels, then cropped. Retake one when the screen it shows changes, keep the same file name, and update the image's `width` and `height` (half its pixel size) in `help.html`. `help.test.cjs` fails if a screenshot the page shows is missing, a contents link has no section, the page drops out of the build or the sitemap, or a footer lacks the link.

When the app changes what someone sees or does, update `help.html` and the repository README together.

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

The Website workflow runs `landing/mobile-qa.cjs` on the production Vite build using Chromium at 320, 375, 390, 430 and 768 CSS pixels. It checks page-level overflow, navigation panels and purchase link geometry, and exercises the homepage subscription picker, tour and scrollable comparison matrix. The workflow publishes a `mobile-website-qa` artifact with the layout report and representative 390px screenshots; external requests and checkout are blocked. To run locally, build the landing site, make Playwright and Chrome available, and run `node landing/mobile-qa.cjs`.

The shared header uses `navigation.js` for a compact mobile menu at widths up to 950px, with Buy now visible. The menu expands into a scrollable panel with 44px tap targets, and falls back to visible links when JavaScript is disabled. The partner one-pager has separate screen-only responsive styles so its Letter print layout is unchanged.

### First-visit presentation

The homepage shows the personal-cloud proposition, price, supported Mac, compact product tour, alternatives, setup, optional IDrive backup, and purchase. Keep one contextual supporting action per section, not a collection of secondary links. The savings calculator is expanded by default, with Dropbox selected as an editable example; visitors can clear selections or collapse it. Feature and acquisition templates use concise benefit/contrast cards, with detailed descriptions, relevant source links, migration instructions and FAQs available on demand. The backup recovery diagram and steps live on `/backup`; avoid repeating the same crash reassurance across unrelated pages. URLs, metadata, structured FAQs, checkout, tracking and navigation stay intact.

Common questions use the same content width and left edge as the rest of the page. Browser QA checks FAQ alignment and the comparison hero purchase position at phone and desktop widths.

Email and password marketing discusses data ownership and reduced third-party exposure, not blanket guarantees. Keep the successful IDrive backup prerequisite for provider mail removal. Cite dated vendor disclosures and distinguish LastPass’s 2022 vault-backup theft from the 2026 LastPass supplier and 1Password backend incidents (neither 2026 disclosure reported compromised vault contents). Gmail AI processing is not the same as foundation-model training.

The Email and Passwords landing pages lead with the privacy benefit in their heroes, supported by a compact diagram showing provider-hosted data versus data kept on your Mac. Product screenshots and detailed evidence remain in expandable feature descriptions. Keep hero claims specific to reducing exposure to provider AI and centralized vault breaches, not guarantees of immunity.


The Passwords tab shows official Bitwarden desktop and iOS vault examples, not captures from an Uncloud-connected account. The original Uncloud setup screenshots remain in the repository. No new testimonials, external-drive imagery, or unverified customer claims were introduced.

The Calendar page leads with booking links, since people already pay for those, and the homepage’s booking section shows the same picture, from `booking-marketing.mjs`. Update the homepage by hand when that changes; `homepage.test.cjs` says when it’s stale. Say what Calendar doesn’t do where people would assume it: events are added and changed in each provider’s own app, Proton is read only, and Outlook and Microsoft 365 can’t be connected. Uncloud sends no email, so don’t promise that bookers get one except from Google.

### Homepage media sources

- Sample photos in the Uncloud captures: [Alexey Avilov](https://www.pexels.com/photo/lakeside-wooden-house-with-view-of-mountains-9956964/) and [Osman Özavcı](https://www.pexels.com/photo/scenic-mountain-cabin-in-a-pine-forest-landscape-33955830/) via Pexels. Credits retained here rather than in the visible homepage footer.
- Calendar and booking captures (`calendar-desktop.webp`, `calendar-mobile.webp`, `booking-phone.webp`): the web app itself, with the made-up Taylor household’s calendars.
- Bitwarden desktop and mobile screenshots: official [Bitwarden brand repository](https://github.com/bitwarden/brand/tree/main/screenshots), `mac app-vault.png` and `mobile-ios-myvault.png`. These are the vendor's example images, not Uncloud account screenshots. Bitwarden is a registered trademark of Bitwarden Inc.; Uncloud is not affiliated with Bitwarden.
