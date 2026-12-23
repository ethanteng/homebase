import { HardDrive, TriangleAlert } from "lucide-react";
import { formatSize } from "./api";
import type { StorageReport } from "./api";

export type SpaceLevel = "ok" | "low" | "critical" | "unknown";

const GB = 1024 ** 3;

/**
 * How worried to be about the space left. Everybody here shares one drive, so it running out is
 * everybody's problem, and worth saying before it happens rather than when an import is refused.
 */
export function spaceLevel(storage: Pick<StorageReport, "freeBytes" | "totalBytes"> | null): SpaceLevel {
  if (!storage || storage.freeBytes == null) return "unknown";
  const free = storage.freeBytes;
  const share = storage.totalBytes ? free / storage.totalBytes : 1;
  if (free < GB || share < 0.03) return "critical";
  if (free < 5 * GB || share < 0.1) return "low";
  return "ok";
}

/** The drive as a bar: what's yours, what everything else takes, and what's left. */
function Bar({ storage, className = "", label = "Space used" }: { storage: Pick<StorageReport, "freeBytes" | "totalBytes" | "usedBytes">; className?: string; label?: string }) {
  const total = storage.totalBytes ?? 0;
  if (total <= 0 || storage.freeBytes == null) return null;
  const mine = Math.min(storage.usedBytes, total);
  const others = Math.max(0, total - storage.freeBytes - mine);
  const percent = (bytes: number) => `${Math.max(0, Math.min(100, (bytes / total) * 100))}%`;
  const used = Math.round(((total - storage.freeBytes) / total) * 100);
  return (
    <div
      className={`storage-bar ${className}`}
      role="meter"
      aria-label={label}
      aria-valuemin={0}
      aria-valuemax={100}
      aria-valuenow={used}
      aria-valuetext={`${used}% used, ${formatSize(storage.freeBytes)} free`}
    >
      {/* At least a sliver, so "yours" is visible even when it's a rounding error of the drive. */}
      <span className="storage-mine" style={{ width: mine > 0 ? `max(3px, ${percent(mine)})` : 0 }} />
      <span className="storage-others" style={{ width: percent(others) }} />
    </div>
  );
}

interface CardProps {
  storage: StorageReport | null;
  isAdmin: boolean;
}

/** Each of two drives by name, how much is left on it and how much of it is theirs, and what's wrong with it if anything is. */
function Drives({ storage, isAdmin }: { storage: StorageReport; isAdmin: boolean }) {
  const added = storage.drive!;
  const drives = [
    { name: storage.name ?? "Main drive", connected: true, capped: storage.capped, freeBytes: storage.freeBytes, totalBytes: storage.totalBytes, usedBytes: storage.usedBytes },
    { ...added, capped: false, usedBytes: added.usedBytes ?? 0 },
  ];
  return (
    <div className="storage-card">
      {drives.map((drive, index) => {
        const level = drive.connected ? spaceLevel(drive) : "low";
        return (
          <div className={`storage-drive level-${level}`} key={index}>
            <span className="storage-drive-name">
              <strong>{drive.name}</strong>
              {drive.freeBytes != null && <span>{formatSize(drive.freeBytes)} free</span>}
            </span>
            <Bar storage={drive} label={`Space used on ${drive.name}`} />
            {drive.freeBytes != null && (
              <span className="storage-legend">
                <span>
                  <i className="swatch mine" /> You use {formatSize(drive.usedBytes)}
                </span>
              </span>
            )}
            {level !== "ok" && (
              <p className="storage-warning">
                <TriangleAlert size={14} />
                {!drive.connected
                  ? "Not connected"
                  : level === "unknown"
                    ? "Can’t tell how much space is left."
                    : `${level === "critical" ? "Almost full. " : "Running low. "}${
                        !isAdmin
                          ? "Let an admin know."
                          : drive.capped
                            ? "Raise the storage limit in Settings, or delete some files."
                            : "Free up space on it."
                      }`}
              </p>
            )}
          </div>
        );
      })}
    </div>
  );
}

/** The sidebar's account of the drive: how much is left, in the largest type there. */
export function StorageCard({ storage, isAdmin }: CardProps) {
  if (storage?.drive) return <Drives storage={storage} isAdmin={isAdmin} />;
  const level = spaceLevel(storage);
  return (
    <div className={`storage-card level-${level}`}>
      {storage?.freeBytes != null ? (
        <>
          <strong className="storage-free">{formatSize(storage.freeBytes)} free</strong>
          <Bar storage={storage} />
          <span className="storage-legend">
            <span>
              <i className="swatch mine" /> You use {formatSize(storage.usedBytes)}
            </span>
            {storage.totalBytes != null && <span>{formatSize(storage.totalBytes)} total</span>}
          </span>
          {level !== "ok" && (
            <p className="storage-warning">
              <TriangleAlert size={14} />
              {level === "critical" ? "Almost full. " : "Running low. "}
              {!isAdmin
                ? "Let an admin know."
                : storage.capped
                  ? "Raise the storage limit in Settings, or delete some files."
                  : "Free up space on the Uncloud computer."}
            </p>
          )}
        </>
      ) : (
        <p className="storage-warning">
          <TriangleAlert size={14} />
          {storage ? "Can’t tell how much space is left." : "Checking space…"}
        </p>
      )}
    </div>
  );
}

/** The same, small enough for the top of every page, including on a phone. */
export function StoragePill({ storage }: { storage: StorageReport | null }) {
  if (storage?.freeBytes == null) return null;
  const level = spaceLevel(storage);
  return (
    <span
      className={`storage-pill level-${level}`}
      title={`${formatSize(storage.freeBytes)} free${storage.totalBytes != null ? ` of ${formatSize(storage.totalBytes)}` : ""} · you use ${formatSize(storage.usedBytes)}`}
    >
      {level === "ok" ? <HardDrive size={14} /> : <TriangleAlert size={14} />}
      <strong>{formatSize(storage.freeBytes)}</strong> free
      <Bar storage={storage} className="mini" />
    </span>
  );
}
