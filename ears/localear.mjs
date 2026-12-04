// Lore hears the Director locally (the Director, 2026-12-03: "Lore listens to me locally for snappier response").
//
// Before: a clip ended only after a full second of silence, was uploaded, and only then transcribed in the cloud,
// so "Hey Lore, you're dismissed" took 5-7 s. Now the Director's own track also runs through an offline streaming
// recognizer on this PC (sherpa-onnx, a small English Zipformer model shipped in model/). It follows the words as
// they're spoken, and knows the sentence ended about half a second after the Director stops. When that sentence has
// "Hey Lore" in it, the clip is cut right there and uploaded with the local text attached: Initia acts on it at once,
// and still transcribes the clip in the cloud (better with names) for the record and for questions.
//
// Only the Director's track, only while recording; nobody else's audio goes through here. If the model or the
// native module is missing, everything works as before (cloud only).
import { existsSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { createRequire } from "node:module";

const require = createRequire(import.meta.url);
export const RATE = 48000;
export const TRAILING_MS = 550;       // the sentence ended: this much quiet after words
const FILL_GAP_MS = 60;               // Discord sends nothing while you're quiet: feed silence after this long

// Lenient on purpose: the local model is small and "Lore" comes out many ways. A false hit only cuts a clip early and
// attaches text; Initia checks the wake words again with its own rules.
const WAKE = /\b(?:hey|hi|hay|okay|ok|pey|pay)\s+(?:lore|lor|laura|lora|loar|lord|law|lower|lure|lorry|laurie|lori|lorra|lorre|lauren|floor|lor[ae]?s?)\b|\ballure\b|\bp[ae][yi]?lou?re?\b|\bhey\s?lor|\bhe\s?lore\b/;
export const hasWake = (text) => WAKE.test(String(text || "").toLowerCase());
// "Hey Lore" and nothing after it (yet).
// A stray "and" / "um" after the wake (2026-12-03: "hey lore and" ran as an order, and the real one, "play some music",
// came next on its own) is still just the wake.
const STRAY = /\b(?:and|um+|uh+|er+|erm|so|the|a|an|okay|ok|yeah|oh|hmm+|like|now|well)\b/g;
export function wakeOnly(text) {
  const t = String(text || "").toLowerCase(), m = WAKE.exec(t);
  return !!m && !t.slice(m.index + m[0].length).replace(/^[a-z]*/, "").replace(STRAY, " ").replace(/[^a-z0-9]/g, ""); // "heylore": the rest of the word too
}

// Two steps (the Director, 2026-12-03): "Hey Lore", a short pause, a beep says he's ready, then the order. After READY_MS
// of quiet behind a bare "Hey Lore" the ready beep plays; the order may then start up to PRIMED_MS later, and reaches
// onFinal as one sentence ("hey lore <order>"). "Hey Lore, <order>" in one breath works as before.
export const READY_MS = 300;

// The keyword spotter (mic.mjs, local mic only) heard "Hey Lore", but the small recognizer wrote it as something else
// ("PEYLORE", "LAW", "HAY LOR") or dropped it: put the wake words back in front, and drop the misheard ones. Only the
// first two words can be the wake, and only words that sound like "Lore" (or a lone "hey") are dropped.
const LOREISH = /^(?:[a-z]*l(?:o|aw|au|ow|u)[a-z]*|hey|hay|he|hi|pay|pey|a|ok|okay)$/;
export function fixWake(text) {
  const t = String(text || "").toLowerCase().trim();
  // Wake words the text match knows, near the start: written the one way Initia's own check reads (src/voicecmd.js).
  const m = WAKE.exec(t);
  if (m && t.slice(0, m.index).split(/\s+/).filter(Boolean).length <= 2) return ["hey lore", t.slice(m.index + m[0].length).replace(/^[a-z]*/, "").replace(/^[^a-z0-9]+/, "")].filter(Boolean).join(" ");
  const w = t.split(/\s+/).filter(Boolean);
  let cut = 0;
  for (let i = 0; i < Math.min(2, w.length); i++) { if (LOREISH.test(w[i])) cut = i + 1; else break; }
  return ["hey lore", ...w.slice(cut)].join(" ");
}
export const PRIMED_MS = 8000;

// The model directory shipped next to this file (or LORE_EAR_MODEL): encoder/decoder/joiner .onnx + tokens.txt.
export function findModel(dir) {
  if (!dir || !existsSync(join(dir, "tokens.txt"))) return null;
  const files = readdirSync(dir);
  const pick = (part) => files.find((f) => f.startsWith(part) && f.endsWith(".int8.onnx")) || files.find((f) => f.startsWith(part) && f.endsWith(".onnx"));
  const encoder = pick("encoder"), decoder = pick("decoder"), joiner = pick("joiner");
  return encoder && decoder && joiner ? { encoder: join(dir, encoder), decoder: join(dir, decoder), joiner: join(dir, joiner), tokens: join(dir, "tokens.txt"), bpeVocab: files.includes("bpe.vocab") ? join(dir, "bpe.vocab") : null } : null;
}

// hotwords (mic.mjs, the local mic only): a file of campaign names to lean towards. It needs the model's bpe.vocab
// (made by the release build) and the slower modified beam search; without either, plain greedy search as before.
export function makeRecognizer(model, { sherpa = null, threads = 2, hotwords = null, hotwordsScore = 1.5 } = {}) {
  const lib = sherpa || require("sherpa-onnx-node");
  const hot = hotwords && model.bpeVocab ? { decodingMethod: "modified_beam_search", maxActivePaths: 4, hotwordsFile: hotwords, hotwordsScore } : { decodingMethod: "greedy_search" };
  return new lib.OnlineRecognizer({
    featConfig: { sampleRate: 16000, featureDim: 80 },
    modelConfig: { transducer: { encoder: model.encoder, decoder: model.decoder, joiner: model.joiner }, tokens: model.tokens, numThreads: threads, provider: "cpu", debug: 0, ...(hot.hotwordsFile ? { modelingUnit: "bpe", bpeVocab: model.bpeVocab } : {}) },
    ...hot,
    enableEndpoint: true,
    rule1MinTrailingSilence: 2.4,               // nothing said at all
    rule2MinTrailingSilence: TRAILING_MS / 1000, // words, then this much quiet: the sentence is over
    rule3MinUtteranceLength: 30,
  });
}

// One speaker's live recognizer. feed() takes 48 kHz PCM (mono Float32), tick() fills the silences Discord leaves out
// and checks for the end of a sentence. onWake(text) fires once per sentence as soon as "Hey Lore" is heard;
// onReady(text) when a bare "Hey Lore" is followed by a pause (the ready beep); onFinal({ text, wake, startedAt,
// endedAt, primed?, wakeOnly? }) when the sentence ends (wakeOnly: "Hey Lore" and then nothing for PRIMED_MS).
export class LocalEar {
  constructor(recognizer, { onWake = () => {}, onReady = () => {}, onFinal = () => {}, onExpire = () => {}, onPartial = () => {}, now = () => Date.now() } = {}) {
    this.rec = recognizer; this.onWake = onWake; this.onReady = onReady; this.onFinal = onFinal; this.onExpire = onExpire; this.onPartial = onPartial; this.now = now;
    this.barged = false;
    this.readied = false; this.primed = null; this.kws = false; this.nextRec = null;
    this.stream = recognizer.createStream(); this.lastAudio = 0; this.lastFed = 0; this.startedAt = 0; this.woke = false; this.text = "";
  }
  feed(samples) {
    const t = this.now();
    if (!this.startedAt) this.startedAt = t;
    this.fillTo(t - samples.length / (RATE / 1000)); // a gap before this packet was silence
    this.stream.acceptWaveform({ sampleRate: RATE, samples });
    this.lastAudio = this.lastFed = t;
    this.step();
  }
  // Silence for the time since the last packet, so the recognizer sees the pause and can end the sentence.
  fillTo(t) {
    if (!this.lastFed || t - this.lastFed < FILL_GAP_MS) return;
    const ms = Math.min(t - this.lastFed, 2000);
    this.stream.acceptWaveform({ sampleRate: RATE, samples: new Float32Array(Math.round(ms * RATE / 1000)) });
    this.lastFed = t;
  }
  // The Stream Deck (Lore Local API, deck.mjs): a tap on the Lore key primes the ear as if "Hey Lore" had been said, so
  // the next sentence (within ms) is the order. note: the Mark key; the next sentence (within ms) is a spoken note,
  // never an order. Nothing said in time: the window closes quietly (onExpire), with no bare "Hey Lore" sent.
  // cloud: Initia heard a bare "Hey Lore" this PC missed (ears 1.7.7): same window, the face shows it.
  prime({ ms = PRIMED_MS, note = false, cloud = false } = {}) {
    const t = this.now();
    // Talking already when the Mark key is pressed: that sentence is the note.
    if (note && this.lastAudio && this.text) { this.noteNow = true; return; }
    this.primed = { at: t, startedAt: t, endedAt: t, tap: true, note, ms, cloud };
  }
  // The keyword spotter heard "Hey Lore" in this sentence (mic.mjs): it counts as woken whatever the words say.
  spotted() {
    this.kws = true;
    if (!this.woke) { this.woke = true; this.onWake(this.text ? `${this.text.toLowerCase()} (spotted)` : "hey lore (spotted)"); }
  }
  // A new recognizer (campaign-name hints arrived, mic.mjs): used from the next sentence on.
  useRecognizer(rec) { if (rec) this.nextRec = rec; if (!this.text && !this.lastAudio) this.swapRec(); }
  swapRec() { if (!this.nextRec) return; this.rec = this.nextRec; this.nextRec = null; this.stream = this.rec.createStream(); }
  // Barge-in (bargein.mjs): the Director cut Lore off with this sentence, so it's the order, as if "Hey Lore" came first.
  barge() { this.barged = true; }
  cancel() { const had = !!this.primed; this.primed = null; this.noteNow = false; return had; }
  get primedMs() { return this.primed?.ms || PRIMED_MS; }
  tick() {
    const now = this.now();
    // Primed, and the order never came: hand over the bare "Hey Lore" (the cloud path waits for the next line).
    if (this.primed && !this.lastAudio && now - this.primed.at > this.primedMs) {
      const p = this.primed; this.primed = null;
      if (p.tap) this.onExpire(p);
      else this.onFinal({ text: "hey lore", wake: true, wakeOnly: true, startedAt: p.startedAt, endedAt: p.endedAt });
    }
    if (!this.lastAudio) return;
    this.fillTo(now);
    this.step();
    if (!this.readied && this.lastAudio && now - this.lastAudio >= READY_MS && (wakeOnly(this.text) || (this.kws && wakeOnly(fixWake(this.text))))) { this.readied = true; this.onReady(this.text); }
  }
  step() {
    while (this.rec.isReady(this.stream)) this.rec.decode(this.stream);
    const text = this.rec.getResult(this.stream).text.trim();
    if (text !== this.text) { this.text = text; if (!this.woke && hasWake(text)) { this.woke = true; this.onWake(text); } if (text) this.onPartial(text, this.startedAt, this); }
    if (this.rec.isEndpoint(this.stream)) {
      const out = { text: this.kws ? fixWake(text) : text.toLowerCase(), wake: this.woke || hasWake(text), startedAt: this.startedAt, endedAt: this.lastAudio };
      if (this.kws) out.spotted = true;
      const readied = this.readied, barged = this.barged;
      this.barged = false;
      this.rec.reset(this.stream);
      this.text = ""; this.woke = false; this.startedAt = 0; this.readied = false; this.kws = false;
      if (this.nextRec) this.swapRec();
      this.lastAudio = 0; // stop ticking until the next word (feed() fills the gap then)
      if (!out.text) return;
      // A spoken note after the Mark key: the words as said, never an order.
      if (this.noteNow || this.primed?.note) {
        const p = this.primed; this.primed = null; this.noteNow = false;
        this.onFinal({ ...out, wake: false, note: true, ...(p ? { startedAt: Math.min(out.startedAt || p.startedAt, p.startedAt) } : {}) });
        return;
      }
      // Lore was cut off by this sentence: it's the order (the cloud adds "Hey Lore" in front, as for a tap).
      if (barged && !this.primed && !wakeOnly(out.text)) {
        if (!hasWake(out.text)) out.text = `hey lore ${out.text}`;
        this.onFinal({ ...out, wake: true, tap: true, barge: true });
        return;
      }
      // A bare "Hey Lore": beep (if the pause didn't already), and the next sentence is the order.
      if (wakeOnly(out.text)) { if (!readied) this.onReady(out.text); this.primed = { at: this.now(), startedAt: out.startedAt, endedAt: out.endedAt }; return; }
      if (this.primed) {
        if (!hasWake(out.text)) out.text = `hey lore ${out.text}`;
        out.wake = true; out.primed = true; out.startedAt = this.primed.startedAt;
        if (this.primed.tap) out.tap = true;
        this.primed = null;
      }
      this.onFinal(out);
    }
  }
}

// Discord's Opus packets -> 48 kHz mono Float32, for the recognizer.
export function opusDecoder(OpusScript = require("opusscript")) {
  const dec = new OpusScript(RATE, 2, OpusScript.Application.VOIP);
  return (packet) => {
    const pcm = dec.decode(packet); // s16le, stereo interleaved
    const n = pcm.length / 4, out = new Float32Array(n);
    for (let i = 0; i < n; i++) out[i] = (pcm.readInt16LE(i * 4) + pcm.readInt16LE(i * 4 + 2)) / 65536;
    return out;
  };
}
