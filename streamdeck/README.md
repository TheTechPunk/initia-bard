# Initia Lore: Stream Deck plugin

Lore's four keys (Lore, Pocket Bard, Combat, Mark). Install and use: see "Stream Deck keys" in the
[main README](../README.md). The plugin only talks to Initia Bard on 127.0.0.1 through the
[Lore Local API v1](../LOCAL_API.md).

| File | What it does |
| --- | --- |
| `src/plugin.js` | The four actions (Elgato Stream Deck SDK 1.x, Node 20) |
| `src/link.js` | The websocket to Initia Bard (`local-api.json`), command acks, press-and-hold |
| `src/keys.js` | Key images as SVG for every state |
| `build.mjs` | Bundles `bin/plugin.js` with esbuild and draws the manifest's PNG icons |
| `com.initia.lore.sdPlugin/manifest.json` | The plugin manifest |

`npm test` runs the key and link tests; `npm run pack` builds `dist/com.initia.lore.streamDeckPlugin`. The release
workflow does both and publishes it as `InitiaLore.streamDeckPlugin`.

To try it while developing: `npx streamdeck link com.initia.lore.sdPlugin` on the PC, then
`npx streamdeck restart com.initia.lore` after each `npm run build`.
