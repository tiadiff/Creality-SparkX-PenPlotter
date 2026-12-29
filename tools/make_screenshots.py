"""Takes the pictures of the window that are in the documentation, with a printer that does not exist.

    python tools/make_screenshots.py               builds the laboratory first
    python tools/make_screenshots.py --no-build    with the laboratory already built

Writes them in docs/images. It uses the laboratory of the tests (tests/window): no real printer can be reached.
"""

import argparse
import math
import shutil
import struct
import sys
import time
import zlib
from pathlib import Path

REPOSITORY = Path(__file__).resolve().parents[1]
IMAGES = REPOSITORY / "docs" / "images"
SAMPLES = REPOSITORY / "samples"
CARDS = ("CardDrawing", "CardPrinter", "CardPen", "CardDraw", "CardAdvanced")
ZOOM = 1.5

sys.path.insert(0, str(REPOSITORY / "tests" / "window"))
import laboratory  # noqa: E402
from laboratory import get_ready, is_quiet, lab_window, lower_to_paper, prepare_plotter, start_drawing  # noqa: E402
from scenarios_basic import number_of, wait_drawn, wait_question, wait_ready_bar  # noqa: E402
from scenarios_wizard import Guided  # noqa: E402


def show_only(window, *cards, scroll=0):
    """Leaves open only some cards, so that a picture shows one thing at a time."""
    for card in CARDS:
        window.do("open", card, "yes" if card in cards else "no")
    time.sleep(0.5)
    window.do("scroll", scroll)
    time.sleep(0.2)


def take(window, name):
    IMAGES.mkdir(parents=True, exist_ok=True)
    picture = window.render("documentazione_" + name, ZOOM)
    shutil.copy2(picture, IMAGES / f"{name}.png")
    print(IMAGES / f"{name}.png")


def close_message(window):
    if window.state()["message"]:
        window.press("BtnCloseMessage")
        time.sleep(0.2)


def make_landscape(path, width=720, height=480):
    """A gray picture with mountains, their reflection in a lake and the sun: something to be drawn with shades."""
    def ridge(x, level, roughness, seed):
        waves = ((1.7, 0.50), (3.9, 0.27), (9.3, 0.13), (21.0, 0.07))
        return level - roughness * sum(size * math.sin(count * x + seed * count) for count, size in waves)

    shore = 0.66
    layers = ((0.44, 0.15, 1.1, 175), (0.52, 0.12, 2.6, 125), (0.61, 0.08, 4.4, 70))
    pixels = bytearray()
    for row in range(height):
        pixels.append(0)
        down = row / height
        is_water = down > shore
        y = 2 * shore - down * 1.0 if is_water else down
        for column in range(width):
            x = column / width * 1.5
            shade = 255 - 60 * max(0.0, 0.42 - y) / 0.42
            distance = math.hypot(x - 1.05, y - 0.21)
            shade = 255 if distance < 0.075 else shade - 45 * math.exp(-((distance - 0.09) / 0.05) ** 2)
            for level, roughness, seed, tone in layers:
                if y > ridge(x, level, roughness, seed):
                    shade = tone + 40 * (y - level)
            if is_water:
                shade = shade * 0.75 + 45 + 22 * math.sin(down * 260 + 2 * math.sin(x * 9))
            pixels.append(max(0, min(255, round(shade))))

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))

    header = struct.pack(">IIBBBBB", width, height, 8, 0, 0, 0, 0)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(
        b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(bytes(pixels), 9)) + chunk(b"IEND", b""))
    return path


def take_first_drawing():
    """From the file to the paper, one step after the other."""
    options = {"is_creality": True}  # Like the real one
    with lab_window({"LastFile": str(SAMPLES / "barca.svg")}, speedup=200, printer_options=options) as (window, printer, server):
        wait_drawn(window)
        window.press("RdoFillHatching")
        wait_drawn(window)
        show_only(window, "CardPrinter")
        take(window, "printer")
        window.press("BtnCheckPrinter")
        wait_question(window)
        take(window, "check")
        window.press("BtnDecline")

        prepare_plotter(window)
        close_message(window)
        window.do("open", "CardPen", "yes")
        window.press("BtnHome")
        window.wait_until(lambda s: is_quiet(s) and s["main"] == "Registra contatto", 40, "assi azzerati")
        lower_to_paper(window, printer, 0.4)
        window.press("RdoTouchCenter")
        close_message(window)
        show_only(window, "CardPen")
        take(window, "pen")

        get_ready(window, printer)
        close_message(window)
        show_only(window, "CardDrawing")
        window.do("slider", "SliderSimulation", number_of(window, "_plan.Seconds") * 0.62)
        take(window, "window")
        window.do("key", "", "Escape")

        window.press("BtnMain")
        wait_question(window)
        take(window, "question")
        printer.speedup = 6
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Running" and (s["progress"] or 0) > 42, 90, "disegno in corso")
        show_only(window, "CardDraw")
        close_message(window)
        take(window, "drawing")
        printer.speedup = 400
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 120, "disegno finito")
        printer.by_hand("M84")
        window.wait_until(lambda s: "spento i motori" in s["details"], 20, "motori spenti")
        close_message(window)
        show_only(window, "CardPen")
        take(window, "motors-off")


def take_colors():
    with lab_window({"LastFile": str(SAMPLES / "registro_colori.svg")}, speedup=200) as (window, printer, server):
        wait_drawn(window)
        window.do("open", "CardDrawing", "yes")
        window.do("combo", "CmbColor", 1)
        wait_drawn(window)
        get_ready(window, printer)
        printer.speedup = 400
        start_drawing(window)
        wait_ready_bar(window, "Cambia penna", 120)
        close_message(window)
        show_only(window, "CardDrawing")
        take(window, "colors")


def save_sheet(window, name):
    """The sheet as the program saves it, instead of the window."""
    path = IMAGES / f"{name}.png"
    path.unlink(missing_ok=True)
    window.do("open", "CardDraw", "yes")
    window.do("nextpath", path, 3)
    window.press("BtnSave")
    window.wait_until(lambda s: s["message"] != "", 30, path.name)
    close_message(window)
    print(path)


def take_covered_lines():
    """The same drawing with what is behind the shapes, and without it."""
    with lab_window({"LastFile": str(SAMPLES / "barca.svg")}) as (window, printer, server):
        wait_drawn(window)
        window.do("open", "CardDrawing", "yes")
        window.press("RdoFine")
        wait_drawn(window)
        save_sheet(window, "covered-hidden")
        window.press("ChkHideCovered")
        wait_drawn(window)
        save_sheet(window, "covered-shown")


def take_series():
    """Eight place cards on two sheets, with the first one done."""
    guests = "Anna\nBruno\nCarla\nDario\nElena\nFabio\nGiulia\nMarco"
    with lab_window({"Theme": "Light"}, speedup=400) as (window, printer, server):
        window.press("BtnWriteText")
        window.set("TxtText", guests)
        window.press("ChkSeries")
        window.set("TxtColumns", "2")
        window.set("TxtRows", "2")
        window.set("TxtCopyGap", "20")
        wait_drawn(window)
        get_ready(window, printer)
        start_drawing(window)
        wait_ready_bar(window, "Foglio successivo", 120)
        close_message(window)
        show_only(window, "CardDrawing")
        take(window, "series")


def take_parts():
    """Place cards to be cut from the same sheet."""
    with lab_window({"Theme": "Light"}) as (window, printer, server):
        window.press("BtnWriteText")
        window.set("TxtText", "Anna\nBruno\nCarla\nDario")
        window.press("ChkSeries")
        window.set("TxtColumns", "2")
        window.set("TxtRows", "2")
        wait_drawn(window)
        window.press("ChkParts")
        wait_drawn(window)
        close_message(window)
        show_only(window, "CardDrawing")
        take(window, "parts")


def take_sources():
    """A photo, a text and the two looks of the window."""
    picture = make_landscape(laboratory.lab / "data" / "documentazione" / "lago.png")
    with lab_window({"LastFile": str(picture), "Theme": "Light"}, speedup=200) as (window, printer, server):
        wait_drawn(window, 60)
        window.press("RdoFine")
        window.press("RdoHatching")
        wait_drawn(window, 60)
        show_only(window, "CardDrawing")
        take(window, "photo")

        window.press("BtnWriteText")
        window.set("TxtText", "Buon viaggio!\nCi vediamo in porto")
        window.press("RdoAlignCenter")
        wait_drawn(window)
        show_only(window, "CardDrawing")
        take(window, "text")
        window.do("key", "", "F1")
        time.sleep(0.3)
        take(window, "help")


def take_guided():
    """Some pages of the guided procedure, on the first day of someone who does what they say."""
    preferences = {"LastFile": str(SAMPLES / "barca.svg"), "Theme": "Dark"}
    with Guided(preferences, is_creality=True, pen_mounted=False, height=40.0) as bench:
        window, printer, walker = bench.window, bench.printer, bench.walker
        take(window, "guided-start")
        walker.walk("LowerTouch")
        walker.lower(0.2, 0.1)
        take(window, "guided-lower")
        walker.walk("LastLook")
        printer.speedup = 6
        walker.turn()
        walker.arrive("WatchFirstLines")
        walker.wait_until(lambda page: int(page["job"].rpartition("|")[2].strip(" %") or 0) > 35, 120, "prime linee")
        take(window, "guided-lines")
        printer.speedup = 400
        walker.walk("Goodbye")


def main():
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--no-build", action="store_true", help="uses the laboratory already built")
    options = parser.parse_args()
    if not options.no_build:
        problems = laboratory.build()
        if problems:
            print("\n".join(problems))
            return 1
    try:
        take_guided()
        take_first_drawing()
        take_colors()
        take_covered_lines()
        take_series()
        take_parts()
        take_sources()
    finally:
        laboratory.kill_windows()
    return 0


if __name__ == "__main__":
    sys.exit(main())
