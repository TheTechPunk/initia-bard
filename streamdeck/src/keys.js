// Key images for Lore's four Stream Deck keys, drawn as SVG (144 x 144, the @2x key size) from the Lore Local API
// state (../../LOCAL_API.md). Pure functions, so tests can check every state. Colours and faces follow the approved
// mockup: phosphor green Lore, the red Reticle face in combat, an amber "thinking" orbit.
const C = { ready: "#4dff7c", listening: "#7dffa0", thinking: "#ffb547", speaking: "#4dff7c", error: "#ff6a3d", combat: "#ff3b3b", muted: "#8a948e" };
const BG = { ready: ["#0f3a1c", "#030a05"], listening: ["#145226", "#030a05"], thinking: ["#3a2a0a", "#0a0702"], speaking: ["#0f3a1c", "#030a05"], error: ["#3a160a", "#0a0402"], combat: ["#3a0d08", "#0a0202"], muted: ["#20262a", "#08090a"] };
const SOFT = { ready: "#b8ffc9", listening: "#b8ffc9", speaking: "#b8ffc9", thinking: "#ffe0b0", error: "#ffc9b0", combat: "#ffc2b8", muted: "#c9d0cc" };
const HEX = "32,5.5 55,18.75 55,45.25 32,58.5 9,45.25 9,18.75";
const FACETS = ["32,5.5 9,18.75 32,14", "32,5.5 32,14 55,18.75", "9,18.75 32,14 12.5,45.5", "55,18.75 51.5,45.5 32,14", "9,18.75 12.5,45.5 9,45.25", "55,18.75 55,45.25 51.5,45.5", "9,45.25 12.5,45.5 32,58.5", "55,45.25 32,58.5 51.5,45.5", "12.5,45.5 51.5,45.5 32,58.5", "32,14 12.5,45.5 51.5,45.5"];
export const FACES = Object.keys(C);
const FONT = "Segoe UI, Arial, sans-serif";

export const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
const svg = (body) => `<svg xmlns="http://www.w3.org/2000/svg" width="144" height="144" viewBox="0 0 144 144">${body}</svg>`;
export const dataUrl = (s) => `data:image/svg+xml;charset=utf8,${encodeURIComponent(s)}`;

function eyes(face, col) {
  if (face === "combat") return `<rect x="22.6" y="30.4" width="7.8" height="2.2" rx="1" fill="${col}"/><circle cx="37.1" cy="31.4" r="2.3" fill="none" stroke="${col}" stroke-width="1.1"/><path d="M37.1,27.9v1.4M37.1,33.5v1.4M33.6,31.4h1.4M39.2,31.4h1.4" stroke="${col}" stroke-width="1.1" stroke-linecap="round"/><circle cx="37.1" cy="31.4" r=".8" fill="${col}"/>`;
  if (face === "muted") return `<rect x="23.4" y="31" width="7" height="1.4" rx=".7" fill="${col}"/><rect x="33.6" y="31" width="7" height="1.4" rx=".7" fill="${col}"/>`;
  if (face === "listening") return `<rect x="23.4" y="28.4" width="7" height="5.6" rx="2" fill="${col}"/><rect x="33.6" y="28.4" width="7" height="5.6" rx="2" fill="${col}"/>`;
  if (face === "thinking") return `<rect x="23.4" y="28.6" width="7" height="2.6" rx="1.2" fill="${col}"/><rect x="33.6" y="28.6" width="7" height="2.6" rx="1.2" fill="${col}"/>`;
  if (face === "error") return `<rect x="23.4" y="29.6" width="7" height="3.6" rx="1.5" fill="${col}"/><rect x="33.6" y="29.6" width="7" height="3.6" rx="1.5" fill="${col}" opacity=".18"/>`;
  return `<rect x="23.4" y="29.6" width="7" height="3.6" rx="1.5" fill="${col}"/><rect x="33.6" y="29.6" width="7" height="3.6" rx="1.5" fill="${col}"/>`;
}
// The mouth line; frame (0, 1, 2...) moves it for the animated faces.
function mouth(face, frame) {
  if (face === "combat") return "20.5,39.4 43.5,39.4";
  if (face === "muted") return "22,39.2 42,39.2";
  const amp = { ready: 1.6, listening: 2.6, thinking: 0.6, speaking: 3.2, error: 1.2 }[face] ?? 1.6;
  const t = frame * 0.35, pts = [];
  for (let i = 0; i <= 24; i++) {
    const x = 20.5 + (i * 23) / 24, env = Math.sin((Math.PI * i) / 24);
    const a = face === "speaking" ? amp * (0.45 + 0.55 * Math.abs(Math.sin(t * 5.3))) : face === "listening" ? amp * (0.5 + 0.5 * Math.abs(Math.sin(t * 3.1 + i * 0.2))) : amp;
    pts.push(`${x.toFixed(2)},${(39.2 + a * env * Math.sin(i * 0.87 + t * 2)).toFixed(2)}`);
  }
  return pts.join(" ");
}
// Lore's face (the die with eyes and mouth) in a 64-unit box.
export function face(faceName, { frame = 0, rec = false } = {}) {
  const f = C[faceName] ? faceName : "ready", col = C[f], bg = BG[f], soft = SOFT[f];
  let h = `<defs><radialGradient id="g" cx="50%" cy="45%" r="60%"><stop offset="0" stop-color="${bg[0]}"/><stop offset="1" stop-color="${bg[1]}"/></radialGradient></defs>`;
  h += `<rect width="64" height="64" rx="10" fill="url(#g)"/>`;
  if (f === "listening") h += `<rect x="1.5" y="1.5" width="61" height="61" rx="10" fill="none" stroke="${col}" stroke-width="${frame % 2 ? 2.4 : 1.4}" opacity=".7"/>`;
  h += `<polygon points="${HEX}" fill="${bg[0]}" opacity=".55"/><g stroke="${col}" stroke-width="1.7" stroke-linejoin="round" fill="none" opacity="${f === "muted" ? 0.6 : 1}">`;
  for (const p of FACETS) h += `<polygon points="${p}"/>`;
  h += `<polygon points="${HEX}" stroke-width="2.6"/></g>`;
  h += eyes(f, soft) + `<polyline points="${mouth(f, frame)}" fill="none" stroke="${soft}" stroke-width="2.3" stroke-linecap="round" stroke-linejoin="round"/>`;
  if (f === "thinking") { const a = (frame * 40 * Math.PI) / 180; h += `<circle r="2.6" fill="${col}" cx="${(32 + 27 * Math.sin(a)).toFixed(2)}" cy="${(32 - 27 * Math.cos(a)).toFixed(2)}"/>`; }
  if (rec) h += `<circle cx="57" cy="7" r="4" fill="#ff2a2a" stroke="#0b0f0d" stroke-width="1.5"/>`;
  return h;
}

const LABEL = { ready: "Tap to talk", listening: "Listening", thinking: "Thinking", speaking: "Speaking", error: "Trouble", combat: "Tap to talk", muted: "Muted" };
// Key 1: Lore. offline = Initia Bard isn't answering (Stream Deck keys off, or Bard closed).
export function loreKey(state, { frame = 0 } = {}) {
  if (!state) return offlineKey("Lore");
  const f = state.lore?.face || "ready";
  return svg(`<rect width="144" height="144" fill="#000"/><g transform="translate(22 10) scale(1.5)">${face(f, { frame, rec: !!state.lore?.rec })}</g>`
    + `<text x="72" y="134" text-anchor="middle" font-family="${FONT}" font-size="17" font-weight="600" fill="${f === "error" ? "#ff8a6a" : "#fff"}">${LABEL[f] || "Lore"}</text>`);
}

const STRIP = { explore: "#4dff7c", combat: "#ff3b2f", victory: "#ffd34d", off: "#555" };
const DOT = { ok: "#4dff7c", switching: "#ffb547", closed: "#ff6a3d", stuck: "#ff6a3d" };
// Split a scene name over at most three short lines.
export function lines(text, max = 11, rows = 3) {
  const words = String(text || "").split(/\s+/).filter(Boolean), out = [];
  for (const w of words) {
    const last = out[out.length - 1];
    if (last && (last + " " + w).length <= max) out[out.length - 1] = last + " " + w;
    else out.push(w.length > max ? w.slice(0, max - 1) + "…" : w);
  }
  if (out.length > rows) { out.length = rows; out[rows - 1] = out[rows - 1].slice(0, max - 1) + "…"; }
  return out;
}
// Key 2: Pocket Bard. pending: the press is on its way (amber until Initia Bard reports the switch).
export function pbKey(state, { pending = false } = {}) {
  if (!state) return offlineKey("Pocket Bard");
  const pb = state.pb || {};
  const status = pending && pb.status === "ok" ? "switching" : pb.status || "closed";
  const closed = status === "closed";
  const strip = closed ? STRIP.off : STRIP[pb.state] || STRIP.off;
  const name = closed ? "Pocket Bard" : pb.scene || "Nothing playing";
  const sub = closed ? "NOT OPEN" : status === "switching" ? "switching…" : status === "stuck" ? "STUCK" : (pb.state || "off").toUpperCase();
  const ls = lines(name);
  const y0 = 72 - (ls.length - 1) * 11;
  const text = ls.map((l, i) => `<text x="72" y="${y0 + i * 22}" text-anchor="middle" font-family="${FONT}" font-size="20" font-weight="700" fill="#fff">${esc(l)}</text>`).join("");
  return svg(`<rect width="144" height="144" fill="#000"/><rect width="144" height="12" fill="${strip}"/><circle cx="128" cy="26" r="8" fill="${DOT[status] || DOT.closed}"/>${text}`
    + `<text x="72" y="128" text-anchor="middle" font-family="${FONT}" font-size="16" font-weight="600" fill="${status === "stuck" || closed ? "#ff8a6a" : "#bbb"}" letter-spacing="1">${esc(sub)}</text>`);
}

// Key 3: Combat. Idle: Start combat. In a fight: round and Malice (from Codex), press ends it.
export function combatKey(state) {
  if (!state) return offlineKey("Combat");
  const c = state.combat || {};
  if (!c.active) return svg(`<rect width="144" height="144" fill="#000"/><text x="72" y="74" text-anchor="middle" font-family="${FONT}" font-size="38" font-weight="700" fill="#fff">Start</text><text x="72" y="104" text-anchor="middle" font-family="${FONT}" font-size="19" fill="#bbb">combat</text>`);
  const round = Number.isFinite(c.round) ? `R${c.round}` : "Fight";
  const malice = Number.isFinite(c.malice) ? `MALICE ${c.malice}` : "";
  return svg(`<rect width="144" height="144" fill="#140303"/><rect x="2" y="2" width="140" height="140" rx="14" fill="none" stroke="#ff3b3b" stroke-width="3"/>`
    + (malice ? `<text x="72" y="30" text-anchor="middle" font-family="Consolas, monospace" font-size="17" fill="#ffb0a8">${malice}</text>` : "")
    + `<text x="72" y="${malice ? 88 : 82}" text-anchor="middle" font-family="${FONT}" font-size="${round.length > 3 ? 36 : 46}" font-weight="700" fill="#ff6a6a">${round}</text>`
    + `<text x="72" y="122" text-anchor="middle" font-family="${FONT}" font-size="17" fill="#ddd">End combat</text>`);
}

// Key 4: Mark. listening: the 3 s note window after a tap.
export function markKey(state, { noting = false } = {}) {
  if (!state) return offlineKey("Mark");
  const n = state.marks?.count || 0;
  const big = n > 0 ? `● ${n}` : "Mark";
  const sub = noting ? "say a note…" : n > 0 ? "marked" : "+ say a note";
  return svg(`<rect width="144" height="144" fill="#000"/>${noting || n > 0 ? `<rect x="2" y="2" width="140" height="140" rx="14" fill="none" stroke="#7cc4ff" stroke-width="${noting ? 5 : 3}"/>` : ""}`
    + `<text x="72" y="78" text-anchor="middle" font-family="${FONT}" font-size="38" font-weight="700" fill="#7cc4ff">${esc(big)}</text>`
    + `<text x="72" y="108" text-anchor="middle" font-family="${FONT}" font-size="18" fill="#bbb">${sub}</text>`);
}

// Initia Bard isn't answering: one look for every key.
export function offlineKey(name) {
  return svg(`<rect width="144" height="144" fill="#000"/><text x="72" y="58" text-anchor="middle" font-family="${FONT}" font-size="20" font-weight="700" fill="#777">${esc(name)}</text>`
    + `<circle cx="72" cy="80" r="6" fill="#555"/><text x="72" y="112" text-anchor="middle" font-family="${FONT}" font-size="15" fill="#888">Initia Bard</text><text x="72" y="131" text-anchor="middle" font-family="${FONT}" font-size="15" fill="#888">not linked</text>`);
}
