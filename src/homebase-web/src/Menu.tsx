import { useEffect, useRef, useState } from "react";
import type { KeyboardEvent as KeyPress, ReactNode } from "react";

/**
 * A button that opens a short list of things to choose or do. The arrow keys go through them, Escape or a
 * click anywhere else closes it, and choosing one does too.
 */
export default function Menu({
  label,
  trigger,
  className = "",
  buttonClass = "icon-button",
  disabled,
  children,
}: {
  /** What the button is called, where what's on it doesn't say. */
  label?: string;
  trigger: ReactNode;
  className?: string;
  buttonClass?: string;
  disabled?: boolean;
  children: ReactNode;
}) {
  const [open, setOpen] = useState(false);
  const wrap = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const items = () => Array.from(wrap.current?.querySelectorAll<HTMLElement>(".menu [role^=menuitem]:not(:disabled)") ?? []);

  useEffect(() => {
    if (!open) return;
    (items().find((item) => item.getAttribute("aria-checked") === "true") ?? items()[0])?.focus({ preventScroll: true });
    const away = (event: Event) => {
      if (!wrap.current?.contains(event.target as Node)) setOpen(false);
    };
    document.addEventListener("pointerdown", away);
    return () => document.removeEventListener("pointerdown", away);
  }, [open]);

  const press = (event: KeyPress) => {
    if (event.key === "Escape" && open) {
      event.stopPropagation();
      setOpen(false);
      button.current?.focus();
      return;
    }
    const step = event.key === "ArrowDown" ? 1 : event.key === "ArrowUp" ? -1 : 0;
    if (!open || step === 0) return;
    event.preventDefault();
    const all = items();
    all[(all.indexOf(document.activeElement as HTMLElement) + step + all.length) % all.length]?.focus();
  };

  return (
    <div className={`menu-wrap ${className}`.trim()} ref={wrap} onKeyDown={press}>
      <button
        ref={button}
        type="button"
        className={buttonClass}
        aria-label={label}
        title={label}
        aria-haspopup="menu"
        aria-expanded={open}
        disabled={disabled}
        onClick={() => setOpen((value) => !value)}
      >
        {trigger}
      </button>
      {open && (
        <div
          className="menu"
          role="menu"
          aria-label={label}
          onClick={(event) => {
            if ((event.target as Element).closest("[role^=menuitem]")) setOpen(false);
          }}
        >
          {children}
        </div>
      )}
    </div>
  );
}

/** One thing in a menu: something to do, or with `checked`, one of several to choose between. */
export function MenuItem({
  icon,
  onClick,
  checked,
  look,
  after,
  children,
}: {
  icon?: ReactNode;
  onClick: () => void;
  checked?: boolean;
  /** In red, for something that takes something away; or in the accent, for something new at the end of a list. */
  look?: "danger" | "accent";
  /** What's at the end of its line, such as how many are new. */
  after?: ReactNode;
  children: ReactNode;
}) {
  return (
    <button
      type="button"
      role={checked === undefined ? "menuitem" : "menuitemradio"}
      aria-checked={checked}
      className={look}
      tabIndex={-1}
      onClick={onClick}
    >
      {icon}
      <span>{children}</span>
      {after}
    </button>
  );
}
