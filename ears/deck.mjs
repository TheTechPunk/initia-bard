// Lore's ears as a client of the Lore Local API (Initia Bard's LocalApi.cs, LOCAL_API.md): the Stream Deck's Lore key
// opens a command window here (tap to talk), the Mark key a spoken-note window, and we tell Initia Bard what Lore is
// doing (listening, thinking, speaking) so the key shows his face. The API exists only while the Director has
// "Stream Deck keys" ticked in Initia Bard's tray menu; until then this just checks for local-api.json now and then.
import WebSocket from "ws";
import { readFileSync, existsSync } from "node:fs";
import { join } from "node:path";

// Lore's folder first (the app after the rename, MIGRATION.md), else Initia Bard's (also a link to Lore's after the move).
export function apiFile(env = process.env, exists = existsSync) {
  const base = env.LOCALAPPDATA || join(env.HOME || ".", "AppData", "Local");
  const lore = join(base, "Lore", "local-api.json");
  return exists(lore) ? lore : join(base, "InitiaBard", "local-api.json");
}

export class DeckLink {
  constructor({ log = () => {}, onCommand = () => {}, file = null, retryMs = 3000, WS = WebSocket } = {}) {
    this.log = log; this.onCommand = onCommand; this.file = file; this.retryMs = retryMs; this.WS = WS;
    this.ws = null; this.last = {}; this.stopped = false; this.timer = null; this.said = false;
  }
  start() { this.connect(); return this; }
  stop() { this.stopped = true; clearTimeout(this.timer); try { this.ws?.close(); } catch {} }
  get open() { return this.ws?.readyState === 1; }

  connect() {
    if (this.stopped) return;
    let cfg = null;
    try { cfg = JSON.parse(readFileSync(this.file || apiFile(), "utf8")); } catch { /* Stream Deck keys are off */ }
    if (!cfg?.port || !cfg?.token) return this.retry();
    const ws = new this.WS(`ws://127.0.0.1:${Number(cfg.port)}/?token=${encodeURIComponent(cfg.token)}`);
    this.ws = ws;
    ws.on("open", () => {
      if (!this.said) { this.log("Stream Deck keys: linked to Initia Bard"); this.said = true; }
      ws.send(JSON.stringify({ t: "hello", client: "ears", v: 1 }));
      if (Object.keys(this.last).length) ws.send(JSON.stringify({ t: "ears", ...this.last }));
    });
    ws.on("message", (data) => { let m; try { m = JSON.parse(String(data)); } catch { return; } if (m?.t === "ears" && m.cmd) this.onCommand(m); });
    ws.on("close", () => { if (this.ws === ws) { this.ws = null; this.retry(); } });
    ws.on("error", () => {}); // closes next; the retry reads the file again (the token is new on every start)
  }
  retry() { if (!this.stopped) { clearTimeout(this.timer); this.timer = setTimeout(() => this.connect(), this.retryMs); this.timer.unref?.(); } }

  // { face?, rec?, paused? }: sent only when something changed, and again after a reconnect.
  state(o) {
    const next = { ...this.last, ...o };
    const changed = Object.keys(o).some((k) => this.last[k] !== o[k]) || o.face === "listening";
    this.last = next;
    if (changed && this.open) { try { this.ws.send(JSON.stringify({ t: "ears", ...o })); } catch {} }
  }
}
