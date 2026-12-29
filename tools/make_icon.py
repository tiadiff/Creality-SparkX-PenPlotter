"""Draws the icon of the program: a pen that has just made a line.

    python tools/make_icon.py

Needs Pillow. Writes src/SparkXPenPlotter/Assets/app.ico, with all the sizes Windows asks for, and docs/images/icon.png.
"""

import math
from pathlib import Path

from PIL import Image, ImageDraw

REPOSITORY = Path(__file__).resolve().parents[1]
ICON = REPOSITORY / "src" / "SparkXPenPlotter" / "Assets" / "app.ico"
PICTURE = REPOSITORY / "docs" / "images" / "icon.png"
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]

SIDE = 1024  # It is drawn large and then reduced: this is how the edges become smooth
SLATE_TOP = (30, 41, 59)
SLATE_BOTTOM = (15, 23, 42)
CYAN = (56, 189, 248)
WHITE = (248, 250, 252)
GRAY = (148, 163, 184)
AMBER = (245, 158, 11)


def draw_background():
    shades = Image.new("RGBA", (1, SIDE))
    for y in range(SIDE):
        part = y / (SIDE - 1)
        color = tuple(round(a + (b - a) * part) for a, b in zip(SLATE_TOP, SLATE_BOTTOM))
        shades.putpixel((0, y), color + (255,))
    mask = Image.new("L", (SIDE, SIDE), 0)
    ImageDraw.Draw(mask).rounded_rectangle((16, 16, SIDE - 17, SIDE - 17), radius=210, fill=255)
    background = Image.new("RGBA", (SIDE, SIDE), (0, 0, 0, 0))
    background.paste(shades.resize((SIDE, SIDE)), (0, 0), mask)
    return background


def draw_line(draw, points, width, color):
    """Round at the ends and at the corners, which Pillow leaves open."""
    draw.line(points, fill=color, width=width, joint="curve")
    for x, y in points:
        draw.ellipse((x - width / 2, y - width / 2, x + width / 2, y + width / 2), fill=color)


def make_wave(tip, width):
    """The line the pen has made: it ends at the tip."""
    left, right = 150, tip[0]
    points = []
    for step in range(121):
        part = step / 120
        x = left + (right - left) * part
        points.append((x, tip[1] - 66 * math.sin(part * 2 * math.pi) * (1 - 0.35 * part)))
    return points


def draw_pen(draw, tip, angle):
    """A pen seen from the side. Its measures are along the pen, from the tip, and across it."""
    along = (math.cos(angle), math.sin(angle))
    across = (-along[1], along[0])

    def at(distance, side):
        return (tip[0] + along[0] * distance + across[0] * side, tip[1] + along[1] * distance + across[1] * side)

    def shape(*corners, color):
        draw.polygon([at(*corner) for corner in corners], fill=color)

    shape((0, -8), (0, 8), (64, 38), (64, -38), color=AMBER)
    shape((64, -38), (64, 38), (190, 88), (190, -88), color=GRAY)
    shape((190, -88), (190, 88), (430, 88), (430, -88), color=WHITE)
    shape((430, -88), (430, 88), (480, 88), (480, -88), color=CYAN)
    shape((480, -88), (480, 88), (570, 88), (570, -88), color=WHITE)


def draw_icon():
    icon = draw_background()
    draw = ImageDraw.Draw(icon)
    tip = (530, 760)
    draw_line(draw, make_wave(tip, 74), 74, CYAN)
    draw_pen(draw, tip, math.radians(-54))
    return icon


def main():
    icon = draw_icon()
    ICON.parent.mkdir(parents=True, exist_ok=True)
    PICTURE.parent.mkdir(parents=True, exist_ok=True)
    pictures = [icon.resize((size, size), Image.LANCZOS) for size in SIZES]
    pictures[-1].save(ICON, format="ICO", sizes=[(size, size) for size in SIZES], append_images=pictures[:-1])
    icon.resize((256, 256), Image.LANCZOS).save(PICTURE)
    print(ICON)
    print(PICTURE)


if __name__ == "__main__":
    main()
