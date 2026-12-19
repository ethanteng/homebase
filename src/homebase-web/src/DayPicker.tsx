import { useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import type { CSSProperties } from "react";
import { ArrowLeft, ChevronDown, ChevronLeft, ChevronRight, Clock, Pencil, Repeat as RepeatIcon, X } from "lucide-react";
import { addDays, addMonths, dateOf, dateWords, daysFrom, firstWeekday, monthPage, today } from "./calendarTime";
import { quickDays, readTime, startsTime, timeInputName, timeName } from "./days";
import type { When } from "./days";
import { followDay, goesBy, kindOf, readRepeat, repeatFrom, repeatOf, repeatWords, weekdayInitial, weekdayName, writeRepeat } from "./repeats";
import type { Kind, Repeat, Unit } from "./repeats";
import { askToNotify } from "./reminding";

const monthName = new Intl.DateTimeFormat(undefined, { month: "long" });
const monthYear = new Intl.DateTimeFormat(undefined, { month: "long", year: "numeric" });
const initial = new Intl.DateTimeFormat(undefined, { weekday: "narrow" });

/** The day every so many weeks or months is most likely to end by, to start choosing from. */
const ENDS_IN = 90;

/**
 * When a to-do is for, in one place: today, tomorrow, the end of the week or a day from a month; then a time
 * on it, which is typed, and how it comes back. Days gone by can't be picked. It stays open while things are chosen, and a
 * press anywhere else is the end of it. One that has a day can have it taken away, with all that goes with it.
 *
 * One that's there already and repeats can be moved by itself, which is what another day does until it's said that all
 * of them go: then how it repeats follows the day.
 */
export default function DayPicker({
  when,
  adding = false,
  onChange,
  onClose,
  opener,
  style,
}: {
  when: When;
  /** Whether it's for one that isn't there yet, which has no others to leave where they are. */
  adding?: boolean;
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
  const { day, time, repeat, turn } = chosen;
  const [month, setMonth] = useState(() => addMonths(day !== null && day > now ? day : now, 0));
  const [own, setOwn] = useState(false);
  // The day its repeat had it on as this was opened, for one that can be moved by itself.
  const [home, setHome] = useState(adding || when.repeat === null ? null : (when.turn ?? when.day));
  // A time as it's being typed, or null when it isn't.
  const [typed, setTyped] = useState<string | null>(null);
  const timeField = useId();
  const field = useRef<HTMLInputElement>(null);
  const box = useRef<HTMLDivElement>(null);
  const closed = useRef(false);
  const close = useRef<(keep: boolean) => void>(() => {});
  close.current = (keep) => {
    closed.current = true;
    const now = keep ? withTime(typed) : chosen;
    // One with a time is something to be reminded of, which the browser asks about the first time, as for an event.
    if (now.time !== null && now.time !== when.time) askToNotify([now.time]);
    onClose(now);
  };
  const opened = useRef(opener);
  opened.current = opener;
  // Whether there's been a day to take away, or the start of a time, which gives it one. From then on it's offered for as
  // long as this is open: opened over its button, this grows upward, and would move under whoever is typing or pressing.
  const hasHadDay = useRef(false);
  if (day !== null || typed) hasHadDay.current = true;

  /** With the time that's typed: what isn't one leaves the time there was. */
  const withTime = (typed: string | null): When => {
    if (typed === null) return chosen;
    if (!typed.trim()) return { ...chosen, time: null };
    const read = readTime(typed);
    return read === null ? chosen : { ...chosen, day: on, time: read };
  };
  const choose = (what: Partial<When>) => {
    const next = { ...withTime(typed), ...what };
    setTyped(null);
    setChosen(next);
    onChange?.(next);
  };
  // Not as it's shut, when the cursor going elsewhere leaves the time too: what it came to has been said.
  const leaveTime = () => typed !== null && !closed.current && choose({});
  // Typing over what it's been read as, rather than after it.
  useLayoutEffect(() => {
    if (typed === null && document.activeElement === field.current) field.current?.select();
  }, [typed]);
  /** A time or a repeat goes with a day, which is today until it's another. */
  const on = day ?? now;
  /** The day its repeat goes by. */
  const by = turn ?? on;
  // Not for one on several days of the week, say: another day for one of them says nothing of the rest.
  const asks = home !== null && on !== home && goesBy(repeat, by);
  const alone = (to: string): Partial<When> => ({ day: to, repeat: followDay(repeat, by, home!), turn: to === home ? null : home });
  const together = (to: string): Partial<When> => ({ day: to, repeat: followDay(repeat, by, to), turn: null });
  const pick = (to: string) => choose(home === null || (asks && turn === null) ? together(to) : alone(to));
  /** However it repeats from now on, it's from the turn it's for. */
  const repeats = (next: string | null) => {
    setHome(home === null || next === null ? null : by);
    choose({ day: next === null ? day : on, repeat: next, turn: next === null ? null : turn });
  };

  useEffect(() => {
    const before = document.activeElement;
    box.current?.focus({ preventScroll: true });
    box.current?.scrollIntoView?.({ block: "nearest" });
    const away = (event: Event) => {
      const target = event.target as Node;
      if (!box.current?.contains(target) && !opened.current?.contains(target)) close.current(true);
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key !== "Escape") return;
      // Only this closes, not a dialog the page is open in.
      event.preventDefault();
      event.stopPropagation();
      // The way to think better of a time that's half typed, too.
      close.current(false);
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
          repeat={readRepeat(repeat) ?? repeatFrom(by, "WEEKLY")}
          day={by}
          onChange={(next) => repeats(writeRepeat(next))}
          onBack={() => setOwn(false)}
        />
      </div>
    );

  const reads = typed === null ? null : readTime(typed);
  const kind = kindOf(repeat, by);
  const first = firstWeekday();
  const { from, weeks } = monthPage(month, first);
  const days = daysFrom(from, weeks * 7);
  const shown = dateOf(month);
  const named = (one: Exclude<Kind, "custom">) => repeatWords(repeatOf(one, by));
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
      {asks && (
        <div className="day-which" role="group" aria-label="Which to move">
          <button type="button" aria-pressed={turn !== null} onClick={() => choose(alone(on))}>
            Just this one
          </button>
          <button type="button" aria-pressed={turn === null} onClick={() => choose(together(on))}>
            All of them
          </button>
        </div>
      )}
      <div className="day-more">
        <div className="day-time">
          <label htmlFor={timeField}>
            <Clock size={17} aria-hidden="true" />
            <span>Time</span>
          </label>
          {/* What it's been read as, when that isn't what it says. */}
          <output htmlFor={timeField}>{reads !== null && timeName(reads) !== typed?.trim() && timeName(reads)}</output>
          <input
            id={timeField}
            ref={field}
            placeholder="Add time"
            value={typed ?? (time === null ? "" : timeInputName(time))}
            aria-invalid={(!!typed?.trim() && reads === null && !startsTime(typed)) || undefined}
            autoComplete="off"
            enterKeyHint="done"
            maxLength={12}
            onFocus={(event) => event.target.select()}
            onChange={(event) => {
              setTyped(event.target.value);
              // As it's typed, so that what opened this can shut it with it, and already says it when something else is
              // pressed: a button that moved as the pointer went down on it wouldn't be pressed.
              onChange?.(withTime(event.target.value));
            }}
            // Only left for another window, it's still where somebody is typing.
            onBlur={(event) => document.activeElement !== event.target && leaveTime()}
            onKeyDown={(event) => {
              if (event.key !== "Enter") return;
              // Not the Enter of a form this is open in.
              event.preventDefault();
              leaveTime();
            }}
          />
          {time !== null && typed === null && (
            <button type="button" className="icon-button" aria-label="No time" title="No time" onClick={() => choose({ time: null })}>
              <X size={16} />
            </button>
          )}
        </div>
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
                  repeats(writeRepeat({ ...(readRepeat(repeat) ?? repeatFrom(by, "WEEKLY")), every: 2 }));
                  setOwn(true);
                } else repeats(repeatOf(next, by));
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
      {hasHadDay.current && (
        <button type="button" className="day-none" onClick={() => onClose({ day: null, time: null, repeat: null, turn: null })}>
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
export function OwnSchedule({
  repeat,
  day,
  onChange,
  onBack,
}: {
  repeat: Repeat;
  day: string;
  onChange: (repeat: Repeat) => void;
  /** Back to the day it was opened over; without it, it's part of a form, where there's nothing to go back to. */
  onBack?: () => void;
}) {
  const { unit, every, days, until } = repeat;
  // As it's typed, which can be nothing for a moment.
  const [typed, setTyped] = useState(String(every));
  const first = firstWeekday();
  const back = useRef<HTMLButtonElement>(null);
  useEffect(() => back.current?.focus({ preventScroll: true }), []);
  return (
    <div className="day-own">
      {onBack && (
        <div className="day-own-head">
          <button type="button" className="icon-button" aria-label="Back" title="Back" ref={back} onClick={onBack}>
            <ArrowLeft size={18} />
          </button>
          <strong>Repeat</strong>
        </div>
      )}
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
