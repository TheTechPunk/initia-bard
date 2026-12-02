// Renders svg/*.svg to png/<name>-<size>.png. Small drawings for 16-32 px, full drawings for 48-256 px.
const { chromium } = require('playwright');
const fs = require('fs'), path = require('path');
const dir = __dirname, svgDir = path.join(dir, 'svg'), pngDir = path.join(dir, 'png');
fs.mkdirSync(pngDir, { recursive: true });
const SMALL = [16, 20, 24, 32], FULL = [48, 64, 128, 256];
(async () => {
  const b = await chromium.launch(), pg = await b.newPage({ deviceScaleFactor: 1 });
  for (const f of fs.readdirSync(svgDir).filter(f => f.endsWith('.svg'))) {
    const small = f.endsWith('-small.svg'), base = f.replace(/-(small|full)\.svg$/, '');
    const src = 'data:image/svg+xml;base64,' + fs.readFileSync(path.join(svgDir, f)).toString('base64');
    for (const s of small ? SMALL : FULL) {
      await pg.setViewportSize({ width: s, height: s });
      await pg.setContent(`<html><body style="margin:0;background:transparent"><img src="${src}" width="${s}" height="${s}" style="display:block"></body></html>`);
      await pg.waitForFunction(() => document.images[0].complete);
      await pg.screenshot({ path: path.join(pngDir, `${base}-${s}.png`), omitBackground: true });
    }
  }
  await b.close(); console.log('rendered');
})();
