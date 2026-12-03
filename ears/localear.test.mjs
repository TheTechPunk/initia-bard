// Lore hears the Director locally (localear.mjs). The model test runs only where the speech model is in place
// (the release build downloads it into model/ first); the wake-word test always runs.
import { test } from "node:test";
import assert from "node:assert/strict";
import { existsSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { createRequire } from "node:module";
import { hasWake, findModel, makeRecognizer, LocalEar, RATE, TRAILING_MS } from "./localear.mjs";

test("wake words the small local model may write", () => {
  for (const t of ["HEY LORE YOU ARE DISMISSED", "hey laura play combat music", "okay lore", "hey lord switch up the track", "ALLURE PLAY TAVERN", "heylor stop"]) assert.ok(hasWake(t), t);
  for (const t of ["the lore of the north", "hey there", "explore the cave", "", "a law was passed"]) assert.equal(hasWake(t), false, t);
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
