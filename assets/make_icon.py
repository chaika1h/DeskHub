"""Draws the app icon (a mouse on a rounded tile) and writes src/ViperControl/Assets/app.ico.

Run from the repository root:  python3 assets/make_icon.py
"""
import os
from PIL import Image, ImageDraw

SCALE = 4  # draw large, then downsample for smooth edges
BASE = 256


def draw(size: int) -> Image.Image:
    s = BASE * SCALE
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # Tile: teal-to-green vertical gradient, rounded.
    top, bottom = (24, 160, 140), (40, 190, 90)
    tile = Image.new("RGBA", (s, s))
    td = ImageDraw.Draw(tile)
    for y in range(s):
        t = y / (s - 1)
        td.line([(0, y), (s, y)], fill=tuple(int(a + (b - a) * t) for a, b in zip(top, bottom)) + (255,))
    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, s - 1, s - 1], radius=int(s * 0.22), fill=255)
    img.paste(tile, (0, 0), mask)

    # Mouse body.
    w, h = s * 0.42, s * 0.64
    left, topy = (s - w) / 2, (s - h) / 2
    d.rounded_rectangle([left, topy, left + w, topy + h], radius=int(w / 2), fill=(255, 255, 255, 255))

    # Button split and scroll wheel.
    green = (30, 150, 110, 255)
    line = max(2, int(s * 0.022))
    cx = s / 2
    d.line([(cx, topy + h * 0.04), (cx, topy + h * 0.40)], fill=green, width=line)
    d.line([(left + w * 0.06, topy + h * 0.40), (left + w * 0.94, topy + h * 0.40)], fill=green, width=line)
    ww, wh = w * 0.13, h * 0.13
    d.rounded_rectangle([cx - ww / 2, topy + h * 0.13, cx + ww / 2, topy + h * 0.13 + wh],
                        radius=int(ww / 2), fill=green)

    return img.resize((size, size), Image.LANCZOS)


def main() -> None:
    here = os.path.dirname(os.path.abspath(__file__))
    out = os.path.join(here, "..", "src", "ViperControl", "Assets", "app.ico")
    os.makedirs(os.path.dirname(out), exist_ok=True)
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    big = draw(256)
    big.save(out, format="ICO", sizes=[(n, n) for n in sizes])
    big.save(os.path.join(here, "icon-preview.png"))
    print("wrote", os.path.normpath(out))


if __name__ == "__main__":
    main()
