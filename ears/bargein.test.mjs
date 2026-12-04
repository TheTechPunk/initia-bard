// Barge-in (bargein.mjs): when the Director's words may cut Lore off.
import { test } from "node:test";
import assert from "node:assert/strict";
import { Barge, onlyNoise, isEcho, MIN_LINE_MS, GRACE_MS } from "./bargein.mjs";

const LINE = "Previously: the heroes reach Paragon's Rest and the blacksmith Marty Loscan refuses to forge the key.";

function setup(m = {}, ms = 30_000) {
  const c = { t: 10_000 };
  const b = new Barge({ now: () => c.t });
  b.start({ id: "recap:7", barge: true, text: LINE, ...m }, ms);
  c.t += GRACE_MS + 50;
  return { b, c };
}

test("real words while a long line plays cut Lore off, once", () => {
  const { b } = setup();
  assert.equal(b.check("stop"), true);
  assert.deepEqual([b.last.id, b.count], ["recap:7", 1]);
  assert.equal(b.check("stop reading"), false, "once per line");
});

test("off unless Initia marked the line (the switch) and it's longer than a quick ack", () => {
  assert.equal(setup({ barge: false }).b.check("next track"), false);
  assert.equal(setup({}, MIN_LINE_MS - 100).b.check("next track"), false);
});

test("listening noises, Lore's own words through the mic, and the first moment don't count", () => {
  assert.ok(onlyNoise("mm hm")); assert.ok(onlyNoise("yeah okay")); assert.ok(onlyNoise(""));
  assert.equal(onlyNoise("yeah stop"), false);
  assert.ok(isEcho("the heroes reach paragon's rest", LINE));
  assert.equal(isEcho("play combat music", LINE), false);
  const { b, c } = setup();
  assert.equal(b.check("uh huh"), false);
  assert.equal(b.check("the blacksmith marty"), false, "echo");
  c.t = 10_000 + 100;
  const early = new Barge({ now: () => c.t }); early.start({ barge: true, text: LINE }, 30_000); c.t += 100;
  assert.equal(early.check("next track"), false, "grace");
});

test("a sentence the Director began before Lore spoke is never an interruption", () => {
  const { b } = setup();
  assert.equal(b.check("and then we go", { startedAt: 9_000 }), false);
  assert.equal(b.check("skip that", { startedAt: 10_200 }), true);
});

test("only while Lore is actually speaking, and not after the line is over or hushed", () => {
  const { b, c } = setup();
  assert.equal(b.check("next track", { speaking: false }), false);
  c.t += 40_000;
  assert.equal(b.check("next track"), false, "line over");
  const h = setup().b; h.stop();
  assert.equal(h.check("next track"), false, "hushed");
});

test("a short ack queued behind the long line keeps it open; an interrupting short line closes it", () => {
  const { b, c } = setup({}, 2000);
  b.start({ id: "heard:1" }, 600);
  c.t += 2000;
  assert.equal(b.check("next track"), true, "still inside the long line + the ack");
  const x = setup().b;
  x.start({ id: "confirm", interrupt: true }, 600);
  assert.equal(x.check("next track"), false);
});
