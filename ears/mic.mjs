// Lore hears the Director's own mic on this PC (W4 of the Lore desktop app), instead of their Discord track.
//
// Why: Discord's track only reaches Lore after Discord's own voice detection, a network trip and decryption, and only
// while the Director's Discord mic is open. The PC's mic is right here. Initia Bard records it (Mic.cs) and hands it to
// us through a private named pipe as 48 kHz mono 16-bit PCM; from there:
//   1. A small energy gate (Gate) keeps only speech, the way Discord only sends packets while you talk, so the
//      recognizer, the clips and the CPU behave exactly as they did with Discord's track.
//   2. A tiny offline keyword spotter (sherpa-onnx KWS, 3.3M parameters, kws-model/) listens for "Hey Lore" on every
//      word. It catches the wake words the small recognizer mishears ("PEYLORE", "LAW"), and it's quicker.
//   3. The streaming recognizer (localear.mjs, same model as before) follows the words, with tonight's campaign names
//      as hotwords when Initia sends them, so "Zharix" has a chance.
//   4. Each burst of speech becomes an Ogg Opus clip, uploaded to Initia as the Director's line, exactly as a Discord
//      clip would be. "Hey Lore" sentences are cut and sent the moment they end, with the local words.
//   5. What Discord would have carried is all that's kept for the record: a clip of plain table speech is uploaded
//      only if Discord also heard the Director speak during it (so Discord mute and push-to-talk still mean "not on
//      the record"). Orders to Lore and spoken notes always go: you said "Hey Lore" or pressed a key.
//   6. Every clip that goes up is also saved on this PC (ears-data/mic-backup/<session>/), the local copy of the
//      Director's track; 30 days, then deleted.
//
// Off unless the Director ticks "Lore hears my mic" in Initia Bard's tray menu (Mic.cs writes mic.json). If the pipe
// goes quiet or closes, the ears fall back to the Discord track by themselves.
import net from "node:net";
import { readFileSync, existsSync, mkdirSync, writeFileSync, readdirSync, statSync, rmSync } from "node:fs";
import { join } from "node:path";
import { createRequire } from "node:module";

const require = createRequire(import.meta.url);
export const MIC_RATE = 48000;
export const FRAME_SAMPLES = 960;           // 20 ms
export const FRAME_BYTES = FRAME_SAMPLES * 2;
export const BACKUP_DAYS = 30;

const db = (rms) => (rms > 0 ? 20 * Math.log10(rms) : -120);

// Speech or not, per 20 ms frame, from loudness against the room's own noise. Opens after two loud frames (with
// PRE_MS of audio from before, so the first syllable isn't lost) and closes after HANG_MS of quiet.
export class Gate {
  constructor({ minDb = -50, marginDb = 10, hangMs = 400, preMs = 300 } = {}) {
    Object.assign(this, { minDb, marginDb, hang: Math.round(hangMs / 20), pre: Math.round(preMs / 20) });
    this.floor = -70; this.open = false; this.loud = 0; this.quiet = 0; this.ring = [];
  }
  // One frame (Float32 -1..1) in; the frames to pass on out (none while closed).
  push(frame) {
    let sum = 0;
    for (let i = 0; i < frame.length; i++) sum += frame[i] * frame[i];
    const level = db(Math.sqrt(sum / frame.length));
    // The noise floor follows quiet quickly and loud slowly, so steady speech never becomes "the room".
    this.floor = level < this.floor ? this.floor * 0.7 + level * 0.3 : Math.min(this.floor + 0.05, -30);
    const over = level > Math.max(this.floor + this.marginDb, this.minDb);
    if (!this.open) {
      this.ring.push(frame); if (this.ring.length > this.pre) this.ring.shift();
      this.loud = over ? this.loud + 1 : 0;
      if (this.loud >= 2) { this.open = true; this.quiet = 0; const out = this.ring; this.ring = []; return out; }
      return [];
    }
    this.quiet = over ? 0 : this.quiet + 1;
    if (this.quiet > this.hang) { this.open = false; this.loud = 0; return []; }
    return [frame];
  }
}

export const s16ToFloat = (buf, off = 0, n = FRAME_SAMPLES) => {
  const out = new Float32Array(n);
  for (let i = 0; i < n; i++) out[i] = buf.readInt16LE(off + i * 2) / 32768;
  return out;
};
const floatToS16 = (f) => {
  const b = Buffer.alloc(f.length * 2);
  for (let i = 0; i < f.length; i++) b.writeInt16LE(Math.max(-32768, Math.min(32767, Math.round(f[i] * 32768))), i * 2);
  return b;
};

// 48 kHz mono PCM -> 20 ms Opus packets (what oggOpus() packs into a clip; Discord's packets are the same shape).
export function opusEncoder(OpusScript = require("opusscript")) {
  const enc = new OpusScript(MIC_RATE, 1, OpusScript.Application.VOIP);
  try { enc.setBitrate(32000); } catch {}
  return (frame) => Buffer.from(enc.encode(floatToS16(frame), FRAME_SAMPLES));
}

/* ---------------- the keyword spotter ---------------- */
// kws-model/: encoder/decoder/joiner (int8) + tokens.txt from sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01,
// fetched by the release build. kws/keywords.txt (in git) has "Hey Lore" spelled in that model's word pieces.
export function makeSpotter(dir, keywordsFile, { sherpa = null, threshold = 0.25, score = 1.0 } = {}) {
  if (!dir || !existsSync(join(dir, "tokens.txt")) || !existsSync(keywordsFile)) return null;
  const files = readdirSync(dir), pick = (p) => files.find((f) => f.startsWith(p) && f.endsWith(".int8.onnx")) || files.find((f) => f.startsWith(p) && f.endsWith(".onnx"));
  const [encoder, decoder, joiner] = ["encoder", "decoder", "joiner"].map(pick);
  if (!encoder || !decoder || !joiner) return null;
  const lib = sherpa || require("sherpa-onnx-node");
  const kws = new lib.KeywordSpotter({
    featConfig: { sampleRate: 16000, featureDim: 80 },
    modelConfig: { transducer: { encoder: join(dir, encoder), decoder: join(dir, decoder), joiner: join(dir, joiner) }, tokens: join(dir, "tokens.txt"), numThreads: 1, provider: "cpu", debug: 0 },
    keywordsFile, keywordsThreshold: threshold, keywordsScore: score, numTrailingBlanks: 1, maxActivePaths: 4,
  });
  const stream = kws.createStream();
  // feed() returns true when "Hey Lore" was just heard.
  return {
    feed(samples) {
      stream.acceptWaveform({ sampleRate: MIC_RATE, samples });
      let hit = false;
      while (kws.isReady(stream)) { kws.decode(stream); if (kws.getResult(stream).keyword) { hit = true; kws.reset(stream); } }
      return hit;
    },
    // Quiet between bursts: a little silence so the spotter finishes the last word, then nothing until the next.
    flush() { this.feed(new Float32Array(MIC_RATE / 5)); },
  };
}

/* ---------------- campaign-name hints ---------------- */
// Names (from Initia, src/voice.js campaignNames) -> a hotwords file for the streaming recognizer. Upper case: the
// model's word pieces are. Only plain words; at most 100.
export function hotwordsText(names) {
  const seen = new Set(), out = [];
  for (const n of names || []) {
    const w = String(n || "").toUpperCase().replace(/[^A-Z' ]+/g, " ").replace(/\s+/g, " ").trim();
    if (w.length < 3 || w.length > 40 || seen.has(w)) continue;
    seen.add(w); out.push(w);
    if (out.length >= 100) break;
  }
  return out.join("\n") + (out.length ? "\n" : "");
}

/* ---------------- a mic that arrives already noise-gated ---------------- */
// Some inputs (a mixer app's virtual "Chat Mix"/"Stream Mix", a noise gate filter) hand Windows pure digital silence
// between words and open late, so the soft start of a word never reaches us: "switch" became "push", "Hey" lost its
// "h" ("Paylure"), 2026-12-03. Nothing here can put those sounds back; we spot it and say so, so the Director can pick
// the raw mic in the tray. A real mic never gives (near) exact zeros: its hiss is always there.
const SILENT = 1.5 / 32768; // within a bit of zero: no hiss at all
export class GatedInput {
  constructor({ minZeroFrames = 5, onsetDb = -45, needed = 3 } = {}) { Object.assign(this, { minZeroFrames, onsetDb, needed }); this.zeros = 0; this.hard = 0; }
  // One frame (Float32) in; true once the input looks gated.
  push(frame) {
    let sum = 0, zero = true;
    for (let i = 0; i < frame.length; i++) { const v = frame[i]; if (v > SILENT || v < -SILENT) zero = false; sum += v * v; }
    if (zero) { this.zeros++; return this.gated; }
    // Speech straight out of digital silence, with no quiet hiss in between: a gate upstream just opened.
    if (this.zeros >= this.minZeroFrames && db(Math.sqrt(sum / frame.length)) > this.onsetDb) this.hard++;
    this.zeros = 0;
    return this.gated;
  }
  get gated() { return this.hard >= this.needed; }
}

/* ---------------- one burst of the Director's speech -> one clip ---------------- */
// MicEar takes the raw pipe bytes, gates them, feeds the spotter and the LocalEar, and builds clips. onClip({ t, d,
// packets, local, discord }) when a clip ends; `local` is set when the LocalEar cut it (an order or a note), and
// `discord` says whether Discord heard the Director during it. The caller decides what goes up.
export const SILENCE_MS = 1000, MAX_CLIP_MS = 30_000, MIN_PACKETS = 10;
export class MicEar {
  constructor({ ear, spotter = null, encode, onClip, onTalking = () => {}, onGated = () => {}, heardOnDiscord = () => false, now = () => Date.now(), primedMs = () => 8000 }) {
    Object.assign(this, { ear, spotter, encode, onClip, onTalking, onGated, heardOnDiscord, now, primedMs });
    this.gate = new Gate(); this.gatedIn = new GatedInput(); this.rest = Buffer.alloc(0); this.clip = null; this.lastVoice = 0; this.lastData = 0; this.talking = false;
  }
  // Raw s16le mono from the pipe, any length.
  data(chunk) {
    this.lastData = this.now();
    let buf = this.rest.length ? Buffer.concat([this.rest, chunk]) : chunk, i = 0;
    for (; i + FRAME_BYTES <= buf.length; i += FRAME_BYTES) this.frame(s16ToFloat(buf, i));
    this.rest = Buffer.from(buf.subarray(i));
  }
  frame(f) {
    const wasGated = this.gatedIn.gated;
    if (this.gatedIn.push(f) && !wasGated) this.onGated();
    const wasOpen = this.gate.open;
    const out = this.gate.push(f);
    if (wasOpen && !this.gate.open) { this.spotter?.flush(); this.setTalking(false); }
    if (!out.length) return;
    if (!wasOpen) this.setTalking(true);
    for (const x of out) {
      const t = this.now();
      if (!this.clip) this.clip = { start: t, packets: [], samples: 0, local: null, cut: false, discord: false, finish: () => this.finish() };
      const c = this.clip;
      try { c.packets.push(this.encode(x)); c.samples += FRAME_SAMPLES; } catch {}
      if (this.heardOnDiscord(t)) c.discord = true;
      this.lastVoice = t;
      if (this.spotter) { try { if (this.spotter.feed(x)) this.ear.spotted(); } catch {} }
      this.ear.feed(x); // may end the sentence, and with it this clip (an order is cut right there)
      if (this.clip && this.clip.samples / 48 >= MAX_CLIP_MS) this.finish();
    }
  }
  setTalking(on) { if (on !== this.talking) { this.talking = on; this.onTalking(on); } }
  // Every 50 ms: end a clip after a second of quiet (longer while a bare "Hey Lore" waits for its order).
  tick() {
    const c = this.clip;
    if (!c) return;
    if (this.heardOnDiscord(this.now())) c.discord = true;
    if (this.now() - this.lastVoice >= (this.ear.primed ? this.primedMs() + 500 : SILENCE_MS)) this.finish();
  }
  finish() {
    const c = this.clip;
    if (!c || c.cut) return;
    c.cut = true; this.clip = null;
    if (c.packets.length >= MIN_PACKETS || c.local) this.onClip({ t: c.start, d: Math.round(c.samples / 48), packets: c.packets, local: c.local, discord: c.discord });
  }
}

/* ---------------- the settings Initia Bard writes, and the pipe ---------------- */
// mic.json (ears-data/, from Mic.cs): { on, pipe, beepLocal, backup, recordMuted, kwsThreshold, at }.
export function readMicConfig(file) {
  try { const c = JSON.parse(readFileSync(file, "utf8")); return c && typeof c === "object" ? c : {}; } catch { return {}; }
}

// Connects to Initia Bard's pipe while wanted; data goes to onData. healthy: audio arrived in the last 1.5 s.
export class MicLink {
  constructor({ log = () => {}, onData = () => {}, onState = () => {}, connect = (p) => net.connect(p), now = () => Date.now() } = {}) {
    Object.assign(this, { log, onData, onState, connectFn: connect, now });
    this.sock = null; this.pipe = null; this.lastData = 0; this.retryAt = 0; this.said = "";
  }
  get healthy() { return !!this.sock && this.lastData > 0 && this.now() - this.lastData < 1500; }
  want(pipe) {
    if (!pipe) return this.drop("off");
    if (this.sock && this.pipe === pipe) return;
    if (this.sock) this.drop("pipe changed");
    if (this.now() < this.retryAt) return;
    this.pipe = pipe;
    const s = this.connectFn(pipe);
    this.sock = s;
    s.on("connect", () => { this.say("Local mic: connected to Initia Bard"); this.onState(); });
    s.on("data", (c) => { this.lastData = this.now(); this.onData(c); });
    s.on("error", (e) => { this.say(`Local mic: ${e.code === "ENOENT" ? "Initia Bard's mic pipe isn't there" : e.message}`); });
    s.on("close", () => { if (this.sock === s) { this.sock = null; this.lastData = 0; this.retryAt = this.now() + 2000; this.onState(); } });
  }
  drop(why) {
    if (!this.sock) return;
    const s = this.sock; this.sock = null; this.lastData = 0;
    try { s.destroy(); } catch {}
    this.say(`Local mic: closed (${why})`); this.onState();
  }
  say(line) { if (line !== this.said) { this.said = line; this.log(line); } }
}

/* ---------------- the local copy ---------------- */
export function backupClip(dir, session, c, bytes) {
  try {
    const d = join(dir, String(session).replace(/[^a-z0-9]/gi, ""));
    mkdirSync(d, { recursive: true });
    writeFileSync(join(d, `${c.t}_${c.d}${c.local ? "_order" : ""}.ogg`), bytes);
    return true;
  } catch { return false; }
}
// Session folders untouched for BACKUP_DAYS go.
export function pruneBackups(dir, { now = Date.now(), days = BACKUP_DAYS } = {}) {
  let gone = 0;
  try {
    for (const f of readdirSync(dir)) {
      const p = join(dir, f);
      try { if (now - statSync(p).mtimeMs > days * 86_400_000) { rmSync(p, { recursive: true, force: true }); gone++; } } catch {}
    }
  } catch {}
  return gone;
}
