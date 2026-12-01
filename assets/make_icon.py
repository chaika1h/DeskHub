"""Draws the DeskHub app icon (a modern rounded Fluent tile with a hub emblem)
and writes src/DeskHub/Assets/app.ico.

Run from the repository root:  python3 assets/make_icon.py
"""
import math
import os
from PIL import Image, ImageDraw

SCALE = 4  # draw large, then downsample for smooth edges
BASE = 256


def draw(size: int) -> Image.Image:
    s = BASE * SCALE
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # Tile: modern Windows 11 Fluent blue-to-teal vertical gradient, rounded.
    top, bottom = (32, 118, 224), (20, 178, 166)
    tile = Image.new("RGBA", (s, s))
    td = ImageDraw.Draw(tile)
    for y in range(s):
        t = y / (s - 1)
        td.line([(0, y), (s, y)], fill=tuple(int(a + (b - a) * t) for a, b in zip(top, bottom)) + (255,))
    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, s - 1, s - 1], radius=int(s * 0.22), fill=255)
    img.paste(tile, (0, 0), mask)

    # Subtle inner border sheen
    d.rounded_rectangle(
        [int(s * 0.02), int(s * 0.02), s - int(s * 0.02), s - int(s * 0.02)],
        radius=int(s * 0.20),
        outline=(255, 255, 255, 48),
        width=max(2, int(s * 0.015)),
    )

    # Central hub emblem: center ring + 3 satellite peripheral nodes (top, bottom-left, bottom-right)
    cx, cy = s * 0.5, s * 0.51
    orbit = s * 0.26
    angles = [-90, 150, 30]  # triangle of 3 connected peripherals
    spoke_w = max(4, int(s * 0.055))
    white = (255, 255, 255, 255)
    soft = (255, 255, 255, 215)

    nodes = []
    for deg in angles:
        rad = math.radians(deg)
        nx = cx + orbit * math.cos(rad)
        ny = cy + orbit * math.sin(rad)
        nodes.append((nx, ny))
        d.line([(cx, cy), (nx, ny)], fill=soft, width=spoke_w)

    # Outer satellite dots
    sat_r = s * 0.085
    for nx, ny in nodes:
        d.ellipse([nx - sat_r, ny - sat_r, nx + sat_r, ny + sat_r], fill=white)

    # Center hub circle (white ring with tinted inner core)
    hub_r = s * 0.125
    d.ellipse([cx - hub_r, cy - hub_r, cx + hub_r, cy + hub_r], fill=white)
    core_r = s * 0.052
    d.ellipse([cx - core_r, cy - core_r, cx + core_r, cy + core_r], fill=(26, 146, 196, 255))

    return img.resize((size, size), Image.LANCZOS)


def main() -> None:
    here = os.path.dirname(os.path.abspath(__file__))
    out = os.path.join(here, "..", "src", "DeskHub", "Assets", "app.ico")
    os.makedirs(os.path.dirname(out), exist_ok=True)
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    big = draw(256)
    big.save(out, format="ICO", sizes=[(n, n) for n in sizes])
    print("wrote", os.path.normpath(out))


if __name__ == "__main__":
    main()
