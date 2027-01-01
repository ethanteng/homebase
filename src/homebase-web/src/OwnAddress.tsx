import { useEffect, useRef, useState } from "react";
import type { FormEvent } from "react";
import { Check, Copy, LoaderCircle } from "lucide-react";
import { api } from "./api";
import type { OwnAddressState } from "./api";
import { StatusLine } from "./Settings";

/**
 * An address of the household's own, beside the one the tunnel has (docs/own-address.md), read every few seconds while
 * it's on screen: the record somebody adds elsewhere, and the address turning on, arrive by themselves.
 */
export function useOwnAddress(reachable: boolean) {
  const [own, setOwn] = useState<OwnAddressState | null>(null);
  const [busy, setBusy] = useState(false);
  const changing = useRef(false);
  const revision = useRef(0);

  useEffect(() => {
    if (!reachable) return;
    const controller = new AbortController();
    let requested = 0;
    let applied = 0;
    const read = async () => {
      if (changing.current) return;
      const before = revision.current;
      const request = ++requested;
      try {
        const state = await api<OwnAddressState>("/own-address", { signal: controller.signal });
        if (!controller.signal.aborted && before === revision.current && request > applied) {
          applied = request;
          setOwn(state);
        }
      } catch {
        // An older host, or one that couldn't answer. What was last read stays.
      }
    };
    void read();
    const timer = window.setInterval(() => void read(), 4000);
    return () => {
      controller.abort();
      window.clearInterval(timer);
    };
  }, [reachable]);

  async function update(work: () => Promise<OwnAddressState>) {
    if (changing.current) return false;
    changing.current = true;
    revision.current++;
    setBusy(true);
    try {
      setOwn(await work());
      return true;
    } finally {
      changing.current = false;
      setBusy(false);
    }
  }

  return { own: reachable && own?.offered ? own : null, busy, update };
}

/** Setting one up, and what's in its way, until it's on. Then the address is its own row, and there's nothing here. */
export function OwnAddressSetup({
  own,
  busy,
  update,
  onRemove,
}: {
  own: OwnAddressState;
  busy: boolean;
  update: (work: () => Promise<OwnAddressState>) => Promise<boolean>;
  onRemove: () => void;
}) {
  const [typed, setTyped] = useState("");
  const [error, setError] = useState("");
  const [checked, setChecked] = useState(false);
  const [showing, setShowing] = useState(false);

  async function act(work: () => Promise<OwnAddressState>) {
    setError("");
    try {
      await update(work);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Couldn’t do that just now.");
    }
  }

  function choose(event: FormEvent) {
    event.preventDefault();
    setChecked(false);
    void act(() => api("/own-address", { method: "PUT", body: JSON.stringify({ name: typed }) }));
  }

  const check = () =>
    act(async () => {
      await api("/own-address/check", { method: "POST" });
      // It looks the record up where the domain is kept, which takes a moment.
      await new Promise((resolve) => window.setTimeout(resolve, 2500));
      const now = await api<OwnAddressState>("/own-address");
      setChecked(true);
      return now;
    });

  const problem = error && (
    <p className="error-message" role="alert">
      {error}
    </p>
  );

  if (!own.name)
    return (
      <div className="setting-row">
        <form className="setting-detail own-address" onSubmit={choose}>
          <label htmlFor="own-address">Your own address</label>
          <input
            id="own-address"
            className="path-input"
            type="text"
            inputMode="url"
            autoCapitalize="none"
            autoCorrect="off"
            spellCheck={false}
            autoComplete="off"
            placeholder="cloud.smithfamily.com"
            disabled={busy}
            value={typed}
            onChange={(event) => setTyped(event.target.value)}
          />
          {problem}
          <button className="button primary" disabled={busy || !typed.trim()}>
            {busy && <LoaderCircle size={16} className="spin" />}
            Continue
          </button>
        </form>
      </div>
    );

  const { name, status, opened } = own;
  const remove = (
    <button type="button" className="button secondary" disabled={busy} onClick={onRemove}>
      Remove
    </button>
  );

  if (status === "starting" || status === "unreachable" || (status === "checking" && opened)) {
    const stuck = status === "unreachable";
    return stuck && opened ? (
      <StatusLine tone="warn" action={remove}>
        <strong>{name} isn’t opening right now</strong>
        <small>Uncloud is trying again. Your old address still works.</small>
      </StatusLine>
    ) : (
      <div className="status-line info" role="status">
        <span className="status-icon" aria-hidden="true">
          <LoaderCircle size={17} className="spin" />
        </span>
        <div className="status-text">
          <strong>Turning on {name}</strong>
          <small>{stuck ? "This is taking longer than usual. Uncloud keeps trying." : "About a minute."}</small>
        </div>
        {stuck && <span className="setting-action">{remove}</span>}
      </div>
    );
  }

  const different = status === "different";
  if (opened && !showing)
    return (
      <StatusLine
        tone="warn"
        action={
          <button type="button" className="button primary" onClick={() => setShowing(true)}>
            Show the record
          </button>
        }
      >
        <strong>{name} stopped working</strong>
        <small>{different ? "Its record was changed." : "Its record is gone."} Your old address still works.</small>
      </StatusLine>
    );

  return (
    <div className="setting-row">
      <div className="setting-detail own-address">
        <strong>{name}</strong>
        <p>
          Add this record where you bought <strong>{own.domain}</strong>.
        </p>
        {own.record && (
          <dl className="own-record">
            <RecordPart label="Type" value={own.record.type} />
            <RecordPart label="Name" value={own.record.name} />
            <RecordPart label="Value" value={own.record.value} />
          </dl>
        )}
        <p className="field-help" role="status">
          {different ? (
            "There’s another record with this name. Replace it with this one."
          ) : (
            <>
              <LoaderCircle size={15} className="spin" /> {checked ? "Not there yet." : "Waiting for the record."} This can take an hour.
            </>
          )}
        </p>
        {problem}
        <div className="setting-buttons">
          <button type="button" className="button primary" disabled={busy} onClick={() => void check()}>
            {busy && <LoaderCircle size={16} className="spin" />}
            Check now
          </button>
          {opened ? (
            remove
          ) : (
            <button
              type="button"
              className="button secondary"
              disabled={busy}
              onClick={() => {
                // It has never opened anything, so there's nothing to lose by letting it go.
                setTyped(name);
                void act(() => api("/own-address", { method: "DELETE" }));
              }}
            >
              Back
            </button>
          )}
        </div>
      </div>
    </div>
  );
}

function RecordPart({ label, value }: { label: string; value: string }) {
  const [copied, setCopied] = useState(false);
  return (
    <div>
      <dt>{label}</dt>
      <dd>{value}</dd>
      <button
        type="button"
        className="icon-button"
        aria-label={copied ? "Copied" : `Copy ${label.toLowerCase()}`}
        onClick={() =>
          navigator.clipboard.writeText(value).then(
            () => {
              setCopied(true);
              window.setTimeout(() => setCopied(false), 2000);
            },
            () => {
              // Clipboard access can be refused; it's on screen to be read either way.
            },
          )
        }
      >
        {copied ? <Check size={17} /> : <Copy size={17} />}
      </button>
    </div>
  );
}
