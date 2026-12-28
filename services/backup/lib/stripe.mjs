// Stripe, as the service uses it: a checkout for a plan, what became of it, the subscription it
// made, and the portal where somebody changes their plan or card. Called directly, as the landing
// project does (api/checkout.js), and everything goes through what connectStripe returns, so the
// tests can stand a pretend Stripe in its place.

import { createHmac, timingSafeEqual } from "node:crypto";

const API = "https://api.stripe.com/v1";
const VERSION = "2026-12-16.endive";
const TIMEOUT = 8_000;
/** How old a signed delivery may be. Stripe's own libraries allow five minutes. */
const TOLERANCE_SECONDS = 300;

export class StripeError extends Error {
  constructor(operation, status) {
    super(`Stripe could not ${operation}${status ? ` (HTTP ${status})` : ""}.`);
    this.name = "StripeError";
    this.status = status;
  }
}

const text = (value) => (typeof value === "string" ? value.trim() : "");

/** What taking payments needs, and which of it is there. */
export function stripeSettings(env) {
  return {
    key: text(env.STRIPE_SECRET_KEY),
    webhookSecret: text(env.STRIPE_WEBHOOK_SECRET),
    monthly: text(env.STRIPE_BACKUP_PRICE_MONTHLY),
    yearly: text(env.STRIPE_BACKUP_PRICE_YEARLY),
    codeSecret: text(env.BACKUP_CODE_SECRET),
  };
}

/**
 * Which of the account's portals backup uses (`bpc_…`). Without one it's the account's default, so
 * payments don't wait for it.
 */
export const portalSetting = (env) => text(env.STRIPE_CUSTOMER_PORTAL_ID);

/** The service's way into Stripe, or null until everything taking a payment needs is there. */
export function connectStripe(env = process.env, { fetchImpl = fetch } = {}) {
  const settings = stripeSettings(env);
  const configuration = portalSetting(env);
  if (Object.values(settings).some((value) => !value)) return null;

  async function call(operation, method, path, form, headers = {}) {
    try {
      const response = await fetchImpl(API + path, {
        method,
        headers: {
          authorization: `Bearer ${settings.key}`,
          "stripe-version": VERSION,
          ...(form ? { "content-type": "application/x-www-form-urlencoded" } : {}),
          ...headers,
        },
        body: form ? new URLSearchParams(form).toString() : undefined,
        signal: AbortSignal.timeout(TIMEOUT),
      });
      if (!response.ok) {
        await response.body?.cancel().catch(() => {});
        throw new StripeError(operation, response.status);
      }
      return await response.json();
    } catch (error) {
      // Transport and decoding errors can also describe the request or response.
      if (error instanceof StripeError) throw error;
      throw new StripeError(operation);
    }
  }

  const id = encodeURIComponent;
  return {
    live: /^(sk|rk)_live_/.test(settings.key),
    prices: { month: settings.monthly, year: settings.yearly },
    webhookSecret: settings.webhookSecret,
    codeSecret: settings.codeSecret,
    // Asked again with the same key, Stripe answers with the session it already made.
    createSession: (form, key) => call("create a checkout", "POST", "/checkout/sessions", form, { "idempotency-key": key }),
    session: (session) => call("read a checkout", "GET", `/checkout/sessions/${id(session)}`),
    expireSession: (session) => call("expire a checkout", "POST", `/checkout/sessions/${id(session)}/expire`, {}),
    subscription: (subscription) => call("read a subscription", "GET", `/subscriptions/${id(subscription)}`),
    portal: (form) => call("open the billing portal", "POST", "/billing_portal/sessions", configuration ? { configuration, ...form } : form),
  };
}

/**
 * The event in `payload`, the bytes as received, if `header` (Stripe-Signature) shows Stripe signed
 * it with `secret` lately; otherwise null. api/stripe-webhook.js checks the same way: change one,
 * change both (test/plans.test.mjs checks they agree).
 */
export function verifiedEvent(payload, header, secret, now = new Date()) {
  if (typeof header !== "string" || !secret) return null;
  let timestamp = null;
  const signatures = [];
  for (const part of header.split(",")) {
    const at = part.indexOf("=");
    if (at < 0) continue;
    const key = part.slice(0, at).trim();
    const value = part.slice(at + 1).trim();
    if (key === "t" && /^\d{1,12}$/.test(value)) timestamp = Number(value);
    else if (key === "v1" && /^[0-9a-f]{64}$/.test(value)) signatures.push(Buffer.from(value, "hex"));
  }
  if (timestamp === null || !signatures.length) return null;
  if (Math.abs(now.getTime() / 1000 - timestamp) > TOLERANCE_SECONDS) return null;
  const expected = createHmac("sha256", secret).update(`${timestamp}.`).update(payload).digest();
  if (!signatures.some((signature) => timingSafeEqual(signature, expected))) return null;
  try {
    const event = JSON.parse(payload.toString("utf8"));
    return event && typeof event === "object" ? event : null;
  } catch {
    return null;
  }
}
