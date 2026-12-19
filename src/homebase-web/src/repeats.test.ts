import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { chosenOver, past, readTime, startsTime, timeInputName, timeName, whenName } from "./days";
import { followDay, goesBy, kindOf, readRepeat, repeatOf, repeatShort, repeatWords, writeRepeat } from "./repeats";

/** How often a to-do comes back, in words and as it's chosen (docs/notes.md, Repeats). */

describe("a repeat", () => {
  it("is said in words", () => {
    expect(
      [
        null,
        "FREQ=DAILY",
        "FREQ=DAILY;INTERVAL=3",
        "FREQ=WEEKLY;BYDAY=WE",
        "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR",
        "FREQ=WEEKLY;INTERVAL=2;BYDAY=WE,FR",
        "FREQ=WEEKLY;BYDAY=SA,SU",
        "FREQ=MONTHLY;BYMONTHDAY=18",
        "FREQ=MONTHLY;INTERVAL=3;BYMONTHDAY=1",
        "FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=29",
        "FREQ=DAILY;UNTIL=20270316",
      ].map(repeatWords),
    ).toEqual([
      "Never", "Every day", "Every 3 days", "Every Wednesday", "Every weekday", "Every 2 weeks on Wed, Fri", "Every Sat, Sun",
      "Every month on the 18th", "Every 3 months on the 1st", "Every February 29", "Every day until Mar 16, 2027",
    ]);
    expect([1, 2, 3, 11, 12, 13, 21, 22, 23, 31].map((date) => repeatWords(`FREQ=MONTHLY;BYMONTHDAY=${date}`).slice(19))).toEqual([
      "1st", "2nd", "3rd", "11th", "12th", "13th", "21st", "22nd", "23rd", "31st",
    ]);
  });

  it("is how often alone beside its day", () => {
    expect(
      [
        "FREQ=DAILY", "FREQ=DAILY;INTERVAL=3", "FREQ=WEEKLY;BYDAY=WE", "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR", "FREQ=WEEKLY;BYDAY=MO,WE",
        "FREQ=WEEKLY;INTERVAL=2;BYDAY=WE,FR", "FREQ=MONTHLY;BYMONTHDAY=18", "FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=29", "FREQ=MONTHLY;BYMONTHDAY=18;UNTIL=20270316",
      ].map(repeatShort),
    ).toEqual(["Daily", "Every 3 days", "Weekly", "Weekdays", "Every Mon, Wed", "Every 2 weeks", "Monthly", "Yearly", "Monthly"]);
  });

  it("is one of those with a name for the day it's on, or a schedule of somebody's own", () => {
    const day = "2026-12-16";
    for (const kind of ["never", "day", "weekday", "week", "month", "year"] as const) expect(kindOf(repeatOf(kind, day), day)).toBe(kind);
    expect(repeatOf("week", day)).toBe("FREQ=WEEKLY;BYDAY=WE");
    expect(repeatOf("year", day)).toBe("FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=16");
    expect(kindOf("FREQ=WEEKLY;BYDAY=TH", day)).toBe("custom");
    expect(kindOf("FREQ=WEEKLY;INTERVAL=2;BYDAY=WE", day)).toBe("custom");
  });

  it("is written one way, with weeks from Monday, and anything else isn't one", () => {
    expect(writeRepeat({ ...readRepeat("FREQ=WEEKLY;BYDAY=WE")!, days: [0, 5, 1] })).toBe("FREQ=WEEKLY;BYDAY=MO,FR,SU");
    for (const wrong of ["", "FREQ=HOURLY", "FREQ=WEEKLY", "FREQ=WEEKLY;BYDAY=XX", "FREQ=DAILY;BYDAY=MO", "FREQ=MONTHLY"]) expect(readRepeat(wrong)).toBeNull();
  });

  it("goes by the new day where it went by the old one", () => {
    expect(followDay("FREQ=WEEKLY;BYDAY=WE", "2026-12-16", "2026-12-18")).toBe("FREQ=WEEKLY;BYDAY=FR");
    expect(followDay("FREQ=MONTHLY;INTERVAL=2;BYMONTHDAY=16;UNTIL=20271231", "2026-12-16", "2026-12-18")).toBe("FREQ=MONTHLY;INTERVAL=2;BYMONTHDAY=18;UNTIL=20271231");
    expect(followDay("FREQ=WEEKLY;BYDAY=WE,FR", "2026-12-16", "2026-12-17")).toBe("FREQ=WEEKLY;BYDAY=WE,FR");
    expect(followDay("FREQ=DAILY", "2026-12-16", "2026-12-18")).toBe("FREQ=DAILY");
    expect(followDay(null, "2026-12-16", "2026-12-18")).toBeNull();
  });

  it("goes by a day when nothing else says which it's on", () => {
    const by = (text: string | null) => goesBy(text, "2026-12-23");
    expect(["FREQ=DAILY;INTERVAL=3", "FREQ=WEEKLY;BYDAY=WE", "FREQ=MONTHLY;BYMONTHDAY=23", "FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=23"].map(by)).toEqual(Array(4).fill(true));
    expect(["FREQ=WEEKLY;BYDAY=MO", "FREQ=WEEKLY;BYDAY=MO,WE", "FREQ=MONTHLY;BYMONTHDAY=31", null].map(by)).toEqual(Array(4).fill(false));
  });

  it("has whose turn it is from where its day and it were chosen", () => {
    const monthly = "FREQ=MONTHLY;BYMONTHDAY=23";
    const was = { day: "2026-12-23", time: null, repeat: monthly, turn: null };
    const moved = { ...was, day: "2026-12-21", turn: "2026-12-23" };
    expect(chosenOver(was, was, moved)).toEqual(moved);
    // Moved somewhere else while only its time was being chosen.
    expect(chosenOver(moved, was, { ...was, time: "09:00" })).toEqual({ ...moved, time: "09:00" });
    // There's none for what no longer repeats, or is on that day anyway.
    expect(chosenOver({ ...was, repeat: null }, was, moved)).toEqual({ ...moved, repeat: null, turn: null });
    expect(chosenOver(moved, moved, { ...moved, day: "2026-12-23" }).turn).toBeNull();
  });
});

describe("a time", () => {
  beforeEach(() => void vi.useFakeTimers({ now: new Date(2026, 11, 16, 12) }));
  afterEach(() => void vi.useRealTimers());

  it("is as short as it can be said", () => {
    expect(["00:00", "09:00", "09:30", "12:00", "19:05"].map(timeName)).toEqual(["12 AM", "9 AM", "9:30 AM", "12 PM", "7:05 PM"]);
    expect(whenName("2026-12-18", "15:00")).toBe("Friday, 3 PM");
    expect(whenName("2026-12-18", null)).toBe("Friday");
  });

  it("is read however it's typed", () => {
    const read = (those: string[]) => those.map(readTime);
    expect(read(["10:15", "10:15 AM", "1015", "10.15am", "10h15"])).toEqual(Array(5).fill("10:15"));
    expect(read(["3:10 PM", "310p", "3:10 p.m.", "15:10", "1510"])).toEqual(Array(5).fill("15:10"));
    expect(read(["noon", "12", "12pm", "Midnight", "12a", "0:00", "00:05", "130"])).toEqual(["12:00", "12:00", "12:00", "00:00", "00:00", "00:00", "00:05", "13:30"]);
    // With nothing to say which half of the day it's in, it's when somebody is likely to be up.
    expect(read(["1", "6", "7", "11", "06:00", "6am"])).toEqual(["13:00", "18:00", "07:00", "11:00", "06:00", "06:00"]);
    expect(read(["", "25", "3:75", "13pm", "0am", "10:1", "12345", "banana", "-3"])).toEqual(Array(9).fill(null));
    // What's shown in the field is read as what it was.
    for (const time of ["00:00", "05:07", "09:00", "12:00", "15:40", "23:59"]) expect(readTime(timeInputName(time))).toBe(time);
  });

  it("is the hour that's typed, where the clock has no halves", () => {
    // The clock that's made up has an Intl of its own.
    vi.useRealTimers();
    const clock = vi.spyOn(Intl.DateTimeFormat.prototype, "resolvedOptions").mockReturnValue({ hour12: false } as Intl.ResolvedDateTimeFormatOptions);
    expect(["3", "3:10", "15", "3pm"].map(readTime)).toEqual(["03:00", "03:10", "15:00", "15:00"]);
    expect(["00:00", "03:10", "15:40"].map(timeInputName)).toEqual(["00:00", "03:10", "15:40"]);
    clock.mockRestore();
  });

  it("isn't wrong before it's all there", () => {
    const unfinished = ["", "10:", "10.", "10h", "10:1", "n", "noo", "mid"];
    expect(unfinished.map(readTime)).toEqual(Array(unfinished.length).fill(null));
    expect(unfinished.map(startsTime)).toEqual(Array(unfinished.length).fill(true));
    expect(["10:pm", "10.h", "PM", "Today", "To-dos"].map(readTime)).toEqual(Array(5).fill(null));
    expect(["25:", "10:7", "banana", "10:15x"].map(startsTime)).toEqual(Array(4).fill(false));
  });

  it("has gone by when it has", () => {
    const at = (day: string | null, time: string | null) => past({ day, time, repeat: null, turn: null });
    expect([at("2026-12-15", "23:00"), at("2026-12-16", "11:30"), at("2026-12-16", "12:30"), at("2026-12-16", null), at("2026-12-17", "08:00"), at(null, null)]).toEqual([
      true, true, false, false, false, false,
    ]);
  });
});
