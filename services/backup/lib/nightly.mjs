import { day, raise, sendAlerts } from "./alerts.mjs";
import { before, uncheckedSince } from "./checks.mjs";
import { checkDeletion } from "./deletion-check.mjs";
import { checkHouseholds } from "./household-check.mjs";
import { removeRevokedKeys, retireLapsedRecoveries } from "./recovery.mjs";
import { codeSender } from "./code-email.mjs";
import { checkPlans } from "./plans.mjs";
import { BUDGET, describe, problemIn } from "./setup.mjs";

// The service's nightly work, run by Vercel Cron every minute for an hour (vercel.json). Each call
// does what's still to do tonight and has time for, and once it's all done the rest find nothing:
//
// - retires hosts that began a recovery and never finished it, and removes revoked hosts' keys;
// - looks over every household's bucket (household-check.mjs);
// - tries whether a host's key can destroy a version whose lock has run out (deletion-check.mjs);
// - looks for households whose setup keeps failing, and checks that aren't getting done;
// - puts right what a missed message from Stripe left behind, and closes backups whose plan ended
//   long enough ago (plans.mjs);
// - emails the operator what any of it found (alerts.mjs).

/** How often a setup has failed before it's the operator's business, and how lately it was tried. */
const SETUP_FAILURES = 3;
const SETUP_TRIED_WITHIN = 2 * 86_400_000;
/**
 * One call in this many is for plans alone. The checks need most of a call to begin (GO_NEEDS and
 * TRYING_NEEDS), so the two can't share one: a call cut short for plans would never check anything.
 */
const PLANS_EVERY = 3;
/** Kept back for a plan that's waiting on Stripe or iDrive when its time is up. */
const PLAN_FINISHES = 10_000;

export async function nightly({ db, idrive, stripe = null, env = {}, now = new Date(), until = Date.now() + BUDGET, fetchImpl = fetch }) {
  if (!db || !idrive) return { ran: [] };
  // Each job is on its own: one that fails, or iDrive not answering one, stops no other.
  const job = async (name, work) => {
    try {
      return { job: name, ...(await before(until + 5_000, work)) };
    } catch (error) {
      console.error(`The night's ${name}: ${problemIn(error)}`);
      return { job: name, stopped: true };
    }
  };
  const tidying = async () => [
    await job("lapsed recoveries", async () => ({ retired: await retireLapsedRecoveries(db, now) })),
    await job("revoked keys", () => removeRevokedKeys(db, idrive, { now })),
  ];
  const checking = !stripe || now.getUTCMinutes() % PLANS_EVERY !== PLANS_EVERY - 1;
  const [tidied, ...checked] = await Promise.all([
    tidying(),
    ...(checking ? [
      job("household checks", () => checkHouseholds(db, idrive, { now, until })),
      job("deletion check", () => checkDeletion(db, idrive, { now, until })),
    ] : []),
  ]);
  const stuck = await job("stuck", () => findStuck(db, now));
  const alerts = await job("alerts", () => sendAlerts(db, env, { now, fetchImpl }));
  // After the alerts, so nothing slow here holds them up. What it finds is sent by the next call.
  const plans = await job("plans", () => checkPlans(db, {
    stripe, idrive, sendCode: codeSender(env, fetchImpl), now, until: until - PLAN_FINISHES,
  }));
  return { ran: [...tidied, ...checked, stuck, alerts, plans] };
}

/** Setups that keep failing, and checks that haven't been finished tonight or last night. */
async function findStuck(db, now) {
  const { rows: households } = await db.query(
    `select * from households
     where ready_at is null and setup_problem is not null and setup_failures >= $1 and setup_tried_at > $2`,
    [SETUP_FAILURES, new Date(now.getTime() - SETUP_TRIED_WITHIN)]);
  for (const household of households) {
    const { step, problem } = describe(household, now);
    await raise(db, { household: household.id, kind: "setup", said: `Setting it up keeps failing, at the ${step} step: ${problem}` }, now);
  }
  // A household that's set up now, or has stopped asking, isn't stuck any more.
  await db.query("update alerts set cleared_at = $1 where kind = 'setup' and cleared_at is null and last_at < $1", [now]);

  const unchecked = await uncheckedSince(db, now);
  for (const check of unchecked) {
    await raise(db, {
      household: check.household_id,
      kind: "unchecked",
      said: `${check.household_id ? "Its bucket" : "Whether a host's key can destroy old versions"} isn't getting checked: ${check.problem ?? "there hasn't been time to finish"}`,
      detail: check.finished_night ? `Last checked on ${day(check.finished_night)}.` : "It never has been.",
    }, now);
  }
  return { setups: households.length, checks: unchecked.length };
}
