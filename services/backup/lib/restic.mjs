// A household's backup as it looks from outside. The service can't open it, but restic keeps its
// `config` and one object for each snapshot under names of their own, so it can be seen whether
// they've been hidden behind delete markers, which is what wiping a backup comes to
// (docs/backup.md, "What the service watches").

import { versionsUnder } from "./s3.mjs";

/**
 * How many backups the host keeps when it tidies: the last one of each of so many days, weeks and
 * months. This is BackupPolicy in src/Homebase.Core/Backup/BackupService.cs, and a test holds the two
 * together. A host keeping fewer would look like one whose snapshots are being hidden, so lower
 * these before a version of the host that does.
 */
export const KEEP = { daily: 7, weekly: 4, monthly: 12 };

const HOUR = 3_600_000;
const DAY = 24 * HOUR;

/** Each kind of period the host keeps the last snapshot of: how many, how long one is, and which a time is in. */
const PERIODS = [
  { keep: KEEP.daily, days: 1, of: (at) => Math.floor(at / DAY) },
  // Weeks start on a Monday, as restic's do, and the first day there is was a Thursday.
  { keep: KEEP.weekly, days: 7, of: (at) => Math.floor((at / DAY + 3) / 7) },
  { keep: KEEP.monthly, days: 31, of: (at) => new Date(at).toISOString().slice(0, 7) },
];

/** Every hour a time zone can be from UTC. */
const ZONES = Array.from({ length: 27 }, (_, index) => (index - 12) * HOUR);

/**
 * Which hidden snapshots the host's own tidying can't account for. Each is `{ at, hiddenAt }`, when
 * it was written and, if it's hidden, when that was.
 *
 * Tidying hides snapshots every night, and how many says little: one or two as a rule, and weeks of
 * them at once when it has been failing. What can be relied on is what it leaves. It only hides a
 * snapshot that's neither the last of its day, its week or its month, unless there are already as
 * many later days, weeks or months as it keeps. So for each of the three, a later snapshot still
 * shows from the same one, or enough later ones have one showing. Where neither is so, somebody
 * else hid it. That leaves no number to choose, or for somebody to stay under.
 *
 * It's read a little loosely, since two things can't be known from here. The host counts days in its
 * own time zone, so a snapshot is only missing if it would be in every one. And what's seen is when a
 * snapshot was finished, not when it was begun, which is what the host goes by, so "the same day" is
 * given a day more, and one fewer later period will do: two can look like one when a backup runs past
 * midnight. The price is that hiding one night's backup, with the next still there, isn't noticed.
 *
 * test/restic.test.mjs holds this against years of simulated nights.
 */
export function missingSnapshots(snapshots) {
  const shown = snapshots.filter((snapshot) => !snapshot.hiddenAt);
  return snapshots.filter((snapshot) => {
    if (!snapshot.hiddenAt) return false;
    const later = shown.filter((other) => other.at > snapshot.at);
    return PERIODS.some(({ keep, days, of }) =>
      !later.some((other) => other.at - snapshot.at <= (days + 1) * DAY)
      && ZONES.every((zone) => new Set(later.map((other) => of(other.at.getTime() + zone))).size < keep - 1));
  });
}

/**
 * What has become of a household's backup: `config` is null, or what's wrong with it and when it was
 * hidden, and `missing` the snapshots that should be there and aren't, of how many still are.
 */
export async function lookAtBackup(s3, bucket) {
  const config = byObject(await versionsUnder(s3, bucket, "config")).get("config");
  const snapshots = [...byObject(await versionsUnder(s3, bucket, "snapshots/")).values()]
    .filter((object) => object.versions.length)
    .map(({ versions, marker }) => ({ at: versions[0].LastModified, hiddenAt: marker }));
  return {
    config: configProblem(config, snapshots),
    missing: missingSnapshots(snapshots),
    shown: snapshots.filter((snapshot) => !snapshot.hiddenAt).length,
  };
}

/** restic writes its config once, when the backup is made, and never again. */
function configProblem(config, snapshots) {
  // Nothing has been backed up yet, or the first backup is only starting.
  if (!config?.versions.length) return snapshots.length ? { what: "is gone", hiddenAt: null } : null;
  const { versions, marker } = config;
  if (!marker && versions.length === 1) return null;
  // The first is the one that opens the backup, and it stopped being the latest when the next was written.
  return { what: marker ? "is hidden" : "has been replaced", hiddenAt: versions.at(-2)?.LastModified ?? marker };
}

/** Each object's versions, newest first, and when it was hidden if a delete marker is on top. */
function byObject({ versions, markers }) {
  const objects = new Map();
  const object = (key) => {
    if (!objects.has(key)) objects.set(key, { versions: [], marker: null });
    return objects.get(key);
  };
  for (const version of versions) object(version.Key).versions.push(version);
  for (const marker of markers) if (marker.IsLatest) object(marker.Key).marker = marker.LastModified;
  for (const { versions: all } of objects.values()) all.sort((a, b) => b.LastModified - a.LastModified);
  return objects;
}
