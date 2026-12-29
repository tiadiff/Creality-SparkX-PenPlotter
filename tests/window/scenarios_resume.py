"""Scenarios of the drawing remembered after the program has been closed, and of the drawing gone on with from a point."""

import math
import re
import time
import uuid

from laboratory import (
    bad_events, get_ready, home, is_quiet, lab, lab_window, make_printer, start_drawing, touch, WindowDriver,
)
from scenarios_basic import (
    check_segments, COLORS_SVG, distance_to_ink, drawn_so_far, drawn_strokes, expected_point, ink_after, make_big_svg,
    number_of, STAR_SVG, swap_pen, wait_drawn, wait_question, wait_ready_bar, write_drawing,
)

CENTER = (130.0, 130.0)  # Of the bed, where the program expects the center of the sheet

FRAME = [((10, 10), (190, 10)), ((190, 10), (190, 140)), ((190, 140), (10, 140)), ((10, 140), (10, 10))]
LINES = [((20, 20 + 8 * row), (180, 20 + 8 * row)) for row in range(15)]

LINES_SVG = (
    '<svg xmlns="http://www.w3.org/2000/svg" width="200" height="150" viewBox="0 0 200 150">'
    '<g fill="none" stroke="#000000" stroke-width="0.5"><rect x="10" y="10" width="180" height="130"/>'
    + "".join(f'<path d="M{x1} {y1} L{x2} {y2}"/>' for (x1, y1), (x2, y2) in LINES)
    + "</g></svg>")


class Bench:
    """A printer that stays on while the program is closed and opened again."""

    def __init__(self, preferences=None, speedup=200, is_ready=True, **printer_options):
        self.folder = lab / "data" / uuid.uuid4().hex[:10]
        self.printer, self.server, self.address = make_printer(speedup, **printer_options)
        self.window = None
        self.open(preferences, is_ready)

    def __enter__(self):
        return self

    def __exit__(self, *problem):
        if self.window is not None:
            self.window.close()
        self.server.close()

    def open(self, preferences=None, is_ready=True):
        self.window = WindowDriver(data_folder=self.folder, printer=self.address, preferences=preferences)
        if is_ready:
            self.window.wait_until(lambda s: s["link"] == "Ready" and s["mode"] != "", 30, "collegamento")
        return self.window

    def leave(self):
        """The user closes the program. Returns the question asked, empty when there is none."""
        question = ""
        try:
            self.window.do("close")
            time.sleep(0.4)
            question = self.window.state()["questionText"]
            if question:
                self.window.press("BtnConfirm")
        except (EOFError, OSError):
            pass
        if self.window.process.wait(15) is None:
            raise TimeoutError("il programma non si chiude")
        self.window.close()
        return question

    def crash(self):
        """The computer goes off."""
        self.window.process.kill()
        self.window.process.wait(10)
        self.window.close()

    def file(self, name):
        return self.folder / "SparkXPenPlotter" / name

    def age(self, seconds):
        """As if the program had been closed for longer."""
        import datetime

        def shift(found):
            day, fraction = found.group(1), found.group(2)
            moment = datetime.datetime.strptime(day, "%Y-%m-%dT%H:%M:%S") - datetime.timedelta(seconds=seconds)
            return moment.strftime("%Y-%m-%dT%H:%M:%S") + fraction

        for name in ("sheet.json", "progress.json"):
            path = self.file(name)
            if not path.exists():
                continue
            content = path.read_text(encoding="utf-8")
            # Not the time of the drawing file: that one does not change
            content = re.sub(r"(?<!\"FileTime\":\")(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)((?:\.\d+)?Z)", shift, content)
            path.write_text(content, encoding="utf-8")


def find_place(window):
    """Where a point of the file has to be on the bed. The frame is the outline of the whole drawing."""
    left = number_of(window, "Drawing.MinX")
    top = number_of(window, "Drawing.MaxY")
    scale = number_of(window, "Drawing.Scale")
    return lambda x, y: (left + (x - 10) * scale, top - (y - 10) * scale)


def points_along(lines, place, step=1.5):
    points = []
    for (x1, y1), (x2, y2) in lines:
        count = max(2, int(math.dist((x1, y1), (x2, y2)) / step))
        points += [place(x1 + (x2 - x1) * i / count, y1 + (y2 - y1) * i / count) for i in range(count + 1)]
    return points


def count_missing(printer, points, start=0, tolerance=0.08):
    """How many points have no ink."""
    segments = [(begin, end) for begin, end, height, is_job in printer.ink[start:] if is_job]
    if not segments:
        return len(points)
    return sum(distance > tolerance for distance in distance_to_ink(segments, points))


def length_of(printer, start=0):
    return sum(math.dist(begin[:2], end[:2]) for begin, end, height, is_job in printer.ink[start:] if is_job)


def draw_until(window, printer, percent, speedup, timeout=60):
    """Goes on drawing up to a certain point."""
    printer.speedup = speedup
    return window.wait_until(
        lambda s: s["run"] == "Running" and (s["progress"] or 0) >= percent, timeout, f"disegno al {percent}%")


def open_lines(name="righe.svg", **options):
    path = write_drawing(name, LINES_SVG)
    return Bench({"LastFile": str(path)}, **options)


def check_health(check, bench, window):
    check.equal(bad_events(bench.printer), [], "nessun evento pericoloso")
    check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")


def ui_reopen_during_job(check):
    """The program is closed twice in the middle of a drawing, that goes on."""
    with open_lines() as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        printer.speedup = 4
        start_drawing(window)
        state = draw_until(window, printer, 10, 4)
        sheet = bench.file("sheet.json")
        check(sheet.exists(), "il foglio è scritto sul disco appena il disegno parte")
        before = state["progress"]
        question = bench.leave()
        check.note("domanda di chiusura:", question)
        check.equal(printer.state, "printing", "la stampante continua da sola")

        bench.age(600)
        window = bench.open()
        state = window.wait_until(lambda s: s["title"] == "Disegno in corso", 25, "disegno ritrovato")
        check.contains(state["details"], "Tratto ", "dice a che tratto è")
        check.contains(state["details"], "· ancora ", "e quanto manca")
        check(state["progress"] >= before, f"non torna indietro: {before} -> {state['progress']}")
        window.wait_until(lambda s: drawn_so_far(window) > (0, 0), 10, "l'inchiostro già fatto si vede")
        check.equal(state["message"], "", "nessun avviso: va tutto bene")
        window.render("riaperto_durante_il_disegno")

        window.press("BtnPause")
        state = window.wait_until(lambda s: s["run"] == "Paused" and s["activity"] == "null", 20, "pausa")
        check.equal(state["title"], "Disegno in pausa", "titolo in pausa")
        check(abs(printer.height - 10) < 0.5, f"la penna è sollevata: {printer.height}")
        bench.leave()
        bench.age(3600)
        window = bench.open()
        state = window.wait_until(lambda s: s["title"] == "Disegno in pausa", 25, "ritrovato in pausa")
        check.equal(window.do("get", "BtnPause"), "Riprendi", "si può riprendere")
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Running" and s["activity"] == "null", 20, "ripresa")
        printer.speedup = 200
        state = window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        check.contains(state["message"], "Disegno completato", "messaggio finale")
        check.equal(state["cards"]["CardDraw"]["summary"], "Completato", "scheda alla fine")
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        time.sleep(0.6)
        check(not sheet.exists(), "a disegno finito non c'è più niente da ricordare")
        check_health(check, bench, window)


def ui_completed_while_closed(check):
    """The drawing ends while the program is closed."""
    with open_lines() as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        start_drawing(window)
        draw_until(window, printer, 10, 6)
        bench.leave()
        printer.speedup = 200
        printer.wait_job(60)
        bench.age(1800)
        window = bench.open()
        state = window.wait_until(lambda s: s["message"] != "" and is_quiet(s), 25, "com'è finito")
        check.equal(state["run"], "Completed", "si sa che è finito")
        check.contains(state["message"], "Disegno completato", "lo dice")
        check.equal(state["cards"]["CardDraw"]["summary"], "Completato", "scheda del disegno")
        check.equal(window.do("visible", "ResumePanel"), "False", "niente da riprendere")
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        window.render("completato_mentre_era_chiuso")
        bench.leave()
        window = bench.open()
        time.sleep(1.5)
        state = window.state()
        check.equal(state["message"], "", "alla riapertura successiva non lo ripete")
        check.equal(state["cards"]["CardDraw"]["done"], False, "è un foglio nuovo")
        check_health(check, bench, window)


def ui_forgotten_while_closed(check):
    """The printer is switched off and on while the program is closed: nobody knows how far it had got."""
    with open_lines() as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        start_drawing(window)
        draw_until(window, printer, 35, 6)
        bench.leave()
        printer.speedup = 200
        printer.restart()
        time.sleep(1.5)
        bench.age(7200)
        window = bench.open()
        state = window.wait_until(
            lambda s: s["run"] == "Cancelled" and is_quiet(s) and not s["title"].startswith("Preparazione"), 25, "fine sconosciuta")
        check.equal(window.eval("_session.Run.IsEndUnknown"), "True", "la fine non è conosciuta")
        check.equal(state["title"], "Azzera gli assi", "prima cosa da fare")
        check.contains(state["details"], "Per riprendere il disegno lascia il foglio dov'è.", "avverte di non togliere il foglio")
        check.equal(state["cards"]["CardDraw"]["summary"], "Da controllare", "scheda del disegno")
        window.do("open", "CardDraw", "yes")
        check.contains(window.do("get", "TxtResumeHint"), "La stampante non ricorda com'è finito", "spiega")
        check.contains(window.do("get", "BtnResumeDrawing"), "Riprendi dal tratto", "si può riprendere")
        check.equal(window.do("get", "BtnForgetDrawing"), "È completo", "oppure dire che è completo")
        window.render("fine_sconosciuta")
        check.note(state["message"], "| azione:", state["messageAction"])
        home(window)
        touch(window, printer, place="RdoTouchAnywhere")
        state = wait_ready_bar(window, "Riprendi disegno")
        check.equal(state["title"], "Com'è finito il disegno?", "lo chiede all'utente")
        window.render("fine_sconosciuta_pronta")
        window.press("BtnForgetDrawing")
        state = wait_ready_bar(window, "Disegna su carta")
        check.equal(state["run"], "Completed", "completo")
        check.equal(state["cards"]["CardDraw"]["summary"], "Completato", "scheda dopo")
        check.equal(state["message"], "", "l'avviso sparisce")
        check.equal(window.do("visible", "ResumePanel"), "False", "niente da riprendere")
        time.sleep(0.6)
        check(not bench.file("sheet.json").exists(), "niente da ricordare")
        check_health(check, bench, window)


def ui_power_loss(check):
    """Everything goes off in the middle of a drawing: first the computer, then the printer. The drawing is finished anyway."""
    with open_lines() as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        start_drawing(window)
        draw_until(window, printer, 25, 6)
        time.sleep(6)
        bench.crash()
        window = bench.open()
        state = window.wait_until(lambda s: s["title"] == "Disegno in corso", 25, "ritrovato")
        draw_until(window, printer, 50, 6)
        printer.speedup = 1
        time.sleep(6)
        done = length_of(printer)
        printer.speedup = 200
        printer.restart(off_seconds=1.0, start_seconds=1.0)
        state = window.wait_until(
            lambda s: s["run"] in ("Cancelled", "Failed") and s["link"] == "Ready" and is_quiet(s), 40, "stampante riavviata")
        check.note("dopo il riavvio:", state["run"], "|", state["title"], "|", state["message"])
        check.equal(state["title"], "Azzera gli assi", "prima cosa da fare")
        check.contains(state["details"], "lascia il foglio dov'è", "avverte di non togliere il foglio")
        window.render("dopo_la_corrente")
        home(window)
        touch(window, printer, place="RdoTouchAnywhere")
        state = wait_ready_bar(window, "Riprendi disegno")
        check.equal(state["title"], "Disegno interrotto", "titolo")
        check.contains(state["details"], "riprende dal tratto", "dice da dove")
        window.render("riprendi_disegno")
        start = len(printer.ink)
        window.press("BtnMain")
        state = wait_question(window)
        check.equal(state["question"], "Riprendere il disegno?", "domanda")
        window.render("domanda_di_ripresa")
        window.press("BtnConfirm")
        state = window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        check.contains(state["message"], "Disegno completato", "messaggio finale")
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        total = sum(math.dist(*line) for line in FRAME + LINES) * number_of(window, "Drawing.Scale")
        repeated = done + length_of(printer, start) - total
        check(0 <= repeated < 0.15 * total, f"ripassa solo un pezzetto: {repeated:.0f} mm su {total:.0f}")
        check_health(check, bench, window)


def ui_klipper_stops(check):
    """The firmware of the printer stops while it is drawing, with the program open."""
    with open_lines() as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        start_drawing(window)
        draw_until(window, printer, 40, 6)
        printer.speedup = 1
        time.sleep(4)
        printer.shutdown("Timer too close")
        state = window.wait_until(lambda s: s["run"] == "Failed" and s["title"] == "La stampante è ferma", 20, "ferma")
        check.contains(state["details"], "Timer too close", "dice perché")
        check.equal(state["main"], "Riavvia Klipper", "e come ripartire")
        window.render("klipper_fermo")
        printer.speedup = 200
        window.press("BtnMain")
        time.sleep(0.3)
        if window.state()["question"]:
            window.press("BtnConfirm")
        state = window.wait_until(lambda s: s["link"] == "Ready" and s["title"] == "Azzera gli assi" and is_quiet(s), 40, "ripartita")
        check.contains(state["details"], "lascia il foglio dov'è", "avverte di non togliere il foglio")
        bench.leave()
        window = bench.open()
        state = window.wait_until(lambda s: s["title"] == "Azzera gli assi" and is_quiet(s), 25, "riaperto")
        check.contains(state["details"], "lascia il foglio dov'è", "lo ricorda anche dopo la riapertura")
        home(window)
        touch(window, printer, place="RdoTouchAnywhere")
        wait_ready_bar(window, "Riprendi disegno")
        start_drawing(window)
        window.wait_until(lambda s: s["run"] == "Completed" and is_quiet(s), 60, "completato")
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        check_health(check, bench, window)


def wait_completed(window, printer, start, timeout=60):
    """Waits for the end of the drawing that has begun after that much ink."""
    return window.wait_until(
        lambda s: len(printer.ink) > start and printer.state != "printing" and s["run"] == "Completed" and is_quiet(s),
        timeout, "disegno completato")


def stop_drawing(window, printer):
    """The user stops the drawing."""
    window.press("BtnCancel")
    wait_question(window)
    window.press("BtnConfirm")
    state = window.wait_until(lambda s: s["run"] == "Cancelled" and is_quiet(s), 40, "interrotto")
    printer.speedup = 200
    return state


def find_differences(tail, whole, tolerance=0.06):
    """What is wrong in the last part of a drawing made from a point. The first line may begin from inside."""
    expected = whole[len(whole) - len(tail):]
    wrong = [
        (line, other) for line, other in zip(tail[1:], expected[1:])
        if math.dist(line[0], other[0]) > tolerance or math.dist(line[1], other[1]) > tolerance]
    if math.dist(tail[0][1], expected[0][1]) > tolerance or distance_to_ink([expected[0]], [tail[0][0]])[0] > tolerance:
        wrong.insert(0, (tail[0], expected[0]))
    return wrong


def ui_draw_from_here(check):
    """Only what comes after the point chosen on the simulation is drawn."""
    with open_lines() as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        wait_ready_bar(window, "Disegna su carta")
        check.equal(window.do("enabled", "BtnDrawFromHere"), "False", "senza un punto scelto è spento")
        check.contains(window.do("tooltip", "BtnDrawFromHere"), "Porta il cursore", "e spiega cosa fare")
        start_drawing(window)
        wait_completed(window, printer, 0)
        whole = ink_after(printer, 0)
        check.equal(len(whole), 19, "quindici righe e quattro lati")

        total = number_of(window, "_plan.Seconds")
        start = len(printer.ink)
        window.do("slider", "SliderSimulation", total / 2)
        check.equal(window.do("enabled", "BtnDrawFromHere"), "True", "con un punto scelto si può premere")
        window.render("disegna_da_qui")
        window.press("BtnDrawFromHere")
        state = wait_question(window)
        check.equal(state["question"], "Disegnare da qui?", "domanda")
        check.contains(state["questionText"], "Quello che viene prima non sarà disegnato.", "dice cosa manca")
        found = re.search(r"comincia dal tratto (\d+) di 16", state["questionText"])
        check(found is not None, "dice da dove: " + state["questionText"])
        window.render("domanda_da_qui")
        window.press("BtnDecline")
        window.wait_until(lambda s: s["question"] == "" and is_quiet(s), 10, "domanda chiusa")
        check(abs(number_of(window, "_simulatedSeconds") - total / 2) < 0.01, "con Annulla il cursore resta dov'è")
        check.equal(len(printer.ink), start, "e non si disegna niente")

        window.press("BtnDrawFromHere")
        wait_question(window)
        window.press("BtnConfirm")
        state = wait_completed(window, printer, start)
        tail = ink_after(printer, start)
        check.equal(len(tail), 19 - (int(found.group(1)) - 1), "quante linee mancavano")
        check.equal(find_differences(tail, whole), [], "le ultime linee, nello stesso ordine e al loro posto")
        check.contains(state["message"], "Disegno completato", "messaggio finale")
        check.equal(window.do("visible", "ResumePanel"), "False", "niente da riprendere")

        # A drawing left half way, gone on with from further ahead
        start_drawing(window)
        draw_until(window, printer, 30, 6)
        stop_drawing(window, printer)
        window.do("slider", "SliderSimulation", total * 0.7)
        start = len(printer.ink)
        window.press("BtnDrawFromHere")
        state = wait_question(window)
        check("non si potrà più continuare" not in state["questionText"], "è lo stesso disegno: " + state["questionText"])
        check.contains(state["questionText"], "Il foglio deve essere rimasto dov'era", "il foglio non si muove")
        window.press("BtnConfirm")
        wait_completed(window, printer, start)
        check.equal(find_differences(ink_after(printer, start), whole), [], "solo la coda scelta")
        check.equal(window.do("visible", "ResumePanel"), "False", "dopo non resta niente a metà")
        check_health(check, bench, window)


def ui_color_from_here(check):
    """The end of a color already made is made again: the other colors are still on the sheet."""
    path = write_drawing("colori da qui.svg", COLORS_SVG)
    with Bench({"LastFile": str(path)}) as bench:
        window, printer = bench.window, bench.printer
        wait_drawn(window)
        window.do("combo", "CmbColor", "Giallo")
        wait_drawn(window)
        get_ready(window, printer, tip=CENTER)
        wait_ready_bar(window, "Disegna su carta")
        start_drawing(window)
        wait_ready_bar(window, "Cambia penna", 60)
        whole = ink_after(printer, 0)
        start = len(printer.ink)
        window.do("slider", "SliderSimulation", number_of(window, "_plan.Seconds") * 0.6)
        window.press("BtnDrawFromHere")
        state = wait_question(window)
        check.equal(state["question"], "Disegnare da qui?", "domanda")
        check.contains(state["questionText"], "Il foglio deve essere rimasto dov'era", "il foglio è lo stesso")
        window.press("BtnConfirm")
        wait_completed(window, printer, start)
        tail = ink_after(printer, start)
        check(0 < len(tail) < 4, f"solo la fine del giallo: {len(tail)} lati")
        check.equal(find_differences(tail, whole), [], "al loro posto")
        state = wait_ready_bar(window, "Cambia penna")
        check.equal(window.eval("_sheet.Count"), "1", "sul foglio c'è sempre solo il giallo")
        check.equal(state["title"], "Colore completato", "titolo")
        check.contains(state["details"], "prossimo colore: rosso", "si va avanti con il rosso")
        check_health(check, bench, window)


def ui_forget_drawing(check):
    """The user does not want to finish the drawing he has stopped."""
    with open_lines() as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        start_drawing(window)
        draw_until(window, printer, 30, 6)
        stop_drawing(window, printer)
        sheet = bench.file("sheet.json")
        window.do("open", "CardDraw", "yes")
        check.equal(window.do("get", "BtnForgetDrawing"), "Non serve più", "pulsante")
        window.press("BtnForgetDrawing")
        state = wait_question(window)
        check.equal(state["question"], "Rinunciare a finirlo?", "domanda")
        window.render("rinuncia")
        window.press("BtnDecline")
        window.wait_until(lambda s: s["question"] == "", 10, "domanda chiusa")
        check.equal(window.do("visible", "ResumePanel"), "True", "con Annulla si può ancora riprendere")
        time.sleep(0.6)
        check(sheet.exists(), "e resta ricordato")
        window.press("BtnForgetDrawing")
        wait_question(window)
        window.press("BtnConfirm")
        window.wait_until(lambda s: "interrotto" not in s["title"].lower() and is_quiet(s), 10, "la guida non ne parla più")
        check.equal(window.do("visible", "ResumePanel"), "False", "non c'è più niente da riprendere")
        state = wait_ready_bar(window, "Disegna su carta")
        check.note("dopo la rinuncia:", state["title"], "|", state["details"])
        time.sleep(0.6)
        check(not sheet.exists(), "niente da ricordare")
        bench.leave()
        window = bench.open()
        time.sleep(1.5)
        check.equal(window.do("visible", "ResumePanel"), "False", "neanche dopo la riapertura")
        check.equal(window.state()["message"], "", "nessun avviso")
        check_health(check, bench, window)


def ui_colors_after_closing(check):
    """The colors already on the sheet are found again, both when the program is closed and when it crashes."""
    path = write_drawing("colori ritrovati.svg", COLORS_SVG)
    with Bench({"LastFile": str(path)}) as bench:
        window, printer = bench.window, bench.printer
        wait_drawn(window)
        window.do("combo", "CmbColor", "Giallo")
        wait_drawn(window)
        get_ready(window, printer, tip=CENTER)
        wait_ready_bar(window, "Disegna su carta")
        start_drawing(window)
        wait_ready_bar(window, "Cambia penna", 60)
        check.note("domanda di chiusura:", bench.leave() or "nessuna")
        bench.age(3600)
        window = bench.open()
        state = window.wait_until(lambda s: s["title"] == "Colore completato" and is_quiet(s), 25, "giallo ritrovato")
        check.contains(state["details"], "prossimo colore: rosso", "si va avanti con il rosso")
        check.equal(state["cards"]["CardDraw"]["summary"], "Giallo completato", "scheda del disegno")
        check.equal(state["message"], "", "nessun avviso")
        check.equal(window.eval("_sheet.Count"), "1", "sul foglio c'è il giallo")
        window.render("colori_dopo_la_riapertura")

        window.press("BtnMain")
        state = wait_question(window)
        check.equal(state["question"], "Monta la penna: rosso", "chiede di montare il rosso")
        swap_pen(printer, longer=2)
        window.press("BtnConfirm")
        wait_ready_bar(window, "Registra contatto")
        touch(window, printer, place="RdoTouchAnywhere")
        wait_ready_bar(window, "Disegna su carta")
        start = len(printer.ink)
        question = start_drawing(window)
        check.contains(question, "con giallo già al suo posto", "la domanda ricorda il giallo")
        wait_ready_bar(window, "Cambia penna", 60)
        red = [((30, 120), (170, 30)), ((100, 20), (100, 130))]
        red = [(expected_point(window, *a), expected_point(window, *b)) for a, b in red]
        check_segments(check, ink_after(printer, start), red, "rosso")
        time.sleep(0.6)

        bench.crash()
        window = bench.open()
        state = window.wait_until(lambda s: s["title"] == "Colore completato" and is_quiet(s), 25, "rosso ritrovato")
        check.contains(state["details"], "prossimo colore: blu", "manca il blu")
        check.equal(window.eval("_sheet.Count"), "2", "sul foglio ci sono due colori")
        window.do("open", "CardDraw", "yes")
        window.press("BtnNewSheet")
        window.wait_until(lambda s: is_quiet(s) and s["title"] != "Colore completato", 20, "foglio nuovo")
        check.equal(window.eval("_sheet.Count"), "0", "il foglio nuovo è bianco")
        time.sleep(0.6)
        check(not bench.file("sheet.json").exists(), "niente da ricordare")
        bench.leave()
        window = bench.open()
        time.sleep(1.5)
        check.equal(window.eval("_sheet.Count"), "0", "bianco anche dopo la riapertura")
        check_health(check, bench, window)


def ui_open_while_loading(check):
    """What is chosen while the last file is still being read is what stays."""
    big = write_drawing("grande da caricare.svg", make_big_svg())
    chosen = write_drawing("scelto subito.svg", STAR_SVG)
    with lab_window({"LastFile": str(big)}, speedup=200, is_ready=False) as (window, printer, server):
        check.note("il file grande si stava ancora leggendo:", window.eval("_isLoading"))
        window.do("drop", chosen)
        window.wait_until(lambda s: s["cards"]["CardDrawing"]["summary"] == chosen.name and s["info"] != "", 30, "file scelto")
        time.sleep(4)
        state = window.state()
        check.equal(state["cards"]["CardDrawing"]["summary"], chosen.name, "resta il file scelto")
        check.contains(state["info"], "5 tratti", "e il suo disegno")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")
    with lab_window({"LastFile": str(big)}, speedup=200, is_ready=False) as (window, printer, server):
        window.press("BtnWriteText")
        time.sleep(5)
        state = window.wait_until(lambda s: is_quiet(s), 30, "calmo")
        check.note("con «Scrivi un testo» durante il caricamento:", state["cards"]["CardDrawing"]["summary"], "|", state["info"])
        check.equal(window.do("visible", "TxtText"), "True", "si può scrivere il testo")
        check.equal(window.do("log").count("box"), 0, "nessun errore imprevisto")


def ui_small_resume(check):
    """The smallest window, with a drawing left half way."""
    with open_lines("un disegno con un nome piuttosto lungo.svg") as bench:
        window, printer = bench.window, bench.printer
        get_ready(window, printer, tip=CENTER)
        start_drawing(window)
        draw_until(window, printer, 30, 6)
        stop_drawing(window, printer)
        window.do("size", 1000, 640)
        window.do("open", "CardDraw", "yes")
        time.sleep(0.5)
        check.equal(window.do("texts"), "", "nessun testo tagliato con un disegno a metà")
        window.render("piccola_ripresa")
        window.do("slider", "SliderSimulation", number_of(window, "_plan.Seconds") * 0.7)
        time.sleep(0.2)
        check.equal(window.do("texts"), "", "nessun testo tagliato con un punto scelto")
        window.press("BtnDrawFromHere")
        wait_question(window)
        check.equal(window.do("texts"), "", "nessun testo tagliato nella domanda")
        window.render("piccola_da_qui")
        window.press("BtnDecline")
        check_health(check, bench, window)


def ui_long_lines(check):
    """Lines of half a minute each: pause and stop do not wait for their end, and nothing is lost."""
    with open_lines("lente.svg") as bench:
        window, printer = bench.window, bench.printer
        window.do("open", "CardAdvanced", "yes")
        window.set("TxtDrawSpeed", "300")
        get_ready(window, printer, tip=CENTER)
        points = points_along(FRAME + LINES, find_place(window))
        wait_ready_bar(window, "Disegna su carta")
        start_drawing(window)
        draw_until(window, printer, 8, 6)
        printer.speedup = 1
        time.sleep(3)
        begin = time.time()
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Paused" and s["activity"] == "null", 30, "pausa")
        check.note(f"in pausa dopo {time.time() - begin:.1f} s")
        check(time.time() - begin < 6, f"la pausa non aspetta la fine della linea: {time.time() - begin:.1f} s")
        check(abs(printer.height - 10) < 0.5, f"la penna è sollevata: {printer.height}")
        window.press("BtnPause")
        window.wait_until(lambda s: s["run"] == "Running" and s["activity"] == "null", 20, "ripresa")
        printer.speedup = 6
        draw_until(window, printer, 20, 6)
        printer.speedup = 1
        time.sleep(3)
        window.press("BtnCancel")
        wait_question(window)
        begin = time.time()
        window.press("BtnConfirm")
        window.wait_until(lambda s: s["run"] == "Cancelled" and is_quiet(s), 40, "interrotto")
        check.note(f"interrotto dopo {time.time() - begin:.1f} s, penna a {printer.height:.1f} mm")
        check(time.time() - begin < 12, f"neanche l'interruzione: {time.time() - begin:.1f} s")
        printer.speedup = 200
        window.do("open", "CardDraw", "yes")
        window.press("BtnResumeDrawing")
        wait_question(window)
        start = len(printer.ink)
        window.press("BtnConfirm")
        wait_completed(window, printer, start)
        check.equal(count_missing(printer, points), 0, "tutte le linee sono sul foglio")
        check_health(check, bench, window)
