// Lore's ears: records the Discord voice channel for Initia ("Lore at the table", Initia's src/voice.js).
//
// Initia Bard starts this with node.exe and the computer's Initia key. It never sees Lore's bot token:
//   1. It keeps a WebSocket open to Initia (/bard/ears/ws), which reaches Lore's own Discord connection.
//   2. When the Director starts listening, Lore's connection sends "join". The voice library asks to join through
//      that WebSocket (Lore's Gateway session sends it to Discord) and gets Discord's short-lived voice pass back.
//   3. Discord sends each speaker's audio separately, end-to-end encrypted (DAVE); the library decrypts it because
//      Lore is a member of the call. Only people Initia lists as opted in are kept; everyone else is dropped here.
//   4. Each burst of speech becomes a short .ogg clip, uploaded to /bard/ears/clip. Initia stores it in private
//      storage and transcribes it after the game. A clip that can't be uploaded waits in a spool folder and is retried.
//   5. Lore's music (music.mjs): when the Director turns it on, Initia Bard records the PC's virtual audio device
//      (where Pocket Bard plays) into this program's input, and Lore plays it into the same voice channel. Discord
//      never sends a bot its own audio, so the music can't reach the transcript; Lore's own id is dropped anyway.
//   6. Lore's voice (speech.mjs): Initia sends { t: "say", id, path }; we fetch that WAV from Initia and Lore says it
//      on the same player, over the music (which dips while he talks). { t: "hush" } stops him mid-sentence.
import { joinVoiceChannel, EndBehaviorType, VoiceConnectionStatus } from "@discordjs/voice";
import WebSocket from "ws";
import { mkdirSync, readdirSync, readFileSync, unlinkSync, writeFileSync, appendFileSync, statSync, rmSync } from "node:fs";
import { join } from "node:path";
import { oggOpus, packetSamples } from "./ogg.mjs";
import { Music } from "./music.mjs";
import { parseWav, toFrames, WavStream } from "./speech.mjs";
import { DeckLink } from "./deck.mjs";

export const VERSION = "1.17.0";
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

const S = { director: process.env.DIRECTOR_ID || null, ws: null, adapter: null, server: null, conn: null, want: null, allow: new Set(), paused: false, clips: 0, failed: 0, state: "idle", backoff: 1000, bot: null };
/* ---------------- Stream Deck keys (deck.mjs, Initia Bard's Lore Local API) ---------------- */
// What Lore is doing (recording, paused, speaking), so the keys and the face show it. Hands-free "Hey Lore" orders, the
// speech model, the PC's own mic and talking over Lore were removed in 1.17.0 (the Director, 2026-12-28): these ears
// only record, play music and say what Initia sends.
const deck = new DeckLink({ log }).start();

// Initia Bard reads "@bard {...}" lines on our output; it answers by writing the audio to our input.
const music = new Music({ log, bard: (o) => process.stdout.write("@bard " + JSON.stringify(o) + "\n"), input: (() => { try { return process.stdin; } catch { return null; } })(), stateFile: join(DIR, "audio.json"), onChange: () => report(), toInitia: (o) => toInitia(o) });
setInterval(() => music.checkTray(), 2000);

// The Director talking right now (for the face: it holds its remarks), debounced 300 ms on the way down.
const talk = { on: false, timer: null };
function talking(on) {
  clearTimeout(talk.timer);
  if (on && !talk.on) { talk.on = true; deck.state({ talking: true }); }
  else if (!on && talk.on) talk.timer = setTimeout(() => { talk.on = false; deck.state({ talking: false }); }, 300);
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
  toInitia({ t: "state", state: S.state, clips: S.clips, failed: S.failed, spooled: spooled().length, version: VERSION, music: music.status() });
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
  // any surface (the cockpit, the chat, Discord), not at the next 15-second report.
  if (m.t === "pause") { S.paused = !!m.on; log(S.paused ? "Paused (off the record)" : "Listening again"); report(); return; }
  if (m.t === "music") { music.set(m); return report(); }
  if (m.t === "say") { say(m).catch((e) => { log("Couldn't speak:", e.message); toInitia({ t: "said", id: m.id || null, ok: false, error: String(e.message).slice(0, 200) }); }); return; }
  if (m.t === "hush") { const had = hushAll(); log(had ? "Lore stopped talking (hush)" : "Hush: Lore wasn't talking"); return report(); }
}

/* ---------------- Lore's voice ---------------- */
// Fixed lines (greetings) come back again and again: keep the last few decoded in memory.
const voiceCache = new Map();
async function say(m) {
  const path = String(m.path || "");
  if (!/^\/bard\/ears\/say\?/.test(path)) throw new Error("bad path");
  if (m.stream) return sayStream(m, path);
  let clip = m.cache ? voiceCache.get(path) : null;
  if (!clip) {
    const r = await fetch(BASE + path, { headers: { Authorization: `Bearer ${KEY}`, "User-Agent": `InitiaLoreEars/${VERSION}` } });
    if (!r.ok) throw new Error(`Initia answered ${r.status}`);
    const wav = Buffer.from(await r.arrayBuffer());
    clip = { frames: toFrames(parseWav(wav), Math.max(0, Math.min(2, Number(m.gain) || 1))) };
    if (m.cache) { voiceCache.set(path, clip); while (voiceCache.size > 40) voiceCache.delete(voiceCache.keys().next().value); }
  }
  const frames = clip.frames;
  if (m.interrupt) hushAll();
  const ok = inChannel() && music.say(frames, { id: m.id || null });
  if (ok) deck.state({ face: "speaking" });
  log(ok ? `Lore says ${m.id || "something"} (${(frames.length / 50).toFixed(1)} s)` : "Lore can't speak: not in a voice channel");
  toInitia({ t: "said", id: m.id || null, ok, ms: frames.length * 20, ...(ok ? {} : { error: "Lore isn't in the voice channel" }) });
  report();
}
// Lore only speaks in the voice channel, through Discord, so the players hear him.
const inChannel = () => !!S.want && S.state === "ready";
function hushAll() { const cut = hangUp(false); return music.hush() || cut; }
// Streamed speech (Initia 2026-12-04, ears 1.10.0): Initia makes the words and the audio while we play them, so Lore
// starts within about a second instead of after the whole file. A little is buffered first (PRIME) so a slow piece
// doesn't stutter; "hush" or a newer line hangs up the fetch, which stops Initia making the rest.
const PRIME = 8;                     // 160 ms of audio before he starts
let STREAM = null;
// release=false: the caller hushes the player itself (music.hush ends the hold), so "spoken" goes out once.
function hangUp(release = true) { const s = STREAM; STREAM = null; if (s) { try { s.ctrl.abort(); } catch {} if (release) music.release(); } return !!s; }
async function sayStream(m, path) {
  if (m.interrupt) hushAll(); else hangUp();
  if (!inChannel()) { toInitia({ t: "said", id: m.id || null, ok: false, error: "Lore isn't in the voice channel" }); return; }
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
music.onSpoken = (id) => { toInitia({ t: "spoken", id: id || null }); deck.state({ face: "ready" }); };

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
  conn.receiver.speaking.on("start", (userId) => { if (String(userId) === S.bot) return; music.voice(true); heard(userId); if (isDir(userId)) talking(true); listen(conn, userId); });
  conn.receiver.speaking.on("end", (userId) => { if (String(userId) !== S.bot) music.voice(conn.receiver.speaking.users.size > 0); if (isDir(userId)) talking(false); });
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
  const stream = conn.receiver.subscribe(userId, { end: { behavior: EndBehaviorType.AfterSilence, duration: SILENCE_MS } });
  const packets = []; let start = 0, samples = 0, cut = false;
  const finish = () => {
    if (cut) return; cut = true;
    try { stream.destroy(); } catch {}
    if (packets.length >= MIN_PACKETS && !S.paused) upload({ session, user: String(userId), t: start, d: Math.round(samples / 48), bytes: oggOpus(packets) });
    // Still talking after a 30-second cut: keep going in a new clip (Discord won't announce a new start while
    // they never stopped).
    if (samples / 48 >= MAX_CLIP_MS && conn.receiver.speaking.users.has(userId)) setTimeout(() => listen(conn, userId), 0);
  };
  stream.on("data", (p) => {
    if (!start) start = Date.now();
    packets.push(p); samples += packetSamples(p) || 960;
    if (samples / 48 >= MAX_CLIP_MS) finish();
  });
  stream.on("end", finish); stream.on("close", finish);
  stream.on("error", (e) => { log("Receive error:", e.message); finish(); });
}

/* ---------------- clips to Initia ---------------- */
const clipUrl = (c) => `${BASE}/bard/ears/clip?${new URLSearchParams({ s: c.session, u: c.user, t: String(c.t), d: String(c.d) })}`;
async function post(c) {
  const r = await fetch(clipUrl(c), { method: "POST", headers: { Authorization: `Bearer ${KEY}`, "Content-Type": "audio/ogg", "User-Agent": `InitiaLoreEars/${VERSION}` }, body: c.bytes });
  if (r.status === 400 || r.status === 404 || r.status === 413) { log(`Initia refused a clip (${r.status}); dropping it`); return true; }
  if (!r.ok) throw new Error(`Initia answered ${r.status}`);
  return true;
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

// Copies of the Director's own mic from before 1.17.0 were promised to go after 30 days; nothing writes new ones.
try {
  const old = join(DIR, "mic-backup");
  for (const f of readdirSync(old)) if (Date.now() - statSync(join(old, f)).mtimeMs > 30 * 86_400_000) rmSync(join(old, f), { recursive: true, force: true });
} catch { /* none left */ }

process.on("SIGTERM", () => { leave("shutting down"); setTimeout(() => process.exit(0), 500); });
process.on("uncaughtException", (e) => log("Unexpected error:", e?.stack || e));
log(`Lore's ears ${VERSION} starting; Initia at ${BASE}`);
connect();
