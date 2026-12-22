#!/usr/bin/env node
// Makes the list of the world's cities and towns that Home's weather is chosen from (docs/home.md, Weather), out of two
// files from GeoNames (https://download.geonames.org/export/dump/), which are free to use with credit (CC BY 4.0):
//
//   node scripts/places.mjs <cities15000.txt> <admin1CodesASCII.txt> [where to put it]
//
// Each line is a place, the biggest first: its number, its name, its region, the region's short name, its country, the
// country's name, how far north and east it is, and its time zone.
import { readFileSync, writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { gzipSync } from "node:zlib";

/** Parts of a city, and places nobody lives in any more. */
const LEFT_OUT = new Set(["PPLX", "PPLQ", "PPLH", "PPLW", "PPLCH"]);

/** Zürich is in Zurich, which says nothing more. */
const plain = (name) => name.normalize("NFD").replace(/\p{M}/gu, "");

export function places(cities, regions) {
  const lines = (text) => text.split("\n").map((line) => line.replace(/\r$/, "")).filter(Boolean);
  const named = new Map(lines(regions).map((line) => line.split("\t")).map(([code, name]) => [code, name]));
  const countries = new Intl.DisplayNames(["en"], { type: "region" });
  const seen = new Set();
  return lines(cities)
    .map((line) => line.split("\t"))
    .filter((said) => said.length >= 18 && !LEFT_OUT.has(said[7]) && said[8] && said[17])
    .sort((a, b) => Number(b[14]) - Number(a[14]) || Number(a[0]) - Number(b[0]))
    .flatMap((said) => {
      const [id, name, , , latitude, longitude] = said;
      const [country, admin, zone] = [said[8], said[10], said[17]];
      const region = named.get(`${country}.${admin}`) ?? "";
      // Two of the same name in the same place can't be told apart in a list, so it's the bigger one.
      const key = [name, region, country].join("\t");
      if (seen.has(key)) return [];
      seen.add(key);
      const short = /^[A-Z]+$/.test(admin) ? admin : "";
      return [[id, name, plain(region) === plain(name) ? "" : region, short, country, countries.of(country) ?? country,
        Number(latitude).toFixed(2), Number(longitude).toFixed(2), zone].join("\t")];
    });
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const [cities, regions, to = fileURLToPath(new URL("../src/Homebase.Core/Home/places.tsv.gz", import.meta.url))] = process.argv.slice(2);
  if (!cities || !regions) {
    console.error("Usage: node scripts/places.mjs <cities15000.txt> <admin1CodesASCII.txt> [where to put it]");
    process.exit(1);
  }
  const all = places(readFileSync(cities, "utf8"), readFileSync(regions, "utf8"));
  const packed = gzipSync(`${all.join("\n")}\n`, { level: 9 });
  writeFileSync(to, packed);
  console.log(`${all.length.toLocaleString()} places, ${Math.round(packed.length / 1024).toLocaleString()} KB, in ${to}`);
}
