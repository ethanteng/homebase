import { createHmac, randomBytes } from "node:crypto";

// Install codes the operator makes by hand, for somebody who should be able to set up Uncloud
// without buying it through the site: a reviewer, a friend, a buyer whose email went astray. The Mac
// app asks for one before it sets up a new host, and www.uncloud.life checks it (api/install-code.js
// in the landing project, which also makes the code each purchase is emailed).
//
// Nothing is kept: a code is a random id and a tag only INSTALL_CODE_SECRET can make for it, so
// this project needs the same INSTALL_CODE_SECRET as the landing project's Production. A code works
// for every install, and there's no taking one back.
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

/** A new install code, which this answer is the only copy of. */
export function newInstallCode(secret) {
  if (!secret) throw new Error("No INSTALL_CODE_SECRET to make an install code with.");
  const id = randomBytes(ID_BYTES);
  return encode(Buffer.concat([id, tagFor(id, secret)]));
}
