import { useEffect, useId, useRef, useState } from "react";
import { SignedOutError } from "./api";
import { findPlaces, readWeatherIn } from "./homeApi";
import type { HomeWeather, Place } from "./homeApi";
import { inFahrenheit } from "./HomeWidgets";
import Sheet from "./Sheet";

const countryName = (code: string) => {
  try {
    return new Intl.DisplayNames(undefined, { type: "region" }).of(code) ?? code;
  } catch {
    return code;
  }
};

/** Which city a widget on Home is for, and what the weather's read in (docs/home.md, Weather). */
export default function HomePlaceSheet({
  open,
  weather,
  onPlace,
  onWeather,
  onClose,
  onSignedOut,
}: {
  /** The widget it's for, while it's open. */
  open: { kind: string; name: string; place: Place | null } | null;
  weather: HomeWeather;
  /** The city chosen, or null for wherever they are. */
  onPlace: (place: Place | null) => void;
  onWeather: (weather: HomeWeather) => void;
  onClose: () => void;
  onSignedOut: () => void;
}) {
  const id = useId();
  const [typed, setTyped] = useState("");
  const [found, setFound] = useState<{ typed: string; places: Place[] } | null>(null);
  const [problem, setProblem] = useState("");
  const [saving, setSaving] = useState(false);
  const opened = open !== null;
  const looking = typed.trim();
  // Once the dialog's open, which moves the keyboard to its first button.
  const field = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (opened) field.current?.focus();
    else {
      setTyped("");
      setFound(null);
      setProblem("");
    }
  }, [opened]);

  useEffect(() => {
    if (!opened || looking.length < 2) return setFound(null);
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
  }, [opened, looking, onSignedOut]);

  const choose = (place: Place | null) => {
    onPlace(place);
    onClose();
  };
  const readIn = async (fahrenheit: boolean) => {
    setSaving(true);
    try {
      onWeather(await readWeatherIn(fahrenheit));
      setProblem("");
    } catch (failure) {
      if (failure instanceof SignedOutError) onSignedOut();
      else setProblem(failure instanceof Error ? failure.message : "Uncloud didn’t answer.");
    } finally {
      setSaving(false);
    }
  };

  if (!open) return null;
  const forWeather = open.kind === "weather";
  const warm = inFahrenheit(weather.fahrenheit);
  return (
    <Sheet title={open.name} onClose={onClose}>
      <div className="home-place-sheet">
        <label htmlFor={id}>City or town</label>
        <input
          ref={field}
          id={id}
          type="search"
          autoComplete="off"
          value={typed}
          placeholder={open.place?.name}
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
                <button type="button" onClick={() => choose(place)}>
                  <strong>{place.name}</strong>
                  <span>{[place.region, countryName(place.country)].filter(Boolean).join(", ")}</span>
                </button>
              </li>
            ))}
          </ul>
        )}
        {forWeather && (
          <div className="home-degrees" role="group" aria-label="Temperature">
            <button type="button" disabled={saving} aria-pressed={warm} onClick={() => void readIn(true)}>°F</button>
            <button type="button" disabled={saving} aria-pressed={!warm} onClick={() => void readIn(false)}>°C</button>
          </div>
        )}
        {!forWeather && open.place && (
          <button type="button" className="button secondary home-here" onClick={() => choose(null)}>Use my own time</button>
        )}
        <p className="home-credit">
          {forWeather && <>Weather from <a href="https://www.met.no/en" target="_blank" rel="noreferrer">MET Norway</a>, </>}
          {forWeather ? "places" : "Places"} from{" "}
          <a href="https://www.geonames.org/" target="_blank" rel="noreferrer">GeoNames</a>, {forWeather && "both "}
          <a href="https://creativecommons.org/licenses/by/4.0/" target="_blank" rel="noreferrer">CC BY 4.0</a>
        </p>
      </div>
    </Sheet>
  );
}
