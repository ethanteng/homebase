import { useId, useState } from "react";
import { Plus, X } from "lucide-react";
import { inDays, inMinutes, inUnits, LONGEST, MOST_REMINDERS, namedReminders, onDayBefore, reminderWords } from "./reminding";
import type { ReminderUnit } from "./reminding";

const pad = (count: number) => String(count).padStart(2, "0");

/** How long before, of somebody's own: so many minutes, hours, days or weeks, or for an all-day event days and a time. */
function OwnReminder({ minutes, allDay, of, onChange }: { minutes: number; allDay: boolean; of: string; onChange: (minutes: number) => void }) {
  const { days, time } = inDays(minutes);
  const said = allDay ? { amount: days, unit: "days" as ReminderUnit } : inUnits(minutes);
  // As it's typed, which can be nothing for a moment, and in the unit it was typed in: 60 minutes are still minutes.
  const [typed, setTyped] = useState(String(said.amount));
  const [unit, setUnit] = useState(said.unit);
  // What was said here last, and what it's been told it is. Told something else, because what was said couldn't be kept, it's
  // as it is, in the same render as whatever says so.
  const [mine, setMine] = useState(minutes);
  const [told, setTold] = useState(minutes);
  if (told !== minutes) {
    setTold(minutes);
    if (mine !== minutes) {
      setMine(minutes);
      setTyped(String(said.amount));
      setUnit(said.unit);
    }
  }
  const set = (amount: string, next: ReminderUnit, at = time) => {
    const number = Number(amount);
    const total = allDay ? onDayBefore(number, at) : inMinutes(number, next);
    if (amount === "" || !Number.isInteger(number) || number < 0 || total > LONGEST) return;
    setMine(total);
    onChange(total);
  };
  return (
    <div className="reminder-own">
      <input
        className="path-input"
        type="number"
        min={0}
        max={allDay ? LONGEST / inMinutes(1, "days") : LONGEST / inMinutes(1, unit)}
        step={1}
        inputMode="numeric"
        required
        aria-label={`How many${of}`}
        value={typed}
        onChange={(event) => {
          setTyped(event.target.value);
          set(event.target.value, unit);
        }}
      />
      {allDay ? (
        <>
          <span>days before, at</span>
          <input
            className="path-input"
            type="time"
            required
            aria-label={`At${of}`}
            value={`${pad(Math.floor(time / 60))}:${pad(time % 60)}`}
            onChange={(event) => event.target.value && set(typed, unit, Number(event.target.value.slice(0, 2)) * 60 + Number(event.target.value.slice(3, 5)))}
          />
        </>
      ) : (
        <>
          <select
            className="path-input"
            aria-label={`Minutes, hours, days or weeks${of}`}
            value={unit}
            onChange={(event) => {
              const next = event.target.value as ReminderUnit;
              // No more of them than there can be.
              const most = String(Math.min(Number(typed) || 1, LONGEST / inMinutes(1, next)));
              setUnit(next);
              setTyped(most);
              set(most, next);
            }}
          >
            {(["minutes", "hours", "days", "weeks"] as const).map((each) => (
              <option key={each}>{each}</option>
            ))}
          </select>
          <span>before</span>
        </>
      )}
    </div>
  );
}

/** How long before an event to be reminded of it: one with a name, none at all, or somebody's own, which opens under it. */
export function ReminderChoice({
  label,
  minutes,
  allDay = false,
  of = "",
  usual = false,
  onChange,
}: {
  /** What it's called, where nothing beside it says. */
  label?: string;
  /** Null for none. */
  minutes: number | null;
  allDay?: boolean;
  /** Which of several it is, for what's under it to say: " for reminder 2". */
  of?: string;
  /** Whether it's as new events usually are, when there's no saying here how that is. */
  usual?: boolean;
  onChange: (minutes: number | null) => void;
}) {
  const named = namedReminders(allDay);
  // Chosen, it's one of somebody's own though what it starts from has a name.
  const [chosen, setChosen] = useState(false);
  const own = minutes !== null && (chosen || !named.includes(minutes));
  return (
    <div className="calendar-after">
      <select
        className="path-input"
        aria-label={label}
        value={usual ? "usual" : own ? "own" : minutes === null ? "none" : String(minutes)}
        onChange={(event) => {
          const choice = event.target.value;
          setChosen(choice === "own");
          if (choice === "none") onChange(null);
          else if (choice !== "own") onChange(Number(choice));
          else if (minutes === null) onChange(named[allDay ? 1 : 3]);
        }}
      >
        {usual && <option value="usual">As usual</option>}
        <option value="none">None</option>
        {named.map((each) => (
          <option key={each} value={each}>
            {reminderWords(each, allDay)}
          </option>
        ))}
        <option value="own">Custom…</option>
      </select>
      {own && <OwnReminder minutes={minutes} allDay={allDay} of={of} onChange={onChange} />}
    </div>
  );
}

let made = 0;

/** An event's reminders: one, or several with a way to take each out. */
export function RemindersField({ reminders: said, allDay, onChange }: { reminders: readonly number[] | null; allDay: boolean; onChange: (reminders: number[]) => void }) {
  const reminders = said ?? [];
  const id = useId();
  // What each row is known by, so one taken out takes out what was said in it and leaves the others theirs.
  const rows: readonly (number | null)[] = reminders.length === 0 ? [null] : reminders;
  const [keys, setKeys] = useState(() => rows.map(() => ++made));
  const several = rows.length > 1;
  const change = (index: number, minutes: number | null) => {
    if (minutes === null && several) setKeys(keys.filter((_, at) => at !== index));
    onChange(rows.map((each, at) => (at === index ? minutes : each)).filter((each) => each !== null));
  };
  const another = () => {
    const wanted = allDay ? [1, 0, 2, 3] : [5, 4, 3, 2, 1, 0, 6];
    const named = namedReminders(allDay);
    const next = wanted.map((each) => named[each]).find((each) => !reminders.includes(each)) ?? named[0];
    setKeys([...keys, ++made]);
    onChange([...reminders, next]);
  };
  return (
    <div className="field reminder-fields" {...(several && { role: "group", "aria-labelledby": id })}>
      <span id={id}>{several ? "Reminders" : "Reminder"}</span>
      {rows.map((minutes, index) => (
        <div key={keys[index]} className="reminder-field">
          <ReminderChoice label={several ? `Reminder ${index + 1}` : "Reminder"} of={several ? ` for reminder ${index + 1}` : ""} usual={said === null} minutes={minutes} allDay={allDay} onChange={(next) => change(index, next)} />
          {several && (
            <button type="button" className="icon-button" aria-label={`Remove reminder ${index + 1}`} onClick={() => change(index, null)}>
              <X size={18} />
            </button>
          )}
        </div>
      ))}
      {reminders.length > 0 && reminders.length < MOST_REMINDERS && (
        <button type="button" className="link-button reminder-add" onClick={another}>
          <Plus size={16} aria-hidden="true" />
          Add another
        </button>
      )}
    </div>
  );
}
