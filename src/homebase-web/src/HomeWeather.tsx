import { useEffect, useId, useRef, useState } from "react";
import { SignedOutError } from "./api";
import { chooseWeather, findPlaces } from "./homeApi";
import type { HomeWeather, WeatherPlace } from "./homeApi";
import { inFahrenheit } from "./HomeWidgets";
import Sheet from "./Sheet";

const countryName = (code: string) => {
  try {
    return new Intl.DisplayNames(undefined, { type: "region" }).of(code) ?? code;
  } catch {
    return code;
  }
};

/** Where the weather on Home is for, and what it's read in (docs/home.md, Weather). */
export default function HomeWeatherSheet({
  open,
  weather,
  onChosen,
  onClose,
  onSignedOut,
}: {
  open: boolean;
  weather: HomeWeather;
  onChosen: (weather: HomeWeather) => void;
  onClose: () => void;
  onSignedOut: () => void;
}) {
  const id = useId();
  const [typed, setTyped] = useState("");
  const [found, setFound] = useState<{ typed: string; places: WeatherPlace[] } | null>(null);
  const [problem, setProblem] = useState("");
  const [saving, setSaving] = useState(false);
  const choosing = useRef(false);
  const looking = typed.trim();
  // Once the dialog's open, which moves the keyboard to its first button.
  const field = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (open) field.current?.focus();
    else {
      setTyped("");
      setFound(null);
      setProblem("");
    }
  }, [open]);

  useEffect(() => {
    if (!open || looking.length < 2) return setFound(null);
    const controller = new AbortController();
    const timer = window.setTimeout(() => {
      findPlaces(looking, controller.signal).then(
        (places) => {
          if (controller.signal.aborted) return;
          setFound({ typed: looking, places });
          setProblem("");
        },
        (failure: unknown) => {
          if (controller.signal.aborted) return;
          if (failure instanceof SignedOutError) onSignedOut();
          else setProblem(failure instanceof Error ? failure.message : "Uncloud didn’t answer.");
        },
      );
    }, 150);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [open, looking, onSignedOut]);

  const choose = async (choice: { place?: number; fahrenheit?: boolean }) => {
    if (choosing.current) return;
    choosing.current = true;
    setSaving(true);
    try {
      onChosen((await chooseWeather(choice)).weather);
      setProblem("");
      if (choice.place !== undefined) onClose();
    } catch (failure) {
      if (failure instanceof SignedOutError) onSignedOut();
      else setProblem(failure instanceof Error ? failure.message : "Uncloud didn’t answer.");
    } finally {
      choosing.current = false;
      setSaving(false);
    }
  };

  if (!open) return null;
  const warm = inFahrenheit(weather.fahrenheit);
  return (
    <Sheet title="Weather" onClose={onClose}>
      <div className="home-weather-sheet">
        <label htmlFor={id}>City or town</label>
        <input
          ref={field}
          id={id}
          type="search"
          autoComplete="off"
          value={typed}
          placeholder={weather.place?.name}
          onChange={(event) => setTyped(event.target.value)}
        />
        {problem && <p role="alert" className="home-problem">{problem}</p>}
        <div role="status">
          {found && found.places.length === 0 && <p className="home-none">Nothing called “{found.typed}”</p>}
        </div>
        {found && found.places.length > 0 && (
          <ul>
            {found.places.map((place) => (
              <li key={place.id}>
                <button type="button" disabled={saving} onClick={() => void choose({ place: place.id })}>
                  <strong>{place.name}</strong>
                  <span>{[place.region, countryName(place.country)].filter(Boolean).join(", ")}</span>
                </button>
              </li>
            ))}
          </ul>
        )}
        <div className="home-degrees" role="group" aria-label="Temperature">
          <button type="button" disabled={saving} aria-pressed={warm} onClick={() => void choose({ fahrenheit: true })}>°F</button>
          <button type="button" disabled={saving} aria-pressed={!warm} onClick={() => void choose({ fahrenheit: false })}>°C</button>
        </div>
        <p className="home-credit">
          Weather from <a href="https://www.met.no/en" target="_blank" rel="noreferrer">MET Norway</a>, places from{" "}
          <a href="https://www.geonames.org/" target="_blank" rel="noreferrer">GeoNames</a>, both{" "}
          <a href="https://creativecommons.org/licenses/by/4.0/" target="_blank" rel="noreferrer">CC BY 4.0</a>
        </p>
      </div>
    </Sheet>
  );
}
