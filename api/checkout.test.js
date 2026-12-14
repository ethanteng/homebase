"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const { GET, POST, HEAD, handle, PRODUCT, siteOrigin, isAutomated, attribution } = require("./checkout.js");

const CONFIGURED = { STRIPE_SECRET_KEY: "sk_test_123", STRIPE_PRICE_ID: "price_123" };
const SAFARI = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15";

/** A request as a person's browser sends it, unless the test says otherwise. */
function visit(url, { method = "GET", headers = {} } = {}) {
  return new Request(url, { method, headers: { "user-agent": SAFARI, ...headers } });
}

function stripe(result = { ok: true, status: 200, body: { id: "cs_test_1", url: "https://checkout.stripe.com/c/pay/cs_test_1" } }) {
  const calls = [];
  const fetchImpl = async (url, options) => {
    calls.push({ url, options });
    return { ok: result.ok, status: result.status, json: async () => result.body };
  };
  fetchImpl.calls = calls;
  return fetchImpl;
}

const quiet = (fn) => async (...args) => {
  const original = console.error;
  console.error = () => {};
  try { return await fn(...args); } finally { console.error = original; }
};

test("a visit starts a Checkout Session for the configured price and goes to it", async () => {
  const fetchImpl = stripe();
  const res = await handle(visit("https://www.uncloud.life/buy"), CONFIGURED, fetchImpl);
  assert.equal(res.status, 303);
  assert.equal(res.headers.get("Location"), "https://checkout.stripe.com/c/pay/cs_test_1");
  assert.equal(res.headers.get("Cache-Control"), "no-store");

  const [{ url, options }] = fetchImpl.calls;
  assert.equal(url, "https://api.stripe.com/v1/checkout/sessions");
  assert.equal(options.method, "POST");
  assert.equal(options.headers.Authorization, "Bearer sk_test_123");
  const form = new URLSearchParams(options.body);
  assert.equal(form.get("mode"), "payment");
  assert.equal(form.get("line_items[0][price]"), "price_123");
  assert.equal(form.get("line_items[0][quantity]"), "1");
  assert.equal(form.get("success_url"), "https://www.uncloud.life/thanks");
  assert.equal(form.get("cancel_url"), "https://www.uncloud.life/#pricing");
  assert.equal(form.get("allow_promotion_codes"), "true");
  // The webhook sends download links only for sessions carrying this.
  assert.equal(form.get("metadata[product]"), PRODUCT);
  // The refund promise sits under the Pay button, apart from the delivery note above it.
  assert.equal(form.get("custom_text[after_submit][message]"), "30-day money-back guarantee.");
  assert.doesNotMatch(form.get("custom_text[submit][message]"), /refund/);
});

test("a preview deployment gets its buyers back to itself", async () => {
  const fetchImpl = stripe();
  await handle(visit("https://homebase-git-x.vercel.app/api/checkout"), CONFIGURED, fetchImpl);
  const form = new URLSearchParams(fetchImpl.calls[0].options.body);
  assert.equal(form.get("success_url"), "https://homebase-git-x.vercel.app/thanks");
  assert.equal(siteOrigin("not a url"), "https://www.uncloud.life");
});

test("checkout keeps validated Analytics identifiers on the session only", async () => {
  const env = { ...CONFIGURED, GA4_PURCHASE_API_SECRET: "ga-test-secret" };
  const fetchImpl = stripe();
  const cookie = "_ga=GA1.1.123.456; __Secure-uncloud-measurement=123.456|1790000000";
  for (const headers of [{ cookie }, { cookie: cookie.replace("_ga=", "other=") }]) {
    const result = await handle(visit("https://www.uncloud.life/buy?utm_campaign=uncloud_mac_v2", { headers }), env, fetchImpl);
    assert.equal(result.status, 303);
  }
  const [measured, unmeasured] = fetchImpl.calls.map(({ options }) => new URLSearchParams(options.body));
  assert.equal(measured.get("metadata[ga_client_id]"), "123.456");
  assert.equal(measured.get("metadata[ga_session_id]"), "1790000000");
  assert.equal(measured.get("payment_intent_data[metadata][ga_client_id]"), null);
  assert.equal(unmeasured.get("metadata[ga_client_id]"), null);
  assert.equal(unmeasured.get("payment_intent_data[metadata][utm_campaign]"), "uncloud_mac_v2");
});

test("an http request URL from Vercel still sends Stripe https return URLs", async () => {
  const fetchImpl = stripe();
  await handle(visit("http://www.uncloud.life/buy"), CONFIGURED, fetchImpl);
  const form = new URLSearchParams(fetchImpl.calls[0].options.body);
  assert.equal(form.get("success_url"), "https://www.uncloud.life/thanks");
  assert.equal(form.get("cancel_url"), "https://www.uncloud.life/#pricing");
  assert.equal(siteOrigin("http://homebase-git-x.vercel.app/api/checkout"), "https://homebase-git-x.vercel.app");
  assert.equal(siteOrigin("http://127.0.0.1:3000/buy"), "http://127.0.0.1:3000");
});

test("without Stripe settings, nothing is called and the visitor gets a page saying so", quiet(async () => {
  for (const env of [{}, { STRIPE_SECRET_KEY: "sk_test_123" }, { STRIPE_PRICE_ID: "price_123" }]) {
    const fetchImpl = stripe();
    const res = await handle(visit("https://www.uncloud.life/buy"), env, fetchImpl);
    assert.equal(res.status, 503);
    assert.equal(fetchImpl.calls.length, 0);
    assert.match(res.headers.get("Content-Type"), /text\/html/);
    assert.match(await res.text(), /Nothing was charged[\s\S]*hello@uncloud\.life/);
  }
}));

test("a Stripe error or an odd answer is a page, not a redirect", quiet(async () => {
  for (const result of [
    { ok: false, status: 400, body: { error: { message: "No such price: 'price_123'" } } },
    { ok: true, status: 200, body: { id: "cs_test_1" } },
    { ok: true, status: 200, body: { id: "cs_test_1", url: "http://checkout.stripe.com/c/pay/cs_test_1" } }
  ]) {
    const res = await handle(visit("https://www.uncloud.life/buy"), CONFIGURED, stripe(result));
    assert.equal(res.status, 502);
    assert.equal(res.headers.get("Location"), null);
  }
}));

test("on Vercel, GET reads process.env, not the event the runtime passes as its second argument", async () => {
  const saved = { fetch: globalThis.fetch, key: process.env.STRIPE_SECRET_KEY, price: process.env.STRIPE_PRICE_ID };
  const fetchImpl = stripe();
  globalThis.fetch = fetchImpl;
  Object.assign(process.env, CONFIGURED);
  try {
    // What @edge-runtime/node-utils does: webHandler(request, toFetchEvent(request)).
    const res = await GET(visit("https://www.uncloud.life/buy"), { waitUntil() {} });
    assert.equal(res.status, 303);
    assert.equal(new URLSearchParams(fetchImpl.calls[0].options.body).get("line_items[0][price]"), "price_123");
  } finally {
    globalThis.fetch = saved.fetch;
    for (const [name, value] of [["STRIPE_SECRET_KEY", saved.key], ["STRIPE_PRICE_ID", saved.price]]) {
      if (value === undefined) delete process.env[name];
      else process.env[name] = value;
    }
  }
});

test("link previews, prefetches and scripts get a continue page and make no session", async () => {
  const automated = [
    { "user-agent": "Slackbot-LinkExpanding 1.0 (+https://api.slack.com/robots)" },
    // iMessage's link preview.
    { "user-agent": "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_11_1) AppleWebKit/601.2.4 (KHTML, like Gecko) Version/9.0.1 Safari/601.2.4 facebookexternalhit/1.1 Facebot Twitterbot/1.0" },
    { "user-agent": "LinkedInBot/1.0 (compatible; Mozilla/5.0; Apache-HttpClient +http://www.linkedin.com)" },
    { "user-agent": "Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)" },
    { "user-agent": "Mozilla/5.0 (compatible; Discordbot/2.0; +https://discordapp.com)" },
    { "user-agent": "TelegramBot (like TwitterBot)" },
    // Microsoft Teams' link preview.
    { "user-agent": "Mozilla/5.0 (Windows NT 6.1; WOW64) SkypeUriPreview Preview/0.5 skype-url-preview@microsoft.com" },
    // WhatsApp's link preview, which Signal also sends.
    { "user-agent": "WhatsApp/2.23.20.0 A" },
    { "user-agent": "curl/8.4.0" },
    { "user-agent": "" },
    { "sec-purpose": "prefetch;prerender" },
    { purpose: "prefetch" },
    // Safari loading a Top Sites thumbnail.
    { "x-purpose": "preview" }
  ];
  for (const headers of automated) {
    const fetchImpl = stripe();
    const res = await handle(visit("https://www.uncloud.life/buy?utm_source=hn", { headers }), CONFIGURED, fetchImpl);
    assert.equal(res.status, 200, JSON.stringify(headers));
    assert.equal(fetchImpl.calls.length, 0, JSON.stringify(headers));
    assert.equal(res.headers.get("X-Robots-Tag"), "noindex");
    const page = await res.text();
    assert.match(page, /<form method="post" action="\/buy\?utm_source=hn">/);
    assert.match(page, /Continue to checkout/);
  }
});

test("people on phones and in-app browsers still go straight to checkout", () => {
  for (const agent of [
    SAFARI,
    "Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1",
    "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36",
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0",
    "Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/15E148 [LinkedInApp]/9.30",
    // WhatsApp's in-app browser, which names WhatsApp after a normal browser agent.
    "Mozilla/5.0 (Linux; Android 14; Pixel 8; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/131.0.0.0 Mobile Safari/537.36 WhatsApp/2.24.25",
    // A CUBOT phone, and a browser build that calls itself a preview.
    "Mozilla/5.0 (Linux; Android 13; CUBOT P50) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36",
    "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.4 Safari/605.1.15 Preview"
  ]) {
    assert.equal(isAutomated(visit("https://www.uncloud.life/buy", { headers: { "user-agent": agent } })), false, agent);
  }
});

test("the continue page's POST starts checkout, whoever sends it", async () => {
  const fetchImpl = stripe();
  const res = await handle(visit("https://www.uncloud.life/buy", { method: "POST", headers: { "user-agent": "" } }), CONFIGURED, fetchImpl);
  assert.equal(res.status, 303);
  assert.equal(fetchImpl.calls.length, 1);
  assert.equal(typeof POST, "function");
});

test("HEAD never makes a session", async () => {
  const res = await HEAD(visit("https://www.uncloud.life/buy", { method: "HEAD" }));
  assert.equal(res.status, 200);
  assert.equal(res.headers.get("Location"), null);
});

test("campaign fields on /buy are kept on the session and its payment", async () => {
  const fetchImpl = stripe();
  const long = "x".repeat(300);
  await handle(visit(`https://www.uncloud.life/buy?utm_source=hn&utm_medium=post&utm_campaign=show_hn&ref=friends&email=a%40b.c&utm_content=${long}`), CONFIGURED, fetchImpl);
  const form = new URLSearchParams(fetchImpl.calls[0].options.body);
  assert.equal(form.get("metadata[utm_source]"), "hn");
  assert.equal(form.get("metadata[utm_campaign]"), "show_hn");
  assert.equal(form.get("metadata[ref]"), "friends");
  assert.equal(form.get("payment_intent_data[metadata][utm_medium]"), "post");
  assert.equal(form.get("metadata[utm_content]").length, 100);
  // Only the listed fields are copied.
  assert.equal(form.get("metadata[email]"), null);
  assert.deepEqual(attribution("not a url"), {});
});
