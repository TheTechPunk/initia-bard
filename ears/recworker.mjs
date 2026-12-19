// The speech model's thread (asyncrec.mjs): decodes each stream as audio arrives and reports words and sentence ends.
import { parentPort, workerData } from "node:worker_threads";
import { makeRecognizer } from "./localear.mjs";

const rec = makeRecognizer(workerData.model, { threads: workerData.threads || 2 });
const streams = new Map();
parentPort.on("message", (m) => {
  if (m.op === "stream") { streams.set(m.id, { s: rec.createStream(), text: "" }); return; }
  const st = streams.get(m.id);
  if (!st) return;
  if (m.op === "reset") { rec.reset(st.s); st.text = ""; return; }
  if (m.op !== "accept") return;
  st.s.acceptWaveform({ sampleRate: 48000, samples: m.samples });
  while (rec.isReady(st.s)) rec.decode(st.s);
  const text = rec.getResult(st.s).text.trim();
  if (rec.isEndpoint(st.s)) {
    // A finished sentence (maybe empty): report it, and start the next one here right away.
    parentPort.postMessage({ id: m.id, text, endpoint: true });
    rec.reset(st.s); st.text = "";
    return;
  }
  if (text !== st.text) { st.text = text; parentPort.postMessage({ id: m.id, text }); }
});
