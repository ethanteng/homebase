import { ResellerError } from "../lib/reseller.mjs";

/**
 * A pretend IDrive e2, in the shape connectIdrive gives the service: the reseller API's calls and S3,
 * over accounts, keys and buckets kept in memory. It answers as the spike saw iDrive answer
 * (tools/idrive-spike/runs): list_user_regions names regions by name and calls the address
 * `user_dn`, and a lifecycle rule loses any part that clears unfinished uploads.
 *
 * `failOnce(call, { after })` makes the next `call` fail: before doing anything, or after doing it,
 * as when iDrive did the work and the answer was lost. `keyDelay` is how many requests a new key is
 * refused before it works. `storesLock` is what a bucket keeps of the lock it's given, and
 * `keepsVersions` whether disable_delete_version is honoured, as it was in December 2026 and wasn't in
 * October. `pageSize` is how much of a bucket a listing gives at once. `onCall` hears of each call as
 * it starts.
 *
 * A bucket's `objects` are every version and delete marker in it, each `{ key, version, at, marker,
 * lock }`, and `write` and `hide` put one there as of any time, as a host would have.
 */
export function fakeIdrive({
  keyDelay = 0, storesLock = (config) => config, keepsVersions = true, pageSize = 1000, onCall = () => {},
} = {}) {
  const regions = [
    { region_key: "OR2", region_name: "Oregon-2", active: true, region_code: "us-west-4" },
    { region_key: "VA", region_name: "Virginia", active: true, region_code: "us-east-1" },
  ];
  const users = new Map();
  const buckets = new Map();
  const calls = [];
  const faults = new Map();
  let made = 0;

  async function doing(name, work) {
    calls.push(name);
    onCall(name);
    const fault = faults.get(name);
    faults.delete(name);
    if (fault && !fault.after) throw Object.assign(new Error(`${name}: the connection dropped`), { code: "ECONNRESET" });
    const answer = await work();
    if (fault) throw Object.assign(new Error(`${name}: the connection dropped before the answer came`), { code: "ECONNRESET" });
    return structuredClone(answer);
  }

  const refused = (path, code, status = 403) => new ResellerError("POST", path, status, { error: { type: "error", code, message: code } });

  function user(path, email) {
    const found = users.get(email);
    if (!found) throw refused(path, "account_non_existant");
    return found;
  }

  function storageOf(path, email, storageDn) {
    const found = user(path, email);
    if (![...found.storage.values()].includes(storageDn)) throw refused(path, "invalid_storage_dn", 400);
    return found;
  }

  const reseller = {
    regions: () => doing("regions", () => ({ regions })),
    users: (email) => doing("users", () => ({
      users: [...users.values()].filter((u) => !email || u.email === email).map((u) => ({
        email: u.email, storage_quota: u.quota, enforce_quota: u.enforce_quota,
        storage_used: u.used ?? 0, read_only_mode: Boolean(u.enforce_quota && (u.used ?? 0) > u.quota * 1e9),
      })),
    })),
    createUser: (details) => doing("createUser", () => {
      if (users.has(details.email)) throw refused("/create_user", "email_already_in_use", 409);
      users.set(details.email, { ...details, storage: new Map(), keys: [] });
      return { user_created: true };
    }),
    editUser: ({ email, ...changes }) => doing("editUser", () => {
      Object.assign(user("/edit_user", email), changes);
      return { user_edited: true };
    }),
    disableUser: (email) => doing("disableUser", () => { user("/disable_user", email).disabled = true; return { disabled: true }; }),
    enableUser: (email) => doing("enableUser", () => { user("/enable_user", email).disabled = false; return { enabled: true }; }),
    enableUserRegion: (email, key) => doing("enableUserRegion", () => {
      const found = user("/enable_user_region", email);
      if (found.storage.has(key)) throw refused("/enable_user_region", "region_already_enabled", 409);
      const storageDn = `s3.${key.toLowerCase()}.example`;
      found.storage.set(key, storageDn);
      return { storage_added: true, storage_dn: storageDn, public_ip: "192.0.2.1" };
    }),
    listUserRegions: (email) => doing("listUserRegions", () => ({
      user_regions: [...user("/list_user_regions", email).storage].map(([key, storageDn]) => ({
        region: regions.find((region) => region.region_key === key).region_name,
        user_dn: storageDn,
        server_active: true,
        read_only: false,
      })),
    })),
    createAccessKey: ({ email, storage_dn: storageDn, name, ...options }) => doing("createAccessKey", () => {
      const found = storageOf("/create_access_key", email, storageDn);
      made += 1;
      const key = { key_id: `AKFAKE${made}`, secret: `secret-${made}-${Math.random()}`, name, options, refusals: keyDelay };
      found.keys.push(key);
      return { data: { access_key: key.key_id, secret_key: key.secret } };
    }),
    listAccessKeys: (email, storageDn) => doing("listAccessKeys", () => ({
      storage_dn: storageDn,
      access_keys: storageOf("/list_access_keys", email, storageDn).keys
        .map((key) => ({ key_id: key.key_id, name: key.name, creation_date: "2026-10-15T00:00:00.000Z", description: "" })),
    })),
    removeAccessKey: (email, storageDn, keyId) => doing("removeAccessKey", () => {
      const found = storageOf("/remove_access_key", email, storageDn);
      const index = found.keys.findIndex((key) => key.key_id === keyId);
      if (index < 0) throw refused("/remove_access_key", "access_key_not_found", 404);
      found.keys.splice(index, 1);
      return { removed: true };
    }),
  };

  function s3(storageDn, { accessKeyId, secretAccessKey }) {
    return {
      send: (command) => {
        const kind = command.constructor.name.replace(/Command$/, "");
        return doing(kind, () => answer(kind, command.input));
      },
    };

    function answer(kind, input) {
      const owner = [...users.values()].find((u) => u.keys.some((key) => key.key_id === accessKeyId));
      const key = owner?.keys.find((candidate) => candidate.key_id === accessKeyId);
      if (!key || key.secret !== secretAccessKey || ![...owner.storage.values()].includes(storageDn)) {
        throw s3Error("InvalidAccessKeyId", 403);
      }
      if (key.refusals > 0) {
        key.refusals -= 1;
        throw s3Error("InvalidAccessKeyId", 403);
      }
      const limited = Array.isArray(key.options.buckets);
      if (kind === "ListBuckets") {
        if (limited) throw s3Error("AccessDenied", 403);
        return { Buckets: [...buckets].filter(([, b]) => b.owner === owner.email).map(([Name]) => ({ Name })) };
      }
      const bucket = buckets.get(input.Bucket);
      if (kind === "CreateBucket") {
        if (limited) throw s3Error("AccessDenied", 403);
        if (bucket) throw s3Error(bucket.owner === owner.email ? "BucketAlreadyOwnedByYou" : "BucketAlreadyExists", 409);
        const locked = input.ObjectLockEnabledForBucket === true;
        buckets.set(input.Bucket, { owner: owner.email, objectLock: locked, versioning: locked ? "Enabled" : undefined, rules: [], objects: [] });
        return {};
      }
      if (!bucket) throw s3Error("NoSuchBucket", 404);
      if (bucket.owner !== owner.email || (limited && !key.options.buckets.includes(input.Bucket))) {
        throw s3Error("AccessDenied", 403);
      }
      switch (kind) {
        case "PutBucketVersioning":
          if (bucket.objectLock && input.VersioningConfiguration.Status !== "Enabled") throw s3Error("InvalidBucketState", 409);
          bucket.versioning = input.VersioningConfiguration.Status;
          return {};
        case "GetBucketVersioning":
          return { Status: bucket.versioning };
        case "PutObjectLockConfiguration":
          if (!bucket.objectLock) throw s3Error("InvalidBucketState", 409);
          bucket.lock = storesLock(structuredClone(input.ObjectLockConfiguration));
          return {};
        case "GetObjectLockConfiguration":
          if (!bucket.objectLock) throw s3Error("ObjectLockConfigurationNotFoundError", 404);
          return { ObjectLockConfiguration: bucket.lock ?? { ObjectLockEnabled: "Enabled" } };
        case "PutBucketLifecycleConfiguration":
          bucket.rules = input.LifecycleConfiguration.Rules.map(({ AbortIncompleteMultipartUpload, ...kept }) => structuredClone(kept));
          return {};
        case "GetBucketLifecycleConfiguration":
          if (!bucket.rules.length) throw s3Error("NoSuchLifecycleConfiguration", 404);
          return { Rules: bucket.rules };
        case "ListObjectsV2":
          return { Contents: [], KeyCount: 0 };
        case "PutObject": {
          const explicit = input.ObjectLockMode && { Mode: input.ObjectLockMode, RetainUntilDate: input.ObjectLockRetainUntilDate };
          return { VersionId: write(bucket, input.Key, explicit ? { lock: explicit } : {}).version };
        }
        case "ListObjectVersions":
          return listed(bucket, input);
        case "GetObjectRetention": {
          const found = bucket.objects.find((object) => object.key === input.Key && object.version === input.VersionId);
          if (!found) throw s3Error("NoSuchVersion", 404);
          if (!found.lock) throw s3Error("NoSuchObjectLockConfiguration", 404);
          return { Retention: found.lock };
        }
        case "DeleteObject":
          destroyOrHide(key, bucket, input);
          return {};
        case "DeleteObjects": {
          const Errors = [];
          for (const object of input.Delete.Objects) {
            try { destroyOrHide(key, bucket, object); } catch (error) { Errors.push({ ...object, Code: error.name }); }
          }
          return { Errors };
        }
        default:
          throw new Error(`The pretend iDrive doesn't do ${kind}.`);
      }
    }
  }

  function add(bucket, object) {
    made += 1;
    bucket.objects.push({ version: `v${made}`, marker: false, lock: null, ...object });
    return bucket.objects.at(-1);
  }

  /** A version written at a time, locked as the bucket's default says unless `lock` says otherwise. */
  function write(bucket, key, { at = new Date(), lock } = {}) {
    const { Mode, Days } = bucket.lock?.Rule?.DefaultRetention ?? {};
    const byDefault = Mode ? { Mode, RetainUntilDate: new Date(at.getTime() + Days * 86_400_000) } : null;
    return add(bucket, { key, at, lock: lock === undefined ? byDefault : lock });
  }

  const hide = (bucket, key, { at = new Date() } = {}) => add(bucket, { key, at, marker: true });

  function destroyOrHide(key, bucket, { Key, VersionId }) {
    if (!VersionId) return void hide(bucket, Key);
    const index = bucket.objects.findIndex((object) => object.key === Key && object.version === VersionId);
    if (index < 0) return;
    if (bucket.objects[index].lock?.RetainUntilDate > new Date()) throw s3Error("InvalidRequest", 400);
    if (key.options.disable_delete_version && keepsVersions) throw s3Error("AccessDenied", 403);
    bucket.objects.splice(index, 1);
  }

  /** By key, and newest first within one, versions and delete markers both counting towards a page. */
  function listed(bucket, { Prefix = "", KeyMarker, VersionIdMarker, MaxKeys = pageSize }) {
    const all = bucket.objects
      .map((object, order) => ({ ...object, order }))
      .filter((object) => object.key.startsWith(Prefix))
      .sort((a, b) => (a.key < b.key ? -1 : a.key > b.key ? 1 : b.at - a.at || b.order - a.order));
    const start = KeyMarker ? all.findIndex((object) => object.key === KeyMarker && object.version === VersionIdMarker) + 1 : 0;
    const size = Math.min(pageSize, MaxKeys);
    const page = all.slice(start, start + size);
    const entry = (object) => ({
      Key: object.key, VersionId: object.version, LastModified: object.at,
      IsLatest: all.find((other) => other.key === object.key).version === object.version,
    });
    const more = start + size < all.length;
    return {
      Versions: page.filter((object) => !object.marker).map(entry),
      DeleteMarkers: page.filter((object) => object.marker).map(entry),
      IsTruncated: more,
      ...(more ? { NextKeyMarker: page.at(-1).key, NextVersionIdMarker: page.at(-1).version } : {}),
    };
  }

  return {
    reseller,
    region: "OR2",
    s3,
    accountEmail: (householdId) => `household-${householdId}@uncloud.life`,
    patience: { timeout: 1_000, every: 1 },
    briefly: { lock: 20, margin: 5 },
    write,
    hide,
    keepVersions: (keeps) => { keepsVersions = keeps; },
    users,
    buckets,
    calls,
    failOnce: (call, { after = false } = {}) => faults.set(call, { after }),
    count: (call) => calls.filter((name) => name === call).length,
  };
}

function s3Error(name, status) {
  return Object.assign(new Error(name), { name, Code: name, $metadata: { httpStatusCode: status } });
}
