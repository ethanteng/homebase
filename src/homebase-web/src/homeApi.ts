import { api, ownApi } from "./api";

/** How big a widget is on Home: one square, two side by side, or four. */
export type WidgetSize = "small" | "medium" | "large";

/** A widget on somebody's Home, by its kind: there's one of each at most (docs/home.md). */
export interface PlacedWidget {
  kind: string;
  size: WidgetSize;
}

export interface WeatherPlace {
  id: number;
  name: string;
  region: string | null;
  /** Its country, as two letters. */
  country: string;
}

export interface HomeWeather {
  /** Whether this Uncloud can say what the weather is anywhere. */
  available: boolean;
  place: WeatherPlace | null;
  /** What they've chosen to read it in, or null for what's usual where they are. */
  fahrenheit: boolean | null;
}

export interface HomeState {
  /** In order, or null until they've changed what's there to begin with. */
  widgets: PlacedWidget[] | null;
  weather: HomeWeather;
}

/** Temperatures are in Celsius. Hours and days are the place's own. */
export interface Forecast {
  /** The place actually used by the host for this forecast. */
  place: WeatherPlace;
  temperature: number;
  /** MET Norway's name for it, such as partlycloudy_day. */
  symbol: string | null;
  high: number;
  low: number;
  hours: { hour: number; temperature: number; symbol: string | null }[];
  days: { day: string; high: number; low: number; symbol: string | null }[];
}

/** What's there to begin with stands for whatever isn't said, so a host that says less doesn't take the page with it. */
export const readHome = async (signal?: AbortSignal): Promise<HomeState> => ({
  widgets: null,
  weather: { available: false, place: null, fahrenheit: null },
  ...(await api<Partial<HomeState>>("/home", { signal })),
});

/** Sent as whoever arranged it, for the host to refuse if somebody else is signed in by then. */
export const arrangeHome = (widgets: readonly PlacedWidget[], account: string) =>
  ownApi<HomeState>("/home", { method: "PUT", body: JSON.stringify({ widgets }), headers: { "X-Homebase-User": account } });

export const findPlaces = async (typed: string, signal?: AbortSignal) =>
  (await api<{ places: WeatherPlace[] }>(`/home/places?${new URLSearchParams({ q: typed })}`, { signal })).places;

export const chooseWeather = (choice: { place?: number; fahrenheit?: boolean }) =>
  ownApi<HomeState>("/home/weather", { method: "PUT", body: JSON.stringify(choice) });

export async function readForecast(signal?: AbortSignal): Promise<Forecast> {
  const forecast = await api<Forecast>("/home/weather", { signal });
  // A forecast without a place can't safely be attributed to the browser's last choice.
  if (!forecast.place) throw new Error("The weather’s place couldn’t be read.");
  return forecast;
}
