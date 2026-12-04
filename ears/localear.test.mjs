// Lore hears the Director locally (localear.mjs). The model test runs only where the speech model is in place
// (the release build downloads it into model/ first); the wake-word test always runs.
import { test } from "node:test";
import assert from "node:assert/strict";
import { existsSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { createRequire } from "node:module";
import { hasWake, wakeOnly, fixWake, findModel, makeRecognizer, LocalEar, RATE, TRAILING_MS } from "./localear.mjs";

test("wake words the small local model may write", () => {
  for (const t of ["HEY LORE YOU ARE DISMISSED", "hey laura play combat music", "okay lore", "hey lord switch up the track", "ALLURE PLAY TAVERN", "heylor stop"]) assert.ok(hasWake(t), t);
  for (const t of ["the lore of the north", "hey there", "explore the cave", "", "a law was passed"]) assert.equal(hasWake(t), false, t);
});

test("a stray 'and' or 'um' after Hey Lore is still just the wake (2026-12-03: 'hey lore and' ran as an order)", () => {
  for (const t of ["hey lore", "hey lore and", "hey lore um", "hey lore uh and", "paylore", "pey lore", "hey lore okay"]) assert.ok(wakeOnly(t), t);
  for (const t of ["hey lore play some music", "hey lore and play some music", "hey lore next track"]) assert.equal(wakeOnly(t), false, t);
  assert.ok(wakeOnly(fixWake("pey and")), "spotted 'pey' + stray word");
  for (const t of ["pay the man", "the payload", "a pale horse"]) assert.equal(hasWake(t), false, t);
});

const dir = process.env.LORE_EAR_MODEL || join(import.meta.dirname, "model");
const model = findModel(dir);
test("the end of a sentence is found about half a second after the words stop, from Discord-style packets", { skip: !model && "no speech model here" }, () => {
  const require = createRequire(import.meta.url);
  const sherpa = require("sherpa-onnx-node");
  const wavPath = join(dir, "test_wavs", readdirSync(join(dir, "test_wavs")).find((f) => f.endsWith(".wav")));
  const wav = sherpa.readWave(wavPath);
  // To 48 kHz (what Discord gives us), by repeating samples: crude, but the recognizer only needs it intelligible.
  const k = RATE / wav.sampleRate, pcm = new Float32Array(Math.floor(wav.samples.length * k));
  for (let i = 0; i < pcm.length; i++) pcm[i] = wav.samples[Math.floor(i / k)];
  let clock = 1_000_000;
  const finals = [];
  const ear = new LocalEar(makeRecognizer(model, { sherpa }), { onFinal: (f) => finals.push({ ...f, at: clock }), now: () => clock });
  for (let i = 0; i + 960 <= pcm.length; i += 960) { ear.feed(pcm.subarray(i, i + 960)); clock += 20; }
  const spokeEnd = clock;
  // Discord sends nothing while it's quiet: only ticks.
  for (let t = 0; t < 2000 && !finals.length; t += 50) { clock += 50; ear.tick(); }
  assert.equal(finals.length, 1, "one sentence");
  assert.match(finals[0].text, /\w{3,}/);
  const after = finals[0].at - spokeEnd;
  assert.ok(after >= TRAILING_MS - 100 && after <= TRAILING_MS + 400, `ended ${after} ms after the words`);
});

// A recognizer that "hears" a script: each feed() moves to the next words; an endpoint when the script says so.
function scripted(script) {
  let i = -1, pending = null;
  return {
    createStream: () => ({ acceptWaveform: ({ samples }) => { if (samples.some((x) => x !== 0)) { i++; pending = script[i]; } } }),
    isReady: () => false, decode: () => {},
    getResult: () => ({ text: pending?.text || "" }),
    isEndpoint: () => !!pending?.end && pending.endNow?.(),
    reset: () => { pending = null; },
  };
}

test("two steps: 'Hey Lore', a pause, the ready beep, then the order arrives as one sentence", async () => {
  const { wakeOnly, READY_MS } = await import("./localear.mjs");
  assert.equal(wakeOnly("hey lore"), true); assert.equal(wakeOnly("heylore"), true); assert.equal(wakeOnly("hey laura"), true);
  assert.equal(wakeOnly("hey lore play tavern"), false); assert.equal(wakeOnly("the lore"), false);
  let clock = 1000, endNow = false;
  const rec = scripted([{ text: "HEY LORE", end: true, endNow: () => endNow }, { text: "DEAL FIVE DAMAGE TO THORN", end: true, endNow: () => endNow }]);
  const ready = [], finals = [];
  const ear = new LocalEar(rec, { onReady: (t) => ready.push({ t, at: clock }), onFinal: (f) => finals.push(f), now: () => clock });
  const loud = new Float32Array(960).fill(0.1);
  ear.feed(loud); const saidAt = clock;
  for (let k = 0; k < 10; k++) { clock += 50; ear.tick(); }
  assert.equal(ready.length, 1, "beeped once");
  assert.ok(ready[0].at - saidAt >= READY_MS && ready[0].at - saidAt < READY_MS + 100, "soon after the pause");
  endNow = true; clock += 50; ear.tick(); endNow = false; // the recognizer ends the bare "Hey Lore": now primed
  assert.equal(finals.length, 0);
  clock += 1500; ear.feed(loud); // the order, a second and a half later
  endNow = true; clock += 600; ear.tick();
  assert.equal(finals.length, 1);
  assert.equal(finals[0].text, "hey lore deal five damage to thorn");
  assert.equal(finals[0].primed, true); assert.equal(finals[0].wake, true);
  assert.equal(ready.length, 1, "no second beep");
});

test("two steps: 'Hey Lore' and then nothing hands over the bare wake after a while", async () => {
  const { PRIMED_MS } = await import("./localear.mjs");
  let clock = 1000, endNow = false;
  const finals = [];
  const ear = new LocalEar(scripted([{ text: "HEY LORE", end: true, endNow: () => endNow }]), { onFinal: (f) => finals.push(f), now: () => clock });
  ear.feed(new Float32Array(960).fill(0.1));
  endNow = true; clock += 600; ear.tick(); endNow = false;
  clock += PRIMED_MS + 100; ear.tick();
  assert.equal(finals.length, 1); assert.equal(finals[0].wakeOnly, true);
});

test("one breath: 'Hey Lore, play tavern' without a pause never beeps", () => {
  let clock = 1000, endNow = false;
  const ready = [], finals = [];
  const ear = new LocalEar(scripted([{ text: "HEY LORE PLAY TAVERN", end: true, endNow: () => endNow }]), { onReady: (t) => ready.push(t), onFinal: (f) => finals.push(f), now: () => clock });
  ear.feed(new Float32Array(960).fill(0.1));
  endNow = true; clock += 600; ear.tick();
  assert.deepEqual(ready, []);
  assert.equal(finals[0].text, "hey lore play tavern");
});

test("Stream Deck tap: the next sentence is the order, with no 'Hey Lore' said", async () => {
  let clock = 1000, endNow = false;
  const finals = [], expired = [];
  const ear = new LocalEar(scripted([{ text: "PLAY COMBAT MUSIC", end: true, endNow: () => endNow }]), { onFinal: (f) => finals.push(f), onExpire: (p) => expired.push(p), now: () => clock });
  ear.prime({ ms: 8000 });
  clock += 1200; ear.feed(new Float32Array(960).fill(0.1));
  endNow = true; clock += 600; ear.tick();
  assert.equal(finals.length, 1);
  assert.equal(finals[0].text, "hey lore play combat music");
  assert.equal(finals[0].wake, true); assert.equal(finals[0].tap, true);
  assert.equal(expired.length, 0);
});

test("Stream Deck tap with nothing said closes quietly: no bare 'Hey Lore' goes to Initia", () => {
  let clock = 1000;
  const finals = [], expired = [];
  const ear = new LocalEar(scripted([]), { onFinal: (f) => finals.push(f), onExpire: (p) => expired.push(p), now: () => clock });
  ear.prime({ ms: 8000 });
  clock += 7000; ear.tick(); assert.equal(expired.length, 0);
  clock += 1500; ear.tick();
  assert.equal(expired.length, 1); assert.deepEqual(finals, []);
  assert.equal(ear.primed, null);
});

test("Stream Deck tap, then a second tap cancels the window", () => {
  let clock = 1000, endNow = false;
  const finals = [];
  const ear = new LocalEar(scripted([{ text: "SOMETHING AT THE TABLE", end: true, endNow: () => endNow }]), { onFinal: (f) => finals.push(f), now: () => clock });
  ear.prime({ ms: 8000 });
  assert.equal(ear.cancel(), true);
  ear.feed(new Float32Array(960).fill(0.1)); endNow = true; clock += 600; ear.tick();
  assert.equal(finals.length, 1); assert.equal(finals[0].wake, false); assert.equal(finals[0].tap, undefined);
});

test("Mark key: the sentence inside the window is a note, never an order (even with 'Hey Lore' in it)", () => {
  let clock = 1000, endNow = false;
  const finals = [];
  const ear = new LocalEar(scripted([{ text: "HEY LORE ZHARIX TOOK THE SIGIL", end: true, endNow: () => endNow }]), { onFinal: (f) => finals.push(f), now: () => clock });
  ear.prime({ ms: 3000, note: true });
  clock += 800; ear.feed(new Float32Array(960).fill(0.1));
  endNow = true; clock += 600; ear.tick();
  assert.equal(finals.length, 1);
  assert.equal(finals[0].note, true); assert.equal(finals[0].wake, false);
  assert.equal(finals[0].text, "hey lore zharix took the sigil");
});

test("Mark key while already talking: that sentence is the note", () => {
  let clock = 1000, endNow = false;
  const finals = [];
  const ear = new LocalEar(scripted([{ text: "THE DOOR IS TRAPPED", end: true, endNow: () => endNow }]), { onFinal: (f) => finals.push(f), now: () => clock });
  ear.feed(new Float32Array(960).fill(0.1));
  ear.prime({ ms: 3000, note: true });
  endNow = true; clock += 600; ear.tick();
  assert.equal(finals.length, 1); assert.equal(finals[0].note, true);
});

test("Mark key with nothing said: the window closes quietly", () => {
  let clock = 1000;
  const finals = [], expired = [];
  const ear = new LocalEar(scripted([]), { onFinal: (f) => finals.push(f), onExpire: (p) => expired.push(p), now: () => clock });
  ear.prime({ ms: 3000, note: true });
  clock += 3100; ear.tick();
  assert.equal(expired.length, 1); assert.equal(expired[0].note, true); assert.deepEqual(finals, []);
});

test("barge-in: the sentence that cut Lore off is the order, with no 'Hey Lore' said", () => {
  let clock = 1000, endNow = false;
  const finals = [], partials = [];
  const ear = new LocalEar(scripted([{ text: "NO THE OTHER ONE", end: true, endNow: () => endNow }, { text: "THANKS EVERYONE", end: true, endNow: () => endNow }]), {
    onFinal: (f) => finals.push(f), onPartial: (t, at, e) => { partials.push(t); e.barge(); }, now: () => clock,
  });
  ear.feed(new Float32Array(960).fill(0.1));
  assert.deepEqual(partials, ["NO THE OTHER ONE"]);
  endNow = true; clock += 600; ear.tick(); endNow = false;
  assert.equal(finals.length, 1);
  assert.equal(finals[0].text, "hey lore no the other one");
  assert.equal(finals[0].wake, true); assert.equal(finals[0].tap, true); assert.equal(finals[0].barge, true);
  // Only that sentence: the next one is table talk again.
  const plain = new LocalEar(scripted([{ text: "THANKS EVERYONE", end: true, endNow: () => endNow }]), { onFinal: (f) => finals.push(f), now: () => clock });
  plain.feed(new Float32Array(960).fill(0.1)); endNow = true; clock += 600; plain.tick();
  assert.equal(finals[1].text, "thanks everyone"); assert.equal(finals[1].wake, false); assert.equal(finals[1].barge, undefined);
});

test("barge-in never turns a Mark note into an order", () => {
  let clock = 1000, endNow = false;
  const finals = [];
  const ear = new LocalEar(scripted([{ text: "THORN IS LOW ON HP", end: true, endNow: () => endNow }]), { onFinal: (f) => finals.push(f), onPartial: (t, at, e) => e.barge(), now: () => clock });
  ear.prime({ note: true, ms: 8000 });
  clock += 500; ear.feed(new Float32Array(960).fill(0.1));
  endNow = true; clock += 600; ear.tick();
  assert.equal(finals[0].note, true); assert.equal(finals[0].wake, false);
});
