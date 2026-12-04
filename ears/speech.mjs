// Lore's speaking voice. Initia makes the audio (ElevenLabs, with the robot filter applied there) and keeps it as a
// WAV file; it sends us { t: "say", id, path } and we fetch that file and play it into the voice channel on the same
// player as the music (music.mjs mixes the two and ducks the music while Lore talks).
//   - WAV in: 16-bit PCM, mono or stereo, any common rate (Initia uses 24 kHz mono). Discord wants 48 kHz stereo,
//     so we resample (linear, plenty for speech) and cut it into 20 ms frames.
//   - Speech is never dropped or sped up the way live music is: every frame waits its turn.
export const FRAME = 3840;            // 20 ms of 48 kHz stereo s16le

export function parseWav(buf) {
  if (!Buffer.isBuffer(buf)) buf = Buffer.from(buf);
  if (buf.length < 12 || buf.toString("ascii", 0, 4) !== "RIFF" || buf.toString("ascii", 8, 12) !== "WAVE") throw new Error("not a WAV file");
  let fmt = null, data = null;
  for (let i = 12; i + 8 <= buf.length;) {
    const id = buf.toString("ascii", i, i + 4), len = buf.readUInt32LE(i + 4), body = i + 8;
    if (id === "fmt ") fmt = { format: buf.readUInt16LE(body), channels: buf.readUInt16LE(body + 2), rate: buf.readUInt32LE(body + 4), bits: buf.readUInt16LE(body + 14) };
    else if (id === "data") { data = buf.subarray(body, Math.min(buf.length, body + len)); break; }
    i = body + len + (len & 1);
  }
  if (!fmt || !data) throw new Error("WAV without fmt or data");
  if (fmt.format !== 1 || fmt.bits !== 16) throw new Error("only 16-bit PCM WAV is supported");
  if (fmt.channels < 1 || fmt.channels > 2 || fmt.rate < 8000 || fmt.rate > 48000) throw new Error("unsupported WAV layout");
  const n = Math.floor(data.length / (2 * fmt.channels));
  const mono = new Float32Array(n);
  for (let k = 0; k < n; k++) {
    let s = 0;
    for (let c = 0; c < fmt.channels; c++) s += data.readInt16LE((k * fmt.channels + c) * 2);
    mono[k] = s / fmt.channels;
  }
  return { rate: fmt.rate, samples: mono };
}

// Mono samples at any rate -> 48 kHz stereo s16le, as whole 20 ms frames (the last one padded with silence).
export function toFrames({ rate, samples }, gain = 1) {
  const outN = Math.ceil(samples.length * 48000 / rate);
  const frames = Math.max(1, Math.ceil(outN / 960));
  const out = Buffer.alloc(frames * FRAME);
  const step = rate / 48000;
  for (let j = 0; j < outN; j++) {
    const x = j * step, i = Math.floor(x), f = x - i;
    const a = samples[i] ?? 0, b = samples[i + 1] ?? a;
    const v = Math.max(-32768, Math.min(32767, Math.round((a + (b - a) * f) * gain)));
    out.writeInt16LE(v, j * 4); out.writeInt16LE(v, j * 4 + 2);
  }
  const list = [];
  for (let i = 0; i < frames; i++) list.push(out.subarray(i * FRAME, (i + 1) * FRAME));
  return list;
}

// "Ready": one short rising chirp, made here so it plays the instant the Director pauses after "Hey Lore". Different
// from Initia's "done" beep (two tones, src/speak.js).
export function readyBeep({ rate = 24000, amp = 0.2 } = {}) {
  const len = Math.round(rate * 0.09), fade = Math.round(rate * 0.006), samples = new Float32Array(len);
  let ph = 0;
  for (let j = 0; j < len; j++) {
    const f = 740 + (1180 - 740) * (j / len); ph += 2 * Math.PI * f / rate;
    samples[j] = Math.sin(ph) * amp * 32767 * Math.min(1, j / fade, (len - j) / fade);
  }
  return toFrames({ rate, samples });
}

// One 20 ms frame: music at musicGain plus speech at full level, clipped. Either may be missing.
export function mixFrame(music, speech, musicGain) {
  const out = Buffer.alloc(FRAME);
  for (let i = 0; i < FRAME; i += 2) {
    const m = music ? music.readInt16LE(i) * musicGain : 0;
    const s = speech ? speech.readInt16LE(i) : 0;
    out.writeInt16LE(Math.max(-32768, Math.min(32767, Math.round(m + s))), i);
  }
  return out;
}

// A WAV that arrives in pieces (Initia streams Lore's speech, ears 1.10.0): feed it chunks as they come, get whole 20 ms
// frames back as soon as there are enough samples. Exactly what parseWav + toFrames give for the whole file: the same
// linear resampling, the last frame padded with silence at end(). The header may say "unknown length" (0xFFFFFFFF).
export class WavStream {
  constructor(gain = 1) { this.gain = gain; this.head = Buffer.alloc(0); this.fmt = null; this.odd = null; this.s = []; this.base = 0; this.j = 0; this.out = []; }
  push(chunk) {
    let buf = Buffer.isBuffer(chunk) ? chunk : Buffer.from(chunk);
    if (!this.fmt) {
      this.head = Buffer.concat([this.head, buf]);
      const h = this.header();
      if (!h) { if (this.head.length > 4096) throw new Error("WAV without fmt or data"); return []; }
      buf = this.head.subarray(h); this.head = null;
    }
    if (this.odd) { buf = Buffer.concat([this.odd, buf]); this.odd = null; }
    const step = 2 * this.fmt.channels, n = Math.floor(buf.length / step);
    for (let k = 0; k < n; k++) {
      let v = 0;
      for (let c = 0; c < this.fmt.channels; c++) v += buf.readInt16LE((k * this.fmt.channels + c) * 2);
      this.s.push(v / this.fmt.channels);
    }
    if (buf.length > n * step) this.odd = Buffer.from(buf.subarray(n * step));
    return this.emit(false);
  }
  end() { return this.fmt ? this.emit(true) : []; }
  header() {
    const b = this.head;
    if (b.length < 12) return 0;
    if (b.toString("ascii", 0, 4) !== "RIFF" || b.toString("ascii", 8, 12) !== "WAVE") throw new Error("not a WAV file");
    for (let i = 12; i + 8 <= b.length;) {
      const id = b.toString("ascii", i, i + 4), len = b.readUInt32LE(i + 4), body = i + 8;
      if (id === "fmt ") {
        if (b.length < body + 16) return 0;
        this.pendingFmt = { format: b.readUInt16LE(body), channels: b.readUInt16LE(body + 2), rate: b.readUInt32LE(body + 4), bits: b.readUInt16LE(body + 14) };
      } else if (id === "data") {
        const f = this.pendingFmt;
        if (!f) throw new Error("WAV without fmt or data");
        if (f.format !== 1 || f.bits !== 16) throw new Error("only 16-bit PCM WAV is supported");
        if (f.channels < 1 || f.channels > 2 || f.rate < 8000 || f.rate > 48000) throw new Error("unsupported WAV layout");
        this.fmt = f; this.rate = f.rate;
        return body;
      }
      i = body + len + (len & 1);
    }
    return 0;
  }
  // Output sample j sits at input position j * rate / 48000; it needs the sample after it unless this is the end.
  emit(last) {
    const step = this.rate / 48000, total = this.base + this.s.length;
    const limit = last ? Math.ceil(total / step) : Infinity;
    let i, f;
    for (;; this.j++) {
      if (this.j >= limit) break;
      const x = this.j * step; i = Math.floor(x); f = x - i;
      if (i >= total || (!last && i + 1 >= total)) break;
      const a = this.s[i - this.base] ?? 0, b = this.s[i + 1 - this.base] ?? a;
      const v = Math.max(-32768, Math.min(32767, Math.round((a + (b - a) * f) * this.gain)));
      if (!this.cur) { this.cur = Buffer.alloc(FRAME); this.at = 0; }
      this.cur.writeInt16LE(v, this.at); this.cur.writeInt16LE(v, this.at + 2); this.at += 4;
      if (this.at === FRAME) { this.out.push(this.cur); this.cur = null; }
    }
    // Forget samples no output needs any more.
    const keep = Math.max(0, Math.floor(this.j * step) - this.base);
    if (keep > 4096) { this.s = this.s.slice(keep); this.base += keep; }
    if (last && this.cur) { this.out.push(this.cur); this.cur = null; }
    if (last && total === 0 && !this.emitted) this.out.push(Buffer.alloc(FRAME));
    const o = this.out; this.out = []; if (o.length) this.emitted = true;
    return o;
  }
}
