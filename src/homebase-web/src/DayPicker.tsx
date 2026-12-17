import { useEffect, useRef, useState } from "react";
import type { CSSProperties } from "react";
import { ArrowLeft, ChevronDown, ChevronLeft, ChevronRight, Clock, Pencil, Repeat as RepeatIcon } from "lucide-react";
import { addDays, addMonths, dateOf, dateWords, daysFrom, firstWeekday, monthPage, today } from "./calendarTime";
import { quickDays, timeName } from "./days";
import type { When } from "./days";
import { followDay, kindOf, readRepeat, repeatFrom, repeatOf, repeatWords, weekdayInitial, weekdayName, writeRepeat } from "./repeats";
import type { Kind, Repeat, Unit } from "./repeats";

const monthName = new Intl.DateTimeFormat(undefined, { month: "long" });
const monthYear = new Intl.DateTimeFormat(undefined, { month: "long", year: "numeric" });
const initial = new Intl.DateTimeFormat(undefined, { weekday: "narrow" });

/** The times offered: every half hour, from the morning round to the night. */
const TIMES = Array.from({ length: 48 }, (_, index) => {
  const half = (index + 12) % 48;
  return `${String(Math.floor(half / 2)).padStart(2, "0")}:${half % 2 ? "30" : "00"}`;
});
/** The day every so many weeks or months is most likely to end by, to start choosing from. */
const ENDS_IN = 90;

/**
 * When a to-do is for, in one place: today, tomorrow, the end of the week or a day from a month; then a time
 * on it, and how it comes back. Days gone by can't be picked. It stays open while things are chosen, and a
 * press anywhere else is the end of it. One that has a day can have it taken away, with all that goes with it.
 */
export default function DayPicker({
  when,
  onChange,
  onClose,
  opener,
  style,
}: {
  when: When;
  /** Told of each thing as it's chosen. */
  onChange?: (when: When) => void;
  /** Told what's been chosen once that's everything. */
  onClose: (when: When) => void;
  /** What opened it, which shuts it too, and so isn't anywhere else. */
  opener?: HTMLElement | null;
  style?: CSSProperties;
}) {
  const now = today();
  const [chosen, setChosen] = useState(when);
  const { day, time, repeat } = chosen;
  const [month, setMonth] = useState(() => addMonths(day !== null && day > now ? day : now, 0));
  const [own, setOwn] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  const close = useRef(() => {});
  close.current = () => onClose(chosen);
  const opened = useRef(opener);
  opened.current = opener;

  const choose = (what: Partial<When>) => {
    const next = { ...chosen, ...what };
    setChosen(next);
    onChange?.(next);
  };
  const pick = (on: string) => choose({ day: on, repeat: followDay(repeat, day, on) });
  /** A time or a repeat goes with a day, which is today until it's another. */
  const on = day ?? now;

  useEffect(() => {
    const before = document.activeElement;
    box.current?.focus({ preventScroll: true });
    box.current?.scrollIntoView?.({ block: "nearest" });
    const away = (event: Event) => {
      const target = event.target as Node;
      if (!box.current?.contains(target) && !opened.current?.contains(target)) close.current();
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

  if (own)
    return (
      <div className="day-picker" role="dialog" aria-label="Repeat" tabIndex={-1} ref={box} style={style}>
        <OwnSchedule
          repeat={readRepeat(repeat) ?? repeatFrom(on, "WEEKLY")}
          day={on}
          onChange={(next) => choose({ day: on, repeat: writeRepeat(next) })}
          onBack={() => setOwn(false)}
        />
      </div>
    );

  const kind = kindOf(repeat, on);
  const first = firstWeekday();
  const { from, weeks } = monthPage(month, first);
  const days = daysFrom(from, weeks * 7);
  const shown = dateOf(month);
  const named = (one: Exclude<Kind, "custom">) => repeatWords(repeatOf(one, on));
  return (
    <div className="day-picker" role="dialog" aria-label="Day" tabIndex={-1} ref={box} style={style}>
      <div className="day-quick">
        {quickDays(now).map((quick) => (
          <button key={quick.name} type="button" aria-pressed={quick.day === day} onClick={() => pick(quick.day)}>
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
            onClick={() => pick(one)}
          >
            {dateOf(one).getDate()}
          </button>
        ))}
      </div>
      <div className="day-more">
        <label>
          <Clock size={17} aria-hidden="true" />
          <span>Time</span>
          <select
            className={time === null ? "unset" : undefined}
            value={time ?? ""}
            onChange={(event) => choose(event.target.value ? { day: on, time: event.target.value } : { time: null })}
          >
            <option value="">No time</option>
            {/* One from elsewhere can be at any minute. */}
            {time !== null && !TIMES.includes(time) && <option value={time}>{timeName(time)}</option>}
            {TIMES.map((one) => (
              <option key={one} value={one}>
                {timeName(one)}
              </option>
            ))}
          </select>
          <ChevronDown size={15} aria-hidden="true" />
        </label>
        <div>
          <label>
            <RepeatIcon size={17} aria-hidden="true" />
            <span>Repeat</span>
            <select
              className={repeat === null ? "unset" : undefined}
              value={kind}
              onChange={(event) => {
                const next = event.target.value as Kind;
                if (next === "custom") {
                  // Somewhere to start from that isn't one of those with a name: every other week.
                  choose({ day: on, repeat: writeRepeat({ ...(readRepeat(repeat) ?? repeatFrom(on, "WEEKLY")), every: 2 }) });
                  setOwn(true);
                } else choose(next === "never" ? { repeat: null } : { day: on, repeat: repeatOf(next, on) });
              }}
            >
              <option value="never">Never</option>
              {(["day", "weekday", "week", "month", "year"] as const).map((one) => (
                <option key={one} value={one}>
                  {named(one)}
                </option>
              ))}
              <option value="custom">{kind === "custom" ? repeatWords(repeat) : "Custom…"}</option>
            </select>
            <ChevronDown size={15} aria-hidden="true" />
          </label>
          {kind === "custom" && (
            <button type="button" className="icon-button" aria-label="Change the schedule" title="Change the schedule" onClick={() => setOwn(true)}>
              <Pencil size={15} />
            </button>
          )}
        </div>
      </div>
      {day !== null && (
        <button type="button" className="day-none" onClick={() => onClose({ day: null, time: null, repeat: null })}>
          No day
        </button>
      )}
    </div>
  );
}

const UNITS: [Unit, string][] = [
  ["DAILY", "day"],
  ["WEEKLY", "week"],
  ["MONTHLY", "month"],
  ["YEARLY", "year"],
];

/** Every so many days, weeks on some of their days, months or years, with a last day if there's to be one. */
function OwnSchedule({
  repeat,
  day,
  onChange,
  onBack,
}: {
  repeat: Repeat;
  day: string;
  onChange: (repeat: Repeat) => void;
  onBack: () => void;
}) {
  const { unit, every, days, until } = repeat;
  // As it's typed, which can be nothing for a moment.
  const [typed, setTyped] = useState(String(every));
  const first = firstWeekday();
  const back = useRef<HTMLButtonElement>(null);
  useEffect(() => back.current?.focus({ preventScroll: true }), []);
  return (
    <div className="day-own">
      <div className="day-own-head">
        <button type="button" className="icon-button" aria-label="Back" title="Back" ref={back} onClick={onBack}>
          <ArrowLeft size={18} />
        </button>
        <strong>Repeat</strong>
      </div>
      <div className="day-own-row">
        <span>Every</span>
        <input
          type="number"
          min={1}
          max={99}
          aria-label="How many"
          value={typed}
          onChange={(event) => {
            setTyped(event.target.value);
            const number = Math.trunc(Number(event.target.value));
            if (number >= 1 && number <= 99) onChange({ ...repeat, every: number });
          }}
          onBlur={() => setTyped(String(every))}
        />
        <span className="day-own-select">
          <select
            aria-label="Days, weeks, months or years"
            value={unit}
            onChange={(event) => onChange(repeatFrom(day, event.target.value as Unit, every, until))}
          >
            {UNITS.map(([value, name]) => (
              <option key={value} value={value}>
                {every === 1 ? name : `${name}s`}
              </option>
            ))}
          </select>
          <ChevronDown size={15} aria-hidden="true" />
        </span>
      </div>
      {unit === "WEEKLY" && (
        <div className="day-own-row" role="group" aria-label="On">
          <span>On</span>
          <div className="day-own-days">
            {Array.from({ length: 7 }, (_, index) => (first + index) % 7).map((one) => {
              const on = days.includes(one);
              return (
                <button
                  key={one}
                  type="button"
                  aria-label={weekdayName(one)}
                  title={weekdayName(one)}
                  aria-pressed={on}
                  // The last of them stays: a week with no days in it isn't a schedule.
                  onClick={() => (on && days.length === 1) || onChange({ ...repeat, days: on ? days.filter((other) => other !== one) : [...days, one] })}
                >
                  {weekdayInitial(one)}
                </button>
              );
            })}
          </div>
        </div>
      )}
      <div className="day-own-row">
        <span>Ends</span>
        <span className="day-own-select">
          <select
            aria-label="Ends"
            value={until === null ? "never" : "on"}
            onChange={(event) => onChange({ ...repeat, until: event.target.value === "on" ? addDays(day, ENDS_IN) : null })}
          >
            <option value="never">Never</option>
            <option value="on">On</option>
          </select>
          <ChevronDown size={15} aria-hidden="true" />
        </span>
        {until !== null && (
          <input
            type="date"
            aria-label="Last day"
            value={until}
            min={day}
            onChange={(event) => event.target.value >= day && onChange({ ...repeat, until: event.target.value })}
          />
        )}
      </div>
    </div>
  );
}
