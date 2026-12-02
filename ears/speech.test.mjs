import test from "node:test";
import assert from "node:assert/strict";
import { parseWav, toFrames, mixFrame, FRAME } from "./speech.mjs";
import { Music, LivePcm } from "./music.mjs";

function wav(samples, rate = 24000, channels = 1) {
  const data = Buffer.alloc(samples.length * 2);
  samples.forEach((v, i) => data.writeInt16LE(v, i * 2));
  const h = Buffer.alloc(44);
  h.write("RIFF", 0); h.writeUInt32LE(36 + data.length, 4); h.write("WAVE", 8);
  h.write("fmt ", 12); h.writeUInt32LE(16, 16); h.writeUInt16LE(1, 20); h.writeUInt16LE(channels, 22);
  h.writeUInt32LE(rate, 24); h.writeUInt32LE(rate * channels * 2, 28); h.writeUInt16LE(channels * 2, 32); h.writeUInt16LE(16, 34);
  h.write("data", 36); h.writeUInt32LE(data.length, 40);
  return Buffer.concat([h, data]);
}

test("a 24 kHz mono WAV becomes 48 kHz stereo 20 ms frames", () => {
  const w = parseWav(wav(new Array(24000).fill(1000)));
  assert.equal(w.rate, 24000);
  const f = toFrames(w);
  assert.equal(f.length, 50); // one second
  assert.ok(f.every((x) => x.length === FRAME));
  assert.equal(f[10].readInt16LE(0), 1000); assert.equal(f[10].readInt16LE(2), 1000);
});

test("odd lengths are padded, stereo is folded to mono, junk is refused", () => {
  const f = toFrames(parseWav(wav([500, 700, 500, 700], 48000, 2)));
  assert.equal(f.length, 1);
  assert.equal(f[0].readInt16LE(0), 600);
  assert.equal(f[0].readInt16LE(8), 0); // padding
  assert.throws(() => parseWav(Buffer.from("hello world, not audio")));
});

test("the mix adds Lore's voice over music at the music's level, and clips", () => {
  const m = Buffer.alloc(FRAME), s = Buffer.alloc(FRAME);
  m.writeInt16LE(10000, 0); s.writeInt16LE(30000, 0); m.writeInt16LE(-2000, 2);
  const out = mixFrame(m, s, 0.5);
  assert.equal(out.readInt16LE(0), 32767);
  assert.equal(out.readInt16LE(2), -1000);
  assert.equal(mixFrame(null, s, 1).readInt16LE(0), 30000);
});

test("speech plays without music, then the player stops; the music is never captured for it", async () => {
  const asks = [], played = [];
  const m = new Music({ bard: (o) => asks.push(o) });
  m.player = { play: (r) => played.push(r), stop() {}, on() {} };
  m.attach({ subscribe() {} });
  assert.equal(m.active, false);
  let done = null; m.onSpoken = (id) => { done = id; };
  assert.equal(m.say(toFrames(parseWav(wav(new Array(2400).fill(500)))), { id: "hi-1" }), true); // 0.1 s
  assert.equal(m.active, true); assert.equal(played.length, 1);
  assert.equal(asks.filter((a) => a.music === "start").length, 0);
  assert.equal(m.target(), 0);
  const got = []; m.src.on("data", (c) => got.push(c));
  await new Promise((r) => setTimeout(r, 400));
  assert.equal(got.length, 5);
  assert.equal(done, "hi-1");
  assert.equal(m.active, false);
  clearInterval(m.timer);
});

test("with music on, Lore's voice ducks it hard and the music keeps going after", () => {
  const m = new Music({ bard: () => {} });
  m.player = { play() {}, stop() {}, on() {} };
  m.attach({ subscribe() {} });
  m.set({ on: true, volume: 100 });
  assert.equal(m.target(), 1);
  m.say([Buffer.alloc(FRAME)]);
  assert.ok(Math.abs(m.target() - 0.3) < 1e-9);
  assert.equal(m.hush(), true);
  assert.equal(m.target(), 1);
  assert.equal(m.say([Buffer.alloc(FRAME)]), true);
  m.detach();
  assert.equal(m.say([Buffer.alloc(FRAME)]), false); // not in a channel
  clearInterval(m.timer);
});

test("speech frames come out even when no music arrives", async () => {
  const s = new LivePcm({ gain: () => 0.5 });
  s.say([Buffer.alloc(FRAME, 1), Buffer.alloc(FRAME, 2)]);
  const got = []; s.on("data", (c) => got.push(c));
  await new Promise((r) => setImmediate(r));
  assert.equal(got.length, 2);
  s.destroy();
});
