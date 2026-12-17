import { existsSync, readdirSync, readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { defineConfig } from "vite";
import type { Plugin } from "vite";
import react from "@vitejs/plugin-react";

/** The licences of everything that went into the editor, beside it: they ship in the app, as it does. */
const licences: Plugin = {
  name: "uncloud-licences",
  generateBundle(_, bundle) {
    const found = new Map<string, string>();
    for (const chunk of Object.values(bundle)) {
      if (chunk.type !== "chunk") continue;
      for (const id of chunk.moduleIds) {
        const inside = /^(.*\/node_modules\/(?:@[^/]+\/)?[^/]+)\//.exec(id.replace(/^\0/, ""))?.[1];
        if (!inside || found.has(inside) || !existsSync(join(inside, "package.json"))) continue;
        const { name, version, license } = JSON.parse(readFileSync(join(inside, "package.json"), "utf8")) as Record<string, string>;
        const texts = readdirSync(inside).filter((file) => /^(licen[cs]e|notice)/i.test(file));
        if (texts.length === 0) this.error(`${name} has no licence to ship with the iPhone app.`);
        found.set(inside, [`${name} ${version} (${license})`, ...texts.map((file) => readFileSync(join(inside, file), "utf8").trim())].join("\n\n"));
      }
    }
    this.emitFile({ type: "asset", fileName: "note-editor-licences.txt", source: [...found.values()].sort().join("\n\n\n") + "\n" });
  },
};

// The page editor for the iPhone app to carry (docs/notes.md, The iPhone app). The app's project takes whatever is in
// its folder, so it's built there, and isn't checked in. `npm run build:phone`.
export default defineConfig({
  base: "./",
  publicDir: false,
  plugins: [react(), licences],
  define: { __UNCLOUD_VERSION__: '""', __UNCLOUD_BUILD__: '""' },
  build: {
    outDir: join(dirname(fileURLToPath(import.meta.url)), "../Uncloud.iOS/Uncloud/Editor"),
    emptyOutDir: true,
    target: "safari18",
    modulePreload: false,
    chunkSizeWarningLimit: 900,
    rollupOptions: {
      input: "note-editor.html",
      output: { codeSplitting: false, entryFileNames: "note-editor.js", assetFileNames: "note-editor[extname]" },
    },
  },
});
