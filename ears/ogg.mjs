// A small Ogg Opus writer: Discord hands us raw Opus packets (20 ms each, 48 kHz); a clip is a valid .ogg file
// that any player and Deepgram can read. RFC 7845 (Ogg Opus) and RFC 3533 (Ogg pages).
const CRC = new Uint32Array(256);
for (let i = 0; i < 256; i++) { let r = i << 24; for (let j = 0; j < 8; j++) r = r & 0x80000000 ? (r << 1) ^ 0x04c11db7 : r << 1; CRC[i] = r >>> 0; }
function crc32(buf) { let c = 0; for (const b of buf) c = ((c << 8) ^ CRC[((c >>> 24) ^ b) & 0xff]) >>> 0; return c; }

function page(packets, { serial, seq, granule, flags = 0 }) {
  const lacing = [];
  for (const p of packets) { let n = p.length; while (n >= 255) { lacing.push(255); n -= 255; } lacing.push(n); }
  const head = Buffer.alloc(27 + lacing.length);
  head.write("OggS", 0, "ascii"); head[4] = 0; head[5] = flags;
  head.writeBigInt64LE(BigInt(granule), 6); head.writeUInt32LE(serial, 14); head.writeUInt32LE(seq, 18); head.writeUInt32LE(0, 22);
  head[26] = lacing.length; Buffer.from(lacing).copy(head, 27);
  const out = Buffer.concat([head, ...packets]);
  out.writeUInt32LE(crc32(out), 22);
  return out;
}

// Samples in one Opus packet, from its TOC byte (RFC 6716 section 3.1). Discord sends 20 ms frames, but check.
export function packetSamples(p) {
  if (!p || !p.length) return 0;
  const toc = p[0], config = toc >> 3, code = toc & 3;
  const size = config < 12 ? [480, 960, 1920, 2880][config & 3] : config < 16 ? [480, 960][config & 1] : [120, 240, 480, 960][config & 3];
  const frames = code === 0 ? 1 : code === 1 || code === 2 ? 2 : p.length > 1 ? p[1] & 0x3f : 1;
  return size * frames;
}

export function oggOpus(packets, { serial = (Math.random() * 0xffffffff) >>> 0, channels = 2 } = {}) {
  const headPkt = Buffer.alloc(19);
  headPkt.write("OpusHead", 0, "ascii"); headPkt[8] = 1; headPkt[9] = channels; headPkt.writeUInt16LE(312, 10); headPkt.writeUInt32LE(48000, 12); headPkt.writeInt16LE(0, 16); headPkt[18] = 0;
  const vendor = Buffer.from("initia-lore-ears");
  const tags = Buffer.alloc(8 + 4 + vendor.length + 4);
  tags.write("OpusTags", 0, "ascii"); tags.writeUInt32LE(vendor.length, 8); vendor.copy(tags, 12); tags.writeUInt32LE(0, 12 + vendor.length);
  const pages = [page([headPkt], { serial, seq: 0, granule: 0, flags: 2 }), page([tags], { serial, seq: 1, granule: 0 })];
  let seq = 2, granule = 312, group = [];
  for (let i = 0; i < packets.length; i++) {
    group.push(packets[i]); granule += packetSamples(packets[i]);
    if (group.length === 50 || i === packets.length - 1) { pages.push(page(group, { serial, seq: seq++, granule, flags: i === packets.length - 1 ? 4 : 0 })); group = []; }
  }
  if (!packets.length) pages.push(page([], { serial, seq: seq++, granule, flags: 4 }));
  return Buffer.concat(pages);
}
