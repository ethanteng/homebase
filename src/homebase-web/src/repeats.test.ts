import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { past, timeName, whenName } from "./days";
import { followDay, kindOf, readRepeat, repeatOf, repeatWords, writeRepeat } from "./repeats";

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
});

describe("a time", () => {
  beforeEach(() => void vi.useFakeTimers({ now: new Date(2026, 11, 16, 12) }));
  afterEach(() => void vi.useRealTimers());

  it("is as short as it can be said", () => {
    expect(["00:00", "09:00", "09:30", "12:00", "19:05"].map(timeName)).toEqual(["12 AM", "9 AM", "9:30 AM", "12 PM", "7:05 PM"]);
    expect(whenName("2026-12-18", "15:00")).toBe("Friday, 3 PM");
    expect(whenName("2026-12-18", null)).toBe("Friday");
  });

  it("has gone by when it has", () => {
    const at = (day: string | null, time: string | null) => past({ day, time, repeat: null });
    expect([at("2026-12-15", "23:00"), at("2026-12-16", "11:30"), at("2026-12-16", "12:30"), at("2026-12-16", null), at("2026-12-17", "08:00"), at(null, null)]).toEqual([
      true, true, false, false, false, false,
    ]);
  });
});
