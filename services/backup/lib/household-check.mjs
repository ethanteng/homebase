// Every night, each household's bucket is looked over (docs/backup.md, "What the service watches" and
// "Locks pushed further out"): that it's still protected, that its backup hasn't been hidden, and
// that nothing in it is locked for longer, or less, than it should be. No key can be kept from doing
// any of that to its own bucket, so seeing that one has is the only defence there is.
//
// The first two are a few requests. The last is a request for every version written since the night
// before, so a bucket is read a page at a time and a check can take more than one call (checks.mjs).

import { GetObjectRetentionCommand, ListBucketsCommand } from "@aws-sdk/client-s3";
import { clear, day, expiresOn, raise } from "./alerts.mjs";
import { claimCheck, eachOf, failCheck, finishCheck, leaveCheck, nightOf, saveCheck, withKeys } from "./checks.mjs";
import { inspectBucket, LOCK_DAYS, protectBucket } from "./protection.mjs";
import { lookAtBackup } from "./restic.mjs";
import { errorLabel, versionsPage } from "./s3.mjs";
import { loadHousehold, problemIn } from "./setup.mjs";

const HOUR = 3_600_000;
const DAY = 24 * HOUR;

/** Households looked at side by side in one call. iDrive limits how fast it's asked, though not by how much it says. */
const AT_ONCE = 3;
/** What a go needs left of a call to be worth starting: a key made and waited for, and a page. */
const GO_NEEDS = 30_000;
const PAGE_NEEDS = 15_000;
/**
 * New versions looked at before writing down how far it has got: four rounds of requests at most, so
 * even slow ones get somewhere. A page is a thousand versions, and only one with more new ones than
 * this, after a first backup or a big one, is taken in parts.
 */
const STEP = 100;
const LOCKS_AT_ONCE = 30;
/** Older versions are picked afresh every night: one in a hundred, or up to ten from a bucket of one page. */
const SAMPLE_ONE_IN = 100;
const SMALL_BUCKET_SAMPLE = 10;
/**
 * How far a lock may be from where it should end. A version's time and its lock's are set moments
 * apart, or as long as a slow upload takes. Nobody gains anything by moving a lock less than a day.
 */
const SLACK = DAY;

const FOUND_HERE = ["bucket", "config", "snapshots", "long locks", "short locks", "unchecked"];

/** Checks households until they're all done for tonight or time is short. One that fails stops no other. */
export async function checkHouseholds(db, idrive, { now, until }) {
  await db.query(`insert into checks (id, household_id, added_at)
    select id::text, id, $1 from households where ready_at is not null and disabled_at is null on conflict do nothing`, [now]);
  const done = { finished: 0, unfinished: 0, failed: 0 };
  await Promise.all(Array.from({ length: AT_ONCE }, async () => {
    while (Date.now() + GO_NEEDS <= until) {
      const check = await claimCheck(db, now);
      if (!check) return;
      const outcome = await go(db, idrive, check, { now, until }).catch((error) => {
        console.error(`Checking household ${check.household_id}: ${problemIn(error)}`);
        return "failed";
      });
      done[outcome] += 1;
    }
  }));
  return done;
}

/** One go at a household, with a key of the service's own that's made for it and removed after it. */
async function go(db, idrive, check, { now, until }) {
  const household = await loadHousehold(db, check.household_id);
  let start;
  try {
    // Not done until the key is gone, however the rest went.
    start = await withKeys(idrive, { email: household.account_email, storageDn: household.storage_dn },
      [{ name: `check-${household.id}`, options: { permissions: 2 }, probe: new ListBucketsCommand({}) }],
      until, (s3) => look(db, s3, household, check, { now, until }));
  } catch (error) {
    console.error(`Checking household ${household.id}: ${problemIn(error)}`);
    await failCheck(db, check, now, problemIn(error)).catch(() => {});
    return "failed";
  }
  if (!start) {
    await leaveCheck(db, check);
    return "unfinished";
  }
  await finishCheck(db, check, now, start);
  await clear(db, { household: household.id, kinds: FOUND_HERE, since: start }, now);
  return "finished";
}

/** Goes on with a check from wherever it stopped. Answers with when it began, or null if there's more to do. */
async function look(db, s3, household, check, { now, until }) {
  let progress = { start: now.toISOString(), ...check.progress };
  if (progress.looked !== nightOf(now)) {
    await lookAtProtection(db, s3, household, now);
    await lookForHidden(db, s3, household, now);
    progress = await saveCheck(db, check, { ...progress, looked: nightOf(now) });
  }
  // An hour back, in case iDrive's clock isn't quite ours.
  const since = check.finished_start && new Date(new Date(check.finished_start).getTime() - HOUR);
  while (!progress.listed) {
    if (Date.now() + PAGE_NEEDS > until) return null;
    progress = await readLocks(s3, household.bucket, progress, { since, now });
    await raiseLocks(db, household, progress, now);
    await saveCheck(db, check, progress);
  }
  return new Date(progress.start);
}

/**
 * The bucket's settings, read back and put right. It's written down before anything is put right: if
 * the call stopped between the two, the bucket would look as if nothing had happened.
 */
async function lookAtProtection(db, s3, household, now) {
  const problems = await inspectBucket(s3, household.bucket);
  if (!problems.length) return;
  const tell = (outcome) => raise(db, {
    household: household.id,
    kind: "bucket",
    said: `A host's key has been used to change its bucket: ${problems.join("; ")}. ${outcome}`,
    again: true,
  }, now);
  await tell("It isn't put right yet.");
  try {
    await protectBucket(s3, household.bucket);
  } catch (error) {
    await tell(`Putting it right failed: ${errorLabel(error)}.`);
    throw error;
  }
  const left = await inspectBucket(s3, household.bucket);
  await tell(left.length ? `It was put right, but still reads back wrong: ${left.join("; ")}.` : "It's been put right.");
}

async function lookForHidden(db, s3, household, now) {
  const { config, missing, shown } = await lookAtBackup(s3, household.bucket);
  const expires = (hiddenAt) => `What's hidden is cleared for good from ${expiresOn(hiddenAt)}.`;
  if (config) {
    await raise(db, {
      household: household.id,
      kind: "config",
      said: `restic's config ${config.what}, so nothing in the backup can be read.`,
      detail: config.hiddenAt && expires(config.hiddenAt),
    }, now);
  }
  if (missing.length) {
    await raise(db, {
      household: household.id,
      kind: "snapshots",
      said: "Snapshots its host would have kept are hidden.",
      detail: `${missing.length} of them, with ${shown} still there. ${expires(Math.min(...missing.map((one) => one.hiddenAt)))}`,
      severity: missing.length,
      critical: shown === 0,
    }, now);
  }
}

/**
 * The locks on the next page of the bucket, or as much of it as makes a step: of everything written
 * since the last check, and of a few older versions. Answers with the progress so far, what's been
 * found and where to go on from.
 */
async function readLocks(s3, bucket, progress, { since, now }) {
  let { versions, next } = await versionsPage(s3, bucket, { from: progress.from });
  const isNew = (version) => !since || version.LastModified >= since;
  const last = versions.filter(isNew)[STEP - 1];
  if (last && last !== versions.at(-1)) {
    versions = versions.slice(0, versions.indexOf(last) + 1);
    next = { key: last.Key, version: last.VersionId };
  }
  const fresh = new Set(versions.filter(isNew));
  const rest = versions.filter((version) => !fresh.has(version));
  const whole = !progress.from && !next;
  const older = sample(rest, whole ? SMALL_BUCKET_SAMPLE : Math.ceil(rest.length / SAMPLE_ONE_IN));
  const found = { long: 0, longFresh: 0, short: 0, ...progress.found };
  await eachOf([...fresh, ...older], LOCKS_AT_ONCE, async (version) => {
    const lock = await lockOn(s3, bucket, version);
    if (lock === "gone") return;
    const isFresh = fresh.has(version);
    const due = version.LastModified.getTime() + LOCK_DAYS * DAY;
    const ends = lock ? new Date(lock.RetainUntilDate).getTime() : 0;
    if (ends > due + SLACK) {
      found.long += 1;
      if (isFresh) found.longFresh += 1;
      if (!found.longest || ends > Date.parse(found.longest)) found.longest = new Date(ends).toISOString();
    } else if (isFresh && due - SLACK > now.getTime() && (ends < due - SLACK || lock.Mode !== "COMPLIANCE")) {
      found.short += 1;
    }
  });
  return { ...progress, found, from: next, listed: !next };
}

async function raiseLocks(db, household, { found }, now) {
  const versions = (count) => `${count} version${count === 1 ? "" : "s"}`;
  if (found.long) {
    await raise(db, {
      household: household.id,
      kind: "long locks",
      said: `Versions in its bucket are locked past their ${LOCK_DAYS} days. Nothing can shorten that, and they stay billed until it's over.`,
      detail: `${versions(found.long)} found, ${found.longFresh} of them new, locked as late as ${day(found.longest)}.`,
      again: found.longFresh > 0,
      lastsUntil: new Date(found.longest),
    }, now);
  }
  if (found.short) {
    await raise(db, {
      household: household.id,
      kind: "short locks",
      said: `New versions in its bucket aren't locked for their ${LOCK_DAYS} days.`,
      detail: `${versions(found.short)}.`,
      again: true,
    }, now);
  }
}

/** A version's lock, undefined where it has none, or "gone" if it was cleared away since it was listed. */
async function lockOn(s3, bucket, { Key, VersionId }) {
  try {
    return (await s3.send(new GetObjectRetentionCommand({ Bucket: bucket, Key, VersionId }))).Retention;
  } catch (error) {
    if (error?.name === "NoSuchObjectLockConfiguration") return undefined;
    if (error?.name === "NoSuchKey" || error?.name === "NoSuchVersion") return "gone";
    throw error;
  }
}

/** Up to `count` of these, picked at random. */
function sample(items, count) {
  const pool = [...items];
  for (let picked = 0; picked < Math.min(count, pool.length); picked += 1) {
    const other = picked + Math.floor(Math.random() * (pool.length - picked));
    [pool[picked], pool[other]] = [pool[other], pool[picked]];
  }
  return pool.slice(0, count);
}
