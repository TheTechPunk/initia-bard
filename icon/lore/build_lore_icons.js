// Lore Desktop tray icons: Lore's face (the green CRT d20 from lore-logo/lore-final.svg) in five states.
//   ready (normal), rec (recording: red dot), listening (bright rim, eyes wide), error (amber), off (grey: starting / not set up)
// Small drawings (16-32 px: thick hex, big eyes, no facets) and full drawings (48-256 px). Writes svg/ and png/,
// then run pack_lore_ico.py to make ../lore-<state>.ico. Needs Playwright (node build_lore_icons.js).
const fs = require('fs'), path = require('path');
const dir = __dirname, svgDir = path.join(dir, 'svg'), pngDir = path.join(dir, 'png');
fs.mkdirSync(svgDir, { recursive: true }); fs.mkdirSync(pngDir, { recursive: true });

const HEX = '32,5.5 55,18.75 55,45.25 32,58.5 9,45.25 9,18.75';
const FACETS = ['32,5.5 9,18.75 32,14', '32,5.5 32,14 55,18.75', '9,18.75 32,14 12.5,45.5', '55,18.75 51.5,45.5 32,14',
  '9,18.75 12.5,45.5 9,45.25', '55,18.75 55,45.25 51.5,45.5', '9,45.25 12.5,45.5 32,58.5', '55,45.25 32,58.5 51.5,45.5',
  '12.5,45.5 51.5,45.5 32,58.5', '32,14 12.5,45.5 51.5,45.5'];
function wave(x0, x1, y, amp, n) {
  const pts = [];
  for (let i = 0; i <= n; i++) { const t = i / n, x = x0 + (x1 - x0) * t; const env = Math.sin(Math.PI * t);
    pts.push(x.toFixed(2) + ',' + (y + Math.sin(t * Math.PI * 4) * amp * env).toFixed(2)); }
  return pts.join(' ');
}
const STATES = {
  ready:     { line: '#4dff7c', eye: '#b8ffc9', bg0: '#0f3a1c', bg1: '#030a05' },
  rec:       { line: '#4dff7c', eye: '#b8ffc9', bg0: '#0f3a1c', bg1: '#030a05', dot: true },
  listening: { line: '#8dffaa', eye: '#e6fff0', bg0: '#1d6b35', bg1: '#06200f', rim: true, wide: true },
  error:     { line: '#ffb347', eye: '#ffe0b0', bg0: '#3a2a0f', bg1: '#0a0703' },
  off:       { line: '#7f8a83', eye: '#c4ccc7', bg0: '#232826', bg1: '#08090a' },
};
function svg(st, small) {
  const s = STATES[st], eyeH = s.wide ? (small ? 9 : 5.2) : (small ? 6.5 : 3.6), eyeY = small ? 30 - eyeH / 2 : 31.4 - eyeH / 2;
  let g = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64"><defs>
<radialGradient id="crt" cx="50%" cy="45%" r="60%"><stop offset="0" stop-color="${s.bg0}"/><stop offset="1" stop-color="${s.bg1}"/></radialGradient>
<filter id="glow" x="-30%" y="-30%" width="160%" height="160%"><feGaussianBlur stdDeviation="${small ? 0.6 : 1.1}" result="b"/><feMerge><feMergeNode in="b"/><feMergeNode in="SourceGraphic"/></feMerge></filter>
<pattern id="scan" width="64" height="2.4" patternUnits="userSpaceOnUse"><rect width="64" height="1.08" fill="#000" opacity=".42"/></pattern></defs>
<rect width="64" height="64" rx="14" fill="url(#crt)"/>`;
  if (s.rim) g += `<rect x="2" y="2" width="60" height="60" rx="12.5" fill="none" stroke="${s.eye}" stroke-width="${small ? 4 : 3}"/>`;
  g += `<g filter="url(#glow)" stroke="${s.line}" stroke-linejoin="round" fill="none">`;
  if (small) g += `<polygon points="${HEX}" stroke-width="5"/>`;
  else { for (const f of FACETS) g += `<polygon points="${f}" stroke-width="1.7"/>`; g += `<polygon points="${HEX}" stroke-width="2.6"/>`; }
  g += `</g><g filter="url(#glow)" fill="${s.eye}" stroke="${s.eye}" stroke-linecap="round">`;
  if (small) g += `<rect x="18" y="${eyeY}" width="11" height="${eyeH}" rx="2.5" stroke="none"/><rect x="35" y="${eyeY}" width="11" height="${eyeH}" rx="2.5" stroke="none"/>` +
    `<polyline points="${wave(18, 46, 43, 4.5, 24)}" fill="none" stroke-width="4"/>`;
  else g += `<rect x="23.4" y="${eyeY}" width="7" height="${eyeH}" rx="1.5" stroke="none"/><rect x="33.6" y="${eyeY}" width="7" height="${eyeH}" rx="1.5" stroke="none"/>` +
    `<polyline points="${wave(20.5, 43.5, 39.2, 3, 48)}" fill="none" stroke-width="2.3"/>`;
  g += `</g>`;
  if (!small) g += `<rect width="64" height="64" rx="14" fill="url(#scan)"/>`;
  if (s.dot) g += `<circle cx="${small ? 50 : 52}" cy="${small ? 14 : 12}" r="${small ? 12 : 9}" fill="#ff3b3b" stroke="#1a0000" stroke-width="${small ? 3 : 2.5}"/>`;
  return g + '</svg>';
}
const SMALL = [16, 20, 24, 32], FULL = [48, 64, 128, 256];
(async () => {
  const { chromium } = require('playwright');
  const b = await chromium.launch(), pg = await b.newPage({ deviceScaleFactor: 1 });
  for (const st of Object.keys(STATES)) for (const small of [true, false]) {
    const text = svg(st, small); fs.writeFileSync(path.join(svgDir, `lore-${st}-${small ? 'small' : 'full'}.svg`), text);
    const src = 'data:image/svg+xml;base64,' + Buffer.from(text).toString('base64');
    for (const s of small ? SMALL : FULL) {
      await pg.setViewportSize({ width: s, height: s });
      await pg.setContent(`<html><body style="margin:0;background:transparent"><img src="${src}" width="${s}" height="${s}" style="display:block"></body></html>`);
      await pg.waitForFunction(() => document.images[0].complete);
      await pg.screenshot({ path: path.join(pngDir, `lore-${st}-${s}.png`), omitBackground: true });
    }
  }
  await b.close(); console.log('rendered');
})();
