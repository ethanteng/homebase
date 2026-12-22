import { useEffect, useId, useRef } from "react";
import type { ReactNode } from "react";
import { X } from "lucide-react";

/** A dialog in the middle of the window, as Uncloud's others are. One that's busy stays until it's done. */
export default function Sheet({ title, busy = false, onClose, children }: { title: string; busy?: boolean; onClose: () => void; children: ReactNode }) {
  const element = useRef<HTMLDialogElement>(null);
  const titled = useId();
  useEffect(() => {
    const dialog = element.current;
    if (dialog && !dialog.open) dialog.showModal();
  }, []);
  return (
    <dialog
      ref={element} className="settings-dialog chat-dialog" aria-labelledby={titled}
      onCancel={(event) => { if (busy) event.preventDefault(); }}
      // Chrome closes a dialog on a second Escape whatever it was told about the first.
      onClose={() => { if (busy) element.current?.showModal(); else onClose(); }}
    >
      <div className="dialog-header">
        <h2 id={titled}>{title}</h2>
        <button type="button" className="icon-button" aria-label="Close" disabled={busy} onClick={onClose}>
          <X size={20} />
        </button>
      </div>
      {children}
    </dialog>
  );
}
