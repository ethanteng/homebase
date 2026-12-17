import { useEffect, useRef, useState } from "react";
import type { CSSProperties } from "react";
import { ChevronLeft, ChevronRight } from "lucide-react";
import { addMonths, dateOf, dateWords, daysFrom, firstWeekday, monthPage, today } from "./calendarTime";
import { quickDays } from "./days";

const monthName = new Intl.DateTimeFormat(undefined, { month: "long" });
const monthYear = new Intl.DateTimeFormat(undefined, { month: "long", year: "numeric" });
const initial = new Intl.DateTimeFormat(undefined, { weekday: "narrow" });

/**
 * A day for a to-do: today, tomorrow, the end of the week, or one from a month. Days gone by can't be
 * picked. One that has a day can have it taken away.
 */
export default function DayPicker({
  day,
  onPick,
  onClose,
  style,
}: {
  day: string | null;
  onPick: (day: string | null) => void;
  onClose: () => void;
  style?: CSSProperties;
}) {
  const now = today();
  const [month, setMonth] = useState(() => addMonths(day !== null && day > now ? day : now, 0));
  const box = useRef<HTMLDivElement>(null);
  const close = useRef(onClose);
  close.current = onClose;

  useEffect(() => {
    const before = document.activeElement;
    box.current?.focus({ preventScroll: true });
    box.current?.scrollIntoView?.({ block: "nearest" });
    const away = (event: Event) => {
      if (!box.current?.contains(event.target as Node)) close.current();
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key !== "Escape") return;
      // Only this closes, not a dialog the page is open in.
      event.preventDefault();
      event.stopPropagation();
      close.current();
      if (before instanceof HTMLElement) before.focus({ preventScroll: true });
    };
    document.addEventListener("pointerdown", away);
    document.addEventListener("keydown", escape, true);
    return () => {
      document.removeEventListener("pointerdown", away);
      document.removeEventListener("keydown", escape, true);
    };
  }, []);

  const first = firstWeekday();
  const { from, weeks } = monthPage(month, first);
  const days = daysFrom(from, weeks * 7);
  const shown = dateOf(month);
  return (
    <div className="day-picker" role="dialog" aria-label="Day" tabIndex={-1} ref={box} style={style}>
      <div className="day-quick">
        {quickDays(now).map((quick) => (
          <button key={quick.name} type="button" aria-pressed={quick.day === day} onClick={() => onPick(quick.day)}>
            {quick.name}
          </button>
        ))}
      </div>
      <div className="day-month">
        <strong aria-live="polite">{(shown.getFullYear() === dateOf(now).getFullYear() ? monthName : monthYear).format(shown)}</strong>
        <button
          type="button"
          className="icon-button"
          aria-label="The month before"
          title="The month before"
          disabled={month <= addMonths(now, 0)}
          onClick={() => setMonth(addMonths(month, -1))}
        >
          <ChevronLeft size={17} />
        </button>
        <button
          type="button"
          className="icon-button"
          aria-label="The month after"
          title="The month after"
          onClick={() => setMonth(addMonths(month, 1))}
        >
          <ChevronRight size={17} />
        </button>
      </div>
      <div className="day-grid day-names" aria-hidden="true">
        {days.slice(0, 7).map((one) => (
          <span key={one}>{initial.format(dateOf(one))}</span>
        ))}
      </div>
      <div className="day-grid">
        {days.map((one) => (
          <button
            key={one}
            type="button"
            className={`${one === now ? "today" : ""}${one === day ? " picked" : ""}${one.slice(0, 7) !== month.slice(0, 7) ? " other" : ""}`.trim() || undefined}
            aria-label={dateWords(dateOf(one))}
            aria-pressed={one === day}
            disabled={one < now}
            onClick={() => onPick(one)}
          >
            {dateOf(one).getDate()}
          </button>
        ))}
      </div>
      {day !== null && (
        <button type="button" className="day-none" onClick={() => onPick(null)}>
          No day
        </button>
      )}
    </div>
  );
}
