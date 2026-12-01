"""
Draws the Inventra Field icons and splash images from the theme tokens (src/theme/tokens.ts).
The mark is a hexagon nut: a hexagon with a hexagonal hole. Re-run after changing a colour:
    python scripts/make-icons.py      (needs Pillow: pip install pillow)
Replace the PNGs in assets/ with designed artwork at any time; app.json only refers to the file names.
"""
import math
from pathlib import Path

from PIL import Image, ImageDraw

OUT = Path(__file__).resolve().parent.parent / "assets"
# Field Kit (light) and Control Room (dark), from the tokens.
LIGHT_BG, LIGHT_MARK, LIGHT_HOLE = "#fbfbf8", "#13493a", "#f2c230"
DARK_BG, DARK_MARK = "#0f1216", "#f0a53a"
SIZE = 1024
SS = 4  # draw larger, then shrink, for smooth edges


def hexagon(cx, cy, r):
    return [(cx + r * math.cos(math.radians(60 * i - 90)), cy + r * math.sin(math.radians(60 * i - 90))) for i in range(6)]


def mark(size, scale, mark_colour, hole_colour, background=None):
    big = size * SS
    img = Image.new("RGBA", (big, big), background or (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    c = big / 2
    r = big / 2 * scale
    d.polygon(hexagon(c, c, r), fill=mark_colour)
    d.polygon(hexagon(c, c, r * 0.46), fill=hole_colour or (0, 0, 0, 0))
    return img.resize((size, size), Image.LANCZOS)


def save(img, name):
    img.save(OUT / name)
    print("wrote", OUT / name)


# App icon (iOS and the store listing): Control Room, the field default.
save(mark(SIZE, 0.62, DARK_MARK, DARK_BG, DARK_BG), "icon.png")
# Android adaptive icon: the mark inside the 66% safe zone, on a solid background set in app.json.
save(mark(SIZE, 0.40, DARK_MARK, DARK_BG), "adaptive-icon.png")
# Android 13+ themed (monochrome) icon: the system colours it.
save(mark(SIZE, 0.40, "#ffffff", None), "adaptive-icon-monochrome.png")
# Splash marks, on the light and dark backgrounds set in app.json.
save(mark(SIZE, 0.9, LIGHT_MARK, LIGHT_HOLE), "splash-icon.png")
save(mark(SIZE, 0.9, DARK_MARK, DARK_BG), "splash-icon-dark.png")
save(mark(48, 0.9, DARK_MARK, DARK_BG, DARK_BG), "favicon.png")
