// Barge-in (the Director, 2026-12-04: "let me interrupt Lore mid-sentence"): while Lore reads something longer than a
// quick "Working.", the Director can just start talking. Lore stops at once and the sentence is taken as the order,
// with no "Hey Lore" (like a tap on the Stream Deck's Lore key: X-Local-Tap, so Initia reads it as "Hey Lore, ...").
//
// Who counts: only the Director's own ear (the PC mic when it's on, else their Discord track). Players are never fed
// to it, so they can't cut Lore off.
// What counts: real words from the local recognizer, not a breath, a cough or an "mm-hm" (backchannel words alone
// never interrupt). Not in the first moment of a line (the tail of the Director's own sentence), and not words that are
// just Lore's own line coming back through the mic (speakers instead of a headset): Initia sends the line's words.
// When: only lines Initia marked barge (the "Interrupt Lore by talking" switch, default off) and at least MIN_LINE_MS
// long. Short acks ("Working.", "Confirm?", beeps) are left alone.
export const MIN_LINE_MS = 1500;     // shorter lines play out
export const GRACE_MS = 350;         // the first moment of a line: still the Director finishing their own sentence
export const ECHO_SHARE = 0.6;       // this share of the heard words in Lore's own line: his voice coming back, ignore

// Words that, on their own, are listening noises, not an interruption.
const BACKCHANNEL = new Set(["mm", "mhm", "mmhm", "hmm", "hm", "uh", "um", "uhm", "er", "erm", "ah", "oh", "huh", "yeah", "yep", "ok", "okay", "right", "sure", "nice", "cool", "ha", "haha", "heh", "wow"]);
export const words = (t) => String(t || "").toLowerCase().replace(/[^a-z0-9' ]+/g, " ").split(/\s+/).filter(Boolean);

// Only backchannel (or nothing): don't interrupt.
export function onlyNoise(text) { return words(text).every((w) => BACKCHANNEL.has(w.replace(/'/g, ""))); }

// The heard words are mostly words of Lore's own line: echo, not the Director.
export function isEcho(heard, line) {
  const h = words(heard).filter((w) => !BACKCHANNEL.has(w));
  if (!h.length || !line) return false;
  const said = new Set(words(line));
  return h.filter((w) => said.has(w)).length / h.length >= ECHO_SHARE;
}

export class Barge {
  constructor({ now = () => Date.now(), minLineMs = MIN_LINE_MS, graceMs = GRACE_MS } = {}) {
    Object.assign(this, { now, minLineMs, graceMs });
    this.line = null;   // { id, text, at, until }
    this.count = 0;
  }
  // Lore starts a line (the "say" message from Initia and its length in ms).
  // A short line queued behind a long one (no interrupt) keeps the long one open, a little longer.
  start(m, ms) {
    const t = this.now(), prev = this.line && !m?.interrupt && t < this.line.until ? this.line : null;
    if (m?.barge && ms >= this.minLineMs) this.line = { id: m.id || null, text: String(m.text || ""), at: prev ? prev.at : t, until: (prev ? prev.until : t) + ms + 400 };
    else if (prev) prev.until += ms;
    else this.line = null;
  }
  // Lore stopped (the line ended, or was hushed).
  stop() { this.line = null; }
  get armed() { return !!this.line && this.now() < this.line.until; }
  // The Director's words so far in this sentence (begun at startedAt). True: cut Lore off now (once per line).
  // A sentence that began before the line did is the Director finishing their own thought, never an interruption.
  check(text, { speaking = true, startedAt = 0 } = {}) {
    const l = this.line, t = this.now();
    if (!l || !speaking || t >= l.until) return false;
    if (t - l.at < this.graceMs || (startedAt && startedAt < l.at)) return false;
    if (onlyNoise(text) || isEcho(text, l.text)) return false;
    this.line = null; this.count++;
    this.last = { id: l.id, text: String(text), at: t };
    return true;
  }
}
