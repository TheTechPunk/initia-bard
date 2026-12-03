// The plugin's link to Initia Bard: the Lore Local API v1 (../../LOCAL_API.md) on 127.0.0.1. Reads the port and token
// from %LOCALAPPDATA%\InitiaBard\local-api.json (new token on every Bard start), keeps one websocket open, hands each
// state to the keys, and sends commands, resolving each with Bard's ack.
import WebSocket from "ws";
import { readFileSync, existsSync } from "node:fs";
import { join } from "node:path";

// Lore's folder first (the app after the rename, MIGRATION.md), else Initia Bard's (also a link to Lore's after the move).
export function apiFile(env = process.env, exists = existsSync) {
  const base = env.LOCALAPPDATA || join(env.HOME || ".", "AppData", "Local");
  const lore = join(base, "Lore", "local-api.json");
  return exists(lore) ? lore : join(base, "InitiaBard", "local-api.json");
}

export class Link {
  constructor({ file = null, onState = () => {}, log = () => {}, retryMs = 2000, ackMs = 15000, WS = WebSocket } = {}) {
    this.file = file; this.onState = onState; this.log = log; this.retryMs = retryMs; this.ackMs = ackMs; this.WS = WS;
    this.ws = null; this.state = null; this.pending = new Map(); this.n = 0; this.stopped = false; this.timer = null;
  }
  start() { this.connect(); return this; }
  stop() { this.stopped = true; clearTimeout(this.timer); try { this.ws?.close(); } catch {} }
  get open() { return this.ws?.readyState === 1; }

  connect() {
    if (this.stopped) return;
    let cfg = null;
    try { cfg = JSON.parse(readFileSync(this.file || apiFile(), "utf8")); } catch { /* Stream Deck keys are off in Initia Bard */ }
    if (!cfg?.port || !cfg?.token) return this.retry();
    const ws = new this.WS(`ws://127.0.0.1:${Number(cfg.port)}/?token=${encodeURIComponent(cfg.token)}`);
    this.ws = ws;
    ws.on("open", () => { this.log(`linked to Initia Bard on port ${cfg.port}`); ws.send(JSON.stringify({ t: "hello", client: "streamdeck", v: 1 })); });
    ws.on("message", (data) => { let m; try { m = JSON.parse(String(data)); } catch { return; } this.receive(m); });
    ws.on("close", () => { if (this.ws !== ws) return; this.ws = null; this.drop("Initia Bard closed the link."); this.retry(); });
    ws.on("error", (e) => this.log(`link error: ${e.message}`));
  }
  retry() {
    if (this.stopped) return;
    clearTimeout(this.timer);
    this.timer = setTimeout(() => this.connect(), this.retryMs);
    this.timer.unref?.();
  }
  // Lost the link: every key goes to "not linked" and waiting presses fail.
  drop(why) {
    for (const [, p] of this.pending) { clearTimeout(p.timer); p.resolve({ ok: false, error: why }); }
    this.pending.clear();
    if (this.state !== null) { this.state = null; this.onState(null); }
  }
  receive(m) {
    if (m.t === "state") { this.state = m; this.onState(m); }
    else if (m.t === "ack") {
      const p = this.pending.get(m.id);
      if (p) { clearTimeout(p.timer); this.pending.delete(m.id); p.resolve(m); }
    }
  }
  // Resolves with Bard's ack ({ok, error?, result?}); never rejects.
  command(cmd, args = {}) {
    if (!this.open) return Promise.resolve({ ok: false, error: "Initia Bard isn't linked." });
    const id = `k${++this.n}`;
    return new Promise((resolve) => {
      const timer = setTimeout(() => { this.pending.delete(id); resolve({ ok: false, error: "Initia Bard didn't answer." }); }, this.ackMs);
      this.pending.set(id, { resolve, timer });
      try { this.ws.send(JSON.stringify({ t: "cmd", id, cmd, args })); } catch (e) { clearTimeout(timer); this.pending.delete(id); resolve({ ok: false, error: e.message }); }
    });
  }
}

// Press and hold on one key: a tap does one thing, holding for holdMs another (the Pocket Bard key: next / back).
// The hold fires while the key is still down, so the Director feels it happen at one second.
export class HoldKey {
  constructor({ holdMs = 1000, onTap = () => {}, onHold = () => {}, setTimer = setTimeout, clearTimer = clearTimeout } = {}) {
    this.holdMs = holdMs; this.onTap = onTap; this.onHold = onHold; this.setTimer = setTimer; this.clearTimer = clearTimer;
    this.timer = null; this.held = false; this.down = false;
  }
  keyDown(ctx) {
    this.down = true; this.held = false;
    this.clearTimer(this.timer);
    this.timer = this.setTimer(() => { if (this.down) { this.held = true; this.onHold(ctx); } }, this.holdMs);
  }
  keyUp(ctx) {
    if (!this.down) return;
    this.down = false; this.clearTimer(this.timer);
    if (!this.held) this.onTap(ctx);
  }
}
