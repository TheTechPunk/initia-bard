// Lore hears the Director's own mic (mic.mjs). The model tests run only where the models are in place (the release
// build downloads them first); everything else always runs.
import { test } from "node:test";
import assert from "node:assert/strict";
import { existsSync, mkdtempSync, readdirSync, utimesSync, mkdirSync } from "node:fs";
import { join } from "node:path";
import { tmpdir } from "node:os";
import { EventEmitter } from "node:events";
import { createRequire } from "node:module";
import { Gate, GatedInput, MicEar, MicLink, hotwordsText, backupClip, pruneBackups, makeSpotter, opusEncoder, FRAME_SAMPLES, FRAME_BYTES, MIC_RATE } from "./mic.mjs";
import { fixWake, wakeOnly, hasWake, LocalEar, findModel, makeRecognizer } from "./localear.mjs";
import { oggOpus, packetSamples } from "./ogg.mjs";

const tone = (amp) => { const f = new Float32Array(FRAME_SAMPLES); for (let i = 0; i < f.length; i++) f[i] = Math.sin(i / 7) * amp; return f; };
const hiss = (amp = 0.0005) => { const f = new Float32Array(FRAME_SAMPLES); for (let i = 0; i < f.length; i++) f[i] = (Math.random() - 0.5) * amp; return f; };

test("the gate passes speech (with the moment before it) and drops the room", () => {
  const g = new Gate();
  let passed = 0;
  for (let i = 0; i < 100; i++) passed += g.push(hiss()).length;   // two seconds of a quiet room
  assert.equal(passed, 0);
  const first = g.push(tone(0.2)); assert.equal(first.length, 0, "one loud frame isn't speech yet");
  const second = g.push(tone(0.2)); assert.ok(second.length >= 10, "opens with ~300 ms of what came before");
  for (let i = 0; i < 50; i++) assert.equal(g.push(tone(0.2)).length, 1);
  let tail = 0;
  for (let i = 0; i < 40; i++) tail += g.push(hiss()).length;
  assert.ok(g.open === false && tail >= 15 && tail <= 25, `closes ~400 ms after the words (${tail} frames)`);
});

test("a mic that arrives noise-gated (pure silence, then words at full volume) is spotted; a real mic's hiss never is", () => {
  const word = (g) => { for (let i = 0; i < 25; i++) g.push(tone(0.1)); };
  const gated = new GatedInput();
  for (let n = 0; n < 2; n++) { for (let i = 0; i < 20; i++) gated.push(new Float32Array(FRAME_SAMPLES)); word(gated); }
  assert.equal(gated.gated, false, "two words could be luck");
  for (let i = 0; i < 20; i++) gated.push(new Float32Array(FRAME_SAMPLES).fill(1 / 32768)); // one bit of dither is still "nothing"
  word(gated);
  assert.equal(gated.gated, true);
  const real = new GatedInput();
  for (let n = 0; n < 10; n++) { for (let i = 0; i < 20; i++) real.push(hiss(0.0005)); word(real); }
  assert.equal(real.gated, false);
  // a short dropout isn't a gate
  const blip = new GatedInput();
  for (let n = 0; n < 10; n++) { for (let i = 0; i < 3; i++) blip.push(new Float32Array(FRAME_SAMPLES)); word(blip); }
  assert.equal(blip.gated, false);
});

test("the keyword spotter's 'Hey Lore' puts the wake words back when the small model misheard them", () => {
  assert.equal(fixWake("PEYLORE HOW MUCH STAMINA"), "hey lore how much stamina");
  assert.equal(fixWake("LAW"), "hey lore");
  assert.equal(fixWake("HE LORE"), "hey lore");
  assert.equal(fixWake("LORD SWITCH UP THE TRACK"), "hey lore switch up the track");
  assert.equal(fixWake("PLAY COMBAT MUSIC"), "hey lore play combat music", "a swallowed wake: nothing dropped");
  assert.equal(fixWake(""), "hey lore");
  assert.equal(fixWake("hey lore play tavern"), "hey lore play tavern");
  assert.ok(wakeOnly(fixWake("PEYLO")));
  assert.ok(hasWake("helore stop") && !hasWake("the lore of the north"));
});

test("campaign names become a hotwords file: upper case, plain words, no repeats", () => {
  assert.equal(hotwordsText(["Zharix Pryor", "zharix pryor", "Sycar!", "Hey Lore", "a", "Thorn (companion)"]), "ZHARIX PRYOR\nSYCAR\nHEY LORE\nTHORN COMPANION\n");
  assert.equal(hotwordsText([]), "");
});

// A recognizer that "hears" a script, one line per burst of sound, ending a sentence when told to.
function scripted(lines) {
  let i = -1, cur = null, ended = false;
  return {
    createStream: () => ({ acceptWaveform: ({ samples }) => { if (samples.some((x) => Math.abs(x) > 0.01)) { if (!cur) { i++; cur = lines[i] || ""; } } else if (cur) ended = true; } }),
    isReady: () => false, decode: () => {},
    getResult: () => ({ text: cur || "" }),
    isEndpoint: () => ended,
    reset: () => { cur = null; ended = false; },
  };
}

function rig({ lines, discord = () => true, spot = () => false }) {
  let clock = 1_000_000;
  const clips = [], finals = [], talk = [];
  let mic;
  const ear = new LocalEar(scripted(lines), { now: () => clock, onFinal: (f) => { finals.push(f); const c = mic.clip; if ((f.wake || f.note) && c && !c.cut) { c.local = { text: f.text }; c.finish(); } } });
  mic = new MicEar({ ear, spotter: { feed: (x) => spot(x, clock), flush() {} }, encode: () => Buffer.from([0x78, 1, 2]), now: () => clock, heardOnDiscord: (t) => discord(t), onClip: (c) => clips.push(c), onTalking: (on) => talk.push(on) });
  const pcm = (f, ms) => { const b = Buffer.alloc((ms / 20) * FRAME_BYTES); for (let k = 0; k < ms / 20; k++) for (let i = 0; i < FRAME_SAMPLES; i++) b.writeInt16LE(Math.round(f()[i] * 32767), k * FRAME_BYTES + i * 2); return b; };
  const say = (ms) => { for (let t = 0; t < ms; t += 20) { mic.data(pcm(() => tone(0.3), 20)); clock += 20; if (t % 60 === 0) { ear.tick(); mic.tick(); } } };
  const quiet = (ms) => { for (let t = 0; t < ms; t += 20) { mic.data(pcm(() => hiss(), 20)); clock += 20; if (t % 60 === 0) { ear.tick(); mic.tick(); } } };
  return { say, quiet, clips, finals, talk, mic, ear };
}

test("table speech: one clip per burst, kept for the record only when Discord heard it too", () => {
  let heard = true;
  const r = rig({ lines: ["WE WALK INTO THE TAVERN", "OFF THE RECORD"], discord: () => heard });
  r.quiet(1000); r.say(1500); r.quiet(1500);
  heard = false; r.say(1200); r.quiet(1500);
  assert.equal(r.clips.length, 2);
  assert.equal(r.clips[0].discord, true); assert.equal(r.clips[1].discord, false, "Discord muted: not for the record");
  assert.ok(r.clips[0].d >= 1500 && r.clips[0].d <= 2200, `clip length ${r.clips[0].d}`);
  assert.deepEqual(r.talk, [true, false, true, false]);
});

test("'Hey Lore, …' is cut the moment the sentence ends and sent as an order, even with Discord muted", () => {
  const r = rig({ lines: ["HEY LORE PLAY COMBAT MUSIC"], discord: () => false });
  r.quiet(600); r.say(1500); r.quiet(300);
  assert.equal(r.finals.length, 1); assert.equal(r.finals[0].wake, true);
  assert.equal(r.clips.length, 1); assert.equal(r.clips[0].local.text, "hey lore play combat music");
});

test("the spotter's hit wakes Lore even when the words came out wrong", () => {
  let hitAt = 0;
  const r = rig({ lines: ["PEYLORE HOW MUCH STAMINA DOES ZHARIX HAVE"], spot: (_x, clock) => { if (!hitAt) { hitAt = clock; return false; } return clock - hitAt === 200; } });
  r.quiet(600); r.say(2000); r.quiet(300);
  assert.equal(r.finals[0].wake, true); assert.equal(r.finals[0].spotted, true);
  assert.equal(r.clips[0].local.text, "hey lore how much stamina does zharix have");
});

test("the pipe: connects while wanted, reports healthy only while audio flows, drops when unwanted", () => {
  let clock = 1000; const socks = [];
  const link = new MicLink({ now: () => clock, connect: (p) => { const s = new EventEmitter(); s.path = p; s.destroy = () => { s.destroyed = true; s.emit("close"); }; socks.push(s); return s; } });
  const got = [];
  link.onData = (c) => got.push(c.length);
  link.want("\\\\.\\pipe\\x");
  assert.equal(socks.length, 1); assert.equal(link.healthy, false);
  socks[0].emit("connect"); socks[0].emit("data", Buffer.alloc(1920));
  assert.equal(link.healthy, true); assert.deepEqual(got, [1920]);
  clock += 2000; assert.equal(link.healthy, false, "quiet pipe: not healthy (the ears go back to Discord)");
  link.want(null); assert.equal(socks[0].destroyed, true);
  link.want("\\\\.\\pipe\\x"); assert.equal(socks.length, 2, "wanted again: connects again");
  socks[1].emit("close"); // Initia Bard went away
  link.want("\\\\.\\pipe\\x"); assert.equal(socks.length, 2, "waits 2 s before trying again");
  clock += 2500; link.want("\\\\.\\pipe\\x"); assert.equal(socks.length, 3);
});

test("local copies: one .ogg per clip in the session's folder, old sessions pruned", () => {
  const dir = mkdtempSync(join(tmpdir(), "micbk-"));
  assert.ok(backupClip(dir, "vabc123", { t: 5, d: 900, local: { text: "x" } }, Buffer.from("OggS")));
  assert.deepEqual(readdirSync(join(dir, "vabc123")), ["5_900_order.ogg"]);
  mkdirSync(join(dir, "vold")); const old = (Date.now() - 40 * 86_400_000) / 1000; utimesSync(join(dir, "vold"), old, old);
  assert.equal(pruneBackups(dir), 1); assert.deepEqual(readdirSync(dir), ["vabc123"]);
});

test("Opus from the mic: 20 ms mono packets that make a valid clip", () => {
  const enc = opusEncoder();
  const pkts = Array.from({ length: 20 }, () => enc(tone(0.2)));
  assert.ok(pkts.every((p) => packetSamples(p) === 960));
  const ogg = oggOpus(pkts, { channels: 1 });
  assert.equal(ogg.toString("ascii", 0, 4), "OggS"); assert.equal(ogg[28 + 9], 1, "OpusHead says mono");
});

const kwsDir = process.env.LORE_KWS_MODEL || join(import.meta.dirname, "kws-model");
const kwsFile = join(import.meta.dirname, "kws", "keywords.txt");
test("the keyword spotter loads and stays quiet on ordinary speech", { skip: !existsSync(join(kwsDir, "tokens.txt")) && "no keyword model here" }, () => {
  const require = createRequire(import.meta.url);
  const sherpa = require("sherpa-onnx-node");
  const spot = makeSpotter(kwsDir, kwsFile, { sherpa });
  assert.ok(spot);
  const dir = process.env.LORE_EAR_MODEL || join(import.meta.dirname, "model");
  const wavs = join(dir, "test_wavs");
  if (!existsSync(wavs)) return;
  const wav = sherpa.readWave(join(wavs, readdirSync(wavs).find((f) => f.endsWith(".wav"))));
  const k = MIC_RATE / wav.sampleRate, pcm = new Float32Array(Math.floor(wav.samples.length * k));
  for (let i = 0; i < pcm.length; i++) pcm[i] = wav.samples[Math.floor(i / k)];
  let hits = 0;
  for (let i = 0; i + FRAME_SAMPLES <= pcm.length; i += FRAME_SAMPLES) if (spot.feed(pcm.subarray(i, i + FRAME_SAMPLES))) hits++;
  assert.equal(hits, 0);
});

test("with names as hotwords the recognizer still loads (needs bpe.vocab from the release build)", { skip: !(findModel(process.env.LORE_EAR_MODEL || join(import.meta.dirname, "model"))?.bpeVocab) && "no bpe.vocab here" }, async () => {
  const { writeFileSync } = await import("node:fs");
  const require = createRequire(import.meta.url);
  const file = join(mkdtempSync(join(tmpdir(), "hot-")), "hot.txt");
  writeFileSync(file, hotwordsText(["Zharix", "Sycar", "Hey Lore"]));
  const rec = makeRecognizer(findModel(process.env.LORE_EAR_MODEL || join(import.meta.dirname, "model")), { sherpa: require("sherpa-onnx-node"), hotwords: file });
  assert.ok(rec.createStream());
});
