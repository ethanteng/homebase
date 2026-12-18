import { useEffect, useId, useRef, useState } from "react";
import type { FormEvent, ReactNode } from "react";
import { LoaderCircle, TriangleAlert } from "lucide-react";
import { api, SignedOutError } from "./api";
import { copyWords } from "./calendarApi";
import type { CalendarAccount, CalendarDeleting, CalendarKeeping } from "./calendarApi";
import CalendarSheet from "./CalendarSheet";

/**
 * What becomes of a connected account's events (docs/calendar.md, Keeping events): whether they're added to Uncloud, and
 * whether past ones are deleted where they are. It's asked once, after connecting, and changed on the Accounts page.
 */

const NEVER: CalendarDeleting = { unit: "never", amount: 0 };
const USUAL: CalendarDeleting = { unit: "days", amount: 30 };
/** The ones offered by name. Anything else is so many hours, days, weeks, months or years of somebody's own. */
const NAMED: [value: string, words: string, deleting: CalendarDeleting][] = [
  ["now", "As soon as they’re over", { unit: "hours", amount: 0 }],
  ["7", "After 7 days", { unit: "days", amount: 7 }],
  ["30", "After 30 days", USUAL],
  ["year", "After a year", { unit: "years", amount: 1 }],
];
const UNITS = ["hours", "days", "weeks", "months", "years"] as const;

const same = (one: CalendarDeleting, other: CalendarDeleting) =>
  one.unit === other.unit && one.amount === other.amount;
const nameOf = (deleting: CalendarDeleting) =>
  deleting.unit === "never" ? "never" : deleting.amount === 0 ? "now" : (NAMED.find(([, , each]) => same(each, deleting))?.[0] ?? "own");
/** "30 days", "1 year". */
const long = ({ unit, amount }: CalendarDeleting) => `${amount.toLocaleString()} ${amount === 1 ? unit.slice(0, -1) : unit}`;
const events = (count: number, kind = "") => `${count.toLocaleString()} ${kind}${count === 1 ? "event" : "events"}`;

const BACKUPS_FIRST = "Uncloud’s backups have to be on first. An admin can turn them on in Settings, under Backup.";

/** Changes to what becomes of an account's events, as the host takes them. */
interface Change {
  adding?: boolean;
  deleting?: CalendarDeleting;
  lose?: boolean;
}

const save = (account: CalendarAccount, change: Change) =>
  api<CalendarAccount>(`/calendar/accounts/${account.id}`, { method: "PATCH", body: JSON.stringify(change) });

/** How many past events a setting would delete now. */
const past = (account: string, deleting: CalendarDeleting, signal?: AbortSignal) =>
  api<{ events: number }>(`/calendar/accounts/${account}/past?unit=${deleting.unit}&amount=${deleting.amount}`, { signal }).then((answer) => answer.events);

/** Something that can't be undone, asked in the middle of the window. */
export function Ask({ title, lines, children, onClose }: { title: string; lines: string[]; children: ReactNode; onClose: () => void }) {
  const element = useRef<HTMLDialogElement>(null);
  const id = useId();
  useEffect(() => {
    const dialog = element.current;
    if (dialog && !dialog.open) dialog.showModal();
  }, []);
  return (
    <dialog ref={element} className="settings-dialog calendar-ask" aria-labelledby={id} aria-describedby={`${id}-why`} onClose={onClose}>
      <h2 id={id}>{title}</h2>
      <div id={`${id}-why`}>
        {lines.map((line) => (
          <p key={line}>{line}</p>
        ))}
      </div>
      {children}
    </dialog>
  );
}

/** Asked before past events are deleted: how many, and whether they're kept or lost. */
function AskDeleting({
  service,
  count,
  deleting,
  adding,
  onAnswer,
  onClose,
}: {
  service: string;
  count: number;
  deleting: CalendarDeleting;
  adding: boolean;
  onAnswer: (change: Change) => void;
  onClose: () => void;
}) {
  const one = count === 1;
  const stay = `Meetings you invited people to, and repeating events that haven’t ended, stay in ${service}. If you share these calendars, what’s deleted goes for everyone.`;
  const when = deleting.amount === 0 ? "as soon as they’re over" : `${long(deleting)} after they end`;
  const cancel = (
    <button type="button" className="button secondary" onClick={onClose}>
      Cancel
    </button>
  );
  if (adding)
    return (
      <Ask
        title={count > 0 ? `Delete ${events(count, "past ")} from ${service}?` : `Delete past events from ${service}?`}
        lines={[
          count > 0
            ? `${one ? "It’s deleted after Uncloud’s next backup, and stays" : "They’re deleted after Uncloud’s next backup, and stay"} in Uncloud. Others follow, ${when}.`
            : `They’re deleted ${when}, once a backup has them, and stay in Uncloud.`,
          stay,
        ]}
        onClose={onClose}
      >
        <div className="calendar-ask-actions">
          {cancel}
          <button type="button" className="button danger" onClick={() => onAnswer({ deleting })}>
            Delete from {service}
          </button>
        </div>
      </Ask>
    );
  return (
    <Ask
      title={count > 0 ? `Lose ${events(count)} for good?` : "Lose past events for good?"}
      lines={[
        `They’ll be deleted from ${service}${count > 0 ? "" : ` ${when}`}, and you haven’t added them to Uncloud. This can’t be undone.`,
        stay,
      ]}
      onClose={onClose}
    >
      <div className="calendar-ask-choices">
        <button type="button" className="button primary" onClick={() => onAnswer({ adding: true, deleting })}>
          Add to Uncloud, then delete
        </button>
        <button type="button" className="button danger" onClick={() => onAnswer({ adding: false, deleting, lose: true })}>
          Delete for good
        </button>
        {cancel}
      </div>
    </Ask>
  );
}

/** That what's deleted is lost, and the way to have it not be. */
function Lost({ children, onAdd }: { children: ReactNode; onAdd: () => void }) {
  return (
    <div className="calendar-lost" role="alert">
      <TriangleAlert size={18} aria-hidden="true" />
      <div>
        <p>{children}</p>
        <button type="button" className="link-button" onClick={onAdd}>
          Add them to Uncloud
        </button>
      </div>
    </div>
  );
}

/** How long after they end past events are deleted: one with a name, or so many of somebody's own. */
function After({
  label,
  value,
  never = false,
  disabled = false,
  onChange,
}: {
  label: string;
  value: CalendarDeleting;
  /** Whether it can be never, where there's no switch for that. */
  never?: boolean;
  disabled?: boolean;
  onChange: (deleting: CalendarDeleting) => void;
}) {
  const [own, setOwn] = useState(nameOf(value) === "own");
  const started = value.unit !== "never" && value.amount > 0 ? value : { unit: "months" as const, amount: 3 };
  const [amount, setAmount] = useState(String(started.amount));
  const [unit, setUnit] = useState<(typeof UNITS)[number]>(started.unit as (typeof UNITS)[number]);
  // Changed from elsewhere, or put back, it's as it is: as it's drawn, so a choice made the moment it's first there isn't undone after.
  const now = nameOf(value);
  const [told, setTold] = useState(now);
  if (told !== now) {
    setTold(now);
    setOwn(now === "own");
  }

  function set(submitted: FormEvent) {
    submitted.preventDefault();
    submitted.stopPropagation();
    onChange({ unit, amount: Number(amount) });
  }
  return (
    <div className="calendar-after">
      <select
        className="path-input"
        aria-label={label}
        value={own ? "own" : now}
        disabled={disabled}
        onChange={(event) => {
          const chosen = event.target.value;
          setOwn(chosen === "own");
          if (chosen !== "own") onChange(chosen === "never" ? NEVER : NAMED.find(([each]) => each === chosen)![2]);
        }}
      >
        {never && <option value="never">Never</option>}
        {NAMED.map(([each, words]) => (
          <option key={each} value={each}>
            {words}
          </option>
        ))}
        <option value="own">{now === "own" && own ? `After ${long(value)}` : "After…"}</option>
      </select>
      {own && (
        <form className="calendar-after-own" onSubmit={set}>
          <input className="path-input" type="number" min={1} max={1000} step={1} inputMode="numeric" required aria-label="How many" value={amount} onChange={(event) => setAmount(event.target.value)} />
          <select className="path-input" aria-label="Hours, days, weeks, months or years" value={unit} onChange={(event) => setUnit(event.target.value as typeof unit)}>
            {UNITS.map((each) => (
              <option key={each}>{each}</option>
            ))}
          </select>
          <button className="button secondary" disabled={same(value, { unit, amount: Number(amount) })}>
            Set
          </button>
        </form>
      )}
    </div>
  );
}

/** The step after connecting: what's to become of the events there, which starts as adding them and deleting none. */
export function KeepStep({
  account,
  title,
  heading,
  onDone,
  onSignedOut,
}: {
  /** As it is now, which while it's being copied isn't all there is. */
  account: CalendarAccount & { keeping: CalendarKeeping };
  /** Whose it is. */
  title: string;
  /** The service, as it was chosen. */
  heading: string;
  onDone: () => void;
  onSignedOut: () => void;
}) {
  const { id, keeping } = account;
  const copied = account.copy.state !== "starting" && account.copy.state !== "copying";
  const service = account.service || account.providerName;
  const [adding, setAdding] = useState(keeping.adding);
  const [deleting, setDeleting] = useState<CalendarDeleting | null>(keeping.deleting.unit === "never" ? null : keeping.deleting);
  const [count, setCount] = useState<number | null>(null);
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  // Once the panel is open, which gives its focus to the first thing in it: as it starts is as most people want it.
  const finish = useRef<HTMLButtonElement>(null);
  useEffect(() => finish.current?.focus(), []);

  const { unit, amount } = deleting ?? NEVER;
  useEffect(() => {
    setCount(null);
    if (unit === "never" || !copied) return;
    const controller = new AbortController();
    past(id, { unit, amount }, controller.signal)
      .then(setCount)
      .catch(() => {
        // It isn't said how many, and it's asked all the same.
      });
    return () => controller.abort();
  }, [id, unit, amount, copied]);

  async function keep(change: Change) {
    setAsking(false);
    setBusy(true);
    setError("");
    try {
      await save(account, change);
      onDone();
    } catch (failure) {
      if (failure instanceof SignedOutError) onSignedOut();
      else setError(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
      setBusy(false);
    }
  }

  function done() {
    if (deleting) setAsking(true);
    else if (adding === keeping.adding && keeping.deleting.unit === "never") onDone();
    else void keep({ adding, deleting: NEVER });
  }

  const deletes = `Delete past events from ${service}`;
  return (
    <CalendarSheet title={heading} label={<span className="muted">{title} is connected</span>} className="calendar-keep" busy={busy} onClose={onDone}>
      <div className="calendar-keep-choice">
        <div>
          <span>Add events to Uncloud</span>
          <span className="muted" role="status">{copied ? events(keeping.events) : copyWords(account.copy)}</span>
        </div>
        <button type="button" role="switch" className="switch" aria-checked={adding} aria-label="Add events to Uncloud" disabled={busy} onClick={() => setAdding(!adding)} />
      </div>
      {keeping.canDelete && (
        <div className="calendar-keep-choice">
          <div>
            <span>{deletes}</span>
            {!keeping.backups ? (
              <span className="muted">{BACKUPS_FIRST}</span>
            ) : (
              deleting && <span className="muted">{count === null ? (copied ? "Counting…" : "") : `${events(count)} so far`}</span>
            )}
          </div>
          <button
            type="button"
            role="switch"
            className="switch"
            aria-checked={deleting !== null}
            aria-label={deletes}
            disabled={busy || !keeping.backups}
            onClick={() => setDeleting(deleting ? null : USUAL)}
          />
          {deleting && <After label="When past events are deleted" value={deleting} disabled={busy} onChange={setDeleting} />}
          {deleting && !adding && (
            <Lost onAdd={() => setAdding(true)}>
              You’ll lose these events. They’re not being added to Uncloud, so deleting them from {service} deletes them for good.
            </Lost>
          )}
        </div>
      )}
      {error && (
        <p className="error-message" role="alert">
          {error}
        </p>
      )}
      <button ref={finish} type="button" className="button primary calendar-keep-done" disabled={busy} onClick={done}>
        {busy && <LoaderCircle className="spin" size={16} />}
        Done
      </button>
      {asking && deleting && (
        <AskDeleting
          service={service}
          count={count ?? 0}
          deleting={deleting}
          adding={adding}
          onAnswer={(change) => void keep({ adding, ...change })}
          onClose={() => setAsking(false)}
        />
      )}
    </CalendarSheet>
  );
}

/** The same two choices on the Accounts page, under an account's calendars, each kept as it's made. */
export function KeepRows({
  account,
  onChanged,
  onError,
}: {
  account: CalendarAccount & { keeping: CalendarKeeping };
  onChanged: (account: CalendarAccount) => void;
  onError: (failure: unknown) => void;
}) {
  const { adding, deleting, kept, canDelete, backups } = account.keeping;
  const service = account.service || account.providerName;
  const [asking, setAsking] = useState<{ deleting: CalendarDeleting; adding: boolean; count: number } | null>(null);
  const [busy, setBusy] = useState(false);
  // Goes up when what's shown isn't what was chosen, to have it as it is.
  const [again, setAgain] = useState(0);
  const on = deleting.unit !== "never";

  async function doing(work: () => Promise<void>) {
    setBusy(true);
    try {
      await work();
    } catch (failure) {
      setAgain((value) => value + 1);
      onError(failure);
    } finally {
      setBusy(false);
    }
  }
  const keep = (change: Change) =>
    doing(async () => {
      setAsking(null);
      onChanged(await save(account, change));
    });
  /** Asks, once it's known how many there are, for anything that has past events deleted otherwise than now. */
  const ask = (next: { deleting: CalendarDeleting; adding: boolean }) =>
    doing(async () => setAsking({ ...next, count: await past(account.id, next.deleting) }));

  const deletes = `Delete past events from ${service}`;
  const only = kept > 0 && <span className="muted">{events(kept)} only in Uncloud</span>;
  return (
    <>
      <div className="calendar-keep-row">
        <div>
          <span>Add events to Uncloud</span>
          {!canDelete && only}
        </div>
        <button
          type="button"
          role="switch"
          className="switch"
          aria-checked={adding}
          aria-label="Add events to Uncloud"
          disabled={busy}
          onClick={() => void (adding && on ? ask({ deleting, adding: false }) : keep({ adding: !adding }))}
        />
      </div>
      {canDelete && (
        <div className="calendar-keep-row">
          <div>
            <span>{deletes}</span>
            {only}
            {!backups && <span className="muted">{on && adding ? `Nothing more is deleted while Uncloud’s backups are off.` : !on && BACKUPS_FIRST}</span>}
          </div>
          <After
            key={again}
            label={deletes}
            value={deleting}
            never
            disabled={busy || (!backups && !on)}
            onChange={(next) => void (next.unit === "never" ? keep({ deleting: next }) : ask({ deleting: next, adding }))}
          />
          {on && !adding && <Lost onAdd={() => void keep({ adding: true })}>Past events deleted from {service} are lost. They’re not being added to Uncloud.</Lost>}
        </div>
      )}
      {asking && (
        <AskDeleting
          service={service}
          {...asking}
          onAnswer={(change) => void keep(change)}
          onClose={() => {
            setAsking(null);
            setAgain((value) => value + 1);
          }}
        />
      )}
    </>
  );
}

/** What disconnecting an account does, asked first. */
export function AskDisconnect({ account, title, onDisconnect, onClose }: { account: CalendarAccount; title: string; onDisconnect: () => void; onClose: () => void }) {
  const { adding = false, events: count = 0, kept = 0, deleting = NEVER } = account.keeping ?? {};
  const service = account.service || account.providerName;
  const stay = adding && count + kept > 0 ? `Its ${events(count + kept)} ${count + kept === 1 ? "stays" : "stay"} in Uncloud.` : kept > 0 ? `${events(kept)} already only in Uncloud ${kept === 1 ? "stays" : "stay"}. The rest go from Uncloud.` : "Its calendars go from Uncloud.";
  const there = account.kind === "feed" ? "" : ` Nothing ${deleting.unit === "never" ? "" : "more "}is deleted from ${service}.`;
  return (
    <Ask title={`Disconnect ${title}?`} lines={[stay + there]} onClose={onClose}>
      <div className="calendar-ask-actions">
        <button type="button" className="button secondary" onClick={onClose}>
          Cancel
        </button>
        <button type="button" className="button danger" onClick={onDisconnect}>
          Disconnect
        </button>
      </div>
    </Ask>
  );
}
