// Lore's ears as a Lore Local API client (deck.mjs), against a stand-in for Initia Bard's LocalApi.cs.
import { test } from "node:test";
import assert from "node:assert/strict";
import { mkdtempSync, writeFileSync, rmSync } from "node:fs";
import { join } from "node:path";
import { tmpdir } from "node:os";
import { WebSocketServer } from "ws";
import { DeckLink, apiFile } from "./deck.mjs";

const wait = (ms) => new Promise((r) => setTimeout(r, ms));

test("finds local-api.json under LOCALAPPDATA", () => {
  assert.equal(apiFile({ LOCALAPPDATA: "C:\\Users\\x\\AppData\\Local" }, () => false).replace(/\\/g, "/"), "C:/Users/x/AppData/Local/InitiaBard/local-api.json");
  assert.equal(apiFile({ LOCALAPPDATA: "C:\\Users\\x\\AppData\\Local" }, (f) => /Lore[\\/]local-api\.json$/.test(f)).replace(/\\/g, "/"), "C:/Users/x/AppData/Local/Lore/local-api.json");
});

test("joins with the token, says hello, takes commands, and sends Lore's state only when it changes", async () => {
  const dir = mkdtempSync(join(tmpdir(), "deck-")), file = join(dir, "local-api.json");
  const seen = [], urls = [];
  const wss = new WebSocketServer({ port: 0, host: "127.0.0.1" });
  wss.on("connection", (ws, req) => { urls.push(req.url); ws.on("message", (d) => seen.push(JSON.parse(String(d)))); setTimeout(() => ws.send(JSON.stringify({ t: "ears", cmd: "talk", ms: 8000 })), 20); });
  await new Promise((r) => wss.on("listening", r));
  writeFileSync(file, JSON.stringify({ v: 1, port: wss.address().port, token: "abc123" }));
  const cmds = [];
  const link = new DeckLink({ file, retryMs: 50, onCommand: (m) => cmds.push(m) }).start();
  await wait(200);
  assert.deepEqual(urls, ["/?token=abc123"]);
  assert.deepEqual(seen[0], { t: "hello", client: "ears", v: 1 });
  assert.equal(cmds[0]?.cmd, "talk");
  link.state({ rec: true, paused: false }); link.state({ rec: true, paused: false }); link.state({ face: "thinking" });
  await wait(100);
  assert.deepEqual(seen.slice(1), [{ t: "ears", rec: true, paused: false }, { t: "ears", face: "thinking" }]);
  link.stop(); wss.close(); rmSync(dir, { recursive: true, force: true });
});

test("with Stream Deck keys off (no file) it waits quietly and joins once the file appears", async () => {
  const dir = mkdtempSync(join(tmpdir(), "deck-")), file = join(dir, "local-api.json");
  const link = new DeckLink({ file, retryMs: 30 }).start();
  await wait(100);
  assert.equal(link.open, false);
  const wss = new WebSocketServer({ port: 0, host: "127.0.0.1" });
  await new Promise((r) => wss.on("listening", r));
  let joined = 0; wss.on("connection", () => joined++);
  writeFileSync(file, JSON.stringify({ v: 1, port: wss.address().port, token: "t" }));
  await wait(200);
  assert.equal(joined, 1); assert.equal(link.open, true);
  link.stop(); wss.close(); rmSync(dir, { recursive: true, force: true });
});
