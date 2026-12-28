# Uncloud Backup

An encrypted copy of a household's Uncloud kept offsite, in IDrive e2, set up and paid for through
Uncloud. Nobody signs in to iDrive, and nobody but the household can read the copy.

This document is the design; the phases at the end say how much is built. What it says about iDrive comes from
`tools/idrive-spike/`, which ran every step below against IDrive e2 for real (Oregon-2, October
2026), and the figures quoted are from those runs. iDrive's support answered our questions in
December 2026, and what they said had changed was run again on the 20th; where the two differ, this
goes by the runs. What is still open is listed at the end.

## Decisions

| | Decided |
| --- | --- |
| Storage | IDrive e2, through the reseller API. One e2 account per household. |
| Backup engine | restic, carried with the app like Syncthing, run by the host. |
| Encryption | restic's, on the host. The password never leaves the household. |
| Protecting history | Object lock in **compliance** mode on every household's bucket, 30 days, plus a rule that expires old versions 30 days after they're replaced. |
| Who holds what | The reseller token and a full-access key live only in the backup service. The host holds a key for its one bucket, and no more. |
| Over quota, unpaid | The account turns read-only: backups stop, restores still work. |
| Paying | A Stripe subscription per household, by the TB, bought on the website or in Settings. |
| Canceling | Restores for 30 more days, then the account is disabled and the operator told. Only a person removes it. |
| Where the service runs | A Vercel project of its own, separate from the landing page's. |

## The shape of it

```
Uncloud host ──(its own credential)──▶ backup service ──(reseller token)──▶ iDrive reseller API
     │                                  (Vercel, Postgres)                   accounts, keys, quota
     │
     └── restic ──(S3, one bucket, encrypted on the host)──▶ the household's e2 bucket
```

Three parties, three kinds of key:

- **The reseller token** makes and removes e2 accounts, gives them storage and hands out keys. It
  can destroy any household's backup at once, object lock or not (below). It exists in one place:
  the backup service's environment.
- **The service's key** for a household is a full-access e2 key for that account. The service
  uses it to make the bucket, set and check its protection, and roll it back. It's made when it's
  needed and needn't be kept.
- **The host's key** reads and writes one bucket. It can't reach any other bucket, make a bucket,
  delete its own, or get past object lock.

The host never sees the reseller token or the service's key, and the service never sees the
backup's password.

## One account per household

Each household is its own e2 account, made with `create_user` under an address Uncloud controls,
with a random password nobody learns. Quota, usage, read-only and removal then belong to the
household rather than to a bucket in a shared account, and a mistake or a break-in touching one
account touches nobody else's.

Setting one up, in the order the service does it:

1. `create_user`: well under a second.
2. `enable_user_region`, which gives the account storage and returns its endpoint. **6.7 to
   44.4 seconds** across the runs, usually 7 to 16.
3. A full-access key (`create_access_key`, permissions 2). Usable after 0.2 to 5.4 seconds.
4. The bucket, made over S3 with object lock enabled, then versioning on, the default lock set,
   and the expiry rule set (below). The reseller API has no call for buckets.
5. The host's key: permissions 2, `buckets` set to that one bucket, `disable_delete_bucket`,
   `disable_delete_version`, and no `bypass_governance_retention`. Usable after 0.1 to 0.2 seconds.

iDrive says a paid reseller account can have up to 100 users, so 100 households. Its reseller FAQ
says 100 are free and more cost $5 each a year, so it may be an allowance rather than a limit; which
is a question for them. One of the 100 is the service's own, for the nightly check ("What the service
watches"). There's no limit on buckets.

The accounts are what iDrive calls self-managed (`is_managed: false`), with the usual password
reset. So whoever reads mail sent to a household's address could sign in to its account: those
addresses must never deliver to anybody else.

The account is ready a few seconds to a minute after it's asked for. The service runs it as a job
that remembers each step done, because the reseller API's calls aren't transactional: a setup
interrupted after step 2 picks up at step 3.

Remembering isn't enough on its own. A step can succeed at iDrive and the function die, or lose
the answer, before the step is recorded, so the next attempt finds the work half done. So each
step first looks at what's already there, and only acts on what's missing:

- **The user**: its address is derived from the household, so the job asks `/users` for it
  first, and `email_already_in_use` on `create_user` means it's already made.
- **Storage**: `list_user_regions` first; `region_already_enabled` means it's done.
- **Keys** are named for what they're for (`service-<household>`, `host-<host>`). A key's secret
  is shown once, when it's made, so a key whose answer was lost is no use to anyone: the job
  lists the account's keys, removes any with the name it's about to use, then makes it afresh.
  Nothing is left behind that nobody holds the secret to.
- **The bucket**: if it's already there and the account's own, it's done. Versioning, the lock
  and the expiry rule are settings, so setting them again changes nothing.

## Protecting history

A backup is only worth having if the computer it backs up can't destroy it. A host can be stolen,
broken into or encrypted by ransomware, and its key goes with it. So the bucket keeps every
version of every object, and the host's key must not be able to remove them.

### What doesn't work

- **`disable_delete_version`** by itself. In October a key made with it destroyed all 20 versions it
  tried to. In December the same test was refused all 20, and iDrive says that's what the option is
  for. But it changed without our being told, so it could change back: it's the second lock on the
  door, not the only one.
- **Object lock in governance mode.** The host's key can't delete a locked version, with or
  without asking to bypass the lock. But asking to bypass it while moving the version's lock date
  is allowed, though the key wasn't given `bypass_governance_retention`. The spike moved a lock
  from a day away to eight seconds away, waited, and destroyed the version. A compromised host
  could do that to the whole backup. iDrive says this is fixed; in December the lock still moved,
  and only `disable_delete_version` then saved the version.

### What does

**Object lock in compliance mode.** Every version is locked from the moment it's written until
its lock date, and in compliance mode nobody can bring that date forward, bypass or not. In the
spike, the host's key couldn't move a lock, couldn't destroy a version either way, and couldn't
suspend versioning or touch the expiry rule. After it tried to wipe the bucket, the service lifted
the delete markers it left and every file restored byte for byte.

**And `disable_delete_version` on the host's key**, for once a lock has run out (below). It also keeps
the key off the bucket's lifecycle rules: every spike key with it was refused replacing or deleting
the expiry rule, and a key made without it deleted the rule.

What compliance costs: nothing can delete a version before its lock ends, the service included.
Something backed up by mistake stays, and is billed, for the lock period. Cancelling a household
is unaffected, because `remove_user` removes an account's data whatever its locks; it did so in
9.3 seconds under compliance.

### The lock period

A compromised host can still hide everything behind delete markers, and the expiry rule then clears
what's hidden, 30 days later. So that's the window for noticing one. It's
also how long every replaced or deleted version stays billed: iDrive counts old versions in an
account's storage until the expiry rule removes them (below).

**30 days**, with the expiry rule at 30 days too, so a replaced version is kept for at least 30
days after it's written and 30 after it's replaced. What that costs is small: restic writes each
pack once and rewrites packs only when it prunes, weekly, and then only once more than 5% of the
space is unused, so the old versions a lock keeps are a small share of a household's backup. What
it means is that something backed up by mistake stays, and is billed, for 30 days, and nothing
shortens that. Changing the period changes what new versions get, never one already written.

### When a lock runs out

A lock protects a version until its date, and no longer. restic writes a pack once and every later
snapshot goes on using it, so most of a backup is packs older than the lock period, and what
protects those is `disable_delete_version`: the host's key can hide them behind delete markers, which
is all restic needs, but not destroy them.

Tested on 20 December 2026, on versions whose compliance lock had just run out. The host's key was
refused deleting one by itself (`AccessDenied`, 403) and two in one request (`AccessDenied` for
each), and all three were still there. A key without the option destroyed a version in the same
state, so it was the option that held. `services/backup/scripts/try-setup.mjs` runs this again,
through the service's own code.

Two things to keep in mind:

- **It's one option on one key**, which didn't hold two months earlier. The nightly check tries it
  (below). Should it ever stop holding, the fallback is to keep locks rolling: the service pushes
  out the lock on every version a snapshot still uses before it runs out, one request per object
  every few weeks, tens of thousands for a large backup.
- **Keys made before the change** haven't been tried. A host that has had its key since before
  20 December 2026 should be given a new one (`POST /api/host/storage` replaces it).

### The expiry rule

A lifecycle rule on every bucket removes a version a set number of days after it's replaced or
deleted, once its lock allows, along with delete markers with nothing behind them. iDrive accepts
the rule and reads it back, but drops the part that would clear unfinished uploads. It says it
doesn't charge for those, so nothing needs to clear them.

iDrive acts on it. In the spike, 181 MB of old versions under a one-day lock and a one-day rule
were still there 27 hours after they were replaced and gone by 51, and the account's storage went
down with them; an account that had turned read-only had its old versions cleared the same way.
As on S3, a version becomes due for removal at the first midnight UTC after both its days and its
lock are up, and is removed some time after that, when iDrive gets to it: within a day in the
spike, though iDrive promises no time. So an old version stays, and is billed, somewhat past its
30 days, and the service needs no job of its own to delete expired versions.

### What the service watches

The host's key can change the bucket's **default** lock period. That only governs what's written
next, not any version already written, but a compromised host could quietly stop locking new
backups. So every night the service reads back each bucket's object lock (compliance, the chosen
period), versioning and expiry rule, puts right anything that has changed, and raises an alert,
since a change means a host's key has been used against its own bucket.

iDrive has no way to deny a key this, so noticing is all there is. Two more things are watched the same
way: that a host's key still can't destroy a version whose lock has run out, and that a backup hasn't
been hidden.

**Whether a key can destroy old versions** is tried on a bucket of the service's own, never a
household's, in one account that's kept for it. A few versions are locked for ten seconds, and once
the locks have run out, a key made as a host's is tries to destroy them. A key without
`disable_delete_version` has to manage it first, or the night has shown nothing, and the versions only
count as having held if the store refused, not just because they're still there.

**Whether a backup has been hidden.** The service can't open a backup, but restic keeps its `config` and
one object for each snapshot under names of their own. The `config` is written once, so any delete
marker on it, or a second version over it, is somebody's doing. Snapshots are hidden by the host
itself, every night, when it tidies. How many says little: one or two as a rule, and weeks of them at
once when tidying has been failing. So there's no number to stay under. What's checked is what's left,
since tidying only hides a snapshot that is:

- not the last of its day, so a later one from that day still shows, or older than the seven days kept;
- and the same for its week, and the four weeks kept;
- and the same for its month, and the twelve months kept.

A hidden snapshot that any of those doesn't account for was hidden by something else. Two things are
allowed for, because the service can't see them: the host's time zone, and how long before it was
finished a backup was begun. Tried on 90,000 simulated nights, of hosts that were switched off for
weeks, backed up by hand at odd hours or failed to tidy for a month, it was never wrong about one.
Hiding the newest snapshots, all of them, or all but the newest was always noticed, and hiding all
but the last week was missed 3 times in 11,000. What it can't see is one night hidden with the next
still there, or packs hidden and snapshots left. What the host keeps is set in `BackupPolicy`, and a
test holds the two together.

**What the operator is told** is an email for each of: a changed bucket, locks that are too long or too
short, a hidden backup, a key that can destroy old versions, a household's setup that has failed
three times and is still failing, and a check that has gone two nights without being finished, whatever
the reason, since a watch that has stopped looks just like one with nothing to report. It names the household by its id. Something
new is told at once, and so is something that has got worse, like more snapshots hidden than before, or
that has happened again the next night. Something that only goes on is told again once a week. Either way, a repeat says so, and when it was first sent.
Something hidden is told with the day it's cleared for good, which is how long there is to roll back.

**A night is an hour of calls**, one a minute from 10:00 UTC, because a function has a minute. Each
takes whatever is left to check, three households at a time, and a check that isn't finished is
picked up where it stopped. One that fails is tried twice more that night, minutes apart, and holds up
no other. Each household is looked at with a full-access key made for it and removed after. Once
plans are sold, one call in three is for them alone, since a check needs most of a call to begin.

### Locks pushed further out

A lock can always be pushed later, and in compliance mode nobody can bring it back. So a
compromised host can lock things for far longer than the chosen period: by raising the default
and then writing, or by pushing out the lock date of versions already there. Resetting the default
doesn't undo either, and whatever is locked stays billed until its date.

- **It's bounded by the quota.** A host can't lock more than the account can hold, and an account
  that fills up turns read-only.
- **It's watched for.** The nightly check also reads the lock date of every version written since
  the night before, and of one older one in a hundred (up to ten in a small bucket). A date more than
  a day beyond its write time plus the chosen period means somebody pushed it out, and is told like a
  changed default. So is a new version locked for less, which means the default was changed and
  perhaps put back.
- **The way out is a new account.** Since nothing shortens a compliance lock, a poisoned account
  is replaced rather than repaired: the service makes a fresh one, the host backs up into it, and
  once the household has a good backup there, `remove_user` takes the old account with everything
  locked in it. Any history only the old account held goes with it, so this is a decision for the
  household, made with them, not something the service does by itself.

No key can be denied changing locks, which would have closed this off: iDrive says neither
`PutObjectLockConfiguration` nor `PutObjectRetention` can be held back from one.

### Rolling back

After a compromise, the service makes each object's last version from before it current again:
it lifts the delete markers placed since, and copies back any object overwritten since. That needs
the service's key, not the backup's password, and leaves restic seeing every snapshot from before
the compromise; anything the attacker wrote is extra snapshots to ignore. The spike did the
simple form of this, lifting markers after a wipe, and restored every file.

## Encryption and the recovery kit

restic encrypts everything on the host, names included, before it leaves. iDrive and Uncloud see
only sizes and times. The password is kept on the host, sealed with `host.key` like connector
tokens.

A backup exists for the day the host is gone, so the password can't live only there. On joining,
the administrator gets a **recovery kit**: the password, and a recovery token the service accepts
in place of the lost host's credential, thirty characters in groups of five. The service keeps
only the token's hash. The kit is shown once, with a button to download it as a text file, and
Settings says when the kit in use was made, or that there isn't one yet; a host that joined
before kits existed makes one there.

On a new computer, "Use your recovery kit" in Settings takes the token and the password, and
recovery is two steps, so a mistyped password never costs the household the host it has. The
token lets the new computer in **provisionally**, with a credential of its own, and the
household's storage to try the password on; the household's other computers stay until it confirms.
Once the password opens the backup, the new host confirms, and only then does the service revoke
the household's other hosts and remove their e2 keys, so a stolen computer's key stops reaching
the bucket; a key iDrive couldn't remove at once is tried again until it's gone. If the password
doesn't open it, or there's no backup there to try it on (wiped, or never made), the new host
withdraws, which retires only itself, and forgets it joined so the
kit can be typed in again; the token goes on working until a new kit replaces it, which also
retires a recovery still under way with the old one. A provisional
host that neither confirms nor withdraws stops working after an hour, and the night retires it
and its key. Only one recovery is under way at a time: a new one, or a new kit, retires any earlier
provisional host and its key. Backing up starts
**paused**, so nothing on the new computer is added to the backup before what's needed from it
has been got back. Settings then offers to rebuild the host from the backup (The host), or to
resume once what's needed has been got back from Backups. In the beta the kit alone is enough; once
there are Uncloud accounts, rebuilding a host will also need the account's sign-in.

While the host is alive it can make a new kit, which retires the old token. It keeps the same
password for now, so a lost kit's password goes on opening the backup to anybody who can also
reach the bucket; giving a new kit a new password too (`restic key add`, `key remove`) is still to
do. Whether to offer an opt-in recovery copy held by Uncloud is undecided.

## Over quota, unpaid, and cancelled

- **Quota** is the account's e2 quota with enforcement on (`edit_user`). Once iDrive counts usage
  past it, the account turns read-only. In the spike that took somewhere between ten minutes and
  8.5 hours, and a host can upload past the quota in the meantime, so the service leaves headroom.
- **Read-only** refuses new writes with `AccessDenied` (403) and still serves reads, so a
  household over quota, or whose payment has failed, can still restore. That makes read-only, not
  disabling the account, the first response to both. In the spike an account over its quota stayed
  that way for the three days it was watched, refusing every write and serving every read.
- **What's bought sets the quota**: 1,000 GB for each TB. A household that isn't paid up gets a quota
  of 1 GB instead, which is what turns its account read-only. The host doesn't wait to be refused:
  it asks the service how its plan stands (`GET /api/host/plan`) before each nightly backup, and
  doesn't start one while the plan is full, unpaid or ended.
- **A payment that fails** changes nothing for 14 days, while Stripe tries the card again and Settings asks
  for a new one. After that the account is read-only until it's paid.
- **A plan that's been canceled** runs to the end of what's been paid for. Then backups stop, and
  restores go on for 30 days (`KEEP_DAYS` in `services/backup/lib/plans.mjs`). After that the night
  disables the account (`disable_user`), which can be undone, and tells the operator. Buying again
  from Settings opens the same backup again.
- **Removing an account** is `remove_user`, by a person, after that. It removes the account and its
  data at once: 9.3 to 16.5 seconds in the spike, locked data included, which iDrive confirms is how
  it's meant to work. Because it ignores object
  lock, it is the one thing that can destroy a backup, and it's the reseller token that can do it.
  So the service never removes a household's account by itself. The token goes nowhere but the
  service.

## Usage and billing

A household pays through one Stripe subscription, whose quantity is its number of TB, from 1 to 5. The
prices are in [`landing/pricing.md`](../landing/pricing.md#uncloud-backup). There are two ways to buy:

- **In Settings → Backup.** The host makes a secret, starts a checkout with it
  (`POST /api/checkout`) and opens Stripe's page. It keeps the secret, sealed, and asks every few
  seconds whether it's been paid (`POST /api/checkout/claim`), or every minute if nobody has the page open. Once
  it has, the household is made and backup is on: there's no code to type.
- **On `/backup-pricing`.** The buyer gets a code, on the page after paying and by email, and
  enters it in Settings → Backup, as with an operator's invite.

If a purchase made in Settings hasn't been claimed an hour after it's paid, because the host was
off, say, the buyer is emailed a code for it too, so money is never taken for nothing. Paying twice for
one household raises an alert for the operator to refund.

Stripe tells the service about payments and changes (`POST /api/stripe/webhook`), but events come
late, twice and out of order, so one only says which subscription to look at: what's kept is what Stripe answers
when asked. The night asks again about anything whose time has come. A payment made in Stripe's
test mode never opens a backup on the live service. Changing the size or the card, and canceling, happen on Stripe's
own page, which **Manage plan** in Settings opens.

### What iDrive reports and charges

`/users` (`storage_used`), `usage_stats` (by day) and `bucket_stats` all agree with what the bucket
holds once they catch up, which took up to 8.5 hours. Right after a backup they report nothing, and
`bucket_stats` says a new bucket doesn't exist, as iDrive documents. Old versions count: an account
holding 53.8 MB of current objects and 181 MB of old versions showed `storage_used` 234.8 MB, and
53.8 MB once the expiry rule had removed them. `usage_stats`, by day, lags: it still showed 234.8 MB
for the day they went.

iDrive bills the reseller, not the household, on the average over 30 days of each day's highest
storage, all households together. Old versions and delete markers count; unfinished uploads don't. A
day's highest is what counts, so a prune that rewrites a lot costs something even where it ends up
smaller. The smallest reseller plan was 50 TB at $222.75 a
month (or $2,227.50 a year, the first year half off), with use beyond it at $0.005 per GB a month.
That's paid whatever the number of households. If iDrive's payment from the reseller fails, the
reseller API answers `payment_failed`, so one lapsed card would touch every household.

## The host

restic is carried with the app and run by the server as a child process, as Syncthing is. Its
pinned binary comes from `scripts/fetch-restic.sh`.

- **Joining.** An administrator pays in Settings (`POST /api/host/backup/checkout`), or enters the
  code from a purchase or an invite (`POST /api/host/backup/account`). The host
  registers with the service, with a credential it made and kept beforehand, so an answer that got
  lost can be asked for again. A host that joins by paying shows its recovery kit when somebody
  next has the page open, never while nobody's looking. With a code, it makes the password its backup is encrypted with, and answers with
  it straight away, once, for the administrator to keep: nothing that could fail or be given up on
  comes before it. Then it asks for the household's storage in the background, at once and as
  often as the service says until it's ready, whether or not nightly backups are on. Backups start
  going there without a restart, the first a few minutes after it arrives. The host's credential,
  the password and the storage key are kept in its settings, sealed with `host.key`.

- **Nightly backups** of everyone's folders, plus a consistent copy of the control database
  (SQLite's online backup, not a copy of the live file) and `host.key`, each person's calendars
  copied the same way ([`calendar.md`](calendar.md#where-its-kept)), and the password vault
  for a host that has one ([`vault.md`](vault.md)): its database copied the same way, its key and
  its attachments, staged with the host. Not `.homebase/index.db`, `.homebase/files.db` or `.homebase/previews/`, which
  are rebuilt, or `.homebase/uploads/`, or the vault's icon cache.
- **An added drive** ([`technical.md`](technical.md#an-added-drive)) is in the same backup. A backup made while it's
  away says so, counts as partial, and is tagged `drive-away`: such backups are thinned by themselves, so however many
  there are they never push out one that has the drive in it. One where the drive goes partway, back by the end or not, is
  made again without it, before anything older is thinned. Restoring puts things back on the drive; while it's away they
  come back to "<drive name> from backup" on the main drive instead. A rebuild doesn't need the drive: what was on it becomes an ordinary folder of the same name on the
  new computer's own, which needs room for it, and syncs from then on like any other.
- **Pruning, lightly and seldom.** Under object lock every object a prune rewrites leaves its old
  copy behind, locked and billed. restic's default of tolerating 5% unused space keeps rewrites
  rare. Forcing them (`--max-unused 0`) turned 181 MB of a 235 MB backup into old versions.
- **Time limits on restic.** Asking whether an object behind a delete marker is there (HEAD) gets a
  405 from iDrive where S3 says 404; restic doesn't recognise it and retries for about fifteen
  minutes. So the host gives each restic command a limit.
- **Never starting over.** The host makes a repository in storage that has none, which is right the
  first time and never again. A backup whose `config` has been hidden looks the same once the store
  answers 404 for it, as iDrive already does to a GET, and a new one made over it would say it had
  succeeded every night while the old versions behind it expired. So the host keeps every storage it has
  had a backup in, and if there's none there any more it backs nothing up and says the backup is
  missing. Until it's back, mail isn't taken off anybody's provider either, since that counts on
  there being a backup. A household given a new account has new storage, where it starts afresh.
- **Verifying the backup** (`POST /api/host/backup/check`, the Backup panel's "Verify the
  backup"). A restore, but not into place: nothing anybody has is changed.
  The newest backup is restored into a folder of its own beside the host's settings, whole if it's
  under 2,000 files and 2 GB, otherwise a random sample within that, a different one each time.
  Each file is compared with the one here, byte for byte, and so is `host.key`. Then it's all taken
  away. A file changed or gone since the backup isn't a fault, only nothing to compare with; one
  that's unchanged here but came back different, or didn't come back, is. The answer is counts,
  never names, since whoever looks after the host isn't meant to read everybody's files.
- **Restoring from My files.** Everybody can look in the backups for their own files (Backups,
  beside the Bin): pick a backup, go into a folder, and restore a file or folder. It comes back
  where it was, the folders above it made again if they've gone, and whatever is there now is
  kept, so what comes back beside a newer copy becomes "name 2", as the Bin does. It's restored
  out of sight in the account's own `.homebase` folder first, on the same drive, so putting it in
  place is a rename, and refused before anything is fetched if there isn't room. The account's
  folder is found from the session, never the request, so nobody can name anybody else's.
  **Restore all** (`POST /api/backups/{id}/restore-all`) does the same for everything in the folder
  showing, but fills in rather than copies: what's gone comes back where it was, and a file that's
  changed since stays, with the backup's copy beside it as "name 2". A file that's here as the backup
  has it (the same size and modified time, as the check compares) is left alone and not fetched,
  nor is a file or folder whose copy an earlier restore already put beside whatever has its name
  now, so running it twice brings nothing the second time. A folder with nothing of it left here is fetched whole. Nothing hidden at the top
  of the folder comes back, as the page doesn't show it, which keeps the account's `.homebase` and
  `.mail` out; something hidden further in that's here already stays as it is, with nothing beside
  it. The answer is counts of files, not names: back where they were, beside a newer copy, and
  already as they were, and of folders that came back with no files in them. Like a restore of a few things, it's one request: closing the page stops it,
  and nothing is put in place until everything asked for has been fetched.
  Under the files, the page says what else of theirs the backups keep, which comes back only with
  the whole host: their mail (the accounts' addresses; the copy is in their folder, but hidden) and
  the password vault, their own or, to an administrator without an account in it, the household's.
- **Rebuilding a host from its backup** (`POST /api/host/backup/rebuild`, "Rebuild from the
  backup" in Settings). Offered on a host that has taken a lost one's place with its kit and hasn't
  backed up since: whoever is setting the new computer up has made an account on it to reach
  Settings, and nothing on it is anybody's yet. The newest backup is restored whole into a hidden
  folder in the host's folder, on the same drive, and refused before anything is fetched if there
  isn't room. Its control database and `host.key` are made ready beside the host's own settings,
  with this host's folder in place of the lost one's, and without the computers paired with the
  lost host: they were paired with its Syncthing, which isn't in the backup, so each is paired
  again. No backup is made from then on, since it would be of the host being replaced. Then
  Uncloud stops, and the Mac app or launchd starts it again. As it starts, before anything opens
  them, it carries this host's place in Uncloud Backup into the backup's database (sealed again
  with the backup's `host.key`, and no longer paused: the lost host's place in it was revoked when
  this one took over), moves its own database, `host.key` and password vault aside, puts the
  backup's in their place, and does the same with everybody's folders. All of these are renames. Each step is
  written down as it's done, so a start that's interrupted carries on from where it got to, and
  one that fails stops Uncloud starting rather than leave it half one host and half the other.
  So does the host's folder not being there yet, as an external drive may not be as the computer
  starts: nothing is swapped until it is, and whatever starts Uncloud tries again.
  Everybody then signs in with the account they had; the one made to get to Settings is gone.
  What was here is kept, in `before-rebuild-<time>` beside the settings and
  `.uncloud-before-rebuild-<time>` in the host's folder. A rebuild that can't be finished changes
  nothing, and says why.
- **Restores without a lock** (`--no-lock`), since taking one is a write and a read-only account
  refuses it.
- **A 403 on upload is asked about, not assumed.** A full account answers 403, but so do a
  revoked or wrongly scoped key, a disabled account and a failed signature. So the host asks the
  service, which reads the account's state from iDrive: only when the account is over quota and
  read-only does Settings say storage is full. Otherwise it reports the failed backup as it is, a
  key that no longer works included, which the host replaces through the service.

Upload speed from a home connection varied between 10 and 146 Mbit/s across the runs. A first
backup of a household's library is a matter of hours to days, and Settings shows its progress.

## The service

A Vercel project of its own, **uncloud-backup**, deploying from `services/backup/`, so the reseller
token is in no other project's environment and no deployment of the landing page can reach it.

- **Postgres**, from Vercel's marketplace, for households, hosts, the state of each setup job,
  invite codes, and what each household has bought.
- **Functions** for: starting a checkout and claiming it, and hearing from Stripe; redeeming a code and registering a host; handing a host its endpoint,
  bucket and key; replacing a host's key; and the rollback. Each setup step finishes within a
  function's time, the longest seen being 44 seconds, and a job resumes where it stopped.
- **Vercel Cron** for the nightly work: checking every bucket's protection ("What the service
  watches"), and how each plan stands, closing backups whose plan ended 30 days ago.
- **Email** to the operator, through Mailtrap, as the landing project sends its own.
- **The reseller client** is `tools/idrive-spike/reseller.mjs`, written to become this.

Households join by paying ("Usage and billing"), or with an invite code, which pays for nothing
and is for people the operator chooses. The operator makes one, which is kept only as a
hash and works once; a host uses it to make its household and itself. Either way the host has a
credential of its own, kept only as a hash too, which it sends with everything after. Uncloud accounts
come later.

A household's storage is set up when its host first asks for it (`POST /api/host/storage`). Each
request takes the setup as far as a function's time allows, from wherever it stopped, and answers
202 until it's done; then the host gets its key. A lease on the household keeps two requests from
setting it up at once. The account is `household-<id>@uncloud.life`, with a password nobody keeps
and a quota of what the household has bought, or 1,000 GB if it was invited. The bucket is `uncloud-<household>`. The service's key is
made for each go and removed when it's done, so the service holds no key to anybody's bucket between
requests. The operator sees every household's setup, and the last thing that went wrong with it, at
`GET /api/operator/households`.

## iDrive's quirks

| Where S3 would | iDrive | What we do |
| --- | --- | --- |
| Honour `disable_delete_version` | Didn't in October 2026, does since December; keeps the key off lifecycle rules too | Object lock as well, and a check that it still holds |
| Refuse moving a governance lock without the bypass permission | Allows it when bypass is asked for, though said to be fixed | Compliance mode |
| Refuse deleting a locked version with `AccessDenied` (403) | `InvalidRequest` (400), "Object is WORM protected" | Judge by listing the bucket, not by the code |
| Answer a read behind a delete marker with 404 | 404 to a GET, still 405 to a HEAD, though said to be fixed | Time limits on restic, and never starting over |
| Keep a lifecycle rule as given | Drops `AbortIncompleteMultipartUpload` | Nothing: unfinished uploads aren't charged |
| Count usage at once | Up to 8.5 hours later | Headroom on quota; never bill from a fresh reading |
| Let a key be denied changing locks | No way to, iDrive says | Nightly check; a new account if one's poisoned |

Requests that need a checksum (lock settings, retention, versioning, lifecycle) are sent with
`Content-MD5`, which iDrive accepts.

## Still open

- **For iDrive**, after its answers of December 2026:
  - Does `disable_delete_version` now hold for keys made before it changed?
  - Is 100 users a limit, or can a reseller pay for more, as its FAQ says?
  - What are the reseller API's rate limits? It says there are some.
  - The governance bypass and the 405 to a HEAD are still there, though both were said to be fixed.
- **How long an ended plan's backup is kept.** 30 days for now, which hasn't been decided.
- **An opt-in recovery copy held by Uncloud**, or none.

## What's left

Everything not built yet, by when it's needed. The questions above are what's not yet *known*;
this is what's not yet *done*.

### Before any household but ours joins

- [x] **Close the expired-lock gap** ("When a lock runs out"). A host's key could destroy any version
  whose lock had run out, which is most of a backup. `disable_delete_version` now stops it.
- [ ] **New keys for hosts that joined before 20 December 2026**, in case it doesn't for theirs.
- [x] **Never start a new backup over one that's gone missing** ("The host").
- [x] **The nightly protection check** ("What the service watches"). Run against iDrive itself on
  20 December 2026 (`services/backup/scripts/try-nightly.mjs`): a quiet night raised nothing, and after
  a host's key had changed its bucket, pushed out a lock and hidden its backup, each was noticed and
  the bucket put right.
- [x] **Somewhere for alerts to go.** An email to the operator, once `MAILTRAP_TOKEN` and
  `ALERT_EMAIL_TO` are set on the uncloud-backup project.
- [x] **Send iDrive our questions**, and write their answers in.

### Small fixes found along the way

- [x] **Registration safe to retry.** The host makes its credential itself and sends it, so the
  service recognizes a retry with the same code and credential.
- [ ] **A forgiving invite field.** Take a code pasted with its quotes or in its whole JSON line, not
  only the bare code.
- [ ] **The uncloud-backup project's ignore rule.** `ignoreCommand` in `services/backup/vercel.json`
  skips any build whose commit didn't touch the service, including a redeploy made to pick up a
  changed environment variable. Drop it, or redeploy the newest deployment that did build.
- [ ] **Replacing a key that stopped working.** A backup refused with 403 says only that it was
  refused. The host should ask the service how its account stands ("A 403 on upload is asked
  about, not assumed"): full and read-only, or a key to replace through `POST /api/host/storage`.
- [ ] **pg's sslmode warning** in the service's logs: say `sslmode=verify-full` in the database
  address, the behaviour it has now, before pg's next major version changes it.

### The rest of phase 1

- [ ] **Rolling back** a compromised bucket: lift the delete markers placed since, and copy back
  what was overwritten, with the service's key ("Rolling back").
- [x] **Closing** a household whose plan has ended: `disable_user` after 30 days, with an alert.
- [ ] **Removing** it: `remove_user` is still done by hand in iDrive's console.

### Phase 2, getting it back

- [x] **Restoring files from My files**, each person their own, under the Bin's rules.
- [x] **A recovery kit**: the backup's password and a recovery token the service takes in place of
  a lost host's credential. Today the password is shown once, at joining, and there's no token.
  It should be possible to make a new kit any time the host is alive, retiring the old.
- [ ] **A new password with a new kit** (`restic key add`, then `key remove`), so a lost kit's
  password stops opening the backup too, not only its token.
- [x] **Rebuilding a host from its kit**: a new computer joins with the token, gets a key, and
  restores the control database, `host.key` and everybody's files.
- [ ] **Rebuilding from an older backup** than the newest. The host takes any of its backups;
  Settings offers only the newest, which on a host that hasn't backed up since is the lost one's last.
- [ ] **Clearing away what a rebuild set aside**, the new computer's own database, `host.key` and
  folders, once it's plainly not wanted. Today it stays until somebody removes it.
- [ ] **Folders on the lost computer**: the places people brought files in from come back with the
  accounts, pointing at paths on the lost computer, which the new one may not have. Remote access
  keeps what it was set to, but its tunnel's identity is kept with the settings, not in the backup.

### Phases 3 and 4

- [x] Billing, pricing, and read-only on failed payments. Not yet tried against Stripe itself.
- [ ] Uncloud accounts.
- [ ] Paying from the iPhone app.
- [ ] More than 100 households, whichever way iDrive says that works ("One account per household").
- [ ] Regular kit checks, a kit per administrator, a region per household, verifying the backup on
  a schedule, and the opt-in recovery copy if there is one.

## Phases

1. **Phase 0, the spike.** Done. Its last measurements (14 to 17 October) showed old versions
   billed, the expiry rule removing them, and read-only holding.
2. **Phase 1, a backup that runs.** On the host: restic carried, the engine above, a Backup panel
   in Settings. In the service: invites, setting up accounts, the nightly check, the rollback and
   delayed removal. Tested with a few households before anything is sold. Built so far: restic carried
   and the engine; the service with its invites, and setting up accounts and handing out hosts'
   keys; a host joining with an invite and backing up where it's sent, and checking its backup by
   restoring it; the nightly check. Phase 2's restoring from My files, recovery kit and rebuilding a
   host are built.
3. **Phase 2, getting it back.** Restoring files from My files under the Bin's rules, and
   rebuilding a host from its recovery kit.
4. **Phase 3, selling it.** Uncloud accounts, billing, read-only on failed payments, and the
   pricing page.
5. **Phase 4, hardening.** Regular kit checks, a kit per administrator, a region per household,
   automatic restore tests, and the opt-in recovery copy if there is one.
