"use strict";

// The email signup on the homepage, in the postcard and the corner card. The page is static and a
// MailerLite key in browser JavaScript is a published key, so the forms post here and
// lib/customer-list.js adds the address to the "Uncloud signups" group.

const { addSignup } = require("../lib/customer-list.js");

const MAX_BODY_BYTES = 2048;
const MAX_EMAIL_LENGTH = 254; // RFC 5321
// Only what can't be an address; MailerLite has the last word.
const EMAIL_PATTERN = /^[^\s@,;:<>"\\]{1,64}@[^\s@,;:<>"'\\]{1,185}\.[A-Za-z][A-Za-z0-9-]{1,62}$/;
const SITES = ["https://www.uncloud.life", "https://uncloud.life"];
const RETRY = "That didn’t go through. Please try again.";
const CHECK = "Please check your email address.";

/** The posted fields, or null when the body isn't a small JSON object. */
function read(request) {
  try {
    let { body } = request;
    if (typeof body === "string") {
      if (Buffer.byteLength(body, "utf8") > MAX_BODY_BYTES) return null;
      body = JSON.parse(body);
    }
    return body && typeof body === "object" && !Array.isArray(body) ? body : null;
  } catch {
    // Vercel parses the body when it's first read, and throws if it isn't JSON.
    return null;
  }
}

const text = (value) => (typeof value === "string" ? value.trim() : "");

async function handler(request, response, env = process.env, fetchImpl = fetch) {
  response.setHeader("Cache-Control", "no-store");

  if (request.method !== "POST") {
    response.setHeader("Allow", "POST");
    return response.status(405).json({ error: "Send this as a POST." });
  }
  // Browsers say which site a form is on, so another site can't sign its visitors up. A Preview's
  // own address is allowed, but only production has the key.
  const origin = request.headers?.origin;
  if (origin && !SITES.includes(origin) && origin !== `https://${request.headers.host}`) {
    return response.status(403).json({ error: RETRY });
  }

  const payload = read(request);
  if (!payload) return response.status(400).json({ error: RETRY });

  // Nobody sees this field, so only a bot fills it in. It's told all went well.
  if (text(payload.website)) return response.status(200).json({ ok: true });

  const email = text(payload.email);
  if (email.length > MAX_EMAIL_LENGTH || !EMAIL_PATTERN.test(email)) return response.status(400).json({ error: CHECK });

  const result = await addSignup(email, env, fetchImpl);
  if (result === "refused") return response.status(400).json({ error: CHECK });
  if (result !== "saved") return response.status(502).json({ error: RETRY });
  // The same answer whether or not the address was already there, which would say who has signed up.
  return response.status(200).json({ ok: true });
}

module.exports = handler;
