import { createHmac, randomBytes, timingSafeEqual } from "node:crypto";
import { ServiceError } from "./http.mjs";

// Install codes for the Mac app, which asks for one before it sets up a new host, and the record of
// every one: the operator's, made here for somebody who should be able to set up Uncloud without
// buying it through the site, and each purchase's, which the landing project emails and reports here.
// www.uncloud.life checks a code (api/install-code.js in the landing project) and reports here when
// the app accepted one, so the operator page can say which have been redeemed. The operator can
// revoke a code there: the check is then told, and turns it down, until it's restored. Revoking
// doesn't touch a Mac already set up with the code, which is only asked for at setup.
//
// A code is a 40-bit id and a tag only INSTALL_CODE_SECRET can make for it, so this project needs the
// same INSTALL_CODE_SECRET as the landing project's Production. Only each code's id is kept
// (install_codes): the list makes each code again from its id and the secret, so the table alone opens
// nothing. A code works for every install, and there's no taking one back.
//
// The landing project reports here with a token made from the same secret (ledgerToken), so the two
// share nothing else.
//
// Tags are made here exactly as api/install-code.js makes them for live mode. Change one, change
// both: test/install-codes.test.mjs checks they agree.

const ALPHABET = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
const LENGTH = 16;
const ID_BYTES = 5;
const TAG_BYTES = 5;

function tagFor(id, secret) {
  return createHmac("sha256", secret).update("uncloud install code\0live\0").update(id).digest().subarray(0, TAG_BYTES);
}

/** Ten bytes as sixteen characters, five bits each, grouped in fours. */
function encode(bytes) {
  let bits = 0n;
  for (const byte of bytes) bits = (bits << 8n) | BigInt(byte);
  let characters = "";
  for (let i = LENGTH - 1; i >= 0; i--) characters += ALPHABET[Number((bits >> BigInt(i * 5)) & 31n)];
  return characters.match(/.{4}/g).join("-");
}

/** A code as somebody might type it, as its ten bytes; or null. */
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
export function codeFor(id, secret) {
  if (!secret) throw new Error("No INSTALL_CODE_SECRET to make an install code with.");
  return encode(Buffer.concat([id, tagFor(id, secret)]));
}

/** A new install code, not recorded anywhere. */
export function newInstallCode(secret) {
  return codeFor(randomBytes(ID_BYTES), secret);
}

/** The id of a code this secret made, as hex; or null when it isn't one. */
export function idOf(code, secret) {
  const bytes = decode(code);
  if (!bytes || !secret) return null;
  const id = bytes.subarray(0, ID_BYTES);
  return timingSafeEqual(bytes.subarray(ID_BYTES), tagFor(id, secret)) ? id.toString("hex") : null;
}

/** The token the landing project reports with: made from the secret, so nothing else is shared. */
export function ledgerToken(secret) {
  return createHmac("sha256", secret).update("uncloud install code ledger").digest("hex");
}

function needCode(code, secret) {
  const id = idOf(code, secret);
  if (!id) throw new ServiceError(400, "not_an_install_code", "That isn't an install code made with this secret.");
  return id;
}

/** Makes an install code and records it, with who it's for, for the operator's list. */
export async function createInstallCode(db, { secret, note = null, now = new Date() }) {
  if (note !== null && (typeof note !== "string" || note.length > 200)) {
    throw new ServiceError(400, "bad_request", "A note is up to 200 characters.");
  }
  const cleaned = typeof note === "string" && note.trim() ? note.trim() : null;
  // Forty random bits: two codes the same is a trillion to one, but a repeat would be listed twice
  // as one row, so it's simply drawn again.
  for (let attempt = 0; attempt < 3; attempt++) {
    const id = randomBytes(ID_BYTES);
    const code = codeFor(id, secret);
    const { rows: [made] } = await db.query(
      "insert into install_codes (code_id, source, note, created_at) values ($1, 'manual', $2, $3) on conflict (code_id) do nothing returning id",
      [id.toString("hex"), cleaned, now]);
    if (made) return { id: made.id, code, source: "manual", note: cleaned, createdAt: now.toISOString() };
  }
  throw new Error("Couldn't draw an install code that hasn't been made already.");
}

/**
 * Records the code a purchase was emailed, with its Checkout Session and the buyer's email. Stripe
 * delivers an event more than once, and a purchase always gets the same code, so recording it again
 * changes nothing; a code heard of first when it was used becomes the purchase's. Says whether the
 * code has been used.
 */
export async function recordPurchase(db, { secret, code, session, email = null, now = new Date() }) {
  const id = needCode(code, secret);
  if (typeof session !== "string" || !session.trim() || session.length > 255) {
    throw new ServiceError(400, "bad_request", "A purchase needs its Checkout Session id.");
  }
  const buyer = typeof email === "string" && email.trim() && email.length <= 254 ? email.trim() : null;
  const { rows: [row] } = await db.query(`
    insert into install_codes (code_id, source, stripe_session, email, created_at) values ($1, 'purchase', $2, $3, $4)
    on conflict (code_id) do update set
      source = 'purchase',
      stripe_session = excluded.stripe_session,
      email = coalesce(excluded.email, install_codes.email),
      created_at = least(install_codes.created_at, excluded.created_at)
    returning first_used_at`,
    [id, session.trim(), buyer, now]);
  return { used: row.first_used_at !== null };
}

/**
 * Records that the Mac app accepted a code, and says whether it has been revoked: a revoked code
 * isn't counted, and the landing project turns it down. Answers with the buyer's email as well, for a
 * purchase's code, so the landing project can mark it redeemed in MailerLite. A code not recorded when it was made (the
 * landing project couldn't reach this service just then, or it was emailed before codes were
 * recorded) is recorded now, as from somewhere unknown.
 */
export async function recordUse(db, { secret, code, now = new Date() }) {
  const id = needCode(code, secret);
  // The update is skipped for a revoked code, so nothing comes back for one.
  const { rows } = await db.query(`
    insert into install_codes (code_id, source, created_at, first_used_at, last_used_at, uses) values ($1, 'unknown', $2, $2, $2, 1)
    on conflict (code_id) do update set
      first_used_at = coalesce(install_codes.first_used_at, excluded.first_used_at),
      last_used_at = excluded.last_used_at,
      uses = install_codes.uses + 1
    where install_codes.revoked_at is null
    returning email`,
    [id, now]);
  return { revoked: rows.length === 0, email: rows[0]?.email ?? null };
}

/** Revokes a listed code, or restores it. Answers with the code as the list shows it. */
export async function setRevoked(db, { secret, id, revoked, now = new Date() }) {
  if (typeof id !== "string" || !/^[0-9a-f-]{36}$/i.test(id) || typeof revoked !== "boolean") {
    throw new ServiceError(400, "bad_request", "Say which code, by its id, and whether it's revoked.");
  }
  // Revoking again keeps the first time it was revoked.
  const { rows: [row] } = await db.query(
    "update install_codes set revoked_at = case when $2 then coalesce(revoked_at, $3) else null end where id = $1 returning *",
    [id, revoked, now]);
  if (!row) throw new ServiceError(404, "not_found", "There's no install code with that id.");
  return listed(row, secret);
}

const when = (value) => (value ? new Date(value).toISOString() : null);

/** A code as the operator's list shows it, made again from its id. */
function listed(row, secret) {
  return {
    id: row.id,
    code: codeFor(Buffer.from(row.code_id, "hex"), secret),
    source: row.source,
    note: row.note,
    email: row.email,
    session: row.stripe_session,
    createdAt: when(row.created_at),
    firstUsedAt: when(row.first_used_at),
    lastUsedAt: when(row.last_used_at),
    uses: row.uses,
    revokedAt: when(row.revoked_at),
  };
}

/** Every install code, newest first, with whether it has been redeemed, and revoked. */
export async function listInstallCodes(db, secret) {
  const { rows } = await db.query("select * from install_codes order by created_at desc");
  return rows.map((row) => listed(row, secret));
}
