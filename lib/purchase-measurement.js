"use strict";

const { createHash } = require("node:crypto");

const MEASUREMENT_ID = "G-233MB44VRQ";
const CLIENT_ID = /^\d{1,20}\.\d{1,20}$/;
const SESSION_ID = /^\d{1,12}$/;
const ZERO_DECIMAL = new Set(["bif", "clp", "djf", "gnf", "jpy", "kmf", "krw", "mga", "pyg", "rwf", "vnd", "vuv", "xaf", "xof", "xpf"]);
const THREE_DECIMAL = new Set(["bhd", "jod", "kwd", "omr", "tnd"]);

/** Bring the original Analytics session to Stripe with no id in a URL or a payment receipt. */
function checkoutMeasurement(cookie) {
  if (!/(?:^|;\s*)_ga=/.test(cookie)) return {};
  const match = /(?:^|;\s*)__Secure-uncloud-measurement=([0-9.]{3,41})\|([0-9]{1,12})(?:;|$)/.exec(cookie);
  if (!match || !CLIENT_ID.test(match[1]) || !SESSION_ID.test(match[2]) || Number(match[2]) === 0) return {};
  return { ga_client_id: match[1], ga_session_id: match[2] };
}

function purchaseEvent(session, created) {
  const { ga_client_id: clientId, ga_session_id: sessionId } = session.metadata;
  const { id, amount_total: total, currency } = session;
  const tax = session.total_details?.amount_tax ?? 0;
  if (session.payment_status !== "paid" || !/^cs_live_[A-Za-z0-9_]+$/.test(id || "")) return null;
  if (!CLIENT_ID.test(clientId || "") || !SESSION_ID.test(sessionId || "") || Number(sessionId) === 0) return null;
  if (!/^[a-z]{3}$/.test(currency || "") || !Number.isSafeInteger(total) || total <= 0) return null;
  if (!Number.isSafeInteger(tax) || tax < 0 || tax > total || !Number.isSafeInteger(created) || created <= 0) return null;

  // Stripe's invoice amounts are in minor units. UGX and ISK still arrive with two
  // decimal places in the Stripe API, despite not having fractional currency units.
  const units = ZERO_DECIMAL.has(currency) ? 1
    : THREE_DECIMAL.has(currency) ? 1000 : 100;
  const value = (total - tax) / units;
  const transactionId = createHash("sha256").update(id).digest("hex").slice(0, 32);
  return {
    client_id: clientId,
    timestamp_micros: created * 1_000_000,
    consent: { ad_personalization: "DENIED" },
    events: [{
      name: "purchase",
      params: {
        transaction_id: transactionId,
        session_id: Number(sessionId),
        currency: currency.toUpperCase(),
        value,
        tax: tax / units,
        items: [{ item_id: "uncloud-home", item_name: "Uncloud Home", price: value, quantity: 1 }]
      }
    }]
  };
}

/** Neither a Google outage nor missing Analytics should cause Stripe to resend a receipt. */
async function reportPurchase(event, env, fetchImpl, nowMs) {
  const secret = env.GA4_PURCHASE_API_SECRET?.trim();
  if (event.livemode !== true || !secret || nowMs - event.created * 1000 > 72 * 60 * 60 * 1000) return;
  const payload = purchaseEvent(event.data.object, event.created);
  if (!payload) return;

  const query = new URLSearchParams({ measurement_id: MEASUREMENT_ID, api_secret: secret });
  const body = JSON.stringify(payload);
  for (let attempt = 0; attempt < 2; attempt += 1) {
    try {
      const response = await fetchImpl(`https://www.google-analytics.com/mp/collect?${query}`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body,
        signal: AbortSignal.timeout(2000)
      });
      if (response.ok) return;
      if (response.status < 500 && response.status !== 429) break;
    } catch {
      // Fetch errors can contain the request URL, which contains the API secret.
    }
  }
  console.error("GA4 purchase delivery failed", payload.events[0].params.transaction_id);
}

module.exports = { checkoutMeasurement, reportPurchase };
