import { useEffect, useMemo, useState, useSyncExternalStore } from "react";
import type { ComponentType, ReactNode } from "react";
import {
  ArrowLeftRight, CalendarDays, ChartPie, Clock, Cloud, CloudDrizzle, CloudFog, CloudHail, CloudLightning, CloudMoon, CloudRain,
  CloudSnow, CloudSun, Landmark, ListTodo, Mail, MapPin, MessagesSquare, Moon, Sun, TrendingUp,
} from "lucide-react";
import type { LucideIcon } from "lucide-react";
import { api } from "./api";
import { calendarMark, scheduleBetween } from "./calendarApi";
import type { CalendarEvent, CalendarGroup } from "./calendarApi";
import { addDays, onDay, place, timeWords, today, zoneHere } from "./calendarTime";
import type { Placed } from "./calendarTime";
import { conversationTitle, initialOf, personHue } from "./chatApi";
import type { ChatMessage, ChatOverview } from "./chatApi";
import { mentionsAsNames } from "./chatText";
import { dayName, overdue, timeName } from "./days";
import { readForecast } from "./homeApi";
import type { Forecast, HomeWeather, Place, WidgetSize } from "./homeApi";
import { AccountsWidget, LincMark, LincWidget, NetWorthWidget, TransactionsWidget } from "./HomeLinc";
import { Mark as OpenClawMark, OpenClawWidget } from "./HomeOpenClaw";
import { CANT, MINUTE, useRead } from "./homeRead";
import type { LincConnection } from "./lincApi";
import { shortDate, unreadConversations } from "./mailApi";
import type { MailConversationSummary } from "./mailApi";
import { canChange } from "./todosApi";
import { todoStore, under } from "./todoStore";

/** What widgets show, and where they lead: Home's own, handed to each. */
export interface HomeFacts {
  userId: string;
  /** Conversations in the inboxes with something unread, as Mail in the sidebar has it. */
  mailUnread: number | null;
  /** Each goes up when there may be something new to read. */
  mailChanged: number;
  chatChanged: number;
  weather: HomeWeather;
  /** The Ask Lincs they've connected. */
  lincs: readonly LincConnection[];
  /** Goes up when one of those is connected, disconnected or given another key. */
  lincChanged: number;
  onSignedOut: () => void;
  onOpenTodos: () => void;
  onOpenCalendar: (event: CalendarEvent | null) => void;
  onOpenMail: (conversation: number | null) => void;
  onOpenChat: (conversation: string | null) => void;
}

export interface WidgetProps {
  size: WidgetSize;
  /** The city it's for, where one's been chosen. */
  place: Place | null;
  /** Which of their Ask Lincs it's for. */
  linc: string | null;
  facts: HomeFacts;
  onChoosePlace: () => void;
  /** Chooses an Ask Linc for it, or connects one: again, where it's the one it's for that needs another key. */
  onChooseLinc: (again: boolean) => void;
}

/** Where widgets are from, in the order they're offered at the side. */
export const GROUPS = [
  { id: "time", name: "Time and weather", mark: <Clock size={20} aria-hidden="true" /> },
  { id: "uncloud", name: "Uncloud", mark: <Cloud size={20} aria-hidden="true" /> },
  { id: "linc", name: "Ask Linc", mark: <LincMark /> },
  { id: "openclaw", name: "OpenClaw", mark: <OpenClawMark /> },
] as const satisfies readonly { id: string; name: string; mark: ReactNode }[];

/** A kind of widget: Uncloud's own, for now (docs/home.md, Widgets). */
export interface Widget {
  kind: string;
  name: string;
  group: (typeof GROUPS)[number]["id"];
  /** What it's called at the side, where its own name is its group's. */
  offeredAs?: string;
  /** What stands for it at the side while there's nothing in it to show. */
  Icon?: LucideIcon;
  /** The sizes it comes in, the one it's added at first. */
  sizes: readonly WidgetSize[];
  /** What somebody has to have for it to be any use to them. */
  needs?: "mail" | "calendar" | "chat" | "weather";
  /** Whether it can be for a city, or has nothing to show until it is. */
  place?: "can" | "must";
  /** Whether it's for one of their Ask Lincs, and has nothing to show until that's connected. */
  linc?: boolean;
  Show: ComponentType<WidgetProps>;
}

/** The time, again each time so much of it has gone by. */
function useNow(every: number) {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    let timer = 0;
    const wait = () => {
      timer = window.setTimeout(() => {
        setNow(new Date());
        wait();
      }, every - (Date.now() % every));
    };
    wait();
    // A computer that slept has the time it is now as soon as it's looked at.
    const back = () => {
      if (!document.hidden) setNow(new Date());
    };
    document.addEventListener("visibilitychange", back);
    return () => {
      window.clearTimeout(timer);
      document.removeEventListener("visibilitychange", back);
    };
  }, [every]);
  return now;
}

/** A widget that lists things: its name, which opens the page they're from, how many there are, and the first of them. */
function Listed({
  Icon,
  name,
  count,
  size,
  empty,
  more = 0,
  onOpen,
  children,
}: {
  Icon: LucideIcon;
  name: string;
  count?: number | null;
  size: WidgetSize;
  /** What to say in place of a list with nothing in it, or null while there's a list or it isn't known yet. */
  empty: string | null;
  /** How many there are that don't fit. */
  more?: number;
  onOpen: () => void;
  children: ReactNode;
}) {
  return (
    <div className={`home-card home-listed ${size}`}>
      <h2>
        <button type="button" onClick={onOpen}>
          <Icon size={18} aria-hidden="true" />
          {name}
          {!!count && <span className="nav-count">{count > 99 ? "99+" : count}</span>}
          {more > 0 && <span className="home-more">{more} more</span>}
        </button>
      </h2>
      {empty === null ? <ul>{children}</ul> : <p className="home-empty">{empty}</p>}
    </div>
  );
}

function DateWidget() {
  const now = useNow(MINUTE);
  const said = (options: Intl.DateTimeFormatOptions) => now.toLocaleDateString(undefined, options);
  return (
    <div className="home-card home-date">
      <span className="home-weekday">{said({ weekday: "long" })}</span>
      <span className="home-day">{now.getDate()}</span>
      <span>{said({ month: "long" })}</span>
    </div>
  );
}

/** The time on the clocks of a city, as a date here with that time, and which day it is there if it isn't today. */
export function timeIn(zone: string, now: Date): { time: Date; day: "Yesterday" | "Tomorrow" | null } | null {
  let parts: Record<string, number>;
  try {
    const said = new Intl.DateTimeFormat("en-US", {
      timeZone: zone, hourCycle: "h23", year: "numeric", month: "numeric", day: "numeric", hour: "numeric", minute: "numeric", second: "numeric",
    }).formatToParts(now);
    parts = Object.fromEntries(said.map((part) => [part.type, Number(part.value)]));
  } catch {
    // A zone newer than this browser.
    return null;
  }
  const there = Date.UTC(parts.year, parts.month - 1, parts.day);
  const here = Date.UTC(now.getFullYear(), now.getMonth(), now.getDate());
  return {
    // A day the clocks don't change here, so that every hour there is one here too.
    time: new Date(2026, 0, 1, parts.hour, parts.minute, parts.second),
    day: there < here ? "Yesterday" : there > here ? "Tomorrow" : null,
  };
}

/** Under a clock that's for a city: which, and the day there when it's another. */
function ClockPlace({ place, day }: { place: Place; day: string | null }) {
  return (
    <div className="home-clock-place">
      <strong>{place.name}</strong>
      {day && <span>{day}</span>}
    </div>
  );
}

const TICKS = Array.from({ length: 12 }, (_, index) => index);

const UnknownTime = ({ place }: { place: Place }) => (
  <div className="home-card home-clock unknown">
    <ClockPlace place={place} day="This browser doesn’t know the time there." />
  </div>
);

function ClockWidget({ place }: WidgetProps) {
  const here = useNow(1000);
  const there = place && timeIn(place.zone, here);
  if (place && !there) return <UnknownTime place={place} />;
  const now = there ? there.time : here;
  const seconds = now.getSeconds();
  const minutes = now.getMinutes() + seconds / 60;
  const hand = (degrees: number, length: number, className: string) => (
    <line x1="69" y1="69" x2="69" y2={69 - length} transform={`rotate(${degrees} 69 69)`} className={className} />
  );
  return (
    <div className={`home-card home-clock${place ? " placed" : ""}`}>
      <svg viewBox="0 0 138 138" role="img" aria-label={timeWords(now)}>
        <circle cx="69" cy="69" r="67" className="face" />
        {TICKS.map((tick) => (
          <line
            key={tick}
            x1="69" y1={tick % 3 === 0 ? 7 : 9} x2="69" y2={tick % 3 === 0 ? 20 : 15}
            transform={`rotate(${tick * 30} 69 69)`}
            className={tick % 3 === 0 ? "quarter" : "tick"}
          />
        ))}
        {hand((now.getHours() % 12) * 30 + minutes / 2, 32, "hour")}
        {hand(minutes * 6, 50, "minute")}
        {hand(seconds * 6, 52, "second")}
        <circle cx="69" cy="69" r="4" className="pin" />
      </svg>
      {place && <ClockPlace place={place} day={there!.day} />}
    </div>
  );
}

function DigitalWidget({ place }: WidgetProps) {
  const here = useNow(MINUTE);
  const there = place && timeIn(place.zone, here);
  if (place && !there) return <UnknownTime place={place} />;
  const now = there ? there.time : here;
  const parts = new Intl.DateTimeFormat(undefined, { hour: "numeric", minute: "2-digit" }).formatToParts(now);
  const half = parts.find((part) => part.type === "dayPeriod")?.value;
  const time = parts.filter((part) => part.type !== "dayPeriod").map((part) => part.value).join("").trim();
  return (
    <div className="home-card home-digital">
      <span>
        {time}
        {half && <small> {half}</small>}
      </span>
      {place && <ClockPlace place={place} day={there!.day} />}
    </div>
  );
}

/** MET Norway's names for the weather (docs/home.md, Weather), as a picture and in words. */
export function weatherLook(symbol: string | null): { Icon: LucideIcon; words: string } {
  const name = symbol ?? "";
  const night = name.endsWith("_night");
  const [what] = name.split("_");
  const amount = what.startsWith("light") ? "Light " : what.startsWith("heavy") ? "Heavy " : "";
  const kind = (words: string) => (amount ? amount + words.toLowerCase() : words);
  const showers = what.includes("showers") ? " showers" : "";
  if (what.includes("thunder")) return { Icon: CloudLightning, words: "Thunderstorms" };
  if (what.includes("sleet")) return { Icon: CloudHail, words: kind(`Sleet${showers}`) };
  if (what.includes("snow")) return { Icon: CloudSnow, words: kind(`Snow${showers}`) };
  if (what.includes("rain")) return { Icon: amount === "Light " ? CloudDrizzle : CloudRain, words: kind(showers ? "Rain showers" : "Rain") };
  if (what === "fog") return { Icon: CloudFog, words: "Fog" };
  if (what === "clearsky") return { Icon: night ? Moon : Sun, words: night ? "Clear" : "Sunny" };
  if (what === "fair") return { Icon: night ? CloudMoon : CloudSun, words: night ? "Mostly clear" : "Mostly sunny" };
  if (what === "partlycloudy") return { Icon: night ? CloudMoon : CloudSun, words: "Partly cloudy" };
  return { Icon: Cloud, words: what === "cloudy" ? "Cloudy" : "" };
}

/** Where the weather's usually said in Fahrenheit. */
const FAHRENHEIT = new Set(["US", "BS", "BZ", "KY", "PW", "FM", "MH", "LR"]);

export function inFahrenheit(chosen: boolean | null, language = navigator.language) {
  if (chosen !== null) return chosen;
  try {
    return FAHRENHEIT.has(new Intl.Locale(language).maximize().region ?? "");
  } catch {
    return false;
  }
}

function WeatherWidget({ size, place, facts, onChoosePlace }: WidgetProps) {
  const { answer, failed } = useRead<{ place: number; forecast: Forecast } | null>(
    async (signal) => (place ? { place: place.id, forecast: await readForecast(place.id, signal) } : null),
    place?.id, 10 * MINUTE, facts.onSignedOut,
  );
  if (!place)
    return (
      <div className={`home-card home-weather ${size} unset`}>
        <button type="button" className="home-choose" onClick={onChoosePlace}>
          <MapPin size={18} aria-hidden="true" />
          Choose a place
        </button>
      </div>
    );
  // The last place's isn't this one's.
  const forecast = answer?.place === place.id ? answer.forecast : null;
  const warm = inFahrenheit(facts.weather.fahrenheit);
  const degrees = (celsius: number) => `${Math.round(warm ? (celsius * 9) / 5 + 32 : celsius) || 0}°`;
  const head = (
    <h2>
      <span>{place.name}</span>
      <a href="https://www.met.no/en" target="_blank" rel="noreferrer" title="Data from MET Norway">MET Norway</a>
    </h2>
  );
  if (!forecast)
    return (
      <div className={`home-card home-weather ${size}`}>
        {head}
        {failed && <p>{CANT}</p>}
      </div>
    );
  const now = weatherLook(forecast.symbol);
  const words = (
    <div className="home-weather-words">
      <span>{now.words}</span>
      <span>High {degrees(forecast.high)} · Low {degrees(forecast.low)}</span>
    </div>
  );
  const hourName = (hour: number) => new Date(2026, 0, 1, hour).toLocaleTimeString(undefined, { hour: "numeric" });
  return (
    <div className={`home-card home-weather ${size}`}>
      {head}
      <div className="home-weather-now">
        <div className="home-weather-temperature">
          <strong>{degrees(forecast.temperature)}</strong>
          <now.Icon size={40} aria-hidden="true" />
        </div>
        {words}
      </div>
      {size !== "small" && (
        <ol className="home-weather-hours">
          {forecast.hours.slice(0, size === "large" ? 5 : 4).map((each) => {
            const { Icon, words: what } = weatherLook(each.symbol);
            return (
              <li key={each.hour}>
                <span>{hourName(each.hour)}</span>
                <Icon size={24} role="img" aria-label={what} />
                <strong>{degrees(each.temperature)}</strong>
              </li>
            );
          })}
        </ol>
      )}
      {size === "large" && (
        <ol className="home-weather-days">
          {forecast.days.slice(0, 4).map((each) => {
            const { Icon, words: what } = weatherLook(each.symbol);
            return (
              <li key={each.day}>
                <span>{new Date(`${each.day}T12:00:00`).toLocaleDateString(undefined, { weekday: "short" })}</span>
                <Icon size={22} role="img" aria-label={what} />
                <span><strong>{degrees(each.high)}</strong> {degrees(each.low)}</span>
              </li>
            );
          })}
        </ol>
      )}
    </div>
  );
}

/** What's to be done today, late ones too, as To-dos has them: ticked here is ticked there. */
function TodosWidget({ size, facts }: WidgetProps) {
  const store = useMemo(() => todoStore(facts.userId), [facts.userId]);
  store.onSignedOut = facts.onSignedOut;
  useSyncExternalStore(store.subscribe, () => store.version);
  useNow(MINUTE);
  useEffect(() => {
    const look = () => {
      if (!document.hidden) void store.load();
    };
    look();
    const timer = window.setInterval(look, 20_000);
    window.addEventListener("focus", look);
    return () => {
      window.clearInterval(timer);
      window.removeEventListener("focus", look);
      store.tidy();
    };
  }, [store]);
  const now = today();
  const fixed = new Set(store.lists.filter((list) => !canChange(list)).map((list) => list.path));
  // One that's just been ticked stays where it was, for changing one's mind.
  const due = (store.rows ?? []).filter((row) => row.day !== null && under(row.day, now) === now && (!row.done || row.justDone));
  const shown = due.slice(0, size === "large" ? 6 : 3);
  return (
    <Listed
      Icon={ListTodo}
      name="To-dos today"
      size={size}
      more={due.length - shown.length}
      empty={due.length > 0 ? null : store.rows ? "Nothing due today" : store.error ? CANT : ""}
      onOpen={facts.onOpenTodos}
    >
      {shown.map((row) => {
        const late = overdue(row.day!, now);
        return (
          <li key={row.key} className={`home-todo${row.done ? " done" : ""}`}>
            <label>
              <input
                type="checkbox"
                checked={row.done}
                disabled={!!row.adding || !!row.detached || fixed.has(row.path)}
                onChange={(event) => store.change(row.key, { done: event.target.checked })}
              />
              <span className="home-words">{row.text}</span>
            </label>
            {(late || row.time) && <span className={`home-when${late ? " late" : ""}`}>{late ? dayName(row.day!, now) : timeName(row.time!)}</span>}
          </li>
        );
      })}
    </Listed>
  );
}

/** What's on today that isn't over yet, from every calendar that's shown. */
function EventsWidget({ size, facts }: WidgetProps) {
  const now = useNow(MINUTE);
  const day = today();
  const { answer, failed } = useRead<{ day: string; placed: Placed[]; colors: Map<number, string> }>(
    async (signal) => {
      const [groups, schedule] = await Promise.all([
        api<CalendarGroup[]>("/calendar/calendars", { signal }),
        scheduleBetween(day, addDays(day, 1), zoneHere(), signal),
      ]);
      const colors = new Map(groups.flatMap((group) => group.calendars.filter((each) => each.shown).map((each) => [each.id, each.color] as const)));
      const placed = onDay(schedule.events.filter((event) => colors.has(event.calendar) && event.answer !== "declined").map(place), day);
      return { day, placed, colors };
    },
    day, MINUTE, facts.onSignedOut,
  );
  // Yesterday's aren't today's.
  const all = answer?.day === day ? answer.placed : null;
  const left = (all ?? []).filter(({ event }) => event.allDay || new Date(event.end) > now);
  const shown = left.slice(0, size === "large" ? 6 : 3);
  const when = ({ event, whole, first }: Placed) => {
    if (whole) return "All day";
    const start = new Date(event.start);
    return start <= now ? "Now" : first === day ? timeWords(start) : "";
  };
  return (
    <Listed
      Icon={CalendarDays}
      name="Events today"
      size={size}
      more={left.length - shown.length}
      empty={left.length > 0 ? null : all ? (all.length > 0 ? "Nothing more today" : "Nothing on today") : failed ? CANT : ""}
      onOpen={() => facts.onOpenCalendar(null)}
    >
      {shown.map((placed) => {
        const said = when(placed);
        return (
          <li key={placed.event.id}>
            <button type="button" className="home-event" onClick={() => facts.onOpenCalendar(placed.event)}>
              <span className={`account-mark m${calendarMark(answer!.colors.get(placed.event.calendar) ?? "")}`} aria-hidden="true" />
              <span className="home-words">{placed.event.title || "(No title)"}</span>
              <span className={`home-when${said === "Now" ? " now" : ""}`}>{said}</span>
            </button>
          </li>
        );
      })}
    </Listed>
  );
}

function MailWidget({ size, facts }: WidgetProps) {
  const most = size === "large" ? 4 : 2;
  const { answer, failed } = useRead<MailConversationSummary[]>(
    (signal) => unreadConversations(most, signal),
    `${facts.mailChanged} ${facts.mailUnread} ${most}`, 5 * MINUTE, facts.onSignedOut,
  );
  const none = answer?.length === 0;
  return (
    <Listed
      Icon={Mail}
      name="New mail"
      count={failed ? null : none ? 0 : facts.mailUnread}
      size={size}
      empty={answer ? (none ? "No new mail" : null) : failed ? CANT : ""}
      onOpen={() => facts.onOpenMail(null)}
    >
      {(answer ?? []).slice(0, most).map((each) => (
        <li key={each.id}>
          <button type="button" className="home-message" onClick={() => facts.onOpenMail(each.id)}>
            <span className="home-who">{each.from.join(", ") || "Unknown sender"}</span>
            <span className="home-when">{shortDate(each.latest)}</span>
            <span className="home-words">{each.subject || "(No subject)"}</span>
          </button>
        </li>
      ))}
    </Listed>
  );
}

interface NewMessages {
  id: string;
  title: string;
  said: string;
  at: string | null;
}

/** Conversations with something new in them, the newest first, each with the last that was said. */
async function newMessages(most: number, signal: AbortSignal): Promise<{ count: number; shown: NewMessages[] }> {
  const overview = await api<ChatOverview>("/chat", { signal });
  const people = new Map(overview.people.map((person) => [person.id, person]));
  const fresh = overview.conversations
    .filter((conversation) => conversation.unread > 0 && !conversation.closed && !conversation.archived)
    .sort((one, other) => (other.lastMessageAt ?? "").localeCompare(one.lastMessageAt ?? ""));
  const shown = await Promise.all(
    fresh.slice(0, most).map(async (conversation): Promise<NewMessages> => {
      const page = await api<{ messages: ChatMessage[] }>(`/chat/conversations/${conversation.id}/messages?limit=1`, { signal });
      const last = page.messages.at(-1);
      let said = "";
      if (last) {
        const text = mentionsAsNames(last.body, Object.fromEntries(people)).text.replace(/\*\*|`/g, "").replace(/\s+/g, " ").trim();
        said = last.deleted ? "Deleted a message" : text || (last.gif ? "Sent a GIF" : last.attachments.length > 0 ? "Sent a file" : "");
        const who = last.author === overview.me.id ? "You" : (people.get(last.author)?.name ?? "Somebody");
        // Between two people, who said it is who it's with.
        if (conversation.kind === "channel" || conversation.people.length > 2 || who === "You") said = `${who}: ${said}`;
      }
      return {
        id: conversation.id,
        title: conversationTitle(conversation, overview.me.id, people),
        said,
        at: conversation.lastMessageAt,
      };
    }),
  );
  return { count: fresh.reduce((total, conversation) => total + conversation.unread, 0), shown };
}

function ChatWidget({ size, facts }: WidgetProps) {
  const most = size === "large" ? 4 : 2;
  const { answer, failed } = useRead(
    (signal) => newMessages(most, signal), `${facts.chatChanged} ${most}`, 5 * MINUTE, facts.onSignedOut,
  );
  return (
    <Listed
      Icon={MessagesSquare}
      name="New messages"
      count={answer?.count}
      size={size}
      empty={answer ? (answer.shown.length === 0 ? "No new messages" : null) : failed ? CANT : ""}
      onOpen={() => facts.onOpenChat(null)}
    >
      {(answer?.shown ?? []).slice(0, most).map((each) => (
        <li key={each.id}>
          <button type="button" className="home-message with-face" onClick={() => facts.onOpenChat(each.id)}>
            <span className={`chat-avatar h${personHue(each.id)}`} aria-hidden="true">{initialOf(each.title)}</span>
            <span className="home-who">{each.title}</span>
            <span className="home-when">{each.at && shortDate(each.at)}</span>
            <span className="home-words">{each.said}</span>
          </button>
        </li>
      ))}
    </Listed>
  );
}

/** Every widget there is, in the order they're offered. */
export const WIDGETS: readonly Widget[] = [
  { kind: "date", name: "Date", group: "time", sizes: ["small"], Show: DateWidget },
  { kind: "clock", name: "Clock", group: "time", sizes: ["small"], place: "can", Show: ClockWidget },
  { kind: "digital", name: "Digital clock", group: "time", sizes: ["small"], place: "can", Show: DigitalWidget },
  { kind: "weather", name: "Weather", group: "time", sizes: ["medium", "small", "large"], needs: "weather", place: "must", Show: WeatherWidget },
  { kind: "todos", name: "To-dos today", group: "uncloud", sizes: ["medium", "large"], Show: TodosWidget },
  { kind: "events", name: "Events today", group: "uncloud", sizes: ["medium", "large"], needs: "calendar", Show: EventsWidget },
  { kind: "mail", name: "New mail", group: "uncloud", sizes: ["medium", "large"], needs: "mail", Show: MailWidget },
  { kind: "chat", name: "New messages", group: "uncloud", sizes: ["medium", "large"], needs: "chat", Show: ChatWidget },
  { kind: "linc", name: "Ask Linc", group: "linc", offeredAs: "Overview", Icon: ChartPie, sizes: ["large"], linc: true, Show: LincWidget },
  { kind: "linc-net-worth", name: "Net worth", group: "linc", Icon: TrendingUp, sizes: ["medium", "small"], linc: true, Show: NetWorthWidget },
  { kind: "linc-accounts", name: "Accounts", group: "linc", Icon: Landmark, sizes: ["large", "medium"], linc: true, Show: AccountsWidget },
  { kind: "linc-transactions", name: "Transactions", group: "linc", Icon: ArrowLeftRight, sizes: ["large", "medium"], linc: true, Show: TransactionsWidget },
  { kind: "openclaw", name: "OpenClaw", group: "openclaw", offeredAs: "Chat", sizes: ["large", "medium"], Show: OpenClawWidget },
];
