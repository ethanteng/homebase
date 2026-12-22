import { useEffect, useId, useRef, useState } from "react";
import type { FormEvent, RefObject } from "react";
import { Check, Pencil, Plus } from "lucide-react";
import { SignedOutError } from "./api";
import { newId } from "./ids";
import { addLinc, changeLinc, disconnectLinc } from "./lincApi";
import type { LincConnection } from "./lincApi";
import Sheet from "./Sheet";

/** Which of somebody's own Ask Lincs a widget's for (docs/home.md, Ask Linc): one that's connected, or another. */
export default function HomeLincSheet({
  connections,
  chosen,
  again,
  onChoose,
  onAdded,
  onChanged,
  onClose,
  onSignedOut,
}: {
  connections: readonly LincConnection[];
  chosen: string | null;
  /** Whether it's the one that's chosen that needs another key. */
  again: boolean;
  onChoose: (id: string) => void;
  /** One that's just been connected, among all of them. */
  onAdded: (id: string, connections: LincConnection[]) => void;
  /** The rest of what can change, and whether there's something else to read for it. */
  onChanged: (connections: LincConnection[], read: boolean) => void;
  onClose: () => void;
  onSignedOut: () => void;
}) {
  // One of them to change, another to connect, or neither while choosing.
  const [first] = useState<LincConnection | "another" | null>(
    connections.length === 0 ? "another" : ((again && connections.find((each) => each.id === chosen)) || null),
  );
  const [at, setAt] = useState(first);
  const [busy, setBusy] = useState(false);
  const field = useRef<HTMLInputElement>(null);
  // Once the dialog's open, which moves the keyboard to its first button.
  useEffect(() => field.current?.focus(), [at]);

  if (at === null)
    return (
      <Sheet title="Ask Linc" onClose={onClose}>
        <div className="home-place-sheet linc-form">
          <ul aria-label="Ask Linc accounts">
            {connections.map((each) => (
              <li key={each.id} className="linc-choice">
                <button
                  type="button" aria-pressed={each.id === chosen}
                  onClick={() => {
                    if (each.id !== chosen) onChoose(each.id);
                    onClose();
                  }}
                >
                  <Check size={18} aria-hidden="true" />
                  <strong>{each.name}</strong>
                </button>
                <button type="button" className="icon-button" aria-label={`Change ${each.name}`} title="Change" onClick={() => setAt(each)}>
                  <Pencil size={18} aria-hidden="true" />
                </button>
              </li>
            ))}
          </ul>
          <button type="button" className="button secondary linc-another" onClick={() => setAt("another")}>
            <Plus size={18} aria-hidden="true" />
            Connect another
          </button>
        </div>
      </Sheet>
    );

  // Back to choosing, for whoever came from there.
  const back = (left: number) => (first !== null || left === 0 ? onClose() : setAt(null));
  return (
    <Sheet title={at === "another" ? "Connect Ask Linc" : at.name} busy={busy} onClose={onClose}>
      <KeyForm
        key={at === "another" ? "" : at.id}
        field={field}
        connection={at === "another" ? null : at}
        first={connections.length === 0}
        again={again && at === first}
        busy={busy}
        onBusy={setBusy}
        onAdded={(id, all) => {
          onAdded(id, all);
          onClose();
        }}
        onChanged={(all, read) => {
          onChanged(all, read);
          back(all.length);
        }}
        onBack={() => back(connections.length)}
        onSignedOut={onSignedOut}
      />
    </Sheet>
  );
}

/** What one's called and its key, which is never shown again once it's been given. */
function KeyForm({
  field,
  connection,
  first,
  again,
  busy,
  onBusy,
  onAdded,
  onChanged,
  onBack,
  onSignedOut,
}: {
  /** The one to fill in first. */
  field: RefObject<HTMLInputElement | null>;
  connection: LincConnection | null;
  /** Whether there are no others for it to be told from. */
  first: boolean;
  /** Whether it's open for the key alone. */
  again: boolean;
  busy: boolean;
  onBusy: (busy: boolean) => void;
  onAdded: (id: string, connections: LincConnection[]) => void;
  onChanged: (connections: LincConnection[], read: boolean) => void;
  onBack: () => void;
  onSignedOut: () => void;
}) {
  const id = useId();
  const [name, setName] = useState(connection?.name ?? "");
  const [key, setKey] = useState("");
  const [problem, setProblem] = useState("");
  // Keep the same creation id if a response goes missing and the key is submitted again.
  const adding = useRef<{ key: string; id: string } | null>(null);
  const attempt = async (what: () => Promise<void>) => {
    onBusy(true);
    setProblem("");
    try {
      await what();
    } catch (failure) {
      if (failure instanceof SignedOutError) onSignedOut();
      // What was pasted stays: Ask Linc shows a key only once.
      else setProblem(failure instanceof Error ? failure.message : "Uncloud didn’t answer.");
    } finally {
      onBusy(false);
    }
  };
  const pasted = key.trim();
  const ready = connection ? pasted !== "" || (name.trim() !== "" && name.trim() !== connection.name) : pasted !== "";
  const save = () => attempt(async () => {
    if (connection) {
      // A key-only edit must not send the name from when the form was opened.
      const renamed = name.trim() === connection.name ? "" : name.trim();
      onChanged((await changeLinc(connection.id, pasted, renamed)).connections, pasted !== "");
    } else {
      if (adding.current?.key !== pasted) adding.current = { key: pasted, id: newId() };
      const { added, connections } = await addLinc(pasted, name.trim(), adding.current.id);
      onAdded(added, connections);
    }
  });

  return (
    <form
      className="home-place-sheet linc-form"
      onSubmit={(event: FormEvent) => {
        event.preventDefault();
        if (ready && !busy) void save();
      }}
    >
      {!first && (
        <>
          <label htmlFor={`${id}-name`}>Name</label>
          <input
            ref={again ? undefined : field} id={`${id}-name`} type="text" autoComplete="off" maxLength={40}
            value={name} readOnly={busy} onChange={(event) => setName(event.target.value)}
          />
        </>
      )}
      <label htmlFor={id}>{connection ? "New API key" : "API key"}</label>
      {/* Not a password of theirs, which a browser would otherwise offer to fill in. */}
      <input
        ref={first || again ? field : undefined} id={id} type="password" autoComplete="new-password" autoCapitalize="none" spellCheck={false} data-1p-ignore data-lpignore="true"
        value={key} readOnly={busy} onChange={(event) => setKey(event.target.value)} aria-describedby={problem ? `${id}-problem` : undefined}
      />
      {problem && <p role="alert" id={`${id}-problem`} className="home-problem">{problem}</p>}
      <p className="linc-get">
        <a href="https://asklinc.com/profile" target="_blank" rel="noreferrer">Get one from Ask Linc</a>
      </p>
      <div className="linc-actions">
        {connection && (
          <button
            type="button" className="button secondary" disabled={busy}
            onClick={() => void attempt(async () => onChanged((await disconnectLinc(connection.id)).connections, true))}
          >
            Disconnect
          </button>
        )}
        <button type="button" className="button secondary" disabled={busy} onClick={onBack}>Cancel</button>
        <button type="submit" className="button primary" disabled={busy || !ready}>
          {connection ? (busy ? "Saving…" : "Save") : busy ? "Connecting…" : "Connect"}
        </button>
      </div>
    </form>
  );
}
