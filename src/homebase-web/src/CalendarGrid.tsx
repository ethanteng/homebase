import { useEffect, useMemo, useRef, useState } from "react";
import type { CSSProperties, MouseEvent, ReactNode } from "react";
import { calendarMark } from "./calendarApi";
import type { CalendarEvent } from "./calendarApi";
import {
  addMonths,
  dateOf,
  dayWords,
  daySlots,
  daysFrom,
  hourWords,
  onDay,
  rowBars,
  timesWords,
  timeWords,
  today,
  weekdayWords,
  whenWords,
} from "./calendarTime";
import type { Bar, Placed } from "./calendarTime";

/** The schedule's ways of being looked at, drawn from events already placed (docs/calendar.md, The schedule). */
interface Drawn {
  placed: readonly Placed[];
  /** The color a calendar is marked with, by its id. */
  colors: ReadonlyMap<number, string>;
  onOpen: (event: CalendarEvent) => void;
  onDay: (day: string) => void;
}

/** How an event is drawn: in its calendar's color, or only in outline while it isn't settled that they're going. */
function eventClass(event: CalendarEvent, colors: ReadonlyMap<number, string>) {
  const mark = `c${calendarMark(colors.get(event.calendar) ?? "")}`;
  if (event.answer === "declined") return `${mark} declined`;
  return event.tentative || event.answer === "none" || event.answer === "tentative" ? `${mark} unsettled` : mark;
}

/** An event in a sentence, for whoever can't see where it's drawn. */
function eventWords({ event }: Placed) {
  const answer = event.answer === "declined" ? ", declined" : event.answer === "none" ? ", not answered" : "";
  return `${event.title || "No title"}, ${whenWords(event).join(" ")}${answer}`;
}

/** The time now, moved on every minute. */
function useNow() {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const timer = window.setInterval(() => setNow(new Date()), 60000);
    return () => window.clearInterval(timer);
  }, []);
  return now;
}

/** An hour's height, which styles.css draws the lines by as well. */
const HOUR = 48;
/** The height of a line of words in an event, as styles.css has it. */
const LINE = 17;
/** Where a day is scrolled to when it's opened. */
const MORNING = 7;
/** How many lines of whole days are shown before the rest are folded away. */
const LINES = 3;

/** A whole-day event along the top, or along a month's week. */
function BarButton({ bar, colors, onOpen, row }: { bar: Bar; row: number } & Pick<Drawn, "colors" | "onOpen">) {
  const { placed } = bar;
  const { event } = placed;
  // In a month, one with a time is a line of words with its color beside it, not a block of color.
  const timed = !placed.whole && placed.first === placed.last;
  return (
    <button
      type="button"
      className={`calendar-bar ${eventClass(event, colors)}${timed ? " timed" : ""}${bar.before ? " before" : ""}${bar.after ? " after" : ""}`}
      style={{ gridColumn: `${bar.column + 1} / span ${bar.span}`, gridRow: row }}
      aria-label={eventWords(placed)}
      onClick={() => onOpen(event)}
    >
      {timed && <span className="calendar-dot" aria-hidden="true" />}
      {timed && <span className="calendar-bar-time">{timeWords(new Date(event.start))}</span>}
      <span className="calendar-bar-title">{event.title || "No title"}</span>
    </button>
  );
}

/** A new event while it's being made, where it's going to be, with what it's made in beside it. */
export interface Making {
  day: string;
  /** When it starts and ends that day, in minutes from midnight. */
  starts: number;
  ends: number;
  title: string;
  color: string;
  card: ReactNode;
}

/** The steps a click in a day is taken to be on, in minutes. */
const STEP = 30;
/** How much room what's made beside a new event is given over it, so that it's level with it. */
const CARD_OVER = 94;
const CARD_HIGH = 300;

/** A day, or several side by side, by the hour, with whole days along the top. */
export function TimeGrid({
  days,
  placed,
  colors,
  onOpen,
  onDay: openDay,
  onNew,
  making,
}: Drawn & {
  days: readonly string[];
  /** Somebody has clicked where there's nothing on: the day, and minutes from its midnight. */
  onNew?: (day: string, minutes: number) => void;
  making?: Making | null;
}) {
  const now = useNow();
  const [unfolded, setUnfolded] = useState(false);
  const scroller = useRef<HTMLDivElement>(null);
  const current = today();
  const bars = useMemo(() => rowBars(placed.filter((each) => each.whole), days), [placed, days]);
  const slots = useMemo(() => days.map((day) => daySlots(placed, day)), [placed, days]);
  const hidden = bars.filter((bar) => bar.line >= LINES).length;
  const shown = unfolded ? bars : bars.filter((bar) => bar.line < LINES);

  // Opened at the morning, rather than in the middle of the night. Moving to another week leaves it where it is.
  useEffect(() => {
    if (scroller.current) scroller.current.scrollTop = MORNING * HOUR - 12;
  }, []);

  const columns = { "--days": days.length } as CSSProperties;
  return (
    <div className={`calendar-grid${days.length === 1 ? " one" : ""}`} ref={scroller} style={columns} tabIndex={0} role="group" aria-label="Schedule">
      <div className="calendar-grid-head">
        <div className="calendar-row">
          <span className="calendar-gutter" />
          {days.map((day) => (
            <button
              key={day}
              type="button"
              className={`calendar-day-name${day === current ? " today" : ""}`}
              aria-label={dayWords(day)}
              aria-current={day === current ? "date" : undefined}
              onClick={() => openDay(day)}
              disabled={days.length === 1}
            >
              {weekdayWords(dateOf(day))} <strong>{dateOf(day).getDate()}</strong>
            </button>
          ))}
        </div>
        {bars.length > 0 && (
          <div className="calendar-row calendar-whole">
            <span className="calendar-gutter">
              {hidden > 0 && (
                <button type="button" className="calendar-more" aria-expanded={unfolded} onClick={() => setUnfolded((open) => !open)}>
                  {unfolded ? "Less" : `+${hidden}`}
                </button>
              )}
            </span>
            <div className="calendar-whole-days">
              {shown.map((bar) => (
                <BarButton key={bar.placed.event.id} bar={bar} row={bar.line + 1} colors={colors} onOpen={onOpen} />
              ))}
            </div>
          </div>
        )}
      </div>
      <div className="calendar-row calendar-hours">
        <div className="calendar-gutter" aria-hidden="true">
          {Array.from({ length: 23 }, (_, hour) => (
            <span key={hour} style={{ top: (hour + 1) * HOUR }}>
              {hourWords(new Date(2026, 0, 1, hour + 1))}
            </span>
          ))}
        </div>
        {days.map((day, index) => (
          <div
            key={day}
            className="calendar-day"
            role="group"
            aria-label={dayWords(day)}
            onClick={
              onNew &&
              ((event: MouseEvent<HTMLDivElement>) => {
                // On the day itself, not on something in it.
                if (event.target !== event.currentTarget) return;
                const minutes = ((event.clientY - event.currentTarget.getBoundingClientRect().top) / HOUR) * 60;
                onNew(day, Math.min(24 * 60 - STEP, Math.max(0, Math.floor(minutes / STEP) * STEP)));
              })
            }
          >
            {slots[index].map(({ placed: each, from, to, column, columns: across }) => {
              const height = ((to - from) / 60) * HOUR;
              // Whole lines only: what doesn't fit ends in an ellipsis. Beside others, its name needs what room there is.
              const lines = Math.max(1, Math.floor((height - 10) / LINE));
              const timed = across === 1 && lines > 1;
              return (
                <button
                  key={each.event.id}
                  type="button"
                  className={`calendar-slot ${eventClass(each.event, colors)}${lines === 1 ? " short" : ""}`}
                  style={{
                    top: (from / 60) * HOUR + 1,
                    height: height - 2,
                    left: `calc(${(column / across) * 100}% + 2px)`,
                    width: `calc(${100 / across}% - 5px)`,
                  }}
                  aria-label={eventWords(each)}
                  onClick={() => onOpen(each.event)}
                >
                  <span className="calendar-slot-title" style={{ WebkitLineClamp: timed ? lines - 1 : lines }}>
                    {each.event.title || "No title"}
                  </span>
                  {timed && <span className="calendar-slot-time">{timeWords(new Date(each.event.start))}</span>}
                </button>
              );
            })}
            {making?.day === day && (
              <>
                <div
                  className={`calendar-slot calendar-making c${calendarMark(making.color)}`}
                  style={{ top: (making.starts / 60) * HOUR + 1, height: ((making.ends - making.starts) / 60) * HOUR - 2, left: 2, right: 3 }}
                  aria-hidden="true"
                >
                  <span className="calendar-slot-title">{making.title || "New event"}</span>
                  {making.ends - making.starts >= 45 && <span className="calendar-slot-time">{timeWords(new Date(2026, 0, 1, 0, making.starts))}</span>}
                </div>
                {making.card && (
                  <div
                    // On whichever side has the room, and over the day itself when it's the only one.
                    className={`calendar-making-card${days.length === 1 ? " over" : index < days.length / 2 ? "" : " left"}`}
                    style={{ top: Math.min(Math.max(8, (making.starts / 60) * HOUR - CARD_OVER), 24 * HOUR - CARD_HIGH) }}
                  >
                    {making.card}
                  </div>
                )}
              </>
            )}
            {day === current && (
              <span className="calendar-now" style={{ top: ((now.getHours() * 60 + now.getMinutes()) / 60) * HOUR }} aria-hidden="true" />
            )}
          </div>
        ))}
      </div>
    </div>
  );
}

/** How many lines of events a day in the month shows, the last of them saying how many more there are. */
const MONTH_LINES = 4;

/** A month, in whole weeks. A day with more than fits says how many, and opens. */
export function MonthGrid({
  month,
  from,
  weeks,
  placed,
  colors,
  onOpen,
  onDay: openDay,
}: Drawn & { month: string; from: string; weeks: number }) {
  const current = today();
  const rows = useMemo(
    () =>
      Array.from({ length: weeks }, (_, week) => {
        const days = daysFrom(from, weeks * 7).slice(week * 7, week * 7 + 7);
        return { days, bars: rowBars(placed, days) };
      }),
    [placed, from, weeks],
  );
  const inMonth = (day: string) => addMonths(day, 0) === addMonths(month, 0);
  return (
    <div className="calendar-month">
      <div className="calendar-month-names" aria-hidden="true">
        {rows[0].days.map((day) => (
          <span key={day}>{weekdayWords(dateOf(day))}</span>
        ))}
      </div>
      {rows.map(({ days, bars }) => {
        // One line is left for "3 more" on any day that has more than fit; a bar it would cover goes with the rest.
        const over = days.map((_, index) => bars.filter((bar) => covers(bar, index)).some((bar) => bar.line >= MONTH_LINES));
        const fits = (bar: Bar) =>
          bar.line < MONTH_LINES - 1 || (bar.line === MONTH_LINES - 1 && !over.some((is, index) => is && covers(bar, index)));
        return (
          <div key={days[0]} className="calendar-week">
            {days.map((day, index) => (
              <div
                key={day}
                className={`calendar-month-day${inMonth(day) ? "" : " outside"}`}
                style={{ gridColumn: index + 1 }}
                aria-hidden="true"
              />
            ))}
            {days.map((day, index) => (
              <button
                key={day}
                type="button"
                className={`calendar-month-number${day === current ? " today" : ""}${inMonth(day) ? "" : " outside"}`}
                style={{ gridColumn: index + 1, gridRow: 1 }}
                aria-label={dayWords(day)}
                aria-current={day === current ? "date" : undefined}
                onClick={() => openDay(day)}
              >
                <span>{dateOf(day).getDate()}</span>
              </button>
            ))}
            {bars.filter(fits).map((bar) => (
              <BarButton key={bar.placed.event.id} bar={bar} row={bar.line + 2} colors={colors} onOpen={onOpen} />
            ))}
            {days.map((day, index) => {
              const rest = bars.filter((bar) => covers(bar, index) && !fits(bar)).length;
              return (
                rest > 0 && (
                  <button
                    key={`more-${day}`}
                    type="button"
                    className="calendar-month-more"
                    style={{ gridColumn: index + 1, gridRow: MONTH_LINES + 1 }}
                    aria-label={`${rest} more on ${dayWords(day)}`}
                    onClick={() => openDay(day)}
                  >
                    {rest} more
                  </button>
                )
              );
            })}
          </div>
        );
      })}
    </div>
  );
}

const covers = (bar: Bar, column: number) => bar.column <= column && column < bar.column + bar.span;

/** What's coming, day by day, with only the days that have something. */
export function ScheduleList({ days, placed, colors, onOpen }: Omit<Drawn, "onDay"> & { days: readonly string[] }) {
  const current = today();
  const filled = useMemo(
    () => days.map((day) => ({ day, events: onDay(placed, day) })).filter(({ events }) => events.length > 0),
    [placed, days],
  );
  return (
    <div className="calendar-list">
      {filled.map(({ day, events }) => (
        <section key={day} aria-label={dayWords(day)}>
          <h2>{day === current ? `Today · ${dayWords(day)}` : dayWords(day)}</h2>
          <ul>
            {events.map((each) => (
              <li key={each.event.id}>
                <button type="button" className={`calendar-list-event ${eventClass(each.event, colors)}`} onClick={() => onOpen(each.event)}>
                  <span className="calendar-list-time">{listTime(each, day)}</span>
                  <span className="calendar-dot" aria-hidden="true" />
                  <span className="calendar-list-title">
                    {each.event.title || "No title"}
                    {each.event.location && <span className="muted">{each.event.location}</span>}
                  </span>
                </button>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}

/** When an event is on a day of the list: its times, or all of a day it runs through. */
function listTime({ event, first, last }: Placed, day: string) {
  if (event.allDay || (first < day && day < last)) return "All day";
  const [start, end] = [new Date(event.start), new Date(event.end)];
  if (first === last) return timesWords(start, end);
  return day === first ? `From ${timeWords(start)}` : `Until ${timeWords(end)}`;
}
