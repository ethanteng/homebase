import { useEffect, useId, useRef, useState } from "react";
import type { FormEvent } from "react";
import { SignedOutError } from "./api";
import { connectLinc, disconnectLinc } from "./lincApi";
import Sheet from "./Sheet";

/** Connecting somebody's own Ask Linc for the widgets that show it (docs/home.md, Ask Linc), and taking it away again. */
export default function HomeLincSheet({
  connected,
  onChanged,
  onClose,
  onSignedOut,
}: {
  connected: boolean;
  onChanged: (connected: boolean) => void;
  onClose: () => void;
  onSignedOut: () => void;
}) {
  const id = useId();
  const [key, setKey] = useState("");
  const [problem, setProblem] = useState("");
  const [saving, setSaving] = useState(false);
  const field = useRef<HTMLInputElement>(null);
  // Once the dialog's open, which moves the keyboard to its first button.
  useEffect(() => field.current?.focus(), []);

  const change = async (to: boolean) => {
    setSaving(true);
    setProblem("");
    try {
      await (to ? connectLinc(key.trim()) : disconnectLinc());
      onChanged(to);
      onClose();
    } catch (failure) {
      if (failure instanceof SignedOutError) onSignedOut();
      // What was pasted stays: Ask Linc shows a key only once.
      else setProblem(failure instanceof Error ? failure.message : "Uncloud didn’t answer.");
      setSaving(false);
    }
  };

  return (
    <Sheet title={connected ? "Ask Linc" : "Connect Ask Linc"} busy={saving} onClose={onClose}>
      <form
        className="home-place-sheet linc-form"
        onSubmit={(event: FormEvent) => {
          event.preventDefault();
          if (key.trim() && !saving) void change(true);
        }}
      >
        <label htmlFor={id}>{connected ? "New API key" : "API key"}</label>
        {/* Not a password of theirs, which a browser would otherwise offer to fill in. */}
        <input
          ref={field} id={id} type="password" autoComplete="new-password" autoCapitalize="none" spellCheck={false} data-1p-ignore data-lpignore="true"
          value={key} readOnly={saving} onChange={(event) => setKey(event.target.value)} aria-describedby={problem ? `${id}-problem` : undefined}
        />
        {problem && <p role="alert" id={`${id}-problem`} className="home-problem">{problem}</p>}
        <p className="linc-get">
          <a href="https://asklinc.com/profile" target="_blank" rel="noreferrer">Get one from Ask Linc</a>
        </p>
        <div className="linc-actions">
          {connected && <button type="button" className="button secondary" disabled={saving} onClick={() => void change(false)}>Disconnect</button>}
          <button type="button" className="button secondary" disabled={saving} onClick={onClose}>Cancel</button>
          <button type="submit" className="button primary" disabled={saving || !key.trim()}>{saving ? "Connecting…" : "Connect"}</button>
        </div>
      </form>
    </Sheet>
  );
}
