import { createHmac, randomBytes } from "node:crypto";
import { ServiceError } from "./http.mjs";

// Install codes the operator makes by hand, for somebody who should be able to set up Uncloud
// without buying it through the site: a reviewer, a friend, a buyer whose email went astray. The Mac
// app asks for one before it sets up a new host, and www.uncloud.life checks it (api/install-code.js
// in the landing project, which also makes the code each purchase is emailed).
//
// A code is a random id and a tag only INSTALL_CODE_SECRET can make for it, so this project needs
// the same INSTALL_CODE_SECRET as the landing project's Production. Each code made here is listed
// on the operator page, with who it's for. Only its id is kept (install_codes): the list makes each
// code again from its id and the secret, so the table alone opens nothing. A code works for every
// install, and there's no taking one back.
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

/** The code for an id. */
export function codeFor(id, secret) {
  if (!secret) throw new Error("No INSTALL_CODE_SECRET to make an install code with.");
  return encode(Buffer.concat([id, tagFor(id, secret)]));
}

/** A new install code, not recorded anywhere. */
export function newInstallCode(secret) {
  return codeFor(randomBytes(ID_BYTES), secret);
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
      "insert into install_codes (code_id, note, created_at) values ($1, $2, $3) on conflict (code_id) do nothing returning id",
      [id.toString("hex"), cleaned, now]);
    if (made) return { id: made.id, code, note: cleaned, createdAt: now.toISOString() };
  }
  throw new Error("Couldn't draw an install code that hasn't been made already.");
}

/** Every install code the operator has made, newest first, each made again from its id. */
export async function listInstallCodes(db, secret) {
  const { rows } = await db.query("select id, code_id, note, created_at from install_codes order by created_at desc");
  return rows.map((row) => ({
    id: row.id,
    code: codeFor(Buffer.from(row.code_id, "hex"), secret),
    note: row.note,
    createdAt: new Date(row.created_at).toISOString(),
  }));
}
