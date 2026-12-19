// Lore's ears: records the Discord voice channel for Initia ("Lore at the table", Initia's src/voice.js).
//
// Initia Bard starts this with node.exe and the computer's Initia key. It never sees Lore's bot token:
//   1. It keeps a WebSocket open to Initia (/bard/ears/ws), which reaches Lore's own Discord connection.
//   2. When the Director starts listening, Lore's connection sends "join". The voice library asks to join through
//      that WebSocket (Lore's Gateway session sends it to Discord) and gets Discord's short-lived voice pass back.
//   3. Discord sends each speaker's audio separately, end-to-end encrypted (DAVE); the library decrypts it because
//      Lore is a member of the call. Only people Initia lists as opted in are kept; everyone else is dropped here.
//   4. Each burst of speech becomes a short .ogg clip, uploaded to /bard/ears/clip. Initia stores it in private
//      storage and transcribes it. A clip that can't be uploaded waits in a spool folder and is retried.
//   5. Lore's music (music.mjs): when the Director turns it on, Initia Bard records the PC's virtual audio device
//      (where Pocket Bard plays) into this program's input, and Lore plays it into the same voice channel. Discord
//      never sends a bot its own audio, so the music can't reach the transcript; Lore's own id is dropped anyway.
//   6. Lore's voice (speech.mjs): Initia sends { t: "say", id, path }; we fetch that WAV from Initia and Lore says it
//      on the same player, over the music (which dips while he talks). { t: "hush" } stops him mid-sentence.
import { joinVoiceChannel, EndBehaviorType, VoiceConnectionStatus } from "@discordjs/voice";
import WebSocket from "ws";
import { mkdirSync, readdirSync, readFileSync, unlinkSync, writeFileSync, appendFileSync, existsSync } from "node:fs";
import { join } from "node:path";
import { oggOpus, packetSamples } from "./ogg.mjs";
import { Music } from "./music.mjs";
import { parseWav, toFrames, readyBeep, WavStream } from "./speech.mjs";
import { LocalEar, findModel, makeRecognizer, opusDecoder, PRIMED_MS } from "./localear.mjs";
import { AsyncRecognizer } from "./asyncrec.mjs";
import { DeckLink } from "./deck.mjs";
import { Barge } from "./bargein.mjs";
import { MicEar, MicLink, makeSpotter, opusEncoder, readMicConfig, hotwordsText, backupClip, pruneBackups } from "./mic.mjs";
import { fileURLToPath } from "node:url";

export const VERSION = "1.12.0";
const BASE = (process.env.INITIA_URL || "https://app.initia-ds.com").replace(/\/+$/, "");
const KEY = process.env.INITIA_KEY || "";
const DIR = process.env.EARS_DIR || join(process.env.LOCALAPPDATA || process.cwd(), "InitiaBard", "ears-data");
const SPOOL = join(DIR, "spool");
const MAX_CLIP_MS = 30_000, SILENCE_MS = 1000, MIN_PACKETS = 10;
mkdirSync(SPOOL, { recursive: true });

const log = (...a) => {
  const line = `${new Date().toISOString()} ${a.join(" ")}`;
  console.log(line);
  try { appendFileSync(join(DIR, "ears.log"), line + "\n"); } catch {}
};
if (!KEY) { log("No Initia key (INITIA_KEY). Initia Bard starts the ears after pairing."); process.exit(2); }

const S = { director: process.env.DIRECTOR_ID || null, ws: null, adapter: null, server: null, conn: null, want: null, allow: new Set(), paused: false, clips: 0, failed: 0, state: "idle", backoff: 1000, bot: null, voiceOff: false };
// Hey Lore switched off in Initia (ears 1.12.0, the Director 2026-12-12: "disable voice commands entirely"): Initia
// sends {t:"voice", on} on connect and when the switch moves. Off = no wake, ready beep, "Processing.", listening face,
// barge-in, tap to talk or desk orders from this PC. Recording, the Mark key's notes and music carry on as before.
const voiceOff = () => S.voiceOff;
/* ---------------- Stream Deck keys (deck.mjs, Initia Bard's Lore Local API) ---------------- */
// talk: the Lore key, as if "Hey Lore" was said (ready beep, then the order). note: the Mark key; Initia Bard sends the
// mark's id a moment later (note.id) so the note lands on it. cancel: a second tap on the Lore key.
const note = { id: null, at: 0 };
const deck = new DeckLink({
  log,
  onCommand: (m) => {
    const ear = directorEar();
    if (m.cmd === "cancel") { if (ear?.cancel()) log("Tap to talk: cancelled"); deck.state({ face: "ready" }); return; }
    if (m.cmd === "note.id") { if (!note.at || Number(m.at) === note.at) note.id = m.markId ? String(m.markId).slice(0, 40) : null; return; }
    if (!ear) { log("Stream Deck: local listening is off, so the Lore and Mark keys can't open a window"); deck.state({ face: "ready" }); return; }
    if (m.cmd === "talk") {
      if (voiceOff()) { log("Tap to talk: Hey Lore voice commands are off in Initia"); deck.state({ face: "ready" }); return; }
      ear.prime({ ms: Math.max(2000, Math.min(15000, Number(m.ms) || PRIMED_MS)) });
      const ok = readyBeepNow();
      log(`Tap to talk${MIC.active ? " (local mic)" : ""}${ok ? " (ready beep)" : " (no beep: not in a voice channel)"}`);
      deck.state({ face: "listening" });
    } else if (m.cmd === "note") {
      note.id = null; note.at = Number(m.at) || Date.now();
      ear.prime({ ms: Math.max(1000, Math.min(10000, Number(m.ms) || 3000)), note: true });
      log("Mark: note window open");
    }
  },
}).start();

// Initia Bard reads "@bard {...}" lines on our output; it answers by writing the audio to our input.
const music = new Music({ log, bard: (o) => process.stdout.write("@bard " + JSON.stringify(o) + "\n"), input: (() => { try { return process.stdin; } catch { return null; } })(), stateFile: join(DIR, "audio.json"), onChange: () => report(), toInitia: (o) => toInitia(o) });
setInterval(() => music.checkTray(), 2000);

/* ---------------- the Director's track, heard locally (localear.mjs) ---------------- */
// Loaded once; if the model or the native module is missing, Lore hears the Director through the cloud only.
const EAR = (() => {
  try {
    const dir = process.env.LORE_EAR_MODEL || join(fileURLToPath(new URL(".", import.meta.url)), "model");
    const model = findModel(dir);
    if (!model) { log(`Local listening off: no speech model in ${dir}`); return null; }
    const t = Date.now(), rec = makeRecognizer(model), decode = opusDecoder();
    log(`Local listening on (${Date.now() - t} ms to load the speech model)`);
    return { rec, decode, ear: null, clip: null, model };
  } catch (e) { log("Local listening off:", e.message); return null; }
})();
// The callbacks one LocalEar needs; `holder.clip` is the clip being recorded on that track (Discord's or the local mic's).
function earHooks(holder, where) {
  return {
    // "Hey Lore" heard: the face shows listening at once (not only at the ready beep), until the order ends.
    onWake: (text) => { if (voiceOff()) return; log(`Heard ${where}: "${text.toLowerCase()}"`); deck.state({ face: "listening" }); },
    // "Hey Lore" and a pause: the ready beep, from here (no round trip), and the clip stays open for the order.
    onReady: () => { if (voiceOff()) return; const ok = readyBeepNow(); log(ok ? "Ready beep" + (MIC.cfg.beepLocal ? " (headset)" : "") : "Ready (no beep: not in a voice channel)"); deck.state({ face: "listening" }); },
    // Barge-in (bargein.mjs, Initia's "Interrupt Lore by talking" switch): the Director's words while Lore reads a
    // longer line cut him off at once, and this sentence becomes the order (no "Hey Lore" needed).
    onPartial: (text, startedAt, ear) => {
      if (voiceOff() || !BARGE.line || !BARGE.check(text, { speaking: loreSpeaking(), startedAt })) return;
      const id = BARGE.last.id;
      hushAll();
      ear.barge();
      log(`Barge-in ${where}: Lore stopped${id ? ` (${id})` : ""} for "${String(text).toLowerCase()}"`);
      deck.state({ face: "listening" });
      toInitia({ t: "barge", id });
      report();
    },
    // A Stream Deck window (tap to talk, or Mark's note) closed with nothing said.
    onExpire: (p) => { log(p.note ? "Note window closed (nothing said)" : p.cloud ? "Hey Lore (heard by Initia): no order came" : "Tap to talk: nothing said"); deck.state({ face: "ready" }); },
    // The sentence is over. With "Hey Lore" in it, cut the clip now (instead of after a second of silence) and send
    // the local words with it, so Initia can act before the cloud transcript is back. "Processing." plays from here
    // too, when we've already heard it once (Initia then doesn't say it again).
    onFinal: (f) => {
      // A spoken note after the Mark key: cut the clip here and send it as a note (Initia files the cloud transcript
      // onto the mark, src/lorenotes), never as an order.
      if (f.note) {
        const c = holder.clip;
        const local = { text: f.text, endedAt: f.endedAt, at: Date.now(), note: note.id || "new" };
        note.id = null;
        log(`Spoken note heard (${local.note === "new" ? "no mark id" : "mark " + local.note})`);
        if (c && !c.cut) { c.local = local; c.finish(); }
        deck.state({ face: "ready" });
        return;
      }
      if (!f.wake || voiceOff()) return; // off: the sentence stays in the clip as table talk
      if (!f.wakeOnly) { thinking.until = Date.now() + THINK_MS; deck.state({ face: "thinking" }); }
      const acked = !f.wakeOnly && !SELF_SPOKEN.test(f.text) && sayKind("heard");
      const c = holder.clip;
      if (c && !c.cut) { c.local = { text: f.text, endedAt: f.endedAt, at: Date.now(), acked, tap: !!f.tap, barge: !!f.barge }; c.finish(); }
      else toInitia({ t: "local", text: f.text, startedAt: f.startedAt, endedAt: f.endedAt }); // the clip already went
    },
  };
}
// The ear that hears the Director right now: the local mic's when it's on and flowing, else the Discord track's.
function directorEar() { return MIC.active ? MIC.ear : discordEar(); }
const noLocalEar = () => { try { return existsSync(join(DIR, "no-local-ear")); } catch { return false; } };
function discordEar() {
  if (!EAR) return null;
  if (!EAR.ear) {
    // The speech model runs in its own thread for this track (asyncrec.mjs): on the main thread it held up the music.
    let rec = EAR.rec;
    try { rec = new AsyncRecognizer(EAR.model, { log, onFail: () => { if (EAR.ear) { EAR.ear.nextRec = EAR.rec; EAR.ear.swapRec(); } } }); log("Local listening: speech model in its own thread"); }
    catch (e) { log("Local listening: own thread failed, using the main one:", e.message); }
    EAR.ear = new LocalEar(rec, earHooks(EAR, "locally"));
    setInterval(() => { try { EAR.ear.tick(); } catch (e) { log("Local listening error:", e.message); } }, 50).unref?.();
  }
  return EAR.ear;
}

/* ---------------- the Director's own mic on this PC (mic.mjs, Initia Bard's Mic.cs) ---------------- */
// Off until the Director ticks "Lore hears my mic" in Initia Bard's tray (mic.json). Only while Lore is recording a
// session (not paused) and the Director is opted in. Discord-based listening stays exactly as it was otherwise.
const MIC = {
  cfg: {}, link: null, ear: null, micEar: null, spotter: null, hotRec: null, active: false, dropped: 0, kept: 0, backups: join(DIR, "mic-backup"),
  get wanted() { return !!(this.cfg.on && this.cfg.pipe && EAR && S.want && !S.paused && S.director && S.allow.has(String(S.director))); },
  // Desk mode (ears 1.8.0, the Director 2026-12-04): Lore's face is up, he isn't in a voice channel, "Hey Lore at my
  // desk" is ticked (Initia Bard writes desk: true in mic.json). Orders only go up (/bard/ears/desk); nothing else is
  // kept or uploaded, and Lore answers in the Director's headset.
  get deskWanted() { return !!(this.cfg.on && this.cfg.pipe && this.cfg.desk && EAR && !S.want && !S.voiceOff); },
  desk: false,
};
const BARGE = new Barge();
const dSpk = { on: false, last: 0 }; // the Director speaking on Discord (the record follows Discord: mute = off the record)
const heardOnDiscord = (t) => !!MIC.cfg.recordMuted || dSpk.on || t - dSpk.last < 600;
function micSetup() {
  if (MIC.micEar || !EAR) return;
  const here = fileURLToPath(new URL(".", import.meta.url));
  try { MIC.spotter = makeSpotter(process.env.LORE_KWS_MODEL || join(here, "kws-model"), join(here, "kws", "keywords.txt"), { threshold: Number(MIC.cfg.kwsThreshold) || 0.25 }); }
  catch (e) { log("Keyword spotter off:", e.message); }
  log(MIC.spotter ? "Local mic: keyword spotter ready" : "Local mic: no keyword spotter (text match only)");
  const holder = { get clip() { return MIC.micEar?.clip || null; } };
  MIC.ear = new LocalEar(MIC.hotRec || EAR.rec, earHooks(holder, "on the local mic"));
  const encode = opusEncoder();
  MIC.gated = false;
  MIC.micEar = new MicEar({ ear: MIC.ear, spotter: S.voiceOff ? null : MIC.spotter, encode, heardOnDiscord, primedMs: () => MIC.ear.primedMs, onClip: micClip, onTalking: (on) => talking(on, "mic"), onGated: () => { MIC.gated = true; log("Local mic: the mic arrives noise-gated (pure silence between words), so the starts of words get clipped. Pick your real mic in Initia Bard > Lore's mic > Mic device, or turn off the noise gate on this input."); report(); } });
  MIC.link = new MicLink({ log, onData: (c) => { if (!MIC.active) micState(); if (!MIC.active) return; try { MIC.micEar.data(c); } catch (e) { log("Local mic error:", e.message); } }, onState: () => micState() });
  setInterval(() => { if (!MIC.active) return; try { MIC.ear.tick(); MIC.micEar.tick(); } catch (e) { log("Local mic error:", e.message); } }, 50).unref?.();
  pruneBackups(MIC.backups);
}
function micState() {
  const was = MIC.active, wasDesk = MIC.desk;
  MIC.desk = !MIC.wanted && MIC.deskWanted;
  MIC.active = !!(MIC.link?.healthy && (MIC.wanted || MIC.desk));
  if (was === MIC.active && wasDesk === MIC.desk) return;
  if (MIC.desk && !wasDesk) toInitia({ t: "names" }); // tonight's names for the recognizer, as when joining a channel
  log(!MIC.active ? "Local mic off: Lore hears the Director on Discord" : MIC.desk ? "Local mic on at the desk: Hey Lore works without a voice channel (orders only)" : "Local mic on: Lore hears the Director on this PC");
  if (!MIC.active) { MIC.micEar?.finish(); talking(false, "mic"); }
  report();
}
setInterval(() => {
  MIC.cfg = readMicConfig(join(DIR, "mic.json"));
  if (MIC.cfg.on && EAR) micSetup();
  MIC.link?.want(MIC.wanted || MIC.deskWanted ? String(MIC.cfg.pipe) : null);
  micState();
}, 1000).unref?.();
// A clip from the local mic: orders and notes always go up; plain speech only if Discord heard it too.
function micClip(c) {
  // At the desk: only an order goes up, to its own door, and nothing is kept.
  if (MIC.desk) { if (c.local && !c.local.note) uploadDesk({ t: c.t, d: c.d, bytes: oggOpus(c.packets, { channels: 1 }), local: c.local }); return; }
  if (!S.want || S.paused) return;
  if (!c.local && !c.discord) { MIC.dropped++; return; }
  const bytes = oggOpus(c.packets, { channels: 1 });
  MIC.kept++;
  upload({ session: S.want.session, user: String(S.director), t: c.t, d: c.d, bytes, local: c.local, mic: true });
  if (MIC.cfg.backup !== false) backupClip(MIC.backups, S.want.session, c, bytes);
}
// The ready beep: in the Director's headset only (Initia Bard plays it, Mic.cs) when they've ticked that, else in the
// voice channel as before.
function readyBeepNow() {
  if (MIC.cfg.beepLocal || !inChannel()) { process.stdout.write("@bard " + JSON.stringify({ beep: "ready" }) + "\n"); return true; }
  return music.say(READY_BEEP, { id: "ready" });
}
// The Director talking right now (for the face: it holds its remarks), debounced 300 ms on the way down.
const talk = { on: false, timer: null, src: {} };
function talking(on, src) {
  talk.src[src] = on;
  // Giving the order after the beep: keep the face listening (Initia Bard drops "listening" after 10 s unheard).
  if (on && directorEar()?.primed) deck.state({ face: "listening" });
  const any = Object.values(talk.src).some(Boolean);
  clearTimeout(talk.timer);
  if (any && !talk.on) { talk.on = true; deck.state({ talking: true }); }
  else if (!any && talk.on) talk.timer = setTimeout(() => { talk.on = false; deck.state({ talking: false }); }, 300);
}
// Tonight's names from Initia, for the local mic's recognizer.
function useNames(list) {
  if (!EAR?.model?.bpeVocab || !Array.isArray(list) || !list.length) return;
  try {
    const file = join(DIR, "hotwords.txt"), text = hotwordsText(list);
    if (!text) return;
    writeFileSync(file, text);
    const t = Date.now();
    MIC.hotRec = makeRecognizer(EAR.model, { hotwords: file });
    MIC.ear?.useRecognizer(MIC.hotRec);
    log(`Local mic: ${text.trim().split("\n").length} campaign names as hints (${Date.now() - t} ms)`);
  } catch (e) { log("Couldn't use the campaign names:", e.message); }
}

/* ---------------- the link to Initia ---------------- */
function connect() {
  const url = BASE.replace(/^http/, "ws") + "/bard/ears/ws";
  const ws = new WebSocket(url, { headers: { Authorization: `Bearer ${KEY}`, "User-Agent": `InitiaLoreEars/${VERSION}` } });
  S.ws = ws;
  ws.on("open", () => { log("Connected to Initia"); S.backoff = 1000; report(); });
  ws.on("message", (data) => { let m; try { m = JSON.parse(String(data)); } catch { return; } onInitia(m); });
  ws.on("close", (code) => { if (S.ws !== ws) return; S.ws = null; log(`Initia link closed (${code}); retrying`); setTimeout(connect, S.backoff); S.backoff = Math.min(S.backoff * 2, 30_000); });
  ws.on("error", (e) => log("Initia link error:", e.message));
  ws.on("unexpected-response", (_req, res) => { log(`Initia refused the link (${res.statusCode})${res.statusCode === 401 ? ": pair Initia Bard again" : ""}`); });
}
const toInitia = (obj) => { try { if (S.ws?.readyState === WebSocket.OPEN) { S.ws.send(JSON.stringify(obj)); return true; } } catch {} return false; };
function report() {
  toInitia({ t: "state", state: S.state, clips: S.clips, failed: S.failed, spooled: spooled().length, version: VERSION, music: music.status(), localEar: !!EAR, voice: !S.voiceOff, barge: BARGE.count, mic: { on: !!MIC.cfg.on, active: MIC.active, desk: MIC.active && MIC.desk, deskStream: true, kws: !!MIC.spotter, hints: !!MIC.hotRec, kept: MIC.kept, dropped: MIC.dropped, gated: !!MIC.gated } });
  deck.state({ rec: S.state === "ready" && !S.paused && !!S.want, paused: S.paused });
}

setInterval(report, 15_000);

function onInitia(m) {
  if (m.t === "join") return join_(m);
  if (m.t === "leave") return leave("Initia asked");
  // The voice library only connects when the server packet arrives after the state packet. Initia can deliver them in
  // either order, so a state packet that comes second replays the server packet it overtook.
  if (m.t === "vstate") {
    log(`Voice state: channel ${m.d?.channel_id || "none"}`);
    S.adapter?.onVoiceStateUpdate(m.d);
    // Out of the channel (left, kicked, or Initia cleaning up before a rejoin): not "ready" any more, so the next
    // join from Initia really joins instead of answering "Already in the channel".
    if (!m.d?.channel_id && S.state === "ready") { S.state = "out"; report(); }
    if (m.d?.channel_id && S.server && S.conn?.state.status === VoiceConnectionStatus.Signalling) S.adapter?.onVoiceServerUpdate(S.server);
    return;
  }
  if (m.t === "vserver") { log(`Voice server: ${m.d?.endpoint ? "endpoint received" : "no endpoint"}`); S.server = m.d; return S.adapter?.onVoiceServerUpdate(m.d); }
  if (m.t === "allow") { S.allow = new Set((m.ids || []).map(String)); log(`Opted in: ${S.allow.size}`); return; }
  // report() at once: Lore's face (REC dot, recording glow) follows a pause or resume the moment it's ordered from
  // any surface ("pause the recording" in the chat, Discord, "Hey Lore"), not at the next 15-second report.
  if (m.t === "pause") { S.paused = !!m.on; log(S.paused ? "Paused (off the record)" : "Listening again"); if (S.paused) { EAR?.clip?.finish?.(); micState(); } report(); return; }
  if (m.t === "music") { music.set(m); return report(); }
  if (m.t === "say") { say(m).catch((e) => { log("Couldn't speak:", e.message); toInitia({ t: "said", id: m.id || null, ok: false, error: String(e.message).slice(0, 200) }); }); return; }
  if (m.t === "names") { useNames(m.list); return; }
  // Initia's cloud transcript heard a bare "Hey Lore" the PC missed: listen now (cyan face), next sentence = the order.
  if (m.t === "voice") {
    const off = m.on === false;
    if (off !== S.voiceOff) {
      S.voiceOff = off;
      log(off ? "Hey Lore voice commands are off (Initia): recording and music only" : "Hey Lore voice commands are on again");
      if (off) { directorEar()?.cancel(); deck.state({ face: "ready" }); }
      if (MIC.micEar) MIC.micEar.spotter = off ? null : MIC.spotter; // no keyword spotting while off
      micState(); report();
    }
    return;
  }
  if (m.t === "listen") {
    if (voiceOff()) return;
    const ear = directorEar();
    if (ear && !ear.primed) { ear.prime({ ms: Math.min(20_000, Number(m.ms) || 12_000), cloud: true }); log("Initia heard Hey Lore: listening for the order"); }
    deck.state({ face: "listening" });
    return;
  }
  if (m.t === "hush") { BARGE.stop(); const had = hushAll(); log(had ? "Lore stopped talking (hush)" : "Hush: Lore wasn't talking"); return report(); }
}

/* ---------------- Lore's voice ---------------- */
// Fixed lines (greetings, "heard you") come back again and again: keep the last few decoded in memory.
const voiceCache = new Map();
// ...and by kind ("heard" = "Working." / "Processing." / "On it."), so the ears can say one the moment the Director
// finishes a "Hey Lore" order, without waiting for Initia. Only lines Initia has already sent this run.
const byKind = new Map(); let lastKind = {};
function sayKind(kind) {
  const list = byKind.get(kind) || [];
  if (!list.length) return false;
  const pool = list.length > 1 ? list.filter((x) => x.id !== lastKind[kind]) : list;
  const pick = pool[Math.floor(Math.random() * pool.length)];
  lastKind[kind] = pick.id;
  const ok = speak(pick, pick.id);
  if (ok) log(`Lore says ${pick.id} (heard on this PC)`);
  return ok;
}
// "Hey Lore, <order>" lines Initia answers by speaking or by going quiet: no "Processing." in front of them.
const SELF_SPOKEN = /\b(?:dismissed|you may go|you can go|that s all|that's all|disconnect|log ?off|sign ?off|go away|get out|leave|stop|shut up|quiet|hush|enough|say hi|say hello|greet|introduce|read (?:the |last )?recap)\b/;
const READY_BEEP = readyBeep();
async function say(m) {
  const path = String(m.path || "");
  if (!/^\/bard\/ears\/say\?/.test(path)) throw new Error("bad path");
  if (m.stream) return sayStream(m, path);
  let clip = m.cache ? voiceCache.get(path) : null;
  if (!clip) {
    const r = await fetch(BASE + path, { headers: { Authorization: `Bearer ${KEY}`, "User-Agent": `InitiaLoreEars/${VERSION}` } });
    if (!r.ok) throw new Error(`Initia answered ${r.status}`);
    const wav = Buffer.from(await r.arrayBuffer());
    clip = { wav, frames: toFrames(parseWav(wav), Math.max(0, Math.min(2, Number(m.gain) || 1))) };
    if (m.cache) { voiceCache.set(path, clip); while (voiceCache.size > 40) voiceCache.delete(voiceCache.keys().next().value); }
  }
  const frames = clip.frames;
  const kind = String(m.id || "").split(":")[0];
  if (m.cache && kind === "heard" && !(byKind.get(kind) || []).some((x) => x.id === m.id)) byKind.set(kind, [...(byKind.get(kind) || []), { id: m.id, ...clip }].slice(-6));
  if (m.interrupt) hushAll();
  const ok = speak(clip, m.id || null);
  if (ok) BARGE.start(m, frames.length * 20);
  if (ok) deck.state({ face: "speaking" });
  log(ok ? `Lore says ${m.id || "something"} (${(frames.length / 50).toFixed(1)} s)` : "Lore can't speak: not in a voice channel");
  toInitia({ t: "said", id: m.id || null, ok, ms: frames.length * 20, ...(ok ? {} : { error: "Lore isn't in the voice channel" }) });
  report();
}
// In the voice channel: through Discord, so the players hear him. Otherwise (the desk): the WAV goes to Initia Bard,
// which plays it in the Director's headset (Mic.cs PlayFile). No channel and no Bard to play it: false.
const inChannel = () => !!S.want && S.state === "ready";
let sayN = 0;
// A line playing in the headset at the desk (Bard plays it; we only know its length): for barge-in.
const deskSay = { n: 0, until: 0 };
const loreSpeaking = () => music.speaking() || Date.now() < deskSay.until;
// An order sent and not answered yet: after "Processing." the face goes back to thinking, not ready (the Director,
// 2026-12-04: hide the wait). Ends when Initia sends anything but those lines, or after THINK_MS.
const THINK_MS = 30_000;
const thinking = { until: 0 };
const restFace = () => deck.state({ face: Date.now() < thinking.until ? "thinking" : "ready" });
const ackKind = (id) => /^(?:heard|wake)\b/.test(String(id || ""));
function speak(clip, id) {
  if (!ackKind(id)) thinking.until = 0;
  if (inChannel()) return music.say(clip.frames, { id });
  deskSay.until = 0;
  if (!clip.wav || !MIC.desk) return false;
  try {
    const dir = join(DIR, "say"); mkdirSync(dir, { recursive: true });
    const file = join(dir, `${Date.now()}-${++sayN}.wav`);
    writeFileSync(file, clip.wav);
    process.stdout.write("@bard " + JSON.stringify({ play: file }) + "\n");
    const n = ++deskSay.n; deskSay.until = Date.now() + clip.frames.length * 20 + 200;
    // No "spoken" callback from Bard: the face goes back to ready after the line's length.
    setTimeout(() => { if (n === deskSay.n) { deskSay.until = 0; BARGE.stop(); } restFace(); toInitia({ t: "spoken", id: id || null }); }, clip.frames.length * 20 + 200).unref?.();
    return true;
  } catch (e) { log("Couldn't speak at the desk:", e.message); return false; }
}
function hushAll() { deskSay.until = 0; const cut = hangUp(false); const had = music.hush() || cut; if (MIC.desk) process.stdout.write("@bard " + JSON.stringify({ say: "hush" }) + "\n"); return had || MIC.desk; }
// Streamed speech (Initia 2026-12-04, ears 1.10.0): Initia makes the words and the audio while we play them, so Lore
// starts within about a second instead of after the whole file. A little is buffered first (PRIME) so a slow piece
// doesn't stutter; "hush" or a newer line hangs up the fetch, which stops Initia making the rest.
const PRIME = 8;                     // 160 ms of audio before he starts
let STREAM = null;
// release=false: the caller hushes the player itself (music.hush ends the hold), so "spoken" goes out once.
function hangUp(release = true) { const s = STREAM; STREAM = null; if (s) { try { s.ctrl.abort(); } catch {} if (release && !s.desk) music.release(); } return !!s; }
async function sayStream(m, path) {
  if (m.interrupt) hushAll(); else hangUp();
  if (!ackKind(m.id)) thinking.until = 0;
  // At the desk (ears 1.11.0): the PCM goes to Initia Bard as it arrives, and it plays it in the headset (Mic.cs).
  if (!inChannel()) { if (MIC.desk) return deskStream(m, path); toInitia({ t: "said", id: m.id || null, ok: false, error: "Lore isn't in the voice channel" }); return; }
  const me = { ctrl: new AbortController() }; STREAM = me;
  const t0 = Date.now(), id = m.id || null, ws = new WavStream(Math.max(0, Math.min(2, Number(m.gain) || 1)));
  let started = false, total = 0, pend = [], ok = true;
  const out = (frames, force = false) => {
    if (STREAM !== me) return;
    pend.push(...frames);
    if (!started && pend.length < PRIME && !force) return;
    if (!pend.length) return;
    if (!started) {
      started = true;
      music.hold(id);
      ok = music.say(pend, { id });
      // Barge-in: the line's length isn't known yet; it ends when the stream has been said (onSpoken stops it).
      if (ok) BARGE.start(m, 600_000);
      if (!ok) { log("Lore can't speak: not in a voice channel"); toInitia({ t: "said", id, ok: false, error: "Lore isn't in the voice channel" }); hangUp(); return; }
      deck.state({ face: "speaking" });
      log(`Lore says ${id || "something"} (streamed, first words ${Date.now() - t0} ms)`);
      toInitia({ t: "said", id, ok: true, stream: true, firstMs: Date.now() - t0 });
      report();
    } else music.say(pend, { id });
    total += pend.length; pend = [];
  };
  try {
    const r = await fetch(BASE + path, { headers: { Authorization: `Bearer ${KEY}`, "User-Agent": `InitiaLoreEars/${VERSION}` }, signal: me.ctrl.signal });
    if (!r.ok) throw new Error(`Initia answered ${r.status}`);
    for await (const chunk of r.body) { if (STREAM !== me) break; out(ws.push(Buffer.from(chunk))); }
    if (STREAM === me) out(ws.end(), true);
  } catch (e) {
    if (STREAM !== me || e?.name === "AbortError") return;
    if (!started) { STREAM = null; throw e; }
    log("Lore's speech stream broke off:", e.message);
  }
  if (STREAM === me) {
    STREAM = null; music.release();
    if (started) log(`Lore said ${id || "something"} (${(total / 50).toFixed(1)} s, streamed)`);
    else if (ok) { log("Lore had nothing to say (empty stream)"); toInitia({ t: "said", id, ok: false, error: "nothing came back" }); }
  }
}
// Desk streaming: "@bard {"pcm":"start"|"<base64>"|"end","n":N,"rate":24000}" lines; Bard queues the pieces on one
// waveOut so they play back to back. Only Initia's 16-bit WAV stream (its header, then raw PCM). The face and barge-in
// follow the audio's length, as for whole files.
const DESK_PRIME = 24000 * 2 * 0.12;   // 120 ms of audio before the first piece goes (no stutter on a slow sentence)
async function deskStream(m, path) {
  const me = { ctrl: new AbortController(), desk: true }; STREAM = me;
  const t0 = Date.now(), id = m.id || null, n = ++deskSay.n, gain = Math.max(0, Math.min(2, Number(m.gain) || 1));
  let head = Buffer.alloc(0), fmt = null, pend = [], pendLen = 0, sent = 0, started = false, playStart = 0, odd = null;
  const bard = (o) => process.stdout.write("@bard " + JSON.stringify({ ...o, n }) + "\n");
  const flush = (force) => {
    if (STREAM !== me || (!started && pendLen < DESK_PRIME && !force) || !pendLen) return;
    let b = Buffer.concat(pend); pend = []; pendLen = 0;
    if (odd) { b = Buffer.concat([odd, b]); odd = null; }
    if (b.length & 1) { odd = b.subarray(b.length - 1); b = b.subarray(0, b.length - 1); }
    if (gain !== 1) for (let i = 0; i + 1 < b.length; i += 2) b.writeInt16LE(Math.max(-32768, Math.min(32767, Math.round(b.readInt16LE(i) * gain))), i);
    if (!started) {
      started = true; playStart = Date.now();
      bard({ pcm: "start", rate: fmt.rate, ch: fmt.ch });
      BARGE.start(m, 600_000);
      deck.state({ face: "speaking" });
      log(`Lore says ${id || "something"} (desk, streamed, first words ${Date.now() - t0} ms)`);
      toInitia({ t: "said", id, ok: true, stream: true, firstMs: Date.now() - t0 });
      report();
    }
    for (let i = 0; i < b.length; i += 24000) bard({ pcm: b.subarray(i, i + 24000).toString("base64") });
    sent += b.length;
    deskSay.until = playStart + Math.round(sent / (fmt.rate * 2 * fmt.ch) * 1000) + 300;
  };
  try {
    const r = await fetch(BASE + path, { headers: { Authorization: `Bearer ${KEY}`, "User-Agent": `InitiaLoreEars/${VERSION}` }, signal: me.ctrl.signal });
    if (!r.ok) throw new Error(`Initia answered ${r.status}`);
    for await (const chunk of r.body) {
      if (STREAM !== me) break;
      let b = Buffer.from(chunk);
      if (!fmt) {
        head = Buffer.concat([head, b]);
        const d = head.indexOf("data");
        if (d < 0 || head.length < d + 8) { if (head.length > 4096) throw new Error("not a WAV stream"); continue; }
        const f = head.indexOf("fmt ");
        if (head.toString("ascii", 0, 4) !== "RIFF" || f < 0) throw new Error("not a WAV stream");
        fmt = { ch: head.readUInt16LE(f + 10), rate: head.readUInt32LE(f + 12), bits: head.readUInt16LE(f + 22) };
        if (fmt.bits !== 16) throw new Error("not 16-bit audio");
        b = head.subarray(d + 8); head = null;
      }
      if (b.length) { pend.push(b); pendLen += b.length; flush(false); }
    }
    if (STREAM === me && fmt) flush(true);
  } catch (e) {
    if (STREAM !== me || e?.name === "AbortError") { if (started) bard({ pcm: "end" }); return; }
    if (!started) { STREAM = null; throw e; }
    log("Lore's speech stream broke off:", e.message);
  }
  if (started) bard({ pcm: "end" });
  if (STREAM === me) {
    STREAM = null;
    if (started) {
      log(`Lore said ${id || "something"} (${(sent / (fmt.rate * 2 * fmt.ch)).toFixed(1)} s, desk, streamed)`);
      const left = Math.max(0, deskSay.until - Date.now());
      setTimeout(() => { if (n === deskSay.n) { deskSay.until = 0; BARGE.stop(); restFace(); } toInitia({ t: "spoken", id }); }, left).unref?.();
    } else { log("Lore had nothing to say (empty stream)"); toInitia({ t: "said", id, ok: false, error: "nothing came back" }); restFace(); }
  }
}
music.onSpoken = (id) => { BARGE.stop(); toInitia({ t: "spoken", id: id || null }); restFace(); };

/* ---------------- the voice channel ---------------- */
function join_(m) {
  S.allow = new Set((m.allow || []).map(String)); S.paused = !!m.paused;
  if (m.director) S.director = String(m.director);
  if (m.botId || m.bot) S.bot = String(m.botId || m.bot);
  if (m.music) music.set(m.music);
  if (S.conn && S.want?.channelId === m.channelId && S.want?.session === m.session && S.state === "ready" && S.conn.state.status === VoiceConnectionStatus.Ready) { log("Already in the channel"); return report(); }
  if (S.conn) { try { S.conn.destroy(); } catch {} S.conn = null; }
  S.want = { guildId: m.guildId, channelId: m.channelId, session: m.session }; S.server = null;
  log(`Joining channel ${m.channelId} for session ${m.session} (${S.allow.size} people may be recorded)`);
  if (MIC.cfg.on) toInitia({ t: "names" }); // campaign names for the local mic's recognizer (older Initia ignores it)
  const conn = joinVoiceChannel({
    // Not self-muted: Lore may play music (he only "speaks" while music plays).
    guildId: m.guildId, channelId: m.channelId, selfDeaf: false, selfMute: false, daveEncryption: true,
    adapterCreator: (methods) => {
      S.adapter = methods;
      return { sendPayload: (payload) => toInitia({ t: "gw", d: payload }), destroy: () => { if (S.adapter === methods) S.adapter = null; } };
    },
  });
  S.conn = conn;
  conn.on("stateChange", (a, b) => {
    if (S.conn !== conn) return;
    S.state = b.status;
    // Subscribing the music player sets the state again (ready -> ready): only real changes count, or attach() loops.
    if (a.status === b.status) return;
    log(`Voice: ${a.status} -> ${b.status}`);
    if (a.status === VoiceConnectionStatus.Ready) music.blips++; // the channel heard nothing until it's ready again
    if (b.status === VoiceConnectionStatus.Ready) music.attach(conn); else if (b.status === VoiceConnectionStatus.Destroyed) music.detach();
    report();
    if (b.status === VoiceConnectionStatus.Disconnected && S.want) setTimeout(() => { if (S.conn === conn && conn.state.status === VoiceConnectionStatus.Disconnected) { log("Rejoining"); try { conn.rejoin(); } catch (e) { log("Rejoin failed:", e.message); } } }, 2000);
  });
  conn.on("error", (e) => log("Voice error:", e.message));
  // Never got past signalling (no voice pass from Discord): say so and ask again.
  setTimeout(() => { if (S.conn === conn && conn.state.status === VoiceConnectionStatus.Signalling) { log("Still signalling after 20 s; asking Discord again"); try { conn.rejoin(); } catch (e) { log("Rejoin failed:", e.message); } } }, 20_000);
  conn.on("debug", (d) => { if (/dave|decrypt|transition/i.test(d)) log("Voice debug:", d); });
  const isDir = (u) => !!S.director && String(u) === String(S.director);
  conn.receiver.speaking.on("start", (userId) => { if (String(userId) === S.bot) return; music.voice(true); heard(userId); if (isDir(userId)) { dSpk.on = true; dSpk.last = Date.now(); if (!MIC.active) talking(true, "discord"); } listen(conn, userId); });
  conn.receiver.speaking.on("end", (userId) => { if (String(userId) !== S.bot) music.voice(conn.receiver.speaking.users.size > 0); if (isDir(userId)) { dSpk.on = false; dSpk.last = Date.now(); talking(false, "discord"); } });
}

function leave(why) {
  log(`Leaving the channel (${why})`);
  S.want = null; music.detach();
  if (S.conn) { try { S.conn.destroy(); } catch {} S.conn = null; }
  S.state = "idle"; report();
}

// Who spoke when (not what): Initia uses it for "I can't hear <player>" after 15 quiet minutes. Everyone in the
// channel counts, recorded or not; at most one note per person every 20 seconds.
const lastHeard = new Map();
function heard(userId) {
  const now = Date.now();
  if (now - (lastHeard.get(userId) || 0) < 20_000) return;
  lastHeard.set(userId, now); toInitia({ t: "spoke", u: String(userId) });
}

// One burst of speech from one person -> one clip. Long speeches are cut every 30 seconds.
function listen(conn, userId) {
  if (S.paused || !S.want || !S.allow.has(String(userId)) || String(userId) === S.bot) return;
  if (conn.receiver.subscriptions.has(userId)) return;
  const session = S.want.session;
  const isDirector = !!S.director && String(userId) === String(S.director);
  // The local mic is hearing the Director (mic.mjs): their Discord track isn't recorded twice.
  if (isDirector && MIC.active) return;
  // ears-data/no-local-ear (the cloud box, 2026-12-18): no on-the-spot speech model for the Director's Discord track.
  // On a box without spare CPU it stalled the music each time they spoke; "Hey Lore" then goes the cloud way.
  const ear = isDirector && !noLocalEar() ? discordEar() : null;
  // The Director's clip ends on our own clock: after a second of quiet as usual, but while a bare "Hey Lore" waits for
  // its order (the ready beep played), it stays open, so wake and order reach Initia as one line.
  const stream = conn.receiver.subscribe(userId, { end: ear ? { behavior: EndBehaviorType.Manual } : { behavior: EndBehaviorType.AfterSilence, duration: SILENCE_MS } });
  const packets = []; let start = 0, samples = 0, cut = false, lastPkt = Date.now();
  const clip = { cut: false, local: null, finish: () => finish() };
  if (ear) EAR.clip = clip;
  const quiet = ear ? setInterval(() => { if (Date.now() - lastPkt >= (ear.primed ? PRIMED_MS + 500 : SILENCE_MS)) finish(); }, 50) : null;
  const finish = () => {
    if (cut) return; cut = true; clip.cut = true;
    if (quiet) clearInterval(quiet);
    try { stream.destroy(); } catch {}
    if (packets.length >= MIN_PACKETS && !S.paused) upload({ session, user: String(userId), t: start, d: Math.round(samples / 48), bytes: oggOpus(packets), local: clip.local });
    // Still talking after a 30-second cut, or after the local ear cut a "Hey Lore" sentence: keep going in a new clip
    // (Discord won't announce a new start while they never stopped).
    if ((samples / 48 >= MAX_CLIP_MS || clip.local) && conn.receiver.speaking.users.has(userId)) setTimeout(() => listen(conn, userId), 0);
  };
  stream.on("data", (p) => {
    if (isDirector && MIC.active) return finish(); // the local mic took over mid-clip
    if (!start) start = Date.now();
    lastPkt = Date.now();
    packets.push(p); samples += packetSamples(p) || 960;
    if (ear) { try { ear.feed(EAR.decode(p)); } catch (e) { /* a packet the decoder can't read: the cloud still has it */ } }
    if (samples / 48 >= MAX_CLIP_MS) finish();
  });
  stream.on("end", finish); stream.on("close", finish);
  stream.on("error", (e) => { log("Receive error:", e.message); finish(); });
}

/* ---------------- clips to Initia ---------------- */
const clipUrl = (c) => `${BASE}/bard/ears/clip?${new URLSearchParams({ s: c.session, u: c.user, t: String(c.t), d: String(c.d) })}`;
async function post(c) {
  // Heard locally (localear.mjs): the words, and how long after the end of the sentence this clip left.
  // X-Local-Tap: the order came after a tap on the Stream Deck's Lore key, so the cloud transcript has no "Hey Lore"
  // in it. X-Local-Note: a spoken note for that mark (or "new"), never an order.
  const local = c.local ? { "X-Local-Text": encodeURIComponent(String(c.local.text).slice(0, 400)), "X-Local-End": String(c.local.endedAt || ""), "X-Local-Sent": String(Date.now()), ...(c.local.acked ? { "X-Local-Acked": "heard" } : {}), ...(c.local.tap ? { "X-Local-Tap": "1" } : {}), ...(c.local.barge ? { "X-Local-Barge": "1" } : {}), ...(c.local.note ? { "X-Local-Note": String(c.local.note) } : {}) } : {};
  if (c.mic) local["X-Local-Mic"] = "1"; // the Director's PC mic, not their Discord track
  const r = await fetch(clipUrl(c), { method: "POST", headers: { Authorization: `Bearer ${KEY}`, "Content-Type": "audio/ogg", "User-Agent": `InitiaLoreEars/${VERSION}`, ...local }, body: c.bytes });
  if (r.status === 400 || r.status === 404 || r.status === 413) { log(`Initia refused a clip (${r.status}); dropping it`); return true; }
  if (!r.ok) throw new Error(`Initia answered ${r.status}`);
  return true;
}
// An order heard at the desk (no voice channel): one try, then a second; never spooled (stale orders are dropped anyway).
async function uploadDesk(c) {
  const local = { "X-Local-Text": encodeURIComponent(String(c.local.text).slice(0, 400)), "X-Local-End": String(c.local.endedAt || ""), "X-Local-Sent": String(Date.now()), ...(c.local.acked ? { "X-Local-Acked": "heard" } : {}), ...(c.local.tap ? { "X-Local-Tap": "1" } : {}), "X-Local-Mic": "1" };
  const url = `${BASE}/bard/ears/desk?${new URLSearchParams({ t: String(c.t), d: String(c.d) })}`;
  for (let i = 0; i < 2; i++) {
    try {
      const r = await fetch(url, { method: "POST", headers: { Authorization: `Bearer ${KEY}`, "Content-Type": "audio/ogg", "User-Agent": `InitiaLoreEars/${VERSION}`, ...local }, body: c.bytes });
      if (r.ok) return; if (r.status < 500) { log(`Initia refused a desk order (${r.status})`); return; }
    } catch (e) { if (i) log("Desk order failed:", e.message); }
    await new Promise((r) => setTimeout(r, 800));
  }
}
async function upload(c) {
  for (let i = 0; i < 3; i++) {
    try { await post(c); S.clips++; return; } catch (e) { if (i === 2) log("Upload failed, spooling:", e.message); else await new Promise((r) => setTimeout(r, 1000 * (i + 1))); }
  }
  S.failed++;
  try { writeFileSync(join(SPOOL, `${c.session}_${c.user}_${c.t}_${c.d}.ogg`), c.bytes); } catch (e) { log("Couldn't spool a clip:", e.message); }
}
const spooled = () => { try { return readdirSync(SPOOL).filter((f) => f.endsWith(".ogg")); } catch { return []; } };
async function drainSpool() {
  for (const f of spooled()) {
    const [session, user, t, d] = f.replace(/\.ogg$/, "").split("_");
    try { await post({ session, user, t: Number(t), d: Number(d), bytes: readFileSync(join(SPOOL, f)) }); unlinkSync(join(SPOOL, f)); S.clips++; }
    catch { return; } // still offline: try again later
  }
}
setInterval(() => drainSpool().catch(() => {}), 30_000);

process.on("SIGTERM", () => { leave("shutting down"); setTimeout(() => process.exit(0), 500); });
process.on("uncaughtException", (e) => log("Unexpected error:", e?.stack || e));
log(`Lore's ears ${VERSION} starting; Initia at ${BASE}`);
connect();
