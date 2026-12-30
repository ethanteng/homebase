// What each endpoint does, given { db, idrive, env, now }. The files under api/ hand these the real
// ones; the tests hand them PGlite, a pretend iDrive and a clock.

import { codeSender } from "./code-email.mjs";
import { authenticateHost, checkJoining } from "./hosts.mjs";
import { bearer, body, carries, failure, json, needDatabase, needIdrive, needStripe, ServiceError } from "./http.mjs";
import { createInvite, listInvites, redeemInvite } from "./invites.mjs";
import { createInstallCode, ledgerToken, listInstallCodes, recordPurchase, recordUse, setRevoked } from "./install-codes.mjs";
import { abandon, claim, codeFor, currentPlan, describePlan, handleEvent, portal, standing, startCheckout } from "./plans.mjs";
import { abandonRecovery, confirmRecovery, issueRecovery, recoverHost, removeRevokedKeys } from "./recovery.mjs";
import { advanceSetup, BUDGET, describe, issueHostKey, timeForKey } from "./setup.mjs";
import { verifiedEvent } from "./stripe.mjs";

function operatorOnly(request, env) {
  if (!carries(request, env.OPERATOR_TOKEN)) {
    throw new ServiceError(401, "operator_only", "Only the operator of Uncloud Backup can do that.");
  }
}

/** GET /api/operator/invites: every invite and what became of it. */
export async function listInvitesRoute(request, { db, env, now }) {
  operatorOnly(request, env);
  return json(200, { invites: await listInvites(needDatabase(db), now) });
}

/** POST /api/operator/invites { note?, days? }: a new invite. Its code is in this answer and nowhere else. */
export async function createInviteRoute(request, { db, env, now }) {
  operatorOnly(request, env);
  const { note = null, days = 30 } = await body(request);
  return json(201, await createInvite(needDatabase(db), { note, days, now }));
}

function installCodeSecret(env) {
  const secret = typeof env.INSTALL_CODE_SECRET === "string" ? env.INSTALL_CODE_SECRET.trim() : "";
  if (!secret) {
    throw new ServiceError(503, "no_install_code_secret",
      "INSTALL_CODE_SECRET isn't set on the uncloud-backup project. Set it to the landing project's Production value, then redeploy.");
  }
  return secret;
}

/** POST /api/operator/install-codes { note? }: a new install code for the Mac app (lib/install-codes.mjs). */
export async function createInstallCodeRoute(request, { db, env, now }) {
  operatorOnly(request, env);
  const secret = installCodeSecret(env);
  const { note = null } = await body(request);
  return json(201, await createInstallCode(needDatabase(db), { secret, note, now }));
}

/**
 * GET /api/operator/install-codes: every install code, newest first: the operator's and each
 * purchase's, with whether the Mac app has accepted it.
 */
export async function listInstallCodesRoute(request, { db, env }) {
  operatorOnly(request, env);
  const secret = installCodeSecret(env);
  return json(200, { installCodes: await listInstallCodes(needDatabase(db), secret) });
}

/**
 * PATCH /api/operator/install-codes { id, revoked }: revokes a code, so the Mac app is told it isn't
 * one, or restores it. Answers with the code as the list shows it.
 */
export async function revokeInstallCodeRoute(request, { db, env, now }) {
  operatorOnly(request, env);
  const secret = installCodeSecret(env);
  const { id, revoked } = await body(request);
  return json(200, { installCode: await setRevoked(needDatabase(db), { secret, id, revoked, now }) });
}

/** Only the landing project, with the token made from the secret both share. */
function landingOnly(request, env) {
  const secret = installCodeSecret(env);
  if (!carries(request, ledgerToken(secret))) {
    throw new ServiceError(401, "landing_only", "Only www.uncloud.life can report install codes.");
  }
  return secret;
}

/**
 * POST /api/ledger/install-codes { code, session, email? }: the code a purchase was emailed. Answers
 * whether it has been used already.
 */
export async function recordPurchaseRoute(request, { db, env, now }) {
  const secret = landingOnly(request, env);
  const { code, session, email = null } = await body(request);
  const { used } = await recordPurchase(needDatabase(db), { secret, code, session, email, now });
  return json(200, { recorded: true, used });
}

/**
 * POST /api/ledger/install-codes/used { code }: the Mac app's code checked out. Answers whether the
 * operator has revoked it, which www.uncloud.life then turns down; a revoked code isn't counted. For
 * a purchase's code that hasn't been, also answers with the buyer's email.
 */
export async function recordUseRoute(request, { db, env, now }) {
  const secret = landingOnly(request, env);
  const { code } = await body(request);
  const { revoked, email } = await recordUse(needDatabase(db), { secret, code, now });
  return json(200, { recorded: !revoked, revoked, ...(email && { email }) });
}

/**
 * POST /api/hosts { invite, name, credential? }: a host joining with an invite, or with the code a
 * plan came with. It gets its household, and keeps the credential to send with everything after.
 */
export async function registerHostRoute(request, { db, stripe = null, now }) {
  const { invite, name, credential } = await body(request);
  return json(201, await redeemInvite(needDatabase(db), { code: invite, name, credential, live: stripe?.live, now }));
}

/**
 * POST /api/checkout/start, from the price list's form (tb, billed): on to Stripe. Somebody is
 * looking at this, so what goes wrong is a page, not JSON.
 */
export async function buyRoute(request, { db, stripe, now }) {
  try {
    const form = await request.formData().catch(() => new FormData());
    const { url } = await startCheckout(needDatabase(db), needStripe(stripe), { tb: form.get("tb"), billed: form.get("billed"), now });
    return new Response(null, { status: 303, headers: { location: url, "cache-control": "no-store" } });
  } catch (error) {
    return new Response(UNAVAILABLE, {
      status: failure(error).status,
      headers: { "content-type": "text/html; charset=utf-8", "cache-control": "no-store", "x-robots-tag": "noindex" },
    });
  }
}

const UNAVAILABLE = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Checkout isn’t available | Uncloud</title>
<style>
  body { margin: 0; padding: 64px 20px; background: #f7fafd; color: #172033; font: 17px/1.6 -apple-system, BlinkMacSystemFont, "Segoe UI", Helvetica, Arial, sans-serif; }
  main { max-width: 520px; margin: 0 auto; }
  h1 { font-size: 1.6rem; line-height: 1.2; margin: 0 0 12px; }
  a { color: #1a66d8; }
</style>
</head>
<body>
<main>
<h1>Checkout isn’t available right now</h1>
<p>Nothing was charged. Please try again in a few minutes, or email <a href="mailto:hello@uncloud.life">hello@uncloud.life</a>.</p>
<p><a href="https://www.uncloud.life/backup-pricing">Back to prices</a></p>
</main>
</body>
</html>
`;

/** POST /api/checkout/code { session }: what the page after paying shows (lib/plans.mjs). */
export async function purchaseCodeRoute(request, { db, stripe, now }) {
  const { session } = await body(request);
  return json(200, await codeFor(needDatabase(db), needStripe(stripe), session, now));
}

/**
 * POST /api/checkout { tb, billed, claim }: a checkout started from a host's Settings. The host
 * makes the claim, a secret, and asks about the checkout with it. One already in a household sends
 * its credential too, and the plan is then that household's.
 */
export async function checkoutRoute(request, { db, stripe, now }) {
  const { tb, billed, claim: secret } = await body(request);
  if (typeof secret !== "string") throw new ServiceError(400, "bad_request", "A host's checkout needs a claim.");
  needDatabase(db);
  const host = bearer(request) ? await settledHost(request, db, now) : null;
  return json(201, await startCheckout(db, needStripe(stripe), { tb, billed, claim: secret, household: host?.household, now }));
}

/**
 * POST /api/checkout/claim { claim, name, credential }: how a host's checkout stands. Once it's paid,
 * a host with no household yet is answered 201 with its place in one.
 */
export async function claimRoute(request, { db, idrive, stripe, now }) {
  const { claim: secret, name, credential } = await body(request);
  checkJoining({ name, credential });
  const { state, registration } = await claim(needDatabase(db), needStripe(stripe), idrive, { claim: secret, name, credential, now });
  // Older hosts clear the pending checkout on "expired". Newer ones can say why it ended.
  if (state === "failed") return json(200, { state: "expired", reason: "payment_failed" });
  return json(registration ? 201 : 200, { state, ...registration });
}

/** POST /api/checkout/cancel { claim }: a host giving up on a checkout nobody has paid. */
export async function cancelCheckoutRoute(request, { db, stripe, now }) {
  const { claim: secret } = await body(request);
  return json(200, await abandon(needDatabase(db), needStripe(stripe), secret, now));
}

/** GET /api/host/plan: the plan this host's household is on, or null if it joined with an invite. */
export async function planRoute(request, { db, idrive, now }) {
  const host = await theHost(request, db, now);
  return json(200, { plan: await describePlan(db, idrive, host.household, now) });
}

/** POST /api/host/plan/portal { open? }: Stripe's page for changing the plan, its `card` or its `size`. */
export async function portalRoute(request, { db, stripe, now }) {
  const host = await settledHost(request, db, now);
  const { open } = await body(request);
  return json(200, await portal(db, needStripe(stripe), host.household, open));
}

/**
 * POST /api/stripe/webhook: Stripe saying something has happened. Answers 500 until it has been
 * dealt with, and Stripe goes on sending it for three days.
 */
export async function stripeRoute(request, { db, idrive, stripe, env, now, fetchImpl = fetch }) {
  needStripe(stripe);
  const payload = Buffer.from(await request.arrayBuffer());
  const event = verifiedEvent(payload, request.headers.get("stripe-signature"), stripe.webhookSecret, now);
  if (!event) throw new ServiceError(400, "bad_signature", "Stripe didn't sign that.");
  await handleEvent(needDatabase(db), { stripe, idrive, sendCode: codeSender(env, fetchImpl), now }, event);
  return json(200, { received: true });
}

/** The host, once it's in its household for good: one still trying a recovery kit doesn't handle its money. */
async function settledHost(request, db, now) {
  const host = await theHost(request, db, now);
  if (host.provisional) throw new ServiceError(409, "recovering", "Finish taking the lost host's place first.");
  return host;
}

async function theHost(request, db, now) {
  // Provisional hosts are hosts here too: they get storage, to try a kit's password on, and confirm or withdraw.
  const host = await authenticateHost(needDatabase(db), request, now);
  if (!host) throw new ServiceError(401, "not_a_host", "That isn't the credential of a host Uncloud Backup knows.");
  return host;
}

/** GET /api/host: which host this is, by its credential, so it can tell its credential still works. */
export async function currentHostRoute(request, { db, now }) {
  const host = await theHost(request, db, now);
  return json(200, { host: { id: host.id, name: host.name }, household: { id: host.household } });
}

/**
 * POST /api/host/storage: where this host backs up, with a key of its own, shown this once. Any key
 * it had before stops working, so a host asks when it has none or its key has stopped working.
 *
 * The household's storage is set up first if it isn't yet, as far as this request has time for.
 * Until it's done the answer is 202, with how far it has got, and the host asks again.
 */
export async function hostStorageRoute(request, { db, idrive, now, until = Date.now() + BUDGET }) {
  const host = await theHost(request, db, now);
  // Any key a revoked host of this household still has goes first, if it hasn't already.
  await removeRevokedKeys(db, needIdrive(idrive), { household: host.household, now });
  const { household, state } = await advanceSetup(db, needIdrive(idrive), host.household, { now, until });
  // The host isn't told what went wrong, only that it did: that's for the operator, who sees it.
  const askAgain = (setup) => json(202, { setup }, { "retry-after": setup.state === "failing" ? "60" : "5" });
  if (state.state !== "ready") return askAgain({ state: state.state, step: state.step });
  // Ready, but this request has no time left for a key, or another is making this host's key now.
  const storage = timeForKey(until) ? await issueHostKey(db, idrive, household, host, { now }) : null;
  return storage ? json(201, { storage }) : askAgain({ state: "setting_up", step: "host key" });
}

/**
 * POST /api/host/recovery: a new recovery token for this host's household, for its recovery kit,
 * shown this once. Any token before it stops working.
 */
export async function makeRecoveryRoute(request, { db, idrive, now }) {
  const host = await theHost(request, db, now);
  // A new kit would retire the token this host is still part-way through using.
  if (host.provisional) {
    throw new ServiceError(409, "recovering", "Finish taking the lost host's place before making a new recovery kit.");
  }
  const issued = await issueRecovery(needDatabase(db), host, now);
  // The old token's recovery, if one was under way, was retired with it. Its key goes too.
  if (idrive) await removeRevokedKeys(db, idrive, { household: host.household, now });
  return json(201, issued);
}

/**
 * POST /api/hosts/recover { recovery, name }: a new host, with the household's recovery token, let
 * in provisionally to take a lost one's place (lib/recovery.mjs). It gets a credential of its own,
 * shown this once. The household's hosts stay until it confirms, apart from an earlier recovery
 * still under way, which this retires, and whose key is removed.
 */
export async function recoverHostRoute(request, { db, idrive, now }) {
  const { recovery, name } = await body(request);
  // Not without iDrive: confirming will have to remove the lost host's key, and only iDrive can.
  const reach = needIdrive(idrive);
  const recovered = await recoverHost(needDatabase(db), { token: recovery, name, now });
  // An earlier recovery this one retired may have been given a key.
  await removeRevokedKeys(db, reach, { household: recovered.household.id, now });
  return json(201, recovered);
}

/**
 * POST /api/host/recovery/confirm: a provisional host, the kit's password having opened the
 * backup, taking the lost host's place. The household's other hosts are revoked and their keys
 * removed.
 */
export async function confirmRecoveryRoute(request, { db, idrive, now }) {
  const host = await theHost(request, db, now);
  return json(200, await confirmRecovery(db, needIdrive(idrive), host, now));
}

/** POST /api/host/recovery/abandon: a provisional host withdrawing. Only it is retired. */
export async function abandonRecoveryRoute(request, { db, idrive, now }) {
  const host = await theHost(request, db, now);
  return json(200, await abandonRecovery(db, needIdrive(idrive), host, now));
}

/** GET /api/operator/households: every household, how far its setup has got, and why it's stuck if it is. */
export async function listHouseholdsRoute(request, { db, env, now }) {
  operatorOnly(request, env);
  const { rows } = await needDatabase(db).query(`
    select households.*,
      (select count(*) from hosts where household_id = households.id and revoked_at is null)::int as hosts
    from households order by created_at desc`);
  const plans = await Promise.all(rows.map((household) => currentPlan(db, household.id)));
  return json(200, {
    households: rows.map((household, index) => ({
      id: household.id,
      createdAt: new Date(household.created_at).toISOString(),
      hosts: household.hosts,
      account: household.account_email,
      region: household.region,
      bucket: household.bucket,
      setup: describe(household, now),
      plan: plans[index] && {
        tb: plans[index].tb, billed: plans[index].billed, state: standing(plans[index], now), subscription: plans[index].stripe_subscription,
      },
      closed: Boolean(household.disabled_at),
    })),
  });
}
