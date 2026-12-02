"""Initia Bard tray/app icon concepts, in the Lore logo's grammar (64 grid, rx14 CRT tile, vector d20, phosphor glow).
Each concept has a FULL drawing (48px and up) and a SMALL pixel-friendly drawing (16-32px: no glow, no scanlines, thick lines).
Status = phosphor colour: green connected, amber Pocket Bard closed, red error, grey starting / not set up.
Writes SVGs to ./svg; render.js turns them into PNGs, pack_ico.py into .ico files."""
import math
from pathlib import Path

OUT = Path(__file__).parent / "svg"; OUT.mkdir(exist_ok=True)

TOP, UL, UR, LL, LR, BOT = (32, 5.5), (9, 18.75), (55, 18.75), (9, 45.25), (55, 45.25), (32, 58.5)
T, L, R = (32, 14), (12.5, 45.5), (51.5, 45.5)
FACETS = [[TOP, UL, T], [TOP, T, UR], [UL, T, L], [UR, R, T], [UL, L, LL], [UR, LR, R],
          [LL, L, BOT], [LR, BOT, R], [L, R, BOT], [T, L, R]]
HEX = [TOP, UR, LR, BOT, LL, UL]
P = lambda pts: " ".join("%.2f,%.2f" % p for p in pts)

PAL = {  # bg-centre, bg-edge, die fill, line, glow
    "green": ("#0f3a1c", "#030a05", "#0a2412", "#4dff7c", "#b8ffc9"),
    "amber": ("#3d2606", "#0a0602", "#2a1806", "#ffb02e", "#ffe2a8"),
    "red":   ("#3f0f0d", "#0b0303", "#2a0a09", "#ff5a4a", "#ffc4bc"),
    "grey":  ("#252b2a", "#060707", "#171b1b", "#aab6b1", "#e6eeea"),
}

def defs(p):
    return f'''<defs>
<pattern id="scan" width="64" height="2.4" patternUnits="userSpaceOnUse"><rect width="64" height="1.08" fill="#000" opacity=".42"/></pattern>
<filter id="glow" x="-30%" y="-30%" width="160%" height="160%"><feGaussianBlur stdDeviation="1.1" result="b"/><feMerge><feMergeNode in="b"/><feMergeNode in="SourceGraphic"/></feMerge></filter>
<radialGradient id="crt" cx="50%" cy="45%" r="60%"><stop offset="0" stop-color="{p[0]}"/><stop offset="1" stop-color="{p[1]}"/></radialGradient>
</defs>'''

def svg(p, body): return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">{defs(p)}{body}</svg>'
def tile(): return '<rect width="64" height="64" rx="14" fill="url(#crt)"/>'
def tile_small(): return '<rect x="0.5" y="0.5" width="63" height="63" rx="12" fill="url(#crt)"/>'
SCAN = '<rect width="64" height="64" rx="14" fill="url(#scan)"/>'

def wireframe(p, w=1.7, outer=2.6):
    lines = "".join(f'<polygon points="{P(f)}" fill="none"/>' for f in FACETS)
    return (f'<polygon points="{P(HEX)}" fill="{p[2]}" opacity=".55"/>'
            f'<g filter="url(#glow)" stroke="{p[3]}" stroke-width="{w}" stroke-linejoin="round">{lines}'
            f'<polygon points="{P(HEX)}" fill="none" stroke-width="{outer}"/></g>')

def note(cx, cy, s, col, w):
    """Eighth note: head centred at (cx, cy), scale s (1 = ~24 units tall)."""
    hx, hy = cx, cy
    sx = hx + 4.3 * s
    top = hy - 20 * s
    head = f'<ellipse cx="{hx:.2f}" cy="{hy:.2f}" rx="{5.0*s:.2f}" ry="{3.7*s:.2f}" transform="rotate(-22 {hx:.2f} {hy:.2f})" fill="{col}"/>'
    stem = f'<line x1="{sx:.2f}" y1="{hy-1*s:.2f}" x2="{sx:.2f}" y2="{top:.2f}" stroke="{col}" stroke-width="{w}" stroke-linecap="round"/>'
    flag = (f'<path d="M{sx:.2f},{top:.2f} c{3.5*s:.2f},{3.2*s:.2f} {8.5*s:.2f},{4.5*s:.2f} {6.5*s:.2f},{11*s:.2f}" '
            f'fill="none" stroke="{col}" stroke-width="{w}" stroke-linecap="round"/>')
    return head + stem + flag

# ---------- A: Bard Die - Lore's d20, a music note on the centre face ----------
def a_full(p):
    return svg(p, tile() + wireframe(p) +
               f'<g filter="url(#glow)">{note(27.4, 39.6, 0.74, p[4], 2.5)}</g>' + SCAN)

def a_small(p):
    return svg(p, tile_small() +
               f'<polygon points="{P(HEX)}" fill="{p[2]}"/>'
               f'<polygon points="{P(HEX)}" fill="none" stroke="{p[3]}" stroke-width="5" stroke-linejoin="round"/>' +
               note(27.6, 42.5, 1.12, p[4], 5.2))

# ---------- B: Scope - the die's silhouette filled by a glowing equaliser ----------
EQ = [0.35, 0.7, 1.0, 0.6, 0.85, 0.45]
def eq_bars(col, x0, x1, base, hmax, gap, EQ=EQ):
    n = len(EQ); bw = (x1 - x0 - gap * (n - 1)) / n
    return "".join(f'<rect x="{x0 + i*(bw+gap):.2f}" y="{base - h*hmax:.2f}" width="{bw:.2f}" height="{h*hmax:.2f}" rx="{min(1.2, bw/3):.2f}" fill="{col}"/>'
                   for i, h in enumerate(EQ))

def b_full(p):
    return svg(p, tile() + f'<polygon points="{P(HEX)}" fill="{p[2]}" opacity=".55"/>' +
               f'<g filter="url(#glow)"><polygon points="{P(HEX)}" fill="none" stroke="{p[3]}" stroke-width="2.6" stroke-linejoin="round"/>'
               f'<line x1="14" y1="45.5" x2="50" y2="45.5" stroke="{p[3]}" stroke-width="1.4" opacity=".6"/>'
               + eq_bars(p[4], 16.5, 47.5, 43.5, 26, 1.8) + '</g>' + SCAN)

def b_small(p):
    return svg(p, tile_small() + f'<polygon points="{P(HEX)}" fill="{p[2]}"/>'
               f'<polygon points="{P(HEX)}" fill="none" stroke="{p[3]}" stroke-width="5" stroke-linejoin="round"/>' +
               eq_bars(p[4], 17, 47, 46, 30, 4.4, EQ=[0.45, 1.0, 0.6, 0.8]))

# ---------- C: Lore Listens - Lore's own face, wearing headphones ----------
def wave(x0, x1, y, amp, n=3, steps=48):
    return P([(x0 + (x1 - x0) * i / steps, y - amp * math.sin(math.pi * i / steps) * math.sin(2 * math.pi * n * i / steps)) for i in range(steps + 1)])

def phones(col, w, cup_w, cup_h):
    band = f'<path d="M7.5,30 C7.5,8 56.5,8 56.5,30" fill="none" stroke="{col}" stroke-width="{w}" stroke-linecap="round"/>'
    cups = (f'<rect x="{7.5-cup_w/2:.2f}" y="{30-cup_h/2+3:.2f}" width="{cup_w}" height="{cup_h}" rx="{cup_w/2.4:.2f}" fill="{col}"/>'
            f'<rect x="{56.5-cup_w/2:.2f}" y="{30-cup_h/2+3:.2f}" width="{cup_w}" height="{cup_h}" rx="{cup_w/2.4:.2f}" fill="{col}"/>')
    return band + cups

def c_full(p):
    eyes = ('<rect x="23.4" y="29.6" width="7" height="3.6" rx="1.5"/>'
            '<rect x="33.6" y="29.6" width="7" height="3.6" rx="1.5"/>')
    return svg(p, tile() + wireframe(p) +
               f'<g filter="url(#glow)" fill="{p[4]}" stroke="{p[4]}" stroke-linecap="round"><g stroke="none">{eyes}</g>'
               f'<polyline points="{wave(20.5, 43.5, 39.2, 3.2)}" fill="none" stroke-width="2.3"/></g>' +
               f'<g filter="url(#glow)">{phones(p[4], 3.2, 8, 17)}</g>' + SCAN)

def c_small(p):
    return svg(p, tile_small() + f'<polygon points="{P(HEX)}" fill="{p[2]}"/>'
               f'<polygon points="{P(HEX)}" fill="none" stroke="{p[3]}" stroke-width="4" stroke-linejoin="round" opacity=".75"/>'
               f'<g fill="{p[4]}"><rect x="20" y="26" width="10.5" height="7" rx="2"/><rect x="33.5" y="26" width="10.5" height="7" rx="2"/></g>'
               f'<polyline points="22,42 27,38 32,44 37,38 42,42" fill="none" stroke="{p[4]}" stroke-width="4.4" stroke-linecap="round" stroke-linejoin="round"/>' +
               phones(p[4], 5.2, 11, 21))

CONCEPTS = {"a-bard-die": (a_full, a_small), "b-scope": (b_full, b_small), "c-lore-listens": (c_full, c_small)}

if __name__ == "__main__":
    for name, (full, small) in CONCEPTS.items():
        for st, pal in PAL.items():
            (OUT / f"{name}-{st}-full.svg").write_text(full(pal))
            (OUT / f"{name}-{st}-small.svg").write_text(small(pal))
    print("ok")
