import test from "node:test";
import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import { AsyncRecognizer } from "./asyncrec.mjs";
import { LocalEar } from "./localear.mjs";

class FakeWorker extends EventEmitter { constructor() { super(); this.sent = []; } postMessage(m) { this.sent.push(m); } }

test("AsyncRecognizer: audio goes to the worker; a finished sentence isn't hidden by a newer partial", () => {
  let w = null;
  const r = new AsyncRecognizer({}, { WorkerClass: class extends FakeWorker { constructor() { super(); w = this; } } });
  const st = r.createStream();
  st.acceptWaveform({ samples: new Float32Array(960) });
  assert.equal(w.sent[0].op, "stream"); assert.equal(w.sent[1].op, "accept"); assert.equal(w.sent[1].samples.length, 960);
  w.emit("message", { id: st.id, text: "hey" });
  assert.equal(r.getResult(st).text, "hey"); assert.equal(r.isEndpoint(st), false);
  w.emit("message", { id: st.id, text: "hey lore play combat", endpoint: true });
  w.emit("message", { id: st.id, text: "and" }); // next sentence already started in the worker
  assert.equal(r.isEndpoint(st), true); assert.equal(r.getResult(st).text, "hey lore play combat");
  r.reset(st);
  assert.equal(r.isEndpoint(st), false); assert.equal(r.getResult(st).text, "and");
});

test("LocalEar on the AsyncRecognizer: wake, then the sentence ends with the order", () => {
  let w = null, t = 1000;
  const r = new AsyncRecognizer({}, { WorkerClass: class extends FakeWorker { constructor() { super(); w = this; } } });
  const got = { wake: null, final: null };
  const ear = new LocalEar(r, { onWake: (x) => { got.wake = x; }, onFinal: (f) => { got.final = f; }, now: () => t });
  ear.feed(new Float32Array(960));
  w.emit("message", { id: 1, text: "HEY LORE PLAY" });
  t += 20; ear.feed(new Float32Array(960));
  assert.equal(got.wake, "HEY LORE PLAY");
  w.emit("message", { id: 1, text: "HEY LORE PLAY COMBAT MUSIC", endpoint: true });
  t += 50; ear.tick();
  assert.equal(got.final.text, "hey lore play combat music"); assert.equal(got.final.wake, true);
});

test("AsyncRecognizer: a dead speech thread hands back once", () => {
  let w = null, fails = 0;
  new AsyncRecognizer({}, { onFail: () => fails++, WorkerClass: class extends FakeWorker { constructor() { super(); w = this; } } });
  w.emit("error", new Error("model missing")); w.emit("exit", 1);
  assert.equal(fails, 1);
});
