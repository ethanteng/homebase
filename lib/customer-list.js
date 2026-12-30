"use strict";

// Adds each buyer to the "Uncloud customers" group in MailerLite, which is what starts the
// onboarding emails there, with their install code and whether it has been redeemed. The MailerLite
// account is shared with other products, so this only ever adds to that one group.

const SUBSCRIBERS = "https://connect.mailerlite.com/api/subscribers";
// https://dashboard.mailerlite.com/groups/208307388297512071
const CUSTOMERS_GROUP = "208307388297512071";
// The fields' keys there: text, and a number that is 1 once the Mac app has accepted the code.
const CODE = "unc_activation_code";
const REDEEMED = "unc_activation_code_redeemed";
const TIMEOUT_MS = 3000;

/**
 * The name Stripe has, usually the one on the card, as MailerLite's fields: the emails greet people
 * with `name`, so that's the first name alone. Empty when Stripe has none, which leaves any name
 * MailerLite already has. Cards are often in capitals, and "Hi DANA," reads as shouting.
 */
function nameFields(fullName) {
  let words = typeof fullName === "string" ? fullName.trim().split(/\s+/).filter(Boolean) : [];
  const whole = words.join("");
  if (whole === whole.toUpperCase() || whole === whole.toLowerCase()) {
    words = words.map((word) => word.toLowerCase().replace(/(^|[-'’.])(\p{L})/gu, (_, before, letter) => before + letter.toUpperCase()));
  }
  const [name, ...rest] = words;
  return { ...(name && { name }), ...(rest.length > 0 && { last_name: rest.join(" ") }) };
}

/** One request to MailerLite, given up on after TIMEOUT_MS. */
const ask = (fetchImpl, key, method, path, body) =>
  fetchImpl(`${SUBSCRIBERS}${path}`, {
    method,
    // Keep buyer details and install codes on the configured MailerLite origin.
    redirect: "error",
    headers: { Authorization: `Bearer ${key}`, "Content-Type": "application/json", Accept: "application/json" },
    ...(body && { body: JSON.stringify(body) }),
    signal: AbortSignal.timeout(TIMEOUT_MS)
  });

/**
 * Puts a buyer in the group with their install code, or logs why not. It never throws: failing the
 * webhook would have Stripe send the buyer their download email again. Adding somebody twice changes
 * nothing, so it's safe to try again, and resending the event from the Stripe dashboard adds anybody
 * this missed. `used` is whether the code has been redeemed already, as it may have been by then, or
 * undefined when that isn't known, which leaves what MailerLite has.
 */
async function addCustomer({ session, email, name, code, used }, env, fetchImpl) {
  const key = env.MAILERLITE_API_KEY?.trim();
  if (!key) {
    console.error(`MAILERLITE_API_KEY isn't set; the buyer in session ${session} wasn't added to MailerLite.`);
    return;
  }

  const fields = { ...nameFields(name), [CODE]: code, ...(typeof used === "boolean" && { [REDEEMED]: used ? 1 : 0 }) };
  let problem;
  for (let attempt = 0; attempt < 2; attempt += 1) {
    try {
      // For somebody who unsubscribed, perhaps from another product's emails, MailerLite ignores
      // "active": they join the group and stay unsubscribed. Without a status it refuses them.
      const response = await ask(fetchImpl, key, "POST", "", { email, fields, groups: [CUSTOMERS_GROUP], status: "active" });
      if (response.ok) return;
      problem = `it responded ${response.status}`;
      if (response.status < 500 && response.status !== 429) break;
    } catch {
      problem = "the request failed";
    }
  }
  console.error(`The buyer in session ${session} wasn't added to MailerLite: ${problem}`);
}

/**
 * Marks a buyer's code redeemed, or logs why not; it never throws, since the Mac app is waiting to
 * hear about the code. Only somebody MailerLite already has with this very code is changed: buyers
 * from before codes were kept there aren't added, and an older purchase's code says nothing about a
 * newer one's.
 */
async function markRedeemed({ email, code }, env, fetchImpl) {
  const key = env.MAILERLITE_API_KEY?.trim();
  if (!key) return;
  const message = "A redeemed install code wasn't marked in MailerLite:";
  try {
    const found = await ask(fetchImpl, key, "GET", `/${encodeURIComponent(email)}`);
    if (found.status === 404) return;
    if (!found.ok) {
      console.error(message, `lookup returned HTTP ${found.status}`);
      return;
    }
    const { data } = await found.json();
    if (data.fields[CODE] !== code || Number(data.fields[REDEEMED]) === 1) return;
    const changed = await ask(fetchImpl, key, "PUT", `/${encodeURIComponent(data.id)}`, { fields: { [REDEEMED]: 1 } });
    if (!changed.ok) console.error(message, `update returned HTTP ${changed.status}`);
  } catch {
    // JSON parse errors can quote subscriber data from the response.
    console.error(message, "the request or response failed");
  }
}

module.exports = { addCustomer, markRedeemed, nameFields, CUSTOMERS_GROUP };
