"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const crypto = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const { POST, handle, DOWNLOADS, APP_STORE_URL, APP_STORE_QR, verifiedEvent, downloadEmail } = require("./stripe-webhook.js");
const { handle: checkCode, isValid, purchaseCode, ledgerToken } = require("./install-code.js");
const { nameFields } = require("../lib/customer-list.js");

const SECRET = "whsec_test_secret";
const CODE_SECRET = "install-code-secret";
const CONFIGURED = { STRIPE_WEBHOOK_SECRET: SECRET, MAILTRAP_TOKEN: "token", INSTALL_CODE_SECRET: CODE_SECRET };
const NOW = 1_790_000_000_000;
const now = () => NOW;

function session(overrides = {}) {
  return {
    id: "cs_test_1",
    object: "checkout.session",
    payment_status: "paid",
    metadata: { product: "uncloud-home" },
    customer_details: { email: "buyer@example.com" },
    ...overrides
  };
}

const event = (object, type = "checkout.session.completed", livemode = false) =>
  JSON.stringify({ id: "evt_1", object: "event", type, livemode, created: NOW / 1000, data: { object } });

const codeIn = (body) => /([2-9A-HJ-NP-Z]{4}-){3}[2-9A-HJ-NP-Z]{4}/.exec(body)?.[0];

function sign(payload, { secret = SECRET, at = NOW / 1000 } = {}) {
  const signature = crypto.createHmac("sha256", secret).update(`${at}.${payload}`).digest("hex");
  return `t=${at},v1=${signature}`;
}

function delivery(payload, signature = sign(payload)) {
  return new Request("https://www.uncloud.life/api/stripe-webhook", {
    method: "POST",
    headers: { "Content-Type": "application/json", "Stripe-Signature": signature },
    body: payload
  });
}

function mailtrap(result = { ok: true, status: 200 }) {
  const calls = [];
  const fetchImpl = async (url, options) => {
    calls.push({ url, options });
    return { ok: result.ok, status: result.status, text: async () => "" };
  };
  fetchImpl.calls = calls;
  return fetchImpl;
}

const quiet = (fn) => async (...args) => {
  const { error, log } = console;
  console.error = () => {};
  console.log = () => {};
  try { return await fn(...args); } finally { Object.assign(console, { error, log }); }
};

test("a paid Uncloud checkout emails the buyer the download links", quiet(async () => {
  const fetchImpl = mailtrap();
  const res = await handle(delivery(event(session())), CONFIGURED, fetchImpl, now);
  assert.equal(res.status, 200);
  assert.deepEqual(await res.json(), { received: true, sent: true });

  const [{ url, options }] = fetchImpl.calls;
  assert.equal(url, "https://send.api.mailtrap.io/api/send");
  assert.equal(options.headers["Api-Token"], "token");
  const sent = JSON.parse(options.body);
  assert.deepEqual(sent.to, [{ email: "buyer@example.com" }]);
  assert.deepEqual(sent.from, { email: "hello@uncloud.life", name: "Uncloud" });
  assert.equal(sent.subject, "Your Uncloud download and install code");
  for (const link of [DOWNLOADS.arm64, DOWNLOADS.x64]) {
    assert.ok(sent.text.includes(link), `text lacks ${link}`);
    assert.ok(sent.html.includes(`href="${link}"`), `html lacks ${link}`);
  }
  assert.match(sent.text, /help#set-up/);
  // The same install code in both, the one this session always gets.
  const code = codeIn(sent.text);
  assert.equal(code, purchaseCode("cs_test_1", CODE_SECRET, false));
  assert.equal(codeIn(sent.html), code);
}));

test("a live purchase's code sets up a host, and a test-mode purchase's never does", quiet(async () => {
  const live = mailtrap();
  await handle(delivery(event(session({ id: "cs_live_1" }), "checkout.session.completed", true)), CONFIGURED, live, now);
  const liveCode = codeIn(JSON.parse(live.calls[0].options.body).text);
  assert.ok(isValid(liveCode, CODE_SECRET));

  const test = mailtrap();
  await handle(delivery(event(session({ id: "cs_live_1" }))), CONFIGURED, test, now);
  const testCode = codeIn(JSON.parse(test.calls[0].options.body).text);
  assert.notEqual(testCode, liveCode);
  assert.ok(!isValid(testCode, CODE_SECRET));
}));

test("only signed live payments with an Analytics session are counted, with a stable transaction ID", quiet(async () => {
  const env = { ...CONFIGURED, GA4_PURCHASE_API_SECRET: "ga-test-secret" };
  const checkout = session({
    id: "cs_live_99",
    currency: "usd",
    amount_total: 10400,
    total_details: { amount_tax: 500 },
    metadata: { product: "uncloud-home", ga_client_id: "123.456", ga_session_id: "1790000000" }
  });
  const fetchImpl = mailtrap();
  for (const payload of [
    event(checkout, "checkout.session.completed", true),
    event(checkout, "checkout.session.async_payment_succeeded", true),
    event(checkout, "checkout.session.completed", false),
    event({ ...checkout, payment_status: "unpaid" }, "checkout.session.completed", true),
    event({ ...checkout, payment_status: "no_payment_required", amount_total: 0 }, "checkout.session.completed", true),
    event({ ...checkout, metadata: { product: "uncloud-home" } }, "checkout.session.completed", true)
  ]) {
    const result = await handle(delivery(payload), env, fetchImpl, now);
    assert.equal(result.status, 200);
  }
  const rejected = await handle(delivery(event(checkout, "checkout.session.completed", true), "invalid"), env, fetchImpl, now);
  assert.equal(rejected.status, 400);
  const measurements = fetchImpl.calls.filter(({ url }) => new URL(url).hostname === "www.google-analytics.com");
  assert.equal(measurements.length, 2);
  assert.equal(measurements[0].options.body, measurements[1].options.body);
  const body = JSON.parse(measurements[0].options.body);
  assert.equal(body.client_id, "123.456");
  assert.equal(body.timestamp_micros, NOW * 1000);
  assert.equal(body.events[0].name, "purchase");
  assert.deepEqual(body.events[0].params, {
    transaction_id: crypto.createHash("sha256").update("cs_live_99").digest("hex").slice(0, 32),
    session_id: 1790000000,
    value: 99,
    tax: 5,
    currency: "USD",
    items: [{ item_id: "uncloud-home", item_name: "Uncloud Home", price: 99, quantity: 1 }]
  });
  assert.doesNotMatch(measurements[0].options.body, /buyer@example.com|cs_live_99/);
}));

test("an Analytics outage retries the measurement without resending the receipt", quiet(async () => {
  const env = { ...CONFIGURED, GA4_PURCHASE_API_SECRET: "ga-test-secret" };
  const payload = event(session({
    id: "cs_live_99",
    currency: "usd",
    amount_total: 7400,
    metadata: { product: "uncloud-home", ga_client_id: "123.456", ga_session_id: "1790000000" }
  }), "checkout.session.completed", true);
  const destinations = [];
  const result = await handle(delivery(payload), env, async (url) => {
    const host = new URL(url).hostname;
    destinations.push(host);
    return host === "www.google-analytics.com" ? { ok: false, status: 503 } : { ok: true };
  }, now);
  assert.equal(result.status, 200);
  assert.equal(destinations.filter((host) => host === "www.google-analytics.com").length, 2);
  assert.equal(destinations.filter((host) => host === "send.api.mailtrap.io").length, 1);
}));

test("a live purchase's code is reported to the backup service once the email has gone", quiet(async () => {
  const fetchImpl = mailtrap();
  await handle(delivery(event(session({ id: "cs_live_9" }), "checkout.session.completed", true)), CONFIGURED, fetchImpl, now);
  assert.equal(fetchImpl.calls.length, 2);
  const [email, ledger] = fetchImpl.calls;
  assert.match(email.url, /mailtrap/);
  assert.equal(ledger.url, "https://backup.uncloud.life/api/ledger/install-codes");
  assert.equal(ledger.options.headers.Authorization, `Bearer ${ledgerToken(CODE_SECRET)}`);
  assert.deepEqual(JSON.parse(ledger.options.body), {
    code: purchaseCode("cs_live_9", CODE_SECRET, true),
    session: "cs_live_9",
    email: "buyer@example.com"
  });

  // Not a test-mode purchase, whose code never works; and not before the email has gone.
  const testMode = mailtrap();
  await handle(delivery(event(session())), CONFIGURED, testMode, now);
  assert.equal(testMode.calls.length, 1);
  const unsent = mailtrap({ ok: false, status: 503 });
  await handle(delivery(event(session(), "checkout.session.completed", true)), CONFIGURED, unsent, now);
  assert.equal(unsent.calls.length, 1);
}));

test("the backup service not answering doesn't hold up the buyer's email", quiet(async () => {
  let sent = 0;
  const fetchImpl = async (url) => {
    if (/mailtrap/.test(url)) {
      sent += 1;
      return { ok: true, status: 200, text: async () => "" };
    }
    throw new Error("ECONNREFUSED");
  };
  const res = await handle(delivery(event(session(), "checkout.session.completed", true)), CONFIGURED, fetchImpl, now);
  assert.equal(res.status, 200);
  assert.deepEqual(await res.json(), { received: true, sent: true });
  assert.equal(sent, 1);
}));

const MAILERLITE = "https://connect.mailerlite.com/api/subscribers";
const WITH_MAILERLITE = { ...CONFIGURED, MAILERLITE_API_KEY: "ml-key" };

test("a live buyer joins the MailerLite customers group, with their name when Stripe has it", quiet(async () => {
  const joined = async (customer_details, live = true) => {
    const fetchImpl = mailtrap();
    const res = await handle(delivery(event(session({ customer_details }), "checkout.session.completed", live)), WITH_MAILERLITE, fetchImpl, now);
    assert.equal(res.status, 200);
    return fetchImpl.calls.filter(({ url }) => url === MAILERLITE);
  };

  const [call, ...others] = await joined({ email: "buyer@example.com", name: "Dana Q Buyer" });
  assert.equal(others.length, 0);
  assert.equal(call.options.method, "POST");
  assert.equal(call.options.redirect, "error");
  assert.equal(call.options.headers.Authorization, "Bearer ml-key");
  assert.deepEqual(JSON.parse(call.options.body), {
    email: "buyer@example.com",
    fields: { name: "Dana", last_name: "Q Buyer", unc_activation_code: purchaseCode("cs_test_1", CODE_SECRET, true), unc_activation_code_redeemed: 0 },
    groups: ["208307388297512071"],
    status: "active"
  });

  const [nameless] = await joined({ email: "buyer@example.com", name: null });
  assert.deepEqual(JSON.parse(nameless.options.body).fields, { unc_activation_code: purchaseCode("cs_test_1", CODE_SECRET, true), unc_activation_code_redeemed: 0 });
  assert.equal((await joined({ email: "buyer@example.com", name: "Dana Buyer" }, false)).length, 0);
}));

/** MailerLite keeping one person as it does, and the backup service keeping which codes were used. */
function services({ used = new Set(), ledgerDown = false, beforeAdding = async () => {} } = {}) {
  let person = null;
  const fetchImpl = async (url, options) => {
    const body = options.body && JSON.parse(options.body);
    if (url === MAILERLITE) {
      await beforeAdding(fetchImpl);
      person = { id: "42", fields: { ...person?.fields, ...body.fields } };
    } else if (url.startsWith(MAILERLITE)) {
      if (!person) return new Response("{}", { status: 404 });
      if (options.method === "PUT") Object.assign(person.fields, body.fields);
      return Response.json({ data: person });
    } else if (url.startsWith("https://backup.uncloud.life/")) {
      if (ledgerDown) throw new Error("ECONNREFUSED");
      if (url.endsWith("/used")) {
        used.add(body.code);
        return Response.json({ recorded: true, revoked: false, email: "buyer@example.com" });
      }
      return Response.json({ recorded: true, used: used.has(body.code) });
    }
    return Response.json({});
  };
  return { fetchImpl, person: () => person, set: (changes) => { ledgerDown = changes.ledgerDown; } };
}

const buys = (id, fetchImpl) => handle(delivery(event(session({ id }), "checkout.session.completed", true)), WITH_MAILERLITE, fetchImpl, now);
const uses = (code, fetchImpl) => checkCode(
  new Request("https://www.uncloud.life/api/install-code", { method: "POST", body: JSON.stringify({ code }) }), WITH_MAILERLITE, fetchImpl);
const redeemed = ({ person }) => person().fields.unc_activation_code_redeemed;

test("a code goes in as not redeemed, is marked when it's used, and stays marked when Stripe delivers again", quiet(async () => {
  const world = services();
  await buys("cs_live_1", world.fetchImpl);
  assert.equal(redeemed(world), 0);
  await uses(purchaseCode("cs_live_1", CODE_SECRET, true), world.fetchImpl);
  assert.equal(redeemed(world), 1);
  await buys("cs_live_1", world.fetchImpl);
  assert.equal(redeemed(world), 1);
}));

test("a code used before MailerLite has its buyer is still marked", quiet(async () => {
  const code = purchaseCode("cs_live_1", CODE_SECRET, true);
  const world = services({ beforeAdding: (fetchImpl) => uses(code, fetchImpl) });
  await buys("cs_live_1", world.fetchImpl);
  assert.equal(redeemed(world), 1);
}));

test("a second purchase's code doesn't keep the first's mark, even with the backup service down", quiet(async () => {
  const world = services();
  await buys("cs_live_1", world.fetchImpl);
  await uses(purchaseCode("cs_live_1", CODE_SECRET, true), world.fetchImpl);
  world.set({ ledgerDown: true });
  await buys("cs_live_2", world.fetchImpl);
  assert.equal(world.person().fields.unc_activation_code, purchaseCode("cs_live_2", CODE_SECRET, true));
  assert.equal(redeemed(world), 0);
}));

test("MailerLite failing is tried once more and never has Stripe resend the buyer's email", quiet(async () => {
  for (const [answer, tries] of [
    [() => { throw new Error("ECONNREFUSED"); }, 2],
    [() => ({ ok: false, status: 503 }), 2],
    [() => ({ ok: false, status: 429 }), 2],
    [() => ({ ok: false, status: 422 }), 1]
  ]) {
    const calls = [];
    const res = await handle(delivery(event(session(), "checkout.session.completed", true)), WITH_MAILERLITE, async (url) => {
      calls.push(url);
      return url === MAILERLITE ? answer() : { ok: true, status: 200, json: async () => ({}), text: async () => "" };
    }, now);
    assert.equal(res.status, 200);
    assert.deepEqual(await res.json(), { received: true, sent: true });
    assert.equal(calls.filter((url) => url === MAILERLITE).length, tries);
    assert.equal(calls.filter((url) => /mailtrap/.test(url)).length, 1);
  }

  // When the email itself failed, Stripe delivers again, and the buyer joins then.
  const unsent = mailtrap({ ok: false, status: 503 });
  await handle(delivery(event(session(), "checkout.session.completed", true)), WITH_MAILERLITE, unsent, now);
  assert.equal(unsent.calls.filter(({ url }) => url === MAILERLITE).length, 0);
}));

test("names from a card are split for the emails' greeting, and not left in capitals", () => {
  assert.deepEqual(nameFields("Dana Buyer"), { name: "Dana", last_name: "Buyer" });
  assert.deepEqual(nameFields("  DANA  J O'BUYER-SMITH "), { name: "Dana", last_name: "J O'Buyer-Smith" });
  assert.deepEqual(nameFields("zoë buyer"), { name: "Zoë", last_name: "Buyer" });
  assert.deepEqual(nameFields("Dana McBuyer"), { name: "Dana", last_name: "McBuyer" });
  assert.deepEqual(nameFields("Dana"), { name: "Dana" });
  for (const none of ["", "  ", null, undefined]) assert.deepEqual(nameFields(none), {});
});

test("Stripe delivering a purchase again emails the same code again", quiet(async () => {
  const first = mailtrap();
  const again = mailtrap();
  const payload = event(session(), "checkout.session.completed", true);
  await handle(delivery(payload), CONFIGURED, first, now);
  await handle(delivery(payload), CONFIGURED, again, now);
  const code = (calls) => codeIn(JSON.parse(calls[0].options.body).text);
  assert.equal(code(first.calls), code(again.calls));
}));

test("a payment that settles later is emailed when it succeeds, not when checkout ends", quiet(async () => {
  const pending = mailtrap();
  await handle(delivery(event(session({ payment_status: "unpaid" }))), CONFIGURED, pending, now);
  assert.equal(pending.calls.length, 0);

  const settled = mailtrap();
  const res = await handle(delivery(event(session(), "checkout.session.async_payment_succeeded")), CONFIGURED, settled, now);
  assert.equal(res.status, 200);
  assert.equal(settled.calls.length, 1);
}));

test("a checkout a 100% promotion code paid for is fulfilled too", quiet(async () => {
  const fetchImpl = mailtrap();
  await handle(delivery(event(session({ payment_status: "no_payment_required" }))), CONFIGURED, fetchImpl, now);
  assert.equal(fetchImpl.calls.length, 1);
}));

test("other events and other products are acknowledged without an email", quiet(async () => {
  for (const payload of [
    event(session({ metadata: {} })),
    event(session({ metadata: { product: "something-else" } })),
    event(session(), "checkout.session.expired"),
    event({ id: "pi_1", object: "payment_intent" }, "payment_intent.succeeded")
  ]) {
    const fetchImpl = mailtrap();
    const res = await handle(delivery(payload), CONFIGURED, fetchImpl, now);
    assert.equal(res.status, 200, payload);
    assert.equal(fetchImpl.calls.length, 0, payload);
  }
}));

test("a delivery Stripe didn't sign, or signed too long ago, is refused", quiet(async () => {
  const payload = event(session());
  for (const signature of [
    "",
    "t=1790000000",
    sign(payload, { secret: "whsec_someone_else" }),
    sign(payload, { at: NOW / 1000 - 301 }),
    sign(event(session({ customer_details: { email: "attacker@example.com" } })))
  ]) {
    const fetchImpl = mailtrap();
    const res = await handle(delivery(payload, signature), CONFIGURED, fetchImpl, now);
    assert.equal(res.status, 400, signature);
    assert.equal(fetchImpl.calls.length, 0);
  }
}));

test("any one of several v1 signatures may match, as while a secret is being rolled", () => {
  const payload = event(session());
  const good = sign(payload).split(",")[1];
  const header = `t=${NOW / 1000},v1=${"0".repeat(64)},${good},v0=ignored`;
  assert.equal(verifiedEvent(Buffer.from(payload), header, SECRET, NOW).type, "checkout.session.completed");
});

test("when the email can't be sent, Stripe is told to try again", quiet(async () => {
  const res = await handle(delivery(event(session())), CONFIGURED, mailtrap({ ok: false, status: 503 }), now);
  assert.equal(res.status, 500);
}));

test("unconfigured, every delivery fails so Stripe keeps it for later", quiet(async () => {
  for (const env of [
    {},
    { STRIPE_WEBHOOK_SECRET: SECRET },
    { MAILTRAP_TOKEN: "token" },
    // An email without a code would be a download that can't be set up.
    { STRIPE_WEBHOOK_SECRET: SECRET, MAILTRAP_TOKEN: "token" }
  ]) {
    const fetchImpl = mailtrap();
    const res = await handle(delivery(event(session())), env, fetchImpl, now);
    assert.equal(res.status, 500);
    assert.equal(fetchImpl.calls.length, 0);
  }
}));

test("a paid session without a usable address is acknowledged, not retried", quiet(async () => {
  const fetchImpl = mailtrap();
  const res = await handle(delivery(event(session({ customer_details: { email: null } }))), CONFIGURED, fetchImpl, now);
  assert.equal(res.status, 200);
  assert.deepEqual(await res.json(), { received: true, sent: false });
  assert.equal(fetchImpl.calls.length, 0);
}));

test("download, sender and sandbox settings are honoured, and a bad download address isn't used", quiet(async () => {
  const fetchImpl = mailtrap();
  const env = {
    ...CONFIGURED,
    ORDER_EMAIL_FROM: "orders@uncloud.life",
    MAILTRAP_INBOX_ID: "42",
    MAC_DOWNLOAD_ARM64_URL: "https://downloads.example.com/Uncloud-arm64.dmg",
    MAC_DOWNLOAD_X64_URL: "javascript:alert(1)"
  };
  await handle(delivery(event(session())), env, fetchImpl, now);
  const [{ url, options }] = fetchImpl.calls;
  assert.equal(url, "https://sandbox.api.mailtrap.io/api/send/42");
  const sent = JSON.parse(options.body);
  assert.equal(sent.from.email, "orders@uncloud.life");
  assert.ok(sent.text.includes("https://downloads.example.com/Uncloud-arm64.dmg"));
  assert.ok(sent.text.includes(DOWNLOADS.x64));
  assert.ok(!sent.html.includes("javascript:"));
}));

test("the email names both Macs and how to tell them apart, and gives the code", () => {
  const { text, html } = downloadEmail(DOWNLOADS, "K7QM-3XPD-9TWA-HF2R");
  for (const body of [text, html]) {
    assert.match(body, /Apple silicon/);
    assert.match(body, /Intel/);
    assert.match(body, /About This Mac/);
    assert.match(body, /K7QM-3XPD-9TWA-HF2R/);
  }
});

test("the email links the iPhone app, with a QR code the site serves", () => {
  const { text, html } = downloadEmail(DOWNLOADS, "K7QM-3XPD-9TWA-HF2R");
  assert.ok(text.includes(APP_STORE_URL));
  assert.ok(html.includes(`href="${APP_STORE_URL}"`));
  assert.ok(html.includes(`<img src="${APP_STORE_QR}"`));
  const { origin, pathname } = new URL(APP_STORE_QR);
  assert.equal(origin, "https://www.uncloud.life");
  assert.ok(fs.existsSync(path.join(__dirname, "../landing/public", pathname)), `landing/public lacks ${pathname}`);
});

test("on Vercel, POST reads process.env, not the event the runtime passes as its second argument", quiet(async () => {
  const saved = {
    fetch: globalThis.fetch,
    secret: process.env.STRIPE_WEBHOOK_SECRET,
    token: process.env.MAILTRAP_TOKEN,
    code: process.env.INSTALL_CODE_SECRET
  };
  const fetchImpl = mailtrap();
  globalThis.fetch = fetchImpl;
  Object.assign(process.env, CONFIGURED);
  try {
    const payload = event(session());
    // A real clock this time, so the signature is made now.
    const res = await POST(delivery(payload, sign(payload, { at: Math.floor(Date.now() / 1000) })), { waitUntil() {} });
    assert.equal(res.status, 200);
    assert.equal(fetchImpl.calls.length, 1);
  } finally {
    globalThis.fetch = saved.fetch;
    for (const [name, value] of [["STRIPE_WEBHOOK_SECRET", saved.secret], ["MAILTRAP_TOKEN", saved.token], ["INSTALL_CODE_SECRET", saved.code]]) {
      if (value === undefined) delete process.env[name];
      else process.env[name] = value;
    }
  }
}));
