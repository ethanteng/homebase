import { createHmac } from "node:crypto";
import { PRODUCT } from "../lib/plans.mjs";
import { StripeError } from "../lib/stripe.mjs";

const seconds = (date) => Math.floor(date.getTime() / 1000);

/**
 * A pretend Stripe, in the shape connectStripe gives the service: checkouts, the subscriptions they
 * make, and the portal. `pay` pays for a checkout, and `change` is anything else happening to a
 * subscription. `portalRefuses` is a portal that isn't set up to change plans.
 */
export function fakeStripe({ live = true, now, portalRefuses = false } = {}) {
  const sessions = new Map();
  const subscriptions = new Map();
  const calls = [];
  const portals = [];
  const refused = (path) => new StripeError("POST", path, 400, { code: "invalid", message: "No." });
  const found = (map, id) => {
    if (!map.has(id)) throw new StripeError("GET", id, 404, { code: "resource_missing", message: "No such thing." });
    return structuredClone(map.get(id));
  };
  return {
    live, prices: { month: "price_month", year: "price_year" }, webhookSecret: "whsec_test", codeSecret: "code-secret",
    sessions, subscriptions, calls, portals,
    async createSession(form, key) {
      calls.push("createSession");
      const id = `cs_live_${key.replaceAll("-", "")}`;
      const metadata = { product: form["metadata[product]"], purchase: form["metadata[purchase]"] };
      sessions.set(id, {
        id, object: "checkout.session", livemode: live, status: "open", payment_status: "unpaid", metadata, form,
        customer: form.customer ?? null, subscription: null, customer_details: null,
        url: `https://checkout.stripe.com/c/pay/${id}`, expires_at: seconds(now) + 86_400,
      });
      return structuredClone(sessions.get(id));
    },
    async session(id) { calls.push("session"); return found(sessions, id); },
    async expireSession(id) {
      calls.push("expireSession");
      if (sessions.get(id).status !== "open") throw refused("/expire");
      sessions.get(id).status = "expired";
      return structuredClone(sessions.get(id));
    },
    async subscription(id) { calls.push("subscription"); return found(subscriptions, id); },
    async portal(form) {
      if (portalRefuses && form["flow_data[type]"] === "subscription_update") throw refused("/billing_portal/sessions");
      portals.push(form);
      return { url: `https://billing.stripe.com/p/${portals.length}` };
    },
    pay(id, { email = "sam@example.com", settles = true } = {}) {
      const session = sessions.get(id);
      const billed = session.form["line_items[0][price]"] === "price_year" ? "year" : "month";
      const subscription = `sub_${id.slice(8, 20)}`;
      subscriptions.set(subscription, {
        id: subscription, object: "subscription", status: "active", cancel_at: null, cancel_at_period_end: false, ended_at: null,
        items: { data: [{ quantity: Number(session.form["line_items[0][quantity]"]), price: { recurring: { interval: billed } },
          current_period_end: seconds(now) + (billed === "year" ? 365 : 30) * 86_400 }] },
      });
      Object.assign(session, {
        status: "complete", payment_status: settles ? "paid" : "unpaid", subscription,
        customer: session.customer ?? `cus_${id.slice(8, 20)}`, customer_details: { email },
      });
      return { type: "checkout.session.completed", data: { object: structuredClone(session) } };
    },
    change(id, changes, { type = "customer.subscription.updated", tb } = {}) {
      const subscription = subscriptions.get(id);
      Object.assign(subscription, changes);
      if (tb) subscription.items.data[0].quantity = tb;
      return { type, data: { object: { id, metadata: { product: PRODUCT } } } };
    },
  };
}

/** An event as Stripe posts it. */
export function signed(event, { secret = "whsec_test", now }) {
  const payload = JSON.stringify(event);
  const signature = createHmac("sha256", secret).update(`${seconds(now)}.${payload}`).digest("hex");
  return { payload, header: `t=${seconds(now)},v1=${signature}` };
}
