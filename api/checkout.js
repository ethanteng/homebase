"use strict";

// The site's "Buy now" buttons. /buy, rewritten here by vercel.json, starts a Stripe Checkout for
// Uncloud Home and sends the browser to it.
//
// What Uncloud costs is STRIPE_PRICE_ID, a Price in the Stripe dashboard; nothing here names an
// amount, so keep that Price and the price the pages show the same. Stripe asks for the buyer's
// email. When the payment goes through, Stripe tells api/stripe-webhook.js, which emails the
// download links and install code. Every session is marked `metadata.product = PRODUCT`, and that function sends
// links only for sessions with the mark, so nothing else sold on the same Stripe account gets them.
//
// It answers a GET so the button stays a plain link: it works without JavaScript, and
// uncloud.life/buy can be pasted into an email or a post. A session nobody pays for expires after
// 24 hours and charges nobody, so a crawler following the link costs nothing; robots.txt asks
// them not to.
//
// Not every GET is a person, though. Link previews (Slack, iMessage, LinkedIn and the like),
// browser prefetches and crawlers that ignore robots.txt each made a session, so Stripe's list of
// open and expired sessions read as dozens of abandoned checkouts when nobody had looked at one.
// Those requests now get a small page with a "Continue to checkout" button that POSTs back here,
// and no session; a person who was misread as a bot loses one click, not the sale.
//
// The page's utm_* parameters and a ?ref= code ride along on /buy (main.js adds them) and are
// kept on the session's metadata, so a sale in Stripe can be tied to the post or email it came from.

const PRODUCT = "uncloud-home";
const { checkoutMeasurement } = require("../lib/purchase-measurement.js");
const STRIPE_SESSIONS = "https://api.stripe.com/v1/checkout/sessions";
const TIMEOUT_MS = 8000;
const SUPPORT = "hello@uncloud.life";

// Campaign fields copied from /buy's query string onto the session, each cut to Stripe's limits.
const ATTRIBUTION = ["utm_source", "utm_medium", "utm_campaign", "utm_content", "utm_term", "ref"];
const ATTRIBUTION_MAX = 100;

// User agents that are a program fetching the link rather than a person clicking it: chat and
// social link previews, search and SEO crawlers, and command-line or scripted clients. Each is
// written so a real browser doesn't match: "bot" skips CUBOT phones ("CUBOT P50"), WhatsApp is its
// bare preview fetcher ("WhatsApp/2.23.20.0 A"), not its in-app browser (a Chrome or Safari agent
// with "WhatsApp/2.x" at the end), and "preview" is named preview services, not a browser build.
const AUTOMATED_AGENT = new RegExp(
  [
    "(?<!cu)bot\\b", "crawler", "spider", "slurp", "facebookexternalhit", "facebot",
    "^whatsapp/", "skypeuripreview", "url preview", "link ?preview", "web preview",
    "embedly", "quora link", "outbrain",
    "vkshare", "w3c_validator", "headlesschrome", "lighthouse", "curl/", "wget/", "python-requests",
    "python-urllib", "go-http-client", "node-fetch", "axios/", "okhttp", "java/", "libwww",
    "httpclient", "scrapy", "phantomjs"
  ].join("|"),
  "i"
);

function text(value) {
  return typeof value === "string" ? value.trim() : "";
}

/** Reads the settings this function needs, and says plainly which are missing. */
function readConfig(env) {
  const key = text(env.STRIPE_SECRET_KEY);
  const price = text(env.STRIPE_PRICE_ID);
  const missing = [];
  if (!key) missing.push("STRIPE_SECRET_KEY");
  if (!price) missing.push("STRIPE_PRICE_ID");
  return { missing, key, price };
}

/**
 * Where Stripe sends the buyer back to: this deployment, so a preview with test keys comes back
 * to the preview. Only the origin is taken from the request.
 *
 * Vercel's Web adapter builds `request.url` as `http://` unless the Host header names port 443,
 * and a public host doesn't. Stripe refuses an http success or cancel URL in live mode, so a
 * public http origin is read as https. A local server is left as http.
 */
function siteOrigin(requestUrl) {
  try {
    const url = new URL(requestUrl);
    if (url.protocol !== "https:" && url.protocol !== "http:") return "https://www.uncloud.life";
    const host = url.hostname.toLowerCase();
    if (url.protocol === "http:" && host !== "localhost" && host !== "127.0.0.1") url.protocol = "https:";
    return url.origin;
  } catch {
    // Fall through to the public site.
  }
  return "https://www.uncloud.life";
}

/**
 * Whether a request is a prefetch, a link preview or another program rather than a person about to
 * pay. Browsers mark speculative loads with Sec-Purpose, Purpose, X-Purpose (Safari's Top Sites) or
 * X-Moz; an empty user agent is a script.
 */
function isAutomated(request) {
  const purpose = ["sec-purpose", "purpose", "x-purpose", "x-moz"].map((name) => request.headers.get(name) || "").join(" ");
  if (/prefetch|prerender|preview/i.test(purpose)) return true;
  const agent = text(request.headers.get("user-agent"));
  if (!agent) return true;
  return AUTOMATED_AGENT.test(agent);
}

/** The campaign fields on /buy's query string that are worth keeping on the session. */
function attribution(requestUrl) {
  const found = {};
  let params;
  try {
    params = new URL(requestUrl).searchParams;
  } catch {
    return found;
  }
  for (const name of ATTRIBUTION) {
    const value = text(params.get(name)).replace(/[\u0000-\u001f]/g, "").slice(0, ATTRIBUTION_MAX);
    if (value) found[name] = value;
  }
  return found;
}

/** The Checkout Session, as the form fields Stripe's API takes. */
function sessionParameters(price, origin, campaign = {}, measurement = {}) {
  const form = new URLSearchParams();
  form.set("mode", "payment");
  form.set("line_items[0][price]", price);
  form.set("line_items[0][quantity]", "1");
  form.set("success_url", `${origin}/thanks`);
  form.set("cancel_url", `${origin}/#pricing`);
  // Reservation credits and launch offers are promotion codes made in the dashboard.
  form.set("allow_promotion_codes", "true");
  form.set("metadata[product]", PRODUCT);
  for (const [name, value] of Object.entries(campaign)) {
    form.set(`metadata[${name}]`, value);
    form.set(`payment_intent_data[metadata][${name}]`, value);
  }
  for (const [name, value] of Object.entries(measurement)) form.set(`metadata[${name}]`, value);
  form.set("payment_intent_data[description]", "Uncloud Home");
  form.set("payment_intent_data[metadata][product]", PRODUCT);
  form.set("custom_text[submit][message]", "We’ll email the download link for the Mac app, and your install code, to this address.");
  // Shown under the Pay button. Refunds are made by hand in the Stripe dashboard.
  form.set("custom_text[after_submit][message]", "30-day money-back guarantee.");
  return form;
}

async function createSession(config, origin, campaign, measurement, fetchImpl) {
  const response = await fetchImpl(STRIPE_SESSIONS, {
    method: "POST",
    headers: {
      Authorization: `Bearer ${config.key}`,
      "Content-Type": "application/x-www-form-urlencoded"
    },
    body: sessionParameters(config.price, origin, campaign, measurement).toString(),
    signal: AbortSignal.timeout(TIMEOUT_MS)
  });
  const body = await response.json().catch(() => ({}));
  if (!response.ok) {
    // Stripe's message names the problem (a deleted price, a key for the wrong mode) and no secret.
    throw new Error(`Stripe responded ${response.status}: ${text(body?.error?.message).slice(0, 300)}`);
  }
  let url;
  try {
    url = new URL(body.url);
  } catch {
    throw new Error("Stripe's session had no checkout address");
  }
  if (url.protocol !== "https:") throw new Error("Stripe's checkout address wasn't https");
  return url.href;
}

/** A plain page for when checkout can't start, so the buyer isn't left on a blank error. */
function unavailable(status) {
  const page = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="robots" content="noindex">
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
<p>Nothing was charged. Please try again in a few minutes, or email <a href="mailto:${SUPPORT}">${SUPPORT}</a> and we’ll sort it out.</p>
<p><a href="/">Back to Uncloud</a></p>
</main>
</body>
</html>
`;
  return new Response(page, {
    status,
    headers: {
      "Content-Type": "text/html; charset=utf-8",
      "Cache-Control": "no-store",
      "X-Robots-Tag": "noindex"
    }
  });
}

/**
 * What a link preview, a prefetch or a crawler gets instead of a session: the same address as a
 * button. Submitting it is a POST, which no preview or prefetch sends, so the next visit starts
 * checkout for real.
 */
function continuePage(requestUrl) {
  let action = "/buy";
  try {
    const url = new URL(requestUrl);
    if (url.search) action += url.search;
  } catch {
    // Keep the plain address.
  }
  const escaped = action.replace(/&/g, "&amp;").replace(/"/g, "&quot;").replace(/</g, "&lt;");
  const page = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="robots" content="noindex">
<title>Buy Uncloud Home | Uncloud</title>
<meta name="description" content="Uncloud Home: $99 once for your whole household. Turn a Mac you already own into a private cloud.">
<style>
  body { margin: 0; padding: 64px 20px; background: #f7fafd; color: #172033; font: 17px/1.6 -apple-system, BlinkMacSystemFont, "Segoe UI", Helvetica, Arial, sans-serif; }
  main { max-width: 520px; margin: 0 auto; }
  h1 { font-size: 1.6rem; line-height: 1.2; margin: 0 0 12px; }
  button { margin-top: 12px; padding: 12px 22px; border: 0; border-radius: 10px; background: #1a66d8; color: #fff; font: inherit; font-weight: 600; cursor: pointer; }
  a { color: #1a66d8; }
</style>
</head>
<body>
<main>
<h1>Uncloud Home, $99 once</h1>
<p>For your entire household. You’ll pay on Stripe’s secure checkout.</p>
<form method="post" action="${escaped}"><button type="submit">Continue to checkout</button></form>
<p><a href="/#pricing">Back to Uncloud</a></p>
</main>
</body>
</html>
`;
  return new Response(page, {
    status: 200,
    headers: {
      "Content-Type": "text/html; charset=utf-8",
      "Cache-Control": "no-store",
      "X-Robots-Tag": "noindex"
    }
  });
}

/**
 * The work of /buy, with its settings and Stripe passed in so tests can supply their own. A GET
 * from a person, or any POST (the continue page's button), starts checkout; a GET from a program
 * gets the continue page.
 */
async function handle(request, env, fetchImpl) {
  if (request.method !== "POST" && isAutomated(request)) {
    return continuePage(request.url);
  }

  const config = readConfig(env);
  if (config.missing.length > 0) {
    console.error(`Checkout not configured; missing ${config.missing.join(", ")}`);
    return unavailable(503);
  }

  const campaign = attribution(request.url);
  const measurement = env.GA4_PURCHASE_API_SECRET ? checkoutMeasurement(request.headers.get("cookie") || "") : {};
  let location;
  try {
    location = await createSession(config, siteOrigin(request.url), campaign, measurement, fetchImpl);
    // One line per real session, with nothing personal in it, so Vercel's logs can count them.
    console.log("Checkout session started", JSON.stringify({ method: request.method, ...campaign }));
  } catch (failure) {
    console.error("Checkout session failed:", failure.message);
    return unavailable(502);
  }

  return new Response(null, {
    status: 303,
    headers: { Location: location, "Cache-Control": "no-store", "X-Robots-Tag": "noindex" }
  });
}

// Vercel calls a Web handler as handler(request, event), so the second argument is the runtime's
// event, never settings: the handler reads process.env itself and passes it on.
const GET = (request) => handle(request, process.env, fetch);
// The continue page's button. Same work, without the check for programs: a person pressed it.
const POST = (request) => handle(request, process.env, fetch);
// A HEAD is a link checker or a preview asking what's there; it never needs a session.
const HEAD = () => new Response(null, { status: 200, headers: { "Content-Type": "text/html; charset=utf-8", "Cache-Control": "no-store", "X-Robots-Tag": "noindex" } });

module.exports = { GET, POST, HEAD, handle, PRODUCT, readConfig, siteOrigin, sessionParameters, isAutomated, attribution };
