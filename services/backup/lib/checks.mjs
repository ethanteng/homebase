// How the nightly checks are shared out. Vercel stops a function at 60 seconds, so the night is an
// hour of calls, one a minute (vercel.json), and each takes whatever is still to be checked: a check
// is held while a call is at it, writes down how far it has got, and is picked up from there by the
// next. One that fails is tried again a few minutes later, and gets in no other's way.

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
  await held(db, check, "progress = $3::jsonb, tries = 0", [JSON.stringify(progress)]);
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

/** The checks, the service's own included, that have got nowhere tonight and didn't finish last night either. */
export async function uncheckedSince(db, now) {
  const lastNight = nightOf(new Date(now.getTime() - 86_400_000));
  const { rows } = await db.query(
    `select * from checks
     where tried_night = $1 and tries >= $2 and finished_night is distinct from $1
       and (lease is null or lease_until <= $3) and coalesce(finished_night, '') < $4`,
    [nightOf(now), TRIES, now, lastNight]);
  return rows;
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
