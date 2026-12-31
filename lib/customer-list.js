"use strict";

// Adds each buyer to the "Uncloud customers" group in MailerLite, which is what starts the
// onboarding emails there, with their install code and whether it has been redeemed. People who leave
// their email on the homepage go in "Uncloud signups", which starts the emails for them and is the
// record of who was promised what for signing up. The MailerLite account is shared with other
// products, so this only ever adds to those two groups.

const SUBSCRIBERS = "https://connect.mailerlite.com/api/subscribers";
// https://dashboard.mailerlite.com/groups/208307388297512071
const CUSTOMERS_GROUP = "208307388297512071";
// https://dashboard.mailerlite.com/groups/208354463147099170
const SIGNUPS_GROUP = "208354463147099170";
// The fields' keys there: text, and a number that is 1 once the Mac app has accepted the code.
const CODE = "unc_activation_code";
const REDEEMED = "unc_activation_code_redeemed";
const PROMO = "unc_signup_promo";
// What the homepage offers for signing up. Change it whenever the offer there changes, and leave
// what earlier signups have: it says what each person is owed.
const SIGNUP_PROMO = "6-months free 1TB backup";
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
 * Adds somebody to a group, trying twice. Returns null once they're in, or else why not and, if
 * MailerLite answered, its response. Adding somebody twice changes nothing.
 */
async function join(subscriber, group, key, fetchImpl) {
  let failure;
  for (let attempt = 0; attempt < 2; attempt += 1) {
    try {
      // For somebody who unsubscribed, perhaps from another product's emails, MailerLite ignores
      // "active": they join the group and stay unsubscribed. Without a status it refuses them.
      const response = await ask(fetchImpl, key, "POST", "", { ...subscriber, groups: [group], status: "active" });
      if (response.ok) return null;
      failure = { problem: `it responded ${response.status}`, response };
      if (response.status < 500 && response.status !== 429) break;
    } catch {
      failure = { problem: "the request failed" };
    }
  }
  return failure;
}

/**
 * Puts a buyer in the group with their install code, or logs why not. It never throws: failing the
 * webhook would have Stripe send the buyer their download email again. Adding somebody twice changes
 * nothing, so it's safe to try again, and resending the event from the Stripe dashboard adds anybody
 * this missed. The code always goes in as not redeemed, so one bought later never keeps an earlier
 * one's mark; the webhook then marks it if it has been used (markRedeemed).
 */
async function addCustomer({ session, email, name, code }, env, fetchImpl) {
  const key = env.MAILERLITE_API_KEY?.trim();
  if (!key) {
    console.error(`MAILERLITE_API_KEY isn't set; the buyer in session ${session} wasn't added to MailerLite.`);
    return;
  }

  const fields = { ...nameFields(name), [CODE]: code, [REDEEMED]: 0 };
  const failure = await join({ email, fields }, CUSTOMERS_GROUP, key, fetchImpl);
  if (failure) console.error(`The buyer in session ${session} wasn't added to MailerLite: ${failure.problem}`);
}

/**
 * Puts somebody who left their email on the site in the signups group, with the offer they signed up
 * for. Signing up again under a later offer replaces it. Returns "saved", "refused"
 * when MailerLite says the address is wrong, or "failed", which is logged without the address.
 */
async function addSignup(email, env, fetchImpl) {
  const key = env.MAILERLITE_API_KEY?.trim();
  if (!key) {
    console.error("MAILERLITE_API_KEY isn't set; a signup wasn't added to MailerLite.");
    return "failed";
  }
  const failure = await join({ email, fields: { [PROMO]: SIGNUP_PROMO } }, SIGNUPS_GROUP, key, fetchImpl);
  if (!failure) return "saved";
  if (failure.response?.status === 422) {
    const answer = await failure.response.json().catch(() => null);
    if (answer?.errors?.email) return "refused";
  }
  console.error(`A signup wasn't added to MailerLite: ${failure.problem}`);
  return "failed";
}

/**
 * Marks a buyer's code redeemed, or logs why not; it never throws, since the Mac app may be waiting
 * to hear about the code. Only somebody MailerLite already has with this very code is changed: buyers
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

module.exports = { addCustomer, addSignup, markRedeemed, nameFields, CUSTOMERS_GROUP, SIGNUPS_GROUP };
