"""Packs png/a-bard-die-<state>-<size>.png into ico/initia-bard-<state>.ico.
16-64 px are stored as classic 32-bit BMP entries (safest for the Windows tray and System.Drawing.Icon),
128 and 256 px as PNG entries (Vista+ standard) to keep the files small. Small sizes are hand-drawn, not downscaled."""
import io, struct
from pathlib import Path
from PIL import Image
D = Path(__file__).parent; (D / "ico").mkdir(exist_ok=True)
SIZES = [16, 20, 24, 32, 48, 64, 128, 256]

def entry(img, fmt):
    """Encode one image as a single-image ICO with Pillow and return (dir entry minus offset, data)."""
    b = io.BytesIO(); img.save(b, "ICO", sizes=[img.size], bitmap_format=fmt); raw = b.getvalue()
    w, h, cc, r, planes, bpp, size, off = struct.unpack("<BBBBHHII", raw[6:22])
    return (w, h, cc, r, planes, bpp), raw[off:off + size]

for st in ["green", "amber", "red", "grey"]:
    parts = []
    for s in SIZES:
        img = Image.open(D / "png" / f"a-bard-die-{st}-{s}.png").convert("RGBA")
        parts.append(entry(img, "png" if s >= 128 else "bmp"))
    out = io.BytesIO(); out.write(struct.pack("<HHH", 0, 1, len(parts)))
    off = 6 + 16 * len(parts)
    for (w, h, cc, r, planes, bpp), data in parts:
        out.write(struct.pack("<BBBBHHII", w, h, cc, r, planes, bpp, len(data), off)); off += len(data)
    for _, data in parts: out.write(data)
    (D / "ico" / f"initia-bard-{st}.ico").write_bytes(out.getvalue())
print("ok")
