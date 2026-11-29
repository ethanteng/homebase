"use strict";

// Install codes: what the Mac app asks for before it sets a Mac up as a new Uncloud host, so the
// download alone isn't enough to start one. Every paid checkout gets one in its email
// (api/stripe-webhook.js), and the operator can make one by hand on backup.uncloud.life/admin
// (services/backup/lib/install-codes.mjs).
//
// A code is checked here, at POST /api/install-code { "code": "K7QM-3XPD-9TWA-HF2R" }, and nothing
// is kept anywhere: a code is an id and a tag, and only INSTALL_CODE_SECRET can make the tag for
// an id. Sixteen characters from 32 is 80 bits: 40 of id, 40 of tag. Guessing a tag takes on the
// order of a trillion tries, each one a request here.
//
// A purchase's id comes from its Checkout Session, so Stripe delivering the same event twice emails
// the same code twice, and the code for a session can be worked out again. A Checkout Session in
// Stripe's test mode gets a code with a tag for test mode, which no check here accepts: a test
// purchase on a Preview never makes a code that sets up a real host, whatever secret it shares.
//
// A code works for as many installs as its buyer makes, as the download links always have; there
// is no record of codes to revoke one from. The check is a lock on the front door of the official
// app, not on its source.
//
// services/backup/lib/install-codes.mjs makes tags the same way. Change one, change both:
// services/backup/test/install-codes.test.mjs checks they agree.

const crypto = require("node:crypto");

// What people type, so nothing easily misread: no 0 or O, no 1 or I. The same as backup invites.
const ALPHABET = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
const LENGTH = 16;
const ID_BYTES = 5;
const TAG_BYTES = 5;
const MAX_BODY_BYTES = 1024;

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

const reply = (status, body) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store", "X-Robots-Tag": "noindex" }
  });

/** The work of POST, with its settings passed in so tests can supply their own. */
async function handle(request, env) {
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
  return reply(200, { valid: isValid(payload.code, secret) });
}

// Vercel calls a Web handler as handler(request, event), so the second argument is the runtime's
// event, never settings: the handler reads process.env itself and passes it on.
const POST = (request) => handle(request, process.env);

module.exports = { POST, handle, ALPHABET, codeFor, purchaseCode, isValid, decode, encode, tagFor };
