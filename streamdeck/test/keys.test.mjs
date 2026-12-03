// Key images (src/keys.js): every state draws, says the right thing, and is valid SVG text.
import { test } from "node:test";
import assert from "node:assert/strict";
import { loreKey, pbKey, combatKey, markKey, offlineKey, lines, dataUrl, FACES, esc } from "../src/keys.js";

const S = (o = {}) => ({ lore: { face: "ready", rec: false }, pb: { scene: "Goblin Warren", state: "explore", status: "ok" }, combat: { active: false, round: null, malice: null }, marks: { count: 0 }, ...o });
const ok = (svg) => { assert.match(svg, /^<svg xmlns="http:\/\/www.w3.org\/2000\/svg" width="144" height="144"/); assert.ok(svg.endsWith("</svg>")); return svg; };

test("Lore key: every face draws; Trouble doubles as the error light; REC dot when recording", () => {
  for (const f of FACES) ok(loreKey(S({ lore: { face: f } })));
  assert.match(loreKey(S({ lore: { face: "error" } })), /Trouble/);
  assert.match(loreKey(S({ lore: { face: "listening" } })), /Listening/);
  assert.match(loreKey(S()), /Tap to talk/);
  assert.match(loreKey(S({ lore: { face: "ready", rec: true } })), /#ff2a2a/);
  assert.doesNotMatch(loreKey(S()), /#ff2a2a/);
  assert.notEqual(loreKey(S({ lore: { face: "speaking" } }), { frame: 1 }), loreKey(S({ lore: { face: "speaking" } }), { frame: 4 }), "the mouth moves");
});

test("Pocket Bard key: scene, state strip and status dot", () => {
  const k = ok(pbKey(S()));
  assert.match(k, /Goblin/); assert.match(k, /EXPLORE/); assert.match(k, /#4dff7c/);
  assert.match(pbKey(S({ pb: { scene: "Docks", state: "combat", status: "ok" } })), /fill="#ff3b2f"/);
  assert.match(pbKey(S({ pb: { status: "closed" } })), /NOT OPEN/);
  assert.match(pbKey(S({ pb: { scene: "Tavern", state: "explore", status: "stuck" } })), /STUCK/);
  assert.match(pbKey(S(), { pending: true }), /switching/);
  assert.match(pbKey(S({ pb: { scene: "Tom & Jerry's <Inn>", state: "explore", status: "ok" } })), /Tom &amp;/, "names are escaped");
});

test("long scene names wrap onto three lines at most", () => {
  assert.deepEqual(lines("Goblin Warren"), ["Goblin", "Warren"]);
  assert.equal(lines("The Shattered Sky Cathedral of Endless Night").length, 3);
  assert.ok(lines("Supercalifragilistic")[0].endsWith("…"));
  assert.deepEqual(lines(""), []);
});

test("Combat key: Start when idle; round and Malice in a fight", () => {
  assert.match(ok(combatKey(S())), /Start/);
  const k = ok(combatKey(S({ combat: { active: true, round: 3, malice: 7 } })));
  assert.match(k, /R3/); assert.match(k, /MALICE 7/); assert.match(k, /End combat/);
  assert.match(combatKey(S({ combat: { active: true, round: null, malice: null } })), /Fight/);
});

test("Mark key: count of tonight's marks, and the note window", () => {
  assert.match(ok(markKey(S())), /Mark/);
  assert.match(markKey(S({ marks: { count: 2 } })), /● 2/);
  assert.match(markKey(S(), { noting: true }), /say a note…/);
});

test("no link to Initia Bard: every key says so", () => {
  for (const k of [loreKey(null), pbKey(null), combatKey(null), markKey(null)]) assert.match(ok(k), /not linked/);
  assert.match(offlineKey("X"), /Initia Bard/);
});

test("data URLs for setImage", () => {
  assert.ok(dataUrl("<svg/>").startsWith("data:image/svg+xml;charset=utf8,%3Csvg"));
  assert.equal(esc(`<a href="x">'`), "&lt;a href=&quot;x&quot;&gt;&#39;");
});
