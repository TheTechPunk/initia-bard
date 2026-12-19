import test from "node:test";
import assert from "node:assert/strict";
import { LivePcm, FRAME, gainFor, Music } from "./music.mjs";

test("LivePcm hands out whole 20 ms frames, whatever size the pipe delivers", async () => {
  const s = new LivePcm({ maxMs: 1000, startMs: 20 });
  s.feed(Buffer.alloc(FRAME + 100, 1));
  s.feed(Buffer.alloc(FRAME - 100, 2));
  const got = [];
  s.on("data", (c) => got.push(c.length));
  await new Promise((r) => setImmediate(r));
  assert.deepEqual(got, [FRAME, FRAME]);
  s.destroy();
});

test("LivePcm drops the oldest audio past the limit, so delay never builds up", () => {
  const s = new LivePcm({ maxMs: 100 }); // 5 frames
  for (let i = 0; i < 12; i++) s.feed(Buffer.alloc(FRAME, i));
  assert.equal(s.q.length, 5);
  assert.equal(s.dropped, 7);
  assert.equal(s.q[0][0], 7); // the newest five survive
  s.destroy();
});

test("LivePcm keeps a cushion: no music until START_MS waits, and a stall is counted and rebuilt", () => {
  let t = 0;
  const s = new LivePcm({ maxMs: 500, startMs: 100, now: () => t }); // 5 frames cushion
  const out = [];
  s.push = (c) => { out.push(c); return true; };
  s.wanted = true;
  for (let i = 0; i < 4; i++) s.feed(Buffer.alloc(FRAME, i));
  assert.equal(out.length, 0, "four frames is not enough to start");
  s.feed(Buffer.alloc(FRAME, 4));
  assert.equal(out.length, 5, "the fifth starts it, all five go");
  assert.equal(s.stalls, 1, "then the queue ran dry: one stall");
  t = 300;
  for (let i = 0; i < 5; i++) s.feed(Buffer.alloc(FRAME, 9));
  const st = s.stats();
  assert.equal(st.fed, 10); assert.equal(st.sent, 10); assert.equal(st.dropped, 0); assert.equal(st.stalls, 2); assert.equal(st.stallMs, 300);
  s.destroy();
});

test("LivePcm with a steady cushion never stalls", () => {
  const s = new LivePcm({ maxMs: 500, startMs: 100 });
  for (let i = 0; i < 6; i++) s.feed(Buffer.alloc(FRAME, i)); // not wanted yet: all wait
  const out = []; s.push = (c) => { out.push(c); return out.length % 1 === 0 && false; };
  // the player takes one frame per read; the capture brings one per read
  for (let n = 0; n < 50; n++) { s._read(); s.feed(Buffer.alloc(FRAME, 1)); }
  const st = s.stats();
  assert.equal(st.stalls, 0); assert.equal(st.dropped, 0); assert.equal(st.sent, 50);
  s.destroy();
});

test("volume slider is squared and clamped", () => {
  assert.equal(gainFor(0), 0);
  assert.equal(gainFor(100), 1);
  assert.equal(gainFor(50), 0.25);
  assert.equal(gainFor(250), 1);
  assert.equal(gainFor("x"), 0);
});

test("Music asks Initia Bard to record only while on and in the channel, and ducks under voices", () => {
  const asks = [];
  const m = new Music({ bard: (o) => asks.push(o) });
  m.set({ on: true, volume: 80, device: "CABLE Output" });
  assert.deepEqual(asks.filter((a) => a.music === "start"), []); // not in a channel yet
  assert.deepEqual(asks, [{ music: "device", device: "CABLE Output", at: 0 }]); // the pick is saved by Initia Bard
  const fakePlayer = { play() {}, stop() {}, on() {} };
  m.player = fakePlayer;
  m.attach({ subscribe() {} });
  assert.deepEqual(asks.at(-1), { music: "start", device: "CABLE Output", at: 0 });
  assert.ok(Math.abs(m.target() - 0.64) < 1e-9);
  m.voice(true);
  assert.ok(m.target() < 0.64 * 0.5);
  m.set({ duck: false });
  assert.ok(Math.abs(m.target() - 0.64) < 1e-9);
  m.set({ on: false });
  assert.deepEqual(asks.at(-1), { music: "stop" });
  assert.equal(m.status().player, "off");
  clearInterval(m.timer);
});

test("live PCM turns into Opus packets Discord can take (opusscript encoder)", async () => {
  const { createAudioResource, StreamType } = await import("@discordjs/voice");
  const s = new LivePcm({ maxMs: 1000 });
  const r = createAudioResource(s, { inputType: StreamType.Raw, inlineVolume: true });
  r.volume.setVolume(0.5);
  const tone = Buffer.alloc(FRAME * 10);
  for (let i = 0; i < tone.length / 4; i++) { const v = Math.round(Math.sin(i / 10) * 8000); tone.writeInt16LE(v, i * 4); tone.writeInt16LE(v, i * 4 + 2); }
  s.feed(tone);
  const packets = [];
  for (let i = 0; i < 50 && packets.length < 5; i++) { await new Promise((ok) => setTimeout(ok, 10)); let p; while ((p = r.playStream.read())) packets.push(p); }
  assert.ok(packets.length >= 5, `got ${packets.length} packets`);
  assert.ok(packets.every((p) => Buffer.isBuffer(p) && p.length > 0 && p.length < 1500));
  s.destroy();
});

test("device sync: Initia's pick goes to Initia Bard; a newer tray pick wins and goes to Initia once it's connected", async () => {
  const { writeFileSync, mkdtempSync } = await import("node:fs");
  const { join } = await import("node:path");
  const { tmpdir } = await import("node:os");
  const file = join(mkdtempSync(join(tmpdir(), "music-")), "audio.json");
  writeFileSync(file, JSON.stringify({ devices: ["CABLE Output (VB-Audio Virtual", "Voicemeeter Out B1"], chosen: "", chosenAt: 0 }));
  const asks = [], sent = []; let online = false;
  const m = new Music({ bard: (o) => asks.push(o), stateFile: file, toInitia: (o) => (online ? (sent.push(o), true) : false) });
  m.set({ device: "CABLE Output (VB-Audio Virtual", deviceAt: 1000 });
  assert.deepEqual(asks.at(-1), { music: "device", device: "CABLE Output (VB-Audio Virtual", at: 1000 });
  // Picked in the tray later.
  writeFileSync(file, JSON.stringify({ devices: [], chosen: "Voicemeeter Out B1", chosenAt: 2000 }));
  m.checkTray();
  assert.equal(m.cfg.device, "Voicemeeter Out B1");
  assert.equal(sent.length, 0); // Initia not connected yet: kept
  online = true; m.checkTray();
  assert.deepEqual(sent, [{ t: "musicDevice", device: "Voicemeeter Out B1", at: 2000 }]);
  // An older choice from Initia (sent before it heard about the tray pick) doesn't undo it.
  m.set({ device: "CABLE Output (VB-Audio Virtual", deviceAt: 1000 });
  assert.equal(m.cfg.device, "Voicemeeter Out B1");
  // A newer one from Initia does.
  m.set({ device: "", deviceAt: 3000 });
  assert.equal(m.cfg.device, "");
  assert.equal(m.status().chosen, "Voicemeeter Out B1");
  clearInterval(m.timer);
});

test("attach subscribes once: a second ready (from subscribing) doesn't subscribe again", async () => {
  const m = new Music({ log: () => {}, bard: () => {} });
  m.player = { play() {}, stop() {}, on() {} };
  let subs = 0; const conn = { state: { status: "ready" }, subscribe(p) { subs++; this.state = { ...this.state, subscription: { player: p } }; } };
  m.attach(conn); m.attach(conn);
  assert.equal(subs, 1);
});

test("listen: Initia's 'Hear Pocket Bard on this computer' goes to Lore Desktop; its answer shows in the status", async () => {
  const { writeFileSync, mkdtempSync } = await import("node:fs");
  const { join } = await import("node:path");
  const { tmpdir } = await import("node:os");
  const file = join(mkdtempSync(join(tmpdir(), "music-")), "audio.json");
  writeFileSync(file, JSON.stringify({ devices: ["Pocket Bard (direct)"], chosen: "", chosenAt: 0, direct: true, listen: false, listenAt: 5 }));
  const asks = [];
  const m = new Music({ bard: (o) => asks.push(o), stateFile: file });
  m.set({ listen: true, listenAt: 7000 });
  assert.deepEqual(asks.at(-1), { music: "listen", on: true, at: 7000 });
  m.set({ volume: 30 });
  assert.equal(asks.filter((a) => a.music === "listen").length, 1); // only when asked
  const s = m.status();
  assert.equal(s.direct, true); assert.equal(s.listen, false);
  clearInterval(m.timer);
});

test("sources: Initia's per-app switches (Pocket Bard, Spotify) go to Lore Desktop; its answer shows in the status", async () => {
  const { writeFileSync, mkdtempSync } = await import("node:fs");
  const { join } = await import("node:path");
  const { tmpdir } = await import("node:os");
  const file = join(mkdtempSync(join(tmpdir(), "music-")), "audio.json");
  writeFileSync(file, JSON.stringify({ devices: ["Pocket Bard (direct)"], direct: true,
    sources: { pb: { label: "Pocket Bard", capture: true, listen: true }, spotify: { label: "Spotify", capture: false, listen: true, problem: null }, "BAD KEY": {} } }));
  const asks = [];
  const m = new Music({ bard: (o) => asks.push(o), stateFile: file });
  m.set({ sources: { spotify: { capture: true }, pb: { listen: false }, "../x": { capture: true } }, sourcesAt: 9000 });
  const src = asks.filter((a) => a.music === "source");
  assert.deepEqual(src, [{ music: "source", key: "spotify", at: 9000, capture: true }, { music: "source", key: "pb", at: 9000, listen: false }]);
  const s = m.status();
  assert.deepEqual(Object.keys(s.sources), ["pb", "spotify"]);
  assert.equal(s.sources.spotify.capture, false); assert.equal(s.sources.pb.listen, true);
  clearInterval(m.timer);
});

test("Cushion: holds 3 packets before playing, rides out a late chunk, and re-primes after running dry", async () => {
  const { Cushion } = await import("./music.mjs");
  const src = []; const c = new Cushion(() => src.shift() || null);
  src.push("a"); assert.equal(c.read(), null);
  src.push("b"); assert.equal(c.read(), null);
  src.push("c"); assert.equal(c.read(), "a");
  assert.equal(c.read(), "b");          // the capture was late: nothing new, the cushion covers it
  src.push("d", "e");
  assert.equal(c.read(), "c"); assert.equal(c.read(), "d"); assert.equal(c.read(), "e");
  assert.equal(c.read(), null);         // dry: prime again
  src.push("f"); assert.equal(c.read(), null);
  assert.equal(c.read(), null); assert.equal(c.read(), null); assert.equal(c.read(), "f"); // a lone packet plays after 3 quiet reads
});
