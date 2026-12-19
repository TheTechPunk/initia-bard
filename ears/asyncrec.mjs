// The speech model in its own thread (worker_threads), for the Director's Discord track.
// Live game 2026-12-18 on the cloud box: decode() ran on the main thread and held it 50-450 ms every time the Director
// spoke, so the music's packets to Discord went out late and in bursts (everyone heard it stutter). LocalEar keeps
// calling the same recognizer methods; here they only post audio to the worker and read back the newest result.
//   - acceptWaveform: audio goes to the worker (transferred, no copy); the worker decodes all it can at once.
//   - getResult / isEndpoint: the newest words the worker reported. A finished sentence is queued, so a newer partial
//     can't hide it; reset() takes it off the queue (the worker already started the next sentence on its own).
//   - isReady is always false and decode() does nothing: the work happens in the worker.
import { Worker } from "node:worker_threads";

export class AsyncRecognizer {
  constructor(model, { threads = 2, log = () => {}, onFail = () => {}, WorkerClass = Worker } = {}) {
    this.streams = new Map(); this.next = 1; this.log = log;
    this.worker = new WorkerClass(new URL("./recworker.mjs", import.meta.url), { workerData: { model, threads } });
    this.worker.on("message", (m) => this.onMessage(m));
    // If the thread dies (model won't load, crash), hand back to the main-thread recognizer so Hey Lore keeps working.
    let failed = false;
    const fail = (why) => { if (failed) return; failed = true; log("Speech thread stopped (" + why + "), back to the main thread"); onFail(); };
    this.worker.on("error", (e) => fail(e.message));
    this.worker.on("exit", (code) => fail("exit " + code));
    this.worker.unref?.();
  }
  onMessage(m) {
    const st = this.streams.get(m.id);
    if (!st) return;
    if (m.endpoint) st.finals.push(m.text); else st.partial = m.text;
  }
  createStream() {
    const id = this.next++;
    const st = { id, partial: "", finals: [], acceptWaveform: ({ samples }) => {
      const f = samples instanceof Float32Array ? samples : Float32Array.from(samples);
      const copy = f.byteOffset === 0 && f.byteLength === f.buffer.byteLength ? f : f.slice();
      this.worker.postMessage({ op: "accept", id, samples: copy }, [copy.buffer]);
    } };
    this.streams.set(id, st);
    this.worker.postMessage({ op: "stream", id });
    return st;
  }
  isReady() { return false; }
  decode() {}
  getResult(st) { return { text: st.finals.length ? st.finals[0] : st.partial }; }
  isEndpoint(st) { return st.finals.length > 0; }
  reset(st) { if (st.finals.length) st.finals.shift(); else { st.partial = ""; this.worker.postMessage({ op: "reset", id: st.id }); } }
}
