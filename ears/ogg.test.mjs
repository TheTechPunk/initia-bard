import { test } from "node:test";
import assert from "node:assert/strict";
import { oggOpus, packetSamples } from "./ogg.mjs";

test("pages carry OggS, the right page count and the end-of-stream flag", () => {
  const pkt = Buffer.from([0xfc, 1, 2, 3]); // config 31 (CELT FB 20 ms), code 0
  assert.equal(packetSamples(pkt), 960);
  const ogg = oggOpus(Array.from({ length: 120 }, () => pkt));
  const starts = []; for (let i = ogg.indexOf("OggS"); i >= 0; i = ogg.indexOf("OggS", i + 4)) starts.push(i);
  assert.equal(starts.length, 2 + 3); // head, tags, 50 + 50 + 20 packets
  const last = starts.at(-1);
  assert.equal(ogg[last + 5] & 4, 4);
  assert.equal(Number(ogg.readBigInt64LE(last + 6)), 312 + 120 * 960);
  assert.equal(ogg.subarray(28, 36).toString("ascii"), "OpusHead");
});
