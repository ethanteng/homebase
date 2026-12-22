import assert from "node:assert/strict";
import test from "node:test";
import { places } from "./places.mjs";

// As GeoNames lays them out: number, name, plain name, other names, latitude, longitude, class, code, country, other
// countries, region, three smaller areas, people, two heights, time zone, when it was changed.
const city = (id, name, latitude, longitude, code, country, region, people, zone) =>
  [id, name, name, "", latitude, longitude, "P", code, country, "", region, "", "", "", people, "", "10", zone, "2026-01-01"].join("\t");

test("the biggest first, with where each is, and without parts of cities", () => {
  const cities = [
    city(1, "Portland", 43.65737, -70.2589, "PPLA2", "US", "ME", 66881, "America/New_York"),
    city(2, "Portland", 45.52345, -122.67621, "PPLA2", "US", "OR", 632309, "America/Los_Angeles"),
    city(3, "Pearl District", 45.52, -122.68, "PPLX", "US", "OR", 700000, "America/Los_Angeles"),
    city(4, "Portland", 45.4, -122.6, "PPL", "US", "OR", 20000, "America/Los_Angeles"),
    city(5, "Zürich", 47.36667, 8.55, "PPLA", "CH", "25", 341730, "Europe/Zurich"),
  ].join("\n");
  assert.deepEqual(places(cities, "US.OR\tOregon\tOregon\t5744337\nUS.ME\tMaine\tMaine\t4971068\nCH.25\tZurich\tZurich\t1\n"), [
    "2\tPortland\tOregon\tOR\tUS\tUnited States\t45.52\t-122.68\tAmerica/Los_Angeles",
    "5\tZürich\tZurich\t\tCH\tSwitzerland\t47.37\t8.55\tEurope/Zurich",
    "1\tPortland\tMaine\tME\tUS\tUnited States\t43.66\t-70.26\tAmerica/New_York",
  ]);
});
