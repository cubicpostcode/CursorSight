# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.

"""Draws the CursorSight logo and every Store/MSIX asset size. Run: python make_assets.py (needs Pillow)."""
from PIL import Image, ImageDraw
import os

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "Assets")
ORANGE = (230, 159, 0, 255)    # X axis, Okabe-Ito #E69F00
SKY = (86, 180, 233, 255)      # Y axis, Okabe-Ito #56B4E9
BG = (17, 17, 17, 255)

def logo(size, plated=True, pad=0.0, halo_lines=None, pointer=None):
    """Square logo. plated: dark rounded tile; unplated: transparent with a dark halo on the lines.
    The pointer is left out below 64 px, where it only blurs the crosshair."""
    if halo_lines is None: halo_lines = not plated
    if pointer is None: pointer = size >= 64
    S = size * 8  # supersample
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    p = int(S * pad)
    if plated:
        d.rounded_rectangle([p, p, S - 1 - p, S - 1 - p], radius=int((S - 2 * p) * 0.18), fill=BG)
    inner = S - 2 * p
    cx = cy = S // 2
    w = max(int(inner * (0.085 if pointer else 0.11)), 8)   # line width
    gap = int(inner * (0.15 if pointer else 0.12))           # empty square around the pointer
    m = p + int(inner * 0.10)              # line margin from the tile edge
    halo = int(w * 0.40) if halo_lines else 0
    below = cy + (int(inner * 0.27) if pointer else gap)     # the pointer hangs below the centre
    for color, horiz in ((SKY, True), (ORANGE, False)):
        segs = [((m, cy), (cx - gap, cy)), ((cx + gap, cy), (S - m, cy))] if horiz else [((cx, m), (cx, cy - gap)), ((cx, below), (cx, S - m))]
        for a, b in segs:
            box = [min(a[0], b[0]) - w // 2, min(a[1], b[1]) - w // 2, max(a[0], b[0]) + w // 2, max(a[1], b[1]) + w // 2]
            if halo:
                d.rounded_rectangle([box[0] - halo, box[1] - halo, box[2] + halo, box[3] + halo], radius=w // 2 + halo, fill=(0, 0, 0, 255))
            d.rounded_rectangle(box, radius=w // 2, fill=color)
    if not pointer:
        return img.resize((size, size), Image.LANCZOS)
    # White mouse pointer with a black outline, tip at the centre.
    u = inner * 0.0118
    pts = [(0, 0), (0, 17), (4, 13.2), (7, 19.5), (9.6, 18.4), (6.7, 12.2), (12, 12.2)]
    poly = [(cx + x * u, cy + y * u) for x, y in pts]
    d.polygon(poly, fill=(255, 255, 255, 255), outline=(0, 0, 0, 255), width=max(int(u * 1.3), 2))
    return img.resize((size, size), Image.LANCZOS)

def wide(wpx, hpx):
    img = Image.new("RGBA", (wpx, hpx), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([0, 0, wpx - 1, hpx - 1], radius=int(hpx * 0.12), fill=BG)
    s = int(hpx * 0.86)
    img.alpha_composite(logo(s, plated=False, halo_lines=False), ((wpx - s) // 2, (hpx - s) // 2))
    return img

def save(img, name):
    img.save(os.path.join(OUT, name))

os.makedirs(OUT, exist_ok=True)
for scale, px in ((100, 44), (200, 88), (400, 176)):
    save(logo(px, pad=0.0), f"Square44x44Logo.scale-{scale}.png")
for t in (16, 24, 32, 48, 256):
    save(logo(t, plated=False), f"Square44x44Logo.targetsize-{t}_altform-unplated.png")
    save(logo(t, plated=True), f"Square44x44Logo.targetsize-{t}.png")
for scale, px in ((100, 71), (200, 142)):
    save(logo(px, pad=0.08), f"SmallTile.scale-{scale}.png")
for scale, px in ((100, 150), (200, 300)):
    save(logo(px, pad=0.10), f"Square150x150Logo.scale-{scale}.png")
for scale, (w, h) in ((100, (310, 150)), (200, (620, 300))):
    save(wide(w, h), f"Wide310x150Logo.scale-{scale}.png")
for scale, px in ((100, 50), (200, 100)):
    save(logo(px), f"StoreLogo.scale-{scale}.png")

# Store listing logo (1:1 300x300) and the app icon for the exe and tray.
listing = os.path.join(HERE, "StoreListing"); os.makedirs(listing, exist_ok=True)
logo(300).save(os.path.join(listing, "StoreLogo-300x300.png"))
big = logo(256)
big.save(os.path.join(HERE, "..", "legacy", "CursorSight.Wpf", "CursorSight.ico"), sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (256, 256)])
print("assets written")
