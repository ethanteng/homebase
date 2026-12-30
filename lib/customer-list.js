"use strict";

// Adds each buyer to the "Uncloud customers" group in MailerLite, which is what starts the
// onboarding emails there. The MailerLite account is shared with other products, so this only ever
// adds to that one group.

const SUBSCRIBERS = "https://connect.mailerlite.com/api/subscribers";
// https://dashboard.mailerlite.com/groups/208307388297512071
const CUSTOMERS_GROUP = "208307388297512071";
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

/**
 * Puts a buyer in the group, or logs why not. It never throws: failing the webhook would have Stripe
 * send the buyer their download email again. Adding somebody twice changes nothing, so it's safe to
 * try again, and resending the event from the Stripe dashboard adds anybody this missed.
 */
async function addCustomer({ session, email, name }, env, fetchImpl) {
  const key = env.MAILERLITE_API_KEY?.trim();
  if (!key) {
    console.error(`MAILERLITE_API_KEY isn't set; the buyer in session ${session} wasn't added to MailerLite.`);
    return;
  }

  // For somebody who unsubscribed, perhaps from another product's emails, MailerLite ignores
  // "active": they join the group and stay unsubscribed. Without a status it refuses them.
  const body = JSON.stringify({ email, fields: nameFields(name), groups: [CUSTOMERS_GROUP], status: "active" });
  let problem;
  for (let attempt = 0; attempt < 2; attempt += 1) {
    try {
      const response = await fetchImpl(SUBSCRIBERS, {
        method: "POST",
        headers: { Authorization: `Bearer ${key}`, "Content-Type": "application/json", Accept: "application/json" },
        body,
        signal: AbortSignal.timeout(TIMEOUT_MS)
      });
      if (response.ok) return;
      problem = `it responded ${response.status}`;
      if (response.status < 500 && response.status !== 429) break;
    } catch (failure) {
      problem = failure.message;
    }
  }
  console.error(`The buyer in session ${session} wasn't added to MailerLite: ${problem}`);
}

module.exports = { addCustomer, nameFields, CUSTOMERS_GROUP };
