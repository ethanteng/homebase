// How the nightly checks are shared out. Vercel stops a function at 60 seconds, so the night is an
// hour of calls, one a minute (vercel.json), and each takes whatever is still to be checked: a check
// is held while a call is at it, writes down how far it has got, and is picked up from there by the
// next. One that fails is tried again a few minutes later, and gets in no other's way.

import { setTimeout as wait } from "node:timers/promises";
import { freshKey, removeKeysNamed } from "./idrive.mjs";
import { untilWorks } from "./s3.mjs";
import { LEASE_SECONDS } from "./setup.mjs";

/** How many goes in a row may get nowhere before a check is left for the next night. */
export const TRIES = 3;

/** The night a call belongs to: its date, UTC. */
export const nightOf = (now) => now.toISOString().slice(0, 10);

/**
 * Takes a check that's still to be done tonight, the one done longest ago first, or null when there's
 * none: the service's own ('deletion'), or else any household's.
 */
export async function claimCheck(db, now, { own = false } = {}) {
  const { rows: [check] } = await db.query(
    `update checks set lease = gen_random_uuid(), lease_until = $3, tried_night = $1,
       tries = case when tried_night = $1 then tries + 1 else 1 end
     where id = (
       select id from checks
       where (household_id is null) = $4
         and finished_night is distinct from $1
         and (lease_until is null or lease_until <= $2)
         and (tried_night is distinct from $1 or tries < $5)
       order by finished_night nulls first, lease_until nulls first, id
       limit 1 for update skip locked)
     returning *`,
    [nightOf(now), now, new Date(now.getTime() + LEASE_SECONDS * 1000), own, TRIES]);
  return check ?? null;
}

/** Writes down how far a check has got, if it's still this call's. */
export async function saveCheck(db, check, progress) {
  await held(db, check, "progress = $3::jsonb, tries = 0, problem = null", [JSON.stringify(progress)]);
  return progress;
}

/** Done for tonight. `start` is when this check began, for the next to go on from. */
export async function finishCheck(db, check, now, start = now) {
  await held(db, check,
    "finished_night = $3, finished_start = $4, progress = '{}', problem = null, tries = 0, lease = null, lease_until = null",
    [nightOf(now), start]);
}

/** Out of time: the next call carries on. */
export async function leaveCheck(db, check) {
  await held(db, check, "lease = null, lease_until = null", []);
}

/** Didn't work: tried again in five minutes, then ten. */
export async function failCheck(db, check, now, problem) {
  await held(db, check,
    "problem = $3, lease = null, lease_until = $4::timestamptz + greatest(tries, 1) * interval '5 minutes'",
    [problem, now]);
}

async function held(db, check, changes, values) {
  const { rows } = await db.query(
    `update checks set ${changes} where id = $1 and lease = $2 returning id`, [check.id, check.lease, ...values]);
  if (!rows.length) throw new Error("Another call has taken this check over.");
}

/**
 * The checks, the service's own included, that have gone two nights without being finished. Tonight
 * counts as one once its goes are used up. Before that there's still time, so only the two nights
 * before it do: that's what catches a check that gets a little further every night, or never gets its
 * turn, and so never uses up its goes. One that has never been finished counts from when it was added.
 */
export async function uncheckedSince(db, now) {
  const nightsAgo = (nights) => nightOf(new Date(now.getTime() - nights * 86_400_000));
  const { rows } = await db.query(
    `select * from (
       select *, coalesce(finished_night, to_char((added_at at time zone 'UTC') - interval '1 day', 'YYYY-MM-DD')) as last_night
       from checks) as check_nights
     where last_night <= $5
       or (last_night <= $4 and tried_night = $1 and tries >= $2 and (lease is null or lease_until <= $3))`,
    [nightOf(now), TRIES, now, nightsAgo(2), nightsAgo(3)]);
  return rows;
}

/**
 * Lends `work` keys of the service's own to a bucket's account, and takes them back however it went.
 * `wanted` is each key's name, options and a request that works once the key does; `work` gets a
 * client for each. Time running out stops the waiting but not iDrive, which can still be making a key,
 * so taking them back waits for that first: otherwise the key would turn up after it had looked.
 */
export async function withKeys(idrive, { email, storageDn }, wanted, until, work) {
  const account = { email, storageDn };
  const making = [];
  let result;
  let problem;
  try {
    result = await before(until, async () => {
      const clients = await Promise.all(wanted.map(async ({ name, options, probe }) => {
        const key = freshKey(idrive.reseller, account, name, options);
        making.push(key);
        const s3 = idrive.s3(storageDn, await key);
        await untilWorks(() => s3.send(probe), idrive.patience);
        return s3;
      }));
      // Given up on while the keys were being made, so they're on their way out again.
      if (Date.now() >= until) throw new Error("It ran out of time.");
      return work(...clients);
    });
  } catch (error) {
    problem = error;
  }
  // It goes on past its own time if it has to, for as long as the function is there. iDrive has answered
  // a removal with a 520 and been fine a moment later, which isn't worth doing the whole check again for.
  try {
    await before(until + 4_000, async () => {
      await Promise.allSettled(making);
      for (const { name } of wanted) {
        await upTo(3, idrive.patience.every, () => removeKeysNamed(idrive.reseller, account, name));
      }
    });
  } catch (error) {
    problem ??= error;
  }
  if (problem) throw problem;
  return result;
}

/** Waits for `work` until `deadline`, and no longer: a store that has gone quiet mustn't hold the rest up. */
export async function before(deadline, work) {
  let timer;
  try {
    return await Promise.race([
      work(),
      new Promise((_, reject) => {
        timer = setTimeout(() => reject(new Error("It ran out of time.")), Math.max(0, deadline - Date.now()));
      }),
    ]);
  } finally {
    clearTimeout(timer);
  }
}

/** Tries `work` so many times, a moment apart. */
async function upTo(times, every, work) {
  for (let tried = 1; ; tried += 1) {
    try {
      return await work();
    } catch (error) {
      if (tried === times) throw error;
      await wait(every);
    }
  }
}

/** Does `work` on every item, so many at once, and answers with the results in order. */
export async function eachOf(items, atOnce, work) {
  const results = new Array(items.length);
  let next = 0;
  await Promise.all(Array.from({ length: Math.min(atOnce, items.length) }, async () => {
    while (next < items.length) {
      const index = next++;
      results[index] = await work(items[index]);
    }
  }));
  return results;
}
