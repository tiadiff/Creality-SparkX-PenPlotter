"""Pictures made with nothing but Python: what the scenarios need of a photo, without installing any library."""

import math
import random
import statistics
import struct
import zlib


def encode_png(width, rows):
    """A gray PNG, given the bytes of its rows."""
    def chunk(kind, content):
        checksum = zlib.crc32(kind + content)
        return struct.pack(">I", len(content)) + kind + content + struct.pack(">I", checksum)

    header = struct.pack(">IIBBBBB", width, len(rows), 8, 0, 0, 0, 0)
    pixels = zlib.compress(b"".join(b"\0" + row for row in rows), 1)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", pixels) + chunk(b"IEND", b"")


def to_byte(shade):
    return max(0, min(255, round(shade)))


def make_gray_picture(shade, width=600, height=400, spot=None):
    """A flat picture. With a spot, a soft blob of that shade in the middle: nothing in it is an edge."""
    if spot is None:
        return encode_png(width, [bytes([to_byte(shade)]) * width] * height)

    across = [math.exp(-((column - width / 2) / width / 0.18) ** 2) for column in range(width)]
    rows = []
    for row in range(height):
        strength = (spot - shade) * math.exp(-((row - height / 2) / height / 0.18) ** 2)
        rows.append(bytes(to_byte(shade + strength * part) for part in across))
    return encode_png(width, rows)


def make_photo(width=4000, height=3000, blobs=140):
    """A large scene with a soft light, sharp edges and the grain of a real photo."""
    generator = random.Random(3)
    scene = [
        (
            generator.uniform(0, width),
            generator.uniform(0, height),
            generator.uniform(40, 260),
            generator.uniform(0.6, 1.6),
            generator.uniform(-90, 90),
        )
        for _ in range(blobs)
    ]
    bell = statistics.NormalDist(0, 7)
    grain = [bell.inv_cdf((value + 0.5) / 256) for value in range(256)]
    noise = generator.randbytes(width * 7 + 1)
    tables = [bytes(to_byte(shade + speck) for speck in grain) for shade in range(256)]
    light = [50 * math.sin(column / 900) for column in range(width + 1)]

    rows = []
    for row in range(height):
        # Where the shade changes along this row: the borders of the blobs, and the light a step at a time
        changes = [(column, 0.0) for column in range(0, width, 40)]
        for x, y, radius, squash, shade in scene:
            inside = radius ** 2 - ((row - y) * squash) ** 2
            if inside > 0:
                half = math.sqrt(inside)
                changes.append((max(0, min(width, int(x - half))), shade))
                changes.append((max(0, min(width, int(x + half))), -shade))
        changes.sort()

        base = 150 + 30 * math.cos(row / 700)
        blob = 0.0
        first = generator.randrange(width * 6)
        pieces = []
        for number, (column, change) in enumerate(changes):
            blob += change
            end = changes[number + 1][0] if number + 1 < len(changes) else width
            if end > column:
                table = tables[to_byte(base + light[column] + blob)]
                pieces.append(noise[first + column:first + end].translate(table))
        rows.append(b"".join(pieces))
    return encode_png(width, rows)
