"use strict";

// Install codes: what the Mac app asks for before it sets a Mac up as a new Uncloud host, so the
// download alone isn't enough to start one. Every paid checkout gets one in its email
// (api/stripe-webhook.js), and the operator can make one by hand on backup.uncloud.life/admin
// (services/backup/lib/install-codes.mjs).
//
// A code is checked here, at POST /api/install-code { "code": "K7QM-3XPD-9TWA-HF2R" }, with nothing
// but the secret: a code is an id and a tag, and only INSTALL_CODE_SECRET can make the tag for an
// id. Sixteen characters from 32 is 80 bits: 40 of id, 40 of tag. Guessing a tag takes on the order
// of a trillion tries, each one a request here.
//
// The operator page lists every code and whether it has been redeemed, from the backup service's
// database (services/backup/lib/install-codes.mjs). This project has no database, so it reports
// there: the webhook each purchase's code, and this check each code the app accepts.
//
// When a buyer's code is accepted, the backup service answers with their email, and the code is marked
// redeemed in MailerLite (lib/customer-list.js). The email never goes in this check's own answer.
//
// The operator can revoke a code there, and the backup service says so when this check reports it:
// a revoked code is turned down. A report that doesn't get through is logged and the code is
// accepted all the same, so the backup service being down never stops a buyer setting up; the cost
// is that a revoked code works while it's down.
//
// A purchase's id comes from its Checkout Session, so Stripe delivering the same event twice emails
// the same code twice, and the code for a session can be worked out again. A Checkout Session in
// Stripe's test mode gets a code with a tag for test mode, which no check here accepts: a test
// purchase on a Preview never makes a code that sets up a real host, whatever secret it shares.
//
// A code works for as many installs as its buyer makes, as the download links always have, until
// it's revoked; revoking it doesn't touch a Mac already set up. The check is a lock on the front door
// of the official app, not on its source.
//
// services/backup/lib/install-codes.mjs makes tags the same way. Change one, change both:
// services/backup/test/install-codes.test.mjs checks they agree.

const crypto = require("node:crypto");
const { markRedeemed } = require("../lib/customer-list.js");

// What people type, so nothing easily misread: no 0 or O, no 1 or I. The same as backup invites.
const ALPHABET = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
const LENGTH = 16;
const ID_BYTES = 5;
const TAG_BYTES = 5;
const MAX_BODY_BYTES = 1024;
// Where codes are recorded: the backup service, which has the database.
const LEDGER = "https://backup.uncloud.life";
const REPORT_TIMEOUT_MS = 3000;

function text(value) {
  return typeof value === "string" ? value.trim() : "";
}

/** The tag only the secret can make for an id, in live or test mode. */
function tagFor(id, secret, live = true) {
  return crypto
    .createHmac("sha256", secret)
    .update(`uncloud install code\0${live ? "live" : "test"}\0`)
    .update(id)
    .digest()
    .subarray(0, TAG_BYTES);
}

/** Ten bytes as sixteen characters, five bits each, grouped in fours. */
function encode(bytes) {
  let bits = 0n;
  for (const byte of bytes) bits = (bits << 8n) | BigInt(byte);
  let characters = "";
  for (let i = LENGTH - 1; i >= 0; i--) characters += ALPHABET[Number((bits >> BigInt(i * 5)) & 31n)];
  return characters.match(/.{4}/g).join("-");
}

/** A code as somebody might type it, in any case, with or without its dashes, as its ten bytes; or null. */
function decode(code) {
  if (typeof code !== "string") return null;
  const bare = code.toUpperCase().replace(/[\s-]/g, "");
  if (bare.length !== LENGTH) return null;
  let bits = 0n;
  for (const character of bare) {
    const value = ALPHABET.indexOf(character);
    if (value < 0) return null;
    bits = (bits << 5n) | BigInt(value);
  }
  const bytes = Buffer.alloc(ID_BYTES + TAG_BYTES);
  for (let i = bytes.length - 1; i >= 0; i--) {
    bytes[i] = Number(bits & 255n);
    bits >>= 8n;
  }
  return bytes;
}

/** The code for an id. */
function codeFor(id, secret, live = true) {
  return encode(Buffer.concat([id, tagFor(id, secret, live)]));
}

/** The code a Checkout Session's buyer gets: the same each time it's asked for. */
function purchaseCode(sessionId, secret, live) {
  const id = crypto
    .createHmac("sha256", secret)
    .update("uncloud install code id\0")
    .update(String(sessionId))
    .digest()
    .subarray(0, ID_BYTES);
  return codeFor(id, secret, live);
}

/** Whether a code is one this secret made, for live mode. */
function isValid(code, secret) {
  if (!secret) return false;
  const bytes = decode(code);
  if (!bytes) return false;
  const id = bytes.subarray(0, ID_BYTES);
  return crypto.timingSafeEqual(bytes.subarray(ID_BYTES), tagFor(id, secret, true));
}

/** The token this project reports to the backup service with, made from the secret both share. */
function ledgerToken(secret) {
  return crypto.createHmac("sha256", secret).update("uncloud install code ledger").digest("hex");
}

/** An https address, or null. */
function https(value) {
  try {
    const url = new URL(text(value));
    return url.protocol === "https:" && !url.username && !url.password ? url.origin : null;
  } catch {
    return null;
  }
}

/**
 * Tells the backup service about a code, for the operator's list, and answers with what it said back,
 * or null when it couldn't be told. That's logged, but never stops what reported it: a missed
 * purchase shows up when its code is first used.
 */
async function report(path, payload, env, fetchImpl) {
  const secret = text(env.INSTALL_CODE_SECRET);
  if (!secret) return null;
  const base = https(env.INSTALL_CODE_LEDGER_URL) || LEDGER;
  try {
    const response = await fetchImpl(new URL(path, base).href, {
      method: "POST",
      // A redirect is not the backup service recording it, and would take the code and the buyer's
      // email with it. Failing here changes nothing else: a missed purchase shows up when it's used.
      redirect: "error",
      headers: { Authorization: `Bearer ${ledgerToken(secret)}`, "Content-Type": "application/json" },
      body: JSON.stringify(payload),
      signal: AbortSignal.timeout(REPORT_TIMEOUT_MS)
    });
    if (!response.ok) throw new Error(`the backup service answered ${response.status}`);
    const said = typeof response.json === "function" ? await response.json().catch(() => null) : null;
    return said && typeof said === "object" ? said : {};
  } catch (failure) {
    console.error(`Couldn't record an install code (${path}):`, failure.message);
    return null;
  }
}

const reply = (status, body) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store", "X-Robots-Tag": "noindex" }
  });

/** The work of POST, with its settings and the backup service passed in so tests can supply their own. */
async function handle(request, env, fetchImpl) {
  const secret = text(env.INSTALL_CODE_SECRET);
  if (!secret) {
    // 503, which the app says is a problem this end, rather than that the code is wrong.
    console.error("Install codes not configured; missing INSTALL_CODE_SECRET");
    return reply(503, { error: "Not configured." });
  }

  let payload;
  try {
    const body = await request.text();
    if (Buffer.byteLength(body, "utf8") > MAX_BODY_BYTES) throw new Error("too large");
    payload = JSON.parse(body);
  } catch {
    return reply(400, { error: "The request needs a JSON object with a code." });
  }
  if (!payload || typeof payload !== "object" || typeof payload.code !== "string") {
    return reply(400, { error: "The request needs a JSON object with a code." });
  }

  // A code that isn't even the right shape is wrong in the same way as one with the wrong tag.
  if (!isValid(payload.code, secret)) return reply(200, { valid: false });
  // Waited for, briefly: a function's work stops when it has answered, and the answer says whether
  // the operator has revoked the code. Unheard from, it hasn't.
  const said = await report("/api/ledger/install-codes/used", { code: payload.code }, env, fetchImpl);
  if (said?.revoked === true) return reply(200, { valid: false });
  // As it was emailed, however it was typed. The app waits 15 seconds; this and the report take 9 at most.
  if (text(said?.email)) await markRedeemed({ email: said.email, code: encode(decode(payload.code)) }, env, fetchImpl);
  return reply(200, { valid: true });
}

// Vercel calls a Web handler as handler(request, event), so the second argument is the runtime's
// event, never settings: the handler reads process.env itself and passes it on.
const POST = (request) => handle(request, process.env, fetch);

module.exports = { POST, handle, ALPHABET, codeFor, purchaseCode, isValid, decode, encode, tagFor, ledgerToken, report, LEDGER };
