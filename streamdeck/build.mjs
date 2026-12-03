// Builds the plugin folder: bundles src/ into bin/plugin.js (one file, ws included) and draws the PNG icons the
// manifest names from the same SVGs the keys use (src/keys.js). `npm run pack` then makes the .streamDeckPlugin.
import { build } from "esbuild";
import { Resvg } from "@resvg/resvg-js";
import { mkdirSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { loreKey, pbKey, combatKey, markKey, face } from "./src/keys.js";

const OUT = new URL("./com.initia.lore.sdPlugin/", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
const png = (svg, size, file) => {
  const p = join(OUT, file);
  mkdirSync(dirname(p), { recursive: true });
  writeFileSync(p, new Resvg(svg, { fitTo: { mode: "width", value: size }, font: { loadSystemFonts: true } }).render().asPng());
};
const both = (svg, size, base) => { png(svg, size, `${base}.png`); png(svg, size * 2, `${base}@2x.png`); };

// Action list icons: white line glyphs on transparent, as Stream Deck asks.
const glyph = (body) => `<svg xmlns="http://www.w3.org/2000/svg" width="40" height="40" viewBox="0 0 40 40"><g fill="none" stroke="#fff" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round">${body}</g></svg>`;
const ICONS = {
  talk: glyph(`<polygon points="20,4 34,12 34,28 20,36 6,28 6,12"/><path d="M14,18h3M23,18h3M14,25q6,4 12,0"/>`),
  pocketbard: glyph(`<path d="M15,30V9l16-3v21"/><circle cx="11" cy="30" r="4"/><circle cx="27" cy="27" r="4"/>`),
  combat: glyph(`<circle cx="20" cy="20" r="11"/><circle cx="20" cy="20" r="3"/><path d="M20,3v7M20,30v7M3,20h7M30,20h7"/>`), // a reticle (never crossed swords)
  mark: glyph(`<path d="M12,5h16v30l-8-6-8,6z"/>`),
};
for (const [k, svg] of Object.entries(ICONS)) both(svg, 20, `imgs/actions/${k}/icon`);
const demo = { lore: { face: "ready", rec: false }, pb: { scene: "Pocket Bard", state: "explore", status: "ok" }, combat: { active: false }, marks: { count: 0 } };
both(loreKey(demo), 72, "imgs/actions/talk/key");
both(pbKey(demo), 72, "imgs/actions/pocketbard/key");
both(combatKey(demo), 72, "imgs/actions/combat/key");
both(markKey(demo), 72, "imgs/actions/mark/key");
const die = (size) => `<svg xmlns="http://www.w3.org/2000/svg" width="${size}" height="${size}" viewBox="0 0 64 64">${face("ready")}</svg>`;
both(die(28), 28, "imgs/plugin/category");
both(die(256), 256, "imgs/plugin/marketplace");

await build({ entryPoints: ["src/plugin.js"], bundle: true, platform: "node", target: "node20", format: "esm", outfile: join(OUT, "bin/plugin.js"),
  banner: { js: "import { createRequire as __cr } from 'node:module'; const require = __cr(import.meta.url);" }, logLevel: "warning" });
writeFileSync(join(OUT, "bin/package.json"), JSON.stringify({ type: "module" }));
console.log("Built", OUT);
