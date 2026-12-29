"""Scenarios of the theme, of the guide, of the examples, of the copies, of the DXF files and of the files saved."""

import collections
import json
import math
import re
import struct
import time
import uuid

import simulator
from laboratory import (
    bad_events, get_ready, home, is_quiet, lab, lab_window, prepare_plotter, program, start_drawing, touch, WindowDriver,
)
from scenarios_basic import (
    COLORS_SVG, distance_to_ink, ink_after, ink_of_job, number_of, open_and_wait, points_of, STAR_SVG, wait_drawn,
    wait_question, wait_ready_bar, write_drawing,
)
from scenarios_functions import choose_recent, menu_of, SMALL_SVG
from scenarios_resume import Bench, CENTER, check_health, wait_completed

LONG_SVG = (
    '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 30">'
    '<path fill="none" stroke="#000" d="M5 5 H95 V25 H5 Z"/></svg>')
SHEET = (30, 55, 230, 205)  # Left, front, right and back of the usual sheet, on the bed (mm)
MARGIN = 15


def make_dxf(*entities, units=4):
    """A drawing with the least a DXF file can have. An entity is written as «LINE 8 0 10 0 20 0 11 100 21 0»."""
    rows = "0 SECTION 2 HEADER 9 $INSUNITS 70".split() + [str(units)] + "0 ENDSEC 0 SECTION 2 ENTITIES".split()
    for entity in entities:
        rows += ["0"] + entity.split()
    return "\n".join(rows + "0 ENDSEC 0 EOF".split()) + "\n"


def make_dxf_box(width, height, **options):
    return make_dxf(f"LWPOLYLINE 8 0 90 4 70 1 10 0 20 0 10 {width} 20 0 10 {width} 20 {height} 10 0 20 {height}", **options)


def summary_of(window):
    return window.state()["cards"]["CardDrawing"]["summary"]


def open_file(window, path):
    """As when it is dropped on the window. Also for a file that ends up the same as the one before."""
    window.do("drop", path)
    window.wait_until(lambda s: s["cards"]["CardDrawing"]["summary"] == path.name, 20, path.name)
    return wait_drawn(window)


def commands_of(window):
    """The rows of the menu with the three dots."""
    window.press("BtnMenu")
    time.sleep(0.2)
    return [line.split("|") for line in window.do("menu").split("\n")]


def choose_command(window, name):
    commands_of(window)
    window.expect_ok("choose", name)
    window.do("closemenu")
    time.sleep(0.2)


def color_of(theme, name):
    """As it is written in the file of the theme."""
    content = (program / "Themes" / f"Colors.{theme}.xaml").read_text(encoding="utf-8-sig")
    return re.search(rf'x:Key="{name}"\s+Color="(#\w+)"', content).group(1).upper().replace("#", "#FF")[-9:]


def ink_box(printer):
    points = ink_of_job(printer)
    return (
        min(point[0] for point in points), min(point[1] for point in points),
        max(point[0] for point in points), max(point[1] for point in points))


def is_in_margins(box):
    return (
        box[0] >= SHEET[0] + MARGIN - 0.1 and box[1] >= SHEET[1] + MARGIN - 0.1
        and box[2] <= SHEET[2] - MARGIN + 0.1 and box[3] <= SHEET[3] - MARGIN + 0.1)


def ui_theme(check):
    """The colors change at once, and the choice is found again the next time."""
    star = write_drawing("tema.svg", STAR_SVG)
    folder = lab / "data" / uuid.uuid4().hex[:10]
    window = WindowDriver(data_folder=folder, preferences={"Theme": "Dark", "LastFile": str(star)})
    try:
        window.wait_until(lambda s: s["info"] != "" and is_quiet(s), 30, "disegno")
        check.equal(window.eval("Background.Color"), color_of("Dark", "WindowBrush"), "si apre con il tema scelto")
        commands = commands_of(window)
        window.do("rendermenu", str(lab / "render" / "menu_dei_comandi.png"))
        window.do("closemenu")
        check.equal(
            [line[0] for line in commands if line[0] != "Guida completa (PDF)"],
            ["Guida rapida", "Apri Fluidd nel browser", "-", "Tema scuro", "Tema chiaro", "Come Windows"], "le voci del menu")
        check.equal(commands[0][1], "F1", "con il suo tasto")

        before = window.state()
        for name, theme in (("Tema chiaro", "Light"), ("Tema scuro", "Dark"), ("Tema chiaro", "Light")):
            choose_command(window, name)
            check.equal(window.eval("Background.Color"), color_of(theme, "WindowBrush"), name)
            check.equal(window.eval("TxtTitle.Foreground.Color"), color_of(theme, "TextBrush"), f"{name}: i testi")
            saved = json.loads(window.settings_file.read_text(encoding="utf-8"))
            check.equal(saved.get("Theme"), theme, f"{name}: ricordato subito")
        state = window.state()
        check.equal(state["info"], before["info"], "il disegno resta quello")
        check.equal(state["message"], "", "nessun messaggio: si vede da sé")
        check.equal(window.do("texts"), "", "nessun testo tagliato")
        choose_command(window, "Come Windows")
        check(window.eval("Background.Color") in (color_of("Light", "WindowBrush"), color_of("Dark", "WindowBrush")), "come Windows")
        choose_command(window, "Tema chiaro")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")
        window.do("close")
        time.sleep(1)
        window.close()

        window = WindowDriver(data_folder=folder)
        window.wait_until(lambda s: s["info"] != "" and is_quiet(s), 30, "riaperto")
        check.equal(window.eval("Background.Color"), color_of("Light", "WindowBrush"), "ritrovato la volta dopo")
        window.do("size", 1000, 640)
        check.equal(window.do("texts"), "", "nessun testo tagliato nella finestra piccola")
    finally:
        window.close()


def ui_help(check):
    """The guide covers the window and takes the keyboard until it is closed."""
    star = write_drawing("guida.svg", STAR_SVG)
    with lab_window({"LastFile": str(star)}) as (window, printer, server):
        window.wait_until(lambda s: s["info"] != "" and is_quiet(s), 30, "disegno")
        before = window.state()
        check.equal(window.do("visible", "Help"), "False", "all'inizio non si vede")
        check.equal(window.do("key", "", "F1"), "handled", "F1")
        check.equal(window.do("visible", "Help"), "True", "si apre con F1")
        check.equal(window.do("texts"), "", "nessun testo tagliato")
        commands = len(printer.commands)
        check(window.do("press", "BtnHome").startswith("BLOCKED"), "quello che sta sotto non si preme")
        check.equal(len(printer.commands), commands, "e la stampante non riceve niente")
        window.do("key", "", "Escape")
        check.equal(window.do("visible", "Help"), "False", "si chiude con Esc")
        choose_command(window, "Guida rapida")
        check.equal(window.do("visible", "Help"), "True", "si apre dal menu")
        window.do("key", "", "F1")
        check.equal(window.do("visible", "Help"), "False", "F1 la chiude anche")
        after = window.state()
        check.equal((after["info"], after["title"], after["main"]), (before["info"], before["title"], before["main"]), "non è cambiato niente")

        # A question has the precedence: the guide does not cover it
        window.do("open", "CardPrinter", "yes")
        window.press("BtnPreparePlotter")
        wait_question(window, 5)
        window.do("key", "", "F1")
        state = window.state()
        check(state["question"] != "" and window.do("visible", "Help") == "False", "con una domanda aperta la guida non si apre")
        window.press("BtnDecline")
        window.do("size", 1000, 640)
        window.do("key", "", "F1")
        check.equal(window.do("texts"), "", "nessun testo tagliato nella finestra piccola")
        window.do("key", "", "Escape")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")


def ui_examples(check):
    """The drawings that come with the program open at their own size, and do not fill the list of the recent files."""
    with lab_window() as (window, printer, server):
        window.wait_until(lambda s: s["info"] != "" and is_quiet(s), 30, "disegno di prova")
        listed = menu_of(window)
        check.equal(listed[0][0], "Esempi", "senza file recenti il menu comincia dagli esempi")
        names = [
            "Prova della penna", "Righello", "Registro dei colori", "Barca a vela", "Piastra forata", "Disegno di prova"]
        check.equal(sorted(line[0] for line in listed[1:]), sorted(names), "tutti gli esempi")
        check(all(line[1] and line[2] for line in listed[1:]), "ognuno dice a che cosa serve")
        for name in names:
            before = window.eval("_source.Name")
            check.equal(choose_recent(window, name), "ok", name)
            window.wait_until(lambda s: window.eval("_source.Name") != before, 20, name)
            state = wait_drawn(window)
            check.contains(state["info"], "tratti", f"{name}: pronto")
            check.equal(state["message"], "", f"{name}: nessun avviso")
            check.equal(window.do("visible", "TxtDrawingWarning"), "False", f"{name}: niente di dimenticato")
            is_real = window.do("get", "ChkRealSize")
            check.equal(is_real, str(name not in ("Barca a vela", "Disegno di prova")), f"{name}: misure reali")
            check.note(name, "·", state["info"])
        check.equal(menu_of(window)[0][0], "Esempi", "gli esempi non entrano fra i recenti")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")


def ui_copies(check):
    """More copies of the same drawing on the sheet, up to the paper."""
    small = write_drawing("etichetta.svg", SMALL_SVG)
    strip = write_drawing("striscia.svg", LONG_SVG)
    with Bench({"LastFile": str(small)}) as bench:
        window, printer = bench.window, bench.printer
        wait_drawn(window)
        window.do("slider", "SliderSize", 30)
        state = wait_drawn(window)
        check.contains(state["info"], "36 × 36 mm", "un disegno piccolo")
        window.press("BtnFillSheet")
        state = wait_drawn(window)
        check.contains(state["info"], "12 copie da 37 × 37 mm", "riempito il foglio")
        check.equal(state["message"], "Sul foglio ci sono 12 copie.", "lo dice")
        check.equal((window.do("get", "TxtColumns"), window.do("get", "TxtRows")), ("4", "3"), "colonne e righe")
        check.equal(window.do("texts"), "", "nessun testo tagliato")
        window.render("copie")

        get_ready(window, printer, tip=CENTER)
        start_drawing(window)
        printer.speedup = 200
        wait_completed(window, printer, 0)
        box = ink_box(printer)
        check(is_in_margins(box), f"tutte dentro i margini: {box}")
        check(abs(box[2] - box[0] - (4 * 36.667 + 15)) < 0.1, f"larghezza: {box[2] - box[0]:.2f} mm")
        check(abs(box[3] - box[1] - 120) < 0.1, f"altezza: {box[3] - box[1]:.2f} mm")
        length = sum(simulator.distance(start, end) if hasattr(simulator, "distance") else
                     ((start[0] - end[0]) ** 2 + (start[1] - end[1]) ** 2) ** 0.5
                     for start, end, height, is_job in printer.ink if is_job)
        check(abs(length - 24 * 36.667) < 1, f"disegnate tutte: {length:.0f} mm di linea")
        check_health(check, bench, window)

        window.set("TxtColumns", "2")
        window.set("TxtRows", "1")
        window.set("TxtCopyGap", "20")
        state = wait_drawn(window)
        check.contains(state["info"], "2 copie da 75 × 75 mm", "scelte a mano, con più spazio")
        for wrong in ("0", "21", "due", ""):
            window.set("TxtColumns", wrong)
            state = wait_drawn(window)
            check(not state["mainEnabled"] or "2 copie" in state["info"], f"«{wrong}» colonne non sono accettate")
        window.set("TxtColumns", "2")
        wait_drawn(window)

        state = open_file(window, strip)
        check("copie" not in state["info"], "un altro disegno comincia da una copia sola: " + state["info"])
        check.equal(window.do("get", "TxtCopyGap"), "20", "lo spazio fra le copie resta quello scelto")
        window.set("TxtCopyGap", "5")
        window.do("slider", "SliderSize", 50)
        wait_drawn(window)
        window.press("BtnFillSheet")
        state = wait_drawn(window)
        check.equal(state["message"], "Sul foglio ci sono 5 copie. Ruotando il disegno ce ne stanno 7.", "consiglio")
        check.equal(state["messageAction"], "Ruota", "con il suo pulsante")
        window.press("BtnMessageAction")
        state = wait_drawn(window)
        check.contains(state["info"], "7 copie da", "ruotato")
        check(state["message"] == "Sul foglio ci sono 7 copie.", f"messaggio: {state['message']}")

        open_file(window, small)
        window.do("slider", "SliderSize", 100)
        wait_drawn(window)
        window.press("BtnFillSheet")
        state = wait_drawn(window)
        check.contains(state["message"], "ce ne sta una sola: riduci la dimensione", "quando è già grande come il foglio")
        check("copie" not in state["info"], "resta una")


def ui_dxf(check):
    """A technical drawing keeps its measures, down to the paper."""
    plate = write_drawing("piastra 120x80.dxf", make_dxf_box(120, 80))
    inches = write_drawing("in pollici.dxf", make_dxf_box(4, 2, units=1))
    tall = write_drawing("alta.dxf", make_dxf_box(60, 150))
    large = write_drawing("grande.dxf", make_dxf_box(900, 700))
    odd = write_drawing("strano.dxf", make_dxf("LINE 8 0 10 0 20 0 11 50 21 30", "3DSOLID 8 0", "3DSOLID 8 0"))
    empty = write_drawing("vuoto.dxf", make_dxf())
    drawing = write_drawing("originale.dwg", b"AC1032" + bytes(200))
    with Bench({"LastFile": str(write_drawing("prima.svg", STAR_SVG))}) as bench:
        window, printer = bench.window, bench.printer
        wait_drawn(window)
        state = open_file(window, plate)
        check.contains(state["info"], "120 × 80 mm", "comincia già a misure reali")
        check.equal(window.do("get", "ChkRealSize"), "True", "misure reali")
        get_ready(window, printer, tip=CENTER)
        start_drawing(window)
        printer.speedup = 200
        wait_completed(window, printer, 0)
        box = ink_box(printer)
        check(abs(box[2] - box[0] - 120) < 0.05 and abs(box[3] - box[1] - 80) < 0.05, f"sulla carta: {box}")
        check_health(check, bench, window)

        state = open_file(window, inches)
        check.contains(state["info"], "102 × 51 mm", "i pollici diventano millimetri")
        state = open_file(window, tall)
        check.contains(state["info"], "150 × 60 mm", "quello alto viene girato")
        check.contains(state["message"], "ruotato", "e lo dice")
        state = open_file(window, large)
        check.contains(state["message"], "A misure reali è di 900 × 700 mm e non sta sul foglio", "troppo grande")
        check.equal(window.do("get", "ChkRealSize"), "False", "adattato al foglio")
        check.contains(state["info"], "154 × 120 mm", "grande quanto si può")
        state = open_file(window, odd)
        check.equal(window.do("visible", "TxtDrawingWarning"), "True", "quello che non si può disegnare si vede")
        check.note("oggetti sconosciuti:", window.do("get", "TxtDrawingWarning"))

        for path, part in ((empty, "vuoto.dxf"), (drawing, "salvalo come DXF")):
            window.do("drop", path)
            state = window.wait_until(lambda s: part in s["message"], 20, path.name)
            check.note(path.name, "→", state["message"])
            check.equal(state["cards"]["CardDrawing"]["summary"], odd.name, f"{path.name}: resta il disegno di prima")


def ui_save_formats(check):
    """The drawing for other programs: the lines, or the picture of the sheet."""
    colors = write_drawing("colori da salvare.svg", COLORS_SVG)
    folder = lab / "data" / uuid.uuid4().hex[:10]
    folder.mkdir(parents=True)
    with lab_window({"LastFile": str(colors)}) as (window, printer, server):
        wait_drawn(window)
        window.do("open", "CardDraw", "yes")

        def save(name, kind=0):
            """The path chosen in the window, and the message that comes after."""
            path = folder / name if isinstance(name, str) else name
            window.do("press", "BtnCloseMessage")  # The one of the time before
            window.wait_until(lambda s: s["message"] == "", 5, "messaggio chiuso")
            window.do("nextpath", path, kind)
            window.press("BtnSave")
            state = window.wait_until(lambda s: s["message"] != "", 30, path.name)
            return path, state["message"]

        window.press("BtnSave")
        time.sleep(0.5)
        proposed, filters = window.do("dialog").split("|", 2)[1:]
        check.equal(proposed, "colori da salvare.gcode", "nome proposto")
        check.equal(re.findall(r"\*\.(\w+)$|\*\.(\w+)\|", filters), [("", "gcode"), ("", "svg"), ("png", "")], "tipi di file")

        path, message = save("linee.svg")
        content = path.read_text(encoding="utf-8")
        check.contains(message, "misure reali", "svg")
        check.contains(content, 'width="200mm" height="150mm" viewBox="0 0 200 150"', "svg: il foglio intero")
        check.equal(content.count("<path"), int(number_of(window, "Drawing.Strokes")), "svg: un tracciato per ogni tratto")
        check.contains(content, 'stroke="#000000"', "svg: una penna sola")

        window.do("combo", "CmbColor", "Rosso")
        wait_drawn(window)
        path, message = save("rosse.svg")
        content = path.read_text(encoding="utf-8")
        check.contains(content, 'stroke="#ff0000"', "svg: il colore della penna")
        check.equal(content.count("<path"), 2, "svg: solo le linee di quella penna")
        check.contains(window.do("dialog"), "colori da salvare (rosso).gcode", "nome proposto con il colore")

        path, message = save("foglio.png")
        content = path.read_bytes()
        width, height = struct.unpack(">II", content[16:24])
        check(content.startswith(b"\x89PNG") and (width, height) == (2362, 1772), f"png: {width} × {height} punti")

        # Without an extension, or with one that is not of a drawing, counts the kind chosen in the list
        for name, kind, expected in (("senza", 2, "senza.svg"), ("senza", 3, "senza.png"), ("senza", 1, "senza.gcode"), ("v1.2", 2, "v1.2.svg")):
            save(name, kind)
            check((folder / expected).exists(), f"{expected} salvato")
        check((folder / "senza.gcode").read_text(encoding="utf-8").count("G1") > 4, "gcode: con i suoi movimenti")
        before = (folder / "senza.svg").stat().st_mtime_ns
        path, message = save("senza", 2)
        check.contains(message, "senza.svg esiste già", "non copre un file senza chiederlo")
        check.equal((folder / "senza.svg").stat().st_mtime_ns, before, "e non lo tocca")

        original = colors.read_bytes()
        path, message = save(colors)
        check.contains(message, "è il file da cui viene il disegno", "il disegno di partenza non si copre")
        check.equal(colors.read_bytes(), original, "e resta com'era")

        # What has been saved is opened again, equal
        info = window.state()["info"]
        state = open_file(window, folder / "rosse.svg")
        window.do("set", "TxtMargin", "10")
        check.note("riaperto:", info, "→", wait_drawn(window)["info"])
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")


def ui_open_with(check):
    """The file with which the program is opened, also when it is already open."""
    first, second, last = (write_drawing(f"{name}.svg", STAR_SVG) for name in ("aperto con", "aperto dopo", "di ieri"))
    folder = lab / "data" / uuid.uuid4().hex[:10]
    window = WindowDriver(data_folder=folder, preferences={"LastFile": str(last)}, file=first)
    try:
        window.wait_until(lambda s: s["info"] != "" and is_quiet(s), 30, "disegno")
        check.equal(summary_of(window), "aperto con.svg", "conta il file scelto, non quello di ieri")

        def start_again(file=None):
            copy = WindowDriver(data_folder=folder, name=window.name, file=file)
            code = copy.process.wait(20)
            check(code is not None, "la seconda copia si chiude da sola")
            copy.close()

        start_again(second)
        window.wait_until(lambda s: s["cards"]["CardDrawing"]["summary"] == "aperto dopo.svg" and is_quiet(s), 20, "secondo file")
        check(not list(folder.rglob("open.json")), "la richiesta non resta in giro")
        start_again()
        time.sleep(1)
        check.equal(summary_of(window), "aperto dopo.svg", "aperto di nuovo senza file, resta il disegno di prima")
        start_again(folder / "sparito.svg")
        state = window.wait_until(lambda s: s["message"] != "", 20, "file che non c'è")
        check.note("file che non c'è:", state["message"])
        check.equal(state["cards"]["CardDrawing"]["summary"], "aperto dopo.svg", "e resta il disegno di prima")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")
    finally:
        window.close()

    window = WindowDriver(data_folder=folder, preferences={"LastFile": str(last)}, file=folder / "sparito.svg")
    try:
        state = window.wait_until(lambda s: s["info"] != "" and is_quiet(s), 30, "senza il file")
        check.equal(state["cards"]["CardDrawing"]["summary"], "di ieri.svg", "se il file non c'è torna il disegno di ieri")
        check.contains(state["message"], "sparito.svg", "e lo dice")
    finally:
        window.close()


# With the frame of FILL_SVG: points_of finds its places too
COVERED_SVG = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 150">
  <rect x="10" y="10" width="180" height="130" fill="none" stroke="black"/>
  <circle cx="80" cy="75" r="40" fill="#e11d48" stroke="#e11d48"/>
  <rect x="95" y="40" width="75" height="65" fill="#2563eb" stroke="#2563eb"/>
  <circle cx="135" cy="72" r="13" fill="#16a34a" stroke="#16a34a"/>
  <rect x="115" y="52" width="40" height="40" fill="#ffffff" stroke="#000000"/>
</svg>"""


def ui_covered_lines(check):
    """The outlines behind other shapes: left out as they are not seen, unless the user wants them."""
    covered = write_drawing("forme sovrapposte.svg", COVERED_SVG)
    apart = write_drawing("senza sovrapposizioni.svg", COLORS_SVG)
    folder = lab / "data" / uuid.uuid4().hex[:10]
    with lab_window({"LastFile": str(covered)}, speedup=200, data_folder=folder) as (window, printer, server):
        wait_drawn(window)
        check.equal(window.do("visible", "ChkHideCovered"), "True", "con le forme sovrapposte si può scegliere")
        check.equal(window.do("get", "ChkHideCovered"), "True", "di solito sono nascoste")
        seconds = number_of(window, "_plan.Seconds")
        window.do("open", "CardDrawing", "yes")
        window.render("linee_coperte_nascoste")

        window.press("ChkHideCovered")
        wait_drawn(window)
        check.equal(window.do("get", "ChkHideCovered"), "False", "spunta tolta")
        check(number_of(window, "_plan.Seconds") > seconds * 1.1, "senza la spunta ci sono più linee")
        window.render("linee_coperte_visibili")
        window.press("RdoFillHatching")
        wait_drawn(window)
        check.equal(window.do("visible", "ChkHideCovered"), "False", "con il tratteggio non serve: sono sempre nascoste")
        window.press("RdoFillNone")
        wait_drawn(window)
        check.equal(window.do("get", "ChkHideCovered"), "False", "la scelta resta")
        window.do("close")
        time.sleep(1)

    window = WindowDriver(data_folder=folder)
    try:
        wait_drawn(window)
        check.equal(window.do("get", "ChkHideCovered"), "False", "la scelta è ritrovata riaprendo")
    finally:
        window.close()

    with lab_window({"LastFile": str(covered)}, speedup=200) as (window, printer, server):
        wait_drawn(window)
        window.do("open", "CardDrawing", "yes")
        window.press("ChkHideCovered")
        wait_drawn(window)
        open_file(window, apart)
        wait_drawn(window)
        check.equal(window.do("visible", "ChkHideCovered"), "False", "senza sovrapposizioni non c'è niente da scegliere")
        open_file(window, covered)
        wait_drawn(window)
        check.equal(window.do("get", "ChkHideCovered"), "True", "con un altro disegno si riparte dal solito")

        # A color of which nothing is seen
        window.do("combo", "CmbColor", "Verde")
        state = wait_drawn(window)
        check.contains(state["details"], "coperte da altre forme", "un colore tutto coperto")
        window.do("combo", "CmbColor", "Rosso")
        wait_drawn(window)
        get_ready(window, printer, tip=(130.0, 130.0))
        start_drawing(window)
        state = wait_ready_bar(window, "Cambia penna", 120)
        check(not state["details"].lower().count("verde"), "il colore coperto non chiede la sua penna")
        ink = ink_after(printer, 0)
        in_blue = points_of(window, lambda x, y: 96.5 < x < 168.5 and 41.5 < y < 103.5)
        on_circle = points_of(window, lambda x, y: x < 93 and abs(math.dist((x, y), (80, 75)) - 40) < 0.4)
        check(len(in_blue) > 300 and min(distance_to_ink(ink, in_blue)) > 0.8, "niente rosso dietro il blu")
        check(len(on_circle) > 5 and max(distance_to_ink(ink, on_circle)) < 0.8, "il resto del cerchio c'è")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")


def ui_series(check):
    """A different text for each place: one sheet after the other, also after the program has been closed."""
    names = ["Anna Bianchi", "Bruno Neri", "Carla Verdi", "Dario Rossi", "Elena Gallo"]
    with Bench() as bench:
        window, printer = bench.window, bench.printer
        window.do("open", "CardDrawing", "yes")
        window.press("BtnWriteText")
        window.set("TxtText", "\n".join(names))
        wait_drawn(window)
        check.equal(window.do("visible", "SeriesPanel"), "False", "senza la spunta è un testo solo")
        window.press("ChkSeries")
        wait_drawn(window)
        check.equal(window.do("get", "TxtSheet"), "Foglio 1 di 5: «Anna Bianchi»", "un nome per foglio")
        check.equal(window.do("get", "TxtCopiesLabel"), "Testi sul foglio", "le copie sono testi")
        scale = number_of(window, "Drawing.Scale")
        window.press("BtnNextSheet")
        state = wait_drawn(window)
        check.equal(window.do("get", "TxtSheet"), "Foglio 2 di 5: «Bruno Neri»", "foglio dopo")
        check.equal(number_of(window, "Drawing.Scale"), scale, "lettere alte uguali")
        check("BtnPreviousSheet" in state["usable"], "si può tornare indietro")

        window.set("TxtRows", "2")
        state = wait_drawn(window)
        check.equal(window.do("get", "TxtSheet"), "Foglio 2 di 3: da «Carla Verdi» a «Dario Rossi»", "due nomi per foglio")
        check.contains(state["info"], "2 testi da", "il riassunto dice quanti")
        window.press("BtnPreviousSheet")
        state = wait_drawn(window)
        check("BtnPreviousSheet" not in state["usable"] and "BtnNextSheet" in state["usable"], "il primo foglio non ha un prima")
        window.render("serie_primo_foglio")

        get_ready(window, printer)
        window.press("BtnMain")
        state = wait_question(window)
        check.equal(state["question"], "Disegnare il foglio 1 di 3?", "domanda del primo foglio")
        check.contains(state["questionText"], "Da «Anna Bianchi» a «Bruno Neri»: ", "dice che cosa scrive")
        window.press("BtnConfirm")
        state = wait_ready_bar(window, "Foglio successivo", 120)
        check.equal(state["title"], "Foglio 1 di 3 completato", "primo foglio fatto")
        check.contains(state["details"], "da «Carla Verdi» a «Dario Rossi»", "dice che cosa viene dopo")
        check.contains(state["message"], "Foglio 1 di 3 completato", "messaggio finale")
        window.render("serie_foglio_fatto")
        check.equal({begin[1] > CENTER[1] for begin, end in ink_after(printer, 0)}, {True, False}, "due nomi sul foglio")

        # The next one is not begun without having asked for a new sheet
        start = len(printer.ink)
        window.press("BtnMain")
        state = wait_question(window)
        check.equal(state["question"], "Disegnare il foglio 2 di 3?", "domanda del secondo foglio")
        check.contains(state["questionText"], "Togli il foglio finito e mettine uno nuovo", "chiede di cambiare il foglio")
        window.render("serie_domanda")
        window.press("BtnDecline")
        wait_ready_bar(window, "Disegna su carta")
        check.equal(len(printer.ink), start, "senza conferma non si scrive")
        window.press("BtnMain")
        wait_question(window)
        window.press("BtnConfirm")
        wait_ready_bar(window, "Foglio successivo", 120)
        check(len(printer.ink) > start, "secondo foglio scritto")

        # Closed and opened again: the series goes on from where it was
        check.equal(bench.leave(), "", "fra un foglio e l'altro si chiude senza domande")
        window = bench.open()
        state = wait_ready_bar(window, "Foglio successivo", 40)
        check.equal(state["title"], "Foglio 2 di 3 completato", "riaprendo si sa che foglio è fatto")
        start = len(printer.ink)
        window.press("BtnMain")
        wait_question(window)
        window.press("BtnConfirm")
        state = wait_ready_bar(window, "Ricomincia", 120)
        check.equal(state["title"], "Serie completata", "ultimo foglio")
        check.contains(state["message"], "tutti i 3 fogli sono fatti", "messaggio della fine")
        check.equal({begin[1] > CENTER[1] for begin, end in ink_after(printer, start)}, {True}, "l'ultimo nome è al primo posto")
        window.press("BtnMain")
        wait_ready_bar(window, "Disegna su carta")
        check.equal(window.do("get", "TxtSheet"), "Foglio 1 di 3: da «Anna Bianchi» a «Bruno Neri»", "si riparte dal primo")

        window.press("ChkSeries")
        state = wait_drawn(window)
        check.contains(state["cards"]["CardDrawing"]["summary"], "Testo «Anna Bianchi", "senza serie torna un testo solo")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")


def ui_parts(check):
    """The sheet divided in equal parts: to be cut, or already cut and held by a tray."""
    names = ["Anna", "Bruno", "Carla", "Dario"]
    with Bench() as bench:
        window, printer = bench.window, bench.printer
        window.do("open", "CardDrawing", "yes")
        window.press("BtnWriteText")
        window.set("TxtText", "\n".join(names))
        window.press("ChkSeries")
        wait_drawn(window)
        check.equal(window.do("visible", "ChkParts"), "False", "con una copia sola non c'è niente da dividere")
        window.set("TxtColumns", "2")
        window.set("TxtRows", "2")
        wait_drawn(window)
        check.equal(window.do("visible", "ChkParts"), "True", "con più copie si può dividere il foglio")
        check.equal(window.do("get", "TxtCopyGap"), "5", "distanza solita")

        window.press("ChkParts")
        wait_drawn(window)
        check.equal(window.do("get", "TxtCopyGap"), "0", "le parti si toccano")
        check.equal(window.do("get", "TxtPartHint"), "Parti da 100 × 75 mm, con i segni per tagliare.", "dice quanto sono grandi")
        check.equal(window.do("get", "TxtPositionLabel"), "Posizione in ogni parte (mm)", "la posizione è dentro la parte")
        with_marks = int(number_of(window, "Drawing.Strokes.Count"))
        window.render("parti_da_ritagliare")

        # Too many for the margins
        window.set("TxtRows", "6")
        state = window.wait_until(lambda s: s["title"] == "Correggi le impostazioni", 10, "parti troppo piccole")
        check.contains(state["details"], "Ogni parte sarebbe alta 25 mm", "spiega che cosa non va")
        window.set("TxtRows", "2")
        wait_drawn(window)

        window.set("TxtCopyGap", "4")
        wait_drawn(window)
        check.equal(with_marks - int(number_of(window, "Drawing.Strokes.Count")), 6, "separate non hanno bisogno di segni")
        check.contains(window.do("get", "TxtPartHint"), "già tagliate", "e lo dice")
        window.press("ChkParts")
        wait_drawn(window)
        check.equal(window.do("get", "TxtCopyGap"), "5", "togliendo la spunta torna la distanza fra le copie")

        # The tray: everything is chosen together with the sheet
        window.do("combo", "CmbPaper", "Vassoio, 4 biglietti · 178 × 118 mm")
        wait_drawn(window)
        sizes = [window.do("get", field) for field in ("TxtPaperW", "TxtPaperH", "TxtColumns", "TxtRows", "TxtCopyGap")]
        check.equal(sizes, ["178", "118", "2", "2", "8"], "misure del vassoio")
        check.equal(window.do("get", "TxtPartHint"), "Parti da 85 × 55 mm, già tagliate: senza segni.", "misure dei biglietti")
        window.render("parti_vassoio")
        prepare_plotter(window)
        home(window)
        check.contains(window.do("press", "RdoTouchCenter"), "non c'è carta", "al centro la penna scenderebbe a vuoto")
        touch(window, printer, place="RdoTouchCorner", tip=(CENTER[0] - 89, CENTER[1] - 59))
        start_drawing(window)
        wait_completed(window, printer, 0, 120)
        cards = [
            (left, front) for left in (CENTER[0] - 89, CENTER[0] + 4) for front in (CENTER[1] - 59, CENTER[1] + 4)
        ]
        written = collections.Counter()
        outside = 0
        for begin, end in ink_after(printer, 0):
            places = [
                index for index, (left, front) in enumerate(cards)
                if all(left + 14.9 <= x <= left + 70.1 and front + 14.9 <= y <= front + 40.1 for x, y in (begin[:2], end[:2]))
            ]
            outside += not places
            written.update(places)
        check.equal(outside, 0, "tutto l'inchiostro è sui biglietti, dentro i margini")
        check.equal(sorted(written), [0, 1, 2, 3], "un nome su ogni biglietto")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")

        # The parts are of the sheet: another drawing finds them again, and another sheet does not
        open_file(window, write_drawing("logo.svg", STAR_SVG))
        wait_drawn(window)
        check.equal(window.do("get", "TxtColumns"), "2", "un altro disegno trova lo stesso vassoio")
        window.do("combo", "CmbPaper", "A6 · 148 × 105 mm")
        wait_drawn(window)
        sizes = [window.do("get", field) for field in ("TxtPaperW", "TxtColumns", "TxtRows", "TxtCopyGap")]
        check.equal(sizes, ["148", "1", "1", "5"], "con un altro foglio si torna a una copia")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")
