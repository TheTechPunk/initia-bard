// The plugin's link to Initia Bard (src/link.js), against a stand-in for LocalApi.cs, and the press-and-hold key.
import { test } from "node:test";
import assert from "node:assert/strict";
import { mkdtempSync, writeFileSync, rmSync } from "node:fs";
import { join } from "node:path";
import { tmpdir } from "node:os";
import { WebSocketServer } from "ws";
import { Link, HoldKey, apiFile } from "../src/link.js";

const wait = (ms) => new Promise((r) => setTimeout(r, ms));
async function bard(token, onCmd) {
  const wss = new WebSocketServer({ port: 0, host: "127.0.0.1", verifyClient: ({ req }) => req.url === `/?token=${token}` });
  const got = [];
  wss.on("connection", (ws) => {
    ws.send(JSON.stringify({ t: "welcome", v: 1 }));
    ws.send(JSON.stringify({ t: "state", lore: { face: "ready" }, pb: { scene: "Tavern", state: "explore", status: "ok" } }));
    ws.on("message", (d) => { const m = JSON.parse(String(d)); got.push(m); if (m.t === "cmd") onCmd(ws, m); });
  });
  await new Promise((r) => wss.on("listening", r));
  return { wss, got, port: wss.address().port };
}

test("local-api.json lives under LOCALAPPDATA\\InitiaBard", () => {
  assert.equal(apiFile({ LOCALAPPDATA: "/x" }, () => false).replace(/\\/g, "/"), "/x/InitiaBard/local-api.json");
  // After the rename (MIGRATION.md) Lore's folder wins when it has the file.
  assert.equal(apiFile({ LOCALAPPDATA: "/x" }, (f) => f.replace(/\\/g, "/") === "/x/Lore/local-api.json").replace(/\\/g, "/"), "/x/Lore/local-api.json");
});

test("links with the token from local-api.json, says hello, gets state, and resolves commands with Bard's ack", async () => {
  const dir = mkdtempSync(join(tmpdir(), "sd-")), file = join(dir, "local-api.json");
  const b = await bard("s3cret", (ws, m) => ws.send(JSON.stringify({ t: "ack", id: m.id, ok: m.cmd === "pb.next", ...(m.cmd !== "pb.next" ? { error: "Pocket Bard is not open." } : {}) })));
  writeFileSync(file, JSON.stringify({ v: 1, port: b.port, token: "s3cret" }));
  const states = [];
  const link = new Link({ file, retryMs: 30, onState: (s) => states.push(s) }).start();
  await wait(150);
  assert.equal(link.open, true);
  assert.deepEqual(b.got[0], { t: "hello", client: "streamdeck", v: 1 });
  assert.equal(states[0].pb.scene, "Tavern");
  assert.deepEqual(await link.command("pb.next"), { t: "ack", id: "k1", ok: true });
  const bad = await link.command("pb.prev");
  assert.equal(bad.ok, false); assert.match(bad.error, /not open/);
  link.stop(); b.wss.close(); rmSync(dir, { recursive: true, force: true });
});

test("Initia Bard going away: keys go to 'not linked', presses fail fast, and it links again when Bard is back", async () => {
  const dir = mkdtempSync(join(tmpdir(), "sd-")), file = join(dir, "local-api.json");
  let b = await bard("one", () => {});
  writeFileSync(file, JSON.stringify({ v: 1, port: b.port, token: "one" }));
  const states = [];
  const link = new Link({ file, retryMs: 30, ackMs: 5000, onState: (s) => states.push(s) }).start();
  await wait(150);
  const waiting = link.command("combat.toggle"); // Bard never answers this one
  for (const c of b.wss.clients) c.terminate();
  b.wss.close();
  assert.equal((await waiting).ok, false);
  await wait(50);
  assert.equal(states.at(-1), null);
  assert.equal((await link.command("mark.tap")).error, "Initia Bard isn't linked.");
  b = await bard("two", () => {}); // a new start: new port, new token
  writeFileSync(file, JSON.stringify({ v: 1, port: b.port, token: "two" }));
  await wait(200);
  assert.equal(link.open, true); assert.equal(states.at(-1).pb.scene, "Tavern");
  link.stop(); b.wss.close(); rmSync(dir, { recursive: true, force: true });
});

test("a press Bard never answers times out with a reason", async () => {
  const dir = mkdtempSync(join(tmpdir(), "sd-")), file = join(dir, "local-api.json");
  const b = await bard("t", () => {});
  writeFileSync(file, JSON.stringify({ v: 1, port: b.port, token: "t" }));
  const link = new Link({ file, retryMs: 30, ackMs: 100 }).start();
  await wait(150);
  assert.deepEqual(await link.command("undo.last"), { ok: false, error: "Initia Bard didn't answer." });
  link.stop(); b.wss.close(); rmSync(dir, { recursive: true, force: true });
});

test("Pocket Bard key: a tap is next, holding one second is back (fired while still held)", () => {
  let fire = null; const did = [];
  const h = new HoldKey({ holdMs: 1000, onTap: () => did.push("next"), onHold: () => did.push("prev"), setTimer: (f) => { fire = f; return 1; }, clearTimer: () => {} });
  h.keyDown(); h.keyUp();
  assert.deepEqual(did, ["next"]);
  h.keyDown(); fire(); assert.deepEqual(did, ["next", "prev"], "the hold fires before release"); h.keyUp();
  assert.deepEqual(did, ["next", "prev"], "and the release doesn't also tap");
  h.keyUp(); assert.equal(did.length, 2, "a stray key-up does nothing");
});
