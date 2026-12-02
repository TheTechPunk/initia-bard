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
import { readFileSync } from "node:fs";
import { createAudioPlayer, createAudioResource, StreamType, NoSubscriberBehavior, AudioPlayerStatus } from "@discordjs/voice";

export const FRAME = 3840;            // 20 ms of 48 kHz stereo s16le
export const MAX_QUEUE_MS = 200;
export const DUCK = 0.45;
const RAMP = 0.12;                    // per 50 ms step: about half a second from full to ducked

// Slider (0-100) to gain: squared, so the slider feels even (50 = a quarter of the power, about -12 dB).
export const gainFor = (v) => { const x = Math.max(0, Math.min(100, Number(v) || 0)) / 100; return x * x; };

// A live PCM source: whole 20 ms frames only, and never more than MAX_QUEUE_MS waiting.
export class LivePcm extends Readable {
  constructor({ maxMs = MAX_QUEUE_MS } = {}) {
    super({ highWaterMark: FRAME * 2 });
    this.q = []; this.rest = Buffer.alloc(0); this.max = Math.max(1, Math.round(maxMs / 20)); this.wanted = false; this.dropped = 0;
  }
  feed(chunk) {
    let buf = this.rest.length ? Buffer.concat([this.rest, chunk]) : chunk;
    let i = 0;
    for (; i + FRAME <= buf.length; i += FRAME) this.q.push(Buffer.from(buf.subarray(i, i + FRAME)));
    this.rest = Buffer.from(buf.subarray(i));
    while (this.q.length > this.max) { this.q.shift(); this.dropped++; }
    if (this.wanted) this.pump();
  }
  _read() { this.wanted = true; this.pump(); }
  pump() {
    while (this.q.length) { if (!this.push(this.q.shift())) { this.wanted = false; return; } }
  }
}

export class Music {
  constructor({ log = () => {}, bard = () => {}, input = null, stateFile = null, onChange = () => {}, toInitia = () => false } = {}) {
    Object.assign(this, { log, bard, stateFile, onChange, toInitia });
    this.cfg = { on: false, volume: 50, device: "", duck: true };
    this.deviceAt = 0; this.trayAt = 0; this.trayPending = null;
    this.conn = null; this.player = null; this.src = null; this.resource = null; this.active = false;
    this.talking = false; this.gain = 0; this.lastPlayer = "idle";
    input?.on("data", (c) => { if (this.active && this.src) this.src.feed(c); });
    input?.on("error", () => {});
    this.timer = setInterval(() => this.ramp(), 50); this.timer.unref?.();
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
    if (prev.on !== this.cfg.on) this.log(this.cfg.on ? `Music on (volume ${this.cfg.volume})` : "Music off");
    // A different device: record the new one.
    if (this.active && prev.device !== this.cfg.device) { this.bard({ music: "start", device: this.cfg.device, at: this.deviceAt }); this.later(); }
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
  detach() { this.conn = null; this.apply(); }

  apply() {
    const want = this.cfg.on && !!this.conn;
    if (want && !this.active) {
      this.active = true;
      this.src = new LivePcm();
      this.resource = createAudioResource(this.src, { inputType: StreamType.Raw, inlineVolume: true });
      this.gain = 0; this.resource.volume?.setVolume(0); // fade in
      this.player.play(this.resource);
      this.bard({ music: "start", device: this.cfg.device, at: this.deviceAt });
      this.log(`Music playing into the channel${this.cfg.device ? " from " + this.cfg.device : ""}`);
      this.later();
    } else if (!want && this.active) {
      this.active = false;
      this.bard({ music: "stop" });
      try { this.player?.stop(true); } catch {}
      try { this.src?.destroy(); } catch {}
      this.src = null; this.resource = null;
      this.log("Music stopped");
    }
    this.onChange();
  }
  later() { setTimeout(() => this.onChange(), 1500).unref?.(); }

  // Someone at the table is talking (or stopped).
  voice(talking) { this.talking = !!talking; }
  target() { return gainFor(this.cfg.volume) * (this.cfg.duck && this.talking ? DUCK : 1); }
  ramp() {
    if (!this.resource?.volume) return;
    const t = this.target(), g = this.gain;
    if (Math.abs(t - g) < 1e-4) return;
    // Steps in proportion to the level, so quiet music ramps as smoothly as loud.
    const step = Math.max(RAMP * Math.max(t, g), 0.002);
    this.gain = g < t ? Math.min(t, g + step) : Math.max(t, g - step);
    this.resource.volume.setVolume(this.gain);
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
      playing: this.active && this.lastPlayer === AudioPlayerStatus.Playing,
      player: this.active ? this.lastPlayer : "off",
      deviceAt: this.deviceAt, chosen: a.chosen ?? null, using: a.using || null, devices: Array.isArray(a.devices) ? a.devices.slice(0, 40).map((d) => String(d).slice(0, 60)) : [],
      error: a.error || null, dropped: this.src?.dropped || 0,
    };
  }
}
