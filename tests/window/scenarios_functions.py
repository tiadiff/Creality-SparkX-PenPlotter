"""Scenarios of the speed while drawing, of the search of the printer, of the trial of the pen and of the recent files."""

import datetime as clock
import http.server
import json
import math
import re
import threading
import time
import uuid

import simulator
from laboratory import (
    bad_events, get_ready, home, is_quiet, lab, lab_window, make_printer, prepare_plotter, start_drawing,
    take_port, touch, WindowDriver,
)
from scenarios_resume import (
    Bench, CENTER, check_health, count_missing, draw_until, find_place, FRAME, LINES, open_lines, points_along,
    stop_drawing, wait_completed,
)
from scenarios_basic import (
    COLORS_SVG, make_big_svg, number_of, open_and_wait, OTHER_JOB, wait_drawn, wait_question, wait_ready_bar,
    write_drawing,
)

SMALL_SVG = (
    '<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100" viewBox="0 0 100 100">'
    '<path fill="none" stroke="#000" d="M10 10 L90 10 L90 90"/></svg>')


def speed_shown(window):
    return window.do("get", "TxtJobSpeed")


def wait_speed(window, percent):
    return window.wait_until(
        lambda s: speed_shown(window) == f"Velocità {percent}%" and s["activity"] == "null", 20, f"velocità al {percent}%")


def ui_speed(check):
    """The speed is changed while drawing, from here and on the screen of the printer."""
    with open_lines("velocità.svg") as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        printer.by_hand("M220 S60")
        printer.speedup = 4
        start_drawing(window)
        draw_until(window, printer, 8, 4)
        check.equal(printer.speed_factor, 1.0, "la velocità lasciata da un altro lavoro non resta")
        check.equal(speed_shown(window), "Velocità 100%", "velocità all'inizio")
        for name in ("JobPanel", "JobAdjustPanel", "JobSpeedPanel"):
            check.equal(window.do("visible", name), "True", name)
        window.render("velocita_durante_il_disegno")

        for percent in (110, 120, 130):
            window.press("BtnJobFaster")
            wait_speed(window, percent)
        check.equal(printer.speed_factor, 1.3, "la stampante va al 130%")
        window.press("BtnJobSlower")
        wait_speed(window, 120)
        check.equal(window.state()["message"], "", "nessun avviso: si vede dal numero")

        # Quickly, one after the other
        for _ in range(3):
            window.do("press", "BtnJobFaster")
        time.sleep(2.5)
        check.note("dopo tre colpi rapidi:", speed_shown(window), printer.speed_factor)
        check(printer.speed_factor in (1.3, 1.4, 1.5), f"la velocità resta sensata: {printer.speed_factor}")

        printer.by_hand("M220 S137")
        wait_speed(window, 137)
        window.press("BtnJobFaster")
        wait_speed(window, 140)
        printer.by_hand("M220 S137")
        wait_speed(window, 137)
        window.press("BtnJobSlower")
        wait_speed(window, 130)

        printer.by_hand("M220 S200")
        wait_speed(window, 200)
        check.equal(window.do("enabled", "BtnJobFaster"), "False", "oltre il massimo non si va")
        check.equal(window.do("tooltip", "BtnJobFaster"), "La velocità è già al massimo.", "e dice perché")
        check.equal(window.do("enabled", "BtnJobSlower"), "True", "ma si può rallentare")
        printer.by_hand("M220 S30")
        wait_speed(window, 30)
        check.equal(window.do("enabled", "BtnJobSlower"), "False", "sotto il minimo non si va")
        check.equal(window.do("tooltip", "BtnJobSlower"), "La velocità è già al minimo.", "e dice perché")
        printer.by_hand("M220 S500")
        wait_speed(window, 500)
        check.equal(window.do("enabled", "BtnJobFaster"), "False", "già oltre il massimo")
        window.press("BtnJobSlower")
        wait_speed(window, 200)

        printer.by_hand("M220 S150")
        wait_speed(window, 150)
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Paused" and s["activity"] == "null", 20, "pausa")
        check.equal(speed_shown(window), "Velocità 150%", "velocità in pausa")
        window.press("BtnJobFaster")
        wait_speed(window, 160)
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Running" and s["activity"] == "null", 20, "ripresa")
        time.sleep(1)
        check.equal(printer.speed_factor, 1.6, "dopo la pausa la velocità è quella scelta")
        printer.speedup = 200
        state = window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        check.contains(state["message"], "Disegno completato", "messaggio finale")
        check.equal(printer.speed_factor, 1.0, "alla fine la velocità torna normale")
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        check.equal(window.do("visible", "JobPanel"), "False", "finito il lavoro i comandi spariscono")
        check_health(check, bench, window)


def ui_speed_stop(check):
    """A drawing stopped while it goes faster does not leave the speed to the next job. Nothing is changed on a 3D print."""
    with open_lines("velocità e stop.svg") as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        start_drawing(window)
        draw_until(window, printer, 30, 4)  # Before the end of the first line there is nothing to go on with
        window.press("BtnJobSlower")
        wait_speed(window, 90)
        stop_drawing(window, printer)
        check.equal(printer.speed_factor, 1.0, "dopo l'interruzione la velocità torna normale")
        state = window.state()
        check.contains(state["message"], "nterrotto", "messaggio dell'interruzione")

        # The rest, at a speed that is not the usual one
        start = len(printer.ink)
        window.do("open", "CardDraw", "yes")
        window.press("BtnResumeDrawing")
        wait_question(window)
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Running", 20, "ripresa")
        printer.speedup = 200
        wait_completed(window, printer, start)
        check.equal(printer.speed_factor, 1.0, "alla fine della ripresa")
        check_health(check, bench, window)

    with lab_window(speedup=60) as (window, printer, server):
        printer.pen_mounted = False
        printer.by_hand("G28")
        printer.speedup = 4
        printer.gcodes["cubo.gcode"] = OTHER_JOB.encode()
        printer.by_hand("SDCARD_PRINT_FILE FILENAME=cubo.gcode")
        window.wait_until(lambda s: s["title"] == "cubo.gcode in corso", 20, "stampa di altri")
        check.equal(window.do("visible", "JobSpeedPanel"), "False", "niente velocità su una stampa 3D")
        check.equal(window.do("visible", "JobAdjustPanel"), "False", "né pressione")
        check(not any("M220" in str(command) for command in printer.commands[-5:]), "nessun comando di velocità")


def ui_end_time(check):
    """When the drawing will be ready."""
    with open_lines("ora di fine.svg") as bench:
        window, printer = bench.window, bench.printer
        window.do("open", "CardAdvanced", "yes")
        window.set("TxtDrawSpeed", "300")
        get_ready(window, printer, tip=CENTER)
        wait_ready_bar(window, "Disegna su carta")
        start_drawing(window)
        printer.speedup = 1
        state = window.wait_until(lambda s: "fine" in s["details"], 20, "ora di fine")
        found = re.search(r"fine (?:domani )?verso le (\d\d):(\d\d)$", state["details"])
        check(found is not None, "si legge l'ora: " + state["details"])
        remaining = number_of(window, "_session.Run.Remaining.TotalSeconds")
        end = clock.datetime.now() + clock.timedelta(seconds=remaining)
        shown = int(found.group(1)) * 60 + int(found.group(2))
        exact = end.hour * 60 + end.minute + end.second / 60
        difference = (shown - exact + 720) % 1440 - 720
        check(abs(difference) <= (3 if remaining > 1200 else 1), f"l'ora è quella giusta: {difference:.1f} minuti di differenza")
        check(remaining <= 1200 or int(found.group(2)) % 5 == 0, "con molto da fare è arrotondata a 5 minuti")
        window.render("ora_di_fine")
        window.press("BtnPause")
        state = window.wait_until(lambda s: s["run"] == "Paused" and s["activity"] == "null", 30, "pausa")
        check("fine" not in state["details"], "in pausa l'ora non si può sapere: " + state["details"])
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Running" and "fine" in s["details"], 20, "di nuovo in corso")
        printer.speedup = 30
        state = window.wait_until(lambda s: number_of(window, "_session.Run.Remaining.TotalSeconds") < 170, 60, "quasi finito")
        check("fine" not in window.state()["details"], "verso la fine basta il tempo rimanente")
        printer.speedup = 200
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        check_health(check, bench, window)


def ui_lost_start(check):
    """The printer begins to draw, but the network is lost before it can say so."""
    with open_lines("avvio perso.svg") as bench:
        window, printer, server = bench.window, bench.printer, bench.server
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        wait_ready_bar(window, "Disegna su carta")
        printer.speedup = 4
        server.lost_answers.append("/printer/print/start")

        def cut():
            end = time.time() + 20
            while printer.state != "printing" and time.time() < end:
                time.sleep(0.002)
            server.close()

        cutter = threading.Thread(target=cut, daemon=True)
        cutter.start()
        start_drawing(window)
        cutter.join(25)
        state = window.wait_until(lambda s: "non ha confermato l'avvio" in s["message"], 40, "avvio non confermato")
        check.contains(state["message"], "Se il lavoro è partito lo vedrai qui", "dice cosa succede")
        check.equal(state["run"], "null", "nessun lavoro dato per partito")
        window.render("avvio_non_confermato")
        server.start()
        state = window.wait_until(lambda s: s["run"] == "Running" and is_quiet(s), 30, "ritrovato")
        check.contains(state["message"], "Il lavoro era partito: ora lo vedi qui.", "lo dice")
        check.equal(state["title"], "Disegno in corso", "titolo")
        time.sleep(1)
        check(bench.file("sheet.json").exists(), "il foglio è ricordato")
        window.render("avvio_ritrovato")
        printer.speedup = 200
        state = window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        check.contains(state["message"], "Disegno completato", "messaggio finale")
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        check.equal(state["cards"]["CardDraw"]["summary"], "Completato", "scheda")

        # The request itself is lost: nothing has begun, and it can be tried again
        start = len(printer.ink)
        printer.speedup = 200

        def cut_before():
            end = time.time() + 20
            while "Avvio" not in window.eval("_session.Activity") and time.time() < end:
                time.sleep(0.001)
            server.close()

        jobs = len(printer.ink)
        window.press("BtnMain")
        wait_question(window)
        cutter = threading.Thread(target=cut_before, daemon=True)
        cutter.start()
        window.press("BtnConfirm")
        cutter.join(25)
        state = window.wait_until(lambda s: s["activity"] == "null" and s["message"] != "" and not s["waiting"], 60, "secondo avvio")
        check.note("rete persa durante l'avvio:", state["message"], "| stampante:", printer.state, "| inchiostro:", len(printer.ink) - jobs)
        server.start()
        window.wait_until(lambda s: s["link"] == "Ready" and is_quiet(s), 30, "rete tornata")
        time.sleep(2)
        state = window.state()
        check.note("poi:", state["title"], "|", state["message"], "|", state["run"])
        check_health(check, bench, window)


class OtherDevice:
    """Something on the network that is not a printer."""

    def __init__(self, port, code, body, delay=0.0):
        class Handler(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                time.sleep(delay)
                self.send_response(code)
                self.send_header("Content-Type", "text/html")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def log_message(self, *values):
                pass

        self.server = http.server.ThreadingHTTPServer(("127.0.0.1", port), Handler)
        self.server.daemon_threads = True
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def close(self):
        self.server.shutdown()
        self.server.server_close()


def ui_find_printer(check):
    """The address of the printer is not known: the program looks for it on the network."""
    printer, server, address = make_printer(200, name="SparkX-i7")
    other, other_server, other_address = make_printer(200, name="")
    router = OtherDevice(take_port(), 200, b"<html>Router</html>")
    camera = OtherDevice(take_port(), 404, b"no")
    router_place = f"127.0.0.1:{router.server.server_address[1]}"
    camera_place = f"127.0.0.1:{camera.server.server_address[1]}"
    nobody = f"127.0.0.1:{take_port()}"
    window = WindowDriver(printer=nobody)
    try:
        state = window.wait_until(lambda s: s["main"] == "Cerca nella rete" and s["info"] != "", 40, "non raggiungibile")
        check.equal(state["title"], "Stampante non raggiungibile", "titolo")
        window.render("cerca_nella_rete")

        window.do("nearby", f"{nobody},{router_place},{camera_place}")
        window.press("BtnMain")
        state = window.wait_until(lambda s: s["message"] != "", 30, "nessuna stampante")
        check.contains(state["message"], "Nessuna stampante trovata nella rete", "lo dice")
        check.equal(window.do("focus"), "TextBox TxtAddress", "si può scrivere subito l'indirizzo")
        window.render("nessuna_stampante_trovata")

        # What is being written is not replaced by what is found
        window.do("nearby", address)
        window.press("BtnMain")
        window.do("set", "TxtAddress", "192.168.")
        state = window.wait_until(lambda s: s["message"] != "" and window.do("enabled", "BtnFindPrinter") == "True", 30, "trovata mentre si scrive")
        check.contains(state["message"], "Trovata una stampante: per usarla premi il suo nome", "lascia scrivere")
        check.equal(window.do("get", "TxtAddress"), "192.168.", "quello scritto resta")
        check.equal(window.do("visible", "FoundPanel"), "True", "e la stampante trovata si può scegliere")
        window.render("trovata_mentre_si_scrive")
        window.do("set", "TxtAddress", nobody)

        # Only in the second group, among other devices
        window.do("nearby", f"{nobody},{router_place}|{camera_place},{address},{nobody}")
        window.press("BtnMain")
        state = window.wait_until(lambda s: s["link"] == "Ready" and s["message"] != "" and is_quiet(s), 30, "trovata")
        check.contains(state["message"], f"Stampante collegata: SparkX-i7 · {address}.", "dice quale")
        check.equal(window.do("get", "TxtAddress"), address, "indirizzo scritto")
        saved = json.loads(window.settings_file.read_text(encoding="utf-8"))
        check.equal(saved["PrinterAddress"], address, "e ricordato")
        window.render("stampante_trovata")

        window.do("open", "CardPrinter", "yes")
        window.press("BtnFindPrinter")
        state = window.wait_until(lambda s: "già collegata" in s["message"], 30, "solo quella già collegata")
        check.equal(window.do("visible", "FoundPanel"), "False", "niente da scegliere")

        window.do("nearby", f"{address},{other_address}")
        window.press("BtnFindPrinter")
        state = window.wait_until(lambda s: "Trovate 2 stampanti" in s["message"], 30, "due stampanti")
        check.equal(window.do("visible", "FoundPanel"), "True", "elenco delle stampanti")
        time.sleep(0.3)
        for place in (f"SparkX-i7 · {address}", other_address):
            check.equal(window.do("inview", place), "True", f"si vede senza scorrere: {place}")
        window.render("due_stampanti")
        window.press(other_address)
        window.wait_until(lambda s: s["link"] == "Ready" and window.do("get", "TxtAddress") == other_address and is_quiet(s), 30, "scelta l'altra")
        check.equal(window.do("visible", "FoundPanel"), "False", "l'elenco sparisce")
        check.equal(window.eval("_session.Address"), other_address, "collegata l'altra")
        check.contains(window.state()["message"], f"Stampante collegata: {other_address}.", "senza nome si vede l'indirizzo")

        # An address written while the search is still going on
        slow = OtherDevice(take_port(), 200, b"{}", delay=2.5)
        window.do("nearby", f"127.0.0.1:{slow.server.server_address[1]}")
        window.press("BtnFindPrinter")
        time.sleep(0.3)
        check.equal(window.do("enabled", "BtnFindPrinter"), "False", "una ricerca alla volta")
        window.set("TxtAddress", address)
        window.press("BtnConnect")
        window.wait_until(lambda s: window.eval("_session.Address") == address and s["link"] == "Ready", 20, "indirizzo scritto a mano")
        time.sleep(3)
        state = window.state()
        check("Nessuna stampante" not in state["message"], "la ricerca superata non dice niente: " + state["message"])
        check.equal(window.do("enabled", "BtnFindPrinter"), "True", "si può cercare di nuovo")
        slow.close()
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")
        for one in (printer, other):
            check.equal(bad_events(one), [], "nessun evento pericoloso")
            moves = [command for command in one.commands if re.match(r"G\d|M\d", str(command))]
            check.equal(moves, [], "la ricerca non comanda niente alla stampante")
    finally:
        window.close()
        for one in (server, other_server):
            one.close()
        for one in (router, camera):
            one.close()


def ui_same_printer(check):
    """The router gives a new address to the printer, with a drawing left half way."""
    with open_lines("indirizzo nuovo.svg") as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        start_drawing(window)
        draw_until(window, printer, 25, 4)
        printer.speedup = 1
        bench.server.close()
        window.wait_until(lambda s: s["title"] == "Collegamento perso", 30, "indirizzo cambiato")

        port = take_port()
        moved = simulator.PrinterServer(printer, port)
        new_address = f"127.0.0.1:{port}"
        try:
            window.do("open", "CardPrinter", "yes")
            window.set("TxtAddress", new_address)
            window.press("BtnConnect")
            state = wait_question(window)
            check.equal(state["question"], "È la stessa stampante?", "domanda")
            check.contains(state["questionText"], bench.address, "dice l'indirizzo di prima")
            window.render("stessa_stampante")
            window.press("BtnConfirm")
            state = window.wait_until(lambda s: s["title"] == "Disegno in corso" and is_quiet(s), 30, "disegno ritrovato")
            check(state["progress"] >= 20, f"si riparte da dov'era: {state['progress']}")
            check.equal(window.eval("_session.Contact") == "null", False, "il contatto è ancora valido")
            printer.speedup = 200
            state = window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
            check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
            check.contains(state["message"], "Disegno completato", "messaggio finale")
            check_health(check, bench, window)
        finally:
            moved.close()

    # The same with the search, and another printer
    with open_lines("altra stampante.svg") as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        start_drawing(window)
        draw_until(window, printer, 25, 4)
        bench.server.close()
        window.wait_until(lambda s: s["title"] == "Collegamento perso", 30, "stampante spenta")
        other, other_server, other_address = make_printer(200, name="Altra")
        try:
            window.do("nearby", other_address)
            window.do("open", "CardPrinter", "yes")
            window.press("BtnFindPrinter")
            state = wait_question(window)
            check.equal(state["question"], "È la stessa stampante?", "domanda dopo la ricerca")
            window.press("BtnDecline")
            state = window.wait_until(
                lambda s: s["link"] == "Ready" and is_quiet(s) and s["mode"] != "" and s["message"] != "", 30, "altra stampante")
            check.equal(window.eval("_sheet.Count"), "0", "il suo foglio è vuoto")
            check.equal(window.do("visible", "ResumePanel"), "False", "niente da riprendere")
            check.equal(state["run"], "null", "nessun lavoro di questa stampante")
            check.contains(state["message"], "Altra · " + other_address, "dice quale")
            moves = [command for command in other.commands if re.match(r"G\d|M\d", str(command))]
            check.equal(moves, [], "all'altra stampante non è stato comandato niente")
        finally:
            other_server.close()


def ui_try_pen(check):
    """A short line in the margin, to see how the pen writes."""
    with open_lines("prova penna.svg") as bench:
        window, printer = bench.window, bench.printer
        window.do("open", "CardPen", "yes")
        check.equal(window.do("visible", "BtnTryPen"), "False", "senza contatto non si può provare")
        get_ready(window, printer, tip=CENTER)
        wait_ready_bar(window, "Disegna su carta")
        window.do("open", "CardPen", "yes")
        check.equal(window.do("enabled", "BtnTryPen"), "True", "con il contatto si può")

        left = number_of(window, "_settings.PaperCorner.X")
        front = number_of(window, "_settings.PaperCorner.Y")
        margin = number_of(window, "_settings.SafetyMargin")
        for attempt in range(3):
            start = len(printer.ink)
            window.press("BtnTryPen")
            state = window.wait_until(lambda s: s["message"] != "" and is_quiet(s), 40, "prova fatta")
            ink = [(begin, end) for begin, end, height, is_job in printer.ink[start:]]
            xs = [point[0] for line in ink for point in line]
            ys = [point[1] for line in ink for point in line]
            check(ink != [], "la penna ha scritto")
            check(abs(min(xs) - (left + margin + 16 * attempt)) < 0.06, f"inizio della lineetta {attempt + 1}: {min(xs):.2f}")
            check(abs(max(xs) - min(xs) - 12) < 0.06, f"lunga 12 mm: {max(xs) - min(xs):.2f}")
            check(max(abs(y - front - margin / 2) for y in ys) < 0.06, f"nel margine davanti: {ys[0]:.2f}")
            check.contains(state["message"], "Guarda la lineetta nel margine davanti, a sinistra", "dice dove guardare")
            check.contains(state["message"], "premi «Più»", "e cosa fare")
            check(printer.height > 15, f"la penna si toglie di mezzo: {printer.height:.1f}")
        drawing_front = number_of(window, "Drawing.MinY")
        check(drawing_front >= front + margin - 0.01, "il disegno non arriva dove si prova")
        window.render("prova_penna")

        # Pressing more, the next line is lower
        window.press("BtnHeavier")
        window.wait_until(lambda s: s["activity"] == "null", 20, "più pressione")
        start = len(printer.ink)
        window.press("BtnTryPen")
        window.wait_until(lambda s: s["message"] != "" and is_quiet(s) and len(printer.ink) > start, 40, "prova più marcata")
        heights = {round(height, 2) for _, _, height, _ in printer.ink[start:]}
        check(all(abs(height + 0.05) < 0.02 for height in heights), f"preme di più: {heights}")
        lines = [event for event in printer.events if "DRAGGED" in str(event)]
        check.note("linee fuori da un lavoro, quelle della prova:", len(lines))
        printer.events.clear()

        # The contact is still the same: the drawing starts
        start = len(printer.ink)
        points = points_along(FRAME + LINES, find_place(window))
        start_drawing(window)
        check.equal(window.do("enabled", "BtnTryPen"), "False", "durante un disegno non si prova")
        wait_completed(window, printer, start)
        check.equal(count_missing(printer, points, start), 0, "il disegno è al suo posto")
        check_health(check, bench, window)


def ui_attention(check):
    """What happens while the user is doing something else is shown on the taskbar."""
    with open_lines("avviso.svg") as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        window.do("log")
        start_drawing(window)
        draw_until(window, printer, 10, 4)
        check.equal(window.do("elsewhere"), "False", "l'utente sta usando un altro programma")
        check.equal(window.eval("TaskbarProgress.ProgressState"), "Normal", "avanzamento nella barra")
        check(abs(number_of(window, "TaskbarProgress.ProgressValue") * 100 - window.state()["progress"]) < 5, "e il suo valore")
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Paused" and s["activity"] == "null", 20, "pausa")
        check.equal(window.eval("TaskbarProgress.ProgressState"), "Paused", "in pausa")
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Running" and s["activity"] == "null", 20, "ripresa")
        check.equal(window.log().count("flash"), 0, "finché va tutto bene non chiama")
        draw_until(window, printer, 30, 6)
        printer.shutdown("Timer too close")
        window.wait_until(lambda s: s["run"] == "Failed", 20, "fermata da sola")
        time.sleep(0.5)
        log = window.log()
        check.equal(log.count("flash"), 1, "chiama una volta")
        check.contains(log, "sound Hand", "con un suono")
        check.equal(window.eval("TaskbarProgress.ProgressState"), "Error", "barra rossa")
        time.sleep(4)
        check.equal(window.log().count("flash"), 0, "e non insiste")
        printer.speedup = 200
        window.press("BtnMain")
        time.sleep(0.3)
        if window.state()["question"]:
            window.press("BtnConfirm")
        window.wait_until(lambda s: s["link"] == "Ready" and s["title"] == "Azzera gli assi" and is_quiet(s), 40, "riavviata")
        check.note("barra dopo il riavvio:", window.eval("TaskbarProgress.ProgressState"))
        home(window)
        touch(window, printer, place="RdoTouchAnywhere")
        wait_ready_bar(window, "Riprendi disegno")
        start = len(printer.ink)
        window.press("BtnMain")
        wait_question(window)
        window.press("BtnConfirm")
        check.equal(window.do("elsewhere"), "False", "di nuovo in un altro programma")
        wait_completed(window, printer, start)
        time.sleep(0.5)
        log = window.log()
        check.equal(log.count("flash"), 1, "chiama anche quando ha finito")
        check.contains(log, "sound Asterisk", "con un altro suono")
        check.equal(window.eval("TaskbarProgress.ProgressState"), "None", "barra normale")

        start_drawing(window)
        draw_until(window, printer, 10, 4)
        stop_drawing(window, printer)
        time.sleep(0.5)
        check.equal(window.log().count("flash"), 0, "chi lo interrompe lo sa già")
        check.equal(window.eval("TaskbarProgress.ProgressState"), "None", "e la barra non diventa rossa")

        # Whoever is looking at the window does not need to be called
        check.equal(window.do("activate"), "True", "la finestra è quella in uso")
        start = len(printer.ink)
        start_drawing(window)
        wait_completed(window, printer, start)
        time.sleep(0.5)
        log = window.log()
        check.equal(log.count("flash"), 0, "chi guarda la finestra non viene chiamato")
        check.contains(log, "sound Asterisk", "ma il suono c'è")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


def menu_of(window, is_closed=True):
    """The rows of the menu of the recent files: name, folder and path."""
    window.press("Disegni recenti")
    time.sleep(0.2)
    listed = window.do("menu")
    if listed == "closed":
        return None
    if is_closed:
        window.do("closemenu")
        time.sleep(0.2)
    return [line.split("|") for line in listed.split("\n")]


def choose_recent(window, name):
    menu_of(window, is_closed=False)
    answer = window.do("choose", name)
    window.do("closemenu")  # A real click closes it by itself
    time.sleep(0.3)
    return answer


def ui_recent_files(check):
    """The files opened are found again in a menu."""
    files = [write_drawing(f"recente {number}.svg", SMALL_SVG) for number in range(1, 11)]
    folder = lab / "data" / uuid.uuid4().hex[:10]
    window = WindowDriver(data_folder=folder)
    try:
        window.wait_until(lambda s: s["info"] != "" and is_quiet(s), 30, "disegno di prova")
        menu = menu_of(window)
        check(menu is not None, "il menu si apre")
        examples = [line[0] for line in menu or []]
        check.equal(examples[:2], ["Esempi", "Disegno di prova"], "all'inizio solo gli esempi")

        def open_file(path):
            window.do("drop", path)
            window.wait_until(lambda s: s["cards"]["CardDrawing"]["summary"] == path.name and is_quiet(s) and s["info"] != "", 20, path.name)

        for path in files[:3]:
            open_file(path)
        listed = menu_of(window, is_closed=False)
        title = "Aperti di recente"
        check.equal(
            [line[0] for line in listed], [title, "recente 3.svg", "recente 2.svg", "recente 1.svg", "-"] + examples, "dal più recente")
        check.equal(listed[1][1], files[2].parent.name, "accanto c'è la cartella")
        check.equal(listed[1][2], str(files[2]), "e nel suggerimento il percorso intero")
        window.do("rendermenu", str(lab / "render" / "menu_dei_recenti.png"))
        window.do("closemenu")
        check.equal(choose_recent(window, "recente 1.svg"), "ok", "scelta")
        window.wait_until(lambda s: s["cards"]["CardDrawing"]["summary"] == "recente 1.svg" and is_quiet(s), 20, "file riaperto")
        names = [line[0] for line in menu_of(window)]
        check.equal(names[1:4], ["recente 1.svg", "recente 3.svg", "recente 2.svg"], "torna in cima, senza doppioni")

        for path in files[3:]:
            open_file(path)
        names = [line[0] for line in menu_of(window)]
        expected = [f"recente {number}.svg" for number in (10, 9, 8, 7, 6, 5, 4, 1)]
        check.equal(names[1:names.index("-")], expected, "al massimo otto, e quello riaperto conta come nuovo")

        # A file that no longer exists
        files[5].unlink()
        check.equal(choose_recent(window, "recente 6.svg"), "ok", "scelta di un file sparito")
        state = window.wait_until(lambda s: s["message"] != "", 20, "avviso")
        check.note("file sparito:", state["message"])
        check.equal(state["cards"]["CardDrawing"]["summary"], "recente 10.svg", "resta il disegno di prima")
        time.sleep(0.5)
        names = [line[0] for line in menu_of(window)]
        check("recente 6.svg" not in names, "e sparisce dall'elenco")
        check.equal(choose_recent(window, "Disegno di prova"), "ok", "disegno di prova")
        window.wait_until(lambda s: s["cards"]["CardDrawing"]["summary"] == "calibrazione.svg", 20, "disegno di prova aperto")
        names = [line[0] for line in menu_of(window)]
        check.equal(names.count("Disegno di prova"), 1, "il disegno di prova non si ripete")
        check("calibrazione.svg" not in names, "né compare fra i recenti")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")
        window.do("close")
        time.sleep(1)
        window.close()

        window = WindowDriver(data_folder=folder)
        window.wait_until(lambda s: s["info"] != "" and is_quiet(s), 30, "riaperto")
        names = [line[0] for line in menu_of(window)]
        check.equal(names[1:3], ["recente 10.svg", "recente 9.svg"], "l'elenco resta dopo la chiusura")
        check.equal(names.index("-"), 8, "sette file sotto il loro titolo")
    finally:
        window.close()


def ui_small_job(check):
    """The smallest window, with a drawing in progress and the names as long as they can be."""
    path = write_drawing("colori piccola.svg", COLORS_SVG)
    with Bench({"LastFile": str(path)}) as bench:
        window, printer = bench.window, bench.printer
        window.do("open", "CardAdvanced", "yes")
        window.set("TxtDrawSpeed", "300")
        wait_drawn(window)
        window.do("combo", "CmbColor", "Giallo")
        wait_drawn(window)
        get_ready(window, printer, tip=CENTER)
        wait_ready_bar(window, "Disegna su carta")
        window.do("size", 1000, 640)
        time.sleep(0.3)
        check.equal(window.do("texts"), "", "nessun testo tagliato prima del disegno")
        window.render("piccola_pronta")
        start_drawing(window)
        printer.speedup = 1
        window.wait_until(lambda s: s["run"] == "Running" and is_quiet(s) and "ancora" in s["details"], 20, "in corso")
        printer.by_hand("M220 S200")
        wait_speed(window, 200)
        window.press("BtnJobSlower")
        wait_speed(window, 190)
        check.equal(window.do("texts"), "", "nessun testo tagliato durante il disegno")
        window.render("piccola_in_corso")
        height = number_of(window, "JobPanel.ActualHeight")
        check(height <= 60, f"la barra in basso non si allarga: {height:.0f}")
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Paused" and s["activity"] == "null", 30, "pausa")
        check.equal(window.do("texts"), "", "nessun testo tagliato in pausa")
        window.render("piccola_in_pausa")
        for name in ("BtnPause", "BtnCancel", "BtnJobHeavier", "BtnJobLighter", "BtnJobFaster", "BtnJobSlower"):
            check.equal(window.do("enabled", name), "True", f"{name} si può premere")
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Running" and s["activity"] == "null", 20, "ripresa")
        printer.speedup = 200
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        window.do("open", "CardPen", "yes")
        time.sleep(0.3)
        check.equal(window.do("texts"), "", "nessun testo tagliato nella scheda della penna")
        window.render("piccola_penna")
        check_health(check, bench, window)


CUSTOM_BLOCK_SENSORLESS = simulator.SENSORLESS.replace(
    """    PRES_CHECK
    G4 P1000
    _HOME_Z
    BED_MESH_PROFILE LOAD="default"
""",
    """    MIA_SONDA
    G4 P500
    BED_MESH_PROFILE LOAD="casa"
""")


def restore_printing(window):
    """Preme «Ripristina stampa 3D», conferma e aspetta l'esito. Restituisce lo stato e i secondi passati."""
    window.do("open", "CardPrinter", "yes")
    window.wait_until(lambda s: "BtnRestorePrinting" in s["usable"], 30, "pulsante Ripristina stampa 3D")
    if window.state()["message"]:
        window.press("BtnCloseMessage")
        window.wait_until(lambda s: not s["message"], 5, "messaggio di prima chiuso")
    window.press("BtnRestorePrinting")
    window.wait_until(lambda s: s["question"], 5, "domanda di ripristino")
    begin = time.monotonic()
    window.press("BtnConfirm")
    state = window.wait_until(lambda s: s["message"] and is_quiet(s), 80, "esito del ripristino")
    return state, time.monotonic() - begin


def ui_restore_custom(check):
    """Una Home Z personalizzata torna com'era, e il programma lo riconosce."""
    options = {"sensorless": CUSTOM_BLOCK_SENSORLESS}
    with lab_window(speedup=200, printer_options=options) as (window, printer, server):
        original = dict(printer.config)
        check(b"MIA_SONDA" in original["sensorless.cfg"], "la stampante di prova ha una Home Z personalizzata")
        window.wait_until(lambda s: s["mode"] == "Personalizzata", 20, "configurazione personalizzata")

        # Mai preparata per la penna: non c'è niente da rimettere
        state, seconds = restore_printing(window)
        check.note("mai preparata:", state["message"], f"({seconds:.1f} s)")
        check(seconds < 20, f"risposta senza aspettare 45 s ({seconds:.1f} s)")
        check("NON eseguire" not in state["message"], "nessun falso allarme se non c'era niente da rimettere")
        check.contains(state["message"], "già in modalità stampa 3D", "dice che non c'era niente da rimettere")
        check.equal(printer.config["sensorless.cfg"], original["sensorless.cfg"], "sensorless.cfg non toccato")

        # Preparata e poi rimessa com'era
        prepare_plotter(window)
        check(printer.config["sensorless.cfg"] != original["sensorless.cfg"], "Home Z della penna scritta")
        state, seconds = restore_printing(window)
        window.render("ripristino_personalizzata")
        check.note("preparata e ripristinata:", state["message"], f"({seconds:.1f} s)")
        check(seconds < 30, f"conferma appena la stampante è pronta ({seconds:.1f} s)")
        check("NON eseguire" not in state["message"], "nessun falso allarme dopo il ripristino")
        check.contains(state["message"], "Home Z personalizzata", "dice che è tornata la Home Z personalizzata")
        check.equal(state["mode"], "Personalizzata", "modalità mostrata")
        check.equal(printer.config["sensorless.cfg"], original["sensorless.cfg"], "sensorless.cfg com'era")
        check.equal(printer.config["printer.cfg"], original["printer.cfg"], "printer.cfg com'era")
        check.equal(bad_events(printer), [], "nessun evento pericoloso")


HEAVY_STROKES = 30000
HEAVIEST_STROKES = 90000 # Saving them takes longer than the time after which the window says it


def ui_slow_work_text(check):
    """What takes long says so, and then stops saying it, even when there is no printer to be read."""
    heavy = write_drawing("pesantissimo.svg", make_big_svg(HEAVIEST_STROKES))
    light = write_drawing("leggero.svg", SMALL_SVG)
    with lab_window({"PrinterAddress": "192.168.1"}, is_ready=False) as (window, printer, server):
        window.wait_until(lambda s: "tratti" in s["info"], 15, "disegno di prova")
        check.equal(window.do("eval", "_session.Address"), "null", "non c'è una stampante da leggere")
        state = open_and_wait(window, heavy)
        check.note("disegno pesante:", state["info"])

        window.do("open", "CardDraw", "yes")
        target = lab / "data" / "disegni" / "pesante uscita.gcode"
        target.unlink(missing_ok=True)
        window.do("nextpath", target)
        begin = time.time()
        window.press("BtnSave")
        said = window.wait_until(lambda s: "Preparazione" in s["info"] or "Salvato" in (s["message"] or ""), 10, "salvataggio")
        check.contains(said["info"], "Preparazione", "mentre salva lo dice")
        window.wait_until(lambda s: "Salvato" in (s["message"] or ""), 60, "salvato")
        check.note(f"salvataggio in {time.time() - begin:.1f} s, {target.stat().st_size / 1e6:.1f} MB")
        time.sleep(1)
        check.equal(window.state()["info"], state["info"], "finito il salvataggio la scritta va via")
        window.render("salvato_un_disegno_pesante")

        # Another file chosen while the heavy one is still being read: the last one wins
        window.do("drop", heavy)
        time.sleep(0.35)
        window.do("drop", light)
        window.wait_until(lambda s: "1 tratto" in s["info"], 60, "il file scelto per ultimo")
        time.sleep(4)
        check.contains(window.state()["info"], "1 tratto", "arrivato in ritardo, il primo non lascia la scritta accesa")
        check.equal(window.do("eval", "_slowWorks"), "0", "nessun lavoro in corso")
        target.unlink(missing_ok=True)


def ui_save_twice(check):
    """Asked twice while the drawing is being prepared, the name of the file is asked for only once."""
    heavy = write_drawing("pesante.svg", make_big_svg(HEAVY_STROKES))
    light = write_drawing("leggero.svg", SMALL_SVG)
    with lab_window({"PrinterAddress": "192.168.1"}, is_ready=False) as (window, printer, server):
        window.wait_until(lambda s: "tratti" in s["info"], 15, "disegno di prova")
        before = open_and_wait(window, heavy)
        target = lab / "data" / "disegni" / "salvato due volte.gcode"
        target.unlink(missing_ok=True)
        window.do("open", "CardDraw", "yes")
        window.do("hold", 1500)
        window.do("dialogs")
        window.do("open", "CardDrawing", "yes")
        window.do("slider", "SliderSize", 90)
        check.equal(window.do("eval", "_isPreparing"), "True", "il disegno si sta ancora preparando")
        window.do("open", "CardDraw", "yes")
        window.do("nextpath", target)
        window.press("BtnSave")
        window.press("BtnSave")
        window.do("key", "", "S")
        window.wait_until(lambda s: "Salvato" in (s["message"] or ""), 60, "salvato")
        time.sleep(2.5)
        dialogs = window.do("dialogs").splitlines()
        check.note("finestre aperte:", dialogs)
        check.equal(len(dialogs), 1, "il nome del file si chiede una volta sola")
        check(all(line.startswith("1|") for line in dialogs), "mai una finestra dentro l'altra")
        check.contains(window.state()["message"], "Salvato", "il messaggio resta quello del salvataggio")
        check(window.state()["info"] != before["info"], "il disegno è quello nuovo")

        # Another file is chosen while the user is thinking about the name: what is saved is what he asked to save
        window.do("hold", 6000)
        first = target.read_text(encoding="utf-8")
        target.unlink()
        window.do("nextpath", target)
        window.do("open", "CardDrawing", "yes")
        window.do("slider", "SliderSize", 80)
        window.do("slider", "SliderSize", 90)
        window.do("open", "CardDraw", "yes")
        window.press("BtnSave")
        end = time.time() + 30
        while window.do("dialogs") == "" and time.time() < end:
            time.sleep(0.05)
        window.do("drop", light)
        window.wait_until(lambda s: "1 tratto" in s["info"], 30, "file nuovo")
        window.wait_until(lambda s: "Salvato" in (s["message"] or "") and target.exists(), 60, "salvato")
        time.sleep(1)
        check(target.read_text(encoding="utf-8") == first, "il file è quello del disegno che si stava salvando")
        window.do("dialogs")

        # And afterwards it can be done again
        window.do("hold", 0)
        window.press("BtnSave")
        check.contains(window.do("dialogs"), "leggero.gcode", "poi si può salvare di nuovo")
        target.unlink(missing_ok=True)


def ui_short_axis(check):
    """The bed written in the settings is deeper than what the printer can reach: only the last move would go out of it."""
    with open_lines("asse corto.svg", size=(260.0, 235.0, 250.0)) as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))

        # The file to be started by hand
        target = lab / "data" / "disegni" / "asse corto.gcode"
        target.unlink(missing_ok=True)
        window.do("open", "CardDraw", "yes")
        window.do("nextpath", target)
        window.press("BtnSave")
        window.wait_until(lambda s: "Salvato" in (s["message"] or ""), 30, "file salvato")
        depths = [float(found) for found in re.findall(r"^G1 X[-\d.]+ Y([-\d.]+)", target.read_text(encoding="utf-8"), re.M)]
        check(max(depths) <= 235, f"il file salvato resta nei limiti della stampante: Y arriva a {max(depths)}")
        check.equal(depths[-1], 235.0, "e finisce il più lontano possibile")
        target.unlink(missing_ok=True)

        # The outline is the shortest job: it ends in the same place. Slowly at first, or it is over before it is seen running
        printer.speedup = 20
        window.press("BtnOutline")
        window.wait_until(lambda s: s["run"] == "Running", 20, "contorno partito")
        printer.speedup = 200
        state = window.wait_until(lambda s: s["run"] not in ("Running", "null", "") and is_quiet(s), 60, "contorno finito")
        check.equal(state["run"], "Completed", "il contorno finisce")
        check.equal(round(printer.position[1], 2), 235.0, "la penna è parcheggiata al limite")

        # The drawing, with the program closed and opened again half way: the file is written again and has to be the same
        wait_ready_bar(window, "Disegna su carta")
        start = len(printer.ink)
        start_drawing(window)
        draw_until(window, printer, 10, 4)
        bench.leave()
        window = bench.open()
        window.wait_until(lambda s: s["title"] == "Disegno in corso", 25, "disegno ritrovato")
        printer.speedup = 200
        state = window.wait_until(lambda s: s["run"] not in ("Running", "null", "") and is_quiet(s), 60, "disegno finito")
        check.note("messaggio finale:", state["message"])
        check.equal(state["run"], "Completed", "il disegno risulta completato")
        check.equal(count_missing(printer, points, start), 0, "tutte le linee sono sul foglio")
        check.equal(printer.filament_sensor_enabled, True, "il sensore del filamento è di nuovo acceso")
        check.equal(round(printer.position[1], 2), 235.0, "la penna è parcheggiata al limite")
        window.render("parcheggio_oltre_i_limiti")
        check_health(check, bench, window)


def ui_end_announced(check):
    """A job can end before the program has finished starting it: its end has to be told all the same, and to stay there."""
    with open_lines("fine annunciata.svg") as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        gaps = []
        for turn in range(6):
            window.do("open", "CardDraw", "yes")
            previous = window.state()["message"]
            printer.speedup = 200
            begin = time.time()
            window.press("BtnOutline" if turn % 2 == 0 else "BtnDryRun")
            seen = []
            while time.time() - begin < 25:
                state = window.state()
                step = (state["run"], state["activity"] != "null", state["preparing"].lower() == "true", state["message"] != "")
                if not seen or seen[-1][1] != step:
                    seen.append((time.time() - begin, step))
                if step == ("Completed", False, False, True) and time.time() - begin > 1:
                    break
            time.sleep(1.0)
            state = window.state()
            check.contains(state["message"], "finito", f"giro {turn + 1}: la fine è annunciata")
            quiet = [moment for moment, step in seen if step[0] == "Completed" and not step[1] and not step[3]]
            told = [moment for moment, step in seen if step[0] == "Completed" and not step[1] and step[3]]
            if quiet and told:
                gaps.append(1000 * (told[-1] - quiet[-1]))
            check.note(f"giro {turn + 1}:", " → ".join(f"{moment:.2f}s {step}" for moment, step in seen))
        check.note("attimi con il lavoro finito e il messaggio non ancora scritto (ms):", [round(gap) for gap in gaps])
        check(all(gap < 500 for gap in gaps), "il messaggio arriva subito")
        check_health(check, bench, window)


def ui_adjusted_pause_reopened(check):
    """The height is corrected during a pause, and the program is closed before going on: the correction has to stay."""
    with open_lines("altezza in pausa.svg") as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        printer.speedup = 4
        start_drawing(window)
        draw_until(window, printer, 10, 4)
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Paused" and is_quiet(s), 20, "pausa")
        for _ in range(2):
            window.press("BtnJobHeavier")
            window.wait_until(is_quiet, 20, "regolazione in pausa")
        check.equal(window.do("get", "TxtAdjustment"), "0,10 mm più in basso", "correzione fatta in pausa")
        bench.leave()
        bench.age(600)

        window = bench.open()
        window.wait_until(lambda s: s["title"] == "Disegno in pausa", 25, "ritrovato in pausa")
        check.equal(window.do("get", "TxtAdjustment"), "0,10 mm più in basso", "correzione ritrovata")
        check.equal(window.do("enabled", "BtnJobHeavier"), "True", "si regola ancora, anche se la pausa è di prima")
        window.press("BtnJobHeavier")
        window.wait_until(is_quiet, 20, "un'altra regolazione nella stessa pausa")
        check.equal(window.do("get", "TxtAdjustment"), "0,15 mm più in basso", "le correzioni si sommano")
        check(printer.height > 5, f"in pausa la penna resta sollevata: {printer.height}")

        before = len(printer.ink)
        printer.speedup = 4
        window.press("BtnPause")
        state = window.wait_until(lambda s: s["run"] == "Running" and s["activity"] == "null", 20, "ripresa")
        check.equal(state["message"], "", "nessun avviso alla ripresa")
        check.equal(window.do("get", "TxtAdjustment"), "0,15 mm più in basso", "la correzione resta dopo la ripresa")
        check.equal(window.do("enabled", "BtnJobLighter"), "True", "e si può ancora regolare mentre disegna")
        printer.speedup = 200
        state = window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        heights = {round(height, 2) for _, _, height, is_job in printer.ink[before:] if is_job}
        check(bool(heights) and all(abs(height + 0.15) < 0.02 for height in heights), f"la penna scende dove è stato chiesto: {heights}")
        check.contains(state["message"], "Disegno completato", "messaggio finale")
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        check(state["cards"]["CardPen"]["done"], "il contatto è ancora registrato")
        check_health(check, bench, window)


def ui_pause_from_printer(check):
    """A pause asked on the screen of the printer: its macros go back to the height of before and heat the nozzle."""
    with open_lines("pausa dalla stampante.svg") as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        printer.speedup = 4
        start_drawing(window)
        draw_until(window, printer, 10, 4)
        window.press("BtnJobHeavier")
        window.wait_until(lambda s: s["activity"] == "null", 20, "regolazione")
        printer.by_hand("PAUSE")
        state = window.wait_until(lambda s: s["title"] == "Disegno in pausa", 20, "pausa vista dal programma")
        check.equal(state["run"], "Paused", "il disegno è in pausa")
        check.equal(window.do("enabled", "BtnJobHeavier"), "False", "in questa pausa l'altezza non si regola")
        check.contains(window.do("tooltip", "BtnJobHeavier"), "la pausa è stata chiesta alla stampante", "e dice perché")
        check.equal(window.do("enabled", "BtnPause"), "True", "ma si può riprendere")
        window.render("pausa_dalla_stampante")

        before = len(printer.ink)
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Running" and s["activity"] == "null", 20, "ripresa")
        check.equal(printer.extruder_target, 0, "l'ugello acceso dalle macro viene spento")
        check.equal(window.do("get", "TxtAdjustment"), "0,05 mm più in basso", "la correzione di prima della pausa resta")
        check.equal(window.do("enabled", "BtnJobLighter"), "True", "e si può di nuovo regolare")
        printer.speedup = 200
        state = window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        heights = {round(height, 2) for _, _, height, is_job in printer.ink[before:] if is_job}
        check(bool(heights) and all(abs(height + 0.05) < 0.02 for height in heights), f"altezza dopo la ripresa: {heights}")
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        check.note("eventi delle macro della stampante:", printer.events[-4:])
