// Telling a host's own tidying from somebody hiding its backups (lib/restic.mjs): that years of
// ordinary nights, wherever the host is and however unevenly it backs up, never look like hiding,
// and that the ways of wiping a backup do.

import { test } from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { KEEP, missingSnapshots } from "../lib/restic.mjs";

const HOUR = 3_600_000;
const DAY = 24 * HOUR;

/** The same numbers every run, so a failure can be looked into. */
function random(seed) {
  return () => {
    seed = (seed + 0x6d2b79f5) | 0;
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4_294_967_296;
  };
}

/** What `restic forget` keeps, by when each backup began, in the host's own time zone. */
function kept(shown, zone) {
  const newest = [...shown].sort((a, b) => b.began - a.began);
  const local = (snapshot) => snapshot.began + zone * HOUR;
  const keep = new Set();
  for (const [count, period] of [
    [7, (at) => Math.floor(at / DAY)],
    [4, (at) => Math.floor((at / DAY + 3) / 7)],
    [12, (at) => new Date(at).toISOString().slice(0, 7)],
  ]) {
    const seen = new Set();
    for (const snapshot of newest) {
      if (seen.size === count) break;
      if (!seen.has(period(local(snapshot)))) keep.add(snapshot);
      seen.add(period(local(snapshot)));
    }
  }
  return keep;
}

/** A host's nights, one after another: `each` is given what's in its bucket every morning. */
function live({ seed, nights, zone, away = 0, extra = 0, untidy = 0 }, each) {
  const chance = random(seed);
  const start = Date.parse("2025-01-01T00:00:00Z") - zone * HOUR;
  let snapshots = [];
  let offUntil = 0;
  let untidyUntil = 0;
  for (let night = 0; night < nights; night += 1) {
    if (night >= offUntil && chance() < away) offUntil = night + 1 + Math.floor(chance() * 40);
    if (night >= untidyUntil && chance() < untidy) untidyUntil = night + 1 + Math.floor(chance() * 30);
    // At two in the morning (BackupHost.cs), or whenever it's back if it was off, and by hand besides.
    const hour = night > 0 && night === offUntil ? chance() * 24 : 2;
    const times = night < offUntil ? [] : [hour, ...(chance() < extra ? [chance() * 24, chance() * 24] : [])].sort((a, b) => a - b);
    for (const time of times) {
      const began = start + night * DAY + time * HOUR;
      // One backup runs at a time: asking during one gets that one.
      if (snapshots.length && began < snapshots.at(-1).at) continue;
      snapshots.push({ began, at: new Date(began + (0.1 + chance() ** 4 * 8) * HOUR), hiddenAt: null });
      if (night < untidyUntil) continue;
      const keep = kept(snapshots.filter((snapshot) => !snapshot.hiddenAt), zone);
      for (const snapshot of snapshots) if (!snapshot.hiddenAt && !keep.has(snapshot)) snapshot.hiddenAt = new Date(began + 9 * HOUR);
    }
    // The expiry rule clears what has been hidden for 30 days, and not a day sooner.
    const morning = start + (night + 1) * DAY;
    snapshots = snapshots.filter((snapshot) => !snapshot.hiddenAt || morning - snapshot.hiddenAt < 32 * DAY);
    each(snapshots, night);
  }
  return snapshots;
}

for (const [habit, how] of Object.entries({
  "a backup every night": {},
  "some by hand as well": { extra: 0.3 },
  "weeks switched off": { away: 0.03 },
  "weeks of tidying that fails, then all of it at once": { untidy: 0.05 },
  "all of that": { extra: 0.2, away: 0.03, untidy: 0.05 },
})) {
  test(`a host's own tidying never looks like hiding, wherever it is: ${habit}`, () => {
    for (let zone = -11; zone <= 13; zone += 2) {
      live({ seed: 1000 + zone, nights: 430, zone, ...how }, (snapshots, night) => {
        const missing = missingSnapshots(snapshots);
        assert.equal(missing.length, 0, `zone ${zone}, night ${night}: ${missing.map((one) => one.at.toISOString())}`);
      });
    }
  });
}

const settled = (nights = 400) => live({ seed: 7, nights, zone: -8 }, () => {});
const hide = (snapshots, which) => {
  const now = new Date(Math.max(...snapshots.map((snapshot) => snapshot.at)) + HOUR);
  const shown = snapshots.filter((snapshot) => !snapshot.hiddenAt).sort((a, b) => b.at - a.at);
  const taken = which(shown);
  for (const snapshot of taken) snapshot.hiddenAt = now;
  return taken.length;
};

test("hiding everything is noticed", () => {
  const snapshots = settled();
  const hidden = hide(snapshots, (shown) => shown);
  assert.ok(hidden > 15);
  assert.ok(missingSnapshots(snapshots).length >= hidden);
});

test("so is leaving only the newest, or only the last week, of a month's backups or of a year's", () => {
  for (const nights of [25, 60, 400]) {
    for (const leave of [1, 7]) {
      const snapshots = settled(nights);
      hide(snapshots, (shown) => shown.slice(leave));
      assert.ok(missingSnapshots(snapshots).length > 0, `${nights} nights, leaving ${leave}`);
    }
  }
});

test("so is hiding the newest, or the only one there is, or a few a night from the oldest", () => {
  const recent = settled();
  hide(recent, (shown) => shown.slice(0, 1));
  assert.equal(missingSnapshots(recent).length, 1);

  assert.equal(missingSnapshots([{ at: new Date("2026-12-19T03:00:00Z"), hiddenAt: new Date("2026-12-19T09:00:00Z") }]).length, 1);

  const slowly = settled();
  let nights = 0;
  while (!missingSnapshots(slowly).length) {
    hide(slowly, (shown) => shown.slice(-1));
    nights += 1;
  }
  assert.ok(nights <= 2, `${nights} nights`);
});

test("a backup that has only just begun, or that nothing has been hidden from, is left alone", () => {
  assert.deepEqual(missingSnapshots([]), []);
  assert.deepEqual(missingSnapshots([{ at: new Date(), hiddenAt: null }]), []);
});

test("what the service thinks a host keeps is what the host keeps", async () => {
  const policy = await readFile(new URL("../../../src/Homebase.Core/Backup/BackupService.cs", import.meta.url), "utf8");
  const said = (name) => Number(new RegExp(`int ${name} \\{ get; init; \\} = (\\d+);`).exec(policy)?.[1]);
  assert.deepEqual(KEEP, { daily: said("KeepDaily"), weekly: said("KeepWeekly"), monthly: said("KeepMonthly") });
});
