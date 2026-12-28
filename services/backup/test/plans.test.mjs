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

test("the night finds payments without a webhook or poll and delivers unclaimed codes", async () => {
  await withService(async ({ db, stripe, sent, buy, call, night }) => {
    const { session: website } = await buy();
    await call(checkoutRoute, { tb: 1, billed: "month", claim: secret() });
    const host = [...stripe.sessions.keys()].at(-1);
    for (const session of [website, host]) stripe.pay(session);

    await night(after(1));
    assert.equal((await db.query("select id from subscriptions where paid_at is not null")).rows.length, 2);
    await night(new Date(after(1).getTime() + 60_000));
    assert.ok(sent.some((email) => email.text.includes(purchaseCode(website, stripe.codeSecret))));
    assert.ok(!sent.some((email) => email.text.includes(purchaseCode(host, stripe.codeSecret))));
    await night(new Date(after(1).getTime() + 3_601_000));
    assert.equal(sent.filter((email) => email.text.includes(purchaseCode(website, stripe.codeSecret))).length, 1);
    assert.equal(sent.filter((email) => email.text.includes(purchaseCode(host, stripe.codeSecret))).length, 1);
  });
});

test("a failed bank payment clears the pending checkout without letting stale events undo a payment", async () => {
  await withService(async ({ stripe, hear, call }) => {
    const claim = secret();
    await call(checkoutRoute, { tb: 1, billed: "month", claim });
    const [session] = stripe.sessions.keys();
    const asking = { claim, name: "Mac mini", credential: secret() };
    const complete = stripe.pay(session, { settles: false });
    const failed = { ...complete, type: "checkout.session.async_payment_failed" };
    assert.deepEqual(await call(claimRoute, asking), { status: 200, state: "processing" });
    await hear(failed);
    await hear(complete);
    assert.deepEqual(await call(claimRoute, asking), { status: 200, state: "expired", reason: "payment_failed" });
    assert.deepEqual(await call(purchaseCodeRoute, { session }), { status: 200, state: "failed" });

    // If Stripe later says it was paid, that answer wins even when the failure event is replayed.
    stripe.pay(session);
    await hear(failed);
    assert.equal((await call(claimRoute, asking)).state, "paid");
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
    await night(new Date(closing.getTime() + 60_000));
    assert.ok(sent.some((email) => email.subject.includes("due to be removed") && email.text.includes(id)));
    assert.equal((await db.query("select * from checks where household_id = $1", [id])).rows.length, 0);

    // Buying again, from the same host, opens it again.
    const claim = secret();
    await call(checkoutRoute, { tb: 2, billed: "month", claim }, { token, now: closing });
    const session = [...stripe.sessions.keys()].at(-1);
    assert.equal(stripe.sessions.get(session).customer, stripe.sessions.get([...stripe.sessions.keys()][0]).customer);
    await hear(stripe.pay(session), closing);
    assert.deepEqual([account.disabled, account.quota], [false, 2000]);
    assert.equal((await db.query("select id from alerts where household_id = $1 and kind = 'removal' and cleared_at is null", [id])).rows.length, 0);
    assert.deepEqual(await call(claimRoute, { claim, credential: token }, { now: closing }), { status: 200, state: "paid" });
    assert.equal((await plan(closing)).tb, 2);
    await assert.rejects(call(checkoutRoute, { tb: 1, billed: "month", claim: secret() }, { token }), refused("has_plan"));
  });
});

test("renewal reopens storage even when closing it lost the provider response", async () => {
  await withService(async ({ db, stripe, idrive, hear, call, household, night }) => {
    const { id, token, subscription, account } = await household();
    await hear(stripe.change(subscription, { status: "canceled", ended_at: NOW.getTime() / 1000 }));
    const disable = idrive.reseller.disableUser;
    idrive.reseller.disableUser = async (email) => {
      await disable(email);
      throw new Error("The response was lost.");
    };
    const closing = after(KEEP_DAYS + 1);
    await night(closing);
    assert.equal(account.disabled, true);
    const saved = (await db.query("select disabled_at, disable_pending from households where id = $1", [id])).rows[0];
    assert.deepEqual(saved, { disabled_at: null, disable_pending: true });

    await call(checkoutRoute, { tb: 1, billed: "month", claim: secret() }, { token, now: closing });
    await hear(stripe.pay([...stripe.sessions.keys()].at(-1)), closing);
    assert.deepEqual([account.disabled, account.quota], [false, 1000]);
    assert.equal((await db.query("select disable_pending from households where id = $1", [id])).rows[0].disable_pending, false);
    assert.equal((await db.query("select id from alerts where household_id = $1 and kind = 'removal' and cleared_at is null", [id])).rows.length, 0);
  });
});

test("the night reopens a paid account even when its recorded quota already matches", async () => {
  await withService(async ({ db, idrive, household, night }) => {
    const { id, account } = await household();
    await idrive.reseller.disableUser(account.email);
    await db.query("update households set disabled_at = $2 where id = $1", [id, NOW]);
    assert.equal(account.disabled, true);
    await night(after(1));
    assert.deepEqual([account.disabled, account.quota], [false, 1000]);
  });
});

test("plan lookups distinguish unavailable IDrive usage from having free space", async () => {
  await withService(async ({ idrive, call, household }) => {
    const { token } = await household();
    const users = idrive.reseller.users;
    idrive.reseller.users = async () => { throw new Error("IDrive timed out."); };
    const { plan } = await call(planRoute, undefined, { token });
    assert.equal(plan.usedBytes, null);
    assert.ok(!Object.hasOwn(plan, "full"));
    idrive.reseller.users = users;
    assert.equal((await call(planRoute, undefined, { token })).plan.full, false);
  });
});

test("the night sends operator alerts before asking Stripe about pending checkouts", async () => {
  await withService(async ({ db, stripe, sent, buy, night }) => {
    const { session } = await buy();
    await db.query("insert into alerts (kind, said, first_at, last_at) values ('setup', 'Needs attention', $1, $1)", [NOW]);
    const read = stripe.session;
    stripe.session = (id) => {
      assert.equal(id, session);
      assert.ok(sent.some((email) => email.text.includes("Needs attention")));
      return read(id);
    };
    const { ran } = await night(after(1));
    assert.equal(ran.find(({ job }) => job === "plans").checkouts, 1);
  });
});

test("the night catches a change to a yearly plan that Stripe's message about never arrived", async () => {
  await withService(async ({ stripe, call, household, night }) => {
    const { token, subscription, account } = await household(1, "year");
    const item = stripe.subscriptions.get(subscription).items.data[0];
    stripe.change(subscription, { items: { data: [{ ...item, quantity: 3 }] } });
    await night(after(1));
    assert.equal(account.quota, 3000);
    assert.equal((await call(planRoute, undefined, { token, now: after(1) })).plan.tb, 3);
    // Once a night is enough, however many calls the night has.
    const asked = stripe.calls.filter((name) => name === "subscription").length;
    await night(new Date(after(1).getTime() + 10 * 60_000));
    assert.equal(stripe.calls.filter((name) => name === "subscription").length, asked);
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
  await assert.rejects(buyRoute(asking({}), { db: null, stripe: null, now: NOW }).then(async (r) => { throw new Error(String(r.status)); }), /503/);
});

test("Stripe errors don't print request paths, provider messages, or transport details", async () => {
  const env = {
    STRIPE_SECRET_KEY: "rk_test_1", STRIPE_WEBHOOK_SECRET: "w", STRIPE_BACKUP_PRICE_MONTHLY: "m",
    STRIPE_BACKUP_PRICE_YEARLY: "y", BACKUP_CODE_SECRET: "c",
  };
  const session = "cs_live_private_checkout";
  const rejected = connectStripe(env, {
    fetchImpl: async () => Response.json({ error: { message: `No checkout ${session}` } }, { status: 404 }),
  });
  await assert.rejects(rejected.session(session), (error) => {
    assert.equal(error.status, 404);
    assert.equal(error.message, "Stripe could not read a checkout (HTTP 404).");
    return true;
  });
  const unreachable = connectStripe(env, { fetchImpl: async (url) => { throw new Error(`Couldn't reach ${url}`); } });
  await assert.rejects(unreachable.session(session), { message: "Stripe could not read a checkout." });
});
