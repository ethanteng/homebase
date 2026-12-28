import { createHash, randomBytes } from "node:crypto";
import { bearer, ServiceError } from "./http.mjs";

// A host's credential is 256 random bits, so a plain SHA-256 of it is as good as anything slower:
// there's no guessing it from the hash. Only the hash is kept.
export function hashCredential(credential) {
  return createHash("sha256").update(credential).digest("hex");
}

/**
 * The host a request comes from, by the credential it carries, or null. A revoked host is no host,
 * and nor is a provisional one whose time to confirm has run out. Noting when it was last seen is
 * the same statement as finding it.
 */
export async function authenticateHost(db, request, now = new Date()) {
  const credential = bearer(request);
  if (!credential) return null;
  const { rows: [host] } = await db.query(
    `update hosts set last_seen_at = $2
     where credential_hash = $1 and revoked_at is null and (provisional_until is null or provisional_until > $2)
     returning id, household_id, name, provisional_until`,
    [hashCredential(credential), now]);
  return host
    ? { id: host.id, household: host.household_id, name: host.name, provisional: host.provisional_until !== null }
    : null;
}

/** A new household, with the quota its plan gives it, or none of its own if it joined with an invite. */
export async function newHousehold(tx, now, quota = null) {
  const { rows: [household] } = await tx.query(
    "insert into households (created_at, quota_gb) values ($1, $2) returning id", [now, quota]);
  return household.id;
}

/**
 * A host makes its own credential and keeps it before it asks to join, so an answer that's lost
 * loses nothing: asking again with the same one gets the same place. Hosts from before that send
 * none, and are given one.
 */
export function checkJoining({ name, credential }) {
  if (typeof name === "string" && name.trim().length > 100) {
    throw new ServiceError(400, "bad_request", "A host's name is up to 100 characters.");
  }
  if (credential !== undefined && credential !== null
    && (typeof credential !== "string" || !/^[A-Za-z0-9_-]{43,128}$/.test(credential))) {
    throw new ServiceError(400, "bad_request", "A host's credential is 256 random bits, in base64url.");
  }
}

const registration = (household, host, credential) => ({ household: { id: household }, host, credential });

/** The place in a household this credential already has, or null. */
export async function registeredAs(tx, credential) {
  if (!credential) return null;
  const { rows: [host] } = await tx.query(
    "select id, name, household_id from hosts where credential_hash = $1 and revoked_at is null and provisional_until is null",
    [hashCredential(credential)]);
  return host ? registration(host.household_id, { id: host.id, name: host.name }, credential) : null;
}

/** A host for a household. A credential made here is in what this returns and nowhere else. */
export async function joinAs(tx, { household, name, credential, now }) {
  const hostName = typeof name === "string" && name.trim() ? name.trim() : "Uncloud host";
  const its = credential ?? randomBytes(32).toString("base64url");
  const { rows: [host] } = await tx.query(
    "insert into hosts (household_id, name, credential_hash, created_at) values ($1, $2, $3, $4) returning id",
    [household, hostName, hashCredential(its), now]);
  return registration(household, { id: host.id, name: hostName }, its);
}
