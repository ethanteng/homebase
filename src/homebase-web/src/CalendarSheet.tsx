import { useId, useLayoutEffect, useRef } from "react";
import type { ReactNode } from "react";
import { X } from "lucide-react";

/** A panel from the right, over the page: an event opened, or connecting a calendar. A click outside it closes it. */
export default function CalendarSheet({
  title,
  label,
  className = "",
  busy = false,
  onClose,
  children,
}: {
  title: ReactNode;
  /** What's under the title. */
  label?: ReactNode;
  className?: string;
  busy?: boolean;
  onClose: () => void;
  children: ReactNode;
}) {
  const element = useRef<HTMLDialogElement>(null);
  const titled = useId();
  // Open as it's first drawn, not a moment after, when what's in it is there already but it isn't.
  useLayoutEffect(() => {
    const dialog = element.current;
    if (dialog && !dialog.open) dialog.showModal();
  }, []);
  return (
    <dialog
      ref={element}
      className={`side-sheet ${className}`.trim()}
      aria-labelledby={titled}
      onClose={onClose}
      onCancel={(event) => { if (busy) event.preventDefault(); }}
      // Its backdrop is the dialog itself, with the panel's own content over the rest of it.
      onPointerDown={(event) => {
        if (!busy && event.target === element.current) onClose();
      }}
    >
      <div className="side-sheet-body">
        <div className="dialog-header">
          <div className="calendar-sheet-title">
            <h2 id={titled}>{title}</h2>
            {label}
          </div>
          <button type="button" className="icon-button" aria-label="Close" disabled={busy} onClick={onClose}>
            <X size={20} />
          </button>
        </div>
        {children}
      </div>
    </dialog>
  );
}
