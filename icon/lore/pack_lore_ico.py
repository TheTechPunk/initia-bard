"""Packs png/lore-<state>-<size>.png into ../lore-<state>.ico (same layout as ../pack_ico.py:
16-64 px as 32-bit BMP entries for the tray and System.Drawing.Icon, 128/256 px as PNG)."""
import io, struct
from pathlib import Path
from PIL import Image
D = Path(__file__).parent
SIZES = [16, 20, 24, 32, 48, 64, 128, 256]

def entry(img, fmt):
    b = io.BytesIO(); img.save(b, "ICO", sizes=[img.size], bitmap_format=fmt); raw = b.getvalue()
    w, h, cc, r, planes, bpp, size, off = struct.unpack("<BBBBHHII", raw[6:22])
    return (w, h, cc, r, planes, bpp), raw[off:off + size]

for st in ["ready", "rec", "listening", "error", "off"]:
    parts = [entry(Image.open(D / "png" / f"lore-{st}-{s}.png").convert("RGBA"), "png" if s >= 128 else "bmp") for s in SIZES]
    out = io.BytesIO(); out.write(struct.pack("<HHH", 0, 1, len(parts)))
    off = 6 + 16 * len(parts)
    for (w, h, cc, r, planes, bpp), data in parts:
        out.write(struct.pack("<BBBBHHII", w, h, cc, r, planes, bpp, len(data), off)); off += len(data)
    for _, data in parts: out.write(data)
    (D.parent / f"lore-{st}.ico").write_bytes(out.getvalue())
print("ok")
