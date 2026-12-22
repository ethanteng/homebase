import { api, ownApi } from "./api";
import type { LincConnection } from "./lincApi";

/** How big a widget is on Home: one square, two side by side, or four. */
export type WidgetSize = "small" | "medium" | "large";

/** A widget on somebody's Home (docs/home.md). There can be several of a kind. */
export interface PlacedWidget {
  /** What tells it from the others while the page is open. The host has only the order they're in. */
  id: string;
  kind: string;
  size: WidgetSize;
  /** The city its weather or its time is for, where one's been chosen. */
  place: Place | null;
  /** Which of their Ask Lincs it's for, by its id. It may have been disconnected since. */
  linc: string | null;
}

/** The most the host keeps. */
export const MOST = 60;

export interface Place {
  id: number;
  name: string;
  region: string | null;
  /** Its country, as two letters. */
  country: string;
  /** Whose time it keeps, by its IANA name. */
  zone: string;
}

export interface HomeWeather {
  /** Whether this Uncloud has its list of places, and so can say what the weather is in one. */
  available: boolean;
  /** What they've chosen to read it in, or null for what's usual where they are. */
  fahrenheit: boolean | null;
}

export interface HomeState {
  /** In order, or null until they've changed what's there to begin with. */
  widgets: PlacedWidget[] | null;
  weather: HomeWeather;
  /** The Ask Lincs they've connected, the first of them first. */
  linc: { connections: LincConnection[] };
}

/** Temperatures are in Celsius. Hours and days are the place's own. */
export interface Forecast {
  temperature: number;
  /** MET Norway's name for it, such as partlycloudy_day. */
  symbol: string | null;
  high: number;
  low: number;
  hours: { hour: number; temperature: number; symbol: string | null }[];
  days: { day: string; high: number; low: number; symbol: string | null }[];
}

/** An id no other has: its kind, and a number for all but the first of them. */
export function newId(kind: string, others: readonly { id: string }[]): string {
  for (let number = 1; ; number++) {
    const id = number === 1 ? kind : `${kind}-${number}`;
    if (!others.some((each) => each.id === id)) return id;
  }
}

/** What's there to begin with stands for whatever isn't said, so a host that says less doesn't take the page with it. */
export async function readHome(signal?: AbortSignal, account?: string): Promise<HomeState> {
  const { widgets, weather, linc } = await api<{ widgets?: Omit<PlacedWidget, "id">[] | null; weather?: HomeWeather; linc?: { connections?: LincConnection[] } }>("/home", { signal, headers: account ? { "X-Homebase-User": account } : undefined });
  const known: PlacedWidget[] = [];
  for (const { kind, size, place, linc } of widgets ?? []) known.push({ id: newId(kind, known), kind, size, place: place ?? null, linc: linc ?? null });
  return { widgets: widgets ? known : null, weather: weather ?? { available: false, fahrenheit: null }, linc: { connections: linc?.connections ?? [] } };
}

/** Sent as whoever arranged it, for the host to refuse if somebody else is signed in by then. */
export const arrangeHome = (widgets: readonly PlacedWidget[], account: string) =>
  ownApi<unknown>("/home", {
    method: "PUT",
    body: JSON.stringify({ supportsLincAccounts: true, widgets: widgets.map(({ kind, size, place, linc }) => ({ kind, size, place: place?.id ?? null, linc })) }),
    headers: { "X-Homebase-User": account },
  });

export const findPlaces = async (typed: string, signal?: AbortSignal) =>
  (await api<{ places: Place[] }>(`/home/places?${new URLSearchParams({ q: typed })}`, { signal })).places;

export const readWeatherIn = async (fahrenheit: boolean) =>
  (await ownApi<{ weather: HomeWeather }>("/home/weather", { method: "PUT", body: JSON.stringify({ fahrenheit }) })).weather;

export const readForecast = (place: number, signal?: AbortSignal) => api<Forecast>(`/home/weather?place=${place}`, { signal });
