// Lore's music in the voice channel. Initia Bard records the PC's virtual audio device (where Pocket Bard plays,
// e.g. "CABLE Output") and writes it to our input as 48 kHz stereo 16-bit PCM (Initia Bard's Audio.cs). We play it
// into the voice channel on the same connection the recorder listens on, so Lore never joins twice.
//   - Initia sends { t: "music", on, volume (0-100), device, duck }; the Director sets them on the Lore page.
//   - Live audio can't be buffered forever: at most MAX_QUEUE_MS waits here, older audio is dropped, so a clock drift
//     between the sound card and Discord never builds up delay.
//   - The device can be picked in Initia (Lore > Listening) or in Initia Bard's tray menu; the newest pick wins.
//     Initia's pick goes to Initia Bard ({music:"device", at}); a tray pick shows up in audio.json (chosen, chosenAt)
//     and goes to Initia ({t:"musicDevice", at}). Both sides keep it, so it survives restarts and updates.
//   - "Duck": while anyone at the table talks, the music drops to DUCK of its level, and comes back after they stop.
import { Readable } from "node:stream";
import { readFileSync, existsSync } from "node:fs";
import { join, dirname } from "node:path";
import { createAudioPlayer, createAudioResource, StreamType, NoSubscriberBehavior, AudioPlayerStatus } from "@discordjs/voice";
import { FRAME, mixFrame } from "./speech.mjs";

export { FRAME };
export const MAX_QUEUE_MS = 1000;      // room for the sound card's and Discord's clocks to wander before audio is dropped
// A cushion before music starts (and after a stall). Off (one frame): the Discord player's encoder pulls frames ahead
// on its own, so holding frames here made gaps (tested on the cloud box 2026-12-18). Kept for tests and later tuning.
export const START_MS = 20;
export const DUCK = 0.45;
export const LORE_DUCK = 0.3;         // the music under Lore's own voice (always, whatever "Duck" says)
const RAMP = 0.12;                    // per 50 ms step: about half a second from full to ducked

// Slider (0-100) to gain: squared, so the slider feels even (50 = a quarter of the power, about -12 dB).
export const gainFor = (v) => { const x = Math.max(0, Math.min(100, Number(v) || 0)) / 100; return x * x; };

// A live PCM source: whole 20 ms frames only, and never more than MAX_QUEUE_MS of music waiting. It waits for START_MS
// of music before handing any out, so a late chunk from the capture is absorbed instead of heard as a skip. stats()
// counts what a listener would hear go wrong: frames dropped (too much waiting) and stalls (nothing left to send).
// Lore's speech (speech.mjs) queues here too and is mixed over the music: speech frames are never dropped, and while
// there is speech it plays even when no music arrives. gain() is the music's level right now.
export class LivePcm extends Readable {
  constructor({ maxMs = MAX_QUEUE_MS, startMs = START_MS, gain = null, onSpoken = null, now = Date.now } = {}) {
    super({ highWaterMark: FRAME * 2 });
    this.q = []; this.rest = Buffer.alloc(0); this.max = Math.max(1, Math.round(maxMs / 20)); this.wanted = false; this.dropped = 0;
    this.start = Math.max(1, Math.min(this.max, Math.round(startMs / 20))); this.primed = false; this.now = now;
    this.fed = 0; this.sent = 0; this.stalls = 0; this.stallMs = 0; this.stallAt = null;
    this.speech = []; this.gain = gain; this.onSpoken = onSpoken;
  }
  say(frames) { this.speech.push(...frames); if (this.wanted) this.pump(); }
  hush() { const had = this.speech.length > 0; this.speech.length = 0; return had; }
  feed(chunk) {
    let buf = this.rest.length ? Buffer.concat([this.rest, chunk]) : chunk;
    let i = 0;
    for (; i + FRAME <= buf.length; i += FRAME) { this.q.push(Buffer.from(buf.subarray(i, i + FRAME))); this.fed++; }
    this.rest = Buffer.from(buf.subarray(i));
    while (this.q.length > this.max) { this.q.shift(); this.dropped++; }
    if (this.wanted) this.pump();
  }
  _read() { this.wanted = true; this.pump(); }
  pump() {
    for (;;) {
      if (!this.primed && this.q.length >= this.start) {
        this.primed = true;
        if (this.stallAt != null) { this.stallMs += this.now() - this.stallAt; this.stallAt = null; }
      }
      if (this.primed && !this.q.length) {
        // The player wants music and none is left: a gap a listener hears. Build the cushion again.
        this.primed = false; this.stalls++; this.stallAt = this.now();
      }
      const music = this.primed && this.q.length > 0;
      if (!music && !this.speech.length) return;
      const m = music ? this.q.shift() : null;
      if (m) this.sent++;
      const sp = this.speech.length ? this.speech.shift() : null;
      const g = this.gain ? this.gain() : 1;
      const out = !sp && g === 1 ? m : mixFrame(m, sp, g);
      if (sp && !this.speech.length) this.onSpoken?.();
      if (!this.push(out)) { this.wanted = false; return; }
    }
  }
  // What happened since the last call (then starts counting again). Frames are 20 ms.
  stats() {
    const st = { fed: this.fed, sent: this.sent, dropped: this.dropped, stalls: this.stalls,
      stallMs: this.stallMs + (this.stallAt != null ? this.now() - this.stallAt : 0), waitingMs: this.q.length * 20 };
    this.fed = 0; this.sent = 0; this.dropped = 0; this.stalls = 0; this.stallMs = 0; if (this.stallAt != null) this.stallAt = this.now();
    return st;
  }
}

// A small cushion of finished packets between the encoder and the Discord player. The player takes exactly one packet
// every 20 ms; the music arrives live from the capture, so when a chunk comes a little late the encoder has nothing
// ready and the player sends 20 ms of silence: the "occasional brief skip" (live game 2026-12-18, 1-4 a minute on the
// cloud box). Holding PRIME packets (60 ms) before playing, and again after running dry, absorbs that. A short burst
// that never fills the cushion (a one-word line from Lore) still plays after PRIME quiet reads.
export class Cushion {
  constructor(src, { prime = 3, max = 25 } = {}) { Object.assign(this, { src, prime, max }); this.q = []; this.primed = false; this.idle = 0; this.dropped = 0; }
  read() {
    let got = 0;
    for (;;) { const p = this.src(); if (!p) break; this.q.push(p); got++; }
    while (this.q.length > this.max) { this.q.shift(); this.dropped++; }
    if (!this.primed) {
      this.idle = got ? 0 : this.idle + 1;
      if (this.q.length >= this.prime || (this.q.length && this.idle >= this.prime)) this.primed = true;
      else return null;
    }
    if (!this.q.length) { this.primed = false; this.idle = 0; return null; }
    return this.q.shift();
  }
}

export class Music {
  constructor({ log = () => {}, bard = () => {}, input = null, stateFile = null, onChange = () => {}, toInitia = () => false } = {}) {
    Object.assign(this, { log, bard, stateFile, onChange, toInitia });
    this.cfg = { on: false, volume: 50, device: "", duck: true };
    this.deviceAt = 0; this.trayAt = 0; this.trayPending = null;
    this.conn = null; this.player = null; this.src = null; this.resource = null; this.active = false; this.capturing = false;
    this.speakingId = null; this.saidAt = 0; this.onSpoken = null; this.pendingSay = null;
    this.talking = false; this.gain = 0; this.lastPlayer = "idle";
    input?.on("data", (c) => { if (this.capturing && this.src) this.src.feed(c); });
    input?.on("error", () => {});
    this.timer = setInterval(() => this.ramp(), 50); this.timer.unref?.();
    // Once a minute while music plays: what went out, so a test can prove a minute without skips (ears.log + status).
    this.missed = 0; this.blips = 0;
    this.minute = null; this.minuteTimer = setInterval(() => this.tally(), 60000); this.minuteTimer.unref?.();
  }

  set(m) {
    const prev = { ...this.cfg };
    if (m.on != null) this.cfg.on = !!m.on;
    if (m.volume != null && Number.isFinite(Number(m.volume))) this.cfg.volume = Math.max(0, Math.min(100, Number(m.volume)));
    if (m.device != null) {
      const at = Number(m.deviceAt) || 0;
      // Older than a tray pick we already have: keep the tray's (Initia is being told).
      if (at >= this.deviceAt) {
        this.cfg.device = String(m.device).slice(0, 120); this.deviceAt = at;
        if (prev.device !== this.cfg.device || at) this.bard({ music: "device", device: this.cfg.device, at });
      }
    }
    if (m.duck != null) this.cfg.duck = !!m.duck;
    // "Hear Pocket Bard on this computer" (Pocket Bard direct only): Lore Desktop keeps it; newest pick wins there.
    if (m.listen != null) this.bard({ music: "listen", on: !!m.listen, at: Number(m.listenAt) || Date.now() });
    // Direct capture, per app (Pocket Bard, Spotify): send it to the channel (capture) and hear it there (listen).
    if (m.sources && typeof m.sources === "object") {
      for (const [key, v] of Object.entries(m.sources)) {
        if (!/^[a-z]{1,16}$/.test(key) || !v || typeof v !== "object") continue;
        const ask = { music: "source", key, at: Number(m.sourcesAt) || Date.now() };
        if (v.capture != null) ask.capture = !!v.capture;
        if (v.listen != null) ask.listen = !!v.listen;
        if (ask.capture != null || ask.listen != null) this.bard(ask);
      }
    }
    if (prev.on !== this.cfg.on) this.log(this.cfg.on ? `Music on (volume ${this.cfg.volume})` : "Music off");
    // A different device: record the new one.
    if (this.capturing && prev.device !== this.cfg.device) { this.bard({ music: "start", device: this.cfg.device, at: this.deviceAt }); this.later(); }
    this.apply();
  }

  attach(conn) {
    this.conn = conn;
    if (!this.player) {
      // Never give up on a quiet moment: a live source can be a frame late now and then.
      this.player = createAudioPlayer({ behaviors: { noSubscriber: NoSubscriberBehavior.Pause, maxMissedFrames: Infinity } });
      this.player.on("error", (e) => this.log("Music error:", e.message));
      this.player.on("stateChange", (a, b) => { if (a.status !== b.status) { this.lastPlayer = b.status; this.onChange(); } });
    }
    // Already playing into this connection: subscribing again would set its state again (and loop).
    if (conn.state?.subscription?.player !== this.player) conn.subscribe(this.player);
    this.apply();
  }
  detach() { this.conn = null; if (this.src) this.src.hush(); this.apply(); }

  // Two things share one player: the music (Initia Bard records it only while it's on) and Lore's voice. The player
  // runs while either wants it and Lore is in the channel.
  apply() {
    const pipe = !!this.conn && (this.cfg.on || !!this.pendingSay || !!this.src?.speech.length || !!this.holding);
    if (pipe && !this.active) {
      this.active = true;
      this.src = new LivePcm({ gain: () => this.gain, onSpoken: () => this.spoken() });
      // The music's level is set in the mix (LivePcm), so Lore's voice keeps its own level.
      this.resource = createAudioResource(this.src, { inputType: StreamType.Raw });
      // Every 20 ms the player asks for a packet; none while music plays = 20 ms of silence sent: a skip people hear.
      const res = this.resource, cushion = new Cushion(res.read.bind(res));
      res.read = () => { const p = cushion.read(); if (!p && this.capturing) this.missed++; return p; };
      this.gain = 0; // fade in
      this.player.play(this.resource);
    }
    if (this.pendingSay) { if (this.src) this.src.say(this.pendingSay); this.pendingSay = null; }
    const capture = pipe && this.cfg.on;
    if (capture && !this.capturing) {
      this.capturing = true;
      this.bard({ music: "start", device: this.cfg.device, at: this.deviceAt });
      this.log(`Music playing into the channel${this.cfg.device ? " from " + this.cfg.device : ""}`);
      this.later();
    } else if (!capture && this.capturing) {
      this.capturing = false;
      this.bard({ music: "stop" });
      this.log("Music stopped");
    }
    if (!pipe && this.active) {
      this.active = false;
      try { this.player?.stop(true); } catch {}
      try { this.src?.destroy(); } catch {}
      this.src = null; this.resource = null;
    }
    this.onChange();
  }
  tally() {
    if (!this.capturing || !this.src) { if (this.src) this.src.stats(); return; }
    const st = { ...this.src.stats(), missed: this.missed, blips: this.blips }; this.missed = 0; this.blips = 0;
    this.minute = { ...st, at: Date.now(), clean: st.dropped === 0 && st.missed === 0 && st.blips === 0 && st.fed > 0 };
    this.log(`Music minute: ${(st.fed / 50).toFixed(1)} s captured, ${(st.sent / 50).toFixed(1)} s sent, ${st.missed} silent frames sent, ` +
      `${st.dropped} frames dropped, ${st.blips} voice reconnects, ${st.waitingMs} ms waiting${this.minute.clean ? " - clean" : ""}`);
    this.onChange();
  }
  later() { setTimeout(() => this.onChange(), 1500).unref?.(); }

  // Lore speaks: 20 ms frames from speech.mjs. False when he isn't in a channel.
  say(frames, { id = null } = {}) {
    if (!this.conn || !frames?.length) return false;
    this.speakingId = id; this.saidAt = Date.now();
    if (this.src) { this.src.say(frames); this.onChange(); return true; }
    this.pendingSay = frames; this.apply();
    return !!this.src;
  }
  hush() { const had = !!this.src?.hush() || !!this.holding; this.holding = null; if (had) this.spoken(); return had; }
  // A streamed line (speech.mjs WavStream): the queue can run dry between pieces. Until release(), that isn't the end.
  hold(id) { this.holding = id || "stream"; this.speakingId = id || null; }
  release() { if (!this.holding) return; this.holding = null; if (!this.speaking()) this.spoken(); }
  speaking() { return !!this.src?.speech.length; }
  // The last of his words went out: tell whoever waits, and stop the player if the music is off too.
  spoken() {
    if (this.holding) return;
    const id = this.speakingId; this.speakingId = null;
    setTimeout(() => { this.onSpoken?.(id); this.apply(); }, 300).unref?.();
  }

  // ears-data/no-duck (the cloud box, 2026-12-18): the table heard the duck as the music skipping when anyone spoke.
  noDuck() {
    const now = Date.now();
    if (!this.stateFile) return false;
    if (now - (this.noDuckAt || 0) > 5000) { this.noDuckAt = now; try { this.noDuckOn = existsSync(join(dirname(this.stateFile), "no-duck")); } catch { this.noDuckOn = false; } }
    return !!this.noDuckOn;
  }
  // Someone at the table is talking (or stopped).
  voice(talking) { this.talking = !!talking; }
  target() {
    if (!this.cfg.on) return 0;
    return gainFor(this.cfg.volume) * (this.cfg.duck && this.talking && !this.noDuck() ? DUCK : 1) * (this.speaking() ? LORE_DUCK : 1);
  }
  ramp() {
    if (!this.active) return;
    const t = this.target(), g = this.gain;
    if (Math.abs(t - g) < 1e-4) return;
    // Steps in proportion to the level, so quiet music ramps as smoothly as loud.
    const step = Math.max(RAMP * Math.max(t, g), 0.002);
    this.gain = g < t ? Math.min(t, g + step) : Math.max(t, g - step);
  }

  // A device picked in Initia Bard's tray (audio.json chosenAt moved on): adopt it and tell Initia, until it's heard.
  readAudio() {
    if (!this.stateFile) return {};
    try { return JSON.parse(readFileSync(this.stateFile, "utf8").replace(/^\uFEFF/, "")); } catch { return {}; }
  }
  checkTray(a = this.readAudio()) {
    const at = Number(a.chosenAt) || 0;
    if (at > this.trayAt) {
      this.trayAt = at;
      if (at > this.deviceAt) {
        this.deviceAt = at; this.cfg.device = String(a.chosen || "").slice(0, 120);
        this.trayPending = { t: "musicDevice", device: this.cfg.device, at };
        this.log(`Music device picked in the tray: ${this.cfg.device || "automatic"}`);
      }
    }
    if (this.trayPending && this.toInitia(this.trayPending)) { this.trayPending = null; this.onChange(); }
  }

  // For Initia: settings, whether audio flows, and Initia Bard's device list (audio.json).
  status() {
    const a = this.readAudio();
    return {
      ...this.cfg,
      playing: this.capturing && this.lastPlayer === AudioPlayerStatus.Playing,
      player: this.capturing ? this.lastPlayer : "off",
      speaking: this.speaking(),
      deviceAt: this.deviceAt, chosen: a.chosen ?? null, using: a.using || null, devices: Array.isArray(a.devices) ? a.devices.slice(0, 40).map((d) => String(d).slice(0, 60)) : [],
      error: a.error || null, dropped: this.src?.dropped || 0, minute: this.minute,
      direct: !!a.direct, listen: a.listen == null ? null : !!a.listen,
      sources: sourcesOf(a.sources),
    };
  }
}

// Lore Desktop's per-app switches (audio.json "sources"), trimmed for Initia.
export function sourcesOf(src) {
  if (!src || typeof src !== "object") return null;
  const out = {};
  for (const [key, v] of Object.entries(src).slice(0, 8)) {
    if (!/^[a-z]{1,16}$/.test(key) || !v || typeof v !== "object") continue;
    out[key] = { label: String(v.label || key).slice(0, 40), capture: v.capture !== false, listen: v.listen !== false, problem: v.problem ? String(v.problem).slice(0, 160) : null };
  }
  return out;
}
