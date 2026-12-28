// What a household pays for, and what that gets it (docs/backup.md, "Usage and billing").
//
// A purchase starts as a row and a Stripe Checkout Session (startCheckout), from the price list on
// www.uncloud.life or from a host's Settings. Once Stripe says it's paid (fulfil), it's claimed: by
// the host that started it, with the secret only that host holds, or by whoever has the code the
// website shows and emails. Claiming makes the household. From then on the subscription decides the
// household's quota (settle): what was bought while it's paid for, and next to nothing when it isn't,
// which turns the account read-only, so backups stop and restores still work.
//
// Nothing here trusts a webhook's contents. Events come late, twice and out of order, so one only
// says which subscription to look at, and what's written down is what Stripe answers then.

import { createHash, createHmac } from "node:crypto";
import { raise } from "./alerts.mjs";
import { ServiceError } from "./http.mjs";
import { joinAs, newHousehold, registeredAs } from "./hosts.mjs";
import { listIn } from "./reseller.mjs";
import { problemIn } from "./setup.mjs";

/** The mark on everything sold here. The same Stripe account sells Uncloud Home (api/checkout.js). */
export const PRODUCT = "uncloud-backup";
/** The biggest plan sold without asking (landing/backup-pricing.html). */
export const LARGEST_TB = 5;
export const GB_PER_TB = 1000;
/**
 * The quota that makes an account read-only: iDrive has no switch for it, but does it to any account
 * holding more than its quota (docs/backup.md, "Over quota, unpaid, and cancelled").
 */
export const READ_ONLY_GB = 1;
/** How long backups go on after a payment fails: as long as Stripe's retries go on for. */
export const GRACE_DAYS = 14;
/** How long an ended plan's backup can still be restored from. */
export const KEEP_DAYS = 30;

const DAY = 86_400_000;
/** How often a checkout nobody has paid yet is looked up at Stripe, however often it's asked about. */
const LOOK_EVERY = 5_000;
const PLAN_RETRY = 5 * 60_000;
const PLAN_BATCH = 20;
const IDRIVE_TIMEOUT = 8_000;
const SITE = "https://www.uncloud.life";
/** Tells this checkout from others in Stripe's dashboard. */
const INTEGRATION = "uncloud-backup-qhvtzkwm";
const PAID = new Set(["paid", "no_payment_required"]);
const ENDED = new Set(["canceled", "incomplete_expired"]);
const ALPHABET = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

const hash = (value) => createHash("sha256").update(value).digest("hex");
const at = (seconds) => (Number.isFinite(seconds) ? new Date(seconds * 1000) : null);
const days = (from, count) => new Date(new Date(from).getTime() + count * DAY);
const iso = (value) => (value ? new Date(value).toISOString() : null);

/**
 * The code a purchase is claimed with, as an invite is typed. It comes from the session and a
 * secret, so the page and the email show the same one, and it can be sent again though only its
 * hash is kept.
 */
export function purchaseCode(session, secret) {
  const bytes = createHmac("sha256", secret).update("uncloud backup code\0").update(session).digest();
  return [...bytes.subarray(0, 16)].map((byte) => ALPHABET[byte % ALPHABET.length]).join("").match(/.{4}/g).join("-");
}

const codeHash = (session, secret) => hash(purchaseCode(session, secret).replaceAll("-", ""));

function choice({ tb, billed }) {
  const size = Number(tb);
  if (!Number.isInteger(size) || size < 1 || size > LARGEST_TB) {
    throw new ServiceError(400, "bad_request", `A plan is 1 to ${LARGEST_TB} TB.`);
  }
  if (billed !== "month" && billed !== "year") {
    throw new ServiceError(400, "bad_request", "A plan is billed by the month or by the year.");
  }
  return { size, billed };
}

/** A claim is the host's own secret, 256 random bits, so its plain hash is as good as anything slower. */
function claimHash(claim) {
  if (typeof claim !== "string" || !/^[A-Za-z0-9_-]{43,128}$/.test(claim)) {
    throw new ServiceError(400, "bad_request", "That isn't a checkout's claim.");
  }
  return hash(claim);
}

/**
 * Starts a checkout and answers with the address to pay at. `claim` is the secret of the host that
 * asked, if one did; `household` is that host's, if it's in one already.
 */
export async function startCheckout(db, stripe, { tb, billed, claim = null, household = null, now }) {
  const { size } = choice({ tb, billed });
  let customer = null;
  if (household) {
    const plan = await currentPlan(db, household);
    if (plan && !plan.ended_at) {
      throw new ServiceError(409, "has_plan", "This household already has a plan. Change it under Manage plan.");
    }
    customer = plan?.stripe_customer ?? null;
  }
  const { rows: [purchase] } = await db.query(
    `insert into subscriptions (created_at, live, household_id, renewal, claim_hash, tb, billed)
     values ($1, $2, $3, $4, $5, $6, $7) returning id`,
    [now, stripe.live, household, Boolean(household), claim === null ? null : claimHash(claim), size, billed]);
  const form = {
    mode: "subscription",
    "line_items[0][price]": stripe.prices[billed],
    "line_items[0][quantity]": String(size),
    "metadata[product]": PRODUCT,
    "metadata[purchase]": purchase.id,
    "subscription_data[metadata][product]": PRODUCT,
    "subscription_data[metadata][purchase]": purchase.id,
    integration_identifier: INTEGRATION,
    // A host is waiting to hear, so there's no code to show whoever paid from one.
    success_url: claim === null ? `${SITE}/backup-ready?session={CHECKOUT_SESSION_ID}` : `${SITE}/backup-ready`,
    ...(claim === null ? {
      cancel_url: `${SITE}/backup-pricing`,
      "custom_text[submit][message]": "We’ll email the code that turns your backup on to this address.",
    } : {}),
    ...(customer ? { customer } : {}),
  };
  const session = await stripe.createSession(form, purchase.id);
  if (!/^https:\/\//.test(session.url ?? "")) throw new Error("Stripe's session had no checkout address.");
  await db.query("update subscriptions set checkout_session = $2 where id = $1", [purchase.id, session.id]);
  return { url: session.url, expiresAt: iso(at(session.expires_at)) };
}

/**
 * Looks a checkout up at Stripe and, if it's been paid, writes the purchase down. Doing it again
 * changes nothing. Answers with how the checkout stands: `open`, `processing` (a bank payment that
 * takes days), `failed`, `expired` or `paid`, or null when it wasn't for a backup.
 */
export async function fulfil(db, stripe, sessionId, now, { paymentFailed = false } = {}) {
  const session = await stripe.session(sessionId);
  if (session?.metadata?.product !== PRODUCT || session.livemode !== stripe.live) return null;
  if (session.status === "expired") return { state: "expired" };
  if (session.status !== "complete") return { state: "open" };
  if (!PAID.has(session.payment_status)) {
    if (!paymentFailed) return { state: "processing" };
    await db.query(
      "update subscriptions set status = 'failed' where checkout_session = $1 and live = $2 and paid_at is null",
      [session.id, stripe.live]);
    return { state: "failed" };
  }

  const id = session.metadata.purchase;
  const purchase = await db.transaction(async (tx) => {
    // Paid for is paid for, whatever became of the row the checkout started with.
    await tx.query(
      "insert into subscriptions (id, created_at, live, tb, billed) values ($1, $2, $3, 1, 'month') on conflict (id) do nothing",
      [id, now, stripe.live]);
    // Held while Stripe is asked, so of two at once the one that writes last asked last.
    const { rows: [held] } = await tx.query("select * from subscriptions where id = $1 for update", [id]);
    // A renewal and closing storage must agree on which plan the household is on.
    if (held.household_id) await tx.query("select id from households where id = $1 for update", [held.household_id]);
    await tx.query(
      `update subscriptions set checkout_session = $2, code_hash = $3, stripe_customer = $4, email = $5,
         stripe_subscription = $6, paid_at = coalesce(paid_at, $7),
         claimed_at = coalesce(claimed_at, case when renewal then $7::timestamptz end)
       where id = $1`,
      [id, session.id, codeHash(session.id, stripe.codeSecret), idOf(session.customer),
        session.customer_details?.email ?? null, idOf(session.subscription), now]);
    const written = await copyFrom(tx, held, await stripe.subscription(idOf(session.subscription)), now);
    if (written.household_id && backsUp(written, now)) await clearRemoval(tx, written.household_id, now);
    return written;
  });
  return { state: "paid", purchase };
}

/** A household already in one can buy another plan in two tabs. The night notices. */
const PAID_TWICE = {
  kind: "paid twice", said: "It has more than one plan being paid for. Cancel and refund all but the newest in Stripe.",
};

const idOf = (value) => (typeof value === "string" ? value : value?.id ?? null);

/** Copies what Stripe says of a subscription onto its row. */
async function copyFrom(tx, held, found, now) {
  const [item] = found.items?.data ?? [];
  const tb = item?.quantity;
  const billed = item?.price?.recurring?.interval;
  const overdue = found.status === "past_due" || found.status === "unpaid";
  const ended = ENDED.has(found.status);
  const { rows: [written] } = await tx.query(
    `update subscriptions set
       status = $2, tb = coalesce($3, tb), billed = coalesce($4, billed), period_ends_at = $5, cancel_at = $6,
       past_due_since = case when $7 then coalesce(past_due_since, $8::timestamptz) end,
       ended_at = case when $9 then coalesce($10::timestamptz, ended_at, $8::timestamptz) end,
       synced_at = $8
     where id = $1 returning *`,
    [held.id, found.status, Number.isInteger(tb) && tb > 0 ? tb : null, billed === "month" || billed === "year" ? billed : null,
      at(item?.current_period_end), at(found.cancel_at) ?? (found.cancel_at_period_end ? at(item?.current_period_end) : null),
      overdue, now, ended, at(found.ended_at)]);
  return written;
}

/** Brings one subscription up to date with Stripe, if it's one of ours that's been paid for. */
export async function sync(db, stripe, subscription, now) {
  return db.transaction(async (tx) => {
    const { rows: [held] } = await tx.query(
      "select * from subscriptions where stripe_subscription = $1 and live = $2 for update", [subscription, stripe.live]);
    if (!held) return null;
    if (held.household_id) await tx.query("select id from households where id = $1 for update", [held.household_id]);
    const written = await copyFrom(tx, held, await stripe.subscription(subscription), now);
    if (written.household_id && backsUp(written, now)) await clearRemoval(tx, written.household_id, now);
    return written;
  });
}

/** The subscription a household is on: the one being paid for, or else the last there was. */
export async function currentPlan(db, household) {
  const { rows: [plan] } = await db.query(
    `select * from subscriptions where household_id = $1 and paid_at is not null
     order by (ended_at is null) desc, paid_at desc, id limit 1`, [household]);
  return plan ?? null;
}

/**
 * How a plan stands: `active`; `canceling`, paid for until it ends; `past_due`, a payment having
 * failed, with time left to put it right; `unpaid`, that time being up; or `ended`.
 */
export function standing(plan, now) {
  if (plan.ended_at) return "ended";
  if (plan.past_due_since) {
    return plan.status !== "unpaid" && days(plan.past_due_since, GRACE_DAYS) > now ? "past_due" : "unpaid";
  }
  if (plan.status !== "active" && plan.status !== "trialing") return "unpaid";
  return plan.cancel_at ? "canceling" : "active";
}

const backsUp = (plan, now) => !["unpaid", "ended"].includes(standing(plan, now));
export const quotaFor = (plan, now) => (backsUp(plan, now) ? plan.tb * GB_PER_TB : READ_ONLY_GB);

/** A household's plan for its host to show, with how much of it is used, or null if it has none. */
export async function describePlan(db, idrive, household, now) {
  const plan = await currentPlan(db, household);
  if (!plan) return null;
  const state = standing(plan, now);
  const { rows: [{ account_email: email }] } = await db.query("select account_email from households where id = $1", [household]);
  // How much is used is worth saying, but not worth failing to say the rest for.
  const users = email && idrive
    ? await idrive.reseller.users(email, AbortSignal.timeout(IDRIVE_TIMEOUT))
      .then((answer) => listIn(answer, "users"), () => [])
    : [];
  const user = users.find((one) => one?.email === email);
  const full = typeof user?.read_only_mode === "boolean" ? user.read_only_mode : undefined;
  const ends = plan.ended_at ?? plan.cancel_at;
  return {
    tb: plan.tb,
    billed: plan.billed,
    state,
    renewsAt: state === "active" ? iso(plan.period_ends_at) : null,
    endsAt: iso(ends),
    keptUntil: ends ? iso(days(ends, KEEP_DAYS)) : null,
    payBy: state === "past_due" ? iso(days(plan.past_due_since, GRACE_DAYS)) : null,
    usedBytes: Number.isFinite(user?.storage_used) ? user.storage_used : null,
    // Omitting an unknown reading also lets hosts that expect a boolean keep parsing the plan.
    full: backsUp(plan, now) ? full : false,
  };
}

/**
 * Gives a household the quota its plan now allows, here and at iDrive. The household is held while
 * iDrive is told, so of two at once the last to tell it is the last to have looked.
 */
export async function settle(db, idrive, household, now) {
  await reconcileHousehold(db, idrive, household, now);
}

async function clearRemoval(tx, household, now) {
  // A removal notice that hasn't been sent is no longer actionable after the plan is renewed.
  await tx.query(
    "update alerts set cleared_at = $2, untold = false where household_id = $1 and kind = 'removal' and cleared_at is null",
    [household, now]);
}

const expiredRetention = (plan, now) => plan.ended_at && days(plan.ended_at, KEEP_DAYS) <= now;

async function reconcileHousehold(db, idrive, household, now, { close = false } = {}) {
  if (close && idrive) {
    // Commit the attempt before the provider call. A renewal can then reopen storage even if
    // IDrive disabled it but we lost the response or couldn't commit disabled_at.
    await db.transaction(async (tx) => {
      const { rows: [held] } = await tx.query("select * from households where id = $1 for update", [household]);
      if (!held?.account_email || held.disabled_at || held.disable_pending) return;
      const plan = await currentPlan(tx, household);
      if (plan && expiredRetention(plan, now)) {
        await tx.query("update households set disable_pending = true where id = $1", [household]);
      }
    });
  }
  return db.transaction(async (tx) => {
    const { rows: [held] } = await tx.query("select * from households where id = $1 for update", [household]);
    const plan = await currentPlan(tx, household);
    if (!held || !plan) return {};
    const quota = quotaFor(plan, now);
    if (held.quota_gb !== quota) {
      await tx.query("update households set quota_gb = $2 where id = $1", [household, quota]);
    }
    const closing = expiredRetention(plan, now) && held.account_email;
    if (!closing) await clearRemoval(tx, household, now);
    // With no account yet, it's made with that quota (setup.mjs).
    if (!held.account_email || !idrive) return {};
    let settled = false;
    const reopening = (held.disabled_at || held.disable_pending) && backsUp(plan, now);
    if (reopening) {
      await idrive.reseller.enableUser(held.account_email, AbortSignal.timeout(IDRIVE_TIMEOUT));
      await tx.query("update households set disabled_at = null, disable_pending = false where id = $1", [household]);
      settled = true;
    }
    if (held.quota_set_gb !== quota && (!held.disabled_at || reopening)) {
      await idrive.reseller.editUser({ email: held.account_email, quota, enforce_quota: true }, AbortSignal.timeout(IDRIVE_TIMEOUT));
      await tx.query("update households set quota_set_gb = $2 where id = $1", [household, quota]);
      settled = true;
    }
    if (!close || !closing || (!held.disable_pending && !held.disabled_at)) return { settled };
    if (!held.disabled_at) {
      await idrive.reseller.disableUser(held.account_email, AbortSignal.timeout(IDRIVE_TIMEOUT));
      await tx.query("update households set disabled_at = $2, disable_pending = false where id = $1", [household, now]);
      // There's no looking over a bucket nobody can reach. It's added again if the backup is opened again.
      await tx.query("delete from checks where household_id = $1", [household]);
    }
    await raise(tx, { household, kind: "removal",
      said: `Its plan ended more than ${KEEP_DAYS} days ago, so its backup is closed. It's kept, and paid for, until you remove it.` }, now);
    return { settled, closed: !held.disabled_at };
  });
}

/** As `settle`, when whatever asked mustn't fail over it: the night puts right what's left. */
async function settleOrLater(db, idrive, household, now) {
  if (!household) return;
  try {
    await settle(db, idrive, household, now);
  } catch (error) {
    console.error(`Setting household ${household}'s quota, which the night will:`, problemIn(error));
  }
}

/**
 * What a Stripe event means here. Anything not about a backup is left alone. Throws when it couldn't
 * be dealt with, so Stripe sends it again. `sendCode` emails a purchase its code.
 */
export async function handleEvent(db, { stripe, idrive, sendCode, now }, event) {
  const object = event.data?.object;
  switch (event.type) {
    case "checkout.session.completed":
    case "checkout.session.async_payment_failed":
    case "checkout.session.async_payment_succeeded": {
      if (object?.metadata?.product !== PRODUCT) return;
      const { purchase } = (await fulfil(db, stripe, object.id, now, {
        paymentFailed: event.type === "checkout.session.async_payment_failed",
      })) ?? {};
      if (!purchase) return;
      await settleOrLater(db, idrive, purchase.household_id, now);
      // One started by a host is claimed by it. If it hasn't been in an hour, the night sends the code.
      if (!purchase.claim_hash) await emailCode(db, stripe, purchase.id, sendCode, now);
      return;
    }
    case "customer.subscription.updated":
    case "customer.subscription.deleted": {
      const plan = object?.id ? await sync(db, stripe, object.id, now) : null;
      await settleOrLater(db, idrive, plan?.household_id, now);
    }
  }
}

async function emailCode(db, stripe, id, sendCode, now) {
  return db.transaction(async (tx) => {
    const { rows: [purchase] } = await tx.query("select * from subscriptions where id = $1 for update", [id]);
    if (!purchase?.paid_at || purchase.code_sent_at || purchase.claimed_at || purchase.ended_at) return false;
    if (!purchase.email) {
      console.error(`Purchase ${id} has no email address to send its code to.`);
      return false;
    }
    await sendCode({ to: purchase.email, code: purchaseCode(purchase.checkout_session, stripe.codeSecret) });
    await tx.query("update subscriptions set code_sent_at = $2 where id = $1", [id, now]);
    return true;
  });
}

/** For the page after paying: the code, or why there isn't one to show. */
export async function codeFor(db, stripe, session, now) {
  if (typeof session !== "string" || !/^cs_[A-Za-z0-9_]{10,200}$/.test(session)) {
    throw new ServiceError(400, "bad_request", "That isn't a checkout.");
  }
  const { rows: [known] } = await db.query("select * from subscriptions where checkout_session = $1 and live = $2", [session, stripe.live]);
  if (!known) throw new ServiceError(404, "no_checkout", "Uncloud Backup doesn't know that checkout.");
  const { state, purchase } = known.paid_at ? { state: "paid", purchase: known } : await lookUp(db, stripe, known, now);
  if (state !== "paid") return { state };
  // A code that has been used opens nothing, so there's nothing left to show.
  return purchase.claimed_at ? { state: "used" } : { state, code: purchaseCode(session, stripe.codeSecret) };
}

/** `fulfil`, but asking Stripe about the same checkout only every few seconds. */
async function lookUp(db, stripe, purchase, now, retry = LOOK_EVERY) {
  const { rows: [due] } = await db.query(
    `update subscriptions set looked_at = $2
     where id = $1 and checkout_session is not null and paid_at is null and status not in ('failed', 'expired')
       and (looked_at is null or looked_at <= $3) returning id`,
    [purchase.id, now, new Date(now.getTime() - retry)]);
  // Until it's paid, its status is how it stood when Stripe was last asked.
  if (due) {
    const found = await fulfil(db, stripe, purchase.checkout_session, now);
    if (!found) throw new Error("Stripe returned a checkout outside this backup service.");
    if (found.state === "paid") return found;
    await db.query(
      `update subscriptions set status = $2 where id = $1 and looked_at = $3 and paid_at is null
       and status not in ('failed', 'expired')`,
      [purchase.id, found.state, now]);
  }
  const { rows: [latest] } = await db.query("select * from subscriptions where id = $1", [purchase.id]);
  if (latest.paid_at) return { state: "paid", purchase: latest };
  return { state: latest.status === "checkout" ? "open" : latest.status };
}

async function claimed(db, stripe, claim) {
  const { rows: [purchase] } = await db.query(
    "select * from subscriptions where claim_hash = $1 and live = $2", [claimHash(claim), stripe.live]);
  if (!purchase) throw new ServiceError(404, "no_checkout", "Uncloud Backup doesn't know that checkout.");
  return purchase;
}

/**
 * How the checkout a host started stands and, once it's paid, the host's place in a new household:
 * `{ state, registration }`. Asked again with the same credential, it answers the same.
 */
export async function claim(db, stripe, idrive, { claim: secret, name, credential, now }) {
  const known = await claimed(db, stripe, secret);
  const { state, purchase = known } = known.paid_at ? { state: "paid" } : await lookUp(db, stripe, known, now);
  if (state !== "paid") return { state };
  if (purchase.renewal) {
    await settleOrLater(db, idrive, purchase.household_id, now);
    return { state };
  }
  return { state, registration: await db.transaction((tx) => joinWith(tx, "id", purchase.id, { name, credential, now })) };
}

/**
 * Joins with a paid purchase, found by its `column`: a household made for it, or, when this
 * credential already did, the place it got then. Null when there's no such purchase to use.
 */
export async function joinWith(tx, column, value, { name, credential, live = null, now }) {
  const { rows: [purchase] } = await tx.query(
    `select * from subscriptions where ${column === "id" ? "id" : "code_hash"} = $1 and paid_at is not null
       and ($2::boolean is null or live = $2) for update`, [value, live]);
  const already = await registeredAs(tx, credential);
  if (already) return already;
  if (!purchase || purchase.claimed_at || purchase.ended_at) {
    if (column !== "id") return null;
    throw new ServiceError(409, "already_claimed", "That purchase has been used, or it has been canceled.");
  }
  const household = await newHousehold(tx, now, quotaFor(purchase, now));
  await tx.query("update subscriptions set household_id = $2, claimed_at = $3 where id = $1", [purchase.id, household, now]);
  return joinAs(tx, { household, name, credential, now });
}

/** Gives up on a checkout nobody has paid. One that has been paid can't be, and says so. */
export async function abandon(db, stripe, secret, now) {
  const purchase = await claimed(db, stripe, secret);
  if (!purchase.paid_at && purchase.checkout_session) {
    if (purchase.status === "failed" || purchase.status === "expired") return { state: purchase.status };
    try {
      await stripe.expireSession(purchase.checkout_session);
      return { state: "expired" };
    } catch (error) {
      // Stripe only expires a checkout that's still open. Which of the others it is decides this.
      const { state } = (await fulfil(db, stripe, purchase.checkout_session, now)) ?? {};
      if (state === "expired") return { state };
      if (state === "open" || !state) throw error;
    }
  }
  throw new ServiceError(409, "already_paid", "That payment has gone through, so it can't be canceled here.");
}

/**
 * The address of Stripe's portal for a household's plan: to change its card, its size, or anything.
 * The portal has to allow changing plans (services/backup/README.md); until it does, its first page
 * is still there.
 */
export async function portal(db, stripe, household, what) {
  const plan = await currentPlan(db, household);
  if (!plan?.stripe_customer) throw new ServiceError(409, "no_plan", "This household has no plan to manage.");
  const customer = { customer: plan.stripe_customer };
  const flow = {
    card: { "flow_data[type]": "payment_method_update" },
    size: {
      "flow_data[type]": "subscription_update",
      "flow_data[subscription_update][subscription]": plan.stripe_subscription,
    },
  }[what];
  if (flow) {
    try {
      return { url: (await stripe.portal({ ...customer, ...flow })).url };
    } catch (error) {
      if (error.status !== 400) throw error;
      console.error(`The portal can't open at "${what}", so it opens at its first page:`, error.message);
    }
  }
  return { url: (await stripe.portal(customer)).url };
}

/**
 * The night's part: codes nobody has been sent, what Stripe says of every plan in case a message
 * about it was missed, quotas iDrive hasn't been told, and backups whose plan ended long enough
 * ago. Those are closed, which can be undone, and the operator is told: only a person removes one.
 */
export async function checkPlans(db, { stripe, idrive, sendCode, now, until }) {
  const did = { codes: 0, checkouts: 0, looked: 0, settled: 0, closed: 0 };
  const retryAt = new Date(now.getTime() - PLAN_RETRY);
  const queues = [];
  // The attempt is recorded before remote I/O. A slow or failing item goes behind fresh work.
  const enqueue = async (sql, args, work) => {
    if (Date.now() >= until) return;
    const { rows } = await db.query(sql, args);
    queues.push({ rows, work });
  };
  const take = async (sql, id) => (await db.query(sql, [id, now, retryAt])).rows.length > 0;
  if (stripe) {
    await enqueue(
      `select id, checkout_session from subscriptions where live = $1 and paid_at is null
         and checkout_session is not null and status not in ('failed', 'expired') and created_at <= $2
         and (looked_at is null or looked_at <= $2)
       order by looked_at nulls first, created_at, id limit $3`, [stripe.live, retryAt, PLAN_BATCH], async (row) => {
        const { state, purchase } = await lookUp(db, stripe, row, now, PLAN_RETRY);
        if (state === "paid") await settleOrLater(db, idrive, purchase.household_id, now);
        did.checkouts += 1;
      });
    await enqueue(
      `select id from subscriptions where live = $1 and code_sent_at is null and claimed_at is null and ended_at is null
         and email is not null and paid_at is not null and (claim_hash is null or paid_at < $2)
         and (code_tried_at is null or code_tried_at <= $3)
       order by code_tried_at nulls first, paid_at, id limit $4`,
      [stripe.live, new Date(now.getTime() - 3_600_000), retryAt, PLAN_BATCH], async ({ id }) => {
        if (await take(
          `update subscriptions set code_tried_at = $2 where id = $1 and code_sent_at is null
           and (code_tried_at is null or code_tried_at <= $3) returning id`, id)
          && await emailCode(db, stripe, id, sendCode, now)) did.codes += 1;
      });
    // Every plan, once a night: a missed upgrade would otherwise wait for a yearly plan to renew.
    await enqueue(
      `select id, stripe_subscription from subscriptions where live = $1 and paid_at is not null and ended_at is null
         and synced_at < $2 and (sync_tried_at is null or sync_tried_at <= $3)
       order by sync_tried_at nulls first, synced_at, id limit $4`,
      [stripe.live, new Date(now.getTime() - DAY / 2), retryAt, PLAN_BATCH], async ({ id, stripe_subscription: subscription }) => {
        if (await take(
          `update subscriptions set sync_tried_at = $2 where id = $1 and ended_at is null
           and (sync_tried_at is null or sync_tried_at <= $3) returning id`, id)) {
          const plan = await sync(db, stripe, subscription, now);
          await settleOrLater(db, idrive, plan?.household_id, now);
          did.looked += 1;
        }
      });
  }
  await enqueue(
    `select id from households where (plan_tried_at is null or plan_tried_at <= $1)
       and exists (select 1 from subscriptions where household_id = households.id and paid_at is not null)
     order by plan_tried_at nulls first, id limit $2`, [retryAt, PLAN_BATCH], async ({ id }) => {
      if (!await take(
        `update households set plan_tried_at = $2 where id = $1
         and (plan_tried_at is null or plan_tried_at <= $3) returning id`, id)) return;
      const { rows } = await db.query(
        "select id from subscriptions where household_id = $1 and paid_at is not null and ended_at is null limit 2", [id]);
      if (rows.length > 1) await raise(db, { household: id, ...PAID_TWICE }, now);
      else await db.query(
        "update alerts set cleared_at = $2 where household_id = $1 and kind = 'paid twice' and cleared_at is null",
        [id, now]);
      const { settled, closed } = await reconcileHousehold(db, idrive, id, now, { close: true });
      if (settled) did.settled += 1;
      if (closed) did.closed += 1;
    });
  // Take a turn from each queue so a backlog of one kind can't hold up the other kinds.
  // Rotate the first queue each cron minute in case one slow item uses the rest of this call.
  if (!queues.length) return did;
  const first = Math.floor(now.getTime() / 60_000) % queues.length;
  queues.push(...queues.splice(0, first));
  const slots = Math.max(...queues.map(({ rows }) => rows.length));
  for (let slot = 0; slot < slots; slot += 1) {
    for (const { rows, work } of queues) {
      if (Date.now() >= until) return did;
      const row = rows[slot];
      if (!row) continue;
      try {
        await work(row);
      } catch (error) {
        console.error(`Plan ${row.id}:`, problemIn(error));
      }
    }
  }
  return did;
}
