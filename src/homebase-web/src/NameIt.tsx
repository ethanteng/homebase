import { useEffect, useRef, useState } from "react";
import Sheet from "./Sheet";

/** The name of a notebook or a list, for a new one or in place of the one it has. */
export default function NameIt({
  title,
  does,
  name = "",
  onClose,
  onName,
}: {
  title: string;
  does: string;
  name?: string;
  onClose: () => void;
  onName: (name: string) => Promise<void>;
}) {
  const [typed, setTyped] = useState(name);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState("");
  const field = useRef<HTMLInputElement>(null);
  useEffect(() => field.current?.select(), []);
  return (
    <Sheet title={title} onClose={onClose}>
      <form
        onSubmit={async (event) => {
          event.preventDefault();
          if (busy || !typed.trim()) return;
          if (typed.trim() === name) return onClose();
          setBusy(true);
          setProblem("");
          try {
            await onName(typed.trim());
            onClose();
          } catch (failure) {
            setProblem(failure instanceof Error ? failure.message : "Uncloud couldn’t do that.");
            setBusy(false);
          }
        }}
      >
        <div className="edit-body">
          <label className="rename-label" htmlFor="its-name">
            Name
          </label>
          <input
            id="its-name"
            ref={field}
            className="path-input"
            value={typed}
            onChange={(event) => setTyped(event.target.value)}
            autoComplete="off"
          />
        </div>
        {problem && (
          <p className="error-message" role="alert">
            {problem}
          </p>
        )}
        <div className="edit-actions">
          <button type="button" className="button secondary" onClick={onClose}>
            Cancel
          </button>
          <button type="submit" className="button primary" disabled={busy || !typed.trim()}>
            {does}
          </button>
        </div>
      </form>
    </Sheet>
  );
}
