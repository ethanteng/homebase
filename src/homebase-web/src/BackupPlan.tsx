import { useState } from "react";
import type { ReactNode } from "react";
import { Info, LoaderCircle, TriangleAlert } from "lucide-react";
import { formatSize } from "./api";
import { SettingRow, SettingsGroup, StatusLine } from "./Settings";
import type { BackupAccount, BackupCheckout, BackupPlan } from "./api";

/**
 * Paying for Uncloud Backup (docs/backup.md, Usage and billing): what a plan costs, choosing one,
 * waiting while it's paid for at Stripe, and how it stands from then on. Prices are per household and
 * match www.uncloud.life/backup-pricing.
 */

export type Billed = "month" | "year";

const SIZES = [1, 2, 3, 4, 5];
const LARGEST = SIZES[SIZES.length - 1];
const TB = 1e12;
/** How much of a size to fill at most when suggesting it: backups keep what's been changed and deleted, too. */
const ROOM = 0.9;
const CONTACT = "mailto:hello@uncloud.life?subject=Backup%20for%20more%20than%205%20TB";

export function priceOf(tb: number, billed: Billed) {
  return billed === "year" ? `$${49 + 60 * (tb - 1)} a year` : `$${5 + 6 * (tb - 1)} a month`;
}

const date = new Intl.DateTimeFormat("en-US", { dateStyle: "long" });
const dated = (at: string | null) => (at ? date.format(new Date(at)) : "");

/** Opens a tab while the click that asked for it is still in hand, to point at Stripe once the host says where. */
export function claimTab() {
  const tab = window.open("", "_blank");
  if (tab)
    try {
      tab.opener = null;
    } catch {
      // Some browsers refuse this; the tab is going to Stripe either way.
    }
  return tab;
}

/** The smallest size with room for what's here, or null if none has. */
const sizeFor = (used: number) => SIZES.find((tb) => used <= tb * TB * ROOM) ?? null;

/** Choosing a size and how often to pay. `used` is what everyone keeps here, once that's known. */
export function ChoosePlan({
  title,
  used,
  busy,
  failure,
  onContinue,
}: {
  title: string;
  used: number | null;
  busy: boolean;
  failure: ReactNode;
  onContinue: (tb: number, billed: Billed) => void;
}) {
  const [billed, setBilled] = useState<Billed>("year");
  // What fits, until somebody chooses for themselves.
  const [chosen, setChosen] = useState<number | null>(null);
  const fits = used === null ? 1 : sizeFor(used);
  const tb = chosen ?? fits ?? LARGEST;
  return (
    <SettingsGroup>
      <form
        className="settings-panel plan-panel"
        onSubmit={(event) => {
          event.preventDefault();
          onContinue(tb, billed);
        }}
      >
        <div className="plan-head">
          <div>
            <h3>{title}</h3>
            {used !== null && used > 0 && (
              <p className="field-help">
                You’re using {formatSize(used)}
                {fits ? `, so ${fits} TB is enough.` : ", which is more than these hold."}
              </p>
            )}
          </div>
          <div className="segmented" role="radiogroup" aria-label="How often to pay">
            {(["month", "year"] as const).map((each) => (
              <label key={each} className={each === billed ? "chosen" : ""}>
                <input
                  type="radio"
                  name="backup-billed"
                  checked={each === billed}
                  onChange={() => setBilled(each)}
                  disabled={busy}
                />
                {each === "month" ? "Monthly" : "Annual"}
              </label>
            ))}
          </div>
        </div>
        <fieldset className="allotment-choices plan-sizes" disabled={busy}>
          <legend className="sr-only">Storage</legend>
          {SIZES.map((size) => (
            <label key={size} className={`allotment-choice${size === tb ? " chosen" : ""}`}>
              <input type="radio" name="backup-size" checked={size === tb} onChange={() => setChosen(size)} />
              <strong>{size} TB</strong>
              <span className="plan-price">{priceOf(size, billed)}</span>
            </label>
          ))}
        </fieldset>
        {failure}
        <div className="plan-foot">
          <button type="submit" className="button primary" disabled={busy}>
            {busy && <LoaderCircle size={16} className="spin" />}
            Continue to payment
          </button>
          <span className="field-help">
            Need more than {LARGEST} TB? <a href={CONTACT}>Contact us</a>
          </span>
        </div>
      </form>
    </SettingsGroup>
  );
}

/** While somebody pays in another tab, or their bank takes its time. */
export function WaitingForPayment({
  checkout,
  processing,
  busy,
  onCancel,
}: {
  checkout: BackupCheckout;
  processing: boolean;
  busy: boolean;
  onCancel: () => void;
}) {
  return (
    <div className="status-line" role="status">
      <span className="status-icon" aria-hidden="true">
        <LoaderCircle size={17} className="spin" />
      </span>
      <div className="status-text">
        {processing ? "Your payment is on its way" : "Waiting for your payment"}
        <small>
          {processing
            ? "Backup turns on here when it arrives. A bank payment can take a few days."
            : "Backup turns on here as soon as you’ve paid."}
        </small>
      </div>
      {!processing && (
        <span className="setting-action">
          <a className="button secondary" href={checkout.url} target="_blank" rel="noopener noreferrer">
            Open payment again
          </a>
          <button type="button" className="button secondary" disabled={busy} onClick={onCancel}>
            Cancel
          </button>
        </span>
      )}
    </div>
  );
}

/** What a plan needs from whoever pays for it: in words, and which part of Stripe's page sees to it. */
export function troubleWith(plan: BackupPlan): {
  tone: "warn" | "info";
  title: string;
  detail: string;
  action: string;
  open?: "card" | "size";
} | null {
  if (plan.state === "past_due")
    return {
      tone: "warn",
      title: "Your payment didn’t go through",
      detail: `Update your card by ${dated(plan.payBy)} to keep backing up.`,
      action: "Update card",
      open: "card",
    };
  if (plan.state === "unpaid")
    return {
      tone: "warn",
      title: "Your payment didn’t go through",
      detail: "New backups are paused until you update your card. You can still restore everything.",
      action: "Update card",
      open: "card",
    };
  if (plan.full)
    return {
      tone: "warn",
      title: "Your backup is full",
      detail: "New backups are paused. You can still restore everything.",
      action: "Add storage",
      open: "size",
    };
  if (plan.state === "canceling")
    return {
      tone: "info",
      title: `Backup stops ${dated(plan.endsAt)}`,
      detail: `You can restore until ${dated(plan.keptUntil)}. Then it’s deleted.`,
      action: "Keep my plan",
    };
  return null;
}

/** What the plan needs, above everything else about the backup. */
export function PlanTrouble({
  plan,
  busy,
  onOpen,
}: {
  plan: BackupPlan;
  busy: boolean;
  onOpen: (part?: "card" | "size") => void;
}) {
  if (plan.state === "ended")
    return (
      <StatusLine tone="warn">
        Backup has stopped
        <small>You can restore until {dated(plan.keptUntil)}. Then it’s deleted.</small>
      </StatusLine>
    );
  const trouble = troubleWith(plan);
  if (!trouble) return null;
  // There's no larger size to move to by oneself.
  const largest = trouble.open === "size" && plan.tb >= LARGEST;
  return (
    <div className={`status-line ${trouble.tone}`}>
      <span className="status-icon" aria-hidden="true">
        {trouble.tone === "warn" ? <TriangleAlert size={17} /> : <Info size={17} />}
      </span>
      <div className="status-text">
        {trouble.title}
        <small>{trouble.detail}</small>
      </div>
      <span className="setting-action">
        {largest ? (
          <a className="button primary" href={CONTACT}>
            Contact us
          </a>
        ) : (
          <button
            type="button"
            className={`button ${trouble.tone === "warn" ? "primary" : "secondary"}`}
            disabled={busy}
            onClick={() => onOpen(trouble.open)}
          >
            {trouble.action}
          </button>
        )}
      </span>
    </div>
  );
}

/** The plan, how much of it is used, and the way to change or cancel it. */
export function PlanRow({ plan, busy, onOpen }: { plan: BackupPlan; busy: boolean; onOpen: () => void }) {
  const said = [
    plan.usedBytes === null ? null : `${formatSize(plan.usedBytes)} used.`,
    plan.state === "active" && plan.renewsAt ? `Renews ${dated(plan.renewsAt)}.` : null,
  ].filter(Boolean);
  return (
    <SettingRow
      label="Plan"
      value={
        <>
          <span className="setting-strong">
            {plan.tb} TB, {priceOf(plan.tb, plan.billed)}
          </span>
          {said.length > 0 && <small className="setting-sub">{said.join(" ")}</small>}
        </>
      }
      action={
        <button type="button" className="button secondary" disabled={busy} onClick={onOpen}>
          Manage plan
        </button>
      }
    />
  );
}

/** Whether the plan takes nothing new, so backing up waits. As BackupPlan.Stopped says on the host. */
export const stopped = (account: BackupAccount) =>
  account.plan != null && (account.plan.full === true || account.plan.state === "unpaid" || account.plan.state === "ended");
