// Plans, against a real Postgres (PGlite), a pretend Stripe and a pretend iDrive: buying one from the
// price list and from a host, claiming it once and losing nothing on the way, and what it gets a
// household while it's paid for, while it isn't, and after it ends.

import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";
import { randomBytes } from "node:crypto";
import { freshDatabase } from "./database.mjs";
import { fakeIdrive } from "./fake-idrive.mjs";
import { fakeStripe, signed } from "./fake-stripe.mjs";
import { ready } from "../lib/db.mjs";
import { ServiceError } from "../lib/http.mjs";
import { createInvite, normalise, redeemInvite } from "../lib/invites.mjs";
import { nightly } from "../lib/nightly.mjs";
import { GRACE_DAYS, KEEP_DAYS, purchaseCode, READ_ONLY_GB } from "../lib/plans.mjs";
import {
  buyRoute, cancelCheckoutRoute, checkoutRoute, claimRoute, hostStorageRoute, planRoute, portalRoute, purchaseCodeRoute,
  registerHostRoute, stripeRoute,
} from "../lib/routes.mjs";
import { connectStripe, verifiedEvent } from "../lib/stripe.mjs";

const NOW = new Date("2026-12-27T12:00:00Z");
const DAY = 86_400_000;
const after = (days) => new Date(NOW.getTime() + days * DAY);
const secret = () => randomBytes(32).toString("base64url");
const refused = (code) => (error) => error instanceof ServiceError && error.code === code;

const asking = (body, token) => new Request("https://backup.example/", {
  method: body === undefined ? "GET" : "POST",
  headers: { ...(token ? { authorization: `Bearer ${token}` } : {}) },
  body: body === undefined ? undefined : JSON.stringify(body),
});

async function withService(run, options = {}) {
  const db = await freshDatabase();
  const quiet = console.error;
  console.error = () => {};
  try {
    await ready(db);
    const stripe = fakeStripe({ now: NOW, ...options });
    const idrive = fakeIdrive();
    const sent = [];
    const mail = { down: false };
    const fetchImpl = async (_url, { body }) => {
      if (mail.down) return new Response("down", { status: 500 });
      sent.push(JSON.parse(body));
      return new Response("{}");
    };
    const context = (now = NOW) => ({ db, stripe, idrive, now, fetchImpl, env: { MAILTRAP_TOKEN: "t", ALERT_EMAIL_TO: "operator@example.com" } });
    const hear = (event, now = NOW) => {
      const { payload, header } = signed(event, { now });
      return stripeRoute(new Request("https://backup.example/", { method: "POST", headers: { "stripe-signature": header }, body: payload }), context(now));
    };
    const call = async (route, body, { token, now } = {}) => {
      const response = await route(asking(body, token), context(now));
      return { status: response.status, ...(await response.json()) };
    };
    const buy = async (tb = 1, billed = "year") => {
      const form = new FormData();
      form.set("tb", String(tb));
      form.set("billed", billed);
      const response = await buyRoute(new Request("https://backup.example/", { method: "POST", body: form }), context());
      return { response, session: [...stripe.sessions.keys()].at(-1) };
    };
    /** A household on a plan, its storage made. */
    const household = async (tb = 1, billed = "year") => {
      const { session } = await buy(tb, billed);
      await hear(stripe.pay(session));
      const joined = await call(registerHostRoute, { invite: purchaseCode(session, stripe.codeSecret), name: "Mac mini", credential: secret() });
      assert.equal((await call(hostStorageRoute, {}, { token: joined.credential })).status, 201);
      const id = joined.household.id;
      return { id, token: joined.credential, subscription: stripe.sessions.get(session).subscription, account: idrive.users.get(`household-${id}@uncloud.life`) };
    };
    const night = (now) => nightly({ ...context(now), until: Date.now() + 50_000 });
    await run({ db, stripe, idrive, sent, mail, hear, call, buy, household, night, context });
  } finally {
    console.error = quiet;
    await db.close();
  }
}

test("the price list's form goes to Stripe with the size and price chosen", async () => {
  await withService(async ({ stripe, buy }) => {
    const { response, session } = await buy(3, "month");
    assert.equal(response.status, 303);
    assert.equal(response.headers.get("location"), stripe.sessions.get(session).url);
    const { form } = stripe.sessions.get(session);
    assert.equal(form.mode, "subscription");
    assert.equal(form["line_items[0][price]"], "price_month");
    assert.equal(form["line_items[0][quantity]"], "3");
    assert.equal(form["metadata[product]"], "uncloud-backup");
    assert.equal(form.success_url, "https://www.uncloud.life/backup-ready?session={CHECKOUT_SESSION_ID}");
    assert.match(form.integration_identifier, /-[a-z]{8}$/);
    assert.ok(!Object.keys(form).some((key) => key.startsWith("payment_method_types")));
    for (const [tb, billed] of [[0, "year"], [6, "year"], ["2.5", "year"], [1, "week"]]) {
      const wrong = (await buy(tb, billed)).response;
      assert.equal(wrong.status, 400);
      assert.match(await wrong.text(), /Nothing was charged/);
    }
    assert.equal(stripe.sessions.size, 1);
  });
});

test("a plan bought on the website shows and emails one code, which makes one household with its quota", async () => {
  await withService(async ({ db, stripe, sent, hear, call, buy, household }) => {
    const { session } = await buy(2);
    assert.deepEqual(await call(purchaseCodeRoute, { session }), { status: 200, state: "open" });
    const event = stripe.pay(session);
    assert.equal((await hear(event)).status, 200);
    assert.equal((await hear(event)).status, 200, "Stripe can say it twice");

    const shown = await call(purchaseCodeRoute, { session });
    assert.equal(shown.state, "paid");
    assert.ok(normalise(shown.code), "it's typed as an invite is");
    assert.equal(sent.length, 1, "and is emailed once");
    assert.deepEqual(sent[0].to, [{ email: "sam@example.com" }]);
    assert.ok(sent[0].text.includes(shown.code) && sent[0].html.includes(shown.code));
    const { rows } = await db.query("select * from subscriptions");
    assert.ok(!JSON.stringify(rows).includes(shown.code.replaceAll("-", "")), "only its hash is kept");

    const joined = await call(registerHostRoute, { invite: shown.code.toLowerCase(), name: "Mac mini" });
    assert.equal(joined.status, 201);
    assert.deepEqual(await call(purchaseCodeRoute, { session }), { status: 200, state: "used" });
    await assert.rejects(call(registerHostRoute, { invite: shown.code }), refused("invite_invalid"));

    const { account } = await household(3);
    assert.equal(account.quota, 3000);
  });
});

test("the page after paying doesn't wait for Stripe's message, and a code emails later if it couldn't", async () => {
  await withService(async ({ stripe, sent, mail, hear, call, buy }) => {
    const { session } = await buy();
    const event = stripe.pay(session);
    const { code } = await call(purchaseCodeRoute, { session });
    assert.ok(code);
    mail.down = true;
    await assert.rejects(hear(event), /Mailtrap/, "so Stripe tries again");
    mail.down = false;
    await hear(event);
    assert.ok(sent[0].text.includes(code));
  });
});

test("a host that asked is let in once it's paid, and asking again with its credential loses nothing", async () => {
  await withService(async ({ db, stripe, call }) => {
    const claim = secret();
    const credential = secret();
    const started = await call(checkoutRoute, { tb: 1, billed: "month", claim });
    assert.equal(started.status, 201);
    const [session] = stripe.sessions.keys();
    assert.equal(started.url, stripe.sessions.get(session).url);
    assert.equal(stripe.sessions.get(session).form.success_url, "https://www.uncloud.life/backup-ready", "no code to show there");

    const ask = (now, own = credential) => call(claimRoute, { claim, name: "Mac mini", credential: own }, { now });
    assert.deepEqual(await ask(), { status: 200, state: "open" });
    const looked = stripe.calls.length;
    await ask();
    assert.equal(stripe.calls.length, looked, "Stripe isn't asked every time a host is");

    stripe.pay(session, { settles: false });
    assert.equal((await ask(new Date(NOW.getTime() + 6_000))).state, "processing");
    assert.equal((await ask(new Date(NOW.getTime() + 7_000))).state, "processing", "and still is, without asking Stripe");
    stripe.sessions.get(session).payment_status = "paid";
    const later = new Date(NOW.getTime() + 12_000);
    const joined = await ask(later);
    assert.equal(joined.status, 201);
    assert.equal(joined.credential, credential);
    assert.deepEqual(await ask(later), joined, "the same answer, had the first been lost");
    await assert.rejects(ask(later, secret()), refused("already_claimed"));
    assert.equal((await db.query("select * from households")).rows.length, 1);
    await assert.rejects(call(claimRoute, { claim: secret(), credential }), refused("no_checkout"));
  });
});

test("an invite's answer can be lost too", async () => {
  await withService(async ({ db }) => {
    const { code } = await createInvite(db, { now: NOW });
    const credential = secret();
    const first = await redeemInvite(db, { code, name: "Mac mini", credential, now: NOW });
    assert.deepEqual(await redeemInvite(db, { code, name: "Mac mini", credential, now: NOW }), first);
    await assert.rejects(redeemInvite(db, { code, credential: secret(), now: NOW }), refused("invite_invalid"));
  });
});

test("a host's purchase it never came back for has its code emailed that night", async () => {
  await withService(async ({ stripe, sent, hear, call, night }) => {
    await call(checkoutRoute, { tb: 1, billed: "year", claim: secret() });
    const [session] = stripe.sessions.keys();
    await hear(stripe.pay(session));
    assert.equal(sent.length, 0);
    await night(after(1));
    assert.ok(sent.some((email) => email.text.includes(purchaseCode(session, stripe.codeSecret))));
  });
});

test("a checkout can be given up on until it's paid for", async () => {
  await withService(async ({ stripe, call }) => {
    const claim = secret();
    await call(checkoutRoute, { tb: 1, billed: "year", claim });
    assert.equal((await call(cancelCheckoutRoute, { claim })).state, "expired");
    assert.equal((await call(claimRoute, { claim, credential: secret() })).state, "expired");
    const paid = secret();
    await call(checkoutRoute, { tb: 1, billed: "year", claim: paid });
    stripe.pay([...stripe.sessions.keys()].at(-1));
    await assert.rejects(call(cancelCheckoutRoute, { claim: paid }), refused("already_paid"));
    assert.equal((await call(claimRoute, { claim: paid, credential: secret() })).status, 201);
  });
});

test("a purchase in Stripe's test mode opens nothing on a live service", async () => {
  await withService(async ({ db, stripe, hear, call, buy, context }) => {
    const { session } = await buy();
    await hear(stripe.pay(session));
    const code = purchaseCode(session, stripe.codeSecret);
    const live = { ...context(), stripe: fakeStripe({ now: NOW }) };
    await assert.rejects(registerHostRoute(asking({ invite: code }), live), refused("invite_invalid"));
    await assert.rejects(purchaseCodeRoute(asking({ session }), live), refused("no_checkout"));
    assert.equal((await db.query("select * from households")).rows.length, 0);
    assert.equal((await call(registerHostRoute, { invite: code })).status, 201);
  }, { live: false });
});

test("Stripe has to have signed it, and what isn't a backup is left alone", async () => {
  await withService(async ({ db, stripe, hear, context }) => {
    const post = (header, payload) => stripeRoute(
      new Request("https://backup.example/", { method: "POST", headers: { "stripe-signature": header }, body: payload }), context());
    const event = { type: "checkout.session.completed", data: { object: { id: "cs_live_home", metadata: { product: "uncloud-home" } } } };
    const forged = signed(event, { secret: "whsec_other", now: NOW });
    await assert.rejects(post(forged.header, forged.payload), refused("bad_signature"));
    const old = signed(event, { now: after(-1) });
    await assert.rejects(post(old.header, old.payload), refused("bad_signature"));
    assert.equal((await hear(event)).status, 200);
    assert.equal((await hear({ type: "customer.subscription.updated", data: { object: { id: "sub_other" } } })).status, 200);
    assert.equal(stripe.calls.length, 0);
    assert.equal((await db.query("select * from subscriptions")).rows.length, 0);
  });
});

test("this checks Stripe's signature as the landing project does", () => {
  const landing = createRequire(import.meta.url)("../../../api/stripe-webhook.js").verifiedEvent;
  const { payload, header } = signed({ type: "x" }, { now: NOW });
  const both = (bytes, given, now = NOW) => {
    const here = verifiedEvent(Buffer.from(bytes), given, "whsec_test", now);
    assert.deepEqual(here, landing(Buffer.from(bytes), given, "whsec_test", now.getTime()));
    return here;
  };
  assert.deepEqual(both(payload, header), { type: "x" });
  assert.equal(both(`${payload} `, header), null);
  assert.equal(both(payload, header, after(1)), null);
  assert.equal(both(payload, "t=1"), null);
  assert.equal(both(payload, null), null);
});

test("the plan decides the quota: bigger, unpaid, paid again", async () => {
  await withService(async ({ stripe, idrive, hear, call, household, night }) => {
    const { token, subscription, account } = await household(1);
    const plan = async (now) => (await call(planRoute, undefined, { token, now })).plan;
    account.used = 612e9;
    assert.deepEqual(await plan(), {
      tb: 1, billed: "year", state: "active", renewsAt: "2027-12-27T12:00:00.000Z", endsAt: null, keptUntil: null,
      payBy: null, usedBytes: 612e9, full: false,
    });
    account.used = 1.2e12;
    assert.equal((await plan()).full, true);

    await hear(stripe.change(subscription, {}, { tb: 2 }));
    assert.equal(account.quota, 2000);
    assert.equal((await plan()).full, false);

    await hear(stripe.change(subscription, { status: "past_due" }));
    assert.equal(account.quota, 2000, "there's time to put a payment right");
    assert.deepEqual([(await plan()).state, (await plan()).payBy], ["past_due", after(GRACE_DAYS).toISOString()]);
    await night(after(GRACE_DAYS + 1));
    assert.equal(account.quota, READ_ONLY_GB, "and then backups stop");
    assert.deepEqual([(await plan(after(GRACE_DAYS + 1))).state, (await plan(after(GRACE_DAYS + 1))).full], ["unpaid", false]);

    idrive.failOnce("editUser");
    await hear(stripe.change(subscription, { status: "active" }), after(GRACE_DAYS + 2));
    assert.equal(account.quota, READ_ONLY_GB);
    await night(after(GRACE_DAYS + 3));
    assert.equal(account.quota, 2000, "what iDrive missed, the night tells it again");
  });
});

test("a message from Stripe that's late says what's so now, not then", async () => {
  await withService(async ({ stripe, hear, household }) => {
    const { subscription, account } = await household(1);
    const stale = stripe.change(subscription, {}, { tb: 4 });
    await hear(stripe.change(subscription, {}, { tb: 2 }));
    await hear(stale);
    assert.equal(account.quota, 2000);
  });
});

test("a canceled plan runs out, can be restored from for a while, then is closed but never removed", async () => {
  await withService(async ({ db, stripe, sent, hear, call, household, night }) => {
    const { id, token, subscription, account } = await household(1);
    const plan = async (now) => (await call(planRoute, undefined, { token, now })).plan;
    const ends = after(365);
    await hear(stripe.change(subscription, { cancel_at: ends.getTime() / 1000 }));
    assert.deepEqual([(await plan()).state, (await plan()).endsAt], ["canceling", ends.toISOString()]);
    assert.equal(account.quota, 1000);

    await hear(stripe.change(subscription, { status: "canceled", ended_at: ends.getTime() / 1000 },
      { type: "customer.subscription.deleted" }), ends);
    assert.equal(account.quota, READ_ONLY_GB);
    assert.deepEqual([(await plan(ends)).state, (await plan(ends)).keptUntil], ["ended", after(365 + KEEP_DAYS).toISOString()]);
    await night(after(365 + KEEP_DAYS - 1));
    assert.ok(!account.disabled);

    const closing = after(365 + KEEP_DAYS + 1);
    await night(closing);
    assert.equal(account.disabled, true);
    assert.ok(sent.some((email) => email.subject.includes("due to be removed") && email.text.includes(id)));
    assert.equal((await db.query("select * from checks where household_id = $1", [id])).rows.length, 0);

    // Buying again, from the same host, opens it again.
    const claim = secret();
    await call(checkoutRoute, { tb: 2, billed: "month", claim }, { token, now: closing });
    const session = [...stripe.sessions.keys()].at(-1);
    assert.equal(stripe.sessions.get(session).customer, stripe.sessions.get([...stripe.sessions.keys()][0]).customer);
    await hear(stripe.pay(session), closing);
    assert.deepEqual([account.disabled, account.quota], [false, 2000]);
    assert.deepEqual(await call(claimRoute, { claim, credential: token }, { now: closing }), { status: 200, state: "paid" });
    assert.equal((await plan(closing)).tb, 2);
    await assert.rejects(call(checkoutRoute, { tb: 1, billed: "month", claim: secret() }, { token }), refused("has_plan"));
  });
});

test("a household that joined with an invite has no plan until it buys one", async () => {
  await withService(async ({ db, stripe, idrive, hear, call, night }) => {
    const { code } = await createInvite(db, { now: NOW });
    const { credential: token, household } = await call(registerHostRoute, { invite: code });
    await call(hostStorageRoute, {}, { token });
    const account = idrive.users.get(`household-${household.id}@uncloud.life`);
    assert.deepEqual(await call(planRoute, undefined, { token }), { status: 200, plan: null });
    await night(after(1));
    assert.equal(account.quota, 1000);
    await assert.rejects(call(portalRoute, {}, { token }), refused("no_plan"));

    // Two tabs, both paid for: it has the newer, and the operator hears.
    for (const tb of [1, 2]) await call(checkoutRoute, { tb, billed: "month", claim: secret() }, { token });
    for (const session of stripe.sessions.keys()) await hear(stripe.pay(session));
    await night(after(2));
    const { rows } = await db.query("select kind from alerts where household_id = $1 and cleared_at is null", [household.id]);
    assert.ok(rows.some(({ kind }) => kind === "paid twice"));
  });
});

test("Stripe's portal opens where it's wanted, or at its first page when it can't", async () => {
  await withService(async ({ stripe, call, household }) => {
    const { token, subscription } = await household();
    await call(portalRoute, { open: "card" }, { token });
    assert.equal(stripe.portals.at(-1)["flow_data[type]"], "payment_method_update");
    await call(portalRoute, { open: "size" }, { token });
    assert.equal(stripe.portals.at(-1)["flow_data[subscription_update][subscription]"], subscription);
  });
  await withService(async ({ stripe, call, household }) => {
    const { token } = await household();
    assert.match((await call(portalRoute, { open: "size" }, { token })).url, /^https:\/\/billing/);
    assert.deepEqual(Object.keys(stripe.portals.at(-1)), ["customer"]);
  }, { portalRefuses: true });
});

test("backup's own portal is the one that opens, when there is one", async () => {
  const env = {
    STRIPE_SECRET_KEY: "rk_test_1", STRIPE_WEBHOOK_SECRET: "w", STRIPE_BACKUP_PRICE_MONTHLY: "m",
    STRIPE_BACKUP_PRICE_YEARLY: "y", BACKUP_CODE_SECRET: "c",
  };
  const asked = [];
  const fetchImpl = async (_url, { body }) => { asked.push(Object.fromEntries(new URLSearchParams(body))); return Response.json({}); };
  await connectStripe({ ...env, STRIPE_CUSTOMER_PORTAL_ID: " bpc_1 " }, { fetchImpl }).portal({ customer: "cus_1" });
  await connectStripe(env, { fetchImpl }).portal({ customer: "cus_1" });
  assert.deepEqual(asked, [{ configuration: "bpc_1", customer: "cus_1" }, { customer: "cus_1" }]);
});

test("payments need every setting, and are asked for as Stripe wants them", async () => {
  const env = {
    STRIPE_SECRET_KEY: "rk_test_1", STRIPE_WEBHOOK_SECRET: "w", STRIPE_BACKUP_PRICE_MONTHLY: "m",
    STRIPE_BACKUP_PRICE_YEARLY: "y", BACKUP_CODE_SECRET: "c",
  };
  for (const name of Object.keys(env)) assert.equal(connectStripe({ ...env, [name]: " " }), null);
  assert.equal(connectStripe({ ...env, STRIPE_SECRET_KEY: "rk_live_1" }).live, true);
  const asked = [];
  const stripe = connectStripe(env, { fetchImpl: async (url, options) => { asked.push([url, options]); return Response.json({ id: "cs" }); } });
  assert.equal(stripe.live, false);
  await stripe.createSession({ mode: "subscription" }, "key-1");
  const [url, { headers, body }] = asked[0];
  assert.equal(url, "https://api.stripe.com/v1/checkout/sessions");
  assert.equal(headers["idempotency-key"], "key-1");
  assert.equal(headers["stripe-version"], "2026-12-16.endive");
  assert.equal(body, "mode=subscription");
  const failing = connectStripe(env, { fetchImpl: async () => Response.json({ error: { message: "No such price" } }, { status: 400 }) });
  await assert.rejects(failing.session("cs"), /answered 400: No such price/);
  await assert.rejects(buyRoute(asking({}), { db: null, stripe: null, now: NOW }).then(async (r) => { throw new Error(String(r.status)); }), /503/);
});
