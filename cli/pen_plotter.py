"""
Pen Plotter G-Code Generator for 3D Printers (SparkX i7 / Marlin / Klipper)
Converts SVG vector files to pure, safe Plotter G-Code.
Zero external dependencies (pure Python standard library).
"""

import argparse
import math
import os
import re
import sys
import xml.etree.ElementTree as ET
from typing import NamedTuple

# --- SVG parser ---
# src/SparkXPenPlotter/Services/Import/SvgParser.cs and SvgStyle.cs contain the same parser, with the colors and the texts
# too: keep them aligned.

NUMBER = r'[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?'
MAX_USE_DEPTH = 32  # Stops an element that uses itself
ARC_STEP = 5        # Degrees

NUMBER_REGEX = re.compile(NUMBER)
LENGTH_REGEX = re.compile(rf'\s*({NUMBER})\s*([a-zA-Z]*|%)\s*')
TRANSFORM_REGEX = re.compile(r'(\w+)\s*\(([^)]*)\)')
PATH_COMMAND_REGEX = re.compile(r'[\s,]*([MmLlHhVvCcSsQqTtAaZz])')
PATH_NUMBER_REGEX = re.compile(rf'[\s,]*({NUMBER})')
PATH_FLAG_REGEX = re.compile(r'[\s,]*([01])')

# Arguments of the path commands: n = number, f = flag (one digit, 0 or 1, even if joined to what follows)
PATH_ARGUMENTS = {
    'M': 'nn', 'L': 'nn', 'H': 'n', 'V': 'n', 'C': 'nnnnnn', 'S': 'nnnn',
    'Q': 'nnnn', 'T': 'nn', 'A': 'nnnffnn', 'Z': ''
}

# Units of length in px (em and ex with the default font size)
UNITS = {
    '': 1, 'px': 1, 'mm': 96 / 25.4, 'cm': 96 / 2.54, 'q': 96 / 101.6, 'in': 96,
    'pt': 96 / 72, 'pc': 16, 'em': 16, 'rem': 16, 'ex': 8
}

COMMENT_REGEX = re.compile(r'/\*.*?\*/|<!--|-->', re.DOTALL)
NEVER_REGEX = re.compile(r':(?:hover|active|focus|visited|:)')  # On paper there is no mouse
SELECTOR_PART_REGEX = re.compile(r'(\*|[a-zA-Z][\w-]*)?((?:[.#][\w-]+)*)')
SELECTOR_NAME_REGEX = re.compile(r'[.#][^.#]+')

# What can make something invisible
HIDING_PROPERTIES = {'display', 'visibility', 'opacity', 'fill', 'fill-opacity', 'stroke', 'stroke-opacity'}

IDENTITY = (1, 0, 0, 1, 0, 0)

class Context(NamedTuple):
    """What an element inherits from its containers. Width and height are the base of the percentages."""
    matrix: tuple
    width: float
    height: float
    has_fill: bool = True
    has_stroke: bool = False
    is_visible: bool = True
    use_depth: int = 0

class SelectorPart(NamedTuple):
    """An element in a selector. A child is directly inside the one before it, the others at any depth."""
    tag: str
    ids: list
    classes: list
    is_child: bool

class SvgStyle:
    """
    The style of the elements of an SVG: their attributes and the rules of its style sheet. The selectors known are the ones
    written by the drawing programs: names, classes and ids, also one inside the other.
    """

    def __init__(self, root):
        # False when a rule that can hide something is too complex: nothing can be left out as invisible
        self.is_understood = True
        self._rules = []  # Lists of parts, priority and properties
        self._containers = {child: element for element in root.iter() for child in element}

        for element in root.iter():
            if local_name(element.tag) == 'style':
                self._read_sheet(COMMENT_REGEX.sub(' ', ''.join(element.itertext())))
        self._rules.sort(key=lambda rule: rule[1])  # With the same priority the last one prevails

    def read(self, element):
        """The style sheet prevails over the attributes of an element, and its own style over everything."""
        # The attributes with a prefix belong to the drawing programs
        style = {name: value.strip() for name, value in element.attrib.items() if not name.startswith('{')}
        for parts, _, properties in self._rules:
            if is_match(parts[-1], element) and self._is_inside(element, parts):
                style.update(properties)
        style.update(read_properties(element.get('style', '')))
        return style

    def _read_sheet(self, sheet):
        """The blocks that begin with @ are for fonts, animations and other media: they are left out."""
        position = 0
        start = sheet.find('{')
        while start >= 0:
            depth = 1
            end = start + 1
            while end < len(sheet) and depth > 0:
                depth += {'{': 1, '}': -1}.get(sheet[end], 0)
                end += 1

            selectors = sheet[position:start].rpartition(';')[2].strip()  # After the lines without a block, like @import
            if not selectors.startswith('@'):
                self._add_rules(selectors, read_properties(sheet[start + 1:end].rstrip('}')))
            position = end
            start = sheet.find('{', position)

    def _add_rules(self, selectors, properties):
        for selector in selectors.split(','):
            if NEVER_REGEX.search(selector):
                continue

            parts = read_selector(selector)
            if parts:
                priority = sum(10000 * len(part.ids) + 100 * len(part.classes) + (part.tag != '*') for part in parts)
                self._rules.append((parts, priority, properties))
            elif HIDING_PROPERTIES & properties.keys():
                self.is_understood = False

    def _is_inside(self, element, parts):
        """Whether the containers of an element are the ones that the last part of a selector has before it."""
        if len(parts) == 1:
            return True

        container = self._containers.get(element)
        while container is not None:
            if is_match(parts[-2], container) and self._is_inside(container, parts[:-1]):
                return True
            if parts[-1].is_child:
                return False
            container = self._containers.get(container)
        return False

def read_selector(selector):
    """Returns its parts, or None when there is something not known."""
    parts = []
    is_child = False
    for word in selector.replace('>', ' > ').split():
        if word == '>':
            is_child = True
            continue

        match = SELECTOR_PART_REGEX.fullmatch(word)
        if not match:
            return None
        names = SELECTOR_NAME_REGEX.findall(match.group(2))
        parts.append(SelectorPart(
            match.group(1) or '*',
            [name[1:] for name in names if name[0] == '#'],
            [name[1:] for name in names if name[0] == '.'],
            is_child))
        is_child = False
    return None if is_child else parts

def is_match(part, element):
    return (part.tag in ('*', local_name(element.tag))
            and all(name == element.get('id') for name in part.ids)
            and set(part.classes) <= set(element.get('class', '').split()))

def read_properties(text):
    properties = {}
    for declaration in text.split(';'):
        name, separator, value = declaration.partition(':')
        if separator:
            properties[name.strip().lower()] = value.replace('!important', '').strip()
    return properties

class SvgParser:
    """Reads the visible shapes of an SVG as polylines, which are lists of (x, y) points."""

    def __init__(self, root):
        self.paths = []
        self.text_count = 0
        self.image_count = 0
        self._elements_by_id = {}
        self._style = SvgStyle(root)

        for element in root.iter():
            if 'id' in element.attrib:
                self._elements_by_id.setdefault(element.attrib['id'], element)

        view_box = read_numbers(root.get('viewBox'))
        width, height = view_box[2:] if len(view_box) == 4 else (300, 150)  # Default size of an SVG
        self._read_element(root, Context(IDENTITY, width, height))

    def _read_element(self, element, parent, use=None):
        """The use argument is the use element that shows this one, if any."""
        style = self._style.read(element)
        if self._style.is_understood and (style.get('display') == 'none' or is_zero(style, 'opacity')):
            return

        visibility = {'visible': True, 'hidden': False, 'collapse': False}
        context = parent._replace(
            matrix=apply_transform(parent.matrix, style.get('transform')),
            has_fill=read_paint(style, 'fill', parent.has_fill),
            has_stroke=read_paint(style, 'stroke', parent.has_stroke),
            is_visible=visibility.get(style.get('visibility'), parent.is_visible))

        def x(name):
            return read_length(element, name, context.width) or 0

        def y(name):
            return read_length(element, name, context.height) or 0

        def radius_x():
            radius = read_length(element, 'rx', context.width)
            return y('ry') if radius is None else radius

        def radius_y():
            radius = read_length(element, 'ry', context.height)
            return x('rx') if radius is None else radius

        name = local_name(element.tag)
        if name in ('g', 'a'):
            for child in element:
                self._read_element(child, context)

        elif name == 'switch':
            chosen = next((child for child in element if is_known(child)), None)
            if chosen is not None:
                self._read_element(chosen, context)

        elif name == 'svg' or (name == 'symbol' and use is not None):
            self._read_viewport(element, use, context, x('x'), y('y'))

        elif name == 'use':
            href = next((value for key, value in element.attrib.items() if local_name(key) == 'href'), '')
            target = self._elements_by_id.get(href.strip().lstrip('#'))
            if target is not None and context.use_depth < MAX_USE_DEPTH:
                self._read_element(target, context._replace(
                    matrix=prepend(context.matrix, 1, 0, 0, 1, x('x'), y('y')),
                    use_depth=context.use_depth + 1), use=element)

        elif name == 'path':
            for path in parse_path_data(element.get('d', '')):
                self._add_path(path, context)

        elif name == 'line':
            self._add_path([(x('x1'), y('y1')), (x('x2'), y('y2'))], context)

        elif name in ('polyline', 'polygon'):
            numbers = read_numbers(element.get('points'))
            points = list(zip(numbers[::2], numbers[1::2]))
            if name == 'polygon' and len(points) > 1 and points[0] != points[-1]:
                points.append(points[0])
            self._add_path(points, context)

        elif name == 'rect':
            self._add_rect(context, x('x'), y('y'), x('width'), y('height'), radius_x(), radius_y())

        elif name == 'circle':
            diagonal = math.sqrt((context.width * context.width + context.height * context.height) / 2)
            r = read_length(element, 'r', diagonal) or 0
            self._add_ellipse(context, x('cx'), y('cy'), r, r)

        elif name == 'ellipse':
            self._add_ellipse(context, x('cx'), y('cy'), radius_x(), radius_y())

        # Without lines: the user has to know that they are missing
        elif name == 'text':
            if self._is_seen(context) and ''.join(element.itertext()).strip():
                self.text_count += 1

        elif name == 'foreignObject':
            if context.is_visible and ''.join(element.itertext()).strip():
                self.text_count += 1

        elif name == 'image':
            if context.is_visible and any(local_name(key) == 'href' for key in element.attrib):
                self.image_count += 1

        # Everything else is not drawn by itself (defs, clipPath, mask, pattern...)

    def _read_viewport(self, element, use, context, x, y):
        """Reads an svg or symbol element, whose viewBox is fitted and centered in its own area."""
        def size(name, container_size):
            for source in (use, element):
                length = read_length(source, name, container_size)
                if length is not None:
                    return length
            return container_size

        width = size('width', context.width)
        height = size('height', context.height)
        view_box = read_numbers(element.get('viewBox'))
        if len(view_box) != 4:
            view_box = [0, 0, width, height]
        if width <= 0 or height <= 0 or view_box[2] <= 0 or view_box[3] <= 0:
            return

        scale_x = width / view_box[2]
        scale_y = height / view_box[3]
        if element.get('preserveAspectRatio', '').strip() != 'none':
            scale_x = scale_y = min(scale_x, scale_y)

        matrix = prepend(context.matrix, scale_x, 0, 0, scale_y,
                         x + (width - view_box[2] * scale_x) / 2, y + (height - view_box[3] * scale_y) / 2)
        matrix = prepend(matrix, 1, 0, 0, 1, -view_box[0], -view_box[1])

        content = context._replace(matrix=matrix, width=view_box[2], height=view_box[3])
        for child in element:
            self._read_element(child, content)

    def _add_rect(self, context, x, y, width, height, rx, ry):
        if width <= 0 or height <= 0:
            return

        # Without a stroke, a rectangle as large as the page is its background and not a frame to draw
        if (self._style.is_understood and not context.has_stroke
                and width >= context.width and height >= context.height):
            return

        rx = min(max(rx, 0), width / 2)
        ry = min(max(ry, 0), height / 2)
        right = x + width
        bottom = y + height

        path = [(x + rx, y), (right - rx, y)]
        add_arc(path, rx, ry, 0, False, True, (right, y + ry))
        path.append((right, bottom - ry))
        add_arc(path, rx, ry, 0, False, True, (right - rx, bottom))
        path.append((x + rx, bottom))
        add_arc(path, rx, ry, 0, False, True, (x, bottom - ry))
        path.append((x, y + ry))
        add_arc(path, rx, ry, 0, False, True, (x + rx, y))
        self._add_path(path, context)

    def _add_ellipse(self, context, cx, cy, rx, ry):
        if rx <= 0 or ry <= 0:
            return
        angles = [math.radians(degrees) for degrees in range(0, 361, ARC_STEP)]
        self._add_path([(cx + rx * math.cos(angle), cy + ry * math.sin(angle)) for angle in angles], context)

    def _is_seen(self, context):
        return not self._style.is_understood or (context.is_visible and (context.has_fill or context.has_stroke))

    def _add_path(self, path, context):
        """Adds a path to the drawing, unless it is invisible."""
        if len(path) < 2 or not self._is_seen(context):
            return

        a, b, c, d, e, f = context.matrix
        placed = [(a * x + c * y + e, b * x + d * y + f) for x, y in path]
        if all(math.isfinite(x) and math.isfinite(y) for x, y in placed):
            self.paths.append(placed)

def parse_path_data(data):
    """Parses the 'd' attribute of a path into polylines. At an error, what has been read so far is kept."""
    paths = []
    path = []

    current = (0.0, 0.0)
    start = (0.0, 0.0)    # Where Z goes back to
    control = (0.0, 0.0)  # Last control point, continued by S and T
    command = ''
    previous = ''
    position = 0

    while True:
        # Without a new letter, the numbers that follow belong to the same command
        letter = PATH_COMMAND_REGEX.match(data, position)
        if letter:
            command = letter.group(1)
            position = letter.end()
        elif command in ('', 'Z', 'z'):
            break

        kind = command.upper()
        args, position = read_path_arguments(data, position, PATH_ARGUMENTS[kind])
        if args is None or (previous == '' and kind != 'M'):
            break

        base_x, base_y = current if command != kind else (0.0, 0.0)
        # The arguments in pairs, which are the points of the commands made only of points
        points = [(base_x + x, base_y + y) for x, y in zip(args[::2], args[1::2])]
        reflected_control = (2 * current[0] - control[0], 2 * current[1] - control[1])

        if kind == 'M':
            if len(path) > 1:
                paths.append(path)
            current = start = points[0]
            path = [current]
            command = 'L' if command == 'M' else 'l'

        elif kind == 'L':
            current = points[0]
            path.append(current)

        elif kind == 'H':
            current = (base_x + args[0], current[1])
            path.append(current)

        elif kind == 'V':
            current = (current[0], base_y + args[0])
            path.append(current)

        elif kind == 'C':
            control = points[1]
            add_cubic_bezier(path, current, points[0], control, points[2])
            current = points[2]

        elif kind == 'S':
            first_control = reflected_control if previous in ('C', 'S') else current
            control = points[0]
            add_cubic_bezier(path, current, first_control, control, points[1])
            current = points[1]

        elif kind == 'Q':
            control = points[0]
            add_quadratic_bezier(path, current, control, points[1])
            current = points[1]

        elif kind == 'T':
            control = reflected_control if previous in ('Q', 'T') else current
            add_quadratic_bezier(path, current, control, points[0])
            current = points[0]

        elif kind == 'A':
            rx, ry, rotation, is_large, is_clockwise = args[:5]
            current = (base_x + args[5], base_y + args[6])
            add_arc(path, rx, ry, rotation, bool(is_large), bool(is_clockwise), current)

        elif kind == 'Z':
            if current != start:
                path.append(start)
            if len(path) > 1:
                paths.append(path)
            current = start
            path = [start]

        previous = kind

    if len(path) > 1:
        paths.append(path)
    return paths

def read_path_arguments(data, position, kinds):
    """Returns the arguments, or None when one is missing or not valid, and the position after them."""
    args = []
    for kind in kinds:
        match = (PATH_FLAG_REGEX if kind == 'f' else PATH_NUMBER_REGEX).match(data, position)
        if not match:
            return None, position
        args.append(float(match.group(1)))
        position = match.end()
    return args, position

def add_cubic_bezier(path, p0, p1, p2, p3, num_segments=16):
    """Adds linear segments approximating a cubic Bezier curve."""
    for i in range(1, num_segments + 1):
        t = i / num_segments
        u = 1.0 - t
        weights = (u * u * u, 3 * u * u * t, 3 * u * t * t, t * t * t)
        path.append((sum(w * p[0] for w, p in zip(weights, (p0, p1, p2, p3))),
                     sum(w * p[1] for w, p in zip(weights, (p0, p1, p2, p3)))))

def add_quadratic_bezier(path, p0, p1, p2, num_segments=12):
    """Adds linear segments approximating a quadratic Bezier curve."""
    for i in range(1, num_segments + 1):
        t = i / num_segments
        u = 1.0 - t
        weights = (u * u, 2 * u * t, t * t)
        path.append((sum(w * p[0] for w, p in zip(weights, (p0, p1, p2))),
                     sum(w * p[1] for w, p in zip(weights, (p0, p1, p2)))))

def add_arc(path, rx, ry, rotation, is_large, is_clockwise, end):
    """Adds an elliptical arc from the last point of the path to the given end."""
    start = path[-1]
    if start == end:
        return

    rx = abs(rx)
    ry = abs(ry)
    if rx == 0 or ry == 0:
        path.append(end)
        return

    # Coordinates where the ellipse is a circle with radius 1 and the middle of the chord is the origin:
    # the arc goes from (start_x, start_y) to (-start_x, -start_y)
    cos = math.cos(math.radians(rotation))
    sin = math.sin(math.radians(rotation))
    half_x = (start[0] - end[0]) / 2
    half_y = (start[1] - end[1]) / 2
    start_x = (cos * half_x + sin * half_y) / rx
    start_y = (cos * half_y - sin * half_x) / ry

    # An ellipse too small to reach both points is enlarged
    half_chord = math.sqrt(start_x * start_x + start_y * start_y)
    if half_chord > 1:
        rx *= half_chord
        ry *= half_chord
        start_x /= half_chord
        start_y /= half_chord
        half_chord = 1

    to_center = math.sqrt(1 / (half_chord * half_chord) - 1)
    if is_large == is_clockwise:
        to_center = -to_center
    center_x = to_center * start_y
    center_y = -to_center * start_x

    start_angle = math.atan2(start_y - center_y, start_x - center_x)
    sweep = math.atan2(-start_y - center_y, -start_x - center_x) - start_angle
    if is_clockwise and sweep < 0:
        sweep += 2 * math.pi
    if not is_clockwise and sweep > 0:
        sweep -= 2 * math.pi

    num_segments = math.ceil(math.degrees(abs(sweep)) / ARC_STEP)
    for i in range(1, num_segments + 1):
        angle = start_angle + sweep * i / num_segments
        x = (center_x + math.cos(angle)) * rx
        y = (center_y + math.sin(angle)) * ry
        path.append((cos * x - sin * y + (start[0] + end[0]) / 2,
                     sin * x + cos * y + (start[1] + end[1]) / 2))

def prepend(matrix, a, b, c, d, e, f):
    """Returns the matrix preceded by another transformation, which is applied to the points first."""
    a0, b0, c0, d0, e0, f0 = matrix
    return (a0 * a + c0 * b, b0 * a + d0 * b,
            a0 * c + c0 * d, b0 * c + d0 * d,
            a0 * e + c0 * f + e0, b0 * e + d0 * f + f0)

def apply_transform(matrix, transform):
    for name, arguments in TRANSFORM_REGEX.findall(transform or ''):
        args = read_numbers(arguments)

        if name == 'matrix' and len(args) == 6:
            matrix = prepend(matrix, *args)
        elif name == 'translate':
            x, y = (args + [0, 0])[:2]
            matrix = prepend(matrix, 1, 0, 0, 1, x, y)
        elif name == 'scale':
            x = args[0] if args else 1
            y = args[1] if len(args) > 1 else x
            matrix = prepend(matrix, x, 0, 0, y, 0, 0)
        elif name == 'rotate':
            degrees, x, y = (args + [0, 0, 0])[:3]
            cos = math.cos(math.radians(degrees))
            sin = math.sin(math.radians(degrees))
            matrix = prepend(matrix, cos, sin, -sin, cos, x - cos * x + sin * y, y - sin * x - cos * y)
        elif name == 'skewX':
            matrix = prepend(matrix, 1, 0, math.tan(math.radians((args + [0])[0])), 1, 0, 0)
        elif name == 'skewY':
            matrix = prepend(matrix, 1, math.tan(math.radians((args + [0])[0])), 0, 1, 0, 0)
    return matrix

def read_paint(style, name, inherited):
    """Whether the fill or the stroke of an element can be seen."""
    if is_zero(style, name + '-opacity'):
        return False
    paint = style.get(name, '').lower()
    return inherited if paint in ('', 'inherit') else not is_transparent(paint)

def is_transparent(paint):
    if paint.startswith('#'):  # With four or eight digits, the last ones are the opacity
        return (len(paint) == 5 and paint.endswith('0')) or (len(paint) == 9 and paint.endswith('00'))
    if paint.startswith(('rgb', 'hsl')):
        numbers = read_numbers(paint)
        return len(numbers) > 3 and numbers[3] <= 0
    return paint in ('none', 'transparent')

def is_zero(style, name):
    return read_numbers(style.get(name)) == [0]

def read_length(element, name, percent_base):
    """Reads a length in user units (px). Returns None when it is missing or not a length."""
    text = '' if element is None else element.get(name, '')
    match = LENGTH_REGEX.fullmatch(text)
    if not match:
        return None
    unit = match.group(2).lower()
    unit_size = percent_base / 100 if unit == '%' else UNITS.get(unit)
    return None if unit_size is None else float(match.group(1)) * unit_size

def read_numbers(text):
    return [float(number) for number in NUMBER_REGEX.findall(text or '')]

def local_name(name):
    """Name of an element or attribute without its namespace."""
    return name.rpartition('}')[2]

def is_known(element):
    """
    Whether a child of a switch can be shown: the first one is the good one. The languages only matter for the texts, which
    are not drawn here.
    """
    return (local_name(element.tag) != 'foreignObject'
            and 'requiredExtensions' not in element.attrib and 'systemLanguage' not in element.attrib)

def read_svg(svg_file):
    """Reads the paths of an SVG file, and how many visible things have none."""
    return SvgParser(ET.parse(svg_file).getroot())

# --- G-code ---

def get_bounds(paths):
    xs = [x for path in paths for x, y in path]
    ys = [y for path in paths for x, y in path]
    return min(xs), max(xs), min(ys), max(ys)

def transform_and_center_paths(paths, bed_w=260, bed_h=260, paper_w=200, paper_h=150, margin=15, max_size=None):
    """
    Scales the paths to the safe area of the paper, which is at the center of the printer bed.
    Flips Y-axis (SVG top-left origin -> 3D printer bottom-left origin).
    """
    min_x, max_x, min_y, max_y = get_bounds(paths)

    avail_w = paper_w - 2 * margin
    avail_h = paper_h - 2 * margin
    if max_size:
        avail_w = min(avail_w, max_size)
        avail_h = min(avail_h, max_size)

    # Only horizontal or only vertical lines: the size that is zero sets no limit
    sizes = [(avail_w, max_x - min_x), (avail_h, max_y - min_y)]
    scale = min((available / size for available, size in sizes if size > 0), default=1)

    # SVG y is 0 at top; 3D printer y is 0 at bottom front.
    # We flip Y so the drawing is right side up.
    orig_cx = (min_x + max_x) / 2.0
    orig_cy = (min_y + max_y) / 2.0
    return [[(round(bed_w / 2.0 + (x - orig_cx) * scale, 2), round(bed_h / 2.0 - (y - orig_cy) * scale, 2))
             for x, y in path] for path in paths]

def generate_gcode(paths, filename, z_draw=5.0, z_travel=8.0,
                   draw_speed=1500, travel_speed=3000,
                   bed_w=260, bed_h=260, dry_run=False,
                   pen_offset_x=0.0, pen_offset_y=0.0):
    """
    Generates clean, safe G-Code for the pen plotter.
    The paths are where the pen tip has to go: the printer moves the nozzle, which is beside it.
    """

    def move_to(point, speed):
        return f"G1 X{point[0] - pen_offset_x:.2f} Y{point[1] - pen_offset_y:.2f} F{speed}"

    if dry_run:
        # In dry run, we raise both drawing and travel heights by 5mm (air drawing)
        actual_z_draw = z_draw + 5.0
        actual_z_travel = z_travel + 5.0
        mode_comment = f"; *** DRY RUN MODE ACTIVATED (AIR DRAWING) ***\n; Drawing at Z={actual_z_draw}mm (safe 5mm above sheet)"
    else:
        actual_z_draw = z_draw
        actual_z_travel = z_travel
        mode_comment = f"; *** REAL PLOTTING MODE ***\n; Drawing at Z={actual_z_draw}mm, Travel at Z={actual_z_travel}mm"

    lines = []
    lines.append("; ======================================================")
    lines.append("; SparkX i7 Pen Plotter G-Code")
    lines.append("; Generated by PenPlotter Safe Generator")
    lines.append(mode_comment)
    lines.append(f"; Bed Size: {bed_w}x{bed_h} mm")
    lines.append(f"; Pen tip offset from nozzle: X={pen_offset_x:.2f} Y={pen_offset_y:.2f} mm")
    lines.append("; !!! EVERY TIME YOU START THIS FILE THE PEN TIP MUST BE TOUCHING THE PAPER !!!")
    lines.append("; Home the axes with the application (or G28 PEN1 in the console), and lower the pen to the paper.")
    lines.append("; Then start it from Fluidd (port 4408 of the printer).")
    lines.append("; NOT from the screen of the printer: it prepares a 3D print first, touching the bed and heating the nozzle.")
    lines.append("; ======================================================\n")

    # Safety Header
    lines.append("; --- SAFETY INITIALIZATION ---")
    lines.append("SET_FILAMENT_SENSOR SENSOR=filament_sensor ENABLE=0 ; Disable filament sensor dynamically")
    lines.append("M104 S0 ; Ensure Hotend heater is OFF")
    lines.append("M140 S0 ; Ensure Bed heater is OFF")
    lines.append("M106 S0 ; Ensure Fan is OFF")
    lines.append("BED_MESH_CLEAR ; The pen does not follow the bed as the nozzle has measured it")
    lines.append("G90     ; Absolute Positioning")
    lines.append("G21     ; Millimeter units")
    lines.append("M220 S100 ; Speeds as written here, whatever the last print has left\n")

    # Establish coordinate system:
    # the user has placed the pen on the paper, so the current height is the contact height.
    # We tell it to the machine without physical Z homing!
    lines.append("; --- COORDINATE LOCK & HOMING ---")
    lines.append(f"G92 Z{z_draw:.2f} ; Lock current Z to {z_draw:.2f}mm (Pen touch-off)")
    lines.append(f"G1 Z{actual_z_travel:.2f} F1000 ; LIFT PEN TO TRAVEL HEIGHT IMMEDIATELY")
    lines.append("G28 X Y ; Home X and Y ONLY (Z remains locked and safe!)")
    lines.append("BED_MESH_CLEAR ; Some macros load the shape of the bed after homing\n")

    lines.append("; --- BEGIN DRAWING ---")
    total_strokes = len(paths)

    for i, path in enumerate(paths):
        # Move above start point with pen UP
        lines.append(f"; Stroke {i+1}/{total_strokes}")
        lines.append(move_to(path[0], travel_speed))

        # Pen DOWN
        lines.append(f"G1 Z{actual_z_draw:.2f} F600 ; Pen Down")

        # Draw path
        for point in path[1:]:
            lines.append(move_to(point, draw_speed))

        # Pen UP
        lines.append(f"G1 Z{actual_z_travel:.2f} F800 ; Pen Up\n")

    # End G-Code
    lines.append("; --- FINISH & PRESENT DRAWING ---")
    lines.append(f"G1 Z{actual_z_travel + 10.0:.2f} F1000 ; Lift pen high away from paper")
    lines.append(f"G1 X10 Y{bed_h - 20:.2f} F{travel_speed} ; Present bed forward")
    lines.append("SET_FILAMENT_SENSOR SENSOR=filament_sensor ENABLE=1 ; Re-enable filament sensor for 3D printing")
    lines.append("; KEEP STEPPERS POWERED: Preserve coordinate references")
    lines.append("; === END OF G-CODE ===")

    with open(filename, 'w', encoding='utf-8') as f:
        f.write('\n'.join(lines))

    print(f"Generated G-Code: {filename} ({len(lines)} lines, {total_strokes} strokes)")

def generate_html_preview(paths, filename, bed_w=260, bed_h=260, paper_w=200, paper_h=150, margin=15):
    """Generates a standalone HTML visualizer to preview toolpaths."""
    # Build JS path data
    paths_js = [[list(point) for point in path] for path in paths]

    # The longest side of the bed always takes 550 px
    canvas_scale = 550 / max(bed_w, bed_h)

    html = f"""<!DOCTYPE html>
<html lang="it">
<head>
<meta charset="UTF-8">
<title>Pen Plotter Toolpath Preview</title>
<style>
  body {{ font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; background: #1e1e2e; color: #cdd6f4; display: flex; flex-direction: column; align-items: center; padding: 20px; }}
  h2 {{ margin-bottom: 10px; color: #89b4fa; }}
  .card {{ background: #181825; padding: 20px; border-radius: 12px; box-shadow: 0 4px 20px rgba(0,0,0,0.5); }}
  canvas {{ border-radius: 8px; border: 3px solid #313244; box-shadow: 0 2px 10px rgba(0,0,0,0.3); }}
  .legend {{ margin-top: 15px; display: flex; flex-wrap: wrap; gap: 8px 20px; max-width: 550px; font-size: 14px; }}
  .legend span {{ display: flex; align-items: center; gap: 8px; }}
  .dot {{ width: 14px; height: 14px; border-radius: 50%; display: inline-block; }}
</style>
</head>
<body>
  <h2>Pen Plotter Toolpath Visualizer (SparkX i7)</h2>
  <div class="card">
    <canvas id="preview" width="{bed_w * canvas_scale:.0f}" height="{bed_h * canvas_scale:.0f}"></canvas>
    <div class="legend">
      <span><span class="dot" style="background: #ffffff; border-radius: 3px;"></span> Foglio {paper_w:g} x {paper_h:g} mm, margine {margin:g} mm</span>
      <span><span class="dot" style="background: #2563eb;"></span> Tratto Penna (Drawing)</span>
      <span><span class="dot" style="background: #ef4444; border: 1px dashed red;"></span> Movimento a vuoto (Travel)</span>
      <span><span class="dot" style="background: #10b981;"></span> Origine (0, 0)</span>
    </div>
  </div>
  <script>
    const paths = {paths_js};
    const canvas = document.getElementById('preview');
    const ctx = canvas.getContext('2d');
    const bedW = {bed_w};
    const bedH = {bed_h};
    const paperW = {paper_w};
    const paperH = {paper_h};
    const margin = {margin};
    const scale = {canvas_scale};

    function toCanvas(x, y) {{
      return [x * scale, canvas.height - y * scale];
    }}

    // Rectangle at the center of the bed
    function centeredRect(width, height) {{
      let [left, top] = toCanvas((bedW - width) / 2, (bedH + height) / 2);
      return [left, top, width * scale, height * scale];
    }}

    // Bed
    ctx.fillStyle = "#d1d5db";
    ctx.fillRect(0, 0, canvas.width, canvas.height);

    // Bed Grid
    ctx.strokeStyle = "#c0c5cd";
    ctx.lineWidth = 1;
    for(let x = 0; x <= bedW; x += 20) {{
      ctx.beginPath();
      ctx.moveTo(...toCanvas(x, 0));
      ctx.lineTo(...toCanvas(x, bedH));
      ctx.stroke();
    }}
    for(let y = 0; y <= bedH; y += 20) {{
      ctx.beginPath();
      ctx.moveTo(...toCanvas(0, y));
      ctx.lineTo(...toCanvas(bedW, y));
      ctx.stroke();
    }}

    // Paper and its safe area
    ctx.fillStyle = "#ffffff";
    ctx.fillRect(...centeredRect(paperW, paperH));
    ctx.strokeStyle = "#86efac";
    ctx.setLineDash([4, 4]);
    ctx.strokeRect(...centeredRect(paperW - 2 * margin, paperH - 2 * margin));

    // Draw Travel moves (Red dashed)
    ctx.strokeStyle = "#ef4444";
    ctx.lineWidth = 1.2;
    let lastPt = [0, 0];
    for(let path of paths) {{
      ctx.beginPath();
      ctx.moveTo(...toCanvas(...lastPt));
      ctx.lineTo(...toCanvas(...path[0]));
      ctx.stroke();
      lastPt = path[path.length - 1];
    }}

    // Draw Drawing moves (Blue solid)
    ctx.setLineDash([]);
    ctx.strokeStyle = "#2563eb";
    ctx.lineWidth = 2.5;
    ctx.lineCap = "round";
    ctx.lineJoin = "round";
    for(let path of paths) {{
      ctx.beginPath();
      for(let point of path) {{
        ctx.lineTo(...toCanvas(...point));
      }}
      ctx.stroke();
    }}

    // Mark Origin
    let [ox, oy] = toCanvas(0, 0);
    ctx.fillStyle = "#10b981";
    ctx.beginPath();
    ctx.arc(ox + 10, oy - 10, 6, 0, 2*Math.PI);
    ctx.fill();
  </script>
</body>
</html>
"""
    with open(filename, 'w', encoding='utf-8') as f:
        f.write(html)
    print(f"Generated Interactive Preview: {filename}")

SAMPLE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "samples", "calibrazione.svg")

def find_sample_svg():
    """The test pattern of the repository, or the same one written here when this script is used on its own."""
    if os.path.exists(SAMPLE):
        return os.path.normpath(SAMPLE)
    create_sample_svg("calibrazione.svg")
    return "calibrazione.svg"

def create_sample_svg(filename):
    """Creates a sample SVG test pattern for the first test run."""
    svg_content = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100" width="100mm" height="100mm">
  <!-- Outer calibration square -->
  <rect x="5" y="5" width="90" height="90" fill="none" stroke="black" stroke-width="2" />
  <!-- Inner precision circle -->
  <circle cx="50" cy="50" r="35" fill="none" stroke="black" stroke-width="2" />
  <!-- Center Star -->
  <polygon points="50,22 58,38 76,38 62,50 67,68 50,56 33,68 38,50 24,38 42,38" fill="none" stroke="black" stroke-width="2" />
</svg>"""
    with open(filename, 'w', encoding='utf-8') as f:
        f.write(svg_content)
    print(f"Created sample SVG test file: {filename}")

def check_settings(parser, args):
    """Stops with an error message when a value is outside the limits, which are the same as in the app."""
    def check(option, value, low, high):
        if not low <= value <= high:
            parser.error(f"{option} must be between {low:g} and {high:g} (got {value:g})")

    check("--bed-w", args.bed_w, 50, 1000)
    check("--bed-h", args.bed_h, 50, 1000)
    check("--paper-w", args.paper_w, 30, args.bed_w)
    check("--paper-h", args.paper_h, 30, args.bed_h)
    check("--margin", args.margin, 10, (min(args.paper_w, args.paper_h) - 10) / 2)
    if args.max_size is not None:
        check("--max-size", args.max_size, 1, 1000)
    check("--z-draw", args.z_draw, 0, 50)
    check("--z-travel", args.z_travel, args.z_draw + 0.5, 100)
    check("--draw-speed", args.draw_speed, 60, 30000)
    check("--travel-speed", args.travel_speed, 60, 30000)
    check("--pen-offset-x", args.pen_offset_x, -200, 200)
    check("--pen-offset-y", args.pen_offset_y, -200, 200)

def check_reach(paths, args):
    """Stops with an error message when the pen offset would take the nozzle out of the bed."""
    min_x, max_x, min_y, max_y = get_bounds(paths)
    min_x -= args.pen_offset_x
    max_x -= args.pen_offset_x
    min_y -= args.pen_offset_y
    max_y -= args.pen_offset_y
    if min_x < 0 or max_x > args.bed_w or min_y < 0 or max_y > args.bed_h:
        sys.exit("Error: with this pen offset the nozzle would have to leave the bed "
                 f"(X from {min_x:.1f} to {max_x:.1f} mm, Y from {min_y:.1f} to {max_y:.1f} mm).")

def main():
    parser = argparse.ArgumentParser(description="Pen Plotter G-Code Generator for 3D Printers")
    parser.add_argument("svg_file", nargs="?", help="Path to input SVG file")
    parser.add_argument("--dry-run", action="store_true", help="Air-drawing mode (5mm above paper) for safety test")
    parser.add_argument("--z-draw", type=float, default=5.0, help="Z height when pen touches paper (default: 5.0 mm)")
    parser.add_argument("--z-travel", type=float, default=8.0, help="Z height for travel pen-up (default: 8.0 mm)")
    parser.add_argument("--bed-w", type=float, default=260.0, help="Bed Width in mm (default: 260 mm for SparkX i7)")
    parser.add_argument("--bed-h", type=float, default=260.0, help="Bed Height in mm (default: 260 mm for SparkX i7)")
    parser.add_argument("--paper-w", type=float, default=200.0, help="Width in mm of the paper, centered on the bed (default: 200 mm)")
    parser.add_argument("--paper-h", type=float, default=150.0, help="Height in mm of the paper, centered on the bed (default: 150 mm)")
    parser.add_argument("--margin", type=float, default=15.0, help="Margin from paper edges in mm (default: 15 mm)")
    parser.add_argument("--max-size", type=float, help="Max width/height of drawing in mm (default: as large as the paper allows)")
    parser.add_argument("--pen-offset-x", type=float, default=0.0, help="X position of the pen tip relative to the nozzle in mm, positive to the right (default: 0)")
    parser.add_argument("--pen-offset-y", type=float, default=0.0, help="Y position of the pen tip relative to the nozzle in mm, positive to the back (default: 0)")
    parser.add_argument("--draw-speed", type=int, default=1500, help="Drawing feedrate in mm/min (default: 1500)")
    parser.add_argument("--travel-speed", type=int, default=3000, help="Travel feedrate in mm/min (default: 3000)")
    parser.add_argument("-o", "--output", help="Output .gcode file name")
    parser.add_argument("-d", "--output-folder", default="", help="Folder of the files created (default: the current one)")

    args = parser.parse_args()
    check_settings(parser, args)

    if not args.svg_file:
        print("No SVG file provided: using the calibration pattern.")
        args.svg_file = find_sample_svg()

    print(f"Reading SVG: {args.svg_file}...")
    try:
        svg = read_svg(args.svg_file)
    except (ET.ParseError, ValueError, LookupError, ArithmeticError) as error:
        sys.exit(f"Error: '{args.svg_file}' is not a valid SVG file: {error}")
    raw_paths = svg.paths
    print(f"Extracted {len(raw_paths)} vector paths.")
    if svg.text_count or svg.image_count:
        print(f"Warning: {svg.text_count} texts and {svg.image_count} images are not drawn. "
              "To have them on paper, convert them to paths in the graphics program.")

    if not raw_paths:
        sys.exit("Error: No drawable paths found in SVG file.")

    fitted_paths = transform_and_center_paths(
        raw_paths,
        bed_w=args.bed_w,
        bed_h=args.bed_h,
        paper_w=args.paper_w,
        paper_h=args.paper_h,
        margin=args.margin,
        max_size=args.max_size
    )
    check_reach(fitted_paths, args)

    base_name = os.path.splitext(os.path.basename(args.svg_file))[0]
    if args.output_folder:
        os.makedirs(args.output_folder, exist_ok=True)
    out_gcode = os.path.join(args.output_folder, args.output or f"{base_name}_{'dryrun' if args.dry_run else 'draw'}.gcode")
    out_html = os.path.join(args.output_folder, f"{base_name}_preview.html")

    generate_gcode(
        fitted_paths,
        out_gcode,
        z_draw=args.z_draw,
        z_travel=args.z_travel,
        draw_speed=args.draw_speed,
        travel_speed=args.travel_speed,
        bed_w=args.bed_w,
        bed_h=args.bed_h,
        dry_run=args.dry_run,
        pen_offset_x=args.pen_offset_x,
        pen_offset_y=args.pen_offset_y
    )

    generate_html_preview(
        fitted_paths,
        out_html,
        bed_w=args.bed_w,
        bed_h=args.bed_h,
        paper_w=args.paper_w,
        paper_h=args.paper_h,
        margin=args.margin
    )
    print("\nDone! Safe G-Code and Preview ready.")
    print("IMPORTANT: every time you start this file, lower the pen until the tip touches the paper first.")
    print("The file takes that position as contact height, and every job (dry-run included) leaves the pen high.")

if __name__ == "__main__":
    try:
        main()
    except OSError as error:
        sys.exit(f"Error: {error}")
