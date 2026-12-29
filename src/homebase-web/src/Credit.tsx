import type { ReactNode } from "react";

/** Where somebody who wonders what they're using finds out. */
const UNCLOUD = "https://www.uncloud.life/";

/**
 * The quiet credit at the foot of the pages somebody without an account sees: booking, a guest's chat and what's
 * shared by link. It opens beside the page, so nothing half filled in is lost, and never says whose page it was opened from.
 */
export default function Credit({ children }: { /** What Uncloud did here, before its name: "Booked with". */ children: ReactNode }) {
  return (
    <footer className="page-credit">
      <a href={UNCLOUD} target="_blank" rel="noopener noreferrer">
        <img src="/uncloud.png" width="18" height="18" alt="" />
        <span>
          {children} <strong>Uncloud</strong> · uncloud.life
        </span>
      </a>
    </footer>
  );
}
