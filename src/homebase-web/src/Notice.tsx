import { useEffect, useState } from "react";
import { X } from "lucide-react";

/** How long what's been done is said for: a few seconds, and longer for more words. */
export const noticeFor = (text: string) => Math.max(5000, text.length * 60);

/**
 * What's just been done ("Archived.", "Mail is on for Bo."), said at the foot of the window for a few
 * seconds and then gone, over the page rather than pushing it down. It waits while somebody's pointer
 * or focus is on it, and × lets it go sooner. Something that went wrong is said in the page instead,
 * and stays. Inside an open dialog it's drawn above the dialog, as the dialog is above the page.
 *
 * @param onUndo Puts back what was done, where that's one thing.
 */
export default function Notice({ text, onDismiss, onUndo }: { text: string; onDismiss: () => void; onUndo?: () => void }) {
  const [held, setHeld] = useState(false);
  useEffect(() => {
    if (held) return;
    const timer = window.setTimeout(onDismiss, noticeFor(text));
    return () => window.clearTimeout(timer);
  }, [text, held, onDismiss]);
  return (
    <div
      className="notice"
      role="status"
      onMouseEnter={() => setHeld(true)}
      onMouseLeave={() => setHeld(false)}
      onFocus={() => setHeld(true)}
      onBlur={() => setHeld(false)}
    >
      <span>{text}</span>
      {onUndo && (
        <button
          type="button"
          className="notice-undo"
          onClick={() => {
            onDismiss();
            onUndo();
          }}
        >
          Undo
        </button>
      )}
      <button type="button" className="notice-close" aria-label="Dismiss" title="Dismiss" onClick={onDismiss}>
        <X size={16} />
      </button>
    </div>
  );
}
