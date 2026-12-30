# Uncloud Backup's service

The service half of Uncloud Backup ([the design](../../docs/backup.md)). It sets up each
household's storage in IDrive e2 through the reseller API, hands each host the key for its one
bucket, and every night checks each bucket is still protected. It's the only thing that holds the
reseller token.

It's the Vercel project **uncloud-backup**, separate from the landing page's, so the token is in no
other project's environment. It deploys from this folder of this repository: a push that changes
nothing here doesn't deploy it.

So far: its tables, taking payment through Stripe, invites, hosts joining, setting up each
household's storage, and the nightly checks, with an email to the operator when they find something.

## What's here

- `api/health.js`: whether the service is set up. It says which of the reseller token, the operator
  token, the cron secret, the database, and the token and address alerts need are in place, whether the database answers, and whether
  its tables are up to date. It never says what any of them are.
- `api/operator/invites.js`: the operator's invites. `POST` with `{ "note": "the Smiths", "days":
  30 }` makes one and answers with its code, which isn't kept anywhere, only its hash; `GET` lists
  every invite and what became of it. Both need `Authorization: Bearer <OPERATOR_TOKEN>`, and with
  no operator token set nobody gets in.
- `api/operator/install-codes.js`: install codes for the Mac app (`lib/install-codes.mjs`): what it
  asks for before it sets up a new Uncloud computer. `POST` with `{ "note": "Sam Taylor" }` makes
  one, for somebody who didn't buy through the site; `GET` lists every code, newest first: those
  made here and each purchase's, with the buyer's email and Checkout Session, and when the Mac app
  first accepted it and how many times. `PATCH` with `{ "id": "…", "revoked": true }` revokes a
  code, and with `false` restores it. All need the operator token. Only each code's id is kept
  (`install_codes`): the list makes each code again from its id with `INSTALL_CODE_SECRET`, so the
  table alone opens nothing.
- `api/ledger/install-codes.js`, `api/ledger/install-codes/used.js`: where the landing project
  reports codes. The Stripe webhook `POST`s `{ code, session, email }` once a live purchase's email
  has gone, and www.uncloud.life's check (`api/install-code.js`) `POST`s `{ code }` each time the
  Mac app's code is accepted. Both need a token made from `INSTALL_CODE_SECRET`, so the two
  projects share nothing else, and only take live codes made with that secret. Reporting the same
  purchase again changes nothing; a code first heard of when it's used is listed as "not recorded"
  until its purchase is reported. `used` answers `{ "revoked": true }` for a code the operator
  revoked, which isn't counted, and www.uncloud.life then tells the Mac app it isn't a code. For a
  purchase's code it answers with the buyer's `email`, and a purchase's report with whether the code
  has been `used`, which the landing project keeps up to date in MailerLite. The
  landing project waits at most three seconds on either, and a code it can't ask about is accepted:
  a revoked code works while this service can't be reached.
- `public/admin/`: the operator's page, at `/admin` (backup.uncloud.life/admin). Type in the
  operator token. Install codes and backup invites are on tabs of their own. **Install codes**:
  make one, with a note of who it's for, and get the code and a message to send with it, with the
  download links; below is every install code, with who it's for, whether it was bought or made
  here and when, whether it has been redeemed, and buttons to copy it again and to revoke it (after
  asking) or restore it. Revoking doesn't touch a Mac already set up with the code, which is only
  asked for at setup. **Backup invites**:
  make one, with a note and how many days it lasts, and get its code and a message to send; below
  is every invite and what became of it. It's `api/operator/install-codes.js` and
  `api/operator/invites.js` underneath. The token is kept in the page only while it's
  open, and the page may load nothing but its own files nor be framed (`headers` in `vercel.json`).
- `api/checkout/start.js`: buying on the website. `/backup-pricing`'s form is sent here, through
  www.uncloud.life's `/backup-checkout`, with `tb` and `billed` (`month` or `year`), and goes on to
  Stripe's page.
- `api/checkout/code.js`: `POST { "session": "cs_…" }` answers with how that purchase stands and, once
  it's paid, its code. `/backup-ready` asks it, through `/backup-code`. Codes are made from the
  session with `BACKUP_CODE_SECRET`, so only their hashes are kept.
- `api/checkout.js`, `api/checkout/claim.js`, `api/checkout/cancel.js`: buying in Settings. The first
  starts a checkout with the host's secret and answers with Stripe's address; the second says how it
  stands and, once it's paid, makes the household; the third gives up on one nobody has paid.
- `api/host/plan.js`: `GET` with a host's credential: what its household pays for, how much of it is used,
  and whether backups may go on. `api/host/plan/portal.js` makes the address of Stripe's page for
  changing it.
- `api/stripe/webhook.js`: where Stripe reports payments and changes. Only events with the right
  signature are heard.
- `lib/plans.mjs`: the rules for all of that. `lib/stripe.mjs`: the few calls to Stripe it needs.
  `lib/code-email.mjs`: the email with a purchase's code.
- `api/hosts.js`: a host joining with a code, from a purchase or an invite. `POST { "invite":
  "K7QM-3XPD-9TWA-HF2R", "name": "Mac mini", "credential": "…" }` uses the code once and makes the
  household and the host. The credential is the host's own, sent as a bearer token from then on; the same
  code with the same credential gets the same answer again. A host too old to send one is given one,
  shown this once.
- `api/host.js`: `GET` with that credential says which host and household it is, so a host can tell
  its credential still works.
- `api/host/recovery.js`: `POST` with a host's credential makes its household a new recovery token,
  for its recovery kit, shown this once. Only its hash is kept, and it replaces any before it.
- `api/hosts/recover.js`: the first of recovery's two steps. `POST { "recovery": "…", "name":
  "New Mac" }` lets a new host in provisionally, with a credential of its own shown this once.
  The household's other hosts stay until it confirms. A recovery already under way is retired by
  this one, and its key with it, so only one is open. A provisional host may get its storage, to
  try the kit's password on, and stops working after an hour unless it confirms.
- `api/host/recovery/confirm.js`, `api/host/recovery/abandon.js`: the second step. Confirming, once
  the password has opened the backup, revokes the household's other hosts and removes their e2 keys;
  withdrawing retires only the provisional host. The token goes on working until a new kit replaces
  it, which also retires a recovery already under way, so a recovery can always be tried again.
- `api/host/storage.js`: `POST` with that credential sets the household's storage up if it isn't
  yet, then answers with where the host backs up: the endpoint, the bucket, and a key of its own to
  that bucket alone, shown this once. Setting up takes up to a minute, over one request or a few:
  until it's done the answer is 202 with how far it has got, and the host asks again. Asking once
  it's done gives the host a new key, and the old one stops working.
- `api/operator/households.js`: `GET`, for the operator, lists every household, how far its setup
  has got, and the last thing that went wrong with it.
- `api/cron/nightly.js`: Vercel Cron's nightly calls, every minute from 10:00 to 10:59 UTC
  (`vercel.json`). It only lets Vercel in, by the cron secret.
- `lib/nightly.mjs`: what a call does: whatever is left of the night's work, as far as its minute goes.
  Once it's all done, the rest of the hour's calls find nothing to do. With Stripe set up, one
  call in three leaves the checks alone and only sees to plans.
- `lib/household-check.mjs`, `lib/restic.mjs`: looking over a household's bucket: its protection, read
  back and put right, whether its backup has been hidden, and the locks on what's in it.
- `lib/deletion-check.mjs`: trying whether a host's key can destroy a version whose lock has run out,
  in an account of the service's own (`household-deletion-check-…@uncloud.life`), made on the first
  night and kept.
- `lib/checks.mjs`: how checks are shared out between calls, gone on with, and tried again.
- `lib/alerts.mjs`: what the operator is to be told, kept until it has been, and the email. Something
  new is sent at once, and what only goes on once a week, marked as a repeat.
- `lib/setup.mjs`: setting a household up: its e2 account, storage in a region, and a bucket with
  object lock, each step remembered once done and each looking at what's already at iDrive before
  making anything, so a setup cut short anywhere picks up without making anything twice. Then each
  host's key.
- `lib/protection.mjs`: how every bucket is protected, applied and read back: versioning, a lock in
  compliance mode for 30 days, and the rule that expires old versions 30 days after they're
  replaced.
- `lib/idrive.mjs`, `lib/s3.mjs`: iDrive as the service uses it, and the S3 client the spike proved
  against it.
- `lib/reseller.mjs`: the IDrive e2 reseller API client, from the spike (`tools/idrive-spike/`),
  which still uses it.
- `lib/schema.mjs`: the tables, as migrations. They're applied the first time a function instance
  touches the database, under a lock, so two instances never both apply one, and a deployment never
  runs against tables older than it expects. A migration that has shipped is never edited.
- `lib/db.mjs`: Postgres, through `pg`.

## Setting it up

The project exists and is connected to this repository. What it needs is yours to give it,
in the Vercel dashboard under the **uncloud-backup** project:

1. **A database.** Under **Storage**, add Postgres from the marketplace. Neon is the usual choice,
   and its free plan is plenty to start. Connect it to this project; it puts the address in
   `DATABASE_URL` for every environment.
2. **The reseller token.** Under **Settings → Environment Variables**, add `IDRIVE_RESELLER_TOKEN`,
   marked **Sensitive**, for Production. It's the same token the spike reads from its `.env`. Keep it
   out of Preview, so no branch can use it.
3. **The cron secret.** Add `CRON_SECRET`, marked **Sensitive**, set to a long random value, for
   example from `openssl rand -hex 32`. Vercel sends it with each cron call, and the nightly job turns
   away anything without it.
4. **The operator token.** Add `OPERATOR_TOKEN` the same way, with a long random value of its own,
   for example from `openssl rand -base64 32`. It's what lets you make and list invites, at
   `/admin` or with the API, and it's never sent to a host. Nothing slows somebody guessing at it,
   so it has to be too long to guess: never a password somebody would type from memory.
5. **The install code secret.** Add `INSTALL_CODE_SECRET`, marked **Sensitive**, for Production, set
   to the same value as `INSTALL_CODE_SECRET` on the landing project's Production. It's what makes
   the operator page's install codes ones the Mac app accepts; with a different value, they're
   turned down. Without it, the operator page says so when you make one. It isn't part of
   `/api/health`: backups don't need it.

6. **Where alerts go.** Add `ALERT_EMAIL_TO`, the address the nightly checks write to, and
   `MAILTRAP_TOKEN`, marked **Sensitive**, the same one the landing project sends its emails with, both
   for Production. Until both are there, `/api/health` isn't ready, and alerts are kept and sent once
   they are. `ALERT_EMAIL_FROM` is optional, `hello@uncloud.life` without it; its domain has to be
   verified at Mailtrap. `MAILTRAP_INBOX_ID`, also optional, keeps them in Mailtrap's sandbox instead
   of sending them.

7. **Payments.** Without the first five of these, nobody can pay: the website and Settings say so, and
   everything else works. Mark them **Sensitive**, for Production:

   | Variable | Value |
   | --- | --- |
   | `STRIPE_SECRET_KEY` | A restricted key of its own, with **Checkout Sessions: Write**, **Subscriptions: Read** and **Customer portal: Write**. |
   | `STRIPE_WEBHOOK_SECRET` | The signing secret of the endpoint below (`whsec_…`). |
   | `STRIPE_BACKUP_PRICE_MONTHLY`, `STRIPE_BACKUP_PRICE_YEARLY` | The two `price_…` ids of the Uncloud Backup product. Their amounts must match [`pricing.md`](../../landing/pricing.md#uncloud-backup). |
   | `BACKUP_CODE_SECRET` | A long random value, from `openssl rand -base64 32`. Changing it changes the code of every purchase nobody has used yet. |
   | `STRIPE_CUSTOMER_PORTAL_ID` | The customer portal configuration below (`bpc_…`). Without it, **Manage plan** opens the account's default portal, which is for other products. |

   In Stripe:

   - **Webhook.** Add an endpoint at `https://backup.uncloud.life/api/stripe/webhook` for
     `checkout.session.completed`, `checkout.session.async_payment_succeeded`, `checkout.session.async_payment_failed`,
     `customer.subscription.updated` and `customer.subscription.deleted`.
   - **Customer portal.** The account's default portal is for other products, so backup has a
     configuration of its own, whose id is `STRIPE_CUSTOMER_PORTAL_ID`. It lets customers update their
     payment method, cancel at the end of the period, and change between both prices and from 1 to 5 TB.
     Changing a real plan there hasn't been tried. If the portal can't open at changing the size, "Add
     storage" opens its first page.
   - **Failed payments.** Set retries to about two weeks and then cancel the subscription.

   Try it in a Stripe sandbox first, on a deployment with a database of its own: a live service turns test
   payments away.

Then redeploy, and `/api/health` on the production address should say `"ready": true`.

## Tests

```sh
npm --prefix services/backup test
```

They need no network and no database server: their Postgres is [PGlite](https://pglite.dev),
Postgres itself built to run inside Node, so the SQL runs for real, and their iDrive is a pretend
one (`test/fake-idrive.mjs`) that answers as the spike saw the real one answer. `scripts/check.sh`
runs them too.

To try setting up against the real iDrive, with the spike's token:

```sh
cd services/backup
node --env-file=../../tools/idrive-spike/.env scripts/try-setup.mjs
```

It sets up one pretend household through the service's own code, checks what its host was given
can and can't do, and removes the account. It takes about a minute.

To try the nightly checks the same way:

```sh
node --env-file=../../tools/idrive-spike/.env scripts/try-nightly.mjs
```

It runs a quiet night, then one after a pretend household's host has changed its bucket, pushed out a
lock and hidden its backup, and prints the emails instead of sending them. It makes two accounts and
removes them both. With `--pretend` and no token, it runs against the tests' pretend iDrive instead.
