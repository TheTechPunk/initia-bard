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
