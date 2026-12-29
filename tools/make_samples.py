"""Makes the drawings that come with the program.

    python tools/make_samples.py

Writes them in samples/. Only the standard library is needed. The letters are the ones the program writes with, taken from
its source. calibrazione.svg is not made here: it was drawn by hand.
"""

import math
import re
import sys
from pathlib import Path

REPOSITORY = Path(__file__).resolve().parents[1]
SAMPLES = REPOSITORY / "samples"
FONT = REPOSITORY / "src" / "SparkXPenPlotter" / "Services" / "Import" / "StrokeFont.cs"

sys.path.insert(0, str(REPOSITORY / "cli"))
from pen_plotter import parse_path_data  # noqa: E402

BLACK = "#000000"
RED = "#dc2626"
BLUE = "#2563eb"
ORANGE = "#f59e0b"
WHITE = "#ffffff"


def number(value):
    """At most three decimals, and no more digits than needed."""
    written = f"{value:.3f}".rstrip("0").rstrip(".")
    return "0" if written == "-0" else written


# --- Letters -----------------------------------------------------------------------------------------------------------

class Lettering:
    """The single-stroke letters of the program. A capital is 14 high and stands on Y = 14."""

    CAPITAL = 14
    SPACING = 3.2
    SPACE = 5.5

    def __init__(self, source):
        constants = dict(re.findall(r'private const string (\w+) = "([^"]+)";', source))
        self._shapes = {}
        for character, value in re.findall(r"\['(\\?.)'\] = ([^\n]+?),?\n", source):
            parts = [part.strip() for part in value.split(" + ")]
            if all(part in constants or re.fullmatch(r'"[^"]*"', part) for part in parts):
                shape = "".join(constants.get(part) or part.strip('"') for part in parts)
                self._shapes[character.lstrip("\\") or "\\"] = shape

    def lay(self, row):
        """The shapes of a row, each with its position, and the width of the row."""
        placed = []
        x = 0
        end = 0
        for character in row:
            if character == " ":
                x += self.SPACE
                end = x
                continue
            shape = self._shapes[character]
            columns = [point[0] for stroke in parse_path_data(shape) for point in stroke]
            placed.append((shape, x - min(columns)))
            end = x + max(columns) - min(columns)
            x = end + self.SPACING
        return placed, end


LETTERS = Lettering(FONT.read_text(encoding="utf-8"))


def move_shape(shape, offset, x, y, scale, angle):
    """The shape of a letter in its place on the sheet. The angle is in degrees, clockwise."""
    turn = math.radians(angle)

    def place(px, py):
        px = (px + offset) * scale
        py = (py - LETTERS.CAPITAL) * scale
        return f"{number(x + px * math.cos(turn) - py * math.sin(turn))} {number(y + px * math.sin(turn) + py * math.cos(turn))}"

    data = []
    column = row = 0
    for command, arguments in re.findall(r"([MLHVCAZ])([^MLHVCAZ]*)", shape):
        values = [float(value) for value in re.findall(r"-?\d*\.?\d+", arguments)]
        if command == "H":
            column = values[-1]
            data.append("L" + place(column, row))
        elif command == "V":
            row = values[-1]
            data.append("L" + place(column, row))
        elif command == "A":
            for start in range(0, len(values), 7):
                rx, ry, rotation, large, sweep, column, row = values[start:start + 7]
                data.append(
                    f"A{number(rx * scale)} {number(ry * scale)} {number(rotation + angle)} {large:.0f} {sweep:.0f} "
                    + place(column, row))
        elif command != "Z":
            data.append(command + " ".join(place(px, py) for px, py in zip(values[::2], values[1::2])))
            column, row = values[-2:]
        else:
            data.append("Z")
    return "".join(data)


# --- SVG ---------------------------------------------------------------------------------------------------------------

class Drawing:
    """An SVG in millimeters, made of lines a pen can follow."""

    def __init__(self, width, height, title, description):
        self.width = width
        self.height = height
        self._title = title
        self._description = description
        self._rows = []
        self._indent = "  "

    def group(self, name, color=None, width=0.3):
        """What follows, until the next group, has this color."""
        self.end_group()
        look = "" if color is None else (
            f' fill="none" stroke="{color}" stroke-width="{number(width)}" stroke-linecap="round" stroke-linejoin="round"')
        self._rows.append(f'  <g id="{name}"{look}>')
        self._indent = "    "

    def end_group(self):
        if self._indent == "    ":
            self._rows.append("  </g>")
        self._indent = "  "

    def add(self, element):
        self._rows.append(self._indent + element)

    def path(self, data, look=""):
        self.add(f'<path d="{data}"{" " + look if look else ""} />')

    def lines(self, lines):
        """Separate lines, in a single path."""
        self.path("".join(f"M{number(x1)} {number(y1)}L{number(x2)} {number(y2)}" for x1, y1, x2, y2 in lines))

    def circle(self, x, y, radius):
        self.add(f'<circle cx="{number(x)}" cy="{number(y)}" r="{number(radius)}" />')

    def rectangle(self, x, y, width, height):
        self.add(f'<rect x="{number(x)}" y="{number(y)}" width="{number(width)}" height="{number(height)}" />')

    def write(self, row, x, y, height, align=0.0, angle=0):
        """A row of text that stands on Y. The alignment goes from 0, X is at its beginning, to 1, at its end."""
        scale = height / LETTERS.CAPITAL
        placed, width = LETTERS.lay(row)
        shapes = (move_shape(shape, offset - width * align, x, y, scale, angle) for shape, offset in placed)
        self.path("".join(shapes))

    def save(self, name):
        self.end_group()
        rows = [
            '<?xml version="1.0" encoding="UTF-8"?>',
            "<!-- Made by tools/make_samples.py -->",
            f'<svg xmlns="http://www.w3.org/2000/svg" width="{number(self.width)}mm" height="{number(self.height)}mm" '
            f'viewBox="0 0 {number(self.width)} {number(self.height)}">',
            f"  <title>{self._title}</title>",
            f"  <desc>{self._description}</desc>",
            *self._rows,
            "</svg>",
        ]
        save(name, rows, "utf-8")


def save(name, rows, encoding):
    path = SAMPLES / name
    path.write_text("\n".join(rows) + "\n", encoding=encoding, newline="\n")
    print(f"{path}: {path.stat().st_size} byte")


# --- The drawings ------------------------------------------------------------------------------------------------------

def make_pen_test():
    drawing = Drawing(
        164, 112, "Prova della penna",
        "Fa vedere fin dove arriva la penna montata: linee vicine, cerchi piccoli, lettere piccole e punti.")

    drawing.group("titolo", BLACK)
    drawing.write("Prova della penna", 0, 5, 5)
    drawing.write("penna", 92, 5, 2.5)
    drawing.write("foglio", 132, 5, 2.5)
    drawing.lines([(103, 5, 128, 5), (142, 5, 164, 5)])  # To be filled in by hand: a test is compared with the next ones

    # Where the lines become a stain, the next ones cannot be told apart
    drawing.group("linee-vicine", BLACK)
    distances = [3, 2, 1.5, 1, 0.8, 0.6, 0.5, 0.4, 0.3]
    for column, distance in enumerate(distances):
        left = column * 19
        count = round(12 / distance) + 1
        drawing.lines([(left + i * distance, 11, left + i * distance, 27) for i in range(count)])
        drawing.write(number(distance).replace(".", ","), left + 6, 32, 2.5, align=0.5)

    # A circle that does not close, or that is an egg, tells of a pen that moves in its holder
    drawing.group("cerchi", BLACK)
    x = 0
    for diameter in [20, 15, 10, 7, 5, 3, 2, 1]:
        drawing.circle(x + diameter / 2, 49, diameter / 2)
        drawing.write(number(diameter), x + diameter / 2, 64.5, 2.5, align=0.5)
        x += diameter + 5

    drawing.group("raggi", BLACK)
    rays = 48
    turns = [2 * math.pi * i / rays for i in range(rays)]
    drawing.lines([
        (125 + 2.5 * math.cos(turn), 50 + 2.5 * math.sin(turn), 125 + 13 * math.cos(turn), 50 + 13 * math.sin(turn))
        for turn in turns])

    drawing.group("angoli", BLACK)
    for inset in range(0, 9, 2):
        drawing.rectangle(144 + inset, 39 + inset, 20 - 2 * inset, 20 - 2 * inset)

    drawing.group("lettere", BLACK)
    x = 0
    for height in [8, 6, 4, 3, 2.5, 2, 1.5]:
        row = f"{number(height).replace('.', ',')} mm"
        drawing.write(row, x, 82, height)
        x += LETTERS.lay(row)[1] * height / LETTERS.CAPITAL + 6

    # The pen has to come up and touch again each time
    drawing.group("punti-e-trattini", BLACK)
    drawing.path("".join(f"M{number(i * 3)} 92h0" for i in range(28)))
    drawing.lines([(i * 4, 97, i * 4 + 2, 97) for i in range(21)])
    drawing.lines([(i * 3, 102, i * 3 + 2, 102) for i in range(28)])
    drawing.path("M0 112" + "".join(f"L{number(2 + i * 4)} 106L{number(4 + i * 4)} 112" for i in range(21)))

    drawing.group("onda", BLACK)
    for row in range(5):
        y = 92 + row * 5
        drawing.path(f"M92 {y}" + "".join(
            f"Q{number(96 + i * 8)} {y + (-6 if i % 2 == 0 else 6)} {number(100 + i * 8)} {y}" for i in range(9)))
    drawing.save("prova_penna.svg")


def make_ruler():
    edge = 7  # For the figures
    side = 100
    drawing = Drawing(
        side + edge + 3, side + edge + 3, "Righello",
        "Un quadrato di 100 mm con le tacche ogni millimetro: le misure prese con un righello vero devono essere uguali.")
    left, top = edge, 3
    right, bottom = left + side, top + side

    drawing.group("quadrato", BLACK)
    drawing.rectangle(left, top, side, side)
    drawing.lines([(left, top, right, bottom), (right, top, left, bottom)])
    drawing.circle(left + side / 2, top + side / 2, 30)

    def measure(step):
        return 5 if step % 10 == 0 else 3.5 if step % 5 == 0 else 2

    drawing.group("tacche", BLACK)
    drawing.lines([(left + i, bottom, left + i, bottom - measure(i)) for i in range(1, side)])
    drawing.lines([(left, bottom - i, left + measure(i), bottom - i) for i in range(1, side)])
    drawing.lines([(left + i, top, left + i, top + 5) for i in range(10, side, 10)])
    drawing.lines([(right, bottom - i, right - 5, bottom - i) for i in range(10, side, 10)])

    drawing.group("cifre", BLACK)
    for i in range(0, side + 1, 10):
        drawing.write(str(i), left + i, bottom + 4.5, 2.8, align=0.5)
        if i > 0:
            drawing.write(str(i), left - 1.5, bottom - i + 1.4, 2.8, align=1)

    drawing.group("misure", BLACK)
    middle = left + side / 2
    drawing.write("lato 100 mm", middle, top + 12, 3, align=0.5)
    drawing.write("cerchio 60 mm", middle, top + 38, 3, align=0.5)
    drawing.write("diagonali 141,4 mm", middle, bottom - 10, 3, align=0.5)
    drawing.save("righello_100mm.svg")


def make_color_register():
    drawing = Drawing(
        164, 114, "Registro dei colori",
        "Mirini di tre colori: le linee devono continuare da un colore all'altro. Nelle scale i due trattini che combaciano "
        "dicono di quanti decimi di millimetro è spostata la penna.")
    targets = [(10, 10), (154, 10), (82, 57), (10, 104), (154, 104)]
    width, height = drawing.width, drawing.height
    red, blue = (52, 112)  # The middles of the scales across

    def cross(x, y, inside, outside):
        return [
            (x + inside, y, x + outside, y), (x, y + inside, x, y + outside),
            (x - inside, y, x - outside, y), (x, y - inside, x, y - outside)]

    def scale_across(x, y, pitch, length):
        """The line in the middle is longer, and one in five is a little longer."""
        return [(x + i * pitch, y, x + i * pitch, y + length * (1 if i % 5 else 1.4 if i else 1.8)) for i in range(-10, 11)]

    def scale_down(x, y, pitch, length):
        return [(x, y + i * pitch, x + length * (1 if i % 5 else 1.4 if i else 1.8), y + i * pitch) for i in range(-10, 11)]

    # The black ones are 2 mm apart and the others 1.9: the pair that meets is the shift, in tenths
    drawing.group("nero", BLACK)
    for x, y in targets:
        drawing.circle(x, y, 7)
        drawing.lines(cross(x, y, 6, 10))
    for middle, name in ((red, "rosso"), (blue, "blu")):
        drawing.lines(scale_across(middle, 16, 2, -3))
        drawing.write("-1", middle - 20, 9.5, 2.5, align=0.5)
        drawing.write("0", middle, 9.5, 2.5, align=0.5)
        drawing.write("+1 mm", middle + 20, 9.5, 2.5, align=0.4)
        drawing.write(f"{name}: a destra", middle, 4, 2.5, align=0.5)
    for x, name in ((red - 12, "rosso"), (blue + 12, "blu")):
        drawing.lines(scale_down(x, 57, 2, -3))
        drawing.write("-1", x - 6, 57 - 20 + 1.2, 2.5, align=1)
        drawing.write("0", x - 6, 57 + 1.2, 2.5, align=1)
        drawing.write("+1 mm", x - 6, 57 + 20 + 1.2, 2.5, align=1)
        drawing.write(f"{name}: in basso", x, 85, 2.5, align=0.5)
    drawing.write("il trattino che combacia dice lo spostamento della penna", width / 2, height - 5, 2.5, align=0.5)

    for name, color, x, down, inside, outside in (
            ("rosso", RED, red, red - 12, 3, 6), ("blu", BLUE, blue, blue + 12, 0, 3)):
        drawing.group(name, color)
        for target_x, target_y in targets:
            drawing.circle(target_x, target_y, outside - 1.5)
            drawing.lines(cross(target_x, target_y, inside, outside))
        drawing.lines(scale_across(x, 16.4, 1.9, 3))
        drawing.lines(scale_down(down + 0.4, 57, 1.9, 3))
    drawing.save("registro_colori.svg")


def make_boat():
    drawing = Drawing(
        160, 110, "Barca a vela", "Forme colorate, con una sopra l'altra, per provare i riempimenti e i colori.")

    def paint(fill, stroke=BLACK, width=0.8):
        edge = f'stroke="{stroke}" stroke-width="{number(width)}" stroke-linejoin="round"' if stroke else 'stroke="none"'
        return f'fill="{fill}" {edge}'

    def waves(y, height, start, length, bottom):
        """The sea from the crests down to the bottom of the picture."""
        count = math.ceil((160 - start) / length)
        crest = "".join(
            f"Q{number(start + i * length + length / 2)} {number(y - height)} {number(min(160, start + (i + 1) * length))} {number(y)}"
            for i in range(count))
        return f"M{number(start)} {number(y)}{crest}V{number(bottom)}H{number(start)}Z"

    drawing.group("cielo")
    sun_x, sun_y = 126, 27
    drawing.add(f'<circle cx="{sun_x}" cy="{sun_y}" r="13" {paint(ORANGE, ORANGE)} />')
    rays = "".join(
        f"M{number(sun_x + 16.5 * math.cos(turn))} {number(sun_y + 16.5 * math.sin(turn))}"
        f"L{number(sun_x + 22 * math.cos(turn))} {number(sun_y + 22 * math.sin(turn))}"
        for turn in (2 * math.pi * i / 16 for i in range(16)))
    drawing.path(rays, f'fill="none" stroke="{ORANGE}" stroke-width="0.8" stroke-linecap="round"')
    cloud = "M{0} {1}h34a7 7 0 0 0 1 -14a9.5 9.5 0 0 0 -17 -4.5a7.5 7.5 0 0 0 -13 4a7.3 7.3 0 0 0 -5 14.5Z"
    drawing.path(cloud.format(122, 47), paint(WHITE))
    drawing.path(cloud.format(12, 30), paint(WHITE))
    drawing.path(
        "M40 45q3.5 -4 7 0q3.5 -4 7 0M24 54q3 -3.4 6 0q3 -3.4 6 0M96 14q3 -3.4 6 0q3 -3.4 6 0",
        f'fill="none" stroke="{BLACK}" stroke-width="0.8" stroke-linecap="round" stroke-linejoin="round"')

    drawing.group("mare-lontano")
    drawing.path(waves(78, 5, 0, 20, 110), paint(BLUE, BLUE))

    drawing.group("barca")
    drawing.path("M77 6V74H79.4V6Z", paint(BLACK, None))
    drawing.path("M79.4 6L95 9.5L79.4 14Z", paint(RED))
    drawing.path("M75 12C70 34 58 54 40 68H75Z", paint(WHITE))
    drawing.path("M68.9 32.2C65.8 39.4 61.6 46.2 56.4 52.5H75V32.2Z", paint(RED))
    drawing.path("M81.5 18C96 32 106 50 110 68H81.5Z", paint(ORANGE))
    drawing.path("M34 74H122L112 92H48Q38 88 34 74Z", paint(RED))
    drawing.path("M34 74H122L119.8 78H35.4Z", paint(WHITE))
    for x in (62, 78, 94):
        drawing.add(f'<circle cx="{x}" cy="83.5" r="2.6" {paint(WHITE)} />')

    drawing.group("mare-vicino")
    drawing.path(waves(92, 7, 0, 32, 110), paint(BLUE, BLUE))
    drawing.path(
        "M14 101q4 -4 8 0t8 0M66 103q4 -4 8 0t8 0M118 100q4 -4 8 0t8 0",
        f'fill="none" stroke="{WHITE}" stroke-width="1.6" stroke-linecap="round"')
    drawing.save("barca.svg")


# --- DXF ---------------------------------------------------------------------------------------------------------------

class CadDrawing:
    """A DXF of the release 12, which every CAD reads. Y goes up."""

    LINE_TYPES = {"CONTINUOUS": [], "CENTER": [12, -2, 2, -2]}
    LAYERS = {"0": (7, "CONTINUOUS"), "CONTORNO": (7, "CONTINUOUS"), "FORI": (7, "CONTINUOUS"),
              "ASSI": (1, "CENTER"), "QUOTE": (5, "CONTINUOUS")}

    def __init__(self):
        self._rows = []
        self._blocks = {}
        self._target = self._rows

    def pair(self, code, value):
        self._target += [f"{code:3}", number(value) if isinstance(value, float) else str(value)]

    def point(self, code, x, y):
        self.pair(code, float(x))
        self.pair(code + 10, float(y))

    def line(self, layer, x1, y1, x2, y2):
        self.pair(0, "LINE")
        self.pair(8, layer)
        self.point(10, x1, y1)
        self.point(11, x2, y2)

    def circle(self, layer, x, y, radius):
        self.pair(0, "CIRCLE")
        self.pair(8, layer)
        self.point(10, x, y)
        self.pair(40, float(radius))

    def outline(self, layer, corners):
        """A closed line. Each corner has the bulge of the side that follows: the tangent of a quarter of its angle."""
        self.pair(0, "POLYLINE")
        self.pair(8, layer)
        self.pair(66, 1)
        self.point(10, 0, 0)
        self.pair(70, 1)
        for x, y, bulge in corners:
            self.pair(0, "VERTEX")
            self.pair(8, layer)
            self.point(10, x, y)
            if bulge:
                self.pair(42, f"{bulge:.6f}")
        self.pair(0, "SEQEND")
        self.pair(8, layer)

    def arrow(self, x, y, angle):
        """Its tip is on the point and it looks towards the angle."""
        turn = math.radians(angle)
        back_x, back_y = x - 3 * math.cos(turn), y - 3 * math.sin(turn)
        side_x, side_y = -0.5 * math.sin(turn), 0.5 * math.cos(turn)
        self.pair(0, "SOLID")
        self.pair(8, "QUOTE")
        self.point(10, back_x + side_x, back_y + side_y)
        self.point(11, back_x - side_x, back_y - side_y)
        self.point(12, x, y)
        self.point(13, x, y)

    def write(self, row, x, y, angle=0):
        """In the middle, above the point."""
        self.pair(0, "TEXT")
        self.pair(8, "QUOTE")
        self.point(10, x, y)
        self.pair(40, 3.5)
        self.pair(1, row)
        if angle:
            self.pair(50, float(angle))
        self.pair(72, 1)
        self.point(11, x, y)

    def insert(self, name, layer, x, y):
        self.pair(0, "INSERT")
        self.pair(8, layer)
        self.pair(2, name)
        self.point(10, x, y)

    def begin_block(self, name):
        self._blocks[name] = self._target = []

    def end_block(self):
        self._target = self._rows

    def measure(self, x1, y1, x2, y2, distance, row):
        """The length between two points, written beside them: at the left of who goes from the first to the second."""
        angle = math.degrees(math.atan2(y2 - y1, x2 - x1))
        turn = math.radians(angle + 90)
        side_x, side_y = math.cos(turn), math.sin(turn)
        sign = math.copysign(1, distance)
        for x, y in ((x1, y1), (x2, y2)):
            self.line(
                "QUOTE", x + side_x * sign, y + side_y * sign,
                x + side_x * (distance + 1.5 * sign), y + side_y * (distance + 1.5 * sign))
        ax, ay = x1 + side_x * distance, y1 + side_y * distance
        bx, by = x2 + side_x * distance, y2 + side_y * distance
        self.line("QUOTE", ax, ay, bx, by)
        self.arrow(ax, ay, angle + 180)
        self.arrow(bx, by, angle)
        self.write(row, (ax + bx) / 2 + side_x * 1.2, (ay + by) / 2 + side_y * 1.2, angle)

    def point_at(self, x, y, angle, height, row, width):
        """A line that leaves an edge and ends below a text."""
        turn = math.radians(angle)
        up = (height - y) / math.sin(turn)
        corner = x + up * math.cos(turn)
        end = corner + math.copysign(width, math.cos(turn))
        self.arrow(x, y, angle + 180)
        self.line("QUOTE", x, y, corner, height)
        self.line("QUOTE", corner, height, end, height)
        self.write(row, (corner + end) / 2, height + 1.2)

    def save(self, name):
        drawn, self._rows = self._rows, []
        self._target = self._rows

        self.pair(0, "SECTION")
        self.pair(2, "HEADER")
        self.pair(9, "$ACADVER")
        self.pair(1, "AC1009")
        self.pair(9, "$LTSCALE")
        self.pair(40, 1.0)
        self.pair(0, "ENDSEC")

        self.pair(0, "SECTION")
        self.pair(2, "TABLES")
        self._table("LTYPE", len(self.LINE_TYPES))
        for line_type, lengths in self.LINE_TYPES.items():
            self.pair(0, "LTYPE")
            self.pair(2, line_type)
            self.pair(70, 0)
            self.pair(3, "" if not lengths else "Center ____ _ ____ _ ____")
            self.pair(72, 65)
            self.pair(73, len(lengths))
            self.pair(40, float(sum(map(abs, lengths))))
            for length in lengths:
                self.pair(49, float(length))
        self.pair(0, "ENDTAB")
        self._table("LAYER", len(self.LAYERS))
        for layer, (color, line_type) in self.LAYERS.items():
            self.pair(0, "LAYER")
            self.pair(2, layer)
            self.pair(70, 0)
            self.pair(62, color)
            self.pair(6, line_type)
        self.pair(0, "ENDTAB")
        self.pair(0, "ENDSEC")

        self.pair(0, "SECTION")
        self.pair(2, "BLOCKS")
        for block, rows in self._blocks.items():
            self.pair(0, "BLOCK")
            self.pair(8, "0")
            self.pair(2, block)
            self.pair(70, 0)
            self.point(10, 0, 0)
            self.pair(3, block)
            self._rows += rows
            self.pair(0, "ENDBLK")
            self.pair(8, "0")
        self.pair(0, "ENDSEC")

        self.pair(0, "SECTION")
        self.pair(2, "ENTITIES")
        self._rows += drawn
        self.pair(0, "ENDSEC")
        self.pair(0, "EOF")
        save(name, self._rows, "ascii")

    def _table(self, kind, count):
        self.pair(0, "TABLE")
        self.pair(2, kind)
        self.pair(70, count)


def make_plate():
    drawing = CadDrawing()
    width, height, corner = 120, 70, 8
    middle_x, middle_y = width / 2, height / 2
    quarter = math.tan(math.radians(90 / 4))

    # The same hole four times
    drawing.begin_block("FORO_6")
    drawing.circle("FORI", 0, 0, 3)
    drawing.line("ASSI", -5, 0, 5, 0)
    drawing.line("ASSI", 0, -5, 0, 5)
    drawing.end_block()

    drawing.outline("CONTORNO", [
        (corner, 0, 0), (width - corner, 0, quarter), (width, corner, 0), (width, height - corner, quarter),
        (width - corner, height, 0), (corner, height, quarter), (0, height - corner, 0), (0, corner, quarter)])
    for x in (10, width - 10):
        for y in (10, height - 10):
            drawing.insert("FORO_6", "FORI", x, y)
        drawing.outline("CONTORNO", [
            (x + 3, middle_y - 7, 0), (x + 3, middle_y + 7, 1), (x - 3, middle_y + 7, 0), (x - 3, middle_y - 7, 1)])

    drawing.circle("CONTORNO", middle_x, middle_y, 18)
    drawing.circle("ASSI", middle_x, middle_y, 25)
    for i in range(6):
        turn = math.radians(60 * i)
        drawing.circle("FORI", middle_x + 25 * math.cos(turn), middle_y + 25 * math.sin(turn), 2.25)
    drawing.line("ASSI", -4, middle_y, width + 4, middle_y)
    drawing.line("ASSI", middle_x, -4, middle_x, height + 4)

    drawing.measure(10, 10, width - 10, 10, -20, "100")
    drawing.measure(0, corner, width, corner, -26, "120")
    drawing.measure(10, 10, 10, height - 10, 20, "50")
    drawing.measure(corner, 0, corner, height, 26, "70")

    def on_circle(x, y, radius, angle):
        turn = math.radians(angle)
        return x + radius * math.cos(turn), y + radius * math.sin(turn)

    drawing.point_at(*on_circle(middle_x, middle_y, 18, 60), 60, 78, "%%c36", 14)
    drawing.point_at(*on_circle(*on_circle(middle_x, middle_y, 25, 120), 2.25, 120), 120, 78, "6 x %%c4.5", 24)
    drawing.point_at(*on_circle(width - 10, height - 10, 3, 60), 60, 78, "4 x %%c6", 20)
    drawing.save("piastra_forata.dxf")


if __name__ == "__main__":
    SAMPLES.mkdir(exist_ok=True)
    make_pen_test()
    make_ruler()
    make_color_register()
    make_boat()
    make_plate()
